"""sprites.enrich_level: HK-safe draw order, sliced/tiled sprites, FollowCamera parallax."""
import math

import pytest
from PIL import Image

from bwx import builder as B
from bwx import sprites as S
from bwx.log import Report
from bwx.scene_model import Comp, Node, SceneGraph
from bwx.sprites import PngWriter, SpriteImage


def pptr(pid):
    return {"m_FileID": 0, "m_PathID": pid}


def node(g, nid, name, parent=None, pos=(0, 0, 0), scale=(1, 1, 1), comps=()):
    n = Node(nid, name, 0, 0, True, parent, pos, (0, 0, 0, 1), scale)
    for c in comps:
        n.add(c)
    g.add(n)
    return n


class R(B.Resolver):
    def __init__(self, sprites=None, data=None, layers=None):
        self.sprites = sprites or {}
        self.data = data or {}
        self.layers = layers or {}

    def sprite(self, p, comp):
        return self.sprites.get(p["m_PathID"])

    def deref_data(self, p, comp):
        return self.data.get(p["m_PathID"])

    def sorting_layer(self, layer_id):
        v = self.layers.get(layer_id)
        return v[1] if v else None


def build(g, res, tmp_path, **opts):
    g.link()
    b = B.LevelBuilder(g, res, B.Options(min_width=1, min_height=1, **opts), PngWriter(str(tmp_path / "s"), "s"), Report())
    lv = b.build()
    sx, sy = b.stats["shift"]
    return lv, b, -sx, -sy


# ------------------------------------------------------------------------------------------------ draw order
def test_sort_band_rule():
    assert S.sort_band(5.0, None) == "back"
    assert S.sort_band(0.0, "Default") == "back"           # gameplay plane: behind the hero
    assert S.sort_band(-0.01, None) == "back"              # within Z_EPS
    assert S.sort_band(-2.0, None) == "front"
    assert S.sort_band(-2.0, "Far BG 2") == "back"          # sorting layer beats depth (Silksong sorts layer first)
    assert S.sort_band(3.0, "Foreground") == "front"
    assert S.sort_band(3.0, "Far FG") == "front"
    assert S.sort_band(-1.0, "Mid BG") == "back"
    assert S.sort_band(1.0, "Immediate FG") == "front"
    assert S.sort_band(1.0, "Vignette") == "front"
    assert S.sort_band(-1.0, "Tiles") == "front"


def test_assign_hk_orders_keeps_silksong_order_within_bands():
    sp = [{"z": 10, "sortingLayer": "Far BG 2", "order": 0},
          {"z": 5, "sortingLayer": "Far BG 1", "order": 3},
          {"z": 5, "sortingLayer": "Far BG 1", "order": -1},
          {"z": 0, "sortingLayer": "Default", "order": 50},
          {"z": 0.3, "sortingLayer": "Default", "order": 50},       # same key: HK's z sort decides, like Unity's
          {"z": -3, "sortingLayer": "Default", "order": -7},
          {"z": 2, "sortingLayer": "Foreground", "order": 0},
          {"z": -1, "sortingLayer": None, "order": 900}]
    li = {"Far BG 2": 1, "Far BG 1": 2, "Default": 5, "Foreground": 9}
    st = S.assign_hk_orders(sp, li)
    o = [s["hkOrder"] for s in sp]
    assert all(x < 0 for x in o[:5]) and all(x > 0 for x in o[5:])
    assert o[0] < o[2] < o[1] < o[3]                 # layer index, then order in layer
    assert o[3] == o[4] == -1                         # nearest back key -> -1
    assert o[5] == 1 and o[7] == 2 and o[6] == 3      # (5,-7) < (5,900) (no layer = Default) < (9,0)
    assert st["back"] == 5 and st["front"] == 3


def test_hk_order_limit():
    sp = [{"z": 1, "order": i} for i in range(30000)]
    S.assign_hk_orders(sp)
    assert min(s["hkOrder"] for s in sp) == -S.HK_ORDER_LIMIT
    assert max(s["hkOrder"] for s in sp) == -1


# ------------------------------------------------------------------------------------------------ sliced / tiled
def sprite_asset(w=64, h=32, ppu=32, pivot=(0.5, 0.5), border=(4, 2, 6, 8)):
    return {"m_Rect": {"x": 0, "y": 0, "width": w, "height": h}, "m_PixelsToUnits": ppu,
            "m_Pivot": {"x": pivot[0], "y": pivot[1]},
            "m_Border": {"x": border[0], "y": border[1], "z": border[2], "w": border[3]}}


def test_sliced_from_sprite_renderer():
    d = {"m_DrawMode": 1, "m_Size": {"x": 6, "y": 3}}
    fields, (ex, ey) = S.sliced_from_sprite_renderer(d, sprite_asset(), (0.5, 0.5))
    assert fields == {"drawMode": "sliced", "size": [6, 3], "border": [4, 2, 6, 8]}
    assert (ex, ey) == pytest.approx((3.0, 3.0))              # native 2 x 1 units
    d["m_DrawMode"] = 2
    assert S.sliced_from_sprite_renderer(d, sprite_asset(), (0.5, 0.5))[0]["drawMode"] == "tiled"
    # simple sprites, missing size or asset: nothing
    assert S.sliced_from_sprite_renderer({"m_DrawMode": 0, "m_Size": {"x": 1, "y": 1}}, sprite_asset(), None) is None
    assert S.sliced_from_sprite_renderer({"m_DrawMode": 1, "m_Size": {"x": 0, "y": 1}}, sprite_asset(), None) is None
    assert S.sliced_from_sprite_renderer(d, None, None) is None


def test_sliced_rejected_when_png_was_padded_for_pivot():
    """A pivot outside the rect grows the PNG (ensure_pivot_inside): the border would no longer match the pixels."""
    asset = sprite_asset(pivot=(-0.5, 0.5))
    si = S.unity_sprite_image(Image.new("RGBA", (64, 32), (255, 0, 0, 255)), 64, 32, (0, 0), (-0.5, 0.5), 32)
    assert si.image.size == (96, 32)                          # padded by 32 px on the left
    d = {"m_DrawMode": 1, "m_Size": {"x": 6, "y": 3}}
    assert S.sliced_from_sprite_renderer(d, asset, si.pivot) is None
    asset_ok = sprite_asset(pivot=(0.25, 0.0))
    si2 = S.unity_sprite_image(Image.new("RGBA", (64, 32)), 64, 32, (0, 0), (0.25, 0.0), 32)
    assert S.sliced_from_sprite_renderer(d, asset_ok, si2.pivot) is not None


def test_tk2d_anchor_pivot_port():
    assert S.tk2d_anchor_pivot(0, 10, 10) == (0.0, 0.0)          # LowerLeft
    assert S.tk2d_anchor_pivot(4, 10, 20) == (0.5, 0.5)          # MiddleCenter
    assert S.tk2d_anchor_pivot(4, 11, 21) == pytest.approx((5 / 11, 10 / 21))   # half truncated to whole pixels
    assert S.tk2d_anchor_pivot(8, 10, 10) == (1.0, 1.0)          # UpperRight
    assert S.tk2d_anchor_pivot(2, 10, 10) == (1.0, 0.0)          # LowerRight
    assert S.tk2d_anchor_pivot(6, 10, 10) == (0.0, 1.0)          # UpperLeft
    assert S.tk2d_anchor_pivot(99, 10, 10) == (0.0, 0.0)


def tk2d_def(x0, x1, y0, y1, texel=(1 / 32, 1 / 32)):
    return {"positions": [{"x": x0, "y": y0}, {"x": x1, "y": y0}, {"x": x0, "y": y1}, {"x": x1, "y": y1}],
            "texelSize": {"x": texel[0], "y": texel[1]}}


def test_sliced_from_tk2d():
    d = {"_dimensions": {"x": 320, "y": 64}, "_anchor": 4, "borderLeft": 0.25, "borderRight": 0.25,
         "borderTop": 0.5, "borderBottom": 0.125}
    f = S.sliced_from_tk2d("tk2dSlicedSprite", d, tk2d_def(0, 1, 0, 1), (32, 32))
    assert f["drawMode"] == "sliced" and f["size"] == pytest.approx([10.0, 2.0])
    assert (f["pivotX"], f["pivotY"]) == (0.5, 0.5)
    assert f["border"] == [8.0, 4.0, 8.0, 16.0]                  # fraction of the quad * PNG pixels (l, b, r, t)
    t = S.sliced_from_tk2d("tk2dTiledSprite", dict(d, _anchor=0), tk2d_def(-0.5, 0.5, 0, 1), (32, 32))
    assert t["drawMode"] == "tiled" and t["border"] == [0.0, 0.0, 0.0, 0.0] and (t["pivotX"], t["pivotY"]) == (0, 0)
    # origin outside the quad: the PNG was padded -> not convertible
    assert S.sliced_from_tk2d("tk2dSlicedSprite", d, tk2d_def(1, 2, 0, 1), (32, 32)) is None
    assert S.sliced_from_tk2d("tk2dSprite", d, tk2d_def(0, 1, 0, 1), (32, 32)) is None
    assert S.sliced_from_tk2d("tk2dSlicedSprite", dict(d, _dimensions={"x": 0, "y": 1}), tk2d_def(0, 1, 0, 1), (32, 32)) is None


# ------------------------------------------------------------------------------------------------ parallax
def test_follow_camera_fields():
    fc = {"followX": 1, "offsetX": 2.0, "followY": 0, "offsetY": 0.0, "clampToRange": 0}
    f = S.follow_camera_fields(fc, (12.0, 7.0, 3.0), 2.0, 1.0)
    assert f == {"parallax": [1.0, 0.0], "parallaxAnchor": [8.0, 6.0]}     # (12 - 2 - 2, 7 - 0 - 1)
    fc.update(clampToRange=1, xRange={"x": 10.0, "y": 20.0})
    f = S.follow_camera_fields(fc, (12.0, 7.0, 3.0), 2.0, 1.0)
    assert f["parallaxRange"][:2] == [-2.0, 8.0] and f["parallaxRange"][2] < -1e5
    assert S.follow_camera_fields({"followX": 0, "followY": 0}, (0, 0, 0), 0, 0) is None
    assert S.follow_camera_fields(None, (0, 0, 0), 0, 0) is None


# ------------------------------------------------------------------------------------------------ end to end
def test_enrich_level_end_to_end(tmp_path):
    img = Image.new("RGBA", (64, 32), (10, 200, 10, 255))
    si = SpriteImage(img, 32.0, (0.5, 0.5), name="plank")
    g = SceneGraph("Shadow_99")
    terrain = Comp("BoxCollider2D", data={"m_Size": {"x": 40, "y": 2}, "m_Offset": {"x": 0, "y": 0}, "m_Enabled": 1})
    node(g, "ground", "Ground", pos=(105, 49, 0), comps=[terrain]).layer = 8
    node(g, "pl", "Plank", pos=(110, 52, 0), comps=[
        Comp("SpriteRenderer", data={"m_Enabled": 1, "m_Sprite": pptr(9), "m_DrawMode": 1, "m_Size": {"x": 6, "y": 3},
                                     "m_SortingLayerID": 3, "m_SortingOrder": 2})])
    node(g, "dup", "Plank", pos=(120, 52, -2), comps=[
        Comp("SpriteRenderer", data={"m_Enabled": 1, "m_Sprite": pptr(9), "m_SortingLayerID": 0, "m_SortingOrder": 0})])
    fc = Comp("MonoBehaviour", "FollowCamera", data={"m_Enabled": 1, "followX": 1, "offsetX": 0.0, "followY": 1,
                                                     "offsetY": 1.0, "clampToRange": 0})
    node(g, "fog", "Fog Holder", pos=(100, 60, 4), comps=[fc])
    node(g, "fs", "Fog", parent="fog", pos=(1, 0, 0), comps=[
        Comp("SpriteRenderer", data={"m_Enabled": 1, "m_Sprite": pptr(9), "m_SortingLayerID": 7, "m_SortingOrder": 0})])
    res = R(sprites={9: si}, data={9: sprite_asset(64, 32, 32, (0.5, 0.5), (4, 4, 4, 4))},
            layers={0: (2, "Default"), 3: (3, "Tiles"), 7: (0, "Far BG 1")})
    lv, b, ox, oy = build(g, res, tmp_path)
    # LevelBuilder.build already ran enrich_level (extension hook); a second call must be a no-op.
    st = b.stats["visuals"]
    assert S.enrich_level(b, lv, ox, oy) is st
    sp = {s["path"] + str(s["z"]): s for s in lv["sprites"]}
    plank = sp["Plank0.0"]
    assert plank["sx"] == pytest.approx(1.0) and plank["sy"] == pytest.approx(1.0)   # drawMode replaces the stretch
    assert plank["drawMode"] == "sliced" and plank["size"] == [6, 3] and plank["border"] == [4, 4, 4, 4]
    assert "drawMode" not in sp["Plank-2.0"]                      # same path, other node (matched by position)
    fog = sp["Fog Holder/Fog4.0"]
    assert fog["parallax"] == [1.0, 1.0]
    assert fog["parallaxAnchor"] == pytest.approx([100 - ox, 59 - oy])
    assert "parallax" not in plank
    # draw order: fog (Far BG 1) and the plank (z 0) behind, the z -2 plank in front
    assert fog["hkOrder"] < plank["hkOrder"] < 0 < sp["Plank-2.0"]["hkOrder"]
    assert st["sliced"] == 1 and st["parallax"] == 1
    assert b.stats["visuals"] is st


def test_enrich_tk2d_sliced_end_to_end(tmp_path):
    """tk2dSlicedSprite through the real UnityResolver (duck-typed UnityPy objects)."""
    import types
    from bwx.unity_reader import UnityResolver

    class FF:
        name = "CAB-x"

        def __init__(self):
            self.objects = {}

    class FO:
        def __init__(self, f, pid, tname, data=None, image=None):
            self.assets_file, self.path_id = f, pid
            self.type = types.SimpleNamespace(name=tname)
            self._d, self._i = data, image
            f.objects[pid] = self

        def parse_as_dict(self):
            return self._d

        def parse_as_object(self):
            return types.SimpleNamespace(image=self._i)

    f = FF()
    FO(f, 10, "Texture2D", image=Image.new("RGBA", (32, 32), (255, 0, 0, 255)))
    sdef = {"name": "panel", "materialId": 0, "texelSize": {"x": 1 / 32, "y": 1 / 32},
            "positions": [{"x": 0, "y": 0, "z": 0}, {"x": 1, "y": 0, "z": 0}, {"x": 0, "y": 1, "z": 0}, {"x": 1, "y": 1, "z": 0}],
            "uvs": [{"x": 0, "y": 0}, {"x": 1, "y": 0}, {"x": 0, "y": 1}, {"x": 1, "y": 1}]}
    FO(f, 11, "MonoBehaviour", data={"spriteDefinitions": [sdef], "textures": [pptr(10)], "materials": [],
                                     "premultipliedAlpha": False})
    g = SceneGraph("Shadow_98")
    h = types.SimpleNamespace(assets_file=f)
    ts = Comp("MonoBehaviour", "tk2dSlicedSprite", data={"m_Enabled": 1, "collection": pptr(11), "_spriteId": 0,
                                                         "_dimensions": {"x": 128, "y": 64}, "_anchor": 0,
                                                         "borderLeft": 0.25, "borderRight": 0.25, "borderTop": 0.25,
                                                         "borderBottom": 0.25}, handle=h)
    node(g, "p", "Panel", pos=(3, 3, 1), comps=[ts])
    g.link()
    res = UnityResolver(types.SimpleNamespace(graph=g))
    lv, b, ox, oy = build(g, res, tmp_path)
    assert len(lv["sprites"]) == 1
    S.enrich_level(b, lv, ox, oy)
    s = lv["sprites"][0]
    assert s["drawMode"] == "sliced" and s["size"] == pytest.approx([4.0, 2.0])
    assert s["border"] == [8.0, 8.0, 8.0, 8.0] and (s["pivotX"], s["pivotY"]) == (0.0, 0.0)
    assert s["hkOrder"] == -1
