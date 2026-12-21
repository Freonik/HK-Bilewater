// CONTRACT FILE. Maps Silksong enemy type names (EnemySpawn.Type) to spawn functions.
// Enemies/EnemyCatalog.RegisterAll() and Boss/BossCatalog.RegisterAll() fill it; the core calls both in Initialize
// and uses Spawn() when building a room.
using System;
using System.Collections.Generic;
using Bilewater.Pack;

namespace Bilewater.Actors
{
    public static class EnemyRegistry
    {
        private static readonly Dictionary<string, Func<EnemySpawn, EnemyBase>> factories =
            new Dictionary<string, Func<EnemySpawn, EnemyBase>>(StringComparer.OrdinalIgnoreCase);

        public static void Register(string type, Func<EnemySpawn, EnemyBase> factory)
        {
            factories[type] = factory;
        }

        public static bool Has(string type)
        {
            return type != null && Resolve(type) != null;
        }

        /// <summary>Spawns the enemy, or returns null (and logs) for unknown types.</summary>
        public static EnemyBase Spawn(EnemySpawn spawn)
        {
            Func<EnemySpawn, EnemyBase> f = spawn == null ? null : Resolve(spawn.Type);
            if (f == null)
            {
                Modding.Logger.LogWarn("[Bilewater] No AI for enemy type '" + (spawn == null ? "null" : spawn.Type) + "', skipped.");
                return null;
            }
            try { return f(spawn); }
            catch (Exception e)
            {
                Modding.Logger.LogError("[Bilewater] Spawning " + spawn.Type + " failed: " + e);
                return null;
            }
        }

        /// <summary>Exact name first; then the name with Unity clone suffixes stripped ("Swamp Muckman (2)" -> "Swamp Muckman").</summary>
        private static Func<EnemySpawn, EnemyBase> Resolve(string type)
        {
            Func<EnemySpawn, EnemyBase> f;
            if (factories.TryGetValue(type, out f)) return f;
            string t = StripSuffix(type);
            if (t != type && factories.TryGetValue(t, out f)) return f;
            // Silksong placement variants: "Swamp Muckman A", "Swamp Muckman Tall B" (Shadow_18 gauntlet, first real run)
            string v = StripVariant(t);
            if (v != t && factories.TryGetValue(v, out f)) return f;
            return null;
        }

        /// <summary>Removes one trailing single-letter variant token: "Swamp Muckman Tall B" -> "Swamp Muckman Tall".</summary>
        public static string StripVariant(string name)
        {
            string t = name.Trim();
            int sp = t.LastIndexOf(' ');
            if (sp > 0 && sp == t.Length - 2 && char.IsLetter(t[t.Length - 1]) && char.IsUpper(t[t.Length - 1]))
                return t.Substring(0, sp).TrimEnd();
            return t;
        }

        public static string StripSuffix(string name)
        {
            string t = name.Trim();
            if (t.EndsWith("(Clone)")) t = t.Substring(0, t.Length - 7).Trim();
            int paren = t.LastIndexOf(" (");
            if (paren > 0 && t.EndsWith(")"))
            {
                string inner = t.Substring(paren + 2, t.Length - paren - 3);
                int dummy;
                if (int.TryParse(inner, out dummy)) t = t.Substring(0, paren).Trim();
            }
            return t;
        }
    }
}
