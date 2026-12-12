using PlaytestAI.Bots;
using PlaytestAI.Movement;
using PlaytestAI.Session;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;
using UnityEngine;

namespace PlaytestAI.Npc
{
    /// <summary>
    /// Companion NPC that follows a leader (the player or a bot) across the platforms without
    /// falling off. Trained in two stages (see docs/npc-learning.md):
    ///   1. Imitation (BC + GAIL) from demonstrations: scripted "follow" heuristic below and/or
    ///      a human playing the NPC with WASD, recorded by ML-Agents' DemonstrationRecorder.
    ///   2. RL fine-tuning with the reward below (npc_v6: 75% in the band, teacher 86-88%).
    ///
    /// Behavior name: "Npc". Observations: 7 floats + RayPerceptionSensor3D.
    /// Actions: 2 continuous (move x, z) + 1 discrete branch of size 2 (jump).
    /// </summary>
    [RequireComponent(typeof(BotMotor))]
    public class NpcAgent : Agent
    {
        public const string BehaviorName = "Npc";
        public const int ObservationSize = 7;

        public Transform leader;
        public float minDistance = 2f;
        public float maxDistance = 5f;
        [Tooltip("npc_v1 used -1 and fell 8x more often than the teacher.")]
        public float fallPenalty = -2f;
        [Tooltip("Heuristic mode: true = scripted follow (bot teacher), false = keyboard (human teacher).")]
        public bool scriptedTeacher = true;
        [Tooltip("DART noise for demo recording: share of teacher decisions whose executed move is a " +
                 "random direction. The demo still stores the teacher's action. 0 = off.")]
        [Range(0f, 1f)] public float teacherNoise;
        public System.Random noiseRng = new System.Random(0);

        BotMotor _motor;
        BotMotor _leaderMotor;
        Vector2? _noiseMove;  // set by the scripted teacher for the current decision

        public override void Initialize()
        {
            _motor = GetComponent<BotMotor>();
            _motor.Respawned += OnFell;
            if (leader != null) SetLeader(leader.GetComponent<BotMotor>());
        }

        /// <summary>Follow this bot. When the leader respawns, the NPC is put back next to it.</summary>
        public void SetLeader(BotMotor leaderMotor)
        {
            if (_leaderMotor != null) _leaderMotor.Respawned -= OnLeaderRespawned;
            _leaderMotor = leaderMotor;
            leader = leaderMotor != null ? leaderMotor.transform : null;
            if (_leaderMotor != null) _leaderMotor.Respawned += OnLeaderRespawned;
        }

        void OnDestroy()
        {
            if (_motor != null) _motor.Respawned -= OnFell;
            if (_leaderMotor != null) _leaderMotor.Respawned -= OnLeaderRespawned;
        }

        public override void OnEpisodeBegin()
        {
            // Training only: start each episode next to the leader. In playtests the NPC keeps
            // its position, so telemetry has no teleports.
            var session = PlaytestSession.Current;
            if (session != null && session.Training && leader != null)
                _motor.Teleport(leader.position + new Vector3(-2f, 0.2f, 0f));
        }

        public override void CollectObservations(VectorSensor sensor)
        {
            var toLeader = leader != null ? leader.position - transform.position : Vector3.zero;
            sensor.AddObservation(toLeader / 20f);                                                   // 3
            sensor.AddObservation(_motor.Velocity / _motor.moveSpeed);                               // 3
            sensor.AddObservation(_motor.Grounded ? 1f : 0f);                                        // 1
            // No leader velocity. npc_v1/v2 had it and learned "run the way the leader runs"
            // (it explains most teacher actions in the demos) instead of "walk to the leader and
            // stop": causal confusion. They trailed 0.8 m behind and never stopped.
        }

        public override void OnActionReceived(ActionBuffers actions)
        {
            var move = _noiseMove ?? MoveInput(actions.ContinuousActions[0], actions.ContinuousActions[1]);
            _motor.SetInput(move, actions.DiscreteActions[0] == 1);

            if (leader == null) return;
            // +0.002 per step inside the 2-5 m band, otherwise a penalty that grows with the
            // distance error. npc_v1 had 0 reward for 0-2 m and 5-10 m, so it learned "roughly
            // nearby" and was in the band only 45% of the time (teacher: 86%).
            var d = Vector3.Distance(leader.position, transform.position);
            var err = d < minDistance ? minDistance - d : Mathf.Max(0f, d - maxDistance);
            AddReward(err == 0f ? 0.002f : -0.0005f * Mathf.Min(err, 10f));
        }

        /// <summary>
        /// ML-Agents does not send the policy output to the agent: it sends clamp(output, -3, 3) / 3
        /// (mlagents agent_action.py, and the same in the exported ONNX). Behavioral cloning, though,
        /// fits the raw output to the teacher's actions. npc_v1-v4 learned the teacher's unit
        /// vectors and walked at a third of its speed, losing the leader. Undo the / 3 here.
        /// The teacher's own actions are unit vectors, so for them this changes nothing.
        /// </summary>
        public static Vector2 MoveInput(float x, float z) =>
            Vector2.ClampMagnitude(new Vector2(x, z) * 3f, 1f);

        /// <summary>
        /// DART (Laskey et al., 2017). npc_v5 matched the teacher on demo states (BC loss 0.003)
        /// but not on its own: it drifted closer to the leader than the teacher ever was and had
        /// no data on what to do there (covariate shift). Pushing the teacher off course while
        /// recording, and storing what the teacher *would* do, puts those states into the demos.
        /// Returns a random unit move with probability <paramref name="noise"/>, else null.
        /// </summary>
        public static Vector2? DartMove(float noise, System.Random rng)
        {
            if (noise <= 0f || rng.NextDouble() >= noise) return null;
            var a = rng.NextDouble() * 2.0 * System.Math.PI;
            return new Vector2((float)System.Math.Cos(a), (float)System.Math.Sin(a));
        }

        void OnFell()
        {
            AddReward(fallPenalty);
            EndEpisode();
        }

        void OnLeaderRespawned()
        {
            // Not the NPC's fault: end the episode without a penalty and rejoin the leader.
            EpisodeInterrupted();
            if (leader != null) _motor.Teleport(leader.position + new Vector3(-2f, 0.2f, 0f));
        }

        public override void Heuristic(in ActionBuffers actionsOut)
        {
            var c = actionsOut.ContinuousActions;
            var d = actionsOut.DiscreteActions;
            if (!scriptedTeacher)
            {
                var m = ManualInput.Move();
                c[0] = m.x;
                c[1] = m.y;
                d[0] = ManualInput.Jump() ? 1 : 0;
                return;
            }

            // Scripted teacher: walk toward the leader until inside the comfort band,
            // jump when the leader is clearly above (on a platform).
            if (leader == null) return;
            var to = leader.position - transform.position;
            var flat = new Vector2(to.x, to.z);
            var move = flat.magnitude > minDistance + 0.5f ? flat.normalized : Vector2.zero;
            c[0] = move.x;
            c[1] = move.y;
            d[0] = to.y > 0.8f && _motor.Grounded ? 1 : 0;
            _noiseMove = DartMove(teacherNoise, noiseRng);
        }
    }
}
