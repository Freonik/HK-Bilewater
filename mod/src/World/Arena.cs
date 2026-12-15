using System;
using Bilewater.Core;

namespace Bilewater.World
{
    public static class Arena
    {
        /// <summary>True puts solid boxes over every usable gate of the current room and disables their triggers/doors;
        /// false removes them again. Sealed (external) gates are always closed.</summary>
        public static void SealExits(bool sealIt)
        {
            try
            {
                RoomBuilder.Room r = RoomBuilder.Current;
                if (r == null || !r.Alive) return;
                foreach (BuiltGate g in r.Gates) Gates.SetArenaSeal(g, sealIt, r.Root);
                Log.Info(sealIt ? "Arena exits sealed." : "Arena exits opened.");
            }
            catch (Exception e) { Log.Error("Arena.SealExits", e); }
        }
    }
}
