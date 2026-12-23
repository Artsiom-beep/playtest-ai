using UnityEngine;

namespace PlaytestAI.Movement
{
    /// <summary>
    /// Lets bots play with the game's OWN player character, so its controller, its size and every
    /// script that looks for the player are tested too. The game adds one small subclass to its
    /// player object (an AI agent can write it from the player's scripts):
    /// <code>
    /// public class HeroBody : PlayerBody {
    ///     Hero _hero;
    ///     void Awake() => _hero = GetComponent&lt;Hero&gt;();
    ///     protected override void Drive(Vector3 direction, bool jump) { _hero.move = direction; _hero.jump |= jump; }
    /// }
    /// </code>
    /// A playtest then copies that object once per bot. In normal play the component does nothing.
    /// </summary>
    public abstract class PlayerBody : BotBody
    {
        Rigidbody _rb;
        CharacterController _cc;
        Collider _shape;
        Vector3 _velocity, _last;
        bool _driven;

        /// <summary>Do what the player's input would do. Called every physics step.</summary>
        /// <param name="direction">Where to go, in world space (y = 0), length 0..1.</param>
        protected abstract void Drive(Vector3 direction, bool jump);

        /// <summary>Called once on every bot's copy, before it plays: switch off what reads the
        /// keyboard, HUD hooks and the like. Cameras and audio listeners are already off.</summary>
        protected virtual void OnBecomeBot()
        {
        }

        /// <summary>1 m above the feet, like PlaytestAI's own capsule, whatever the pivot is.</summary>
        public override Vector3 Position
        {
            get
            {
                var p = transform.position;
                return _shape != null ? new Vector3(p.x, _shape.bounds.min.y + 1f, p.z) : p;
            }
        }

        public override Vector3 Velocity => _rb != null && !_rb.isKinematic ? _rb.linearVelocity : _velocity;

        /// <summary>Standing on something. Override if the controller knows better.</summary>
        protected virtual bool CheckGrounded()
        {
            if (_cc != null) return _cc.isGrounded;
            if (_shape == null) return false;
            var b = _shape.bounds;
            var radius = Mathf.Min(b.extents.x, b.extents.z) * 0.8f;
            foreach (var hit in Physics.SphereCastAll(b.center, radius, Vector3.down, b.extents.y - radius + 0.15f, ~0,
                         QueryTriggerInteraction.Ignore))
                if (hit.distance > 0f && hit.collider.GetComponentInParent<BotBody>() == null) return true;
            return false;
        }

        /// <summary>A copy of the game's player, ready to be driven by a bot.</summary>
        public static PlayerBody Copy(PlayerBody template, Vector3 position, string name)
        {
            var body = Instantiate(template, template.transform.parent);
            body.name = name;
            body.gameObject.SetActive(true);
            foreach (var c in body.GetComponentsInChildren<Camera>(true)) c.enabled = false;
            foreach (var a in body.GetComponentsInChildren<AudioListener>(true)) a.enabled = false;
            body._rb = body.GetComponent<Rigidbody>();
            body._cc = body.GetComponent<CharacterController>();
            body._shape = body._cc != null ? body._cc : SolidCollider(body);
            body._driven = true;
            Physics.SyncTransforms();
            body.Place(position);
            body._last = body.transform.position;
            body.OnBecomeBot();
            return body;
        }

        static Collider SolidCollider(Component body)
        {
            foreach (var c in body.GetComponentsInChildren<Collider>())
                if (!c.isTrigger) return c;
            return null;
        }

        protected override void OnEnable()
        {
            if (_driven) base.OnEnable(); // the human's player is not a bot
        }

        protected override void Start()
        {
            if (_driven) base.Start();
        }

        protected virtual void FixedUpdate()
        {
            if (!_driven) return;
            _velocity = (transform.position - _last) / Time.fixedDeltaTime;
            _last = transform.position;
            Grounded = CheckGrounded();
            if (JumpInput && Grounded) Log("jump");
            Drive(new Vector3(MoveInput.x, 0f, MoveInput.y), JumpInput && Grounded);
            RespawnIfFallen();
        }

        protected override void Place(Vector3 position)
        {
            var target = position + (transform.position - Position);
            if (_cc != null) _cc.enabled = false; // it would undo the move
            if (_rb != null)
            {
                if (!_rb.isKinematic) _rb.linearVelocity = Vector3.zero;
                _rb.position = target;
            }
            transform.position = target;
            if (_cc != null) _cc.enabled = true;
            _last = target;
            Physics.SyncTransforms();
        }
    }
}
