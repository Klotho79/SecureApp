using System.Net.Http.Json;
using System.Security.Cryptography;
using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Domain.ValueObjects;
using SecureApp.Presentation.Transport;

namespace SecureApp.Presentation.Updates;

/// <inheritdoc cref="IUpdateService"/>
/// <remarks>
/// Plain HTTP against the relay's own per-platform <c>/download/{platform}/version</c>/
/// <c>/download/{platform}</c> routes (see <c>SecureApp.Relay.Program</c>'s own remarks —
/// deliberately the one unauthenticated surface on the relay besides /health, same "anyone already
/// on the network" exposure). Reuses whatever relay endpoint the device already has configured for
/// chat (<see cref="ITransportSettingsRepository"/>), converting its <c>ws://</c>/<c>wss://</c>
/// scheme to <c>http://</c>/<c>https://</c> — falls back to <see cref="RelayDefaults.DefaultEndpoint"/>
/// when nothing's configured yet, same fallback <c>SettingsViewModel</c>'s own endpoint field already
/// pre-fills.
///
/// 2026-10-12, real bug fixed: this used to hardcode "download/android" everywhere, so a Windows
/// device's own update check actually compared itself against the ANDROID release and, even when it
/// found a "newer" version, had no matching installer to hand off to (see INativeAppInstaller's
/// Windows implementation for the other half of that fix) — effectively "no update possible on PC"
/// from the user's own report. <see cref="PlatformName"/> below is the one thing that changed; every
/// relay route and local filename now derives from it instead of a literal "android".
/// </remarks>
public sealed class UpdateService : IUpdateService
{
    private readonly ITransportSettingsRepository _transportSettingsRepository;
    private readonly IDevicePolicyService _devicePolicyService;

    public UpdateService(ITransportSettingsRepository transportSettingsRepository, IDevicePolicyService devicePolicyService)
    {
        _transportSettingsRepository = transportSettingsRepository ?? throw new ArgumentNullException(nameof(transportSettingsRepository));
        _devicePolicyService = devicePolicyService ?? throw new ArgumentNullException(nameof(devicePolicyService));
    }

    /// <summary>The relay's own per-platform route segment — "windows" or "android" (every other MAUI target this app ships to update is Android-based, so it's the fallback rather than iOS/MacCatalyst, which this app doesn't ship update binaries for at all).</summary>
    private static string PlatformName => OperatingSystem.IsWindows() ? "windows" : "android";

    private static string LocalFileName => OperatingSystem.IsWindows() ? "secureapp-update.zip" : "secureapp-update.apk";

    /// <summary>
    /// Staged rollout (2026-12-23, user's own ask: "uzivatele nepoterebuji stahovat me ladici verze"):
    /// an Admin device (just this user's own) sees "dev" builds first, a Modifier (trusted testers like
    /// Petr Faltus) sees "early" once promoted, everyone else stays on the plain "stable" release — see
    /// the relay's own SanitizeChannel/ChannelFileName remarks for how a device's choice here maps to a
    /// file on disk, and [[feedback-version-compatibility]] for why this is purely additive: a device
    /// that fails to read its own role (not registered yet, offline) falls back to "stable", never blocks
    /// the update check itself.
    /// </summary>
    private async Task<string?> ResolveChannelAsync(CancellationToken ct)
    {
        try
        {
            var policy = await _devicePolicyService.GetMyPolicyAsync(ct);
            return policy.Role switch
            {
                SecureApp.Domain.Enums.Role.Admin => "dev",
                SecureApp.Domain.Enums.Role.Modifier => "early",
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        try
        {
            using var http = SecureApp.Presentation.Transport.RelayHttp.CreateClient(); http.BaseAddress = await ResolveHttpBaseAsync(ct);
            var channel = await ResolveChannelAsync(ct);
            var manifest = await http.GetFromJsonAsync<UpdateManifestDto>(ChannelUrl($"download/{PlatformName}/version", channel), ct);
            if (manifest is null)
                return new UpdateCheckResult(false, null, null, "Na relay serveru zatím není nahraná žádná verze appky.");

            var currentVersionCode = int.TryParse(Microsoft.Maui.ApplicationModel.AppInfo.Current.BuildString, out var v) ? v : 0;
            var isNewer = manifest.VersionCode > currentVersionCode;
            return new UpdateCheckResult(isNewer, manifest.VersionCode, manifest.VersionName, null);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, null, null, $"Kontrola aktualizace se nezdařila: {SecureApp.Presentation.Transport.RelayHttp.DescribeException(ex)}");
        }
    }

    public async Task<string> DownloadUpdateAsync(IProgress<double>? onProgress = null, CancellationToken ct = default)
    {
        // Windows delta path (2026-10-14, user's own ask: don't re-download the whole ~170MB portable
        // build for a small change) — Android has no equivalent (see this type's own remarks on why a
        // sideloaded APK can't do this without a custom bsdiff-style binary patcher); Windows can,
        // because the portable build is just a folder of files the relay can diff by path+hash. Falls
        // straight through to the unconditional full download below on ANY failure (old relay with no
        // manifest yet, network hiccup, local files that don't match what the manifest expects) — the
        // full path is always correct, just occasionally not the smallest one.
        var channel = await ResolveChannelAsync(ct);
        if (OperatingSystem.IsWindows())
        {
            var delta = await TryDownloadWindowsDeltaAsync(channel, onProgress, ct);
            if (delta is not null)
                return delta;
        }

        using var http = SecureApp.Presentation.Transport.RelayHttp.CreateClient(); http.BaseAddress = await ResolveHttpBaseAsync(ct);
        using var response = await http.GetAsync(ChannelUrl($"download/{PlatformName}", channel), HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        return await SaveToCacheAsync(response, LocalFileName, onProgress, ct);
    }

    /// <summary>Streams a response body into a file in the app's cache directory, reporting 0..1 progress when the length is known.</summary>
    private static async Task<string> SaveToCacheAsync(HttpResponseMessage response, string fileName, IProgress<double>? onProgress, CancellationToken ct)
    {
        var totalBytes = response.Content.Headers.ContentLength;
        var destinationPath = Path.Combine(Microsoft.Maui.Storage.FileSystem.CacheDirectory, fileName);

        await using var source = await response.Content.ReadAsStreamAsync(ct);
        await using var destination = File.Create(destinationPath);

        var buffer = new byte[81920];
        long readSoFar = 0;
        int bytesRead;
        while ((bytesRead = await source.ReadAsync(buffer, ct)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
            readSoFar += bytesRead;
            if (totalBytes is > 0)
                onProgress?.Report((double)readSoFar / totalBytes.Value);
        }

        return destinationPath;
    }

    /// <summary>
    /// Fetches the relay's path→sha256 manifest for the hosted Windows build (see
    /// <c>SecureApp.Relay.Program</c>'s own <c>/download/windows/manifest</c>/<c>/download/windows/delta</c>
    /// remarks), hashes this install's own files against it, and downloads only what actually
    /// differs. Returns null on anything that doesn't cleanly work out — the caller falls back to a
    /// full download rather than ever treating this as a hard error.
    /// </summary>
    private async Task<string?> TryDownloadWindowsDeltaAsync(string? channel, IProgress<double>? onProgress, CancellationToken ct)
    {
        try
        {
            using var http = SecureApp.Presentation.Transport.RelayHttp.CreateClient(); http.BaseAddress = await ResolveHttpBaseAsync(ct);
            var manifest = await http.GetFromJsonAsync<Dictionary<string, string>>(ChannelUrl("download/windows/manifest", channel), ct);
            if (manifest is null || manifest.Count == 0)
                return null;

            var baseDir = AppContext.BaseDirectory;
            var needed = new List<string>();
            foreach (var (relativePath, expectedHash) in manifest)
            {
                var localPath = Path.Combine(baseDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(localPath) || !string.Equals(ComputeFileSha256(localPath), expectedHash, StringComparison.OrdinalIgnoreCase))
                    needed.Add(relativePath);
            }

            // Every file the manifest lists already matches what's on disk — nothing to transfer at
            // all. In practice this means the version bump was metadata-only (shouldn't normally
            // happen, since the main exe/dll's own version is baked into their bytes), but there's
            // nothing unsafe about it: just hand back "no update needed" rather than fabricate a path.
            if (needed.Count == 0)
                return null;

            using var response = await http.PostAsJsonAsync(ChannelUrl("download/windows/delta", channel), new { paths = needed }, ct);
            if (!response.IsSuccessStatusCode)
                return null;

            return await SaveToCacheAsync(response, "secureapp-update-delta.zip", onProgress, ct);
        }
        catch
        {
            return null;
        }
    }

    private static string ComputeFileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    public async Task<string> GetDownloadUrlAsync(CancellationToken ct = default)
    {
        var baseUri = await ResolveHttpBaseAsync(ct);
        var channel = await ResolveChannelAsync(ct);
        return new Uri(baseUri, ChannelUrl($"download/{PlatformName}", channel)).ToString();
    }

    /// <summary>Appends "?channel=X" when <paramref name="channel"/> is non-null/"stable" — matches the relay's own SanitizeChannel (dev/early, else no suffix at all).</summary>
    private static string ChannelUrl(string relativePath, string? channel) =>
        channel is null ? relativePath : $"{relativePath}?channel={Uri.EscapeDataString(channel)}";

    private async Task<Uri> ResolveHttpBaseAsync(CancellationToken ct)
    {
        var configuration = await _transportSettingsRepository.GetAsync(ct);
        var wsEndpoint = configuration?.EndpointUri ?? new Uri(RelayDefaults.DefaultEndpoint);
        var scheme = wsEndpoint.Scheme == "wss" ? "https" : "http";
        var builder = new UriBuilder(wsEndpoint) { Scheme = scheme, Port = wsEndpoint.Port, Path = "/" };
        return builder.Uri;
    }

    private sealed record UpdateManifestDto(int VersionCode, string VersionName, DateTimeOffset ReleasedAtUtc);
}
