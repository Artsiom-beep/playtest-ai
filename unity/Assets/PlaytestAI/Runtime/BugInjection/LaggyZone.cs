using System.Diagnostics;
using PlaytestAI.Movement;
using UnityEngine;

namespace PlaytestAI.BugInjection
{
    /// <summary>
    /// Planted "perf_hotspot" bug: an expensive effect that is (wrongly) recomputed every frame
    /// for every character inside the zone. Simulated with a busy-wait of <see cref="costMsPerBot"/>
    /// per bot, so frame time grows with how many bots stand here.
    /// </summary>
    public class LaggyZone : MonoBehaviour
    {
        public float radius = 2.5f;
        public float costMsPerBot = 6f;

        readonly Collider[] _hits = new Collider[64];

        void Update()
        {
            var n = Physics.OverlapSphereNonAlloc(transform.position, radius, _hits, ~0, QueryTriggerInteraction.Ignore);
            var bots = 0;
            for (var i = 0; i < n; i++)
                if (_hits[i].GetComponent<BotMotor>() != null) bots++;
            if (bots == 0) return;

            var sw = Stopwatch.StartNew();
            var budgetTicks = (long)(costMsPerBot * bots * Stopwatch.Frequency / 1000.0);
            while (sw.ElapsedTicks < budgetTicks) { } // the "expensive effect"
        }

        void OnDrawGizmos()
        {
            Gizmos.color = new Color(1f, 0.6f, 0f, 0.6f);
            Gizmos.DrawWireSphere(transform.position, radius);
        }
    }
}
