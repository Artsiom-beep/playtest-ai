using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace EmberKeeper
{
    /// <summary>The human player: WASD / arrows, Space to jump. The camera follows.</summary>
    [RequireComponent(typeof(Rigidbody))]
    public class PlayerInput : MonoBehaviour
    {
        public float speed = 6f, jump = 6f;
        public Vector3 cameraOffset = new Vector3(0f, 13f, -10f);
        /// <summary>Not the keyboard but something else (a test bot) sets <see cref="move"/> and calls Jump.</summary>
        public bool remote;
        public Vector2 move;
        Rigidbody _body;
        bool _jump;

        public void Jump() => _jump = true;

        void Start() => _body = GetComponent<Rigidbody>();

        void Update()
        {
            if (remote) return;
            move = Move();
            if (JumpPressed()) Jump();
        }

        void FixedUpdate()
        {
            var velocity = Vector2.ClampMagnitude(move, 1f) * speed;
            var grounded = Physics.Raycast(transform.position, Vector3.down, 1.1f, ~0, QueryTriggerInteraction.Ignore);
            _body.linearVelocity = new Vector3(velocity.x, _jump && grounded ? jump : _body.linearVelocity.y, velocity.y);
            _jump = false;
        }

        void LateUpdate()
        {
            var cam = Camera.main;
            if (remote || cam == null || !Application.isFocused) return;
            cam.transform.SetPositionAndRotation(transform.position + cameraOffset, Quaternion.Euler(52f, 0f, 0f));
        }

#if ENABLE_INPUT_SYSTEM
        static Vector2 Move()
        {
            var k = Keyboard.current;
            if (k == null) return Vector2.zero;
            float Axis(bool plus, bool minus) => (plus ? 1f : 0f) - (minus ? 1f : 0f);
            return new Vector2(Axis(k.dKey.isPressed || k.rightArrowKey.isPressed, k.aKey.isPressed || k.leftArrowKey.isPressed),
                Axis(k.wKey.isPressed || k.upArrowKey.isPressed, k.sKey.isPressed || k.downArrowKey.isPressed));
        }

        static bool JumpPressed() => Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame;
#else
        static Vector2 Move() => new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical"));
        static bool JumpPressed() => Input.GetKeyDown(KeyCode.Space);
#endif
    }
}
