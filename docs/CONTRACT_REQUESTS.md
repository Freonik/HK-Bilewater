
## From the enemies agent (mod/src/Enemies)
1. **RoomBuilder.Current.Level must be readable while/just after enemies spawn.** `Bilewater.Enemies.RoomQuery` reads
   `Bilewater.World.RoomBuilder.Current` (static property or field) and its `Level` (property or field, `LevelData`) **by
   reflection** (so the enemies folder compiles alone). Please keep exactly those names (SPEC "Public core API"), and set
   `Current` before spawning the room's enemies (or at least before the next frame). Used for water areas (roles `maggot` and
   `water`: drowning Squits/Miremites, Stilkin hiding underwater, Slubberlug pools) and by the Pollywog spawner proxy.
   Alternative/extra: call `Bilewater.Enemies.RoomQuery.SetLevel(level)` after building a room (and `SetLevel(null)` on exit).
   Without either, enemies work but never drown and Slubberlugs use their spawn point as the "surface".
2. **Respawned enemies are not in `RoomBuilder.Current.Enemies`.** Stilkin (3 s, 50 %) and Swamp Squit (5 s, hero > 8 u away)
   respawn within a visit via `Bilewater.Enemies.Respawner` → `EnemyRegistry.Spawn(spawn)` (same EnemySpawn object, same
   PersistId). Only for `Wave < 0`. If the core needs to track them, hook `EnemyRegistry.Spawn` or ask for a callback.
3. **`EnemyRegistry.Spawn` may return a live but inert enemy** for `Dustroach Pollywog Spawner` (`PollywogSpawnerProxy`:
   invisible, `Body.simulated = false`, never dies). It spawns 3 `Dustroach Pollywog` itself only if the room lists none.
   Do not count it for "room cleared" logic (it never raises `Died`); it is never a gauntlet wave enemy in Silksong.
4. Nothing needed in Actors/*.cs. (Note for the lead: `ActorLibrary` caches placeholders by actor name, so the first caller's
   placeholder size/colour wins; enemies use unique actor names for that reason.)

## From the boss agent (mod/src/Boss)
No change to `Actors/*.cs` or `PackModel.cs` is required. Assumptions about the core APIs (please keep them true):
1. `Bilewater.World.RoomBuilder.RoomBuilt` fires once per built room, after `Current` is set (boss code reads
   `Current.Level`, `.Root`, `.Enemies` inside the handler). The core must NOT spawn `LevelData.Boss` nor enemies with
   `wave >= 0` (it does not today): `GroalBattle` spawns both. If the core ever spawns the boss through the registry,
   the battle claims that instance (it looks in `Current.Enemies` and `FindObjectsOfType<Groal>()`).
2. `CameraLocks.Lock(Rect)` gets camera-CENTRE bounds that may have zero width (`xMin == xMax`, the arena is narrower
   than the camera). While locked it should win over any `CameraLockArea` the room builder made from `camera` colliders
   in Shadow_18. `Unlock()` and `Arena.SealExits(false)` must be idempotent and safe to call while the scene is being
   unloaded (`GroalBattle.OnDestroy` calls them; all calls are wrapped in try/catch on the boss side).
3. `Music.Stop()` cuts the music (fake "battle over"), `Music.PlayBoss()` is called twice per first fight (gauntlet start,
   then Groal's "Fight Start" after the fake end); it should restart or keep the boss track, either is fine.
4. `BilewaterMod.LS` may be null before a save is loaded (handled); `LS.gauntletDone/groalDefeated/rewardTaken` are
   written by the boss code only.
5. For the enemies agent: gauntlet and summon spawns use `EnemySpawn.Wave >= 0` (waves 0..4, Groal's summon crew 5) so
   `BwEnemy.Battle` is true (water-exit / fly-in entrances, no respawn). Default (no pack waves) ground spawns are on the
   pool surface `y = water + 0.2`, Squits at Groal's hover height. Every wave enemy must eventually raise `Died`
   (a 90 s per-wave timeout kills the rest as a soft-lock guard).

## From the menu agent (Core/ModMenu*.cs) — for the owner of World/MapView.cs
New global setting `GlobalSettings.MapWithoutMapItem` (bool, default `true`, toggled live by Options > Mods > Bilewater
> "Map without map item"). Please honour it in `MapView.PollFallback()` (the only path that opens the map without the
map item; the vanilla `hasMap` flow is unaffected). Exact change, right after the existing `hasMap` test:
```csharp
                if (pd.GetBool("hasMap")) return; // vanilla flow (Map Control) handles it
                if (!BilewaterMod.GS.MapWithoutMapItem) return; // option "Map without map item" off: behave like vanilla
```
(`BilewaterMod.GS` is never null; `using Bilewater.Core;` is already there.) Read it at press time, not cached, so the
option applies live. Until this lands the option has no effect (the map always opens without the item = the default).

## From the menu agent — for the owner of World/DebugTools.cs
`GlobalSettings.DebugTools` is toggled live from the options page (and saved immediately). Please read
`BilewaterMod.GS.DebugTools` each time it matters (e.g. per frame / per key press), not once in `Register()`, so turning it
on/off in the menu takes effect without restarting the game.

## From the VISUALS+SFX agent (draw order, sliced/tiled sprites, camera-following sprites, enemy sound effects)
Details and rules: `docs/SFX.md`. Without 1 and 2 the new code is inert (nothing breaks).
1. **`extractor/bwx/builder.py`, `LevelBuilder.build`**: right after `shift_level(colliders, gates, enemies, boss, sprites, ox, oy)`
   (sprites already shifted, before the traps hook), add:
   ```python
        try:
            from . import sprites as _sprites
            _sprites.enrich_level(self, level, ox, oy)   # hkOrder, drawMode/size/border, parallax* (optional fields)
        except Exception as e:  # never lose a room because of an optional feature
            self.stats["visuals_error"] = repr(e)
   ```
2. **`mod/src/Core/BilewaterMod.cs`, `Initialize`** (next to `TrapSystem.Register()`):
   `try { Bilewater.World.Visuals.Install(); } catch (Exception e) { BwLog.Error("Visuals.Install", e); }`
3. **`extractor/bwx/pack.py`** (validator contract, else every sprite/actor gets an "unknown field" warning once 1 is in):
   add a type code `"floats?"` (`value is None or (isinstance(value, list) and all(type_ok(v, "float") for v in value))`)
   and the optional fields `SPRITE["hkOrder"] = ("int", False)`, `SPRITE["drawMode"] = ("str?", False)`,
   `SPRITE["size"] = SPRITE["border"] = SPRITE["parallax"] = SPRITE["parallaxAnchor"] = SPRITE["parallaxRange"] = ("floats?", False)`,
   `ACTOR["sounds"] = ("strdict", False)`. (`test_bwx_pack` only checks `PackModel.cs`; the new fields live in
   `mod/src/Pack/PackModel.Visuals.cs`, so extend that check to `PackModel*.cs` if it should cover them.)
4. **`extractor/bw_extract.py`** (optional): `export_actor(..., self.actors_done, sounds=not self.a.no_audio)` so
   `--no-audio` also skips the actor sound effects (default today: exported).
5. **Keep in `RoomBuilder.BuildSprites`** (no change needed): one child per *loaded* `SpriteData` under `Root/"Sprites"`, in
   list order, named `s.Png`; `Visuals.Apply` rebuilds the SpriteData↔GameObject mapping from that (greedy name match).
   If this ever changes, have RoomBuilder call `Bilewater.World.Visuals.Apply(lvl, root.transform)` with its own mapping.
6. **Sound integration** (enemy/boss/EnemyBase owners): the one-line `Sfx.Play` calls listed in `docs/SFX.md` §1 —
   the two generic lines in `EnemyBase.Hit`/`Kill` cover hit/death for every enemy and Groal.
7. **Docs**: `extractor/README.md` "Known risks 10" can drop "sliced/tiled sprites are stretched" and "parallax is not
   exported" once 1 is in; SPEC "Sprites ... sortingOrder = order" is superseded by `hkOrder` (docs/SFX.md §2).

## From the PHANTOM agent (mod/src/Boss/Phantom*.cs, docs/PHANTOM.md)
Nothing breaks without these; each has a working fallback today.
1. **`mod/src/Core/SaveData.cs`** (core): add exactly
   ```csharp
        /// <summary>Phantom (Organ_01) beaten: the Exhaust Organ stays open, no Phantom.</summary>
        public bool phantomDefeated;
        /// <summary>Phantom reward (+1 Pale Ore) given once.</summary>
        public bool phantomRewardTaken;
   ```
   `Boss/PhantomSave.cs` reads/writes these by reflection as soon as they exist. Until then (and also afterwards, so
   saves migrate) it stores the markers `"Organ_01|Boss Scene/Phantom"` and `"Organ_01|Boss Scene/Phantom|reward"` in
   `SaveData.killedEnemies` - please never clear that set except for a new save (no code does today).
   Background: `PlayerData.SetBool/GetBool` with an unknown name do not throw or log (API `SetBoolInternal` ->
   `ReflectionHelper.SetFieldSafe` returns silently; `GetBoolInternal` -> `?? false`), the value is simply dropped, and
   `Set/GetPlayerBoolHook` only intercept. The PlayerData names `bilewaterDefeatedPhantom` / `bilewaterPhantomReward`
   are served through those hooks on top of the ILocalSettings storage.
2. **`mod/src/World/Music.cs`** (core, optional): a public `Music.Play(string packMusicKey)` (falls back to `PlayBoss`).
   `Boss/PhantomMusic` builds its own MusicCue for the pack key `"phantom"` today (same code as `CueForFile`).
3. **Extractor** (optional): export `Organ_01`'s music as the manifest key `"phantom"` (Silksong cue `Phantom`,
   audiocuesdynamic_assets_areaorgan.bundle), and the actor `Phantom` with its tk2d clips (names used by the code are in
   docs/PHANTOM.md "Clips"). `Organ Phantom` may be exported as an actor too (an inert proxy is registered for it);
   if it is exported as a plain scene sprite instead, it stays visible during the fight (harmless).
4. **RoomBuilder** (no change): keep NOT spawning `LevelData.Boss`. If `Phantom` ever comes through the registry as a
   normal enemy, `PhantomBattle` claims that instance (looks in `Room.Enemies` and `FindObjectsOfType<Phantom>()`).
