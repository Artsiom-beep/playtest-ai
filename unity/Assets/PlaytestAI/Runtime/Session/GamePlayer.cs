using PlaytestAI.Movement;
using PlaytestAI.Telemetry;
using UnityEngine;

namespace PlaytestAI.Session
{
    /// <summary>
    /// The game's own player character in the scene. It tells a playtest two things geometry cannot:
    /// where the level is (many games surround it with scenery far larger than the level), and which
    /// layer to be on (many games switch off collisions between layers: on the wrong one a bot falls
    /// through every floor).
    /// </summary>
    public static class GamePlayer
    {
        /// <summary>Null when the scene has none, or several that could be meant.</summary>
        public static GameObject Find()
        {
            var body = Object.FindFirstObjectByType<PlayerBody>(FindObjectsInactive.Include);
            if (body != null) return body.gameObject;
            var tagged = GameObject.FindWithTag("Player");
            if (tagged != null && !IsBot(tagged)) return tagged;
            GameObject only = null;
            foreach (var c in Object.FindObjectsByType<CharacterController>(FindObjectsSortMode.None))
            {
                if (IsBot(c.gameObject)) continue;
                if (only != null) return null; // enemies use it too: which one is the player?
                only = c.gameObject;
            }
            return only;
        }

        static bool IsBot(GameObject go) => go.GetComponentInParent<ITelemetrySource>() != null;

        /// <summary>The layers something on <paramref name="layer"/> collides with.</summary>
        public static int SolidFor(int layer)
        {
            var mask = 0;
            for (var i = 0; i < 32; i++)
                if (!Physics.GetIgnoreLayerCollision(layer, i)) mask |= 1 << i;
            return mask;
        }
    }
}
