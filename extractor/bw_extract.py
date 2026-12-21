#!/usr/bin/env python3
"""bw_extract - build a Bilewater level pack for the Hollow Knight mod from YOUR OWN copy of Hollow Knight: Silksong.

usage:
  python bw_extract.py [--silksong "<Silksong install dir>"] --out "<pack dir>"
                       [--scenes Shadow_01,Shadow_18] [--no-audio] [--verbose]

Without --silksong the Steam install is auto-detected (registry SteamPath + libraryfolders.vdf, then default
paths). Nothing is downloaded or uploaded; the pack stays on your machine and must not be redistributed.
Run `python bw_extract.py --help` for all options.
"""
import argparse
import collections
import gc
import os
import re
import shutil
import sys
import time
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)      # also works with `python -I`

from bwx import log as bwlog  # noqa: E402
from bwx import pack as P  # noqa: E402
from bwx import steam  # noqa: E402
from bwx.log import LOG, REPORT  # noqa: E402

DEFAULT_PREFIXES = ("Shadow_",)
# Extra rooms of the default set, each only when its bundle exists (gate data: Silksong.Benchwarp BaseGateList.cs):
#   Bellway_Shadow  Bilewater bellway station (left1 <-> Shadow_04/right2)
#   Dust_09         Exhaust Organ exterior: the only room between Bilewater and the organ (right1 <-> Shadow_04/left1,
#                   door1/door2 <-> Organ_01/left1/left2; its left2 leads to the Dust maze and is sealed by the mod)
#   Organ_01        Exhaust Organ, Phantom boss ('Boss Scene/Phantom'); left3 <-> Library_12 is sealed by the mod
OPTIONAL_SCENES = ("Bellway_Shadow", "Dust_09", "Organ_01")
GENERATOR = "bw_extract"


def parse_args(argv=None):
    ap = argparse.ArgumentParser(prog="bw_extract", description="Build a Bilewater level pack from Silksong files.")
    ap.add_argument("--silksong", help="Silksong install folder (contains 'Hollow Knight Silksong_Data'); "
                                       "auto-detected when omitted")
    ap.add_argument("--out", help="output pack folder (e.g. ...\\Mods\\Bilewater\\pack); required except with "
                                  "--self-check (default there: ./bw_self_check)")
    ap.add_argument("--scenes", help="comma-separated scene names (default: every Shadow_* scene + Bellway_Shadow, "
                                     "Dust_09, Organ_01)")
    ap.add_argument("--no-organ", action="store_true",
                    help="default scene set without the Exhaust Organ rooms (Dust_09, Organ_01)")
    ap.add_argument("--self-check", action="store_true",
                    help="only check the install: print a short report (Unity version, bundles, Bilewater scenes, one "
                         "scene's classes/typetrees/gates/colliders/enemies) and write self_check.txt; send it to us")
    ap.add_argument("--no-audio", action="store_true", help="skip music extraction")
    ap.add_argument("--no-actors", action="store_true", help="skip enemy/boss animation export")
    ap.add_argument("--no-sprites", action="store_true", help="skip scenery sprites (colliders/gates/enemies only)")
    ap.add_argument("--verbose", "-v", action="store_true", help="print debug output (always in extract_log.txt)")
    adv = ap.add_argument_group("advanced")
    adv.add_argument("--bundle-dir", help="override the Addressables bundle folder (StreamingAssets/aa/StandaloneWindows64)")
    adv.add_argument("--unity-version", help="override the engine version (default: read from globalgamemanagers)")
    adv.add_argument("--eager-deps", action="store_true",
                     help="load every direct dependency bundle of a scene up front (default: load on demand)")
    adv.add_argument("--no-typetree-generator", action="store_true",
                     help="do not build MonoBehaviour layouts from Managed/*.dll when bundles lack typetrees")
    adv.add_argument("--terrain-layer", default="8", help="comma-separated physics layers treated as terrain (default 8)")
    adv.add_argument("--water-default", choices=("maggot", "water"),
                     help="role of water regions without a maggot/clean hint (default: maggot in Shadow_* scenes)")
    adv.add_argument("--spike-hazard-types", default="2,3,4,5,9,11,12",
                     help="DamageHero.hazardType values exported as 'spikes' (hazard respawn); Silksong HazardType: "
                          "0 NON_HAZARD 1 ENEMY 2 SPIKES 3 ACID 4 LAVA 5 PIT 6 COAL 7 ZAP 8 EXPLOSION 9 SINK 10 STEAM "
                          "11 RESPAWN_PIT 12 COAL_SPIKES; default 2,3,4,5,9,11,12")
    adv.add_argument("--damage-hazard-types", default="0,1,6,7,8,10",
                     help="DamageHero.hazardType values exported as plain 'damage'; default 0,1,6,7,8,10")
    adv.add_argument("--positive-scale-faces", choices=("left", "right"), default="left",
                     help="which way an enemy with x-scale +1 faces (HK convention: left)")
    adv.add_argument("--include-dynamic-terrain", action="store_true",
                     help="export FSM/breakable-owned walls as terrain (default: role 'other')")
    adv.add_argument("--music-layers-area", choices=("main", "all"), default="main",
                     help="area music: first cue channel only (main) or a mix of all channels")
    adv.add_argument("--music-layers-boss", choices=("main", "all"), default="all")
    adv.add_argument("--script-alias", action="append", default=[], metavar="FROM=TO",
                     help="treat MonoScript class FROM as TO (debugging aid; repeatable)")
    adv.add_argument("--list-scenes", action="store_true", help="index the bundles, list matching scenes and exit")
    return ap.parse_args(argv)


def clean_path_arg(p):
    """cmd.exe passes `--silksong "D:\\Games\\Hollow Knight Silksong\\"` as `D:\\Games\\Hollow Knight Silksong"` (the
    backslash escapes the closing quote): strip stray quotes and blanks."""
    if p is None:
        return None
    p = p.strip().strip('"').strip()
    return p or None


def path_inside(child, parent):
    """Is `child` the folder `parent` or inside it (case-insensitive on Windows, symlinks resolved)?"""
    try:
        c = os.path.normcase(os.path.realpath(child))
        q = os.path.normcase(os.path.realpath(parent)).rstrip("\\/")
    except (OSError, ValueError):
        return False
    return c == q or c.startswith(q + os.sep)


def bad_scene_name(name):
    """Scene names become folder names (scenes/<name>, deleted and rewritten): no separators, drives or dot names."""
    return (not name or name in (".", "..") or any(ch in name for ch in '/\\:*?"<>|')
            or name != name.strip() or name.endswith("."))


# a pack file path is at most ~130 characters below the pack folder (scenes/<scene>/sprites/<48>_<10>.png,
# actors/<Enemy> - <Child>/...); Windows without LongPathsEnabled fails above 259 characters
MAX_REL_PATH = 130


def windows_long_paths_enabled():
    try:
        import winreg
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, r"SYSTEM\CurrentControlSet\Control\FileSystem") as k:
            return bool(winreg.QueryValueEx(k, "LongPathsEnabled")[0])
    except Exception:
        return False


def long_path_warning(out, is_windows=None, long_paths=None):
    """Message when the pack folder is so deep that pack files may exceed MAX_PATH on Windows, else None."""
    is_windows = os.name == "nt" if is_windows is None else is_windows
    if not is_windows or len(out) + 1 + MAX_REL_PATH <= 259:
        return None
    if long_paths is None:
        long_paths = windows_long_paths_enabled()
    if long_paths:
        return None
    return (f"the pack folder path is {len(out)} characters long; files below it may exceed Windows' 260-character "
            f"limit and fail to write. Use a short folder (e.g. --out C:\\BW\\pack) or enable long paths.")


def prepare_unitypy_export():
    """Import UnityPy.export up front. Its __init__ imports AudioClipConverter -> fmod_toolkit -> pyfmodex, which loads
    the native FMOD library AT IMPORT TIME; if that fails (DLL blocked/quarantined by antivirus, unsupported CPU, ...)
    every Sprite/Texture2D export would fail too, because they import the same package. In that case fmod_toolkit is
    replaced by a stub that raises only when audio is decoded, so sprites and actors still work and music/sounds
    become warnings. Returns None when FMOD loaded, else the error text."""
    try:
        import UnityPy.export  # noqa: F401
        return None
    except Exception as e:
        err = f"{type(e).__name__}: {str(e)[:200]}"
    import types
    for m in [m for m in sys.modules if m == "fmod_toolkit" or m.startswith(("fmod_toolkit.", "pyfmodex", "UnityPy.export"))]:
        del sys.modules[m]
    stub = types.ModuleType("fmod_toolkit")

    def unavailable(*_a, **_k):
        raise RuntimeError(f"FMOD audio decoding unavailable ({err})")
    stub.raw_to_wav = stub.sound_to_wav = stub.subsound_to_wav = stub.get_pyfmodex_system_instance = unavailable
    stub.__version__ = "unavailable"
    sys.modules["fmod_toolkit"] = stub
    try:
        import UnityPy.export  # noqa: F401,F811
    except Exception as e2:      # something else is broken too: report both, let the per-object handlers cope
        err += f"; UnityPy.export still fails: {type(e2).__name__}: {str(e2)[:200]}"
    return err


def make_typetree_generator(version, data_dir):
    from bwx.ttgen import make_typetree_generator as mk
    return mk(version, os.path.join(data_dir, "Managed"))


def scene_serialized_files(bundle):
    from UnityPy.files import SerializedFile
    out = []

    def walk(f):
        for v in (getattr(f, "files", None) or {}).values():
            if isinstance(v, SerializedFile):
                out.append(v)
            elif isinstance(getattr(v, "files", None), dict):
                walk(v)
    walk(bundle)
    return out


class Extractor:
    def __init__(self, args):
        self.a = args
        self.out = os.path.abspath(args.out)
        self.levels = collections.OrderedDict()   # scene -> level dict (written at the end)
        self.scene_cues = {}                      # scene -> cue name
        self.cue_files = {}                       # cue name -> rel wav path
        self.boss_music = None
        self.actors_done = set()
        self.unity = None
        self.index = None
        self.data_dir = None
        self.ttg = None
        self.sorting = {}
        self.fmod_error = None

    # ------------------------------------------------------------------ setup
    def locate(self):
        a = self.a
        install = a.silksong
        if not install:
            LOG.info("Looking for Hollow Knight: Silksong (Steam app %s)...", steam.APP_ID)
            install = steam.auto_detect(LOG)
            if not install:
                raise SystemExit("Silksong was not found automatically. Pass --silksong \"<install folder>\" "
                                 "(the folder that contains 'Hollow Knight Silksong_Data').")
        data = steam.find_data_dir(install)
        if not data:
            raise SystemExit(f"No *_Data folder with globalgamemanagers under {install!r}. Is this the Silksong folder?")
        self.data_dir = data
        install_root = os.path.dirname(os.path.abspath(data))
        if path_inside(self.out, install_root) or path_inside(self.out, data):
            raise SystemExit(f"The output folder {self.out!r} is inside the Silksong install {install_root!r}. "
                             "The extractor never writes into the game; choose another --out folder.")
        found = steam.unity_version_found(data)
        self.unity = a.unity_version or found or steam.DEFAULT_UNITY
        if not a.unity_version and not found:
            REPORT.count("assume_unity_version")
            LOG.warning("ASSUMPTION: no engine version in globalgamemanagers, using %s", self.unity)
        import UnityPy
        UnityPy.config.FALLBACK_UNITY_VERSION = self.unity     # bundles say 0.0.0: required or nothing parses
        self.fmod_error = prepare_unitypy_export()
        if self.fmod_error:
            REPORT.warn(f"FMOD could not be loaded, music and enemy sounds are skipped: {self.fmod_error}")
        LOG.info("Game data : %s", data)
        LOG.info("Unity     : %s (UnityPy %s)", self.unity, UnityPy.__version__)
        root = a.bundle_dir or steam.bundle_root(data)
        if not root or not os.path.isdir(root):
            raise SystemExit(f"Bundle folder not found under {data!r} (expected StreamingAssets/aa/StandaloneWindows64)")
        LOG.info("Bundles   : %s", root)
        from bwx.bundles import BundleIndex
        self.index = BundleIndex(root).build(cache_path=os.path.join(self.out, ".bw_index.json"))
        if not self.index.entries:
            raise SystemExit(f"No .bundle files in {root!r}")

    def scene_list(self):
        if self.a.scenes:
            out = []
            for s in (x.strip() for x in self.a.scenes.split(",")):
                if not s or s in out:
                    continue
                if bad_scene_name(s):
                    LOG.warning("  ignoring invalid scene name %r", s)
                    continue
                out.append(s)
            return out
        names = [s for s in self.index.scenes_with_prefix(DEFAULT_PREFIXES) if not bad_scene_name(s)]
        for s in OPTIONAL_SCENES:
            if self.a.no_organ and s in ("Dust_09", "Organ_01"):
                continue
            if self.index.find_scene(s) and s not in names:
                names.append(s)
        return names

    def options(self):
        from bwx.builder import Options
        o = Options()
        o.terrain_layers = {int(x) for x in self.a.terrain_layer.split(",") if x.strip()}
        o.spike_hazard_types = {int(x) for x in self.a.spike_hazard_types.split(",") if x.strip()}
        o.damage_hazard_types = {int(x) for x in self.a.damage_hazard_types.split(",") if x.strip()} - o.spike_hazard_types
        o.water_default = self.a.water_default
        o.positive_scale_faces = self.a.positive_scale_faces
        o.include_dynamic_terrain = self.a.include_dynamic_terrain
        o.sprites = not self.a.no_sprites
        return o

    def new_env(self):
        from bwx.bundles import make_lazy_env
        return make_lazy_env(self.index, self.data_dir, self.ttg)

    # ------------------------------------------------------------------ per scene
    def extract_scene(self, scene):
        from bwx import audio as AU
        from bwx.actors import export_actor
        from bwx.builder import LevelBuilder
        from bwx.sprites import PngWriter
        from bwx.unity_reader import UnityResolver, UnityScene

        REPORT.set_scene(scene)
        t0 = time.time()
        rel, how = self.index.find_scene_how(scene)
        if not rel:
            REPORT.error("scene bundle not found")
            return False
        if how != "node":
            REPORT.count("assume_scene_by_filename")
            LOG.info("  ASSUMPTION: no BuildPlayer-%s entry, bundle chosen by file name", scene)
        LOG.info("[%s] %s", scene, rel)
        env = self.new_env()
        try:
            if not env.load_bundle_rel(rel, dependency=False):
                REPORT.error("scene bundle could not be loaded")
                return False
            bundle = env.files.get(self.index.path(rel))
            files = scene_serialized_files(bundle) if bundle is not None else []
            if not files:
                REPORT.error("scene bundle holds no serialized files")
                return False
            if self.a.eager_deps:
                for sf in files:
                    for ext in sf.externals:
                        dep = self.index.owner_of(ext.path)
                        if dep:
                            env.load_bundle_rel(dep)
            aliases = dict(x.split("=", 1) for x in self.a.script_alias if "=" in x)
            us = UnityScene(env, scene, files, REPORT, aliases)
            g = us.build_graph()
            LOG.info("  %d GameObjects, %d components", len(g.nodes), us.stats["components"])
            if us.stats["files_without_typetree"]:
                LOG.info("  scene files without typetrees: %d (MonoBehaviours need the TypeTreeGenerator)",
                         us.stats["files_without_typetree"])
            res = UnityResolver(us, self.sorting, REPORT)
            folder = os.path.join(self.out, "scenes", scene)
            # build into scenes/<scene>.part and swap it in only when the room is complete: a scene that fails this
            # time keeps the files (and manifest entry) of an earlier successful run instead of losing them
            tmp = folder + ".part"
            _rmtree(tmp)
            writer = PngWriter(os.path.join(tmp, "sprites"), "sprites")
            b = LevelBuilder(g, res, self.options(), writer, REPORT)
            level = b.build()
            _swap_folder(tmp, folder)
            self.levels[scene] = level
            self._count(level, b, writer, us)
            if not self.a.no_audio:
                self._scene_music(scene, b, res, AU)
            if not self.a.no_actors:
                for typ, nid in b.actor_nodes.items():
                    try:
                        export_actor(g, res, nid, typ, os.path.join(self.out, "actors"), self.actors_done,
                                     sounds=not self.a.no_audio)
                    except Exception as e:
                        REPORT.warn(f"actor {typ!r} export failed: {type(e).__name__}: {e}")
                        LOG.debug(traceback.format_exc())
            LOG.info("  done in %.1fs (%d bundles loaded)", time.time() - t0, len(env.bw_loaded))
            return True
        except MemoryError:
            REPORT.error("scene failed: out of memory (try --no-sprites or fewer --scenes per run)")
            return False
        except Exception as e:
            REPORT.error(f"scene failed: {type(e).__name__}: {e}")
            LOG.debug(traceback.format_exc())
            try:
                _rmtree(os.path.join(self.out, "scenes", scene) + ".part")
            except OSError:
                pass
            return False
        finally:
            del env

    def _count(self, level, b, writer, us):
        roles = collections.Counter(c["role"] for c in level["colliders"])
        REPORT.set_count("sprites", len(level["sprites"]))
        REPORT.set_count("png", writer.written)
        REPORT.set_count("png_dedup", writer.deduped)
        for r, n in roles.items():
            REPORT.set_count("col_" + r, n)
        REPORT.set_count("gates", len(level["gates"]))
        REPORT.set_count("enemies", len(level["enemies"]))
        REPORT.set_count("wave_enemies", sum(1 for e in level["enemies"] if e["wave"] >= 0))
        REPORT.set_count("boss", 1 if level["boss"] else 0)
        LOG.info("  %dx%d (%s), sprites %d (%d PNG), colliders %s, gates %d, enemies %d%s",
                 round(level["width"]), round(level["height"]), b.stats.get("bounds"), len(level["sprites"]),
                 writer.written, dict(roles), len(level["gates"]), len(level["enemies"]),
                 ", boss " + level["boss"]["type"] if level["boss"] else "")
        for k in ("script_unresolved", "go_unreadable", "component_unresolved", "transform_unreadable"):
            if us.stats[k]:
                REPORT.warn(f"{k.replace('_', ' ')}: {us.stats[k]}")

    def _write_cue(self, name, obj, layers, AU, filename=None):
        from bwx.sprites import safe_name
        rel = "audio/" + (filename or (safe_name(name, 60) + ".wav"))
        try:
            data, clips = AU.cue_to_wav(obj, layers=layers)
        except BaseException as e:      # FMOD can raise odd things; never fatal
            if isinstance(e, KeyboardInterrupt):
                raise
            REPORT.warn(f"music {name!r} skipped: {type(e).__name__}: {str(e)[:160]}")
            return None
        os.makedirs(os.path.join(self.out, "audio"), exist_ok=True)
        with open(os.path.join(self.out, rel), "wb") as fh:
            fh.write(data)
        LOG.info("  music %r -> %s (clips %s, %.1f MB)", name, rel, clips, len(data) / 1e6)
        return rel

    def _scene_music(self, scene, b, res, AU):
        try:
            cue = AU.scene_cue(b, res)
        except Exception as e:
            cue = None
            LOG.debug("scene cue: %s", e)
        if cue is not None:
            name = AU.mb_name(cue) or f"cue_{scene}"
            self.scene_cues[scene] = name
            if name not in self.cue_files:
                self.cue_files[name] = self._write_cue(name, cue, self.a.music_layers_area, AU)
        if b.scene_manager is None:
            LOG.debug("  no CustomSceneManager in %s", scene)
        if self.boss_music is None and self.levels[scene].get("boss"):
            try:
                cands = AU.boss_cue_candidates(b, res)
                LOG.info("  boss FSM music cues: %s", [n for n, _ in cands])
                n, o = AU.pick_boss_cue(cands, self.scene_cues.get(scene))
                if o is not None:
                    self.boss_music = self._write_cue(n, o, self.a.music_layers_boss, AU, "boss.wav")
            except Exception as e:
                REPORT.warn(f"boss music search failed: {type(e).__name__}: {e}")

    # ------------------------------------------------------------------ finish
    def finish_music(self):
        from bwx import audio as AU
        music = {}
        if self.a.no_audio:
            return music
        REPORT.set_scene("music")
        counts = collections.Counter(self.scene_cues[s] for s in self.levels if s in self.scene_cues)
        area = next((n for n, _ in counts.most_common() if self.cue_files.get(n)), None)
        if area is None:
            n, o, _keep = AU.search_cue_bundles(self.index, self.new_env, names_exact=(), hint=AU.AREA_HINT_RE)
            if o is not None:
                rel = self._write_cue(n, o, self.a.music_layers_area, AU)
                if rel:
                    self.cue_files[n] = rel
                    area = n
            del _keep
        if self.boss_music is None:
            n, o, _keep = AU.search_cue_bundles(self.index, self.new_env)
            if o is not None:
                self.boss_music = self._write_cue(n, o, self.a.music_layers_boss, AU, "boss.wav")
            del _keep
        if area:
            music["area"] = self.cue_files[area]
        else:
            REPORT.warn("no area music found")
        if self.boss_music:
            music["boss"] = self.boss_music
        else:
            REPORT.warn("no boss music found")
        for n, rel in self.cue_files.items():
            if rel and n != area:
                music[n] = rel
        for s, lv in self.levels.items():
            n = self.scene_cues.get(s)
            lv["music"] = "area" if (n is not None and n == area) else (n if n in music else None)
        gc.collect()
        return music

    def write(self, music):
        from bwx.builder import repair_gate_links
        REPORT.set_scene("gates")
        try:
            repair_gate_links(self.levels, report=REPORT)
        except Exception as e:
            REPORT.warn(f"gate relinking failed: {type(e).__name__}: {e}")
        scenes = []
        for s, lv in self.levels.items():
            REPORT.set_scene(s)
            path = os.path.join(self.out, "scenes", s, "level.json")
            try:
                n = P.sanitize_floats(lv)
                if n:
                    REPORT.warn(f"{n} NaN/infinite number(s) replaced by 0 (Newtonsoft would reject the room)")
                    REPORT.count("nonfinite_fixed", n)
                P.dump_json(path, lv)
                scenes.append(s)
            except Exception as e:      # one unwritable room must not cost the others
                REPORT.error(f"level.json not written: {type(e).__name__}: {e}")
                LOG.debug(traceback.format_exc())
                try:
                    os.remove(path)
                except OSError:
                    pass
        REPORT.set_scene("pack")
        mp = os.path.join(self.out, "pack.json")
        old_music = {}
        if os.path.isfile(mp):      # partial re-run: keep previously extracted scenes that still exist
            try:
                import json
                with open(mp, encoding="utf-8") as fh:
                    old = json.load(fh)
                for s in old.get("scenes", []):
                    if s not in scenes and os.path.isfile(os.path.join(self.out, "scenes", s, "level.json")):
                        scenes.append(s)
                old_music = {k: v for k, v in (old.get("music") or {}).items()
                             if isinstance(v, str) and os.path.isfile(os.path.join(self.out, v))}
            except Exception:
                pass
        from bwx.bundles import natural_key
        scenes.sort(key=natural_key)
        old_music.update(music)
        P.dump_json(mp, P.manifest(scenes, old_music, GENERATOR, f"Hollow Knight Silksong {self.unity}"), indent=1)
        return scenes

    # ------------------------------------------------------------------ self-check
    KEY_CLASSES = ("TransitionPoint", "HazardRespawnMarker", "HealthManager", "DamageHero", "CameraLockArea",
                   "SurfaceWaterRegion", "MaggotRegion", "UnMaggotRegion", "CustomSceneManager", "BattleScene",
                   "BattleWave", "tk2dSprite", "tk2dSpriteAnimator", "tk2dTileMap", "PlayMakerFSM")
    KEY_FIELDS = {"TransitionPoint": ("targetScene", "entryPoint", "respawnMarker"),
                  "DamageHero": ("damageDealt", "hazardType"),
                  "HazardRespawnMarker": ("respawnFacingDirection",),
                  "CustomSceneManager": ("musicCue", "atmosCue"),
                  "BattleScene": ("waves",),
                  "MaggotRegion": ("surfaceWater",),
                  "tk2dTileMap": ("width", "height", "data")}

    def self_check(self):
        """Compact report about the user's install, for us to verify the assumptions before a full run."""
        lines = []

        def say(fmt, *a):
            msg = fmt % a if a else fmt
            lines.append(msg)
            LOG.info("%s", msg)

        say("bw_extract self-check (UnityPy %s, Python %s %d-bit, %s, stdout %s)", _unitypy_version(),
            sys.version.split()[0], 64 if sys.maxsize > 2 ** 32 else 32, sys.platform,
            getattr(sys.stdout, "encoding", "?"))
        try:
            self.locate()
        except SystemExit as e:
            say("LOCATE FAILED: %s", e.code)
            self._write_self_check(lines)
            return 2
        except Exception as e:          # e.g. an unreadable bundle folder: still write the report
            say("LOCATE FAILED: %s: %s", type(e).__name__, e)
            LOG.debug(traceback.format_exc())
            self._write_self_check(lines)
            return 2
        found = steam.unity_version_found(self.data_dir)
        say("unity: %s (%s)", self.unity, "from globalgamemanagers" if found else "DEFAULT, not found in file")
        say("fmod: %s", "loaded" if not self.fmod_error else "UNAVAILABLE " + self.fmod_error)
        say("managed dlls: Assembly-CSharp=%s TeamCherry.TK2D=%s",
            os.path.isfile(os.path.join(self.data_dir, "Managed", "Assembly-CSharp.dll")),
            os.path.isfile(os.path.join(self.data_dir, "Managed", "TeamCherry.TK2D.dll")))
        say("bundles: %d, scenes by BuildPlayer node: %d", len(self.index.entries), len(self.index.scene_by_node))
        shadow = self.index.scenes_with_prefix(DEFAULT_PREFIXES)
        say("Shadow_* scenes (%d): %s", len(shadow), " ".join(shadow))
        for s in OPTIONAL_SCENES:
            rel, how = self.index.find_scene_how(s)
            say("extra %s: %s", s, f"{rel} ({how})" if rel else "NOT FOUND")
        picks = []
        if self.a.scenes:
            picks = [x.strip() for x in self.a.scenes.split(",") if x.strip()][:4]
        else:
            low = {x.lower(): x for x in shadow}            # the index reports lower-case bundle names
            if "shadow_18" in low:
                picks = ["Shadow_18"]
            elif shadow:
                picks = [shadow[0]]
        picked = picks[0] if picks else None
        for one in picks:
            try:
                self._self_check_scene(one, say)
            except Exception as e:
                say("scene check %s FAILED: %s: %s", one, type(e).__name__, str(e)[:300])
                LOG.debug(traceback.format_exc())
        if picked:
            pass
        else:
            say("no scene to check")
        self._write_self_check(lines)
        return 0

    def _self_check_scene(self, scene, say):
        from bwx.builder import LevelBuilder
        from bwx.unity_reader import UnityResolver, UnityScene
        REPORT.set_scene(scene)
        rel, how = self.index.find_scene_how(scene)
        say("scene %s: bundle %s (%s)", scene, rel, how)
        if not rel:
            return
        if not self.a.no_typetree_generator:
            try:
                self.ttg = make_typetree_generator(self.unity, self.data_dir)
            except Exception as e:
                say("typetree generator unavailable: %s: %s", type(e).__name__, str(e)[:200])
        say("typetree generator: %s", "loaded" if self.ttg is not None else "off")
        env = self.new_env()
        if not env.load_bundle_rel(rel, dependency=False):
            say("  scene bundle could not be loaded")
            return
        bundle = env.files.get(self.index.path(rel))
        files = scene_serialized_files(bundle) if bundle is not None else []
        say("  serialized files: %s", ", ".join(f"{f.name}(typetree={getattr(f, '_enable_type_tree', '?')})"
                                               for f in files))
        us = UnityScene(env, scene, files, REPORT)
        g = us.build_graph()
        st = us.stats
        scripts = collections.Counter(c.script or "<unresolved>" for n in g.nodes.values() for c in n.comps
                                      if c.type == "MonoBehaviour")
        types = collections.Counter(c.type for n in g.nodes.values() for c in n.comps)
        say("  gameobjects %d, components %d, monobehaviours %d, scripts unresolved %d, guessed from fields %d",
            len(g.nodes), st["components"], types.get("MonoBehaviour", 0), st["script_unresolved"],
            st["script_from_fields"])
        say("  key classes: %s", ", ".join(f"{k}={scripts.get(k, 0)}" for k in self.KEY_CLASSES))
        say("  top scripts: %s", ", ".join(f"{k}={v}" for k, v in scripts.most_common(25)))
        say("  collider types: %s", ", ".join(f"{k}={v}" for k, v in sorted(types.items()) if "Collider" in k))
        for cls, fields in self.KEY_FIELDS.items():
            comp = next((c for n in g.nodes.values() for c in n.comps if c.type == "MonoBehaviour" and c.script == cls),
                        None)
            if comp is None:
                continue
            d = comp.data
            if not isinstance(d, dict):
                say("  %s fields: UNREADABLE (%s)", cls, comp.error)
                continue
            say("  %s fields: %s | all: %s", cls, ", ".join(f"{f}={'yes' if f in d else 'MISSING'}" for f in fields),
                ",".join(k for k in d if not k.startswith("m_"))[:400])
        res = UnityResolver(us, self.sorting, REPORT)
        o = self.options()
        o.sprites = False
        b = LevelBuilder(g, res, o, None, REPORT)
        lv = b.build()
        roles = collections.Counter(c["role"] for c in lv["colliders"])
        say("  level: %.1f x %.1f (bounds %s), gates %d, colliders %s, enemies %d (in waves %d), boss %s",
            lv["width"], lv["height"], b.stats.get("bounds"), len(lv["gates"]), dict(roles), len(lv["enemies"]),
            sum(1 for e in lv["enemies"] if e["wave"] >= 0), lv["boss"]["type"] if lv["boss"] else None)
        for gt in lv["gates"]:
            say("    gate %s -> %s/%s", gt["name"], gt["targetScene"], gt["entryPoint"])
        say("  enemy types: %s", ", ".join(f"{k}={v}" for k, v in
                                           collections.Counter(e["type"] for e in lv["enemies"]).most_common()))
        self._self_check_water(g, b, lv, say)
        cnt = REPORT.counts.get(REPORT.scene, {})
        say("  counters: %s", ", ".join(f"{k}={v}" for k, v in sorted(cnt.items())))
        del env
        gc.collect()

    def _self_check_water(self, g, b, lv, say):
        """Diagnostics for the water/maggot classification: every object that looks like water by component,
        layer or name, with its scripts and what the builder decided."""
        from bwx.builder import WATER_RE, MAGGOT_SCRIPTS, UNMAGGOT_SCRIPTS
        decided = {}
        for c in lv["colliders"]:
            if c.get("path"):
                decided.setdefault(c["path"], c["role"])
        shown = 0
        for n in g.nodes.values():
            scripts = [c.script or "<unresolved>" for c in n.comps if c.type == "MonoBehaviour"]
            cols = [c.type for c in n.comps if "Collider" in c.type]
            has_cols = any("Collider" in c.type for c in n.comps)
            hit = (any(s_ in ("SurfaceWaterRegion",) + MAGGOT_SCRIPTS + UNMAGGOT_SCRIPTS for s_ in scripts)
                   or (has_cols and (n.layer == 4 or WATER_RE.search(n.name) or re.search(r"maggot", n.name, re.I))))
            if not hit:
                continue
            path = g.path(n.id)
            extra = ""
            for c in n.comps:
                if c.type == "MonoBehaviour" and c.script in MAGGOT_SCRIPTS + UNMAGGOT_SCRIPTS and isinstance(c.data, dict):
                    sw = c.get("surfaceWater")
                    tgt = b.res.node_of(sw, c) if isinstance(sw, dict) and sw.get("m_PathID") else None
                    flds = {k: v for k, v in c.data.items() if not k.startswith("m_")
                            and isinstance(v, (bool, int, float, str))}
                    extra += " %s{surfaceWater=%s, %s}" % (
                        c.script, g.path(tgt) if tgt is not None else None,
                        ", ".join(f"{k}={v}" for k, v in list(flds.items())[:12]))
            say("  water? %s | layer %s | scripts %s | colliders %s | -> %s%s", path, n.layer,
                ",".join(scripts[:8]) or "-", ",".join(cols) or "-", decided.get(path, "(no collider exported)"), extra)
            shown += 1
            if shown >= 60:
                say("  water? ... (truncated)")
                break

    def _write_self_check(self, lines):
        p = os.path.join(self.out, "self_check.txt")
        try:
            with open(p, "w", encoding="utf-8") as fh:
                fh.write("\n".join(lines) + "\n")
            LOG.info("Self-check report written to %s (please send it together with extract_log.txt)", p)
        except OSError as e:
            LOG.error("cannot write %s: %s", p, e)

    def run(self):
        t0 = time.time()
        self.locate()
        scenes = self.scene_list()
        if not scenes:
            raise SystemExit("No Shadow_* scene bundles found. Use --scenes or --bundle-dir, see extract_log.txt.")
        LOG.info("Scenes (%d): %s", len(scenes), ", ".join(scenes))
        if self.a.list_scenes:
            for s in scenes:
                LOG.info("  %-24s %s", s, self.index.find_scene(s))
            return 0
        sd = os.path.join(self.out, "scenes")
        for f in (os.listdir(sd) if os.path.isdir(sd) else []):
            if f.endswith(".part"):                 # left over by an interrupted run
                try:
                    _rmtree(os.path.join(sd, f))
                except OSError as e:
                    LOG.debug("could not remove %s: %s", f, e)
        if not self.a.no_typetree_generator:
            self.ttg = make_typetree_generator(self.unity, self.data_dir)
        from bwx.unity_reader import load_sorting_layers
        self.sorting = load_sorting_layers(self.data_dir)
        LOG.info("Sorting layers: %d", len(self.sorting))
        ok = 0
        for i, s in enumerate(scenes):
            LOG.info("(%d/%d) ------------------------------------------------", i + 1, len(scenes))
            ok += bool(self.extract_scene(s))
            gc.collect()          # here, not inside extract_scene: its frame still holds the scene's UnityPy objects
        if not ok:
            REPORT.set_scene("pack")
            REPORT.error("no scene could be extracted")
            return 2
        try:
            music = self.finish_music()
        except Exception as e:          # music is optional: never lose the extracted rooms because of it
            REPORT.set_scene("music")
            REPORT.warn(f"music search failed: {type(e).__name__}: {e}")
            LOG.debug(traceback.format_exc())
            music = {}
        written = self.write(music)
        if not written:
            REPORT.set_scene("pack")
            REPORT.error("no scene could be written")
            return 2
        import validate_pack
        res = validate_pack.validate(self.out)
        REPORT.set_scene("validation")
        for e in res.errors:
            REPORT.error(e)
        REPORT.set_count("errors", len(res.errors))
        REPORT.set_count("warnings", len(res.warnings))
        for w in res.warnings[:200]:
            LOG.debug("validation warning: %s", w)
        LOG.info("")
        LOG.info("================ SUMMARY ================")
        for line in REPORT.summary_lines():
            LOG.info(line)
        LOG.info("Pack: %s (%d scenes in manifest, %d extracted now, %d actors, music %s) in %.0fs",
                 self.out, len(written), ok, len(self.actors_done), sorted(music), time.time() - t0)
        LOG.info("Pack validation: %s (%d errors, %d warnings)", "OK" if res.ok else "FAILED",
                 len(res.errors), len(res.warnings))
        return 0 if res.ok else 1


def _rmtree(path):
    """Delete a folder tree; read-only files (copied from a read-only location) are made writable first. Missing
    folders are fine."""
    if not os.path.isdir(path):
        return

    def retry(func, p, _exc):
        try:
            os.chmod(p, 0o700)
            func(p)
        except OSError:
            pass
    if sys.version_info >= (3, 12):
        shutil.rmtree(path, onexc=retry)
    else:
        shutil.rmtree(path, onerror=retry)
    if os.path.isdir(path):
        raise OSError(f"could not delete {path} (a file is open in another program?)")


def _swap_folder(tmp, folder):
    """Replace `folder` by `tmp` (both may be missing: a room without sprites has no PNG folder yet)."""
    if not os.path.isdir(tmp):
        os.makedirs(tmp, exist_ok=True)
    try:
        _rmtree(folder)
        os.replace(tmp, folder)
    except OSError as e:
        # Windows: a viewer/antivirus may hold a file of the old folder; overwrite in place instead
        LOG.warning("    could not replace %s (%s); overwriting files in place", folder, e)
        shutil.copytree(tmp, folder, dirs_exist_ok=True)
        _rmtree(tmp)


def _unitypy_version():
    try:
        import UnityPy
        return UnityPy.__version__
    except Exception:
        return "missing"


def main(argv=None):
    bwlog.make_console_safe()          # Czech paths on a cp852/cp1250 console must never crash a print
    args = parse_args(argv)
    for k in ("silksong", "out", "bundle_dir"):
        setattr(args, k, clean_path_arg(getattr(args, k)))
    if not args.out:
        if not args.self_check:
            print("bw_extract: error: --out is required (except with --self-check)", file=sys.stderr)
            return 2
        args.out = os.path.join(os.getcwd(), "bw_self_check")
    out = os.path.abspath(args.out)
    try:
        os.makedirs(out, exist_ok=True)
    except OSError as e:
        print(f"bw_extract: error: cannot create the output folder {out!r}: {e}. Choose a writable --out folder "
              "(not inside Program Files).", file=sys.stderr)
        return 2
    bwlog.setup(os.path.join(out, "extract_log.txt"), args.verbose)
    REPORT.__init__()          # fresh report (main() may be called several times, e.g. from tests)
    LOG.info("bw_extract - Bilewater level pack extractor (log: %s)", os.path.join(out, "extract_log.txt"))
    LOG.debug("Python %s on %s, argv %r, stdout encoding %s", sys.version.split()[0], sys.platform, sys.argv,
              getattr(sys.stdout, "encoding", "?"))
    if sys.maxsize <= 2 ** 32:
        LOG.warning("WARNING: 32-bit Python: large rooms may run out of memory; 64-bit Python is recommended")
    lp = long_path_warning(out)
    if lp:
        LOG.warning("WARNING: %s", lp)
    try:
        ex = Extractor(args)
        return ex.self_check() if args.self_check else ex.run()
    except SystemExit as e:
        if isinstance(e.code, str):
            LOG.error("ERROR: %s", e.code)
            return 2
        raise
    except KeyboardInterrupt:
        LOG.error("Interrupted.")
        return 130
    except Exception as e:
        LOG.error("FATAL: %s: %s", type(e).__name__, e)
        LOG.debug(traceback.format_exc())
        return 2
    finally:
        bwlog.close()


if __name__ == "__main__":
    sys.exit(main())
