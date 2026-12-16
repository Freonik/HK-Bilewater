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
    with open(path, "rb") as fh:
        head = fh.read(24)
    if head[:8] != PNG_MAGIC or head[12:16] != b"IHDR":
        return None
    return struct.unpack(">II", head[16:24])


def _wav_info(path):
    with open(path, "rb") as fh:
        data = fh.read(4096)
    if data[:4] != b"RIFF" or data[8:12] != b"WAVE":
        return None
    pos = 12
    while pos + 8 <= len(data):
        cid, size = data[pos:pos + 4], struct.unpack("<I", data[pos + 4:pos + 8])[0]
        if cid == b"fmt ":
            tag, ch, rate, _br, _ba, bits = struct.unpack("<HHIIHH", data[pos + 8:pos + 24])
            return tag, ch, rate, bits
        pos += 8 + size + (size & 1)
    return None


class Result:
    def __init__(self):
        self.errors = []
        self.warnings = []

    @property
    def ok(self):
        return not self.errors


def _load(path, res):
    try:
        with open(path, "r", encoding="utf-8") as fh:
            return json.load(fh, parse_constant=lambda c: (_ for _ in ()).throw(ValueError(f"{c} not allowed")))
    except Exception as e:
        res.errors.append(f"{path}: cannot parse JSON: {e}")
        return None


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
        if os.path.isabs(rel) or ".." in rel.replace("\\", "/").split("/"):
            E.append(f"{sw}: png path must be relative inside the scene folder: {rel!r}")
            continue
        p = os.path.join(folder, rel)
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
        if not (g["w"] > 0 and g["h"] > 0):
            E.append(f"{gw}: w/h must be > 0")
        if not _within(g["x"], g["y"], w, h, 3.0):
            E.append(f"{gw}: gate centre ({g['x']}, {g['y']}) outside the room")
        if not _within(g["respawnX"], g["respawnY"], w, h, 0.5):
            E.append(f"{gw}: respawn ({g['respawnX']}, {g['respawnY']}) outside the room")
        elif terrain:
            rx, ry = g["respawnX"], g["respawnY"]
            if geom.inside_terrain(rx, ry, polys, list(loops.values())):
                W.append(f"{gw}: respawn point is inside solid terrain")
            else:
                gy = geom.ground_below(rx, ry, terrain, max_drop=6.0)
                if gy is None:
                    W.append(f"{gw}: no terrain within 6 units below the respawn point")
    names = [g.get("name") for g in level["gates"] if isinstance(g, dict)]
    if len(names) != len(set(names)):
        E.append(f"{where}: duplicate gate names {sorted(n for n in set(names) if names.count(n) > 1)}")
    scene_gates[scene] = set(n for n in names if isinstance(n, str))
    for i, e in enumerate(level["enemies"]):
        ew = f"{where} enemies[{i}]"
        if not P.check_fields(e, P.ENEMY, ew, E, W):
            continue
        if e["wave"] < -1:
            E.append(f"{ew}: wave must be >= -1")
        if not _within(e["x"], e["y"], w, h, 1.0):
            E.append(f"{ew}: enemy {e['type']!r} at ({e['x']}, {e['y']}) outside the room")
    traps = level.get("traps")
    for i, t in enumerate(traps if isinstance(traps, list) else []):
        tw = f"{where} traps[{i}]"
        # a wrongly typed trap field makes Newtonsoft reject the whole level.json
        if not P.check_fields(t, P.TRAP, tw, E, W):
            continue
        if t["type"] not in P.TRAP_TYPES:
            W.append(f"{tw}: unknown trap type {t['type']!r} (skipped by the mod)")
        if not _within(t.get("x", 0.0), t.get("y", 0.0), w, h, max(w, h)):
            W.append(f"{tw}: trap far outside the room at ({t.get('x')}, {t.get('y')})")
    b = level.get("boss")
    if b is not None and P.check_fields(b, P.ENEMY, where + " boss", E, W):
        if not _within(b["x"], b["y"], w, h, 1.0):
            E.append(f"{where} boss: at ({b['x']}, {b['y']}) outside the room")


def validate_actor(pack, name, res):
    folder = os.path.join(pack, "actors", name)
    where = f"actors/{name}/actor.json"
    p = os.path.join(folder, "actor.json")
    if not os.path.isfile(p):
        res.warnings.append(f"actors/{name}: no actor.json (folder ignored by the mod)")
        return
    a = _load(p, res)
    if a is None or not P.check_fields(a, P.ACTOR, where, res.errors, res.warnings):
        return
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
            fp = os.path.join(folder, f["png"])
            if not os.path.isfile(fp):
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
    if man is None or not P.check_fields(man, P.MANIFEST, "pack.json", res.errors, res.warnings):
        return res
    if man["format"] != P.FORMAT:
        res.errors.append(f"pack.json: format {man['format']} != {P.FORMAT}")
    if not man["scenes"]:
        res.errors.append("pack.json: no scenes")
    if len(set(man["scenes"])) != len(man["scenes"]):
        res.errors.append("pack.json: duplicate scene names")
    for key, rel in (man.get("music") or {}).items():
        p = os.path.join(pack, rel)
        if not os.path.isfile(p):
            res.errors.append(f"pack.json music[{key!r}]: missing file {rel}")
            continue
        info = _wav_info(p)
        if info is None:
            res.errors.append(f"pack.json music[{key!r}]: {rel} is not a WAV")
        elif info[0] != 1 or info[3] != 16 or info[1] not in (1, 2):
            res.errors.append(f"pack.json music[{key!r}]: {rel} is not PCM16 mono/stereo (tag {info[0]}, {info[3]} bit, {info[1]} ch)")
    levels, scene_gates = {}, {}
    for s in man["scenes"]:
        lp = os.path.join(pack, "scenes", s, "level.json")
        if not os.path.isfile(lp):
            res.errors.append(f"scene {s}: missing scenes/{s}/level.json")
            continue
        lv = _load(lp, res)
        if lv is None:
            continue
        levels[s] = lv
        validate_level(pack, s, lv, res, scene_gates)
        mu = lv.get("music") if isinstance(lv, dict) else None
        if isinstance(mu, str) and mu not in (man.get("music") or {}) and not os.path.isfile(os.path.join(pack, mu)):
            res.errors.append(f"scene {s}: music {mu!r} is neither a manifest key nor a file")
    externals = 0
    for s, lv in levels.items():
        for g in lv.get("gates") or []:
            if not isinstance(g, dict):
                continue
            t, ep = g.get("targetScene"), g.get("entryPoint")
            if t in levels:
                if ep and ep not in scene_gates.get(t, set()):
                    res.errors.append(f"scene {s} gate {g.get('name')!r}: entry point {ep!r} not found in {t}")
            else:
                externals += 1
    if levels and externals == 0:
        res.warnings.append("no gate leads outside the pack (the mod needs an entry gate)")
    ad = os.path.join(pack, "actors")
    if os.path.isdir(ad):
        for name in sorted(os.listdir(ad)):
            if os.path.isdir(os.path.join(ad, name)):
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
