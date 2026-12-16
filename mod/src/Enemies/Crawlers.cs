// Ground enemies: Miremite ("Swamp Goomba", research §3.4) and Muckroach (inferred "Dustroach", see below).
using System.Collections;
using Bilewater.Actors;
using UnityEngine;

namespace Bilewater.Enemies
{
    /// <summary>Miremite (Silksong "Swamp Goomba"; hk-fsms Control_Swamp Goomba, Do Explosion_Corpse Swamp Goomba).
    /// A Crawler that walks back and forth along the surface it was placed on: floor, wall or ceiling (wiki: "move back
    /// and forth along floors or walls"; 11 of the 17 placements in the scene dump are rotated +-90 or 180 deg).
    /// The pack stores no rotation, so the surface is the nearest terrain around the spawn point (16 rays, 3 u) and the
    /// body stands on it along that surface normal. Movement is kinematic and every position comes from a raycast hit
    /// (EnemyMath.CrawlStep): it turns at walls, edges and bends over 50 deg, so it cannot fall off, sink or jitter.
    /// Init: wait 0-0.5 s; "Wake Range?" -> no Wake Range child (15 of 17 placements) = crawl at once, so it is awake by
    /// default. Drown on water ("Death Air 1", 0.75 s, destroyed, no explosion). Death: corpse Fly Out 0.2 s, Antic
    /// 0.25 s, Slow Down 0.45 s mid-air, then a bile explosion that chain-kills Squits and Miremites.</summary>
    public class Miremite : BwEnemy
    {
        public const string ActorName = "Swamp Goomba";

        // hk-fsms
        private const float InitWaitMax = 0.5f;
        private const float DrownTime = 0.75f;                  // Drown: Wait 0.75
        private const float CorpseFlyOut = 0.2f, CorpseSwell = 0.25f + 0.45f;
        private const float SurfaceSearch = 3f;                 // spawn pivot is ~1.25 u off the surface (body box)
        private const int SurfaceRays = 16;

        // TUNE
        private const float CrawlSpeed = 2.5f;   // TUNE: Crawler component speed is not in the FSM dump
        private const float ExplosionRadius = 2.2f; // TUNE: "Swamp Bounce Pod Explosion" prefab is not in the dump
        private const float FallTimeout = 4f;    // TUNE: no surface near the spawn -> fall to the floor first

        private static readonly string[] ClipSwell = { "Death Air 2", "Swell", "Burst", "Death Antic", "Death", "Die", "Idle" };
        private static readonly string[] ClipDrown = { "Death Air 1", "Death Air", "Death", "Die", "Idle" };

        public static readonly Vector2 Size = new Vector2(1.38f, 1.28f); // scene dump: body box 1.382 x 1.275
        public static readonly Color PlaceholderColor = new Color(0.5f, 0.6f, 0.25f, 1f);

        public override bool IsBile { get { return true; } }
        protected override float ArtPivotAboveFeet { get { return 1.25f; } } // box offset -0.61, height 1.28

        private bool drowned;
        private bool crawling;
        private EnemyMath.CrawlState st;

        /// <summary>Surface normal the Miremite stands on (floor = up).</summary>
        public Vector2 SurfaceNormal { get { return new Vector2(st.N.X, st.N.Y); } }

        public static EnemyBase Create(Bilewater.Pack.EnemySpawn spawn)
        {
            return EnemyBase.Create<Miremite>(spawn, ActorName, Size, 0f, PlaceholderColor, false);
        }

        protected override void Configure()
        {
            MaxHp = 30;           // research §3 (RK) / pindrop.gg
            ContactDamage = 1;
            Geo = 3;              // TUNE
            Heavy = true;         // kinematic surface walker: a knockback velocity would carry it off its surface
            Body.gravityScale = 0f;
            Body.bodyType = RigidbodyType2D.Kinematic;
            Body.freezeRotation = false;
            Body.velocity = Vector2.zero;
        }

        private Vector2 BodyCentre { get { return Box.bounds.center; } }

        private static RayHit Ray(V2 o, V2 d, float dist)
        {
            RaycastHit2D h = Physics2D.Raycast(new Vector2(o.X, o.Y), new Vector2(d.X, d.Y), dist, TerrainMask);
            RayHit r = new RayHit();
            if (h.collider == null) return r;
            r.Hit = true;
            r.Point = new V2(h.point.x, h.point.y);
            r.Normal = new V2(h.normal.x, h.normal.y);
            r.Distance = h.distance;
            return r;
        }

        private static readonly TerrainRay RayFn = Ray;

        protected override IEnumerator Brain()
        {
            yield return Wait(Random.Range(0f, InitWaitMax));
            yield return Attach();
            Anim.Play(ClipWalk);
            crawling = true;
            while (true) yield return null; // movement runs in FixedUpdate
        }

        /// <summary>Finds the surface the spawn point was placed on and stands on it.</summary>
        private IEnumerator Attach()
        {
            Vector2 o = Home;
            // A spawn point inside terrain: step out along the first free direction.
            if (InsideTerrain(o))
            {
                bool freed = false;
                for (float r = 0.25f; r <= 2f && !freed; r += 0.25f)
                    for (int i = 0; i < 8 && !freed; i++)
                    {
                        float a = i * Mathf.PI * 0.25f + Mathf.PI * 0.5f;
                        Vector2 q = o + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r;
                        if (!InsideTerrain(q)) { o = q; freed = true; }
                    }
            }
            RayHit hit;
            if (!EnemyMath.NearestSurface(RayFn, new V2(o.x, o.y), SurfaceSearch, SurfaceRays, out hit))
            {
                // Nothing near: fall as a floor crawler first.
                Body.bodyType = RigidbodyType2D.Dynamic;
                Body.freezeRotation = true;
                Body.gravityScale = GravityScaleFor(GroundGravity);
                transform.position = o;
                float t = 0f;
                while (t < FallTimeout && !(Grounded && Body.velocity.y <= 0.05f)) { t += Time.deltaTime; yield return null; }
                Body.velocity = Vector2.zero;
                Body.gravityScale = 0f;
                Body.bodyType = RigidbodyType2D.Kinematic;
                Body.freezeRotation = false;
                Vector2 g;
                Vector2 feet = transform.position;
                if (!FindGround(feet + new Vector2(0f, 0.3f), 0.2f, 1f, out g)) g = feet;
                hit = new RayHit { Hit = true, Point = new V2(g.x, g.y), Normal = new V2(0f, 1f), Distance = 1f };
            }
            st.P = hit.Point;
            st.N = hit.Normal.Normalized;
            st.N0 = st.N;
            st.Dir = FacingRight ? 1f : -1f;
            Pose(true);
        }

        private void Pose(bool teleport)
        {
            Vector2 p = new Vector2(st.P.X, st.P.Y);
            float ang = EnemyMath.UpAngle(st.N);
            if (teleport)
            {
                transform.position = new Vector3(p.x, p.y, transform.position.z);
                transform.rotation = Quaternion.Euler(0f, 0f, ang);
                Body.position = p;
                Body.rotation = ang;
            }
            else
            {
                Body.MovePosition(p);
                Body.MoveRotation(ang);
            }
        }

        private void FixedUpdate()
        {
            if (Dead || !crawling) return;
            Body.velocity = Vector2.zero;
            float before = st.Dir;
            EnemyMath.CrawlStep(RayFn, ref st, Size.x * 0.5f, Size.y, CrawlSpeed * Time.fixedDeltaTime);
            if (st.Dir != before) SetFacing(st.Dir > 0f);
            Pose(false);
        }

        private void Update()
        {
            if (Dead) return;
            if (RoomQuery.InWater(BodyCentre)) { drowned = true; Kill(); }
        }

        protected override IEnumerator DeathRoutine()
        {
            crawling = false;
            gameObject.layer = 26; // CORPSE
            Vector2 c = BodyCentre;
            if (drowned)
            {
                Anim.Play(true, ClipDrown);
                Vector2 start = transform.position;
                float t = 0f;
                while (t < DrownTime)
                {
                    t += Time.deltaTime;
                    Body.velocity = Vector2.zero;
                    transform.position = start + new Vector2(0f, -1.5f * Mathf.Clamp01(t / DrownTime));
                    Sprite.color = new Color(1f, 1f, 1f, 1f - Mathf.Clamp01(t / DrownTime));
                    yield return null;
                }
                Destroy(gameObject);
                yield break;
            }
            // Corpse: Fly Out (gravity, 0.2 s, speed clamp 15) -> pause mid-air and swell -> explode.
            Body.bodyType = RigidbodyType2D.Dynamic;
            Body.freezeRotation = true;
            Body.gravityScale = GravityScaleFor(GroundGravity);
            Body.velocity = new Vector2(st.N.X, st.N.Y) * 4f; // pops off its surface (wall/ceiling ones too)
            Anim.Play(true, ClipDeathAir);
            float f = 0f;
            while (f < CorpseFlyOut) { f += Time.deltaTime; if (Body.velocity.magnitude > 15f) Body.velocity = Body.velocity.normalized * 15f; yield return null; }
            Body.gravityScale = 0f;
            Body.velocity = Vector2.zero;
            yield return BileDeath.Swell(this, CorpseSwell, ClipSwell);
            c = BodyCentre;
            Explosion.Spawn(c, ExplosionRadius, 1, true, Explosion.BileGreen);
            Destroy(gameObject);
        }
    }

    /// <summary>Muckroach. pindrop.gg: 50 HP, Sinner's Road; the wiki calls the Bloatroach "a giant floating relative of
    /// the Muckroach". The only roach enemy placed in the Sinner's Road scenes (Dust_*) of the hk-fsms dump is
    /// "Dustroach" (36 placements), so it is mapped to that FSM (MEDIUM confidence; aliases "Dustroach" + "Muckroach").
    /// Control_Dustroach: Sleeping until "Wake Range" (most common box 15.14 x 5.25 at (0, +1.15) from the pivot) or
    /// damage -> Wake Pause 0.1-0.3 s -> Wake -> Wake Idle 0.4-0.9 s (cut short in Attack Range) -> Chase: AccelerateToX
    /// toward 14 u/s (factor 0.6 per frame); turns when it has passed the hero by 1 u (after a random 0-0.75 s), at walls
    /// and at ledges; "Attack Range" box 14.5 x 5.66 at (0, +0.13) + 0.5 s cooldown -> Attack Antic -> Attack Leap
    /// (vx = clamp(|dx|, 4, 7) * 2.2-2.9 toward her, vy 24-27) -> land -> Chase. NOT reproduced: wall scrabbling,
    /// gap leaps, barking, the leap's grab (it deals contact damage), resting off camera.</summary>
    public class Muckroach : BwEnemy
    {
        public const string ActorName = "Muckroach";

        // hk-fsms Control_Dustroach
        private const float WakePauseMin = 0.1f, WakePauseMax = 0.3f;
        private const float WakeIdleMin = 0.4f, WakeIdleMax = 0.9f;
        private const float RunSpeed = 14f, RunAccel = 0.6f;
        private const float PassDist = 1f, TurnDelayMax = 0.75f;
        private const float LeapXMin = 4f, LeapXMax = 7f, LeapMulMin = 2.2f, LeapMulMax = 2.9f;
        private const float LeapVyMin = 24f, LeapVyMax = 27f;
        private const float AttackCooldown = 0.5f;
        private const float WallRay = 2.5f, LedgeRay = 1f;
        // Detectors relative to the feet (pivot 1.19 u above them: body box offset -0.50, height 1.38).
        private const float PivotUp = 1.19f;
        private const float WakeW = 15.14f, WakeH = 5.25f, WakeOffY = 1.15f + PivotUp;
        private const float AttackW = 14.5f, AttackH = 5.66f, AttackOffY = 0.13f + PivotUp;

        // TUNE
        private const float WakeAnimTime = 0.4f;   // TUNE: "Wake" anim
        private const float TurnTime = 0.2f;       // TUNE: "Turn" anim
        private const float AnticTime = 0.35f;     // TUNE: "Antic" anim
        private const float LandTime = 0.3f;       // TUNE: "Land" anim

        private static readonly string[] ClipSleep = { "Sleep", "Rest", "Idle" };
        private static readonly string[] ClipWake = { "Wake", "Startle", "Idle" };
        private static readonly string[] ClipRun = { "Run", "Walk", "Idle" };
        private static readonly string[] ClipAntic = { "Antic", "Attack Antic", "Idle" };
        private static readonly string[] ClipLeap = { "Leap", "Jump", "Idle" };

        public static readonly Vector2 Size = new Vector2(2.45f, 1.38f); // scene dump (Dustroach): body box 2.45 x 1.38
        public static readonly Color PlaceholderColor = new Color(0.4f, 0.32f, 0.2f, 1f);

        protected override float ArtPivotAboveFeet { get { return PivotUp; } }

        public static EnemyBase Create(Bilewater.Pack.EnemySpawn spawn)
        {
            return EnemyBase.Create<Muckroach>(spawn, ActorName, Size, 1f, PlaceholderColor, false);
        }

        protected override void Configure()
        {
            MaxHp = 50;           // research §3 (W1/RK) / pindrop.gg
            ContactDamage = 1;
            Geo = 6;              // TUNE
            SetGravity(GroundGravity);
        }

        private bool HeroIn(float w, float h, float offY)
        {
            return HeroActive && EnemyMath.InBox(DxToHero, DyToHero, w, h, 0f, offY);
        }

        protected override IEnumerator Brain()
        {
            // Sleeping
            Anim.Play(true, ClipSleep);
            WasHit = false;
            while (!WasHit && !HeroIn(WakeW, WakeH, WakeOffY)) yield return null;
            if (!WasHit) yield return Wait(Random.Range(WakePauseMin, WakePauseMax));
            FaceHero();
            Anim.Play(true, ClipWake);
            yield return Wait(WakeAnimTime);
            Anim.Play(ClipIdle);
            float idle = Random.Range(WakeIdleMin, WakeIdleMax), t = 0f;
            while (t < idle && !HeroIn(AttackW, AttackH, AttackOffY)) { t += Time.deltaTime; FaceHero(); yield return null; }

            float cooldown = 0f;
            float passedFor = 0f, turnDelay = Random.Range(0f, TurnDelayMax);
            Anim.Play(ClipRun);
            while (true)
            {
                cooldown -= Time.deltaTime;
                if (!HeroActive) { VelX(Mathf.MoveTowards(Body.velocity.x, 0f, RunAccel * 60f * Time.deltaTime)); yield return null; continue; }

                if (cooldown <= 0f && Grounded && HeroIn(AttackW, AttackH, AttackOffY))
                {
                    yield return Attack();
                    cooldown = AttackCooldown;
                    passedFor = 0f;
                    Anim.Play(ClipRun);
                    continue;
                }

                bool passed = (FacingRight && DxToHero < -PassDist) || (!FacingRight && DxToHero > PassDist);
                passedFor = passed ? passedFor + Time.deltaTime : 0f;
                float look = Mathf.Abs(Body.velocity.x) * 0.06f; // ~one frame of braking distance at 14 u/s
                bool blocked = Grounded && (WallInDir(Dir, WallRay - Size.x * 0.5f + look) || LedgeAhead(LedgeRay + look));
                if ((passed && passedFor >= turnDelay) || blocked)
                {
                    yield return Turn();
                    passedFor = 0f;
                    turnDelay = Random.Range(0f, TurnDelayMax);
                    Anim.Play(ClipRun);
                    continue;
                }
                if (Grounded) VelX(Mathf.MoveTowards(Body.velocity.x, Dir * RunSpeed, RunAccel * 60f * Time.deltaTime));
                yield return null;
            }
        }

        private IEnumerator Turn()
        {
            VelX(0f); // stop at once: it must not run off the ledge it is turning at
            float t = 0f;
            while (t < TurnTime) { t += Time.deltaTime; VelX(0f); yield return null; }
            SetFacing(!FacingRight);
        }

        private IEnumerator Attack()
        {
            VelX(0f);
            FaceHero();
            Anim.Play(true, ClipAntic);
            yield return Wait(AnticTime);
            while (Recoiling) yield return null;
            float vx = Mathf.Clamp(Mathf.Abs(DxToHero), LeapXMin, LeapXMax) * Random.Range(LeapMulMin, LeapMulMax);
            FaceHero();
            Anim.Play(true, ClipLeap);
            Vel(Dir * vx, Random.Range(LeapVyMin, LeapVyMax));
            float t = 0f;
            yield return Wait(0.1f);
            while (t < 3f && !(Grounded && Body.velocity.y <= 0.05f))
            {
                t += Time.deltaTime;
                if (!Recoiling) VelX(Dir * vx); // SetVelocityByScale(X Speed) every frame in Attack Air
                if (WallInDir(Dir, 0.1f)) vx = 0f;
                yield return null;
            }
            VelX(0f);
            Anim.Play(true, ClipLand);
            yield return Wait(LandTime);
        }
    }
}
