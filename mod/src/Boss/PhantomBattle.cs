// Battle controller for Organ_01 (Silksong "Boss Scene", [FSM] Control_Boss Scene_Organ_01; research phantom.md §7).
// Agent PHANTOM.
//
// Flow:  Waiting --(hero walks into the arena)--> Enter: seal exits ("BG CLOSE"), lock camera ("CamLock Boss"),
//        1.25 s -> Organ Hit (organ player clip) -> Organ Note (shake, 0.7 s, Phantom music) -> BG Fog 1 s ->
//        FG Antic 0.5 s -> FG Column: organ player hidden, the steam column damages (1.5 s) ->
//        Start Battle: column off, Phantom appears, title "Phantom" -> fight.
//        Phantom's death sequence done -> 1 s -> unseal, unlock camera, area music; reward message.
// Defeated (PhantomSave.Defeated) -> nothing happens: no seal, no Phantom, organ player hidden ([FSM] "Defeated").
// Hero death mid-fight: Phantom stops (Hornet Dead state), the arena opens at once (HK's death sequence leaves the scene).
// Soft-lock guards: Phantom destroyed without dying -> open; the hero lock in the final parry is owned by Phantom
// (HeroGrip heartbeat + 30 s cap (Phantom.LockCap) + OnDisable/OnDestroy restores); OnDestroy here always unseals/unlocks.
using System;
using System.Collections;
using System.Collections.Generic;
using Bilewater.Actors;
using Bilewater.Pack;
using UnityEngine;

namespace Bilewater.Boss
{
    public class PhantomBattle : MonoBehaviour
    {
        public const float TriggerHold = 0.25f;       // TUNE: hero must stay in the trigger region this long
        public const float EnterWait = 1.25f;         // [FSM] Enter
        public const float OrganHitFallback = 0.4f;   // TUNE: "Organ Hit" clip until its trigger frame
        public const float OrganNote = 0.7f;          // [FSM] Organ Note
        public const float BgFog = 1f;                // [FSM] BG Fog
        public const float FgAntic = 0.5f;            // [FSM] FG Antic
        public const float FgColumn = 1.5f;           // [FSM] FG Column (Fog Damager active)
        public const float EndDelay = 1f;             // [FSM] End: 1 s, then gates open
        public const float DefeatFallback = 20f;      // TUNE: open the arena even if the death sequence never reports
        public static readonly Vector2 ColumnSize = new Vector2(3f, 22f); // TUNE: steam column (Fog Damager) size
        public const int ColumnDamage = 1;            // [GP] the opening steam pillar deals damage (1 mask TUNE)

        public static PhantomBattle Active { get; private set; }

        private enum Phase { Waiting, Intro, Fight, Done, Aborted }

        private LevelData level;
        private Transform root;
        private PhantomArena arena;
        private Phantom phantom;
        private PhantomOrgan organ;
        private Phase phase = Phase.Waiting;
        private bool sealedByUs, cameraLocked, ended;
        private float inTriggerSince = -1f;
        private float diedAt = -1f;
        private bool rewardMessage;
        private PhantomHitbox column;
        private PhantomVisual columnView, bgColumnView;

        // =====================================================================================
        // Setup
        // =====================================================================================

        public static LevelData CurrentLevel()
        {
            try
            {
                var room = Bilewater.World.RoomBuilder.Current;
                return room != null ? room.Level : null;
            }
            catch (Exception) { return null; }
        }

        public static PhantomBattle Attach(LevelData level, Transform root, List<EnemyBase> roomEnemies)
        {
            GameObject go = new GameObject("BW Phantom Boss Scene");
            if (root != null) go.transform.SetParent(root, false);
            PhantomBattle b = go.AddComponent<PhantomBattle>();
            b.level = level;
            b.root = root;
            b.Init(roomEnemies);
            return b;
        }

        private void Init(List<EnemyBase> roomEnemies)
        {
            Active = this;

            // Instances the core may have spawned through the registry (Phantom listed as a normal enemy, organ player).
            List<Phantom> existing = new List<Phantom>();
            if (roomEnemies != null)
                foreach (EnemyBase e in roomEnemies)
                {
                    Phantom p = e as Phantom;
                    if (p != null && !p.Dead && !existing.Contains(p)) existing.Add(p);
                    PhantomOrgan o = e as PhantomOrgan;
                    if (o != null && organ == null) organ = o;
                }
            foreach (Phantom p in FindObjectsOfType<Phantom>())
                if (p != null && !p.Dead && !p.Claimed && !existing.Contains(p)) existing.Add(p);
            if (organ == null) organ = FindObjectOfType<PhantomOrgan>();

            EnemySpawn bossSpawn = level != null ? level.Boss : null;
            if ((bossSpawn == null || !PhantomCatalog.IsPhantomType(bossSpawn.Type)) && existing.Count > 0) bossSpawn = existing[0].Spawn;
            arena = PhantomArena.Compute(level, bossSpawn);

            if (PhantomSave.Defeated)
            {
                foreach (Phantom p in existing) Destroy(p.gameObject);
                if (organ != null) organ.Hide();
                phase = Phase.Done;
                Modding.Logger.Log("[Bilewater] Phantom already defeated: Exhaust Organ stays open.");
                return;
            }

            if (existing.Count > 0) phantom = existing[0];
            for (int i = 1; i < existing.Count; i++) Destroy(existing[i].gameObject);
            if (phantom == null)
            {
                EnemySpawn s = bossSpawn != null
                    ? new EnemySpawn { Type = bossSpawn.Type, Path = bossSpawn.Path, X = bossSpawn.X, Y = bossSpawn.Y, FacingRight = bossSpawn.FacingRight, Wave = -1 }
                    : new EnemySpawn { Type = Phantom.ActorName, X = arena.MapX(80f), Y = arena.FloorY + 0.1f, Path = "Boss Scene/Phantom" };
                phantom = Phantom.Create(s);
            }
            if (root != null) phantom.transform.SetParent(root, true);
            // Start on the floor inside the arena (the spawn may hang in the air: bosses start inactive in Silksong).
            float sx = Mathf.Clamp(phantom.transform.position.x, arena.LeftX, arena.RightX);
            phantom.transform.position = new Vector3(sx, arena.FloorY + 0.05f, phantom.transform.position.z);
            phantom.Claim(arena, transform);
            phantom.Died += OnPhantomDied;
            phantom.DefeatSequenceDone += OnDefeatDone;
            Modding.Logger.Log("[Bilewater] Phantom battle ready (HP " + phantom.MaxHp + ").");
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
                    if (h == null || !EnemyBase.HeroActive || phantom == null) { inTriggerSince = -1f; return; }
                    if (!arena.InTrigger(h.transform.position)) { inTriggerSince = -1f; return; }
                    if (inTriggerSince < 0f) inTriggerSince = Time.time;
                    if (Time.time - inTriggerSince >= TriggerHold) StartBattle();
                    break;
                }
                case Phase.Intro:
                case Phase.Fight:
                {
                    HeroController h = HeroController.instance;
                    if (h != null && h.cState.dead) { OnHeroDead(); return; }
                    if (diedAt > 0f && Time.time - diedAt > DefeatFallback) EndBattle();
                    if (phantom == null && diedAt < 0f)
                    {
                        Modding.Logger.LogWarn("[Bilewater] Phantom vanished mid-fight; opening the arena.");
                        CleanupIntro();
                        OpenArena();
                        phase = Phase.Aborted;
                    }
                    break;
                }
            }
        }

        private void StartBattle()
        {
            phase = Phase.Intro;
            BossFx.Safe(() => { Bilewater.World.Arena.SealExits(true); sealedByUs = true; }, "Arena.SealExits(true)");
            BossFx.Safe(() => { Bilewater.World.CameraLocks.Lock(arena.CameraRect()); cameraLocked = true; }, "CameraLocks.Lock");
            StartCoroutine(Intro());
        }

        private IEnumerator Intro()
        {
            BossCatalog.MusicStop();                 // [FSM] snapshot "Silent" over 2 s
            yield return new WaitForSeconds(EnterWait);
            // Organ Hit
            float hit = organ != null ? organ.PlayHit() : 0f;
            yield return new WaitForSeconds(hit > 0.01f ? Mathf.Min(hit, 1.5f) : OrganHitFallback);
            // Organ Note: shake + rumble, 0.7 s, then the Phantom music cue
            BossFx.Shake(BossFx.ShakeAverage);
            yield return new WaitForSeconds(OrganNote);
            PhantomMusic.Play();
            // BG Fog: background steam column hides Phantom ([W])
            float colX = phantom != null ? phantom.transform.position.x : arena.MapX(80f);
            bgColumnView = PhantomVisual.Create("Fog Column BG", transform, new Vector2(colX, arena.FloorY), ColumnSize * 1.3f,
                new Color(0.7f, 0.72f, 0.8f, 0.18f), 2);
            BossFx.Shake(BossFx.ShakeSmall);
            yield return new WaitForSeconds(BgFog);
            // FG Antic
            columnView = PhantomVisual.Create("Fog Column FG", transform, new Vector2(colX, arena.FloorY), ColumnSize,
                new Color(0.88f, 0.9f, 0.96f, 0.15f), 14);
            yield return new WaitForSeconds(FgAntic);
            // FG Column: organ player gone, the column damages
            if (organ != null) organ.Hide();
            columnView.Fade(0.55f, 0.15f);
            column = PhantomHitbox.Create("Fog Damager", transform, ColumnSize, ColumnDamage, false, Color.white);
            column.On(new Vector2(colX, arena.FloorY + ColumnSize.y * 0.5f), 0f);
            BossFx.Shake(BossFx.ShakeAverage);
            yield return new WaitForSeconds(FgColumn);
            // Start Battle
            CleanupIntro();
            phase = Phase.Fight;
            if (phantom != null && !phantom.Dead) phantom.Appear();
            BossCatalog.ShowBossTitle("Phantom", "");
        }

        private void CleanupIntro()
        {
            if (column != null) { Destroy(column.gameObject); column = null; }
            if (columnView != null) { columnView.Fade(0f, 1f); Destroy(columnView.gameObject, 1.1f); columnView = null; }
            if (bgColumnView != null) { bgColumnView.Fade(0f, 1.5f); Destroy(bgColumnView.gameObject, 1.6f); bgColumnView = null; }
        }

        // =====================================================================================
        // Endings
        // =====================================================================================

        private void OnPhantomDied(EnemyBase e)
        {
            diedAt = Time.time;
            PhantomSave.Defeated = true;  // saved at once: leaving during the death sequence cannot lose the win
            GrantReward();
        }

        private void GrantReward()
        {
            if (PhantomSave.RewardTaken) return;
            PhantomSave.RewardTaken = true;
            PlayerData pd = PlayerData.instance;
            if (pd == null) return;
            // Silksong gives Cross Stitch (a Silk Skill); HK has no equivalent. Reward: one Pale Ore (verified field `ore`).
            pd.IntAdd("ore", 1);
            rewardMessage = true;
            Modding.Logger.Log("[Bilewater] Phantom reward: +1 Pale Ore (now " + pd.ore + ").");
        }

        private void OnDefeatDone()
        {
            StartCoroutine(EndAfter(EndDelay));
        }

        private IEnumerator EndAfter(float t)
        {
            yield return new WaitForSeconds(t);
            EndBattle();
        }

        private void EndBattle()
        {
            if (ended) return;
            ended = true;
            phase = Phase.Done;
            CleanupIntro();
            OpenArena();
            BossCatalog.MusicPlayArea();
            if (rewardMessage) BossCatalog.ShowBossTitle("Pale Ore", "Obtained");
        }

        private void OnHeroDead()
        {
            phase = Phase.Aborted;
            StopAllCoroutines();
            CleanupIntro();
            if (phantom != null) phantom.OnHeroDied();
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
            if (phantom != null)
            {
                phantom.Died -= OnPhantomDied;
                phantom.DefeatSequenceDone -= OnDefeatDone;
            }
            if (Active == this) Active = null;
        }
    }
}
