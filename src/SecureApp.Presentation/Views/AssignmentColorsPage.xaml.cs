using SecureApp.Presentation.ViewModels;

namespace SecureApp.Presentation.Views;

public partial class AssignmentColorsPage : ContentPage
{
    public AssignmentColorsPage(AssignmentColorsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}
