// Maggot water (replaces Silksong's silk-draining Muckmaggots, see docs/SPEC.md):
// entering sets Maggoted; while maggoted SOUL gain is blocked (ModHooks.SoulGainHook returns 0); -11 SOUL on every
// entry into maggot water and every 1.5 s inside (HeroController.TakeMP). Cleared by 3 s in clean water, a spring
// (bench), leaving Bilewater and death. Regions are tested with point-in-polygon on the pack points, so no physics
// collider is created for them.
using System;
using System.Collections.Generic;
using Bilewater.Core;
using Bilewater.Pack;
using UnityEngine;

namespace Bilewater.World
{
    public class Region
    {
        public List<float[]> Points;
        public float[] Box; // minX, minY, maxX, maxY

        public static Region From(ColliderData cd)
        {
            float[] b = Geometry.Bounds(cd.Points);
            return b == null ? null : new Region { Points = cd.Points, Box = b };
        }

        public bool Contains(Vector2 p)
        {
            if (p.x < Box[0] || p.x > Box[2] || p.y < Box[1] || p.y > Box[3]) return false;
            return Geometry.Contains(Points, p.x, p.y);
        }
    }

    public static class MaggotWater
    {
        public const int SoulPerTick = 11;
        public const float TickSeconds = 1.5f;
        public const float CleanSeconds = 3f;

        public static bool Maggoted { get; private set; }

        private static bool wasInside;
        private static float nextTick;
        private static float cleanTime;

        public static void Clear(string why)
        {
            if (Maggoted) Log.Debug("Maggots cleared (" + why + ")");
            Maggoted = false;
            wasInside = false;
            cleanTime = 0f;
        }

        /// <summary>ModHooks.SoulGainHook handler.</summary>
        public static int OnSoulGain(int amount)
        {
            return Maggoted ? 0 : amount;
        }

        private static bool InAny(List<Region> regions, Vector2 p)
        {
            if (regions == null) return false;
            for (int i = 0; i < regions.Count; i++) if (regions[i] != null && regions[i].Contains(p)) return true;
            return false;
        }

        /// <summary>Called every frame by the Runner while a Bilewater room is active.</summary>
        public static void Tick(RoomBuilder.Room room, HeroController hero)
        {
            if (room == null || hero == null) return;
            if (hero.cState.dead || hero.cState.transitioning) return;
            Vector2 p = hero.transform.position;
            bool inMaggot = InAny(room.Maggot, p);
            if (inMaggot)
            {
                if (!wasInside)
                {
                    if (!Maggoted) Log.Debug("Hero is infested with maggots");
                    Maggoted = true;
                    Drain(hero);
                    nextTick = Time.time + TickSeconds;
                }
                else if (Time.time >= nextTick)
                {
                    Drain(hero);
                    nextTick = Time.time + TickSeconds;
                }
                cleanTime = 0f;
            }
            else if (Maggoted && InAny(room.Water, p))
            {
                cleanTime += Time.deltaTime;
                if (cleanTime >= CleanSeconds) Clear("clean water");
            }
            else cleanTime = 0f;
            wasInside = inMaggot;
        }

        private static void Drain(HeroController hero)
        {
            try
            {
                if (hero.playerData != null && hero.playerData.MPCharge > 0) hero.TakeMP(Math.Min(SoulPerTick, hero.playerData.MPCharge));
            }
            catch (Exception e) { Log.Error("Maggot drain", e); }
        }
    }
}
