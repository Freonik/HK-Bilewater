"""Review wave 2 / C: Windows robustness of the extractor (console encodings, odd paths, re-runs, failure isolation,
never writing into the game install, extract.bat sanity). See docs/REVIEW_WAVE2_C.md."""
import hashlib
import io
import json
import logging
import os
import re
import subprocess
import sys



import bw_extract
import validate_pack
from bwx import builder as B
from bwx import log as bwlog
from bwx import pack as P
from bwx import steam

from bwx.scene_model import Comp

from test_bwx_builder import FakeResolver, G, box, mb

HERE = os.path.dirname(os.path.abspath(__file__))
EXTRACTOR = os.path.abspath(os.path.join(HERE, "..", "..", "extractor"))
ODD = "Jiří ✓ 日本 (x86) & co"          # diacritics + characters cp1250/cp852 cannot encode + cmd specials


def _tree_digest(root):
    h = hashlib.sha1()
    for dp, dns, fns in sorted(os.walk(root)):
        dns.sort()
        for f in sorted(fns):
            p = os.path.join(dp, f)
            st = os.stat(p)
            h.update(f"{os.path.relpath(p, root)}|{st.st_size}|{st.st_mtime_ns}".encode("utf-8", "surrogateescape"))
    return h.hexdigest()


def _run(argv):
    return bw_extract.main(argv)


# ------------------------------------------------------------------------------------------------ console encodings
class StrictCp1250:
    """A stdout that cannot be reconfigured and raises on anything cp1250 cannot encode (worst case)."""
    encoding = "cp1250"

    def __init__(self):
        self.buf = io.BytesIO()

    def write(self, s):
        self.buf.write(s.encode("cp1250"))           # strict
        return len(s)

    def flush(self):
        pass


def test_safe_stream_handler_on_unreconfigurable_cp1250_stream():
    st = StrictCp1250()
    h = bwlog.SafeStreamHandler(st)
    h.setFormatter(logging.Formatter("%(message)s"))
    lg = logging.getLogger("bw_test_cp1250")
    lg.handlers[:] = [h]
    lg.propagate = False
    errs = []
    h.handleError = lambda rec: errs.append(rec)
    lg.warning("C:\\Users\\Jiří\\✓ 日本 \udcc5")         # ✓, 日本 and a lone surrogate are not in cp1250
    assert not errs
    out = st.buf.getvalue().decode("cp1250")
    assert "Jiří" in out and "\\u2713" in out


WRAPPER = r"""
import io, sys
sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="cp1250", errors="strict", line_buffering=True)
sys.stderr = io.TextIOWrapper(sys.stderr.buffer, encoding="cp1250", errors="strict", line_buffering=True)
sys.path.insert(0, sys.argv[1])
import bw_extract
sys.exit(bw_extract.main(sys.argv[2:]))
"""


def test_full_run_on_strict_cp1250_console_with_odd_paths(fake_install, tmp_path):
    out = str(tmp_path / ODD / "výstup pack")
    env = dict(os.environ)
    env.pop("PYTHONIOENCODING", None)
    env.update(LANG="C.UTF-8", LC_ALL="C.UTF-8", PYTHONUTF8="0")
    before = _tree_digest(fake_install["install"])
    r = subprocess.run([sys.executable, "-c", WRAPPER, EXTRACTOR, "--silksong", fake_install["install"] + '"',
                        "--out", out, "--terrain-layer", "3", "--no-audio"],
                       capture_output=True, env=env, timeout=300)
    err = r.stderr.decode("cp1250", "replace")
    assert r.returncode == 0, err[-2000:]
    assert "Logging error" not in err and "Traceback" not in err
    assert "\\u2713" in r.stdout.decode("cp1250")             # the ✓ of the path was escaped, not fatal
    assert validate_pack.validate(out).ok
    assert _tree_digest(fake_install["install"]) == before      # nothing written into the install


# ------------------------------------------------------------------------------------------------ arguments / paths
def test_clean_path_arg_strips_cmd_trailing_quote():
    assert bw_extract.clean_path_arg('D:\\Games\\Hollow Knight Silksong"') == "D:\\Games\\Hollow Knight Silksong"
    assert bw_extract.clean_path_arg('  "C:\\x y"  ') == "C:\\x y"
    assert bw_extract.clean_path_arg('"') is None and bw_extract.clean_path_arg(None) is None


def test_bad_scene_names_are_rejected(fake_install, tmp_path):
    for bad in ("..", ".", "a/b", "..\\x", "C:x", "x.", " x", ""):
        assert bw_extract.bad_scene_name(bad), bad
    assert not bw_extract.bad_scene_name("Shadow_01") and not bw_extract.bad_scene_name("Bellway_Shadow")
    out = str(tmp_path / "p")
    keep = os.path.join(out, "keep.txt")
    os.makedirs(out)
    open(keep, "w").close()
    # '..' would have made scenes/.. == the pack folder a deletion target
    assert _run(["--silksong", fake_install["install"], "--out", out, "--scenes", "..,Shadow_01,Shadow_01",
                 "--terrain-layer", "3", "--no-audio"]) == 0
    assert os.path.isfile(keep)
    with open(os.path.join(out, "pack.json"), encoding="utf-8") as fh:
        assert json.load(fh)["scenes"] == ["Shadow_01"]


def test_path_inside():
    assert bw_extract.path_inside("/a/b/c", "/a/b") and bw_extract.path_inside("/a/b", "/a/b/")
    assert not bw_extract.path_inside("/a/bc", "/a/b")


def test_out_inside_install_is_refused(fake_install):
    before = _tree_digest(fake_install["install"])
    out = os.path.join(fake_install["install"], "pack")
    assert _run(["--silksong", fake_install["install"], "--out", out, "--terrain-layer", "3"]) == 2
    assert not os.path.exists(os.path.join(out, "pack.json"))
    assert not os.path.exists(os.path.join(out, ".bw_index.json"))
    # main() created the folder for its log before locate(); remove it so the digest compares the game files only
    import shutil
    shutil.rmtree(out)
    assert _tree_digest(fake_install["install"]) == before


def test_long_path_warning():
    short = "C:\\BW\\pack"
    deep = "C:\\Users\\Jiří\\OneDrive - Firma s.r.o\\Plocha\\" + "x" * 120 + "\\pack"
    assert bw_extract.long_path_warning(short, is_windows=True, long_paths=False) is None
    assert "260" in bw_extract.long_path_warning(deep, is_windows=True, long_paths=False)
    assert bw_extract.long_path_warning(deep, is_windows=True, long_paths=True) is None
    assert bw_extract.long_path_warning(deep, is_windows=False) is None


def test_unwritable_out_is_a_clean_error(tmp_path):
    f = tmp_path / "file"
    f.write_text("x")
    assert _run(["--silksong", "x", "--out", str(f / "sub")]) == 2


# ------------------------------------------------------------------------------------------------ re-runs
def test_rerun_removes_stale_files_and_failed_scene_keeps_old_output(fake_install, tmp_path, monkeypatch):
    out = str(tmp_path / "pack")
    base = ["--silksong", fake_install["install"], "--out", out, "--terrain-layer", "3", "--no-audio"]
    assert _run(base) == 0
    scene = os.path.join(out, "scenes", "Shadow_01")
    stale = os.path.join(scene, "sprites", "stale_0000000000.png")
    with open(stale, "wb") as fh:
        fh.write(b"old")
    os.makedirs(scene + ".part")                         # left over by an interrupted run
    assert _run(base) == 0
    assert not os.path.exists(stale) and not os.path.exists(scene + ".part")
    assert validate_pack.validate(out).ok
    good = open(os.path.join(scene, "level.json"), encoding="utf-8").read()

    def boom(self):
        raise RuntimeError("simulated failure in the middle of the room")
    monkeypatch.setattr(B.LevelBuilder, "build", boom)
    assert _run(base) == 2                                # no scene extracted this time
    assert open(os.path.join(scene, "level.json"), encoding="utf-8").read() == good
    assert not os.path.exists(scene + ".part")
    assert validate_pack.validate(out).ok                 # the earlier pack is untouched


def test_nonfinite_numbers_and_music_failure_do_not_lose_the_pack(fake_install, tmp_path, monkeypatch):
    out = str(tmp_path / "pack")
    real_build = B.LevelBuilder.build

    def nan_build(self):
        lv = real_build(self)
        lv["enemies"][0]["x"] = float("nan")
        lv.setdefault("traps", []).append({"type": "spike_ball", "path": "t", "x": 1.0, "y": 1.0, "rot": 0.0,
                                           "params": {"length": float("inf")}, "links": []})
        return lv

    def music_boom(self):
        raise RuntimeError("simulated music failure")
    monkeypatch.setattr(B.LevelBuilder, "build", nan_build)
    monkeypatch.setattr(bw_extract.Extractor, "finish_music", music_boom)
    assert _run(["--silksong", fake_install["install"], "--out", out, "--terrain-layer", "3"]) == 0
    assert validate_pack.validate(out).ok
    log = open(os.path.join(out, "extract_log.txt"), encoding="utf-8").read()
    assert "NaN/infinite" in log and "music search failed" in log


def test_sanitize_floats():
    import numpy as np
    d = {"a": [1.0, float("nan"), {"b": float("-inf")}], "c": np.float32(2.5), "s": "nan"}
    assert P.sanitize_floats(d) == 2
    assert d == {"a": [1.0, 0.0, {"b": 0.0}], "c": 2.5, "s": "nan"} and type(d["c"]) is float
    json.dumps(d, allow_nan=False)


# ------------------------------------------------------------------------------------------------ FMOD missing
FMOD_BLOCKED = r"""
import sys
sys.modules["pyfmodex"] = None            # 'import pyfmodex' raises ImportError, like a DLL that cannot load
sys.path.insert(0, sys.argv[1])
import bw_extract
sys.exit(bw_extract.main(sys.argv[2:]))
"""


def test_fmod_load_failure_keeps_sprites(fake_install, tmp_path):
    out = str(tmp_path / "pack")
    r = subprocess.run([sys.executable, "-c", FMOD_BLOCKED, EXTRACTOR, "--silksong", fake_install["install"],
                        "--out", out, "--terrain-layer", "3"], capture_output=True, timeout=300)
    assert r.returncode == 0, r.stdout.decode()[-2000:] + r.stderr.decode()[-2000:]
    lv = json.load(open(os.path.join(out, "scenes", "Shadow_01", "level.json"), encoding="utf-8"))
    assert lv["sprites"]                                   # Sprite export still works without FMOD
    assert "FMOD could not be loaded" in open(os.path.join(out, "extract_log.txt"), encoding="utf-8").read()
    sc = str(tmp_path / "sc")
    r = subprocess.run([sys.executable, "-c", FMOD_BLOCKED, EXTRACTOR, "--silksong", fake_install["install"],
                        "--out", sc, "--self-check", "--terrain-layer", "3"], capture_output=True, timeout=300)
    assert r.returncode == 0
    rep = open(os.path.join(sc, "self_check.txt"), encoding="utf-8").read()
    assert "fmod: UNAVAILABLE" in rep
    assert "FAILED" not in rep and "  counters:" in rep      # the scene check (incl. water diagnostics) ran through


# ------------------------------------------------------------------------------------------------ builder isolation
class BadData(Comp):
    """A component whose data access explodes in an unexpected way (not via the loader)."""

    @property
    def data(self):
        raise RuntimeError("corrupt component")


def test_one_bad_collider_gate_enemy_does_not_cost_the_room():
    s = G()
    s.node("f", "floor", pos=(10, 0, 0), layer=8, comps=[box(20, 1), BadData("BoxCollider2D")])
    s.node("w", "wall", pos=(0, 5, 0), layer=8, comps=[box(1, 10)])
    s.node("g1", "left1", pos=(0.5, 2, 0), comps=[box(1, 4, trigger=True),
                                                  mb("TransitionPoint", targetScene="X", entryPoint="right1")])
    bad_gate = mb("TransitionPoint", targetScene="Y", entryPoint="left1", respawnMarker={"m_FileID": 0, "m_PathID": 5})
    s.node("g2", "right1", pos=(19.5, 2, 0), comps=[box(1, 4, trigger=True), bad_gate])
    s.node("e1", "Swamp Muckman", pos=(5, 1, 0), comps=[mb("HealthManager", hp=10)])
    s.node("e2", "Swamp Mosquito", pos=(6, 1, 0), comps=[mb("HealthManager", hp=10)])

    class R(FakeResolver):
        def node_of(self, p, comp):
            if p.get("m_PathID") == 5:
                raise RuntimeError("bad pptr")
            return super().node_of(p, comp)
    real_world = s.g.world

    def world(nid):
        if nid == "e2":
            raise ValueError("bad transform")
        return real_world(nid)
    s.g.world = world
    lv, b, rep = s.build(R())
    assert [g["name"] for g in lv["gates"]] == ["left1"]
    assert [e["type"] for e in lv["enemies"]] == ["Swamp Muckman"]
    assert sum(1 for c in lv["colliders"] if c["role"] == "terrain") == 2
    assert b.stats["colliders"]["failed"] == 1
    msgs = " ".join(m for d in rep.warnings.values() for m, _n in d.values())
    assert "collider" in msgs and "gate" in msgs and "enemy" in msgs


def test_bounds_take_in_enemies_and_respawns_without_tilemap():
    s = G()
    s.node("f", "floor", pos=(15, 0, 0), layer=8, comps=[box(30, 1)])
    s.node("e1", "Swamp Muckman", pos=(45, 3, 0), comps=[mb("HealthManager", hp=10)])
    s.node("e2", "Swamp Muckman (1)", pos=(10, 30, 0), comps=[mb("HealthManager", hp=10)])
    lv, b, rep = s.build()
    assert b.stats["bounds"] == "terrain"
    assert lv["width"] >= 45 - 0 and lv["height"] >= 30
    for e in lv["enemies"]:
        assert 0 <= e["x"] <= lv["width"] and 0 <= e["y"] <= lv["height"]


# ------------------------------------------------------------------------------------------------ validator: traps
def test_validator_checks_trap_types(tmp_path):
    import make_test_pack
    out = str(tmp_path / "tp")
    make_test_pack.main(["--out", out])
    assert validate_pack.validate(out).ok
    lp = os.path.join(out, "scenes", "Shadow_01", "level.json")
    lv = json.load(open(lp, encoding="utf-8"))
    lv["traps"] = [{"type": "spike_ball", "path": "a", "x": 1, "y": 1, "rot": 0, "params": {"length": True},
                    "links": []},
                   {"type": "laser", "x": 1, "y": 1}]
    P.dump_json(lp, lv)
    res = validate_pack.validate(out)
    assert any("traps[0]" in e and "params" in e for e in res.errors)
    assert any("unknown trap type 'laser'" in w for w in res.warnings)


# ------------------------------------------------------------------------------------------------ steam detection
def test_find_data_dir_accepts_the_exe_and_auto_detect_survives_bad_vdf(tmp_path, monkeypatch):
    d = tmp_path / "inst"
    (d / "Hollow Knight Silksong_Data").mkdir(parents=True)
    (d / "Hollow Knight Silksong_Data" / "globalgamemanagers").write_bytes(b"6000.0.50f1")
    (d / "Hollow Knight Silksong.exe").write_bytes(b"MZ")
    assert steam.find_data_dir(str(d / "Hollow Knight Silksong.exe")).endswith("Hollow Knight Silksong_Data")
    # a Steam root with a truncated/garbage libraryfolders.vdf and appmanifest, then a good library
    bad = tmp_path / "steam_bad"
    (bad / "steamapps").mkdir(parents=True)
    (bad / "steamapps" / "libraryfolders.vdf").write_bytes(b'"libraryfolders" { "0" { "path" "\xff\xfe{{{')
    (bad / "steamapps" / f"appmanifest_{steam.APP_ID}.acf").write_text('"AppState" { "installdir" { } }')
    good = tmp_path / "steam_good"
    game = good / "steamapps" / "common" / "Hollow Knight Silksong" / "Hollow Knight Silksong_Data"
    game.mkdir(parents=True)
    (game / "globalgamemanagers").write_bytes(b"x")
    monkeypatch.setattr(steam, "_registry_steam_paths", lambda: [str(bad), "\0bad"])
    monkeypatch.setattr(steam, "default_steam_roots", lambda: [str(good)])
    assert steam.auto_detect() == str(good / "steamapps" / "common" / "Hollow Knight Silksong")


# ------------------------------------------------------------------------------------------------ extract.bat
def test_extract_bat_is_ascii_crlf_and_consistent():
    raw = open(os.path.join(EXTRACTOR, "extract.bat"), "rb").read()
    raw.decode("ascii")                                    # cmd.exe reads .bat files in the OEM code page
    assert b"\n" not in raw.replace(b"\r\n", b"")          # CRLF only (LF-only breaks goto/labels in cmd.exe)
    text = raw.decode("ascii")
    labels = set(re.findall(r"(?im)^:(\w+)", text))
    for target in re.findall(r"(?i)goto :?(\w+)", text):
        assert target.lower() == "eof" or target in labels, target
    # parentheses that are not escaped and not inside quotes must balance (blocks)
    depth = 0
    for line in text.splitlines():
        if line.lstrip().lower().startswith("rem "):
            continue
        q = False
        prev = ""
        for ch in line:
            if ch == '"':
                q = not q
            elif not q and prev != "^":
                if ch == "(":
                    depth += 1
                elif ch == ")":
                    depth -= 1
            prev = ch
        assert depth >= 0, line
    assert depth == 0
    assert "%~dp0pack" in text and "--out" in text
    assert "PYTHONIOENCODING" in text                     # console-safe output
    assert "pushd" in text.lower()                         # UNC-safe


# ------------------------------------------------------------------------------------------------ small helpers
def test_sound_keys_avoid_windows_device_names():
    from bwx.audio import sanitize_key
    assert sanitize_key("CON") == "con_" and sanitize_key("Aux") == "aux_" and sanitize_key("com1") == "com1_"
    assert sanitize_key("console") == "console"


def test_replace_retry_survives_a_transient_lock(tmp_path, monkeypatch):
    src, dst = tmp_path / "a.tmp", tmp_path / "a"
    src.write_text("x")
    real, calls = os.replace, []

    def flaky(a, b):
        calls.append(1)
        if len(calls) < 3:
            raise PermissionError("sharing violation")
        return real(a, b)
    monkeypatch.setattr(os, "replace", flaky)
    P.replace_retry(str(src), str(dst), delay=0.001)
    assert dst.read_text() == "x" and len(calls) == 3


def test_self_check_writes_report_when_locate_crashes(tmp_path, monkeypatch):
    def crash(self):
        raise OSError("bundle folder unreadable")
    monkeypatch.setattr(bw_extract.Extractor, "locate", crash)
    out = str(tmp_path / "sc")
    assert _run(["--out", out, "--self-check"]) == 2
    assert "LOCATE FAILED: OSError" in open(os.path.join(out, "self_check.txt"), encoding="utf-8").read()


def test_validate_pack_cli_on_cp1250_console(tmp_path):
    import make_test_pack
    out = str(tmp_path / ODD)
    make_test_pack.main(["--out", out])
    code = ("import io,sys; sys.stdout=io.TextIOWrapper(sys.stdout.buffer,encoding='cp1250',errors='strict');"
            "sys.path.insert(0, sys.argv[1]); import validate_pack; sys.exit(validate_pack.main([sys.argv[2]]))")
    r = subprocess.run([sys.executable, "-c", code, EXTRACTOR, out], capture_output=True, timeout=120)
    assert r.returncode == 0, r.stderr.decode("utf-8", "replace")
    assert b"OK:" in r.stdout
