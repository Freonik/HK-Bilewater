// The Bilewater door in Royal Waterways (GlobalSettings.WaterwaysScene, default Waterways_01).
//
// Created in On.GameManager.EnterHero BEFORE orig (as Satchel CustomScene does): EnterHero then finds it by name among
// the root objects when the hero comes back from Bilewater (entryGateName == DoorName). It is a door gate:
// - entering Bilewater: stand in front of it and press UP (DoorInteract), so walking through Waterways never
//   triggers it by accident and no vanilla path is blocked;
// - returning: HeroController.EnterScene door branch puts the hero at FindGroundPoint(door position) (raycast down
//   on terrain) and plays "Exit Door To Idle"; nothing re-triggers because the door needs UP.
// The name contains "door" and none of "top/right/left/bot", so TransitionPoint.GetGatePosition() returns door.
using System;
using System.Collections.Generic;
using Bilewater.Core;
using UnityEngine;
using UnityEngine.SceneManagement;
using USceneManager = UnityEngine.SceneManagement.SceneManager;

namespace Bilewater.World
{
    public static class WaterwaysEntrance
    {
        public const string DoorName = "door_bilewater";
        private const int TerrainMask = 1 << 8;
        /// <summary>Door centre height above the floor.</summary>
        private const float DoorLift = 1.4f;

        /// <summary>Set by the core when the pack and loader are ready.</summary>
        public static bool Enabled;
        public static string TargetScene;   // BW_<entry scene>
        public static string TargetEntry;   // entry gate object in it

        /// <summary>Floor point of the door in the Waterways scene (known once the scene was visited this session).</summary>
        public static Vector2? KnownFloorPoint { get; private set; }
        public static Vector2? KnownDoorCentre
        {
            get { return KnownFloorPoint.HasValue ? (Vector2?)(KnownFloorPoint.Value + new Vector2(0f, DoorLift)) : null; }
        }

        private static Sprite doorSprite;

        /// <summary>Called from the EnterHero hook (before orig).</summary>
        public static void TryCreate(GameManager gm)
        {
            if (!Enabled || gm == null) return;
            string sceneName = BilewaterMod.GS.WaterwaysScene;
            if (string.IsNullOrEmpty(sceneName) || gm.sceneName != sceneName) return;
            Scene scene = USceneManager.GetSceneByName(sceneName);
            if (!scene.IsValid() || !scene.isLoaded) { Log.Warn(sceneName + " is not loaded, no Bilewater door."); return; }
            foreach (GameObject r in scene.GetRootGameObjects())
                if (r != null && r.name == DoorName) return; // already there

            Vector2 floor;
            string how;
            bool found = FindFloorPoint(scene, out floor, out how);
            if (!found && KnownFloorPoint.HasValue)
            {
                // The hero may be coming back from Bilewater (entry gate = DoorName): without the door EnterHero finds
                // no gate and the hero is never placed (soft lock). Reuse the point found on the way in.
                floor = KnownFloorPoint.Value;
                how = "previous position (" + how + ")";
                found = true;
            }
            if (!found)
            {
                Log.Error("No place found for the Bilewater door in " + sceneName + " (" + how + "). Set WaterwaysDoorX/Y in "
                          + "Bilewater.GlobalSettings.json. The entrance is missing for now.");
                return;
            }
            KnownFloorPoint = floor;
            Create(scene, floor);
            Log.Info("Bilewater door in " + sceneName + " at floor point (" + floor.x.ToString("0.00") + ", " + floor.y.ToString("0.00")
                     + ") [" + how + "] -> " + TargetScene + " / " + TargetEntry);
        }

        private static void Create(Scene scene, Vector2 floor)
        {
            GameObject go = new GameObject(DoorName);
            go.transform.position = new Vector3(floor.x, floor.y + DoorLift, 0f);
            TransitionPoint tp = go.AddComponent<TransitionPoint>();
            tp.isADoor = true;
            tp.dontWalkOutOfDoor = false;
            tp.alwaysEnterRight = true;
            tp.alwaysEnterLeft = false;
            tp.entryOffset = Vector2.zero;
            tp.nonHazardGate = false;
            tp.sceneLoadVisualization = GameManager.SceneLoadVisualizations.Default;
            tp.SetTargetScene(TargetScene);
            tp.entryPoint = TargetEntry;
            tp.respawnMarker = Gates.CreateRespawnMarker(go.transform, new Vector2(floor.x, floor.y + 0.5f), true);

            DoorInteract di = go.AddComponent<DoorInteract>();
            di.TargetScene = TargetScene;
            di.EntryPoint = TargetEntry;
            di.HalfSize = new Vector2(1.2f, 2.2f);
            di.CanEnter = () => Enabled && CustomSceneLoader.Ready && CustomSceneLoader.IsCustom(TargetScene);

            GameObject vis = new GameObject("Bilewater Door Visual");
            vis.transform.SetParent(go.transform, false);
            vis.transform.localPosition = new Vector3(0f, 0.2f, 0.05f); // slightly behind the hero (z ~ 0.004)
            SpriteRenderer sr = vis.AddComponent<SpriteRenderer>();
            sr.sprite = DoorSprite();
            sr.sortingOrder = -1;

            if (go.scene != scene) USceneManager.MoveGameObjectToScene(go, scene);
        }

        /// <summary>A dark arch with a green rim, generated once (no asset needed).</summary>
        private static Sprite DoorSprite()
        {
            if (doorSprite != null) return doorSprite;
            const int w = 48, h = 72;
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            Color[] px = new Color[w * h];
            float cx = (w - 1) * 0.5f, r = w * 0.5f, archBase = h - r;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float dx = x - cx, dy = y - archBase;
                    float d = y < archBase ? Mathf.Abs(dx) : Mathf.Sqrt(dx * dx + dy * dy);
                    Color c;
                    if (d > r) c = new Color(0f, 0f, 0f, 0f);
                    else if (d > r - 3f) c = new Color(0.35f, 0.5f, 0.25f, 0.9f);
                    else c = new Color(0.03f, 0.06f, 0.03f, 0.92f);
                    px[y * w + x] = c;
                }
            tex.SetPixels(px);
            tex.Apply(false, true);
            tex.filterMode = FilterMode.Bilinear;
            tex.hideFlags = HideFlags.DontUnloadUnusedAsset;
            doorSprite = Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 24f); // 2 x 3 units
            doorSprite.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return doorSprite;
        }

        // ------------------------------------------------------------------------------------------------
        // Position
        // ------------------------------------------------------------------------------------------------

        /// <summary>First solid (non-trigger) terrain hit along the ray, ignoring a collider the ray starts in.</summary>
        private static bool FirstSolid(Vector2 from, Vector2 dir, float dist, out RaycastHit2D best)
        {
            best = new RaycastHit2D();
            bool found = false;
            foreach (RaycastHit2D h in Physics2D.RaycastAll(from, dir, dist, TerrainMask))
            {
                if (h.collider == null || h.collider.isTrigger || h.distance <= 0.001f) continue;
                if (!found || h.distance < best.distance) { best = h; found = true; }
            }
            return found;
        }

        private static bool Ground(Vector2 from, float dist, out RaycastHit2D hit)
        {
            return FirstSolid(from, Vector2.down, dist, out hit);
        }

        private static bool InsideTerrain(Vector2 p)
        {
            Collider2D c = Physics2D.OverlapPoint(p, TerrainMask);
            return c != null && !c.isTrigger;
        }

        private static bool FindFloorPoint(Scene scene, out Vector2 floor, out string how)
        {
            floor = Vector2.zero;
            Physics2D.SyncTransforms();
            GlobalSettings gs = BilewaterMod.GS;
            if (!float.IsNaN(gs.WaterwaysDoorX) && !float.IsNaN(gs.WaterwaysDoorY))
            {
                Vector2 p = new Vector2(gs.WaterwaysDoorX, gs.WaterwaysDoorY);
                RaycastHit2D hit;
                // Snap the configured point to the floor right below it, if there is one within 6 units.
                floor = Ground(p + new Vector2(0f, 1f), 7f, out hit) ? hit.point : p;
                how = "settings";
                return true;
            }

            // Anchors: the vanilla gates of the scene. Top gates first (the floor below a drop-in point is reachable),
            // then side gates, then doors; bottom gates are pits.
            List<TransitionPoint> anchors = new List<TransitionPoint>();
            foreach (TransitionPoint tp in UnityEngine.Object.FindObjectsOfType<TransitionPoint>())
                if (tp != null && tp.gameObject.scene == scene && tp.gameObject.name != DoorName) anchors.Add(tp);
            if (anchors.Count == 0) { how = "the scene has no TransitionPoint"; return false; }
            anchors.Sort((a, b) => Rank(a).CompareTo(Rank(b)));

            List<Vector2> gatePositions = new List<Vector2>();
            foreach (TransitionPoint tp in anchors) gatePositions.Add(tp.transform.position);

            Vector2 fallback = Vector2.zero;
            string fallbackHow = null;
            foreach (TransitionPoint tp in anchors)
            {
                GatePos gp = GateNames.FromName(tp.gameObject.name, tp.isADoor);
                if (gp == GatePos.Bottom || gp == GatePos.Unknown) continue;
                Vector2 a = tp.transform.position;
                Vector2 probe;
                if (gp == GatePos.Left) probe = a + new Vector2(3f, 0f);
                else if (gp == GatePos.Right) probe = a - new Vector2(3f, 0f);
                else if (gp == GatePos.Top) probe = a - new Vector2(0f, 2f);
                else probe = a + new Vector2(0f, 0.5f);
                RaycastHit2D hit;
                if (!Ground(probe, gp == GatePos.Top ? 80f : 12f, out hit)) continue;
                Vector2 f = hit.point;
                if (fallbackHow == null && !InsideTerrain(f + new Vector2(0f, 0.5f))) { fallback = f; fallbackHow = "floor below gate " + tp.gameObject.name; }

                float[] offsets = gp == GatePos.Left ? new float[] { 7f, 10f, 5f, 13f }
                                : gp == GatePos.Right ? new float[] { -7f, -10f, -5f, -13f }
                                : new float[] { 7f, -7f, 10f, -10f, 5f, -5f, 13f, -13f };
                foreach (float dx in offsets)
                {
                    Vector2 c;
                    if (TryCandidate(f, dx, gatePositions, out c))
                    {
                        floor = c;
                        how = "auto: " + dx.ToString("+0;-0") + " from gate " + tp.gameObject.name;
                        return true;
                    }
                }
            }
            if (fallbackHow != null) { floor = fallback; how = "auto fallback: " + fallbackHow; return true; }
            how = "no floor found below any gate";
            return false;
        }

        /// <summary>Spikes, acid and other hazards (DamageHero component or "damages_hero" FSM) near the spot.</summary>
        private static bool Dangerous(Vector2 centre, Vector2 size)
        {
            foreach (Collider2D col in Physics2D.OverlapBoxAll(centre, size, 0f))
            {
                if (col == null) continue;
                GameObject go = col.gameObject;
                if (go.GetComponent<DamageHero>() != null || FSMUtility.ContainsFSM(go, "damages_hero")) return true;
            }
            return false;
        }

        private static int Rank(TransitionPoint tp)
        {
            GatePos p = GateNames.FromName(tp.gameObject.name, tp.isADoor);
            switch (p)
            {
                case GatePos.Top: return 0;
                case GatePos.Left:
                case GatePos.Right: return 1;
                case GatePos.Door: return 2;
                default: return 3;
            }
        }

        /// <summary>A floor point dx away from <paramref name="f"/> that is reachable on foot: no wall in between,
        /// floor within 1 unit of the same height, 3.5 units of headroom, not inside terrain, 5 units from any gate.</summary>
        private static bool TryCandidate(Vector2 f, float dx, List<Vector2> gates, out Vector2 result)
        {
            result = Vector2.zero;
            Vector2 eye = f + new Vector2(0f, 1f);
            RaycastHit2D hit;
            if (FirstSolid(eye, new Vector2(Mathf.Sign(dx), 0f), Mathf.Abs(dx), out hit)) return false;
            if (!Ground(new Vector2(f.x + dx, f.y + 1.5f), 2.5f, out hit)) return false;
            Vector2 c = hit.point;
            if (Mathf.Abs(c.y - f.y) > 1f) return false;
            if (InsideTerrain(c + new Vector2(0f, 0.5f)) || InsideTerrain(c + new Vector2(0f, 2.5f))) return false;
            if (FirstSolid(c + new Vector2(0f, 0.1f), Vector2.up, 3.5f, out hit)) return false;
            foreach (Vector2 g in gates) if (Vector2.Distance(g, c) < 5f) return false;
            if (Dangerous(c + new Vector2(0f, 1.2f), new Vector2(3f, 2.6f))) return false;
            result = c;
            return true;
        }
    }
}
