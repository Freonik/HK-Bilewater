// Battle scene for Shadow_18 (Silksong "Battle Scene": 5 gauntlet waves, then "Wave 6 - Boss" = Groal).
// Research bilewater.md §4.2 (waves, spike-ball swings) and §4.3 (entrance). Boss agent.
//
// Flow:  Waiting --(hero walks into the arena)--> seal exits, lock camera, boss music
//        --> waves 1..5 (next wave when every enemy of the current one is dead; spike ball 2 s after wave 3 is queued,
//            double swing after wave 5)  --> LS.gauntletDone = true
//        --> Groal entrance (fake "battle over" pause, burst from the pool, roar) --> fight
//        --> Groal dead: LS.groalDefeated, reward (+1 charm notch once, LS.rewardTaken); after the death sequence:
//            unseal, unlock camera, area music, message.
// Re-entry: groalDefeated -> nothing happens (no seal, no Groal). gauntletDone but not defeated -> the waves are
// skipped and walking into the arena goes straight to Groal's entrance (design choice, see docs/BOSS.md).
// Hero death mid-fight: Groal lets go, exits are unsealed and the camera unlocked at once (the scene is then left by
// HK's death sequence anyway). Nothing here is static except `Active`, which is cleared in OnDestroy.
using System;
using System.Collections;
using System.Collections.Generic;
using Bilewater.Actors;
using Bilewater.Pack;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Bilewater.Boss
{
    public class GroalBattle : MonoBehaviour
    {
        public const float TriggerHold = 0.25f;     // TUNE: hero must stay in the trigger region this long
        public const float FirstWaveDelay = 1f;     // TUNE
        public const float BetweenWaves = 1f;       // TUNE
        public const float TrapAfterQueue = 2f;     // [FSM] spike ball swings 2 s after wave 3 / 5 is queued
        public const float WaveTimeout = 90f;       // TUNE: soft-lock guard, remaining enemies are killed
        public const float DefeatFallback = 12f;    // TUNE: end the battle even if the death sequence never reports
        public const float UnreachableKill = 20f;   // REVIEW_AI: wave enemy hidden/out of the room/in a wall this long -> killed

        public static GroalBattle Active { get; private set; }

        private enum Phase { Waiting, Gauntlet, Boss, Done, Aborted }

        private LevelData level;
        private Transform root;
        private ArenaGeometry arena;
        private Groal groal;
        private SpikeBallTrap trap;
        private List<List<EnemySpawn>> waves;
        private readonly List<EnemyBase> current = new List<EnemyBase>();
        private readonly Dictionary<EnemyBase, float> unreachableSince = new Dictionary<EnemyBase, float>();
        private Phase phase = Phase.Waiting;
        private bool sealedByUs, cameraLocked;
        private float inTriggerSince = -1f;
        private float groalDiedAt = -1f;
        private bool ended;
        private bool wavesFromPack;

        // =====================================================================================
        // Setup
        // =====================================================================================

        /// <summary>Current room's level data (via the core's RoomBuilder.Current), or null.</summary>
        public static LevelData CurrentLevel()
        {
            try
            {
                var room = Bilewater.World.RoomBuilder.Current;
                return room != null ? room.Level : null;
            }
            catch (Exception) { return null; }
        }

        public static GroalBattle Attach(LevelData level, Transform root, List<EnemyBase> roomEnemies)
        {
            GameObject go = new GameObject("BW Groal Battle Scene");
            if (root != null) go.transform.SetParent(root, false);
            GroalBattle b = go.AddComponent<GroalBattle>();
            b.level = level;
            b.root = root;
            b.Init(roomEnemies);
            return b;
        }

        private void Init(List<EnemyBase> roomEnemies)
        {
            Active = this;
            arena = ArenaGeometry.Compute(level, level != null ? level.Boss : null);

            // A Groal may already exist if the core spawned LevelData.Boss through the registry.
            List<Groal> existing = new List<Groal>();
            if (roomEnemies != null)
                foreach (EnemyBase e in roomEnemies)
                {
                    Groal g = e as Groal;
                    if (g != null && !g.Dead && !existing.Contains(g)) existing.Add(g);
                }
            foreach (Groal g in FindObjectsOfType<Groal>())
                if (g != null && !g.Dead && !g.Claimed && !existing.Contains(g)) existing.Add(g);

            Bilewater.Core.SaveData ls = BossCatalog.LS();
            if (ls != null && ls.groalDefeated)
            {
                foreach (Groal g in existing) Destroy(g.gameObject);
                phase = Phase.Done;
                Modding.Logger.Log("[Bilewater] Groal already defeated: arena stays open.");
                return;
            }

            if (existing.Count > 0) groal = existing[0];
            for (int i = 1; i < existing.Count; i++) Destroy(existing[i].gameObject);
            if (groal == null)
            {
                EnemySpawn s = level != null && level.Boss != null ? level.Boss
                    : new EnemySpawn { Type = Groal.ActorName, X = arena.XCentre, Y = arena.HideY, Path = "Battle Scene/Wave 6 - Boss/Swamp Shaman" };
                groal = Groal.Create(s);
            }
            if (root != null) groal.transform.SetParent(root, true);
            trap = SpikeBallTrap.Create(arena, transform);
            groal.Claim(arena, trap);
            groal.Died += OnGroalDied;
            groal.DefeatSequenceDone += OnDefeatDone;
            waves = BuildWaves();
            Modding.Logger.Log("[Bilewater] Groal battle ready: " + waves.Count + " waves"
                               + (ls != null && ls.gauntletDone ? " (gauntlet already done: straight to the boss)" : ""));
        }

        private List<List<EnemySpawn>> BuildWaves()
        {
            List<List<EnemySpawn>> result = new List<List<EnemySpawn>>();
            if (level != null && level.Enemies != null)
            {
                SortedDictionary<int, List<EnemySpawn>> byWave = new SortedDictionary<int, List<EnemySpawn>>();
                foreach (EnemySpawn e in level.Enemies)
                {
                    if (e == null || e.Wave < 0 || BossCatalog.IsGroalType(e.Type)) continue;
                    List<EnemySpawn> l;
                    if (!byWave.TryGetValue(e.Wave, out l)) { l = new List<EnemySpawn>(); byWave[e.Wave] = l; }
                    l.Add(e);
                }
                foreach (KeyValuePair<int, List<EnemySpawn>> kv in byWave) result.Add(kv.Value);
            }
            if (result.Count > 0) { wavesFromPack = true; return result; }

            // Researched composition (§4.2): 2 Stilkin | 2 Trappers | 3 Squits | Stilkin + Trapper | 2 Squits + Trapper.
            const string M = "Swamp Muckman", T = "Swamp Muckman Tall", Q = "Swamp Mosquito";
            string[][] comp =
            {
                new[] { M, M },
                new[] { T, T },
                new[] { Q, Q, Q },
                new[] { M, T },
                new[] { Q, Q, T }
            };
            for (int w = 0; w < comp.Length; w++)
            {
                List<EnemySpawn> l = new List<EnemySpawn>();
                for (int i = 0; i < comp[w].Length; i++)
                    l.Add(new EnemySpawn { Type = comp[w][i], Wave = w, Path = "Battle Scene/Wave " + (w + 1) + "/" + comp[w][i] + " " + i });
                result.Add(l);
            }
            return result;
        }

        /// <summary>Positions for researched waves (no pack data): ground/water enemies on the pool surface away from the
        /// hero (they make their battle "Water Exit"), flyers at hover height. TUNE.</summary>
        private void PlaceDefault(EnemySpawn s, int index, int count)
        {
            bool flyer = string.Equals(EnemyRegistry.StripSuffix(s.Type), "Swamp Mosquito", StringComparison.OrdinalIgnoreCase);
            Vector2 hero = EnemyBase.HeroTransform != null ? (Vector2)EnemyBase.HeroTransform.position : new Vector2(arena.XCentre, arena.WaterY);
            float x = arena.XCentre;
            for (int tries = 0; tries < 12; tries++)
            {
                // Spread the wave across the arena, then jitter.
                float slot = count <= 1 ? 0.5f : (index + 0.5f) / count;
                x = Mathf.Lerp(arena.XMin + 2f, arena.XMax - 2f, slot) + Random.Range(-2.5f, 2.5f);
                if (Mathf.Abs(x - hero.x) >= 5f) break;
            }
            x = Mathf.Clamp(x, arena.XMin + 1f, arena.XMax - 1f);
            s.X = x;
            s.Y = flyer ? arena.BuzzY + Random.Range(-1f, 1.5f) : arena.WaterY + 0.2f;
            s.FacingRight = hero.x >= x;
        }

        // =====================================================================================
        // Loop
        // =====================================================================================

        private void Update()
        {
            switch (phase)
            {
                case Phase.Waiting:
                {
                    HeroController h = HeroController.instance;
                    if (h == null || !EnemyBase.HeroActive || groal == null) { inTriggerSince = -1f; return; }
                    if (!arena.InTrigger(h.transform.position)) { inTriggerSince = -1f; return; }
                    if (inTriggerSince < 0f) inTriggerSince = Time.time;
                    if (Time.time - inTriggerSince >= TriggerHold) StartBattle();
                    break;
                }
                case Phase.Gauntlet:
                case Phase.Boss:
                {
                    HeroController h = HeroController.instance;
                    if (h != null && h.cState.dead) { OnHeroDead(); return; }
                    if (phase == Phase.Boss && groalDiedAt > 0f && Time.time - groalDiedAt > DefeatFallback) EndBattle();
                    if (phase == Phase.Boss && groal == null && groalDiedAt < 0f)
                    {
                        // Destroyed without dying (should not happen): never leave the arena sealed.
                        Modding.Logger.LogWarn("[Bilewater] Groal vanished mid-fight; opening the arena.");
                        OpenArena();
                        phase = Phase.Aborted;
                    }
                    break;
                }
            }
        }

        private void StartBattle()
        {
            phase = Phase.Gauntlet;
            Bilewater.Core.SaveData ls = BossCatalog.LS();
            bool skipWaves = ls != null && ls.gauntletDone;
            BossFx.Safe(() => { Bilewater.World.Arena.SealExits(true); sealedByUs = true; }, "Arena.SealExits(true)");
            BossFx.Safe(() => { Bilewater.World.CameraLocks.Lock(arena.CameraRect()); cameraLocked = true; }, "CameraLocks.Lock");
            if (!skipWaves) BossCatalog.MusicPlayBoss();
            StartCoroutine(Battle(skipWaves));
        }

        private IEnumerator Battle(bool skipWaves)
        {
            if (!skipWaves)
            {
                yield return new WaitForSeconds(FirstWaveDelay);
                for (int w = 0; w < waves.Count; w++)
                {
                    SpawnWave(w);
                    // [FSM] wave 3 "Trap Swings", wave 5 "Trap Swingsx2" (by order, whatever the pack numbering is).
                    if (w == 2) StartCoroutine(TrapAfter(TrapAfterQueue, false));
                    if (w == 4) StartCoroutine(TrapAfter(TrapAfterQueue, true));
                    float t0 = Time.time;
                    while (AnyAlive())
                    {
                        if (Time.time - t0 > WaveTimeout)
                        {
                            Modding.Logger.LogWarn("[Bilewater] Gauntlet wave " + (w + 1) + " timed out; killing the rest.");
                            foreach (EnemyBase e in current) if (e != null && !e.Dead) e.Kill();
                            break;
                        }
                        yield return null;
                    }
                    current.Clear();
                    yield return new WaitForSeconds(w < waves.Count - 1 ? BetweenWaves : 0.5f);
                }
                Bilewater.Core.SaveData ls = BossCatalog.LS();
                if (ls != null) ls.gauntletDone = true;
            }
            if (groal == null || groal.Dead) { EndBattle(); yield break; }
            phase = Phase.Boss;
            groal.BeginEntrance(!skipWaves);
        }

        private IEnumerator TrapAfter(float t, bool doubleSwing)
        {
            yield return new WaitForSeconds(t);
            if (trap != null && (phase == Phase.Gauntlet || phase == Phase.Boss)) trap.Fire(doubleSwing);
        }

        private void SpawnWave(int w)
        {
            current.Clear();
            unreachableSince.Clear();
            List<EnemySpawn> list = waves[w];
            for (int i = 0; i < list.Count; i++)
            {
                EnemySpawn src = list[i];
                EnemySpawn s = new EnemySpawn
                {
                    Type = src.Type, Path = src.Path, X = src.X, Y = src.Y, FacingRight = src.FacingRight,
                    Wave = Mathf.Max(0, src.Wave)
                };
                if (!wavesFromPack) PlaceDefault(s, i, list.Count);
                else
                {
                    s.X = Mathf.Clamp(s.X, 1f, arena.RoomW - 1f);
                    s.Y = Mathf.Clamp(s.Y, 1f, arena.RoomH - 1f);
                }
                EnemyBase e = EnemyRegistry.Spawn(s);
                if (e == null) continue;
                if (root != null) e.transform.SetParent(root, true);
                // REVIEW_AI: the pollywog spawner proxy is inert and never dies; it must not gate the wave.
                if (e is Bilewater.Enemies.PollywogSpawnerProxy) continue;
                current.Add(e);
            }
            Modding.Logger.Log("[Bilewater] Gauntlet wave " + (w + 1) + "/" + waves.Count + ": " + current.Count + " enemies");
        }

        private bool AnyAlive()
        {
            bool any = false;
            foreach (EnemyBase e in current)
            {
                if (e == null || e.Dead) continue;
                Vector2 p = e.transform.position;
                if (p.y < -5f || p.x < -10f || p.x > arena.RoomW + 10f) { e.Kill(); continue; } // fell out of the room
                // REVIEW_AI soft-lock guard: an enemy that stays hidden, outside the room or stuck inside terrain for
                // UnreachableKill seconds is killed (battle Stilkin are hidden for ~3 s per cycle, so this never
                // touches a healthy enemy). The 90 s wave timeout stays as the last resort.
                if (Unreachable(e, p))
                {
                    float since;
                    if (!unreachableSince.TryGetValue(e, out since)) { since = Time.time; unreachableSince[e] = since; }
                    if (Time.time - since > UnreachableKill)
                    {
                        Modding.Logger.LogWarn("[Bilewater] Gauntlet: " + e.name + " unreachable for " + UnreachableKill + " s; killed.");
                        e.Kill();
                        continue;
                    }
                }
                else unreachableSince.Remove(e);
                any = true;
            }
            return any;
        }

        private bool Unreachable(EnemyBase e, Vector2 p)
        {
            Bilewater.Enemies.BwEnemy be = e as Bilewater.Enemies.BwEnemy;
            if (be != null && be.Hidden) return true;
            if (p.x < -2f || p.x > arena.RoomW + 2f || p.y < -2f || p.y > arena.RoomH + 4f) return true;
            Vector2 c = p + (e.Box != null ? e.Box.offset : Vector2.zero);
            return Physics2D.OverlapPoint(c, EnemyBase.TerrainMask) != null;
        }

        // =====================================================================================
        // Endings
        // =====================================================================================

        private void OnGroalDied(EnemyBase e)
        {
            groalDiedAt = Time.time;
            Bilewater.Core.SaveData ls = BossCatalog.LS();
            if (ls != null)
            {
                ls.gauntletDone = true;
                ls.groalDefeated = true;
            }
            // Reward right away (so leaving during the death sequence cannot lose it); the message comes at the end.
            GrantReward();
        }

        private void OnDefeatDone()
        {
            EndBattle();
        }

        private bool rewardGranted;
        private bool rewardMessage;

        private void GrantReward()
        {
            Bilewater.Core.SaveData ls = BossCatalog.LS();
            if (ls == null || ls.rewardTaken) return;
            ls.rewardTaken = true;
            PlayerData pd = PlayerData.instance;
            if (pd == null) return;
            if (pd.charmSlots < 11) // HK's notch maximum
            {
                pd.IntAdd("charmSlots", 1);
                rewardMessage = true;
                Modding.Logger.Log("[Bilewater] Groal reward: +1 charm notch (now " + pd.charmSlots + ").");
            }
            else Modding.Logger.Log("[Bilewater] Groal reward skipped: already at 11 charm notches.");
            rewardGranted = true;
        }

        private void EndBattle()
        {
            if (ended) return;
            ended = true;
            phase = Phase.Done;
            if (groal != null) groal.KillCrew();
            OpenArena();
            BossCatalog.MusicPlayArea();
            if (rewardGranted && rewardMessage) BossCatalog.ShowBossTitle("Charm Notch", "Obtained");
        }

        private void OnHeroDead()
        {
            phase = Phase.Aborted;
            StopAllCoroutines();
            if (groal != null) groal.OnHeroDied();
            OpenArena();
        }

        private void OpenArena()
        {
            if (sealedByUs) { sealedByUs = false; BossFx.Safe(() => Bilewater.World.Arena.SealExits(false), "Arena.SealExits(false)"); }
            if (cameraLocked) { cameraLocked = false; BossFx.Safe(() => Bilewater.World.CameraLocks.Unlock(), "CameraLocks.Unlock"); }
        }

        private void OnDestroy()
        {
            OpenArena();
            if (groal != null)
            {
                groal.Died -= OnGroalDied;
                groal.DefeatSequenceDone -= OnDefeatDone;
            }
            if (Active == this) Active = null;
        }
    }
}
