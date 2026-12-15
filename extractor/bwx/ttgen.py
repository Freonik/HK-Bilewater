"""TypeTreeGenerator wrapper that repairs the MonoBehaviour header alignment.

TypeTreeGeneratorAPI 0.0.10 (AssetsTools backend) returns the inherited MonoBehaviour fields with the alignment
flag on the wrong nodes (on m_GameObject/m_Script instead of m_Enabled). Unity aligns after the UInt8 m_Enabled, so
with the raw nodes m_Script is read 3 bytes too early (user fields still line up, because both layouts reach m_Name
at offset 28). We copy the meta flags of those header fields from UnityPy's own MonoBehaviour typetree (TPK) for
the game's version, which makes the generated layout byte-identical to Unity's.
"""
import os

from .log import LOG

HEADER = ("m_GameObject", "m_Enabled", "m_Script", "m_Name")


def header_flags(version):
    from UnityPy.enums import ClassIDType
    from UnityPy.helpers.Tpk import get_typetree_node
    from UnityPy.helpers.UnityVersion import UnityVersion
    node = get_typetree_node(ClassIDType.MonoBehaviour, UnityVersion.from_str(version))
    return {c.m_Name: c.m_MetaFlag for c in node.m_Children if c.m_Name in HEADER}


def make_generator_class():
    from UnityPy.helpers.TypeTreeGenerator import TypeTreeGenerator
    from UnityPy.helpers.TypeTreeNode import TypeTreeNode

    class FixedTypeTreeGenerator(TypeTreeGenerator):
        def __init__(self, unity_version, *args, **kwargs):
            super().__init__(unity_version, *args, **kwargs)
            self.bw_flags = header_flags(unity_version)

        def get_nodes_up(self, assembly, fullname):
            key = (assembly, fullname)
            if key in self.cache:
                return self.cache[key]
            asm = assembly if assembly.endswith(".dll") else assembly + ".dll"
            base_nodes = self.get_nodes(asm, fullname)
            nodes = []
            for b in base_nodes:
                flag = b.m_MetaFlag
                if b.m_Level == 1 and b.m_Name in self.bw_flags:
                    flag = self.bw_flags[b.m_Name]
                nodes.append(TypeTreeNode(b.m_Level, b.m_Type, b.m_Name, 0, 0, m_MetaFlag=flag))
            node = TypeTreeNode.from_list(nodes)
            self.cache[key] = node
            return node

    return FixedTypeTreeGenerator


def make_typetree_generator(version, managed_dir):
    """Generator loaded with every .dll of managed_dir (failures per DLL are skipped), or None."""
    if not managed_dir or not os.path.isdir(managed_dir):
        LOG.info("No Managed folder: MonoBehaviours must carry their own typetrees")
        return None
    try:
        g = make_generator_class()(version)
    except BaseException as e:   # ImportError (package missing), RuntimeError (native lib), ...
        if isinstance(e, KeyboardInterrupt):
            raise
        LOG.warning("TypeTreeGenerator unavailable (%s: %s); continuing without it", type(e).__name__, e)
        return None
    ok = bad = 0
    for f in sorted(os.listdir(managed_dir)):
        if not f.lower().endswith(".dll"):
            continue
        try:
            with open(os.path.join(managed_dir, f), "rb") as fh:
                g.load_dll(fh.read())
            ok += 1
        except BaseException as e:
            if isinstance(e, KeyboardInterrupt):
                raise
            bad += 1
            LOG.debug("  TypeTreeGenerator: %s not loaded (%s)", f, type(e).__name__)
    LOG.info("TypeTreeGenerator: %d assemblies loaded (%d skipped)", ok, bad)
    return g if ok else None
