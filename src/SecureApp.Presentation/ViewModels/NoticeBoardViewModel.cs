using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureApp.Domain.Enums;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Presentation.Infrastructure;
using SecureApp.Presentation.Views;

namespace SecureApp.Presentation.ViewModels;

/// <summary>A tab, folder or "back up" chip of the Oznámení screen. <see cref="IsSelected"/> highlights the tab the current view lives in.</summary>
public sealed record NoticeTabItem(Guid Id, string Text, bool IsSelected);

/// <summary>One notice card. <see cref="IsStarred"/> is this person's own star (private to the device).</summary>
public sealed partial class NoticeItem : ObservableObject
{
    public NoticeItem(Notice notice, bool isExpired, bool isStarred, string pathText, string meta, bool canEdit)
    {
        Notice = notice;
        IsExpired = isExpired;
        IsStarred = isStarred;
        PathText = pathText;
        Meta = meta;
        CanEdit = canEdit;
    }

    public Notice Notice { get; }
    public Guid Id => Notice.Id;
    public string Title => Notice.Title;
    public string Body => Notice.Body;

    /// <summary>The Admin/Modifier flag — shown highlighted to everybody. An expired notice no longer shouts.</summary>
    public bool ShowImportant => Notice.Important && !IsExpired;

    public bool IsExpired { get; }
    public string PathText { get; }
    public string Meta { get; }
    public bool CanEdit { get; }

    public double CardOpacity => IsExpired ? 0.65 : 1.0;

    [ObservableProperty]
    public partial bool IsStarred { get; set; }

    public string StarText => IsStarred ? "★" : "☆";

    partial void OnIsStarredChanged(bool value) => OnPropertyChanged(nameof(StarText));
}

/// <summary>
/// The Oznámení archive, opened from Nástěnka (2026-11-29, user's own ask; moved from Chaty 2026-11-30): everybody can look notices up later (tabs → folders, search incl.
/// expired ones), star them for themselves, and see the ones an Admin/Modifier flagged as important; Admin/Modifier also write them and
/// shape the tabs/folders (<see cref="NoticeStructureViewModel"/>). Not the full-screen admin message — that is written in Nastavení → Admin → Zprávy.
/// </summary>
public sealed partial class NoticeBoardViewModel : ObservableObject
{
    /// <summary>Pseudo-tab "Vše" — every notice.</summary>
    public static readonly Guid AllId = Guid.Empty;

    /// <summary>Pseudo-tab "Nezařazené" — notices that sit in no tab.</summary>
    public static readonly Guid UnassignedId = new("00000000-0000-0000-0000-000000000001");

    /// <summary>Pseudo-tab "Nové" — what was written or changed in the last <see cref="NoticeUnreadTracker.RecentDays"/> days. The screen opens on it; older notices are found in the tabs, "Vše" or by searching.</summary>
    public static readonly Guid RecentId = new("00000000-0000-0000-0000-000000000002");

    private static bool IsPseudo(Guid id) => id == AllId || id == UnassignedId || id == RecentId;

    private readonly INoticeService _notices;
    private readonly ICurrentUserService _currentUser;

    private NoticeSnapshot _snapshot = new([], []);
    private NoticeTree _tree = new([]);
    private HashSet<Guid> _stars = [];

    public NoticeBoardViewModel(INoticeService notices, ICurrentUserService currentUser)
    {
        _notices = notices ?? throw new ArgumentNullException(nameof(notices));
        _currentUser = currentUser ?? throw new ArgumentNullException(nameof(currentUser));
    }

    public ObservableCollection<NoticeTabItem> Tabs { get; } = [];

    /// <summary>The folders of the selected tab/folder, plus a "‹ back" chip when we are inside a folder.</summary>
    public ObservableCollection<NoticeTabItem> SubItems { get; } = [];

    public ObservableCollection<NoticeItem> Items { get; } = [];

    /// <summary>Only an Admin or Modifier writes notices and shapes the tabs; everybody else just reads.</summary>
    public bool CanEdit => _currentUser.Current.Role is Role.Admin or Role.Modifier;

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial string? StatusText { get; set; }

    public bool HasStatus => !string.IsNullOrEmpty(StatusText);

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    /// <summary>0 = Vše, 1 = ⭐ Moje, 2 = ❗ Důležité.</summary>
    [ObservableProperty]
    public partial int FilterIndex { get; set; }

    public bool IsFilterAll => FilterIndex == 0;
    public bool IsFilterMine => FilterIndex == 1;
    public bool IsFilterImportant => FilterIndex == 2;

    /// <summary>Also list notices past their validity (a search always does).</summary>
    [ObservableProperty]
    public partial bool ShowExpired { get; set; }

    [ObservableProperty]
    public partial Guid SelectedId { get; set; } = RecentId;

    /// <summary>"Léky › Výpadky" — where we are; empty on "Vše".</summary>
    [ObservableProperty]
    public partial string PathText { get; set; } = string.Empty;

    public bool HasPath => !string.IsNullOrEmpty(PathText);

    public bool HasSubItems => SubItems.Count > 0;

    /// <summary>What an empty list says — depends on whether anything is being filtered.</summary>
    [ObservableProperty]
    public partial string EmptyText { get; set; } = string.Empty;

    public bool HasEmptyText => !string.IsNullOrEmpty(EmptyText);

    private const int MaxRows = 200;

    /// <summary>"Zobrazeno prvních 200 z 340 …" — only when the list was cut.</summary>
    [ObservableProperty]
    public partial string LimitText { get; set; } = string.Empty;

    public bool HasLimitText => !string.IsNullOrEmpty(LimitText);

    partial void OnLimitTextChanged(string value) => OnPropertyChanged(nameof(HasLimitText));

    partial void OnStatusTextChanged(string? value) => OnPropertyChanged(nameof(HasStatus));

    partial void OnPathTextChanged(string value) => OnPropertyChanged(nameof(HasPath));

    partial void OnEmptyTextChanged(string value) => OnPropertyChanged(nameof(HasEmptyText));

    partial void OnSearchTextChanged(string value) => Rebuild();

    partial void OnShowExpiredChanged(bool value) => Rebuild();

    partial void OnSelectedIdChanged(Guid value) => Rebuild();

    partial void OnFilterIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterMine));
        OnPropertyChanged(nameof(IsFilterImportant));
        Rebuild();
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            await _currentUser.InitializeAsync();
            OnPropertyChanged(nameof(CanEdit));

            _snapshot = await _notices.GetAsync();
            _tree = new NoticeTree(_snapshot.Sections);
            NoticeStarStore.Prune(_snapshot.Notices.Select(n => n.Id));
            _stars = NoticeStarStore.Load();

            // The selected tab/folder may have been deleted meanwhile (by an Admin on another device).
            if (!IsPseudo(SelectedId) && !_tree.Contains(SelectedId))
                SelectedId = RecentId;

            StatusText = null;
            Rebuild();

            // The person has now opened the archive: the highlighted button on Nástěnka goes back to normal.
            NoticeUnreadTracker.MarkSeen(_snapshot.Notices);
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private void SelectSection(Guid id) => SelectedId = id;

    [RelayCommand]
    private void SetFilter(string index)
    {
        if (int.TryParse(index, out var i)) FilterIndex = i;
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    private void ToggleStar(NoticeItem? item)
    {
        if (item is null) return;
        item.IsStarred = NoticeStarStore.Toggle(item.Id);
        _stars = NoticeStarStore.Load();
        // Under "⭐ Moje" an un-starred notice leaves the list right away.
        if (FilterIndex == 1 && !item.IsStarred) Items.Remove(item);
        if (FilterIndex == 1) UpdateEmptyText();
    }

    [RelayCommand]
    private Task NewNoticeAsync()
        => Shell.Current.GoToAsync($"{nameof(NoticeEditPage)}?sectionId={(IsPseudo(SelectedId) ? Guid.Empty : SelectedId)}");

    [RelayCommand]
    private Task EditNoticeAsync(NoticeItem? item)
        => item is null ? Task.CompletedTask : Shell.Current.GoToAsync($"{nameof(NoticeEditPage)}?noticeId={item.Id}");

    [RelayCommand]
    private Task OpenStructureAsync() => Shell.Current.GoToAsync(nameof(NoticeStructurePage));

    /// <summary>Rebuilds the tab rows and the list from the cached snapshot — local only, no server round trip (typing in the search box stays instant).</summary>
    private void Rebuild()
    {
        var now = DateTimeOffset.UtcNow;
        var searching = !string.IsNullOrWhiteSpace(SearchText);

        // --- the tabs: Vše, every tab, Nezařazené (only when something sits there) ---
        var currentCount = (Func<IEnumerable<Notice>, int>)(list => list.Count(n => !n.IsExpired(now)));
        var selectedRoot = IsPseudo(SelectedId) ? (Guid?)SelectedId : _tree.RootOf(SelectedId);
        var recentSince = now.AddDays(-NoticeUnreadTracker.RecentDays);
        var recentCount = currentCount(_snapshot.Notices.Where(n => n.UpdatedAtUtc >= recentSince));
        Tabs.Clear();
        // No "Vše" tab (2026-11-30, user's own call): the structure is what an Admin/Modifier builds; "Nové" shows the last days, a search finds anything.
        Tabs.Add(new NoticeTabItem(RecentId, $"Nové ({recentCount})", selectedRoot == RecentId));
        foreach (var tab in _tree.Children(null))
        {
            var ids = _tree.SubtreeIds(tab.Id);
            var count = currentCount(_snapshot.Notices.Where(n => n.SectionId is { } s && ids.Contains(s)));
            Tabs.Add(new NoticeTabItem(tab.Id, $"{tab.Name} ({count})", selectedRoot == tab.Id));
        }
        var unassigned = _snapshot.Notices.Where(n => n.SectionId is not { } s || !_tree.Contains(s)).ToList();
        if (unassigned.Count > 0)
            Tabs.Add(new NoticeTabItem(UnassignedId, $"Nezařazené ({currentCount(unassigned)})", selectedRoot == UnassignedId));

        // --- the folders of the selected tab/folder, with a way back up ---
        SubItems.Clear();
        if (!IsPseudo(SelectedId) && _tree.Get(SelectedId) is { } selected)
        {
            if (selected.ParentId is { } parentId && _tree.Get(parentId) is { } parent)
                SubItems.Add(new NoticeTabItem(parentId, $"‹ {parent.Name}", false));
            foreach (var folder in _tree.Children(selected.Id))
            {
                var ids = _tree.SubtreeIds(folder.Id);
                var count = currentCount(_snapshot.Notices.Where(n => n.SectionId is { } s && ids.Contains(s)));
                SubItems.Add(new NoticeTabItem(folder.Id, $"📁 {folder.Name} ({count})", false));
            }
            PathText = _tree.PathText(SelectedId);
        }
        else
        {
            PathText = SelectedId == UnassignedId ? "Nezařazené"
                : SelectedId == RecentId ? $"Posledních {NoticeUnreadTracker.RecentDays} dní"
                : string.Empty;
        }
        OnPropertyChanged(nameof(HasSubItems));

        // --- the list ---
        IEnumerable<Notice> query = _snapshot.Notices;
        if (searching)
        {
            // A search looks through EVERYTHING, expired notices included — that is what "dohledat zpětně" is for.
            var terms = NoticeTree.Fold(SearchText).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            query = query.Where(n =>
            {
                var haystack = NoticeTree.Fold($"{n.Title} {n.Body} {SectionPath(n)} {n.AuthorName}");
                return terms.All(haystack.Contains);
            });
        }
        else
        {
            if (SelectedId == RecentId)
                query = query.Where(n => n.UpdatedAtUtc >= recentSince);
            else if (SelectedId == UnassignedId)
                query = query.Where(n => n.SectionId is not { } s || !_tree.Contains(s));
            else if (SelectedId != AllId)
            {
                var ids = _tree.SubtreeIds(SelectedId);
                query = query.Where(n => n.SectionId is { } s && ids.Contains(s));
            }
            if (!ShowExpired)
                query = query.Where(n => !n.IsExpired(now));
        }

        if (FilterIndex == 1) query = query.Where(n => _stars.Contains(n.Id));
        else if (FilterIndex == 2) query = query.Where(n => n.Important && !n.IsExpired(now));

        var canEdit = CanEdit;
        var ordered = query
            .OrderBy(n => n.Important && !n.IsExpired(now) ? 0 : 1)
            .ThenByDescending(n => n.CreatedAtUtc)
            .ToList();
        // A very long list would make the screen heavy to build; the person narrows it with a tab or the search instead.
        var rows = ordered
            .Take(MaxRows)
            .Select(n => new NoticeItem(n, n.IsExpired(now), _stars.Contains(n.Id), SectionPath(n), BuildMeta(n, now), canEdit))
            .ToList();
        LimitText = ordered.Count > MaxRows ? $"Zobrazeno prvních {MaxRows} z {ordered.Count} — vyberte záložku nebo hledejte." : string.Empty;

        Items.Clear();
        foreach (var row in rows) Items.Add(row);
        UpdateEmptyText();
    }

    private void UpdateEmptyText()
    {
        if (Items.Count > 0) { EmptyText = string.Empty; return; }
        if (_snapshot.Notices.Count == 0) { EmptyText = "Zatím tu není žádné oznámení."; return; }
        EmptyText = !string.IsNullOrWhiteSpace(SearchText) ? "Nic takového se nenašlo."
            : FilterIndex == 1 ? "Zatím nemáte nic označeno hvězdičkou."
            : FilterIndex == 2 ? "Žádné důležité oznámení."
            : SelectedId == RecentId ? $"Za posledních {NoticeUnreadTracker.RecentDays} dní nic nového. Starší oznámení najdete v záložkách nebo hledáním."
            : "Tady nic není. (Prošlá oznámení se ukážou po zapnutí „I prošlá“ nebo při hledání.)";
        if (_tree.Children(null).Count == 0 && SelectedId == RecentId && string.IsNullOrWhiteSpace(SearchText) && FilterIndex == 0 && _snapshot.Notices.Count > 0)
            EmptyText += CanEdit ? " Záložky si vytvoříte tlačítkem „Záložky“ nahoře." : " Záložky zatím nikdo nevytvořil.";
    }

    private string SectionPath(Notice n)
        => n.SectionId is { } s && _tree.Contains(s) ? _tree.PathText(s) : "Nezařazené";

    private static string BuildMeta(Notice n, DateTimeOffset now)
    {
        var meta = $"{n.CreatedAtUtc.ToLocalTime():d. M. yyyy H:mm} · {n.AuthorName}";
        if (n.ExpiresAtUtc is { } e)
            meta += n.IsExpired(now) ? $" · prošlo {e.ToLocalTime():d. M. yyyy}" : $" · platí do {e.ToLocalTime():d. M. yyyy}";
        return meta;
    }
}
