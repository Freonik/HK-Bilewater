// Shared helpers for the Bilewater regular enemies (enemies agent). Not a contract file.
// All AI timing is fixed (never derived from clip lengths) so it works with the placeholder actor
// that only has an "Idle" clip. Clip names are candidate lists; ActorSprites.Find falls back to substring
// matches and SpriteAnimator keeps the current clip when nothing matches.
using System.Collections;
using Bilewater.Actors;
using UnityEngine;

namespace Bilewater.Enemies
{
    public abstract class BwEnemy : EnemyBase
    {
        // ---- shared clip candidate lists (static: no per-call params allocation) ----
        protected static readonly string[] ClipIdle = { "Idle", "Rest", "Fly", "Hover" };
        protected static readonly string[] ClipWalk = { "Walk", "Run", "Move", "Crawl" };
        protected static readonly string[] ClipFly = { "Fly", "Idle", "Hover" };
        protected static readonly string[] ClipJump = { "Jump", "Hop", "Launch", "Air", "Idle" };
        protected static readonly string[] ClipFall = { "Fall", "Air", "Jump", "Idle" };
        protected static readonly string[] ClipLand = { "Land", "Idle" };
        protected static readonly string[] ClipTurn = { "Turn", "Idle" };
        protected static readonly string[] ClipStartle = { "Startle", "Alert", "Wake", "Idle" };
        protected static readonly string[] ClipDeathAir = { "Death Air", "Death", "Die", "Dead" };

        /// <summary>Effective gravity (u/s^2) used for ground enemies. TUNE: Silksong's project gravity is not
        /// in the research; 60 u/s^2 makes the FSM hop speeds (vy 20-28) give 3-6.5 u hops.</summary>
        public const float GroundGravity = 60f; // TUNE

        /// <summary>Part of a battle wave (gauntlet): no respawn, battle entrances.</summary>
        public bool Battle { get { return Spawn != null && Spawn.Wave >= 0; } }

        /// <summary>Squits and Miremites: killed by (and chain) bile explosions.</summary>
        public virtual bool IsBile { get { return false; } }

        public bool Hidden { get; private set; }

        protected Vector2 Home;
        protected bool WasHit;
        private float baseGravity;

        /// <summary>Rigidbody gravityScale that yields `effective` u/s^2 with the current Physics2D.gravity.</summary>
        public static float GravityScaleFor(float effective)
        {
            float g = Mathf.Abs(Physics2D.gravity.y);
            return g < 0.01f ? 1f : effective / g;
        }

        protected void SetGravity(float effective)
        {
            baseGravity = GravityScaleFor(effective);
            Body.gravityScale = baseGravity;
        }

        protected void GravityOff() { Body.gravityScale = 0f; }
        protected void GravityOn() { Body.gravityScale = baseGravity; }

        /// <summary>Height of the Silksong GameObject pivot above the bottom of the body box (scene dump:
        /// -(collider offset.y - size.y / 2)). Extracted art is anchored at that pivot (bwx/sprites.py: "pivot at the
        /// sprite's local origin (the GameObject position)") while our body box stands on the root, so real art is
        /// lifted by this much. Placeholder boxes are drawn from the root up and need no offset.</summary>
        protected virtual float ArtPivotAboveFeet { get { return 0f; } }

        /// <summary>Local position of the "Sprite" child when not rotated.</summary>
        protected Vector2 ArtBase { get; private set; }

        private void ApplyArtOffset()
        {
            bool realArt = Anim != null && Anim.Actor != null && !Anim.Actor.IsPlaceholder;
            ArtBase = realArt ? new Vector2(0f, ArtPivotAboveFeet) : Vector2.zero;
            if (Sprite != null) SpriteTf.localPosition = ArtBase;
        }

        /// <summary>Cosmetic sprite rotation about the body-box centre (not about the art pivot, which for placeholder
        /// boxes is the bottom edge and would swing the picture off the hurtbox).</summary>
        protected void SetSpriteAngle(float deg)
        {
            if (Sprite == null) return;
            Quaternion q = Quaternion.Euler(0f, 0f, deg);
            Vector2 c = Box != null ? Box.offset : Vector2.zero;
            Vector2 rel = ArtBase - c;
            SpriteTf.localRotation = q;
            SpriteTf.localPosition = c + (Vector2)(q * rel);
        }

        protected virtual void Start()
        {
            ApplyArtOffset();
            Home = transform.position;
            StartCoroutine(Brain());
        }

        /// <summary>Main AI coroutine. Stopped by EnemyBase.Kill (StopAllCoroutines).</summary>
        protected abstract IEnumerator Brain();

        protected override void OnHit(HitInstance hit, int damage)
        {
            WasHit = true;
        }

        // ---- movement helpers that respect knockback ----
        protected void Vel(Vector2 v) { if (!Recoiling && Body != null) Body.velocity = v; }
        protected void Vel(float x, float y) { Vel(new Vector2(x, y)); }
        protected void VelX(float vx) { if (!Recoiling) SetVelocityX(vx); }

        /// <summary>Multiplies velocity by `perFrame` once per 60 fps frame (PlayMaker DecelerateV2 style).</summary>
        protected void Damp(float perFrame)
        {
            if (Recoiling || Body == null) return;
            Body.velocity *= Mathf.Pow(perFrame, Time.deltaTime * 60f);
        }

        /// <summary>Moves velocity toward `target`, `perFrame` u/s per 60 fps frame, clamped to `max`.</summary>
        protected void Accelerate(Vector2 dir, float perFrame, float max)
        {
            if (Recoiling || Body == null) return;
            Vector2 v = Body.velocity + dir * (perFrame * Time.deltaTime * 60f);
            if (v.sqrMagnitude > max * max) v = v.normalized * max;
            Body.velocity = v;
        }

        /// <summary>HK DistanceFly: approach the hero until `distance`, back off when closer; optional min height above her.</summary>
        protected void DistanceFly(float distance, float maxSpeed, float accel, float minAbove)
        {
            if (Recoiling || Body == null) return;
            Vector2 hero = HeroPos;
            Vector2 d = Pos - hero;
            float m = d.magnitude;
            Vector2 n = m > 0.001f ? d / m : Vector2.up;
            Vector2 dir = m > distance ? -n : n;
            if (minAbove > 0f && Pos.y < hero.y + minAbove) dir.y = 1f;
            Accelerate(dir.normalized, accel, maxSpeed);
        }

        /// <summary>Hide in ground/water: no physics (no hurtbox, no contact damage), invisible.</summary>
        protected void SetHidden(bool hidden)
        {
            Hidden = hidden;
            if (Body != null)
            {
                Body.velocity = Vector2.zero;
                Body.simulated = !hidden;
            }
            if (Sprite != null) Sprite.enabled = !hidden;
        }

        protected IEnumerator Wait(float seconds)
        {
            while (seconds > 0f) { seconds -= Time.deltaTime; yield return null; }
        }

        /// <summary>Waits up to `seconds` but stops early when the enemy is hit.</summary>
        protected IEnumerator WaitOrHit(float seconds)
        {
            WasHit = false;
            while (seconds > 0f && !WasHit) { seconds -= Time.deltaTime; yield return null; }
        }

        /// <summary>Called by bile explosions on IsBile enemies.</summary>
        public virtual void ChainDetonate() { if (!Dead) Kill(); }

        /// <summary>Feet point (bottom centre of the body box), valid while not hidden.</summary>
        protected Vector2 Feet
        {
            get { Vector2 p = Pos; return new Vector2(p.x + Box.offset.x, p.y + Box.offset.y - Box.size.y * 0.5f); }
        }

        protected Vector2 Centre
        {
            get { Vector2 p = Pos; return p + Box.offset; }
        }

        /// <summary>Wall within `dist` in direction `sign` (independent of facing).</summary>
        protected bool WallInDir(float sign, float dist)
        {
            Vector2 c = Centre;
            return Physics2D.Raycast(c, new Vector2(sign, 0f), Box.size.x * 0.5f + dist, TerrainMask).collider != null;
        }

        protected bool RoofWithin(float dist)
        {
            Vector2 c = Centre;
            return Physics2D.Raycast(c, Vector2.up, Box.size.y * 0.5f + dist, TerrainMask).collider != null;
        }

        /// <summary>Ground point under `p` within `maxDown` (starting `up` above p). False when none or when the
        /// start point is inside terrain.</summary>
        public static bool FindGround(Vector2 p, float up, float maxDown, out Vector2 ground)
        {
            RaycastHit2D h = Physics2D.Raycast(p + new Vector2(0f, up), Vector2.down, up + maxDown, TerrainMask);
            if (h.collider != null && h.distance > 0.001f) { ground = h.point; return true; }
            ground = p;
            return false;
        }

        public static bool InsideTerrain(Vector2 p)
        {
            return Physics2D.OverlapPoint(p, TerrainMask) != null;
        }

        protected bool HeroWithin(float range)
        {
            return HeroActive && DistToHero <= range;
        }

        /// <summary>Unity's "Sprite" child, used for cosmetic rotation/scale.</summary>
        protected Transform SpriteTf { get { return Sprite != null ? Sprite.transform : transform; } }
    }
}
