// Swamp Trap Wire (research bilewater.md §1.7 [FSM] Control_Swamp Trap Wire): when the hero touches the wire it plays
// "Wire Hit" and sends TRAP to its linked Swamp Stake Shooter Folder 0.1 s later. Hitting the wire with an attack
// also trips it, but only while the wire is on camera (6 u margin); off-camera hits are ignored.
using System;
using System.Collections;
using System.Collections.Generic;
using Bilewater.Actors;
using Bilewater.Core;
using UnityEngine;

namespace Bilewater.World.Traps
{
    public class Tripwire : TrapBase
    {
        public const float DefaultDelay = 0.1f;          // [FSM]
        public const float DefaultCameraMargin = 6f;     // [FSM]

        public readonly List<TrapBase> Targets = new List<TrapBase>();
        public bool Tripped { get; private set; }

        private Rect box;
        private float delay, margin, rearm;
        private float rearmAt = -1f;
        private TrapClaim claim;
        private SpriteRenderer placeholder;

        public override void Init()
        {
            float x0 = Data.P("minX", Data.X - 0.3f), y0 = Data.P("minY", Data.Y - 1.5f);
            float x1 = Data.P("maxX", Data.X + 0.3f), y1 = Data.P("maxY", Data.Y + 1.5f);
            // a very thin wire is hard to touch at speed: at least 0.3 u in each direction (TUNE)
            if (x1 - x0 < 0.3f) { float c = (x0 + x1) * 0.5f; x0 = c - 0.15f; x1 = c + 0.15f; }
            if (y1 - y0 < 0.3f) { float c = (y0 + y1) * 0.5f; y0 = c - 0.15f; y1 = c + 0.15f; }
            box = Rect.MinMaxRect(x0, y0, x1, y1);
            delay = Mathf.Max(0f, Data.P("delay", DefaultDelay));
            margin = Data.P("cameraMargin", DefaultCameraMargin);
            rearm = Data.P("rearm", 0f); // 0: one wire = one trap per visit (TUNE: re-arm not in research)

            GameObject hb = TrapUtil.HitBox("Wire Hitbox", transform, box.center, box.size);
            hb.AddComponent<TripwireHitRelay>().Wire = this;

            claim = TrapClaim.Collect(Room, Data.Path);
            foreach (GameObject g in claim.BuiltColliders) Destroy(g); // a wire is never solid / damaging itself
            if (claim.Sprites.Count == 0)
            {
                bool vertical = box.height >= box.width;
                Vector2 size = vertical ? new Vector2(0.06f, box.height) : new Vector2(box.width, 0.06f);
                placeholder = TrapUtil.Placeholder("Wire", transform, box.center - (Vector2)transform.position, size,
                                                   new Color(0.85f, 0.8f, 0.6f, 0.9f), 1);
            }
        }

        private void FixedUpdate()
        {
            try
            {
                if (Tripped)
                {
                    if (rearm > 0f && rearmAt > 0f && Time.time >= rearmAt) Rearm();
                    return;
                }
                if (!TrapUtil.HeroActive) return;
                Bounds hb = TrapUtil.HeroBounds();
                if (hb.max.x < box.xMin || hb.min.x > box.xMax || hb.max.y < box.yMin || hb.min.y > box.yMax) return;
                Trip("touched");
            }
            catch (Exception e) { Fail("FixedUpdate", e); }
        }

        /// <summary>Attack hit on the wire (relayed by TripwireHitRelay on the hit box).</summary>
        public void Hit(HitInstance hit)
        {
            if (Tripped || hit.DamageDealt <= 0) return;
            if (!TrapUtil.OnCamera(box.center, margin)) return; // [FSM] off-camera attack hits are ignored
            Trip("hit");
        }

        public void Trip(string why)
        {
            if (Tripped || !enabled) return;
            Tripped = true;
            Log.Debug("Tripwire " + Data.Path + " " + why + " -> " + Targets.Count + " trap(s)");
            if (placeholder != null) placeholder.enabled = false;
            // "Wire Hit": the wire snaps (its art is hidden)
            if (claim != null && claim.Sprites.Count > 0)
            {
                foreach (Transform t in claim.Sprites) if (t != null) t.gameObject.SetActive(false);
            }
            StartCoroutine(Send());
            if (rearm > 0f) rearmAt = Time.time + rearm;
        }

        private IEnumerator Send()
        {
            if (delay > 0f) yield return new WaitForSeconds(delay);
            foreach (TrapBase t in Targets)
            {
                if (t == null) continue;
                try { t.Fire(false); }
                catch (Exception e) { Log.Error("Trap " + t.Data.Path + " Fire", e); }
            }
        }

        private void Rearm()
        {
            Tripped = false;
            rearmAt = -1f;
            if (placeholder != null) placeholder.enabled = true;
            if (claim != null)
                foreach (Transform t in claim.Sprites) if (t != null) t.gameObject.SetActive(true);
        }
    }

    /// <summary>Lives on the wire's hit box (layer 11) so nail/spell hits reach the wire.</summary>
    public class TripwireHitRelay : MonoBehaviour, IHitResponder
    {
        public Tripwire Wire;
        public void Hit(HitInstance hit) { if (Wire != null) Wire.Hit(hit); }
    }
}
