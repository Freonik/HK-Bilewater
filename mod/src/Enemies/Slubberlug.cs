// Slubberlug (Silksong internal "Dustroach Pollywog", inferred), research §3.6.
// Dormant underwater. When the hero has been in Alert Range for 0.3 s it surfaces at an X near the hero
// (-10..+12 u, clamped to its pool), Spawn Antic (rises 1 u in 0.1 s, waits 0.75 s, tilted toward the jump),
// Leap Pullback (-10 u/s for 0.2 s), Leap Out (vx 6-9, vy 26-33), Falling. Water: Splash In -> Dormant.
// Ground: Flounder hops back toward the water. Death in the air: "Death Air" fling (-10, 15).
// NOT reproduced: the grab-and-drag of the hero (taking hero control is a soft-lock risk in HK); the leap simply
// deals contact damage (1 mask). The "Dustroach Pollywog Spawner" is handled by PollywogSpawnerProxy below.
using System;
using System.Collections;
using Bilewater.Actors;
using Bilewater.Pack;
using UnityEngine;
using URandom = UnityEngine.Random;

namespace Bilewater.Enemies
{
    public class Slubberlug : BwEnemy
    {
        public const string ActorName = "Dustroach Pollywog";

        // research §3.6 [FSM]
        private const float AlertDwell = 0.3f;
        private const float OffsetMin = -10f, OffsetMax = 12f;
        private const float AnticRise = 1f, AnticRiseTime = 0.1f, AnticWait = 0.75f;
        private const float PullbackSpeed = 10f, PullbackTime = 0.2f;
        private const float LeapVxMin = 6f, LeapVxMax = 9f, LeapVyMin = 26f, LeapVyMax = 33f;
        private const float FlounderVyMin = 12f, FlounderVyMax = 15f;
        private const float DeathAirVx = 10f, DeathAirVy = 15f;

        // TUNE
        private const float AlertRangeX = 12f;     // TUNE: "Alert Range" size unknown
        private const float AlertAbove = 10f;      // TUNE
        private const float FlounderVx = 5f;       // TUNE: research gives one speed (12-15) for the hop; used as vy
        private const float CooldownMin = 0.6f, CooldownMax = 1.8f; // TUNE: desync several pollywogs of one pool
        private const float TiltDeg = 20f;         // TUNE: cosmetic head tilt
        private const float FlounderTimeout = 6f;  // TUNE: safety; teleports home hidden

        private static readonly string[] ClipLeapAntic = { "Leap", "Spawn Antic", "Antic", "Idle" };
        private static readonly string[] ClipLeapOut = { "Leap Out", "Jump", "Leap", "Idle" };
        private static readonly string[] ClipFlounder = { "Flounder", "Land", "Idle" };
        private static readonly string[] ClipSplash = { "Splash In", "Splash", "Dive", "Idle" };

        public static readonly Vector2 Size = new Vector2(1.2f, 0.8f); // TUNE
        public static readonly Color PlaceholderColor = new Color(0.55f, 0.5f, 0.35f, 1f);
        private static readonly Color SplashColor = new Color(0.6f, 0.8f, 0.55f, 0.8f);

        private bool hasPool;
        private Rect pool;

        public static EnemyBase Create(EnemySpawn spawn)
        {
            return EnemyBase.Create<Slubberlug>(spawn, ActorName, Size, 1f, PlaceholderColor, false);
        }

        protected override void Configure()
        {
            MaxHp = 22;           // research §3 (RK)
            ContactDamage = 1;
            Geo = 3;              // TUNE
            SetGravity(GroundGravity);
            SetHidden(true); // hidden from the first frame (Start runs one frame later)
        }

        private float SurfaceY { get { return hasPool ? pool.yMax : Home.y; } }

        protected override IEnumerator Brain()
        {
            hasPool = RoomQuery.FindWater(Home + new Vector2(0f, 0.1f), 4f, out pool);
            SetHidden(true);
            yield return Wait(URandom.Range(0f, CooldownMax));
            while (true)
            {
                // ---- Dormant: hero must stay in Alert Range for 0.3 s ----
                float dwell = 0f;
                while (dwell < AlertDwell)
                {
                    dwell = HeroInAlert() ? dwell + Time.deltaTime : 0f;
                    yield return null;
                }

                // ---- choose the surfacing point ----
                float x = PickX();
                float sy = SurfaceY;
                float dir;
                float dx = HeroPos.x - x;
                // TUNE: research says random sign; we leap toward the hero when she is not right above.
                if (Mathf.Abs(dx) > 1f) dir = Mathf.Sign(dx); else dir = URandom.value < 0.5f ? -1f : 1f;

                // ---- Spawn Antic: head pops up, tilted toward the jump ----
                Vector2 start = new Vector2(x, sy - Size.y - 0.1f);
                transform.position = start;
                Body.bodyType = RigidbodyType2D.Kinematic;
                SetHidden(false);
                Body.velocity = Vector2.zero;
                SetFacing(dir > 0f);
                SpriteTf.localRotation = Quaternion.Euler(0f, 0f, dir > 0f ? TiltDeg : -TiltDeg);
                Anim.Play(true, ClipLeapAntic);
                Fx.Spawn(new Vector2(x, sy), 1.4f, SplashColor, 0.4f);
                float t = 0f;
                while (t < AnticRiseTime)
                {
                    t += Time.deltaTime;
                    transform.position = start + new Vector2(0f, AnticRise * Mathf.Clamp01(t / AnticRiseTime));
                    yield return null;
                }
                yield return Wait(AnticWait);

                while (Recoiling) yield return null;
                // ---- Leap Pullback ----
                // TUNE: the FSM speed (-10 u/s for 0.2 s) has no stated axis; used as a downward dip.
                Body.velocity = new Vector2(0f, -PullbackSpeed);
                yield return Wait(PullbackTime);

                while (Recoiling) yield return null;
                // ---- Leap Out ----
                Body.velocity = Vector2.zero;
                Body.bodyType = RigidbodyType2D.Dynamic;
                GravityOn();
                SpriteTf.localRotation = Quaternion.identity;
                Anim.Play(true, ClipLeapOut);
                Vel(dir * URandom.Range(LeapVxMin, LeapVxMax), URandom.Range(LeapVyMin, LeapVyMax));
                Fx.Spawn(new Vector2(x, sy), 2f, SplashColor, 0.4f);

                // ---- Falling ----
                yield return Wait(0.15f);
                int result = 0; // 1 = water, 2 = ground
                t = 0f;
                while (result == 0 && t < 4f)
                {
                    t += Time.deltaTime;
                    if (Body.velocity.y <= 0f)
                    {
                        if (RoomQuery.InWater(Feet + new Vector2(0f, 0.2f))) result = 1;
                        else if (Grounded) result = 2;
                    }
                    yield return null;
                }

                if (result == 2)
                {
                    // ---- Flounder back to the water ----
                    float ft = 0f;
                    while (ft < FlounderTimeout)
                    {
                        float target = hasPool ? Mathf.Clamp(Pos.x, pool.xMin + 0.5f, pool.xMax - 0.5f) : Home.x;
                        if (hasPool && Mathf.Abs(target - Pos.x) < 0.01f) target = pool.center.x; // on a rock inside the pool box
                        float s = target >= Pos.x ? 1f : -1f;
                        if (!hasPool && Mathf.Abs(target - Pos.x) < 0.6f) break;
                        SetFacing(s > 0f);
                        Anim.Play(true, ClipFlounder);
                        Vel(s * FlounderVx, URandom.Range(FlounderVyMin, FlounderVyMax));
                        yield return Wait(0.1f);
                        ft += 0.1f;
                        bool inWater = false;
                        while (ft < FlounderTimeout)
                        {
                            ft += Time.deltaTime;
                            if (Body.velocity.y <= 0f)
                            {
                                if (RoomQuery.InWater(Feet + new Vector2(0f, 0.2f))) { inWater = true; break; }
                                if (Grounded) break;
                            }
                            yield return null;
                        }
                        if (inWater) break;
                        VelX(0f);
                        yield return Wait(0.25f); // TUNE: pause between flounder hops
                        ft += 0.25f;
                    }
                }

                // ---- Splash In / Dormant ----
                Anim.Play(true, ClipSplash);
                Fx.Spawn(new Vector2(Pos.x, hasPool ? SurfaceY : Pos.y + 0.3f), 1.6f, SplashColor, 0.45f);
                SetHidden(true);
                SpriteTf.localRotation = Quaternion.identity;
                transform.position = hasPool ? new Vector2(Mathf.Clamp(Pos.x, pool.xMin, pool.xMax), pool.yMin + 0.1f) : Home;
                yield return Wait(URandom.Range(CooldownMin, CooldownMax));
            }
        }

        private bool HeroInAlert()
        {
            if (!HeroActive) return false;
            Vector2 h = HeroPos;
            float sy = SurfaceY;
            float minX = hasPool ? pool.xMin : Home.x;
            float maxX = hasPool ? pool.xMax : Home.x;
            if (h.x < minX - AlertRangeX || h.x > maxX + AlertRangeX) return false;
            return h.y >= sy - 1f && h.y <= sy + AlertAbove;
        }

        private float PickX()
        {
            float x = HeroPos.x + URandom.Range(OffsetMin, OffsetMax);
            if (hasPool) return Mathf.Clamp(x, pool.xMin + Size.x * 0.5f + 0.1f, pool.xMax - Size.x * 0.5f - 0.1f);
            // No pool known: stay close to home and never surface inside a wall.
            x = Mathf.Clamp(x, Home.x - 2f, Home.x + 2f);
            Vector2 c = new Vector2(x, Home.y + Size.y * 0.5f);
            if (InsideTerrain(c) || Physics2D.Linecast(Home + new Vector2(0f, Size.y * 0.5f), c, TerrainMask).collider != null)
                x = Home.x;
            return x;
        }

        protected override IEnumerator DeathRoutine()
        {
            gameObject.layer = 26; // CORPSE
            SpriteTf.localRotation = Quaternion.identity;
            if (Hidden) { Destroy(gameObject); yield break; }
            Body.bodyType = RigidbodyType2D.Dynamic;
            GravityOn();
            Anim.Play(true, ClipDeathAir);
            if (!Grounded) Body.velocity = new Vector2(-Dir * DeathAirVx, DeathAirVy);
            float t = 0f;
            while (t < 1.2f)
            {
                t += Time.deltaTime;
                if (t > 0.2f && RoomQuery.InWater(Feet)) break;
                yield return null;
            }
            float f = 0f;
            Color c = Sprite.color;
            while (f < 0.4f)
            {
                f += Time.deltaTime;
                Sprite.color = new Color(c.r, c.g, c.b, 1f - f / 0.4f);
                yield return null;
            }
            Destroy(gameObject);
        }
    }

    /// <summary>"Dustroach Pollywog Spawner": the pollywogs are its pooled children in Silksong. If the room lists
    /// no "Dustroach Pollywog" of its own, this inert proxy spawns PoolSize pollywogs at its position (one frame
    /// after the room is built, so RoomBuilder.Current.Level is readable). It never moves, is invisible and
    /// cannot be hit or damage the hero.</summary>
    public class PollywogSpawnerProxy : BwEnemy
    {
        public const string ActorName = "Dustroach Pollywog Spawner"; // never drawn (hidden)
        public const int PoolSize = 3;            // TUNE: pool size of the Silksong spawner unknown
        public const float Spacing = 2.5f;        // TUNE

        public static EnemyBase Create(EnemySpawn spawn)
        {
            return EnemyBase.Create<PollywogSpawnerProxy>(spawn, ActorName, new Vector2(0.5f, 0.5f), 0f,
                                                          Slubberlug.PlaceholderColor, false);
        }

        protected override void Configure()
        {
            MaxHp = 9999;
            Geo = 0;
            ContactDamage = 1;
            Invulnerable = true;
            Body.gravityScale = 0f;
            SetHidden(true); // hidden from the first frame (Start runs one frame later)
        }

        protected override IEnumerator Brain()
        {
            Contact.enabled = false;
            SetHidden(true);
            yield return null;
            yield return null;
            LevelData level = RoomQuery.CurrentLevel;
            if (level == null)
            {
                Modding.Logger.LogWarn("[Bilewater] Pollywog spawner: room data unavailable, assuming the pollywogs are listed separately.");
                yield break;
            }
            if (level.Enemies != null)
                foreach (EnemySpawn s in level.Enemies)
                    if (s != null && s.Type != null &&
                        string.Equals(EnemyRegistry.StripSuffix(s.Type), Slubberlug.ActorName, StringComparison.OrdinalIgnoreCase))
                        yield break; // the pack has explicit pollywogs
            for (int i = 0; i < PoolSize; i++)
            {
                EnemySpawn s = new EnemySpawn
                {
                    Type = Slubberlug.ActorName,
                    Path = (Spawn.Path ?? "Pollywog Spawner") + "/pollywog" + i,
                    X = Spawn.X + (i - (PoolSize - 1) * 0.5f) * Spacing,
                    Y = Spawn.Y,
                    FacingRight = Spawn.FacingRight,
                    Wave = Spawn.Wave
                };
                EnemyRegistry.Spawn(s);
            }
        }
    }
}
