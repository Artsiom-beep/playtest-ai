# Architecture

## Data flow

1. **Level.** `ArenaBuilder.cs` generates `TestArena.unity` from code: floor tiles, walls, platforms,
   and four planted bugs with `PlantedBug` markers (ground truth).
2. **Run.** `PlaytestSession` reads a request (from the Editor bridge, a CLI argument, or inspector
   defaults), spawns N bots, and starts `TelemetryRecorder`.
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
| Training | `python/training/` | separate env, ML-Agents 4.x (Unity) / mlagents 1.1 (Python) |

## How the MCP server reaches Unity

```text
Claude --stdio--> playtest-mcp --HTTP--> PlaytestBridgeServer (Editor)
                                         writes Library/PlaytestAI/pending_request.json
                                         enters Play Mode -> PlaytestSession reads the request
Unity writes data/runs/<run_id>/telemetry.jsonl  <--reads--  find_bugs(run_id)
```

The request goes through a file because entering Play Mode reloads the script domain, which
clears static state.

## Headless playtest server

The Editor bridge also runs without a window: start Unity in batch mode with `-playtestBridge`
and it serves the same HTTP API. Benchmarks and CI use this:

```powershell
& "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe" -batchmode -projectPath unity -playtestBridge -logFile bridge.log
cd python; uv run playtest-ai benchmark p1_random --seeds 5 --bots 16 --duration 120 --time-scale 5
```

Each run is seeded (`seed`), so a run can be reproduced exactly, and `time_scale` speeds up
game time (physics keeps its fixed timestep). A run is complete when `run_complete.json`
appears next to the telemetry.

A player build also accepts `-playtestRequest <file.json> -playtestDataDir <dir>`
(used for ML-Agents training, see [npc-learning.md](npc-learning.md)).
