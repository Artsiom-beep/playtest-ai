using PlaytestAI.Telemetry;
using UnityEngine;

namespace EmberKeeper
{
    /// <summary>A character's state: embers carried, health, and the checkpoint it returns to.
    /// Added on first contact, so the player and the test bots play by the same rules.</summary>
    public class Keeper : MonoBehaviour
    {
        public const int MaxHealth = 100;
        public const int MaxEmbers = 3;

        public int embers;
        public int health = MaxHealth;

        public static Keeper Of(Collider c)
        {
            var body = c.attachedRigidbody;
            if (body == null || body.isKinematic) return null; // scenery, the ferry
            var k = body.GetComponent<Keeper>();
            return k != null ? k : body.gameObject.AddComponent<Keeper>();
        }

        public void Burn(int damage)
        {
            health -= damage;
            PlaytestEvents.Log(gameObject, "keeper_burned", "Lava", health);
            if (health > 0) return;
            health = MaxHealth;
            embers = 0;
            PlaytestEvents.Log(gameObject, "keeper_died", "Lava", health);
        }

        public void Heal(int amount, string source)
        {
            health += amount;
            PlaytestEvents.Log(gameObject, "keeper_healed", source, health);
        }

        /// <summary>The game's own teleport: portals and checkpoints.</summary>
        public void MoveTo(Vector3 position)
        {
            var body = GetComponent<Rigidbody>();
            body.linearVelocity = Vector3.zero;
            body.position = position;
            transform.position = position;
            PlaytestEvents.Teleported(gameObject);
        }
    }
}
