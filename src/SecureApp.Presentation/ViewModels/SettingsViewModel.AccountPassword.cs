using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Presentation.Identity;

namespace SecureApp.Presentation.ViewModels;

/// <summary>
/// Account password for the automatic identity backup (2026-11-21, user: "at to udela automaticky appka" — nobody should
/// have to "back up"). The password is typed ONCE (with a confirmation: a typo here would make the account
/// unrecoverable) either together with "Aktivovat" or, for a device that was already registered before this existed, in a
/// one-time card; the app then uploads the encrypted backup by itself (App.EnsureAccountBackupAsync).
/// </summary>
public sealed partial class SettingsViewModel
{
    [ObservableProperty]
    public partial string AccountPasswordText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AccountPasswordConfirmText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? AccountPasswordStatusText { get; set; }

    [ObservableProperty]
    public partial bool HasAccountPasswordStatus { get; set; }

    /// <summary>The "Aktivovat" card asks for a password only while no backup is on the relay (or queued) yet.</summary>
    [ObservableProperty]
    public partial bool NeedsAccountPassword { get; set; } = true;

    /// <summary>A registered device that still has no backup — shows the one-time "Heslo účtu" card.</summary>
    [ObservableProperty]
    public partial bool IsAccountBackupMissing { get; set; }

    /// <summary>This device is activated and the automatic account backup is in place (uploaded or queued) — drives the status line in Uživatel → Účet (card "Heslo a záloha účtu").</summary>
    [ObservableProperty]
    public partial bool HasAutomaticBackup { get; set; }

    /// <summary>The old hand-made backup/restore (own password, file export) is kept for emergencies but folded away — the account password does the same automatically (2026-11-21 cleanup).</summary>
    [ObservableProperty]
    public partial bool IsManualBackupExpanded { get; set; }

    [RelayCommand]
    private void ToggleManualBackup() => IsManualBackupExpanded = !IsManualBackupExpanded;

    // --- Verze B (2026-11-22): a further device of a known e-mail is approved only against proof of the account password ----

    /// <summary>Set by a successful restore from the backup; the next activation request carries it (the relay approves a known e-mail on the spot only with it).</summary>
    private string? _pendingAccountProof;

    /// <summary>"Už mám účet na jiném zařízení" mode of the activation card: e-mail + the account password restore the same identity, then activate.</summary>
    [ObservableProperty]
    public partial bool IsExistingAccountLogin { get; set; }

    [ObservableProperty]
    public partial string ExistingAccountPasswordText { get; set; } = string.Empty;

    [RelayCommand]
    private void ToggleExistingAccountLogin() => IsExistingAccountLogin = !IsExistingAccountLogin;

    /// <summary>The card in Uživatel → Účet normally hides the password fields once a backup exists; this opens them to set a NEW password (which also re-ties the backup to this account for the proof above).</summary>
    [ObservableProperty]
    public partial bool IsChangePasswordExpanded { get; set; }

    [RelayCommand]
    private void ToggleChangePassword() => IsChangePasswordExpanded = !IsChangePasswordExpanded;

    [RelayCommand]
    private async Task LoginExistingAccountAsync()
    {
        RelayErrorMessage = null;
        if (!Uri.TryCreate(RelayEndpointText, UriKind.Absolute, out var endpoint))
        {
            RelayErrorMessage = "Zadejte platnou adresu relay serveru, např. ws://10.8.0.1:8080";
            return;
        }
        var email = ActivationEmailText?.Trim();
        if (string.IsNullOrEmpty(email) || ExistingAccountPasswordText.Length == 0)
        {
            RelayErrorMessage = "Zadejte e-mail a heslo účtu, který už používáte na jiném zařízení.";
            return;
        }

        IsBusyWithRelay = true;
        try
        {
            await _identityBackupService.RestoreFromRelayAsync(endpoint, email, ExistingAccountPasswordText);
            await AccountBackupState.MarkDoneAsync(AccountVault, email);
            _pendingAccountProof = Identity.IdentityBackupService.ComputeLookupKey(email, ExistingAccountPasswordText);
            ExistingAccountPasswordText = string.Empty;
            IsExistingAccountLogin = false;
        }
        catch (Exception ex)
        {
            RelayErrorMessage = $"Přihlášení k účtu se nezdařilo: {ex.Message}";
            return;
        }
        finally
        {
            IsBusyWithRelay = false;
        }

        await RequestActivationAsync();
    }

    partial void OnAccountPasswordStatusTextChanged(string? value) => HasAccountPasswordStatus = !string.IsNullOrEmpty(value);

    // --- Verze B (2026-11-22): sealed backup of the encrypted-chat history ---------------------------------------------------

    /// <summary>Encrypted chats exist only on phones, so only phones get this block.</summary>
    public bool IsChatHistoryBackupSupported => Infrastructure.ChatPlatform.IsEncryptedChatSupported;

    [ObservableProperty]
    public partial string? ChatHistoryStatusText { get; set; }

    [ObservableProperty]
    public partial bool HasChatHistoryStatus { get; set; }

    [ObservableProperty]
    public partial bool IsBackingUpChatHistory { get; set; }

    public bool CanBackupChatHistory => !IsBackingUpChatHistory;

    partial void OnChatHistoryStatusTextChanged(string? value) => HasChatHistoryStatus = !string.IsNullOrEmpty(value);

    partial void OnIsBackingUpChatHistoryChanged(bool value) => OnPropertyChanged(nameof(CanBackupChatHistory));

    [RelayCommand]
    private async Task BackupChatHistoryNowAsync()
    {
        ChatHistoryStatusText = null;
        IsBackingUpChatHistory = true;
        try
        {
            var history = Microsoft.Maui.IPlatformApplication.Current?.Services.GetRequiredService<IChatHistoryBackupService>()
                ?? throw new InvalidOperationException("Aplikace ještě není plně spuštěná.");
            var result = await history.BackupAsync(force: true);
            var merged = result.MergedFromRelay > 0 ? $" Z druhého zařízení se přidalo {result.MergedFromRelay} zpráv." : string.Empty;
            ChatHistoryStatusText = result.Outcome switch
            {
                ChatHistoryBackupOutcome.Uploaded => $"Hotovo — zálohováno {result.MessageCount} zpráv.{merged}",
                ChatHistoryBackupOutcome.Unchanged => "Nic nového — záloha je aktuální.",
                ChatHistoryBackupOutcome.NothingToBackUp => "Zatím není co zálohovat — žádné šifrované zprávy.",
                _ => "Záloha historie se zapne, jakmile zadáte heslo účtu: „Změnit heslo účtu“ (klidně stejné jako dosud). Heslo se neukládá, jen klíč odvozený z něj.",
            };
        }
        catch (Exception ex)
        {
            ChatHistoryStatusText = $"Zálohu historie se nepodařilo dokončit: {ex.Message}";
        }
        finally
        {
            IsBackingUpChatHistory = false;
        }
    }

    private static ISecureVaultKeyStore AccountVault =>
        Microsoft.Maui.IPlatformApplication.Current?.Services.GetRequiredService<ISecureVaultKeyStore>()
        ?? throw new InvalidOperationException("Aplikace ještě není plně spuštěná.");

    private async Task RefreshAccountBackupStateAsync()
    {
        try
        {
            var email = (string.IsNullOrWhiteSpace(ProfileEmail) ? ActivationEmailText : ProfileEmail)?.Trim();
            var done = !string.IsNullOrEmpty(email) && await AccountBackupState.IsDoneAsync(AccountVault, email);
            var pending = await AccountBackupState.GetPendingPassphraseAsync(AccountVault) is not null;
            NeedsAccountPassword = !done && !pending;
            IsAccountBackupMissing = IsRegistered && NeedsAccountPassword && !string.IsNullOrEmpty(email);
            HasAutomaticBackup = IsRegistered && !NeedsAccountPassword;
        }
        catch
        {
            // Best-effort — worst case the card/field just isn't shown this time.
        }
    }

    /// <summary>Returns an error message when the typed account password is missing/too short/mismatched, null when fine.</summary>
    private string? ValidateNewAccountPassword()
    {
        if (AccountPasswordText.Length < AccountBackupState.MinimumPasswordLength)
            return $"Heslo účtu musí mít alespoň {AccountBackupState.MinimumPasswordLength} znaků — chrání zálohu, díky které se přihlásíte na jiném zařízení.";
        if (AccountPasswordText != AccountPasswordConfirmText)
            return "Hesla účtu se neshodují.";
        return null;
    }

    [RelayCommand]
    private async Task SaveAccountPasswordAsync()
    {
        AccountPasswordStatusText = null;
        var email = (string.IsNullOrWhiteSpace(ProfileEmail) ? ActivationEmailText : ProfileEmail)?.Trim();
        if (string.IsNullOrEmpty(email))
        {
            AccountPasswordStatusText = "Nejdřív vyplňte e-mail v Nastavení → Účet.";
            return;
        }
        if (ValidateNewAccountPassword() is { } error)
        {
            AccountPasswordStatusText = error;
            return;
        }

        try
        {
            await _identityBackupService.BackupToRelayAsync(email, AccountPasswordText);
            AccountPasswordText = string.Empty;
            AccountPasswordConfirmText = string.Empty;
            AccountPasswordStatusText = "Hotovo — účet se teď dá přenést na jiné zařízení přihlášením e-mailem a heslem.";
            IsChangePasswordExpanded = false;
            await RefreshAccountBackupStateAsync();
        }
        catch (Exception ex)
        {
            AccountPasswordStatusText = $"Zabezpečení účtu se nezdařilo: {ex.Message}";
        }
    }
}
