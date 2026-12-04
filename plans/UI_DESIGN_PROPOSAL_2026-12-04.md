# Návrh úpravy vizuálního zpracování a funkčního designu (SecureApp)

Tento dokument navazuje na **Phase 3 (Nice UI)** v `IMPROVEMENT_PLAN.md` a shrnuje kompletní návrhy jak pro **funkční design (informační architektura, navigace, odlišné layouty)**, tak pro **vizuální podobu (4 výrazně odlišné styly/palety, povrchy, typografie, ikonografie, komponenty)**. Vše vychází přímo z analýzy aktuálních XAML šablon, stylů a navigační struktury v `SecureApp.Presentation`.

> **Stav realizace (2026-12-04):** Základní přepínatelný engine (`UiDesignSystem`, přepínače v `Nastavení → Uživatel → Vzhled`, počáteční verze `Kokpit` v `NotificationsPage.xaml` a boční menu `Nastavení` na PC) je implementován **striktně jen pro roli Admin** (viz `plans/handoffs/HANDOFF_ui-design-admin-preview_2026-12-04.md`).
>
> **Zpětná vazba k 1. prototypu:** První 4 presety v `UiDesignSystem.cs` (`Výchozí`, `A · Klinický papír`, `B · Taktický kokpit`, `C · Modulární Bento`) byly vizuálně téměř nerozeznatelné — všechny používaly bílé karty (`#FFFFFF`) v Light a téměř shodnou tmavě šedou (`#161C22`–`#26292C`) v Dark režimu, podobnou modrozelenou `Primary` barvu, stejný tvar karet (`RoundRectangle 12`, `1px` rámeček bez stínu) a `Shell` lišta zůstávala statická. Tento dokument proto nahrazuje původní konzervativní palety **4 skutečně odlišnými vizuálními světy** a **3 odlišnými prostorovými uspořádáními**.

---

## 1. Shrnutí zjištění ze současného kódu

### Vizuální a architektonické limity současného řešení
1. **Chybějící hierarchie povrchů (bílá na bílé / černá na černé):** V `Styles.xaml` mají `CardBorder` a stránky téměř stejné neutrální podklady. Všechny původní presety ponechaly `#FFFFFF` karty a změnily jen odstín šedé za nimi.
2. **`Shell` mimo `UiDesignSystem`:** Styl `Shell` v `Styles.xaml` váže `Shell.BackgroundColor`, `Shell.TabBarBackgroundColor`, `Shell.TabBarForegroundColor` a `Shell.TabBarTitleColor` přes `StaticResource` (`White`, `OffBlack`, `Black`, `Magenta`), takže horní i spodní lišta na přepnutí stylu vůbec nereagují.
3. **Statický tvar a hloubka karet:** `CardBorder` má natvrdo `RoundRectangle 12`, `StrokeThickness="1"` a žádný `Shadow`. Bez podpory stínů, tónovaných výplní karet, signálních pruhů a gradientů působí všechny varianty ploše a stejně.
4. **Roztříštěná typografická škála:** Základní `AppFontSize` je `11`, ale napříč XAML je natvrdo rozeseto mnoho miniaturních velikostí (`7`, `8.5`, `9`, `9.5`, `10`, `10.5`). Uživatelský posuvník velikosti písma tak škáluje jen část textů.
5. **Emoji jako hlavní ikonografie:** Taby, rychlá tlačítka i akce na řádcích (`📌`, `💬`, `🗂`, `☎`, `📝`, `⚙`, `🌐`, `📂`, `🗑`, `📞`, `✏️`, `📢`, `🏥`, `🚨`) spoléhají na systémová emoji, která se liší mezi Windows 11 a Androidem a na kartách s více akcemi (např. `LibraryFileCardTemplate` až 6 sloupců) vytvářejí vizuální šum.
6. **Nejednotné hlavičky a pod-navigace:**
   - 6 hlavních stránek vypíná Shell lištu (`Shell.NavBarIsVisible="False"`) a kreslí vlastní `PageTitle`; `LibraryPage` nadpis vypouští úplně, zatímco `DocumentBrowserPage` v tomtéž tabu `Soubory` nadpis znovu vykresluje.
   - Přepínání podsekcí používá 5 různých vzorů (Shell sub-tabs v `Soubory`, `MainTabButton` v `Nastavení`, `SubTabButton` v `Oznámení`, pilulky `Chip` v `Rozpis`/`Nástěnka`, vlastní `Shell.TitleView` v `OpicentrumBoardPage`).
7. **Nevýrazná vstupní pole:** `Entry`, `Editor`, `Picker` a `SearchBar` mají `BackgroundColor="Transparent"` a `PlaceholderColor="Gray200"` (`#CBD3D8`), což má na světlém pozadí nízký kontrast.
8. **Desktopová asymetrie:** `ChatListPage` a `RedakcePage` mají dvousloupcové PC rozvržení, zatímco `Nástěnka`, `Kontakty`, `Knihovna` a `Nastavení` zůstávaly jednosloupcové (s výjimkou prototypu bočního menu v `Nastavení`).

### Problémy funkčního designu (UX & IA)
1. **Přecpaná spodní lišta (TabBar):** `AppShell.xaml` má **6 výchozích tabů** (+ volitelný 7. `Logbook`). Na Androidu to způsobuje přetečení do systémového menu *Více*. `Redakce` se navíc zobrazuje i uživatelům `Viewer`, kterým po otevření pouze oznámí nedostatečná oprávnění.
2. **Roztříštěná „oznámení a zprávy“ na 4 místech:** Nástěnka (`NotificationsPage`), Archiv oznámení (`NoticeBoardPage`, ale psaní `+ Oznámení` je v hlavičce `ChatListPage`), `Redakce → Zpráva na nástěnku` a `Nastavení → Admin → Zprávy`.
3. **Nástěnka zavalená dlaždicemi před obsahem:** Na mobilu musí uživatel odscrollovat řadu tlačítek, `Oznámení`, `Stav mého sálu`, `Opicentrum`, `Robotickou operativu` a `Odpolední směny`, než uvidí samotný feed notifikací. Ani prostá 2sloupcová mřížka stejných bílých dlaždic bez živých dat tento problém plně neřeší.
4. **Akutní stavy v kritické situaci:** Tlačítko `🚨 Akutní stavy` na Nástěnce jen přepne na `LibraryTab`, kde jsou akutní stavy v úzkém horizontálním pásku (`HeightRequest="50"`, písmo `9.5`) mezi SearchBarem a kategoriemi.
5. **Přeplněné `Nastavení` (1 240+ řádků XAML) vs. `Redakce`:** `Nastavení` míchá osobní vzhled, klientské integrace (`Opicentrum`, `PICC`), síťové ladění i admin nástroje (`Členové`, `Nasazení`, `Zprávy`, `Ladění`), přičemž správa knihovny je rozdělena mezi `Redakci` a `Nastavení → Zařízení → Knihovna`.
6. **Kontakty s vnořeným scrollováním:** `ContactsPage` kombinuje 4 oddělené seznamy pod sebou, přičemž `Soukromé kontakty ARIM` mají vyhledávání jen pro sebe a pevnou výšku `HeightRequest="420"` uvnitř vnějšího `ScrollView`.

---

## 2. Čtyři vizuálně odlišné styly a palety (Design směry)

Cílem je, aby každý preset změnil **barevný svět, charakter karet, hloubku, akcenty, typografii i spodní lištu `Shell`** — ne jen jeden odstín šedé.

### Směr 1: „Teplý Editorial / Skandinávská klinika“
Klidný, prémiový, ne-nemocniční vzhled s teplými přírodními tóny, měkkými stíny a bez tvrdých rámečků. Příjemný pro dlouhé čtení i noční pohotovosti.

| Token | Light | Dark |
|---|---|---|
| `ThemePageBg` | `#F6F3EC` *(teplá slonovina)* | `#171614` *(teplý antracit)* |
| `ThemeCardBg` | `#FFFDF9` | `#22201D` |
| `ThemeSurfaceAlt` | `#EDE7DA` | `#2D2A25` |
| `ThemeCardStroke` | `Transparent` *(nahrazeno jemným stínem)* | `#35312B` |
| `Primary` | `#1F5E4B` *(lesní smaragd)* | `#6EC4A7` *(šalvěj)* |
| `AccentSoft` / `AccentStrong` | `#E1EFEA` / `#154234` | `#1A352C` / `#9CE0C8` |
| Urgentní / Akutní akcent | `#C84B31` *(terakota)* | `#E57A62` *(korál)* |
| `TabBar` pozadí / aktivní | `#F0ECE1` / `#1F5E4B` | `#1D1B18` / `#6EC4A7` |

- **Tvar a hloubka:** Karty `RoundRectangle 18`, `StrokeThickness="0"` (v Light režimu měkký `Shadow` s teplým nádechem `#14261E14`), tlačítka `CornerRadius="12"`.
- **Typografie:** `SpectralSemibold` pro nadpisy s výraznější škálou (`22px` `PageTitle`, `14.5px` `SectionHeader`), ikony v měkkých tónovaných kolečkách.

### Směr 2: „Midnight Indigo / Operační konzole“
Moderní digitální dashboard (styl Linear / Raycast / moderní telemetrie): hluboký námořnický noční režim s barevným nádechem a gradientní Hero kartou, ve dne čistý mlhavě perlový podklad s ostrým indigovým akcentem.

| Token | Light | Dark |
|---|---|---|
| `ThemePageBg` | `#EEF1F8` *(chladná perlová mlha)* | `#0A0F1E` *(půlnoční inkoust)* |
| `ThemeCardBg` | `#FFFFFF` | `#131B2E` *(hluboká námořnická)* |
| `ThemeSurfaceAlt` | `#E3E8F4` | `#1A2540` |
| `ThemeCardStroke` | `#D8DFEE` | `#2B3B63` *(jemný modrý obrys)* |
| `Primary` | `#3B49DF` *(královské indigo)* | `#38BDF8` *(elektrická azurová)* |
| `AccentSoft` / `AccentStrong` | `#E5E8FC` / `#2833A8` | `#162C46` / `#7DD3FC` |
| Hero karta (`Můj dnešek`) | Gradient `#2D38B8` → `#1E257A` *(bílý text)* | Gradient `#1B284D` → `#111933` *(azurový akcent)* |
| `TabBar` pozadí / aktivní | `#F8FAFF` / `#3B49DF` | `#0D1426` / `#38BDF8` |

- **Tvar a hloubka:** Karty `RoundRectangle 12`, `StrokeThickness="1"`, tlačítka `CornerRadius="8"`. V Dark režimu karty nepoužívají mrtvou šedou, ale tmavomodré vrstvy s barevným odlišením.
- **Typografie:** `PlexSans` pro nadpisy i tělo (čistě technický digitální charakter), výrazné pilulkové odznaky s jemným tónovaným pozadím.

### Směr 3: „Barevné Bento / Tónované zóny“
Konec bílých a černých obdélníků: **každý funkční typ karty má vlastní pastelově/tmavě tónovaný povrch**, takže se uživatel zorientuje podle barvy dřív, než začne číst popisek.

| Zóna / Typ karty | Light povrch karty + text | Dark povrch karty + text |
|---|---|---|
| Základní pozadí (`ThemePageBg`) | `#F4F5F7` | `#111317` |
| Neutrální karta (feed, nastavení) | `#FFFFFF` | `#1A1D24` |
| **Můj sál / Stav** | `#E6F6EF` / `#0F5132` *(nebo barva stavu sálu)* | `#112822` / `#6EE7B7` |
| **Akutní stavy** | `#FDE8E8` / `#991B1B` | `#2B1418` / `#FCA5A5` |
| **Rozpis / Robotická / Odpolední** | `#EEF2FF` / `#3730A3` | `#181F36` / `#A5B4FC` |
| **Oznámení (nepřečtená)** | `#FEF3C7` / `#92400E` | `#2A2212` / `#FCD34D` |
| **Opicentrum / Kontakty** | `#E3F3F5` / `#0E5A6D` | `#12272D` / `#67E8F9` |
| `TabBar` pozadí / aktivní | `#FFFFFF` / `#2563EB` | `#15181E` / `#60A5FA` |

- **Tvar a hloubka:** Výrazné zaoblení `RoundRectangle 20–22`, **nulové rámečky** (`StrokeThickness="0"`), tlačítka `CornerRadius="16"` (pilulky). Ikona v levém horním rohu dlaždice, název + živý údaj v dolní části.
- **Typografie:** `PlexSans` s vyšším kontrastem velikostí (název `13px Bold`, doplňková metrika `10.5px`).

### Směr 4: „Swiss Clinical / Vysokokontrastní signální styl“
Švýcarská architektonická čistota: přísně neutrální monochromatický základ, ostrá geometrie a **barva použitá výhradně jako chirurgicky přesný signální prvek** (stav sálu, priorita, urgentní akce).

| Token | Light | Dark |
|---|---|---|
| `ThemePageBg` | `#F2F2F0` *(matná papírově šedá)* | `#0D0D0E` *(uhlový mat)* |
| `ThemeCardBg` | `#FFFFFF` | `#171719` |
| `ThemeSurfaceAlt` | `#E6E6E2` | `#222226` |
| `ThemeCardStroke` | `#C9C9C4` | `#2E2E32` |
| `Primary` *(akční tlačítka)* | `#141517` *(bílý text)* | `#F5F5F5` *(černý text)* |
| Signální barvy *(pruhy a odznaky)* | OK `#16A34A` / Pozor `#D97706` / Akutní `#DC2626` / Info `#2563EB` | OK `#4ADE80` / Pozor `#FBBF24` / Akutní `#F87171` / Info `#60A5FA` |
| `TabBar` pozadí / aktivní | `#FFFFFF` / `#141517` | `#0D0D0E` / `#F5F5F5` |

- **Tvar a hloubka:** Ostré technické rohy `RoundRectangle 4–6`, `StrokeThickness="1"`, bez stínů, tlačítka `CornerRadius="4"`. Prioritní karty mají `4px` levý svislý signální pruh (`BoxView`/`Border`) v barvě významu.
- **Typografie:** Výrazné velké číslice/názvy pro sál a počty událostí (`24–26px`), tenké oddělovací linky, čitelné štítky verzálkami u kategorií.

---

## 3. Tři odlišná prostorová uspořádání (Layouty & Zobrazení)

Změna stylu bez změny struktury nestačí — uživatel by měl mít možnost přepínat i mezi skutečně odlišnými způsoby uspořádání Nástěnky a hlavních obrazovek.

### Layout A: „Denní proud“ *(Hero karta + Rychlý dock + Živý feed)*
Minimalizuje scrollování na mobilu a staví dopředu to, co člověk během dne řeší nejčastěji:
1. **Hero karta „Můj dnešek“ (nahoře):** Výrazně barevně/gradientně odlišená karta s dnešním přiřazením (sál, směna) a **přímými 1-tap tlačítky pro nejčastější stavy sálu** přímo na kartě (bez otevírání modálu pro běžné přepnutí; tlačítko `Tabule sálů ›` zůstává pro přehled všech sálů).
2. **Jednořádkový horizontální „Quick Dock“ (~76 px na výšku):** Kompaktní pás ikonových tlačítek s krátkým popiskem a odznakem počtu (`Akutní` červeně zvýrazněné, `Oznámení` s počtem nepřečtených, `Rozpis`, `Kontakty`, `Opicentrum`, `Robotická`, `Odpolední`). Na PC roztažené přes šířku do jedné řady.
3. **Živý feed zpráv a událostí (60+ % obrazovky):** Okamžitě viditelný bez scrollování přes 5 karet, s čistými filtrovacími čipy (`Vše | Důležité | Nepřečtené`).

### Layout B: „Asymetrické Bento s živými daty“ *(Informační dlaždice)*
Dlaždice nemají stejnou velikost a **nikdy nezobrazují jen název + emoji** — každá dlaždice nese živý údaj:
- **Řádek 1 (`2fr : 1fr` na PC, pod sebou na úzkém mobilu):**
  - *Můj sál & Dnešní zařazení* (aktuální sál, stavový odznak, poznámka)
  - *Oznámení* (počet nepřečtených + náhled prvního řádku nejnovější zprávy)
- **Řádek 2 (`1fr : 1fr`):**
  - *Opicentrum / Přehled dne* (počet lidí/změn nebo rychlý vstup)
  - *Akutní stavy* (výrazně barevně odlišená červeno-korálová karta s ikonou pohotovosti a počtem protokolů)
- **Řádek 3 (3 kompaktní dlaždice vedle sebe):**
  - *Rozpis* (dnešní/nejbližší služba), *Robotická* (nejbližší zapsaný termín nebo `Volno`), *Odpolední* (dnešní služba).
- **Pod mřížkou (nebo přepínačem *Přehled | Feed*):** Chronologický seznam notifikací.

### Layout C: „Velitelské centrum“ *(Skutečný PC Split-View + Mobilní fokus záložky)*
Řeší desktopovou asymetrii a přeplněnost na širokém monitoru:
- **Desktop (Windows):** Třísloupcové rozložení `280px | * | Auto (detail)`:
  - *Levý fixní sloupec:* „Můj dnešek“, stav mého sálu, rychlý přístup (`Akutní stavy`, `Rozpis`, `Opicentrum`, `Robotická`, `Odpolední`, `Kontakty`).
  - *Střední sloupec:* Stream zpráv, oznámení a vyhledávání.
  - *Pravý sloupec (při otevření detailu nebo náhledu tabule sálů):* Inline zobrazení detailu bez ztráty kontextu feedu.
- **Mobil (Android):** Horní segmentovaný přepínač **`Dnes` | `Nástroje` | `Zprávy`**, takže v jednom pohledu je vždy buď přehled dne a sálu, nebo mřížka nástrojů, nebo čistý seznam zpráv bez nutnosti nekonečného scrollování.

---

## 4. Společné funkční a vizuální úpravy napříč aplikací (IA & Komponenty)

Aby aplikace působila jednotně a moderně na všech obrazovkách (nejen na Nástěnce):

1. **Jednotná statická vektorová ikonografie:**
   - Přidat jeden lehký statický ikonový font (např. *Lucide* nebo *Material Symbols Rounded* — pouze `.ttf`, bez variable fontů kvůli výkonu na Androidu, stejně jako u `OpenSans-Regular.ttf` v `MauiProgram.cs`).
   - Nahradit roztříštěná emoji v horních lištách, spodním `TabBar`, `NotificationsPage`, `LibraryPage` a `ContactsPage` jednotnými ikonami zasazenými do barevně tónovaných koleček/čtverečků.
2. **`Shell` plně řízený přes `DynamicResource`:**
   - Převést `Shell.BackgroundColor`, `Shell.ForegroundColor`, `Shell.TitleColor`, `Shell.TabBarBackgroundColor`, `Shell.TabBarForegroundColor`, `Shell.TabBarTitleColor` a `Shell.TabBarUnselectedColor` v `Styles.xaml` na `{DynamicResource ...}`, aby se po přepnutí presetu okamžitě přebarvily i navigační lišty.
3. **Spodní navigace (max. 5 tabů bez přetečení do *Více*):**
   - Automaticky skrývat `RedakceTab` rolím bez editačních oprávnění (`HasNoEditorialAccess`), případně sloučit `Redakce` + `Logbook` pro oprávněné uživatele.
4. **Sjednocené a kontrastní vstupy (`Entry`, `Editor`, `Picker`, `SearchBar`):**
   - Nahradit `BackgroundColor="Transparent"` za `{DynamicResource ThemeSurfaceAlt}` s jemným rámečkem `{DynamicResource ThemeCardStrokeBrush}` a čitelným `PlaceholderColor` (`Gray400` / `Gray500`).
5. **`Akutní stavy` jako samostatná výrazná mřížka karet:**
   - Místo `HeightRequest="50"` pásku v `LibraryPage` vytvořit přehlednou 2sloupcovou mřížku větších karet (červeno-jantarové kódování podle typu akutního protokolu) dostupnou jedním klepnutím z Nástěnky i Knihovny.
6. **`Knihovna` (`LibraryFileCardTemplate`) a `Dokumenty`:**
   - Přesunout inline tlačítka `🌐` / `📂` / `🗑` do kontextového menu `⋯` (jako v `ChatListPage`) a sjednotit horní nadpis obou pod-tabů v `Soubory`.
7. **`Kontakty` (`ContactsPage`) bez vnořeného scrollování:**
   - Jedno horní globální vyhledávání napříč všemi 4 sekcemi + čipové filtry (`Vše`, `Firemní`, `ARIM`, `Rychlé`, `Klapky`) místo vnořeného `HeightRequest="420"` boxu, doplněné o výrazné kruhové tlačítko volání.
8. **`Oznámení` & `Nastavení`:**
   - Přesunout psaní `+ Oznámení` z hlavičky `ChatListPage` do `NoticeBoardPage` / `RedakcePage`.
   - V `Nastavení` ponechat na PC tónované dvousloupcové boční menu (`ShowDesktopSettingsSidebar`) a na mobilu sjednotit styl přepínačů a karet podle zvoleného presetu.

---

## 5. Technické poznámky k realizaci v `UiDesignSystem` (.NET MAUI)

- **Bezpečné přepínání tvaru karet (`StrokeShape`, `StrokeThickness`, `Shadow`):** V MAUI nelze bezpečně sdílet jedinou instanci `RoundRectangle` nebo `Shadow` přes `DynamicResource` napříč více `Border` prvky (riziko pádu na sdíleném `Parent`). Řešením je buď definovat předpřipravené varianty stylů karet v `Styles.xaml` (`CardBorderEditorial`, `CardBorderConsole`, `CardBorderBento`, `CardBorderSwiss`) a při `ReloadShellToSettings()` pod klíč `"CardBorder"` v `Application.Current.Resources` přiřadit odpovídající `Style`, nebo použít lehkou `Converter` / `MarkupExtension` vracející vždy novou instanci `RoundRectangle` / `Shadow`.
- **Hustota:** Ponechat 3 úrovně (`Standardní`, `Kompaktní`, `Vzdušná`) řídící `ThemeCardPadding`, `ThemeCardMargin`, `ThemeButtonPadding` a rozestupy v mřížkách.
- **Typografická škála:** Doplnit `DynamicResource` tokeny `FontSizeCaption`, `FontSizeBody`, `FontSizeSubhead`, `FontSizeTitle`, které se škálují spolu s `AppFontSize` v `App.ApplyFontScale()`.
- **Admin-only brána:** Všechny nové styly i layouty nejprve zapojit za existující `UiDesignSystem.IsAdminEligible(effectiveRole)` (respektující `RolePreviewService`), aby běžní uživatelé zůstali nedotčeni, dokud Admin nevybere finální kombinaci.
