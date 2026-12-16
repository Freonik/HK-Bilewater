// Unity-free tests of Bilewater.Enemies.EnemyMath (ENEMY-FIDELITY): water-surface sampling for Stilkin hide nodes,
// the Stilkin ambush strips, detector boxes and the Miremite surface crawl on fake polygon terrain (floor, wall,
// ceiling, ramp, seams, walls ahead). Build + run: tests/enemies/run.sh
using System;
using System.Collections.Generic;
using Bilewater.Enemies;

public static class EnemyMathTests
{
    private static int failures, checks;

    private static void Check(bool ok, string what)
    {
        checks++;
        if (!ok) { failures++; Console.WriteLine("FAIL: " + what); }
    }

    private static bool Near(float a, float b, float eps) { return Math.Abs(a - b) <= eps; }

    public static int Main()
    {
        SurfaceTests();
        DetectorTests();
        SpawnOrientationTests();
        CrawlTests();
        Console.WriteLine(failures == 0 ? "ALL " + checks + " CHECKS PASSED" : failures + " of " + checks + " CHECKS FAILED");
        return failures == 0 ? 0 : 1;
    }

    // =====================================================================================

    private static void SurfaceTests()
    {
        float[] xs = { 0f, 10f, 10f, 0f };
        float[] ys = { 0f, 0f, 3f, 3f };
        float top;
        Check(EnemyMath.PolygonTopAt(xs, ys, 5f, out top) && Near(top, 3f, 1e-4f), "rect top = 3");
        Check(!EnemyMath.PolygonTopAt(xs, ys, 11f, out top), "outside x range");
        float[] sx = { 0f, 10f, 10f, 0f };
        float[] sy = { 0f, 0f, 4f, 2f }; // slanted surface 2 -> 4
        Check(EnemyMath.PolygonTopAt(sx, sy, 5f, out top) && Near(top, 3f, 1e-4f), "slanted top = 3");

        List<V2> pts = EnemyMath.SampleSurface(xs, ys, 3f, 0.75f);
        Check(pts.Count == 3, "10 u pool, step 3, margin 0.75 -> 3 samples (got " + pts.Count + ")");
        foreach (V2 p in pts) Check(p.X >= 0.75f && p.X <= 9.25f && Near(p.Y, 3f, 1e-4f), "sample inside margins at surface " + p);
        Check(Near(pts[0].X + pts[pts.Count - 1].X, 10f, 1e-3f), "samples centred");
        List<V2> narrow = EnemyMath.SampleSurface(new float[] { 0f, 1f, 1f, 0f }, new float[] { 0f, 0f, 1f, 1f }, 3f, 0.75f);
        Check(narrow.Count == 1 && Near(narrow[0].X, 0.5f, 1e-4f), "narrow pool -> its middle");
        Check(EnemyMath.SampleSurface(null, null, 3f, 0.75f).Count == 0, "null polygon -> no samples");
        Check(EnemyMath.SampleSurface(new float[] { 0f, 1f }, new float[] { 0f, 1f }, 3f, 0.75f).Count == 0, "2 points -> no samples");
    }

    private static void DetectorTests()
    {
        // Stilkin Ambush strips: inner 9.35, outer 10.73, dy -1.45 .. 9.17
        float lo = -1.45f, hi = 9.17f;
        Check(EnemyMath.AmbushStrip(20f, 10f, 0f, 9.35f, 10.73f, lo, hi), "hero inside the strip");
        Check(!EnemyMath.AmbushStrip(5f, 5f, 0f, 9.35f, 10.73f, lo, hi), "hero between the strips (already close) does not trigger");
        Check(!EnemyMath.AmbushStrip(20f, 15f, 0f, 9.35f, 10.73f, lo, hi), "hero far away");
        Check(EnemyMath.AmbushStrip(11.5f, 8.5f, 0f, 9.35f, 10.73f, lo, hi), "fast dash crossing the strip in one frame");
        Check(!EnemyMath.AmbushStrip(30f, 2f, 0f, 9.35f, 10.73f, lo, hi), "teleport-sized jump is not a crossing");
        Check(!EnemyMath.AmbushStrip(20f, 10f, 12f, 9.35f, 10.73f, lo, hi), "hero far above the strip");
        Check(!EnemyMath.AmbushStrip(20f, 10f, -3f, 9.35f, 10.73f, lo, hi), "hero below the strip");
        // Detector box
        Check(EnemyMath.InBox(10f, 0f, 20.62f, 7.5f, 0f, -0.1f), "bloatroach attack box edge inside");
        Check(!EnemyMath.InBox(10.5f, 0f, 20.62f, 7.5f, 0f, -0.1f), "bloatroach attack box outside x");
        Check(!EnemyMath.InBox(0f, 4f, 20.62f, 7.5f, 0f, -0.1f), "bloatroach attack box outside y");
        Check(EnemyMath.InBox(0f, 4f, 7f, 4.85f, 0f, 2.8f), "bloatroach above box");
    }

    // =====================================================================================
    // Fake terrain: convex polygons (counter-clockwise), exact ray casts with outward normals.
    // =====================================================================================

    private class World
    {
        public readonly List<V2[]> Polys = new List<V2[]>();
        public int Casts;

        public World Box(float x0, float y0, float x1, float y1)
        {
            Polys.Add(new[] { new V2(x0, y0), new V2(x1, y0), new V2(x1, y1), new V2(x0, y1) });
            return this;
        }

        public World Poly(params V2[] ccw) { Polys.Add(ccw); return this; }

        private static bool Inside(V2[] poly, V2 p)
        {
            for (int i = 0; i < poly.Length; i++)
            {
                V2 a = poly[i], b = poly[(i + 1) % poly.Length];
                float cross = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
                if (cross <= 0f) return false;
            }
            return true;
        }

        public RayHit Cast(V2 o, V2 d, float maxDist)
        {
            Casts++;
            RayHit best = new RayHit();
            float bestT = float.MaxValue;
            foreach (V2[] poly in Polys)
            {
                if (Inside(poly, o)) return new RayHit { Hit = true, Point = o, Normal = -d, Distance = 0f };
                for (int i = 0; i < poly.Length; i++)
                {
                    V2 a = poly[i], b = poly[(i + 1) % poly.Length];
                    V2 e = b - a;
                    V2 n = new V2(e.Y, -e.X).Normalized; // outward for CCW polygons
                    float den = d.Dot(n);
                    if (den >= 0f) continue; // only faces the ray enters
                    float t = (a - o).Dot(n) / den;
                    if (t < 0f || t > maxDist) continue;
                    V2 p = o + d * t;
                    float u = (p - a).Dot(e) / e.Dot(e);
                    if (u < -1e-5f || u > 1f + 1e-5f) continue;
                    if (t < bestT) { bestT = t; best = new RayHit { Hit = true, Point = p, Normal = n, Distance = t }; }
                }
            }
            return best;
        }
    }

    private static void SpawnOrientationTests()
    {
        World w = new World().Box(-1f, 0f, 0f, 10f)   // left wall, face at x = 0
                             .Box(0f, -1f, 20f, 0f)   // floor at y = 0
                             .Box(0f, 10f, 20f, 11f); // ceiling at y = 10
        TerrainRay ray = w.Cast;
        RayHit h;
        Check(EnemyMath.NearestSurface(ray, new V2(1.25f, 5f), 3f, 16, out h) && Near(h.Normal.X, 1f, 1e-4f), "wall spawn -> normal +x");
        Check(EnemyMath.NearestSurface(ray, new V2(8f, 1.25f), 3f, 16, out h) && Near(h.Normal.Y, 1f, 1e-4f), "floor spawn -> normal +y");
        Check(EnemyMath.NearestSurface(ray, new V2(8f, 8.75f), 3f, 16, out h) && Near(h.Normal.Y, -1f, 1e-4f), "ceiling spawn -> normal -y");
        Check(!EnemyMath.NearestSurface(ray, new V2(10f, 5f), 3f, 16, out h), "mid-air spawn -> nothing within 3 u");
        Check(Near(EnemyMath.UpAngle(new V2(0f, 1f)), 0f, 1e-3f) && Near(EnemyMath.UpAngle(new V2(1f, 0f)), -90f, 1e-3f)
              && Near(Math.Abs(EnemyMath.UpAngle(new V2(0f, -1f))), 180f, 1e-3f), "UpAngle floor/wall/ceiling");
        V2 t = EnemyMath.Tangent(new V2(1f, 0f), 1f);
        Check(Near(t.X, 0f, 1e-5f) && Near(t.Y, -1f, 1e-5f), "tangent on a right-facing wall = local +x rotated by -90");
    }

    /// <summary>Runs the crawler and checks it stays on `onSurface` (distance from the pivot to the surface), within
    /// [minT, maxT] along `axis`, turns at both ends and keeps moving.</summary>
    private static void RunCrawl(string name, World w, V2 p, V2 n, Func<V2, float> surfaceDist, Func<V2, float> along,
                                 float minT, float maxT, int expectTurnsAtLeast)
    {
        EnemyMath.CrawlState st = new EnemyMath.CrawlState { P = p, N = n, N0 = n, Dir = 1f };
        const float halfLen = 0.69f, height = 1.28f, speed = 2.5f, dt = 0.02f;
        int moved = 0, turns = 0;
        float worstDist = 0f, minA = float.MaxValue, maxA = float.MinValue;
        int flips = 0;
        float lastDir = st.Dir;
        int stepsSinceTurn = 0, shortestRun = int.MaxValue;
        for (int i = 0; i < 4000; i++)
        {
            bool m = EnemyMath.CrawlStep(w.Cast, ref st, halfLen, height, speed * dt);
            if (m) moved++; else turns++;
            if (st.Dir != lastDir)
            {
                flips++;
                if (flips > 1) shortestRun = Math.Min(shortestRun, stepsSinceTurn);
                stepsSinceTurn = 0;
                lastDir = st.Dir;
            }
            else stepsSinceTurn++;
            worstDist = Math.Max(worstDist, Math.Abs(surfaceDist(st.P)));
            float a = along(st.P);
            minA = Math.Min(minA, a);
            maxA = Math.Max(maxA, a);
        }
        Check(worstDist < 0.01f, name + ": stays on the surface (worst " + worstDist + ")");
        Check(minA >= minT - 0.02f && maxA <= maxT + 0.02f, name + ": stays inside [" + minT + ", " + maxT + "] (got " + minA + " .. " + maxA + ")");
        Check(turns >= expectTurnsAtLeast, name + ": turns at the ends (" + turns + ")");
        Check(moved > 3500, name + ": keeps moving (" + moved + " of 4000 steps)");
        Check(turns == 0 || shortestRun > 20, name + ": no jitter (shortest run between turns " + shortestRun + " steps)");
    }

    private static void CrawlTests()
    {
        // Floor platform 0..10 with open edges.
        World floor = new World().Box(0f, -1f, 10f, 0f);
        RunCrawl("floor", floor, new V2(5f, 0f), new V2(0f, 1f), q => q.Y, q => q.X, 0.69f, 9.31f, 4);

        // Ceiling 0..10 (underside y = 5).
        World ceil = new World().Box(0f, 5f, 10f, 6f);
        RunCrawl("ceiling", ceil, new V2(5f, 5f), new V2(0f, -1f), q => q.Y - 5f, q => q.X, 0.69f, 9.31f, 4);

        // Right face of a wall, 0..10 tall.
        World wall = new World().Box(-1f, 0f, 0f, 10f);
        RunCrawl("wall", wall, new V2(0f, 5f), new V2(1f, 0f), q => q.X, q => q.Y, 0.69f, 9.31f, 4);

        // Floor between two walls: turns before touching them (wall faces at x = 2 and x = 8).
        World room = new World().Box(0f, -1f, 10f, 0f).Box(0f, 0f, 2f, 5f).Box(8f, 0f, 10f, 5f);
        RunCrawl("room", room, new V2(5f, 0f), new V2(0f, 1f), q => q.Y, q => q.X, 2.69f, 7.31f, 4);

        // Two floor boxes with a seam at x = 5: passes the seam, normal stays exactly up.
        World seam = new World().Box(0f, -1f, 5f, 0f).Box(5f, -1f, 10f, 0f);
        RunCrawl("seam", seam, new V2(2f, 0f), new V2(0f, 1f), q => q.Y, q => q.X, 0.69f, 9.31f, 4);

        // Ramp: floor rising from (0,0) to (10,2) (11.3 deg), follows the slope.
        World ramp = new World().Poly(new V2(0f, -1f), new V2(10f, -1f), new V2(10f, 2f), new V2(0f, 0f));
        RunCrawl("ramp", ramp, new V2(5f, 1f), new V2(-0.196f, 0.981f), q => q.Y - q.X * 0.2f, q => q.X, 0.6f, 9.4f, 4);

        // Floor ending in a 90-degree step up: treated as a wall (turns), never climbs or sinks into it.
        World step = new World().Box(0f, -1f, 10f, 0f).Box(6f, 0f, 10f, 3f);
        RunCrawl("step", step, new V2(3f, 0f), new V2(0f, 1f), q => q.Y, q => q.X, 0.69f, 5.31f, 4);

        // Ray budget: at most 3 casts per step.
        World cnt = new World().Box(0f, -1f, 10f, 0f);
        EnemyMath.CrawlState s = new EnemyMath.CrawlState { P = new V2(5f, 0f), N = new V2(0f, 1f), N0 = new V2(0f, 1f), Dir = 1f };
        EnemyMath.CrawlStep(cnt.Cast, ref s, 0.69f, 1.28f, 0.05f);
        Check(cnt.Casts <= 3, "at most 3 raycasts per crawl step (" + cnt.Casts + ")");

        // Spawned inside terrain (pivot sunk): the ground ray starts inside -> turns, never moves into the rock.
        World solid = new World().Box(0f, -5f, 10f, 0f);
        EnemyMath.CrawlState sunk = new EnemyMath.CrawlState { P = new V2(5f, -2f), N = new V2(0f, 1f), N0 = new V2(0f, 1f), Dir = 1f };
        bool movedSunk = false;
        for (int i = 0; i < 10; i++) movedSunk |= EnemyMath.CrawlStep(solid.Cast, ref sunk, 0.69f, 1.28f, 0.05f);
        Check(!movedSunk && Near(sunk.P.X, 5f, 1e-5f), "pivot inside terrain: never moves");
    }
}
