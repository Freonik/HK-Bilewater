// Small effect/hazard helpers for the enemies folder:
//   Explosion   - short-lived DamageHero trigger; optional bile chain (kills nearby IsBile enemies, research §1.7/§3.3/§3.4/§5.3.7)
//   StuckBomb   - Stilkin vial stuck to a surface that explodes after a delay (research §3.1, wiki "about 1 s")
//   StuckProp   - harmless stuck stake that lingers and fades (research §1.7: stakes stop doing damage once stuck)
//   Fx          - harmless fading circle (splash / dig telegraph)
//   WaterKill   - destroys a Projectile when it enters water (stakes "disappear on contact with a water surface")
using System.Collections;
using Bilewater.Actors;
using UnityEngine;

namespace Bilewater.Enemies
{
    public static class FxSprites
    {
        private static Sprite circle;

        /// <summary>White disc sprite, 1 world unit in diameter, pivot centre. Created once.</summary>
        public static Sprite Circle
        {
            get
            {
                if (circle != null) return circle;
                const int n = 64;
                Texture2D tex = new Texture2D(n, n, TextureFormat.RGBA32, false);
                Color[] px = new Color[n * n];
                float r = n * 0.5f;
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        float dx = x + 0.5f - r, dy = y + 0.5f - r;
                        float d = Mathf.Sqrt(dx * dx + dy * dy) / r;
                        float a = d >= 1f ? 0f : Mathf.Clamp01((1f - d) * 6f);
                        px[y * n + x] = new Color(1f, 1f, 1f, a);
                    }
                tex.SetPixels(px);
                tex.Apply(false, true);
                circle = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), n);
                return circle;
            }
        }
    }

    /// <summary>Harmless fading disc.</summary>
    public class Fx : MonoBehaviour
    {
        private SpriteRenderer sr;
        private float life, t;
        private Color color;
        private float startScale, endScale;

        public static Fx Spawn(Vector2 pos, float diameter, Color color, float life)
        {
            GameObject go = new GameObject("BW Fx");
            go.transform.position = new Vector3(pos.x, pos.y, -0.05f);
            Fx f = go.AddComponent<Fx>();
            f.sr = go.AddComponent<SpriteRenderer>();
            f.sr.sprite = FxSprites.Circle;
            f.sr.sortingOrder = 12;
            f.sr.color = color;
            f.color = color;
            f.life = Mathf.Max(0.05f, life);
            f.startScale = diameter * 0.6f;
            f.endScale = diameter;
            go.transform.localScale = new Vector3(f.startScale, f.startScale, 1f);
            return f;
        }

        private void Update()
        {
            t += Time.deltaTime;
            float k = Mathf.Clamp01(t / life);
            float s = Mathf.Lerp(startScale, endScale, k);
            transform.localScale = new Vector3(s, s, 1f);
            sr.color = new Color(color.r, color.g, color.b, color.a * (1f - k));
            if (t >= life) Destroy(gameObject);
        }
    }

    public class Explosion : MonoBehaviour
    {
        /// <summary>Hero can be damaged during this window after spawning. TUNE.</summary>
        public const float DamageWindow = 0.2f;
        public const float VisualTime = 0.45f;

        public static readonly Color BileGreen = new Color(0.55f, 0.85f, 0.25f, 0.85f);

        private static readonly Collider2D[] buffer = new Collider2D[32];

        private CircleCollider2D col;
        private float t;

        /// <param name="chainBile">kill IsBile enemies in the radius (they explode in turn)</param>
        public static Explosion Spawn(Vector2 pos, float radius, int heroDamage, bool chainBile, Color color)
        {
            GameObject go = new GameObject("BW Explosion");
            go.SetActive(false);
            go.layer = EnemyBase.LayerEnemies; // same layer the contract Projectile uses to reach the HeroBox
            go.transform.position = new Vector3(pos.x, pos.y, 0f);

            Rigidbody2D rb = go.AddComponent<Rigidbody2D>();
            rb.bodyType = RigidbodyType2D.Kinematic;
            rb.gravityScale = 0f;

            CircleCollider2D c = go.AddComponent<CircleCollider2D>();
            c.radius = radius;
            c.isTrigger = true;

            DamageHero dh = go.AddComponent<DamageHero>();
            dh.damageDealt = Mathf.Max(1, heroDamage);
            dh.hazardType = 1;
            dh.shadowDashHazard = false;
            go.AddComponent<NonBouncer>(); // REVIEW_AI: no nail recoil/pogo off a blast (layer 11 trigger)

            Explosion e = go.AddComponent<Explosion>();
            e.col = c;
            go.SetActive(true);

            Fx.Spawn(pos, radius * 2f, color, VisualTime);

            if (chainBile)
            {
                int n = Physics2D.OverlapCircleNonAlloc(pos, radius, buffer, 1 << EnemyBase.LayerEnemies);
                for (int i = 0; i < n; i++)
                {
                    Collider2D hit = buffer[i];
                    buffer[i] = null;
                    if (hit == null) continue;
                    BwEnemy be = hit.GetComponent<BwEnemy>();
                    if (be != null && be.IsBile && !be.Dead && !be.Hidden) be.ChainDetonate();
                }
            }
            return e;
        }

        private void Update()
        {
            t += Time.deltaTime;
            if (col != null && col.enabled && t >= DamageWindow) col.enabled = false;
            if (t >= VisualTime) Destroy(gameObject);
        }
    }

    /// <summary>Stilkin vial stuck on a surface; explodes after `fuse` seconds.</summary>
    public class StuckBomb : MonoBehaviour
    {
        public const float Fuse = 1.0f;          // research §3.1 (wiki): "explode after about 1 s"
        public const float Radius = 1.4f;        // TUNE
        private float t;
        private SpriteRenderer sr;

        public static StuckBomb Spawn(Vector2 pos)
        {
            GameObject go = new GameObject("BW Stilkin Vial");
            go.transform.position = new Vector3(pos.x, pos.y, -0.02f);
            StuckBomb b = go.AddComponent<StuckBomb>();
            b.sr = go.AddComponent<SpriteRenderer>();
            b.sr.sprite = FxSprites.Circle;
            b.sr.sortingOrder = 11;
            b.sr.color = Explosion.BileGreen;
            go.transform.localScale = new Vector3(0.45f, 0.45f, 1f);
            return b;
        }

        private void Update()
        {
            t += Time.deltaTime;
            // blink faster as the fuse runs out (telegraph)
            float blink = Mathf.PingPong(t * (4f + 12f * t), 1f);
            sr.color = Color.Lerp(Explosion.BileGreen, Color.white, blink);
            if (t >= Fuse)
            {
                Explosion.Spawn(transform.position, Radius, 1, false, Explosion.BileGreen);
                Destroy(gameObject);
            }
        }
    }

    /// <summary>A stuck, harmless copy of a projectile sprite that fades away.</summary>
    public class StuckProp : MonoBehaviour
    {
        private float t, life;
        private SpriteRenderer sr;
        private static readonly string[] clips = { "Stuck", "Land", "Idle", "Fly", "Shot" };

        public static void Spawn(Vector2 pos, float rotationZ, string actorName, Color color, Vector2 size, float life)
        {
            GameObject go = new GameObject("BW Stuck " + actorName);
            go.transform.position = new Vector3(pos.x, pos.y, 0.005f);
            go.transform.rotation = Quaternion.Euler(0f, 0f, rotationZ);
            StuckProp p = go.AddComponent<StuckProp>();
            p.life = life;
            GameObject sgo = new GameObject("Sprite");
            sgo.transform.SetParent(go.transform, false);
            p.sr = sgo.AddComponent<SpriteRenderer>();
            p.sr.sortingOrder = 10;
            SpriteAnimator anim = sgo.AddComponent<SpriteAnimator>();
            anim.Renderer = p.sr;
            anim.Actor = ActorLibrary.Get(actorName, color, size);
            anim.Play(clips);
            if (anim.Actor.IsPlaceholder) sgo.transform.localPosition = new Vector3(0f, -size.y * 0.5f, 0f);
        }

        private void Update()
        {
            t += Time.deltaTime;
            if (t > life - 0.4f && sr != null)
            {
                Color c = sr.color;
                sr.color = new Color(c.r, c.g, c.b, Mathf.Clamp01((life - t) / 0.4f));
            }
            if (t >= life) Destroy(gameObject);
        }
    }

    /// <summary>Added to a Projectile: removes it when it enters water.</summary>
    public class WaterKill : MonoBehaviour
    {
        private Projectile p;

        public static void Attach(Projectile p)
        {
            if (p == null) return;
            WaterKill w = p.gameObject.AddComponent<WaterKill>();
            w.p = p;
        }

        private void FixedUpdate()
        {
            if (p != null && RoomQuery.InWater(transform.position)) p.Expire();
        }
    }
}
