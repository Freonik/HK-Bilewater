"""LevelBuilder on hand-made scene graphs (no UnityPy)."""
import math

import pytest
from PIL import Image

from bwx import builder as B
from bwx.log import Report
from bwx.scene_model import Comp, Node, SceneGraph
from bwx.sprites import PngWriter, SpriteImage


def box(sx, sy, ox=0.0, oy=0.0, trigger=False, enabled=1):
    return Comp("BoxCollider2D", data={"m_Size": {"x": sx, "y": sy}, "m_Offset": {"x": ox, "y": oy},
                                        "m_IsTrigger": trigger, "m_Enabled": enabled})


def mb(script, **fields):
    d = {"m_Enabled": 1}
    d.update(fields)
    return Comp("MonoBehaviour", script, data=d)


def pptr(pid):
    return {"m_FileID": 0, "m_PathID": pid}


class FakeResolver(B.Resolver):
    def __init__(self, nodes=None, sprites=None, data=None):
        self.nodes = nodes or {}
        self.sprites = sprites or {}
        self.data = data or {}

    def node_of(self, p, comp):
        return self.nodes.get(p["m_PathID"])

    def sprite(self, p, comp):
        return self.sprites.get(p["m_PathID"])

    def deref_data(self, p, comp):
        return self.data.get(p["m_PathID"])

    def sorting_layer(self, layer_id):
        return {0: "Default", 7: "Far BG"}.get(layer_id)


class G:
    """Tiny scene builder."""

    def __init__(self, name="Shadow_99"):
        self.g = SceneGraph(name)

    def node(self, nid, name, parent=None, pos=(0, 0, 0), scale=(1, 1, 1), rot=0.0, layer=0, active=True, comps=(), tag=0):
        a = math.radians(rot) / 2
        n = Node(nid, name, layer, tag, active, parent, pos, (0, 0, math.sin(a), math.cos(a)), scale)
        for c in comps:
            n.add(c)
        self.g.add(n)
        return n

    def build(self, resolver=None, writer=None, **opts):
        self.g.link()
        rep = Report()
        b = B.LevelBuilder(self.g, resolver or FakeResolver(), B.Options(**opts), writer, rep)
        return b.build(), b, rep


# ------------------------------------------------------------------------------------------------ names / waves
def test_strip_suffix_matches_mod_rule():
    assert B.strip_suffix("Swamp Muckman (2)") == "Swamp Muckman"
    assert B.strip_suffix("Swamp Mosquito(Clone)") == "Swamp Mosquito"
    assert B.strip_suffix("Swamp Mosquito (1)(Clone)") == "Swamp Mosquito"
    assert B.strip_suffix("Swamp Muckman Tall") == "Swamp Muckman Tall"
    assert B.strip_suffix("Thing (A)") == "Thing (A)"


def test_wave_number_parsing():
    assert B.parse_wave_number("Wave 1") == 1
    assert B.parse_wave_number("Wave 6 - Boss") == 6
    assert B.parse_wave_number("wave_3 also activate bell camlock") == 3
    assert B.parse_wave_number("Wave3") == 3
    assert B.parse_wave_number("Waves of water") is None
    assert B.parse_wave_number("Big Wave 2") is None


def test_battle_waves_zero_based_and_boss():
    s = G("Shadow_18")
    s.node("bs", "Battle Scene", active=False)
    for i in range(1, 7):
        s.node(f"w{i}", f"Wave {i}" + (" - Boss" if i == 6 else ""), parent="bs", active=False)
    s.node("e1", "Swamp Muckman", parent="w1", pos=(10, 5, 0), active=False, comps=[mb("HealthManager")])
    s.node("e2", "Swamp Muckman (1)", parent="w1", pos=(12, 5, 0), comps=[mb("HealthManager")])
    s.node("e5", "Swamp Mosquito (2)", parent="w5", pos=(20, 9, 0), comps=[mb("HealthManager")])
    s.node("boss", "Swamp Shaman", parent="w6", pos=(30, 2, 0), scale=(-1, 1, 1), comps=[mb("HealthManager")])
    s.node("x", "Swamp Mosquito", pos=(40, 9, 0), active=False, comps=[mb("HealthManager")])    # inactive, no wave
    s.node("fx", "Wave 2", pos=(0, 0, 0))                                                         # not in a battle
    s.node("live", "Swamp Goomba", pos=(44, 2, 0), comps=[mb("HealthManager")])
    lv, b, _ = s.build()
    by = {e["path"]: e for e in lv["enemies"]}
    assert by["Battle Scene/Wave 1/Swamp Muckman"]["wave"] == 0
    assert by["Battle Scene/Wave 1/Swamp Muckman (1)"]["type"] == "Swamp Muckman"
    assert by["Battle Scene/Wave 5/Swamp Mosquito (2)"]["wave"] == 4
    assert by["Swamp Goomba"]["wave"] == -1
    assert "Swamp Mosquito" not in by                      # inactive normal enemy skipped
    assert lv["boss"]["type"] == "Swamp Shaman" and lv["boss"]["wave"] == 5
    assert lv["boss"]["facingRight"] is True               # x-scale -1 faces right (HK convention)
    assert set(b.actor_nodes) == {"Swamp Muckman", "Swamp Mosquito", "Swamp Shaman", "Swamp Goomba"}


def test_wave_index_respects_zero_based_names():
    s = G()
    s.node("bs", "Battle Scene")
    s.node("w0", "Wave 0", parent="bs")
    s.node("w1", "Wave 1", parent="bs")
    s.node("e", "Swamp Goomba", parent="w1", comps=[mb("HealthManager")])
    lv, _, _ = s.build()
    assert lv["enemies"][0]["wave"] == 1


def test_enemy_children_not_separate_and_facing_option():
    s = G()
    s.node("e", "Bloat Roach", pos=(5, 5, 0), comps=[mb("HealthManager")])
    s.node("part", "Head", parent="e", comps=[mb("HealthManager"), box(1, 1)])
    lv, _, _ = s.build()
    assert len(lv["enemies"]) == 1 and lv["enemies"][0]["facingRight"] is False
    lv2, _, _ = s.build(positive_scale_faces="right")
    assert lv2["enemies"][0]["facingRight"] is True
    assert lv["colliders"] == []                           # enemy hitboxes are not level geometry


def test_hidden_by_playerdata_and_editor_only():
    s = G()
    s.node("h", "After Groal", comps=[mb("DeactivateIfPlayerdataFalse", boolName="defeatedSwampShaman")])
    s.node("e", "Swamp Muckman Tall", parent="h", comps=[mb("HealthManager")])
    s.node("d", "Debug Spawner", comps=[mb("HealthManager")])
    s.node("t", "Thing", tag=3, comps=[mb("HealthManager")])
    lv, _, _ = s.build()
    assert lv["enemies"] == []


# ------------------------------------------------------------------------------------------------ colliders
def test_terrain_box_rotation_scale_offset_and_layers():
    s = G()
    s.node("root", "Chunks", pos=(10, 0, 0), scale=(2, 2, 1))
    s.node("t", "Chunk", parent="root", pos=(1, 1, 0), rot=90, layer=8, comps=[box(2, 1, ox=1, oy=0)])
    s.node("n", "Decor", layer=0, comps=[box(5, 5)])                 # non-trigger, not terrain -> ignored
    s.node("off", "Off", layer=8, active=False, comps=[box(5, 5)])   # inactive terrain -> skipped
    lv, b, _ = s.build(min_width=1, min_height=1)
    terr = [c for c in lv["colliders"] if c["role"] == "terrain"]
    assert len(terr) == 1 and terr[0]["shape"] == "poly" and not terr[0]["trigger"]
    # world: parent (10,0) s2; child at (12,2) rot 90 s2 ; local box corners offset (1,0) size (2,1)
    xs = sorted(p[0] for p in terr[0]["points"])
    ys = sorted(p[1] for p in terr[0]["points"])
    # bounds are the terrain bbox -> shifted to start at 0; box world x 11..13, y 2..6 => size 2 x 4
    assert lv["width"] == pytest.approx(2.0) and lv["height"] == pytest.approx(4.0)
    assert (xs[0], xs[-1], ys[0], ys[-1]) == (pytest.approx(0), pytest.approx(2), pytest.approx(0), pytest.approx(4))
    assert terr[0]["path"] == "Chunks/Chunk"
    assert b.stats["colliders"]["skipped_inactive"] == 1


def test_polygon_multipath_terrain_and_nested_becomes_edges():
    s = G()
    two = Comp("PolygonCollider2D", data={"m_Points": {"m_Paths": [
        [{"x": 0, "y": 0}, {"x": 4, "y": 0}, {"x": 4, "y": 1}],
        [{"x": 10, "y": 0}, {"x": 14, "y": 0}, {"x": 14, "y": 1}, {"x": 10, "y": 1}]]}, "m_IsTrigger": False, "m_Enabled": 1})
    holed = Comp("PolygonCollider2D", data={"m_Points": {"m_Paths": [
        [{"x": 0, "y": 10}, {"x": 20, "y": 10}, {"x": 20, "y": 30}, {"x": 0, "y": 30}],
        [{"x": 5, "y": 15}, {"x": 15, "y": 15}, {"x": 15, "y": 25}, {"x": 5, "y": 25}]]}, "m_IsTrigger": False, "m_Enabled": 1})
    s.node("a", "Rocks", layer=8, comps=[two])
    s.node("b", "Cave", layer=8, comps=[holed])
    lv, b, _ = s.build()
    rocks = [c for c in lv["colliders"] if c["path"] == "Rocks"]
    cave = [c for c in lv["colliders"] if c["path"] == "Cave"]
    assert [c["shape"] for c in rocks] == ["poly", "poly"]
    assert [len(c["points"]) for c in rocks] == [3, 4]
    assert [c["shape"] for c in cave] == ["edge", "edge"]            # hole -> both loops as closed edges
    assert all(c["points"][0] == c["points"][-1] for c in cave)
    assert b.stats["colliders"]["nested_poly"] == 1


def test_circle_edge_composite_and_used_by_composite():
    s = G()
    s.node("c", "Ball", layer=8, comps=[Comp("CircleCollider2D", data={"m_Radius": 1.0, "m_Offset": {"x": 0, "y": 0},
                                                                         "m_IsTrigger": False, "m_Enabled": 1})])
    s.node("e", "Ledge", layer=8, comps=[Comp("EdgeCollider2D", data={"m_Points": [{"x": 0, "y": 0}, {"x": 5, "y": 0}],
                                                                       "m_IsTrigger": False, "m_Enabled": 1})])
    s.node("t", "Tiles", layer=8, comps=[
        Comp("TilemapCollider2D", data={"m_UsedByComposite": True, "m_IsTrigger": False, "m_Enabled": 1}),
        Comp("CompositeCollider2D", data={"m_CompositePaths": {"m_Paths": [[{"x": 0, "y": -5}, {"x": 8, "y": -5}, {"x": 8, "y": -4}, {"x": 0, "y": -4}]]},
                                          "m_GeometryType": 1, "m_IsTrigger": False, "m_Enabled": 1, "m_Offset": {"x": 0, "y": 0}}),
        box(1, 1, enabled=1) ])
    s.g.nodes["t"].comps[2]._data["m_UsedByComposite"] = True          # merged into the composite -> skipped
    lv, _, _ = s.build()
    shapes = sorted((c["path"], c["shape"], len(c["points"])) for c in lv["colliders"])
    assert shapes == [("Ball", "poly", 16), ("Ledge", "edge", 2), ("Tiles", "poly", 4)]


def test_trigger_roles():
    s = G("Shadow_02")
    s.node("sp", "Spikes", comps=[box(4, 1, trigger=True), mb("DamageHero", damageDealt=1, hazardType=2)])
    s.node("sp2", "Thorny bit", comps=[box(1, 1, trigger=True), mb("DamageHero", damageDealt=2, hazardType=1)])
    s.node("dm", "Hurt Zone", comps=[box(1, 1, trigger=True), mb("DamageHero", damageDealt=2, hazardType=1)])
    s.node("ac", "Acid", comps=[box(1, 1, trigger=True), mb("DamageHero", damageDealt=1, hazardType=3)])
    s.node("pr", "Swamp Stake Projectile", comps=[box(1, 1, trigger=True), mb("DamageHero", damageDealt=1, hazardType=1)])
    s.node("cam", "CameraLockArea", comps=[box(30, 20, trigger=True), mb("CameraLockArea", cameraXMin=0)])
    s.node("w1", "Surface Water Region", comps=[box(10, 3, trigger=True), mb("SurfaceWaterRegion", flowSpeed=0)])
    s.node("w2", "Surface Water Region", comps=[box(10, 3, trigger=True), mb("SurfaceWaterRegion", isMaggoty=False)])
    s.node("w3", "Spa Water", comps=[box(10, 3, trigger=True), mb("SurfaceWaterRegion")])
    s.node("mg", "Maggot Region", comps=[box(5, 2, trigger=True)])
    s.node("hr", "Hazard Respawn Trigger", comps=[box(2, 2, trigger=True), mb("HazardRespawnTrigger")])
    lv, _, _ = s.build()
    role = {c["path"]: (c["role"], c["damage"]) for c in lv["colliders"]}
    assert role["Spikes"] == ("spikes", 1)
    assert role["Thorny bit"] == ("spikes", 2)                    # name hint wins over hazardType 1
    assert role["Hurt Zone"] == ("damage", 2)
    assert role["Acid"] == ("spikes", 1)                          # hazard-respawn types map to spikes
    assert role["Swamp Stake Projectile"][0] == "other"
    assert role["CameraLockArea"][0] == "camera"
    roles_water = [c["role"] for c in lv["colliders"] if c["path"] == "Surface Water Region"]
    assert sorted(roles_water) == ["maggot", "water"]             # default maggot in Shadow_*, field isMaggoty=False -> water
    assert role["Spa Water"][0] == "water"
    assert role["Maggot Region"][0] == "maggot"
    assert role["Hazard Respawn Trigger"][0] == "other"
    # outside Bilewater the default is clean water
    s.g.name = "Tut_01"
    s.build()
    b2 = B.LevelBuilder(s.g, FakeResolver(), B.Options(), None, Report())
    b2.scene = "Tut_01"
    b2._prepare()
    assert b2.water_kind("w1")[0] == "water"
    b3 = B.LevelBuilder(s.g, FakeResolver(), B.Options(water_default="maggot"), None, Report())
    b3.scene = "Tut_01"
    b3._prepare()
    assert b3.water_kind("w1")[0] == "maggot"


def test_dynamic_terrain_is_other_unless_requested():
    s = G()
    s.node("w", "Breakable Wall", layer=8, comps=[box(1, 4), mb("Breakable")])
    s.node("g", "Battle Gate", layer=0, comps=[mb("PlayMakerFSM")])
    s.node("gc", "Collider", parent="g", layer=8, comps=[box(1, 6)])
    lv, _, _ = s.build()
    assert sorted(c["role"] for c in lv["colliders"]) == ["other", "other"]
    lv2, _, _ = s.build(include_dynamic_terrain=True)
    assert sorted(c["role"] for c in lv2["colliders"]) == ["terrain", "terrain"]


# ------------------------------------------------------------------------------------------------ gates
def test_gates_marker_and_fallback():
    s = G()
    s.node("floor", "Floor", layer=8, comps=[box(60, 2)], pos=(30, -1, 0))        # surface y = 0
    s.node("g1", "left1", pos=(0.5, 3, 0), comps=[box(1, 4, trigger=True),
                                                     mb("TransitionPoint", targetScene="Aqueduct_04", entryPoint="right1",
                                                        respawnMarker=pptr(77))])
    s.node("m", "Hazard Respawn Marker", parent="g1", pos=(2, -2, 0),
           comps=[mb("HazardRespawnMarker", respawnFacingRight=1)])
    s.node("g2", "right1", pos=(59.5, 3, 0), comps=[box(1, 4, trigger=True),
                                                       mb("TransitionPoint", targetScene="Shadow_02", entryPoint="left1",
                                                          respawnMarker=pptr(0))])
    s.node("g3", "door1", pos=(30, 2, 0), active=False, comps=[mb("TransitionPoint", targetScene="Shadow_Bilehaven_Room",
                                                                    entryPoint="door1")])
    lv, _, rep = s.build(FakeResolver(nodes={77: "m"}))
    gates = {g["name"]: g for g in lv["gates"]}
    # bounds from terrain+gates: x 0..60, y -2..5 -> padded to 16.6 high (centered): shift y by -2 - (16.6-7)/2
    oy = -2 - (16.6 - 7) / 2
    g1 = gates["left1"]
    assert (g1["targetScene"], g1["entryPoint"], g1["w"], g1["h"]) == ("Aqueduct_04", "right1", 1.0, 4.0)
    assert g1["respawnX"] == pytest.approx(2.5) and g1["respawnY"] == pytest.approx(1 - oy)
    assert g1["respawnFacingRight"] is True
    g2 = gates["right1"]
    assert g2["respawnFacingRight"] is False                                     # fallback: right gate faces left
    assert g2["respawnX"] == pytest.approx(59.5 - 0.5 - 1.5)
    assert g2["respawnY"] == pytest.approx(0 + 1.0 - oy)                         # dropped onto the floor
    assert gates["door1"]["w"] == 1.0 and gates["door1"]["h"] == 4.0             # no collider -> default size
    assert lv["height"] == pytest.approx(16.6) and lv["width"] == pytest.approx(60.0)


# ------------------------------------------------------------------------------------------------ bounds/shift
def test_tilemap_bounds_shift_and_padding():
    s = G()
    s.node("tm", "TileMap", pos=(-10, -5, 0), comps=[mb("tk2dTileMap", width=20, height=10, data=pptr(5))])
    s.node("e", "Swamp Goomba", pos=(-8, -4, 0), comps=[mb("HealthManager")])
    s.node("t", "Ground", layer=8, pos=(0, -4.5, 0), comps=[box(20, 1)])
    lv, b, _ = s.build(FakeResolver(data={5: {"tileSize": {"x": 2, "y": 2, "z": 1}}}))
    # tilemap 20x10 tiles of 2 units at (-10,-5) -> 40 x 20 room
    assert (lv["width"], lv["height"]) == (pytest.approx(40), pytest.approx(20))
    e = lv["enemies"][0]
    assert (e["x"], e["y"]) == (pytest.approx(2), pytest.approx(1))
    assert b.stats["bounds"] == "tilemap"
    # small tilemap: padded to the camera minimum, content centred
    s2 = G()
    s2.node("tm", "TileMap", comps=[mb("tk2dTileMap", width=10, height=10)])
    s2.node("e", "Swamp Goomba", pos=(5, 5, 0), comps=[mb("HealthManager")])
    lv2, _, _ = s2.build()
    assert (lv2["width"], lv2["height"]) == (pytest.approx(29.2), pytest.approx(16.6))
    assert lv2["enemies"][0]["x"] == pytest.approx(5 + (29.2 - 10) / 2)
    assert lv2["enemies"][0]["y"] == pytest.approx(5 + (16.6 - 10) / 2)


def test_shift_level_moves_everything():
    cols = [{"points": [[1, 1], [2, 2]]}]
    gates = [{"x": 3, "y": 3, "respawnX": 4, "respawnY": 4}]
    enemies = [{"x": 5, "y": 5}]
    boss = {"x": 6, "y": 6}
    sprites = [{"x": 7, "y": 7}]
    B.shift_level(cols, gates, enemies, boss, sprites, 1, 2)
    assert cols[0]["points"] == [[0, -1], [1, 0]]
    assert (gates[0]["x"], gates[0]["y"], gates[0]["respawnX"], gates[0]["respawnY"]) == (2, 1, 3, 2)
    assert (enemies[0]["x"], boss["y"], sprites[0]["x"]) == (4, 4, 6)


# ------------------------------------------------------------------------------------------------ sprites
def test_sprite_placement(tmp_path):
    img = Image.new("RGBA", (64, 32), (10, 200, 10, 255))
    si = SpriteImage(img, 32.0, (0.25, 0.0), name="rock")
    s = G()
    s.node("p", "Scenery", pos=(10, 10, 5), scale=(2, 1, 1))
    sr = Comp("SpriteRenderer", data={"m_Enabled": 1, "m_Sprite": pptr(9), "m_Color": {"r": 1, "g": 0.5, "b": 1, "a": 1},
                                      "m_FlipX": 1, "m_FlipY": 0, "m_SortingLayerID": 7, "m_SortingOrder": -3,
                                      "m_DrawMode": 0, "m_Materials": []})
    s.node("r", "Rock", parent="p", pos=(1, 0, 1), rot=45, comps=[sr])
    s.node("en", "Bloat Roach", comps=[mb("HealthManager"),
                                       Comp("SpriteRenderer", data={"m_Enabled": 1, "m_Sprite": pptr(9), "m_Color": {"a": 1}})])
    s.node("off", "Hidden", active=False, comps=[Comp("SpriteRenderer", data={"m_Enabled": 1, "m_Sprite": pptr(9)})])
    s.node("t", "Thing", comps=[Comp("SpriteRenderer", data={"m_Enabled": 1, "m_Sprite": pptr(9), "m_Color": {"a": 0}})])
    s.node("tile", "Tiled", pos=(0, 0, 0), comps=[Comp("SpriteRenderer", data={"m_Enabled": 1, "m_Sprite": pptr(9),
                                                                               "m_DrawMode": 2, "m_Size": {"x": 6, "y": 1}})])
    writer = PngWriter(str(tmp_path / "sprites"), "sprites")
    lv, b, _ = s.build(FakeResolver(sprites={9: si}), writer, min_width=1, min_height=1)
    sp = {x["path"]: x for x in lv["sprites"]}
    assert set(sp) == {"Scenery/Rock", "Tiled"}             # enemy / inactive / transparent ones skipped
    r = sp["Scenery/Rock"]
    assert r["ppu"] == 32 and (r["pivotX"], r["pivotY"]) == (0.25, 0.0)
    assert r["order"] == -3 and r["sortingLayer"] == "Far BG" and r["flipX"] is True and r["flipY"] is False
    assert r["color"] == [1.0, 0.5, 1.0, 1.0]
    assert r["z"] == pytest.approx(6.0)
    # world matrix = S(2,1) * R(45): x axis length 2*cos.. decomposition keeps the product
    sx, sy = r["sx"], r["sy"]
    assert sx * sy == pytest.approx(2.0, rel=1e-3)
    t = sp["Tiled"]
    assert t["sx"] == pytest.approx(6 / 2.0) and t["sy"] == pytest.approx(1 / 1.0)   # native 2 x 1 units
    assert writer.written == 1 and writer.deduped == 1


def test_tk2d_scenery_and_animated_skip(tmp_path):
    img = Image.new("RGBA", (16, 32), (200, 10, 10, 255))
    si = SpriteImage(img, 16.0, (0.5, 0.0), ppu_y=32.0, name="leaf")

    class R(FakeResolver):
        def tk2d(self, coll, sid, comp):
            return si
    s = G()
    s.node("a", "Leaf", pos=(3, 3, 0), comps=[mb("tk2dSprite", collection=pptr(4), _spriteId=2, _color={"r": 1, "g": 1, "b": 1, "a": 1},
                                                 _scale={"x": -1, "y": 2, "z": 1}),
                                              Comp("MeshRenderer", data={"m_Enabled": 1, "m_SortingLayerID": 0, "m_SortingOrder": 4})])
    s.node("b", "Critter", comps=[mb("tk2dSprite", collection=pptr(4), _spriteId=1), mb("tk2dSpriteAnimator", library=pptr(3))])
    lv, _, _ = s.build(R(), PngWriter(str(tmp_path / "s"), "sprites"), min_width=1, min_height=1)
    assert len(lv["sprites"]) == 1
    sp = lv["sprites"][0]
    assert sp["order"] == 4 and sp["color"] is None
    # _scale (-1, 2) folded into the matrix; ppu/ppu_y = 0.5 folded into sy
    assert sp["sx"] * sp["sy"] == pytest.approx(-1 * 2 * 0.5)


def test_fresh_playerdata_test():
    assert B._fresh_test(None)
    assert B._fresh_test([{"Tests": [{"Type": 0, "BoolValue": 0}]}])
    assert not B._fresh_test([{"Tests": [{"Type": 0, "BoolValue": 1}]}])
    assert B._fresh_test([{"Tests": [{"Type": 1, "NumType": 0, "IntValue": 0}]}])


def test_closed_edge_loop_stays_edge():
    s = G()
    loop = [{"x": 0, "y": 0}, {"x": 10, "y": 0}, {"x": 10, "y": 5}, {"x": 0, "y": 5}, {"x": 0, "y": 0}]
    s.node("c", "Chunk 0", layer=8, comps=[Comp("EdgeCollider2D", data={"m_Points": loop, "m_IsTrigger": False, "m_Enabled": 1})])
    lv, _, _ = s.build()
    assert [c["shape"] for c in lv["colliders"]] == ["edge"]
    assert len(lv["colliders"][0]["points"]) == 5


# ------------------------------------------------------------------------------------------------ Silksong types
# Evidence for every expectation below: Silksong.GameLibs 1.2.0-silksong1.0.30000 reference DLLs
# (see /home/claude/research/silksong_types.md).
def test_silksong_hazard_type_enum_mapping():
    assert B.HAZARD_NAMES[1] == "ENEMY" and B.HAZARD_NAMES[2] == "SPIKES" and B.HAZARD_NAMES[12] == "COAL_SPIKES"
    s = G("Shadow_05")
    for ht in range(0, 14):
        s.node(f"h{ht}", f"Hazard {ht}", comps=[box(1, 1, trigger=True), mb("DamageHero", damageDealt=1, hazardType=ht)])
    lv, _, rep = s.build()
    role = {c["path"]: c["role"] for c in lv["colliders"]}
    for ht in (2, 3, 4, 5, 9, 11, 12):
        assert role[f"Hazard {ht}"] == "spikes", ht
    for ht in (0, 1, 6, 7, 8, 10):
        assert role[f"Hazard {ht}"] == "damage", ht
    assert role["Hazard 13"] == "damage"                               # unknown -> damage, soft
    c = rep.counts["-"]
    assert c["assume_hazardType_unknown"] == 1 and c["hazardType_2"] == 1
    assert any("unknown hazardType 13" in m for m, _ in rep.warnings["-"].values())


def test_maggot_region_links_and_unmaggot_is_clean():
    s = G("Shadow_13")
    s.node("w1", "Surface Water Region", comps=[box(10, 3, trigger=True), mb("SurfaceWaterRegion", flowSpeed=0.0)])
    s.node("w2", "Surface Water Region (1)", comps=[box(10, 3, trigger=True), mb("SurfaceWaterRegion", flowSpeed=0.0)])
    s.node("mr", "Maggot Region", comps=[mb("MaggotRegion", surfaceWater=pptr(1), heroMaggotsYPos=0.0)])
    s.node("ur", "Clean Pool", comps=[mb("UnMaggotRegion", surfaceWater=pptr(2), maggotRegion=pptr(3))])
    # a MaggotRegion with its own trigger and a float field containing 'maggot' (must not mean "clean")
    s.node("m2", "Infested", comps=[box(4, 2, trigger=True), mb("MaggotRegion", heroMaggotsYPos=0.0)])
    # an UnMaggotRegion trigger must be clean water although its class name contains 'Maggot'
    s.node("u2", "Wash", comps=[box(4, 2, trigger=True), mb("UnMaggotRegion", heroMaggotsYPos=0.0)])
    # water with an UnMaggotRegion child (no surfaceWater link) -> clean
    s.node("w3", "Surface Water Region (2)", comps=[box(10, 3, trigger=True), mb("SurfaceWaterRegion")])
    s.node("u3", "UnMaggot", parent="w3", comps=[mb("UnMaggotRegion")])
    lv, b, rep = s.build(FakeResolver(nodes={1: "w1", 2: "w2", 3: "mr"}))
    role = {c["path"]: c["role"] for c in lv["colliders"]}
    assert role["Surface Water Region"] == "maggot"
    assert role["Surface Water Region (1)"] == "water"
    assert role["Infested"] == "maggot"
    assert role["Wash"] == "water"
    assert role["Surface Water Region (2)"] == "water"
    assert "water_by_default_maggot" not in rep.counts.get("-", {})


def test_swamp_named_triggers_are_not_water_when_scripts_resolve():
    # First real run (Shadow_01): bounce pods, breakable vines and a visual "Scene Appearance Region - Swamp"
    # matched the old name regex and became maggot water. With resolved scripts only water components decide.
    s = G("Shadow_01")
    s.node("p", "Swamp Bounce Pod (2)", comps=[box(2, 2, trigger=True), mb("BouncePod")])
    s.node("v", "swamp_break_vine_thick", comps=[box(1, 4, trigger=True), mb("Breakable")])
    s.node("a", "Scene Appearance Region - Swamp", comps=[box(80, 60, trigger=True), mb("SceneAppearanceRegion")])
    s.node("w", "Surface Water Region", comps=[box(10, 3, trigger=True), mb("SurfaceWaterRegion")])
    lv, _, rep = s.build()
    role = {c["path"]: c["role"] for c in lv["colliders"]}
    assert role["Swamp Bounce Pod (2)"] == "other"
    assert role["swamp_break_vine_thick"] == "other"
    assert role["Scene Appearance Region - Swamp"] == "other"
    assert role["Surface Water Region"] == "maggot"                    # real water, Bilewater default
    assert rep.counts["-"]["water_name_hint_ignored"] == 3

    # a breakable named like maggots (Shadow_18 "maggot_sack_break") is not maggot water either
    s = G("Shadow_18")
    s.node("ms", "maggot_sack_break", comps=[box(1, 1, trigger=True), mb("Breakable")])
    # the standard Silksong water prefab carries MaggotRegion AND UnMaggotRegion: infested in Bilewater ...
    s.node("w", "Surface Water Region", comps=[box(10, 3, trigger=True), mb("SurfaceWaterRegion"),
                                               mb("MaggotRegion"), mb("UnMaggotRegion")])
    lv, _, rep = s.build()
    role = {c["path"]: c["role"] for c in lv["colliders"]}
    assert role["maggot_sack_break"] == "other" and role["Surface Water Region"] == "maggot"
    assert rep.counts["-"]["water_both_components_maggot"] == 1
    # ... and clean outside Bilewater
    s = G("Organ_01")
    s.node("w", "Surface Water Region", comps=[box(10, 3, trigger=True), mb("SurfaceWaterRegion"),
                                               mb("MaggotRegion"), mb("UnMaggotRegion")])
    lv, _, _ = s.build()
    assert lv["colliders"][0]["role"] == "water"


def test_battle_scene_waves_list_wins_over_names():
    s = G("Shadow_18")
    s.node("bs", "Battle Scene", comps=[mb("BattleScene", waves=[pptr(11), pptr(12), pptr(13)])])
    s.node("wa", "Wave 1 - also activate bell camlock", parent="bs", active=False, comps=[mb("BattleWave")])
    s.node("wb", "Second", parent="bs", active=False, comps=[mb("BattleWave")])          # not named "Wave N"
    s.node("wc", "Wave 6 - Boss", parent="bs", active=False, comps=[mb("BattleWave")])
    s.node("e1", "Swamp Muckman", parent="wa", comps=[mb("HealthManager")])
    s.node("e2", "Swamp Mosquito", parent="wb", comps=[mb("HealthManager")])
    s.node("boss", "Swamp Shaman", parent="wc", comps=[mb("HealthManager")])
    lv, _, rep = s.build(FakeResolver(nodes={11: "wa", 12: "wb", 13: "wc"}))
    by = {e["type"]: e["wave"] for e in lv["enemies"]}
    assert by == {"Swamp Muckman": 0, "Swamp Mosquito": 1}
    assert lv["boss"]["wave"] == 2                                      # list index, not 6-1
    assert rep.counts["-"]["waves_from_battlescene"] == 3


def test_battle_scene_without_readable_waves_falls_back_to_names():
    s = G("Shadow_18")
    s.node("bs", "Battle Scene", comps=[mb("BattleScene")])               # 'waves' missing (e.g. layout unknown)
    s.node("w2", "Wave 2", parent="bs", active=False)
    s.node("w3", "Wave 3 - Trap Swings", parent="bs", active=False)
    s.node("e", "Swamp Mosquito", parent="w3", comps=[mb("HealthManager")])
    lv, _, rep = s.build()
    assert lv["enemies"][0]["wave"] == 1
    assert rep.counts["-"]["assume_waves_by_name"] == 1


def test_hazard_respawn_marker_facing_direction_enum():
    s = G()
    s.node("floor", "Floor", layer=8, comps=[box(60, 2)], pos=(30, -1, 0))
    for i, (fd, fr) in enumerate([(1, True), (2, False), (0, True), (None, False)]):
        f = {"respawnFacingRight": fr}
        if fd is not None:
            f["respawnFacingDirection"] = fd
        s.node(f"g{i}", f"left{i + 1}", pos=(0.5 + i * 10, 3, 0),
               comps=[box(1, 4, trigger=True), mb("TransitionPoint", targetScene="X", entryPoint="y", respawnMarker=pptr(100 + i))])
        s.node(f"m{i}", "Hazard Respawn Marker", parent=f"g{i}", pos=(2, -2, 0), comps=[mb("HazardRespawnMarker", **f)])
    lv, _, rep = s.build(FakeResolver(nodes={100 + i: f"m{i}" for i in range(4)}))
    face = {g["name"]: g["respawnFacingRight"] for g in lv["gates"]}
    assert face["left1"] is False            # Left wins over the obsolete bool
    assert face["left2"] is True             # Right
    assert face["left3"] is True             # None -> gate default (left gate faces right)
    assert face["left4"] is False            # HK-style marker: the bool
    assert rep.counts["-"]["respawn_facing_none"] == 1


def test_deactivate_if_playerdata_false_object_to_deactivate():
    s = G()
    s.node("ctl", "Controller", comps=[mb("DeactivateIfPlayerdataFalse", boolName="b", objectToDeactivate=pptr(5))])
    s.node("e1", "Swamp Goomba", parent="ctl", comps=[mb("HealthManager")])     # controller itself stays active
    s.node("tgt", "Gated", comps=[])
    s.node("e2", "Swamp Mosquito", parent="tgt", comps=[mb("HealthManager")])  # hidden through objectToDeactivate
    s.node("own", "Own", comps=[mb("DeactivateIfPlayerdataFalse", boolName="b", objectToDeactivate=pptr(9))])
    s.node("e3", "Bloat Roach", parent="own", comps=[mb("HealthManager")])     # unresolved target -> self hidden
    lv, _, rep = s.build(FakeResolver(nodes={5: "tgt"}))
    assert [e["type"] for e in lv["enemies"]] == ["Swamp Goomba"]
    assert rep.counts["-"]["assume_hidden_target_unresolved"] == 1


def test_inactive_boss_outside_waves_is_exported():
    s = G("Organ_01")
    s.node("bsc", "Boss Scene")
    s.node("ph", "Phantom", parent="bsc", active=False, pos=(20, 4, 0), comps=[mb("HealthManager")])
    s.node("x", "Swamp Goomba", active=False, comps=[mb("HealthManager")])
    lv, b, rep = s.build()
    assert lv["boss"]["type"] == "Phantom" and lv["boss"]["wave"] == -1
    assert lv["enemies"] == [] and "Phantom" in b.actor_nodes
    assert rep.counts["-"]["boss_inactive_exported"] == 1


def test_silksong_dynamic_wall_owners():
    s = G()
    s.node("g", "Swamp Gate", layer=8, comps=[box(1, 4), mb("Gate")])
    s.node("w", "Wall", layer=8, comps=[box(1, 4), mb("BreakableWithExternalDebris")])
    lv, _, _ = s.build()
    assert [c["role"] for c in lv["colliders"]] == ["other", "other"]


def _lv(gates):
    return {"gates": [{"name": n, "targetScene": t, "entryPoint": e} for n, t, e in gates]}


def test_repair_gate_links_known_dynamic_and_reverse():
    levels = {"Shadow_04": _lv([("left1", "Dust_Maze_09_entrance", "right1"), ("right1", "Shadow_04b", "left1")]),
              "Dust_09": _lv([("right1", "Dust_Maze_Last_Hall", "left1"), ("door1", "Organ_01", "left1"),
                              ("left2", "Dust_Maze_08_completed", "right2")]),
              "Organ_01": _lv([("left1", "Dust_09", "door1"), ("left3", "Library_12", "door1"),
                               ("left2", "Nowhere", "x")]),
              "Shadow_04b": _lv([("left1", "Shadow_04", "right1")])}
    levels["Dust_09"]["gates"].append({"name": "door2", "targetScene": "Organ_01", "entryPoint": "left2"})
    rep = Report()
    n = B.repair_gate_links(levels, report=rep)
    g = {(s, x["name"]): (x["targetScene"], x["entryPoint"]) for s, lv in levels.items() for x in lv["gates"]}
    assert g[("Shadow_04", "left1")] == ("Dust_09", "right1")          # known link
    assert g[("Dust_09", "right1")] == ("Shadow_04", "left1")
    assert g[("Organ_01", "left2")] == ("Dust_09", "door2")            # unique reverse link
    assert g[("Organ_01", "left3")] == ("Library_12", "door1")         # stays external (sealed by the mod)
    assert g[("Dust_09", "left2")] == ("Dust_Maze_08_completed", "right2")
    assert g[("Shadow_04", "right1")] == ("Shadow_04b", "left1")       # valid in-pack link untouched
    assert n == 3 and rep.counts["-"]["gate_relinked"] == 3
    # partner not extracted -> nothing changes
    solo = {"Shadow_04": _lv([("left1", "Dust_Maze_09_entrance", "right1")])}
    assert B.repair_gate_links(solo, report=Report()) == 0


def test_tilemap_unverified_parts_are_counted():
    s = G()
    s.node("tm", "TileMap", comps=[mb("tk2dTileMap", width=40, height=20, data=pptr(5))])
    lv, _, rep = s.build(FakeResolver(data={5: {"tileSize": {"x": 1, "y": 1, "z": 1},
                                                "tileOrigin": {"x": 0.5, "y": 0.5, "z": 0}}}))
    assert (lv["width"], lv["height"]) == (pytest.approx(40), pytest.approx(20))     # origin not applied
    assert rep.counts["-"]["assume_tilemap_origin_ignored"] == 1
    lv, _, rep = s.build(FakeResolver(data={}))                                       # data unreadable
    assert rep.counts["-"]["assume_tilemap_tile_size_1"] == 1
