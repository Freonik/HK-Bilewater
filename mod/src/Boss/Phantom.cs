// Phantom, boss of the Exhaust Organ (Silksong `Organ_01`, `Boss Scene/Phantom`). Agent PHANTOM.
// Every number comes from /home/claude/research/phantom.md ([FSM] = hk-fsms Control_Phantom / Stun Control_Phantom /
// Death Control_Phantom; [W] = hollowknight.wiki Phantom; [GP] = gamepressure guide; [RK] = HP table). Values that are
// not in the research (tk2d clip lengths, hitbox sizes, gravity unit) are marked TUNE.
//
// Structure: one driver coroutine runs "states" (IEnumerators). A state ends by setting `next` (like a PlayMaker
// transition); global events (STUN, FINAL BLOCK, hero death) stop everything and restart the driver at a new state.
// Works with the placeholder actor (only "Idle"): every clip wait falls back to a TUNE length, attack hitboxes are drawn
// as faint boxes while active, and antics tint the body.
//
// Facing: Silksong art faces LEFT, so PlayMaker "SetVelocityByScale(speed)" = vx = -speed * Dir here (negative speed = forward).
using System;
using System.Collections;
using Bilewater.Actors;
using Bilewater.Pack;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Bilewater.Boss
{
    public class Phantom : EnemyBase
    {
        public const string ActorName = "Phantom";

        // ---- stats ----
        public const int BaseHp = 650;                    // [RK]
        public const float DragoonFraction = 0.7f;         // [FSM] Dragoon HP = HP x 0.7 (455)
        public const float RageFraction = 0.5f;            // [FSM] Rage HP = Dragoon HP x 0.5 (227)
        public const int FailHealHp = 60;                  // [FSM] Fail Hit: SetHP 60 (scaled by BossHpScale here)
        public const int MinHp = -1000;                    // [W] HP can drop to -1000 at minimum
        public const int StunHitMax = 16;                  // [FSM] compared before adding -> 17th hit staggers ([W] 17)
        public static readonly Vector2 BodySize = new Vector2(1.2f, 2.6f); // TUNE (art size unknown)
        public const float BodyCentreY = 1.3f;             // TUNE: body centre above the feet
        public const float PinHeight = 0.9f;               // TUNE: pin spawn height above the feet (hits a standing Knight)

        // ---- physics [FSM vars] ----
        public const float GravityScaleSs = 2.5f;          // [FSM] "Gravity"
        public const float GravityUnit = 60f;              // TUNE: "gravity 1" = 60 u/s^2 (Groal port / enemies agent convention)
        public const float JumpVy = 50f, JumpXMul = 1.5f, JumpMinDx = 5f;
        public const float EvadeSpeed = 22f, EvadeTime = 0.2f;
        public const float RunSpeed = 12f, RunAwayTime = 0.5f, RunAwayWallDist = 4f, RunToTime = 0.75f, RunToClose = 5.5f;
        public const float LungeSpeed = 60f;
        public const float PinSpeed = 46f, PinFlyTime = 0.2f, PinPullWait = 0.35f, ThunkHold = 0.35f;
        public const float GDashSpeed = 50f, GDashMax = 0.35f, ADashSpeed = 50f, ADashMax = 0.25f, CatchDist = 1f;
        public const float CloseRange = 7f, ParryAirRange = 5f;
        public const float CounterTime = 0.6f, ParryBlockSlide = 10f, ParrySwipeTime = 0.33f, ParryStabTime = 0.125f;
        public const float SwipeThruTime = 0.05f, StabbingTime = 0.15f;
        public const float IdleTime = 0.7f, StartPause = 1f;
        public const float DragoonAnticTime = 0.1f, DragoonVx = 10f, DragoonVy = 100f, DragoonAwayTime = 0.25f;
        public const float DragoonXRand = 4f, DragoonBlastTime = 0.75f;
        public const float DropNormal = 0.85f, DropRage = 0.6f, DropPhase = 0.9f;
        public const int RageJumpsMax = 5;
        public const float RoarTime = 1f, FogInTime = 0.2f, TeleMinHero = 6.5f, TeleMinSelf = 5f, TeleAirMinHero = 4f;
        public const float StunVx = 10f, StunVy = 25f, StunTime = 1.5f, StunHitCut = 0.25f;
        public const float ParryWindow = 6f;               // [FSM] 1.5 s at timeScale 0.25 = 6 s real time (no time scaling here)
        public const float FinalFogFade = 5f;
        /// <summary>Hard cap of the final-parry hero lock. The lock legitimately lasts up to ~17 s (clash 3.5 s + parry
        /// window 6 s + death sequence 7.4 s, longer with real clip lengths); the old 15 s cap gave control back in the
        /// middle of the death steam after a late parry. The heartbeat watchdog still catches a dead owner in 0.5 s.</summary>
        public const float LockCap = 30f;

        // ---- clip length fallbacks (tk2d data not in the research) TUNE ----
        public const float TJumpAntic = 0.3f, TLand = 0.2f, TEvadeAntic = 0.25f, TEvadeRecover = 0.25f;
        public const float TParryAntic = 0.35f, TParryEnd = 0.25f, TParryHit = 0.3f, TParryMiss = 0.3f;
        public const float TStabAntic = 0.35f, TStab1 = 0.15f, TStab2 = 0.12f, TStab3 = 0.15f, TStabRecover = 0.35f, TStabToEvade = 0.15f;
        public const float TRunAntic = 0.1f, TThrowAntic = 0.45f, TThrowPull = 0.2f, TAirThrowAntic = 0.3f, TCatch = 0.2f;
        public const float TCatchStab1 = 0.1f, TCatchStab2 = 0.15f, TCatchStab3 = 0.3f;
        public const float TDragoonLand = 0.5f, TRecover = 0.4f, TRageRoar = 0.4f, TTeleOut = 0.3f, TTeleIn = 0.3f;
        public const float TStunRecover = 0.5f, TFinalParryHit = 0.4f, TStunAirMax = 2f, TLaunchMax = 0.5f;

        // ---- damage TUNE ([GP]: one mask per attack) ----
        public const int HitDamage = 1;
        public const int SwipeDamage = 2;                  // UNCERTAIN: multi-wound + DamageHeroDirectly(1) in Silksong
        public const int DragoonDamage = 1;
        // ---- hitbox sizes TUNE ----
        public static readonly Vector2 StabBox = new Vector2(3.2f, 1.2f);
        public static readonly Vector2 ParryStabBox = new Vector2(3.6f, 1.2f);
        public static readonly Vector2 CatchBox = new Vector2(3.2f, 1.4f);
        public static readonly Vector2 SwipeBox = new Vector2(4.6f, 2.8f);
        public static readonly Vector2 DragoonDownBox = new Vector2(2.4f, 22f);
        public static readonly Vector2 DragoonBlastBox = new Vector2(6f, 2.4f);
        public const float BlastTime = 0.3f;

        // ---- wiring ----
        public PhantomArena Arena;
        public bool Claimed { get; private set; }
        public bool InFight { get; private set; }
        public bool FinalPhase { get { return finalPhase; } }
        public int TrueHp { get { return hpTrue; } }
        /// <summary>Raised when the death sequence has finished (after the hero got control back).</summary>
        public event Action DefeatSequenceDone;

        private Transform partsRoot;
        private PhantomHitbox hitStab1, hitStab2, hitParryStab, hitCatch, hitSwipe, hitDragoonDown, hitDragoonBlast;
        private PhantomPin pin;
        private PhantomVisual focus, finalFog;
        private readonly HeroGrip grip = new HeroGrip();

        // ---- FSM variables ----
        private int hpTrue, dragoonHp, rageHp;
        private bool finalPhase, didRage, raging, forcePhaseThrow, ran, willAThrow, willParry;
        private float aThrowY, dropTime = DropPhase, dragoonY = float.NaN, pinAngle;
        private int rageJumps;
        private int stunHits;
        private bool stunAllowed, stunned;
        private bool contactOn = true, hidden;
        private bool tookDamage, blockedHit, inCounter, inFinalParry;
        private bool heroDeadHandled, started;
        private Color tint = Color.white;
        private float tintAmount;
        private float baseGravityScale = 1f;

        private IEnumerator next;

        private readonly RandomPicker dragoonPick = new RandomPicker(new[] { "DRAGOON", "FINISHED" }, new[] { 0.2f, 1f }, new[] { 1, 6 }, new[] { 6, 1 });
        private readonly RandomPicker phasePick = new RandomPicker(new[] { "PHASE", "FINISHED" }, new[] { 0.3f, 0.7f }, new[] { 2, 2 }, new[] { 4, 4 });
        private readonly RandomPicker closePick = new RandomPicker(new[] { "STAB COMBO", "PARRY", "EVADE", "RUN AWAY", "A THROW" },
            new[] { 0.8f, 1f, 0.5f, 0.5f, 0.7f }, new[] { 2, 1, 1, 1, 1 }, new[] { 5, 3, 6, 6, 5 });
        private readonly RandomPicker farPick = new RandomPicker(new[] { "RUN TO", "G THROW", "A THROW", "IDLE" },
            new[] { 1f, 1f, 1f, 1f }, new[] { 1, 2, 2, 1 }, new[] { 3, 3, 3, 5 });
        private readonly RandomPicker farFinalPick = new RandomPicker(new[] { "RUN TO", "G THROW", "A THROW" },
            new[] { 1f, 1f, 1f }, new[] { 1, 2, 2 }, new[] { 3, 3, 3 });
        private readonly RandomPicker runToCancelPick = new RandomPicker(new[] { "A THROW", "G THROW" }, new[] { 1f, 1f }, new[] { 1, 1 }, new[] { 1, 1 });
        private readonly RandomPicker phaseMovePick = new RandomPicker(new[] { "PHASE", "A THROW", "DRAGOON" },
            new[] { 0.5f, 0.3f, 0.2f }, new[] { 2, 1, 1 }, new[] { 2, 3, 4 });

        // =====================================================================================
        // Creation
        // =====================================================================================

        public static Phantom Create(EnemySpawn spawn)
        {
            if (spawn == null) spawn = new EnemySpawn { Type = ActorName };
            Phantom p = Create<Phantom>(spawn, ActorName, BodySize, 0f, new Color(0.78f, 0.8f, 0.86f, 1f), false);
            float scale = BossCatalog.BossHpScale();
            p.MaxHp = Mathf.Max(1, Mathf.RoundToInt(BaseHp * scale)); // boss HP uses BossHpScale, not EnemyHpScale
            p.Hp = p.MaxHp;
            p.hpTrue = p.MaxHp;
            p.dragoonHp = Mathf.FloorToInt(p.MaxHp * DragoonFraction);        // MultiplyIntByFloat, no round-up
            p.rageHp = Mathf.FloorToInt(p.dragoonHp * RageFraction);
            return p;
        }

        protected override void Configure()
        {
            MaxHp = BaseHp;
            ContactDamage = 1;   // [GP] one mask
            Geo = 0;             // the reward is given by PhantomBattle
            Heavy = true;        // TUNE: Silksong recoil speed 15 is not ported (velocity is owned by the states)
            Body.gravityScale = 0f;
            Body.isKinematic = true;
        }

        /// <summary>Called by PhantomBattle right after creation (or when it finds a core-spawned Phantom).</summary>
        public void Claim(PhantomArena arena, Transform parts)
        {
            Claimed = true;
            Arena = arena;
            partsRoot = parts;
            StopAllCoroutines();
            EnsureParts();
            GoDormant();
            started = true;
        }

        private void Start()
        {
            if (started) return;
            started = true;
            if (Arena == null) Arena = PhantomArena.Compute(PhantomBattle.CurrentLevel(), Spawn);
            partsRoot = transform.parent;
            EnsureParts();
            GoDormant();
            if (!Claimed) StartCoroutine(Standalone());
        }

        /// <summary>No battle controller (Phantom spawned outside Organ_01, e.g. debug): appear when the hero is close.</summary>
        private IEnumerator Standalone()
        {
            yield return new WaitForSeconds(1f);
            while (!Claimed)
            {
                if (HeroActive && Mathf.Abs(DxToHero) < 12f && Mathf.Abs(DyToHero) < 8f) break;
                yield return null;
            }
            if (Claimed) yield break;
            Appear();
        }

        private void EnsureParts()
        {
            if (hitStab1 != null) return;
            bool show = Anim != null && Anim.Actor != null && Anim.Actor.IsPlaceholder;
            Color c = new Color(1f, 0.35f, 0.3f, 0.35f);
            hitStab1 = PhantomHitbox.Create("Hit Stab 1", partsRoot, StabBox, HitDamage, show, c);
            hitStab2 = PhantomHitbox.Create("Hit Stab 2", partsRoot, StabBox, HitDamage, show, c);
            hitParryStab = PhantomHitbox.Create("Hit ParryStab", partsRoot, ParryStabBox, HitDamage, show, c);
            hitCatch = PhantomHitbox.Create("Catch Hit Stab", partsRoot, CatchBox, HitDamage, show, c);
            hitSwipe = PhantomHitbox.Create("Parry Swipe", partsRoot, SwipeBox, SwipeDamage, true, new Color(1f, 1f, 1f, 0.45f));
            hitDragoonDown = PhantomHitbox.Create("Dragoon Down", partsRoot, DragoonDownBox, DragoonDamage, true, new Color(0.9f, 0.9f, 1f, 0.5f));
            hitDragoonBlast = PhantomHitbox.Create("Dragoon Blast", partsRoot, DragoonBlastBox, DragoonDamage, true, new Color(0.9f, 0.9f, 1f, 0.4f));
            pin = PhantomPin.Create(partsRoot);
        }

        private void AllHitboxesOff()
        {
            PhantomHitbox[] all = { hitStab1, hitStab2, hitParryStab, hitCatch, hitSwipe, hitDragoonDown, hitDragoonBlast };
            foreach (PhantomHitbox h in all) if (h != null) h.Off();
        }

        // =====================================================================================
        // Small helpers
        // =====================================================================================

        private float GravityScaleFor(float effective)
        {
            float g = Mathf.Abs(Physics2D.gravity.y);
            return g < 0.01f ? 1f : effective / g;
        }

        private void GravityOn() { Body.gravityScale = baseGravityScale; }
        private void GravityOff() { Body.gravityScale = 0f; }
        private void Kinematic(bool k)
        {
            Body.isKinematic = k;
            if (k) Body.velocity = Vector2.zero;
        }

        private Vector2 Vel { get { return Body.velocity; } set { Body.velocity = value; } }
        /// <summary>PlayMaker SetVelocityByScale for left-facing art: negative speed = forward.</summary>
        private void ByScale(float speed) { Vel = new Vector2(-speed * Dir, Vel.y); }
        private void ByScale(float speed, float vy) { Vel = new Vector2(-speed * Dir, vy); }
        private static float Decay(float perFrame) { return Mathf.Pow(perFrame, Time.deltaTime * 60f); }
        private void DecelX(float perFrame) { Vel = new Vector2(Vel.x * Decay(perFrame), Vel.y); }
        private void DecelXY(float perFrame) { Vel = Vel * Decay(perFrame); }

        private float Clip(float fallback, params string[] names)
        {
            float len = Anim.Play(true, names);
            return len > 0.01f ? len : fallback;
        }

        private void Tint(Color c, float amount) { tint = c; tintAmount = amount; }
        private void NoTint() { tintAmount = 0f; }

        private void SetInv(bool inv) { Invulnerable = inv; }

        private void SetContact(bool on)
        {
            contactOn = on;
            if (Contact != null) Contact.enabled = contactOn && !hidden && !Dead;
        }

        private void SetHidden(bool h)
        {
            hidden = h;
            if (Sprite != null) Sprite.enabled = !h;
            if (Box != null) Box.enabled = !h;
            if (h) Kinematic(true);
            if (Contact != null) Contact.enabled = contactOn && !h && !Dead;
        }

        private void Teleport(Vector2 feet)
        {
            transform.position = new Vector3(feet.x, feet.y, transform.position.z);
            Body.position = feet;
        }

        private Vector2 Centre { get { return Pos + new Vector2(0f, BodyCentreY); } }
        private Vector2 Front(Vector2 box) { return Pos + new Vector2(Dir * (BodySize.x * 0.5f + box.x * 0.5f - 0.4f), box.y * 0.5f); }
        private void FaceAway() { SetFacing(DxToHero < 0f); }
        private void FaceVelocity() { if (Mathf.Abs(Vel.x) > 0.01f) SetFacing(Vel.x > 0f); }
        private bool FacingHeroNow { get { return (DxToHero >= 0f) == FacingRight; } }

        private bool WallInDir(float sign, float dist)
        {
            Bounds b = Box.bounds;
            Vector2 origin = new Vector2(b.center.x, b.min.y + b.size.y * 0.5f);
            return Physics2D.Raycast(origin, new Vector2(sign, 0f), b.extents.x + dist, TerrainMask).collider != null;
        }

        private bool OnGround { get { return Box != null && Box.enabled && Grounded && Vel.y <= 0.5f; } }

        private float HeroX { get { return HeroPos.x; } }

        private IEnumerator Wait(float t)
        {
            float end = Time.time + t;
            while (Time.time < end) yield return null;
        }

        // =====================================================================================
        // Driver
        // =====================================================================================

        private IEnumerator Driver()
        {
            while (true)
            {
                IEnumerator s = next;
                next = null;
                if (s == null) s = ToIdle();
                yield return StartCoroutine(s);
                if (Dead) yield break;
            }
        }

        /// <summary>Global transition (PlayMaker "from any state"): stops the current state and runs `s`.</summary>
        private void Go(IEnumerator s)
        {
            StopAllCoroutines();
            CleanupState();
            next = s;
            StartCoroutine(Driver());
        }

        /// <summary>Things PlayMaker resets on state exit ("resetOnExit") or that a cut state must not leave behind.</summary>
        private void CleanupState()
        {
            AllHitboxesOff();
            inCounter = false;
            NoTint();
            if (focus != null) { Destroy(focus.gameObject); focus = null; }
        }

        // =====================================================================================
        // Unity loop
        // =====================================================================================

        private void Update()
        {
            if (grip.Active && (grip.HeartbeatLost || Time.time - grip.Since > LockCap))
            {
                Modding.Logger.LogWarn("[Bilewater] Phantom: hero lock lost its owner, restoring the hero.");
                grip.RestoreAll();
            }
            if (Dead) return;
            if (InFight && !heroDeadHandled)
            {
                HeroController h = HeroController.instance;
                if (h != null && h.cState.dead) OnHeroDied();
            }
            // Safety: never stay below the arena (fell through a gap in the pack terrain).
            if (InFight && !hidden && Arena != null && Pos.y < Arena.FloorY - 6f)
            {
                Teleport(new Vector2(Mathf.Clamp(Pos.x, Arena.LeftX, Arena.RightX), Arena.FloorY + 0.2f));
                Vel = Vector2.zero;
            }
        }

        protected override void LateUpdate()
        {
            base.LateUpdate();
            if (!Dead && Sprite != null && tintAmount > 0f) Sprite.color = Color.Lerp(Sprite.color, tint, tintAmount);
            // Melee hitboxes ride along with the body (they are not children, see PhantomParts.cs).
            if (hitStab1 != null)
            {
                hitStab1.Follow(Front(StabBox));
                hitStab2.Follow(Front(StabBox));
                hitParryStab.Follow(Front(ParryStabBox));
                hitCatch.Follow(Front(CatchBox));
            }
        }

        private void OnDisable()
        {
            grip.RestoreAll();
            AllHitboxesOff();
            if (pin != null) pin.Hide();
        }

        private void OnDestroy()
        {
            grip.RestoreAll();
            PhantomHitbox[] all = { hitStab1, hitStab2, hitParryStab, hitCatch, hitSwipe, hitDragoonDown, hitDragoonBlast };
            foreach (PhantomHitbox h in all) if (h != null) Destroy(h.gameObject);
            if (pin != null) Destroy(pin.gameObject);
            if (focus != null) Destroy(focus.gameObject);
            if (finalFog != null) Destroy(finalFog.gameObject);
        }

        // =====================================================================================
        // Hits, stagger, final block
        // =====================================================================================

        protected override void OnHit(HitInstance hit, int damage)
        {
            // EnemyBase already did Hp -= damage. Phantom never dies from damage: 0 HP starts the final phase
            // (Death Control "ZERO HP" -> Final Phase = true) and HP may go negative ([W]).
            hpTrue = Mathf.Max(MinHp, hpTrue - damage);
            Hp = Mathf.Max(1, hpTrue);
            tookDamage = true;
            if (hpTrue <= 0 && !finalPhase && InFight)
            {
                finalPhase = true;
                Modding.Logger.Log("[Bilewater] Phantom at 0 HP: final phase (next blocked hit starts the final parry).");
            }
            // Stun Control: hits during STUN CONTROL STOP still count; the check happens before the hit is added.
            if (!stunned && InFight && !inFinalParry)
            {
                if (stunAllowed && stunHits >= StunHitMax) { stunHits = 0; Go(Stun()); }
                else stunHits++;
            }
        }

        protected override void OnBlocked(HitInstance hit)
        {
            if (Dead || !InFight || inFinalParry) return;
            HeroController h = HeroController.instance;
            if (h == null || h.cState.dead) return;
            if (finalPhase) { Go(FinalParry()); return; }   // Death Control: BLOCKED HIT -> FINAL BLOCK (any state)
            if (inCounter) blockedHit = true;               // Counter Stance: BLOCKED HIT -> Parry Block
        }

        // =====================================================================================
        // Dormant / appear / hero death
        // =====================================================================================

        private void GoDormant()
        {
            InFight = false;
            stunAllowed = false;
            baseGravityScale = GravityScaleFor(GravityScaleSs * GravityUnit);
            SetHidden(true);
            SetInv(true);
            Anim.Play("Dead", "Idle");
        }

        /// <summary>[FSM] Dormant -> PHANTOM START -> Appear (Tele In) -> Start Pause 1 s -> To Idle.</summary>
        public void Appear()
        {
            if (Dead || InFight) return;
            InFight = true;
            stunAllowed = true;
            Go(AppearState());
        }

        private IEnumerator AppearState()
        {
            SetHidden(false);
            SetInv(false);
            SetContact(true);
            Kinematic(false);
            GravityOn();
            FaceHero();
            yield return Wait(Clip(TTeleIn, "Tele In", "Idle"));
            Anim.Play("Idle");
            tookDamage = false;
            float end = Time.time + StartPause;
            while (Time.time < end && !tookDamage) yield return null;
            next = ToIdle();
        }

        public void OnHeroDied()
        {
            if (heroDeadHandled || Dead) return;
            heroDeadHandled = true;
            grip.RestoreAll();
            if (!InFight && !inFinalParry) return; // still dormant (intro): stay hidden
            Go(HornetDead());
        }

        private IEnumerator HornetDead()
        {
            InFight = false;
            stunAllowed = false;
            if (pin != null) pin.Hide();
            if (hidden) { SetHidden(false); Kinematic(false); GravityOn(); }
            if (inFinalParry) { inFinalParry = false; }
            FaceAway();          // FaceObjectV2 spriteFacesRight=true
            Anim.Play(true, "Idle");
            while (true)
            {
                Vel = new Vector2(0f, Vel.y);
                yield return null;
            }
        }

        // =====================================================================================
        // Main loop: To Idle -> Final Phase? -> Rage? -> Dragoon? -> Phase? -> Range Check
        // =====================================================================================

        private IEnumerator ToIdle()
        {
            Vel = new Vector2(0f, Vel.y);
            HeroController h = HeroController.instance;
            if (h != null && h.cState.dead) { next = HornetDead(); yield break; }
            if (finalPhase) SetInv(true);                                                  // Final Phase?
            if (!didRage && !raging && hpTrue < rageHp) { next = DragoonRage(); yield break; } // Rage?
            if (hpTrue <= dragoonHp && dragoonPick.Next() == "DRAGOON")                    // Dragoon?
            {
                dropTime = DropNormal;
                next = DragoonAntic();
                yield break;
            }
            if (finalPhase || forcePhaseThrow || (didRage && phasePick.Next() == "PHASE")) // Phase?
            {
                next = PhaseAntic();
                yield break;
            }
            next = RangeCheck();
        }

        private IEnumerator RangeCheck()
        {
            if (Mathf.Abs(DxToHero) <= CloseRange) next = CloseRangeState();
            else next = FarRangeState();
            yield break;
        }

        private IEnumerator CloseRangeState()
        {
            switch (closePick.Next())
            {
                case "STAB COMBO": next = StabAntic(); break;
                case "PARRY": next = ParryAntic(); break;
                case "EVADE": next = EvadeAntic(); break;
                case "RUN AWAY": next = RunAwayAntic(); break;
                default: next = SetAThrow(); break;
            }
            yield break;
        }

        private IEnumerator FarRangeState()
        {
            string e = finalPhase ? farFinalPick.Next() : farPick.Next();
            switch (e)
            {
                case "RUN TO": next = RunToAntic(); break;
                case "G THROW": next = GThrowAntic(); break;
                case "A THROW": next = SetAThrow(); break;
                default: next = IdleState(); break;
            }
            yield break;
        }

        private IEnumerator IdleState()
        {
            Vel = Vector2.zero;
            Anim.Play("Idle");
            tookDamage = false;
            float end = Time.time + IdleTime;
            while (Time.time < end && !tookDamage) yield return null;
            next = ToIdle();
        }

        // =====================================================================================
        // Flurry (Stab combo) and Retreat (Evade)
        // =====================================================================================

        private IEnumerator StabAntic()
        {
            FaceHero();
            ran = false;
            Vel = new Vector2(0f, Vel.y);
            Tint(new Color(1f, 0.9f, 0.55f, 1f), 0.5f);
            yield return Wait(Clip(TStabAntic, "Stab Antic"));
            NoTint();
            // Stab 1
            yield return Lunge(hitStab1, TStab1, "Stab 1");
            // Stab 2
            yield return DecelFor(0.75f, Clip(TStab2, "Stab 2"));
            // Stab 3
            yield return Lunge(hitStab2, TStab3, "Stab 3");
            // Stab Check: hero behind -> Retreat
            if (!FacingHeroNow)
            {
                FaceHero();
                yield return DecelFor(0.8f, Clip(TStabToEvade, "StabToEvade", "Evade Antic"));
                next = Evade();
                yield break;
            }
            // Stab 4, 5, 6
            yield return DecelFor(0.75f, Clip(TStab2, "Stab 2"));
            yield return Lunge(hitStab2, TStab3, "Stab 3");
            yield return DecelFor(0.75f, Clip(TStabRecover, "Stab Recover", "Idle"));
            Vel = new Vector2(0f, Vel.y);
            next = ToIdle();
        }

        private IEnumerator Lunge(PhantomHitbox hb, float fallback, params string[] clip)
        {
            float t = Clip(fallback, clip);
            ByScale(-LungeSpeed);
            hb.On(Front(StabBox), 0f);
            float end = Time.time + t;
            while (Time.time < end) { DecelX(0.825f); yield return null; }
            hb.Off();
        }

        private IEnumerator DecelFor(float perFrame, float t)
        {
            float end = Time.time + t;
            while (Time.time < end) { DecelX(perFrame); yield return null; }
        }

        private IEnumerator EvadeAntic()
        {
            FaceHero();
            Vel = new Vector2(0f, Vel.y);
            yield return Wait(Clip(TEvadeAntic, "Evade Antic"));
            next = Evade();
        }

        private IEnumerator Evade()
        {
            Anim.Play(true, "Evade");
            ByScale(EvadeSpeed);   // positive = backwards
            float end = Time.time + EvadeTime;
            while (Time.time < end)
            {
                ByScale(EvadeSpeed);
                if (WallInDir(-Dir, 0.15f)) { next = StabAntic(); yield break; } // hit a wall -> STAB COMBO
                yield return null;
            }
            Vel = new Vector2(0f, Vel.y);
            yield return Wait(Clip(TEvadeRecover, "Evade Recover", "Land"));
            next = ToIdle();
        }

        // =====================================================================================
        // Run Away / Run To
        // =====================================================================================

        private IEnumerator RunAwayAntic()
        {
            if (ran) { next = StabAntic(); yield break; }
            ran = true;
            yield return Wait(Clip(TRunAntic, "Run"));
            FaceAway();
            tookDamage = false;
            float end = Time.time + RunAwayTime;
            while (Time.time < end)
            {
                ByScale(-RunSpeed);
                if (WallInDir(Dir, RunAwayWallDist)) break;                 // RayCast2d 4 u ahead -> WALL
                if (tookDamage) { next = RangeCheck(); yield break; }
                yield return null;
            }
            next = ToIdle();
        }

        private IEnumerator RunToAntic()
        {
            if (ran) { next = RunToCancel(); yield break; }
            ran = true;
            yield return Wait(Clip(TRunAntic, "Run"));
            FaceHero();
            tookDamage = false;
            float end = Time.time + RunToTime;
            while (Time.time < end)
            {
                ByScale(-RunSpeed);
                if (Mathf.Abs(DxToHero) <= RunToClose) { next = CloseRangeState(); yield break; }
                if (tookDamage) { next = RangeCheck(); yield break; }
                yield return null;
            }
            next = ToIdle();
        }

        private IEnumerator RunToCancel()
        {
            ran = false;
            if (finalPhase) { next = RunToAntic(); yield break; }
            next = runToCancelPick.Next() == "A THROW" ? SetAThrow() : GThrowAntic();
        }

        // =====================================================================================
        // Pin Rush (ground throw)
        // =====================================================================================

        private bool GroundPinPastWall(float lo, float hi)
        {
            if (pin == null) return false;
            Vector2 p = pin.Pos;
            if (p.x < Arena.MapX(lo) || p.x > Arena.MapX(hi)) return true;
            // Robustness: the pack terrain may not match the FSM numbers exactly.
            Vector2 v = pin.Velocity;
            if (v.sqrMagnitude < 0.01f) return false;
            return Physics2D.Raycast(pin.Tip, v.normalized, v.magnitude * Time.deltaTime + 0.05f, TerrainMask).collider != null;
        }

        private IEnumerator GThrowAntic()
        {
            Vel = new Vector2(0f, Vel.y);
            FaceHero();
            Tint(new Color(1f, 0.9f, 0.55f, 1f), 0.5f);
            yield return Wait(Clip(TThrowAntic, "Throw Antic"));
            NoTint();
            // G Throw
            SetInv(false);
            stunAllowed = false;                                     // STUN CONTROL STOP
            Anim.Play(true, "Throw");
            pin.Throw(Pos + new Vector2(0f, PinHeight), new Vector2(PinSpeed * Dir, 0f));
            bool thunk = false;
            float end = Time.time + PinFlyTime;
            while (Time.time < end)
            {
                if (GroundPinPastWall(PhantomArena.SsGroundThunkL, PhantomArena.SsGroundThunkR)) { thunk = true; break; }
                yield return null;
            }
            if (thunk) yield return GThunk();
            yield return GPullWait();
        }

        private IEnumerator GThunk()
        {
            float x = Mathf.Clamp(pin.Pos.x, Arena.MapX(PhantomArena.SsGroundClampL), Arena.MapX(PhantomArena.SsGroundClampR));
            pin.Thunk(new Vector2(x, pin.Pos.y));
            BossFx.Shake(BossFx.ShakeSmall);  // EnemyKillShake
            yield break;
        }

        private IEnumerator GPullWait()
        {
            pin.SetDecel(0.85f);
            float end = Time.time + PinPullWait;
            while (Time.time < end)
            {
                if (!pin.Stuck && GroundPinPastWall(PhantomArena.SsPullThunkL, PhantomArena.SsPullThunkR))
                {
                    yield return GThunk();
                    end = Time.time + PinPullWait; // G Thunk -> G Pull Wait (re-entered)
                }
                yield return null;
            }
            // G Pull Antic
            pin.SetDecel(0.9f);
            yield return Wait(Clip(TThrowPull, "Throw Pull"));
            // G Dash
            Anim.Play(true, "Throw Dash");
            pin.SetDecel(0.85f);
            float pinX = pin.Pos.x;
            end = Time.time + GDashMax;
            while (Time.time < end)
            {
                ByScale(-GDashSpeed);
                if (Mathf.Abs(Pos.x - pinX) <= CatchDist) break;
                yield return null;
            }
            // Final Catch -> Catch Stab 1..3
            if (finalPhase) SetInv(true);
            Anim.Play(true, "Catch Stab");
            stunAllowed = true;                                      // STUN CONTROL START
            pin.Hide();
            float t1 = Time.time + TCatchStab1;
            while (Time.time < t1) { DecelX(0.9f); yield return null; }
            hitCatch.On(Front(CatchBox), 0f);
            float t2 = Time.time + TCatchStab2;
            while (Time.time < t2) { DecelX(0.85f); yield return null; }
            hitCatch.Off();
            float t3 = Time.time + TCatchStab3;
            while (Time.time < t3) { DecelX(0.75f); yield return null; }
            next = ToIdle();
        }

        // =====================================================================================
        // Aerial Pin Rush (jump, throw at the hero, dash to the pin) and the aerial parry
        // =====================================================================================

        private IEnumerator SetAThrow()
        {
            willAThrow = true;
            willParry = Random.value < 0.5f;
            aThrowY = Random.Range(Arena.MapY(PhantomArena.SsAThrowYMin), Arena.MapY(PhantomArena.SsAThrowYMax));
            // Jump Antic
            Vel = Vector2.zero;
            FaceHero();
            yield return Wait(Clip(TJumpAntic, "Jump Antic"));
            // Aim Jump (REDO while the target is closer than 5 u; capped)
            float jx = 0f;
            for (int i = 0; i < 50; i++)
            {
                jx = Random.Range(Arena.LeftX, Arena.RightX) - Pos.x;
                if (Mathf.Abs(jx) >= JumpMinDx * Arena.ScaleX) break;
            }
            jx *= JumpXMul;
            // Jump
            Kinematic(false);
            GravityOn();
            Anim.Play(true, "Jump");
            Vel = new Vector2(jx, JumpVy);
            FaceVelocity();
            yield return null;
            next = InAir();
        }

        private IEnumerator InAir()
        {
            float since = Time.time;
            float aThrowMin = Arena.MapY(PhantomArena.SsAThrowMinY);
            while (true)
            {
                bool falling = Vel.y < 0f;
                if (Time.time - since > 0.05f && OnGround) { next = Land(); yield break; }
                if (falling && willAThrow && Pos.y < aThrowY && Pos.y > aThrowMin) { next = ThrowLock(); yield break; }
                if (falling && willParry && DistToHero <= ParryAirRange) { next = ParryAntic(); yield break; }
                if (Time.time - since > 4f) { next = Land(); yield break; } // safety (never lands, e.g. stuck)
                yield return null;
            }
        }

        private IEnumerator Land()
        {
            Vel = Vector2.zero;
            GravityOn();
            yield return Wait(Clip(TLand, "Land"));
            next = ToIdle();
        }

        private IEnumerator ThrowLock()
        {
            Kinematic(false);
            FaceHero();
            Vector2 d = (HeroPos + new Vector2(0f, 0.5f)) - Centre;
            float ang = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;
            if (ang < 0f) ang += 360f;
            if (!FacingRight) ang = Mathf.Clamp(ang, 160f, 240f);          // Lock L
            else if (ang >= 270f) ang = Mathf.Clamp(ang, 300f, 360f);      // Lock R Low
            else ang = Mathf.Clamp(ang, 0f, 20f);                          // Lock R High
            pinAngle = ang;
            // A Throw Antic
            willAThrow = false;
            willParry = false;
            GravityOff();
            Tint(new Color(1f, 0.9f, 0.55f, 1f), 0.5f);
            float end = Time.time + Clip(TAirThrowAntic, "Air Throw Antic", "Throw Antic");
            while (Time.time < end) { DecelXY(0.75f); yield return null; }
            NoTint();
            // Flip? + A Throw
            Vel = Vector2.zero;
            SetInv(false);
            stunAllowed = false;                                           // STUN CONTROL STOP
            Anim.Play(true, "Air Throw", "Throw");
            Vector2 dir = new Vector2(Mathf.Cos(pinAngle * Mathf.Deg2Rad), Mathf.Sin(pinAngle * Mathf.Deg2Rad));
            pin.Throw(Centre - new Vector2(0f, 0.07f), dir * PinSpeed);
            bool thunk = false;
            end = Time.time + PinFlyTime;
            while (Time.time < end)
            {
                Vel = Vector2.zero;
                if (AirPinPastWall()) { thunk = true; break; }
                yield return null;
            }
            if (!thunk)
            {
                // A Pull Wait
                pin.SetDecel(0.85f);
                end = Time.time + PinPullWait;
                while (Time.time < end)
                {
                    Vel = Vector2.zero;
                    if (AirPinPastWall()) { thunk = true; break; }
                    yield return null;
                }
            }
            if (thunk)
            {
                // A Thunk: pin stops, shake, 0.35 s
                pin.Thunk(pin.Pos);
                BossFx.Shake(BossFx.ShakeSmall);
                yield return Wait(ThunkHold);
            }
            // A Pull Antic
            pin.SetDecel(0.9f);
            yield return Wait(Clip(TThrowPull, "Air Throw Pull", "Throw Pull"));
            // A Dash
            Anim.Play(true, "Air Throw Dash", "Throw Dash");
            float dashStopY = Arena.MapY(PhantomArena.SsADashStopY);
            end = Time.time + ADashMax;
            while (Time.time < end)
            {
                Vel = dir * ADashSpeed;
                if (Vector2.Distance(Centre, pin.Pos) <= CatchDist) break;
                if (Pos.y < dashStopY) break;
                yield return null;
            }
            // Final Catch 2 -> A Catch -> A Fall -> In Air
            if (finalPhase) SetInv(true);
            pin.Hide();
            stunAllowed = true;                                            // STUN CONTROL START
            end = Time.time + Clip(TCatch, "A Throw Grab", "Catch Stab");
            while (Time.time < end) { DecelXY(0.8f); yield return null; }
            GravityOn();
            Anim.Play(true, "Jump Fall", "Jump");
            next = InAir();
        }

        private bool AirPinPastWall()
        {
            Vector2 tip = pin.Tip;
            if (tip.x < Arena.MapX(PhantomArena.SsWallL) || tip.x > Arena.MapX(PhantomArena.SsWallR)) return true;
            if (tip.y < Arena.MapY(PhantomArena.SsAirThunkFloorY)) return true;
            Vector2 v = pin.Velocity;
            if (v.sqrMagnitude < 0.01f) return false;
            return Physics2D.Raycast(tip, v.normalized, v.magnitude * Time.deltaTime + 0.05f, TerrainMask).collider != null;
        }

        // =====================================================================================
        // Cross Stitch (parry stance + counter)
        // =====================================================================================

        private IEnumerator ParryAntic()
        {
            GravityOff();
            FaceHero();
            Tint(new Color(0.7f, 0.85f, 1f, 1f), 0.6f);
            float end = Time.time + Clip(TParryAntic, "Parry Antic");
            while (Time.time < end) { DecelXY(0.8f); yield return null; }
            // Counter Stance: 0.6 s invincible; a blocked hit -> Parry Block
            Vel = Vector2.zero;
            Anim.Play(true, "Parry Stance");
            SetInv(true);
            blockedHit = false;
            inCounter = true;
            Tint(new Color(0.55f, 0.75f, 1f, 1f), 0.85f);
            end = Time.time + CounterTime;
            while (Time.time < end)
            {
                Vel = Vector2.zero;
                if (blockedHit) { inCounter = false; next = ParryBlock(); yield break; }
                yield return null;
            }
            inCounter = false;
            NoTint();
            // Unparry
            SetInv(false);
            yield return Wait(Clip(TParryEnd, "Parry End"));
            next = ParryEnd();
        }

        private IEnumerator ParryBlock()
        {
            NoTint();
            FaceHero();
            ByScale(-ParryBlockSlide);
            BossFx.Shake(BossFx.ShakeSmall);
            PushHeroAway();
            float end = Time.time + Clip(TParryHit, "Parry Hit");
            while (Time.time < end) { DecelXY(0.8f); yield return null; }
            next = ParrySwipe();
        }

        private void PushHeroAway()
        {
            HeroController h = HeroController.instance;
            if (h == null || h.cState.dead) return;
            try { if (DxToHero < 0f) h.RecoilLeftLong(); else h.RecoilRightLong(); }
            catch (Exception) { }
        }

        private static int HeroHealth()
        {
            PlayerData pd = PlayerData.instance;
            return pd == null ? 0 : pd.health + pd.healthBlue;
        }

        private IEnumerator ParrySwipe()
        {
            SetContact(true);
            FaceHero();
            int before = HeroHealth();
            SetHidden(true);                                      // "Parry Absent": the triple slash shows instead
            Anim.Play(true, "Parry Absent", "Idle");
            hitSwipe.On(Front(SwipeBox), ParrySwipeTime);
            yield return Wait(ParrySwipeTime);
            hitSwipe.Off();
            bool swiped = HeroHealth() < before;                  // "Hero Swiped" (the multi-wounder connected)
            if (swiped)
            {
                // Swipe Thru -> Stabbing -> Stab End (the extra damage is part of SwipeDamage, see TUNE note)
                yield return Wait(SwipeThruTime);
                SetHidden(false);
                Kinematic(false);
                SetContact(false);
                Anim.Play(true, "Parry Stab", "Stab 1");
                ByScale(-LungeSpeed);
                float end = Time.time + StabbingTime;
                while (Time.time < end) { DecelXY(0.95f); yield return null; }
                BossFx.Shake(BossFx.ShakeSmall);
            }
            else
            {
                // Parry Stab: lunge with Hit ParryStab for 0.125 s
                SetHidden(false);
                Kinematic(false);
                Anim.Play(true, "Parry Stab", "Stab 1");
                ByScale(-LungeSpeed);
                hitParryStab.On(Front(ParryStabBox), 0f);
                yield return Wait(ParryStabTime);
                hitParryStab.Off();
            }
            // Parry Miss
            Vel = Vector2.zero;
            SetInv(false);
            SetContact(true);
            yield return Wait(Clip(TParryMiss, "Parry StabMiss", "Idle"));
            next = ParryEnd();
        }

        private IEnumerator ParryEnd()
        {
            Kinematic(false);
            GravityOn();
            // Fall?: ground within 2 u -> To Idle, else fall and land
            if (Physics2D.Raycast(Pos + new Vector2(0f, 0.1f), Vector2.down, 2.1f, TerrainMask).collider != null)
            {
                next = ToIdle();
                yield break;
            }
            Anim.Play(true, "Jump Fall", "Jump");
            float since = Time.time;
            while (!(Time.time - since > 0.05f && OnGround) && Time.time - since < 4f) yield return null;
            next = Land();
        }

        // =====================================================================================
        // Lightfall (Dragoon) and the rage
        // =====================================================================================

        private IEnumerator DragoonAntic()
        {
            Vel = Vector2.zero;
            FaceHero();
            Anim.Play(true, "Dragoon Antic");
            Tint(new Color(1f, 0.9f, 0.55f, 1f), 0.5f);
            BossFx.Shake(BossFx.ShakeSmall);
            yield return Wait(DragoonAnticTime);
            NoTint();
            dragoonY = Pos.y;
            next = DragoonLaunch();
        }

        private IEnumerator DragoonLaunch()
        {
            SetContact(true);
            Anim.Play(true, "Dragoon Up", "Jump");
            Kinematic(true);
            float exitY = Arena.MapY(PhantomArena.SsDragoonExitY);
            float end = Time.time + TLaunchMax;
            while (Pos.y <= exitY && Time.time < end)
            {
                Vel = new Vector2(DragoonVx * Dir, DragoonVy);
                yield return null;
            }
            next = DragoonAway();
        }

        private IEnumerator DragoonAway()
        {
            Anim.Play("Organ Playing", "Idle");
            SetHidden(true);
            yield return Wait(DragoonAwayTime);
            BossFx.Shake(BossFx.ShakeAverage);
            // Pos
            float lo = Arena.MapX(PhantomArena.SsDragoonXMin), hi = Arena.MapX(PhantomArena.SsDragoonXMax);
            float x = Mathf.Clamp(HeroX + Random.Range(-DragoonXRand, DragoonXRand) * Arena.ScaleX, lo, hi);
            float y = float.IsNaN(dragoonY) ? Arena.FloorY : dragoonY; // stale/unset var: FSM quirk avoided
            Teleport(new Vector2(x, y));
            // Drop Antic: the steam column ("Dragoon Focus") marks the landing spot
            focus = PhantomVisual.Create("Dragoon Focus", partsRoot, new Vector2(x, Arena.FloorY), new Vector2(2.4f, 22f),
                new Color(0.85f, 0.88f, 0.95f, 0.22f), 9);
            BossFx.Shake(BossFx.ShakeSmall);
            yield return Wait(dropTime);
            // Dragoon Down
            hitDragoonDown.On(new Vector2(x, Arena.FloorY + DragoonDownBox.y * 0.5f), 0.05f);
            hitDragoonBlast.On(new Vector2(x, Arena.FloorY + DragoonBlastBox.y * 0.5f), BlastTime);
            BossFx.Shake(BossFx.ShakeAverage);
            if (focus != null) { Destroy(focus.gameObject); focus = null; } // Remove Focus?
            yield return null;
            // Dragoon Blast: visible again, land
            SetHidden(false);
            Kinematic(false);
            GravityOn();
            FaceHero();
            float land = Mathf.Min(DragoonBlastTime, Clip(TDragoonLand, "Dragoon Land", "Land"));
            yield return Wait(land);
            // Repeat?
            if (raging)
            {
                rageJumps--;
                if (rageJumps > 0) { next = QuickDragoon(); yield break; }
            }
            yield return Wait(Clip(TRecover, "Recover", "Idle"));     // Dragoon End
            next = ToIdle();
        }

        private IEnumerator QuickDragoon()
        {
            FaceHero();
            Anim.Play(true, "Dragoon Antic");
            yield return null;
            // Set Arena (once): the final fog fades in over 5 s and the wraiths appear
            if (!didRage)
            {
                didRage = true;
                if (finalFog == null && Arena != null)
                    finalFog = PhantomVisual.Create("Final Fog", partsRoot, new Vector2(Arena.CentreX, Arena.FloorY - 3f),
                        new Vector2(Arena.Width + 12f, 34f), new Color(0.75f, 0.78f, 0.85f, 0f), 30);
                if (finalFog != null) finalFog.Fade(0.28f, FinalFogFade); // TUNE alpha
            }
            next = DragoonLaunch();
        }

        private IEnumerator DragoonRage()
        {
            stunAllowed = false;                                  // STUN CONTROL STOP
            forcePhaseThrow = true;
            dropTime = DropRage;
            raging = true;
            Vel = Vector2.zero;
            FaceHero();
            yield return Wait(Clip(TRageRoar, "Rage Roar"));
            // Dragoon Roar: roar (no hero stun), no contact damage, 1 s
            SetContact(false);
            BossFx.Shake(BossFx.ShakeBig);
            Tint(new Color(1f, 1f, 1f, 1f), 0.6f);
            rageJumps = RageJumpsMax;
            yield return Wait(RoarTime);
            NoTint();
            stunAllowed = true;                                   // Roar End: STUN CONTROL START
            next = DragoonAntic();
        }

        // =====================================================================================
        // Misty Step (teleports)
        // =====================================================================================

        private IEnumerator PhaseAntic()
        {
            FaceHero();
            Kinematic(true);
            Tint(new Color(0.8f, 0.8f, 0.9f, 1f), 0.5f);
            yield return Wait(Clip(TTeleOut, "Tele Out"));
            NoTint();
            // Phase Move
            dropTime = DropPhase;
            if (forcePhaseThrow) { next = ChoosePos2(); yield break; }
            switch (phaseMovePick.Next())
            {
                case "PHASE": next = ChoosePos(); break;
                case "A THROW": next = ChoosePos2(); break;
                default: next = DragoonAway(); break;
            }
        }

        private IEnumerator ChoosePos()
        {
            SetHidden(true);
            float tx = 0f;
            bool ok = false;
            for (int i = 0; i < 100; i++)
            {
                tx = Random.Range(Arena.LeftX, Arena.RightX);
                if (Mathf.Abs(tx - HeroX) < TeleMinHero * Arena.ScaleX) continue;
                if (Mathf.Abs(Pos.x - tx) < TeleMinSelf * Arena.ScaleX) continue;
                ok = true;
                break;
            }
            if (!ok) { next = ChoosePos2(); yield break; }
            // Fog In: same height (she teleports along the floor)
            Teleport(new Vector2(tx, Pos.y));
            yield return Wait(FogInTime);
            // Phase In
            SetHidden(false);
            FaceHero();
            yield return Wait(Clip(TTeleIn, "Tele In"));
            Kinematic(false);
            GravityOn();
            next = RangeCheck();
        }

        private IEnumerator ChoosePos2()
        {
            forcePhaseThrow = false;
            SetHidden(true);
            float tx = 0f;
            bool ok = false;
            for (int i = 0; i < 100; i++)
            {
                tx = Random.Range(Arena.LeftX, Arena.RightX);
                if (Mathf.Abs(tx - HeroX) < TeleAirMinHero * Arena.ScaleX) continue;
                ok = true;
                break;
            }
            if (!ok) { next = DragoonAway(); yield break; }
            // Fog In 2: in the air (Y 110)
            Teleport(new Vector2(tx, Arena.MapY(PhantomArena.SsTeleAirY)));
            yield return Wait(FogInTime);
            // Phase In Air (still kinematic: hovers)
            SetHidden(false);
            FaceHero();
            yield return Wait(Clip(TTeleIn, "Tele In"));
            next = ThrowLock();
        }

        // =====================================================================================
        // Stagger
        // =====================================================================================

        private IEnumerator Stun()
        {
            stunned = true;
            pin.Hide();
            SetHidden(false);
            Kinematic(false);
            GravityOn();
            FaceHero();
            Anim.Play(true, "Stun Air", "Stun", "Idle");
            ByScale(StunVx, StunVy);
            SetContact(false);                                    // Stun Air
            yield return null;
            float since = Time.time;
            while (!(Time.time - since > 0.05f && OnGround) && Time.time - since < TStunAirMax) yield return null;
            // Stun Land
            SetContact(true);
            Vel = new Vector2(Vel.x, 0f);
            Anim.Play(true, "Stun Land", "Stun", "Idle");
            // Stunned: 1.5 s, every hit -0.25 s
            float timer = StunTime;
            tookDamage = false;
            while (timer > 0f)
            {
                DecelX(0.85f);
                timer -= Time.deltaTime;
                if (tookDamage)
                {
                    tookDamage = false;
                    timer -= StunHitCut;
                    Anim.Play(true, "Stun Hit", "Stun", "Idle");
                }
                yield return null;
            }
            // Stun Recover -> Set A Throw
            stunned = false;
            stunAllowed = true;
            yield return Wait(Clip(TStunRecover, "Stun Recover", "Idle"));
            next = SetAThrow();
        }

        // =====================================================================================
        // Final parry (0 HP) and death
        // =====================================================================================

        private IEnumerator FinalParry()
        {
            inFinalParry = true;
            stunAllowed = false;
            SetInv(true);
            SetContact(false);
            pin.Hide();
            SetHidden(false);
            Kinematic(true);
            FaceHero();
            Anim.Play(true, "Final Parry Hit", "Parry Hit", "Idle");
            BossFx.Shake(BossFx.ShakeAverage);
            HeroController h = HeroController.instance;
            if (h == null || h.cState.dead) { next = HornetDead(); yield break; }   // Hero Death Check
            bool locked = grip.BeginRoarLock(h);
            if (!locked) Modding.Logger.LogWarn("[Bilewater] Phantom final parry: hero not free, continuing without a lock.");
            StopHero(h);
            yield return HoldBeat(TFinalParryHit);

            // Clash cutscene stand-in: she springs back, lands, prepares and both rush (0.2 + 0.7 + 0.1 + 1.25 s).
            float side = DxToHero >= 0f ? -1f : 1f;              // her side relative to the hero
            Vector2 heroFeet = HeroPos;
            float bx = Mathf.Clamp(heroFeet.x + side * 6f * Arena.ScaleX, Arena.WallL + 1f, Arena.WallR - 1f);
            Teleport(new Vector2(bx, Arena.FloorY + 0.05f));
            FaceHero();
            Anim.Play(true, "Jump", "Idle");
            yield return HoldBeat(0.2f + 0.7f + 0.1f);
            Anim.Play(true, "Land", "Idle");
            yield return HoldBeat(1.25f);
            Tint(new Color(1f, 0.9f, 0.55f, 1f), 0.6f);
            yield return HoldBeat(Clip(0.5f, "DC Prepare", "Parry Antic", "Idle"));
            // DC Dash 0.05 s: she closes in
            Vector2 near = new Vector2(Mathf.Clamp(HeroPos.x + side * 2.2f, Arena.WallL + 0.6f, Arena.WallR - 0.6f), Pos.y);
            Teleport(near);
            FaceHero();
            Anim.Play(true, "Final Parry Dash", "Throw Dash", "Idle");
            yield return HoldBeat(0.05f + 0.25f);                // + Time Freeze 0.25 s
            NoTint();

            // Parry Ready: ListenForQuickCast (HK: Quick Cast or Focus/Cast)
            BossCatalog.ShowBossTitle("Parry!", "Quick Cast");
            bool parried = false;
            float end = Time.time + ParryWindow;
            float flashAt = 0f;
            while (Time.time < end)
            {
                grip.Beat();
                StopHero(HeroController.instance);
                if (Time.time >= flashAt) { Tint(Color.white, 0.9f); flashAt = Time.time + 0.5f; }
                else if (Time.time >= flashAt - 0.35f) NoTint();
                if (QuickCastPressed()) { parried = true; break; }
                HeroController hc = HeroController.instance;
                if (hc == null || hc.cState.dead) { next = HornetDead(); yield break; }
                yield return null;
            }
            NoTint();
            if (parried)
            {
                BossFx.Shake(BossFx.ShakeBig);
                Modding.Logger.Log("[Bilewater] Phantom: final parry landed.");
                Kill(); // -> OnDeath + DeathRoutine (keeps the hero lock, beats it)
                yield break;
            }

            // Fail Hit: HP 60, final phase off, she counters with the triple slash
            Modding.Logger.Log("[Bilewater] Phantom: final parry missed, HP reset.");
            grip.EndRoarLock();
            int heal = Mathf.Max(1, Mathf.RoundToInt(FailHealHp * BossCatalog.BossHpScale()));
            hpTrue = heal;
            Hp = heal;
            finalPhase = false;
            inFinalParry = false;
            SetInv(false);
            stunAllowed = true;
            Kinematic(false);
            GravityOn();
            FaceHero();
            next = ParrySwipe();
        }

        private IEnumerator HoldBeat(float t)
        {
            float end = Time.time + t;
            while (Time.time < end)
            {
                grip.Beat();
                StopHero(HeroController.instance);
                yield return null;
            }
        }

        private void StopHero(HeroController h)
        {
            if (h == null || !grip.RoarLocked) return;
            try
            {
                Rigidbody2D rb = h.GetComponent<Rigidbody2D>();
                if (rb != null) rb.velocity = new Vector2(0f, Mathf.Min(0f, rb.velocity.y));
            }
            catch (Exception) { }
        }

        private static bool QuickCastPressed()
        {
            try
            {
                InputHandler ih = InputHandler.Instance;
                if (ih == null || ih.inputActions == null) return false;
                return ih.inputActions.quickCast.WasPressed || ih.inputActions.cast.WasPressed;
            }
            catch (Exception) { return false; }
        }

        protected override void OnDeath()
        {
            InFight = false;
            stunAllowed = false;
            Invulnerable = true;
            AllHitboxesOff();
            if (pin != null) pin.Hide();
            if (Contact != null) Contact.enabled = false;
            if (Body != null) { Body.isKinematic = true; Body.velocity = Vector2.zero; }
        }

        protected override IEnumerator DeathRoutine()
        {
            gameObject.layer = 26; // CORPSE
            if (Box != null) Box.enabled = false;
            if (Sprite != null) Sprite.enabled = true;
            // Cross Slash: 0.43 s, three armoured flashes, jitter
            Anim.Play(true, "Death Stagger", "Stun", "Idle");
            Vector3 basePos = transform.position;
            float end = Time.time + 0.43f;
            while (Time.time < end)
            {
                grip.Beat();
                float k = (end - Time.time) / 0.43f;
                if (Sprite != null) Sprite.color = (Mathf.FloorToInt(k * 6f) % 2 == 0) ? Color.white : new Color(1f, 1f, 1f, 0.5f);
                transform.position = basePos + new Vector3(Random.Range(-0.3f, 0.3f), Random.Range(-0.2f, 0.2f), 0f);
                yield return null;
            }
            transform.position = basePos;
            // Cross Slash End 2 s, Blood Stream 1.5 s, Death Steam 3.5 s (rumble)
            yield return BeatFor(2f);
            BossFx.Shake(BossFx.ShakeAverage);
            yield return BeatFor(1.5f);
            float steamEnd = Time.time + 3.5f, nextShake = 0f;
            while (Time.time < steamEnd)
            {
                grip.Beat();
                if (Time.time >= nextShake) { BossFx.Shake(BossFx.ShakeSmall); nextShake = Time.time + 0.5f; }
                yield return null;
            }
            // Death Explode: burst, the final fog goes away, the hero gets control back and is refilled (RefillAll)
            BossFx.Shake(BossFx.ShakeBig);
            Anim.Play(true, "Dead", "Death", "Idle");
            grip.EndRoarLock();
            try { HeroController h = HeroController.instance; if (h != null && !h.cState.dead) h.MaxHealth(); }
            catch (Exception) { }
            if (finalFog != null) finalFog.Fade(0f, 1.5f);
            float f = 0f;
            while (f < 0.4f)
            {
                f += Time.deltaTime;
                if (Sprite != null) Sprite.color = new Color(1f, 1f, 1f, Mathf.Clamp01(1f - f / 0.4f));
                yield return null;
            }
            if (Sprite != null) Sprite.enabled = false;
            yield return new WaitForSeconds(3f);
            Action done = DefeatSequenceDone;
            DefeatSequenceDone = null;
            if (done != null)
            {
                try { done(); }
                catch (Exception e) { Modding.Logger.LogError("[Bilewater] Phantom defeat handler: " + e); }
            }
            Destroy(gameObject);
        }

        private IEnumerator BeatFor(float t)
        {
            float end = Time.time + t;
            while (Time.time < end) { grip.Beat(); yield return null; }
        }
    }
}
