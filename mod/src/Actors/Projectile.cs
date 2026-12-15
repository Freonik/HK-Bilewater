// CONTRACT FILE. Simple enemy projectile: damages the hero on contact (DamageHero), dies on terrain or timeout.
using System;
using UnityEngine;

namespace Bilewater.Actors
{
    public class Projectile : MonoBehaviour
    {
        public Rigidbody2D Body;
        public SpriteAnimator Anim;
        public float Radius;
        public float DieAt;
        /// <summary>Bounces left before the projectile is destroyed on terrain contact (0 = die on first contact).</summary>
        public int Bounces;
        public float BounceDamping = 0.6f;
        /// <summary>Called when the projectile is removed (terrain, timeout or Destroy). Arg: position.</summary>
        public event Action<Vector2> Expired;

        private bool expired;

        public static Projectile Spawn(Vector2 pos, Vector2 velocity, float gravityScale, float radius, int damage,
                                       string actorName, Color placeholderColor, float lifetime)
        {
            GameObject go = new GameObject("BW Projectile " + actorName);
            go.SetActive(false);
            go.layer = EnemyBase.LayerEnemies; // a layer known to interact with the hero's HeroBox (layer 20)
            go.transform.position = new Vector3(pos.x, pos.y, 0f);

            Rigidbody2D rb = go.AddComponent<Rigidbody2D>();
            rb.gravityScale = gravityScale;
            rb.freezeRotation = true;
            rb.velocity = velocity;

            CircleCollider2D col = go.AddComponent<CircleCollider2D>();
            col.radius = radius;
            col.isTrigger = true; // trigger: does not push the hero, does not collide with terrain physically

            DamageHero dh = go.AddComponent<DamageHero>();
            dh.damageDealt = Mathf.Max(1, damage);
            dh.hazardType = 1;
            // REVIEW_AI: NailSlash recoils/pogos the hero off ANY layer-11 collider without an active NonBouncer
            // [IL NailSlash::orig_OnTriggerEnter2D]; bullets (e.g. a Bloatroach stream) must not act as pogo pads.
            go.AddComponent<NonBouncer>();

            GameObject sgo = new GameObject("Sprite");
            sgo.transform.SetParent(go.transform, false);
            SpriteRenderer sr = sgo.AddComponent<SpriteRenderer>();
            sr.sortingOrder = 11;
            SpriteAnimator anim = sgo.AddComponent<SpriteAnimator>();
            anim.Renderer = sr;
            anim.Actor = ActorLibrary.Get(actorName, placeholderColor, new Vector2(radius * 2f, radius * 2f));
            anim.Play("Fly", "Idle", "Loop", "Shot");
            sgo.transform.localPosition = new Vector3(0f, anim.Actor.IsPlaceholder ? -radius : 0f, 0f);

            Projectile p = go.AddComponent<Projectile>();
            p.Body = rb;
            p.Anim = anim;
            p.Radius = radius;
            p.DieAt = Time.time + lifetime;
            go.SetActive(true);
            return p;
        }

        private void FixedUpdate()
        {
            if (expired) return;
            if (Time.time >= DieAt) { Expire(); return; }
            Vector2 pos = transform.position;
            Vector2 v = Body.velocity;
            float step = v.magnitude * Time.fixedDeltaTime;
            if (step <= 0f) return;
            RaycastHit2D hit = Physics2D.CircleCast(pos, Radius * 0.8f, v.normalized, step, EnemyBase.TerrainMask);
            if (hit.collider == null) return;
            if (Bounces > 0)
            {
                Bounces--;
                Body.velocity = Vector2.Reflect(v, hit.normal) * BounceDamping;
                transform.position = hit.centroid + hit.normal * 0.05f;
            }
            else
            {
                transform.position = hit.centroid;
                Expire();
            }
        }

        public void Expire()
        {
            if (expired) return;
            expired = true;
            if (Expired != null) Expired(transform.position);
            Destroy(gameObject);
        }
    }
}
