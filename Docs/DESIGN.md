# Design

**1942-style shooter grown into a bullet hell**, on **Unity ECS + Jobs + Burst** for everything
that exists in the thousands.

## Why ECS

| | GameObject per bullet | ECS |
|---|---|---|
| Per-object cost | `Update()` + transform sync + physics | none — batched jobs over packed chunks |
| Cores used | 1 | all on desktop (Burst jobs), 1 on web |
| Spawn / despawn | GC pressure | zero managed allocation |
| Draw | batching best-effort | one instanced call per material |

Measured in [PERFORMANCE.md](PERFORMANCE.md): classic GameObjects take **1,484 ms** per frame at 12,700 objects, ECS + Burst + jobs **1.4 ms**.

## Architecture

```mermaid
flowchart LR
    subgraph Flow["Flow / UI · MonoBehaviour + uGUI"]
        Boot[GameLoader + loading screen]
        HUD[HUD + result dialog]
        Scores[High scores]
    end

    subgraph Sim["Simulation · Entities + Jobs + Burst"]
        Systems[Systems]
        State[(GameState singleton)]
        Request[(RestartRequest entity)]
    end

    Render[Instanced sprite renderer · URP]

    Systems --> State
    State -->|read by bridge, on change| HUD
    HUD -->|start / play again| Request
    Request --> Systems
    Systems --> Render
    HUD --> Scores
    Boot -->|loads| Sim
```

**Rule:** ECS for the many, MonoBehaviours for the one. UI only reads the simulation; its one write is a `RestartRequest` entity.

## Frame pipeline

```mermaid
flowchart LR
    Input[Input, per frame] --> PMove[Player move]
    Spawn[Emitters + spawner + enemy motion] --> Motion[Movement + cull]
    PMove --> Motion
    Motion --> Pick[Pickups: collect, age]
    Pick --> Hit[Collision + damage]
    Hit --> Drop[Drops]
    Hit --> Life[Player life]
    Life --> Grid[Grid]
    Life --> Lvl[Weapon level]
    Pick --> Lvl
    Lvl --> Fire[Player weapon]
    Life --> Rules[Round rules]
    Drop --> Death[DeathSystem, last]
    Fire --> Death
    Grid --> Death
    Rules --> Death
    Death --> ECB[(Fixed-step command buffer)]
```

Fixed step, all Burst jobs. Spawns and deaths share **one** structural-change point: the fixed-step command buffer. A heal lands before the step's hits, and the gun fires after the weapon level updates, so a pickup or a lost life changes it on the same step.

## Death: mark, then destroy once

| Step | Who | How |
|---|---|---|
| Mark | collision, cull, damage | enable the `Dead` tag (no structural change, idempotent) |
| Destroy | `DeathSystem` only | one batched `DestroyEntity(query)` at playback |

Why: an ECB destroy of an already-destroyed entity throws. A bullet can hit **and** leave the screen in one step.

## Collision: spatial hash

```mermaid
flowchart LR
    E[Enemies, dozens] -->|hash to 2-unit cells| G[(Grid: cell to enemies)]
    B[Player bullets, thousands] -->|read own cell + 8 neighbours| G
    G --> C{Circle overlap?}
    C -->|yes| Q[(Hit queue)]
    X[Enemy bullets + enemy bodies] -->|vs the one player| Q
    Q --> A[ApplyHits, single job]
```

| Choice | Why |
|---|---|
| Hash the **targets**, bullets query | bullets only read, so thousands run in parallel with no write races |
| Queue hits, apply in one job | each kill scores once; damage never races |
| Enemy bullets test the player directly | one target, no grid needed |
| Hitboxes smaller than sprites | bullet-hell fairness (player core 0.12) |
| No Unity Physics | 3D and overkill for circles on a plane |

## HUD

```mermaid
flowchart LR
    S[(GameState + player Health)] -->|read once per frame| P[HudPresenter]
    P -->|Apply| M[HudModel]
    M -->|PropertyChanged, only on change| V[HudView, uGUI]
    V --> W[TMP text, fill bar, life icons, blink]
```

| Layer | Knows about | Tech |
|---|---|---|
| `HudPresenter` | ECS (reads only) + the model | MonoBehaviour |
| `HudModel` | nothing: plain C#, `INotifyPropertyChanged` | .NET only, unit-tested |
| `HudView` | the model + its widgets | uGUI, TextMeshPro |

| Choice | Why |
|---|---|
| uGUI + TextMeshPro | the production UI stack for mobile live games |
| Model has no UI types | swapping UI Toolkit → uGUI changed only the view; the model's logic and tests stayed |
| Canvas scales with height, 540×960 reference | same HUD size inside the 9:16 column |
| Canvas in Screen Space - Camera | it fills the camera's portrait viewport, and the game's Bloom lights it too |
| Glow by brightness: `UIGlow` / `Orbitron SDF Glow` materials (×5 / ×3 HDR) | frames, bars and headings bloom like the ships; body text stays crisp. No per-colour materials |
| Orbitron font (OFL) | geometric, matches the vector art |
| Blink via `CanvasRenderer.SetAlpha` | no canvas mesh rebuild per blink |

## Game flow

```mermaid
stateDiagram-v2
    [*] --> Loading
    Loading --> Ready: subscene + HUD loaded
    Ready --> Playing: loader posts RestartRequest
    Playing --> GameOver: lives = 0
    Playing --> Victory: win conditions met
    GameOver --> Playing: play again
    Victory --> Playing: play again
```

`Ready` is the baked starting phase: the world exists but nothing simulates until the loader starts the round.

## Explosions and screen shake

```mermaid
flowchart LR
    Kill[ApplyHitsJob: kill, or a hit's smaller burst] --> Events[(ExplosionEvent buffer)]
    Life[PlayerLifeSystem: life lost] --> Events
    Events --> Explode[ExplosionSystem job]
    Explode -->|ring of sparks| Sparks[Spark entities]
    Explode -->|+ trauma| Shake[(ScreenShake)]
    Sparks --> SparkSys[SparkSystem: move, drag, shrink, destroy]
    Shake --> Cam[CameraShake: offset and roll by trauma squared]
```

| Choice | Why |
|---|---|
| Events only from hits, kills and lost lives | culled enemies leave quietly; stress mode resolves no hits, so benchmarks stay clean |
| A hit that doesn't kill reuses the event: `Explosion.Hit()`, fewer and slower sparks | one path for every burst; the target's own sparks, so a hit reads in the victim's colour |
| `ExplosionSystem` is a scheduled job, outside the gameplay group, after the grid | reading events never stalls the main thread; it only consumes events, so running every step is safe |
| Death scars: a dying enemy (shot or waved) posts a `ScarMark`; `GridScarSystem` maps its outline (traced vertex lines, `DeathScar` blob) into the grid's mesh space exactly as drawn that frame (the displaced triangle under each point, blended by barycentric weights) and paints it into a render texture in mesh space (16 texels a square, scrolling with the grid's wraps); the grid's triangle surface shows it through the mesh-space Bayer cells while a fade pass lowers it over 2/3 s (everything the shockwave touches is painted at 1.5 strength, so it lasts 1.5x). Enemy bullets it clears leave their ring, pickups it crosses are stamped once and stay collectible, and a collected pickup stamps its outline at the usual strength; bullet scars queue from the parallel clear job, and at most 512 marks land per step. Segments off the grid are skipped (the map repeats vertically, so a kill above the screen would alias onto a visible row). With no scar alive, the fade and the surface are skipped | a shape is glued to its patch of grid: it bends with later ripples and keeps the stretch it was mapped with; it dissolves cell by cell, and a new death repaints at full strength |
| Showcase (`-showcase <folder>`, Windows player only): `ShowcaseDirector` stages a veteran's run (about 500,000 points, round 46): the spawner is frozen and `ShowcaseWaves` formations open calm (up to 6 alive, one every 1.8 s), surge 7.5 s into the take and refill to 16 after the shockwave, kills drop pickups often, and a steering autopilot holds the bottom, weaving through predicted bullet paths and darting up for pickups; camera shake is held low, and ends on a lost life's shockwave, capturing frames at a fixed 60 fps (`captureFramerate`) and the mix through `AudioRenderer`; `Tools/record-showcase.sh` encodes the 20 s MP4 | a filming rig, not gameplay: it writes simulation state directly (input, health, shield, score, spawner, drops, shake), the one exception to the UI's request-entity rule, and never runs in the editor or WebGL |
| Board-clearing shockwave on a lost life (from the wreck) and on continuing (from the ship): `ShockwaveSystem` grows one ring; enemies and enemy bullets it reaches are marked Dead, enemies burst in their own sparks, no score, no shake; the grid is shoved along the ring; `ShockwaveRenderSystem` draws the ring (one line mesh, fading) | the wave front is visible and is exactly what kills; chunks skip in one check while no wave runs |
| Sparks carry their own velocity and run outside the gameplay group | a final death plays out over the result screen instead of freezing |
| Sparks draw with `LunarDeploy/DitheredSprite`: pixels kept or dropped by a Bayer pattern that lives in the warped grid's space (one uniform tiling, 8 cells per grid square), looked up by inverting the warp per corner (`_GridWarpTex`, written by `GridRenderSystem`) and interpolated across the quad; the quads ride the displacement too; player sparks tinted the ship's cyan | smoke reads as painted on the rippling grid, bending and scrolling with it; see-through without blending order issues; falls back to screen-space cells without a grid |
| Trails: `TrailSystem` sheds the entity's own sparks every `Spacing` units travelled, laid along the step's path and kicked backward; from `Offset` (the ship's exhaust); a change of velocity adds `Kick` sparks per unit/s; `Heat` builds over `RampSeconds` with speed plus velocity change and scales it all | Geometry Wars flair from the existing spark path, one colour per entity; a tap leaves a wisp, hard flying a full plume, idle is quiet; a spawn or respawn jump leaves no streak |
| Shake = trauma², Perlin noise, decaying | small hits barely register, big ones stack; the camera only reads the value |

## Sound

| Choice | Why |
|---|---|
| `SoundCues` on the HUD reads what the simulation already exposes: the popup ring (kills, heals, power), `GameState` + player health (hits, lost lives, results), the fire input | no audio code in the simulation, no new events; the UI still never writes back |
| Pure `CueRules` decides cues from two snapshots, reads the popup ring past a cursor (`NewCues`) and paces repeats (`Throttle`) | "a lost life is one boom, not also a hit" and "restart is silent" are unit-tested |
| Shots and kills round-robin over 6 voices (kills throttled to 40 ms, shots to 0.12 s); one-off cues get 2 voices of their own; pitch jitter; clips preloaded and awaited by the loader | a wave dying at once is one crunch, never cutting off a lost life or a power-up; the first sound plays on time |
| Music follows the player's flow (`MusicFlow`, pure): kills raise it, the weapon level floors it, hits knock it down, a lost life keeps a third, it drains when idle; volume follows it, the tempo edges up at the top, a hit dips the pitch, game over is a tape stop | one mixed track, so volume and playback rate are the levers (WebGL audio has no mixer effects or filters; its pitch is playback rate); pitch only for moments, so it never drifts out of tune |
| Shockwave flanger: a second copy of the track at the music's level (started with `PlayScheduled`, in step to the sample), its delay swept from 0.3 to 10 ms by the ring's progress (a playback-rate change) with a decaying train of 4 swells riding it, like a ripple's rings, plus copies at 2x and 3x the delay (0.7, 0.49: a feedback loop's first echoes), fading over the ring's last quarter | WebGL audio has no effects, but a signal plus a slightly delayed copy is exactly a flanger; driven by the ring, the whoosh ripples out with the wave |
| Enemies the shockwave destroys pop (`GameState.WaveKills`, at most every 70 ms) with the kill crunch lowered by the ring's progress (a stylised Doppler, to 0.7 at its reach) and 2 echoes 140 ms apart, each quieter and lower, on their own voices | the wave rolls away audibly and its explosions trail off; before, they were silent (no score, no popup) |
| The track is its own Addressable (`Audio/Music`, default group), loaded after the round starts, looping | the start never waits on ~3 MB of music |
| Start menu: the result dialog with the top 5, MUSIC and SFX sliders (saved in PlayerPrefs) and START | START is also the tap browsers need before audio plays; `-benchmark` skips it |
| A bullet that hits an enemy without killing it bumps `GameState.EnemyHits`; the cues play a chip of the kill sound (its first 70 ms, pitched up, fast fade) quietly, at most every 60 ms, on the shared shot/kill voices | a hit sounds like a smaller kill, so the kill reads as its finish; the simulation stays audio-free |
| Effects synthesized by a script (`Assets/Art/Audio`) | like the sprites: consistent, no licensing, tiny |

## Pickups and weapon levels

```mermaid
flowchart LR
    Kill[Enemy killed: Dead + health <= 0] --> Drop[DropSystem: roll Drop chances]
    Drop -->|ECB| Pickup[Pickup entity: falls, flashes, expires]
    Pickup --> Collect[PickupSystem: touches player?]
    Collect -->|Health| Heal[heal up to Max]
    Collect -->|Power| Level[(WeaponLevel.Level + 1)]
    Life[PlayerLifeSystem: life lost] -->|Level - 1| Level
    Level --> Apply[WeaponLevelSystem: on change, copy level stats into Weapon]
```

| Choice | Why |
|---|---|
| Kill vs. cull by health | both set `Dead`; only a kill leaves health at or below zero, so enemies flying off never drop |
| Per-enemy random stream (`hash(seed, entity)`); one small single-threaded job | rolls are independent of iteration order; the job is single-threaded because the power-drop cooldown is one shared gate. Unlike spawns, drops don't replay from a seed |
| Health drops cap at `MaxHealthPickups` (3; 0 = no cap) on the board: a small job counts them first, and the drop job counts its own | healing can't pile up on a busy board |
| Drop pity (`DropPity`): health chances rise by up to `HealthPity` (15%) of themselves with the health missing across every life; power chances by up to `PowerPity` (30%) with how far the gun trails a pace that expects max power after `PowerPaceRounds` (10) rounds; health keeps first claim on the roll | self-balancing: a struggling player gets more of what they lack, a strong one gets nothing extra. Power still waits out its cooldown, so its pity speeds the next upgrade only once the cooldown has passed |
| Spawn scaling by power: each round rolls a multiplier in [1, cap], cap rising evenly from 1 (starting gun) to `MaxMultiplier` (3, max power); the round holds `EnemiesPerRound` x multiplier enemies, spread over the same ticks with a fractional carry (2.7x spawns 2, 3, 3, 2, ...), each drawing its own type and lane | a stronger gun meets a denser board; rolled so rounds vary, spread to the decimal so the scaling never jumps. At a cap of 1 nothing is drawn, so seeds replay as before |
| Level stats copied only when the level changes | anything that sets `Weapon` directly (the benchmark) keeps its values |
| Pickups reuse `Velocity`, `Dead`, `SpriteHidden` and the popup ring | falling, culling, flashing and "+1" / "POWER n" labels come for free |
| Chances on `DropAuthoring`, levels on `WeaponAuthoring`, lifetime and fall speed on `PickupAuthoring` | tuned in the Inspector |

## Enemy body language

| Shape | `EnemyMotionMode` | Reads as |
|---|---|---|
| Kite (Scout) | FacePlayer: turns toward the player | "it's aiming at me" |
| Pinwheel (Gunship) | Spin | matches its spiral volleys |
| Square (Turret) | Pulse: scale breathes | a charging turret |

| Choice | Why |
|---|---|
| Rotation and scale only | collision stays a circle; paths and hitboxes don't change |
| Fire pulse from `Emitter.SinceFired` | the emitter records a fact; the look (kick size, fade) is tuned per prefab on `EnemyAuthoring` |
| Bullets take their shooter's colour | one prefab + material per enemy; three instanced batches instead of one |
| Player blinks while invulnerable: enableable `SpriteHidden` | the renderer's query skips it; toggling costs no structural change. Shown whenever the round isn't playing |

## Warping grid

```mermaid
flowchart LR
    Ev[(ExplosionEvent)] --> Impulse
    Ship[Player position] --> Impulse
    subgraph GridSystem[GridSystem, in the gameplay group]
        Impulse[Impulse job] --> Spring[Spring job] --> Move[Move job]
    end
    Move --> Buffers[(GridDisplacement, GridVelocity)]
    Buffers --> Render[GridRenderSystem: one line mesh, brighter where stretched]
```

| Choice | Why |
|---|---|
| Spring-mass points (about 1,000), three parallel Burst jobs | real overshoot and travelling waves, the Geometry Wars look; an overdamped field only dents |
| Displacement and velocity in separate buffers | the spring job reads one and writes the other: no data races across threads |
| Freezes when the round is over | the whole scene holds still behind the result dialog |
| Scrolls down, and shifts rows on wrap | 1942's vertical flight; ripples ride the scroll instead of jumping |
| One line mesh, vertex brightness from displacement, additive HDR shader | one draw call; ripples glow through Bloom; WebGL 2 safe |
| Bullets nudge the four points around them (bilinear), in one Burst job | the grid ripples along bullet streams; a few operations per bullet, so tens of thousands stay under a millisecond |
| Player bullets push `PlayerBulletGrowth`^weapon level harder, set once per chunk | every power-up visibly deepens the warp; no per-bullet cost |
| Every number on `GridAuthoring` (mesh, springs, explosion push, bullets, wake, glow) | tuned in the Inspector, live with the subscene open in play mode |
| Lines take the colour of what is above them: `GlowCapture` renders the sprites into a small HDR texture with mips, the grid shader samples it (mip level = radius) | automatic for anything drawn; cost does not grow with the bullet count (one extra low-res draw of the sprites) |

## Win conditions (editor-configurable)

```mermaid
classDiagram
    class LevelRules {
        <<ScriptableObject>>
        startingLives
        winMode : Any or All
        winConditions : list of Kind + Target + GrowthPerWin
        scoreBonusPerRound
        scoreStep
        powerDropCooldown
    }
    class WinConditionKind {
        <<enum>>
        SurviveSeconds
        ReachScore
        DestroyEnemies
        ClearRounds
    }
    LevelRules --> WinConditionKind
```

| Piece | Role |
|---|---|
| `Level01.asset` | designers add conditions in the default inspector: a kind, a target and its growth per win |
| Baker | asset → `GameState`, `InitialGameState`, `WinRules`; the conditions are copied as-is into a `WinConditionElement` buffer |
| `GameRulesSystem` | adds elapsed time; `WinConditions.AreMet` → `Victory` (game over in the same step wins) |
| Rounds | spawner: spawn N → wait until the field is clear → break → next round: +2 enemies (cap 30), 12% faster (floor 0.35 s) |
| Flank waves | from round 2, a growing share of enemies (+10% a round, up to 50%) enters from a side edge at mid-height, angled inward and down (`SpawnLanes`, tuned on `EnemySpawnerAuthoring`). A wide fan parked at the bottom centre no longer covers every entry. Off under stress, and round 1 replays the same seed |
| Endless progression | target = `Target + GrowthPerWin × wins` (rounds 5 → 10 → 15). Wins are saved with the high scores and passed in on `RestartRequest`; losing keeps the target |
| Deeper rounds pay more | kill score × (1 + rounds cleared × `scoreBonusPerRound`), so the score condition races the round count |
| Score labels | kills, heals and power-ups append `ScorePopup` to a 32-entry ring. The HUD labels (pool of 24: pop, drift, fade) and the sound cues each keep their own `Sequence` cursor and never write back |

New condition = one `WinConditionKind` value + one case in `WinConditions.Progress`.

## Play again

```mermaid
sequenceDiagram
    participant UI as HUD (button or Enter)
    participant R as RestartSystem
    participant W as ECS world
    UI->>W: create RestartRequest entity
    R->>W: destroy enemies, bullets, sparks, pickups
    R->>W: GameState = InitialGameState, spawner = initial
    R->>W: player health, position, i-frames, lean, weapon level reset
    R->>W: consume request
```

No scene reload: the round resets in one frame. The UI's only write into the simulation is that request.

## High scores

```mermaid
flowchart LR
    P[HudPresenter] -->|Apply returns true once, when the round ends| H[HighScores]
    H -->|JSON| S[(IHighScoreStorage: PlayerPrefs)]
    H -->|board + new rank| M[HudModel]
    M --> V[HI label + board in the result dialog]
```

| Choice | Why |
|---|---|
| Top 5, highest first; a tie ranks below the older score | fits the dialog; first to reach a score keeps it |
| PlayerPrefs, not a file in `persistentDataPath` | IndexedDB on WebGL with no manual filesystem sync |
| Plain C# with a PlayerPrefs key | ranking, persistence and corrupt-data rules unit-tested under their own key |
| Corrupt or missing data → empty board + warning | a bad save never breaks the game |
| `HI` shows max(saved best, live score) | beating the record is visible mid-round |

## Async loading

```mermaid
sequenceDiagram
    participant L as GameLoader
    participant A as Addressables
    participant S as Gameplay subscene
    participant W as ECS world
    L->>A: InstantiateAsync("UI/Hud")
    L->>S: LoadSceneAsync (auto-load off)
    loop every frame until all done
        A-->>L: PercentComplete
        S-->>L: streaming state
        A-->>L: HUD sound clips loaded (after the HUD)
        L->>L: weighted progress bar
    end
    L->>W: RestartRequest (Ready → Playing)
    L->>L: hide loading screen
```

| Choice | Why |
|---|---|
| HUD is an Addressable (`UI/Hud`, LZ4, built with the player) | loaded, not scene-referenced; released on destroy |
| Subscene `AutoLoadScene` off | the loader owns when gameplay streams in; still packed into builds |
| Wait for the HUD's sound clips (`SoundCues.LoadClips`) before starting | WebGL decodes audio asynchronously after the bundle loads; starting earlier opens the round in silence |
| Browser audio still locked after loading → start screen: the HUD's result dialog with the title, "tap to start" and the top 5 (it's already loaded; `WebAudioUnlock.jslib` resumes on `touchend`/`pointerup`/`click`/`keydown`) | Unity only resumes on `touchstart`, which mobile browsers don't count as activation: a player dragging straight in stayed silent until the first finger lift |
| Poll with `Awaitable.NextFrameAsync` | `WaitForCompletion` throws on WebGL |
| Progress is weighted and never goes backwards; any failure throws | one error path to the loading screen |
| Victory → CONTINUE: `ContinueSystem` keeps score, lives, weapon and rounds, raises the level (targets grow) and restarts every objective from `LevelStart*`; one high-score row per run | a win is a checkpoint, not an ending |
| Lives are stacked health bars: a heal past full starts the next life with the rest (a third per pickup), its icon pops; the bar always shows the top life | nothing hidden to explain: the bar is the meter |
| Start = the play-again path | one reset code path; the loader's only write into the sim |
| Failure shows on the loading screen | never a silent frozen frame |

## Feature map

| Feature | Where |
|---|---|
| Player, enemies, bullets | ECS simulation |
| HUD: score, lives | uGUI + TextMeshPro, fed by `HudModel` |
| Keyboard control | Input System → `PlayerInput` singleton |
| Mouse / touch: drag to move, auto-fire while held | `PlayerInputSystem` (`Pointer`, relative drag) → `PlayerInput.Target`; keyboard wins |
| Game over + play again | HUD result dialog → `RestartRequest` → `RestartSystem` |
| Async assets | `GameLoader`: subscene streaming + Addressables HUD |
| Editor win conditions | `LevelRules` asset: kind, target and growth per win; any or all |
| Blinking health bar | pink + blinking at ≤ 1/3 health |
| High scores | `HighScores`: top 5, JSON in PlayerPrefs, shown on the result dialog |

## Rendering

```mermaid
flowchart LR
    Q[Entities with RenderSprite + LocalToWorld] -->|filter by material| B[Batch per material]
    B -->|copy LocalToWorld as Matrix4x4| M[(Matrix array)]
    M --> D[Graphics.RenderMeshInstanced]
```

Own renderer instead of Entities Graphics (no Web support). One quad mesh, one call per material,
WebGL 2 safe. Also runs in the editor world, so baked sprites show while editing.

**Neon look** (Geometry Wars style): each sprite is a white vector outline whose alpha carries a soft glow, tinted by an HDR material colour and drawn additively; URP Bloom (`NeonBloom` volume) turns the over-1.0 colours into glow. Additive blending needs no sorting, so the instanced batches stay one call per material.

**2D** is the game, not the renderer: a 2D project with an orthographic camera and everything on the XY plane.
Sprites are ECS quads rather than `SpriteRenderer`s, because a `SpriteRenderer` needs a GameObject per bullet
([PERFORMANCE.md](PERFORMANCE.md) measures what that costs).

## Platforms

| | Web (primary) | Windows |
|---|---|---|
| Build | WebGL **wasm32**, Gzip + decompression fallback | x64 |
| Burst | on: compiled to wasm, statically linked | on |
| Jobs | main thread | all cores |
| Window | portrait template, canvas locked 9:16 | 540×960, fixed |

Why wasm32: every browser runs it. Burst still compiles to it, so the web build runs the same Burst code, only on one thread.

## Portrait 9:16 everywhere

| Layer | How |
|---|---|
| Camera | `PortraitViewport` pillarboxes or letterboxes; a backdrop camera clears the bars black |
| Web page | `WebGLTemplates/Portrait`: canvas `min(100vw, 100vh·9/16)` |
| Desktop | fixed 540×960 window |

## Hosting

```mermaid
flowchart LR
    Src[Source repo] -->|lunardeploy_build_webgl| Out[Builds/WebGL]
    Out -->|Tools/publish-webgl.sh, build only| Pub[Pages repo: lunar-deploy]
    Pub --> Pages[GitHub Pages]
```

Each publish goes to `builds/<version>/` (last 3 kept); only `index.html` changes. Pages caches
files for 10 minutes, so a browser with a stale file still gets a complete older build, never a mix.

The Pages repo holds only the built game. Its page and window title is `ProjectSetup.PublicName`.

## Packages

ECS is core in Unity 6.6: Entities 6.6.0, Burst 2.0.0, URP 17.6.0 ship with the editor.
Registry: Input System 1.20.0, Addressables 2.10.3, Pipeline 0.7.0-exp.1 (CLI editor control).

Project settings and builds come from `[CliCommand]`s run through the official `unity` CLI. Scenes, prefabs and UI were generated by code in the first milestones and are now ordinary assets, edited in the editor.

## Tests

- **EditMode tests** on isolated Worlds: collision, patterns, win conditions, damage, stress.
- **PlayMode boot test**: `Game.unity` loads, the HUD arrives, the round is Playing.
