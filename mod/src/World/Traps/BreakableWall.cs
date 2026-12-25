// Breakable walls / blocks (Silksong Breakable, BreakableHolder, FSM-driven "Breakable Wall", plank walls...).
// Extracted by bwx/traps.py (type "breakable_wall", see docs/TRAPS.md). Owned by the traps agent.
// - Solid: the trap's own "solid" colliders (the level's copies have role "other" and are not built by RoomBuilder).
//   Without them, the pack colliders under the trap path are claimed (built terrain + role "other" solids).
// - Hits: nail / spell / beam hits on a trigger box around the solids (IHitResponder, like the tripwire). One hit
//   per swing (hits within 0.12 s are one swing). `hits` (Breakable.hitsToBreak, default 3 TUNE) breaks it.
// - One-way walls: with rangeMinX.. (Breakable.breakableRange / "Can Break Trigger") hits only count while the hero
//   overlaps that box; other hits only shake the wall.
// - Broken: colliders destroyed, art fades out (0.35 s) and is hidden. Secret/persistent walls are stored in
//   SaveData.brokenWalls ("scene|path") and are built already broken on later visits.
// - Masks: the extractor never exports sprites under Remasker/"Masks" objects (builder.masked), so there is usually
//   nothing to uncover; claimed sprites whose pack path contains "mask" are hidden on break (best effort).
// - Camera locks: Silksong walls carry CameraLockAreas ("Breakable Wall/Camera Locks/...", "plank_wall_cluster/Hero
//   Solid/CamLock PlankWall") that keep the view off the hidden area. The ones RoomBuilder built from pack colliders
//   (role camera) under the wall path are switched off on break (UNCERTAIN: the Silksong break FSM is not in the
//   research; `releaseCamera` 0 keeps them).
using System;
using System.Collections;
using System.Collections.Generic;
using Bilewater.Actors;
using Bilewater.Core;
using Bilewater.Pack;
using UnityEngine;

namespace Bilewater.World.Traps
{
    public class BreakableWall : TrapBase
    {
        public const int DefaultHits = 3;            // TUNE (extractor default when no hit count is readable)
        public const float SwingWindow = 0.12f;      // hits closer than this are the same swing
        public const float FadeTime = 0.35f;         // TUNE
        public const string SoundActor = "Breakable Wall"; // optional pack sounds "hit" / "break" (none extracted yet)

        public int HitsLeft { get; private set; }
        public bool Broken { get; private set; }

        private readonly List<GameObject> solidGos = new List<GameObject>();
        private readonly List<Transform> art = new List<Transform>();
        private readonly List<Transform> masks = new List<Transform>();
        private readonly List<GameObject> cameraLocks = new List<GameObject>();
        private Vector3[] artPos;
        private SpriteRenderer[][] artSr;
        private Color[][] artCol;
        private Rect box;
        private Rect range;
        private bool hasRange;
        private bool persist;
        private float lastHit = -10f;
        private GameObject hitBox;
        private Coroutine shaking;

        public override void Init()
        {
            HitsLeft = Mathf.Clamp(Mathf.RoundToInt(Data.P("hits", DefaultHits)), 1, 99);
            persist = Data.P("secret", 0f) > 0.5f || Data.P("persist", 0f) > 0.5f;
            hasRange = Data.Has("rangeMinX") && Data.Has("rangeMaxX") && Data.Has("rangeMinY") && Data.Has("rangeMaxY");
            if (hasRange)
            {
                range = Rect.MinMaxRect(Data.P("rangeMinX", 0f), Data.P("rangeMinY", 0f), Data.P("rangeMaxX", 0f), Data.P("rangeMaxY", 0f));
                if (range.width <= 0.1f || range.height <= 0.1f) hasRange = false;
            }

            // ---- solids
            TrapClaim claim = TrapClaim.Collect(Room, Data.Path);
            bool own = Data.Solid != null && Data.Solid.Count > 0;
            Bounds? bb = null;
            if (own)
            {
                // the trap carries its solids; a built copy of them (older packs: role terrain) would stay behind
                for (int i = 0; i < claim.BuiltColliders.Count; i++)
                    if (claim.BuiltData[i].Role == ColliderRole.Terrain && !claim.BuiltData[i].Trigger) Destroy(claim.BuiltColliders[i]);
                foreach (ColliderData cd in Data.Solid)
                {
                    if (cd == null || cd.Points == null || cd.Points.Count < 2 || !Finite(cd.Points)) continue;
                    if (cd.Shape == "poly" && cd.Points.Count < 3) continue;
                    AddSolid(Hazards.CreateTerrain(cd, transform), true, ref bb);
                }
            }
            else
            {
                for (int i = 0; i < claim.BuiltColliders.Count; i++)
                {
                    if (claim.BuiltData[i].Role != ColliderRole.Terrain || claim.BuiltData[i].Trigger) continue;
                    GameObject g = claim.BuiltColliders[i];
                    g.transform.SetParent(transform, true);
                    AddSolid(g, false, ref bb);
                }
                foreach (ColliderData cd in claim.UnbuiltSolids)
                    if (Finite(cd.Points)) AddSolid(Hazards.CreateTerrain(cd, transform), true, ref bb);
            }
            if (Data.Has("minX") && Data.Has("maxX") && Data.Has("minY") && Data.Has("maxY"))
                box = Rect.MinMaxRect(Data.P("minX", 0f), Data.P("minY", 0f), Data.P("maxX", 0f), Data.P("maxY", 0f));
            else if (bb.HasValue)
                box = Rect.MinMaxRect(bb.Value.min.x, bb.Value.min.y, bb.Value.max.x, bb.Value.max.y);
            else
                box = new Rect(Data.X - 0.5f, Data.Y - 1.5f, 1f, 3f);
            if (solidGos.Count == 0)
            {
                // nothing readable: a placeholder block, so the wall still exists (and can be broken)
                AddSolid(Hazards.CreateSolidBox("Wall", box.center, new Vector2(Mathf.Max(0.2f, box.width), Mathf.Max(0.2f, box.height)), transform), false, ref bb);
            }

            // ---- art: sprites under the trap path and under each extra sprite path
            CollectArt(claim);
            if (Data.SpritePaths != null)
                foreach (string p in Data.SpritePaths)
                {
                    if (string.IsNullOrEmpty(p) || TrapUtil.Under(p, Data.Path)) continue;
                    CollectArt(TrapClaim.Collect(Room, p));
                }
            if (art.Count == 0)
                art.Add(TrapUtil.Placeholder("Wall Art", transform, box.center - (Vector2)transform.position,
                                             box.size, new Color(0.42f, 0.33f, 0.22f, 1f), 1).transform);
            artPos = new Vector3[art.Count];
            artSr = new SpriteRenderer[art.Count][];
            artCol = new Color[art.Count][];
            for (int i = 0; i < art.Count; i++)
            {
                artPos[i] = art[i].localPosition;
                artSr[i] = art[i].GetComponentsInChildren<SpriteRenderer>(true);
                artCol[i] = new Color[artSr[i].Length];
                for (int k = 0; k < artSr[i].Length; k++) artCol[i][k] = artSr[i][k] != null ? artSr[i][k].color : Color.white;
            }

            // ---- hit box (slightly larger than the wall so slashes against its face reach it)
            Rect hb = new Rect(box.xMin - 0.3f, box.yMin - 0.3f, box.width + 0.6f, box.height + 0.6f);
            hitBox = TrapUtil.HitBox("Wall Hitbox", transform, hb.center, hb.size);
            hitBox.AddComponent<BreakableWallHitRelay>().Wall = this;

            if (Data.P("releaseCamera", 1f) > 0.5f)
            {
                try { FindCameraLocks(); } catch (Exception e) { Log.Warn("Breakable wall " + Data.Path + ": camera locks: " + e.Message); }
            }

            if (persist && SavedBroken())
            {
                Log.Debug("Breakable wall " + Data.Path + " already broken in this save");
                BreakNow(false);
            }
        }

        private static bool Finite(List<float[]> pts)
        {
            if (pts == null) return false;
            foreach (float[] q in pts)
            {
                if (q == null || q.Length < 2) return false;
                if (float.IsNaN(q[0]) || float.IsNaN(q[1]) || float.IsInfinity(q[0]) || float.IsInfinity(q[1])) return false;
            }
            return true;
        }

        /// <param name="fromPoints">Made by Hazards.CreateTerrain under this trap: it parents with
        /// worldPositionStays=false, but the baked points are room (world) coordinates, so it must sit at the origin.</param>
        private void AddSolid(GameObject g, bool fromPoints, ref Bounds? bb)
        {
            if (g == null) return;
            if (fromPoints) { g.transform.position = Vector3.zero; g.transform.rotation = Quaternion.identity; g.name = "Wall Solid"; }
            solidGos.Add(g);
            foreach (Collider2D c in g.GetComponents<Collider2D>())
            {
                if (c == null) continue;
                Bounds b = c.bounds;
                if (bb.HasValue) { Bounds u = bb.Value; u.Encapsulate(b); bb = u; } else bb = b;
            }
        }

        private void CollectArt(TrapClaim c)
        {
            for (int i = 0; i < c.Sprites.Count; i++)
            {
                Transform t = c.Sprites[i];
                if (t == null || art.Contains(t) || masks.Contains(t)) continue;
                string path = i < c.SpriteEntries.Count && c.SpriteEntries[i] != null ? c.SpriteEntries[i].Path : null;
                if (path != null && path.IndexOf("mask", StringComparison.OrdinalIgnoreCase) >= 0) { masks.Add(t); continue; }
                t.SetParent(transform, true);
                art.Add(t);
            }
        }

        /// <summary>CameraLockAreas built from the pack's camera colliders under the wall path: Hazards.CreateCameraArea
        /// puts them at the centre of the collider's bounding box with a box of its size.</summary>
        private void FindCameraLocks()
        {
            if (Room == null || Room.Level == null || Room.Level.Colliders == null || Room.Root == null) return;
            List<float[]> want = new List<float[]>();
            foreach (ColliderData cd in Room.Level.Colliders)
            {
                if (cd == null || cd.Role != ColliderRole.CameraLock || !TrapUtil.Under(cd.Path, Data.Path)) continue;
                float[] b = Geometry.Bounds(cd.Points);
                if (b != null) want.Add(b);
            }
            if (want.Count == 0) return;
            foreach (CameraLockArea cla in Room.Root.GetComponentsInChildren<CameraLockArea>(true))
            {
                if (cla == null) continue;
                Vector2 p = cla.transform.position;
                BoxCollider2D bc = cla.GetComponent<BoxCollider2D>();
                foreach (float[] b in want)
                {
                    if (Vector2.Distance(p, new Vector2((b[0] + b[2]) * 0.5f, (b[1] + b[3]) * 0.5f)) > 0.05f) continue;
                    if (bc != null && (Mathf.Abs(bc.size.x - (b[2] - b[0])) > 0.05f || Mathf.Abs(bc.size.y - (b[3] - b[1])) > 0.05f)) continue;
                    if (!cameraLocks.Contains(cla.gameObject)) cameraLocks.Add(cla.gameObject);
                    break;
                }
            }
        }

        private bool SavedBroken()
        {
            try { return BilewaterMod.LS != null && BilewaterMod.LS.IsWallBroken(Room.Level.Name, Data.Path); }
            catch (Exception) { return false; }
        }

        /// <summary>Attack hit on the wall's hit box (relayed by BreakableWallHitRelay).</summary>
        public void Hit(HitInstance hit)
        {
            try
            {
                if (Broken || !enabled || hit.DamageDealt <= 0) return;
                if (hit.AttackType == AttackTypes.Acid || hit.AttackType == AttackTypes.Splatter || hit.AttackType == AttackTypes.RuinsWater) return;
                if (Time.time - lastHit < SwingWindow) return; // same swing (several colliders / frames)
                lastHit = Time.time;
                if (hasRange && !HeroInRange())
                {
                    Jolt(0.5f);  // one-way wall: hit from the wrong side
                    return;
                }
                HitsLeft--;
                try { Sfx.PlayPitched(SoundActor, "hit", box.center, 1f, 0.9f, 1.1f); } catch (Exception) { }
                if (HitsLeft <= 0) { BreakNow(true); return; }
                Jolt(1f);
                TrapUtil.Shake("SmallShake");
            }
            catch (Exception e) { Fail("Hit", e); }
        }

        private bool HeroInRange()
        {
            Bounds b = TrapUtil.HeroBounds();
            return b.max.x >= range.xMin && b.min.x <= range.xMax && b.max.y >= range.yMin && b.min.y <= range.yMax;
        }

        private void Jolt(float strength)
        {
            if (shaking != null) StopCoroutine(shaking);
            RestorePose();
            shaking = StartCoroutine(ShakeTint(0.18f, 0.09f * strength));
        }

        private IEnumerator ShakeTint(float time, float amp)
        {
            float end = Time.time + time;
            while (Time.time < end && !Broken)
            {
                Vector2 j = UnityEngine.Random.insideUnitCircle * amp;
                float k = Mathf.Clamp01((end - Time.time) / time);
                for (int i = 0; i < art.Count; i++)
                {
                    if (art[i] == null) continue;
                    art[i].localPosition = artPos[i] + new Vector3(j.x, j.y, 0f);
                    for (int s = 0; s < artSr[i].Length; s++)
                        if (artSr[i][s] != null) artSr[i][s].color = Color.Lerp(artCol[i][s], new Color(1f, 0.85f, 0.7f, artCol[i][s].a), 0.6f * k);
                }
                yield return null;
            }
            if (!Broken) RestorePose();
            shaking = null;
        }

        private void RestorePose()
        {
            for (int i = 0; i < art.Count; i++)
            {
                if (art[i] == null) continue;
                art[i].localPosition = artPos[i];
                for (int s = 0; s < artSr[i].Length; s++) if (artSr[i][s] != null) artSr[i][s].color = artCol[i][s];
            }
        }

        /// <summary>Breaks the wall (animated: fade + sound + shake; otherwise instant, e.g. restored from the save).</summary>
        public void BreakNow(bool animated)
        {
            if (Broken) return;
            Broken = true;
            HitsLeft = 0;
            foreach (GameObject g in solidGos) if (g != null) Destroy(g);
            solidGos.Clear();
            if (hitBox != null) Destroy(hitBox);
            foreach (Transform m in masks) if (m != null) m.gameObject.SetActive(false);
            foreach (GameObject cl in cameraLocks) if (cl != null) cl.SetActive(false); // CameraLockArea.OnDisable releases it
            if (persist)
            {
                try { if (BilewaterMod.LS != null) BilewaterMod.LS.MarkWallBroken(Room.Level.Name, Data.Path); }
                catch (Exception e) { Log.Warn("Breakable wall " + Data.Path + ": save: " + e.Message); }
            }
            if (!animated)
            {
                foreach (Transform t in art) if (t != null) t.gameObject.SetActive(false);
                return;
            }
            Log.Debug("Breakable wall " + Data.Path + " broken" + (persist ? " (saved)" : ""));
            try { Sfx.Play(SoundActor, "break", box.center, 1f); } catch (Exception) { }
            TrapUtil.Shake("AverageShake");
            if (shaking != null) { StopCoroutine(shaking); shaking = null; }
            StartCoroutine(Fade());
        }

        private IEnumerator Fade()
        {
            float t = 0f;
            while (t < FadeTime)
            {
                t += Time.deltaTime;
                float a = Mathf.Clamp01(1f - t / FadeTime);
                for (int i = 0; i < art.Count; i++)
                {
                    if (art[i] == null) continue;
                    art[i].localPosition = artPos[i] + new Vector3(0f, -0.6f * (1f - a), 0f);
                    for (int s = 0; s < artSr[i].Length; s++)
                        if (artSr[i][s] != null) { Color c = artCol[i][s]; artSr[i][s].color = new Color(c.r, c.g, c.b, c.a * a); }
                }
                yield return null;
            }
            foreach (Transform tr in art) if (tr != null) tr.gameObject.SetActive(false);
        }
    }

    /// <summary>Lives on the wall's hit box (layer 11) so nail/spell hits reach the wall.</summary>
    public class BreakableWallHitRelay : MonoBehaviour, IHitResponder
    {
        public BreakableWall Wall;
        public void Hit(HitInstance hit) { if (Wall != null) Wall.Hit(hit); }
    }
}
