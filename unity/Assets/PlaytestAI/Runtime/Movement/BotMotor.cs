using PlaytestAI.Telemetry;
using UnityEngine;

namespace PlaytestAI.Movement
{
    /// <summary>
    /// Shared Rigidbody movement for every controller (random bot, ML explorer, NPC, player).
    /// Controllers only call <see cref="SetInput"/>; the motor does physics, ground checks,
    /// respawn and telemetry. Same motor for all = telemetry is comparable between them.
    /// </summary>
    [RequireComponent(typeof(Rigidbody), typeof(CapsuleCollider))]
    public class BotMotor : MonoBehaviour, ITelemetrySource
    {
        public string botId = "bot";
        public float moveSpeed = 5f;
        public float jumpVelocity = 6f;
        [Tooltip("Respawn below this height. Must be well under the run's kill_y (-10) so that " +
                 "telemetry captures the bot below kill_y before it is teleported back.")]
        public float respawnY = -30f;
        public LayerMask groundMask = ~0;

        [Header("Abilities (switched on by the scene's PlaytestActions)")]
        public bool canDash;
        public float dashDistance = 5f;
        public float dashCooldown = 1f;
        [Tooltip("What stops a dash. Default layer only, which is the PLANTED BUG (wall_clip) of " +
                 "the mechanics lab: its glass panes are on the TransparentFX layer, missing here, " +
                 "so a dash goes through them while walking into them is blocked.")]
        public LayerMask dashBlockers = 1; // Default
        float _lastDash = float.NegativeInfinity;

        Rigidbody _rb;
        CapsuleCollider _capsule;
        Vector2 _move;
        bool _jump;
        Vector3 _spawn;

        public string BotId => botId;
        public Vector3 Position => transform.position;
        public Vector3 Velocity => _rb != null ? _rb.linearVelocity : Vector3.zero;
        public bool Grounded { get; private set; }
        public Vector3 Input => new Vector3(_move.x, _move.y, _jump ? 1f : 0f);

        /// <summary>Raised after the bot was moved back to its spawn point.</summary>
        public event System.Action Respawned;

        void Awake()
        {
            _rb = GetComponent<Rigidbody>();
            _capsule = GetComponent<CapsuleCollider>();
            _rb.constraints = RigidbodyConstraints.FreezeRotation;
            _rb.interpolation = RigidbodyInterpolation.Interpolate;
            // Frictionless capsule, like real character controllers. With default friction a
            // bot pressed against a wall sticks to it and cannot jump up, which showed up in
            // benchmarks as hundreds of false "stuck" findings at platform sides.
            _capsule.sharedMaterial = NoFriction;
            _spawn = transform.position;
        }

        static readonly RaycastHit[] GroundHits = new RaycastHit[8];
        static PhysicsMaterial _noFriction;

        static PhysicsMaterial NoFriction => _noFriction ??= new PhysicsMaterial("BotNoFriction")
        {
            dynamicFriction = 0f,
            staticFriction = 0f,
            frictionCombine = PhysicsMaterialCombine.Minimum,
            bounceCombine = PhysicsMaterialCombine.Minimum,
        };

        void OnEnable()
        {
            if (TelemetryRecorder.Instance != null) TelemetryRecorder.Instance.Register(this);
        }

        void Start()
        {
            // Recorder may be created after this bot (spawn order); register again, it is idempotent.
            if (TelemetryRecorder.Instance != null) TelemetryRecorder.Instance.Register(this);
        }

        void OnDisable()
        {
            if (TelemetryRecorder.Instance != null) TelemetryRecorder.Instance.Unregister(this);
        }

        public void SetSpawn(Vector3 position) => _spawn = position;

        /// <param name="move">Desired horizontal direction, magnitude 0..1 (x, z).</param>
        public void SetInput(Vector2 move, bool jump)
        {
            _move = Vector2.ClampMagnitude(move, 1f);
            _jump = jump;
        }

        /// <summary>
        /// Dash: a short teleport along <paramref name="direction"/> (horizontal), stopped by
        /// <see cref="dashBlockers"/>. Fast movement abilities are usually done like this, and
        /// their own collision check is where wall clips come from.
        /// </summary>
        public bool Dash(Vector3 direction)
        {
            direction.y = 0f;
            if (!canDash || Time.time - _lastDash < dashCooldown || direction.sqrMagnitude < 0.01f) return false;
            direction.Normalize();
            var centre = transform.position + _capsule.center;
            var distance = DashDistance(centre, direction, _capsule.radius * 0.9f, dashDistance, dashBlockers);
            var target = transform.position + direction * distance;
            _rb.position = target;
            transform.position = target;
            _lastDash = Time.time;
            Log("dash");
            return true;
        }

        /// <summary>How far a dash goes before a blocker (a sphere cast at body height).</summary>
        public static float DashDistance(Vector3 centre, Vector3 direction, float radius, float maxDistance,
            LayerMask blockers)
        {
            return Physics.SphereCast(centre, radius, direction, out var hit, maxDistance, blockers,
                QueryTriggerInteraction.Ignore)
                ? Mathf.Max(0f, hit.distance - 0.05f)
                : maxDistance;
        }

        /// <summary>The interact button: uses the nearest lever, key or door within reach.</summary>
        public bool Interact()
        {
            var target = PlaytestAI.Mechanics.Interactable.Nearest(transform.position);
            if (target == null) return false;
            target.Interact(gameObject);
            return true;
        }

        void FixedUpdate()
        {
            Grounded = CheckGrounded();
            var v = _rb.linearVelocity;
            v.x = _move.x * moveSpeed;
            v.z = _move.y * moveSpeed;
            if (_jump && Grounded)
            {
                v.y = jumpVelocity;
                Log("jump");
            }
            _rb.linearVelocity = v;

            if (transform.position.y < respawnY)
            {
                Log("fell_out_of_world");
                Respawn();
            }
        }

        bool CheckGrounded()
        {
            var radius = _capsule.radius * 0.9f;
            var origin = transform.position + _capsule.center;
            var distance = _capsule.height * 0.5f - radius + 0.1f;
            var n = Physics.SphereCastNonAlloc(origin, radius, Vector3.down, GroundHits, distance, groundMask,
                QueryTriggerInteraction.Ignore);
            for (var i = 0; i < n; i++)
            {
                var hit = GroundHits[i];
                // distance 0 = overlapping at the start (own capsule, a wall it is pressed into):
                // not ground, same as Physics.SphereCast.
                if (hit.distance <= 0f || hit.collider == _capsule) continue;
                // Another character is not ground. Before this check, trained explorers crowding a
                // corner stood on each other's heads, jumped onto the 3 m outer wall and left the
                // level (out_of_bounds, docs/bug-taxonomy.md). Round frictionless heads: they slide off.
                if (hit.collider.GetComponentInParent<BotMotor>() != null) continue;
                return true;
            }
            return false;
        }

        public void Respawn()
        {
            _rb.linearVelocity = Vector3.zero;
            _rb.position = _spawn;
            transform.position = _spawn;
            Log("respawn");
            Respawned?.Invoke();
        }

        /// <summary>
        /// Move somewhere else on purpose (ML-Agents episode resets). Not a respawn, but logged
        /// as "teleport" when telemetry records (demonstration runs), so the wall-clip check does
        /// not take the jump for movement through walls.
        /// </summary>
        public void Teleport(Vector3 position)
        {
            _rb.linearVelocity = Vector3.zero;
            _rb.position = position;
            transform.position = position;
            Log("teleport");
        }

        public void Log(string eventName)
        {
            if (TelemetryRecorder.Instance != null) TelemetryRecorder.Instance.LogEvent(this, eventName);
        }
    }
}
