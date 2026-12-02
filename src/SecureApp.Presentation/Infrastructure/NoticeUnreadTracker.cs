using SecureApp.Domain.Interfaces.Services;

namespace SecureApp.Presentation.Infrastructure;

/// <summary>
/// "Má Oznámení něco, co jsem ještě neotevřel?" (2026-11-30, user's own ask: the button on Nástěnka is highlighted while there is something
/// unopened). A notice is unread while it is current (not expired) and was created or edited after the moment this device last OPENED the
/// Oznámení screen. That moment is a server timestamp (the newest <see cref="Notice.UpdatedAtUtc"/> seen), so a phone clock that is off cannot
/// hide or invent notices. A device that never opened the screen counts what came in during the last <see cref="RecentDays"/> days.
/// The last downloaded archive is cached for a minute so reopening Nástěnka does not hit the server every time. Never throws.
/// </summary>
public static class NoticeUnreadTracker
{
    /// <summary>How far back "Nové" looks, and how far back a never-opened device counts.</summary>
    public const int RecentDays = 7;

    private const string SeenKey = "notices_seen_utc";
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(60);

    private static IReadOnlyList<Notice> _cache = [];
    private static DateTimeOffset _cachedAt = DateTimeOffset.MinValue;

    /// <summary>Number of unread current notices; -1 when the server cannot be asked (offline, old relay) so the caller leaves the button as it was.</summary>
    public static async Task<int> GetUnreadCountAsync(INoticeService service, bool force = false)
    {
        try
        {
            if (force || DateTimeOffset.UtcNow - _cachedAt > CacheLifetime)
            {
                var snapshot = await service.GetAsync();
                _cache = snapshot.Notices;
                _cachedAt = DateTimeOffset.UtcNow;
            }
            return CountUnread(_cache);
        }
        catch
        {
            return -1;
        }
    }

    /// <summary>The person has opened the Oznámení screen and seen <paramref name="notices"/> — everything up to the newest of them is read now.</summary>
    public static void MarkSeen(IReadOnlyList<Notice> notices)
    {
        _cache = notices;
        _cachedAt = DateTimeOffset.UtcNow;
        if (notices.Count == 0) return;
        var newest = notices.Max(n => n.UpdatedAtUtc);
        var seen = ReadSeen();
        if (seen is null || newest > seen)
        {
            try { Preferences.Default.Set(SeenKey, newest.UtcTicks); }
            catch { /* worst case the button stays highlighted once more */ }
        }
    }

    private static int CountUnread(IReadOnlyList<Notice> notices)
    {
        var now = DateTimeOffset.UtcNow;
        var seen = ReadSeen() ?? now.AddDays(-RecentDays);
        return notices.Count(n => n.IsReadable && !n.IsExpired(now) && n.UpdatedAtUtc > seen);
    }

    private static DateTimeOffset? ReadSeen()
    {
        try
        {
            var ticks = Preferences.Default.Get(SeenKey, 0L);
            return ticks > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
        }
        catch
        {
            return null;
        }
    }
}
