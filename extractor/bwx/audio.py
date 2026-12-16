"""Music: MusicCue (CustomSceneManager.musicCue / battle FSM cues) -> AudioClips -> PCM16 WAV.

Everything is best-effort: any failure (FMOD missing, unknown codec, unresolvable cue) is a warning, never fatal.
"""
import io
import re
import struct
import wave

import numpy as np

from .log import LOG, REPORT
from .unity_reader import deref, okey

BOSS_CUE_EXACT = ("Enemy Battle Grind",)          # bilewater.md §1.8: Groal applies this cue on Fight Start
BOSS_HINT_RE = re.compile(r"groal|swamp ?shaman|battle ?grind|cut ?through|boss|battle|arena|fight", re.I)
AREA_HINT_RE = re.compile(r"bilewater|swamp|shadow", re.I)


# ------------------------------------------------------------------------------------------------ WAV handling
def read_wav(data):
    """RIFF WAV bytes -> (int16 ndarray [frames, channels], sample_rate). Supports PCM 8/16/24/32 and float32."""
    if data[:4] != b"RIFF" or data[8:12] != b"WAVE":
        raise ValueError("not a RIFF/WAVE file")
    pos, fmt, raw, fmt_body = 12, None, None, b""
    while pos + 8 <= len(data):
        cid, size = data[pos:pos + 4], struct.unpack("<I", data[pos + 4:pos + 8])[0]
        body = data[pos + 8:pos + 8 + size]
        if cid == b"fmt ":
            fmt = struct.unpack("<HHIIHH", body[:16])
            fmt_body = body
        elif cid == b"data":
            raw = body
        pos += 8 + size + (size & 1)
    if fmt is None or raw is None:
        raise ValueError("WAV without fmt/data chunk")
    tag, ch, rate, _br, _ba, bits = fmt
    if tag == 0xFFFE:                         # WAVE_FORMAT_EXTENSIBLE: sub-format GUID starts at byte 24
        tag = struct.unpack("<H", fmt_body[24:26])[0] if len(fmt_body) >= 26 else 1
    ch = max(1, ch)
    if tag == 3 and bits == 32:
        a = np.frombuffer(raw[: len(raw) // 4 * 4], dtype="<f4")
        a = np.clip(a * 32767.0, -32768, 32767).astype(np.int16)
    elif tag == 1 and bits == 16:
        a = np.frombuffer(raw[: len(raw) // 2 * 2], dtype="<i2").astype(np.int16)
    elif tag == 1 and bits == 8:
        a = ((np.frombuffer(raw, dtype=np.uint8).astype(np.int16) - 128) << 8).astype(np.int16)
    elif tag == 1 and bits == 24:
        b = np.frombuffer(raw[: len(raw) // 3 * 3], dtype=np.uint8).reshape(-1, 3)
        a = ((b[:, 2].astype(np.int16) << 8) | b[:, 1].astype(np.int16)).astype(np.int16)
    elif tag == 1 and bits == 32:
        a = (np.frombuffer(raw[: len(raw) // 4 * 4], dtype="<i4") >> 16).astype(np.int16)
    else:
        raise ValueError(f"unsupported WAV format tag {tag} / {bits} bits")
    n = len(a) // ch
    return a[: n * ch].reshape(n, ch), int(rate)


def write_wav(samples, rate):
    """int16 ndarray [frames, channels] -> PCM16 WAV bytes."""
    samples = np.asarray(samples, dtype=np.int16)
    if samples.ndim == 1:
        samples = samples.reshape(-1, 1)
    bio = io.BytesIO()
    with wave.open(bio, "wb") as w:
        w.setnchannels(samples.shape[1])
        w.setsampwidth(2)
        w.setframerate(int(rate))
        w.writeframes(samples.astype("<i2").tobytes())
    return bio.getvalue()


def mix(tracks):
    """Sum several (samples, rate) tracks (same rate) into one, padding to the longest and keeping the peak in range.
    Tracks with another sample rate than the first are dropped."""
    if not tracks:
        raise ValueError("nothing to mix")
    rate = tracks[0][1]
    use = [t for t in tracks if t[1] == rate]
    ch = max(t[0].shape[1] for t in use)
    n = max(t[0].shape[0] for t in use)
    acc = np.zeros((n, ch), dtype=np.int64)
    for s, _r in use:
        if s.shape[1] < ch:
            s = np.repeat(s[:, :1], ch, axis=1)
        acc[: s.shape[0]] += s
    peak = int(np.abs(acc).max()) if acc.size else 0
    if peak > 32767:
        acc = acc * (32767.0 / peak)
    return np.clip(acc, -32768, 32767).astype(np.int16), rate


# ------------------------------------------------------------------------------------------------ Unity side
def walk_pptrs(value, depth=0):
    """Yield every PPtr-looking dict {'m_FileID','m_PathID'} inside a parsed typetree value."""
    if depth > 40:
        return
    if isinstance(value, dict):
        if "m_PathID" in value and "m_FileID" in value and len(value) <= 3:
            if value.get("m_PathID"):
                yield value
            return
        for v in value.values():
            yield from walk_pptrs(v, depth + 1)
    elif isinstance(value, (list, tuple)):
        for v in value:
            yield from walk_pptrs(v, depth + 1)


def mb_name(obj):
    try:
        return obj.parse_monobehaviour_head().m_Name or ""
    except Exception:
        return ""


def mb_script(obj):
    try:
        head = obj.parse_monobehaviour_head()
        so = deref(head.m_Script, obj.assets_file)
        return so.parse_as_object().m_ClassName if so is not None else ""
    except Exception:
        return ""


def cue_clips(cue_obj):
    """AudioClip ObjectReaders of a MusicCue, in channel order (channelInfos first; else every AudioClip PPtr)."""
    try:
        d = cue_obj.parse_as_dict()
    except Exception as e:
        REPORT.warn(f"music cue {mb_name(cue_obj)!r} unreadable: {type(e).__name__}: {str(e)[:120]}", once_key="cueread")
        return []
    src = d.get("channelInfos") if isinstance(d.get("channelInfos"), list) else d
    out, seen = [], set()
    for p in walk_pptrs(src):
        o = deref(p, cue_obj.assets_file)
        if o is not None and o.type.name == "AudioClip" and okey(o) not in seen:
            seen.add(okey(o))
            out.append(o)
    return out


def clip_tracks(clip_obj):
    """AudioClip -> list of (int16 samples, rate) (one per FMOD subsound). Raises on decoding failure."""
    clip = clip_obj.parse_as_object()
    samples = clip.samples                      # UnityPy: FSB5 -> WAV via fmod_toolkit (float -> int16)
    out = []
    for name, data in samples.items():
        if not name.lower().endswith(".wav"):
            raise ValueError(f"clip {clip.m_Name!r} is {name.rsplit('.', 1)[-1]}, not decodable to WAV here")
        out.append(read_wav(data))
    if not out:
        raise ValueError(f"clip {clip.m_Name!r} produced no samples")
    return out


def cue_to_wav(cue_obj, layers="main"):
    """MusicCue -> PCM16 WAV bytes (layers 'main' = first channel only, 'all' = mix of every channel)."""
    clips = cue_clips(cue_obj)
    if not clips:
        raise ValueError(f"music cue {mb_name(cue_obj)!r} references no AudioClip")
    use = clips[:1] if layers == "main" else clips
    tracks = []
    for c in use:
        tracks.extend(clip_tracks(c)[:1])
    s, rate = mix(tracks) if len(tracks) > 1 else tracks[0]
    return write_wav(s, rate), [c.parse_as_object().m_Name for c in use]


def scene_cue(builder, resolver):
    """MusicCue ObjectReader of the scene's CustomSceneManager.musicCue (or None)."""
    sm = builder.scene_manager
    if sm is None or not isinstance(sm.data, dict):
        return None
    return resolver.obj(sm.get("musicCue"), sm)


def boss_cue_candidates(builder, resolver):
    """MusicCues referenced by PlayMakerFSMs of the boss, its ancestors and its battle scene (ApplyMusicCue)."""
    g = builder.g
    boss_nid = next((nid for nid in builder.enemy_roots
                     if any(n == g.nodes[nid].name or n == g.nodes[nid].name.split(" (")[0] for n in builder.o.boss_names)), None)
    if boss_nid is None:
        return []
    chain = g.chain(boss_nid)
    top = chain[-1]
    for a in chain:
        if re.search(r"battle", g.nodes[a].name, re.I):
            top = a
    nodes = set(chain) | {top} | set(g.descendants(top))
    found, seen = [], set()
    for nid in nodes:
        for c in g.nodes[nid].comps:
            if c.type != "MonoBehaviour" or c.script not in ("PlayMakerFSM",):
                continue
            d = c.data
            if not isinstance(d, dict):
                continue
            for p in walk_pptrs(d):
                o = resolver.obj(p, c)
                if o is None or o.type.name != "MonoBehaviour" or okey(o) in seen:
                    continue
                seen.add(okey(o))
                if mb_script(o) == "MusicCue":
                    found.append((mb_name(o), o))
    return found


def pick_boss_cue(cands, area_name=None):
    for exact in BOSS_CUE_EXACT:
        for n, o in cands:
            if n == exact:
                return n, o
    hinted = [(n, o) for n, o in cands if BOSS_HINT_RE.search(n) and n != area_name]
    if hinted:
        return hinted[0]
    rest = [(n, o) for n, o in cands if n != area_name]
    return rest[0] if rest else (None, None)


def search_cue_bundles(index, env_factory, names_exact=BOSS_CUE_EXACT, hint=BOSS_HINT_RE, limit=40):
    """Fallback: open audio cue bundles (file name contains 'audiocue' / 'musiccue') and look for MusicCue
    objects by name. Returns (name, ObjectReader, env) or (None, None, None). The env must be kept alive."""
    rels = index.bundles_matching(r"audiocue|musiccue|music_cue")
    rels.sort(key=lambda r: (0 if re.search(r"battle|boss", r, re.I) else 1, r))
    best = (None, None, None)
    for rel in rels[:limit]:
        env = env_factory()
        if not env.load_bundle_rel(rel, dependency=False):
            continue
        for o in env.objects:
            if o.type.name != "MonoBehaviour":
                continue
            n = mb_name(o)
            if not n:
                continue
            if n in names_exact and mb_script(o) in ("MusicCue", ""):
                LOG.info("  boss music cue %r found in %s", n, rel)
                return n, o, env
            if best[0] is None and hint.search(n) and mb_script(o) == "MusicCue":
                best = (n, o, env)
    return best


# ------------------------------------------------------------------------------------------------ actor sound effects
# Best effort: every AudioClip reachable from the actor's components (AudioSource.m_audioClip, PlayMakerFSM action
# parameters and variables, Silksong AudioEvent / RandomAudioClipTable fields, ...) is collected with a "context":
# the dict keys and the 'name' strings (FSM state names, ScriptableObject names) on the way to it, plus the node and
# clip names. The context picks a key (SOUND_KEYS, first match wins); the rest keep a key made from the clip name.
SOUND_KEYS = (
    ("death", re.compile(r"death|\bdie\b|dying|\bdead\b|\bkill(ed)?\b|burst|explode|pop\b", re.I)),
    ("roar", re.compile(r"roar|scream|shriek|shout|yell|howl|battle ?cry|taunt", re.I)),
    ("spit", re.compile(r"spit|vomit|puke|shoot|\bshot\b|fire(ball)?|projectile|bullet|blob|glob", re.I)),
    ("hit", re.compile(r"\bhit\b|hurt|damage|pain|\bimpact\b|stun|flinch|invincible|block", re.I)),
    ("attack", re.compile(r"attack|slash|swipe|lunge|charge|bite|strike|stab|swing|slam|smash|dive|pounce|grab|swallow|suck", re.I)),
    ("jump", re.compile(r"jump|leap|hop\b|launch", re.I)),
    ("land", re.compile(r"\bland(ing)?\b|thud", re.I)),
    ("splash", re.compile(r"splash|swim|water|submerge|emerge|surface|bubble|plop", re.I)),
    ("step", re.compile(r"step|foot|walk|run\b|crawl|scuttle", re.I)),
    ("alert", re.compile(r"alert|notice|startle|wake|spot", re.I)),
    ("idle", re.compile(r"idle|ambient|buzz|loop|fly\b|wing|flap|hum\b|breath|growl|chatter", re.I)),
)
GENERIC_CONTEXT = {"clip", "clips", "audioclip", "audio", "m_audioclip", "value", "obj", "objectparams",
                   "unityobjectparams", "fsm", "states", "actiondata", "fsmvariables", "objectvariables", "data",
                   "variants", "array", "m_name", "name", "fsmobjectparams", "fsmobject", "monobehaviour", "playmakerfsm",
                   "audiosource", "m_audioclip"}
MAX_SOUNDS = 16          # per actor
MAX_VARIANTS = 4         # death, death_2, death_3, death_4
MAX_SECONDS = 12.0       # longer clips are music/ambience loops, not effects
MAX_DEREF = 400          # PPtrs followed per actor (ScriptableObject tables included)
SKIP_PPTR_KEYS = {"m_GameObject", "m_Script", "m_Father", "m_Children", "m_PrefabInstance", "m_PrefabAsset",
                  "m_CorrespondingSourceObject", "m_PrefabParentObject", "m_PrefabInternal", "m_Material",
                  "m_Materials", "m_Sprite", "m_Mesh", "collection", "library", "spriteCollection"}
_KEY_SAFE_RE = re.compile(r"[^a-z0-9_]+")
_CAMEL_RE = re.compile(r"(?<=[a-z])(?=[A-Z])")
_SEP_RE = re.compile(r"[_\-.\d]+")


def walk_pptrs_ctx(value, ctx=(), depth=0):
    """Yield (pptr, context tuple) for every PPtr in a parsed typetree value. Context = dict keys and 'name'/'m_Name'
    string values along the way (FSM state names, action names, table names)."""
    if depth > 40:
        return
    if isinstance(value, dict):
        if "m_PathID" in value and "m_FileID" in value and len(value) <= 3:
            if value.get("m_PathID"):
                yield value, ctx
            return
        here = ctx
        for nk in ("name", "m_Name", "stateName", "eventName"):
            nv = value.get(nk)
            if isinstance(nv, str) and nv:
                here = here + (nv,)
        for k, v in value.items():
            if k in SKIP_PPTR_KEYS:
                continue
            if isinstance(v, (dict, list, tuple)):
                yield from walk_pptrs_ctx(v, here + (str(k),), depth + 1)
    elif isinstance(value, (list, tuple)):
        for v in value:
            yield from walk_pptrs_ctx(v, ctx, depth + 1)


def classify_sound(words):
    """Context words (iterable of str) -> sound key, or None. Specific words first: the clip's own name decides
    before field/state names (callers pass the clip name first)."""
    for w in words:
        w = _CAMEL_RE.sub(" ", w or "")
        w = _SEP_RE.sub(" ", w)                      # Silksong clip names: enemy_hit_01, HitReaction
        for key, rx in SOUND_KEYS:
            if rx.search(w):
                return key
    return None


# Windows device names: "con.wav", "aux.wav", "com1.wav" ... cannot be created as files
_WIN_RESERVED = {"con", "prn", "aux", "nul"} | {f"com{i}" for i in range(10)} | {f"lpt{i}" for i in range(10)}


def sanitize_key(name):
    k = (_KEY_SAFE_RE.sub("_", (name or "").lower()).strip("_") or "sound")[:40]
    return k + "_" if k in _WIN_RESERVED else k


def collect_actor_clips(graph, resolver, nid, max_deref=MAX_DEREF):
    """[(AudioClip ObjectReader, context words)] reachable from node nid and its descendants (unique clips, in
    discovery order). Follows PPtrs into ScriptableObjects (MonoBehaviours without a GameObject) one level deep."""
    found, seen_clip, seen_obj, seen_ptr = [], set(), set(), set()
    budget = [max_deref]
    okey_ = _okey()

    def visit(p, comp_or_obj, ctx, depth, owner_is_obj):
        owner_file = comp_or_obj.assets_file if owner_is_obj else getattr(getattr(comp_or_obj, "handle", None), "assets_file", None)
        pk = (getattr(owner_file, "name", id(owner_file)), int(p.get("m_FileID", 0) or 0), int(p.get("m_PathID", 0) or 0))
        if pk in seen_ptr or budget[0] <= 0:
            return
        seen_ptr.add(pk)
        budget[0] -= 1
        o = deref(p, comp_or_obj.assets_file) if owner_is_obj else resolver.obj(p, comp_or_obj)
        if o is None:
            return
        k = okey_(o)
        tname = o.type.name
        if tname == "AudioClip":
            if k not in seen_clip:
                seen_clip.add(k)
                found.append((o, ctx))
            return
        if tname != "MonoBehaviour" or depth >= 2 or k in seen_obj:
            return
        seen_obj.add(k)
        try:
            d = o.parse_as_dict()
        except Exception:
            return
        if not isinstance(d, dict):
            return
        go = d.get("m_GameObject")
        if isinstance(go, dict) and go.get("m_PathID"):
            return                              # a component of some GameObject, not a sound table
        name = d.get("m_Name") or ""
        for p2, c2 in walk_pptrs_ctx(d, ctx + ((name,) if name else ())):
            visit(p2, o, c2, depth + 1, True)

    for a in [nid] + list(graph.descendants(nid)):
        node = graph.nodes[a]
        for c in node.comps:
            if c.type not in ("MonoBehaviour", "AudioSource"):
                continue
            d = c.data
            if not isinstance(d, dict):
                continue
            base = (node.name, c.script or c.type)
            for p, ctx in walk_pptrs_ctx(d, base):
                visit(p, c, ctx, 0, False)
    return found


def _okey():
    from .unity_reader import okey as k
    return k


def _clip_name(o):
    try:
        n = o.peek_name()
        if n:
            return n
    except Exception:
        pass
    try:
        return o.parse_as_object().m_Name or ""
    except Exception:
        return ""


def select_sounds(cands, max_sounds=MAX_SOUNDS, max_variants=MAX_VARIANTS):
    """[(clip, clip_name, context words)] -> [(key, clip)]. Context is searched most-specific first: clip name,
    then the innermost context word outwards. Classified clips get key, key_2, ... (max_variants); unclassified ones
    keep a key from their clip name. Classified keys come first; the total is capped at max_sounds."""
    keyed, other, per_key, used = [], [], {}, set()
    for clip, cname, ctx in cands:
        words = [cname] + [w for w in reversed(list(ctx)) if w and w.lower() not in GENERIC_CONTEXT]
        key = classify_sound(words)
        if key is None:
            other.append((clip, cname))
            continue
        n = per_key.get(key, 0)
        if n >= max_variants:
            continue
        per_key[key] = n + 1
        k = key if n == 0 else f"{key}_{n + 1}"
        used.add(k)
        keyed.append((k, clip))
    out = keyed[:max_sounds]
    for clip, cname in other:
        if len(out) >= max_sounds:
            break
        k = sanitize_key(cname)
        base, i = k, 2
        while k in used:
            k = f"{base}_{i}"
            i += 1
        used.add(k)
        out.append((k, clip))
    return out


def export_actor_sounds(graph, resolver, nid, out_dir, decode=None):
    """Writes <out_dir>/sfx/<key>.wav for the actor of node nid and returns {key: 'sfx/<key>.wav'}.
    decode(clip) -> (int16 samples [frames, ch], rate); default: first FMOD subsound via clip_tracks."""
    import os
    decode = decode or (lambda c: clip_tracks(c)[0])
    cands = [(o, _clip_name(o), ctx) for o, ctx in collect_actor_clips(graph, resolver, nid)]
    if not cands:
        return {}
    chosen = select_sounds(cands)
    sfx_dir = os.path.join(out_dir, "sfx")
    sounds, done = {}, {}
    for key, clip in chosen:
        ck = _okey()(clip)
        if ck in done:                               # same clip under two keys: one file
            sounds[key] = done[ck]
            continue
        try:
            samples, rate = decode(clip)
        except Exception as e:
            REPORT.warn(f"sound {_clip_name(clip)!r} not decodable: {type(e).__name__}: {str(e)[:120]}",
                        once_key="sfx-decode")
            continue
        if samples is None or len(samples) == 0 or len(samples) > MAX_SECONDS * rate:
            continue
        os.makedirs(sfx_dir, exist_ok=True)
        fname = key + ".wav"
        with open(os.path.join(sfx_dir, fname), "wb") as fh:
            fh.write(write_wav(samples, rate))
        sounds[key] = "sfx/" + fname
        done[ck] = sounds[key]
    if os.path.isdir(sfx_dir):                        # stale files of an earlier run
        keep = {v.split("/", 1)[1] for v in sounds.values()}
        for f in os.listdir(sfx_dir):
            if f.lower().endswith(".wav") and f not in keep:
                try:
                    os.remove(os.path.join(sfx_dir, f))
                except OSError:
                    pass
    if sounds:
        LOG.info("      %d sounds: %s", len(sounds), ", ".join(sorted(sounds)))
    return sounds
