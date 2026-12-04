using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SecureApp.Domain.Entities;
using SecureApp.Domain.Enums;
using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Domain.ValueObjects;
using SecureApp.Presentation.Transport;

namespace SecureApp.Presentation.Library;

/// <inheritdoc cref="ISharedLibraryService"/>
/// <remarks>
/// Lives in Presentation (not Data) for the same reason <see cref="WebSocketMessageTransport"/>
/// does — needs <c>HttpClient</c> + relay endpoint/device-identity configuration — even though
/// nothing in this class is actually MAUI-specific.
///
/// Wire format for a library file's encrypted bytes: <c>Nonce (12) + AuthTag (16) + CipherText</c>
/// concatenated into one opaque blob — the relay only ever stores/serves this verbatim, it never
/// parses it. Fixed-length GCM nonce/tag sizes match <c>BouncyCastleCryptoService</c>'s own
/// constants throughout this codebase.
/// </remarks>
public sealed class HttpSharedLibraryService : ISharedLibraryService
{
    private const string SharedLibraryKeyVaultKey = "library:shared-key";

    private static readonly JsonSerializerOptions HttpJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ICryptoService _crypto;
    private readonly ISecureVaultKeyStore _vault;
    private readonly ITransportSettingsRepository _transportSettingsRepository;
    private readonly IServiceScopeFactory _scopeFactory;

    // HttpClient's own default Timeout (100s) is sized for ordinary API calls, not for uploading/
    // downloading a real document over a slow connection — this app is explicitly meant to be
    // usable off the home LAN, over a WireGuard tunnel on mobile data (see DEVELOPMENT_PLAN.md's
    // 2026-08-30/09-06 VPN verification notes), where a multi-megabyte file can genuinely take
    // longer than 100 seconds without anything being actually wrong. 5 minutes is a generous margin
    // for a document-sized file even on a slow cellular connection, not an attempt to support
    // arbitrarily large transfers.
    private readonly HttpClient _httpClient = SecureApp.Presentation.Transport.RelayHttp.CreateClient(TimeSpan.FromMinutes(5));

    /// <summary>Response header on GET library/files/{id}: "none" = the body is the plain file (see DownloadDecryptedAsync).</summary>
    public const string PlainContentHeader = "X-Library-Encryption";

    public HttpSharedLibraryService(
        ICryptoService crypto,
        ISecureVaultKeyStore vault,
        ITransportSettingsRepository transportSettingsRepository,
        IServiceScopeFactory scopeFactory)
    {
        _crypto = crypto ?? throw new ArgumentNullException(nameof(crypto));
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _transportSettingsRepository = transportSettingsRepository ?? throw new ArgumentNullException(nameof(transportSettingsRepository));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
    }

    public async Task<bool> HasSharedKeyAsync(CancellationToken ct = default)
        => await _vault.RetrieveSecretAsync(SharedLibraryKeyVaultKey, ct) is not null;

    public async Task<string> GenerateSharedKeyAsync(CancellationToken ct = default)
    {
        var key = RandomNumberGenerator.GetBytes(32);
        await _vault.StoreSecretAsync(SharedLibraryKeyVaultKey, key, ct);
        return Convert.ToBase64String(key);
    }

    public async Task ImportSharedKeyAsync(string keyBlob, CancellationToken ct = default)
    {
        byte[] key;
        try
        {
            key = Convert.FromBase64String(keyBlob.Trim());
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException("Tohle nevypadá jako platný klíč sdílené knihovny.", ex);
        }

        if (key.Length != 32)
            throw new InvalidOperationException("Tohle nevypadá jako platný klíč sdílené knihovny (špatná délka).");

        await _vault.StoreSecretAsync(SharedLibraryKeyVaultKey, key, ct);
    }

    public async Task<string> ExportSharedKeyAsync(CancellationToken ct = default)
    {
        var key = await _vault.RetrieveSecretAsync(SharedLibraryKeyVaultKey, ct)
            ?? throw new InvalidOperationException("Na tomto zařízení zatím není nastavený žádný klíč sdílené knihovny.");
        return Convert.ToBase64String(key);
    }

    public async Task<SharedLibraryFileSummary> UploadAsync(string folderPath, string fileName, IReadOnlyList<string> tags, Stream content, bool listed = true, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, ct);
        var plaintext = buffer.ToArray();

        var key = await GetSharedKeyAsync(ct);
        var payload = await _crypto.EncryptWithKeyAsync(plaintext, Guid.NewGuid(), key, ct);
        var wireBytes = SharedKeyWire.Combine(payload.Nonce, payload.AuthTag, payload.CipherText);
        var contentHash = Convert.ToHexStringLower(SHA256.HashData(wireBytes));

        var endpoint = await GetHttpEndpointAsync(ct);
        var tagsParam = string.Join(",", tags ?? []);
        // listed=false -> a private chat attachment: same encrypted storage, but hidden from the library
        // browser (2026-09-14). Only send the flag when private, so the default stays a normal upload.
        var listedParam = listed ? string.Empty : "&listed=false";
        var uri = new Uri(endpoint,
            $"library/files?folderPath={Uri.EscapeDataString(folderPath ?? string.Empty)}&fileName={Uri.EscapeDataString(fileName)}&tags={Uri.EscapeDataString(tagsParam)}&contentHash={contentHash}{listedParam}");

        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new ByteArrayContent(wireBytes) };
        await AddDeviceAuthAsync(request, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();

        var dto = await response.Content.ReadFromJsonAsync<LibraryFileDto>(HttpJsonOptions, ct)
            ?? throw new InvalidOperationException("Relay vrátil prázdnou odpověď při nahrávání.");
        return ToSummary(dto);
    }

    public async Task<IReadOnlyList<SharedLibraryFileSummary>> SearchAsync(string? query = null, string? folderPath = null, string? tag = null, CancellationToken ct = default)
    {
        var endpoint = await GetHttpEndpointAsync(ct);
        var uri = new Uri(endpoint,
            $"library/files?query={Uri.EscapeDataString(query ?? string.Empty)}&folderPath={Uri.EscapeDataString(folderPath ?? string.Empty)}&tag={Uri.EscapeDataString(tag ?? string.Empty)}");

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        await AddDeviceAuthAsync(request, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();

        var dtos = await response.Content.ReadFromJsonAsync<List<LibraryFileDto>>(HttpJsonOptions, ct) ?? [];
        return dtos.Select(ToSummary).ToList();
    }

    public async Task<Document> DownloadAndImportAsync(Guid libraryFileId, Guid? localFolderId = null, CancellationToken ct = default)
    {
        // 2026-09-11: reuse an already-imported local copy instead of re-downloading over the network
        // every time. Opening a chat attachment used to re-fetch the whole (often multi-MB) file from
        // the relay on every tap — the real latency the user hit — and pile up a duplicate Document
        // each time. The bytes are already decrypted and stored locally after the first open, so this
        // returns instantly for a repeat open and never touches the relay.
        using (var lookupScope = _scopeFactory.CreateScope())
        {
            var documentRepository = lookupScope.ServiceProvider.GetRequiredService<IDocumentRepository>();
            var cached = await documentRepository.GetBySourceLibraryFileIdAsync(libraryFileId, ct);
            if (cached is not null)
                return cached;
        }

        var (plaintext, fileName) = await DownloadDecryptedAsync(libraryFileId, ct);

        using var scope = _scopeFactory.CreateScope();
        var importService = scope.ServiceProvider.GetRequiredService<IDocumentImportService>();
        using var plaintextStream = new MemoryStream(plaintext);
        // Tag the imported copy with its library-file id so the next open reuses it (see the cache
        // lookup at the top of this method).
        return await importService.ImportAsync(plaintextStream, fileName, localFolderId, libraryFileId, ct);
    }

    public async Task<(byte[] Content, string FileName)> DownloadDecryptedAsync(Guid libraryFileId, CancellationToken ct = default)
    {
        var endpoint = await GetHttpEndpointAsync(ct);
        var uri = new Uri(endpoint, $"library/files/{libraryFileId}");

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        await AddDeviceAuthAsync(request, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();

        var fileName = response.Headers.TryGetValues("X-File-Name", out var fileNameValues)
            ? Uri.UnescapeDataString(fileNameValues.First())
            : $"{libraryFileId:N}.bin";

        var wireBytes = await response.Content.ReadAsByteArrayAsync(ct);

        // 2026-11-18 (user: library files no longer encrypted; personal documents and chat stay encrypted): a file the
        // relay marks as stored in the clear is the file itself. Read first, so that every device already understands
        // such files before the relay starts storing them that way; a relay that doesn't send the header stores
        // ciphertext only.
        if (response.Headers.TryGetValues(PlainContentHeader, out var encodingValues)
            && string.Equals(encodingValues.FirstOrDefault(), "none", StringComparison.OrdinalIgnoreCase))
            return (wireBytes, fileName);

        var (nonce, authTag, cipherText) = SharedKeyWire.Split(wireBytes, "Stažený soubor ze sdílené knihovny je příliš krátký, aby mohl obsahovat platná data.");

        var key = await GetSharedKeyAsync(ct);
        var payload = new EncryptedPayload(libraryFileId, EncryptionAlgorithm.Aes256Gcm, cipherText, nonce, authTag);

        try
        {
            return (await _crypto.DecryptWithKeyAsync(payload, key, ct), fileName);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Tento soubor se nepodařilo dešifrovat — zkontrolujte, že váš klíč sdílené knihovny odpovídá klíči toho, kdo soubor nahrál.", ex);
        }
    }

    public async Task DeleteAsync(Guid libraryFileId, CancellationToken ct = default)
    {
        var endpoint = await GetHttpEndpointAsync(ct);
        var uri = new Uri(endpoint, $"library/files/{libraryFileId}");

        using var request = new HttpRequestMessage(HttpMethod.Delete, uri);
        await AddDeviceAuthAsync(request, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidOperationException("soubor už v knihovně není, nebo ho smí smazat jen Admin, Modifier či ten, kdo ho nahrál.");
        response.EnsureSuccessStatusCode();
    }

    public async Task PublishToLibraryAsync(Guid libraryFileId, string? folderPath = null, CancellationToken ct = default)
    {
        var endpoint = await GetHttpEndpointAsync(ct);
        var uri = new Uri(endpoint, $"library/files/{libraryFileId}/publish?folderPath={Uri.EscapeDataString(folderPath ?? string.Empty)}");

        using var request = new HttpRequestMessage(HttpMethod.Post, uri);
        await AddDeviceAuthAsync(request, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
    }

    // --- Library sub-categories + links (2026-10-02) — see LibrarySubcategorySummary's own remarks.
    // Plain JSON over the ordinary device-authed HTTP channel, same shape as directory/contacts —
    // nothing here is ciphertext (a sub-category name and a public link are not secret).

    public async Task<LibrarySubcategorySummary> CreateSubcategoryAsync(string parentCategory, string name, CancellationToken ct = default)
    {
        var endpoint = await GetHttpEndpointAsync(ct);
        var uri = new Uri(endpoint, "library/subcategories");

        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = JsonContent.Create(new { ParentCategory = parentCategory, Name = name }, options: HttpJsonOptions)
        };
        await AddDeviceAuthAsync(request, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();

        var dto = await response.Content.ReadFromJsonAsync<LibrarySubcategoryDto>(HttpJsonOptions, ct)
            ?? throw new InvalidOperationException("Relay vrátil prázdnou odpověď při vytváření podkategorie.");
        return ToSubcategorySummary(dto);
    }

    public async Task<IReadOnlyList<LibrarySubcategorySummary>> ListSubcategoriesAsync(string parentCategory, CancellationToken ct = default)
    {
        var endpoint = await GetHttpEndpointAsync(ct);
        var uri = new Uri(endpoint, $"library/subcategories?parent={Uri.EscapeDataString(parentCategory)}");

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        await AddDeviceAuthAsync(request, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();

        var dtos = await response.Content.ReadFromJsonAsync<List<LibrarySubcategoryDto>>(HttpJsonOptions, ct) ?? [];
        return dtos.Select(ToSubcategorySummary).ToList();
    }

    public async Task DeleteSubcategoryAsync(Guid id, CancellationToken ct = default)
    {
        var endpoint = await GetHttpEndpointAsync(ct);
        var uri = new Uri(endpoint, $"library/subcategories/{id}");

        using var request = new HttpRequestMessage(HttpMethod.Delete, uri);
        await AddDeviceAuthAsync(request, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        // 2026-11-18: only an empty branch may go, and only for Admin/Modifier/Redaktor (or whoever created it).
        if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
            throw new InvalidOperationException("větev není prázdná — nejdřív z ní přesuňte soubory, odkazy a podkategorie.");
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidOperationException("větev už neexistuje, nebo ji smí smazat jen Admin, Modifier, Redaktor či ten, kdo ji založil.");
        response.EnsureSuccessStatusCode();
    }

    public async Task<IReadOnlyList<Guid>> ListRemovedAsync(CancellationToken ct = default)
    {
        var endpoint = await GetHttpEndpointAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint, "library/removed"));
        await AddDeviceAuthAsync(request, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return []; // a relay from before 2026-11-18
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<Guid>>(HttpJsonOptions, ct) ?? [];
    }

    public async Task MoveFileAsync(Guid libraryFileId, string folderPath, CancellationToken ct = default)
    {
        var endpoint = await GetHttpEndpointAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, $"library/files/{libraryFileId}/move"))
        {
            Content = JsonContent.Create(new { FolderPath = folderPath }, options: HttpJsonOptions),
        };
        await AddDeviceAuthAsync(request, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
            throw new InvalidOperationException("přesouvat materiály smí jen Admin, Modifier nebo Redaktor.");
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidOperationException("soubor už v knihovně není.");
        response.EnsureSuccessStatusCode();
    }

    public async Task<LibraryLinkSummary> CreateLinkAsync(Guid subcategoryId, string title, string url, CancellationToken ct = default)
    {
        var endpoint = await GetHttpEndpointAsync(ct);
        var uri = new Uri(endpoint, "library/links");

        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = JsonContent.Create(new { SubcategoryId = subcategoryId, Title = title, Url = url }, options: HttpJsonOptions)
        };
        await AddDeviceAuthAsync(request, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();

        var dto = await response.Content.ReadFromJsonAsync<LibraryLinkDto>(HttpJsonOptions, ct)
            ?? throw new InvalidOperationException("Relay vrátil prázdnou odpověď při vytváření odkazu.");
        return ToLinkSummary(dto);
    }

    public async Task<IReadOnlyList<LibraryLinkSummary>> ListLinksAsync(Guid subcategoryId, CancellationToken ct = default)
    {
        var endpoint = await GetHttpEndpointAsync(ct);
        var uri = new Uri(endpoint, $"library/links?subcategoryId={subcategoryId}");

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        await AddDeviceAuthAsync(request, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();

        var dtos = await response.Content.ReadFromJsonAsync<List<LibraryLinkDto>>(HttpJsonOptions, ct) ?? [];
        return dtos.Select(ToLinkSummary).ToList();
    }

    public async Task DeleteLinkAsync(Guid id, CancellationToken ct = default)
    {
        var endpoint = await GetHttpEndpointAsync(ct);
        var uri = new Uri(endpoint, $"library/links/{id}");

        using var request = new HttpRequestMessage(HttpMethod.Delete, uri);
        await AddDeviceAuthAsync(request, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
    }

    private static LibrarySubcategorySummary ToSubcategorySummary(LibrarySubcategoryDto dto) =>
        new(dto.Id, dto.ParentCategory, dto.Name, dto.CreatedByDeviceId.ToString(), dto.CreatedAtUtc);

    private static LibraryLinkSummary ToLinkSummary(LibraryLinkDto dto) =>
        new(dto.Id, dto.SubcategoryId, dto.Title, dto.Url, dto.CreatedByDeviceId.ToString(), dto.CreatedAtUtc);

    private sealed record LibrarySubcategoryDto(Guid Id, string ParentCategory, string Name, Guid CreatedByDeviceId, DateTimeOffset CreatedAtUtc);
    private sealed record LibraryLinkDto(Guid Id, Guid SubcategoryId, string Title, string Url, Guid CreatedByDeviceId, DateTimeOffset CreatedAtUtc);

    // --- Relay-mediated shared-library-key escrow (2026-09-11) — see ISharedLibraryService's own
    // remarks. Uses only the crypto primitives already in this codebase: ML-KEM EncapsulateAsync
    // against a recipient's raw directory public key + AES-256-GCM under a shared secret HKDF'd to a
    // fixed length. The relay never sees the plaintext key — only per-recipient ML-KEM ciphertext.

    private const string WrapKeyInfo = "library-key-wrap-v1";

    /// <summary>
    /// A member's escrowed copy only has to be published again when the key or that member's identity
    /// changed — every call mints fresh ML-KEM ciphertexts, so re-publishing the same inputs every ~3-minute
    /// sweep just churned the relay's table (2026-10-24: ~8 400 POSTs a day, each an ML-KEM encapsulation on
    /// the phone and a database write on the Pi). Published successfully = remembered here for
    /// <see cref="WrappedKeyRefreshAfter"/>, as a safety net in case the relay lost the rows; a new member, a
    /// rotated identity key, a new shared key, or a failed POST all publish at the next sweep.
    /// </summary>
    private static readonly TimeSpan WrappedKeyRefreshAfter = TimeSpan.FromHours(24);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _wrappedKeyPublishedAtUtc = new();

    public async Task PublishWrappedKeyForMembersAsync(CancellationToken ct = default)
    {
        var keyBytes = await _vault.RetrieveSecretAsync(SharedLibraryKeyVaultKey, ct);
        if (keyBytes is null)
            return; // nothing to publish — this device doesn't have the key

        using var scope = _scopeFactory.CreateScope();
        var directory = scope.ServiceProvider.GetRequiredService<IContactDirectoryService>();
        var members = await directory.ListMembersAsync(ct);
        if (members.Count == 0)
            return;

        // Identifies "this key wrapped for this member's current identity key" without keeping the key around.
        var keyFingerprint = Convert.ToHexString(SHA256.HashData(keyBytes), 0, 6);
        var now = DateTimeOffset.UtcNow;
        var due = members.Where(m =>
            !_wrappedKeyPublishedAtUtc.TryGetValue(WrappedKeyId(keyFingerprint, m), out var at) || now - at >= WrappedKeyRefreshAfter).ToList();
        if (due.Count == 0)
            return;

        var endpoint = await GetHttpEndpointAsync(ct);
        var uri = new Uri(endpoint, "library/wrapped-keys");

        foreach (var member in due)
        {
            try
            {
                var (kemCipherText, sharedSecret) = await _crypto.EncapsulateAsync(member.PublicKey, ct);
                var wrapKey = await _crypto.DeriveKeyAsync(sharedSecret, null, WrapKeyInfo, 32, ct);
                var payload = await _crypto.EncryptWithKeyAsync(keyBytes, Guid.NewGuid(), wrapKey, ct);
                var blob = EncodeWrappedBlob(kemCipherText, payload.Nonce, payload.AuthTag, payload.CipherText);

                using var request = new HttpRequestMessage(HttpMethod.Post, uri)
                {
                    Content = JsonContent.Create(new { RecipientDeviceId = member.RelayDeviceId, WrappedBlob = blob }, options: HttpJsonOptions)
                };
                await AddDeviceAuthAsync(request, ct);
                using var response = await _httpClient.SendAsync(request, ct);
                response.EnsureSuccessStatusCode();

                _wrappedKeyPublishedAtUtc[WrappedKeyId(keyFingerprint, member)] = now;
            }
            catch
            {
                // Best-effort per member — one failure must never stop wrapping for the rest (and, not being
                // remembered above, it is simply tried again at the next sweep).
            }
        }
    }

    private static string WrappedKeyId(string keyFingerprint, DirectoryMember member) =>
        $"{keyFingerprint}:{member.RelayDeviceId:N}:{Convert.ToHexString(SHA256.HashData(member.PublicKey), 0, 6)}";

    public async Task<bool> TryImportWrappedKeyAsync(CancellationToken ct = default)
    {
        if (await _vault.RetrieveSecretAsync(SharedLibraryKeyVaultKey, ct) is not null)
            return false; // already have it

        var endpoint = await GetHttpEndpointAsync(ct);
        var uri = new Uri(endpoint, "library/wrapped-key");

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        await AddDeviceAuthAsync(request, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return false; // nothing escrowed for this device yet
        response.EnsureSuccessStatusCode();

        var dto = await response.Content.ReadFromJsonAsync<WrappedKeyDto>(HttpJsonOptions, ct);
        if (dto is null || string.IsNullOrEmpty(dto.WrappedBlob))
            return false;

        var (kemCipherText, nonce, authTag, cipherText) = DecodeWrappedBlob(dto.WrappedBlob);

        using var scope = _scopeFactory.CreateScope();
        var messaging = scope.ServiceProvider.GetRequiredService<IMessagingService>();
        var identityKeyId = await messaging.GetLocalIdentityKeyIdAsync(ct);

        var sharedSecret = await _crypto.DecapsulateAsync(identityKeyId, kemCipherText, ct);
        var wrapKey = await _crypto.DeriveKeyAsync(sharedSecret, null, WrapKeyInfo, 32, ct);
        var payload = new EncryptedPayload(Guid.NewGuid(), EncryptionAlgorithm.Aes256Gcm, cipherText, nonce, authTag);
        var keyBytes = await _crypto.DecryptWithKeyAsync(payload, wrapKey, ct);
        if (keyBytes.Length != 32)
            return false;

        await _vault.StoreSecretAsync(SharedLibraryKeyVaultKey, keyBytes, ct);
        return true;
    }

    private static string EncodeWrappedBlob(byte[] kem, byte[] nonce, byte[] authTag, byte[] cipherText)
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            WriteChunk(w, kem);
            WriteChunk(w, nonce);
            WriteChunk(w, authTag);
            WriteChunk(w, cipherText);
        }
        return Convert.ToBase64String(stream.ToArray());
    }

    private static (byte[] Kem, byte[] Nonce, byte[] AuthTag, byte[] CipherText) DecodeWrappedBlob(string blob)
    {
        using var stream = new MemoryStream(Convert.FromBase64String(blob));
        using var r = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var kem = ReadChunk(r);
        var nonce = ReadChunk(r);
        var authTag = ReadChunk(r);
        var cipherText = ReadChunk(r);
        return (kem, nonce, authTag, cipherText);
    }

    private static void WriteChunk(BinaryWriter w, byte[] data)
    {
        w.Write((ushort)data.Length);
        w.Write(data);
    }

    private static byte[] ReadChunk(BinaryReader r)
    {
        var length = r.ReadUInt16();
        return r.ReadBytes(length);
    }

    private sealed record WrappedKeyDto(string WrappedBlob);

    private async Task<byte[]> GetSharedKeyAsync(CancellationToken ct)
    {
        if (await _vault.RetrieveSecretAsync(SharedLibraryKeyVaultKey, ct) is { } key)
            return key;

        // The admin's device wraps the key for a new member on its own sweep; pulling it here on demand removes
        // the wait (and the manual-fix wording) when a new member opens a document right after being approved.
        try { await TryImportWrappedKeyAsync(ct); } catch (Exception) when (!ct.IsCancellationRequested) { }

        return await _vault.RetrieveSecretAsync(SharedLibraryKeyVaultKey, ct)
            ?? throw new InvalidOperationException("Klíč knihovny se k vám ještě nedostal — správce ho předá automaticky během pár minut, zkuste to prosím za chvíli.");
    }

    private Task<Uri> GetHttpEndpointAsync(CancellationToken ct) => RelayHttp.GetHttpEndpointAsync(_transportSettingsRepository, ct);

    private Task AddDeviceAuthAsync(HttpRequestMessage request, CancellationToken ct) => RelayHttp.AddDeviceAuthAsync(request, _transportSettingsRepository, _vault, ct);

    private static SharedLibraryFileSummary ToSummary(LibraryFileDto dto) =>
        new(dto.Id, dto.FolderPath, dto.FileName, dto.Tags, dto.SizeBytes, dto.UploadedByDeviceId.ToString(), dto.UploadedAtUtc);

    private sealed record LibraryFileDto(Guid Id, string FolderPath, string FileName, List<string> Tags, long SizeBytes, Guid UploadedByDeviceId, DateTimeOffset UploadedAtUtc);
}
