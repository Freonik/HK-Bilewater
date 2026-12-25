// Builds one Bilewater room from its LevelData inside the freshly created scene (called from
// CustomSceneLoader during SceneLoad.ActivationComplete, i.e. before GameManager.EnterHero places the hero).
using System;
using System.Collections.Generic;
using System.IO;
using Bilewater.Actors;
using Bilewater.Core;
using Bilewater.Pack;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Bilewater.World
{
    public static class RoomBuilder
    {
        public class Room
        {
            public LevelData Level;
            public string HkScene;
            public List<EnemyBase> Enemies = new List<EnemyBase>();
            public Transform Root;
            public Scene Scene;
            public ScenePlan Plan;
            public Rect Bounds;
            public List<BuiltGate> Gates = new List<BuiltGate>();
            public List<Region> Maggot = new List<Region>();
            public List<Region> Water = new List<Region>();
            public List<Vector2> Springs = new List<Vector2>();
            /// <summary>Bounding boxes of spike/damage colliders (used to avoid hazard-respawn points next to them).</summary>
            public List<Rect> HazardBoxes = new List<Rect>();
            /// <summary>False once the scene was left; Current is then null.</summary>
            public bool Alive { get { return Root != null; } }
        }

        /// <summary>The room the hero is in, or null outside Bilewater.</summary>
        public static Room Current { get; private set; }

        /// <summary>Raised after a room is fully built (terrain, gates, sprites, normal enemies). The boss/gauntlet code
        /// hooks in here. Handlers are isolated: an exception in one is logged and does not stop the others.</summary>
        public static event Action<Room> RoomBuilt;

        internal static void ClearCurrent() { Current = null; }

        internal static void Build(CustomSceneLoader.Info info, Scene scene)
        {
            LevelData lvl = info.Plan.Level;
            float t0 = Time.realtimeSinceStartup;
            // Room art is per level folder (no reuse between rooms). Drop the previous room's cache entries so that
            // Resources.UnloadUnusedAssets (forced on every Bilewater transition, see Gates) can free their textures;
            // otherwise every room visited in a session stays in memory (unknown scenes never trigger an unload).
            try { SpriteLoader.ClearCache(); } catch (Exception e) { Log.Warn("SpriteLoader.ClearCache: " + e.Message); }
            Room room = new Room
            {
                Level = lvl,
                HkScene = info.Name,
                Scene = scene,
                Plan = info.Plan,
                Bounds = new Rect(0f, 0f, info.Width, info.Height)
            };
            GameObject root = new GameObject("Bilewater Room " + lvl.Name);
            room.Root = root.transform;
            Current = room;
            // Map: the room is visited as soon as it is built (also when the hero dies in it right away).
            try { BilewaterMod.LS.MarkVisited(info.Name); } catch (Exception e) { Log.Warn("visitedRooms: " + e.Message); }

            GameObject sprites = Child(root, "Sprites");
            GameObject geometry = Child(root, "Geometry");

            int nSprites = 0;
            try { nSprites = BuildSprites(lvl, sprites.transform); }
            catch (Exception e) { Log.Error("Sprites of " + lvl.Name, e); }

            int nCols = 0;
            try { nCols = BuildColliders(room, geometry.transform); }
            catch (Exception e) { Log.Error("Colliders of " + lvl.Name, e); }

            Gates.RoomBounds = room.Bounds;
            // Gates last among the geometry: they must be root objects of the scene.
            foreach (GatePlan gp in info.Plan.Gates)
            {
                try { room.Gates.Add(Gates.Create(gp, geometry.transform)); }
                catch (Exception e) { Log.Error("Gate " + gp.ObjectName + " in " + lvl.Name, e); }
            }

            try { BuildWaterFloors(room, geometry.transform); }
            catch (Exception e) { Log.Error("Water floors of " + lvl.Name, e); }

            try { BuildKillPlane(room, geometry.transform); }
            catch (Exception e) { Log.Error("Kill plane of " + lvl.Name, e); }

            try { FindSprings(room); }
            catch (Exception e) { Log.Error("Springs of " + lvl.Name, e); }

            EnemyBase.HpScale = BilewaterMod.GS.EnemyHpScale > 0f ? BilewaterMod.GS.EnemyHpScale : 1f;
            int parkedSkipped = 0, parkedMoved = 0, poolIndex = 0;
            foreach (EnemySpawn src in lvl.Enemies)
            {
                if (src == null || src.Wave >= 0) continue; // wave >= 0: gauntlet, spawned by the boss code
                if (IsBossEntry(lvl, src)) continue;      // the boss is spawned by the boss code
                EnemySpawn es = src;
                if (!InsideRoom(room.Bounds, es.X, es.Y, 1f))
                {
                    // Silksong parks pooled enemies outside the room (first real extraction: pollywogs at (-50,10),
                    // squits/stilkins at x < 0); its spawners move them in at run time. Pollywogs go into the
                    // room's water, anything else parked is skipped instead of falling out of the world.
                    es = IsPollywog(es.Type) ? PlaceInWater(room, es, poolIndex++) : null;
                    if (es == null) { parkedSkipped++; continue; }
                    parkedMoved++;
                }
                EnemyBase e = EnemyRegistry.Spawn(es); // logs and returns null on failure
                if (e != null) room.Enemies.Add(e);
            }
            if (parkedSkipped + parkedMoved > 0)
                Log.Info(lvl.Name + ": " + parkedSkipped + " enemies parked outside the room skipped, " + parkedMoved
                         + " pooled pollywogs placed in water.");

            Log.Info("Built " + info.Name + ": " + nSprites + " sprites, " + nCols + " colliders, " + room.Gates.Count + " gates, "
                     + room.Enemies.Count + " enemies, " + room.Springs.Count + " springs in "
                     + ((Time.realtimeSinceStartup - t0) * 1000f).ToString("0") + " ms.");

            if (RoomBuilt != null)
            {
                foreach (Delegate d in RoomBuilt.GetInvocationList())
                {
                    try { ((Action<Room>)d)(room); }
                    catch (Exception e) { Log.Error("RoomBuilt handler " + d.Method.DeclaringType + "." + d.Method.Name, e); }
                }
            }
        }

        private static bool InsideRoom(Rect r, float x, float y, float margin)
        {
            return !float.IsNaN(x) && !float.IsNaN(y) && x >= r.xMin - margin && x <= r.xMax + margin
                   && y >= r.yMin - margin && y <= r.yMax + margin;
        }

        private static bool IsPollywog(string type)
        {
            return type != null && type.IndexOf("Pollywog", StringComparison.OrdinalIgnoreCase) >= 0
                   && type.IndexOf("Spawner", StringComparison.OrdinalIgnoreCase) < 0;
        }

        /// <summary>Copy of the spawn placed just under the surface of the room's (maggot) water, spread across the pools;
        /// null when the room has no water.</summary>
        private static EnemySpawn PlaceInWater(Room room, EnemySpawn es, int index)
        {
            List<Region> pools = new List<Region>();
            foreach (Region r in room.Maggot) if (r != null && r.Box != null) pools.Add(r);
            foreach (Region r in room.Water) if (r != null && r.Box != null) pools.Add(r);
            if (pools.Count == 0) return null;
            Region p = pools[index % pools.Count];
            int round = index / pools.Count;
            float frac = 0.2f + 0.6f * ((round * 0.618034f) % 1f);
            float x = p.Box[0] + (p.Box[2] - p.Box[0]) * frac;
            float y = Mathf.Max(p.Box[1], p.Box[3] - 0.6f);
            return new EnemySpawn { Type = es.Type, Path = (es.Path ?? es.Type) + "#pool" + index, X = x, Y = y,
                                    FacingRight = (index % 2) == 0, Wave = -1 };
        }

        private static bool IsBossEntry(LevelData lvl, EnemySpawn es)
        {
            EnemySpawn b = lvl.Boss;
            if (b == null) return false;
            if (!string.IsNullOrEmpty(b.Path) && b.Path == es.Path) return true;
            return !string.IsNullOrEmpty(b.Type) && EnemyRegistry.StripSuffix(b.Type) == EnemyRegistry.StripSuffix(es.Type);
        }

        private static GameObject Child(GameObject parent, string name)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent.transform, false);
            return go;
        }

        private static int BuildSprites(LevelData lvl, Transform parent)
        {
            string dir;
            if (!BilewaterMod.Pack.LevelDirs.TryGetValue(lvl.Name, out dir)) return 0;
            bool useLayers = BilewaterMod.GS.UseSortingLayers;
            int n = 0, failed = 0;
            foreach (SpriteData s in lvl.Sprites)
            {
                Sprite sp = SpriteLoader.Load(Path.Combine(dir, s.Png), s.Ppu, new Vector2(s.PivotX, s.PivotY)); // cached
                if (sp == null) { failed++; continue; }
                GameObject go = new GameObject(s.Png);
                Transform t = go.transform;
                t.SetParent(parent, false);
                t.localPosition = new Vector3(s.X, s.Y, s.Z);
                if (s.Rot != 0f) t.localRotation = Quaternion.Euler(0f, 0f, s.Rot);
                t.localScale = new Vector3(s.Sx, s.Sy, 1f);
                SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = sp;
                sr.flipX = s.FlipX;
                sr.flipY = s.FlipY;
                if (s.Color != null && s.Color.Length >= 3)
                    sr.color = new Color(s.Color[0], s.Color[1], s.Color[2], s.Color.Length >= 4 ? s.Color[3] : 1f);
                if (useLayers && !string.IsNullOrEmpty(s.SortingLayer))
                {
                    int id = SortingLayer.NameToID(s.SortingLayer);
                    if (id != 0 && SortingLayer.IsValid(id)) sr.sortingLayerID = id;
                }
                sr.sortingOrder = s.Order;
                n++;
            }
            if (failed > 0) Log.Warn(lvl.Name + ": " + failed + " sprites could not be loaded.");
            return n;
        }

        private static int BuildColliders(Room room, Transform parent)
        {
            LevelData lvl = room.Level;
            int n = 0;
            foreach (ColliderData cd in lvl.Colliders)
            {
                try
                {
                    switch (cd.Role)
                    {
                        case ColliderRole.Terrain:
                            if (cd.Trigger) continue; // a trigger on the terrain layer is not solid ground
                            Hazards.CreateTerrain(cd, parent);
                            break;
                        case ColliderRole.Spikes:
                            Hazards.CreateDamage(cd, 2, parent);
                            AddHazardBox(room, cd);
                            break;
                        case ColliderRole.Damage:
                            Hazards.CreateDamage(cd, 1, parent);
                            AddHazardBox(room, cd);
                            break;
                        case ColliderRole.MaggotWater:
                            { Region r = Region.From(cd); if (r != null) room.Maggot.Add(r); }
                            break;
                        case ColliderRole.Water:
                            { Region r = Region.From(cd); if (r != null) room.Water.Add(r); }
                            break;
                        case ColliderRole.CameraLock:
                            Hazards.CreateCameraArea(cd, room.Bounds.width, room.Bounds.height, parent);
                            break;
                        default:
                            continue;
                    }
                    n++;
                }
                catch (Exception e) { Log.Error(lvl.Name + ": collider " + cd.Path, e); }
            }
            return n;
        }

        /// <summary>How deep the Knight sinks into Bilewater water before standing on the wading floor (he cannot swim;
        /// the first real test fell straight through the pools). TUNE.</summary>
        public const float WadeDepth = 1.4f;

        private static void BuildWaterFloors(Room room, Transform parent)
        {
            WaterFloors.Clear();
            List<Region> pools = new List<Region>(room.Maggot);
            pools.AddRange(room.Water);
            int n = 0;
            foreach (Region r in pools)
            {
                if (r == null || r.Box == null) continue;
                float w = r.Box[2] - r.Box[0], depth = r.Box[3] - r.Box[1];
                if (w < 0.5f || depth < 0.3f) continue;
                // shallow pool: floor at its bottom; deep pool: floor WadeDepth under the surface
                float top = depth <= WadeDepth + 0.2f ? r.Box[1] : r.Box[3] - WadeDepth;
                GameObject go = Hazards.CreateSolidBox("BW Water Floor", new Vector2((r.Box[0] + r.Box[2]) * 0.5f, top - 0.25f),
                                                       new Vector2(w, 0.5f), parent);
                WaterFloors.Add(go.GetComponent<Collider2D>());
                n++;
            }
            if (n > 0) Log.Info(room.Level.Name + ": " + n + " wading floors under water.");
        }

        /// <summary>Pit below the room: anything that still falls out of the world is a hazard respawn (hazardType 5),
        /// never an endless fall. Bottom gates sit at y ~ 0, the pit starts 2 units lower.</summary>
        private static void BuildKillPlane(Room room, Transform parent)
        {
            Rect b = room.Bounds;
            GameObject go = new GameObject("BW Kill Plane");
            go.layer = Hazards.EnemiesLayer; // the layer pack hazards use, which the HeroBox reacts to
            go.transform.SetParent(parent, false);
            go.transform.position = new Vector3(b.center.x, b.yMin - 5f, 0f);
            BoxCollider2D bc = go.AddComponent<BoxCollider2D>();
            bc.isTrigger = true;
            bc.size = new Vector2(b.width + 40f, 6f);
            DamageHero dh = go.AddComponent<DamageHero>();
            dh.damageDealt = 1;
            dh.hazardType = 5;
            dh.shadowDashHazard = false;
        }

        private static void AddHazardBox(Room room, ColliderData cd)
        {
            float[] b = Geometry.Bounds(cd.Points);
            if (b != null) room.HazardBoxes.Add(Rect.MinMaxRect(b[0], b[1], b[2], b[3]));
        }

        /// <summary>Benches become springs. The pack has no bench entry, so they are recognised by the hierarchy path
        /// of sprites/colliders ("RestBench", but not the collapsing "Fake Bench" of Shadow_15).</summary>
        private static void FindSprings(Room room)
        {
            foreach (float[] p in Benches.FindSprings(room.Level)) room.Springs.Add(new Vector2(p[0], p[1]));
        }
    }
}
