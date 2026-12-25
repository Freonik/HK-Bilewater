// Bilewater traps (tripwires, stake shooters, swinging spike balls, crumbling platforms, the fake bench, breakable walls).
// Owned by the traps agent; see docs/TRAPS.md. Register() is called from BilewaterMod.Initialize.
// Every trap is spawned under RoomBuilder.Current.Root/"Traps" when the room is built; one failing or unknown trap is
// logged and skipped, never stopping the others.
using System;
using System.Collections.Generic;
using Bilewater.Core;
using Bilewater.Pack;
using Bilewater.World.Traps;
using UnityEngine;

namespace Bilewater.World
{
    public static class TrapSystem
    {
        private static bool registered;

        /// <summary>Traps of the current room (empty outside Bilewater).</summary>
        public static readonly List<TrapBase> Active = new List<TrapBase>();

        public static void Register()
        {
            if (registered) return;
            registered = true;
            RoomBuilder.RoomBuilt += OnRoomBuilt;
        }

        /// <summary>Sends TRAP to every trap of the current room whose path is (under) `path`. Returns how many fired.</summary>
        public static int Fire(string path, bool doubleSwing)
        {
            int n = 0;
            foreach (TrapBase t in Active)
            {
                if (t == null || t.Data == null || !TrapUtil.Under(t.Data.Path, path)) continue;
                try { t.Fire(doubleSwing); n++; }
                catch (Exception e) { Log.Error("Trap " + t.Data.Path + " Fire", e); }
            }
            return n;
        }

        private static void OnRoomBuilt(RoomBuilder.Room room)
        {
            Active.Clear();
            if (room == null || room.Level == null || room.Root == null) return;
            List<TrapData> traps = room.Level.Traps;
            if (traps == null || traps.Count == 0) return;
            GameObject parent = new GameObject("Traps");
            parent.transform.SetParent(room.Root, false);

            // which traps a tripwire fires (their own auto-trigger is then off)
            HashSet<TrapData> linked = new HashSet<TrapData>();
            foreach (TrapData w in traps)
            {
                if (w == null || w.Type != TrapTypes.Tripwire || w.Links == null) continue;
                foreach (TrapData t in traps)
                    if (t != null && t != w && LinkMatches(w.Links, t.Path)) linked.Add(t);
            }

            int built = 0, skipped = 0;
            List<Tripwire> wires = new List<Tripwire>();
            foreach (TrapData td in traps)
            {
                if (td == null) { skipped++; continue; }
                try
                {
                    // The Groal arena ball belongs to the boss code (Boss/SpikeBallTrap.cs); a second, auto-firing copy
                    // would swing during the fight.
                    if (td.Type == TrapTypes.SpikeBall && room.Level.Boss != null && !linked.Contains(td))
                    {
                        Log.Debug("Trap " + td.Path + ": arena spike ball left to the boss code");
                        skipped++;
                        continue;
                    }
                    TrapBase t = Spawn(td, room, parent.transform, linked.Contains(td));
                    if (t == null) { skipped++; continue; }
                    Active.Add(t);
                    Tripwire w = t as Tripwire;
                    if (w != null) wires.Add(w);
                    built++;
                }
                catch (Exception e)
                {
                    skipped++;
                    Log.Error("Trap " + td.Type + " " + td.Path + " in " + room.Level.Name, e);
                }
            }
            foreach (Tripwire w in wires)
            {
                if (w.Data.Links == null) continue;
                foreach (TrapBase t in Active)
                    if (t != null && t != w && LinkMatches(w.Data.Links, t.Data.Path)) w.Targets.Add(t);
                if (w.Targets.Count == 0) Log.Debug("Tripwire " + w.Data.Path + " fires no trap");
            }
            Log.Info(room.Level.Name + ": " + built + " traps" + (skipped > 0 ? " (" + skipped + " skipped)" : ""));
        }

        public static bool LinkMatches(List<string> links, string path)
        {
            if (links == null) return false;
            foreach (string l in links) if (TrapUtil.Under(path, l)) return true;
            return false;
        }

        private static TrapBase Spawn(TrapData td, RoomBuilder.Room room, Transform parent, bool linked)
        {
            if (float.IsNaN(td.X) || float.IsNaN(td.Y) || float.IsInfinity(td.X) || float.IsInfinity(td.Y))
            {
                Log.Warn("Trap " + td.Path + ": bad position, skipped");
                return null;
            }
            if (float.IsNaN(td.Rot) || float.IsInfinity(td.Rot)) td.Rot = 0f; // fallback of the "angle" params
            GameObject go = new GameObject("Trap " + td.Type + " " + (td.Path ?? ""));
            go.transform.SetParent(parent, false);
            go.transform.position = new Vector3(td.X, td.Y, 0f);
            TrapBase t;
            switch (td.Type)
            {
                case TrapTypes.Tripwire: t = go.AddComponent<Tripwire>(); break;
                case TrapTypes.StakeShooter: t = go.AddComponent<StakeShooter>(); break;
                case TrapTypes.SpikeBall: t = go.AddComponent<SwingingSpikeBall>(); break;
                case TrapTypes.CrumblePlat: t = go.AddComponent<CrumblePlatform>(); break;
                case TrapTypes.FakeBench: t = go.AddComponent<FakeBench>(); break;
                case TrapTypes.BreakableWall: t = go.AddComponent<BreakableWall>(); break;
                default:
                    Log.Warn("Unknown trap type '" + td.Type + "' (" + td.Path + ") skipped");
                    UnityEngine.Object.Destroy(go);
                    return null;
            }
            t.Data = td;
            t.Room = room;
            t.Linked = linked;
            try { t.Init(); }
            catch (Exception)
            {
                UnityEngine.Object.Destroy(go);
                throw;
            }
            return t;
        }
    }
}
