// Slubberlug (Silksong internal "Dustroach Pollywog", inferred), research §3.6 + hk-fsms Control_Dustroach Pollywog,
// Detect Grab_Dustroach Pollywog, Control_Dustroach Pollywog Spawner, grab_hero_damage_start/_end (ENEMY-FIDELITY).
// Dormant underwater. When the hero has been in Alert Range for 0.3 s it surfaces at an X near the hero
// (-10..+12 u, edge-biased like the spawner, clamped to its pool), Spawn Antic (sinks 0.5 u then rises 1 u in 0.1 s,
// waits 0.75 s, tilted along the launch velocity), Leap Pullback (-10 u/s along the launch angle, decel 0.9, 0.2 s),
// Leap Out (vx 6-9 with a RANDOM sign, vy 26-33), Falling. Water: Splash In -> Dormant. Floor: Flounder hops toward
// home (angle 60-100 deg right / 80-120 deg left, 12-15 u/s) until it splashes in.
// GRAB (Detect Grab -> Grab Start): from Leap Out until it lands, touching a grabbable hero (see PollywogGrip.CanGrab)
// swallows her: bite 1 mask now (TakeQuickDamage 1; only taken when she has a spare mask, otherwise the leap just
// deals contact damage), hero hidden and pinned to the mouth, vy clamped to >= 15 ("Start Grab"), then Grab Air until
// it lands (Grab Land -> Throw Hero: release + 1 damage -> Flounder), splashes (Grab Splash: hero dropped into the
// water + 1 damage -> Splash In), or 2 s pass (FSM "Wait 2 -> LAND"). Killed while grabbing: Ungrab, 1 damage,
// Death Air. Also released (no damage) on any hit, hero death/hazard, scene transition, OnDisable/OnDestroy and a
// heartbeat watchdog. Death Air: fling away from the hero (10, 15). Pollywogs are pooled in Silksong (death returns
// them to Dormant), so outside battle waves a killed one comes back after 2 s.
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

        // hk-fsms Control_Dustroach Pollywog / Spawner
        private const float AlertDwell = 0.3f;                 // Spawner In Range: Wait 0.3
        private const float OffsetMin = -10f, OffsetMax = 12f; // Check Spawn Pos: FloatAddRandom -10..12
        private const float EdgeNearMin = 6f, EdgeNearMax = 12f, EdgeFarMin = -10f, EdgeFarMax = -6f; // Spawn R / Spawn L
        private const float AnticSink = 0.5f, AnticRise = 1f, AnticRiseTime = 0.1f, AnticWait = 0.75f;
        private const float PullbackSpeed = 10f, PullbackDecel = 0.9f, PullbackTime = 0.2f;
        private const float LeapVxMin = 6f, LeapVxMax = 9f, LeapVyMin = 26f, LeapVyMax = 33f;
        private const float FlounderSpeedMin = 12f, FlounderSpeedMax = 15f;
        private const float FlounderAngRMin = 60f, FlounderAngRMax = 100f; // Home R
        // Home L in the FSM is 70..110 (centred on straight up, likely a typo); mirrored here so it actually goes home.
        private const float FlounderAngLMin = 80f, FlounderAngLMax = 120f;
        private const float DeathAirVx = 10f, DeathAirVy = 15f, DeathAirMax = 2f;
        private const float GrabMinVy = 15f;      // Start Grab: FloatClamp(Velocity Y, 15, 100)
        private const float GrabAirTimeout = 2f;  // Grab Air: Wait 2 -> LAND
        private const int GrabBite = 1, GrabThrow = 1, UngrabDamage = 1;
        private const float RespawnDelay = 2f;    // Death Air (<= 2 s) -> Dormant: pooled, comes back

        // TUNE
        private const float AlertRangeX = 12f;     // TUNE: spawner "Alert Range" boxes are 26-176 u wide per room (scene dump); pool +- 12 u
        private const float AlertAbove = 10f;      // TUNE: the same boxes are 16-22 u tall around the surface
        private const float CooldownMin = 0.6f, CooldownMax = 1.8f; // TUNE: desync several pollywogs of one pool (Spawn Pause 0.8)
        private const float FlounderTimeout = 6f;  // TUNE: safety; teleports home hidden
        private const float GrabLandTime = 0.35f;  // TUNE: "Grab Land" anim length unknown

        private static readonly string[] ClipLeapAntic = { "Leap", "Spawn Antic", "Antic", "Idle" };
        private static readonly string[] ClipLeapOut = { "Leap Out", "Jump", "Leap", "Idle" };
        private static readonly string[] ClipFlounder = { "Flounder", "Land", "Idle" };
        private static readonly string[] ClipSplash = { "Splash In", "Splash", "Dive", "Idle" };
        private static readonly string[] ClipGrab = { "Grab", "Bite", "Leap", "Idle" };
        private static readonly string[] ClipGrabLand = { "Grab Land", "Land", "Idle" };

        public static readonly Vector2 Size = new Vector2(1.66f, 0.93f); // scene dump: body box 1.663 x 0.931
        public static readonly Color PlaceholderColor = new Color(0.55f, 0.5f, 0.35f, 1f);
        private static readonly Color SplashColor = new Color(0.6f, 0.8f, 0.55f, 0.8f);
        private static readonly Color MaggotColor = new Color(0.75f, 0.7f, 0.45f, 0.85f);

        private bool hasPool;
        private Rect pool;
        private float poolSurface;

        // grab
        private readonly PollywogGrip grip = new PollywogGrip();
        private bool grabWindow;
        private Vector2 heroColOffset = new Vector2(0f, -0.2f);
        private Vector2 heroColSize = new Vector2(0.5f, 1.3f);

        protected override float ArtPivotAboveFeet { get { return 0.53f; } } // box offset -0.06, height 0.93

        public static EnemyBase Create(EnemySpawn spawn)
        {
            return EnemyBase.Create<Slubberlug>(spawn, ActorName, Size, 1f, PlaceholderColor, false);
        }

        protected override void Configure()
        {
            MaxHp = 22;           // research §3 (RK) / pindrop.gg
            ContactDamage = 1;
            Geo = 3;              // TUNE
            SetGravity(GroundGravity);
            SetHidden(true); // hidden from the first frame (Start runs one frame later)
        }

        private float SurfaceY { get { return hasPool ? poolSurface : Home.y; } }

        private float SurfaceAt(float x)
        {
            if (!hasPool) return Home.y;
            Rect w;
            if (RoomQuery.FindWater(new Vector2(x, pool.yMax + 0.05f), 0.5f, out w)) return w.yMax;
            return poolSurface;
        }

        protected override IEnumerator Brain()
        {
            hasPool = RoomQuery.FindWater(Home + new Vector2(0f, 0.1f), 4f, out pool);
            poolSurface = hasPool ? pool.yMax : Home.y;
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

                // ---- Spawner: X near the hero, random launch sign (RandomlyFlipFloat) ----
                float x = PickX();
                float sy = SurfaceY;
                Vector2 launch = new Vector2(URandom.Range(LeapVxMin, LeapVxMax) * (URandom.value < 0.5f ? -1f : 1f),
                                             URandom.Range(LeapVyMin, LeapVyMax));
                float dir = Mathf.Sign(launch.x);
                float launchAng = Mathf.Atan2(launch.y, launch.x) * Mathf.Rad2Deg;

                // ---- Spawn Antic: sink 0.5, pop up 1 u in 0.1 s, wait 0.75 s, tilted along the launch ----
                Vector2 start = new Vector2(x, sy - Size.y * 0.5f - AnticSink);
                transform.position = start;
                Body.bodyType = RigidbodyType2D.Kinematic;
                SetHidden(false);
                Body.velocity = Vector2.zero;
                SetFacing(dir > 0f);
                FaceAngle(launchAng);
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
                // ---- Leap Pullback: -10 u/s along the antic angle, decelerating ----
                Body.velocity = -(Vector2)(launch.normalized * PullbackSpeed);
                t = 0f;
                while (t < PullbackTime) { t += Time.deltaTime; Damp(PullbackDecel); yield return null; }

                while (Recoiling) yield return null;
                // ---- Leap Out ----
                Body.velocity = Vector2.zero;
                Body.bodyType = RigidbodyType2D.Dynamic;
                GravityOn();
                Anim.Play(true, ClipLeapOut);
                Vel(launch);
                Fx.Spawn(new Vector2(x, sy), 2f, SplashColor, 0.4f);
                OpenGrabWindow();

                // ---- Falling (FaceAngle every frame) ----
                int result = 0; // 1 = water, 2 = ground
                t = 0f;
                while (result == 0 && t < 4f)
                {
                    t += Time.deltaTime;
                    FaceVelocity();
                    if (TryGrab())
                    {
                        yield return GrabRoutine();
                        result = grabResult;
                        break;
                    }
                    if (t > 0.15f && Body.velocity.y <= 0f)
                    {
                        if (RoomQuery.InWater(Feet + new Vector2(0f, 0.2f))) result = 1;
                        else if (Grounded) result = 2;
                    }
                    yield return null;
                }
                CloseGrabWindow();
                SetSpriteAngle(0f);

                if (result == 2) yield return Flounder();

                // ---- Splash In / Dormant ----
                Anim.Play(true, ClipSplash);
                Fx.Spawn(new Vector2(Pos.x, hasPool ? SurfaceAt(Pos.x) : Pos.y + 0.3f), 1.6f, SplashColor, 0.45f);
                yield return Wait(0.25f); // Splash In: Wait 0.25
                SetHidden(true);
                SetSpriteAngle(0f);
                transform.position = hasPool ? new Vector2(Mathf.Clamp(Pos.x, pool.xMin, pool.xMax), pool.yMin + 0.1f) : Home;
                yield return Wait(URandom.Range(CooldownMin, CooldownMax));
            }
        }

        /// <summary>Flounder: hops toward home at 12-15 u/s (angle by side) until it splashes into the water.</summary>
        private IEnumerator Flounder()
        {
            float ft = 0f;
            while (ft < FlounderTimeout)
            {
                float target = hasPool ? Mathf.Clamp(Pos.x, pool.xMin + 0.5f, pool.xMax - 0.5f) : Home.x;
                if (hasPool && Mathf.Abs(target - Pos.x) < 0.01f) target = pool.center.x; // on a rock inside the pool box
                if (!hasPool && Mathf.Abs(target - Pos.x) < 0.6f) yield break;
                bool right = target >= Pos.x;
                SetFacing(right);
                Anim.Play(true, ClipFlounder);
                float ang = right ? URandom.Range(FlounderAngRMin, FlounderAngRMax) : URandom.Range(FlounderAngLMin, FlounderAngLMax);
                float spd = URandom.Range(FlounderSpeedMin, FlounderSpeedMax);
                Vel(new Vector2(Mathf.Cos(ang * Mathf.Deg2Rad), Mathf.Sin(ang * Mathf.Deg2Rad)) * spd);
                Fx.Spawn(Feet, 0.9f, MaggotColor, 0.3f);
                yield return Wait(0.1f);
                ft += 0.1f;
                while (ft < FlounderTimeout)
                {
                    ft += Time.deltaTime;
                    if (Body.velocity.y <= 0f)
                    {
                        if (RoomQuery.InWater(Feet + new Vector2(0f, 0.2f))) yield break;
                        if (Grounded) break;
                    }
                    yield return null;
                }
                yield return null; // Flounder Land -> NextFrameEvent -> Flounder Air
                ft += Time.deltaTime;
            }
        }

        // =====================================================================================
        // Grab
        // =====================================================================================

        private int grabResult;

        private void OpenGrabWindow()
        {
            grabWindow = true;
            SuppressContactForGrab();
        }

        private void CloseGrabWindow()
        {
            grabWindow = false; // the last 0.1 s suppression simply expires
        }

        /// <summary>While the grab is possible, the plain contact hit is held back so the bite wins the race with
        /// HeroBox (the FSM's Body Damager and Grab Collider overlap the same way). When the hero cannot be grabbed
        /// (i-frames, shadow dash, one mask left, another pollywog holds her) contact damage applies as usual.</summary>
        private void SuppressContactForGrab()
        {
            HeroController h = HeroController.instance;
            if (grabWindow && !grip.Captured && PollywogGrip.CanGrab(h) && PollywogGrip.SpareHealth(h) >= GrabBite)
                ContactSuppressedUntil = Time.time + 0.1f;
        }

        private void FixedUpdate()
        {
            if (Dead) return;
            if (grabWindow) SuppressContactForGrab();
            if (grip.Captured) grip.Pin(MouthPoint);
        }

        protected override void LateUpdate()
        {
            base.LateUpdate();
            if (grip.Captured && !Dead) grip.Pin(MouthPoint);
        }

        private void Update()
        {
            // Watchdog: the coroutine that owns the hold stopped beating (crash / StopAllCoroutines).
            if (grip.HeartbeatLost)
            {
                Modding.Logger.LogWarn("[Bilewater] Slubberlug grip heartbeat lost; releasing the hero.");
                grip.RestoreAll();
                Contact.enabled = true;
            }
        }

        private Vector2 MouthPoint { get { return Centre - heroColOffset; } }

        private bool TryGrab()
        {
            if (!grabWindow || grip.Captured || Recoiling) return false;
            HeroController h = HeroController.instance;
            if (!PollywogGrip.CanGrab(h) || PollywogGrip.SpareHealth(h) < GrabBite) return false;
            Collider2D hc = null;
            try { hc = h.GetComponent<Collider2D>(); } catch (Exception) { }
            if (hc == null || !hc.enabled || !hc.bounds.Intersects(Box.bounds)) return false;
            heroColOffset = (Vector2)hc.bounds.center - (Vector2)h.transform.position;
            heroColSize = hc.bounds.size;
            if (!grip.Capture(h)) return false;
            // grab_hero_damage_start: TakeQuickDamage(1) (only reached with a spare mask, so it can never kill)
            try { h.TakeHealth(GrabBite); } catch (Exception e) { Modding.Logger.LogError("[Bilewater] Slubberlug bite: " + e.Message); }
            Fx.Spawn(Centre, 1.3f, new Color(1f, 1f, 1f, 0.9f), 0.25f);
            return true;
        }

        private IEnumerator GrabRoutine()
        {
            grabResult = 2;
            WasHit = false;
            Contact.enabled = false; // SetDamageHero(false) while she is in the mouth
            Anim.Play(true, ClipGrab);
            FaceHero();
            Body.velocity = new Vector2(Body.velocity.x, Mathf.Clamp(Body.velocity.y, GrabMinVy, 100f));
            SetSpriteAngle(0f);
            float t = 0f;
            int outcome = 0; // 1 land, 2 water, 3 abort (no damage)
            while (outcome == 0)
            {
                grip.Beat();
                t += Time.deltaTime;
                HeroController h = HeroController.instance;
                if (WasHit || h == null || h.cState.dead || h.cState.hazardDeath || GameManager.instance == null
                    || GameManager.instance.IsInSceneTransition) outcome = 3;
                else if (t >= GrabAirTimeout) outcome = 1;
                else if (t > 0.1f && Body.velocity.y <= 0f)
                {
                    if (RoomQuery.InWater(Feet + new Vector2(0f, 0.2f))) outcome = 2;
                    else if (Grounded) outcome = 1;
                }
                if (outcome == 0) yield return null;
            }

            if (outcome == 1)
            {
                // Grab Land -> Throw Hero
                VelX(0f);
                Anim.Play(true, ClipGrabLand);
                float g = 0f;
                while (g < GrabLandTime && !WasHit) { grip.Beat(); g += Time.deltaTime; Body.velocity = new Vector2(0f, Mathf.Min(0f, Body.velocity.y)); yield return null; }
                ReleaseHero(GrabThrow);
                grabResult = 2; // -> Flounder
            }
            else if (outcome == 2)
            {
                // Grab Splash: she is dragged into the (maggot) water; MaggotWater does the infestation.
                Fx.Spawn(Centre, 2.2f, MaggotColor, 0.5f);
                ReleaseHero(GrabThrow);
                grabResult = 1; // -> Splash In
            }
            else
            {
                ReleaseHero(0);
                grabResult = Grounded ? 2 : 0;
                if (grabResult == 0)
                {
                    // Keep falling normally until water or floor.
                    float f = 0f;
                    while (f < 3f)
                    {
                        f += Time.deltaTime;
                        if (Body.velocity.y <= 0f)
                        {
                            if (RoomQuery.InWater(Feet + new Vector2(0f, 0.2f))) { grabResult = 1; break; }
                            if (Grounded) { grabResult = 2; break; }
                        }
                        yield return null;
                    }
                }
            }
            Contact.enabled = true;
            ContactSuppressedUntil = Time.time + 0.5f; // no instant contact hit right after the throw
        }

        /// <summary>Releases the hero at a free spot at the mouth (never inside terrain).</summary>
        private void ReleaseHero(int damage)
        {
            if (!grip.Captured) return;
            grip.Release(SafeHeroPoint(), damage, gameObject);
        }

        private Vector2 SafeHeroPoint()
        {
            Vector2 baseP = MouthPoint;
            Vector2 size = heroColSize * 0.9f;
            for (int i = 0; i <= 8; i++)
            {
                Vector2 p = baseP + new Vector2(0f, 0.25f * i);
                if (Physics2D.OverlapBox(p + heroColOffset, size, 0f, TerrainMask) == null) return p;
            }
            return baseP;
        }

        protected override void OnHit(HitInstance hit, int damage)
        {
            base.OnHit(hit, damage);
            // Any hit while holding her lets go (the hero cannot attack from inside, but spells/allies can).
            if (grip.Captured && Hp > 0) { ReleaseHero(0); Contact.enabled = true; }
        }

        protected override void OnDeath()
        {
            // Ungrab: DamageHeroDirectly 1, then Death Air.
            if (grip.Captured) ReleaseHero(UngrabDamage);
            grabWindow = false;
            if (!Battle && !Hidden) Respawner.Schedule(Spawn, RespawnDelay, 0f, 1f);
        }

        private void OnDisable() { grip.RestoreAll(); }
        private void OnDestroy() { grip.RestoreAll(); }

        // =====================================================================================

        private void FaceAngle(float angleDeg)
        {
            SetSpriteAngle(FacingRight ? angleDeg : angleDeg - 180f);
        }

        private void FaceVelocity()
        {
            Vector2 v = Body.velocity;
            if (v.sqrMagnitude < 0.25f) return;
            if (Mathf.Abs(v.x) > 0.05f) SetFacing(v.x > 0f);
            FaceAngle(Mathf.Atan2(v.y, v.x) * Mathf.Rad2Deg);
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
            float hx = HeroPos.x;
            float x;
            // Spawner "Check Spawn Pos": near the left pool edge always spawn to her right (6..12), near the right edge
            // to her left (-10..-6), otherwise -10..+12.
            if (hasPool && hx < pool.xMin + 6f) x = hx + URandom.Range(EdgeNearMin, EdgeNearMax);
            else if (hasPool && hx > pool.xMax - 6f) x = hx + URandom.Range(EdgeFarMin, EdgeFarMax);
            else x = hx + URandom.Range(OffsetMin, OffsetMax);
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
            SetSpriteAngle(0f);
            if (Hidden) { Destroy(gameObject); yield break; }
            Body.bodyType = RigidbodyType2D.Dynamic;
            GravityOn();
            Anim.Play(true, ClipDeathAir);
            // Death Air: FaceObject(hero) then SetVelocityByScale(-10, 15): flung away from the hero.
            FaceHero();
            if (!Grounded) Body.velocity = new Vector2(-Dir * DeathAirVx, DeathAirVy);
            float t = 0f;
            while (t < DeathAirMax)
            {
                t += Time.deltaTime;
                if (t > 0.2f && (RoomQuery.InWater(Feet) || (Grounded && Body.velocity.y <= 0f))) break;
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
