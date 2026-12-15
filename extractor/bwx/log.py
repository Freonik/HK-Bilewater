"""Logging for the extractor: console + extract_log.txt, plus a per-scene warning collector for the final report."""
import collections
import logging
import sys

LOG = logging.getLogger("bw_extract")


def setup(log_file=None, verbose=False):
    LOG.handlers[:] = []
    LOG.setLevel(logging.DEBUG)
    LOG.propagate = False
    con = logging.StreamHandler(sys.stdout)
    con.setLevel(logging.DEBUG if verbose else logging.INFO)
    con.setFormatter(logging.Formatter("%(message)s"))
    LOG.addHandler(con)
    if log_file:
        fh = logging.FileHandler(log_file, mode="w", encoding="utf-8")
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
