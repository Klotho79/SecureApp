using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Dispatching;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Presentation.Infrastructure;
using SecureApp.Presentation.ViewModels;

namespace SecureApp.Presentation.Views;

/// <summary>
/// Adaptive list+detail split — see the XAML's own remarks for why (a real Windows Shell
/// back-button gap the user caught live, 2026-09-06). <see cref="_wideLayoutThreshold"/> is this
/// page's own guess at "wide enough to show both panes"; MAUI has no built-in breakpoint concept
/// to defer to.
/// </summary>
public partial class ChatListPage : ContentPage
{
    private const double _wideLayoutThreshold = 760;

    private readonly ChatListViewModel _viewModel;
    private readonly IServiceProvider _services;

    private bool _isWideLayout;
    private ChatViewModel? _activeThreadViewModel;

    // Persistent phone thread hosting (2026-09-13): reuse ONE view per conversation (shown/hidden in
    // NarrowThreadOverlay) instead of pushing/popping a page — so reopening a chat doesn't rebuild +
    // re-render it (the ~74ms MAUI floor). Small LRU per kind so memory stays bounded. 1:1 and group
    // both host into the same overlay; the active listener is tracked via start/stop delegates so the
    // overlay code doesn't care which VM type is showing. See ShowNarrowThread / ShowNarrowGroup.
    private readonly LinkedList<(Guid Id, ChatThreadView View, ChatViewModel Vm)> _narrowThreads = new();
    private readonly LinkedList<(Guid Id, GroupChatThreadView View, GroupChatViewModel Vm)> _narrowGroups = new();
    private const int _maxCachedNarrowThreads = 4;
    private Action? _activeNarrowStop;
    private Action? _activeNarrowResume;
    /// <summary>Set only while a group is the active narrow thread (2026-09-16) — lets OnNarrowGroupLeaveClicked reuse GroupChatThreadView's own confirmed-leave flow instead of duplicating its dialog text.</summary>
    private GroupChatThreadView? _activeNarrowGroupView;

    public ChatListPage(ChatListViewModel viewModel, IServiceProvider services)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        _services = services ?? throw new ArgumentNullException(nameof(services));
        SizeChanged += OnPageSizeChanged;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        // Defer the refresh until the (back-)navigation animation has finished (2026-09-11). This
        // page persists as a tab root, so its existing list is still on screen and slides in smoothly
        // while closing a chat; reloading it during that slide was what janked the close. The list's
        // current content stays visible, then refreshes once the animation is done.
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(280), () => _viewModel.LoadCommand.Execute(null));
        // The relay pushes "plain-chat-changed" for unencrypted chats — keep that section live while the list shows.
        if (_services.GetService<IMessageTransport>() is { } transport)
        {
            transport.PlainChatChanged -= OnPlainChatChanged;
            transport.PlainChatChanged += OnPlainChatChanged;
        }

        // Returning to the Chats tab with a chat still open in the overlay: resume its live listener
        // (it was stopped in OnDisappearing) so new messages arrive live again. The view itself stayed
        // built, so this is just re-subscribing, no rebuild.
        if (NarrowThreadOverlay.IsVisible)
            _activeNarrowResume?.Invoke();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (_services.GetService<IMessageTransport>() is { } transport)
            transport.PlainChatChanged -= OnPlainChatChanged;
        _activeThreadViewModel?.StopListening();
        // Leaving the Chats tab: stop the open narrow thread's live listener too (the overlay stays
        // visible so returning to the tab shows the same chat instantly — App-level OnEnvelopeReceived
        // still persists any messages that arrive meanwhile; the next open reloads them).
        _activeNarrowStop?.Invoke();
    }

    /// <summary>
    /// Unencrypted chats are server-stored (2026-11-21, plans/ACCOUNTS_MULTIDEVICE_PLAN.md Milestone C), so the relay
    /// pushes "plain-chat-changed" — the push arrives off the UI thread, hence the dispatch. The
    /// <c>plain_chat_enabled</c> remote-config flag (Milestone F) is honoured inside the view model.
    /// </summary>
    private void OnPlainChatChanged(object? sender, Guid chatId)
        => Dispatcher.Dispatch(() => _ = _viewModel.RefreshPlainChatsAsync());

    private void OnPageSizeChanged(object? sender, EventArgs e)
    {
        // The detail pane hosts encrypted threads; PC/Mac have none (unencrypted chats open as their own page), so there the
        // list simply takes the whole width instead of leaving an empty "Vyberte chat" pane next to it.
        var wide = Width >= _wideLayoutThreshold && ChatPlatform.IsEncryptedChatSupported;
        if (wide == _isWideLayout) return;
        _isWideLayout = wide;

        if (wide)
        {
            ListColumn.Width = new GridLength(380, GridUnitType.Absolute);
            DetailColumn.Width = new GridLength(1, GridUnitType.Star);
            DetailPane.IsVisible = true;
        }
        else
        {
            ListColumn.Width = new GridLength(1, GridUnitType.Star);
            DetailColumn.Width = new GridLength(0, GridUnitType.Absolute);
            DetailPane.IsVisible = false;
        }
    }

    /// <summary>
    /// Wide layout: resolves a fresh ChatViewModel from DI and hosts it in DetailPane directly,
    /// manually driving the Load/StartListening lifecycle ChatPage's OnAppearing would otherwise
    /// handle (this view is never a Page, so it never gets that callback). Narrow layout: unchanged
    /// push-navigation to ChatPage, same as before this pass.
    /// </summary>
    // Press-and-hold name reveal (2026-10-09). MAUI has no built-in long-press, so a pointer press
    // arms a short timer; if the pointer is still down when it fires, the row shows the peer's
    // Jméno Příjmení until release. A scroll that starts on a row ends in PointerExited/Released
    // (or never reaches the timer), so the nick always comes back.
    private static readonly TimeSpan _revealHoldDelay = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan _revealTapSuppression = TimeSpan.FromMilliseconds(400);
    private ChatSessionItem? _pressedItem;
    private ChatSessionItem? _revealedItem;
    private DateTime _lastRevealEndedUtc = DateTime.MinValue;

    private void OnRowPointerPressed(object? sender, PointerEventArgs e)
    {
        if (sender is not BindableObject { BindingContext: ConversationRowItem { Session: { FormalName: not null } item } }) return;
        _pressedItem = item;
        Dispatcher.DispatchDelayed(_revealHoldDelay, () =>
        {
            if (!ReferenceEquals(_pressedItem, item)) return;
            item.RevealFormalName(true);
            _revealedItem = item;
        });
    }

    private void OnRowPointerReleased(object? sender, PointerEventArgs e)
    {
        _pressedItem = null;
        if (_revealedItem is null) return;
        _revealedItem.RevealFormalName(false);
        _revealedItem = null;
        _lastRevealEndedUtc = DateTime.UtcNow;
    }

    /// <summary>Archive list only — the main list opens rows through <see cref="OnConversationRowTapped"/>.</summary>
    private void OnSessionSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is CollectionView view) view.SelectedItem = null;
        if (e.CurrentSelection.FirstOrDefault() is ChatSessionItem session)
            OpenSession(session);
    }

    /// <summary>
    /// A row of the merged list. A group opens at once; a person with one kind of chat opens that one; a person with both
    /// asks which (user's decision: "po kliknutí na chat jen vyberu který"). The other kind of a single-kind person is
    /// created from "+ Nový chat", which follows the one-of-each rule (see NewConversationViewModel).
    /// </summary>
    private async void OnConversationRowTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not BindableObject { BindingContext: ConversationRowItem row }) return;
        if (IsTapSuppressed()) return; // lifting the finger after a name peek is not a tap

        if (row.EncryptedGroup is { } group)
        {
            OpenGroup(group);
            return;
        }

        if (row.HasBoth)
        {
            var encrypted = "🔒 Šifrovaný";
            var plain = "🔓 Nešifrovaný";
            var choice = await DisplayActionSheetAsync($"Chat s {row.Title}", "Storno", null, encrypted, plain);
            if (choice == encrypted) OpenSession(row.Session!, ignoreSuppression: true);
            else if (choice == plain) _viewModel.OpenPlainChatCommand.Execute(row.Plain);
            return;
        }

        if (row.Session is { } session) OpenSession(session, ignoreSuppression: true);
        else if (row.Plain is { } plainChat) _viewModel.OpenPlainChatCommand.Execute(plainChat);
    }

    /// <summary>The ⋯ button of a row: what can be done to the chat that lives on this device.</summary>
    private async void OnRowMenuClicked(object? sender, EventArgs e)
    {
        if (sender is not BindableObject { BindingContext: ConversationRowItem row }) return;

        const string reset = "↺ Obnovit spojení";
        const string deleteChat = "🗑 Smazat šifrovaný chat z tohoto zařízení";
        const string deleteGroup = "🗑 Smazat skupinu z tohoto zařízení";

        const string plainManage = "🔓 Členové, název, opustit (nešifrovaný chat)";

        var options = new List<string>();
        if (row.Session is not null) { options.Add(reset); options.Add(deleteChat); }
        if (row.EncryptedGroup is not null) options.Add(deleteGroup);
        if (row.Plain is not null) options.Add(plainManage);
        if (options.Count == 0) return;

        var choice = await DisplayActionSheetAsync(row.Title, "Storno", null, options.ToArray());
        if (choice == plainManage)
        {
            await Shell.Current.GoToAsync($"{nameof(PlainChatMembersPage)}?chatId={row.Plain!.Id}&title={Uri.EscapeDataString(row.Plain.Title)}&fromList=true");
            return;
        }
        if (choice == reset) await ConfirmResetSessionAsync(row.Session!);
        else if (choice == deleteChat) await ConfirmDeleteSessionAsync(row.Session!);
        else if (choice == deleteGroup) await ConfirmDeleteGroupAsync(row.EncryptedGroup!);
    }

    private bool IsTapSuppressed()
        => _revealedItem is not null || DateTime.UtcNow - _lastRevealEndedUtc < _revealTapSuppression;

    private void OpenGroup(GroupChatListItem group)
    {
        if (_isWideLayout)
            _viewModel.OpenGroupCommand.Execute(group); // wide/PC: keep push navigation (unchanged)
        else
            ShowNarrowGroup(group.Id); // phone: persistent overlay, no rebuild on reopen
    }

    /// <summary>
    /// Live-verified on S23+/Android 16 (2026-10-20, user's report: "klepnu na chat s Faltus a
    /// neotevira se"): adb-replayed taps landed on the row (confirmed via logcat — GestureDetector
    /// recognized a genuine TAP on the app's own view, no exception anywhere) yet CollectionView's own
    /// SelectionChanged never fired, even on a freshly-launched page instance (ruling out the
    /// press-and-hold reveal's _revealedItem getting stuck). The ↺ Button INSIDE the same row opened
    /// its confirm dialog instantly on the very same tap gesture — so the row itself is responsive,
    /// only the CollectionView's native item-click dispatch is not. Prime suspect: this row's Border
    /// already carries a PointerGestureRecognizer (the 2026-10-09 press-and-hold reveal) — that
    /// recognizer's own comment claimed "so the row's normal tap-to-open selection is left alone", an
    /// assumption this device disproves (its OnTouchListener evidently consumes the tap before
    /// Android's RecyclerView click dispatch sees it). Fix: don't depend on SelectionChanged firing at
    /// all for 1:1 rows — a TapGestureRecognizer added to that SAME Border (see XAML) drives opening
    /// directly, sharing the identical press-and-hold suppression logic below. SelectionChanged is
    /// kept (harmless no-op double-open at worst) since it may still be what fires on other platforms.
    /// </summary>
    private void OpenSession(ChatSessionItem session, bool ignoreSuppression = false)
    {
        // Lifting the finger after a press-and-hold reveal still counts as a tap on Android (the
        // click fires on ACTION_UP) — swallow that one so peeking at a name doesn't open the chat.
        // Checks both orders, since which of the two events fires first on ACTION_UP isn't guaranteed.
        if (!ignoreSuppression && IsTapSuppressed()) return;

        if (!_isWideLayout)
        {
            ShowNarrowThread(session.Id);
            return;
        }

        _activeThreadViewModel?.StopListening();

        var threadViewModel = _services.GetRequiredService<ChatViewModel>();
        threadViewModel.ApplyQueryAttributes(new Dictionary<string, object> { ["chatSessionId"] = session.Id.ToString() });

        var thread = new ChatThreadView(_services.GetRequiredService<ISharedLibraryService>())
        {
            BindingContext = threadViewModel
        };

        ThreadHost.Content = thread;
        ThreadHost.IsVisible = true;
        EmptyDetailState.IsVisible = false;
        _activeThreadViewModel = threadViewModel;

        threadViewModel.LoadCommand.Execute(null);
        threadViewModel.StartListening();
    }

    /// <summary>
    /// Phone path (2026-09-13): show the chat in a persistent, reused ChatThreadView inside
    /// NarrowThreadOverlay instead of pushing a page. Reopening the same chat reuses the already-built
    /// view (its CollectionView cells are still realized) so there is NO page rebuild/re-render — the
    /// win the user's own observation pointed to (the chat LIST is fast because it's persistent).
    /// </summary>
    private void ShowNarrowThread(Guid sessionId)
    {
        _activeNarrowStop?.Invoke();

        // Reuse the cached view for this session if we have it; otherwise build one and cache it (LRU).
        ChatThreadView view;
        ChatViewModel vm;
        var existing = _narrowThreads.FirstOrDefault(t => t.Id == sessionId);
        if (existing.View is not null)
        {
            view = existing.View;
            vm = existing.Vm;
            _narrowThreads.Remove(existing);
            _narrowThreads.AddFirst(existing);
        }
        else
        {
            vm = _services.GetRequiredService<ChatViewModel>();
            vm.ApplyQueryAttributes(new Dictionary<string, object> { ["chatSessionId"] = sessionId.ToString() });
            view = new ChatThreadView(_services.GetRequiredService<ISharedLibraryService>()) { BindingContext = vm };
            _narrowThreads.AddFirst((sessionId, view, vm));
            while (_narrowThreads.Count > _maxCachedNarrowThreads) _narrowThreads.RemoveLast();
        }

        if (!ReferenceEquals(NarrowThreadHost.Content, view))
            NarrowThreadHost.Content = view;
        NarrowThreadOverlay.IsVisible = true;
        NarrowGroupHeaderExtras.IsVisible = false;
        _activeNarrowGroupView = null;
        _activeNarrowStop = vm.StopListening;
        _activeNarrowResume = vm.StartListening;

        vm.StartListening();
        vm.LoadCommand.Execute(null); // fast: reused view skips the rebuild when content is unchanged
    }

    /// <summary>Group counterpart of <see cref="ShowNarrowThread"/> — hosts a reused GroupChatThreadView in the same overlay so reopening a group is instant.</summary>
    private void ShowNarrowGroup(Guid groupId)
    {
        _activeNarrowStop?.Invoke();

        GroupChatThreadView view;
        GroupChatViewModel vm;
        var existing = _narrowGroups.FirstOrDefault(t => t.Id == groupId);
        if (existing.View is not null)
        {
            view = existing.View;
            vm = existing.Vm;
            _narrowGroups.Remove(existing);
            _narrowGroups.AddFirst(existing);
        }
        else
        {
            vm = _services.GetRequiredService<GroupChatViewModel>();
            vm.ApplyQueryAttributes(new Dictionary<string, object> { ["groupChatId"] = groupId.ToString() });
            view = new GroupChatThreadView(_services.GetRequiredService<ISharedLibraryService>()) { BindingContext = vm };
            // 2026-09-16 — see GroupChatViewModel.LeftGroup's own remarks: this overlay is the
            // non-pushed host, so leaving means hiding it, not a Shell pop. Subscribed once here (not
            // in the "existing" branch above) since this vm is cached/reused across reopens.
            vm.LeftGroup += HideNarrowThread;
            _narrowGroups.AddFirst((groupId, view, vm));
            while (_narrowGroups.Count > _maxCachedNarrowThreads) _narrowGroups.RemoveLast();
        }

        if (!ReferenceEquals(NarrowThreadHost.Content, view))
            NarrowThreadHost.Content = view;
        NarrowThreadOverlay.IsVisible = true;

        // Compact header (2026-09-16, user's own ask): this view's own Members/Add/Leave row is
        // hidden and the SAME controls appear instead on the overlay's "‹ Zpět" row — see
        // GroupChatThreadView.SetCompactHeaderHosted's own remarks.
        view.SetCompactHeaderHosted(true);
        NarrowGroupHeaderExtras.BindingContext = vm;
        NarrowGroupHeaderExtras.IsVisible = true;
        _activeNarrowGroupView = view;

        _activeNarrowStop = vm.StopListening;
        _activeNarrowResume = vm.StartListening;

        vm.StartListening();
        vm.LoadCommand.Execute(null);
    }

    private void HideNarrowThread()
    {
        _activeNarrowStop?.Invoke();
        _activeNarrowStop = null;
        _activeNarrowResume = null;
        NarrowGroupHeaderExtras.IsVisible = false;
        _activeNarrowGroupView = null;
        NarrowThreadOverlay.IsVisible = false;
    }

    /// <summary>Compact-header counterpart of GroupChatThreadView's own OnLeaveGroupClicked — reuses its public LeaveGroupAsync so the confirm dialog text lives in exactly one place.</summary>
    private async void OnNarrowGroupLeaveClicked(object? sender, EventArgs e)
    {
        if (_activeNarrowGroupView is { } view)
            await view.LeaveGroupAsync();
    }

    private void OnNarrowThreadBack(object? sender, EventArgs e) => HideNarrowThread();

    /// <summary>Hardware/gesture back closes the open chat overlay (hide, don't destroy — keeps it warm) instead of leaving the Chats tab.</summary>
    protected override bool OnBackButtonPressed()
    {
        if (NarrowThreadOverlay.IsVisible)
        {
            HideNarrowThread();
            return true;
        }
        return base.OnBackButtonPressed();
    }

    /// <summary>Group chats (2026-09-07) always push <see cref="Views.GroupChatPage"/> — not folded into the adaptive list+detail split above, a scope call for this first pass (see the XAML's own remarks), not a technical limitation.</summary>
    private void OnGroupSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is CollectionView view) view.SelectedItem = null;
        if (e.CurrentSelection.FirstOrDefault() is GroupChatListItem group) OpenGroup(group);
    }

    /// <summary>Confirmation dialog lives here per this codebase's established "native prompts live in the page code-behind" convention — <see cref="ChatListViewModel.ResetSessionAsync"/> does the actual resync once confirmed (2026-09-07: a single tap now fully re-pairs on its own, nothing to do on the other device).</summary>
    private async Task ConfirmResetSessionAsync(ChatSessionItem session)
    {
        var confirmed = await DisplayAlertAsync(
            "Obnovit spojení",
            $"Obnovit spojení s '{session.PeerDisplayName}'? Historie zpráv zůstane zachovaná. Appka se s ním rovnou znovu spáruje sama — na jeho zařízení není potřeba dělat nic.",
            "Obnovit spojení",
            "Storno");
        if (!confirmed) return;

        await _viewModel.ResetSessionCommand.ExecuteAsync(session);

        if (_viewModel.ResetErrorMessage is { } error)
            await DisplayAlertAsync("Obnovení se nezdařilo", error, "OK");
    }

    /// <summary>See <see cref="ChatListViewModel.DeleteSessionAsync"/>'s own remarks on why this is local-only, not a two-sided unpair — the confirmation text below says so explicitly rather than leaving it implicit.</summary>
    private async Task ConfirmDeleteSessionAsync(ChatSessionItem session)
    {
        var confirmed = await DisplayAlertAsync(
            "Smazat chat",
            $"Smazat chat s '{session.PeerDisplayName}' jen z tohoto zařízení? Historie zpráv tady zmizí. Pokud vám tato osoba znovu napíše, appka se s ní může automaticky znovu spárovat.",
            "Smazat",
            "Storno");
        if (!confirmed) return;

        await _viewModel.DeleteSessionCommand.ExecuteAsync(session);

        if (_viewModel.DeleteErrorMessage is { } error)
            await DisplayAlertAsync("Smazání se nezdařilo", error, "OK");
    }

    /// <summary>See <see cref="ChatListViewModel.DeleteGroupAsync"/>'s own remarks — local-only, distinct from "Opustit" (leave) on <see cref="GroupChatPage"/> itself.</summary>
    private async Task ConfirmDeleteGroupAsync(GroupChatListItem group)
    {
        var confirmed = await DisplayAlertAsync(
            "Smazat skupinu",
            $"Smazat skupinu '{group.Name}' jen z tohoto zařízení? Historie zpráv tady zmizí, ale pro ostatní členy skupina dál existuje — pokud chcete opravdu vystoupit, otevřete skupinu a použijte '🚪 Opustit'.",
            "Smazat",
            "Storno");
        if (!confirmed) return;

        await _viewModel.DeleteGroupCommand.ExecuteAsync(group);

        if (_viewModel.DeleteErrorMessage is { } error)
            await DisplayAlertAsync("Smazání se nezdařilo", error, "OK");
    }
}
