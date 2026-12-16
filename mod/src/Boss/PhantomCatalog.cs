// Phantom entry point (agent PHANTOM; called from BilewaterMod.Initialize). Registers Phantom and the organ player in
// the EnemyRegistry, hooks the Phantom save flags into PlayerData (PhantomSave) and attaches the Organ_01 battle when
// the core has built that room. Research: /home/claude/research/phantom.md; design notes: docs/PHANTOM.md.
using System;
using Bilewater.Actors;
using Bilewater.Pack;

namespace Bilewater.Boss
{
    public static class PhantomCatalog
    {
        public const string ArenaScene = "Organ_01";

        /// <summary>Silksong GameObject name first ("Boss Scene/Phantom", [FSM] and extractor BOSS_NAMES), then plausible
        /// variants (title key PHANTOM, journal record "Phantom", hand-made packs). "Organ Phantom" is NOT a boss: it is
        /// the organ player in the background ([FSM] Boss Scene) and gets an inert proxy.</summary>
        public static readonly string[] PhantomTypes =
        {
            "Phantom", "PHANTOM", "Phantom Boss", "Boss Phantom", "Phantom_Boss", "PhantomBoss", "Boss Scene/Phantom"
        };

        public static readonly string[] OrganTypes = { "Organ Phantom", "Organ_Phantom", "OrganPhantom" };

        private static bool subscribed;

        public static void RegisterAll()
        {
            foreach (string t in PhantomTypes) EnemyRegistry.Register(t, s => Phantom.Create(s));
            foreach (string t in OrganTypes) EnemyRegistry.Register(t, s => PhantomOrgan.Create(s));
            PhantomSave.Hook();
            if (!subscribed)
            {
                subscribed = true;
                Bilewater.World.RoomBuilder.RoomBuilt += r => OnRoomBuilt();
            }
        }

        public static bool IsPhantomType(string type)
        {
            if (string.IsNullOrEmpty(type)) return false;
            string t = EnemyRegistry.StripSuffix(type);
            foreach (string g in PhantomTypes)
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
                             || (level.Boss != null && IsPhantomType(level.Boss.Type));
                if (!arena) return;
                PhantomBattle.Attach(level, room.Root, room.Enemies);
            }
            catch (Exception e)
            {
                Modding.Logger.LogError("[Bilewater] Phantom battle setup failed: " + e);
            }
        }
    }
}
