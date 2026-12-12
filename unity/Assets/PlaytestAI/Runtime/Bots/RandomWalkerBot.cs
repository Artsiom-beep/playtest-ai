using PlaytestAI.Movement;
using UnityEngine;

namespace PlaytestAI.Bots
{
    /// <summary>
    /// Baseline tester: walks to random points in the arena and jumps now and then.
    /// No learning. It is the "before" in the coverage comparison with <see cref="ExplorerAgent"/>.
    /// </summary>
    [RequireComponent(typeof(BotMotor))]
    public class RandomWalkerBot : MonoBehaviour
    {
        public Bounds arena = new Bounds(Vector3.zero, new Vector3(38f, 10f, 38f));
        [Range(0f, 1f)] public float jumpChancePerSecond = 0.15f;
        public float retargetAfterSeconds = 8f;
        public int seed;

        BotMotor _motor;
        System.Random _rng;
        Vector3 _target;
        float _targetSetAt;

        void Awake()
        {
            _motor = GetComponent<BotMotor>();
            _rng = new System.Random(seed != 0 ? seed : GetInstanceID());
            _motor.Respawned += PickTarget;
        }

        void OnDestroy()
        {
            if (_motor != null) _motor.Respawned -= PickTarget;
        }

        void Start() => PickTarget();

        void PickTarget()
        {
            _target = new Vector3(
                Mathf.Lerp(arena.min.x, arena.max.x, (float)_rng.NextDouble()),
                0f,
                Mathf.Lerp(arena.min.z, arena.max.z, (float)_rng.NextDouble()));
            _targetSetAt = Time.time;
        }

        void Update()
        {
            var to = _target - transform.position;
            to.y = 0f;
            if (to.magnitude < 0.75f || Time.time - _targetSetAt > retargetAfterSeconds) PickTarget();
            var dir = new Vector2(to.x, to.z).normalized;
            var jump = _rng.NextDouble() < jumpChancePerSecond * Time.deltaTime;
            _motor.SetInput(dir, jump);
        }
    }
}
