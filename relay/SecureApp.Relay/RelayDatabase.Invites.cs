using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace SecureApp.Relay;

/// <summary>
/// Invites half of <see cref="RelayDatabase"/> (2026-12-31 code-quality split, Option A finding #8 —
/// purely organizational, no behavior change): anonymous device-onboarding invites, person invites
/// (named + e-mailed), and WireGuard pickup codes + pending-peer bookkeeping. Everything else stays in
/// the other files.
/// </summary>
public sealed partial class RelayDatabase
{
    public string CreateInvite(string? displayNameHint, TimeSpan validFor, out DateTimeOffset expiresAtUtc)
    {
        var code = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        expiresAtUtc = DateTimeOffset.UtcNow.Add(validFor);

        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO invites (code, display_name_hint, expires_at_utc, consumed_at_utc) VALUES (@code, @hint, @expires, NULL)",
            ("@code", code), ("@hint", (object?)displayNameHint ?? DBNull.Value), ("@expires", Format(expiresAtUtc)));

        return code;
    }

    /// <summary>Validates and atomically consumes an invite code. Returns the stored display-name hint (may be null) if valid, or null if the code doesn't exist, is already used, or has expired.</summary>
    public bool TryConsumeInvite(string code)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE invites
            SET consumed_at_utc = @now
            WHERE code = @code AND consumed_at_utc IS NULL AND expires_at_utc > @now
            """;
        command.Parameters.AddWithValue("@code", code);
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        return command.ExecuteNonQuery() > 0;
    }

    private static string HashInviteToken(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token.Trim())));

    /// <summary>Mints a person invitation (see <c>person_invites</c>' schema remarks). The returned token is the only copy — just its hash is stored. Base64url so it drops straight into a URL path.</summary>
    public string CreatePersonInvite(string displayName, string email, int role, Guid? createdByDeviceId, TimeSpan validFor, out DateTimeOffset expiresAtUtc)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        expiresAtUtc = DateTimeOffset.UtcNow.Add(validFor);

        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO person_invites (token_hash, email, display_name, role, created_by_device_id, created_at_utc, expires_at_utc, consumed_at_utc) VALUES (@hash, @email, @name, @role, @by, @now, @expires, NULL)",
            ("@hash", HashInviteToken(token)), ("@email", email.Trim().ToLowerInvariant()), ("@name", displayName.Trim()), ("@role", role),
            ("@by", createdByDeviceId is { } id ? id.ToString() : DBNull.Value),
            ("@now", Format(DateTimeOffset.UtcNow)), ("@expires", Format(expiresAtUtc)));
        return token;
    }

    /// <summary>Invitations that can still be used (unused, unexpired), newest first — what an admin sees and may revoke. The id is the stored token hash: it identifies the row without revealing a usable link.</summary>
    public IReadOnlyList<OpenPersonInviteRecord> ListOpenPersonInvites()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT token_hash, display_name, email, role, created_at_utc, expires_at_utc FROM person_invites WHERE consumed_at_utc IS NULL AND expires_at_utc > @now ORDER BY created_at_utc DESC";
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        using var reader = command.ExecuteReader();
        var result = new List<OpenPersonInviteRecord>();
        while (reader.Read())
            result.Add(new OpenPersonInviteRecord(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3),
                DateTimeOffset.Parse(reader.GetString(4), System.Globalization.CultureInfo.InvariantCulture),
                DateTimeOffset.Parse(reader.GetString(5), System.Globalization.CultureInfo.InvariantCulture)));
        return result;
    }

    /// <summary>Withdraws a still-open invitation (its link stops working at once). False when it does not exist or was already used.</summary>
    public bool RevokePersonInvite(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 128) return false;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM person_invites WHERE token_hash = @id AND consumed_at_utc IS NULL";
        command.Parameters.AddWithValue("@id", id.Trim());
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Read-only look at a still-valid (unused, unexpired) invitation — never consumes it. Null when unknown, used or expired.</summary>
    public PersonInviteRecord? PeekPersonInvite(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 128) return null;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT display_name, email, expires_at_utc FROM person_invites WHERE token_hash = @hash AND consumed_at_utc IS NULL AND expires_at_utc > @now";
        command.Parameters.AddWithValue("@hash", HashInviteToken(token));
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new PersonInviteRecord(reader.GetString(0), reader.GetString(1), DateTimeOffset.Parse(reader.GetString(2), System.Globalization.CultureInfo.InvariantCulture))
            : null;
    }

    /// <summary>Atomically consumes a valid invitation, but only for the e-mail it was issued for — a token forwarded to someone typing a different e-mail does nothing. Returns the role the admin chose, or null when nothing was consumed. Same race-safe single-UPDATE shape as <see cref="TryConsumeInvite"/> (RETURNING makes the role read part of that one statement).</summary>
    public int? TryConsumePersonInvite(string token, string email)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 128 || string.IsNullOrWhiteSpace(email)) return null;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE person_invites
            SET consumed_at_utc = @now
            WHERE token_hash = @hash AND email = @email AND consumed_at_utc IS NULL AND expires_at_utc > @now
            RETURNING role
            """;
        command.Parameters.AddWithValue("@hash", HashInviteToken(token));
        command.Parameters.AddWithValue("@email", email.Trim().ToLowerInvariant());
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        using var reader = command.ExecuteReader();
        return reader.Read() ? reader.GetInt32(0) : null;
    }

    /// <summary>Stores an already-created WireGuard client's config behind a one-time pickup code — see <c>wireguard_pickup_codes</c>'s own schema remarks.</summary>
    public string CreateWireGuardPickupCode(string configText, string memberName, TimeSpan validFor)
    {
        var code = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        var expiresAtUtc = DateTimeOffset.UtcNow.Add(validFor);

        using var connection = OpenConnection();
        Execute(connection,
            "INSERT INTO wireguard_pickup_codes (code, config_text, member_name, created_at_utc, expires_at_utc, consumed_at_utc) VALUES (@code, @config, @name, @now, @expires, NULL)",
            ("@code", code), ("@config", configText), ("@name", memberName),
            ("@now", Format(DateTimeOffset.UtcNow)), ("@expires", Format(expiresAtUtc)));

        return code;
    }

    /// <summary>Validates and atomically consumes a WireGuard pickup code (same race-safe single-UPDATE shape as <see cref="TryConsumeInvite"/>). Returns the stored .conf content + the member name it was created for if valid, or null if the code doesn't exist, is already used, or has expired.</summary>
    public (string ConfigText, string MemberName)? TryConsumeWireGuardPickupCode(string code)
    {
        using var connection = OpenConnection();
        using var selectCommand = connection.CreateCommand();
        selectCommand.CommandText = "SELECT config_text, member_name FROM wireguard_pickup_codes WHERE code = @code AND consumed_at_utc IS NULL AND expires_at_utc > @now";
        selectCommand.Parameters.AddWithValue("@code", code);
        selectCommand.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        using var reader = selectCommand.ExecuteReader();
        if (!reader.Read()) return null;
        var configText = reader.GetString(0);
        var memberName = reader.GetString(1);
        reader.Close();

        using var updateCommand = connection.CreateCommand();
        updateCommand.CommandText = "UPDATE wireguard_pickup_codes SET consumed_at_utc = @now WHERE code = @code AND consumed_at_utc IS NULL";
        updateCommand.Parameters.AddWithValue("@code", code);
        updateCommand.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        // A second concurrent request for the same code lost the race to claim it - never hand out
        // the same real WireGuard identity twice, even if both requests read the config in the tiny
        // window before either one's UPDATE committed.
        return updateCommand.ExecuteNonQuery() > 0 ? (configText, memberName) : null;
    }

    /// <summary>
    /// Read-only check for a pickup code's validity (2026-10-08, user's own ask: a single clickable
    /// link that serves a pre-filled .bat instead of making someone type a 20-char code by hand).
    /// Unlike <see cref="TryConsumeWireGuardPickupCode"/>, this never consumes the code — it only lets
    /// the download route decide whether to hand out a customized .bat or a 404, so a stale/expired
    /// link fails immediately instead of silently serving a script that will fail later when it
    /// actually tries to redeem the code.
    /// </summary>
    public bool IsWireGuardPickupCodeValid(string code)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM wireguard_pickup_codes WHERE code = @code AND consumed_at_utc IS NULL AND expires_at_utc > @now";
        command.Parameters.AddWithValue("@code", code);
        command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
        using var reader = command.ExecuteReader();
        return reader.Read();
    }

    /// <summary>Records a freshly-created wg-easy peer as unconfirmed — see <c>pending_wireguard_peers</c>'s own schema remarks.</summary>
    public void AddPendingWireGuardPeer(string wgClientId, string name)
    {
        using var connection = OpenConnection();
        Execute(connection,
            "INSERT OR REPLACE INTO pending_wireguard_peers (wg_client_id, name, created_at_utc) VALUES (@id, @name, @now)",
            ("@id", wgClientId), ("@name", name), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    public void RemovePendingWireGuardPeer(string wgClientId)
    {
        using var connection = OpenConnection();
        Execute(connection, "DELETE FROM pending_wireguard_peers WHERE wg_client_id = @id", ("@id", wgClientId));
    }

    /// <summary>The wg-easy peer already linked to this device, if any — see <c>device_wireguard_peers</c>'s own schema remarks.</summary>
    public string? GetDeviceWireGuardClientId(Guid deviceId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT wg_client_id FROM device_wireguard_peers WHERE device_id = @id";
        command.Parameters.AddWithValue("@id", deviceId.ToString());
        using var reader = command.ExecuteReader();
        return reader.Read() ? reader.GetString(0) : null;
    }

    public void SetDeviceWireGuardClientId(Guid deviceId, string wgClientId)
    {
        using var connection = OpenConnection();
        Execute(connection,
            "INSERT OR REPLACE INTO device_wireguard_peers (device_id, wg_client_id, created_at_utc) VALUES (@device, @wg, @now)",
            ("@device", deviceId.ToString()), ("@wg", wgClientId), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    /// <summary>Every pending peer older than <paramref name="olderThanUtc"/> — <see cref="WireGuardOnboardingSweepService"/> decides per-entry whether a matching device actually showed up before deleting it from wg-easy.</summary>
    public IReadOnlyList<(string WgClientId, string Name, DateTimeOffset CreatedAtUtc)> GetStalePendingWireGuardPeers(DateTimeOffset olderThanUtc)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT wg_client_id, name, created_at_utc FROM pending_wireguard_peers WHERE created_at_utc < @cutoff";
        command.Parameters.AddWithValue("@cutoff", Format(olderThanUtc));
        var results = new List<(string, string, DateTimeOffset)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            results.Add((reader.GetString(0), reader.GetString(1), DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture)));
        return results;
    }
}
