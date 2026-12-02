using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Domain.Interfaces.Services;

namespace SecureApp.Presentation.Transport;

/// <inheritdoc cref="IAnnouncementService"/>
/// <remarks>Device-authenticated like every other relay call; the admin calls are additionally gated by the relay (Admin role).</remarks>
public sealed class HttpAnnouncementService : IAnnouncementService
{
    private static readonly JsonSerializerOptions HttpJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ITransportSettingsRepository _transportSettingsRepository;
    private readonly ISecureVaultKeyStore _vault;
    private readonly HttpClient _httpClient = RelayHttp.CreateClient(TimeSpan.FromSeconds(20));

    public HttpAnnouncementService(ITransportSettingsRepository transportSettingsRepository, ISecureVaultKeyStore vault)
    {
        _transportSettingsRepository = transportSettingsRepository ?? throw new ArgumentNullException(nameof(transportSettingsRepository));
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
    }

    public async Task<IReadOnlyList<Announcement>> GetPendingAsync(CancellationToken ct = default)
    {
        using var request = await RelayHttp.CreateAuthorizedRequestAsync(HttpMethod.Get, "announcements", _transportSettingsRepository, _vault, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        // A relay without announcements (older build) or a device without credentials simply has nothing to show.
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.Unauthorized)
            return [];
        response.EnsureSuccessStatusCode();
        var items = await response.Content.ReadFromJsonAsync<List<AnnouncementDto>>(HttpJsonOptions, ct) ?? [];
        return items.Select(i => new Announcement(i.Id, i.Title, i.Body, ToLevel(i.Level), i.CreatedAtUtc)).ToList();
    }

    public async Task<IReadOnlyList<AnnouncementEntry>> GetHistoryAsync(CancellationToken ct = default)
    {
        using var request = await RelayHttp.CreateAuthorizedRequestAsync(HttpMethod.Get, "announcements/all", _transportSettingsRepository, _vault, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            throw new InvalidOperationException("Server zatím oznámení nepodporuje — nejdřív ho aktualizujte.");
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new InvalidOperationException("Zařízení není přihlášené k serveru.");
        response.EnsureSuccessStatusCode();
        var items = await response.Content.ReadFromJsonAsync<List<AnnouncementHistoryDto>>(HttpJsonOptions, ct) ?? [];
        return items.Select(i => new AnnouncementEntry(i.Id, i.Title, i.Body, ToLevel(i.Level), i.CreatedAtUtc, i.Acknowledged)).ToList();
    }

    public async Task AcknowledgeAsync(Guid id, CancellationToken ct = default)
    {
        using var request = await RelayHttp.CreateAuthorizedRequestAsync(HttpMethod.Post, $"announcements/{id}/ack", _transportSettingsRepository, _vault, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        // 404 = the admin already withdrew it: nothing left to acknowledge.
        if (response.StatusCode == HttpStatusCode.NotFound) return;
        response.EnsureSuccessStatusCode();
    }

    public async Task<IReadOnlyList<AdminAnnouncement>> ListAllAsync(CancellationToken ct = default)
    {
        using var request = await RelayHttp.CreateAuthorizedRequestAsync(HttpMethod.Get, "admin/announcements", _transportSettingsRepository, _vault, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        ThrowForAdminFailure(response);
        var items = await response.Content.ReadFromJsonAsync<List<AdminAnnouncementDto>>(HttpJsonOptions, ct) ?? [];
        return items.Select(i => new AdminAnnouncement(i.Id, i.Title, i.Body, ToLevel(i.Level), i.CreatedAtUtc, i.ExpiresAtUtc, i.AckCount, i.DeviceCount)).ToList();
    }

    public async Task CreateAsync(string title, string body, AnnouncementLevel level, int validForDays, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(body);
        using var request = await RelayHttp.CreateAuthorizedRequestAsync(HttpMethod.Post, "admin/announcements", _transportSettingsRepository, _vault, ct);
        request.Content = JsonContent.Create(new { Title = title.Trim(), Body = body.Trim(), Level = (int)level, ValidForDays = validForDays }, options: HttpJsonOptions);
        using var response = await _httpClient.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var detail = await response.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail) ? "Server oznámení odmítl." : detail.Trim('"'));
        }
        ThrowForAdminFailure(response);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        using var request = await RelayHttp.CreateAuthorizedRequestAsync(HttpMethod.Delete, $"admin/announcements/{id}", _transportSettingsRepository, _vault, ct);
        using var response = await _httpClient.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return;
        ThrowForAdminFailure(response);
    }

    private static void ThrowForAdminFailure(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new InvalidOperationException("Oznámení smí spravovat jen administrátor.");
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            throw new InvalidOperationException("Server zatím oznámení nepodporuje — nejdřív ho aktualizujte.");
        response.EnsureSuccessStatusCode();
    }

    private static AnnouncementLevel ToLevel(int level) =>
        Enum.IsDefined(typeof(AnnouncementLevel), level) ? (AnnouncementLevel)level : AnnouncementLevel.Info;

    private sealed record AnnouncementDto(Guid Id, string Title, string Body, int Level, DateTimeOffset CreatedAtUtc);
    private sealed record AnnouncementHistoryDto(Guid Id, string Title, string Body, int Level, DateTimeOffset CreatedAtUtc, bool Acknowledged);
    private sealed record AdminAnnouncementDto(Guid Id, string Title, string Body, int Level, DateTimeOffset CreatedAtUtc, DateTimeOffset? ExpiresAtUtc, int AckCount, int DeviceCount);
}
