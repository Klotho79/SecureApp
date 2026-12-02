using SecureApp.Presentation.ViewModels;

namespace SecureApp.Presentation.Views;

/// <summary>Structure of the Oznámení archive. The dialogs live here (codebase convention); <see cref="NoticeStructureViewModel"/> does the work.</summary>
public partial class NoticeStructurePage : ContentPage
{
    private readonly NoticeStructureViewModel _viewModel;

    public NoticeStructurePage(NoticeStructureViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        var addTab = new ToolbarItem { Text = "+ Záložka" };
        addTab.Clicked += OnAddTabClicked;
        ToolbarItems.Add(addTab);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.LoadCommand.Execute(null);
    }

    private static NoticeStructureItem? ItemOf(object? sender)
        => sender is BindableObject { BindingContext: NoticeStructureItem item } ? item : null;

    private async void OnAddTabClicked(object? sender, EventArgs e)
    {
        var name = await DisplayPromptAsync("Nová záložka", "Název záložky:", "Přidat", "Zrušit", "např. Léky", 60);
        if (!string.IsNullOrWhiteSpace(name))
            await _viewModel.AddAsync(null, name);
    }

    private async void OnAddChildClicked(object? sender, EventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        var name = await DisplayPromptAsync("Nová složka", $"Složka v „{item.Name}“:", "Přidat", "Zrušit", "např. Výpadky", 60);
        if (!string.IsNullOrWhiteSpace(name))
            await _viewModel.AddAsync(item.Id, name);
    }

    private async void OnRenameClicked(object? sender, EventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        var name = await DisplayPromptAsync("Přejmenovat", "Nový název:", "Uložit", "Zrušit", null, 60, null, item.Name);
        if (!string.IsNullOrWhiteSpace(name) && name.Trim() != item.Name)
            await _viewModel.RenameAsync(item.Id, name);
    }

    private async void OnMoveUpClicked(object? sender, EventArgs e)
    {
        if (ItemOf(sender) is { } item) await _viewModel.MoveUpDownAsync(item.Id, up: true);
    }

    private async void OnMoveDownClicked(object? sender, EventArgs e)
    {
        if (ItemOf(sender) is { } item) await _viewModel.MoveUpDownAsync(item.Id, up: false);
    }

    private async void OnMoveClicked(object? sender, EventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        var targets = _viewModel.MoveTargets(item.Id);
        if (targets.Count == 0)
        {
            await DisplayAlertAsync("Přesunout", "Není kam — strom může mít nejvýš tři úrovně.", "OK");
            return;
        }
        var choice = await DisplayActionSheetAsync($"Přesunout „{item.Name}“", "Zrušit", null, targets.Select(t => t.Label).ToArray());
        var target = targets.FirstOrDefault(t => t.Label == choice);
        if (target is not null)
            await _viewModel.MoveAsync(item.Id, target.ParentId);
    }

    private async void OnDeleteClicked(object? sender, EventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        var (folders, notices) = _viewModel.ContentOf(item.Id);
        var what = folders == 0 && notices == 0
            ? "Je prázdná."
            : $"Obsah ({folders} složek, {notices} oznámení) se nesmaže, přesune se o úroveň výš{(item.Depth == 1 ? " (oznámení do „Nezařazené“)" : "")}.";
        if (!await DisplayAlertAsync($"Smazat „{item.Name}“?", what, "Smazat", "Ponechat"))
            return;
        await _viewModel.DeleteAsync(item.Id);
    }
}
