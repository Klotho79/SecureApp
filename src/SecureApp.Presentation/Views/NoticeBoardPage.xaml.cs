using System.ComponentModel;
using SecureApp.Presentation.ViewModels;

namespace SecureApp.Presentation.Views;

public partial class NoticeBoardPage : ContentPage
{
    private readonly NoticeBoardViewModel _viewModel;
    private readonly ToolbarItem _structureItem;
    private readonly ToolbarItem _newItem;

    public NoticeBoardPage(NoticeBoardViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;

        // "Záložky" and "+ Nové" live in the title bar next to the single "Oznámení" heading (2026-11-30: no second heading in the page),
        // and only an Admin/Modifier has them.
        _structureItem = new ToolbarItem { Text = "Záložky", Command = viewModel.OpenStructureCommand };
        _newItem = new ToolbarItem { Text = "+ Nové", Command = viewModel.NewNoticeCommand };
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        UpdateToolbar();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NoticeBoardViewModel.CanEdit))
            MainThread.BeginInvokeOnMainThread(UpdateToolbar);
    }

    private void UpdateToolbar()
    {
        var canEdit = _viewModel.CanEdit;
        if (canEdit && !ToolbarItems.Contains(_newItem))
        {
            ToolbarItems.Add(_structureItem);
            ToolbarItems.Add(_newItem);
        }
        else if (!canEdit && ToolbarItems.Contains(_newItem))
        {
            ToolbarItems.Remove(_structureItem);
            ToolbarItems.Remove(_newItem);
        }
    }

    /// <summary>Reloads every time the page comes back — also after writing/editing a notice or reshaping the tabs.</summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        UpdateToolbar();
        _viewModel.LoadCommand.Execute(null);
    }
}
