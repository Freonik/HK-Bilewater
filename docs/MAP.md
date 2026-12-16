# Bilewater map (mod/src/World/MapLayout.cs, MapArt.cs, MapView.cs)

In a Bilewater room (`GameManager.sceneName` = the built `BW_*` room) the quick map shows our own Bilewater map.
Everywhere else the vanilla map is untouched. The game could not be run here: everything below was checked against
the 1.5.78 DLLs (`tools/Inspect.exe`, IL), the decompiled sources and the PlayMaker FSM exports of
`windplusflower/hk-api-skill` (`fsm-export/Data/Knight_Pickup.unity/Knight__Map_Control__fsm_890.md`,
`fsm-export/Ungrouped/Menu_Title.unity/Quick_Map__Quick_Map__fsm_9146.md`, `.../World_Map__UI_Control__fsm_8915.md`,
`.../Inventory__Inventory_Control__fsm_8983.md`, `.../Hero_Death__Hero_Death_Anim__fsm_1073.md`).

## 1. How vanilla opens the quick map (1.5.78)

- Input: `InputHandler.Instance.inputActions.quickMap` (`HeroActions.quickMap`, an InControl `PlayerAction`).
  An xref over every method body of Assembly-CSharp shows that, apart from the binding code in `InputHandler`, the only
  reader is the FSM action `HutongGames.PlayMaker.Actions.ListenForQuickMap.OnUpdate` (IL: does nothing while
  `gm.isPaused`, else sends wasPressed / wasReleased / isPressed / isNotPressed events). `HeroController` has no quick
  map input code; `HeroController.CanQuickMap()` (public, IL: not paused, not relinquished, hero_state != 7, not on
  conveyor/dashing/backdashing/attacking within recovery/recoiling/transitioning/hazard/recoilFrozen, onGround,
  CanInput) has no C# caller: it is called by the FSM.
- Knight FSM **"Map Control"** (start state Pause -> Init -> Reset Timer -> Inactive):
  - Inactive: ListenForQuickMap wasPressed -> "Button Down Check": `disablePause` -> cancel, **`hasMap` false -> cancel**,
    `atBench` -> cancel, CallMethodProper `HeroController.CanQuickMap` false -> cancel; release within the 0.1 s
    "Button Down Time" -> "Check Double" (a second press -> "Double!" = broadcast `OPEN INVENTORY MAP`).
  - Still held after 0.1 s -> "Button Still Down?" -> "Can QuickMap?" -> "Has Map?" -> **"Open Map"**: broadcast
    `MAP OPENED`, set `disablePause` = true, **SendEventByName `OPEN QUICK MAP` (BroadcastAll, delay 0)**,
    `STOP HERO EXIT`, SendMessage `RelinquishControl` / `StopAnimationControl`, animation "Map Open" -> "Map Idle"
    (walk left/right slowly while held).
  - Closing: BUTTON UP or INVENTORY OPENED -> "Close Map" (**SendEventToRegister `CLOSE QUICK MAP`**, "Map Away",
    then "Regain Control": `disablePause` = false, `RegainControl`, `StartAnimationControl`); LEFT GROUND -> "Quick
    Cancel" (**SendEventByName `CLOSE QUICK MAP`** to the HUD camera); global HERO DAMAGED / LEAVING SCENE / FSM CANCEL
    -> "Cancel All" (SendEventToRegister `CLOSE QUICK MAP`).
- HUD FSM **"Quick Map"** on `_GameCameras/HudCamera/Quick Map` (Idle -> on `OPEN QUICK MAP` -> Open: BG fade, HUD
  camera culling mask, wait 0.2 s -> Get Map Zone (`GameManager.GetCurrentMapZone`) -> In Room? (`GameMap.GetDoorMapZone`)
  -> Check Area: sends the zone name as an event: `WATERWAYS`/`GODSEEKER_WASTE` -> "Waterways": `mapWaterways` false ->
  `NO MAP` message; else area name text + SendMessage `GameMap.QuickMapWaterways` + SetPosition. `CLOSE QUICK MAP` ->
  Check State -> Pin On/Off -> Close (SendMessage `GameMap.CloseQuickMap`, fades down).
- Persistent FSMs that use these events (all 600 FSMs of `_GameCameras`/HUD/inventory and of the Knight were searched):
  `OPEN QUICK MAP` and `CLOSE QUICK MAP` only appear in "Map Control" and "Quick Map"; `MAP OPENED` has no listener.
- Inventory map tab: Inventory Control "Open Map"/"Next Map" panes require `hasMap`; the "World Map" UI Control FSM
  calls `GameMap.WorldMap()` (SendMessage), which ends with `PositionCompass(false)`.
- `GameMap.PositionCompass` callers: the 14 `QuickMap<Area>()` methods and `WorldMap()` (posShade false),
  `PositionDreamGateMarker()` (sets the private `posGate`), and the Hero Death FSM "Hero Death Anim"
  (SendMessage `PositionCompass(true)` for the shade pin).

### What vanilla would do in a BW_ room (without the map feature)

Our `_SceneManager` copy has `mapZone = WATERWAYS` (CustomSceneLoader), so `GetCurrentMapZone()` returns "WATERWAYS".
- Quick map: the Waterways quick map with the title "Royal Waterways", or the "no map" message without `mapWaterways`.
- `PositionCompass` (IL): local area = `areaWaterways` (never null for that zone, so no NullReferenceException there);
  it looks for a child named `gm.sceneName` ("BW_...") and finds none. **It never clears `currentScene`**, so:
  - with a `currentScene` from an earlier opening, the compass is shown (charm 2 equipped) at that stale room and
    `GameMap.Update` moves it by the hero position scaled by the Bilewater room size: a wrong position, no crash;
  - with `currentScene` still null: log "Couldn't find current scene object!", and for the shade (posShade) the pin
    gets `shadeMapPos = (-10000, -10000)`. `GameMap.Update` only dereferences `currentScene` while
    `displayingCompass`, which is only set when `currentScene != null`: no NRE path was found.
  - `GameMap.SetupMap` is unaffected (only `scenesMapped`, which never receives BW names because
    `manualMapTrigger = true`).
So vanilla does not crash, but shows a wrong map and a stale compass. The hooks below remove both.

## 2. Interception (MapView.cs) - only inside the built BW_ room

| Hook | Inside Bilewater | Elsewhere |
|---|---|---|
| `On.HutongGames.PlayMaker.Actions.SendEventByName.OnEnter` | `OPEN QUICK MAP` sent by the FSM named "Map Control" (delay 0, not every frame): our map is shown; if that succeeds the event is swallowed and `Finish()` is called exactly like the original (IL); if anything fails, orig runs (vanilla map). `CLOSE QUICK MAP` (Quick Cancel): hide, then orig. | orig, after one string compare |
| `On.SendEventToRegister.OnEnter` | `CLOSE QUICK MAP`: hide, then orig | orig |
| `On.GameMap.PositionCompass` (only `!inRoom`) | posGate: nothing (the dream gate cannot be set in Bilewater); compass: hidden, `displayingCompass = false`; shade: pin on the `WaterwaysScene` piece of `areaWaterways` (same formula as vanilla's `!inRoom` branch), `pd.SetVector3("shadeMapPos")` (the `SetVector3SwappedArgs` used by vanilla is private) | orig |
| `ModHooks.AfterTakeDamageHook` | hide when damage > 0 (returns the damage unchanged) | unchanged |
| `RoomBuilder.RoomBuilt` | hide, pre-render this room's map art during the black screen | - |
| `WorldEvents` activeSceneChanged / BeforePlayerDead | hide | hide (no-op) |

Why this way: the Knight keeps its vanilla behaviour (takes out the map, walks slowly, control and `disablePause`
handled and always restored by its own FSM; we never call Relinquish/RegainControl), and the vanilla HUD quick map
never starts (no BG, no "Royal Waterways" title, no `QuickMapWaterways`/compass). No FSM is edited, no state names of
the HUD FSM are needed; the only FSM name used is "Map Control" (+ event names), from the export.

Per frame (`MapView.Update`) while open, the map is hidden when: not in the built BW room, `gm.isPaused`,
`gameState != PLAYING`, `IsInSceneTransition`, hero dead / hazard death / hazard respawning / transitioning /
recoiling, or `quickMap` no longer pressed.

**No map item** (`hasMap` false): Map Control cancels at "Button Down Check", nothing vanilla happens. Then our own
polling opens the map: on `quickMap.WasPressed` in a BW room, if not paused, `disablePause` false and
`HeroController.CanQuickMap()` true, after the same 0.1 s hold. The hero keeps control in this mode, so the map also
closes when the hero leaves the ground, attacks, dashes or loses control (inventory, cutscene).

Inventory map tab: **not replaced**. The world map pane is driven by the large "World Map / UI Control" FSM (zoom,
area selection, cursor); replacing it without running the game is not safe. In BW rooms it shows the vanilla world
map with the compass hidden (above). Possible follow-up: show our overlay from the inventory too.

## 3. Layout (MapLayout.cs, pure, tests/core)

BFS from the entry room (`WorldPlan.EntryHkScene`) over the gate graph, treated as undirected. For a gate `g` of room
A with position (from `GateNames.ObjectName`, the same names HK uses) Right/Left/Top/Bottom and its arrival gate `h`
in B (EntryPoint, else a gate of B leading back, else a synthetic point on B's opposite edge):
`B.origin = A.origin + g - h + gap * dir` (gap 2 units). Door gates: B to the right of A (or to the left when the
door belongs to the room being placed). Rooms already placed never move; a placement that disagrees by more than
1 unit is reported ("does not line up"). Overlaps: the new room is pushed in its placement direction past each room
it overlaps (at most N steps), reported. Components not connected to the entry are laid out on their own and put in
a row 8 units below the main map. Gates to scenes outside the pack (sealed or the Waterways exit) and gates to the
room itself are not edges. Everything is deterministic (pack order, gate order). Problems go to the debug log.

## 4. Rendering

- Art (MapArt.cs, pure, tests/core): per room, 2 px per unit, at most 768 px per side; dark translucent interior,
  terrain polygons filled + 2 px pale edges (edge colliders as lines), water blue and maggot water green tints,
  spikes/damage outlined dull red, pale room border. Generated once per pack and room, when the room is built (black
  screen) or on the first opening for rooms visited in earlier sessions; `Texture2D` RGBA32, no mipmaps, CPU copy
  dropped, `DontUnloadUnusedAsset` (Bilewater transitions run `UnloadUnusedAssets`); destroyed when the pack object
  changes.
- UI: one `Canvas` in `ScreenSpaceOverlay` mode (sortingOrder 30000) under a `DontDestroyOnLoad` object. An overlay
  canvas is drawn after all cameras, so it does not depend on HK's camera stack (`_GameCameras`, HUD camera culling
  masks) and needs no camera reference; IMGUI would also work but allocates in `OnGUI` every frame. No
  `GraphicRaycaster`/`CanvasScaler`: no input is taken, 1 canvas unit = 1 screen pixel and sizes are scaled from
  `Screen.height`. Title "Bilewater" (built-in Arial; if missing, no title). Visited rooms only
  (`SaveData.visitedRooms`, HK scene names, added on every room build); current room at full brightness with a pale
  frame, others dimmed; markers (only in visited rooms): Waterways exit, Groal arena (crossed when
  `groalDefeated`), springs; pulsing hero marker. Auto-fit of the visited rooms with margins, recomputed at each
  opening. While open, `Update` only moves/tints existing objects: no per-frame allocation.

## 5. Save compatibility

`SaveData.visitedRooms` (HashSet). Old saves without the field keep the initializer (Json.NET), `null` is repaired by
`SaveData.Repair()` in `OnLoadLocal`, and the helpers `MarkVisited` / `IsVisited` are null-safe. Tested.

## 6. Remaining risks (need an in-game test)

- FSM structure comes from the public export, assumed to match 1.5.78; if "Map Control" or its event names differ,
  our open hook never fires and the vanilla (Waterways) quick map appears, with the compass hidden (safe fallback).
- The map is drawn over the hero walking with the map (0.93 alpha background); intended.
- Layout of real Silksong rooms: gate positions of the extracted pack decide it; inconsistent loops are drawn apart.
- Texture memory: up to about 2.3 MB per visited room (typically far less).
- Built-in font name "Arial.ttf" (Unity 2020); if it is missing the title is not shown (logged).
