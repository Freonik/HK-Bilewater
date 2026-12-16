// CONTRACT FILE. Loads actor animation frames (actors/<Actor>/actor.json + PNGs) from the level pack
// and caches them as Unity Sprites. When an actor is missing it returns a placeholder (a coloured box)
// so the mod still works with a partial pack.
using System;
using System.Collections.Generic;
using System.IO;
using Bilewater.Pack;
using Newtonsoft.Json;
using UnityEngine;

namespace Bilewater.Actors
{
    public class AnimClip
    {
        public string Name;
        public float Fps = 12f;
        public bool Loop = true;
        public List<Sprite> Frames = new List<Sprite>();
    }

    public class ActorSprites
    {
        public string Name;
        public bool IsPlaceholder;
        public Dictionary<string, AnimClip> Clips = new Dictionary<string, AnimClip>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Returns the first clip whose name equals one of the candidates (case-insensitive), then the first
        /// clip whose name CONTAINS one of the candidates, else null. Lets AI code ask for "Attack", "Spit" etc.
        /// without knowing the exact tk2d clip names of Silksong.</summary>
        public AnimClip Find(params string[] candidates)
        {
            AnimClip c;
            foreach (string n in candidates)
                if (n != null && Clips.TryGetValue(n, out c)) return c;
            foreach (string n in candidates)
            {
                if (string.IsNullOrEmpty(n)) continue;
                foreach (KeyValuePair<string, AnimClip> kv in Clips)
                    if (kv.Key.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0) return kv.Value;
            }
            return null;
        }
    }

    public static class ActorLibrary
    {
        /// <summary>Absolute path of the level pack root. Set by the core before any actor is requested.</summary>
        public static string PackRoot;

        private static readonly Dictionary<string, ActorSprites> cache = new Dictionary<string, ActorSprites>();

        public static void ClearCache() { cache.Clear(); }

        public static ActorSprites Get(string actorName, Color placeholderColor, Vector2 placeholderSize)
        {
            ActorSprites a;
            if (cache.TryGetValue(actorName, out a)) return a;
            a = TryLoad(actorName) ?? MakePlaceholder(actorName, placeholderColor, placeholderSize);
            cache[actorName] = a;
            return a;
        }

        private static ActorSprites TryLoad(string actorName)
        {
            if (string.IsNullOrEmpty(PackRoot)) return null;
            // actor folder and frame PNGs: pack-relative, never outside the pack (PackPaths, same rule as the validator)
            string dir = PackPaths.Resolve(PackRoot, Path.Combine(PackRoot, "actors"), actorName);
            if (dir == null)
            {
                Modding.Logger.LogWarn("[Bilewater] Actor name '" + actorName + "' is not a safe folder name, using placeholder.");
                return null;
            }
            string json = Path.Combine(dir, "actor.json");
            if (!File.Exists(json)) return null;
            try
            {
                ActorData data = JsonConvert.DeserializeObject<ActorData>(File.ReadAllText(json));
                if (data == null || data.Clips == null || data.Clips.Count == 0) return null;
                ActorSprites a = new ActorSprites { Name = actorName };
                foreach (KeyValuePair<string, ClipData> kv in data.Clips)
                {
                    if (kv.Value == null || kv.Value.Frames == null) continue;
                    AnimClip clip = new AnimClip { Name = kv.Key, Fps = kv.Value.Fps > 0f ? kv.Value.Fps : 12f, Loop = kv.Value.Loop };
                    foreach (FrameData f in kv.Value.Frames)
                    {
                        if (f == null) continue;
                        string png = PackPaths.Resolve(PackRoot, dir, f.Png);
                        if (png == null)
                        {
                            Modding.Logger.LogWarn("[Bilewater] Actor " + actorName + ": unsafe frame path '" + f.Png + "' skipped.");
                            continue;
                        }
                        Sprite s = SpriteLoader.Load(png, f.Ppu, new Vector2(f.PivotX, f.PivotY));
                        if (s != null) clip.Frames.Add(s);
                    }
                    if (clip.Frames.Count > 0) a.Clips[kv.Key] = clip;
                }
                return a.Clips.Count > 0 ? a : null;
            }
            catch (Exception e)
            {
                Modding.Logger.LogError("[Bilewater] Failed to load actor " + actorName + ": " + e);
                return null;
            }
        }

        private static ActorSprites MakePlaceholder(string actorName, Color color, Vector2 size)
        {
            Modding.Logger.LogWarn("[Bilewater] Actor '" + actorName + "' not in pack, using placeholder box.");
            ActorSprites a = new ActorSprites { Name = actorName, IsPlaceholder = true };
            AnimClip idle = new AnimClip { Name = "Idle", Fps = 1f, Loop = true };
            idle.Frames.Add(SpriteLoader.Box(color, size));
            a.Clips["Idle"] = idle;
            return a;
        }
    }

    /// <summary>PNG -> Sprite helper with a cache keyed by path+ppu+pivot.</summary>
    public static class SpriteLoader
    {
        private static readonly Dictionary<string, Sprite> cache = new Dictionary<string, Sprite>();

        public static void ClearCache() { cache.Clear(); }

        public static Sprite Load(string file, float ppu, Vector2 pivot)
        {
            string key = file + "|" + ppu + "|" + pivot.x + "|" + pivot.y;
            Sprite s;
            if (cache.TryGetValue(key, out s) && s != null) return s;
            if (!File.Exists(file))
            {
                Modding.Logger.LogWarn("[Bilewater] Missing PNG " + file);
                return null;
            }
            Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(File.ReadAllBytes(file), true))
            {
                Modding.Logger.LogWarn("[Bilewater] Could not decode PNG " + file);
                return null;
            }
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;
            s = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), pivot, ppu <= 0f ? 64f : ppu, 0, SpriteMeshType.FullRect);
            cache[key] = s;
            return s;
        }

        /// <summary>Solid colour box sprite of the given world size (64 ppu), pivot at bottom centre.</summary>
        public static Sprite Box(Color color, Vector2 size)
        {
            int w = Mathf.Max(4, Mathf.RoundToInt(size.x * 16f));
            int h = Mathf.Max(4, Mathf.RoundToInt(size.y * 16f));
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            Color[] px = new Color[w * h];
            for (int i = 0; i < px.Length; i++)
            {
                int x = i % w, y = i / w;
                bool border = x == 0 || y == 0 || x == w - 1 || y == h - 1;
                px[i] = border ? Color.black : color;
            }
            tex.SetPixels(px);
            tex.Apply(false, true);
            return Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0f), 16f);
        }
    }
}
