using System.Collections.Generic;
using UnityEngine;

namespace EmberKeeper
{
    /// <summary>Step on the ring and appear at its twin.</summary>
    public class Portal : MonoBehaviour
    {
        public Portal twin;
        readonly Dictionary<Keeper, float> _arrived = new Dictionary<Keeper, float>();

        void OnTriggerEnter(Collider other)
        {
            var keeper = Keeper.Of(other);
            if (keeper == null) return;
            // Just arrived here: do not bounce straight back.
            if (_arrived.TryGetValue(keeper, out var t) && Time.time - t < 2f) return;
            twin._arrived[keeper] = Time.time;
            keeper.MoveTo(twin.transform.position + Vector3.up);
        }
    }
}
