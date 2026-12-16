"""Actor sound effects: clip collection (AudioSource / FSM / sound tables), key selection, WAV + actor.json export."""
import json
import os
import types

import numpy as np

import validate_pack
from bwx import actors as A
from bwx import audio as AU
from bwx.scene_model import Comp, Node, SceneGraph
from bwx.unity_reader import UnityResolver


class FakeFile:
    name = "CAB-sfx"

    def __init__(self):
        self.objects = {}


class FakeObj:
    def __init__(self, f, pid, tname, data=None, name=None, image=None):
        self.assets_file = f
        self.path_id = pid
        self.type = types.SimpleNamespace(name=tname)
        self._data = data
        self._name = name
        self._image = image
        f.objects[pid] = self

    def parse_as_dict(self):
        return self._data

    def parse_as_object(self):
        return types.SimpleNamespace(image=self._image, m_Name=self._name)

    def peek_name(self):
        return self._name


def pp(pid):
    return {"m_FileID": 0, "m_PathID": pid}


# ------------------------------------------------------------------------------------------------ pure helpers
def test_classify_sound():
    assert AU.classify_sound(["Swamp_Muckman_death_01"]) == "death"
    assert AU.classify_sound(["enemy_generic_7", "Spit Antic"]) == "spit"
    assert AU.classify_sound(["mosquito_wings_loop"]) == "idle"
    assert AU.classify_sound(["zz", "Roar"]) == "roar"
    assert AU.classify_sound(["Hit Reaction"]) == "hit"
    assert AU.classify_sound(["Lunge"]) == "attack"
    assert AU.classify_sound(["nothing", "here"]) is None
    assert AU.classify_sound(["enemy_hit_01"]) == "hit"           # underscores/digits separate words
    assert AU.classify_sound(["HitReaction"]) == "hit"           # camelCase too


def test_walk_pptrs_ctx_collects_state_names():
    fsm = {"fsm": {"states": [{"name": "Idle", "actionData": {"unityObjectParams": [pp(1)]}},
                              {"name": "Death", "actionData": {"unityObjectParams": [pp(2), {"m_FileID": 0, "m_PathID": 0}]}}]},
           "m_GameObject": pp(99), "m_Script": pp(98)}
    got = list(AU.walk_pptrs_ctx(fsm))
    assert [p["m_PathID"] for p, _ in got] == [1, 2]          # null and skipped (m_GameObject/m_Script) PPtrs
    assert "Death" in got[1][1] and "Idle" not in got[1][1]


def test_select_sounds_variants_cap_and_unclassified():
    cands = [("c1", "muck_death_01", ()), ("c2", "muck_death_02", ()), ("c3", "x", ("Death",)),
             ("c4", "a", ("Attack",)), ("c5", "Weird Noise", ()), ("c6", "weird_noise", ())]
    out = AU.select_sounds(cands, max_variants=2)
    assert out[:3] == [("death", "c1"), ("death_2", "c2"), ("attack", "c4")]    # 3rd death variant dropped
    assert out[3:] == [("weird_noise", "c5"), ("weird_noise_2", "c6")]
    many = [(f"c{i}", f"hit_{i}", ()) for i in range(10)] + [(f"u{i}", f"misc{i}", ()) for i in range(10)]
    capped = AU.select_sounds(many, max_sounds=6, max_variants=4)
    assert len(capped) == 6 and [k for k, _ in capped][:4] == ["hit", "hit_2", "hit_3", "hit_4"]


def test_sanitize_key():
    assert AU.sanitize_key("Muck Man/Splash #2") == "muck_man_splash_2"
    assert AU.sanitize_key("") == "sound"


# ------------------------------------------------------------------------------------------------ collection + export
def make_actor():
    f = FakeFile()
    FakeObj(f, 30, "AudioClip", name="muckman_death_01")
    FakeObj(f, 31, "AudioClip", name="enemy_generic_swing")
    FakeObj(f, 32, "AudioClip", name="muckman_idle_loop")
    FakeObj(f, 33, "AudioClip", name="generic_sfx_7")
    FakeObj(f, 34, "AudioClip", name="zzz thing")
    FakeObj(f, 35, "AudioClip", name="long_ambience")
    FakeObj(f, 36, "AudioClip", name="never_reached")
    # ScriptableObject sound table (no GameObject) -> followed
    FakeObj(f, 40, "MonoBehaviour", data={"m_GameObject": pp(0), "m_Name": "Muckman Death Table",
                                          "clips": [{"Clip": pp(30), "Probability": 1.0}]})
    # a component of some other GameObject -> not followed
    FakeObj(f, 41, "MonoBehaviour", data={"m_GameObject": pp(77), "m_Name": "", "clip": pp(36)})
    g = SceneGraph("Shadow_05")
    h = types.SimpleNamespace(assets_file=f)
    root = Node("e", "Swamp Muckman (2)")
    root.add(Comp("MonoBehaviour", "HealthManager", data={"m_Enabled": 1, "deathTable": pp(40), "other": pp(41)}, handle=h))
    root.add(Comp("AudioSource", data={"m_Enabled": 1, "m_audioClip": pp(32)}, handle=h))
    root.add(Comp("MonoBehaviour", "PlayMakerFSM", data={"fsm": {"states": [
        {"name": "Attack", "actionData": {"unityObjectParams": [pp(31)]}},
        {"name": "Roar Start", "actionData": {"unityObjectParams": [pp(33), pp(34), pp(31)]}},
        {"name": "Ambient", "actionData": {"unityObjectParams": [pp(35)]}}]}}, handle=h))
    g.add(root)
    child = Node("c", "Sprite", parent="e")
    child.add(Comp("MonoBehaviour", "tk2dSpriteAnimator", data={"library": pp(50)}, handle=h))
    g.add(child)
    g.link()
    return f, g


def test_collect_actor_clips_contexts():
    f, g = make_actor()
    got = AU.collect_actor_clips(g, UnityResolver(types.SimpleNamespace(graph=g)), "e")
    names = [o._name for o, _ in got]
    assert names == ["muckman_death_01", "muckman_idle_loop", "enemy_generic_swing", "generic_sfx_7", "zzz thing",
                     "long_ambience"]
    ctx = dict((o._name, c) for o, c in got)
    assert "Muckman Death Table" in ctx["muckman_death_01"]
    assert "Roar Start" in ctx["generic_sfx_7"]


def fake_decode(clip):
    n = 30 * 22050 if clip._name == "long_ambience" else 2205
    return np.zeros((n, 1), dtype=np.int16), 22050


def test_export_actor_sounds_and_actor_json(tmp_path):
    f, g = make_actor()
    res = UnityResolver(types.SimpleNamespace(graph=g))
    out = tmp_path / "pack" / "actors" / "Swamp Muckman"
    out.mkdir(parents=True)
    (out / "actor.json").write_text(json.dumps({"name": "Swamp Muckman", "clips": {}}))
    (out / "sfx").mkdir()
    (out / "sfx" / "stale.wav").write_bytes(b"x")
    sounds = A.add_sounds(g, res, "e", "Swamp Muckman", str(out), decode=fake_decode)
    assert sounds == {"death": "sfx/death.wav", "idle": "sfx/idle.wav", "attack": "sfx/attack.wav",
                      "roar": "sfx/roar.wav", "roar_2": "sfx/roar_2.wav"}   # state context; 12 s+ ambience dropped
    assert sorted(os.listdir(out / "sfx")) == sorted(v.split("/")[1] for v in sounds.values())
    data = json.loads((out / "actor.json").read_text())
    assert data["sounds"] == dict(sorted(sounds.items()))
    samples, rate = AU.read_wav((out / "sfx" / "death.wav").read_bytes())
    assert rate == 22050 and samples.shape == (2205, 1)


def test_export_actor_sounds_decode_failure_is_a_warning(tmp_path):
    f, g = make_actor()
    out = tmp_path / "a"
    out.mkdir()
    (out / "actor.json").write_text(json.dumps({"name": "X", "clips": {}, "sounds": {"old": "sfx/old.wav"}}))

    def bad(_clip):
        raise ValueError("no fmod")
    assert A.add_sounds(g, UnityResolver(types.SimpleNamespace(graph=g)), "e", "X", str(out), decode=bad) == {}
    assert "sounds" not in json.loads((out / "actor.json").read_text())


def test_export_actor_writes_sounds_with_frames(tmp_path):
    """export_actor (frames from a tk2d library) + sounds; the pack validator accepts the actor."""
    from PIL import Image
    f, g = make_actor()
    FakeObj(f, 10, "Texture2D", image=Image.new("RGBA", (32, 32), (255, 0, 0, 255)))
    sdef = {"name": "i", "materialId": 0,
            "positions": [{"x": -0.5, "y": 0}, {"x": 0.5, "y": 0}, {"x": -0.5, "y": 1}, {"x": 0.5, "y": 1}],
            "uvs": [{"x": 0, "y": 0}, {"x": 1, "y": 0}, {"x": 0, "y": 1}, {"x": 1, "y": 1}]}
    FakeObj(f, 11, "MonoBehaviour", data={"spriteDefinitions": [sdef], "textures": [pp(10)], "materials": []})
    FakeObj(f, 50, "MonoBehaviour", data={"clips": [{"name": "Idle", "fps": 8, "wrapMode": 0,
                                                     "frames": [{"spriteCollection": pp(11), "spriteId": 0}]}]})
    res = UnityResolver(types.SimpleNamespace(graph=g))
    root = tmp_path / "pack" / "actors"
    got = A.export_actor(g, res, "e", "Swamp Muckman", str(root), set(), decode=fake_decode)
    assert got and got[0][0] == "Swamp Muckman"
    data = json.loads((root / "Swamp Muckman" / "actor.json").read_text())
    assert set(data["clips"]) == {"Idle"} and "death" in data["sounds"]
    r = validate_pack.Result()
    validate_pack.validate_actor(str(tmp_path / "pack"), "Swamp Muckman", r)
    assert r.errors == []
    # sounds=False leaves actor.json without sounds
    root2 = tmp_path / "pack2" / "actors"
    A.export_actor(g, res, "e", "Swamp Muckman", str(root2), set(), sounds=False)
    assert "sounds" not in json.loads((root2 / "Swamp Muckman" / "actor.json").read_text())
