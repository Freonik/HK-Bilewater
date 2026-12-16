// Stilkin (Silksong internal "Swamp Muckman"), research §3.1.
// Attack at the hop apex: Spit Antic 0.62 s, then 2 aimed darts at 23 u/s (angle clamped -50..+20 deg facing
// right / 160..230 deg facing left, +-4 deg spread), self recoil (-5 back, +10 up) after each shot.
// Darts are explosive vials: they stick where they land and explode about 1 s later (wiki, §3.1).
using System.Collections;
using Bilewater.Actors;
using UnityEngine;

namespace Bilewater.Enemies
{
    public class Stilkin : MuckmanBase
    {
        public const string ActorName = "Swamp Muckman";
        public const string DartActor = "Swamp Muckman Dart";

        // research §3.1 [FSM]
        private const float SpitAnticTime = 0.62f;
        private const int Shots = 2;
        private const float DartSpeed = 23f;
        private const float Spread = 4f;
        private const float RecoilBack = 5f, RecoilUp = 10f;

        // TUNE
        // "Attack Range" detector (scene dump): box 25.75 x 9.87 at (0, -0.70) from the pivot, which sits 1.25 u above
        // the feet (body box 1.96 tall, offset -0.27). No line-of-sight test in the FSM.
        private const float AttackRangeW = 25.75f, AttackRangeH = 9.87f, AttackRangeOffY = -0.70f + 1.25f;
        private const float ReshootAnticTime = 0.3f; // TUNE: "Reshoot Antic" length unknown
        private const float AfterShotTime = 0.2f;   // TUNE: pause after each shot (gravity on, recoil drift)
        private const float DartGravity = 18f;      // TUNE: vial arc (u/s^2); not in research
        private const float DartRadius = 0.2f;      // TUNE
        private const float DartLifetime = 3f;      // TUNE

        private static readonly Color DartColor = new Color(0.5f, 0.75f, 0.2f, 1f);
        private static readonly string[] ClipSpitAntic = { "Spit Antic", "Attack Antic", "Antic", "Idle" };
        private static readonly string[] ClipReshoot = { "Reshoot Antic", "Spit Antic", "Antic", "Idle" };
        private static readonly string[] ClipSpit = { "Spit", "Shoot", "Attack", "Idle" };

        public static readonly Vector2 Size = new Vector2(1.74f, 1.96f); // scene dump: body box 1.736 x 1.955
        public static readonly Color PlaceholderColor = new Color(0.35f, 0.5f, 0.3f, 1f);

        protected override float ArtPivotAboveFeet { get { return 1.25f; } } // box offset -0.27, height 1.96

        public static EnemyBase Create(Bilewater.Pack.EnemySpawn spawn)
        {
            return EnemyBase.Create<Stilkin>(spawn, ActorName, Size, 1f, PlaceholderColor, false);
        }

        protected override bool CanAttack()
        {
            if (!HeroActive) return false;
            return EnemyMath.InBox(DxToHero, DyToHero, AttackRangeW, AttackRangeH, 0f, AttackRangeOffY);
        }

        protected override IEnumerator Attack()
        {
            // TUNE: the FSM does not say how the Stilkin stays aloft during the antic; it hangs at the apex here.
            GravityOff();
            Vel(0f, 0f);
            FaceHero();
            Anim.Play(true, ClipSpitAntic);
            yield return Hang(SpitAnticTime);
            for (int shot = 0; shot < Shots; shot++)
            {
                if (shot > 0)
                {
                    GravityOff();
                    FaceHero();
                    Anim.Play(true, ClipReshoot);
                    yield return Hang(ReshootAnticTime);
                }
                FaceHero();
                FireDart();
                Anim.Play(true, ClipSpit);
                GravityOn();
                Vel(-Dir * RecoilBack, RecoilUp);
                yield return Wait(AfterShotTime);
            }
            GravityOn();
        }

        private IEnumerator Hang(float time)
        {
            float t = 0f;
            while (t < time)
            {
                t += Time.deltaTime;
                Damp(0.85f);
                yield return null;
            }
        }

        private void FireDart()
        {
            Vector2 origin = Centre + new Vector2(Dir * (Size.x * 0.5f + 0.1f), 0.2f);
            Vector2 to = HeroPos - origin;
            float ang = Mathf.Atan2(to.y, to.x) * Mathf.Rad2Deg; // -180..180
            if (FacingRight)
            {
                ang = Mathf.Clamp(ang, -50f, 20f);
            }
            else
            {
                ang = Mathf.Repeat(ang, 360f);           // 0..360
                if (ang < 90f) ang = 230f;               // hero ahead-up-wrong-side: lowest allowed angle (safety)
                ang = Mathf.Clamp(ang, 160f, 230f);
            }
            ang += Random.Range(-Spread, Spread);
            float r = ang * Mathf.Deg2Rad;
            Vector2 v = new Vector2(Mathf.Cos(r), Mathf.Sin(r)) * DartSpeed;
            Projectile p = Projectile.Spawn(origin, v, GravityScaleFor(DartGravity), DartRadius, ContactDamage,
                                            DartActor, DartColor, DartLifetime);
            p.Expired += OnDartExpired;
            WaterKill.Attach(p);
        }

        private static void OnDartExpired(Vector2 pos)
        {
            if (RoomQuery.InWater(pos)) return;
            StuckBomb.Spawn(pos);
        }
    }
}
