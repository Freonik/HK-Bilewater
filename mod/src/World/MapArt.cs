// Pure, Unity-free rasteriser of the per-room map art (unit-tested by tests/core). Draws one room from its level data
// in a Hollow Knight-like style: dark translucent room interior, terrain filled slightly lighter with pale edges,
// water and maggot water tinted, spikes/damage outlined in dull red, a pale room border.
// Output: RGBA32 bytes, row 0 = BOTTOM (the layout Texture2D.LoadRawTextureData expects for TextureFormat.RGBA32).
// C# 7 only (mono mcs).
using System;
using System.Collections.Generic;
using Bilewater.Pack;

namespace Bilewater.World
{
    public class MapImage
    {
        public int Width, Height;
        /// <summary>Pixels per world unit actually used (smaller than requested for very large rooms).</summary>
        public float Scale;
        /// <summary>RGBA, 4 bytes per pixel, row 0 = bottom.</summary>
        public byte[] Rgba;
        /// <summary>True when the room's colliders were too complex for the work budget and some were drawn
        /// decimated (every k-th point) or skipped. Only absurd geometry (tens of thousands of long edges) hits it.</summary>
        public bool Simplified;

        public void Get(int x, int y, out byte r, out byte g, out byte b, out byte a)
        {
            int i = (y * Width + x) * 4;
            r = Rgba[i]; g = Rgba[i + 1]; b = Rgba[i + 2]; a = Rgba[i + 3];
        }
    }

    public static class MapArt
    {
        /// <summary>Requested resolution of the room art.</summary>
        public const float PxPerUnit = 2f;
        /// <summary>Largest texture side (memory: 768 x 768 x 4 = 2.3 MB at most per room).</summary>
        public const int MaxDim = 768;

        // Palette (RGBA).
        public static readonly byte[] Interior = { 22, 27, 33, 235 };
        public static readonly byte[] Solid = { 58, 63, 66, 255 };
        public static readonly byte[] Edge = { 214, 208, 186, 255 };
        public static readonly byte[] Border = { 150, 148, 132, 255 };
        public static readonly byte[] WaterTint = { 60, 112, 168, 190 };
        public static readonly byte[] MaggotTint = { 118, 136, 44, 205 };
        public static readonly byte[] HazardEdge = { 170, 82, 70, 255 };

        public static MapImage Render(LevelData lvl)
        {
            return Render(lvl, PxPerUnit, MaxDim);
        }

        // Work caps of one Render (all colliders together). Real rooms stay far below them (a few 10 000 crossings /
        // steps at the default 2 px per unit); beyond them a polygon / polyline is decimated to every k-th point until
        // it fits, and skipped once a pool is empty (MapImage.Simplified). They bound absurd geometry (e.g. a
        // 50 000-point zig-zag polygon rendered at 2048 px) to a few 10 ms instead of seconds.
        /// <summary>Scanline crossings (polygon edges x image rows they span) for all polygon fills.</summary>
        public const long CrossingBudget = 100000;
        /// <summary>Line steps (2x2 blocks) for all collider outlines.</summary>
        public const long StepBudget = 300000;
        /// <summary>Filled pixels for all polygon fills, as a multiple of the image area (opaque spans count 1/4).</summary>
        public const int PixelLayers = 2;

        private sealed class Budget { public long Cross, Steps, Pixels; }

        public static MapImage Render(LevelData lvl, float pxPerUnit, int maxDim)
        {
            float w = lvl != null && Ok(lvl.Width) && lvl.Width > 0f ? lvl.Width : 30f;
            float h = lvl != null && Ok(lvl.Height) && lvl.Height > 0f ? lvl.Height : 17f;
            if (!Ok(pxPerUnit) || pxPerUnit <= 0f) pxPerUnit = PxPerUnit;
            if (maxDim < 8) maxDim = 8;
            float s = Math.Min(pxPerUnit, maxDim / Math.Max(w, h));
            MapImage img = new MapImage
            {
                Scale = s,
                Width = Math.Max(4, Math.Min(maxDim, (int)Math.Ceiling(w * s))),
                Height = Math.Max(4, Math.Min(maxDim, (int)Math.Ceiling(h * s)))
            };
            img.Rgba = new byte[img.Width * img.Height * 4];
            FillRect(img, 0, 0, img.Width, img.Height, Interior, false);
            Budget bud = new Budget { Cross = CrossingBudget, Steps = StepBudget, Pixels = (long)PixelLayers * img.Width * img.Height };
            if (lvl != null && lvl.Colliders != null)
            {
                // Liquids first, then solid terrain on top, then all edges.
                foreach (ColliderData c in lvl.Colliders)
                {
                    if (!Drawable(c) || c.Shape != "poly") continue;
                    if (c.Role == ColliderRole.Water) FillPoly(img, c.Points, WaterTint, true, bud);
                    else if (c.Role == ColliderRole.MaggotWater) FillPoly(img, c.Points, MaggotTint, true, bud);
                }
                foreach (ColliderData c in lvl.Colliders)
                    if (Drawable(c) && c.Shape == "poly" && c.Role == ColliderRole.Terrain && !c.Trigger) FillPoly(img, c.Points, Solid, false, bud);
                foreach (ColliderData c in lvl.Colliders)
                {
                    if (!Drawable(c)) continue;
                    byte[] col;
                    if (c.Role == ColliderRole.Terrain && !c.Trigger) col = Edge;
                    else if (c.Role == ColliderRole.Spikes || c.Role == ColliderRole.Damage) col = HazardEdge;
                    else continue;
                    DrawPolyline(img, c.Points, c.Shape == "poly", col, bud);
                }
            }
            // Border (2 px) last so the room outline is always visible.
            FillRect(img, 0, 0, img.Width, 2, Border, false);
            FillRect(img, 0, img.Height - 2, img.Width, 2, Border, false);
            FillRect(img, 0, 0, 2, img.Height, Border, false);
            FillRect(img, img.Width - 2, 0, 2, img.Height, Border, false);
            return img;
        }

        private static bool Ok(float f) { return !float.IsNaN(f) && !float.IsInfinity(f); }

        private static bool Drawable(ColliderData c)
        {
            if (c == null || c.Points == null || c.Points.Count < 2) return false;
            foreach (float[] p in c.Points) if (p == null || p.Length < 2 || !Ok(p[0]) || !Ok(p[1])) return false;
            return true;
        }

        private static void Put(MapImage img, int x, int y, byte[] c, bool blend)
        {
            if (x < 0 || y < 0 || x >= img.Width || y >= img.Height) return;
            int i = (y * img.Width + x) * 4;
            byte[] p = img.Rgba;
            if (!blend || c[3] == 255)
            {
                p[i] = c[0]; p[i + 1] = c[1]; p[i + 2] = c[2]; p[i + 3] = c[3];
                return;
            }
            // Source-over: the tint is mixed into the colour, the opacity only grows.
            int a = c[3];
            p[i] = (byte)((c[0] * a + p[i] * (255 - a)) / 255);
            p[i + 1] = (byte)((c[1] * a + p[i + 1] * (255 - a)) / 255);
            p[i + 2] = (byte)((c[2] * a + p[i + 2] * (255 - a)) / 255);
            p[i + 3] = (byte)Math.Max((int)p[i + 3], a);
        }

        /// <summary>Pixels [x0, x1] of row y (already clipped to the image).</summary>
        private static void Span(MapImage img, int y, int x0, int x1, byte[] c, bool blend)
        {
            if (x1 < x0) return;
            byte[] p = img.Rgba;
            int i0 = (y * img.Width + x0) * 4, n = x1 - x0 + 1;
            if (!blend || c[3] == 255)
            {
                p[i0] = c[0]; p[i0 + 1] = c[1]; p[i0 + 2] = c[2]; p[i0 + 3] = c[3];
                int done = 1;
                while (done < n)
                {
                    int k = Math.Min(done, n - done);
                    Buffer.BlockCopy(p, i0, p, i0 + done * 4, k * 4);
                    done += k;
                }
                return;
            }
            // Source-over per pixel; runs of equal destination pixels (the common case) reuse the last result.
            int a = c[3], ia = 255 - a, ca = c[0] * a, cb = c[1] * a, cc = c[2] * a;
            int lr = -1, lg = -1, lb = -1, la = -1;
            byte rr = 0, rg = 0, rb = 0, ra = 0;
            for (int i = i0, end = i0 + n * 4; i < end; i += 4)
            {
                int dr = p[i], dg = p[i + 1], db = p[i + 2], da = p[i + 3];
                if (dr != lr || dg != lg || db != lb || da != la)
                {
                    lr = dr; lg = dg; lb = db; la = da;
                    rr = (byte)((ca + dr * ia) / 255); rg = (byte)((cb + dg * ia) / 255); rb = (byte)((cc + db * ia) / 255);
                    ra = (byte)Math.Max(da, a);
                }
                p[i] = rr; p[i + 1] = rg; p[i + 2] = rb; p[i + 3] = ra;
            }
        }

        private static void FillRect(MapImage img, int x0, int y0, int w, int h, byte[] c, bool blend)
        {
            int xa = Math.Max(0, x0), xb = Math.Min(img.Width, x0 + w) - 1;
            for (int y = Math.Max(0, y0); y < Math.Min(img.Height, y0 + h); y++) Span(img, y, xa, xb, c, blend);
        }

        /// <summary>Scaled (pixel space, double) coordinates of every k-th point (k >= 1, at least 3 kept for polygons).</summary>
        private static int Scaled(List<float[]> pts, double s, int k, double[] xs, double[] ys)
        {
            int m = 0;
            for (int i = 0; i < pts.Count; i += k) { xs[m] = pts[i][0] * s; ys[m] = pts[i][1] * s; m++; }
            return m;
        }

        /// <summary>Rows [r0, r1] (clamped to the image) whose centre lies in [min(ya,yb), max(ya,yb)); false if none.</summary>
        private static bool RowRange(double ya, double yb, int H, out int r0, out int r1)
        {
            r0 = 0; r1 = -1;
            if (ya == yb || double.IsNaN(ya) || double.IsNaN(yb)) return false;
            double lo = Math.Min(ya, yb), hi = Math.Max(ya, yb);
            double f0 = Math.Ceiling(lo - 0.5), f1 = Math.Ceiling(hi - 0.5) - 1;   // y + 0.5 in [lo, hi)
            if (f1 < 0 || f0 > H - 1 || f0 > f1) return false;
            r0 = (int)Math.Max(0.0, f0); r1 = (int)Math.Min(H - 1.0, f1);
            return true;
        }

        /// <summary>Even-odd scanline fill, sampled at pixel centres. All maths in double (coordinates up to the float
        /// range neither overflow nor vanish); every edge only visits the image rows it spans, crossings left / right
        /// of the image are clamped just outside it (only their parity matters), and the work is capped by the budget
        /// (the polygon is decimated to every k-th point until it fits, or skipped when the budget is spent).</summary>
        private static void FillPoly(MapImage img, List<float[]> pts, byte[] c, bool blend, Budget bud)
        {
            int n = pts.Count;
            if (n < 3) return;
            if (bud.Cross <= 0 || bud.Pixels <= 0) { img.Simplified = true; return; }
            double s = img.Scale;
            int H = img.Height, W = img.Width;
            double[] px = new double[n], py = new double[n];
            int k = 1, m;
            long est;
            while (true)
            {
                m = Scaled(pts, s, k, px, py);
                est = 0;
                for (int i = 0, j = m - 1; i < m; j = i++)
                {
                    int r0, r1;
                    if (RowRange(py[i], py[j], H, out r0, out r1)) est += r1 - r0 + 1;
                }
                if (est <= bud.Cross || m <= 3) break;
                k *= 2;
                img.Simplified = true;
            }
            if (m < 3) return;
            bud.Cross -= est;
            if (est == 0) return;
            if (est > int.MaxValue / 2) { img.Simplified = true; return; }
            // bucket the crossings by row (counting sort), then sort each row's crossings
            int[] start = new int[H + 1];
            for (int i = 0, j = m - 1; i < m; j = i++)
            {
                int r0, r1;
                if (RowRange(py[i], py[j], H, out r0, out r1)) for (int y = r0; y <= r1; y++) start[y + 1]++;
            }
            for (int y = 0; y < H; y++) start[y + 1] += start[y];
            int[] fill = new int[H];
            double[] xsAll = new double[start[H]];
            for (int i = 0, j = m - 1; i < m; j = i++)
            {
                int r0, r1;
                if (!RowRange(py[i], py[j], H, out r0, out r1)) continue;
                double xa = px[i], ya = py[i], inv = (px[j] - xa) / (py[j] - ya);
                for (int y = r0; y <= r1; y++)
                {
                    double x = xa + (y + 0.5 - ya) * inv;
                    if (!(x >= -1.0)) x = -1.0; else if (x > W + 1.0) x = W + 1.0;   // NaN -> left of the image
                    xsAll[start[y] + fill[y]++] = x;
                }
            }
            long pixels = 0;
            for (int y = 0; y < H; y++)
            {
                int a0 = start[y], cnt = start[y + 1] - a0;
                if (cnt < 2) continue;
                SortRange(xsAll, a0, a0 + cnt - 1);
                for (int q = 0; q + 1 < cnt; q += 2)
                {
                    double fa = Math.Ceiling(xsAll[a0 + q] - 0.5), fb = Math.Floor(xsAll[a0 + q + 1] - 0.5);
                    if (fb < 0 || fa > W - 1 || fa > fb) continue;
                    int xa = (int)Math.Max(0.0, fa), xb = (int)Math.Min(W - 1.0, fb);
                    Span(img, y, xa, xb, c, blend);
                    pixels += blend && c[3] != 255 ? xb - xa + 1 : (xb - xa + 4) / 4;
                }
            }
            bud.Pixels -= pixels;
        }

        /// <summary>In-place ascending sort of a[lo..hi] (quicksort, median of three, insertion sort for short runs;
        /// recursion only into the smaller half). Several times faster than Array.Sort(double[], int, int) on mono.</summary>
        private static void SortRange(double[] a, int lo, int hi)
        {
            while (hi - lo > 16)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (a[mid] < a[lo]) Swap(a, mid, lo);
                if (a[hi] < a[lo]) Swap(a, hi, lo);
                if (a[hi] < a[mid]) Swap(a, hi, mid);
                double pv = a[mid];
                int i = lo, j = hi;
                while (i <= j)
                {
                    while (a[i] < pv) i++;
                    while (a[j] > pv) j--;
                    if (i <= j) { Swap(a, i, j); i++; j--; }
                }
                if (j - lo < hi - i) { SortRange(a, lo, j); lo = i; }
                else { SortRange(a, i, hi); hi = j; }
            }
            for (int i = lo + 1; i <= hi; i++)
            {
                double v = a[i];
                int j = i - 1;
                while (j >= lo && a[j] > v) { a[j + 1] = a[j]; j--; }
                a[j + 1] = v;
            }
        }

        private static void Swap(double[] a, int i, int j) { double t = a[i]; a[i] = a[j]; a[j] = t; }

        private static void DrawPolyline(MapImage img, List<float[]> pts, bool closed, byte[] c, Budget bud)
        {
            int n = pts.Count;
            if (n < 2) return;
            if (bud.Steps <= 0) { img.Simplified = true; return; }
            double s = img.Scale;
            double[] px = new double[n], py = new double[n];
            double xmin = -2.0, ymin = -2.0, xmax = img.Width + 2.0, ymax = img.Height + 2.0;
            int k = 1, m;
            long est;
            while (true)
            {
                m = Scaled(pts, s, k, px, py);
                if (k > 1 && (n - 1) % k != 0) { px[m] = pts[n - 1][0] * s; py[m] = pts[n - 1][1] * s; m++; }   // keep the end point
                est = 0;
                int segs = closed && m > 2 ? m : m - 1;
                for (int i = 0; i < segs; i++)
                {
                    int j = (i + 1) % m;
                    double x0 = px[i], y0 = py[i], x1 = px[j], y1 = py[j];
                    if (ClipSegment(ref x0, ref y0, ref x1, ref y1, xmin, ymin, xmax, ymax))
                        est += (long)Math.Ceiling(Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0))) + 1;
                }
                if (est <= bud.Steps || m <= 3) break;
                k *= 2;
                img.Simplified = true;
            }
            bud.Steps -= est;
            int sg = closed && m > 2 ? m : m - 1;
            for (int i = 0; i < sg; i++)
            {
                int j = (i + 1) % m;
                Line(img, px[i], py[i], px[j], py[j], c);
            }
        }

        /// <summary>Liang-Barsky: clips the segment (x0,y0)-(x1,y1) to [xmin, xmax] x [ymin, ymax]; false if nothing
        /// of it is inside.</summary>
        public static bool ClipSegment(ref double x0, ref double y0, ref double x1, ref double y1,
                                       double xmin, double ymin, double xmax, double ymax)
        {
            double dx = x1 - x0, dy = y1 - y0, t0 = 0.0, t1 = 1.0;
            if (!ClipTest(-dx, x0 - xmin, ref t0, ref t1)) return false;
            if (!ClipTest(dx, xmax - x0, ref t0, ref t1)) return false;
            if (!ClipTest(-dy, y0 - ymin, ref t0, ref t1)) return false;
            if (!ClipTest(dy, ymax - y0, ref t0, ref t1)) return false;
            double nx0 = x0 + t0 * dx, ny0 = y0 + t0 * dy, nx1 = x0 + t1 * dx, ny1 = y0 + t1 * dy;
            x0 = Math.Min(xmax, Math.Max(xmin, nx0)); y0 = Math.Min(ymax, Math.Max(ymin, ny0));
            x1 = Math.Min(xmax, Math.Max(xmin, nx1)); y1 = Math.Min(ymax, Math.Max(ymin, ny1));
            return true;
        }

        private static bool ClipTest(double p, double q, ref double t0, ref double t1)
        {
            if (double.IsNaN(p) || double.IsNaN(q)) return false;
            if (p == 0.0) return q >= 0.0;          // parallel: inside or outside this boundary
            double r = q / p;
            if (p < 0.0) { if (r > t1) return false; if (r > t0) t0 = r; }
            else { if (r < t0) return false; if (r < t1) t1 = r; }
            return true;
        }

        /// <summary>2 px wide line (a 2x2 block per step) between pixel-space points. The segment is clipped to the
        /// image (plus a 2 px margin) first, so far-away or huge segments cost at most ~(W + H) steps.</summary>
        private static void Line(MapImage img, double x0, double y0, double x1, double y1, byte[] c)
        {
            if (!ClipSegment(ref x0, ref y0, ref x1, ref y1, -2.0, -2.0, img.Width + 2.0, img.Height + 2.0)) return;
            double dx = x1 - x0, dy = y1 - y0;
            int steps = (int)Math.Ceiling(Math.Max(Math.Abs(dx), Math.Abs(dy)));   // <= W + H + 8 after clipping
            int W = img.Width, H = img.Height, row = W * 4;
            byte[] p = img.Rgba;
            byte c0 = c[0], c1 = c[1], c2 = c[2], c3 = c[3];
            for (int i = 0; i <= steps; i++)
            {
                double t = steps == 0 ? 0.0 : (double)i / steps;
                int x = (int)Math.Floor(x0 + dx * t - 0.5), y = (int)Math.Floor(y0 + dy * t - 0.5);
                if (x >= 0 && y >= 0 && x + 1 < W && y + 1 < H)
                {
                    int q = (y * W + x) * 4;
                    p[q] = c0; p[q + 1] = c1; p[q + 2] = c2; p[q + 3] = c3;
                    p[q + 4] = c0; p[q + 5] = c1; p[q + 6] = c2; p[q + 7] = c3;
                    q += row;
                    p[q] = c0; p[q + 1] = c1; p[q + 2] = c2; p[q + 3] = c3;
                    p[q + 4] = c0; p[q + 5] = c1; p[q + 6] = c2; p[q + 7] = c3;
                    continue;
                }
                Put(img, x, y, c, false); Put(img, x + 1, y, c, false);
                Put(img, x, y + 1, c, false); Put(img, x + 1, y + 1, c, false);
            }
        }
    }
}
