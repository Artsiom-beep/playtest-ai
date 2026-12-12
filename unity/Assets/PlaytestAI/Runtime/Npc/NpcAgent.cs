using PlaytestAI.Movement;
using PlaytestAI.Bots;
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
    ///   2. RL fine-tuning with the reward below, so it surpasses its teachers.
    ///
    /// Behavior name: "Npc". Observations: 10 floats + RayPerceptionSensor3D.
    /// Actions: 2 continuous (move x, z) + 1 discrete branch of size 2 (jump).
    /// </summary>
    [RequireComponent(typeof(BotMotor))]
    public class NpcAgent : Agent
    {
        public const string BehaviorName = "Npc";
        public const int ObservationSize = 10;

        public Transform leader;
        public float minDistance = 2f;
        public float maxDistance = 5f;
        [Tooltip("Heuristic mode: true = scripted follow (bot teacher), false = keyboard (human teacher).")]
        public bool scriptedTeacher = true;

        BotMotor _motor;
        Rigidbody _leaderBody;

        public override void Initialize()
        {
            _motor = GetComponent<BotMotor>();
            _motor.Respawned += OnFell;
            if (leader != null) _leaderBody = leader.GetComponent<Rigidbody>();
        }

        void OnDestroy()
        {
            if (_motor != null) _motor.Respawned -= OnFell;
        }

        public override void CollectObservations(VectorSensor sensor)
        {
            var toLeader = leader != null ? leader.position - transform.position : Vector3.zero;
            sensor.AddObservation(toLeader / 20f);                                                   // 3
            sensor.AddObservation(_motor.Velocity / _motor.moveSpeed);                               // 3
            sensor.AddObservation(_motor.Grounded ? 1f : 0f);                                        // 1
            var lv = _leaderBody != null ? _leaderBody.linearVelocity : Vector3.zero;
            sensor.AddObservation(lv / _motor.moveSpeed);                                            // 3
        }

        public override void OnActionReceived(ActionBuffers actions)
        {
            _motor.SetInput(new Vector2(actions.ContinuousActions[0], actions.ContinuousActions[1]),
                actions.DiscreteActions[0] == 1);

            if (leader == null) return;
            var d = Vector3.Distance(leader.position, transform.position);
            if (d >= minDistance && d <= maxDistance) AddReward(0.002f);
            else if (d > maxDistance * 2f) AddReward(-0.002f);
        }

        void OnFell()
        {
            AddReward(-1f);
            EndEpisode();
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
        }
    }
}
