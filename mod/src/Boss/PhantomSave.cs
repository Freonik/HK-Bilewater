// Phantom progress per save (agent PHANTOM). Findings (Modding API v77 source /home/claude/ext/hkapi-v77, verified with Inspect.exe):
//   * PlayerData.SetBool/GetBool are patched to ModHooks.SetPlayerBool/GetPlayerBool. Those call
//     SetBoolInternal -> ReflectionHelper.SetFieldSafe (returns silently when the field does not exist) and
//     GetBoolInternal -> ReflectionHelper.GetField<PlayerData,bool,bool?>(..) ?? false (null for a missing field).
//     So an unknown name neither throws nor logs: SetBool is DROPPED and GetBool returns false. The value is never
//     written to the HK save file.
//   * Set/GetPlayerBoolHook only intercept values; they store nothing. The API's way to persist mod data per save is
//     ILocalSettings<T> (Bilewater's SaveData, written to user{slot}.modded.json). Hooks are the way to EXPOSE such a
//     value under a PlayerData bool name (for FSMs, other mods, debug tools).
// Implementation:
//   * Storage: SaveData.phantomDefeated / SaveData.phantomRewardTaken (core contract, ILocalSettings), read and written
//     directly. Saves made by earlier builds stored a marker string in SaveData.killedEnemies instead; a marker still
//     counts as "true" and is migrated into the field on first read. Clearing a value also removes the old marker, so
//     a reset (debug console) cannot be undone by a stale marker.
//   * Exposure: PlayerData bool names "bilewaterDefeatedPhantom" and "bilewaterPhantomReward" answer through
//     GetPlayerBoolHook and can be written through SetPlayerBoolHook (e.g. a debug console resetting the fight).
using Modding;

namespace Bilewater.Boss
{
    public static class PhantomSave
    {
        public const string DefeatedMarker = "Organ_01|Boss Scene/Phantom";
        public const string RewardMarker = "Organ_01|Boss Scene/Phantom|reward";
        public const string PdDefeated = "bilewaterDefeatedPhantom";
        public const string PdReward = "bilewaterPhantomReward";

        private static bool hooked;

        public static bool Defeated
        {
            get { return Get(false); }
            set { Set(false, value); }
        }

        public static bool RewardTaken
        {
            get { return Get(true); }
            set { Set(true, value); }
        }

        public static void Hook()
        {
            if (hooked) return;
            hooked = true;
            ModHooks.GetPlayerBoolHook += OnGetBool;
            ModHooks.SetPlayerBoolHook += OnSetBool;
        }

        private static bool OnGetBool(string name, bool orig)
        {
            if (name == PdDefeated) return Defeated;
            if (name == PdReward) return RewardTaken;
            return orig;
        }

        private static bool OnSetBool(string name, bool orig)
        {
            if (name == PdDefeated) Defeated = orig;
            else if (name == PdReward) RewardTaken = orig;
            return orig; // PlayerData has no such field: SetBoolInternal ignores it (SetFieldSafe)
        }

        // =====================================================================================

        private static bool Get(bool reward)
        {
            Bilewater.Core.SaveData ls = BossCatalog.LS();
            if (ls == null) return false;
            bool v = reward ? ls.phantomRewardTaken : ls.phantomDefeated;
            if (v) return true;
            string marker = reward ? RewardMarker : DefeatedMarker;
            if (ls.killedEnemies == null || !ls.killedEnemies.Contains(marker)) return false;
            // Old-marker save: migrate into the field.
            if (reward) ls.phantomRewardTaken = true; else ls.phantomDefeated = true;
            return true;
        }

        private static void Set(bool reward, bool value)
        {
            Bilewater.Core.SaveData ls = BossCatalog.LS();
            if (ls == null) return;
            if (reward) ls.phantomRewardTaken = value; else ls.phantomDefeated = value;
            if (!value && ls.killedEnemies != null) ls.killedEnemies.Remove(reward ? RewardMarker : DefeatedMarker);
        }
    }
}
