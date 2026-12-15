// Boss folder entry point (SPEC "Repo layout": Boss/BossCatalog.RegisterAll). Registers Groal in the EnemyRegistry and
// attaches the Shadow_18 battle scene when the core has built that room. Also wraps every core API the boss folder
// uses (one place to adapt if the core changes, and nothing here can throw into the core).
using System;
using Bilewater.Actors;
using Bilewater.Pack;

namespace Bilewater.Boss
{
    public static class BossCatalog
    {
        public const string ArenaScene = "Shadow_18";

        /// <summary>Silksong internal name first, then plausible variants (research §4: GameObject "Swamp Shaman",
        /// journal record "Swamp Shaman", title key SWAMP_SHAMAN, display name "Groal the Great").</summary>
        public static readonly string[] GroalTypes =
        {
            "Swamp Shaman", "Swamp_Shaman", "SwampShaman", "SWAMP_SHAMAN", "Swamp Shaman Boss",
            "Groal", "Groal the Great", "Groal The Great"
        };

        private static bool subscribed;

        public static void RegisterAll()
        {
            foreach (string t in GroalTypes) EnemyRegistry.Register(t, s => Groal.Create(s));
            if (!subscribed)
            {
                subscribed = true;
                // The handler ignores the event argument and reads RoomBuilder.Current (does not depend on its type name).
                Bilewater.World.RoomBuilder.RoomBuilt += r => OnRoomBuilt();
            }
        }

        public static bool IsGroalType(string type)
        {
            if (string.IsNullOrEmpty(type)) return false;
            string t = EnemyRegistry.StripSuffix(type);
            foreach (string g in GroalTypes)
                if (string.Equals(t, g, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static void OnRoomBuilt()
        {
            try
            {
                var room = Bilewater.World.RoomBuilder.Current;
                if (room == null) return;
                LevelData level = room.Level;
                if (level == null) return;
                bool arena = string.Equals(level.Name, ArenaScene, StringComparison.OrdinalIgnoreCase)
                             || (level.Boss != null && IsGroalType(level.Boss.Type));
                if (!arena) return;
                GroalBattle.Attach(level, room.Root, room.Enemies);
            }
            catch (Exception e)
            {
                Modding.Logger.LogError("[Bilewater] Groal battle setup failed: " + e);
            }
        }

        // =====================================================================================
        // Core API wrappers
        // =====================================================================================

        public static Bilewater.Core.SaveData LS()
        {
            try { return Bilewater.Core.BilewaterMod.LS; }
            catch (Exception) { return null; }
        }

        public static float BossHpScale()
        {
            try
            {
                var gs = Bilewater.Core.BilewaterMod.GS;
                if (gs != null && gs.BossHpScale > 0f) return gs.BossHpScale;
            }
            catch (Exception) { }
            return 1f;
        }

        public static void MusicPlayBoss() { BossFx.Safe(() => Bilewater.World.Music.PlayBoss(), "Music.PlayBoss"); }
        public static void MusicPlayArea() { BossFx.Safe(() => Bilewater.World.Music.PlayArea(), "Music.PlayArea"); }
        public static void MusicStop() { BossFx.Safe(() => Bilewater.World.Music.Stop(), "Music.Stop"); }

        public static void ShowBossTitle(string main, string sub)
        {
            BossFx.Safe(() => Bilewater.World.Ui.ShowBossTitle(main, sub), "Ui.ShowBossTitle");
        }
    }
}
