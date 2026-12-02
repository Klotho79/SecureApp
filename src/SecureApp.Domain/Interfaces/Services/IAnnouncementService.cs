namespace SecureApp.Domain.Interfaces.Services;

/// <summary>
/// Admin announcements (2026-11-28, user's own ask: system messages that cannot be ignored like a chat message).
/// One-way: an admin writes a notice, every device shows it in a window over the whole app until the person acknowledges it.
/// </summary>
public interface IAnnouncementService
{
    /// <summary>What this device still has to acknowledge (not expired, not yet acknowledged here), oldest first.</summary>
    Task<IReadOnlyList<Announcement>> GetPendingAsync(CancellationToken ct = default);

    /// <summary>Every announcement still valid, newest first, with whether this device already confirmed it — kept for a history view (unused for now; the Oznámení archive is <see cref="INoticeService"/>).</summary>
    Task<IReadOnlyList<AnnouncementEntry>> GetHistoryAsync(CancellationToken ct = default);

    /// <summary>Marks the announcement as read on this device — it is not offered again.</summary>
    Task AcknowledgeAsync(Guid id, CancellationToken ct = default);

    /// <summary>Admin only: every announcement with how many devices acknowledged it.</summary>
    Task<IReadOnlyList<AdminAnnouncement>> ListAllAsync(CancellationToken ct = default);

    /// <summary>Admin only: publishes an announcement to all devices. <paramref name="validForDays"/> 0 = until it is deleted.</summary>
    Task CreateAsync(string title, string body, AnnouncementLevel level, int validForDays, CancellationToken ct = default);

    /// <summary>Admin only: withdraws an announcement (devices that have not seen it yet never will).</summary>
    Task DeleteAsync(Guid id, CancellationToken ct = default);
}

public enum AnnouncementLevel
{
    Info = 0,
    Important = 1,
    Critical = 2,
}

public sealed record AnnouncementEntry(Guid Id, string Title, string Body, AnnouncementLevel Level, DateTimeOffset CreatedAtUtc, bool Acknowledged);

public sealed record Announcement(Guid Id, string Title, string Body, AnnouncementLevel Level, DateTimeOffset CreatedAtUtc);

public sealed record AdminAnnouncement(Guid Id, string Title, string Body, AnnouncementLevel Level, DateTimeOffset CreatedAtUtc, DateTimeOffset? ExpiresAtUtc, int AckCount, int DeviceCount);
