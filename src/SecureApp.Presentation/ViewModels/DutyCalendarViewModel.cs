using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Presentation.Duty;

namespace SecureApp.Presentation.ViewModels;

/// <summary>
/// Duty roster page ("Kalendář služeb"): month view of the relay's calendar. A member signs up for a free day under their own
/// name (waits for confirmation), Admin/Modifier confirm, release and edit anything. The relay decides every race (first write wins),
/// so after any action the page simply reloads what the relay now says.
/// </summary>
public sealed partial class DutyCalendarViewModel : ObservableObject
{
    private static readonly CultureInfo Czech = new("cs-CZ");
    private readonly DutyCalendarService _service;
    private readonly IOpicentrumSyncService _opicentrumSync;
    private DutyCalendar? _calendar;
    private DateOnly _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private bool _attached;
    private IReadOnlyDictionary<DateOnly, string> _realAfternoon = new Dictionary<DateOnly, string>();

    [ObservableProperty]
    public partial ObservableCollection<DutyDayItem> Days { get; set; } = [];

    [ObservableProperty]
    public partial ObservableCollection<DutyDayItem> PendingItems { get; set; } = [];

    [ObservableProperty]
    public partial string MonthTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string MyNameText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasMyNameWarning { get; set; }

    [ObservableProperty]
    public partial bool CanManage { get; set; }

    [ObservableProperty]
    public partial bool IsImported { get; set; }

    [ObservableProperty]
    public partial bool IsNotImported { get; set; }

    [ObservableProperty]
    public partial bool HasPending { get; set; }

    [ObservableProperty]
    public partial string PendingTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial string? StatusErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool HasStatusError { get; set; }

    [ObservableProperty]
    public partial string WorkbookText { get; set; } = string.Empty;

    /// <summary>Which relay calendar this page shows: Robotická operativa (robot, from the xlsx) or Odpolední směny (afternoon, same days and people).</summary>
    public string CalendarId { get; private set; } = DutyCalendarService.Robot;

    public bool IsRobot => CalendarId == DutyCalendarService.Robot;

    /// <summary>The first upload is only offered on the robot page; the afternoon calendar has no file.</summary>
    public bool CanImport => CanManage && IsRobot;

    public string PageTitle => IsRobot ? "Robotická operativa" : "Odpolední směny";

    public string NotImportedText => IsRobot
        ? "Robotická operativa ještě nebyla nahrána."
        : "Odpolední směny přebírají dny a svátky z Robotické operativy, která ještě nebyla nahrána. Požádejte Admina nebo Modifiera, aby ji nahrál.";

    public void UseCalendar(string? calendarId)
    {
        CalendarId = calendarId == DutyCalendarService.Afternoon ? DutyCalendarService.Afternoon : DutyCalendarService.Robot;
        OnPropertyChanged(nameof(IsRobot));
        OnPropertyChanged(nameof(CanImport));
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(NotImportedText));
    }

    public DutyCalendarViewModel(DutyCalendarService service, IOpicentrumSyncService opicentrumSync)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _opicentrumSync = opicentrumSync ?? throw new ArgumentNullException(nameof(opicentrumSync));
    }

    partial void OnStatusErrorMessageChanged(string? value) => HasStatusError = !string.IsNullOrEmpty(value);

    partial void OnCanManageChanged(bool value) => OnPropertyChanged(nameof(CanImport));

    public IReadOnlyList<string> People => _calendar?.People ?? [];

    public void Attach()
    {
        if (_attached) return;
        _attached = true;
        _service.Changed += OnServiceChanged;
    }

    public void Detach()
    {
        if (!_attached) return;
        _attached = false;
        _service.Changed -= OnServiceChanged;
    }

    private void OnServiceChanged(object? sender, EventArgs e)
        => MainThread.BeginInvokeOnMainThread(() => _ = LoadAsync());

    /// <summary>
    /// Renders the cached calendar instantly (no network wait, no spinner) so opening Robotická
    /// operativa / Odpolední směny feels as smooth as Rozpis, then always refreshes from the relay in
    /// the background and silently patches in whatever changed. <see cref="IsLoading"/> — which drives
    /// the page's RefreshView spinner — is only forced on when there is nothing cached to show yet
    /// (true first-ever open); a manual pull-to-refresh already sets it itself via the gesture.
    /// </summary>
    [RelayCommand]
    public async Task LoadAsync()
    {
        if (_calendar is null)
        {
            _calendar = _service.LoadCachedCalendar(CalendarId);
            if (_calendar is not null)
                Rebuild();
        }

        var hadCache = _calendar is not null;
        if (!hadCache) IsLoading = true;
        try
        {
            var fresh = await _service.GetCalendarAsync(CalendarId);
            if (fresh is not null)
            {
                _calendar = fresh;
                StatusErrorMessage = null;
                Rebuild();
            }
            else if (!hadCache)
            {
                StatusErrorMessage = $"Relay zatím nezná {PageTitle} (starší verze relaye).";
            }

            if (IsRobot && _calendar is { CanManage: true, Imported: true })
                _ = RefreshWorkbookTextAsync();
        }
        catch (Exception ex)
        {
            if (!hadCache)
                StatusErrorMessage = $"Kalendář se nepodařilo načíst: {ex.Message}";
            // else: the relay/network is unreachable right now — keep showing the cached calendar
            // silently rather than replacing it with an error, same as Rozpis's background sync.
        }
        finally
        {
            IsLoading = false;
        }

        if (!IsRobot) _ = LoadRealAfternoonAsync();
    }

    /// <summary>
    /// Best-effort, read-only (2026-12-10, user's own ask — "odpoledni sluzby se taky nepropisuji do
    /// apky", confirmed direction: Opicentrum → appka): shows what is actually written on odpoledky.php's
    /// "Sály a ARIM 13-19 h" column next to each day of the Odpolední směny calendar, purely for
    /// comparison — never written back (that is <see cref="DutyCalendarService"/>'s own, separate,
    /// app→Opicentrum mirror for the robot calendar). Silently does nothing on failure (no credentials,
    /// login failure, page-shape change) — same acceptance as the mirror's own best-effort contract.
    /// Only the current calendar month has real data (odpoledky.php has no month parameter yet, same gap
    /// as <see cref="IOpicentrumSyncService.AssignRoboticOperativaAsync"/>); other months simply show nothing.
    /// </summary>
    private async Task LoadRealAfternoonAsync()
    {
        if (_month.Year != DateTime.Today.Year || _month.Month != DateTime.Today.Month)
        {
            if (_realAfternoon.Count > 0) { _realAfternoon = new Dictionary<DateOnly, string>(); Rebuild(); }
            return;
        }
        try
        {
            _realAfternoon = await _opicentrumSync.FetchSalyArimAfternoonAsync(_month);
        }
        catch
        {
            return;
        }
        MainThread.BeginInvokeOnMainThread(Rebuild);
    }

    private async Task RefreshWorkbookTextAsync()
    {
        await _service.RefreshWorkbookAsync();
        MainThread.BeginInvokeOnMainThread(() =>
            WorkbookText = _service.LocalWorkbookExists ? $"Soubor xlsx na tomto zařízení (aktualizuje se sám):\n{DutyCalendarService.LocalWorkbookPath}" : string.Empty);
    }

    [RelayCommand]
    private void PreviousMonth() => ShiftMonth(-1);

    [RelayCommand]
    private void NextMonth() => ShiftMonth(1);

    private void ShiftMonth(int delta)
    {
        var target = _month.AddMonths(delta);
        if (_calendar is { Slots.Count: > 0 } calendar)
        {
            var first = calendar.Slots[0].DateValue;
            var last = calendar.Slots[^1].DateValue;
            if (target < new DateOnly(first.Year, first.Month, 1) || target > new DateOnly(last.Year, last.Month, 1))
                return;
        }
        _month = target;
        Rebuild();
        if (!IsRobot) _ = LoadRealAfternoonAsync();
    }

    private void Rebuild()
    {
        var calendar = _calendar;
        IsImported = calendar?.Imported == true;
        IsNotImported = calendar is { Imported: false };
        CanManage = calendar?.CanManage == true;
        if (calendar is null)
        {
            Days = [];
            PendingItems = [];
            HasPending = false;
            return;
        }

        // Land on a month the calendar actually covers (it starts in October, today may be outside it).
        if (calendar.Slots.Count > 0 && !calendar.Slots.Any(s => s.DateValue.Year == _month.Year && s.DateValue.Month == _month.Month))
        {
            var first = calendar.Slots[0].DateValue;
            _month = new DateOnly(first.Year, first.Month, 1);
        }

        var mine = calendar.MyName;
        HasMyNameWarning = calendar.Imported && mine is null;
        MyNameText = mine is not null
            ? $"Zapisujete se jako: {mine.Trim()}"
            : "Nejste spárováni se jménem v kalendáři — zapsat se zatím nemůžete. Požádejte Admina nebo Modifiera o spárování.";

        MonthTitle = _month.ToDateTime(TimeOnly.MinValue).ToString("MMMM yyyy", Czech);
        Days = new ObservableCollection<DutyDayItem>(calendar.Slots
            .Where(s => s.DateValue.Year == _month.Year && s.DateValue.Month == _month.Month)
            .Select(s => ToItem(s, calendar, IsRobot, realAfternoon: IsRobot ? null : _realAfternoon)));

        var pending = calendar.Slots.Where(s => s.State == "pending").Select(s => ToItem(s, calendar, IsRobot, includeMonth: true)).ToList();
        PendingItems = new ObservableCollection<DutyDayItem>(calendar.CanManage ? pending : []);
        HasPending = calendar.CanManage && pending.Count > 0;
        PendingTitle = $"Ke schválení ({pending.Count})";
    }

    private static bool IsWeekend(DateOnly date) => date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    private static DutyDayItem ToItem(DutySlot slot, DutyCalendar calendar, bool showSpecialty, bool includeMonth = false, IReadOnlyDictionary<DateOnly, string>? realAfternoon = null)
    {
        var date = slot.DateValue;
        var person = slot.Person?.Trim();
        var isMine = calendar.MyName is not null && slot.Person == calendar.MyName;
        var blocked = slot.Kind == "blocked";
        var free = slot.State == "free";
        var pending = slot.State == "pending";
        var manage = calendar.CanManage;

        var dayText = date.ToDateTime(TimeOnly.MinValue).ToString(includeMonth ? "ddd d. M." : "ddd d.", Czech);
        // The specialty belongs to the weekday, so it shows on every robot day, free or blocked (a holiday still says which specialty it would have been).
        var specialty = showSpecialty ? Specialty(date) : string.Empty;
        var blockedText = !string.IsNullOrWhiteSpace(slot.Label) ? $"svátek: {slot.Label.Trim()}" : IsWeekend(date) ? "víkend" : "volno";
        var status = pending ? $"{person} — čeká na schválení"
            : !free ? person ?? string.Empty
            : blocked ? blockedText
            : "volno k zápisu";
        var tone = pending ? "Pending" : !free ? (isMine ? "Mine" : "Taken") : blocked ? "Blocked" : "Free";
        var realText = realAfternoon is not null && realAfternoon.TryGetValue(date, out var real) ? $"Opicentrum: {real}" : string.Empty;

        return new DutyDayItem(
            date, dayText, specialty, status, tone,
            CanClaim: free && !blocked && calendar.MyName is not null,
            CanRelease: pending && (isMine || manage),
            ReleaseText: isMine ? "Odepsat se" : "Odmítnout",
            CanConfirm: pending && manage,
            CanEdit: manage,
            OpicentrumRealText: realText);
    }

    public static string Specialty(DateOnly date) => date.DayOfWeek switch
    {
        DayOfWeek.Monday or DayOfWeek.Tuesday => "urologie",
        DayOfWeek.Wednesday => "gynekologie",
        DayOfWeek.Thursday => "chirurgie břicha",
        DayOfWeek.Friday => "hrudní chirurgie",
        _ => string.Empty,
    };

    /// <summary>Runs one write and reloads; returns a message for the page to show, or null when it went through.</summary>
    public async Task<string?> RunAsync(Func<Task<DutyActionResult>> action)
    {
        var result = await action();
        await LoadAsync();
        return result switch
        {
            DutyActionResult.Ok => null,
            DutyActionResult.Conflict => "Tento den už mezitím někdo obsadil nebo čeká na schválení. Seznam je aktualizovaný.",
            DutyActionResult.NotPaired => "Nejste spárováni se jménem v kalendáři. Požádejte Admina nebo Modifiera.",
            DutyActionResult.Forbidden => "K této akci nemáte oprávnění.",
            _ => "Akce se nezdařila (zkontrolujte připojení).",
        };
    }

    public Task<string?> ClaimAsync(DutyDayItem item) => RunAsync(() => _service.ClaimAsync(item.Date, CalendarId));

    public Task<string?> ReleaseAsync(DutyDayItem item) => RunAsync(() => _service.ReleaseAsync(item.Date, CalendarId));

    public Task<string?> ConfirmAsync(DutyDayItem item) => RunAsync(() => _service.ConfirmAsync(item.Date, CalendarId));

    public Task<string?> SetAsync(DutyDayItem item, string? person) => RunAsync(() => _service.SetAsync(item.Date, person, CalendarId));

    public Task<DutyPairing?> GetPairingAsync() => _service.GetPairingAsync();

    public async Task<bool> EnsureWorkbookAsync()
    {
        await _service.RefreshWorkbookAsync();
        return _service.LocalWorkbookExists;
    }

    public Task<string?> PairAsync(string name, Guid? deviceId) => RunAsync(() => _service.PairAsync(name, deviceId));

    public async Task<string?> ImportAsync(Stream xlsx)
    {
        var error = await _service.ImportAsync(xlsx);
        await LoadAsync();
        return error;
    }
}

/// <summary>One day row. <see cref="Tone"/> drives the row colour: Free, Pending, Taken, Mine, Blocked.</summary>
public sealed record DutyDayItem(
    DateOnly Date, string DayText, string Specialty, string Status, string Tone,
    bool CanClaim, bool CanRelease, string ReleaseText, bool CanConfirm, bool CanEdit,
    string OpicentrumRealText = "")
{
    public bool HasOpicentrumRealText => OpicentrumRealText.Length > 0;
}
