# Learning agents: RL explorer and companion NPC

Two ML-Agents behaviors are trained against a standalone build of the test level.

| Behavior | Goal | Trained with | Measured by |
|---|---|---|---|
| `Explorer` (tester bot) | cover the map fast, so more bugs are found | PPO + curiosity, count-based novelty reward | map coverage and bug recall vs `RandomWalkerBot` (`benchmark`) |
| `Npc` (companion) | follow a leader across platforms without falling | BC + GAIL from teacher demos, then PPO | time in the 2–5 m band, falls, time lost vs the scripted teacher (`npc-quality`) |

## Setup (once)

```powershell
cd python/training; uv sync; cd ../..      # separate env: mlagents pins old numpy/torch
& "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe" -batchmode -quit -projectPath unity `
  -executeMethod PlaytestAI.Editor.PlayerBuilder.BuildTrainingPlayer
```

The player reads `python/training/requests/<behavior>.json` (`"training": true`): no telemetry,
no time limit, episodes of 4000 physics steps (80 s), agents reset to a random spawn
(explorer) or next to their leader (NPC). `mlagents-learn` controls the time scale.

## Explorer (RL tester)

```powershell
./python/training/train.ps1 -Behavior Explorer -RunId explorer_v1
```

Observations: position, velocity, grounded, novelty (1/√visits) of the current cell and of the
cells 4 m away in ±x/±z, plus 9 down-angled rays (they "see" holes). Reward: +0.1 the first time
it enters a 2 m cell in an episode, −0.5 for falling out of the world (ends the episode); PPO also
gets a small curiosity bonus. Training curves also log `Explorer/Cells per episode` and
`Explorer/Falls`.

Five problems were found on the way (three in the reward/setup, two real level bugs):

| Run | Symptom | Cause | Fix |
|---|---|---|---|
| explorer_v1 | reward plateau ~2.5 | novelty paid on *every* decision: idling earned 2.8 | pay only the first visit |
| explorer_v2 | episodes ~50 decisions long | `RandomSpawnPoint()` put agents up to 300 m outside the arena | spawn at a real spawn point ± 1 m (EditMode test) |
| explorer_v2 | (incentive) | −0.002/decision made dying (−0.5) cheaper than a full episode (−1.6) | no step cost |
| explorer_v3 | coverage 19% in playtests: every bot ran to the NE corner and left the level | bots stood on each other's heads and climbed the 3 m wall (a real bug) | `BotMotor`: another bot is not ground |
| explorer_v4 | episodes ~130 decisions, `Explorer/Falls` rising | jumped from the 2.4 m High_Platform onto the 3 m wall (a real bug) | walls 6 m |
| explorer_v5 | full 800-decision episodes, ~125 new cells per episode, reward 12.5 | (none) | release model |

Training curves were the first symptom every time, but the cause came from the **playtest
telemetry** (where the bots went, `jump` events, last ground contact), the same data the bug
detectors use.

In playtests, explorers share one visit map (`shareVisitsInPlaytests`), so 16 bots spread out
instead of running the same route. Release results (5 seeds × 16 bots × 120 s):

| Fleet | Coverage @30 s | @60 s | @120 s | Bug recall |
|---|---|---|---|---|
| random | 71% | 81% | 86% | 100% |
| explorer | 70% | 88% | 94% | 64% |
| mixed (8 + 8) | 78% | 91% | 96% | 88% |

The model is copied to
`unity/Assets/PlaytestAI/Models/Explorer.onnx`; rebuild the arena so the prefab uses it, then:

```powershell
cd python; uv run playtest-ai benchmark p4_explorer --bot-type explorer --seeds 5
```

## Companion NPC

1. **Teacher demonstrations.** Leaders are random walkers; each has an NPC driven by the
   scripted teacher (`NpcAgent.Heuristic`: walk to the leader, jump when it is above).
   ```powershell
   cd python; uv run playtest-ai playtest --bot-type npc_teacher --record-demos --bots 8 --duration 300 --time-scale 5 --seed 1
   ```
   Demos land in `data/demos/*.demo`. A human teacher is also possible: set
   `scriptedTeacher = false` on the prefab and play the NPC with WASD + Space.
2. **Imitation + RL.** `python/training/configs/npc_bc_gail.yaml`: behavioral cloning gives a fast
   start, GAIL rewards behaving like the demos, and the extrinsic reward in `NpcAgent.cs`
   (+ in the 2–5 m band, − when > 10 m away, −1 for falling) lets it improve on the teacher.
   ```powershell
   ./python/training/train.ps1 -Behavior Npc -RunId npc_v1
   ```
3. **Evaluation** on identical seeds:
   ```powershell
   cd python
   uv run playtest-ai playtest --bot-type npc_teacher --run-id npc_teacher_eval --seed 42 --bots 8 --duration 180 --time-scale 5
   uv run playtest-ai playtest --bot-type npc --run-id npc_model_eval --seed 42 --bots 8 --duration 180 --time-scale 5
   uv run playtest-ai npc-quality npc_teacher_eval; uv run playtest-ai npc-quality npc_model_eval
   ```

## Telemetry as training data (ideas)

Telemetry JSONL from many bot runs is also an offline dataset: e.g. learn where players
struggle (stuck/fall heatmaps) and place the NPC's hints there, or pre-train a movement policy
offline in PyTorch before online RL.
