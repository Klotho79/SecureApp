using SecureApp.Presentation.ViewModels;

namespace SecureApp.Presentation.Views;

public partial class NoticeEditPage : ContentPage
{
    private readonly NoticeEditViewModel _viewModel;

    public NoticeEditPage(NoticeEditViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.LoadCommand.Execute(null);
    }

    /// <summary>Asks first — the notice disappears for everybody, not just from this screen.</summary>
    private async void OnDeleteClicked(object? sender, EventArgs e)
    {
        if (!await DisplayAlertAsync("Smazat oznámení?", "Zmizí všem. Jestli má jen přestat platit, nastavte raději platnost — zůstane pak dohledatelné.", "Smazat", "Ponechat"))
            return;
        await _viewModel.DeleteAsync();
    }
}
