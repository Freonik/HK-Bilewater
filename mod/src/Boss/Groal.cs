// Groal the Great (Silksong internal `Swamp Shaman`, scene Shadow_18). Boss agent.
// Moveset, timings and numbers: research bilewater.md §4 ([FSM] = Control_Swamp Shaman pseudocode). Values that
// are not in the research are marked `// TUNE`. Overview and sources: docs/BOSS.md.
//
// Motion: the body is kinematic with a trigger collider (Silksong moves him kinematically through platforms during
// dives); velocity `vel` is integrated in FixedUpdate. The transform pivot is the collider's bottom centre
// (EnemyBase.Create); all research heights (hover/Buzz Y, hide Y) are applied to the body CENTRE.
//
// Soft-lock safety: all hero control changes go through HeroGrip (see that file). Groal restores the hero on
// release, death (OnDeath), hero death, OnDisable/OnDestroy, any interrupted/crashed coroutine (heartbeat watchdog
// in Update) and in `finally` blocks of the coroutines that take hold of the hero.
using System;
using System.Collections;
using System.Collections.Generic;
using Bilewater.Actors;
using Bilewater.Pack;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Bilewater.Boss
{
    public class Groal : EnemyBase
    {
        public const string ActorName = "Swamp Shaman";
        public const string FireballActor = "Swamp Shaman Fireball";

        // ---- stats ----
        public const int BaseHp = 650;                 // RK
        public const float P2Fraction = 0.6f;          // [FSM] P2 HP = HP x 0.6 (390 of 650, matches W2)
        public const int StunHitMax = 14;              // [FSM] Stun Hit Max 14 (W2 says 15) TUNE
        public const int SpellStunHits = 2;            // TUNE: research §5.3 suggestion (spells = 2 stagger hits)
        public static readonly Vector2 BodySize = new Vector2(4.4f, 4.4f); // TUNE (art size unknown)

        // ---- timings / speeds [FSM] unless marked ----
        public const float IdleTime = 0.9f, IdleAfterSpitHero = 1.4f;
        public const float IdleOffsetX = 12f, IdleMaxVx = 4f, IdleMaxVy = 6f;
        public const float ChaseMaxV = 7f, ChaseAccel = 0.35f;     // per-frame (60 fps) velocity step
        public const float IdleAccel = 0.3f;                       // TUNE (not in research)
        public const float AttackReady = 0.5f;
        public const float SpitMaxWait = 1f, SpitMaxDx = 20f, SpitFarDist = 19f;
        public const float SpitAntic = 0.5f, ReSpitAntic = 0.35f, SpitRecover = 0.3f; // TUNE (clip lengths unknown)
        public const float SuckOffset = 12.5f, SuckCancel = 3f, SuckAntic = 0.5f;     // SuckAntic TUNE
        public const float SuckSlowTime = 0.25f, SuckTime = 1.5f, SuckCanCancel = 0.5f, SuckFadeTime = 0.15f;
        public const float SuckPullSlow = 6f, SuckPullFast = 12f, SuckTrackVy = 4f, SuckTrackOffset = 0.5f;
        public const float SuckEndVy = 8f, SuckEndTime = 0.4f;    // SuckEndTime TUNE
        public const float SuckLength = 15f, SuckBaseHalfH = 1.5f, SuckSpread = 0.35f; // TUNE cone shape
        public const float CaptureRadius = 1.4f;                   // TUNE
        public const int StruggleHp = 4;
        public const float StruggleCooldown = 0.5f, StruggleVx = 10f, StruggleVy = 7f;
        public const float ChompTime = 0.825f, ChompSlow = 0.75f;
        public const int ChompDamage = 1;                          // UNCERTAIN in research: probably 1 mask
        public const int FinalChompDamage = 2;
        public const int CriticalHealth = 1;                       // TUNE: "health critical" = 1 mask left
        public const float CaptureMaxTime = 15f;                   // TUNE safety cap
        public const float SpitContactGrace = 0.75f;               // REVIEW_AI: no contact damage right after the spit
        public const float SpitHeroAntic = 0.4f;                   // TUNE
        public const float DiveAntic = 0.45f;                      // TUNE
        public const float DiveVx = 20f, DiveVy = 30f, DiveTargetVy = -50f, DiveAccel = 2f;
        public const float SplashTime = 0.25f, StunPause = 1.5f;
        public const float SummonDelay = 0.5f, SummonTrapDelay = 1.5f, SummonRiseDelay = 3f, TrapRiseDelay = 2.75f, FinishedDelay = 0.25f;
        public const float RiseTelegraph = 1f, RiseVy = 80f, RiseDecel = 0.9f, RiseInvuln = 0.5f;
        public static readonly bool DiveUpHeroRelative = false;             // [FSM] quirk: X is effectively uniform random
        public const float EntryFakeEnd = 4f, EntryAntic = 2f, EntryRoar = 3.4f;
        public const float StunVx = 10f, StunVy = 20f, StunAirTimeout = 1.5f;
        public const float StunGravity = 75f;                      // TUNE: "gravity 1.25" x 60 u/s^2
        public const float SoulRoarOffset = 8f, SoulRoarDx = 15f, SoulRoarAntic = 0.6f, SoulRoarTime = 1.5f; // antic TUNE
        public const float FireballOffset = 12.5f, FireballCancel = 3f;
        public const float FireballAntic = 0.45f, FireballBackV = 10f, FireballLunge = 20f, FireballSpeed = 28f;
        public const float FireballShootTime = 0.35f, FireballEndTime = 0.4f; // TUNE
        public const float FireballRadius = 0.8f, FireballLife = 1f;
        public const int FireballDamage = 1;                       // TUNE
        public const int MaxCrewAlive = 4;                         // TUNE
        public const int SummonWave = 5;                           // Wave >= 0 = battle spawn (BwEnemy.Battle)

        // ---- set by the battle controller ----
        public ArenaGeometry Arena;
        public SpikeBallTrap Trap;
        public bool Claimed { get; private set; }
        public bool InFight { get; private set; }
        public bool Phase2 { get; private set; }
        public int P2Hp;
        /// <summary>Raised at the end of the death sequence (when the battle should end).</summary>
        public event Action DefeatSequenceDone;

        private readonly HeroGrip grip = new HeroGrip();
        private readonly List<EnemyBase> crew = new List<EnemyBase>();
        private readonly RandomPicker p1 = new RandomPicker(new[] { "SPIT", "SUCK", "DIVE" },
            new[] { 1f, 1f, 1f }, new[] { 2, 1, 1 }, new[] { 4, 4, 4 });
        private readonly RandomPicker p2 = new RandomPicker(new[] { "SPIT", "SUCK", "DIVE", "FIREBALL" },
            new[] { 1f, 1f, 1f, 1f }, new[] { 2, 1, 1, 1 }, new[] { 5, 5, 5, 4 });
        private readonly RandomPicker under = new RandomPicker(new[] { "SUMMON", "TRAP", "FINISHED" },
            new[] { 1f, 1f, 1f }, new[] { 1, 1, 1 }, new[] { 3, 3, 3 });

        private Vector2 vel;
        private float gravity;
        private bool clampX = true;
        private bool hidden;
        private bool stunAllowed;
        private int stunHits;
        private bool suckOn;
        private float pullSpeed;
        private float nextIdle = IdleTime;
        private bool heroDeadHandled;
        private bool started;
        private int summonCount;

        // =====================================================================================
        // Creation
        // =====================================================================================

        public static Groal Create(EnemySpawn spawn)
        {
            if (spawn == null) spawn = new EnemySpawn { Type = ActorName };
            Groal g = Create<Groal>(spawn, ActorName, BodySize, 0f, new Color(0.42f, 0.5f, 0.24f, 1f), false);
            float scale = BossCatalog.BossHpScale();
            g.MaxHp = Mathf.Max(1, Mathf.RoundToInt(BaseHp * scale)); // boss HP uses BossHpScale, not EnemyHpScale
            g.Hp = g.MaxHp;
            g.P2Hp = Mathf.RoundToInt(g.MaxHp * P2Fraction);
            return g;
        }

        protected override void Configure()
        {
            MaxHp = BaseHp;
            ContactDamage = 1;   // TUNE (research §5.3: 1 mask contact)
            Geo = 0;             // the reward is the charm notch (BOSS.md)
            Heavy = true;
            Body.gravityScale = 0f;
            Body.isKinematic = true;
            Box.isTrigger = true;
        }

        /// <summary>Called by GroalBattle right after creation: the boss stays dormant until BeginEntrance.</summary>
        public void Claim(ArenaGeometry arena, SpikeBallTrap trap)
        {
            Claimed = true;
            Arena = arena;
            Trap = trap;
            StopAllCoroutines();
            GoDormant();
            started = true;
        }

        private void Start()
        {
            if (started) return;
            started = true;
            if (Arena == null) Arena = ArenaGeometry.Compute(GroalBattle.CurrentLevel(), Spawn);
            GoDormant();
            if (!Claimed) StartCoroutine(Standalone());
        }

        /// <summary>No battle controller (Groal spawned outside Shadow_18, e.g. debug): wake when the hero comes close.</summary>
        private IEnumerator Standalone()
        {
            yield return new WaitForSeconds(1f);
            while (!Claimed)
            {
                if (HeroActive && Vector2.Distance(HeroPos, new Vector2(Arena.XCentre, Arena.WaterY)) < 15f) break;
                yield return null;
            }
            if (Claimed) yield break;
            if (Trap == null) Trap = SpikeBallTrap.Create(Arena, transform.parent);
            BeginEntrance(false);
        }

        private void GoDormant()
        {
            vel = Vector2.zero;
            gravity = 0f;
            InFight = false;
            stunAllowed = false;
            suckOn = false;
            SetHidden(true);
            if (Arena != null) Teleport(new Vector2(Arena.XCentre, Arena.HideY));
            Anim.Play("Idle", "Fly");
        }

        // =====================================================================================
        // Geometry helpers
        // =====================================================================================

        public Vector2 Centre { get { return Pos + new Vector2(0f, BodySize.y * 0.5f); } }
        public Vector2 MouthPoint { get { return Centre + new Vector2(Dir * (BodySize.x * 0.5f + 0.1f), 0.3f); } }   // TUNE
        public Vector2 FireballPoint { get { return Centre + new Vector2(Dir * (BodySize.x * 0.5f + 0.4f), 1f); } }  // TUNE

        private void Teleport(Vector2 centre)
        {
            Vector2 p = centre - new Vector2(0f, BodySize.y * 0.5f);
            transform.position = new Vector3(p.x, p.y, transform.position.z);
            if (Body != null) Body.position = p;
        }

        private void SetHidden(bool h)
        {
            hidden = h;
            if (Sprite != null) Sprite.enabled = !h;
            if (Box != null) Box.enabled = !h;
            if (Contact != null) Contact.enabled = !h && !suckOn && !Dead;
            Invulnerable = h;
        }

        private bool FacingHeroNow { get { return (DxToHero >= 0f) == FacingRight; } }

        private float Side { get { return Centre.x >= HeroPos.x ? 1f : -1f; } }

        private static float Decay(float factorPerFrame) { return Mathf.Pow(factorPerFrame, Time.deltaTime * 60f); }

        /// <summary>PlayMaker-style chase: steer toward a target with max speeds and a per-frame acceleration.</summary>
        private void ChaseTo(float tx, float ty, float maxVx, float maxVy, float accelPerFrame)
        {
            if (Arena != null)
            {
                tx = Arena.ClampX(tx);
                ty = Mathf.Max(ty, Arena.WaterY + BodySize.y * 0.5f + 0.5f);
            }
            Vector2 c = Centre;
            float dvx = Mathf.Clamp((tx - c.x) * 2f, -maxVx, maxVx);
            float dvy = Mathf.Clamp((ty - c.y) * 2f, -maxVy, maxVy);
            float a = accelPerFrame * 60f * Time.deltaTime; // per-frame step at 60 fps -> u/s^2
            vel.x = Mathf.MoveTowards(vel.x, dvx, a);
            vel.y = Mathf.MoveTowards(vel.y, dvy, a);
        }

        private IEnumerator Hold(float t, params string[] clips)
        {
            if (clips != null && clips.Length > 0) Anim.Play(true, clips);
            float end = Time.time + t;
            while (Time.time < end)
            {
                vel *= Decay(0.85f);
                yield return null;
            }
        }

        private bool GroundBelow(float dist)
        {
            Vector2 from = Pos + new Vector2(0f, 0.1f);
            RaycastHit2D h = Physics2D.Raycast(from, Vector2.down, dist + 0.1f, TerrainMask);
            return h.collider != null && h.distance > 0f;
        }

        // =====================================================================================
        // Unity loop
        // =====================================================================================

        private void Update()
        {
            if (grip.Active && (grip.HeartbeatLost || Time.time - grip.Since > CaptureMaxTime + 5f))
            {
                Modding.Logger.LogWarn("[Bilewater] Groal: hero hold lost its owner, restoring the hero.");
                if (grip.Captured) ContactSuppressedUntil = Time.time + SpitContactGrace;
                grip.RestoreAll();
                suckOn = false;
                if (Contact != null) Contact.enabled = !hidden && !Dead;
            }
            if (Dead) return;
            if (InFight && !heroDeadHandled)
            {
                HeroController h = HeroController.instance;
                if (h != null && h.cState.dead) OnHeroDied();
            }
        }

        private void FixedUpdate()
        {
            float dt = Time.fixedDeltaTime;
            if (gravity > 0f) vel.y -= gravity * dt;
            Vector2 p = Body.position + vel * dt;
            if (clampX && Arena != null && !hidden)
            {
                float lo = Arena.XMin, hi = Arena.XMax;
                if (p.x < lo) { p.x = lo; if (vel.x < 0f) vel.x = 0f; }
                if (p.x > hi) { p.x = hi; if (vel.x > 0f) vel.x = 0f; }
            }
            Body.MovePosition(p);
            if (suckOn) ApplySuck(dt);
            if (grip.Captured) grip.Pin(MouthPoint);
        }

        protected override void LateUpdate()
        {
            base.LateUpdate();
            if (Phase2 && !Dead && Sprite != null)
            {
                // Soul Glow: the body glows white in phase 2 (W2).
                float k = 0.35f + 0.15f * Mathf.Sin(Time.time * 6f);
                Sprite.color = Color.Lerp(Sprite.color, new Color(0.9f, 0.97f, 1f, 1f), k);
            }
            if (grip.Captured) grip.Pin(MouthPoint);
        }

        private void OnDisable()
        {
            grip.RestoreAll();
            suckOn = false;
        }

        private void OnDestroy()
        {
            grip.RestoreAll();
        }

        private void Run(IEnumerator routine)
        {
            StopAllCoroutines();
            suckOn = false;
            gravity = 0f;
            clampX = true;
            if (grip.Captured) ContactSuppressedUntil = Time.time + SpitContactGrace;
            grip.RestoreAll();
            if (Contact != null) Contact.enabled = !hidden && !Dead;
            StartCoroutine(routine);
        }

        // =====================================================================================
        // Hits / stagger / death
        // =====================================================================================

        protected override void OnHit(HitInstance hit, int damage)
        {
            stunHits += hit.AttackType == AttackTypes.Spell ? SpellStunHits : 1;
            // Hits in STUN CONTROL STOP windows still count but cannot stun ([FSM]).
            if (stunAllowed && stunHits >= StunHitMax && Hp > 0 && InFight)
            {
                stunHits = 0;
                Run(Stun());
            }
        }

        protected override void OnDeath()
        {
            InFight = false;
            stunAllowed = false;
            suckOn = false;
            // "Vomit Hornet": if she is inside, she is released (no final chomp).
            if (grip.Captured) grip.Release(SafeSpitPoint(), Arena == null || Arena.XCentre >= Centre.x, 0, gameObject);
            grip.RestoreAll();
            Invulnerable = true;
            if (Contact != null) Contact.enabled = false;
            vel = Vector2.zero;
            gravity = 0f;
        }

        protected override IEnumerator DeathRoutine()
        {
            gameObject.layer = 26; // CORPSE
            if (Box != null) Box.enabled = false;
            if (Sprite != null) Sprite.enabled = true;
            BossFx.Shake(BossFx.ShakeBig);
            Anim.Play(true, "Death Stagger", "Death", "Stun", "Idle");
            yield return new WaitForSeconds(0.6f); // TUNE "Death Stagger"
            // [FSM] Death Steam 3.5 s with a medium rumble; he sinks toward the corpse min Y.
            float end = Time.time + 3.5f, nextShake = 0f;
            Anim.Play("Death Steam", "Death", "Stun", "Idle");
            while (Time.time < end)
            {
                if (Time.time >= nextShake) { BossFx.Shake(BossFx.ShakeSmall); nextShake = Time.time + 0.5f; }
                float targetY = Arena != null ? Arena.CorpseMinY + BodySize.y * 0.5f : Centre.y;
                vel = new Vector2(0f, Centre.y > targetY ? -1.5f : 0f); // TUNE sink speed
                yield return null;
            }
            vel = Vector2.zero;
            // Blow: boss death explosion, then End Battle after 3 s.
            BossFx.Shake(BossFx.ShakeBig);
            Anim.Play(true, "Blow", "Death", "Idle");
            float f = 0f;
            Color c0 = Sprite != null ? Sprite.color : Color.white;
            while (f < 0.4f)
            {
                f += Time.deltaTime;
                if (Sprite != null) Sprite.color = new Color(1f, 1f, 1f, Mathf.Clamp01(1f - f / 0.4f) * c0.a);
                yield return null;
            }
            if (Sprite != null) Sprite.enabled = false;
            yield return new WaitForSeconds(3f);
            Action done = DefeatSequenceDone;
            DefeatSequenceDone = null;
            if (done != null)
            {
                try { done(); }
                catch (Exception e) { Modding.Logger.LogError("[Bilewater] Groal defeat handler: " + e); }
            }
            Destroy(gameObject);
        }

        /// <summary>Hero died during the fight: let go, stop attacking and "sing" until the scene fades (W2).</summary>
        public void OnHeroDied()
        {
            if (heroDeadHandled || Dead) return;
            heroDeadHandled = true;
            InFight = false;
            Run(HeroDeadSing());
        }

        private IEnumerator HeroDeadSing()
        {
            stunAllowed = false;
            if (hidden) yield break;
            Anim.Play(true, "Roar", "Sing", "Idle");
            float singAt = Time.time + 1.5f;
            while (true)
            {
                vel *= Decay(0.9f);
                if (Time.time >= singAt) { Anim.Play("Sing", "Idle"); singAt = float.MaxValue; }
                yield return null;
            }
        }

        public void KillCrew()
        {
            foreach (EnemyBase e in crew)
                if (e != null && !e.Dead) e.Kill();
            crew.Clear();
        }

        // =====================================================================================
        // Entrance and main loop
        // =====================================================================================

        /// <param name="fakeBattleEnd">true after a real gauntlet: music cut + 4 s "battle over" pause first.</param>
        public void BeginEntrance(bool fakeBattleEnd)
        {
            if (Dead) return;
            if (Arena == null) Arena = ArenaGeometry.Compute(GroalBattle.CurrentLevel(), Spawn);
            heroDeadHandled = false;
            Run(Entrance(fakeBattleEnd));
        }

        private IEnumerator Entrance(bool fakeEnd)
        {
            InFight = false;
            stunAllowed = false;
            SetHidden(true);
            Teleport(new Vector2(Arena.XCentre, Arena.HideY));
            if (fakeEnd)
            {
                BossCatalog.MusicStop();
                yield return new WaitForSeconds(EntryFakeEnd);
            }
            else yield return new WaitForSeconds(1f); // TUNE: short beat when the gauntlet is skipped
            yield return Rumble(Arena.XCentre, EntryAntic);
            yield return BurstOut(Arena.XCentre);

            // Entry Roar: stuns the hero for 3.4 s, boss title shown.
            FaceHero();
            Anim.Play(true, "Roar", "Fireball Roar", "Idle");
            BossFx.Shake(BossFx.ShakeBig);
            BossCatalog.ShowBossTitle("Groal", "the Great");
            grip.BeginRoarLock(HeroController.instance);
            try
            {
                float end = Time.time + EntryRoar;
                while (Time.time < end)
                {
                    grip.Beat();
                    vel *= Decay(0.85f);
                    yield return null;
                }
            }
            finally { grip.EndRoarLock(); }

            // Fight Start: music cue (boss music).
            BossCatalog.MusicPlayBoss();
            InFight = true;
            yield return MainLoop();
        }

        private IEnumerator MainLoop()
        {
            while (true)
            {
                if (!HeroActive)
                {
                    vel *= Decay(0.85f);
                    yield return null;
                    continue;
                }
                yield return FlyIdle(nextIdle);
                nextIdle = IdleTime;
                if (!Phase2 && Hp < P2Hp)
                {
                    yield return SoulRoar();
                    continue;
                }
                string pick = Phase2 ? p2.Next() : p1.Next();
                if (pick == "SPIT") yield return Spit();
                else if (pick == "SUCK") yield return Suck();
                else if (pick == "DIVE") yield return DiveRoutine(false);
                else yield return Fireball();
            }
        }

        private IEnumerator FlyIdle(float t)
        {
            stunAllowed = true;
            clampX = true;
            Anim.Play("Fly", "Idle");
            float side = Side;
            float end = Time.time + t;
            while (Time.time < end)
            {
                FaceHero();
                ChaseTo(HeroPos.x + side * IdleOffsetX, Arena.BuzzY, IdleMaxVx, IdleMaxVy, IdleAccel);
                yield return null;
            }
        }

        // =====================================================================================
        // A. Acid Spit
        // =====================================================================================

        private IEnumerator Spit()
        {
            stunAllowed = true;
            float side = Side, t0 = Time.time;
            Anim.Play("Fly", "Idle");
            while (true)
            {
                FaceHero();
                ChaseTo(HeroPos.x + side * IdleOffsetX, Arena.BuzzY, ChaseMaxV, IdleMaxVy, ChaseAccel);
                float el = Time.time - t0;
                if ((el >= AttackReady && Mathf.Abs(DxToHero) <= SpitMaxDx) || el >= SpitMaxWait) break;
                yield return null;
            }
            FaceHero();
            yield return Hold(SpitAntic, "Spit Antic", "Antic");
            bool far = DistToHero > SpitFarDist;
            bool spitFar = Random.value < 0.5f; // TUNE: initial value of the "Spit Far" flag
            for (int i = 0; i < 2; i++)
            {
                if (i > 0) yield return Hold(ReSpitAntic, "ReSpit Antic", "Spit Antic");
                Anim.Play(true, "Spit");
                float vx = far ? (spitFar ? Random.Range(25f, 28f) : Random.Range(14f, 18f))
                               : (spitFar ? Random.Range(14f, 18f) : Random.Range(8f, 9f));
                GroalGlob.Spawn(MouthPoint, new Vector2(vx * Dir, Random.Range(10f, 15f)), Arena, transform.parent);
                spitFar = !spitFar;
                yield return Hold(0.25f); // TUNE
            }
            yield return Hold(SpitRecover, "Spit End", "Fly", "Idle");
        }

        // =====================================================================================
        // B. Great Inhale / Suck + swallow
        // =====================================================================================

        private bool InSuckRange()
        {
            Vector2 m = MouthPoint, h = HeroPos;
            float ahead = (h.x - m.x) * Dir;
            return ahead >= -1f && ahead <= SuckLength && Mathf.Abs(h.y - m.y) <= 5f; // TUNE "Suck Range" box
        }

        private IEnumerator Suck()
        {
            stunAllowed = true;
            float side = Side, t0 = Time.time;
            Anim.Play("Fly", "Idle");
            while (true)
            {
                FaceHero();
                ChaseTo(HeroPos.x + side * SuckOffset, Mathf.Min(HeroPos.y + SuckTrackOffset, Arena.BuzzY), ChaseMaxV, IdleMaxVy, ChaseAccel);
                float el = Time.time - t0;
                if (el >= AttackReady && InSuckRange()) break;
                if (el >= SuckCancel) yield break; // cancels and re-picks
                yield return null;
            }
            FaceHero();
            yield return Hold(SuckAntic, "Suck Antic", "Suck");

            // Suck Slow: contact damage off, pull 6.
            Anim.Play("Suck");
            suckOn = true;
            if (Contact != null) Contact.enabled = false;
            pullSpeed = SuckPullSlow;
            float end = Time.time + SuckSlowTime;
            while (Time.time < end)
            {
                vel *= Decay(0.85f);
                if (TryCapture()) { yield return Swallowed(); yield break; }
                yield return null;
            }

            // Suck: pull 12 for 1.5 s, vertical tracking; may end early once he no longer faces the hero.
            pullSpeed = SuckPullFast;
            float st = Time.time;
            while (Time.time - st < SuckTime)
            {
                float dt = Time.deltaTime;
                float dy = HeroPos.y + SuckTrackOffset - MouthPoint.y;
                vel.y = Mathf.MoveTowards(vel.y, Mathf.Clamp(dy * 3f, -SuckTrackVy, SuckTrackVy), 30f * dt);
                vel.x = Mathf.MoveTowards(vel.x, 0f, 30f * dt);
                if (TryCapture()) { yield return Swallowed(); yield break; }
                if (Time.time - st >= SuckCanCancel && !FacingHeroNow) break;
                yield return null;
            }

            // Fadeoff, then Suck End (rises at vy 8).
            pullSpeed = SuckPullSlow * 0.5f; // TUNE
            end = Time.time + SuckFadeTime;
            while (Time.time < end)
            {
                if (TryCapture()) { yield return Swallowed(); yield break; }
                yield return null;
            }
            suckOn = false;
            if (Contact != null) Contact.enabled = !hidden;
            Anim.Play(true, "Suck End", "Fly", "Idle");
            vel = new Vector2(0f, SuckEndVy);
            yield return new WaitForSeconds(SuckEndTime);
        }

        private void ApplySuck(float dt)
        {
            HeroController h = HeroController.instance;
            if (h == null || grip.Active || hidden || Dead || !HeroGrip.HeroFree(h)) return;
            Vector2 m = MouthPoint;
            Vector2 hp = h.transform.position;
            float ahead = (hp.x - m.x) * Dir;
            if (ahead < -0.5f || ahead > SuckLength) return;
            if (Mathf.Abs(hp.y - m.y) > SuckBaseHalfH + Mathf.Max(0f, ahead) * SuckSpread) return;
            Vector2 to = m - hp;
            float d = to.magnitude;
            if (d < 0.05f) return;
            Vector2 dir = to / d;
            // No pull through terrain.
            RaycastHit2D los = Physics2D.Raycast(hp, dir, d, TerrainMask);
            if (los.collider != null && los.distance > 0f) return;
            float step = Mathf.Min(pullSpeed * dt, d);
            RaycastHit2D wall = Physics2D.Raycast(hp, dir, step + 0.45f, TerrainMask);
            if (wall.collider != null && wall.distance > 0f) step = Mathf.Max(0f, wall.distance - 0.45f);
            if (step <= 0f) return;
            // Called from FixedUpdate: move the hero's body (the transform follows after the physics step).
            Rigidbody2D rb = h.GetComponent<Rigidbody2D>();
            if (rb != null) rb.position = rb.position + dir * step;
            else h.transform.position += new Vector3(dir.x * step, dir.y * step, 0f);
        }

        private bool TryCapture()
        {
            HeroController h = HeroController.instance;
            if (h == null || !HeroGrip.HeroFree(h)) return false;
            if (Vector2.Distance(h.transform.position, MouthPoint) > CaptureRadius) return false;
            return grip.Capture(h);
        }

        private static int TotalHealth(PlayerData pd) { return pd == null ? 0 : pd.health + pd.healthBlue; }

        private IEnumerator Swallowed()
        {
            suckOn = false;
            stunAllowed = false;
            if (Contact != null) Contact.enabled = false;
            HeroController h = HeroController.instance;
            PlayerData pd = PlayerData.instance;
            int struggle = StruggleHp, chomps = 0;
            float t0 = Time.time;
            float nextChomp = t0 + ChompTime;
            float struggleReady = t0 + StruggleCooldown;
            float nextAttack = t0 + 0.2f;
            bool critical = false;
            Anim.Play(true, "Swallow", "Capture", "Chew", "Idle");
            try
            {
                while (grip.Captured && !Dead)
                {
                    grip.Beat();
                    float now = Time.time;
                    vel *= Decay(0.9f);
                    if (Time.timeScale > 0f && h != null)
                    {
                        InputHandler ih = InputHandler.Instance;
                        HeroActions a = ih != null ? ih.inputActions : null;
                        if (a != null)
                        {
                            // Struggle: any jump / direction press wiggles him and lowers Struggle HP.
                            if (now >= struggleReady && (a.jump.WasPressed || a.up.WasPressed || a.down.WasPressed
                                                         || a.left.WasPressed || a.right.WasPressed))
                            {
                                struggle--;
                                vel += new Vector2(Random.Range(-StruggleVx, StruggleVx), Random.Range(-StruggleVy, StruggleVy));
                                Anim.Play(true, "Struggle", "Swallow", "Idle");
                            }
                            // Struggle Attack: full nail damage from inside (SOUL is granted by EnemyBase.Hit).
                            if (a.attack.WasPressed && now >= nextAttack)
                            {
                                nextAttack = now + Mathf.Max(0.2f, h.ATTACK_COOLDOWN_TIME);
                                StruggleAttack(h, pd);
                                if (Dead) yield break;
                            }
                        }
                    }
                    if (now >= nextChomp)
                    {
                        if (TotalHealth(pd) <= CriticalHealth) { critical = true; break; }
                        // TakeHealth (not TakeDamage): no i-frames/knockback while hidden, never lethal here because
                        // total health stays above CriticalHealth; the lethal path is the Final Chomp after release.
                        h.TakeHealth(ChompDamage);
                        chomps++;
                        BossFx.Shake(BossFx.ShakeAverage);
                        Anim.Play(true, "Chomp", "Swallow", "Idle");
                        nextChomp = now + ChompTime / ChompSlow;
                        if (TotalHealth(pd) <= CriticalHealth) { critical = true; break; }
                    }
                    if (struggle <= 0 && chomps >= 2) break;
                    if (now - t0 > CaptureMaxTime) break;
                    if (Arena != null)
                    {
                        Vector2 c = Centre;
                        if (c.y < Arena.WaterY + BodySize.y * 0.5f && vel.y < 0f) vel.y = 0f;
                    }
                    yield return null;
                }
                if (!grip.Captured || Dead) yield break;

                // Spit Hornet: turn toward the arena centre and eject her from the spit point.
                SetFacing(Arena == null || Arena.XCentre >= Centre.x);
                Anim.Play(true, "Spit Hornet Antic", "Spit Antic", "Idle");
                float end = Time.time + SpitHeroAntic;
                while (Time.time < end && grip.Captured)
                {
                    grip.Beat();
                    vel *= Decay(0.85f);
                    yield return null;
                }
                Anim.Play(true, "Spit Hornet", "Spit", "Idle");
                // REVIEW_AI: the spit point is ~0.7 u outside the body trigger, inside HeroBox reach: without a grace
                // window the re-enabled contact damage hit her in the same physics step as the eject.
                ContactSuppressedUntil = Time.time + SpitContactGrace;
                grip.Release(SafeSpitPoint(), FacingRight, critical ? FinalChompDamage : 0, gameObject);
            }
            finally
            {
                if (grip.Captured) { ContactSuppressedUntil = Time.time + SpitContactGrace; grip.Release(SafeSpitPoint(), FacingRight, 0, gameObject); }
                if (Contact != null) Contact.enabled = !hidden && !Dead;
            }
            nextIdle = IdleAfterSpitHero;
            yield return Hold(0.3f, "Spit Hornet", "Fly", "Idle");
        }

        private void StruggleAttack(HeroController h, PlayerData pd)
        {
            int dmg = pd != null ? Mathf.Max(1, pd.nailDamage) : 5;
            float mult = pd != null && pd.equippedCharm_25 ? 1.5f : 1f; // Unbreakable/Fragile Strength
            HitInstance hit = new HitInstance();
            hit.Source = h != null ? h.gameObject : gameObject;
            hit.AttackType = AttackTypes.Nail;
            hit.DamageDealt = dmg;
            hit.Multiplier = mult;
            hit.MagnitudeMultiplier = 1f;
            hit.Direction = FacingRight ? 180f : 0f;
            hit.IgnoreInvulnerable = false;
            Hit(hit);
        }

        /// <summary>Just outside the mouth, never inside terrain.</summary>
        private Vector2 SafeSpitPoint()
        {
            Vector2 c = Centre;
            Vector2 m = MouthPoint + new Vector2(Dir * 0.6f, 0f);
            RaycastHit2D r = Physics2D.Linecast(c, m, TerrainMask);
            if (r.collider != null && r.distance > 0f) m = r.point - (m - c).normalized * 0.6f;
            if (Physics2D.OverlapPoint(m, TerrainMask) != null) m = c;
            return m;
        }

        // =====================================================================================
        // C. Dive / submerge (+ stagger result)
        // =====================================================================================

        private IEnumerator DiveRoutine(bool stunned)
        {
            stunAllowed = false;
            if (!stunned)
            {
                FaceHero();
                yield return Hold(DiveAntic, "Antic", "Dive Antic");
                Anim.Play(true, "Dive", "Fall", "Idle");
                vel = new Vector2(DiveVx * Dir, DiveVy);
                clampX = true;
                float t0 = Time.time;
                while (Centre.y >= Arena.WaterY && Time.time - t0 < 4f)
                {
                    vel.y = Mathf.MoveTowards(vel.y, DiveTargetVy, DiveAccel * 60f * Time.deltaTime);
                    yield return null;
                }
            }
            yield return Underwater(stunned);
        }

        private IEnumerator Underwater(bool stunned)
        {
            stunAllowed = false;
            // Splash In: big splash + shake, 0.25 s.
            BossFx.Shake(BossFx.ShakeBig);
            BossFx.Marker("Swamp Shaman Splash", new Vector2(Centre.x, Arena.WaterY + 0.5f), new Vector2(3f, 1.5f),
                          new Color(0.5f, 0.6f, 0.3f, 0.6f), 0.6f, transform.parent);
            gravity = 0f;
            vel = Vector2.zero;
            SetHidden(true);
            yield return new WaitForSeconds(SplashTime);
            Teleport(new Vector2(Arena.XCentre, Arena.HideY));
            if (stunned) yield return new WaitForSeconds(StunPause);

            string choice = under.Next();
            if (choice == "SUMMON")
            {
                bool trap = Random.value < 0.5f; // "Summon Trap?" 50/50
                yield return new WaitForSeconds(SummonDelay);
                SummonCrew();
                yield return new WaitForSeconds(SummonTrapDelay);
                if (trap) FireTrap(false);
                yield return new WaitForSeconds(SummonRiseDelay);
            }
            else if (choice == "TRAP")
            {
                FireTrap(false);
                yield return new WaitForSeconds(TrapRiseDelay);
            }
            else yield return new WaitForSeconds(FinishedDelay);
            yield return DiveUp();
        }

        private IEnumerator DiveUp()
        {
            float x;
            if (DiveUpHeroRelative)
            {
                x = Arena.XCentre;
                for (int i = 0; i < 10; i++)
                {
                    float c = HeroPos.x + (Random.value < 0.5f ? -1f : 1f) * Random.Range(3f, 10f);
                    if (c >= Arena.XMin && c <= Arena.XMax) { x = c; break; }
                }
            }
            else x = Random.Range(Arena.XMin, Arena.XMax);
            Teleport(new Vector2(x, Arena.HideY));
            yield return Rumble(x, RiseTelegraph);
            yield return BurstOut(x);
        }

        /// <summary>Water-antic telegraph at the surface + rumble.</summary>
        private IEnumerator Rumble(float x, float t)
        {
            BossFx.Marker("Swamp Shaman Water Antic", new Vector2(x, Arena.WaterY + 0.3f), new Vector2(3.5f, 0.6f),
                          new Color(0.55f, 0.7f, 0.3f, 0.7f), t, transform.parent);
            float end = Time.time + t, nextShake = 0f;
            while (Time.time < end)
            {
                if (Time.time >= nextShake) { BossFx.Shake(BossFx.ShakeSmall); nextShake = Time.time + 0.4f; }
                yield return null;
            }
        }

        /// <summary>Entry Dive / Dive Up: bursts out at vy 80 (decelerates x0.9 per frame), vulnerable after 0.5 s.
        /// Contact damage is on while rising.</summary>
        private IEnumerator BurstOut(float x)
        {
            Teleport(new Vector2(x, Arena.HideY));
            SetHidden(false);
            Invulnerable = true;
            if (Contact != null) Contact.enabled = true;
            clampX = true;
            FaceHero();
            Anim.Play(true, "Dive Up", "Rise", "Fly", "Idle");
            BossFx.Shake(BossFx.ShakeBig);
            BossFx.Marker("Swamp Shaman Splash", new Vector2(x, Arena.WaterY + 0.5f), new Vector2(3f, 1.5f),
                          new Color(0.5f, 0.6f, 0.3f, 0.6f), 0.6f, transform.parent);
            vel = new Vector2(0f, RiseVy);
            float vulnAt = Time.time + RiseInvuln;
            while (true)
            {
                vel.y *= Decay(RiseDecel);
                vel.x = 0f;
                if (Time.time >= vulnAt) Invulnerable = false;
                if (vel.y < 1.5f && Time.time >= vulnAt) break;
                yield return null;
            }
            Invulnerable = false;
            vel = Vector2.zero;
            Anim.Play("Fly", "Idle");
        }

        private IEnumerator Stun()
        {
            stunAllowed = false;
            suckOn = false;
            if (Contact != null) Contact.enabled = !hidden;
            Anim.Play(true, "Stun", "Stun Air", "Idle");
            BossFx.Shake(BossFx.ShakeAverage);
            float away = Side;
            vel = new Vector2(StunVx * away, StunVy);
            gravity = StunGravity;
            clampX = true;
            bool bounced = false;
            float t0 = Time.time;
            while (true)
            {
                float dt = Time.deltaTime;
                if (!bounced && vel.y < 0f && (GroundBelow(Mathf.Abs(vel.y) * dt + 0.15f) || Time.time - t0 >= StunAirTimeout))
                {
                    bounced = true;
                    BossFx.Shake(BossFx.ShakeAverage);
                    Anim.Play(true, "Stun Bounce", "Stun", "Idle");
                    vel = new Vector2(StunVx * away, StunVy);
                }
                if (Centre.y < Arena.WaterY || Time.time - t0 > 5f) break;
                yield return null;
            }
            gravity = 0f;
            yield return Underwater(true);
        }

        private void SummonCrew()
        {
            crew.RemoveAll(e => e == null || e.Dead);
            if (crew.Count >= MaxCrewAlive) return;
            // [FSM] Boss Summon Crew: 25% both Stilkin, 25% both Trappers, 50% one of each.
            const string a1 = "Swamp Muckman", a2 = "Swamp Muckman Tall";
            float r = Random.value;
            string left, right;
            if (r < 0.25f) { left = a1; right = a1; }
            else if (r < 0.5f) { left = a2; right = a2; }
            else if (Random.value < 0.5f) { left = a1; right = a2; }
            else { left = a2; right = a1; }
            SpawnCrew(left, Arena.MapX(Random.Range(50f, 57f)));
            SpawnCrew(right, Arena.MapX(Random.Range(64f, 72f)));
        }

        private void SpawnCrew(string type, float x)
        {
            summonCount++;
            EnemySpawn s = new EnemySpawn
            {
                Type = type,
                X = x,
                Y = Arena.WaterY + 0.2f,
                FacingRight = x < Arena.XCentre,
                Wave = SummonWave,
                Path = "BW Groal Summon/" + summonCount
            };
            EnemyBase e = EnemyRegistry.Spawn(s);
            if (e == null) return;
            if (transform.parent != null) e.transform.SetParent(transform.parent, true);
            crew.Add(e);
        }

        private void FireTrap(bool doubleSwing)
        {
            if (Trap != null) Trap.Fire(doubleSwing);
        }

        // =====================================================================================
        // D. Soul Roar (to phase 2) and E. Fireball volleys
        // =====================================================================================

        private IEnumerator SoulRoar()
        {
            stunAllowed = true;
            float side = Side, t0 = Time.time;
            Anim.Play("Fly", "Idle");
            while (Mathf.Abs(DxToHero) > SoulRoarDx && Time.time - t0 < 3f) // 3 s cap TUNE
            {
                FaceHero();
                ChaseTo(HeroPos.x + side * SoulRoarOffset, Arena.BuzzY, ChaseMaxV, IdleMaxVy, ChaseAccel);
                yield return null;
            }
            FaceHero();
            stunAllowed = false; // stun control stopped
            yield return Hold(SoulRoarAntic, "Fireball Roar", "Roar Antic", "Roar");
            Phase2 = true;
            BossFx.Shake(BossFx.ShakeBig);
            yield return Hold(SoulRoarTime, "Fireball Roar", "Roar");
            stunAllowed = true;
            yield return FireballCasts(3); // first volley is always 3 casts
        }

        private bool InFireballRange()
        {
            return Mathf.Abs(DxToHero) <= 22f && Mathf.Abs(DyToHero) <= 8f; // TUNE "Fireball Range"
        }

        private IEnumerator Fireball()
        {
            stunAllowed = true;
            float side = Side, t0 = Time.time;
            Anim.Play("Fly", "Idle");
            while (true)
            {
                FaceHero();
                ChaseTo(HeroPos.x + side * FireballOffset, Arena.BuzzY, ChaseMaxV, IdleMaxVy, ChaseAccel);
                float el = Time.time - t0;
                if (el >= AttackReady && InFireballRange()) break;
                if (el >= FireballCancel) yield break;
                yield return null;
            }
            BossFx.Shake(BossFx.ShakeSmall); // roar burst (no stun)
            yield return FireballCasts(Random.Range(2, 4));
        }

        private IEnumerator FireballCasts(int casts)
        {
            for (int i = 0; i < casts; i++)
            {
                FaceHero();
                Anim.Play(true, "Fireball Antic", "Antic");
                vel = new Vector2(-Dir * FireballBackV, 0f);
                float end = Time.time + FireballAntic;
                while (Time.time < end)
                {
                    float dt = Time.deltaTime;
                    vel.x *= Decay(0.9f);
                    float ty = Mathf.Max(HeroPos.y - 1f, Arena.WaterY + BodySize.y * 0.5f + 0.5f);
                    vel.y = Mathf.MoveTowards(vel.y, Mathf.Clamp((ty - Centre.y) * 3f, -6f, 6f), 40f * dt);
                    yield return null;
                }
                Anim.Play(true, "Fireball Shoot", "Fireball", "Idle");
                vel = new Vector2(Dir * FireballLunge, 0f);
                SpawnFireball();
                end = Time.time + FireballShootTime;
                while (Time.time < end)
                {
                    vel *= Decay(0.875f);
                    yield return null;
                }
            }
            yield return Hold(FireballEndTime, "Fireball Shoot End", "Fly", "Idle");
        }

        private void SpawnFireball()
        {
            Projectile p = Projectile.Spawn(FireballPoint, new Vector2(Dir * FireballSpeed, 0f), 0f, FireballRadius,
                FireballDamage, FireballActor, new Color(0.85f, 0.92f, 1f, 1f), FireballLife);
            if (p == null) return;
            if (transform.parent != null) p.transform.SetParent(transform.parent, true);
            WaterVanish w = p.gameObject.AddComponent<WaterVanish>();
            w.Arena = Arena;
        }
    }
}
