// F7: warp menu. Lists every Bilewater room of the world plan (and the exit to the Waterways door) and starts the
// same door-style transition the mod itself uses for door gates and the Waterways door: Gates.EnterDoor ->
// GameManager.BeginSceneTransition(SceneLoadInfo) -> SceneLoad, which the CustomSceneLoader IL patch handles for
// BW_ scenes. GameManager.LoadScene is never called (it would freeze on a custom scene, see CustomSceneLoader.Guard).
//
// The arrival point is a gate object of the target room (GameManager.EnterHero searches root objects by name; every
// pack gate, sealed ones included, is such a root object with a TransitionPoint). Choice: the plan's entry gate for the
// entry room, else an internal side gate, internal door, internal top gate, then any non-bottom gate, then anything.
//
// Allowed only from a Bilewater room, or from the Waterways scene once the door was placed this session (otherwise a
// death after warping could not move the shade next to the door, see WorldEvents.FixShade).
using System;
using System.Collections.Generic;
using Bilewater.Core;
using GlobalEnums;
using Modding;
using UnityEngine;

namespace Bilewater.World.Diag
{
    internal static class DiagWarp
    {
        public class Entry
        {
            public string Scene;
            public string Gate;
            public string Label;
        }

        public static bool Open { get; private set; }
        public static int Selected;
        public static Vector2 Scroll;
        private static List<Entry> entries;
        private static Action cursorHandler;

        public static List<Entry> Entries
        {
            get
            {
                if (entries == null) entries = Build();
                return entries;
            }
        }

        public static void SetOpen(bool open)
        {
            if (open == Open) return;
            Open = open;
            if (cursorHandler == null) cursorHandler = ShowCursor;
            // ModHooks.OnCursor (called from InputHandler.OnGUI in gameplay) hides the cursor unless paused; with a
            // CursorHook subscriber it runs the hook instead. Subscribed only while the menu is open.
            ModHooks.CursorHook -= cursorHandler;
            if (open)
            {
                ModHooks.CursorHook += cursorHandler;
                string cur = GameManager.instance != null ? GameManager.instance.sceneName : null;
                List<Entry> list = Entries;
                for (int i = 0; i < list.Count; i++) if (list[i].Scene == cur) { Selected = i; break; }
            }
        }

        private static void ShowCursor()
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        public static void Move(int delta)
        {
            int n = Entries.Count;
            if (n == 0) return;
            Selected = ((Selected + delta) % n + n) % n;
        }

        private static List<Entry> Build()
        {
            List<Entry> list = new List<Entry>();
            WorldPlan plan = BilewaterMod.Plan;
            if (plan == null) return list;
            foreach (ScenePlan sp in plan.Scenes)
            {
                if (sp == null || !CustomSceneLoader.IsCustom(sp.HkScene)) continue;
                string gate = sp.HkScene == plan.EntryHkScene ? plan.EntryGateObject : PickGate(sp);
                if (gate == null) continue;
                list.Add(new Entry
                {
                    Scene = sp.HkScene,
                    Gate = gate,
                    Label = sp.HkScene + "   @ " + gate + (sp.HkScene == plan.EntryHkScene ? "   (entry room)" : "")
                            + (sp.Level != null && sp.Level.Boss != null ? "   [boss]" : "")
                });
            }
            list.Add(new Entry
            {
                Scene = BilewaterMod.GS.WaterwaysScene,
                Gate = WaterwaysEntrance.DoorName,
                Label = "EXIT: " + BilewaterMod.GS.WaterwaysScene + "   @ " + WaterwaysEntrance.DoorName
            });
            return list;
        }

        private static string PickGate(ScenePlan sp)
        {
            GatePlan best = null;
            int bestRank = int.MaxValue;
            foreach (GatePlan g in sp.Gates)
            {
                if (g == null || string.IsNullOrEmpty(g.ObjectName)) continue;
                int r = Rank(g);
                if (r < bestRank) { best = g; bestRank = r; }
            }
            return best != null ? best.ObjectName : null;
        }

        private static int Rank(GatePlan g)
        {
            bool side = g.Position == GatePos.Left || g.Position == GatePos.Right;
            if (g.Kind == GateKind.Internal)
            {
                if (side) return 0;
                if (g.Position == GatePos.Door) return 1;
                if (g.Position == GatePos.Top) return 2;
            }
            if (side) return 3;
            if (g.Position == GatePos.Door || g.Position == GatePos.Top) return 4;
            if (g.Position == GatePos.Bottom) return 5;
            return 6;
        }

        /// <summary>Null when a warp may start now, else the reason.</summary>
        public static string Refusal(Entry e)
        {
            GameManager gm = GameManager.instance;
            HeroController hero = HeroController.instance;
            if (e == null) return "nothing selected";
            if (gm == null || hero == null) return "no game running";
            if (!CustomSceneLoader.Ready || !WaterwaysEntrance.Enabled) return "the Bilewater loader is not ready";
            bool inBw = DiagInvincible.InBwRoom();
            bool inWw = gm.sceneName == BilewaterMod.GS.WaterwaysScene && WaterwaysEntrance.KnownFloorPoint.HasValue;
            if (!inBw && !inWw) return "only from a Bilewater room or from " + BilewaterMod.GS.WaterwaysScene + " after the door was placed";
            if (gm.gameState != GameState.PLAYING) return "game state is " + gm.gameState;
            if (gm.IsInSceneTransition || hero.cState.transitioning) return "a transition is running";
            if (gm.isPaused) return "the game is paused";
            if (hero.cState.dead || hero.cState.hazardDeath || hero.cState.hazardRespawning) return "the hero is dead or respawning";
            if (hero.controlReqlinquished) return "the hero has no control (cutscene, grab, map...)";
            if (SceneNames.IsBw(e.Scene))
            {
                if (!CustomSceneLoader.IsCustom(e.Scene)) return e.Scene + " is not registered";
            }
            else if (!WaterwaysEntrance.KnownFloorPoint.HasValue)
                return "the Waterways door position is not known yet (enter Bilewater through the door first)";
            return null;
        }

        /// <summary>Returns the message to show.</summary>
        public static string Warp(Entry e)
        {
            string why = Refusal(e);
            if (why != null) return "Warp refused: " + why;
            SetOpen(false);
            Log.Info("Debug warp: " + (GameManager.instance != null ? GameManager.instance.sceneName : "?") + " -> " + e.Scene + " / " + e.Gate);
            Gates.EnterDoor(e.Scene, e.Gate);
            return "Warp -> " + e.Scene + " / " + e.Gate;
        }
    }
}
