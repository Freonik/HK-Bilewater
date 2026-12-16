// Stilkin Trapper (Silksong internal "Swamp Muckman Tall"), research §3.2.
// Same hop / dig / dive skeleton as the Stilkin. Attack at the apex: Flutter (gravity 0, accelerate to vy +6 with
// factor 0.6, ChaseObjectGround max 9 u/s accel 0.6, up to 0.75 s, attack ready after 0.5 s). Attacks when the
// X distance to the hero is under 10 u, otherwise Flutter End (gravity back, fall). Throw Antic, then 3 stakes at
// 30 u/s, 260-280 deg (straight down +-10), +-0.2 u X origin variation; after each throw velocity = (+6 fwd, +6 up).
using System.Collections;
using Bilewater.Actors;
using UnityEngine;

namespace Bilewater.Enemies
{
    public class StilkinTrapper : MuckmanBase
    {
        public const string ActorName = "Swamp Muckman Tall";
        public const string StakeActor = "Swamp Stake Projectile";

        // research §3.2 [FSM]
        private const float FlutterTime = 0.75f;
        private const float FlutterReady = 0.5f;
        private const float FlutterVy = 6f, FlutterVyAccel = 0.6f;
        private const float ChaseMax = 9f, ChaseAccel = 0.6f;
        private const float ThrowRangeX = 10f;
        private const int Throws = 3;
        private const float StakeSpeed = 30f;
        private const float StakeAngleMin = 260f, StakeAngleMax = 280f;
        private const float StakeOriginJitter = 0.2f;
        private const float ThrowRecoilFwd = 6f, ThrowRecoilUp = 6f;

        // TUNE
        private const float StartFlutterRangeX = 12f; // TUNE: only flutter when the hero is roughly in reach
        private const float EarlyThrowDx = 1.2f;       // TUNE: throw as soon as ready when nearly above the hero
        private const float ThrowAnticTime = 0.3f;     // TUNE
        private const float BetweenThrows = 0.22f;     // TUNE
        private const float AttackEndTime = 0.2f;      // TUNE
        private const float StakeRadius = 0.25f;       // TUNE
        private const float StakeStuckTime = 1.5f;     // TUNE: how long a stuck stake stays visible

        private static readonly Color StakeColor = new Color(0.55f, 0.45f, 0.3f, 1f);
        private static readonly string[] ClipFlutter = { "Flutter", "Fly", "Hover", "Jump", "Idle" };
        private static readonly string[] ClipThrowAntic = { "Throw Antic", "Attack Antic", "Antic", "Idle" };
        private static readonly string[] ClipThrow = { "Throw", "Attack", "Idle" };
        private static readonly string[] ClipAttackEnd = { "Attack End", "Throw End", "Fall", "Idle" };

        public static readonly Vector2 Size = new Vector2(1.23f, 3.11f); // scene dump: body box 1.234 x 3.112
        public static readonly Color PlaceholderColor = new Color(0.3f, 0.45f, 0.35f, 1f);

        protected override float ArtPivotAboveFeet { get { return 1.77f; } } // box offset -0.21, height 3.11

        public static EnemyBase Create(Bilewater.Pack.EnemySpawn spawn)
        {
            return EnemyBase.Create<StilkinTrapper>(spawn, ActorName, Size, 1f, PlaceholderColor, false);
        }

        // hk-fsms Swamp Muckman Tall Control: Water Exit Q sets vy 35, the battle Water Exit vy 42; both go straight to
        // Flutter Start (ENEMY-FIDELITY).
        protected override float AmbushExitVy { get { return 35f; } }
        protected override float BattleExitVy { get { return 42f; } }

        /// <summary>The attack hop goes toward the hero (it has to get above her); evade hops use the Stilkin rule.</summary>
        protected override float HopDirection(bool attackHop)
        {
            if (attackHop) return DxToHero >= 0f ? 1f : -1f;
            return base.HopDirection(false);
        }

        protected override bool CanAttack()
        {
            return HeroActive && Mathf.Abs(DxToHero) < StartFlutterRangeX && CanSeeHero(StartFlutterRangeX + 6f);
        }

        protected override IEnumerator Attack()
        {
            GravityOff();
            Anim.Play(true, ClipFlutter);
            float t = 0f;
            while (t < FlutterTime)
            {
                t += Time.deltaTime;
                FaceHero();
                if (!Recoiling)
                {
                    float k = Time.deltaTime * 60f;
                    Vector2 v = Body.velocity;
                    v.y = Mathf.MoveTowards(v.y, FlutterVy, FlutterVyAccel * k);
                    v.x = Mathf.Clamp(v.x + Mathf.Sign(DxToHero) * ChaseAccel * k, -ChaseMax, ChaseMax);
                    Body.velocity = v;
                }
                if (t >= FlutterReady && Mathf.Abs(DxToHero) < EarlyThrowDx && DyToHero < 0f) break;
                yield return null;
            }

            if (!(HeroActive && Mathf.Abs(DxToHero) < ThrowRangeX && DyToHero < 0f))
            {
                Anim.Play(true, ClipFall); // Flutter End
                GravityOn();
                yield break;
            }

            FaceHero();
            Anim.Play(true, ClipThrowAntic);
            float a = 0f;
            while (a < ThrowAnticTime) { a += Time.deltaTime; Damp(0.85f); yield return null; }

            for (int i = 0; i < Throws; i++)
            {
                Anim.Play(true, ClipThrow);
                ThrowStake();
                Vel(Dir * ThrowRecoilFwd, ThrowRecoilUp);
                float b = 0f;
                while (b < BetweenThrows) { b += Time.deltaTime; Damp(0.88f); yield return null; }
            }
            Anim.Play(true, ClipAttackEnd);
            yield return Wait(AttackEndTime);
            GravityOn();
        }

        private void ThrowStake()
        {
            float ang = Random.Range(StakeAngleMin, StakeAngleMax);
            float r = ang * Mathf.Deg2Rad;
            Vector2 origin = Centre + new Vector2(Random.Range(-StakeOriginJitter, StakeOriginJitter), -Size.y * 0.3f);
            Vector2 v = new Vector2(Mathf.Cos(r), Mathf.Sin(r)) * StakeSpeed;
            Projectile p = Projectile.Spawn(origin, v, 0f, StakeRadius, ContactDamage, StakeActor, StakeColor, 3f);
            // TUNE: assumes the stake art points right (+x); rotate it along the flight direction.
            p.transform.rotation = Quaternion.Euler(0f, 0f, ang);
            float angle = ang;
            p.Expired += pos =>
            {
                if (RoomQuery.InWater(pos)) return; // stakes vanish in water (§1.7)
                StuckProp.Spawn(pos, angle, StakeActor, StakeColor, new Vector2(StakeRadius * 2f, StakeRadius * 2f), StakeStuckTime);
            };
            WaterKill.Attach(p);
        }
    }
}
