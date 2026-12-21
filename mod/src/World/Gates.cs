// Transition gates of Bilewater rooms and the "press UP" door used for door-type gates.
//
// Verified in Assembly-CSharp 1.5.78 IL:
// - TransitionPoint.OnTriggerEnter2D ignores doors (isADoor), needs other.layer == 9 and gm.gameState == PLAYING, and
//   OnTriggerStay2D calls it again while !activated. Side gates are entered by walking into the trigger.
// - HeroController.EnterScene: left gate -> hero at (gate.x + entryOffset.x, FindGroundPointY(x + 2, gate.y)), faces
//   right and runs right for 0.33 s; right gate mirrored; top gate -> placed at gate (+offset) and falls; bottom gate
//   -> pushed up; door -> FindGroundPoint(gate position), "Exit Door To Idle", no walking (alwaysEnterLeft/Right set the
//   facing). Unknown position (name without top/right/left/bot/door) has no branch: never create such a gate.
// - GameManager.EnterHero finds the arrival gate among ROOT objects by GameObject name.
using System;
using Bilewater.Core;
using Bilewater.Pack;
using GlobalEnums;
using UnityEngine;
using ReflectionHelper = Modding.ReflectionHelper;

namespace Bilewater.World
{
    public class BuiltGate
    {
        public GatePlan Plan;
        public GameObject Go;
        public TransitionPoint Point;
        public BoxCollider2D Trigger;     // side gates with a target
        public DoorInteract Door;         // door gates with a target
        public GameObject ArenaSeal;      // solid box while Arena.SealExits(true)
    }

    public static class Gates
    {
        public static BuiltGate Create(GatePlan gp, Transform sealParent)
        {
            GateData g = gp.Gate;
            BuiltGate bg = new BuiltGate { Plan = gp };
            // Root object of the (active) custom scene: EnterHero only searches root objects.
            GameObject go = new GameObject(gp.ObjectName);
            go.transform.position = new Vector3(g.X, g.Y, 0f);
            bg.Go = go;
            bool door = gp.Position == GatePos.Door;

            TransitionPoint tp = go.AddComponent<TransitionPoint>();
            tp.isADoor = door;
            tp.dontWalkOutOfDoor = false;
            tp.entryDelay = 0f;
            tp.entryOffset = new Vector2(GateNames.ArrivalOffsetX(gp.Position, g.W), GateNames.ArrivalOffsetY(gp.Position, g.H));
            tp.alwaysEnterRight = door && g.RespawnFacingRight;
            tp.alwaysEnterLeft = door && !g.RespawnFacingRight;
            tp.nonHazardGate = false;
            tp.sceneLoadVisualization = GameManager.SceneLoadVisualizations.Default;
            tp.respawnMarker = CreateRespawnMarker(go.transform, RespawnPoint(gp), g.RespawnFacingRight);
            bg.Point = tp;

            if (gp.Kind == GateKind.Sealed)
            {
                if (!door) CreateOuterSeal(gp, sealParent);
                return bg;
            }

            tp.SetTargetScene(gp.TargetScene);
            tp.entryPoint = gp.TargetEntry;
            // GameManager.IsUnloadAssetsRequired is false for scenes WorldInfo does not know, so runtime room textures
            // would never be freed; force Resources.UnloadUnusedAssets on every transition out of a Bilewater room.
            try { ReflectionHelper.SetField<TransitionPoint, bool>(tp, "alwaysUnloadUnusedAssets", true); }
            catch (Exception e) { Log.Warn("alwaysUnloadUnusedAssets: " + e.Message); }
            if (door)
            {
                DoorInteract di = go.AddComponent<DoorInteract>();
                di.TargetScene = gp.TargetScene;
                di.EntryPoint = gp.TargetEntry;
                di.HalfSize = new Vector2(Mathf.Max(1f, g.W * 0.5f), Mathf.Max(1.5f, g.H * 0.5f));
                bg.Door = di;
            }
            else
            {
                BoxCollider2D bc = go.AddComponent<BoxCollider2D>();
                bc.size = new Vector2(Mathf.Max(0.2f, g.W), Mathf.Max(0.2f, g.H));
                bc.isTrigger = true;
                bg.Trigger = bc;
            }
            return bg;
        }

        /// <summary>Bounds of the room being built (set by RoomBuilder before gates are created).</summary>
        public static Rect RoomBounds = new Rect(float.MinValue / 4f, float.MinValue / 4f, float.MaxValue / 2f, float.MaxValue / 2f);

        private static bool InRoom(float x, float y)
        {
            return x >= RoomBounds.xMin - 1f && x <= RoomBounds.xMax + 1f && y >= RoomBounds.yMin - 1f && y <= RoomBounds.yMax + 1f;
        }

        private static Vector2 RespawnPoint(GatePlan gp)
        {
            GateData g = gp.Gate;
            if ((g.RespawnX != 0f || g.RespawnY != 0f) && InRoom(g.RespawnX, g.RespawnY))
                return new Vector2(g.RespawnX, g.RespawnY);
            // A respawn marker outside the room (Shadow_22 top gates, first real extraction) would drop the hero
            // out of the world: fall back to a point just inside the gate.
            float inward = Mathf.Max(2f, g.W * 0.5f + 1.5f);
            switch (gp.Position)
            {
                case GatePos.Left: return new Vector2(g.X + inward, g.Y);
                case GatePos.Right: return new Vector2(g.X - inward, g.Y);
                case GatePos.Top: return new Vector2(g.X, g.Y - Mathf.Max(2f, g.H * 0.5f + 1f));
                case GatePos.Bottom: return new Vector2(g.X, g.Y + Mathf.Max(2f, g.H * 0.5f + 1f));
                default: return new Vector2(g.X, g.Y);
            }
        }

        public static HazardRespawnMarker CreateRespawnMarker(Transform parent, Vector2 pos, bool facingRight)
        {
            GameObject rm = new GameObject("Hazard Respawn Marker");
            rm.transform.SetParent(parent, false);
            rm.transform.position = new Vector3(pos.x, pos.y, 0f);
            HazardRespawnMarker hrm = rm.AddComponent<HazardRespawnMarker>();
            hrm.respawnFacingRight = facingRight;
            return hrm;
        }

        /// <summary>Solid wall just OUTSIDE a sealed gate, so the gate's own area (a possible arrival point) stays free
        /// and the hero cannot leave the room through the opening.</summary>
        private static void CreateOuterSeal(GatePlan gp, Transform parent)
        {
            GateData g = gp.Gate;
            float w = Mathf.Max(1f, g.W), h = Mathf.Max(1f, g.H);
            Rect r;
            switch (gp.Position)
            {
                case GatePos.Left: r = Rect.MinMaxRect(g.X - w * 0.5f - 3f, g.Y - h * 0.5f - 2f, g.X - w * 0.5f, g.Y + h * 0.5f + 2f); break;
                case GatePos.Right: r = Rect.MinMaxRect(g.X + w * 0.5f, g.Y - h * 0.5f - 2f, g.X + w * 0.5f + 3f, g.Y + h * 0.5f + 2f); break;
                case GatePos.Top: r = Rect.MinMaxRect(g.X - w * 0.5f - 2f, g.Y + h * 0.5f, g.X + w * 0.5f + 2f, g.Y + h * 0.5f + 3f); break;
                case GatePos.Bottom: r = Rect.MinMaxRect(g.X - w * 0.5f - 2f, g.Y - h * 0.5f - 3f, g.X + w * 0.5f + 2f, g.Y - h * 0.5f); break;
                default: return;
            }
            Hazards.CreateSolidBox("Sealed " + gp.ObjectName, r.center, r.size, parent);
        }

        /// <summary>Arena seal: solid box over the gate plus trigger/door disabled.</summary>
        public static void SetArenaSeal(BuiltGate bg, bool sealIt, Transform parent)
        {
            if (bg == null || bg.Go == null || bg.Plan.Kind == GateKind.Sealed) return;
            if (bg.Trigger != null) bg.Trigger.enabled = !sealIt;
            if (bg.Door != null) bg.Door.enabled = !sealIt;
            if (sealIt)
            {
                if (bg.ArenaSeal == null && bg.Door == null)
                {
                    GateData g = bg.Plan.Gate;
                    bg.ArenaSeal = Hazards.CreateSolidBox("Arena seal " + bg.Plan.ObjectName, new Vector2(g.X, g.Y),
                        new Vector2(Mathf.Max(1f, g.W) + 1f, Mathf.Max(1f, g.H) + 1f), parent);
                }
            }
            else if (bg.ArenaSeal != null)
            {
                UnityEngine.Object.Destroy(bg.ArenaSeal);
                bg.ArenaSeal = null;
            }
        }

        /// <summary>Starts a door transition the way TransitionPoint.OnTriggerEnter2D builds its SceneLoadInfo.</summary>
        public static void EnterDoor(string targetScene, string entryPoint)
        {
            GameManager gm = GameManager.instance;
            HeroController hero = HeroController.instance;
            if (gm == null || hero == null) return;
            // HeroController.LeaveScene(door) does not set transition_vel and FixedUpdate applies it while exiting;
            // clear the value left over from the last side-gate entry so the hero does not slide.
            try { ReflectionHelper.SetField<HeroController, Vector2>(hero, "transition_vel", Vector2.zero); }
            catch (Exception e) { Log.Warn("Could not reset transition_vel: " + e.Message); }
            Log.Info("Door -> " + targetScene + " / " + entryPoint);
            gm.BeginSceneTransition(new GameManager.SceneLoadInfo
            {
                SceneName = targetScene,
                EntryGateName = entryPoint,
                HeroLeaveDirection = GatePosition.door,
                EntryDelay = 0f,
                WaitForSceneTransitionCameraFade = true,
                PreventCameraFadeOut = false,
                Visualization = GameManager.SceneLoadVisualizations.Default,
                AlwaysUnloadUnusedAssets = true, // see Create: frees the textures of the room left behind
                forceWaitFetch = false,
                IsFirstLevelForPlayer = false
            });
        }
    }

    /// <summary>Door gate: press UP while standing in front of it. Polls the hero position (no physics trigger), so it
    /// cannot fire on arrival (the hero arrives standing in the door) unless UP is pressed again.</summary>
    public class DoorInteract : MonoBehaviour
    {
        public string TargetScene;
        public string EntryPoint;
        public Vector2 HalfSize = new Vector2(1f, 1.5f);
        /// <summary>Checked before entering; return false to refuse (e.g. Bilewater disabled).</summary>
        public Func<bool> CanEnter;
        private float enabledAt;
        private float usedAt = -100f;

        private void OnEnable() { enabledAt = Time.time; usedAt = -100f; }

        private void Update()
        {
            try
            {
                // usedAt: if the transition was refused (another load running) the door works again after 3 s.
                if (Time.time - usedAt < 3f || Time.time - enabledAt < 0.75f) return;
                GameManager gm = GameManager.instance;
                HeroController hero = HeroController.instance;
                if (gm == null || hero == null || InputHandler.Instance == null) return;
                if (gm.gameState != GameState.PLAYING || gm.IsInSceneTransition) return;
                // CanInteract (IL): CanInput, hero_state, not paused/dashing/backdashing/attacking/relinquished/hazard/
                // recoiling/transitioning, on ground - the checks vanilla interaction prompts use.
                if (hero.cState.dead || hero.cState.focusing || !hero.CanInteract()) return;
                Vector2 d = (Vector2)hero.transform.position - (Vector2)transform.position;
                if (Mathf.Abs(d.x) > HalfSize.x || Mathf.Abs(d.y) > HalfSize.y) return;
                if (!InputHandler.Instance.inputActions.up.WasPressed) return;
                if (CanEnter != null && !CanEnter()) return;
                usedAt = Time.time;
                Gates.EnterDoor(TargetScene, EntryPoint);
            }
            catch (Exception e)
            {
                usedAt = Time.time;
                Log.Error("DoorInteract", e);
            }
        }
    }
}
