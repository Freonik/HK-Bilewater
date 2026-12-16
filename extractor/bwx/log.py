"""Logging for the extractor: console + extract_log.txt, plus a per-scene warning collector for the final report."""
import collections
import logging
import os
import sys

LOG = logging.getLogger("bw_extract")


def make_console_safe(*streams):
    """Never crash (or spam 'Logging error' tracebacks) on a console that cannot show a character: Czech user
    names/paths on a cp852/cp1250 console, a redirected stdout in the ANSI code page, or undecodable bytes from argv
    (surrogates). Unencodable characters become backslash escapes. Safe to call repeatedly."""
    for st in streams or (sys.stdout, sys.stderr):
        try:
            if st is not None and hasattr(st, "reconfigure") and getattr(st, "errors", "") not in ("backslashreplace",
                                                                                                 "replace"):
                st.reconfigure(errors="backslashreplace")
        except Exception:
            pass


class SafeStreamHandler(logging.StreamHandler):
    """StreamHandler that degrades unencodable characters instead of failing (the stream may be a TextIOWrapper
    with errors='strict' that cannot be reconfigured, e.g. replaced by a wrapper or a test harness)."""

    def emit(self, record):
        try:
            msg = self.format(record)
            stream = self.stream
            try:
                stream.write(msg + self.terminator)
            except UnicodeEncodeError:
                enc = getattr(stream, "encoding", None) or "ascii"
                stream.write((msg + self.terminator).encode(enc, "backslashreplace").decode(enc, "replace"))
            self.flush()
        except RecursionError:
            raise
        except Exception:
            self.handleError(record)


def open_log_file(log_file):
    """FileHandler for extract_log.txt (UTF-8; lone surrogates from undecodable paths are escaped). When the file is
    locked (another run, an editor), falls back to extract_log_<pid>.txt; returns None when nothing is writable."""
    for path in (log_file, "%s_%d%s" % (os.path.splitext(log_file)[0], os.getpid(), os.path.splitext(log_file)[1])):
        try:
            return logging.FileHandler(path, mode="w", encoding="utf-8", errors="backslashreplace")
        except OSError as e:
            sys.stderr.write("bw_extract: cannot write log %r: %s\n" % (path, e))
    return None


def setup(log_file=None, verbose=False):
    LOG.handlers[:] = []
    LOG.setLevel(logging.DEBUG)
    LOG.propagate = False
    make_console_safe()
    con = SafeStreamHandler(sys.stdout)
    con.setLevel(logging.DEBUG if verbose else logging.INFO)
    con.setFormatter(logging.Formatter("%(message)s"))
    LOG.addHandler(con)
    if log_file:
        fh = open_log_file(log_file)
        if fh is not None:
            fh.setLevel(logging.DEBUG)
            fh.setFormatter(logging.Formatter("%(asctime)s %(levelname)-7s %(message)s"))
            LOG.addHandler(fh)
    # UnityPy warns once about the fallback version; keep that out of the console noise but in the log
    logging.captureWarnings(True)
    pw = logging.getLogger("py.warnings")
    pw.handlers[:] = [h for h in LOG.handlers if isinstance(h, logging.FileHandler)]
    pw.propagate = False
    return LOG


def close():
    for h in list(LOG.handlers):
        try:
            h.flush()
            h.close()
        except Exception:
            pass
    LOG.handlers[:] = []


class Report:
    """Collects warnings (deduplicated by message with a count) and counters per scene."""

    def __init__(self):
        self.scene = "-"
        self.warnings = collections.OrderedDict()   # scene -> {key: [message, count]}
        self.counts = collections.OrderedDict()     # scene -> dict
        self.errors = collections.OrderedDict()     # scene -> [message]

    def set_scene(self, scene):
        self.scene = scene

    def warn(self, msg, once_key=None):
        c = self.warnings.setdefault(self.scene, collections.OrderedDict())
        key = once_key or msg
        if key not in c:
            LOG.warning("  WARNING [%s] %s", self.scene, msg)
            c[key] = [msg, 0]
        else:
            LOG.debug("  WARNING [%s] %s", self.scene, msg)
        c[key][1] += 1

    def error(self, msg):
        self.errors.setdefault(self.scene, []).append(msg)
        LOG.error("  ERROR [%s] %s", self.scene, msg)

    def count(self, key, n=1):
        d = self.counts.setdefault(self.scene, collections.Counter())
        d[key] += n

    def set_count(self, key, n):
        d = self.counts.setdefault(self.scene, collections.Counter())
        d[key] = n

    def summary_lines(self):
        lines = []
        scenes = list(dict.fromkeys(list(self.counts) + list(self.warnings) + list(self.errors)))
        for s in scenes:
            c = self.counts.get(s, {})
            if c:
                parts = ", ".join(f"{k}={v}" for k, v in sorted(c.items()))
                lines.append(f"{s}: {parts}")
            else:
                lines.append(f"{s}:")
            for m in self.errors.get(s, []):
                lines.append(f"    ERROR: {m}")
            for m, n in self.warnings.get(s, {}).values():
                lines.append(f"    warning: {m}" + (f" (x{n})" if n > 1 else ""))
        return lines


REPORT = Report()
