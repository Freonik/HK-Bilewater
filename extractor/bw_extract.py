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
OPTIONAL_SCENES = ("Bellway_Shadow",)
GENERATOR = "bw_extract"


def parse_args(argv=None):
    ap = argparse.ArgumentParser(prog="bw_extract", description="Build a Bilewater level pack from Silksong files.")
    ap.add_argument("--silksong", help="Silksong install folder (contains 'Hollow Knight Silksong_Data'); "
                                       "auto-detected when omitted")
    ap.add_argument("--out", required=True, help="output pack folder (e.g. ...\\Mods\\Bilewater\\pack)")
    ap.add_argument("--scenes", help="comma-separated scene names (default: every Shadow_* scene + Bellway_Shadow)")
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
    adv.add_argument("--spike-hazard-types", default="2,3,4,5",
                     help="DamageHero.hazardType values exported as 'spikes' (hazard respawn); default 2,3,4,5")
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
        self.unity = a.unity_version or steam.unity_version(data)
        import UnityPy
        UnityPy.config.FALLBACK_UNITY_VERSION = self.unity     # bundles say 0.0.0: required or nothing parses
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
            return [s.strip() for s in self.a.scenes.split(",") if s.strip()]
        names = self.index.scenes_with_prefix(DEFAULT_PREFIXES)
        for s in OPTIONAL_SCENES:
            if self.index.find_scene(s) and s not in names:
                names.append(s)
        return names

    def options(self):
        from bwx.builder import Options
        o = Options()
        o.terrain_layers = {int(x) for x in self.a.terrain_layer.split(",") if x.strip()}
        o.spike_hazard_types = {int(x) for x in self.a.spike_hazard_types.split(",") if x.strip()}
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
        rel = self.index.find_scene(scene)
        if not rel:
            REPORT.error("scene bundle not found")
            return False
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
            if os.path.isdir(folder):
                shutil.rmtree(folder)
            writer = PngWriter(os.path.join(folder, "sprites"), "sprites")
            b = LevelBuilder(g, res, self.options(), writer, REPORT)
            level = b.build()
            self.levels[scene] = level
            self._count(level, b, writer, us)
            if not self.a.no_audio:
                self._scene_music(scene, b, res, AU)
            if not self.a.no_actors:
                for typ, nid in b.actor_nodes.items():
                    try:
                        export_actor(g, res, nid, typ, os.path.join(self.out, "actors"), self.actors_done)
                    except Exception as e:
                        REPORT.warn(f"actor {typ!r} export failed: {type(e).__name__}: {e}")
                        LOG.debug(traceback.format_exc())
            LOG.info("  done in %.1fs (%d bundles loaded)", time.time() - t0, len(env.bw_loaded))
            return True
        except Exception as e:
            REPORT.error(f"scene failed: {type(e).__name__}: {e}")
            LOG.debug(traceback.format_exc())
            return False
        finally:
            del env
            gc.collect()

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
        for s, lv in self.levels.items():
            P.dump_json(os.path.join(self.out, "scenes", s, "level.json"), lv)
        mp = os.path.join(self.out, "pack.json")
        scenes, old_music = list(self.levels), {}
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
        if not self.a.no_typetree_generator:
            self.ttg = make_typetree_generator(self.unity, self.data_dir)
        from bwx.unity_reader import load_sorting_layers
        self.sorting = load_sorting_layers(self.data_dir)
        LOG.info("Sorting layers: %d", len(self.sorting))
        ok = 0
        for i, s in enumerate(scenes):
            LOG.info("(%d/%d) ------------------------------------------------", i + 1, len(scenes))
            ok += bool(self.extract_scene(s))
        if not ok:
            REPORT.set_scene("pack")
            REPORT.error("no scene could be extracted")
            return 2
        music = self.finish_music()
        written = self.write(music)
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


def main(argv=None):
    args = parse_args(argv)
    out = os.path.abspath(args.out)
    os.makedirs(out, exist_ok=True)
    bwlog.setup(os.path.join(out, "extract_log.txt"), args.verbose)
    REPORT.__init__()          # fresh report (main() may be called several times, e.g. from tests)
    LOG.info("bw_extract - Bilewater level pack extractor (log: %s)", os.path.join(out, "extract_log.txt"))
    try:
        return Extractor(args).run()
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
