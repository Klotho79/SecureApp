using SecureApp.Presentation.ViewModels;

namespace SecureApp.Presentation.Views;

public partial class NewConversationPage : ContentPage
{
    private readonly NewConversationViewModel _viewModel;

    public NewConversationPage(NewConversationViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.LoadCommand.Execute(null);
    }
}
