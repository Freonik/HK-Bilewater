"""Build a fake "Silksong install" from a PUBLIC Unity WebGL 2D platformer build (dpami507/GMD200_Platformer_DA,
fetched by the research agent into /home/claude/ext/dl/web) so bw_extract.py runs end to end on real Unity files:

  <root>/Hollow Knight Silksong/Hollow Knight Silksong_Data/
      globalgamemanagers                      (real, carries the engine version string)
      Managed/{mscorlib,UnityEngine.CoreModule,Assembly-CSharp}.dll   (stand-ins compiled with mcs)
      StreamingAssets/aa/StandaloneWindows64/
          scenes_scenes_scenes/shadow_01.bundle   level3 renamed BuildPlayer-Shadow_01, engine version "0.0.0"
          shared_assets_all.bundle                every other file (PPtrs cross bundles -> lazy CAB loading)

Patches (to exercise the MonoBehaviour path, which in this IL2CPP build has no typetrees):
  * MonoScript CaveExitScript -> TransitionPoint, data rewritten with the stand-in layout; GameObjects renamed
    left1/right1; right1.respawnMarker -> a HazardRespawnMarker
  * MonoScript Checkpoint -> HazardRespawnMarker (respawnFacingRight = 1)
  * MonoScript Fish -> HealthManager (enemies; data left unreadable on purpose)
"""
import os
import shutil
import subprocess

WEB_DATA = "/home/claude/ext/dl/web/r/Build/GMD200_Platformer_DA.data"
MSCORLIB = "/usr/lib/mono/4.5/mscorlib.dll"

UE_CS = """namespace UnityEngine {
  public class Object {}
  public class Component : Object {}
  public class Behaviour : Component {}
  public class MonoBehaviour : Behaviour {}
  public class ScriptableObject : Object {}
  public struct Vector2 { public float x; public float y; }
  public class SerializeField : System.Attribute {}
}
"""
GAME_CS = """using UnityEngine;
public class HazardRespawnMarker : MonoBehaviour { public bool respawnFacingRight; }
public class TransitionPoint : MonoBehaviour {
  public bool isADoor; public bool dontWalkOutOfDoor; public float entryDelay;
  public bool alwaysEnterRight; public bool alwaysEnterLeft; public bool hardLandOnExit;
  public string targetScene; public string entryPoint; public Vector2 entryOffset;
  public bool nonHazardGate; public HazardRespawnMarker respawnMarker;
}
public class DamageHero : MonoBehaviour { public int damageDealt; public int hazardType; }
"""


def available():
    return os.path.isfile(WEB_DATA) and shutil.which("mcs") is not None and os.path.isfile(MSCORLIB)


def compile_standins(managed):
    os.makedirs(managed, exist_ok=True)
    src = os.path.join(managed, "_src")
    os.makedirs(src, exist_ok=True)
    with open(os.path.join(src, "ue.cs"), "w") as fh:
        fh.write(UE_CS)
    with open(os.path.join(src, "game.cs"), "w") as fh:
        fh.write(GAME_CS)
    ue = os.path.join(managed, "UnityEngine.CoreModule.dll")
    subprocess.run(["mcs", "-nologo", "-target:library", "-out:" + ue, os.path.join(src, "ue.cs")], check=True,
                   stdout=subprocess.DEVNULL)
    subprocess.run(["mcs", "-nologo", "-target:library", "-r:" + ue, "-out:" + os.path.join(managed, "Assembly-CSharp.dll"),
                    os.path.join(src, "game.cs")], check=True, stdout=subprocess.DEVNULL)
    shutil.copy(MSCORLIB, os.path.join(managed, "mscorlib.dll"))
    shutil.rmtree(src)


def build(root):
    import UnityPy
    from UnityPy.helpers.Tpk import get_typetree_node
    from UnityPy.enums import ClassIDType
    import sys
    sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "extractor"))
    from bwx.ttgen import make_generator_class

    install = os.path.join(root, "Hollow Knight Silksong")
    data = os.path.join(install, "Hollow Knight Silksong_Data")
    bdir = os.path.join(data, "StreamingAssets", "aa", "StandaloneWindows64")
    os.makedirs(os.path.join(bdir, "scenes_scenes_scenes"), exist_ok=True)
    managed = os.path.join(data, "Managed")
    compile_standins(managed)

    old = UnityPy.config.FALLBACK_UNITY_VERSION
    UnityPy.config.FALLBACK_UNITY_VERSION = "2022.3.52f1"
    try:
        env = UnityPy.load(WEB_DATA)
        web = list(env.files.values())[0]
        b = web.files["data.unity3d"]
        gm = b.files["globalgamemanagers.assets"]
        scene = b.files["level3"]
        gen = make_generator_class()("2022.3.52f1")   # header-fixed: writes Unity's real layout
        for f in ("mscorlib.dll", "UnityEngine.CoreModule.dll", "Assembly-CSharp.dll"):
            with open(os.path.join(managed, f), "rb") as fh:
                gen.load_dll(fh.read())
        tp_node = gen.get_nodes_up("Assembly-CSharp", "TransitionPoint")
        hrm_node = gen.get_nodes_up("Assembly-CSharp", "HazardRespawnMarker")

        renamed = {"CaveExitScript": "TransitionPoint", "Checkpoint": "HazardRespawnMarker", "Fish": "HealthManager"}
        script_ids = {}
        for o in gm.objects.values():
            if o.type.name == "MonoScript":
                d = o.parse_as_dict()
                if d["m_ClassName"] in renamed:
                    script_ids[o.path_id] = renamed[d["m_ClassName"]]
                    d["m_ClassName"] = renamed[d["m_ClassName"]]
                    o.save_typetree(d)
        mb_base = get_typetree_node(ClassIDType.MonoBehaviour, scene.version)
        gates, markers = [], []
        for o in list(scene.objects.values()):
            if o.type.name != "MonoBehaviour":
                continue
            head = o.parse_as_dict(mb_base, check_read=False)
            pid = head["m_Script"]["m_PathID"]
            cls = script_ids.get(pid) if head["m_Script"]["m_FileID"] != 0 else None
            if cls == "TransitionPoint":
                gates.append((o, head))
            elif cls == "HazardRespawnMarker":
                markers.append((o, head))
        markers.sort(key=lambda t: t[0].path_id)
        for o, head in markers:
            tree = dict(head)
            tree["respawnFacingRight"] = True
            o.save_typetree(tree, nodes=hrm_node)
        gates.sort(key=lambda t: t[0].path_id)
        info = []
        for i, (o, head) in enumerate(gates):
            go = scene.objects[head["m_GameObject"]["m_PathID"]]
            gd = go.parse_as_dict()
            name = "left1" if i == 0 else "right1"
            gd["m_Name"] = name
            go.save_typetree(gd)
            tree = dict(head)
            tree.update({"isADoor": False, "dontWalkOutOfDoor": False, "entryDelay": 0.0, "alwaysEnterRight": False,
                         "alwaysEnterLeft": False, "hardLandOnExit": False,
                         "targetScene": "Aqueduct_04" if i == 0 else "Shadow_02",
                         "entryPoint": "right1" if i == 0 else "left1", "entryOffset": {"x": 0.0, "y": 0.0},
                         "nonHazardGate": False,
                         "respawnMarker": {"m_FileID": 0, "m_PathID": markers[0][0].path_id if (i == 1 and markers) else 0}})
            o.save_typetree(tree, nodes=tp_node)
            info.append((name, tree["targetScene"], tree["respawnMarker"]["m_PathID"]))

        with open(os.path.join(data, "globalgamemanagers"), "wb") as fh:
            fh.write(b.files["globalgamemanagers"].save())

        all_files = dict(b.files)
        orig_engine = b.version_engine
        try:
            b.version_engine = "0.0.0"                     # like Silksong: stripped engine version
            b.files = {"BuildPlayer-Shadow_01": scene}
            with open(os.path.join(bdir, "scenes_scenes_scenes", "shadow_01.bundle"), "wb") as fh:
                fh.write(b.save(packer="lz4"))
            rest = {k: v for k, v in all_files.items() if k != "level3"}
            for k in ("sharedassets0.resource", "sharedassets1.resource"):
                if k in web.files:
                    rest[k] = web.files[k]
            b.files = rest
            with open(os.path.join(bdir, "shared_assets_all.bundle"), "wb") as fh:
                fh.write(b.save(packer="lz4"))
        finally:
            b.files = all_files
            b.version_engine = orig_engine
    finally:
        UnityPy.config.FALLBACK_UNITY_VERSION = old
    return {"install": install, "data": data, "bundles": bdir, "gates": info, "markers": [m[0].path_id for m in markers]}
