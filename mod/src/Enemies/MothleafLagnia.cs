// Mothleaf Lagnia (Silksong internal "Swamp Drifter", inferred), research §3.7.
// Not hostile, contact damage only. Start: 50 % Rise or Fall. Rest variant: wakes on Alert Range or damage,
// then Wake Dart Up (vy 13-15 for 0.2 s). Dart Up: vy 5-7 for 0.33 s or 0.42 s. Drift Down: accelerate toward
// vy -5 for 0.15-0.6 s, then rise again. Clamped between X Min/Max and Y Top/Bot. Rises when the hero approaches.
using System.Collections;
using Bilewater.Actors;
using UnityEngine;

namespace Bilewater.Enemies
{
    public class MothleafLagnia : BwEnemy
    {
        public const string ActorName = "Swamp Drifter";

        // research §3.7 [FSM]
        private const float WakeVyMin = 13f, WakeVyMax = 15f, WakeTime = 0.2f;
        private const float DartVyMin = 5f, DartVyMax = 7f, DartTimeA = 0.33f, DartTimeB = 0.42f;
        private const float DriftVy = -5f, DriftMin = 0.15f, DriftMax = 0.6f;

        // TUNE
        private const int BaseHp = 20;                 // TUNE: HP not in research
        private const float AlertRange = 5f;        // TUNE
        private const float DriftAccel = 0.35f;     // TUNE: u/s per 60 fps frame toward vy -5
        private const float XRange = 1.5f;          // TUNE: X Min/Max around the spawn
        private const float YTop = 3f, YBot = 3f;   // TUNE: Y Top/Bot around the spawn
        private const float XDriftMax = 1f;         // TUNE: slow sideways sway

        private static readonly string[] ClipRest = { "Rest", "Hide", "Idle" };
        private static readonly string[] ClipDartUp = { "Dart Up", "Rise", "Fly", "Idle" };
        private static readonly string[] ClipDrift = { "Drift Down", "Drift", "Fall", "Fly", "Idle" };

        public static readonly Vector2 Size = new Vector2(0.9f, 1.0f); // TUNE
        public static readonly Color PlaceholderColor = new Color(0.6f, 0.65f, 0.35f, 1f);

        public static EnemyBase Create(Bilewater.Pack.EnemySpawn spawn)
        {
            return EnemyBase.Create<MothleafLagnia>(spawn, ActorName, Size, 0f, PlaceholderColor, false);
        }

        protected override void Configure()
        {
            MaxHp = BaseHp;
            ContactDamage = 1;
            Geo = 2;               // TUNE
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

        protected override IEnumerator Brain()
        {
            Anim.Play(ClipIdle);
            if (IsRestVariant())
            {
                Anim.Play(true, ClipRest);
                WasHit = false;
                while (!WasHit && !(HeroActive && DistToHero <= AlertRange)) { Body.velocity = Vector2.zero; yield return null; }
                Anim.Play(true, ClipDartUp);
                yield return Dart(Random.Range(WakeVyMin, WakeVyMax), WakeTime);
            }

            bool rise = Random.value < 0.5f;
            while (true)
            {
                if (rise) yield return Dart(Random.Range(DartVyMin, DartVyMax), Random.value < 0.5f ? DartTimeA : DartTimeB);
                else yield return Drift(Random.Range(DriftMin, DriftMax));
                // REVIEW_AI: Dart/Drift return without yielding when already at the band edge (top while the hero is
                // near => Dart forever): without this the while(true) never yields and the game freezes.
                yield return null;
                // Rises when the hero approaches; otherwise alternates.
                rise = (HeroActive && DistToHero <= AlertRange) || !rise;
            }
        }

        private IEnumerator Dart(float vy, float time)
        {
            Anim.Play(true, ClipDartUp);
            float t = 0f;
            while (t < time)
            {
                t += Time.deltaTime;
                if (Pos.y >= Home.y + YTop) break;
                Steer(vy, true);
                yield return null;
            }
        }

        private IEnumerator Drift(float time)
        {
            Anim.Play(ClipDrift);
            float t = 0f;
            while (t < time)
            {
                t += Time.deltaTime;
                if (Pos.y <= Home.y - YBot) break;
                Steer(DriftVy, false);
                yield return null;
            }
        }

        /// <param name="set">true: set vy directly (dart); false: accelerate toward vy (drift)</param>
        private void Steer(float vy, bool set)
        {
            if (Recoiling) return;
            Vector2 v = Body.velocity;
            v.y = set ? vy : Mathf.MoveTowards(v.y, vy, DriftAccel * Time.deltaTime * 60f);
            float dxHome = Home.x - Pos.x;
            float wantX = Mathf.Abs(dxHome) > XRange ? Mathf.Sign(dxHome) * XDriftMax : 0f;
            v.x = Mathf.MoveTowards(v.x, wantX, 4f * Time.deltaTime);
            // Clamp Y: never leave the band.
            if (Pos.y >= Home.y + YTop && v.y > 0f) v.y = 0f;
            if (Pos.y <= Home.y - YBot && v.y < 0f) v.y = 0f;
            Body.velocity = v;
        }
    }
}
