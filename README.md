# PlaytestAI

**ML-driven automated playtesting for Unity games, controllable by AI agents through MCP.**

Bots explore a 3D platformer level and record telemetry. ML models find bugs in that telemetry
(players getting stuck, falling through the world, physics glitches) and an MCP server lets an
AI agent such as Claude run playtests, ask "where do players get stuck?" and compare builds.
The same data trains in-game NPCs through imitation learning and reinforcement learning.

> Built entirely with AI coding agents. How that was done, and how quality was kept under
> control, is documented in [docs/ai-workflow.md](docs/ai-workflow.md).

## What it does

![Bots play the arena, then the findings appear on it](docs/img/demo_arena.gif)

*16 random bots on the test arena, then every finding from that 90 s run, drawn where the detectors
put it: all 8 planted bugs, and one false `missing_material` next to the real one.*

An AI agent runs all of this through MCP: `run_playtest` → `wait_for_run` → `find_bugs` →
`make_report`. A recorded session with real tool output:
[docs/demo-session.md](docs/demo-session.md).

| Bug type | How it is detected |
|---|---|
| Stuck spots | Bot keeps pushing input but stays within 2.5 m for 12 s (or two bots for 9 s each); DBSCAN by location |
| Invisible walls | Bot blocked where no visible geometry (exported render bounds) explains it (nor another bot, in runs where bots collide) |
| Fall-through | Bot drops through a drawn floor, out of the world or onto something below it; reported where it went through |
| Physics spikes | IsolationForest on speed / acceleration / vertical-speed features, ≥ 2 bots |
| Perf drops | Frame time regressed on per-cell bot occupancy (non-negative Lasso): *where* the lag comes from |
| Out of bounds | Bot leaves the play area (the arena's walls, or any scene's collider bounds); reported where it left |
| Broken mechanics | Rules over the game's own events (`PlaytestEvents.Log`): a pulled lever must open its door, unlocking must spend a key, health must stay within limits; agents can state their own rules (`check_rules`) |
| Wall clips | A bot's movement step passes through a visible wall from one side to the other (dash, teleport, fast movement) |
| Visual bugs | Missing material, holes in rendering, stretched textures: a classifier on bot screenshots, located in 3D from the camera rays |

Details and thresholds: [docs/bug-taxonomy.md](docs/bug-taxonomy.md).

### Measured, not eyeballed

The test level has **five gameplay bugs planted on purpose** (a pit you cannot jump out of, a floor patch
without a collider, an invisible wall, a jump pad with a 10× force typo, a zone that costs 6 ms
per frame per bot; three visual bugs are covered below). Their positions are written into the telemetry, and the detectors are scored
against them. Unity numbers are means over 5 seeds × 16 random bots × 120 s
(`playtest-ai benchmark`):

| Iteration | Recall | Precision | Findings / run | What changed |
|---|---|---|---|---|
| Phase 0 smoke test (1 run, 8 bots × 30 s) | 75% (3/4) | 30% | | first real Unity data |
| Phase 1 benchmark | 76% ± 8% | 18% ± 3% | 22 | perf detector blind on Unity (warm-up spike) |
| + perf detector: warm-up skip, cell grouping | 96% ± 8% | 27% ± 4% | 19 | perf hotspot 0% → 100% of runs |
| + secondary symptoms count as correct | 96% ± 8% | 39% ± 6% | 19 | e.g. `stuck` at the invisible wall points at the real bug |
| + frictionless bot capsules | 96% ± 8% | 55% ± 5% | 10 | bots stopped "sticking" to walls mid-jump |
| + level fix for bugs the tool found | 92% ± 10% | 79% ± 7% | 7.4 | see below |
| + push-direction block rule | 96% ± 8% | 79% ± 7% | 7.6 | invisible wall 60% → 80% of runs |
| + fall position at the floor crossing, anomaly-score threshold | **96% ± 8%** | **80% ± 5%** | 7.0 | made for the RL explorer (below), rescored on the same runs |
| Release level (6 m walls, seeded spawn jitter), fresh runs | **100%** | 70% ± 5% | 8.0 | new data, nothing tuned on it |

### Speed

An agent waits for every run, so runs go as fast as the machine allows (`time_scale` 0, the
default): each frame advances the game by one physics step, however short the frame really was.
Measured on Ember Keeper, 16 bots × 240 s of game time:

| | Before (×5) | Now |
|---|---|---|
| Play | 48 s | **5 s** (14 s with screenshots) |
| `find_bugs` on 1,920 screenshots | 5.7 s every call | 4.3 s, then about 1 s (features are cached) |
| Same seed twice | different runs | **identical** telemetry (except fps) |

Quality on fresh seeds 41–45 (5 runs each, 16 bots × 120 s): arena 98% recall / 96% precision,
MechanicsLab 100% / 75%, Courtyard with injected bugs 86% / 84%. At ×5 on seeds 31–35 the last
two were 100% / 70% and 85% / 92%. A game with heavy frames gains less. Since Phase 13, where bots no
longer push each other, seeds 141–145 give 100% / 97%, 100% / 87% and 90% / 93%.

### Knowledge base per project

Bots that wander find holes and invisible walls within a minute, but use mechanics by accident:
"carry an ember to a brazier" needs two right steps in a row. Every game has its own mechanics, so
the agent reads the game's scripts once and saves what players do (`save_knowledge`): goals such
as `EmberSource → Brazier`, the rules the scripts promise, and the files it read. From then on:

- half of the bots follow the goals, the least tested ones first; the other half still wanders;
- `find_bugs` checks the rules on every run and lists the ones no bot tested;
- when a script or the scene changes, the agent is told that the knowledge is stale.

Goals name kinds of objects, never positions. Ember Keeper, seeds 91–100 (not used while building
this), 16 bots, runs with the bug found, wandering → with knowledge:

| Found within (game time) | 60 s | 120 s | 180 s | 240 s |
|---|---|---|---|---|
| Mean of 7 bugs, all bots wander | 4.5 | 5.3 | 5.8 | 6.3 |
| Mean of 7 bugs, **with knowledge** | 4.8 | **6.2** | **6.8** | **6.9** |
| Brazier that needs 2 embers | 0 → 0 | 1 → 4 | 4 → **10** | 6 → **10** of 10 |
| Vault that shuts the player in | 3 → 6 | 5 → **10** | 5 → **10** | 7 → **10** of 10 |
| Bridge plank without a collider | 9 → 6 | 10 → 8 | 10 → 8 | 10 → 9 of 10 |

The price is in the last row: fewer wandering bots find some geometry bugs later. The goals were
written by the same agents that built the game, so on an unknown game expect a smaller gain.

### The agent decides what a run tests

Bots do not have to play the whole game. The agent says which part and which mechanics, for example
"one minute, all bots, only the vault":

```python
run_playtest(scene="EmberLevel", goals=["vault_without_ember"], around="Vault_Gate", goal_share=1, duration_s=60)
```

- **Ways round.** Bots with a goal plan a route from what a player *sees*, so they still walk into
  invisible walls and over floors without a collider. A third of the ways are detours. Where the way
  ends at something shut, they climb crates and ledges nearby and try to jump over.
- **Bypass rule.** `needs`: "nobody is in the vault before its brazier burns". The agent names the
  room by its walls; the game needs no code for it.
- **Your own character.** With a small adapter (about 20 lines) bots play the game's own player
  controller instead of our capsule.
- **Errors in your scripts** during a run are listed by `find_bugs` with file and line.

Test: we put two crates beside the vault's wall, a mistake a level designer can make. Ten seeds not
used before (141–150), 16 bots playing the game's own character:

| Runs that reported a way into the shut vault | With crates | Original level |
|---|---|---|
| Aimed at the vault, 60 s (about 3 s to run) | **8 of 10** | 1 of 10, and it was **real** |
| Normal run, 240 s | 1 of 10 | 0 of 10 |

The climbing was developed on this same crate layout, so 8 of 10 says it repeats on new seeds, not how
it does on another level. Aim a run at what you want tested: a normal run spreads its bots over everything. The one report
on the original level is a bug nobody planted or knew about: a second jump in the air over a brazier
carries the player onto the wall ([BUGS.md](examples/EmberKeeper/BUGS.md)). Finding the seven known
bugs did not get worse: 7.0 of 7 per 240 s run, with our capsule and with the game's own character.

**The tool found real bugs nobody planted.** After the friction fix, most remaining "false"
`stuck` findings clustered under the floating platforms and the raised end of the ramp: bot
capsules wedged their heads under slab edges. Those were genuine level-design bugs. The level was
fixed and an EditMode test now ray-casts under every platform
([docs/ai-workflow.md](docs/ai-workflow.md)).

Synthetic data (`scripts/generate_synthetic_run.py`, used in CI): recall 100% (5/5), precision 100%.

### An RL tester finds what random bots cannot

`ExplorerAgent` is trained with PPO + curiosity to visit as many 2 m cells as it can. On the release
level (5 seeds × 16 bots × 120 s, same detectors):

| Fleet | Map coverage | Recall | Precision |
|---|---|---|---|
| 16 random walkers | 86% | **100%** | 70% ± 5% |
| 16 RL explorers | 94% | 64% ± 8% | **80% ± 17%** |
| 8 + 8 mixed (`--bot-type mixed`) | **96%** | 88% ± 10% | 66% ± 13% |

![Map coverage over time](docs/img/coverage.png)

Random walkers start faster but plateau at 86%; explorers keep opening the map. But explorers
learned to *avoid* what hurt them in training: the buggy jump pad (it throws them out of the
level) is found in 20% of runs, the invisible wall in none. Coverage and bug-finding are
different goals, so the default fleet stays random, and `mixed` is there when coverage matters.

On the way, the explorer found **two out-of-bounds bugs** that 10 random-bot benchmarks never
hit, both by optimising against the real physics:

1. **Stacking.** Explorers crowding the NE corner stood on each other's heads (the ground check
   counted another bot as ground), jumped onto the 3 m outer wall and left the level. Coverage of
   that model was 19%: every bot ran to the corner. Fix in `BotMotor`, PlayMode regression test.
2. **Wall in jumping reach.** With stacking fixed, the next model jumped from the 2.4 m
   High_Platform onto the 3 m wall. Walls raised to 6 m; an EditMode test checks every wall
   against the highest platform + jump height.

A new `out_of_bounds` detector reports both (0 findings on random-bot runs). Details:
[docs/bug-taxonomy.md](docs/bug-taxonomy.md#real-unplanted-bugs-found-so-far).

### Build-to-build regression check

`playtest-ai regress <baseline> <candidate>` compares two run sets (several seeds per build).
Findings are grouped across runs and only *persistent* ones (≥ 50% of runs) count, so random-bot
noise does not raise false alarms; `--fail-on-new` turns it into a CI gate. On the level fix above
it reports exactly what changed:

```text
$ uv run playtest-ai regress p1_nofriction p2_random
new:   []
fixed: stuck at (-0.1, 16.3) in 80% of baseline runs   <- under the floating High_Platform
       stuck at (11.8, 4.2)  in 80% of baseline runs   <- under the raised end of the ramp
```

### Visual bugs from screenshots

Telemetry cannot see a magenta crate or a floor that is not drawn. With `screenshots: true`, up
to 8 bots save a 128 × 128 first-person shot every second, plus per 16 × 16 px cell the 3D point
the camera rays hit (what a depth buffer gives a game) and, for evaluation only, which planted bug
is drawn there. Gradient-boosted trees classify each cell from colour, edge structure (structure
tensor of the cell and its neighbours) and geometry; buggy cells from many shots are clustered in
3D into findings. Three bugs are planted: a crate with Unity's error shader, a floor patch drawn
with a hole but still walkable, a floor patch with texture mapping squashed 8×.

The classifier never sees those three. It is trained on runs where they are removed and 9 random
ones are planted instead (`--visual-bugs random`, 8 runs); its two thresholds are chosen by
leave-one-run-out on the training runs only. Test: 5 fresh runs of the normal level.

| Held-out test (5 runs × 16 bots × 120 s) | Result |
|---|---|
| Planted visual bugs found | **15 / 15** (3 per run, every run) |
| False visual findings | **0** |
| All detectors, all 8 planted bugs | recall 100%, precision 82% (75% without screenshots) |
| Per cell (8 × 8 per shot), precision / recall | missing material 0.95 / 0.85, render hole 0.84 / 0.78, stretched texture 0.56 / 0.16 |

The first version had 1–3 false findings per run: magenta "seen" on the wall behind small distant
crates (the cell's centre ray passed the crate), and the real pit read as a render hole. Both were
fixed with geometry, not more model: 4 × 4 rays per cell (nearest point, depth gap) and the
height of the hit points around a cell (a real pit is deep; a render hole is floor-level). The
stretched texture is weak per cell, since a 16 px cell near the camera holds less than one
checker square, but a finding only needs the spot in 8 screenshots.

### Any scene: a level it was never tuned on

Everything above was built on one arena. To check that it is not just fitted to that arena,
`run_playtest` takes `scene` (any scene of the project) and `inject_bugs`. A scene that knows
nothing about PlaytestAI gets a session automatically. Spawn spots come from down-rays over
its colliders, and the play area and kill height from its bounds. Bugs are **injected at
runtime** at random walkable spots (mutation testing): a collider hole cut out of a floor box,
an invisible wall, a broken jump pad and a lag zone, plus random visual bugs. The test level is
`Courtyard` (`CourtyardBuilder`). It is L-shaped, with a raised terrace, steps, a colonnade,
cobblestone and grass textures and a warm low sun, and it has no spawn points or planted bugs.

| Courtyard, 5 runs on seeds never looked at (new bug positions), 16 bots × 120 s | Visual model trained on the arena only | Trained on arena + courtyard |
|---|---|---|
| Recall, all 7 kinds | 60% | **89%** |
| Precision | 56% | **75%** |
| Gameplay bugs (telemetry detectors, unchanged by the model) | 19 / 20 | 19 / 20 |
| Visual bugs per cell, precision: missing material / render hole / stretched | 0.93 / 0.06 / 0.06 | 0.95 / 0.81 / 0.68 |
| *Arena, 5 fresh runs (no regression)* | *100% / 77%* | *98% / 78%* |

- **Telemetry detectors transfer.** 19 of 20 injected gameplay bugs were found with no retuning:
  1 invisible wall was missed.
- **The visual model does not transfer.** Magenta is magenta in any scene. But a "hole" or a
  "stretched" texture only means something against the textures the model knows, and in
  the first courtyard runs 30 000 cobblestone cells (11% of all) were false render holes. The fix is cheap here: random visual bugs
  can be planted in any scene, so 8 runs of the new scene are labelled training data, and the
  model trained on both levels stays as good on the arena. That model ships with the package.
- **What the new level broke, and was fixed.** Its bounding box has an empty corner. Bots
  walked towards targets there and pushed against the wall (they now pick reachable spots).
  Bots thrown by the broken jump pad, or that got over a wall, fell into that corner and were
  reported as holes in the floor. Now a hole must be under drawn floor, and the bot must not
  have been thrown more than 8 m up. Both rules left every arena benchmark unchanged.
- **Still wrong:** about 3 `stuck` findings per run, where random bots bump into the colonnade's
  pillars. This is the `stuck` detector's known weak spot (about 2 per run on the arena too);
  it needs a notion of "a player would just walk around this".

How these numbers were kept honest: the changes were designed on courtyard seeds 1–5. The table
uses seeds 11–15, which were run only after the changes were done, so the bugs are in other
places. Details in [docs/ai-workflow.md](docs/ai-workflow.md).

### Mechanics: levers, doors, keys and a dash

![Bots use levers, keys and doors, then the findings appear](docs/img/demo_mechanics.gif)

Walking bots find holes and walls, but a level with mechanics breaks in other ways: a door
opens only once, a key is not spent, a dash goes through glass. Three small hooks cover this,
each one a game could add to its own code. **Game events:** `PlaytestEvents.Log(actor,
"door_opened", "Door_A")` where a mechanic happens. **Actions:** the scene's `PlaytestActions`
lets bots press the same buttons as a player (they walk to levers, keys and doors, press
interact, and dash). **Rules** over the events: "a pulled lever opens its door within 2 s",
"unlocking a door spends a key". An agent that read the game's scripts can pass its own rules to
the MCP tool `check_rules`. A separate detector needs no events: a movement step that goes
through a visible wall from one face to the opposite one is a `wall_clip`.

`MechanicsLab` (built from code) has three rooms joined by two lever doors and two locked doors, three
keys and a glass pane. Three bugs are planted the way they happen in real code: a door that forgets to
reset its "open" flag, a locked door that does not take the key, and a dash whose collision mask
misses the glass layer. Each one has a twin without the bug, so findings at the twin are false.

| MechanicsLab, 5 runs (seeds 11–15), 16 bots × 120 s | |
|---|---|
| Recall | **100%**: all 3 bugs in each of the 5 runs |
| Mechanics findings (`rule_violation`, `wall_clip`) | 15, all true, none at the twins |
| Precision, all findings | 70% (false: 8 `stuck` where bots press against walls, 2 `physics_anomaly` from dashes) |
| *Arena with the same bot changes, 5 runs* | *100% / 93% (was 100% / 70%)* |

The first lab runs had 43% precision. Bots blocked by a closed door jumped, and every jump
reset their "blocked" timer, so they hopped at the door for 8 s; then they picked a new target
behind the same wall. Now a blocked bot tries to open the door and turns away. This also took
the arena's random-bot precision from 70% to 93%. Checking the clip detector on all 155 stored
runs found NPC episode resets that looked like walking through the pit walls: teleports are now
logged.

**What this does not show.** The lab's three bugs are always in the same places, and the two
default rules were written for this lab. New seeds change what the bots do, not the bugs, so this
is 3 bugs found reliably, not 15 different ones. It proves that the pipeline works, not how well
it would do on an unknown game. (The courtyard test above is stronger: its bugs move with the seed.)

### A separate game

![Bots play Ember Keeper, then the findings of a 240 s run](docs/img/ember_keeper.gif)

*Ember Keeper: carry embers to braziers, mind the lava. Findings of an unfilmed 240 s run, false
ones included: five are real, the `stuck` at the ruin (left) and the four other visual ones are not.*

[Ember Keeper](examples/EmberKeeper) is its own Unity project with its own scripts. It uses PlaytestAI as a package, was
driven over MCP, and its eight bugs and our predictions were written down before the first run.
Ten runs on new seeds (240 s, 16 bots; 8 with random bots, 2 `mixed`):

| Bug | How | Found in |
|---|---|---|
| Ember that gives 2 instead of 1 | rule `counter_change` | 10 of 10 |
| Spring that heals above 100 | rule `value_range` | 10 of 10 |
| Leftover invisible collider | `invisible_collision` | 10 of 10 |
| Well too deep to jump out of | `stuck` | 10 of 10 |
| Rock without a material | `missing_material` | 10 of 10 |
| Bridge plank without a collider, over lava | `fall_through` | 9 of 10 |
| Vault gate that shuts the player in | `stuck` | 8 of 10 |
| Brazier that needs 2 embers instead of 1 | rule `expect_after` | 4 of 10 |

False findings per run: 0.8 `stuck`, and 6.4 visual ones after calibrating the visual model on six
other runs of this game (on the seven runs measured both ways: 23.6 before, 6.9 after).

**The first run found four of the eight** and showed what only a foreign project can show: runs
recorded where nobody looked for them, bots starting inside a locked room, a hole in a bridge
missed because lava caught the fall, no way to state a limit, a calibration that crashed. All fixed;
the fixes were checked against 160+ stored runs. Seven of the ten runs also led to two last fixes
against false findings (pickups, checkpoints); the other three came after all changes. So this is a test of the *improved* tool on the game
that improved it: the bots' behaviour is new in every run, the bugs are not. How to connect your own
game: [docs/your-own-game.md](docs/your-own-game.md).

### On a stranger's game

The third test was a game we did not write: a small third-person adventure on two planets, with its
own character, quests and physics puzzles. Its author's scripts got an adapter for the player
(about 60 lines) and one line per event; everything ran on a copy.

A second AI session read the code first and sealed its list of suspicions until the runs were
done. Of its six strong ones, PlaytestAI had reported four:

- a barrier around the final shrine that stops nobody;
- a drawbridge over solid ground;
- a quest item counter that jumps, so a repair asking for three items works after collecting one;
- objects that can be used from far away, one of them even from the other planet. The other session had
  written this one down as a sure miss.

It missed a hazard that does nothing (the agent wrote no rule for it; `find_bugs` now lists events that
never came), and did not report one puzzle reward that can be taken without the puzzle. It also found
two things that were not on the list: a physics puzzle that solves itself when the level loads, and
tree crowns where bots got wedged: about 15 s without getting out, then they gave up.

Three caveats. The four matches depended on rules, and the integration notes that suggested most of
them were written by the same session as the list. The traps in the trees were seen by bots in
several runs but not yet tried by hand. And the first run, without any setup, reported 14 `stuck`
places, nearly all false: the test also led to the fixes of Phase 14. After them, 10 runs with new
seeds had 5 `stuck` findings, 2 of them those trees.

### A larger one, where it did badly at first

The fourth test was a published Unity teaching project: two large levels with doors, lifts, enemies and
acid pools (about 350 lines of adapter and events, work on a copy).

- **As released, PlaytestAI was useless there.** Bots were on a layer that falls through the floors, or
  stood on the scenery around the level: 26 to 73 findings per run, all false. Bots now start where
  the player stands, on the player's layer.
- **Blind result: 0 of the 2 suspicions on the sealed list.** The runs reported two other things: a
  lift that works only once (harmless) and a script error of an enemy. 39 of 41 findings were false.
- **The worst problem was in the data and nobody said so.** One level has no kill zone around it: bots
  fell off its edge 336 times in 5 runs and the game never reacted. This was noticed only after the list
  was opened. `find_bugs` now lists such places, and colliders whose mesh is missing (28 there; that was
  one of the two suspicions).
- On 5 new seeds per level, false falls and wall clips went from 16 to 0. What is left is `stuck`, about
  3 per run, at shut doors and between rocks.
- Bots with a goal now walk off when they get nowhere for 6 s, and come back later. The false finding at
  one shut door (7 of 10 runs before) is gone in 10 runs, and bots with goals get caught half as often. The
  total fell less: 28 to 22 on the same 10 seeds, 26 on 10 new ones. The rest is mostly pockets between
  rocks that about half of the bots did not get out of; nobody has checked these by hand.

## Limitations

- **Two strangers' games are two samples,** with 4 of 6 and 0 of 2 suspected bugs found blind. An agent
  still had to write the adapter, the events and the rules.
- **On an unknown game many `stuck` findings are false or unclear,** 2 to 3 per run: bots are clumsier
  than players on rough ground. Filtering by "somebody else walked out" was measured and dropped: it hid half of the real traps.
- **Bots do not play to win.** They follow single goals from the knowledge base; without one they
  use mechanics by accident. `find_bugs` lists the rules no bot tested.
- **Mechanics need hooks.** Rules only see what the game reports with `PlaytestEvents.Log`, and
  bots can only use actions that go through `BotMotor`, `Interactable` or your `PlayerBody` adapter.
- **Only bots with goals plan routes.** Wandering bots walk straight at things and bump into them on
  purpose.
- **`stuck` prefers silence to noise.** One bot must be caught for 12 s. That removed most false
  findings, but a trap the size of a small room is found less often: Ember Keeper's vault in 11 of
  the last 20 runs. All of its bugs: 6.5 of 7 per run there (seeds 181–200; the same in Phase 15),
  6.7 in Phase 14, 7.0 before the change.
- **`coverage` counts the whole play area;** `floor_coverage` only the floor bots could reach (not
  written for the test arena, which has its own spawn points).
- **Hints need reading.** `empty_references` also lists fields that are empty on purpose.
- **Bots do not fly, swim or drive**, and gravity must point down.
- **The visual model knows two art styles.** A new one needs its own training runs
  (`visual-train`, see Quick start), and even then flat untextured surfaces cause false findings.
- **One seed is one sample.** In fast mode the same seed gives the same run on the same machine,
  but another seed can miss a bug, so compare builds over several seeds.
- **Unity tests run locally only.** CI covers the Python side; Unity needs a license on the runner.
- Developed on Windows with Unity 6000.3; other platforms are untested on the Unity side.

## Architecture

```mermaid
flowchart LR
    subgraph Unity["Unity 6.3 (unity/)"]
        Arena[TestArena scene<br/>planted bugs] --> Bots[Random / Explorer bots<br/>NPC agents]
        Bots --> Rec[TelemetryRecorder]
        Bridge[Editor HTTP bridge<br/>127.0.0.1:8765]
        Player[Training player build<br/>-nographics]
    end
    Rec -->|JSONL| Data[(data/runs/&lt;run_id&gt;)]
    subgraph Py["Python (python/)"]
        Data --> Detect[Detectors<br/>stuck / fall / out of bounds / anomalies / perf]
        Detect --> Eval[Evaluation vs planted bugs]
        Detect --> Report[Heatmap + HTML report]
        MCP[MCP server] --> Detect
        MCP --> Bridge
        Train[ML-Agents training<br/>PPO + curiosity, BC + GAIL]
        Bench[Benchmark + regression<br/>N seeds per build]
    end
    Train <-->|gRPC| Player
    Bench --> MCP
    Claude[Claude / any MCP client] <--> MCP
    Data -.demos.-> Train -.policies.-> Bots
```

More in [docs/architecture.md](docs/architecture.md).

## Quick start

Requirements: Unity **6000.3** (6.3) or newer 6.x, [uv](https://docs.astral.sh/uv/), Git.

```powershell
cd python
uv sync                                         # Python 3.10 env with analysis + MCP deps
uv run pytest                                   # tests run on synthetic telemetry, no Unity needed
uv run python scripts/generate_synthetic_run.py # demo run + report in data/runs/demo/
```

Unity side:

1. Open `unity/` in Unity Hub with 6000.3.x.
2. Menu **PlaytestAI > Build Test Arena** to generate `Assets/PlaytestAI/Scenes/TestArena.unity`.
3. Press **Play**: 4 random bots run for 60 s and write `data/runs/manual_<timestamp>/telemetry.jsonl`.
4. `uv run playtest-ai analyze manual_<timestamp>` (from `python/`).

Headless (no Editor window), e.g. for benchmarks:

```powershell
& "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe" -batchmode -projectPath unity -playtestBridge -logFile bridge.log
cd python
uv run playtest-ai playtest --bots 16 --duration 120 --seed 1   # one seeded run, as fast as possible
uv run playtest-ai benchmark mybench --seeds 5                                  # recall/precision over 5 seeds
# Visual bug classifier: training runs with random visual bugs, then held-out runs of the level
uv run playtest-ai benchmark vis_train --seeds 8 --first-seed 101 --bots 8 --screenshots --visual-bugs random
uv run playtest-ai benchmark vis_test --seeds 5 --screenshots
uv run playtest-ai visual-train vis_train --test-prefix vis_test                  # -> data/models/, replaces the bundled model
# Any scene of the project, with injected bugs (mutation testing), e.g. the second test level
& "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe" -batchmode -quit -projectPath unity -executeMethod PlaytestAI.Editor.CourtyardBuilder.Build
uv run playtest-ai benchmark court --scene Courtyard --inject-bugs 1 --seeds 5 --screenshots --visual-bugs random
# A level with mechanics (levers, doors, keys, dash) and planted mechanics bugs
& "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe" -batchmode -quit -projectPath unity -executeMethod PlaytestAI.Editor.MechanicsLabBuilder.Build
uv run playtest-ai benchmark mech --scene MechanicsLab --seeds 5
```

MCP in Claude Code: the repo's `.mcp.json` registers the server; open the repo in Claude Code and
ask it to list runs or start a playtest (the Unity Editor must be open for `run_playtest`).

## NPC learning

Bots are not only testers: their behaviour (and yours, playing with WASD) is recorded as
ML-Agents demonstrations and used to train a companion NPC with behavioral cloning + GAIL,
then fine-tuned with PPO. See [docs/npc-learning.md](docs/npc-learning.md).

| Companion (3 seeds × 8 pairs × 120 s) | Time 2–5 m from the leader | Leader lost | Falls / min |
|---|---|---|---|
| scripted teacher | 86–88% | 0% | 0.02 |
| first model (npc_v1) | 45% | n/a | n/a |
| **release model (npc_v6)** | **75%** | 2% | 0.08 |

The biggest jump came from reading ML-Agents' source, not from tuning: the trainer sends
`clamp(output, −3, 3) / 3` to the game, while behavioral cloning fits the raw output to the
teacher. The models copied the teacher perfectly and walked at a third of its speed
(20% → 65%). The next step was DART demonstrations against covariate shift (65% → 75%).
The model is still below its teacher.

## Roadmap

- [x] **Phase 0: scaffold.** Telemetry schema, arena with planted bugs, random bots, detectors, evaluation, MCP server, CI
- [x] **Phase 1: Unity MVP.** Headless runs from Unity, seeded multi-run benchmark, precision 18% → 79%
- [x] **Phase 2: MCP loop.** `run_playtest` → `wait_for_run` → `find_bugs` → `make_report` end-to-end over MCP stdio (`scripts/mcp_e2e.py`)
- [x] **Phase 3: better detection.** Invisible-wall detector (exported visible geometry), perf-drop detector (Lasso on occupancy), push-direction blocks, map coverage
- [x] **Phase 4: RL explorer.** PPO + curiosity; 94% coverage vs 86% for random bots; found 2 out-of-bounds bugs; `mixed` fleet
- [x] **Phase 5: NPC.** Demonstrations (with DART noise) → BC/GAIL → PPO; 75% of the time in the follow band vs 86–88% for the scripted teacher
- [x] **Phase 6: regression.** `regress` CLI / `compare_builds` MCP tool: persistent new and fixed findings between run sets, `--fail-on-new` for CI
- [x] **Phase 7: visual bugs.** Screenshots + per-cell ray geometry, gradient-boosted cell classifier trained on randomly placed bugs; 15/15 held-out planted visual bugs, 0 false visual findings
- [x] **Phase 8: any scene.** `scene` + `inject_bugs`: automatic session, spawns and play area from geometry, runtime bug injection; second level built from code; 89% recall / 75% precision on fresh courtyard seeds
- [x] **Phase 9: mechanics.** Game events + rules (`check_rules`), bot actions (interact, dash), wall-clip detector, `MechanicsLab` with 3 planted mechanics bugs: all 3 found in 5 of 5 runs, no false mechanics findings
- [x] **Phase 10: a separate game.** PlaytestAI as a package in another Unity project, driven over MCP: all 8 bugs found, 7.1 of 8 per run
- [x] **Phase 11: speed.** As-fast-as-possible runs (default), cached screenshot features: 4 minutes of game time in 5 s instead of 48 s, same bugs found, and the same seed repeats the run exactly
- [x] **Phase 12: knowledge base.** Goals and rules per scene, written by the agent from the game's scripts; mechanics bugs found in 10 of 10 runs instead of 6–7
- [x] **Phase 13: ways round and aimed runs.** Routes from visible geometry, bypass rule, named places, the agent picks goals and part of the level, bots play the game's own character, script errors; planted bypass found in 8 of 10 one-minute runs, plus one real bypass nobody knew about
- [x] **Phase 14: a stranger's game.** 4 of 6 bugs suspected from its code found before the list was opened, plus 2 not on it; unconnected parts of a level, warnings to the agent, events that never came, far fewer false `stuck` findings (162 → 25 in 55 stored runs); fresh seeds 151–155, recall / precision: arena 100% / 97%, mechanics 100% / 100%, courtyard 95% / 96%
- [x] **Phase 15: less noise on unknown games.** Physics findings are measured against what is usual in that very game (158 stored runs: false ones 54 → 0, all 73 real ones kept); pauses and scene changes no longer end a run; empty script fields, floor nobody visited; fresh seeds 171–175, recall / precision: arena 100% / 100%, mechanics 100% / 100%, courtyard 95% / 96%
- [x] **Phase 16: a larger stranger's game.** Bots start where the player stands and on its layer; deaths and cutscenes are no findings; shapes that do not fill their box are no evidence (false falls and clips 16 → 0 in 10 runs); edges nobody guards and colliders without a mesh are reported; fresh seeds 181–185, recall / precision: arena 96% / 97% (the old code gives the same on these seeds), mechanics 100% / 100%, courtyard 95% / 96%
- [x] **Phase 17: bots that turn away.** A bot whose goal cannot be reached leaves after 6 s (10 s while climbing) and returns later; a bot in a real trap cannot leave and is still found. Example game unchanged: 6.5 of 7 bugs per run (seeds 186–215); arena runs identical frame by frame
- [ ] **Next.** More games by other people; regression gate on a CI runner with a Unity license; a CNN on the cells to compare with the hand-made features

## Repository layout

```text
unity/   Unity 6.3 project (Assets/PlaytestAI: Runtime, Editor, Tests)
python/  analysis, evaluation, MCP server, tests; python/training: ML-Agents configs
docs/    architecture, telemetry schema, bug taxonomy, NPC learning, AI workflow
examples/ EmberKeeper: a separate game that uses PlaytestAI as a package
data/    generated runs, demos, models (git-ignored)
```

## License

MIT
