using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SecureApp.Presentation.ViewModels;

/// <summary>
/// One row of the merged "Chaty" list (2026-11-21, user's own decision: "chaty šifrovaný nešifrovaný sluč pod jedno, po
/// kliknutí na chat jen vyberu který"). A person is ONE row even when there is both an encrypted and an unencrypted chat
/// with them (<see cref="Session"/> + <see cref="Plain"/>); a group is its own row, encrypted
/// (<see cref="EncryptedGroup"/>) or unencrypted (<see cref="Plain"/> with IsGroup) — groups are deliberately not merged
/// by name, two groups with the same members may exist for different topics.
/// </summary>
public sealed partial class ConversationRowItem : ObservableObject
{
    public ConversationRowItem(ChatSessionItem? session, GroupChatListItem? encryptedGroup, PlainChatListItem? plain)
    {
        if (session is null && encryptedGroup is null && plain is null)
            throw new ArgumentException("A conversation row needs at least one chat.");

        Session = session;
        EncryptedGroup = encryptedGroup;
        Plain = plain;

        Title = session?.PeerDisplayName ?? encryptedGroup?.Name ?? plain!.Title;
        Initials = session?.Initials ?? (encryptedGroup is not null ? encryptedGroup.Initials : plain!.Initials);
        ShownName = session?.ShownName ?? Title;

        // The press-and-hold reveal flips the session's name — mirror it so the row follows.
        if (session is not null) session.PropertyChanged += OnSessionChanged;
    }

    public ChatSessionItem? Session { get; }
    public GroupChatListItem? EncryptedGroup { get; }
    public PlainChatListItem? Plain { get; }

    public string Title { get; }
    public string Initials { get; }

    [ObservableProperty]
    public partial string ShownName { get; set; }

    public bool HasEncrypted => Session is not null || EncryptedGroup is not null;
    public bool HasPlain => Plain is not null;
    public bool IsGroup => EncryptedGroup is not null || Plain is { IsGroup: true };
    public bool HasBoth => HasEncrypted && HasPlain;

    /// <summary>🔒 / 🔓 / both — which kinds of chat exist with this person or group.</summary>
    public string KindBadge => (HasEncrypted ? "🔒" : "") + (HasPlain ? "🔓" : "");

    /// <summary>The unencrypted chat has a newer message than this device has read.</summary>
    public bool IsUnread => Plain is { IsUnread: true };

    /// <summary>The unencrypted chat has a real last message; an encrypted chat shows only its state/date.</summary>
    public string Subtitle => Plain is { } plain ? plain.Preview : Session?.LastActivityText ?? "Skupina";

    public string TimeText => Plain?.TimeText ?? string.Empty;

    public string? UnavailableText => Session?.UnavailableText;
    public bool IsUnavailable => Session?.IsUnavailable == true;

    /// <summary>The ⋯ menu offers reset/delete for what lives on this device (encrypted sessions and groups) and members/rename/leave for an unencrypted chat.</summary>
    public bool HasActions => HasEncrypted || HasPlain;

    /// <summary>Newest activity of either kind — the merged list is ordered by it, the unencrypted kind winning on a tie.</summary>
    public DateTimeOffset LastActivityUtc
    {
        get
        {
            var plain = Plain?.LastAtUtc ?? DateTimeOffset.MinValue;
            var enc = Session?.LastActivityUtc ?? EncryptedGroup?.ModifiedUtc ?? DateTimeOffset.MinValue;
            return plain >= enc ? plain : enc;
        }
    }

    /// <summary>True when this row stands for the given person name (nick or formal name), case-insensitively.</summary>
    internal static bool SameName(string? a, string? b)
        => !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
           && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatSessionItem.ShownName) && Session is not null)
            ShownName = Session.ShownName;
    }
}
