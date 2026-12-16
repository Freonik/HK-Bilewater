// The arena's swinging spike ball (`stake_trap_swing_repeater`), research bilewater.md §1.7 "Swinging spike ball"
// and §4.2/§4.4 C. [FSM]: antic 1.3 s of 0.15 u jitter + roof dust; swing: angular velocity eases 0 -> 140 deg/s over
// 2.75 s until it has turned 181 deg, then stops; "TRAP DOUBLE" swings straight back. W1: swings right to left.
// It hangs from a pivot above the arena centre and rests hidden above one side between swings (the Silksong art is
// a ceiling trap; with placeholder art it is a dark ball on a line).
using System.Collections;
using Bilewater.Actors;
using UnityEngine;

namespace Bilewater.Boss
{
    public class SpikeBallTrap : MonoBehaviour
    {
        public const string ActorName = "stake_trap_swing";
        public const float AnticTime = 1.3f;        // [FSM]
        public const float Jitter = 0.15f;          // [FSM]
        public const float RampTime = 2.75f;        // [FSM]
        public const float MaxOmega = 140f;         // [FSM] deg/s
        public const float SweepDeg = 181f;         // [FSM] stops at 181 / 359 deg
        public const float BallRadius = 1.4f;       // TUNE
        public const int Damage = 2;                // TUNE: research §5.3 suggests 2 masks (value not found)

        public bool Busy { get; private set; }

        private Vector2 pivot;
        private float length;
        /// <summary>Current angle in degrees, 0 = pointing right of the pivot, 180 = left, 270 = straight down.</summary>
        private float angle;
        private Transform ball;
        private CircleCollider2D col;
        private DamageHero dh;
        private SpriteRenderer ballSr;
        private LineRenderer line;
        private int queued;

        public static SpikeBallTrap Create(ArenaGeometry arena, Transform parent)
        {
            GameObject go = new GameObject("BW Groal Spike Ball");
            if (parent != null) go.transform.SetParent(parent, false);
            SpikeBallTrap t = go.AddComponent<SpikeBallTrap>();
            t.Init(arena);
            return t;
        }

        private void Init(ArenaGeometry a)
        {
            // TUNE: pivot just under the ceiling (max 17 u above the water); the lowest point of the swing passes about
            // 2.5 u above the water so it sweeps the lower-middle platforms (W2) but not the raised edge platforms.
            float py = Mathf.Min(a.CeilingY - 0.5f, a.WaterY + 17f);
            py = Mathf.Max(py, a.WaterY + 8f);
            pivot = new Vector2(a.XCentre, py);
            length = Mathf.Max(4f, py - (a.WaterY + 2.5f));
            angle = 0f; // starts on the right ("swings from right to left")

            GameObject b = new GameObject("Ball");
            b.layer = EnemyBase.LayerEnemies;
            b.transform.SetParent(transform, false);
            ball = b.transform;
            Rigidbody2D rb = b.AddComponent<Rigidbody2D>();
            rb.isKinematic = true;
            col = b.AddComponent<CircleCollider2D>();
            col.radius = BallRadius;
            col.isTrigger = true;
            dh = b.AddComponent<DamageHero>();
            dh.damageDealt = Damage;
            dh.hazardType = 1;

            GameObject sgo = new GameObject("Sprite");
            sgo.transform.SetParent(b.transform, false);
            ballSr = sgo.AddComponent<SpriteRenderer>();
            ballSr.sortingOrder = 9;
            SpriteAnimator sa = sgo.AddComponent<SpriteAnimator>();
            sa.Renderer = ballSr;
            sa.Actor = ActorLibrary.Get(ActorName, new Color(0.25f, 0.22f, 0.18f, 1f), new Vector2(BallRadius * 2f, BallRadius * 2f));
            sa.Play("Idle", "Swing", "Loop");
            sgo.transform.localPosition = new Vector3(0f, sa.Actor.IsPlaceholder ? -BallRadius : 0f, 0f);

            try
            {
                line = gameObject.AddComponent<LineRenderer>();
                line.positionCount = 2;
                line.startWidth = 0.12f;
                line.endWidth = 0.12f;
                line.material = new Material(Shader.Find("Sprites/Default"));
                line.startColor = new Color(0.2f, 0.18f, 0.15f, 1f);
                line.endColor = line.startColor;
                line.sortingOrder = 8;
            }
            catch { line = null; }

            SetActiveVisual(false);
            Place(Vector2.zero);
        }

        private void OnDestroy()
        {
            try { if (line != null && line.material != null) Destroy(line.material); } catch (System.Exception) { }
        }

        private void SetActiveVisual(bool on)
        {
            if (ballSr != null) ballSr.enabled = on;
            if (col != null) col.enabled = on;
            if (dh != null) { dh.enabled = on; dh.damageDealt = on ? Damage : 0; } // HeroBox ignores .enabled
            if (line != null) line.enabled = on;
        }

        private void Place(Vector2 jitter)
        {
            float r = angle * Mathf.Deg2Rad;
            Vector2 p = pivot + new Vector2(Mathf.Cos(r), Mathf.Sin(r)) * length + jitter;
            ball.position = new Vector3(p.x, p.y, 0.02f);
            if (line != null)
            {
                line.SetPosition(0, new Vector3(pivot.x, pivot.y, 0.03f));
                line.SetPosition(1, new Vector3(p.x, p.y, 0.03f));
            }
        }

        /// <summary>TRAP (double = TRAP DOUBLE: swings back right away). Swings queue if one is running.</summary>
        public void Fire(bool doubleSwing)
        {
            queued += doubleSwing ? 2 : 1;
            if (!Busy) StartCoroutine(Run());
        }

        private IEnumerator Run()
        {
            Busy = true;
            SetActiveVisual(true);
            // Antic: jitter + roof dust (dust = camera small shake here).
            float end = Time.time + AnticTime;
            BossFx.Shake(BossFx.ShakeSmall);
            while (Time.time < end)
            {
                Place(Random.insideUnitCircle * Jitter);
                yield return null;
            }
            Place(Vector2.zero);
            while (queued > 0)
            {
                queued--;
                // Direction: from 0 deg (right) through 270 (down) to 180 (left), or back.
                float dir = angle < 90f || angle > 270f ? -1f : 1f; // degrees: 0 -> -181 (= 179) / 180 -> 361 (= 1)
                float turned = 0f, t = 0f;
                while (turned < SweepDeg)
                {
                    t += Time.deltaTime;
                    float omega = MaxOmega * Mathf.Clamp01(t / RampTime); // eased 0 -> 140 deg/s over 2.75 s
                    float d = Mathf.Max(omega, 10f) * Time.deltaTime;     // TUNE: tiny floor so it always starts moving
                    turned += d;
                    angle = Mathf.Repeat(angle + dir * d, 360f);
                    Place(Vector2.zero);
                    yield return null;
                }
                // Snap to the resting side.
                angle = dir < 0f ? 180f : 0f;
                Place(Vector2.zero);
            }
            SetActiveVisual(false);
            Busy = false;
        }
    }
}
