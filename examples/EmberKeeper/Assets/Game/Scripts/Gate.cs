using PlaytestAI.Mechanics;
using UnityEngine;

namespace EmberKeeper
{
    /// <summary>The vault gate: sinks into the ground while its brazier burns.</summary>
    public class Gate : MonoBehaviour, IDynamicPart
    {
        public Brazier brazier;
        public float depth = 3.2f;
        Vector3 _shut;

        void Start() => _shut = transform.position;

        void FixedUpdate()
        {
            var target = brazier.Lit ? _shut + Vector3.down * depth : _shut;
            transform.position = Vector3.MoveTowards(transform.position, target, 3f * Time.fixedDeltaTime);
        }
    }
}
