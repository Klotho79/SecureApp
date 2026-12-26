namespace SecureApp.Presentation.Profiles;

/// <summary>
/// 2026-12-20, user's ask: the PC profile logs out after a period without keyboard/mouse input and that
/// period is chosen in Settings → Profil. Platform-neutral on purpose (the Settings ViewModel is shared);
/// only the Windows-only <c>Infrastructure.IdleLogout</c> watcher acts on it. Stored per profile
/// (<see cref="ActiveProfile.PrefKey"/>), read again on every watcher tick so a change applies at once.
/// 0 = automatic logout switched off.
/// </summary>
public static class IdleLogoutSetting
{
    public const int DefaultMinutes = 10;

    /// <summary>Choices shown in the picker, in minutes; 0 = never.</summary>
    public static readonly IReadOnlyList<int> ChoiceMinutes = [0, 5, 10, 15, 30, 60];

    public static readonly IReadOnlyList<string> ChoiceLabels = ["Vypnuto", "5 minut", "10 minut", "15 minut", "30 minut", "60 minut"];

    private static string Key => ActiveProfile.PrefKey("idle_logout_minutes");

    public static int Minutes
    {
        get => Microsoft.Maui.Storage.Preferences.Default.Get(Key, DefaultMinutes);
        set => Microsoft.Maui.Storage.Preferences.Default.Set(Key, value);
    }

    /// <summary>Picker index of the stored value; an unknown stored value falls back to the default's index.</summary>
    public static int Index
    {
        get
        {
            var index = ChoiceMinutes.ToList().IndexOf(Minutes);
            return index >= 0 ? index : ChoiceMinutes.ToList().IndexOf(DefaultMinutes);
        }
        set
        {
            if (value >= 0 && value < ChoiceMinutes.Count)
                Minutes = ChoiceMinutes[value];
        }
    }
}
