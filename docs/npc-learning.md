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
cells 4 m away in ±x/±z, plus 9 down-angled rays (they "see" holes). Reward: novelty of the cell it
is in, −0.5 for falling out of the world. The model is copied to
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
