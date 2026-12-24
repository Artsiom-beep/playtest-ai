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
- **Your own game:** use it as a Unity package in another project; bots can play your own character
  controller, and errors your scripts log are reported; see
  [docs/your-own-game.md](docs/your-own-game.md).
- **The agent directs the bots:** goals, rules and named places per scene; each run can test only some
  mechanics or one part of the level; bots look for ways round what is locked.
- **Says what it did not test:** rules nobody reached, events that never came, parts of the level
  without bots, the largest pieces of floor nobody visited.
- **Copes with games made for one player:** pauses and scene changes do not end a run, a run that
  cannot start says why, script fields that point at nothing are listed.
- **Starts where the player starts,** on the player's layer: scenery around a level and layer
  collision rules no longer send bots to the wrong place or through the floor.
- **Bots turn away** from a goal they cannot reach and try again later, so a shut door looks less like a trap.
- **Finds without rules:** colliders whose mesh is missing, and edges where a player would fall forever.
- **MCP server:** an AI agent can start runs, read findings, state its own rules, compare builds
  and make reports.
- **Learning agents:** PPO + curiosity explorer, companion NPC (BC + GAIL, then PPO).

Known limits are listed in the [README](README.md#limitations).
