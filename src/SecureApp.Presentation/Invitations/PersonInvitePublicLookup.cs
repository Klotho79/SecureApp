using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Presentation.Transport;

namespace SecureApp.Presentation.Invitations;

/// <summary>
/// Looks an invitation up on the relay's PUBLIC address with no database, vault or device credential (2026-11-21).
/// The Windows profile picker needs this: it runs before any profile exists, so the DI-registered
/// <c>HttpPersonInviteService</c> (which reads the saved endpoint from the profile's own database) is not usable there.
/// </summary>
internal static class PersonInvitePublicLookup
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly HttpClient Client = RelayHttp.CreateClient(TimeSpan.FromSeconds(15));

    /// <summary>The invitation, or null when it is unknown, already used or expired. Throws when the relay cannot be reached at all.</summary>
    public static async Task<PersonInviteInfo?> PeekAsync(string token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var baseUri = RelayHttp.ToHttpUri(new Uri(RelayDefaults.PublicEndpoint));
        try
        {
            using var response = await Client.GetAsync(new Uri(baseUri, $"invitations/{Uri.EscapeDataString(token.Trim())}"), ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            var dto = await response.Content.ReadFromJsonAsync<PeekDto>(JsonOptions, ct);
            return dto is null ? null : new PersonInviteInfo(dto.DisplayName, dto.Email, dto.ExpiresAtUtc);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException($"Server s pozvánkou se nepodařilo zastihnout: {RelayHttp.DescribeException(ex)}");
        }
    }

    private sealed record PeekDto(string DisplayName, string Email, DateTimeOffset ExpiresAtUtc);
}
