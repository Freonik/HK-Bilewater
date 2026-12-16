// Mothleaf Lagnia (Silksong internal "Swamp Drifter", inferred), research §3.7 + hk-fsms Control_Swamp Drifter
// (ENEMY-FIDELITY). Not hostile, contact damage only, 1 HP (gamerguides.com / pindrop.gg, "from placed enemy objects").
// Start Pause 0-0.25 s, then 50 % Rise (Rise Antic, Dart Up) or Fall (Drift Brake). Rest variant: wakes on Alert Range
// (circle r 10.5) or damage, Wake, then Wake Dart Up (vy 13-15 for 0.2 s; later drifts brake with factor 0.75).
// Dart Up: vy 5-7 held for 0.33 s or 0.42 s, cut short after 0.17 s once above Y Top - 3. Over Max?: below
// Y Top - 2.5 = "quick drift". Drift Brake/Drift Down: AccelerateToY(-5, 0.25 u/s per frame); a quick drift rises
// again after 0.15-0.6 s, otherwise it sinks to Y Bot first. X is kept within X Mid +- 1 (FSM Init).
// The FSM has no "rise when the hero approaches" check (only the Rest wake and Needolin), so none here.
using System.Collections;
using Bilewater.Actors;
using UnityEngine;

namespace Bilewater.Enemies
{
    public class MothleafLagnia : BwEnemy
    {
        public const string ActorName = "Swamp Drifter";

        // hk-fsms Control_Swamp Drifter
        private const float StartPauseMax = 0.25f;
        private const float WakeVyMin = 13f, WakeVyMax = 15f, WakeTime = 0.2f;
        private const float DartVyMin = 5f, DartVyMax = 7f, DartTimeA = 0.33f, DartTimeB = 0.42f;
        private const float EmergencyBrakeAfter = 0.17f, OverMaxOffset = 3f, QuickDriftOffset = 2.5f;
        private const float DriftVy = -5f, DriftMin = 0.15f, DriftMax = 0.6f;
        private const float DriftAccel = 0.25f, WakeDriftAccel = 0.75f; // var "Decel"
        private const float XRange = 1f;            // X Min/Max = X Mid -+ 1
        private const int BaseHp = 1;               // gamerguides.com + pindrop.gg
        private const float AlertRange = 10.51f;    // scene dump: Alert Range circle r 10.0 x child scale

        // TUNE
        private const float YTop = 3f, YBot = 3f;   // TUNE: Range Top/Range Bot child positions are not in the dump
        private const float RiseAnticTime = 0.12f;  // TUNE: "Dart Up" anim trigger frame
        private const float WakeAnimTime = 0.3f;    // TUNE: "Wake" anim length
        private const float BrakeAnimTime = 0.1f;   // TUNE: "Drift Down" anim trigger frame

        private static readonly string[] ClipRest = { "Rest", "Hide", "Idle" };
        private static readonly string[] ClipWake = { "Wake", "Dart Up Quick", "Dart Up", "Idle" };
        private static readonly string[] ClipDartUp = { "Dart Up", "Rise", "Fly", "Idle" };
        private static readonly string[] ClipDrift = { "Drift Down", "Drift", "Fall", "Fly", "Idle" };

        public static readonly Vector2 Size = new Vector2(0.82f, 1.17f); // scene dump: Sprite body box 0.825 x 1.170
        public static readonly Color PlaceholderColor = new Color(0.6f, 0.65f, 0.35f, 1f);

        protected override float ArtPivotAboveFeet { get { return 0.36f; } } // Sprite box offset +0.23, height 1.17

        public static EnemyBase Create(Bilewater.Pack.EnemySpawn spawn)
        {
            return EnemyBase.Create<MothleafLagnia>(spawn, ActorName, Size, 0f, PlaceholderColor, false);
        }

        protected override void Configure()
        {
            MaxHp = BaseHp;
            ContactDamage = 1;
            Geo = 1;               // TUNE (1 HP, harmless)
            Body.gravityScale = 0f;
            KnockbackSpeed = 8f;   // TUNE
        }

        /// <summary>TUNE: the spawn data cannot tell the Rest variant apart; names mentioning rest/hide/plant use it.</summary>
        private bool IsRestVariant()
        {
            string n = ((Spawn != null ? Spawn.Path : null) ?? "") + "|" + ((Spawn != null ? Spawn.Type : null) ?? "");
            n = n.ToLowerInvariant();
            return n.Contains("rest") || n.Contains("hide") || n.Contains("plant");
        }

        private float accel = DriftAccel;
        private bool quickDrift = true;

        protected override IEnumerator Brain()
        {
            yield return Wait(Random.Range(0f, StartPauseMax));
            bool rise;
            if (IsRestVariant())
            {
                Anim.Play(true, ClipRest);
                WasHit = false;
                while (!WasHit && !(HeroActive && DistToHero <= AlertRange)) { Body.velocity = Vector2.zero; yield return null; }
                Anim.Play(true, ClipWake);
                yield return Wait(WakeAnimTime);
                accel = WakeDriftAccel;
                yield return Dart(Random.Range(WakeVyMin, WakeVyMax), WakeTime);
                rise = false;
            }
            else rise = Random.value < 0.5f;

            while (true)
            {
                if (rise)
                {
                    // Rise Antic: brake vy (DecelerateXY 0.9) until the anim trigger, then Dart Up.
                    Anim.Play(true, ClipDartUp);
                    float t = 0f;
                    while (t < RiseAnticTime) { t += Time.deltaTime; Steer(0f, 0.9f, true); yield return null; }
                    accel = DriftAccel;
                    yield return Dart(Random.Range(DartVyMin, DartVyMax), Random.value < 0.5f ? DartTimeA : DartTimeB);
                }
                else yield return Drift();
                // REVIEW_AI: never spin without yielding (a Dart/Drift can end at once at a band edge).
                yield return null;
                rise = !rise;
            }
        }

        private IEnumerator Dart(float vy, float time)
        {
            Anim.Play(true, ClipDartUp);
            float t = 0f;
            while (t < time)
            {
                t += Time.deltaTime;
                if (t >= EmergencyBrakeAfter && Pos.y > Home.y + YTop - OverMaxOffset) break; // emergency brake
                if (Pos.y >= Home.y + YTop) break;
                Steer(vy, 0f, false);
                yield return null;
            }
            quickDrift = Pos.y < Home.y + YTop - QuickDriftOffset; // Over Max?
        }

        private IEnumerator Drift()
        {
            Anim.Play(true, ClipDrift);
            float t = 0f;
            while (t < BrakeAnimTime) { t += Time.deltaTime; Steer(DriftVy, accel, false); yield return null; }
            float rise = Random.Range(DriftMin, DriftMax);
            t = 0f;
            while (true)
            {
                t += Time.deltaTime;
                if (Pos.y <= Home.y - YBot) break;
                if (quickDrift && t >= rise) break;
                if (t > 6f) break; // safety
                Steer(DriftVy, accel, false);
                yield return null;
            }
        }

        /// <param name="perFrame">0: set vy directly (dart); otherwise AccelerateToY step (u/s per 60 fps frame)</param>
        /// <param name="damp">true: multiply vy by perFrame per frame (DecelerateXY) instead</param>
        private void Steer(float vy, float perFrame, bool damp)
        {
            if (Recoiling) return;
            Vector2 v = Body.velocity;
            float k = Time.deltaTime * 60f;
            if (damp) v.y *= Mathf.Pow(perFrame, k);
            else if (perFrame <= 0f) v.y = vy;
            else v.y = Mathf.MoveTowards(v.y, vy, perFrame * k);
            // X Min/Max: stay within X Mid +- 1.
            float dxHome = Pos.x - Home.x;
            v.x = Mathf.MoveTowards(v.x, 0f, 6f * Time.deltaTime);
            if (dxHome > XRange && v.x > 0f) v.x = 0f;
            if (dxHome < -XRange && v.x < 0f) v.x = 0f;
            if (Mathf.Abs(dxHome) > XRange) v.x = -Mathf.Sign(dxHome) * 1f;
            // Y Top/Bot band.
            if (Pos.y >= Home.y + YTop && v.y > 0f) v.y = 0f;
            if (Pos.y <= Home.y - YBot && v.y < 0f) v.y = 0f;
            Body.velocity = v;
        }
    }
}
