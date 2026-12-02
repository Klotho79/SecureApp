using SecureApp.Domain.ValueObjects;

namespace SecureApp.Presentation.ViewModels;

/// <summary>One row of an unencrypted chat in the Chaty list (2026-11-21).</summary>
public sealed record PlainChatListItem(Guid Id, string Title, string Preview, string TimeText, string Initials, bool IsGroup, bool IsUnread = false, DateTimeOffset? LastAtUtc = null,
    IReadOnlyList<Guid>? OtherDeviceIds = null)
{
    /// <summary>True when the relay named the other side's devices and <paramref name="relayDeviceId"/> is one of them — the reliable "same person" test (2026-11-28).</summary>
    public bool HasOtherDevice(Guid relayDeviceId) => relayDeviceId != Guid.Empty && OtherDeviceIds?.Contains(relayDeviceId) == true;

    /// <summary>The relay told us the other side's devices, so the name is not needed to recognise them.</summary>
    public bool KnowsOtherDevices => OtherDeviceIds is { Count: > 0 };

    public static PlainChatListItem From(PlainChatSummary chat)
    {
        var preview = chat.LastMessageText is null
            ? "Zatím žádné zprávy"
            : chat.IsGroup && chat.LastMessageSenderName is { Length: > 0 } sender ? $"{sender}: {chat.LastMessageText}" : chat.LastMessageText;
        // Unread = the newest message is somebody else's and is past what this device has read (see PlainChatReadState).
        var unread = !chat.LastMessageIsMine && chat.LastSeq > Notifications.PlainChatReadState.GetRead(chat.Id);
        return new PlainChatListItem(chat.Id, chat.DisplayTitle, preview, FormatTime(chat.LastMessageAtUtc), InitialsOf(chat.DisplayTitle), chat.IsGroup, unread, chat.LastMessageAtUtc, chat.OtherDeviceIds);
    }

    /// <summary>Today as HH:mm, otherwise d.M. — the same compact form a messenger list uses.</summary>
    public static string FormatTime(DateTimeOffset? utc)
    {
        if (utc is not { } value) return string.Empty;
        var local = value.ToLocalTime();
        return local.Date == DateTime.Now.Date ? local.ToString("HH:mm") : local.ToString("d.M.");
    }

    public static string InitialsOf(string name)
    {
        var parts = name.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => "?",
            1 => parts[0][..1].ToUpperInvariant(),
            _ => (parts[0][..1] + parts[1][..1]).ToUpperInvariant(),
        };
    }
}
