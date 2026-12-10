namespace SecureApp.Presentation.Infrastructure;

/// <summary>
/// User-chosen accent colour (2026-09-24, Phase 4 — easy customization). Originally applied by
/// overwriting the static <c>Primary</c>/<c>AccentStrong</c> family only, taking effect on the next
/// launch because every page read them via <c>StaticResource</c> (frozen at XAML-parse time). Since
/// the 2026-12-09 fix that moved every page onto the live <c>Theme*</c> <c>DynamicResource</c> tokens
/// (see <see cref="UiDesignSystem"/>), this must also overwrite those same tokens or the custom
/// accent silently stops reaching any page — <see cref="UiDesignSystem.Apply"/> calls
/// <see cref="ApplySaved"/> right after computing the active style preset's own accent, so a saved
/// custom colour still wins (same "last writer" order as before), now live instead of next-launch.
/// Only the accent family is themed (Primary / AccentStrong and their dark-mode variants + Tertiary):
/// those drive the buttons, titles, tab highlight and chips, i.e. everything the user reads as "the
/// app's colour". Tint backgrounds (<c>AccentSoft</c>/<c>ThemeAccentSoft</c>) are NOT touched here —
/// same scope limit as before this fix, not a new one.
/// </summary>
public static class AccentPalette
{
    // 2026-10-05 — Windows multi-profile login: prefixed per-profile, see ArchivedChatsStore's own
    // identical remarks and Profiles.ActiveProfile.
    public static string PreferenceKey => Profiles.ActiveProfile.PrefKey("app_accent_hex");

    /// <summary>Preset accents offered in Settings: display name + base hex. The first is the app's original teal, so "default" is just the first preset.</summary>
    public static IReadOnlyList<(string Name, string Hex)> Presets { get; } =
    [
        ("Tyrkysová", "#14688A"),
        ("Modrá",     "#1565C0"),
        ("Zelená",    "#2E7D52"),
        ("Fialová",   "#6A4CA5"),
        ("Vínová",    "#B23A48"),
        ("Grafit",    "#455A64"),
    ];

    public static void ApplySaved()
    {
        try { Apply(Microsoft.Maui.Storage.Preferences.Default.Get(PreferenceKey, string.Empty)); }
        catch { /* best-effort — a bad/absent preference must never block startup */ }
    }

    /// <summary>Overwrites the accent-family resources from a base hex. Empty/invalid hex restores nothing (the Colors.xaml defaults stay in effect).</summary>
    public static void Apply(string? baseHex)
    {
        if (Application.Current is not { } app) return;
        if (string.IsNullOrWhiteSpace(baseHex) || !TryParseHex(baseHex, out var baseColor)) return;

        var res = app.Resources;
        // Light theme: the chosen colour as-is for Primary, a darker shade for the readable
        // AccentStrong text/icon colour. Dark theme: lightened variants so they stay legible on a
        // dark surface, matching how Colors.xaml's own PrimaryDark/AccentStrongDark relate to their
        // light counterparts.
        var primaryLight = baseColor;
        var primaryDark = Lighten(baseColor, 0.45);
        var accentStrongLight = Darken(baseColor, 0.22);
        var accentStrongDark = Lighten(baseColor, 0.55);

        res["Primary"] = primaryLight;
        res["Tertiary"] = Darken(baseColor, 0.30);
        res["AccentStrong"] = accentStrongLight;
        res["PrimaryDark"] = primaryDark;
        res["AccentStrongDark"] = accentStrongDark;

        // Every page actually reads the already-resolved Theme* DynamicResource tokens (2026-12-09),
        // not the pair above — those must be overwritten too or a saved custom accent stops reaching
        // any page. UiDesignSystem.Apply() calls ApplySaved() right after setting these from the
        // active style preset, so this intentionally wins (same "custom colour overrides the preset"
        // order as before).
        var isDark = app.RequestedTheme == AppTheme.Dark;
        res["ThemeAccent"] = isDark ? primaryDark : primaryLight;
        res["ThemeAccentStrong"] = isDark ? accentStrongDark : accentStrongLight;
    }

    public static bool IsValidHex(string? hex) => TryParseHex(hex, out _);

    public static bool TryParseHex(string? hex, out Color color)
    {
        color = Colors.Transparent;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var s = hex.Trim();
        if (!s.StartsWith('#')) s = "#" + s;
        if (s.Length != 7) return false; // require #RRGGBB
        try { color = Color.FromArgb(s); return true; }
        catch { return false; }
    }

    private static Color Lighten(Color c, double amount)
        => Color.FromRgba(
            c.Red + (1 - c.Red) * amount,
            c.Green + (1 - c.Green) * amount,
            c.Blue + (1 - c.Blue) * amount,
            c.Alpha);

    private static Color Darken(Color c, double amount)
        => Color.FromRgba(c.Red * (1 - amount), c.Green * (1 - amount), c.Blue * (1 - amount), c.Alpha);
}
