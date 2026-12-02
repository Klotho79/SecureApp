namespace SecureApp.Domain.ValueObjects;

/// <summary>One person the caller can start an unencrypted chat with. <see cref="DeviceId"/> is the device that represents them — every device of that person shares the chat.</summary>
/// <remarks><see cref="PersonDeviceIds"/> (2026-11-28): every device of that person, so an encrypted contact with one of those device ids is recognised as the same person without guessing from the name. Null when the relay predates it.</remarks>
public sealed record PlainChatPerson(Guid DeviceId, string DisplayName, IReadOnlyList<Guid>? PersonDeviceIds = null)
{
    /// <summary>True when <paramref name="relayDeviceId"/> is one of this person's devices (never true without the list — callers then fall back to the name).</summary>
    public bool HasDevice(Guid relayDeviceId) => relayDeviceId != Guid.Empty && (DeviceId == relayDeviceId || PersonDeviceIds?.Contains(relayDeviceId) == true);
}

/// <summary>One member of a group as the caller sees it. <see cref="CanRemove"/> is for someone else; <see cref="CanManage"/> (same on every row) says whether the caller may add/remove people at all (the founder, or an Admin/Modifier).</summary>
public sealed record PlainChatMember(Guid DeviceId, string DisplayName, bool IsMe, bool CanRemove, bool CanManage);

/// <summary>One unencrypted chat as the caller sees it (2026-11-21) — <see cref="DisplayTitle"/> is already resolved by the relay for this caller (the other person's name in a 1:1, the group title in a group).</summary>
/// <remarks><see cref="OtherDeviceIds"/> (2026-11-28): every device of the other member(s) — see <see cref="PlainChatPerson.PersonDeviceIds"/>. Null when the relay predates it.</remarks>
public sealed record PlainChatSummary(Guid Id, string DisplayTitle, bool IsGroup, int MemberCount, string? LastMessageText, string? LastMessageSenderName, DateTimeOffset? LastMessageAtUtc, long LastSeq, bool LastMessageIsMine = false,
    IReadOnlyList<Guid>? OtherDeviceIds = null)
{
    /// <summary>True when <paramref name="relayDeviceId"/> belongs to the person on the other side of this chat.</summary>
    public bool HasOtherDevice(Guid relayDeviceId) => relayDeviceId != Guid.Empty && OtherDeviceIds?.Contains(relayDeviceId) == true;

    /// <summary>The relay told us which devices the other side has (so name matching is not needed).</summary>
    public bool KnowsOtherDevices => OtherDeviceIds is { Count: > 0 };
}

/// <summary><see cref="Seq"/> is the relay's monotonic cursor; <see cref="IsMine"/> is true for a message sent from ANY of the caller's own devices.</summary>
public sealed record PlainChatMessage(long Seq, Guid Id, Guid SenderDeviceId, string SenderName, string Body, DateTimeOffset CreatedAtUtc, bool IsMine,
    Guid? AttachmentId = null, string? AttachmentName = null, long? AttachmentSize = null)
{
    /// <summary>A file of any type travels with the message (2026-11-23); the relay stores its bytes, the text is "📎 name".</summary>
    public bool HasAttachment => AttachmentId is not null;

    /// <summary>The text the relay leaves in place of a deleted message (2026-11-22). An app that predates deleting just shows it.</summary>
    public const string DeletedBody = "🚫 Zpráva byla smazána";

    public bool IsDeleted => Body == DeletedBody;
}
