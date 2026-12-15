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
