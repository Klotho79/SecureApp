using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SecureApp.Domain.Enums;
using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Domain.Interfaces.Services;

namespace SecureApp.Presentation.Transport;

/// <inheritdoc cref="IPersonInviteService"/>
/// <remarks>
/// Create is device-authenticated like every other admin call (the relay checks for the Admin role). Peek is public — the
/// invited person has no credential yet — so it needs no device auth and falls back to the relay's public address when this
/// install has no saved endpoint yet (a brand-new device that has not opened Settings once).
/// </remarks>
public sealed class HttpPersonInviteService : IPersonInviteService
{
    private static readonly JsonSerializerOptions HttpJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ITransportSettingsRepository _transportSettingsRepository;
    private readonly ISecureVaultKeyStore _vault;
    private readonly HttpClient _httpClient = RelayHttp.CreateClient(TimeSpan.FromSeconds(20));

    public HttpPersonInviteService(ITransportSettingsRepository transportSettingsRepository, ISecureVaultKeyStore vault)
    {
        _transportSettingsRepository = transportSettingsRepository ?? throw new ArgumentNullException(nameof(transportSettingsRepository));
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
    }

    public async Task<PersonInviteCreated> CreateAsync(string displayName, string email, Role role, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        if (role == Role.Admin)
            throw new InvalidOperationException("Nový člen nemůže být administrátor.");

        using var request = await RelayHttp.CreateAuthorizedRequestAsync(HttpMethod.Post, "invitations", _transportSettingsRepository, _vault, ct);
        request.Content = JsonContent.Create(new { DisplayName = displayName.Trim(), Email = email.Trim(), Role = (int)role }, options: HttpJsonOptions);
        using var response = await _httpClient.SendAsync(request, ct);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new InvalidOperationException("Pozvánky smí vytvářet jen administrátor.");
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            throw new InvalidOperationException("Server zatím pozvánky nepodporuje — nejdřív ho aktualizujte.");
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail) ? $"Server odpověděl {(int)response.StatusCode}." : detail.Trim('"'));
        }

        var created = await response.Content.ReadFromJsonAsync<InviteCreatedDto>(HttpJsonOptions, ct)
            ?? throw new InvalidOperationException("Server vrátil prázdnou odpověď.");
        return new PersonInviteCreated(created.Token, created.ExpiresAtUtc);
    }

    public async Task<PersonInviteInfo?> PeekAsync(string token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;

        var configured = (await _transportSettingsRepository.GetAsync(ct))?.EndpointUri;
        var candidates = new List<Uri>();
        if (configured is not null) candidates.Add(RelayHttp.ToHttpUri(configured));
        var publicUri = RelayHttp.ToHttpUri(new Uri(RelayDefaults.PublicEndpoint));
        if (!candidates.Any(c => c.Host == publicUri.Host)) candidates.Add(publicUri);

        Exception? lastError = null;
        foreach (var baseUri in candidates)
        {
            try
            {
                using var response = await _httpClient.GetAsync(new Uri(baseUri, $"invitations/{Uri.EscapeDataString(token.Trim())}"), ct);
                if (response.StatusCode == HttpStatusCode.NotFound)
                    return null; // unknown, used or expired — the relay says which only by omission, deliberately
                response.EnsureSuccessStatusCode();
                var info = await response.Content.ReadFromJsonAsync<InvitePeekDto>(HttpJsonOptions, ct);
                return info is null ? null : new PersonInviteInfo(info.DisplayName, info.Email, info.ExpiresAtUtc);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                lastError = ex; // unreachable on this address — try the next one
            }
        }

        throw new InvalidOperationException($"Server s pozvánkou se nepodařilo zastihnout: {(lastError is null ? "neznámá chyba" : RelayHttp.DescribeException(lastError))}");
    }

    public async Task<IReadOnlyList<OpenPersonInvite>> ListOpenAsync(CancellationToken ct = default)
    {
        using var request = await RelayHttp.CreateAuthorizedRequestAsync(HttpMethod.Get, "invitations", _transportSettingsRepository, _vault, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new InvalidOperationException("Pozvánky smí spravovat jen administrátor.");
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            throw new InvalidOperationException("Server zatím seznam pozvánek nepodporuje — nejdřív ho aktualizujte.");
        response.EnsureSuccessStatusCode();
        var items = await response.Content.ReadFromJsonAsync<List<OpenInviteDto>>(HttpJsonOptions, ct) ?? [];
        return items.Select(i => new OpenPersonInvite(i.Id, i.DisplayName, i.Email, (Role)i.Role, i.CreatedAtUtc, i.ExpiresAtUtc)).ToList();
    }

    public async Task RevokeAsync(string inviteId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inviteId);
        using var request = await RelayHttp.CreateAuthorizedRequestAsync(HttpMethod.Delete, $"invitations/{Uri.EscapeDataString(inviteId)}", _transportSettingsRepository, _vault, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new InvalidOperationException("Pozvánky smí spravovat jen administrátor.");
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("Pozvánka už neexistuje (byla použita nebo zrušena).");
        response.EnsureSuccessStatusCode();
    }

    private sealed record OpenInviteDto(string Id, string DisplayName, string Email, int Role, DateTimeOffset CreatedAtUtc, DateTimeOffset ExpiresAtUtc);
    private sealed record InviteCreatedDto(string Token, DateTimeOffset ExpiresAtUtc);
    private sealed record InvitePeekDto(string DisplayName, string Email, DateTimeOffset ExpiresAtUtc);
}
