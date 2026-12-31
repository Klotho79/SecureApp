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
/// Read-only roster/duty/leave fetches half of <see cref="OpicentrumSyncService"/> (2026-12-31
/// code-quality split, Option A finding #5 — purely organizational, no behavior change): the board/grid
/// views and the one write that belongs with them (<see cref="MoveRosterPersonAsync"/>, a drag-and-drop
/// move on the same board). Everything else (credentials, the main Rozpis sync/merge, note push,
/// afternoon shifts) stays in the other files.
/// </summary>
public sealed partial class OpicentrumSyncService
{
    /// <summary>
    /// The doctors' grids of the weeks the regular sync has just downloaded anyway (<see cref="MergePracovisteAsync"/> keeps
    /// them here), so the staffing check needs no request of its own for the doctors' side. In memory only: both run in the
    /// same process, and after a restart the first sync refills it.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<DateOnly, (OpicentrumGridWeek Grid, DateTimeOffset FetchedAtUtc)> DoctorGridCache = new();

    /// <summary>The doctors' grid of the week of <paramref name="weekOf"/> if the sync downloaded it within <paramref name="maxAge"/>; null otherwise.</summary>
    public static OpicentrumGridWeek? TryGetCachedDoctorGrid(DateOnly weekOf, TimeSpan maxAge) =>
        DoctorGridCache.TryGetValue(StartOfWeek(weekOf), out var entry) && DateTimeOffset.UtcNow - entry.FetchedAtUtc <= maxAge ? entry.Grid : null;

    /// <inheritdoc cref="IOpicentrumSyncService.FetchRosterGridsAsync"/>
    public Task<IReadOnlyList<OpicentrumGridWeek>> FetchRosterGridsAsync(IReadOnlyList<DateOnly> weeks, bool nurses, CancellationToken ct = default) =>
        WithSessionAsync<IReadOnlyList<OpicentrumGridWeek>>(async http =>
        {
            var grids = new List<OpicentrumGridWeek>();
            foreach (var week in weeks)
            {
                var monday = StartOfWeek(week);
                var html = await http.GetStringAsync($"pracoviste.php?akce=ukazpracoviste&datum={monday:yyyyMMdd}", ct);
                grids.Add(BuildGridWeek(monday, html));
            }
            return grids;
        }, ct, nurses);

    /// <summary>
    /// Like the board: a week the site has no roster for may come back as some other week's page — keep it only
    /// if its own days are in there, so an alert is never raised from the wrong week's gaps.
    /// </summary>
    private static OpicentrumGridWeek BuildGridWeek(DateOnly monday, string html)
    {
        var rows = OpicentrumParsing.ParsePracovisteGrid(html);
        var sunday = monday.AddDays(6);
        if (!rows.Any(r => r.Cells.Keys.Any(d => d >= monday && d <= sunday))) rows = [];
        return new OpicentrumGridWeek(monday, rows);
    }

    public async Task<IReadOnlyList<string>> FetchStaffNamesAsync(DateOnly month, CancellationToken ct = default)
    {
        var monthStart = new DateOnly(month.Year, month.Month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string raw)
        {
            var name = WebUtility.HtmlDecode(StripTags(raw)).Replace('\u00A0', ' ').Trim();
            if (!name.Any(char.IsLetter)) return;
            names.TryAdd(OpicentrumParsing.NormalizeName(name), name);
        }

        await WithSessionAsync(async http =>
        {
            var leaveHtml = await http.GetStringAsync($"spravavolna.php?akce=ukazvolno&rok={month.Year}&mesic={month.Month}", ct);
            foreach (Match m in LeavePersonLinkRegex().Matches(leaveHtml))
                Add(m.Groups["name"].Value);

            try
            {
                var form = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["mesic"] = month.Month.ToString(CultureInfo.InvariantCulture),
                    ["rok"] = month.Year.ToString(CultureInfo.InvariantCulture),
                });
                using var response = await http.PostAsync("sluzby7.php?akce=ukazsluzby", form, ct);
                var sluzbyHtml = await response.Content.ReadAsStringAsync(ct);
                foreach (Match row in SluzbyRowRegex().Matches(sluzbyHtml))
                    foreach (Match cell in SluzbyCellRegex().Matches(row.Value))
                        Add(cell.Groups["name"].Value);
            }
            catch (HttpRequestException) { /* best-effort extra source — the leave grid is the main one */ }

            foreach (var monday in DistinctMondaysInRange(monthStart, monthEnd))
            {
                try
                {
                    var html = await http.GetStringAsync($"pracoviste.php?akce=ukazpracoviste&datum={monday:yyyyMMdd}", ct);
                    foreach (var entry in OpicentrumParsing.ParsePracovisteWeek(html))
                        Add(entry.PersonName);
                }
                catch (HttpRequestException) { /* best-effort per week */ }
            }
        }, ct);

        return names.Values.OrderBy(n => n, StringComparer.Create(Czech, ignoreCase: true)).ToList();
    }

    /// <inheritdoc cref="IOpicentrumSyncService.FetchWorkplaceNamesAsync"/>
    public async Task<IReadOnlyList<string>> FetchWorkplaceNamesAsync(DateOnly weekOf, CancellationToken ct = default)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);

        await WithSessionAsync(async http =>
        {
            // Exactly one week (the one containing weekOf) — this is "a glance at the whole roster
            // right now", not a historical crawl like FetchStaffNamesAsync's month-wide sweep.
            foreach (var monday in DistinctMondaysInRange(weekOf, weekOf))
            {
                var html = await http.GetStringAsync($"pracoviste.php?akce=ukazpracoviste&datum={monday:yyyyMMdd}", ct);
                foreach (var entry in OpicentrumParsing.ParsePracovisteWeek(html))
                {
                    var name = entry.WorkplaceName.Trim();
                    if (name.Length == 0) continue;
                    names.TryAdd(name.ToUpperInvariant(), name);
                }
            }
        }, ct);

        return names.Values.OrderBy(n => n, StringComparer.Create(Czech, ignoreCase: true)).ToList();
    }

    /// <inheritdoc cref="IOpicentrumSyncService.FetchWorkplaceNamesForDateAsync"/>
    public Task<IReadOnlyList<string>> FetchWorkplaceNamesForDateAsync(DateOnly date, CancellationToken ct = default) =>
        WithSessionAsync<IReadOnlyList<string>>(async http =>
        {
            var monday = StartOfWeek(date);
            var html = await http.GetStringAsync($"pracoviste.php?akce=ukazpracoviste&datum={monday:yyyyMMdd}", ct);
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in OpicentrumParsing.ParsePracovisteWeek(html).Where(e => e.Date == date))
            {
                var name = entry.WorkplaceName.Trim();
                if (name.Length == 0) continue;
                names.TryAdd(name.ToUpperInvariant(), name);
            }
            return names.Values.OrderBy(n => n, StringComparer.Create(Czech, ignoreCase: true)).ToList();
        }, ct);

    /// <inheritdoc cref="IOpicentrumSyncService.FetchFullRosterBoardAsync"/>
    public Task<OpicentrumRosterBoardSnapshot> FetchFullRosterBoardAsync(DateOnly weekOf, CancellationToken ct = default) =>
        WithSessionAsync(async http =>
        {
            var monday = StartOfWeek(weekOf);
            var html = await http.GetStringAsync($"pracoviste.php?akce=ukazpracoviste&datum={monday:yyyyMMdd}", ct);
            var entries = OpicentrumParsing.ParsePracovisteWeek(html);

            // The board pages between weeks (2026-10-24): should the site answer a week it has no roster for with
            // some other week's page, show nothing rather than that week's days under this week's label.
            var sunday = monday.AddDays(6);
            if (!entries.Any(e => e.Date >= monday && e.Date <= sunday)) entries = [];

            // WorkplaceId is only present on editor-rights accounts (same caveat as PersonId — see
            // OpicentrumParsing's remarks); -1 ("unknown") lets a name that never carried one still
            // render on the board, just without a working move target for it.
            var idByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries)
                if (e.WorkplaceId is { } wid)
                    idByName.TryAdd(e.WorkplaceName, wid);

            var days = entries
                .GroupBy(e => e.Date)
                .OrderBy(g => g.Key)
                .Select(dayGroup => new OpicentrumRosterDay(
                    dayGroup.Key,
                    // GroupBy keeps first-appearance order, and the entries come out row by row, so
                    // the workplaces stay in the order Opicentrum itself lists them (2026-10-22).
                    dayGroup
                        .GroupBy(e => e.WorkplaceName, StringComparer.OrdinalIgnoreCase)
                        .Select(wpGroup => new OpicentrumRosterWorkplace(
                            idByName.GetValueOrDefault(wpGroup.Key, -1),
                            wpGroup.Key,
                            wpGroup.Select(e => new OpicentrumRosterPerson(e.PersonId ?? -1, e.PersonName)).ToList()))
                        .ToList()))
                .ToList();

            return new OpicentrumRosterBoardSnapshot(monday, DateTimeOffset.UtcNow, days);
        }, ct);

    /// <inheritdoc cref="IOpicentrumSyncService.MoveRosterPersonAsync"/>
    public async Task<OpicentrumMoveResult> MoveRosterPersonAsync(DateOnly date, int personId, int sourceWorkplaceId, int targetWorkplaceId, bool keepSourceAssignment, CancellationToken ct = default)
    {
        var usernameBytes = await _vault.RetrieveSecretAsync(OpicentrumVaultKeys.Username, ct);
        var passwordBytes = await _vault.RetrieveSecretAsync(OpicentrumVaultKeys.Password, ct);
        if (usernameBytes is null || passwordBytes is null)
            return new OpicentrumMoveResult(OpicentrumMoveStatus.LoginFailed, "Nejprve uložte přihlašovací údaje do Opicentra.");

        using var http = CreateSessionClient(BaseUrl);

        await LoginGate.WaitAsync(ct);
        try
        {
            if (await LoginAsync(http, Encoding.UTF8.GetString(usernameBytes), Encoding.UTF8.GetString(passwordBytes), ct) is null)
                return new OpicentrumMoveResult(OpicentrumMoveStatus.LoginFailed, "Přihlášení do Opicentra se nezdařilo — zkontrolujte uživatelské jméno a heslo.");

            // Reverse-engineered live 2026-10-21 from the real roster editor's onmousedown/onmouseup
            // handlers (user's own browser session, pasted into chat) — see this method's own
            // IOpicentrumSyncService doc comment. NEZAŘAZENÍ (999) always uses the site's own
            // hardcoded action code, regardless of which mouse button a real drag would have used.
            var akce = targetWorkplaceId == 999 ? "666" : (keepSourceAssignment ? "2" : "0");
            var url = $"pracoviste.php?akce={akce}&datum={date:yyyyMMdd}&sal1={sourceWorkplaceId}&idl={personId}&sal2={targetWorkplaceId}";
            using var response = await http.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();

            // Confirm by re-fetching, same discipline as PushNoteAsync — a 200 here proves nothing on
            // its own (the site always returns 200).
            var confirmHtml = await http.GetStringAsync($"pracoviste.php?akce=ukazpracoviste&datum={StartOfWeek(date):yyyyMMdd}", ct);
            var confirmEntries = OpicentrumParsing.ParsePracovisteWeek(confirmHtml).Where(e => e.Date == date).ToList();
            var nowAtTarget = confirmEntries.Any(e => e.PersonId == personId && e.WorkplaceId == targetWorkplaceId);
            var stillAtSource = confirmEntries.Any(e => e.PersonId == personId && e.WorkplaceId == sourceWorkplaceId);
            var confirmed = keepSourceAssignment ? nowAtTarget && stillAtSource : nowAtTarget && !stillAtSource;

            return confirmed
                ? new OpicentrumMoveResult(OpicentrumMoveStatus.Success, null)
                : new OpicentrumMoveResult(OpicentrumMoveStatus.NotConfirmed, "Požadavek byl odeslán, ale změna se na webu neprojevila — zkontrolujte to prosím ručně.");
        }
        catch (Exception ex)
        {
            return new OpicentrumMoveResult(OpicentrumMoveStatus.NotConfirmed, ex.Message);
        }
        finally
        {
            LoginGate.Release();
        }
    }

    /// <inheritdoc cref="IOpicentrumSyncService.FetchVolnoForMonthAsync"/>
    public Task<OpicentrumVolnoSnapshot> FetchVolnoForMonthAsync(DateOnly month, CancellationToken ct = default) =>
        WithSessionAsync(async http =>
        {
            // One fetch of the whole monthly grid, then ONE precompiled regex pass over every person's
            // row (2026-10-22 — it used to build a fresh Regex per person, ~58 of them, each re-scanning
            // the whole page). SpravavolnaCellRegex then splits each row's day cells, the same way
            // SyncAsync does for just myId. No extra HTTP calls per person.
            var html = await http.GetStringAsync($"spravavolna.php?akce=ukazvolno&rok={month.Year}&mesic={month.Month}", ct);
            var daysInMonth = DateTime.DaysInMonth(month.Year, month.Month);

            var people = new List<OpicentrumVolnoPerson>();
            foreach (Match rowMatch in LeaveGridRowRegex().Matches(html))
            {
                var personId = int.Parse(rowMatch.Groups["osoba"].Value, CultureInfo.InvariantCulture);
                var personName = WebUtility.HtmlDecode(rowMatch.Groups["name"].Value).Trim();
                if (personName.Length == 0) continue;

                var entries = new List<OpicentrumVolnoEntry>();
                var day = 1;
                foreach (Match cellMatch in SpravavolnaCellRegex().Matches(rowMatch.Groups["cells"].Value))
                {
                    if (day > daysInMonth) break;
                    var date = new DateOnly(month.Year, month.Month, day);
                    day++;

                    var rawCode = WebUtility.HtmlDecode(cellMatch.Groups["code"].Value).Trim();
                    if (string.IsNullOrEmpty(rawCode) || rawCode == "--") continue; // no data / "not in rotation"

                    var lettersMatch = LeadingLettersRegex().Match(rawCode);
                    var code = lettersMatch.Success ? lettersMatch.Value : rawCode;
                    var mappedType = KnownLeaveCodes.GetValueOrDefault(code, AssignmentType.Other);
                    entries.Add(new OpicentrumVolnoEntry(date, rawCode, mappedType));
                }

                if (entries.Count > 0)
                    people.Add(new OpicentrumVolnoPerson(personId, personName, entries));
            }

            return new OpicentrumVolnoSnapshot(month.Year, month.Month, DateTimeOffset.UtcNow, people);
        }, ct);

    /// <inheritdoc cref="IOpicentrumSyncService.FetchDutiesForMonthAsync"/>
    /// <remarks>Same page and column/row/cell parsing as <see cref="MergeSluzbyAsync"/>, for everyone and the whole month.</remarks>
    public Task<OpicentrumDutySnapshot> FetchDutiesForMonthAsync(DateOnly month, CancellationToken ct = default) =>
        WithSessionAsync(async http =>
        {
            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["mesic"] = month.Month.ToString(CultureInfo.InvariantCulture),
                ["rok"] = month.Year.ToString(CultureInfo.InvariantCulture),
            });
            using var response = await http.PostAsync("sluzby7.php?akce=ukazsluzby", form, ct);
            var html = await response.Content.ReadAsStringAsync(ct);

            var entries = new List<OpicentrumDutyEntry>();
            var columns = SluzbyColumnRegex().Matches(html).Select(m => WebUtility.HtmlDecode(m.Groups["name"].Value).Trim()).ToList();
            foreach (Match rowMatch in SluzbyRowRegex().Matches(html))
            {
                if (columns.Count == 0) break;
                if (!DateOnly.TryParseExact(rowMatch.Groups["date"].Value, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;
                if (date.Year != month.Year || date.Month != month.Month) continue;

                var cellIndex = 0;
                foreach (Match cellMatch in SluzbyCellRegex().Matches(rowMatch.Value))
                {
                    if (cellIndex >= columns.Count) break;
                    var name = WebUtility.HtmlDecode(StripTags(cellMatch.Groups["name"].Value)).Replace('\u00A0', ' ').Trim();
                    if (name.Any(char.IsLetter))
                        entries.Add(new OpicentrumDutyEntry(date, columns[cellIndex], name));
                    cellIndex++;
                }
            }
            return new OpicentrumDutySnapshot(month.Year, month.Month, DateTimeOffset.UtcNow, entries);
        }, ct);
}
