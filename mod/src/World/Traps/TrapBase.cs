// Base class and helpers of the Bilewater traps (see docs/TRAPS.md). Owned by the traps agent.
using System;
using System.Collections.Generic;
using Bilewater.Actors;
using Bilewater.Core;
using Bilewater.Pack;
using UnityEngine;

namespace Bilewater.World.Traps
{
    /// <summary>One trap of the room. Subclasses never take hero control (no soft-lock possible) and catch their own
    /// exceptions: a failing trap disables itself and logs once.</summary>
    public abstract class TrapBase : MonoBehaviour
    {
        public TrapData Data;
        public RoomBuilder.Room Room;
        /// <summary>True when a tripwire links to this trap (its own auto-trigger, if any, is then off).</summary>
        public bool Linked;

        /// <summary>Build visuals/colliders. Called once right after AddComponent. May throw (the caller logs/skips).</summary>
        public abstract void Init();

        /// <summary>The TRAP event (from a tripwire). doubleSwing = "TRAP DOUBLE".</summary>
        public virtual void Fire(bool doubleSwing) { }

        protected void Fail(string where, Exception e)
        {
            Log.Error("Trap " + (Data != null ? Data.Type + " " + Data.Path : name) + " " + where + " (trap disabled)", e);
            enabled = false;
        }
    }

    public static class TrapUtil
    {
        public const int TerrainMask = 1 << Hazards.TerrainLayer;

        public static bool HeroActive { get { return EnemyBase.HeroActive; } }

        public static HeroController Hero { get { return HeroController.instance; } }

        /// <summary>World bounds of the hero's body collider (falls back to a 0.5 x 1.3 box at its position).</summary>
        public static Bounds HeroBounds()
        {
            HeroController h = HeroController.instance;
            if (h == null) return new Bounds(new Vector3(-9999f, -9999f, 0f), Vector3.zero);
            Collider2D c = h.GetComponent<Collider2D>();
            if (c != null && c.enabled) return c.bounds;
            Vector3 p = h.transform.position;
            return new Bounds(p, new Vector3(0.5f, 1.3f, 0.1f));
        }

        /// <summary>The point is inside the camera view enlarged by `margin` units (HK view: +-14.6 x +-8.3 units).</summary>
        public static bool OnCamera(Vector2 p, float margin)
        {
            try
            {
                GameCameras gc = GameCameras.instance;
                Camera cam = gc != null ? gc.mainCamera : null;
                if (cam == null) return true;
                Vector3 c = cam.transform.position;
                return Mathf.Abs(p.x - c.x) <= 14.6f + margin && Mathf.Abs(p.y - c.y) <= 8.3f + margin;
            }
            catch (Exception) { return true; }
        }

        public static void Shake(string evt)
        {
            try
            {
                GameCameras gc = GameCameras.instance;
                if (gc != null && gc.cameraShakeFSM != null) gc.cameraShakeFSM.SendEvent(evt);
            }
            catch (Exception) { }
        }

        /// <summary>`path` is `root` or lies under it in the hierarchy.</summary>
        public static bool Under(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return false;
            return path == root || path.StartsWith(root + "/", StringComparison.Ordinal);
        }

        public static bool InWater(RoomBuilder.Room room, Vector2 p)
        {
            if (room == null) return false;
            foreach (Region r in room.Water) if (r.Contains(p)) return true;
            foreach (Region r in room.Maggot) if (r.Contains(p)) return true;
            return false;
        }

        /// <summary>A trigger box on the ENEMIES layer that nail/spell hits reach (IHitResponder) without letting the
        /// hero pogo off it (NonBouncer, active by default [IL NonBouncer::.ctor]).</summary>
        public static GameObject HitBox(string name, Transform parent, Vector2 centre, Vector2 size)
        {
            GameObject go = new GameObject(name);
            go.layer = EnemyBase.LayerEnemies;
            go.transform.SetParent(parent, false);
            go.transform.position = new Vector3(centre.x, centre.y, 0f);
            Rigidbody2D rb = go.AddComponent<Rigidbody2D>();
            rb.isKinematic = true;
            BoxCollider2D bc = go.AddComponent<BoxCollider2D>();
            bc.size = new Vector2(Mathf.Max(0.1f, size.x), Mathf.Max(0.1f, size.y));
            bc.isTrigger = true;
            go.AddComponent<NonBouncer>();
            return go;
        }

        public static SpriteRenderer Placeholder(string name, Transform parent, Vector2 localPos, Vector2 size, Color c, int order)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(localPos.x, localPos.y - size.y * 0.5f, 0.01f); // Box pivot: bottom centre
            SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = SpriteLoader.Box(c, size);
            sr.sortingOrder = order;
            return sr;
        }
    }

    /// <summary>Finds the room objects RoomBuilder made from pack entries that belong to a trap (by hierarchy path), so
    /// the trap can move/hide/replace them: sprites (matched by name = png and position) and colliders (matched by
    /// their baked points).</summary>
    public class TrapClaim
    {
        public readonly List<Transform> Sprites = new List<Transform>();
        /// <summary>The pack entry of each claimed sprite (same index as Sprites).</summary>
        public readonly List<SpriteData> SpriteEntries = new List<SpriteData>();
        public readonly List<GameObject> BuiltColliders = new List<GameObject>();
        /// <summary>Solid colliders of the trap that RoomBuilder did not build (role "other": FSM-driven terrain).</summary>
        public readonly List<ColliderData> UnbuiltSolids = new List<ColliderData>();
        public readonly List<ColliderData> BuiltData = new List<ColliderData>();

        public static TrapClaim Collect(RoomBuilder.Room room, string trapPath)
        {
            TrapClaim c = new TrapClaim();
            if (room == null || room.Level == null || room.Root == null || string.IsNullOrEmpty(trapPath)) return c;
            LevelData lvl = room.Level;

            // ---- sprites
            List<SpriteData> sds = new List<SpriteData>();
            if (lvl.Sprites != null)
                foreach (SpriteData s in lvl.Sprites)
                    if (s != null && TrapUtil.Under(s.Path, trapPath)) sds.Add(s);
            if (sds.Count > 0)
            {
                Dictionary<string, List<Transform>> byName = new Dictionary<string, List<Transform>>();
                foreach (SpriteRenderer sr in room.Root.GetComponentsInChildren<SpriteRenderer>(true))
                {
                    List<Transform> l;
                    string key = sr.gameObject.name;
                    if (!byName.TryGetValue(key, out l)) byName[key] = l = new List<Transform>();
                    l.Add(sr.transform);
                }
                foreach (SpriteData s in sds)
                {
                    List<Transform> l;
                    if (s.Png == null || !byName.TryGetValue(s.Png, out l)) continue;
                    Transform best = null;
                    float bd = 0.05f;
                    foreach (Transform t in l)
                    {
                        if (c.Sprites.Contains(t)) continue;
                        float d = Vector2.Distance(t.position, new Vector2(s.X, s.Y));
                        if (d <= bd) { bd = d; best = t; }
                    }
                    if (best != null) { c.Sprites.Add(best); c.SpriteEntries.Add(s); }
                }
            }

            // ---- colliders
            List<ColliderData> cds = new List<ColliderData>();
            if (lvl.Colliders != null)
                foreach (ColliderData cd in lvl.Colliders)
                    if (cd != null && cd.Points != null && cd.Points.Count >= 2 && TrapUtil.Under(cd.Path, trapPath)) cds.Add(cd);
            if (cds.Count > 0)
            {
                Collider2D[] built = room.Root.GetComponentsInChildren<Collider2D>(true);
                foreach (ColliderData cd in cds)
                {
                    bool isBuilt = (cd.Role == ColliderRole.Terrain && !cd.Trigger) || cd.Role == ColliderRole.Spikes
                                   || cd.Role == ColliderRole.Damage;
                    if (!isBuilt)
                    {
                        // Only role "other" (FSM-driven terrain). Water / maggot water are regions, never solid:
                        // PlatformTrap turns UnbuiltSolids into terrain, which would be an invisible wall.
                        if (!cd.Trigger && cd.Role == ColliderRole.Other) c.UnbuiltSolids.Add(cd);
                        continue;
                    }
                    GameObject go = FindBuilt(built, cd);
                    if (go != null && !c.BuiltColliders.Contains(go)) { c.BuiltColliders.Add(go); c.BuiltData.Add(cd); }
                }
            }
            return c;
        }

        private static GameObject FindBuilt(Collider2D[] built, ColliderData cd)
        {
            Vector2 p0 = new Vector2(cd.Points[0][0], cd.Points[0][1]);
            foreach (Collider2D col in built)
            {
                if (col == null) continue;
                Vector2[] pts = null;
                PolygonCollider2D pc = col as PolygonCollider2D;
                if (pc != null) pts = pc.points;
                EdgeCollider2D ec = col as EdgeCollider2D;
                if (ec != null) pts = ec.points;
                if (pts == null || pts.Length != cd.Points.Count || pts.Length == 0) continue;
                Vector2 w = col.transform.TransformPoint(pts[0]);
                if (Vector2.Distance(w, p0) > 0.01f) continue;
                if (pts.Length > 1)
                {
                    Vector2 w1 = col.transform.TransformPoint(pts[pts.Length - 1]);
                    float[] q = cd.Points[cd.Points.Count - 1];
                    if (Vector2.Distance(w1, new Vector2(q[0], q[1])) > 0.01f) continue;
                }
                return col.gameObject;
            }
            return null;
        }
    }
}
