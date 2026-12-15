import os
import sys

import pytest

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
EXTRACTOR = os.path.join(REPO, "extractor")
PACKMODEL = os.path.join(REPO, "mod", "src", "Pack", "PackModel.cs")
SAMPLES = "/home/claude/ext/dl"            # UnityPy's own LFS sample bundles (atlas_test, banner_1, char_118_yuki.ab, ...)
WEB_DATA = "/home/claude/ext/dl/web/r/Build/GMD200_Platformer_DA.data"   # public Unity WebGL 2D platformer

for p in (EXTRACTOR, HERE):
    if p not in sys.path:
        sys.path.insert(0, p)


def sample(name):
    p = os.path.join(SAMPLES, name)
    if not os.path.isfile(p):
        pytest.skip(f"sample {p} not available")
    return p


@pytest.fixture(scope="session")
def fake_install(tmp_path_factory):
    import fakegame
    if not fakegame.available():
        pytest.skip("public WebGL build or mcs not available")
    root = tmp_path_factory.mktemp("fakess")
    return fakegame.build(str(root))


@pytest.fixture()
def unity_version():
    """Set UnityPy's fallback version for a test and restore it afterwards."""
    import UnityPy
    old = UnityPy.config.FALLBACK_UNITY_VERSION

    def set_(v):
        UnityPy.config.FALLBACK_UNITY_VERSION = v
    yield set_
    UnityPy.config.FALLBACK_UNITY_VERSION = old
