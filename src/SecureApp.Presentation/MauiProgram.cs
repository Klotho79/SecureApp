using CommunityToolkit.Maui;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.Devices;
using Microsoft.Maui.Storage;
using SecureApp.Data;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Presentation.Contacts;
using SecureApp.Presentation.Diagnostics;
using SecureApp.Presentation.Infrastructure;
using SecureApp.Presentation.Library;
using SecureApp.Presentation.Logbook;
using SecureApp.Presentation.Rendering;
using SecureApp.Presentation.Transport;
using SecureApp.Presentation.ViewModels;
using SecureApp.Presentation.Views;
using SecureApp.Presentation.Workplace;
using SkiaSharp.Views.Maui.Controls.Hosting;

namespace SecureApp.Presentation;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		AppStartup.Begin();
		FontScaling.Register();

#if WINDOWS
		// Admin-only local-AI PDF translation (2026-10-05) — QuestPDF requires this exact one-time
		// call before its first use or it throws at runtime. Community license: free for this app's
		// non-commercial internal team use (see SecureApp.Presentation.csproj's own remarks).
		//
		// Windows-only guard (2026-10-06, real crash fix): this used to run unconditionally on every
		// platform. QuestPDF's native libQuestPdfSkia.so got bundled into the Android APK too (the
		// PackageReference had no platform Condition either — now fixed in the .csproj) and needs
		// libstdc++.so.6, which modern Android no longer ships — touching QuestPDF.Settings at all
		// forced that native load and crashed the app at startup, on every launch, on every screen.
		QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
#endif

		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.UseSkiaSharp() // Registers the SkiaSharp rendering handlers for the in-app document/image viewer.
			// isAndroidForegroundServiceEnabled: false (new required parameter as of 8.0.0, 2026-10-04
			// bump) — this app's video playback is local-only document viewing (see
			// DocumentViewerViewModel's own remarks: decrypt to a temp file, play, nothing streams),
			// never a background/podcast-style use case that needs to keep playing once the user
			// leaves the app, so the extra foreground-service plumbing has nothing to do here.
			.UseMauiCommunityToolkitMediaElement(isAndroidForegroundServiceEnabled: false) // In-app video playback for the document viewer (2026-10-03).
			.ConfigureFonts(fonts =>
			{
				// 2026-09-06 visual redesign — a serif for headings/document titles (reads as
				// clinical/editorial authority) paired with a sans for everything else.
				// 2026-10-24: only the faces the XAML actually names are bundled (SpectralSemibold, PlexSans);
				// the unused OpenSans-Semibold, Spectral Medium/Bold and the IBM Plex variable font were ~1.2 MB.
				fonts.AddFont("Spectral-SemiBold.ttf", "SpectralSemibold");
				// Body/UI font (2026-09-13): the "PlexSans" alias — used across the XAML for every
				// Label/Button/Entry — maps to the STATIC OpenSans, not the variable IBMPlexSans it used
				// before. Measured on the S23+: swapping the variable font for a static face made opening a
				// chat markedly smoother (the user confirmed) — variable-font text rendering is much heavier
				// on Android. To restore the exact IBM Plex look later, bundle static IBM Plex Sans weight
				// files and point this alias at them — just keep it static, not variable.
				fonts.AddFont("OpenSans-Regular.ttf", "PlexSans");
			});

		// MUST run after UseMauiApp (2026-10-09, real root cause of the 1.55 recurrence): UseMauiApp
		// is where MAUI Controls appends its own InputView.MapIsFocused to the Entry/Editor/SearchBar
		// mappers. Registered before it (as it used to be, next to FontScaling), the guard was the
		// thing being wrapped — Controls' append then ran MapIsFocused OUTSIDE our try/catch. See
		// InputFocusCrashGuard's own remarks.
		InputFocusCrashGuard.Register();
#if WINDOWS
		TitleBarBackButtonTint.Register(builder);
#endif

#if DEBUG
		builder.Logging.AddDebug();
#endif

		// Manual multi-"device" testing convenience (Milestone 5 chat, no relay deployed
		// anywhere yet): set SECUREAPP_DATA_DIR before launching the built .exe to run two
		// isolated identities side-by-side on one machine (e.g. $env:SECUREAPP_DATA_DIR =
		// "C:\Temp\SecureApp-Alice"; .\SecureApp.Presentation.exe, then again with "...-Bob"
		// in a second window) — separate SQLite DB *and* separate vault keys (see
		// MauiSecureVaultKeyStore's keyPrefix remarks), so the two never collide. Empty/unset
		// in the normal single-identity case, which is still the only thing any real device
		// needs.
		// 2026-10-05 — Windows multi-profile login (Profiles.ActiveProfile) reuses this exact same
		// override mechanism, just sourced from the logged-in profile's own folder instead of this
		// env var; the env var still wins when set, so manual multi-identity dev testing is unaffected.
		var dataDirOverride = Environment.GetEnvironmentVariable("SECUREAPP_DATA_DIR") ?? SecureApp.Presentation.Profiles.ActiveProfile.DataDirectoryOverride;
		var vaultKeyPrefix = string.IsNullOrWhiteSpace(dataDirOverride) ? "" : "test:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(dataDirOverride)))[..12];

		// --- Core infrastructure registration (Step 2) ---
		// The Data layer never touches MAUI platform APIs directly; the app-data
		// directory is resolved here (Presentation) and handed down as configuration.
		//
		// IMPORTANT: passed as a factory, not a pre-built DataStorageOptions. Calling
		// FileSystem.AppDataDirectory eagerly *here* (before builder.Build() returns)
		// touches WinRT/COM before the Windows UI thread's apartment is initialized,
		// which silently terminates the app on startup with no exception/event-log entry.
		// The factory defers it until something actually resolves DataStorageOptions,
		// which only happens after the app has launched.
		// Default display name (2026-09-19): the OS-reported device name instead of the old
		// hardcoded "Local User" placeholder — a never-configured or freshly-reset device (identity
		// resets, see TransportEndpointConfiguration's own remarks) must never need a human to give
		// it a presentable name before it's usable in the relay directory/chat rosters. Deferred via
		// factory for the same WinRT/COM-before-UI-thread-ready reason as DataStorageOptions above.
		builder.Services.AddDataInfrastructure(
			() => new DataStorageOptions(string.IsNullOrWhiteSpace(dataDirOverride) ? FileSystem.AppDataDirectory : dataDirOverride),
			() => DeviceInfo.Current.Name,
			() => TrustedAdminDevices.IsThisDevice());

		// ISecureVaultKeyStore lives here rather than in SecureApp.Data because it needs
		// Microsoft.Maui.Storage.ISecureStorage (Android Keystore / iOS+macOS Keychain /
		// Windows DPAPI-Credential Locker), which the platform-agnostic Data class library
		// cannot reference. BouncyCastleCryptoService (registered in AddDataInfrastructure
		// above) depends on this interface, resolved here regardless of which layer's
		// registration call runs first.
		builder.Services.AddSingleton(SecureStorage.Default);
		builder.Services.AddSingleton<ISecureVaultKeyStore>(sp => new MauiSecureVaultKeyStore(sp.GetRequiredService<ISecureStorage>(), vaultKeyPrefix));

		// IDocumentRenderingService lives here for the same reason — it needs SkiaSharp/PDFtoImage,
		// which the platform-agnostic Data class library cannot reference. It does pull
		// IDocumentRepository/ICryptoService/ISpreadsheetParsingService from Data's own
		// registrations above, just like the other direction works for ISecureVaultKeyStore.
		builder.Services.AddScoped<IDocumentRenderingService, DocumentRenderingService>();

		// Milestone 4 (DLP): platform-specific screen-capture prevention. Lives under
		// Platforms/<Platform>/NativeDlpService.cs for the same reason ISecureVaultKeyStore/
		// IDocumentRenderingService do — needs APIs this platform-agnostic-by-design app
		// otherwise avoids referencing outside Presentation. Applied once at startup, see App.xaml.cs.
		builder.Services.AddSingleton<INativeDlpService, NativeDlpService>();

		// Notification Hub (2026-09-20, see NOTIFICATION_HUB_SPEC.md) — same per-platform-folder
		// pattern as INativeDlpService right above.
		builder.Services.AddSingleton<INativeNotificationService, NativeNotificationService>();

		// Self-update (2026-09-23) — IUpdateService itself is plain cross-platform HTTP (registered
		// unconditionally below), but actually landing a downloaded update is platform-specific —
		// this project's first real need for a genuinely platform-CONDITIONAL registration rather
		// than one-file-per-platform-folder.
#if ANDROID
		builder.Services.AddSingleton<INativeAppInstaller, SecureApp.Presentation.Infrastructure.NativeAppInstaller>();
		// Background (foreground-service) update download — Android only; see INativeUpdateDownloader.
		builder.Services.AddSingleton<INativeUpdateDownloader, SecureApp.Presentation.Infrastructure.AndroidUpdateDownloader>();
#endif
		// Windows (2026-10-12): extract-and-relaunch instead of Android's OS package installer — see
		// Platforms/Windows/NativeAppInstaller.cs. No INativeUpdateDownloader equivalent here; the
		// portable zip download stays tied to the Settings screen's own lifetime on this platform.
#if WINDOWS
		builder.Services.AddSingleton<INativeAppInstaller, SecureApp.Presentation.Infrastructure.NativeAppInstaller>();
#endif
		builder.Services.AddSingleton<IUpdateService, SecureApp.Presentation.Updates.UpdateService>();

		// Admin-assigned roles + tab visibility, and the community notice board (2026-09-24).
		builder.Services.AddSingleton<IDevicePolicyService, SecureApp.Presentation.Transport.HttpDevicePolicyService>();
		builder.Services.AddSingleton<ICommunityBoardService, SecureApp.Presentation.Transport.HttpCommunityBoardService>();

		// Vestavěný tunel (2026-10-31, VPN_EMBED_PLAN.md) — appka si sama vyžádá svůj WireGuard config.
		builder.Services.AddSingleton<IWireGuardTunnelConfigService, SecureApp.Presentation.Transport.HttpWireGuardTunnelConfigService>();
#if ANDROID
		// Android a Windows mají vestavěný tunel - App.xaml.cs volá GetService<IWireGuardTunnelController>()
		// a na platformách bez registrace to přeskočí, stejně jako u ISharedContactService výše.
		builder.Services.AddSingleton<IWireGuardTunnelController, SecureApp.Presentation.Platforms.Android.WireGuardTunnelController>();
#elif WINDOWS
		builder.Services.AddSingleton<IWireGuardTunnelController, SecureApp.Presentation.Infrastructure.WireGuardWindowsTunnelController>();
#endif

		// PICC roster (2026-10-12) — manual xlsx upload, doctor-name status public, nurses gated. See
		// IPiccRosterService's own remarks.
		builder.Services.AddSingleton<IPiccRosterService, SecureApp.Presentation.Transport.HttpPiccRosterService>();

		// Milestone 5 (E2EE Chat) transport: relay server + client (see DEVELOPMENT_PLAN.md's note).
		// Lives here rather than SecureApp.Data for the same reason as everything else in this
		// block — WebSocketMessageTransport is actually platform-agnostic BCL code, but it's the
		// Presentation layer's job to supply *an* IMessageTransport implementation, same division
		// of responsibility as ISecureVaultKeyStore. Auto-connect-at-startup is wired in
		// App.xaml.cs's CreateWindow, same place/pattern as the DLP service below.
		builder.Services.AddSingleton<IMessageTransport, WebSocketMessageTransport>();

		// Shared community file library, hosted on the relay (see DEVELOPMENT_PLAN.md's note) —
		// same registration shape as IMessageTransport above, same reasoning.
		builder.Services.AddSingleton<ISharedLibraryService, HttpSharedLibraryService>();
		// Dokumenty = a mirror of the relay library (2026-11-16); singleton so its one-at-a-time gate is shared.
		builder.Services.AddSingleton<SecureApp.Presentation.Library.LibraryMirrorSync>();

		// Lets an Admin-role device mint relay invite codes in-app instead of SSH+curl on the Pi.
		builder.Services.AddSingleton<IRelayAdminService, HttpRelayAdminService>();

		// Member directory (2026-09-06) — same registration shape as ISharedLibraryService above.
		builder.Services.AddSingleton<IContactDirectoryService, HttpContactDirectoryService>();

		// Shared diagnostics log (2026-09-10) — same registration shape again. Singleton (not
		// Scoped/Transient) so App.xaml.cs's own static handlers and the global AppDomain/
		// TaskScheduler unhandled-exception hooks can resolve the exact same instance every time.
		builder.Services.AddSingleton<IDiagnosticsReporter, HttpDiagnosticsReporter>();

		// Remote config / feature flags (2026-11-21, plans/ACCOUNTS_MULTIDEVICE_PLAN.md Milestone F) —
		// singleton so its in-memory GET /config cache is shared by every caller instead of each
		// resolving its own, same reasoning as ISharedLibraryService above.
		builder.Services.AddSingleton<IRemoteConfigService, SecureApp.Presentation.Configuration.HttpRemoteConfigService>();

		// Logbook catalog sync (2026-09-10) — same registration shape again.
		builder.Services.AddSingleton<ILogbookCatalogSyncService, HttpLogbookCatalogSyncService>();

		// Shared company phone/extension directory (2026-09-20, user's own correction — see
		// ISharedContactService's own remarks).
		builder.Services.AddSingleton<ISharedContactService, HttpSharedContactService>();

		// Identity backup/restore (2026-09-29, disaster recovery — see IIdentityBackupService's own remarks).
		builder.Services.AddSingleton<IIdentityBackupService, SecureApp.Presentation.Identity.IdentityBackupService>();
		builder.Services.AddSingleton<IChatHistoryBackupService, SecureApp.Presentation.Identity.ChatHistoryBackupService>();

		// Document download audit log (2026-09-30 — see IDocumentDownloadLogService's own remarks).
		builder.Services.AddSingleton<IDocumentDownloadLogService, SecureApp.Presentation.Rendering.HttpDocumentDownloadLogService>();

		// Document Library content-approval workflow (2026-10-01 — see ILibraryReviewService's own
		// remarks). Same registration shape as ISharedLibraryService, which it's layered alongside.
		builder.Services.AddSingleton<ILibraryReviewService, SecureApp.Presentation.Library.HttpLibraryReviewService>();
		builder.Services.AddSingleton<ICmsAssignmentService, SecureApp.Presentation.Library.HttpCmsAssignmentService>();
		builder.Services.AddSingleton<ICmsAnnotationService, SecureApp.Presentation.Library.HttpCmsAnnotationService>();

		// Admin-only, Windows-only local-AI PDF translation (2026-10-05 — see ILibraryTranslationService's
		// own remarks). AddScoped, mirroring IDocumentRenderingService's own registration (which this
		// service itself depends on); injected directly into the Transient LibraryViewModel/
		// LibrarySubcategoryDetailViewModel/SettingsViewModel, same direct-injection pattern
		// DocumentViewerViewModel already uses for IDocumentRenderingService.
		//
		// Split by platform (2026-10-06, real crash fix): the real implementation references
		// QuestPDF/PdfPig, which must never be referenced on Android/iOS at all (see the #if WINDOWS
		// guard above and the .csproj's own remarks) — but ILibraryTranslationService is a required
		// constructor parameter on every platform, so a throwing stub is registered everywhere else.
#if WINDOWS
		builder.Services.AddScoped<ILibraryTranslationService, SecureApp.Presentation.Translation.LocalAiLibraryTranslationService>();
#else
		builder.Services.AddScoped<ILibraryTranslationService, SecureApp.Presentation.Translation.UnsupportedLibraryTranslationService>();
#endif

		// Shared company workplace catalog (2026-09-20, Phase 5 — see IWorkplaceCatalogService's own remarks).
		builder.Services.AddSingleton<IWorkplaceCatalogService, HttpWorkplaceCatalogService>();

		// Live sál status board on Nástěnka (2026-10-13 — see IRoomStatusService's own remarks).
		builder.Services.AddSingleton<IRoomStatusService, SecureApp.Presentation.Workplace.HttpRoomStatusService>();

		// Opicentrum/ARO portal sync (2026-09-21, Phase 5 follow-up — see IOpicentrumSyncService's own remarks).
		builder.Services.AddSingleton<IOpicentrumSyncService, OpicentrumSyncService>();
		// Unstaffed-position alerts (2026-10-28): afternoon shift a week ahead, doctor-without-nurse two days ahead.
		builder.Services.AddSingleton<StaffingGapChecker>();

		// Opicentrum roster/volno board cache (2026-10-21 — see IOpicentrumRosterBoardService's own
		// remarks on why this is a relay-cached snapshot rather than a per-device live scrape).
		builder.Services.AddSingleton<IOpicentrumRosterBoardService, SecureApp.Presentation.Workplace.HttpOpicentrumRosterBoardService>();
		builder.Services.AddSingleton<IOpicentrumVolnoBoardService, SecureApp.Presentation.Workplace.HttpOpicentrumVolnoBoardService>();
		builder.Services.AddSingleton<IOpicentrumStaffingConfigService, SecureApp.Presentation.Workplace.HttpOpicentrumStaffingConfigService>();
		// Six months of Opicentrum history for the position statistics (2026-10-25) — singleton so a download keeps going after the page closes.
		builder.Services.AddSingleton<SecureApp.Presentation.Workplace.OpicentrumHistoryService>();

		// --- Milestone 3: Presentation (pages + view models) ---
		builder.Services.AddTransient<DocumentBrowserViewModel>();
		builder.Services.AddTransient<DocumentBrowserPage>();
		builder.Services.AddSingleton<SecureApp.Presentation.Cms.ICmsMediaProvider, SecureApp.Presentation.Cms.LibraryCmsMediaProvider>();
#if WINDOWS
		builder.Services.AddSingleton<SecureApp.Presentation.Cms.ICmsVideoProcessor, SecureApp.Presentation.Cms.FfmpegCmsVideoProcessor>();
#else
		builder.Services.AddSingleton<SecureApp.Presentation.Cms.ICmsVideoProcessor, SecureApp.Presentation.Cms.UnsupportedCmsVideoProcessor>();
#endif
		builder.Services.AddTransient<SecureApp.Presentation.Cms.CmsDocumentSaver>();
		builder.Services.AddTransient<CmsEditorPage>();
		builder.Services.AddTransient<SecureApp.Presentation.Views.CmsImageViewerPage>();
		builder.Services.AddTransient<ChangelogViewModel>();
		builder.Services.AddTransient<SecureApp.Presentation.Views.ChangelogPage>();
		builder.Services.AddTransient<DocumentViewerViewModel>();
		builder.Services.AddTransient<DocumentViewerPage>();
		builder.Services.AddTransient<SettingsViewModel>();
		builder.Services.AddTransient<SettingsPage>();
		builder.Services.AddTransient<AssignmentColorsViewModel>();
		builder.Services.AddTransient<SecureApp.Presentation.Views.AssignmentColorsPage>();

		// Milestone 5 (E2EE Chat) UI.
		builder.Services.AddTransient<ChatListViewModel>();
		builder.Services.AddTransient<ChatListPage>();
		// The three "create a chat" flows are no longer pages of their own — NewConversationPage (one "+ Nový chat"
		// screen, 2026-11-21) composes their view models.
		builder.Services.AddTransient<NewChatViewModel>();
		builder.Services.AddTransient<NewConversationViewModel>();
		builder.Services.AddTransient<NewConversationPage>();
		builder.Services.AddSingleton<INoticeService, SecureApp.Presentation.Transport.HttpNoticeService>();
		builder.Services.AddTransient<NoticeBoardViewModel>();
		builder.Services.AddTransient<NoticeBoardPage>();
		builder.Services.AddTransient<NoticeEditViewModel>();
		builder.Services.AddTransient<NoticeEditPage>();
		builder.Services.AddTransient<NoticeStructureViewModel>();
		builder.Services.AddTransient<NoticeStructurePage>();

		// Unencrypted chat (2026-11-21, plans/ACCOUNTS_MULTIDEVICE_PLAN.md Milestone C) — server-stored, shared by every
		// device of a person; listed in ChatListPage next to the encrypted chats, so it only exists where chat does (Android/iOS).
		builder.Services.AddSingleton<IPlainChatService, SecureApp.Presentation.Transport.HttpPlainChatService>();
		builder.Services.AddSingleton<IPersonInviteService, SecureApp.Presentation.Transport.HttpPersonInviteService>();
		builder.Services.AddSingleton<IAnnouncementService, SecureApp.Presentation.Transport.HttpAnnouncementService>();
		builder.Services.AddSingleton<SecureApp.Presentation.Duty.DutyCalendarService>();
		builder.Services.AddTransient<DutyCalendarViewModel>();
		builder.Services.AddTransient<DutyCalendarPage>();
		builder.Services.AddTransient<DutyReportViewModel>();
		builder.Services.AddTransient<DutyReportPage>();
		builder.Services.AddTransient<NewPlainChatViewModel>();
		builder.Services.AddTransient<PlainChatViewModel>();
		builder.Services.AddTransient<PlainChatPage>();
		builder.Services.AddTransient<PlainChatMembersViewModel>();
		builder.Services.AddTransient<PlainChatMembersPage>();

		// Group chats (2026-09-07) — see GroupChat's own remarks for the design.
		builder.Services.AddTransient<NewGroupViewModel>();
		builder.Services.AddTransient<GroupChatViewModel>();
		builder.Services.AddTransient<GroupChatPage>();
		builder.Services.AddTransient<ChatViewModel>();
		builder.Services.AddTransient<ChatPage>();

		// Shared community file library.
		builder.Services.AddTransient<LibraryViewModel>();
		builder.Services.AddTransient<LibraryPage>();

		// Upload/drafts/review-queue entry, split off the browse page (2026-10-02) — see
		// LibraryManagePage.xaml's own remarks. Shares the LibraryViewModel type above, not a new one.
		builder.Services.AddTransient<LibraryManagePage>();

		// Sub-category detail (files + links), reached by tapping a card on the browse grid (2026-10-02).
		builder.Services.AddTransient<LibrarySubcategoryDetailViewModel>();
		builder.Services.AddTransient<LibrarySubcategoryDetailPage>();
		builder.Services.AddTransient<GcsCalculatorViewModel>();
		builder.Services.AddTransient<GcsCalculatorPage>();
		builder.Services.AddTransient<MurrayScoreCalculatorViewModel>();
		builder.Services.AddTransient<MurrayScoreCalculatorPage>();
		builder.Services.AddTransient<AcuteStateReferenceViewModel>();
		builder.Services.AddTransient<AcuteStateReferencePage>();

		// Document Library content-approval review queue (2026-10-01) — a card on LibraryManagePage since 2026-11-14.
		builder.Services.AddTransient<LibraryReviewQueueViewModel>();

		// CMS annotation moderation queue (CMS_PLAN.md, phase 5).
		builder.Services.AddTransient<CmsAnnotationQueueViewModel>();
		builder.Services.AddTransient<CmsAnnotationQueuePage>();

		// Logbook (2026-09-09) — see GroupChat's own registration comment above for the pattern this follows.
		builder.Services.AddTransient<LogbookViewModel>();
		builder.Services.AddTransient<LogbookPage>();
		builder.Services.AddTransient<LogbookChecklistViewModel>();
		builder.Services.AddTransient<LogbookChecklistPage>();
		builder.Services.AddTransient<LogbookManageViewModel>();
		builder.Services.AddTransient<LogbookManagePage>();

		// Kontakty (2026-09-10) — telefonní seznam + rychlé kontakty, its own standalone tab.
		// "Moje kontakty" (2026-09-20) added to the same page/ViewModel.
		builder.Services.AddTransient<ContactsViewModel>();
		builder.Services.AddTransient<ContactsPage>();
		builder.Services.AddTransient<AddContactViewModel>();
		builder.Services.AddTransient<AddContactPage>();

		// Notification Hub (2026-09-20, see NOTIFICATION_HUB_SPEC.md) — its own standalone tab.
		builder.Services.AddTransient<NotificationsViewModel>();
		builder.Services.AddTransient<NotificationsPage>();
		builder.Services.AddTransient<NotificationDetailViewModel>();
		builder.Services.AddTransient<NotificationDetailPage>();

		// Stav sálů (2026-10-14) — moved out of Nástěnka's inline list onto its own page, reached via
		// a gated "Status" nav button (see NotificationsViewModel.RoomStatus.cs's own remarks).
		builder.Services.AddTransient<RoomStatusViewModel>();
		builder.Services.AddTransient<RoomStatusPage>();

		// Opicentrum roster/volno board (2026-10-21) — reached via a gated nav button on Nástěnka
		// (see NotificationsViewModel.OpicentrumBoard.cs's own remarks), Admin/Modifier only.
		builder.Services.AddTransient<OpicentrumBoardViewModel>();
		builder.Services.AddTransient<OpicentrumBoardPage>();
		// Position-suggestion settings (2026-10-25, POZICE_NAVRH_PLAN.md) — from the Pozice board, Admin on the PC.
		builder.Services.AddTransient<OpicentrumStaffingViewModel>();
		builder.Services.AddTransient<OpicentrumStaffingPage>();
		// Private chat with the admin's own LM Studio at home (2026-11-10) — Admin + Android only, see HomeAiViewModel.
		builder.Services.AddSingleton<SecureApp.Presentation.HomeAi.HomeAiClient>();
		builder.Services.AddTransient<HomeAiViewModel>();
		builder.Services.AddTransient<HomeAiPage>();

		// Redakce (2026-10-13) — consolidated edit/post tab, its own standalone tab like Nástěnka above.
		builder.Services.AddTransient<RedakceViewModel>();
		builder.Services.AddTransient<RedakcePage>();
		builder.Services.AddTransient<RedakceSectionPage>();
		builder.Services.AddTransient<InProgressDocumentsViewModel>();
		builder.Services.AddTransient<InProgressDocumentsPage>();

		// Role preview (2026-10-13, user's own ask: "v nastaveni admina dej rolmenu zobrazeni co vidi
		// jednotlive role") — one shared in-memory override, see RolePreviewService's own remarks.
		builder.Services.AddSingleton<RolePreviewService>();

		// Smart Search (2026-09-20, Phase 4 — see NOTIFICATION_HUB_SPEC.md).
		builder.Services.AddTransient<SmartSearchViewModel>();
		builder.Services.AddTransient<SmartSearchPage>();

		// Workplace/Calendar (2026-09-20, Phase 5 — see NOTIFICATION_HUB_SPEC.md).
		builder.Services.AddTransient<WorkplaceViewModel>();
		builder.Services.AddTransient<WorkplacePage>();
		builder.Services.AddTransient<AddAssignmentViewModel>();
		builder.Services.AddTransient<AddAssignmentPage>();

		return builder.Build();
	}
}
