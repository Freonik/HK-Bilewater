// Registers every Bilewater regular enemy with the EnemyRegistry (core calls RegisterAll in Initialize).
// Keys are Silksong internal GameObject names (research §3) plus display-name and spelling aliases.
// EnemyRegistry already strips clone suffixes ("Swamp Muckman (2)", "(Clone)") and is case-insensitive.
// "Swamp Muckman FG" is a background decoration (research §3) and is deliberately NOT registered.
using System;
using Bilewater.Actors;
using Bilewater.Pack;

namespace Bilewater.Enemies
{
    public static class EnemyCatalog
    {
        public static void RegisterAll()
        {
            Reg(Stilkin.Create, "Swamp Muckman", "Swamp Muckman Lurer", "Stilkin", "SwampMuckman");
            Reg(StilkinTrapper.Create, "Swamp Muckman Tall", "Stilkin Trapper", "SwampMuckmanTall", "Swamp Muckman Trapper");
            Reg(SwampSquit.Create, "Swamp Mosquito", "Swamp Squit", "SwampMosquito", "Swamp Mosquito Wall", "Swamp Mosquito Cling");
            Reg(Miremite.Create, "Swamp Goomba", "Miremite", "SwampGoomba");
            Reg(Bloatroach.Create, "Bloat Roach", "Bloatroach", "BloatRoach");
            Reg(Slubberlug.Create, "Dustroach Pollywog", "Slubberlug", "Pollywog", "DustroachPollywog");
            Reg(PollywogSpawnerProxy.Create, "Dustroach Pollywog Spawner", "Pollywog Spawner");
            Reg(MothleafLagnia.Create, "Swamp Drifter", "Mothleaf Lagnia", "SwampDrifter", "Swamp Drifter Rest");
            Reg(Muckroach.Create, "Muckroach", "Muck Roach", "Dustroach"); // Dustroach = inferred internal name (MEDIUM)
        }

        private static void Reg(Func<EnemySpawn, EnemyBase> factory, params string[] names)
        {
            foreach (string n in names) EnemyRegistry.Register(n, factory);
        }
    }
}
