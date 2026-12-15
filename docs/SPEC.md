# Bilewater for Hollow Knight — technical spec (single source of truth)

Target: **Hollow Knight 1.5.78.11833 + Modding API v77** (Lumafly/Scarab). Mod name/assembly: `Bilewater`.
The mod ships **no Silksong assets**. A Python extractor builds a *level pack* from the user's own Steam copy of
Hollow Knight: Silksong (Unity 6000.0.50f1). The mod builds the rooms at runtime from that pack.

Research (read before coding, all in `/home/claude/research/`):
- `hk_modding.md` — verified HK 1.5.78 API facts (custom scenes, gates, camera, hazards, layers, titles, music, saving, gotchas).
- `refs.md` — reference DLLs + **compile command**: `/home/claude/tools/hkcsc.sh <out.dll> <files...>` (mono mcs, **C# 7 only**:
  no switch expressions, `is not`, `new()`, records, `[]` collection literals, `??=`, default interface members, file-scoped namespaces).
- `bilewater.md` — Bilewater content: rooms, enemies (behaviour + HP), Groal moveset, gauntlet, maggot water.
- `silksong_extract.md` + `scripts/` — Silksong data layout and tested UnityPy snippets.
- Proven compile-only prototype: `/home/claude/hello/BilewaterProof.cs` (custom scene loader with IL hook, room builder, gates, title/music helpers). Reuse it.
- Cecil inspector for checking any HK type/IL: `mono /home/claude/tools/Inspect.exe /home/claude/refs/Assembly-CSharp.dll <Type>` (`--find`, `--il`).
- Decompiled HK sources/FSM exports: `/home/claude/ext/windplusflower_hk-api-skill`, Architect-HK: `/home/claude/ext/Architect-HK`.

**Rule: never guess an HK API.** Check every member you use with Inspect.exe or the API source (`/home/claude/ext/hkapi-v77`).

## Repo layout and ownership

```
mod/src/Pack/PackModel.cs          CONTRACT (do not change without the lead)
mod/src/Actors/*.cs                CONTRACT: ActorLibrary, SpriteLoader, SpriteAnimator, EnemyBase, Projectile, EnemyRegistry
mod/src/Core/**                    core agent   (BilewaterMod.cs, Settings, SaveData, PackLoader, Log)
mod/src/World/**                   core agent   (CustomSceneLoader, RoomBuilder, Gates, Hazards, MaggotWater, WaterwaysEntrance, Ui/Music/WavLoader, CameraLocks)
mod/src/Enemies/**                 enemies agent (EnemyCatalog.RegisterAll + one file per enemy)
mod/src/Boss/**                    boss agent   (BossCatalog.RegisterAll, Groal, Gauntlet/BattleScene)
mod/build.sh, mod/Bilewater.csproj core agent
extractor/**                       extractor agent (Python 3.10+, UnityPy)
tests/**                           each agent adds its own tests
```
All C# is in namespace `Bilewater.<Folder>` (e.g. `Bilewater.Enemies`). Build everything together:
`/home/claude/tools/hkcsc.sh /tmp/bw/Bilewater.dll $(find /home/claude/hk-bilewater/mod/src -name '*.cs')` must give **0 errors and 0 warnings
you introduced**. If another agent's folder breaks the build, compile only `Pack/ Actors/` + your folder to check yours, and report it.

## Level pack format (format 1) — see PackModel.cs for exact fields

```
<pack>/pack.json                    PackManifest
<pack>/scenes/<Scene>/level.json    LevelData (Scene = Silksong name, e.g. Shadow_01)
<pack>/scenes/<Scene>/sprites/*.png
<pack>/actors/<Actor>/actor.json    ActorData (Actor = Silksong internal enemy name, e.g. "Swamp Muckman")
<pack>/actors/<Actor>/*.png
<pack>/audio/*.wav                  PCM16 WAV (mono or stereo)
```
- Default pack location: `<HK>/hollow_knight_Data/Managed/Mods/Bilewater/pack/` (= folder of the mod DLL + `/pack`). Settable in global settings.
- Coordinates are world units. Room bounds normalised to `[0,width] x [0,height]` (extractor shifts everything). Camera needs width ≥ 29.2, height ≥ 16.6 (pad if smaller).
- Colliders are **baked to world-space point lists** (`poly` closed / `edge` open). Box and circle colliders are converted to polys by the extractor.
- Collider roles: `terrain` (layer 8 solid), `spikes` (DamageHero hazardType 2), `maggot` (maggot water trigger), `water` (clean water trigger), `damage` (DamageHero hazardType 1), `camera` (CameraLockArea from bounding box), `other` (ignored).
- Sprites: PNG is the FULL sprite rect (already un-trimmed), pivot in 0..1 of the PNG, own ppu. Mod uses `SpriteRenderer`, position (x,y,z), rotation, scale, flip, color, sortingOrder = order.
- Enemies: `type` = Silksong GameObject name (clone suffix allowed); `wave` ≥ 0 means part of a battle scene (gauntlet) and must NOT spawn at room load.
- Boss: `LevelData.Boss` (type `Swamp Shaman` in `Shadow_18`).

## World / scenes (core agent)
- HK scene name of a pack room = `"BW_" + silksongName` (e.g. `BW_Shadow_01`). Registered with the custom scene loader (CreateScene + IL-patched SceneLoad, per hk_modding.md §4).
- Donor preloads ONLY these verified paths: `("Tutorial_01","_SceneManager")`, `("Tutorial_01","TileMap")`, `("Tutorial_01","_Managers")`, `("Waterways_01","_SceneManager")` (Waterways color/atmos). No enemy donors (enemies use IHitResponder, see below).
- Gates: every pack gate becomes a TransitionPoint (root object, gate name kept) with a HazardRespawnMarker. Target in pack → `BW_<target>`. Target outside the pack: the **entry gate** (configurable, default: the first gate of `Shadow_01` whose target is not a `Shadow_*` scene; fallback: first gate of the first scene) leads back to Royal Waterways; every other external gate is **sealed** with a solid terrain box.
- Royal Waterways entrance: in `Waterways_01` (configurable scene) add a door/gate leading to `BW_<entryScene>`. Position must be found at runtime robustly (e.g. from an existing TransitionPoint and a downward raycast onto terrain) and be overridable in global settings. Returning from Bilewater arrives at that same object (it must also be a valid entry gate, created in an `On.GameManager.EnterHero` hook before orig, as Satchel does).
- No benches/respawn points inside custom scenes (respawn path is not patched). Bench objects in the pack become a "spring" that heals to full and clears maggots, without setting the respawn point.
- Hazards: spikes → hazardType 2 (hazard respawn). Never hazardType 4.
- **Maggot water** (replaces Silksong's silk drain): entering sets `Maggoted=true`; while maggoted: SOUL gain is blocked (`ModHooks.SoulGainHook` returns 0), `-11 SOUL` on first entry and every 1.5 s inside (TakeMP); a small green tint on the hero sprite is optional. Cleared by: 3 s in clean `water`, resting at a spring, leaving Bilewater, death. Show nothing if pack has no maggot colliders.
- Area title "Bilewater" via Area Title Control FSM (Titles sheet keys `BILEWATER_MAIN` etc.) on first entry per save. Music: pack `music["area"]` WAV looped via MusicCue; boss music `music["boss"]` triggered by the boss agent via a public API `Bilewater.World.Music.PlayBoss()` / `PlayArea()` (core implements).
- Missing/invalid pack: log a clear error, do NOT add the Waterways entrance, show nothing broken. Plus an in-game menu/console message is optional.
- Global settings (`IGlobalSettings<GlobalSettings>`): PackPath, EntryScene, EntryGate, WaterwaysScene, WaterwaysDoorX/Y (NaN = auto), EnemyHpScale (default 1.0), BossHpScale (1.0), DebugLog.
- Local save (`ILocalSettings<SaveData>`, reset in `On.GameManager.LoadGame` prefix + NewGameHook): visitedTitle, killedEnemies (HashSet of `scene|persistId`; respawn on bench rest like HK? → keep simple: enemies respawn when the room is re-entered, EXCEPT boss/gauntlet), gauntletDone, groalDefeated, rewardTaken.
- Public core API other agents use:
  - `Bilewater.World.Music.PlayArea()`, `Bilewater.World.Music.PlayBoss()`, `Bilewater.World.Music.Stop()`
  - `Bilewater.World.Ui.ShowBossTitle(string main, string sub)` (small right-side title), `Bilewater.World.Ui.ShowAreaTitle()`
  - `Bilewater.Core.BilewaterMod.LS` (SaveData, static accessor), `Bilewater.Core.BilewaterMod.GS` (GlobalSettings)
  - `Bilewater.World.CameraLocks.Lock(Rect cameraCentreBounds)` / `Unlock()` for arenas
  - `Bilewater.World.RoomBuilder.Current` (the built room: `LevelData Level`, `string HkScene`, `List<EnemyBase> Enemies`, `Transform Root`)
  - `Bilewater.World.Arena.SealExits(bool sealed)` (puts/removes solid boxes in front of all gates of the current room)

## Enemies (enemies agent) — all derive from `Bilewater.Actors.EnemyBase`
- No HealthManager. EnemyBase implements `IHitResponder` (HitTaker → Hit). Layer 11. Contact damage via DamageHero on root.
- HP from bilewater.md (Silksong values 1:1, times `EnemyBase.HpScale`). Damage: contact 1 mask; attacks 1 mask (2 for heavy ones only if research says so).
- Clip names: unknown until extraction → always call `Anim.Play("Walk","Run","Move")` style candidate lists, and design AI so it still works with the placeholder actor (one "Idle" clip).
- Required types (Silksong internal names from bilewater.md §3): `Swamp Muckman` (Stilkin), `Swamp Muckman Tall` (Stilkin Trapper), `Swamp Mosquito` (Swamp Squit), `Swamp Goomba` (Miremite), `Bloat Roach` (Bloatroach), `Dustroach Pollywog` (Slubberlug), `Swamp Drifter` (Mothleaf Lagnia), `Muckroach` if present in research. Register extra aliases for every plausible internal name variant found in research.
- AI = small state machines in `Update`/coroutines, faithful to the researched behaviour (telegraph → attack → recover), with deterministic timings from research. Respect `Recoiling` (don't override velocity while recoiling) and `HeroActive`.

## Boss (boss agent)
- `Swamp Shaman` = Groal the Great, `Shadow_18`. Full moveset per bilewater.md §4 (spit, suck/swallow with struggle, dive variants, P2 soul roar + fireball volleys, stagger after N hits → sinks, death sequence). HP 650 × `BossHpScale`, phase 2 at 60 %.
- Gauntlet: the 5 waves (enemies with `wave` 0..4 in the level, or the researched composition if the pack has none) before the boss, exits sealed (`Arena.SealExits(true)`), camera locked, boss music, boss title "Groal" / "the Great". After victory: unseal, save `groalDefeated`, reward = **+1 charm notch** (`PlayerData.charmSlots++` once, with a message) — replaces Seeker's Soul.
- Swallow attack must never soft-lock: always release the hero (RegainControl, re-enable) on boss death, hero death, scene change, or exceptions (try/finally + OnDisable).
