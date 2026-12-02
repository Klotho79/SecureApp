using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SecureApp.Relay;

public sealed record DutySlotDto(string Date, string Kind, string? Person, string State);

public sealed record DutyCalendarDto(long Revision, bool Imported, bool CanManage, string? MyName, int PendingCount, List<DutySlotDto> Slots, List<string> People);

public sealed record DutyPersonDto(string Name, string? PairedTo, bool Paired);

public sealed record DutyMemberDto(Guid DeviceId, string DisplayName, string? FormalName);

public sealed record DutyPairingDto(List<DutyPersonDto> People, List<DutyMemberDto> Members);

public sealed record DutyDateRequest(string Date);

public sealed record DutySetRequest(string Date, string? Person);

public sealed record DutyPairRequest(string Name, Guid? DeviceId);

public enum DutyResult { Ok, NotFound, Conflict, NotPaired, Forbidden, Invalid }

/// <summary>
/// Duty roster ("Kalendář služeb"). One row per calendar day: kind open|blocked (weekend/holiday) and state free|pending|confirmed.
/// A member signs up for a free day (pending); the first write wins because the claim is one conditional UPDATE. Admin/Modifier confirm,
/// release and edit anything. Only confirmed names reach the regenerated workbook, so the xlsx never shows a request nobody approved.
/// </summary>
public sealed partial class RelayDatabase
{
    private string DutyTemplatePath => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(LibraryFilesDirectory)) ?? AppContext.BaseDirectory, "duty", "template.xlsx");

    private void InitializeDuty(SqliteConnection connection)
    {
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS duty_slots (
                slot_date        TEXT PRIMARY KEY NOT NULL,
                kind             TEXT NOT NULL,
                person           TEXT NULL,
                state            TEXT NOT NULL,
                claimed_by_key   TEXT NULL,
                updated_at_utc   TEXT NOT NULL
            )
            """);
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS duty_people (
                name         TEXT PRIMARY KEY NOT NULL,
                member_key   TEXT NULL,
                auto_paired  INTEGER NOT NULL DEFAULT 0
            )
            """);
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS duty_meta (
                key    TEXT PRIMARY KEY NOT NULL,
                value  TEXT NOT NULL
            )
            """);
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS duty_log (
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                at_utc      TEXT NOT NULL,
                slot_date   TEXT NOT NULL,
                before_text TEXT NOT NULL,
                after_text  TEXT NOT NULL,
                changed_by  TEXT NOT NULL
            )
            """);
    }

    public long GetDutyRevision()
    {
        using var connection = OpenConnection();
        return GetDutyRevision(connection);
    }

    private static long GetDutyRevision(SqliteConnection connection)
        => long.TryParse(GetDutyMeta(connection, "revision"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var revision) ? revision : 0;

    private static string? GetDutyMeta(SqliteConnection connection, string key)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM duty_meta WHERE key = @key";
        command.Parameters.AddWithValue("@key", key);
        return command.ExecuteScalar() as string;
    }

    private static void BumpDutyRevision(SqliteConnection connection, SqliteTransaction transaction)
        => Execute(connection, transaction, """
            INSERT INTO duty_meta (key, value) VALUES ('revision', '1')
            ON CONFLICT(key) DO UPDATE SET value = CAST(CAST(value AS INTEGER) + 1 AS TEXT)
            """);

    private static int NonQuery(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        return command.ExecuteNonQuery();
    }

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static void LogDuty(SqliteConnection connection, SqliteTransaction transaction, DateOnly date, string before, string after, string changedBy)
        => Execute(connection, transaction,
            "INSERT INTO duty_log (at_utc, slot_date, before_text, after_text, changed_by) VALUES (@at, @d, @b, @a, @by)",
            ("@at", Format(DateTimeOffset.UtcNow)), ("@d", Iso(date)), ("@b", before), ("@a", after), ("@by", changedBy));

    private static string? PersonForKey(SqliteConnection connection, SqliteTransaction? transaction, string key)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT name FROM duty_people WHERE member_key = @k LIMIT 1";
        command.Parameters.AddWithValue("@k", key);
        return command.ExecuteScalar() as string;
    }

    public DutyCalendarDto GetDutyCalendar(Guid deviceId, bool canManage)
    {
        var key = GetMemberKey(deviceId);
        using var connection = OpenConnection();
        var myName = PersonForKey(connection, null, key);
        if (myName is null)
        {
            // A member who joined after the import is matched on first look; nothing else would ever pair them.
            AutoPairDuty(connection);
            myName = PersonForKey(connection, null, key);
        }

        var slots = new List<DutySlotDto>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT slot_date, kind, person, state FROM duty_slots ORDER BY slot_date";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                slots.Add(new DutySlotDto(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3)));
        }

        var people = new List<string>();
        if (canManage)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT name FROM duty_people ORDER BY name COLLATE NOCASE";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                people.Add(reader.GetString(0));
        }

        return new DutyCalendarDto(GetDutyRevision(connection), GetDutyMeta(connection, "imported_at") is not null, canManage, myName,
            slots.Count(s => s.State == "pending"), slots, people);
    }

    public DutyResult ClaimDuty(Guid deviceId, DateOnly date, bool manager)
    {
        var key = GetMemberKey(deviceId);
        var actor = GetDeviceDisplayName(deviceId);
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        var person = PersonForKey(connection, transaction, key);
        if (person is null)
        {
            AutoPairDuty(connection, transaction);
            person = PersonForKey(connection, transaction, key);
        }
        if (person is null)
            return DutyResult.NotPaired;

        // One conditional UPDATE is the whole race: whoever's statement runs first changes the row, the second finds it no longer free.
        var changed = NonQuery(connection, transaction,
            "UPDATE duty_slots SET person = @p, state = @s, claimed_by_key = @k, updated_at_utc = @now WHERE slot_date = @d AND kind = 'open' AND state = 'free'",
            ("@p", person), ("@s", manager ? "confirmed" : "pending"), ("@k", key), ("@now", Format(DateTimeOffset.UtcNow)), ("@d", Iso(date)));
        if (changed == 0)
        {
            using var exists = connection.CreateCommand();
            exists.Transaction = transaction;
            exists.CommandText = "SELECT 1 FROM duty_slots WHERE slot_date = @d";
            exists.Parameters.AddWithValue("@d", Iso(date));
            return exists.ExecuteScalar() is null ? DutyResult.NotFound : DutyResult.Conflict;
        }

        if (manager)
            LogDuty(connection, transaction, date, string.Empty, person, actor);
        BumpDutyRevision(connection, transaction);
        transaction.Commit();
        return DutyResult.Ok;
    }

    public DutyResult ReleaseDuty(Guid deviceId, DateOnly date, bool manager)
    {
        var key = GetMemberKey(deviceId);
        var actor = GetDeviceDisplayName(deviceId);
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        var slot = ReadDutySlot(connection, transaction, date);
        if (slot is null) return DutyResult.NotFound;
        if (slot.Value.State == "free") return DutyResult.Ok;
        if (!manager && !(slot.Value.State == "pending" && slot.Value.ClaimedByKey == key))
            return DutyResult.Forbidden;

        NonQuery(connection, transaction,
            "UPDATE duty_slots SET person = NULL, state = 'free', claimed_by_key = NULL, updated_at_utc = @now WHERE slot_date = @d",
            ("@now", Format(DateTimeOffset.UtcNow)), ("@d", Iso(date)));
        if (slot.Value.State == "confirmed")
            LogDuty(connection, transaction, date, slot.Value.Person ?? string.Empty, string.Empty, actor);
        BumpDutyRevision(connection, transaction);
        transaction.Commit();
        return DutyResult.Ok;
    }

    public DutyResult ConfirmDuty(Guid managerDeviceId, DateOnly date)
    {
        var actor = GetDeviceDisplayName(managerDeviceId);
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        var slot = ReadDutySlot(connection, transaction, date);
        if (slot is null) return DutyResult.NotFound;
        if (slot.Value.State == "confirmed") return DutyResult.Ok;
        if (slot.Value.State != "pending") return DutyResult.Conflict;

        NonQuery(connection, transaction, "UPDATE duty_slots SET state = 'confirmed', updated_at_utc = @now WHERE slot_date = @d AND state = 'pending'",
            ("@now", Format(DateTimeOffset.UtcNow)), ("@d", Iso(date)));
        LogDuty(connection, transaction, date, string.Empty, slot.Value.Person ?? string.Empty, actor);
        BumpDutyRevision(connection, transaction);
        transaction.Commit();
        return DutyResult.Ok;
    }

    /// <summary>Admin/Modifier put any listed name on any day (a weekend or holiday included), or clear it with a null/empty person.</summary>
    public DutyResult SetDuty(Guid managerDeviceId, DateOnly date, string? person)
    {
        var actor = GetDeviceDisplayName(managerDeviceId);
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        var slot = ReadDutySlot(connection, transaction, date);
        if (slot is null) return DutyResult.NotFound;
        var before = slot.Value.State == "confirmed" ? slot.Value.Person ?? string.Empty : string.Empty;

        if (string.IsNullOrWhiteSpace(person))
        {
            NonQuery(connection, transaction,
                "UPDATE duty_slots SET person = NULL, state = 'free', claimed_by_key = NULL, updated_at_utc = @now WHERE slot_date = @d",
                ("@now", Format(DateTimeOffset.UtcNow)), ("@d", Iso(date)));
            if (before.Length > 0)
                LogDuty(connection, transaction, date, before, string.Empty, actor);
        }
        else
        {
            using var lookup = connection.CreateCommand();
            lookup.Transaction = transaction;
            lookup.CommandText = "SELECT name, member_key FROM duty_people WHERE name = @p";
            lookup.Parameters.AddWithValue("@p", person);
            string? name = null, memberKey = null;
            using (var reader = lookup.ExecuteReader())
                if (reader.Read())
                {
                    name = reader.GetString(0);
                    memberKey = reader.IsDBNull(1) ? null : reader.GetString(1);
                }
            if (name is null) return DutyResult.Invalid;

            NonQuery(connection, transaction,
                "UPDATE duty_slots SET person = @p, state = 'confirmed', claimed_by_key = @k, updated_at_utc = @now WHERE slot_date = @d",
                ("@p", name), ("@k", (object?)memberKey ?? DBNull.Value), ("@now", Format(DateTimeOffset.UtcNow)), ("@d", Iso(date)));
            if (before != name)
                LogDuty(connection, transaction, date, before, name, actor);
        }

        BumpDutyRevision(connection, transaction);
        transaction.Commit();
        return DutyResult.Ok;
    }

    private static (string State, string? Person, string? ClaimedByKey)? ReadDutySlot(SqliteConnection connection, SqliteTransaction transaction, DateOnly date)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT state, person, claimed_by_key FROM duty_slots WHERE slot_date = @d";
        command.Parameters.AddWithValue("@d", Iso(date));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2));
    }

    /// <summary>Replaces the calendar with the workbook's content (first import, or "Znovu importovat" after the admin edited the file in Excel). Pairings of unchanged names and still-open requests survive.</summary>
    public void ImportDuty(byte[] xlsx, DutyParsedWorkbook parsed, string changedBy)
    {
        var templatePath = DutyTemplatePath;
        Directory.CreateDirectory(Path.GetDirectoryName(templatePath)!);
        var temp = templatePath + ".uploading";
        File.WriteAllBytes(temp, xlsx);
        File.Move(temp, templatePath, overwrite: true);

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        var existing = new Dictionary<string, (string State, string? Person, string? ClaimedByKey)>(StringComparer.Ordinal);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT slot_date, state, person, claimed_by_key FROM duty_slots";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                existing[reader.GetString(0)] = (reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3));
        }
        var hadCalendar = existing.Count > 0;
        var now = Format(DateTimeOffset.UtcNow);

        NonQuery(connection, transaction, "DELETE FROM duty_slots");
        foreach (var slot in parsed.Slots)
        {
            var iso = Iso(slot.Date);
            existing.TryGetValue(iso, out var old);
            var oldConfirmed = old.State == "confirmed" ? old.Person ?? string.Empty : string.Empty;

            string state = "free";
            string? person = null, claimedBy = null;
            if (!string.IsNullOrEmpty(slot.Person))
            {
                state = "confirmed";
                person = slot.Person;
                if (hadCalendar && oldConfirmed != slot.Person)
                    LogDuty(connection, transaction, slot.Date, oldConfirmed, slot.Person, changedBy);
            }
            else
            {
                if (hadCalendar && oldConfirmed.Length > 0)
                    LogDuty(connection, transaction, slot.Date, oldConfirmed, string.Empty, changedBy);
                if (old.State == "pending" && !slot.Blocked)
                {
                    state = "pending";
                    person = old.Person;
                    claimedBy = old.ClaimedByKey;
                }
            }

            NonQuery(connection, transaction,
                "INSERT INTO duty_slots (slot_date, kind, person, state, claimed_by_key, updated_at_utc) VALUES (@d, @kind, @p, @s, @k, @now)",
                ("@d", iso), ("@kind", slot.Blocked ? "blocked" : "open"), ("@p", (object?)person ?? DBNull.Value), ("@s", state),
                ("@k", (object?)claimedBy ?? DBNull.Value), ("@now", now));
        }

        var pairings = new Dictionary<string, (string? Key, int Auto)>(StringComparer.Ordinal);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT name, member_key, auto_paired FROM duty_people";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                pairings[reader.GetString(0)] = (reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetInt32(2));
        }
        NonQuery(connection, transaction, "DELETE FROM duty_people");
        foreach (var name in parsed.People)
        {
            pairings.TryGetValue(name, out var pairing);
            NonQuery(connection, transaction, "INSERT INTO duty_people (name, member_key, auto_paired) VALUES (@n, @k, @a)",
                ("@n", name), ("@k", (object?)pairing.Key ?? DBNull.Value), ("@a", pairing.Auto));
        }

        Execute(connection, transaction, "INSERT INTO duty_meta (key, value) VALUES ('imported_at', @v) ON CONFLICT(key) DO UPDATE SET value = @v", ("@v", now));
        Execute(connection, transaction, "INSERT INTO duty_meta (key, value) VALUES ('year', @v) ON CONFLICT(key) DO UPDATE SET value = @v",
            ("@v", parsed.Year.ToString(CultureInfo.InvariantCulture)));
        BumpDutyRevision(connection, transaction);
        AutoPairDuty(connection, transaction);
        transaction.Commit();
    }

    /// <summary>The regenerated workbook, or null before the first import.</summary>
    public (byte[] Content, long Revision)? GetDutyWorkbook()
    {
        if (!File.Exists(DutyTemplatePath)) return null;

        using var connection = OpenConnection();
        var revision = GetDutyRevision(connection);
        var slots = new List<DutyRenderSlot>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT slot_date, kind, person, state FROM duty_slots ORDER BY slot_date";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                slots.Add(new DutyRenderSlot(DateOnly.ParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture), reader.GetString(1) == "blocked",
                    reader.GetString(3) == "confirmed" && !reader.IsDBNull(2) ? reader.GetString(2) : null));
        }

        var log = new List<DutyLogRow>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT at_utc, slot_date, before_text, after_text, changed_by FROM (SELECT * FROM duty_log ORDER BY id DESC LIMIT 5000) ORDER BY id";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var date = DateOnly.ParseExact(reader.GetString(1), "yyyy-MM-dd", CultureInfo.InvariantCulture);
                log.Add(new DutyLogRow(DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture), date, DutyWorkbook.SpecialtyFor(date),
                    reader.GetString(2), reader.GetString(3), reader.GetString(4)));
            }
        }

        return (DutyWorkbook.Generate(File.ReadAllBytes(DutyTemplatePath), slots, log), revision);
    }

    public DutyPairingDto GetDutyPairing()
    {
        var members = GetDutyMembers();
        using var connection = OpenConnection();
        var keyToName = members.ToDictionary(m => m.Key, m => m.Member.DisplayName);

        var people = new List<DutyPersonDto>();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name, member_key FROM duty_people ORDER BY name COLLATE NOCASE";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var key = reader.IsDBNull(1) ? null : reader.GetString(1);
            people.Add(new DutyPersonDto(reader.GetString(0), key is not null && keyToName.TryGetValue(key, out var display) ? display : key is null ? null : "(neznámé zařízení)", key is not null));
        }
        return new DutyPairingDto(people, members.Select(m => m.Member).OrderBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList());
    }

    public DutyResult PairDuty(string name, Guid? deviceId)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        using (var exists = connection.CreateCommand())
        {
            exists.Transaction = transaction;
            exists.CommandText = "SELECT 1 FROM duty_people WHERE name = @n";
            exists.Parameters.AddWithValue("@n", name);
            if (exists.ExecuteScalar() is null) return DutyResult.NotFound;
        }

        if (deviceId is null)
        {
            NonQuery(connection, transaction, "UPDATE duty_people SET member_key = NULL, auto_paired = 0 WHERE name = @n", ("@n", name));
        }
        else
        {
            var key = GetMemberEmailInTransaction(connection, transaction, deviceId.Value) ?? $"dev:{deviceId.Value}";
            NonQuery(connection, transaction, "UPDATE duty_people SET member_key = NULL, auto_paired = 0 WHERE member_key = @k AND name <> @n", ("@k", key), ("@n", name));
            NonQuery(connection, transaction, "UPDATE duty_people SET member_key = @k, auto_paired = 0 WHERE name = @n", ("@k", key), ("@n", name));
        }
        transaction.Commit();
        return DutyResult.Ok;
    }

    /// <summary>One entry per person (e-mail identity, else per device), the most recently seen device representing them.</summary>
    private List<(string Key, DutyMemberDto Member)> GetDutyMembers()
    {
        using var connection = OpenConnection();
        var result = new List<(string, DutyMemberDto)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT device_id, display_name, formal_name FROM directory_entries ORDER BY updated_at_utc DESC";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var id = Guid.Parse(reader.GetString(0));
            var key = GetMemberEmail(connection, id) ?? $"dev:{id}";
            if (!seen.Add(key)) continue;
            result.Add((key, new DutyMemberDto(id, reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2))));
        }
        return result;
    }

    /// <summary>
    /// Pairs list names (surnames) with known members by surname. Only an unambiguous match is stored; two members with the same
    /// surname, or none, stay for the admin to pair by hand. Matches the last word of the formal name ("Jméno Příjmení"), or any word
    /// of the display name for a member who gave no formal name.
    /// </summary>
    private void AutoPairDuty(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        var unpaired = new List<string>();
        var usedKeys = new HashSet<string>(StringComparer.Ordinal);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT name, member_key FROM duty_people";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (reader.IsDBNull(1)) unpaired.Add(reader.GetString(0));
                else usedKeys.Add(reader.GetString(1));
            }
        }
        if (unpaired.Count == 0) return;

        var entries = new List<(string Key, string? LastFormal, HashSet<string> DisplayTokens)>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT device_id, display_name, formal_name FROM directory_entries";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var id = Guid.Parse(reader.GetString(0));
                var formal = reader.IsDBNull(2) ? null : DutyTokens(reader.GetString(2)).LastOrDefault();
                entries.Add((GetMemberEmailInTransaction(connection, transaction, id) ?? $"dev:{id}", formal, DutyTokens(reader.GetString(1)).ToHashSet()));
            }
        }

        foreach (var name in unpaired)
        {
            var folded = DutyWorkbook.Fold(name);
            if (folded.Length == 0) continue;
            var candidates = entries
                .Where(e => e.LastFormal is not null ? e.LastFormal == folded : e.DisplayTokens.Contains(folded))
                .Select(e => e.Key).Where(k => !usedKeys.Contains(k)).Distinct().ToList();
            if (candidates.Count != 1) continue;

            NonQuery(connection, transaction, "UPDATE duty_people SET member_key = @k, auto_paired = 1 WHERE name = @n AND member_key IS NULL", ("@k", candidates[0]), ("@n", name));
            usedKeys.Add(candidates[0]);
        }
    }

    private static string? GetMemberEmailInTransaction(SqliteConnection connection, SqliteTransaction? transaction, Guid deviceId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT LOWER(TRIM(COALESCE(
                (SELECT NULLIF(TRIM(a.email), '') FROM activation_requests a WHERE a.assigned_device_id = @id AND a.status = 'Approved' ORDER BY a.created_at_utc DESC LIMIT 1),
                (SELECT NULLIF(TRIM(sc.email), '') FROM directory_entries e JOIN shared_contacts sc ON sc.id = e.arim_contact_id WHERE e.device_id = @id))))
            """;
        command.Parameters.AddWithValue("@id", deviceId.ToString());
        return command.ExecuteScalar() as string;
    }

    private static IEnumerable<string> DutyTokens(string value)
        => value.Split([' ', '-', ',', '.', '(', ')'], StringSplitOptions.RemoveEmptyEntries).Select(DutyWorkbook.Fold).Where(t => t.Length > 0);
}
