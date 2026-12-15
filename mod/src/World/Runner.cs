// DontDestroyOnLoad host for coroutines and the per-frame room logic (maggots, springs, hazard respawn points).
using System;
using System.Collections;
using Bilewater.Core;
using GlobalEnums;
using UnityEngine;

namespace Bilewater.World
{
    public class Runner : MonoBehaviour
    {
        private static Runner instance;
        private bool wasInSpring;
        private float nextRespawnCheck;

        public static Runner Ensure()
        {
            if (instance != null) return instance;
            GameObject go = new GameObject("Bilewater Runner");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<Runner>();
            return instance;
        }

        public static void Run(IEnumerator routine)
        {
            if (routine == null) return;
            Ensure().StartCoroutine(Safe(routine));
        }

        /// <summary>Runs a coroutine and logs (instead of propagating) its exceptions.</summary>
        private static IEnumerator Safe(IEnumerator inner)
        {
            while (true)
            {
                bool more;
                try { more = inner.MoveNext(); }
                catch (Exception e) { Log.Error("Coroutine", e); yield break; }
                if (!more) yield break;
                yield return inner.Current;
            }
        }

        private void Update()
        {
            RoomBuilder.Room room = RoomBuilder.Current;
            if (room == null || !room.Alive) { wasInSpring = false; return; }
            HeroController hero = HeroController.instance;
            GameManager gm = GameManager.instance;
            if (hero == null || gm == null) return;
            try
            {
                MaggotWater.Tick(room, hero);
                Springs(room, hero);
                if (Time.time >= nextRespawnCheck)
                {
                    nextRespawnCheck = Time.time + 0.5f;
                    AutoHazardRespawn(room, hero, gm);
                }
            }
            catch (Exception e)
            {
                Log.Error("Room update", e);
                nextRespawnCheck = Time.time + 5f;
            }
        }

        /// <summary>Benches are springs: entering one heals to full and removes maggots (no respawn point).</summary>
        private void Springs(RoomBuilder.Room room, HeroController hero)
        {
            if (room.Springs.Count == 0 || hero.cState.dead) { wasInSpring = false; return; }
            Vector2 p = hero.transform.position;
            bool inside = false;
            foreach (Vector2 s in room.Springs)
                if (Mathf.Abs(p.x - s.x) < 2f && Mathf.Abs(p.y - s.y) < 3f) { inside = true; break; }
            if (inside && !wasInSpring)
            {
                hero.MaxHealth();
                MaggotWater.Clear("spring");
                Log.Debug("Spring: healed");
            }
            wasInSpring = inside;
        }

        /// <summary>The pack has no HazardRespawnTriggers, so after spikes the hero would go back to the entry gate.
        /// Instead remember safe ground every 0.5 s (on terrain, away from spikes/damage and maggot water).</summary>
        private static void AutoHazardRespawn(RoomBuilder.Room room, HeroController hero, GameManager gm)
        {
            if (gm.gameState != GameState.PLAYING || gm.IsInSceneTransition) return;
            HeroControllerStates st = hero.cState;
            if (st.dead || st.hazardDeath || st.transitioning || !st.onGround || !hero.acceptingInput || hero.controlReqlinquished) return;
            Vector2 p = hero.transform.position;
            foreach (Rect r in room.HazardBoxes)
                if (p.x > r.xMin - 3f && p.x < r.xMax + 3f && p.y > r.yMin - 3f && p.y < r.yMax + 3f) return;
            foreach (Region m in room.Maggot)
                if (p.x > m.Box[0] - 2f && p.x < m.Box[2] + 2f && p.y > m.Box[1] - 2f && p.y < m.Box[3] + 3f) return;
            RaycastHit2D hit = Physics2D.Raycast(p, Vector2.down, 2.5f, 1 << Hazards.TerrainLayer);
            if (hit.collider == null || hit.collider.isTrigger) return;
            hero.SetHazardRespawn(p, st.facingRight);
        }
    }
}
