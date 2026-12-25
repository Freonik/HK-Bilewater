"""make_test_pack + validate_pack, and the Python contract vs mod/src/Pack/PackModel.cs."""
import json
import os
import re
import shutil

import pytest

import make_test_pack
import validate_pack
from bwx import geom
from bwx import pack as P
from conftest import PACKMODEL

CS_TYPES = {"int": {"int"}, "float": {"float"}, "bool": {"bool"}, "string": {"str", "str?"}, "float[]": {"float4?", "floats?"},
            "List<float[]>": {"points"}, "List<string>": {"strlist"}, "Dictionary<string, string>": {"strdict"},
            "EnemySpawn": {"obj?"}, "Dictionary<string, ClipData>": {"dict"},
            "Dictionary<string, float>": {"floatdict"}}


def parse_packmodel():
    src = open(PACKMODEL, encoding="utf-8").read()
    # partial classes may be extended in sibling files PackModel.*.cs: merge their [JsonProperty] fields
    import glob as _glob
    all_src = [src] + [open(f, encoding="utf-8").read()
                       for f in sorted(_glob.glob(os.path.join(os.path.dirname(PACKMODEL), "PackModel.*.cs")))]
    classes = {}
    for text in all_src:
        for m in re.finditer(r"public (?:partial )?class (\w+)\s*\{(.*?)\n    \}", text, re.S):
            fields = classes.setdefault(m.group(1), {})
            for f in re.finditer(r'\[JsonProperty\("(\w+)"\)\]\s*public\s+([\w<>\[\], ]+?)\s+\w+\s*[;=]', m.group(2)):
                fields[f.group(1)] = f.group(2).strip()
    roles = re.findall(r'public const string \w+ = "(\w+)";', src)
    fmt = int(re.search(r"public const int Current = (\d+);", src).group(1))
    return classes, roles, fmt


@pytest.mark.skipif(not os.path.isfile(PACKMODEL), reason="PackModel.cs not found")
def test_contract_matches_packmodel_cs():
    classes, roles, fmt = parse_packmodel()
    pairs = {"PackManifest": P.MANIFEST, "LevelData": P.LEVEL, "SpriteData": P.SPRITE, "ColliderData": P.COLLIDER,
             "GateData": P.GATE, "EnemySpawn": P.ENEMY, "ActorData": P.ACTOR, "ClipData": P.CLIP, "FrameData": P.FRAME,
             "TrapData": P.TRAP}
    for cls, spec in pairs.items():
        cs = classes[cls]
        assert set(cs) == set(spec), f"{cls}: C# {sorted(cs)} vs Python {sorted(spec)}"
        for name, cstype in cs.items():
            if cstype.startswith("List<") and cstype not in CS_TYPES:
                expected = {"list"}
            else:
                expected = CS_TYPES[cstype]
            assert spec[name][0] in expected, f"{cls}.{name}: C# {cstype} vs {spec[name][0]}"
    assert tuple(roles) == P.ROLES
    assert fmt == P.FORMAT


@pytest.fixture(scope="module")
def test_pack(tmp_path_factory):
    out = str(tmp_path_factory.mktemp("pack"))
    make_test_pack.make(out)
    return out


def load(pack, scene):
    with open(os.path.join(pack, "scenes", scene, "level.json"), encoding="utf-8") as fh:
        return json.load(fh)


def test_test_pack_is_valid_without_warnings(test_pack):
    res = validate_pack.validate(test_pack)
    assert res.errors == []
    assert res.warnings == []
    assert validate_pack.main([test_pack, "--strict", "--quiet"]) == 0
    with open(os.path.join(test_pack, "pack.json")) as fh:
        man = json.load(fh)
    assert man["scenes"] == ["Shadow_01", "Shadow_02", "Shadow_18"]
    assert man["generator"] == "make_test_pack" and man["format"] == 1
    assert set(man["music"]) == {"area", "boss"}
    assert not os.path.exists(os.path.join(test_pack, "actors"))


def test_test_pack_topology(test_pack):
    s1, s2, s18 = (load(test_pack, s) for s in ("Shadow_01", "Shadow_02", "Shadow_18"))
    g1 = {g["name"]: g for g in s1["gates"]}
    assert g1["left1"]["targetScene"] == "Aqueduct_04"            # entry gate: first non-Shadow target
    assert g1["right1"]["targetScene"] == "Shadow_02" and g1["right1"]["entryPoint"] == "left1"
    g2 = {g["name"]: g for g in s2["gates"]}
    assert (g2["left1"]["targetScene"], g2["right1"]["targetScene"]) == ("Shadow_01", "Shadow_18")
    assert [g["targetScene"] for g in s18["gates"]] == ["Shadow_02"]
    roles2 = {c["role"] for c in s2["colliders"]}
    assert {"terrain", "spikes", "maggot", "water"} <= roles2
    types2 = {e["type"] for e in s2["enemies"]}
    assert types2 == {"Swamp Muckman", "Swamp Muckman Tall", "Swamp Mosquito", "Swamp Goomba", "Bloat Roach",
                      "Dustroach Pollywog", "Swamp Drifter"}
    assert all(e["wave"] == -1 for e in s2["enemies"])
    waves = sorted({e["wave"] for e in s18["enemies"]})
    assert waves == [0, 1, 2, 3, 4]
    assert s18["boss"]["type"] == "Swamp Shaman"
    assert "maggot" in {c["role"] for c in s18["colliders"]} and "camera" in {c["role"] for c in s18["colliders"]}
    for lv in (s1, s2, s18):
        assert lv["width"] >= 40 and lv["height"] >= 20
        assert lv["sprites"]


def terrain_shapes(lv):
    return [([tuple(p) for p in c["points"]], c["shape"] == "poly") for c in lv["colliders"]
            if c["role"] == "terrain"]


def test_test_pack_geometry_walkable(test_pack):
    """Every respawn point stands just above a floor, is not inside a wall, and the hero (about 1 x 2.5 units)
    can walk from it towards the room: the 2.5 units above the floor are free for at least 3 units inwards."""
    for scene in ("Shadow_01", "Shadow_02", "Shadow_18"):
        lv = load(test_pack, scene)
        shapes = terrain_shapes(lv)
        for g in lv["gates"]:
            rx, ry = g["respawnX"], g["respawnY"]
            assert not geom.inside_any(rx, ry, shapes), (scene, g["name"])
            floor = geom.ground_below(rx, ry, shapes, max_drop=3.0)
            assert floor is not None and 0 < ry - floor <= 1.5, (scene, g["name"], floor)
            step = 0.5 if g["respawnFacingRight"] else -0.5
            for k in range(7):
                x = rx + k * step
                f = geom.ground_below(x, ry, shapes, max_drop=3.0)
                assert f is not None and abs(f - floor) < 0.01, (scene, g["name"], x)
                for h in (0.3, 1.2, 2.4):
                    assert not geom.inside_any(x, floor + h, shapes), (scene, g["name"], x, h)
            # walking out through the gate: the opening is free of terrain
            for h in (0.5, 1.5, 2.5):
                assert not geom.inside_any(g["x"], floor + h, shapes), (scene, g["name"], h)
        for e in lv["enemies"] + ([lv["boss"]] if lv["boss"] else []):
            assert not geom.inside_any(e["x"], e["y"], shapes), (scene, e)


def test_test_pack_no_audio(tmp_path):
    make_test_pack.make(str(tmp_path), audio=False)
    res = validate_pack.validate(str(tmp_path))
    assert res.ok, res.errors
    assert load(str(tmp_path), "Shadow_01")["music"] is None


def test_make_test_pack_cli(tmp_path):
    assert make_test_pack.main(["--out", str(tmp_path / "p")]) == 0
    assert validate_pack.main([str(tmp_path / "p"), "--quiet"]) == 0


# ------------------------------------------------------------------------------------------------ validator catches
def corrupt(test_pack, tmp_path, scene, mutate):
    dst = str(tmp_path / "bad")
    shutil.copytree(test_pack, dst)
    p = os.path.join(dst, "scenes", scene, "level.json")
    with open(p) as fh:
        lv = json.load(fh)
    mutate(lv)
    with open(p, "w") as fh:
        json.dump(lv, fh)
    return validate_pack.validate(dst)


@pytest.mark.parametrize("mutate,needle", [
    (lambda lv: lv["sprites"][0].update(png="sprites/missing.png"), "missing PNG"),
    (lambda lv: lv["sprites"][0].update(pivotX=1.5), "pivot"),
    (lambda lv: lv["colliders"][0].update(role="lava"), "role"),
    (lambda lv: lv["colliders"][0].update(points=[[0, 0], [1, 1]]), "needs >= 3"),
    (lambda lv: lv["enemies"][0].update(wave=1.0), "wrong type"),
    (lambda lv: lv["gates"][1].update(entryPoint="nope"), "entry point"),
    (lambda lv: lv.update(width=10), "smaller than"),
    (lambda lv: lv.update(name="Other"), "name"),
    (lambda lv: lv.pop("gates"), "missing required field 'gates'"),
    (lambda lv: lv["gates"][0].update(respawnFacingRight=1), "wrong type"),
    (lambda lv: lv.update(music="nokey"), "music"),
])
def test_validator_catches(test_pack, tmp_path, mutate, needle):
    res = corrupt(test_pack, tmp_path, "Shadow_01", mutate)
    assert not res.ok
    assert any(needle in e for e in res.errors), res.errors


@pytest.mark.parametrize("mutate,needle", [
    (lambda lv: lv["enemies"][0].update(x=999), "outside the room"),     # Silksong parks pooled enemies off-room
    (lambda lv: lv["gates"][0].update(respawnY=-5), "respawn"),           # mod falls back to a point inside the gate
])
def test_validator_warns_only_for_parked_objects(test_pack, tmp_path, mutate, needle):
    res = corrupt(test_pack, tmp_path, "Shadow_01", mutate)
    assert res.ok, res.errors
    assert any(needle in w for w in res.warnings), res.warnings


def test_validator_manifest_and_files(test_pack, tmp_path):
    dst = str(tmp_path / "m")
    shutil.copytree(test_pack, dst)
    with open(os.path.join(dst, "pack.json")) as fh:
        man = json.load(fh)
    man["scenes"].append("Shadow_77")
    man["music"]["boss"] = "audio/none.wav"
    man["format"] = 2
    with open(os.path.join(dst, "pack.json"), "w") as fh:
        json.dump(man, fh)
    errs = validate_pack.validate(dst).errors
    assert any("Shadow_77" in e for e in errs)
    assert any("none.wav" in e for e in errs)
    assert any("format 2" in e for e in errs)
    os.remove(os.path.join(dst, "pack.json"))
    assert not validate_pack.validate(dst).ok


def test_validator_rejects_nan_and_bad_actor(test_pack, tmp_path):
    dst = str(tmp_path / "n")
    shutil.copytree(test_pack, dst)
    p = os.path.join(dst, "scenes", "Shadow_02", "level.json")
    txt = open(p).read().replace('"width":64.0', '"width":NaN', 1).replace('"width": 64.0', '"width": NaN', 1)
    open(p, "w").write(txt)
    assert any("JSON" in e for e in validate_pack.validate(dst).errors)
    ad = os.path.join(dst, "actors", "Swamp Goomba")
    os.makedirs(ad)
    with open(os.path.join(ad, "actor.json"), "w") as fh:
        json.dump({"name": "Swamp Goomba", "clips": {"Walk": {"fps": 12, "loop": True,
                                                               "frames": [{"png": "f.png", "ppu": 64, "pivotX": 0.5, "pivotY": 0}]}}}, fh)
    assert any("missing PNG f.png" in e for e in validate_pack.validate(dst).errors)


def test_dump_json_refuses_nan(tmp_path):
    with pytest.raises(ValueError):
        P.dump_json(str(tmp_path / "x.json"), {"a": float("nan")})
    assert P.type_ok(3, "int") and not P.type_ok(True, "int") and not P.type_ok(3.0, "int")
    assert P.type_ok(3, "float") and not P.type_ok(float("inf"), "float")
    assert P.type_ok(None, "float4?") and P.type_ok([1, 1, 1, 1], "float4?") and not P.type_ok([1, 1], "float4?")
