using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Presentation.Infrastructure;
using SecureApp.Presentation.ViewModels;

namespace SecureApp.Presentation.Views;

public partial class NotificationsPage : ContentPage
{
    private readonly NotificationsViewModel _viewModel;

    private readonly ITransportSettingsRepository _transportSettings;

    public NotificationsPage(NotificationsViewModel viewModel, ITransportSettingsRepository transportSettings)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        _transportSettings = transportSettings ?? throw new ArgumentNullException(nameof(transportSettings));
        _viewModel.RequestOpenDetail += OnRequestOpenDetail;
        _viewModel.RequestNavigate += OnRequestNavigate;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.LoadCommand.Execute(null);
        _ = RefreshWelcomeCardAsync();
    }

    /// <summary>The welcome card is for a device that has no relay identity yet; once activated it never shows again. A request that is already waiting for approval gets a "just wait" text instead of the three starting points.</summary>
    private async Task RefreshWelcomeCardAsync()
    {
        try
        {
            var configuration = await _transportSettings.GetAsync();
            var activated = configuration?.AssignedDeviceId is not null;
            var waiting = !activated && configuration?.PendingActivationRequestId is not null;
            WelcomeCard.IsVisible = !activated;
            WelcomeButtons.IsVisible = !waiting;
            WelcomeText.Text = waiting
                ? "Vaše žádost o přístup čeká na schválení. Jakmile ji správce potvrdí, zařízení se aktivuje samo — stav uvidíte v Nastavení → Zařízení → Připojení."
                : "Toto zařízení ještě není aktivované. Vyberte, jak chcete začít:";
        }
        catch
        {
            WelcomeCard.IsVisible = false; // never block the dashboard on this hint
        }
    }

    private async void OnWelcomeInvitationClicked(object? sender, EventArgs e) => await OpenActivationAsync(WelcomeIntent.Invitation);

    private async void OnWelcomeExistingAccountClicked(object? sender, EventArgs e) => await OpenActivationAsync(WelcomeIntent.ExistingAccount);

    private async void OnWelcomeRequestAccessClicked(object? sender, EventArgs e) => await OpenActivationAsync(WelcomeIntent.RequestAccess);

    private static async Task OpenActivationAsync(WelcomeIntent intent)
    {
        FirstRunWelcome.Request(intent);
        await Infrastructure.ShellNavigation.GoToAsync("//SettingsTab");
    }

    private async void OnRequestOpenDetail(Guid notificationId)
        => await Infrastructure.ShellNavigation.GoToAsync($"{nameof(NotificationDetailPage)}?notificationId={notificationId}");

    private async void OnSearchClicked(object? sender, EventArgs e)
        => await Infrastructure.ShellNavigation.GoToAsync(nameof(SmartSearchPage));

    private async void OnSettingsClicked(object? sender, EventArgs e)
        => await Infrastructure.ShellNavigation.GoToAsync("//SettingsTab");

    private async void OnWorkplaceClicked(object? sender, EventArgs e)
        => await Infrastructure.ShellNavigation.GoToAsync(nameof(WorkplacePage));

    private async void OnAcuteStatesClicked(object? sender, EventArgs e)
        => await Infrastructure.ShellNavigation.GoToAsync("//LibraryTab");

    private async void OnNoticesClicked(object? sender, EventArgs e)
        => await Infrastructure.ShellNavigation.GoToAsync(nameof(NoticeBoardPage));

    private async void OnContactsClicked(object? sender, EventArgs e)
        => await Infrastructure.ShellNavigation.GoToAsync("//ContactsTab");

    private async void OnRoomStatusClicked(object? sender, EventArgs e)
    {
        _viewModel.CloseRoomStatusPickerCommand.Execute(null);
        await Infrastructure.ShellNavigation.GoToAsync(nameof(RoomStatusPage));
    }

    private async void OnOpicentrumBoardClicked(object? sender, EventArgs e)
        => await Infrastructure.ShellNavigation.GoToAsync(nameof(OpicentrumBoardPage));

    private async void OnDutyCalendarClicked(object? sender, EventArgs e)
        => await Infrastructure.ShellNavigation.GoToAsync(nameof(DutyCalendarPage));

    private async void OnAfternoonShiftsClicked(object? sender, EventArgs e)
        => await Infrastructure.ShellNavigation.GoToAsync($"{nameof(DutyCalendarPage)}?calendar=afternoon");

    private async void OnRequestNavigate(string route) => await Infrastructure.ShellNavigation.GoToAsync(route);
}
