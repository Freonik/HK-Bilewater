"""Neutral scene graph used by the level builder. Filled from UnityPy (unity_reader.py) or built by hand in tests.

Node ids are opaque hashable values (UnityPy: (assets file name, GameObject path_id)).
"""
from . import geom


class Comp:
    """One component. `type` = Unity class name (SpriteRenderer, BoxCollider2D, MonoBehaviour, ...),
    `script` = MonoScript class name for MonoBehaviours ('' when unknown). `data` = parsed fields (dict), filled
    lazily through `loader` (a callable returning a dict or raising)."""
    __slots__ = ("type", "script", "_data", "loader", "error", "key", "node", "handle")

    def __init__(self, type, script="", data=None, loader=None, key=None, handle=None):
        self.type = type
        self.script = script or ""
        self._data = data
        self.loader = loader
        self.error = None
        self.key = key
        self.node = None
        self.handle = handle      # reader-specific object (UnityPy ObjectReader); never used by the builder

    @property
    def data(self):
        """Parsed field dict, or None when it cannot be read (error kept in .error)."""
        if self._data is None and self.loader is not None and self.error is None:
            try:
                self._data = self.loader()
            except Exception as e:  # missing typetree, unknown layout, unresolvable script...
                self.error = f"{type(e).__name__}: {str(e)[:200]}"
                self._data = None
        return self._data

    def get(self, key, default=None):
        d = self.data
        if not isinstance(d, dict):
            return default
        return d.get(key, default)

    @property
    def enabled(self):
        d = self.data
        if isinstance(d, dict) and "m_Enabled" in d:
            try:
                return bool(int(d["m_Enabled"]))
            except (TypeError, ValueError):
                return bool(d["m_Enabled"])
        return True

    def is_script(self, *names):
        return self.type == "MonoBehaviour" and self.script in names

    def __repr__(self):
        return f"<Comp {self.type}{':' + self.script if self.script else ''}>"


class Node:
    __slots__ = ("id", "name", "layer", "tag", "active_self", "parent", "children", "pos", "quat", "scale", "comps")

    def __init__(self, id, name, layer=0, tag=0, active_self=True, parent=None, pos=(0.0, 0.0, 0.0),
                 quat=(0.0, 0.0, 0.0, 1.0), scale=(1.0, 1.0, 1.0)):
        self.id = id
        self.name = name or ""
        self.layer = int(layer or 0)
        self.tag = int(tag or 0)
        self.active_self = bool(active_self)
        self.parent = parent
        self.children = []
        self.pos = tuple(pos)
        self.quat = tuple(quat)
        self.scale = tuple(scale)
        self.comps = []

    def add(self, comp):
        comp.node = self.id
        self.comps.append(comp)
        return comp

    def find(self, type=None, script=None):
        for c in self.comps:
            if type is not None and c.type != type:
                continue
            if script is not None and c.script != script:
                continue
            return c
        return None

    def find_all(self, type=None, scripts=None):
        out = []
        for c in self.comps:
            if type is not None and c.type != type:
                continue
            if scripts is not None and c.script not in scripts:
                continue
            out.append(c)
        return out

    def has_script(self, *names):
        return any(c.type == "MonoBehaviour" and c.script in names for c in self.comps)

    def __repr__(self):
        return f"<Node {self.name!r}>"


class SceneGraph:
    def __init__(self, name):
        self.name = name
        self.nodes = {}
        self._world = {}
        self._active = {}
        self._path = {}
        self.comp_by_key = {}

    def add(self, node):
        self.nodes[node.id] = node
        return node

    def link(self):
        """Fill children lists from parent ids (call after all nodes are added). Unknown parents become roots."""
        for n in self.nodes.values():
            n.children = []
        for n in self.nodes.values():
            if n.parent is not None and n.parent not in self.nodes:
                n.parent = None
        for n in self.nodes.values():
            if n.parent is not None:
                self.nodes[n.parent].children.append(n.id)
        for n in self.nodes.values():
            for c in n.comps:
                c.node = n.id
                if c.key is not None:
                    self.comp_by_key[c.key] = c
        self._world.clear()
        self._active.clear()
        self._path.clear()
        return self

    def chain(self, nid):
        """[nid, parent, grandparent, ...] (cycle-safe)."""
        out, seen = [], set()
        while nid is not None and nid in self.nodes and nid not in seen:
            seen.add(nid)
            out.append(nid)
            nid = self.nodes[nid].parent
        return out

    def world(self, nid):
        if nid in self._world:
            return self._world[nid]
        ch = self.chain(nid)
        m = geom.IDENTITY
        # compute root-down so every ancestor gets cached too
        for i, a in enumerate(reversed(ch)):
            if a in self._world:
                m = self._world[a]
                continue
            n = self.nodes[a]
            m = geom.matmul(m, geom.trs(n.pos, n.quat, n.scale)) if i else geom.trs(n.pos, n.quat, n.scale)
            self._world[a] = m
        return self._world[nid]

    def active(self, nid):
        """activeInHierarchy: the node and every ancestor are active."""
        if nid in self._active:
            return self._active[nid]
        ok = all(self.nodes[a].active_self for a in self.chain(nid))
        self._active[nid] = ok
        return ok

    def path(self, nid):
        if nid not in self._path:
            self._path[nid] = "/".join(self.nodes[a].name for a in reversed(self.chain(nid)))
        return self._path[nid]

    def ancestors(self, nid):
        return self.chain(nid)[1:]

    def descendants(self, nid):
        out, todo = [], list(self.nodes[nid].children)
        seen = set()
        while todo:
            c = todo.pop()
            if c in seen:
                continue
            seen.add(c)
            out.append(c)
            todo.extend(self.nodes[c].children)
        return out

    def roots(self):
        return [n.id for n in self.nodes.values() if n.parent is None]

    def find_by_name(self, name):
        return [n.id for n in self.nodes.values() if n.name == name]
