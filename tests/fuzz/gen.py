#!/usr/bin/env python3
"""Random-but-plausible Bilewater level-pack generator for the fuzz harness (tests/fuzz).

gen_case(seed, case_dir) writes
    <case_dir>/pack/...            the level pack (pack.json, scenes/<S>/level.json, sprites, audio)
    <case_dir>/settings.json       EntryScene / EntryGate settings handed to WorldPlan.Build by the runner
    <case_dir>/outside.png|wav     files OUTSIDE the pack (targets of path-traversal mutations)
and returns a short description (list of applied mutations). Fully deterministic for a given seed.

About 1/3 of the packs are "clean" (built to pass validate_pack.py --strict); the rest get 1..4 mutations from
MUTATIONS (malformed JSON, wrong format, weird names, NaN/inf/huge/negative numbers, broken colliders, broken gate
graphs, missing/corrupt PNG/WAV, path traversal, ...). JSON is written by our own writer so that NaN / Infinity /
1e39 / 2**70 / -0.0 literals and raw garbage can be emitted exactly.
"""
import json
import math
import os
import random
import shutil
import struct
import zlib

EXTERNAL = ["Aqueduct_04", "Bone_East_08", "Dust_05", "Waterways_01", "Shadow_99_missing"]
ENEMY_TYPES = ["Swamp Muckman", "Swamp Muckman Tall", "Swamp Mosquito", "Swamp Goomba", "Bloat Roach",
               "Dustroach Pollywog", "Swamp Drifter", "Unknown Thing"]
ROLES = ["terrain", "spikes", "maggot", "water", "damage", "camera", "other"]


# ------------------------------------------------------------------------------------------- JSON writer
class Raw(str):
    """A literal JSON token written verbatim (e.g. '1e39', 'NaN', '123456789012345678901234')."""


def dumps(v, rng=None):
    if isinstance(v, Raw):
        return str(v)
    if v is None:
        return "null"
    if v is True:
        return "true"
    if v is False:
        return "false"
    if isinstance(v, int):
        return str(v)
    if isinstance(v, float):
        if math.isnan(v):
            return "NaN"
        if math.isinf(v):
            return "Infinity" if v > 0 else "-Infinity"
        return repr(v)
    if isinstance(v, str):
        return json.dumps(v, ensure_ascii=bool(rng and rng.random() < 0.5))
    if isinstance(v, (list, tuple)):
        return "[" + ",".join(dumps(x, rng) for x in v) + "]"
    if isinstance(v, dict):
        return "{" + ",".join(json.dumps(str(k)) + ":" + dumps(x, rng) for k, x in v.items()) + "}"
    raise TypeError(type(v))


# ------------------------------------------------------------------------------------------- binary assets
def png_bytes(w=1, h=1, rgba=(80, 70, 50, 255)):
    def chunk(t, d):
        return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xFFFFFFFF)
    raw = b"".join(b"\x00" + bytes(rgba) * w for _ in range(h))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b""))


def wav_bytes(channels=1, rate=22050, bits=16, frames=200, fmt_tag=1, extensible=False, data_size=None,
              junk_before_fmt=False, data_before_fmt=False, fmt_size=None, rng=None):
    rng = rng or random.Random(0)
    bps = max(1, bits // 8)
    samples = bytes(rng.getrandbits(8) for _ in range(frames * channels * bps))
    if extensible:
        fmt = struct.pack("<HHIIHH", 0xFFFE, channels, rate, rate * channels * bps, channels * bps, bits)
        fmt += struct.pack("<HHI", 22, bits, 0) + struct.pack("<H", fmt_tag) + b"\x00\x00\x00\x00\x10\x00\x80\x00\x00\xaa\x00\x38\x9b\x71"
    else:
        fmt = struct.pack("<HHIIHH", fmt_tag, channels, rate, rate * channels * bps, channels * bps, bits)
    fsz = len(fmt) if fmt_size is None else fmt_size
    fmt_chunk = b"fmt " + struct.pack("<I", fsz & 0xFFFFFFFF) + fmt
    dsz = len(samples) if data_size is None else data_size
    data_chunk = b"data" + struct.pack("<I", dsz & 0xFFFFFFFF) + samples
    junk = b"LIST" + struct.pack("<I", 5) + b"abcde\x00"
    body = b""
    if junk_before_fmt:
        body += junk
    body += (data_chunk + fmt_chunk) if data_before_fmt else (fmt_chunk + data_chunk)
    return b"RIFF" + struct.pack("<I", (4 + len(body)) & 0xFFFFFFFF) + b"WAVE" + body


# ------------------------------------------------------------------------------------------- pack model
class Pack:
    """In-memory pack: manifest dict, levels {folder: dict}, files {relpath: bytes}. Raw text overrides allowed."""

    def __init__(self):
        self.manifest = None
        self.manifest_raw = None          # bytes written instead of the manifest (malformed JSON)
        self.no_manifest = False
        self.levels = {}                  # folder name -> level dict
        self.level_raw = {}               # folder name -> bytes
        self.no_level = set()
        self.files = {}                   # pack-relative path -> bytes
        self.outside = {}                 # case-relative path (outside the pack) -> bytes
        self.settings = {"entryScene": "", "entryGate": ""}
        self.notes = []

    def write(self, case_dir, rng):
        pack = os.path.join(case_dir, "pack")
        if os.path.isdir(case_dir):
            shutil.rmtree(case_dir)
        os.makedirs(pack)
        for rel, data in self.outside.items():
            _write(os.path.join(case_dir, rel), data)
        for rel, data in self.files.items():
            _write(os.path.join(pack, rel), data)
        if not self.no_manifest:
            data = self.manifest_raw if self.manifest_raw is not None else dumps(self.manifest, rng).encode("utf-8", "surrogatepass")
            _write(os.path.join(pack, "pack.json"), data)
        for folder in set(self.levels) | set(self.level_raw):
            if folder in self.no_level:
                continue
            if folder in self.level_raw:
                data = self.level_raw[folder]
            else:
                data = dumps(self.levels[folder], rng).encode("utf-8", "surrogatepass")
            _write(os.path.join(pack, "scenes", folder, "level.json"), data)
        with open(os.path.join(case_dir, "settings.json"), "w", encoding="utf-8") as fh:
            json.dump(self.settings, fh, ensure_ascii=True)


def _write(path, data):
    # Scene names like '../escaped' stay inside the case folder (only one '..' level is ever generated).
    try:
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "wb") as fh:
            fh.write(data)
    except (OSError, ValueError, UnicodeEncodeError):
        pass  # unwritable names (too long, NUL, lone surrogates): the file is simply missing


# ------------------------------------------------------------------------------------------- clean generator
def room_count(rng):
    r = rng.random()
    if r < 0.15:
        return 1
    if r < 0.55:
        return rng.randint(2, 6)
    if r < 0.85:
        return rng.randint(7, 20)
    return rng.randint(21, 60)


SIDES = ["left", "right", "top", "bot", "door"]
OPP = {"left": "right", "right": "left", "top": "bot", "bot": "top", "door": "door"}


class RoomGen:
    def __init__(self, rng, name):
        self.rng = rng
        self.name = name
        self.w = rng.choice([29.2, 30.0, round(rng.uniform(29.2, 160.0), 2)])
        self.h = rng.choice([16.6, 20.0, round(rng.uniform(16.6, 90.0), 2)])
        self.count = {s: 0 for s in SIDES}
        self.gates = []

    def new_gate(self, side, target, entry):
        self.count[side] += 1
        name = side + str(self.count[side])
        rng, w, h = self.rng, self.w, self.h
        if side == "left":
            x, y, rx = 0.5, 5.0, 2.5
        elif side == "right":
            x, y, rx = w - 0.5, 5.0, w - 2.5
        elif side == "top":
            x, y = round(rng.uniform(3, w - 3), 2), h - 0.5
            rx = x
        elif side == "bot":
            x, y = round(rng.uniform(3, w - 3), 2), 0.5
            rx = x
        else:
            x, y = round(rng.uniform(3, w - 3), 2), 3.5
            rx = x
        g = {"name": name, "x": x, "y": y, "w": 1.0 if side in ("left", "right") else 4.0,
             "h": 5.0 if side in ("left", "right", "door") else 1.0, "targetScene": target, "entryPoint": entry,
             "respawnX": rx, "respawnY": 3.0, "respawnFacingRight": side != "right"}
        self.gates.append(g)
        return g

    def level(self, pack, music_key):
        rng, w, h = self.rng, self.w, self.h
        box = lambda x0, y0, x1, y1: [[x0, y0], [x1, y0], [x1, y1], [x0, y1]]
        cols = [{"shape": "poly", "points": box(0.0, 0.0, w, 2.0), "trigger": False, "role": "terrain", "damage": 1,
                 "path": "floor"}]
        for i in range(rng.randint(0, 4)):          # platforms (above the respawn band)
            x0 = round(rng.uniform(0, w - 4), 2)
            y0 = round(rng.uniform(10.0, h - 1.5), 2)
            cols.append({"shape": "poly", "points": box(x0, y0, x0 + 3.0, y0 + 0.5), "trigger": False,
                         "role": "terrain", "damage": 1, "path": f"plat{i}"})
        for i in range(rng.randint(0, 3)):          # triggers
            role = rng.choice(["spikes", "maggot", "water", "damage", "camera", "other"])
            x0 = round(rng.uniform(0, w - 6), 2)
            cols.append({"shape": "poly", "points": box(x0, 2.0, x0 + 5.0, 3.5), "trigger": True, "role": role,
                         "damage": 1, "path": f"{role}{i}"})
        if rng.random() < 0.4:                       # star polygon (self-intersection-free, non-zero area)
            cx, cy, n = w / 2, min(h - 3, 12.0), rng.randint(5, 40)
            pts = []
            for k in range(n):
                a = 2 * math.pi * k / n
                r = 1.5 if k % 2 else 2.5
                pts.append([round(cx + r * math.cos(a), 4), round(cy + r * math.sin(a), 4)])
            cols.append({"shape": "poly", "points": pts, "trigger": False, "role": "terrain", "damage": 1,
                         "path": "star"})
        if rng.random() < 0.5:
            pts = [[round(rng.uniform(0, w), 2), round(rng.uniform(10, h - 1), 2)] for _ in range(rng.randint(2, 6))]
            cols.append({"shape": "edge", "points": pts, "trigger": False, "role": "terrain", "damage": 1,
                         "path": "edge"})
        sprites = []
        for i in range(rng.randint(0, 3)):
            rel = f"sprites/s{i}.png"
            pack.files[f"scenes/{self.name}/{rel}"] = png_bytes(rng.randint(1, 3), rng.randint(1, 3))
            sprites.append({"png": rel, "path": "Bench/RestBench" if rng.random() < 0.1 else f"spr{i}",
                            "x": round(rng.uniform(0, w), 2), "y": round(rng.uniform(0, h), 2), "z": 0.0,
                            "rot": 0.0, "sx": 1.0, "sy": 1.0, "ppu": 64.0, "pivotX": 0.5, "pivotY": 0.5,
                            "sortingLayer": "Default", "order": rng.randint(-5, 5), "color": None,
                            "flipX": False, "flipY": False})
        enemies = []
        for i in range(rng.randint(0, 4)):
            enemies.append({"type": rng.choice(ENEMY_TYPES), "path": f"e{i}", "x": round(rng.uniform(1, w - 1), 2),
                            "y": 3.0, "facingRight": rng.random() < 0.5, "wave": rng.choice([-1, -1, 0, 1, 4])})
        lvl = {"name": self.name, "width": w, "height": h, "music": music_key, "sprites": sprites,
               "colliders": cols, "gates": self.gates, "enemies": enemies}
        if rng.random() < 0.1:
            lvl["boss"] = {"type": "Swamp Shaman", "path": "Boss", "x": w / 2, "y": 3.0, "facingRight": False,
                           "wave": 5}
        return lvl


def clean_pack(rng):
    n = room_count(rng)
    names = []
    for i in range(n):
        names.append("Shadow_%02d" % (i + 1) if rng.random() < 0.9 or i == 0 else "Room_%d_%d" % (i, rng.randint(0, 99)))
    names = list(dict.fromkeys(names))
    rooms = [RoomGen(rng, nm) for nm in names]
    # entry gate (external) in the first room
    rooms[0].new_gate(rng.choice(["left", "left", "door", "bot"]), rng.choice(EXTERNAL[:3]), "right1")
    # spanning tree + extra edges (cycles, parallel edges)
    edges = [(rng.randrange(0, i), i) for i in range(1, len(rooms))]
    for _ in range(rng.randint(0, len(rooms))):
        a, b = rng.randrange(len(rooms)), rng.randrange(len(rooms))
        if a != b:
            edges.append((a, b))
    for a, b in edges:
        side = rng.choice(SIDES)
        ga = rooms[a].new_gate(side, rooms[b].name, None)
        gb = rooms[b].new_gate(OPP[side], rooms[a].name, ga["name"])
        ga["entryPoint"] = gb["name"] if rng.random() < 0.85 else None
        if rng.random() < 0.1:
            gb["entryPoint"] = None
    for r in rooms:                                    # some extra sealed external gates
        if rng.random() < 0.15:
            r.new_gate(rng.choice(SIDES), rng.choice(EXTERNAL), rng.choice([None, "left1"]))
    p = Pack()
    music = {}
    if rng.random() < 0.7:
        for key in ("area", "boss"):
            rel = f"audio/{key}.wav"
            p.files[rel] = wav_bytes(channels=rng.choice([1, 2]), rate=rng.choice([22050, 44100, 48000]),
                                     frames=rng.randint(1, 600), rng=rng, junk_before_fmt=rng.random() < 0.2)
            music[key] = rel
    for r in rooms:
        key = rng.choice(["area", "boss", None]) if music else None
        p.levels[r.name] = r.level(p, key)
    p.manifest = {"format": 1, "source": "fuzz", "scenes": [r.name for r in rooms], "music": music,
                  "generator": "fuzz_gen"}
    if rng.random() < 0.2:
        p.settings["entryScene"] = rng.choice(names + ["", "Nope_01"])
        lv = p.levels.get(p.settings["entryScene"])
        if lv and lv["gates"] and rng.random() < 0.7:
            p.settings["entryGate"] = rng.choice(lv["gates"])["name"]
        elif rng.random() < 0.3:
            p.settings["entryGate"] = rng.choice(["nogate", "left1", "door_left1"])
    return p


# ------------------------------------------------------------------------------------------- mutations
WEIRD_NUM = [float("nan"), float("inf"), float("-inf"), Raw("1e39"), Raw("-1e39"), Raw("3.4e38"), 1e30, -1e30, 1e9,
             -1e9, 1e6, -5.0, 0.0, -0.0, 1e-30, Raw("123456789012345678901234567890"), Raw("9223372036854775808"),
             2147483648, "12", None, True, [], {}]
WEIRD_NAMES = ["Шадоу_01", "影の部屋", "Shadow_\U0001F41B", "../escaped", "a/b", "a\\b", "C:x", " Shadow_01", "Shadow_01 ",
               "x..y", ".", "", "tab\tname", "bell\u0007", "Shadow_0" + "x" * 300, "con", "q|uote\"<>*?", "nul\u0000x",
               "\ud800lone", "Shadow_01.", "Shadow_01"]


def _levels(p):
    return [lv for lv in p.levels.values() if isinstance(lv, dict)]


def _pick_level(p, rng):
    lv = _levels(p)
    return rng.choice(lv) if lv else None


def m_manifest_missing(p, rng):
    p.no_manifest = True


def m_manifest_malformed(p, rng):
    text = dumps(p.manifest).encode("utf-8", "surrogatepass")
    p.manifest_raw = rng.choice([text[: rng.randint(0, max(0, len(text) - 1))], b"", b"null", b"[]", b"{}", b"5",
                                 b"\xef\xbb\xbf" + text, b"\xff\xfe\x00garbage", text + b"}", text.replace(b":", b"=", 1),
                                 b"{\"format\":1,\"scenes\":[\"Shadow_01\",],}"])


def m_format(p, rng):
    v = rng.choice([0, 2, -1, "1", 1.5, None, Raw("1e0"), True, Raw("1.0"), 4294967297, "DEL"])
    if v == "DEL":
        p.manifest.pop("format", None)
    else:
        p.manifest["format"] = v


def m_scenes_list(p, rng):
    sc = list(p.manifest["scenes"])
    op = rng.randrange(7)
    if op == 0:
        p.manifest["scenes"] = rng.choice([None, [], "Shadow_01", {"a": 1}])
    elif op == 1 and sc:
        p.manifest["scenes"] = sc + [rng.choice(sc)]                     # duplicate
    elif op == 2:
        p.manifest["scenes"] = sc + ["Shadow_77"]                         # no folder
    elif op == 3:
        p.manifest["scenes"] = sc + [None, 5]
    elif op == 4 and sc:
        rng.shuffle(sc)
        p.manifest["scenes"] = sc
    elif op == 5 and len(sc) > 1:
        p.manifest["scenes"] = sc[1:]                                     # orphan level folder
    else:
        p.manifest.pop("scenes", None)


def m_scene_name(p, rng):
    old = rng.choice(list(p.levels)) if p.levels else None
    if old is None:
        return
    new = rng.choice(WEIRD_NAMES)
    if new in p.levels:
        return
    lv = p.levels.pop(old)
    lv["name"] = new
    p.levels[new] = lv
    files = {}
    for rel, data in p.files.items():
        pre = f"scenes/{old}/"
        files[(f"scenes/{new}/" + rel[len(pre):]) if rel.startswith(pre) else rel] = data
    p.files = files
    p.manifest["scenes"] = [new if s == old else s for s in p.manifest["scenes"]]
    for l2 in _levels(p):
        for g in l2.get("gates") or []:
            if isinstance(g, dict) and g.get("targetScene") == old:
                g["targetScene"] = new


def m_level_missing(p, rng):
    if p.levels:
        p.no_level.add(rng.choice(list(p.levels)))


def m_level_malformed(p, rng):
    if not p.levels:
        return
    k = rng.choice(list(p.levels))
    text = dumps(p.levels[k]).encode("utf-8", "surrogatepass")
    p.level_raw[k] = rng.choice([text[: rng.randint(0, max(0, len(text) - 1))], b"null", b"[]", b"5", b"\"x\"",
                                 b"\xef\xbb\xbf" + text, b"{}", text.replace(b"\"width\"", b"\"width\":[],\"w2\"", 1)])


def m_level_name_mismatch(p, rng):
    lv = _pick_level(p, rng)
    if lv:
        lv["name"] = rng.choice(["Other_01", None, "", 5])


def m_size(p, rng):
    lv = _pick_level(p, rng)
    if lv:
        lv[rng.choice(["width", "height"])] = rng.choice(WEIRD_NUM + [5.0, 29.19, 16.59, 1e30, 3e38])


def m_coord(p, rng):
    lv = _pick_level(p, rng)
    if not lv:
        return
    kinds = [("sprites", ["x", "y", "z", "ppu", "pivotX", "rot", "sx"]),
             ("gates", ["x", "y", "w", "h", "respawnX", "respawnY"]),
             ("enemies", ["x", "y", "wave"])]
    key, fields = rng.choice(kinds)
    items = [i for i in (lv.get(key) or []) if isinstance(i, dict)]
    if items:
        rng.choice(items)[rng.choice(fields)] = rng.choice(WEIRD_NUM)
    elif isinstance(lv.get("boss"), dict):
        lv["boss"][rng.choice(["x", "y"])] = rng.choice(WEIRD_NUM)


def m_collider(p, rng):
    lv = _pick_level(p, rng)
    if not lv:
        return
    w = lv["width"] if isinstance(lv.get("width"), (int, float)) and math.isfinite(lv["width"]) else 40.0
    h = lv["height"] if isinstance(lv.get("height"), (int, float)) and math.isfinite(lv["height"]) else 20.0
    op = rng.randrange(12)
    c = {"shape": "poly", "points": [], "trigger": False, "role": "terrain", "damage": 1, "path": "fuzz"}
    if op == 0:
        c["points"] = []
    elif op == 1:
        c["shape"], c["points"] = "edge", [[1.0, 1.0]]
    elif op == 2:
        c["points"] = [[1.0, 1.0], [2.0, 2.0]]
    elif op == 3:
        c["points"] = [[1.0, 1.0], [float("nan"), 2.0], [3.0, 1.0]]
    elif op == 4:
        c["points"] = [[1.0, 1.0, 5.0], [2.0, 2.0], [3.0, 1.0]]
    elif op == 5:
        c["points"] = [[1.0, 1.0], None, [3.0, 1.0]] if rng.random() < 0.5 else [[1.0, 1.0], [2.0], [3.0, 1.0]]
    elif op == 6:                                    # giant polygon
        n = rng.choice([2000, 10000, 50000])
        c["points"] = [[round(rng.uniform(0, w), 3), round(rng.uniform(0, h), 3)] for _ in range(n)]
    elif op == 7:                                    # far coordinates
        m = rng.choice([1e4, 1e6, 1e9, 1e12, 1e20, 1e30, 3e38])
        c["points"] = [[-m, -m], [m, -m], [m, m], [-m, m]]
        c["role"] = rng.choice(["terrain", "spikes", "water", "maggot"])
    elif op == 8:                                    # giant zig-zag edge with far points
        m = rng.choice([1e3, 1e5, 1e7])
        n = rng.choice([500, 1500, 3000])
        c["shape"] = "edge"
        c["points"] = [[(-m if k % 2 else m), round(rng.uniform(0, h), 2)] for k in range(n)]
    elif op == 9:
        c["shape"] = rng.choice(["circle", None, "", "POLY", 3])
        c["points"] = [[1.0, 1.0], [2.0, 2.0], [3.0, 1.0]]
    elif op == 10:
        c["role"] = rng.choice(["lava", None, "", "Terrain", 7])
        c["points"] = [[1.0, 1.0], [2.0, 2.0], [3.0, 1.0]]
    else:
        c = rng.choice([None, 5, "x", {"points": None}, {"shape": "poly", "points": "1,2"}])
    cols = lv.get("colliders")
    if isinstance(cols, list):
        cols.append(c)


def m_gate_graph(p, rng):
    lvs = _levels(p)
    if not lvs:
        return
    names = [lv.get("name") for lv in lvs]
    for _ in range(rng.randint(1, 4)):
        lv = rng.choice(lvs)
        gates = lv.get("gates")
        if not isinstance(gates, list):
            continue
        op = rng.randrange(10)
        if op == 0 and gates:                                   # self loop
            g = rng.choice(gates)
            if isinstance(g, dict):
                g["targetScene"] = lv.get("name")
        elif op == 1 and gates:                                 # dangling target
            g = rng.choice(gates)
            if isinstance(g, dict):
                g["targetScene"] = rng.choice(["Shadow_404", "", None, "shadow_01", ["Shadow_01"], {"a": 1}])
        elif op == 2 and gates:                                 # duplicate name
            g = rng.choice(gates)
            if isinstance(g, dict):
                gates.append(dict(g))
        elif op == 3 and gates:                                 # missing entry point
            g = rng.choice(gates)
            if isinstance(g, dict):
                g["entryPoint"] = rng.choice([None, "nowhere1", "", ["left1"]])
        elif op == 4:                                           # all external / no external
            for g in gates:
                if isinstance(g, dict):
                    g["targetScene"] = rng.choice(EXTERNAL) if rng.random() < 0.5 else rng.choice(names)
        elif op == 5:
            lv["gates"] = []
        elif op == 6 and gates:                                 # names HK cannot classify / weird
            g = rng.choice(gates)
            if isinstance(g, dict):
                g["name"] = rng.choice(["gateA", "", None, "Left1", "exit", "門", "door_left", "topright", 5, ["left1"]])
        elif op == 7:                                           # random extra gates anywhere (cycles)
            g = {"name": rng.choice(SIDES) + str(rng.randint(1, 3)), "x": rng.uniform(-5, 80), "y": rng.uniform(-5, 40),
                 "w": rng.choice([1.0, 0.0, -1.0, 50.0]), "h": rng.choice([4.0, 0.0, 30.0]),
                 "targetScene": rng.choice(names + EXTERNAL), "entryPoint": rng.choice(["left1", "right1", "top1", None]),
                 "respawnX": 2.0, "respawnY": 3.0, "respawnFacingRight": True}
            gates.append(g)
        elif op == 8 and gates:
            gates.append(rng.choice([None, 5, "left1", {}]))
        else:                                                   # far gate
            if gates and isinstance(gates[0], dict):
                gates[0]["x"] = rng.choice([1e6, -1e6, 1e30, 3e38, -3e38])


def m_unknown_field(p, rng):
    lv = _pick_level(p, rng)
    tgt = rng.choice([p.manifest, lv or p.manifest])
    if isinstance(tgt, dict):
        tgt["fuzzExtra"] = 1


def m_png(p, rng):
    pngs = [k for k in p.files if k.endswith(".png")]
    op = rng.randrange(4)
    if op == 0 and pngs:
        del p.files[rng.choice(pngs)]
    elif op == 1 and pngs:
        p.files[rng.choice(pngs)] = rng.choice([b"", b"notapng", png_bytes()[:20]])
    else:
        lv = _pick_level(p, rng)
        if not lv or not isinstance(lv.get("sprites"), list):
            return
        p.outside["outside.png"] = png_bytes()
        rel = rng.choice(["../../../outside.png", "sprites/../../../outside.png", "nul\u0000.png", "q|x.png",
                          "sprites/<a>.png", "", None, "/etc/hostname", "sprites/s0.png"])
        lv["sprites"].append({"png": rel, "x": 1.0, "y": 1.0, "ppu": 64.0, "pivotX": 0.5, "pivotY": 0.5})


def m_music(p, rng):
    op = rng.randrange(10)
    music = p.manifest.get("music") if isinstance(p.manifest, dict) else None
    if not isinstance(music, dict):
        return
    key = rng.choice(["area", "boss"])
    rel = f"audio/{key}.wav"
    music[key] = rel
    if op == 0:
        p.files.pop(rel, None)
    elif op == 1:
        p.files[rel] = wav_bytes(rng=rng)[: rng.randint(0, 40)]                       # truncated (fmt cut)
    elif op == 2:
        p.files[rel] = wav_bytes(bits=24, rng=rng)
    elif op == 3:
        p.files[rel] = wav_bytes(rate=0, rng=rng)
    elif op == 4:
        w = wav_bytes(rng=rng)
        p.files[rel] = w[: w.index(b"data")]                                          # no data chunk
    elif op == 5:
        p.files[rel] = wav_bytes(extensible=True, rng=rng)
    elif op == 6:
        p.files[rel] = wav_bytes(data_size=0xFFFFFFFF, rng=rng)                       # streaming-style size
    elif op == 7:
        p.outside["outside.wav"] = wav_bytes(rng=rng)
        music[key] = rng.choice(["../outside.wav", "audio/../../outside.wav"])
    elif op == 8:
        p.files[rel] = wav_bytes(fmt_size=rng.choice([14, 15, 0]), rng=rng)
    else:
        music[key] = rng.choice(["", None, "nul\u0000.wav", 5])


def m_null_lists(p, rng):
    lv = _pick_level(p, rng)
    if lv:
        lv[rng.choice(["sprites", "colliders", "gates", "enemies"])] = rng.choice([None, {}, "x", [None], [5]])


def m_enemy(p, rng):
    lv = _pick_level(p, rng)
    if not lv:
        return
    op = rng.randrange(4)
    if op == 0 and isinstance(lv.get("enemies"), list):
        lv["enemies"].append({"type": rng.choice(["", None, "Swamp Muckman"]), "x": 1.0, "y": 1.0,
                              "facingRight": False, "wave": rng.choice([-5, -1, 99, 2147483648])})
    elif op == 1:
        lv["boss"] = rng.choice([{}, None, {"type": "Swamp Shaman", "x": float("nan"), "y": 1.0, "facingRight": True,
                                            "wave": 5}, "boss"])
    elif op == 2:
        lv["boss"] = {"type": "Swamp Shaman", "x": 1e30, "y": -1e30, "facingRight": True, "wave": 5}
    else:
        lv["music"] = rng.choice(["nokey", 5, "../outside.wav", None])


def m_many_rooms_no_gates(p, rng):
    for lv in _levels(p):
        lv["gates"] = []


def m_settings(p, rng):
    names = list(p.levels)
    p.settings["entryScene"] = rng.choice(names + ["", "Nope", "../x"]) if names else "Nope"
    p.settings["entryGate"] = rng.choice(["", "left1", "door1", "gateA", "door_gateA", "nope", "left1_2"])


MUTATIONS = [m_manifest_missing, m_manifest_malformed, m_format, m_scenes_list, m_scene_name, m_scene_name,
             m_level_missing, m_level_malformed, m_level_name_mismatch, m_size, m_size, m_coord, m_coord, m_coord,
             m_collider, m_collider, m_collider, m_gate_graph, m_gate_graph, m_gate_graph, m_unknown_field, m_png,
             m_png, m_music, m_music, m_null_lists, m_enemy, m_many_rooms_no_gates, m_settings]


def gen_case(seed, case_dir):
    rng = random.Random(seed)
    p = clean_pack(rng)
    applied = []
    if rng.random() >= 0.34:
        for _ in range(rng.randint(1, 4)):
            m = rng.choice(MUTATIONS)
            try:
                m(p, rng)
                applied.append(m.__name__)
            except Exception as e:      # a mutation that does not apply to an already-mutated pack: skip it
                applied.append(m.__name__ + "(skipped: " + type(e).__name__ + ")")
    p.write(case_dir, rng)
    return applied


if __name__ == "__main__":
    import sys
    s = int(sys.argv[1]) if len(sys.argv) > 1 else 1
    out = sys.argv[2] if len(sys.argv) > 2 else "/tmp/bw-fuzz-one"
    print(gen_case(s, out), "->", out)
