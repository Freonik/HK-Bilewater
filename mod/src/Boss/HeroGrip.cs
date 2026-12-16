// Everything Groal does to the hero's controls lives here so that it can always be undone (SPEC "Boss": the swallow
// must never soft-lock). Two holds exist:
//   * Capture  (Great Inhale swallow): control relinquished, animation control stopped, gravity off, renderer and
//              the hero's own solid colliders disabled, damage mode NO_DAMAGE, position pinned to Groal's mouth.
//   * RoarLock (entry roar stuns the hero): control relinquished + animation control stopped.
// Every step of Release/EndRoarLock is wrapped separately, so one failing call cannot skip the others.
// Owners call RestoreAll() from: release, boss death, hero death, OnDisable/OnDestroy and a heartbeat watchdog
// (a stopped or crashed coroutine stops beating -> the owner restores within HeartbeatTimeout).
//
// Verified HK 1.5.78 members (Inspect.exe): HeroController.RelinquishControl(), RegainControl(), StopAnimationControl(),
// StartAnimationControl(), AffectedByGravity(bool), SetDamageMode(GlobalEnums.DamageMode), damageMode (public field),
// controlReqlinquished, acceptingInput, cState.dead, TakeDamage(GameObject, CollisionSide, int, int), RecoilLeftLong(),
// RecoilRightLong(), FaceLeft(), FaceRight(), ResetHardLandingTimer(); tk2dSpriteAnimator.GetClipByName(string)/Play(tk2dSpriteAnimationClip).
using System;
using System.Collections.Generic;
using GlobalEnums;
using UnityEngine;

namespace Bilewater.Boss
{
    public class HeroGrip
    {
        public const float HeartbeatTimeout = 0.5f;

        public bool Captured { get; private set; }
        public bool RoarLocked { get; private set; }
        public bool Active { get { return Captured || RoarLocked; } }

        /// <summary>The HeroGrip that currently holds the hero (Groal or Phantom), null when none. Together with
        /// Enemies.PollywogGrip.Holder this makes every hold on the hero mutually exclusive: a second hold would save
        /// the first one's NO_DAMAGE/hidden state as "previous" and restore it forever (REVIEW_WAVE2_B).</summary>
        public static HeroGrip Holder { get; private set; }
        public float Since { get; private set; }
        private float heartbeat;

        private HeroController hero;
        private DamageMode prevDamageMode;
        private MeshRenderer heroRenderer;
        private readonly List<Collider2D> disabledColliders = new List<Collider2D>();

        /// <summary>Call every frame from the coroutine that owns the hold.</summary>
        public void Beat() { heartbeat = Time.time; }

        public bool HeartbeatLost { get { return Active && Time.time - heartbeat > HeartbeatTimeout; } }

        private static void Try(Action a, string what)
        {
            try { a(); }
            catch (Exception e) { Modding.Logger.LogError("[Bilewater] Groal hero grip: " + what + " failed: " + e.Message); }
        }

        public static bool HeroFree(HeroController h)
        {
            return h != null && !h.cState.dead && !h.cState.transitioning && !h.cState.hazardDeath
                   && !h.cState.hazardRespawning && !h.controlReqlinquished && h.acceptingInput
                   && Bilewater.Enemies.PollywogGrip.Holder == null;
        }

        // =====================================================================================
        // Capture
        // =====================================================================================

        public bool Capture(HeroController h)
        {
            if (Active || (Holder != null && Holder != this) || !HeroFree(h)) return false;
            hero = h;
            Captured = true;
            Holder = this;
            Since = Time.time;
            heartbeat = Time.time;
            disabledColliders.Clear();
            Try(() => { prevDamageMode = hero.damageMode; hero.SetDamageMode(DamageMode.NO_DAMAGE); }, "SetDamageMode");
            Try(() => hero.RelinquishControl(), "RelinquishControl");
            Try(() => hero.StopAnimationControl(), "StopAnimationControl");
            Try(() => hero.AffectedByGravity(false), "AffectedByGravity(false)");
            Try(() => { Rigidbody2D rb = hero.GetComponent<Rigidbody2D>(); if (rb != null) rb.velocity = Vector2.zero; }, "velocity");
            Try(() =>
            {
                heroRenderer = hero.GetComponent<MeshRenderer>();
                if (heroRenderer != null) heroRenderer.enabled = false;
            }, "hide renderer");
            Try(() =>
            {
                // Only the hero's own solid body collider(s); HeroBox (child, trigger) stays, damage mode blocks hits.
                foreach (Collider2D c in hero.GetComponents<Collider2D>())
                    if (c != null && c.enabled && !c.isTrigger) { c.enabled = false; disabledColliders.Add(c); }
            }, "disable colliders");
            return true;
        }

        /// <summary>Keeps the captured hero at `p` (Groal's mouth). Call from FixedUpdate and LateUpdate.</summary>
        public void Pin(Vector2 p)
        {
            if (!Captured || hero == null) return;
            Transform t = hero.transform;
            t.position = new Vector3(p.x, p.y, t.position.z);
            Rigidbody2D rb = hero.GetComponent<Rigidbody2D>();
            if (rb != null) { rb.velocity = Vector2.zero; rb.position = p; }
        }

        /// <summary>Spits the hero out at `p`. finalDamage > 0 = Final Chomp (dealt through TakeDamage after control is
        /// back, so HK's normal death handling applies).</summary>
        public void Release(Vector2 p, bool ejectRight, int finalDamage, GameObject source, bool eject = true)
        {
            if (!Captured) return;
            Captured = false;
            if (Holder == this) Holder = null;
            HeroController h = hero;
            if (h == null) { disabledColliders.Clear(); return; }
            Try(() =>
            {
                Transform t = h.transform;
                t.position = new Vector3(p.x, p.y, t.position.z);
                Rigidbody2D rb = h.GetComponent<Rigidbody2D>();
                if (rb != null) { rb.position = p; rb.velocity = Vector2.zero; }
            }, "place hero");
            foreach (Collider2D c in disabledColliders)
            {
                Collider2D cc = c;
                Try(() => { if (cc != null) cc.enabled = true; }, "enable collider");
            }
            disabledColliders.Clear();
            Try(() => { if (heroRenderer != null) heroRenderer.enabled = true; }, "show renderer");
            Try(() => h.SetDamageMode(prevDamageMode), "restore damage mode");
            // REVIEW_AI: HeroController.Die relinquishes control and stops animation control itself, and Respawn starts
            // it again [IL <Die>d__532 / <Respawn>d__473]; restarting it on a dead hero would play Idle over the death.
            bool dead = h.cState.dead;
            if (!dead) Try(() => h.StartAnimationControl(), "StartAnimationControl");
            Try(() => h.RegainControl(), "RegainControl"); // no-op when dead [IL RegainControl]
            if (!dead) Try(() => h.AffectedByGravity(true), "AffectedByGravity(true)");
            Try(() => h.ResetHardLandingTimer(), "ResetHardLandingTimer"); // no hard landing after the pinned fall-time
            if (h.cState.dead || !eject) return;
            Try(() => { if (ejectRight) h.FaceRight(); else h.FaceLeft(); }, "face");
            if (finalDamage > 0)
            {
                // TakeDamage does its own knockback (away from `side`), so no extra recoil here.
                GameObject src = source != null ? source : h.gameObject;
                Try(() => h.TakeDamage(src, ejectRight ? CollisionSide.left : CollisionSide.right, finalDamage, 1), "final chomp");
            }
            else
            {
                Try(() => { if (ejectRight) h.RecoilRightLong(); else h.RecoilLeftLong(); }, "eject");
            }
        }

        // =====================================================================================
        // Roar lock
        // =====================================================================================

        public bool BeginRoarLock(HeroController h)
        {
            if (Active || (Holder != null && Holder != this) || !HeroFree(h)) return false;
            hero = h;
            RoarLocked = true;
            Holder = this;
            Since = Time.time;
            heartbeat = Time.time;
            Try(() => hero.RelinquishControl(), "RelinquishControl (roar)");
            Try(() => hero.StopAnimationControl(), "StopAnimationControl (roar)");
            Try(() =>
            {
                tk2dSpriteAnimator anim = hero.GetComponent<tk2dSpriteAnimator>();
                if (anim == null) return;
                // Clip names are asset data (not verifiable from the DLL): null-checked candidates.
                tk2dSpriteAnimationClip clip = anim.GetClipByName("Roar Lock");
                if (clip == null) clip = anim.GetClipByName("Idle");
                if (clip != null) anim.Play(clip);
            }, "roar anim");
            return true;
        }

        public void EndRoarLock()
        {
            if (!RoarLocked) return;
            RoarLocked = false;
            if (Holder == this) Holder = null;
            HeroController h = hero;
            if (h == null) return;
            bool dead = h.cState.dead; // REVIEW_AI: see Release
            if (!dead) Try(() => h.StartAnimationControl(), "StartAnimationControl (roar)");
            Try(() => h.RegainControl(), "RegainControl (roar)");
            if (!dead) Try(() => h.AffectedByGravity(true), "AffectedByGravity (roar)");
        }

        /// <summary>Undo every hold. Safe to call any number of times.</summary>
        public void RestoreAll()
        {
            if (Captured)
            {
                Vector2 p = hero != null ? (Vector2)hero.transform.position : Vector2.zero;
                Release(p, hero != null && hero.cState.facingRight, 0, null, false);
            }
            EndRoarLock();
        }
    }
}
