# Bilewater regular enemies (mod/src/Enemies)

All classes derive from `Bilewater.Enemies.BwEnemy : Bilewater.Actors.EnemyBase`. `EnemyCatalog.RegisterAll()` registers them
in `EnemyRegistry` (names are case-insensitive; the registry strips clone suffixes such as ` (2)` / `(Clone)`).
Research source: `/home/claude/research/bilewater.md` §3 (HP from the RK table, behaviour from the hk-fsms dump [FSM] and the wiki),
plus the ENEMY-FIDELITY pass (wave 2) — see "Sources" below. `TUNE` now marks only values that no source gives.
Hero damage: 1 mask for contact, projectiles and explosions. HP is multiplied by `EnemyBase.HpScale`.

Common rules:
- Timings are fixed constants, never clip lengths. Clips are cosmetic candidate lists (`"Spit Antic","Attack Antic","Antic","Idle"`),
  so everything works with the placeholder actor (one `Idle` clip). Animation-driven FSM states (`Tk2dPlayAnimationWithEvents`
  ... animationCompleteEvent) have no length in the dump; those stay TUNE.
- Art placement: placeholder boxes are drawn from the root (body bottom) up. Extracted art is anchored at the Silksong
  GameObject pivot (`bwx/sprites.py`), so `BwEnemy.ArtPivotAboveFeet` (per enemy, from the dumped body box) lifts real art
  onto the body. Cosmetic rotations (`SetSpriteAngle`: Squit stab, Slubberlug leap) turn the sprite about the body centre.
- Velocity is never written while `Recoiling`; all loops run in coroutines that `EnemyBase.Kill` stops.
- Ground enemies use an effective gravity of **60 u/s²** (`BwEnemy.GroundGravity`, TUNE). The gravityScale is computed at runtime
  from `Physics2D.gravity`, so the FSM speeds give the same arcs whatever HK's project gravity is.
- Flyers have gravityScale 0 and rely on the non-trigger body collider vs. terrain (layer 8, continuous detection) plus
  raycasts for walls (Squit stab: 1 u nose ray).
- Water = pack colliders with role `maggot` or `water`, read by `RoomQuery` (see CONTRACT_REQUESTS.md #1).
  `RoomQuery.WaterSurfacePoints` samples their surfaces (Stilkin hide nodes).
- Detector ranges are the dumped Silksong "... Range Hero Detector" colliders (world units, `CheckAlertRange` = no
  line-of-sight test); the AI tests them with `EnemyMath.InBox` / circles relative to the dumped pivot.
- Bile explosions (`Explosion.Spawn(..., chainBile: true)`): 0.2 s DamageHero trigger (layer 11, like the contract Projectile) and
  `Kill()` on every live `IsBile` enemy in the radius; they then swell and explode in turn (chain).
- Respawn within a visit (`Respawner`, not for `Wave >= 0`): Stilkin 3 s / 50 %, Squit 5 s once the hero is > 8 u from its spawn,
  Slubberlug 2 s (pooled: Death Air → Dormant in the FSM).

| Silksong name | Internal name (registered aliases) | HP | Attacks / behaviour | Timings & speeds (sourced) | Source | TUNE values (no source) |
|---|---|---|---|---|---|---|
| Stilkin | `Swamp Muckman` (`Swamp Muckman Lurer`, `Stilkin`, `SwampMuckman`) | 45 | Hides at a random **node** (spawn point + up to 7 water-surface points within 14×8 u), **reshuffles every 5-9 s (6-9 s underwater)**; ambush when the hero enters one of the two **Ambush Range strips** at \|dx\| 9.35-10.73 u (or dashes across one); ground: Dig Out; water: Water Antic Q 0.2 s + Water Exit Low **straight up vy 26-28, attacks at the apex regardless of range**; 0-2 evade hops (**back when \|dx\| ≤ Jump Distance 10 u**, else toward); attack at hop apex when in Attack Range: Spit Antic + 2 darts (explosive vials stick, explode ~1 s); 35 % attack again; Dive Antic, dive away (5,10), dig in / splash in; Teleport Pause 2 s, 50 % refill, **Reset Pause 2 s, then a random node**. Battle: Water Antic 1 s, leap straight up vy 30-40, attack at apex | hop vx 8-12 (held while rising), vy 20-28, short hop vy 18 under a roof < 4 u; wall bounce (8,20); antic 0.62 s; dart 23 u/s, clamp -50..+20° / 160..230°, ±4°; recoil (-5,+10); Attack Range box 25.75×9.87 @ (0,-0.70) from the pivot; body 1.74×1.96; respawn 3 s 50 % | §3.1, FSM Muckman Pool, scene dump | Dig Out 0.5 s, Reshoot Antic 0.3 s, after-shot 0.2 s, hang at apex during antics, dart gravity 18, vial r 1.4 u, Dive Antic 0.35 s, dig in 0.3 s, battle emerge range ±4 u, node search 14×8 u / step 3 u / max 8, max 6 hops / 3 attacks per engage, geo 8 |
| Stilkin Trapper | `Swamp Muckman Tall` (`Stilkin Trapper`, `SwampMuckmanTall`, `Swamp Muckman Trapper`) | 45 | Same skeleton (nodes, shuffle, strips); water exits vy **35** (ambush) / **42** (battle), then Flutter at once; Flutter (gravity 0) chasing the hero, then if below and \|dx\| < 10: Throw Antic + 3 stakes straight down, rising after each; else Flutter End. Stakes stick in terrain, vanish in water | flutter ≤ 0.75 s, ready 0.5 s, vy → +6 (0.6/frame), chase max 9 accel 0.6; stake 30 u/s at 260-280°, X ±0.2; after each throw (+6 fwd, +6 up); body 1.23×3.11 | §3.2, FSM Tall Control, scene dump | Flutter only if \|dx\| < 12 + LOS; early throw \|dx\| < 1.2; Throw Antic 0.3 s; 0.22 s between throws; Attack End 0.2 s; stake r 0.25 (dumped stake box 3.63×0.25), stuck 1.5 s; Trapper ambush uses the Stilkin strips (its detectors are not in the dump) |
| Swamp Squit | `Swamp Mosquito` (`Swamp Squit`, `SwampMosquito`, `Swamp Mosquito Wall`, `Swamp Mosquito Cling`) | 35 | Idle Dart or Wall Cling; Startle when the hero is within **Alert Range r 6.18** (no LOS) or on a hit; Chase (DistanceFly); attacks when ready **and within Attack Range r 3.77**; Juke **50 %** (accel 0.5, ≥ 3 u above); Stab Antic; Stab along the locked angle, bonk → Recover; Drift Away (accel 0.35); gives up after 6 s outside **Unalert Range r 15.32**. Go Up over water; drowns. Death: corpse **Fly Out 0.25 s → Antic 0.25 s → Slow Down 0.45 s**, then a bile explosion that chain-kills Squits and Miremites. Battle fly-in | idle 2-3 u/s ±25°, 1.5-2.5 s, leash 10 u; chase 3 u, max 5.5, accel 0.25, ≥ 2 u above; ready 0.4-0.75 s; juke 10 u @ 6 u/s 0.3-0.5 s; antic recoil 10 decel 0.85; stab 25 u/s, 1 u nose ray, bonk 20; drift 8 u @ 7 u/s ≥ 3 u above 0.5-0.75 s; Go Up vy 5 0.2 s; drown 3 u / 0.5 s; respawn 5 s, hero > 8 u; body 1.21×1.16 | §3.3, FSM Swamp Mosquito (3), Do Explosion_Corpse Swamp Mosquito, scene dump (12 placements) | Wall-cling Wake Range 6 u, Startle 0.35 s, Stab Antic 0.35 s, stab max 0.45 s, Recover 0.5 s, explosion r 2.2 u, Go Up probe 1.2 u, drowned Squits do not explode, alt battle spot, geo 4 |
| Miremite | `Swamp Goomba` (`Miremite`, `SwampGoomba`) | 30 | **Crawls back and forth along the floor, wall or ceiling it was placed on** (surface = nearest terrain around the spawn, 16 rays / 3 u; turns at walls, edges and bends > 50°; kinematic, positions from raycasts only). Init 0-0.5 s, then crawls at once (**no Wake Range in 15 of 17 placements**). Drowns in water. Death: corpse **Fly Out 0.2 s → Antic 0.25 s → Slow Down 0.45 s** mid-air, bile explosion with chain | init 0-0.5 s; drown "Death Air 1" 0.75 s; body 1.38×1.28 | §3.4, FSM Swamp Goomba (1), Do Explosion_Corpse Swamp Goomba, scene dump (11/17 placements rotated ±90°/180°) | speed 2.5 u/s (Crawler component value not dumped), explosion r 2.2 u, drowned ones do not explode, no knockback (kinematic), geo 3 |
| Bloatroach | `Bloat Roach` (`Bloatroach`, `BloatRoach`) | 80 | Floating IdleBuzz; Evade when the hero is in **Above Range (7.0×4.85 @ (0,+2.49))**; Belch when in **Attack Range (20.62×7.5 @ (0,-0.41), no LOS)**: Belch Antic → Belch (droplet stream, aim sweep, self recoil) → Belch End → Recover | buzz 0.75-2 s, max 2 u/s, roam ±0.5/±1.5; ready 0.25 s; evade 20 u/s; antic 0.9 s; belch 1.25 s +5° → -5°; recoil (10,3) decel 0.85; recover 0.6 s; body 3.01×3.34 | §3.5, FSM Bloat Roach, scene dump (8 placements; attack box varies 16.7-27.9 wide) | evade 0.45 s decel 0.9; droplets 0.06 s, 15±2 u/s, ±3°, gravity 8, r 0.22, life 1.6 s; Belch End 0.25 s; knockback 6; geo 12 |
| Slubberlug | `Dustroach Pollywog` (`Slubberlug`, `Pollywog`, `DustroachPollywog`); spawner `Dustroach Pollywog Spawner` (`Pollywog Spawner`) → inert proxy | 22 | Dormant; after 0.3 s in Alert Range surfaces near the hero (edge-biased like the spawner), Spawn Antic (sink 0.5, rise 1 u in 0.1 s, 0.75 s, tilted along the launch), **Pullback -10 u/s along the launch angle (decel 0.9)**, Leap **with a random sign**; **GRAB-AND-DRAG**: touching a grabbable hero from Leap Out until landing swallows her (bite 1 mask if she has a spare one, hero hidden + pinned in the mouth, vy ≥ 15), released on landing (Grab Land → Throw: +1 damage → Flounder), on water (dragged in: +1 damage → Splash In), after 2 s, on death (+1 damage, Death Air), on any hit / hero death / scene transition / disable / heartbeat loss (no damage). Flounder hops **angle 60-100° (right) / 80-120° (left) at 12-15 u/s**. Death Air (10,15) away from the hero; **comes back after 2 s outside battle waves (pooled in Silksong)** | alert dwell 0.3 s; X -10..+12 (edges: +6..+12 / -10..-6); leap vx 6-9 (random sign), vy 26-33; grab vy clamp 15, Grab Air timeout 2 s; Splash In 0.25 s; body 1.66×0.93 | §3.6, FSM Dustroach Pollywog + Spawner + Detect Grab + grab_hero_damage_start/end, scene dump | Alert Range = pool ±12 u, ≤ 10 u above (dumped spawner boxes are 26-176 u wide per room); dormant cooldown 0.6-1.8 s; Grab Land 0.35 s; flounder timeout 6 s; pool size 3, spacing 2.5 u; geo 3 |
| Mothleaf Lagnia | `Swamp Drifter` (`Mothleaf Lagnia`, `SwampDrifter`, `Swamp Drifter Rest`) | **1** | Not hostile, contact damage. Start Pause 0-0.25 s; 50 % Rise/Fall; Dart Up (emergency brake after 0.17 s near the top), Over Max? → quick drift or sink to the bottom; X kept within ±1 u. Rest variant wakes on **Alert Range r 10.5** or a hit: Wake → Wake Dart Up, later drifts brake harder. **No "rise when the hero approaches"** (not in the FSM) | wake dart vy 13-15 0.2 s; dart vy 5-7 for 0.33/0.42 s; drift AccelerateToY(-5) 0.25/frame (0.75 after a wake), quick drift 0.15-0.6 s; body 0.82×1.17 | §3.7, FSM Swamp Drifter, scene dump (13 placements), gamerguides.com + pindrop.gg (HP 1) | Y box ±3 u (Range Top/Bot nodes not in the dump), Rise Antic 0.12 s, Wake 0.3 s, brake 0.1 s, rest variant by name, geo 1 |
| Muckroach | `Muckroach` (`Muck Roach`, **`Dustroach`**) — inferred `Dustroach` (MEDIUM) | 50 | Sleeps until **Wake Range (15.14×5.25 @ (0,+1.15))** or a hit; Wake Pause 0.1-0.3 s, Wake, Wake Idle 0.4-0.9 s; Chase at **14 u/s (AccelerateToX 0.6)**, turns after passing the hero by 1 u (random 0-0.75 s delay), at walls and ledges; in **Attack Range (14.5×5.66 @ (0,+0.13))** with a 0.5 s cooldown: Antic → Leap **vx = clamp(\|dx\|,4,7)·2.2-2.9, vy 24-27** → land | see behaviour; body 2.45×1.38 | pindrop.gg (HP 50, Sinner's Road), wiki (Bloatroach "relative of the Muckroach"), FSM Control_Dustroach, scene dump (36 placements) | Wake 0.4 s, Turn 0.2 s, Antic 0.35 s, Land 0.3 s, geo 6. Not reproduced: wall scrabble, gap leap, bark, the leap's grab, off-camera rest |

Not registered on purpose: `Swamp Muckman FG` (background decoration, §3). Spit Squit (§3, UNCERTAIN whether it is in Bilewater).

## Sources (ENEMY-FIDELITY, wave 2)
- **hk-fsms** (`github.com/jakobhellermann/hk-fsms`, commit dbbde87, sparse clone in `/home/claude/ext/hk-fsms`):
  `static/pseudocode/ss/` FSM pseudocode (Control_Swamp Muckman_Muckman Pool, Swamp Muckman Tall Control, Swamp Mosquito (3),
  Swamp Goomba (1), Bloat Roach, Dustroach Pollywog, Dustroach Pollywog Spawner, Detect Grab_Dustroach Pollywog,
  grab_hero_damage_start/_end, Swamp Drifter, Dustroach, Do Explosion_Corpse Swamp Goomba/Mosquito).
- **hk-fsms scene object dump** `static/data/ss.tar.zst` (Silksong 1.1.33404; extracted to `/home/claude/ext/ssdata/ss/content`):
  per-object colliders and transforms. Detector sizes above are world units (collider size × child scale; all enemy roots
  have scale 1). Scan scripts: `/home/claude/ext/scripts_bw/{scan,ranges}.py`.
- **HP**: pindrop.gg/hollow-knight-silksong/enemies ("HP values are from placed enemy objects in the game files"):
  Mothleaf Lagnia 1, Muckroach 50 (Sinner's Road), Slubberlug 22, Miremite 30, Stilkin 45, Swamp Squit 35, Bloatroach 80;
  gamerguides.com journal pages agree (Mothleaf Lagnia 1, Stilkin 45).
- **Not reachable**: hollowknight.wiki "Damage Values and Enemy Health (Silksong)" and "Enemy Gauntlets (Silksong)/Groal"
  (fetch failed, client error); the wiki enemy pages leave damage numbers blank. All hits stay 1 mask; the Slubberlug grab
  deals 1 + 1 (grab_hero_damage_start TakeQuickDamage 1, grab_hero_damage_end DamageHeroDirectly 1).
- Still unknown (TUNE): animation-driven antic lengths, the Miremite Crawler speed, explosion prefab radii, drop/geo values.

## Grab safety (Slubberlug, `PollywogGrip.cs`)
Copied from `Boss/HeroGrip.cs`: every capture/release step is wrapped on its own; `RegainControl` always runs; animation
control and gravity are not restored on a dead hero. One holder at a time (`PollywogGrip.Holder`); `CanGrab` refuses a
hero that is dead, transitioning, in a hazard respawn, controlled by something else, invulnerable, shadow dashing, not in
FULL_DAMAGE, or with no spare mask (then the leap is plain contact damage). Release paths: landing, water, 2 s timeout,
death (with the FSM's 1 damage), any hit, hero death/hazard, scene transition, `OnDisable`/`OnDestroy`, heartbeat
watchdog (0.5 s). The hero is put back at the mouth, moved up (≤ 2 u) until her collider is free of terrain; end
damage goes through `TakeDamage` after control is back.

## Tests
`tests/enemies/run.sh` (Unity-free, mono): water-surface sampling, ambush strips, detector boxes, spawn orientation from
the nearest surface, and the Miremite crawl on fake polygon terrain (floor, ceiling, wall, room with walls, seam, ramp,
step, sunk pivot): stays on the surface (< 0.01 u), inside the edges, turns at both ends, no jitter, ≤ 3 raycasts/step.

Files: `BwEnemy.cs` (shared helpers, art offset, `SetSpriteAngle`), `MuckmanBase.cs`, `Stilkin.cs`, `StilkinTrapper.cs`,
`SwampSquit.cs` (+ `BileDeath`), `Crawlers.cs` (Miremite, Muckroach), `Bloatroach.cs`, `Slubberlug.cs` (+ `PollywogSpawnerProxy`),
`PollywogGrip.cs`, `MothleafLagnia.cs`, `EnemyMath.cs` (Unity-free geometry), `Explosion.cs` (Explosion, StuckBomb, StuckProp,
Fx, WaterKill), `Respawner.cs`, `RoomQuery.cs`, `EnemyCatalog.cs`.
