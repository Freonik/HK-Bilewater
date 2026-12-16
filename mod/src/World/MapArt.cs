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
            if (lvl != null && lvl.Colliders != null)
            {
                // Liquids first, then solid terrain on top, then all edges.
                foreach (ColliderData c in lvl.Colliders)
                {
                    if (!Drawable(c) || c.Shape != "poly") continue;
                    if (c.Role == ColliderRole.Water) FillPoly(img, c.Points, WaterTint, true);
                    else if (c.Role == ColliderRole.MaggotWater) FillPoly(img, c.Points, MaggotTint, true);
                }
                foreach (ColliderData c in lvl.Colliders)
                    if (Drawable(c) && c.Shape == "poly" && c.Role == ColliderRole.Terrain && !c.Trigger) FillPoly(img, c.Points, Solid, false);
                foreach (ColliderData c in lvl.Colliders)
                {
                    if (!Drawable(c)) continue;
                    byte[] col;
                    if (c.Role == ColliderRole.Terrain && !c.Trigger) col = Edge;
                    else if (c.Role == ColliderRole.Spikes || c.Role == ColliderRole.Damage) col = HazardEdge;
                    else continue;
                    DrawPolyline(img, c.Points, c.Shape == "poly", col);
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

        private static void FillRect(MapImage img, int x0, int y0, int w, int h, byte[] c, bool blend)
        {
            for (int y = Math.Max(0, y0); y < Math.Min(img.Height, y0 + h); y++)
                for (int x = Math.Max(0, x0); x < Math.Min(img.Width, x0 + w); x++)
                    Put(img, x, y, c, blend);
        }

        /// <summary>Even-odd scanline fill, sampled at pixel centres.</summary>
        private static void FillPoly(MapImage img, List<float[]> pts, byte[] c, bool blend)
        {
            int n = pts.Count;
            if (n < 3) return;
            float s = img.Scale;
            float minY = float.MaxValue, maxY = float.MinValue;
            foreach (float[] p in pts) { minY = Math.Min(minY, p[1] * s); maxY = Math.Max(maxY, p[1] * s); }
            int y0 = Math.Max(0, (int)Math.Floor(minY)), y1 = Math.Min(img.Height - 1, (int)Math.Ceiling(maxY));
            List<float> xs = new List<float>();
            for (int y = y0; y <= y1; y++)
            {
                float sy = y + 0.5f;
                xs.Clear();
                for (int i = 0, j = n - 1; i < n; j = i++)
                {
                    float ya = pts[i][1] * s, yb = pts[j][1] * s;
                    if ((ya > sy) == (yb > sy)) continue;
                    float xa = pts[i][0] * s, xb = pts[j][0] * s;
                    xs.Add(xa + (sy - ya) * (xb - xa) / (yb - ya));
                }
                if (xs.Count < 2) continue;
                xs.Sort();
                for (int k = 0; k + 1 < xs.Count; k += 2)
                {
                    int xa = Math.Max(0, (int)Math.Ceiling(xs[k] - 0.5f));
                    int xb = Math.Min(img.Width - 1, (int)Math.Floor(xs[k + 1] - 0.5f));
                    for (int x = xa; x <= xb; x++) Put(img, x, y, c, blend);
                }
            }
        }

        private static void DrawPolyline(MapImage img, List<float[]> pts, bool closed, byte[] c)
        {
            int n = pts.Count;
            for (int i = 0; i + 1 < n; i++) Line(img, pts[i], pts[i + 1], c);
            if (closed && n > 2) Line(img, pts[n - 1], pts[0], c);
        }

        /// <summary>2 px wide line (a 2x2 block per step).</summary>
        private static void Line(MapImage img, float[] a, float[] b, byte[] c)
        {
            float s = img.Scale;
            float x0 = a[0] * s, y0 = a[1] * s, x1 = b[0] * s, y1 = b[1] * s;
            float dx = x1 - x0, dy = y1 - y0;
            int steps = (int)Math.Ceiling(Math.Max(Math.Abs(dx), Math.Abs(dy)));
            if (steps > 100000) steps = 100000; // guards absurd coordinates
            for (int i = 0; i <= steps; i++)
            {
                float t = steps == 0 ? 0f : (float)i / steps;
                int x = (int)Math.Floor(x0 + dx * t - 0.5f), y = (int)Math.Floor(y0 + dy * t - 0.5f);
                Put(img, x, y, c, false); Put(img, x + 1, y, c, false);
                Put(img, x, y + 1, c, false); Put(img, x + 1, y + 1, c, false);
            }
        }
    }
}
