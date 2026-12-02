using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureApp.Domain.Interfaces.Services;

namespace SecureApp.Presentation.ViewModels;

/// <summary>
/// Write or edit one notice of the Oznámení archive (2026-11-29; Admin/Modifier). Opened with <c>?sectionId=</c> (pre-selects the tab/folder
/// we came from) for a new notice, or <c>?noticeId=</c> to edit one. The "delete" confirmation lives in the page (codebase convention).
/// </summary>
public sealed partial class NoticeEditViewModel : ObservableObject, IQueryAttributable
{
    /// <summary>Earliest date the validity picker offers — old enough to show an already expired notice's own date.</summary>
    public static readonly DateTime MinExpiryDate = new(2020, 1, 1);

    private readonly INoticeService _notices;
    private Guid? _noticeId;
    private Guid? _initialSectionId;
    private IReadOnlyList<Guid?> _sectionIds = [null];
    private bool _loaded;

    public NoticeEditViewModel(INoticeService notices)
        => _notices = notices ?? throw new ArgumentNullException(nameof(notices));

    public bool IsExisting => _noticeId is not null;

    public string PageTitle => IsExisting ? "Upravit oznámení" : "Nové oznámení";

    /// <summary>"Nezařazené" first, then every tab/folder as its full path ("Léky › Výpadky").</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> SectionChoices { get; set; } = ["Nezařazené"];

    [ObservableProperty]
    public partial int SectionIndex { get; set; }

    [ObservableProperty]
    public partial string TitleText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BodyText { get; set; } = string.Empty;

    /// <summary>Highlighted for everybody (Admin/Modifier decide) — e.g. a drug outage or a new procedure.</summary>
    [ObservableProperty]
    public partial bool Important { get; set; }

    /// <summary>A notice with a validity stops being "current" after that day — it stays findable in the archive.</summary>
    [ObservableProperty]
    public partial bool HasExpiry { get; set; }

    [ObservableProperty]
    public partial DateTime ExpiryDate { get; set; } = DateTime.Today.AddDays(7);

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? StatusText { get; set; }

    public bool HasStatus => !string.IsNullOrEmpty(StatusText);

    public bool CanSave => !IsBusy;

    partial void OnStatusTextChanged(string? value) => OnPropertyChanged(nameof(HasStatus));

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanSave));

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("noticeId", out var n) && Guid.TryParse(n?.ToString(), out var noticeId))
            _noticeId = noticeId;
        if (query.TryGetValue("sectionId", out var s) && Guid.TryParse(s?.ToString(), out var sectionId) && sectionId != Guid.Empty)
            _initialSectionId = sectionId;
        OnPropertyChanged(nameof(IsExisting));
        OnPropertyChanged(nameof(PageTitle));
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (_loaded) return; // the page appears again after a dialog; do not throw the person's typing away
        IsBusy = true;
        try
        {
            var snapshot = await _notices.GetAsync();
            var tree = new NoticeTree(snapshot.Sections);

            var ids = new List<Guid?> { null };
            var labels = new List<string> { "Nezařazené" };
            foreach (var (section, _) in tree.Flatten())
            {
                ids.Add(section.Id);
                labels.Add(tree.PathText(section.Id));
            }
            _sectionIds = ids;
            SectionChoices = labels;

            Guid? wantedSection = _initialSectionId;
            if (_noticeId is { } id)
            {
                var notice = snapshot.Notices.FirstOrDefault(x => x.Id == id);
                if (notice is null)
                {
                    StatusText = "Toto oznámení už neexistuje.";
                    return;
                }
                if (!notice.IsReadable)
                {
                    StatusText = "Oznámení nejde přečíst (chybí klíč sdílené knihovny), takže ho nejde ani upravit.";
                    return;
                }
                TitleText = notice.Title;
                BodyText = notice.Body;
                Important = notice.Important;
                HasExpiry = notice.ExpiresAtUtc is not null;
                if (notice.ExpiresAtUtc is { } e)
                {
                    // Stored as the start of the day AFTER the last valid one — show that last valid day.
                    var lastDay = e.ToLocalTime().AddSeconds(-1).Date;
                    ExpiryDate = lastDay < MinExpiryDate ? MinExpiryDate : lastDay;
                }
                wantedSection = notice.SectionId;
            }

            var index = wantedSection is { } w ? ids.IndexOf(w) : 0;
            SectionIndex = index < 0 ? 0 : index;
            _loaded = true;
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>"Platí 1 den / týden / měsíc" — the quick choices for the typical short-lived notice.</summary>
    [RelayCommand]
    private void SetValidity(string days)
    {
        if (!int.TryParse(days, out var d)) return;
        HasExpiry = true;
        ExpiryDate = DateTime.Today.AddDays(d - 1);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        StatusText = null;
        if (string.IsNullOrWhiteSpace(TitleText) || string.IsNullOrWhiteSpace(BodyText))
        {
            StatusText = "Vyplňte nadpis i text oznámení.";
            return;
        }
        IsBusy = true;
        try
        {
            var section = SectionIndex >= 0 && SectionIndex < _sectionIds.Count ? _sectionIds[SectionIndex] : null;
            // Valid THROUGH the chosen day: it expires at the start of the next local day.
            DateTimeOffset? expires = HasExpiry
                ? new DateTimeOffset(DateTime.SpecifyKind(ExpiryDate.Date.AddDays(1), DateTimeKind.Local))
                : null;

            if (_noticeId is { } id)
                await _notices.UpdateNoticeAsync(id, section, TitleText, BodyText, Important, expires);
            else
                await _notices.CreateNoticeAsync(section, TitleText, BodyText, Important, expires);

            await Shell.Current.GoToAsync("..");
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Called by the page after the person confirmed.</summary>
    public async Task DeleteAsync()
    {
        if (_noticeId is not { } id) return;
        IsBusy = true;
        try
        {
            await _notices.DeleteNoticeAsync(id);
            await Shell.Current.GoToAsync("..");
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
