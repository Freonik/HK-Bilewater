#!/usr/bin/env python3
"""Fuzz driver: generate packs (gen.py), validate them with extractor/validate_pack.py (in-process), run them
through the mono FuzzRunner (PackLoader / WorldPlan / MapLayout / MapArt / WavParser), cross-check, de-duplicate
failures by signature, minimise the first example of every signature and save it under tests/fuzz/cases/.

usage: fuzz.py --runner <FuzzRunner.exe> [--seed 1000] [--iterations 2000] [--work /tmp/bw-fuzz/work]
               [--cases tests/fuzz/cases] [--no-minimize] [--summary out.json]
Exit code 0 always (failures are findings); the summary is printed and written as JSON.
"""
import argparse
import io
import json
import os
import re
import select
import shutil
import subprocess
import sys
import time
import traceback
import contextlib

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.join(REPO, "extractor"))

import gen  # noqa: E402
import validate_pack  # noqa: E402

CASE_TIMEOUT = 180.0
# Failure kinds produced by the runner's pack-independent probes (WAV oracles, MapArt huge-polygon oracle,
# out-of-contract API calls): they are seeded by the case seed but do not come from the generated pack.
PROBE = re.compile(r"^(oracle:|exception:api:|swallowed:api:|slow:api:)")


# ------------------------------------------------------------------------------------------- runner process
class Runner:
    def __init__(self, exe):
        self.exe = exe
        self.p = None

    def start(self):
        env = dict(os.environ, MONO_ENV_OPTIONS="--debug")
        self.p = subprocess.Popen(["mono", "--debug", self.exe, "--stdin"], stdin=subprocess.PIPE,
                                  stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, env=env)

    def run(self, case_dir, seed, timeout=CASE_TIMEOUT):
        if self.p is None or self.p.poll() is not None:
            self.start()
        self.p.stdin.write((json.dumps({"case": case_dir, "seed": seed}) + "\n").encode())
        self.p.stdin.flush()
        buf = b""
        t0 = time.time()
        while not buf.endswith(b"\n"):
            left = timeout - (time.time() - t0)
            r, _, _ = select.select([self.p.stdout], [], [], max(0.0, left))
            if not r:
                self.kill()
                return {"Failures": [{"Kind": "hang:runner", "Detail": f"no result within {timeout:.0f} s"}], "hung": True}
            chunk = os.read(self.p.stdout.fileno(), 1 << 20)
            if not chunk:
                self.kill()
                return {"Failures": [{"Kind": "crash:runner", "Detail": "mono process died (stack overflow / OOM?)"}]}
            buf += chunk
        return json.loads(buf.decode("utf-8", "replace"))

    def kill(self):
        if self.p:
            try:
                self.p.kill()
                self.p.wait(5)
            except Exception:
                pass
        self.p = None


# ------------------------------------------------------------------------------------------- validator
def run_validator(pack):
    out = {"crash": None, "ok": False, "strict_ok": False, "errors": [], "warnings": []}
    try:
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            res = validate_pack.validate(pack)
        out["errors"], out["warnings"] = res.errors, res.warnings
        out["ok"] = not res.errors
        out["strict_ok"] = not res.errors and not res.warnings
    except Exception as e:  # a crash of the validator itself is a finding
        tb = traceback.extract_tb(e.__traceback__)
        frame = next((f for f in reversed(tb) if "/extractor/" in f.filename), tb[-1])
        out["crash"] = {"kind": f"validator-crash:{type(e).__name__}@{os.path.basename(frame.filename)}:{frame.lineno}",
                        "detail": f"{type(e).__name__}: {e}", "trace": traceback.format_exc()}
    return out


def norm(msg):
    msg = re.sub(r"[^\s'\"(]*/[^\s'\")]*", "<path>", msg)
    msg = re.sub(r"'[^']*'", "'_'", msg)
    msg = re.sub(r"-?\d+(\.\d+)?(E[+-]?\d+)?", "N", msg)
    return msg[:90]


def classify(seed, applied, v, r, pack):
    """Failure dicts {kind, detail, trace} for one case + notes (loader/validator disagreements by design)."""
    fails, notes = [], []
    for f in r.get("Failures", []):
        fails.append({"kind": f["Kind"], "detail": f.get("Detail"), "trace": f.get("Trace")})
    if v["crash"]:
        fails.append(dict(v["crash"]))
    if r.get("hung") or "LoadOk" not in r:
        return fails, notes
    load_ok = r["LoadOk"]
    if v["strict_ok"] and not load_ok:
        first = (r.get("Errors") or ["?"])[0]
        fails.append({"kind": "xcheck:strict-ok-but-load-fails:" + norm(first), "detail": "validate_pack.py --strict accepts, PackLoader.Ok=false: " + first[:300] + " | warnings: " + "; ".join(r.get("Warnings", [])[:3])[:400]})
    if v["strict_ok"] and load_ok:
        drops = [w for w in r.get("Warnings", []) if re.search(r"skipped|dropped|missing|not found|invalid", w)]
        if drops:
            fails.append({"kind": "xcheck:strict-ok-but-loader-drops:" + norm(drops[0]), "detail": "validate_pack.py --strict accepts, PackLoader drops content: " + drops[0][:300]})
        if not r.get("PlanOk"):
            fails.append({"kind": "xcheck:strict-ok-but-no-entry", "detail": "strict-valid pack, WorldPlan not Ok"})
    # validator-accepted music WAV that WavParser rejects
    try:
        with open(os.path.join(pack, "pack.json"), encoding="utf-8") as fh:
            man = json.load(fh)
        music = man.get("music") if isinstance(man, dict) else None
    except Exception:
        music = None
    # validate_pack.py returns before its music checks when pack.json fails its field checks
    music_checked = not any(re.search(r"pack\.json(: missing$|: cannot parse|: missing required|: field|: expected)", e) for e in v["errors"])
    if isinstance(music, dict) and not v["crash"] and music_checked:
        for key, rel in music.items():
            if not isinstance(rel, str):
                continue
            if any(f"music[{key!r}]" in e for e in v["errors"]):
                continue
            relp = os.path.normpath(rel)
            for w in r.get("PackWavs", []):
                if os.path.normpath(w["File"]) == relp and not w["Ok"]:
                    fails.append({"kind": "xcheck:validator-ok-wav-rejected:" + norm(w["Error"] or "?"), "detail": f"music[{key!r}] = {rel}: validate_pack.py accepts it, WavParser.Parse rejects it: {w['Error']}"})
    if v["crash"]:
        return fails, notes
    if load_ok and not v["ok"]:
        notes.append("loader-ok/validator-error: " + norm(v["errors"][0]))
    if load_ok and v["ok"] and not v["strict_ok"]:
        notes.append("loader-ok/validator-warning-only: " + norm(v["warnings"][0]))
    if not load_ok and v["ok"] and not v["strict_ok"]:
        notes.append("loader-fails/validator-nonstrict-ok: " + norm((r.get("Errors") or ["?"])[0]))
    return fails, notes


def evaluate(case_dir, seed, runner):
    pack = os.path.join(case_dir, "pack")
    v = run_validator(pack)
    t0 = time.time()
    r = runner.run(case_dir, seed)
    r["_ms"] = (time.time() - t0) * 1000
    return v, r, classify(seed, [], v, r, pack)


# ------------------------------------------------------------------------------------------- minimiser
def _load_json(path):
    try:
        with open(path, encoding="utf-8") as fh:
            return json.load(fh)      # NaN / Infinity / big ints round-trip through Python
    except Exception:
        return None


def _dump_json(path, obj):
    with open(path, "w", encoding="utf-8") as fh:
        fh.write(json.dumps(obj, ensure_ascii=True, allow_nan=True))


def _ddmin_list(lst, test):
    """Remove chunks (halves -> singles) of lst while test(candidate) holds. Returns the reduced list."""
    n = 2
    while len(lst) >= 1:
        chunk = max(1, len(lst) // n)
        changed = False
        i = 0
        while i < len(lst):
            cand = lst[:i] + lst[i + chunk:]
            if test(cand):
                lst = cand
                changed = True
            else:
                i += chunk
        if not changed:
            if chunk == 1:
                break
            n *= 2
    return lst


class Minimizer:
    def __init__(self, runner, kind, seed, budget_s=150, budget_n=400):
        self.runner, self.kind, self.seed = runner, kind, seed
        self.deadline = time.time() + budget_s
        self.left = budget_n

    def holds(self, case_dir):
        if self.left <= 0 or time.time() > self.deadline:
            return False
        self.left -= 1
        _, _, (fails, _) = evaluate(case_dir, self.seed, self.runner)
        return any(f["kind"] == self.kind for f in fails)

    def _try(self, case_dir, mutate):
        """Apply mutate() on a scratch copy; keep it if the failure still reproduces."""
        scratch = case_dir + ".try"
        if os.path.exists(scratch):
            shutil.rmtree(scratch)
        shutil.copytree(case_dir, scratch, symlinks=True)
        try:
            ok = mutate(scratch) is not False and self.holds(scratch)
        except Exception:
            ok = False
        if ok:
            shutil.rmtree(case_dir)
            os.rename(scratch, case_dir)
        else:
            shutil.rmtree(scratch, ignore_errors=True)
        return ok

    def run(self, case_dir):
        pack = lambda d: os.path.join(d, "pack")
        man = _load_json(os.path.join(pack(case_dir), "pack.json"))
        # 1. scenes in the manifest
        if isinstance(man, dict) and isinstance(man.get("scenes"), list):
            def test_scenes(cand):
                def mut(d):
                    m = _load_json(os.path.join(pack(d), "pack.json"))
                    m["scenes"] = cand
                    _dump_json(os.path.join(pack(d), "pack.json"), m)
                return self._try(case_dir, mut)
            _ddmin_list(list(man["scenes"]), test_scenes)
            # remove level folders no longer listed
            man = _load_json(os.path.join(pack(case_dir), "pack.json"))
            listed = set(s for s in man.get("scenes") or [] if isinstance(s, str))
            sd = os.path.join(pack(case_dir), "scenes")
            if os.path.isdir(sd):
                for x in sorted(os.listdir(sd)):
                    if x not in listed and os.path.isdir(os.path.join(sd, x)):
                        self._try(case_dir, lambda d, x=x: shutil.rmtree(os.path.join(pack(d), "scenes", x)))
            # music entries
            if isinstance(man.get("music"), dict):
                for k in list(man["music"]):
                    def mut(d, k=k):
                        m = _load_json(os.path.join(pack(d), "pack.json"))
                        m["music"].pop(k, None)
                        _dump_json(os.path.join(pack(d), "pack.json"), m)
                    self._try(case_dir, mut)
        # 2. lists inside every parseable level.json
        for root, _dirs, files in os.walk(pack(case_dir)):
            if "level.json" not in files:
                continue
            rel = os.path.relpath(os.path.join(root, "level.json"), case_dir)
            lv = _load_json(os.path.join(case_dir, rel))
            if not isinstance(lv, dict):
                continue
            for key in ("enemies", "sprites", "colliders", "gates"):
                lv = _load_json(os.path.join(case_dir, rel))
                if not isinstance(lv, dict) or not isinstance(lv.get(key), list):
                    continue

                def test(cand, key=key):
                    def mut(d):
                        l2 = _load_json(os.path.join(d, rel))
                        l2[key] = cand
                        _dump_json(os.path.join(d, rel), l2)
                    return self._try(case_dir, mut)
                _ddmin_list(list(lv[key]), test)
            for key in ("boss", "music"):
                def mut(d, key=key):
                    l2 = _load_json(os.path.join(d, rel))
                    if key not in l2:
                        return False
                    l2.pop(key)
                    _dump_json(os.path.join(d, rel), l2)
                self._try(case_dir, mut)
            # point lists of the remaining colliders
            lv = _load_json(os.path.join(case_dir, rel))
            for ci, c in enumerate(lv.get("colliders") or []):
                if isinstance(c, dict) and isinstance(c.get("points"), list) and len(c["points"]) > 4:
                    def testp(cand, ci=ci):
                        def mut(d):
                            l2 = _load_json(os.path.join(d, rel))
                            l2["colliders"][ci]["points"] = cand
                            _dump_json(os.path.join(d, rel), l2)
                        return self._try(case_dir, mut)
                    _ddmin_list(list(c["points"]), testp)
        # 3. unreferenced binary files
        for root, _dirs, files in os.walk(pack(case_dir)):
            for f in files:
                if f.endswith((".png", ".wav")):
                    p = os.path.relpath(os.path.join(root, f), case_dir)
                    self._try(case_dir, lambda d, p=p: os.remove(os.path.join(d, p)))
        for f in ("outside.png", "outside.wav"):
            if os.path.exists(os.path.join(case_dir, f)):
                self._try(case_dir, lambda d, f=f: os.remove(os.path.join(d, f)))


def slug(kind):
    s = re.sub(r"[^A-Za-z0-9._-]+", "_", kind).strip("_.")
    return s[:80].rstrip("._")


WIN_BAD = re.compile(r'[<>:"|?*\x00-\x1f\\]|[. ]$|^(con|nul|aux|prn|com[1-9]|lpt[1-9])(\.|$)', re.I)


def archive_if_hostile(case_dir):
    """Cases whose pack contains file names Windows (or git on Windows) cannot check out are stored as pack.tar;
    run.sh --replay extracts them to a temporary folder."""
    import tarfile
    pack = os.path.join(case_dir, "pack")
    hostile = False
    for root, dirs, files in os.walk(pack):
        if any(WIN_BAD.search(n) for n in dirs + files):
            hostile = True
            break
    if not hostile:
        return False
    with tarfile.open(os.path.join(case_dir, "pack.tar"), "w") as tf:
        tf.add(pack, arcname="pack")
    shutil.rmtree(pack)
    return True


# ------------------------------------------------------------------------------------------- main
def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--runner", required=True)
    ap.add_argument("--seed", type=int, default=1000)
    ap.add_argument("--iterations", type=int, default=2000)
    ap.add_argument("--work", default="/tmp/bw-fuzz/work")
    ap.add_argument("--cases", default=os.path.join(HERE, "cases"))
    ap.add_argument("--no-minimize", action="store_true")
    ap.add_argument("--summary", default="/tmp/bw-fuzz/summary.json")
    a = ap.parse_args(argv)

    os.makedirs(a.work, exist_ok=True)
    runner = Runner(os.path.abspath(a.runner))
    stats = {"iterations": 0, "clean": 0, "validator_strict_ok": 0, "validator_ok": 0, "load_ok": 0, "plan_ok": 0,
             "failing_cases": 0, "pack_failing_cases": 0, "notes": {}, "kinds": {}, "max_ms": {}}
    first = {}         # kind -> {seed, detail, trace, case_dir}
    t_start = time.time()
    for i in range(a.iterations):
        seed = a.seed + i
        case_dir = os.path.join(a.work, f"case_{seed}")
        applied = gen.gen_case(seed, case_dir)
        v, r, (fails, notes) = evaluate(case_dir, seed, runner)
        stats["iterations"] += 1
        stats["clean"] += not applied
        stats["validator_strict_ok"] += v["strict_ok"]
        stats["validator_ok"] += v["ok"]
        stats["load_ok"] += bool(r.get("LoadOk"))
        stats["plan_ok"] += bool(r.get("PlanOk"))
        for k, ms in (r.get("MaxMs") or {}).items():
            stats["max_ms"][k] = max(stats["max_ms"].get(k, 0.0), ms)
        for n in notes:
            stats["notes"][n] = stats["notes"].get(n, 0) + 1
        keep = False
        if fails:
            stats["failing_cases"] += 1
        if any(not PROBE.match(f["kind"]) for f in fails):
            stats["pack_failing_cases"] += 1
        for f in fails:
            k = f["kind"]
            stats["kinds"].setdefault(k, {"count": 0, "seeds": []})
            stats["kinds"][k]["count"] += 1
            if len(stats["kinds"][k]["seeds"]) < 10:
                stats["kinds"][k]["seeds"].append(seed)
            if k not in first:
                first[k] = {"seed": seed, "detail": f.get("detail"), "trace": f.get("trace"), "mutations": applied}
                keep = True
        if keep:
            dst = os.path.join(a.work, "keep", f"case_{seed}")
            if os.path.exists(dst):
                shutil.rmtree(dst)
            shutil.copytree(case_dir, dst, symlinks=True)
        shutil.rmtree(case_dir, ignore_errors=True)
        if (i + 1) % 100 == 0:
            print(f"[{i + 1}/{a.iterations}] {time.time() - t_start:.0f}s, failing cases {stats['failing_cases']}, "
                  f"distinct kinds {len(stats['kinds'])}", flush=True)

    # ---- minimise + save one repro per kind
    # The saved cases double as regression tests (tests/extractor/test_fuzz_regressions.py): a run without findings
    # leaves them alone; a run with findings replaces them (use --cases <dir> to write elsewhere).
    if first and os.path.isdir(a.cases):
        shutil.rmtree(a.cases)
    os.makedirs(a.cases, exist_ok=True)
    for idx, (k, info) in enumerate(sorted(first.items(), key=lambda kv: kv[1]["seed"])):
        src = os.path.join(a.work, "keep", f"case_{info['seed']}")
        dst = os.path.join(a.cases, f"{idx + 1:02d}-{slug(k)}")
        shutil.copytree(src, dst, symlinks=True)
        minimized = False
        if not a.no_minimize and not k.startswith("hang:"):
            budget = 400 if not k.startswith("slow:") else 25
            Minimizer(runner, k, info["seed"], budget_s=240 if k.startswith("slow:") else 150, budget_n=budget).run(dst)
            minimized = True
        v, r, (fails, _) = evaluate(dst, info["seed"], runner)
        hit = next((f for f in fails if f["kind"] == k), None)
        meta = {"kind": k, "seed": info["seed"], "mutations": info["mutations"], "minimized": minimized,
                "reproduces": hit is not None, "detail": (hit or info).get("detail"), "trace": (hit or info).get("trace"),
                "count": stats["kinds"][k]["count"], "example_seeds": stats["kinds"][k]["seeds"],
                "validator": {"strict_ok": v["strict_ok"], "ok": v["ok"], "errors": v["errors"][:5], "warnings": v["warnings"][:5]},
                "loader": {"ok": r.get("LoadOk"), "errors": (r.get("Errors") or [])[:3], "warnings": (r.get("Warnings") or [])[:5]},
                "replay": f"tests/fuzz/run.sh --replay {os.path.relpath(dst, REPO)} {info['seed']}"}
        meta["archived"] = archive_if_hostile(dst)
        with open(os.path.join(dst, "case.json"), "w", encoding="utf-8") as fh:
            json.dump(meta, fh, indent=1, ensure_ascii=True)
        info["case"] = os.path.relpath(dst, REPO)
        info["reproduces"] = meta["reproduces"]
        print(f"saved {dst} (reproduces={meta['reproduces']})", flush=True)
    runner.kill()

    stats["seconds"] = round(time.time() - t_start, 1)
    stats["first"] = {k: {kk: vv for kk, vv in v.items() if kk != "trace"} for k, v in first.items()}
    os.makedirs(os.path.dirname(os.path.abspath(a.summary)), exist_ok=True)
    with open(a.summary, "w", encoding="utf-8") as fh:
        json.dump(stats, fh, indent=1, ensure_ascii=True)
    print(json.dumps({k: stats[k] for k in ("iterations", "clean", "validator_strict_ok", "validator_ok", "load_ok",
                                            "plan_ok", "failing_cases", "pack_failing_cases", "seconds")}))
    for k, v in sorted(stats["kinds"].items(), key=lambda kv: -kv[1]["count"]):
        print(f"{v['count']:6d}  {k}   seeds {v['seeds'][:5]}")
    print("notes (by-design loader/validator differences):")
    for n, c in sorted(stats["notes"].items(), key=lambda kv: -kv[1])[:25]:
        print(f"{c:6d}  {n}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
