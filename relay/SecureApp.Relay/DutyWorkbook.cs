using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace SecureApp.Relay;

/// <summary>One calendar day read from the workbook: blocked = weekend/holiday (the sheet shows "X"), Person = the name typed into the cell.</summary>
public sealed record DutyParsedSlot(DateOnly Date, bool Blocked, string? Person, string? Label = null);

public sealed record DutyParsedWorkbook(int Year, IReadOnlyList<string> People, IReadOnlyList<DutyParsedSlot> Slots);

/// <summary>What the relay knows about one day when it regenerates the workbook.</summary>
public sealed record DutyRenderSlot(DateOnly Date, bool Blocked, string? ConfirmedPerson);

public sealed record DutyLogRow(DateTimeOffset AtUtc, DateOnly Date, string Specialty, string Before, string After, string ChangedBy);

/// <summary>
/// Reads and regenerates the duty-roster workbook ("kalendar.xlsx"). Layout: sheet "Kalendář" has a month header in B1:M1
/// (a date serial) and one row per day (row 2 = day 1) with either a name typed in or a formula that shows "X" for weekends and
/// holidays; hidden sheet "Data" holds the same grid with a number (weekday) or W/H/N; "Input" lists the names in A2:A201;
/// "Log" collects changes. Regenerating only rewrites the Kalendář cells and the Log rows, so every formula, the print
/// sheet and the statistics stay exactly as the author built them.
/// </summary>
public static class DutyWorkbook
{
    private const int FirstMonthColumn = 2;
    private const int LastMonthColumn = 13;
    private const int FirstDayRow = 2;
    private const int LastDayRow = 32;

    public static DutyParsedWorkbook Parse(Stream xlsx)
    {
        using var document = SpreadsheetDocument.Open(xlsx, false);
        var workbookPart = document.WorkbookPart ?? throw new InvalidDataException("Soubor není platný sešit xlsx.");
        var sharedStrings = workbookPart.SharedStringTablePart?.SharedStringTable;

        var calendar = FindSheet(workbookPart, "kalendar") ?? throw new InvalidDataException("V sešitu chybí list „Kalendář“.");
        var cells = ReadCells(calendar, sharedStrings);
        var data = FindSheet(workbookPart, "data") is { } dataPart ? ReadCells(dataPart, sharedStrings) : null;

        var people = new List<string>();
        if (FindSheet(workbookPart, "input") is { } inputPart)
        {
            var input = ReadCells(inputPart, sharedStrings);
            for (var row = 2; row <= 201; row++)
                if (input.TryGetValue($"A{row}", out var cell) && !string.IsNullOrWhiteSpace(cell.Text) && !people.Contains(cell.Text!))
                    people.Add(cell.Text!);
        }

        // Hidden sheet "Data" lists the public holidays: a date serial in column P, the holiday's name in Q.
        var holidays = new Dictionary<DateOnly, string>();
        if (data is not null)
            for (var row = 2; row <= 80; row++)
                if (data.TryGetValue($"P{row}", out var holidayDate) && holidayDate.Number is { } serial && serial > 1
                    && data.TryGetValue($"Q{row}", out var holidayName) && !string.IsNullOrWhiteSpace(holidayName.Text))
                    holidays[DateOnly.FromDateTime(DateTime.FromOADate(serial))] = holidayName.Text!.Trim();

        var months = ReadMonthHeaders(cells);
        var slots = new List<DutyParsedSlot>();
        for (var col = FirstMonthColumn; col <= LastMonthColumn; col++)
        {
            var first = months[col - FirstMonthColumn];
            for (var row = FirstDayRow; row <= LastDayRow; row++)
            {
                var date = first.AddDays(row - FirstDayRow);
                if (date.Month != first.Month) break;
                var reference = Reference(col, row);

                var blocked = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
                if (data is not null && data.TryGetValue(reference, out var dataCell))
                {
                    if (dataCell.Text == "N") continue;
                    blocked = dataCell.Number is null;
                }

                string? person = null;
                if (cells.TryGetValue(reference, out var cell) && !cell.HasFormula && !string.IsNullOrWhiteSpace(cell.Text))
                {
                    if (cell.Text!.Trim().Equals("X", StringComparison.OrdinalIgnoreCase))
                        blocked = true;
                    else
                        person = people.FirstOrDefault(p => p.Trim().Equals(cell.Text.Trim(), StringComparison.OrdinalIgnoreCase)) ?? cell.Text.Trim();
                }
                slots.Add(new DutyParsedSlot(date, blocked, person, blocked && holidays.TryGetValue(date, out var holiday) ? holiday : null));
            }
        }

        if (slots.Count == 0)
            throw new InvalidDataException("V listu „Kalendář“ nejsou žádné dny.");
        return new DutyParsedWorkbook(months[0].Year, people, slots);
    }

    /// <summary>Fills the template with the confirmed state and rewrites the Log sheet. Returns the new xlsx bytes.</summary>
    public static byte[] Generate(byte[] template, IReadOnlyList<DutyRenderSlot> slots, IReadOnlyList<DutyLogRow> log)
    {
        using var buffer = new MemoryStream();
        buffer.Write(template);
        buffer.Position = 0;
        using (var document = SpreadsheetDocument.Open(buffer, true))
        {
            var workbookPart = document.WorkbookPart ?? throw new InvalidDataException("Šablona není platný sešit xlsx.");
            var sharedStrings = workbookPart.SharedStringTablePart?.SharedStringTable;
            var calendarPart = FindSheet(workbookPart, "kalendar") ?? throw new InvalidDataException("V šabloně chybí list „Kalendář“.");

            var calendarCells = ReadCells(calendarPart, sharedStrings);
            var months = ReadMonthHeaders(calendarCells);

            var sheetCells = new Dictionary<string, Cell>(StringComparer.Ordinal);
            foreach (var cell in calendarPart.Worksheet.Descendants<Cell>())
                if (cell.CellReference?.Value is { } reference)
                    sheetCells[reference] = cell;

            foreach (var slot in slots)
            {
                var column = FirstMonthColumn + (slot.Date.Year * 12 + slot.Date.Month - (months[0].Year * 12 + months[0].Month));
                if (column < FirstMonthColumn || column > LastMonthColumn) continue;
                var reference = Reference(column, FirstDayRow + slot.Date.Day - 1);
                if (!sheetCells.TryGetValue(reference, out var cell)) continue;

                if (!string.IsNullOrEmpty(slot.ConfirmedPerson))
                {
                    cell.RemoveAllChildren();
                    cell.DataType = CellValues.InlineString;
                    cell.AppendChild(new InlineString(new Text(slot.ConfirmedPerson) { Space = SpaceProcessingModeValues.Preserve }));
                }
                else if (cell.CellFormula is null)
                {
                    var data1 = $"Data!{reference}";
                    cell.RemoveAllChildren();
                    cell.DataType = CellValues.String;
                    cell.AppendChild(new CellFormula($"IF(ISNUMBER({data1}),\"\",IF({data1}=\"N\",\"\",\"X\"))"));
                    cell.AppendChild(new CellValue(slot.Blocked ? "X" : string.Empty));
                }
            }
            calendarPart.Worksheet.Save();

            if (FindSheet(workbookPart, "log") is { } logPart)
                RewriteLog(logPart, log);

            // Excel rebuilds the calculation chain itself; a stale one that still lists cells which no longer hold a
            // formula makes it offer to "repair" the file. Recalculating on load refreshes Tisk, Počty and Statistika.
            if (workbookPart.CalculationChainPart is { } chain)
                workbookPart.DeletePart(chain);
            workbookPart.Workbook.CalculationProperties ??= new CalculationProperties();
            workbookPart.Workbook.CalculationProperties.FullCalculationOnLoad = true;
            workbookPart.Workbook.Save();
        }
        return buffer.ToArray();
    }

    public static string SpecialtyFor(DateOnly date) => date.DayOfWeek switch
    {
        DayOfWeek.Monday or DayOfWeek.Tuesday => "urologie",
        DayOfWeek.Wednesday => "gynekologie",
        DayOfWeek.Thursday => "chirurgie břicha",
        DayOfWeek.Friday => "hrudní chirurgie",
        _ => "víkend",
    };

    private static void RewriteLog(WorksheetPart logPart, IReadOnlyList<DutyLogRow> log)
    {
        var sheetData = logPart.Worksheet.GetFirstChild<SheetData>() ?? logPart.Worksheet.AppendChild(new SheetData());
        foreach (var row in sheetData.Elements<Row>().Where(r => r.RowIndex?.Value > 1).ToList())
            row.Remove();

        var rowNumber = 2u;
        foreach (var entry in log.OrderBy(l => l.AtUtc))
        {
            var row = new Row { RowIndex = rowNumber };
            var values = new[]
            {
                entry.AtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
                entry.Date.ToString("d.M.yyyy", CultureInfo.InvariantCulture),
                entry.Specialty, entry.Before, entry.After, entry.ChangedBy,
            };
            for (var i = 0; i < values.Length; i++)
            {
                row.AppendChild(new Cell
                {
                    CellReference = Reference(i + 1, (int)rowNumber),
                    DataType = CellValues.InlineString,
                    InlineString = new InlineString(new Text(values[i]) { Space = SpaceProcessingModeValues.Preserve }),
                });
            }
            sheetData.AppendChild(row);
            rowNumber++;
        }

        if (logPart.Worksheet.GetFirstChild<SheetDimension>() is { } dimension)
            dimension.Reference = $"A1:F{Math.Max(1, (int)rowNumber - 1)}";
        logPart.Worksheet.Save();
    }

    private static DateOnly[] ReadMonthHeaders(Dictionary<string, CellInfo> cells)
    {
        var months = new DateOnly[LastMonthColumn - FirstMonthColumn + 1];
        DateOnly? previous = null;
        for (var col = FirstMonthColumn; col <= LastMonthColumn; col++)
        {
            DateOnly month;
            if (cells.TryGetValue(Reference(col, 1), out var header) && header.Number is { } serial)
            {
                var date = DateOnly.FromDateTime(new DateTime(1899, 12, 30).AddDays(serial));
                month = new DateOnly(date.Year, date.Month, 1);
            }
            else if (previous is { } p)
            {
                month = p.AddMonths(1);
            }
            else
            {
                throw new InvalidDataException("V listu „Kalendář“ chybí měsíce v prvním řádku (B1:M1).");
            }
            months[col - FirstMonthColumn] = month;
            previous = month;
        }
        return months;
    }

    private static WorksheetPart? FindSheet(WorkbookPart workbookPart, string normalizedName)
    {
        foreach (var sheet in workbookPart.Workbook.Sheets?.Elements<Sheet>() ?? [])
        {
            if (Fold(sheet.Name?.Value ?? string.Empty) == normalizedName && sheet.Id?.Value is { } id)
                return (WorksheetPart)workbookPart.GetPartById(id);
        }
        return null;
    }

    private sealed record CellInfo(string? Text, double? Number, bool HasFormula);

    private static Dictionary<string, CellInfo> ReadCells(WorksheetPart part, SharedStringTable? sharedStrings)
    {
        var result = new Dictionary<string, CellInfo>(StringComparer.Ordinal);
        foreach (var cell in part.Worksheet.Descendants<Cell>())
        {
            var reference = cell.CellReference?.Value;
            if (reference is null) continue;

            string? text = null;
            double? number = null;
            var type = cell.DataType?.Value;
            if (type == CellValues.InlineString)
            {
                text = cell.InlineString?.InnerText;
            }
            else if (type == CellValues.SharedString)
            {
                if (int.TryParse(cell.CellValue?.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) && sharedStrings is not null)
                    text = sharedStrings.Elements<SharedStringItem>().ElementAtOrDefault(index)?.InnerText;
            }
            else if (type == CellValues.String)
            {
                text = cell.CellValue?.Text;
            }
            else if (cell.CellValue?.Text is { Length: > 0 } raw)
            {
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                    number = parsed;
                else
                    text = raw;
            }
            result[reference] = new CellInfo(text, number, cell.CellFormula is not null);
        }
        return result;
    }

    private static string Reference(int column, int row)
    {
        var name = new StringBuilder();
        for (var c = column; c > 0; c = (c - 1) / 26)
            name.Insert(0, (char)('A' + (c - 1) % 26));
        return name.Append(row.ToString(CultureInfo.InvariantCulture)).ToString();
    }

    /// <summary>Lower-case without diacritics, for matching sheet names and people regardless of how they are typed.</summary>
    public static string Fold(string value)
    {
        // The relay runs with InvariantGlobalization, where string.Normalize does not decompose letters on Linux, so the
        // folding is a plain table instead of FormD.
        var trimmed = value.Trim();
        var sb = new StringBuilder(trimmed.Length);
        foreach (var raw in trimmed)
        {
            var ch = char.ToLowerInvariant(raw);
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                continue;
            var index = FoldFrom.IndexOf(ch);
            sb.Append(index >= 0 ? FoldTo[index] : ch);
        }
        return sb.ToString();
    }

    private const string FoldFrom = "áàâäãåąćčďéèêëěęíìîïĺľłńňñóòôöõőřŕśšťúùûüůűýÿźżž";
    private const string FoldTo = "aaaaaaa" + "cc" + "d" + "eeeeee" + "iiii" + "lll" + "nnn" + "oooooo" + "rr" + "ss" + "t" + "uuuuuu" + "yy" + "zzz";
}
