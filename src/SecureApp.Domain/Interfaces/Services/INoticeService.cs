namespace SecureApp.Domain.Interfaces.Services;

/// <summary>
/// The Oznámení archive, opened from Nástěnka (2026-11-29, user's own ask; moved from Chaty 2026-11-30): notices everybody can look back at and mark as important for themselves,
/// sorted into tabs and folders that an Admin or Modifier creates, names and rearranges. Not the full-screen admin message
/// (<see cref="IAnnouncementService"/>) — this is the findable archive: "výpadek léku", "nový pracovní postup".
/// Everyone reads; creating/changing/deleting notices and the tree is Admin/Modifier only (the relay enforces it too).
/// The text is encrypted client-side with the shared community key, exactly like the board (<see cref="ICommunityBoardService"/>).
/// </summary>
public interface INoticeService
{
    /// <summary>The whole archive — the tab/folder tree and every notice (expired ones included, so they stay findable). Throws a readable error when the server is too old or unreachable.</summary>
    Task<NoticeSnapshot> GetAsync(CancellationToken ct = default);

    /// <summary>A new tab (<paramref name="parentId"/> null) or a folder inside one (at most 3 levels).</summary>
    Task<NoticeSection> CreateSectionAsync(Guid? parentId, string name, CancellationToken ct = default);

    Task RenameSectionAsync(Guid id, string name, CancellationToken ct = default);

    /// <summary>Moves a tab/folder (with everything in it) under another one, or to the top level when <paramref name="newParentId"/> is null.</summary>
    Task MoveSectionAsync(Guid id, Guid? newParentId, CancellationToken ct = default);

    /// <summary>Swaps the tab/folder with its previous (<paramref name="up"/>) or next sibling.</summary>
    Task ReorderSectionAsync(Guid id, bool up, CancellationToken ct = default);

    /// <summary>Deletes a tab/folder; what was in it moves up one level (to "Nezařazené" from a tab) — nothing is lost.</summary>
    Task DeleteSectionAsync(Guid id, CancellationToken ct = default);

    /// <summary>Publishes a notice. <paramref name="expiresAtUtc"/> is the end of its validity (null = it never goes out of date); an expired notice stays findable.</summary>
    Task CreateNoticeAsync(Guid? sectionId, string title, string body, bool important, DateTimeOffset? expiresAtUtc, CancellationToken ct = default);

    /// <summary>Rewrites a notice. <paramref name="expiresAtUtc"/> is the absolute end of validity (null = never).</summary>
    Task UpdateNoticeAsync(Guid id, Guid? sectionId, string title, string body, bool important, DateTimeOffset? expiresAtUtc, CancellationToken ct = default);

    Task DeleteNoticeAsync(Guid id, CancellationToken ct = default);
}

/// <summary>A tab (no parent) or a folder in one. Siblings are ordered by <see cref="SortOrder"/>.</summary>
public sealed record NoticeSection(Guid Id, Guid? ParentId, string Name, int SortOrder);

/// <summary>One notice. <see cref="Important"/> is the Admin/Modifier flag (everyone sees it highlighted); <see cref="IsReadable"/> is false when the text could not be decrypted (no/stale shared key).</summary>
public sealed record Notice(
    Guid Id,
    Guid? SectionId,
    string Title,
    string Body,
    bool Important,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? ExpiresAtUtc,
    string AuthorName,
    bool IsReadable)
{
    /// <summary>Past its validity — no longer current, but still in the archive.</summary>
    public bool IsExpired(DateTimeOffset now) => ExpiresAtUtc is { } e && e <= now;
}

public sealed record NoticeSnapshot(IReadOnlyList<NoticeSection> Sections, IReadOnlyList<Notice> Notices);
