using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Domain.ValueObjects;

namespace SecureApp.Presentation.ViewModels;

/// <summary>One member row — "(vy)" marks the caller's own person.</summary>
public sealed record PlainMemberItem(PlainChatMember Member)
{
    public string Name => Member.IsMe ? $"{Member.DisplayName} (vy)" : Member.DisplayName;
    public bool CanRemove => Member.CanRemove;
}

/// <summary>
/// Members of an unencrypted chat (2026-11-21): who is in it, add/remove for the founder or an Admin/Modifier (groups
/// only), and leaving. Confirmation dialogs live in the page (this codebase's convention); the actions are public so
/// the page can call them after the user agrees.
/// </summary>
public sealed partial class PlainChatMembersViewModel : ObservableObject, IQueryAttributable
{
    private readonly IPlainChatService _plainChatService;
    private Guid _chatId;
    private bool _openedFromList;

    public PlainChatMembersViewModel(IPlainChatService plainChatService)
        => _plainChatService = plainChatService ?? throw new ArgumentNullException(nameof(plainChatService));

    public ObservableCollection<PlainMemberItem> Members { get; } = [];
    public ObservableCollection<PlainChatPerson> Addable { get; } = [];

    [ObservableProperty]
    public partial string Title { get; set; } = "Členové";

    [ObservableProperty]
    public partial bool CanManage { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? StatusErrorMessage { get; set; }

    public bool HasStatusError => !string.IsNullOrEmpty(StatusErrorMessage);

    /// <summary>The "Přidat" section only when the caller may manage this group and there is somebody left to add.</summary>
    public bool ShowAddable => CanManage && Addable.Count > 0;

    partial void OnStatusErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasStatusError));

    partial void OnCanManageChanged(bool value) => OnPropertyChanged(nameof(ShowAddable));

    /// <summary>The new group name being typed (founder / Admin / Modifier only — see <see cref="CanManage"/>).</summary>
    [ObservableProperty]
    public partial string RenameText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? RenameStatusText { get; set; }

    public bool HasRenameStatus => !string.IsNullOrEmpty(RenameStatusText);

    partial void OnRenameStatusTextChanged(string? value) => OnPropertyChanged(nameof(HasRenameStatus));

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("chatId", out var id) && Guid.TryParse(id?.ToString(), out var chatId))
            _chatId = chatId;
        // Opened from the chat list's ⋯ menu (one page deep) rather than from inside the chat (two deep) — matters for leaving.
        _openedFromList = query.TryGetValue("fromList", out var fromList) && string.Equals(fromList?.ToString(), "true", StringComparison.OrdinalIgnoreCase);
        if (query.TryGetValue("title", out var title) && title?.ToString() is { Length: > 0 } text)
        {
            var name = Uri.UnescapeDataString(text);
            Title = "Členové — " + name;
            RenameText = name;
        }
    }

    [RelayCommand]
    private async Task RenameAsync()
    {
        RenameStatusText = null;
        var name = RenameText.Trim();
        if (name.Length == 0)
        {
            RenameStatusText = "Zadejte název skupiny.";
            return;
        }
        try
        {
            await _plainChatService.RenameChatAsync(_chatId, name);
            Title = "Členové — " + name;
            RenameStatusText = "Skupina je přejmenovaná.";
        }
        catch (Exception ex)
        {
            RenameStatusText = ex.Message;
        }
    }

    /// <summary>The caller's own member entry — leaving means removing it.</summary>
    public PlainChatMember? Me => Members.Select(m => m.Member).FirstOrDefault(m => m.IsMe);

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (_chatId == Guid.Empty) return;
        IsBusy = true;
        try
        {
            var members = await _plainChatService.ListMembersAsync(_chatId);
            Members.Clear();
            foreach (var member in members) Members.Add(new PlainMemberItem(member));
            CanManage = members.Any(m => m.CanManage);

            Addable.Clear();
            if (CanManage)
                foreach (var person in await _plainChatService.ListAddablePeopleAsync(_chatId)) Addable.Add(person);
            OnPropertyChanged(nameof(ShowAddable));
            StatusErrorMessage = null;
        }
        catch (Exception ex)
        {
            StatusErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task AddAsync(PlainChatPerson person)
    {
        try
        {
            await _plainChatService.AddMemberAsync(_chatId, person.DeviceId);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            StatusErrorMessage = ex.Message;
        }
    }

    public async Task RemoveAsync(PlainMemberItem item)
    {
        try
        {
            await _plainChatService.RemoveMemberAsync(_chatId, item.Member.DeviceId);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            StatusErrorMessage = ex.Message;
        }
    }

    /// <summary>Leaves on every device of the caller, then returns to the chat list (the chat is gone from it).</summary>
    public async Task LeaveAsync()
    {
        if (Me is not { } me) return;
        try
        {
            await _plainChatService.RemoveMemberAsync(_chatId, me.DeviceId);
            await Shell.Current.GoToAsync(_openedFromList ? ".." : "../..");
        }
        catch (Exception ex)
        {
            StatusErrorMessage = ex.Message;
        }
    }
}
