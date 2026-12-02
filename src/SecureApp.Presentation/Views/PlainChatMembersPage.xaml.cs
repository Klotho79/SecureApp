using SecureApp.Domain.ValueObjects;
using SecureApp.Presentation.ViewModels;

namespace SecureApp.Presentation.Views;

public partial class PlainChatMembersPage : ContentPage
{
    private readonly PlainChatMembersViewModel _viewModel;

    public PlainChatMembersPage(PlainChatMembersViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.LoadCommand.Execute(null);
    }

    private async void OnRemoveClicked(object? sender, EventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is not PlainMemberItem item) return;
        if (await DisplayAlertAsync("Odebrat z chatu", $"Opravdu odebrat „{item.Member.DisplayName}“?", "Odebrat", "Zrušit"))
            await _viewModel.RemoveAsync(item);
    }

    private async void OnAddClicked(object? sender, EventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is PlainChatPerson person)
            await _viewModel.AddAsync(person);
    }

    private async void OnLeaveClicked(object? sender, EventArgs e)
    {
        if (await DisplayAlertAsync("Opustit chat", "Chat zmizí ze všech vašich zařízení. Opravdu?", "Opustit", "Zrušit"))
            await _viewModel.LeaveAsync();
    }
}
