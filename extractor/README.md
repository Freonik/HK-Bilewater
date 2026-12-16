# Bilewater level pack extractor (`bw_extract`)

Builds the **level pack** for the Hollow Knight 1.5.78 mod *Bilewater* from **your own** copy of
Hollow Knight: Silksong (Steam). The mod ships no Silksong assets; the pack is created locally and must not be
shared. Format: `docs/SPEC.md` → "Level pack format", exact JSON contract: `mod/src/Pack/PackModel.cs`.

---

## Česky – rychlý návod

1. Nainstalujte **Python 3.10 – 3.14** z <https://www.python.org/downloads/> (zaškrtněte *Add python.exe to PATH*).
2. Spusťte **`extract.bat`** (dvojklik). Při prvním spuštění vytvoří složku `.venv`, nainstaluje knihovny
   a najde Silksong ve Steamu sám (registr `SteamPath` + `libraryfolders.vdf`, pak výchozí cesty).
3. Hotový balíček je ve složce **`pack`** vedle `extract.bat`. Zkopírujte ji do
   `<Hollow Knight>\hollow_knight_Data\Managed\Mods\Bilewater\pack` (nebo cestu nastavte v globálním nastavení módu).
4. Pokud se Silksong nenajde: `extract.bat --silksong "D:\SteamLibrary\steamapps\common\Hollow Knight Silksong"`.
5. Průběh a všechna varování jsou v `pack\extract_log.txt`; na konci je souhrn po scénách a výsledek kontroly balíčku.

**Nejdřív prosím spusťte `extract.bat --self-check`** a pošlete nám `pack\self_check.txt` (krátká zpráva:
verze Unity, počet balíků, nalezené scény Shadow_*, pro jednu scénu třídy, typetree a počty bran/kolizí/nepřátel).

Užitečné volby: `--scenes Shadow_01,Shadow_18` (jen vybrané místnosti), `--no-organ` (bez Exhaust Organ:
`Dust_09`, `Organ_01`), `--no-audio` (bez hudby), `--verbose` (podrobný výpis), `--list-scenes` (jen vypíše
nalezené scény). Opakované spuštění do stejné složky
přepíše jen extrahované scény (index balíků se ukládá do `pack\.bw_index.json`); místnost, která tentokrát selže,
si ponechá data z minulého běhu. Knihovny se instalují jen při první instalaci nebo po změně `requirements.txt`
(další běhy fungují i offline). Do složky Silksongu se nikdy nic nezapisuje (`--out` uvnitř hry je odmítnuto).
Když instalace knihoven selže kvůli délce cesty, přesuňte složku extraktoru např. do `C:\BW`.

Kontrola libovolného balíčku: `python validate_pack.py <složka balíčku>`.
Testovací balíček bez dat ze Silksongu: `python make_test_pack.py --out <složka>`.

## English – quick start

1. Install **Python 3.10 – 3.14** (<https://www.python.org/downloads/>, tick *Add python.exe to PATH*).
2. Double-click **`extract.bat`**. The first run creates `.venv`, installs the requirements and auto-detects the
   Steam install (registry `SteamPath` + `libraryfolders.vdf`, then default paths).
3. The pack is written to **`pack`** next to `extract.bat`. Copy it to
   `<Hollow Knight>\hollow_knight_Data\Managed\Mods\Bilewater\pack` (or set the path in the mod's global settings).
4. Not found? `extract.bat --silksong "D:\SteamLibrary\steamapps\common\Hollow Knight Silksong"`.
5. Progress and every warning go to `pack\extract_log.txt`, ending with a per-scene summary and the pack validation.
6. Re-runs: requirements are installed only on the first run or when `requirements.txt` changed (later runs work
   offline); a broken `.venv` (Python updated) is rebuilt. A room that fails keeps the files of the last successful
   run (rooms are built in `scenes/<Scene>.part` and swapped in). Nothing is ever written into the game folder
   (`--out` inside it is refused). Console output never fails on characters the code page lacks (escaped instead).

**First run `extract.bat --self-check`** and send us `pack\self_check.txt` (`python bw_extract.py --self-check`
without `--out` writes `bw_self_check/self_check.txt`): Unity version, bundle count, which `Shadow_*`/extra scenes exist and, for one scene
(`Shadow_18`, or the first of `--scenes`), the resolved class names, typetree presence, key field names and the
gate/collider/enemy counts. Nothing is extracted.

Manual use (any OS):

```
python -m venv .venv && .venv/bin/pip install -r requirements.txt -r requirements-optional.txt
python bw_extract.py --silksong "<Silksong install dir>" --self-check   # report only, see above
python bw_extract.py --silksong "<Silksong install dir>" --out "<pack dir>" [--scenes Shadow_01,Shadow_18] [--no-organ] [--no-audio] [--verbose]
python validate_pack.py "<pack dir>"            # exit code 0 = valid
python make_test_pack.py --out "<pack dir>"     # synthetic 3-room pack, no Silksong data
```

Advanced options (`python bw_extract.py --help`): `--bundle-dir`, `--unity-version`, `--eager-deps`,
`--no-typetree-generator`, `--terrain-layer 8`, `--water-default maggot|water`, `--spike-hazard-types 2,3,4,5,9,11,12`,
`--damage-hazard-types 0,1,6,7,8,10`,
`--positive-scale-faces left|right`, `--include-dynamic-terrain`, `--music-layers-area/--music-layers-boss main|all`,
`--no-actors`, `--no-sprites`, `--script-alias FROM=TO`.

## What it does

1. Finds `Hollow Knight Silksong_Data` (Steam first, then the default Xbox app `X:\XboxGames` and GOG folders; also
   the Game Pass `Content` layout; `--silksong` may also point at the `.exe`), reads the engine version from
   `globalgamemanagers` (fallback `6000.0.50f1`) and sets `UnityPy.config.FALLBACK_UNITY_VERSION` (bundles say `0.0.0`).
2. Indexes `StreamingAssets/aa/StandaloneWindows64/**.bundle` by reading only each bundle's header/directory
   (CAB name → bundle, `BuildPlayer-<Scene>` → scene bundle). Cached in `<pack>/.bw_index.json`.
3. Per scene (default: every `Shadow_*` scene + `Bellway_Shadow`, `Dust_09`, `Organ_01` when present; `--no-organ`
   drops the last two), a **fresh UnityPy environment** loads the scene
   bundle; every PPtr into another CAB loads the owning bundle **on demand** (so the direct dependencies that are
   actually used are loaded, and only those); `gc` between scenes. MonoBehaviours without typetrees are read through
   the TypeTreeGenerator built from `Managed/*.dll` (header alignment repaired, see `bwx/ttgen.py`).
4. Walks the hierarchy of the scene file (not the `.sharedAssets` prefabs), computes full world matrices
   (position/quaternion/scale of every parent) and writes `scenes/<Scene>/level.json`:
   * **sprites**: `SpriteRenderer` (full `m_Rect` PNG, pivot = `m_Pivot`, own PPU, colour, flip, order, z) and static
     `tk2dSprite` scenery (cut from the atlas; animated tk2d objects are actors). PNGs are deduplicated by content.
     The canvas grows when a pivot lies outside the picture, so pivots are always 0..1.
   * **colliders** baked to world points: terrain = non-trigger on layer 8; Box→4-point poly (offset, size, rotation,
     lossy scale, edge radius), Polygon (one entry per path; a polygon with holes becomes closed edge loops),
     Edge (open/closed), Circle→16-gon, Composite paths. Triggers get roles (below). Enemy hitboxes are skipped;
     walls owned by an FSM/Breakable (or its parent) are role `other`.
   * **gates**: `TransitionPoint` (target scene, entry point, trigger box, `respawnMarker` position/facing; fallback
     point just inside the gate dropped onto the floor).
   * **enemies**: outermost objects with `HealthManager`; `type` = name without `(N)`/`(Clone)`; `wave` = position of
     the enemy's `BattleWave` object in `BattleScene.waves` (0-based), else from a `Wave N` ancestor under a
     `Battle…` object; inactive objects only when they belong to a wave; `Swamp Shaman` (Shadow_18) and `Phantom`
     (Organ_01, exported even when inactive) → `boss`.
   * **bounds** from `tk2dTileMap` (width × height × tile size at the TileMap position), else terrain + gates;
     everything shifted so the room starts at (0,0), padded (centred) to ≥ 29.2 × 16.6.
5. **actors**: for each enemy/boss type, the `tk2dSpriteAnimator` library (on the object or its shallowest child) →
   `actors/<Type>/actor.json` + frame PNGs (PPU corrected for the object's scale; pivot = sprite origin); animated
   children named like projectiles/effects are exported as `actors/<Type> - <Child>`.
6. **audio**: `CustomSceneManager.musicCue` → `MusicCue.channelInfos[].clip` → PCM16 WAV. The cue used by most
   scenes becomes `music["area"]`; the boss cue comes from the `MusicCue`s referenced by the boss/battle FSMs
   (prefers `Enemy Battle Grind`), else from audio-cue bundles by name. Decoding failures are warnings.
7. Repairs gate links whose Silksong target is switched at run time (`Shadow_04/left1 ↔ Dust_09/right1`, plus any gate
   whose unique partner in the pack targets it; counter `gate_relinked`), writes `pack.json` (`format` 1,
   `generator` `bw_extract`), validates the pack and prints a summary.

### Trigger role heuristic (documented on purpose)

| Role | Rule |
|---|---|
| `camera` | object has `CameraLockArea` |
| `spikes` | `DamageHero` and the path contains spike/thorn/stake, or `hazardType` ∈ `--spike-hazard-types` (default 2,3,4,5,9,11,12 = Silksong SPIKES, ACID, LAVA, PIT, SINK, RESPAWN_PIT, COAL_SPIKES → hazard respawn) |
| `damage` | `DamageHero` with `hazardType` ∈ `--damage-hazard-types` (default 0,1,6,7,8,10 = NON_HAZARD, ENEMY, COAL, ZAP, EXPLOSION, STEAM), or unknown values (warning + `assume_hazardType_unknown`) |
| `other` | `DamageHero` on a moving object (Rigidbody2D in the chain) or a projectile-like name; everything unclassified |
| `maggot` / `water` | a trigger with Silksong's `MaggotRegion` → maggot, `UnMaggotRegion` → water; else the object has `SurfaceWaterRegion`, is on layer 4, or is named like water. Decision order: (1) the region is the `surfaceWater` of a `MaggotRegion` (maggot) or `UnMaggotRegion` (water); (2) one of those components on the object, 3 ancestors or children; (3) a **bool** field whose name contains *maggot/infest*; (4) another MonoBehaviour named *Maggot*/*Infest* (not *UnMaggot*) nearby → maggot; (5) *maggot/infest/bile/muck* in the names → maggot; (6) *clean/pure/spa/bath/hot spring* → water; (7) default **maggot in `Shadow_*` scenes**, water elsewhere (`--water-default` overrides; logged as ASSUMPTION, counted `water_by_default_*`). |

## Tests

`python -m pytest tests/extractor` (from the repository root). They cover the transform/collider maths, sprite
padding/pivots, tk2d cutting, wave parsing, shifting/padding, the builder on hand-made scenes, make_test_pack +
validate_pack (incl. the contract check against `PackModel.cs`) and the extractor on real Unity files: UnityPy's
sample bundles and a public Unity WebGL 2D platformer turned into a fake Silksong install (split bundles,
`0.0.0` engine version, TypeTreeGenerator-only MonoBehaviours). Those tests skip when the samples are absent.

## Known risks

Silksong's class/field names and enum values were checked against the Silksong reference assemblies
(Silksong.GameLibs 1.2.0-silksong1.0.30000) and the gate graph against Silksong.Benchwarp; details, sources and the
CONFIRMED / REFUTED / STILL UNKNOWN table: developer notes `research/silksong_types.md`. No real Silksong *data* file was
available, so the items below remain. Every unverified step fails soft: it logs an `ASSUMPTION:` line and bumps an
`assume_*` counter in the summary; `--self-check` shows the most important ones on the user's install.

1. **Scene bundle naming** (unverified): `BuildPlayer-<Scene>` inside the bundle, else file name
   `<scene>[_hash].bundle` (counter `assume_scene_by_filename`). Use `--self-check` / `--list-scenes`.
2. **Typetrees** (unverified): whether bundles carry MonoBehaviour typetrees is unknown; without them the
   TypeTreeGenerator (Windows native DLL, untested on Windows) builds layouts from the user's `Managed/*.dll` (never
   from publicized reference DLLs). `--self-check` prints `typetree=True/False` and which key fields were readable.
   UnityPy itself is known to parse Silksong bundles (silksong-ios-port does it with the 6000.0.50f1 fallback).
3. **Class and field names: verified** for TransitionPoint, HazardRespawnMarker (Silksong uses
   `respawnFacingDirection` None/Left/Right; the bool is obsolete), HealthManager, DamageHero, CameraLockArea,
   SurfaceWaterRegion, MaggotRegion/UnMaggotRegion, CustomSceneManager (`musicCue`, `atmosCue`), MusicCue
   (`channelInfos[].clip`), BattleScene (`waves`)/BattleWave, all tk2d classes used, PlayMakerFSM,
   DeactivateIfPlayerdataFalse (Silksong added `objectToDeactivate`), TestGameObjectActivator/PlayerDataTest.
   Unresolved MonoScripts still fall back to field-set matching (signatures use the verified names).
4. **HazardType**: enum values are verified (0 NON_HAZARD, 1 ENEMY, 2 SPIKES, 3 ACID, 4 LAVA, 5 PIT, 6 COAL, 7 ZAP,
   8 EXPLOSION, 9 SINK, 10 STEAM, 11 RESPAWN_PIT, 12 COAL_SPIKES). Which of them make the game do a *hazard respawn*
   is not (method bodies are not public); the split follows the names. Tune with `--spike-hazard-types` /
   `--damage-hazard-types`; the summary prints a `hazardType_N` histogram.
5. **Maggot vs clean water** now follows `MaggotRegion`/`UnMaggotRegion`; only water regions without either fall back
   to the heuristic (`water_by_default_*`). How `MaggotRegion.overrideActive`/`mapZoneMask` change it at run time is
   not evaluated.
6. **Facing**: an enemy with x-scale +1 is assumed to face left (HK convention); `--positive-scale-faces right` flips it.
7. **Waves**: taken from `BattleScene.waves` (verified field); only when it is unreadable the `Wave N` names are used
   (counter `assume_waves_by_name`). Groal's path `Battle Scene/Wave 6 - Boss/Swamp Shaman` is verified (hk-fsms).
8. **Bounds**: `tk2dTileMap.width/height` × `tk2dTileMapData.tileSize` at the TileMap position;
   `tileOrigin` is ignored (`assume_tilemap_origin_ignored`), unreadable data means tiles of 1 unit
   (`assume_tilemap_tile_size_1`).
9. **Inactive/gated objects**: only `DeactivateIfPlayerdataFalse` (its `objectToDeactivate`, else itself) and
   `TestGameObjectActivator` are evaluated (fresh save). Objects switched by PlayMaker FSMs or the other
   `(De)ActivateIfPlayerdata*` variants keep their default state. FSM/breakable/`Gate`-owned walls are exported as
   `other`, not solid.
10. **Rendering fidelity**: sorting layers are only stored as names (the mod sorts by z + order); sliced/tiled
    sprites are stretched; shaders/blend modes, particles, lights, Mecanim animation and parallax are not exported;
    darkness cut-outs and mask objects are skipped. Tight-packed sprites rely on UnityPy's mesh rendering.
11. **Actors**: clip names, the actor's scale and which child holds the animator are guesses; projectiles/effects are
    exported only when an animated child has a projectile-like name.
12. **Music**: `CustomSceneManager.musicCue` → `MusicCue.channelInfos[].clip` is verified; which cue is the OST
    track and the boss cue search are not. FMOD decoding is untested on Windows.
13. **Respawn markers** may float above the floor (HK projects them down at run time); the validator warns when no
    terrain is within 6 units below.
14. **Dependencies/memory**: unknown how many bundles a Bilewater scene really touches (~72 direct for Tut_01).
15. **Scale**: Silksong world units are used 1:1; whether Hornet-scaled rooms feel right with the Knight is untested.
16. **Exhaust Organ**: no Bilewater gate leads to `Organ_01`; the route is `Shadow_04/left1 ↔ Dust_09/right1`,
    `Dust_09/door1,door2 ↔ Organ_01/left1,left2` (Benchwarp). Both ends of the first link are switched at run time,
    so the extractor relinks them (`gate_relinked`). `Dust_09/left2` (Dust maze) and `Organ_01/left3` (Library_12)
    stay external and are sealed by the mod.
