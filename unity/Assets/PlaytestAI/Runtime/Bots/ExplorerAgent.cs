using System.Collections.Generic;
using PlaytestAI.Movement;
using PlaytestAI.Session;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;
using UnityEngine;

namespace PlaytestAI.Bots
{
    /// <summary>
    /// RL tester that is rewarded for reaching places it has not visited yet this episode,
    /// on top of ML-Agents' curiosity module (see python/training/configs).
    /// An explorer that covers the map well finds more bugs than <see cref="RandomWalkerBot"/>.
    ///
    /// Behavior name: "Explorer". Observations: 12 floats + RayPerceptionSensor3D (added by ArenaBuilder).
    /// Actions: 2 continuous (move x, z) + 1 discrete branch of size 2 (jump).
    /// </summary>
    [RequireComponent(typeof(BotMotor))]
    public class ExplorerAgent : Agent
    {
        public const string BehaviorName = "Explorer";
        public const int ObservationSize = 12;

        public float cellSize = 2f;
        public float arenaHalfSize = 20f;
        [Tooltip("Reward for entering a 2 m cell for the first time this episode.")]
        public float newCellReward = 0.1f;
        [Tooltip("Per-decision cost. Keep 0: with -0.002 a full episode costs -1.6 but falling only " +
                 "-0.5, which pays the agent to leave the world early (e.g. via the buggy jump pad).")]
        public float stepPenalty = 0f;
        public float fallPenalty = -0.5f;
        [Tooltip("Playtests only: all explorers share one visit map, so the fleet spreads out " +
                 "instead of 16 bots running the same route. Training keeps a per-agent map " +
                 "because the reward is per agent.")]
        public bool shareVisitsInPlaytests = true;

        BotMotor _motor;
        readonly Dictionary<Vector2Int, int> _visits = new Dictionary<Vector2Int, int>();
        Vector3 _lastGrounded;
        static int _loggedFalls;
        static readonly Dictionary<Vector2Int, int> SharedVisits = new Dictionary<Vector2Int, int>();
        static PlaytestSession _sharedVisitsSession;

        /// <summary>The visit map used for novelty: shared in playtests, per agent in training.</summary>
        Dictionary<Vector2Int, int> Visits
        {
            get
            {
                var session = PlaytestSession.Current;
                if (!shareVisitsInPlaytests || session == null || session.Training) return _visits;
                if (_sharedVisitsSession != session)  // new playtest: start with an empty map
                {
                    SharedVisits.Clear();
                    _sharedVisitsSession = session;
                }
                return SharedVisits;
            }
        }

        static readonly Vector2Int[] Neighbours =
        {
            new Vector2Int(2, 0), new Vector2Int(-2, 0), new Vector2Int(0, 2), new Vector2Int(0, -2),
        };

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
            // Training diagnostics in TensorBoard (Explorer/...): how much of the map an episode
            // covered. Skipped for the very first (empty) episode.
            if (_visits.Count > 0) Academy.Instance.StatsRecorder.Add("Explorer/Cells per episode", _visits.Count);
            _visits.Clear();
            // Training only: start each episode at a random spawn so the policy sees the whole map.
            var session = PlaytestSession.Current;
            if (session != null && session.Training) _motor.Teleport(session.RandomSpawnPoint());
        }

        Vector2Int Cell(Vector3 p) => new Vector2Int(Mathf.FloorToInt(p.x / cellSize), Mathf.FloorToInt(p.z / cellSize));

        float Novelty(Vector2Int cell)
        {
            Visits.TryGetValue(cell, out var n);
            return 1f / Mathf.Sqrt(n + 1f);
        }

        public override void CollectObservations(VectorSensor sensor)
        {
            var p = transform.position;
            sensor.AddObservation(p / arenaHalfSize);                       // 3
            sensor.AddObservation(_motor.Velocity / _motor.moveSpeed);      // 3
            sensor.AddObservation(_motor.Grounded ? 1f : 0f);               // 1
            var cell = Cell(p);
            sensor.AddObservation(Novelty(cell));                           // 1: novelty here
            foreach (var d in Neighbours) sensor.AddObservation(Novelty(cell + d)); // 4: novelty 4 m away (+x, -x, +z, -z)
        }

        public override void OnActionReceived(ActionBuffers actions)
        {
            if (_motor.Grounded) _lastGrounded = transform.position;
            var move = new Vector2(actions.ContinuousActions[0], actions.ContinuousActions[1]);
            var jump = actions.DiscreteActions[0] == 1;
            _motor.SetInput(move, jump);

            // Reward only the FIRST visit to a cell. The first version paid 0.05/sqrt(visits) on
            // every decision, so standing still all episode earned ~0.05 * 2*sqrt(800) = 2.8 and
            // PPO learned to idle (reward plateaued at ~2.5).
            var cell = Cell(transform.position);
            var visits = Visits;
            visits.TryGetValue(cell, out var n);
            visits[cell] = n + 1;
            AddReward(stepPenalty + (n == 0 ? newCellReward : 0f));
        }

        void OnRespawned()
        {
            Academy.Instance.StatsRecorder.Add("Explorer/Falls", 1f, StatAggregationMethod.Sum);
            if (_loggedFalls++ < 20)
                Debug.Log($"[PlaytestAI] {name} fell out of the world; last ground contact {_lastGrounded}");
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
