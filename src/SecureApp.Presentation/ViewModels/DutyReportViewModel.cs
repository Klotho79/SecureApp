using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureApp.Presentation.Duty;

namespace SecureApp.Presentation.ViewModels;

/// <summary>
/// Report of the robot days an Admin/Modifier marked as really held, one month at a time: day, specialty and "Jméno Příjmení".
/// The page shows it as the preview; <see cref="CreatePdf"/> produces what gets printed.
/// </summary>
public sealed partial class DutyReportViewModel(DutyCalendarService service) : ObservableObject
{
    private static readonly CultureInfo Czech = new("cs-CZ");
    private DutyCalendar? _calendar;
    private DateOnly _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);

    [ObservableProperty]
    public partial ObservableCollection<DutyReportRow> Rows { get; set; } = [];

    [ObservableProperty]
    public partial string MonthTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TotalText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasRows { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    public bool IsEmpty => !HasRows;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    partial void OnHasRowsChanged(bool value) => OnPropertyChanged(nameof(IsEmpty));

    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));

    /// <summary>"yyyy-MM"; anything else keeps the current month.</summary>
    public void UseMonth(string? key)
    {
        if (DateOnly.TryParseExact(key + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            _month = parsed;
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (_calendar is null)
        {
            _calendar = service.LoadCachedCalendar(DutyCalendarService.Robot);
            if (_calendar is not null)
                Rebuild();
        }

        var hadCache = _calendar is not null;
        if (!hadCache) IsLoading = true;
        try
        {
            var fresh = await service.GetCalendarAsync(DutyCalendarService.Robot);
            if (fresh is not null)
            {
                _calendar = fresh;
                ErrorMessage = null;
                Rebuild();
            }
            else if (!hadCache)
            {
                ErrorMessage = "Relay zatím nezná Robotickou operativu.";
            }
        }
        catch (Exception ex)
        {
            if (!hadCache)
                ErrorMessage = $"Kalendář se nepodařilo načíst: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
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
    }

    private void Rebuild()
    {
        MonthTitle = _month.ToDateTime(TimeOnly.MinValue).ToString("MMMM yyyy", Czech);
        var slots = (_calendar?.Slots ?? [])
            .Where(s => s.Held && s.Person is not null && s.DateValue.Year == _month.Year && s.DateValue.Month == _month.Month)
            .OrderBy(s => s.Date, StringComparer.Ordinal);
        Rows = new ObservableCollection<DutyReportRow>(slots.Select(s => new DutyReportRow(s.DateValue, DutyCalendarViewModel.Specialty(s.DateValue), FullName(s.Person!))));
        HasRows = Rows.Count > 0;
        TotalText = $"Celkem proběhlo: {Rows.Count}";
    }

    /// <summary>The list holds surnames; the paired member's formal name (sent to Admin/Modifier) gives "Jméno Příjmení", the list name is the fallback.</summary>
    private string FullName(string person)
        => _calendar?.FullNames is { } names && names.TryGetValue(person, out var full) ? full : person.Trim();

    /// <summary>Writes the PDF for the month on screen; null when there is nothing to print.</summary>
    public string? CreatePdf() => HasRows ? DutyReportPdf.Create(_month, Rows) : null;
}
