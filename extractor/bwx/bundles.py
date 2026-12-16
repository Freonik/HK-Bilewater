"""Bundle indexing (CAB name -> bundle file, scene name -> bundle file) and an Environment that loads the bundle
owning a missing CAB on demand.

The index only reads each bundle's header + directory (a few KB), not its data, so indexing ~2000 Silksong bundles
takes seconds. It is cached in <out>/.bw_index.json (keyed by file size + mtime).
"""
import io
import json
import ntpath
import os
import re
import struct
import time

from .log import LOG

INDEX_VERSION = 2


class BundleHeaderError(Exception):
    pass


def _read_cstr(fh, limit=256):
    buf = bytearray()
    while len(buf) < limit:
        c = fh.read(1)
        if not c:
            raise BundleHeaderError("unexpected end of file in header string")
        if c == b"\0":
            return buf.decode("utf-8", "replace")
        buf += c
    raise BundleHeaderError("header string too long")


def read_bundle_directory(path):
    """Directory node names of a UnityFS bundle without decompressing its data blocks.
    Returns (signature, engine_version, [node path, ...]). Raises BundleHeaderError for non-UnityFS files."""
    from UnityPy.helpers import CompressionHelper
    with open(path, "rb") as fh:
        size = os.fstat(fh.fileno()).st_size
        sig = _read_cstr(fh, 16)
        if sig != "UnityFS":
            raise BundleHeaderError(f"signature {sig!r} is not UnityFS")
        (fmt,) = struct.unpack(">I", fh.read(4))
        _player = _read_cstr(fh)
        engine = _read_cstr(fh)
        _total, csize, usize, flags = struct.unpack(">qIII", fh.read(20))
        if fmt >= 7:
            pos = fh.tell()
            fh.seek((pos + 15) // 16 * 16)
        if csize <= 0 or csize > 64 * 1024 * 1024 or usize > 256 * 1024 * 1024:
            raise BundleHeaderError("implausible block info size")
        if flags & 0x80:          # kArchiveBlocksInfoAtTheEnd
            fh.seek(size - csize)
        raw = fh.read(csize)
        comp = flags & 0x3F
        if comp not in CompressionHelper.DECOMPRESSION_MAP:
            raise BundleHeaderError(f"unsupported block info compression {comp}")
        data = CompressionHelper.DECOMPRESSION_MAP[comp](raw, usize)
    r = io.BytesIO(bytes(data))
    r.read(16)                                       # uncompressed data hash
    (nblocks,) = struct.unpack(">i", r.read(4))
    if nblocks < 0 or nblocks > 10_000_000:
        raise BundleHeaderError("implausible block count")
    r.read(10 * nblocks)
    (nnodes,) = struct.unpack(">i", r.read(4))
    if nnodes < 0 or nnodes > 100_000:
        raise BundleHeaderError("implausible node count")
    nodes = []
    for _ in range(nnodes):
        r.read(20)                                   # offset (q), size (q), flags (I)
        buf = bytearray()
        while True:
            c = r.read(1)
            if not c:
                raise BundleHeaderError("truncated directory")
            if c == b"\0":
                break
            buf += c
        nodes.append(buf.decode("utf-8", "replace"))
    return sig, engine, nodes


def read_bundle_directory_unitypy(path):
    """Slow fallback: let UnityPy open the file and list its inner file names."""
    import UnityPy
    env = UnityPy.Environment()
    f = env.load_file(path)
    names = list(getattr(f, "files", {}) or {})
    return "UnityPy", getattr(f, "version_engine", ""), names


def simplify(name):
    """Same normalisation UnityPy uses for CAB lookup (basename, lower case; UnityPy also strips nothing else)."""
    n = name.replace("\\", "/")
    if n.startswith("archive:/"):
        n = n[9:]
    return ntpath.basename(n.rsplit("/", 1)[-1]).lower()


RES_EXT = (".ress", ".resource", ".ress.split0")
SCENE_NODE_RE = re.compile(r"^BuildPlayer-(.+?)(\.sharedAssets)?$", re.I)
HASH_SUFFIX_RE = re.compile(r"_[0-9a-f]{16,64}$", re.I)


class BundleIndex:
    def __init__(self, root):
        self.root = root
        self.entries = {}        # rel path -> {"size","mtime","nodes","engine","error"}
        self.cab_owner = {}      # simplified cab name -> rel path
        self.scene_by_node = {}  # scene name (as in BuildPlayer-<name>) -> rel path

    # ------------------------------------------------------------------ build
    @staticmethod
    def list_bundles(root):
        out = []
        for dp, _dn, fs in os.walk(root):
            for f in fs:
                if f.lower().endswith(".bundle"):
                    out.append(os.path.join(dp, f))
        out.sort()
        return out

    def build(self, cache_path=None, progress=True):
        t0 = time.time()
        cached = {}
        if cache_path and os.path.isfile(cache_path):
            try:
                with open(cache_path, "r", encoding="utf-8") as fh:
                    c = json.load(fh)
                if c.get("version") == INDEX_VERSION and os.path.normcase(c.get("root", "")) == os.path.normcase(self.root):
                    cached = c.get("entries", {})
            except Exception as e:  # corrupt cache: rebuild
                LOG.debug("index cache unreadable (%s), rebuilding", e)
        paths = self.list_bundles(self.root)
        fresh = 0
        for i, p in enumerate(paths):
            rel = os.path.relpath(p, self.root).replace("\\", "/")
            try:
                st = os.stat(p)
            except OSError:
                continue
            e = cached.get(rel)
            if not e or e.get("size") != st.st_size or abs(e.get("mtime", 0) - st.st_mtime) > 1e-3:
                e = {"size": st.st_size, "mtime": st.st_mtime}
                try:
                    _sig, eng, nodes = read_bundle_directory(p)
                except Exception as ex1:
                    try:
                        _sig, eng, nodes = read_bundle_directory_unitypy(p)
                    except Exception as ex2:
                        eng, nodes = "", []
                        e["error"] = f"{type(ex1).__name__}: {ex1} / {type(ex2).__name__}: {ex2}"
                e["engine"], e["nodes"] = eng, nodes
                fresh += 1
            self.entries[rel] = e
            if progress and (i + 1) % 250 == 0:
                LOG.info("  indexed %d/%d bundles", i + 1, len(paths))
        self._derive()
        if cache_path:
            try:
                with open(cache_path, "w", encoding="utf-8") as fh:
                    json.dump({"version": INDEX_VERSION, "root": self.root, "entries": self.entries}, fh)
            except OSError as e:
                LOG.debug("could not write index cache: %s", e)
        errs = sum(1 for e in self.entries.values() if e.get("error"))
        LOG.info("Indexed %d bundles (%d re-read, %d unreadable) in %.1fs; %d CABs, %d scene bundles",
                 len(self.entries), fresh, errs, time.time() - t0, len(self.cab_owner), len(self.scene_by_node))
        return self

    def _derive(self):
        self.cab_owner.clear()
        self.scene_by_node.clear()
        for rel, e in self.entries.items():
            for n in e.get("nodes", []):
                s = simplify(n)
                if s.endswith(RES_EXT):
                    continue
                self.cab_owner.setdefault(s, rel)
                m = SCENE_NODE_RE.match(ntpath.basename(n))
                if m and not m.group(2):
                    self.scene_by_node.setdefault(m.group(1), rel)

    # ------------------------------------------------------------------ queries
    def path(self, rel):
        return os.path.join(self.root, rel.replace("/", os.sep))

    def find_scene(self, scene):
        """Bundle (rel path) of a scene: by its BuildPlayer-<scene> node (exact, then case-insensitive), then by file
        name (basename == scene, optionally followed by a hash suffix)."""
        return self.find_scene_how(scene)[0]

    def find_scene_how(self, scene):
        """(rel path or None, how): how = 'node' (BuildPlayer-<scene> inside the bundle) or 'filename' (fallback:
        3DSilksong documents scenes_scenes_scenes/<lower-case scene>.bundle, not verified on the user's install)."""
        if scene in self.scene_by_node:
            return self.scene_by_node[scene], "node"
        low = scene.lower()
        for k, v in self.scene_by_node.items():
            if k.lower() == low:
                return v, "node"
        best = None
        for rel in self.entries:
            base = os.path.basename(rel)[:-len(".bundle")].lower()
            stem = HASH_SUFFIX_RE.sub("", base)
            if stem == low or base == low:
                if best is None or "scene" in rel.lower():
                    best = rel
        return best, ("filename" if best else None)

    def scenes_with_prefix(self, prefixes):
        """Scene names (from BuildPlayer nodes, else from file names of scene-looking bundles) starting with any of
        the prefixes (case-insensitive)."""
        pl = [p.lower() for p in prefixes]
        names = set(k for k in self.scene_by_node if any(k.lower().startswith(p) for p in pl))
        if not names:
            for rel in self.entries:
                if "scene" not in rel.lower():
                    continue
                base = HASH_SUFFIX_RE.sub("", os.path.basename(rel)[:-len(".bundle")])
                if any(base.lower().startswith(p) for p in pl):
                    names.add(base)
        return sorted(names, key=natural_key)

    def owner_of(self, cab_name):
        return self.cab_owner.get(simplify(cab_name))

    def bundles_matching(self, pattern):
        rx = re.compile(pattern, re.I)
        return [rel for rel in self.entries if rx.search(rel)]


def natural_key(s):
    return [int(t) if t.isdigit() else t.lower() for t in re.split(r"(\d+)", s)]


def make_lazy_env(index, data_dir, typetree_generator=None):
    """UnityPy Environment that, when a PPtr points into a CAB that is not loaded yet, loads the bundle owning it
    (from the index) before falling back to UnityPy's own lookup in env.path (= the game's _Data folder, which
    resolves player files such as globalgamemanagers.assets)."""
    import UnityPy
    from UnityPy.environment import simplify_name

    class LazyEnvironment(UnityPy.Environment):
        def __init__(self):
            super().__init__(path=data_dir or os.getcwd())
            self.bw_index = index
            self.bw_loaded = set()
            self.bw_failed = set()

        def load_bundle_rel(self, rel, dependency=True):
            if rel in self.bw_loaded:
                return True
            if rel in self.bw_failed:
                return False
            p = self.bw_index.path(rel)
            try:
                # str path: UnityPy opens it itself and keeps the stream for lazy reads of uncompressed data
                f = self.load_file(p, is_dependency=dependency)
                if f is None:
                    raise FileNotFoundError(p)
                self.bw_loaded.add(rel)
                LOG.debug("    loaded bundle %s", rel)
                return True
            except Exception as e:
                self.bw_failed.add(rel)
                LOG.warning("    could not load bundle %s: %s: %s", rel, type(e).__name__, e)
                return False

        def find_file(self, name, is_dependency=True):
            simple = simplify_name(name)
            cab = self.get_cab(simple)
            if cab:
                return cab
            if self.bw_index is not None:
                rel = self.bw_index.owner_of(simple)
                if rel and self.load_bundle_rel(rel, dependency=True):
                    cab = self.get_cab(simple)
                    if cab:
                        return cab
            return super().find_file(name, is_dependency=is_dependency)

    env = LazyEnvironment()
    if typetree_generator is not None:
        env.typetree_generator = typetree_generator
    return env
