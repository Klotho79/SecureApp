using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Presentation.Infrastructure;
using SecureApp.Presentation.Transport;
using SecureApp.Presentation.Workplace;

namespace SecureApp.Presentation.Duty;

/// <summary>Held / EndedAt ("HH:mm") only ever occur on the robot calendar; an older relay simply never sends them.</summary>
public sealed record DutySlot(string Date, string Kind, string? Person, string State, string? Label = null, bool Held = false, string? EndedAt = null, string? LeftOnOpicentrum = null)
{
    public DateOnly DateValue => DateOnly.ParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>FullNames (list name → "Jméno Příjmení") is sent to every device on the robot calendar only (2026-12-16: no longer Admin/Modifier-only) — feeds the printed report and the ordinary duty list's display.</summary>
public sealed record DutyCalendar(long Revision, bool Imported, bool CanManage, string? MyName, int PendingCount, List<DutySlot> Slots, List<string> People,
    Dictionary<string, string>? FullNames = null);

public sealed record DutyPerson(string Name, string? PairedTo, bool Paired);

public sealed record DutyMember(Guid DeviceId, string DisplayName, string? FormalName);

public sealed record DutyPairing(List<DutyPerson> People, List<DutyMember> Members);

public enum DutyActionResult { Ok, Conflict, NotPaired, Forbidden, Failed }

/// <summary>
/// Client for the duty roster ("Kalendář služeb"): the relay owns the calendar, this reads it, signs the member up, lets Admin/Modifier
/// confirm and edit, and keeps a regenerated copy of the workbook on their devices. <see cref="Changed"/> is raised when the relay pushes
/// "duty-changed" (see <see cref="OnRelayChanged"/>).
/// </summary>
public sealed class DutyCalendarService(ISecureVaultKeyStore vault, ITransportSettingsRepository transportSettingsRepository, IOpicentrumSyncService opicentrumSyncService)
    : RelayServiceBase(vault, transportSettingsRepository, TimeSpan.FromSeconds(30))
{
    private const string RevisionPreference = "duty.workbook.revision";
    private const string CanManagePreference = "duty.canManage";
    private readonly SemaphoreSlim _workbookGate = new(1, 1);

    public event EventHandler? Changed;

    /// <summary>Where the regenerated workbook lives on this device (Admin/Modifier only).</summary>
    public static string LocalWorkbookPath => Path.Combine(FileSystem.AppDataDirectory, "duty", "Robotická operativa.xlsx");

    public bool LocalWorkbookExists => File.Exists(LocalWorkbookPath);

    /// <summary>Calendar ids understood by the relay; the robot one is also what an old relay (or no parameter) means.</summary>
    public const string Robot = "robot";

    public const string Afternoon = "afternoon";

    public async Task<DutyCalendar?> GetCalendarAsync(string calendarId = Robot, CancellationToken ct = default)
    {
        var path = calendarId == Robot ? "duty/calendar" : $"duty/calendar?calendar={calendarId}";
        var calendar = await GetJsonAsync<DutyCalendar>(path, ct, notFoundAsDefault: true);
        if (calendar is not null)
        {
            Preferences.Default.Set(CanManagePreference, calendar.CanManage);
            SaveCachedCalendar(calendarId, calendar);
        }
        return calendar;
    }

    private static string CalendarCachePath(string calendarId) => Path.Combine(FileSystem.AppDataDirectory, "duty", $"calendar-{calendarId}.json");

    /// <summary>
    /// Last calendar this device fetched from the relay, persisted to disk. The page renders this
    /// instantly on open (no network wait, no spinner) while <see cref="GetCalendarAsync"/> refreshes it
    /// in the background and silently patches in whatever changed — the same local-first pattern
    /// WorkplaceViewModel already uses for Rozpis. Returns null on first-ever open (nothing cached yet).
    /// </summary>
    public DutyCalendar? LoadCachedCalendar(string calendarId)
    {
        try
        {
            var path = CalendarCachePath(calendarId);
            return File.Exists(path) ? JsonSerializer.Deserialize<DutyCalendar>(File.ReadAllText(path)) : null;
        }
        catch (Exception ex)
        {
            AppLog.Warning(nameof(DutyCalendarService), "reading the cached duty calendar failed", ex);
            return null;
        }
    }

    private static void SaveCachedCalendar(string calendarId, DutyCalendar calendar)
    {
        try
        {
            var path = CalendarCachePath(calendarId);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(calendar));
        }
        catch (Exception ex)
        {
            AppLog.Warning(nameof(DutyCalendarService), "caching the duty calendar failed (next open just waits on the network again)", ex);
        }
    }

    public Task<DutyActionResult> ClaimAsync(DateOnly date, string calendarId = Robot, CancellationToken ct = default)
        => WriteDayAsync("duty/claim", new { Date = Iso(date), Calendar = calendarId }, date, calendarId, OwnChange.Put, ct);

    public Task<DutyActionResult> ReleaseAsync(DateOnly date, string calendarId = Robot, CancellationToken ct = default)
        => WriteDayAsync("duty/release", new { Date = Iso(date), Calendar = calendarId }, date, calendarId, OwnChange.Free, ct);

    public Task<DutyActionResult> ConfirmAsync(DateOnly date, string calendarId = Robot, CancellationToken ct = default)
        => WriteDayAsync("duty/confirm", new { Date = Iso(date), Calendar = calendarId }, date, calendarId, OwnChange.Put, ct);

    /// <summary>Admin/Modifier: put a listed name on the day, or clear it (null person).</summary>
    public Task<DutyActionResult> SetAsync(DateOnly date, string? person, string calendarId = Robot, CancellationToken ct = default)
        => WriteDayAsync("duty/set", new { Date = Iso(date), Person = person, Calendar = calendarId }, date, calendarId, person is null ? OwnChange.Free : OwnChange.Put, ct);

    /// <summary>Robotická operativa: the person on duty (today) or Admin/Modifier (any day) records when it ended, "HH:mm"; null/empty clears it.</summary>
    public Task<DutyActionResult> SetEndAsync(DateOnly date, string? time, CancellationToken ct = default)
        => PostDateAsync("duty/end", new { Date = Iso(date), Time = time }, ct);

    /// <summary>Admin/Modifier: mark (or unmark) a robot day as one where the operation really took place.</summary>
    public Task<DutyActionResult> SetHeldAsync(DateOnly date, bool held, CancellationToken ct = default)
        => PostDateAsync("duty/held", new { Date = Iso(date), Held = held }, ct);

    public Task<DutyPairing?> GetPairingAsync(CancellationToken ct = default) => GetJsonAsync<DutyPairing>("duty/pairing", ct, notFoundAsDefault: true);

    public Task<DutyActionResult> PairAsync(string name, Guid? deviceId, CancellationToken ct = default) => PostDateAsync("duty/pair", new { Name = name, DeviceId = deviceId }, ct);

    /// <summary>Uploads an xlsx as the calendar (first import, or re-import after it was edited in Excel). Returns an error text, or null on success.</summary>
    public async Task<string?> ImportAsync(Stream xlsx, CancellationToken ct = default)
    {
        try
        {
            using var request = await CreateRequestAsync(HttpMethod.Post, "duty/import", null, ct);
            request.Content = new StreamContent(xlsx);
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            using var response = await Http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
                return null;
            var text = await response.Content.ReadAsStringAsync(ct);
            return response.StatusCode == HttpStatusCode.Forbidden ? "Import smí provést jen Admin nebo Modifier." : text.Trim('"');
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Brings this device's copy of the workbook up to date (Admin/Modifier). A 304 means nothing changed; a copy that Excel has open
    /// cannot be replaced, so the revision is not advanced and the next change or page visit retries.
    /// </summary>
    public async Task<bool> RefreshWorkbookAsync(CancellationToken ct = default)
    {
        if (!await _workbookGate.WaitAsync(0, ct)) return false;
        try
        {
            var known = File.Exists(LocalWorkbookPath) ? Preferences.Default.Get(RevisionPreference, 0L) : 0L;
            using var request = await CreateRequestAsync(HttpMethod.Get, $"duty/xlsx?since={known}", null, ct);
            using var response = await Http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                Preferences.Default.Set(CanManagePreference, false);
                return false;
            }
            if (response.StatusCode is HttpStatusCode.NotModified or HttpStatusCode.NotFound)
                return false;
            response.EnsureSuccessStatusCode();

            Preferences.Default.Set(CanManagePreference, true);
            var revision = response.Headers.TryGetValues("X-Duty-Revision", out var values) && long.TryParse(values.FirstOrDefault(), out var parsed) ? parsed : 0L;
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);

            Directory.CreateDirectory(Path.GetDirectoryName(LocalWorkbookPath)!);
            var temp = LocalWorkbookPath + ".tmp";
            await File.WriteAllBytesAsync(temp, bytes, ct);
            File.Move(temp, LocalWorkbookPath, overwrite: true);
            Preferences.Default.Set(RevisionPreference, revision);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warning(nameof(DutyCalendarService), "refreshing the local duty workbook failed (an open copy in Excel is the usual reason)", ex);
            return false;
        }
        finally
        {
            _workbookGate.Release();
        }
    }

    /// <summary>Wired to the transport's "duty-changed" push: tells an open page to reload and, on Admin/Modifier devices, refreshes the workbook copy.</summary>
    public void OnRelayChanged()
    {
        Changed?.Invoke(this, EventArgs.Empty);
        if (Preferences.Default.Get(CanManagePreference, true))
        {
            _ = RefreshWorkbookAsync();
            _ = SyncWithOpicentrumAsync();
        }
    }

    /// <summary>What a write from this device asks of Opicentrum: put the person on the day, or nothing (no removal command is known).</summary>
    private enum OwnChange { Put, Free }

    /// <summary>
    /// A day written from this device goes to Opicentrum straight from here, under this user's own Opicentrum login, whatever their role in
    /// the app. The app only sends the request; what the account may change is Opicentrum's policy, not checked here (user's own ask). The
    /// relay pushes "duty-changed" to every device but the writer, so the writer's own reconcile and workbook copy are refreshed here too.
    /// </summary>
    private async Task<DutyActionResult> WriteDayAsync(string path, object body, DateOnly date, string calendarId, OwnChange change, CancellationToken ct)
    {
        var result = await PostDateAsync(path, body, ct);
        // Started before the result is returned, so it takes the sync gate ahead of the page's own reload.
        if (result == DutyActionResult.Ok) _ = CarryOwnChangeAsync(date, calendarId, change);
        return result;
    }

    private async Task CarryOwnChangeAsync(DateOnly date, string calendarId, OwnChange change)
    {
        try
        {
            if (change != OwnChange.Free)
            {
                await _opicentrumGate.WaitAsync();
                try { await WriteDayToOpicentrumAsync(date, calendarId); }
                finally { _opicentrumGate.Release(); }
            }

            await SyncWithOpicentrumAsync();
            if (Preferences.Default.Get(CanManagePreference, true)) await RefreshWorkbookAsync();
        }
        catch (Exception ex)
        {
            AppLog.Warning(nameof(DutyCalendarService), "carrying a duty change to Opicentrum failed", ex);
        }
    }

    private async Task WriteDayToOpicentrumAsync(DateOnly date, string calendarId)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        // The page the request is built from lists the current month only.
        if (date.Year != today.Year || date.Month != today.Month) return;

        var calendar = await GetCalendarAsync(calendarId);
        if (calendar?.Slots.FirstOrDefault(s => s.DateValue == date) is not { State: "confirmed", Person: { } person }) return;
        if (calendar.FullNames is { } fullNames && fullNames.TryGetValue(person, out var fullName)) person = fullName;

        var column = calendarId == Afternoon ? await ReadSalyArimColumnAsync(date) : await ReadRoboticColumnAsync(date);
        if (column is null || !column.TryGetValue(date, out var shown) || OpicentrumParsing.NamesMatch(shown, person)) return;

        var result = calendarId == Afternoon
            ? await opicentrumSyncService.AssignSalyArimAfternoonAsync(date, person)
            : await opicentrumSyncService.AssignRoboticOperativaAsync(date, person);
        if (result.Status != Domain.ValueObjects.OpicentrumAfternoonAssignStatus.Success)
            AppLog.Warning(nameof(DutyCalendarService), $"writing {calendarId} {Iso(date)}/{person} to Opicentrum: {result.Status} {result.ErrorMessage}");
    }

    private const string OpicentrumNamesPostedPreference = "duty.opicentrumNamesPostedAt";

    /// <summary>The staff names change rarely and cost several Opicentrum requests, so a device posts them to the relay at most this often.</summary>
    private static readonly TimeSpan OpicentrumNamesRefresh = TimeSpan.FromHours(12);

    private readonly SemaphoreSlim _opicentrumGate = new(1, 1);
    private volatile bool _opicentrumSyncAgain;
    private DateTime _lastOpenSyncUtc = DateTime.MinValue;

    /// <summary>
    /// Admin/Modifier opened Robotická operativa or Odpolední směny: reconcile with Opicentrum now instead of waiting for some later duty push
    /// (2026-12-16, user: days still showed a test name instead of what Opicentrum has — without a push nothing ever ran the sync).
    /// Throttled, so reopening the page or flipping months does not repeat the whole round trip.
    /// </summary>
    public void RequestOpicentrumSync(TimeSpan? minInterval = null)
    {
        var now = DateTime.UtcNow;
        if (now - _lastOpenSyncUtc < (minInterval ?? TimeSpan.FromSeconds(45))) return;
        _lastOpenSyncUtc = now;
        _ = SyncWithOpicentrumAsync();
    }

    /// <summary>
    /// Keeps both duty calendars equal to odpoledky.php ("Sály a ARIM" for Odpolední směny, "Roboti bonus" for Robotická operativa), in both
    /// directions. Opicentrum is the base (2026-12-16/17, user's own ask). The month's two columns (and, at most every 12 h, every staff name
    /// Opicentrum shows) are posted to the relay's <c>duty/opicentrum</c>; the relay applies what changed on Opicentrum and hands back the days
    /// changed in the app, which are written there from here (add-only, best-effort — there is no clear path into Opicentrum).
    ///
    /// Runs only on Admin/Modifier devices (the relay endpoint is manager-only; reading and writing Opicentrum needs this device's own login).
    /// </summary>
    private async Task SyncWithOpicentrumAsync()
    {
        // OnRelayChanged fires for every duty push, including the one this very sync causes; one run at a time, one trailing re-run at most.
        if (!await _opicentrumGate.WaitAsync(0))
        {
            _opicentrumSyncAgain = true;
            return;
        }
        try
        {
            do
            {
                _opicentrumSyncAgain = false;
                await SyncOpicentrumOnceAsync();
            }
            while (_opicentrumSyncAgain);
        }
        finally
        {
            _opicentrumGate.Release();
        }
    }

    private async Task SyncOpicentrumOnceAsync()
    {
        try
        {
            if (await GetCalendarAsync(Afternoon) is not { CanManage: true }) return;

            var today = DateOnly.FromDateTime(DateTime.Today);
            var month = new DateOnly(today.Year, today.Month, 1);
            if (await ReadSalyArimColumnAsync(month) is not { Count: > 0 } real) return;

            List<string>? names = null;
            var namesDue = DateTime.UtcNow - Preferences.Default.Get(OpicentrumNamesPostedPreference, DateTime.MinValue) >= OpicentrumNamesRefresh;
            if (namesDue)
            {
                try { names = (await opicentrumSyncService.FetchStaffNamesAsync(today)).ToList(); }
                catch (Exception ex) { AppLog.Warning(nameof(DutyCalendarService), "reading the Opicentrum staff names for the duty list failed", ex); }
            }

            var robot = await ReadRoboticColumnAsync(month);
            var (posted, answer) = await PostOpicentrumAsync(names, real, robot);
            // Uploaded with the device's metrics, so a sync that does nothing can be diagnosed without the device in hand.
            AppLog.Event("duty.opicentrum-post", ("result", posted), ("days", real.Count), ("people", real.Values.Count(v => v.Length > 0)),
                ("robot", robot?.Values.Count(v => v.Length > 0) ?? -1), ("push", answer?.Push?.Count ?? 0),
                ("namesDue", namesDue), ("names", names?.Count ?? -1));
            if (posted == DutyActionResult.Ok && names is { Count: > 0 })
                Preferences.Default.Set(OpicentrumNamesPostedPreference, DateTime.UtcNow);
            else if (posted != DutyActionResult.Ok)
                AppLog.Warning(nameof(DutyCalendarService), $"posting the Opicentrum columns to the relay failed: {posted}");

            var changed = answer?.Changed == true;

            // Days changed in the app that Opicentrum does not show yet: write them, then post once more so the relay sees them there.
            var written = false;
            foreach (var push in answer?.Push ?? [])
            {
                if (!DateOnly.TryParseExact(push.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;
                var result = push.Calendar == Afternoon
                    ? await opicentrumSyncService.AssignSalyArimAfternoonAsync(date, push.Person)
                    : await opicentrumSyncService.AssignRoboticOperativaAsync(date, push.Person);
                if (result.Status == Domain.ValueObjects.OpicentrumAfternoonAssignStatus.Success) written = true;
                else AppLog.Warning(nameof(DutyCalendarService), $"writing {push.Calendar} {push.Date}/{push.Person} to Opicentrum: {result.Status} {result.ErrorMessage}");
            }
            if (written && await ReadSalyArimColumnAsync(month) is { } realAfter)
                changed |= (await PostOpicentrumAsync(null, realAfter, await ReadRoboticColumnAsync(month))).Answer?.Changed == true;

            // The relay does not push back to the device that posted, so refresh the open page and the workbook here.
            if (changed)
            {
                Changed?.Invoke(this, EventArgs.Empty);
                await RefreshWorkbookAsync();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warning(nameof(DutyCalendarService), "syncing the duty calendars with Opicentrum failed", ex);
        }
    }

    private sealed record OpicentrumPush(string Calendar, string Date, string Person);

    private sealed record OpicentrumAnswer(int Renamed, int Added, int SlotsChanged, List<OpicentrumPush>? Push)
    {
        public bool Changed => Renamed + Added + SlotsChanged > 0;
    }

    private async Task<IReadOnlyDictionary<DateOnly, string>?> ReadSalyArimColumnAsync(DateOnly month)
    {
        try { return await opicentrumSyncService.FetchSalyArimAfternoonAsync(month); }
        catch (Exception ex)
        {
            AppLog.Warning(nameof(DutyCalendarService), "reading Opicentrum Sály a ARIM failed", ex);
            return null;
        }
    }

    private async Task<IReadOnlyDictionary<DateOnly, string>?> ReadRoboticColumnAsync(DateOnly month)
    {
        try { return await opicentrumSyncService.FetchRoboticOperativaAsync(month); }
        catch (Exception ex)
        {
            AppLog.Warning(nameof(DutyCalendarService), "reading Opicentrum Roboti bonus failed", ex);
            return null;
        }
    }

    private async Task<(DutyActionResult Result, OpicentrumAnswer? Answer)> PostOpicentrumAsync(List<string>? names,
        IReadOnlyDictionary<DateOnly, string> afternoon, IReadOnlyDictionary<DateOnly, string>? robot)
    {
        try
        {
            using var request = await CreateRequestAsync(HttpMethod.Post, "duty/opicentrum", new
            {
                Names = names,
                Afternoon = afternoon.ToDictionary(r => Iso(r.Key), r => r.Value),
                Robot = robot?.ToDictionary(r => Iso(r.Key), r => r.Value),
            }, CancellationToken.None);
            using var response = await Http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
                return (response.StatusCode == HttpStatusCode.Forbidden ? DutyActionResult.Forbidden : DutyActionResult.Failed, null);
            return (DutyActionResult.Ok, await response.Content.ReadFromJsonAsync<OpicentrumAnswer>());
        }
        catch
        {
            return (DutyActionResult.Failed, null);
        }
    }

    private async Task<DutyActionResult> PostDateAsync(string path, object body, CancellationToken ct)
    {
        try
        {
            using var request = await CreateRequestAsync(HttpMethod.Post, path, body, ct);
            using var response = await Http.SendAsync(request, ct);
            return response.StatusCode switch
            {
                _ when response.IsSuccessStatusCode => DutyActionResult.Ok,
                HttpStatusCode.Conflict => DutyActionResult.Conflict,
                HttpStatusCode.UnprocessableEntity => DutyActionResult.NotPaired,
                HttpStatusCode.Forbidden => DutyActionResult.Forbidden,
                _ => DutyActionResult.Failed,
            };
        }
        catch
        {
            return DutyActionResult.Failed;
        }
    }

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
