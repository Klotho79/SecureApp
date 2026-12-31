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
/// "Odpolední směny" half of <see cref="OpicentrumSyncService"/> (2026-12-31 code-quality split, Option A
/// finding #5 — purely organizational, no behavior change): the two self-signup afternoon duty columns
/// on odpoledky.php (Sály a ARIM, Roboti bonus), their shared caching, and the HTML scraping/command
/// plumbing specific to that one page. Everything else (credentials, the main Rozpis sync, roster/duty
/// fetches, note push) stays in the other files.
/// </summary>
public sealed partial class OpicentrumSyncService
{
    /// <inheritdoc cref="IOpicentrumSyncService.AssignRoboticOperativaAsync"/>
    /// <remarks>
    /// odpoledky.php's table has one row per day (a <c>&lt;b&gt;dd.MM.yyyy&lt;/b&gt;</c> label) and three
    /// cells after it — Sály a ARIM 13-19 h, Laloky a cévy, Roboti bonus, in that fixed order (reverse-
    /// engineered live 2026-12-10 from the user's own browser session — see this interface method's own
    /// remarks). The row is isolated as the HTML between this date's label and the next one (cheaper and
    /// safer than a document-wide greedy &lt;tr&gt; regex over a page with unrelated nested layout
    /// tables), then its 3rd cell is scanned for a candidate-picker entry whose visible name matches
    /// <paramref name="personName"/> (<see cref="OpicentrumParsing.NamesMatch"/> — same fuzzy match used
    /// for every other Opicentrum name comparison in this class).
    ///
    /// Only the current month is requested — <c>akce=ukazodpoledky</c> with no month/year parameters.
    /// Whether (and how) the page accepts an explicit month was never confirmed in the browser session
    /// this was reverse-engineered from, so a <paramref name="date"/> outside the current month returns
    /// <see cref="OpicentrumAfternoonAssignStatus.DateNotFound"/> rather than guessing a URL shape that
    /// might silently mis-save under today's month instead of failing loudly.
    /// </remarks>
    public Task<OpicentrumAfternoonAssignResult> AssignRoboticOperativaAsync(DateOnly date, string personName, CancellationToken ct = default)
        => AssignOdpoledkyAsync(date, personName, columnIndex: 2, ct);

    /// <inheritdoc cref="IOpicentrumSyncService.AssignSalyArimAfternoonAsync"/>
    public Task<OpicentrumAfternoonAssignResult> AssignSalyArimAfternoonAsync(DateOnly date, string personName, CancellationToken ct = default)
        => AssignOdpoledkyAsync(date, personName, columnIndex: 0, ct);

    /// <inheritdoc cref="IOpicentrumSyncService.ReleaseRoboticOperativaAsync"/>
    public Task<OpicentrumAfternoonAssignResult> ReleaseRoboticOperativaAsync(DateOnly date, string personName, CancellationToken ct = default)
        => ReleaseOdpoledkyAsync(date, personName, columnIndex: 2, ct);

    /// <inheritdoc cref="IOpicentrumSyncService.ReleaseSalyArimAfternoonAsync"/>
    public Task<OpicentrumAfternoonAssignResult> ReleaseSalyArimAfternoonAsync(DateOnly date, string personName, CancellationToken ct = default)
        => ReleaseOdpoledkyAsync(date, personName, columnIndex: 0, ct);

    private async Task<OpicentrumAfternoonAssignResult> ReleaseOdpoledkyAsync(DateOnly date, string personName, int columnIndex, CancellationToken ct)
    {
        var usernameBytes = await _vault.RetrieveSecretAsync(OpicentrumVaultKeys.Username, ct);
        var passwordBytes = await _vault.RetrieveSecretAsync(OpicentrumVaultKeys.Password, ct);
        if (usernameBytes is null || passwordBytes is null)
            return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.LoginFailed, "Nejprve uložte přihlašovací údaje do Opicentra.");

        using var http = CreateSessionClient(BaseUrl);

        await LoginGate.WaitAsync(ct);
        try
        {
            if (await LoginAsync(http, Encoding.UTF8.GetString(usernameBytes), Encoding.UTF8.GetString(passwordBytes), ct) is not { } accountName)
                return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.LoginFailed, "Přihlášení do Opicentra se nezdařilo.");

            var html = await http.GetStringAsync(OdpoledkyUrl(date), ct);
            if (OdpoledkyRowCells(html, date) is not { } cells || cells.Count <= columnIndex)
                return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.DateNotFound, $"{date:dd.MM.yyyy} nebyl na odpoledky.php nalezen.");

            var cell = cells[columnIndex];
            var shown = WebUtility.HtmlDecode(StripTags(cell)).Trim();
            // The command names nobody: it frees whoever is in the cell. So it is only sent while that is the person asked about.
            if (!OpicentrumParsing.NamesMatch(shown, personName))
                return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.Success, null);

            string commandBody;
            // On a day of the logged-in account the cell carries its own sign-off link (title "nabídnout odpoledku ostatním", seen 2026-12-18).
            var link = Regex.Match(cell, @"akce=uvolnitodpoledku[^""'\s<>]*", RegexOptions.None, TimeSpan.FromSeconds(5));
            if (link.Success)
            {
                using var response = await http.GetAsync("odpoledky.php?" + WebUtility.HtmlDecode(link.Value), ct);
                response.EnsureSuccessStatusCode();
                commandBody = await response.Content.ReadAsStringAsync(ct);
            }
            else
            {
                // Someone else's day, for an account with edit rights: the "Nabídnout" button under the list of people (opened by the pencil) is a
                // POST of person 998. Opening the pencil is safe only for such an account (for any other it takes the day for its owner).
                var idMatch = Regex.Match(cell, @"akce=obsaditodpoledku&idsluzby=(\d+)", RegexOptions.None, TimeSpan.FromSeconds(5));
                if (!idMatch.Success || Microsoft.Maui.Storage.Preferences.Default.Get(PickerAccountPreference, string.Empty) != accountName)
                    return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.NoEditAccess, "Tento Opicentrum účet u dne nenabízí uvolnění („Nabídnout“).");

                var idSluzby = int.Parse(idMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                var openBody = await http.GetStringAsync($"odpoledky.php?akce=obsaditodpoledku&idsluzby={idSluzby}", ct);
                if (!openBody.Contains($"akce=priraditodpoledku&idsluzby={idSluzby}&idslouzici={OfferPersonId}", StringComparison.Ordinal))
                    return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.NoEditAccess, "Opicentrum nenabídlo tlačítko „Nabídnout“.");
                using var offer = await http.PostAsync($"odpoledky.php?akce=priraditodpoledku&idsluzby={idSluzby}&idslouzici={OfferPersonId}", new FormUrlEncodedContent(new Dictionary<string, string>()), ct);
                offer.EnsureSuccessStatusCode();
                commandBody = await offer.Content.ReadAsStringAsync(ct);
            }

            var confirmHtml = await http.GetStringAsync(OdpoledkyUrl(date), ct);
            var confirmCells = OdpoledkyRowCells(confirmHtml, date);
            var shownAfter = confirmCells is not null && confirmCells.Count > columnIndex
                ? WebUtility.HtmlDecode(StripTags(confirmCells[columnIndex])).Trim()
                : null;
            if (shownAfter is not null && !OpicentrumParsing.NamesMatch(shownAfter, personName))
                return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.Success, null);

            Infrastructure.AppLog.Event("opicentrum.odpoledky-unconfirmed",
                ("column", columnIndex), ("command", "uvolnitodpoledku"),
                ("reply", Truncate(Regex.Replace(WebUtility.HtmlDecode(StripTags(commandBody)), @"\s+", " ").Trim(), 160)),
                ("cellBefore", Truncate(Regex.Replace(shown, @"\s+", " "), 60)),
                ("cellAfter", Truncate(Regex.Replace(shownAfter ?? "(no row)", @"\s+", " "), 60)),
                ("shapesAfter", confirmCells is not null && confirmCells.Count > columnIndex ? ActionShapes(confirmCells[columnIndex]) : ""));
            return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.NotConfirmed, "Uvolnění bylo odesláno, ale jméno na webu zůstalo.");
        }
        catch (Exception ex)
        {
            return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.Failed, ex.Message);
        }
        finally
        {
            lock (SalyArimCacheLock) _salyArimCache.Clear();
            LoginGate.Release();
        }
    }

    private async Task<OpicentrumAfternoonAssignResult> AssignOdpoledkyAsync(DateOnly date, string personName, int columnIndex, CancellationToken ct)
    {
        var usernameBytes = await _vault.RetrieveSecretAsync(OpicentrumVaultKeys.Username, ct);
        var passwordBytes = await _vault.RetrieveSecretAsync(OpicentrumVaultKeys.Password, ct);
        if (usernameBytes is null || passwordBytes is null)
            return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.LoginFailed, "Nejprve uložte přihlašovací údaje do Opicentra.");

        using var http = CreateSessionClient(BaseUrl);

        await LoginGate.WaitAsync(ct);
        try
        {
            if (await LoginAsync(http, Encoding.UTF8.GetString(usernameBytes), Encoding.UTF8.GetString(passwordBytes), ct) is not { } accountName)
                return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.LoginFailed, "Přihlášení do Opicentra se nezdařilo.");

            var html = await http.GetStringAsync(OdpoledkyUrl(date), ct);
            var cell = FindOdpoledkyCell(html, date, columnIndex);
            if (cell is null)
                return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.DateNotFound, $"{date:dd.MM.yyyy} nebyl na odpoledky.php nalezen.");

            var candidate = cell.Value.Candidates.FirstOrDefault(c => OpicentrumParsing.NamesMatch(c.Name, personName));
            var own = OpicentrumParsing.NamesMatch(accountName, personName);
            var command = "priraditodpoledku";
            string commandBody;
            if (candidate.Name is not null)
            {
                // The page itself carried the list of people in the cell.
                using var response = await http.GetAsync($"odpoledky.php?akce=priraditodpoledku&idsluzby={cell.Value.IdSluzby}&idslouzici={candidate.IdSlouzici}", ct);
                response.EnsureSuccessStatusCode();
                commandBody = await response.Content.ReadAsStringAsync(ct);
            }
            else
            {
                if (cell.Value.Candidates.Count > 0)
                    return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.PersonNotFound, $"„{personName}“ nebyl mezi kandidáty na odpoledky.php nalezen.");

                // The pencil ("obsadit") writes nothing for an account with edit rights — it opens a page with the list of people, and the choice
                // is a second request (2026-12-18, read from the live page; before this the app sent only the first one and nothing was ever
                // written). For every other account the pencil takes the day for the account's own owner at once. So it must not be sent for
                // somebody else's name unless this account is already known to get the list (seen once, remembered), or it would put the
                // account's owner on that person's day.
                var knownPicker = Microsoft.Maui.Storage.Preferences.Default.Get(PickerAccountPreference, string.Empty) == accountName;
                if (!own && !knownPicker)
                    return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.NoEditAccess, "Tento Opicentrum účet nemá na odpoledky.php práva přiřazovat konkrétní osobu.");

                using var open = await http.GetAsync($"odpoledky.php?akce=obsaditodpoledku&idsluzby={cell.Value.IdSluzby}", ct);
                open.EnsureSuccessStatusCode();
                var openBody = await open.Content.ReadAsStringAsync(ct);
                var people = PickerPeople(openBody, cell.Value.IdSluzby);
                if (people.Count > 0)
                {
                    Microsoft.Maui.Storage.Preferences.Default.Set(PickerAccountPreference, accountName);
                    var pick = people.FirstOrDefault(p => OpicentrumParsing.NamesMatch(p.Name, personName));
                    if (pick.Name is null)
                        return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.PersonNotFound, $"„{personName}“ nebyl v seznamu na odpoledky.php nalezen.");
                    using var chosen = await http.GetAsync($"odpoledky.php?akce=priraditodpoledku&idsluzby={cell.Value.IdSluzby}&idslouzici={pick.IdSlouzici}", ct);
                    chosen.EnsureSuccessStatusCode();
                    commandBody = await chosen.Content.ReadAsStringAsync(ct);
                }
                else
                {
                    command = "obsaditodpoledku";
                    commandBody = openBody;
                    if (!own)
                        return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.Failed, "Opicentrum nenabídl seznam jmen; den mohl být obsazen přihlášeným účtem.");
                }
            }

            // Confirm by re-fetching, same discipline as MoveRosterPersonAsync/PushNoteAsync — a 200 proves nothing on its own.
            var confirmHtml = await http.GetStringAsync(OdpoledkyUrl(date), ct);
            // Read the cell's text, not its links: once taken, an ordinary account may get no link in it any more.
            var confirmCells = OdpoledkyRowCells(confirmHtml, date);
            var shownAfter = confirmCells is not null && confirmCells.Count > columnIndex
                ? WebUtility.HtmlDecode(StripTags(confirmCells[columnIndex])).Trim()
                : null;
            if (shownAfter is not null && OpicentrumParsing.NamesMatch(shownAfter, personName))
                return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.Success, null);

            // Why the page ignored the request is not visible from the outside (2026-12-18: robot days sent from the owner's own account were not
            // taken), so keep what Opicentrum answered and what the cell shows afterwards — visible text only, short, no ids.
            Infrastructure.AppLog.Event("opicentrum.odpoledky-unconfirmed",
                ("column", columnIndex), ("command", command),
                ("reply", Truncate(Regex.Replace(WebUtility.HtmlDecode(StripTags(commandBody)), @"\s+", " ").Trim(), 160)),
                ("cellBefore", Truncate(Regex.Replace(cell.Value.State, @"\s+", " "), 60)),
                ("cellAfter", Truncate(Regex.Replace(shownAfter ?? "(no row)", @"\s+", " "), 60)),
                ("shapesAfter", confirmCells is not null && confirmCells.Count > columnIndex ? ActionShapes(confirmCells[columnIndex]) : ""));
            return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.NotConfirmed, "Požadavek byl odeslán, ale změna se na webu neprojevila — zkontrolujte to prosím ručně.");
        }
        catch (Exception ex)
        {
            return new OpicentrumAfternoonAssignResult(OpicentrumAfternoonAssignStatus.Failed, ex.Message);
        }
        finally
        {
            lock (SalyArimCacheLock) _salyArimCache.Clear(); // whatever the outcome, the next read of the column must see the page as it is now
            LoginGate.Release();
        }
    }

    /// <summary>
    /// Odpoledky.php costs a fresh login plus the page, and it is read from several places at once (the Odpolední směny page on every open, month
    /// change and duty push, and the manager sync that posts it to the relay) — so one read is shared for a short while instead of repeating the
    /// whole login each time (2026-12-16, user: "načítání robotické a odpolední je pomalé a seká se"). A write drops it (see <see cref="AssignOdpoledkyAsync"/>).
    /// </summary>
    private static readonly TimeSpan SalyArimCacheLifetime = TimeSpan.FromSeconds(60);
    private static readonly object SalyArimCacheLock = new();
    // One entry per month: the page takes the month in its address, and the manager sync reads this month and the next one together.
    private static readonly Dictionary<DateOnly, (DateTimeOffset FetchedAtUtc, Task<OdpoledkyColumns> Read)> _salyArimCache = [];

    /// <summary>The month's page. Month and year go in the address (found 2026-12-18 from the page's own form, which sends <c>mesic</c> and <c>rok</c>; without them the page shows the current month).</summary>
    private static string OdpoledkyUrl(DateOnly month) => $"odpoledky.php?akce=ukazodpoledky&rok={month.Year}&mesic={month.Month}";

    private sealed record OdpoledkyColumns(IReadOnlyDictionary<DateOnly, string> SalyArim, IReadOnlyDictionary<DateOnly, string> Robot);

    /// <inheritdoc cref="IOpicentrumSyncService.FetchSalyArimAfternoonAsync"/>
    public async Task<IReadOnlyDictionary<DateOnly, string>> FetchSalyArimAfternoonAsync(DateOnly month, CancellationToken ct = default)
        => (await ReadOdpoledkyAsync(month, ct)).SalyArim;

    public async Task<IReadOnlyDictionary<DateOnly, string>> FetchRoboticOperativaAsync(DateOnly month, CancellationToken ct = default)
        => (await ReadOdpoledkyAsync(month, ct)).Robot;

    private Task<OdpoledkyColumns> ReadOdpoledkyAsync(DateOnly month, CancellationToken ct)
    {
        var key = new DateOnly(month.Year, month.Month, 1);
        Task<OdpoledkyColumns> read;
        lock (SalyArimCacheLock)
        {
            if (_salyArimCache.TryGetValue(key, out var cached) && DateTimeOffset.UtcNow - cached.FetchedAtUtc < SalyArimCacheLifetime
                && !cached.Read.IsFaulted && !cached.Read.IsCanceled)
                return cached.Read;

            // The shared read must not die with the first caller's token — it runs on its own and each caller just stops waiting for it.
            read = FetchOdpoledkyCoreAsync(key, CancellationToken.None);
            _salyArimCache[key] = (DateTimeOffset.UtcNow, read);
        }
        return read.WaitAsync(ct);
    }

    private Task<OdpoledkyColumns> FetchOdpoledkyCoreAsync(DateOnly month, CancellationToken ct) =>
        WithSessionAsync(async http =>
        {
            var html = await http.GetStringAsync(OdpoledkyUrl(month), ct);
            var result = new Dictionary<DateOnly, string>();
            var robot = new Dictionary<DateOnly, string>();
            // Which commands the page offers this account (names only, no ids or people) — how a removal command would be found.
            Infrastructure.AppLog.Event("opicentrum.odpoledky-actions", ("actions", string.Join(",", Regex.Matches(html, "akce=([a-z_]+)", RegexOptions.None, TimeSpan.FromSeconds(5))
                .Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal))), ("shapes", ActionShapes(html)));
            // "VOLNÁ"/"BLOKOVANÁ" mean nobody, not a person called that.
            static string CellPerson(string cellHtml)
            {
                var text = WebUtility.HtmlDecode(StripTags(cellHtml)).Trim();
                return OpicentrumParsing.IsVacantAfternoonCell(text) ? string.Empty : text;
            }

            var dateMatches = Regex.Matches(html, @"<b>(\d{2}\.\d{2}\.\d{4})</b>", RegexOptions.None, TimeSpan.FromSeconds(5));
            for (var i = 0; i < dateMatches.Count; i++)
            {
                if (!DateOnly.TryParseExact(dateMatches[i].Groups[1].Value, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;
                if (date.Year != month.Year || date.Month != month.Month) continue;

                var rowStart = dateMatches[i].Index;
                var rowEnd = i + 1 < dateMatches.Count ? dateMatches[i + 1].Index : html.Length;
                var rowHtml = html[rowStart..rowEnd];

                var cells = Regex.Matches(rowHtml, "<td[^>]*>(.*?)</td>", RegexOptions.Singleline, TimeSpan.FromSeconds(5))
                    .Select(m => m.Groups[1].Value).ToList();
                if (cells.Count < 1) continue;
                // Sály a ARIM, Laloky a cévy, Roboti bonus — same fixed column order as FindOdpoledkyCell.
                result[date] = CellPerson(cells[0]);
                if (cells.Count > 2) robot[date] = CellPerson(cells[2]);
            }
            return new OdpoledkyColumns(result, robot);
        }, ct);

    /// <summary>
    /// The shape of every <c>akce=</c> link in some markup: command name plus the parameter names, never their values (so no ids or people),
    /// e.g. <c>obsaditodpoledku?idsluzby</c>. How a command that was only seen by name (<c>uvolnitodpoledku</c>) is called is learnt from this.
    /// </summary>
    private static string ActionShapes(string html) => string.Join(",", Regex.Matches(html, @"akce=([a-z_]+)((?:&(?:amp;)?[a-z]+=[^&""'\s>]*)*)", RegexOptions.None, TimeSpan.FromSeconds(5))
        .Select(m => m.Groups[1].Value + "?" + string.Join("&", Regex.Matches(m.Groups[2].Value, "[a-z]+(?==)").Select(p => p.Value)))
        .Distinct().Order(StringComparer.Ordinal));

    /// <summary>The Opicentrum account that was seen getting the list of people when opening the pencil — the few accounts with edit rights (2026-12-18, user: only himself, Mana, Gabrhelík and Stibor).</summary>
    private const string PickerAccountPreference = "opicentrum.odpoledky.pickerAccount";

    /// <summary>The two buttons under the list are requests for "person" 998 (Nabídnout = free the duty for others) and 999 (Blokovat); real people have other ids, including ones above 1000.</summary>
    private const int OfferPersonId = 998;

    private const int BlockPersonId = 999;

    /// <summary>The people the page "Obsazení služby … lékařem" offers for one duty: each name is a link <c>priraditodpoledku&amp;idsluzby=N&amp;idslouzici=P</c>; ids 998 ("Nabídnout") and 999 ("Blokovat") are buttons, not people.</summary>
    private static List<OdpoledkyCandidate> PickerPeople(string html, int idSluzby)
    {
        var people = new List<OdpoledkyCandidate>();
        foreach (Match m in Regex.Matches(html, $"akce=priraditodpoledku&idsluzby={idSluzby}&idslouzici=(\\d+)\"[^>]*>(.*?)</a>", RegexOptions.Singleline, TimeSpan.FromSeconds(5)))
        {
            var id = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var name = WebUtility.HtmlDecode(StripTags(m.Groups[2].Value)).Trim();
            if (id is not (OfferPersonId or BlockPersonId) && name.Any(char.IsLetter)) people.Add(new OdpoledkyCandidate(name, id));
        }
        return people;
    }

    private readonly record struct OdpoledkyCandidate(string Name, int IdSlouzici);

    private readonly record struct OdpoledkyCell(int IdSluzby, string State, IReadOnlyList<OdpoledkyCandidate> Candidates);

    /// <summary>Row/cell lookup shared by <see cref="AssignOdpoledkyAsync"/>, for any of the three fixed odpoledky.php columns (0 = Sály a ARIM, 1 = Laloky a cévy, 2 = Roboti bonus).</summary>
    /// <summary>The day's duty cells in the fixed column order, or null when the page has no row for the date.</summary>
    private static List<string>? OdpoledkyRowCells(string html, DateOnly date)
    {
        var label = date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        var dateIdx = html.IndexOf($"<b>{label}</b>", StringComparison.Ordinal);
        if (dateIdx < 0) return null;

        var nextDateMatch = Regex.Match(html[(dateIdx + 1)..], @"<b>\d{2}\.\d{2}\.\d{4}</b>", RegexOptions.None, TimeSpan.FromSeconds(5));
        var rowEnd = nextDateMatch.Success ? dateIdx + 1 + nextDateMatch.Index : html.Length;
        var rowHtml = html[dateIdx..rowEnd];

        var cells = Regex.Matches(rowHtml, "<td[^>]*>(.*?)</td>", RegexOptions.Singleline, TimeSpan.FromSeconds(5))
            .Select(m => m.Groups[1].Value).ToList();
        return cells;
    }

    private static OdpoledkyCell? FindOdpoledkyCell(string html, DateOnly date, int columnIndex)
    {
        if (OdpoledkyRowCells(html, date) is not { } cells) return null;
        if (cells.Count <= columnIndex) return null;
        var cell = cells[columnIndex]; // Sály a ARIM, Laloky a cévy, Roboti bonus — in that fixed column order.

        var idMatch = Regex.Match(cell, "akce=obsaditodpoledku&idsluzby=(\\d+)", RegexOptions.None, TimeSpan.FromSeconds(5));
        if (!idMatch.Success) return null;
        var idSluzby = int.Parse(idMatch.Groups[1].Value, CultureInfo.InvariantCulture);

        var state = WebUtility.HtmlDecode(StripTags(cell)).Trim();

        var candidates = new List<OdpoledkyCandidate>();
        foreach (Match m in Regex.Matches(cell, "akce=priraditodpoledku&idsluzby=\\d+&idslouzici=(\\d+)\"[^>]*>([^<]*)<", RegexOptions.None, TimeSpan.FromSeconds(5)))
        {
            var name = WebUtility.HtmlDecode(m.Groups[2].Value).Trim();
            if (name.Length > 0 && name.Any(char.IsLetter))
                candidates.Add(new OdpoledkyCandidate(name, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)));
        }

        return new OdpoledkyCell(idSluzby, state, candidates);
    }
}
