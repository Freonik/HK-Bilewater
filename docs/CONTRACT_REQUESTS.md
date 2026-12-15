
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
