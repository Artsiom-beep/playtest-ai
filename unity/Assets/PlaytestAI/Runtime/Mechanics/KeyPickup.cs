using PlaytestAI.Telemetry;
using UnityEngine;

namespace PlaytestAI.Mechanics
{
    /// <summary>A key: interact to take it (up to <see cref="maxKeys"/>); it comes back later.</summary>
    public class KeyPickup : Interactable, IDynamicPart
    {
        public float respawnSeconds = 8f;
        public int maxKeys = 3;

        float _takenAt = float.NegativeInfinity;
        Renderer _renderer;

        public bool Available => Time.time - _takenAt >= respawnSeconds;

        void Awake() => _renderer = GetComponent<Renderer>();

        public override void Interact(GameObject actor)
        {
            if (!Available) return;
            var inventory = Inventory.Of(actor);
            if (inventory.keys >= maxKeys) return;
            inventory.keys++;
            _takenAt = Time.time;
            // The value is the key count after the event: rules follow it as a counter.
            PlaytestEvents.Log(actor, "key_picked", name, inventory.keys);
        }

        void Update()
        {
            if (_renderer != null) _renderer.enabled = Available;
        }
    }
}
