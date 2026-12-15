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
public sealed record DutySlot(string Date, string Kind, string? Person, string State, string? Label = null, bool Held = false, string? EndedAt = null)
{
    public DateOnly DateValue => DateOnly.ParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>FullNames (list name → "Jméno Příjmení") is sent to Admin/Modifier on the robot calendar only and feeds the printed report.</summary>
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
        => PostDateAsync("duty/claim", new { Date = Iso(date), Calendar = calendarId }, ct);

    public Task<DutyActionResult> ReleaseAsync(DateOnly date, string calendarId = Robot, CancellationToken ct = default)
        => PostDateAsync("duty/release", new { Date = Iso(date), Calendar = calendarId }, ct);

    public Task<DutyActionResult> ConfirmAsync(DateOnly date, string calendarId = Robot, CancellationToken ct = default)
        => PostDateAsync("duty/confirm", new { Date = Iso(date), Calendar = calendarId }, ct);

    /// <summary>Admin/Modifier: put a listed name on the day, or clear it (null person).</summary>
    public Task<DutyActionResult> SetAsync(DateOnly date, string? person, string calendarId = Robot, CancellationToken ct = default)
        => PostDateAsync("duty/set", new { Date = Iso(date), Person = person, Calendar = calendarId }, ct);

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
            // OnRelayChanged carries no calendar id (the push is a generic "something changed" — see
            // RelayDatabase.Duty's own remarks), so this always re-checks the robot calendar specifically;
            // it is a cheap no-op when nothing there actually changed (see the diff inside).
            _ = MirrorRoboticOperativaToOpicentrumAsync();
            _ = SyncAfternoonWithOpicentrumAsync();
        }
    }

    /// <summary>
    /// Mirrors every newly-confirmed robot-calendar day onto odpoledky.php's "Roboti bonus" column
    /// (2026-12-10, user's own ask — see <see cref="IOpicentrumSyncService.AssignRoboticOperativaAsync"/>'s
    /// own remarks for the write mechanism and its add-only scope). Diffs the freshly-fetched calendar
    /// against this device's previous cached copy so only genuinely new/changed confirmations are pushed,
    /// not the whole month every single time. Best-effort and silent by design — the user explicitly
    /// accepted "it'll either get written or not" (no edit rights, no login, a parsing miss, or simply no
    /// Opicentrum credentials on this device are all equally unsurfaced, logged only).
    /// </summary>
    private async Task MirrorRoboticOperativaToOpicentrumAsync()
    {
        try
        {
            var before = LoadCachedCalendar(Robot);
            var beforeConfirmed = (before?.Slots ?? []).Where(s => s.State == "confirmed" && s.Person is not null)
                .ToDictionary(s => s.Date, s => s.Person);

            var after = await GetCalendarAsync(Robot);
            if (after is null) return;

            foreach (var slot in after.Slots.Where(s => s.State == "confirmed" && s.Person is not null))
            {
                if (beforeConfirmed.TryGetValue(slot.Date, out var oldPerson) && oldPerson == slot.Person) continue;
                var result = await opicentrumSyncService.AssignRoboticOperativaAsync(slot.DateValue, slot.Person!);
                if (result.Status != Domain.ValueObjects.OpicentrumAfternoonAssignStatus.Success)
                    AppLog.Warning(nameof(DutyCalendarService), $"Opicentrum odpoledky mirror for {slot.Date}/{slot.Person}: {result.Status} {result.ErrorMessage}");
            }
        }
        catch (Exception ex)
        {
            AppLog.Warning(nameof(DutyCalendarService), "mirroring Robotická operativa to Opicentrum failed", ex);
        }
    }

    /// <summary>
    /// Two-way sync between the app's own "Odpolední směny" calendar and odpoledky.php's "Sály a ARIM"
    /// column (2026-12-13, user's own ask — "přepis v apce odpolední směny na ty co jsou na opicentru a
    /// umožni uživatelům změnu"). Runs only on Admin/Modifier devices (same gate as
    /// <see cref="MirrorRoboticOperativaToOpicentrumAsync"/> — writing either direction needs that
    /// device's own edit rights, here against <em>both</em> the relay's <c>duty/set</c>, which is
    /// manager-only, and Opicentrum).
    ///
    /// 1) Opicentrum → app: any day still free in the app (<c>kind=open</c>, <c>state=free</c> — never a
    ///    day someone already claimed, took or is awaiting approval on) whose real "Sály a ARIM" text
    ///    fuzzy-matches someone on the calendar's own roster is written in directly via <see cref="SetAsync"/>
    ///    (confirmed immediately, no approval step — same as any other Admin/Modifier edit).
    /// 2) App → Opicentrum: every confirmed day (whether just auto-filled above, claimed by a member and
    ///    approved, or set by hand) that changed since the last sync is pushed back out via
    ///    <see cref="IOpicentrumSyncService.AssignSalyArimAfternoonAsync"/> — the user explicitly asked for
    ///    this to be bidirectional. Same add-only, best-effort contract as the existing robot-calendar
    ///    mirror: a login/permission/parsing miss is only logged, never surfaced to the user; a day
    ///    released back to free on the app side is NOT cleared on Opicentrum (no clear/cancel path there
    ///    yet, same documented gap as the robot mirror).
    /// </summary>
    private async Task SyncAfternoonWithOpicentrumAsync()
    {
        try
        {
            var before = LoadCachedCalendar(Afternoon);
            var beforeConfirmed = (before?.Slots ?? []).Where(s => s.State == "confirmed" && s.Person is not null)
                .ToDictionary(s => s.Date, s => s.Person);

            var afternoon = await GetCalendarAsync(Afternoon);
            if (afternoon is null) return;

            var today = DateOnly.FromDateTime(DateTime.Today);
            var month = new DateOnly(today.Year, today.Month, 1);
            IReadOnlyDictionary<DateOnly, string> real;
            try { real = await opicentrumSyncService.FetchSalyArimAfternoonAsync(month); }
            catch (Exception ex)
            {
                AppLog.Warning(nameof(DutyCalendarService), "fetching Opicentrum Sály a ARIM for the afternoon auto-fill failed", ex);
                real = new Dictionary<DateOnly, string>();
            }

            var autoFilled = new HashSet<string>();
            if (real.Count > 0 && afternoon.People.Count > 0)
            {
                foreach (var slot in afternoon.Slots.Where(s => s.Kind == "open" && s.State == "free"))
                {
                    if (!real.TryGetValue(slot.DateValue, out var realName) || string.IsNullOrWhiteSpace(realName)) continue;
                    var matched = afternoon.People.FirstOrDefault(p => OpicentrumParsing.NamesMatch(p, realName));
                    if (matched is null) continue;

                    var result = await SetAsync(slot.DateValue, matched, Afternoon);
                    if (result == DutyActionResult.Ok) autoFilled.Add(slot.Date);
                    else AppLog.Warning(nameof(DutyCalendarService), $"Opicentrum→afternoon auto-fill for {slot.Date}/{matched} failed: {result}");
                }
                if (autoFilled.Count > 0)
                {
                    var refreshed = await GetCalendarAsync(Afternoon);
                    if (refreshed is not null) afternoon = refreshed;
                }
            }

            foreach (var slot in afternoon.Slots.Where(s => s.State == "confirmed" && s.Person is not null && !autoFilled.Contains(s.Date)))
            {
                if (beforeConfirmed.TryGetValue(slot.Date, out var oldPerson) && oldPerson == slot.Person) continue;
                var result = await opicentrumSyncService.AssignSalyArimAfternoonAsync(slot.DateValue, slot.Person!);
                if (result.Status != Domain.ValueObjects.OpicentrumAfternoonAssignStatus.Success)
                    AppLog.Warning(nameof(DutyCalendarService), $"Opicentrum odpoledky Sály a ARIM mirror for {slot.Date}/{slot.Person}: {result.Status} {result.ErrorMessage}");
            }
        }
        catch (Exception ex)
        {
            AppLog.Warning(nameof(DutyCalendarService), "syncing Odpolední směny with Opicentrum failed", ex);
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
