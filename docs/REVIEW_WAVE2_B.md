# Review wave 2, reviewer B: Enemies, Phantom, grips, gauntlet defaults

Scope: `mod/src/Enemies/**`, `mod/src/Boss/Phantom*.cs`, `Boss/HeroGrip.cs` ↔ `Enemies/PollywogGrip.cs` interaction, and
the default waves in `Boss/GroalBattle.cs`. I checked the code against HK 1.5.78 `Assembly-CSharp.dll` (Inspect.exe)
and the existing contract (`Actors/EnemyBase.cs`).

Results:
- Build: `hkcsc.sh /tmp/bw/revB.dll $(find mod/src -name '*.cs')` gives 0 errors and 0 warnings.
- `tests/enemies`: 65/65 pass.
- `tests/core`: 283/283 pass.

## Fixed

1. **MAJOR (Boss/HeroGrip.cs, Enemies/PollywogGrip.cs): two grips could hold the hero at once, with no explicit check.**
   - Current protection: each gate only checks `!controlReqlinquished`. That is enough only while nothing else calls
     `RegainControl` during a hold.
   - Effect if a second hold ever started (for example, a Slubberlug in Groal's room and an external `RegainControl`):
     it would save the first hold's `NO_DAMAGE` mode, hidden renderer and disabled colliders as the "previous" state.
     Whichever hold released last would then restore an invincible, invisible, non-colliding hero for good.
   - Fix: a static `HeroGrip.Holder`, which mirrors `PollywogGrip.Holder`.
     - `HeroGrip.Capture` and `BeginRoarLock` refuse while another HeroGrip holds the hero.
     - `HeroGrip.HeroFree` now also requires `PollywogGrip.Holder == null`. This also stops Groal's Great Inhale pull and
       capture while a pollywog holds her.
     - `PollywogGrip.CanGrab` refuses while `HeroGrip.Holder != null`.
     - Holder is cleared in `Release`/`EndRoarLock`. Every owner already reaches those from `OnDisable`, `OnDestroy` and
       its watchdog.
   - Groal's roar lock already ignores a failed `BeginRoarLock`, and Phantom's final parry already runs without a lock
     when it fails. Neither path calls `RegainControl` on a hold it does not own.
2. **MINOR (Boss/Phantom.cs): the final-parry lock cap (15 s) was shorter than the sequence it guards.**
   - The full sequence takes about 17 s:
     - clash stand-in: 0.4 + 1.0 + 1.25 + 0.5 + 0.3 s
     - parry window: up to 6 s
     - death sequence (Cross Slash, Blood Stream, Death Steam): 0.43 + 2 + 1.5 + 3.5 s
   - Effect: a late parry gave the hero control back in the middle of the death steam, and the hero was not refilled at
     the right moment.
   - Fix: `Phantom.LockCap = 30 s`. The 0.5 s heartbeat watchdog is unchanged and still catches a dead owner.
3. **CLEANUP (Boss/PhantomSave.cs): reflection and markers replaced by the real fields.**
   - Reads and writes now use `SaveData.phantomDefeated` / `phantomRewardTaken` directly.
   - Old saves: a legacy marker (`Organ_01|Boss Scene/Phantom[|reward]` in `killedEnemies`) still reads as true, and the
     first read migrates it into the field.
   - Setting false also removes the marker, so a debug reset is not undone by a stale marker.
   - `System.Reflection` is no longer used.
   - Docs updated: `docs/PHANTOM.md`, and the `PhantomBattle.cs` header comment.

## Verified, no change

**Gauntlet default waves** (`GroalBattle.BuildWaves`, used only when the pack has no wave data):

| Wave | Default enemies | Trap |
|---|---|---|
| W1 | 2× Swamp Muckman | none |
| W2 | 2× Swamp Muckman Tall | none |
| W3 | 3× Swamp Mosquito | `trap.Fire(false)`, 2 s after the wave is queued (`w == 2`) |
| W4 | Muckman + Tall | none |
| W5 | 2× Mosquito + Tall | `trap.Fire(true)`, which queues 2 swings (`w == 4`) |

- The types and the trap swings match the FSM-derived composition exactly.
- The counts come from the research wave object names ("Swamp Muckman (1), (2)" and so on, research/bilewater.md §4.2).
  The given composition lists only types, so I kept the counts.

**PollywogGrip / Slubberlug**
- Every exit path releases the hero:
  - landing, water, the 2 s timeout, any hit (`OnHit`)
  - death (Ungrab, 1 damage via `TakeDamage` after control is back)
  - hero death or hazard death, scene transition
  - `OnDisable` / `OnDestroy`
  - the heartbeat watchdog in `Update`
- Release order: renderer, colliders, damage mode, then animation control, then `RegainControl`, then gravity. Each step
  is wrapped in its own try, so one failure cannot skip the rest.
- The bite (`TakeHealth(1)`) is gated by `SpareHealth >= 1`, so it can never kill.
- Contact damage is suppressed only while a grab is actually possible.

**Phantom fight**
- She cannot die from damage: `Hp = max(1, hpTrue)` and `hpTrue >= -1000`.
- The final phase is entered only on a blocked hit while `finalPhase` is set, and every `ToIdle` re-sets `Invulnerable`.
- A failed parry sets HP to 60 and clears `finalPhase` and `Invulnerable`.
- `Go()` targets (Stun, FinalParry, HornetDead) all un-hide her and restore physics. No interrupted state can leave her
  hidden, kinematic or permanently invulnerable.
- Stun cannot interrupt the parry lock (`inFinalParry`). Hero death restores the grip before `HornetDead`.
- `QuickCastPressed` uses `HeroActions.quickCast` / `cast` and `InputHandler.Instance.inputActions` (checked with
  Inspect.exe). `HeroController.MaxHealth()` exists.
- Every teleport search is capped (50 or 100 tries) and has a fallback. Lightfall uses `TLaunchMax`, `InAir` has a 4 s
  safety, and `ParryEnd` a 4 s fall cap.
- Arena unseal:
  - after the defeat sequence plus 1 s
  - a 20 s fallback after death (the sequence is about 11.8 s)
  - on hero death
  - if Phantom vanishes without dying
  - from `PhantomBattle.OnDestroy`
- `ContactDamageGate`'s kill below y −30 cannot fire for her during the fight, because `Update` teleports her back
  above the floor first.

**EnemyMath.CrawlStep (Miremite)**
- Every position comes from a ray hit, and rays that start inside terrain count as blocked, so the crawler cannot sink
  or fall off.
- Walls, edges and bends over 50° turn it around. It is kinematic with velocity zeroed every step, so knockback and
  explosions cannot carry it off its surface (`Heavy = true`).

**Stilkin hide spots (MuckmanBase)**
- Nodes are the spawn point plus water-surface points. Nodes inside terrain are skipped.
- A hidden body has `simulated = false`: no hurtbox and no contact.
- Every engage path ends in `Retreat`, which re-hides it, and a landing timeout returns it home.
- Battle Stilkin are hidden for about 3 s per cycle, well under GroalBattle's 20 s unreachable kill.

**Muckroach**
- Every loop yields.
- It stops at once when turning at a ledge.
- The leap has a 3 s cap.

## Remaining risks

- **Release during a scene transition.** Scene unload or quit-to-menu destroys a grip owner while it holds the hero. The
  restore then calls `RegainControl` during HK's own transition. This is harmless in practice, because HK relinquishes
  control again when it enters the next scene, but it is not provable without running the game.
- **Miremite placement.** The pack stores no rotation, so the Miremite takes the nearest surface within 3 u. A floor
  spawn less than ~1.25 u from a wall can attach to the wall.
- **Miremite in a tiny gap.** Where neither direction is crawlable (a ledge shorter than the body), it flips facing every
  physics step and stays in place. This is a visual flicker only.
- **Final parry without a lock.** When the parry starts while the hero is not free (for example mid Desolate Dive, which
  relinquishes control), the QTE runs without a lock, so pressing Cast also casts a spell. Phantom ignores that spell
  (`inFinalParry`).
- **Stale holder.** If a grip owner were ever destroyed without `OnDisable`/`OnDestroy` running, the static Holder would
  stay set and block further grabs. Both Groal's grab and the pollywog grab would then just fail, which is safe; the hero
  is not affected. Unity always runs those callbacks for active components, so I added no self-heal.
