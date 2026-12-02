using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureApp.Presentation.Profiles;

namespace SecureApp.Presentation.ViewModels;

/// <summary>
/// Windows-only profile picker/login (2026-10-05, see <see cref="ActiveProfile"/>'s own remarks) —
/// shown instead of <see cref="Views.AppShell"/> while <see cref="ActiveProfile.RequiresLogin"/> is
/// true. No DI: <see cref="ProfileRegistry"/>/<see cref="ActiveProfile"/> are static, file-backed, and
/// deliberately readable before any of the app's real (data-directory-dependent) services exist.
/// </summary>
public sealed partial class ProfileLoginViewModel : ObservableObject
{
    public ObservableCollection<ProfileRegistry.Profile> Profiles { get; } = new(ProfileRegistry.LoadAll());

    public bool HasProfiles => Profiles.Count > 0;

    public bool HasNoProfiles => Profiles.Count == 0;

    [ObservableProperty]
    public partial ProfileRegistry.Profile? SelectedProfile { get; set; }

    [ObservableProperty]
    public partial string PasswordText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsCreatingNewProfile { get; set; }

    /// <summary>"Přihlásit se existujícím účtem" (2026-11-21) — a PC with no local profile yet (or a new person on it) must be able to log in to an account that already exists on the relay, not only create a brand-new one.</summary>
    [ObservableProperty]
    public partial bool IsLoggingInToExistingAccount { get; set; }

    [ObservableProperty]
    public partial string ExistingAccountEmailText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ExistingAccountPasswordText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsCheckingExistingAccount { get; set; }

    /// <summary>Drives the existing-profile picker's own visibility — this codebase's established "no converters" convention (a plain inverse bool property, same pattern as e.g. ContactsViewModel.HasNoResults) rather than an IsCreatingNewProfile-inverting converter.</summary>
    public bool IsSelectingExistingProfile => !IsCreatingNewProfile && !IsLoggingInToExistingAccount;

    partial void OnIsCreatingNewProfileChanged(bool value) => OnPropertyChanged(nameof(IsSelectingExistingProfile));

    partial void OnIsLoggingInToExistingAccountChanged(bool value) => OnPropertyChanged(nameof(IsSelectingExistingProfile));

    [RelayCommand]
    private void ShowExistingAccountLogin()
    {
        IsLoggingInToExistingAccount = true;
        ErrorText = null;
    }

    [RelayCommand]
    private void CancelExistingAccountLogin()
    {
        IsLoggingInToExistingAccount = false;
        ExistingAccountPasswordText = string.Empty;
        ErrorText = null;
    }

    /// <summary>
    /// Proves the e-mail + backup password against the relay FIRST (so a typo is reported here, not after a
    /// restart into an empty profile), then creates this PC's local profile for the account and restarts into it
    /// carrying the credentials in the child's environment — that process restores the account's identity and
    /// requests activation (instant for an already-known e-mail, see the relay's POST /activation/request).
    /// The same password also becomes this PC's local profile password.
    /// </summary>
    [RelayCommand]
    private async Task LogInToExistingAccountAsync()
    {
        var email = ExistingAccountEmailText.Trim();
        var password = ExistingAccountPasswordText;
        if (!IsPlausibleEmail(email) || password.Length == 0)
        {
            ErrorText = "Zadejte e-mail a heslo svého účtu.";
            return;
        }

        IsCheckingExistingAccount = true;
        ErrorText = null;
        try
        {
            var displayName = await Identity.IdentityBackupService.VerifyRelayBackupAsync(new Uri(Transport.RelayDefaults.DefaultEndpoint), email, password);

            if (Profiles.Any(p => string.Equals(p.Name, displayName, StringComparison.OrdinalIgnoreCase)))
            {
                ErrorText = $"Účet „{displayName}“ už na tomhle PC je — vyberte ho v seznamu profilů.";
                return;
            }

            var profile = ProfileRegistry.Create(displayName, password, email: email);
            ActiveProfile.SetActiveAndRestart(profile, (email, password, RestoreExisting: true));
        }
        catch (Exception ex)
        {
            ErrorText = ex is InvalidOperationException ? ex.Message : $"Přihlášení se nezdařilo: {Transport.RelayHttp.DescribeException(ex)}";
        }
        finally
        {
            IsCheckingExistingAccount = false;
        }
    }

    /// <summary>Registration (2026-10-26): the profile is named "Jméno Příjmení"; the e-mail lets an admin find the new member and grant a role / a document to write.</summary>
    [ObservableProperty]
    public partial string NewFirstNameText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewLastNameText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewEmailText { get; set; } = string.Empty;

    /// <summary>
    /// Invitation link (2026-11-21, "jednoduché předání appky a vytvoření účtu"): pasting it fills in the name and e-mail the
    /// admin invited, so the person only chooses a password — and the first launch is then approved on the spot. Optional;
    /// without it registration works as before (an admin approves a genuinely new e-mail).
    /// </summary>
    [ObservableProperty]
    public partial string InviteLinkText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? InviteInfoText { get; set; }

    public bool HasInviteInfo => !string.IsNullOrEmpty(InviteInfoText);

    partial void OnInviteInfoTextChanged(string? value) => OnPropertyChanged(nameof(HasInviteInfo));

    /// <summary>The token of an invitation the relay confirmed is valid; sent along on the first launch.</summary>
    private string? _inviteToken;

    partial void OnInviteLinkTextChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && Invitations.PersonInviteLink.TryParseToken(value, out var token) && token != _inviteToken)
            _ = ApplyInviteAsync(token);
    }

    private async Task ApplyInviteAsync(string token)
    {
        ErrorText = null;
        try
        {
            var info = await Invitations.PersonInvitePublicLookup.PeekAsync(token);
            if (info is null)
            {
                _inviteToken = null;
                InviteInfoText = null;
                ErrorText = "Tahle pozvánka už neplatí (už byla použitá, nebo vypršela). Požádejte o novou.";
                return;
            }

            _inviteToken = token;
            NewEmailText = info.Email;
            // "Jana Nováková" -> first/last name, only where the person has not typed anything yet.
            var name = info.DisplayName.Trim();
            var split = name.LastIndexOf(' ');
            if (string.IsNullOrWhiteSpace(NewFirstNameText)) NewFirstNameText = split > 0 ? name[..split].Trim() : name;
            if (string.IsNullOrWhiteSpace(NewLastNameText) && split > 0) NewLastNameText = name[(split + 1)..].Trim();
            InviteInfoText = $"Pozvánka pro {info.DisplayName} je platná. Stačí zvolit heslo účtu.";
        }
        catch (Exception ex)
        {
            ErrorText = ex is InvalidOperationException ? ex.Message : $"Pozvánku se nepodařilo ověřit: {Transport.RelayHttp.DescribeException(ex)}";
        }
    }

    [ObservableProperty]
    public partial string NewPasswordText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewPasswordConfirmText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? ErrorText { get; set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorText);

    partial void OnErrorTextChanged(string? value) => OnPropertyChanged(nameof(HasError));

    partial void OnSelectedProfileChanged(ProfileRegistry.Profile? value) => ErrorText = null;

    [RelayCommand]
    private void ShowCreateNewProfile()
    {
        IsCreatingNewProfile = true;
        ErrorText = null;
    }

    [RelayCommand]
    private void CancelCreateNewProfile()
    {
        IsCreatingNewProfile = false;
        NewFirstNameText = string.Empty;
        NewLastNameText = string.Empty;
        NewEmailText = string.Empty;
        NewPasswordText = string.Empty;
        NewPasswordConfirmText = string.Empty;
        InviteLinkText = string.Empty;
        InviteInfoText = null;
        _inviteToken = null;
        ErrorText = null;
    }

    /// <summary>Verifies the chosen existing profile's password and, if it matches, hands off to <see cref="ActiveProfile.SetActiveAndRestart"/> — this never returns on success (the process restarts).</summary>
    [RelayCommand]
    private void LogIn()
    {
        if (SelectedProfile is not { } profile)
        {
            ErrorText = "Nejprve vyberte svůj profil.";
            return;
        }
        if (!ProfileRegistry.TryVerifyPassword(profile, PasswordText))
        {
            ErrorText = "Špatné heslo.";
            return;
        }
        ActiveProfile.SetActiveAndRestart(profile);
    }

    /// <summary>Creates a brand-new profile and immediately logs into it — never returns on success.</summary>
    [RelayCommand]
    private void CreateAndLogIn()
    {
        var firstName = NewFirstNameText.Trim();
        var lastName = NewLastNameText.Trim();
        var email = NewEmailText.Trim();
        if (firstName.Length == 0 || lastName.Length == 0)
        {
            ErrorText = "Zadejte jméno a příjmení.";
            return;
        }
        if (!IsPlausibleEmail(email))
        {
            ErrorText = "Zadejte platný e-mail — podle něj vás admin najde mezi členy.";
            return;
        }
        var name = $"{firstName} {lastName}";
        if (Profiles.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            ErrorText = "Profil s tímto jménem už existuje.";
            return;
        }
        // 2026-11-21: this password is also the ACCOUNT password the automatic identity backup is encrypted with (and
        // part of its public lookup key), so it has the backup's own 8-character floor, not the old local-gate 4.
        if (NewPasswordText.Length < Identity.AccountBackupState.MinimumPasswordLength)
        {
            ErrorText = $"Heslo účtu musí mít alespoň {Identity.AccountBackupState.MinimumPasswordLength} znaků — chrání zálohu účtu, díky které se přihlásíte na jiném zařízení.";
            return;
        }
        if (NewPasswordText != NewPasswordConfirmText)
        {
            ErrorText = "Hesla se neshodují.";
            return;
        }

        var profile = ProfileRegistry.Create(name, NewPasswordText, firstName, lastName, email);
        ActiveProfile.SetActiveAndRestart(profile, (email, NewPasswordText, RestoreExisting: false), _inviteToken);
    }

    private static bool IsPlausibleEmail(string email)
    {
        var at = email.IndexOf('@');
        return at > 0 && email.IndexOf('.', at) > at + 1 && !email.EndsWith('.') && !email.Contains(' ');
    }
}
