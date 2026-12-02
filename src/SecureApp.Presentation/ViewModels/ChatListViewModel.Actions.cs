using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureApp.Domain.Enums;
using SecureApp.Presentation.Views;

namespace SecureApp.Presentation.ViewModels;

/// <summary>The <see cref="ChatListViewModel"/> commands that need <c>Shell</c> navigation — see the class-level remarks on the other partial for why these are split out.</summary>
public sealed partial class ChatListViewModel
{
    [RelayCommand]
    private async Task OpenSessionAsync(ChatSessionItem? session)
    {
        if (session is null) return;
        // animate:false (2026-09-12): the janky Shell slide is dropped for an instant cut (measured: the
        // open cost is synchronous page layout, not data). PendingKey (2026-09-13) lets the caching route
        // factory reuse this chat's already-built page on revisit — see CachedRouteFactory.
        AppShell.ChatPageFactory.PendingKey = session.Id.ToString();
        await Shell.Current.GoToAsync($"{nameof(ChatPage)}?chatSessionId={session.Id}", animate: false);
    }

    [RelayCommand]
    private async Task NewChatAsync()
    {
        // The one "new chat" screen — encrypted or not, one person or a group (see NewConversationViewModel).
        await Shell.Current.GoToAsync(nameof(NewConversationPage));
    }

    /// <summary>"+ Oznámení" next to "+ Nový chat" (2026-11-30, user's own ask): only an Admin or Modifier writes notices. The archive itself is opened from Nástěnka.</summary>
    [ObservableProperty]
    public partial bool CanWriteNotices { get; set; }

    private async Task UpdateCanWriteNoticesAsync()
    {
        try
        {
            await _currentUserService.InitializeAsync();
            CanWriteNotices = _currentUserService.Current.Role is Role.Admin or Role.Modifier;
        }
        catch
        {
            // The button simply stays hidden — never a reason to break the chat list.
        }
    }

    /// <summary>A new notice with no tab chosen (it lands in "Nezařazené" unless the author picks one in the form).</summary>
    [RelayCommand]
    private Task NewNoticeAsync() => Shell.Current.GoToAsync(nameof(NoticeEditPage));

    [RelayCommand]
    private Task OpenPlainChatAsync(PlainChatListItem? item)
        => item is null
            ? Task.CompletedTask
            : Shell.Current.GoToAsync($"{nameof(PlainChatPage)}?chatId={item.Id}&group={item.IsGroup}&title={Uri.EscapeDataString(item.Title)}");

    [RelayCommand]
    private async Task OpenGroupAsync(GroupChatListItem? group)
    {
        if (group is null) return;
        AppShell.GroupChatPageFactory.PendingKey = group.Id.ToString();
        await Shell.Current.GoToAsync($"{nameof(GroupChatPage)}?groupChatId={group.Id}", animate: false);
    }
}
