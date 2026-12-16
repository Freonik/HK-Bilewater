// Fuzz/property runner for the Unity-free Bilewater logic (tests/fuzz). Compiled together with the product sources by
// tests/fuzz/run.sh (mono mcs, -debug so stack traces carry file:line).
//
// Protocol: one JSON request per stdin line {"case": "<case dir>", "seed": <int>}; one JSON result per stdout line.
// For each case: PackLoader.Load(<case>/pack) -> post-conditions; WorldPlan.Build (settings from <case>/settings.json,
// plus the default and a random setting) -> plan invariants; MapLayout.Build -> layout invariants; MapArt.Render for
// every level (default and random scale/maxDim) -> size/memory bounds; MapMarkers.Collect; WavParser.Parse on every
// .wav of the pack and on seeded random/truncated/mutated WAV bytes (with exact-decode oracles for valid ones);
// a few out-of-contract API calls (raw level lists that PackLoader would never produce) tagged "api:".
// Every call is timed (> 2 s = "slow:" failure) and wrapped: any exception escaping = "exception:" failure.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Bilewater.Core;
using Bilewater.Pack;
using Bilewater.World;
using Newtonsoft.Json;

namespace Bilewater.Fuzz
{
    public class Failure
    {
        public string Kind;     // signature used for de-duplication / minimisation
        public string Detail;
        public string Trace;
    }

    public class WavResult
    {
        public string File;
        public bool Ok;
        public string Error;
    }

    public class CaseResult
    {
        public string Case;
        public int Seed;
        public bool LoadOk;
        public int ManifestScenes;
        public int Levels;
        public List<string> Errors = new List<string>();
        public List<string> Warnings = new List<string>();
        public bool PlanOk;
        public string Entry;
        public int LayoutRooms;
        public List<WavResult> PackWavs = new List<WavResult>();
        public Dictionary<string, double> MaxMs = new Dictionary<string, double>();
        public List<Failure> Failures = new List<Failure>();
    }

    public static class Runner
    {
        public const double SlowMs = 2000.0;
        static CaseResult R;
        static readonly string[] KnownWavErrors = {
            "not a RIFF/WAVE file", "corrupt chunk size", "fmt chunk too short", "extensible fmt chunk too short",
            "no fmt chunk", "no data chunk", "not PCM", "only 16-bit PCM", "bad channel count", "bad sample rate", "no samples" };

        public static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            if (args.Length >= 1 && args[0] != "--stdin")
            {
                // one-shot: FuzzRunner.exe <case dir> [seed]
                int seed = args.Length > 1 ? int.Parse(args[1]) : 1;
                Console.WriteLine(JsonConvert.SerializeObject(RunCase(args[0], seed), Formatting.Indented));
                return 0;
            }
            string line;
            while ((line = Console.ReadLine()) != null)
            {
                if (line.Trim().Length == 0) continue;
                CaseResult res;
                try
                {
                    Dictionary<string, object> req = JsonConvert.DeserializeObject<Dictionary<string, object>>(line);
                    res = RunCase((string)req["case"], Convert.ToInt32(req["seed"]));
                }
                catch (Exception e)
                {
                    res = new CaseResult { Case = line };
                    res.Failures.Add(new Failure { Kind = "runner-internal", Detail = e.Message, Trace = e.ToString() });
                }
                Console.WriteLine(JsonConvert.SerializeObject(res, Formatting.None));
                Console.Out.Flush();
            }
            return 0;
        }

        // ------------------------------------------------------------------------------------------ helpers
        static void Fail(string kind, string detail, string trace = null)
        {
            foreach (Failure f in R.Failures) if (f.Kind == kind) return; // one per kind per case
            R.Failures.Add(new Failure { Kind = kind, Detail = detail, Trace = trace });
        }

        /// <summary>First stack frame inside mod/src (file:line), else the first frame.</summary>
        public static string Frame(string trace)
        {
            if (trace == null) return "?";
            string first = null;
            foreach (string raw in trace.Split('\n'))
            {
                string l = raw.Trim();
                if (!l.StartsWith("at ")) continue;
                int i = l.IndexOf(" in ");
                string loc = i >= 0 ? l.Substring(i + 4) : l;
                int s = loc.LastIndexOf('/');
                if (s >= 0) loc = loc.Substring(s + 1);
                if (first == null) first = loc;
                if (l.Contains("/mod/src/")) return loc;
            }
            return first ?? "?";
        }

        static T Timed<T>(string name, Func<T> f)
        {
            Stopwatch sw = Stopwatch.StartNew();
            T v = default(T);
            try { v = f(); }
            catch (Exception e)
            {
                Fail("exception:" + name + ":" + e.GetType().Name + "@" + Frame(e.ToString()), e.Message, e.ToString());
            }
            sw.Stop();
            double ms = sw.Elapsed.TotalMilliseconds;
            double old;
            if (!R.MaxMs.TryGetValue(name, out old) || ms > old) R.MaxMs[name] = ms;
            if (ms > SlowMs) Fail("slow:" + name, name + " took " + ms.ToString("0") + " ms");
            return v;
        }

        static bool Finite(float f) { return !float.IsNaN(f) && !float.IsInfinity(f); }

        static bool Inside(string root, string path)
        {
            try
            {
                string r = Path.GetFullPath(root).TrimEnd('/') + "/";
                return Path.GetFullPath(path).StartsWith(r, StringComparison.Ordinal);
            }
            catch (Exception) { return false; }
        }

        // Characters Path.Combine rejects on Windows (.NET Framework / Unity Mono on Windows): " < > | and < 32.
        static bool WindowsInvalid(string s)
        {
            if (s == null) return false;
            foreach (char c in s) if (c < 32 || c == '"' || c == '<' || c == '>' || c == '|') return true;
            return false;
        }

        // Folder names Windows cannot create/open: device names (CON, NUL, AUX, PRN, COM1-9, LPT1-9, also with an
        // extension) and names ending in '.' or ' ' (silently stripped by Win32 -> aliasing).
        static bool WindowsReserved(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            if (s.EndsWith(".") || s.EndsWith(" ")) return true;
            string b = s.Split('.')[0].ToUpperInvariant();
            if (b == "CON" || b == "NUL" || b == "AUX" || b == "PRN") return true;
            return b.Length == 4 && (b.StartsWith("COM") || b.StartsWith("LPT")) && b[3] >= '1' && b[3] <= '9';
        }

        // ------------------------------------------------------------------------------------------ one case
        public static CaseResult RunCase(string caseDir, int seed)
        {
            R = new CaseResult { Case = caseDir, Seed = seed };
            Random rng = new Random(seed);
            string packDir = Path.Combine(caseDir, "pack");
            string entryScene = "", entryGate = "";
            string sp = Path.Combine(caseDir, "settings.json");
            if (File.Exists(sp))
            {
                Dictionary<string, string> s = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(sp));
                if (s.ContainsKey("entryScene")) entryScene = s["entryScene"] ?? "";
                if (s.ContainsKey("entryGate")) entryGate = s["entryGate"] ?? "";
            }

            LoadedPack pack = Timed("PackLoader.Load", () => PackLoader.Load(packDir));
            if (pack != null) CheckPack(pack, packDir);

            if (pack != null && pack.Ok)
            {
                RunWorld(pack, entryScene, entryGate, rng, true);
                RunWorld(pack, "", "", rng, false);
                // a random (possibly bogus) setting
                string rs = rng.Next(3) == 0 ? "Nope" : pack.Levels[rng.Next(pack.Levels.Count)].Name;
                string rg = rng.Next(2) == 0 ? "" : "left1";
                RunWorld(pack, rs, rg, rng, false);
            }

            foreach (string wav in SafeWavs(packDir))
            {
                string err = null;
                WavData d = Timed("WavParser.Parse(pack)", () => { byte[] b = File.ReadAllBytes(wav); return WavParser.Parse(b, out err); });
                R.PackWavs.Add(new WavResult { File = wav.Substring(packDir.Length).TrimStart('/'), Ok = d != null, Error = err });
                CheckWavResult(d, err, -1, "pack");
            }
            WavFuzz(rng);
            ApiFuzz(pack, rng);
            return R;
        }

        static IEnumerable<string> SafeWavs(string packDir)
        {
            try { return Directory.Exists(packDir) ? Directory.GetFiles(packDir, "*.wav", SearchOption.AllDirectories) : new string[0]; }
            catch (Exception) { return new string[0]; }
        }

        // ------------------------------------------------------------------------------------------ PackLoader
        static void CheckPack(LoadedPack p, string packDir)
        {
            R.LoadOk = p.Ok;
            R.Levels = p.Levels.Count;
            R.ManifestScenes = p.Manifest != null && p.Manifest.Scenes != null ? p.Manifest.Scenes.Count : -1;
            R.Errors.AddRange(p.Errors.Take(8).Select(e => e.Length > 400 ? e.Substring(0, 400) : e));
            R.Warnings.AddRange(p.Warnings.Take(30).Select(e => e.Length > 300 ? e.Substring(0, 300) : e));

            foreach (string e in p.Errors)
                if (e.StartsWith("Unexpected error while reading the pack", StringComparison.Ordinal))
                {
                    string body = e.Substring(e.IndexOf(':') + 1).Trim();
                    string type = body.Split(':')[0].Trim();
                    int dot = type.LastIndexOf('.');
                    if (dot >= 0) type = type.Substring(dot + 1);
                    Fail("swallowed:PackLoader.Load:" + type + "@" + Frame(body), "PackLoader caught an unexpected exception; the whole pack is rejected", body);
                }
            if (!p.Ok && p.Errors.Count == 0) Fail("invariant:load-notok-without-error", "Ok=false but Errors is empty");
            if (p.Ok && p.Errors.Count > 0) Fail("invariant:load-ok-with-errors", "Ok=true with errors");
            if (!p.Ok) return;

            HashSet<string> names = new HashSet<string>();
            foreach (LevelData l in p.Levels)
            {
                if (l == null) { Fail("invariant:load-null-level", "null level kept"); continue; }
                if (!names.Add(l.Name)) Fail("invariant:load-duplicate-level", l.Name);
                if (!SceneNames.IsSafeName(l.Name)) Fail("invariant:load-unsafe-name", l.Name);
                if (WindowsInvalid(l.Name) || WindowsReserved(l.Name)) Fail("portability:scene-name-invalid-on-windows", "scene name '" + l.Name + "' passes IsSafeName but is not a usable folder name on Windows (Path.Combine throws / reserved device name / trailing dot)");
                if (!Finite(l.Width) || !Finite(l.Height) || l.Width < PackLoader.MinWidth || l.Height < PackLoader.MinHeight)
                    Fail("invariant:load-bad-size", l.Name + " " + l.Width + "x" + l.Height);
                if (l.Sprites == null || l.Colliders == null || l.Gates == null || l.Enemies == null) { Fail("invariant:load-null-list", l.Name); continue; }
                string dir = p.LevelDirs.ContainsKey(l.Name) ? p.LevelDirs[l.Name] : null;
                if (dir == null) Fail("invariant:load-no-dir", l.Name);
                else if (!Inside(Path.Combine(packDir, "scenes"), Path.Combine(dir, "level.json")))
                    Fail("security:level-outside-scenes", l.Name + " -> " + dir);
                foreach (SpriteData s in l.Sprites)
                {
                    if (s == null || !Finite(s.X) || !Finite(s.Y) || !Finite(s.Z)) { Fail("invariant:load-bad-sprite", l.Name); continue; }
                    if (dir != null && !Inside(packDir, Path.Combine(dir, s.Png)))
                        Fail("security:sprite-png-outside-pack", l.Name + ": sprite png '" + s.Png + "' resolves to " + Path.GetFullPath(Path.Combine(dir, s.Png)));
                    if (WindowsInvalid(s.Png)) Fail("portability:sprite-png-invalid-on-windows", s.Png);
                }
                foreach (ColliderData c in l.Colliders)
                {
                    bool ok = c != null && c.Points != null && (c.Shape == "poly" ? c.Points.Count >= 3 : c.Shape == "edge" && c.Points.Count >= 2)
                              && PackLoader.IsKnownRole(c.Role);
                    if (ok) foreach (float[] pt in c.Points) if (pt == null || pt.Length < 2 || !Finite(pt[0]) || !Finite(pt[1])) ok = false;
                    if (!ok) Fail("invariant:load-bad-collider", l.Name);
                }
                foreach (GateData g in l.Gates)
                    if (g == null || string.IsNullOrEmpty(g.Name) || !Finite(g.X) || !Finite(g.Y) || !Finite(g.W) || !Finite(g.H) || g.W <= 0 || g.H <= 0
                        || !Finite(g.RespawnX) || !Finite(g.RespawnY))
                        Fail("invariant:load-bad-gate", l.Name);
                foreach (EnemySpawn e in l.Enemies)
                    if (e == null || string.IsNullOrEmpty(e.Type) || !Finite(e.X) || !Finite(e.Y)) Fail("invariant:load-bad-enemy", l.Name);
                if (l.Boss != null && (string.IsNullOrEmpty(l.Boss.Type) || !Finite(l.Boss.X) || !Finite(l.Boss.Y))) Fail("invariant:load-bad-boss", l.Name);
                string m = Timed("LoadedPack.ResolveMusic", () => p.ResolveMusic(l.Music, l.Name));
                if (m != null && !Inside(packDir, m)) Fail("security:music-outside-pack", l.Name + ": level music '" + l.Music + "' -> " + m);
            }
            foreach (KeyValuePair<string, string> kv in p.Manifest.Music)
            {
                string m = Timed("LoadedPack.ResolveMusic", () => p.ResolveMusic(kv.Key, null));
                if (m != null && !Inside(packDir, m)) Fail("security:music-outside-pack", "music['" + kv.Key + "'] = '" + kv.Value + "' -> " + m);
            }
        }

        // ------------------------------------------------------------------------------------------ world
        static void RunWorld(LoadedPack pack, string es, string eg, Random rng, bool primary)
        {
            WorldPlan plan = Timed("WorldPlan.Build", () => WorldPlan.Build(pack.Levels, es, eg, "Waterways_01", "door_bilewater"));
            if (plan == null) return;
            if (primary) { R.PlanOk = plan.Ok; R.Entry = plan.EntryHkScene + "/" + plan.EntryGateObject; }
            CheckPlan(pack, plan);
            if (!primary) return;

            string entry = plan.Ok ? SceneNames.ToSilksong(plan.EntryHkScene) : null;
            MapLayout lay = Timed("MapLayout.Build", () => MapLayout.Build(pack.Levels, entry));
            if (lay != null) CheckLayout(pack, lay, entry);
            if (plan.Ok)
            {
                List<MapMarker> mk = Timed("MapMarkers.Collect", () => MapMarkers.Collect(plan));
                if (mk != null)
                    foreach (MapMarker m in mk)
                    {
                        LevelData l = pack.ByName.ContainsKey(m.Scene) ? pack.ByName[m.Scene] : null;
                        if (l == null || !Finite(m.X) || !Finite(m.Y) || m.X < 0 || m.Y < 0 || m.X > l.Width || m.Y > l.Height)
                            Fail("invariant:marker-outside-room", m.Kind + " in " + m.Scene + " at " + m.X + "," + m.Y);
                    }
            }
            foreach (LevelData l in pack.Levels)
            {
                MapImage img = Timed("MapArt.Render", () => MapArt.Render(l));
                CheckImage(img, MapArt.MaxDim, l.Name, "default");
                float px = new float[] { 0.5f, 2f, 8f, float.NaN, -1f, 0f, 40f }[rng.Next(7)];
                int md = new int[] { 0, 8, 64, 768, 2048 }[rng.Next(5)];
                MapImage img2 = Timed("MapArt.Render(px,max)", () => MapArt.Render(l, px, md));
                CheckImage(img2, Math.Max(8, md), l.Name, "px=" + px + " max=" + md);
            }
        }

        static void CheckPlan(LoadedPack pack, WorldPlan plan)
        {
            if (!plan.Ok && plan.Problems.Count == 0) Fail("invariant:plan-notok-without-problem", "plan not Ok, no Problems");
            bool anyGate = pack.Levels.Any(l => l.Gates.Count > 0);
            if (anyGate && !plan.Ok) Fail("invariant:plan-notok-with-gates", "pack has gates but the plan has no entry");
            if (!plan.Ok) return;
            ScenePlan entry;
            if (!plan.ByHk.TryGetValue(plan.EntryHkScene, out entry)) { Fail("invariant:plan-entry-scene-missing", plan.EntryHkScene); return; }
            int entries = 0;
            foreach (ScenePlan s in plan.Scenes)
            {
                HashSet<string> objs = new HashSet<string>();
                foreach (GatePlan g in s.Gates)
                {
                    if (!objs.Add(g.ObjectName)) Fail("invariant:plan-duplicate-object-name", s.HkScene + "/" + g.ObjectName);
                    if (g.Position == GatePos.Unknown || GateNames.FromName(g.ObjectName) == GatePos.Unknown)
                        Fail("invariant:plan-unknown-gate-position", s.HkScene + "/" + g.ObjectName);
                    if (g.Kind == GateKind.Entry) entries++;
                }
            }
            if (entries != 1) Fail("invariant:plan-entry-count", entries + " entry gates");
            if (!entry.Gates.Any(g => g.ObjectName == plan.EntryGateObject && g.Kind == GateKind.Entry))
                Fail("invariant:plan-entry-gate-missing", plan.EntryHkScene + "/" + plan.EntryGateObject);
            foreach (ScenePlan s in plan.Scenes)
                foreach (GatePlan g in s.Gates)
                {
                    if (g.Kind != GateKind.Internal) continue;
                    ScenePlan t;
                    if (g.TargetScene == null || !plan.ByHk.TryGetValue(g.TargetScene, out t)) { Fail("invariant:plan-internal-target-missing", s.HkScene + "/" + g.ObjectName + " -> " + g.TargetScene); continue; }
                    if (!t.Gates.Any(x => x.ObjectName == g.TargetEntry)) Fail("invariant:plan-internal-entry-missing", s.HkScene + "/" + g.ObjectName + " -> " + g.TargetScene + "/" + g.TargetEntry);
                    if (t == s) Fail("invariant:plan-self-loop-internal", s.HkScene + "/" + g.ObjectName);
                }
        }

        static void CheckLayout(LoadedPack pack, MapLayout lay, string entry)
        {
            R.LayoutRooms = lay.Rooms.Count;
            foreach (string pr in lay.Problems)
                if (pr.StartsWith("Map layout failed", StringComparison.Ordinal))
                {
                    // MapLayout.Build swallows exceptions: re-run the private BuildInner to get the stack trace.
                    string trace = pr;
                    try
                    {
                        MapLayout m2 = new MapLayout();
                        typeof(MapLayout).GetMethod("BuildInner", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(m2, new object[] { pack.Levels, entry });
                    }
                    catch (TargetInvocationException tie) { trace = tie.InnerException.ToString(); }
                    catch (Exception e) { trace = e.ToString(); }
                    string type = trace.Split(':')[0].Trim();
                    int dot = type.LastIndexOf('.');
                    if (dot >= 0) type = type.Substring(dot + 1);
                    Fail("swallowed:MapLayout.Build:" + type + "@" + Frame(trace), pr, trace);
                }
            if (lay.Rooms.Count != pack.Levels.Count) Fail("invariant:layout-room-count", lay.Rooms.Count + " rooms for " + pack.Levels.Count + " levels");
            if (lay.Rooms.Count == 0) return;
            foreach (MapRoom r in lay.Rooms)
                if (!Finite(r.X) || !Finite(r.Y) || !Finite(r.W) || !Finite(r.H) || !Finite(r.MaxX) || !Finite(r.MaxY) || r.W <= 0 || r.H <= 0)
                    Fail("invariant:layout-nonfinite-room", r.Name + " at (" + r.X + "," + r.Y + ") size " + r.W + "x" + r.H);
            for (int i = 0; i < lay.Rooms.Count; i++)
                for (int j = i + 1; j < lay.Rooms.Count; j++)
                {
                    MapRoom a = lay.Rooms[i], b = lay.Rooms[j];
                    if (!Finite(a.X) || !Finite(b.X) || !Finite(a.Y) || !Finite(b.Y)) continue;
                    double mag = Math.Max(Math.Max(Math.Abs(a.X), Math.Abs(a.MaxX)), Math.Max(Math.Abs(b.X), Math.Abs(b.MaxX)));
                    mag = Math.Max(mag, Math.Max(Math.Max(Math.Abs(a.Y), Math.Abs(a.MaxY)), Math.Max(Math.Abs(b.Y), Math.Abs(b.MaxY))));
                    double eps = 0.01 + mag * 1e-6;
                    double ox = Math.Min((double)a.MaxX, b.MaxX) - Math.Max((double)a.X, b.X);
                    double oy = Math.Min((double)a.MaxY, b.MaxY) - Math.Max((double)a.Y, b.Y);
                    if (ox > eps && oy > eps) Fail("invariant:layout-overlap", a.Name + " [" + a.X + "," + a.Y + " " + a.W + "x" + a.H + "] overlaps " + b.Name + " [" + b.X + "," + b.Y + " " + b.W + "x" + b.H + "] by " + ox.ToString("0.###") + "x" + oy.ToString("0.###"));
                }
            string expectEntry = entry != null && lay.Get(entry) != null ? entry : lay.Rooms[0].Name;
            if (lay.Entry != expectEntry) Fail("invariant:layout-entry", "layout entry " + lay.Entry + " expected " + expectEntry);
            MapRoom er = lay.Get(lay.Entry);
            if (er == null || !er.Reachable) Fail("invariant:layout-entry-unreachable", lay.Entry);
            // Reachability oracle: undirected BFS over in-pack, non-self gates with finite coordinates.
            Dictionary<string, List<string>> adj = new Dictionary<string, List<string>>();
            foreach (LevelData l in pack.Levels) adj[l.Name] = new List<string>();
            foreach (LevelData l in pack.Levels)
                foreach (GateData g in l.Gates)
                    if (g != null && Finite(g.X) && Finite(g.Y) && !string.IsNullOrEmpty(g.TargetScene) && g.TargetScene != l.Name && adj.ContainsKey(g.TargetScene))
                    { adj[l.Name].Add(g.TargetScene); adj[g.TargetScene].Add(l.Name); }
            HashSet<string> seen = new HashSet<string> { lay.Entry };
            Queue<string> q = new Queue<string>(); q.Enqueue(lay.Entry);
            while (q.Count > 0) foreach (string n in adj[q.Dequeue()]) if (seen.Add(n)) q.Enqueue(n);
            foreach (MapRoom r in lay.Rooms)
                if (r.Reachable != seen.Contains(r.Name)) Fail("invariant:layout-reachability", r.Name + " Reachable=" + r.Reachable + " oracle=" + seen.Contains(r.Name));
        }

        static void CheckImage(MapImage img, int maxDim, string scene, string how)
        {
            if (img == null) return;
            if (img.Width < 4 || img.Height < 4 || img.Width > maxDim || img.Height > maxDim)
                Fail("invariant:art-size", scene + " (" + how + "): " + img.Width + "x" + img.Height + " max " + maxDim);
            if (img.Rgba == null || img.Rgba.LongLength != (long)img.Width * img.Height * 4)
                Fail("invariant:art-buffer", scene + " (" + how + ")");
            if (!Finite(img.Scale) || img.Scale <= 0) Fail("invariant:art-scale", scene + " (" + how + "): scale " + img.Scale);
            else
            {
                byte r, g, b, a;
                img.Get(0, 0, out r, out g, out b, out a);
                if (r != MapArt.Border[0] || a != MapArt.Border[3]) Fail("invariant:art-border", scene + " (" + how + ")");
            }
        }

        // ------------------------------------------------------------------------------------------ WAV
        static byte[] MakeWav(Random rng, int ch, int rate, int bits, int fmtTag, short[] samples, bool junk, bool ext, out short[] expected)
        {
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(0); w.Write(Encoding.ASCII.GetBytes("WAVE"));
            if (junk)
            {
                int n = rng.Next(0, 9);
                w.Write(Encoding.ASCII.GetBytes("LIST")); w.Write(n); w.Write(new byte[n]); if ((n & 1) == 1) w.Write((byte)0);
            }
            w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write(ext ? 40 : 16);
            w.Write((short)(ext ? 0xFFFE : fmtTag)); w.Write((short)ch); w.Write(rate); w.Write(rate * ch * bits / 8); w.Write((short)(ch * bits / 8)); w.Write((short)bits);
            if (ext) { w.Write((short)22); w.Write((short)bits); w.Write(0); w.Write((short)fmtTag); w.Write(new byte[14]); }
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(samples.Length * 2);
            foreach (short s in samples) w.Write(s);
            w.Flush();
            byte[] b = ms.ToArray();
            BitConverter.GetBytes(b.Length - 8).CopyTo(b, 4);
            expected = samples;
            return b;
        }

        static void CheckWavResult(WavData d, string err, int inputLen, string tag)
        {
            if (d == null && err == null) Fail("invariant:wav-null-without-error", tag);
            if (d != null && err != null) Fail("invariant:wav-result-with-error", tag + ": " + err);
            if (d == null && err != null && !KnownWavErrors.Any(k => err.StartsWith(k, StringComparison.Ordinal)))
                Fail("swallowed:WavParser.Parse:" + err, tag + ": unexpected error text (caught exception?) '" + err + "'");
            if (d == null) return;
            if (d.Channels < 1 || d.Channels > 8 || d.Frames <= 0 || d.Samples == null || d.Samples.Length != d.Frames * d.Channels)
                Fail("invariant:wav-shape", tag + ": ch=" + d.Channels + " frames=" + d.Frames);
            if (inputLen >= 0 && d.Samples != null && (long)d.Samples.Length * 2 > inputLen) Fail("invariant:wav-more-samples-than-bytes", tag);
            if (d.Samples != null) foreach (float s in d.Samples) if (!(s >= -1f && s <= 1f)) { Fail("invariant:wav-sample-range", tag); break; }
        }

        static void WavFuzz(Random rng)
        {
            for (int k = 0; k < 6; k++)
            {
                int ch = rng.Next(1, 3), rate = new[] { 8000, 22050, 44100, 48000 }[rng.Next(4)];
                short[] smp = new short[ch * rng.Next(1, 300)];
                for (int i = 0; i < smp.Length; i++) smp[i] = (short)rng.Next(short.MinValue, short.MaxValue + 1);
                short[] exp;
                bool ext = rng.Next(4) == 0, junk = rng.Next(3) == 0;
                byte[] good = MakeWav(rng, ch, rate, 16, 1, smp, junk, ext, out exp);
                // oracle: a valid file decodes exactly
                string err = null;
                WavData d = Timed("WavParser.Parse", () => WavParser.Parse(good, out err));
                CheckWavResult(d, err, good.Length, "valid");
                if (d == null) Fail("oracle:wav-valid-rejected", "valid PCM16 (ext=" + ext + ", junk=" + junk + ") rejected: " + err);
                else if (d.Channels != ch || d.SampleRate != rate || d.Frames * ch != exp.Length || Enumerable.Range(0, exp.Length).Any(i => d.Samples[i] != exp[i] / 32768f))
                    Fail("oracle:wav-decode-mismatch", "ch=" + ch + " rate=" + rate);
                // oracle: data size 0xFFFFFFFF / larger than the file (streamed/truncated) decodes the samples present
                byte[] big = (byte[])good.Clone();
                int dpos = IndexOf(big, "data");
                uint fake = rng.Next(2) == 0 ? 0xFFFFFFFFu : (uint)(exp.Length * 2 + 1000);
                BitConverter.GetBytes(fake).CopyTo(big, dpos + 4);
                WavData d2 = Timed("WavParser.Parse", () => WavParser.Parse(big, out err));
                CheckWavResult(d2, err, big.Length, "oversize-data");
                if (d2 == null || d2.Frames * ch != exp.Length)
                    Fail("oracle:wav-oversized-data-size-" + (fake == 0xFFFFFFFFu ? "ffffffff" : "small"), "data chunk size 0x" + fake.ToString("X8") + " over a complete file: " + (d2 == null ? "rejected: " + err : d2.Frames + " frames"));
                // mutations: truncation, random bytes, random chunk sizes, random formats
                for (int m = 0; m < 8; m++)
                {
                    byte[] b = (byte[])good.Clone();
                    switch (rng.Next(6))
                    {
                        case 0: Array.Resize(ref b, rng.Next(0, b.Length)); break;
                        case 1: for (int i = 0; i < 1 + rng.Next(8); i++) b[rng.Next(b.Length)] = (byte)rng.Next(256); break;
                        case 2:
                            {
                                int[] offs = { 4, 16, dpos + 4 };
                                int o = offs[rng.Next(offs.Length)];
                                uint[] vals = { 0, 1, 0x7FFFFFFF, 0x80000000, 0xFFFFFFFF, 0xFFFFFFFE, (uint)rng.Next() };
                                if (o + 4 <= b.Length) BitConverter.GetBytes(vals[rng.Next(vals.Length)]).CopyTo(b, o);
                                break;
                            }
                        case 3: b = new byte[rng.Next(0, 64)]; rng.NextBytes(b); if (b.Length >= 12 && rng.Next(2) == 0) { Encoding.ASCII.GetBytes("RIFF").CopyTo(b, 0); Encoding.ASCII.GetBytes("WAVE").CopyTo(b, 8); } break;
                        case 4: { int fo = IndexOf(b, "fmt "); if (fo >= 0) { BitConverter.GetBytes((short)rng.Next(-5, 70000)).CopyTo(b, fo + 8 + 2 * rng.Next(2)); BitConverter.GetBytes(rng.Next(-1000, 500000)).CopyTo(b, fo + 12); } break; }
                        default: Array.Resize(ref b, b.Length + rng.Next(1, 20)); break;
                    }
                    byte[] bb = b;
                    WavData dm = Timed("WavParser.Parse", () => WavParser.Parse(bb, out err));
                    CheckWavResult(dm, err, bb.Length, "mutated");
                }
            }
            string e2;
            if (WavParser.Parse(new byte[0], out e2) != null) Fail("invariant:wav-empty-accepted", "");
        }

        static int IndexOf(byte[] b, string tag)
        {
            for (int i = 12; i + 4 <= b.Length; i++)
                if (b[i] == tag[0] && b[i + 1] == tag[1] && b[i + 2] == tag[2] && b[i + 3] == tag[3]) return i;
            return -1;
        }

        // ------------------------------------------------------------------------------------------ out-of-contract API calls
        static void ApiFuzz(LoadedPack pack, Random rng)
        {
            // (1) MapArt: a terrain rectangle covering the whole room, with far corners (+-10^k), must fill the room.
            int k = rng.Next(2, 13);   // +-1e2 and more cover the 40 x 20 room
            float m = (float)Math.Pow(10, k);
            LevelData big = new LevelData { Name = "Big", Width = 40, Height = 20 };
            big.Colliders.Add(new ColliderData { Shape = "poly", Role = "terrain", Points = new List<float[]> { new[] { -m, -m }, new[] { m, -m }, new[] { m, m }, new[] { -m, m } } });
            MapImage img = Timed("api:MapArt.Render", () => MapArt.Render(big));
            if (img != null)
            {
                byte r, g, b, a;
                img.Get(img.Width / 2, img.Height / 2, out r, out g, out b, out a);
                if (r != MapArt.Solid[0] || g != MapArt.Solid[1] || b != MapArt.Solid[2])
                    Fail("oracle:art-huge-poly-not-filled", "room-covering terrain rectangle with corners at +-1e" + k + " is not drawn (centre pixel " + r + "," + g + "," + b + ")");
            }
            // (2) (the far zig-zag edge case is produced by the pack generator, see gen.py m_collider op 8)

            // (3) WorldPlan/MapLayout with raw level lists PackLoader would never produce.
            if (pack == null || !pack.Ok) return;
            List<LevelData> lv = new List<LevelData>(pack.Levels);
            int op = rng.Next(4);
            if (op == 0) lv.Add(null);
            else if (op == 1)
            {
                // a second level object with an existing name (and its own gate)
                LevelData dup = new LevelData { Name = lv[0].Name, Width = 40, Height = 20 };
                dup.Gates.Add(new GateData { Name = "left1", X = 0.5f, Y = 5, TargetScene = "Aqueduct_04" });
                lv.Insert(rng.Next(lv.Count + 1), dup);
                if (rng.Next(2) == 0) { List<LevelData> nogates = new List<LevelData>(); foreach (LevelData l in lv) nogates.Add(l == dup ? l : Strip(l)); lv = nogates; }
            }
            else if (op == 2) lv.Add(new LevelData { Name = "NullGates", Width = 40, Height = 20, Gates = null });
            else lv.Add(new LevelData { Name = null, Width = float.NaN, Height = -1 });
            List<LevelData> lvf = lv;
            Timed("api:WorldPlan.Build(raw list)", () => WorldPlan.Build(lvf, "", "", "Waterways_01", "door_bilewater"));
            MapLayout la = Timed("api:MapLayout.Build(raw list)", () => MapLayout.Build(lvf, null));
            if (la != null)
                foreach (string pr in la.Problems)
                    if (pr.StartsWith("Map layout failed", StringComparison.Ordinal)) Fail("swallowed:api:MapLayout.Build(raw list)", pr);
            foreach (LevelData l in lvf) Timed("api:MapArt.Render(raw)", () => MapArt.Render(l));
        }

        static LevelData Strip(LevelData l)
        {
            if (l == null) return null;
            return new LevelData { Name = l.Name, Width = l.Width, Height = l.Height, Colliders = l.Colliders, Sprites = l.Sprites, Enemies = l.Enemies, Gates = new List<GateData>() };
        }
    }
}
