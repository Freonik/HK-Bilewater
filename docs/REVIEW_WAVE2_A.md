# Review wave 2, reviewer A (Core, map, visuals, traps, debug tools, Sfx)

Scope: `mod/src/Core/**` (ModMenu, ModMenuLogic, IMenuMod in BilewaterMod, Settings, SaveData, PackLoader, Log),
`World/MapView.cs`, `MapLayout.cs`, `MapArt.cs`, `Visuals.cs`, `TrapSystem.cs`, `World/Traps/**`, `World/Debug/**`,
`World/DebugTools.cs`, `Actors/Sfx.cs`. Enemies/, Boss/ and extractor/ belong to the other reviewers and were not edited.
The game could not be run. Claims were checked against `refs/*.dll` with `tools/Inspect.exe` (IL), the API v77 source
(`ext/hkapi-v77`) and the FSM exports.

Checks after the fixes:
- `tools/hkcsc.sh /tmp/bw/revA.dll $(find mod/src -name '*.cs')`: 0 errors, 0 warnings.
- `tests/core/run.sh`: ALL 283 CHECKS PASSED. `tests/il/run.sh`: IL PATCH OK.

Severity: **High** = crash, freeze, soft lock or save damage. **Medium** = visible misbehaviour in normal play.
**Low** = edge cases or bad pack data only.

## Fixed

### 1. Medium: trap art was never given an HK draw order, and same-PNG sprites could get the wrong data (BilewaterMod.cs, Visuals.cs)
*Evidence.* `RoomBuilder.Build` raises `RoomBuilt` and calls the handlers in subscription order. `Initialize` subscribed
`TrapSystem.Register()` before `Visuals.Install()`. `PlatformTrap.Init` and `SwingingSpikeBall.Init` re-parent the
sprites they claim out of `Root/Sprites` (`t.SetParent(transform/pivot, true)`). `Visuals.Apply` then pairs
`lvl.Sprites[i]` with the *i*-th remaining child of `Sprites`, matched by name only. As a result:
(a) the claimed sprites never got `ApplyOrders`. They kept the raw Silksong `sortingOrder` on the Default layer, so
crumbling platforms and spike balls were drawn in front of or behind the hero depending on pack values;
(b) with several traps using the same PNG (repeated `moss_crumble_plat`), the next sprite with that name took the
removed sprite's `SpriteData` (order, draw mode, parallax).
*Fix.* `Visuals.Install()` now runs first among all `RoomBuilt` subscribers (before the enemy, boss and trap
catalogs). `VisualsRoom.OnPreCullCamera` also skips parallax entries whose transform is no longer a child of
`Sprites`, because their `Home` is relative to `Sprites`: after a trap re-parents one, moving it would teleport the
trap's art.

### 2. Low/Medium: water regions under a trap path became solid walls (Traps/TrapBase.cs)
*Evidence.* `TrapClaim.Collect` put every unbuilt collider with `!Trigger && Role != CameraLock` into `UnbuiltSolids`.
That includes `water` and `maggot_water` (RoomBuilder only records them as regions). `PlatformTrap.Init` turns every
`UnbuiltSolid` into `Hazards.CreateTerrain`, which made an invisible solid block. The comment and docs/TRAPS.md say only
role `other` (FSM-driven terrain) is meant.
*Fix.* Only `Role == other` goes into `UnbuiltSolids`.

### 3. Low: NaN or Infinity values in pack sprites (Core/PackLoader.cs, Visuals.cs)
*Evidence.* The extractor is Python, and `json.dumps` writes `NaN`/`Infinity` literals by default, which Json.NET
accepts. `ValidateLevel` checked only X/Y/Z. A NaN `sx/sy/rot` gives the renderer an invalid AABB, and Unity logs an
error every frame. A NaN `ppu` or pivot breaks `Sprite.Create` (`ppu <= 0f` does not catch NaN). A NaN parallax factor
or anchor moves the sprite to NaN every frame.
*Fix.* PackLoader resets a non-finite `Sx/Sy` to 1, `Rot` to 0, `Ppu` to 64 (also when `<= 0`) and `PivotX/Y` to 0.5.
Visuals ignores a non-finite parallax factor or anchor.

### 4. Low: an infinite HP scale gave 1-HP enemies and bosses (Core/BilewaterMod.cs)
*Evidence.* `Sanitize` only rejected NaN and values `<= 0`. A hand-edited `1e39` parses as `+Infinity`, and
`RoundToInt(BaseHp * Infinity)` is `int.MinValue`, so `Max(1, ...)` gives 1 HP.
*Fix.* Both scales go through `ModMenuLogic.CleanScale`, which the menu already uses.

### 5. Low: NaN trap rotation (TrapSystem.cs)
`TrapSystem.Spawn` checked X/Y only. `Data.Rot` is the fallback of the `angle` parameter of the spike ball and the
stake shooter, and NaN placed the ball and the stakes at NaN. It is now reset to 0.

### 6. Low: one leaked Material per spike ball per visit (Traps/SwingingSpikeBall.cs)
`line.material = new Material(...)` was never destroyed. The material is now stored, assigned through
`sharedMaterial` (so no second instance is made) and destroyed in `OnDestroy`. The same pattern is in
`Boss/SpikeBallTrap.cs` (out of scope, reported to the Boss reviewer).

### 7. Low: Sfx mixer group lookup depended on enumeration order, and allocated on every Play (Actors/Sfx.cs)
`ActorsGroup()` took the first group whose name *starts with* "Actors", in the unspecified order of
`FindObjectsOfTypeAll`. It now prefers an exact "Actors" match (ItemChanger's lookup) and uses a prefix match only as a
fallback. `Variants()` built `key + "_"` for every file key on every `Play`. It now uses an allocation-free compare.

### 8. Low: NaN-safe `MapLayout.Clamp` (map markers) and doc fix in DebugTools.Register
`Clamp(NaN)` returned NaN, which would become a NaN `anchoredPosition`. It now returns `lo`. The DebugTools comment
wrongly said the tools are registered only with a valid pack. They are always registered, so that F8 works when the
pack is broken.

## Checked and correct (no change)
- **Options menu (IMenuMod).** `MenuUtils.AddModMenuContent` calls `Loader` through `SetOptionTo`, and IL shows that
  `SetOptionTo` only sets the index and calls `UpdateText`. So `Saver` runs only on a user change, and no file is
  written while the menu is built. Every `Saver`/`Loader` is wrapped, and `Loader` clamps into range (`SetOptionTo`
  would log an error otherwise). Single-value entries ("Pack", door "Auto") are harmless.
  `ToggleButtonInsideMenu = false` and `toggle` null are handled.
- **Reflection save.** `Modding.Mod::SaveGlobalSettings()` is `private` in the shipped DLL (`protected` in the source).
  `GetMethod(Instance|NonPublic|Public, Type.EmptyTypes)` on `typeof(Mod)` finds it. The method catches its own
  exceptions, and `SaveNow` catches the rest. NaN door values are written as `"NaN"` and read back, the same as on quit.
- **SendEventByName hook.** For every other event it does one null check and one string compare. The handled path
  matches the IL exactly (`delay < 0.001 && !everyFrame` -> `Finish()`, and the `bge.un` branch treats NaN delay as
  delayed). It is active only in the built BW room with the FSM named "Map Control". `CLOSE QUICK MAP` only hides the
  map when it is shown. `SendEventToRegister.OnEnter` (IL) is mirrored. `PositionCompass` with `posGate`: the caller
  `PositionDreamGateMarker` resets `posGate` itself (IL), so skipping orig cannot leave it stuck.
- **Invincibility.** `CanTakeDamage` reads `playerData.GetBool("isInvincible")` (IL), and `PlayerData.GetBool` is
  `ModHooks.GetPlayerBool` (IL). Nothing is written to PlayerData. The handler is subscribed only while on, re-checks
  the BW room on every call (cheap test on `On`/name first), and is removed when leaving BW, when the debug tools are
  turned off, or on quit to menu. `TakeDamage` with damage 0 is a no-op (IL_000e), so the traps' 0-damage idle
  `DamageHero` is harmless.
- **Camera callbacks.** `VisualsRoom` subscribes `Camera.onPreCull` in OnEnable and unsubscribes in OnDisable (which
  also runs on destroy at scene unload), so callbacks do not pile up. The debug overlay's `onPostRender` is a static
  method, unsubscribed before each re-subscribe.
- **DontDestroyOnLoad objects.** "Bilewater Map" (guarded by `installed`), "Bilewater Debug Tools" (guarded by
  `instance`) and "Bilewater Sfx" (guarded by `pool`/`poolGo`) are each created once.
- **Textures.** Map room art: at most 768x768, kept with `DontUnloadUnusedAsset`, destroyed if the pack ever changes.
  Room sprites and the sliced sprites from VisualsRoom are freed with the room and by `UnloadUnusedAssets`.
- **Per-frame work.** MapView, VisualsRoom, Tripwire, platforms, spike ball and stakes do not allocate per frame in
  steady state.
- **TrapClaim vs RoomBuilder naming.** Sprite GameObjects are named `s.Png`, and colliders are matched by their baked
  first/last points in world space through `TransformPoint`, which matches `Hazards.AddShape`.

## Remaining risks (not fixed)
- **Sfx:** the pooled sources are DontDestroyOnLoad and are not stopped on scene change, so a long sound keeps playing
  after a transition. Clips stay cached for the session. Each WAV is decoded synchronously on its first `Play`, which
  can cause a hitch in combat. The "Actors" mixer group name could not be checked offline; if it is missing, the
  fallback volume path is used.
- **PlatformTrap.Fail -> OnDisable -> Restore** turns the colliders back on without the `HeroOverlaps` check that
  `Cycle` uses. This only happens after an exception in the trap, but the hero could then be stuck inside the
  platform.
- **Disabling a trap does not stop its coroutines** (`enabled = false` leaves them running). After `Fail` a running
  crumble or swing cycle finishes.
- **Parallax on trap art:** sprites re-parented by a trap no longer follow the camera. This is intended (fix 1), but a
  pack with parallax trap art would look static.
- **Map memory:** room textures are kept for the whole session (up to about 2.3 MB per visited large room).
- **TrapSystem.Active** keeps references to destroyed traps after Bilewater is left, until the next room is built.
  `Fire` skips them, so this is harmless.
- **Debug tools ON:** IMGUI `OnGUI` runs every frame (allocations from Unity's layout pass) and the enemy list
  calls `FindObjectsOfType` every 0.5 s. This is acceptable for a debug feature that is off by default.
