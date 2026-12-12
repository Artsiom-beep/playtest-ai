# PlaytestAI

**ML-driven automated playtesting for Unity games, controllable by AI agents through MCP.**

Bots explore a 3D platformer level and record telemetry. ML models find bugs in that telemetry
(players getting stuck, falling through the world, physics glitches) and an MCP server lets an
AI agent such as Claude run playtests, ask "where do players get stuck?" and compare builds.
The same data trains in-game NPCs through imitation learning and reinforcement learning.

> Built entirely with AI coding agents. How that was done, and how quality was kept under
> control, is documented in [docs/ai-workflow.md](docs/ai-workflow.md).

## What it does

```text
You (in Claude): "Run 16 bots on the test arena for 2 minutes and show me the bugs."
Claude -> run_playtest(bots=16, duration_s=120)      -> Unity Editor enters Play Mode
Claude -> find_bugs("run_20261212_101500")           -> 4 findings, recall 100% vs planted bugs
Claude -> make_report("run_20261212_101500")         -> heatmap + HTML report
```

| Bug type        | How it is detected                                                   |
|-----------------|----------------------------------------------------------------------|
| Stuck spots     | Bot keeps pushing input but moves < 0.3 m in 2 s; DBSCAN by location |
| Fall-through    | Bot drops below `kill_y`; last ground contact = location of the hole |
| Physics spikes  | IsolationForest on speed / acceleration / vertical-speed features    |
| Perf drops      | *(roadmap)* FPS dips clustered by map location                       |

### Measured, not eyeballed

The test level has **bugs planted on purpose** (a collider hole, an invisible wall, a stuck
corner, a jump pad with a force typo). Their positions are written into the telemetry, and the
detectors are scored against them:

| Data | Bots × time | Recall | Precision | Notes |
|---|---|---|---|---|
| Synthetic (`scripts/generate_synthetic_run.py`) | 8 × 120 s | 100% (4/4) | 50% | baseline detectors |
| Unity, random bots (PlayMode smoke test) | 8 × 30 s | 75% (3/4) | 30% | hole never visited; false "stuck" at platform edges |

The low Unity precision is the starting point, not the result. Raising it is Phase 1, and the
RL explorer (Phase 4) is there to reach the places random bots miss.

## Architecture

```mermaid
flowchart LR
    subgraph Unity["Unity 6.3 (unity/)"]
        Arena[TestArena scene<br/>planted bugs] --> Bots[Random / Explorer bots<br/>NPC agents]
        Bots --> Rec[TelemetryRecorder]
        Bridge[Editor HTTP bridge<br/>127.0.0.1:8765]
    end
    Rec -->|JSONL| Data[(data/runs/&lt;run_id&gt;)]
    subgraph Py["Python (python/)"]
        Data --> Detect[Detectors<br/>stuck / fall / anomalies]
        Detect --> Eval[Evaluation vs planted bugs]
        Detect --> Report[Heatmap + HTML report]
        MCP[MCP server] --> Detect
        MCP --> Bridge
        Train[ML-Agents training<br/>PPO + curiosity, BC + GAIL]
    end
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

MCP in Claude Code: the repo's `.mcp.json` registers the server; open the repo in Claude Code and
ask it to list runs or start a playtest (the Unity Editor must be open for `run_playtest`).

## NPC learning

Bots are not only testers: their behaviour (and yours, playing with WASD) is recorded as
ML-Agents demonstrations and used to train a companion NPC with behavioral cloning + GAIL,
then fine-tuned with PPO. See [docs/npc-learning.md](docs/npc-learning.md).

## Roadmap

- [x] **Phase 0: scaffold.** Telemetry schema, arena with planted bugs, random bots, detectors, evaluation, MCP server, CI
- [ ] **Phase 1: Unity MVP.** Real runs from Unity; first recall/precision table on Unity data
- [ ] **Phase 2: MCP loop.** `run_playtest` → `find_bugs` → `make_report` end-to-end from Claude
- [ ] **Phase 3: better anomaly detection.** Trajectory autoencoder; perf-drop detector; tuned thresholds
- [ ] **Phase 4: RL explorer.** Train `ExplorerAgent`; coverage and bugs-found vs random bots
- [ ] **Phase 5: NPC.** Demonstrations → BC/GAIL → PPO; compare with scripted teacher
- [ ] **Phase 6: extras.** Visual bug classifier on screenshots; build-to-build regression in CI

## Repository layout

```text
unity/   Unity 6.3 project (Assets/PlaytestAI: Runtime, Editor, Tests)
python/  analysis, evaluation, MCP server, tests; python/training: ML-Agents configs
docs/    architecture, telemetry schema, bug taxonomy, NPC learning, AI workflow
data/    generated runs, demos, models (git-ignored)
```

## License

MIT
