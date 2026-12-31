using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace SecureApp.Relay;

/// <summary>
/// Device-registry half of <see cref="RelayDatabase"/> (2026-12-31 code-quality split, Option A finding
/// #8 — purely organizational, no behavior change): the admin-facing device list/status, full
/// deregistration (and what it remembers about a removed member), and account-backup reset. Device
/// *authentication* (<c>CreateDevice</c>/<c>TryAuthenticate</c>/recovery tokens/outbox) stays in the
/// main file, since it sits with the rest of the connection-lifecycle code there.
/// </summary>
public sealed partial class RelayDatabase
{
    public bool AnyDeviceCreatedBetween(DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM devices WHERE created_at_utc >= @from AND created_at_utc <= @to";
        command.Parameters.AddWithValue("@from", Format(fromUtc));
        command.Parameters.AddWithValue("@to", Format(toUtc));
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    /// <summary>
    /// Every registered device, joined against its directory entry (if any — gives staleness, the
    /// same signal <c>DirectoryActiveWindow</c> already uses to hide a dead identity from the member
    /// picker) and its pending outbox queue depth (2.1, 2026-09-17) — lets an admin actually SEE which
    /// devices are stale/dead instead of only discovering it mid-incident. This is the exact shape of
    /// the original ghost-identity incident: a wiped/reinstalled device left 120 frames permanently
    /// stuck in <c>outbox</c> for a recipient that would never come back, discoverable at the time only
    /// by SSHing into the Pi and querying SQLite directly.
    /// </summary>
    public IReadOnlyList<RegisteredDeviceRecord> GetAllDevicesWithStatus()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT d.id, d.display_name, d.created_at_utc,
                   dir.display_name AS directory_display_name, dir.updated_at_utc AS last_active_at_utc,
                   dir.platform AS platform, dir.arim_contact_id AS arim_contact_id, sc.display_name AS arim_contact_name,
                   (SELECT COUNT(*) FROM outbox o WHERE o.recipient_device_id = d.id) AS pending_outbox_count
            FROM devices d
            LEFT JOIN directory_entries dir ON dir.device_id = d.id
            LEFT JOIN shared_contacts sc ON sc.id = dir.arim_contact_id
            ORDER BY d.created_at_utc DESC
            """;

        var results = new List<RegisteredDeviceRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new RegisteredDeviceRecord(
                Guid.Parse((string)reader["id"]),
                (string)reader["display_name"],
                DateTimeOffset.Parse((string)reader["created_at_utc"], CultureInfo.InvariantCulture),
                reader["directory_display_name"] is DBNull ? null : (string)reader["directory_display_name"],
                reader["last_active_at_utc"] is DBNull ? null : DateTimeOffset.Parse((string)reader["last_active_at_utc"], CultureInfo.InvariantCulture),
                Convert.ToInt32((long)reader["pending_outbox_count"]),
                reader["platform"] is DBNull ? null : (string)reader["platform"],
                reader["arim_contact_id"] is DBNull ? null : Guid.Parse((string)reader["arim_contact_id"]),
                reader["arim_contact_name"] is DBNull ? null : (string)reader["arim_contact_name"]));
        }
        return results;
    }

    /// <summary>
    /// Deregisters a device entirely (2.1, 2026-09-17): deletes its <c>devices</c> row (so it can no
    /// longer authenticate), its <c>directory_entries</c> row (so it silently drops out of every other
    /// device's member picker/directory — no separate "who's this affect" step needed, the directory
    /// is already always-rebuilt-live per device), and purges every <c>outbox</c> row still queued for
    /// it as recipient (exactly the stuck-forever queue the original incident left behind). Idempotent
    /// — deregistering an already-gone or never-existing id is a harmless no-op, not an error, so a
    /// double-tap or a stale admin list never throws.
    /// <para>
    /// 2026-11-18 (a removed member still "hung" on the relay: his role, e-mail link, library-key copy, approved
    /// activation request and logs all stayed, and his VPN profile kept working): everything tied to the device goes
    /// too — role/policy, e-mail link, wrapped library key, its activation request, its WireGuard link — and its own
    /// logs are moved into <c>archive/deregistered</c> next to the database first. Works on an id whose
    /// <c>devices</c> row is already gone, so an earlier, partial deregistration can be finished by running it again.
    /// Returns the wg-easy peer ids that belonged to the device, for the caller to disable.
    /// </para>
    /// </summary>
    public IReadOnlyList<string> DeregisterDevice(Guid deviceId)
    {
        var id = deviceId.ToString();
        using var connection = OpenConnection();
        ArchiveDeviceLogs(connection, deviceId);
        RememberRemovedMember(connection, deviceId);

        var wgClients = new List<string>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT wg_client_id FROM device_wireguard_peers WHERE device_id = @id";
            command.Parameters.AddWithValue("@id", id);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                wgClients.Add(reader.GetString(0));
        }

        using var transaction = connection.BeginTransaction();
        foreach (var sql in new[]
        {
            "DELETE FROM outbox WHERE recipient_device_id = @id",
            "DELETE FROM directory_entries WHERE device_id = @id",
            "DELETE FROM devices WHERE id = @id",
            "DELETE FROM device_policy WHERE device_id = @id",
            "DELETE FROM device_emails WHERE device_id = @id",
            "DELETE FROM wrapped_library_keys WHERE recipient_device_id = @id",
            "DELETE FROM activation_requests WHERE assigned_device_id = @id",
            "DELETE FROM device_wireguard_peers WHERE device_id = @id",
            "DELETE FROM device_app_logs WHERE device_id = @id",
            "DELETE FROM diagnostic_logs WHERE device_id = @id",
            // ...and its silent way back in: no /self-register with this device's recovery token.
            "DELETE FROM device_recovery_tokens WHERE device_id = @id",
        })
            Execute(connection, transaction, sql, ("@id", id));
        // Housekeeping: a parked onboarding role is only ever honoured within 48 h (TryConsumePendingMemberRole).
        Execute(connection, transaction, "DELETE FROM pending_member_roles WHERE created_at_utc < @cutoff",
            ("@cutoff", Format(DateTimeOffset.UtcNow - TimeSpan.FromHours(48))));
        transaction.Commit();
        return wgClients;
    }

    /// <summary>
    /// Notes who a deregistered device belonged to (name, e-mail, role) BEFORE its rows are deleted (2026-11-23, Verze B), so an
    /// admin can invite the person back with one tap instead of retyping. Only a device that still has its <c>devices</c> row
    /// is noted (re-running a half-finished deregistration must not add a second line), and a person who already has another
    /// device is not "removed" at all — only the last device counts.
    /// </summary>
    private static void RememberRemovedMember(SqliteConnection connection, Guid deviceId)
    {
        string? name;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT COALESCE((SELECT display_name FROM directory_entries WHERE device_id = @id), display_name) FROM devices WHERE id = @id";
            command.Parameters.AddWithValue("@id", deviceId.ToString());
            name = command.ExecuteScalar() as string;
        }
        if (string.IsNullOrWhiteSpace(name)) return;

        var email = GetMemberEmail(connection, deviceId);
        if (!string.IsNullOrWhiteSpace(email))
        {
            using var others = connection.CreateCommand();
            others.CommandText = "SELECT COUNT(*) FROM device_emails WHERE LOWER(TRIM(email)) = @email AND device_id <> @id";
            others.Parameters.AddWithValue("@email", email);
            others.Parameters.AddWithValue("@id", deviceId.ToString());
            if (Convert.ToInt32(others.ExecuteScalar()) > 0) return;
        }

        object role = DBNull.Value;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT role FROM device_policy WHERE device_id = @id";
            command.Parameters.AddWithValue("@id", deviceId.ToString());
            if (command.ExecuteScalar() is { } stored and not DBNull) role = Convert.ToInt32(stored);
        }

        Execute(connection,
            "INSERT INTO removed_members (display_name, email, role, removed_at_utc) VALUES (@name, @email, @role, @now)",
            ("@name", name), ("@email", (object?)email ?? DBNull.Value), ("@role", role), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    public IReadOnlyList<RemovedMemberRecord> ListRemovedMembers()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, display_name, email, role, removed_at_utc FROM removed_members ORDER BY removed_at_utc DESC LIMIT 100";
        using var reader = command.ExecuteReader();
        var result = new List<RemovedMemberRecord>();
        while (reader.Read())
            result.Add(new RemovedMemberRecord(reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3),
                DateTimeOffset.Parse(reader.GetString(4), System.Globalization.CultureInfo.InvariantCulture)));
        return result;
    }

    public bool ForgetRemovedMember(long id)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM removed_members WHERE id = @id";
        command.Parameters.AddWithValue("@id", id);
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>
    /// Resets an account's password-protected backups (2026-11-23, Verze B): the identity backup and the chat-history backup
    /// that devices of <paramref name="email"/> uploaded. After that nobody — not even a device that knows the old password — can
    /// restore from them, so a further device must go through the admin's approval and the person sets a NEW password.
    /// Returns how many backups were removed.
    /// </summary>
    public int ResetAccountBackups(string email)
    {
        var normalized = email.Trim().ToLowerInvariant();
        using var connection = OpenConnection();
        var removed = 0;
        foreach (var sql in new[]
        {
            "DELETE FROM identity_backups WHERE owner_email = @email",
            "DELETE FROM chat_history_backups WHERE owner_email = @email",
        })
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@email", normalized);
            removed += command.ExecuteNonQuery();
        }
        return removed;
    }

    /// <summary>Writes the device's own app/diagnostic logs to <c>archive/deregistered/{id}-{time}.json</c> (nothing when it has none).</summary>
    private void ArchiveDeviceLogs(SqliteConnection connection, Guid deviceId)
    {
        var archive = new Dictionary<string, List<Dictionary<string, object?>>>();
        foreach (var table in new[] { "device_app_logs", "diagnostic_logs" })
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM {table} WHERE device_id = @id";
            command.Parameters.AddWithValue("@id", deviceId.ToString());
            using var reader = command.ExecuteReader();
            var rows = new List<Dictionary<string, object?>>();
            while (reader.Read())
            {
                var row = new Dictionary<string, object?>();
                for (var i = 0; i < reader.FieldCount; i++)
                    row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                rows.Add(row);
            }
            if (rows.Count > 0)
                archive[table] = rows;
        }
        if (archive.Count == 0)
            return;

        Directory.CreateDirectory(_archiveDirectory);
        var path = Path.Combine(_archiveDirectory, $"{deviceId:N}-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(archive));
    }
}
