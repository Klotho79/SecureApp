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

    /// <summary>Nominative Czech month names, matching pozadavky.php's own month dropdown exactly (0-based, so index Month-1) — used to reproduce its submit button's own label text (<c>"Změnit požadavky na {měsíc}"</c>) in <see cref="PushNoteAsync"/>.</summary>
    private static readonly string[] PozadavkyMonthNames =
    [
        "Leden", "Únor", "Březen", "Duben", "Květen", "Červen",
        "Červenec", "Srpen", "Září", "Říjen", "Listopad", "Prosinec"
    ];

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
                DutyRosterStore.Save(rangeStart, rangeEnd, onDuty);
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
    /// Writes to pozadavky.php — the Opicentrum leave-REQUEST form (2026-09-22, user's own ask: "chci
    /// aby se poznamka propsala do webu"). A real WRITE to the user's actual hospital scheduling
    /// system, not local-only — handled with real care:
    ///
    /// The form covers the WHOLE month in one POST (one &lt;form&gt;, ~4 fields × every day), so
    /// pushing a note means re-submitting every other day's fields completely unchanged, not just the
    /// target day's own. A genuine trap found reading the real page source: <c>volnehod[N]</c> (the
    /// leave HOURS select) is never marked with a static <c>selected</c> attribute — its real current
    /// value is set client-side by an inline <c>onload="plnvolhod(N,&lt;hours&gt;,...)"</c> call, which a
    /// plain HTTP scrape (no JS execution) would otherwise miss entirely, silently submitting an empty
    /// value and WIPING OUT real already-recorded leave hours for that day. Every field this method
    /// doesn't intend to change is read from its own true current source (the <c>plnvolhod</c> call for
    /// hours, the select's own <c>&lt;option selected&gt;</c> for the leave code, the checkbox's own
    /// <c>checked</c> attribute) and re-submitted byte-for-byte as found — only <c>specsal[date.Day]</c>
    /// (max 20 chars, the form's own limit) is ever replaced.
    ///
    /// A day with no matching "planakci"-class row at all (every non-worked/grayed-out "planakcisns" day
    /// — confirmed against the real page: those literally have no &lt;input&gt;/&lt;select&gt; for that day,
    /// nothing to submit) returns <see cref="OpicentrumNotePushStatus.DayNotEditable"/> without attempting
    /// a write. After posting, the page is re-fetched and the target day's own specsal value is checked
    /// against what was just sent — real confirmation the write landed, not just that the HTTP call didn't
    /// throw.
    /// </summary>
    public async Task<OpicentrumNotePushResult> PushNoteAsync(DateOnly date, string? note, CancellationToken ct = default)
    {
        var usernameBytes = await _vault.RetrieveSecretAsync(OpicentrumVaultKeys.Username, ct);
        var passwordBytes = await _vault.RetrieveSecretAsync(OpicentrumVaultKeys.Password, ct);
        if (usernameBytes is null || passwordBytes is null)
            return new OpicentrumNotePushResult(OpicentrumNotePushStatus.NotConfigured, null);

        var username = Encoding.UTF8.GetString(usernameBytes);
        var password = Encoding.UTF8.GetString(passwordBytes);
        var targetNote = Truncate(note ?? string.Empty, 20);

        using var http = CreateSessionClient(BaseUrl);

        await LoginGate.WaitAsync(ct);
        try
        {
            var myName = await LoginAsync(http, username, password, ct);
            if (myName is null)
                return new OpicentrumNotePushResult(OpicentrumNotePushStatus.Failed, "Přihlášení do Opicentra se nezdařilo — zkontrolujte uživatelské jméno a heslo v Nastavení.");

            var html = await http.GetStringAsync($"pozadavky.php?akce=ukaz&rok={date.Year}&mesic={date.Month}", ct);
            var daysInMonth = DateTime.DaysInMonth(date.Year, date.Month);
            var formValues = new List<KeyValuePair<string, string>>();
            var targetDayEditable = false;

            for (var day = 1; day <= daysInMonth; day++)
            {
                var rowMatch = PozadavkyRowRegex(day, date.Month, date.Year).Match(html);
                if (!rowMatch.Success) continue; // "planakcisns" (non-worked) day — genuinely no fields to submit
                var row = rowMatch.Value;

                if (NpCheckedRegex(day).IsMatch(row))
                    formValues.Add(new($"np[{day}]", "1"));

                // True current hours value comes from the onload plnvolhod(day, hours, ...) call, NOT a
                // static <option selected> (there isn't one) — see this method's own remarks.
                var hoursMatch = PlnvolhodRegex(day).Match(row);
                formValues.Add(new($"volnehod[{day}]", hoursMatch.Success ? hoursMatch.Groups["hours"].Value : string.Empty));

                var codeMatch = KodvolnaSelectedRegex(day).Match(row);
                formValues.Add(new($"kodvolna[{day}]", codeMatch.Success ? WebUtility.HtmlDecode(codeMatch.Groups["code"].Value) : string.Empty));

                var isTargetDay = day == date.Day;
                if (isTargetDay) targetDayEditable = true;

                var specsalMatch = SpecsalValueRegex(day).Match(row);
                var currentNote = isTargetDay
                    ? targetNote
                    : specsalMatch.Success ? WebUtility.HtmlDecode(specsalMatch.Groups["value"].Value) : string.Empty;
                formValues.Add(new($"specsal[{day}]", currentNote));
            }

            if (!targetDayEditable)
                return new OpicentrumNotePushResult(OpicentrumNotePushStatus.DayNotEditable, "Tento den nemá na webu žádné políčko (nepracovní den) — poznámku sem nelze zapsat.");

            formValues.Add(new("ulozit", $"Změnit požadavky na {PozadavkyMonthNames[date.Month - 1]}"));

            using var content = new FormUrlEncodedContent(formValues);
            using var response = await http.PostAsync($"pozadavky.php?akce=uprav&mesic={date.Month:D2}&rok={date.Year}", content, ct);
            response.EnsureSuccessStatusCode();

            // Real confirmation, not just "the POST didn't throw" — re-fetch and check the target day's
            // own specsal actually reflects what was just sent (see this method's own remarks). Same
            // GET query-string form as the initial fetch above (matches the page's own <a href> links).
            var confirmHtml = await http.GetStringAsync($"pozadavky.php?akce=ukaz&rok={date.Year}&mesic={date.Month}", ct);
            var confirmRow = PozadavkyRowRegex(date.Day, date.Month, date.Year).Match(confirmHtml);
            var confirmedNote = confirmRow.Success ? SpecsalValueRegex(date.Day).Match(confirmRow.Value) : Match.Empty;
            var landed = confirmedNote.Success && WebUtility.HtmlDecode(confirmedNote.Groups["value"].Value) == targetNote;

            return landed
                ? new OpicentrumNotePushResult(OpicentrumNotePushStatus.Success, null)
                : new OpicentrumNotePushResult(OpicentrumNotePushStatus.Failed, "Odesláno, ale poznámka se na webu neobjevila — zkontrolujte to prosím ručně.");
        }
        catch (Exception ex)
        {
            return new OpicentrumNotePushResult(OpicentrumNotePushStatus.Failed, ex.Message);
        }
        finally
        {
            LoginGate.Release();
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

    public async Task<IReadOnlyList<string>> FetchStaffNamesAsync(DateOnly month, CancellationToken ct = default)
    {
        var monthStart = new DateOnly(month.Year, month.Month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string raw)
        {
            var name = WebUtility.HtmlDecode(StripTags(raw)).Replace(' ', ' ').Trim();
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
                    var name = WebUtility.HtmlDecode(StripTags(cellMatch.Groups["name"].Value)).Replace(' ', ' ').Trim();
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
                    var name = WebUtility.HtmlDecode(StripTags(cellMatch.Groups["name"].Value)).Replace(' ', ' ').Trim();
                    if (name.Any(char.IsLetter))
                        entries.Add(new OpicentrumDutyEntry(date, columns[cellIndex], name));
                    cellIndex++;
                }
            }
            return new OpicentrumDutySnapshot(month.Year, month.Month, DateTimeOffset.UtcNow, entries);
        }, ct);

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

    private static Regex SpravavolnaRowRegex(int myId) => new(
        $@"idlekuprvolna={myId}"">[^<]*</a>(?<cells>.*?)</tr>",
        RegexOptions.Singleline);

    // --- pozadavky.php (PushNoteAsync) — see that method's own remarks for why each of these reads
    // what it reads (particularly PlnvolhodRegex, not a static <option selected>, for the true hours value). ---

    private static Regex PozadavkyRowRegex(int day, int month, int year) => new(
        $@"<tr class=""planakci"" align=""center"">\s*<td>{day:D2}\.{month:D2}\.{year}</td>.*?</tr>",
        RegexOptions.Singleline);

    private static Regex NpCheckedRegex(int day) => new($@"name=""np\[{day}\]""[^>]*\schecked");

    private static Regex PlnvolhodRegex(int day) => new($@"plnvolhod\({day},(?<hours>[^,]*),");

    private static Regex KodvolnaSelectedRegex(int day) => new(
        $@"name=""kodvolna\[{day}\]""[^>]*>.*?<option selected>(?<code>[^<]*)</option>",
        RegexOptions.Singleline);

    private static Regex SpecsalValueRegex(int day) => new($@"name=""specsal\[{day}\]""[^>]*value=""(?<value>[^""]*)""");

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
