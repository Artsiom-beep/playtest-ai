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
    // Needs a BotBody next to it: PlaytestAI's own (BotMotor) or the game's player (PlayerBody).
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
        /// <summary>Optional: the part of the level this run is about; goals stay there.</summary>
        public System.Func<Vector3, bool> goalsNear;
        const float DetourSeconds = 2.5f;

        /// <summary>Optional: walk around walls along a route instead of straight at the target.</summary>
        public RouteFinder routes;
        /// <summary>Chance to go somewhere the long way round, through a random place near it: the
        /// side routes nobody designed for are where many bugs are.</summary>
        [Range(0f, 1f)] public float sideRouteChance = 0.35f;
        const float RouteTargetSeconds = 20f; // a route is longer than a straight line
        readonly System.Collections.Generic.List<Vector3> _route = new System.Collections.Generic.List<Vector3>();
        int _corner;
        float _routeAt = float.NegativeInfinity;
        Vector3 _routeTo, _cornerFrom; // where the leg to the current corner began
        // Pushing at something makes some players tremble: they have speed but get nowhere. Only
        // for bots without goals: those with one keep trying (hopping at a crate is how they get up).
        const float NowhereSeconds = 2f, NowhereMetres = 0.75f;
        Vector3 _progressAt;
        float _progressSince;
        Vector3? _via;
        const float ClimbSeconds = 8f, LeapSeconds = 4f;
        bool _climb; // the detour leads up on something
        float _leapUntil; // from up there straight at the goal, over whatever is in the way

        // A goal that cannot be reached (a shut door, a rock that only looks climbable) keeps pulling
        // a bot back to the same spot, and there it looks trapped. A player walks off and comes back
        // later. A bot that really is trapped cannot walk off, so it is still found.
        const float TurnAwayAfter = 6f, TurnAwayFromClimbAfter = 10f, TurnAwayMetres = 6f, TurnAwaySeconds = 10f;
        Vector3 _hereAt;
        float _hereSince;
        bool _turnedAway;
        float _turnedAwayAt;

        GoalPlan _plan;
        bool _wander = true, _onGoal;
        PlaytestAI.Mechanics.Interactable _targetObject;

        BotBody _motor;
        Collider _shape;
        System.Random _rng;
        Vector3 _target;
        float _targetSetAt;
        float _blockedFor;
        Vector3 _anchor;
        float _anchorSince;

        void Awake()
        {
            _motor = GetComponent<BotBody>();
            _shape = GetComponentInChildren<Collider>();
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
            if (goals != null && goals.Count > 0) _plan = new GoalPlan(goals, _rng, gameObject, goalVisits, goalsNear);
            OnRespawned();
        }

        void OnRespawned()
        {
            _plan?.Reset();
            _anchor = transform.position;
            _anchorSince = Time.time;
            _hereAt = transform.position;
            _hereSince = Time.time;
            _turnedAway = false;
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
            if (_plan != null && !_turnedAway && blockedDirection == null && !_wander && _plan.Begin())
            {
                _wander = true;
                _targetObject = null;
                _targetSetAt = Time.time;
                _blockedFor = 0f;
                _onGoal = true;
                _target = _plan.Target.position;
                ChooseSideRoute();
                return;
            }
            _onGoal = false;
            _wander = false;
            const int tries = 6;
            for (var i = 0; i < tries; i++)
            {
                DrawTarget();
                if (blockedDirection == null)
                {
                    ChooseSideRoute();
                    return;
                }
                _via = null;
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
            _climb = false;
            if (_turnedAway)
            {
                _target = PlaceAwayFrom(_hereAt);
                return;
            }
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
            // Something is in the way of a goal: try other ways in, close to it.
            if (routes != null && routes.Ready && _plan?.Target != null)
            {
                var feet = Feet(transform.position);
                if (routes.TryPlaceNear(feet, _plan.Target.position, 12f, _rng, out _target))
                {
                    _climb = _target.y - feet.y > RouteFinder.HigherPlace;
                    return;
                }
            }
            _target = RandomPlace();
        }

        Vector3 Feet(Vector3 pos) => _shape != null ? new Vector3(pos.x, _shape.bounds.min.y, pos.z) : pos;

        Vector3 RandomPlace()
        {
            if (targets != null && targets.Count > 0) return targets[_rng.Next(targets.Count)];
            return new Vector3(
                Mathf.Lerp(arena.min.x, arena.max.x, (float)_rng.NextDouble()),
                0f,
                Mathf.Lerp(arena.min.z, arena.max.z, (float)_rng.NextDouble()));
        }

        /// <summary>A random place at least <see cref="TurnAwayMetres"/> from a spot, if there is one
        /// that a route leads to.</summary>
        Vector3 PlaceAwayFrom(Vector3 spot)
        {
            var place = RandomPlace();
            for (var i = 0; i < 10; i++, place = RandomPlace())
            {
                if (Flat(place - spot).magnitude < TurnAwayMetres) continue;
                if (routes == null || !routes.Ready) break;
                _way.Clear();
                if (routes.Find(Feet(transform.position), place, _way)) break;
            }
            return place;
        }

        readonly System.Collections.Generic.List<Vector3> _way = new System.Collections.Generic.List<Vector3>();

        static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        void ChooseSideRoute()
        {
            _via = null;
            _routeAt = float.NegativeInfinity;
            if (routes == null || _rng.NextDouble() >= sideRouteChance) return;
            var middle = (transform.position + _target) / 2f;
            for (var i = 0; i < 6; i++)
            {
                var p = RandomPlace();
                if (Flat(p - middle).magnitude > 15f) continue;
                _via = p;
                return;
            }
        }

        /// <summary>Where to walk now: the next corner of the route, or straight at the target
        /// when there is none (no routes, or as close as a route gets: a shut door).</summary>
        Vector3 Steer(Vector3 pos)
        {
            if (routes == null || !routes.Ready || (_onGoal && Time.time < _leapUntil)) return _target;
            if (_via.HasValue && Flat(_via.Value - pos).magnitude < 1.2f)
            {
                _via = null;
                _routeAt = float.NegativeInfinity;
            }
            var newTarget = (_target - _routeTo).sqrMagnitude > 1f;
            if (!_motor.Grounded)
            {
                // In the air the nearest floor may be the top of the platform the bot jumps at:
                // a route from there leads straight into its side.
                if (newTarget || _corner >= _route.Count) return _via ?? _target;
            }
            else if (Time.time - _routeAt > 3f || newTarget)
            {
                _routeAt = Time.time;
                _routeTo = _target;
                _corner = 0;
                _cornerFrom = pos;
                _route.Clear();
                var feet = Feet(pos);
                if (_via.HasValue && !routes.Find(feet, _via.Value, _route)) _via = null; // no way there
                if (!_via.HasValue)
                {
                    _route.Clear();
                    routes.Find(feet, _target, _route);
                }
            }
            while (_corner < _route.Count && Passed(_route[_corner], pos)) _cornerFrom = _route[_corner++];
            return _corner < _route.Count ? _route[_corner] : _via ?? _target;
        }

        /// <summary>At the corner, or already past it: a fast player with inertia overshoots, and
        /// one that has to come within 30 cm circles around the corner forever.</summary>
        bool Passed(Vector3 corner, Vector3 pos)
        {
            var left = Flat(corner - pos);
            return left.magnitude < 0.3f || (left.magnitude < 1.5f && Vector3.Dot(left, Flat(corner - _cornerFrom)) < 0f);
        }

        void TurnAwayIfHeldUp(Vector3 pos)
        {
            var gone = Flat(pos - _hereAt).magnitude;
            if (_turnedAway)
            {
                if (gone < TurnAwayMetres && Time.time - _turnedAwayAt < TurnAwaySeconds) return;
                _turnedAway = false;
                _wander = false; // and back to the goal
            }
            else if (gone < 2.5f)
            {
                // Getting up on something takes longer, and is how players get over a wall.
                var climbing = _climb || (_onGoal && Time.time < _leapUntil);
                if (Time.time - _hereSince < (climbing ? TurnAwayFromClimbAfter : TurnAwayAfter)) return;
                _turnedAway = true;
                _turnedAwayAt = Time.time;
                _leapUntil = 0f;
            }
            else
            {
                _hereAt = pos;
                _hereSince = Time.time;
                return;
            }
            _hereSince = Time.time;
            if (!_turnedAway) _hereAt = pos;
            PickTarget();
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
                    _progressSince = Time.time;
                    _hereSince = Time.time; // waiting is not being held up
                    _motor.SetInput(Vector2.zero, false);
                    return;
                }
                if (_plan.Target != null) _target = _plan.Target.position;
                else PickTarget(); // finished or given up
            }

            if (_plan != null) TurnAwayIfHeldUp(pos);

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
            var patience = _climb ? ClimbSeconds : _turnedAway ? TurnAwaySeconds : _plan?.Target != null ? DetourSeconds
                : routes != null ? RouteTargetSeconds : retargetAfterSeconds;
            var there = to.magnitude < 0.75f && (!_climb || Feet(pos).y > _target.y - 0.4f);
            if (!_onGoal && (there || Time.time - _targetSetAt > patience))
            {
                if (_climb && there) _leapUntil = Time.time + LeapSeconds;
                _climb = false;
                PickTarget();
            }
            if (routes != null) to = Flat(Steer(pos) - pos);

            var v = _motor.Velocity;
            // On the way to a goal only progress counts: sliding along a shut gate is being blocked.
            var horizontalSpeed = _onGoal ? Vector3.Dot(v, to.normalized) : new Vector2(v.x, v.z).magnitude;
            // Blocked = no horizontal progress, in the air too: a bot that jumps at a wall is
            // still blocked (counting only on the ground reset the timer at every jump, and bots
            // hopped at a closed door until retargetAfterSeconds).
            _blockedFor = horizontalSpeed < 0.5f ? _blockedFor + Time.deltaTime : 0f;

            var jump = _rng.NextDouble() < jumpChancePerSecond * Time.deltaTime;
            if (_blockedFor > jumpWhenBlockedAfter) jump = true;
            if (_motor.canDash && (_blockedFor > jumpWhenBlockedAfter ||
                                   _rng.NextDouble() < dashChancePerSecond * Time.deltaTime))
                _motor.Dash(new Vector3(to.x, 0f, to.z)); // blocked: players try to dash past it
            if ((_plan != null && !_turnedAway) || Flat(pos - _progressAt).magnitude > NowhereMetres)
            {
                _progressAt = pos;
                _progressSince = Time.time;
            }
            if (_blockedFor > retargetWhenBlockedAfter || Time.time - _progressSince > NowhereSeconds)
            {
                _progressSince = Time.time;
                // A player at a closed door tries to open it before turning away.
                if (useInteractables) _motor.Interact();
                PickTarget(blockedDirection: new Vector3(to.x, 0f, to.z));
            }

            _motor.SetInput(new Vector2(to.x, to.z).normalized, jump);
        }
    }
}
