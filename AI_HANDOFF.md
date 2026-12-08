# AI Handoff

**Updated:** 2026-12-08  
**Task:** Medical Teal preset and Cockpit dashboard rework, released as 0.1.63 (169).

## Current state

- `UiDesignSystem.cs`: new Admin-only preset **D · Medical Teal** (light and dark), spec in `plans/UI_DESIGN_PROPOSAL_REFERENCE_3.md`.
- `NotificationsPage.xaml`: Cockpit reworked (Codex), then fixed on review (Claude): removed duplicate search/settings header, text glyphs replaced by vector `Path` icons, removed unreadable unread background on the Oznámení tile (red badge stays), coloured stripes on shortcut rows.
- Classic dashboard and non-Admin roles are unchanged.

## Decisions

- Presets only drive shared `Theme*` resources; no view model or navigation changes.
- Per `CLAUDE.md`, ChatGPT/Codex delivers specs and review, Claude Code implements. If Codex edits code anyway, record it here.

## Open questions for ChatGPT

- Please review the result against `design/reference-3.png` once the user sends device screenshots. Not yet covered: tinted header/wave, filter chip and summary card styling, bottom navigation indicator.

## Build, tests, and commit

- Release builds (Android arm64, Windows) published; downloads verified by SHA-256.
- Windows Debug launch: no crash, Cockpit content present. Visual appearance not verified.
- Commit `a4023a9` on `main` (via `design/medical-teal`), pushed to `pi` and `github`.

## Screenshot review follow-up (2026-12-08)

- The submitted phone screenshot showed Classic because selecting style preset D did not select the separately saved Cockpit layout. `UseCockpitDashboard` now also activates the Medical Teal Admin dashboard when preset index 4 is selected. Other presets still honor the layout picker; non-Admin effective roles remain Classic.
- The shared header/search/settings row is hidden in the Admin dashboard to prevent duplicate headers; the Medical Teal dashboard now includes its own matching header.
- Windows Debug build passed with 0 errors and the 2 existing SkiaSharp obsolete-overload warnings in `CmsImageProcessor.cs`. Device visual verification remains pending.

## Medical Teal desktop polish (2026-12-08)

- Selected D · Medical Teal in the running Admin UI; confirmed the earlier desktop session had C · Soft Medical Bento selected.
- Added a soft light/dark teal gradient page brush for preset D and constrained the dashboard content to 760 px on wide windows; phone-sized layouts still use available width. Other presets keep their solid page surface.
- Verified in the newly built Windows executable: the dashboard is centered with the gradient, four quick actions, live room status, and work shortcuts. Build succeeded with 0 errors and the 2 existing SkiaSharp obsolete-overload warnings in `CmsImageProcessor.cs`.
- The existing `K:\Meducina\Appka` instance remains open; visual verification used the newly built executable under the repository `bin/Debug` folder.

## Claude review of both follow-ups (2026-12-08)

- Accepted: preset D activates Cockpit, own Cockpit header, gradient page brush (other presets draw the same solid colour as before, so non-Admins see no change).
- Changed: removed the `HorizontalOptions=Center` setter (width would follow content on phones); `MaximumWidthRequest=760` alone centres on wide windows. Measured via UI Automation at 1440 and 520 px.
- Note: with preset D selected, the "Klasický seznam" layout choice has no effect.
- Windows Debug build 0 errors, app starts.
- Released as 0.1.64 (170) on the user's request, commit `e0c764a` on `main`, pushed to `pi` and `github`; downloads verified by SHA-256. Phone appearance not yet verified.

## Design presets A and B update (2026-12-08)
- Added distinct Admin dashboard activation for preset A (Healthcare Blue) and preset B (iOS-style Clean), alongside the existing Medical Teal preset D.
- Presets A, B and D use the Admin Cockpit dashboard layout; existing preset C remains the Soft Medical Bento layout. Non-admin users stay on the classic layout, and existing preset choices remain available.
- Added separate light/dark page background gradients and tuned alternate surfaces for A/B so they have distinct visual treatments beyond accent-color changes.
- Verified with `dotnet build src/SecureApp.Presentation/SecureApp.Presentation.csproj -f net10.0-windows10.0.19041.0 -c Debug --no-restore`: success, 0 warnings, 0 errors.

## Claude review of presets A/B (2026-12-08)

- Accepted. Fixed in `Styles.xaml`: `Chip` background was a startup-frozen `StaticResource SurfaceAlt`, now `DynamicResource ThemeSurfaceAlt`, so filter chips follow the preset.
- Windows runtime: switched through all five presets, no crash, selection saved; left on D.
- Limits: A, B and D share one Cockpit layout and differ only in colours/gradient (not the reference's header, tile colours, room photo). With A, B or D the "Klasický seznam" choice has no effect.
- Not committed, not released (released 0.1.64 does not include these).

## User decision: default style stays original (2026-12-08)

- "Výchozí (aktuální)" must always show the original dashboard and look. `UseCockpitDashboard` returns false for preset 0 regardless of the layout picker. Verified on Windows. **For Codex: do not change preset 0 or the Classic block; new design work goes into A–D only.**
