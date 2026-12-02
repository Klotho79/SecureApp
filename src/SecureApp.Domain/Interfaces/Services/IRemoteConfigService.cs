namespace SecureApp.Domain.Interfaces.Services;

/// <summary>
/// Client for the relay's remote-config/feature-flag store (2026-11-21,
/// plans/ACCOUNTS_MULTIDEVICE_PLAN.md Milestone F) — lets a flag or small value be toggled live from
/// the relay (POST /admin/config) instead of needing a new app build/install for every behavior
/// change. The relay itself never interprets these values; it is a dumb key/value store an admin
/// writes and every device reads and parses for itself.
/// </summary>
public interface IRemoteConfigService
{
    /// <summary>True/false for <paramref name="key"/> — a missing key, an unreachable relay, or a value that isn't literally "true"/"false" all fall back to <paramref name="defaultValue"/> rather than throwing.</summary>
    Task<bool> GetFlagAsync(string key, bool defaultValue, CancellationToken ct = default);

    /// <summary>The raw string value for <paramref name="key"/>, or <paramref name="defaultValue"/> if it's unset or the relay can't be reached right now.</summary>
    Task<string?> GetValueAsync(string key, string? defaultValue = null, CancellationToken ct = default);
}
