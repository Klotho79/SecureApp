using SecureApp.Domain.ValueObjects;

namespace SecureApp.Domain.Interfaces.Services;

/// <summary>
/// Unencrypted chat (2026-11-21, plans/ACCOUNTS_MULTIDEVICE_PLAN.md Milestone C) — a classic server-stored chat, the
/// counterpart to the end-to-end encrypted one: the relay stores the text and every device of a person (devices sharing
/// an e-mail) sees the same threads, with no per-device key or sync protocol. 1:1 and group. Deliberately NOT private
/// from the relay operator — the UI says so on every screen.
/// </summary>
public interface IPlainChatService
{
    /// <summary>Everyone the caller can start a chat with (one entry per person).</summary>
    Task<IReadOnlyList<PlainChatPerson>> ListPeopleAsync(CancellationToken ct = default);

    /// <summary>The caller's chats, most recently active first.</summary>
    Task<IReadOnlyList<PlainChatSummary>> ListChatsAsync(CancellationToken ct = default);

    /// <summary>One other person and no title opens (or reuses) a 1:1; a title or several people makes a group.</summary>
    Task<PlainChatSummary> CreateChatAsync(string? title, IReadOnlyList<Guid> memberDeviceIds, CancellationToken ct = default);

    /// <summary>With <paramref name="afterSeq"/> 0: the newest messages; otherwise everything after that cursor.</summary>
    Task<IReadOnlyList<PlainChatMessage>> GetMessagesAsync(Guid chatId, long afterSeq, CancellationToken ct = default);

    Task<IReadOnlyList<PlainChatMember>> ListMembersAsync(Guid chatId, CancellationToken ct = default);

    /// <summary>People who could still be added to this group.</summary>
    Task<IReadOnlyList<PlainChatPerson>> ListAddablePeopleAsync(Guid chatId, CancellationToken ct = default);

    /// <summary>Renames a group (founder or an Admin/Modifier); an empty name goes back to listing the members. Groups only.</summary>
    Task RenameChatAsync(Guid chatId, string? title, CancellationToken ct = default);

    /// <summary>Founder or an Admin/Modifier only; groups only.</summary>
    Task AddMemberAsync(Guid chatId, Guid memberDeviceId, CancellationToken ct = default);

    /// <summary>Removes someone (founder or Admin/Modifier) — or, when <paramref name="memberDeviceId"/> is one of the caller's own devices, LEAVES the chat on every device of the caller. A chat nobody belongs to any more is deleted.</summary>
    Task RemoveMemberAsync(Guid chatId, Guid memberDeviceId, CancellationToken ct = default);

    /// <summary>Deletes one of the caller's own messages (from any of their devices) for everyone; the relay leaves <see cref="PlainChatMessage.DeletedBody"/> in its place.</summary>
    Task DeleteMessageAsync(Guid chatId, long seq, CancellationToken ct = default);

    /// <summary>Sends a file of any type (up to 50 MB) as a message. The same <paramref name="clientMessageId"/> sent twice (a retry) never posts twice.</summary>
    Task<PlainChatMessage> SendAttachmentAsync(Guid chatId, string fileName, Stream content, Guid clientMessageId, CancellationToken ct = default);

    /// <summary>Downloads an attachment into the app's cache and returns the local file path (named like the original).</summary>
    Task<string> DownloadAttachmentAsync(Guid chatId, Guid attachmentId, string fileName, CancellationToken ct = default);

    /// <summary>The same <paramref name="clientMessageId"/> sent twice (a retry) never posts twice.</summary>
    Task<PlainChatMessage> SendMessageAsync(Guid chatId, string body, Guid clientMessageId, CancellationToken ct = default);
}
