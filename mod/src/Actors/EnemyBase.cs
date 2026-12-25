// CONTRACT FILE. Base class for every Bilewater enemy and boss.
//
// Design (see docs/SPEC.md "Enemies"): we do NOT use HK's HealthManager. HealthManager on a fresh GameObject
// throws on the first hit (unchecked prefab fields) and donor enemies drag in journal entries and FSMs.
// Instead the enemy implements IHitResponder: HitTaker.Hit (used by nail slashes, spells, beams through the
// "damages_enemy" FSM / TakeDamage action) walks up the hit object's parents and calls IHitResponder.Hit.
//
// GameObject layout made by EnemyBase.Create<T>():
//   root  (layer 11 ENEMIES, Rigidbody2D, BoxCollider2D non-trigger = body + hurtbox, DamageHero = contact damage, T)
//     "Sprite" (SpriteRenderer + SpriteAnimator)
using System;
using System.Collections;
using Bilewater.Pack;
using UnityEngine;

namespace Bilewater.Actors
{
    public abstract class EnemyBase : MonoBehaviour, IHitResponder
    {
        public const int LayerTerrain = 8;
        public const int LayerEnemies = 11;
        public const int TerrainMask = 1 << LayerTerrain;

        // ---- set up by Create ----
        public EnemySpawn Spawn;
        public string PersistId;
        public Rigidbody2D Body;
        public BoxCollider2D Box;
        public DamageHero Contact;
        public SpriteRenderer Sprite;
        public SpriteAnimator Anim;

        // ---- stats (subclasses set these in Configure) ----
        public int MaxHp = 30;
        public int Hp = 30;
        public int ContactDamage = 1;
        public int Geo = 5;
        /// <summary>Heavy enemies are not knocked back by nail hits.</summary>
        public bool Heavy;
        public float KnockbackSpeed = 12f;
        public float KnockbackTime = 0.12f;

        // ---- state ----
        public bool Dead { get; private set; }
        public bool Invulnerable;
        public bool FacingRight { get; private set; }
        public bool Recoiling { get { return Time.time < recoilUntil; } }
        /// <summary>Raised once when the enemy dies (after Hp reached 0).</summary>
        public event Action<EnemyBase> Died;
        /// <summary>Raised on each damaging hit (after Hp was reduced).</summary>
        public event Action<EnemyBase, int> Damaged;

        /// <summary>Global damage multiplier for enemy HP from settings (HP = round(base * scale)).</summary>
        public static float HpScale = 1f;

        /// <summary>Contact damage is suppressed until this Time.time (e.g. right after Groal spits the hero out).
        /// REVIEW_AI: added; see ContactDamageGate.</summary>
        public float ContactSuppressedUntil;

        private float recoilUntil;
        private float flashUntil;
        private float lastHitTime = -10f;
        private bool spriteDefaultFacesRight;

        // =====================================================================================
        // Factory
        // =====================================================================================

        /// <param name="actorName">folder name under actors/ (Silksong internal name, e.g. "Swamp Muckman")</param>
        /// <param name="bodySize">collider size in world units; the collider's bottom sits at the spawn point</param>
        /// <param name="gravityScale">0 for flyers</param>
        /// <param name="spriteFacesRight">true if the source art faces right when not flipped (Silksong art usually faces LEFT)</param>
        public static T Create<T>(EnemySpawn spawn, string actorName, Vector2 bodySize, float gravityScale,
                                  Color placeholderColor, bool spriteFacesRight) where T : EnemyBase
        {
            GameObject go = new GameObject(actorName);
            go.SetActive(false);
            go.layer = LayerEnemies;
            go.transform.position = new Vector3(spawn.X, spawn.Y, 0.01f);

            Rigidbody2D rb = go.AddComponent<Rigidbody2D>();
            rb.gravityScale = gravityScale;
            rb.freezeRotation = true;
            rb.interpolation = RigidbodyInterpolation2D.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;

            BoxCollider2D box = go.AddComponent<BoxCollider2D>();
            box.size = bodySize;
            box.offset = new Vector2(0f, bodySize.y * 0.5f);

            DamageHero dh = go.AddComponent<DamageHero>();
            dh.damageDealt = 1;
            dh.hazardType = 1;
            dh.shadowDashHazard = false;

            GameObject sgo = new GameObject("Sprite");
            sgo.layer = LayerEnemies;
            sgo.transform.SetParent(go.transform, false);
            SpriteRenderer sr = sgo.AddComponent<SpriteRenderer>();
            sr.sortingOrder = 10;
            SpriteAnimator anim = sgo.AddComponent<SpriteAnimator>();
            anim.Renderer = sr;
            anim.Actor = ActorLibrary.Get(actorName, placeholderColor, bodySize);

            T e = go.AddComponent<T>();
            e.Spawn = spawn;
            e.PersistId = spawn.Path ?? (actorName + "@" + spawn.X + "," + spawn.Y);
            e.Body = rb;
            e.Box = box;
            e.Contact = dh;
            e.Sprite = sr;
            e.Anim = anim;
            e.spriteDefaultFacesRight = anim.Actor.IsPlaceholder ? true : spriteFacesRight;
            e.Configure();
            e.MaxHp = Mathf.Max(1, Mathf.RoundToInt(e.MaxHp * HpScale));
            e.Hp = e.MaxHp;
            dh.damageDealt = e.ContactDamage;
            e.SetFacing(spawn.FacingRight);
            WaterFloors.IgnoreFor(box);   // enemies swim/hide below the Knight's wading floors
            ContactDamageGate gate = go.AddComponent<ContactDamageGate>();
            gate.Owner = e;
            gate.Damage = dh;
            go.SetActive(true);
            return e;
        }

        /// <summary>Set MaxHp, ContactDamage, Geo, Heavy, Body.gravityScale etc. Called before activation.</summary>
        protected abstract void Configure();

        // =====================================================================================
        // Hits
        // =====================================================================================

        public void Hit(HitInstance hit)
        {
            if (Dead) return;
            if (hit.DamageDealt <= 0) return; // vanilla HealthManager.Hit ignores 0-damage hits too
            if (Invulnerable && !hit.IgnoreInvulnerable) { OnBlocked(hit); return; }
            // Same swing hitting both the body and a child within one frame: ignore the duplicate.
            if (Time.time - lastHitTime < 0.05f) return;
            lastHitTime = Time.time;

            int dmg = Mathf.Max(1, Mathf.RoundToInt(hit.DamageDealt * (hit.Multiplier <= 0f ? 1f : hit.Multiplier)));
            HeroController hero = HeroController.instance;
            int dir = DirectionUtils.GetCardinalDirection(hit.Direction);

            if (hit.AttackType == AttackTypes.Nail && hero != null)
            {
                hero.SoulGain();
                if (dir == DirectionUtils.Down) hero.Bounce();
            }

            if (!Heavy && (hit.AttackType == AttackTypes.Nail || hit.AttackType == AttackTypes.NailBeam))
            {
                float mag = hit.MagnitudeMultiplier <= 0f ? 1f : hit.MagnitudeMultiplier;
                Vector2 v = new Vector2(DirectionUtils.GetX(dir), DirectionUtils.GetY(dir)) * KnockbackSpeed * mag;
                if (Body != null) Body.velocity = new Vector2(v.x, Body.gravityScale > 0f ? Mathf.Max(Body.velocity.y, v.y) : v.y);
                recoilUntil = Time.time + KnockbackTime;
            }

            flashUntil = Time.time + 0.12f;
            Hp -= dmg;
            if (Damaged != null) Damaged(this, dmg);
            OnHit(hit, dmg);
            try { Sfx.PlayPitched(gameObject.name, "hit", transform.position, 1f, 0.9f, 1.1f); } catch (Exception) { }
            if (Hp <= 0) Kill();
        }

        /// <summary>Called on every damaging hit, before death handling.</summary>
        protected virtual void OnHit(HitInstance hit, int damage) { }
        /// <summary>Called when a hit lands while Invulnerable.</summary>
        protected virtual void OnBlocked(HitInstance hit) { }

        public void Kill()
        {
            if (Dead) return;
            Dead = true;
            Hp = 0;
            StopAllCoroutines();
            if (Contact != null) { Contact.enabled = false; Contact.damageDealt = 0; } // HeroBox ignores .enabled
            if (HeroController.instance != null && Geo > 0) HeroController.instance.AddGeo(Geo);
            try { Sfx.Play(gameObject.name, "death", transform.position); } catch (Exception) { }
            OnDeath();
            if (Died != null) Died(this);
            StartCoroutine(DeathRoutine());
        }

        /// <summary>Subclass hook. Default death: play "Death"/"Die" clip, fall, fade, destroy.</summary>
        protected virtual void OnDeath() { }

        protected virtual IEnumerator DeathRoutine()
        {
            gameObject.layer = 26; // CORPSE: no more nail interaction
            if (Body != null) { Body.gravityScale = Mathf.Max(Body.gravityScale, 1f); }
            float len = Anim.Play(true, "Death", "Die", "Dead");
            float wait = Mathf.Clamp(len, 0.3f, 2f);
            yield return new WaitForSeconds(wait);
            float t = 0f;
            Color c = Sprite.color;
            while (t < 0.5f)
            {
                t += Time.deltaTime;
                Sprite.color = new Color(c.r, c.g, c.b, 1f - t / 0.5f);
                yield return null;
            }
            Destroy(gameObject);
        }

        protected virtual void LateUpdate()
        {
            if (Sprite == null) return;
            if (!Dead) Sprite.color = Time.time < flashUntil ? new Color(1f, 0.75f, 0.75f, 1f) : Color.white;
        }

        // =====================================================================================
        // Helpers for AI
        // =====================================================================================

        public static Transform HeroTransform
        {
            get { return HeroController.instance != null ? HeroController.instance.transform : null; }
        }

        public Vector2 Pos { get { return transform.position; } }

        public Vector2 HeroPos
        {
            get { Transform h = HeroTransform; return h != null ? (Vector2)h.position : Pos; }
        }

        public float DistToHero { get { return Vector2.Distance(Pos, HeroPos); } }
        public float DxToHero { get { return HeroPos.x - Pos.x; } }
        public float DyToHero { get { return HeroPos.y - Pos.y; } }

        /// <summary>True when the hero exists, is alive and is not in a scene transition.</summary>
        public static bool HeroActive
        {
            get
            {
                HeroController h = HeroController.instance;
                return h != null && !h.cState.dead && !h.cState.transitioning && GameManager.instance != null
                       && !GameManager.instance.IsInSceneTransition;
            }
        }

        public void SetFacing(bool right)
        {
            FacingRight = right;
            if (Sprite != null) Sprite.flipX = right != spriteDefaultFacesRight;
        }

        public void FaceHero() { SetFacing(DxToHero >= 0f); }

        public float Dir { get { return FacingRight ? 1f : -1f; } }

        /// <summary>Ground directly under the collider.</summary>
        public bool Grounded
        {
            get
            {
                Bounds b = Box.bounds;
                return Physics2D.BoxCast(new Vector2(b.center.x, b.min.y + 0.1f), new Vector2(b.size.x * 0.9f, 0.1f), 0f,
                    Vector2.down, 0.2f, TerrainMask).collider != null;
            }
        }

        /// <summary>Wall within `dist` in the facing direction.</summary>
        public bool WallAhead(float dist)
        {
            Bounds b = Box.bounds;
            Vector2 origin = new Vector2(b.center.x, b.min.y + b.size.y * 0.5f);
            return Physics2D.Raycast(origin, new Vector2(Dir, 0f), b.extents.x + dist, TerrainMask).collider != null;
        }

        /// <summary>No ground `ahead` units in front of the feet (would walk off a ledge).</summary>
        public bool LedgeAhead(float ahead)
        {
            Bounds b = Box.bounds;
            Vector2 origin = new Vector2(b.center.x + Dir * (b.extents.x + ahead), b.min.y + 0.2f);
            return Physics2D.Raycast(origin, Vector2.down, 1.5f, TerrainMask).collider == null;
        }

        /// <summary>Clear line between enemy centre and hero centre (no terrain in between).</summary>
        public bool CanSeeHero(float maxDist)
        {
            if (!HeroActive) return false;
            Vector2 from = Box.bounds.center;
            Vector2 to = HeroPos + new Vector2(0f, 0.5f);
            float d = Vector2.Distance(from, to);
            if (d > maxDist) return false;
            return Physics2D.Raycast(from, (to - from).normalized, d, TerrainMask).collider == null;
        }

        public void SetVelocityX(float vx) { if (Body != null) Body.velocity = new Vector2(vx, Body.velocity.y); }
        public void SetVelocity(Vector2 v) { if (Body != null) Body.velocity = v; }

        /// <summary>Fire a projectile from `offset` (relative, x mirrored by facing).</summary>
        public Projectile Shoot(Vector2 offset, Vector2 velocity, float gravityScale, float radius, string actorName,
                                Color placeholderColor, float lifetime)
        {
            Vector2 p = Pos + new Vector2(offset.x * Dir, offset.y);
            return Projectile.Spawn(p, velocity, gravityScale, radius, ContactDamage, actorName, placeholderColor, lifetime);
        }
    }

    /// <summary>REVIEW_AI (contract addition). HeroBox.CheckForDamage reads DamageHero.damageDealt and hazardType of the
    /// touched collider WITHOUT checking DamageHero.enabled [IL HeroBox::CheckForDamage], and
    /// HeroController.TakeDamage does nothing for damageAmount &lt;= 0 [IL TakeDamage IL_000c]. So `Contact.enabled = false`
    /// alone never turned contact damage off. This gate mirrors the intent: damageDealt = ContactDamage while the
    /// DamageHero is enabled and the enemy is alive, else 0 (vanilla HealthManager.Die also zeroes damageDealt).
    /// Runs in FixedUpdate (before the physics step that raises the HeroBox trigger callbacks) and LateUpdate.
    /// Also kills an enemy that fell far below the room (it would otherwise live forever).</summary>
    public class ContactDamageGate : MonoBehaviour
    {
        public EnemyBase Owner;
        public DamageHero Damage;
        public const float KillBelowY = -30f;

        private void Sync()
        {
            if (Owner == null || Damage == null) return;
            bool on = Damage.enabled && !Owner.Dead && Time.time >= Owner.ContactSuppressedUntil;
            Damage.damageDealt = on ? Mathf.Max(0, Owner.ContactDamage) : 0;
        }

        private void FixedUpdate()
        {
            Sync();
            if (Owner != null && !Owner.Dead && transform.position.y < KillBelowY)
            {
                Modding.Logger.LogWarn("[Bilewater] " + gameObject.name + " fell out of the room; removed.");
                Owner.Geo = 0;
                Owner.Kill();
            }
        }

        private void LateUpdate() { Sync(); }
    }
}
