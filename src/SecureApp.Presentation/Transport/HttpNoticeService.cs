using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using SecureApp.Domain.Enums;
using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Domain.ValueObjects;

namespace SecureApp.Presentation.Transport;

/// <inheritdoc cref="INoticeService"/>
/// <remarks>
/// A notice's title and text travel as one blob — <c>{"T":title,"B":body}</c> encrypted with the SAME shared community key the board
/// and the file library use (vault key <c>library:shared-key</c>), wire format <c>Nonce(12)+AuthTag(16)+CipherText</c> in base64 —
/// so the relay only ever stores ciphertext. Names of tabs/folders are structure, not content, and stay readable on the relay.
/// </remarks>
public sealed class HttpNoticeService : RelayServiceBase, INoticeService
{
    private const string SharedLibraryKeyVaultKey = "library:shared-key";

    private readonly ICryptoService _crypto;

    public HttpNoticeService(ITransportSettingsRepository transportSettingsRepository, ISecureVaultKeyStore vault, ICryptoService crypto)
        : base(vault, transportSettingsRepository, TimeSpan.FromSeconds(30))
    {
        _crypto = crypto ?? throw new ArgumentNullException(nameof(crypto));
    }

    public async Task<NoticeSnapshot> GetAsync(CancellationToken ct = default)
    {
        using var request = await CreateRequestAsync(HttpMethod.Get, "notices", null, ct);
        using var response = await Http.SendAsync(request, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            throw new InvalidOperationException("Server zatím oznámení se záložkami nepodporuje — nejdřív ho aktualizujte.");
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new InvalidOperationException("Zařízení není přihlášené k serveru.");
        response.EnsureSuccessStatusCode();
        var dto = await response.Content.ReadFromJsonAsync<SnapshotDto>(HttpJsonOptions, ct) ?? new SnapshotDto([], []);

        var key = await Vault.RetrieveSecretAsync(SharedLibraryKeyVaultKey, ct);
        var notices = new List<Notice>(dto.Notices.Count);
        foreach (var n in dto.Notices)
        {
            var (title, body, readable) = await TryDecryptAsync(n.ContentBlob, key, ct);
            notices.Add(new Notice(n.Id, n.SectionId, title, body, n.Important, n.CreatedAtUtc, n.UpdatedAtUtc, n.ExpiresAtUtc, n.AuthorDisplayName, readable));
        }
        return new NoticeSnapshot(
            dto.Sections.Select(s => new NoticeSection(s.Id, s.ParentId, s.Name, s.SortOrder)).ToList(),
            notices);
    }

    public async Task<NoticeSection> CreateSectionAsync(Guid? parentId, string name, CancellationToken ct = default)
    {
        using var request = await CreateRequestAsync(HttpMethod.Post, "notices/sections", new { ParentId = parentId, Name = name.Trim() }, ct);
        using var response = await Http.SendAsync(request, ct);
        await ThrowForFailureAsync(response, ct);
        var dto = await response.Content.ReadFromJsonAsync<SectionDto>(HttpJsonOptions, ct)
            ?? throw new InvalidOperationException("Server vrátil prázdnou odpověď.");
        return new NoticeSection(dto.Id, dto.ParentId, dto.Name, dto.SortOrder);
    }

    public Task RenameSectionAsync(Guid id, string name, CancellationToken ct = default)
        => SendAsync(HttpMethod.Put, $"notices/sections/{id}", new { Name = name.Trim() }, ct);

    public Task MoveSectionAsync(Guid id, Guid? newParentId, CancellationToken ct = default)
        => SendAsync(HttpMethod.Post, $"notices/sections/{id}/move", new { ParentId = newParentId }, ct);

    public Task ReorderSectionAsync(Guid id, bool up, CancellationToken ct = default)
        => SendAsync(HttpMethod.Post, $"notices/sections/{id}/reorder?up={(up ? "true" : "false")}", null, ct);

    public Task DeleteSectionAsync(Guid id, CancellationToken ct = default)
        => SendAsync(HttpMethod.Delete, $"notices/sections/{id}", null, ct);

    public async Task CreateNoticeAsync(Guid? sectionId, string title, string body, bool important, DateTimeOffset? expiresAtUtc, CancellationToken ct = default)
    {
        var blob = await EncryptAsync(title, body, ct);
        await SendAsync(HttpMethod.Post, "notices", new { SectionId = sectionId, ContentBlob = blob, Important = important, ExpiresAtUtc = expiresAtUtc }, ct);
    }

    public async Task UpdateNoticeAsync(Guid id, Guid? sectionId, string title, string body, bool important, DateTimeOffset? expiresAtUtc, CancellationToken ct = default)
    {
        var blob = await EncryptAsync(title, body, ct);
        await SendAsync(HttpMethod.Put, $"notices/{id}", new { SectionId = sectionId, ContentBlob = blob, Important = important, ExpiresAtUtc = expiresAtUtc }, ct);
    }

    public Task DeleteNoticeAsync(Guid id, CancellationToken ct = default)
        => SendAsync(HttpMethod.Delete, $"notices/{id}", null, ct);

    private async Task SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = await CreateRequestAsync(method, path, body, ct);
        using var response = await Http.SendAsync(request, ct);
        await ThrowForFailureAsync(response, ct);
    }

    /// <summary>Turns the relay's refusals into messages a person can act on.</summary>
    private static async Task ThrowForFailureAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        switch (response.StatusCode)
        {
            case HttpStatusCode.Forbidden:
                throw new InvalidOperationException("Oznámení a záložky smí upravovat jen admin nebo pověřený uživatel (modifier).");
            case HttpStatusCode.Unauthorized:
                throw new InvalidOperationException("Zařízení není přihlášené k serveru.");
            case HttpStatusCode.NotFound:
                throw new InvalidOperationException("Položka už neexistuje — obnovte seznam.");
            case HttpStatusCode.BadRequest:
                var detail = (await response.Content.ReadAsStringAsync(ct)).Trim('"');
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail) ? "Server požadavek odmítl." : detail);
            default:
                response.EnsureSuccessStatusCode();
                break;
        }
    }

    private async Task<string> EncryptAsync(string title, string body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(body))
            throw new InvalidOperationException("Vyplňte nadpis i text oznámení.");
        var key = await Vault.RetrieveSecretAsync(SharedLibraryKeyVaultKey, ct)
            ?? throw new InvalidOperationException("Nemáte klíč sdílené knihovny — nejprve ho v Nastavení vygenerujte nebo importujte.");
        var json = JsonSerializer.SerializeToUtf8Bytes(new NoticeContent(title.Trim(), body.Trim()));
        var payload = await _crypto.EncryptWithKeyAsync(json, Guid.NewGuid(), key, ct);
        return Convert.ToBase64String(SharedKeyWire.Combine(payload.Nonce, payload.AuthTag, payload.CipherText));
    }

    private async Task<(string Title, string Body, bool IsReadable)> TryDecryptAsync(string blob, byte[]? key, CancellationToken ct)
    {
        if (key is null) return ("🔒 Oznámení", "Chybí klíč sdílené knihovny — bez něj nejde oznámení přečíst.", false);
        try
        {
            var wire = Convert.FromBase64String(blob);
            if (wire.Length < SharedKeyWire.NonceLength + SharedKeyWire.AuthTagLength) return ("⚠ Oznámení", "Poškozené oznámení.", false);
            var (nonce, tag, cipher) = SharedKeyWire.Split(wire, "poškozené oznámení");
            var payload = new EncryptedPayload(Guid.Empty, EncryptionAlgorithm.Aes256Gcm, cipher, nonce, tag);
            var plaintext = await _crypto.DecryptWithKeyAsync(payload, key, ct);
            var content = JsonSerializer.Deserialize<NoticeContent>(plaintext);
            return content is null ? ("⚠ Oznámení", "Poškozené oznámení.", false) : (content.T, content.B, true);
        }
        catch
        {
            return ("🔒 Oznámení", "Nešlo dešifrovat — zkontrolujte klíč sdílené knihovny.", false);
        }
    }

    /// <summary>The encrypted payload: <c>T</c> = title, <c>B</c> = text.</summary>
    private sealed record NoticeContent(string T, string B);

    private sealed record SectionDto(Guid Id, Guid? ParentId, string Name, int SortOrder);
    private sealed record NoticeDto(Guid Id, Guid? SectionId, string ContentBlob, bool Important, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc, DateTimeOffset? ExpiresAtUtc, Guid AuthorDeviceId, string AuthorDisplayName);
    private sealed record SnapshotDto(List<SectionDto> Sections, List<NoticeDto> Notices);
}
