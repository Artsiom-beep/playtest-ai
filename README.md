![PlaytestAI: bots play your Unity game and report where it breaks](docs/img/banner.svg)

[![CI](https://github.com/Artsiom-beep/playtest-ai/actions/workflows/ci.yml/badge.svg)](https://github.com/Artsiom-beep/playtest-ai/actions/workflows/ci.yml)
![Status: in development](https://img.shields.io/badge/status-in%20development-f6a821)
![Unity 6.3](https://img.shields.io/badge/Unity-6.3-222c37?logo=unity)
![Python 3.10](https://img.shields.io/badge/Python-3.10-3776ab?logo=python&logoColor=white)
[![License: MIT](https://img.shields.io/badge/license-MIT-2ea44f)](LICENSE)

Bots explore a 3D level and record what happens. Detectors, some rule-based and some machine
learning, find the bugs in those recordings. An AI agent such as Claude can run it all through MCP:
start a playtest, ask "where do players get stuck?", compare two builds.

> [!NOTE]
> **Work in progress.** It works well on the levels built for it. On games made by other people it
> still raises many false alarms, and each new game needs some setup. Things will change.

![Bots play the arena, then the findings appear on it](docs/img/demo_arena.gif)

*16 random bots on the test arena, then every finding from that 90 s run: all 8 planted bugs, and
one false `missing_material` next to the real one.*

## What it finds

| | Bug | How |
|---|---|---|
| 🧱 | **Stuck spots and invisible walls** | A bot keeps pushing but does not get anywhere, or is blocked where nothing is drawn |
| 🕳️ | **Holes and ways out of the level** | A bot drops through a drawn floor, passes through a wall or leaves the play area |
| 🚀 | **Physics spikes** | Unusual speed or acceleration (IsolationForest), seen by at least two bots |
| 🐌 | **Slow places** | Frame time explained by where the bots are (Lasso) |
| 🔑 | **Broken mechanics** | Rules over the game's own events: a pulled lever must open its door |
| 🎨 | **Visual bugs** | Missing materials, holes and stretched textures, classified on bot screenshots |

Thresholds and details: [bug taxonomy](docs/bug-taxonomy.md).

## How it works

```mermaid
flowchart LR
    Agent["AI agent<br/>(any MCP client)"] <--> MCP[MCP server]
    MCP -->|start a run| Unity["Unity<br/>16 bots play"]
    Unity -->|telemetry, screenshots| Detect["Python<br/>detectors"]
    Detect -->|findings, report| MCP
    Detect ~~~ pad["&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;"]
    style pad fill:none,stroke:none
```

`run_playtest` → `wait_for_run` → `find_bugs` → `make_report`. A recorded session with real tool
output is in [demo-session.md](docs/demo-session.md), the full picture in
[architecture.md](docs/architecture.md).

## Where it stands

**On its own levels, with planted bugs** (5 runs each on seeds not used before):

| Level | Bugs found (recall) | Findings that were right (precision) |
|---|---|---|
| Test arena | 96% | 97% |
| Mechanics lab: levers, doors, keys | 100% | 100% |
| Courtyard: bugs injected at random places | 95% | 96% |

### On a stranger's game

This is the harder test, and the tool is not there yet. An AI session read each game's code and
sealed a list of suspected bugs, which was opened only after the bots had played.

| Game | Suspected bugs found | Also |
|---|---|---|
| Small adventure on two planets | 4 of 6 | a puzzle that solves itself; tree crowns that trap bots |
| Larger Unity teaching project | 0 of 2 | a lift that works once and a script error, but 39 of 41 findings were false |

How all of this was measured, with the failures: **[results.md](docs/results.md)**.

## Quick start

You need [uv](https://docs.astral.sh/uv/), Git and, for real runs, Unity 6000.3 or a newer 6.x.

**Without Unity**, on synthetic data:

```powershell
cd python
uv sync
uv run python scripts/generate_synthetic_run.py   # demo run and report in data/runs/demo/
```

**With Unity:**

1. Open `unity/` in Unity Hub.
2. Choose **PlaytestAI > Build Test Arena** in the menu.
3. Press **Play**. Four bots run for 60 s and write `data/runs/manual_<timestamp>/`.
4. In `python/`, run `uv run playtest-ai analyze manual_<timestamp>`.

**With an AI agent:** open this repository in Claude Code. `.mcp.json` registers the server; keep the
Unity Editor open and ask for a playtest.

To connect your own game, see [your-own-game.md](docs/your-own-game.md). Benchmarks and headless runs
are under [Commands](docs/results.md#commands).

## More to see

<table>
<tr>
<td width="50%"><img src="docs/img/demo_mechanics.gif" alt="Bots use levers, keys and doors, then the findings appear"></td>
<td width="50%"><img src="docs/img/ember_keeper.gif" alt="Bots play Ember Keeper, then the findings of a 240 s run"></td>
</tr>
<tr>
<td><b>Mechanics lab.</b> Bots pull levers, carry keys and open doors.</td>
<td><b><a href="examples/EmberKeeper">Ember Keeper</a>.</b> A separate example game that uses PlaytestAI as a package. False findings are shown too.</td>
</tr>
</table>

The same recordings also train a [companion NPC](docs/npc-learning.md) that follows its leader
(imitation learning, then PPO). It keeps the right distance 75% of the time; its scripted teacher
manages 86–88%.

## Limitations

- On an unknown game, 2 to 3 `stuck` findings per run are false or unclear.
- Someone, or an agent, has to write a small adapter and log the game's events.
- Bots do not play to win, and they do not fly, swim or drive.
- The visual model knows two art styles; a new one needs its own training runs.
- Developed on Windows. Unity tests run locally only; CI covers the Python side.

[The full list](docs/results.md#limitations)

## Roadmap

- [x] Bots, telemetry, detectors and an MCP server
- [x] RL explorer, visual bugs, game mechanics, any scene
- [x] First two games made by other people
- [ ] More games by other people, with fewer false alarms
- [ ] Regression check on a CI machine with Unity
- [ ] A neural network for visual bugs, compared with today's hand-made features

[All 17 phases with their numbers](docs/results.md#phases-so-far)

## Repository

```text
unity/     Unity project: bots, recorder, test levels
python/    detectors, evaluation, MCP server, training configs
examples/  Ember Keeper, a separate game that uses the package
docs/      architecture, results, bug taxonomy, how to connect a game
```

Built entirely with AI coding agents. How, and how quality is kept under control:
[ai-workflow.md](docs/ai-workflow.md).

[MIT license](LICENSE)
