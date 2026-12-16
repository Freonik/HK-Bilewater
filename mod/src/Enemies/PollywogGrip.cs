// Slubberlug grab-and-drag hold on the hero (ENEMY-FIDELITY). Pattern copied from Boss/HeroGrip.cs (the proven
// soft-lock-safe capture; that file is read-only for the enemies folder):
//   Capture: control relinquished, animation control stopped, gravity off, renderer and the hero's own solid colliders
//            disabled, damage mode NO_DAMAGE, position pinned to the pollywog's mouth every FixedUpdate/LateUpdate.
//   Release: every step wrapped separately, so one failing call cannot skip the others; RegainControl always runs.
// Only ONE pollywog may hold the hero at a time (static Holder), and never while a Boss/HeroGrip holds her
// (HeroGrip.Holder; HeroGrip.HeroFree checks Holder here in turn). The owner releases on: landing, water, its death,
// any hit, a 2 s timeout (FSM Grab Air "Wait 2 -> LAND"), hero death/hazard/transition, OnDisable/OnDestroy, and a
// heartbeat watchdog (a stopped coroutine stops beating -> GripWatchdog releases within HeartbeatTimeout).
//
// Verified HK 1.5.78 members (Inspect.exe, Assembly-CSharp): HeroController.RelinquishControl(), RegainControl(),
// StopAnimationControl(), StartAnimationControl(), AffectedByGravity(bool), SetDamageMode(GlobalEnums.DamageMode),
// damageMode (field), controlReqlinquished, acceptingInput, cState.{dead,transitioning,hazardDeath,hazardRespawning,
// invulnerable,shadowDashing}, playerData.{health,healthBlue,isInvincible}, TakeHealth(int),
// TakeDamage(GameObject, CollisionSide, int, int), FaceLeft(), FaceRight(), ResetHardLandingTimer();
// GlobalEnums.DamageMode {FULL_DAMAGE=0, HAZARD_ONLY=1, NO_DAMAGE=2}.
using System;
using System.Collections.Generic;
using GlobalEnums;
using UnityEngine;

namespace Bilewater.Enemies
{
    public class PollywogGrip
    {
        public const float HeartbeatTimeout = 0.5f;

        /// <summary>The grip that currently holds the hero (null when none).</summary>
        public static PollywogGrip Holder { get; private set; }

        public bool Captured { get; private set; }
        public float Since { get; private set; }
        private float heartbeat;

        private HeroController hero;
        private DamageMode prevDamageMode;
        private MeshRenderer heroRenderer;
        private readonly List<Collider2D> disabledColliders = new List<Collider2D>();

        public void Beat() { heartbeat = Time.time; }
        public bool HeartbeatLost { get { return Captured && Time.time - heartbeat > HeartbeatTimeout; } }

        private static void Try(Action a, string what)
        {
            try { a(); }
            catch (Exception e) { Modding.Logger.LogError("[Bilewater] Slubberlug grip: " + what + " failed: " + e.Message); }
        }

        /// <summary>Silksong "CanHeroBeGrabbed": alive, free, and able to take damage right now.</summary>
        public static bool CanGrab(HeroController h)
        {
            if (h == null || Holder != null) return false;
            // Never while a boss grip (Groal swallow / roar lock, Phantom final parry) holds her: see HeroGrip.Holder.
            if (Bilewater.Boss.HeroGrip.Holder != null) return false;
            if (h.cState.dead || h.cState.transitioning || h.cState.hazardDeath || h.cState.hazardRespawning) return false;
            if (h.controlReqlinquished || !h.acceptingInput) return false;
            if (h.cState.invulnerable || h.cState.shadowDashing || h.damageMode != DamageMode.FULL_DAMAGE) return false;
            if (h.playerData != null && h.playerData.isInvincible) return false;
            if (GameManager.instance == null || GameManager.instance.IsInSceneTransition) return false;
            return true;
        }

        /// <summary>Health the grab-start bite can take without killing (masks + lifeblood).</summary>
        public static int SpareHealth(HeroController h)
        {
            if (h == null || h.playerData == null) return 0;
            return h.playerData.health + h.playerData.healthBlue - 1;
        }

        public bool Capture(HeroController h)
        {
            if (Captured || !CanGrab(h)) return false;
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
                // Silksong grab_hero_damage_start: SetMeshRenderer(Hero, false) - she is inside the mouth.
                heroRenderer = hero.GetComponent<MeshRenderer>();
                if (heroRenderer != null) heroRenderer.enabled = false;
            }, "hide renderer");
            Try(() =>
            {
                foreach (Collider2D c in hero.GetComponents<Collider2D>())
                    if (c != null && c.enabled && !c.isTrigger) { c.enabled = false; disabledColliders.Add(c); }
            }, "disable colliders");
            return true;
        }

        public void Pin(Vector2 p)
        {
            if (!Captured || hero == null) return;
            Transform t = hero.transform;
            t.position = new Vector3(p.x, p.y, t.position.z);
            Rigidbody2D rb = hero.GetComponent<Rigidbody2D>();
            if (rb != null) { rb.velocity = Vector2.zero; rb.position = p; }
        }

        /// <summary>Lets go of the hero at `p`. damage > 0 is dealt through TakeDamage after control is back (HK's normal
        /// knockback, invulnerability and death handling). Safe to call any number of times.</summary>
        public void Release(Vector2 p, int damage, GameObject source)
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
            bool dead = h.cState.dead; // HK Die/Respawn own animation control on a dead hero (REVIEW_AI #8)
            if (!dead) Try(() => h.StartAnimationControl(), "StartAnimationControl");
            Try(() => h.RegainControl(), "RegainControl");
            if (!dead) Try(() => h.AffectedByGravity(true), "AffectedByGravity(true)");
            Try(() => h.ResetHardLandingTimer(), "ResetHardLandingTimer");
            if (h.cState.dead || damage <= 0) return;
            GameObject src = source != null ? source : h.gameObject;
            bool fromLeft = source != null && source.transform.position.x < h.transform.position.x;
            Try(() => h.TakeDamage(src, fromLeft ? CollisionSide.left : CollisionSide.right, damage, 1), "throw damage");
        }

        /// <summary>Emergency release (no damage) at the hero's current position.</summary>
        public void RestoreAll()
        {
            if (!Captured) return;
            Vector2 p = hero != null ? (Vector2)hero.transform.position : Vector2.zero;
            Release(p, 0, null);
        }
    }
}
