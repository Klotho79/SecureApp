using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureApp.Domain.Entities;
using SecureApp.Domain.Enums;
using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Domain.ValueObjects;
using SecureApp.Presentation.Infrastructure;

namespace SecureApp.Presentation.ViewModels;

/// <summary>
/// The Notification Hub's main list (NOTIFICATION_HUB_SPEC.md §3–§5, §13, §16) — one screen, filter
/// chips across the top narrowing a single query, results grouped by <see cref="NotificationCategory"/>
/// into collapsible sections (same <c>ContactSectionGroup</c>/<c>VisibleEntries</c> pattern
/// <c>ContactsViewModel</c> already established for a large collapsible list). Counters at the top
/// (Important/Unread/Today) answer spec §13's "what needs attention / what's new" before the user
/// even scrolls.
///
/// No MAUI dependency — page-count is fixed (<see cref="PageSize"/>) rather than true incremental
/// "load older" for this first pass; see NOTIFICATION_HUB_SPEC.md's Status section for what's
/// deliberately deferred (full Archive search/pagination is its own later phase, §4 of the spec's
/// own phase list).
/// </summary>
public sealed partial class NotificationsViewModel : ObservableObject
{
    private const int PageSize = 100;

    private readonly INotificationRepository _notificationRepository;
    private readonly IChatSessionRepository _chatSessionRepository;
    private readonly IGroupChatRepository _groupChatRepository;
    private readonly IWorkAssignmentRepository _workAssignmentRepository;
    private readonly ICurrentUserService _currentUserService;
    private readonly RolePreviewService _rolePreviewService;
    private readonly IRoomStatusService _roomStatusService;
    private readonly INoticeService _noticeService;

    /// <summary>How many current Oznámení came in since this device last opened them; the Nástěnka button is highlighted while it is above 0.</summary>
    [ObservableProperty]
    public partial int NoticeUnreadCount { get; set; }

    public bool HasUnreadNotices => NoticeUnreadCount > 0;

    public string NoticesButtonText => NoticeUnreadCount > 0 ? $"📢 Oznámení · nová {NoticeUnreadCount}" : "📢 Oznámení";

    /// <summary>Kokpit tile subtitle (2026-12-05) — same unread count as <see cref="NoticesButtonText"/>, split out so the Kokpit tile can show it on its own second line instead of appended after the emoji title.</summary>
    public string NoticesSubtitleText => NoticeUnreadCount > 0 ? $"Nových: {NoticeUnreadCount}" : "Vše přečteno";

    partial void OnNoticeUnreadCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasUnreadNotices));
        OnPropertyChanged(nameof(NoticesButtonText));
        OnPropertyChanged(nameof(NoticesSubtitleText));
    }

    /// <summary>Asks the archive (cached for a minute) what is unopened. Never blocks the dashboard and never shows an error — offline just leaves the button as it was.</summary>
    private async Task RefreshNoticeUnreadAsync()
    {
        var count = await NoticeUnreadTracker.GetUnreadCountAsync(_noticeService);
        if (count >= 0) NoticeUnreadCount = count;
    }

    [ObservableProperty]
    public partial ObservableCollection<NotificationSectionGroup> Sections { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool HasNoNotifications { get; set; }

    [ObservableProperty]
    public partial int ImportantCount { get; set; }

    [ObservableProperty]
    public partial int UnreadCount { get; set; }

    [ObservableProperty]
    public partial int TodayCount { get; set; }

    public ObservableCollection<NotificationFilterChip> FilterChips { get; }

    [ObservableProperty]
    public partial ObservableCollection<ChatQuickAccessItem> ChatQuickAccess { get; set; }

    [ObservableProperty]
    public partial bool HasChatQuickAccess { get; set; }

    [ObservableProperty]
    public partial bool HasNoChatQuickAccess { get; set; }

    /// <summary>True while the "Chat" filter chip is the active one — gates whether the quick-access chat/group list (below) renders at all, since it only makes sense for that one chip.</summary>
    [ObservableProperty]
    public partial bool IsChatFilterActive { get; set; }

    /// <summary>Admin-only Kokpit dashboard layout toggle (2026-12-04); non-Admins always use Classic.</summary>
    [ObservableProperty]
    public partial bool UseAdminCockpitLayout { get; set; }

    public bool UseClassicDashboardLayout => !UseAdminCockpitLayout;

    partial void OnUseAdminCockpitLayoutChanged(bool value) => OnPropertyChanged(nameof(UseClassicDashboardLayout));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTodaySummary))]
    public partial string TodaySummaryText { get; set; } = "Dnes bez přiřazení na rozpisu";

    public bool HasTodaySummary => TodaySummaryText.Length > 0;

    /// <summary>Raised so the Page (which alone can push a MAUI navigation) opens the tapped chat/group or jumps to a full browsing tab — same MAUI-free-ViewModel split this codebase already established elsewhere.</summary>
    public event Action<string>? RequestNavigate;

    partial void OnHasChatQuickAccessChanged(bool value) => HasNoChatQuickAccess = !value;

    public NotificationsViewModel(
        INotificationRepository notificationRepository,
        IChatSessionRepository chatSessionRepository,
        IGroupChatRepository groupChatRepository,
        IWorkAssignmentRepository workAssignmentRepository,
        ICurrentUserService currentUserService,
        RolePreviewService rolePreviewService,
        IRoomStatusService roomStatusService,
        INoticeService noticeService)
    {
        _noticeService = noticeService ?? throw new ArgumentNullException(nameof(noticeService));
        _notificationRepository = notificationRepository ?? throw new ArgumentNullException(nameof(notificationRepository));
        _chatSessionRepository = chatSessionRepository ?? throw new ArgumentNullException(nameof(chatSessionRepository));
        _groupChatRepository = groupChatRepository ?? throw new ArgumentNullException(nameof(groupChatRepository));
        _workAssignmentRepository = workAssignmentRepository ?? throw new ArgumentNullException(nameof(workAssignmentRepository));
        _currentUserService = currentUserService ?? throw new ArgumentNullException(nameof(currentUserService));
        _rolePreviewService = rolePreviewService ?? throw new ArgumentNullException(nameof(rolePreviewService));
        _roomStatusService = roomStatusService ?? throw new ArgumentNullException(nameof(roomStatusService));
        Sections = [];
        HasNoNotifications = true;
        ChatQuickAccess = [];
        HasNoChatQuickAccess = true;
        InitRoomStatusState();

        // Built once, with THIS instance's own SelectCommand baked in per chip (same "shared command
        // instance, no x:Reference back to the page" pattern this codebase already uses for
        // DirectoryMemberItem/PendingActivationItem-style rows), so the very first chip ("Vše") can
        // be marked selected before LoadAsync's first real query even runs.
        FilterChips =
        [
            new NotificationFilterChip("Vše", NotificationFilter.Default, SelectFilterCommand) { IsSelected = true },
            new NotificationFilterChip("Důležité", NotificationFilter.Default with { OnlyImportant = true }, SelectFilterCommand),
            new NotificationFilterChip("Nepřečtené", NotificationFilter.Default with { OnlyUnread = true }, SelectFilterCommand),
            new NotificationFilterChip("Chat", NotificationFilter.Default with { Category = NotificationCategory.Chat }, SelectFilterCommand),
            new NotificationFilterChip("Rozpis", NotificationFilter.Default with { Category = NotificationCategory.Schedule }, SelectFilterCommand),
            new NotificationFilterChip("Systém", NotificationFilter.Default with { Category = NotificationCategory.System }, SelectFilterCommand),
            new NotificationFilterChip("Archiv", NotificationFilter.Default with { ArchivedOnly = true }, SelectFilterCommand),
        ];
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        IsLoading = true;
        _ = RefreshNoticeUnreadAsync();
        try
        {
            var counts = await _notificationRepository.GetCountsAsync();
            ImportantCount = counts.ImportantCount;
            UnreadCount = counts.UnreadCount;
            TodayCount = counts.TodayCount;

            var activeChip = FilterChips.FirstOrDefault(c => c.IsSelected);
            var activeFilter = activeChip?.Filter ?? NotificationFilter.Default;
            var notifications = await _notificationRepository.GetPagedAsync(activeFilter, PageSize);

            // 2026-10-16, user's own ask ("přečtené zprávy už nezobrazuj na nástěnce") — once read, a
            // notification has served its purpose and shouldn't keep cluttering the dashboard under
            // ANY chip. "Archiv" is the one exception: it exists specifically to browse past/handled
            // items, read or not. "Nepřečtené" already excludes read ones at the SQL level, so this is
            // a no-op there.
            if (!activeFilter.ArchivedOnly)
                notifications = notifications.Where(n => !n.IsRead).ToList();

            BuildSections(notifications);

            // The "Chat" chip only ever filters Notification rows by Category — i.e. past
            // new-message ALERTS, which is empty until a message has actually arrived since this
            // feature shipped (2026-09-20, user caught this live: "v záložce chat na nástěnce se
            // chaty nezobrazují"). What's actually wanted here is quick access to the chats/groups
            // themselves, so this chip additionally loads a live list of them, same "open + write"
            // ask from the very first Notification Hub request.
            IsChatFilterActive = activeChip?.Filter.Category == NotificationCategory.Chat;
            if (IsChatFilterActive)
                await LoadChatQuickAccessAsync();
            else
            {
                ChatQuickAccess = [];
                HasChatQuickAccess = false;
            }

            await LoadRoomStatusAsync();
            UpdateOpicentrumBoardVisibility();
            UpdateAdminUiLayoutState();
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void UpdateAdminUiLayoutState()
    {
        var effectiveRole = _rolePreviewService.Resolve(_currentUserService.Current.Role);
        UiDesignSystem.Apply(effectiveRole);
        UseAdminCockpitLayout = UiDesignSystem.UseCockpitDashboard(effectiveRole);
    }

    private async Task LoadChatQuickAccessAsync()
    {
        try
        {
            var items = new List<ChatQuickAccessItem>();

            var sessions = await _chatSessionRepository.GetAllAsync();
            items.AddRange(sessions
                .Where(s => s.State != ChatSessionState.Closed)
                .GroupBy(s => Convert.ToHexStringLower(s.PeerIdentityPublicKey))
                .Select(g => g.OrderByDescending(s => s.ModifiedAtUtc).First())
                .Select(s => new ChatQuickAccessItem(s.PeerDisplayName, "💬", $"ChatPage?chatSessionId={s.Id}", OpenChatCommand)));

            var groups = await _groupChatRepository.GetAllAsync();
            items.AddRange(groups.Select(g => new ChatQuickAccessItem(g.Name, "👥", $"GroupChatPage?groupChatId={g.Id}", OpenChatCommand)));

            ChatQuickAccess = new ObservableCollection<ChatQuickAccessItem>(items.OrderBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase));
            HasChatQuickAccess = ChatQuickAccess.Count > 0;
        }
        catch
        {
            ChatQuickAccess = [];
            HasChatQuickAccess = false;
        }
    }

    [RelayCommand]
    private void OpenChat(ChatQuickAccessItem? item)
    {
        if (item is null) return;
        RequestNavigate?.Invoke(item.Route);
    }

    [RelayCommand]
    private async Task SelectFilterAsync(NotificationFilterChip? chip)
    {
        if (chip is null) return;
        foreach (var c in FilterChips)
            c.IsSelected = c == chip;
        await LoadAsync();
    }


    [RelayCommand]
    private async Task OpenNotificationAsync(NotificationListItem? item)
    {
        if (item is null) return;
        try
        {
            var notification = await _notificationRepository.GetByIdAsync(item.Id);
            if (notification is null) return;
            if (!notification.IsRead)
            {
                notification.MarkRead();
                await _notificationRepository.UpdateAsync(notification);
            }
        }
        finally
        {
            // Navigation itself lives in the Page's code-behind (needs Shell.Current) — mirrors the
            // DocumentBrowserViewModel/GroupChatViewModel split of "pure logic here, MAUI-touching
            // navigation at the call site" this codebase already established.
            RequestOpenDetail?.Invoke(item.Id);
        }
        await LoadAsync();
    }

    /// <summary>Raised after a tapped notification is marked read — the Page subscribes and does the actual <c>GoToAsync</c>, since Shell navigation needs a MAUI type this ViewModel deliberately doesn't reference.</summary>
    public event Action<Guid>? RequestOpenDetail;

    private void BuildSections(IReadOnlyList<Notification> notifications)
    {
        var groups = notifications
            .GroupBy(n => n.Category)
            .OrderBy(g => CategorySortOrder(g.Key))
            .Select(g => new NotificationSectionGroup(
                CategoryDisplayName(g.Key),
                g.Select(ToListItem).ToList(),
                // Today's/Yesterday's-equivalent default: the two highest-signal groups (Důležité via
                // priority-mixed categories aren't a single group here, so this just means "small
                // groups start open, large ones start collapsed" — spec §28's own suggested default,
                // adapted since this groups by category, not by day, for this first pass.
                initiallyExpanded: g.Count() <= 5))
            .ToList();

        Sections = new ObservableCollection<NotificationSectionGroup>(groups);
        HasNoNotifications = Sections.Count == 0;
    }

    private NotificationListItem ToListItem(Notification n) => new(
        n.Id,
        n.Title,
        n.Body,
        n.CreatedAtUtc.ToLocalTime().ToString("d. M. HH:mm", CultureInfo.CurrentCulture),
        n.IsRead,
        n.Priority.ToString(),
        OpenNotificationCommand);

    private static string CategoryDisplayName(NotificationCategory category) => category switch
    {
        NotificationCategory.Chat => "Zprávy",
        NotificationCategory.Group => "Skupiny",
        NotificationCategory.Library => "Knihovna",
        NotificationCategory.Logbook => "Logbook",
        NotificationCategory.System => "Systém",
        NotificationCategory.Schedule => "Rozpis",
        _ => "Ostatní"
    };

    private static int CategorySortOrder(NotificationCategory category) => category switch
    {
        NotificationCategory.System => 0,
        NotificationCategory.Chat => 1,
        NotificationCategory.Group => 2,
        NotificationCategory.Schedule => 3,
        NotificationCategory.Library => 4,
        NotificationCategory.Logbook => 5,
        _ => 6
    };
}

/// <summary>One collapsible category section — same <c>VisibleEntries</c>-gated-BindableLayout pattern as <c>ContactsViewModel.ContactSectionGroup</c>: empty until expanded, so a still-collapsed section costs nothing to render.</summary>
public sealed partial class NotificationSectionGroup : ObservableObject
{
    public string Name { get; }
    public IReadOnlyList<NotificationListItem> Entries { get; }
    public int Count => Entries.Count;

    public IReadOnlyList<NotificationListItem> VisibleEntries => IsExpanded ? Entries : [];

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    public NotificationSectionGroup(string name, IReadOnlyList<NotificationListItem> entries, bool initiallyExpanded)
    {
        Name = name;
        Entries = entries;
        IsExpanded = initiallyExpanded;
    }

    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(VisibleEntries));

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;
}

/// <summary>One notification row. <see cref="PriorityText"/> stays the English enum name (the XAML template colors it via DataTrigger, doesn't translate it) — same "wire-level concept stays English" convention already established for <c>DiagnosticLogItem.Level</c>/<c>TransportConnectionState</c>.</summary>
public sealed record NotificationListItem(Guid Id, string Title, string Preview, string TimeText, bool IsRead, string PriorityText, ICommand OpenCommand);

/// <summary>One row in the "Chat" chip's quick-access list (2026-09-20) — a live chat/group the user can jump straight into and write, not a notification. <see cref="Glyph"/> distinguishes a 1:1 (💬) from a group (👥) without a converter.</summary>
public sealed record ChatQuickAccessItem(string DisplayName, string Glyph, string Route, ICommand OpenCommand);

/// <summary>One filter chip — carries the shared <see cref="SelectCommand"/> instance, same per-item-shared-command pattern as <see cref="NotificationListItem.OpenCommand"/>.</summary>
public sealed partial class NotificationFilterChip : ObservableObject
{
    public string Label { get; }
    public NotificationFilter Filter { get; }
    public ICommand SelectCommand { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public NotificationFilterChip(string label, NotificationFilter filter, ICommand selectCommand)
    {
        Label = label;
        Filter = filter;
        SelectCommand = selectCommand;
    }
}
