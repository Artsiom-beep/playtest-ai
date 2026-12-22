using PlaytestAI.Telemetry;
using UnityEngine;

namespace EmberKeeper
{
    /// <summary>A glowing ember on a stone. Walk over it to take it; a new one kindles later.</summary>
    public class EmberSource : MonoBehaviour
    {
        public int amount = 1;
        public float rekindleSeconds = 4f;
        public Renderer glow;
        float _readyAt;

        void Update() => glow.enabled = Time.time >= _readyAt;

        void OnTriggerStay(Collider other)
        {
            if (Time.time < _readyAt) return;
            var keeper = Keeper.Of(other);
            if (keeper == null || keeper.embers >= Keeper.MaxEmbers) return;
            keeper.embers += amount;
            _readyAt = Time.time + rekindleSeconds;
            PlaytestEvents.Log(keeper.gameObject, "ember_taken", name, keeper.embers);
        }
    }
}
