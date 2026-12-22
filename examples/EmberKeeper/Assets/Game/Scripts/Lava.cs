using UnityEngine;

namespace EmberKeeper
{
    /// <summary>The river of lava: burns, then puts the keeper back at the nearest checkpoint.</summary>
    public class Lava : MonoBehaviour
    {
        public int damage = 40;
        public Transform[] checkpoints;

        void OnTriggerEnter(Collider other)
        {
            var keeper = Keeper.Of(other);
            if (keeper == null) return;
            keeper.Burn(damage);
            var best = checkpoints[0];
            foreach (var c in checkpoints)
                if (Vector3.Distance(c.position, other.transform.position) <
                    Vector3.Distance(best.position, other.transform.position)) best = c;
            keeper.MoveTo(best.position + new Vector3(Random.Range(-1f, 1f), 0f, Random.Range(-1f, 1f)));
        }
    }
}
