"""Extractor code on real Unity files: UnityPy's sample bundles and a public WebGL 2D platformer build (also turned
into a fake Silksong install with split bundles, a stripped engine version and TypeTreeGenerator-only
MonoBehaviours, see fakegame.py)."""
import json
import os

import numpy as np
import pytest

import bw_extract
import validate_pack
from bwx import audio as AU
from bwx import steam
from bwx.bundles import BundleIndex, make_lazy_env, read_bundle_directory, read_bundle_directory_unitypy, simplify
from bwx.unity_reader import UnityResolver, UnityScene, classify_fields
from conftest import WEB_DATA, sample


# ------------------------------------------------------------------------------------------------ bundles
@pytest.mark.parametrize("name", ["atlas_test", "banner_1", "char_118_yuki.ab", "xinzexi_2_n_tex"])
def test_fast_directory_reader_matches_unitypy(name, unity_version):
    unity_version("2018.4.0f1")
    p = sample(name)
    sig, eng, nodes = read_bundle_directory(p)
    assert sig == "UnityFS" and nodes == read_bundle_directory_unitypy(p)[2]


def test_directory_reader_rejects_non_bundles():
    with pytest.raises(Exception):
        read_bundle_directory(sample("xinzexi_2_n_tex_mesh"))


def test_simplify_cab_names():
    assert simplify("archive:/CAB-abc/CAB-ABC") == "cab-abc"
    assert simplify("Library/unity default resources") == "unity default resources"
    assert simplify("globalgamemanagers.assets") == "globalgamemanagers.assets"


def test_index_scene_lookup_and_cache(fake_install, tmp_path):
    cache = str(tmp_path / "idx.json")
    idx = BundleIndex(fake_install["bundles"]).build(cache_path=cache)
    assert idx.find_scene("Shadow_01") == "scenes_scenes_scenes/shadow_01.bundle"
    assert idx.find_scene("shadow_01") == "scenes_scenes_scenes/shadow_01.bundle"
    assert idx.find_scene("Shadow_0") is None
    assert idx.scenes_with_prefix(["Shadow_"]) == ["Shadow_01"]
    assert idx.owner_of("archive:/x/sharedassets0.assets") == "shared_assets_all.bundle"
    assert os.path.isfile(cache)
    idx2 = BundleIndex(fake_install["bundles"]).build(cache_path=cache)      # from cache
    assert idx2.cab_owner == idx.cab_owner


def test_index_filename_fallback(tmp_path):
    idx = BundleIndex(str(tmp_path))
    idx.entries = {"scenes_scenes_scenes/shadow_04_0123456789abcdef0123456789abcdef.bundle": {"nodes": ["CAB-1"]},
                   "scenes_scenes_scenes/shadow_04b.bundle": {"nodes": ["CAB-2"]}}
    idx._derive()
    assert idx.find_scene("Shadow_04").startswith("scenes_scenes_scenes/shadow_04_")
    assert idx.find_scene("Shadow_04b") == "scenes_scenes_scenes/shadow_04b.bundle"
    assert idx.scenes_with_prefix(["shadow_"]) == ["shadow_04", "shadow_04b"]


def test_lazy_env_loads_dependency_bundle_on_demand(fake_install, unity_version):
    unity_version("2022.3.52f1")
    idx = BundleIndex(fake_install["bundles"]).build()
    env = make_lazy_env(idx, fake_install["data"])
    assert env.load_bundle_rel("scenes_scenes_scenes/shadow_01.bundle", dependency=False)
    assert env.bw_loaded == {"scenes_scenes_scenes/shadow_01.bundle"}
    files = bw_extract.scene_serialized_files(env.files[idx.path("scenes_scenes_scenes/shadow_01.bundle")])
    assert [f.name for f in files] == ["BuildPlayer-Shadow_01"]
    # a SpriteRenderer's sprite lives in sharedassets*.assets -> the shared bundle gets loaded by the deref
    sr = next(o for o in files[0].objects.values() if o.type.name == "SpriteRenderer")
    sp = sr.parse_as_object().m_Sprite.deref()
    assert sp.type.name == "Sprite"
    assert "shared_assets_all.bundle" in env.bw_loaded
    assert not env.load_bundle_rel("does/not/exist.bundle")


# ------------------------------------------------------------------------------------------------ scene reading
def test_unity_scene_graph_on_public_webgl_build(unity_version):
    """Object walking on a real Unity 2022 build: hierarchy, transforms, components, MonoScript names."""
    import UnityPy
    if not os.path.isfile(WEB_DATA):
        pytest.skip("WebGL build not available")
    unity_version("2022.3.52f1")
    env = UnityPy.load(WEB_DATA)
    b = list(env.files.values())[0].files["data.unity3d"]
    us = UnityScene(env, "level3", [b.files["level3"]])
    g = us.build_graph()
    assert len(g.nodes) == 93
    types = {c.type for n in g.nodes.values() for c in n.comps}
    assert {"SpriteRenderer", "BoxCollider2D", "MonoBehaviour", "CompositeCollider2D"} <= types
    scripts = {c.script for n in g.nodes.values() for c in n.comps if c.type == "MonoBehaviour"}
    assert {"Fish", "Checkpoint", "CaveExitScript"} <= scripts
    # every non-root node has a resolved parent; paths are slash-joined
    fish = [nid for nid, n in g.nodes.items() if n.name.startswith("Fish")]
    assert len(fish) == 16
    assert all("/" in g.path(nid) or g.nodes[nid].parent is None for nid in fish)
    # consistency of the chain: child world position = parent world matrix applied to the local position
    from bwx import geom
    for nid in [n for n in g.nodes if g.nodes[n].parent is not None]:
        p = g.nodes[nid].parent
        wx, wy = geom.apply(g.world(p), *g.nodes[nid].pos)
        assert geom.position(g.world(nid))[:2] == (pytest.approx(wx), pytest.approx(wy))
    # alias + resolver: sprites export with real Unity data
    res = UnityResolver(us, {})
    sr = next(c for n in g.nodes.values() for c in n.comps if c.type == "SpriteRenderer" and c.get("m_Sprite", {}).get("m_PathID"))
    si = res.sprite(sr.get("m_Sprite"), sr)
    assert si is not None and si.ppu > 0 and 0 <= si.pivot[0] <= 1
    assert res.material_name(sr.get("m_Materials")[0], sr) != ""
    us2 = UnityScene(env, "level3", [b.files["level3"]], script_alias={"Fish": "HealthManager"})
    g2 = us2.build_graph()
    assert sum(1 for n in g2.nodes.values() if n.has_script("HealthManager")) == 16


def test_scene_walk_files_skips_shared_assets():
    import types
    from bwx.unity_reader import scene_walk_files
    a = types.SimpleNamespace(name="BuildPlayer-Shadow_01")
    b = types.SimpleNamespace(name="BuildPlayer-Shadow_01.sharedAssets")
    assert scene_walk_files([a, b]) == [a]
    assert scene_walk_files([b]) == [b]


def test_classify_fields():
    assert classify_fields({"targetScene": 1, "entryPoint": 2}) == "TransitionPoint"
    assert classify_fields({"damageDealt": 1, "hazardType": 2}) == "DamageHero"
    assert classify_fields({"collection": 1, "_spriteId": 2}) == "tk2dSprite"
    assert classify_fields({"library": 1, "defaultClipId": 2}) == "tk2dSpriteAnimator"
    assert classify_fields({"foo": 1}) == ""


# ------------------------------------------------------------------------------------------------ TypeTreeGenerator
def test_generator_header_fix_matches_unity_layout(fake_install):
    from UnityPy.enums import ClassIDType
    from UnityPy.helpers.Tpk import get_typetree_node
    from UnityPy.helpers.UnityVersion import UnityVersion
    from bwx.ttgen import make_typetree_generator
    g = make_typetree_generator("2022.3.52f1", os.path.join(fake_install["data"], "Managed"))
    assert g is not None
    node = g.get_nodes_up("Assembly-CSharp", "TransitionPoint")
    tpk = get_typetree_node(ClassIDType.MonoBehaviour, UnityVersion.from_str("2022.3.52f1"))
    want = {c.m_Name: c.m_MetaFlag & 0x4000 for c in tpk.m_Children}
    got = {c.m_Name: c.m_MetaFlag & 0x4000 for c in node.m_Children if c.m_Name in want}
    assert got == want
    names = [c.m_Name for c in node.m_Children]
    assert names[:4] == ["m_GameObject", "m_Enabled", "m_Script", "m_Name"]
    assert {"targetScene", "entryPoint", "respawnMarker"} <= set(names)
    assert g.get_nodes_up("Assembly-CSharp", "TransitionPoint") is node          # cached
    with pytest.raises(BaseException):
        g.get_nodes_up("Assembly-CSharp", "NoSuchClass")
    assert make_typetree_generator("2022.3.52f1", "/nonexistent") is None


# ------------------------------------------------------------------------------------------------ end to end
def test_bw_extract_end_to_end_on_fake_install(fake_install, tmp_path):
    out = str(tmp_path / "pack")
    rc = bw_extract.main(["--silksong", fake_install["install"], "--out", out, "--terrain-layer", "3"])
    assert rc == 0
    assert validate_pack.validate(out).ok
    with open(os.path.join(out, "pack.json")) as fh:
        man = json.load(fh)
    assert man["generator"] == "bw_extract" and man["scenes"] == ["Shadow_01"] and man["format"] == 1
    assert "2022.3.52f1" in man["source"]                # engine version read from globalgamemanagers
    with open(os.path.join(out, "scenes", "Shadow_01", "level.json")) as fh:
        lv = json.load(fh)
    gates = {g["name"]: g for g in lv["gates"]}
    assert set(gates) == {"left1", "right1"}
    assert (gates["left1"]["targetScene"], gates["left1"]["entryPoint"]) == ("Aqueduct_04", "right1")
    assert (gates["right1"]["targetScene"], gates["right1"]["entryPoint"]) == ("Shadow_02", "left1")
    assert gates["right1"]["respawnFacingRight"] is True          # read from the HazardRespawnMarker via the PPtr
    # the marker is one of the checkpoints: its world position (= its sprite's position) is the respawn point
    cps = [(s["x"], s["y"]) for s in lv["sprites"] if s["path"].split("/")[-1].startswith("CheckPoint")]
    assert len(cps) == 3
    assert any(abs(x - gates["right1"]["respawnX"]) < 1e-3 and abs(y - gates["right1"]["respawnY"]) < 1e-3 for x, y in cps)
    assert len(lv["enemies"]) == 16 and {e["type"] for e in lv["enemies"]} == {"Fish"}
    assert lv["sprites"] and all(os.path.isfile(os.path.join(out, "scenes", "Shadow_01", s["png"])) for s in lv["sprites"])
    assert any(c["role"] == "terrain" for c in lv["colliders"])
    assert lv["width"] >= 29.2 and lv["height"] >= 16.6
    for c in lv["colliders"]:
        for x, y in c["points"]:
            assert -1 <= x <= lv["width"] + 1 and -1 <= y <= lv["height"] + 1
    log = open(os.path.join(out, "extract_log.txt"), encoding="utf-8").read()
    assert "SUMMARY" in log and "Pack validation: OK" in log
    # second run into the same folder: cache used, scene folder replaced, still valid
    assert bw_extract.main(["--silksong", fake_install["install"], "--out", out, "--terrain-layer", "3",
                            "--scenes", "Shadow_01", "--no-audio", "--eager-deps"]) == 0
    assert validate_pack.validate(out).ok


def test_bw_extract_errors_are_clean(tmp_path, fake_install):
    out = str(tmp_path / "p")
    assert bw_extract.main(["--silksong", str(tmp_path / "nowhere"), "--out", out]) == 2
    assert bw_extract.main(["--silksong", fake_install["install"], "--out", out, "--scenes", "Shadow_404"]) == 2
    assert bw_extract.main(["--silksong", fake_install["install"], "--out", out, "--list-scenes"]) == 0


# ------------------------------------------------------------------------------------------------ audio
def test_audio_clips_to_pcm16(unity_version):
    import UnityPy
    unity_version("5.6.7f1")
    env = UnityPy.load(sample("char_118_yuki.ab"))
    clips = [o for o in env.objects if o.type.name == "AudioClip"][:3]
    tracks = [AU.clip_tracks(o)[0] for o in clips]
    for s, rate in tracks:
        assert s.dtype == np.int16 and rate == 44100 and s.shape[1] == 1 and len(s) > 1000
    s, rate = AU.mix(tracks)
    assert len(s) == max(len(t[0]) for t in tracks)
    data = AU.write_wav(s, rate)
    back, r2 = AU.read_wav(data)
    assert r2 == 44100 and back.shape == s.shape and data[20:22] == b"\x01\x00" and data[34:36] == b"\x10\x00"

    class FakeFile:
        objects = {c.path_id: c for c in clips}
        name = "x"

    class FakeCue:
        assets_file = clips[0].assets_file

        def parse_as_dict(self):
            return {"m_Name": "Cue", "channelInfos": [{"clip": {"m_FileID": 0, "m_PathID": c.path_id}, "sync": 1}
                                                      for c in clips]}

        def parse_monobehaviour_head(self):
            raise ValueError("no head")
    wav, names = AU.cue_to_wav(FakeCue(), layers="all")
    assert len(names) == 3 and AU.read_wav(wav)[0].shape[0] == len(s)
    wav1, names1 = AU.cue_to_wav(FakeCue(), layers="main")
    assert len(names1) == 1


def test_wav_reader_formats():
    import struct

    def wav(tag, bits, payload, ch=1, rate=8000):
        fmt = struct.pack("<HHIIHH", tag, ch, rate, rate * ch * bits // 8, ch * bits // 8, bits)
        return b"RIFF" + struct.pack("<I", 36 + len(payload)) + b"WAVE" + b"fmt " + struct.pack("<I", 16) + fmt + \
            b"data" + struct.pack("<I", len(payload)) + payload
    f32 = np.array([0.5, -0.5], dtype="<f4").tobytes()
    s, r = AU.read_wav(wav(3, 32, f32))
    assert list(s[:, 0]) == [16383, -16383] and r == 8000
    s, _ = AU.read_wav(wav(1, 8, bytes([128, 255])))
    assert list(s[:, 0]) == [0, 127 << 8]
    s, _ = AU.read_wav(wav(1, 24, bytes([0, 0, 0x40, 0, 0, 0xC0])))
    assert list(s[:, 0]) == [0x4000, -0x4000]
    with pytest.raises(ValueError):
        AU.read_wav(b"OggS" + b"\0" * 40)


def test_boss_cue_pick():
    c = [("Bilewater", 1), ("Enemy Battle Grind", 2), ("Boss Generic", 3)]
    assert AU.pick_boss_cue(c, "Bilewater")[0] == "Enemy Battle Grind"
    assert AU.pick_boss_cue([("Bilewater", 1), ("Arena Fight", 2)], "Bilewater")[0] == "Arena Fight"
    assert AU.pick_boss_cue([("Bilewater", 1)], "Bilewater") == (None, None)
    assert list(AU.walk_pptrs({"a": [{"m_FileID": 0, "m_PathID": 5}, {"m_FileID": 0, "m_PathID": 0}], "b": {"c": 1}})) == \
        [{"m_FileID": 0, "m_PathID": 5}]


# ------------------------------------------------------------------------------------------------ steam
VDF_NEW = r'''"libraryfolders"
{
	"0"
	{
		"path"		"C:\\Program Files (x86)\\Steam"
		"apps" { "228980" "1" }
	}
	"1"
	{
		"path"		"D:\\SteamLibrary"   // comment
		"apps" { "1030300" "7700000000" }
	}
}'''
VDF_OLD = '"LibraryFolders"\n{\n\t"TimeNextStatsReport"\t"1"\n\t"1"\t"E:\\\\Games\\\\Steam"\n}\n'


def test_vdf_parsing_and_libraries(tmp_path):
    d = steam.parse_vdf(VDF_NEW)
    assert d["libraryfolders"]["1"]["path"] == "D:\\SteamLibrary"
    assert d["libraryfolders"]["1"]["apps"]["1030300"] == "7700000000"
    assert steam.parse_vdf(VDF_OLD)["LibraryFolders"]["1"] == "E:\\Games\\Steam"
    root = tmp_path / "Steam"
    (root / "steamapps").mkdir(parents=True)
    lib2 = tmp_path / "Lib2"
    (root / "steamapps" / "libraryfolders.vdf").write_text(
        '"libraryfolders" { "0" { "path" "%s" } "1" { "path" "%s" } }' % (str(root).replace("\\", "\\\\"),
                                                                       str(lib2).replace("\\", "\\\\")))
    libs = steam.library_folders(str(root))
    assert [os.path.normpath(x) for x in libs] == [os.path.normpath(str(root)), os.path.normpath(str(lib2))]
    # appmanifest installdir wins over the default folder name
    sa = lib2 / "steamapps"
    sa.mkdir(parents=True)
    (sa / "appmanifest_1030300.acf").write_text('"AppState" { "appid" "1030300" "installdir" "Silksong Custom" }')
    cands = steam.candidates_in_library(str(lib2))
    assert cands[0].endswith(os.path.join("common", "Silksong Custom"))


def test_data_dir_detection_and_version(tmp_path, fake_install):
    assert steam.find_data_dir(fake_install["install"]) == fake_install["data"]
    assert steam.find_data_dir(fake_install["data"]) == fake_install["data"]
    gp = tmp_path / "GamePass" / "Content" / "Hollow Knight Silksong_Data"
    gp.mkdir(parents=True)
    (gp / "globalgamemanagers").write_bytes(b"\0" * 20 + b"6000.0.50f1\0" + b"\0" * 10)
    assert steam.find_data_dir(str(tmp_path / "GamePass")) == str(gp)
    assert steam.unity_version(str(gp)) == "6000.0.50f1"
    assert steam.unity_version(str(tmp_path)) == "6000.0.50f1"          # default when unreadable
    assert steam.unity_version(fake_install["data"]) == "2022.3.52f1"
    assert steam.find_data_dir(str(tmp_path / "nothing")) is None
    assert steam.bundle_root(fake_install["data"]) == fake_install["bundles"]


UNITY6_FIELDS = {
    "GameObject": ["m_Component", "m_Layer", "m_Name", "m_Tag", "m_IsActive"],
    "Transform": ["m_LocalRotation", "m_LocalPosition", "m_LocalScale", "m_Father", "m_GameObject"],
    "SpriteRenderer": ["m_Enabled", "m_Sprite", "m_Color", "m_FlipX", "m_FlipY", "m_SortingLayerID", "m_SortingOrder",
                       "m_DrawMode", "m_Size", "m_Materials"],
    "MeshRenderer": ["m_Enabled", "m_SortingLayerID", "m_SortingOrder"],
    "Sprite": ["m_Rect", "m_Pivot", "m_PixelsToUnits", "m_RD", "m_SpriteAtlas", "m_RenderDataKey", "m_AtlasTags"],
    "BoxCollider2D": ["m_Enabled", "m_IsTrigger", "m_Offset", "m_Size", "m_EdgeRadius", "m_CompositeOperation"],
    "PolygonCollider2D": ["m_Enabled", "m_IsTrigger", "m_Offset", "m_Points", "m_CompositeOperation"],
    "EdgeCollider2D": ["m_Enabled", "m_IsTrigger", "m_Offset", "m_Points"],
    "CircleCollider2D": ["m_Enabled", "m_IsTrigger", "m_Offset", "m_Radius"],
    "CompositeCollider2D": ["m_Enabled", "m_IsTrigger", "m_Offset", "m_CompositePaths", "m_GeometryType"],
    "MonoBehaviour": ["m_GameObject", "m_Enabled", "m_Script", "m_Name"],
    "MonoScript": ["m_ClassName", "m_Namespace", "m_AssemblyName"],
    "TagManager": ["m_SortingLayers"],
    "AudioClip": ["m_Name", "m_Resource", "m_Channels", "m_Frequency"],
}


def test_unity6_class_layouts_have_the_fields_we_read():
    """UnityPy's TPK for 6000.0.50f1 (Silksong) contains every builtin field the builder reads."""
    from UnityPy.enums import ClassIDType
    from UnityPy.helpers.Tpk import get_typetree_node
    from UnityPy.helpers.UnityVersion import UnityVersion
    v = UnityVersion.from_str("6000.0.50f1")
    for cls, fields in UNITY6_FIELDS.items():
        names = [c.m_Name for c in get_typetree_node(getattr(ClassIDType, cls), v).m_Children]
        assert not [f for f in fields if f not in names], cls
    from bwx.ttgen import header_flags
    hf = header_flags("6000.0.50f1")
    assert hf["m_Enabled"] & 0x4000 and not hf["m_Script"] & 0x4000


# ------------------------------------------------------------------------------------------------ Silksong verification
def test_classify_fields_silksong_signatures():
    # serialized field names from Silksong.GameLibs 1.2.0-silksong1.0.30000 (research/silksong_types.md)
    assert classify_fields({"respawnFacingDirection": 2, "respawnFacingRight": 0}) == "HazardRespawnMarker"
    assert classify_fields({"respawnFacingRight": 1}) == "HazardRespawnMarker"
    assert classify_fields({"surfaceWater": 1, "maggotRegion": 2, "heroMaggotsPrefab": 3}) == "UnMaggotRegion"
    assert classify_fields({"surfaceWater": 1, "maggotKillEffect": 2, "heroMaggotsPrefab": 3}) == "MaggotRegion"
    assert classify_fields({"color": 1, "flowSpeed": 0.0, "useSpaAnims": False}) == "SurfaceWaterRegion"
    assert classify_fields({"waves": [], "camLocks": None, "gates": None}) == "BattleScene"
    assert classify_fields({"startDelay": 0, "remainingEnemyToEnd": 0, "activateEnemiesOnStart": 1}) == "BattleWave"
    assert classify_fields({"atmosCue": 1, "musicCue": 2, "mapZone": 36}) == "CustomSceneManager"
    assert classify_fields({"hp": 10, "enemyType": 0, "invincible": False}) == "HealthManager"


def test_find_scene_how_and_version_found(tmp_path, fake_install):
    idx = BundleIndex(str(tmp_path))
    idx.entries = {"scenes_scenes_scenes/organ_01.bundle": {"nodes": ["CAB-1"]}}
    idx._derive()
    assert idx.find_scene_how("Organ_01") == ("scenes_scenes_scenes/organ_01.bundle", "filename")
    assert idx.find_scene_how("Dust_09") == (None, None)
    idx2 = BundleIndex(fake_install["bundles"]).build()
    assert idx2.find_scene_how("Shadow_01") == ("scenes_scenes_scenes/shadow_01.bundle", "node")
    assert steam.unity_version_found(str(tmp_path)) is None
    assert steam.unity_version_found(fake_install["data"]) == "2022.3.52f1"


def test_default_scene_set_includes_organ_route(tmp_path):
    ex = bw_extract.Extractor(bw_extract.parse_args(["--out", str(tmp_path)]))
    idx = BundleIndex(str(tmp_path))
    idx.entries = {f"scenes_scenes_scenes/{n.lower()}.bundle": {"nodes": [f"CAB-{i}"]}
                   for i, n in enumerate(["Shadow_01", "Shadow_04", "Dust_09", "Organ_01", "Dust_06", "Bellway_Shadow"])}
    idx._derive()
    ex.index = idx
    assert ex.scene_list() == ["shadow_01", "shadow_04", "Bellway_Shadow", "Dust_09", "Organ_01"]
    ex.a = bw_extract.parse_args(["--out", str(tmp_path), "--no-organ"])
    assert ex.scene_list() == ["shadow_01", "shadow_04", "Bellway_Shadow"]
    ex.a = bw_extract.parse_args(["--out", str(tmp_path), "--scenes", "Organ_01"])
    assert ex.scene_list() == ["Organ_01"]                               # the scene filter wins
    o = bw_extract.Extractor(bw_extract.parse_args(["--out", str(tmp_path)])).options()
    assert o.spike_hazard_types == {2, 3, 4, 5, 9, 11, 12} and o.damage_hazard_types == {0, 1, 6, 7, 8, 10}


def test_self_check_on_fake_install(fake_install, tmp_path):
    out = str(tmp_path / "sc")
    rc = bw_extract.main(["--silksong", fake_install["install"], "--out", out, "--self-check", "--terrain-layer", "3"])
    assert rc == 0
    txt = open(os.path.join(out, "self_check.txt"), encoding="utf-8").read()
    assert "unity: 2022.3.52f1 (from globalgamemanagers)" in txt
    assert "Shadow_* scenes (1): Shadow_01" in txt
    assert "extra Organ_01: NOT FOUND" in txt
    assert "scene Shadow_01: bundle scenes_scenes_scenes/shadow_01.bundle (node)" in txt
    assert "key classes: TransitionPoint=2" in txt
    assert "TransitionPoint fields: targetScene=yes, entryPoint=yes, respawnMarker=yes" in txt
    assert "gate left1 -> Aqueduct_04/right1" in txt
    assert "enemies 16" in txt
    assert not os.path.exists(os.path.join(out, "pack.json"))          # nothing extracted
    assert bw_extract.main(["--silksong", str(tmp_path / "nowhere"), "--out", out, "--self-check"]) == 2
    assert "LOCATE FAILED" in open(os.path.join(out, "self_check.txt"), encoding="utf-8").read()


def test_out_required_without_self_check():
    assert bw_extract.main(["--silksong", "x"]) == 2
