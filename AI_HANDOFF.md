# AI Handoff

## Release 0.1.70 (176), 2026-12-15

Bundles the two items below (Robotická operativa end time / "proběhla" / report, Odpolední směny taken-on-Opicentrum display) plus 0.1.69's missing changelog entry. Commit `156251a` on `main` (also `design/unify-page-styles`), pushed to `pi` and `github`. Built in fresh worktree `C:\wt\r70`: APK 45,093,374 B (versionCode 176/versionName 0.1.70, 1,726 entries, `arm64-v8a` only, signer unchanged `6e753928…27c`), Windows zip 67,941,391 B (213 entries, baked `0.1.70.176`). Uploaded with `relay\ops\upload-release.ps1`; SHA-256 of `/download/android` and `/download/windows` (public endpoint) matched the local files; `/download/*/version` = 176 / 0.1.70.
- **Relay redeployed FIRST** (the new duty endpoints). `docker compose build` on the Pi hung: the `mcr.microsoft.com/dotnet/sdk:10.0` base image was no longer cached and the Pi pulled it at ~100 KB/s (192 MB layer). Deployed instead by publishing the relay locally from the clean worktree (`dotnet publish -p:UseAppHost=false`, portable, includes `runtimes/linux-arm64`), copying it to `~/relay-fast` on the Pi and building a thin image `FROM secureapprelay-secureapp-relay:pre-duty-report` + `COPY publish/ /app/`, tagged as the compose image, then `docker compose up -d --no-build`. **Rollback image: `secureapprelay-secureapp-relay:pre-duty-report`** (= the previous running relay). Verified: container recreated and up, `duty_slots` now has `held`/`ended_at`, `POST /duty/held` and `/duty/end` answer 400 on an empty body (404 on old code), no errors in the log. The next normal `docker compose build` on the Pi will have to pull the SDK image again (slow link) — plan for that or use the same thin-image route.
- **Not verified:** S9+ (adb stayed `unauthorized` — needs the phone unlocked and USB debugging re-authorised), and none of the new UI was exercised live on a manager device with real data.

## New: Robotická operativa — end time, "proběhla" marking, printed report (2026-12-15, user's own ask)

- User: the person whose name is on a robot day should be able to click when the operation ended; Admin/Modifier should be able to mark the days it really took place and print the marked ones as a table (day, specialty, first + last name) with a preview.
- **Relay (needs a relay redeploy — release the relay before/with the app, an old relay answers 404 and the new buttons just report "Akce se nezdařila")**: `duty_slots` got `held INTEGER` and `ended_at TEXT` ("HH:mm", local time as the client sent it; additive `ALTER TABLE`, safe to run twice). New `POST /duty/end` (`DutyEndRequest(Date, Time)`: the person confirmed on the day for today (server allows up to +1 day for clock/TZ slack), Admin/Modifier any day; empty time clears) and `POST /duty/held` (`DutyHeldRequest(Date, Held)`, manager-only). Both robot-calendar only and only on `confirmed` days (409 otherwise). `GET /duty/calendar` now carries `Held`/`EndedAt` per slot and, for Admin/Modifier on the robot calendar only, `FullNames` (list surname → paired member's formal "Jméno Příjmení"; unpaired/no formal name = absent, client falls back to the list name). Freeing a day (release or `SetDuty` with no person) clears both; `SetDuty` with another person clears only `ended_at` (it was the previous person's click) and keeps `held` (a name correction must not silently drop a day from the payroll report); `ImportDuty` carries both over by date with the same rule.
- **Client**: `DutySlot`/`DutyCalendar` gained the optional fields; `DutyCalendarService.SetEndAsync/SetHeldAsync`. Robot day rows (`DutyCalendarViewModel.ToItem`, parameter renamed `showSpecialty` → `isRobot`) get: "Skončila" (the confirmed person, today, nothing recorded yet → records the current time), "Čas konce"/"Změnit čas" (HH:mm prompt, empty clears; the person today, Admin/Modifier any past day), "Proběhla"/"✓ Proběhla" toggle (Admin/Modifier, confirmed days up to today). Recorded end shows as "Konec operativy: HH:mm" for everyone. Manager section has "Tisk proběhlých" → new `DutyReportPage`/`DutyReportViewModel` (registered in `MauiProgram`, route in `AppShell`): month navigation, an in-app table preview (Den / Obor / Jméno a příjmení + total) and "Vytisknout / uložit PDF", which `DutyReportPdf` (SkiaSharp `SKDocument.CreatePdf`, A4, repeated header, paginated, Czech glyph check) writes to the cache dir and opens with the system viewer — Windows/Android viewers provide the print preview and printing, so there is no print dialog of our own.
- User follow-up (same day): printing is for the PC version only, the preview should also work on phones — "Vytisknout / uložit PDF" and its hint line are now `IsVisible="{OnPlatform Default=False, WinUI=True}"` on `DutyReportPage`; the table preview and the "Tisk proběhlých" entry button stay on every platform (Android build not run, only Windows).
- Decisions to review: the end time is the click time (editable), not a picker up front; the printed table has exactly the three requested columns (the recorded end time is not printed — easy to add); "Obor" is the existing weekday specialty mapping (`DutyCalendarViewModel.Specialty`), so a marked weekend/holiday has an empty Obor.
- Verification: relay `dotnet build` 0 errors; Windows Debug build of Presentation 0 errors (only the 2 pre-existing SkiaSharp warnings). A throwaway harness (scratchpad, not committed) ran the real `RelayDatabase` against a temp SQLite file: invalid/foreign/unpaired/free/missing-day cases, end set/clear, held set, `SetDuty` same-vs-other person, freeing, `FullNames` for manager/non-manager/afternoon, double `Initialize()` — all as designed. The real `DutyReportPdf` produced a valid 2-page PDF (40 rows) with an embedded Segoe UI; I could not render it to an image here (no pdftoppm), so its visual layout is unchecked. **Not tested live in the app UI** (no manager device with data here). Not committed, not released.

## New: Odpolední směny shows an Opicentrum-assigned day as taken, not free (2026-12-13, user's own ask)

- User: "Nechci aby bylo volno k zapisu kdyz je nekdo zapsany na opicentru tak ho zobraz jako zapsaneho" — a day still `free` in the app's own calendar but already showing a name on odpoledky.php's "Sály a ARIM" column must not look claimable.
- Client-only, view-model-level fix in `DutyCalendarViewModel.ToItem` (`DutyCalendarViewModel.cs`): a free, unblocked day whose date has a non-blank entry in `_realAfternoon` (the existing 0.1.67 read-only Opicentrum fetch, already running on every device, not just Admin/Modifier) is now treated as `takenOnOpicentrum` — tone becomes `Taken`, status shows the real name instead of "volno k zápisu", and `CanClaim` is forced false. `CanEdit` (Admin/Modifier override via Set) is untouched.
- Deliberately done here rather than only relying on `SyncAfternoonWithOpicentrumAsync` (the 0.1.69 auto-fill/mirror): that one only writes a real name into the relay when it fuzzy-matches someone on the calendar's own roster, and only runs on Admin/Modifier devices after a relay push — so a name that matches nobody in the app, or a day on a device waiting for that push, would otherwise still show "volno k zápisu". This view-model check covers both gaps immediately on every device, since it reads the same already-fetched `_realAfternoon` data the "Opicentrum: X" hint line already used.
- Build: Windows Debug, `dotnet build src/SecureApp.Presentation/SecureApp.Presentation.csproj -f net10.0-windows10.0.19041.0` — 0 errors (only the 2 pre-existing SkiaSharp warnings). Not committed, not released — batching per usual; ship on request.

## Release 0.1.69 (175), 2026-12-13

Bundles the three items below (Opicentrum duty sync, Positions board cell shrink, Settings color-picker collapse). Client-only — no relay code touched, no relay redeploy. Commit `fff033e` on `main` (also branch `design/unify-page-styles`), pushed to `pi` and `github`. Built in fresh worktree `C:\wt\r69`: APK 45,048,318 B (versionCode 175/versionName 0.1.69, signer unchanged `6e75392845b5a2916b906cae647b5e053867a42fb6ff4f494329ebf20341b27c`, `native-code: 'arm64-v8a'` only), Windows zip 67,892,753 B (213 entries, baked version `0.1.69.175` confirmed in the resizetizer manifest). Uploaded via `relay\ops\upload-release.ps1`; SHA-256 round-tripped both files against `/download/android` and `/download/windows` — both matched. **S9+ verified live:** `adb install -r` of the signed Release APK — Play Protect `VERIFY ... ALLOW`, `versionCode=175`/`versionName=0.1.69` on-device, `firstInstallTime` unchanged (no vault wipe), app launched via monkey and stayed running (pid alive after 4s). Next code: 176.

## New: Positions board day cells shrunk further (2026-12-13, user's own ask)

- User: "v rozpisu opicentra v apce ještě zmenši ty buňky aby byly max velké jako nejdelší jméno", clarified via `AskUserQuestion` to mean the "Pozice" board's day cells (`OpicentrumBoardPage` → `PositionsBoardView`/`PositionsLayout`).
- `PositionsLayout.MinColWidth` (`PositionsBoardView.cs`) lowered from 56 to 32. The day column was already sized from actual cell content (`colWidth = widest content + insets`, a 2026-12-02 fix per the code's own comment), but the 56 floor still padded a column of short names/codes out wider than the content needed; 32 only guards against a literally-empty column, not short content.
- Not addressed yet: the user also asked (same message thread) about the pinned name column and the separate Volno board's fixed-width codes — out of scope for this pass per the clarification, which named only the Pozice day cells.
- Build: Windows Debug, 0 errors.

## New: "Barvy typů rozpisu" moved off the main Settings tab onto its own page (2026-12-13, user's own ask)

- User: "v nastavení vzhledu ... schovej [barvy typů rozpisu] pod tlačítko s rozbalením nového okna s nastavením barev typů rozpisu ... obecně toto nastavení zeštíhli" — the inline per-`AssignmentType` color list (swatch + label + hex entry + reset, one row per type: Práce, Dovolená, ...) made the Vzhled tab long; moved it behind a single "Upravit" button that opens a new page.
- New `AssignmentColorsViewModel`/`AssignmentColorsPage` (registered transient in `MauiProgram.cs`, routed in `AppShell.xaml.cs`), reusing the existing `AssignmentColorSettingItem` row (hex-entry-applies-immediately, reset) verbatim — moved out of the deleted `SettingsViewModel.WorkplaceColors.cs` into the new `AssignmentColorsViewModel.cs`, same pattern as `OpicentrumStaffingPage`'s own button-opens-a-page precedent (`OpicentrumBoardPage.OnStaffingClicked`). `SettingsPage.xaml`'s card is now just the heading + one-line description + the button; `SettingsViewModel` no longer owns `WorkplaceColorItems`.
- **Not done — needs the user to confirm what to swap:** the message also said "prohaž kolonky" (swap the fields/columns) but didn't say which two; the per-row layout (swatch, label, hex entry, reset button) was carried over unchanged onto the new page. Ask before touching this.
- Build: Windows Debug, 0 errors.

## New: Odpolední směny auto-filled from Opicentrum, bidirectionally (2026-12-13, user's own ask)

- User's ask ("přepis v apce odpolední směny na ty co jsou na opicentru a umožni uživatelům změnu"), clarified via `AskUserQuestion` + one follow-up chat message: (1) auto-fill only days still **free** in the app's own "Odpolední směny" calendar (never overwrite an existing claim/assignment) with whoever odpoledky.php's "Sály a ARIM 13-19 h" column shows — "ale jen pokud je tam volno" confirmed this means the app's own slot state, not Opicentrum's; (2) who can subsequently change it stays exactly as today — anyone can still only claim/change a day that is itself free in the app ("zatím se mohou zapsat jen na volné dny"), no new permission was added; (3) **bidirectional** — a day confirmed in the app (whether auto-filled from Opicentrum or claimed/set normally) is pushed back out to odpoledky.php too.
- This is the next step after 0.1.67's read-only `OpicentrumRealText` comparison (`DutyCalendarViewModel.LoadRealAfternoonAsync`) — that display is untouched; this adds an actual write in both directions, only on Admin/Modifier devices (same gate as the existing Robotická operativa→Opicentrum mirror), since `duty/set` is manager-only on the relay and the Opicentrum write needs that device's own Opicentrum edit rights.
- `IOpicentrumSyncService`: new `AssignSalyArimAfternoonAsync(date, personName)` — same write mechanism as the existing `AssignRoboticOperativaAsync` (the "Roboti bonus" column), just column 0 instead of column 2. In `OpicentrumSyncService.cs`, `FindRoboticOperativaCell` was generalized into `FindOdpoledkyCell(html, date, columnIndex)` and both `Assign*Async` methods now share one `AssignOdpoledkyAsync(date, personName, columnIndex, ct)` — same fuzzy `OpicentrumParsing.NamesMatch`, same add-only/best-effort contract (no clear/cancel path either direction), same current-month-only gap.
- `DutyCalendarService.SyncAfternoonWithOpicentrumAsync()` (new, called from `OnRelayChanged` alongside the existing robot mirror, Admin/Modifier devices only):
  1. Fetches the Afternoon calendar + the current month's Opicentrum Sály a ARIM text. For every slot with `kind=open, state=free`, fuzzy-matches the Opicentrum name against the calendar's own roster (`People`, only visible to Admin/Modifier) and, on a match, writes it in via the already-existing `SetAsync` (confirmed immediately, same as any other Admin/Modifier edit — no separate approval path needed or added).
  2. Diffs the Afternoon calendar's confirmed slots against this device's previous cached copy (same diff pattern as the robot mirror) and pushes every newly-confirmed name to `AssignSalyArimAfternoonAsync`, skipping dates it just auto-filled in step 1 (pointless round-trip, not wrong, just wasteful).
- Not a new permission model: a regular member still can only claim a day that is free in the app; once Opicentrum fills it (or anyone claims/Admin sets it), only Admin/Modifier can change it via the existing "CanEdit" affordance — same rule the robot calendar already has, just now also reachable via Opicentrum-sourced data.
- Build: Windows Debug, `dotnet build src/SecureApp.Presentation/SecureApp.Presentation.csproj -f net10.0-windows10.0.19041.0 -c Debug --no-restore` — 0 errors (only the 2 pre-existing SkiaSharp obsolete-overload warnings). **Not run live** — this would need a real Admin/Modifier device with Opicentrum edit rights to see an actual write happen; per the 2026-12-10 finding this test device has `NoEditAccess` on odpoledky.php, so even a live run here would only exercise the no-op/logged-failure path, not a real round trip. Released as part of 0.1.69/175 below.
- Open for ChatGPT/user: same real-world gap as the robot mirror — this account currently has no edit rights on odpoledky.php at all, so the Opicentrum-write half of this (both the auto-fill-then-mirror-back and the plain mirror-back) will return `NoEditAccess` until that's resolved on a device that does have rights. The Opicentrum→app auto-fill half does NOT depend on that (it only needs `FetchSalyArimAfternoonAsync`, already read-only and already verified working in 0.1.67) and should work today.

## Release 0.1.68 (174), 2026-12-11

- Released on the user's "vydej": commit `02e09cc` on `main` (also branch `design/unify-page-styles`), pushed to `pi` and `github`. Client-only, no relay redeploy.
- APK 45,040,126 B (1,726 entries, arm64 only, signer unchanged `6e753928…27c`, versionCode 174); Windows zip 67,887,191 B (213 entries, baked `0.1.68.174`). Both built in a clean worktree `C:\wt\r68`; SHA-256 round-trip against `/download/android` and `/download/windows` matched; `/download/*/version` = 174 / 0.1.68.
- Not verified: phone install (S9+ Play Protect check not run), visual result on a device. Next code: 175.

## Unified page styles (2026-12-11, shipped in 0.1.68)

User asked (via Claude -> `codex exec` bridge to ChatGPT): one style system for all pages, consistent headings/weights, Redakce documents follow the style, style switching never crashes. Page-by-page audit of all views:

- Field captions / section labels using ad hoc `FontAttributes="Bold"` or per-page `FontSize` overrides now use `SectionHeader` / `PageTitle`: AddAssignment, NotificationDetail, HomeAi, AddContact, ProfileLogin, ChatList, NewConversation, Library, NoticeEdit, SettingsPage (account, Vzhled, Design & Layout, invite captions), NotificationsPage ("Stav mého sálu", "Pracovní zkratky").
- `DutyCalendarPage` month label 17 -> 11 to match `WorkplacePage` navigator.
- Redakce follows the Admin style (user decision "Ano, mají sledovat styl"): `CmsDocumentView.cs` headings/list markers/chips use `SetDynamicResource` on `ThemeAccent*`; `CmsEditorPage.xaml.cs` injects `--acc/--soft` from `ThemeAccent/ThemeAccentSoft` into the editor HTML. Callout (warn/info) colours stay semantic/invariant.
- Deliberately left alone: table column headers (Opicentrum), switch-row labels, expand/collapse disclosure labels, severity/semantic colours, chat typography.
- Build: Windows Debug 0 errors (only the 2 old SkiaSharp CS0618 warnings); app launches and stays responsive. Visual result not eyeballed on a device.
- Style-switch stress test (Windows Debug, live UI Automation as Admin): cycled Výchozí/A/B/C/D nine times in Settings -> Vzhled, then visited every tab (Nástěnka, Chaty, Soubory, Kontakty, Redakce, Logbook, Nastavení) under D; no crash or hang, preset restored to Výchozí. No Redakce document was opened during this test.
- Remaining audit: every XAML view, the Redakce controls and AppShell were reviewed; nothing else needed changes.
- ChatGPT/Codex review of the diff (2026-12-11, via `codex exec`): no blocking bug. Notes: (1) the editor reads the accent once when the page opens, so a style switched while the editor is open applies on next open (style is only switchable in Settings, so accepted); `</head>` injection is fine because `cms-editor.html` is our own file; (2) do NOT add a token for switch-row labels or disclosure toggles; (3) worth eyeballing `DutyCalendarPage` month label (17 -> 11, matched to `WorkplacePage`) at narrow width / larger font, and dense forms where `SectionHeader` replaced plain Bold. Active chip text stays fixed white/dark; check contrast across palettes on device.
- Open for ChatGPT: review whether switch-row labels and disclosure toggles should also get a shared style token.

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
- Released as 0.1.65 (171), commit `052f1c1` on `main`, pushed to `pi` and `github`; downloads verified by SHA-256. Phone appearance not yet verified.


## Implementation spec A/B prepared (2026-12-08)
- Added plans/UI_DESIGN_PROPOSALS_HEALTHCARE_BLUE_IOS_CLEAN.md with implementation-ready, distinct A Healthcare Blue and B iOS Clean dashboard compositions, preserving existing bindings/actions and protecting Classic, C and D.
- This session prepared design/spec only; source implementation and build remain pending Claude Code.
- Git status could not be checked because the git executable is unavailable in this environment.

## Claude review of the A/B spec (2026-12-08)
- Spec is implementable and keeps preset 0, C, D and non-Admins safe. Nothing implemented, built or committed yet.
- Open, needs user decision: A as 2×2 grid follows the SVG mockup, but `design/reference-3.png` shows four tiles in one row for A, B and D.
- No data exists for the "ARO · Nemocnice" subtitle (spec calls it existing), for Systém/Rozpis counts, or for a room photo (`Resources/Images` has only `opicentrum_aro.jpg`). Fallbacks: current subtitle, `UnreadCount`/`TodayCount`, bed icon.
- B room status must stay a `MyRoomStatusRows` list (more than one room possible; tapping a row opens the picker).
- B header without settings is fine (Nastavení is a bottom tab); its bell duplicates the Oznámení tile. B segmented filters need a per-variant style on the shared chip row.
- For Codex: git is at `C:\Program Files\Microsoft Visual Studio\2022\Community\Common7\IDE\CommonExtensions\Microsoft\TeamFoundation\Team Explorer\Git\cmd\git.exe`. Consider copying the SVG mockup into `design/`.

## Fixed: visual preset did not actually reach most pages (2026-12-09)

- User's own report: switching the Admin style preset (A/B/C/D) only visibly changed the Nástěnka/Kokpit dashboard; every other page (Chat, Kontakty, Knihovna, Logbook, Nastavení, Redakce, the bottom tab bar…) stayed in the original teal look.
- **Root cause found**: `{AppThemeBinding Light={StaticResource X}, Dark={StaticResource Y}}` — a `StaticResource` nested inside `AppThemeBinding` resolves once at XAML-parse time and never re-evaluates, even though `UiDesignSystem.Apply()` overwrites `app.Resources["Primary"]`/`AccentSoft`/`AccentStrong`/`SurfaceAlt`/etc. at runtime. Only a handful of controls (the `Chip`, `Button`/`PillButton`/`IconBadge` styles, and the Admin Cockpit dashboard itself) had already been migrated to the live-updating `Theme*` `DynamicResource` tokens in earlier sessions (2026-12-05/08) — everywhere else still used the frozen pattern, which is why pages "each looked different" after a preset switch.
- **Fix**: mechanically replaced all 90+ occurrences of the frozen `AppThemeBinding`+`StaticResource` pattern (for `Primary`/`PrimaryDark`, `AccentSoft`/`AccentSoftDark`, `AccentStrong`/`AccentStrongDark`, `SurfaceAlt`/`SurfaceAltDark`) across every View/Control XAML file, plus the shared `Styles.xaml` `Page`/`Button`/`Slider`/`Switch`/`ProgressBar` styles, with the already-live `ThemeAccent`/`ThemeAccentSoft`/`ThemeAccentStrong`/`ThemeSurfaceAlt` `DynamicResource` tokens. Also fixed the bottom tab bar and `NavigationPage`/`TabbedPage` bar text color, which used a separate frozen `{StaticResource Magenta}` (never touched by `Apply()` at all) instead of the live accent token — this was likely the most visible inconsistency since the tab bar is on screen everywhere.
- One style file (`UiDesignSystem.cs` writing `app.Resources` + `Styles.xaml`'s implicit styles) now really does drive every window; no page has its own separate/duplicated color definitions left (verified: no remaining `StaticResource` references to `Primary`, `PrimaryDark`, `AccentSoft(Dark)`, `AccentStrong(Dark)`, `SurfaceAlt(Dark)`, or `Magenta` anywhere in the XAML).
- **Verified**: Windows Debug build, 0 errors (only the 2 pre-existing SkiaSharp obsolete-overload warnings). **Visual check still pending** — this environment's screen capture is blocked (see `windows-ui-automation-technique` note), so the user needs to eyeball a preset switch across a few non-dashboard pages (e.g. Kontakty, Nastavení, the tab bar) themselves before this is released.
- Not committed yet, not released. A/B Cockpit dashboard implementation (spec above) is still separately pending.

## Fixed: app froze on every style switch (2026-12-09)

- User's own report: appka zamrzá při změně stylu.
- **Root cause**: `OnAdminStylePresetIndexChanged` (`SettingsViewModel.Community.cs`) called `App.ReloadShellToSettings()` after every single preset pick — this tears down `window.Page` and constructs a brand-new `AppShell()` (re-resolving every tab's DI graph) on every Picker change. It existed only as a workaround for the frozen-`StaticResource` bug fixed earlier this session ("StaticResource-bound tabs only pick up the new tokens via a full Shell rebuild" — see the entry above). Now that every color token is `DynamicResource`, the rebuild is both unnecessary and the actual freeze.
- **Fix**: removed that call from the style-preset setter. `App.ReloadShellToSettings()` itself is kept (now doc'd as a manual-only fallback) since Settings' existing "↻ Obnovit rozhraní" button still calls it through `ReloadShellForUiDesignCommand` — untouched, still available if ever needed.
- **Verified live** (Windows Debug, UI Automation, this session): launched the built exe, opened Nastavení → Vzhled, switched Vizuální styl to "A · Healthcare Blue" — `Select()` returned in 157 ms, and `Process.Responding` stayed `True` for the following 7.5s (polled every 500 ms). Switched tabs to Kontakty right after (127 ms, still responding) to confirm navigation wasn't secretly hung either. Reset the preset back to "Výchozí (aktuální)" and closed the test instance afterward.
- Build: Windows Debug, 0 errors (same 2 pre-existing SkiaSharp warnings).
- Not committed yet.

## Found + fixed: the 2026-12-09 DynamicResource fix also broke "Barva aplikace"

- `AccentPalette.cs` is a pre-existing, non-Admin, per-device custom accent colour picker (6 presets: Tyrkysová/Modrá/Zelená/Fialová/Vínová/Grafit, Settings → Vzhled aplikace). It only wrote `res["Primary"]`/`AccentStrong`/`Tertiary` (+Dark variants) — once every page moved onto `ThemeAccent`/`ThemeAccentStrong` instead of those raw keys (the fix above), this picker silently stopped doing anything.
- Fixed: `AccentPalette.Apply` now also computes the current light/dark pick and writes `res["ThemeAccent"]`/`ThemeAccentStrong"` directly (same isDark pattern as `UiDesignSystem.Apply`). Since `UiDesignSystem.Apply()` already calls `AccentPalette.ApplySaved()` last, a saved custom colour still wins over whatever the active style/palette set — same order as before, now actually live instead of "takes effect after restart" (that old limitation is gone as a side effect).
- `AccentSoft`/`ThemeAccentSoft` (tint backgrounds) were never, and still aren't, touched by this picker — pre-existing scope limit, not a new one.

## New: per-style accent-colour palettes (2026-12-09, user's own ask)

- User's own ask: style (layout: A/B/C/D) and colour should be independently switchable — "bude designový styl a palety barev". User explicitly chose **custom palette sets per style**, not just reusing the existing generic "Barva aplikace" picker across all 4 styles.
- `UiDesignSystem.cs`: added `StylePalettes` — 3 named accent-colour variants per style (A/B/C/D), each keeping that style's original accent as entry 0 (so picking palette 0 reproduces the exact pre-existing look). The style switch no longer carries its own accent fields — surfaces (page/card/stroke/font/radius) stay keyed by style only; accent (Primary/AccentSoft/AccentStrong, light+dark) is now looked up from `(styleIndex, paletteIndex)`. Style 0 (Výchozí) still has no palette — single fixed teal accent, untouched.
  - A · Healthcare Blue: Klinická modrá (default) / Námořní indigo / Nebeská tyrkys
  - B · iOS-style Clean: iOS modrá (default) / Mátová / Levandulová
  - C · Soft Medical Bento: Šalvějová (default) / Terakota / Pšeničná hořčice
  - D · Medical Teal: Klasická teal (default) / Smaragdová / Hlubinná tyrkys
- New preference `admin_ui_style_palette`; switching style resets it to 0 (a palette index that made sense for the old style may not for the new one). `SettingsViewModel.Community.cs`: new `AdminStylePaletteIndex`/`AdminStylePaletteChoices`/`HasAdminStylePalette`; `SettingsPage.xaml` adds a "Paleta barev" label+Picker right under "Vizuální styl", hidden (`HasAdminStylePalette`) for style 0.
- I picked the actual hex values myself (not yet reviewed by ChatGPT per the usual spec/review split) — reasoned colour-design, no pixel-level visual check possible in this environment. **Needs an eyeball pass per style** before this ships.
- **Verified live** (Windows Debug, UI Automation): switched style to A → "Paleta barev" picker appeared with its 3 correct names; selected "Námořní indigo" — applied in 99 ms, `Process.Responding` stayed `True` for 4s after, status text "Paleta barev použita." confirmed. Reset to "Výchozí" and closed the test instance.
- Build: Windows Debug, 0 errors (same 2 pre-existing SkiaSharp warnings).
- Not committed yet. A/B Cockpit dashboard composition (separate spec, `plans/UI_DESIGN_PROPOSALS_HEALTHCARE_BLUE_IOS_CLEAN.md`) is still not started.

## New: Robotická operativa → Opicentrum "Roboti bonus" mirror (2026-12-10, user's own ask)

- User's ask: confirmed days in the app's own "Robotická operativa" duty calendar (`DutyCalendarService`, calendar id "robot" — a SecureApp-only self-signup feature) should also show up on the real hospital schedule, and the auto-regenerated local xlsx (already existing, unrelated to this).
- Reverse-engineered live from the user's own browser session (screenshots in chat, not a spec document): `odpoledky.php?akce=ukazodpoledky` — a phpRS page, table of Date × 3 columns (Sály a ARIM 13-19 h | Laloky a cévy | **Roboti bonus** = Robotická operativa). Two write actions per cell: `akce=obsaditodpoledku&idsluzby=N` (self-claims for whichever account is logged in — never used by this feature, would silently write the WRONG person) and `akce=priraditodpoledku&idsluzby=N&idslouzici=P` (assigns a specific person P — only available to an account with edit rights there, rendered as a candidate-picker table embedded directly in that cell's HTML, no separate AJAX call).
- New: `IOpicentrumSyncService.AssignRoboticOperativaAsync(date, personName)` + `OpicentrumAfternoonAssignResult`/`OpicentrumAfternoonAssignStatus` (`Domain.ValueObjects`). Implementation in `OpicentrumSyncService.cs`: isolates the date's row (its `<b>dd.MM.yyyy</b>` label to the next one, not a document-wide `<tr>` regex), reads the 3rd cell's `idsluzby` + any embedded candidates, fuzzy-matches `personName` (`OpicentrumParsing.NamesMatch`), writes via `priraditodpoledku` only, verifies by re-reading. Add-only (**no release/cancel** — user's own scope call: "To zatím necháme, stačí jen přidávat"). Current month only; a date outside it returns `DateNotFound` rather than guessing an unconfirmed month/year URL parameter.
- Wired into `DutyCalendarService.OnRelayChanged` (same hook the xlsx auto-refresh already uses): on every relay "duty-changed" push to an Admin/Modifier device, diffs the freshly-fetched robot calendar against this device's previous cached copy and mirrors any newly-confirmed day. Best-effort/silent by design (user's own words: "nemusíš vědět, jen se to buď propíše nebo ne") — failures only go to `AppLog.Warning`, never surfaced to the signing-up member.
- **Real finding from live (read-only) verification**: this device's configured Opicentrum account has **no edit rights on odpoledky.php** — `AssignRoboticOperativaAsync` will return `NoEditAccess` for every call right now (candidate list came back empty for a real, free, far-future day). The write path itself is untested against a real success case (deliberately — a live write test has a real person's schedule as its side effect, and there is no release/undo path yet, so I did not attempt one). **For Codex/ChatGPT and the user**: either this device needs a different Opicentrum login with those rights configured, or confirm this account genuinely can't do it and the feature stays a documented no-op until it can.
- Build: Windows Debug, 0 errors (same 2 pre-existing SkiaSharp warnings). Not committed yet.
- Open gaps, all deliberate/documented, not oversights: no release/cancel of an already-written day; only the current calendar month is handled; the exact HTML shape of the embedded candidate-picker table was inferred from one screenshot and verified only as "empty for this account" — never actually seen populated, so its parsing (`akce=priraditodpoledku&idsluzby=\d+&idslouzici=(\d+)"[^>]*>([^<]*)<` in `FindRoboticOperativaCell`) should be treated as unverified until tested against an account that does have edit rights there.
- **Released as 0.1.66 (172) on the user's "Ne vydej", 2026-12-10** (commit `fe4e051`), bundled with the whole accumulated style/palette batch above (0.1.65→0.1.66 diff = DynamicResource fix, freeze fix, AccentPalette fix, per-style palettes, + this Opicentrum mirror). Built in fresh worktree `C:\wt\r66` (removed after): APK 45,023,742 B (versionCode 172/versionName 0.1.66, signer unchanged `6e75392845b5a2916b906cae647b5e053867a42fb6ff4f494329ebf20341b27c`, `native-code: 'arm64-v8a'` only), Windows zip 67,866,010 B (213 entries, baked version `0.1.66.172` confirmed in the resizetizer manifest). Client-only, no relay redeploy. SHA-256 round-tripped both files against `/download/android` and `/download/windows` — both matched; `/download/*/version` confirm VersionCode 172 / VersionName "0.1.66". Pushed to `pi` and `github`.

## New: Opicentrum "Sály a ARIM" real afternoon duty shown in-app (2026-12-10, user's own ask)

- Follow-up to the heading-consistency pass and the 0.1.66 robot→Opicentrum mirror. User noticed headings still differed per page/style, then separately asked "odpolední služby se taky nepropisují do apky" — clarified via AskUserQuestion to mean the OPPOSITE direction of the 0.1.66 mirror: real odpoledky.php data should be read INTO the app, specifically the "Sály a ARIM 13-19 h" column (the real-world counterpart to the app's own self-signup "Odpolední směny" calendar), displayed next to each day for comparison, read-only.
- Heading fix: `AnnouncementPage.xaml`'s `TitleLabel` and `NotificationsPage.xaml`'s Cockpit-layout "Nástěnka" label now use `{StaticResource PageTitle}` instead of hardcoded `FontSize`/`FontAttributes` — found by forking a full audit of every Views XAML file. The Cockpit "Nástěnka" one was the clearest case: same word, same page, styled differently than the Classic layout's own heading right above it. Left alone on purpose: `OpicentrumBoardPage`'s title-bar label (native title view, not a page heading) and `LibraryPage`'s missing heading (deliberately removed 2026-10-02 as redundant with the tab menu — not a bug).
- New: `IOpicentrumSyncService.FetchSalyArimAfternoonAsync(month)` — read-only, one login, parses odpoledky.php's whole month at once for column 1 (vs. `AssignRoboticOperativaAsync`'s column 3), current month only (same URL-parameter gap). `DutyCalendarViewModel.LoadRealAfternoonAsync` calls it only for the afternoon calendar (`CalendarId == Afternoon`), only when viewing the current month, best-effort/silent on failure; `DutyDayItem.OpicentrumRealText` ("Opicentrum: {name/VOLNÁ/BLOKOVANÁ}") renders under each day's status in `DutyCalendarPage.xaml` when non-empty.
- **Verified live** (Windows Debug, UI Automation): opened Odpolední směny for December 2026 — every day showed its real Opicentrum counterpart correctly (e.g. app's own "Faltusová" on 1.12 next to the real "Opicentrum: Elina Batková"; weekends correctly "Opicentrum: BLOKOVANÁ"; untaken future days "Opicentrum: VOLNÁ"). Confirms the read-only fetch, row-isolation parsing, and column-1 extraction all work end-to-end against the live site.
- **Released as 0.1.67 (173) on the user's "Vydej", 2026-12-10** (commit `dac7871`). Built in fresh worktree `C:\wt\r67` (removed after): APK 45,027,838 B (versionCode 173/versionName 0.1.67, signer unchanged `6e75392845b5a2916b906cae647b5e053867a42fb6ff4f494329ebf20341b27c`, `native-code: 'arm64-v8a'` only), Windows zip 67,871,127 B (213 entries, baked version `0.1.67.173` confirmed in the resizetizer manifest). Client-only, no relay redeploy. SHA-256 round-tripped both files against `/download/android` and `/download/windows` — both matched; `/download/*/version` confirm VersionCode 173 / VersionName "0.1.67". Pushed to `pi` and `github`. Next code: 174.

