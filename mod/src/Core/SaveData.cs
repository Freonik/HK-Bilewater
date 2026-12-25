// Per-save data (ILocalSettings): stored by the API in user{slot}.modded.json.
// Reset in On.GameManager.LoadGame (prefix) and ModHooks.NewGameHook, because the API does not call
// OnLoadLocal for saves that have no Bilewater entry yet.
// Backward compatible: fields added later are missing from old saves (Json.NET keeps the initializer) or may be
// null ("visitedRooms": null); BilewaterMod.OnLoadLocal and the helpers below repair that.
using System.Collections.Generic;

namespace Bilewater.Core
{
    public class SaveData
    {
        /// <summary>The big "Bilewater" area title was shown once.</summary>
        public bool visitedTitle;
        /// <summary>"scene|persistId" of killed enemies. Normal enemies respawn when a room is re-entered;
        /// the boss/gauntlet code may use this set for things that must stay dead.</summary>
        public HashSet<string> killedEnemies = new HashSet<string>();
        public bool gauntletDone;
        public bool groalDefeated;
        public bool rewardTaken;
        /// <summary>Phantom (Exhaust Organ) defeated / Pale Ore reward given. Read and written by Boss/PhantomSave.cs.</summary>
        public bool phantomDefeated;
        public bool phantomRewardTaken;
        /// <summary>HK scene names ("BW_Shadow_01") of the Bilewater rooms entered in this save (map); missing in older saves.</summary>
        public HashSet<string> visitedRooms = new HashSet<string>();
        /// <summary>"scene|path" (Silksong scene name, trap path) of breakable walls broken for good (secret or
        /// persistent walls, World/Traps/BreakableWall.cs); missing in older saves.</summary>
        public HashSet<string> brokenWalls = new HashSet<string>();

        /// <summary>Replaces null collections (old or hand-edited saves). Idempotent.</summary>
        public void Repair()
        {
            if (killedEnemies == null) killedEnemies = new HashSet<string>();
            if (visitedRooms == null) visitedRooms = new HashSet<string>();
            if (brokenWalls == null) brokenWalls = new HashSet<string>();
        }

        public static string WallKey(string scene, string path) { return (scene ?? "") + "|" + (path ?? ""); }

        public void MarkWallBroken(string scene, string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (brokenWalls == null) brokenWalls = new HashSet<string>();
            brokenWalls.Add(WallKey(scene, path));
        }

        public bool IsWallBroken(string scene, string path)
        {
            return !string.IsNullOrEmpty(path) && brokenWalls != null && brokenWalls.Contains(WallKey(scene, path));
        }

        public void MarkVisited(string hkScene)
        {
            if (string.IsNullOrEmpty(hkScene)) return;
            if (visitedRooms == null) visitedRooms = new HashSet<string>();
            visitedRooms.Add(hkScene);
        }

        public bool IsVisited(string hkScene)
        {
            return hkScene != null && visitedRooms != null && visitedRooms.Contains(hkScene);
        }
    }
}
