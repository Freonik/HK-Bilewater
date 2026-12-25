"""SceneGraph -> LevelData (dict with the exact JSON field names of mod/src/Pack/PackModel.cs).

Everything here is independent of UnityPy: references (PPtrs) are resolved through a Resolver, so the logic is
unit-tested with hand-made graphs.
"""
import math
import re

from . import geom
from .log import LOG, REPORT

MIN_WIDTH = 29.2
MIN_HEIGHT = 16.6

COLLIDER_TYPES = ("BoxCollider2D", "PolygonCollider2D", "EdgeCollider2D", "CircleCollider2D",
                  "CapsuleCollider2D", "CompositeCollider2D", "TilemapCollider2D")
TK2D_SPRITE_SCRIPTS = ("tk2dSprite", "tk2dSlicedSprite", "tk2dTiledSprite", "tk2dClippedSprite")
TK2D_ANIMATOR_SCRIPTS = ("tk2dSpriteAnimator",)
SCENE_MANAGER_SCRIPTS = ("CustomSceneManager", "SceneManager")
# Silksong class names checked against Silksong.GameLibs 1.2.0-silksong1.0.30000 (Assembly-CSharp reference DLL);
# "BreakableWall" is HK-only and kept for HK-style test scenes. See /home/claude/research/silksong_types.md.
DYNAMIC_SCRIPTS = ("PlayMakerFSM", "Breakable", "BreakableWall", "BreakablePoleSimple", "BreakableObject",
                   "BreakableWithExternalDebris", "BreakableHolder", "BreakablePole", "Gate", "TimelineGate", "TempGate")
MASK_SCRIPTS = ("Unmasker", "Remasker")
HIDDEN_SCRIPTS = ("DeactivateIfPlayerdataFalse",)
MAGGOT_SCRIPTS = ("MaggotRegion",)             # Silksong: infested water (fields surfaceWater, heroMaggotsPrefab, ...)
UNMAGGOT_SCRIPTS = ("UnMaggotRegion",)         # Silksong: clean water that removes maggots (fields surfaceWater, maggotRegion)
BATTLE_SCRIPTS = ("BattleScene",)              # Silksong: BattleScene.waves = List<BattleWave>
BOSS_NAMES = ("Swamp Shaman", "Phantom")       # Groal (Shadow_18 'Battle Scene/Wave 6 - Boss/Swamp Shaman'),
                                               # Phantom (Organ_01 'Boss Scene/Phantom') - hk-fsms favorites/ss.ts

# Silksong GlobalEnums.HazardType (verified enum values, Silksong.GameLibs reference DLL). Which values trigger a
# hazard respawn could NOT be verified (method bodies are stripped): the split below follows the names.
HAZARD_NAMES = {0: "NON_HAZARD", 1: "ENEMY", 2: "SPIKES", 3: "ACID", 4: "LAVA", 5: "PIT", 6: "COAL", 7: "ZAP",
                8: "EXPLOSION", 9: "SINK", 10: "STEAM", 11: "RESPAWN_PIT", 12: "COAL_SPIKES"}
DEFAULT_SPIKE_HAZARDS = (2, 3, 4, 5, 9, 11, 12)    # spikes/acid/lava/pit/sink/respawn pit/coal spikes -> respawn
DEFAULT_DAMAGE_HAZARDS = (0, 1, 6, 7, 8, 10)       # non-hazard/enemy/coal/zap/explosion/steam -> plain damage

WAVE_RE = re.compile(r"^\s*wave\s*[_\- ]?(\d+)", re.I)
BATTLE_RE = re.compile(r"battle", re.I)
SPIKE_RE = re.compile(r"spike|thorn|\bstake\b|spikes|bramble|caltrop", re.I)
PROJECTILE_RE = re.compile(r"projectile|bullet|\bdart\b|\bshot\b|spit|fireball|missile|stake projectile", re.I)
WATER_RE = re.compile(r"water|pool|lake|swamp|\bbile\b|acid|liquid|surface", re.I)
MAGGOT_RE = re.compile(r"maggot|infest|\bbile\b|muck", re.I)
CLEAN_RE = re.compile(r"clean|pure|\bspa\b|bath|hot ?spring", re.I)
EDITOR_RE = re.compile(r"^(debug|editor ?only)\b|\[debug\]|\[editor\]", re.I)
CLONE_RE = re.compile(r"\s*\(Clone\)\s*$")
NUM_SUFFIX_RE = re.compile(r"\s+\((\d+)\)\s*$")
EDITOR_ONLY_TAG = 3


def strip_suffix(name):
    """Unity clone/duplicate suffixes: 'Swamp Muckman (2)' / '... (Clone)' -> 'Swamp Muckman'. Same rule as
    EnemyRegistry.StripSuffix in the mod, applied until stable."""
    t = (name or "").strip()
    while True:
        u = CLONE_RE.sub("", t).strip()
        u = NUM_SUFFIX_RE.sub("", u).strip()
        if u == t:
            return t
        t = u


def parse_wave_number(name):
    m = WAVE_RE.match(name or "")
    return int(m.group(1)) if m else None


class Options:
    def __init__(self, **kw):
        self.terrain_layers = {8}
        self.water_layers = {4}
        self.spike_hazard_types = set(DEFAULT_SPIKE_HAZARDS)
        self.damage_hazard_types = set(DEFAULT_DAMAGE_HAZARDS)
        self.water_default = None                 # None: 'maggot' in Shadow_* scenes, else 'water'
        self.include_dynamic_terrain = False
        self.positive_scale_faces = "left"        # HK convention: an enemy with x-scale +1 faces left
        self.min_width = MIN_WIDTH
        self.min_height = MIN_HEIGHT
        self.boss_names = BOSS_NAMES
        self.circle_segments = 16
        self.sprites = True
        self.tk2d_sprites = True
        self.max_sprites = 20000
        for k, v in kw.items():
            if not hasattr(self, k):
                raise TypeError(f"unknown option {k}")
            setattr(self, k, v)


class Resolver:
    """Interface the builder uses for anything behind a PPtr. Every method may return None."""

    def node_of(self, pptr, comp):
        return None

    def sprite(self, pptr, comp):
        return None

    def tk2d(self, coll_pptr, sprite_id, comp):
        return None

    def material_name(self, pptr, comp):
        return ""

    def sorting_layer(self, layer_id):
        return None

    def deref_data(self, pptr, comp):
        return None


def _num(v, default=0.0):
    try:
        f = float(v)
        return f if math.isfinite(f) else default
    except (TypeError, ValueError):
        return default


def _int(v, default=0):
    try:
        return int(v)
    except (TypeError, ValueError):
        try:
            return int(float(v))
        except (TypeError, ValueError):
            return default


def _bool(v):
    if isinstance(v, str):
        return v.strip().lower() in ("1", "true", "yes")
    try:
        return bool(int(v))
    except (TypeError, ValueError):
        return bool(v)


def _pptr_ok(p):
    if p is None:
        return False
    if isinstance(p, dict):
        return _int(p.get("m_PathID")) != 0
    return bool(getattr(p, "m_PathID", 0))


def _color(d):
    if not isinstance(d, dict):
        return None
    c = [_num(d.get(k, 1.0), 1.0) for k in "rgba"]
    if all(abs(x - 1.0) < 1e-4 for x in c):
        return None
    return [round(max(0.0, min(1.0, x)), 4) for x in c]


def _alpha(d):
    if not isinstance(d, dict):
        return 1.0
    return _num(d.get("a", 1.0), 1.0)


def r4(v):
    return round(float(v), 4)


class LevelBuilder:
    def __init__(self, graph, resolver=None, options=None, sprite_writer=None, report=None):
        self.g = graph
        self.res = resolver or Resolver()
        self.o = options or Options()
        self.writer = sprite_writer
        self.rep = report or REPORT
        self.scene = graph.name
        self.actor_nodes = {}          # type -> node id (first instance), for actor export
        self.scene_manager = None      # Comp of CustomSceneManager
        self.stats = {}

    # ---------------------------------------------------------------- precomputation
    def _prepare(self):
        g = self.g
        self.hidden = set()
        self.masked = set()
        for n in g.nodes.values():
            for c in n.comps:
                if c.type != "MonoBehaviour":
                    continue
                try:
                    if c.script in HIDDEN_SCRIPTS:
                        if c.get("boolName", "x"):
                            self._hide_target(n, c)
                    elif c.script == "TestGameObjectActivator":
                        self._test_activator(n, c)
                    elif c.script in MASK_SCRIPTS:
                        self.masked.add(n.id)
                except Exception as e:      # an odd switch must not cost the room
                    self.rep.warn(f"{c.script} on {g.path(n.id)} ignored: {type(e).__name__}: {str(e)[:120]}",
                                  once_key="switch-failed")
            nm = n.name.lower()
            if nm in ("masks", "mask") or nm.startswith(("msk_", "mask ", "remasker")):
                self.masked.add(n.id)
        try:
            self._water_refs()
        except Exception as e:
            self.maggot_water, self.clean_water = set(), set()
            self.rep.warn(f"maggot/clean water references unreadable: {type(e).__name__}: {str(e)[:120]}")
        # enemies: HealthManager objects (outermost only) + boss by name
        self.enemy_roots = set()
        for n in g.nodes.values():
            if n.has_script("HealthManager") or strip_suffix(n.name) in self.o.boss_names:
                self.enemy_roots.add(n.id)
        outer = set()
        for nid in self.enemy_roots:
            if not any(a in self.enemy_roots for a in g.ancestors(nid)):
                outer.add(nid)
        self.enemy_roots = outer
        self.enemy_parts = set()
        for nid in outer:
            self.enemy_parts.add(nid)
            self.enemy_parts.update(g.descendants(nid))
        # battle waves: (1) BattleScene.waves (list order = wave order, Silksong field), (2) "Wave N" names
        self.wave_index = {}       # wave node id -> 0-based index
        listed_battles = set()
        for n in g.nodes.values():
            bs = next((c for c in n.comps if c.type == "MonoBehaviour" and c.script in BATTLE_SCRIPTS), None)
            if bs is None:
                continue
            waves = bs.get("waves")
            try:
                ids = [self.res.node_of(p, bs) if _pptr_ok(p) else None for p in (waves if isinstance(waves, list) else [])]
            except Exception as e:
                LOG.debug("    BattleScene waves of %s unresolvable: %s", g.path(n.id), e)
                ids = []
            ids = [i for i in ids if i is not None and i in g.nodes]
            if ids:
                listed_battles.add(n.id)
                for i, wid in enumerate(ids):
                    self.wave_index.setdefault(wid, i)
                self.rep.count("waves_from_battlescene", len(ids))
            else:
                self.rep.count("assume_waves_by_name")
                LOG.info("    ASSUMPTION: BattleScene %s has no readable 'waves' list, using 'Wave N' names",
                         g.path(n.id))
        battles = {}
        for n in g.nodes.values():
            num = parse_wave_number(n.name)
            if num is None:
                continue
            battle = next((a for a in g.ancestors(n.id)
                           if BATTLE_RE.search(g.nodes[a].name) or g.nodes[a].has_script("BattleScene")), None)
            if battle is None or battle in listed_battles or n.id in self.wave_index:
                continue
            battles.setdefault(battle, []).append((n.id, num))
        for battle, waves in battles.items():
            base = min(num for _, num in waves)
            for wid, num in waves:
                self.wave_index[wid] = num - base
        if battles:
            LOG.debug("  battle scenes: %s", {g.path(b): sorted(v for _, v in w) for b, w in battles.items()})

    def _hide_target(self, n, c):
        """DeactivateIfPlayerdataFalse: Silksong added `objectToDeactivate` (HK had only boolName). The target is
        hidden when the PPtr resolves; when it is empty the component's own object is hidden (assumption: same as
        HK, method bodies are not public)."""
        tgt = c.get("objectToDeactivate")
        nid = self.res.node_of(tgt, c) if _pptr_ok(tgt) else None
        if nid is not None and nid in self.g.nodes:
            self.hidden.add(nid)
            self.rep.count("hidden_playerdata_target")
            return
        if _pptr_ok(tgt):
            self.rep.count("assume_hidden_target_unresolved")
            LOG.info("    ASSUMPTION: %s.objectToDeactivate unresolved, hiding the object itself", self.g.path(n.id))
        self.hidden.add(n.id)

    def _water_refs(self):
        """SurfaceWaterRegion objects referenced by MaggotRegion/UnMaggotRegion.surfaceWater (Silksong fields)."""
        self.maggot_water, self.clean_water = set(), set()
        for n in self.g.nodes.values():
            for c in n.comps:
                if c.type != "MonoBehaviour" or c.script not in MAGGOT_SCRIPTS + UNMAGGOT_SCRIPTS:
                    continue
                p = c.get("surfaceWater")
                nid = self.res.node_of(p, c) if _pptr_ok(p) else None
                if nid is not None:
                    (self.maggot_water if c.script in MAGGOT_SCRIPTS else self.clean_water).add(nid)

    def _test_activator(self, n, c):
        """TestGameObjectActivator: hide the object its PlayerDataTest leaves off on a fresh save."""
        groups = (c.get("playerDataTest") or {}).get("TestGroups") if isinstance(c.get("playerDataTest"), dict) else None
        ok = _fresh_test(groups)
        off = c.get("deactivateGameObject") if ok else c.get("activateGameObject")
        if _pptr_ok(off):
            nid = self.res.node_of(off, c)
            if nid is not None:
                self.hidden.add(nid)

    def under(self, nid, ids):
        return any(a in ids for a in self.g.chain(nid))

    def visible(self, nid):
        """Active in hierarchy, not hidden by a PlayerData switch, not editor-only."""
        g = self.g
        if not g.active(nid):
            return False
        if self.hidden and self.under(nid, self.hidden):
            return False
        return not self.editor_only(nid)

    def editor_only(self, nid):
        for a in self.g.chain(nid):
            n = self.g.nodes[a]
            if n.tag == EDITOR_ONLY_TAG or EDITOR_RE.search(n.name):
                return True
        return False

    def wave_of(self, nid):
        for a in self.g.chain(nid):
            if a in self.wave_index:
                return self.wave_index[a]
        return -1

    def dynamic(self, nid):
        """Walls whose owner (the object or its parent) runs an FSM or is breakable: they open/move at run time."""
        n = self.g.nodes[nid]
        if n.has_script(*DYNAMIC_SCRIPTS):
            return True
        p = n.parent
        return p is not None and self.g.nodes[p].has_script(*DYNAMIC_SCRIPTS)

    # ---------------------------------------------------------------- colliders
    def collider_shapes(self, nid, c):
        """World shapes of one 2D collider: list of (points, closed)."""
        d = c.data
        if not isinstance(d, dict):
            return []
        m = self.g.world(nid)
        off = geom.vec(d.get("m_Offset"), "xy")
        t = c.type
        seg = self.o.circle_segments
        if t == "BoxCollider2D":
            size = geom.vec(d.get("m_Size"), "xy")
            if size[0] == 0 and size[1] == 0:
                return []
            return [(geom.bake_box(m, off, size, _num(d.get("m_EdgeRadius"))), True)]
        if t == "PolygonCollider2D":
            pts = d.get("m_Points") or {}
            paths = pts.get("m_Paths") if isinstance(pts, dict) else None
            paths = [[geom.vec(p, "xy") for p in path] for path in (paths or [])]
            return [(p, True) for p in geom.bake_polygon_paths(m, off, paths)]
        if t == "EdgeCollider2D":
            # kept as an edge even when it closes on itself (Silksong's terrain "Chunk" loops): an edge collider
            # only collides on its outline, and filling a loop could fill a cave it borders
            pts = [geom.vec(p, "xy") for p in (d.get("m_Points") or [])]
            w = geom.bake_edge(m, off, pts)
            return [(w, False)] if w else []
        if t == "CircleCollider2D":
            p = geom.bake_circle(m, off, _num(d.get("m_Radius")), seg)
            return [(p, True)] if p else []
        if t == "CapsuleCollider2D":
            size = geom.vec(d.get("m_Size"), "xy")
            return [(geom.bake_box(m, off, size), True)] if size[0] or size[1] else []
        if t == "CompositeCollider2D":
            cp = d.get("m_CompositePaths") or {}
            paths = cp.get("m_Paths") if isinstance(cp, dict) else None
            paths = [[geom.vec(p, "xy") for p in path] for path in (paths or [])]
            closed = _int(d.get("m_GeometryType"), 0) == 1      # 0 outlines, 1 polygons
            out = []
            for path in paths:
                w = geom.apply_all(m, [(x + off[0], y + off[1]) for x, y in path])
                if len(w) >= 2:
                    out.append((w if closed else geom.close_loop(w), closed))
            return out
        return []

    @staticmethod
    def used_by_composite(d):
        if not isinstance(d, dict):
            return False
        if _bool(d.get("m_UsedByComposite", 0)):
            return True
        return _int(d.get("m_CompositeOperation"), 0) != 0

    def classify_trigger(self, nid):
        """Role of a trigger collider on node nid: (role, damage, reason)."""
        g = self.g
        n = g.nodes[nid]
        path = g.path(nid)
        if n.has_script("CameraLockArea"):
            return "camera", 1, "CameraLockArea"
        dh = n.find("MonoBehaviour", "DamageHero")
        if dh is not None:
            if any(g.nodes[a].find("Rigidbody2D") is not None for a in g.chain(nid)) or PROJECTILE_RE.search(n.name):
                return "other", 1, "moving/projectile DamageHero"
            dmg = max(1, _int(dh.get("damageDealt", 1), 1))
            ht = dh.get("hazardType")
            hti = _int(ht, -1) if ht is not None else -1
            if ht is None:
                self.rep.count("assume_hazardType_missing")
            self.rep.count(f"hazardType_{hti}")          # histogram in the summary: lets users tune --spike-hazard-types
            if SPIKE_RE.search(path):
                return "spikes", dmg, f"DamageHero named spike (hazardType {hti})"
            if hti in self.o.spike_hazard_types:
                return "spikes", dmg, f"DamageHero hazardType {hti}"
            if hti in self.o.damage_hazard_types or hti < 0:
                return "damage", dmg, f"DamageHero hazardType {hti}"
            self.rep.count("assume_hazardType_unknown")
            self.rep.warn(f"DamageHero with unknown hazardType {hti} -> damage", once_key=f"ht{hti}")
            return "damage", dmg, f"DamageHero hazardType {hti} (unknown)"
        has_un, has_mag = n.has_script(*UNMAGGOT_SCRIPTS), n.has_script(*MAGGOT_SCRIPTS)
        if has_un and has_mag:
            # Real Silksong (first run, Shadow_01/02/18 + the hk-fsms scene dump): the standard "Surface Water Region"
            # prefab carries SurfaceWaterRegion + MaggotRegion + UnMaggotRegion together, everywhere in the game.
            # Which one is live is decided at run time (map zone). Bilewater water is infested -> maggot there.
            role = self.o.water_default or ("maggot" if self.scene.lower().startswith("shadow") else "water")
            self.rep.count(f"water_both_components_{role}")
            return role, 1, f"MaggotRegion+UnMaggotRegion on one object -> {role} (scene)"
        if has_un:
            return "water", 1, "UnMaggotRegion"
        if has_mag:
            return "maggot", 1, "MaggotRegion"
        # With resolved scripts (real Silksong bundles carry typetrees) only the water components decide, plus the
        # Water layer when the name also says "water". Name hints alone matched "Swamp Bounce Pod",
        # "swamp_break_vine" and "Scene Appearance Region - Swamp" on the first real run (false maggot water).
        mbs = [c for c in n.comps if c.type == "MonoBehaviour"]
        resolved = bool(mbs) and all(c.script for c in mbs)   # scripted object whose classes we know: trust them
        if n.has_script("SurfaceWaterRegion"):
            is_water = True
        elif resolved:
            is_water = n.layer in self.o.water_layers and bool(re.search(r"water", n.name, re.I))
            if not is_water and WATER_RE.search(n.name):
                self.rep.count("water_name_hint_ignored")
        else:
            is_water = n.layer in self.o.water_layers or bool(WATER_RE.search(n.name))
        if MAGGOT_RE.search(n.name) and not is_water:
            if resolved:                                  # e.g. "maggot_sack_break" is a breakable, not water
                self.rep.count("maggot_name_hint_ignored")
            else:
                return "maggot", 1, "name hint (maggot)"
        if is_water:
            role, why = self.water_kind(nid)
            return role, 1, why
        if SPIKE_RE.search(n.name) and not n.has_script("TransitionPoint"):
            return "spikes", 1, "name hint (spike, no DamageHero)"
        return "other", 1, "unclassified trigger"

    def water_kind(self, nid):
        """'maggot' or 'water' for a water region, with the reason. Heuristic (documented in README):
        1. a field of the water component whose name contains maggot/infest decides (bool);
        2. a MonoBehaviour named *Maggot*/*Infest* on the object, its ancestors (3 up) or its children -> maggot;
        3. maggot/infest/bile/muck in the names of the object, ancestors (3 up) or children -> maggot;
        4. clean/pure/spa/bath/hot spring in those names -> water;
        5. default: maggot in Bilewater (Shadow_*) scenes, water elsewhere (--water-default overrides)."""
        g = self.g
        n = g.nodes[nid]
        if nid in getattr(self, "clean_water", ()):
            return "water", "UnMaggotRegion.surfaceWater"
        if nid in getattr(self, "maggot_water", ()):
            return "maggot", "MaggotRegion.surfaceWater"
        near = g.chain(nid)[:4] + list(n.children)
        for a in near:                                   # Silksong components on the object / 3 parents / children
            if g.nodes[a].has_script(*UNMAGGOT_SCRIPTS):
                return "water", f"UnMaggotRegion on {g.nodes[a].name!r}"
            if g.nodes[a].has_script(*MAGGOT_SCRIPTS):
                return "maggot", f"MaggotRegion on {g.nodes[a].name!r}"
        for c in n.comps:
            if c.type != "MonoBehaviour" or not isinstance(c.data, dict) or c.script in MAGGOT_SCRIPTS + UNMAGGOT_SCRIPTS:
                continue
            for k, v in c.data.items():                  # only real bool flags (e.g. a float heroMaggotsYPos is no hint)
                if re.search(r"maggot|infest", k, re.I) and isinstance(v, bool):
                    return ("maggot" if v else "water"), f"field {c.script or '?'}.{k}={v}"
        for a in near:
            for c in g.nodes[a].comps:
                if c.type == "MonoBehaviour" and re.search(r"maggot|infest", c.script or "", re.I) \
                        and not re.search(r"un-?maggot", c.script or "", re.I):
                    return "maggot", f"script {c.script} on {g.nodes[a].name!r}"
        names = " / ".join(g.nodes[a].name for a in near)
        if MAGGOT_RE.search(names):
            return "maggot", f"name hint in {names!r}"
        if CLEAN_RE.search(names):
            return "water", f"clean-water name hint in {names!r}"
        default = self.o.water_default or ("maggot" if self.scene.lower().startswith("shadow") else "water")
        self.rep.count(f"water_by_default_{default}")    # visible in the summary: no hint decided these
        LOG.info("    ASSUMPTION: water %s has no MaggotRegion/UnMaggotRegion link -> %s (scene default)",
                 g.path(nid), default)
        return default, f"default for scene ({default})"

    def build_colliders(self):
        out = []
        terrain_shapes = []
        st = {"terrain": 0, "other": 0, "skipped_inactive": 0, "skipped_enemy": 0, "dynamic": 0, "nested_poly": 0,
              "non_trigger_other_layer": 0, "unreadable": 0}
        g = self.g
        for nid, n in g.nodes.items():
            cols = [c for c in n.comps if c.type in COLLIDER_TYPES]
            if not cols:
                continue
            if nid in self.enemy_parts:
                st["skipped_enemy"] += len(cols)
                continue
            if n.has_script("TransitionPoint"):
                continue           # gate triggers are exported as gates
            vis = self.visible(nid)
            for c in cols:
                try:
                    d = c.data
                    if d is None:
                        st["unreadable"] += 1
                        self.rep.warn(f"unreadable {c.type} on {g.path(nid)}: {c.error}", once_key="unreadable-col")
                        continue
                    if not c.enabled:
                        continue
                    if c.type != "CompositeCollider2D" and self.used_by_composite(d):
                        continue
                    if c.type == "TilemapCollider2D":
                        self.rep.warn(f"TilemapCollider2D without composite on {g.path(nid)} (no stored shape)",
                                      once_key="tilemapcol")
                        continue
                    trigger = _bool(d.get("m_IsTrigger", 0))
                    if not vis:
                        st["skipped_inactive"] += 1
                        continue
                    shapes = self.collider_shapes(nid, c)
                    if not shapes:
                        continue
                    path = g.path(nid)
                    if not trigger and n.layer in self.o.terrain_layers:
                        role = "terrain"
                        if self.dynamic(nid) and not self.o.include_dynamic_terrain:
                            role = "other"
                            st["dynamic"] += 1
                        closed_polys = [p for p, closed in shapes if closed]
                        as_edges = c.type == "PolygonCollider2D" and len(closed_polys) > 1 and geom.has_nested_paths(closed_polys)
                        if as_edges:
                            st["nested_poly"] += 1
                        for pts, closed in shapes:
                            if as_edges or not closed:
                                loop = geom.close_loop(pts) if closed else pts
                                out.append(self._col("edge", loop, False, role, 1, path))
                            else:
                                out.append(self._col("poly", pts, False, role, 1, path))
                            if role == "terrain":
                                terrain_shapes.append((pts, closed))
                        st[role] = st.get(role, 0) + len(shapes)
                    elif trigger:
                        role, dmg, why = self.classify_trigger(nid)
                        LOG.debug("    trigger %s -> %s (%s)", path, role, why)
                        for pts, closed in shapes:
                            out.append(self._col("poly" if closed else "edge", pts, True, role, dmg, path))
                        st[role] = st.get(role, 0) + len(shapes)
                    else:
                        st["non_trigger_other_layer"] += 1
                except Exception as e:      # one odd collider must not cost the room
                    st["failed"] = st.get("failed", 0) + 1
                    self.rep.warn(f"collider {c.type} on {g.path(nid)} skipped: {type(e).__name__}: {str(e)[:160]}",
                                  once_key="col-failed")
        self.terrain_shapes = terrain_shapes
        self.stats["colliders"] = st
        return out

    @staticmethod
    def _col(shape, pts, trigger, role, damage, path):
        return {"shape": shape, "points": [[r4(x), r4(y)] for x, y in pts], "trigger": bool(trigger), "role": role,
                "damage": int(damage), "path": path}

    # ---------------------------------------------------------------- gates
    def build_gates(self):
        g = self.g
        gates, names = [], {}
        cands = [nid for nid, n in g.nodes.items() if n.has_script("TransitionPoint")]
        cands.sort(key=lambda nid: (not self.visible(nid), g.path(nid)))
        for nid in cands:
            try:
                n = g.nodes[nid]
                tp = n.find("MonoBehaviour", "TransitionPoint")
                if tp.data is None:
                    self.rep.warn(f"TransitionPoint {g.path(nid)} unreadable: {tp.error}", once_key="tp-unreadable")
                name = n.name
                if name in names:
                    self.rep.warn(f"duplicate gate name {name!r} ({g.path(nid)}) skipped", once_key="dupgate" + name)
                    continue
                if not self.visible(nid):
                    self.rep.warn(f"gate {name!r} is inactive by default; exported anyway", once_key="inactgate" + name)
                shapes = []
                trig = [c for c in n.comps if c.type in COLLIDER_TYPES and isinstance(c.data, dict) and _bool(c.data.get("m_IsTrigger", 0))]
                for c in (trig or [c for c in n.comps if c.type in COLLIDER_TYPES]):
                    shapes += self.collider_shapes(nid, c)
                px, py, _pz = geom.position(g.world(nid))
                bb = geom.bbox(p for pts, _ in shapes for p in pts)
                if bb:
                    x, y, w, h = (bb[0] + bb[2]) / 2, (bb[1] + bb[3]) / 2, max(0.1, bb[2] - bb[0]), max(0.1, bb[3] - bb[1])
                else:
                    x, y, w, h = px, py, 1.0, 4.0
                target = (tp.get("targetScene") or "") if tp.data else ""
                entry = (tp.get("entryPoint") or "") if tp.data else ""
                rx, ry, facing, how = self._respawn(nid, tp, name, x, y, w, h)
                gates.append({"name": name, "x": r4(x), "y": r4(y), "w": r4(w), "h": r4(h),
                              "targetScene": str(target), "entryPoint": str(entry),
                              "respawnX": r4(rx), "respawnY": r4(ry), "respawnFacingRight": bool(facing)})
                names[name] = nid
                LOG.debug("    gate %s -> %s/%s respawn (%.2f, %.2f) via %s", name, target, entry, rx, ry, how)
            except Exception as e:      # one odd gate must not cost the room
                self.rep.warn(f"gate {g.path(nid)} skipped: {type(e).__name__}: {str(e)[:160]}", once_key="gate-failed")
        return gates

    def _respawn(self, nid, tp, name, x, y, w, h):
        g = self.g
        marker = tp.get("respawnMarker") if tp.data else None
        mid = self.res.node_of(marker, tp) if _pptr_ok(marker) else None
        how = "respawnMarker"
        if mid is None or mid not in g.nodes:
            mid = next((d for d in g.descendants(nid) if g.nodes[d].has_script("HazardRespawnMarker")), None)
            how = "child HazardRespawnMarker"
        low = name.lower()
        default_facing = not low.startswith("right")
        if tp.data:
            if _bool(tp.get("alwaysEnterLeft", 0)):
                default_facing = True       # enters from the left side -> walks right
            elif _bool(tp.get("alwaysEnterRight", 0)):
                default_facing = False
        if mid is not None and mid in g.nodes:
            mx, my, _ = geom.position(g.world(mid))
            hrm = g.nodes[mid].find("MonoBehaviour", "HazardRespawnMarker")
            return mx, my, self._marker_facing(hrm, default_facing), how
        # fallback: just inside the gate, dropped onto terrain below
        if low.startswith("left"):
            fx, fy = x + w / 2 + 1.5, y
        elif low.startswith("right"):
            fx, fy = x - w / 2 - 1.5, y
        elif low.startswith("top"):
            fx, fy = x, y - h / 2 - 2.0
        elif low.startswith(("bot", "bottom")):
            fx, fy = x, y + h / 2 + 2.0
        else:
            fx, fy = x, y
        gy = geom.ground_below(fx, fy + 1.0, getattr(self, "terrain_shapes", []))
        if gy is not None:
            fy = gy + 1.0
        self.rep.warn(f"gate {name!r}: no respawn marker, using computed point", once_key="norespawn" + name)
        return fx, fy, default_facing, "computed"

    def _marker_facing(self, hrm, default):
        """Silksong HazardRespawnMarker.respawnFacingDirection (enum None=0, Left=1, Right=2); the bool
        respawnFacingRight is [Obsolete, HideInInspector] there but is still HK's only field."""
        d = hrm.data if hrm is not None and isinstance(hrm.data, dict) else None
        if not d:
            return default
        if "respawnFacingDirection" in d:
            v = _int(d.get("respawnFacingDirection"), 0)
            if v == 1:
                return False
            if v == 2:
                return True
            self.rep.count("respawn_facing_none")       # None: the game keeps the hero's facing -> gate default
            return default
        if "respawnFacingRight" in d:
            return _bool(d.get("respawnFacingRight"))
        return default

    # ---------------------------------------------------------------- enemies
    def build_enemies(self):
        g = self.g
        enemies, boss = [], None
        neg_left = self.o.positive_scale_faces == "left"
        skipped = 0
        for nid in sorted(self.enemy_roots, key=lambda i: g.path(i)):
            try:
                n = g.nodes[nid]
                if self.editor_only(nid):
                    continue
                wave = self.wave_of(nid)
                typ = strip_suffix(n.name)
                if wave < 0 and not self.visible(nid):
                    if typ not in self.o.boss_names:
                        skipped += 1
                        continue
                    # bosses usually start inactive and are switched on by their FSM (e.g. 'Boss Scene/Phantom')
                    self.rep.count("boss_inactive_exported")
                m = g.world(nid)
                x, y, _ = geom.position(m)
                facing = (m[0][0] < 0) if neg_left else (m[0][0] > 0)
                e = {"type": typ, "path": g.path(nid), "x": r4(x), "y": r4(y), "facingRight": bool(facing), "wave": int(wave)}
                if typ in self.o.boss_names:
                    if boss is None:
                        boss = e
                    else:
                        self.rep.warn(f"second boss object {g.path(nid)} ignored", once_key="boss2")
                else:
                    enemies.append(e)
                self.actor_nodes.setdefault(typ, nid)
            except Exception as e:      # one odd enemy must not cost the room
                self.rep.warn(f"enemy {g.path(nid)} skipped: {type(e).__name__}: {str(e)[:160]}", once_key="enemy-failed")
        self.stats["enemies_skipped_inactive"] = skipped
        return enemies, boss

    # ---------------------------------------------------------------- sprites
    def build_sprites(self):
        g = self.g
        out = []
        st = {"sprite_renderer": 0, "tk2d": 0, "failed": 0, "skipped": 0}
        if not self.o.sprites or self.writer is None:
            self.stats["sprites"] = st
            return out
        for nid, n in g.nodes.items():
            if len(out) >= self.o.max_sprites:
                self.rep.warn(f"sprite limit {self.o.max_sprites} reached", once_key="spritelimit")
                break
            rend = [c for c in n.comps if c.type == "SpriteRenderer" or
                    (self.o.tk2d_sprites and c.type == "MonoBehaviour" and c.script in TK2D_SPRITE_SCRIPTS)]
            if not rend:
                continue
            if nid in self.enemy_parts or not self.visible(nid) or (self.masked and self.under(nid, self.masked)):
                st["skipped"] += len(rend)
                continue
            animated = n.has_script(*TK2D_ANIMATOR_SCRIPTS)
            for c in rend:
                try:
                    s = self._sprite_renderer(nid, n, c) if c.type == "SpriteRenderer" else (
                        None if animated else self._tk2d_sprite(nid, n, c))
                except Exception as e:     # never let one sprite kill the scene
                    s = None
                    self.rep.warn(f"sprite {g.path(nid)} failed: {type(e).__name__}: {e}", once_key="spritefail")
                if s is None:
                    st["failed" if c.data is not None and not animated else "skipped"] += 1
                    continue
                out.append(s)
                st["sprite_renderer" if c.type == "SpriteRenderer" else "tk2d"] += 1
        self.stats["sprites"] = st
        return out

    def _place(self, nid, m, si, png, path, color, order, layer_name, flip, extra_sx=1.0, extra_sy=1.0):
        rot, sx, sy = geom.decompose2d(m)
        sx *= extra_sx
        sy *= extra_sy
        if si.ppu_y and abs(si.ppu_y - si.ppu) > 1e-6:
            sy *= si.ppu / si.ppu_y
        x, y, z = geom.position(m)
        return {"png": png, "path": path, "x": r4(x), "y": r4(y), "z": r4(z), "rot": r4(rot), "sx": r4(sx),
                "sy": r4(sy), "ppu": r4(si.ppu), "pivotX": r4(si.pivot[0]), "pivotY": r4(si.pivot[1]),
                "sortingLayer": layer_name, "order": int(order), "color": color, "flipX": bool(flip[0]),
                "flipY": bool(flip[1])}

    def _sprite_renderer(self, nid, n, c):
        d = c.data
        if not isinstance(d, dict) or not c.enabled:
            return None
        sp = d.get("m_Sprite")
        if not _pptr_ok(sp) or _alpha(d.get("m_Color")) <= 0.01:
            return None
        mats = d.get("m_Materials") or []
        if mats and _pptr_ok(mats[0]):
            mn = (self.res.material_name(mats[0], c) or "").lower()
            if "cutout" in mn and "dark" in mn:
                return None
        si = self.res.sprite(sp, c)
        if si is None:
            return None
        png = self.writer.write(si.image, si.name)
        m = self.g.world(nid)
        ex, ey = 1.0, 1.0
        if _int(d.get("m_DrawMode"), 0) in (1, 2):           # sliced / tiled: stretch to m_Size (approximation)
            size = geom.vec(d.get("m_Size"), "xy")
            if size[0] > 0 and size[1] > 0 and si.native[0] > 0 and si.native[1] > 0:
                ex, ey = size[0] / si.native[0], size[1] / si.native[1]
                self.rep.warn("sliced/tiled SpriteRenderer drawn stretched", once_key="sliced")
        layer = self.res.sorting_layer(_int(d.get("m_SortingLayerID"), 0))
        return self._place(nid, m, si, png, self.g.path(nid), _color(d.get("m_Color")), _int(d.get("m_SortingOrder")),
                           layer, (_bool(d.get("m_FlipX", 0)), _bool(d.get("m_FlipY", 0))), ex, ey)

    def _tk2d_sprite(self, nid, n, c):
        d = c.data
        if not isinstance(d, dict) or not c.enabled:
            return None
        coll = d.get("collection")
        if not _pptr_ok(coll) or _alpha(d.get("_color")) <= 0.01:
            return None
        mr = n.find("MeshRenderer")
        if mr is not None and isinstance(mr.data, dict) and not mr.enabled:
            return None
        si = self.res.tk2d(coll, _int(d.get("_spriteId")), c)
        if si is None:
            return None
        png = self.writer.write(si.image, si.name)
        scale = geom.vec(d.get("_scale"), "xyz", 1.0)
        m = geom.matmul(self.g.world(nid), geom.trs((0, 0, 0), (0, 0, 0, 1), scale))
        md = mr.data if mr is not None and isinstance(mr.data, dict) else {}
        layer = self.res.sorting_layer(_int(md.get("m_SortingLayerID"), 0)) if md else None
        return self._place(nid, m, si, png, self.g.path(nid), _color(d.get("_color")), _int(md.get("m_SortingOrder")),
                           layer, (False, False))

    # ---------------------------------------------------------------- bounds
    def tilemap_bounds(self):
        g = self.g
        cands = []
        for nid, n in g.nodes.items():
            c = n.find("MonoBehaviour", "tk2dTileMap")
            if c is not None:
                cands.append((n.name != "TileMap", g.path(nid), nid, c))
        if not cands:
            return None
        cands.sort(key=lambda t: (t[0], t[1]))
        _, _, nid, c = cands[0]
        w, h = _int(c.get("width")), _int(c.get("height"))
        if w <= 0 or h <= 0:
            self.rep.warn(f"tk2dTileMap {g.path(nid)} has no readable width/height ({c.error})", once_key="tm")
            return None
        tsx, tsy = 1.0, 1.0
        data = c.get("data")
        dd = self.res.deref_data(data, c) if _pptr_ok(data) else None
        if isinstance(dd, dict) and isinstance(dd.get("tileSize"), dict):
            tsx, tsy, _ = geom.vec(dd["tileSize"], "xyz", 1.0)
            tsx, tsy = abs(tsx) or 1.0, abs(tsy) or 1.0
            to = geom.vec(dd.get("tileOrigin"), "xyz") if isinstance(dd.get("tileOrigin"), dict) else (0.0, 0.0, 0.0)
            if abs(to[0]) > 1e-3 or abs(to[1]) > 1e-3:      # tk2dTileMapData.tileOrigin (Silksong field) not applied
                self.rep.count("assume_tilemap_origin_ignored")
                LOG.info("    ASSUMPTION: tk2dTileMapData.tileOrigin %s ignored for the room bounds", to[:2])
        elif _pptr_ok(data):
            self.rep.count("assume_tilemap_tile_size_1")
        x0, y0, _ = geom.position(g.world(nid))
        return (x0, y0, x0 + w * tsx, y0 + h * tsy)

    def compute_bounds(self, colliders, gates, enemies, sprites, boss=None):
        tb = self.tilemap_bounds()
        if tb:
            return tb, "tilemap"
        bb = geom.bbox(p for c in colliders if c["role"] == "terrain" for p in c["points"])
        for gt in gates:
            bb = geom.union_bbox(bb, (gt["x"] - gt["w"] / 2, gt["y"] - gt["h"] / 2, gt["x"] + gt["w"] / 2, gt["y"] + gt["h"] / 2))
        if bb:
            # no tilemap: the terrain box is only an estimate, so it also takes in every point the pack places
            # (respawns, enemies, boss); otherwise the validator rejects the room for objects "outside the room"
            pts = [(gt["respawnX"], gt["respawnY"]) for gt in gates] + [(e["x"], e["y"]) for e in enemies]
            if boss:
                pts.append((boss["x"], boss["y"]))
            pb = geom.bbox(pts)
            if pb:
                grown = geom.union_bbox(bb, pb)
                if grown != bb:
                    self.rep.count("bounds_grown_for_objects")
                bb = grown
            return bb, "terrain"
        bb = geom.bbox([(e["x"], e["y"]) for e in enemies] + [(s["x"], s["y"]) for s in sprites])
        if bb:
            return bb, "objects"
        return (0.0, 0.0, self.o.min_width, self.o.min_height), "default"

    # ---------------------------------------------------------------- main
    def build(self):
        self._prepare()
        colliders = self.build_colliders()
        gates = self.build_gates()
        enemies, boss = self.build_enemies()
        sprites = self.build_sprites()
        for nid, n in self.g.nodes.items():
            sm = next((c for c in n.comps if c.type == "MonoBehaviour" and c.script in SCENE_MANAGER_SCRIPTS), None)
            if sm is not None and (self.scene_manager is None or self.visible(nid)):
                self.scene_manager = sm
        (x0, y0, x1, y1), src = self.compute_bounds(colliders, gates, enemies, sprites, boss)
        w, h = x1 - x0, y1 - y0
        ox, oy = x0, y0
        if w < self.o.min_width:
            ox -= (self.o.min_width - w) / 2
            w = self.o.min_width
        if h < self.o.min_height:
            oy -= (self.o.min_height - h) / 2
            h = self.o.min_height
        shift_level(colliders, gates, enemies, boss, sprites, ox, oy)
        level = {"name": self.scene, "width": r4(w), "height": r4(h), "music": None, "sprites": sprites,
                 "colliders": colliders, "gates": gates, "enemies": enemies, "boss": boss}
        # EXTENSION HOOK (owned by bwx/sprites.py): hkOrder, drawMode/size/border, parallax* (optional fields).
        try:
            from . import sprites as _sprites
            _sprites.enrich_level(self, level, ox, oy)
        except Exception as e:  # never lose a room because of an optional feature
            self.stats["visuals_error"] = repr(e)
        # EXTENSION HOOK (owned by bwx/traps.py): optional "traps" list, already in shifted room coordinates.
        try:
            from . import traps as _traps
            level["traps"] = _traps.extract_traps(self, ox, oy, level)
        except ImportError:
            pass
        except Exception as e:  # never lose a room because of an optional feature
            self.stats["traps_error"] = repr(e)
        self.stats["bounds"] = src
        self.stats["shift"] = (r4(-ox), r4(-oy))
        return level


def shift_level(colliders, gates, enemies, boss, sprites, ox, oy):
    """Translate everything by (-ox, -oy) so the room starts at (0, 0)."""
    for c in colliders:
        c["points"] = [[r4(p[0] - ox), r4(p[1] - oy)] for p in c["points"]]
    for gt in gates:
        for kx, ky in (("x", "y"), ("respawnX", "respawnY")):
            gt[kx] = r4(gt[kx] - ox)
            gt[ky] = r4(gt[ky] - oy)
    for e in list(enemies) + ([boss] if boss else []):
        e["x"] = r4(e["x"] - ox)
        e["y"] = r4(e["y"] - oy)
    for s in sprites:
        s["x"] = r4(s["x"] - ox)
        s["y"] = r4(s["y"] - oy)


def _fresh_test(groups):
    """PlayerDataTest evaluated on a fresh save (every bool false, every number 0): any group whose tests all pass.
    Port of 3DSilksong tools/build_room.py _fresh_test (MIT)."""
    if not groups:
        return True
    for grp in groups:
        ok = True
        for t in (grp or {}).get("Tests") or []:
            typ, num = _int(t.get("Type")), _int(t.get("NumType"))
            if typ == 0:
                ok = ok and not _bool(t.get("BoolValue", 0))
            elif typ in (1, 2, 3):
                v = _num(t.get("FloatValue")) if typ == 2 else _int(t.get("IntValue"))
                ok = ok and (0 == v if num == 0 else 0 != v if num == 1 else 0 < v if num == 2 else 0 > v)
            else:
                ok = False
        if ok:
            return True
    return False


# Gates whose TransitionPoint target is switched at run time (Silksong.Benchwarp Benchwarp/Data/BaseGateList.cs,
# "DynamicTargets", commit f0c6c37): the serialized targetScene may name the other variant, so the in-pack partner
# is linked explicitly. Applied only when both scenes are extracted and the gate's own target is not in the pack.
KNOWN_GATE_LINKS = {
    ("Shadow_04", "left1"): ("Dust_09", "right1"),     # Bilewater <-> Exhaust Organ exterior (alt: Dust_Maze_09_entrance)
    ("Dust_09", "right1"): ("Shadow_04", "left1"),     # alt: Dust_Maze_Last_Hall/left1
}


def repair_gate_links(levels, known=None, report=None):
    """Retarget gates that leave the pack although their partner gate is in it. levels: scene -> level dict.
    Order: (1) KNOWN_GATE_LINKS; (2) the unique gate of another extracted scene that targets this gate. Gates whose
    target scene and entry point are already in the pack are left alone. Returns the number of changed gates."""
    known = KNOWN_GATE_LINKS if known is None else known
    rep = report or REPORT
    names = {s: {g.get("name") for g in (lv.get("gates") or [])} for s, lv in levels.items()}
    incoming = {}
    for s, lv in levels.items():
        for g in lv.get("gates") or []:
            incoming.setdefault((g.get("targetScene"), g.get("entryPoint")), []).append((s, g.get("name")))
    changed = 0
    for s, lv in levels.items():
        for g in lv.get("gates") or []:
            t, ep = g.get("targetScene"), g.get("entryPoint")
            if t in levels and ep in names.get(t, ()):
                continue
            new = None
            k = known.get((s, g.get("name")))
            if k and k[0] in levels and k[1] in names[k[0]]:
                new, how = k, "known dynamic-target link"
            else:
                cands = [c for c in incoming.get((s, g.get("name")), []) if c[0] != s]
                if len(cands) == 1:
                    new, how = cands[0], "reverse link"
            if new is None or (t, ep) == new:
                continue
            LOG.info("  gate %s/%s -> %s/%s relinked to %s/%s (%s)", s, g.get("name"), t, ep, new[0], new[1], how)
            rep.count("gate_relinked")
            g["targetScene"], g["entryPoint"] = new
            changed += 1
    return changed
