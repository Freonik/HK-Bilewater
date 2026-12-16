// Water queries for enemy AI (drowning, hiding underwater, Slubberlug pools).
// Reads the current room's LevelData. Source, in order:
//   1. Bilewater.World.RoomBuilder.Current.Level (SPEC public core API);
//   2. RoomQuery.SetLevel(level), which the core may call explicitly (see docs/CONTRACT_REQUESTS.md).
// Without either, InWater() is always false (enemies simply never drown).
using System;
using System.Collections.Generic;
using Bilewater.Pack;
using UnityEngine;

namespace Bilewater.Enemies
{
    public static class RoomQuery
    {
        private class WaterArea
        {
            public float[] Xs;
            public float[] Ys;
            public Rect Bounds;
        }

        private static readonly List<WaterArea> water = new List<WaterArea>();
        private static LevelData explicitLevel;
        private static LevelData builtFor;
        private static float nextRefresh = -1f;
        private static LevelData current;
        private static int lastFrame = -1;

        /// <summary>Optional explicit room data (used when RoomBuilder.Current is unavailable).</summary>
        public static void SetLevel(LevelData level)
        {
            explicitLevel = level;
            nextRefresh = -1f;
            lastFrame = -1;
        }

        /// <summary>Level of the room being played, or null.</summary>
        public static LevelData CurrentLevel
        {
            get { Refresh(); return current; }
        }

        private static void Refresh()
        {
            // Every 0.25 s, but every frame during the first 2 s of a scene (new room data must never be stale).
            int frame = Time.frameCount;
            if (frame == lastFrame) return;
            if (Time.time < nextRefresh && nextRefresh >= 0f && Time.timeSinceLevelLoad > 2f) return;
            lastFrame = frame;
            nextRefresh = Time.time + 0.25f;
            LevelData l = FromRoomBuilder() ?? explicitLevel;
            current = l;
            if (l != builtFor) Build(l);
        }

        private static LevelData FromRoomBuilder()
        {
            // RoomBuilder sets Current before it spawns the room's enemies, so this is valid from Awake/Start on.
            Bilewater.World.RoomBuilder.Room room = Bilewater.World.RoomBuilder.Current;
            return room != null ? room.Level : null;
        }

        private static void Build(LevelData l)
        {
            builtFor = l;
            water.Clear();
            if (l == null || l.Colliders == null) return;
            foreach (ColliderData c in l.Colliders)
            {
                if (c == null || c.Points == null || c.Points.Count < 3) continue;
                if (c.Role != ColliderRole.MaggotWater && c.Role != ColliderRole.Water) continue;
                if (c.Shape == "edge") continue; // open polyline: no inside
                WaterArea a = new WaterArea { Xs = new float[c.Points.Count], Ys = new float[c.Points.Count] };
                float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
                bool ok = true;
                for (int i = 0; i < c.Points.Count; i++)
                {
                    float[] pt = c.Points[i];
                    if (pt == null || pt.Length < 2) { ok = false; break; }
                    a.Xs[i] = pt[0];
                    a.Ys[i] = pt[1];
                    minX = Mathf.Min(minX, pt[0]); maxX = Mathf.Max(maxX, pt[0]);
                    minY = Mathf.Min(minY, pt[1]); maxY = Mathf.Max(maxY, pt[1]);
                }
                if (!ok) continue;
                a.Bounds = Rect.MinMaxRect(minX, minY, maxX, maxY);
                water.Add(a);
            }
        }

        private static bool Inside(WaterArea a, Vector2 p)
        {
            if (!a.Bounds.Contains(p)) return false;
            bool inside = false;
            int n = a.Xs.Length;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                float yi = a.Ys[i], yj = a.Ys[j];
                if ((yi > p.y) != (yj > p.y))
                {
                    float x = (a.Xs[j] - a.Xs[i]) * (p.y - yi) / (yj - yi) + a.Xs[i];
                    if (p.x < x) inside = !inside;
                }
            }
            return inside;
        }

        /// <summary>True when `p` is inside a clean or maggot water area of the current room.</summary>
        public static bool InWater(Vector2 p)
        {
            Refresh();
            for (int i = 0; i < water.Count; i++) if (Inside(water[i], p)) return true;
            return false;
        }

        /// <summary>Points on the surfaces of the room's water areas (clean or maggot) with |x - near.x| &lt;= rangeX and
        /// |y - near.y| &lt;= rangeY, sampled every `step` units (ENEMY-FIDELITY: Stilkin hide spots). Points whose
        /// surface is covered by terrain (no open air 0.6 u above) are skipped.</summary>
        public static void WaterSurfacePoints(Vector2 near, float rangeX, float rangeY, float step, List<Vector2> result)
        {
            Refresh();
            for (int i = 0; i < water.Count; i++)
            {
                WaterArea a = water[i];
                if (a.Bounds.xMax < near.x - rangeX || a.Bounds.xMin > near.x + rangeX) continue;
                if (a.Bounds.yMax < near.y - rangeY - 1f || a.Bounds.yMin > near.y + rangeY + 1f) continue;
                List<V2> pts = EnemyMath.SampleSurface(a.Xs, a.Ys, step, 0.75f);
                for (int k = 0; k < pts.Count; k++)
                {
                    Vector2 p = new Vector2(pts[k].X, pts[k].Y);
                    if (Mathf.Abs(p.x - near.x) > rangeX || Mathf.Abs(p.y - near.y) > rangeY) continue;
                    if (Physics2D.OverlapPoint(p + new Vector2(0f, 0.6f), Bilewater.Actors.EnemyBase.TerrainMask) != null) continue;
                    if (!Inside(a, p + new Vector2(0f, -0.3f))) continue;
                    result.Add(p);
                }
            }
        }

        /// <summary>Bounding box of the water area containing `p`, or (searching `searchDown` units below p) the first
        /// one found. The box top is used as the surface.</summary>
        public static bool FindWater(Vector2 p, float searchDown, out Rect bounds)
        {
            Refresh();
            for (int i = 0; i < water.Count; i++)
                if (Inside(water[i], p)) { bounds = water[i].Bounds; return true; }
            for (int i = 0; i < water.Count; i++)
            {
                Rect b = water[i].Bounds;
                if (p.x >= b.xMin && p.x <= b.xMax && p.y >= b.yMax && p.y - b.yMax <= searchDown)
                {
                    bounds = b;
                    return true;
                }
            }
            bounds = new Rect();
            return false;
        }
    }
}
