using System.Net;
using System.Net.Http.Json;
using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Domain.ValueObjects;

namespace SecureApp.Presentation.Transport;

/// <inheritdoc cref="IPlainChatService"/>
/// <remarks>Same shape as every other Http*Service here — the shared <see cref="RelayHttp"/> plumbing adds the device auth. An older relay without these endpoints answers 404 on the list, reported as a plain "not available yet" instead of a crash.</remarks>
public sealed class HttpPlainChatService : RelayServiceBase, IPlainChatService
{
    /// <summary>Files can be tens of megabytes over a mobile link — the short timeout of normal calls would cut them off.</summary>
    private readonly HttpClient _uploadClient = RelayHttp.CreateClient(TimeSpan.FromMinutes(5));

    public HttpPlainChatService(ITransportSettingsRepository transportSettingsRepository, ISecureVaultKeyStore vault)
        : base(vault, transportSettingsRepository, TimeSpan.FromSeconds(30))
    {
    }

    public Task<IReadOnlyList<PlainChatPerson>> ListPeopleAsync(CancellationToken ct = default)
        => GetAsync<IReadOnlyList<PlainChatPerson>>("plain-chats/people", ct);

    public Task<IReadOnlyList<PlainChatSummary>> ListChatsAsync(CancellationToken ct = default)
        => GetAsync<IReadOnlyList<PlainChatSummary>>("plain-chats", ct);

    public Task<PlainChatSummary> CreateChatAsync(string? title, IReadOnlyList<Guid> memberDeviceIds, CancellationToken ct = default)
        => PostAsync<PlainChatSummary>("plain-chats", new { Title = title, MemberDeviceIds = memberDeviceIds }, ct);

    public Task<IReadOnlyList<PlainChatMessage>> GetMessagesAsync(Guid chatId, long afterSeq, CancellationToken ct = default)
        => GetAsync<IReadOnlyList<PlainChatMessage>>($"plain-chats/{chatId}/messages?after={afterSeq}", ct);

    public Task<PlainChatMessage> SendMessageAsync(Guid chatId, string body, Guid clientMessageId, CancellationToken ct = default)
        => PostAsync<PlainChatMessage>($"plain-chats/{chatId}/messages", new { Body = body, Id = clientMessageId }, ct);

    public async Task<PlainChatMessage> SendAttachmentAsync(Guid chatId, string fileName, Stream content, Guid clientMessageId, CancellationToken ct = default)
    {
        var path = $"plain-chats/{chatId}/attachments?fileName={Uri.EscapeDataString(fileName)}&clientId={clientMessageId}";
        using var request = await CreateRequestAsync(HttpMethod.Post, path, null, ct);
        request.Content = new StreamContent(content);
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        using var response = await _uploadClient.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.RequestEntityTooLarge)
            throw new InvalidOperationException("Soubor je příliš velký (nejvýš 50 MB).");
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("Přílohy server zatím nepodporuje, nebo chat už neexistuje.");
        return await ReadAsync<PlainChatMessage>(response, ct);
    }

    public async Task<string> DownloadAttachmentAsync(Guid chatId, Guid attachmentId, string fileName, CancellationToken ct = default)
    {
        using var request = await CreateRequestAsync(HttpMethod.Get, $"plain-chats/{chatId}/attachments/{attachmentId}", null, ct);
        using var response = await _uploadClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("Příloha už neexistuje.");
        response.EnsureSuccessStatusCode();

        // A folder per attachment keeps the original file name (which the opening app shows) without ever colliding.
        var directory = Path.Combine(Microsoft.Maui.Storage.FileSystem.CacheDirectory, "plain-attachments", attachmentId.ToString("N"));
        Directory.CreateDirectory(directory);
        var safeName = string.Concat(Path.GetFileName(fileName).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var target = Path.Combine(directory, string.IsNullOrWhiteSpace(safeName) ? "priloha" : safeName);
        await using var file = File.Create(target);
        await response.Content.CopyToAsync(file, ct);
        return target;
    }

    public async Task DeleteMessageAsync(Guid chatId, long seq, CancellationToken ct = default)
    {
        using var request = await CreateRequestAsync(HttpMethod.Delete, $"plain-chats/{chatId}/messages/{seq}", null, ct);
        using var response = await Http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("Zprávu už nejde smazat (neexistuje, není vaše, nebo server tohle ještě neumí).");
        await EnsureOkAsync(response, ct);
    }

    public Task<IReadOnlyList<PlainChatMember>> ListMembersAsync(Guid chatId, CancellationToken ct = default)
        => GetAsync<IReadOnlyList<PlainChatMember>>($"plain-chats/{chatId}/members", ct);

    public Task<IReadOnlyList<PlainChatPerson>> ListAddablePeopleAsync(Guid chatId, CancellationToken ct = default)
        => GetAsync<IReadOnlyList<PlainChatPerson>>($"plain-chats/{chatId}/addable", ct);

    public async Task RenameChatAsync(Guid chatId, string? title, CancellationToken ct = default)
    {
        using var request = await CreateRequestAsync(HttpMethod.Put, $"plain-chats/{chatId}/title", new { Title = title }, ct);
        using var response = await Http.SendAsync(request, ct);
        await EnsureOkAsync(response, ct);
    }

    public async Task AddMemberAsync(Guid chatId, Guid memberDeviceId, CancellationToken ct = default)
    {
        using var request = await CreateRequestAsync(HttpMethod.Post, $"plain-chats/{chatId}/members", new { MemberDeviceId = memberDeviceId }, ct);
        using var response = await Http.SendAsync(request, ct);
        await EnsureOkAsync(response, ct);
    }

    public async Task RemoveMemberAsync(Guid chatId, Guid memberDeviceId, CancellationToken ct = default)
    {
        using var request = await CreateRequestAsync(HttpMethod.Delete, $"plain-chats/{chatId}/members/{memberDeviceId}", null, ct);
        using var response = await Http.SendAsync(request, ct);
        await EnsureOkAsync(response, ct);
    }

    private static async Task EnsureOkAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode == HttpStatusCode.Forbidden)
            throw new InvalidOperationException("Tohle smí jen zakladatel skupiny nebo administrátor.");
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("Chat už neexistuje, nebo v něm nejste.");
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail) ? $"Server odpověděl {(int)response.StatusCode}." : detail.Trim('"'));
        }
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken ct)
    {
        using var request = await CreateRequestAsync(HttpMethod.Get, path, null, ct);
        using var response = await Http.SendAsync(request, ct);
        return await ReadAsync<T>(response, ct);
    }

    private async Task<T> PostAsync<T>(string path, object body, CancellationToken ct)
    {
        using var request = await CreateRequestAsync(HttpMethod.Post, path, body, ct);
        using var response = await Http.SendAsync(request, ct);
        return await ReadAsync<T>(response, ct);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("Nešifrované chaty server zatím nepodporuje, nebo chat už neexistuje.");
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail) ? $"Server odpověděl {(int)response.StatusCode}." : detail.Trim('"'));
        }
        return await response.Content.ReadFromJsonAsync<T>(HttpJsonOptions, ct)
            ?? throw new InvalidOperationException("Server vrátil prázdnou odpověď.");
    }
}
