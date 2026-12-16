"""bwx.traps: trap extraction on hand-made scene graphs, plus validation of the "traps" entries of the test pack
(validate_pack.py is owned by another agent, so the trap schema is checked here)."""
import json
import math
import os

import pytest

from bwx import builder as B
from bwx import traps as T
from bwx.log import Report
from bwx.scene_model import Comp, Node, SceneGraph

import make_test_pack


def box(sx, sy, ox=0.0, oy=0.0, trigger=False):
    return Comp("BoxCollider2D", data={"m_Size": {"x": sx, "y": sy}, "m_Offset": {"x": ox, "y": oy},
                                        "m_IsTrigger": trigger, "m_Enabled": 1})


def circle(r, trigger=True):
    return Comp("CircleCollider2D", data={"m_Radius": r, "m_Offset": {"x": 0, "y": 0}, "m_IsTrigger": trigger,
                                           "m_Enabled": 1})


def mb(script, **fields):
    d = {"m_Enabled": 1}
    d.update(fields)
    return Comp("MonoBehaviour", script, data=d)


def pptr(pid):
    return {"m_FileID": 0, "m_PathID": pid}


class Res(B.Resolver):
    def __init__(self, nodes=None):
        self.nodes = nodes or {}

    def node_of(self, p, comp):
        return self.nodes.get(p["m_PathID"])


class G:
    def __init__(self, name="Shadow_10"):
        self.g = SceneGraph(name)

    def node(self, nid, name, parent=None, pos=(0, 0, 0), rot=0.0, scale=(1, 1, 1), active=True, comps=(), layer=0):
        a = math.radians(rot) / 2
        n = Node(nid, name, layer, 0, active, parent, pos, (0, 0, math.sin(a), math.cos(a)), scale)
        for c in comps:
            n.add(c)
        self.g.add(n)
        return n

    def build(self, resolver=None):
        self.g.link()
        b = B.LevelBuilder(self.g, resolver or Res(), B.Options(), None, Report())
        return b.build(), b


def ground(g, nid=1):
    # 100 x 2 floor at y in [-2, 0] -> bounds start at x = -50, y = -2 (shift)
    g.node(nid, "Chunk 0", pos=(0, -1, 0), layer=8, comps=[box(100, 2)])


def shift(b):
    """(dx, dy) added to world coordinates by the builder (room starts at 0,0; height padded to 16.6)."""
    return b.stats["shift"]


def by_type(level, typ):
    return [t for t in level["traps"] if t["type"] == typ]


# ------------------------------------------------------------------------------------------------ classification
def test_classify_names():
    assert T.classify("Swamp Trap Wire (1)") == T.TRIPWIRE
    assert T.classify("Swamp Stake Shooter (3)") == T.STAKE_SHOOTER
    assert T.classify("Swamp Stake Shooter Folder") is None
    assert T.classify("stake_trap_swing_repeater") == T.SPIKE_BALL
    assert T.classify("stake_trap_swing") == T.SPIKE_BALL
    assert T.classify("moss_crumble_plat (4)") == T.CRUMBLE_PLAT
    assert T.classify("Fake Bench Collapser") == T.FAKE_BENCH
    assert T.classify("RestBench") is None
    assert T.classify("Swamp Muckman") is None


# ------------------------------------------------------------------------------------------------ wire + shooters
def wire_scene(fsm_link=True):
    g = G()
    ground(g)
    g.node(10, "Trap Group A", pos=(5, 0, 0))
    fsm = mb("PlayMakerFSM", fsm={"variables": {"gameObjectVariables": [{"name": "Folder", "value": pptr(901)}]}}) \
        if fsm_link else mb("PlayMakerFSM")
    g.node(11, "Swamp Trap Wire (1)", parent=10, pos=(1, 1, 0), comps=[box(0.2, 2.0, trigger=True), fsm])
    g.node(12, "Swamp Stake Shooter Folder", parent=10, pos=(4, 0, 0))
    # a floor shooter: slots L, M, R left to right -> fires up (90 deg)
    g.node(13, "Swamp Stake Shooter", parent=12, pos=(0, 0, 0))
    g.node(14, "Stake L", parent=13, pos=(-0.5, 0.2, 0))
    g.node(15, "Stake M", parent=13, pos=(0, 0.2, 0))
    g.node(16, "Stake R", parent=13, pos=(0.5, 0.2, 0))
    # a wall shooter with no slots, rotated 180 -> its local +X points left
    g.node(17, "Swamp Stake Shooter (1)", parent=12, pos=(2, 3, 0), rot=180)
    # an unrelated shooter far away in another group
    g.node(20, "Other", pos=(40, 0, 0))
    g.node(21, "Swamp Stake Shooter Folder", parent=20)
    g.node(22, "Swamp Stake Shooter", parent=21, pos=(0, 0, 0))
    return g


def test_wire_links_from_fsm_reference_and_shifted_coordinates():
    g = wire_scene(True)
    level, b = g.build(Res({901: 12}))
    wires = by_type(level, T.TRIPWIRE)
    assert len(wires) == 1
    w = wires[0]
    assert w["path"] == "Trap Group A/Swamp Trap Wire (1)"
    assert w["links"] == ["Trap Group A/Swamp Stake Shooter Folder"]
    assert w["params"]["linkFrom"] == 0.0
    dx, dy = shift(b)
    assert dx == pytest.approx(50.0)
    assert w["x"] == pytest.approx(6 + dx) and w["y"] == pytest.approx(1 + dy)   # world (6, 1)
    p = w["params"]
    assert p["minX"] == pytest.approx(5.9 + dx) and p["maxX"] == pytest.approx(6.1 + dx)
    assert p["minY"] == pytest.approx(0 + dy) and p["maxY"] == pytest.approx(2 + dy)
    assert p["delay"] == pytest.approx(0.1) and p["cameraMargin"] == 6.0
    assert b.stats["traps"]["exported"] == len(level["traps"])


def test_wire_falls_back_to_its_group_without_fsm_link():
    g = wire_scene(False)
    level, _ = g.build()
    w = by_type(level, T.TRIPWIRE)[0]
    assert w["params"]["linkFrom"] == 1.0
    # siblings: the folder (and its shooters); never the far-away group
    assert "Trap Group A/Swamp Stake Shooter Folder" in w["links"]
    assert not any(l.startswith("Other") for l in w["links"])


def test_shooter_slots_and_direction():
    level, b = wire_scene().build(Res({901: 12}))
    dx, dy = shift(b)
    shooters = {t["path"]: t for t in by_type(level, T.STAKE_SHOOTER)}
    assert len(shooters) == 3
    floor = shooters["Trap Group A/Swamp Stake Shooter Folder/Swamp Stake Shooter"]
    p = floor["params"]
    assert p["slots"] == 3.0
    assert (p["s0x"], p["s0y"]) == (pytest.approx(8.5 + dx), pytest.approx(0.2 + dy))
    assert (p["s2x"], p["s2y"]) == (pytest.approx(9.5 + dx), pytest.approx(0.2 + dy))
    assert p["angle"] == pytest.approx(90.0) and p["angleFrom"] == 1.0
    assert p["appear"] == pytest.approx(0.65) and p["spread"] == pytest.approx(2.0)
    wall = shooters["Trap Group A/Swamp Stake Shooter Folder/Swamp Stake Shooter (1)"]
    assert wall["params"]["slots"] == 0.0
    assert wall["params"]["angle"] == pytest.approx(180.0) and wall["params"]["angleFrom"] == 0.0
    assert wall["rot"] == pytest.approx(180.0)


# ------------------------------------------------------------------------------------------------ spike ball
def test_spike_ball_geometry_from_ball_collider_and_damage():
    g = G("Shadow_05")
    ground(g)
    g.node(30, "stake_trap_swing_repeater", pos=(0, 10, 0))
    g.node(31, "stake_trap_swing", parent=30)            # same trap: inner match is not exported twice
    g.node(32, "Ball", parent=31, pos=(7, 0, 0), comps=[circle(1.2), mb("DamageHero", damageDealt=2, hazardType=1)])
    g.node(33, "Boss Damager", parent=31, pos=(9, 0, 0), comps=[circle(2.0)])
    level, _ = g.build()
    balls = by_type(level, T.SPIKE_BALL)
    assert len(balls) == 1
    p = balls[0]["params"]
    assert balls[0]["path"] == "stake_trap_swing_repeater"
    assert p["length"] == pytest.approx(7.0, abs=0.05)
    assert p["angle"] == pytest.approx(0.0, abs=0.5) or p["angle"] == pytest.approx(360.0, abs=0.5)
    assert p["radius"] == pytest.approx(1.2, abs=0.1)
    assert p["damage"] == 2.0 and p["guess"] == 0.0
    assert (p["antic"], p["ramp"], p["omega"], p["sweep"]) == (1.3, 2.75, 140.0, 180.0)


def test_spike_ball_without_collider_uses_local_x_axis():
    g = G("Shadow_05")
    ground(g)
    g.node(30, "stake_trap_swing_repeater", pos=(0, 10, 0), rot=181)
    level, _ = g.build()
    p = by_type(level, T.SPIKE_BALL)[0]["params"]
    assert p["guess"] == 1.0
    assert p["angle"] == pytest.approx(181.0)
    assert p["length"] == T.DEFAULT_BALL_LENGTH


# ------------------------------------------------------------------------------------------------ platforms, filters
def test_crumble_plat_and_fake_bench_boxes():
    g = G("Shadow_15")
    ground(g)
    g.node(40, "moss_crumble_plat (2)", pos=(10, 5, 0), comps=[mb("PlayMakerFSM")])
    g.node(41, "Collider", parent=40, layer=8, comps=[box(3, 0.5)])
    g.node(50, "Fake Bench Collapser", pos=(-10, 0, 0), comps=[mb("PlayMakerFSM")])
    g.node(51, "Floor", parent=50, pos=(0, 2, 0), layer=8, comps=[box(4, 1)])
    g.node(52, "RestBench", parent=50, pos=(0.5, 3, 0))
    level, b = g.build()
    dx, dy = shift(b)
    plat = by_type(level, T.CRUMBLE_PLAT)[0]["params"]
    assert (plat["minX"], plat["minY"], plat["maxX"], plat["maxY"]) == (
        pytest.approx(8.5 + dx), pytest.approx(4.75 + dy), pytest.approx(11.5 + dx), pytest.approx(5.25 + dy))
    fb = by_type(level, T.FAKE_BENCH)[0]["params"]
    assert (fb["minX"], fb["maxX"], fb["maxY"]) == (pytest.approx(-12 + dx), pytest.approx(-8 + dx), pytest.approx(2.5 + dy))
    assert (fb["benchX"], fb["benchY"]) == (pytest.approx(-9.5 + dx), pytest.approx(3 + dy))
    # the platform colliders are FSM-driven: the builder exports them as role "other" (the mod rebuilds them)
    roles = {c["path"]: c["role"] for c in level["colliders"]}
    assert roles["moss_crumble_plat (2)/Collider"] == "other"


def test_inactive_and_enemy_traps_are_skipped():
    g = G()
    ground(g)
    g.node(60, "Swamp Stake Shooter", pos=(0, 0, 0), active=False)
    g.node(61, "Swamp Muckman Tall", pos=(5, 0, 0), comps=[mb("HealthManager")])
    g.node(62, "Swamp Stake Shooter", parent=61)                   # part of an enemy, not a room trap
    level, b = g.build()
    assert level["traps"] == []
    assert b.stats["traps"]["skipped_hidden"] == 1


def test_scene_without_traps_has_empty_list():
    g = G("Shadow_01")
    ground(g)
    level, _ = g.build()
    assert level["traps"] == []


# ------------------------------------------------------------------------------------------------ pack validation
TRAP_KEYS = {"type": str, "path": str, "x": (int, float), "y": (int, float), "rot": (int, float), "params": dict,
             "links": list}


def check_traps(level):
    """Schema of level["traps"] as read by mod/src/Pack/PackModel.Traps.cs. Returns a list of errors."""
    errs = []
    traps = level.get("traps", [])
    if not isinstance(traps, list):
        return ["traps is not a list"]
    paths = [t.get("path") for t in traps if isinstance(t, dict)]
    for i, t in enumerate(traps):
        if not isinstance(t, dict):
            errs.append(f"trap {i} is not an object")
            continue
        for k, typ in TRAP_KEYS.items():
            if k not in t or not isinstance(t[k], typ) or isinstance(t[k], bool):
                errs.append(f"trap {i}: bad {k}")
        if t.get("type") not in T.TYPES:
            errs.append(f"trap {i}: unknown type {t.get('type')}")
        for k, v in (t.get("params") or {}).items():
            if not isinstance(v, (int, float)) or isinstance(v, bool) or not math.isfinite(v):
                errs.append(f"trap {i}: param {k} not a finite number")
        for k in ("x", "y"):
            v = t.get(k)
            if isinstance(v, (int, float)) and not (-1 <= v <= level[("width" if k == "x" else "height")] + 1):
                errs.append(f"trap {i}: {k}={v} outside the room")
        for l in t.get("links") or []:
            if not any(p == l or (p or "").startswith(l + "/") for p in paths):
                errs.append(f"trap {i}: link {l} matches no trap")
        if t.get("type") == T.TRIPWIRE and not t.get("links"):
            errs.append(f"trap {i}: tripwire without links")
    if len(set(paths)) != len(paths):
        errs.append("duplicate trap paths")
    return errs


def test_extracted_levels_pass_trap_validation():
    for g, res in ((wire_scene(True), Res({901: 12})), (wire_scene(False), Res())):
        level, _ = g.build(res)
        assert check_traps(json.loads(json.dumps(level))) == []


@pytest.fixture(scope="module")
def pack(tmp_path_factory):
    out = str(tmp_path_factory.mktemp("trappack"))
    make_test_pack.make(out, audio=False)
    return out


def test_test_pack_has_valid_traps(pack):
    with open(os.path.join(pack, "scenes", "Shadow_02", "level.json"), encoding="utf-8") as fh:
        lv = json.load(fh)
    assert check_traps(lv) == []
    types = sorted({t["type"] for t in lv["traps"]})
    assert types == sorted(T.TYPES[:4])           # wire, shooter, spike ball, crumble platform
    for scene in ("Shadow_01", "Shadow_18"):
        with open(os.path.join(pack, "scenes", scene, "level.json"), encoding="utf-8") as fh:
            assert check_traps(json.load(fh)) == []


def test_check_traps_catches_errors():
    bad = {"width": 10, "height": 10, "traps": [
        {"type": "laser", "path": "a", "x": 1, "y": 1, "rot": 0, "params": {"k": "x"}, "links": ["zzz"]},
        {"type": "tripwire", "path": "a", "x": 50, "y": 1, "rot": 0, "params": {}, "links": []}]}
    errs = " | ".join(check_traps(bad))
    for frag in ("unknown type laser", "param k", "link zzz", "x=50", "tripwire without links", "duplicate"):
        assert frag in errs
