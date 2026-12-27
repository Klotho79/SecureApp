using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace SecureApp.Presentation.Transport;

/// <summary>
/// 2026-12-20, user: "system na obnoveni hesla"; self-service since 2026-12-26. The Windows login page asks the relay for a
/// reset BEFORE any profile (and therefore any device credential) exists, so this is static and unauthenticated like
/// <see cref="Invitations.PersonInvitePublicLookup"/>; the relay applies the same app-build gate it uses for activation requests.
/// Flow: <see cref="RequestAsync"/> -> the relay mints the code and pushes it straight to every device it has on file for that
/// e-mail (<see cref="SecureApp.Domain.Interfaces.Services.IMessageTransport.PasswordResetCodeReceived"/> on the receiving end) ->
/// <see cref="VerifyAsync"/> consumes the code -> the login page sets the new password. An admin dictating the code by phone is
/// only the fallback for a device with no matching e-mail on file.
/// </summary>
internal static class PasswordResetClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly HttpClient Client = RelayHttp.CreateClient(TimeSpan.FromSeconds(20));

    private static Uri BaseUri => RelayHttp.ToHttpUri(new Uri(RelayDefaults.PublicEndpoint));

    /// <summary>Asks for a reset. The relay answers the same for an unknown e-mail, so success only means "the request went out".</summary>
    public static async Task<Guid> RequestAsync(string email, string profileName, CancellationToken ct = default)
    {
        try
        {
            using var response = await Client.PostAsJsonAsync(new Uri(BaseUri, "password-reset/request"),
                new { Email = email.Trim(), ProfileName = profileName.Trim(), AppBuildSecret = WebSocketMessageTransport.AppBuildSecret }, JsonOptions, ct);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadFromJsonAsync<RequestResponse>(JsonOptions, ct)
                ?? throw new InvalidOperationException("Server vrátil prázdnou odpověď.");
            return body.RequestId;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException($"Žádost se nepodařilo odeslat: {RelayHttp.DescribeException(ex)}");
        }
    }

    /// <summary>Checks the code the admin dictated; throws <see cref="InvalidOperationException"/> with a message fit for the user when it is not accepted.</summary>
    public static async Task VerifyAsync(Guid requestId, string code, CancellationToken ct = default)
    {
        HttpResponseMessage response;
        try
        {
            response = await Client.PostAsJsonAsync(new Uri(BaseUri, "password-reset/verify"),
                new { RequestId = requestId, Code = code.Trim(), AppBuildSecret = WebSocketMessageTransport.AppBuildSecret }, JsonOptions, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException($"Kód se nepodařilo ověřit: {RelayHttp.DescribeException(ex)}");
        }

        using (response)
        {
            if (response.IsSuccessStatusCode) return;
            throw new InvalidOperationException(response.StatusCode switch
            {
                HttpStatusCode.Forbidden => "Špatný kód. Zkuste to znovu (máte nejvýš 5 pokusů).",
                HttpStatusCode.TooManyRequests => "Příliš mnoho špatných pokusů — požádejte o obnovu hesla znovu.",
                HttpStatusCode.Gone => "Kód už neplatí nebo ho admin ještě nevydal — požádejte o obnovu hesla znovu.",
                _ => $"Kód se nepodařilo ověřit (chyba {(int)response.StatusCode}).",
            });
        }
    }

    private sealed record RequestResponse(Guid RequestId);
}
