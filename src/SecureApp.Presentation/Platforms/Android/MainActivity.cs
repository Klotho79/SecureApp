using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using AndroidX.Core.App;
using AndroidX.Core.View;
using Microsoft.Maui;
using SecureApp.Domain.Interfaces.Services;

namespace SecureApp.Presentation;

// WindowSoftInputMode (2026-09-15, user's live bug: opening the keyboard in a chat's compose box
// pans the whole window up instead of resizing it, pushing the top bar out of reach until the
// keyboard is dismissed) — with nothing set here, Android falls back to its own default (effectively
// "pan"), which is exactly this symptom. AdjustResize instead shrinks the content area to fit above
// the keyboard, keeping every page's header/tab bar always reachable.
// Person invitation link (2026-11-21): the relay's /join page has an "open in SecureApp" button that fires secureapp://join/<token>.
// BROWSABLE + a custom scheme means a browser tap can start the app; the token is parsed in HandleJoinIntent below.
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable], DataScheme = "secureapp", DataHost = "join")]
[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density, WindowSoftInputMode = SoftInput.AdjustResize)]
public class MainActivity : MauiAppCompatActivity
{
    /// <summary>
    /// 2026-09-16 — the real fix for the same bug the [Activity] WindowSoftInputMode attribute above
    /// was meant to fix. Neither the attribute nor a one-shot <see cref="WindowCompat.SetDecorFitsSystemWindows"/>
    /// call in OnCreate actually worked live on a real Android 16 device (S23+): `dumpsys window`
    /// confirmed the RUNNING window's own attrs still read `sim={adjust=pan}` despite the compiled
    /// manifest correctly saying `adjustResize` — something (most likely .NET MAUI's own Android
    /// platform setup, which runs its own window configuration after Activity.OnCreate) was resetting
    /// it back to pan. Forcing it explicitly via <see cref="Android.Views.Window.SetSoftInputMode"/>
    /// — and re-asserting on every OnResume, not just once — wins the "last write" regardless of what
    /// MAUI's own internal timing does. <see cref="WindowCompat.SetDecorFitsSystemWindows"/>(Window,
    /// true) is still kept alongside it: since Android 15 (API 35), edge-to-edge rendering is
    /// mandatory once targetSdkVersion >= 35 (this app resolves to 36 — see the .csproj's own note on
    /// why that couldn't be pinned lower in this SDK release), and AdjustResize's "shrink the window"
    /// behavior needs the legacy (pre-edge-to-edge) layout model to actually have somewhere to shrink
    /// into.
    /// </summary>
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        ApplyWindowSoftInputMode();
        RequestNotificationPermissionIfNeeded();
        Platforms.Android.RelayConnectionService.Start(this);
        try { SecureApp.Presentation.Infrastructure.UpdateDownloadService.ClearIfInstalled(this, (int)PackageManager!.GetPackageInfo(PackageName!, 0)!.LongVersionCode); } catch { /* úklid po aktualizaci nesmí shodit start */ }
        RequestWireGuardTunnelPermissionIfNeeded();
        HandleNotificationIntent(Intent);
        HandleWidgetIntent(Intent);
        HandleJoinIntent(Intent);
    }

    protected override void OnResume()
    {
        base.OnResume();
        ApplyWindowSoftInputMode();
        // Redraw the home-screen widgets whenever the app opens: after an update (the system's own update ran before this
        // process existed) and after midnight (the "today" row) the widget would otherwise stay blank/stale until data changed.
        Platforms.Android.NotificationsWidgetProvider.RequestUpdateAllWidgets();
    }

    /// <summary>Lets the Opicentrum boards see a two-finger pinch before their scroll view takes the touches (see <see cref="Platforms.Android.BoardPinchHook"/>); a no-op everywhere else.</summary>
    public override bool DispatchTouchEvent(MotionEvent? e)
    {
        if (e is not null && Platforms.Android.BoardPinchHook.Instance.Dispatch(e, BaseDispatchTouchEvent))
            return true;
        return base.DispatchTouchEvent(e);
    }

    private bool BaseDispatchTouchEvent(MotionEvent e) => base.DispatchTouchEvent(e);

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != WireGuardPrepareRequestCode || resultCode != Result.Ok) return;
        if (IPlatformApplication.Current?.Services.GetService<IWireGuardTunnelController>() is Platforms.Android.WireGuardTunnelController controller)
            _ = controller.SyncAsync();
    }

    // LaunchMode.SingleTop ([Activity] attribute above) means tapping a SecureApp notification
    // while this Activity already exists reuses this SAME instance via OnNewIntent, rather than
    // OnCreate running again — both paths must feed NativeNotificationRouter (2026-09-20, Phase 8).
    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        HandleNotificationIntent(intent);
        HandleWidgetIntent(intent);
        HandleJoinIntent(intent);
    }

    /// <summary>secureapp://join/&lt;token&gt; (an invitation link opened the app) — stores the token; the Settings screen picks it up and prefills the e-mail. A VIEW intent that does not carry one is ignored.</summary>
    private static void HandleJoinIntent(Intent? intent)
    {
        if (intent?.Action != Intent.ActionView) return;
        if (Invitations.PersonInviteLink.TryParseToken(intent.DataString, out var token))
            Invitations.PendingJoinInvite.Set(token);
    }

    private static void HandleNotificationIntent(Intent? intent)
    {
        var idText = intent?.GetStringExtra("notificationId");
        if (Guid.TryParse(idText, out var id))
            Notifications.NativeNotificationRouter.OnNotificationTapped(id);
    }

    // Phase 7 home-screen widget's weekly-rozpis card (NOTIFICATION_HUB_SPEC.md §9/§30, 2026-09-22) —
    // NotificationsWidgetProvider's card PendingIntent carries this extra to push WorkplacePage;
    // absent (a plain app-icon launch, or the ticker line's own plain "notificationId" tap — see
    // HandleNotificationIntent above) just means "nothing widget-specific to route".
    private static void HandleWidgetIntent(Intent? intent)
    {
        var route = intent?.GetStringExtra("widgetRoute");
        if (route is not null)
            Notifications.PendingWidgetRouteRouter.OnRouteRequested(route);
    }

    /// <summary>Android 13+ (API 33+) requires this runtime grant before NotificationManagerCompat.Notify actually shows anything — requested once, best-effort (declining just means NativeNotificationService's own Notify call silently no-ops, never a crash).</summary>
    private void RequestNotificationPermissionIfNeeded()
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.Tiramisu) return;
        if (ActivityCompat.CheckSelfPermission(this, global::Android.Manifest.Permission.PostNotifications) == Permission.Granted) return;
        ActivityCompat.RequestPermissions(this, [global::Android.Manifest.Permission.PostNotifications], 0);
    }

    private void ApplyWindowSoftInputMode()
    {
        if (Window is null) return;
        WindowCompat.SetDecorFitsSystemWindows(Window, true);
        Window.SetSoftInputMode(SoftInput.AdjustResize);
    }

    private const int WireGuardPrepareRequestCode = 7201;

    /// <summary>
    /// Vestavěný tunel (2026-10-31, VPN_EMBED_PLAN.md) — Androidí jednorázový systémový souhlas
    /// "SecureApp chce vytvořit VPN připojení". Zjistí napřed (relay), jestli pro tohle zařízení
    /// vůbec existuje config (pilot - zatím jen S23+, viz VPN_EMBED_PLAN.md "Pilot") — zařízení bez
    /// configu tenhle dialog NIKDY neuvidí. Jen pak: null = appka souhlas už má, zkusí tunel hned;
    /// jinak se zobrazí systémový dialog a <see cref="OnActivityResult"/> spustí sync po odsouhlasení.
    /// </summary>
    private void RequestWireGuardTunnelPermissionIfNeeded()
    {
        if (IPlatformApplication.Current?.Services.GetService<IWireGuardTunnelController>() is not Platforms.Android.WireGuardTunnelController controller)
            return;
        _ = RequestWireGuardTunnelPermissionCoreAsync(controller);
    }

    private async Task RequestWireGuardTunnelPermissionCoreAsync(Platforms.Android.WireGuardTunnelController controller)
    {
        if (!await controller.HasPendingConfigAsync())
            return; // relay pro tohle zařízení tunel (zatím) nemá - žádný dialog, žádný pokus o sync

        var prepareIntent = controller.PrepareIntent;
        if (prepareIntent is null)
            _ = controller.SyncAsync();
        else
            StartActivityForResult(prepareIntent, WireGuardPrepareRequestCode);
    }
}
