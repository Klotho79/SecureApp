using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SecureApp.Relay;

/// <summary>
/// Announcements/notice-board half of <see cref="RelayDatabase"/> (2026-12-31 code-quality split,
/// Option A finding #8 — purely organizational, no behavior change): admin system-message
/// announcements (push + per-device acknowledgement) and the Oznámení archive (tabs/folders tree +
/// notices). Everything else stays in the other files.
/// </summary>
public sealed partial class RelayDatabase
{
    // ---- Admin announcements (2026-11-28) ----

    public AnnouncementRecord CreateAnnouncement(string title, string body, int level, TimeSpan? validFor)
    {
        var now = DateTimeOffset.UtcNow;
        var record = new AnnouncementRecord(Guid.NewGuid(), title, body, level, now, validFor is { } v ? now.Add(v) : null);
        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO system_messages (id, title, body, level, created_at_utc, expires_at_utc) VALUES (@id, @title, @body, @level, @created, @expires)",
            ("@id", record.Id.ToString()), ("@title", title), ("@body", body), ("@level", level), ("@created", Format(now)),
            ("@expires", record.ExpiresAtUtc is { } e ? Format(e) : (object)DBNull.Value));
        return record;
    }

    /// <summary>What a device still has to acknowledge: not expired, not yet acknowledged by THIS device, oldest first.</summary>
    public IReadOnlyList<AnnouncementRecord> ListPendingAnnouncements(Guid deviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.id, m.title, m.body, m.level, m.created_at_utc, m.expires_at_utc
            FROM system_messages m
            WHERE (m.expires_at_utc IS NULL OR m.expires_at_utc > @now)
              AND NOT EXISTS (SELECT 1 FROM system_message_acks a WHERE a.message_id = m.id AND a.device_id = @device)
            ORDER BY m.created_at_utc ASC
            LIMIT 20
            """;
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("@device", deviceId.ToString());
        using var reader = command.ExecuteReader();
        var result = new List<AnnouncementRecord>();
        while (reader.Read())
            result.Add(ReadAnnouncement(reader));
        return result;
    }

    /// <summary>Everything still valid (not expired, not withdrawn) with whether THIS device already acknowledged it — the history the Chaty screen lists. Newest first.</summary>
    public IReadOnlyList<(AnnouncementRecord Announcement, bool Acknowledged)> ListAnnouncementHistory(Guid deviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.id, m.title, m.body, m.level, m.created_at_utc, m.expires_at_utc,
                   EXISTS (SELECT 1 FROM system_message_acks a WHERE a.message_id = m.id AND a.device_id = @device)
            FROM system_messages m
            WHERE (m.expires_at_utc IS NULL OR m.expires_at_utc > @now)
            ORDER BY m.created_at_utc DESC
            LIMIT 50
            """;
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("@device", deviceId.ToString());
        using var reader = command.ExecuteReader();
        var result = new List<(AnnouncementRecord, bool)>();
        while (reader.Read())
            result.Add((ReadAnnouncement(reader), reader.GetInt32(6) != 0));
        return result;
    }

    public bool AcknowledgeAnnouncement(Guid id, Guid deviceId)
    {
        using var connection = OpenConnection();
        using var exists = connection.CreateCommand();
        exists.CommandText = "SELECT 1 FROM system_messages WHERE id = @id";
        exists.Parameters.AddWithValue("@id", id.ToString());
        if (exists.ExecuteScalar() is null) return false;
        Execute(connection,
            "INSERT OR IGNORE INTO system_message_acks (message_id, device_id, acked_at_utc) VALUES (@id, @device, @now)",
            ("@id", id.ToString()), ("@device", deviceId.ToString()), ("@now", Format(DateTimeOffset.UtcNow)));
        return true;
    }

    public IReadOnlyList<AdminAnnouncementRecord> ListAnnouncementsForAdmin()
    {
        using var connection = OpenConnection();
        int deviceCount;
        using (var count = connection.CreateCommand())
        {
            count.CommandText = "SELECT COUNT(*) FROM devices";
            deviceCount = Convert.ToInt32(count.ExecuteScalar());
        }
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.id, m.title, m.body, m.level, m.created_at_utc, m.expires_at_utc,
                   (SELECT COUNT(*) FROM system_message_acks a WHERE a.message_id = m.id AND a.device_id IN (SELECT id FROM devices))
            FROM system_messages m
            ORDER BY m.created_at_utc DESC
            LIMIT 50
            """;
        using var reader = command.ExecuteReader();
        var result = new List<AdminAnnouncementRecord>();
        while (reader.Read())
        {
            var a = ReadAnnouncement(reader);
            result.Add(new AdminAnnouncementRecord(a.Id, a.Title, a.Body, a.Level, a.CreatedAtUtc, a.ExpiresAtUtc, reader.GetInt32(6), deviceCount));
        }
        return result;
    }

    public bool DeleteAnnouncement(Guid id)
    {
        using var connection = OpenConnection();
        Execute(connection, "DELETE FROM system_message_acks WHERE message_id = @id", ("@id", id.ToString()));
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM system_messages WHERE id = @id";
        command.Parameters.AddWithValue("@id", id.ToString());
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Every registered device — the push after a new announcement goes to all of them.</summary>
    public IReadOnlyList<Guid> ListAllDeviceIds()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM devices";
        using var reader = command.ExecuteReader();
        var result = new List<Guid>();
        while (reader.Read())
            if (Guid.TryParse(reader.GetString(0), out var id)) result.Add(id);
        return result;
    }

    // ---- Oznámení archive (2026-11-29): tabs/folders tree + notices ----

    /// <summary>Tabs → folders → sub-folders: a section may sit at most this deep (1 = a tab).</summary>
    public const int MaxNoticeSectionDepth = 3;

    public IReadOnlyList<NoticeSectionRecord> ListNoticeSections()
    {
        using var connection = OpenConnection();
        return ReadNoticeSections(connection);
    }

    private static List<NoticeSectionRecord> ReadNoticeSections(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, parent_id, name, sort_order FROM notice_sections ORDER BY sort_order, name";
        using var reader = command.ExecuteReader();
        var result = new List<NoticeSectionRecord>();
        while (reader.Read())
            result.Add(new NoticeSectionRecord(Guid.Parse(reader.GetString(0)),
                reader.IsDBNull(1) ? null : Guid.Parse(reader.GetString(1)), reader.GetString(2), reader.GetInt32(3)));
        return result;
    }

    /// <summary>1 for a tab, 2 for a folder in it, … — 0 when the section does not exist (or the chain is broken).</summary>
    private static int NoticeSectionDepth(IReadOnlyList<NoticeSectionRecord> all, Guid id)
    {
        var depth = 0;
        Guid? current = id;
        while (current is { } c && depth <= MaxNoticeSectionDepth + 1)
        {
            var section = all.FirstOrDefault(s => s.Id == c);
            if (section is null) return 0;
            depth++;
            current = section.ParentId;
        }
        return depth;
    }

    /// <summary>How many levels the subtree under (and including) <paramref name="id"/> spans.</summary>
    private static int NoticeSubtreeHeight(IReadOnlyList<NoticeSectionRecord> all, Guid id)
    {
        var children = all.Where(s => s.ParentId == id).Select(s => s.Id).ToList();
        return 1 + (children.Count == 0 ? 0 : children.Max(c => NoticeSubtreeHeight(all, c)));
    }

    /// <summary>Creates a tab (<paramref name="parentId"/> null) or a folder; null when the parent does not exist or the tree would get deeper than <see cref="MaxNoticeSectionDepth"/>.</summary>
    public NoticeSectionRecord? CreateNoticeSection(Guid? parentId, string name)
    {
        using var connection = OpenConnection();
        var all = ReadNoticeSections(connection);
        if (parentId is { } p)
        {
            var parentDepth = NoticeSectionDepth(all, p);
            if (parentDepth == 0 || parentDepth >= MaxNoticeSectionDepth) return null;
        }
        var order = all.Where(s => s.ParentId == parentId).Select(s => s.SortOrder).DefaultIfEmpty(-1).Max() + 1;
        var record = new NoticeSectionRecord(Guid.NewGuid(), parentId, name, order);
        Execute(connection,
            "INSERT INTO notice_sections (id, parent_id, name, sort_order, created_at_utc) VALUES (@id, @parent, @name, @order, @now)",
            ("@id", record.Id.ToString()), ("@parent", parentId is { } pid ? pid.ToString() : (object)DBNull.Value), ("@name", name), ("@order", order), ("@now", Format(DateTimeOffset.UtcNow)));
        return record;
    }

    public bool RenameNoticeSection(Guid id, string name)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE notice_sections SET name = @name WHERE id = @id";
        command.Parameters.AddWithValue("@name", name);
        command.Parameters.AddWithValue("@id", id.ToString());
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Moves a section (with everything under it) to another parent, at the end of its siblings. False when it or the target does not exist, the target lies inside the section itself, or the tree would get too deep.</summary>
    public bool MoveNoticeSection(Guid id, Guid? newParentId)
    {
        using var connection = OpenConnection();
        var all = ReadNoticeSections(connection);
        if (all.All(s => s.Id != id)) return false;
        if (newParentId is { } target)
        {
            // The target must exist and must not be the section itself or anything below it.
            Guid? walk = target;
            var guard = 0;
            while (walk is { } w && guard++ < 16)
            {
                if (w == id) return false;
                walk = all.FirstOrDefault(s => s.Id == w)?.ParentId;
            }
            var targetDepth = NoticeSectionDepth(all, target);
            if (targetDepth == 0 || targetDepth + NoticeSubtreeHeight(all, id) > MaxNoticeSectionDepth) return false;
        }
        else if (NoticeSubtreeHeight(all, id) > MaxNoticeSectionDepth)
        {
            return false;
        }
        var order = all.Where(s => s.ParentId == newParentId && s.Id != id).Select(s => s.SortOrder).DefaultIfEmpty(-1).Max() + 1;
        Execute(connection, "UPDATE notice_sections SET parent_id = @parent, sort_order = @order WHERE id = @id",
            ("@parent", newParentId is { } np ? np.ToString() : (object)DBNull.Value), ("@order", order), ("@id", id.ToString()));
        return true;
    }

    /// <summary>Swaps a section with its previous (<paramref name="up"/>) or next sibling; the siblings' order numbers are rewritten 0..n-1.</summary>
    public bool ReorderNoticeSection(Guid id, bool up)
    {
        using var connection = OpenConnection();
        var all = ReadNoticeSections(connection);
        var me = all.FirstOrDefault(s => s.Id == id);
        if (me is null) return false;
        var siblings = all.Where(s => s.ParentId == me.ParentId).ToList(); // already sorted by sort_order, name
        var index = siblings.FindIndex(s => s.Id == id);
        var swapWith = up ? index - 1 : index + 1;
        if (swapWith < 0 || swapWith >= siblings.Count) return true; // already at the edge
        (siblings[index], siblings[swapWith]) = (siblings[swapWith], siblings[index]);
        for (var i = 0; i < siblings.Count; i++)
            Execute(connection, "UPDATE notice_sections SET sort_order = @order WHERE id = @id", ("@order", i), ("@id", siblings[i].Id.ToString()));
        return true;
    }

    /// <summary>Deletes a section; its folders and notices move up to ITS parent (a tab's contents become "Nezařazené"), nothing is lost.</summary>
    public bool DeleteNoticeSection(Guid id)
    {
        using var connection = OpenConnection();
        var all = ReadNoticeSections(connection);
        var me = all.FirstOrDefault(s => s.Id == id);
        if (me is null) return false;
        var parent = me.ParentId is { } p ? (object)p.ToString() : DBNull.Value;
        Execute(connection, "UPDATE notice_sections SET parent_id = @parent WHERE parent_id = @id", ("@parent", parent), ("@id", id.ToString()));
        Execute(connection, "UPDATE notices SET section_id = @parent WHERE section_id = @id", ("@parent", parent), ("@id", id.ToString()));
        Execute(connection, "DELETE FROM notice_sections WHERE id = @id", ("@id", id.ToString()));
        return true;
    }

    public bool NoticeSectionExists(Guid id) => NoticeSectionDepth(ListNoticeSections(), id) > 0;

    /// <summary>Newest first, expired ones included (they stay findable). The author's name is resolved against the current directory.</summary>
    public IReadOnlyList<NoticeRecord> ListNotices(int limit)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT n.id, n.section_id, n.content_blob, n.important, n.created_at_utc, n.updated_at_utc, n.expires_at_utc, n.author_device_id,
                   COALESCE(e.display_name, d.display_name, 'Neznámý') AS author_name
            FROM notices n
            LEFT JOIN directory_entries e ON e.device_id = n.author_device_id
            LEFT JOIN devices           d ON d.id        = n.author_device_id
            ORDER BY n.created_at_utc DESC
            LIMIT @limit
            """;
        command.Parameters.AddWithValue("@limit", limit);
        using var reader = command.ExecuteReader();
        var result = new List<NoticeRecord>();
        while (reader.Read())
            result.Add(new NoticeRecord(Guid.Parse(reader.GetString(0)),
                reader.IsDBNull(1) ? null : Guid.Parse(reader.GetString(1)),
                reader.GetString(2), reader.GetInt32(3) != 0,
                DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture),
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture),
                reader.IsDBNull(6) ? null : DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture),
                Guid.Parse(reader.GetString(7)), reader.GetString(8)));
        return result;
    }

    public Guid CreateNotice(Guid? sectionId, string contentBlob, bool important, DateTimeOffset? expiresAtUtc, Guid authorDeviceId)
    {
        var id = Guid.NewGuid();
        var now = Format(DateTimeOffset.UtcNow);
        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO notices (id, section_id, content_blob, important, created_at_utc, updated_at_utc, expires_at_utc, author_device_id) VALUES (@id, @section, @blob, @important, @now, @now, @expires, @author)",
            ("@id", id.ToString()), ("@section", sectionId is { } s ? s.ToString() : (object)DBNull.Value), ("@blob", contentBlob), ("@important", important ? 1 : 0),
            ("@now", now), ("@expires", expiresAtUtc is { } e ? Format(e) : (object)DBNull.Value), ("@author", authorDeviceId.ToString()));
        return id;
    }

    /// <summary>Rewrites a notice (text, folder, important flag, validity); the id, author and creation time stay.</summary>
    public bool UpdateNotice(Guid id, Guid? sectionId, string contentBlob, bool important, DateTimeOffset? expiresAtUtc)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE notices SET section_id = @section, content_blob = @blob, important = @important, expires_at_utc = @expires, updated_at_utc = @now WHERE id = @id";
        command.Parameters.AddWithValue("@section", sectionId is { } s ? s.ToString() : (object)DBNull.Value);
        command.Parameters.AddWithValue("@blob", contentBlob);
        command.Parameters.AddWithValue("@important", important ? 1 : 0);
        command.Parameters.AddWithValue("@expires", expiresAtUtc is { } e ? Format(e) : (object)DBNull.Value);
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("@id", id.ToString());
        return command.ExecuteNonQuery() > 0;
    }

    public bool DeleteNotice(Guid id)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM notices WHERE id = @id";
        command.Parameters.AddWithValue("@id", id.ToString());
        return command.ExecuteNonQuery() > 0;
    }

    private static AnnouncementRecord ReadAnnouncement(SqliteDataReader reader) =>
        new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), reader.GetInt32(3),
            DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture),
            reader.IsDBNull(5) ? null : DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture));
}
