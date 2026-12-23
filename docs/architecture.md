# Architecture

## Data flow

1. **Level.** `ArenaBuilder.cs` generates `TestArena.unity` from code: floor tiles, walls, platforms,
   and four planted bugs with `PlantedBug` markers (ground truth).
2. **Run.** `PlaytestSession` reads a request (from the Editor bridge, a CLI argument, or inspector
   defaults), spawns N bots, and starts `TelemetryRecorder`. In a scene without a session,
   `PlaytestBootstrap` creates one (see "Any scene" below).
3. **Bots.** Every controller (random walker, ML explorer, NPC, player) drives the same `BotMotor`,
   so telemetry from all of them is comparable.
4. **Telemetry.** `TelemetryRecorder` samples every bot at 10 Hz into
   `data/runs/<run_id>/telemetry.jsonl` ([schema](telemetry-schema.md)).
5. **Analysis.** `playtest_ai.analysis` detectors return `Finding`s; nearby hits are merged with DBSCAN.
6. **Evaluation.** Findings are matched to planted bugs → recall / precision.
7. **Access.** CLI (`playtest-ai`), HTML report, and the MCP server for AI agents.

## Components

| Component | Where | Notes |
|---|---|---|
| Telemetry schema | `python/src/playtest_ai/telemetry/schema.py` | pydantic; single source of truth |
| JSON writer | `unity/.../Runtime/Telemetry/TelemetryJson.cs` | invariant culture; fixture-tested against Python |
| Editor bridge | `unity/.../Editor/Bridge/PlaytestBridgeServer.cs` | `HttpListener` on 127.0.0.1:8765, main-thread queue |
| MCP server | `python/src/playtest_ai/mcp_server/server.py` | FastMCP, stdio; logic in `tools.py` for testability |
| Synthetic runs | `python/src/playtest_ai/synthetic.py` | same planted bugs as the arena; lets CI run without Unity |
| Mechanics | `unity/.../Runtime/Mechanics/` | `Interactable`, `Lever`, `Door`, `LockedDoor`, `KeyPickup`, `Inventory` (the lab's mechanics) |
| Training | `python/training/` | separate env, ML-Agents 4.x (Unity) / mlagents 1.1 (Python) |

## How the MCP server reaches Unity

```text
Claude --stdio--> playtest-mcp --HTTP--> PlaytestBridgeServer (Editor)
                                         writes Library/PlaytestAI/pending_request.json
                                         enters Play Mode -> PlaytestSession reads the request
Unity writes data/runs/<run_id>/telemetry.jsonl  <--reads--  find_bugs(run_id)
```

The request goes through a file because entering Play Mode reloads the script domain, which
clears static state. The same reload closes the bridge's sockets, so the 202 of an accepted run
can be lost; the client then sends the request again, and a 409 that names its own `run_id`
means it was accepted (`UnityClient.start_playtest`).

HTTP API: `GET /status` → `{"ready", "playing", "scene", "run_id", "scenes": [...]}`;
`POST /playtest` with a `PlaytestRequest` → 202, 409 (a run is in progress; body has its
`run_id`), 503 (Editor busy), 400 (bad request or a scene not in `scenes`).
400 names the problem: unknown scene, no scene given in a project without the arena, or a `data_dir`
(where the client reads runs) that is not where this project records.

## Any scene

`scene` in the request is a scene name or an `Assets/` path, checked against the project's
scenes (`AssetDatabase`, never a file path). A scene that knows nothing about PlaytestAI works:

| Piece | Arena | Any other scene |
|---|---|---|
| Session | in the scene | `PlaytestBootstrap` adds one on scene load when a request is pending (bot prefabs from `Resources/PlaytestPrefabs`) |
| Play area, `kill_y` | `PlayArea` component (±20 m, −10) | bounds of the scene's colliders; `kill_y` 10 m under the lowest one |
| Spawns | spawn points | `SpawnFinder`: 2 m grid of down-rays, flat ground where a capsule fits, largest connected region, away from bugs |
| Walk targets | random points in the play area | walkable spots from `SpawnFinder` (bugs not excluded: bots must not know where bugs are) |
| Ground truth | planted bugs | `inject_bugs: n` plants n random bugs of each gameplay kind (`BugInjector`, mutation testing) |

`CourtyardBuilder` builds a second level in that role: an L-shaped courtyard with a terrace,
steps, a colonnade and other textures and light, with no session, spawn points or bugs.

## Routes, tasks and the game's own player

| Piece | Where | What it does |
|---|---|---|
| `RouteFinder` | `Runtime/Bots` | a navigation mesh built when the run starts, from what is **drawn**, not from colliders: bots walk into invisible walls and over floors without a collider, as a player would. Moving parts are left out, kinds in `avoid` (lava) cost extra |
| Side routes | `RandomWalkerBot` | about a third of the ways go through a random place near the middle; where the way to a goal ends (a shut gate), the bot tries other places close to it |
| `PlaceWatch` | `Runtime/Session` | logs `entered:<place>` for the places an agent named; the rule `needs` then finds bypasses |
| `ErrorWatch` | `Runtime/Session` | exceptions and errors of the game's scripts, as `game_error` events |
| `BotBody` | `Runtime/Movement` | what a bot steers: `BotMotor` (our capsule) or `PlayerBody` (an adapter to the game's own player, copied once per bot) |

Bots pass through each other. Each one stands for a single player; when they could push, a crowd
lifted bots over a wall no player can climb, and pressed them into corners (false `stuck`).

## Mechanics

Movement telemetry says where bots were, not what the game did. For levels with mechanics, three
pieces are added, each a small hook a real game could have:

| Piece | Where | What it does |
|---|---|---|
| Game events | `Runtime/Telemetry/PlaytestEvents.cs` | `PlaytestEvents.Log(actor, name, subject, value)`: one line in the game's own code where a mechanic happens; a no-op when no playtest records |
| Actions | `PlaytestActions` (scene), `BotMotor.Dash` / `BotMotor.Interact` | the scene declares which buttons a player has; random bots then walk to levers, keys and doors, press interact, and dash (also when blocked, like players do) |
| Rules | `analysis/mechanics.py`, MCP `check_rules` | what must follow what (`expect_after`) and what a counter must do (`counter_change`); an agent that read the game's scripts can state its own rules |

`find_wall_clips` (`analysis/clipping.py`) needs no events: it checks every movement step
against the visible boxes. Doors and pickups mark their boxes `dynamic` (`IDynamicPart`), so walking through an open door or a key is no clip.
`MechanicsLabBuilder` builds the test level (planted bugs in [bug-taxonomy.md](bug-taxonomy.md)).

## Headless playtest server

The Editor bridge also runs without a window: start Unity in batch mode with `-playtestBridge`
and it serves the same HTTP API. Benchmarks and CI use this:

```powershell
& "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe" -batchmode -projectPath unity -playtestBridge -logFile bridge.log
cd python; uv run playtest-ai benchmark p1_random --seeds 5 --bots 16 --duration 120
```

Each run is seeded (`seed`: spawns, bot decisions, injected bug positions). `time_scale` 0 (the
default) runs as fast as the machine can: `Time.captureDeltaTime` is one physics step, so every
frame is exactly one step and the same seed repeats the run (checked on the arena and Ember
Keeper). With a fixed speed (0.1-10) the number of physics steps per frame depends on real time,
so a seed is not a replay. `fps` in the telemetry is wall-clock time either way.
Runs with saved knowledge weigh the least tested goals, which changes from run to run; to repeat
such a run exactly, start it without (`use_knowledge` false).
Compare benchmarks over 5 seeds, not single runs. A run is complete when `run_complete.json`
appears next to the telemetry.

A player build also accepts `-playtestRequest <file.json> -playtestDataDir <dir>`
(used for ML-Agents training, see [npc-learning.md](npc-learning.md)).
