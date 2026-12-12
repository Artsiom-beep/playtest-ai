# NPC learning from bot and player data

Goal: a **companion NPC** that follows a leader through the platforming level without falling.

## Pipeline

1. **Teachers produce demonstrations.** `NpcCompanion` prefab has an ML-Agents
   `DemonstrationRecorder` (tick *Record*). Its Behavior Type = *Heuristic Only*:
   - `scriptedTeacher = true`: a scripted follow behaviour (bot teacher, unlimited data);
   - `scriptedTeacher = false`: you play the NPC with WASD + Space (human teacher, higher quality).
   Demos are saved to `data/demos/NpcCompanion.demo`.
2. **Imitation.** `python/training/configs/npc_bc_gail.yaml`: behavioral cloning gives a fast
   start; GAIL rewards behaving like the demonstrations.
3. **RL fine-tuning.** The same run optimises the extrinsic reward in `NpcAgent.cs`
   (stay 2–5 m from the leader, −1 for falling), so the NPC can outperform its teachers.
4. **Evaluation** *(roadmap)*: fall rate, time in the comfort band, compared to the scripted teacher.

## Training

```powershell
cd python/training; uv sync; cd ../..
python/training/.venv/Scripts/mlagents-learn python/training/configs/npc_bc_gail.yaml --run-id npc_v1
# then press Play in Unity; the trained model appears in results/npc_v1/Npc.onnx
```

## Telemetry as training data (roadmap)

Telemetry JSONL from many bot runs is also an offline dataset: e.g. learn where players
struggle (stuck/fall heatmaps) and spawn the NPC's hints there, or pre-train a movement policy
offline in PyTorch before online RL.
