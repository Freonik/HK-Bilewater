# Fuzz / property testing of the Unity-free logic

Harness: `tests/fuzz/` (owner: FUZZ-QA). The first part of this file reports what the fuzzer found; all 14 bugs are
now fixed (see [Fixed](#fixed) at the end: fix, regression test, final counts).

```
tests/fuzz/run.sh                                   # 2000 iterations, seeds 1000..2999, minimise, save tests/fuzz/cases/
tests/fuzz/run.sh --iterations 300 --seed 7000 --no-minimize
tests/fuzz/run.sh --replay tests/fuzz/cases/<NN-kind> <seed>   # validator + runner output for one saved case
tests/fuzz/run.sh --iterations 2000 --seed 3000 --cases /tmp/new-cases  # findings go elsewhere
```
The saved cases are regression tests now (`tests/extractor/test_fuzz_regressions.py` replays each one): a run without
findings leaves `tests/fuzz/cases/` untouched, a run with findings replaces it (pass `--cases <dir>` to keep it).

| file | role |
|---|---|
| `tests/fuzz/gen.py` | seeded pack generator. ~1/3 "clean" packs (built to pass `validate_pack.py --strict`: 1-60 rooms, spanning-tree + random extra gate edges = cycles/parallel edges, external entry gate, PNG sprites, PCM16 music), the rest get 1-4 mutations: missing/malformed/`null`/BOM `pack.json` and `level.json`, wrong `format` (0, 2, "1", 1.5, `true`, ...), weird scene lists (null, dups, missing folders), unicode / path-traversal / Windows-reserved / empty / 300-char scene names, NaN / Infinity / 1e39 / 2^90 / negative / string / null numbers in sizes and coordinates, empty polygons, 1-point edges, 2-point polys, NaN / 3-coord / null points, giant polygons (2k-50k points), far polygons (+-1e4..3e38), far zig-zag edges, unknown shapes / roles, self-loop / dangling / external / duplicate / unclassifiable / non-string gate names and targets, gates with no external exit, missing / corrupt / truncated PNG and WAV, 24-bit / rate 0 / no data / extensible / `0xFFFFFFFF`-size / short-fmt WAV, `../` and absolute sprite and music paths, null lists, bad enemies / boss, random EntryScene/EntryGate settings. JSON is written by its own writer, so `NaN`, `Infinity`, `1e39`, big integers and raw garbage are emitted verbatim. |
| `tests/fuzz/FuzzRunner.cs` | mono console runner (compiled with the product sources, `-debug` for file:line traces; stdin/stdout JSON protocol). Per case: `PackLoader.Load` + post-conditions; `WorldPlan.Build` with the case settings, the defaults and a random setting + plan invariants; `MapLayout.Build` + layout invariants; `MapArt.Render` for every level (default and random scale / maxDim); `MapMarkers.Collect`; `WavParser.Parse` on every pack WAV and on 6 x 10 seeded valid / truncated / byte-flipped / size-patched / random WAVs with exact-decode oracles; three pack-independent probes (MapArt huge-polygon oracle, out-of-contract level lists for WorldPlan/MapLayout). Every call is timed (> 2 s = failure) and wrapped (any escaping exception = failure; exceptions swallowed by `PackLoader.Load` / `MapLayout.Build` are re-surfaced with their stack trace). |
| `tests/fuzz/fuzz.py` | driver: generate -> `validate_pack.validate()` in-process (a crash is a finding) -> runner -> cross-check -> de-duplicate by failure signature -> delta-minimise the first example of each signature (scenes, list entries, point lists, files) -> `tests/fuzz/cases/NN-<kind>/` with `case.json` (seed, detail, trace, validator and loader output, replay command). Packs with names Windows cannot check out are stored as `pack.tar` (replay extracts them). Summary JSON: `$OUT/summary.json`. |

Invariants checked: no exception escapes any call; `Ok=false` always comes with an error (loader) / a problem (plan);
no exception is silently converted into "the whole pack is invalid"; every kept level has finite size >= 29.2 x 16.6, a
safe name, finite sprites / gates / enemies / colliders; kept sprite PNG and resolved music paths stay inside the pack;
plan Ok whenever any gate exists, exactly one Entry gate, entry scene/gate exist, object names unique per scene and never
`unknown` position, every Internal gate's target scene and arrival object exist and are not the gate's own scene; layout
has one room per level, finite coordinates, no overlapping rooms (eps 0.01 + 1e-6 x magnitude), entry room present and
reachable, `Reachable` equals an independent undirected-BFS oracle; markers inside their room; MapArt output 4..maxDim
pixels per side, buffer = W x H x 4, finite positive scale, border drawn; WAV results consistent (`error` xor result,
1-8 channels, samples in [-1,1], no more samples than bytes, valid files decode bit-exactly).
Cross-check: every pack that `validate_pack.py --strict` accepts must load `Ok`, without dropping content, and produce
an Ok plan; every music WAV the validator accepts must parse in `WavParser`. The reverse direction (loader accepts what
the validator rejects) is by design (the loader repairs/ignores) and is only counted as notes.

## Run (seeds 1000..2999, 2000 iterations, ~11 min incl. minimisation)

| | count |
|---|---|
| iterations (seeds 1000..2999) | 2000 |
| clean (unmutated) packs | 708 |
| `validate_pack.py --strict` OK / non-strict OK | 811 / 875 |
| `PackLoader.Load` Ok / `WorldPlan` Ok | 1603 / 1515 |
| cases with any failure / with a failure coming from the generated pack (not from the per-case probes) | 1983 / 242 |
| distinct failure signatures (each saved, minimised, re-verified: all reproduce) | 28 |
| distinct bugs (signatures grouped by root cause) | 14 (8 product, 6 validator) |
| WAV parses (pack files + seeded valid / mutated inputs) | ~120 000 |
| slowest calls | `MapArt.Render` 9.5 s (bug 1); every other call < 0.15 s (`PackLoader.Load` 145 ms, `MapLayout.Build` 3 ms, `WorldPlan.Build` 2 ms) |

Signature -> case folder (`tests/fuzz/cases/`), count, first seeds:

| case | signature | count | seeds |
|---|---|---|---|
| 01 | `oracle:wav-oversized-data-size-ffffffff` | 1966 | every seed (probe) |
| 02 | `oracle:art-huge-poly-not-filled` | 569 | 1000, 1003, 1005 (probe) |
| 03 | `exception:api:WorldPlan.Build(raw list):KeyNotFoundException@WorldLogic.cs:219` | 182 | 1002, 1022, 1034 |
| 04 | `xcheck:validator-ok-wav-rejected:corrupt chunk size` | 16 | 1002, 1224, 1405 |
| 05 | `exception:api:WorldPlan.Build(raw list):NullReferenceException@WorldLogic.cs:159` | 404 | 1004, 1008, 1010 |
| 06 | `validator-crash:TypeError@validate_pack.py:245` | 17 | 1007, 1381, 1519 |
| 07 | `portability:scene-name-invalid-on-windows` | 28 | 1010, 1074, 1110 |
| 08 | `validator-crash:error@validate_pack.py:30` | 16 | 1017, 1144, 1206 |
| 09 | `security:music-outside-pack` | 14 | 1028, 1148, 1185 |
| 10 | `swallowed:PackLoader.Load:ArgumentException@PackLoader.cs:143` | 13 | 1038, 1051, 1267 |
| 11 | `xcheck:strict-ok-but-loader-drops:Invalid scene name in pack.json` | 20 | 1044, 1046, 1399 |
| 12 | `xcheck:strict-ok-but-load-fails:No usable scene in the pack.` | 5 | 1059, 1078, 1390 |
| 13 | `xcheck:strict-ok-but-load-fails:pack.json is empty.` | 5 | 1090, 1435, 1438 |
| 14 | `xcheck:validator-ok-wav-rejected:bad sample rate N` | 13 | 1091, 1259, 1401 |
| 15 | `security:sprite-png-outside-pack` | 17 | 1117, 1181, 1486 |
| 16 | `xcheck:validator-ok-wav-rejected:fmt chunk too short` | 15 | 1124, 1244, 1260 |
| 17 | `xcheck:validator-ok-wav-rejected:no data chunk` | 20 | 1127, 1185, 1192 |
| 18 | `validator-crash:error@validate_pack.py:42` | 2 | 1132, 2916 |
| 19 | `validator-crash:AttributeError@validate_pack.py:241` | 20 | 1143, 1292, 1389 |
| 20 | `validator-crash:TypeError@validate_pack.py:150` | 8 | 1200, 1252, 1977 |
| 21 | `validator-crash:TypeError@validate_pack.py:246` | 10 | 1584, 2086, 2134 |
| 22 | `xcheck:strict-ok-but-loader-drops:...invalid size NxInfinity, scene skipped.` | 3 | 1595, 2498, 2715 |
| 23 | `slow:MapArt.Render` | 6 | 1738, 1752, 2386 |
| 24 | `slow:MapArt.Render(px,max)` | 7 | 1738, 1752, 1970 |
| 25 | `slow:api:MapArt.Render(raw)` | 6 | 1738, 1752, 2386 |
| 26, 27 | `xcheck:strict-ok-but-loader-drops:...invalid enemy dropped.` | 3 | 2096, 2283, 2900 |
| 28 | `xcheck:strict-ok-but-loader-drops:...level.json is empty, scene skipped.` | 1 | 2933 |

"Probe" signatures come from the runner's pack-independent checks and therefore show up in (nearly) every case; they
are one bug each. Cases 07 and 27 contain folder names Windows cannot check out and are stored as `pack.tar`.

By-design differences (loader accepts, validator rejects; notes, not bugs) - most frequent: missing `level.json` (loader
skips the scene), `NaN`/`Infinity` literals (Newtonsoft reads them, the loader drops the entry), level `name` != folder,
non-PCM16 music, polys with < 3 points, rooms smaller than the camera (padded), duplicate gate names (renamed), absolute
or `../` sprite paths (see bug 3), BOM-prefixed JSON (the validator cannot read it, the loader can), duplicate scene
names, "no gate leads outside the pack" (warning only; the loader then uses the first gate as entry).

## Bugs found

Line numbers: signatures carry the lines of the tree at run time; the text below uses the tree as re-checked at
14:16 (`validate_pack.py` and `bwx/pack.py` were edited by another agent during the run: crash lines 241/245/246 moved to
251/255/256). Re-check against that tree (fresh runner build + fresh validator import, all 28 saved cases): **all 14 bugs
still reproduce** (only line numbers moved; case 24 is a timing case and reproduced as `slow:MapArt.Render`).
Severity: **H** = can break or freeze the mod with a pack the shipped validator passes, **M** = wrong result / whole
pack lost for one bad entry / security, **L** = robustness or out-of-contract only.

### 1. [M] `MapArt.Render` freezes on long far-away edge/poly segments (up to 9.5 s here, 38.6 s measured with 20 000 points)
- Signatures: `slow:MapArt.Render`, `slow:MapArt.Render(px,max)`, `slow:api:MapArt.Render(raw)` - cases 23, 24, 25; seeds 1738, 1752, 1970, 2386, 2679, 2814.
- Minimal repro (`cases/23-slow_MapArt.Render`, seed 1738): one level 29.2 x 16.6 with one `terrain` `edge` collider of
  1500 points zig-zagging between x = +1e7 and x = -1e7 -> `MapArt.Render` 2.1-5 s. A 40 x 20 room with a 20 000-point
  zig-zag at +-1e6 took 38 612 ms (measured once with the runner). `validate_pack.py` only warns ("points outside the room
  bounds"), so a non-strict-valid pack freezes the game the first time the map page is drawn (`MapView.EnsureTexture`, main thread).
- Stack: none (no exception) - time is spent in `MapArt.Line`.
- Suspected cause: `mod/src/World/MapArt.cs:165-178` `Line()` walks every pixel step between the endpoints in image
  space without clipping the segment to the image; the guard at `MapArt.cs:171-172` caps a single segment at 100 000 steps,
  so the cost is `segments x 100 000` `Put` calls (all rejected by the bounds test). Clip the segment to
  `[-2, W+2] x [-2, H+2]` first (Liang-Barsky / Cohen-Sutherland), or skip segments whose bbox misses the image.

### 2. [M] One sprite with an illegal path character makes the whole pack invalid
- Signature: `swallowed:PackLoader.Load:ArgumentException@PackLoader.cs:143` - case 10; seeds 1038, 1051, 1267, 1334, 1549.
- Minimal repro (`cases/10-...`, seed 1038): `scenes/Shadow_01/level.json` with
  `"sprites": [{"png": "nul\u0000.png", "x": 1, "y": 1, "ppu": 64, "pivotX": 0.5, "pivotY": 0.5}]` -> `Ok=false`,
  error "Unexpected error while reading the pack: System.ArgumentException: Illegal characters in path."
- Stack:
  ```
  System.ArgumentException: Illegal characters in path.
    at System.IO.Path.Combine (System.String path1, System.String path2)
    at Bilewater.Core.PackLoader.ValidateLevel (...) in mod/src/Core/PackLoader.cs:143
    at Bilewater.Core.PackLoader.LoadInner (...) in mod/src/Core/PackLoader.cs:99
    at Bilewater.Core.PackLoader.Load (...) in mod/src/Core/PackLoader.cs:59
  ```
- Suspected cause: `PackLoader.cs:143` calls `Path.Combine(dir, s.Png)` outside any local try, so the exception reaches the
  catch-all in `Load` (`PackLoader.cs:59`) and the pack is rejected instead of one sprite being dropped (contradicts the
  "Never throws ... bad entries removed" contract). On Linux mono only NUL triggers it; on Windows (Unity Mono) `Path.Combine`
  also rejects `" < > |` and control characters (not reproducible here). Wrap the per-sprite path check in try/catch (or
  pre-check `Path.GetInvalidPathChars()`), count it as a bad sprite.

### 3. [M, security] Sprite and music paths may point outside the pack
- Signatures: `security:sprite-png-outside-pack` (case 15; seeds 1117, 1181, 1486), `security:music-outside-pack` (case 9; seeds 1028, 1148, 1185).
- Minimal repros: sprite `"png": "/etc/hostname"` (or `"../../../outside.png"`) is kept by `PackLoader` (seed 1117:
  "sprite png '/etc/hostname' resolves to /etc/hostname"); `pack.json` `"music": {"boss": "../outside.wav"}` with a WAV
  next to the pack folder -> `ResolveMusic("boss")` returns `<pack>/../outside.wav` (seed 1028).
- Stack: none (wrong result).
- Suspected cause: `mod/src/Core/PackLoader.cs:143` only checks `File.Exists(Path.Combine(dir, s.Png))` (absolute paths
  replace `dir`, `..` is not rejected); `PackLoader.cs:36-45` (`ResolveMusic`) the same for music. RoomBuilder / Music then
  read arbitrary files. `validate_pack.py` rejects such sprite paths (`validate_pack.py:88-89`) but **accepts** `../` music paths
  (`validate_pack.py:226` and `:247` only test `isfile(join(pack, rel))`), so music escapes pass `--strict`. Fix: require
  `Path.GetFullPath(result)` to start with the pack root (loader and validator).

### 4. [M, validator] `null` as pack.json / level.json passes `--strict`
- Signatures: `xcheck:strict-ok-but-load-fails:pack.json is empty.` (case 13; seeds 1090, 1435, 1438, 2043, 2607),
  `xcheck:strict-ok-but-loader-drops:...level.json is empty, scene skipped.` (case 28; seed 2933).
- Minimal repro: `pack.json` containing `null` -> `validate_pack.py --strict`: "OK: 0 errors, 0 warnings"; PackLoader:
  `Ok=false`, "pack.json is empty.". Same for a `level.json` containing `null` (scene silently skipped by the loader).
- Stack: none.
- Suspected cause: `extractor/validate_pack.py:58-64` `_load` returns `None` both on a parse error (error already
  recorded) and for the JSON literal `null`; callers `validate_pack.py:217` (`if man is None ... return res`) and
  `:242` (`if lv is None: continue`) treat `None` as "already reported". Return a sentinel on parse errors, or report
  "expected an object".

### 5. [M, validator] Scene names the loader refuses pass `--strict`
- Signatures: `xcheck:strict-ok-but-loader-drops:Invalid scene name in pack.json` (case 11; seeds 1044, 1046, 1399, 1404, 1489),
  `xcheck:strict-ok-but-load-fails:No usable scene in the pack.` (case 12; seeds 1059, 1078, 1390, 1514, 2770).
- Minimal repro (case 12): `"scenes": [""]` with `scenes/level.json` = `{"name": "", ...}` (empty name joins to
  `scenes/level.json`) -> validator OK, PackLoader "Invalid scene name in pack.json: '', skipped." + "No usable scene in
  the pack." Same with `x..y`, `C:x`, leading/trailing blanks, control characters.
- Suspected cause: `extractor/validate_pack.py:236-237` uses the manifest name as a folder without the
  `SceneNames.IsSafeName` rule of `mod/src/World/WorldLogic.cs:31-37`. Mirror the rule (empty, trim, `..`, `/`, `\`, `:`, < 32) in the validator.

### 6. [M, validator] Numbers beyond the float range pass `--strict` and become Infinity in the mod
- Signature: `xcheck:strict-ok-but-loader-drops:...invalid size NxInfinity, scene skipped.` - case 22; seeds 1595, 2498, 2715.
- Minimal repro (case 22): `"height": 1e39` in `scenes/Shadow_02/level.json` -> validator OK (Python float is finite);
  Newtonsoft converts to `float.PositiveInfinity`, PackLoader: "Shadow_02: invalid size 118.82xInfinity, scene skipped."
  The gate of Shadow_01 into Shadow_02 then becomes a sealed external gate.
- Suspected cause: `extractor/bwx/pack.py:51` `type_ok(..., "float")` checks `math.isfinite` but not
  `abs(v) <= 3.4028235e38` (C# `float` range). Same for every float field (coordinates, points).

### 7. [M, validator] Music WAV check is too shallow: files `WavParser` rejects pass `--strict`
- Signatures: `xcheck:validator-ok-wav-rejected:{no data chunk | bad sample rate N | fmt chunk too short | corrupt chunk size}` -
  cases 17 (seeds 1127, 1185), 14 (1091, 1259), 16 (1124, 1244), 4 (1002, 1224).
- Minimal repros: `audio/area.wav` = RIFF/WAVE with only a `fmt ` chunk (no `data`); PCM16 with sample rate 0; `fmt `
  chunk size 14/15/0 followed by data; `data` size 0xFFFFFFFF. Validator accepts each; `WavParser.Parse` -> "no data chunk",
  "bad sample rate 0", "fmt chunk too short", "corrupt chunk size" -> no music in game.
- Suspected cause: `extractor/validate_pack.py:34-45` `_wav_info` only reads the first `fmt ` chunk (and reads 16 bytes
  past a short chunk), never checks the data chunk, the rate (WavParser: 1000..384000), the fmt size or chunk sizes
  >= 2^31; also only the first 4096 bytes are scanned (a `fmt ` after a big chunk is a false "not a WAV"). Best: share
  one rule set with `mod/src/World/WavParser.cs`.

### 8. [M, validator] `validate_pack.py` crashes (traceback, no report) on six inputs
- Signatures / cases / seeds / minimal repro:
  - `validator-crash:error@validate_pack.py:30` (case 8; 1017, 1144, 1206): sprite PNG cut to 20 bytes (magic + IHDR tag present) -> `struct.error: unpack requires a buffer of 8 bytes` in `_png_size`.
  - `validator-crash:error@validate_pack.py:42` (case 18; 1132, 2916): music WAV cut inside the `fmt ` chunk -> `struct.error ... 16 bytes` in `_wav_info`.
  - `validator-crash:AttributeError@validate_pack.py:241` (now line 251; case 19; 1143, 1292, 1389): a `level.json` that is a string / list / number (`"x"`, `[]`, `5`) -> `'str' object has no attribute 'get'` in the external-gate loop (`validate_level` reported the type error, but `levels[s]` keeps the non-dict).
  - `validator-crash:TypeError@validate_pack.py:150` (case 20; 1200, 1252, 1977): gate `"name": ["left1"]` -> `unhashable type: 'list'` in `set(names)`.
  - `validator-crash:TypeError@validate_pack.py:245` (now 255; case 6; 1007, 1381, 1519): gate `"targetScene": {"a": 1}` -> `unhashable type: 'dict'` in `t in levels`.
  - `validator-crash:TypeError@validate_pack.py:246` (now 256; case 21; 1584, 2086, 2134): gate `"entryPoint": ["left1"]` -> `unhashable type: 'list'`.
- Stack (example, case 6):
  ```
  File "extractor/validate_pack.py", line 245 (now 255), in validate
      if t in levels:
  TypeError: unhashable type: 'dict'
  ```
- Suspected cause: length checks missing before `struct.unpack` (`:30`, `:42`); values whose type check already failed
  are still used (`:150`, `:251`, `:255-256`). Guard with `isinstance(..., str)` / `isinstance(lv, dict)` and length tests.

### 9. [L, validator] Empty enemy `type` passes `--strict`, the loader drops the enemy
- Signatures: `xcheck:strict-ok-but-loader-drops:...invalid enemy dropped.` - cases 26, 27; seeds 2096, 2283, 2900.
- Minimal repro (case 26): `"enemies": [{"type": "", "x": 1, "y": 1, "facingRight": false, "wave": -1}]`.
- Suspected cause: `extractor/bwx/pack.py` `ENEMY["type"]` is `"str"` (empty allowed) while `mod/src/Core/PackLoader.cs:187`
  requires a non-empty type (`PackLoader.cs:195` in the current tree). Same for an empty boss type (`PackLoader.cs:199`).

### 10. [L] `WavParser` rejects a `data` chunk size >= 2^31 (e.g. 0xFFFFFFFF of streamed WAVs)
- Signature: `oracle:wav-oversized-data-size-ffffffff` (probe, every seed; case 1, seed 1000) and part of bug 7 (case 4).
- Minimal repro: a valid PCM16 file whose `data` size field is patched to `0xFFFFFFFF` (what `ffmpeg ... -f wav -` writes to a
  pipe) -> "corrupt chunk size", although an oversize below 2^31 is accepted and truncated (`WavParser.cs:57`, "tolerate truncated files").
- Suspected cause: `mod/src/World/WavParser.cs:36-37` reads the size as signed `int` and rejects `size < 0` before the
  `data` branch; treat the size as unsigned (`uint`/`long`) and clamp it to the bytes present for `data`.

### 11. [L] `MapArt` silently drops polygons / lines whose pixel coordinates exceed +-2^31
- Signature: `oracle:art-huge-poly-not-filled` (probe; case 2; seeds 1000, 1003, 1005, ...).
- Minimal repro: 40 x 20 level with one `terrain` poly `[[-1e10,-1e10],[1e10,-1e10],[1e10,1e10],[-1e10,1e10]]` -> the room
  is drawn empty (centre pixel = Interior colour). Fills correctly up to +-1e9, fails from +-1e10 (scale 2 px/unit).
- Suspected cause: `mod/src/World/MapArt.cs:134` and `:151-152` cast `Math.Floor/Ceiling` of out-of-range doubles to `int`;
  on mono/x86 the result is `int.MinValue`, so `y1 = Min(H-1, int.MinValue)` and `xb` become negative and the loops never run
  (`MapArt.cs:171` same for `steps`, so far lines vanish). Clamp in double before casting.

### 12. [L, suspected - Windows only, emulated] `SceneNames.IsSafeName` accepts names that are not usable folders on Windows
- Signature: `portability:scene-name-invalid-on-windows` - case 7 (seed 1010, name `Shadow_01.`, stored as `pack.tar`); seeds 1074 (`q|uote"<>*?`), 1110, 1221, 1338.
- Minimal repro: a scene named `q|uote"<>*?` (or `con`, `NUL`, `Shadow_01.`) with its folder -> loads Ok on Linux.
  On Windows, `Path.Combine` at `PackLoader.cs:92-93` throws for `" < > |` (-> same swallowed-exception path as bug 2:
  whole pack rejected), device names never resolve, and a trailing `.`/blank aliases `Shadow_01`. Not reproducible on this
  Linux box; the runner flags names that would hit those rules.
- Suspected cause: `mod/src/World/WorldLogic.cs:31-37` only rejects `..`, `/`, `\`, `:` and control characters. Also
  reject `" < > | * ?`, trailing `.`/blank and reserved device names (the validator should share the rule, see bug 5).

### 13. [L, out of contract] `WorldPlan.Build` throws `NullReferenceException` when a level's `Gates` is null
- Signature: `exception:api:WorldPlan.Build(raw list):NullReferenceException@WorldLogic.cs:159` - case 5; seeds 1004, 1008, 1010 (probe on the loaded levels).
- Minimal repro: `WorldPlan.Build(new List<LevelData>{ new LevelData{Name="A", Width=40, Height=20, Gates=null} }, "", "", "W", "d")`.
- Stack:
  ```
  System.NullReferenceException: Object reference not set to an instance of an object
    at Bilewater.World.WorldPlan.Build (...) in mod/src/World/WorldLogic.cs:159
  ```
- Suspected cause: `WorldLogic.cs:159` (and the loops at `:189`, `:196`, `:208`, `:226`, `:276`, `:278`) iterate `l.Gates` without a null
  check, and `Build` has no try/catch (unlike `MapLayout.Build`). Unreachable through `PackLoader` (it normalises null lists);
  `BilewaterMod` catches it. Robustness only.

### 14. [L, out of contract] `WorldPlan.Build` throws `KeyNotFoundException` for two levels with the same name
- Signature: `exception:api:WorldPlan.Build(raw list):KeyNotFoundException@WorldLogic.cs:219` - case 3; seeds 1002, 1022, 1034.
- Minimal repro: levels `[A{Name="X", no gates}, B{Name="X", gate left1 -> Aqueduct_04}]`, no `Shadow_01` -> fallback picks B's
  gate, `objName[entryGate]` throws.
- Stack:
  ```
  System.Collections.Generic.KeyNotFoundException: The given key 'Bilewater.Pack.GateData' was not present in the dictionary.
    at Bilewater.World.WorldPlan.Build (...) in mod/src/World/WorldLogic.cs:219
  ```
- Suspected cause: the fallback loop `WorldLogic.cs:203-210` tests `byName.ContainsKey(l.Name)` instead of
  `byName[l.Name] == l`, so it can take a gate of a shadowed duplicate level that pass 1 (`:156-171`, over `byName.Values`)
  never named. Unreachable through `PackLoader` (duplicates skipped).

## What held up (0 failures in 2000 packs)

- `PackLoader.Load` never threw; apart from bug 3 nothing was swallowed; all post-conditions held (sizes padded, NaN /
  Infinity entries dropped, duplicate / unsafe scene names skipped, null lists normalised).
- `WorldPlan.Build` (through PackLoader): no exception, plan always Ok when a gate exists, exactly one Entry gate,
  unique object names, never an `unknown` gate position, every Internal gate resolves to an existing arrival object,
  self-loops always sealed - including cycles, parallel edges, duplicate gate names, dangling / missing entry points,
  random and bogus EntryScene / EntryGate settings.
- `MapLayout.Build`: no exception, no overlapping rooms, all coordinates finite (also with gates at +-3e38), entry room
  always present and reachable, `Reachable` always equal to the BFS oracle, unreachable components placed in the row
  below without overlap.
- `MapArt.Render`: never threw, output always within 4..maxDim (also for NaN / negative / 0 / 40 px-per-unit and maxDim
  0 / 8 / 2048), buffer sizes exact; only the speed and overflow issues below.
- `WavParser.Parse`: ~120 000 parses of valid, truncated, byte-flipped, size-patched and random inputs; never threw, never
  returned an unknown error text, valid PCM16 (plain, LIST chunk first, odd-sized chunks with pad byte, WAVE_FORMAT_EXTENSIBLE)
  always decoded bit-exactly; only the size >= 2^31 rule below.

## Fixed

All 14 bugs fixed at the root (product code + validator), 2026-12-16. Shared rule set: the scene-name / path rule now
lives in one place per language - `mod/src/Pack/PackPaths.cs` (`IsSafeName`, `IsSafeRelativePath`, `Resolve`,
`IsInside`; `SceneNames.IsSafeName` delegates to it) and `extractor/bwx/pack.py` (`is_safe_name`, `is_safe_rel_path`,
`resolve_inside`), with the rule table written side by side in both files' comments; `validate_pack.wav_check` is a
line-by-line mirror of `WavParser.Parse`. `tests/core/run.sh` and `tests/fuzz/run.sh` compile `Pack/PackPaths.cs` too.

Regression tests: C# in `tests/core/CoreTests.cs` `FuzzRegressionTests()` ("core"), Python in
`tests/extractor/test_fuzz_regressions.py` ("py"). In addition `test_saved_fuzz_case_fixed` replays **every** saved case
`tests/fuzz/cases/01..28` through a freshly compiled FuzzRunner + `validate_pack.validate` with the harness' own
`fuzz.classify` and asserts: no failure, no validator crash, strict-OK => loads Ok with a plan, loader rejects =>
not strict-OK, MapArt < 500 ms.

| # | bug (cases) | fix | regression tests |
|---|---|---|---|
| 1 | `MapArt.Render` freezes on far / long segments (23, 24, 25) | `MapArt.cs`: every outline segment is clipped to the image + 2 px margin with Liang-Barsky (`ClipSegment`, double maths) before stepping, so a segment costs <= W + H steps wherever it lies; fills bucket crossings per row (each edge visits only the rows it spans, far crossings clamped to +-1 px outside the image, own quicksort instead of mono's slow `Array.Sort` ranges); per-render work caps (`CrossingBudget` 100 000 crossings, `StepBudget` 300 000 line steps, `PixelLayers` 2 x image area of fills): absurd colliders are decimated to every k-th point until they fit, then skipped, and `MapImage.Simplified` is set. Opaque spans are block copies, tint spans reuse the last blended pixel. | core: 1500-pt zig-zag +-1e7 (case 23) and 20 000-pt zig-zag +-1e6 at 2 and 40 px/unit < 100 ms and still drawn; 50 000-pt random poly (terrain + water + outline) at 0.5/2/40 px, max 768/2048 < 100 ms; 40 ordinary polys never `Simplified`; py: cases 23-25 replayed |
| 2 | one sprite with an illegal path char rejects the whole pack (10) | `PackLoader.ValidateLevel`: per-sprite `PackPaths.Resolve(root, dir, png)`; an unsafe path (rooted / drive / UNC, `.` / `..` / empty segment, `"<>\|*?:` / control chars / DEL, trailing `.`/blank, device names, on every platform) drops that sprite with one warning ("N sprite entries with an unsafe png path dropped (first: ...)"); `Path.*` calls are inside `Resolve`'s try. Scene folders go through `Resolve` too. | core: 19 bad sprite paths next to a good one -> pack Ok, only the good sprite kept, warning; py: case 10 replayed, `test_sprite_paths` |
| 3 | sprite / music paths escape the pack (15, 9) | `PackPaths.Resolve`: safe relative path + `Path.GetFullPath` prefix test against the pack root (case-insensitive on Windows) for sprites, `ResolveMusic` (key and raw path, level folder and root), manifest music (warning "not a safe pack-relative path"), actor folders / frame PNGs (`ActorLibrary`) and actor sounds (`Sfx`, per entry). Validator: `resolve_inside` for sprite PNGs, actor frames / sounds, manifest music and level music. | core: `ResolveMusic` of `../outside.wav`, absolute path, level-relative escape = null, in-pack music still resolves; py: `test_music_must_stay_inside_pack`, `test_level_music_must_stay_inside_pack`, `test_sprite_paths`, `test_resolve_inside`, cases 9, 15 |
| 4 | `null` pack.json / level.json pass `--strict` (13, 28) | `validate_pack._load` returns a sentinel on parse errors; a `null` root goes through `check_fields` -> "expected an object, got NoneType". | py: `test_null_pack_json_rejected`, `test_null_level_json_rejected`, cases 13, 28 |
| 5 | scene names the loader refuses pass `--strict` (11, 12) | validator uses `P.is_safe_name` (identical rule) for manifest scenes. | py: `test_unsafe_scene_names_rejected`, `test_name_rule_table`, `test_safe_name_rule_matches_csharp` (mcs-compiled `PackPaths.IsSafeName` vs Python on 906 names), `test_safe_path_rule_matches_csharp` (94 paths), cases 11, 12 |
| 6 | floats beyond the C# float range pass (22) | `bwx/pack.py type_ok("float")`: finite and `abs(v) <= FLOAT_MAX` (3.4028235e38), huge ints (OverflowError) rejected; applies to every float field and point. | py: `test_float_range`, `test_point_beyond_float_range`, case 22 |
| 7 | music WAV check too shallow (4, 14, 16, 17) | `validate_pack.wav_check` mirrors `WavParser.Parse` exactly (whole file, unsigned chunk sizes, fmt >= 16 bytes, extensible >= 40, data chunk present, PCM, 16 bit, 1-8 ch, rate 1000..384000, >= 1 frame, same error texts) + the music rule PCM16 mono/stereo (`music_problem`); also for level music files. | py: `test_wav_check_mirrors_wavparser` (624 seeded valid / truncated / mutated / size-patched WAVs through `WavParser.Parse` and `wav_check`: same verdict, same error text, same channels / rate / frames), `test_wav_check_cases`, `test_music_wav_checked_like_wavparser`, cases 4, 14, 16, 17 |
| 8 | validator crashes on six inputs (6, 8, 18, 19, 20, 21) | length checks in `_png_size`, `wav_check` replaces `_wav_info`; non-dict levels are type errors and never enter the gate pass; gate names / targetScene / entryPoint used only when they are strings; empty gate names are errors (the loader drops them). | py: `test_truncated_png_no_crash`, `test_non_object_level_no_crash`, `test_gate_wrong_types_no_crash`, `test_any_type_anywhere_never_crashes` (13 JSON values of every type in every field position of pack.json / level.json / first list entries, 600+ packs, no exception), cases 6, 8, 18-21 |
| 9 | empty enemy / boss `type` passes (26, 27) | validator: "empty enemy type" / "empty boss type" errors (loader requires non-empty). | py: `test_empty_enemy_type_rejected`, cases 26, 27 |
| 10 | `WavParser` rejects data size >= 2^31 (1, part of 4) | `WavParser.cs` (and the copy in `Actors/Sfx.cs ParsePcm16`): chunk size read as unsigned (`long`), data length clamped to the bytes present (same as the smaller-oversize path); an oversized non-data chunk ends the chunk walk. | core: data size 0xFFFFFFFF / 0x80000000 / 0xFFFFFFFE / 1000 decode all samples; oversized fmt chunk -> "no data chunk"; py: `test_streamed_music_wav_accepted`, case 1 |
| 11 | `MapArt` drops shapes beyond +-2^31 px (2) | all pixel maths in double, clamped in double before any `int` cast (row ranges, span ends, clipped line ends). | core: room-covering rectangle at +-1e9 / 1e10 / 1e12 / 1e20 / 3e38 is filled; `ClipSegment` unit checks; py: case 2 |
| 12 | `IsSafeName` accepts Windows-unusable names (7) | `PackPaths.IsSafeName`: rejects null / empty, leading / trailing blanks (explicit list incl. NBSP, U+2000-200A, U+3000, BOM), trailing `.`, `..`, chars < 32, DEL, `"<>\|*?:/\`, device names (part before the first `.`, trailing blanks removed, ASCII upper case: CON PRN AUX NUL CONIN$ CONOUT$ COM0-9 LPT0-9 COM/LPT + superscript 1-3). | core: 31 bad / 8 good names, pack with `con`, `Shadow_02.`, `q\|u` loads with only `Shadow_01` + warning; py: name tables / C# cross-check, case 7 |
| 13 | `WorldPlan.Build` NRE on null `Gates` (5) | `WorldPlan.Build` wraps `BuildInner` (exception -> Problem "World plan failed: ...", plan not Ok); every gate list read through a null-safe `GatesOf`. | core: null-Gates level next to a gated level -> plan Ok; only null lists / null levels -> not Ok + problem; py: case 5 |
| 14 | `WorldPlan.Build` KeyNotFound for duplicate names (3) | first level of a name wins, later ones are reported ("listed twice") and ignored everywhere; gate ownership is by object identity (`owner[gate] == level`) in entry selection, fallback, classification and `ResolveEntry`. | core: `[X, X(gate)]` -> not Ok + problem, no throw; `[X, X(gate), Y(gate)]` -> entry in Y, 2 scenes; py: case 3 |

Notes: the validator stays stricter than the loader where the loader repairs (by design, see the notes above) and
non-strict mode still only WARNS about collider points outside the room (`test_out_of_room_points_still_warn_non_strict`;
MapArt no longer cares). New validator checks found nothing in the extractor's own output (`safe_name` already
produces portable names; the end-to-end extractor tests pass).

### Final counts (after the fixes)

| run | iterations | clean | `--strict` OK / non-strict OK | `PackLoader` Ok / plan Ok | failing cases | validator crashes / cross-check discrepancies |
|---|---|---|---|---|---|---|
| seeds 1000..2999 (same as above) | 2000 | 708 | 759 / 812 | 1609 / 1520 | **0** | **0 / 0** |
| seeds 3000..4999 (new) | 2000 | 687 | 754 / 824 | 1644 / 1539 | **0** | **0 / 0** |

0 distinct failure signatures in 4000 packs (before: 28 signatures / 14 bugs in 2000). Slowest calls over both runs:
`MapArt.Render` 28 ms, `MapArt.Render(px,max)` 33 ms (was 9.5 s), `api:MapArt.Render(raw)` 29 ms, `PackLoader.Load`
120 ms (packs with 50 000-point colliders), everything else < 6 ms. A separate sweep rendering every level of all 4000
packs at px 0.5 / 2 / 8 / 40 x max 768 / 2048 peaked at 43 ms.

Test suites: `hkcsc.sh` build 0 errors / 0 warnings; `tests/core/run.sh` 370 checks; `tests/il/run.sh` OK;
`tests/enemies/run.sh` 65 checks; `pytest tests/extractor` 238 passed (84 of them in `test_fuzz_regressions.py`).
