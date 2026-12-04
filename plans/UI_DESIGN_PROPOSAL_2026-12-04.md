# Návrh úpravy vizuálního zpracování a funkčního designu (SecureApp)

Tento dokument navazuje na **Phase 3 (Nice UI)** v `IMPROVEMENT_PLAN.md` a shrnuje konkrétní návrhy jak pro **funkční design (informační architektura, navigace, UX toky)**, tak pro **vizuální podobu (design systém, typografie, barvy, komponenty)**. Vše vychází přímo z analýzy aktuálních XAML šablon, stylů a navigační struktury v `SecureApp.Presentation`.

> **Poznámka k realizaci (2026-12-04):** Základní přepínatelný engine (`UiDesignSystem`, přepínače v `Nastavení → Uživatel → Vzhled`, layout Nástěnky `Kokpit` vs `Klasický` a volitelné boční menu `Nastavení` na PC) je již implementovaný **striktně jen pro roli Admin** (viz `plans/handoffs/HANDOFF_ui-design-admin-preview_2026-12-04.md`). Tento dokument slouží jako kompletní specifikace i pro zbývající funkční/vizuální kroky pro další pokračování (např. v Claude Code).

---

## 1. Shrnutí zjištění ze současného kódu

### Vizuální a typografické problémy
1. **Chybějící hierarchie povrchů (bílá na bílé):** V `Styles.xaml` mělo `Page` pozadí `White` / `OffBlack` (`#1B1F22`) a `CardBorder` rovněž `White` / `Gray950` s tenkým 1px rámečkem `Gray100`. Vnořené prvky pak používají `SurfaceAlt` (`#EEF2F5`).
2. **Roztříštěná typografická škála:** Základní `AppFontSize` je `11`, ale v XAML je napříč stránkami natvrdo rozeseto mnoho miniaturních velikostí (`7`, `8.5`, `9`, `9.5`, `10`, `10.5`). Uživatelský posuvník velikosti písma tak škáluje jen část textů.
3. **Emoji jako hlavní ikonografie:** Taby, rychlá tlačítka i akce na řádcích (`🌐`, `📂`, `🗑`, `📞`, `✏️`, `📢`, `🏥`, `🚨`) spoléhají na systémová emoji, která se liší mezi Windows 11 a Androidem a na kartách s více akcemi (např. `LibraryFileCardTemplate` až 6 sloupců) vytvářejí vizuální šum.
4. **Nejednotné hlavičky a pod-navigace:**
   - 6 hlavních stránek vypíná Shell lištu (`Shell.NavBarIsVisible="False"`) a kreslí vlastní `PageTitle`; `LibraryPage` nadpis vypouští úplně, zatímco `DocumentBrowserPage` v tomtéž tabu `Soubory` nadpis znovu vykresluje.
   - Přepínání podsekcí používá 5 různých vzorů (Shell sub-tabs v `Soubory`, `MainTabButton` v `Nastavení`, `SubTabButton` v `Oznámení`, pilulky `Chip` v `Rozpis`/`Nástěnka`, vlastní `Shell.TitleView` v `OpicentrumBoardPage`).
5. **Nevýrazná vstupní pole:** `Entry`, `Editor`, `Picker` a `SearchBar` mají `BackgroundColor="Transparent"` a `PlaceholderColor="Gray200"` (`#CBD3D8`), což má na bílém pozadí nízký kontrast.
6. **Desktopová asymetrie:** `ChatListPage` a `RedakcePage` mají dvousloupcové PC rozvržení, zatímco `Nástěnka`, `Kontakty`, `Knihovna` a `Nastavení` zůstávaly jednosloupcové.

### Problémy funkčního designu (UX & IA)
1. **Přecpaná spodní lišta (TabBar):** `AppShell.xaml` má **6 výchozích tabů** (+ volitelný 7. `Logbook`). Na Androidu to způsobuje přetečení do systémového menu *Více*. `Redakce` se navíc zobrazuje i uživatelům `Viewer`, kterým po otevření pouze oznámí nedostatečná oprávnění.
2. **Roztříštěná „oznámení a zprávy“ na 4 místech:** Nástěnka (`NotificationsPage`), Archiv oznámení (`NoticeBoardPage`, ale psaní `+ Oznámení` je v hlavičce `ChatListPage`), `Redakce → Zpráva na nástěnku` a `Nastavení → Admin → Zprávy`.
3. **Nástěnka zavalená dlaždicemi před obsahem:** Na mobilu musí uživatel odscrollovat řadu tlačítek, `Oznámení`, `Stav mého sálu`, `Opicentrum`, `Robotickou operativu` a `Odpolední směny`, než uvidí samotný feed notifikací. *(Částečně vyřešeno Admin-only `Kokpit` layoutem.)*
4. **Akutní stavy v kritické situaci:** Tlačítko `🚨 Akutní stavy` na Nástěnce jen přepne na `LibraryTab`, kde jsou akutní stavy v úzkém horizontálním pásku (`HeightRequest="50"`, písmo `9.5`) mezi SearchBarem a kategoriemi.
5. **Přeplněné `Nastavení` (1 174+ řádků XAML) vs. `Redakce`:** `Nastavení` míchá osobní vzhled, klientské integrace (`Opicentrum`, `PICC`), síťové ladění i admin nástroje (`Členové`, `Nasazení`, `Zprávy`, `Ladění`), přičemž správa knihovny je rozdělena mezi `Redakci` a `Nastavení → Zařízení → Knihovna`.
6. **Kontakty s vnořeným scrollováním:** `ContactsPage` kombinuje 4 oddělené seznamy pod sebou, přičemž `Soukromé kontakty ARIM` mají vyhledávání jen pro sebe a pevnou výšku `HeightRequest="420"` uvnitř vnějšího `ScrollView`.

---

## 2. Návrh úprav funkčního designu (IA & UX toky)

1. **Spodní navigace (max. 5 tabů bez přetečení):** Automaticky skrývat `RedakceTab` rolím bez editačních oprávnění (`HasNoEditorialAccess`), případně sloučit `Redakce` + `Logbook` pro oprávněné uživatele pod jednotný tab.
2. **Nástěnka jako „Denní kokpit“:** Sjednocená karta `Můj dnešek` (dnešní rozpis + stav mého sálu) + kompaktní 2sloupcová mřížka provozních dlaždic (`Rozpis`, `Akutní stavy`, `Oznámení`, `Kontakty`, `Robotická op.`, `Odpolední`, `Opicentrum`), díky níž je feed vidět bez dlouhého scrollování. *(Již prototypováno pro Admina v `NotificationsPage.xaml`.)*
3. **Sjednocení Oznámení & Zpráv:** Přesunout psaní `+ Oznámení` z `ChatListPage` do `NoticeBoardPage` / `RedakcePage`.
4. **Knihovna & Akutní stavy:** Přesunout akce na kartách souborů (`🌐`, `📂`, `🗑`) v `LibraryFileCardTemplate` do kontextového menu `⋯` (jako v `ChatListPage`). Pro `🚨 Akutní stavy` udělat přehlednou 2sloupcovou mřížku větších karet (ne 50dp horizontální pásek). Sjednotit hlavičku pod-tabů v `Soubory` (`Knihovna` / `Dokumenty`).
5. **Kontakty:** Jedno horní globální vyhledávání napříč všemi 4 sekcemi + čipy (`Vše`, `Firemní`, `ARIM`, `Rychlé`, `Klapky`) bez vnořeného `HeightRequest="420"` boxu.
6. **Nastavení vs. Redakce:** Na PC sjednocené dvousloupcové boční menu v `Nastavení` *(již prototypováno pro Admina v `SettingsPage.xaml`)*, případně přesun týmové správy (`Knihovna` v `Zařízení`, admin akce) do čistší struktury.

---

## 3. Tři vizuální směry (implementované jako přepínatelné presety v `UiDesignSystem.cs`)

| Směr | Pozadí Light / Dark | Karta Light / Dark | Rámeček Light / Dark | Písmo nadpisů | Radius tlačítek |
|---|---|---|---|---|---|
| **0 · Výchozí** | `#FFFFFF` / `#1B1F22` | `#FFFFFF` / `#26292C` | `#E4E8EB` / `#404040` | `SpectralSemibold` | `8` |
| **1 · A: Klinický papír** | `#F2F5F8` / `#12161A` | `#FFFFFF` / `#1B2127` | `#DCE4EA` / `#2C353E` | `SpectralSemibold` | `8` |
| **2 · B: Taktický kokpit** | `#EEF2F5` / `#0D1115` | `#FFFFFF` / `#161C22` | `#CBD5DF` / `#27323D` | `PlexSans` | `6` |
| **3 · C: Modulární Bento** | `#F5F7FA` / `#141619` | `#FFFFFF` / `#1E2228` | `#EAEEF2` / `#262B33` | `PlexSans` | `12` |

+ **Hustota:** `Standardní` (`12` / `0,4` / `14,10`), `Kompaktní` (`8,6` / `0,2` / `10,6`), `Vzdušná` (`16,14` / `0,6` / `16,12`).
+ **Doplnění pro další vlnu:** přidat sjednocený styl vstupních polí (`Entry` / `Editor` / `Picker` / `SearchBar` s čitelným kontrastem), sjednocenou typografickou škálu bez `7`/`8.5`/`9.5` drobků a lehký statický ikonový font (např. *Lucide* / *Material Symbols*) místo roztříštěných emoji.
