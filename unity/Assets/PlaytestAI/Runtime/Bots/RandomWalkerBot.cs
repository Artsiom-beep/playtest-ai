using PlaytestAI.Movement;
using UnityEngine;

namespace PlaytestAI.Bots
{
    /// <summary>
    /// Baseline tester: walks to random points in the arena, like a curious but aimless player.
    /// Player-like reactions matter for bug detection: when blocked it jumps, then picks a new
    /// target, so ordinary walls cause only short blocks. If it cannot leave an area for a long
    /// time it "gives up" and respawns (a player would restart).
    /// No learning: this is the "before" in the coverage comparison with <see cref="ExplorerAgent"/>.
    /// </summary>
    [RequireComponent(typeof(BotMotor))]
    public class RandomWalkerBot : MonoBehaviour
    {
        public Bounds arena = new Bounds(Vector3.zero, new Vector3(38f, 10f, 38f));
        /// <summary>
        /// Optional walkable points (SpawnFinder) to pick targets from instead of <see cref="arena"/>.
        /// In a non-rectangular level the bounding box includes places with no floor; a target
        /// there is unreachable and the bot would push against the wall in front of it.
        /// </summary>
        public System.Collections.Generic.IReadOnlyList<Vector3> targets;
        [Range(0f, 1f)] public float jumpChancePerSecond = 0.15f;
        public float retargetAfterSeconds = 8f;
        [Tooltip("Blocked this long (input but no movement) -> jump.")]
        public float jumpWhenBlockedAfter = 0.6f;
        [Tooltip("Still blocked this long -> pick another target.")]
        public float retargetWhenBlockedAfter = 1.2f;
        [Tooltip("Not left a 3 m area for this long -> give up and respawn.")]
        public float giveUpAfter = 15f;
        public int seed;

        BotMotor _motor;
        System.Random _rng;
        Vector3 _target;
        float _targetSetAt;
        float _blockedFor;
        Vector3 _anchor;
        float _anchorSince;

        void Awake()
        {
            _motor = GetComponent<BotMotor>();
            _motor.Respawned += OnRespawned;
        }

        void OnDestroy()
        {
            if (_motor != null) _motor.Respawned -= OnRespawned;
        }

        void Start()
        {
            // Seed is assigned by PlaytestSession after Instantiate, so create the RNG here.
            _rng = new System.Random(seed != 0 ? seed : GetInstanceID());
            OnRespawned();
        }

        void OnRespawned()
        {
            _anchor = transform.position;
            _anchorSince = Time.time;
            _blockedFor = 0f;
            if (_rng != null) PickTarget();
        }

        void PickTarget()
        {
            _targetSetAt = Time.time;
            _blockedFor = 0f;
            if (targets != null && targets.Count > 0)
            {
                _target = targets[_rng.Next(targets.Count)];
                return;
            }
            _target = new Vector3(
                Mathf.Lerp(arena.min.x, arena.max.x, (float)_rng.NextDouble()),
                0f,
                Mathf.Lerp(arena.min.z, arena.max.z, (float)_rng.NextDouble()));
            _targetSetAt = Time.time;
            _blockedFor = 0f;
        }

        void Update()
        {
            if (_rng == null) return;
            var pos = transform.position;

            if ((pos - _anchor).sqrMagnitude > 9f)
            {
                _anchor = pos;
                _anchorSince = Time.time;
            }
            else if (Time.time - _anchorSince > giveUpAfter)
            {
                _motor.Log("gave_up");
                _motor.Respawn();
                return;
            }

            var to = _target - pos;
            to.y = 0f;
            if (to.magnitude < 0.75f || Time.time - _targetSetAt > retargetAfterSeconds) PickTarget();

            var v = _motor.Velocity;
            var horizontalSpeed = new Vector2(v.x, v.z).magnitude;
            _blockedFor = horizontalSpeed < 0.5f && _motor.Grounded ? _blockedFor + Time.deltaTime : 0f;

            var jump = _rng.NextDouble() < jumpChancePerSecond * Time.deltaTime;
            if (_blockedFor > jumpWhenBlockedAfter) jump = true;
            if (_blockedFor > retargetWhenBlockedAfter) PickTarget();

            _motor.SetInput(new Vector2(to.x, to.z).normalized, jump);
        }
    }
}
