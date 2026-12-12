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

| Bug type | How it is detected |
|---|---|
| Stuck spots | Bot keeps pushing input but stays within 2.5 m for 6 s; DBSCAN by location |
| Invisible walls | Bot blocked where no visible geometry (exported render bounds) or other bot explains it |
| Fall-through | Bot drops below `kill_y`; last ground contact = location of the hole |
| Physics spikes | IsolationForest on speed / acceleration / vertical-speed features, ≥ 2 bots |
| Perf drops | Frame time regressed on per-cell bot occupancy (non-negative Lasso): *where* the lag comes from |

Details and thresholds: [docs/bug-taxonomy.md](docs/bug-taxonomy.md).

### Measured, not eyeballed

The test level has **five bugs planted on purpose** (a pit you cannot jump out of, a floor patch
without a collider, an invisible wall, a jump pad with a 10× force typo, a zone that costs 6 ms
per frame per bot). Their positions are written into the telemetry, and the detectors are scored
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
| + push-direction block rule | **96% ± 8%** | **79% ± 7%** | 7.6 | invisible wall 60% → 80% of runs |

**The tool found real bugs nobody planted.** After the friction fix, most remaining "false"
`stuck` findings clustered under the floating platforms and the raised end of the ramp: bot
capsules wedged their heads under slab edges. Those were genuine level-design bugs. The level was
fixed and an EditMode test now ray-casts under every platform
([docs/ai-workflow.md](docs/ai-workflow.md)).

Synthetic data (`scripts/generate_synthetic_run.py`, used in CI): recall 100% (5/5), precision 78%.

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

Headless (no Editor window), e.g. for benchmarks:

```powershell
& "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe" -batchmode -projectPath unity -playtestBridge -logFile bridge.log
cd python
uv run playtest-ai playtest --bots 16 --duration 120 --time-scale 5 --seed 1   # one seeded run
uv run playtest-ai benchmark mybench --seeds 5                                  # recall/precision over 5 seeds
```

MCP in Claude Code: the repo's `.mcp.json` registers the server; open the repo in Claude Code and
ask it to list runs or start a playtest (the Unity Editor must be open for `run_playtest`).

## NPC learning

Bots are not only testers: their behaviour (and yours, playing with WASD) is recorded as
ML-Agents demonstrations and used to train a companion NPC with behavioral cloning + GAIL,
then fine-tuned with PPO. See [docs/npc-learning.md](docs/npc-learning.md).

## Roadmap

- [x] **Phase 0: scaffold.** Telemetry schema, arena with planted bugs, random bots, detectors, evaluation, MCP server, CI
- [x] **Phase 1: Unity MVP.** Headless runs from Unity, seeded multi-run benchmark, precision 18% → 79%
- [x] **Phase 2: MCP loop.** `run_playtest` → `wait_for_run` → `find_bugs` → `make_report` end-to-end over MCP stdio (`scripts/mcp_e2e.py`)
- [x] **Phase 3: better detection.** Invisible-wall detector (exported visible geometry), perf-drop detector (Lasso on occupancy), push-direction blocks, map coverage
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
