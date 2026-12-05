using Microsoft.Maui.Controls;
using Microsoft.Maui.Storage;
using SecureApp.Domain.Enums;

namespace SecureApp.Presentation.Infrastructure;

/// <summary>
/// Admin-only visual style, density, and layout switcher (2026-12-04).
/// Non-Admin devices (and Admins using "Náhled jako role" to preview a lower role) always resolve
/// to the baseline default look (Preset 0, Density 0, Classic layout) so regular users are
/// completely unaffected while the Admin evaluates new visual directions and layouts.
/// </summary>
public static class UiDesignSystem
{
    public static string StylePresetPreferenceKey => Profiles.ActiveProfile.PrefKey("admin_ui_style_preset");
    public static string DensityPresetPreferenceKey => Profiles.ActiveProfile.PrefKey("admin_ui_density_preset");
    public static string DashboardLayoutPreferenceKey => Profiles.ActiveProfile.PrefKey("admin_ui_dashboard_layout");
    public static string SettingsLayoutPreferenceKey => Profiles.ActiveProfile.PrefKey("admin_ui_settings_layout");

    public static IReadOnlyList<string> StylePresetChoices { get; } =
    [
        "Výchozí (aktuální)",
        "A · Teplý editorial",
        "B · Midnight Indigo",
        "C · Švýcarský kontrast"
    ];

    public static IReadOnlyList<string> DensityPresetChoices { get; } =
    [
        "Standardní",
        "Kompaktní",
        "Vzdušná"
    ];

    public static IReadOnlyList<string> DashboardLayoutChoices { get; } =
    [
        "Klasický seznam",
        "Kokpit (kompaktní dlaždice)"
    ];

    public static IReadOnlyList<string> SettingsLayoutChoices { get; } =
    [
        "Klasické záložky",
        "Boční menu (jen PC)"
    ];

    private static Role _lastEffectiveRole = Role.Modifier;
    private static (int Style, int Density, bool Dark)? _appliedSignature;

    public static bool IsAdminEligible(Role effectiveRole) => effectiveRole == Role.Admin;

    public static int GetSavedStylePreset() => Math.Clamp(Preferences.Default.Get(StylePresetPreferenceKey, 0), 0, StylePresetChoices.Count - 1);
    public static int GetSavedDensityPreset() => Math.Clamp(Preferences.Default.Get(DensityPresetPreferenceKey, 0), 0, DensityPresetChoices.Count - 1);
    public static int GetSavedDashboardLayout() => Math.Clamp(Preferences.Default.Get(DashboardLayoutPreferenceKey, 0), 0, DashboardLayoutChoices.Count - 1);
    public static int GetSavedSettingsLayout() => Math.Clamp(Preferences.Default.Get(SettingsLayoutPreferenceKey, 0), 0, SettingsLayoutChoices.Count - 1);

    public static void SetStylePreset(int index)
        => Preferences.Default.Set(StylePresetPreferenceKey, Math.Clamp(index, 0, StylePresetChoices.Count - 1));

    public static void SetDensityPreset(int index)
        => Preferences.Default.Set(DensityPresetPreferenceKey, Math.Clamp(index, 0, DensityPresetChoices.Count - 1));

    public static void SetDashboardLayout(int index)
        => Preferences.Default.Set(DashboardLayoutPreferenceKey, Math.Clamp(index, 0, DashboardLayoutChoices.Count - 1));

    public static void SetSettingsLayout(int index)
        => Preferences.Default.Set(SettingsLayoutPreferenceKey, Math.Clamp(index, 0, SettingsLayoutChoices.Count - 1));

    public static void ResetAll()
    {
        SetStylePreset(0);
        SetDensityPreset(0);
        SetDashboardLayout(0);
        SetSettingsLayout(0);
    }

    /// <summary>Effective dashboard layout (1 = Cockpit) — strictly 0 (Classic) for non-Admins.</summary>
    public static bool UseCockpitDashboard(Role effectiveRole)
        => IsAdminEligible(effectiveRole) && GetSavedDashboardLayout() == 1;

    /// <summary>Effective settings PC sidebar layout (1 = Sidebar) — strictly false for non-Admins.</summary>
    public static bool UseDesktopSettingsSidebar(Role effectiveRole)
        => IsAdminEligible(effectiveRole)
           && GetSavedSettingsLayout() == 1
           && Microsoft.Maui.Devices.DeviceInfo.Current.Idiom == Microsoft.Maui.Devices.DeviceIdiom.Desktop;

    /// <summary>Re-applies the active theme tokens using the last known effective role (e.g., on Light/Dark switch).</summary>
    public static void Refresh() => Apply(_lastEffectiveRole);

    /// <summary>
    /// Applies the saved visual preset + density if <paramref name="effectiveRole"/> is Admin;
    /// otherwise forces baseline defaults so non-Admins and role-previews never see experimental styling.
    /// </summary>
    public static void Apply(Role effectiveRole)
    {
        _lastEffectiveRole = effectiveRole;
        if (Application.Current is not { } app) return;

        var admin = IsAdminEligible(effectiveRole);
        var styleIndex = admin ? GetSavedStylePreset() : 0;
        var densityIndex = admin ? GetSavedDensityPreset() : 0;
        var isDark = app.RequestedTheme == AppTheme.Dark;

        // Idempotence guard (perf): every key written below is bound via DynamicResource by the
        // implicit Page/Button/CardBorder styles, so rewriting them re-evaluates every live control in
        // the app. Apply() runs on each dashboard/settings load — doing the work when nothing changed
        // made animations and scrolling stutter. Only re-apply when the effective look really changed.
        var signature = (styleIndex, densityIndex, isDark);
        if (_appliedSignature == signature) return;
        _appliedSignature = signature;
        var res = app.Resources;

        // 1. Surface & stroke palette per preset + light/dark mode
        var (pageBg, cardBg, cardStroke, surfaceAlt, headingFont, btnRadius, primaryLight, primaryDark, accentSoftLight, accentSoftDark, accentStrongLight, accentStrongDark) = styleIndex switch
        {
            // A · Teplý editorial — slonovinové pozadí, krémové (ne bílé) karty, lesní zelená.
            1 => (
                pageBg: Color.FromArgb(isDark ? "#171614" : "#F6F3EC"),
                cardBg: Color.FromArgb(isDark ? "#22201D" : "#FFFDF9"),
                cardStroke: Color.FromArgb(isDark ? "#35312B" : "#E9E2D2"),
                surfaceAlt: Color.FromArgb(isDark ? "#2D2A25" : "#EDE7DA"),
                headingFont: "SpectralSemibold",
                btnRadius: 12,
                primaryLight: "#1F5E4B",
                primaryDark: "#6EC4A7",
                accentSoftLight: "#E1EFEA",
                accentSoftDark: "#1A352C",
                accentStrongLight: "#154234",
                accentStrongDark: "#9CE0C8"
            ),
            // B · Midnight Indigo — chladná perlová plocha / hluboká námořnická modř, indigo akcent.
            2 => (
                pageBg: Color.FromArgb(isDark ? "#0A0F1E" : "#EEF1F8"),
                cardBg: Color.FromArgb(isDark ? "#131B2E" : "#F8FAFF"),
                cardStroke: Color.FromArgb(isDark ? "#2B3B63" : "#D8DFEE"),
                surfaceAlt: Color.FromArgb(isDark ? "#1A2540" : "#E3E8F4"),
                headingFont: "PlexSans",
                btnRadius: 8,
                primaryLight: "#3B49DF",
                primaryDark: "#38BDF8",
                accentSoftLight: "#E5E8FC",
                accentSoftDark: "#162C46",
                accentStrongLight: "#2833A8",
                accentStrongDark: "#7DD3FC"
            ),
            // C · Švýcarský kontrast — neutrální šedá, ostré hrany, barva jen jako signál.
            3 => (
                pageBg: Color.FromArgb(isDark ? "#0D0D0E" : "#F2F2F0"),
                cardBg: Color.FromArgb(isDark ? "#171719" : "#FFFFFF"),
                cardStroke: Color.FromArgb(isDark ? "#2E2E32" : "#C9C9C4"),
                surfaceAlt: Color.FromArgb(isDark ? "#222226" : "#E6E6E2"),
                headingFont: "PlexSans",
                btnRadius: 4,
                primaryLight: "#141517",
                primaryDark: "#F5F5F5",
                accentSoftLight: "#E7EEFB",
                accentSoftDark: "#172334",
                accentStrongLight: "#1D4ED8",
                accentStrongDark: "#60A5FA"
            ),
            // 0 · Výchozí (současný vzhled 1:1)
            _ => (
                pageBg: Color.FromArgb(isDark ? "#1B1F22" : "#FFFFFF"),
                cardBg: Color.FromArgb(isDark ? "#26292C" : "#FFFFFF"),
                cardStroke: Color.FromArgb(isDark ? "#404040" : "#E4E8EB"),
                surfaceAlt: Color.FromArgb(isDark ? "#232729" : "#EEF2F5"),
                headingFont: "SpectralSemibold",
                btnRadius: 8,
                primaryLight: "#14688A",
                primaryDark: "#6FC3E5",
                accentSoftLight: "#E3F0F5",
                accentSoftDark: "#123240",
                accentStrongLight: "#0D4E64",
                accentStrongDark: "#7FCBE8"
            )
        };

        res["ThemePageBg"] = pageBg;
        res["ThemeCardBg"] = cardBg;
        res["ThemeCardStrokeBrush"] = new SolidColorBrush(cardStroke);
        res["ThemeSurfaceAlt"] = surfaceAlt;
        res["ThemeHeadingFont"] = headingFont;
        res["ThemeButtonCornerRadius"] = btnRadius;

        // 2. Accent tokens (still overridden by custom AccentPalette hex if the user set one)
        res["Primary"] = Color.FromArgb(primaryLight);
        res["PrimaryDark"] = Color.FromArgb(primaryDark);
        res["AccentSoft"] = Color.FromArgb(accentSoftLight);
        res["AccentSoftDark"] = Color.FromArgb(accentSoftDark);
        res["AccentStrong"] = Color.FromArgb(accentStrongLight);
        res["AccentStrongDark"] = Color.FromArgb(accentStrongDark);
        res["SurfaceAlt"] = Color.FromArgb(styleIndex switch
        {
            1 => "#EDE7DA",
            2 => "#E3E8F4",
            3 => "#E6E6E2",
            _ => "#EEF2F5"
        });
        res["SurfaceAltDark"] = Color.FromArgb(styleIndex switch
        {
            1 => "#2D2A25",
            2 => "#1A2540",
            3 => "#222226",
            _ => "#232729"
        });

        // Entry/Editor/Picker/.../SearchBar fill: Transparent for the baseline style (unchanged
        // look for everyone), the style's own SurfaceAlt otherwise so inputs don't just show the
        // white/cream card behind them.
        res["ThemeInputBg"] = styleIndex == 0 ? Colors.Transparent : surfaceAlt;

        // Re-apply user's custom accent color if saved, then refresh chat bubbles
        AccentPalette.ApplySaved();
        ChatAppearance.Refresh();

        // 3. Density tokens
        var (cardPadding, cardMargin, btnPadding) = densityIndex switch
        {
            1 => (new Thickness(8, 6), new Thickness(0, 2), new Thickness(10, 6)),     // Kompaktní
            2 => (new Thickness(16, 14), new Thickness(0, 6), new Thickness(16, 12)),  // Vzdušná
            _ => (new Thickness(12), new Thickness(0, 4), new Thickness(14, 10))       // Standardní
        };
        res["ThemeCardPadding"] = cardPadding;
        res["ThemeCardMargin"] = cardMargin;
        res["ThemeButtonPadding"] = btnPadding;
    }
}
