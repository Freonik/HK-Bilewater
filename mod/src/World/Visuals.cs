// Post-processes the room art built by RoomBuilder (RoomBuilder.RoomBuilt): HK-safe draw order, sliced/tiled sprites
// (SpriteRenderer.drawMode) and camera-following sprites (SpriteData.parallax). Pack fields: Pack/PackModel.Visuals.cs.
// Install once with Visuals.Install() (docs/CONTRACT_REQUESTS.md "VISUALS"). Rules: docs/SFX.md "Draw order".
// C# 7 only.
using System;
using System.Collections.Generic;
using Bilewater.Core;
using Bilewater.Pack;
using UnityEngine;

namespace Bilewater.World
{
    public static class Visuals
    {
        /// <summary>|z| below this is the gameplay plane (same value as the extractor's Z_EPS).</summary>
        public const float ZEps = 0.05f;
        /// <summary>Back band: sortingOrder = BackBase + hkOrder (hkOrder &lt;= -1), always below the hero (0) and the
        /// mod's enemies/projectiles (8..12) and the Waterways door (-1).</summary>
        public const int BackBase = -100;
        /// <summary>Front band: sortingOrder = max(hero order, 12) + FrontGap + hkOrder - 1.</summary>
        public const int FrontGap = 100;
        public const int OrderLimit = 32000;

        private static bool installed;

        /// <summary>Subscribes to RoomBuilder.RoomBuilt. Idempotent.</summary>
        public static void Install()
        {
            if (installed) return;
            installed = true;
            RoomBuilder.RoomBuilt += OnRoomBuilt;
            Log.Info("Visuals installed (draw order, sliced/tiled sprites, camera-following sprites).");
        }

        private static void OnRoomBuilt(RoomBuilder.Room room)
        {
            if (room == null || room.Root == null || room.Level == null) return;
            Apply(room.Level, room.Root);
        }

        // ------------------------------------------------------------------------------------------ pure rules
        private static readonly string[] BackWords = { "bg", "background", "back ground", "behind", "far", "sky" };
        private static readonly string[] FrontWords = { "fg", "foreground", "fore ground", "front", "over", "overlay", "vignette", "hud" };

        /// <summary>Canonical sorting-layer order used only when the pack has no hkOrder (HK's layer names; Silksong's
        /// are assumed similar). Unknown names rank as Default.</summary>
        private static readonly string[] LayerGuess =
        {
            "Far BG 2", "Far BG 1", "Mid BG", "Immediate BG", "Default", "Actors", "Player", "Tiles", "MID Dressing",
            "Immediate FG", "Far FG", "Vignette", "Over", "HUD"
        };

        private static bool HasWord(string name, string[] words)
        {
            // words are separated by anything that is not a letter ("Far BG 2", "FG_Dressing", "BG2")
            string n = name.ToLowerInvariant();
            foreach (string w in words)
            {
                int i = n.IndexOf(w, StringComparison.Ordinal);
                while (i >= 0)
                {
                    bool startOk = i == 0 || !char.IsLetter(n[i - 1]);
                    int end = i + w.Length;
                    bool endOk = end >= n.Length || !char.IsLetter(n[end]);
                    if (startOk && endOk) return true;
                    i = n.IndexOf(w, i + 1, StringComparison.Ordinal);
                }
            }
            return false;
        }

        /// <summary>The extractor's rule (bwx/sprites.py sort_band): a background-named sorting layer -> back,
        /// a foreground-named one -> front, otherwise z &lt; -ZEps -> front, else back.</summary>
        public static bool IsFront(float z, string layer)
        {
            if (!string.IsNullOrEmpty(layer))
            {
                bool front = HasWord(layer, FrontWords);
                if (HasWord(layer, BackWords) && !front) return false;
                if (front) return true;
            }
            return z < -ZEps;
        }

        private static int LayerRank(string layer)
        {
            string n = string.IsNullOrEmpty(layer) ? "Default" : layer;
            for (int i = 0; i < LayerGuess.Length; i++)
                if (string.Equals(LayerGuess[i], n, StringComparison.OrdinalIgnoreCase)) return i;
            return 4; // Default
        }

        /// <summary>hkOrder for every sprite: the pack value when set, else computed like the extractor (dense rank of
        /// (layer, order) inside each band). Returned array is parallel to <paramref name="sprites"/>.</summary>
        public static int[] HkOrders(IList<SpriteData> sprites)
        {
            int[] res = new int[sprites.Count];
            var back = new SortedSet<long>();
            var front = new SortedSet<long>();
            bool anyMissing = false;
            for (int i = 0; i < sprites.Count; i++)
            {
                SpriteData s = sprites[i];
                if (s == null) continue;
                if (s.HkOrder != 0) { res[i] = s.HkOrder; continue; }
                anyMissing = true;
                (IsFront(s.Z, s.SortingLayer) ? front : back).Add(Key(s));
            }
            if (!anyMissing) return res;
            var bIdx = Index(back);
            var fIdx = Index(front);
            for (int i = 0; i < sprites.Count; i++)
            {
                SpriteData s = sprites[i];
                if (s == null || s.HkOrder != 0) continue;
                long k = Key(s);
                if (IsFront(s.Z, s.SortingLayer)) res[i] = Math.Min(29000, fIdx[k] + 1);
                else res[i] = -Math.Min(29000, back.Count - bIdx[k]);
            }
            return res;
        }

        private static long Key(SpriteData s)
        {
            int order = Math.Max(-1000000, Math.Min(1000000, s.Order));
            return (long)LayerRank(s.SortingLayer) * 4000000L + order;
        }

        private static Dictionary<long, int> Index(SortedSet<long> keys)
        {
            var d = new Dictionary<long, int>();
            int i = 0;
            foreach (long k in keys) d[k] = i++;
            return d;
        }

        /// <summary>Final sortingOrder for a back sprite (hkOrder &lt; 0).</summary>
        public static int BackOrder(int hkOrder) { return Math.Max(-OrderLimit, BackBase + Math.Min(-1, hkOrder)); }

        /// <summary>Final sortingOrder for a front sprite (hkOrder &gt; 0) given the order the front band starts above.</summary>
        public static int FrontOrder(int hkOrder, int above) { return Math.Min(OrderLimit, Math.Max(12, above) + FrontGap + Math.Max(1, hkOrder) - 1); }

        /// <summary>Displacement of a camera-following sprite: (cam - anchor) * factor, clamped to range
        /// [minDx, maxDx, minDy, maxDy] when given.</summary>
        public static Vector2 ParallaxOffset(Vector2 cam, Vector2 anchor, Vector2 factor, float[] range)
        {
            float dx = (cam.x - anchor.x) * factor.x;
            float dy = (cam.y - anchor.y) * factor.y;
            if (range != null && range.Length >= 4)
            {
                if (range[0] <= range[1]) dx = Mathf.Clamp(dx, range[0], range[1]);
                if (range[2] <= range[3]) dy = Mathf.Clamp(dy, range[2], range[3]);
            }
            return new Vector2(dx, dy);
        }

        // ------------------------------------------------------------------------------------------ apply
        /// <summary>Applies draw order, draw modes and parallax to the room built under <paramref name="root"/>.
        /// Returns the number of sprite GameObjects matched. Safe to call once per built room.</summary>
        public static int Apply(LevelData lvl, Transform root)
        {
            Transform parent = root != null ? root.Find("Sprites") : null;
            if (parent == null || lvl.Sprites == null || lvl.Sprites.Count == 0) return 0;
            // RoomBuilder creates one child per loaded SpriteData, in list order, named after its PNG; sprites that
            // failed to load have no child. A greedy name match therefore restores the mapping.
            var pairs = new List<KeyValuePair<SpriteData, SpriteRenderer>>(parent.childCount);
            int c = 0;
            foreach (SpriteData s in lvl.Sprites)
            {
                if (s == null || c >= parent.childCount) continue;
                Transform t = parent.GetChild(c);
                if (t.name != s.Png) continue;
                c++;
                SpriteRenderer sr = t.GetComponent<SpriteRenderer>();
                if (sr != null) pairs.Add(new KeyValuePair<SpriteData, SpriteRenderer>(s, sr));
            }
            if (pairs.Count == 0) return 0;
            VisualsRoom vr = root.gameObject.GetComponent<VisualsRoom>() ?? root.gameObject.AddComponent<VisualsRoom>();
            vr.SpritesParent = parent;
            int nSliced = 0, nPar = 0;
            try { ApplyOrders(pairs); }
            catch (Exception e) { Log.Error("Visuals: draw order of " + lvl.Name, e); }
            foreach (KeyValuePair<SpriteData, SpriteRenderer> p in pairs)
            {
                try { if (ApplyDrawMode(p.Key, p.Value, vr)) nSliced++; }
                catch (Exception e) { Log.Warn("Visuals: draw mode of " + p.Key.Path + ": " + e.Message); }
                SpriteData s = p.Key;
                if (s.Parallax != null && s.Parallax.Length >= 2 && (s.Parallax[0] != 0f || s.Parallax[1] != 0f)
                    && Finite(s.Parallax[0]) && Finite(s.Parallax[1])) // NaN would move the sprite to NaN (AABB errors every frame)
                {
                    vr.Add(p.Value.transform, s);
                    nPar++;
                }
            }
            Log.Debug("Visuals " + lvl.Name + ": " + pairs.Count + "/" + lvl.Sprites.Count + " sprites matched, "
                      + nSliced + " sliced/tiled, " + nPar + " camera-following.");
            return pairs.Count;
        }

        private static bool Finite(float f) { return !float.IsNaN(f) && !float.IsInfinity(f); }

        private static void ApplyOrders(List<KeyValuePair<SpriteData, SpriteRenderer>> pairs)
        {
            if (BilewaterMod.GS != null && BilewaterMod.GS.UseSortingLayers) return; // experimental mode keeps Silksong's
            var data = new List<SpriteData>(pairs.Count);
            foreach (var p in pairs) data.Add(p.Key);
            int[] hk = HkOrders(data);

            // Front sprites must beat the hero: use its sorting layer when it ranks above Default, else Default.
            int frontLayer = 0, above = 12;
            try
            {
                HeroController hc = HeroController.instance;
                Renderer hr = hc != null ? hc.GetComponent<Renderer>() : null;
                if (hr != null)
                {
                    int defVal = SortingLayer.GetLayerValueFromID(0);
                    if (SortingLayer.GetLayerValueFromID(hr.sortingLayerID) > defVal) frontLayer = hr.sortingLayerID;
                    above = Math.Max(12, hr.sortingOrder);
                }
            }
            catch (Exception) { }
            for (int i = 0; i < pairs.Count; i++)
            {
                SpriteRenderer sr = pairs[i].Value;
                if (hk[i] < 0)
                {
                    sr.sortingLayerID = 0;
                    sr.sortingOrder = BackOrder(hk[i]);
                }
                else
                {
                    sr.sortingLayerID = frontLayer;
                    sr.sortingOrder = FrontOrder(hk[i], above);
                }
            }
        }

        private static bool ApplyDrawMode(SpriteData s, SpriteRenderer sr, VisualsRoom vr)
        {
            if (string.IsNullOrEmpty(s.DrawMode) || s.DrawMode == SpriteDrawModes.Simple) return false;
            if (s.Size == null || s.Size.Length < 2 || !(s.Size[0] > 0f) || !(s.Size[1] > 0f)) return false;
            Sprite sp = sr.sprite;
            if (sp == null || sp.texture == null) return false;
            bool tiled = s.DrawMode == SpriteDrawModes.Tiled;
            if (!tiled && s.DrawMode != SpriteDrawModes.Sliced) return false;
            Rect r = sp.rect;
            Vector4 b = Vector4.zero;
            if (s.Border != null && s.Border.Length >= 4)
            {
                // keep the 9-slice valid: left+right <= width, bottom+top <= height
                float l = Mathf.Max(0f, s.Border[0]), bo = Mathf.Max(0f, s.Border[1]);
                float ri = Mathf.Max(0f, s.Border[2]), t = Mathf.Max(0f, s.Border[3]);
                if (l + ri > r.width) { float k = r.width / (l + ri); l *= k; ri *= k; }
                if (bo + t > r.height) { float k = r.height / (bo + t); bo *= k; t *= k; }
                b = new Vector4(l, bo, ri, t);
            }
            Sprite ns = vr.SlicedSprite(sp, new Vector2(s.PivotX, s.PivotY), s.Ppu > 0f ? s.Ppu : 64f, b);
            if (ns == null) return false;
            sr.sprite = ns;
            sr.drawMode = tiled ? SpriteDrawMode.Tiled : SpriteDrawMode.Sliced;
            if (tiled) sr.tileMode = SpriteTileMode.Continuous;
            sr.size = new Vector2(s.Size[0], s.Size[1]);
            return true;
        }
    }

    /// <summary>Per-room helper on the room root: owns the bordered sprites made for sliced/tiled drawing (destroyed
    /// with the room) and moves camera-following sprites right before the main camera culls.</summary>
    public class VisualsRoom : MonoBehaviour
    {
        private class Entry
        {
            public Transform T;
            public Vector3 Home;
            public Vector2 Factor;
            public bool HasAnchor;
            public Vector2 Anchor;
            public float[] Range;
        }

        internal Transform SpritesParent;
        private readonly List<Entry> entries = new List<Entry>();
        private readonly Dictionary<string, Sprite> made = new Dictionary<string, Sprite>();
        private Camera.CameraCallback preCull;

        internal void Add(Transform t, SpriteData s)
        {
            Entry e = new Entry
            {
                T = t,
                Home = t.localPosition,
                Factor = new Vector2(s.Parallax[0], s.Parallax[1]),
                Range = s.ParallaxRange
            };
            if (s.ParallaxAnchor != null && s.ParallaxAnchor.Length >= 2
                && !float.IsNaN(s.ParallaxAnchor[0]) && !float.IsInfinity(s.ParallaxAnchor[0])
                && !float.IsNaN(s.ParallaxAnchor[1]) && !float.IsInfinity(s.ParallaxAnchor[1]))
            {
                e.HasAnchor = true;
                e.Anchor = new Vector2(s.ParallaxAnchor[0], s.ParallaxAnchor[1]);
            }
            entries.Add(e);
        }

        internal Sprite SlicedSprite(Sprite src, Vector2 pivot, float ppu, Vector4 border)
        {
            string key = src.GetInstanceID() + "|" + pivot.x + "|" + pivot.y + "|" + ppu + "|" + border;
            Sprite s;
            if (made.TryGetValue(key, out s) && s != null) return s;
            // FullRect: tiled drawing needs a rectangular mesh
            s = Sprite.Create(src.texture, src.rect, pivot, ppu, 0, SpriteMeshType.FullRect, border);
            if (s != null) made[key] = s;
            return s;
        }

        private void OnEnable()
        {
            if (preCull == null) preCull = OnPreCullCamera;
            Camera.onPreCull += preCull;
        }

        private void OnDisable()
        {
            if (preCull != null) Camera.onPreCull -= preCull;
        }

        private void OnDestroy()
        {
            foreach (Sprite s in made.Values)
                if (s != null) Destroy(s);
            made.Clear();
            entries.Clear();
        }

        private void OnPreCullCamera(Camera cam)
        {
            if (entries.Count == 0 || cam == null) return;
            try
            {
                GameCameras gc = GameCameras.instance;
                if (gc == null || cam != gc.mainCamera) return;
                Vector3 p = cam.transform.position;
                if (SpritesParent != null) p = SpritesParent.InverseTransformPoint(p);
                Vector2 c = new Vector2(p.x, p.y);
                for (int i = 0; i < entries.Count; i++)
                {
                    Entry e = entries[i];
                    // A trap (TrapClaim: crumbling platform, swinging ball) may have re-parented this sprite after
                    // Visuals ran; Home is relative to SpritesParent, so moving it now would teleport the trap's art.
                    if (e.T == null || e.T.parent != SpritesParent) continue;
                    if (!e.HasAnchor) { e.Anchor = c; e.HasAnchor = true; } // first frame in the room: authored pose
                    Vector2 d = Visuals.ParallaxOffset(c, e.Anchor, e.Factor, e.Range);
                    e.T.localPosition = new Vector3(e.Home.x + d.x, e.Home.y + d.y, e.Home.z);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Visuals: parallax disabled for this room: " + ex.Message);
                entries.Clear();
            }
        }
    }
}
