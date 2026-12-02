namespace SecureApp.Presentation.Infrastructure;

/// <summary>
/// The notices THIS person starred as important for themselves (2026-11-29, user's own ask: "uživatel si může také označit zprávu podle
/// svého uvážení"). Private to the device — kept in Preferences, never sent to the server; the Admin/Modifier "important" flag on the
/// notice itself is the shared one. Never throws (a broken store just means no stars).
/// </summary>
public static class NoticeStarStore
{
    private const string Key = "notice_stars";

    public static HashSet<Guid> Load()
    {
        var result = new HashSet<Guid>();
        try
        {
            foreach (var part in Preferences.Default.Get(Key, string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries))
                if (Guid.TryParse(part, out var id)) result.Add(id);
        }
        catch
        {
            // A broken preference store means no stars, not a broken screen.
        }
        return result;
    }

    /// <summary>Flips the star of <paramref name="id"/>; returns whether it is starred now.</summary>
    public static bool Toggle(Guid id)
    {
        var stars = Load();
        var starred = stars.Add(id);
        if (!starred) stars.Remove(id);
        Save(stars);
        return starred;
    }

    /// <summary>Forgets stars of notices that no longer exist, so the list does not grow forever.</summary>
    public static void Prune(IEnumerable<Guid> existingIds)
    {
        var existing = existingIds.ToHashSet();
        var stars = Load();
        if (stars.RemoveWhere(id => !existing.Contains(id)) > 0)
            Save(stars);
    }

    private static void Save(HashSet<Guid> stars)
    {
        try
        {
            Preferences.Default.Set(Key, string.Join(',', stars));
        }
        catch
        {
            // Not being able to remember a star is not worth an error dialog.
        }
    }
}
