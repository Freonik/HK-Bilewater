# Visuals and sound effects (agent VISUALS+SFX)

Files: `extractor/bwx/sprites.py` (`enrich_level`), `extractor/bwx/audio.py` (actor sounds), `extractor/bwx/actors.py`
(`add_sounds`, `export_actor(..., sounds=True)`), `mod/src/Pack/PackModel.Visuals.cs`, `mod/src/World/Visuals.cs`,
`mod/src/Actors/Sfx.cs`. Tests: `tests/extractor/test_bwx_visuals.py`, `tests/extractor/test_bwx_sfx.py`.
Nothing here works until the hooks in `docs/CONTRACT_REQUESTS.md` ("VISUALS+SFX") are applied.

## 1. Sound effects

### Pack
`actors/<Actor>/sfx/<key>.wav` (PCM16) and `actor.json` → `"sounds": {"<key>": "sfx/<key>.wav", ...}` (optional field
`ActorData.Sounds`). Written by `export_actor` for every enemy/boss actor that has an animation library.

How clips are found (best effort, `audio.collect_actor_clips`): every AudioClip reachable by PPtr from the components of
the enemy object and its children: `AudioSource.m_audioClip`, PlayMakerFSM action parameters/variables, Silksong
`AudioEvent`/`AudioEventRandom` fields, `HealthManager` fields, and ScriptableObject sound tables
(`RandomAudioClipTable.clips[].Clip`) one level deep. Each clip carries a context: node name, script, field names,
FSM state names and table names. The key is chosen from the clip name first, then the context from innermost
outwards (words are split at `_`, digits and camelCase):

| key | matched words (regex, case-insensitive) |
|---|---|
| `death` | death, die, dying, dead, kill(ed), burst, explode, pop |
| `roar` | roar, scream, shriek, shout, yell, howl, battle cry, taunt |
| `spit` | spit, vomit, puke, shoot, shot, fire(ball), projectile, bullet, blob, glob |
| `hit` | hit, hurt, damage, pain, impact, stun, flinch, invincible, block |
| `attack` | attack, slash, swipe, lunge, charge, bite, strike, stab, swing, slam, smash, dive, pounce, grab, swallow, suck |
| `jump` | jump, leap, hop, launch |
| `land` | land(ing), thud |
| `splash` | splash, swim, water, submerge, emerge, surface, bubble, plop |
| `step` | step, foot, walk, run, crawl, scuttle |
| `alert` | alert, notice, startle, wake, spot |
| `idle` | idle, ambient, buzz, loop, fly, wing, flap, hum, breath, growl, chatter |

Up to 4 variants per key (`death`, `death_2`, `death_3`, `death_4`); clips that match nothing keep a key made from
the clip name (lower case, `[a-z0-9_]`). At most 16 sounds per actor, clips longer than 12 s are skipped (music or
ambience). Decoding uses UnityPy/FMOD like the music; failures are warnings. **The keys are guesses from names:
check `extract_log.txt` ("N sounds: ...") per actor.**

### Mod API (`Bilewater.Actors.Sfx`, self-contained in `Actors/`)
```csharp
AudioSource Sfx.Play(string actorName, string key, Vector3 pos, float volume = 1f);   // random variant of key / key_N
AudioSource Sfx.PlayPitched(string actorName, string key, Vector3 pos, float volume, float pitchMin, float pitchMax);
AudioSource Sfx.PlayAny(string actorName, Vector3 pos, float volume, params string[] keys); // first key the actor has
bool Sfx.Has(string actorName, string key);
void Sfx.StopAll();  void Sfx.ClearCache();  bool Sfx.Enabled;  float Sfx.Volume;
```
Missing actor/key → returns null silently (packs without sounds stay quiet). Lazy: `actor.json` is read on the first
call per actor, each WAV on first use, then cached. 16 pooled 3D AudioSources (DontDestroyOnLoad; oldest is reused)
with ItemChanger's proven settings (spatialBlend 1, linear rolloff 39..50, so full volume on screen and fading off
screen), routed to HK's **"Actors" AudioMixerGroup** (found with `Resources.FindObjectsOfTypeAll<AudioMixerGroup>()`,
as ItemChanger does): HK's Sound volume slider and the pause snapshot apply automatically. If the group is missing,
the volume is multiplied by `GameManager.instance.gameSettings.masterVolume/10 * soundVolume/10` instead.

### Integration (to be added by the enemy/boss owners; nothing was edited)
Generic, covers every enemy and Groal (in `Actors/EnemyBase.cs`, contract file - lead):
```csharp
// EnemyBase.Hit, right after `OnHit(hit, dmg);`
Sfx.PlayPitched(gameObject.name, "hit", transform.position, 1f, 0.9f, 1.1f);
// EnemyBase.Kill, right before `OnDeath();`
Sfx.Play(gameObject.name, "death", transform.position);
```
(`EnemyBase.Create` names the GameObject after the actor, so `gameObject.name` is the actor name.)

Per enemy (one line each, at the start of the attack, i.e. right after the named `Anim.Play`):

| file | after | line to add |
|---|---|---|
| `Enemies/Stilkin.cs` | `Anim.Play(true, ClipSpit);` | `Sfx.PlayAny(ActorName, transform.position, 1f, "spit", "attack");` |
| `Enemies/StilkinTrapper.cs` | `Anim.Play(true, ClipThrow);` | `Sfx.PlayAny(ActorName, transform.position, 1f, "spit", "attack");` |
| `Enemies/MuckmanBase.cs` | `Anim.Play(true, ClipJump);` / `ClipLand` / `ClipDive` | `Sfx.Play(gameObject.name, "jump", transform.position);` / `"land"` / `"splash"` |
| `Enemies/SwampSquit.cs` | `Anim.Play(true, ClipStartle);` / `ClipStab` | `Sfx.Play(ActorName, "alert", transform.position);` / `Sfx.Play(ActorName, "attack", transform.position);` |
| `Enemies/Bloatroach.cs` | `Anim.Play(true, ClipBelch);` | `Sfx.PlayAny(ActorName, transform.position, 1f, "spit", "attack");` |
| `Enemies/Slubberlug.cs` | `Anim.Play(true, ClipLeapOut);` / `ClipSplash` | `Sfx.PlayAny(ActorName, transform.position, 1f, "jump", "splash");` / `Sfx.Play(ActorName, "splash", transform.position);` |
| `Enemies/MothleafLagnia.cs` | `Anim.Play(true, ClipDartUp);` | `Sfx.PlayAny(ActorName, transform.position, 1f, "attack", "alert");` |
| `Enemies/Crawlers.cs` (Miremite/Muckroach) | `Anim.Play(ClipWalk);` (optional) | `Sfx.Play(gameObject.name, "step", transform.position, 0.5f);` |
| `Boss/Groal.cs` | `Anim.Play(true, "Roar", ...)` (both) | `Sfx.Play(ActorName, "roar", transform.position);` |
| `Boss/Groal.cs` | `Anim.Play(true, "Spit")`, `"Spit Hornet"`, `"Fireball Shoot"` | `Sfx.PlayAny(ActorName, transform.position, 1f, "spit", "attack");` |
| `Boss/Groal.cs` | `Anim.Play("Suck");` / `"Swallow"` | `Sfx.PlayAny(ActorName, transform.position, 1f, "attack");` |
| `Boss/Groal.cs` | `Anim.Play(true, "Dive", ...)` | `Sfx.PlayAny(ActorName, transform.position, 1f, "splash", "attack");` |

Add `using Bilewater.Actors;` where needed (the enemy/boss files already use it for `EnemyBase`). Looping idle buzz
(Squit wings) is optional: `Sfx.Play(...)` returns the AudioSource; set `loop` only on a source you then `Stop()`.

## 2. Draw order (HK-safe sortingOrder)

Silksong sorts sprites by sorting layer, then order in layer, then depth (far to near); HK's own scenery sits on the
Default layer, order 0, sorted by z, and the mod's enemies/projectiles use Default 8..12. Copying Silksong's orders
verbatim can draw background art over the hero (order 5 beats the hero's 0) or hide foreground art behind it.

Rule (`sprites.sort_band` / `Visuals.IsFront`, identical):
1. sorting layer name with a background word (`bg`, `background`, `behind`, `far`, `sky`; words separated by any
   non-letter, e.g. `Far BG 2`, `BG2`, `BG_Dressing`) and no foreground word → **back**;
2. sorting layer name with a foreground word (`fg`, `foreground`, `front`, `over`, `overlay`, `vignette`, `hud`)
   → **front** (`Far FG` is front);
3. otherwise by depth: `z < -0.05` → **front**, else **back** (the gameplay plane counts as back).

Inside each band the keys (Silksong sorting-layer index, order in layer) are densely ranked, so Silksong's relative
order is kept and equal keys fall back to HK's z sorting, exactly as in Unity. Exported as `hkOrder` (back: -1 nearest
the hero ... -N furthest; front: 1 ... N; clamped to ±29000). The mod maps:
- back → Default layer, `sortingOrder = -100 + hkOrder` (≤ -101: below the hero 0, enemies 10, the Waterways door -1);
- front → `sortingOrder = max(12, heroOrder) + 100 + hkOrder - 1` on the hero's sorting layer if that ranks above
  Default, else Default (always above hero, enemies and projectiles).

Old packs without `hkOrder`: the mod computes the same rule at run time (layer rank guessed from HK's layer names).
`GlobalSettings.UseSortingLayers = true` (experimental) leaves RoomBuilder's orders untouched.

## 3. Depth parallax and camera-following sprites

Research (Silksong 1.0.30000 reference assembly from the public `Silksong.GameLibs` NuGet package, 3DSilksong's
renderer): Silksong has **no per-sprite parallax factor component**. Parallax comes from depth: the perspective
camera, 38.1 units in front of the gameplay plane, makes a sprite at depth z scroll at `38.1 / (38.1 + z)` - the
same as HK's camera. Since the pack keeps z, HK reproduces it with no extra data. Scripts found that move art with
the camera: `FollowCamera` (`followX/offsetX/followY/offsetY`, `clampToRange xRange/yRange`, `clampToCollider`),
PlayMaker `CameraFollowInState`/`CameraFollowYInState`, and `KeepWorldPosScreenDepth` (render-depth trick, same
on-screen position). `ParallaxSorter` (sortingLayers/layerDepths) is an editor tool: in HK its Awake only sets a flag.

Exported for sprites under an enabled `FollowCamera`: `parallax [fx, fy]` (1 on followed axes), `parallaxAnchor`
(camera centre at which the sprite is at its x/y: follower position - offset, in room coordinates) and, with
`clampToRange`, `parallaxRange [minDx, maxDx, minDy, maxDy]`. The mod moves those sprites to
`home + clamp((camera - anchor) * factor)` in `Camera.onPreCull` of `GameCameras.instance.mainCamera` (no one-frame
lag behind the camera). Not exported: `clampToCollider`, the PlayMaker actions, `KeepWorldPosScreenDepth`.

## 4. Sliced / tiled sprites

SpriteRenderer `m_DrawMode` 1/2: `drawMode` `"sliced"`/`"tiled"`, `size` (`m_Size`, local units) and `border`
(`Sprite.m_Border` in PNG pixels, order left, bottom, right, top); the builder's stretch of `sx/sy` is undone.
`tk2dSlicedSprite`/`tk2dTiledSprite` (ported from HK's `tk2dSpriteGeomGen.SetSlicedSpriteGeom`): size =
`_dimensions * texelSize`, pivot from `_anchor` (anchor % 3 = left/centre/right, anchor / 3 = lower/middle/upper, half
offsets truncated to whole pixels), border = `borderLeft/Bottom/Right/Top` (fractions of the sprite quad) × PNG size.
Skipped (kept stretched / plain) when the PNG canvas had to grow for an outside pivot, because the border would no
longer match the pixels. Mod: a bordered copy of the loaded sprite (`Sprite.Create(..., SpriteMeshType.FullRect,
border)`, destroyed with the room), `SpriteRenderer.drawMode = Sliced/Tiled` (tile mode Continuous) and `.size`.
`_borderOnly` and adaptive tiling are not reproduced.
