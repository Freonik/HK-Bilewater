// Ground crawlers: Miremite ("Swamp Goomba", research §3.4) and Muckroach (internal name UNCERTAIN, §3/§3.8).
// HK-appropriate floor crawler (like a Crawlid): walks back and forth, turns at walls and ledges.
// Wall/ceiling crawling of the Silksong Miremite is NOT reproduced (spawn data has no surface orientation).
using System.Collections;
using Bilewater.Actors;
using UnityEngine;

namespace Bilewater.Enemies
{
    public abstract class CrawlerBase : BwEnemy
    {
        protected float Speed = 3f;
        protected float WakeRange = 10f;
        protected bool Asleep = true;

        protected override void Configure()
        {
            SetGravity(GroundGravity);
        }

        protected override IEnumerator Brain()
        {
            // Init: random 0-0.5 s (§3.4), then wait for Wake Range or damage.
            yield return Wait(Random.Range(0f, 0.5f));
            Anim.Play(ClipIdle);
            WasHit = false;
            while (Asleep && !WasHit && !(HeroActive && DistToHero <= WakeRange)) yield return null;
            Asleep = false;
            Anim.Play(ClipWalk);
            float turnCooldown = 0f;
            while (true)
            {
                turnCooldown -= Time.deltaTime;
                bool grounded = Grounded;
                if (grounded && turnCooldown <= 0f && (WallAhead(0.15f) || LedgeAhead(0.1f)))
                {
                    SetFacing(!FacingRight);
                    turnCooldown = 0.25f;
                }
                if (grounded) VelX(Dir * Speed);
                OnCrawlFrame();
                yield return null;
            }
        }

        protected virtual void OnCrawlFrame() { }
    }

    public class Miremite : CrawlerBase
    {
        public const string ActorName = "Swamp Goomba";

        // research §3.4 [FSM]
        private const float DrownTime = 0.75f;   // "Death Air 1", 0.75 s

        // TUNE
        private const float CrawlSpeed = 2.5f;   // TUNE: crawler speed is not in the FSM
        private const float Wake = 10f;          // TUNE: "Wake Range" size unknown
        private const float SwellTime = 0.6f;    // TUNE: "pauses mid-air and builds up to an explosion"
        private const float ExplosionRadius = 2.2f; // TUNE

        private static readonly string[] ClipSwell = { "Swell", "Burst", "Death Antic", "Death", "Die", "Idle" };

        public static readonly Vector2 Size = new Vector2(1.0f, 0.7f); // TUNE
        public static readonly Color PlaceholderColor = new Color(0.5f, 0.6f, 0.25f, 1f);

        public override bool IsBile { get { return true; } }
        private bool drowned;

        public static EnemyBase Create(Bilewater.Pack.EnemySpawn spawn)
        {
            return EnemyBase.Create<Miremite>(spawn, ActorName, Size, 1f, PlaceholderColor, false);
        }

        protected override void Configure()
        {
            base.Configure();
            MaxHp = 30;           // research §3 (RK)
            ContactDamage = 1;
            Geo = 3;              // TUNE
            Speed = CrawlSpeed;
            WakeRange = Wake;
        }

        private void Update()
        {
            if (Dead) return;
            if (RoomQuery.InWater(Centre)) { drowned = true; Kill(); }
        }

        protected override IEnumerator DeathRoutine()
        {
            gameObject.layer = 26; // CORPSE
            if (drowned)
            {
                // TUNE: research does not say whether a drowned Miremite explodes; it just sinks here.
                Anim.Play(true, ClipDeathAir);
                Body.gravityScale = 0f;
                Vector2 start = transform.position;
                float t = 0f;
                while (t < DrownTime)
                {
                    t += Time.deltaTime;
                    Body.velocity = Vector2.zero;
                    transform.position = start + new Vector2(0f, -1.5f * Mathf.Clamp01(t / DrownTime));
                    Sprite.color = new Color(1f, 1f, 1f, 1f - Mathf.Clamp01(t / DrownTime));
                    yield return null;
                }
                Destroy(gameObject);
                yield break;
            }
            Body.gravityScale = 0f; // "pauses mid-air"
            Body.velocity = Vector2.zero;
            yield return BileDeath.Swell(this, SwellTime, ClipSwell);
            Explosion.Spawn(Centre, ExplosionRadius, 1, true, Explosion.BileGreen);
            Destroy(gameObject);
        }
    }

    /// <summary>Muckroach: internal name and behaviour UNCERTAIN (research §3 lists HP 50 only). A plain crawler
    /// with contact damage so packs that contain it still get an enemy.</summary>
    public class Muckroach : CrawlerBase
    {
        public const string ActorName = "Muckroach";

        public static readonly Vector2 Size = new Vector2(1.4f, 0.8f); // TUNE
        public static readonly Color PlaceholderColor = new Color(0.4f, 0.32f, 0.2f, 1f);

        public static EnemyBase Create(Bilewater.Pack.EnemySpawn spawn)
        {
            return EnemyBase.Create<Muckroach>(spawn, ActorName, Size, 1f, PlaceholderColor, false);
        }

        protected override void Configure()
        {
            base.Configure();
            MaxHp = 50;           // research §3 (W1/RK)
            ContactDamage = 1;
            Geo = 6;              // TUNE
            Speed = 3f;           // TUNE: no behaviour research
            WakeRange = 12f;      // TUNE
        }
    }
}
