using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Domain.ValueObjects;
using SecureApp.Presentation.Infrastructure;
using SecureApp.Presentation.Transport;

namespace SecureApp.Presentation.Identity;

/// <inheritdoc cref="IChatHistoryBackupService"/>
/// <remarks>
/// One sealed blob per account: gzip(history JSON) under AES-256-GCM. Argon2id (64 MiB, 3 passes) turns e-mail + account
/// password into 64 bytes — the first half is the relay's lookup id, the second the AES key — so even someone holding the
/// relay's database pays Argon2 for every password guess (the older SHA-256 identity-backup key offers no such protection,
/// which is why the history deliberately does NOT reuse it). Before every upload the copy another device may have put on
/// the relay is merged in, so two phones of one account add to the same history instead of overwriting each other.
/// </remarks>
public sealed class ChatHistoryBackupService : IChatHistoryBackupService
{
    private const string KeysSecret = "account:history-keys";
    private const string LastUploadSecret = "account:history-last-upload";
    private const int ArgonMemoryKib = 64 * 1024;
    private const int ArgonIterations = 3;
    private const int ArgonParallelism = 2;
    private static readonly Guid SealCorrelationId = new("5b0a8d6e-1f1c-4f43-9a52-7c3b8f1d2a10");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly SemaphoreSlim RunGate = new(1, 1);

    private readonly ICryptoService _crypto;
    private readonly ISecureVaultKeyStore _vault;
    private readonly HttpClient _http = RelayHttp.CreateClient(TimeSpan.FromMinutes(3));

    public ChatHistoryBackupService(ICryptoService crypto, ISecureVaultKeyStore vault)
    {
        _crypto = crypto ?? throw new ArgumentNullException(nameof(crypto));
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
    }

    public async Task RememberAccountPasswordAsync(string email, string password, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password)) return;
        var keys = await Task.Run(() => DeriveKeys(email, password), ct);
        await StoreKeysAsync(email, keys);
    }

    public async Task<int> RestoreAsync(Uri relayEndpoint, string email, string password, CancellationToken ct = default)
    {
        if (!ChatPlatform.IsEncryptedChatSupported) return 0;

        var keys = await Task.Run(() => DeriveKeys(email, password), ct);
        using var response = await _http.GetAsync(new Uri(RelayHttp.ToHttpUri(relayEndpoint), $"chat-history/{keys.LookupId}"), ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            await StoreKeysAsync(email, keys);
            return 0;
        }
        response.EnsureSuccessStatusCode();
        var blob = await response.Content.ReadAsByteArrayAsync(ct);

        var added = await ImportBlobAsync(blob, keys, ct);
        await StoreKeysAsync(email, keys);
        // What is on the relay is now fully part of this device: the next backup only needs to upload when something new appears.
        await StoreLastUploadAsync(Convert.ToHexStringLower(SHA256.HashData(blob)), -1);
        return added;
    }

    public async Task<ChatHistoryBackupResult> BackupAsync(bool force = false, CancellationToken ct = default)
    {
        if (!ChatPlatform.IsEncryptedChatSupported) return new(ChatHistoryBackupOutcome.NothingToBackUp);
        if (!await RunGate.WaitAsync(0, ct)) return new(ChatHistoryBackupOutcome.Unchanged);
        try
        {
            if (await LoadKeysAsync() is not { } keys) return new(ChatHistoryBackupOutcome.NotAvailable);
            var services = Microsoft.Maui.IPlatformApplication.Current?.Services;
            if (services is null) return new(ChatHistoryBackupOutcome.NotAvailable);

            using var scope = services.CreateScope();
            var settings = scope.ServiceProvider.GetRequiredService<ITransportSettingsRepository>();
            var configuration = await settings.GetAsync(ct);
            if (configuration?.AssignedDeviceId is null) return new(ChatHistoryBackupOutcome.NotAvailable);
            var http = RelayHttp.ToHttpUri(configuration.EndpointUri ?? new Uri(RelayDefaults.DefaultEndpoint));
            var transfer = scope.ServiceProvider.GetRequiredService<IChatHistoryTransfer>();
            var (lastHash, lastCount) = await LoadLastUploadAsync();

            // 1) Merge what another device of this account has put on the relay since we last looked.
            var merged = 0;
            using (var get = await _http.GetAsync(new Uri(http, $"chat-history/{keys.LookupId}"), ct))
            {
                if (get.IsSuccessStatusCode)
                {
                    var remote = await get.Content.ReadAsByteArrayAsync(ct);
                    var remoteHash = Convert.ToHexStringLower(SHA256.HashData(remote));
                    if (remoteHash != lastHash)
                    {
                        try
                        {
                            merged = await ImportBlobAsync(remote, keys, ct, transfer);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            // A copy we cannot open (the password was changed elsewhere) must never be overwritten blindly.
                            AppLog.Warning(nameof(ChatHistoryBackupService), "the history backup on the relay cannot be opened with this device's key — not overwriting it", ex);
                            return new(ChatHistoryBackupOutcome.NotAvailable);
                        }
                    }
                }
                else if (get.StatusCode != System.Net.HttpStatusCode.NotFound)
                {
                    get.EnsureSuccessStatusCode();
                }
            }

            // 2) Export, and skip the upload when there is nothing new.
            var export = await transfer.ExportAsync(ct);
            if (export.MessageCount == 0) return new(ChatHistoryBackupOutcome.NothingToBackUp);
            if (!force && merged == 0 && export.MessageCount == lastCount) return new(ChatHistoryBackupOutcome.Unchanged, export.MessageCount);

            // 3) Seal and upload.
            var sealedBlob = await SealAsync(export.Json, keys, ct);
            using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(http, $"chat-history/{keys.LookupId}"))
            {
                Content = new ByteArrayContent(sealedBlob) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } },
            };
            await RelayHttp.AddDeviceAuthAsync(request, scope.ServiceProvider.GetRequiredService<ITransportSettingsRepository>(), _vault, ct);
            using var put = await _http.SendAsync(request, ct);
            put.EnsureSuccessStatusCode();

            await StoreLastUploadAsync(Convert.ToHexStringLower(SHA256.HashData(sealedBlob)), export.MessageCount);
            return new(ChatHistoryBackupOutcome.Uploaded, export.MessageCount, merged);
        }
        finally
        {
            RunGate.Release();
        }
    }

    // --- sealing --------------------------------------------------------------------------------------------------------

    private async Task<byte[]> SealAsync(byte[] json, HistoryKeys keys, CancellationToken ct)
    {
        byte[] gzipped;
        using (var buffer = new MemoryStream())
        {
            using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
                gzip.Write(json);
            gzipped = buffer.ToArray();
        }

        var encrypted = await _crypto.EncryptWithKeyAsync(gzipped, SealCorrelationId, keys.AesKey, ct);
        return JsonSerializer.SerializeToUtf8Bytes(new Envelope(1, encrypted.Nonce, encrypted.AuthTag, encrypted.CipherText), JsonOptions);
    }

    private async Task<byte[]> OpenAsync(byte[] blob, HistoryKeys keys, CancellationToken ct)
    {
        var envelope = JsonSerializer.Deserialize<Envelope>(blob, JsonOptions)
            ?? throw new InvalidOperationException("Záloha historie chatů je poškozená.");
        byte[] gzipped;
        try
        {
            gzipped = await _crypto.DecryptWithKeyAsync(
                new EncryptedPayload(Guid.Empty, Domain.Enums.EncryptionAlgorithm.Aes256Gcm, envelope.CipherText, envelope.Nonce, envelope.AuthTag), keys.AesKey, ct);
        }
        catch (Domain.Exceptions.EncryptionOperationException ex)
        {
            throw new InvalidOperationException("Špatné heslo, nebo je záloha historie poškozená.", ex);
        }

        using var gzip = new GZipStream(new MemoryStream(gzipped), CompressionMode.Decompress);
        using var output = new MemoryStream();
        await gzip.CopyToAsync(output, ct);
        return output.ToArray();
    }

    private async Task<int> ImportBlobAsync(byte[] blob, HistoryKeys keys, CancellationToken ct, IChatHistoryTransfer? transfer = null)
    {
        var json = await OpenAsync(blob, keys, ct);
        if (transfer is not null)
            return await transfer.ImportAsync(json, ct);

        var services = Microsoft.Maui.IPlatformApplication.Current?.Services
            ?? throw new InvalidOperationException("Aplikace ještě není plně spuštěná.");
        using var scope = services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IChatHistoryTransfer>().ImportAsync(json, ct);
    }

    // --- keys -----------------------------------------------------------------------------------------------------------

    private sealed record HistoryKeys(string Email, string LookupId, byte[] AesKey);

    private sealed record StoredKeys(string Email, byte[] Output);

    /// <summary>Argon2id over the password with a salt derived from the e-mail (so the lookup id can be recomputed by any device from e-mail + password alone). The 64-byte output is split into lookup id and AES key.</summary>
    private static HistoryKeys DeriveKeys(string email, string password)
    {
        var normalized = email.Trim().ToLowerInvariant();
        var salt = SHA256.HashData(Encoding.UTF8.GetBytes("SecureApp chat history v1\0" + normalized));
        var parameters = new Argon2Parameters.Builder(Argon2Parameters.Argon2id)
            .WithVersion(Argon2Parameters.Version13)
            .WithSalt(salt)
            .WithIterations(ArgonIterations)
            .WithMemoryAsKB(ArgonMemoryKib)
            .WithParallelism(ArgonParallelism)
            .Build();
        var generator = new Argon2BytesGenerator();
        generator.Init(parameters);
        var output = new byte[64];
        generator.GenerateBytes(Encoding.UTF8.GetBytes(password), output);
        return FromOutput(normalized, output);
    }

    private static HistoryKeys FromOutput(string email, byte[] output)
        => new(email, Convert.ToHexStringLower(output.AsSpan(0, 32)), output.AsSpan(32, 32).ToArray());

    private Task StoreKeysAsync(string email, HistoryKeys keys)
    {
        var output = new byte[64];
        Convert.FromHexString(keys.LookupId).CopyTo(output, 0);
        keys.AesKey.CopyTo(output, 32);
        return _vault.StoreSecretAsync(KeysSecret, JsonSerializer.SerializeToUtf8Bytes(new StoredKeys(email.Trim().ToLowerInvariant(), output), JsonOptions));
    }

    private async Task<HistoryKeys?> LoadKeysAsync()
    {
        try
        {
            if (await _vault.RetrieveSecretAsync(KeysSecret) is not { } bytes) return null;
            var stored = JsonSerializer.Deserialize<StoredKeys>(bytes, JsonOptions);
            return stored is { Output.Length: 64 } ? FromOutput(stored.Email, stored.Output) : null;
        }
        catch
        {
            return null;
        }
    }

    private Task StoreLastUploadAsync(string hash, int messageCount)
        => _vault.StoreSecretAsync(LastUploadSecret, Encoding.UTF8.GetBytes($"{hash}|{messageCount}"));

    private async Task<(string Hash, int Count)> LoadLastUploadAsync()
    {
        try
        {
            if (await _vault.RetrieveSecretAsync(LastUploadSecret) is not { } bytes) return (string.Empty, -1);
            var parts = Encoding.UTF8.GetString(bytes).Split('|');
            return (parts[0], parts.Length > 1 && int.TryParse(parts[1], out var count) ? count : -1);
        }
        catch
        {
            return (string.Empty, -1);
        }
    }

    private sealed record Envelope(int Version, byte[] Nonce, byte[] AuthTag, byte[] CipherText);
}
