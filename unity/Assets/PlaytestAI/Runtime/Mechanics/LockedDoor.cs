using PlaytestAI.Telemetry;
using UnityEngine;

namespace PlaytestAI.Mechanics
{
    /// <summary>A door that opens for a key (interact with it). Rule: unlocking spends a key.</summary>
    [RequireComponent(typeof(Door))]
    public class LockedDoor : Interactable
    {
        [Tooltip("False = PLANTED BUG (item_not_consumed): the door opens but the key is not " +
                 "taken, so one key opens it forever.")]
        public bool consumesKey = true;

        Door _door;

        Door Door => _door != null ? _door : _door = GetComponent<Door>();

        public override void Interact(GameObject actor)
        {
            if (Door.IsRaised) return;
            var inventory = Inventory.Of(actor);
            if (inventory.keys <= 0)
            {
                PlaytestEvents.Log(actor, "door_locked", name, inventory.keys);
                return;
            }
            if (consumesKey) inventory.keys--;
            PlaytestEvents.Log(actor, "door_unlocked", name, inventory.keys);
            Door.Open(actor);
        }
    }
}
