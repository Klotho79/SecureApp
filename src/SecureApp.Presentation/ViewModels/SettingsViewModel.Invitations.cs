using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureApp.Domain.Enums;
using SecureApp.Presentation.Chat;
using SecureApp.Presentation.Invitations;

namespace SecureApp.Presentation.ViewModels;

/// <summary>
/// Person invitations (2026-11-21, user's own ask: "jednoduché předání appky a vytvoření účtu ... musí to fungovat").
/// Two halves of one flow: the ADMIN creates an invitation (name + e-mail + role) and hands over a link/QR; the INVITED
/// person's app picks the invitation up (deep link, or a pasted link), prefills the e-mail, and the activation request
/// carries the token so the relay approves it at once. See <c>IPersonInviteService</c>.
/// </summary>
public sealed partial class SettingsViewModel
{
    private bool _inviteSubscribed;

    // ---- Invited person ---------------------------------------------------------------------------------------

    /// <summary>The token of the invitation this device is about to activate with (set once the relay confirmed it is valid).</summary>
    private string? _activeInviteToken;

    /// <summary>What the person pastes: the full link, the secureapp:// link or the bare token — all three parse the same way.</summary>
    [ObservableProperty]
    public partial string InviteLinkText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? InviteInfoText { get; set; }

    [ObservableProperty]
    public partial bool HasInviteInfo { get; set; }

    partial void OnInviteInfoTextChanged(string? value) => HasInviteInfo = !string.IsNullOrEmpty(value);

    /// <summary>A pasted/typed link that parses applies itself — no extra "OK" tap between pasting and activating.</summary>
    partial void OnInviteLinkTextChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && PersonInviteLink.TryParseToken(value, out var token) && token != _activeInviteToken)
            _ = ApplyInviteTokenAsync(token);
    }

    [RelayCommand]
    private async Task PasteInviteAsync()
    {
        string? text = null;
        try { text = await Microsoft.Maui.ApplicationModel.DataTransfer.Clipboard.GetTextAsync(); } catch { /* the clipboard can be unavailable in the background */ }

        if (!PersonInviteLink.TryParseToken(text, out _))
        {
            RelayErrorMessage = "Ve schránce není odkaz pozvánky. Zkopírujte ho ze zprávy nebo ze stránky s pozvánkou a zkuste to znovu.";
            return;
        }
        InviteLinkText = text!.Trim(); // the change handler applies it
    }

    /// <summary>
    /// Called by the page on appearing, before Load: the person came from the Nástěnka welcome card, so land on the
    /// activation form (Systém → Připojení) with the guidance for what they chose. An invitation choice also tries the
    /// clipboard — a link that was just copied from a message applies itself.
    /// </summary>
    public void ApplyPendingWelcomeIntent()
    {
        var intent = Infrastructure.FirstRunWelcome.TryConsume();
        if (intent == Infrastructure.WelcomeIntent.None) return;

        SettingsTab = 1;
        SystemSubTab = 0;
        switch (intent)
        {
            case Infrastructure.WelcomeIntent.Invitation:
                ActivationStatusText = "Vložte odkaz z pozvánky do pole „Máte pozvánku?“ — e-mail se doplní sám, stačí zvolit heslo účtu a klepnout na Aktivovat.";
                _ = PasteInviteCommand.ExecuteAsync(null);
                break;
            case Infrastructure.WelcomeIntent.ExistingAccount:
                IsExistingAccountLogin = true;
                ActivationStatusText = "Zadejte e-mail a heslo účtu, který už používáte na jiném zařízení, a klepněte na „Přihlásit se k účtu“. Zařízení se připojí ke stejnému účtu.";
                break;
            case Infrastructure.WelcomeIntent.RequestAccess:
                ActivationStatusText = "Zadejte svůj e-mail, zvolte heslo účtu a klepněte na Aktivovat. Žádost schválí správce — o výsledku se dozvíte tady.";
                break;
        }
    }

    /// <summary>Called from <see cref="LoadAsync"/>: an invitation that arrived through the deep link while the app was closed, and listening for one that arrives while it is open.</summary>
    private async Task ApplyPendingInviteAsync()
    {
        if (!_inviteSubscribed)
        {
            _inviteSubscribed = true;
            PendingJoinInvite.Received += () => Microsoft.Maui.ApplicationModel.MainThread.BeginInvokeOnMainThread(() => _ = ApplyPendingInviteAsync());
        }

        var pending = PendingJoinInvite.Get();
        if (string.IsNullOrWhiteSpace(pending)) return;

        if (IsRegistered)
        {
            PendingJoinInvite.Clear(); // an already activated device has no use for an invitation
            return;
        }
        // The invitation field lives in Systém → Připojení, not on the default Uživatel tab the page opens on —
        // without this the invited person landed on their (empty) profile and saw no sign of the invitation.
        SettingsTab = 1;
        SystemSubTab = 0;

        if (pending != _activeInviteToken)
            await ApplyInviteTokenAsync(pending);
    }

    private async Task ApplyInviteTokenAsync(string token)
    {
        RelayErrorMessage = null;
        IsBusyWithRelay = true;
        try
        {
            var info = await _personInviteService.PeekAsync(token);
            if (info is null)
            {
                _activeInviteToken = null;
                InviteInfoText = null;
                PendingJoinInvite.Clear();
                RelayErrorMessage = "Tahle pozvánka už neplatí (už byla použitá, nebo vypršela). Požádejte o novou.";
                return;
            }

            _activeInviteToken = token;
            ActivationEmailText = info.Email;
            InviteInfoText = $"Pozvánka pro {info.DisplayName} je platná. E-mail {info.Email} je předvyplněný — zvolte heslo účtu a klepněte na Aktivovat.";
        }
        catch (Exception ex)
        {
            RelayErrorMessage = $"Pozvánku se nepodařilo ověřit: {ex.Message}";
        }
        finally
        {
            IsBusyWithRelay = false;
        }
    }

    /// <summary>The activation request went out with the token — it is spent on the relay, so forget it here too.</summary>
    private void ForgetInviteAfterActivationRequest()
    {
        _activeInviteToken = null;
        InviteInfoText = null;
        InviteLinkText = string.Empty;
        PendingJoinInvite.Clear();
    }

    // ---- Admin: create an invitation ---------------------------------------------------------------------------

    [ObservableProperty]
    public partial string InviteNameText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string InviteEmailText { get; set; } = string.Empty;

    /// <summary>Same three roles, same order, as <see cref="NewMemberRoleChoices"/> — a new member is never Admin.</summary>
    [ObservableProperty]
    public partial int InviteRoleIndex { get; set; } = 0;

    /// <summary>The invited person is not on the WireGuard network yet — creating the invitation also creates their network access (one flow, 2026-11-21).</summary>
    [ObservableProperty]
    public partial bool InviteAlsoNetworkAccess { get; set; }

    [RelayCommand]
    private void ToggleInviteNetworkAccess() => InviteAlsoNetworkAccess = !InviteAlsoNetworkAccess;

    [ObservableProperty]
    public partial string? InviteShareLink { get; set; }

    [ObservableProperty]
    public partial Microsoft.Maui.Controls.ImageSource? InviteQrImage { get; set; }

    [ObservableProperty]
    public partial string? InviteStatusText { get; set; }

    [ObservableProperty]
    public partial bool IsCreatingInvite { get; set; }

    public bool HasInviteShareLink => !string.IsNullOrEmpty(InviteShareLink);
    public bool HasInviteStatus => !string.IsNullOrEmpty(InviteStatusText);
    public bool CanCreateInvite => !IsCreatingInvite;

    partial void OnInviteShareLinkChanged(string? value) => OnPropertyChanged(nameof(HasInviteShareLink));
    partial void OnInviteStatusTextChanged(string? value) => OnPropertyChanged(nameof(HasInviteStatus));
    partial void OnIsCreatingInviteChanged(bool value) => OnPropertyChanged(nameof(CanCreateInvite));

    private Role InviteRole => InviteRoleIndex switch
    {
        1 => Role.Viewer,
        2 => Role.Redaktor,
        _ => Role.Modifier,
    };

    [RelayCommand]
    private async Task CreateInviteAsync()
    {
        InviteStatusText = null;
        if (string.IsNullOrWhiteSpace(InviteNameText))
        {
            InviteStatusText = "Zadejte jméno zvaného člověka.";
            return;
        }
        if (string.IsNullOrWhiteSpace(InviteEmailText) || !InviteEmailText.Contains('@'))
        {
            InviteStatusText = "Zadejte jeho e-mail (podle něj se pozvánka spáruje s účtem).";
            return;
        }

        IsCreatingInvite = true;
        try
        {
            var created = await _personInviteService.CreateAsync(InviteNameText, InviteEmailText, InviteRole);
            var link = PersonInviteLink.Build(created.Token);
            InviteShareLink = link;
            try
            {
                var png = QrImageGenerator.GeneratePng(link);
                InviteQrImage = Microsoft.Maui.Controls.ImageSource.FromStream(() => new MemoryStream(png));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"QR generation failed for invitation: {ex}");
                InviteQrImage = null;
            }
            _ = LoadOpenInvitesAsync();
            if (_reinviteRemovedMemberId is { } removedId && Uri.TryCreate(RelayEndpointText, UriKind.Absolute, out var removedEndpoint))
            {
                _reinviteRemovedMemberId = null;
                try
                {
                    await _relayAdminService.ForgetRemovedMemberAsync(removedEndpoint, removedId);
                    await LoadRemovedMembersAsync();
                }
                catch
                {
                    // Housekeeping only — the invitation itself already exists.
                }
            }
            var hours = (int)Math.Round((created.ExpiresAtUtc - DateTimeOffset.UtcNow).TotalHours);
            InviteStatusText = $"Pozvánka je hotová. Platí {hours} h, jen jednou a jen pro {InviteEmailText.Trim()}. Pošlete odkaz, nebo ukažte QR kód.";

            if (InviteAlsoNetworkAccess)
            {
                // Same name and role as the invitation; the WireGuard flow validates the admin secret itself and reports in its own status line.
                NewMemberNameText = InviteNameText.Trim();
                NewMemberRoleIndex = InviteRoleIndex;
                await CreateWireGuardAccessCommand.ExecuteAsync(null);
            }
        }
        catch (Exception ex)
        {
            InviteShareLink = null;
            InviteQrImage = null;
            InviteStatusText = $"Pozvánku se nepodařilo vytvořit: {ex.Message}";
        }
        finally
        {
            IsCreatingInvite = false;
        }
    }

    // ---- Admin: removed members + account reset (Verze B, 2026-11-23) --------------------------------------------------------

    public System.Collections.ObjectModel.ObservableCollection<RemovedMemberItem> RemovedMembers { get; } = [];

    [ObservableProperty]
    public partial string? RemovedMembersStatusText { get; set; }

    public bool HasRemovedMembersStatus => !string.IsNullOrEmpty(RemovedMembersStatusText);

    partial void OnRemovedMembersStatusTextChanged(string? value) => OnPropertyChanged(nameof(HasRemovedMembersStatus));

    /// <summary>The removed-member row the invitation form was filled from — dropped from the list once its invitation exists.</summary>
    private long? _reinviteRemovedMemberId;

    [ObservableProperty]
    public partial string ResetAccountEmailText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? ResetAccountStatusText { get; set; }

    public bool HasResetAccountStatus => !string.IsNullOrEmpty(ResetAccountStatusText);

    partial void OnResetAccountStatusTextChanged(string? value) => OnPropertyChanged(nameof(HasResetAccountStatus));

    [RelayCommand]
    private async Task LoadRemovedMembersAsync()
    {
        RemovedMembersStatusText = null;
        if (!Uri.TryCreate(RelayEndpointText, UriKind.Absolute, out var endpoint))
        {
            RemovedMembersStatusText = "Nejprve zadejte platnou adresu relay serveru.";
            return;
        }
        try
        {
            var removed = await _relayAdminService.GetRemovedMembersAsync(endpoint);
            RemovedMembers.Clear();
            foreach (var member in removed) RemovedMembers.Add(new RemovedMemberItem(member));
            RemovedMembersStatusText = removed.Count == 0 ? "Nikdo odebraný." : null;
        }
        catch (Exception ex)
        {
            RemovedMembersStatusText = ex.Message;
        }
    }

    /// <summary>Fills the invitation form above with the removed person's name, e-mail and role — the admin only taps "Vytvořit pozvánku".</summary>
    [RelayCommand]
    private void ReinviteRemovedMember(RemovedMemberItem? item)
    {
        if (item is null) return;
        InviteNameText = item.Member.DisplayName;
        InviteEmailText = item.Member.Email ?? string.Empty;
        InviteRoleIndex = item.Member.Role switch { Role.Viewer => 1, Role.Redaktor => 2, _ => 0 };
        _reinviteRemovedMemberId = item.Member.Id;
        InviteStatusText = string.IsNullOrEmpty(item.Member.Email)
            ? $"Údaje pro {item.Member.DisplayName} jsou vyplněné — doplňte e-mail a klepněte na „Vytvořit pozvánku“."
            : $"Údaje pro {item.Member.DisplayName} jsou vyplněné — klepněte na „Vytvořit pozvánku“.";
    }

    [RelayCommand]
    private async Task ForgetRemovedMemberAsync(RemovedMemberItem? item)
    {
        if (item is null || !Uri.TryCreate(RelayEndpointText, UriKind.Absolute, out var endpoint)) return;
        try
        {
            await _relayAdminService.ForgetRemovedMemberAsync(endpoint, item.Member.Id);
            RemovedMembers.Remove(item);
        }
        catch (Exception ex)
        {
            RemovedMembersStatusText = ex.Message;
        }
    }

    /// <summary>A member who lost the account password: removes their password-protected backups so a further device needs the admin's approval and a NEW password.</summary>
    [RelayCommand]
    private async Task ResetAccountAsync()
    {
        ResetAccountStatusText = null;
        var email = ResetAccountEmailText.Trim();
        if (string.IsNullOrEmpty(email) || !email.Contains('@'))
        {
            ResetAccountStatusText = "Zadejte e-mail člena.";
            return;
        }
        if (!Uri.TryCreate(RelayEndpointText, UriKind.Absolute, out var endpoint))
        {
            ResetAccountStatusText = "Nejprve zadejte platnou adresu relay serveru.";
            return;
        }

        var confirmed = await Shell.Current.DisplayAlertAsync(
            "Resetovat účet člena",
            $"Smažou se zálohy účtu {email} (identita i historie šifrovaných chatů). Člen se na novém zařízení přihlásí přes schválení a nastaví si nové heslo; stará šifrovaná historie je pryč. Pokračovat?",
            "Resetovat", "Zrušit");
        if (!confirmed) return;
        if (!TryTakeAdminSecret(out var adminSecret)) return;

        try
        {
            var removed = await _relayAdminService.ResetAccountBackupsAsync(endpoint, adminSecret, email);
            ResetAccountStatusText = removed == 0
                ? "Pro tenhle e-mail žádné zálohy nebyly (nebo je žádné zařízení nenahrálo přihlášené). Člen se i tak přihlásí přes schválení."
                : $"Hotovo — smazáno záloh: {removed}. Nové zařízení člena počká na schválení (Admin → čekající žádosti) a člen si nastaví nové heslo.";
            ResetAccountEmailText = string.Empty;
        }
        catch (Exception ex)
        {
            ResetAccountStatusText = $"Reset se nezdařil: {ex.Message}";
        }
    }

    // ---- Admin: open invitations (Verze B, 2026-11-23) ----------------------------------------------------------------------

    public System.Collections.ObjectModel.ObservableCollection<OpenInviteItem> OpenInvites { get; } = [];

    [ObservableProperty]
    public partial string? OpenInvitesStatusText { get; set; }

    [ObservableProperty]
    public partial bool IsLoadingOpenInvites { get; set; }

    public bool HasOpenInvitesStatus => !string.IsNullOrEmpty(OpenInvitesStatusText);

    partial void OnOpenInvitesStatusTextChanged(string? value) => OnPropertyChanged(nameof(HasOpenInvitesStatus));

    [RelayCommand]
    private async Task LoadOpenInvitesAsync()
    {
        IsLoadingOpenInvites = true;
        OpenInvitesStatusText = null;
        try
        {
            var invites = await _personInviteService.ListOpenAsync();
            OpenInvites.Clear();
            foreach (var invite in invites) OpenInvites.Add(new OpenInviteItem(invite));
            OpenInvitesStatusText = invites.Count == 0 ? "Žádná čekající pozvánka." : null;
        }
        catch (Exception ex)
        {
            OpenInvitesStatusText = ex.Message;
        }
        finally
        {
            IsLoadingOpenInvites = false;
        }
    }

    [RelayCommand]
    private async Task RevokeInviteAsync(OpenInviteItem? item)
    {
        if (item is null) return;
        try
        {
            await _personInviteService.RevokeAsync(item.Invite.Id);
            OpenInvites.Remove(item);
            OpenInvitesStatusText = $"Pozvánka pro {item.Invite.DisplayName} je zrušená — její odkaz už nefunguje.";
        }
        catch (Exception ex)
        {
            OpenInvitesStatusText = ex.Message;
        }
    }

    [RelayCommand]
    private async Task CopyInviteAsync()
    {
        if (!HasInviteShareLink) return;
        await Microsoft.Maui.ApplicationModel.DataTransfer.Clipboard.SetTextAsync(InviteShareLink);
        InviteStatusText = "Odkaz zkopírován — vložte ho do zprávy.";
    }

    [RelayCommand]
    private async Task ShareInviteAsync()
    {
        if (!HasInviteShareLink) return;
        try
        {
            await Microsoft.Maui.ApplicationModel.DataTransfer.Share.Default.RequestAsync(new Microsoft.Maui.ApplicationModel.DataTransfer.ShareTextRequest
            {
                Title = "Pozvánka do SecureApp",
                Text = $"Pozvánka do SecureApp pro {InviteNameText.Trim()}: {InviteShareLink}\nOtevřete odkaz a postupujte podle návodu — instalace trvá pár minut a nikdo vás nemusí schvalovat.",
            });
        }
        catch
        {
            // No share sheet (some desktops) — the copy button still works, so fall back to it instead of failing.
            await CopyInviteAsync();
        }
    }
}
