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
        "A · Healthcare Blue",
        "B · iOS-style Clean",
        "C · Soft Medical Bento",
        "D · Medical Teal"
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

    /// <summary>Whether the Cockpit dashboard is shown — never for non-Admins or the default style.</summary>
    public static bool UseCockpitDashboard(Role effectiveRole)
    {
        // "Výchozí" is always the original dashboard; A, B and D bring their own; only C follows the layout picker.
        var style = GetSavedStylePreset();
        return IsAdminEligible(effectiveRole) && style != 0 && (style is 1 or 2 or 4 || GetSavedDashboardLayout() == 1);
    }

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
        // 2026-12-05: replaced with the 3 "ARIM II" reference mockups the user approved (exact
        // page/card/accent hex from that design). A shared RoundRectangle/Shadow *instance* handed
        // to every CardBorder via DynamicResource crashed the app (each Border fights to become
        // that one object's Parent) — depth here is stroke-color-only, no shared shape/shadow object.
        var (pageBg, cardBg, cardStroke, surfaceAlt, headingFont, btnRadius, primaryLight, primaryDark, accentSoftLight, accentSoftDark, accentStrongLight, accentStrongDark) = styleIndex switch
        {
            // A · Healthcare Blue — saturated hospital blue surfaces, especially in dark mode.
            1 => (
                pageBg: Color.FromArgb(isDark ? "#071F43" : "#E6F2FF"),
                cardBg: Color.FromArgb(isDark ? "#0B3766" : "#F8FCFF"),
                cardStroke: Color.FromArgb(isDark ? "#1B5B91" : "#C8DDF3"),
                surfaceAlt: Color.FromArgb(isDark ? "#104878" : "#D9EBFC"),
                headingFont: "PlexSans",
                btnRadius: 16,
                primaryLight: "#137CC3",
                primaryDark: "#48C8FF",
                accentSoftLight: "#DDEEFF",
                accentSoftDark: "#12385F",
                accentStrongLight: "#0C548C",
                accentStrongDark: "#9BE2FF"
            ),
            // B · iOS-style Clean — restrained blue-gray surfaces and crisp white cards.
            2 => (
                pageBg: Color.FromArgb(isDark ? "#141C2E" : "#F1F5FC"),
                cardBg: Color.FromArgb(isDark ? "#202B40" : "#FFFFFF"),
                cardStroke: Color.FromArgb(isDark ? "#36445C" : "#E0E7F1"),
                surfaceAlt: Color.FromArgb(isDark ? "#263249" : "#E8EEF8"),
                headingFont: "PlexSans",
                btnRadius: 18,
                primaryLight: "#2563EB",
                primaryDark: "#83AFFF",
                accentSoftLight: "#E8F0FF",
                accentSoftDark: "#1C2C4A",
                accentStrongLight: "#1D4ED8",
                accentStrongDark: "#A8C4FF"
            ),
            // C · Soft Medical Bento — warm ivory plane, white cards, sage-green accent.
            3 => (
                pageBg: Color.FromArgb(isDark ? "#15140F" : "#F8F7F4"),
                cardBg: Color.FromArgb(isDark ? "#201F1A" : "#FFFFFF"),
                cardStroke: Color.FromArgb(isDark ? "#302E26" : "#ECE9E2"),
                surfaceAlt: Color.FromArgb(isDark ? "#262520" : "#F1EEE7"),
                headingFont: "SpectralSemibold",
                btnRadius: 18,
                primaryLight: "#2A7B6F",
                primaryDark: "#6FC9BB",
                accentSoftLight: "#E3F2EF",
                accentSoftDark: "#16302B",
                accentStrongLight: "#1F5A51",
                accentStrongDark: "#8FE0D1"
            ),
            // D · Medical Teal — mint/emerald clinical palette, per plans/UI_DESIGN_PROPOSAL_REFERENCE_3.md
            // (design/reference-3.png, third column). Admin-only preview preset (2026-12-08).
            4 => (
                pageBg: Color.FromArgb(isDark ? "#062F32" : "#E5F8F3"),
                cardBg: Color.FromArgb(isDark ? "#0B4547" : "#F8FFFD"),
                cardStroke: Color.FromArgb(isDark ? "#176566" : "#CDEDE5"),
                surfaceAlt: Color.FromArgb(isDark ? "#0E3D3D" : "#DFF3EE"),
                headingFont: "PlexSans",
                btnRadius: 16,
                primaryLight: "#009F8A",
                primaryDark: "#19D3B0",
                accentSoftLight: "#D9F5EF",
                accentSoftDark: "#0F3D3C",
                accentStrongLight: "#0B6B5E",
                accentStrongDark: "#6FEFD9"
            ),
            // 0 · Výchozí (současný vzhled 1:1 — žádný stín, radius 12, beze změny)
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
        // The three reference directions each get a distinct light/dark page wash.
        res["ThemePageBackground"] = styleIndex switch
        {
            1 => new LinearGradientBrush(
                new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(isDark ? "#05264A" : "#CFE5FF"), 0f),
                    new GradientStop(pageBg, 0.58f),
                    new GradientStop(Color.FromArgb(isDark ? "#0B2E54" : "#DDEEFF"), 1f)
                }, new Point(0, 0), new Point(1, 1)),
            2 => new LinearGradientBrush(
                new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(isDark ? "#10192A" : "#E9F0FA"), 0f),
                    new GradientStop(pageBg, 0.58f),
                    new GradientStop(Color.FromArgb(isDark ? "#121F33" : "#E6EDF8"), 1f)
                }, new Point(0, 0), new Point(1, 1)),
            4 => new LinearGradientBrush(
                new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(isDark ? "#052B2F" : "#C7F0E7"), 0f),
                    new GradientStop(pageBg, 0.58f),
                    new GradientStop(Color.FromArgb(isDark ? "#0B4144" : "#D7F3ED"), 1f)
                }, new Point(0, 0), new Point(1, 1)),
            _ => new SolidColorBrush(pageBg)
        };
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
            1 => "#D9EBFC",
            2 => "#E8EEF8",
            3 => "#F1EEE7",
            4 => "#DFF3EE",
            _ => "#EEF2F5"
        });
        res["SurfaceAltDark"] = Color.FromArgb(styleIndex switch
        {
            1 => "#104878",
            2 => "#263249",
            3 => "#262520",
            4 => "#0E3D3D",
            _ => "#232729"
        });

        // Entry/Editor/Picker/.../SearchBar fill: Transparent for the baseline style (unchanged
        // look for everyone), the style's own SurfaceAlt otherwise so inputs don't just show the
        // white/cream card behind them.
        res["ThemeInputBg"] = styleIndex == 0 ? Colors.Transparent : surfaceAlt;

        // Flat, already light/dark-resolved accent tokens (2026-12-05 bugfix) — Styles.xaml's Button/
        // SecondaryButton/PillButton/IconBadge previously read Primary/PrimaryDark/AccentSoft/AccentStrong
        // through "{AppThemeBinding Light={StaticResource Primary}, Dark={StaticResource PrimaryDark}}".
        // A StaticResource nested inside another markup extension's property is resolved ONCE, at Style-
        // parse time (app startup) — overwriting res["Primary"] etc. below every time the user switches
        // preset never reached those buttons, so every button/badge across the whole app stayed the
        // baseline teal forever ("jen podbarvení pár polí se mění" — user report 2026-12-05). Fixed by
        // computing the dark/light choice here (same pattern as ThemeCardBg above) and pointing those
        // Setters at a plain DynamicResource instead, which DOES re-evaluate live.
        res["ThemeAccent"] = Color.FromArgb(isDark ? primaryDark : primaryLight);
        res["ThemeAccentSoft"] = Color.FromArgb(isDark ? accentSoftDark : accentSoftLight);
        res["ThemeAccentStrong"] = Color.FromArgb(isDark ? accentStrongDark : accentStrongLight);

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
