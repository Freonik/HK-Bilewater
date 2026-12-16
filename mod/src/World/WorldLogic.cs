// Pure, Unity-free world logic (unit-tested by tests/core): HK gate-name rules, scene-name mapping,
// gate classification (internal / entry / sealed) and entry-gate selection. C# 7 only.
using System;
using System.Collections.Generic;
using Bilewater.Pack;

namespace Bilewater.World
{
    /// <summary>Mirror of GlobalEnums.GatePosition (top=0, right=1, left=2, bottom=3, door=4, unknown=5).</summary>
    public enum GatePos { Top = 0, Right = 1, Left = 2, Bottom = 3, Door = 4, Unknown = 5 }

    public static class SceneNames
    {
        public const string Prefix = "BW_";

        /// <summary>"Shadow_01" -> "BW_Shadow_01".</summary>
        public static string ToHk(string silksong) { return Prefix + silksong; }

        public static bool IsBw(string hkScene)
        {
            return !string.IsNullOrEmpty(hkScene) && hkScene.StartsWith(Prefix, StringComparison.Ordinal) && hkScene.Length > Prefix.Length;
        }

        /// <summary>"BW_Shadow_01" -> "Shadow_01"; null for vanilla scene names.</summary>
        public static string ToSilksong(string hkScene)
        {
            return IsBw(hkScene) ? hkScene.Substring(Prefix.Length) : null;
        }

        /// <summary>Scene names from the pack are used as folder names: reject anything that could escape the pack or
        /// that is not a usable, unambiguous folder name on Windows/Linux/macOS. The rule (and its mirror in the Python
        /// validator) lives in <see cref="PackPaths.IsSafeName"/>.</summary>
        public static bool IsSafeName(string s) { return PackPaths.IsSafeName(s); }
    }

    public static class GateNames
    {
        /// <summary>Exact copy of TransitionPoint.GetGatePosition() (IL checked, 1.5.78): the GameObject NAME is tested
        /// for "top", "right", "left", "bot", "door" (ordinal, case-sensitive, in that order), then isADoor.</summary>
        public static GatePos FromName(string name, bool isADoor)
        {
            if (name == null) name = "";
            if (name.Contains("top")) return GatePos.Top;
            if (name.Contains("right")) return GatePos.Right;
            if (name.Contains("left")) return GatePos.Left;
            if (name.Contains("bot")) return GatePos.Bottom;
            if (name.Contains("door") || isADoor) return GatePos.Door;
            return GatePos.Unknown;
        }

        public static GatePos FromName(string name) { return FromName(name, false); }

        /// <summary>Position guessed from the gate's place in the room (used only for names HK cannot classify).</summary>
        public static GatePos Infer(GateData g, float roomW, float roomH)
        {
            float dl = g.X, dr = roomW - g.X, db = g.Y, dt = roomH - g.Y;
            float m = Math.Min(Math.Min(dl, dr), Math.Min(db, dt));
            if (m > 4f) return GatePos.Door;
            if (m == dl) return GatePos.Left;
            if (m == dr) return GatePos.Right;
            if (m == db) return GatePos.Bottom;
            return GatePos.Top;
        }

        public static string PrefixFor(GatePos p)
        {
            switch (p)
            {
                case GatePos.Top: return "top";
                case GatePos.Right: return "right";
                case GatePos.Left: return "left";
                case GatePos.Bottom: return "bot";
                default: return "door";
            }
        }

        /// <summary>GameObject name for a pack gate. Names HK understands are kept; others get a position prefix so
        /// that GetGatePosition() never returns 'unknown' (HeroController.EnterScene has no branch for unknown and
        /// the hero would never finish entering).</summary>
        public static string ObjectName(GateData g, float roomW, float roomH)
        {
            string n = string.IsNullOrEmpty(g.Name) ? "gate" : g.Name;
            if (FromName(n) != GatePos.Unknown) return n;
            return PrefixFor(Infer(g, roomW, roomH)) + "_" + n;
        }

        /// <summary>TransitionPoint.entryOffset.x for arrivals. EnterScene puts the hero at gate.x + offset and, for
        /// side gates, runs it inwards for 0.33 s at RUN_SPEED (IL). Wide triggers would still contain the hero when
        /// control returns (OnTriggerStay2D would send it straight back), so start it closer to the inner edge.</summary>
        public static float ArrivalOffsetX(GatePos p, float gateW)
        {
            float inward = Math.Max(0f, gateW * 0.5f - 1.5f);
            if (p == GatePos.Left) return inward;
            if (p == GatePos.Right) return -inward;
            return 0f;
        }

        /// <summary>TransitionPoint.entryOffset.y for arrivals (IL of HeroController.EnterScene): top gate -> hero at
        /// gate.y + offset, falls, FinishedEnteringScene (gameState PLAYING) after 0.33 s; bottom gate -> hero at
        /// gate.y + offset + 3, pushed up. A tall trigger could still contain the hero when PLAYING starts and
        /// OnTriggerStay2D would send it straight back (ping-pong between rooms), so start near the inner edge.</summary>
        public static float ArrivalOffsetY(GatePos p, float gateH)
        {
            if (p == GatePos.Top) return -Math.Max(0f, gateH * 0.5f - 1f);
            if (p == GatePos.Bottom) return Math.Max(0f, gateH * 0.5f - 2f);
            return 0f;
        }
    }

    public enum GateKind { Internal, Entry, Sealed }

    public class GatePlan
    {
        public GateData Gate;
        public string ObjectName;
        public GatePos Position;
        public GateKind Kind;
        public string TargetScene;   // HK scene name (BW_x or the Waterways scene), null when sealed
        public string TargetEntry;   // gate object name in the target scene
    }

    public class ScenePlan
    {
        public LevelData Level;
        public string HkScene;
        public List<GatePlan> Gates = new List<GatePlan>();
    }

    public class WorldPlan
    {
        public readonly Dictionary<string, ScenePlan> ByHk = new Dictionary<string, ScenePlan>();
        public readonly List<ScenePlan> Scenes = new List<ScenePlan>();
        public string EntryHkScene;      // BW scene the Waterways door leads to
        public string EntryGateObject;   // gate object name inside it (= arrival point and way back)
        public readonly List<string> Problems = new List<string>();
        public bool Ok { get { return EntryHkScene != null && EntryGateObject != null; } }

        private static readonly List<GateData> NoGates = new List<GateData>();

        /// <summary>Gates of a level, never null.</summary>
        private static List<GateData> GatesOf(LevelData l) { return l == null || l.Gates == null ? NoGates : l.Gates; }

        /// <param name="levels">valid levels in pack order</param>
        /// <param name="entrySceneSetting">Silksong scene name or empty for auto (Shadow_01)</param>
        /// <param name="entryGateSetting">gate name in that scene or empty for auto</param>
        /// <remarks>Never throws: null levels / gate lists are skipped, of several levels with the same name only the
        /// first is used (by identity), and an unexpected exception is reported as a Problem (plan not Ok).</remarks>
        public static WorldPlan Build(IList<LevelData> levels, string entrySceneSetting, string entryGateSetting,
                                      string waterwaysScene, string waterwaysDoorName)
        {
            try { return BuildInner(levels, entrySceneSetting, entryGateSetting, waterwaysScene, waterwaysDoorName); }
            catch (Exception e)
            {
                WorldPlan failed = new WorldPlan();
                failed.Problems.Add("World plan failed: " + e.GetType().Name + ": " + e.Message);
                return failed;
            }
        }

        private static WorldPlan BuildInner(IList<LevelData> levels, string entrySceneSetting, string entryGateSetting,
                                            string waterwaysScene, string waterwaysDoorName)
        {
            WorldPlan plan = new WorldPlan();
            if (levels == null || levels.Count == 0) { plan.Problems.Add("No levels."); return plan; }

            // First level of each name wins; later levels with the same name are ignored everywhere (identity checks).
            Dictionary<string, LevelData> byName = new Dictionary<string, LevelData>();
            List<LevelData> used = new List<LevelData>();
            foreach (LevelData l in levels)
            {
                if (l == null || l.Name == null) continue;
                if (byName.ContainsKey(l.Name)) { plan.Problems.Add("Level '" + l.Name + "' listed twice; the second one is ignored."); continue; }
                byName[l.Name] = l;
                used.Add(l);
            }
            if (used.Count == 0) { plan.Problems.Add("No levels."); return plan; }

            // ---- pass 1: object names (unique per scene) ----
            Dictionary<GateData, string> objName = new Dictionary<GateData, string>();
            Dictionary<GateData, LevelData> owner = new Dictionary<GateData, LevelData>(); // a gate object shared by two levels belongs to the first
            foreach (LevelData l in used)
            {
                HashSet<string> taken = new HashSet<string>();
                foreach (GateData g in GatesOf(l))
                {
                    if (g == null || objName.ContainsKey(g)) continue;
                    string n = GateNames.ObjectName(g, l.Width, l.Height);
                    if (taken.Contains(n))
                    {
                        int i = 2;
                        while (taken.Contains(n + "_" + i)) i++;
                        plan.Problems.Add(l.Name + ": duplicate gate name '" + n + "', renamed to '" + n + "_" + i + "'.");
                        n = n + "_" + i;
                    }
                    taken.Add(n);
                    objName[g] = n;
                    owner[g] = l;
                }
            }

            // ---- entry gate selection ----
            LevelData entryLevel = null;
            GateData entryGate = null;
            if (!string.IsNullOrEmpty(entrySceneSetting))
            {
                if (!byName.TryGetValue(entrySceneSetting, out entryLevel))
                    plan.Problems.Add("EntryScene '" + entrySceneSetting + "' is not in the pack; using the default.");
            }
            if (entryLevel == null)
            {
                if (!byName.TryGetValue("Shadow_01", out entryLevel)) entryLevel = used[0];
            }
            if (!string.IsNullOrEmpty(entryGateSetting))
            {
                foreach (GateData g in GatesOf(entryLevel))
                {
                    string on;
                    if (g != null && owner.ContainsKey(g) && owner[g] == entryLevel && objName.TryGetValue(g, out on) && (g.Name == entryGateSetting || on == entryGateSetting)) { entryGate = g; break; }
                }
                if (entryGate == null)
                    plan.Problems.Add("EntryGate '" + entryGateSetting + "' not found in " + entryLevel.Name + "; using the default.");
            }
            if (entryGate == null)
            {
                foreach (GateData g in GatesOf(entryLevel))
                {
                    if (g == null || !owner.ContainsKey(g) || owner[g] != entryLevel) continue;
                    if (string.IsNullOrEmpty(g.TargetScene) || !g.TargetScene.StartsWith("Shadow_", StringComparison.Ordinal)) { entryGate = g; break; }
                }
            }
            if (entryGate == null)
            {
                // Fallback: the first gate of the first scene that has one.
                foreach (LevelData l in used)
                {
                    foreach (GateData g in GatesOf(l)) if (g != null && owner.ContainsKey(g) && owner[g] == l) { entryGate = g; break; }
                    if (entryGate != null) { entryLevel = l; break; }
                }
            }
            if (entryGate == null)
            {
                plan.Problems.Add("No gate in any level: Bilewater cannot be entered.");
            }
            else
            {
                plan.EntryHkScene = SceneNames.ToHk(entryLevel.Name);
                plan.EntryGateObject = objName[entryGate];
            }

            // ---- pass 2: classify gates ----
            foreach (LevelData l in used)
            {
                ScenePlan sp = new ScenePlan { Level = l, HkScene = SceneNames.ToHk(l.Name) };
                foreach (GateData g in GatesOf(l))
                {
                    if (g == null || !owner.ContainsKey(g) || owner[g] != l) continue;
                    GatePlan gp = new GatePlan { Gate = g, ObjectName = objName[g] };
                    gp.Position = GateNames.FromName(gp.ObjectName);
                    LevelData target;
                    if (g == entryGate)
                    {
                        gp.Kind = GateKind.Entry;
                        gp.TargetScene = waterwaysScene;
                        gp.TargetEntry = waterwaysDoorName;
                    }
                    else if (!string.IsNullOrEmpty(g.TargetScene) && g.TargetScene != l.Name && byName.TryGetValue(g.TargetScene, out target))
                    {
                        string entry = ResolveEntry(target, g.EntryPoint, l.Name, objName, owner);
                        if (entry != null)
                        {
                            gp.Kind = GateKind.Internal;
                            gp.TargetScene = SceneNames.ToHk(target.Name);
                            gp.TargetEntry = entry;
                        }
                        else
                        {
                            gp.Kind = GateKind.Sealed;
                            plan.Problems.Add(l.Name + "/" + g.Name + ": target gate '" + g.EntryPoint + "' not found in " + target.Name + ", gate sealed.");
                        }
                    }
                    else
                    {
                        gp.Kind = GateKind.Sealed;
                    }
                    sp.Gates.Add(gp);
                }
                plan.Scenes.Add(sp);
                plan.ByHk[sp.HkScene] = sp;
            }
            return plan;
        }

        /// <summary>Object name of the arrival gate in <paramref name="target"/>: the named entry point, else a gate of
        /// the target that leads back to <paramref name="fromScene"/>, else null. Only gates owned by the target count.</summary>
        private static string ResolveEntry(LevelData target, string entryPoint, string fromScene, Dictionary<GateData, string> objName,
                                           Dictionary<GateData, LevelData> owner)
        {
            LevelData o;
            string n;
            if (!string.IsNullOrEmpty(entryPoint))
                foreach (GateData g in GatesOf(target))
                    if (g != null && g.Name == entryPoint && owner.TryGetValue(g, out o) && o == target && objName.TryGetValue(g, out n)) return n;
            foreach (GateData g in GatesOf(target))
                if (g != null && g.TargetScene == fromScene && owner.TryGetValue(g, out o) && o == target && objName.TryGetValue(g, out n)) return n;
            return null;
        }
    }

    /// <summary>Point-in-polygon tests for trigger regions (maggot / clean water) without physics colliders.</summary>
    public static class Geometry
    {
        /// <summary>Even-odd rule. The polygon is treated as closed.</summary>
        public static bool Contains(List<float[]> pts, float x, float y)
        {
            if (pts == null || pts.Count < 3) return false;
            bool inside = false;
            int n = pts.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                float xi = pts[i][0], yi = pts[i][1], xj = pts[j][0], yj = pts[j][1];
                if (((yi > y) != (yj > y)) && (x < (xj - xi) * (y - yi) / (yj - yi) + xi)) inside = !inside;
            }
            return inside;
        }

        /// <summary>Axis-aligned bounds {minX, minY, maxX, maxY}; null for empty input.</summary>
        public static float[] Bounds(List<float[]> pts)
        {
            if (pts == null || pts.Count == 0) return null;
            float a = float.MaxValue, b = float.MaxValue, c = float.MinValue, d = float.MinValue;
            foreach (float[] p in pts)
            {
                if (p == null || p.Length < 2) continue;
                a = Math.Min(a, p[0]); b = Math.Min(b, p[1]); c = Math.Max(c, p[0]); d = Math.Max(d, p[1]);
            }
            return a > c ? null : new float[] { a, b, c, d };
        }

        /// <summary>CameraLockArea limits are camera-CENTRE limits. The HK camera shows +-14.6 x +-8.3 units
        /// (CameraController: xLimit = sceneWidth - 14.6, yLimit = sceneHeight - 8.3). Returns {xMin,yMin,xMax,yMax}
        /// that keep the view inside the box and inside the scene.</summary>
        public static float[] CameraCentreLimits(float[] box, float sceneW, float sceneH)
        {
            const float hx = 14.6f, hy = 8.3f;
            float x0 = box[0] + hx, x1 = box[2] - hx, y0 = box[1] + hy, y1 = box[3] - hy;
            if (x0 > x1) { x0 = x1 = (box[0] + box[2]) * 0.5f; }
            if (y0 > y1) { y0 = y1 = (box[1] + box[3]) * 0.5f; }
            float sx1 = Math.Max(hx, sceneW - hx), sy1 = Math.Max(hy, sceneH - hy);
            x0 = Clamp(x0, hx, sx1); x1 = Clamp(x1, hx, sx1); y0 = Clamp(y0, hy, sy1); y1 = Clamp(y1, hy, sy1);
            return new float[] { x0, y0, x1, y1 };
        }

        public static float Clamp(float v, float lo, float hi) { return v < lo ? lo : (v > hi ? hi : v); }
    }

    public static class Benches
    {
        /// <summary>"a/b/RestBench/c" -> "a/b/RestBench"; null when the hierarchy path is no (real) bench
        /// (the collapsing "Fake Bench Collapser/RestBench" of Shadow_15 is excluded).</summary>
        public static string Key(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            int i = path.IndexOf("RestBench", StringComparison.OrdinalIgnoreCase);
            if (i < 0) return null;
            string key = path.Substring(0, i + "RestBench".Length);
            if (key.IndexOf("Fake", StringComparison.OrdinalIgnoreCase) >= 0) return null;
            return key;
        }

        /// <summary>Spring (bench) positions {x, y} of a level: one per bench hierarchy path, from the sprite position or
        /// the centre of the collider bounds (shared by RoomBuilder and the map).</summary>
        public static List<float[]> FindSprings(LevelData lvl)
        {
            List<float[]> list = new List<float[]>();
            if (lvl == null) return list;
            HashSet<string> seen = new HashSet<string>();
            if (lvl.Sprites != null)
                foreach (SpriteData s in lvl.Sprites)
                {
                    if (s == null) continue;
                    string key = Key(s.Path);
                    if (key != null && seen.Add(key)) list.Add(new float[] { s.X, s.Y });
                }
            if (lvl.Colliders != null)
                foreach (ColliderData c in lvl.Colliders)
                {
                    if (c == null) continue;
                    string key = Key(c.Path);
                    if (key == null || !seen.Add(key)) continue;
                    float[] b = Geometry.Bounds(c.Points);
                    if (b != null) list.Add(new float[] { (b[0] + b[2]) * 0.5f, (b[1] + b[3]) * 0.5f });
                }
            return list;
        }
    }
}
