"""Export tk2d animation libraries of enemies/bosses as actors/<Type>/actor.json + frame PNGs (ActorData contract)."""
import json
import os
import re

from . import geom
from .log import LOG, REPORT
from .pack import sanitize_floats
from .sprites import PngWriter
from .unity_reader import deref, okey

LOOPING_WRAP_MODES = {0, 1, 3, 4, 5}      # tk2dSpriteAnimationClip.WrapMode: Loop, LoopSection, Once=2, PingPong,
                                          # RandomFrame, RandomLoop, Single=6 (HK Assembly-CSharp)
EXTRA_LIB_RE = re.compile(r"projectile|spit|dart|stake|bullet|fireball|vial|blob|bomb|explo|orb|shot", re.I)
_ILLEGAL_RE = re.compile(r'[<>:"/\\|?*\x00-\x1f]')


def actor_dir_name(name):
    """Folder name for an actor: the Silksong name itself (the mod looks it up by name); only characters Windows
    forbids are replaced."""
    n = _ILLEGAL_RE.sub("_", name).strip().rstrip(".")
    return n or "actor"


def find_animator(graph, nid):
    """tk2dSpriteAnimator on the node itself, else on the shallowest descendant."""
    order = [nid]
    frontier = list(graph.nodes[nid].children)
    while frontier:
        order.extend(frontier)
        nxt = []
        for c in frontier:
            nxt.extend(graph.nodes[c].children)
        frontier = nxt
    for a in order:
        c = graph.nodes[a].find("MonoBehaviour", "tk2dSpriteAnimator")
        if c is not None and isinstance(c.data, dict):
            return a, c
    return None, None


def _abs_scale(graph, nid):
    sx, _sy = geom.lossy_scale2d(graph.world(nid))
    sprite = graph.nodes[nid].find("MonoBehaviour", "tk2dSprite")
    if sprite is not None and isinstance(sprite.data, dict):
        ts = geom.vec(sprite.data.get("_scale"), "xy", 1.0)
        sx *= abs(ts[0]) or 1.0
    return sx if sx > 1e-6 else 1.0


def export_library(resolver, lib_obj, actor_name, out_dir, scale=1.0, max_frames=4000):
    """tk2dSpriteAnimation object -> actor.json in out_dir. Returns (clips, frames) written or (0, 0)."""
    try:
        lib = lib_obj.parse_as_dict()
    except Exception as e:
        REPORT.warn(f"animation library of {actor_name} unreadable: {type(e).__name__}: {str(e)[:160]}")
        return 0, 0
    clips_in = lib.get("clips") or []
    writer = PngWriter(out_dir)
    clips = {}
    cache = {}
    nframes = 0
    for clip in clips_in:
        name = (clip.get("name") or "").strip()
        frames = clip.get("frames") or []
        if not name or not frames or name in clips:
            continue
        fps = float(clip.get("fps") or 12.0)
        if not (fps > 0):
            fps = 12.0
        wrap = int(clip.get("wrapMode", 0) or 0)
        out_frames = []
        for fr in frames:
            if nframes >= max_frames:
                break
            coll = fr.get("spriteCollection")
            sid = int(fr.get("spriteId", 0) or 0)
            co = deref(coll, lib_obj.assets_file)
            if co is None:
                continue
            k = (okey(co), sid)
            if k not in cache:
                si = None
                try:
                    si = resolver.tk2d_image(coll, sid, lib_obj.assets_file, name_hint=name)
                except Exception as e:
                    LOG.debug("      frame %s/%s failed: %s", name, sid, e)
                if si is None:
                    cache[k] = None
                else:
                    png = writer.write(si.image, f"{name}_{sid}")
                    cache[k] = {"png": png, "ppu": round(si.ppu / scale, 4), "pivotX": round(si.pivot[0], 4),
                                "pivotY": round(si.pivot[1], 4)}
            if cache[k] is not None:
                out_frames.append(dict(cache[k]))
                nframes += 1
        if out_frames:
            clips[name] = {"fps": round(fps, 4), "loop": wrap in LOOPING_WRAP_MODES, "frames": out_frames}
    if not clips:
        return 0, 0
    os.makedirs(out_dir, exist_ok=True)
    keep = {f["png"] for c in clips.values() for f in c["frames"]}
    for f in os.listdir(out_dir):          # stale frames of an earlier run
        if f.lower().endswith(".png") and f not in keep:
            try:
                os.remove(os.path.join(out_dir, f))
            except OSError:
                pass
    with open(os.path.join(out_dir, "actor.json"), "w", encoding="utf-8") as fh:
        data = {"name": actor_name, "clips": clips}
        sanitize_floats(data)                # NaN/Infinity (e.g. a zero scale) would break the JSON contract
        json.dump(data, fh, indent=1)
    return len(clips), nframes


def add_sounds(graph, resolver, nid, actor_name, out_dir, decode=None):
    """Sound effects of the actor (audio.export_actor_sounds) -> actors/<Actor>/sfx/*.wav + actor.json 'sounds'.
    Best effort: any failure is a warning and leaves actor.json without sounds."""
    from . import audio
    path = os.path.join(out_dir, "actor.json")
    try:
        sounds = audio.export_actor_sounds(graph, resolver, nid, out_dir, decode=decode)
    except Exception as e:
        REPORT.warn(f"sounds of {actor_name!r} failed: {type(e).__name__}: {str(e)[:160]}", once_key="sfx-actor")
        sounds = {}
    try:
        with open(path, encoding="utf-8") as fh:
            data = json.load(fh)
    except (OSError, ValueError):
        return {}
    if sounds:
        data["sounds"] = dict(sorted(sounds.items()))
    else:
        data.pop("sounds", None)
    with open(path, "w", encoding="utf-8") as fh:
        json.dump(data, fh, indent=1)
    if sounds:
        REPORT.count("actor_sounds", len(sounds))
    return sounds


def export_actor(graph, resolver, nid, actor_name, actors_root, done, extras=True, sounds=True, decode=None):
    """Export the actor of enemy node nid (and, optionally, animated projectile/effect children).
    sounds: also export its sound effects (actors/<Actor>/sfx/<key>.wav, ActorData.sounds)."""
    results = []
    if actor_name in done:
        return results
    anid, anim = find_animator(graph, nid)
    if anim is None:
        REPORT.warn(f"no tk2dSpriteAnimator for actor {actor_name!r} (mod will use a placeholder)")
        return results
    lib = anim.get("library")
    lo = deref(lib, getattr(anim.handle, "assets_file", None))
    if lo is None:
        REPORT.warn(f"animation library of {actor_name!r} could not be resolved")
        return results
    scale = _abs_scale(graph, anid)
    out = os.path.join(actors_root, actor_dir_name(actor_name))
    nc, nf = export_library(resolver, lo, actor_name, out, scale)
    if nc:
        done.add(actor_name)
        results.append((actor_name, nc, nf))
        LOG.info("    actor %-28s %3d clips %4d frames", actor_name, nc, nf)
        if sounds:
            add_sounds(graph, resolver, nid, actor_name, out, decode)
    if extras:
        seen_libs = {okey(lo)}
        for d in graph.descendants(nid):
            n = graph.nodes[d]
            c = n.find("MonoBehaviour", "tk2dSpriteAnimator")
            if c is None or not EXTRA_LIB_RE.search(n.name) or not isinstance(c.data, dict):
                continue
            o = deref(c.get("library"), getattr(c.handle, "assets_file", None))
            if o is None or okey(o) in seen_libs:
                continue
            seen_libs.add(okey(o))
            extra = f"{actor_name} - {n.name}"
            if extra in done:
                continue
            nc, nf = export_library(resolver, o, extra, os.path.join(actors_root, actor_dir_name(extra)),
                                    _abs_scale(graph, d))
            if nc:
                done.add(extra)
                results.append((extra, nc, nf))
                LOG.info("    actor %-28s %3d clips %4d frames (effect)", extra, nc, nf)
    return results
