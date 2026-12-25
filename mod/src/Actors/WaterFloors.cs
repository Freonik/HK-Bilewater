// CONTRACT FILE (lead). Solid "wading floors" placed under Bilewater water so the Knight (who cannot swim) stands in
// the water instead of falling through it. Enemies must NOT collide with them (Stilkin hide under the surface,
// pollywogs swim, Groal lives in the pool), so EnemyBase.Create ignores every active floor for its body.
using System.Collections.Generic;
using UnityEngine;

namespace Bilewater.Actors
{
    public static class WaterFloors
    {
        /// <summary>Floors of the current room (replaced on every room build).</summary>
        public static readonly List<Collider2D> Active = new List<Collider2D>();

        public static void Clear() { Active.Clear(); }

        public static void Add(Collider2D c) { if (c != null) Active.Add(c); }

        /// <summary>Makes `body` pass through every active wading floor.</summary>
        public static void IgnoreFor(Collider2D body)
        {
            if (body == null) return;
            for (int i = Active.Count - 1; i >= 0; i--)
            {
                Collider2D f = Active[i];
                if (f == null) { Active.RemoveAt(i); continue; }
                Physics2D.IgnoreCollision(body, f, true);
            }
        }
    }
}
