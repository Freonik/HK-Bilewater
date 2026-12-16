// Room spike ball `stake_trap_swing(_repeater)` (research bilewater.md §1.7 [FSM] Control_stake_trap_swing_repeater,
// rooms Shadow_05 and Shadow_10). Antic: 1.3 s of 0.15 u jitter + roof dust (small camera shake). Swing: angular
// velocity eases 0 -> 140 deg/s over 2.75 s until the trap reaches 181 / 359 deg, i.e. a half turn through straight
// down (a linear ramp covers 180 deg after ~2.66 s), then stops on the other side. "TRAP DOUBLE" swings straight back.
// The Groal arena ball is NOT built here (the boss code owns it: mod/src/Boss/SpikeBallTrap.cs).
// The ball's own art (pack sprites under the trap path) is re-parented to the rotating pivot; static hazard colliders
// the builder baked for the ball at its rest pose are removed and replaced by one moving circle.
using System;
using System.Collections;
using Bilewater.Actors;
using Bilewater.Core;
using UnityEngine;

namespace Bilewater.World.Traps
{
    public class SwingingSpikeBall : TrapBase
    {
        public const string ActorName = "stake_trap_swing";
        public const float DefaultAntic = 1.3f;     // [FSM]
        public const float Jitter = 0.15f;          // [FSM]
        public const float DefaultRamp = 2.75f;     // [FSM]
        public const float DefaultOmega = 140f;     // [FSM] deg/s
        public const float DefaultSweep = 180f;     // [FSM] 181 / 359 deg stops
        public const float AutoCooldown = 1.0f;     // TUNE: unlinked balls re-arm this long after a swing

        public bool Busy { get; private set; }

        private Transform pivot;      // rotates; holds the ball collider and the claimed art
        private Transform ball;
        private DamageHero dh;
        private LineRenderer line;
        private Material lineMat;     // created per ball: destroyed with it
        private float length, radius, antic, ramp, omega, sweep;
        private int damage;
        private float ballAngle;      // current world angle of the ball around the pivot (deg)
        private float delta;          // pivot rotation applied so far (deg)
        private int queued;
        private float autoReadyAt;
        private bool auto;

        public override void Init()
        {
            length = Mathf.Clamp(Data.P("length", 6f), 1f, 40f);
            radius = Mathf.Clamp(Data.P("radius", 1.4f), 0.3f, 4f);
            damage = Mathf.Clamp(Mathf.RoundToInt(Data.P("damage", 2f)), 1, 4);
            antic = Mathf.Max(0f, Data.P("antic", DefaultAntic));
            ramp = Mathf.Max(0.05f, Data.P("ramp", DefaultRamp));
            omega = Mathf.Clamp(Data.P("omega", DefaultOmega), 10f, 720f);
            sweep = Mathf.Clamp(Data.P("sweep", DefaultSweep), 10f, 360f);
            ballAngle = Mathf.Repeat(Data.P("angle", Data.Rot), 360f);
            auto = Data.P("auto", 1f) > 0f;

            GameObject pg = new GameObject("Pivot");
            pg.transform.SetParent(transform, false);
            pg.transform.position = new Vector3(Data.X, Data.Y, 0f);
            pivot = pg.transform;

            GameObject b = new GameObject("Ball");
            b.layer = EnemyBase.LayerEnemies;
            b.transform.SetParent(pivot, false);
            float r = ballAngle * Mathf.Deg2Rad;
            b.transform.localPosition = new Vector3(Mathf.Cos(r) * length, Mathf.Sin(r) * length, 0f);
            ball = b.transform;
            Rigidbody2D rb = b.AddComponent<Rigidbody2D>();
            rb.isKinematic = true;
            CircleCollider2D col = b.AddComponent<CircleCollider2D>();
            col.radius = radius;
            col.isTrigger = true;
            dh = b.AddComponent<DamageHero>();
            dh.hazardType = 1; // a moving ball: a normal hit with knockback, not a hazard respawn
            dh.damageDealt = 0;
            dh.shadowDashHazard = false;
            b.AddComponent<NonBouncer>();

            TrapClaim claim = TrapClaim.Collect(Room, Data.Path);
            foreach (GameObject g in claim.BuiltColliders) Destroy(g);      // static copies of the ball's hazard
            foreach (Transform t in claim.Sprites) t.SetParent(pivot, true); // the art swings with the pivot
            if (claim.Sprites.Count == 0)
            {
                GameObject sgo = new GameObject("Sprite");
                sgo.transform.SetParent(b.transform, false);
                SpriteRenderer sr = sgo.AddComponent<SpriteRenderer>();
                sr.sortingOrder = 9;
                SpriteAnimator sa = sgo.AddComponent<SpriteAnimator>();
                sa.Renderer = sr;
                sa.Actor = ActorLibrary.Get(ActorName, new Color(0.25f, 0.22f, 0.18f, 1f), new Vector2(radius * 2f, radius * 2f));
                sa.Play("Idle", "Swing", "Loop");
                if (sa.Actor.IsPlaceholder) sgo.transform.localPosition = new Vector3(0f, -radius, 0f);
                try
                {
                    line = gameObject.AddComponent<LineRenderer>();
                    line.positionCount = 2;
                    line.startWidth = 0.12f;
                    line.endWidth = 0.12f;
                    lineMat = new Material(Shader.Find("Sprites/Default"));
                    line.sharedMaterial = lineMat;
                    line.startColor = new Color(0.2f, 0.18f, 0.15f, 1f);
                    line.endColor = line.startColor;
                    line.sortingOrder = 8;
                }
                catch (Exception) { line = null; }
            }
            Place(Vector2.zero);
        }

        private void Place(Vector2 jitter)
        {
            pivot.position = new Vector3(Data.X + jitter.x, Data.Y + jitter.y, 0f);
            pivot.rotation = Quaternion.Euler(0f, 0f, delta);
            if (line != null)
            {
                line.SetPosition(0, new Vector3(pivot.position.x, pivot.position.y, 0.03f));
                line.SetPosition(1, new Vector3(ball.position.x, ball.position.y, 0.03f));
            }
        }

        public override void Fire(bool doubleSwing)
        {
            queued = Mathf.Min(queued + (doubleSwing ? 2 : 1), 4);
            if (!Busy && isActiveAndEnabled) StartCoroutine(Run());
        }

        private void Update()
        {
            try
            {
                if (Linked || !auto || Busy || Time.time < autoReadyAt || !TrapUtil.HeroActive) return;
                // UNCERTAIN (research has no trigger for room balls besides TRAP): swing when the hero is under the arc
                Vector2 h = TrapUtil.HeroBounds().center;
                float dx = h.x - Data.X, dy = h.y - Data.Y;
                if (Mathf.Abs(dx) <= length + radius && dy < 0f && dy > -(length + radius + 4f)) Fire(false);
            }
            catch (Exception e) { Fail("Update", e); }
        }

        private IEnumerator Run()
        {
            Busy = true;
            dh.damageDealt = damage;
            TrapUtil.Shake("SmallShake"); // roof dust
            float end = Time.time + antic;
            while (Time.time < end)
            {
                Place(UnityEngine.Random.insideUnitCircle * Jitter);
                yield return null;
            }
            Place(Vector2.zero);
            while (queued > 0)
            {
                queued--;
                float a = Mathf.Repeat(ballAngle + delta, 360f);
                float c = Mathf.Cos(a * Mathf.Deg2Rad);
                float dir;
                if (Mathf.Abs(c) > 0.05f) dir = c < 0f ? 1f : -1f; // left side: CCW through 270; right side: CW
                else dir = TrapUtil.HeroBounds().center.x < Data.X ? -1f : 1f;
                float turned = 0f, t = 0f;
                while (turned < sweep)
                {
                    t += Time.deltaTime;
                    float w = omega * Mathf.Clamp01(t / ramp);            // [FSM] eased 0 -> 140 deg/s over 2.75 s
                    float d = Mathf.Min(Mathf.Max(w, 10f) * Time.deltaTime, sweep - turned); // TUNE: 10 deg/s floor
                    turned += d;
                    delta += dir * d;
                    Place(Vector2.zero);
                    yield return null;
                }
            }
            dh.damageDealt = 0;
            autoReadyAt = Time.time + AutoCooldown;
            Busy = false;
        }

        private void OnDisable()
        {
            if (dh != null) dh.damageDealt = 0;
            Busy = false;
            queued = 0;
        }

        private void OnDestroy()
        {
            if (lineMat != null) Destroy(lineMat);
            lineMat = null;
        }
    }
}
