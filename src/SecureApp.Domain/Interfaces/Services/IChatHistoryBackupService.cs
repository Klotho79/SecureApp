namespace SecureApp.Domain.Interfaces.Services;

public enum ChatHistoryBackupOutcome
{
    /// <summary>A fresh sealed copy of the history is now on the relay.</summary>
    Uploaded,

    /// <summary>Nothing new since the last upload.</summary>
    Unchanged,

    /// <summary>This device has no encrypted chats (PC/Mac) or no messages yet — nothing to back up.</summary>
    NothingToBackUp,

    /// <summary>The account password is not known to this device yet (set it in Uživatel → Účet), or the device is not registered with the relay.</summary>
    NotAvailable,
}

/// <param name="Outcome">What happened.</param>
/// <param name="MessageCount">Messages in the backup that is now on the relay (0 unless uploaded or unchanged).</param>
/// <param name="MergedFromRelay">Messages that another device had backed up and that were added here before uploading.</param>
public sealed record ChatHistoryBackupResult(ChatHistoryBackupOutcome Outcome, int MessageCount = 0, int MergedFromRelay = 0);

/// <summary>
/// Encrypted copy of the readable chat history on the relay (2026-11-22, Verze B). Sealed on the device with a key derived
/// (Argon2id) from the e-mail and the account password, so the relay cannot read it and a LOST PASSWORD MEANS LOST HISTORY —
/// there is no way around that without weakening the end-to-end encryption. The account password is not kept; what is
/// remembered (in the OS-backed vault) is the derived key, so backups can run on their own.
/// </summary>
public interface IChatHistoryBackupService
{
    /// <summary>Derives and remembers the history key for this account, called wherever the account password is typed.</summary>
    Task RememberAccountPasswordAsync(string email, string password, CancellationToken ct = default);

    /// <summary>
    /// Fetches the account's history backup from the relay and adds what this device lacks. Returns the number of messages
    /// added; 0 when there is no backup. Throws on a wrong password / damaged copy. Also remembers the key.
    /// </summary>
    Task<int> RestoreAsync(Uri relayEndpoint, string email, string password, CancellationToken ct = default);

    /// <summary>
    /// First merges what another device of the same account has backed up, then uploads this device's history — unless
    /// nothing changed since the last upload and <paramref name="force"/> is false.
    /// </summary>
    Task<ChatHistoryBackupResult> BackupAsync(bool force = false, CancellationToken ct = default);
}
