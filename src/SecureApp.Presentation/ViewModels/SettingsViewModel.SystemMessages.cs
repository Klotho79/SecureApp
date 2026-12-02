using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureApp.Domain.Interfaces.Services;

namespace SecureApp.Presentation.ViewModels;

/// <summary>One system message in Admin → Zprávy: what it says and how many devices confirmed it.</summary>
public sealed record AnnouncementEntryItem(Guid Id, string Title, string Body, string Detail, AnnouncementLevel Level)
{
    /// <summary>Accent colour of the level (info blue, important orange, critical red) — the same ones the full-screen window uses.</summary>
    public Color AccentColor => Level switch
    {
        AnnouncementLevel.Critical => Color.FromArgb("#C62828"),
        AnnouncementLevel.Important => Color.FromArgb("#B26A00"),
        _ => Color.FromArgb("#14688A"),
    };

    public string LevelText => Level switch
    {
        AnnouncementLevel.Critical => "⛔ Kritické",
        AnnouncementLevel.Important => "⚠️ Důležité",
        _ => "ℹ️ Informace",
    };
}

/// <summary>
/// Admin → Zprávy (2026-11-29, user's own correction: the admin's system message belongs in the admin area, the Oznámení under Chaty is the
/// archive). An Admin writes a message that every member sees in a window over the whole app until they confirm it ("ulož si heslo",
/// "aktualizuj appku"), sees how many devices confirmed it and may withdraw it. One-way — there is no reply.
/// </summary>
public sealed partial class SettingsViewModel
{
    private static readonly int[] SystemMessageValidityDays = [0, 1, 7, 30];

    public IReadOnlyList<string> SystemMessageLevelChoices { get; } =
    [
        "Informace (modré okno)",
        "Důležité (oranžové okno)",
        "Kritické (červené, nejde zavřít zpět tlačítkem)",
    ];

    public IReadOnlyList<string> SystemMessageValidityChoices { get; } =
    [
        "Platí do odvolání",
        "Platí 1 den",
        "Platí 7 dní",
        "Platí 30 dní",
    ];

    public ObservableCollection<AnnouncementEntryItem> SystemMessages { get; } = [];

    [ObservableProperty]
    public partial string? SystemMessageStatusText { get; set; }

    public bool HasSystemMessageStatus => !string.IsNullOrEmpty(SystemMessageStatusText);

    [ObservableProperty]
    public partial string SystemMessageTitleText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SystemMessageBodyText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int SystemMessageLevelIndex { get; set; }

    [ObservableProperty]
    public partial int SystemMessageValidityIndex { get; set; } = 2;

    [ObservableProperty]
    public partial bool IsSendingSystemMessage { get; set; }

    public bool CanSendSystemMessage => !IsSendingSystemMessage;

    partial void OnSystemMessageStatusTextChanged(string? value) => OnPropertyChanged(nameof(HasSystemMessageStatus));

    partial void OnIsSendingSystemMessageChanged(bool value) => OnPropertyChanged(nameof(CanSendSystemMessage));

    [RelayCommand]
    private async Task LoadSystemMessagesAsync()
    {
        try
        {
            SystemMessages.Clear();
            foreach (var a in await _announcementService.ListAllAsync())
            {
                var expires = a.ExpiresAtUtc is { } e ? $", platí do {e.ToLocalTime():d. M. yyyy}" : "";
                SystemMessages.Add(new AnnouncementEntryItem(a.Id, a.Title, a.Body,
                    $"{a.CreatedAtUtc.ToLocalTime():d. M. yyyy H:mm}{expires} · potvrdilo {a.AckCount} z {a.DeviceCount} zařízení", a.Level));
            }
            SystemMessageStatusText = SystemMessages.Count == 0 ? "Zatím žádná zpráva." : null;
        }
        catch (Exception ex)
        {
            SystemMessageStatusText = ex.Message;
        }
    }

    [RelayCommand]
    private async Task SendSystemMessageAsync()
    {
        SystemMessageStatusText = null;
        if (string.IsNullOrWhiteSpace(SystemMessageTitleText) || string.IsNullOrWhiteSpace(SystemMessageBodyText))
        {
            SystemMessageStatusText = "Vyplňte nadpis i text zprávy.";
            return;
        }
        if (SystemMessageTitleText.Trim().Length > 120)
        {
            SystemMessageStatusText = "Nadpis je moc dlouhý (nejvýš 120 znaků).";
            return;
        }

        var confirmed = await Shell.Current.DisplayAlertAsync(
            "Odeslat zprávu všem?",
            $"„{SystemMessageTitleText.Trim()}“ se ukáže všem členům v okně přes celou appku, dokud ji nepotvrdí.",
            "Odeslat", "Zrušit");
        if (!confirmed) return;

        IsSendingSystemMessage = true;
        try
        {
            var days = SystemMessageValidityDays[Math.Clamp(SystemMessageValidityIndex, 0, SystemMessageValidityDays.Length - 1)];
            await _announcementService.CreateAsync(SystemMessageTitleText, SystemMessageBodyText,
                (AnnouncementLevel)Math.Clamp(SystemMessageLevelIndex, 0, 2), days);
            SystemMessageTitleText = string.Empty;
            SystemMessageBodyText = string.Empty;
            await LoadSystemMessagesAsync();
            SystemMessageStatusText = "Odesláno — členům se ukáže hned, jakmile je appka otevřená (jinak jako upozornění).";
        }
        catch (Exception ex)
        {
            SystemMessageStatusText = ex.Message;
        }
        finally
        {
            IsSendingSystemMessage = false;
        }
    }

    [RelayCommand]
    private async Task DeleteSystemMessageAsync(AnnouncementEntryItem? item)
    {
        if (item is null) return;
        if (!await Shell.Current.DisplayAlertAsync("Odvolat zprávu?", $"„{item.Title}“ se už nikomu dalšímu neukáže. Kdo ji už viděl, ji má.", "Odvolat", "Ponechat"))
            return;
        try
        {
            await _announcementService.DeleteAsync(item.Id);
            SystemMessages.Remove(item);
            SystemMessageStatusText = "Zpráva je odvolaná — kdo ji ještě neviděl, už ji neuvidí.";
        }
        catch (Exception ex)
        {
            SystemMessageStatusText = ex.Message;
        }
    }
}
