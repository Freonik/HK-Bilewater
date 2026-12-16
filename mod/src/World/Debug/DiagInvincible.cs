// F9: hero invincibility, only inside a built Bilewater room.
//
// How (verified in Assembly-CSharp 1.5.78 IL):
// - HeroController.CanTakeDamage() returns false when playerData.GetBool("isInvincible") is true, and TakeDamage then
//   skips every damage branch (IL_003c -> IL_049a; IL_04c0 re-checks "isInvincible"). Spikes (hazardType 2) are also
//   ignored, so no hazard respawn happens either.
// - PlayerData.GetBool(name) is just `return ModHooks.GetPlayerBool(name, this)` (API v77), so the value can be
//   answered by ModHooks.GetPlayerBoolHook WITHOUT writing PlayerData.isInvincible. Nothing reaches the save file:
//   quitting, dying or a crash cannot leave a save permanently invincible.
// The handler is subscribed only while invincibility is on and also re-checks the conditions on every call.
// Not covered: Bilewater's own grabs (Groal's swallow) and maggot SOUL drain do not go through TakeDamage.
using System;
using Bilewater.Core;
using Modding;

namespace Bilewater.World.Diag
{
    internal static class DiagInvincible
    {
        public static bool On { get; private set; }
        private static Modding.Delegates.GetBoolProxy handler;

        /// <summary>The hero is in a built Bilewater room.</summary>
        public static bool InBwRoom()
        {
            GameManager gm = GameManager.instance;
            RoomBuilder.Room r = RoomBuilder.Current;
            return gm != null && r != null && r.Alive && SceneNames.IsBw(gm.sceneName) && gm.sceneName == r.HkScene;
        }

        /// <summary>Returns the message to show.</summary>
        public static string Toggle()
        {
            if (On) { Off("toggled off"); return "Invincibility OFF"; }
            if (!InBwRoom()) return "Invincibility is only available inside a Bilewater room";
            if (handler == null) handler = OnGetBool;
            ModHooks.GetPlayerBoolHook -= handler;
            ModHooks.GetPlayerBoolHook += handler;
            On = true;
            Log.Info("Debug: hero invincibility ON in " + GameManager.instance.sceneName);
            return "Invincibility ON (auto-off when leaving Bilewater)";
        }

        public static void Off(string why)
        {
            if (handler != null) ModHooks.GetPlayerBoolHook -= handler;
            if (On) Log.Info("Debug: hero invincibility OFF (" + why + ")");
            On = false;
        }

        /// <summary>Called every frame by the host (and when the host is disabled). Returns true if it just switched itself off.</summary>
        public static bool Upkeep()
        {
            if (!On) return false;
            // gm.sceneName stays a BW_ name through BW -> BW transitions (RoomBuilder.Current can be null for a few
            // frames there); it changes to a vanilla name when Bilewater is left (exit, death respawn, quit to menu).
            GameManager gm = GameManager.instance;
            if (gm == null || !SceneNames.IsBw(gm.sceneName)) { Off("left Bilewater"); return true; }
            return false;
        }

        private static bool OnGetBool(string name, bool orig)
        {
            try
            {
                if (On && name == "isInvincible" && DebugTools.Active && InBwRoom()) return true;
            }
            catch (Exception e) { DiagLog.Error("invincibility hook", e); }
            return orig;
        }
    }
}
