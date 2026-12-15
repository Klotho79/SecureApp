using Microsoft.Maui.Storage;
using SecureApp.Presentation.Infrastructure;
using SecureApp.Presentation.Views;

namespace SecureApp.Presentation;

public partial class AppShell : Shell
{
	/// <summary>Route factories that keep chat/group pages in memory and reuse them on revisit (2026-09-13) — see CachedRouteFactory. The navigating code sets <c>PendingKey</c> on the matching one right before GoToAsync.</summary>
	public static readonly CachedRouteFactory ChatPageFactory = new(typeof(Views.ChatPage));
	public static readonly CachedRouteFactory GroupChatPageFactory = new(typeof(Views.GroupChatPage));

	/// <summary>Shared with <c>SettingsViewModel</c>'s own show/hide toggles — see <see cref="RebuildTabBar"/>'s own remarks. Key spelling kept unchanged from before this was generalized (2026-09-16) so an existing install's already-stored preference still applies.</summary>
	// 2026-10-05 — Windows multi-profile login: prefixed per-profile (properties instead of consts —
	// transparent to every existing caller of these), see ArchivedChatsStore's own identical remarks
	// and Profiles.ActiveProfile.
	public static string LogbookVisibilityPreferenceKey => Profiles.ActiveProfile.PrefKey("logbook_visible");
	public static string ChatsTabVisibilityPreferenceKey => Profiles.ActiveProfile.PrefKey("tab_chaty_visible");
	public static string FilesTabVisibilityPreferenceKey => Profiles.ActiveProfile.PrefKey("tab_soubory_visible");
	public static string ContactsTabVisibilityPreferenceKey => Profiles.ActiveProfile.PrefKey("tab_kontakty_visible");
	public static string NotificationsTabVisibilityPreferenceKey => Profiles.ActiveProfile.PrefKey("tab_oznameni_visible");
	public static string RedakceTabVisibilityPreferenceKey => Profiles.ActiveProfile.PrefKey("tab_redakce_visible");

	/// <summary>
	/// Every tab that can be hidden (2026-09-16, user's own ask: "chci mít možnost schovávat
	/// jednotlivé menu kromě settings samozřejmě") plus how, in the desired FINAL order — Nastavení
	/// itself is deliberately absent: it's declared directly in AppShell.xaml, always last, and
	/// RebuildTabBar never touches it, so there's always at least one tab left regardless of what
	/// the user hides. Logbook's own default (hidden until turned on) is unchanged; the other three
	/// default to visible, matching how they've always behaved before this toggle existed.
	/// </summary>
	private (Tab Tab, string PreferenceKey, bool DefaultVisible)[] _hideableTabs = null!;

	private Tab? _logbookTab;

	public AppShell()
	{
		InitializeComponent();

		// Logbook (2026-09-09) — its Tab object didn't exist in XAML before this pass (created here,
		// once, same as the others now are) since it was the only one ever hidden by default.
		_logbookTab = new Tab
		{
			Title = "📓 Logbook",
			Items = { new ShellContent { ContentTemplate = new DataTemplate(typeof(LogbookPage)), Route = "LogbookTab" } }
		};

		// Chaty is on every platform (2026-11-21): a phone shows encrypted + unencrypted chats, PC/Mac only the
		// unencrypted ones (they live on the relay) — see Infrastructure.ChatPlatform. This briefly (same day) removed the
		// tab on desktop; the user then asked for unencrypted chat on PC/Mac, so it is a normal hideable tab everywhere.
		_hideableTabs =
		[
			(NotificationsTab, NotificationsTabVisibilityPreferenceKey, true),
			(ChatsTab, ChatsTabVisibilityPreferenceKey, true),
			(FilesTab, FilesTabVisibilityPreferenceKey, true),
			(ContactsTab, ContactsTabVisibilityPreferenceKey, true),
			(RedakceTab, RedakceTabVisibilityPreferenceKey, true),
			(_logbookTab, LogbookVisibilityPreferenceKey, false),
		];

		RebuildTabBar();

		// Android's Shell can restore whatever tab was last active before the app was closed rather
		// than always opening on the first TabBar item (2026-09-22, user's own ask: the app should
		// always open on Nástěnka) — force it explicitly on every fresh launch instead of relying on
		// that default. Guarded: falls back to whatever tab IS visible if the user has hidden Nástěnka
		// itself via its own toggle.
		if (Preferences.Default.Get(NotificationsTabVisibilityPreferenceKey, true))
			CurrentItem = NotificationsTab;

		// DocumentBrowserPage, ChatListPage, LibraryPage, and SettingsPage are the four
		// TabBar sections declared directly in AppShell.xaml — no RegisterRoute needed for
		// those, Shell resolves tab ShellContents on its own. Only detail/pushed pages
		// (reached via GoToAsync, not tab taps) need an explicit route registration here.

		// Reached via GoToAsync from DocumentBrowserPage, carrying a documentId query
		// parameter that DocumentViewerViewModel.ApplyQueryAttributes picks up.
		Routing.RegisterRoute(nameof(DocumentViewerPage), typeof(DocumentViewerPage));

		// CMS document editor (CMS_PLAN.md, phase 2a) — PC only; reached from the Documents toolbar
		// ("Nový dokument") and from the viewer's "Upravit" on a CMS document (documentId query).
		Routing.RegisterRoute(nameof(CmsEditorPage), typeof(CmsEditorPage));

		// Full-screen pinch-zoom for a CMS inline image (CMS_PLAN.md, phase 3) — reached by tapping
		// the image in CmsDocumentView, a local file path query parameter.
		Routing.RegisterRoute(nameof(CmsImageViewerPage), typeof(CmsImageViewerPage));
		Routing.RegisterRoute(nameof(ChangelogPage), typeof(ChangelogPage));

		// CMS annotation moderation queue (CMS_PLAN.md, phase 5) — reached via "📋 Otevřít frontu" on
		// RedakcePage, Admin/Modifier only (RedakceViewModel.CanAssignCms gates the button).
		Routing.RegisterRoute(nameof(CmsAnnotationQueuePage), typeof(CmsAnnotationQueuePage));
		Routing.RegisterRoute(nameof(DutyCalendarPage), typeof(DutyCalendarPage));
		Routing.RegisterRoute(nameof(DutyReportPage), typeof(DutyReportPage));

		// One Redakce action in its own window (2026-10-26) — Redakce itself is a menu of buttons.
		Routing.RegisterRoute(nameof(RedakceSectionPage), typeof(RedakceSectionPage));

		// Admin/Modifier overview of unfinished and waiting documents (2026-10-26), from Redakce.
		Routing.RegisterRoute(nameof(InProgressDocumentsPage), typeof(InProgressDocumentsPage));

		// Upload, drafts and the document review queue (2026-10-02; queue inline since 2026-11-14) —
		// reached via Redakce → "Obsah knihovny".
		Routing.RegisterRoute(nameof(LibraryManagePage), typeof(LibraryManagePage));

		// Sub-category detail, reached by tapping a card on LibraryPage's browse grid (2026-10-02).
		Routing.RegisterRoute(nameof(LibrarySubcategoryDetailPage), typeof(LibrarySubcategoryDetailPage));
		Routing.RegisterRoute(nameof(GcsCalculatorPage), typeof(GcsCalculatorPage));
		Routing.RegisterRoute(nameof(MurrayScoreCalculatorPage), typeof(MurrayScoreCalculatorPage));
		Routing.RegisterRoute(nameof(AcuteStateReferencePage), typeof(AcuteStateReferencePage));

		// Reached via the '+ Nový chat' button on ChatListPage — the one screen for encrypted/unencrypted, 1:1/group.
		Routing.RegisterRoute(nameof(NewConversationPage), typeof(NewConversationPage));
		// The Oznámení archive (tabs/folders, stars) and its two Admin/Modifier screens (2026-11-29).
		Routing.RegisterRoute(nameof(NoticeBoardPage), typeof(NoticeBoardPage));
		Routing.RegisterRoute(nameof(NoticeEditPage), typeof(NoticeEditPage));
		Routing.RegisterRoute(nameof(NoticeStructurePage), typeof(NoticeStructurePage));

		// Reached via GoToAsync from ChatListPage/NewConversationViewModel, carrying a chatSessionId query
		// parameter that ChatViewModel.ApplyQueryAttributes picks up. Registered with a caching factory
		// (2026-09-13) so reopening the same chat reuses the already-built page instead of rebuilding it.
		Routing.RegisterRoute(nameof(ChatPage), ChatPageFactory);

		// Unencrypted chat (2026-11-21) — opened from its row in the ChatListPage list; the thread takes
		// chatId/group/title query parameters (PlainChatViewModel.ApplyQueryAttributes).
		Routing.RegisterRoute(nameof(PlainChatPage), typeof(PlainChatPage));
		Routing.RegisterRoute(nameof(PlainChatMembersPage), typeof(PlainChatMembersPage));

		// Reached via GoToAsync from ChatListPage/NewGroupViewModel, carrying a groupChatId query
		// parameter that GroupChatViewModel.ApplyQueryAttributes picks up. Caching factory (2026-09-13),
		// same reasoning as ChatPage above.
		Routing.RegisterRoute(nameof(GroupChatPage), GroupChatPageFactory);

		// Logbook (2026-09-09) — reached via GoToAsync from LogbookPage, carrying a checklistId
		// query parameter that LogbookChecklistViewModel.ApplyQueryAttributes picks up. LogbookPage
		// itself is the 5th TabBar tab added conditionally above, not a registered route.
		Routing.RegisterRoute(nameof(LogbookChecklistPage), typeof(LogbookChecklistPage));

		// Logbook catalog management (2026-09-10) — split out of LogbookPage itself (the user's own
		// ask: keep daily-use actions — recording a procedure, ticking a checklist — off the same
		// screen as admin/modifier catalog edits). Reached via a button on LogbookPage, no query
		// parameters.
		Routing.RegisterRoute(nameof(LogbookManagePage), typeof(LogbookManagePage));

		// Notification Hub (2026-09-20, see NOTIFICATION_HUB_SPEC.md) — reached via GoToAsync from
		// NotificationsPage, carrying a notificationId query parameter that
		// NotificationDetailViewModel.ApplyQueryAttributes picks up. NotificationsPage itself is the
		// leading TabBar tab added above, not a registered route.
		Routing.RegisterRoute(nameof(NotificationDetailPage), typeof(NotificationDetailPage));

		// Stav sálů (2026-10-14) — reached via the gated "Status" button on NotificationsPage; global
		// like Smart Search below, not tied to any one tab.
		Routing.RegisterRoute(nameof(RoomStatusPage), typeof(RoomStatusPage));

		// Opicentrum roster/volno board (2026-10-21) — reached via a gated nav button on
		// NotificationsPage; global like Stav sálů above, not tied to any one tab.
		Routing.RegisterRoute(nameof(OpicentrumBoardPage), typeof(OpicentrumBoardPage));
		// Doctors'/workplaces' settings for the position suggestions (2026-10-25) — from the Pozice board.
		Routing.RegisterRoute(nameof(OpicentrumStaffingPage), typeof(OpicentrumStaffingPage));
		// Admin's private home-AI chat (2026-11-10) — opened from Settings → Admin → AI.
		Routing.RegisterRoute(nameof(HomeAiPage), typeof(HomeAiPage));
		// Barvy typů rozpisu (2026-12-13) — opened from Settings → Vzhled, moved off the main tab onto its own page.
		Routing.RegisterRoute(nameof(AssignmentColorsPage), typeof(AssignmentColorsPage));

		// Smart Search (2026-09-20, Phase 4 — see NOTIFICATION_HUB_SPEC.md) — reached via the 🔍
		// button on NotificationsPage; global, not tied to any one tab, so a plain pushed route
		// rather than a TabBar entry.
		Routing.RegisterRoute(nameof(SmartSearchPage), typeof(SmartSearchPage));

		// Moje kontakty (2026-09-20) — reached via the ➕ button on ContactsPage.
		Routing.RegisterRoute(nameof(AddContactPage), typeof(AddContactPage));

		// Workplace/Calendar (2026-09-20, Phase 5 — see NOTIFICATION_HUB_SPEC.md) — reached via the
		// 📅 button on NotificationsPage; global like Smart Search above, not tied to any one tab.
		// AddAssignmentPage carries date (+ optional assignmentId) query parameters that
		// AddAssignmentViewModel.ApplyQueryAttributes picks up.
		Routing.RegisterRoute(nameof(WorkplacePage), typeof(WorkplacePage));
		Routing.RegisterRoute(nameof(AddAssignmentPage), typeof(AddAssignmentPage));
	}

	/// <summary>Tabs (and Soubory's sub-tabs) in the order last visited, most recent last — see <see cref="OnBackButtonPressed"/>.</summary>
	private readonly List<ShellContent> _tabHistory = [];

	protected override void OnNavigated(ShellNavigatedEventArgs args)
	{
		base.OnNavigated(args);
#if WINDOWS
		// A pushed page can bring a new back button into the title bar — tint it too (see TitleBarBackButtonTint).
		var window = Window?.Handler?.PlatformView as Microsoft.UI.Xaml.Window;
		Dispatcher.Dispatch(() => SecureApp.Presentation.Infrastructure.TitleBarBackButtonTint.Apply(window));
#endif
		if (CurrentItem?.CurrentItem?.CurrentItem is not { } content) return;
		_tabHistory.Remove(content);
		_tabHistory.Add(content);
	}

	/// <summary>
	/// System back (2026-10-25, user: "aby se systemovym navratovym tlacitkem clovek mohl vratit na predchozi
	/// okno"). Pushed pages already pop in base; on a tab's root page Android used to leave the app, even when
	/// the tab was opened from a Nástěnka button ("//ContactsTab", "//LibraryTab", …). Now back returns to the
	/// previously visited tab, then to Nástěnka, and only from Nástěnka's root leaves the app.
	/// </summary>
	protected override bool OnBackButtonPressed()
	{
		if (base.OnBackButtonPressed()) return true;
		if (Items.Count == 0 || Items[0] is not TabBar tabBar || tabBar.CurrentItem?.CurrentItem is not { } current) return false;

		_tabHistory.Remove(current);
		while (_tabHistory.Count > 0)
		{
			var previous = _tabHistory[^1];
			if (previous.Parent is ShellSection section && tabBar.Items.Contains(section))
			{
				section.CurrentItem = previous;
				tabBar.CurrentItem = section;
				return true;
			}
			_tabHistory.RemoveAt(_tabHistory.Count - 1); // its tab was hidden meanwhile
		}

		if (tabBar.CurrentItem != NotificationsTab && tabBar.Items.Contains(NotificationsTab))
		{
			tabBar.CurrentItem = NotificationsTab;
			return true;
		}

		_tabHistory.Add(current); // leaving the app; the current tab stays the newest entry
		return false;
	}

	/// <summary>
	/// Sets one tab's show/hide preference and re-applies the whole TabBar live (2026-09-10, user's
	/// own ask for Logbook originally: "aby se změny v nastavení projevili hned a ne až po
	/// restartu"; generalized 2026-09-16 to every tab). Called from each of <c>SettingsViewModel</c>'s
	/// <c>OnIs*TabVisibleChanged</c> partial-property hooks — still a genuinely per-device display
	/// preference (see <c>IsLogbookVisible</c>'s own remarks), not something synced to other devices.
	/// </summary>
	public void ApplyTabVisibility(string preferenceKey, bool visible)
	{
		Preferences.Default.Set(preferenceKey, visible);
		RebuildTabBar();
	}

	/// <summary>
	/// Rebuilds the live TabBar from <see cref="_hideableTabs"/> against each entry's CURRENT
	/// preference value, in that list's fixed order, always inserted right before the last item
	/// (Nastavení, declared directly in AppShell.xaml and never touched here — so there's always at
	/// least one tab left no matter what's hidden). Manipulating <c>TabBar.Items</c> directly
	/// (Remove then Insert) is a live, Shell-observed collection — Remove on an item not currently
	/// present is a harmless no-op, which is what makes rebuilding from scratch on every call safe
	/// and simple instead of diffing old vs. new visibility. The earlier per-tab "toggle IsVisible
	/// after the fact" approach was dropped for Logbook specifically because it proved unreliable
	/// across this app's own platform testing — this Insert/Remove approach has always worked.
	/// </summary>
	private void RebuildTabBar()
	{
		if (Items.Count == 0 || Items[0] is not TabBar tabBar) return;

		// Diff, never remove-all/re-add: the device policy re-applies every few minutes, and
		// removing the active tab (even briefly) desyncs Android's bottom nav from Shell — the
		// screen jumps to Nastavení while Shell still thinks it's on Nástěnka.
		var desired = _hideableTabs
			.Where(t => Preferences.Default.Get(t.PreferenceKey, t.DefaultVisible))
			.Select(t => (ShellSection)t.Tab)
			.ToList();
		var current = tabBar.Items.Where(i => _hideableTabs.Any(h => h.Tab == i)).ToList();
		if (desired.SequenceEqual(current)) return;

		foreach (var (tab, _, _) in _hideableTabs)
		{
			if (!desired.Contains(tab))
				tabBar.Items.Remove(tab);
		}

		for (var i = 0; i < desired.Count; i++)
		{
			if (!tabBar.Items.Contains(desired[i]))
				tabBar.Items.Insert(i, desired[i]);
		}
	}
}
