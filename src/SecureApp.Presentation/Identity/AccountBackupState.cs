using System.Text;
using SecureApp.Domain.Interfaces.Services;

namespace SecureApp.Presentation.Identity;

/// <summary>
/// Automatic account backup bookkeeping (2026-11-21): the account password typed once at registration waits in the
/// OS-backed vault until the device is registered with the relay (App.EnsureAccountBackupAsync then uploads the
/// encrypted identity backup and drops it), and the e-mail whose backup is already on the relay is remembered so
/// nothing asks again. Stored in the vault, not Preferences, so on a shared PC it is per profile automatically.
/// </summary>
internal static class AccountBackupState
{
    private const string PendingPassphraseKey = "account:pending-backup-passphrase";
    private const string DoneEmailKey = "account:backup-done-email";

    public const int MinimumPasswordLength = 8;

    private static string Normalize(string email) => email.Trim().ToLowerInvariant();

    public static Task SetPendingPassphraseAsync(ISecureVaultKeyStore vault, string passphrase)
        => vault.StoreSecretAsync(PendingPassphraseKey, Encoding.UTF8.GetBytes(passphrase));

    public static async Task<string?> GetPendingPassphraseAsync(ISecureVaultKeyStore vault)
        => await vault.RetrieveSecretAsync(PendingPassphraseKey) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    public static async Task MarkDoneAsync(ISecureVaultKeyStore vault, string email)
    {
        await vault.StoreSecretAsync(DoneEmailKey, Encoding.UTF8.GetBytes(Normalize(email)));
        await vault.RemoveSecretAsync(PendingPassphraseKey);
    }

    public static async Task<bool> IsDoneAsync(ISecureVaultKeyStore vault, string email)
        => await vault.RetrieveSecretAsync(DoneEmailKey) is { } bytes && Encoding.UTF8.GetString(bytes) == Normalize(email);
}
