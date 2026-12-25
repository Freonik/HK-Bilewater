// Platforms that give way:
// - moss_crumble_plat (research bilewater.md §1.7: in Shadow_02/09/10/12/13/16/19; Stilkin dive through them). No FSM
//   timings in research: stand on it -> shakes 0.6 s -> falls -> back after 4 s (all TUNE).
// - Fake Bench Collapser (Shadow_15, research §1.4): the floor under the rotten bench collapses when the bench is used
//   (here: Up pressed while standing at the bench, like sitting on a HK bench). It stays down for this visit.
// Their solid colliders/sprites come from the pack (paths under the trap), else a box from the trap's params.
using System;
using System.Collections;
using System.Collections.Generic;
using Bilewater.Core;
using Bilewater.Pack;
using UnityEngine;

namespace Bilewater.World.Traps
{
    public abstract class PlatformTrap : TrapBase
    {
        protected Rect box;
        protected readonly List<Collider2D> solids = new List<Collider2D>();
        protected readonly List<Transform> art = new List<Transform>();
        private Vector3[] artPos;
        private SpriteRenderer[][] artSr;
        public bool Down { get; private set; }

        public override void Init()
        {
            box = Rect.MinMaxRect(Data.P("minX", Data.X - 1.5f), Data.P("minY", Data.Y - 0.4f),
                                  Data.P("maxX", Data.X + 1.5f), Data.P("maxY", Data.Y + 0.4f));
            if (box.width < 0.2f || box.height < 0.1f)
                box = new Rect(box.center.x - 1.5f, box.center.y - 0.2f, Mathf.Max(box.width, 3f), Mathf.Max(box.height, 0.4f));
            TrapClaim claim = TrapClaim.Collect(Room, Data.Path);
            for (int i = 0; i < claim.BuiltColliders.Count; i++)
            {
                GameObject g = claim.BuiltColliders[i];
                if (claim.BuiltData[i].Role != ColliderRole.Terrain) continue; // spikes etc. stay as they are
                g.transform.SetParent(transform, true);
                foreach (Collider2D c in g.GetComponents<Collider2D>()) solids.Add(c);
            }
            foreach (ColliderData cd in claim.UnbuiltSolids)
            {
                GameObject g = Hazards.CreateTerrain(cd, transform);
                // CreateTerrain parents with worldPositionStays=false; the points are room coordinates
                g.transform.position = Vector3.zero;
                g.transform.rotation = Quaternion.identity;
                foreach (Collider2D c in g.GetComponents<Collider2D>()) solids.Add(c);
            }
            if (solids.Count == 0)
            {
                GameObject g = Hazards.CreateSolidBox("Platform", box.center, box.size, transform);
                solids.Add(g.GetComponent<Collider2D>());
            }
            foreach (Transform t in claim.Sprites) { t.SetParent(transform, true); art.Add(t); }
            if (art.Count == 0)
                art.Add(TrapUtil.Placeholder("Platform Art", transform, box.center - (Vector2)transform.position, box.size,
                                             PlaceholderColor, 1).transform);
            artPos = new Vector3[art.Count];
            artSr = new SpriteRenderer[art.Count][];
            for (int i = 0; i < art.Count; i++)
            {
                artPos[i] = art[i].localPosition;
                artSr[i] = art[i].GetComponentsInChildren<SpriteRenderer>(true);
            }
            // keep the auto hazard-respawn point (Runner) off platforms that can vanish
            try { Room.HazardBoxes.Add(box); } catch (Exception) { }
        }

        protected abstract Color PlaceholderColor { get; }

        protected bool HeroOnTop()
        {
            if (!TrapUtil.HeroActive) return false;
            HeroController h = TrapUtil.Hero;
            if (h == null || !h.cState.onGround) return false;
            Bounds b = TrapUtil.HeroBounds();
            return b.max.x > box.xMin && b.min.x < box.xMax && b.min.y > box.yMax - 0.4f && b.min.y < box.yMax + 0.7f;
        }

        protected bool HeroOverlaps()
        {
            Bounds b = TrapUtil.HeroBounds();
            return b.max.x > box.xMin - 0.1f && b.min.x < box.xMax + 0.1f && b.max.y > box.yMin - 0.1f && b.min.y < box.yMax + 0.1f;
        }

        protected IEnumerator Shake(float time)
        {
            float end = Time.time + time;
            while (Time.time < end)
            {
                Vector2 j = UnityEngine.Random.insideUnitCircle * 0.06f;
                for (int i = 0; i < art.Count; i++)
                    if (art[i] != null) art[i].localPosition = artPos[i] + new Vector3(j.x, j.y, 0f);
                yield return null;
            }
            for (int i = 0; i < art.Count; i++) if (art[i] != null) art[i].localPosition = artPos[i];
        }

        protected IEnumerator Collapse(float fallTime)
        {
            Down = true;
            foreach (Collider2D c in solids) if (c != null) c.enabled = false;
            float t = 0f, v = 0f;
            while (t < fallTime)
            {
                t += Time.deltaTime;
                v += 30f * Time.deltaTime;
                float a = Mathf.Clamp01(1f - t / fallTime);
                for (int i = 0; i < art.Count; i++)
                {
                    if (art[i] == null) continue;
                    art[i].localPosition += new Vector3(0f, -v * Time.deltaTime, 0f);
                    foreach (SpriteRenderer sr in artSr[i]) if (sr != null) { Color c = sr.color; sr.color = new Color(c.r, c.g, c.b, a); }
                }
                yield return null;
            }
            for (int i = 0; i < art.Count; i++) if (art[i] != null) art[i].gameObject.SetActive(false);
        }

        protected void Restore()
        {
            for (int i = 0; i < art.Count; i++)
            {
                if (art[i] == null) continue;
                art[i].localPosition = artPos[i];
                art[i].gameObject.SetActive(true);
                foreach (SpriteRenderer sr in artSr[i]) if (sr != null) { Color c = sr.color; sr.color = new Color(c.r, c.g, c.b, 1f); }
            }
            foreach (Collider2D c in solids) if (c != null) c.enabled = true;
            Down = false;
        }

        protected virtual void OnDisable()
        {
            // never leave a half-collapsed platform behind a disabled component: put it back
            try { if (Down && Room != null && Room.Alive && !HeroOverlapsSolids()) Restore(); } catch (Exception) { }
        }

        /// <summary>True when the hero's collider overlaps any of this platform's solids (re-enabling them would trap her).</summary>
        protected bool HeroOverlapsSolids()
        {
            HeroController h = HeroController.instance;
            Collider2D hc = h != null ? h.GetComponent<Collider2D>() : null;
            if (hc == null) return false;
            Bounds hb = hc.bounds;
            hb.Expand(0.1f);
            foreach (Collider2D c in solids)
            {
                if (c == null) continue;
                bool was = c.enabled;
                if (!was) c.enabled = true;          // disabled colliders report empty bounds
                Bounds cb = c.bounds;
                if (!was) c.enabled = false;
                if (cb.Intersects(hb)) return true;
            }
            return false;
        }
    }

    public class CrumblePlatform : PlatformTrap
    {
        public const float DefaultShake = 0.6f;     // TUNE (no FSM data in research)
        public const float DefaultFall = 0.5f;      // TUNE
        public const float DefaultRespawn = 4f;     // TUNE

        private bool busy;
        private float shake, fall, respawn;

        protected override Color PlaceholderColor { get { return new Color(0.35f, 0.5f, 0.25f, 1f); } }

        public override void Init()
        {
            base.Init();
            shake = Mathf.Max(0.05f, Data.P("shake", DefaultShake));
            fall = Mathf.Max(0.05f, Data.P("fall", DefaultFall));
            respawn = Mathf.Max(0.5f, Data.P("respawn", DefaultRespawn));
        }

        private void Update()
        {
            try
            {
                if (!busy && HeroOnTop()) { busy = true; StartCoroutine(Cycle()); }
            }
            catch (Exception e) { Fail("Update", e); }
        }

        public override void Fire(bool doubleSwing) { if (!busy) { busy = true; StartCoroutine(Cycle()); } }

        private IEnumerator Cycle()
        {
            yield return Shake(shake);
            yield return Collapse(fall);
            float back = Time.time + respawn;
            while (Time.time < back || HeroOverlaps()) yield return null; // never re-solidify inside the hero
            Restore();
            busy = false;
        }

        protected override void OnDisable() { base.OnDisable(); busy = false; }
    }

    public class FakeBench : PlatformTrap
    {
        public const float ShakeTime = 0.4f;   // TUNE
        public const float FallTime = 0.6f;    // TUNE

        private Vector2 bench;
        private bool used;

        protected override Color PlaceholderColor { get { return new Color(0.45f, 0.35f, 0.22f, 1f); } }

        public override void Init()
        {
            base.Init();
            bench = new Vector2(Data.P("benchX", box.center.x), Data.P("benchY", box.yMax));
        }

        private void Update()
        {
            try
            {
                if (used || !TrapUtil.HeroActive) return;
                HeroController h = TrapUtil.Hero;
                if (h == null || !h.cState.onGround || !h.acceptingInput || h.controlReqlinquished) return;
                InputHandler ih = InputHandler.Instance;
                if (ih == null || ih.inputActions == null || !ih.inputActions.up.WasPressed) return;
                Vector2 p = h.transform.position;
                if (Mathf.Abs(p.x - bench.x) > 1.5f || p.y < bench.y - 1.5f || p.y > bench.y + 3f) return;
                Fire(false);
            }
            catch (Exception e) { Fail("Update", e); }
        }

        public override void Fire(bool doubleSwing)
        {
            if (used) return;
            if (!SafeToCollapse())
            {
                used = true;
                Log.Warn("Fake bench " + Data.Path + ": nothing below the floor in this pack; not collapsing (soft-lock guard).");
                return;
            }
            used = true;
            StartCoroutine(Sequence());
        }

        /// <summary>The fall must end on terrain or in a bottom gate, never below the room with no way out.</summary>
        private bool SafeToCollapse()
        {
            foreach (Collider2D c in solids) if (c != null) c.enabled = false;
            try
            {
                Vector2 from = new Vector2(bench.x, box.yMin - 0.05f);
                RaycastHit2D hit = Physics2D.Raycast(from, Vector2.down, from.y + 2f, TrapUtil.TerrainMask);
                if (hit.collider != null && !hit.collider.isTrigger) return true;
                foreach (BuiltGate g in Room.Gates)
                {
                    if (g == null || g.Plan == null || g.Go == null) continue;
                    Vector3 gp = g.Go.transform.position;
                    if (g.Go.name.StartsWith("bot", StringComparison.OrdinalIgnoreCase) && Mathf.Abs(gp.x - bench.x) < 6f && gp.y < box.yMin)
                        return true;
                }
                return false;
            }
            finally { foreach (Collider2D c in solids) if (c != null) c.enabled = true; }
        }

        private IEnumerator Sequence()
        {
            TrapUtil.Shake("AverageShake");
            yield return Shake(ShakeTime);
            yield return Collapse(FallTime);
        }

        protected override void OnDisable() { } // the fake floor stays down for this visit
    }
}
