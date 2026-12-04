# UI & Functional Design — Admin-Only Preview System (Handoff pro Claude)

**Date:** 2026-12-04
**Status:** IN PROGRESS (Admin-only engine + switchers + Windows build verified; Android build & remaining functional/UI polish ready for Claude)
**Base commit:** `7487fbe` (`0.1.56 (162): Profily - Lekari: sloupce L1-L4 pro rychle nastaveni gradu`)
**Design spec:** `plans/UI_DESIGN_PROPOSAL_2026-12-04.md`
**Nový AGY návrh (výrazně odlišné palety, tvary karet, `Shell` + 3 layouty):** `plans/UI_DESIGN_PROPOSAL_AGY_2026-12-04.md`

---

## 1. Záloha (Backup & Rollback)

Před začátkem UI úprav existovaly v working tree rozpracované změny v jiných částech aplikace (`relay/SecureApp.Relay/Program.cs`, `HttpSharedLibraryService.cs`, `NotificationsViewModel.RoomStatus.cs`, `OpicentrumBoardViewModel.cs`, `OpicentrumStaffingViewModel.cs`, `SettingsViewModel.cs`, `OpicentrumStaffingPage.xaml`, `plans/ACCOUNTS_MULTIDEVICE_PLAN.md`).

Vše bylo zálohováno tak, aby se nic z původních rozpracovaných změn neztratilo:
- **`plans/backups/pre-ui-redesign-2026-12-04.patch`** — kompletní `git diff` před jakýmkoli zásahem do UI.
- **`plans/backups/wip-2026-12-04/`** — přímé kopie všech 7 původně rozpracovaných souborů PLUS kopií všech 9 UI/VM/App souborů před jejich úpravou (`Colors.xaml`, `Styles.xaml`, `App.xaml.cs`, `AppShell.xaml.cs`, `NotificationsPage.xaml`, `NotificationsPage.xaml.cs`, `NotificationsViewModel.cs`, `SettingsPage.xaml`, `SettingsViewModel.Community.cs`).

**Pokud by bylo nutné vrátit jen UI úpravy beze ztráty předchozí WIP práce:**
Zkopíruj soubory z `plans/backups/wip-2026-12-04/src/SecureApp.Presentation/...` zpět na jejich místa a smaž `src/SecureApp.Presentation/Infrastructure/UiDesignSystem.cs`.

---

## 2. Co je již hotové (Admin-only)

### Pravidlo viditelnosti: Striktně jen pro Admina
- Veškeré nové styly, hustoty i layouty jsou hlídané přes `effectiveRole == Role.Admin` (respektuje `RolePreviewService`).
- Pro běžné role (`Modifier`, `Redaktor`, `Viewer`) i pro Admina přepnutého přes *Náhled jako role* do nižší role vrací `UiDesignSystem.Apply(effectiveRole)` výchozí hodnoty (`Preset 0`, `Density 0`, `Classic` Nástěnka, klasické záložky Nastavení), které odpovídají původnímu vzhledu 1:1.

### Nové a upravené soubory
1. **`src/SecureApp.Presentation/Infrastructure/UiDesignSystem.cs`** *(nový soubor)*
   - Definuje presety:
     - `StylePresetChoices`: `Výchozí (aktuální)` (0), `A · Klinický papír` (1), `B · Taktický kokpit` (2), `C · Modulární Bento` (3).
     - `DensityPresetChoices`: `Standardní` (0), `Kompaktní` (1), `Vzdušná` (2).
     - `DashboardLayoutChoices`: `Klasický seznam` (0), `Kokpit (kompaktní dlaždice)` (1).
     - `SettingsLayoutChoices`: `Klasické záložky` (0), `Boční menu (jen PC)` (1).
   - Ukládá volby per-profile přes `Profiles.ActiveProfile.PrefKey("admin_ui_*")`.
   - `Apply(Role effectiveRole)` nastavuje `Application.Current.Resources`:
     - `ThemePageBg`, `ThemeCardBg`, `ThemeCardStrokeBrush` (`SolidColorBrush` — nutno držet jako `Brush` kvůli `Border.Stroke`), `ThemeSurfaceAlt`, `ThemeHeadingFont`, `ThemeButtonCornerRadius`, `ThemeCardPadding`, `ThemeCardMargin`, `ThemeButtonPadding`, `Primary`/`PrimaryDark`, `AccentSoft*`, `AccentStrong*`, `SurfaceAlt*`.
     - Následně zavolá `AccentPalette.ApplySaved()` (vlastní barva uživatele má stále přednost) a `ChatAppearance.Refresh()`.
2. **`src/SecureApp.Presentation/Resources/Styles/Colors.xaml`**
   - Přidány výchozí light tokeny `ThemePageBg`, `ThemeCardBg`, `ThemeSurfaceAlt`.
3. **`src/SecureApp.Presentation/Resources/Styles/Styles.xaml`**
   - Přidány `ThemeCardStrokeBrush`, `ThemeHeadingFont`, `ThemeCardPadding`, `ThemeCardMargin`, `ThemeButtonPadding`, `ThemeButtonCornerRadius`.
   - Styly `Page`, `CardBorder`, `Button`, `SecondaryButton`, `SectionHeader`, `PageTitle` navázány na `{DynamicResource ...}`.
   - **Důležité:** `Border.Stroke` musí mířit na `Brush` (`ThemeCardStrokeBrush`), ne na `Color`. `CardBorder.StrokeShape` bylo vědomě ponecháno jako `RoundRectangle 12` (sdílení jediné instance `RoundRectangle` přes `DynamicResource` v MAUI může způsobit pád kvůli společnému `Parent`).
4. **`src/SecureApp.Presentation/App.xaml.cs`**
   - V konstruktoru `App()` volá `UiDesignSystem.Apply(TrustedAdminDevices.IsThisDevice() ? Role.Admin : Role.Modifier)` (pro Admin zařízení mimo `TrustedAdminDevices` se styl dopřepočítá při načtení `NotificationsViewModel` / `SettingsViewModel`).
   - V `ApplyThemeMode` a `RequestedThemeChanged` volá `UiDesignSystem.Refresh()`.
   - Přidán `App.ReloadShellToSettings()` pro přenačtení všech tabů (aby i prvky navázané přes `StaticResource` přebraly nové barvy).
5. **`src/SecureApp.Presentation/ViewModels/SettingsViewModel.Community.cs` + `SettingsViewModel.cs`**
   - Přidány vlastnosti a příkazy `AdminStylePresetIndex`, `AdminDensityPresetIndex`, `AdminDashboardLayoutIndex`, `AdminSettingsLayoutIndex`, `ShowDesktopSettingsSidebar`, `ShowClassicSettingsHeader`, `ReloadShellForUiDesignCommand`, `ResetAdminUiDesignCommand`.
   - Volány v `LoadAsync()` i v `OnSelectedPreviewRoleOptionChanged()`.
6. **`src/SecureApp.Presentation/Views/SettingsPage.xaml`**
   - Přidána karta **`Design & Layout (jen Admin)`** do podzáložky `Vzhled` (`IsVisible="{Binding IsAdminEffective}"`).
   - Přidán volitelný dvousloupcový PC layout (`Grid ColumnDefinitions="Auto,Auto,*"`): levé boční menu v `Grid.Column="0"` sdílí stejné `SelectSettingsTabCommand` bez duplikace 1 100 řádků karet nastavení.
7. **`src/SecureApp.Presentation/ViewModels/NotificationsViewModel.cs` + `NotificationsViewModel.RoomStatus.cs`**
   - Přidány `UseAdminCockpitLayout`, `UseClassicDashboardLayout`, `TodaySummaryText` (naplněno v `LoadRoomStatusAsync()` z již existujícího dotazu `GetByDateRangeAsync(today, today)`).
   - `UpdateAdminUiLayoutState()` se volá v `LoadAsync()` a hlídá `UiDesignSystem.Apply(effectiveRole)` i `UseAdminCockpitLayout`.
8. **`src/SecureApp.Presentation/Views/NotificationsPage.xaml`**
   - Původní tlačítka/karty zabaleny do `IsVisible="{Binding UseClassicDashboardLayout}"` beze změny.
   - Přidán Admin-only blok `IsVisible="{Binding UseAdminCockpitLayout}"`: karta `Můj dnešek` (rozpis + stav sálu) + 2sloupcová mřížka dlaždic (`Rozpis`, `Akutní stavy`, `Oznámení`, `Kontakty`, `Robotická op.`, `Odpolední`, `Opicentrum`).

---

## 3. Stav sestavení (Build Verification)

- **Windows (`net10.0-windows10.0.19041.0`)**: **OVĚŘENO — 0 chyb** (`dotnet build src\SecureApp.Presentation\SecureApp.Presentation.csproj -f net10.0-windows10.0.19041.0 --no-restore`, `MauiXamlInflator=SourceGen` proběhl úspěšně; 2 předchozí varování `CS0618` v `CmsImageProcessor.cs`).
- **Android (`net10.0-android`)**: **NEOVĚŘENO v této session** (sandbox blokoval registry dotaz na Android SDK a ne-sandboxovaný běh nebyl uživatelem odsouhlasen). **První krok pro Claude:** spustit `dotnet build src\SecureApp.Presentation\SecureApp.Presentation.csproj -f net10.0-android`.

---

## 4. Doporučené další kroky pro Claude

Při navázání prací zkontroluj a případně rozšiř podle přání uživatele (stále nejdříve ověřovat jen pro Admina / v rámci `UiDesignSystem`, dokud uživatel neschválí finální podobu pro všechny):

1. **Build a live test na PC + S23+:**
   - Spusť Android build (`net10.0-android`) a otestuj přepínání všech 4 stylů × 3 hustot × Light/Dark motiv v `Nastavení → Uživatel → Vzhled → Design & Layout (jen Admin)`.
   - Ověř, zda po změně `AdminStylePresetIndex` na jiný preset než `0` nedochází k nečitelným barvám u karet, které mají v XAML natvrdo `BackgroundColor="{AppThemeBinding Light={StaticResource SurfaceAlt}, ...}"` nebo `TextColor="Black"` / `TextColor="Gray"`, a případně tyto konkrétní stránky sjednoť na `ThemeSurfaceAlt` / `Gray500`.
   - Otestuj přepnutí `Nástěnka → Kokpit` (vč. klikání na `Stav mého sálu` uvnitř `Můj dnešek` a otevírání modálního dialogu) i `Nastavení → Boční menu (jen PC)`.
   - Zkontroluj `Náhled jako role → Viewer`: po přepnutí musí `Kokpit`, `Boční menu`, karta `Design & Layout` i experimentální styl okamžitě zmizet a vrátit se přesná výchozí podoba aplikace.

2. **Vizuální dotažení presetů (pokud si uživatel vyžádá):**
   - **Zaoblení karet (`StrokeShape`) podle presetu:** pokud uživatel bude chtít skutečně ostré (`8px` pro Taktický kokpit) vs zaoblené (`16px` pro Bento) karty i u `CardBorder`, lze v `UiDesignSystem.Apply` vytvářet aktualizované `Style` klony (bez sdílených `RoundRectangle` instancí v `Setter`ech — např. přes 3 předdefinované styly `CardBorderPaper` / `CardBorderCockpit` / `CardBorderBento` v `Styles.xaml`, ze kterých se při `ReloadShellToSettings()` překopíruje klíč `CardBorder`).
   - **Vstupní pole (`Entry`, `Editor`, `Picker`, `SearchBar`):** v `Styles.xaml` zatím zůstaly `BackgroundColor="Transparent"`. Pro presety 1–3 by pomohl jednotný jemný podklad / rámeček.
   - **Typografická škála a ikony:** postupně nahradit roztříštěné `FontSize="7" / "8.5" / "9.5"` čitelnějšími tokeny a zvážit statický ikonový font (např. *Lucide*) pro akční ikony v hlavičkách a spodní liště.

3. **Zbývající funkční / IA návrhy z `plans/UI_DESIGN_PROPOSAL_2026-12-04.md` (zatím neimplementované):**
   - `AppShell.xaml.cs`: podmíněné skrytí `RedakceTab` pro uživatele bez editačních oprávnění (aby Android bottom bar nepřetékal do *Více*).
   - `ChatListPage.xaml` / `NoticeBoardPage.xaml`: přesun `+ Oznámení` z hlavičky Chatů do `Oznámení` / `Redakce`.
   - `LibraryPage.xaml`: přesun inline tlačítek `🌐` / `📂` / `🗑` na `LibraryFileCardTemplate` do kontextového menu `⋯`; přepracování `Akutní stavy` z `HeightRequest="50"` horizontální lišty na 2sloupcovou mřížku velkých karet (ideálně jako samostatná rychlá sekce/stránka).
   - `ContactsPage.xaml`: jednotné horní vyhledávání napříč všemi 4 sekcemi + čipový filtr místo vnořeného `HeightRequest="420"` scrollovacího boxu pro ARIM.

4. **Nasazení pro všechny uživatele (až po výběru uživatele):**
   - Až Admin vybere finální kombinaci stylu a layoutu, změnit výchozí hodnoty v `UiDesignSystem.cs` (a odstranit Admin-only bránu u schválených funkčních úprav), případně ponechat uživatelský výběr stylu/hustoty dostupný všem v `Nastavení → Uživatel → Vzhled`.
