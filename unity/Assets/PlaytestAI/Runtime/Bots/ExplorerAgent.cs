using System.Collections.Generic;
using PlaytestAI.Movement;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;
using UnityEngine;

namespace PlaytestAI.Bots
{
    /// <summary>
    /// RL tester that is rewarded for reaching places it has not visited yet (count-based
    /// exploration), on top of ML-Agents' curiosity module (see python/training/configs).
    /// An explorer that covers the map well finds more bugs than <see cref="RandomWalkerBot"/>.
    ///
    /// Behavior name: "Explorer". Observations: 8 floats + RayPerceptionSensor3D (added by ArenaBuilder).
    /// Actions: 2 continuous (move x, z) + 1 discrete branch of size 2 (jump).
    ///
    /// TODO(roadmap phase 4): train, then compare map coverage vs RandomWalkerBot in the README.
    /// </summary>
    [RequireComponent(typeof(BotMotor))]
    public class ExplorerAgent : Agent
    {
        public const string BehaviorName = "Explorer";
        public const int ObservationSize = 8;

        public float cellSize = 2f;
        public float arenaHalfSize = 20f;
        public float novelCellReward = 0.05f;
        public float fallPenalty = -1f;

        BotMotor _motor;
        readonly Dictionary<Vector2Int, int> _visits = new Dictionary<Vector2Int, int>();

        public override void Initialize()
        {
            _motor = GetComponent<BotMotor>();
            _motor.Respawned += OnRespawned;
        }

        void OnDestroy()
        {
            if (_motor != null) _motor.Respawned -= OnRespawned;
        }

        public override void OnEpisodeBegin()
        {
            _visits.Clear();
        }

        Vector2Int Cell(Vector3 p) => new Vector2Int(Mathf.FloorToInt(p.x / cellSize), Mathf.FloorToInt(p.z / cellSize));

        public override void CollectObservations(VectorSensor sensor)
        {
            var p = transform.position;
            sensor.AddObservation(p / arenaHalfSize);                       // 3
            sensor.AddObservation(_motor.Velocity / _motor.moveSpeed);      // 3
            sensor.AddObservation(_motor.Grounded ? 1f : 0f);               // 1
            _visits.TryGetValue(Cell(p), out var n);
            sensor.AddObservation(1f / Mathf.Sqrt(n + 1f));                 // 1: novelty of current cell
        }

        public override void OnActionReceived(ActionBuffers actions)
        {
            var move = new Vector2(actions.ContinuousActions[0], actions.ContinuousActions[1]);
            var jump = actions.DiscreteActions[0] == 1;
            _motor.SetInput(move, jump);

            var cell = Cell(transform.position);
            _visits.TryGetValue(cell, out var n);
            _visits[cell] = n + 1;
            AddReward(novelCellReward / Mathf.Sqrt(n + 1f));
        }

        void OnRespawned()
        {
            AddReward(fallPenalty);
            EndEpisode();
        }

        public override void Heuristic(in ActionBuffers actionsOut)
        {
            var move = ManualInput.Move();
            var c = actionsOut.ContinuousActions;
            c[0] = move.x;
            c[1] = move.y;
            actionsOut.DiscreteActions.Array[0] = ManualInput.Jump() ? 1 : 0;
        }
    }
}
