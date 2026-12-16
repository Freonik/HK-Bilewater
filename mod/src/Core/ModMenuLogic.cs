// Unity-free logic behind the in-game options page (ModMenu.cs): value lists, index <-> value mapping, pack status
// text. Compiled into the mod and into tests/core (no Unity / Modding API references here). C# 7. Never throws.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Bilewater.Core
{
    public static class ModMenuLogic
    {
        /// <summary>HP multipliers offered in the menu (EnemyHpScale / BossHpScale).</summary>
        public static readonly float[] StandardScales = { 0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f };
        public static readonly string[] OffOn = { "Off", "On" };
        private const float Eps = 0.001f;

        /// <summary>Sanitised scale: NaN, infinity, zero or negative -> 1.</summary>
        public static float CleanScale(float v)
        {
            return float.IsNaN(v) || float.IsInfinity(v) || v <= 0f ? 1f : v;
        }

        /// <summary>The standard scales plus the current value if it is not one of them (a hand-edited JSON value such as
        /// 3.0 stays selectable and is not silently replaced), sorted ascending.</summary>
        public static float[] ScaleOptions(float current)
        {
            float c = CleanScale(current);
            List<float> l = new List<float>(StandardScales);
            if (IndexOf(StandardScales, c) < 0) l.Add(c);
            l.Sort();
            return l.ToArray();
        }

        public static string[] ScaleLabels(float[] options)
        {
            if (options == null) return new string[0];
            string[] r = new string[options.Length];
            for (int i = 0; i < options.Length; i++) r[i] = ScaleLabel(options[i]);
            return r;
        }

        /// <summary>"50%", "125%", "200%".</summary>
        public static string ScaleLabel(float v)
        {
            return Math.Round(v * 100.0, 1).ToString("0.#", CultureInfo.InvariantCulture) + "%";
        }

        /// <summary>Index of the option equal to the value (within 0.001); otherwise the nearest one; 0 for empty lists.</summary>
        public static int ScaleIndex(float[] options, float value)
        {
            if (options == null || options.Length == 0) return 0;
            float v = CleanScale(value);
            int best = 0;
            float bestD = float.MaxValue;
            for (int i = 0; i < options.Length; i++)
            {
                float d = Math.Abs(options[i] - v);
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        /// <summary>Option at the index, clamped into range; 1 for empty lists.</summary>
        public static float ScaleAt(float[] options, int index)
        {
            if (options == null || options.Length == 0) return 1f;
            if (index < 0) index = 0;
            if (index >= options.Length) index = options.Length - 1;
            return CleanScale(options[index]);
        }

        public static int BoolIndex(bool b) { return b ? 1 : 0; }
        public static bool BoolAt(int index) { return index == 1; }

        private static int IndexOf(float[] a, float v)
        {
            for (int i = 0; i < a.Length; i++) if (Math.Abs(a[i] - v) < Eps) return i;
            return -1;
        }

        // ---- Waterways door position ----

        public static bool DoorIsAuto(float x, float y)
        {
            return float.IsNaN(x) || float.IsNaN(y) || float.IsInfinity(x) || float.IsInfinity(y);
        }

        /// <summary>["Auto"] when the position is automatic, else ["Auto", "Custom x, y"]. Choosing index 0 resets the
        /// door to automatic; choosing index 1 again restores the custom position captured when the menu was built.</summary>
        public static string[] DoorValues(float x, float y)
        {
            if (DoorIsAuto(x, y)) return new[] { "Auto" };
            return new[] { "Auto", "Custom " + Num(x) + ", " + Num(y) };
        }

        public static int DoorIndex(float x, float y) { return DoorIsAuto(x, y) ? 0 : 1; }

        /// <summary>Applies the door choice. customX/Y = the position captured when the menu was built.</summary>
        public static void ApplyDoor(GlobalSettings gs, int index, float customX, float customY)
        {
            if (gs == null) return;
            if (index == 1 && !DoorIsAuto(customX, customY))
            {
                gs.WaterwaysDoorX = customX;
                gs.WaterwaysDoorY = customY;
            }
            else
            {
                gs.WaterwaysDoorX = float.NaN;
                gs.WaterwaysDoorY = float.NaN;
            }
        }

        private static string Num(float v)
        {
            return Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture);
        }

        // ---- pack status line ----

        /// <summary>Short status shown as the only value of the "Pack" entry.</summary>
        /// <param name="loaded">The loader has run (BilewaterMod.Pack != null).</param>
        /// <param name="errors">Pack.Errors (null = none).</param>
        /// <param name="warnings">Number of pack warnings and plan problems.</param>
        /// <param name="packOk">BilewaterMod.PackOk (pack valid and an entry gate found).</param>
        /// <param name="ready">The Waterways entrance is enabled (scene loader set up).</param>
        /// <param name="rooms">Number of rooms in the pack.</param>
        public static string PackStatus(bool loaded, IList<string> errors, int warnings, bool packOk, bool ready, int rooms)
        {
            if (!loaded) return "Not loaded";
            int ec = errors == null ? 0 : errors.Count;
            if (ec > 0)
            {
                if (IsMissing(errors)) return "Missing";
                return ec == 1 ? "1 error" : ec + " errors";
            }
            if (!packOk) return "No entry gate";
            if (!ready) return "Setup failed";
            string s = "OK, " + rooms + (rooms == 1 ? " room" : " rooms");
            if (warnings > 0) s += ", " + warnings + (warnings == 1 ? " warning" : " warnings");
            return s;
        }

        /// <summary>True when the pack folder or pack.json does not exist (texts of PackLoader).</summary>
        public static bool IsMissing(IList<string> errors)
        {
            if (errors == null) return false;
            foreach (string e in errors)
                if (e != null && (e.StartsWith("Pack folder not found", StringComparison.Ordinal) || e.StartsWith("pack.json not found", StringComparison.Ordinal)))
                    return true;
            return false;
        }

        /// <summary>Description under the status line: the first error (shortened), or where to look.</summary>
        public static string PackDescription(string root, IList<string> errors, bool packOk)
        {
            string first = errors != null && errors.Count > 0 ? errors[0] : null;
            if (!string.IsNullOrEmpty(first)) return Shorten(first, 140) + " See ModLog.txt.";
            if (!packOk) return "Bilewater is disabled. See ModLog.txt.";
            return "Level pack: " + Shorten(root ?? "", 110);
        }

        public static string Shorten(string s, int max)
        {
            if (s == null) return "";
            s = s.Replace('\n', ' ').Replace('\r', ' ');
            if (max < 4 || s.Length <= max) return s;
            return s.Substring(0, max - 3) + "...";
        }
    }
}
