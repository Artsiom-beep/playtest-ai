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

        [Header("Abilities (used only if the scene has them: PlaytestActions)")]
        [Tooltip("Go to levers, keys and doors and press interact.")]
        public bool useInteractables;
        [Tooltip("Chance that a new target is something to use rather than a place.")]
        [Range(0f, 1f)] public float interactTargetChance = 0.35f;
        [Tooltip("Dashes per second while walking (and always when blocked), if the motor can dash.")]
        public float dashChancePerSecond = 0.25f;

        /// <summary>Optional: what players do in this game. Between two goals the bot still goes to
        /// one random place, and it takes a detour when something is in the way.</summary>
        public System.Collections.Generic.IReadOnlyList<PlaytestGoal> goals;
        /// <summary>Shared by the goal bots of a run (see <see cref="GoalPlan"/>).</summary>
        public System.Collections.Generic.Dictionary<Transform, int> goalVisits =
            new System.Collections.Generic.Dictionary<Transform, int>();
        const float DetourSeconds = 2.5f;

        GoalPlan _plan;
        bool _wander = true, _onGoal;
        PlaytestAI.Mechanics.Interactable _targetObject;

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
            _plan?.Dispose();
        }

        void Start()
        {
            // Seed is assigned by PlaytestSession after Instantiate, so create the RNG here.
            _rng = new System.Random(seed != 0 ? seed : GetInstanceID());
            if (goals != null && goals.Count > 0) _plan = new GoalPlan(goals, _rng, gameObject, goalVisits);
            OnRespawned();
        }

        void OnRespawned()
        {
            _plan?.Reset();
            _anchor = transform.position;
            _anchorSince = Time.time;
            _blockedFor = 0f;
            if (_rng != null) PickTarget();
        }

        /// <summary>
        /// New target. After being blocked, a player turns away from the obstacle: draw a few
        /// targets and keep the first one that is not in the blocked direction (more than ~75°
        /// off). Without this, in a level of rooms most targets lie behind the same wall and bots
        /// pressed against it until the stuck detector fired.
        /// </summary>
        void PickTarget(Vector3? blockedDirection = null)
        {
            // Goal bots: goals and random places take turns; blocked = a random place first.
            if (_plan != null && blockedDirection == null && !_wander && _plan.Begin())
            {
                _wander = true;
                _targetObject = null;
                _targetSetAt = Time.time;
                _blockedFor = 0f;
                _onGoal = true;
                return;
            }
            _onGoal = false;
            _wander = false;
            const int tries = 6;
            for (var i = 0; i < tries; i++)
            {
                DrawTarget();
                if (blockedDirection == null) return;
                var to = _target - transform.position;
                to.y = 0f;
                if (Vector3.Dot(to.normalized, blockedDirection.Value.normalized) < 0.25f) return;
            }
        }

        void DrawTarget()
        {
            _targetSetAt = Time.time;
            _blockedFor = 0f;
            _targetObject = null;
            // A curious player goes to things that look usable. All of them, buggy or not:
            // nothing here knows which ones are broken. (No RNG draw without interactables,
            // so runs of scenes without them are unchanged.)
            var usable = PlaytestAI.Mechanics.Interactable.All;
            if (useInteractables && usable.Count > 0 && _rng.NextDouble() < interactTargetChance)
            {
                _targetObject = usable[_rng.Next(usable.Count)];
                _target = _targetObject.transform.position;
                return;
            }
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

            if (_onGoal)
            {
                if (_plan.Tick(pos, () => _motor.Interact()))
                {
                    _blockedFor = 0f;
                    _motor.SetInput(Vector2.zero, false);
                    return;
                }
                if (_plan.Target != null) _target = _plan.Target.position;
                else PickTarget(); // finished or given up
            }

            var to = _target - pos;
            to.y = 0f;
            if (_targetObject != null && Vector3.Distance(pos, _targetObject.transform.position) <
                PlaytestAI.Mechanics.Interactable.Reach - 0.2f)
            {
                _motor.Interact();
                PickTarget();
                to = _target - pos;
                to.y = 0f;
            }
            // A detour from an unfinished goal is short.
            var patience = _plan?.Target != null ? DetourSeconds : retargetAfterSeconds;
            if (!_onGoal && (to.magnitude < 0.75f || Time.time - _targetSetAt > patience)) PickTarget();

            var v = _motor.Velocity;
            var horizontalSpeed = new Vector2(v.x, v.z).magnitude;
            // Blocked = no horizontal progress, in the air too: a bot that jumps at a wall is
            // still blocked (counting only on the ground reset the timer at every jump, and bots
            // hopped at a closed door until retargetAfterSeconds).
            _blockedFor = horizontalSpeed < 0.5f ? _blockedFor + Time.deltaTime : 0f;

            var jump = _rng.NextDouble() < jumpChancePerSecond * Time.deltaTime;
            if (_blockedFor > jumpWhenBlockedAfter) jump = true;
            if (_motor.canDash && (_blockedFor > jumpWhenBlockedAfter ||
                                   _rng.NextDouble() < dashChancePerSecond * Time.deltaTime))
                _motor.Dash(new Vector3(to.x, 0f, to.z)); // blocked: players try to dash past it
            if (_blockedFor > retargetWhenBlockedAfter)
            {
                // A player at a closed door tries to open it before turning away.
                if (useInteractables) _motor.Interact();
                PickTarget(blockedDirection: new Vector3(to.x, 0f, to.z));
            }

            _motor.SetInput(new Vector2(to.x, to.z).normalized, jump);
        }
    }
}
