// Shared Stilkin skeleton (research §3.1 Control_Swamp Muckman, reused by §3.2 Swamp Muckman Tall):
// hidden in ground/water -> Dig Out / Water Exit -> evade hops (0-2) -> attack at the apex of a hop
// -> 35 % "Attack Again" with 1-2 more hops -> Dive Antic, dive, dig in / splash in -> Teleport Pause 2 s
// -> 50 % refill HP -> Reset Pause 2 s -> random hide node -> hidden again. Hidden Stilkin reshuffle to a random
// node every 5-9 s (6-9 s underwater). Death: 50 % respawn after 3 s (not in battle mode).
// ENEMY-FIDELITY: hide nodes = the spawn point plus water-surface points near it (RoomQuery.WaterSurfacePoints);
// ambush trigger = the FSM's two "Ambush Range" strips at |dx| ~ 10 u (hk-fsms collider dump, docs/ENEMIES.md).
using System.Collections;
using System.Collections.Generic;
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
        // ---- hk-fsms Control_Swamp Muckman_Muckman Pool (ENEMY-FIDELITY) ----
        protected const float JumpDistance = 10f;   // FSM var "Jump Distance" = 10 (Evade Dir: hop back when |dx| <= it)
        protected const float ShuffleMin = 5f, ShuffleMax = 9f;           // Hidden G / Hidden W: WaitRandom 5-9 -> SHUFFLE
        protected const float ShuffleWaterMin = 6f, ShuffleWaterMax = 9f; // Hidden Underwater: WaitRandom 6-9
        protected const float WaterAnticQTime = 0.2f;                     // Water Antic Q (ambush from underwater)
        protected const float WaterExitLowVyMin = 26f, WaterExitLowVyMax = 28f; // Water Exit Low
        protected const float ResetPause = 2f;      // Reset Pause after Refill HP?
        // Ambush Range (scene object dump, world units, relative to the hide point on the ground; the FSM pivot sits
        // 1.22 u above it): two strips 1.36-1.39 x 10.62 centred at x = -10.05 / +10.03, y = pivot + 2.64.
        protected const float AmbushInner = 9.35f, AmbushOuter = 10.73f;
        protected const float AmbushDyMin = 1.22f + 2.64f - 5.31f, AmbushDyMax = 1.22f + 2.64f + 5.31f;

        // ---- TUNE (ranges are FSM collider sizes / not in research) ----
        protected const float DigOutTime = 0.5f;    // TUNE: "Dig Out" anim length unknown
        protected const float DiveAnticTime = 0.35f; // TUNE
        protected const float DigInTime = 0.3f;     // TUNE
        protected const float EmergeRangeX = 4f;    // TUNE: battle "emerge range" half width
        // Water exits set only vy (SetVelocity2d x unset, FSM): they leap straight up.
        protected const float NodeRangeX = 14f, NodeRangeY = 8f, NodeStep = 3f; // TUNE: hide-node search around the spawn
        protected const int MaxNodes = 8;           // TUNE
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
            BuildNodes();
            // FSM Init -> Get Node: a random hide node (battle Stilkin stay on their wave spot).
            transform.position = Battle ? Home : RandomNode();
            SetHidden(true);
            yield return null;
            while (true)
            {
                bool airborne;
                bool attackAtApex = false;
                if (Battle)
                {
                    yield return BattleEmerge();
                    airborne = true;
                    attackAtApex = true; // Water Exit -> Emerge Choice -> Attack Antic
                }
                else
                {
                    yield return HideUntilAmbush();
                    bool water = HiddenInWater();
                    if (water)
                    {
                        yield return WaterExit(AmbushExitVy, WaterAnticQTime);
                        airborne = true;
                        attackAtApex = true; // Water Exit Low -> Emerge Choice -> Attack Antic
                    }
                    else { yield return DigOut(); airborne = false; }
                }
                yield return Engage(airborne, attackAtApex);
                yield return Retreat();
                yield return Wait(TeleportPause);
                if (Battle || landTimedOut)
                {
                    transform.position = Home;
                }
                else
                {
                    // Refill HP? (50 %), Reset Pause 2 s, then a random node (FSM Repick Node -> Get Node).
                    if (Random.value < RefillChance) Hp = MaxHp;
                    yield return Wait(ResetPause);
                    transform.position = RandomNode();
                }
            }
        }

        // ---- hide nodes (ENEMY-FIDELITY) ----
        private readonly List<Vector2> nodes = new List<Vector2>();
        private static readonly List<Vector2> scratch = new List<Vector2>();

        /// <summary>The spawn point plus up to MaxNodes-1 water-surface points within NodeRangeX/Y of it. Silksong
        /// Stilkin share a "Teleplane" node folder per room; the pack has no nodes, so water surfaces stand in.</summary>
        private void BuildNodes()
        {
            nodes.Clear();
            nodes.Add(Home);
            if (Battle) return;
            scratch.Clear();
            try { RoomQuery.WaterSurfacePoints(Home, NodeRangeX, NodeRangeY, NodeStep, scratch); }
            catch (System.Exception e) { Modding.Logger.LogWarn("[Bilewater] Stilkin hide nodes: " + e.Message); scratch.Clear(); }
            // Spread the picks over the list instead of taking only the nearest ones.
            int stride = Mathf.Max(1, Mathf.CeilToInt(scratch.Count / (float)(MaxNodes - 1)));
            for (int i = 0; i < scratch.Count && nodes.Count < MaxNodes; i += stride)
            {
                Vector2 n = scratch[i] + new Vector2(0f, -0.5f); // just under the surface: HiddenInWater() is true
                if ((n - Home).sqrMagnitude < 1f) continue;
                if (InsideTerrain(n)) continue;
                nodes.Add(n);
            }
        }

        protected Vector2 RandomNode()
        {
            if (nodes.Count == 0) return Home;
            return nodes[Random.Range(0, nodes.Count)];
        }

        /// <summary>Hidden G / W / Underwater: wait for the Ambush Range, reshuffling to a random node every 5-9 s
        /// (6-9 s underwater).</summary>
        private IEnumerator HideUntilAmbush()
        {
            float prevAbsDx = float.MaxValue;
            float shuffleAt = Time.time + (HiddenInWater() ? Random.Range(ShuffleWaterMin, ShuffleWaterMax)
                                                           : Random.Range(ShuffleMin, ShuffleMax));
            while (true)
            {
                if (HeroActive)
                {
                    Vector2 h = HeroPos;
                    Vector2 p = transform.position;
                    float adx = Mathf.Abs(h.x - p.x);
                    if (EnemyMath.AmbushStrip(prevAbsDx, adx, h.y - p.y, AmbushInner, AmbushOuter, AmbushDyMin, AmbushDyMax))
                        yield break;
                    prevAbsDx = adx;
                }
                else prevAbsDx = float.MaxValue;
                if (Time.time >= shuffleAt)
                {
                    yield return Wait(0.1f); // Quick Reset
                    transform.position = RandomNode();
                    prevAbsDx = float.MaxValue;
                    shuffleAt = Time.time + (HiddenInWater() ? Random.Range(ShuffleWaterMin, ShuffleWaterMax)
                                                             : Random.Range(ShuffleMin, ShuffleMax));
                }
                yield return null;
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

        /// <summary>Water Antic Q then Water Exit Low: leaps straight up out of the water it hides in.</summary>
        private IEnumerator WaterExit(float vy, float antic)
        {
            Vector2 p = transform.position;
            Rect w;
            if (RoomQuery.FindWater(p + new Vector2(0f, 0.2f), 2f, out w)) p.y = Mathf.Min(p.y + 0.4f, w.yMax) - 0.1f;
            transform.position = p;
            Fx.Spawn(p, 1.4f, SplashColor, 0.5f);
            yield return Wait(antic);
            SetHidden(false);
            GravityOn();
            FaceHero();
            Anim.Play(true, ClipJump);
            Vel(0f, vy);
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
            Vel(0f, BattleExitVy);
            Fx.Spawn(surface, 2f, water ? SplashColor : DirtColor, 0.4f);
        }

        /// <param name="attackAtApex">Water exits go straight to Attack Antic (FSM "Emerge Choice"), range or not.</param>
        private IEnumerator Engage(bool startAirborne, bool attackAtApex)
        {
            int hopsLeft = Random.Range(0, 3); // "Set Evade Hops": RandInt 0-2
            int attacks = 0;
            landedInWater = false;
            landTimedOut = false;

            if (startAirborne)
            {
                yield return WaitApex(2f, 0f);
                if (HeroActive && (CanAttack() || (attackAtApex && EmergeAttacksAlways)))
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

        /// <summary>vy of the ambush water exit (Stilkin: Water Exit Low 26-28).</summary>
        protected virtual float AmbushExitVy { get { return Random.Range(WaterExitLowVyMin, WaterExitLowVyMax); } }
        /// <summary>vy of the battle water exit (Stilkin: Water Exit 30-40).</summary>
        protected virtual float BattleExitVy { get { return Random.Range(WaterExitVyMin, WaterExitVyMax); } }

        /// <summary>Stilkin: water exits always attack at the apex (FSM). Trapper overrides (its flutter needs range).</summary>
        protected virtual bool EmergeAttacksAlways { get { return true; } }

        /// <summary>Hop direction (FSM Evade Dir): away when the hero is within Jump Distance (10 u), otherwise toward her.</summary>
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
