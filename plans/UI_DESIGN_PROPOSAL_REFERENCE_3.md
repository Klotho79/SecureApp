# Návrh designu: Medical Teal

**Stav:** návrh pro implementaci v Admin náhledu  
**Reference:** `design/reference-3.png` (pravý sloupec koláže: světlá varianta nahoře, tmavá dole)  
**Rozsah:** vizuální úprava nástěnky v MAUI; bez změny její funkcí a navigace

![Reference Medical Teal – světlý a tmavý režim](../design/reference-3.png)

## Záměr

Převzít z reference svěží klinický vzhled s tyrkysovou a smaragdovou paletou. Světlý režim má působit čistě a vzdušně, tmavý jako hluboký zelenomodrý povrch. Barevné rychlé akce mají být rozlišitelné na první pohled, ale text a ovládací prvky musí zůstat dobře čitelné.

Tento návrh se vztahuje ke **třetímu sloupci** koláže (Medical Teal / Teal). Hodnoty barev níže jsou přibližné, odečtené z obrázku; implementaci slaď s existujícími design tokeny a kontrastem v aplikaci.

## Rozvržení nástěnky

Zachovej existující funkce, vazby a navigaci obrazovky. Vizuální hierarchii uspořádej takto:

1. **Horní lišta:** ikona aplikace, název „Nástěnka“, hledání a nastavení. Jemný teal podklad nebo přechod může navazovat na pozadí, nesmí snižovat kontrast titulku.
2. **Rychlé akce:** čtyři stejně velké dlaždice pro Rozpis, Akutní, Kontakty a Oznámení. Každá má vlastní jemně tónovaný povrch, výraznou ikonu, krátký popisek a zachovaný počet nepřečtených/položek jako badge.
3. **Stav mého sálu:** široká zvýrazněná karta s ikonou nebo existující fotografií, názvem, stavovou tečkou a textem aktuálního stavu. Celá karta zůstává přístupnou akcí, pokud jí tak odpovídá stávající implementace.
4. **Pracovní zkratky:** řádkové karty pro Rozpis pracovišť (Opicentrum), Robotickou operativu a Odpolední směny. Zachovej barevné vodítko vlevo, ikonu, popisek a šipku.
5. **Filtry a přehledy:** stávající filtry Vše, Důležité, Nepřečtené a Chat jako zaoblené segmentové přepínače. Níže systémové a rozpisové souhrny ve dvou kartách.
6. **Spodní navigace:** zachovej současné cíle a badge; aktivní položku označ teal barvou a jemným podtržením/indikátorem.

## Vizuální jazyk

| Prvek | Světlý režim | Tmavý režim |
|---|---|---|
| Pozadí stránky | světlá mátová, přibližně `#E5F8F3` | hluboká zelenomodrá, přibližně `#062F32` |
| Karty | bílá až lehce mátová, přibližně `#F8FFFD` | tmavý teal, přibližně `#0B4547` |
| Hlavní akcent | smaragd/teal, přibližně `#009F8A` | jasný mint-teal, přibližně `#19D3B0` |
| Text | tmavá námořnická, přibližně `#102E3A` | téměř bílá, přibližně `#E9FFFA` |
| Jemný okraj | průsvitný teal nebo `#CDEDE5` | tlumený teal, přibližně `#176566` |

- Použij zaoblené karty a dlaždice (orientačně 16–22 dp); ponech konzistentní rozestupy.
- Použij měkké stíny jen tam, kde pomáhají oddělit kartu od pozadí. V tmavém režimu dávej přednost rozdílu povrchů a jemnému okraji před silným stínem.
- Dekorativní vlny, gradienty a zdravotnické motivy z reference používej střídmě v horním záhlaví. Nedávej text ani ovládání na rušný vzor.
- Barvy ikon rychlých akcí mohou být odlišné (červená pro akutní stavy, oranžová pro kontakty, teal/modrá pro rozpis a oznámení). Barva nesmí být jediným nositelem významu; zachovej popisky a stavové texty.
- Badge pro akutní stav a nepřečtená oznámení ponech výrazné a čitelné v obou režimech.

## Implementační pokyny pro Claude

- Nejprve ověř aktuální `UiDesignSystem`, `NotificationsPage.xaml`, související view modely a navigaci; tento návrh je vizuální specifikace, nikoli přesný popis současného XAML.
- Přidej Medical Teal jako samostatnou volbu Admin preview (doporučený popisek **D · Medical Teal**), aby stávající uložené volby a presety zůstaly zachované. Nezapínej ho automaticky pro běžné role.
- Využij existující dynamické resource tokeny pro světlo/tmu a existující příkazy a bindingy. Nezdvojuj view model logiku, nepoužívej náhradní/falešná čísla z makety a neodstraň stávající funkcionalitu.
- Pokud některá část makety (např. fotka sálu, počty, zkratka) nemá odpovídające existující data nebo akci, ponech aktuální funkční obsah.
- Otestuj vizuálně světlo/tmu, úzkou šířku telefonu, badge s větším počtem a roli Viewer. Ověř sestavení cílových platforem, které změna zasáhne, a výsledky zapiš do `AI_HANDOFF.md`.

## Akceptační kritéria

- Nástěnka je rozpoznatelná podle šestikrokové hierarchie výše a přibližuje se teal variantě reference.
- Světlý i tmavý režim mají odpovídající povrchy a dostatečný kontrast; text neobsahuje pevně zakódovanou barvu nevhodnou pro jeden z režimů.
- Všechny původní navigační cíle, příkazy, stavové údaje a badge fungují beze změny.
- Nový vzhled je dostupný v Admin náhledu a nepřenáší se na neadmin role ani při náhledu role Viewer.
- Layout se vejde na telefon bez horizontálního posuvu a bez překrytí spodní navigace.
