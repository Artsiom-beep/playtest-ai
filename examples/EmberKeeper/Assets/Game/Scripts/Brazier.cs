using PlaytestAI.Telemetry;
using UnityEngine;

namespace EmberKeeper
{
    /// <summary>Bring it an ember and it burns for a while. All four burning at once wins.</summary>
    public class Brazier : MonoBehaviour
    {
        public int fuelNeeded = 1;
        public float burnSeconds = 45f;
        public Renderer flame;
        public Light glow;
        int _fuel;
        float _outAt;

        public bool Lit { get; private set; }

        void Start() => Show();

        void OnTriggerEnter(Collider other)
        {
            var keeper = Keeper.Of(other);
            if (keeper == null || keeper.embers == 0 || Lit) return;
            keeper.embers--;
            _fuel++;
            PlaytestEvents.Log(keeper.gameObject, "brazier_fed", name, keeper.embers);
            if (_fuel < fuelNeeded) return;
            _fuel = 0;
            Lit = true;
            _outAt = Time.time + burnSeconds;
            Show();
            PlaytestEvents.Log(keeper.gameObject, "brazier_lit", name);
        }

        void Update()
        {
            if (!Lit || Time.time < _outAt) return;
            Lit = false;
            Show();
            PlaytestEvents.Log(null, "brazier_out", name);
        }

        void Show()
        {
            flame.enabled = Lit;
            glow.enabled = Lit;
        }
    }
}
