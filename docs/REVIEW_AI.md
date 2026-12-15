# Review: Enemies / Boss / Actors contract (REVIEW_AI)

Scope: `mod/src/Enemies/**`, `mod/src/Boss/**`, and the contract files `Actors/EnemyBase.cs`, `Projectile.cs`,
`SpriteAnimator.cs`, `ActorLibrary.cs`, `EnemyRegistry.cs`. I checked everything against the real HK 1.5.78
`Assembly-CSharp.dll` with `Inspect.exe --il` and against the decompiled `hkapi/HealthManager.cs`.
Build: `hkcsc.sh /tmp/bw/review_ai.dll $(find mod/src -name '*.cs')` gives 0 errors and 0 warnings.

## Verified (no change needed)

| Question | Evidence | Result |
|---|---|---|
| Do nail, spell and beam hits reach `EnemyBase.Hit`? | `TakeDamage` (PlayMaker action) calls `HitTaker.Hit(Target, hit, 3)`. `HitTaker.Hit` calls `GetComponent<IHitResponder>().Hit` on the object and on up to 3 parents. It checks no tag and needs no HealthManager. | OK. The responder sits on the collider's own GameObject. |
| Sharp Shadow (`DamageEnemies`) | `OnTriggerEnter2D` skips only layers 20, 9, 26 and 31 and tag "Geo". `DoDamage` then calls `HitTaker.Hit(..., 3)`. | OK. Layer 11 is accepted. Dead enemies (layer 26 CORPSE) are skipped. |
| Pogo and recoil | `NailSlash.orig_OnTriggerEnter2D`: for layer 11 (and 19, 17 when slashing down) it calls `RecoilLeft/Right/Down`, or `Bounce()` on a down slash, unless the target has an active `NonBouncer`. | OK. NailSlash pogoes on its own. The extra `hero.Bounce()` in `EnemyBase.Hit` does no harm, because `Bounce` returns early while `cState.bouncing` is set. |
| Trigger vs non-trigger | Hero attacks and HeroBox are triggers on a hero that has a Rigidbody2D. Groal's body is a kinematic trigger, the others are dynamic non-trigger. | Callbacks fire for both trigger-trigger and trigger-collider pairs. |
| DamageHero through HeroBox | `HeroBox.OnTriggerEnter2D/Stay2D` calls `CheckForDamage`. That reads the "damages_hero" FSM first, then `GetComponent<DamageHero>()` on the other collider's GameObject, and calls `TakeDamage`. | Works for both trigger and non-trigger layer-11 colliders (enemy roots, projectiles, explosions). |
| Time | All AI uses scaled `Time.time`, `deltaTime` and `WaitForSeconds`. `FreezeMoment` and the pause menu freeze it all consistently. The capture input is skipped at `timeScale == 0`. The heartbeat watchdog uses scaled time, so pausing cannot fire it. | OK |
| `RegainControl` / `RelinquishControl` | `RegainControl` only acts if `controlReqlinquished && !cState.dead`. `FinishedEnteringScene` never clears `controlReqlinquished`. | HeroGrip must, and does, always call `RegainControl`. Every step is wrapped in its own try. |
| Hero damage from chomps | `HeroController.TakeHealth` = `PlayerData.TakeHealth` + HUD event. Chomps stop at 1 mask, and the lethal Final Chomp uses `TakeDamage` after control is back. `NO_DAMAGE` (2) blocks hazards and enemies while she is swallowed. | OK. No frozen dead hero. |
| Invulnerable stuck true | It is set only by `SetHidden(true)` and `BurstOut`. Neither can be interrupted by `Run(Stun())`, because `stunAllowed` is false in Underwater, DiveUp and Entrance. `Kill` ignores it. | OK |

## Bugs fixed

1. **CRITICAL (contract, Actors/EnemyBase.cs): `Contact.enabled = false` never turned contact damage off.**
   - Evidence: `HeroBox::CheckForDamage` reads `DamageHero.damageDealt` and `hazardType` and never checks `enabled`. `HeroController.TakeDamage` returns at once when `damageAmount <= 0` (IL_000c). Vanilla `HealthManager.Die` sets `damageHero.damageDealt = 0` for this reason.
   - Effects:
     - Groal hurt the hero during the Great Inhale pull ("contact off" in the suck states).
     - He hurt her right after the spit.
     - Squits hurt during the fly-in path.
     - The Pollywog proxy had live damage, though it is hidden.
   - Fix: new contract component `ContactDamageGate`, added in `EnemyBase.Create`. In FixedUpdate (before the physics step that raises HeroBox callbacks) and LateUpdate it sets `damageDealt = enabled && !Dead && Time.time >= ContactSuppressedUntil ? ContactDamage : 0`. `Kill()` also zeroes `damageDealt`. The SpikeBallTrap and GroalExplosion now zero `damageDealt` when they switch off. Their collider is disabled too, so those two were already safe.
2. **CRITICAL (Enemies/MothleafLagnia.cs): the game could freeze.**
   - Cause: `Dart()` returns without yielding when the Lagnia is already at its top band. If the hero is within Alert Range, `rise` stays true, so `while(true)` spun without ever yielding.
   - Fix: `yield return null` after every Dart/Drift step.
3. **MAJOR (Boss/Groal.cs): contact damage on spit-out.**
   - Cause: the spit point is about 0.7 u outside the body trigger. That is inside HeroBox reach, and contact was re-enabled in the same step.
   - Fix: a new contract field `EnemyBase.ContactSuppressedUntil`. Every release path sets it to now + 0.75 s: normal spit, the `finally` block, `Run()` and the watchdog.
4. **MAJOR (Boss/GroalBattle.cs): the gauntlet could stall for up to 90 s.**
   - Causes: an unkillable `PollywogSpawnerProxy` in a pack wave, an enemy stuck in a wall or outside the room, or one hidden forever (for example a dormant Slubberlug).
   - Fix: the proxy is no longer tracked. Any wave enemy that stays hidden, outside the room or with its centre inside terrain for 20 s is killed. Battle Stilkin hide for about 3 s per cycle, so healthy enemies are never affected. Falling below y −5 still kills at once, and the 90 s wave timeout remains.
5. **MINOR (contract, EnemyBase): enemies that fell out of the world lived forever.**
   - Fix: `ContactDamageGate` kills an enemy below y −30 (geo set to 0) so `Died` fires. This affects non-gauntlet rooms and Groal's crew cap.
6. **MINOR (contract, EnemyBase.Hit): 0-damage hits dealt 1 damage.**
   - Fix: ignore `DamageDealt <= 0`, as vanilla `HealthManager.Hit` does.
7. **MINOR (contract, Projectile.cs, Enemies/Explosion.cs, GroalExplosion): bullets and blasts were pogo and recoil pads.**
   - Cause: NailSlash recoils or pogoes off any layer-11 collider without an active `NonBouncer`. Slashing into a Bloatroach stream pushed the Knight back on every droplet, and blasts with a 1.4–2.2 u radius gave free pogos.
   - Fix: `NonBouncer` added. Its constructor sets `active = true`. The glob stays tinkable.
8. **MINOR (Boss/HeroGrip.cs): restoring a dead hero played Idle over the death animation.**
   - Cause: restoring called `StartAnimationControl` and `AffectedByGravity(true)` on a dead hero. HK's `Die` stops animation control itself and `Respawn` starts it again.
   - Fix: both are skipped when `cState.dead`. `RegainControl` already does nothing then. The renderer, colliders and damage mode are still restored.

## Remaining risks (not fixable or not verifiable here)

- **Physics collision matrix.** It lives in the game's `globalgamemanagers` and could not be read. The code assumes the HK defaults: 9 vs 11 off (the Knight walks through enemies), 17/20 vs 11 on, 11 vs 8 on. HK's own hazards and `Hazards.cs` depend on the same assumption. If 11 vs 11 is on, enemies collide with each other, which is harmless.
- **The `damages_enemy` FSM trigger filter (tag or layer)** is not in the bundled FSM export. Layer 11 is what vanilla enemies use, so it should match. Glowing Womb hatchlings and Weaversong use their own detector FSMs; I could not check them.
- **Roar lock during a hazard death.** If the hero falls onto spikes during the 3.4 s roar, `EndRoarLock` calls `RegainControl` while HK's hazard respawn is still running. That gives input a moment early; it does not soft-lock.
- **Projectiles pass through the hero** (they expire only on terrain or after their lifetime). This is a gameplay difference, not a crash.
- The 0.05 s duplicate-hit filter in `EnemyBase.Hit` also drops genuinely separate hits that land within 0.05 s, such as a Flukenest burst. Vanilla's 0.2 s evasion is stricter, so I kept it.
