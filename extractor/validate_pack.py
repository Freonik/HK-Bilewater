#!/usr/bin/env python3
"""Validate a Bilewater level pack against the PackModel.cs contract.

usage: python validate_pack.py <pack dir> [--strict] [--quiet]

Checks: JSON types and required fields of pack.json / level.json / actor.json, referenced files exist and are
PNG / PCM16 WAV, coordinates within room bounds, gate targets (in-pack scenes must have the entry gate; other
targets are external), every manifest scene has a level.json, room size >= 29.2 x 16.6, respawn points stand on
terrain (warning). Exit code 0 = valid, 1 = errors (with --strict: warnings count as errors).
"""
import argparse
import json
import os
import struct
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from bwx import geom  # noqa: E402
from bwx import pack as P  # noqa: E402

PNG_MAGIC = b"\x89PNG\r\n\x1a\n"


def _png_size(path):
    try:
        with open(path, "rb") as fh:
            head = fh.read(24)
    except OSError:
        return None
    if len(head) < 24 or head[:8] != PNG_MAGIC or head[12:16] != b"IHDR":
        return None
    return struct.unpack(">II", head[16:24])


def wav_check(data):
    """Exact mirror of mod/src/World/WavParser.cs Parse(): returns (error, info). error is None when WavParser accepts
    the bytes; info = {"format", "channels", "rate", "bits", "frames"} (whatever was read before an error).
    Chunk sizes are unsigned; a data size beyond the end of the file (truncated / streamed 0xFFFFFFFF) is clamped."""
    info = {"format": 0, "channels": 0, "rate": 0, "bits": 0, "frames": 0}
    n = len(data)
    if n < 12 or data[:4] != b"RIFF" or data[8:12] != b"WAVE":
        return "not a RIFF/WAVE file", info
    pos = 12
    have_fmt = False
    data_off, data_len = -1, 0
    while pos + 8 <= n:
        cid = data[pos:pos + 4]
        size = struct.unpack_from("<I", data, pos + 4)[0]
        body = pos + 8
        if cid == b"fmt ":
            if size < 16 or body + 16 > n:
                return "fmt chunk too short", info
            fmt, ch, rate = struct.unpack_from("<HHi", data, body)
            bits = struct.unpack_from("<H", data, body + 14)[0]
            if fmt == 0xFFFE:
                if size < 40 or body + 26 > n:
                    return "extensible fmt chunk too short", info
                fmt = struct.unpack_from("<H", data, body + 24)[0]
            info.update(format=fmt, channels=ch, rate=rate, bits=bits)
            have_fmt = True
        elif cid == b"data":
            data_off, data_len = body, min(size, n - body)
            break
        nxt = body + size + (size & 1)
        if nxt > n:
            break
        pos = nxt
    if not have_fmt:
        return "no fmt chunk", info
    if data_off < 0:
        return "no data chunk", info
    if info["format"] != 1:
        return f"not PCM (format {info['format']})", info
    if info["bits"] != 16:
        return f"only 16-bit PCM is supported (got {info['bits']} bit)", info
    if not 1 <= info["channels"] <= 8:
        return f"bad channel count {info['channels']}", info
    if not 1000 <= info["rate"] <= 384000:
        return f"bad sample rate {info['rate']}", info
    info["frames"] = data_len // (2 * info["channels"])
    if info["frames"] <= 0:
        return "no samples", info
    return None, info


def music_problem(path):
    """None if the music file is a WAV the mod plays (WavParser accepts it, PCM16, mono/stereo), else the reason."""
    try:
        with open(path, "rb") as fh:
            data = fh.read()
    except OSError as e:
        return f"cannot read ({e})"
    err, info = wav_check(data)
    if err:
        return f"not a usable WAV: {err}"
    if info["channels"] not in (1, 2):
        return f"not PCM16 mono/stereo ({info['channels']} ch)"
    return None


class Result:
    def __init__(self):
        self.errors = []
        self.warnings = []

    @property
    def ok(self):
        return not self.errors


_BAD = object()     # _load: parse error (already reported); a JSON `null` root is returned as None


def _load(path, res):
    try:
        with open(path, "r", encoding="utf-8") as fh:
            return json.load(fh, parse_constant=lambda c: (_ for _ in ()).throw(ValueError(f"{c} not allowed")))
    except Exception as e:
        res.errors.append(f"{path}: cannot parse JSON: {e}")
        return _BAD


def _within(x, y, w, h, m):
    return -m <= x <= w + m and -m <= y <= h + m


def validate_level(pack, scene, level, res, scene_gates):
    where = f"scenes/{scene}/level.json"
    folder = os.path.join(pack, "scenes", scene)
    E, W = res.errors, res.warnings
    if not P.check_fields(level, P.LEVEL, where, E, W):
        return
    if level["name"] != scene:
        E.append(f"{where}: name {level['name']!r} != folder {scene!r}")
    w, h = float(level["width"]), float(level["height"])
    if w < P.MIN_WIDTH - 1e-3 or h < P.MIN_HEIGHT - 1e-3:
        E.append(f"{where}: room {w}x{h} smaller than {P.MIN_WIDTH}x{P.MIN_HEIGHT}")
    png_cache = {}
    for i, s in enumerate(level["sprites"]):
        sw = f"{where} sprites[{i}]"
        if not P.check_fields(s, P.SPRITE, sw, E, W):
            continue
        rel = s["png"]
        # same rule as the mod (PackPaths.Resolve): relative, portable segments, resolved path inside the pack
        p = P.resolve_inside(pack, folder, rel)
        if p is None:
            E.append(f"{sw}: png path must be a portable relative path inside the pack: {rel!r}")
            continue
        if rel not in png_cache:
            png_cache[rel] = _png_size(p) if os.path.isfile(p) else False
        if png_cache[rel] is False:
            E.append(f"{sw}: missing PNG {rel}")
        elif png_cache[rel] is None:
            E.append(f"{sw}: {rel} is not a PNG")
        if not s["ppu"] > 0:
            E.append(f"{sw}: ppu must be > 0")
        if not (0.0 <= s["pivotX"] <= 1.0 and 0.0 <= s["pivotY"] <= 1.0):
            E.append(f"{sw}: pivot ({s['pivotX']}, {s['pivotY']}) outside 0..1")
        if not _within(s["x"], s["y"], w, h, max(w, h)):
            W.append(f"{sw}: sprite far outside the room at ({s['x']}, {s['y']})")
    terrain, polys, loops = [], [], {}
    for i, c in enumerate(level["colliders"]):
        cw = f"{where} colliders[{i}]"
        if not P.check_fields(c, P.COLLIDER, cw, E, W):
            continue
        if c["shape"] not in P.SHAPES:
            E.append(f"{cw}: shape {c['shape']!r} not in {P.SHAPES}")
        if c["role"] not in P.ROLES:
            E.append(f"{cw}: role {c['role']!r} not in {P.ROLES}")
        need = 3 if c["shape"] == "poly" else 2
        if len(c["points"]) < need:
            E.append(f"{cw}: {c['shape']} needs >= {need} points")
        if c["shape"] == "poly" and len(c["points"]) >= 3 and abs(geom.signed_area(c["points"])) < 1e-6:
            W.append(f"{cw}: degenerate (zero-area) polygon")
        out = [p for p in c["points"] if not _within(p[0], p[1], w, h, 2.0)]
        if out and c["role"] != "other":
            # real scenes often have border walls beyond the tilemap edge: a warning, not an error
            W.append(f"{cw}: {len(out)}/{len(c['points'])} points outside the room bounds (role {c['role']})")
        if c["role"] == "terrain" and not c["trigger"] and len(c["points"]) >= 2:
            pts = [tuple(p) for p in c["points"]]
            terrain.append((pts, c["shape"] == "poly" or geom.is_closed(pts)))
            if c["shape"] == "poly":
                polys.append(pts)
            elif geom.is_closed(pts):
                loops.setdefault(c.get("path") or f"#{i}", []).append(pts)
        if c["role"] == "terrain" and c["trigger"]:
            W.append(f"{cw}: terrain collider marked as trigger")
    for i, g in enumerate(level["gates"]):
        gw = f"{where} gates[{i}] ({g.get('name') if isinstance(g, dict) else '?'})"
        if not P.check_fields(g, P.GATE, gw, E, W):
            continue
        if not g["name"]:
            E.append(f"{gw}: empty gate name (the mod drops the gate)")
        if not (g["w"] > 0 and g["h"] > 0):
            E.append(f"{gw}: w/h must be > 0")
        if not _within(g["x"], g["y"], w, h, 3.0):
            E.append(f"{gw}: gate centre ({g['x']}, {g['y']}) outside the room")
        if not _within(g["respawnX"], g["respawnY"], w, h, 0.5):
            W.append(f"{gw}: respawn ({g['respawnX']}, {g['respawnY']}) outside the room (mod uses a point inside the gate)")
        elif terrain:
            rx, ry = g["respawnX"], g["respawnY"]
            if geom.inside_terrain(rx, ry, polys, list(loops.values())):
                W.append(f"{gw}: respawn point is inside solid terrain")
            else:
                gy = geom.ground_below(rx, ry, terrain, max_drop=6.0)
                if gy is None:
                    W.append(f"{gw}: no terrain within 6 units below the respawn point")
    names = [g.get("name") for g in level["gates"] if isinstance(g, dict) and isinstance(g.get("name"), str)]
    if len(names) != len(set(names)):
        E.append(f"{where}: duplicate gate names {sorted(n for n in set(names) if names.count(n) > 1)}")
    scene_gates[scene] = set(names)
    for i, e in enumerate(level["enemies"]):
        ew = f"{where} enemies[{i}]"
        if not P.check_fields(e, P.ENEMY, ew, E, W):
            continue
        if not e["type"]:
            E.append(f"{ew}: empty enemy type (the mod drops the enemy)")
        if e["wave"] < -1:
            E.append(f"{ew}: wave must be >= -1")
        if not _within(e["x"], e["y"], w, h, 1.0):
            W.append(f"{ew}: enemy {e['type']!r} at ({e['x']}, {e['y']}) outside the room (parked by Silksong; the mod skips it or puts pollywogs in water)")
    traps = level.get("traps")
    for i, t in enumerate(traps if isinstance(traps, list) else []):
        tw = f"{where} traps[{i}]"
        # a wrongly typed trap field makes Newtonsoft reject the whole level.json
        if not P.check_fields(t, P.TRAP, tw, E, W):
            continue
        if t["type"] not in P.TRAP_TYPES:
            W.append(f"{tw}: unknown trap type {t['type']!r} (skipped by the mod)")
        for j, s in enumerate(t.get("solid") or []):
            sw = f"{tw} solid[{j}]"
            if P.check_fields(s, P.COLLIDER, sw, E, W):
                if s["shape"] not in ("poly", "edge"):
                    E.append(f"{sw}: shape must be 'poly' or 'edge'")
                elif len(s["points"]) < (3 if s["shape"] == "poly" else 2):
                    E.append(f"{sw}: too few points for a {s['shape']}")
        if t["type"] == "breakable_wall" and not t.get("solid"):
            W.append(f"{tw}: breakable wall without solid colliders (the mod uses the pack colliders under its path)")
        if not _within(t.get("x", 0.0), t.get("y", 0.0), w, h, max(w, h)):
            W.append(f"{tw}: trap far outside the room at ({t.get('x')}, {t.get('y')})")
    b = level.get("boss")
    if b is not None and P.check_fields(b, P.ENEMY, where + " boss", E, W):
        if not b["type"]:
            E.append(f"{where} boss: empty boss type (the mod drops the boss)")
        if not _within(b["x"], b["y"], w, h, 1.0):
            W.append(f"{where} boss: at ({b['x']}, {b['y']}) outside the room (the boss code places it)")


def validate_actor(pack, name, res):
    folder = os.path.join(pack, "actors", name)
    where = f"actors/{name}/actor.json"
    p = os.path.join(folder, "actor.json")
    if not os.path.isfile(p):
        res.warnings.append(f"actors/{name}: no actor.json (folder ignored by the mod)")
        return
    a = _load(p, res)
    if a is _BAD or not P.check_fields(a, P.ACTOR, where, res.errors, res.warnings):
        return
    for key, rel in (a.get("sounds") or {}).items():
        if P.resolve_inside(pack, folder, rel) is None:
            res.errors.append(f"{where} sound {key!r}: path must be a portable relative path inside the pack: {rel!r}")
    if not a["clips"]:
        res.errors.append(f"{where}: no clips")
    for cn, c in a["clips"].items():
        cw = f"{where} clip {cn!r}"
        if not P.check_fields(c, P.CLIP, cw, res.errors, res.warnings):
            continue
        if not c["frames"]:
            res.errors.append(f"{cw}: no frames")
        for i, f in enumerate(c["frames"]):
            fw = f"{cw} frame {i}"
            if not P.check_fields(f, P.FRAME, fw, res.errors, res.warnings):
                continue
            fp = P.resolve_inside(pack, folder, f["png"])
            if fp is None:
                res.errors.append(f"{fw}: png path must be a portable relative path inside the pack: {f['png']!r}")
            elif not os.path.isfile(fp):
                res.errors.append(f"{fw}: missing PNG {f['png']}")
            elif _png_size(fp) is None:
                res.errors.append(f"{fw}: {f['png']} is not a PNG")
            if not f["ppu"] > 0:
                res.errors.append(f"{fw}: ppu must be > 0")
            if not (0 <= f["pivotX"] <= 1 and 0 <= f["pivotY"] <= 1):
                res.errors.append(f"{fw}: pivot outside 0..1")


def validate(pack):
    res = Result()
    mp = os.path.join(pack, "pack.json")
    if not os.path.isfile(mp):
        res.errors.append(f"{mp}: missing")
        return res
    man = _load(mp, res)
    if man is _BAD or not P.check_fields(man, P.MANIFEST, "pack.json", res.errors, res.warnings):
        return res
    if man["format"] != P.FORMAT:
        res.errors.append(f"pack.json: format {man['format']} != {P.FORMAT}")
    if not man["scenes"]:
        res.errors.append("pack.json: no scenes")
    if len(set(man["scenes"])) != len(man["scenes"]):
        res.errors.append("pack.json: duplicate scene names")
    music = man.get("music") or {}
    for key, rel in music.items():
        p = P.resolve_inside(pack, pack, rel)
        if p is None:
            res.errors.append(f"pack.json music[{key!r}]: path must be a portable relative path inside the pack: {rel!r}")
            continue
        if not os.path.isfile(p):
            res.errors.append(f"pack.json music[{key!r}]: missing file {rel}")
            continue
        why = music_problem(p)
        if why:
            res.errors.append(f"pack.json music[{key!r}]: {rel} {why}")
    levels, scene_gates = {}, {}
    for s in man["scenes"]:
        if not P.is_safe_name(s):
            # same rule as the mod's SceneNames.IsSafeName (it skips such scenes)
            res.errors.append(f"pack.json: scene name {s!r} is not a portable folder name (the mod skips it)")
            continue
        lp = os.path.join(pack, "scenes", s, "level.json")
        if not os.path.isfile(lp):
            res.errors.append(f"scene {s}: missing scenes/{s}/level.json")
            continue
        lv = _load(lp, res)
        if lv is _BAD:
            continue
        validate_level(pack, s, lv, res, scene_gates)
        if not isinstance(lv, dict):
            continue                                  # type error reported by validate_level
        levels[s] = lv
        mu = lv.get("music")
        if isinstance(mu, str) and mu and mu not in music:
            # LoadedPack.ResolveMusic: a path relative to the level folder, else to the pack root
            folder = os.path.join(pack, "scenes", s)
            cands = [c for c in (P.resolve_inside(pack, folder, mu), P.resolve_inside(pack, pack, mu)) if c]
            found = next((c for c in cands if os.path.isfile(c)), None)
            if P.is_safe_rel_path(mu) is False:
                res.errors.append(f"scene {s}: music {mu!r} is neither a manifest key nor a portable relative path inside the pack")
            elif found is None:
                res.errors.append(f"scene {s}: music {mu!r} is neither a manifest key nor a file")
            else:
                why = music_problem(found)
                if why:
                    res.errors.append(f"scene {s}: music {mu!r} {why}")
    externals = 0
    for s, lv in levels.items():
        gates = lv.get("gates")
        for g in gates if isinstance(gates, list) else []:
            if not isinstance(g, dict):
                continue
            t, ep = g.get("targetScene"), g.get("entryPoint")
            if isinstance(t, str) and t in levels:
                if isinstance(ep, str) and ep and ep not in scene_gates.get(t, set()):
                    res.errors.append(f"scene {s} gate {g.get('name')!r}: entry point {ep!r} not found in {t}")
            else:
                externals += 1
    if levels and externals == 0:
        res.warnings.append("no gate leads outside the pack (the mod needs an entry gate)")
    ad = os.path.join(pack, "actors")
    if os.path.isdir(ad):
        for name in sorted(os.listdir(ad)):
            if os.path.isdir(os.path.join(ad, name)):
                if not P.is_safe_name(name):
                    res.warnings.append(f"actors/{name!r}: not a portable folder name (ignored by the mod)")
                    continue
                validate_actor(pack, name, res)
    return res


def main(argv=None):
    for st in (sys.stdout, sys.stderr):        # non-ASCII paths on a cp852/cp1250 console must not crash a print
        try:
            st.reconfigure(errors="backslashreplace")
        except Exception:
            pass
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[1])
    ap.add_argument("pack")
    ap.add_argument("--strict", action="store_true", help="treat warnings as errors")
    ap.add_argument("--quiet", action="store_true")
    a = ap.parse_args(argv)
    res = validate(a.pack)
    if not a.quiet:
        for w in res.warnings:
            print("warning:", w)
    for e in res.errors:
        print("ERROR:", e)
    bad = res.errors or (a.strict and res.warnings)
    print(f"{'INVALID' if bad else 'OK'}: {len(res.errors)} errors, {len(res.warnings)} warnings ({a.pack})")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
