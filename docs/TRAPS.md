# Traps

The traps agent owns these files:

- `extractor/bwx/traps.py`: extraction
- `mod/src/Pack/PackModel.Traps.cs`: pack data
- `mod/src/World/TrapSystem.cs` and `mod/src/World/Traps/*.cs`: runtime
- `tests/extractor/test_bwx_traps.py`: tests

Research source: `research/bilewater.md` §1.4 and §1.7 ([FSM] = hk-fsms pseudocode quoted there). Values marked
**TUNE** or **UNCERTAIN** are not in the research.

## Pack format: `level.json` → `"traps"` (optional list)

```json
{"type": "stake_shooter", "path": "Trap Hall/Swamp Stake Shooter Folder/Swamp Stake Shooter",
 "x": 55.5, "y": 26.6, "rot": 270.0,
 "params": {"slots": 3, "s0x": 54.6, "s0y": 26.6, "angle": 270, "appear": 0.65},
 "links": []}
```

- `x`, `y`, `rot` give the trap root in room coordinates. The extractor applies the same shift as everything else.
- `params` maps a string to a float. Every parameter is optional, and positions are in room coordinates.
- `links` only matters on tripwires. A link fires every trap whose `path` is the link, or starts with the link
  followed by `/`. This is how a wire fires a whole `Swamp Stake Shooter Folder`.
- The mod logs and skips unknown types. A trap that fails to spawn is logged and skipped too. Neither stops the
  rest of the room.

| type | Silksong object | params |
|---|---|---|
| `tripwire` | `Swamp Trap Wire` | `minX minY maxX maxY` (touch box), `delay` (0.1), `cameraMargin` (6), `linkFrom` (0 FSM ref / 1 same group / 2 nearest), `rearm` (s, 0 = once per visit) |
| `stake_shooter` | `Swamp Stake Shooter` | `slots`, `s{i}x s{i}y` (Stake L/M/R world points), `angle` (launch direction, deg), `angleFrom` (1 = from the slot row, 0 = local +X), `appear` (0.65), `spread` (2), `speed` (30), `damage` (1) |
| `spike_ball` | `stake_trap_swing(_repeater)` | `length`, `angle` (rest angle of the ball around the pivot), `radius`, `damage`, `antic` (1.3), `ramp` (2.75), `omega` (140), `sweep` (180), `guess` (1 = no ball collider found), `auto` (0 disables the proximity trigger) |
| `crumble_plat` | `moss_crumble_plat` | `minX minY maxX maxY` (solid box), `shake` (0.6), `fall` (0.5), `respawn` (4) |
| `fake_bench` | `Fake Bench Collapser` (Shadow_15) | `minX minY maxX maxY` (the floor), `benchX benchY` (`RestBench`) |
| `breakable_wall` | `Breakable*` component or a wall-like name (`Breakable Wall`, `plank_wall_cluster_swamp`, ...) owning a solid collider | `hits`, `guess` (1 = default hit count), `secret`, `persist`, `minX minY maxX maxY` (bounding box of the solids), `rangeMinX rangeMinY rangeMaxX rangeMaxY` (one-way: where the hero must stand), `releaseCamera` (1 by default) |

`breakable_wall` has three more trap fields, because `params` can only hold numbers (Newtonsoft would reject the
whole level.json):
- `solid`: a list of collider objects in the level-collider format (`shape` poly/edge, `points`, `trigger` false,
  `role` terrain). The level's own copies of these colliders get role `other`, so RoomBuilder never builds them.
- `sprite_paths`: the wall's own path, plus the art that `Breakable.wholeRenderer`/`wholeParts` point at outside it.
- `mask_paths`: the `Remasker`/`Unmasker`/`Masks` objects inside the wall. This is informational only.

When a trap is inside a battle wave, its `params` also gets `wave` (informational).

## Extraction (`bwx/traps.py`)

`LevelBuilder.build()` calls `extract_traps(builder, ox, oy)`.

Recognition:
- Traps are recognised by GameObject name. Only the outermost match of a type is kept, so a `stake_trap_swing`
  inside a `stake_trap_swing_repeater` counts once.
- Inactive, editor-only and enemy-owned objects are skipped. Objects inside a battle wave are kept.

Tripwire links, in order of preference:
1. Any PPtr inside the wire's `PlayMakerFSM` data that resolves to a shooter folder, a shooter or a spike ball.
2. Otherwise, the targets under the wire's parent, but only if that parent holds 2 or fewer wires.
3. Otherwise, the nearest target within 20 u.

Stake direction:
- `Stake L` → `Stake R`, turned by +90°, when both slots exist. The slots lie across the firing direction.
- Otherwise the shooter's local +X (**UNCERTAIN**).
- At runtime, the mod flips the direction when terrain is right in front of the middle slot and not behind it.

Spike ball geometry:
- The pivot is the trap root.
- The ball is the collider farthest from the pivot that has a `DamageHero`. A `Boss Damager` is ignored.
  `damageDealt` is read from that `DamageHero`.
- Without a ball collider, the ball is placed along local +X. The FSM rests at 359/181° and swings through 270°
  (straight down), which means the ball hangs on local +X.

Platforms and the fake bench:
- The box is the bounding box of the solid colliders under the trap.
- The builder exports those colliders as role `other` when an FSM drives them, and as `terrain` otherwise. The mod
  handles both cases.

Breakable walls (`find_breakable_walls`):
- The candidates are objects with a Silksong `Breakable`, `BreakableWithExternalDebris`, `BreakableHolder`,
  `BreakablePole(Simple)` or `BreakableObject` component (HK `BreakableWall` too, for test scenes). Objects with a
  wall-like name also count (`Breakable Wall`, `plank_wall*`, `secret wall`, `breakable floor`, ...), and so does a
  `*break*` name with a `PlayMakerFSM`. Helpers (`Can Break Trigger`, `breakable range`, debris, chunks) are never
  candidates.
- Each solid collider belongs to its innermost candidate. A candidate becomes a wall only when it owns at least one
  blocking collider: enabled, not a trigger, not used by a composite, active, not part of an enemy, and not on a
  falling body (a non-kinematic `Rigidbody2D`). The collider must also be on a terrain layer, or on layer 0 with a
  box or polygon shape (**UNCERTAIN**: Silksong's collision matrix is unknown). This means grass, rags, vines and
  sacks are never walls, because they have trigger colliders only.
- Hits are read from `Breakable.hitsToBreak` or `BreakableHolder.totalHits` (field names verified in the
  Silksong.GameLibs reference DLL). A value of 0 or less means 1 hit (**UNCERTAIN**). Next comes a PlayMakerFSM int
  variable named `Hits`, `Hits Left`, `Hit Count`, `HP` and so on. Otherwise the wall gets 3 hits (**TUNE**) and
  `guess` = 1. The result is clamped to 1..20.
- `secret` is set when the name matches `breakable wall`, `secret` or `plank wall`, or when a
  `Remasker`/`Unmasker`/`Masks` object is inside. `persist` is set for secret walls, and for walls whose
  `Breakable.persistent` is set and `ignorePersistence` is false.
- The range comes from `Breakable.breakableRange`, or from a child named `Can Break Trigger`/`breakable range`.
  It is the bounding box of that object's triggers, and is used only when it lies within 30 u of the wall.
- A "wall" larger than 20 u is scenery that happens to match. It is skipped and its colliders stay as they were.
- `--include-dynamic-terrain` exports no breakable walls: every wall stays static terrain.

`builder.stats["traps"]` reports `found`, `skipped_hidden`, `failed` and `exported`. It also reports `walls_found`,
`walls`, `walls_too_large` and `wall_colliders_taken` (terrain colliders switched to `other`). The report counter
`breakable_walls` shows up in the `--self-check` counters.

## Runtime (`TrapSystem`)

`TrapSystem.Register()` subscribes to `RoomBuilder.RoomBuilt`. Traps are spawned under `Room.Root/Traps`, so they
die with the scene. `TrapSystem.Active` lists the current room's traps. `TrapSystem.Fire(path, double)` sends TRAP
from other code.

**Taking over the pack's own objects (`TrapClaim`).** Pack sprites whose `path` lies under a trap are matched to
the objects RoomBuilder built: name = png, at the same position. Pack colliders are matched by their baked points.
What each trap does with them:
- Spike ball: the art is moved under the rotating pivot. Static hazard copies are removed.
- Platforms: the art and the solids are moved under the trap, so they can shake, fall and come back.
- Wire: the art is hidden when the wire snaps.
- Breakable wall: the solids come from the trap's `solid`. Without it, the claimed pack colliders are used. The art
  (sprites under the wall path and under `sprite_paths`) is moved under the trap.

When nothing matches, the trap uses placeholder boxes, plus a line for the ball.

### Behaviour

- **Tripwire** [FSM]:
  - Touch: an AABB test of the hero's collider against the wire box. The wire then snaps, and TRAP reaches the
    linked traps after 0.1 s.
  - Attack hit (nail, spell, Sharp Shadow, through `IHitResponder`): trips the wire only when it is on camera,
    with a 6 u margin (view ±14.6 × ±8.3).
  - The hit box carries a `NonBouncer`, so the hero cannot pogo off the wire.
  - It fires once per visit. Re-arming is not in the research, so it is optional through `rearm`.
- **Stake shooter** [FSM]:
  - TRAP spawns 1 stake per slot (3).
  - "Stake Appear" lasts 0.65 s. The stake is harmless while it appears (**TUNE**: a fairness choice). It then
    launches at 30 u/s (**TUNE**: the Stilkin Trapper's throw speed for the same projectile) with ±2° spread.
  - Stakes that hit terrain stick there and stop doing damage. They fade after 3 s (**TUNE**).
  - Stakes that enter water or maggot regions disappear.
  - A nail hit parries a stake: it flies away from the hero, ±5–10° off, and is harmless to the hero.
  - Stakes use hazardType 1 and 1 mask of damage.
- **Spike ball** [FSM]:
  - Antic: 1.3 s of 0.15 u jitter plus a small camera shake ("roof dust").
  - Swing: angular velocity ramps linearly from 0 to 140°/s over 2.75 s until the ball has turned 180°
    (about 2.66 s). It goes through straight down, towards the other side.
  - `Fire(true)` ("TRAP DOUBLE") swings straight back.
  - Damage uses hazardType 1 (a moving hit, not a hazard respawn). The damage is `damage`, with 2 masks by default
    (**TUNE**, research §5.3). It is active only during the antic and the swing.
  - An unlinked ball swings when the hero is under its arc, with a 1 s cooldown (**UNCERTAIN**: research gives
    no trigger for the room balls).
  - In a room with a boss (the Groal arena), unlinked balls are not built. The boss code owns that ball
    (`Boss/SpikeBallTrap.cs`).
- **Crumbling moss platform** (**TUNE**: no FSM in research):
  - Standing on it: 0.6 s of shaking, then it falls for 0.5 s and loses its collision.
  - It comes back after 4 s, but never while the hero overlaps it.
- **Fake bench**:
  - Pressing Up while grounded within 1.5 u of the bench (how a HK bench is used) shakes it for 0.4 s. The floor
    then collapses for the rest of the visit.
  - Soft-lock guard: it collapses only if a downward ray finds terrain or a `bot*` gate under it. Otherwise it
    logs and stays.
  - "Mothleaf Lagnia appear after it falls" is not implemented. Enemies come from the pack.
  - `RoomBuilder` already keeps the fake bench from becoming a spring.

- **Breakable wall** (`BreakableWall.cs`):
  - Nail, spell, beam and Sharp Shadow hits reach a trigger box 0.3 u larger than the solids, through
    `IHitResponder`, like the wire. Acid, splatter and Waterways water hits are ignored. Hits less than 0.12 s apart
    count as one swing.
  - Each hit shakes the art and tints it warm for 0.18 s, plus a small camera shake.
  - After `hits` hits, the solids and the hit box are destroyed, there is an average shake, and the art sinks and
    fades out over 0.35 s.
  - One-way walls (`rangeMin*`): hits only count while the hero overlaps the range box. Other hits only jolt the
    wall.
  - Sounds: pack actor `Breakable Wall`, keys `hit` and `break`. None are extracted yet, so walls are silent apart
    from HK's own nail-on-terrain sound.
  - Persistence: secret or persistent walls go into `SaveData.brokenWalls` (`"<Silksong scene>|<path>"`, null-safe,
    missing in old saves). On later visits they are built already broken. Other walls come back on every visit.
  - Masks: `builder.masked` already keeps sprites under `Remasker`/`Masks` objects out of the pack, so the hidden
    area is never covered. Claimed sprites whose path contains `mask` are hidden on break (best effort).
  - Camera: the CameraLockAreas that RoomBuilder built from pack camera colliders under the wall path are switched
    off on break (matched by centre and size). `CameraLockArea.OnDisable` releases the lock. **UNCERTAIN**: the
    Silksong break FSM is not in the research. `releaseCamera` = 0 keeps the locks.
  - Fallbacks: no readable solid gives a solid box from `minX..maxY`. No art gives a brown placeholder.

Safety:
- No trap takes hero control.
- Every Update/FixedUpdate catches its own exceptions. A failing trap disables itself. Platforms restore their
  collision on disable, except the fake bench.
- Boxes of collapsible platforms are added to `Room.HazardBoxes`. This keeps the automatic hazard-respawn point off
  them.

## Test pack

`make_test_pack.py` → `Shadow_02` contains:
- a tripwire at x 51.5 that fires a folder with a ceiling shooter (above the spikes) and a wall shooter (right gate);
- a spike ball over the maggot pool (pivot (32, 26), length 15), which swings when the hero is on the pool
  platforms;
- a crumbling stepping stone at (14.5–17.5, 12);
- a secret breakable wall (3 hits) at the left end of the high platform (18.6–19.2, 15.5–19), with art under its path.

## Tests

`tests/extractor/test_bwx_traps.py` covers:
- name classification;
- FSM-PPtr links, group links and the shifted coordinates;
- slots and direction;
- spike-ball geometry, with and without a ball collider;
- platform and bench boxes;
- breakable walls: Breakable/BreakableHolder/FSM hit counts, secret/persist/range, solids and their takeover, and
  negative cases (vines, rags, grass, sacks, a falling stalactite, inactive, enemy-owned and oversized matches);
- filtering of inactive and enemy-owned objects;
- a trap-schema validator (`check_traps`), run on the extracted levels and on all test-pack rooms.

## Open points / risks

- The hk-fsms pseudocode could not be fetched again in this session. The timings come only from
  `research/bilewater.md`.
- Three choices may need tuning against the real FSMs: the stake launch direction convention, the room spike-ball
  trigger, and the crumble-platform timings.
- Breakable walls: the solid-layer rule (terrain layers, plus layer 0 box/poly), the default of 3 hits, the meaning
  of `hitsToBreak` = 0, releasing the camera on break, and treating every plank wall as secret are all inferred
  from class and field names, not from the FSMs. A Silksong wall whose blocking collider sits on another layer
  (for example a hero-only layer) is not detected and stays as before.
- `PlatformTrap` built role-`other` solids offset by the trap position (`Hazards.CreateTerrain` keeps the local
  position). This is fixed: they are now placed at the world origin.
- `TrapClaim` assumes RoomBuilder names sprite objects after their png and bakes colliders 1:1 from the pack
  points. If that changes, traps fall back to placeholders and the original art stays static.
