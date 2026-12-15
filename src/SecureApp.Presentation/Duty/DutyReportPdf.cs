using System.Globalization;
using SkiaSharp;

namespace SecureApp.Presentation.Duty;

/// <summary>One line of the printed report: a robot day an Admin/Modifier marked as really held.</summary>
public sealed record DutyReportRow(DateOnly Date, string Specialty, string FullName)
{
    private static readonly CultureInfo Czech = new("cs-CZ");

    public string ShortDay => Date.ToDateTime(TimeOnly.MinValue).ToString("ddd d. M.", Czech);

    public string LongDay => Date.ToDateTime(TimeOnly.MinValue).ToString("ddd d. M. yyyy", Czech);
}

/// <summary>
/// Renders the report as an A4 PDF (SkiaSharp, no extra package) that the system viewer opens — Windows and Android both give a
/// preview and printing from there, so the app needs no print dialog of its own.
/// </summary>
public static class DutyReportPdf
{
    private const float PageWidth = 595, PageHeight = 842, Margin = 40, RowHeight = 24, FooterReserve = 40;
    private const string CzechSample = "ěščřžýáíéúůďťňĚŠČŘŽÝÁÍÉÚŮĎŤŇ";

    public static string Create(DateOnly month, IReadOnlyList<DutyReportRow> rows)
    {
        var czech = new CultureInfo("cs-CZ");
        var monthTitle = month.ToDateTime(TimeOnly.MinValue).ToString("MMMM yyyy", czech);
        var path = Path.Combine(FileSystem.CacheDirectory, $"Roboticka-operativa-{month:yyyy-MM}.pdf");

        const float dayX = Margin, specialtyX = Margin + 130, nameX = Margin + 290;
        using var typeface = CzechTypeface();
        using var titleFont = new SKFont(typeface, 16) { Embolden = true };
        using var headFont = new SKFont(typeface, 10.5f) { Embolden = true };
        using var bodyFont = new SKFont(typeface, 10.5f);
        using var smallFont = new SKFont(typeface, 9);
        using var textPaint = new SKPaint { IsAntialias = true, Color = SKColors.Black };
        using var mutedPaint = new SKPaint { IsAntialias = true, Color = new SKColor(0x6B, 0x72, 0x80) };
        using var linePaint = new SKPaint { Color = new SKColor(0x9C, 0xA3, 0xAF), StrokeWidth = 0.7f, Style = SKPaintStyle.Stroke };

        using (var stream = File.Create(path))
        using (var document = SKDocument.CreatePdf(stream))
        {
            var index = 0;
            var pageNumber = 0;
            do
            {
                pageNumber++;
                var canvas = document.BeginPage(PageWidth, PageHeight);
                var y = Margin;

                if (pageNumber == 1)
                {
                    canvas.DrawText("Robotická operativa — proběhlé dny", Margin, y + 14, SKTextAlign.Left, titleFont, textPaint);
                    canvas.DrawText(monthTitle, Margin, y + 34, SKTextAlign.Left, bodyFont, mutedPaint);
                    y += 56;
                }

                canvas.DrawText("Den", dayX, y + 16, SKTextAlign.Left, headFont, textPaint);
                canvas.DrawText("Obor", specialtyX, y + 16, SKTextAlign.Left, headFont, textPaint);
                canvas.DrawText("Jméno a příjmení", nameX, y + 16, SKTextAlign.Left, headFont, textPaint);
                y += RowHeight;
                canvas.DrawLine(Margin, y - 4, PageWidth - Margin, y - 4, linePaint);

                while (index < rows.Count && y + RowHeight <= PageHeight - Margin - FooterReserve)
                {
                    var row = rows[index++];
                    canvas.DrawText(row.LongDay, dayX, y + 14, SKTextAlign.Left, bodyFont, textPaint);
                    canvas.DrawText(row.Specialty, specialtyX, y + 14, SKTextAlign.Left, bodyFont, textPaint);
                    canvas.DrawText(row.FullName, nameX, y + 14, SKTextAlign.Left, bodyFont, textPaint);
                    y += RowHeight;
                    canvas.DrawLine(Margin, y - 4, PageWidth - Margin, y - 4, linePaint);
                }

                if (index >= rows.Count)
                    canvas.DrawText($"Celkem proběhlo: {rows.Count}", Margin, y + 14, SKTextAlign.Left, headFont, textPaint);

                canvas.DrawText($"Vytištěno {DateTime.Now.ToString("d. M. yyyy", czech)}  ·  strana {pageNumber}", Margin, PageHeight - Margin, SKTextAlign.Left, smallFont, mutedPaint);
                document.EndPage();
            }
            while (index < rows.Count);

            document.Close();
        }

        return path;
    }

    /// <summary>The platform default font, unless it lacks Czech letters — then whatever the system picks for them.</summary>
    private static SKTypeface CzechTypeface()
    {
        var typeface = SKTypeface.Default;
        using var probe = new SKFont(typeface);
        return probe.ContainsGlyphs(CzechSample) ? typeface : SKFontManager.Default.MatchCharacter('ř') ?? typeface;
    }
}
