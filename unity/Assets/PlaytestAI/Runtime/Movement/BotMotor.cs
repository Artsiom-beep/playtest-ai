using UnityEngine;

namespace PlaytestAI.Movement
{
    /// <summary>
    /// PlaytestAI's own character: shared Rigidbody movement for every controller (random bot, ML explorer, NPC, player).
    /// Controllers only call <see cref="SetInput"/>; the motor does physics, ground checks,
    /// respawn and telemetry. Same motor for all = telemetry is comparable between them.
    /// </summary>
    [RequireComponent(typeof(Rigidbody), typeof(CapsuleCollider))]
    public class BotMotor : BotBody
    {
        public float moveSpeed = 5f;
        public float jumpVelocity = 6f;
        public LayerMask groundMask = ~0;

        [Header("Dash")]
        public float dashDistance = 5f;
        public float dashCooldown = 1f;
        [Tooltip("What stops a dash. Default layer only, which is the PLANTED BUG (wall_clip) of " +
                 "the mechanics lab: its glass panes are on the TransparentFX layer, missing here, " +
                 "so a dash goes through them while walking into them is blocked.")]
        public LayerMask dashBlockers = 1; // Default
        float _lastDash = float.NegativeInfinity;

        Rigidbody _rb;
        CapsuleCollider _capsule;

        public override Vector3 Position => transform.position;
        public override Vector3 Velocity => _rb != null ? _rb.linearVelocity : Vector3.zero;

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
            SpawnPosition = transform.position;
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

        /// <summary>
        /// Dash: a short teleport along <paramref name="direction"/> (horizontal), stopped by
        /// <see cref="dashBlockers"/>. Fast movement abilities are usually done like this, and
        /// their own collision check is where wall clips come from.
        /// </summary>
        public override bool Dash(Vector3 direction)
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

        void FixedUpdate()
        {
            Grounded = CheckGrounded();
            var v = _rb.linearVelocity;
            v.x = MoveInput.x * moveSpeed;
            v.z = MoveInput.y * moveSpeed;
            if (JumpInput && Grounded)
            {
                v.y = jumpVelocity;
                Log("jump");
            }
            _rb.linearVelocity = v;

            RespawnIfFallen();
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
                if (hit.collider.GetComponentInParent<BotBody>() != null) continue;
                return true;
            }
            return false;
        }

        protected override void Place(Vector3 position)
        {
            _rb.linearVelocity = Vector3.zero;
            _rb.position = position;
            transform.position = position;
        }
    }
}
