"""tk2d actor export through the real UnityResolver code, with duck-typed stand-ins for UnityPy objects."""
import json
import os
import types

import pytest
from PIL import Image

import validate_pack
from bwx import actors as A
from bwx.scene_model import Comp, Node, SceneGraph
from bwx.unity_reader import UnityResolver


class FakeFile:
    name = "CAB-fake"

    def __init__(self):
        self.objects = {}


class FakeObj:
    def __init__(self, f, pid, tname, data=None, image=None):
        self.assets_file = f
        self.path_id = pid
        self.type = types.SimpleNamespace(name=tname)
        self._data = data
        self._image = image
        f.objects[pid] = self

    def parse_as_dict(self):
        return self._data

    def parse_as_object(self):
        return types.SimpleNamespace(image=self._image)


def pp(pid):
    return {"m_FileID": 0, "m_PathID": pid}


def sdef(x0, x1, u0, u1, name):
    return {"name": name, "materialId": 0,
            "positions": [{"x": x0, "y": 0, "z": 0}, {"x": x1, "y": 0, "z": 0}, {"x": x0, "y": 1, "z": 0}, {"x": x1, "y": 1, "z": 0}],
            "uvs": [{"x": u0, "y": 0}, {"x": u1, "y": 0}, {"x": u0, "y": 1}, {"x": u1, "y": 1}]}


@pytest.fixture()
def world():
    f = FakeFile()
    atlas = Image.new("RGBA", (64, 32), (0, 0, 0, 0))
    atlas.paste((255, 0, 0, 255), (0, 0, 32, 32))
    atlas.paste((0, 255, 0, 255), (32, 0, 64, 32))
    FakeObj(f, 10, "Texture2D", image=atlas)
    FakeObj(f, 11, "MonoBehaviour", data={"spriteDefinitions": [sdef(-0.5, 0.5, 0, 0.5, "idle0"), sdef(-1, 0, 0.5, 1, "walk0")],
                                          "textures": [pp(10)], "materials": [], "premultipliedAlpha": False})
    FakeObj(f, 12, "MonoBehaviour", data={"clips": [
        {"name": "Idle", "fps": 8, "wrapMode": 0, "frames": [{"spriteCollection": pp(11), "spriteId": 0}]},
        {"name": "Walk", "fps": 12, "wrapMode": 2, "frames": [{"spriteCollection": pp(11), "spriteId": 1},
                                                              {"spriteCollection": pp(11), "spriteId": 0}]},
        {"name": "Empty", "fps": 12, "frames": []},
        {"name": "Broken", "fps": 12, "frames": [{"spriteCollection": pp(99), "spriteId": 0}]},
    ]})
    FakeObj(f, 13, "MonoBehaviour", data={"clips": [{"name": "Fly", "fps": 10, "wrapMode": 0,
                                                     "frames": [{"spriteCollection": pp(11), "spriteId": 0}]}]})
    return f


def test_export_library_writes_actor_json(world, tmp_path):
    res = UnityResolver(types.SimpleNamespace(graph=None))
    out = str(tmp_path / "actors" / "Swamp Goomba")
    nc, nf = A.export_library(res, world.objects[12], "Swamp Goomba", out, scale=2.0)
    assert (nc, nf) == (2, 3)
    with open(os.path.join(out, "actor.json")) as fh:
        a = json.load(fh)
    assert a["name"] == "Swamp Goomba" and set(a["clips"]) == {"Idle", "Walk"}
    assert a["clips"]["Idle"]["loop"] is True and a["clips"]["Walk"]["loop"] is False
    assert a["clips"]["Walk"]["fps"] == 12
    f0 = a["clips"]["Idle"]["frames"][0]
    assert f0["ppu"] == pytest.approx(32 / 2.0)          # 32 texels per unit, actor scaled x2 in the scene
    assert (f0["pivotX"], f0["pivotY"]) == (0.5, 0.0)
    w0 = a["clips"]["Walk"]["frames"][0]
    assert (w0["pivotX"], w0["pivotY"]) == (1.0, 0.0)   # quad x -1..0: origin on the right edge
    img = Image.open(os.path.join(out, w0["png"]))
    assert img.getpixel((5, 5)) == (0, 255, 0, 255)
    assert a["clips"]["Walk"]["frames"][1]["png"] == f0["png"]        # same sprite -> same PNG


def test_export_actor_from_graph_and_effects(world, tmp_path):
    g = SceneGraph("Shadow_02")
    handle = types.SimpleNamespace(assets_file=world)
    root = Node("e", "Swamp Mosquito (1)", scale=(-1, 1, 1))
    g.add(root)
    sprite_holder = Node("s", "Sprite", parent="e")
    sprite_holder.add(Comp("MonoBehaviour", "tk2dSpriteAnimator", data={"library": pp(12), "m_Enabled": 1}, handle=handle))
    g.add(sprite_holder)
    fx = Node("fx", "Bile Spit Projectile", parent="e")
    fx.add(Comp("MonoBehaviour", "tk2dSpriteAnimator", data={"library": pp(13)}, handle=handle))
    g.add(fx)
    g.link()
    res = UnityResolver(types.SimpleNamespace(graph=g))
    done = set()
    root_dir = str(tmp_path / "pack" / "actors")
    got = A.export_actor(g, res, "e", "Swamp Mosquito", root_dir, done)
    assert [r[0] for r in got] == ["Swamp Mosquito", "Swamp Mosquito - Bile Spit Projectile"]
    assert A.export_actor(g, res, "e", "Swamp Mosquito", root_dir, done) == []       # once per type
    res_v = validate_pack.Result()
    validate_pack.validate_actor(str(tmp_path / "pack"), "Swamp Mosquito", res_v)
    assert res_v.errors == []


def test_actor_without_animator_warns(tmp_path):
    g = SceneGraph("S")
    g.add(Node("e", "Bloat Roach"))
    g.link()
    assert A.export_actor(g, UnityResolver(types.SimpleNamespace(graph=g)), "e", "Bloat Roach", str(tmp_path), set()) == []


def test_actor_dir_name():
    assert A.actor_dir_name("Swamp Muckman") == "Swamp Muckman"
    assert A.actor_dir_name('a:b?"c') == "a_b__c"
