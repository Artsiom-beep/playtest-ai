using System.Collections.Generic;
using UnityEngine;

namespace PlaytestAI.Mechanics
{
    /// <summary>
    /// Something a character can use with the "interact" button (a lever, a key, a locked door).
    /// The usual pattern of a game's interaction system: press the button, the nearest
    /// interactable within reach reacts. Bots press the same button (BotMotor.Interact).
    /// </summary>
    public abstract class Interactable : MonoBehaviour
    {
        /// <summary>Reach of the interact button, metres from the character's centre.</summary>
        public const float Reach = 1.8f;

        static readonly List<Interactable> _all = new List<Interactable>();

        /// <summary>Every active interactable: what a player sees as "something to use".</summary>
        public static IReadOnlyList<Interactable> All => _all;

        protected virtual void OnEnable() => _all.Add(this);
        protected virtual void OnDisable() => _all.Remove(this);

        public abstract void Interact(GameObject actor);

        /// <summary>The nearest interactable within <see cref="Reach"/> of a point, or null.</summary>
        public static Interactable Nearest(Vector3 from)
        {
            Interactable best = null;
            var bestDistance = Reach;
            foreach (var i in _all)
            {
                var d = Vector3.Distance(from, i.transform.position);
                if (d <= bestDistance)
                {
                    best = i;
                    bestDistance = d;
                }
            }
            return best;
        }
    }

    /// <summary>
    /// A part that is not fixed level geometry: it moves (a door) or comes and goes (a key you
    /// pick up and walk through). Where it is at the start of a run is not where it always is, so
    /// telemetry marks its visible box "dynamic" and the wall-clip check skips it.
    /// </summary>
    public interface IDynamicPart
    {
    }
}
