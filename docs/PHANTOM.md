# Boss: Phantom (`Phantom`, Exhaust Organ `Organ_01`)

Code: `mod/src/Boss/Phantom*.cs` (namespace `Bilewater.Boss`). Research with sources: `/home/claude/research/phantom.md`
([FSM] = jakobhellermann/hk-fsms `Control_Phantom`, `Control_Boss Scene_Organ_01`, `Stun Control_Phantom`,
`Death Control_Phantom`; [W] = hollowknight.wiki/w/Phantom; [GP] = gamepressure guide; [RK] = HP table).
Anything not in the research is marked `// TUNE` in the code and listed below.

| File | Role |
|---|---|
| `PhantomCatalog.cs` | `RegisterAll()` (called by `BilewaterMod.Initialize`): registry aliases, PlayerData hooks, `RoomBuilt` -> battle |
| `PhantomBattle.cs` | Boss Scene: trigger, seal/camera/music, organ + steam-column intro, title, end, reward, hero death |
| `Phantom.cs` | The boss (`EnemyBase`): FSM port, stagger, final parry, death sequence |
| `PhantomParts.cs` | Attack hitboxes (not children of the boss), the longpin, steam/fog visuals, organ proxy, Phantom music |
| `PhantomArena.cs` | Arena found from the room (floor under the spawn, walls left/right); FSM coordinates mapped onto it |
| `PhantomSave.cs` | `Defeated` / `RewardTaken` persistence (see "Save data") |

Registry: `Phantom`, `PHANTOM`, `Phantom Boss`, `Boss Phantom`, `Phantom_Boss`, `PhantomBoss`, `Boss Scene/Phantom`
-> `Phantom`; `Organ Phantom`, `Organ_Phantom`, `OrganPhantom` -> inert `PhantomOrgan` (the organ player).
The battle attaches when `Level.Name == "Organ_01"` or `Level.Boss.Type` is a Phantom alias (the extractor exports
`Boss Scene/Phantom` as `LevelData.Boss`, type `Phantom`).

## Arena
FSM absolute coordinates: walls ~72 / ~97 (pin thunk X), floor ~102.5 (aerial thunk Y 102.58), jump/teleport X 76..93,
aerial throw window Y 108..112, teleport-air Y 110, Lightfall exit Y 122.2, Lightfall X 76.7..92.84, air-dash stop Y 105.
`PhantomArena.Compute` finds the floor under the boss spawn and the walls with raycasts at floor + 2.5; X is mapped
linearly between the walls (`MapX`), Y relative to the floor (`MapY`). Fallback: research width 25 u around the spawn.
Camera locked on the arena centre X, floor + 6 (TUNE). Trigger: between the walls, floor - 1.5 .. floor + 15, 0.25 s (TUNE).

## Battle flow ([FSM] Boss Scene)
1. `PhantomSave.Defeated` -> nothing (no seal, no Phantom, organ player hidden).
2. Hero in the trigger -> seal exits, camera lock, music cut; 1.25 s -> organ player "Organ Hit" -> shake, 0.7 s ->
   Phantom music (pack key `phantom`, else `Music.PlayBoss()`) -> background steam column 1 s -> foreground column
   antic 0.5 s -> the column falls on Phantom's spot and **damages (1)** for 1.5 s, organ player hidden ->
   Phantom appears (Tele In), title "Phantom", 1 s pause -> fight.
3. Phantom dies (final parry) -> `Defeated` saved at once + reward (+1 Pale Ore via `PlayerData.IntAdd("ore", 1)`, once,
   `RewardTaken`). After the death sequence + 1 s: unseal, camera unlock, area music, message "Pale Ore / Obtained".
4. Hero dies -> Phantom stops attacking (Hornet Dead: idle, facing away), arena opens at once. Re-entry = full intro again.

## Moveset (HP 650 x `BossHpScale`)
Thresholds from the FSM: Lightfall possible at <= 70 % (455), rage at < 35 % (227). Contact damage 1; every attack 1
([GP]) except the counter swipe (2, TUNE).

| Move | Behaviour and timings | Source |
|---|---|---|
| Loop | To Idle -> (0 HP: invincible) -> Rage? -> Dragoon? (0.2 vs 1, max 1/6, forced 6/1) -> Phase? (after rage 0.3/0.7) -> Range Check (\|dx\| <= 7 close) | FSM |
| Close picks | Flurry 0.8, Cross Stitch 1, Retreat 0.5, Run Away 0.5, Aerial Pin Rush 0.7; max repeats 2/1/1/1/1; forced after 5/3/6/6/5 | FSM |
| Far picks | Run To, Pin Rush, Aerial Pin Rush, Idle 1:1:1:1 (max 1/2/2/1, forced 3/3/3/5); final phase without Idle | FSM |
| Idle | 0.7 s (cut by damage) | FSM |
| Flurry | antic -> lunge 60 u/s (x0.825/frame) + hitbox -> pause (x0.75) -> lunge -> hero behind? -> Retreat; else pause -> lunge -> recover | FSM / W |
| Retreat | 22 u/s backwards 0.2 s; hitting a wall -> Flurry | FSM |
| Run Away / Run To | 12 u/s, 0.5 s (wall 4 u ahead ends it) / 0.75 s (\|dx\| <= 5.5 -> close picks); damage -> Range Check; a second run in a row is replaced (Flurry / throw) | FSM |
| Pin Rush | antic; pin 46 u/s forward (vulnerable, no stagger), 0.2 s; thunk at the walls (clamped); pin x0.85/frame 0.35 s; pull antic; dash 50 u/s to the pin (<= 1 u or 0.35 s); catch stab with hitbox | FSM / W |
| Aerial Pin Rush | jump to a random X in 76..93 (>= 5 u away, vx = dx x 1.5, vy 50, gravity 2.5 x 60); when falling below Y 110..112: aim at the hero (angle locks 160-240 / 0-20 / 300-360 deg), hover, throw 46 u/s, pull, dash 50 u/s to the pin (0.25 s, stops 2.5 u above the floor), catch, fall. 50 %: aerial Cross Stitch instead when the hero is within 5 u | FSM / W |
| Cross Stitch | antic; 0.6 s counter stance (invincible, blue tint); a blocked hit -> slide, hero pushed back, triple-slash box 0.33 s (2 dmg) with Phantom hidden; if it missed, a lunge stab with hitbox; recover | FSM / W |
| Lightfall | antic 0.1 s; launch (10 fwd, 100 up) until 19.7 u above the floor; hidden 0.25 s; X = hero +-4 (clamped); a steam column marks the spot for 0.85 s (rage 0.6, from a teleport 0.9); column hitbox 0.05 s + ground blast 0.3 s; lands | FSM / W |
| Rage (P2) | once below 35 %: roar 1 s (no contact), then 5 Lightfalls in a row; the final fog fades in over 5 s; every later loop teleports first with the aerial throw forced once | FSM / W |
| Misty Step | Tele Out; then teleport 0.5 (ground, >= 6.5 u from the hero, >= 5 u from herself) / aerial throw 0.3 (Y 110, >= 4 u from the hero) / Lightfall 0.2 | FSM / W |
| Stagger | 17th hit (16 counted before the check; hits during throws still count but cannot stagger); knocked 10 back / 25 up; 1.5 s down (each hit -0.25 s); always an Aerial Pin Rush afterwards | FSM / W |
| 0 HP | no death: invincible after the current move (HP can go negative while vulnerable, min -1000); any blocked hit -> **final parry** | FSM / W |
| Final parry | hero locked (HeroGrip roar lock), Phantom springs 6 u back, lands, prepares (2.25 s + 0.5 s), rushes in; **press Quick Cast (or Cast) within 6 s** (FSM: 1.5 s at timeScale 0.25). Success -> death. Miss -> HP 60 (x BossHpScale), final phase off, counter swipe | FSM / W |
| Death | 0.43 s cross-slash flashes + jitter, 2 s, 1.5 s, 3.5 s death steam (rumble), burst; hero released and healed (RefillAll -> `MaxHealth()`), fog fades; 3 s -> battle end | FSM |

### Clips (tk2d names from the FSM; all optional)
`Idle, Jump Antic, Jump, Jump Fall, Land, Evade Antic, Evade, Evade Recover, Run, Stab Antic, Stab 1, Stab 2, Stab 3,
Stab Recover, StabToEvade, Throw Antic, Throw, Throw Pull, Throw Dash, Catch Stab, Air Throw Antic, Air Throw,
Air Throw Pull, Air Throw Dash, A Throw Grab, Parry Antic, Parry Stance, Parry End, Parry Hit, Parry Absent, Parry Stab,
Parry StabMiss, Dragoon Antic, Dragoon Up, Dragoon Land, Recover, Rage Roar, Tele Out, Tele In, Stun Air, Stun Land,
Stun Hit, Stun Recover, Final Parry Hit, Final Parry Dash, Death Stagger, Dead`. Pin actor `Phantom Pin`: `Pin Fly`,
`Pin Thunk`. Organ actor `Organ Phantom`: `Organ Playing`, `Organ Hit`. With the placeholder actor (only `Idle`) every
wait uses its TUNE length, antics tint the body, the counter stance is blue, and attack hitboxes are drawn as faint boxes.

## Soft-lock safety
- The only hold on the hero is the final-parry roar lock (`HeroGrip.BeginRoarLock`, control + animation control).
  Released by: a missed parry, the death burst, hero death, `OnDisable`/`OnDestroy` (scene change), the HeroGrip
  heartbeat watchdog in `Phantom.Update` (the owning coroutine beats every frame; 0.5 s without a beat restores) and a
  30 s cap (`Phantom.LockCap`; a late parry plus the death sequence legitimately holds ~17 s). If the hero is not free
  (`HeroGrip.HeroFree`, which also rejects a hero held by a Slubberlug), the QTE runs without a lock. Only one hold on
  the hero can exist at a time (`HeroGrip.Holder` / `PollywogGrip.Holder`).
- No `Time.timeScale` changes (the FSM's 0.25 slow-motion is replaced by a 6 s real-time window).
- Phantom never dies from damage, only from the parry: if she vanishes without dying, the battle opens the arena;
  a 20 s fallback opens it if the death sequence never reports. `OnDestroy` always unseals/unlocks.
- Hitboxes, the pin and the fog are separate objects under the battle object, destroyed with the boss.
- Falling below the arena (gap in the pack terrain) teleports her back onto the floor.

## Save data
`PhantomSave`: `SaveData.phantomDefeated` / `phantomRewardTaken` (persisted by the API's ILocalSettings), accessed directly.
Saves of earlier builds kept markers in `SaveData.killedEnemies`; a marker still reads as true and is migrated into the
field on first read, and clearing a value removes the marker too. Verified API behaviour:
`PlayerData.SetBool/GetBool` with an unknown name neither throws nor logs - the value is dropped / read as false - and
`Set/GetPlayerBoolHook` only intercept. The hooks expose `bilewaterDefeatedPhantom` and `bilewaterPhantomReward` as
PlayerData bools (readable and writable, e.g. to reset the fight from a debug console).

## TUNE list (not in the research)
- Gravity unit 60 u/s^2 per "gravity 1" (Phantom 2.5 -> 150; consistent with the FSM's jump apex vs. throw window).
- Body 1.2 x 2.6, pin spawn 0.9 above the feet, pin 2.4 x 0.35 (harmless below 4 u/s, stuck pins harmless).
- Hitboxes: stabs 3.2 x 1.2, parry stab 3.6 x 1.2, catch stab 3.2 x 1.4, swipe 4.6 x 2.8, Lightfall column 2.4 x 22
  (0.05 s), blast 6 x 2.4 (0.3 s), intro column 3 x 22.
- Clip lengths: see `T*` constants in `Phantom.cs` (antics 0.3-0.45 s, recovers 0.25-0.5 s).
- Damage: everything 1 ([GP]); counter swipe 2 (Silksong multi-wound + 1, HK i-frames would block a second hit).
- Floor Y 102.5 (from the 102.58 thunk); arena trigger region and 0.25 s hold; camera Y; 20 s defeat fallback.
- Heavy (no nail knockback; Silksong recoil speed 15 not ported). Stagger counts spells as 1 hit.
- Rage guarded by `raging` as well as `Did Rage` (the FSM could roar twice if staggered between roar and Set Arena).
- `Dragoon Y` uses the floor when unset (FSM var starts at 0 if a teleport Lightfall comes first).
- Idle's "close by" check is not ported (it reads a stale distance in the FSM and practically never fires).
- Final parry: 6 s real-time window, Phantom 6 u away then 2.2 u, prompt via `Ui.ShowBossTitle("Parry!", "Quick Cast")`.
- Reward: +1 Pale Ore and a full heal (Silksong: Cross Stitch + RefillAll). Geo 0.

## Not implemented / differences
- Needolin "Sing" (no Needolin in HK) and the Needolin dialogue; Silk Skill / tool equip; achievement; journal entry;
  Wraiths; organ/fog particle art (translucent boxes instead); the cutscene puppets (DC Hornet / DC Phantom) and the
  hero's parry animation; slow motion; `disablePause`; audio/SFX (no boss sounds wired); Act-1 progression (lift, Mist).
