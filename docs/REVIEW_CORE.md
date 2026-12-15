# Core/World review (mod/src/Core/**, mod/src/World/**)

Scope: Core and World, plus how they use Pack and Actors. Enemies/ and Boss/ are not covered (separate review).
Everything was checked against the real 1.5.78 DLLs (`/home/claude/refs`) with `tools/Inspect.exe` (IL), the decompiled
sources in `ext/windplusflower_hk-api-skill/hkapi`, the API v77 source (`ext/hkapi-v77`) and Architect-HK.
The game could not be run, so nothing here was tested in game.

Checks after the fixes:
- `tools/hkcsc.sh /tmp/bw/review_core.dll $(find mod/src -name '*.cs')`: 0 errors, 0 warnings.
- `tests/core/run.sh`: all checks pass (5 new checks for `GateNames.ArrivalOffsetY`).
- New `tests/il/run.sh`: applies the real `PatchBeginRoutine` to `SceneLoad.<BeginRoutine>d__35::MoveNext` with MonoMod
  and fails if either inserted check is missing or sits inside a try/catch region. It reports `IL PATCH OK`.

Severity: **High** = likely crash, freeze, soft lock or broken mod. **Medium** = can happen in normal play under some
conditions. **Low** = an edge case, cosmetic, or save hygiene.

## Fixed

### 1. High: the IL patch put the activation check inside a catch block
*Evidence.* In `MoveNext`, the `WillActivate` try/catch has `HandlerEnd = IL_0175`. The second patch site is that same
instruction. `ILCursor.MoveAfterLabels()` + `Emit` moves the two `leave.s` targets (IL_0162, IL_0173) onto the new
`call IsLoadingCustom`, but it does **not** update exception-handler bounds. A dump of the patched body (now
`tests/il`) showed `call IsLoadingCustom; brtrue` at #131-132 and `[H_END]` still on #133. So the check was inside the
catch handler. The try then did a `leave` into its own handler and a `brtrue` jumped out of a handler. Both are invalid
IL. Depending on the JIT, the result is an `InvalidProgramException` when the hook is built (Install catches it, so
`Ready = false` and Bilewater is disabled) or undefined behaviour during every scene load. Architect-HK has the same
pattern and works, so Mono is probably lenient here, but we should not depend on that.
*Fix.* `CustomSceneLoader.FixHandlerBounds`: any `HandlerEnd`/`TryEnd` that pointed at the original instruction now
points at the emitted `call`, which matches the original layout. Patch 1 also checks that the instruction 4 before
`LoadSceneAsync` is `ldarg.0` and throws otherwise, so an IL mismatch disables the mod cleanly. Verified by `tests/il`.

### 2. Medium: `loadingCustom` could stay `true` and freeze the next vanilla load
*Evidence.* The flag was set only for custom loads and cleared in the wrapper's `finally` or in ActivationComplete.
Unity never calls `Dispose` on a stopped coroutine (StopAllCoroutines, runner destroyed), so the `finally` is not
guaranteed to run. A stale `true` makes the patched IL skip `LoadSceneAsync` for a **vanilla** scene, and the game then
waits forever.
*Fix.* `OnBeginRoutine` sets `loadingCustom = custom` at the start of **every** SceneLoad.

### 3. Medium: the return to Waterways could soft lock if the door spot is not found again
*Evidence.* `GameManager.EnterHero(true)` (decompiled lines 1650-1700) looks for the gate named `entryGateName` among
the roots. If none is found it only logs "Searching in next scene for TransitionGate failed." and returns. The hero is
never placed and the fade never ends. `WaterwaysEntrance.TryCreate` returned without creating the door whenever
`FindFloorPoint` failed. The search depends on physics queries in a live scene, and things like broken walls or
platforms change what it finds.
*Fix.* If the search fails but a spot was found earlier this session (`KnownFloorPoint`, always set when the hero went
in through the door), the door is created there.

### 4. Medium: textures of every Bilewater room stayed in memory
*Evidence.* `GameManager.IsUnloadAssetsRequired` (IL) returns false when `WorldInfo.GetSceneInfo` does not know a
scene, and it does not know any `BW_` scene. So `Resources.UnloadUnusedAssets` never ran on Bilewater transitions.
`SpriteLoader`'s static cache also kept every room PNG reachable. Runtime `Texture2D`s are native objects that GC does
not free, so VRAM and RAM grew with each room visited (thousands of large sprites).
*Fix.* `RoomBuilder.Build` clears the `SpriteLoader` cache before building. Room art is per level folder and is not
shared; actor sprites stay alive in `ActorLibrary`'s own cache. `WorldEvents` also clears it when leaving Bilewater.
Every Bilewater gate sets `TransitionPoint.alwaysUnloadUnusedAssets = true` (private field, set by reflection), and
door transitions set `SceneLoadInfo.AlwaysUnloadUnusedAssets = true`. Memory now holds about two rooms at most. The
cost is one `UnloadUnusedAssets` per Bilewater transition, which runs during the black screen.

### 5. Medium: tall top/bottom gates could bounce the hero between rooms
*Evidence.* `HeroController.<EnterScene>d__469` (IL): for a top gate the hero is placed at `gate + entryOffset`, falls,
and `FinishedEnteringScene` sets PLAYING after 0.33 s (IL_0318-IL_034d). For a bottom gate it is placed at
`gate.y + offset.y + 3` and pushed up (IL_03a3-IL_0598). `TransitionPoint.OnTriggerStay2D` re-fires `OnTriggerEnter2D`
as soon as the state is PLAYING. If a pack trigger is tall enough to still contain the hero at that point, the hero is
sent straight back. `entryOffset.y` was always 0. The side gates already had an X offset for the same reason.
*Fix.* New `GateNames.ArrivalOffsetY` (unit-tested). Top gates use `-(H/2 - 1)` and bottom gates `+(H/2 - 2)`, both
clamped at 0, so gates up to about 2-4 units tall behave as before.

### 6. Low: Waterways door accepted UP while attacking, dashing, recoiling or focusing
*Evidence.* The hand-written check missed `attacking`, `dashing`, `backDashing`, `recoiling`, `hazardRespawning`,
`hero_state` and `gm.isPaused`, which `HeroController.CanInteract()` (IL) covers. Starting a transition in the middle of
an attack or a focus can leave the hero's FSMs half-way.
*Fix.* `DoorInteract` uses `hero.CanInteract()` and also refuses while `dead` or `focusing`.

### 7. Low: `BW_*` names were written into the save
*Evidence.* `SceneManager.AddSceneMapped` (decompiled line 136) adds `gm.GetSceneNameString()` to
`pd.scenesVisited` unless `manualMapTrigger` is set. Every room visited became a permanent `BW_*` entry, which is still
in the save after the mod or pack is removed.
*Fix.* The custom `_SceneManager` gets `manualMapTrigger = true`.

### 8. Low: a bench respawn set inside Bilewater could half-apply
*Evidence.* `PlayerData.SetBenchRespawn` (IL) sets `respawnMarkerName` and `respawnType` before `respawnScene`, all
through the hooked `SetString`/`SetInt`. Only `respawnScene` was refused. That left the old vanilla scene paired with a
marker name that does not exist there, so the hero would respawn at no marker.
*Fix.* `respawnMarkerName` (SetPlayerStringHook) and `respawnType` (new SetPlayerIntHook) are also kept unchanged
while in Bilewater.

### 9. Low: an invalid `WaterwaysScene` setting froze the exit
*Evidence.* The Entry gate loads `GS.WaterwaysScene` with the vanilla loader. If the name is unknown,
`LoadSceneAsync` returns null and `BeginRoutine` dies, so the transition never ends. If the setting is a `BW_` name,
`Guard` sends `GameManager.LoadScene` back into a custom scene.
*Fix.* `EnsurePack` checks the setting with `Application.CanStreamedLevelBeLoaded` and rejects `BW_` names. On failure
it falls back to `Waterways_01` (and clears the door coordinates) before the world plan is built.

### 10. Low: `shadeRedirected` carried over between save files
*Fix.* It is reset on Menu_Title / Quit_To_Menu, together with `lastEnteredScene`.

## Checked and correct (no change)
- IL patch 1 (IL_00a3 to IL_00ec) and patch 2 (IL_0175 to IL_018d) match the 1.5.78 IL exactly. `loadOperation` is not
  used after IL_0188. For custom loads the skipped `yield return loadOperation` yields the previous `<>2__current`
  (null, or the finished FinishPendingOperations Coroutine), which is harmless.
- Handler order: GameManager subscribes ActivationComplete in `BeginSceneTransitionRoutine` before `sceneLoad.Begin()`,
  so its `UnloadScene(last)` + `RefreshTilemapInfo` run before our `Build`. The early `RefreshTilemapInfo` is skipped
  by our hook. `SetActiveScene` comes before any room object is created. The old scene is untagged and deactivated
  before `UnloadSceneAsync`, so `SetupSceneRefs` (FindGameObjectWithTag) finds only the new `_SceneManager`. `_boss`
  sub-scenes are covered.
- Gate names follow `GetGatePosition` exactly (IL: top, right, left, bot, door, isADoor). Gates are root objects, as
  `EnterHero(true)` needs. Every gate has a `respawnMarker`, created after the terrain, so `HazardRespawnMarker.Awake`'s
  ground raycast hits. Sealed gates have no collider.
- Door BeginSceneTransition arguments match `TransitionPoint.OnTriggerEnter2D`'s SceneLoadInfo. `LeaveScene(door)`
  does not set `transition_vel` (IL), so resetting it is correct.
- Death, respawn and shade: respawn always uses `respawnScene` (vanilla). Shade and dream-gate guards go through
  `PlayerData.Set*` and then the ModHooks (API source: `Patches/PlayerData.cs`; `SetStringSwappedArgs` calls `SetString`).
  `OnLoadGame` resets `LS` before the API's synchronous `OnLoadLocalSettings` (API `Patches/GameManager.cs:347`).
- Quit to menu: single-mode load of Quit_To_Menu unloads the room. `activeSceneChanged` clears `RoomBuilder.Current`,
  the camera lock and maggots. Continue uses `respawnScene`.
- MusicCue: `MusicChannelInfo` is a class (SetField on it is not lost). `ResolveAlternatives` and `GetChannelInfo` are
  null-safe. `BeginApplyMusicCue` skips channels whose `IsEnabled` (clip != null) is false.
- AreaTitle: same calls as `AreaTitleController` (decompiled lines 172-201). The FSM's "Other" state reads
  `<event>_MAIN/_SUB/_SUPER` from the "Titles" sheet.
- CameraLockArea: fields are set while the object is inactive. `box2d` is found in Awake.
  `orig_Start` waits for the tilemap of the same scene, which is our TileMap. The arena lock (no collider, maxPriority)
  works with `LockToArea`/`ReleaseLock` (decompiled CameraController 224-327).
- Every hook body catches its own exceptions and calls `orig` where it should. When the pack is missing, no World
  hook is installed and every entry point checks `PackOk`/`Ready`.

## Not fixed / remaining risks
- **TileMap donor rebuild** (Low, cannot verify offline): `tk2dTileMap.Awake` (IL) still calls `Build()` on players
  when the sprite collection's `buildKey` differs from `spriteCollectionKey` or `needMaterialInstance` is set, even with
  the dummy `renderData`. That would rebuild Tutorial_01's tiles and colliders inside the room. It does not happen in
  vanilla Tutorial_01 (same values), and Satchel uses the same trick. Architect-HK also clears every tile of the donor;
  doing that is a cheap extra safeguard if it ever shows up.
- **`PlayMakerFSM.BroadcastEvent("LEVEL LOADED")`** reaches every FSM, not only those with `HandleLevelLoaded`
  (`Fsm.OnSceneLoaded` IL). It matches Architect-HK. One known effect: the Area Title FSM's global LEVEL LOADED goes to
  Destroy, which hides a title still on screen.
- **Shade map pin**: `GameMap.PositionCompass` does not find `BW_*` in the Waterways map ("Couldn't find current
  scene object!"), so the shade pin's map position may be wrong. The shade itself is moved next to the door. Cosmetic.
- **Arrival offsets are heuristics**: `SPEED_TO_ENTER_SCENE_DOWN/UP` and `TIME_TO_ENTER_SCENE_BOT` are prefab values.
  Check in game that tall top/bottom gates do not bounce, and that a bottom-gate hero does not start inside terrain.
- **Door transition is not animated**: the vanilla door FSM plays an enter animation and relinquishes control first.
  We only call `BeginSceneTransition`. Functionally fine.
- **Extra load time**: each Bilewater transition now runs `UnloadUnusedAssets`, about 0.2-0.5 s during the black
  screen.
- **WAV music** is decoded fully into managed float arrays (a 3-minute stereo track is about 64 MB, cached for the
  session). Large packs should use shorter or mono tracks.
- **Sorting with thousands of sprites**: one GameObject and one SpriteRenderer per entry, built in one frame in
  ActivationComplete (black screen). The cost is load time, not frame time. No batching or atlasing.
- **Collider layers**: gates and camera areas use layer 0 (Default), like Architect-HK. This assumes the Player (9) /
  Default collision in HK's physics matrix, which could not be checked offline.
