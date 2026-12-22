# Changelog

## 0.1.0 (unreleased)

First public version.

- **Playtests in Unity:** seeded headless runs with random bots, an RL explorer or a mixed fleet,
  in any scene of the project; JSONL telemetry (schema v2).
- **Detectors:** stuck spots, invisible walls, holes in the floor, physics anomalies, performance
  hotspots, out of bounds, wall clips, broken mechanics (rules over game events), and visual bugs
  from bot screenshots with a bundled model.
- **Evaluation:** bugs planted in the level or injected at runtime, recall and precision over
  several seeds, build-to-build regression check.
- **Your own game:** use it as a Unity package in another project; see
  [docs/your-own-game.md](docs/your-own-game.md).
- **MCP server:** an AI agent can start runs, read findings, state its own rules, compare builds
  and make reports.
- **Learning agents:** PPO + curiosity explorer, companion NPC (BC + GAIL, then PPO).

Known limits are listed in the [README](README.md#limitations).
