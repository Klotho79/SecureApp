using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using SecureApp.Domain.Entities;
using SecureApp.Domain.Enums;
using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Domain.ValueObjects;
using SecureApp.Presentation.Notifications;

namespace SecureApp.Presentation.Workplace;

/// <summary>
/// Merge half of <see cref="OpicentrumSyncService"/> (2026-12-31 code-quality split, Option A finding #5 —
/// purely organizational, no behavior change): the three-source merge <see cref="OpicentrumSyncService.SyncAsync"/>
/// drives (pracoviste.php, sluzby7.php, spravavolna.php), writing the result back to the local DB, and the
/// stale-duty cleanup. Everything else (credentials, roster/duty fetches, note push, afternoon shifts)
/// stays in the other files.
/// </summary>
public sealed partial class OpicentrumSyncService
{
    /// <summary>
    /// Matches by name, and additionally by person id when both are known — see
    /// <see cref="OpicentrumParsing"/>'s remarks for why the id alone (what this used to rely on) left
    /// every non-editor account without workplaces.
    ///
    /// 2026-10-19 bugfix (live report: "na opicentru jsem se zařadil na oční... apka píše že
    /// synchronizovala, ale v rozdělení se to neprojevilo, obsazení sálu je stale nezařazen"): this used
    /// to write <c>resolved[entry.Date]</c> for every matching row as it was encountered, so if the same
    /// person appeared TWICE for the same day on the real page — a real room AND the leftover
    /// "NEZAŘAZENÍ" bucket, which the hand-maintained portal doesn't always clean up the instant someone
    /// is moved onto a room — whichever row happened to come LATER in the HTML silently won, even when
    /// that was just "Nezařazen". Every matching entry for a date is now collected first and a real room
    /// name always wins over "Nezařazen", regardless of row order.
    ///
    /// Same-day follow-up ("Jsem na 2 pracovištích") — a person can genuinely be rostered onto more
    /// than one real sál the same day (the portal marks their name green in that case). Every distinct
    /// real name found is kept: the first becomes this date's entry in <paramref name="resolved"/>
    /// exactly as before, and any further ones go into <paramref name="extraWorkplaces"/> for
    /// <see cref="WriteBackAsync"/> to write as their own additional rows.
    /// </summary>
    private static async Task MergePracovisteAsync(HttpClient http, DateOnly rangeStart, DateOnly rangeEnd, string myName, int? myId, Dictionary<DateOnly, (AssignmentType Type, string? WorkplaceName, string? OnCallWorkplaceName)> resolved, Dictionary<DateOnly, List<string>> extraWorkplaces, Dictionary<DateOnly, List<DutyEntry>> shifted, CancellationToken ct)
    {
        var myEntriesByDate = new Dictionary<DateOnly, List<string>>();

        foreach (var monday in DistinctMondaysInRange(rangeStart, rangeEnd))
        {
            string html;
            try { html = await http.GetStringAsync($"pracoviste.php?akce=ukazpracoviste&datum={monday:yyyyMMdd}", ct); }
            catch { continue; } // best-effort per week — one bad week must not abort the whole sync

            // The page is already here: keep its grid for the staffing check instead of letting it download the week again.
            try { DoctorGridCache[monday] = (BuildGridWeek(monday, html), DateTimeOffset.UtcNow); }
            catch { /* best-effort — the check then fetches the week itself */ }

            foreach (var entry in OpicentrumParsing.ParsePracovisteWeek(html))
            {
                if (entry.Date < rangeStart || entry.Date > rangeEnd) continue;
                // "Odpolední 13-21 h", the last workplace row, is the posunutá služba.
                if (entry.WorkplaceName.StartsWith("Odpolední", StringComparison.OrdinalIgnoreCase))
                    AddDuty(shifted, entry.Date, entry.WorkplaceName, entry.PersonName);
                var isMe =(myId is not null && entry.PersonId == myId) || NamesMatch(entry.PersonName, myName);
                if (!isMe) continue;
                if (!myEntriesByDate.TryGetValue(entry.Date, out var names)) myEntriesByDate[entry.Date] = names = [];
                names.Add(entry.WorkplaceName);
            }
        }

        foreach (var (date, names) in myEntriesByDate)
        {
            var distinctReal = names
                .Where(n => !string.Equals(n, "Nezařazen", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (distinctReal.Count == 0)
            {
                resolved[date] = (AssignmentType.Work, "Nezařazen", null);
                continue;
            }

            resolved[date] = (AssignmentType.Work, distinctReal[0], null);
            if (distinctReal.Count > 1)
                extraWorkplaces[date] = distinctReal.Skip(1).ToList();
        }
    }

    /// <summary>
    /// 2026-09-21 correction — this used to unconditionally overwrite whatever pracoviste.php had
    /// already resolved for the same date, which silently destroyed a real, common pattern in the raw
    /// data: a normal weekday shift followed later the same day by an on-call duty ("v jeden den může
    /// být i směna a po ní může pokračovat služba", the user's own description, confirmed against the
    /// actual source data — not a rare edge case). Now: if pracoviste.php already resolved this date
    /// to a Work shift, the duty becomes an OVERLAY on top of it (<see cref="WorkAssignment.OnCallWorkplaceName"/>,
    /// <see cref="AssignmentType"/> stays Work) instead of replacing it. Only when there's no shift
    /// underneath — every weekend, since pracoviste.php never has one to begin with — does the duty
    /// become the day's own primary Type = OnCall, exactly as before this change.
    /// </summary>
    private static void AddDuty(Dictionary<DateOnly, List<DutyEntry>> byDate, DateOnly date, string position, string name)
    {
        if (!name.Any(char.IsLetter)) return;
        if (!byDate.TryGetValue(date, out var list)) byDate[date] = list = [];
        if (!list.Any(e => e.Position == position && NamesMatch(e.Name, name)))
            list.Add(new DutyEntry(position, name));
    }

    private static async Task MergeSluzbyAsync(HttpClient http, DateOnly rangeStart, DateOnly rangeEnd, string myName, Dictionary<DateOnly, (AssignmentType Type, string? WorkplaceName, string? OnCallWorkplaceName)> resolved, Dictionary<DateOnly, List<DutyEntry>> onDuty, CancellationToken ct, HashSet<(int Year, int Month)>? parsedMonths = null, HashSet<string>? dutyLabels = null)
    {
        foreach (var (year, month) in DistinctMonthsInRange(rangeStart, rangeEnd))
        {
            string html;
            try
            {
                var form = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["mesic"] = month.ToString(CultureInfo.InvariantCulture),
                    ["rok"] = year.ToString(CultureInfo.InvariantCulture),
                });
                using var response = await http.PostAsync("sluzby7.php?akce=ukazsluzby", form, ct);
                html = await response.Content.ReadAsStringAsync(ct);
            }
            catch { continue; }

            var columns = SluzbyColumnRegex().Matches(html).Select(m => WebUtility.HtmlDecode(m.Groups["name"].Value).Trim()).ToList();
            if (columns.Count == 0) continue;

            if (dutyLabels is not null)
                foreach (var label in columns) dutyLabels.Add(label);
            var rowsParsed = 0;

            foreach (Match rowMatch in SluzbyRowRegex().Matches(html))
            {
                if (!DateOnly.TryParseExact(rowMatch.Groups["date"].Value, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;
                rowsParsed++;
                if (date < rangeStart || date > rangeEnd) continue;

                var cellIndex = 0;
                foreach (Match cellMatch in SluzbyCellRegex().Matches(rowMatch.Value))
                {
                    if (cellIndex >= columns.Count) break;
                    var name = WebUtility.HtmlDecode(StripTags(cellMatch.Groups["name"].Value)).Replace('\u00A0', ' ').Trim();
                    if (name.Any(char.IsLetter))
                        AddDuty(onDuty, date, columns[cellIndex], name);
                    if (NamesMatch(name, myName))
                    {
                        resolved[date] = resolved.TryGetValue(date, out var current) && current.Type == AssignmentType.Work
                            ? (current.Type, current.WorkplaceName, columns[cellIndex]) // overlay on top of the shift already found
                            : (AssignmentType.OnCall, columns[cellIndex], null); // no shift underneath — duty is the whole day
                    }
                    cellIndex++;
                }
            }

            // Only a month whose duty page really came back with day rows counts as "seen" — a failed/empty download must
            // never look like "no duties any more" (see WriteBackAsync's stale-duty cleanup).
            if (rowsParsed > 0)
                parsedMonths?.Add((year, month));
        }
    }

    private static async Task MergeSpravavolnaAsync(HttpClient http, DateOnly rangeStart, DateOnly rangeEnd, int myId, Dictionary<DateOnly, (AssignmentType Type, string? WorkplaceName, string? OnCallWorkplaceName)> resolved, CancellationToken ct)
    {
        foreach (var (year, month) in DistinctMonthsInRange(rangeStart, rangeEnd))
        {
            string html;
            try { html = await http.GetStringAsync($"spravavolna.php?akce=ukazvolno&rok={year}&mesic={month}", ct); }
            catch { continue; }

            var rowMatch = SpravavolnaRowRegex(myId).Match(html);
            if (!rowMatch.Success) continue;

            var daysInMonth = DateTime.DaysInMonth(year, month);
            var day = 1;
            foreach (Match cellMatch in SpravavolnaCellRegex().Matches(rowMatch.Groups["cells"].Value))
            {
                if (day > daysInMonth) break;
                var date = new DateOnly(year, month, day);
                day++;

                var rawCode = WebUtility.HtmlDecode(cellMatch.Groups["code"].Value).Trim();
                if (date < rangeStart || date > rangeEnd) continue;
                if (string.IsNullOrEmpty(rawCode) || rawCode == "--") continue; // no data / "not in rotation" — see class remarks

                var lettersMatch = LeadingLettersRegex().Match(rawCode);
                var code = lettersMatch.Success ? lettersMatch.Value : rawCode;

                // Full overwrite, not a merge (unlike MergeSluzbyAsync above) — real leave/vacation
                // always wins outright, including clearing any on-call overlay a stale prior sync
                // might have left on this date; a confirmed vacation day must never still show a duty.
                //
                // VV/NV/PS all map to DayOff (see KnownLeaveCodes' own remarks) but the user wants the
                // raw code visible, not just the generic "Volno" label (2026-09-22: "pokud je na webu
                // PS dej PS ne volno") — reusing WorkplaceName as free-text label for a non-Work day,
                // the same trick the AssignmentType.Other fallback right below already relies on.
                resolved[date] = KnownLeaveCodes.TryGetValue(code, out var type)
                    ? (type, type == AssignmentType.DayOff ? code : null, null)
                    : (AssignmentType.Other, $"Volno (kód {rawCode}, import z Opicentra)", null);
            }
        }
    }

    /// <summary>
    /// <paramref name="extraWorkplaces"/> (2026-10-19, "Jsem na 2 pracovištích") holds any real
    /// workplace name BEYOND the one already carried in <paramref name="resolved"/> for that date —
    /// each becomes its own additional <see cref="WorkAssignment"/> row, which is what
    /// <see cref="ViewModels.RoomStatusViewModel"/>/<see cref="ViewModels.NotificationsViewModel"/>'s
    /// own "every qualifying row counts" logic already expected on the read side. Existing rows for a
    /// date are now grouped (not a 1:1 dictionary, since a date can legitimately have more than one row
    /// once this ships) — the oldest one is treated as "the" primary row to update in place exactly as
    /// before, any others are left alone and only checked so an extra isn't added twice. An extra is
    /// never auto-removed if Opicentrum later drops back to one room for an already-synced date — same
    /// bias as the rest of this class toward never silently destroying a locally-stored row.
    /// </summary>
    private async Task<OpicentrumSyncResult> WriteBackAsync(Dictionary<DateOnly, (AssignmentType Type, string? WorkplaceName, string? OnCallWorkplaceName)> resolved, Dictionary<DateOnly, List<string>> extraWorkplaces, CancellationToken ct)
    {
        if (resolved.Count == 0)
            return new OpicentrumSyncResult(true, 0, 0, null);

        var minDate = resolved.Keys.Min();
        var maxDate = resolved.Keys.Max();
        var existing = await _assignmentRepository.GetByDateRangeAsync(minDate, maxDate, ct);
        var existingByDate = existing
            .GroupBy(a => a.Date)
            .ToDictionary(g => g.Key, g => g.OrderBy(a => a.CreatedAtUtc).ToList());

        var created = 0;
        var updated = 0;
        var changes = new List<(DateOnly Date, string Before, string After)>();

        foreach (var (date, (type, workplaceName, onCallWorkplaceName)) in resolved.OrderBy(r => r.Key))
        {
            existingByDate.TryGetValue(date, out var rowsForDate);
            var current = rowsForDate?.FirstOrDefault();

            if (current is not null)
            {
                if (current.Type == type && current.WorkplaceName == workplaceName && current.OnCallWorkplaceName == onCallWorkplaceName)
                {
                    // already matches — no write, no noise
                }
                else
                {
                    var previousLabel = DescribeAssignment(current.Type, current.WorkplaceName, current.OnCallWorkplaceName);
                    var newLabel = DescribeAssignment(type, workplaceName, onCallWorkplaceName);
                    // WorkplaceId intentionally cleared (null) — the imported name is Opicentrum's own
                    // label, which isn't guaranteed to correspond to this device's shared Workplace
                    // catalog entry; Note is deliberately preserved (the user's own instruction: "vytvoří
                    // se poznamka do zalozky system" — the overwrite is recorded as a Notification, not by
                    // clobbering whatever the user wrote here themselves).
                    current.Update(type, current.StartTime, current.EndTime, null, workplaceName, current.Note, onCallWorkplaceName);
                    await _assignmentRepository.UpdateAsync(current, ct);
                    updated++;
                    changes.Add((date, previousLabel, newLabel));
                }
            }
            else
            {
                // A day seen for the first time (e.g. next month entering the range) is not a
                // "change" — notifying those would bury the real ones under dozens of rows.
                var assignment = new WorkAssignment(date, type, workplaceName: workplaceName, onCallWorkplaceName: onCallWorkplaceName);
                await _assignmentRepository.AddAsync(assignment, ct);
                created++;
                existingByDate[date] = [assignment];
            }
        }

        foreach (var (date, names) in extraWorkplaces)
        {
            existingByDate.TryGetValue(date, out var rowsForDate);
            foreach (var name in names)
            {
                if (rowsForDate?.Any(a => string.Equals(a.WorkplaceName, name, StringComparison.OrdinalIgnoreCase)) == true)
                    continue; // this extra room already has its own row — nothing to do

                var assignment = new WorkAssignment(date, AssignmentType.Work, workplaceName: name);
                await _assignmentRepository.AddAsync(assignment, ct);
                created++;
                (rowsForDate ??= []).Add(assignment);
                existingByDate[date] = rowsForDate;
            }
        }

        if (changes.Count > 0)
            await PublishScheduleChangesAsync(changes, ct);

        return new OpicentrumSyncResult(true, created, updated, null);
    }

    /// <summary>More stale duties than this in one sync looks like a broken page/name match, not a real roster change — nothing is deleted then.</summary>
    private const int MaxStaleDutiesPerSync = 5;

    /// <summary>
    /// 2026-11-22, live report ("v rozpisu mám službu 29., v Opicentru není"): the sync only ever wrote the days the portal
    /// currently assigns to this person, so a duty that was moved or taken away on the portal stayed in the local Rozpis (and
    /// the widget) forever. Now an upcoming day that is NOT in <paramref name="resolved"/>, in a month whose duty page really
    /// came back, loses a duty that came from the sync. "Came from the sync" is recognised by its label being one of the duty
    /// page's own column names (and no catalog workplace id) — a hand-entered row will not carry those, so it is never touched.
    /// A row that is a pure duty day is removed; a shift that only carries a duty overlay just loses the overlay. Past days are
    /// history and stay as they are. The removal is reported like any other Rozpis change.
    /// </summary>
    private async Task RemoveStaleDutiesAsync(
        Dictionary<DateOnly, (AssignmentType Type, string? WorkplaceName, string? OnCallWorkplaceName)> resolved,
        DateOnly rangeStart, DateOnly rangeEnd,
        HashSet<(int Year, int Month)> seenDutyMonths, HashSet<string> dutyLabels, CancellationToken ct)
    {
        if (seenDutyMonths.Count == 0 || dutyLabels.Count == 0) return;

        var from = DateOnly.FromDateTime(DateTime.Today);
        if (rangeStart > from) from = rangeStart;
        if (from > rangeEnd) return;

        var rows = await _assignmentRepository.GetByDateRangeAsync(from, rangeEnd, ct);
        var stale = new List<(WorkAssignment Row, bool RemoveRow)>();
        foreach (var row in rows)
        {
            if (resolved.ContainsKey(row.Date) || !seenDutyMonths.Contains((row.Date.Year, row.Date.Month)))
                continue;

            if (row.Type == AssignmentType.OnCall && row.WorkplaceId is null && row.WorkplaceName is { Length: > 0 } label && dutyLabels.Contains(label))
                stale.Add((row, true));
            else if (row.OnCallWorkplaceName is { Length: > 0 } overlay && dutyLabels.Contains(overlay))
                stale.Add((row, false));
        }

        if (stale.Count == 0) return;
        if (stale.Count > MaxStaleDutiesPerSync)
        {
            Infrastructure.AppLog.Warning("OpicentrumSync", $"Přeskočeno mazání zastaralých služeb: {stale.Count} dní najednou vypadá jako chyba načtení, ne jako změna rozpisu.");
            return;
        }

        var changes = new List<(DateOnly Date, string Before, string After)>();
        foreach (var (row, removeRow) in stale.OrderBy(s => s.Row.Date))
        {
            var before = DescribeAssignment(row.Type, row.WorkplaceName, row.OnCallWorkplaceName);
            if (removeRow)
            {
                await _assignmentRepository.DeleteAsync(row.Id, ct);
                changes.Add((row.Date, before, "bez záznamu"));
            }
            else
            {
                row.Update(row.Type, row.StartTime, row.EndTime, row.WorkplaceId, row.WorkplaceName, row.Note, null);
                await _assignmentRepository.UpdateAsync(row, ct);
                changes.Add((row.Date, before, DescribeAssignment(row.Type, row.WorkplaceName, null)));
            }
        }

        await PublishScheduleChangesAsync(changes, ct);
    }

    private static readonly CultureInfo Czech = new("cs-CZ");

    /// <summary>
    /// One Rozpis notification per sync, listing every changed day (2026-09-26, user's ask: the app
    /// itself says when a shift changed). Important when any change is within the next 7 days.
    /// Posted to the Android shade too, since the sync now also runs in the background.
    /// </summary>
    private async Task PublishScheduleChangesAsync(List<(DateOnly Date, string Before, string After)> changes, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var isImportant = changes.Any(c => c.Date >= today && c.Date <= today.AddDays(7));
        var title = changes.Count == 1 ? "Změna v rozpisu" : $"Změny v rozpisu ({changes.Count})";
        var body = string.Join("\n", changes.Select(c => $"{c.Date.ToString("ddd d. M.", Czech)}: {c.Before} → {c.After}"));
        await NotificationPublisher.PublishScheduleChangeAsync(_notificationRepository, title, body, isImportant, _nativeNotificationService, ct);
    }

    private static string DescribeAssignment(AssignmentType type, string? workplaceName, string? onCallWorkplaceName)
    {
        var baseLabel = string.IsNullOrEmpty(workplaceName) ? AssignmentTypeCatalog.Label(type) : $"{AssignmentTypeCatalog.Label(type)} · {workplaceName}";
        return string.IsNullOrEmpty(onCallWorkplaceName) ? baseLabel : $"{baseLabel} + {AssignmentTypeCatalog.Label(AssignmentType.OnCall)}: {onCallWorkplaceName}";
    }

    private static Regex SpravavolnaRowRegex(int myId) => new(
        $@"idlekuprvolna={myId}"">[^<]*</a>(?<cells>.*?)</tr>",
        RegexOptions.Singleline);
}
