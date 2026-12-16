// Swamp Stake Shooter + Swamp Stake Projectile (research bilewater.md §1.7 [FSM]):
// on TRAP each shooter spawns 3 stakes from its slots Stake L, M, R along the shooter's rotation. Each stake plays
// "Stake Appear" and launches 0.65 s later with +-2 deg random spread. Stakes stick in terrain and stop doing damage
// once stuck, can be parried (deflected +-5..10 deg) and disappear on contact with a water surface.
using System;
using System.Collections.Generic;
using Bilewater.Actors;
using Bilewater.Core;
using UnityEngine;

namespace Bilewater.World.Traps
{
    public class StakeShooter : TrapBase
    {
        public const string StakeActor = "Swamp Stake Projectile";
        public const float DefaultAppear = 0.65f;   // [FSM]
        public const float DefaultSpread = 2f;      // [FSM] +- deg
        public const float DefaultSpeed = 30f;      // TUNE: the Stilkin Trapper throws this projectile at 30 u/s (§3.2)
        public const float SlotSpacing = 0.6f;      // TUNE: slots when the pack has none
        public const float MinRefire = 0.3f;        // TUNE: ignore TRAPs closer than this (wire + hit in one frame)

        private readonly List<Vector2> slots = new List<Vector2>();
        private float angle, appear, spread, speed, lastFire = -10f;
        private int damage;

        public override void Init()
        {
            appear = Mathf.Max(0f, Data.P("appear", DefaultAppear));
            spread = Mathf.Abs(Data.P("spread", DefaultSpread));
            speed = Mathf.Clamp(Data.P("speed", DefaultSpeed), 2f, 80f);
            damage = Mathf.Clamp(Mathf.RoundToInt(Data.P("damage", 1f)), 1, 4);
            angle = Data.P("angle", Data.Rot);
            int n = Mathf.Clamp(Mathf.RoundToInt(Data.P("slots", 0f)), 0, 8);
            for (int i = 0; i < n; i++)
                if (Data.Has("s" + i + "x") && Data.Has("s" + i + "y"))
                    slots.Add(new Vector2(Data.P("s" + i + "x", Data.X), Data.P("s" + i + "y", Data.Y)));
            if (slots.Count == 0)
            {
                Vector2 c = new Vector2(Data.X, Data.Y);
                Vector2 across = Rot(new Vector2(1f, 0f), angle - 90f) * SlotSpacing;
                slots.Add(c - across); slots.Add(c); slots.Add(c + across);
            }
            angle = FixDirection(angle);
        }

        /// <summary>The pack's direction can be off by 180 deg (research only says "along the shooter's rotation"):
        /// if solid terrain is right in front of the middle slot and not behind it, fire the other way.</summary>
        private float FixDirection(float a)
        {
            Vector2 m = slots[slots.Count / 2];
            Vector2 d = Rot(Vector2.right, a);
            bool front = Physics2D.OverlapPoint(m + d * 1.2f, TrapUtil.TerrainMask) != null;
            bool back = Physics2D.OverlapPoint(m - d * 1.2f, TrapUtil.TerrainMask) != null;
            if (front && !back)
            {
                Log.Debug("Stake shooter " + Data.Path + ": terrain ahead, direction flipped");
                return a + 180f;
            }
            return a;
        }

        public static Vector2 Rot(Vector2 v, float deg)
        {
            float r = deg * Mathf.Deg2Rad, c = Mathf.Cos(r), s = Mathf.Sin(r);
            return new Vector2(v.x * c - v.y * s, v.x * s + v.y * c);
        }

        public override void Fire(bool doubleSwing)
        {
            if (Time.time - lastFire < MinRefire) return;
            lastFire = Time.time;
            foreach (Vector2 s in slots)
            {
                try { Stake.Spawn(Room, transform, s, angle, appear, spread, speed, damage); }
                catch (Exception e) { Log.Error("Stake of " + Data.Path, e); }
            }
        }
    }

    public class Stake : MonoBehaviour, IHitResponder
    {
        public const float Length = 1.6f;            // TUNE (placeholder size)
        public const float Width = 0.22f;
        public const float MaxFlight = 3f;           // TUNE: removed after this long in the air
        public const float StuckLife = 3f;           // TUNE: a stuck stake stays this long, then fades
        /// <summary>TUNE: rotation of the stake art relative to its flight direction (0: art points along +X).</summary>
        public static float ArtAngleOffset = 0f;

        private enum Phase { Appear, Fly, Stuck, Parried }

        private RoomBuilder.Room room;
        private Phase phase;
        private float t, appear, spreadDeg, speed, dirDeg;
        private Vector2 vel;
        private DamageHero dh;
        private Rigidbody2D body;
        private int damage;
        private SpriteRenderer sr;
        private bool dead;

        public static Stake Spawn(RoomBuilder.Room room, Transform parent, Vector2 pos, float angle, float appear,
                                  float spread, float speed, int damage)
        {
            GameObject go = new GameObject("BW Swamp Stake");
            go.SetActive(false);
            go.layer = EnemyBase.LayerEnemies;
            if (parent != null) go.transform.SetParent(parent, true);
            go.transform.position = new Vector3(pos.x, pos.y, 0f);
            go.transform.rotation = Quaternion.Euler(0f, 0f, angle);
            Rigidbody2D rb = go.AddComponent<Rigidbody2D>();
            rb.isKinematic = true;
            BoxCollider2D bc = go.AddComponent<BoxCollider2D>();
            bc.size = new Vector2(Length, Width);
            bc.isTrigger = true;
            DamageHero d = go.AddComponent<DamageHero>();
            d.hazardType = 1;
            d.damageDealt = 0; // harmless while appearing (HeroBox ignores .enabled, so damageDealt is the switch)
            d.shadowDashHazard = false;
            go.AddComponent<NonBouncer>();

            GameObject sgo = new GameObject("Sprite");
            sgo.transform.SetParent(go.transform, false);
            sgo.transform.localRotation = Quaternion.Euler(0f, 0f, ArtAngleOffset);
            SpriteRenderer r = sgo.AddComponent<SpriteRenderer>();
            r.sortingOrder = 11;
            SpriteAnimator anim = sgo.AddComponent<SpriteAnimator>();
            anim.Renderer = r;
            anim.Actor = ActorLibrary.Get(StakeShooter.StakeActor, new Color(0.55f, 0.42f, 0.25f, 1f), new Vector2(Length, Width));
            anim.Play(true, "Stake Appear", "Appear", "Idle");
            if (anim.Actor.IsPlaceholder) sgo.transform.localPosition = new Vector3(0f, -Width * 0.5f, 0f);

            Stake s = go.AddComponent<Stake>();
            s.room = room;
            s.dh = d;
            s.body = rb;
            s.damage = damage;
            s.sr = r;
            s.appear = appear;
            s.spreadDeg = spread;
            s.speed = speed;
            s.dirDeg = angle;
            s.phase = Phase.Appear;
            go.SetActive(true);
            return s;
        }

        private void FixedUpdate()
        {
            if (dead) return;
            try { Step(Time.fixedDeltaTime); }
            catch (Exception e) { Log.Error("Stake", e); Remove(); }
        }

        private void Step(float dt)
        {
            t += dt;
            switch (phase)
            {
                case Phase.Appear:
                    if (sr != null) sr.color = new Color(1f, 1f, 1f, Mathf.Clamp01(0.3f + t / Mathf.Max(0.01f, appear)));
                    if (t >= appear)
                    {
                        dirDeg += UnityEngine.Random.Range(-spreadDeg, spreadDeg); // [FSM] +-2 deg
                        Launch(dirDeg, true);
                    }
                    break;
                case Phase.Fly:
                case Phase.Parried:
                    if (t >= MaxFlight) { Remove(); return; }
                    Vector2 p = transform.position;
                    float step = vel.magnitude * dt;
                    Vector2 dir = vel.normalized;
                    RaycastHit2D hit = Physics2D.Raycast(p, dir, step + Length * 0.5f, TrapUtil.TerrainMask);
                    if (hit.collider != null && !hit.collider.isTrigger)
                    {
                        transform.position = hit.point - dir * (Length * 0.3f);
                        StickNow();
                        return;
                    }
                    if (body != null) body.MovePosition(p + dir * step); else transform.position = p + dir * step;
                    if (TrapUtil.InWater(room, p + dir * step)) { Remove(); return; } // [FSM] gone on water
                    break;
                case Phase.Stuck:
                    if (t > StuckLife - 0.4f && sr != null)
                        sr.color = new Color(1f, 1f, 1f, Mathf.Clamp01((StuckLife - t) / 0.4f));
                    if (t >= StuckLife) Remove();
                    break;
            }
        }

        private void Launch(float deg, bool harmful)
        {
            dirDeg = deg;
            vel = StakeShooter.Rot(Vector2.right, deg) * speed;
            transform.rotation = Quaternion.Euler(0f, 0f, deg);
            if (sr != null) sr.color = Color.white;
            dh.damageDealt = harmful ? damage : 0;
            phase = harmful ? Phase.Fly : Phase.Parried;
            t = 0f;
        }

        private void StickNow()
        {
            phase = Phase.Stuck;
            t = 0f;
            dh.damageDealt = 0; // [FSM] stuck stakes do no damage
            vel = Vector2.zero;
        }

        /// <summary>Parry: a hero attack on a flying stake knocks it away from the hero, +-5..10 deg off, harmless.</summary>
        public void Hit(HitInstance hit)
        {
            if (dead || phase != Phase.Fly || hit.DamageDealt <= 0) return;
            if (hit.AttackType != AttackTypes.Nail && hit.AttackType != AttackTypes.NailBeam) return;
            Vector2 away = (Vector2)transform.position - (Vector2)(EnemyBase.HeroTransform != null
                ? EnemyBase.HeroTransform.position : transform.position - (Vector3)vel.normalized);
            if (away.sqrMagnitude < 1e-4f) away = -vel;
            float baseDeg = Mathf.Atan2(away.y, away.x) * Mathf.Rad2Deg;
            float off = UnityEngine.Random.Range(5f, 10f) * (UnityEngine.Random.value < 0.5f ? -1f : 1f); // [FSM] +-5..10
            Launch(baseDeg + off, false);
            TrapUtil.Shake("SmallShake");
        }

        private void Remove()
        {
            if (dead) return;
            dead = true;
            if (dh != null) dh.damageDealt = 0;
            Destroy(gameObject);
        }
    }
}
