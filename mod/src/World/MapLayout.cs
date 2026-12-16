// Pure, Unity-free layout of the Bilewater map (unit-tested by tests/core). Silksong scenes have no shared world
// coordinates, so a global layout is computed from the gate connections:
// - BFS from the entry room over the gate graph, treated as UNDIRECTED (a room reachable only through a one-way gate
//   of another room is still placed next to it);
// - a neighbour is placed so that its matching gate (TargetScene/EntryPoint, else a gate leading back) sits next to
//   ours with a small gap: our right gate -> the neighbour is to the right, top -> above, etc. Door gates have no
//   direction: the neighbour goes to the right (or to the left when the door belongs to the room being placed);
// - overlaps are resolved deterministically by pushing the new room further in the placement direction past the
//   room it overlaps (logged in Problems); already placed rooms are never moved (cycles only produce a Problem when
//   the loop does not close);
// - rooms not connected to the entry are laid out per connected component and put in a separate row below.
// Coordinates: world units, y up, room origin = bottom-left corner of the room's [0,W]x[0,H] rectangle.
// C# 7 only (mono mcs).
using System;
using System.Collections.Generic;
using Bilewater.Pack;

namespace Bilewater.World
{
    public class MapRoom
    {
        public string Name;          // Silksong scene name ("Shadow_01")
        public LevelData Level;
        public float X, Y, W, H;     // layout rectangle (bottom-left + size)
        /// <summary>Connected to the entry room through gates (in either direction).</summary>
        public bool Reachable;
        /// <summary>0 = the entry room's component, 1.. = the other components in pack order.</summary>
        public int Component;
        public int Order;            // placement order (deterministic)

        public float MaxX { get { return X + W; } }
        public float MaxY { get { return Y + H; } }
    }

    public class MapLayout
    {
        /// <summary>Gap between two connected rooms (world units).</summary>
        public const float Gap = 2f;
        /// <summary>Gap between the main map and the row of unreachable components, and between components.</summary>
        public const float RowGap = 8f;
        /// <summary>A loop is reported when the two placements of a room differ by more than this.</summary>
        public const float LoopTolerance = 1f;

        public readonly List<MapRoom> Rooms = new List<MapRoom>();
        public readonly Dictionary<string, MapRoom> ByName = new Dictionary<string, MapRoom>();
        public readonly List<string> Problems = new List<string>();
        public string Entry;

        public MapRoom Get(string silksongName)
        {
            MapRoom r;
            return silksongName != null && ByName.TryGetValue(silksongName, out r) ? r : null;
        }

        /// <summary>{minX, minY, maxX, maxY} of the given rooms (all rooms when null); null when there is none.</summary>
        public float[] Bounds(ICollection<string> names)
        {
            float a = float.MaxValue, b = float.MaxValue, c = float.MinValue, d = float.MinValue;
            bool any = false;
            foreach (MapRoom r in Rooms)
            {
                if (names != null && !names.Contains(r.Name)) continue;
                any = true;
                a = Math.Min(a, r.X); b = Math.Min(b, r.Y); c = Math.Max(c, r.MaxX); d = Math.Max(d, r.MaxY);
            }
            return any ? new float[] { a, b, c, d } : null;
        }

        // ------------------------------------------------------------------------------------------------
        // Graph
        // ------------------------------------------------------------------------------------------------

        private class Edge
        {
            public MapRoom From, To;     // the gate belongs to From and leads to To
            public GateData Gate;        // gate in From
            public GateData Match;       // arrival gate in To (null if none could be found)
            public GatePos Dir;          // position of Gate in From (Top/Right/Left/Bottom/Door)
        }

        private struct Link
        {
            public Edge E;
            public bool Forward;         // true: the room being expanded is E.From
        }

        private readonly Dictionary<MapRoom, List<Link>> links = new Dictionary<MapRoom, List<Link>>();

        public static MapLayout Build(IList<LevelData> levels, string entryScene)
        {
            MapLayout m = new MapLayout();
            try { m.BuildInner(levels, entryScene); }
            catch (Exception e) { m.Problems.Add("Map layout failed: " + e.Message); }
            return m;
        }

        private static float Size(float v, float fallback)
        {
            return (float.IsNaN(v) || float.IsInfinity(v) || v <= 0f) ? fallback : v;
        }

        private static bool Finite(float v) { return !float.IsNaN(v) && !float.IsInfinity(v); }

        private void BuildInner(IList<LevelData> levels, string entryScene)
        {
            if (levels == null) return;
            foreach (LevelData l in levels)
            {
                if (l == null || string.IsNullOrEmpty(l.Name) || ByName.ContainsKey(l.Name)) continue;
                MapRoom r = new MapRoom { Name = l.Name, Level = l, W = Size(l.Width, 30f), H = Size(l.Height, 17f), Order = -1, Component = -1 };
                Rooms.Add(r);
                ByName[r.Name] = r;
                links[r] = new List<Link>();
            }
            if (Rooms.Count == 0) return;

            // Edges in pack order / gate order; forward links first, reverse links are appended in the same order.
            List<Edge> edges = new List<Edge>();
            foreach (MapRoom a in Rooms)
            {
                if (a.Level.Gates == null) continue;
                foreach (GateData g in a.Level.Gates)
                {
                    if (g == null || !Finite(g.X) || !Finite(g.Y) || string.IsNullOrEmpty(g.TargetScene) || g.TargetScene == a.Name) continue;
                    MapRoom b;
                    if (!ByName.TryGetValue(g.TargetScene, out b)) continue; // external / sealed: no neighbour
                    Edge e = new Edge
                    {
                        From = a, To = b, Gate = g, Match = FindMatch(b.Level, g.EntryPoint, a.Name),
                        Dir = GateNames.FromName(GateNames.ObjectName(g, a.W, a.H))
                    };
                    edges.Add(e);
                }
            }
            foreach (Edge e in edges) links[e.From].Add(new Link { E = e, Forward = true });
            foreach (Edge e in edges) links[e.To].Add(new Link { E = e, Forward = false });

            MapRoom entry = Get(entryScene);
            if (entry == null)
            {
                if (!string.IsNullOrEmpty(entryScene)) Problems.Add("Map: entry room '" + entryScene + "' is not in the pack; using " + Rooms[0].Name + ".");
                entry = Rooms[0];
            }
            Entry = entry.Name;

            int order = 0;
            List<MapRoom> main = PlaceComponent(entry, 0, ref order);
            foreach (MapRoom r in main) r.Reachable = true;

            // Unreachable components: own BFS each (pack order), then a row below the main map.
            float[] mb = BoundsOf(main);
            float cursorX = mb[0];
            float rowTop = mb[1] - RowGap;
            int comp = 1;
            foreach (MapRoom r in Rooms)
            {
                if (r.Order >= 0) continue;
                List<MapRoom> c = PlaceComponent(r, comp, ref order);
                float[] cb = BoundsOf(c);
                float dx = cursorX - cb[0], dy = rowTop - cb[3];
                foreach (MapRoom q in c) { q.X += dx; q.Y += dy; q.Reachable = false; }
                cursorX += (cb[2] - cb[0]) + RowGap;
                Problems.Add("Map: " + Names(c) + " not connected to " + entry.Name + "; drawn in a separate row.");
                comp++;
            }
        }

        private static string Names(List<MapRoom> c)
        {
            List<string> n = new List<string>();
            foreach (MapRoom r in c) n.Add(r.Name);
            return string.Join(", ", n.ToArray());
        }

        private static float[] BoundsOf(List<MapRoom> c)
        {
            float a = float.MaxValue, b = float.MaxValue, cc = float.MinValue, d = float.MinValue;
            foreach (MapRoom r in c) { a = Math.Min(a, r.X); b = Math.Min(b, r.Y); cc = Math.Max(cc, r.MaxX); d = Math.Max(d, r.MaxY); }
            return new float[] { a, b, cc, d };
        }

        /// <summary>Arrival gate of a link into <paramref name="target"/>: the named entry point, else a gate of the
        /// target that leads back to <paramref name="fromScene"/>, else null (same rule as WorldPlan.ResolveEntry).</summary>
        private static GateData FindMatch(LevelData target, string entryPoint, string fromScene)
        {
            if (target.Gates == null) return null;
            if (!string.IsNullOrEmpty(entryPoint))
                foreach (GateData g in target.Gates)
                    if (g != null && g.Name == entryPoint && Finite(g.X) && Finite(g.Y)) return g;
            foreach (GateData g in target.Gates)
                if (g != null && g.TargetScene == fromScene && Finite(g.X) && Finite(g.Y)) return g;
            return null;
        }

        /// <summary>BFS placement of one connected component. The start room is at (0,0).</summary>
        private List<MapRoom> PlaceComponent(MapRoom start, int component, ref int order)
        {
            List<MapRoom> placed = new List<MapRoom>();
            Queue<MapRoom> queue = new Queue<MapRoom>();
            start.X = 0f; start.Y = 0f; start.Order = order++; start.Component = component;
            placed.Add(start);
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                MapRoom p = queue.Dequeue();
                foreach (Link lk in links[p])
                {
                    MapRoom q = lk.Forward ? lk.E.To : lk.E.From;
                    if (q == p) continue;
                    float x, y;
                    GatePos push;
                    Place(lk, p, q, out x, out y, out push);
                    if (q.Order >= 0)
                    {
                        if (q.Component == component && (Math.Abs(q.X - x) > LoopTolerance || Math.Abs(q.Y - y) > LoopTolerance))
                            Problems.Add("Map: gate " + lk.E.From.Name + "/" + lk.E.Gate.Name + " -> " + lk.E.To.Name
                                         + " does not line up with the layout (loop or moved room); drawn apart.");
                        continue;
                    }
                    q.X = x; q.Y = y;
                    Resolve(q, placed, push);
                    q.Order = order++;
                    q.Component = component;
                    placed.Add(q);
                    queue.Enqueue(q);
                }
            }
            return placed;
        }

        /// <summary>Position of <paramref name="q"/> given the placed room <paramref name="p"/> and the link between them.</summary>
        private static void Place(Link lk, MapRoom p, MapRoom q, out float x, out float y, out GatePos push)
        {
            Edge e = lk.E;
            MapRoom to = e.To;
            GatePos d = e.Dir;
            float gx = e.Gate.X, gy = e.Gate.Y;
            float hx, hy;
            if (e.Match != null) { hx = e.Match.X; hy = e.Match.Y; }
            else
            {
                // No arrival gate: assume the opposite edge of the target, at the same height / position.
                switch (d)
                {
                    case GatePos.Right: hx = 0f; hy = Clamp(gy, 0f, to.H); break;
                    case GatePos.Left: hx = to.W; hy = Clamp(gy, 0f, to.H); break;
                    case GatePos.Top: hx = Clamp(gx, 0f, to.W); hy = 0f; break;
                    case GatePos.Bottom: hx = Clamp(gx, 0f, to.W); hy = to.H; break;
                    default: hx = 0f; hy = Clamp(gy, 0f, to.H); break;
                }
            }
            float ox = 0f, oy = 0f;
            switch (d)
            {
                case GatePos.Right: ox = Gap; break;
                case GatePos.Left: ox = -Gap; break;
                case GatePos.Top: oy = Gap; break;
                case GatePos.Bottom: oy = -Gap; break;
            }
            bool door = d != GatePos.Right && d != GatePos.Left && d != GatePos.Top && d != GatePos.Bottom;
            if (lk.Forward)
            {
                // p == from, q == to
                if (door) { x = p.X + p.W + Gap; y = p.Y + gy - hy; push = GatePos.Right; }
                else { x = p.X + gx + ox - hx; y = p.Y + gy + oy - hy; push = d; }
            }
            else
            {
                // p == to, q == from
                if (door) { x = p.X - q.W - Gap; y = p.Y + hy - gy; push = GatePos.Left; }
                else { x = p.X + hx - ox - gx; y = p.Y + hy - oy - gy; push = Opposite(d); }
            }
        }

        private static GatePos Opposite(GatePos d)
        {
            switch (d)
            {
                case GatePos.Right: return GatePos.Left;
                case GatePos.Left: return GatePos.Right;
                case GatePos.Top: return GatePos.Bottom;
                case GatePos.Bottom: return GatePos.Top;
                default: return GatePos.Right;
            }
        }

        public static bool Overlaps(MapRoom a, MapRoom b)
        {
            const float eps = 0.01f;
            return Math.Min(a.MaxX, b.MaxX) - Math.Max(a.X, b.X) > eps && Math.Min(a.MaxY, b.MaxY) - Math.Max(a.Y, b.Y) > eps;
        }

        /// <summary>Pushes <paramref name="q"/> in direction <paramref name="push"/> past every placed room it overlaps.
        /// Each step moves q past the far side of one room, so it ends after at most placed.Count steps.</summary>
        private void Resolve(MapRoom q, List<MapRoom> placed, GatePos push)
        {
            for (int step = 0; step <= placed.Count; step++)
            {
                MapRoom hit = null;
                foreach (MapRoom r in placed) if (Overlaps(q, r)) { hit = r; break; }
                if (hit == null) return;
                switch (push)
                {
                    case GatePos.Left: q.X = hit.X - q.W - Gap; break;
                    case GatePos.Top: q.Y = hit.MaxY + Gap; break;
                    case GatePos.Bottom: q.Y = hit.Y - q.H - Gap; break;
                    default: q.X = hit.MaxX + Gap; break;
                }
                Problems.Add("Map: " + q.Name + " overlapped " + hit.Name + "; moved " + push.ToString().ToLowerInvariant() + ".");
            }
            foreach (MapRoom r in placed)
                if (Overlaps(q, r)) { Problems.Add("Map: " + q.Name + " still overlaps " + r.Name + "."); return; }
        }

        /// <summary>Clamp; NaN -> lo (a NaN marker/hero position would give the UI element a NaN anchoredPosition).</summary>
        public static float Clamp(float v, float lo, float hi) { return float.IsNaN(v) || v < lo ? lo : (v > hi ? hi : v); }
    }

    public enum MapMarkerKind { Exit, Boss, Spring }

    public class MapMarker
    {
        public string Scene;          // Silksong scene name
        public float X, Y;            // room-local world units
        public MapMarkerKind Kind;
    }

    public static class MapMarkers
    {
        /// <summary>Waterways exit (the entry gate), Groal's arena (rooms with a boss) and springs (benches).</summary>
        public static List<MapMarker> Collect(WorldPlan plan)
        {
            List<MapMarker> list = new List<MapMarker>();
            if (plan == null) return list;
            foreach (ScenePlan sp in plan.Scenes)
            {
                if (sp == null || sp.Level == null) continue;
                LevelData l = sp.Level;
                foreach (GatePlan gp in sp.Gates)
                    if (gp != null && gp.Kind == GateKind.Entry && gp.Gate != null)
                        list.Add(new MapMarker { Scene = l.Name, Kind = MapMarkerKind.Exit, X = MapLayout.Clamp(gp.Gate.X, 0f, l.Width), Y = MapLayout.Clamp(gp.Gate.Y, 0f, l.Height) });
                if (l.Boss != null)
                    list.Add(new MapMarker { Scene = l.Name, Kind = MapMarkerKind.Boss, X = MapLayout.Clamp(l.Boss.X, 0f, l.Width), Y = MapLayout.Clamp(l.Boss.Y, 0f, l.Height) });
                foreach (float[] s in Benches.FindSprings(l))
                    list.Add(new MapMarker { Scene = l.Name, Kind = MapMarkerKind.Spring, X = MapLayout.Clamp(s[0], 0f, l.Width), Y = MapLayout.Clamp(s[1], 0f, l.Height) });
            }
            return list;
        }
    }
}
