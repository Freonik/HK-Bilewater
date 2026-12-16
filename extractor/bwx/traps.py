"""Scripted Bilewater traps -> level["traps"] (see docs/TRAPS.md and mod/src/Pack/PackModel.Traps.cs).

Called by LevelBuilder.build() after the level is built: extract_traps(builder, ox, oy) returns a list of dicts
{"type", "path", "x", "y", "rot", "params": {str: float}, "links": [path, ...]} in SHIFTED room coordinates (the
builder subtracts (ox, oy) from everything).

Traps are recognised by GameObject names from research/bilewater.md §1.7 (hk-fsms object names):
  tripwire       "Swamp Trap Wire"                 (Shadow_10, Shadow_12)
  stake_shooter  "Swamp Stake Shooter"             (inside "Swamp Stake Shooter Folder"; slots "Stake L/M/R")
  spike_ball     "stake_trap_swing(_repeater)"     (Shadow_05, Shadow_10, Groal arena)
  crumble_plat   "moss_crumble_plat"               (Shadow_02/09/10/12/13/16/19)
  fake_bench     "Fake Bench Collapser"            (Shadow_15)
Only the outermost match of a type is exported (a "stake_trap_swing" inside a "stake_trap_swing_repeater" is
the same trap). Pure Python, no UnityPy: works on the SceneGraph like builder.py.
"""
import math
import re

from . import geom
from .log import LOG

TRIPWIRE = "tripwire"
STAKE_SHOOTER = "stake_shooter"
SPIKE_BALL = "spike_ball"
CRUMBLE_PLAT = "crumble_plat"
FAKE_BENCH = "fake_bench"
TYPES = (TRIPWIRE, STAKE_SHOOTER, SPIKE_BALL, CRUMBLE_PLAT, FAKE_BENCH)

# order matters: the first pattern that matches a name wins
PATTERNS = (
    (FAKE_BENCH, re.compile(r"fake\s*bench\s*collapser", re.I)),
    (TRIPWIRE, re.compile(r"trap\s*_?wire|trip\s*_?wire", re.I)),
    (STAKE_SHOOTER, re.compile(r"stake\s*_?shooter(?!\s*_?folder)", re.I)),
    (SPIKE_BALL, re.compile(r"stake_?\s*trap_?\s*swing|spike\s*_?ball\s*_?trap", re.I)),
    (CRUMBLE_PLAT, re.compile(r"moss_?\s*crumble_?\s*plat|crumble_?\s*plat", re.I)),
)
FOLDER_RE = re.compile(r"stake\s*_?shooter\s*_?folder", re.I)
SLOT_RE = re.compile(r"^stake\s*_?\s*([lmr])\b", re.I)
BOSS_DAMAGER_RE = re.compile(r"boss\s*damager", re.I)
COLLIDERS = ("BoxCollider2D", "PolygonCollider2D", "EdgeCollider2D", "CircleCollider2D", "CapsuleCollider2D")

# research/bilewater.md §1.7 [FSM] timings, written into params so the pack documents what the mod plays
WIRE_DELAY = 0.1            # "Wire Hit" anim, then TRAP after 0.1 s
STAKE_APPEAR = 0.65         # "Stake Appear", launch after 0.65 s
STAKE_SPREAD = 2.0          # +-2 deg random spread
STAKE_SPEED = 30.0          # TUNE: Stilkin Trapper throws the same Swamp Stake Projectile at 30 u/s (§3.2)
SWING_ANTIC = 1.3
SWING_RAMP = 2.75
SWING_OMEGA = 140.0
SWING_SWEEP = 180.0         # FSM stops at 181 / 359 deg: a half turn through straight down
DEFAULT_BALL_LENGTH = 6.0   # TUNE (no ball collider found)
DEFAULT_BALL_RADIUS = 1.4   # TUNE (same as the arena ball in mod/src/Boss/SpikeBallTrap.cs)
DEFAULT_BALL_DAMAGE = 2     # TUNE: research §5.3 suggests 2 masks for the spike ball
NEAREST_LINK_DIST = 20.0


def classify(name):
    """Trap type of a GameObject name, or None."""
    for typ, rx in PATTERNS:
        if rx.search(name or ""):
            return typ
    return None


def _r(v):
    return round(float(v), 4)


def _num(v, default=0.0):
    try:
        f = float(v)
    except (TypeError, ValueError):
        return default
    return default if math.isnan(f) or math.isinf(f) else f


def _axis_angle(m, ax=1.0, ay=0.0):
    """World angle (deg, 0 = +X, CCW) of the local direction (ax, ay) under matrix m."""
    dx = m[0][0] * ax + m[0][1] * ay
    dy = m[1][0] * ax + m[1][1] * ay
    if abs(dx) < 1e-9 and abs(dy) < 1e-9:
        return 0.0
    return math.degrees(math.atan2(dy, dx)) % 360.0


class _Ctx:
    def __init__(self, b, ox, oy):
        self.b = b
        self.g = b.g
        self.ox = ox
        self.oy = oy

    def pos(self, nid):
        x, y, _ = geom.position(self.g.world(nid))
        return x, y

    def shifted(self, x, y):
        return _r(x - self.ox), _r(y - self.oy)

    def shapes(self, nid):
        """World shapes of the colliders on nid and its descendants: list of (points, closed, comp, node id)."""
        out = []
        for a in [nid] + self.g.descendants(nid):
            n = self.g.nodes[a]
            for c in n.comps:
                if c.type not in COLLIDERS or not isinstance(c.data, dict) or not c.enabled:
                    continue
                try:
                    for pts, closed in self.b.collider_shapes(a, c):
                        out.append((pts, closed, c, a))
                except Exception as e:  # unreadable shape: the trap still gets its defaults
                    LOG.debug("    trap collider %s: %r", self.g.path(a), e)
        return out

    def bbox_params(self, params, shapes, solid=None):
        """minX/minY/maxX/maxY (shifted) of the shapes (solid: True only non-triggers, False only triggers)."""
        pts = []
        for p, _closed, c, _a in shapes:
            trig = bool(_num(c.get("m_IsTrigger", 0)))
            if solid is True and trig or solid is False and not trig:
                continue
            pts.extend(p)
        bb = geom.bbox(pts)
        if not bb:
            return False
        params["minX"], params["minY"] = self.shifted(bb[0], bb[1])
        params["maxX"], params["maxY"] = self.shifted(bb[2], bb[3])
        return True


def find_traps(b):
    """[(type, node id)] of the outermost trap objects (visible, not editor-only, not part of an enemy)."""
    g = b.g
    hits = {}
    for nid, n in g.nodes.items():
        typ = classify(n.name)
        if typ is not None:
            hits[nid] = typ
    out = []
    enemy_parts = getattr(b, "enemy_parts", set())
    for nid, typ in hits.items():
        if any(hits.get(a) == typ for a in g.ancestors(nid)):
            continue                       # inner part of the same trap
        if nid in enemy_parts:
            continue
        out.append((typ, nid))
    out.sort(key=lambda t: g.path(t[1]))
    return out


def _pptrs(obj, depth=0, out=None):
    """Every PPtr-like dict ({m_FileID, m_PathID != 0}) inside a parsed component."""
    if out is None:
        out = []
    if depth > 14 or len(out) > 4000:
        return out
    if isinstance(obj, dict):
        if "m_PathID" in obj and "m_FileID" in obj:
            if _num(obj.get("m_PathID")) != 0:
                out.append(obj)
            return out
        for v in obj.values():
            _pptrs(v, depth + 1, out)
    elif isinstance(obj, (list, tuple)):
        for v in obj:
            _pptrs(v, depth + 1, out)
    return out


def _target_root(g, nid, targets):
    """The link target a node belongs to: itself/ancestor that is a folder, shooter or spike ball."""
    for a in g.chain(nid):
        if a in targets:
            return a
    return None


def _wire_links(ctx, wire, targets):
    """Paths the wire fires, and how they were found (0 = FSM reference, 1 = same parent group, 2 = nearest)."""
    g, b = ctx.g, ctx.b
    found = []
    for a in [wire] + g.descendants(wire):
        for c in g.nodes[a].comps:
            if c.type != "MonoBehaviour" or c.script != "PlayMakerFSM":
                continue
            d = c.data
            if not isinstance(d, dict):
                continue
            for p in _pptrs(d):
                try:
                    t = b.res.node_of(p, c)
                except Exception:
                    t = None
                if t is None or t not in g.nodes:
                    continue
                r = _target_root(g, t, targets)
                if r is not None and r not in found:
                    found.append(r)
    if found:
        return found, 0
    # same parent group: targets under the wire's parent (siblings and their children)
    parent = g.nodes[wire].parent
    if parent is not None:
        sib = [t for t in targets if parent in g.ancestors(t)]
        # a whole-scene grouping object ("Traps", "_Scenery") would link every wire to everything: only accept
        # the group when it holds at most 2 wires
        wires_in_group = [w for w in getattr(ctx, "wires", ()) if parent in g.ancestors(w)]
        if sib and len(wires_in_group) <= 2:
            return sorted(sib, key=lambda t: g.path(t)), 1
    wx, wy = ctx.pos(wire)
    best, bd = None, NEAREST_LINK_DIST
    for t in targets:
        tx, ty = ctx.pos(t)
        d = math.hypot(tx - wx, ty - wy)
        if d < bd:
            best, bd = t, d
    return ([best], 2) if best is not None else ([], -1)


def _spike_ball(ctx, nid, params):
    g = ctx.g
    m = g.world(nid)
    px, py = ctx.pos(nid)
    shapes = ctx.shapes(nid)
    ball = None
    for pts, closed, c, a in shapes:
        if BOSS_DAMAGER_RE.search(g.nodes[a].name):
            continue
        has_dh = g.nodes[a].find("MonoBehaviour", "DamageHero") is not None
        bb = geom.bbox(pts)
        if not bb:
            continue
        cx, cy = (bb[0] + bb[2]) / 2, (bb[1] + bb[3]) / 2
        dist = math.hypot(cx - px, cy - py)
        key = (1 if has_dh else 0, dist)
        if ball is None or key > ball[0]:
            ball = (key, cx, cy, bb, a)
    if ball is not None and ball[0][1] > 0.5:
        _, cx, cy, bb, a = ball
        params["length"] = _r(math.hypot(cx - px, cy - py))
        params["angle"] = _r(math.degrees(math.atan2(cy - py, cx - px)) % 360.0)
        params["radius"] = _r(max(0.3, min(4.0, min(bb[2] - bb[0], bb[3] - bb[1]) / 2)))
        dh = g.nodes[a].find("MonoBehaviour", "DamageHero")
        if dh is None:
            dh = next((g.nodes[x].find("MonoBehaviour", "DamageHero") for x in g.chain(a)
                       if g.nodes[x].find("MonoBehaviour", "DamageHero") is not None), None)
        if dh is not None:
            params["damage"] = float(max(1, int(_num(dh.get("damageDealt", DEFAULT_BALL_DAMAGE), DEFAULT_BALL_DAMAGE))))
        params["guess"] = 0.0
    else:
        # FSM: rests at 359 / 181 deg and swings through 270 (straight down): the ball hangs along local +X
        params["length"] = DEFAULT_BALL_LENGTH
        params["angle"] = _r(_axis_angle(m))
        params["radius"] = DEFAULT_BALL_RADIUS
        params["guess"] = 1.0
    params.setdefault("damage", float(DEFAULT_BALL_DAMAGE))
    params.update({"antic": SWING_ANTIC, "ramp": SWING_RAMP, "omega": SWING_OMEGA, "sweep": SWING_SWEEP})


def _stake_shooter(ctx, nid, params):
    g = ctx.g
    m = g.world(nid)
    slots = {}
    for a in g.descendants(nid):
        mm = SLOT_RE.match(g.nodes[a].name or "")
        if mm:
            slots.setdefault(mm.group(1).upper(), a)
    order = [k for k in ("L", "M", "R") if k in slots]
    pts = [ctx.pos(slots[k]) for k in order]
    for i, (x, y) in enumerate(pts):
        params[f"s{i}x"], params[f"s{i}y"] = ctx.shifted(x, y)
    params["slots"] = float(len(pts))
    if "L" in slots and "R" in slots:
        (lx, ly), (rx, ry) = ctx.pos(slots["L"]), ctx.pos(slots["R"])
        if math.hypot(rx - lx, ry - ly) > 1e-3:
            # the slots lie across the firing direction: facing forward, L is on the left -> forward = (R - L) + 90 deg
            params["angle"] = _r((math.degrees(math.atan2(ry - ly, rx - lx)) + 90.0) % 360.0)
            params["angleFrom"] = 1.0
    if "angle" not in params:
        params["angle"] = _r(_axis_angle(m))   # UNCERTAIN: "along the shooter's rotation" (local +X)
        params["angleFrom"] = 0.0
    params.update({"appear": STAKE_APPEAR, "spread": STAKE_SPREAD, "speed": STAKE_SPEED, "damage": 1.0})


def extract_traps(builder, ox, oy):
    """level["traps"] of the scene (see module doc). Never raises for one broken trap: it is logged and skipped."""
    g = builder.g
    ctx = _Ctx(builder, ox, oy)
    found = find_traps(builder)
    stats = {"found": len(found), "skipped_hidden": 0, "failed": 0}
    visible = []
    for typ, nid in found:
        try:
            if builder.editor_only(nid) or (not builder.visible(nid) and builder.wave_of(nid) < 0):
                stats["skipped_hidden"] += 1
                continue
        except Exception:
            pass
        visible.append((typ, nid))
    # link targets: shooter folders, shooters, spike balls
    targets = set()
    for n in g.nodes.values():
        if FOLDER_RE.search(n.name or ""):
            targets.add(n.id)
    for typ, nid in visible:
        if typ in (STAKE_SHOOTER, SPIKE_BALL):
            targets.add(nid)
    ctx.wires = [nid for typ, nid in visible if typ == TRIPWIRE]
    out = []
    for typ, nid in visible:
        try:
            n = g.nodes[nid]
            x, y = ctx.pos(nid)
            sx, sy = ctx.shifted(x, y)
            t = {"type": typ, "path": g.path(nid), "x": sx, "y": sy, "rot": _r(_axis_angle(g.world(nid))),
                 "params": {}, "links": []}
            p = t["params"]
            w = builder.wave_of(nid)
            if w >= 0:
                p["wave"] = float(w)
            if typ == TRIPWIRE:
                shapes = ctx.shapes(nid)
                if not ctx.bbox_params(p, shapes, solid=False) and not ctx.bbox_params(p, shapes):
                    p["minX"], p["minY"] = ctx.shifted(x - 0.3, y - 1.5)
                    p["maxX"], p["maxY"] = ctx.shifted(x + 0.3, y + 1.5)
                links, how = _wire_links(ctx, nid, targets)
                t["links"] = [g.path(a) for a in links]
                p["linkFrom"] = float(how)
                p["delay"] = WIRE_DELAY
                p["cameraMargin"] = 6.0
                if not links:
                    LOG.info("    trap wire %s fires nothing (no shooter found)", t["path"])
            elif typ == STAKE_SHOOTER:
                _stake_shooter(ctx, nid, p)
            elif typ == SPIKE_BALL:
                _spike_ball(ctx, nid, p)
            elif typ in (CRUMBLE_PLAT, FAKE_BENCH):
                shapes = ctx.shapes(nid)
                if not ctx.bbox_params(p, shapes, solid=True):
                    if not ctx.bbox_params(p, shapes):
                        p["minX"], p["minY"] = ctx.shifted(x - 1.5, y - 0.4)
                        p["maxX"], p["maxY"] = ctx.shifted(x + 1.5, y + 0.4)
                        p["guess"] = 1.0
                if typ == FAKE_BENCH:
                    bench = next((a for a in g.descendants(nid) if "restbench" in (g.nodes[a].name or "").lower()), None)
                    if bench is not None:
                        p["benchX"], p["benchY"] = ctx.shifted(*ctx.pos(bench))
            out.append(t)
            LOG.debug("    trap %s %s at (%.2f, %.2f)", typ, t["path"], sx, sy)
        except Exception as e:
            stats["failed"] += 1
            LOG.info("    trap %s skipped: %r", g.path(nid), e)
    # drop links to traps that were not exported (hidden) but keep folder links (folders are not traps)
    exported = {t["path"] for t in out}
    for t in out:
        t["links"] = [l for l in t["links"] if l in exported or any(e.startswith(l + "/") for e in exported)]
    stats["exported"] = len(out)
    try:
        builder.stats["traps"] = stats
    except Exception:
        pass
    return out
