"""The level pack contract (mirror of mod/src/Pack/PackModel.cs) + JSON writing helpers.

Type codes: 'int', 'float', 'bool', 'str', 'str?' (string or null), 'float4?' (null or 4 floats),
'points' (list of [x, y]), 'list', 'obj?', 'dict'.
"""
import json
import math
import os

FORMAT = 1
ROLES = ("terrain", "spikes", "maggot", "water", "damage", "camera", "other")
SHAPES = ("poly", "edge")
MIN_WIDTH = 29.2
MIN_HEIGHT = 16.6

# field name -> (type, required)
MANIFEST = {"format": ("int", True), "source": ("str?", False), "scenes": ("strlist", True),
            "music": ("strdict", False), "generator": ("str?", True)}
LEVEL = {"name": ("str", True), "width": ("float", True), "height": ("float", True), "music": ("str?", False),
         "sprites": ("list", True), "colliders": ("list", True), "gates": ("list", True), "enemies": ("list", True),
         "boss": ("obj?", False), "traps": ("list", False)}
SPRITE = {"png": ("str", True), "path": ("str?", False), "x": ("float", True), "y": ("float", True),
          "z": ("float", False), "rot": ("float", False), "sx": ("float", False), "sy": ("float", False),
          "ppu": ("float", True), "pivotX": ("float", True), "pivotY": ("float", True), "sortingLayer": ("str?", False),
          "order": ("int", False), "color": ("float4?", False), "flipX": ("bool", False), "flipY": ("bool", False),
          "hkOrder": ("int", False), "drawMode": ("str?", False), "size": ("floats?", False),
          "border": ("floats?", False), "parallax": ("floats?", False), "parallaxAnchor": ("floats?", False),
          "parallaxRange": ("floats?", False)}
COLLIDER = {"shape": ("str", True), "points": ("points", True), "trigger": ("bool", True), "role": ("str", True),
            "damage": ("int", False), "path": ("str?", False)}
GATE = {"name": ("str", True), "x": ("float", True), "y": ("float", True), "w": ("float", True), "h": ("float", True),
        "targetScene": ("str?", True), "entryPoint": ("str?", True), "respawnX": ("float", True),
        "respawnY": ("float", True), "respawnFacingRight": ("bool", True)}
ENEMY = {"type": ("str", True), "path": ("str?", False), "x": ("float", True), "y": ("float", True),
         "facingRight": ("bool", True), "wave": ("int", True)}
TRAP = {"type": ("str", True), "path": ("str?", False), "x": ("float", False), "y": ("float", False),
        "rot": ("float", False), "params": ("floatdict", False), "links": ("strlist", False)}
TRAP_TYPES = ("tripwire", "stake_shooter", "spike_ball", "crumble_plat", "fake_bench")
ACTOR = {"name": ("str", True), "clips": ("dict", True), "sounds": ("strdict", False)}
CLIP = {"fps": ("float", True), "loop": ("bool", True), "frames": ("list", True)}
FRAME = {"png": ("str", True), "ppu": ("float", True), "pivotX": ("float", True), "pivotY": ("float", True)}

INT32 = (-2 ** 31, 2 ** 31 - 1)


def type_ok(value, t):
    """Does a JSON value deserialize into the C# field type (Newtonsoft semantics, strict about ints/bools)?"""
    if t == "int":
        return isinstance(value, int) and not isinstance(value, bool) and INT32[0] <= value <= INT32[1]
    if t == "float":
        return isinstance(value, (int, float)) and not isinstance(value, bool) and math.isfinite(value)
    if t == "bool":
        return isinstance(value, bool)
    if t == "str":
        return isinstance(value, str)
    if t == "str?":
        return value is None or isinstance(value, str)
    if t == "float4?":
        return value is None or (isinstance(value, list) and len(value) == 4 and all(type_ok(v, "float") for v in value))
    if t == "floats?":
        return value is None or (isinstance(value, list) and all(type_ok(v, "float") for v in value))
    if t == "points":
        return isinstance(value, list) and all(isinstance(p, list) and len(p) == 2 and all(type_ok(v, "float") for v in p)
                                               for p in value)
    if t == "list":
        return isinstance(value, list)
    if t == "obj?":
        return value is None or isinstance(value, dict)
    if t == "dict":
        return isinstance(value, dict)
    if t == "strlist":
        return isinstance(value, list) and all(isinstance(v, str) for v in value)
    if t == "floatdict":
        return isinstance(value, dict) and all(isinstance(k, str) and type_ok(v, "float") for k, v in value.items())
    if t == "strdict":
        return isinstance(value, dict) and all(isinstance(k, str) and isinstance(v, str) for k, v in value.items())
    raise ValueError(t)


def check_fields(obj, spec, where, errors, warnings):
    if not isinstance(obj, dict):
        errors.append(f"{where}: expected an object, got {type(obj).__name__}")
        return False
    ok = True
    for k, (t, req) in spec.items():
        if k not in obj:
            if req:
                errors.append(f"{where}: missing required field '{k}'")
                ok = False
            continue
        if not type_ok(obj[k], t):
            errors.append(f"{where}: field '{k}' has wrong type/value ({obj[k]!r:.60}) for {t}")
            ok = False
    for k in obj:
        if k not in spec:
            warnings.append(f"{where}: unknown field '{k}' (ignored by the mod)")
    return ok


def sanitize_floats(obj):
    """Replace NaN/Infinity (anywhere in nested dicts/lists, in place) by 0.0 and numpy scalars by Python numbers;
    returns how many non-finite numbers were replaced.
    json.dump(allow_nan=False) would otherwise raise and Newtonsoft rejects them."""
    n = 0
    if isinstance(obj, dict):
        items = obj.items()
    elif isinstance(obj, list):
        items = enumerate(obj)
    else:
        return 0
    for k, v in list(items):
        if not isinstance(v, (dict, list, str, bool, int, float, type(None))) and hasattr(v, "item"):
            try:
                v = obj[k] = v.item()           # numpy scalar -> Python number (json cannot write numpy types)
            except Exception:
                pass
        if isinstance(v, float) and not math.isfinite(v):
            obj[k] = 0.0
            n += 1
        elif isinstance(v, (dict, list)):
            n += sanitize_floats(v)
    return n


def dump_json(path, data, indent=None):
    """Write JSON (UTF-8, no NaN/Infinity: Newtonsoft would reject them)."""
    os.makedirs(os.path.dirname(os.path.abspath(path)), exist_ok=True)
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as fh:
        json.dump(data, fh, indent=indent, ensure_ascii=False, allow_nan=False, separators=(",", ":") if indent is None else None)
    replace_retry(tmp, path)


def replace_retry(src, dst, attempts=6, delay=0.25):
    """os.replace that retries a few times: on Windows an antivirus scanner or the search indexer briefly locks a
    file that was just written (PermissionError / sharing violation)."""
    import time
    for i in range(attempts):
        try:
            os.replace(src, dst)
            return
        except PermissionError:
            if i == attempts - 1:
                raise
            time.sleep(delay * (i + 1))


def manifest(scenes, music, generator, source):
    return {"format": FORMAT, "source": source, "scenes": list(scenes), "music": dict(music), "generator": generator}
