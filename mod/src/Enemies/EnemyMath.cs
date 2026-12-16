// Unity-free geometry used by the enemy AI (ENEMY-FIDELITY). Pure System code so tests/enemies can run it without
// Unity: water-surface sampling (Stilkin hide spots), the Stilkin "Ambush Range" strips, Silksong detector boxes
// and the surface-crawl step of the Miremite (with an injected raycast, so the step can be tested on fake terrain).
using System;
using System.Collections.Generic;

namespace Bilewater.Enemies
{
    public struct V2
    {
        public float X, Y;
        public V2(float x, float y) { X = x; Y = y; }
        public static V2 operator +(V2 a, V2 b) { return new V2(a.X + b.X, a.Y + b.Y); }
        public static V2 operator -(V2 a, V2 b) { return new V2(a.X - b.X, a.Y - b.Y); }
        public static V2 operator *(V2 a, float k) { return new V2(a.X * k, a.Y * k); }
        public static V2 operator -(V2 a) { return new V2(-a.X, -a.Y); }
        public float Dot(V2 o) { return X * o.X + Y * o.Y; }
        public float Length { get { return (float)Math.Sqrt(X * X + Y * Y); } }
        public V2 Normalized
        {
            get { float l = Length; return l > 1e-6f ? new V2(X / l, Y / l) : new V2(0f, 1f); }
        }
        public override string ToString() { return "(" + X.ToString("0.###") + ", " + Y.ToString("0.###") + ")"; }
    }

    /// <summary>Result of a terrain raycast. Distance 0 means the ray started inside terrain.</summary>
    public struct RayHit
    {
        public bool Hit;
        public V2 Point;
        public V2 Normal;
        public float Distance;
    }

    /// <summary>Terrain raycast: origin, unit direction, max distance.</summary>
    public delegate RayHit TerrainRay(V2 origin, V2 dir, float maxDist);

    public static class EnemyMath
    {
        // =====================================================================================
        // Water surfaces
        // =====================================================================================

        /// <summary>Highest y where the vertical line x crosses the polygon outline (the water surface above x).
        /// False when x is outside the polygon's x range.</summary>
        public static bool PolygonTopAt(float[] xs, float[] ys, float x, out float top)
        {
            top = float.MinValue;
            bool any = false;
            int n = xs.Length;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                float x0 = xs[j], y0 = ys[j], x1 = xs[i], y1 = ys[i];
                if (x0 == x1)
                {
                    if (x == x0) { top = Math.Max(top, Math.Max(y0, y1)); any = true; }
                    continue;
                }
                float lo = Math.Min(x0, x1), hi = Math.Max(x0, x1);
                if (x < lo || x > hi) continue;
                float y = y0 + (y1 - y0) * (x - x0) / (x1 - x0);
                if (y > top) top = y;
                any = true;
            }
            return any;
        }

        /// <summary>Samples the surface of a water polygon every `step` units, keeping `margin` from its x ends.
        /// Narrow pools (shorter than 2*margin) give their middle point.</summary>
        public static List<V2> SampleSurface(float[] xs, float[] ys, float step, float margin)
        {
            List<V2> r = new List<V2>();
            if (xs == null || ys == null || xs.Length < 3 || xs.Length != ys.Length || step <= 0f) return r;
            float minX = float.MaxValue, maxX = float.MinValue;
            for (int i = 0; i < xs.Length; i++) { minX = Math.Min(minX, xs[i]); maxX = Math.Max(maxX, xs[i]); }
            float a = minX + margin, b = maxX - margin;
            float top;
            if (a > b)
            {
                float mid = (minX + maxX) * 0.5f;
                if (PolygonTopAt(xs, ys, mid, out top)) r.Add(new V2(mid, top));
                return r;
            }
            int count = (int)Math.Floor((b - a) / step) + 1;
            float pad = ((b - a) - (count - 1) * step) * 0.5f; // centre the samples
            for (int k = 0; k < count; k++)
            {
                float x = a + pad + k * step;
                if (PolygonTopAt(xs, ys, x, out top)) r.Add(new V2(x, top));
            }
            return r;
        }

        // =====================================================================================
        // Silksong detector shapes (world units; see docs/ENEMIES.md "Sources")
        // =====================================================================================

        /// <summary>Axis-aligned detector box (size, offset) relative to the enemy pivot (dx, dy = hero - pivot).
        /// Callers mirror offX themselves for detectors that follow the facing.</summary>
        public static bool InBox(float dx, float dy, float sizeX, float sizeY, float offX, float offY)
        {
            return Math.Abs(dx - offX) <= sizeX * 0.5f && Math.Abs(dy - offY) <= sizeY * 0.5f;
        }

        /// <summary>Stilkin "Ambush Range": two thin vertical strips at |dx| = inner..outer. The hero triggers it when
        /// she is inside a strip, or crossed one inward between two frames (fast dashes).</summary>
        public static bool AmbushStrip(float prevAbsDx, float absDx, float dy, float inner, float outer, float dyMin, float dyMax)
        {
            if (dy < dyMin || dy > dyMax) return false;
            if (absDx >= inner && absDx <= outer) return true;
            return prevAbsDx > outer && absDx < inner && prevAbsDx - absDx < 4f * (outer - inner) + 6f;
        }

        // =====================================================================================
        // Surface crawling (Miremite)
        // =====================================================================================

        /// <summary>Tangent of a surface with normal n, walking in direction dir (+1/-1). Floor (0,1) -> (dir, 0).</summary>
        public static V2 Tangent(V2 n, float dir) { return new V2(n.Y * dir, -n.X * dir); }

        /// <summary>Angle in degrees that rotates the up vector (0,1) onto n.</summary>
        public static float UpAngle(V2 n) { return (float)(Math.Atan2(n.Y, n.X) * 180.0 / Math.PI) - 90f; }

        /// <summary>Nearest terrain around `p` among `rays` directions within `maxDist`. Rays that start inside terrain
        /// (distance 0) are ignored.</summary>
        public static bool NearestSurface(TerrainRay ray, V2 p, float maxDist, int rays, out RayHit best)
        {
            best = new RayHit();
            float bestD = float.MaxValue;
            for (int i = 0; i < rays; i++)
            {
                // Cardinal directions first, so ties go to floor/walls/ceiling rather than corners.
                double a = -Math.PI * 0.5 + 2.0 * Math.PI * i / rays;
                V2 d = new V2((float)Math.Cos(a), (float)Math.Sin(a));
                RayHit h = ray(p, d, maxDist);
                if (!h.Hit || h.Distance <= 1e-4f) continue;
                if (h.Distance < bestD - 1e-3f) { bestD = h.Distance; best = h; }
            }
            return best.Hit;
        }

        public struct CrawlState
        {
            public V2 P;        // contact point on the surface (body pivot)
            public V2 N;        // surface normal (unit)
            public V2 N0;       // spawn normal: the crawler never leaves the surface it was placed on
            public float Dir;   // +1 / -1 along Tangent(N, Dir)
        }

        public const float CrawlSkin = 0.05f;
        public const float CrawlProbeUp = 0.3f;   // rays start this far above the surface
        public const float CrawlSnap = 0.45f;     // max drop to the surface per step (slopes)
        public const float CrawlMaxBendDeg = 50f; // steeper changes are walls/edges: turn around

        /// <summary>One crawl step of `s` units. The crawler walks back and forth along the surface it was placed on
        /// (wiki: "move back and forth along floors or walls"): it turns at a wall ahead, at an edge, or where the
        /// surface bends by more than CrawlMaxBendDeg from its spawn normal. Positions always come from ray hits, so
        /// it can never sink into or fall off the terrain. Returns false when it turned instead of moving.</summary>
        public static bool CrawlStep(TerrainRay ray, ref CrawlState st, float halfLen, float height, float s)
        {
            V2 n = st.N;
            V2 t = Tangent(n, st.Dir);
            V2 centre = st.P + n * (height * 0.5f);

            // 1. Wall ahead (body-centre ray along the tangent).
            RayHit w = ray(centre, t, halfLen + s + CrawlSkin);
            if (w.Hit) { st.Dir = -st.Dir; return false; }

            // 2. Ground under the front edge after the move (edge / steep bend check).
            V2 front = st.P + t * (halfLen + s) + n * CrawlProbeUp;
            RayHit g = ray(front, -n, CrawlProbeUp + CrawlSnap);
            if (!g.Hit || g.Distance <= 1e-4f || !NormalOk(g.Normal, st.N0)) { st.Dir = -st.Dir; return false; }

            // 3. Move and snap the pivot onto the surface.
            V2 np = st.P + t * s;
            RayHit c = ray(np + n * CrawlProbeUp, -n, CrawlProbeUp + CrawlSnap);
            if (!c.Hit || c.Distance <= 1e-4f || !NormalOk(c.Normal, st.N0)) { st.Dir = -st.Dir; return false; }
            st.P = c.Point;
            // Follow gentle slopes. Average with the old normal: polygon vertices do not flip the body each frame.
            st.N = (n + c.Normal.Normalized).Normalized;
            return true;
        }

        private static bool NormalOk(V2 n, V2 n0)
        {
            return n.Normalized.Dot(n0) >= (float)Math.Cos(CrawlMaxBendDeg * Math.PI / 180.0);
        }
    }
}
