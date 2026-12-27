using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureApp.Domain.ValueObjects;
using SecureApp.Presentation.Infrastructure;

namespace SecureApp.Presentation.ViewModels;

/// <summary>
/// Nastavení → Admin → Členové: "Zapomenutá hesla" (2026-12-20; self-service since 2026-12-26). A member who forgot their PC
/// password asks from the login page; the relay auto-pushes the code to every device it already has on file for that e-mail
/// (identity check = "you already have an approved device", not a phone call anymore). This list is now mostly a fallback/audit
/// view: a request only truly needs the admin when it has no matching device (<see cref="PasswordResetItem.PushDelivered"/>
/// false) — "Vydat kód" mints a fresh one to dictate by phone, same as the whole original flow. The relay keeps only the
/// code's hash (30 min, 5 tries).
/// </summary>
public sealed partial class SettingsViewModel
{
    [ObservableProperty]
    public partial ObservableCollection<PasswordResetItem> PasswordResets { get; set; } = [];

    [ObservableProperty]
    public partial bool HasPasswordResets { get; set; }

    [ObservableProperty]
    public partial bool HasNoPasswordResets { get; set; } = true;

    partial void OnHasPasswordResetsChanged(bool value) => HasNoPasswordResets = !value;

    [ObservableProperty]
    public partial string? PasswordResetsStatusText { get; set; }

    [ObservableProperty]
    public partial bool HasPasswordResetsStatus { get; set; }

    partial void OnPasswordResetsStatusTextChanged(string? value) => HasPasswordResetsStatus = !string.IsNullOrEmpty(value);

    [RelayCommand]
    private async Task LoadPasswordResetsAsync()
    {
        if (!IsAdmin || !Uri.TryCreate(RelayEndpointText, UriKind.Absolute, out var endpoint)) return;
        try
        {
            var pending = await _relayAdminService.GetPendingPasswordResetsAsync(endpoint);
            PasswordResets = new ObservableCollection<PasswordResetItem>(pending.OrderBy(r => r.CreatedAtUtc).Select(r => new PasswordResetItem(r)));
            HasPasswordResets = PasswordResets.Count > 0;
        }
        catch (Exception ex)
        {
            PasswordResetsStatusText = $"Žádosti o obnovu hesla se nepodařilo načíst: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task IssuePasswordResetCodeAsync(PasswordResetItem? item)
    {
        if (item is null || !Uri.TryCreate(RelayEndpointText, UriKind.Absolute, out var endpoint)) return;
        PasswordResetsStatusText = null;
        try
        {
            var issued = await _relayAdminService.IssuePasswordResetCodeAsync(endpoint, item.Id);
            AppLog.Event("admin.password-reset.code-issued");
            item.ShowCode(issued.Code, issued.ExpiresAtUtc);
            PasswordResetsStatusText = $"Kód pro {item.ProfileName} nadiktujte jen jemu a až si ověříte, že je to opravdu on. Platí do {issued.ExpiresAtUtc.LocalDateTime:H:mm}, 5 pokusů.";
        }
        catch (Exception ex)
        {
            PasswordResetsStatusText = $"Kód se nepodařilo vydat: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task RejectPasswordResetAsync(PasswordResetItem? item)
    {
        if (item is null || !Uri.TryCreate(RelayEndpointText, UriKind.Absolute, out var endpoint)) return;
        if (Shell.Current?.CurrentPage is not { } page
            || !await page.DisplayAlertAsync("Zamítnout žádost", $"Zamítnout obnovu hesla pro „{item.ProfileName}“ ({item.Email})?", "Zamítnout", "Zrušit"))
            return;

        PasswordResetsStatusText = null;
        try
        {
            await _relayAdminService.RejectPasswordResetAsync(endpoint, item.Id);
            AppLog.Event("admin.password-reset.rejected");
            PasswordResetsStatusText = $"Žádost „{item.ProfileName}“ zamítnuta.";
            await LoadPasswordResetsAsync();
        }
        catch (Exception ex)
        {
            PasswordResetsStatusText = $"Zamítnutí se nezdařilo: {ex.Message}";
        }
    }
}

/// <summary>One waiting request; after "Vydat kód" it also carries the code to read out.</summary>
public sealed partial class PasswordResetItem(PasswordResetRequest request) : ObservableObject
{
    public Guid Id { get; } = request.Id;
    public string ProfileName { get; } = request.ProfileName;
    public string Email { get; } = request.Email;
    public bool PushDelivered { get; } = request.PushDelivered;
    public string CreatedText { get; } = $"Požádal(a) {request.CreatedAtUtc.LocalDateTime:d. M. H:mm}"
        + (request.PushDelivered ? " · kód poslán na telefon automaticky" : " · žádné spárované zařízení, zavolejte a vydejte kód");

    [ObservableProperty]
    public partial string? CodeText { get; set; }

    [ObservableProperty]
    public partial bool HasCode { get; set; }

    public void ShowCode(string code, DateTimeOffset expiresAtUtc)
    {
        // "1234 5678" is easier to dictate than eight digits in a row.
        CodeText = code.Length == 8 ? $"{code[..4]} {code[4..]}" : code;
        HasCode = true;
    }
}
