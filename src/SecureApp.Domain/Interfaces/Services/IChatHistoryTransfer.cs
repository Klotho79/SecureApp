namespace SecureApp.Domain.Interfaces.Services;

/// <summary>The readable history of this device's end-to-end encrypted chats, as one JSON document (never stored or sent unencrypted — the backup service seals it).</summary>
/// <param name="Json">UTF-8 JSON of the sessions, groups and messages.</param>
/// <param name="MessageCount">How many messages it holds; 0 means there is nothing worth backing up.</param>
public sealed record ChatHistoryExport(byte[] Json, int MessageCount);

/// <summary>
/// Moves the plaintext history of the encrypted chats out of and into the local database (2026-11-22, Verze B: "záloha
/// historie šifrovaných chatů"). The Double Ratchet state is deliberately NOT part of it — a restored device cannot continue
/// an old session, it only gets the old messages as readable history (the session is imported Closed, and the normal
/// re-pairing then carries the history over to the new session, see <c>IMessageRepository.ReassignSessionAsync</c>).
/// </summary>
public interface IChatHistoryTransfer
{
    /// <summary>Decrypts every stored chat message of this device and packs it with its sessions and groups. System payloads (acks, key offers) are left out.</summary>
    Task<ChatHistoryExport> ExportAsync(CancellationToken ct = default);

    /// <summary>
    /// Adds what is missing locally and leaves everything that is already there untouched (matched by message id, and for
    /// received messages by their cross-device origin id), so importing the same backup twice — or onto a device that
    /// already has part of it — never duplicates anything. Returns how many messages were added.
    /// </summary>
    Task<int> ImportAsync(byte[] json, CancellationToken ct = default);
}
