// Groal arena geometry (boss agent). Silksong's FSM works in absolute scene coordinates (X Min 48, X Centre 61.75,
// X Max 75.5, water Y 8.5, hide Y 5.3, Buzz Y 18, corpse min Y 9.39; research bilewater.md §4.1). The level pack
// normalises every room to [0,W]x[0,H] with an unknown shift, so the absolute numbers cannot be used directly.
// Instead the arena is found from the room data (the central maggot pool) and the research values are applied
// RELATIVE to it (water surface + 9.5 = hover height, etc.). Raycasts onto terrain are a fallback only.
using System.Collections.Generic;
using Bilewater.Actors;
using Bilewater.Pack;
using UnityEngine;

namespace Bilewater.Boss
{
    public class ArenaGeometry
    {
        // ---- research constants (Silksong FSM, made relative) ----
        public const float SsXMin = 48f, SsXCentre = 61.75f, SsXMax = 75.5f;
        public const float SsWaterY = 8.5f, SsHideY = 5.3f, SsBuzzY = 18f, SsCorpseMinY = 9.39f;
        public const float HalfWidth = (SsXMax - SsXMin) * 0.5f;      // 13.75
        public const float BuzzAboveWater = SsBuzzY - SsWaterY;       // 9.5
        public const float HideBelowWater = SsWaterY - SsHideY;       // 3.2
        public const float CorpseAboveWater = SsCorpseMinY - SsWaterY; // 0.89

        // HK camera half extents (hk_modding.md §5).
        public const float CamHalfW = 14.6f, CamHalfH = 8.3f;

        public float RoomW, RoomH;
        public float XMin, XMax, XCentre;
        public float WaterY, HideY, BuzzY, CorpseMinY;
        public float CeilingY;
        /// <summary>True when the pool was found in the pack (maggot/water collider); false = floor fallback.</summary>
        public bool HasPool;
        public Rect PoolRect;

        public float Width { get { return XMax - XMin; } }

        /// <summary>Maps a Silksong absolute X inside the arena (48..75.5) to this room's arena.</summary>
        public float MapX(float ssX)
        {
            return Mathf.Lerp(XMin, XMax, Mathf.InverseLerp(SsXMin, SsXMax, ssX));
        }

        public float ClampX(float x) { return Mathf.Clamp(x, XMin, XMax); }

        /// <summary>Below the water line inside the pool (projectiles that touch the water vanish).</summary>
        public bool InWater(Vector2 p)
        {
            if (p.y > WaterY) return false;
            if (!HasPool) return true;
            return p.x >= PoolRect.xMin - 0.5f && p.x <= PoolRect.xMax + 0.5f;
        }

        /// <summary>Region that starts the battle when the hero walks into it. TUNE: the Silksong trigger box was not
        /// in the research; this is the inner part of the arena, above the pool bottom and below the hover height.</summary>
        public bool InTrigger(Vector2 hero)
        {
            float inset = Mathf.Min(3f, Width * 0.15f); // TUNE
            return hero.x >= XMin + inset && hero.x <= XMax - inset
                   && hero.y >= WaterY - HideBelowWater - 2f && hero.y <= BuzzY + 6f; // TUNE
        }

        /// <summary>Camera-centre bounds used while the arena is sealed. The arena (27.5 u) is narrower than the camera
        /// (29.2 u), so X is fixed on the arena centre. TUNE: Y keeps the water line low on screen.</summary>
        public Rect CameraRect()
        {
            float cx = ClampRange(XCentre, CamHalfW, RoomW - CamHalfW);
            float y0 = ClampRange(WaterY + 5.5f, CamHalfH, RoomH - CamHalfH); // TUNE
            float y1 = ClampRange(WaterY + 7.5f, CamHalfH, RoomH - CamHalfH); // TUNE
            return Rect.MinMaxRect(cx, Mathf.Min(y0, y1), cx, Mathf.Max(y0, y1));
        }

        private static float ClampRange(float v, float lo, float hi)
        {
            if (hi < lo) return (lo + hi) * 0.5f;
            return Mathf.Clamp(v, lo, hi);
        }

        // =====================================================================================

        public static ArenaGeometry Compute(LevelData level, EnemySpawn boss)
        {
            ArenaGeometry a = new ArenaGeometry();
            a.RoomW = level != null && level.Width > 1f ? level.Width : 60f;
            a.RoomH = level != null && level.Height > 1f ? level.Height : 40f;
            try { Physics2D.SyncTransforms(); } catch { }

            // 1) The pool: widest maggot (else clean water) collider, preferring ones near the horizontal middle.
            Rect pool;
            if (FindPool(level, a.RoomW, ColliderRole.MaggotWater, out pool) || FindPool(level, a.RoomW, ColliderRole.Water, out pool))
            {
                a.HasPool = true;
                a.PoolRect = pool;
                a.XCentre = pool.center.x;
                a.WaterY = pool.yMax;
            }
            else
            {
                a.XCentre = boss != null && boss.X > 0f && boss.X < a.RoomW ? boss.X : a.RoomW * 0.5f;
                a.WaterY = LowestFloor(a.XCentre, a.RoomH) + 0.5f;
            }

            a.HideY = a.WaterY - HideBelowWater;
            a.BuzzY = Mathf.Min(a.WaterY + BuzzAboveWater, a.RoomH - 3f);
            a.CorpseMinY = a.WaterY + CorpseAboveWater;

            // 2) Horizontal range: research width around the centre, kept off the side walls at hover height.
            float xMin = a.XCentre - HalfWidth, xMax = a.XCentre + HalfWidth;
            float probeY = a.BuzzY;
            float wall;
            if (CastDist(new Vector2(a.XCentre, probeY), Vector2.left, HalfWidth + 6f, out wall)) xMin = Mathf.Max(xMin, a.XCentre - wall + 2.5f); // TUNE margin
            if (CastDist(new Vector2(a.XCentre, probeY), Vector2.right, HalfWidth + 6f, out wall)) xMax = Mathf.Min(xMax, a.XCentre + wall - 2.5f);
            xMin = Mathf.Max(xMin, 2f);
            xMax = Mathf.Min(xMax, a.RoomW - 2f);
            if (xMax - xMin < 8f) { xMin = a.XCentre - 4f; xMax = a.XCentre + 4f; }
            a.XMin = xMin; a.XMax = xMax;

            // 3) Ceiling above the arena centre (pivot of the spike ball).
            float up;
            a.CeilingY = CastDist(new Vector2(a.XCentre, a.BuzzY), Vector2.up, a.RoomH, out up) ? a.BuzzY + up : a.RoomH;

            Modding.Logger.Log("[Bilewater] Groal arena: x " + a.XMin.ToString("0.0") + ".." + a.XMax.ToString("0.0")
                               + " centre " + a.XCentre.ToString("0.0") + " water " + a.WaterY.ToString("0.0")
                               + " buzz " + a.BuzzY.ToString("0.0") + " ceiling " + a.CeilingY.ToString("0.0")
                               + (a.HasPool ? " (pool)" : " (no pool, floor fallback)"));
            return a;
        }

        private static bool FindPool(LevelData level, float roomW, string role, out Rect best)
        {
            best = new Rect();
            if (level == null || level.Colliders == null) return false;
            float bestScore = float.MinValue;
            bool found = false;
            foreach (ColliderData c in level.Colliders)
            {
                if (c == null || c.Role != role || c.Points == null || c.Points.Count < 2) continue;
                Rect r;
                if (!Bounds(c.Points, out r) || r.width < 3f) continue;
                // Wide pools near the middle win: the Groal pool is the big central one.
                float off = Mathf.Abs(r.center.x - roomW * 0.5f) / Mathf.Max(1f, roomW);
                float score = r.width * (1f - Mathf.Clamp01(off * 1.5f));
                if (score > bestScore) { bestScore = score; best = r; found = true; }
            }
            return found;
        }

        private static bool Bounds(List<float[]> pts, out Rect r)
        {
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            int n = 0;
            foreach (float[] p in pts)
            {
                if (p == null || p.Length < 2) continue;
                x0 = Mathf.Min(x0, p[0]); x1 = Mathf.Max(x1, p[0]);
                y0 = Mathf.Min(y0, p[1]); y1 = Mathf.Max(y1, p[1]);
                n++;
            }
            r = n >= 2 ? Rect.MinMaxRect(x0, y0, x1, y1) : new Rect();
            return n >= 2;
        }

        /// <summary>Top of the lowest terrain surface below the room's top edge at x.</summary>
        private static float LowestFloor(float x, float roomH)
        {
            RaycastHit2D[] hits = Physics2D.RaycastAll(new Vector2(x, roomH + 1f), Vector2.down, roomH + 3f, EnemyBase.TerrainMask);
            float y = float.MaxValue;
            foreach (RaycastHit2D h in hits)
                if (h.collider != null && h.normal.y > 0.5f) y = Mathf.Min(y, h.point.y);
            return y == float.MaxValue ? 2f : y;
        }

        private static bool CastDist(Vector2 from, Vector2 dir, float max, out float dist)
        {
            dist = max;
            RaycastHit2D[] hits = Physics2D.RaycastAll(from, dir, max, EnemyBase.TerrainMask);
            foreach (RaycastHit2D h in hits)
            {
                if (h.collider == null || h.distance <= 0.01f) continue; // started inside a collider
                dist = h.distance;
                return true;
            }
            return false;
        }
    }
}
