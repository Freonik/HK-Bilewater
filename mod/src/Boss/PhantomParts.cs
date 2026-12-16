// Helper objects for the Phantom fight (agent PHANTOM):
//   PhantomHitbox  - attack hitboxes ("Hit Stab 1/2", "Hit ParryStab", "Catch Hit Stab", "Parry Swipe", "Dragoon Down",
//                    "Dragoon Blast", the intro "Fog Damager"). They are NOT children of Phantom: HitTaker walks up to 3
//                    parents looking for an IHitResponder, so a nail slash on a child hitbox would damage the boss.
//   PhantomPin     - the longpin ("Pin Projectile"): flies, decelerates per frame, "thunks" into walls/floor.
//   PhantomVisual  - translucent boxes for the steam columns / final fog (no Silksong art is shipped for them).
//   PhantomOrgan   - inert proxy for "Organ Phantom" (the organ player in the background) if the pack lists it.
//   PhantomMusic   - plays the pack's "phantom" track if there is one, else the core boss music.
using System;
using System.IO;
using Bilewater.Actors;
using Bilewater.Pack;
using Modding;
using UnityEngine;

namespace Bilewater.Boss
{
    public class PhantomHitbox : MonoBehaviour
    {
        public BoxCollider2D Box;
        public DamageHero Damage;
        private float offUntil = -1f;

        /// <summary>Creates an inactive hitbox. `showWhenActive` draws a faint box (used with the placeholder actor so
        /// the attacks stay readable without art).</summary>
        public static PhantomHitbox Create(string name, Transform parent, Vector2 size, int damage, bool showWhenActive, Color c)
        {
            GameObject go = new GameObject("BW Phantom " + name);
            go.SetActive(false);
            go.layer = EnemyBase.LayerEnemies; // the layer the contract Projectile uses to reach the HeroBox
            if (parent != null) go.transform.SetParent(parent, false);
            BoxCollider2D b = go.AddComponent<BoxCollider2D>();
            b.isTrigger = true;
            b.size = size;
            DamageHero dh = go.AddComponent<DamageHero>();
            dh.damageDealt = Mathf.Max(1, damage);
            dh.hazardType = 1;
            dh.shadowDashHazard = false;
            go.AddComponent<NonBouncer>(); // no pogo/recoil off an attack box [REVIEW_AI note in Projectile.cs]
            PhantomHitbox h = go.AddComponent<PhantomHitbox>();
            h.Box = b;
            h.Damage = dh;
            if (showWhenActive)
            {
                GameObject v = new GameObject("View");
                v.transform.SetParent(go.transform, false);
                v.transform.localPosition = new Vector3(0f, -size.y * 0.5f, -0.02f);
                SpriteRenderer sr = v.AddComponent<SpriteRenderer>();
                sr.sprite = SpriteLoader.Box(new Color(c.r, c.g, c.b, 1f), size);
                sr.color = new Color(1f, 1f, 1f, c.a);
                sr.sortingOrder = 13;
            }
            return h;
        }

        /// <summary>Turns the hitbox on at `centre` (world) for `time` seconds (time &lt;= 0: until Off()).</summary>
        public void On(Vector2 centre, float time)
        {
            transform.position = new Vector3(centre.x, centre.y, 0f);
            gameObject.SetActive(true);
            offUntil = time > 0f ? Time.time + time : -1f;
        }

        public void Follow(Vector2 centre)
        {
            if (gameObject.activeSelf) transform.position = new Vector3(centre.x, centre.y, 0f);
        }

        public void Off()
        {
            offUntil = -1f;
            if (this != null && gameObject.activeSelf) gameObject.SetActive(false);
        }

        public bool IsOn { get { return gameObject.activeSelf; } }

        private void Update()
        {
            if (offUntil > 0f && Time.time >= offUntil) Off();
        }
    }

    public class PhantomPin : MonoBehaviour
    {
        public const string ActorName = "Phantom Pin";       // TUNE: actor name of the pin art if the extractor exports it
        public static readonly Vector2 Size = new Vector2(2.4f, 0.35f); // TUNE (art size unknown)
        public const int Damage = 1;                          // [GP] "needle throws deal only one point of damage"
        public const float HarmlessBelowSpeed = 4f;           // TUNE: a stuck/slow pin does not hurt

        public Vector2 Velocity;
        public bool Stuck { get; private set; }
        private float decel = 1f;
        private BoxCollider2D box;
        private DamageHero dh;
        private SpriteAnimator anim;

        public Vector2 Pos { get { return transform.position; } }
        /// <summary>Tip of the pin (front end in the flight direction).</summary>
        public Vector2 Tip
        {
            get
            {
                float a = transform.eulerAngles.z * Mathf.Deg2Rad;
                return Pos + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (Size.x * 0.5f);
            }
        }

        public static PhantomPin Create(Transform parent)
        {
            GameObject go = new GameObject("BW Phantom Pin");
            go.SetActive(false);
            go.layer = EnemyBase.LayerEnemies;
            if (parent != null) go.transform.SetParent(parent, false);
            BoxCollider2D b = go.AddComponent<BoxCollider2D>();
            b.isTrigger = true;
            b.size = Size;
            DamageHero d = go.AddComponent<DamageHero>();
            d.damageDealt = Damage;
            d.hazardType = 1;
            go.AddComponent<NonBouncer>();
            GameObject sgo = new GameObject("Sprite");
            sgo.transform.SetParent(go.transform, false);
            SpriteRenderer sr = sgo.AddComponent<SpriteRenderer>();
            sr.sortingOrder = 11;
            SpriteAnimator sa = sgo.AddComponent<SpriteAnimator>();
            sa.Renderer = sr;
            sa.Actor = ActorLibrary.Get(ActorName, new Color(0.85f, 0.85f, 0.95f, 1f), Size);
            if (sa.Actor.IsPlaceholder) sgo.transform.localPosition = new Vector3(0f, -Size.y * 0.5f, 0f);
            PhantomPin p = go.AddComponent<PhantomPin>();
            p.box = b;
            p.dh = d;
            p.anim = sa;
            return p;
        }

        /// <summary>Throws the pin from `from` with `velocity`; the sprite points along the velocity.</summary>
        public void Throw(Vector2 from, Vector2 velocity)
        {
            transform.position = new Vector3(from.x, from.y, -0.001f);
            Velocity = velocity;
            decel = 1f;
            Stuck = false;
            float ang = Mathf.Atan2(velocity.y, velocity.x) * Mathf.Rad2Deg;
            transform.rotation = Quaternion.Euler(0f, 0f, ang);
            gameObject.SetActive(true);
            if (anim != null) anim.Play(true, "Pin Fly", "Fly", "Idle");
        }

        /// <summary>PlayMaker DecelerateV2 equivalent: velocity x factor every 60 fps frame.</summary>
        public void SetDecel(float perFrame) { decel = perFrame; }

        public void Thunk(Vector2 at)
        {
            Stuck = true;
            Velocity = Vector2.zero;
            transform.position = new Vector3(at.x, at.y, transform.position.z);
            if (anim != null) anim.Play(true, "Pin Thunk", "Thunk", "Idle");
        }

        public void Hide() { if (this != null) gameObject.SetActive(false); }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (!Stuck)
            {
                if (decel < 1f) Velocity *= Mathf.Pow(decel, dt * 60f);
                transform.position += (Vector3)(Velocity * dt);
            }
            bool harm = !Stuck && Velocity.magnitude >= HarmlessBelowSpeed;
            if (dh != null) dh.damageDealt = harm ? Damage : 0; // HeroBox ignores DamageHero.enabled (Projectile.cs note)
            if (box != null) box.enabled = harm;
        }
    }

    public class PhantomVisual : MonoBehaviour
    {
        private SpriteRenderer sr;
        private float fadeFrom, fadeTo, fadeStart, fadeTime;

        /// <summary>Box of `size` whose BOTTOM centre is at `bottom`.</summary>
        public static PhantomVisual Create(string name, Transform parent, Vector2 bottom, Vector2 size, Color c, int order)
        {
            GameObject go = new GameObject("BW Phantom " + name);
            if (parent != null) go.transform.SetParent(parent, false);
            go.transform.position = new Vector3(bottom.x, bottom.y, -0.1f);
            SpriteRenderer r = go.AddComponent<SpriteRenderer>();
            r.sprite = SpriteLoader.Box(new Color(1f, 1f, 1f, 1f), size);
            r.color = c;
            r.sortingOrder = order;
            PhantomVisual v = go.AddComponent<PhantomVisual>();
            v.sr = r;
            v.fadeFrom = v.fadeTo = c.a;
            return v;
        }

        public void Fade(float to, float time)
        {
            if (sr == null) return;
            fadeFrom = sr.color.a;
            fadeTo = to;
            fadeStart = Time.time;
            fadeTime = Mathf.Max(0.01f, time);
        }

        public void MoveBottomTo(Vector2 bottom) { transform.position = new Vector3(bottom.x, bottom.y, transform.position.z); }

        private void Update()
        {
            if (sr == null || fadeFrom == fadeTo) return;
            float k = Mathf.Clamp01((Time.time - fadeStart) / fadeTime);
            Color c = sr.color;
            sr.color = new Color(c.r, c.g, c.b, Mathf.Lerp(fadeFrom, fadeTo, k));
            if (k >= 1f) fadeFrom = fadeTo;
        }
    }

    /// <summary>"Organ Phantom" (Boss Scene/Organ Phantom): the organ player shown before the fight. Never fights,
    /// cannot be hit (no collider), never dies; PhantomBattle plays its "Organ Hit" clip and hides it when the steam
    /// column falls ([FSM] Boss Scene "FG Column").</summary>
    public class PhantomOrgan : EnemyBase
    {
        public const string ActorName = "Organ Phantom";

        public static PhantomOrgan Create(EnemySpawn spawn)
        {
            if (spawn == null) spawn = new EnemySpawn { Type = ActorName };
            PhantomOrgan o = Create<PhantomOrgan>(spawn, ActorName, new Vector2(1.4f, 2.8f), 0f, new Color(0.5f, 0.5f, 0.6f, 0.6f), false);
            return o;
        }

        protected override void Configure()
        {
            MaxHp = 9999;
            ContactDamage = 0;
            Geo = 0;
            Heavy = true;
            Invulnerable = true;
            Body.isKinematic = true;
            Body.gravityScale = 0f;
            Box.enabled = false;
            Contact.enabled = false;
            Contact.damageDealt = 0;
            gameObject.AddComponent<NonBouncer>();
        }

        private void Start()
        {
            Anim.Play("Organ Playing", "Organ Idle", "Idle");
            if (PhantomSave.Defeated) gameObject.SetActive(false); // [FSM] Boss Scene "Defeated": Organ Phantom off
        }

        public float PlayHit() { return Anim.Play(true, "Organ Hit", "Organ Playing", "Idle"); }

        public void Hide() { gameObject.SetActive(false); }
    }

    public static class PhantomMusic
    {
        public const string PackKey = "phantom"; // pack music key (manifest "music": {"phantom": "audio/....wav"})
        private static MusicCue cue;
        private static string cuePath;

        /// <summary>[FSM] Organ Note applies music cue "Phantom". Uses the pack's "phantom" track if the manifest has
        /// one (or a file named like it), else the core boss music.</summary>
        public static void Play()
        {
            try
            {
                LoadedPackAccess();
                if (cue != null)
                {
                    GameManager gm = GameManager.instance;
                    if (gm != null && gm.AudioManager != null) { gm.AudioManager.ApplyMusicCue(cue, 0f, 0f, false); return; }
                }
            }
            catch (Exception e) { Modding.Logger.LogWarn("[Bilewater] Phantom music: " + e.Message); }
            BossCatalog.MusicPlayBoss();
        }

        private static void LoadedPackAccess()
        {
            var pack = Bilewater.Core.BilewaterMod.Pack;
            if (pack == null) return;
            string path = pack.ResolveMusic(PackKey, "Organ_01");
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            if (cue != null && cuePath == path) return;
            AudioClip clip = Bilewater.World.WavLoader.Load(path);
            if (clip == null) return;
            // Same construction as World/Music.cs (core): channel 0 = main clip, other entries null.
            MusicCue c = ScriptableObject.CreateInstance<MusicCue>();
            c.name = "Bilewater Phantom";
            c.hideFlags = HideFlags.DontUnloadUnusedAsset;
            MusicCue.MusicChannelInfo main = new MusicCue.MusicChannelInfo();
            ReflectionHelper.SetField<MusicCue.MusicChannelInfo, AudioClip>(main, "clip", clip);
            MusicCue.MusicChannelInfo[] infos = new MusicCue.MusicChannelInfo[6];
            infos[0] = main;
            ReflectionHelper.SetField<MusicCue, MusicCue.MusicChannelInfo[]>(c, "channelInfos", infos);
            cue = c;
            cuePath = path;
        }
    }
}
