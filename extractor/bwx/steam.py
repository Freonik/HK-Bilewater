"""Locate the user's Hollow Knight: Silksong install (Steam app 1030300) and its *_Data folder."""
import os
import re
import sys

APP_ID = "1030300"
GAME_DIR = "Hollow Knight Silksong"
DEFAULT_UNITY = "6000.0.50f1"


def parse_vdf(text):
    """Minimal Valve KeyValues (text VDF) parser -> nested dicts. Handles quoted/unquoted tokens, escapes and //
    comments. Duplicate keys: the last one wins."""
    tokens = []
    i, n = 0, len(text)
    while i < n:
        c = text[i]
        if c in " \t\r\n":
            i += 1
        elif c == "/" and i + 1 < n and text[i + 1] == "/":
            while i < n and text[i] != "\n":
                i += 1
        elif c in "{}":
            tokens.append(c)
            i += 1
        elif c == '"':
            i += 1
            buf = []
            while i < n and text[i] != '"':
                if text[i] == "\\" and i + 1 < n:
                    nx = text[i + 1]
                    buf.append({"n": "\n", "t": "\t", "\\": "\\", '"': '"'}.get(nx, "\\" + nx))
                    i += 2
                else:
                    buf.append(text[i])
                    i += 1
            i += 1
            tokens.append(("s", "".join(buf)))
        else:
            j = i
            while j < n and text[j] not in " \t\r\n{}\"":
                j += 1
            tokens.append(("s", text[i:j]))
            i = j

    def parse_obj(pos):
        out = {}
        while pos < len(tokens):
            t = tokens[pos]
            if t == "}":
                return out, pos + 1
            if t == "{":          # malformed: value without key
                _, pos = parse_obj(pos + 1)
                continue
            key = t[1]
            pos += 1
            if pos >= len(tokens):
                break
            v = tokens[pos]
            if v == "{":
                val, pos = parse_obj(pos + 1)
            elif v == "}":
                out[key] = ""
                return out, pos + 1
            else:
                val = v[1]
                pos += 1
            out[key] = val
        return out, pos

    return parse_obj(0)[0]


def library_folders(steam_root):
    """Steam library roots listed in <steam>/steamapps/libraryfolders.vdf (new and old formats) + the root itself."""
    libs = [steam_root]
    for rel in (("steamapps", "libraryfolders.vdf"), ("config", "libraryfolders.vdf")):
        p = os.path.join(steam_root, *rel)
        if not os.path.isfile(p):
            continue
        try:
            with open(p, "r", encoding="utf-8", errors="replace") as fh:
                data = parse_vdf(fh.read())
        except Exception:          # unreadable or malformed (Steam writes it while running): ignore this file
            continue
        root = data.get("libraryfolders") or data.get("LibraryFolders") or {}
        if not isinstance(root, dict):
            continue
        for k, v in root.items():
            if not k.isdigit():
                continue
            path = v.get("path") if isinstance(v, dict) else v
            if isinstance(path, str) and path:
                libs.append(path)
    seen, out = set(), []
    for lib in libs:
        key = os.path.normcase(os.path.normpath(lib))
        if key not in seen:
            seen.add(key)
            out.append(lib)
    return out


def _registry_steam_paths():
    out = []
    if not sys.platform.startswith("win"):
        return out
    try:
        import winreg
    except ImportError:
        return out
    for hive, key, value in ((winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam", "SteamPath"),
                             (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                             (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Valve\Steam", "InstallPath")):
        try:
            with winreg.OpenKey(hive, key) as k:
                v, _ = winreg.QueryValueEx(k, value)
                if v:
                    out.append(os.path.normpath(str(v)))
        except OSError:
            pass
    return out


def default_steam_roots():
    roots = []
    if sys.platform.startswith("win"):
        for env in ("ProgramFiles(x86)", "ProgramFiles"):
            base = os.environ.get(env)
            if base:
                roots.append(os.path.join(base, "Steam"))
        for drive in "CDEFGH":
            roots += [f"{drive}:\\Steam", f"{drive}:\\SteamLibrary", f"{drive}:\\Program Files (x86)\\Steam",
                      f"{drive}:\\Games\\Steam", f"{drive}:\\Games\\SteamLibrary"]
    else:
        home = os.path.expanduser("~")
        roots += [os.path.join(home, ".steam", "steam"), os.path.join(home, ".local", "share", "Steam"),
                  os.path.join(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"),
                  os.path.join(home, "Library", "Application Support", "Steam")]
    return roots


def candidates_in_library(lib):
    """Install folders of Silksong inside one Steam library (appmanifest installdir first)."""
    out = []
    sa = os.path.join(lib, "steamapps")
    acf = os.path.join(sa, f"appmanifest_{APP_ID}.acf")
    if os.path.isfile(acf):
        try:
            with open(acf, "r", encoding="utf-8", errors="replace") as fh:
                st = parse_vdf(fh.read()).get("AppState", {})
            d = st.get("installdir") if isinstance(st, dict) else None
            if isinstance(d, str) and d:
                out.append(os.path.join(sa, "common", d))
        except Exception:
            pass
    out.append(os.path.join(sa, "common", GAME_DIR))
    return out


def find_data_dir(install):
    """The *_Data folder (contains globalgamemanagers) of an install folder, or None. Accepts the _Data folder
    itself and the Game Pass layout (<install>/Content)."""
    if install and os.path.isfile(install):      # the user pointed at the .exe (or another file) of the install
        install = os.path.dirname(os.path.abspath(install))
    if not install or not os.path.isdir(install):
        return None
    if os.path.isfile(os.path.join(install, "globalgamemanagers")):
        return install
    for d in (install, os.path.join(install, "Content")):
        if not os.path.isdir(d):
            continue
        try:
            names = sorted(os.listdir(d))
        except OSError:
            continue
        # prefer the game's own data folder name
        names.sort(key=lambda n: (n != GAME_DIR + "_Data", n))
        for n in names:
            p = os.path.join(d, n)
            if n.endswith("_Data") and os.path.isfile(os.path.join(p, "globalgamemanagers")):
                return p
    return None


def non_steam_candidates():
    """Default install folders of the other PC stores (Xbox app / Game Pass, GOG), Windows only."""
    out = []
    if sys.platform.startswith("win"):
        for drive in "CDEFGH":
            out += [f"{drive}:\\XboxGames\\{GAME_DIR}", f"{drive}:\\GOG Games\\{GAME_DIR}",
                    f"{drive}:\\Program Files (x86)\\GOG Galaxy\\Games\\{GAME_DIR}"]
    return out


def auto_detect(log=None):
    """Search registry/libraryfolders/default paths (then Xbox/GOG defaults). Returns the install folder or None."""
    tried = []
    roots = _registry_steam_paths() + default_steam_roots()
    seen = set()
    for root in roots:
        try:
            if not os.path.isdir(root):
                continue
            libs = library_folders(root)
        except Exception as e:            # odd registry value / unreadable vdf: try the next root
            if log:
                log.debug("Steam root %r skipped: %s", root, e)
            continue
        for lib in libs:
            for cand in candidates_in_library(lib):
                key = os.path.normcase(os.path.normpath(cand))
                if key in seen:
                    continue
                seen.add(key)
                tried.append(cand)
                if find_data_dir(cand):
                    if log:
                        log.info("Found Silksong: %s", cand)
                    return cand
    for cand in non_steam_candidates():
        tried.append(cand)
        try:
            if find_data_dir(cand):
                if log:
                    log.info("Found Silksong (not Steam): %s", cand)
                return cand
        except Exception:
            continue
    if log:
        log.debug("Auto-detect tried: %s", tried)
    return None


VERSION_RE = re.compile(rb"(?:20\d\d|6\d{3})\.\d+\.\d+[abfp]\d+")


def unity_version(data_dir, default=DEFAULT_UNITY):
    """Engine version string from the globalgamemanagers header (the bundles themselves say 0.0.0)."""
    v = unity_version_found(data_dir)
    return v if v else default


def unity_version_found(data_dir):
    """The version string found in globalgamemanagers, or None (then the 6000.0.50f1 default is an assumption)."""
    p = os.path.join(data_dir, "globalgamemanagers")
    try:
        with open(p, "rb") as fh:
            head = fh.read(400000)
    except OSError:
        return None
    m = VERSION_RE.search(head)
    return m.group().decode("ascii") if m else None


def bundle_root(data_dir):
    """StreamingAssets/aa/<platform> folder with the Addressables bundles, else StreamingAssets, else None."""
    sa = os.path.join(data_dir, "StreamingAssets")
    aa = os.path.join(sa, "aa")
    if os.path.isdir(aa):
        for plat in ("StandaloneWindows64", "StandaloneWindows", "StandaloneLinux64", "StandaloneOSX"):
            p = os.path.join(aa, plat)
            if os.path.isdir(p):
                return p
        for n in sorted(os.listdir(aa)):
            p = os.path.join(aa, n)
            if os.path.isdir(p):
                return p
        return aa
    return sa if os.path.isdir(sa) else None
