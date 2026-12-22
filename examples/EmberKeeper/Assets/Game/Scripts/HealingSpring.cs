using UnityEngine;

namespace EmberKeeper
{
    /// <summary>Stand in the water: +10 health every second.</summary>
    public class HealingSpring : MonoBehaviour
    {
        public int amount = 10;
        float _next;

        void OnTriggerStay(Collider other)
        {
            if (Time.time < _next) return;
            var keeper = Keeper.Of(other);
            if (keeper == null) return;
            _next = Time.time + 1f;
            keeper.Heal(amount, name);
        }
    }
}
