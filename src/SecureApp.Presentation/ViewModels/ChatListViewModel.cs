using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureApp.Domain.Entities;
using SecureApp.Domain.Enums;
using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Presentation.Chat;
using SecureApp.Presentation.Infrastructure;

namespace SecureApp.Presentation.ViewModels;

/// <summary>
/// Lists existing chat sessions. Split like <see cref="DocumentBrowserViewModel"/>: this partial
/// is free of any MAUI-<em>framework</em> type (only Domain interfaces + CommunityToolkit.Mvvm), so
/// it's directly testable from a plain console app with mocked interfaces; <c>ChatListViewModel.Actions.cs</c>
/// holds the two Shell-navigation commands. <see cref="IMessagingService"/>/<see cref="IMessageTransport"/>/etc.
/// (2026-09-07, for <see cref="ResetSessionAsync"/>'s auto-resync) are just more Domain interfaces,
/// same as the two repositories already here — they don't break that claim.
/// </summary>
public sealed partial class ChatListViewModel : ObservableObject
{
    private readonly IChatSessionRepository _sessionRepository;
    private readonly IGroupChatRepository _groupChatRepository;
    private readonly IMessageRepository _messageRepository;
    private readonly IMessagingService _messagingService;
    private readonly IMessageTransport _messageTransport;
    private readonly ITransportSettingsRepository _transportSettingsRepository;
    private readonly ICurrentUserService _currentUserService;
    private readonly IContactDirectoryService _contactDirectoryService;
    private readonly IPlainChatService _plainChatService;
    private readonly IRemoteConfigService _remoteConfig;

    [ObservableProperty]
    public partial ObservableCollection<ChatSessionItem> Sessions { get; set; }

    /// <summary>Unencrypted chats (2026-11-21) — server-stored, so they are fetched from the relay after the local lists are already shown (see <see cref="RefreshPlainChatsAsync"/>); shown in their own "🔓 Nešifrované" section.</summary>
    [ObservableProperty]
    public partial ObservableCollection<PlainChatListItem> PlainChats { get; set; }

    [ObservableProperty]
    public partial bool HasPlainChats { get; set; }

    /// <summary>Group chats (2026-09-07) — listed separately from 1:1 <see cref="Sessions"/> rather than merged into one collection, so each keeps its own simple, already-tested item template (a group needs no peer-relay-device concept the way a 1:1 row does, and a 1:1 row needs no member count).</summary>
    [ObservableProperty]
    public partial ObservableCollection<GroupChatListItem> Groups { get; set; }

    [ObservableProperty]
    public partial bool HasNoGroups { get; set; }

    [ObservableProperty]
    public partial bool HasGroups { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    /// <summary>Drives ONLY the pull-to-refresh spinner (2026-09-11). Kept separate from the automatic
    /// on-appear reload so returning to the list never flashes the refresh circle — that reload is
    /// quiet (local names instantly, network refresh in the background).</summary>
    [ObservableProperty]
    public partial bool IsRefreshing { get; set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    // Archive section (2.3, 2026-09-14) — chats/groups that lost all users, kept read-only and out of
    // the main list; the section is collapsed by default and expands on tap.
    [ObservableProperty]
    public partial ObservableCollection<ChatSessionItem> ArchivedSessions { get; set; }

    [ObservableProperty]
    public partial ObservableCollection<GroupChatListItem> ArchivedGroups { get; set; }

    [ObservableProperty]
    public partial bool HasArchivedChats { get; set; }

    [ObservableProperty]
    public partial int ArchivedCount { get; set; }

    [ObservableProperty]
    public partial bool IsArchiveExpanded { get; set; }

    [RelayCommand]
    private void ToggleArchive() => IsArchiveExpanded = !IsArchiveExpanded;

    private IReadOnlyDictionary<string, string> _displayedNames = new Dictionary<string, string>();
    private IReadOnlyDictionary<string, string> _displayedFormalNames = new Dictionary<string, string>();

    public ChatListViewModel(
        IChatSessionRepository sessionRepository,
        IGroupChatRepository groupChatRepository,
        IMessageRepository messageRepository,
        IMessagingService messagingService,
        IMessageTransport messageTransport,
        ITransportSettingsRepository transportSettingsRepository,
        ICurrentUserService currentUserService,
        IContactDirectoryService contactDirectoryService,
        IPlainChatService plainChatService,
        IRemoteConfigService remoteConfig)
    {
        _plainChatService = plainChatService ?? throw new ArgumentNullException(nameof(plainChatService));
        _remoteConfig = remoteConfig ?? throw new ArgumentNullException(nameof(remoteConfig));
        PlainChats = [];
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _groupChatRepository = groupChatRepository ?? throw new ArgumentNullException(nameof(groupChatRepository));
        _messageRepository = messageRepository ?? throw new ArgumentNullException(nameof(messageRepository));
        _messagingService = messagingService ?? throw new ArgumentNullException(nameof(messagingService));
        _messageTransport = messageTransport ?? throw new ArgumentNullException(nameof(messageTransport));
        _transportSettingsRepository = transportSettingsRepository ?? throw new ArgumentNullException(nameof(transportSettingsRepository));
        _currentUserService = currentUserService ?? throw new ArgumentNullException(nameof(currentUserService));
        _contactDirectoryService = contactDirectoryService ?? throw new ArgumentNullException(nameof(contactDirectoryService));
        Sessions = [];
        Groups = [];
        ArchivedSessions = [];
        ArchivedGroups = [];
        HasNoGroups = true;
    }

    partial void OnHasNoGroupsChanged(bool value) => HasGroups = !value;

    /// <summary>
    /// Quiet reload used on appear (2026-09-11) — builds the lists from the LAST-KNOWN directory
    /// names with no network call and no spinner, so returning to the list is instant and never
    /// flashes the pull-to-refresh circle. A fresh name fetch runs in the background and rebuilds
    /// only if names actually changed. The user-initiated pull-to-refresh is <see cref="RefreshAsync"/>.
    /// </summary>
    [RelayCommand]
    private async Task LoadAsync()
    {
        _ = UpdateCanWriteNoticesAsync();

        // PC/Mac have no encrypted identity (see ChatPlatform) — only the unencrypted chats are loaded there.
        if (ChatPlatform.IsEncryptedChatSupported)
        {
            await BuildListsAsync(DirectoryNameResolver.LastKnown);
            _ = RefreshNamesInBackgroundAsync();
        }

        _ = RefreshPlainChatsAsync();
    }

    /// <summary>
    /// Fetches the unencrypted chats from the relay (2026-11-21). Best-effort: an unreachable relay or a failed call keeps
    /// whatever list is already shown. Honours the relay's <c>plain_chat_enabled</c> remote-config flag — off hides the
    /// section. Public so the page can re-run it when the relay pushes "plain-chat-changed".
    /// </summary>
    public async Task RefreshPlainChatsAsync()
    {
        try
        {
            if (!await _remoteConfig.GetFlagAsync("plain_chat_enabled", defaultValue: true))
            {
                PlainChats = [];
            }
            else
            {
                var chats = await _plainChatService.ListChatsAsync();
                PlainChats = new ObservableCollection<PlainChatListItem>(chats.Select(PlainChatListItem.From));
            }

            HasPlainChats = PlainChats.Count > 0;
            RebuildConversations();
        }
        catch
        {
            // Best-effort — the encrypted lists are unaffected and the last plain list stays on screen.
        }
    }

    /// <summary>Pull-to-refresh (user-initiated) — this one DOES show the refresh spinner while it fetches fresh names from the relay.</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsRefreshing = true;
        try
        {
            if (ChatPlatform.IsEncryptedChatSupported)
            {
                var names = await DirectoryNameResolver.BuildAsync(_contactDirectoryService);
                await BuildListsAsync(names.Count > 0 ? names : DirectoryNameResolver.LastKnown);
            }

            await RefreshPlainChatsAsync();
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    private async Task BuildListsAsync(IReadOnlyDictionary<string, string> directoryNames)
    {
        _displayedNames = directoryNames;
        _displayedFormalNames = DirectoryNameResolver.LastKnownFormalNames;

        // One chat per PEER, not per session (2026-09-13, the user's live bug: "sami od sebe se tvoří
        // nové a nové chaty"). Resync/auto-heal/group-mesh CLOSE the old session and CREATE a new one
        // each time (see SessionRecoveryHelper.ResyncAsync), leaving stale Closed rows behind — listing
        // every session showed each of those as a separate chat. Collapse by peer identity key, keeping
        // the one that best represents the current chat (prefer a non-Closed session, then the most
        // recent). Nothing is deleted here, so no message history is lost — only the duplicates are
        // hidden from the list.
        var archived = ArchivedChatsStore.All();

        var sessions = await _sessionRepository.GetAllAsync();
        var oneSessionPerPeer = sessions
            .GroupBy(s => Convert.ToHexStringLower(s.PeerIdentityPublicKey))
            .Select(peer => peer
                .OrderByDescending(s => s.State != ChatSessionState.Closed) // prefer a live session over a Closed one
                .ThenByDescending(s => s.LastRatchetedAtUtc ?? s.CreatedAtUtc) // then the most recent
                .First())
            .ToList();

        ChatSessionItem ToSessionItem(ChatSession s)
        {
            var name = DirectoryNameResolver.Resolve(directoryNames, s.PeerIdentityPublicKey, s.PeerDisplayName);
            // 2.1 (2026-09-17): same "nedostupný" signal the group member list uses — a peer absent
            // from a freshly-fetched ACTIVE directory has gone stale/dead on the relay (see
            // DirectoryNameResolver.IsActive's own remarks). Only meaningful once a real fetch actually
            // happened (directoryNames.Count > 0); an empty directory just means "nothing fetched yet".
            var isUnavailable = directoryNames.Count > 0 && !DirectoryNameResolver.IsActive(directoryNames, s.PeerIdentityPublicKey);
            return new ChatSessionItem(s.Id, name, s.State, DescribeLastActivity(s), ComputeInitials(name), isUnavailable,
                DirectoryNameResolver.ResolveFormalName(s.PeerIdentityPublicKey),
                isUnavailable ? DirectoryNameResolver.DescribeInactivity(s.PeerIdentityPublicKey) : null, s.PeerRelayDeviceId)
            {
                LastActivityUtc = s.LastRatchetedAtUtc ?? s.CreatedAtUtc,
            };
        }

        // 2.3 (2026-09-14): archived chats/groups are moved OUT of the main list into a separate,
        // read-only Archive section (see ArchivedChatsStore).
        Sessions = new ObservableCollection<ChatSessionItem>(
            oneSessionPerPeer.Where(s => !archived.Contains(s.Id))
                .OrderByDescending(s => s.LastRatchetedAtUtc ?? s.CreatedAtUtc).Select(ToSessionItem));

        var groups = await _groupChatRepository.GetAllAsync();
        GroupChatListItem ToGroupItem(GroupChat g) => new(g.Id, g.Name, ComputeInitials(g.Name), g.ModifiedAtUtc);

        Groups = new ObservableCollection<GroupChatListItem>(
            groups.Where(g => !archived.Contains(g.Id)).OrderByDescending(g => g.ModifiedAtUtc).Select(ToGroupItem));
        HasNoGroups = Groups.Count == 0;

        // Archive section contents.
        ArchivedSessions = new ObservableCollection<ChatSessionItem>(
            oneSessionPerPeer.Where(s => archived.Contains(s.Id))
                .OrderByDescending(s => s.LastRatchetedAtUtc ?? s.CreatedAtUtc).Select(ToSessionItem));
        ArchivedGroups = new ObservableCollection<GroupChatListItem>(
            groups.Where(g => archived.Contains(g.Id)).OrderByDescending(g => g.ModifiedAtUtc).Select(ToGroupItem));
        ArchivedCount = ArchivedSessions.Count + ArchivedGroups.Count;
        HasArchivedChats = ArchivedCount > 0;

        RebuildConversations();
    }

    /// <summary>The merged list the page shows (2026-11-21) — see <see cref="ConversationRowItem"/>.</summary>
    [ObservableProperty]
    public partial ObservableCollection<ConversationRowItem> Conversations { get; set; } = [];

    /// <summary>
    /// Merges the encrypted 1:1 sessions, encrypted groups and unencrypted chats into one row per person / group, newest
    /// first. A person's encrypted session and unencrypted 1:1 meet by the peer's relay DEVICE id (2026-11-28 — the relay
    /// now names every device of the person on the other side, so two people with the same name no longer collide). Only
    /// when that is not known (an older relay, or a session without a relay device) the old display-name match is used.
    /// </summary>
    private void RebuildConversations()
    {
        var rows = new List<ConversationRowItem>();
        var plainOneToOne = PlainChats.Where(c => !c.IsGroup).ToList();

        foreach (var session in Sessions)
        {
            var plain = session.PeerRelayDeviceId is { } peerDevice && plainOneToOne.Any(c => c.KnowsOtherDevices)
                ? plainOneToOne.FirstOrDefault(c => c.HasOtherDevice(peerDevice))
                : plainOneToOne.FirstOrDefault(c =>
                    ConversationRowItem.SameName(c.Title, session.PeerDisplayName) || ConversationRowItem.SameName(c.Title, session.FormalName));
            if (plain is not null) plainOneToOne.Remove(plain);
            rows.Add(new ConversationRowItem(session, null, plain));
        }

        rows.AddRange(plainOneToOne.Select(p => new ConversationRowItem(null, null, p)));
        rows.AddRange(Groups.Select(g => new ConversationRowItem(null, g, null)));
        rows.AddRange(PlainChats.Where(c => c.IsGroup).Select(p => new ConversationRowItem(null, null, p)));

        Conversations = new ObservableCollection<ConversationRowItem>(rows.OrderByDescending(r => r.LastActivityUtc));
        IsEmpty = Conversations.Count == 0;
    }

    /// <summary>Fetches current names from the relay AFTER the list is already shown, and rebuilds only if they differ — same no-flicker pattern as the chat threads.</summary>
    private async Task RefreshNamesInBackgroundAsync()
    {
        try
        {
            var names = await DirectoryNameResolver.BuildAsync(_contactDirectoryService);
            if (names.Count == 0) return;
            if (DirectoryNameResolver.AreEquivalent(names, _displayedNames)
                && DirectoryNameResolver.AreEquivalent(DirectoryNameResolver.LastKnownFormalNames, _displayedFormalNames)) return;
            await BuildListsAsync(names);
        }
        catch
        {
            // Best-effort — the list already shows local names.
        }
    }

    [ObservableProperty]
    public partial string? ResetErrorMessage { get; set; }

    /// <summary>
    /// Fully resyncs a 1:1 chat session in one tap (2026-09-07) — the recovery path for a session
    /// whose Double Ratchet state has become genuinely unrecoverable (not a duplicate-delivery false
    /// alarm, which <c>MessagingService.ReceiveMessageAsync</c>'s own idempotency guard already
    /// handles silently — this is for when decryption itself throws a real error).
    ///
    /// An earlier version of this just closed the session and told the user to press the same
    /// button on the OTHER device too — that turned out to be a dead end live (nothing ever
    /// re-paired afterward). <see cref="SessionRecoveryHelper.ResyncAsync"/> now does the whole
    /// close-plus-fresh-handshake-plus-invite sequence right here, and the receiving side
    /// (<c>App.OnPairingInviteReceived</c>) always accepts a fresh invite from an already-paired
    /// peer instead of silently ignoring it — so only THIS device needs to act.
    /// Confirmation dialog lives in <c>ChatListPage</c>'s code-behind, this codebase's established
    /// "native prompts live in the page" convention — this method runs once the user has confirmed.
    /// </summary>
    [RelayCommand]
    private async Task ResetSessionAsync(ChatSessionItem? item)
    {
        if (item is null) return;

        ResetErrorMessage = null;
        var session = await _sessionRepository.GetByIdAsync(item.Id);
        if (session is null) return;

        if (session.PeerRelayDeviceId is not { } relayDeviceId)
        {
            ResetErrorMessage = $"S {session.PeerDisplayName} chybí propojení na relay zařízení — obnovit spojení nelze.";
            return;
        }

        try
        {
            await SessionRecoveryHelper.ResyncAsync(
                _messagingService, _messageTransport, _transportSettingsRepository, _currentUserService, _messageRepository, _sessionRepository,
                session.PeerDisplayName, session.PeerIdentityPublicKey, relayDeviceId);
        }
        catch (Exception ex)
        {
            ResetErrorMessage = $"Nepodařilo se obnovit spojení s {session.PeerDisplayName}: {ex.Message}";
        }

        await LoadAsync();
    }

    [ObservableProperty]
    public partial string? DeleteErrorMessage { get; set; }

    /// <summary>
    /// Deletes a 1:1 chat from THIS device's own list only (2026-09-10, user's own ask: "mazání
    /// chatu asi jen ze seznamu toho uživatele, který si to přeje, jinak bude pozvaný") —
    /// deliberately local, not a two-sided "unpair" the peer's device is told about. Cascades the
    /// session's own messages via the schema's own <c>ON DELETE CASCADE</c> (see
    /// <c>SqlCipherConnectionFactory</c>) — <see cref="IChatSessionRepository.DeleteAsync"/> already
    /// existed for exactly this, just never wired to any UI until now. The user's own explicit,
    /// accepted tradeoff: since the peer's own session state is untouched, a later message from
    /// them (or this device's own "unknown sender" auto-pair / resync sweeps) can silently recreate
    /// a fresh session — deleting doesn't guarantee the peer stays gone, only that today's clutter
    /// is gone right now. Confirmation dialog lives in <c>ChatListPage</c>'s code-behind.
    /// </summary>
    [RelayCommand]
    private async Task DeleteSessionAsync(ChatSessionItem? item)
    {
        if (item is null) return;
        DeleteErrorMessage = null;
        try
        {
            // Remember the peer as user-removed BEFORE deleting the row — RemovedPeersStore itself
            // (2026-10-04: no longer blocks 1:1 re-pairing at all, see that class' own remarks; still
            // read by group-member filtering). Best-effort lookup: even if the session is already
            // gone, the delete itself is idempotent.
            var session = await _sessionRepository.GetByIdAsync(item.Id);
            if (session is not null) RemovedPeersStore.Add(session.PeerIdentityPublicKey);

            await _sessionRepository.DeleteAsync(item.Id);
            AppLog.Event("chat.deleted", ("peer", item.PeerDisplayName), ("session", item.Id), ("suppressed", session is not null));
            await LoadAsync();
        }
        catch (Exception ex)
        {
            DeleteErrorMessage = $"Nepodařilo se smazat chat s {item.PeerDisplayName}: {ex.Message}";
            AppLog.Error("ChatList.DeleteSession", "delete chat failed", ex);
        }
    }

    /// <summary>
    /// Same local-only deletion as <see cref="DeleteSessionAsync"/>, for a group instead — removes
    /// this device's own <c>GroupChat</c> row (cascading its <c>GroupMember</c> rows via the schema's
    /// own <c>ON DELETE CASCADE</c>) without notifying anyone else, unlike <see cref="GroupChatViewModel.LeaveGroupCommand"/>
    /// (a real, broadcast "I'm out" that removes this device from the shared membership snapshot).
    /// Deleting here does NOT do that — this device is still a member per every other participant's
    /// own copy, so the group can reappear the next time someone else rebroadcasts a membership
    /// change (the same "jinak bude pozvaný" tradeoff the user explicitly accepted). Choosing between
    /// this and "Opustit" is deliberate: delete for clutter cleanup, leave for actually exiting.
    /// </summary>
    [RelayCommand]
    private async Task DeleteGroupAsync(GroupChatListItem? item)
    {
        if (item is null) return;
        DeleteErrorMessage = null;
        try
        {
            await _groupChatRepository.DeleteAsync(item.Id);
            AppLog.Event("group.deleted-local", ("group", item.Id), ("name", item.Name));
            await LoadAsync();
        }
        catch (Exception ex)
        {
            DeleteErrorMessage = $"Nepodařilo se smazat skupinu {item.Name}: {ex.Message}";
            AppLog.Error("ChatList.DeleteGroup", "delete group failed", ex);
        }
    }

    private static string DescribeLastActivity(ChatSession session) => session.State switch
    {
        ChatSessionState.Closed => "Uzavřeno",
        ChatSessionState.PendingHandshake => "Čeká na připojení…",
        _ => session.LastRatchetedAtUtc is { } last ? last.LocalDateTime.ToString("g") : "Zatím žádné zprávy"
    };

    /// <summary>Up to 2 letters for the avatar circle in the redesigned list (2026-09-06) — first letter of up to the first two words, e.g. "Dr. B. Chen" -&gt; "DB". Plain string, not a MAUI Color, to keep this partial's own stated MAUI-free claim true; the avatar's actual color is one fixed accent tint set in XAML, not per-contact.</summary>
    private static string ComputeInitials(string displayName)
    {
        var letters = displayName
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => char.ToUpperInvariant(word[0]))
            .Take(2)
            .ToArray();
        return letters.Length == 0 ? "?" : new string(letters);
    }
}

/// <summary>
/// One 1:1 chat row. A class rather than a record since 2026-10-09: <see cref="ShownName"/> flips
/// between the nick and <see cref="FormalName"/> while the row is pressed and held (see
/// <c>ChatListPage</c>'s pointer handlers), and that needs change notification on the existing row
/// instead of rebuilding the whole list. <see cref="PeerDisplayName"/> stays the nick for every
/// other caller (dialogs, logs).
/// </summary>
public sealed partial class ChatSessionItem : ObservableObject
{
    public ChatSessionItem(Guid id, string peerDisplayName, ChatSessionState state, string lastActivityText, string initials, bool isUnavailable = false, string? formalName = null, string? unavailableText = null, Guid? peerRelayDeviceId = null)
    {
        UnavailableText = unavailableText;
        PeerRelayDeviceId = peerRelayDeviceId;
        Id = id;
        PeerDisplayName = peerDisplayName;
        State = state;
        LastActivityText = lastActivityText;
        Initials = initials;
        IsUnavailable = isUnavailable;
        // Only worth revealing when it actually says something the nick doesn't.
        FormalName = string.IsNullOrWhiteSpace(formalName) || formalName == peerDisplayName ? null : formalName;
        ShownName = peerDisplayName;
    }

    public Guid Id { get; }

    /// <summary>The peer's relay device (2026-11-28) — lets the merged list recognise the same person in an unencrypted chat by device id instead of by name. Null for an old session without one.</summary>
    public Guid? PeerRelayDeviceId { get; }
    public string PeerDisplayName { get; }
    public ChatSessionState State { get; }
    public string LastActivityText { get; }
    public string Initials { get; }
    public bool IsUnavailable { get; }
    /// <summary>"bez připojení 3 dny" — how long the peer has not connected to the relay (see <see cref="DirectoryNameResolver.DescribeInactivity"/>); null while available.</summary>
    public string? UnavailableText { get; }
    public string? FormalName { get; }

    /// <summary>Most recent activity (ratchet or creation) — orders this chat in the merged list.</summary>
    public DateTimeOffset LastActivityUtc { get; init; }

    [ObservableProperty]
    public partial string ShownName { get; set; }

    /// <summary>Press-and-hold reveal; a no-op for a peer with no distinct <see cref="FormalName"/>.</summary>
    public void RevealFormalName(bool reveal) => ShownName = reveal && FormalName is not null ? FormalName : PeerDisplayName;
}

public sealed record GroupChatListItem(Guid Id, string Name, string Initials, DateTimeOffset ModifiedUtc = default);
