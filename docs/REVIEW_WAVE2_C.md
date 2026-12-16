# Review wave 2 / C: extractor robustness on the user's first Windows run

Scope: `extractor/**`, `tests/extractor/**` (UnityPy 1.25.4, checked against the installed source). No Silksong
files are available here. These checks were simulated:

- The full pipeline ran on the fake install (`tests/extractor/fakegame.py`), with the install and the output in
  folders whose names contain spaces, `ř í ý`, `✓ 日本`, `(x86)` and `&`.
- stdout and stderr were replaced by strict `cp1250` `TextIOWrapper`s, with `LANG=C`, `-X utf8=0` and
  `PYTHONIOENCODING` unset.
- The trailing-quote argument that cmd.exe produces was passed in.
- The pipeline was re-run into an existing pack folder.
- A room failure was injected, and so were NaN values in a level and a crash in the music search.
- FMOD was made to fail to load (`pyfmodex` blocked).
- A truncated `libraryfolders.vdf` was used, and so was a registry path with a NUL byte.
- File descriptors and RSS were checked over 15 scene extractions: both stayed flat at 5 fds and about 270 MB.

New tests: `tests/extractor/test_bwx_review_c.py` (21 tests). The suite has 154 tests and all pass.

## Fixed

| # | Sev | File | Bug | Fix |
|---|---|---|---|---|
| 1 | **High** | `bw_extract.py` | When FMOD fails to load (antivirus quarantine of `fmod.dll`, unsupported CPU), the run silently loses every sprite and actor frame. The cause is that `UnityPy/export/__init__` imports `AudioClipConverter`, which imports `fmod_toolkit`, which imports `pyfmodex`, and pyfmodex runs `CDLL()` at import time. `Sprite.image` and `Texture2D.image` import the same package, so they fail too. Verified: with pyfmodex blocked the room came out with 0 sprites. | `prepare_unitypy_export()` imports `UnityPy.export` up front. If that fails, it puts a stub `fmod_toolkit` in place that raises only when audio is decoded. Sprites and actors keep working, and music and sounds become warnings. `--self-check` prints `fmod: loaded/UNAVAILABLE …`. |
| 2 | **High** | `bwx/log.py`, `bw_extract.py`, `validate_pack.py` | A console that cannot encode a character produced a `--- Logging error ---` traceback for every log line that contained a path. This happens on a cp852 or cp1250 console, or when stdout is redirected in the ANSI code page. Undecodable argv (surrogates) also broke the UTF-8 log file. | `make_console_safe()` sets `errors="backslashreplace"` on stdout and stderr. `SafeStreamHandler` escapes on `UnicodeEncodeError` even on streams that cannot be reconfigured. The log file is opened with `errors="backslashreplace"`. `extract.bat` sets `PYTHONIOENCODING=:backslashreplace`. |
| 3 | **High** | `bw_extract.py` (`run`, `write`) | Any exception in `finish_music`, `repair_gate_links` or `json.dump` (NaN or Infinity with `allow_nan=False`, numpy scalars) became FATAL after all rooms were extracted. No `pack.json` and no `level.json` were written. | The music and gate steps are wrapped. Each `level.json` is written on its own after `P.sanitize_floats()`, which replaces NaN and Infinity with 0 (with a warning and the `nonfinite_fixed` counter) and converts numpy scalars to Python numbers. A room that cannot be written is an error for that room only. |
| 4 | **High** | `bw_extract.py` (`extract_scene`) | The old `scenes/<Scene>` folder was deleted before the room was built. A room that failed on a re-run lost its earlier good output and dropped out of the manifest. | The room is built in `scenes/<Scene>.part`. It replaces the old folder only on success; if a file is locked, the files are copied over in place. Leftover `.part` folders are swept at start. |
| 5 | Med | `bwx/builder.py`, `bwx/unity_reader.py` | Only sprites were isolated. One odd collider, gate, enemy, PlayerData switch, water reference, GameObject or Transform raised out of `build()` or `build_graph()`, and the whole room was lost. | Each item now has its own try. Failures become a deduplicated warning, and colliders also count `colliders.failed`. |
| 6 | Med | `bw_extract.py` | cmd.exe turns `--silksong "D:\…\Hollow Knight Silksong\"` into `…Silksong"` because the backslash escapes the closing quote. Detection then fails with a confusing message. | `clean_path_arg()` strips stray quotes and blanks from `--silksong`, `--out` and `--bundle-dir`. |
| 7 | Med | `bw_extract.py` | `--scenes ..` (or a name with a separator) made `scenes/..`, which is the pack folder itself, a deletion target. | `bad_scene_name()` filters such names, and duplicates are removed. |
| 8 | Med | `bw_extract.py` | Nothing stopped `--out` from pointing into the game folder, for example when the user runs `--self-check` from inside the game folder. | `locate()` refuses an output folder inside the install before anything is written, including the index cache. A test asserts that the install tree is byte- and mtime-identical after full runs. |
| 9 | Med | `bwx/builder.py` | Without a readable `tk2dTileMap` (for example when the TypeTreeGenerator is unavailable), bounds came from terrain and gates only. Enemies and respawns outside that box made validation fail, so the run exited with code 1. The fake install showed 10 errors. | For bounds from terrain only (not the tilemap), the box also takes in enemies, the boss and respawn points, counted as `bounds_grown_for_objects`. |
| 10 | Med | `extract.bat` | Three gaps:<br>• A `.venv` whose Python was updated or removed was never rebuilt.<br>• pip ran on every start, which is slow and fails offline.<br>• A pip failure gave no hint.<br>Smaller issues:<br>• `cd /d` failed on UNC paths.<br>• Python ≥ 3.15 was not accepted through `py -3`.<br>• "Copy the folder pack" was printed after `--self-check` too. | • The venv is health-checked and recreated.<br>• Requirements install only when `requirements.txt` differs from `.venv\bw_requirements.txt`.<br>• The pip failure message names the likely causes (network or proxy, long path, Python version).<br>• `pushd` replaces `cd /d`.<br>• `py -3` with a version gate is added.<br>• Messages depend on whether `pack.json` exists.<br>• A hint is added for a folder that is not writable (Program Files).<br>The file is still ASCII-only with CRLF; a test checks this, plus that every goto has a label and that block parentheses balance. |
| 11 | Med | `bwx/steam.py` | A malformed `libraryfolders.vdf` or `appmanifest` (`IndexError` and similar), or a registry value with NUL, aborted auto-detection, because only `OSError` was caught. A `--silksong` that pointed at the `.exe` was rejected. | Parse errors skip that file or root. A file path is mapped to its folder. Default Xbox app (`X:\XboxGames`) and GOG folders are tried after Steam. |
| 12 | Low | `bw_extract.py` | An output folder that is not writable crashed with a traceback before logging started, and so did a locked `extract_log.txt`. `--self-check` did not write `self_check.txt` when `locate()` raised a non-SystemExit exception. | Each now gives a clean error, or falls back to `extract_log_<pid>.txt`. `self_check.txt` is always written. |
| 13 | Low | `bwx/pack.py` | On Windows an antivirus scanner or the indexer briefly locks just-written files, so `os.replace` of `pack.json` could fail. | `replace_retry()` retries up to 6 times with a backoff. |
| 14 | Low | `validate_pack.py`, `bwx/pack.py` | The optional `traps` list was not type-checked. A wrongly typed trap field makes Newtonsoft reject the whole `level.json`. | A `TRAP` spec is added (params must be a string-to-float dict), plus a warning for unknown trap types. |
| 15 | Low | `bwx/audio.py`, `bwx/actors.py` | A sound key from a clip named `con`, `aux`, `nul`, `comN` or `lptN` gives a Windows device file name. `actor.json` could contain a NaN literal. | Such keys get a `_` suffix. `actor.json` is passed through `sanitize_floats`. |
| 16 | Low | `bw_extract.py` | The output gave no hint about long paths or 32-bit Python. `gc.collect()` ran inside `extract_scene`'s `finally`, while that frame still held the room's UnityPy objects. | Warnings are added:<br>• when the pack folder is longer than about 129 characters and `LongPathsEnabled` is off<br>• when Python is 32-bit<br>The self-check prints the bitness and the stdout encoding. `gc.collect()` now runs in the `run()` loop after the room returns. |

## Checked, no change needed

- **UnityPy APIs:** `Environment.load_file` / `get_cab` / `find_file`, `PPtr.deref` (which calls `env.find_file` → `LazyEnvironment`), `ClassIDType` (unknown IDs do not raise), `TypeTreeGenerator.get_nodes_up` / `cache`, and the `fmod_toolkit` 0.1.3 import chain.
- **Memory and handles:** UnityPy closes bundle handles. File descriptors and RSS stay flat across scenes.
- **Exception isolation:**
  - Actors are isolated per actor and sprites per sprite.
  - Traps are isolated per trap, and the visuals and traps hooks are wrapped in `builder.build()`.
  - `export_actor(..., sounds=not --no-audio)` is wired.
- **Writes go only below `--out`:** the index cache, logs, PNGs, WAVs and JSON all go there.

## Remaining risks

1. **No real Windows run.** `extract.bat` was checked statically only (there is no cmd or wine here): ASCII, CRLF, labels, quoting and parentheses. Things to watch on the first real run:
   - the `py` launcher
   - the Store `python` stub
   - venv creation in `C:\Users\Jiří\…`
   - `fc` on the stamp file
2. **Untested on Windows:** the native libraries TypeTreeGeneratorAPI and FMOD. Both now fail soft, and `--self-check` reports `typetree generator:` and `fmod:`.
3. **Paths over 260 characters** are only warned about. Writes that fail are isolated per sprite or actor, but they still lose data. Reading a game installed on a path over 260 characters is not supported (fsspec and `open`). Extended-length `\\?\` prefixes were rejected on purpose: the code joins relative paths that use `/`.
4. **Bounds growth without a tilemap** can make a room larger than intended if Silksong parks enemies off-screen. It is counted (`bounds_grown_for_objects`) and only applies when there is no tilemap. With a tilemap, enemies outside it are still validation errors. The run then exits with code 1, but the pack is written and the mod does not check this; the `.bat` says so.
5. **`--self-check` into the same `pack` folder** overwrites `extract_log.txt` from a previous full run.
6. **Index fallback:** a bundle whose header cannot be read falls back to loading it whole with UnityPy during indexing. That is slow if many bundles are unreadable; it is a one-off and cached.
