// Pack-relative names and paths: the one rule set that decides which scene names, sprite / actor frame / sound PNG
// and WAV paths and music paths of a level pack the mod may open. Pure, Unity-free (Pack/ so that Actors/, Core/ and
// World/ can all use it), unit-tested by tests/core and cross-checked against the Python validator
// (extractor/bwx/pack.py is_safe_name / is_safe_rel_path) by tests/extractor/test_fuzz_regressions.py. C# 7 only.
using System;
using System.IO;

namespace Bilewater.Pack
{
    /// <summary>Pack-relative file paths (sprite PNGs, actor frames / sounds, music). Unity-free, never throws.
    /// MIRRORED in extractor/bwx/pack.py is_safe_rel_path() / resolve_inside() (validate_pack.py).</summary>
    public static class PackPaths
    {
        /// <summary>True for a relative path whose segments (split at '/' and backslash) are all non-empty and pass
        /// <see cref="IsSafeName"/>: no rooted / drive / UNC paths, no '.' or '..' segments, no characters
        /// invalid on Windows ("&lt;&gt;|*?: and control characters), no trailing '.'/blank, no device names.</summary>
        public static bool IsSafeRelativePath(string rel)
        {
            if (string.IsNullOrEmpty(rel)) return false;
            foreach (string seg in rel.Split('/', '\\'))
                if (!IsSafeName(seg)) return false;
            return true;
        }

        /// <summary>Full path of <paramref name="rel"/> under <paramref name="baseDir"/>, or null when the path is not
        /// safe (<see cref="IsSafeRelativePath"/>) or does not stay inside <paramref name="root"/> (prefix test on
        /// Path.GetFullPath, case-insensitive on Windows).</summary>
        public static string Resolve(string root, string baseDir, string rel)
        {
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(baseDir) || !IsSafeRelativePath(rel)) return null;
            try
            {
                string local = rel.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
                string full = Path.GetFullPath(Path.Combine(baseDir, local));
                return IsInside(root, full) ? full : null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Is <paramref name="path"/> (after Path.GetFullPath) strictly inside <paramref name="root"/>?</summary>
        public static bool IsInside(string root, string path)
        {
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(path)) return false;
            try
            {
                char sep = Path.DirectorySeparatorChar;
                string r = Path.GetFullPath(root).TrimEnd(sep, Path.AltDirectorySeparatorChar) + sep;
                string p = Path.GetFullPath(path);
                StringComparison cmp = sep == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                return p.Length > r.Length && p.StartsWith(r, cmp);
            }
            catch (Exception) { return false; }
        }

        // ---- portable file/folder name rule -------------------------------------------------------------------
        // MIRRORED in extractor/bwx/pack.py is_safe_name() (validate_pack.py). Keep both in step; the equality test
        // tests/extractor/test_fuzz_regressions.py::test_safe_name_rule_matches_csharp runs the same names through both.
        //
        //   C# (here)                                        | Python (bwx/pack.py)
        //   null / ""                       -> reject        | not isinstance(str) / ""           -> reject
        //   first or last char in EdgeBlank -> reject        | s[0] / s[-1] in _EDGE_BLANK        -> reject
        //   last char '.'                   -> reject        | s.endswith(".")                    -> reject
        //   contains ".."                   -> reject        | ".." in s                          -> reject
        //   any char < 32, 127, or "<>|*?:/\ -> reject     | same set (_BAD_CHARS)              -> reject
        //   device name: part before the first '.', trailing | same (_RESERVED)                   -> reject
        //   blanks removed, ASCII upper-cased, is CON PRN AUX NUL
        //   COM0-9 LPT0-9 COM¹²³ LPT¹²³ CONIN$ CONOUT$
        private const string BadChars = "\"<>|*?:/\\";
        private static readonly string[] Reserved = {
            "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
            "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM\u00B9", "COM\u00B2", "COM\u00B3",
            "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT\u00B9", "LPT\u00B2", "LPT\u00B3" };

        /// <summary>Blank characters not allowed at the start/end of a name (an explicit list so that the C# and the
        /// Python rule agree exactly; char.IsWhiteSpace / str.isspace differ between runtimes).</summary>
        public static bool IsEdgeBlank(char c)
        {
            return c <= ' ' || c == '\u007F' || c == '\u0085' || c == '\u00A0' || c == '\u1680' || (c >= '\u2000' && c <= '\u200A')
                   || c == '\u2028' || c == '\u2029' || c == '\u202F' || c == '\u205F' || c == '\u3000' || c == '\uFEFF';
        }

        /// <summary>Scene names from the pack are used as folder names (and every segment of a pack-relative file
        /// path must pass too, see IsSafeRelativePath): reject anything that could escape the pack or that is not a usable, unambiguous
        /// file name on Windows, Linux or macOS (invalid characters, trailing '.'/blank, reserved device names).</summary>
        public static bool IsSafeName(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            if (IsEdgeBlank(s[0]) || IsEdgeBlank(s[s.Length - 1]) || s[s.Length - 1] == '.') return false;
            if (s.Contains("..")) return false;
            foreach (char c in s) if (c < 32 || c == '\u007F' || BadChars.IndexOf(c) >= 0) return false;
            int dot = s.IndexOf('.');
            string b = (dot >= 0 ? s.Substring(0, dot) : s).TrimEnd(' ');
            if (b.Length < 3 || b.Length > 7) return true;
            char[] u = b.ToCharArray();   // ASCII-only upper case (culture/runtime independent, same as the Python rule)
            for (int i = 0; i < u.Length; i++) if (u[i] >= 'a' && u[i] <= 'z') u[i] = (char)(u[i] - 32);
            string up = new string(u);
            foreach (string r in Reserved) if (up == r) return false;
            return true;
        }
    }
}
