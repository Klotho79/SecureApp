using SecureApp.Presentation.ViewModels;

namespace SecureApp.Presentation.Views;

public partial class AddContactPage : ContentPage, IQueryAttributable
{
    private readonly AddContactViewModel _viewModel;

    public AddContactPage(AddContactViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        _viewModel.Saved += OnSaved;
    }

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        Guid? id = query.TryGetValue("id", out var raw) && Guid.TryParse(raw as string, out var parsed) ? parsed : null;
        await _viewModel.InitializeAsync(id, query.ContainsKey("arim"));
    }

    private async void OnSaved() => await Infrastructure.ShellNavigation.GoToAsync("..");
}
