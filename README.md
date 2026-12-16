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

`%USERPROFILE%\AppData\LocalLow\Team Cherry\Hollow Knight\BilewaterMod.GlobalSettings.json` (vznikne po prvním spuštění):

| Klíč | Význam |
|---|---|
| `PackPath` | Jiná složka packu (prázdné = `Mods\Bilewater\pack`) |
| `WaterwaysScene`, `WaterwaysDoorX/Y` | Kde jsou dveře (NaN = automaticky) |
| `EntryScene`, `EntryGate` | Do které místnosti / brány dveře vedou |
| `EnemyHpScale`, `BossHpScale` | Násobič HP (1.0 = jako v Silksongu) |
| `DebugLog` | Podrobný log do `ModLog.txt` |

## Stav a známá rizika – čti prosím

Kód se kompiluje proti skutečným DLL HK 1.5.78 + API v77 bez chyb a varování, prošel automatickými testy
(235 testů core, 88 testů extraktoru) a dvěma nezávislými review. **Ve hře ale zatím nebyl spuštěn** – nikdo z nás
nemá v tomhle prostředí HK ani Silksong. Nejpravděpodobnější místa, kde se něco ukáže až při hraní:

- Extraktor na skutečných souborech Silksongu (Unity 6) – testován jen na veřejných Unity souborech. Pošli `pack\extract_log.txt`.
- Pozice dveří ve Waterways_01 (dá se přepsat v nastavení) a vzhled místností (pořadí vrstev, parallax se neexportuje).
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
