# Bilewater pro Hollow Knight

Mod pro **Hollow Knight 1.5.78** (Modding API v77, Lumafly / Scarab), který do hry přidává oblast **Bilewater**
z *Hollow Knight: Silksong*: místnosti, hudbu, červí vodu, nepřátele, arénu s 5 vlnami a bosse **Groala (the Great)**.

> **Mod neobsahuje žádné soubory ze Silksongu.** Grafiku, kolize a hudbu si vytáhneš ze své vlastní (Steam) kopie
> Silksongu přiloženým extraktorem. Vytvořený `pack` proto nesdílej.

## Instalace

1. V Lumafly/Scarab nainstaluj **Modding API** (HK 1.5.78).
2. Zkopíruj `Bilewater.dll` do `<Hollow Knight>\hollow_knight_Data\Managed\Mods\Bilewater\`.
3. Vytvoř level pack:
   - **Skutečný Bilewater:** nainstaluj Python 3.10+ (zaškrtni *Add to PATH*), spusť `extractor\extract.bat`.
     Silksong ve Steamu najde sám. Výsledná složka `extractor\pack` → zkopíruj do `...\Mods\Bilewater\pack`.
   - **Rychlý test bez Silksongu:** `python extractor\make_test_pack.py --out "<...>\Mods\Bilewater\pack"`
     (3 jednoduché barevné místnosti se všemi mechanikami – na ověření, že mod funguje).
4. Spusť hru. Vchod je v **Royal Waterways, místnost `Waterways_01`** (pod poklopem z City of Tears): dveře do Bilewater,
   vstoupíš stiskem **nahoru**. Přesná pozice dveří se zapíše do `ModLog.txt`.

## Co mod dělá

| Věc | Chování v HK |
|---|---|
| Místnosti | Postavené za běhu z packu (`BW_Shadow_01` …), propojené brány podle Silksongu. Brány vedoucí mimo Bilewater jsou zazděné, kromě vstupní (zpět do Waterways). |
| Červí voda | Místo Silk: při vstupu −11 SOUL a dalších −11 každých 1,5 s, blokuje získávání SOUL. Čistí ji 3 s v čisté vodě, odpočinek u pramene (místo lavičky), odchod z Bilewater nebo smrt. |
| Lavičky | V Bilewater nejsou respawn body (HK by nedokázal načíst vlastní scénu). Lavička = pramen, který vyléčí a vyčistí. Po smrti se objevíš u poslední normální lavičky, stín u dveří ve Waterways. |
| Nepřátelé | Stilkin, Stilkin Trapper, Swamp Squit, Miremite, Bloatroach, Slubberlug, Mothleaf Lagnia, Muckroach – chování podle Silksongu (viz `docs/ENEMIES.md`). |
| Phantom | Exhaust Organ (`Organ_01`, přes `Dust_09`): Phantom podle jejího FSM ze Silksongu (výpady, hod jehly, Cross Stitch, Lightfall, zuřivost s mlhou), na 0 HP ji odrazíš kouzlem. Odměna **+1 Pale Ore**. Viz `docs/PHANTOM.md`. |
| Pasti | Nástražné dráty, vrhače kůlů, houpací koule s bodáky, rozpadající se plošiny, falešná lavička (`docs/TRAPS.md`). |
| Groal | Aréna `Shadow_18`: 5 vln, falešný konec, Groal (650 HP, 2. fáze od 60 %): plivání, nasátí a polknutí (vymačkáš se 4 stisky, zevnitř můžeš sekat), ponoření s přivoláním / ostnatou koulí, stagger, ve 2. fázi ohnivé koule. Odměna **+1 charm notch**. Viz `docs/BOSS.md`. |

## Mapa

V místnostech Bilewater ukáže rychlá mapa (podržení tlačítka mapy) **vlastní mapu Bilewater** místo mapy Waterways:
nadpis „Bilewater“, jen už navštívené místnosti (uložené v savu), aktuální místnost zvýrazněná, živá značka rytíře
a značky: východ do Waterways (zelený oblouk), pramen (modrý kosočtverec), Groal (červený kruh, po porážce přeškrtnutý).
Rozložení místností se počítá z propojení bran (Silksong nemá společné souřadnice), takže nemusí přesně sedět
s mapou Silksongu; místnosti nepropojené se vstupem jsou v samostatné řadě dole.

- Rytíř vytáhne mapu jako normálně (potřebuješ předmět mapy, `hasMap`); bez něj se mapa Bilewater ukáže i tak
  po podržení tlačítka, když stojíš na zemi.
- Mapa zmizí po puštění tlačítka, zásahu, smrti, pauze nebo přechodu do jiné místnosti.
- Mapa v inventáři zůstává vanilková (Bilewater v ní není); kompas se v Bilewater nezobrazuje na špatném místě
  a značka stínu ukazuje na Waterways, kde stín opravdu je.
- Mimo Bilewater se nic nemění. Podrobnosti a důkazy: `docs/MAP.md`.

## Nastavení

### Ve hře

**Možnosti → Mods → Bilewater Options** (anglicky, písmo HK nemá všechna česká písmena). Změna se projeví hned
a hned se i uloží:

| Položka | Hodnoty | Kdy se projeví |
|---|---|---|
| Enemy HP | 50 % – 200 % | u nepřátel, kteří se objeví od teď (další místnost) |
| Boss HP | 50 % – 200 % | při dalším objevení bosse |
| Map without map item | Off / On | mapa Bilewater i bez koupené mapy (výchozí On) |
| Debug log | Off / On | hned (podrobný log do `ModLog.txt`) |
| Debug tools | Off / On | ladicí překryv a warp mezi místnostmi |
| Waterways door | Auto / Custom x, y | volba **Auto** smaže ruční pozici dveří (při příštím načtení Waterways) |
| Pack | jen ke čtení | stav packu: `OK, N rooms` / `Missing` / `N errors` (detail pod položkou a v `ModLog.txt`) |

Ručně zadaná hodnota HP (např. 3.0 v JSONu) se v menu objeví jako další volba a nepřepíše se, dokud ji nezměníš.

### Soubor

`%USERPROFILE%\AppData\LocalLow\Team Cherry\Hollow Knight\BilewaterMod.GlobalSettings.json` (vznikne po prvním
ukončení hry nebo první změně v menu). Soubor upravuj jen při vypnuté hře – při ukončení ho hra přepíše:

| Klíč | Význam |
|---|---|
| `PackPath` | Jiná složka packu (prázdné = `Mods\Bilewater\pack`) |
| `WaterwaysScene`, `WaterwaysDoorX/Y` | Kde jsou dveře (NaN = automaticky) |
| `EntryScene`, `EntryGate` | Do které místnosti / brány dveře vedou |
| `EnemyHpScale`, `BossHpScale` | Násobič HP (1.0 = jako v Silksongu) |
| `MapWithoutMapItem` | Mapa Bilewater i bez mapy z obchodu (`true`) |
| `DebugLog` | Podrobný log do `ModLog.txt` |
| `DebugTools` | Ladicí nástroje ve hře |

## Stav a známá rizika – čti prosím

Kód se kompiluje proti skutečným DLL HK 1.5.78 + API v77 bez chyb a varování, prošel automatickými testy
(370 core, 65 nepřátelé, 238 extraktor, kontrola IL patche, fuzz 4000 náhodných packů bez chyby) a sedmi nezávislými review
(`docs/REVIEW_*.md`). **Ve hře ale zatím nebyl spuštěn** – nikdo z nás
nemá v tomhle prostředí HK ani Silksong. Nejpravděpodobnější místa, kde se něco ukáže až při hraní:

- Extraktor na skutečných souborech Silksongu (Unity 6) – testován jen na veřejných Unity souborech. Nejdřív spusť
  `extract.bat --self-check` a pošli `pack\self_check.txt`, potom celou extrakci a `pack\extract_log.txt`.
- Pozice dveří ve Waterways_01 (dá se přepsat v nastavení) a vzhled místností (pořadí vrstev).
- Hodnoty označené v kódu `// TUNE:` (dosahy, poškození, časování, kde výzkum neměl přesná čísla).

**Když něco nefunguje:** pošli `ModLog.txt` (`%USERPROFILE%\AppData\LocalLow\Team Cherry\Hollow Knight\ModLog.txt`) a případně
`extract_log.txt`, nebo založ issue.

## Vývoj

- `mod/` – C# zdrojáky (C# 7.3, net472). Linux: `mod/build.sh` (mono mcs, proměnná `REFS` = složka s HK DLL).
  Windows: `dotnet build mod/Bilewater.csproj -p:HKManaged="<HK>\hollow_knight_Data\Managed"`.
- `extractor/` – Python extraktor (UnityPy 1.25.4), `validate_pack.py`, `make_test_pack.py`. Viz `extractor/README.md`.
- `tests/` – `tests/core/run.sh` (mono), `python -m pytest tests/extractor`.
- `docs/SPEC.md` – architektura a formát level packu; `docs/REVIEW_*.md` – nalezené a opravené chyby.

Hollow Knight a Hollow Knight: Silksong © Team Cherry. Neoficiální fanouškovský mod.

## Ladicí nástroje

Pro testování s vlastním packem: v `Bilewater.GlobalSettings.json` nastav `"DebugTools": true` (nebo zapni volbu
v nastavení modu). Funguje to hned, bez restartu hry. Klávesy:

- **F6** – zobrazí kolize místnosti podle barev: terén bílý, bodce červené, poškození oranžové, červi žlutozelení,
  voda azurová, kamera fialová. Dále brány s názvem a cílem, body hazard respawnu, nepřátele s typem a HP, a vlevo
  nahoře pozici postavy. Kdyby čáry neseděly na místnosti, zkus **Shift+F6**.
- **F7** – menu pro přesun do libovolné místnosti Bilewateru (myší, nebo PageUp/PageDown a Enter).
- **F8** – zapíše `Bilewater_debug.txt` do stejné složky jako `ModLog.txt`. **Tenhle soubor nám prosím pošli**
  spolu s `ModLog.txt`.
- **F9** – nesmrtelnost, jen v místnostech Bilewateru. Po odchodu se sama vypne a do uložené hry se nikdy nezapíše.

Podrobnosti najdeš v `docs/DEBUG.md`.
