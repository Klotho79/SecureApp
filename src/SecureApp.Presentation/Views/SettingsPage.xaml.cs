using SecureApp.Presentation.Infrastructure;
using SecureApp.Presentation.ViewModels;

namespace SecureApp.Presentation.Views;

public partial class SettingsPage : ContentPage
{
    private readonly SettingsViewModel _viewModel;

    public SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

#if ANDROID
    private bool _systemTabPrewarmed;
#endif

    protected override void OnAppearing()
    {
        base.OnAppearing();
        // Sent here by an Opicentrum action for missing credentials (OpicentrumCredentialsRequest): the section is
        // switched to before the load, the cursor goes to the username once the section has been laid out.
        _viewModel.ApplyPendingWelcomeIntent(); // came from the Nástěnka welcome card (not activated yet)
        if (_viewModel.ApplyPendingOpicentrumCredentialsRequest())
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(400), () => OpicentrumUsernameEntry.Focus());
        _viewModel.LoadCommand.Execute(null);
        _viewModel.StartObservingConnection();
        // Coming back from Android's battery setting resumes the window without re-firing OnAppearing.
        if (Window is { } window) window.Resumed += OnWindowResumed;
        PrewarmSystemTab();
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    // A device log opens above the device list and the page follows it; closing it returns to the tabs at the top
    // (2026-11-04, user: "nemohu se dostat zpet v okna logy").
    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SettingsViewModel.HasDeviceLog)) return;
        var opened = _viewModel.HasDeviceLog;
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(100), async () =>
        {
            try
            {
                await PageScroll.ScrollToAsync(opened ? DeviceLogCard : PageTitleLabel, ScrollToPosition.Start, true);
            }
            catch
            {
                // Cosmetic only — the log is still on the page and the close buttons still work.
            }
        });
    }

    /// <summary>
    /// 2026-10-05, user's own repeated report: the FIRST switch to the "Systém" tab (a plain
    /// IsVisible-bound VerticalStackLayout — see SettingsPage.xaml's own remarks) took noticeably
    /// long. Root cause: that section is much larger than "Uživatel" (~220 vs ~140 XAML lines of
    /// cards), and on Android IsVisible=False maps to View.GONE, which the platform's own layout
    /// system never measures or lays out until it's first made Visible — so the FIRST tap paid the
    /// full one-time cost of measuring/inflating that whole subtree, synchronously, blocking the UI.
    /// Every later switch is instant because the native views already exist with cached measurements.
    ///
    /// Fix: measure+layout the still-GONE SystemTabContent's native Android view directly, bypassing
    /// MAUI/Visibility entirely — View.Measure()/.Layout() are governed by the view itself, not by
    /// its own Visibility (GONE only makes the PARENT skip calling them during its own pass); calling
    /// them directly here does the same expensive work, but completely invisibly, since the view's
    /// Visibility never changes. Deliberately NOT done by toggling SettingsTab/IsSystemSettingsTab
    /// (the obvious alternative) — that bool also drives the tab button's highlight color via a
    /// DataTrigger, so flipping it even briefly risked a visible flash of the wrong button.
    /// Best-effort and Android-only: a failure here just means the original (one-time) delay comes
    /// back, never a crash of the real page.
    /// </summary>
    private void PrewarmSystemTab()
    {
#if ANDROID
        if (_systemTabPrewarmed) return;
        _systemTabPrewarmed = true;
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(50), () =>
        {
            try
            {
                if (UserTabContent.Handler?.PlatformView is not Android.Views.View userNative) return;
                if (SystemTabContent.Handler?.PlatformView is not Android.Views.View systemNative) return;
                // UserTabContent is already visible/measured — its sibling SystemTabContent (same
                // parent, same padding) will get the exact same width once shown for real.
                var widthSpec = Android.Views.View.MeasureSpec.MakeMeasureSpec(userNative.MeasuredWidth, Android.Views.MeasureSpecMode.Exactly);
                var heightSpec = Android.Views.View.MeasureSpec.MakeMeasureSpec(0, Android.Views.MeasureSpecMode.Unspecified);
                systemNative.Measure(widthSpec, heightSpec);
                systemNative.Layout(0, 0, systemNative.MeasuredWidth, systemNative.MeasuredHeight);
            }
            catch
            {
                // Best-effort — see this method's own remarks.
            }
        });
#endif
    }

    private void OnWindowResumed(object? sender, EventArgs e)
    {
        _viewModel.RefreshBackgroundRunStatus();
        _viewModel.RefreshTunnelStatus();
    }

    /// <summary>"Zrušit" on a waiting invitation — asks first (the link stops working for good).</summary>
    private async void OnRevokeInviteClicked(object? sender, EventArgs e)
    {
        if (sender is not BindableObject { BindingContext: OpenInviteItem item }) return;
        if (!await DisplayAlertAsync("Zrušit pozvánku?", $"Odkaz pro {item.Invite.DisplayName} přestane fungovat.", "Zrušit pozvánku", "Ponechat")) return;
        _viewModel.RevokeInviteCommand.Execute(item);
    }

    private void OnReinviteRemovedClicked(object? sender, EventArgs e)
    {
        if (sender is BindableObject { BindingContext: RemovedMemberItem item })
            _viewModel.ReinviteRemovedMemberCommand.Execute(item);
    }

    private void OnForgetRemovedClicked(object? sender, EventArgs e)
    {
        if (sender is BindableObject { BindingContext: RemovedMemberItem item })
            _viewModel.ForgetRemovedMemberCommand.Execute(item);
    }

    private async void OnAssignmentColorsClicked(object? sender, EventArgs e)
        => await ShellNavigation.GoToAsync(nameof(AssignmentColorsPage));

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        if (Window is { } window) window.Resumed -= OnWindowResumed;
        _viewModel.StopObservingConnection();
        _viewModel.StopActivationPolling();
        _viewModel.ClearMemberManagement();
    }
}
