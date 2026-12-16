// Bloatroach (Silksong internal "Bloat Roach"), research §3.5.
// Floating (gravity 0). Idle: IdleBuzz (wait 0.75-2 s, max 2 u/s, roam +-0.5 x / +-1.5 y around the start).
// Attack ready 0.25 s after entering Idle; trigger = hero in "Attack Range". Evade?: hero in "Above Range" -> shove
// away horizontally at 20 u/s. Belch Antic 0.9 s -> Belch 1.25 s (acid stream, aim sweeps +5 -> -5 deg; self recoil
// (10 back, 3 up), decel 0.85) -> Belch End -> Belch Recover 0.6 s -> Idle. Aims straight ahead only.
using System.Collections;
using Bilewater.Actors;
using UnityEngine;

namespace Bilewater.Enemies
{
    public class Bloatroach : BwEnemy
    {
        public const string ActorName = "Bloat Roach";
        public const string SpitActor = "Bloat Roach Spit";

        // research §3.5 [FSM]
        private const float BuzzWaitMin = 0.75f, BuzzWaitMax = 2f, BuzzSpeed = 2f;
        private const float RoamX = 0.5f, RoamY = 1.5f;
        private const float AttackReady = 0.25f;
        private const float EvadeSpeed = 20f;
        private const float BelchAnticTime = 0.9f;
        private const float BelchTime = 1.25f;
        private const float SweepStart = 5f, SweepEnd = -5f;
        private const float BelchRecoilBack = 10f, BelchRecoilUp = 3f, BelchDecel = 0.85f;
        private const float RecoverTime = 0.6f;

        // TUNE
        // Detectors (scene dump, 8 placements; ENEMY-FIDELITY). Offsets are relative to the body-box centre (the FSM
        // pivot sits 0.31 u above it). "Attack Range Hero Detector" varies per placement (16.7-27.9 x 5.4-8.9);
        // the most common one is 20.62 x 7.5 at (0, -0.41). "Above Range Hero Detector": 7.0 x 4.85 at (0, +2.49).
        // CheckAlertRange has no line-of-sight test.
        private const float AttackRangeW = 20.62f, AttackRangeH = 7.5f, AttackRangeOffY = -0.41f + 0.31f;
        private const float AboveRangeW = 7f, AboveRangeH = 4.85f, AboveRangeOffY = 2.49f + 0.31f;
        private const float EvadeDecel = 0.9f;     // TUNE
        private const float EvadeTime = 0.45f;     // TUNE
        private const float DropletInterval = 0.06f; // TUNE: particle stream -> droplets
        private const float DropletSpeed = 15f;    // TUNE
        private const float DropletSpeedJitter = 2f; // TUNE
        private const float DropletSpread = 3f;    // TUNE (deg)
        private const float DropletGravity = 8f;   // TUNE (u/s^2)
        private const float DropletRadius = 0.22f; // TUNE
        private const float DropletLife = 1.6f;    // TUNE
        private const float BelchEndTime = 0.25f;  // TUNE: "Belch End" anim
        private const float ReturnSpeed = 2f;      // TUNE: drift back home after evading

        private static readonly Color SpitColor = new Color(0.6f, 0.8f, 0.2f, 0.9f);
        private static readonly string[] ClipBelchAntic = { "Belch Antic", "Spit Antic", "Attack Antic", "Antic", "Idle" };
        private static readonly string[] ClipBelch = { "Belch", "Spit", "Attack", "Idle" };
        private static readonly string[] ClipBelchEnd = { "Belch End", "Attack End", "Idle" };
        private static readonly string[] ClipEvade = { "Evade", "Shove", "Fly", "Idle" };

        public static readonly Vector2 Size = new Vector2(3.01f, 3.34f); // scene dump: body box 3.013 x 3.344
        public static readonly Color PlaceholderColor = new Color(0.45f, 0.4f, 0.25f, 1f);

        protected override float ArtPivotAboveFeet { get { return 1.98f; } } // box offset -0.31, height 3.34

        public static EnemyBase Create(Bilewater.Pack.EnemySpawn spawn)
        {
            return EnemyBase.Create<Bloatroach>(spawn, ActorName, Size, 0f, PlaceholderColor, false);
        }

        protected override void Configure()
        {
            MaxHp = 80;           // research §3 (RK)
            ContactDamage = 1;
            Geo = 12;             // TUNE
            Body.gravityScale = 0f;
            KnockbackSpeed = 6f;  // TUNE: big, barely moves
        }

        protected override IEnumerator Brain()
        {
            while (true)
            {
                // ---- Idle (IdleBuzz) until the attack trigger ----
                Anim.Play(ClipFly);
                float sinceIdle = 0f;
                float wait = 0f;
                Vector2 target = Home;
                while (true)
                {
                    sinceIdle += Time.deltaTime;
                    wait -= Time.deltaTime;
                    if (wait <= 0f)
                    {
                        wait = Random.Range(BuzzWaitMin, BuzzWaitMax);
                        target = Home + new Vector2(Random.Range(-RoamX, RoamX), Random.Range(-RoamY, RoamY));
                    }
                    Vector2 to = target - Pos;
                    float max = Vector2.Distance(Pos, Home) > 3f ? ReturnSpeed : BuzzSpeed;
                    Vector2 want = to.sqrMagnitude > 0.04f ? to.normalized * max : Vector2.zero;
                    if (!Recoiling) Body.velocity = Vector2.MoveTowards(Body.velocity, want, 6f * Time.deltaTime);

                    if (sinceIdle >= AttackReady && HeroActive)
                    {
                        if (HeroAbove()) { yield return Evade(); sinceIdle = 0f; continue; }
                        if (HeroInAttackRange()) break;
                    }
                    yield return null;
                }

                // ---- Belch Antic ----
                FaceHero();
                Anim.Play(true, ClipBelchAntic);
                float t = 0f;
                while (t < BelchAnticTime) { t += Time.deltaTime; Damp(0.9f); yield return null; }

                // ---- Belch ----
                Anim.Play(true, ClipBelch);
                Vel(-Dir * BelchRecoilBack, BelchRecoilUp);
                t = 0f;
                float nextDrop = 0f;
                while (t < BelchTime)
                {
                    t += Time.deltaTime;
                    Damp(BelchDecel);
                    nextDrop -= Time.deltaTime;
                    if (nextDrop <= 0f)
                    {
                        nextDrop += DropletInterval;
                        float sweep = Mathf.Lerp(SweepStart, SweepEnd, t / BelchTime);
                        SpitDroplet(sweep + Random.Range(-DropletSpread, DropletSpread));
                    }
                    yield return null;
                }

                // ---- Belch End + Recover ----
                Anim.Play(true, ClipBelchEnd);
                yield return Wait(BelchEndTime);
                Anim.Play(ClipFly);
                t = 0f;
                while (t < RecoverTime) { t += Time.deltaTime; Damp(0.9f); yield return null; }
            }
        }

        private bool HeroAbove()
        {
            if (!HeroActive) return false;
            return EnemyMath.InBox(HeroPos.x - Centre.x, HeroPos.y - Centre.y, AboveRangeW, AboveRangeH, 0f, AboveRangeOffY);
        }

        private bool HeroInAttackRange()
        {
            if (!HeroActive) return false;
            return EnemyMath.InBox(HeroPos.x - Centre.x, HeroPos.y - Centre.y, AttackRangeW, AttackRangeH, 0f, AttackRangeOffY);
        }

        private IEnumerator Evade()
        {
            Anim.Play(true, ClipEvade);
            float away = DxToHero >= 0f ? -1f : 1f;
            if (WallInDir(away, 1f)) away = -away;
            Vel(away * EvadeSpeed, 0f);
            float t = 0f;
            while (t < EvadeTime) { t += Time.deltaTime; Damp(EvadeDecel); yield return null; }
            Anim.Play(ClipFly);
        }

        /// <param name="angle">degrees relative to straight ahead (positive = up)</param>
        private void SpitDroplet(float angle)
        {
            float a = (FacingRight ? angle : 180f - angle) * Mathf.Deg2Rad;
            float speed = DropletSpeed + Random.Range(-DropletSpeedJitter, DropletSpeedJitter);
            Vector2 v = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * speed;
            Vector2 offset = new Vector2(Size.x * 0.5f + 0.1f, Size.y * 0.45f);
            Projectile p = Shoot(offset, v, GravityScaleFor(DropletGravity), DropletRadius, SpitActor, SpitColor, DropletLife);
            WaterKill.Attach(p);
        }
    }
}
