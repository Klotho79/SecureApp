using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SecureApp.Relay;

public sealed record DutySlotDto(string Date, string Kind, string? Person, string State, string? Label = null, bool Held = false, string? EndedAt = null, string? LeftOnOpicentrum = null);

/// <summary>FullNames (list name → "Jméno Příjmení" of the paired member) is filled for every device on the robot calendar (2026-12-16: no longer Admin/Modifier-only, so the ordinary duty list shows it too, not just the printed report).</summary>
public sealed record DutyCalendarDto(long Revision, bool Imported, bool CanManage, string? MyName, int PendingCount, List<DutySlotDto> Slots, List<string> People,
    Dictionary<string, string>? FullNames = null);

public sealed record DutyPersonDto(string Name, string? PairedTo, bool Paired);

public sealed record DutyMemberDto(Guid DeviceId, string DisplayName, string? FormalName);

public sealed record DutyPairingDto(List<DutyPersonDto> People, List<DutyMemberDto> Members);

public sealed record DutyDateRequest(string Date, string? Calendar = null);

public sealed record DutySetRequest(string Date, string? Person, string? Calendar = null);

/// <summary>Time is "HH:mm" local time; null/empty clears it.</summary>
public sealed record DutyEndRequest(string Date, string? Time);

public sealed record DutyHeldRequest(string Date, bool Held);

public sealed record DutyPairRequest(string Name, Guid? DeviceId);

public enum DutyResult { Ok, NotFound, Conflict, NotPaired, Forbidden, Invalid }

/// <summary>
/// Duty rosters. Two calendars share the tables, the people list and the pairing: "robot" (Robotická operativa, imported from the xlsx)
/// and "afternoon" (Odpolední směny, no file: its days and blocked days are copied from the robot calendar). One row per calendar day:
/// kind open|blocked (weekend/holiday) and state free|pending|confirmed. A member signs up for a free day (pending); the first write wins
/// because the claim is one conditional UPDATE. Admin/Modifier confirm, release and edit anything. Only confirmed robot names reach the
/// regenerated workbook, so the xlsx never shows a request nobody approved.
/// </summary>
public sealed partial class RelayDatabase
{
    public const string DutyRobot = "robot";
    public const string DutyAfternoon = "afternoon";

    /// <summary>Null/empty means the robot calendar (what every client before the afternoon one sends); anything unknown is null.</summary>
    public static string? NormalizeDutyCalendar(string? calendar)
        => string.IsNullOrWhiteSpace(calendar) || calendar.Equals(DutyRobot, StringComparison.OrdinalIgnoreCase) ? DutyRobot
            : calendar.Equals(DutyAfternoon, StringComparison.OrdinalIgnoreCase) ? DutyAfternoon : null;

    private static string DutyRevisionKey(string calendar) => calendar == DutyRobot ? "revision" : $"revision.{calendar}";

    private string DutyTemplatePath => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(LibraryFilesDirectory)) ?? AppContext.BaseDirectory, "duty", "template.xlsx");

    private void InitializeDuty(SqliteConnection connection)
    {
        if (ColumnExists(connection, "duty_slots", "slot_date") && !ColumnExists(connection, "duty_slots", "calendar"))
        {
            // Pre-afternoon schema had slot_date as the only key; rebuild it with (calendar, slot_date) and carry the robot rows over.
            using var migration = connection.BeginTransaction();
            Execute(connection, migration, "ALTER TABLE duty_slots RENAME TO duty_slots_old");
            Execute(connection, migration, """
                CREATE TABLE duty_slots (
                    calendar         TEXT NOT NULL DEFAULT 'robot',
                    slot_date        TEXT NOT NULL,
                    kind             TEXT NOT NULL,
                    person           TEXT NULL,
                    state            TEXT NOT NULL,
                    claimed_by_key   TEXT NULL,
                    updated_at_utc   TEXT NOT NULL,
                    label            TEXT NULL,
                    PRIMARY KEY (calendar, slot_date)
                )
                """);
            Execute(connection, migration, """
                INSERT INTO duty_slots (calendar, slot_date, kind, person, state, claimed_by_key, updated_at_utc)
                SELECT 'robot', slot_date, kind, person, state, claimed_by_key, updated_at_utc FROM duty_slots_old
                """);
            Execute(connection, migration, "DROP TABLE duty_slots_old");
            migration.Commit();
        }
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS duty_slots (
                calendar         TEXT NOT NULL DEFAULT 'robot',
                slot_date        TEXT NOT NULL,
                kind             TEXT NOT NULL,
                person           TEXT NULL,
                state            TEXT NOT NULL,
                claimed_by_key   TEXT NULL,
                updated_at_utc   TEXT NOT NULL,
                label            TEXT NULL,
                PRIMARY KEY (calendar, slot_date)
            )
            """);
        // Robot calendar only: held = Admin/Modifier marked the operation as really having taken place (feeds the printed report),
        // ended_at = "HH:mm" the person on duty recorded as its end. Both are dropped when the day is freed.
        if (!ColumnExists(connection, "duty_slots", "held"))
            Execute(connection, "ALTER TABLE duty_slots ADD COLUMN held INTEGER NOT NULL DEFAULT 0");
        if (!ColumnExists(connection, "duty_slots", "ended_at"))
            Execute(connection, "ALTER TABLE duty_slots ADD COLUMN ended_at TEXT NULL");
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
        if (!ColumnExists(connection, "duty_log", "calendar"))
            Execute(connection, "ALTER TABLE duty_log ADD COLUMN calendar TEXT NOT NULL DEFAULT 'robot'");
        InitializeDutyOpicentrum(connection);
    }

    public long GetDutyRevision(string calendar = DutyRobot)
    {
        using var connection = OpenConnection();
        return GetDutyRevision(connection, calendar);
    }

    private static long GetDutyRevision(SqliteConnection connection, string calendar)
        => long.TryParse(GetDutyMeta(connection, DutyRevisionKey(calendar)), NumberStyles.Integer, CultureInfo.InvariantCulture, out var revision) ? revision : 0;

    private static string? GetDutyMeta(SqliteConnection connection, string key)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM duty_meta WHERE key = @key";
        command.Parameters.AddWithValue("@key", key);
        return command.ExecuteScalar() as string;
    }

    private static void BumpDutyRevision(SqliteConnection connection, SqliteTransaction transaction, string calendar)
        => Execute(connection, transaction, """
            INSERT INTO duty_meta (key, value) VALUES (@key, '1')
            ON CONFLICT(key) DO UPDATE SET value = CAST(CAST(value AS INTEGER) + 1 AS TEXT)
            """, ("@key", DutyRevisionKey(calendar)));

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

    private static void LogDuty(SqliteConnection connection, SqliteTransaction transaction, string calendar, DateOnly date, string before, string after, string changedBy)
        => Execute(connection, transaction,
            "INSERT INTO duty_log (at_utc, slot_date, before_text, after_text, changed_by, calendar) VALUES (@at, @d, @b, @a, @by, @c)",
            ("@at", Format(DateTimeOffset.UtcNow)), ("@d", Iso(date)), ("@b", before), ("@a", after), ("@by", changedBy), ("@c", calendar));

    /// <summary>
    /// Makes the afternoon calendar cover the same days as the robot one, with the same blocked days (weekends and holidays, holiday names
    /// included). Assignments already made stay; days that left the robot calendar disappear. Returns whether anything changed.
    /// </summary>
    private static bool SyncAfternoonDuty(SqliteConnection connection, SqliteTransaction? transaction)
    {
        var robot = new Dictionary<string, (string Kind, string? Label)>(StringComparer.Ordinal);
        var afternoon = new Dictionary<string, (string Kind, string? Label)>(StringComparer.Ordinal);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT calendar, slot_date, kind, label FROM duty_slots";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var target = reader.GetString(0) == DutyRobot ? robot : afternoon;
                target[reader.GetString(1)] = (reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3));
            }
        }

        var now = Format(DateTimeOffset.UtcNow);
        var changed = false;
        foreach (var (date, day) in robot)
        {
            var weekend = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            var kind = weekend ? "blocked" : day.Kind;
            if (!afternoon.TryGetValue(date, out var existing))
            {
                NonQuery(connection, transaction,
                    "INSERT INTO duty_slots (calendar, slot_date, kind, person, state, claimed_by_key, updated_at_utc, label) VALUES ('afternoon', @d, @kind, NULL, 'free', NULL, @now, @label)",
                    ("@d", date), ("@kind", kind), ("@now", now), ("@label", (object?)day.Label ?? DBNull.Value));
                changed = true;
            }
            else if (existing.Kind != kind || existing.Label != day.Label)
            {
                NonQuery(connection, transaction,
                    "UPDATE duty_slots SET kind = @kind, label = @label, updated_at_utc = @now WHERE calendar = 'afternoon' AND slot_date = @d",
                    ("@d", date), ("@kind", kind), ("@now", now), ("@label", (object?)day.Label ?? DBNull.Value));
                changed = true;
            }
        }
        foreach (var date in afternoon.Keys.Where(d => !robot.ContainsKey(d)).ToList())
        {
            NonQuery(connection, transaction, "DELETE FROM duty_slots WHERE calendar = 'afternoon' AND slot_date = @d", ("@d", date));
            changed = true;
        }
        return changed;
    }

    /// <summary>Runs <see cref="SyncAfternoonDuty"/> when the robot calendar moved on since the last sync (cheap check, so every read can call it).</summary>
    private static void EnsureAfternoonSynced(SqliteConnection connection, SqliteTransaction transaction)
    {
        var robotRevision = GetDutyRevision(connection, DutyRobot).ToString(CultureInfo.InvariantCulture);
        if (GetDutyMeta(connection, "afternoon.syncedRobotRevision") == robotRevision)
            return;
        if (SyncAfternoonDuty(connection, transaction))
            BumpDutyRevision(connection, transaction, DutyAfternoon);
        Execute(connection, transaction, "INSERT INTO duty_meta (key, value) VALUES ('afternoon.syncedRobotRevision', @v) ON CONFLICT(key) DO UPDATE SET value = @v", ("@v", robotRevision));
    }

    private static string? PersonForKey(SqliteConnection connection, SqliteTransaction? transaction, string key)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT name FROM duty_people WHERE member_key = @k LIMIT 1";
        command.Parameters.AddWithValue("@k", key);
        return command.ExecuteScalar() as string;
    }

    public DutyCalendarDto GetDutyCalendar(Guid deviceId, bool canManage, string calendar = DutyRobot)
    {
        var key = GetMemberKey(deviceId);
        using var connection = OpenConnection();
        if (calendar == DutyAfternoon)
        {
            using var sync = connection.BeginTransaction();
            EnsureAfternoonSynced(connection, sync);
            sync.Commit();
        }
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
            command.CommandText = "SELECT slot_date, kind, person, state, label, held, ended_at FROM duty_slots WHERE calendar = @c ORDER BY slot_date";
            command.Parameters.AddWithValue("@c", calendar);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                slots.Add(new DutySlotDto(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetInt32(5) != 0, reader.IsDBNull(6) ? null : reader.GetString(6)));
        }

        var left = LoadLeftInApp(connection, calendar);
        for (var i = 0; i < slots.Count; i++)
            if (slots[i].State == "free" && left.TryGetValue(slots[i].Date, out var name))
                slots[i] = slots[i] with { LeftOnOpicentrum = name };

        var people = new List<string>();
        if (canManage)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT name FROM duty_people ORDER BY name COLLATE NOCASE";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                people.Add(reader.GetString(0));
        }

        Dictionary<string, string>? fullNames = null;
        if (calendar == DutyRobot)
        {
            // An entry already completed from Opicentrum is its own full name; a surname-only one falls back to the paired member's formal name.
            var formalByKey = GetDutyMembers().Where(m => !string.IsNullOrWhiteSpace(m.Member.FormalName))
                .ToDictionary(m => m.Key, m => m.Member.FormalName!.Trim(), StringComparer.Ordinal);
            fullNames = new Dictionary<string, string>(StringComparer.Ordinal);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT name, member_key FROM duty_people";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var listName = reader.GetString(0);
                if (!IsSurnameOnly(listName)) fullNames[listName] = listName.Trim();
                else if (!reader.IsDBNull(1) && formalByKey.TryGetValue(reader.GetString(1), out var formal)) fullNames[listName] = formal;
            }
        }

        return new DutyCalendarDto(GetDutyRevision(connection, calendar), GetDutyMeta(connection, "imported_at") is not null, canManage, myName,
            slots.Count(s => s.State == "pending"), slots, people, fullNames);
    }

    public DutyResult ClaimDuty(Guid deviceId, DateOnly date, bool manager, string calendar = DutyRobot)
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
        // A sign-up needs no approval (user's own ask, 2026-12-17), so a past day stays with Admin/Modifier — it would rewrite history.
        if (!manager && date < DateOnly.FromDateTime(DateTime.UtcNow))
            return DutyResult.Forbidden;

        // One conditional UPDATE is the whole race: whoever's statement runs first changes the row, the second finds it no longer free.
        var changed = NonQuery(connection, transaction,
            "UPDATE duty_slots SET person = @p, state = @s, claimed_by_key = @k, updated_at_utc = @now WHERE calendar = @c AND slot_date = @d AND kind = 'open' AND state = 'free'",
            ("@p", person), ("@s", "confirmed"), ("@k", key), ("@now", Format(DateTimeOffset.UtcNow)), ("@d", Iso(date)), ("@c", calendar));
        if (changed == 0)
        {
            using var exists = connection.CreateCommand();
            exists.Transaction = transaction;
            exists.CommandText = "SELECT 1 FROM duty_slots WHERE calendar = @c AND slot_date = @d";
            exists.Parameters.AddWithValue("@d", Iso(date));
            exists.Parameters.AddWithValue("@c", calendar);
            return exists.ExecuteScalar() is null ? DutyResult.NotFound : DutyResult.Conflict;
        }

        LogDuty(connection, transaction, calendar, date, string.Empty, person, actor);
        BumpDutyRevision(connection, transaction, calendar);
        transaction.Commit();
        return DutyResult.Ok;
    }

    public DutyResult ReleaseDuty(Guid deviceId, DateOnly date, bool manager, string calendar = DutyRobot)
    {
        var key = GetMemberKey(deviceId);
        var actor = GetDeviceDisplayName(deviceId);
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        var slot = ReadDutySlot(connection, transaction, calendar, date);
        if (slot is null) return DutyResult.NotFound;
        if (slot.Value.State == "free") return DutyResult.Ok;
        // Anyone else may only take themselves off: their own request, or their own confirmed day that is still ahead and has no record on it.
        if (!manager && !(slot.Value.State == "pending" && slot.Value.ClaimedByKey == key)
            && !(slot.Value.State == "confirmed" && date >= DateOnly.FromDateTime(DateTime.UtcNow)
                && slot.Value.Person == PersonForKey(connection, transaction, key) && !HasDutyRecord(connection, transaction, calendar, date)))
            return DutyResult.Forbidden;

        NonQuery(connection, transaction,
            "UPDATE duty_slots SET person = NULL, state = 'free', claimed_by_key = NULL, held = 0, ended_at = NULL, updated_at_utc = @now WHERE calendar = @c AND slot_date = @d",
            ("@now", Format(DateTimeOffset.UtcNow)), ("@d", Iso(date)), ("@c", calendar));
        if (slot.Value.State == "confirmed")
        {
            LogDuty(connection, transaction, calendar, date, slot.Value.Person ?? string.Empty, string.Empty, actor);
            MarkLeftInApp(connection, transaction, calendar, date, slot.Value.Person ?? string.Empty);
        }
        BumpDutyRevision(connection, transaction, calendar);
        transaction.Commit();
        return DutyResult.Ok;
    }

    /// <summary>The day already carries an end time or a "really held" mark.</summary>
    private static bool HasDutyRecord(SqliteConnection connection, SqliteTransaction transaction, string calendar, DateOnly date)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM duty_slots WHERE calendar = @c AND slot_date = @d AND (held <> 0 OR ended_at IS NOT NULL)";
        command.Parameters.AddWithValue("@d", Iso(date));
        command.Parameters.AddWithValue("@c", calendar);
        return command.ExecuteScalar() is not null;
    }

    public DutyResult ConfirmDuty(Guid managerDeviceId, DateOnly date, string calendar = DutyRobot)
    {
        var actor = GetDeviceDisplayName(managerDeviceId);
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        var slot = ReadDutySlot(connection, transaction, calendar, date);
        if (slot is null) return DutyResult.NotFound;
        if (slot.Value.State == "confirmed") return DutyResult.Ok;
        if (slot.Value.State != "pending") return DutyResult.Conflict;

        NonQuery(connection, transaction, "UPDATE duty_slots SET state = 'confirmed', updated_at_utc = @now WHERE calendar = @c AND slot_date = @d AND state = 'pending'",
            ("@now", Format(DateTimeOffset.UtcNow)), ("@d", Iso(date)), ("@c", calendar));
        LogDuty(connection, transaction, calendar, date, string.Empty, slot.Value.Person ?? string.Empty, actor);
        BumpDutyRevision(connection, transaction, calendar);
        transaction.Commit();
        return DutyResult.Ok;
    }

    /// <summary>Admin/Modifier put any listed name on any day (a weekend or holiday included), or clear it with a null/empty person.</summary>
    public DutyResult SetDuty(Guid managerDeviceId, DateOnly date, string? person, string calendar = DutyRobot)
    {
        var actor = GetDeviceDisplayName(managerDeviceId);
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        var slot = ReadDutySlot(connection, transaction, calendar, date);
        if (slot is null) return DutyResult.NotFound;
        var before = slot.Value.State == "confirmed" ? slot.Value.Person ?? string.Empty : string.Empty;

        if (string.IsNullOrWhiteSpace(person))
        {
            NonQuery(connection, transaction,
                "UPDATE duty_slots SET person = NULL, state = 'free', claimed_by_key = NULL, held = 0, ended_at = NULL, updated_at_utc = @now WHERE calendar = @c AND slot_date = @d",
                ("@now", Format(DateTimeOffset.UtcNow)), ("@d", Iso(date)), ("@c", calendar));
            if (before.Length > 0)
            {
                LogDuty(connection, transaction, calendar, date, before, string.Empty, actor);
                MarkLeftInApp(connection, transaction, calendar, date, before);
            }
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

            // Another name on the day: the end time was the previous person's click, so it goes; "held" is about the day and stays.
            NonQuery(connection, transaction,
                "UPDATE duty_slots SET ended_at = CASE WHEN person = @p THEN ended_at ELSE NULL END, person = @p, state = 'confirmed', claimed_by_key = @k, updated_at_utc = @now WHERE calendar = @c AND slot_date = @d",
                ("@p", name), ("@k", (object?)memberKey ?? DBNull.Value), ("@now", Format(DateTimeOffset.UtcNow)), ("@d", Iso(date)), ("@c", calendar));
            if (before != name)
                LogDuty(connection, transaction, calendar, date, before, name, actor);
        }

        BumpDutyRevision(connection, transaction, calendar);
        transaction.Commit();
        return DutyResult.Ok;
    }

    /// <summary>
    /// Robot calendar: records (or, with an empty time, clears) when the operation on a confirmed day ended. The person confirmed on that
    /// day may do it for today; Admin/Modifier for any day. Not written to the duty log — that sheet only tracks who was on duty.
    /// </summary>
    public DutyResult SetDutyEnd(Guid deviceId, bool manager, DateOnly date, string? time)
    {
        string? normalized = null;
        if (!string.IsNullOrWhiteSpace(time))
        {
            if (!TimeOnly.TryParseExact(time.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                return DutyResult.Invalid;
            normalized = parsed.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        var key = GetMemberKey(deviceId);
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        var slot = ReadDutySlot(connection, transaction, DutyRobot, date);
        if (slot is null) return DutyResult.NotFound;
        if (slot.Value.State != "confirmed" || slot.Value.Person is null) return DutyResult.Conflict;

        if (!manager)
        {
            var myName = PersonForKey(connection, transaction, key);
            if (myName is null) return DutyResult.NotPaired;
            // One day of slack so a relay clock/timezone edge never locks the person out on the evening itself.
            if (slot.Value.Person != myName || date > DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1))
                return DutyResult.Forbidden;
        }

        NonQuery(connection, transaction, "UPDATE duty_slots SET ended_at = @e, updated_at_utc = @now WHERE calendar = @c AND slot_date = @d",
            ("@e", (object?)normalized ?? DBNull.Value), ("@now", Format(DateTimeOffset.UtcNow)), ("@d", Iso(date)), ("@c", DutyRobot));
        BumpDutyRevision(connection, transaction, DutyRobot);
        transaction.Commit();
        return DutyResult.Ok;
    }

    /// <summary>Admin/Modifier: marks (or unmarks) a confirmed robot day as one where the operation really took place — what the printed report lists.</summary>
    public DutyResult SetDutyHeld(DateOnly date, bool held)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        var slot = ReadDutySlot(connection, transaction, DutyRobot, date);
        if (slot is null) return DutyResult.NotFound;
        if (slot.Value.State != "confirmed" || slot.Value.Person is null) return DutyResult.Conflict;
        if (held && date > DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1)) return DutyResult.Invalid;

        NonQuery(connection, transaction, "UPDATE duty_slots SET held = @h, updated_at_utc = @now WHERE calendar = @c AND slot_date = @d",
            ("@h", held ? 1 : 0), ("@now", Format(DateTimeOffset.UtcNow)), ("@d", Iso(date)), ("@c", DutyRobot));
        BumpDutyRevision(connection, transaction, DutyRobot);
        transaction.Commit();
        return DutyResult.Ok;
    }

    private static (string State, string? Person, string? ClaimedByKey)? ReadDutySlot(SqliteConnection connection, SqliteTransaction transaction, string calendar, DateOnly date)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT state, person, claimed_by_key FROM duty_slots WHERE calendar = @c AND slot_date = @d";
        command.Parameters.AddWithValue("@d", Iso(date));
        command.Parameters.AddWithValue("@c", calendar);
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

        var existing = new Dictionary<string, (string State, string? Person, string? ClaimedByKey, bool Held, string? EndedAt)>(StringComparer.Ordinal);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT slot_date, state, person, claimed_by_key, held, ended_at FROM duty_slots WHERE calendar = 'robot'";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                existing[reader.GetString(0)] = (reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.GetInt32(4) != 0, reader.IsDBNull(5) ? null : reader.GetString(5));
        }
        var hadCalendar = existing.Count > 0;
        var now = Format(DateTimeOffset.UtcNow);

        var pairings = new Dictionary<string, (string? Key, int Auto)>(StringComparer.Ordinal);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT name, member_key, auto_paired FROM duty_people";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                pairings[reader.GetString(0)] = (reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetInt32(2));
        }

        // The workbook still says "Dvořák"; the list has since been completed to "Vilém Dvořák" from Opicentrum. A surname that maps to exactly
        // one completed entry keeps that entry (its pairing and its days), so a re-import never turns the full names back into surnames.
        var completedBySurname = pairings.Keys.Where(k => !IsSurnameOnly(k)).GroupBy(SurnameOf, StringComparer.Ordinal)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        string Canonical(string name)
            => IsSurnameOnly(name) && completedBySurname.TryGetValue(DutyWorkbook.Fold(name.Trim()), out var full) ? full : name;

        NonQuery(connection, transaction, "DELETE FROM duty_slots WHERE calendar = 'robot'");
        foreach (var slot in parsed.Slots)
        {
            var iso = Iso(slot.Date);
            existing.TryGetValue(iso, out var old);
            var oldConfirmed = old.State == "confirmed" ? old.Person ?? string.Empty : string.Empty;
            var slotPerson = string.IsNullOrEmpty(slot.Person) ? slot.Person : Canonical(slot.Person);

            string state = "free";
            string? person = null, claimedBy = null, endedAt = null;
            var held = false;
            if (!string.IsNullOrEmpty(slotPerson))
            {
                state = "confirmed";
                person = slotPerson;
                // A re-import must not wipe what was recorded about days that already happened (same rule as SetDuty: another name drops the end time only).
                held = old.State == "confirmed" && old.Held;
                endedAt = old.State == "confirmed" && old.Person == slotPerson ? old.EndedAt : null;
                if (hadCalendar && oldConfirmed != slotPerson)
                    LogDuty(connection, transaction, DutyRobot, slot.Date, oldConfirmed, slotPerson, changedBy);
            }
            else
            {
                if (hadCalendar && oldConfirmed.Length > 0)
                    LogDuty(connection, transaction, DutyRobot, slot.Date, oldConfirmed, string.Empty, changedBy);
                if (old.State == "pending" && !slot.Blocked)
                {
                    state = "pending";
                    person = old.Person;
                    claimedBy = old.ClaimedByKey;
                }
            }

            NonQuery(connection, transaction,
                "INSERT INTO duty_slots (calendar, slot_date, kind, person, state, claimed_by_key, updated_at_utc, label, held, ended_at) VALUES ('robot', @d, @kind, @p, @s, @k, @now, @label, @h, @e)",
                ("@d", iso), ("@kind", slot.Blocked ? "blocked" : "open"), ("@p", (object?)person ?? DBNull.Value), ("@s", state),
                ("@k", (object?)claimedBy ?? DBNull.Value), ("@now", now), ("@label", slot.Blocked && slot.Label is not null ? slot.Label : DBNull.Value),
                ("@h", held ? 1 : 0), ("@e", (object?)endedAt ?? DBNull.Value));
        }

        NonQuery(connection, transaction, "DELETE FROM duty_people");
        foreach (var name in parsed.People.Select(Canonical).Distinct(StringComparer.Ordinal))
        {
            pairings.TryGetValue(name, out var pairing);
            NonQuery(connection, transaction, "INSERT INTO duty_people (name, member_key, auto_paired) VALUES (@n, @k, @a)",
                ("@n", name), ("@k", (object?)pairing.Key ?? DBNull.Value), ("@a", pairing.Auto));
        }
        // People who are only on the afternoon roster (they came from Opicentrum, not from this workbook) must not vanish with the list.
        foreach (var (name, pairing) in pairings.Where(p => !IsSurnameOnly(p.Key)))
        {
            using var used = connection.CreateCommand();
            used.Transaction = transaction;
            used.CommandText = "SELECT 1 FROM duty_slots WHERE person = @n LIMIT 1";
            used.Parameters.AddWithValue("@n", name);
            if (used.ExecuteScalar() is not null)
                NonQuery(connection, transaction, "INSERT OR IGNORE INTO duty_people (name, member_key, auto_paired) VALUES (@n, @k, @a)",
                    ("@n", name), ("@k", (object?)pairing.Key ?? DBNull.Value), ("@a", pairing.Auto));
        }

        Execute(connection, transaction, "INSERT INTO duty_meta (key, value) VALUES ('imported_at', @v) ON CONFLICT(key) DO UPDATE SET value = @v", ("@v", now));
        Execute(connection, transaction, "INSERT INTO duty_meta (key, value) VALUES ('year', @v) ON CONFLICT(key) DO UPDATE SET value = @v",
            ("@v", parsed.Year.ToString(CultureInfo.InvariantCulture)));
        BumpDutyRevision(connection, transaction, DutyRobot);
        EnsureAfternoonSynced(connection, transaction);
        AutoPairDuty(connection, transaction);
        var storedNames = LoadOpicentrumNames(connection, transaction);
        if (storedNames.Count > 0)
            CompleteDutyNames(connection, transaction, storedNames, ReadDutyMemberInfos(connection, transaction));
        transaction.Commit();
    }

    /// <summary>The regenerated workbook, or null before the first import.</summary>
    public (byte[] Content, long Revision)? GetDutyWorkbook()
    {
        if (!File.Exists(DutyTemplatePath)) return null;

        using var connection = OpenConnection();
        var revision = GetDutyRevision(connection, DutyRobot);
        var slots = new List<DutyRenderSlot>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT slot_date, kind, person, state FROM duty_slots WHERE calendar = 'robot' ORDER BY slot_date";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                slots.Add(new DutyRenderSlot(DateOnly.ParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture), reader.GetString(1) == "blocked",
                    reader.GetString(3) == "confirmed" && !reader.IsDBNull(2) ? reader.GetString(2) : null));
        }

        var log = new List<DutyLogRow>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT at_utc, slot_date, before_text, after_text, changed_by FROM (SELECT * FROM duty_log WHERE calendar = 'robot' ORDER BY id DESC LIMIT 5000) ORDER BY id";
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

        var entries = ReadDutyMemberInfos(connection, transaction);

        foreach (var name in unpaired)
        {
            // A surname-only entry is matched whole; a completed "Jméno Příjmení" one by its surname, with the first name only to tell
            // two members with the same surname apart. The member's e-mail counts as a match too ("dvorak.vilem@…" is a Dvořák).
            var surnameOnly = IsSurnameOnly(name);
            var folded = surnameOnly ? DutyWorkbook.Fold(name) : SurnameOf(name);
            if (folded.Length == 0) continue;
            var matching = entries
                .Where(e => (e.LastFormal is not null ? e.LastFormal == folded : e.DisplayTokens.Contains(folded)) || e.EmailTokens.Contains(folded))
                .Where(e => !usedKeys.Contains(e.Key)).ToList();
            if (!surnameOnly && matching.Select(e => e.Key).Distinct().Count() > 1)
            {
                var first = DutyWorkbook.Fold(NameWords(name)[0]);
                matching = matching.Where(e => e.FormalWords.Contains(first) || e.DisplayTokens.Contains(first) || e.EmailTokens.Contains(first)).ToList();
            }
            var candidates = matching.Select(e => e.Key).Distinct().ToList();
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
