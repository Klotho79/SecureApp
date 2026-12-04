# Nový UI & Layout návrh (AGY — 2026-12-04)

**Autor:** Antigravity (AGY)
**Datum:** 2026-12-04
**Navazuje na:**
- `plans/handoffs/HANDOFF_ui-design-admin-preview_2026-12-04.md`
- `plans/UI_DESIGN_PROPOSAL_2026-12-04.md`

---

## Proč tento nový návrh vznikl

První 4 presety v `src/SecureApp.Presentation/Infrastructure/UiDesignSystem.cs` (`Výchozí`, `A · Klinický papír`, `B · Taktický kokpit`, `C · Modulární Bento`) byly v praxi vizuálně téměř nerozeznatelné:
- všechny měly bílé karty (`#FFFFFF`) v Light režimu a téměř stejnou tmavě šedou (`#161C22`–`#26292C`) v Dark režimu,
- všechny používaly téměř stejnou modrozelenou `Primary` (`#14688A`, `#125E7A`, `#006D77`, `#1B6B93`),
- `CardBorder` v `Styles.xaml` měl fixní `RoundRectangle 12`, `StrokeThickness="1"` a žádný stín,
- `Shell` (`TabBar` a horní lišta) v `Styles.xaml` používal `StaticResource` (`White`, `OffBlack`, `Black`, `Magenta`), takže změna stylu lišty vůbec neovlivnila,
- nový `Kokpit` v `NotificationsPage.xaml` jen rozložil stejné bílé boxy s emoji do dvou sloupců bez živých dat, barevné hierarchie a výraznějšího rozvržení.

Tento dokument definuje **4 opravdu odlišné vizuální styly**, **3 funkčně odlišná prostorová uspořádání** a **konkrétní implementační plán** pro `SecureApp.Presentation`.

---

## 1. Čtyři vizuálně odlišné styly (Palety, povrchy, hloubka, `Shell`)

### Styl 1 · „Teplý Editorial / Skandinávská klinika“
Klidný, teplý, prémiový vzhled — zbavuje aplikaci chladné „nemocniční šedi“ a nahrazuje tvrdé rámečky jemnými stíny.

| Token | Light | Dark |
|---|---|---|
| `ThemePageBg` | `#F6F3EC` *(slonovina)* | `#171614` *(teplý antracit)* |
| `ThemeCardBg` | `#FFFDF9` | `#22201D` |
| `ThemeSurfaceAlt` | `#EDE7DA` | `#2D2A25` |
| `ThemeCardStroke` | `Transparent` *(nahrazeno stínem)* | `#35312B` |
| `Primary` | `#1F5E4B` *(lesní smaragd)* | `#6EC4A7` *(šalvěj)* |
| `AccentSoft` / `AccentStrong` | `#E1EFEA` / `#154234` | `#1A352C` / `#9CE0C8` |
| Akutní / Urgentní akcent | `#C84B31` *(terakota)* | `#E57A62` *(korál)* |
| `Shell.TabBarBackgroundColor` | `#F0ECE1` | `#1D1B18` |
| `Shell.TabBarForegroundColor` | `#1F5E4B` | `#6EC4A7` |

- **Tvar karet:** `RoundRectangle 18`, `StrokeThickness="0"` (Light s měkkým teplým `Shadow`), `Button` `CornerRadius="12"`.
- **Nadpisy:** `SpectralSemibold` (`PageTitle` `22px`, `SectionHeader` `14.5px`).

---

### Styl 2 · „Midnight Indigo / Operační konzole“
Moderní digitální dashboard (styl Linear / Raycast): hluboký námořnický noční režim s barevnými vrstvami a **gradientní Hero kartou**, ve dne chladná perlová mlha s ostrým indigovým akcentem.

| Token | Light | Dark |
|---|---|---|
| `ThemePageBg` | `#EEF1F8` *(perlová mlha)* | `#0A0F1E` *(půlnoční inkoust)* |
| `ThemeCardBg` | `#FFFFFF` | `#131B2E` *(hluboká námořnická)* |
| `ThemeSurfaceAlt` | `#E3E8F4` | `#1A2540` |
| `ThemeCardStroke` | `#D8DFEE` | `#2B3B63` *(modrý obrys)* |
| `Primary` | `#3B49DF` *(indigo)* | `#38BDF8` *(azurová)* |
| `AccentSoft` / `AccentStrong` | `#E5E8FC` / `#2833A8` | `#162C46` / `#7DD3FC` |
| Hero karta (`Můj dnešek`) | Gradient `#2D38B8` → `#1E257A` *(bílý text)* | Gradient `#1B284D` → `#111933` *(azurový akcent)* |
| `Shell.TabBarBackgroundColor` | `#F8FAFF` | `#0D1426` |
| `Shell.TabBarForegroundColor` | `#3B49DF` | `#38BDF8` |

- **Tvar karet:** `RoundRectangle 12`, `StrokeThickness="1"`, `Button` `CornerRadius="8"`.
- **Nadpisy:** `PlexSans` (čistě technický digitální charakter).

---

### Styl 3 · „Barevné Bento / Tónované zóny“
Karty **nejsou** jen bílé nebo černé — každá oblast má svůj vlastní jemný barevný povrch pro okamžitou orientaci jedním pohledem.

| Zóna | Light povrch / text | Dark povrch / text |
|---|---|---|
| `ThemePageBg` | `#F4F5F7` | `#111317` |
| Neutrální karty (feed, nastavení) | `#FFFFFF` | `#1A1D24` |
| **Můj sál / Stav** | `#E6F6EF` / `#0F5132` *(nebo barva stavu sálu)* | `#112822` / `#6EE7B7` |
| **Akutní stavy** | `#FDE8E8` / `#991B1B` | `#2B1418` / `#FCA5A5` |
| **Rozpis / Robotická / Odpolední** | `#EEF2FF` / `#3730A3` | `#181F36` / `#A5B4FC` |
| **Oznámení (nepřečtená)** | `#FEF3C7` / `#92400E` | `#2A2212` / `#FCD34D` |
| **Opicentrum / Kontakty** | `#E3F3F5` / `#0E5A6D` | `#12272D` / `#67E8F9` |
| `Shell.TabBarBackgroundColor` | `#FFFFFF` | `#15181E` |
| `Shell.TabBarForegroundColor` | `#2563EB` | `#60A5FA` |

- **Tvar karet:** `RoundRectangle 20`, `StrokeThickness="0"` (bez rámečků), `Button` `CornerRadius="16"`.
- **Rozložení uvnitř dlaždice:** ikona vlevo nahoře, název + živý údaj vlevo dole.

---

### Styl 4 · „Swiss Clinical / Vysokokontrastní signální styl“
Švýcarská typografická disciplína: přísně neutrální monochromatický podklad, ostrá geometrie a **barva použitá výhradně jako signální prvek** (stav sálu, akutní upozornění, priorita).

| Token | Light | Dark |
|---|---|---|
| `ThemePageBg` | `#F2F2F0` | `#0D0D0E` |
| `ThemeCardBg` | `#FFFFFF` | `#171719` |
| `ThemeSurfaceAlt` | `#E6E6E2` | `#222226` |
| `ThemeCardStroke` | `#C9C9C4` | `#2E2E32` |
| `Primary` *(akční tlačítka)* | `#141517` *(bílý text)* | `#F5F5F5` *(černý text)* |
| Signální pruhy a odznaky | OK `#16A34A` / Pozor `#D97706` / Akutní `#DC2626` / Info `#2563EB` | OK `#4ADE80` / Pozor `#FBBF24` / Akutní `#F87171` / Info `#60A5FA` |
| `Shell.TabBarBackgroundColor` | `#FFFFFF` | `#0D0D0E` |
| `Shell.TabBarForegroundColor` | `#141517` | `#F5F5F5` |

- **Tvar karet:** `RoundRectangle 4`, `StrokeThickness="1"`, bez stínů, `Button` `CornerRadius="4"`. Prioritní karty mají `4px` levý signální proužek.

---

## 2. Tři odlišná uspořádání (Layouty Nástěnky & Obrazovek)

### Layout A · „Denní proud“ *(Hero + Rychlý dock + Živý feed)*
Minimalizuje scrollování a dává přímé akce pro běžnou službu na první obrazovku:

```text
+--------------------------------------------------+
| Nástěnka                               [🔍] [⚙]  |
+--------------------------------------------------+
| [ HERO KARTA: Můj dnešek ]        [Tabule sálů ›]|
| SÁL 4 · Ranní směna                              |
| Rychlá volba: [Příprava] [Běží] [Úklid] [Volno]  |
+--------------------------------------------------+
| [Akutní!] [Oznám.(3)] [Rozpis] [Kontakty] [Opic.]|
+--------------------------------------------------+
| Filtry: (Vše)  (Důležité)  (Nepřečtené)          |
| • Nové oznámení: Změna rozpisu odpoledne...      |
| • Zpráva v chatu: Konzultace pacienta...         |
+--------------------------------------------------+
```

### Layout B · „Asymetrické Bento s živými daty“ *(Informační dlaždice)*
Dlaždice nemají jednotnou velikost a **každá ukazuje aktuální stav / číslo**, ne jen statický název:

```text
+-------------------------------+------------------+
| Můj sál & Dnešní zařazení     | Oznámení   ( 3 ) |
| Sál 4 · [● Probíhá výkon]     | "Rozpis na příští|
| Poznámka: ...    [Tabule ›]   |  týden je venku" |
+-------------------------------+------------------+
| Opicentrum · Rozpis pracovišť | AKUTNÍ STAVY     |
| Dnes v provozu · 2 poznámky   | Rychlé protokoly |
+-------------------+-----------+--------+---------+
| Rozpis            | Robotická          | Odpolední|
| Dnes: Sál 4       | Nejbližší: 12.12.  | Volno    |
+-------------------+--------------------+---------+
| Feed událostí a notifikací...                    |
+--------------------------------------------------+
```

### Layout C · „Velitelské centrum“ *(PC Split-View + Mobilní fokus záložky)*
Využívá šířku desktopu a na mobilu odděluje přehled dne od feedu:
- **Windows (PC):**
  ```text
  +--------------------+---------------------------+---------------------+
  | LEVÝ PANEL (280px) | STŘEDNÍ FEED (*)          | DETAIL / TABULE     |
  | • Můj dnešek       | [Vše | Důležité | Nepř.]  | (inline náhled      |
  | • Stav mého sálu   | • Položka feedu 1         |  vybrané zprávy     |
  | • Rychlé nástroje: | • Položka feedu 2         |  nebo tabule sálů)  |
  |   Akutní, Rozpis,  | • Položka feedu 3         |                     |
  |   Opicentrum, ...  |                           |                     |
  +--------------------+---------------------------+---------------------+
  ```
- **Android (Mobil):** Horní segmentovaný přepínač **`Dnes` | `Nástroje` | `Zprávy`**, aby v jednom pohledu nebylo nutné přescrollovat celou stěnu karet.

---

## 3. Průřezové vizuální a UX úpravy napříč aplikací

1. **`Shell` přes `DynamicResource`:** Převést `Shell.BackgroundColor`, `Shell.ForegroundColor`, `Shell.TitleColor`, `Shell.TabBarBackgroundColor`, `Shell.TabBarForegroundColor`, `Shell.TabBarTitleColor` a `Shell.TabBarUnselectedColor` v `Styles.xaml` na `{DynamicResource ...}`.
2. **Statický ikonový font místo systémových emoji:** Přidat jeden lehký statický `.ttf` ikonový font (např. *Lucide* nebo *Material Symbols Rounded* — bez variable fontů kvůli výkonu na Androidu) a nahradit emoji v `AppShell.xaml`, `NotificationsPage.xaml`, `LibraryPage.xaml` a `ContactsPage.xaml`.
3. **Skutečné přepínání tvaru a stínu karet v `UiDesignSystem`:** Nepoužívat sdílenou instanci `RoundRectangle`/`Shadow` v `DynamicResource` (riziko pádu v MAUI na sdíleném `Parent`), ale mít předpřipravené styly `CardBorderEditorial`, `CardBorderConsole`, `CardBorderBento`, `CardBorderSwiss` v `Styles.xaml` a při změně presetu je přepnout pod klíčem `"CardBorder"` + spustit `App.ReloadShellToSettings()`.
4. **Kontrastní vstupy:** Pro `Entry`, `Editor`, `Picker`, `DatePicker`, `TimePicker` a `SearchBar` nastavit výplň `{DynamicResource ThemeSurfaceAlt}` a čitelný `PlaceholderColor` místo průhledného pozadí.
5. **Samostatná výrazná sekce `Akutní stavy`:** Nahradit úzký `HeightRequest="50"` pruh v `LibraryPage.xaml` 2sloupcovou mřížkou velkých barevně kódovaných nouzových karet.
6. **`Kontakty` bez vnořeného scrollboxu:** V `ContactsPage.xaml` sjednotit vyhledávání do jedné horní lišty s čipy (`Vše`, `Firemní`, `ARIM`, `Rychlé`, `Klapky`) a odstranit vnořený `HeightRequest="420"` kontejner.
7. **Skrytí `RedakceTab` pro `Viewer` a přesun `+ Oznámení`:** Udržet spodní `TabBar` do 5 položek bez přetečení do *Více* na Androidu a přesunout psaní oznámení z `ChatListPage` do `NoticeBoardPage` / `RedakcePage`.

---

## 4. Doporučený postup implementace (Admin-only preview)

1. **Krok 1 (Engine + Shell):** Rozšířit `UiDesignSystem.cs` a `Styles.xaml` o 4 nové styly (palety Light/Dark, `Shell` tokeny, varianty `CardBorder*`, kontrastní vstupy, gradient tokeny pro Hero kartu).
2. **Krok 2 (Ikonový font):** Přidat statický ikonový font do `Resources/Fonts/` a registrovat v `MauiProgram.cs`.
3. **Krok 3 (Layouty Nástěnky):** Přidat do `NotificationsPage.xaml` + `NotificationsViewModel.cs` přepínač layoutů (`Klasický` / `Denní proud` / `Bento` / `Velitelské centrum`) za `IsAdminEligible(effectiveRole)` včetně živých metrik na dlaždicích a 1-tap změny stavu sálu.
4. **Krok 4 (Další obrazovky):** Přepracovat `Akutní stavy` a `Kontakty`, ověřit na Windows i Androidu (`net10.0-android`) v Light/Dark i přes `Náhled jako role → Viewer`.
5. **Krok 5 (Nasazení pro všechny):** Po výběru finálního stylu a layoutu Adminem nastavit vítěze jako výchozí pro všechny role.
