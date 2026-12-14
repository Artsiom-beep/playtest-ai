using PlaytestAI.Telemetry;
using UnityEngine;

namespace PlaytestAI.Mechanics
{
    /// <summary>Pull it (interact) and its door opens. Rule: a pulled lever opens its door.</summary>
    public class Lever : Interactable
    {
        public Door door;
        [Tooltip("The lever's own animation time: pulls closer together are ignored.")]
        public float pullSeconds = 0.5f;

        float _lastPull = float.NegativeInfinity;

        public override void Interact(GameObject actor)
        {
            if (door == null || Time.time - _lastPull < pullSeconds) return;
            _lastPull = Time.time;
            PlaytestEvents.Log(actor, "lever_pulled", door.name);
            door.Open(actor);
        }
    }
}
