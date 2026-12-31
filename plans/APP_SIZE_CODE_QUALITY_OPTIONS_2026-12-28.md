# Zmenšení releasu a zkvalitnění kódu — možnosti (2026-12-28)

**Hard constraint pro všechny body níže:** žádná změna nesmí ohrozit funkčnost appky ani bezpečnost (appka je o zabezpečené komunikaci — kompromitace tady váží víc než pár MB).

## Výchozí zjištění (reálná data, ne odhad)

Rozbaleny obsah staršího Windows buildu (`SecureApp-win-x64-0.1.32.zip`, 63,86 MB zip / 170 MB rozbaleně):

- **Vlastní kód appky** (`SecureApp.Presentation.dll`) = **9,95 MB** — veškeré Views, ViewModely, služby.
- **Zbytek (~160 MB) jsou cizí knihovny**: Windows SDK projekce 23,7 MB, WinUI 15,6 MB, DocumentFormat.OpenXml 15,5 MB, SkiaSharp native 11,7 MB, BouncyCastle 11,7 MB, PDF stack (qpdf+pdfium+QuestPdfSkia+PdfPig) ~26 MB, GLESv2 4,9 MB, Maui.Controls 4,85 MB, e_sqlcipher 1,77 MB, zxing 1,24 MB, fonty.
- Lokální bundlovaná "data" (`Resources/`) = 0,52 MB — zanedbatelné, většina skutečných dat appky (chaty, kontakty, duty, Opicentrum, knihovna) se už dnes stahuje z relaye.
- **Závěr: velikost releasu není způsobená objemem vlastního kódu ani lokálními daty — je to framework/native knihovny potřebné pro funkce appky (video, PDF, Excel/Office, šifrovaná DB, VPN tunel).**

Historie v `.csproj` ukazuje, že hrubé ořezy (arm64-only, framework-dependent Windows, stripnuté .pdb, odstraněný nepoužitý kamera-scanner) už proběhly. Zbývající možnosti jsou jemnější a rizikovější, proto tenhle dokument.

## Zamítnuto: dotahování kódu/oken z relaye za běhu

Appka už dnes stahuje z relaye skoro všechna reálná **data** (chaty, kontakty, duty kalendáře, Opicentrum, knihovna/Redakce — ta dokonce renderuje HTML obsah z relaye přímo, ne jako zkompilovanou stránku). Lokální `Resources/` je jen 0,52 MB — není co ušetřit.

Co appku váží, je **kód/knihovny**, ne data. Stahovat a za běhu spouštět zkompilovaný kód z relaye (aby appka byla "lehčí") by:
- ušetřilo prakticky nic na *stažených bajtech celkem* — jen posunulo stahování z instalace na první použití té funkce,
- zavedlo reálné bezpečnostní riziko: kompromitovaný/podvržený relay by mohl takhle dostat libovolný kód na všechna zařízení najednou (přímo proti hard constraintu výše).

Appka už má bezpečnou variantu podobného triku: `Xabe.FFmpeg.Downloader` stahuje `ffmpeg.exe`/`ffprobe.exe` až při prvním použití, ale jako **samostatný externí proces**, ne kód nahraný do appky — bezpečné, protože neběží uvnitř procesu appky. Stejným způsobem (externí nástroj, ne in-process kód) by šlo odložit stažení PDF stacku (~20 MB) na první reálné použití té funkce — ušetří to ale jen při prvotní instalaci, ne při každé aktualizaci (appka se aktualizuje jako celek), a stojí to další inženýrskou práci za nejistý zisk.

Vlastní UI kód appky je jen ~10 MB z 45–68 MB celkem — i kompletní předělání všech obrazovek na jeden obecný "server-driven" renderer (jako má dnes Redakce) by ušetřilo odhadem 1–2 MB za cenu přepsání toho, jak funguje úplně každá obrazovka.

**→ Nedoporučeno pokračovat, poměr přínos/riziko je špatný.**

## A) Skutečný průchod celým kódem na kvalitu/duplicity — HOTOVO (2026-12-29), žádný kód zatím neměněn

Celý zdrojový kód (~57 000 řádků v `src/`, ~9 100 v `relay/`) projet rozdělený na 8 částí (Domain, Data, ViewModels, Views/XAML, 2× feature skupiny, platformní kód, relay). Žádná úprava, jen čtení a ověřené nálezy (mrtvý kód vždy potvrzen grepem přes celé repo, ne odhadem).

**Bezpečnost/stabilita — žádný nový problém.** Žádný audit nenašel SQL injection, chybějící autorizaci, únik tajemství ani konkrétní race condition. Jediné potvrzené riziko je už dřív známé: appka používá reflexi (`EntityMaterializer` pro hydrataci entit z DB, `System.Text.Json` bez `JsonSerializerContext` v `ChatHistoryTransfer.cs` a jinde) — potvrzuje to, proč `AndroidLinkMode=Full` (bod C) nejde zapnout bez přípravy.

**Reálné nálezy, seřazené podle dopadu:**

1. **Tři služby obcházejí `RelayServiceBase` a ručně opakují HTTP/auth/JSON logiku** — `Library/HttpSharedLibraryService.cs` (441 řádků), `Library/HttpLibraryReviewService.cs` (155 řádků, vlastní komentář přiznává, že kopíruje první), `Transport/HttpRelayAdminService.cs` (379 řádků) — dohromady ~975 řádků duplicitní logiky. Je to jediné tři `Http*Service` třídy v celé appce, co nedědí ze sdíleného základu, který používá všech ostatních ~10 sourozeneckých tříd. Riziko: oprava v `RelayServiceBase` (např. obnova auth hlavičky, timeout) se k těmhle třem tiše nedostane. `HttpRelayAdminService` navíc mixuje auth zařízení s voláními přes `X-Admin-Secret`, co `RelayServiceBase` dnes neumí — potřebovalo by nejdřív drobné rozšíření základu.
2. **ViewModely (78 souborů) nemají sdílenou základnu pro busy/error vzor** — 56 výskytů `catch (Exception ex) { ErrorMessage = ... }` napříč 22 soubory bez jednotného logování (někde `AppLog.Error` je, jinde u stejného typu akce není — vypadá to nahodile, ne záměrně). Jediná výjimka je `ChatThreadViewModelBase<TItem>`, který už takhle sdílenou základnu má pro chat.
3. **`CmsEditorPage.xaml.cs` nemá ViewModel** — jediná větší stránka v appce, kde veškerá logika (load/save/crypto/video) běží přímo v code-behind, zatímco všechny ostatní content stránky (`DocumentViewerPage` apod.) to mají přes ViewModel.
4. **Duplicitní XAML pro "prázdný stav"** — téměř identický blok (`FontSize="9.5" TextColor="Gray"` + binding na `HasNo...`) zkopírovaný na 13+ místech (ChatListPage, ContactsPage, LogbookManagePage, NotificationsPage, SettingsPage, LibraryManagePage a další) místo jednoho sdíleného stylu v `Styles.xaml` — přímo proti zavedenému pravidlu "definuj jednou, používej všude".
5. **`Workplace/OpicentrumSyncService.cs` (1381 řádků)** — jedna třída dělá 8 různých věcí (přihlašovací údaje, fetch/push rozpisu, Volno, duty, dvě odlišné "odpolední" logiky, úklid). Žádné vnitřní členění (partial/regiony).
6. **Relay: `Program.cs` (3429 řádků) a `RelayDatabase.cs`+partials (4202 řádků)** — dva "god-soubory", co drží ~90 endpointů / 30+ feature oblastí v jednom místě. Čistě organizační, bez dopadu na bezpečnost nebo funkci.
7. **`Android/NotificationsWidgetProvider.cs` (712 řádků)** — mixuje lifecycle widgetu, stav preferencí a vykreslování měsíčního kalendáře (42 buněk) v jedné třídě.
8. **Drobnosti:** `Domain/Common/Result.cs` — definovaná, nikde nepoužitá třída (potvrzeno grepem, bezpečné smazat). `NoticeBoardPage.xaml:95,98` — dvě natvrdo zapsané barvy bez `AppThemeBinding`, jediné takové místo v celém `Views/` — pravděpodobně špatný kontrast v tmavém režimu.

**Co se NEnašlo, přestože se hledalo:** žádná duplicita v Domain, žádný mrtvý kód v Data/Platforms/Relay, žádný bezpečnostní nález v Identity/Invitations/relay endpointech, žádné zkřížené PDF/BouncyCastle duplicity (viz B), žádná regrese známých platformních oprav (Android klávesnice, Windows F5).

**Shrnutí A:** appka je celkově v dobrém stavu (konzistentní vrstvení, žádné bezpečnostní díry), ale má jednu opakovaně se vracející formu duplicity — nově psaný/upravovaný kód si čas od času vytvoří vlastní kopii existujícího sdíleného vzoru (HTTP volání na relay, busy/error v ViewModelech) místo použití toho, co už appka má. Nic z tohoto nezmenší velikost releasu (stejný závěr jako u B) — jde čistě o udržovatelnost a konzistenci.

## B) Audit závislostí na překryv — HOTOVO (2026-12-28), žádný kód zatím neměněn

**PDF stack (PdfPig / QuestPDF+QuestPdfSkia+qpdf / PDFtoImage+pdfium) — NENÍ překryv.** Tři different operace, každá reálně používaná:
- `PdfPig` (čistě managed) — jen EXTRAKCE textu z existujícího PDF. 2 místa: `HomeAi/DocumentTextExtractor.cs` (příloha v Domácí AI), `Translation/LocalAiLibraryTranslationService.cs` (čtení zdrojového textu k překladu).
- `PDFtoImage` (+ nativní `pdfium`) — jen RENDEROVÁNÍ stránky na obrázek, cross-platform (Android i Windows). Jediné místo: `Rendering/DocumentRenderingService.cs` — náhledy PDF/obrázek/text/spreadsheet v Knihovně.
- `QuestPDF` (+ `QuestPdfSkia`, transitivně `qpdf`, jen Windows) — jen AUTORSTVÍ nového PDF (přeložená verze dokumentu). Jediné místo: `Translation/LocalAiLibraryTranslationService.cs`.
- Verdikt: **žádná akce** — smazání kterékoli z nich = reálná ztráta funkce (čtení, náhled, nebo překlad PDF), ne úklid.

**BouncyCastle (11,7 MB) — NENÍ zbytné, nesahat.** `Data/Cryptography/BouncyCastleCryptoService.cs` ho používá na ML-KEM-768 + ML-DSA-65 (post-kvantová kryptografie, FIPS 203/204) a HKDF; `Presentation/Identity/ChatHistoryBackupService.cs` na Argon2id (odvození klíče ze e-mailu+hesla). .NET vestavěná `System.Security.Cryptography` **nemá Argon2id vůbec** a post-kvantové algoritmy má nanejvýš nově a nejistě napříč Android/Windows zároveň. Nahrazení by bylo reálné bezpečnostní riziko za nejistý/žádný přínos velikosti — **proti zadání, zavrženo bez dalšího zkoumání.**

**DocumentFormat.OpenXml (15,5 MB) — jeden reálný nález, ale BEZ úspory velikosti.** Balíček se v kódu používá na 2 místech:
- `.docx` čtení v `HomeAi/DocumentTextExtractor.ExtractDocx` (Domácí AI přílohy) — jediný důvod, proč balíček musí zůstat; nic jiného v repu neumí číst Word dokumenty.
- `.xlsx` čtení v `Workplace/PiccRosterParser.cs` (PICC rozpis) — **toto je zbytečné**: `ExcelDataReader` (už referencovaný, MIT, lehčí) čte `.xlsx` i `.xls` a appka ho na to už používá hned vedle, ve stejné třídě `DocumentTextExtractor.ExtractSpreadsheet` o pár řádků výš. `PiccRosterParser` si sám ručně mapuje sloupce podle `CellReference` a hlaviček — to samé by šlo udělat nad `ExcelDataReader`.
- **Proč to nešetří MB:** OpenXml knihovna musí zůstat kvůli `.docx`, ať `PiccRosterParser` používá cokoli. Sjednocení je čistě úklid duplicitní logiky (dvě různé knihovny na čtení xlsx v jednom repu), ne zmenšení releasu.
- Riziko záměny: `PiccRosterParser` má netriviální logiku (detekce sloupce podle hlavičky, datum jako OLE serial i text, rozdělení sester na `+`/`,`) — převod na `ExcelDataReader` by chtěl otestovat na reálném staženém xlsx, ne jen přepsat naslepo.

### Shrnutí B
Žádná z prověřovaných závislostí nejde odstranit bez ztráty funkce. Jediný nález (PICC roster duplicitně čte xlsx jinou knihovnou než zbytek appky) je **kvalitativní úklid kódu, ne úspora velikosti** — čeká na rozhodnutí, jestli se má provést.

## C) Trimming — jen s přípravou, ne naslepo

1. Převést `System.Text.Json` na source-generated `JsonSerializerContext` (dnes appka reflexi používá všude — ověřeno, žádný `JsonSerializerContext` v repu není). Má smysl samo o sobě, nezávisle na trimmingu.
2. Teprve pak zkusit `AndroidLinkMode=Full` v samostatné větvi, projet appku živě celou (ne jen build), změřit reálnou úsporu.
3. Riziko: `sqlite-net-base` mapuje DB sloupce na vlastnosti přes reflexi — Full trimming bez výjimek může něco tiše rozbít až za běhu, ne při kompilaci.
4. Rozhodnout o nasazení až podle naměřené úspory vs. rozsahu nutného testování.

## D) Ostatní packaging

- Zkontrolovat, jestli jde Windows ZIP ještě víc dotáhnout kompresí beze změny obsahu.
- R8/ProGuard shrink na nativní AndroidX/Java vrstvě (WireGuard binding) — oddělené od IL trimmingu, nikdy nezkoušené.

## Provedené opravy z nálezů A (2026-12-29)

Build ověřen čistý po každé změně (Windows Debug+Release, Android Debug — 0 chyb, jen předexistující warningy):

1. **Smazán `Domain/Common/Result.cs`** — potvrzeno grepem přes celé repo, nikde se nepoužívala.
2. **`NoticeBoardPage.xaml`** — 2 natvrdo zapsané barvy (`#B26A00`, `#E0A800`) nahrazeny `{AppThemeBinding Light={StaticResource Warn}, Dark={StaticResource WarnDark}}` (stejný vzor, co appka používá jinde pro varovné barvy).
3. **Nový sdílený styl `EmptyStateLabel`** v `Styles.xaml`, nahrazeno 17 doslovně identických duplicit (`FontSize="9.5" TextColor="Gray"` u `HasNo...` labelů) napříč `ContactsPage`, `LogbookManagePage`, `LogbookPage`, `NotificationsPage`, `RedakcePage`, `RoomStatusPage`, `SettingsPage`, `SmartSearchPage`.
4. **Tři HTTP služby převedeny na `RelayServiceBase`** — `Library/HttpSharedLibraryService.cs`, `Library/HttpLibraryReviewService.cs`, `Transport/HttpRelayAdminService.cs`. `HttpRelayAdminService` potřeboval nejdřív drobné rozšíření `RelayServiceBase` o dvě nové chráněné metody (`CreateRequestForEndpointAsync` pro admin volání na explicitní, ne nutně uloženou adresu relaye; `CreateAdminSecretRequest` pro volání s `X-Admin-Secret` hlavičkou místo device-auth) — zdokumentováno přímo v kódu. Chování všech metod zůstalo beze změny (stejné status-code větve, stejné chybové hlášky), jen odstraněna duplicitní HTTP/JSON/auth logika (~1300 řádků zredukováno na sdílenou základnu).

## Provedené opravy — bod 9 (2026-12-29)

9. **`NotificationsWidgetProvider.cs` rozdělen na dva partial soubory** — `NotificationsWidgetProvider.cs` (lifecycle, preferences-backed mode/offset stav, `RefreshAsync` načítání dat) a nový `NotificationsWidgetProvider.Rendering.cs` (čisté vykreslování: `ApplyMode`, `ApplyCalendarAsync`, `ApplyDay`, `CalendarFill`/`CalendarRank`/`DutyDayTitle`/`ToAndroidColorInt` a jejich podpůrná pole/konstanty). Čistě organizační — žádná metoda ani logika se nezměnila, jen přesun mezi soubory `partial class`. Build ověřen čistý (Android Debug, 0 chyb).

   Při první realizaci jsem omylem poškodil kódování souboru přes PowerShell `Set-Content` (české znaky se změnily na mojibake) — zjištěno hned při kontrole, soubor vrácen přes `git checkout` na poslední commit a rozdělení uděláno znovu čistě přes Edit/Write nástroje, bez PowerShellu na zápis. Žádná ztráta dat, jen zdržení.

## Provedené opravy — bod 7 (2026-12-31)

7. **`OpicentrumSyncService.cs` (1584 řádků) rozdělen na 4 tematické partial soubory + odlehčený hlavní soubor** — `OpicentrumSyncService.cs` (395 ř.: přihlašovací údaje, hlavní `SyncAsync` orchestrace, sdílené HTTP/login helpery, sdílené regexy), `OpicentrumSyncService.Odpoledky.cs` (330 ř.: samoobslužné odpolední směny — Robotická operativa, Saly ARIM), `OpicentrumSyncService.PushNote.cs` (128 ř.: zápis poznámky do pozadavky.php), `OpicentrumSyncService.Merge.cs` (336 ř.: sloučení tří zdrojů Opicentra do místní DB, úklid zastaralých služeb), `OpicentrumSyncService.Roster.cs` (275 ř.: čtecí dotazy na rozpis/duty/volno + přesun osoby na nástěnce). Čistě organizační — žádná metoda, regex ani řetězec se nezměnily, jen přesun mezi soubory `partial class`. Build ověřen čistý (Windows Debug i Android Debug, 0 chyb).

   Při mechanickém přesunu jsem při ručním přepisování dvakrát omylem nahradil nedělitelnou mezeru (U+00A0, uvnitř `.Replace(' ', ' ')` — scraper takhle čistí HTML &nbsp; na normální mezeru) obyčejnou mezerou ve dvou nových souborech (`Merge.cs`, `Roster.cs`, 3 výskyty) — kompilátor to nezachytí (platný kód, jen jiné chování). Zjištěno při hledání příčiny, proč `Edit` nástroj hlásil "text nenalezen" na jinak identických blocích; opraveno přepisem na `'\u00A0'` (čitelnější a bezpečnější než neviditelný znak přímo ve zdrojáku, chováním identické). Zbytek hlavního souboru, co obsahoval stejný neviditelný znak, byl kvůli tomu odstraněn bezpečněji přes přímou úpravu souboru (hledání podle textu bez problémového znaku), ne přes `Edit` nástroj.

## Bod 8 rozpracován (2026-12-31) — `RelayDatabase.cs`, `Program.cs` zatím nedotčen

`RelayDatabase.cs` (4202 ř., už měl 2 partial sourozence `Duty.cs`/`DutyOpicentrum.cs`) rozdělen zatím o 4 další tematické soubory, čistě organizačně (žádná metoda/SQL se nezměnila):
- `RelayDatabase.Invites.cs` (229 ř.) — anonymní pozvánky, jmenné pozvánky, WireGuard pickup kódy.
- `RelayDatabase.Devices.cs` (268 ř.) — admin seznam zařízení, úplná deregistrace, odstranění záznamu, reset záloh účtu.
- `RelayDatabase.Announcements.cs` (339 ř.) — admin oznámení (systémové zprávy) + archiv Oznámení (strom záložek/složek + jednotlivá oznámení).
- `RelayDatabase.DeviceAuth.cs` (165 ř.) — vytvoření zařízení, recovery token, autentizace, outbox.

Hlavní soubor klesl na **3718 řádků** — stále zbývá podstatná část: knihovna/CMS recenze (~1000 ř., největší blok), aktivace/reset hesla, directory/policy, nástěnka/PICC/Opicentrum board, app logy/logbook/kontakty/stažení dokumentů, identity/chat-history zálohy, pracoviště/room status, plain chat, remote config + privátní helpery (`OpenConnection`/`Execute`/`HashSecret`/`Format` zůstávají v hlavním souboru, sdílené všude). Build ověřen čistý po každém kroku (`dotnet build relay/SecureApp.Relay`, 0 chyb).

**`Program.cs` (2893 ř.) — ještě vůbec nezačato.** Jiná struktura (minimal API endpointy, ne jen třída) — bude potřeba jiný přístup než `partial class` (pravděpodobně extension metody seskupující endpointy podle oblasti).

Toto je výrazně větší rozsah než `OpicentrumSyncService.cs` (ten byl 1584 ř., tohle dohromady ~7000 ř.) — zastaveno tady jako rozumný checkpoint, čeká na rozhodnutí, jestli pokračovat dál teď nebo nejdřív udělat test build.

## Zbývá k rozhodnutí (vyšší náročnost/riziko, zatím neprovedeno)

5. ViewModely (78 souborů) — sjednotit busy/error vzor, 56 míst bez konzistentního logování.
6. `CmsEditorPage.xaml.cs` — chybí ViewModel, logika v code-behind.
8. Relay `Program.cs` (2893 ř., nedotčen) a zbytek `RelayDatabase.cs` (3718 ř., rozpracováno výš) — rozdělit na menší soubory, čistě organizační.

Tohle jsou větší zásahy do architektury (ne drobné opravy) — čeká na rozhodnutí uživatele, zda a v jakém pořadí pokračovat.

## Pořadí / otevřené rozhodnutí

A i B hotové, obojí jen analýza, žádný kód neměněn navíc nad rámec oprav 1-4 výš. **Závěr: velikost releasu nejde dál snížit bez ztráty funkce** (B) — zbývá jen kvalita/údržba kódu. C (trimming) až po dokončení zbylých položek A a jen ve zvláštní větvi s živým testem.
