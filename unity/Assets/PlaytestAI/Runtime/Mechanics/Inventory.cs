using UnityEngine;

namespace PlaytestAI.Mechanics
{
    /// <summary>What a character carries. Added on first use, so any character can pick up keys.</summary>
    public class Inventory : MonoBehaviour
    {
        public int keys;

        public static Inventory Of(GameObject actor)
        {
            var inv = actor.GetComponentInParent<Inventory>();
            return inv != null ? inv : actor.AddComponent<Inventory>();
        }
    }
}
