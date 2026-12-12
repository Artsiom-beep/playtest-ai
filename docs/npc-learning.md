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
   Demos land in `data/demos/*.demo`. While recording, 30% of the teacher's decisions are
   executed as a random move, but the demo stores what the teacher *wanted* to do (DART,
   `NpcAgent.DartMove`). That puts "pushed off course" states and their corrections into the
   data. A human teacher is also possible: set `scriptedTeacher = false` on the prefab and play
   the NPC with WASD + Space.
2. **Imitation + RL.** `python/training/configs/npc_bc_gail.yaml`: behavioral cloning (for the
   whole run) keeps the policy close to the teacher, weak GAIL rewards behaving like the demos,
   and the extrinsic reward in `NpcAgent.cs` (+0.002 per step in the 2–5 m band, a penalty that
   grows with the distance error outside it, −2 for falling) is what PPO optimises.
   ```powershell
   ./python/training/train.ps1 -Behavior Npc -RunId npc_v6
   ```
   Observations: vector to the leader, own velocity, grounded (7 floats) + down-angled rays.
   Actions: move x/z (continuous) and jump (discrete).
3. **Evaluation** on identical seeds:
   ```powershell
   cd python
   uv run playtest-ai playtest --bot-type npc_teacher --run-id npc_teacher_eval --seed 42 --bots 8 --duration 180 --time-scale 5
   uv run playtest-ai playtest --bot-type npc --run-id npc_model_eval --seed 42 --bots 8 --duration 180 --time-scale 5
   uv run playtest-ai npc-quality npc_teacher_eval; uv run playtest-ai npc-quality npc_model_eval
   ```
   or the seeded benchmark used for the table below:
   ```powershell
   uv run playtest-ai npc-benchmark release_npc_v6 --bot-type npc --seeds 3 --pairs 8 --duration 120 --time-scale 5
   ```

### Results

3 seeds × 8 leader/NPC pairs × 120 s; the leader is a random walker. Band = 2–5 m from the leader.

| Model | Time in band | Mean distance | Time lost (> 15 m) | Falls / NPC-minute |
|---|---|---|---|---|
| scripted teacher | 86–88% | 2.6 m | 0% | 0.02 |
| npc_v1 | 45% | n/a | n/a | n/a |
| npc_v4 | 21% | 9.4 m | 14% | 0 |
| npc_v5 (1M steps) | 65% | 3.6 m | 2% | 0.04 |
| npc_v5 (2M steps) | 58% | 5.1 m | 8% | 0.06 |
| **npc_v6 (release)** | **75%** (73–76% per seed) | 3.8 m | 2% | 0.08 |

The NPC follows its leader and rarely loses it, but it does not beat its teacher: it still
stops less sharply at 2.5 m and drifts too close. v6 trained on 16 clean + 16 DART demos (v5:
16 clean), so the gain mixes the effect of DART with twice the data.

### What went wrong on the way

| Run | Symptom | Cause | Fix |
|---|---|---|---|
| npc_v1 | 45% in band; reward 0 for 0–2 m and 5–10 m | reward too flat | penalty grows with distance error |
| npc_v2 | 37% in band, trailing right behind the leader | leader velocity in the observations: "move like the leader" explained most teacher actions (causal confusion, suspected) | observation removed (10 → 7), demos re-recorded |
| npc_v3/v4 | 21% in band although BC loss ≈ 0; moved in the right direction (cos 0.93) at 1/3 of the teacher's speed | ML-Agents sends `clamp(output, −3, 3) / 3` to the agent, but BC fits the raw output to the teacher's actions | `NpcAgent.MoveInput` multiplies by 3 (EditMode test) |
| npc_v5 | 65% in band; BC loss 0.003, but moved when the teacher would stop (1–2 m from the leader: 53% vs 7% of the time) | covariate shift: on its own trajectories the NPC reaches states the teacher's demos never show | DART demos |
| npc_v5 → 2M | worse (58%) | more PPO pulled it away from the teacher | release model trained for 1M steps |

The `/ 3` bug hid behind every earlier fix: v1–v4 all walked at a third of the teacher's speed,
so the causal-confusion fix of v2 was never measured on its own. The explorer was not affected:
pure PPO learned to saturate its outputs (median input 1.0).

## Telemetry as training data (ideas)

Telemetry JSONL from many bot runs is also an offline dataset: e.g. learn where players
struggle (stuck/fall heatmaps) and place the NPC's hints there, or pre-train a movement policy
offline in PyTorch before online RL.
