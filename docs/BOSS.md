# Boss: Groal the Great (`Swamp Shaman`, Shadow_18)

Code: `mod/src/Boss/` (namespace `Bilewater.Boss`). Source of every number: `/home/claude/research/bilewater.md` §4
([FSM] = jakobhellermann/hk-fsms `Control_Swamp Shaman`, `Control_Swamp Shaman Projectile`, `Control_Boss Summon Crew`,
`Control_stake_trap_swing_repeater`; W2 = hollowknight.wiki Groal page; RK = raiderking HP table). Anything not in the
research is marked `// TUNE` in the code and listed below.

| File | Role |
|---|---|
| `BossCatalog.cs` | `RegisterAll()`: registers `Swamp Shaman` (+ aliases `Swamp_Shaman`, `SwampShaman`, `SWAMP_SHAMAN`, `Swamp Shaman Boss`, `Groal`, `Groal the Great`) and subscribes to `RoomBuilder.RoomBuilt`; wraps all core API calls |
| `GroalBattle.cs` | Battle scene: trigger, seal/camera/music, 5 waves, boss entrance, endings, reward |
| `Groal.cs` | The boss (`EnemyBase`, Heavy, kinematic flyer) |
| `HeroGrip.cs` | Swallow capture + entry-roar stun, with guaranteed restore |
| `GroalProjectiles.cs` | Acid glob, glob explosion, fireball water-vanish |
| `SpikeBallTrap.cs` | Swinging spike ball |
| `ArenaGeometry.cs` | Arena found from the room (pool) with research offsets applied relative to it |
| `BossUtil.cs` | Camera shake, FX marker, PlayMaker-style random picker |

## Arena geometry
The pack shifts rooms to `[0,W]x[0,H]` by an unknown amount, so the FSM's absolute numbers (X 48..75.5, water 8.5) are
applied relative to the widest central `maggot` collider (fallback `water`, then the lowest floor under the boss spawn /
room centre). Water surface = pool top; hover ("Buzz") = water + 9.5; underwater hide = water − 3.2; corpse min = water + 0.89;
X range = centre ± 13.75 (kept 2.5 u off walls found by raycast). Silksong X values (summon spots 50–57 / 64–72) are mapped
linearly into that range. Camera centre locked to the arena centre X, Y = water + 5.5..7.5 (TUNE).

## Battle flow
1. Room built → `GroalBattle.Attach` (only `Level.Name == "Shadow_18"` or a room whose `Boss` is a Groal type).
   `LS.groalDefeated` → arena stays open, no Groal. Otherwise Groal is created dormant (hidden at hide Y, invulnerable).
2. Hero stays 0.25 s inside the inner arena (TUNE) → `Arena.SealExits(true)`, `CameraLocks.Lock`, `Music.PlayBoss()`.
3. Waves: pack enemies with `wave >= 0` grouped by wave number (ascending, Groal types filtered out); without pack
   waves the researched composition: 2 Stilkin | 2 Trappers | 3 Squits | Stilkin + Trapper | 2 Squits + Trapper.
   Next wave when every enemy of the current one is dead (or fell out of the room; 90 s timeout kills the rest).
   Spike ball swings 2 s after wave 3 is queued, double swing 2 s after wave 5. Then `LS.gauntletDone = true`.
4. Entrance [FSM]: fake battle end (`Music.Stop()`, 4 s) → Entry Antic 2 s rumble + water-antic marker → burst at
   vy 80 (×0.9/frame), vulnerable after 0.5 s → Entry Roar 3.4 s, hero stunned (control relinquished), title
   `Ui.ShowBossTitle("Groal", "the Great")` → Fight Start `Music.PlayBoss()`.
5. **Re-entry decision:** if `gauntletDone && !groalDefeated` (hero died to Groal), walking in again skips the waves and
   the fake end (1 s beat instead) and goes straight to the entrance. The research does not say what Silksong does here;
   this is a deliberate QoL choice because the death runback in this mod is long (no benches inside Bilewater).
6. Groal dies → immediately `LS.groalDefeated = gauntletDone = true` and reward (+1 `charmSlots` via
   `PlayerData.IntAdd`, once, guarded by `LS.rewardTaken`, max 11). After the death sequence (or 12 s fallback):
   summoned crew killed, exits unsealed, camera unlocked, `Music.PlayArea()`, message `ShowBossTitle("Charm Notch", "Obtained")`.
7. Hero dies → Groal releases the hero, stops attacking and sings; exits unsealed and camera unlocked at once.

## Moveset
HP 650 × `GS.BossHpScale` (not EnemyHpScale). Phase 2 below 60 % (390). Contact damage 1 (off while sucking).

| Move | Behaviour and timings | Source |
|---|---|---|
| Fly Idle | hold ±12 u from hero (side he is on), 4 u/s horizontal, 6 u/s vertical to Buzz Y; 0.9 s (1.4 s after spitting the hero out) | FSM |
| Selection | P1 SPIT/SUCK/DIVE 1:1:1, max repeats 2/1/1, forced after 4 misses. P2 + FIREBALL 1:1:1:1, repeats 2/1/1/1, missed max 5/5/5/4 | FSM |
| Acid Spit | chase ±12 u at 7 u/s (accel 0.35/frame), fire once ready 0.5 s and \|dx\| ≤ 20 or after 1 s; antic; "far" if > 19 u; 2 globs, vy 10–15, vx near 8–9 / 14–18, far 14–18 / 25–28, "Spit Far" alternates so one lands near and one far | FSM |
| Glob | gravity, on first ground (or pool surface) contact re-launch same vx, vy 15–22 → Bounce Antic 0.25 s (x ×0.98/frame) → Slow Down 0.45 s (no gravity, ×0.87/frame) → explode; explodes on the hero; nail tink knocks it away and starts Bounce Antic; 2 s life if it never lands | FSM |
| Great Inhale | chase ±12.5 u (7 u/s), start when the hero is in the suck box (ready 0.5 s), cancel after 3 s; antic; Suck Slow 0.25 s pull 6 u/s, contact off; Suck 1.5 s pull 12 u/s, vertical tracking 4 u/s (offset +0.5), can end after 0.5 s if no longer facing the hero; fadeoff 0.15 s; Suck End rises at vy 8 | FSM |
| Swallow | hero hidden/frozen at the mouth; chomp every 0.825 s then every 1.1 s (×0.75 speed), 1 mask each via `TakeHealth`; struggle (jump/up/down/left/right after 0.5 s) = −1 of 4 Struggle HP and wiggles him ±10/±7 u/s; attack = full `nailDamage` (×1.5 with Strength) to Groal + SOUL; release when Struggle HP 0 and ≥ 2 chomps, or at critical health (total ≤ 1 mask) with a 2-mask Final Chomp through `TakeDamage`; he turns to the arena centre and ejects the hero | FSM / W2 |
| Dive | antic, velocity (20 forward, 30 up) accelerating to vy −50 (2/frame) until below the water; splash 0.25 s; underwater (invisible, invincible) at centre/hide Y; stun pause 1.5 s if staggered; choice SUMMON / TRAP / FINISHED (each max once in a row, forced after 3 misses) | FSM |
| ↳ SUMMON | 50 % adds the trap; 0.5 s → 2 crew (25 % 2 Stilkin, 25 % 2 Trappers, 50 % one each) at X 50–57 and 64–72 from the pool (battle spawn); +1.5 s trap if set; +3 s rise | FSM |
| ↳ TRAP | spike ball, rise after 2.75 s | FSM |
| ↳ FINISHED | rise after 0.25 s | FSM |
| Dive Up | emergence X uniform random over the arena (FSM quirk; `DiveUpHeroRelative` switches to hero ± 3–10); 1 s rumble telegraph; burst vy 80, vulnerable after 0.5 s, contact damage on | FSM |
| Stagger | 14 hits (spell = 2) while stun control is on; launch (10 away, 20 up) with gravity; bounce once on a platform (or after 1.5 s in the air), then sink → Underwater with stun pause | FSM / W2 |
| Soul Roar | once, below 60 %: chase to ±8 u until within 15 u; antic; 1.5 s roar (no stun), soul glow; then 3 fireballs | FSM / W2 |
| Fireball | chase ±12.5 u, fire when in range (ready 0.5 s, cancel 3 s); 2–3 casts: antic backs off at 10 u/s (×0.9/frame) while tracking hero height (−1 offset, 6 u/s); shoot lunges forward 20 u/s (×0.875/frame) and fires a 28 u/s straight fireball (1 s life, bursts on terrain, vanishes in the pool) | FSM / PC Gamer |
| Spike ball | antic 1.3 s jitter 0.15 u; swing angular speed ramps 0 → 140 °/s over 2.75 s until 181° turned; double = swings straight back; right → left first | FSM / W1 |
| Death | invincible, no damage; Death Stagger, Death Steam 3.5 s with rumble (sinks toward corpse min Y), Blow (fade), End Battle 3 s later; releases a swallowed hero | FSM |

## Soft-lock safety (swallow / roar)
`HeroGrip` owns every change to the hero: RelinquishControl, StopAnimationControl, AffectedByGravity(false), hero
`MeshRenderer` off, the hero's own non-trigger colliders off, `SetDamageMode(NO_DAMAGE)` (previous mode restored), position
pinned. Release restores each item in its own try/catch, then RegainControl, AffectedByGravity(true), ResetHardLandingTimer.
Restore paths: normal spit-out; Groal death (`OnDeath`); hero death (Groal.Update + GroalBattle.Update); `Run()` before
any state switch (stagger); `OnDisable`/`OnDestroy` (scene change); `finally` in the capture and roar coroutines
(exceptions); a heartbeat watchdog (the owning coroutine beats every frame; if it stops for 0.5 s — StopCoroutine,
crash — Update restores the hero); a hard cap of 15 s inside. Chomps use `TakeHealth` and never take the last mask,
so the hero cannot die while hidden; the lethal Final Chomp is dealt after release with HK's normal `TakeDamage`.
No static state besides `GroalBattle.Active` (cleared in OnDestroy) and BossCatalog's "subscribed" flag.

## TUNE list (not in the research)
- Body size 4.4 × 4.4; mouth/spit point and fireball point offsets; capture radius 1.4; suck cone (15 u long, half
  height 1.5 + 0.35 per u); "Suck Range" box (0–15 u ahead, ±5 u); "Fireball Range" box (±22 u, ±8 u).
- Clip/antic lengths: Spit Antic 0.5, ReSpit Antic 0.35, after-spit 0.25 + 0.3, Suck Antic 0.5, Suck End 0.4,
  Dive Antic 0.45, Spit Hornet Antic 0.4, Soul Roar Antic 0.6, Fireball Antic 0.45 / shoot 0.35 / end 0.4,
  Death Stagger 0.6.
- Idle chase acceleration 0.3/frame; chase controller gain (2× distance, capped by the FSM max speeds).
- Gravity: glob 60 u/s² ("gravity 1", same 60 as the enemies agent), stagger 75 u/s² ("gravity 1.25").
- Damage: contact 1, glob 1, explosion 1 (r 1.6, 0.2 s), fireball 1 (r 0.8), spike ball 2 (r 1.4), chomp 1
  (UNCERTAIN in research), critical health = 1 mask left.
- Stagger 14 hits (FSM) vs W2's 15; spells count 2; the FSM's 1 s "Reset Counter" is NOT used (would make the
  stagger nearly impossible; W2 describes a plain hit count).
- Initial "Spit Far" flag random; wall bounce of a glob; tinked glob knocked away at 14 u/s.
- Battle trigger (inner arena, 0.25 s), first-wave delay 1 s, 1 s between waves, 90 s wave timeout, 12 s defeat
  fallback, camera Y, max 4 summoned crew alive, sink speed 1.5 u/s in the death steam, 1 s beat before the entrance
  when the gauntlet is skipped. Spike ball pivot (under the ceiling, ≤ water + 17) and lowest point (water + 2.5).
- Geo 0 (the reward is the charm notch). Fake battle end has no slow-motion freeze (only music cut + 4 s).

## Not implemented / differences
- Needolin "Sing" (no Needolin in HK); swallowed explosives (no HK equivalent); Weighted Anklet; muffled audio while
  swallowed; journal entry; the Bellshrine; Stilkin Trappers spreading through Bilewater after the fight.
- Sounds (no audio assets are wired for the boss); particles are simple markers.
