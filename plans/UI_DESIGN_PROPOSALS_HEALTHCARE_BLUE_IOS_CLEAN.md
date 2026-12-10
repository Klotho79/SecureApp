# Implementační specifikace: Healthcare Blue a iOS-style Clean

**Stav:** připraveno pro implementaci Claude Code  
**Rozsah:** Admin nástěnka, presety A a B  
**Reference:** `design/reference-3.png` (sloupce Healthcare Blue a iOS-style Clean); pracovní maketa: `C:\Users\dvora\.codex\visualizations\2026\12\08\01a256a1-1a42-7820-8c96-216f3e7d3506\dashboard-designs.svg`

## Zjištěný současný stav

- `NotificationsPage.xaml` vykresluje jeden společný Admin Cockpit pro presety A, B a D. Liší se hlavně přes `UiDesignSystem` tokeny, proto nyní působí jako jedna obrazovka v různých barvách.
- Ve view modelu už existují data a akce pro rychlé navigační cíle, `MyRoomStatusRows`, filtry, počty oznámení, skupiny a chatový rychlý přístup. Návrh nesmí tato data nahrazovat ani duplikovat načítání.
- `UiDesignSystem.UseCockpitDashboard` drží výchozí styl 0 mimo Cockpit a omezuje experimentální vzhled na Admina. Toto pravidlo i chování preview rolí musí zůstat zachováno.
- `git status` nebylo možné ověřit, protože `git` není v tomto prostředí dostupný. Před editací zdrojů má implementátor zkontrolovat pracovní strom a zachovat cizí změny.

## Rozhodnutí pro implementaci

1. A a B budou samostatné kompozice, vybrané podle aktivního Admin stylu. Nepřepínat pouze akcentní tokeny.
2. Rozdělit pouze vrchní část nástěnky: hlavičku, rychlé akce, stav sálu, pracovní zkratky a jejich souhrny. Stávající filtry, chatový rychlý přístup, načítání a `CollectionView` oznámení ponechat jako jednu sdílenou funkční část pod variantou dashboardu.
3. Vhodná hranice ve view modelu: odvozená vlastnost enumu/ID varianty dashboardu (např. HealthcareBlue, IosClean, MedicalTeal, SoftBento, Classic), nikoli další nezávislé preference. Změnu vyvolá stávající volba stylu; nepřidávat nové uživatelské nastavení.
4. Znovu použít stávající click handlery a příkazy z `NotificationsPage.xaml.cs` a `NotificationsViewModel`. Nepřidávat falešné počty z makety. Pro souhrny použít jen již dostupné hodnoty (`UnreadCount`, `TodayCount`) nebo souhrnnou oblast vynechat, pokud nejsou v konkrétní vazbě dostupné.
5. A/B zůstávají Admin-only. Výchozí preset 0, Classic dashboard, C a D zůstávají mimo tento rozsah a nesmí změnit vzhled ani chování.

## A · Healthcare Blue

**Vzhled:** světle modrá plocha s jemným přechodem pouze v horní části, modré klinické akcenty, bílé/modře tónované karty a decentní hloubka. V tmavém režimu hluboká modř a jasný cyan akcent. Každá akce má navíc vlastní sémantickou barvu a textový popisek.

**Rozvržení shora dolů:**

1. Hlavička s kulatou modrou ikonou aplikace, názvem „Nástěnka“, podtitulem pracoviště jen pokud jej poskytují existující data, a samostatnými tlačítky pro hledání a nastavení.
2. Výrazná mřížka rychlých akcí 2 × 2: Rozpis, Akutní, Kontakty, Oznámení. Každá dlaždice má velkou vektorovou ikonu, krátký titulek a jen existující počet/badge. Akutní a oznámení mají čitelný stav i bez barvy.
3. Široká karta „Stav mého sálu“ s obrazovým panelem vlevo. Použít pouze existující lokální obrázek, pokud odpovídá tomuto obsahu; jinak použít současnou vektorovou ikonu lůžka. Vpravo titulek, stávající shrnutí/stavovou tečku, dynamické řádky `MyRoomStatusRows` a vstup do tabule sálů. Zachovat picker a poznámky.
4. Tři samostatné pracovní řádky s barevným pruhem vlevo, ikonou, popisem a šipkou: Opicentrum (jen při `CanSeeOpicentrumBoard`), Robotická operativa, Odpolední směny. Zachovat stávající click handlery a podmíněnou viditelnost.
5. Filtry pokračují stávajícími chipy, bez kopie seznamu. Je-li šířka nedostatečná, zůstává řada horizontálně posuvná.
6. Souhrny „Nepřečtené“ a „Dnes“ mohou zobrazit jen existující hodnoty view modelu; oblast má dvě modře tónované karty. Následuje beze změny aktuální seznam oznámení a spodní navigace Shellu.

**Rozestupy a adaptace:** dlaždice 2 × 2 na telefonu i desktopu s maximální šířkou obsahu podle současného pravidla 760 dp; karta sálu i pracovní řádky přes celou šířku. Minimální dotyková plocha akcí 44 dp.

## B · iOS-style Clean

**Vzhled:** neutrální téměř bílé/šedé pozadí, jemné oddělovací linky, bílé seskupené plochy, minimální nebo žádné stíny a bez dekorativního gradientu. Modrá je vyhrazena aktivnímu filtru a stavům/ikonám, které už barvu významově používají. Tmavý režim používá grafitové plochy a tlumené linky.

**Rozvržení shora dolů:**

1. Jednoduchá hlavička: vlevo „Nástěnka“ a existující podtitul pracoviště, vpravo vyhledávání a oznámení. Bez velké barevné plochy a bez kulaté značky aplikace.
2. Jedna vodorovná řada čtyř stejně širokých, nízkých akcí. Ikona nahoře, krátký popisek pod ní; badge se umístí k ikoně. Pokud se na nejužší šířce nevejdou bez zkracování textu, použít horizontální posun, nikoli změnit variantu na A.
3. Malý nadpis „Můj pracovní stav“ a jednoduchý řádek na bílé ploše: neutrální ikona, „Stav sálu“, existující stav a šipka do tabule. Řádky změny stavu a poznámky zůstanou dostupné přes stejný picker.
4. Nadpis „Pracovní zkratky“ a jedna seskupená bílá karta se třemi oddělenými řádky. Ikony si ponechají své významové barvy, text a šipky zůstávají neutrální. Opicentrum se řídí `CanSeeOpicentrumBoard`.
5. Filtry jako segmentový přepínač na neutrálním podkladu; pouze vybraný segment má bílou vnitřní plochu a jemný okraj/stín. Zachovat všech sedm existujících filtrů a jejich současné příkazy. Na malém telefonu může řada horizontálně scrollovat.
6. Sekce „Přehled“ zobrazuje jednoduché řádky s popisem a dostupným počtem; bez dlaždic. Následuje stejný seznam oznámení, chatový rychlý přístup a Shell navigace.

**Rozestupy a adaptace:** obsah v jedné čitelné ose, seskupené sekce, bez max-width změn mimo existující Admin omezení. Minimální dotyková plocha 44 dp, řádky se mohou zvětšit při větším textu.

## Akceptační kritéria

- Volba A zobrazí modrou kompozici s mřížkou 2 × 2, obrazovou/status kartou a samostatnými pracovními řádky.
- Volba B zobrazí neutrální hlavičku, vodorovné akce, řádkový stav a seskupený seznam zkratek; nesmí sdílet kompozici A.
- D a C zůstanou vizuálně beze změny. Preset 0 a všichni neadmin uživatelé včetně preview rolí zůstanou na původním vzhledu.
- Všechny stávající navigační akce, stavové řádky, poznámky, badge, filtry, chaty, prázdné/loading stavy a oznámení zůstanou funkční bez duplicitních view modelů a dvojího dotazování.
- Nezobrazují se maketové/falešné hodnoty (např. počty 17/34/46) pokud je nepotvrdí skutečná data.
- Ověřit Light/Dark, úzký telefon, široký desktop, badge s více číslicemi a role Admin vs. Modifier/Viewer. Po implementaci připojit snímky A/B a výsledek Windows/Android buildů do handoffu.

## Implementační soubory

- `src/SecureApp.Presentation/Infrastructure/UiDesignSystem.cs` – odvození varianty a palet; nesmí se znovu opakovat stav „stejný layout, jiné barvy“.
- `src/SecureApp.Presentation/ViewModels/NotificationsViewModel.cs` – pouze odvozená varianta a notifikace změny vlastnosti, pokud je pro XAML potřeba.
- `src/SecureApp.Presentation/Views/NotificationsPage.xaml` – oddělené A/B kompozice, sdílené funkční prvky pod nimi.
- `src/SecureApp.Presentation/Resources/Styles/Styles.xaml` a `Colors.xaml` – pouze nezbytné nové tokeny, používání `DynamicResource` pro živé přepínání stylů.

