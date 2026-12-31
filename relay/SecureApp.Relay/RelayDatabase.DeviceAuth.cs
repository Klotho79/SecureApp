using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace SecureApp.Relay;

/// <summary>
/// Device-authentication half of <see cref="RelayDatabase"/> (2026-12-31 code-quality split, Option A
/// finding #8 — purely organizational, no behavior change): creating a device, its recovery token,
/// authenticating it, and its outbox (queued frames for an offline device). The admin-facing device
/// list/deregistration lives in <c>RelayDatabase.Devices.cs</c> instead.
/// </summary>
public sealed partial class RelayDatabase
{
    public (Guid DeviceId, string Secret, string RecoveryToken) CreateDevice(string displayName)
    {
        var deviceId = Guid.NewGuid();
        var secretBytes = RandomNumberGenerator.GetBytes(32);
        var secret = Convert.ToBase64String(secretBytes);
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = HashSecret(secret, salt);

        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO devices (id, secret_salt, secret_hash, display_name, created_at_utc) VALUES (@id, @salt, @hash, @name, @created)",
            ("@id", deviceId.ToString()), ("@salt", salt), ("@hash", hash), ("@name", displayName), ("@created", Format(DateTimeOffset.UtcNow)));

        var recoveryToken = MintRecoveryToken(connection, displayName, deviceId);

        return (deviceId, secret, recoveryToken);
    }

    /// <summary>Mints a recovery token for an already-registered device (POST /me/recovery-token) — for devices created before tokens existed.</summary>
    public string IssueRecoveryToken(Guid deviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT display_name FROM devices WHERE id = @id";
        command.Parameters.AddWithValue("@id", deviceId.ToString());
        var displayName = command.ExecuteScalar() as string ?? "Unknown";
        return MintRecoveryToken(connection, displayName, deviceId);
    }

    /// <summary>Inserts a fresh recovery token row (see device_recovery_tokens' own schema remarks) and returns the RAW token — never stored raw itself, only its hash. <paramref name="deviceId"/> (2026-11-18) lets <see cref="DeregisterDevice"/> revoke it.</summary>
    private static string MintRecoveryToken(SqliteConnection connection, string displayName, Guid deviceId)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var tokenHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        Execute(connection,
            "INSERT INTO device_recovery_tokens (token_hash, display_name, created_at_utc, device_id) VALUES (@hash, @name, @created, @device)",
            ("@hash", tokenHash), ("@name", displayName), ("@created", Format(DateTimeOffset.UtcNow)), ("@device", deviceId.ToString()));
        return token;
    }

    /// <summary>
    /// Validates and atomically consumes a device recovery token (one-time use, same shape as
    /// TryConsumeInvite) — the real gate /self-register now needs now that "reachable on the
    /// VPN/LAN" can no longer stand in for a credential. False for a missing/already-used/foreign token.
    /// </summary>
    public bool TryConsumeRecoveryToken(string token)
    {
        var tokenHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM device_recovery_tokens WHERE token_hash = @hash";
        command.Parameters.AddWithValue("@hash", tokenHash);
        return command.ExecuteNonQuery() > 0;
    }

    public bool TryAuthenticate(Guid deviceId, string secret)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT secret_salt, secret_hash FROM devices WHERE id = @id";
        command.Parameters.AddWithValue("@id", deviceId.ToString());

        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return false;

        var salt = (byte[])reader["secret_salt"];
        var storedHash = (byte[])reader["secret_hash"];
        var computedHash = HashSecret(secret, salt);

        return CryptographicOperations.FixedTimeEquals(computedHash, storedHash);
    }

    public void EnqueueOutbox(Guid recipientDeviceId, string frameJson)
    {
        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO outbox (id, recipient_device_id, frame_json, created_at_utc) VALUES (@id, @recipient, @json, @created)",
            ("@id", Guid.NewGuid().ToString()), ("@recipient", recipientDeviceId.ToString()), ("@json", frameJson), ("@created", Format(DateTimeOffset.UtcNow)));
    }

    /// <summary>
    /// A new pairing invite replaces the ones the same sender already has queued for the same recipient
    /// (2026-10-23). Each invite closes whatever session the previous one created, so only the newest is
    /// ever useful — but a recipient that was offline collected one per hourly resync (11 seen live) and
    /// on reconnect accepted all of them, ending on a session that no longer matched the sender's newest.
    /// Only the invites queued AFTER the sender's last queued message are dropped: an invite followed by
    /// messages encrypted for the session it creates must stay, or those messages could never decrypt.
    /// </summary>
    public void SupersedeQueuedPairingFrames(Guid recipientDeviceId, Guid senderDeviceId)
    {
        using var connection = OpenConnection();
        Execute(connection,
            """
            DELETE FROM outbox
            WHERE recipient_device_id = @recipient
              AND json_extract(frame_json, '$.Type') = 'pairing-deliver'
              AND json_extract(frame_json, '$.SenderDeviceId') = @sender
              AND created_at_utc > COALESCE(
                    (SELECT MAX(created_at_utc) FROM outbox
                     WHERE recipient_device_id = @recipient
                       AND json_extract(frame_json, '$.Type') = 'deliver'
                       AND json_extract(frame_json, '$.SenderDeviceId') = @sender), '')
            """,
            ("@recipient", recipientDeviceId.ToString()), ("@sender", senderDeviceId.ToString()));
    }

    /// <summary>Whether this device id is registered. A frame for an id that is not (a reinstalled/deregistered device whose old id a peer still has on file) can never be delivered, so queueing it only collects garbage.</summary>
    public bool DeviceExists(Guid deviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM devices WHERE id = @id";
        command.Parameters.AddWithValue("@id", deviceId.ToString());
        return command.ExecuteScalar() is not null;
    }

    /// <summary>Removes queued frames whose recipient is no longer registered (see <see cref="DeviceExists"/>). Returns how many.</summary>
    public int PruneOutboxForUnknownDevices()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM outbox WHERE recipient_device_id NOT IN (SELECT id FROM devices)";
        return command.ExecuteNonQuery();
    }

    /// <summary>
    /// Every queued frame for a device, oldest first — called once right after it authenticates.
    /// Does NOT delete: the caller removes each row with <see cref="DeleteOutboxFrame"/> only after
    /// that frame was actually sent (2026-10-22 fix — it used to delete the whole batch up front, so a
    /// connection dropping mid-flush permanently lost every frame not yet sent).
    /// </summary>
    public IReadOnlyList<(string Id, string FrameJson)> PeekOutbox(Guid recipientDeviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, frame_json FROM outbox WHERE recipient_device_id = @recipient ORDER BY created_at_utc";
        command.Parameters.AddWithValue("@recipient", recipientDeviceId.ToString());

        var frames = new List<(string, string)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            frames.Add(((string)reader["id"], (string)reader["frame_json"]));
        return frames;
    }

    public void DeleteOutboxFrame(string id)
    {
        using var connection = OpenConnection();
        Execute(connection, "DELETE FROM outbox WHERE id = @id", ("@id", id));
    }
}
