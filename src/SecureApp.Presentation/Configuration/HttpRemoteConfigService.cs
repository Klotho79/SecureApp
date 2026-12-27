using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Presentation.Transport;

namespace SecureApp.Presentation.Configuration;

/// <inheritdoc cref="IRemoteConfigService"/>
/// <remarks>
/// Lives in Presentation for the same reason every other Http*Service here does — needs
/// <c>HttpClient</c> + the relay endpoint/device-identity configuration, via the shared
/// <see cref="RelayServiceBase"/> plumbing every CMS-style service already uses.
///
/// Caches the whole GET /config response in memory for <see cref="CacheLifetime"/> — read-heavy
/// (every flag check this app makes), write-rare (an admin toggling something) is exactly the shape
/// a short-TTL cache fits, and it means dialing a bad flag back on the relay still takes effect
/// within a few minutes, not instantly but without a rebuild either.
/// </remarks>
public sealed class HttpRemoteConfigService : RelayServiceBase, IRemoteConfigService
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private IReadOnlyDictionary<string, string> _cached = new Dictionary<string, string>();
    private DateTimeOffset _cachedAtUtc = DateTimeOffset.MinValue;

    public HttpRemoteConfigService(ITransportSettingsRepository transportSettingsRepository, ISecureVaultKeyStore vault)
        : base(vault, transportSettingsRepository)
    {
    }

    public async Task<bool> GetFlagAsync(string key, bool defaultValue, CancellationToken ct = default)
    {
        var raw = await GetValueAsync(key, null, ct);
        return raw is not null && bool.TryParse(raw, out var parsed) ? parsed : defaultValue;
    }

    public async Task<string?> GetValueAsync(string key, string? defaultValue = null, CancellationToken ct = default)
    {
        var values = await GetAllAsync(ct);
        return values.TryGetValue(key, out var value) ? value : defaultValue;
    }

    private async Task<IReadOnlyDictionary<string, string>> GetAllAsync(CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow - _cachedAtUtc < CacheLifetime)
            return _cached;

        await _refreshLock.WaitAsync(ct);
        try
        {
            // Re-check: another caller may have already refreshed while this one waited on the lock.
            if (DateTimeOffset.UtcNow - _cachedAtUtc < CacheLifetime)
                return _cached;

            var dto = await GetJsonAsync<RemoteConfigDto>("config", ct);
            _cached = dto?.Values ?? new Dictionary<string, string>();
            _cachedAtUtc = DateTimeOffset.UtcNow;
            return _cached;
        }
        catch
        {
            // Best-effort — same posture as every other relay-dependent read in this app (see e.g.
            // HttpSharedLibraryService.PublishWrappedKeyForMembersAsync): an unreachable relay or a
            // not-yet-registered device just means "every caller gets its own default this time",
            // never a crash. _cachedAtUtc is deliberately left untouched so the NEXT call retries
            // immediately instead of pinning an empty set for the full cache lifetime.
            return _cached;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private sealed record RemoteConfigDto(IReadOnlyDictionary<string, string> Values);
}
