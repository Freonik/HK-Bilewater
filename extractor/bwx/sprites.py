"""Sprite image helpers (pure PIL/numpy, no UnityPy):

* pad_to_rect      - put a Unity sprite's cropped texture back into its full m_Rect canvas (un-trim).
* ensure_pivot_inside - grow a canvas so the pivot lies inside [0,1]x[0,1] (the pack contract).
* cut_tk2d         - cut a tk2d sprite definition out of its atlas (rotated/"flipped" packing safe).
* PngWriter        - writes PNGs into a folder, deduplicating identical images by content hash.

Pixel conventions: PIL images are top-down (row 0 = top). Unity offsets/pivots are bottom-up.
"""
import hashlib
import io
import math
import os
import re

import numpy as np
from PIL import Image


class SpriteImage:
    """A ready-to-write sprite: full image + ppu + pivot in 0..1 of the image (0,0 = bottom-left).
    ppu_y is the vertical pixels-per-unit when it differs from ppu (tk2d rounding); callers fold ppu/ppu_y into
    the Y scale."""
    __slots__ = ("image", "ppu", "pivot", "ppu_y", "name", "native")

    def __init__(self, image, ppu, pivot, ppu_y=None, name="sprite", native=None):
        self.image = image
        self.ppu = float(ppu)
        self.pivot = (float(pivot[0]), float(pivot[1]))
        self.ppu_y = float(ppu_y) if ppu_y else float(ppu)
        self.name = name
        # size of the sprite's own rect in world units (before any canvas growth); used for tiled/sliced sizing
        self.native = native or (image.width / self.ppu, image.height / self.ppu_y)


def pad_to_rect(img, rect_w, rect_h, off_x, off_y):
    """Paste `img` (cropped sprite, top-down) into a transparent rect_w x rect_h canvas, with its bottom-left corner
    at (off_x, off_y) pixels measured bottom-up from the rect's bottom-left (Unity textureRectOffset)."""
    W = max(1, int(round(rect_w)))
    H = max(1, int(round(rect_h)))
    img = img.convert("RGBA")
    ox = int(round(off_x))
    oy_top = H - int(round(off_y)) - img.height
    if ox == 0 and oy_top == 0 and img.width == W and img.height == H:
        return img
    full = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    full.paste(img, (ox, oy_top))      # PIL clips anything outside the canvas
    return full


def ensure_pivot_inside(img, pivot):
    """Return (image, pivot) with the pivot inside [0,1]^2, growing the canvas with transparent pixels when the
    pivot lies outside the picture (custom Unity pivots, tk2d anchors). World placement is unchanged."""
    w, h = img.size
    px, py = pivot[0] * w, pivot[1] * h               # pivot in pixels, bottom-up
    left = max(0, int(math.ceil(-px - 1e-6))) if px < 0 else 0
    right = max(0, int(math.ceil(px - w - 1e-6))) if px > w else 0
    bottom = max(0, int(math.ceil(-py - 1e-6))) if py < 0 else 0
    top = max(0, int(math.ceil(py - h - 1e-6))) if py > h else 0
    if not (left or right or bottom or top):
        return img, (min(1.0, max(0.0, pivot[0])), min(1.0, max(0.0, pivot[1])))
    nw, nh = w + left + right, h + bottom + top
    canvas = Image.new("RGBA", (nw, nh), (0, 0, 0, 0))
    canvas.paste(img.convert("RGBA"), (left, top))
    npx = (px + left) / nw
    npy = (py + bottom) / nh
    return canvas, (min(1.0, max(0.0, npx)), min(1.0, max(0.0, npy)))


def unpremultiply(img):
    a = np.asarray(img.convert("RGBA")).astype(np.float32)
    alpha = a[..., 3:4] / 255.0
    with np.errstate(divide="ignore", invalid="ignore"):
        rgb = np.where(alpha > 0, a[..., :3] / np.maximum(alpha, 1e-6), 0)
    out = np.concatenate([np.clip(rgb, 0, 255), a[..., 3:4]], axis=-1).astype(np.uint8)
    return Image.fromarray(out, "RGBA")


def _xy(lst):
    out = []
    for p in lst or []:
        if isinstance(p, dict):
            out.append([float(p.get("x", 0.0)), float(p.get("y", 0.0))])
        elif isinstance(p, (list, tuple)):
            out.append([float(p[0]), float(p[1])])
        else:
            out.append([float(getattr(p, "x", 0.0)), float(getattr(p, "y", 0.0))])
    return np.array(out, dtype=np.float64).reshape(-1, 2)


def cut_tk2d(sprite_def, atlas):
    """Cut one tk2d sprite definition (dict with positions/uvs) out of `atlas` (PIL, top-down).
    Returns (image, (x0, y0, x1, y1) quad in local units, texels_per_unit_x, texels_per_unit_y) or None.

    The local->uv mapping is solved as an affine least-squares fit over the quad's corners, which also handles sprites
    packed rotated ("flipped") in the atlas. Port of the approach in 3DSilksong tools/tk2d.py (MIT)."""
    pos = _xy(sprite_def.get("positions"))[:4]
    uvs = _xy(sprite_def.get("uvs"))[:4]
    if len(pos) < 3 or len(uvs) != len(pos):
        return None
    arr = np.asarray(atlas.convert("RGBA"))
    th, tw = arr.shape[:2]
    P = np.c_[pos, np.ones(len(pos))]
    A, *_ = np.linalg.lstsq(P, uvs, rcond=None)       # uv = [x y 1] @ A
    (x0, y0), (x1, y1) = pos.min(0), pos.max(0)
    if x1 - x0 <= 1e-9 or y1 - y0 <= 1e-9:
        return None
    tpu_x = float(np.hypot(A[0, 0] * tw, A[0, 1] * th))   # texels per local unit along x
    tpu_y = float(np.hypot(A[1, 0] * tw, A[1, 1] * th))
    tpu = max(tpu_x, tpu_y)
    if not np.isfinite(tpu) or tpu <= 0:
        return None
    w = max(1, int(round((x1 - x0) * tpu_x if tpu_x > 0 else (x1 - x0) * tpu)))
    h = max(1, int(round((y1 - y0) * tpu_y if tpu_y > 0 else (y1 - y0) * tpu)))
    if w * h > 64 * 1024 * 1024:
        return None
    gx = x0 + (np.arange(w) + 0.5) / w * (x1 - x0)
    gy = y1 - (np.arange(h) + 0.5) / h * (y1 - y0)       # top row first
    X, Y = np.meshgrid(gx, gy)
    U = X * A[0, 0] + Y * A[1, 0] + A[2, 0]
    V = X * A[0, 1] + Y * A[1, 1] + A[2, 1]
    ix = np.clip(np.floor(U * tw).astype(np.int64), 0, tw - 1)
    iy = np.clip(np.floor((1.0 - V) * th).astype(np.int64), 0, th - 1)   # uv origin = bottom-left
    img = Image.fromarray(arr[iy, ix], "RGBA")
    return img, (float(x0), float(y0), float(x1), float(y1)), w / (x1 - x0), h / (y1 - y0)


def tk2d_sprite_image(sprite_def, atlas, premultiplied=False, name="tk2d"):
    """tk2d sprite -> SpriteImage with pivot at the sprite's local origin (the GameObject position)."""
    got = cut_tk2d(sprite_def, atlas)
    if got is None:
        return None
    img, (x0, y0, x1, y1), ppx, ppy = got
    if premultiplied:
        img = unpremultiply(img)
    pivot = ((0.0 - x0) / (x1 - x0), (0.0 - y0) / (y1 - y0))
    img, pivot = ensure_pivot_inside(img, pivot)
    return SpriteImage(img, ppx, pivot, ppu_y=ppy, name=name, native=(x1 - x0, y1 - y0))


def unity_sprite_image(cropped, rect_w, rect_h, offset, pivot, ppu, name="sprite"):
    """Unity Sprite -> SpriteImage: un-trim to the full m_Rect, pivot = m_Pivot (0..1 of m_Rect), then make sure
    the pivot is inside the picture."""
    full = pad_to_rect(cropped, rect_w, rect_h, offset[0], offset[1])
    native = (full.width / ppu, full.height / ppu)
    img, pv = ensure_pivot_inside(full, pivot)
    return SpriteImage(img, ppu, pv, name=name, native=native)


def is_blank(img):
    """True when the image is fully transparent."""
    try:
        a = img.getchannel("A")
        return a.getbbox() is None
    except ValueError:
        return False


_SAFE_RE = re.compile(r"[^A-Za-z0-9_.\- ]+")


def safe_name(name, maxlen=48):
    n = _SAFE_RE.sub("_", name or "sprite").strip(" ._") or "sprite"
    return n[:maxlen]


def png_bytes(img):
    bio = io.BytesIO()
    img.save(bio, format="PNG", optimize=False, compress_level=6)
    return bio.getvalue()


class PngWriter:
    """Writes PNGs into `folder`, returning names relative to `rel_prefix`. Identical images (same pixels and size)
    are written once."""

    def __init__(self, folder, rel_prefix=""):
        self.folder = folder
        self.rel_prefix = rel_prefix
        self.by_hash = {}
        self.written = 0
        self.deduped = 0
        self.bytes = 0

    def write(self, img, name_hint):
        img = img.convert("RGBA")
        h = hashlib.sha1()
        h.update(f"{img.width}x{img.height}".encode())
        h.update(img.tobytes())
        digest = h.hexdigest()
        if digest in self.by_hash:
            self.deduped += 1
            return self.by_hash[digest]
        os.makedirs(self.folder, exist_ok=True)
        fname = f"{safe_name(name_hint)}_{digest[:10]}.png"
        data = png_bytes(img)
        with open(os.path.join(self.folder, fname), "wb") as fh:
            fh.write(data)
        rel = (self.rel_prefix + "/" + fname) if self.rel_prefix else fname
        self.by_hash[digest] = rel
        self.written += 1
        self.bytes += len(data)
        return rel


# ================================================================================================ visuals (draw order,
# sliced/tiled sprites, camera-following sprites). Called once per level after the builder has shifted the room:
#   sprites.enrich_level(builder, level, ox, oy)       (see docs/CONTRACT_REQUESTS.md, "VISUALS")
# Adds OPTIONAL SpriteData fields (mod/src/Pack/PackModel.Visuals.cs):
#   hkOrder        int   != 0. < 0: behind the hero (more negative = further back), > 0: in front of the hero.
#   drawMode       "sliced" | "tiled" (absent = simple)      size [w, h] world units      border [l, b, r, t] PNG px
#   parallax       [fx, fy]  fraction of the camera motion the sprite follows
#   parallaxAnchor [ax, ay]  camera centre (room coordinates) at which the sprite sits at its x/y
#   parallaxRange  [minDx, maxDx, minDy, maxDy] clamp of the displacement, or absent
# Silksong itself gets its depth parallax from the perspective camera (z), exactly like HK, so no field is needed for
# that. Only objects driven by Silksong's FollowCamera component (followX/offsetX/followY/offsetY/clampToRange/xRange/
# yRange) move with the camera; their sprites get parallax [1|0, 1|0].

# whole words, where anything that is not a letter separates words ("Far BG 2", "BG2", "FG_Dressing"); the same
# rule is in mod/src/World/Visuals.cs (IsFront)
BACK_WORDS = ("bg", "background", "back ground", "behind", "far", "sky")
FRONT_WORDS = ("fg", "foreground", "fore ground", "front", "over", "overlay", "vignette", "hud")


def _words_re(words):
    return re.compile(r"(?<![a-z])(?:" + "|".join(re.escape(w) for w in words) + r")(?![a-z])", re.I)


BACK_LAYER_RE = _words_re(BACK_WORDS)
FRONT_LAYER_RE = _words_re(FRONT_WORDS)
Z_EPS = 0.05
HK_ORDER_LIMIT = 29000
TK2D_SLICED = "tk2dSlicedSprite"
TK2D_TILED = "tk2dTiledSprite"
FOLLOW_CAMERA = "FollowCamera"


def sort_band(z, layer_name):
    """'back' (drawn behind the hero) or 'front'. Rule (docs/SFX.md "Draw order"):
    1. a sorting layer named like a background (BG, Background, Far BG 2, ...) -> back;
    2. a sorting layer named like a foreground (FG, Foreground, Front, Over, Vignette, ...) -> front;
    3. otherwise by depth: z < -0.05 (in front of the gameplay plane) -> front, else back.
    The sorting layer wins over z because Silksong sorts by layer before depth."""
    n = layer_name or ""
    if n and BACK_LAYER_RE.search(n) and not FRONT_LAYER_RE.search(n):
        return "back"
    if n and FRONT_LAYER_RE.search(n):
        return "front"
    return "front" if (z or 0.0) < -Z_EPS else "back"


def assign_hk_orders(sprites, layer_index=None):
    """Sets sprite['hkOrder'] for every sprite dict (in place). Inside each band the Silksong draw order is kept:
    keys (sorting layer index, order in layer) are densely ranked, so HK's own z sorting decides between sprites
    with the same key, just like Unity does in Silksong. Back: -1 is the key nearest to the hero, the furthest key
    gets the most negative value. Front: +1 is the lowest key. Values are clamped to +-29000."""
    layer_index = layer_index or {}
    default_li = layer_index.get("Default", 0)          # no layer name = Unity's Default layer

    def key(s):
        ln = s.get("sortingLayer")
        li = layer_index.get(ln, default_li) if ln else default_li
        return (int(li), int(s.get("order") or 0))

    bands = {"back": [], "front": []}
    for s in sprites:
        bands[sort_band(float(s.get("z") or 0.0), s.get("sortingLayer"))].append(s)
    back_keys = sorted({key(s) for s in bands["back"]})
    front_keys = sorted({key(s) for s in bands["front"]})
    bpos = {k: i for i, k in enumerate(back_keys)}
    fpos = {k: i for i, k in enumerate(front_keys)}
    nb = len(back_keys)
    for s in bands["back"]:
        s["hkOrder"] = -min(HK_ORDER_LIMIT, nb - bpos[key(s)])
    for s in bands["front"]:
        s["hkOrder"] = min(HK_ORDER_LIMIT, fpos[key(s)] + 1)
    return {"back": len(bands["back"]), "front": len(bands["front"]), "back_keys": nb, "front_keys": len(front_keys)}


def _f(v, default=0.0):
    try:
        x = float(v)
        return x if math.isfinite(x) else default
    except (TypeError, ValueError):
        return default


def _i(v, default=0):
    try:
        return int(v)
    except (TypeError, ValueError):
        try:
            return int(float(v))
        except (TypeError, ValueError):
            return default


def _b(v):
    if isinstance(v, str):
        return v.strip().lower() in ("1", "true", "yes")
    try:
        return bool(int(v))
    except (TypeError, ValueError):
        return bool(v)


def _v2(d, default=0.0):
    if isinstance(d, dict):
        return _f(d.get("x", default), default), _f(d.get("y", default), default)
    if isinstance(d, (list, tuple)) and len(d) >= 2:
        return _f(d[0], default), _f(d[1], default)
    return default, default


def tk2d_anchor_pivot(anchor, dim_x, dim_y):
    """Pivot (0..1 of the drawn rect) of a tk2dSlicedSprite/tk2dTiledSprite: port of tk2dSpriteGeomGen
    (anchor % 3: left/centre/right, anchor // 3: lower/middle/upper; the half offset is truncated to whole pixels)."""
    a = _i(anchor, 0)
    if not 0 <= a <= 8:
        a = 0
    col, row = a % 3, a // 3

    def off(n, k):
        if k == 1:
            return float(int(n / 2.0))
        if k == 2:
            return float(int(n))
        return 0.0
    px = off(dim_x, col) / dim_x if dim_x > 0 else 0.0
    py = off(dim_y, row) / dim_y if dim_y > 0 else 0.0
    return px, py


def sliced_from_sprite_renderer(d, sprite_data, cur_pivot):
    """SpriteRenderer (m_DrawMode 1 sliced / 2 tiled) + its Sprite asset dict -> (fields, (ex, ey)) or None.
    (ex, ey) is the stretch the builder applied to sx/sy (size / native size), which drawMode replaces.
    None when the PNG is not the plain sprite rect (canvas grown for an outside pivot) - then it stays stretched."""
    mode = _i(d.get("m_DrawMode"), 0)
    if mode not in (1, 2) or not isinstance(sprite_data, dict):
        return None
    w, h = _v2(d.get("m_Size"))
    if w <= 0 or h <= 0:
        return None
    rect = sprite_data.get("m_Rect") or {}
    rw, rh = _f(rect.get("width")), _f(rect.get("height"))
    ppu = _f(sprite_data.get("m_PixelsToUnits"), 100.0) or 100.0
    if rw <= 0 or rh <= 0:
        return None
    piv = _v2(sprite_data.get("m_Pivot"), 0.5)
    if cur_pivot is not None and (abs(piv[0] - cur_pivot[0]) > 2e-3 or abs(piv[1] - cur_pivot[1]) > 2e-3):
        return None                       # pivot was outside the rect: the PNG has extra transparent margins
    b = sprite_data.get("m_Border") or {}
    border = [max(0.0, _f(b.get(k))) for k in ("x", "y", "z", "w")] if isinstance(b, dict) else [0.0] * 4
    fields = {"drawMode": "sliced" if mode == 1 else "tiled", "size": [round(w, 4), round(h, 4)],
              "border": [round(x, 3) for x in border]}
    return fields, (w / (rw / ppu), h / (rh / ppu))


def sliced_from_tk2d(script, d, sprite_def, image_size):
    """tk2dSlicedSprite / tk2dTiledSprite + its sprite definition -> fields (with pivotX/pivotY) or None.
    Size = _dimensions (pixels) * texelSize, borders = fraction of the sprite quad * PNG pixels.
    None when the sprite origin lies outside the quad (the PNG canvas was grown) or data is missing."""
    if script not in (TK2D_SLICED, TK2D_TILED) or not isinstance(d, dict) or not isinstance(sprite_def, dict):
        return None
    dx, dy = _v2(d.get("_dimensions"))
    tx, ty = _v2(sprite_def.get("texelSize"))
    if dx <= 0 or dy <= 0 or tx <= 0 or ty <= 0:
        return None
    pos = sprite_def.get("positions") or []
    pts = [_v2(p) for p in pos[:4]]
    if len(pts) < 3:
        return None
    x0, x1 = min(p[0] for p in pts), max(p[0] for p in pts)
    y0, y1 = min(p[1] for p in pts), max(p[1] for p in pts)
    if x1 - x0 <= 1e-9 or y1 - y0 <= 1e-9:
        return None
    ox, oy = -x0 / (x1 - x0), -y0 / (y1 - y0)
    if not (-1e-6 <= ox <= 1 + 1e-6 and -1e-6 <= oy <= 1 + 1e-6):
        return None
    iw, ih = image_size
    px, py = tk2d_anchor_pivot(d.get("_anchor"), dx, dy)
    out = {"drawMode": "sliced" if script == TK2D_SLICED else "tiled",
           "size": [round(dx * tx, 4), round(dy * ty, 4)], "pivotX": round(px, 4), "pivotY": round(py, 4)}
    if script == TK2D_SLICED:
        out["border"] = [round(max(0.0, _f(d.get("borderLeft"))) * iw, 3), round(max(0.0, _f(d.get("borderBottom"))) * ih, 3),
                         round(max(0.0, _f(d.get("borderRight"))) * iw, 3), round(max(0.0, _f(d.get("borderTop"))) * ih, 3)]
    else:
        out["border"] = [0.0, 0.0, 0.0, 0.0]
    return out


def follow_camera_fields(fc_data, follower_pos, ox, oy):
    """FollowCamera fields + the follower's authored world position (unshifted) -> parallax fields (room coords).
    FollowCamera puts its object at camera + offset on the followed axes (clamped to xRange/yRange when
    clampToRange); the sprite moves by the same displacement."""
    if not isinstance(fc_data, dict):
        return None
    fx = 1.0 if _b(fc_data.get("followX", 0)) else 0.0
    fy = 1.0 if _b(fc_data.get("followY", 0)) else 0.0
    if fx == 0.0 and fy == 0.0:
        return None
    offx, offy = _f(fc_data.get("offsetX")), _f(fc_data.get("offsetY"))
    ax = follower_pos[0] - offx - ox
    ay = follower_pos[1] - offy - oy
    out = {"parallax": [fx, fy], "parallaxAnchor": [round(ax, 4), round(ay, 4)]}
    if _b(fc_data.get("clampToRange", 0)):
        big = 1e6
        rx = _v2(fc_data.get("xRange"))
        ry = _v2(fc_data.get("yRange"))
        lo_x, hi_x = (min(rx) - follower_pos[0], max(rx) - follower_pos[0]) if fx and rx != (0.0, 0.0) else (-big, big)
        lo_y, hi_y = (min(ry) - follower_pos[1], max(ry) - follower_pos[1]) if fy and ry != (0.0, 0.0) else (-big, big)
        out["parallaxRange"] = [round(lo_x, 4), round(hi_x, 4), round(lo_y, 4), round(hi_y, 4)]
    return out


def match_sprite_nodes(graph, sprites, ox, oy):
    """sprite dict index -> node id, by hierarchy path (and nearest world position among same-path nodes)."""
    from . import geom
    by_path = {}
    for nid, n in graph.nodes.items():
        if any(c.type == "SpriteRenderer" or (c.type == "MonoBehaviour" and c.script.startswith("tk2d")) for c in n.comps):
            by_path.setdefault(graph.path(nid), []).append(nid)
    out = {}
    for i, s in enumerate(sprites):
        c = by_path.get(s.get("path"))
        if not c:
            continue
        if len(c) == 1:
            out[i] = c[0]
            continue
        sx, sy = _f(s.get("x")) + ox, _f(s.get("y")) + oy

        def dist(nid):
            p = geom.position(graph.world(nid))
            return (p[0] - sx) ** 2 + (p[1] - sy) ** 2
        out[i] = min(c, key=dist)
    return out


def enrich_level(builder, level, ox, oy):
    """Adds the optional visual fields (see above) to level['sprites'] in place. Never raises for one sprite.
    Idempotent per builder: LevelBuilder.build already calls it, a second call returns the first result unchanged
    (a second pass would divide the sliced sx/sy again)."""
    prev = getattr(builder, "stats", {}).get("visuals")
    if prev is not None:
        return prev
    from . import geom
    g = builder.g
    res = builder.res
    rep = getattr(builder, "rep", None)
    sprites = level.get("sprites") or []
    st = {"sliced": 0, "tiled": 0, "sliced_kept_stretched": 0, "parallax": 0}
    layers = getattr(res, "layers", None) or {}
    layer_index = {}
    for _lid, v in layers.items():
        try:
            layer_index.setdefault(v[1], int(v[0]))
        except (TypeError, ValueError, IndexError):
            pass
    nodes = match_sprite_nodes(g, sprites, ox, oy) if sprites else {}
    followers = {}
    for nid, n in g.nodes.items():
        c = n.find("MonoBehaviour", FOLLOW_CAMERA)
        if c is not None and isinstance(c.data, dict) and c.enabled:
            followers[nid] = c
    for i, s in enumerate(sprites):
        nid = nodes.get(i)
        if nid is None:
            continue
        n = g.nodes[nid]
        try:
            _enrich_drawmode(builder, res, n, s, st)
        except Exception as e:
            if rep is not None:
                rep.warn(f"sliced/tiled export of {s.get('path')} failed: {type(e).__name__}: {e}", once_key="vis-sliced")
        if followers:
            fid = next((a for a in g.chain(nid) if a in followers), None)
            if fid is not None:
                fields = follow_camera_fields(followers[fid].data, geom.position(g.world(fid)), ox, oy)
                if fields:
                    s.update(fields)
                    st["parallax"] += 1
    st.update(assign_hk_orders(sprites, layer_index))
    if rep is not None:
        for k in ("sliced", "tiled", "sliced_kept_stretched", "parallax"):
            if st[k]:
                rep.count("vis_" + k, st[k])
    builder.stats["visuals"] = st
    return st


def _enrich_drawmode(builder, res, n, s, st):
    sr = n.find("SpriteRenderer")
    if sr is not None and isinstance(sr.data, dict) and _i(sr.data.get("m_DrawMode"), 0) in (1, 2):
        spd = res.deref_data(sr.data.get("m_Sprite"), sr)
        got = sliced_from_sprite_renderer(sr.data, spd, (_f(s.get("pivotX"), 0.5), _f(s.get("pivotY"), 0.5)))
        if got is None:
            st["sliced_kept_stretched"] += 1
            return
        fields, (ex, ey) = got
        if ex > 1e-6 and ey > 1e-6:
            s["sx"] = round(_f(s.get("sx"), 1.0) / ex, 4)
            s["sy"] = round(_f(s.get("sy"), 1.0) / ey, 4)
        s.update(fields)
        st[fields["drawMode"]] += 1
        return
    tk = next((c for c in n.comps if c.type == "MonoBehaviour" and c.script in (TK2D_SLICED, TK2D_TILED)), None)
    if tk is None or not isinstance(tk.data, dict):
        return
    coll_fn = getattr(res, "collection", None)
    file_fn = getattr(res, "_file", None)
    if coll_fn is None or file_fn is None:
        return
    coll, _co = coll_fn(tk.data.get("collection"), file_fn(tk))
    defs = (coll or {}).get("spriteDefinitions") or []
    sid = _i(tk.data.get("_spriteId"), 0)
    if not 0 <= sid < len(defs):
        return
    si = res.tk2d(tk.data.get("collection"), sid, tk)
    if si is None:
        return
    fields = sliced_from_tk2d(tk.script, tk.data, defs[sid], si.image.size)
    if fields is None:
        st["sliced_kept_stretched"] += 1
        return
    # the builder folded ppu/ppu_y into sy for tk2d; size is explicit now, so undo that fold
    if si.ppu_y and abs(si.ppu_y - si.ppu) > 1e-6:
        s["sy"] = round(_f(s.get("sy"), 1.0) / (si.ppu / si.ppu_y), 4)
    s.update(fields)
    st[fields["drawMode"]] += 1
