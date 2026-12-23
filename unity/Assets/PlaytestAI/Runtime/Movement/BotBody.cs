using System;
using System.Collections.Generic;
using PlaytestAI.Telemetry;
using UnityEngine;

namespace PlaytestAI.Movement
{
    /// <summary>
    /// The character a bot controls. Two kinds: PlaytestAI's own capsule (<see cref="BotMotor"/>)
    /// and the game's own player (<see cref="PlayerBody"/>, a small adapter in the game).
    /// </summary>
    public abstract class BotBody : MonoBehaviour, ITelemetrySource
    {
        public string botId = "bot";
        [Tooltip("Respawn below this height. Must be well under the run's kill_y (-10) so that " +
                 "telemetry captures the bot below kill_y before it is teleported back.")]
        public float respawnY = -30f;
        [Header("Abilities (switched on by the scene's PlaytestActions)")]
        public bool canDash;

        protected Vector2 MoveInput;
        protected bool JumpInput;
        protected Vector3 SpawnPosition;

        public string BotId => botId;
        public abstract Vector3 Position { get; }
        public abstract Vector3 Velocity { get; }
        public bool Grounded { get; protected set; }
        public Vector3 Input => new Vector3(MoveInput.x, MoveInput.y, JumpInput ? 1f : 0f);

        /// <summary>Raised after the bot was moved back to its spawn point.</summary>
        public event Action Respawned;

        protected virtual void OnEnable()
        {
            if (TelemetryRecorder.Instance != null) TelemetryRecorder.Instance.Register(this);
        }

        protected virtual void Start()
        {
            // Recorder may be created after this bot (spawn order); register again, it is idempotent.
            if (TelemetryRecorder.Instance != null) TelemetryRecorder.Instance.Register(this);
        }

        protected virtual void OnDisable()
        {
            if (TelemetryRecorder.Instance != null) TelemetryRecorder.Instance.Unregister(this);
        }

        public void SetSpawn(Vector3 position) => SpawnPosition = position;

        /// <param name="move">Desired horizontal direction, magnitude 0..1 (x, z).</param>
        public void SetInput(Vector2 move, bool jump)
        {
            MoveInput = Vector2.ClampMagnitude(move, 1f);
            JumpInput = jump;
        }

        public virtual bool Dash(Vector3 direction) => false;

        /// <summary>The interact button: uses the nearest lever, key or door within reach.</summary>
        public virtual bool Interact()
        {
            var target = PlaytestAI.Mechanics.Interactable.Nearest(Position);
            if (target == null) return false;
            target.Interact(gameObject);
            return true;
        }

        /// <summary>Put the character somewhere (position = 1 m above its feet).</summary>
        protected abstract void Place(Vector3 position);

        public void Respawn()
        {
            Place(SpawnPosition);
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
            Place(position);
            Log("teleport");
        }

        protected void RespawnIfFallen()
        {
            if (Position.y >= respawnY) return;
            Log("fell_out_of_world");
            Respawn();
        }

        /// <summary>
        /// Bots pass through each other. Each one stands for a single player: a crowd that pushes
        /// bots over a 2.6 m wall or into a corner finds bugs no player can have.
        /// </summary>
        public static void IgnoreEachOther(IReadOnlyList<BotBody> bots)
        {
            var shapes = new List<Collider[]>();
            foreach (var b in bots) shapes.Add(b.GetComponentsInChildren<Collider>());
            for (var i = 0; i < shapes.Count; i++)
            for (var j = i + 1; j < shapes.Count; j++)
                foreach (var a in shapes[i])
                foreach (var b in shapes[j])
                    Physics.IgnoreCollision(a, b);
        }

        public void Log(string eventName)
        {
            if (TelemetryRecorder.Instance != null) TelemetryRecorder.Instance.LogEvent(this, eventName);
        }
    }
}
