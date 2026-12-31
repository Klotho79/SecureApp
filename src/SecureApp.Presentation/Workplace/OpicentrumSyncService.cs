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

/// <inheritdoc cref="IOpicentrumSyncService"/>
/// <remarks>
/// opicentrum.cz/ARO is a plain phpRS site (no API) — this scrapes three of its pages with regex, not
/// a proper HTML parser: the markup is old, hand-templated, and structurally regular enough (and
/// adding an HTML-parsing NuGet dependency for three page shapes felt like the wrong tradeoff). Login
/// is a simple POST (readers.php, fields rjmeno/rheslo/akce=quicklog, no CSRF token) — see
/// IOpicentrumSyncService's own remarks for why the credential itself never passes through chat/dev
/// tooling. A fresh HttpClient+CookieContainer is used per sync call rather than a persistent session,
/// since sync only runs once per Rozpis page open (the user's own explicit choice) — the extra login
/// round-trip is cheap relative to that.
///
/// Three sources, in precedence order (later overwrites earlier for the same date):
/// 1. pracoviste.php (weekly, per-room) → AssignmentType.Work, WorkplaceName = the room's own label.
/// 2. sluzby7.php (monthly, 7 on-call slots) → AssignmentType.OnCall, WorkplaceName = the slot's own label.
/// 3. spravavolna.php (monthly, per-person leave grid) → confidently mapped codes (ŘD→Vacation,
///    PN/PL→SickLeave, SC→BusinessTrip, VV/NV/PS→DayOff — see <see cref="KnownLeaveCodes"/> for the
///    user-confirmed meaning of each) or AssignmentType.Other with the raw code kept in the Note (any
///    code this class doesn't confidently recognize — safe/transparent/correctable rather than
///    guessing wrong). "--" and empty cells are skipped — read as "not in the on-call rotation that
///    day", not an absence.
///
/// 2026-09-21 correction: "PS" used to be skipped outright here on the assumption it was just a
/// same-day on-call-pool marker sluzby7.php already covers more precisely. Live diagnostic logging
/// against the real account proved that wrong — "PS" actually lands on the day AFTER a duty, not the
/// duty day itself (confirmed: 2026-09-08 had the real on-call shift per sluzby7.php, but the raw
/// spravavolna.php code was empty that day and "PS" on 2026-09-09 instead), and the user confirmed it
/// stands for "po službě" (the mandatory rest day after on-call) — so it's now mapped to DayOff like
/// VV/NV, not skipped.
///
/// pracoviste.php is parsed by <see cref="OpicentrumParsing.ParsePracovisteWeek"/>, matching people by
/// name (see its remarks for why not by the roster editor's person-id attributes). Its "NEPŘÍTOMNÍ"
/// (absent) row is skipped — spravavolna.php's own leave record is the source of truth for absence.
/// </remarks>
public sealed partial class OpicentrumSyncService : IOpicentrumSyncService
{
    private const string BaseUrl = "https://opicentrum.cz/ARO/";
    private const string NurseBaseUrl = "https://opicentrum.cz/AROS/";

    /// <summary>
    /// .NET's default HttpClient User-Agent on Android is "Dalvik/2.1.0 (...)" — the site sniffs this
    /// and serves a "Stránka vyžaduje Javascript, použijte Chrome" fallback page instead of real content
    /// (confirmed 2026-09-22 via a live full-response dump on pozadavky.php: it's a plain User-Agent
    /// substring check, not a real JS check). A normal desktop Chrome UA string sails through. Used on
    /// EVERY HttpClient this class creates, including <see cref="SyncAsync"/>'s — 2026-09-22 correction:
    /// this was briefly scoped to <see cref="PushNoteAsync"/> only, on the guess that SyncAsync's three
    /// read-only pages were fine under the plain Dalvik UA and broke under this one instead. That guess
    /// was wrong: reverting it made SyncAsync's own <see cref="LoginAsync"/> welcome-check (which GETs
    /// pracoviste.php looking for "Vítej ...") start failing under the reverted-to-Dalvik UA while
    /// PushNoteAsync's identical login kept succeeding under the Chrome UA — proving the UA gate isn't
    /// pozadavky.php-specific, it's site-wide (pracoviste.php included), so every request this class
    /// makes needs it.
    /// </summary>
    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";

    /// <summary>User-confirmed meaning of each code, 2026-09-21 (their own hospital's ARO instance — not a generic Czech labor-law standard, don't assume these transfer to another Opicentrum deployment): ŘD = řádná dovolená (regular vacation), PN = pracovní neschopnost (sick leave), SC = služební cesta (business trip), PL = lékař (doctor's appointment during a shift — mapped to SickLeave, the user's own call), VV = volno po službě (mandatory rest day after an on-call shift), NV = náhradní volno (compensatory time off), PS = po službě (the rest day the day AFTER an on-call duty — confirmed via live diagnostic logging that it lands on the following day, not the duty day itself; see this class's own remarks) — VV/NV/PS all map to DayOff, the closest existing type; none is distinguished from plain DayOff today.</summary>
    private static readonly Dictionary<string, AssignmentType> KnownLeaveCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ŘD"] = AssignmentType.Vacation,
        ["PN"] = AssignmentType.SickLeave,
        ["SC"] = AssignmentType.BusinessTrip,
        ["PL"] = AssignmentType.SickLeave,
        ["VV"] = AssignmentType.DayOff,
        ["NV"] = AssignmentType.DayOff,
        ["PS"] = AssignmentType.DayOff,
    };

    /// <summary>
    /// The site can only handle one active login per account at a time — two near-simultaneous logins
    /// (confirmed live 2026-09-22, in two different shapes: two concurrent <see cref="SyncAsync"/>
    /// range-syncs racing each other, AND a <see cref="SyncAsync"/> racing a <see cref="PushNoteAsync"/>)
    /// collide server-side, silently invalidating whichever login's own follow-up request lands second —
    /// that call then sees itself logged out and reports "login failed" even though nothing about it was
    /// actually wrong. A static, class-wide gate (not per-instance — DI lifetime doesn't matter here)
    /// serializes every login this class ever makes, app-wide, so this can't happen again regardless of
    /// which two entry points happen to race.
    /// </summary>
    private static readonly SemaphoreSlim LoginGate = new(1, 1);

    private readonly ISecureVaultKeyStore _vault;
    private readonly IWorkAssignmentRepository _assignmentRepository;
    private readonly INotificationRepository _notificationRepository;
    private readonly ICurrentUserService _currentUserService;

    private readonly INativeNotificationService _nativeNotificationService;

    // 2026-10-17, user's own ask ("upozorneni ne pokazde a poprve" — a repeatedly-failing sync must
    // not re-notify on every single Rozpis page open, only the FIRST failure of a streak) — reset to
    // false the moment a sync actually succeeds (see SyncAsync's WriteBackAsync return), so the next
    // failure after a recovery is treated as a fresh "first" failure again.
    private bool _hasNotifiedSyncFailure;

    public OpicentrumSyncService(ISecureVaultKeyStore vault, IWorkAssignmentRepository assignmentRepository, INotificationRepository notificationRepository, ICurrentUserService currentUserService, INativeNotificationService nativeNotificationService)
    {
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _assignmentRepository = assignmentRepository ?? throw new ArgumentNullException(nameof(assignmentRepository));
        _notificationRepository = notificationRepository ?? throw new ArgumentNullException(nameof(notificationRepository));
        _currentUserService = currentUserService ?? throw new ArgumentNullException(nameof(currentUserService));
        _nativeNotificationService = nativeNotificationService ?? throw new ArgumentNullException(nameof(nativeNotificationService));
    }

    /// <summary>See <see cref="_hasNotifiedSyncFailure"/>'s own remarks — swallows every notify after the first in an ongoing failure streak.</summary>
    private async Task NotifySyncFailureOnceAsync(string error, CancellationToken ct)
    {
        if (_hasNotifiedSyncFailure) return;
        _hasNotifiedSyncFailure = true;
        await NotificationPublisher.PublishSystemWarningAsync(_notificationRepository, _currentUserService, "Synchronizace rozpisu selhala", error, ct: ct);
    }

    public async Task<bool> HasCredentialsAsync(CancellationToken ct = default)
        => await _vault.RetrieveSecretAsync(OpicentrumVaultKeys.Username, ct) is not null;

    public async Task SetCredentialsAsync(string username, string password, CancellationToken ct = default)
    {
        await _vault.StoreSecretAsync(OpicentrumVaultKeys.Username, Encoding.UTF8.GetBytes(username), ct);
        await _vault.StoreSecretAsync(OpicentrumVaultKeys.Password, Encoding.UTF8.GetBytes(password), ct);
    }

    public async Task ClearCredentialsAsync(CancellationToken ct = default)
    {
        await _vault.RemoveSecretAsync(OpicentrumVaultKeys.Username, ct);
        await _vault.RemoveSecretAsync(OpicentrumVaultKeys.Password, ct);
    }

    public async Task<bool> HasNurseCredentialsAsync(CancellationToken ct = default)
        => await _vault.RetrieveSecretAsync(OpicentrumVaultKeys.NurseUsername, ct) is not null;

    public async Task SetNurseCredentialsAsync(string username, string password, CancellationToken ct = default)
    {
        await _vault.StoreSecretAsync(OpicentrumVaultKeys.NurseUsername, Encoding.UTF8.GetBytes(username), ct);
        await _vault.StoreSecretAsync(OpicentrumVaultKeys.NursePassword, Encoding.UTF8.GetBytes(password), ct);
    }

    public async Task ClearNurseCredentialsAsync(CancellationToken ct = default)
    {
        await _vault.RemoveSecretAsync(OpicentrumVaultKeys.NurseUsername, ct);
        await _vault.RemoveSecretAsync(OpicentrumVaultKeys.NursePassword, ct);
    }

    public async Task<OpicentrumSyncResult> SyncAsync(DateOnly rangeStart, DateOnly rangeEnd, CancellationToken ct = default)
    {
        var usernameBytes = await _vault.RetrieveSecretAsync(OpicentrumVaultKeys.Username, ct);
        var passwordBytes = await _vault.RetrieveSecretAsync(OpicentrumVaultKeys.Password, ct);
        if (usernameBytes is null || passwordBytes is null)
            return OpicentrumSyncResult.NotConfigured;

        var username = Encoding.UTF8.GetString(usernameBytes);
        var password = Encoding.UTF8.GetString(passwordBytes);

        using var http = CreateSessionClient(BaseUrl);

        // 2026-10-16, user's own ask ("prisla hlaska... bylo by dobre blizzsi info vice zachytnych
        // bodu aby to nebylo tak anonymni" — a sync-failure notification was too generic to tell what
        // actually broke): every step below updates `stage`, so a failure anywhere names WHICH step
        // it was in, not just a bare exception message.
        var stage = "přihlášení";

        // 2026-10-24: per-stage timing, logged once in the finally below (metric "opicentrum.sync"), so the
        // slow part of a sync can be read from a device's own uploaded metrics instead of guessed.
        var total = System.Diagnostics.Stopwatch.StartNew();
        var stageSw = System.Diagnostics.Stopwatch.StartNew();
        var timings = new StringBuilder();
        void StageDone(string name)
        {
            timings.Append(timings.Length > 0 ? "," : "").Append(name).Append('=').Append((int)stageSw.ElapsedMilliseconds);
            stageSw.Restart();
        }

        var gateSw = System.Diagnostics.Stopwatch.StartNew();
        await LoginGate.WaitAsync(ct);
        var gateWaitMs = (int)gateSw.ElapsedMilliseconds;
        stageSw.Restart();
        var ok = false;
        try
        {
            var myName = await LoginAsync(http, username, password, ct);
            StageDone("login");
            if (myName is null)
            {
                const string error = "Přihlášení do Opicentra se nezdařilo — zkontrolujte uživatelské jméno a heslo v Nastavení.";
                await NotifySyncFailureOnceAsync(error, ct);
                return new OpicentrumSyncResult(false, 0, 0, error);
            }

            // Resolving WHICH person we are is the single point everything else hangs off — without an
            // id, pracoviste/sluzby/spravavolna all produce nothing. Two sources, because either can
            // legitimately miss someone: pracoviste.php only lists people ROSTERED in the week being
            // viewed (a new colleague, or anyone off that week, simply is not on it), while
            // spravavolna.php's monthly grid carries a row per person regardless of duty.
            // The id is only needed for spravavolna.php (its rows are keyed by id); pracoviste.php and
            // sluzby7.php are matched by name, so a missing id no longer blanks the whole schedule.
            stage = "zjištění ID osoby";
            var myId = await ResolvePersonIdAsync(http, rangeStart, myName, ct)
                       ?? await ResolvePersonIdFromLeavePageAsync(http, rangeStart, myName, ct);
            StageDone("id");

            // date -> resolved (Type, WorkplaceName, OnCallWorkplaceName) — merge order matches the
            // class-level precedence. OnCallWorkplaceName is an overlay, not a fourth precedence tier —
            // see MergeSluzbyAsync's own remarks for how a day ends up with one.
            var resolved = new Dictionary<DateOnly, (AssignmentType Type, string? WorkplaceName, string? OnCallWorkplaceName)>();

            // A second (or third...) REAL workplace on the same date (2026-10-19, user's own live
            // report: "jsem na 2 pracovištích" — being rostered onto more than one sál the same day is
            // a normal, expected case, not a data glitch). `resolved` can only ever carry one
            // WorkplaceName per date, so every name beyond the first goes here instead and becomes its
            // own extra WorkAssignment row in WriteBackAsync — see that method's own remarks.
            var extraWorkplaces = new Dictionary<DateOnly, List<string>>();

            // Everyone on duty per day, for the widget — collected from the same pages, see DutyRosterStore.
            var onDuty = new Dictionary<DateOnly, List<DutyEntry>>();
            var shifted = new Dictionary<DateOnly, List<DutyEntry>>();

            stage = "stažení pracovišť (pracoviste.php)";
            await MergePracovisteAsync(http, rangeStart, rangeEnd, myName, myId, resolved, extraWorkplaces, shifted, ct);
            StageDone("pracoviste");
            stage = "stažení služeb (sluzby7.php)";
            var seenDutyMonths = new HashSet<(int Year, int Month)>();
            var dutyLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await MergeSluzbyAsync(http, rangeStart, rangeEnd, myName, resolved, onDuty, ct, seenDutyMonths, dutyLabels);
            StageDone("sluzby");
            try
            {
                // Posunutá služba listed after the regular duty slots.
                foreach (var (date, late) in shifted)
                {
                    foreach (var entry in late)
                        AddDuty(onDuty, date, entry.Position, entry.Name);
                }
                DutyRosterStore.Save(rangeStart, rangeEnd, onDuty, seenDutyMonths);
                SecureApp.Domain.Events.WidgetRefreshSignal.Raise();
            }
            catch { /* best-effort — the widget line just stays stale */ }
            if (myId is { } id)
            {
                stage = "stažení volna (spravavolna.php)";
                await MergeSpravavolnaAsync(http, rangeStart, rangeEnd, id, resolved, ct);
                StageDone("volno");
            }

            if (myId is null && resolved.Count == 0)
            {
                // Previously this fell through to an empty write-back, which reports itself as a
                // perfectly successful "synced, nothing changed" — so a user whose name simply did not
                // match saw a blank Rozpis with no error anywhere, forever (reported live 2026-09-24 by
                // a new member who WAS on the real roster). A failure to identify the user is a real
                // failure and has to say so, naming what it searched for so the mismatch is obvious.
                var error = $"V Opicentru se nepodařilo najít osobu „{myName}“ — rozpis proto zůstal prázdný. Zkontrolujte, zda jste na webu uveden pod stejným jménem.";
                await NotifySyncFailureOnceAsync(error, ct);
                return new OpicentrumSyncResult(false, 0, 0, error);
            }

            stage = "zápis do místní databáze";
            var result = await WriteBackAsync(resolved, extraWorkplaces, ct);
            await RemoveStaleDutiesAsync(resolved, rangeStart, rangeEnd, seenDutyMonths, dutyLabels, ct);
            StageDone("writeback");
            _hasNotifiedSyncFailure = false; // a successful sync ends the current failure streak
            ok = true;
            OpicentrumSyncState.RecordOk(rangeStart, rangeEnd);
            return result;
        }
        catch (Exception ex)
        {
            var error = $"Synchronizace s Opicentrem selhala (krok: {stage}; {ex.GetType().Name}): {ex.Message}";
            try { await NotifySyncFailureOnceAsync(error, ct); }
            catch { /* best-effort — the sync failure itself is already the thing being reported */ }
            return new OpicentrumSyncResult(false, 0, 0, error);
        }
        finally
        {
            LoginGate.Release();
            Infrastructure.AppLog.Metric("opicentrum.sync", total.Elapsed.TotalMilliseconds, "ms",
                ("ok", ok), ("gateWaitMs", gateWaitMs), ("steps", timings.ToString()));
        }
    }

    /// <summary>
    /// Union of every name on the three read-only pages <see cref="SyncAsync"/> already scrapes: the
    /// monthly leave grid (one row per person, rostered or not — the main source), the monthly duty
    /// slots and the weekly workplace roster for each week of the month (catches anyone the leave grid
    /// might not list). Deduplicated by <see cref="OpicentrumParsing.NormalizeName"/>, first spelling wins.
    /// </summary>
    private const string NotConfiguredMessage = "Nejprve níže uložte přihlašovací údaje do Opicentra.";
    private const string LoginFailedMessage = "Přihlášení do Opicentra se nezdařilo — zkontrolujte uživatelské jméno a heslo.";
    private const string NurseNotConfiguredMessage = "Nejprve uložte v Nastavení přihlašovací údaje k rozpisu sester (Opicentrum – sestry).";
    private const string NurseLoginFailedMessage = "Přihlášení do rozpisu sester se nezdařilo — zkontrolujte jméno a heslo v Nastavení.";

    /// <summary>A fresh cookie-bearing client for one Opicentrum session (disposing it disposes its handler too).</summary>
    private static HttpClient CreateSessionClient(string baseUrl)
    {
        var http = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer(), UseCookies = true }) { BaseAddress = new Uri(baseUrl) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(BrowserUserAgent);
        return http;
    }

    /// <summary>
    /// One logged-in Opicentrum session for the read-only fetches (2026-10-22 — this preamble was
    /// copy-pasted into five methods): reads the stored credentials, opens a fresh cookie-bearing
    /// client, takes the app-wide <see cref="LoginGate"/> (see its remarks — one login at a time),
    /// logs in, runs <paramref name="work"/>, and releases the gate. Throws
    /// <see cref="InvalidOperationException"/> if no credentials are stored or the login fails.
    /// </summary>
    private async Task<T> WithSessionAsync<T>(Func<HttpClient, Task<T>> work, CancellationToken ct, bool nurses = false)
    {
        // The nurses' portal (2026-10-28) is the same phpRS site under /AROS/ with its own shared viewer account.
        var usernameBytes = await _vault.RetrieveSecretAsync(nurses ? OpicentrumVaultKeys.NurseUsername : OpicentrumVaultKeys.Username, ct);
        var passwordBytes = await _vault.RetrieveSecretAsync(nurses ? OpicentrumVaultKeys.NursePassword : OpicentrumVaultKeys.Password, ct);
        if (usernameBytes is null || passwordBytes is null)
            throw new InvalidOperationException(nurses ? NurseNotConfiguredMessage : NotConfiguredMessage);

        using var http = CreateSessionClient(nurses ? NurseBaseUrl : BaseUrl);

        await LoginGate.WaitAsync(ct);
        try
        {
            if (await LoginAsync(http, Encoding.UTF8.GetString(usernameBytes), Encoding.UTF8.GetString(passwordBytes), ct) is null)
                throw new InvalidOperationException(nurses ? NurseLoginFailedMessage : LoginFailedMessage);

            return await work(http);
        }
        finally
        {
            LoginGate.Release();
        }
    }

    private Task WithSessionAsync(Func<HttpClient, Task> work, CancellationToken ct) =>
        WithSessionAsync<bool>(async http => { await work(http); return true; }, ct);

    private static string Truncate(string value, int maxLength) => value.Length <= maxLength ? value : value[..maxLength];

    private static async Task<string?> LoginAsync(HttpClient http, string username, string password, CancellationToken ct)
    {
        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["rjmeno"] = username,
            ["rheslo"] = password,
            ["akce"] = "quicklog",
        });
        using var response = await http.PostAsync("readers.php", form, ct);
        response.EnsureSuccessStatusCode();

        // The login POST itself always returns 200 regardless of success — the only reliable signal
        // is whether a subsequent page shows the logged-in sidebar ("Vítej <jméno>").
        var check = await http.GetStringAsync("pracoviste.php?akce=ukazpracoviste", ct);
        var match = WelcomeRegex().Match(check);
        return match.Success ? WebUtility.HtmlDecode(match.Groups["name"].Value).Trim() : null;
    }

    /// <summary>Only yields an id for accounts that see the roster editor's attributes — see <see cref="OpicentrumParsing"/>'s remarks; everyone else is identified via <see cref="ResolvePersonIdFromLeavePageAsync"/>.</summary>
    private static async Task<int?> ResolvePersonIdAsync(HttpClient http, DateOnly anyDateInRange, string myName, CancellationToken ct)
    {
        var monday = StartOfWeek(anyDateInRange);
        var html = await http.GetStringAsync($"pracoviste.php?akce=ukazpracoviste&datum={monday:yyyyMMdd}", ct);
        return OpicentrumParsing.ParsePracovisteWeek(html)
            .FirstOrDefault(e => e.PersonId is not null && NamesMatch(e.PersonName, myName))
            ?.PersonId;
    }

    /// <summary>
    /// Fallback identification against spravavolna.php's monthly grid, which carries one row per
    /// person whether or not they are on duty — unlike pracoviste.php, which only lists that week's
    /// roster. The anchor this reads (<c>idlekuprvolna=&lt;id&gt;"&gt;Name&lt;/a&gt;</c>) is the exact
    /// shape <see cref="SpravavolnaRowRegex"/> already relies on to find the leave row itself, so this
    /// introduces no new assumption about the page.
    /// </summary>
    private static async Task<int?> ResolvePersonIdFromLeavePageAsync(HttpClient http, DateOnly anyDateInRange, string myName, CancellationToken ct)
    {
        string html;
        try { html = await http.GetStringAsync($"spravavolna.php?akce=ukazvolno&rok={anyDateInRange.Year}&mesic={anyDateInRange.Month}", ct); }
        catch { return null; }

        foreach (Match m in LeavePersonLinkRegex().Matches(html))
        {
            var name = WebUtility.HtmlDecode(m.Groups["name"].Value);
            if (NamesMatch(name, myName))
                return int.Parse(m.Groups["osoba"].Value, CultureInfo.InvariantCulture);
        }
        return null;
    }

    private static bool NamesMatch(string a, string b) => OpicentrumParsing.NamesMatch(a, b);

    private static IEnumerable<DateOnly> DistinctMondaysInRange(DateOnly start, DateOnly end)
    {
        var monday = StartOfWeek(start);
        while (monday <= end)
        {
            yield return monday;
            monday = monday.AddDays(7);
        }
    }

    private static IEnumerable<(int Year, int Month)> DistinctMonthsInRange(DateOnly start, DateOnly end)
    {
        var cursor = new DateOnly(start.Year, start.Month, 1);
        var endMonth = new DateOnly(end.Year, end.Month, 1);
        while (cursor <= endMonth)
        {
            yield return (cursor.Year, cursor.Month);
            cursor = cursor.AddMonths(1);
        }
    }

    private static DateOnly StartOfWeek(DateOnly date)
    {
        var diff = (int)date.DayOfWeek == 0 ? 6 : (int)date.DayOfWeek - 1;
        return date.AddDays(-diff);
    }

    private static string StripTags(string html) => OpicentrumParsing.StripTags(html);

    [GeneratedRegex(@"Vítej\s+(?<name>[^<]+)")]
    private static partial Regex WelcomeRegex();

    [GeneratedRegex(@"<td align=""center"" width=120><b>(?<name>[^<]+)</b></td>")]
    private static partial Regex SluzbyColumnRegex();

    [GeneratedRegex(@"<tr class=""planakci(?:sns)?"">\s*<td align=""center""><b>(?<date>\d{2}\.\d{2}\.\d{4})</b></td>(?<cells>.*?)</tr>", RegexOptions.Singleline)]
    private static partial Regex SluzbyRowRegex();

    [GeneratedRegex(@"<td align=""center"">(?<name>[^<]+)")]
    private static partial Regex SluzbyCellRegex();

    [GeneratedRegex(@"<td\s*[^>]*>(?<code>[^<]*)</td>")]
    private static partial Regex SpravavolnaCellRegex();

    [GeneratedRegex(@"^\p{L}+")]
    private static partial Regex LeadingLettersRegex();

    /// <summary>Same anchor <see cref="SpravavolnaRowRegex"/> keys off, but capturing the id and name of EVERY person on the monthly leave grid so an unknown name can be resolved to an id.</summary>
    [GeneratedRegex(@"idlekuprvolna=(?<osoba>\d+)"">(?<name>[^<]*)</a>")]
    private static partial Regex LeavePersonLinkRegex();

    /// <summary>The whole leave-grid row for EVERY person in one pass: the person anchor (id + name) followed by that row's day cells up to its closing &lt;/tr&gt; — the same shape <see cref="SpravavolnaRowRegex"/> builds per id.</summary>
    [GeneratedRegex(@"idlekuprvolna=(?<osoba>\d+)"">(?<name>[^<]*)</a>(?<cells>.*?)</tr>", RegexOptions.Singleline)]
    private static partial Regex LeaveGridRowRegex();

}
