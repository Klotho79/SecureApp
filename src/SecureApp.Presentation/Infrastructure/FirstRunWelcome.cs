namespace SecureApp.Presentation.Infrastructure;

/// <summary>What a person who has not activated this device yet said they want (2026-11-21, "úvodní obrazovka"): the
/// three buttons on the Nástěnka welcome card. All three end in Nastavení → Systém → Připojení, which has the one
/// activation form; the choice only decides which guidance is shown there.</summary>
public enum WelcomeIntent
{
    None = 0,
    /// <summary>"Mám pozvánku" — paste the invitation link (the clipboard is tried at once).</summary>
    Invitation,
    /// <summary>"Mám účet z jiného zařízení" — e-mail + account password.</summary>
    ExistingAccount,
    /// <summary>"Chci přístup" — e-mail + a new password; an admin approves the request.</summary>
    RequestAccess,
}

/// <summary>Hand-over between the welcome card and <c>SettingsPage</c>, same pattern as <c>OpicentrumCredentialsRequest</c>.</summary>
public static class FirstRunWelcome
{
    private static int _pending;

    public static void Request(WelcomeIntent intent) => Interlocked.Exchange(ref _pending, (int)intent);

    public static WelcomeIntent TryConsume() => (WelcomeIntent)Interlocked.Exchange(ref _pending, 0);
}
