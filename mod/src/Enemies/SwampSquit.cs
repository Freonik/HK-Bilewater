// Swamp Squit (Silksong internal "Swamp Mosquito"), research §3.3.
// Idle Dart (2-3 u/s within +-25 deg, re-rolled every 1.5-2.5 s, returns home beyond 10 u) or Wall Cling
// (wakes on range/hit, pushes off at 10 u/s). Startle -> Chase (DistanceFly 3 u, max 5.5, accel 0.25, >= 2 u above,
// attack ready after 0.4-0.75 s, gives up after 6 s out of Unalert Range) -> optional Juke (DistanceFly 10 u at 6 u/s
// for 0.3-0.5 s) -> Stab Antic (recoil -10 u/s away, decel 0.85) -> Stab (25 u/s along the locked angle, sprite
// rotated, 1 u nose raycast; bonk -> -20 u/s + Recover) -> Drift Away (DistanceFly 8 u at 7 u/s, >= 3 u above,
// 0.5-0.75 s) -> Chase. "Go Up" (vy +5 for 0.2 s) avoids water; touching water: sinks 3 u in 0.5 s and dies.
// Death: pause, swell, bile explosion that kills (chains) nearby Squits and Miremites. Respawn 5 s after death
// once the hero is > 8 u away. Battle spawn: flies in from 10 u above over 0.75 s; alternate spot when the hero
// is within 6 u. Pogo: EnemyBase bounces the hero on downward nail hits (the FSM "Bouncer" child).
using System.Collections;
using Bilewater.Actors;
using UnityEngine;

namespace Bilewater.Enemies
{
    public class SwampSquit : BwEnemy
    {
        public const string ActorName = "Swamp Mosquito";

        // research §3.3 [FSM]
        private const float IdleSpeedMin = 2f, IdleSpeedMax = 3f, IdleAngle = 25f;
        private const float IdleRerollMin = 1.5f, IdleRerollMax = 2.5f;
        private const float HomeLeash = 10f;
        private const float WallPushSpeed = 10f;
        private const float ChaseDist = 3f, ChaseMax = 5.5f, ChaseAccel = 0.25f, ChaseAbove = 2f;
        private const float ReadyMin = 0.4f, ReadyMax = 0.75f;
        private const float GiveUpTime = 6f;
        private const float JukeDist = 10f, JukeSpeed = 6f, JukeMin = 0.3f, JukeMax = 0.5f, JukeAccel = 0.5f, JukeAbove = 3f;
        private const float JukeChance = 0.5f;     // Juke: SendRandomEvent [FINISHED, none] 0.5/0.5 (hk-fsms)
        private const float StabRecoil = 10f, StabRecoilDecel = 0.85f;
        private const float StabSpeed = 25f, NoseRay = 1f, BonkSpeed = 20f;
        private const float DriftDist = 8f, DriftSpeed = 7f, DriftAbove = 3f, DriftMin = 0.5f, DriftMax = 0.75f, DriftAccel = 0.35f;
        // Detectors (scene dump, 12 placements, world units; CheckAlertRange = no line of sight):
        private const float AlertRange = 6.18f;    // "Alert Range" circle
        private const float AttackRange = 3.77f;   // "Attack Range" circle: Chase attacks when ready AND inside it
        private const float UnalertRange = 15.32f; // "Unalert Range" circle: give up after 6 s outside
        // Corpse Swamp Mosquito "Do Explosion": Fly Out 0.25 s (gravity on) + Antic 0.25 s + Slow Down 0.45 s.
        private const float CorpseFlyOut = 0.25f, CorpseSwell = 0.7f;
        private const float GoUpVy = 5f, GoUpTime = 0.2f;
        private const float DrownSink = 3f, DrownTime = 0.5f;
        private const float RespawnDelay = 5f, RespawnHeroDist = 8f;
        private const float BattleFlyHeight = 10f, BattleFlyTime = 0.75f, BattleAltRange = 6f;

        // TUNE
        private const float WakeRange = 6f;        // TUNE: wall-cling "Wake Range" (no placement in the dump has one)
        private const float StartleTime = 0.35f;   // TUNE: "Startle" anim length unknown
        private const float StabAnticTime = 0.35f; // TUNE: Stab Antic length unknown
        private const float StabMaxTime = 0.45f;   // TUNE: stab travel time (~11 u)
        private const float RecoverTime = 0.5f;    // TUNE: "Recover" anim
        private const float ExplosionRadius = 2.2f; // TUNE
        private const float WaterProbe = 1.2f;     // TUNE: Go Up when water is this far below

        private static readonly string[] ClipStabAntic = { "Stab Antic", "Attack Antic", "Antic", "Idle" };
        private static readonly string[] ClipStab = { "Stab", "Attack", "Dash", "Idle" };
        private static readonly string[] ClipBonk = { "Bonk", "Recover", "Idle" };
        private static readonly string[] ClipRecover = { "Recover", "Idle" };
        private static readonly string[] ClipCling = { "Wall Cling", "Cling", "Wall", "Idle" };
        private static readonly string[] ClipSwell = { "Swell", "Burst", "Death Antic", "Death", "Die", "Idle" };

        public static readonly Vector2 Size = new Vector2(1.21f, 1.16f); // scene dump: body box 1.213 x 1.157
        public static readonly Color PlaceholderColor = new Color(0.55f, 0.75f, 0.3f, 1f);

        public override bool IsBile { get { return true; } }

        private bool drowned;
        private float goUpUntil;

        protected override float ArtPivotAboveFeet { get { return 0.61f; } } // box offset -0.03, height 1.16

        public static EnemyBase Create(Bilewater.Pack.EnemySpawn spawn)
        {
            return EnemyBase.Create<SwampSquit>(spawn, ActorName, Size, 0f, PlaceholderColor, false);
        }

        protected override void Configure()
        {
            MaxHp = 35;          // research §3 (RK)
            ContactDamage = 1;
            Geo = 4;             // TUNE
            Body.gravityScale = 0f;
            KnockbackSpeed = 10f; // TUNE
        }

        private void Update()
        {
            if (Dead || Hidden) return;
            // Drown: touching water -> sink and die (no explosion). TUNE: research does not say drowned Squits burst.
            if (RoomQuery.InWater(Centre)) { drowned = true; Kill(); return; }
            // "Go Up": water just below -> vy +5 for 0.2 s
            if (Time.time >= goUpUntil && RoomQuery.InWater(Centre + new Vector2(0f, -WaterProbe)))
                goUpUntil = Time.time + GoUpTime;
            if (Time.time < goUpUntil && !Recoiling && Body.velocity.y < GoUpVy)
                Body.velocity = new Vector2(Body.velocity.x, GoUpVy);
        }

        protected override IEnumerator Brain()
        {
            if (Battle) yield return BattleFlyIn();

            while (true)
            {
                if (!Battle) yield return Idle();
                yield return Startle();
                yield return Fight();
            }
        }

        private IEnumerator BattleFlyIn()
        {
            Vector2 target = Home;
            if (HeroActive && Vector2.Distance(HeroPos, target) < BattleAltRange)
            {
                // TUNE: the FSM's alternate spawn spot is unknown; mirror the spot across the hero horizontally.
                float side = target.x >= HeroPos.x ? 1f : -1f;
                Vector2 alt = new Vector2(HeroPos.x - side * BattleAltRange, target.y);
                if (!InsideTerrain(alt + Box.offset) && Physics2D.Linecast(target + Box.offset, alt + Box.offset, TerrainMask).collider == null)
                    target = alt;
            }
            Vector2 from = target + new Vector2(0f, BattleFlyHeight);
            Box.enabled = false;
            Contact.enabled = false;
            Invulnerable = true;
            Body.velocity = Vector2.zero;
            Anim.Play(true, ClipFly);
            float t = 0f;
            while (t < BattleFlyTime)
            {
                t += Time.deltaTime;
                float k = Mathf.Clamp01(t / BattleFlyTime);
                k = 1f - (1f - k) * (1f - k);
                transform.position = Vector2.Lerp(from, target, k);
                yield return null;
            }
            transform.position = target;
            Home = target;
            Box.enabled = true;
            Contact.enabled = true;
            Invulnerable = false;
        }

        private IEnumerator Idle()
        {
            WasHit = false;
            // Wall Cling variant when spawned against a wall.
            float wallSide = WallInDir(1f, 0.4f) ? 1f : (WallInDir(-1f, 0.4f) ? -1f : 0f);
            if (wallSide != 0f)
            {
                SetFacing(wallSide < 0f);
                Body.velocity = Vector2.zero;
                Anim.Play(true, ClipCling);
                while (!WasHit && !HeroWithin(WakeRange) && !HeroWithin(AlertRange))
                {
                    Body.velocity = Vector2.zero;
                    yield return null;
                }
                Vel(-wallSide * WallPushSpeed, 0f);
                yield break;
            }

            Anim.Play(ClipFly);
            float reroll = 0f;
            Vector2 dartVel = Vector2.zero;
            while (!WasHit && !HeroWithin(AlertRange))
            {
                reroll -= Time.deltaTime;
                if (reroll <= 0f)
                {
                    reroll = Random.Range(IdleRerollMin, IdleRerollMax);
                    Vector2 toHome = Home - Pos;
                    float baseAng;
                    if (toHome.magnitude > 1f) baseAng = Mathf.Atan2(toHome.y, toHome.x) * Mathf.Rad2Deg;
                    else baseAng = Random.value < 0.5f ? 0f : 180f;
                    float a = (baseAng + Random.Range(-IdleAngle, IdleAngle)) * Mathf.Deg2Rad;
                    float s = Random.Range(IdleSpeedMin, IdleSpeedMax);
                    if (Vector2.Distance(Pos, Home) > HomeLeash) s = IdleSpeedMax;
                    dartVel = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * s;
                    if (Mathf.Abs(dartVel.x) > 0.1f) SetFacing(dartVel.x > 0f);
                }
                if (WallInDir(Mathf.Sign(dartVel.x), 0.2f)) dartVel.x = -dartVel.x;
                Vel(dartVel);
                yield return null;
            }
        }

        private IEnumerator Startle()
        {
            FaceHero();
            Anim.Play(true, ClipStartle);
            float t = 0f;
            while (t < StartleTime) { t += Time.deltaTime; Damp(0.85f); yield return null; }
            Anim.Play(ClipFly);
        }

        /// <summary>Chase / attack loop; returns when the Squit gives up (non-battle only).</summary>
        private IEnumerator Fight()
        {
            float lostFor = 0f;
            while (true)
            {
                float ready = Random.Range(ReadyMin, ReadyMax);
                float t = 0f;
                Anim.Play(ClipFly);
                while (t < ready || !HeroWithin(AttackRange))
                {
                    t += Time.deltaTime;
                    if (HeroActive)
                    {
                        FaceHero();
                        DistanceFly(ChaseDist, ChaseMax, ChaseAccel, ChaseAbove);
                    }
                    else Damp(0.9f);
                    bool inRange = HeroWithin(UnalertRange);
                    lostFor = inRange ? 0f : lostFor + Time.deltaTime;
                    if (!Battle && lostFor >= GiveUpTime) yield break;
                    yield return null;
                }
                if (!HeroWithin(AttackRange)) continue;

                if (Random.value < JukeChance)
                {
                    float jt = Random.Range(JukeMin, JukeMax);
                    float j = 0f;
                    while (j < jt) { j += Time.deltaTime; FaceHero(); DistanceFly(JukeDist, JukeSpeed, JukeAccel, JukeAbove); yield return null; }
                }

                yield return Stab();

                float dt = Random.Range(DriftMin, DriftMax);
                float d = 0f;
                Anim.Play(ClipFly);
                while (d < dt) { d += Time.deltaTime; FaceHero(); DistanceFly(DriftDist, DriftSpeed, DriftAccel, DriftAbove); yield return null; }
            }
        }

        private IEnumerator Stab()
        {
            FaceHero();
            Vector2 to = HeroPos - Centre;
            if (to.sqrMagnitude < 0.01f) to = new Vector2(Dir, 0f);
            Vector2 dir = to.normalized;
            float angle = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;

            // Stab Antic: recoil away from the hero, decelerating
            Anim.Play(true, ClipStabAntic);
            Vel(-dir * StabRecoil);
            float t = 0f;
            while (t < StabAnticTime) { t += Time.deltaTime; Damp(StabRecoilDecel); yield return null; }

            // Stab
            SetFacing(dir.x >= 0f);
            SetSpriteAngle(FacingRight ? angle : angle - 180f);
            Anim.Play(true, ClipStab);
            bool bonk = false;
            t = 0f;
            while (t < StabMaxTime)
            {
                t += Time.deltaTime;
                Vel(dir * StabSpeed);
                RaycastHit2D h = Physics2D.Raycast(Centre, dir, NoseRay, TerrainMask);
                if (h.collider != null)
                {
                    bonk = true;
                    Fx.Spawn(h.point, 0.8f, new Color(1f, 1f, 1f, 0.8f), 0.25f);
                    break;
                }
                yield return null;
            }
            SetSpriteAngle(0f);

            if (bonk)
            {
                Anim.Play(true, ClipBonk);
                Vel(-dir * BonkSpeed);
                t = 0f;
                while (t < RecoverTime) { t += Time.deltaTime; Damp(0.85f); yield return null; }
                Anim.Play(true, ClipRecover);
            }
            else
            {
                t = 0f;
                while (t < 0.15f) { t += Time.deltaTime; Damp(0.8f); yield return null; }
            }
        }

        protected override void OnDeath()
        {
            SetSpriteAngle(0f);
            if (!Battle) Respawner.Schedule(Spawn, RespawnDelay, RespawnHeroDist, 1f);
        }

        protected override IEnumerator DeathRoutine()
        {
            gameObject.layer = 26; // CORPSE
            Body.gravityScale = 0f;
            Body.velocity = Vector2.zero;
            if (drowned)
            {
                Vector2 start = transform.position;
                float t = 0f;
                while (t < DrownTime)
                {
                    t += Time.deltaTime;
                    Body.velocity = Vector2.zero;
                    transform.position = start + new Vector2(0f, -DrownSink * Mathf.Clamp01(t / DrownTime));
                    Sprite.color = new Color(1f, 1f, 1f, 1f - Mathf.Clamp01(t / DrownTime));
                    yield return null;
                }
                Destroy(gameObject);
                yield break;
            }
            // Corpse "Fly Out": 0.25 s with gravity (speed clamp 15), then pause mid-air and swell.
            Body.gravityScale = GravityScaleFor(GroundGravity);
            float fo = 0f;
            while (fo < CorpseFlyOut) { fo += Time.deltaTime; if (Body.velocity.magnitude > 15f) Body.velocity = Body.velocity.normalized * 15f; yield return null; }
            Body.gravityScale = 0f;
            yield return BileDeath.Swell(this, CorpseSwell, ClipSwell);
            Explosion.Spawn(Centre, ExplosionRadius, 1, true, Explosion.BileGreen);
            Destroy(gameObject);
        }
    }

    /// <summary>Shared "pause mid-air and swell" death telegraph of the bile enemies.</summary>
    public static class BileDeath
    {
        public static IEnumerator Swell(EnemyBase e, float time, string[] clip)
        {
            e.Anim.Play(true, clip);
            Transform s = e.Sprite.transform;
            Vector3 baseScale = s.localScale;
            float t = 0f;
            while (t < time)
            {
                t += Time.deltaTime;
                if (e.Body != null) e.Body.velocity = Vector2.zero;
                float k = Mathf.Clamp01(t / time);
                float sc = 1f + 0.35f * k;
                s.localScale = new Vector3(baseScale.x * sc, baseScale.y * sc, baseScale.z);
                float blink = Mathf.PingPong(t * (6f + 14f * k), 1f);
                e.Sprite.color = Color.Lerp(Color.white, new Color(0.6f, 1f, 0.4f, 1f), blink);
                yield return null;
            }
        }
    }
}
