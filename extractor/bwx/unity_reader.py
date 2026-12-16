"""UnityPy side: read a loaded scene into the neutral SceneGraph and resolve PPtrs for the builder.

UnityPy 1.25.4 APIs used (verified against the installed source):
  ObjectReader: .type.name, .path_id, .assets_file, .parse_as_dict(), .parse_as_object(),
                .parse_monobehaviour_head(), .peek_name(), .byte_size
  PPtr (UnityPy.classes.PPtr): PPtr(m_FileID=, m_PathID=, assetsfile=), .deref(), .deref_parse_as_object()
  SerializedFile: .objects (path_id -> ObjectReader), .name, .externals, ._enable_type_tree
  Sprite (parse_as_object): .image, .m_Rect, .m_Pivot, .m_PixelsToUnits, .m_RD, .m_SpriteAtlas, .m_RenderDataKey
  SpriteAtlas: .m_RenderDataMap ; Texture2D: .image ; MonoScript: .m_ClassName/.m_Namespace/.m_AssemblyName
"""
import collections

from . import sprites as spr
from .builder import Resolver
from .log import LOG, REPORT
from .scene_model import Comp, Node, SceneGraph

# MonoBehaviour field sets that identify a class when its MonoScript cannot be resolved. Every field name below was
# checked against Silksong's serialized fields (Silksong.GameLibs 1.2.0-silksong1.0.30000 reference DLLs,
# /home/claude/research/silksong_types.md). More specific signatures come first.
FIELD_SIGNATURES = (
    ("TransitionPoint", ("targetScene", "entryPoint")),
    ("DamageHero", ("damageDealt", "hazardType")),
    ("HazardRespawnMarker", ("respawnFacingDirection",)),        # Silksong (enum None/Left/Right)
    ("HazardRespawnMarker", ("respawnFacingRight",)),            # HK (still serialized, obsolete, in Silksong)
    ("CameraLockArea", ("cameraXMin", "cameraXMax")),
    ("tk2dSpriteAnimator", ("library", "defaultClipId")),
    ("tk2dSprite", ("collection", "_spriteId")),
    ("tk2dTileMap", ("width", "height", "partitionSizeX")),
    ("CustomSceneManager", ("musicCue", "atmosCue")),
    ("CustomSceneManager", ("musicCue",)),
    ("UnMaggotRegion", ("surfaceWater", "maggotRegion")),
    ("MaggotRegion", ("surfaceWater", "maggotKillEffect")),
    ("SurfaceWaterRegion", ("flowSpeed", "useSpaAnims")),
    ("SurfaceWaterRegion", ("flowSpeed",)),
    ("BattleScene", ("waves", "camLocks")),
    ("BattleWave", ("remainingEnemyToEnd", "activateEnemiesOnStart")),
    ("HealthManager", ("hp", "enemyType", "invincible")),
    ("DeactivateIfPlayerdataFalse", ("boolName", "objectToDeactivate")),
    ("tk2dSpriteCollectionData", ("spriteDefinitions",)),
    ("tk2dSpriteAnimation", ("clips",)),
)
MAX_UNKNOWN_MB_BYTES = 256 * 1024


def classify_fields(fields):
    for name, keys in FIELD_SIGNATURES:
        if all(k in fields for k in keys):
            return name
    return ""


def scene_walk_files(files):
    """Serialized files whose GameObjects form the scene hierarchy. A scene bundle also carries
    '<scene>.sharedAssets', which can hold PREFAB GameObjects referenced by scene scripts (spawners, pools); those
    must stay resolvable but are not part of the room."""
    own = [f for f in files if not str(getattr(f, "name", "")).lower().endswith(".sharedassets")]
    return own or list(files)


def okey(obj):
    return (obj.assets_file.name, obj.path_id)


def pptr_ids(p):
    if p is None:
        return 0, 0
    if isinstance(p, dict):
        return int(p.get("m_FileID", 0) or 0), int(p.get("m_PathID", 0) or 0)
    return int(getattr(p, "m_FileID", 0) or 0), int(getattr(p, "m_PathID", 0) or 0)


def deref(p, owner_file):
    """PPtr dict/object -> ObjectReader, or None. Cross-bundle targets are loaded by the lazy environment."""
    from UnityPy.classes import PPtr
    fid, pid = pptr_ids(p)
    if pid == 0 or owner_file is None:
        return None
    try:
        if fid == 0:
            return owner_file.objects.get(pid)
        return PPtr(m_FileID=fid, m_PathID=pid, assetsfile=owner_file).deref(owner_file)
    except Exception as e:
        LOG.debug("      deref (%s, %s) from %s failed: %s: %s", fid, pid, getattr(owner_file, "name", "?"),
                  type(e).__name__, e)
        return None


def iter_pairs(seq):
    """Unity map/pair serialisation -> (key, value) pairs; accepts tuples, lists and {'first','second'} dicts."""
    for it in seq or []:
        if isinstance(it, (list, tuple)) and len(it) == 2:
            yield it[0], it[1]
        elif isinstance(it, dict) and "first" in it and "second" in it:
            yield it["first"], it["second"]


class UnityScene:
    """Reads one scene bundle (already loaded into `env`) into a SceneGraph."""

    def __init__(self, env, scene_name, scene_files, report=None, script_alias=None):
        self.env = env
        self.name = scene_name
        self.files = scene_files          # SerializedFiles of the scene bundle
        self.rep = report or REPORT
        self.alias = dict(script_alias or {})
        self.script_cache = {}
        self.objs = {}                    # key -> ObjectReader (scene objects)
        self.graph = None
        self.stats = collections.Counter()

    def script_name(self, obj):
        """MonoScript class name of a MonoBehaviour ('' if it cannot be resolved)."""
        try:
            head = obj.parse_monobehaviour_head()
        except Exception as e:
            self.stats["mb_head_failed"] += 1
            LOG.debug("      MB head of %s failed: %s", okey(obj), e)
            return ""
        sp = head.m_Script
        fid, pid = pptr_ids(sp)
        key = (obj.assets_file.name, fid, pid)
        if key in self.script_cache:
            return self.script_cache[key]
        name = ""
        so = deref(sp, obj.assets_file)
        if so is not None:
            try:
                ms = so.parse_as_object()
                name = ms.m_ClassName or ""
            except Exception as e:
                LOG.debug("      MonoScript %s unreadable: %s", key, e)
        if not name:
            self.stats["script_unresolved"] += 1
        name = self.alias.get(name, name)
        self.script_cache[key] = name
        return name

    def _loader(self, obj):
        return lambda: obj.parse_as_dict()

    def build_graph(self):
        g = SceneGraph(self.name)
        gos = []
        for sf in scene_walk_files(self.files):
            if not getattr(sf, "_enable_type_tree", True):
                self.stats["files_without_typetree"] += 1
            for pid, obj in sf.objects.items():
                k = (sf.name, pid)
                self.objs[k] = obj
                if obj.type.name == "GameObject":
                    gos.append(obj)
        tr_to_go = {}
        transforms = {}
        for obj in gos:
            try:
                try:
                    d = obj.parse_as_dict()
                except Exception as e:
                    self.stats["go_unreadable"] += 1
                    LOG.debug("      GameObject %s unreadable: %s", okey(obj), e)
                    continue
                gk = okey(obj)
                node = Node(gk, d.get("m_Name", ""), d.get("m_Layer", 0), d.get("m_Tag", 0), bool(d.get("m_IsActive", 1)))
                for entry in d.get("m_Component") or []:
                    p = entry.get("component") if isinstance(entry, dict) else (entry[1] if isinstance(entry, (list, tuple)) and len(entry) == 2 else None)
                    co = deref(p, obj.assets_file)
                    if co is None:
                        self.stats["component_unresolved"] += 1
                        continue
                    t = co.type.name
                    ck = okey(co)
                    if t in ("Transform", "RectTransform"):
                        tr_to_go[ck] = gk
                        transforms[gk] = co
                        continue
                    script = self.script_name(co) if t == "MonoBehaviour" else ""
                    c = Comp(t, script, loader=self._loader(co), key=ck, handle=co)
                    if t == "MonoBehaviour" and not script and co.byte_size <= MAX_UNKNOWN_MB_BYTES:
                        if isinstance(c.data, dict):
                            guess = classify_fields(c.data)
                            if guess:
                                c.script = self.alias.get(guess, guess)
                                self.stats["script_from_fields"] += 1
                    node.add(c)
                    self.stats["components"] += 1
                g.add(node)
            except Exception as e:      # one odd GameObject must not cost the scene
                self.stats["go_unreadable"] += 1
                LOG.debug("      GameObject %s failed: %s: %s", okey(obj), type(e).__name__, e)
        for gk, tobj in transforms.items():
            try:
                node = g.nodes.get(gk)
                if node is None:
                    continue
                try:
                    t = tobj.parse_as_dict()
                except Exception as e:
                    self.stats["transform_unreadable"] += 1
                    LOG.debug("      Transform of %s unreadable: %s", gk, e)
                    continue
                from .geom import vec
                node.pos = vec(t.get("m_LocalPosition"), "xyz")
                node.quat = vec(t.get("m_LocalRotation"), "xyzw")
                if node.quat == (0.0, 0.0, 0.0, 0.0):
                    node.quat = (0.0, 0.0, 0.0, 1.0)
                node.scale = vec(t.get("m_LocalScale"), "xyz", 1.0)
                fo = deref(t.get("m_Father"), tobj.assets_file)
                if fo is not None:
                    node.parent = tr_to_go.get(okey(fo))
            except Exception as e:
                self.stats["transform_unreadable"] += 1
                LOG.debug("      Transform of %s failed: %s: %s", gk, type(e).__name__, e)
        missing_tr = sum(1 for k in g.nodes if k not in transforms)
        if missing_tr:
            self.stats["go_without_transform"] += missing_tr
        g.link()
        self.graph = g
        self.stats["gameobjects"] = len(g.nodes)
        return g


class UnityResolver(Resolver):
    def __init__(self, scene, sorting_layers=None, report=None):
        self.sc = scene
        self.layers = sorting_layers or {}
        self.rep = report or REPORT
        self.sprite_cache = {}
        self.coll_cache = {}
        self.tex_cache = collections.OrderedDict()
        self.tex_cache_max = 6

    @staticmethod
    def _file(comp):
        h = getattr(comp, "handle", None)
        return getattr(h, "assets_file", None)

    def obj(self, pptr, comp):
        return deref(pptr, self._file(comp))

    def node_of(self, pptr, comp):
        o = self.obj(pptr, comp)
        if o is None:
            return None
        k = okey(o)
        if o.type.name == "GameObject":
            return k
        c = self.sc.graph.comp_by_key.get(k) if self.sc.graph else None
        if c is not None:
            return c.node
        try:
            d = o.parse_as_dict()
            go = deref(d.get("m_GameObject"), o.assets_file)
            return okey(go) if go is not None else None
        except Exception:
            return None

    def sorting_layer(self, layer_id):
        v = self.layers.get(layer_id)
        return v[1] if v else None

    def material_name(self, pptr, comp):
        o = self.obj(pptr, comp)
        if o is None:
            return ""
        try:
            return o.peek_name() or ""
        except Exception:
            try:
                return o.parse_as_dict().get("m_Name", "")
            except Exception:
                return ""

    def deref_data(self, pptr, comp):
        o = self.obj(pptr, comp)
        if o is None:
            return None
        try:
            return o.parse_as_dict()
        except Exception as e:
            LOG.debug("      deref_data failed: %s", e)
            return None

    # -------------------------------------------------------------- Unity Sprite
    def sprite(self, pptr, comp):
        o = self.obj(pptr, comp)
        if o is None:
            self.rep.warn("SpriteRenderer sprite could not be resolved (bundle missing?)", once_key="sprite-deref")
            return None
        k = okey(o)
        if k in self.sprite_cache:
            return self.sprite_cache[k]
        si = None
        try:
            si = sprite_image_from_reader(o)
        except Exception as e:
            self.rep.warn(f"sprite {k} export failed: {type(e).__name__}: {str(e)[:160]}", once_key="sprite-exp")
        self.sprite_cache[k] = si
        return si

    # -------------------------------------------------------------- tk2d
    def collection(self, pptr, owner_file):
        o = deref(pptr, owner_file)
        if o is None:
            return None, None
        k = okey(o)
        if k not in self.coll_cache:
            try:
                self.coll_cache[k] = o.parse_as_dict()
            except Exception as e:
                self.rep.warn(f"tk2d collection {k} unreadable: {type(e).__name__}: {str(e)[:160]}", once_key="coll")
                self.coll_cache[k] = None
        return self.coll_cache[k], o

    def texture_image(self, tex_obj):
        k = okey(tex_obj)
        if k in self.tex_cache:
            self.tex_cache.move_to_end(k)
            return self.tex_cache[k]
        img = tex_obj.parse_as_object().image.convert("RGBA")
        self.tex_cache[k] = img
        while len(self.tex_cache) > self.tex_cache_max:
            self.tex_cache.popitem(last=False)
        return img

    def collection_texture(self, coll, coll_obj, material_id):
        """Atlas image of a tk2d collection: textures[materialId], else the material's _MainTex."""
        f = coll_obj.assets_file
        texs = coll.get("textures") or []
        cand = []                                    # (pptr, file the pptr belongs to)
        if 0 <= material_id < len(texs):
            cand.append((texs[material_id], f))
        mats = coll.get("materials") or []
        if 0 <= material_id < len(mats):
            mo = deref(mats[material_id], f)
            if mo is not None:
                try:
                    md = mo.parse_as_dict()
                    for name, tenv in iter_pairs((md.get("m_SavedProperties") or {}).get("m_TexEnvs")):
                        nm = name.get("name") if isinstance(name, dict) else name
                        if nm == "_MainTex" and isinstance(tenv, dict):
                            cand.append((tenv.get("m_Texture"), mo.assets_file))
                except Exception as e:
                    LOG.debug("      material unreadable: %s", e)
        if not cand and texs:
            cand = [(texs[0], f)]
        for p, owner in cand:
            to = deref(p, owner)
            if to is not None and to.type.name == "Texture2D":
                return self.texture_image(to)
        return None

    def tk2d_image(self, coll_pptr, sprite_id, owner_file, name_hint="tk2d"):
        coll, co = self.collection(coll_pptr, owner_file)
        if not coll:
            return None
        defs = coll.get("spriteDefinitions") or []
        if not (0 <= sprite_id < len(defs)):
            self.rep.warn(f"tk2d sprite id {sprite_id} out of range ({len(defs)})", once_key="tk2drange")
            return None
        sd = defs[sprite_id]
        atlas = self.collection_texture(coll, co, int(sd.get("materialId", 0) or 0))
        if atlas is None:
            self.rep.warn("tk2d atlas texture not found", once_key="tk2datlas")
            return None
        name = sd.get("name") or name_hint
        si = spr.tk2d_sprite_image(sd, atlas, premultiplied=bool(coll.get("premultipliedAlpha")), name=name)
        if si is not None and spr.is_blank(si.image):
            return None
        return si

    def tk2d(self, coll_pptr, sprite_id, comp):
        f = self._file(comp)
        o = deref(coll_pptr, f)
        if o is None:
            self.rep.warn("tk2d collection could not be resolved (bundle missing?)", once_key="coll-deref")
            return None
        k = (okey(o), sprite_id)
        if k in self.sprite_cache:
            return self.sprite_cache[k]
        si = None
        try:
            si = self.tk2d_image(coll_pptr, sprite_id, f)
        except Exception as e:
            self.rep.warn(f"tk2d sprite export failed: {type(e).__name__}: {str(e)[:160]}", once_key="tk2dexp")
        self.sprite_cache[k] = si
        return si


def _atlas_render_data(sp):
    """The render data UnityPy's SpriteHelper.get_image_from_sprite uses: the SpriteAtlas entry (via m_SpriteAtlas,
    else the atlas named by m_AtlasTags[0] in the same file), else m_RD."""
    atlas = None
    try:
        if sp.m_SpriteAtlas:
            atlas = sp.m_SpriteAtlas.deref_parse_as_object()
        elif sp.m_AtlasTags:
            for ob in sp.assets_file.objects.values():
                if ob.type.name == "SpriteAtlas" and ob.peek_name() == sp.m_AtlasTags[0]:
                    atlas = ob.parse_as_object()
                    break
        if atlas is not None:
            return next(v for kk, v in atlas.m_RenderDataMap if kk == sp.m_RenderDataKey)
    except Exception as e:
        LOG.debug("      atlas data for %s: %s", sp.m_Name, e)
    return sp.m_RD


def sprite_image_from_reader(o):
    """Sprite ObjectReader -> SpriteImage padded to the full m_Rect (pivot = m_Pivot, PPU = m_PixelsToUnits)."""
    sp = o.parse_as_object()
    img = sp.image                                  # cropped to the texture rect, top-down (UnityPy SpriteHelper)
    rect = sp.m_Rect
    W, H = float(rect.width), float(rect.height)
    ppu = float(sp.m_PixelsToUnits or 100.0)
    pv = sp.m_Pivot
    pivot = (float(pv.x), float(pv.y)) if pv is not None else (0.5, 0.5)
    sad = _atlas_render_data(sp)
    tr = sad.textureRect
    off = (float(sad.textureRectOffset.x), float(sad.textureRectOffset.y))
    if abs(img.width - float(tr.width)) > 1.5 or abs(img.height - float(tr.height)) > 1.5:
        # UnityPy took its tight-mesh path: the picture spans the mesh's vertex bounds (pivot-relative units)
        try:
            from UnityPy.helpers.MeshHelper import MeshHandler
            mesh = MeshHandler(sp.m_RD, o.version)
            mesh.process()
            xmin = min(v[0] for v in mesh.m_Vertices)
            ymin = min(v[1] for v in mesh.m_Vertices)
            off = (xmin * ppu + pivot[0] * W, ymin * ppu + pivot[1] * H)
        except Exception as e:
            LOG.debug("      tight sprite offset for %s: %s (centering)", sp.m_Name, e)
            off = ((W - img.width) / 2.0, (H - img.height) / 2.0)
    name = sp.m_Name or "sprite"
    return spr.unity_sprite_image(img, W, H, off, pivot, ppu, name=name)


def sorting_layers_from_env(env):
    """uniqueID -> (index, name) from the TagManager in globalgamemanagers (if loaded)."""
    for o in env.objects:
        if o.type.name == "TagManager":
            try:
                d = o.parse_as_dict()
                return {int(l.get("uniqueID", 0)): (i, l.get("name", "")) for i, l in enumerate(d.get("m_SortingLayers") or [])}
            except Exception as e:
                LOG.debug("TagManager unreadable: %s", e)
    return {}


def load_sorting_layers(data_dir):
    """Read sorting layers from <_Data>/globalgamemanagers in a throw-away environment."""
    import os
    import UnityPy
    p = os.path.join(data_dir, "globalgamemanagers")
    if not os.path.isfile(p):
        return {}
    try:
        env = UnityPy.Environment()
        env.load_file(p)
        return sorting_layers_from_env(env)
    except Exception as e:
        LOG.warning("sorting layers unavailable: %s: %s", type(e).__name__, e)
        return {}
