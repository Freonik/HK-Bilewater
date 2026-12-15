import os

import numpy as np
import pytest
from PIL import Image

from bwx import sprites as S
from conftest import sample


def solid(w, h, color=(255, 0, 0, 255)):
    return Image.new("RGBA", (w, h), color)


def test_pad_to_rect_places_crop_bottom_up():
    crop = solid(4, 2)
    full = S.pad_to_rect(crop, 10, 8, 3, 1)      # 3 px from the left, 1 px from the BOTTOM
    assert full.size == (10, 8)
    a = np.asarray(full)
    ys, xs = np.nonzero(a[..., 3])
    assert xs.min() == 3 and xs.max() == 6
    assert ys.min() == 8 - 1 - 2 and ys.max() == 8 - 1 - 1      # PIL rows top-down


def test_pad_noop_when_untrimmed():
    crop = solid(5, 5)
    assert S.pad_to_rect(crop, 5, 5, 0, 0) is not None
    assert S.pad_to_rect(crop, 5, 5, 0, 0).size == (5, 5)


def test_ensure_pivot_inside_keeps_world_placement():
    img = solid(10, 10)
    out, pv = S.ensure_pivot_inside(img, (0.5, 0.5))
    assert out is img and pv == (0.5, 0.5)
    # pivot 5 px left of the image and 20 px above the bottom (10 px above the top)
    out, pv = S.ensure_pivot_inside(img, (-0.5, 2.0))
    assert out.size == (15, 20)
    assert pv[0] == pytest.approx(0.0) and pv[1] == pytest.approx(1.0)
    # the original pixels sit 5 px right of the new pivot and 10..20 px below it: same world offset as before
    a = np.asarray(out)
    ys, xs = np.nonzero(a[..., 3])
    assert xs.min() == 5 and ys.min() == 10 and ys.max() == 19


def test_unity_sprite_image_full_rect_and_pivot():
    crop = solid(4, 4)
    si = S.unity_sprite_image(crop, 16, 8, (2, 2), (0.25, 0.5), 32)
    assert si.image.size == (16, 8)
    assert si.pivot == (0.25, 0.5)
    assert si.ppu == 32
    assert si.native == pytest.approx((0.5, 0.25))


def tk2d_def(positions, uvs, mat=0):
    return {"positions": [{"x": x, "y": y, "z": 0} for x, y in positions],
            "uvs": [{"x": u, "y": v} for u, v in uvs], "materialId": mat}


def test_cut_tk2d_upright():
    atlas = Image.new("RGBA", (64, 64))
    atlas.paste((255, 0, 0, 255), (16, 32, 48, 64))       # texels x 16..48, bottom half (uv y 0..0.5)
    sd = tk2d_def([(-.5, 0), (.5, 0), (-.5, 1), (.5, 1)], [(.25, 0), (.75, 0), (.25, .5), (.75, .5)])
    img, quad, tx, ty = S.cut_tk2d(sd, atlas)
    assert img.size == (32, 32) and quad == (-0.5, 0.0, 0.5, 1.0)
    assert tx == pytest.approx(32) and ty == pytest.approx(32)
    assert img.getpixel((16, 16)) == (255, 0, 0, 255)
    si = S.tk2d_sprite_image(sd, atlas)
    assert si.pivot == pytest.approx((0.5, 0.0))          # origin at bottom centre


def test_cut_tk2d_rotated_packing():
    # atlas holds the sprite rotated 90deg: left half red (sprite's bottom), right half blue (sprite's top)
    atlas = Image.new("RGBA", (32, 32))
    atlas.paste((255, 0, 0, 255), (0, 0, 8, 16))
    atlas.paste((0, 0, 255, 255), (8, 0, 16, 16))
    # sprite local 0..2 x 0..1 (wide); uv: x maps to atlas v (top->down), y maps to atlas u
    pos = [(0, 0), (2, 0), (0, 1), (2, 1)]
    uvs = [(0, 1), (0, 0.5), (0.5, 1), (0.5, 0.5)]
    img, quad, tx, ty = S.cut_tk2d(tk2d_def(pos, uvs), atlas)
    # x: 2 units over 16 texels (8/unit); y: 1 unit over 16 texels (16/unit)
    assert img.size == (16, 16)
    assert tx == pytest.approx(8) and ty == pytest.approx(16)
    a = np.asarray(img)
    assert tuple(a[15, 8]) == (255, 0, 0, 255)            # bottom row red
    assert tuple(a[0, 8]) == (0, 0, 255, 255)             # top row blue
    si = S.tk2d_sprite_image(tk2d_def(pos, uvs), atlas)
    assert si.ppu == pytest.approx(8) and si.ppu_y == pytest.approx(16)
    assert si.native == pytest.approx((2.0, 1.0))


def test_cut_tk2d_rejects_degenerate():
    atlas = Image.new("RGBA", (8, 8))
    assert S.cut_tk2d(tk2d_def([(0, 0), (0, 0), (0, 0)], [(0, 0), (0, 0), (0, 0)]), atlas) is None
    assert S.cut_tk2d({"positions": [], "uvs": []}, atlas) is None


def test_unpremultiply():
    img = Image.new("RGBA", (1, 1), (50, 25, 0, 128))
    out = S.unpremultiply(img).getpixel((0, 0))
    assert out[3] == 128 and abs(out[0] - 100) <= 1 and abs(out[1] - 50) <= 1


def test_png_writer_dedup(tmp_path):
    w = S.PngWriter(str(tmp_path / "sprites"), "sprites")
    a = w.write(solid(3, 3), "rock")
    b = w.write(solid(3, 3), "other name")
    c = w.write(solid(3, 4), "rock")
    assert a == b and a != c
    assert a.startswith("sprites/") and w.written == 2 and w.deduped == 1
    assert os.path.isfile(os.path.join(str(tmp_path), a))
    assert S.safe_name('a/b:c*?"<>|') == "a_b_c"


def test_sprite_padding_on_unitypy_atlas_sample(unity_version):
    """Real SpriteAtlas sample (UnityPy tests): every sprite comes back at its full m_Rect size with its pivot."""
    import UnityPy
    from bwx.unity_reader import sprite_image_from_reader
    unity_version("2018.4.11f1")
    env = UnityPy.load(sample("atlas_test"))
    n = 0
    for o in env.objects:
        if o.type.name != "Sprite":
            continue
        sp = o.parse_as_object()
        si = sprite_image_from_reader(o)
        assert si.image.size == (round(sp.m_Rect.width), round(sp.m_Rect.height))
        assert si.pivot == pytest.approx((sp.m_Pivot.x, sp.m_Pivot.y))
        assert si.ppu == pytest.approx(sp.m_PixelsToUnits)
        # the opaque pixels are where textureRectOffset says (bottom-up)
        a = np.asarray(si.image)[..., 3]
        ys, xs = np.nonzero(a)
        off = sp.m_RD.textureRectOffset
        assert abs(xs.min() - off.x) <= 2
        assert abs((si.image.height - 1 - ys.max()) - off.y) <= 2
        n += 1
    assert n == 7
