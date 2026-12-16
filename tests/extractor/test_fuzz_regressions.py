"""Regression tests for the 14 bugs of docs/FUZZ.md (validator side + cross-checks with the C# rules).

- every saved fuzz repro (tests/fuzz/cases/NN-*) is replayed through the FuzzRunner (PackLoader / WorldPlan /
  MapLayout / MapArt / WavParser, compiled from mod/src) and validate_pack.py, with the fuzz harness' own
  classification: no case may produce a failure any more;
- the scene-name / path rule of the validator (bwx/pack.py is_safe_name / is_safe_rel_path) is compared with the
  C# rule (mod/src/Pack/PackPaths.cs, compiled with mcs) on 200+ names and paths, and against a fixed table;
- the validator's WAV check (validate_pack.wav_check) is compared with WavParser.Parse on ~600 seeded WAV inputs;
- targeted validator tests for bugs 3-9.
The C# parts are skipped when mcs / mono are not installed.
"""
import glob
import json
import os
import random
import shutil
import struct
import subprocess
import tarfile

import pytest

import make_test_pack
import validate_pack
from bwx import pack as P
from conftest import REPO

SRC = os.path.join(REPO, "mod", "src")
FUZZ = os.path.join(REPO, "tests", "fuzz")
CASES = sorted(glob.glob(os.path.join(FUZZ, "cases", "[0-9][0-9]-*")))
REFS = os.environ.get("REFS", "/home/claude/refs")
MONO_API = os.environ.get("MONO_API", "/usr/lib/mono/4.7.2-api")


def _have_mono():
    return shutil.which("mcs") and shutil.which("mono") and os.path.isdir(MONO_API)


needs_mono = pytest.mark.skipif(not _have_mono(), reason="mono mcs not available")


def _mcs(out, sources, refs=()):
    cmd = ["mcs", "-target:exe", "-nostdlib", "-noconfig", "-nowarn:219,168", "-out:" + out,
           f"-r:{MONO_API}/mscorlib.dll", f"-r:{MONO_API}/System.dll", f"-r:{MONO_API}/System.Core.dll",
           f"-r:{MONO_API}/Facades/netstandard.dll"] + [f"-r:{r}" for r in refs] + list(sources)
    subprocess.run(cmd, check=True, capture_output=True, text=True)


# ------------------------------------------------------------------------------------------- C# rule probe
PROBE_CS = r"""
using System; using System.IO; using System.Text; using Bilewater.Pack; using Bilewater.World;
public static class RuleProbe {
  static string Dec(string hex) { var sb = new StringBuilder(); for (int i = 0; i + 4 <= hex.Length; i += 4) sb.Append((char)Convert.ToInt32(hex.Substring(i, 4), 16)); return sb.ToString(); }
  public static int Main() {
    Console.OutputEncoding = new UTF8Encoding(false);
    string line;
    while ((line = Console.ReadLine()) != null) {
      string arg = line.Substring(2);
      if (line[0] == 'N') Console.WriteLine(PackPaths.IsSafeName(Dec(arg)) ? "1" : "0");
      else if (line[0] == 'P') Console.WriteLine(PackPaths.IsSafeRelativePath(Dec(arg)) ? "1" : "0");
      else if (line[0] == 'W') { string err; WavData d = WavParser.Parse(File.ReadAllBytes(arg), out err);
        Console.WriteLine(d != null ? "OK " + d.Channels + " " + d.SampleRate + " " + d.Frames : "ERR " + err); }
    }
    return 0;
  }
}
"""


@pytest.fixture(scope="module")
def probe(tmp_path_factory):
    if not _have_mono():
        pytest.skip("mono mcs not available")
    d = tmp_path_factory.mktemp("probe")
    cs = d / "RuleProbe.cs"
    cs.write_text(PROBE_CS)
    exe = str(d / "RuleProbe.exe")
    _mcs(exe, [os.path.join(SRC, "Pack", "PackPaths.cs"), os.path.join(SRC, "World", "WavParser.cs"), str(cs)])

    def run(lines):
        out = subprocess.run(["mono", exe], input="\n".join(lines) + "\n", capture_output=True, text=True,
                             encoding="utf-8", check=True).stdout.splitlines()
        assert len(out) == len(lines)
        return out
    return run


def _hex(s):
    b = s.encode("utf-16-le", "surrogatepass")
    return "".join(f"{b[i + 1]:02x}{b[i]:02x}" for i in range(0, len(b), 2))


# ------------------------------------------------------------------------------------------- name / path rule
# Fixed table (bug 5 / bug 12): (name, expected). Mirrors the comment table in PackPaths.cs / bwx/pack.py.
NAME_TABLE = [
    ("Shadow_01", True), ("Shadow_18", True), ("Organ_01", True), ("Room_3_71", True), ("a", True), (".hidden", True),
    ("a.b.c", True), ("Swamp Mosquito", True), ("com10", True), ("lpt", True), ("co", True), ("console", True),
    ("NULL", True), ("auxiliary", True), ("x$", True), ("caf\u00e9", True), ("\u5f71_01", True), ("a\u200bb", True),
    ("emoji\U0001F600", True), ("Shadow_01-copy (2)", True), ("~tilde", True), ("a'b", True), ("a;b,c=d", True),
    ("", False), (None, False), (5, False), ("..", False), ("../evil", False), ("x..y", False), ("a/b", False),
    ("a\\b", False), ("C:x", False), ("a:b", False), (" lead", False), ("trail ", False), ("trail.", False),
    ("Shadow_01.", False), (".", False), ("\tTab", False), ("a\x00b", False), ("a\x1fb", False), ("a\x7fb", False),
    ('q|uote"<>*?', False), ("a<b", False), ("a>b", False), ("a|b", False), ("a*b", False), ("a?b", False),
    ('a"b', False), ("con", False), ("CON", False), ("Con.txt", False), ("con .txt", False), ("nul", False),
    ("NUL.wav", False), ("aux", False), ("prn", False), ("com1", False), ("COM9.png", False), ("com0", False),
    ("lpt1", False), ("LPT9", False), ("lpt\u00b9", False), ("COM\u00b3.x", False), ("conin$", False),
    ("CONOUT$.log", False), ("\u00a0nbsp", False), ("nbsp\u00a0", False), ("\u3000ideo", False), ("bom\ufeff", False),
    ("\u2028ls", False), ("x\u2009", False),
]


def test_name_rule_table():
    for name, ok in NAME_TABLE:
        assert P.is_safe_name(name) is ok, name


def _names():
    """200+ names: the table plus systematic variants around every rule."""
    names = [n for n, _ in NAME_TABLE if isinstance(n, str)]
    specials = sorted(P._BAD_CHARS) + [chr(c) for c in range(0, 33)] + ["\x7f", "\x85", "\xa0", "\u1680", "\u180e",
                                                                       "\u2000", "\u200a", "\u200b", "\u2028",
                                                                       "\u202f", "\u205f", "\u3000", "\ufeff", ".",
                                                                       "$", "\u00b9", "\u0131", "\u017f", "\u00df"]
    for c in specials:
        names += [c, "a" + c, c + "a", "a" + c + "b", "con" + c, c + "con"]
    for r in sorted(P._RESERVED):
        names += [r, r.lower(), r.title(), r + ".txt", r + " .txt", r + "  ", r + "x", "x" + r, r + "..a", r + ".a.b"]
    rng = random.Random(42)
    alphabet = "aZ09_-. :/\\|\"<>*?\x00\x01\x1f\x7f\u00a0\u00df\u0131\u017f$\u00b9"
    for _ in range(150):
        names.append("".join(rng.choice(alphabet) for _ in range(rng.randint(1, 7))))
    return names


def _paths():
    paths = ["sprites/rock.png", "rock.png", "a/b/c.png", "audio/area.wav", "sfx\\hit.wav", "a\\b/c.png",
             "/etc/hostname", "\\x.png", "C:\\x.png", "C:x.png", "\\\\srv\\share\\x.png", "//srv/share/x", "a//b.png",
             "a/./b.png", "./a.png", "a/../b.png", "../outside.wav", "..\\outside.wav", "a/", "a\\", "/", "",
             "sprites/con.png", "sprites/x.png.", "sprites /x.png", "nul\x00.png", "sp rites/x y.png",
             "sprites/\u5f71.png", "a/b\x7f.png", "x:/y.png", "~/x.png", "a/.hidden.png", "a/..b.png", "a/b../c.png"]
    rng = random.Random(7)
    parts = ["a", "b.png", "..", ".", "", "con", "x y", "c:", "q?", " s", "t."]
    for _ in range(60):
        segs = [rng.choice(parts) for _ in range(rng.randint(1, 4))]
        paths.append(rng.choice(["/", "\\"]).join(segs))
    return paths


@needs_mono
def test_safe_name_rule_matches_csharp(probe):
    names = _names()
    assert len(names) >= 200
    got = probe(["N " + _hex(n) for n in names])
    for n, g in zip(names, got):
        assert (g == "1") == P.is_safe_name(n), f"rule mismatch for {n!r}: C# {g}, Python {P.is_safe_name(n)}"
    # table expectations hold in C# too
    tab = [n for n, _ in NAME_TABLE if isinstance(n, str)]
    for (n, ok), g in zip([t for t in NAME_TABLE if isinstance(t[0], str)], probe(["N " + _hex(n) for n in tab])):
        assert (g == "1") == ok, n


@needs_mono
def test_safe_path_rule_matches_csharp(probe):
    paths = _paths()
    got = probe(["P " + _hex(p) for p in paths])
    for p, g in zip(paths, got):
        assert (g == "1") == P.is_safe_rel_path(p), f"path rule mismatch for {p!r}"
    assert P.is_safe_rel_path("sprites/rock.png") and P.is_safe_rel_path("sfx\\hit.wav")
    for bad in ("/etc/hostname", "../outside.wav", "C:\\x.png", "\\\\srv\\share\\x.png", "a//b.png", "nul\x00.png"):
        assert not P.is_safe_rel_path(bad), bad


def test_resolve_inside(tmp_path):
    root = str(tmp_path / "pack")
    os.makedirs(os.path.join(root, "scenes", "A"))
    assert P.resolve_inside(root, os.path.join(root, "scenes", "A"), "sprites/x.png") == \
        os.path.join(root, "scenes", "A", "sprites", "x.png")
    assert P.resolve_inside(root, root, "../x.wav") is None
    assert P.resolve_inside(root, root, "/etc/hostname") is None
    assert P.resolve_inside(root + "/scenes", root, "audio/x.wav") is None     # outside the given root


# ------------------------------------------------------------------------------------------- WAV rule (bug 7 / 10)
def _wav(ch=1, rate=22050, bits=16, tag=1, frames=10, ext=False, junk=False, fmt_size=None, data_size=None,
         with_data=True, rng=None):
    rng = rng or random.Random(0)
    body = b""
    if junk:
        n = rng.randint(0, 9)
        body += b"LIST" + struct.pack("<I", n) + bytes(n) + (b"\0" if n & 1 else b"")
    fmt = struct.pack("<HHIIHH", 0xFFFE if ext else tag, ch, rate & 0xFFFFFFFF, rate * ch * bits // 8 & 0xFFFFFFFF,
                      ch * bits // 8 & 0xFFFF, bits)
    if ext:
        fmt += struct.pack("<HHI", 22, bits, 0) + struct.pack("<H", tag) + bytes(14)
    body += b"fmt " + struct.pack("<I", len(fmt) if fmt_size is None else fmt_size) + fmt
    if with_data:
        smp = bytes(rng.randrange(256) for _ in range(frames * ch * 2))
        body += b"data" + struct.pack("<I", len(smp) if data_size is None else data_size) + smp
    return b"RIFF" + struct.pack("<I", 4 + len(body)) + b"WAVE" + body


def _wav_corpus():
    rng = random.Random(1234)
    out = [_wav(), _wav(ch=2, ext=True, junk=True, rng=rng), _wav(data_size=0xFFFFFFFF), _wav(data_size=0x80000000),
           _wav(data_size=1000), _wav(rate=0), _wav(rate=999), _wav(rate=384001), _wav(rate=-5), _wav(fmt_size=14),
           _wav(fmt_size=0), _wav(fmt_size=15), _wav(with_data=False), _wav(bits=24), _wav(tag=3), _wav(ch=0),
           _wav(ch=9), _wav(ch=8), _wav(ext=True, fmt_size=20), _wav(frames=0), b"", b"RIFF", b"RIFF\0\0\0\0WAVE",
           _wav(fmt_size=0xFFFFFFF0)]
    for _ in range(600):
        b = bytearray(_wav(ch=rng.randint(1, 2), rate=rng.choice([8000, 22050, 44100]), frames=rng.randint(1, 40),
                           ext=rng.random() < 0.25, junk=rng.random() < 0.3, rng=rng))
        op = rng.randrange(6)
        if op == 0:
            b = b[:rng.randrange(len(b))]
        elif op == 1:
            for _ in range(rng.randint(1, 8)):
                b[rng.randrange(len(b))] = rng.randrange(256)
        elif op == 2:
            o = rng.choice([4, 16, b.find(b"data") + 4])
            b[o:o + 4] = struct.pack("<I", rng.choice([0, 1, 0x7FFFFFFF, 0x80000000, 0xFFFFFFFF, 0xFFFFFFFE,
                                                       rng.randrange(1 << 32)]))
        elif op == 3:
            fo = b.find(b"fmt ")
            b[fo + 8 + 2 * rng.randrange(2):fo + 10 + 2 * rng.randrange(1)] = struct.pack("<h", rng.randint(-5, 30000))
            b[fo + 12:fo + 16] = struct.pack("<i", rng.randint(-1000, 500000))
        elif op == 4:
            b += bytes(rng.randrange(256) for _ in range(rng.randint(1, 20)))
        out.append(bytes(b))
    return out


@needs_mono
def test_wav_check_mirrors_wavparser(probe, tmp_path):
    corpus = _wav_corpus()
    files = []
    for i, b in enumerate(corpus):
        p = tmp_path / f"w{i}.wav"
        p.write_bytes(b)
        files.append(str(p))
    got = probe(["W " + f for f in files])
    accepted = 0
    for b, g in zip(corpus, got):
        err, info = validate_pack.wav_check(b)
        if g.startswith("OK"):
            accepted += 1
            assert err is None, (g, err)
            assert g == f"OK {info['channels']} {info['rate']} {info['frames']}"
        else:
            assert err is not None and g == "ERR " + err, (g, err)
    assert accepted > 50


def test_wav_check_cases():
    assert validate_pack.wav_check(_wav(data_size=0xFFFFFFFF))[0] is None             # bug 10: streamed WAV
    assert validate_pack.wav_check(_wav(data_size=0x80000000))[0] is None
    assert validate_pack.wav_check(_wav(rate=0))[0] == "bad sample rate 0"             # bug 7 (case 14)
    assert validate_pack.wav_check(_wav(fmt_size=14))[0] == "fmt chunk too short"      # case 16
    assert validate_pack.wav_check(_wav(with_data=False))[0] == "no data chunk"        # case 17
    assert validate_pack.wav_check(_wav()[:30])[0] == "fmt chunk too short"            # case 18 (was a crash)
    # a fmt chunk behind a chunk larger than 4096 bytes (the old check only read 4 KiB)
    big = _wav()
    big = big[:12] + b"JUNK" + struct.pack("<I", 6000) + bytes(6000) + big[12:]
    assert validate_pack.wav_check(big)[0] is None


# ------------------------------------------------------------------------------------------- validator, bugs 3-9
@pytest.fixture(scope="module")
def base_pack(tmp_path_factory):
    out = str(tmp_path_factory.mktemp("base") / "pack")
    make_test_pack.make(out)
    assert validate_pack.validate(out).ok
    return out


@pytest.fixture()
def pack(base_pack, tmp_path):
    dst = str(tmp_path / "pack")
    shutil.copytree(base_pack, dst)
    return dst


def _edit(path, fn):
    with open(path, encoding="utf-8") as fh:
        d = json.load(fh)
    d = fn(d) or d
    with open(path, "w", encoding="utf-8") as fh:
        json.dump(d, fh)


def _level(pack, scene="Shadow_01"):
    return os.path.join(pack, "scenes", scene, "level.json")


def _strict_ok(pack):
    res = validate_pack.validate(pack)
    return not res.errors and not res.warnings, res


def test_null_pack_json_rejected(pack):                                           # bug 4, case 13
    with open(os.path.join(pack, "pack.json"), "w") as fh:
        fh.write("null")
    ok, res = _strict_ok(pack)
    assert not ok and any("expected an object" in e for e in res.errors)


def test_null_level_json_rejected(pack):                                          # bug 4, case 28
    with open(_level(pack, "Shadow_02"), "w") as fh:
        fh.write("null")
    ok, res = _strict_ok(pack)
    assert not ok and any("Shadow_02" in e and "expected an object" in e for e in res.errors)


@pytest.mark.parametrize("bad", ["", "x..y", "C:x", " lead", "trail ", "a\x01b", "con", "Shadow_01.", 'q|uote"<>*?'])
def test_unsafe_scene_names_rejected(pack, bad):                                   # bug 5 / 12, cases 7, 11, 12
    _edit(os.path.join(pack, "pack.json"), lambda m: m["scenes"].append(bad))
    ok, res = _strict_ok(pack)
    assert not ok and any("not a portable folder name" in e for e in res.errors)


@pytest.mark.parametrize("field,value", [("height", 1e39), ("width", -1e39), ("height", 2 ** 130)])
def test_float_range(pack, field, value):                                         # bug 6, case 22
    _edit(_level(pack, "Shadow_02"), lambda lv: lv.update({field: value}))
    ok, res = _strict_ok(pack)
    assert not ok and any(f"field '{field}'" in e for e in res.errors)
    assert P.type_ok(3.4e38, "float") and not P.type_ok(3.5e38, "float") and not P.type_ok(10 ** 400, "float")


def test_point_beyond_float_range(pack):
    _edit(_level(pack), lambda lv: lv["colliders"][0]["points"].__setitem__(0, [1e39, 0.0]))
    assert not _strict_ok(pack)[0]


@pytest.mark.parametrize("make,needle", [
    (lambda: _wav(with_data=False), "no data chunk"),                              # case 17
    (lambda: _wav(rate=0), "bad sample rate 0"),                                   # case 14
    (lambda: _wav(fmt_size=14), "fmt chunk too short"),                            # case 16
    (lambda: _wav()[:30], "fmt chunk too short"),                                  # case 18 (crash before)
    (lambda: _wav(ch=3), "mono/stereo"),
    (lambda: _wav(bits=24), "16-bit"),
])
def test_music_wav_checked_like_wavparser(pack, make, needle):                    # bug 7
    with open(os.path.join(pack, "audio", "area.wav"), "wb") as fh:
        fh.write(make())
    ok, res = _strict_ok(pack)
    assert not ok and any("music['area']" in e and needle in e for e in res.errors), res.errors


def test_streamed_music_wav_accepted(pack):                                       # bug 10 / case 4
    with open(os.path.join(pack, "audio", "area.wav"), "wb") as fh:
        fh.write(_wav(data_size=0xFFFFFFFF, frames=200))
    assert _strict_ok(pack)[0]


@pytest.mark.parametrize("rel", ["../outside.wav", "/etc/hostname", "audio/../../outside.wav", "C:\\x.wav"])
def test_music_must_stay_inside_pack(pack, rel):                                  # bug 3, case 9
    with open(os.path.join(os.path.dirname(pack), "outside.wav"), "wb") as fh:
        fh.write(_wav())
    _edit(os.path.join(pack, "pack.json"), lambda m: m["music"].update(boss=rel))
    ok, res = _strict_ok(pack)
    assert not ok and any("music['boss']" in e and "inside the pack" in e for e in res.errors)


def test_level_music_must_stay_inside_pack(pack):
    with open(os.path.join(os.path.dirname(pack), "outside.wav"), "wb") as fh:
        fh.write(_wav())
    _edit(_level(pack), lambda lv: lv.update(music="../../../outside.wav"))
    ok, res = _strict_ok(pack)
    assert not ok and any("music" in e and "inside the pack" in e for e in res.errors)


@pytest.mark.parametrize("png", ["/etc/hostname", "../../../outside.png", "nul\x00.png", "sprites/a|b.png",
                                 "sprites/con.png", "C:\\x.png"])
def test_sprite_paths(pack, png):                                                 # bug 2 / 3, cases 10, 15
    _edit(_level(pack), lambda lv: lv["sprites"][0].update(png=png))
    ok, res = _strict_ok(pack)
    assert not ok and any("portable relative path" in e for e in res.errors)


def test_truncated_png_no_crash(pack):                                     # bug 8, case 8
    lv = json.load(open(_level(pack)))
    p = os.path.join(pack, "scenes", "Shadow_01", lv["sprites"][0]["png"])
    with open(p, "rb") as fh:
        head = fh.read(20)
    with open(p, "wb") as fh:
        fh.write(head)
    ok, res = _strict_ok(pack)
    assert not ok and any("is not a PNG" in e for e in res.errors)


@pytest.mark.parametrize("content", ['"x"', "[]", "5", "true"])
def test_non_object_level_no_crash(pack, content):                                # bug 8, case 19
    with open(_level(pack, "Shadow_02"), "w") as fh:
        fh.write(content)
    ok, res = _strict_ok(pack)
    assert not ok and any("expected an object" in e for e in res.errors)


@pytest.mark.parametrize("field,value", [("name", ["left1"]), ("targetScene", {"a": 1}), ("entryPoint", ["left1"]),
                                         ("name", {"a": 1}), ("targetScene", ["Shadow_02"]), ("name", 5),
                                         ("entryPoint", {"x": None}), ("name", "")])
def test_gate_wrong_types_no_crash(pack, field, value):                           # bug 8, cases 6, 20, 21
    _edit(_level(pack), lambda lv: lv["gates"][0].update({field: value}))
    ok, res = _strict_ok(pack)
    assert not ok and res.errors


@pytest.mark.parametrize("where", ["enemy", "boss"])
def test_empty_enemy_type_rejected(pack, where):                                  # bug 9, cases 26, 27
    if where == "enemy":
        _edit(_level(pack, "Shadow_02"), lambda lv: lv["enemies"][0].update(type=""))
    else:
        _edit(_level(pack, "Shadow_18"), lambda lv: lv["boss"].update(type=""))
    ok, res = _strict_ok(pack)
    assert not ok and any(f"empty {where} type" in e for e in res.errors)


def test_any_type_anywhere_never_crashes(base_pack, tmp_path):
    """Every non-object / non-string JSON value in every position of pack.json / level.json: an error, no crash."""
    values = [None, 0, -1, 1.5, 1e39, True, "", "x", [], [None], [[]], {}, {"a": None}]
    man = json.load(open(os.path.join(base_pack, "pack.json")))
    lv = json.load(open(_level(base_pack)))
    targets = [("pack.json", man, [])]
    for k in man:
        targets.append(("pack.json", man, [k]))
    for k in lv:
        targets.append(("level", lv, [k]))
        if isinstance(lv[k], list) and lv[k]:
            targets.append(("level", lv, [k, 0]))
            if isinstance(lv[k][0], dict):
                for kk in lv[k][0]:
                    targets.append(("level", lv, [k, 0, kk]))
    n = 0
    for kind, doc, path in targets:
        for v in values:
            d = json.loads(json.dumps(doc))
            if path:
                o = d
                for p in path[:-1]:
                    o = o[p]
                o[path[-1]] = v
            else:
                d = v
            dst = str(tmp_path / f"p{n}")
            n += 1
            shutil.copytree(base_pack, dst)
            with open(os.path.join(dst, "pack.json") if kind == "pack.json" else _level(dst), "w") as fh:
                json.dump(d, fh)
            validate_pack.validate(dst)                      # must not raise
            shutil.rmtree(dst)
    assert n > 300


def test_out_of_room_points_still_warn_non_strict(pack):                          # bug 1 note: warning kept
    _edit(_level(pack), lambda lv: lv["colliders"].append(
        {"shape": "edge", "points": [[1e7, 1.0], [-1e7, 2.0]], "trigger": False, "role": "terrain"}))
    res = validate_pack.validate(pack)
    assert res.ok and any("outside the room bounds" in w for w in res.warnings)
    assert validate_pack.main([pack, "--quiet"]) == 0 and validate_pack.main([pack, "--strict", "--quiet"]) == 1


# ------------------------------------------------------------------------------------------- saved fuzz repros
@pytest.fixture(scope="module")
def fuzz_runner(tmp_path_factory):
    if not _have_mono() or not os.path.isfile(os.path.join(REFS, "Newtonsoft.Json.dll")):
        pytest.skip("mono mcs / Newtonsoft.Json.dll not available")
    import sys
    sys.path.insert(0, FUZZ)
    import fuzz
    d = tmp_path_factory.mktemp("runner")
    shutil.copy(os.path.join(REFS, "Newtonsoft.Json.dll"), d)
    exe = str(d / "FuzzRunner.exe")
    srcs = ["Pack/PackModel.cs", "Pack/PackPaths.cs", "Core/PackLoader.cs", "Core/Settings.cs", "Core/SaveData.cs",
            "World/WorldLogic.cs", "World/WavParser.cs", "World/MapLayout.cs", "World/MapArt.cs"]
    _mcs(exe, [os.path.join(SRC, s) for s in srcs] + [os.path.join(FUZZ, "FuzzRunner.cs")],
         refs=[str(d / "Newtonsoft.Json.dll")])
    r = fuzz.Runner(exe)
    yield fuzz, r
    r.kill()


@pytest.mark.skipif(not CASES, reason="no saved fuzz cases")
@pytest.mark.parametrize("case", CASES, ids=[os.path.basename(c)[:40] for c in CASES])
def test_saved_fuzz_case_fixed(fuzz_runner, case, tmp_path):
    fuzz, runner = fuzz_runner
    meta = json.load(open(os.path.join(case, "case.json")))
    dst = str(tmp_path / "case")
    shutil.copytree(case, dst, symlinks=True)
    if os.path.isfile(os.path.join(dst, "pack.tar")):
        with tarfile.open(os.path.join(dst, "pack.tar")) as tf:
            tf.extractall(dst, filter="tar") if hasattr(tarfile, "tar_filter") else tf.extractall(dst)
    v, r, (fails, _notes) = fuzz.evaluate(dst, meta["seed"], runner)
    assert not v["crash"], v["crash"]
    assert fails == [], f"{meta['kind']}: still failing: {[f['kind'] for f in fails]}"
    # cross-check direction: a strict-valid pack must load and give a plan; a rejected pack must fail --strict
    if v["strict_ok"]:
        assert r["LoadOk"] and r["PlanOk"]
    if not r.get("LoadOk"):
        assert not v["strict_ok"]
    for k, ms in (r.get("MaxMs") or {}).items():
        if "MapArt" in k:
            assert ms < 500, (k, ms)          # was up to 9.5 s (bug 1); typically < 50 ms
