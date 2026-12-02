namespace SecureApp.Presentation.Invitations;

/// <summary>
/// An invitation token that arrived through the Android deep link (<c>secureapp://join/&lt;token&gt;</c>) but has not been
/// used yet (2026-11-21). Kept in Preferences, so it survives the app being killed between "tap the link" and "finish
/// activating" — the person may well be asked for a password, the install may have restarted the app, etc. Cleared as soon
/// as the activation request that carries it has been sent.
/// </summary>
public static class PendingJoinInvite
{
    private const string Key = "pending_join_invite_token";

    /// <summary>Raised on the thread that stored a new token (the Activity's) — handlers marshal to the UI thread themselves.</summary>
    public static event Action? Received;

    public static string? Get()
    {
        try { return Preferences.Default.Get<string?>(Key, null); }
        catch { return null; }
    }

    public static void Set(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return;
        try { Preferences.Default.Set(Key, token.Trim()); } catch { /* a lost token only means pasting the link instead */ }
        Received?.Invoke();
    }

    public static void Clear()
    {
        try { Preferences.Default.Remove(Key); } catch { }
    }
}
