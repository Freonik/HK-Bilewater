// Loads and validates a level pack (pack.json + scenes/*/level.json). Unity-free so it can be unit-tested with
// plain mono (tests/core). Never throws: every problem is collected in Errors / Warnings.
using System;
using System.Collections.Generic;
using System.IO;
using Bilewater.Pack;
using Bilewater.World;
using Newtonsoft.Json;

namespace Bilewater.Core
{
    public class LoadedPack
    {
        public string Root;
        public PackManifest Manifest;
        /// <summary>Valid levels, in pack.json order.</summary>
        public readonly List<LevelData> Levels = new List<LevelData>();
        public readonly Dictionary<string, LevelData> ByName = new Dictionary<string, LevelData>();
        /// <summary>Silksong scene name -> absolute folder of its level.json.</summary>
        public readonly Dictionary<string, string> LevelDirs = new Dictionary<string, string>();
        public readonly List<string> Errors = new List<string>();
        public readonly List<string> Warnings = new List<string>();
        public bool HasMaggots;

        public bool Ok { get { return Errors.Count == 0 && Manifest != null && Levels.Count > 0; } }

        /// <summary>Absolute path of a music file. <paramref name="keyOrPath"/> is a manifest music key ("area", "boss")
        /// or a path relative to the level folder or to the pack root. Null if nothing exists.</summary>
        public string ResolveMusic(string keyOrPath, string levelName)
        {
            if (string.IsNullOrEmpty(keyOrPath) || Root == null) return null;
            string rel;
            if (Manifest != null && Manifest.Music != null && Manifest.Music.TryGetValue(keyOrPath, out rel) && !string.IsNullOrEmpty(rel))
                keyOrPath = rel;
            // Pack-relative paths only: rooted paths, '..' and names Windows cannot open never resolve, and the
            // resolved file must stay inside the pack (PackPaths.Resolve).
            try
            {
                string dir;
                if (levelName != null && LevelDirs.TryGetValue(levelName, out dir))
                {
                    string p = PackPaths.Resolve(Root, dir, keyOrPath);
                    if (p != null && File.Exists(p)) return p;
                }
                string q = PackPaths.Resolve(Root, Root, keyOrPath);
                if (q != null && File.Exists(q)) return q;
            }
            catch (Exception) { }
            return null;
        }
    }

    public static class PackLoader
    {
        /// <summary>Minimum room size for the HK camera (2 x 14.6, 2 x 8.3).</summary>
        public const float MinWidth = 29.2f, MinHeight = 16.6f;

        public static LoadedPack Load(string root)
        {
            LoadedPack pack = new LoadedPack { Root = root };
            try { LoadInner(pack, root); }
            catch (Exception e) { pack.Errors.Add("Unexpected error while reading the pack: " + e); }
            return pack;
        }

        private static void LoadInner(LoadedPack pack, string root)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            {
                pack.Errors.Add("Pack folder not found: '" + root + "'. Run the extractor (see README) or set PackPath in the global settings.");
                return;
            }
            string manifestPath = Path.Combine(root, "pack.json");
            if (!File.Exists(manifestPath)) { pack.Errors.Add("pack.json not found in " + root); return; }

            PackManifest m;
            try { m = JsonConvert.DeserializeObject<PackManifest>(File.ReadAllText(manifestPath)); }
            catch (Exception e) { pack.Errors.Add("pack.json is not valid JSON: " + e.Message); return; }
            if (m == null) { pack.Errors.Add("pack.json is empty."); return; }
            if (m.Format != PackFormat.Current)
            {
                pack.Errors.Add("pack.json format " + m.Format + " is not supported (expected " + PackFormat.Current + "). Re-run the extractor that matches this mod version.");
                return;
            }
            if (m.Scenes == null) m.Scenes = new List<string>();
            if (m.Music == null) m.Music = new Dictionary<string, string>();
            pack.Manifest = m;
            if (m.Scenes.Count == 0) { pack.Errors.Add("pack.json lists no scenes."); return; }

            foreach (string scene in m.Scenes)
            {
                if (!SceneNames.IsSafeName(scene)) { pack.Warnings.Add("Invalid scene name in pack.json: '" + Printable(scene) + "', skipped."); continue; }
                if (pack.ByName.ContainsKey(scene)) { pack.Warnings.Add("Scene " + scene + " listed twice, second entry ignored."); continue; }
                string dir = PackPaths.Resolve(root, Path.Combine(root, "scenes"), scene);
                if (dir == null) { pack.Warnings.Add("Invalid scene name in pack.json: '" + Printable(scene) + "', skipped."); continue; }
                string file = Path.Combine(dir, "level.json");
                if (!File.Exists(file)) { pack.Warnings.Add(scene + ": level.json missing, scene skipped."); continue; }
                LevelData lvl;
                try { lvl = JsonConvert.DeserializeObject<LevelData>(File.ReadAllText(file)); }
                catch (Exception e) { pack.Warnings.Add(scene + ": level.json is not valid JSON (" + e.Message + "), scene skipped."); continue; }
                if (lvl == null) { pack.Warnings.Add(scene + ": level.json is empty, scene skipped."); continue; }
                if (!ValidateLevel(pack, scene, dir, lvl)) continue;
                pack.Levels.Add(lvl);
                pack.ByName[scene] = lvl;
                pack.LevelDirs[scene] = dir;
            }
            if (pack.Levels.Count == 0) { pack.Errors.Add("No usable scene in the pack."); return; }

            foreach (KeyValuePair<string, string> kv in m.Music)
            {
                if (kv.Value != null && !PackPaths.IsSafeRelativePath(kv.Value))
                    pack.Warnings.Add("Music '" + kv.Key + "' -> '" + kv.Value + "' is not a safe pack-relative path (music disabled for it).");
                else if (pack.ResolveMusic(kv.Key, null) == null)
                    pack.Warnings.Add("Music '" + kv.Key + "' -> '" + kv.Value + "' not found (music disabled for it).");
            }
        }

        private static bool Finite(float f) { return !float.IsNaN(f) && !float.IsInfinity(f); }

        /// <summary>Control characters escaped for log lines.</summary>
        private static string Printable(string s)
        {
            if (s == null) return "";
            System.Text.StringBuilder sb = new System.Text.StringBuilder(s.Length);
            foreach (char c in s) if (c < 32 || c == 127) sb.Append("\\u").Append(((int)c).ToString("x4")); else sb.Append(c);
            return sb.ToString();
        }

        /// <summary>Fixes what can be fixed (nulls, sizes, bad entries removed) and returns false if unusable.</summary>
        private static bool ValidateLevel(LoadedPack pack, string scene, string dir, LevelData lvl)
        {
            if (lvl.Name != scene)
            {
                if (!string.IsNullOrEmpty(lvl.Name)) pack.Warnings.Add(scene + ": level name '" + lvl.Name + "' differs from its folder; folder name used.");
                lvl.Name = scene;
            }
            if (!Finite(lvl.Width) || !Finite(lvl.Height) || lvl.Width <= 0f || lvl.Height <= 0f)
            {
                pack.Warnings.Add(scene + ": invalid size " + lvl.Width + "x" + lvl.Height + ", scene skipped.");
                return false;
            }
            if (lvl.Width < MinWidth || lvl.Height < MinHeight)
            {
                pack.Warnings.Add(scene + ": room " + lvl.Width + "x" + lvl.Height + " is smaller than the HK camera, padded.");
                lvl.Width = Math.Max(lvl.Width, MinWidth);
                lvl.Height = Math.Max(lvl.Height, MinHeight);
            }
            if (lvl.Sprites == null) lvl.Sprites = new List<SpriteData>();
            if (lvl.Colliders == null) lvl.Colliders = new List<ColliderData>();
            if (lvl.Gates == null) lvl.Gates = new List<GateData>();
            if (lvl.Enemies == null) lvl.Enemies = new List<EnemySpawn>();

            int missing = 0, badSprites = 0, badPaths = 0;
            string firstMissing = null, firstBadPath = null;
            List<SpriteData> sprites = new List<SpriteData>(lvl.Sprites.Count);
            foreach (SpriteData s in lvl.Sprites)
            {
                if (s == null || string.IsNullOrEmpty(s.Png) || !Finite(s.X) || !Finite(s.Y) || !Finite(s.Z)) { badSprites++; continue; }
                // Per-entry path check: an unsafe path drops this sprite only (never the whole pack).
                string png = PackPaths.Resolve(pack.Root, dir, s.Png);
                if (png == null) { badPaths++; if (firstBadPath == null) firstBadPath = s.Png; continue; }
                if (!File.Exists(png)) { missing++; if (firstMissing == null) firstMissing = s.Png; continue; }
                // Python's json writes NaN/Infinity literals, which Json.NET accepts: a NaN scale/rotation puts the
                // renderer at an invalid AABB (Unity error every frame), a NaN ppu/pivot breaks Sprite.Create.
                if (!Finite(s.Sx)) s.Sx = 1f;
                if (!Finite(s.Sy)) s.Sy = 1f;
                if (!Finite(s.Rot)) s.Rot = 0f;
                if (!Finite(s.Ppu) || s.Ppu <= 0f) s.Ppu = 64f;
                if (!Finite(s.PivotX)) s.PivotX = 0.5f;
                if (!Finite(s.PivotY)) s.PivotY = 0.5f;
                sprites.Add(s);
            }
            lvl.Sprites = sprites;
            if (badSprites > 0) pack.Warnings.Add(scene + ": " + badSprites + " invalid sprite entries dropped.");
            if (badPaths > 0) pack.Warnings.Add(scene + ": " + badPaths + " sprite entries with an unsafe png path dropped (first: '" + Printable(firstBadPath) + "').");
            if (missing > 0) pack.Warnings.Add(scene + ": " + missing + " sprite PNGs missing (first: " + firstMissing + ").");

            List<ColliderData> cols = new List<ColliderData>(lvl.Colliders.Count);
            int badCols = 0;
            foreach (ColliderData c in lvl.Colliders)
            {
                if (c == null || c.Points == null) { badCols++; continue; }
                bool finite = true;
                foreach (float[] p in c.Points) if (p == null || p.Length < 2 || !Finite(p[0]) || !Finite(p[1])) { finite = false; break; }
                bool poly = c.Shape == "poly", edge = c.Shape == "edge";
                if (!finite || (!poly && !edge) || (poly && c.Points.Count < 3) || (edge && c.Points.Count < 2)) { badCols++; continue; }
                if (c.Role == null) c.Role = ColliderRole.Terrain;
                if (!IsKnownRole(c.Role))
                {
                    pack.Warnings.Add(scene + ": unknown collider role '" + c.Role + "' treated as 'other'.");
                    c.Role = ColliderRole.Other;
                }
                if (c.Role == ColliderRole.MaggotWater) pack.HasMaggots = true;
                cols.Add(c);
            }
            lvl.Colliders = cols;
            if (badCols > 0) pack.Warnings.Add(scene + ": " + badCols + " invalid colliders dropped.");

            List<GateData> gates = new List<GateData>();
            foreach (GateData g in lvl.Gates)
            {
                if (g == null || string.IsNullOrEmpty(g.Name) || !Finite(g.X) || !Finite(g.Y)) { pack.Warnings.Add(scene + ": invalid gate dropped."); continue; }
                if (!Finite(g.W) || g.W <= 0f) g.W = 1f;
                if (!Finite(g.H) || g.H <= 0f) g.H = 4f;
                if (!Finite(g.RespawnX) || !Finite(g.RespawnY)) { g.RespawnX = 0f; g.RespawnY = 0f; }
                if (GateNames.FromName(g.Name) == GatePos.Unknown)
                    pack.Warnings.Add(scene + ": gate '" + g.Name + "' has no HK position keyword; renamed by position.");
                gates.Add(g);
            }
            lvl.Gates = gates;

            List<EnemySpawn> enemies = new List<EnemySpawn>();
            foreach (EnemySpawn e in lvl.Enemies)
            {
                if (e == null || string.IsNullOrEmpty(e.Type) || !Finite(e.X) || !Finite(e.Y)) { pack.Warnings.Add(scene + ": invalid enemy dropped."); continue; }
                enemies.Add(e);
            }
            lvl.Enemies = enemies;
            if (lvl.Boss != null && (string.IsNullOrEmpty(lvl.Boss.Type) || !Finite(lvl.Boss.X) || !Finite(lvl.Boss.Y)))
            {
                pack.Warnings.Add(scene + ": invalid boss entry dropped.");
                lvl.Boss = null;
            }
            return true;
        }

        public static bool IsKnownRole(string r)
        {
            return r == ColliderRole.Terrain || r == ColliderRole.Spikes || r == ColliderRole.MaggotWater || r == ColliderRole.Water
                   || r == ColliderRole.Damage || r == ColliderRole.CameraLock || r == ColliderRole.Other;
        }
    }
}
