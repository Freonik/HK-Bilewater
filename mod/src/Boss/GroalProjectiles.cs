// Groal's projectiles (boss agent).
//   GroalGlob      = `Swamp Shaman Projectile` (Acid Spit glob), research bilewater.md §4.4 A "Projectile".
//   GroalExplosion = `Swamp Bounce Pod Explosion Shaman` (the glob's burst).
//   WaterVanish    = attached to Groal's fireballs (contract Projectile): they vanish on touching the pool (PC Gamer).
// Everything is kinematic with manual integration so the timings do not depend on Physics2D.gravity.
using Bilewater.Actors;
using UnityEngine;

namespace Bilewater.Boss
{
    public class GroalGlob : MonoBehaviour
    {
        public const string ActorName = "Swamp Shaman Projectile";
        public const float Radius = 0.55f;          // TUNE (not in research)
        public const float Gravity = 60f;           // TUNE: "Gravity 1" in Silksong units; same 60 u/s^2 as the enemies agent
        public const float Lifetime = 2f;           // [FSM] if it never lands
        public const int Damage = 1;                // TUNE (research §5.3: 1 mask for projectiles)

        private enum State { Fly, BounceAntic, SlowDown, Done }

        private Rigidbody2D body;
        private SpriteAnimator anim;
        private ArenaGeometry arena;
        private Vector2 vel;
        private State state;
        private float stateUntil;
        private float dieAt;
        private bool gravityOn = true;

        public static GroalGlob Spawn(Vector2 pos, Vector2 velocity, ArenaGeometry arena, Transform parent)
        {
            GameObject go = new GameObject("BW Groal Glob");
            go.SetActive(false);
            go.layer = EnemyBase.LayerEnemies;
            if (parent != null) go.transform.SetParent(parent, false);
            go.transform.position = new Vector3(pos.x, pos.y, 0f);

            Rigidbody2D rb = go.AddComponent<Rigidbody2D>();
            rb.isKinematic = true;
            rb.freezeRotation = true;
            rb.interpolation = RigidbodyInterpolation2D.Interpolate;

            CircleCollider2D col = go.AddComponent<CircleCollider2D>();
            col.radius = Radius;
            col.isTrigger = true;

            DamageHero dh = go.AddComponent<DamageHero>();
            dh.damageDealt = Damage;
            dh.hazardType = 1;

            GameObject sgo = new GameObject("Sprite");
            sgo.layer = EnemyBase.LayerEnemies;
            sgo.transform.SetParent(go.transform, false);
            SpriteRenderer sr = sgo.AddComponent<SpriteRenderer>();
            sr.sortingOrder = 11;
            SpriteAnimator sa = sgo.AddComponent<SpriteAnimator>();
            sa.Renderer = sr;
            sa.Actor = ActorLibrary.Get(ActorName, new Color(0.55f, 0.75f, 0.2f, 1f), new Vector2(Radius * 2f, Radius * 2f));
            sa.Play("Fly", "Glob Fly", "Idle", "Loop");
            sgo.transform.localPosition = new Vector3(0f, sa.Actor.IsPlaceholder ? -Radius : 0f, 0f);

            GroalGlob g = go.AddComponent<GroalGlob>();
            g.body = rb;
            g.anim = sa;
            g.arena = arena;
            g.vel = velocity;
            g.state = State.Fly;
            g.dieAt = Time.time + Lifetime;
            go.SetActive(true);
            return g;
        }

        private void FixedUpdate()
        {
            if (state == State.Done) return;
            float dt = Time.fixedDeltaTime;
            Vector2 pos = body.position;

            switch (state)
            {
                case State.Fly:
                    if (Time.time >= dieAt) { Explode(); return; }
                    break;
                case State.BounceAntic:
                    // [FSM] Bounce Antic 0.25 s, "Glob Fly", X deceleration 0.98 (per frame at 60 fps).
                    vel.x *= Mathf.Pow(0.98f, dt * 60f);
                    if (Time.time >= stateUntil) { state = State.SlowDown; stateUntil = Time.time + 0.45f; gravityOn = false; }
                    break;
                case State.SlowDown:
                    // [FSM] Slow Down: gravity 0, deceleration 0.87, 0.45 s, then Explode.
                    vel *= Mathf.Pow(0.87f, dt * 60f);
                    if (Time.time >= stateUntil) { Explode(); return; }
                    break;
            }

            if (gravityOn) vel.y -= Gravity * dt;
            Vector2 step = vel * dt;
            float len = step.magnitude;
            if (len > 0f)
            {
                RaycastHit2D hit = Physics2D.CircleCast(pos, Radius * 0.8f, step / len, len, EnemyBase.TerrainMask);
                if (hit.collider != null && hit.distance > 0f)
                {
                    pos = hit.centroid + hit.normal * 0.05f;
                    OnTerrain(hit.normal);
                    body.MovePosition(pos);
                    return;
                }
            }
            pos += step;
            if (arena != null && arena.InWater(pos) && state == State.Fly)
            {
                // The pool surface counts as ground for the bounce (the pool bottom would be hidden underwater).
                pos.y = arena.WaterY + Radius;
                OnTerrain(Vector2.up);
            }
            body.MovePosition(pos);
        }

        private void OnTerrain(Vector2 normal)
        {
            if (state == State.Fly)
            {
                // [FSM] first ground contact: "Glob Bounce", re-launch with the same vx and vy 15-22,
                // then Bounce Antic (0.25 s) -> Slow Down (0.45 s) -> Explode, i.e. it bursts on the way up.
                anim.Play(true, "Glob Bounce", "Bounce", "Fly", "Idle");
                if (normal.y > 0.5f) vel = new Vector2(vel.x, Random.Range(15f, 22f));
                else vel = new Vector2(-vel.x * 0.5f, Mathf.Max(vel.y, 6f)); // wall contact: TUNE (not in research)
                BeginAntic();
                return;
            }
            vel = Vector2.zero; // already bouncing: stick until it bursts
        }

        private void BeginAntic()
        {
            if (state == State.BounceAntic || state == State.SlowDown || state == State.Done) return;
            state = State.BounceAntic;
            stateUntil = Time.time + 0.25f;
            anim.Play(true, "Bounce Antic", "Glob Fly", "Fly", "Idle");
        }

        private void OnTriggerEnter2D(Collider2D other)
        {
            if (state == State.Done || other == null) return;
            int layer = other.gameObject.layer;
            if (layer == 9 || layer == 20) { Explode(); return; }      // PLAYER / HERO_BOX: explodes on the hero
            if (layer == 17 && state == State.Fly)                        // HERO_ATTACK: tinked by the nail
            {
                // [FSM] tinked in the air -> straight to Bounce Antic. Knocked away from the hero (TUNE speed).
                Vector2 away = (Vector2)transform.position - (Vector2)other.transform.position;
                if (away.sqrMagnitude < 0.01f) away = Vector2.up;
                vel = away.normalized * 14f;
                BeginAntic();
            }
        }

        public void Explode()
        {
            if (state == State.Done) return;
            state = State.Done;
            GroalExplosion.Spawn(transform.position, transform.parent);
            Destroy(gameObject);
        }
    }

    public class GroalExplosion : MonoBehaviour
    {
        public const string ActorName = "Swamp Bounce Pod Explosion Shaman";
        public const float Radius = 1.6f;     // TUNE
        public const float ActiveTime = 0.2f; // TUNE: damaging window
        public const float Life = 0.5f;       // TUNE
        public const int Damage = 1;          // TUNE

        public static GroalExplosion Spawn(Vector2 pos, Transform parent)
        {
            GameObject go = new GameObject("BW Groal Glob Explosion");
            go.SetActive(false);
            go.layer = EnemyBase.LayerEnemies;
            if (parent != null) go.transform.SetParent(parent, false);
            go.transform.position = new Vector3(pos.x, pos.y, 0f);
            Rigidbody2D rb = go.AddComponent<Rigidbody2D>();
            rb.isKinematic = true;
            CircleCollider2D col = go.AddComponent<CircleCollider2D>();
            col.radius = Radius;
            col.isTrigger = true;
            DamageHero dh = go.AddComponent<DamageHero>();
            dh.damageDealt = Damage;
            dh.hazardType = 1;
            go.AddComponent<NonBouncer>(); // REVIEW_AI: no nail recoil/pogo off a blast (layer 11 trigger)

            GameObject sgo = new GameObject("Sprite");
            sgo.transform.SetParent(go.transform, false);
            SpriteRenderer sr = sgo.AddComponent<SpriteRenderer>();
            sr.sortingOrder = 12;
            SpriteAnimator sa = sgo.AddComponent<SpriteAnimator>();
            sa.Renderer = sr;
            sa.Actor = ActorLibrary.Get(ActorName, new Color(0.6f, 0.85f, 0.25f, 0.8f), new Vector2(Radius * 2f, Radius * 2f));
            sa.Play(true, "Explode", "Burst", "Explosion", "Idle");
            sgo.transform.localPosition = new Vector3(0f, sa.Actor.IsPlaceholder ? -Radius : 0f, 0f);

            GroalExplosion e = go.AddComponent<GroalExplosion>();
            e.col = col;
            e.dh = dh;
            e.sr = sr;
            e.t0 = Time.time;
            go.SetActive(true);
            return e;
        }

        private CircleCollider2D col;
        private DamageHero dh;
        private SpriteRenderer sr;
        private float t0;

        private void Update()
        {
            float t = Time.time - t0;
            if (t >= ActiveTime && col.enabled) { col.enabled = false; dh.enabled = false; dh.damageDealt = 0; }
            if (sr != null) { Color c = sr.color; c.a = Mathf.Clamp01(1f - t / Life); sr.color = c; }
            if (t >= Life) Destroy(gameObject);
        }
    }

    /// <summary>Removes a contract Projectile when it enters the pool.</summary>
    public class WaterVanish : MonoBehaviour
    {
        public ArenaGeometry Arena;
        private Projectile proj;

        private void Start() { proj = GetComponent<Projectile>(); }

        private void FixedUpdate()
        {
            if (Arena == null || proj == null) return;
            if (Arena.InWater(transform.position)) proj.Expire();
        }
    }
}
