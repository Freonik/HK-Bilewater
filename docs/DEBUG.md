# Bilewater debug tools (mod/src/World/DebugTools.cs, mod/src/World/Debug/*.cs)

In-game tools for testing a real Silksong pack: see the geometry, gates and enemies of a room, jump between rooms,
and write one text file that holds everything we need to diagnose a problem.

## Turning them on

Set `"DebugTools": true` in `Bilewater.GlobalSettings.json` (next to `ModLog.txt`, Windows:
`%USERPROFILE%\AppData\LocalLow\Team Cherry\Hollow Knight\`), or turn the option on in the mod's options page.
The value is read every frame, so switching it on or off takes effect at once. A short message lists the keys when
the tools become active.

When `DebugTools` is false, only one `Update` that reads the flag runs. The host behaviour (keys and `OnGUI`) is
disabled, and no camera callback, `ModHooks` handler or cursor hook is subscribed. Switching the flag off also hides
the overlay, closes the warp menu and ends invincibility.

The tools are only installed when the pack loaded correctly (`DebugTools.Register` is called from
`BilewaterMod.Initialize` after the pack check). With a missing or broken pack, send `ModLog.txt` instead.

## Keys

| Key | Action |
|---|---|
| **F6** | Overlay on/off |
| **Shift+F6** | Cycle the overlay drawing mode (use it if the lines do not sit on the world, see below) |
| **F7** | Warp menu open/close |
| PageUp / PageDown, Enter | Move the selection / warp (only while the warp menu is open; the mouse works too) |
| **F8** | Write the diagnostics report |
| **F9** | Hero invincibility on/off (only inside Bilewater rooms) |

The key codes are constants at the top of `DebugTools.cs`. HK's default keyboard bindings
(`InputHandler.MapDefaultKeyboardLayout`, checked in IL) are Z X C A S D F I Tab and the arrow keys. The fixed UI
bindings are Return (menu submit) and Escape (pause). HK uses no F keys. The Modding API console uses F10.

## F6 overlay

Drawn on top of the room (the HUD stays on top of it):

| Colour | What |
|---|---|
| white | terrain (solid, layer 8) |
| grey | terrain triggers (ignored by the builder) and colliders with role `other` |
| red | spikes (hazard type 2) |
| orange | damage (hazard type 1) |
| yellow-green | maggot water |
| cyan | clean water |
| magenta box | camera lock areas (bounding box, as built) |
| pale yellow box | room bounds `[0,width] x [0,height]` |
| teal box + cross | springs (former benches): heal zone 4 x 6 |
| blue box | internal gate trigger (door gates: the UP zone plus a diamond) |
| yellow box | the entry gate (leads back to the Waterways) |
| purple box with X | sealed gate (its target is outside the pack) |
| dark red box | gate trigger disabled (arena sealed) |
| pink box | arena seal wall |
| green cross + thin line | the hazard respawn marker of each gate |
| bright green diamond | the hero's current hazard respawn point (`PlayerData.hazardRespawnLocation`) |
| red-orange box | enemy body (white: invulnerable, grey: dead) |
| green box | the hero's collider |

Labels: every gate shows `object name [Kind/Position]` and `-> target scene / target gate` (sealed gates show the
pack target that was cut off). Every enemy shows its pack type, `HP x/y`, ` inv` when invulnerable, `wN` for
gauntlet waves, and `[placeholder art]` when the actor has no sprites in the pack.

The panel at the top left shows the scene, the gate the hero arrived at, the hero position in world and pack
coordinates, ground or air, whether the hero is maggoted, and the collider, gate, enemy and spring counts of the room.
Rooms are built with their root at the origin, so pack coordinates are equal to world coordinates. The panel shows
both so that an offset would be visible. In the Waterways scene the overlay shows the Bilewater door (its UP zone and
its floor point).

### How it is drawn, and why

GL lines in a `Camera.onPostRender` callback, only for `GameCameras.mainCamera`, using the camera's projection and
view matrices. The main camera is a perspective camera, and the lines are on the z = 0 plane, where the colliders are.
This approach was chosen over LineRenderers because nothing is added to the scene: no objects to clean up when the
scene changes, and nothing that `FindObjectsOfType`, the scene unload or collisions could touch.

- Static geometry (pack colliders by role, bounds, springs) is converted once per room into a `Seg[]` struct array.
- Gates, seals, respawn points, enemies and the hero are read live from the built objects using struct bounds.
- Per frame the drawing code allocates nothing. The enemy list is refreshed every 0.5 s with `FindObjectsOfType`,
  which allocates, so it does not run every frame. The refresh also picks up gauntlet and boss enemies spawned after
  the room was built.
- Label strings are built per room (gates), when an enemy's HP changes, and every 0.2 s for the panel.

**Fallback.** If a graphics API places the post-render lines wrongly (for example flipped, or offset from the world),
press **Shift+F6** to cycle the drawing mode. The other two modes draw in screen space from `OnGUI`
(`WorldToScreenPoint` per vertex), the second of them with Y flipped. Labels are always drawn in screen space.

## F7 warp

The menu lists every Bilewater room of the world plan and `EXIT: <WaterwaysScene> @ door_bilewater`. Each row shows
the gate the hero will arrive at:
- the entry room: the plan's entry gate;
- every other room, in order of preference: an internal left/right gate, an internal door, an internal top gate,
  any other side gate, door or top gate, a bottom gate.

A warp uses the same path as the mod's own door gates and the Waterways door: `Gates.EnterDoor` →
`GameManager.BeginSceneTransition(SceneLoadInfo { HeroLeaveDirection = door, AlwaysUnloadUnusedAssets = true })` →
SceneLoad, which `CustomSceneLoader` handles for `BW_` scenes. `GameManager.LoadScene` is never called. Warping to the
current room rebuilds it, which is a quick way to reset a room.

A warp is refused (the reason is shown on screen) unless all of these are true:
- The hero is in a Bilewater room, or in the Waterways scene after the door was placed this session. Without a known
  door position, a death after the warp could not move the shade next to the door.
- The loader is ready and the target room is registered.
- The game state is PLAYING, with no transition running and the game not paused.
- The hero is alive, not respawning from a hazard, and has control.

While the menu is open, the mouse cursor is shown through `ModHooks.CursorHook`. That hook is subscribed only while the
menu is open.

## F8 report

Writes `<persistentDataPath>/Bilewater_debug.txt` and shows the path on screen. The previous report is kept as
`Bilewater_debug.prev.txt`. If one section fails, the error is written into the file and the other sections are
still written. Sections:

1. Versions: mod, HK (`Constants.GAME_VERSION`, `Application.version`), Modding API (`ModHooks.ModVersion`), Unity,
   platform, screen size.
2. Settings: the whole `GlobalSettings` as JSON, plus the default pack path.
3. Pack: root folder, format, source and generator, manifest scenes, music keys (found or missing), and per room the
   size, sprite count, collider count per role, gate count, enemy count (and how many are in waves), boss and music.
   Also the pack errors and warnings.
4. Enemy types in the pack: how many of each, whether the type is registered (unregistered types are not spawned), and
   whether an `actors/<type>` folder exists.
5. World plan: the entry scene and gate, the plan problems, and every gate of every room (object name, kind, position,
   pack name, position and size, pack target, resolved target).
6. Loader and Waterways door: `CustomSceneLoader.Ready`, door settings (auto or from settings), the floor point found
   this session, the door object and the vanilla gates of the Waterways scene if it is loaded. How the door spot was
   found is in the `Bilewater door in ... [method]` log lines, which are copied into section 11.
7. Hero and game state: scene, entry gate, game state, hero position (world and pack), cState flags, health and SOUL,
   hazard respawn point, respawn and shade scenes, maggoted, invincibility, camera position.
8. Current room: collider counts per role (from the pack and as built), sprites built out of the total, springs,
   maggot and water regions, every gate with its built state (trigger or door on/off, arena seal, entry offset,
   respawn marker), the root objects of the scene, and every live enemy (type, class, HP, position, box, velocity,
   persistence id).
9. Save data: the Bilewater fields of the current save.
10. Loaded mods and their versions.
11. Recent log lines: the end of `ModLog.txt` (last 768 KB, read with `FileShare.ReadWrite`, as the API keeps the file
    open). It keeps the `[Bilewater]` lines that are warnings, errors or exceptions, plus key events (pack OK, room
    built, door placed, door used, warps), at most the last 120.

## F9 invincibility

Only inside a built Bilewater room. It switches off by itself when the hero leaves Bilewater (exit, death respawn,
quit to menu), and when `DebugTools` is switched off.

How it works (checked in the 1.5.78 IL): `HeroController.CanTakeDamage()` returns false while
`playerData.GetBool("isInvincible")` is true, and `TakeDamage` then skips all damage, including spikes (so there is no
hazard respawn either). `PlayerData.GetBool` is only `return ModHooks.GetPlayerBool(name, this)`. The tool therefore
answers `"isInvincible"` with true through `ModHooks.GetPlayerBoolHook`, subscribed only while invincibility is on,
and **never writes `PlayerData.isInvincible`**. Nothing reaches the save file. Not covered: Groal's swallow (a grab, not
damage) and the maggot SOUL drain.

## Robustness

- Every frame body (`Update`, `OnGUI`, the camera callback, the GetBool hook) is in try/catch. `DiagLog` logs each
  kind of error at most once every 10 s and counts the repeats.
- GL `Begin`/`End` and `PushMatrix`/`PopMatrix` are paired in `finally`.
- The line material uses `Hidden/Internal-Colored` (fallback `Sprites/Default`) and is marked `DontUnloadUnusedAsset`,
  because every Bilewater transition runs `UnloadUnusedAssets`. If neither shader exists, only the labels are drawn.
- The code is in namespace `Bilewater.World.Diag` (not `...Debug`), so that `Debug` inside `Bilewater.World` still
  means `UnityEngine.Debug` in other files.

## Not verified in game

The game could not be run here. Every API used was compiled against the 1.5.78 / API v77 DLLs, and the
damage/cursor/key facts were checked in IL. Things to watch:
- Whether the post-render GL lines line up on the target graphics API (Shift+F6 is the fallback).
- IMGUI text size: it is scaled to the screen height (14 px at 1080p).
- Warping while a gauntlet or boss fight runs leaves through the normal scene-change path. The boss code's
  scene-change clean-up has to handle that, just as it does for a death.
