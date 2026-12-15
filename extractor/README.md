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

Užitečné volby: `--scenes Shadow_01,Shadow_18` (jen vybrané místnosti), `--no-audio` (bez hudby),
`--verbose` (podrobný výpis), `--list-scenes` (jen vypíše nalezené scény). Opakované spuštění do stejné složky
přepíše jen extrahované scény (index balíků se ukládá do `pack\.bw_index.json`).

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

Manual use (any OS):

```
python -m venv .venv && .venv/bin/pip install -r requirements.txt -r requirements-optional.txt
python bw_extract.py --silksong "<Silksong install dir>" --out "<pack dir>" [--scenes Shadow_01,Shadow_18] [--no-audio] [--verbose]
python validate_pack.py "<pack dir>"            # exit code 0 = valid
python make_test_pack.py --out "<pack dir>"     # synthetic 3-room pack, no Silksong data
```

Advanced options (`python bw_extract.py --help`): `--bundle-dir`, `--unity-version`, `--eager-deps`,
`--no-typetree-generator`, `--terrain-layer 8`, `--water-default maggot|water`, `--spike-hazard-types 2,3,4,5`,
`--positive-scale-faces left|right`, `--include-dynamic-terrain`, `--music-layers-area/--music-layers-boss main|all`,
`--no-actors`, `--no-sprites`, `--script-alias FROM=TO`.

## What it does

1. Finds `Hollow Knight Silksong_Data` (also the Game Pass `Content` layout), reads the engine version from
   `globalgamemanagers` (fallback `6000.0.50f1`) and sets `UnityPy.config.FALLBACK_UNITY_VERSION` (bundles say `0.0.0`).
2. Indexes `StreamingAssets/aa/StandaloneWindows64/**.bundle` by reading only each bundle's header/directory
   (CAB name → bundle, `BuildPlayer-<Scene>` → scene bundle). Cached in `<pack>/.bw_index.json`.
3. Per scene (default: every `Shadow_*` scene + `Bellway_Shadow`), a **fresh UnityPy environment** loads the scene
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
   * **enemies**: outermost objects with `HealthManager`; `type` = name without `(N)`/`(Clone)`; `wave` from a
     `Wave N` ancestor under a `Battle…` object (0-based); inactive objects only when they belong to a wave;
     `Swamp Shaman` → `boss`.
   * **bounds** from `tk2dTileMap` (width × height × tile size at the TileMap position), else terrain + gates;
     everything shifted so the room starts at (0,0), padded (centred) to ≥ 29.2 × 16.6.
5. **actors**: for each enemy/boss type, the `tk2dSpriteAnimator` library (on the object or its shallowest child) →
   `actors/<Type>/actor.json` + frame PNGs (PPU corrected for the object's scale; pivot = sprite origin); animated
   children named like projectiles/effects are exported as `actors/<Type> - <Child>`.
6. **audio**: `CustomSceneManager.musicCue` → `MusicCue.channelInfos[].clip` → PCM16 WAV. The cue used by most
   scenes becomes `music["area"]`; the boss cue comes from the `MusicCue`s referenced by the boss/battle FSMs
   (prefers `Enemy Battle Grind`), else from audio-cue bundles by name. Decoding failures are warnings.
7. Writes `pack.json` (`format` 1, `generator` `bw_extract`), validates the pack and prints a summary.

### Trigger role heuristic (documented on purpose)

| Role | Rule |
|---|---|
| `camera` | object has `CameraLockArea` |
| `spikes` | `DamageHero` and the path contains spike/thorn/stake, or `hazardType` ∈ `--spike-hazard-types` (default 2,3,4,5 = HK spikes/acid/lava/pit → hazard respawn) |
| `damage` | `DamageHero` with `hazardType` 1 (or unknown values, with a warning) |
| `other` | `DamageHero` on a moving object (Rigidbody2D in the chain) or a projectile-like name; everything unclassified |
| `maggot` / `water` | object has `SurfaceWaterRegion`, is on layer 4, or is named like water. Decision order: (1) a field of the water component whose name contains *maggot/infest* (bool) decides; (2) a MonoBehaviour named *Maggot*/*Infest* on the object, 3 ancestors or children → maggot; (3) *maggot/infest/bile/muck* in those names → maggot; (4) *clean/pure/spa/bath/hot spring* → water; (5) default **maggot in `Shadow_*` scenes** (Bilewater's water is infested, e.g. the Groal arena pool is a plain `Surface Water Region`), water elsewhere; `--water-default` overrides. The summary counts `water_by_default_*`. |

## Tests

`python -m pytest tests/extractor` (from the repository root). They cover the transform/collider maths, sprite
padding/pivots, tk2d cutting, wave parsing, shifting/padding, the builder on hand-made scenes, make_test_pack +
validate_pack (incl. the contract check against `PackModel.cs`) and the extractor on real Unity files: UnityPy's
sample bundles and a public Unity WebGL 2D platformer turned into a fake Silksong install (split bundles,
`0.0.0` engine version, TypeTreeGenerator-only MonoBehaviours). Those tests skip when the samples are absent.

## Known risks

Nothing here could be checked against real Silksong files (none were available). These assumptions can only be
verified on a real install; the log/summary is designed to show when one fails.

1. **Scene bundle naming**: scenes are found by the `BuildPlayer-<Scene>` file inside the bundle, else by file name
   `<scene>[_hash].bundle`. If Addressables names them differently, use `--list-scenes` and report the log.
2. **Typetrees**: whether Silksong bundles carry MonoBehaviour typetrees is unknown. Without them the
   TypeTreeGenerator (Windows native DLL, untested on Windows) builds layouts from `Managed/*.dll`; its header-flag
   repair was verified only with stand-in DLLs.
3. **Class and field names** are HK 1.5.78 / research names: `TransitionPoint{targetScene, entryPoint, respawnMarker,
   alwaysEnterLeft/Right}`, `HazardRespawnMarker.respawnFacingRight`, `HealthManager`, `DamageHero{damageDealt,
   hazardType}`, `CameraLockArea`, `SurfaceWaterRegion`, `CustomSceneManager.musicCue`, `MusicCue.channelInfos[].clip`,
   `tk2dSprite{collection,_spriteId,_color,_scale}`, `tk2dSpriteAnimator.library`, `tk2dSpriteAnimation.clips[]`,
   `tk2dSpriteCollectionData{spriteDefinitions[positions,uvs,materialId], textures, materials, premultipliedAlpha}`,
   `tk2dTileMap{width,height,data→tileSize}`, `PlayMakerFSM`, `DeactivateIfPlayerdataFalse`, `TestGameObjectActivator`.
   Unresolved MonoScripts fall back to field-set matching.
4. **HazardType values**: Silksong's enum differs from HK (it has `ENEMY`); `2` is assumed to be spikes and 3/4/5
   hazard-respawn types. The summary prints a `hazardType_N` histogram; tune `--spike-hazard-types`.
5. **Maggot vs clean water** is a heuristic (table above). No Silksong field is known that marks infested water.
6. **Facing**: an enemy with x-scale +1 is assumed to face left (HK convention); `--positive-scale-faces right` flips it.
7. **Waves**: gauntlet enemies are expected under `Battle Scene/Wave N…` (N 1-based, `Wave 6 - Boss`), converted to
   0-based by subtracting the smallest N of that battle. The boss object name must be `Swamp Shaman`.
8. **Bounds**: `tk2dTileMap.width/height` are assumed to be in tiles of `data.tileSize` (1 unit in HK), at the
   TileMap object's position.
9. **Inactive/gated objects**: only `DeactivateIfPlayerdataFalse` and `TestGameObjectActivator` are evaluated (fresh
   save). Objects switched by PlayMaker FSMs keep their default state, so before/after variants may both appear.
   FSM/breakable-owned walls (breakable walls, battle gates, the dropped bridge) are exported as `other`, not solid.
10. **Rendering fidelity**: sorting layers are only stored as names (the mod sorts by z + order); sliced/tiled
    sprites are stretched; shaders/blend modes, particles, lights, Mecanim animation and parallax are not exported;
    darkness cut-outs and mask objects are skipped. Tight-packed sprites rely on UnityPy's mesh rendering (the offset
    is derived from the mesh vertex bounds).
11. **Actors**: clip names, the actor's scale (PPU divided by the first instance's scale) and which child holds the
    animator are guesses; projectiles/effects are exported only when an animated child has a projectile-like name.
12. **Music**: the area cue is the most common `musicCue` of the extracted scenes; the boss cue is searched in the
    boss/battle FSMs (`Enemy Battle Grind` preferred) and then in bundles named `*audiocue*`. FMOD decoding
    (`fmod_toolkit` Windows DLL) is untested on Windows; the main channel only is used for the area track
    (`--music-layers-area all` mixes every layer). Cues are not verified to be the OST tracks.
13. **Respawn markers** may float above the floor (HK projects them down at run time); the validator warns when no
    terrain is within 6 units below.
14. **Dependencies/memory**: unknown how many bundles a Bilewater scene really touches (research: ~72 direct for
    Tut_01). Bundles are loaded on demand and released per scene; very large tk2d atlases are cached (6 at most).
15. **Scale**: Silksong world units are used 1:1; whether Hornet-scaled rooms feel right with the Knight is untested.
