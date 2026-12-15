// Per-save data (ILocalSettings): stored by the API in user{slot}.modded.json.
// Reset in On.GameManager.LoadGame (prefix) and ModHooks.NewGameHook, because the API does not call
// OnLoadLocal for saves that have no Bilewater entry yet.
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
    }
}
