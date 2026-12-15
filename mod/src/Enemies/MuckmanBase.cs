// Shared Stilkin skeleton (research §3.1 Control_Swamp Muckman, reused by §3.2 Swamp Muckman Tall):
// hidden in ground/water -> Dig Out / Water Exit -> evade hops (0-2) -> attack at the apex of a hop
// -> 35 % "Attack Again" with 1-2 more hops -> Dive Antic, dive, dig in / splash in -> Teleport Pause 2 s
// -> 50 % refill HP + reposition -> hidden again. Death: 50 % respawn after 3 s (not in battle mode).
using System.Collections;
using UnityEngine;

namespace Bilewater.Enemies
{
    public abstract class MuckmanBase : BwEnemy
    {
        // ---- research §3.1 [FSM] ----
        protected const float HopVxMin = 8f, HopVxMax = 12f;
        protected const float HopVyMin = 20f, HopVyMax = 28f;
        protected const float ShortHopVy = 18f, RoofCheck = 4f;
        protected const float WallBounceVx = 8f, WallBounceVy = 20f;
        protected const float AttackAgainChance = 0.35f;
        protected const float DiveVx = 5f, DiveVy = 10f;
        protected const float TeleportPause = 2f;
        protected const float RefillChance = 0.5f;
        protected const float RespawnDelay = 3f, RespawnChance = 0.5f;
        protected const float WaterAnticTime = 1f;
        protected const float WaterExitVyMin = 30f, WaterExitVyMax = 40f;

        // ---- TUNE (ranges are FSM collider sizes / not in research) ----
        protected const float AmbushRangeX = 10f;   // TUNE: "Ambush Range" size unknown
        protected const float AmbushRangeY = 6f;    // TUNE
        protected const float JumpDistance = 6f;    // TUNE: "Jump Distance" (hop away when the hero is closer)
        protected const float DigOutTime = 0.5f;    // TUNE: "Dig Out" anim length unknown
        protected const float DiveAnticTime = 0.35f; // TUNE
        protected const float DigInTime = 0.3f;     // TUNE
        protected const float EmergeRangeX = 4f;    // TUNE: battle "emerge range" half width
        protected const float EmergeVx = 4f;        // TUNE: sideways speed of a water exit (research gives only vy)
        protected const int MaxHopsPerEngage = 6;   // TUNE: safety cap
        protected const int MaxAttacksPerEngage = 3; // TUNE: cap for repeated 35 % rolls

        protected static readonly string[] ClipDigOut = { "Dig Out", "Emerge", "Appear", "Idle" };
        protected static readonly string[] ClipDiveAntic = { "Dive Antic", "Antic", "Idle" };
        protected static readonly string[] ClipDive = { "Dive", "Fall", "Air" };
        protected static readonly string[] ClipDigIn = { "Dig In", "Burrow", "Dive", "Idle" };

        protected static readonly Color DirtColor = new Color(0.45f, 0.38f, 0.25f, 0.8f);
        protected static readonly Color SplashColor = new Color(0.6f, 0.8f, 0.55f, 0.8f);

        private bool landedInWater;
        private bool landTimedOut;

        protected override void Configure()
        {
            MaxHp = 45;          // research §3 (RK)
            ContactDamage = 1;
            Geo = 8;             // TUNE
            SetGravity(GroundGravity);
            SetHidden(true); // hidden from the first frame (Start runs one frame later)
        }

        /// <summary>The attack performed at the apex of the attack hop.</summary>
        protected abstract IEnumerator Attack();
        /// <summary>Whether the attack may start at this apex.</summary>
        protected abstract bool CanAttack();

        protected override void OnDeath()
        {
            if (!Battle) Respawner.Schedule(Spawn, RespawnDelay, 0f, RespawnChance);
        }

        protected override IEnumerator Brain()
        {
            Home = ResolveGround(Home);
            transform.position = Home;
            SetHidden(true);
            yield return null;
            while (true)
            {
                bool airborne;
                if (Battle)
                {
                    yield return BattleEmerge();
                    airborne = true;
                }
                else
                {
                    while (!AmbushTriggered()) yield return null;
                    bool water = HiddenInWater();
                    if (water) { yield return WaterExit(Random.Range(HopVyMin, HopVyMax)); airborne = true; }
                    else { yield return DigOut(); airborne = false; }
                }
                yield return Engage(airborne);
                yield return Retreat();
                yield return Wait(TeleportPause);
                if (Battle || landTimedOut)
                {
                    transform.position = Home;
                }
                else if (Random.value < RefillChance)
                {
                    Hp = MaxHp;
                    transform.position = Home;
                }
            }
        }

        /// <summary>Spawn points of hidden Stilkin may sit inside the ground: move up to free space, then down to ground.</summary>
        protected static Vector2 ResolveGround(Vector2 p)
        {
            Vector2 q = p;
            for (int i = 0; i < 16 && InsideTerrain(q + new Vector2(0f, 0.05f)); i++) q.y += 0.25f;
            Vector2 g;
            if (RoomQuery.InWater(q + new Vector2(0f, 0.2f))) return q;
            if (FindGround(q, 0.2f, 4f, out g)) return g;
            return q;
        }

        private bool AmbushTriggered()
        {
            if (!HeroActive) return false;
            Vector2 h = HeroPos;
            Vector2 p = transform.position;
            return Mathf.Abs(h.x - p.x) <= AmbushRangeX && Mathf.Abs(h.y - p.y) <= AmbushRangeY;
        }

        private bool HiddenInWater()
        {
            Vector2 p = transform.position;
            return RoomQuery.InWater(p + new Vector2(0f, 0.2f));
        }

        private IEnumerator DigOut()
        {
            Fx.Spawn((Vector2)transform.position + new Vector2(0f, 0.3f), 1.6f, DirtColor, 0.4f);
            SetHidden(false);
            GravityOn();
            FaceHero();
            Anim.Play(true, ClipDigOut);
            yield return Wait(DigOutTime);
        }

        /// <summary>Leaps out of the water area the enemy is in (or at its position).</summary>
        private IEnumerator WaterExit(float vy)
        {
            Vector2 p = transform.position;
            Rect w;
            if (RoomQuery.FindWater(p + new Vector2(0f, 0.2f), 2f, out w)) p.y = w.yMax - 0.1f;
            transform.position = p;
            Fx.Spawn(p, 1.4f, SplashColor, 0.5f);
            yield return Wait(0.3f);
            SetHidden(false);
            GravityOn();
            FaceHero();
            Anim.Play(true, ClipJump);
            Vel(Mathf.Sign(DxToHero) * EmergeVx, vy);
            Fx.Spawn(p, 2f, SplashColor, 0.4f);
        }

        /// <summary>Battle/summon mode: Water Antic 1 s, then leap out (vy 30-40) at a random X in the emerge range.</summary>
        private IEnumerator BattleEmerge()
        {
            float x = Home.x + Random.Range(-EmergeRangeX, EmergeRangeX);
            Vector2 c = new Vector2(x, Home.y);
            if (InsideTerrain(c + new Vector2(0f, 0.5f)) || Physics2D.Linecast(Home + new Vector2(0f, 0.5f), c + new Vector2(0f, 0.5f), TerrainMask).collider != null)
                c = Home;
            Rect w;
            bool water = RoomQuery.FindWater(c + new Vector2(0f, 0.1f), 3f, out w);
            Vector2 surface = water ? new Vector2(c.x, w.yMax) : c;
            transform.position = water ? new Vector2(c.x, w.yMax - 0.1f) : c;
            float t = 0f;
            float nextFx = 0f;
            while (t < WaterAnticTime)
            {
                if (t >= nextFx) { Fx.Spawn(surface, 1.2f, water ? SplashColor : DirtColor, 0.45f); nextFx += 0.33f; }
                t += Time.deltaTime;
                yield return null;
            }
            SetHidden(false);
            GravityOn();
            FaceHero();
            Anim.Play(true, ClipJump);
            Vel(Mathf.Sign(DxToHero) * EmergeVx, Random.Range(WaterExitVyMin, WaterExitVyMax));
            Fx.Spawn(surface, 2f, water ? SplashColor : DirtColor, 0.4f);
        }

        private IEnumerator Engage(bool startAirborne)
        {
            int hopsLeft = Random.Range(0, 3); // "Set Evade Hops": RandInt 0-2
            int attacks = 0;
            landedInWater = false;
            landTimedOut = false;

            if (startAirborne)
            {
                yield return WaitApex(2f, 0f);
                if (HeroActive && CanAttack())
                {
                    yield return Attack();
                    attacks++;
                }
                yield return WaitLand();
                if (landedInWater || landTimedOut) yield break;
                if (attacks > 0 && Random.value >= AttackAgainChance) yield break;
                if (attacks > 0) hopsLeft = Random.Range(1, 3);
            }

            for (int hop = 0; hop < MaxHopsPerEngage; hop++)
            {
                if (!HeroActive) yield break;
                bool attackHop = hopsLeft <= 0;
                yield return Hop(attackHop);
                bool attacked = false;
                if (attackHop && HeroActive && CanAttack())
                {
                    yield return Attack();
                    attacked = true;
                    attacks++;
                }
                else hopsLeft--;
                yield return WaitLand();
                if (landedInWater || landTimedOut) yield break;
                if (attacked)
                {
                    if (attacks < MaxAttacksPerEngage && Random.value < AttackAgainChance) hopsLeft = Random.Range(1, 3);
                    else yield break;
                }
            }
        }

        /// <summary>Hop direction: away when the hero is closer than Jump Distance, otherwise toward her.</summary>
        protected virtual float HopDirection(bool attackHop)
        {
            float toHero = DxToHero >= 0f ? 1f : -1f;
            return Mathf.Abs(DxToHero) < JumpDistance ? -toHero : toHero;
        }

        private IEnumerator Hop(bool attackHop)
        {
            while (Recoiling) yield return null;
            FaceHero();
            float dir = HopDirection(attackHop);
            float vy = RoofWithin(RoofCheck) ? ShortHopVy : Random.Range(HopVyMin, HopVyMax);
            Anim.Play(true, ClipJump);
            Vel(dir * Random.Range(HopVxMin, HopVxMax), vy);
            yield return WaitApex(2f, dir);
        }

        /// <summary>Waits for vy &lt; 0.1 (the FSM "Attack?" check), bouncing off walls in direction `dir`.</summary>
        private IEnumerator WaitApex(float timeout, float dir)
        {
            float t = 0f;
            int bounces = 0;
            while (t < timeout)
            {
                t += Time.deltaTime;
                if (t > 0.08f && Body.velocity.y < 0.1f) break;
                if (dir != 0f && bounces < 2 && WallInDir(dir, 0.15f))
                {
                    dir = -dir;
                    bounces++;
                    Vel(dir * WallBounceVx, WallBounceVy);
                }
                yield return null;
            }
            Anim.Play(ClipFall);
        }

        private IEnumerator WaitLand()
        {
            float t = 0f;
            landedInWater = false;
            landTimedOut = true;
            while (t < 4f)
            {
                t += Time.deltaTime;
                if (Body.velocity.y <= 0.05f)
                {
                    if (RoomQuery.InWater(Feet + new Vector2(0f, 0.2f))) { landedInWater = true; landTimedOut = false; break; }
                    if (Grounded) { landTimedOut = false; break; }
                }
                yield return null;
            }
            if (!landedInWater && !landTimedOut)
            {
                VelX(0f);
                Anim.Play(true, ClipLand);
            }
        }

        private IEnumerator Retreat()
        {
            if (!landedInWater && !landTimedOut)
            {
                FaceHero();
                VelX(0f);
                Anim.Play(true, ClipDiveAntic);
                yield return Wait(DiveAnticTime);
                float away = DxToHero >= 0f ? -1f : 1f; // TUNE: research gives (5, 10) without a reference side
                Anim.Play(true, ClipDive);
                Vel(away * DiveVx, DiveVy);
                yield return Wait(0.1f);
                yield return WaitLand();
            }
            if (landedInWater)
            {
                Fx.Spawn(Feet, 1.8f, SplashColor, 0.45f);
            }
            else if (!landTimedOut)
            {
                VelX(0f);
                Anim.Play(true, ClipDigIn);
                yield return Wait(DigInTime);
                Fx.Spawn(Feet + new Vector2(0f, 0.3f), 1.6f, DirtColor, 0.4f);
            }
            SetHidden(true);
            GravityOn();
        }
    }
}
