using PlaytestAI.Telemetry;
using UnityEngine;

namespace PlaytestAI.Session
{
    /// <summary>
    /// Optional: the playable area of a scene (XZ rectangle) and the height below which a bot has
    /// fallen out of the world. Without one, <see cref="Resolve"/> derives both from the scene's
    /// colliders, so a playtest works in a scene that knows nothing about PlaytestAI.
    /// Written to telemetry (meta.play_area, meta.kill_y); the out-of-bounds, fall-through and
    /// coverage analyses read them from there.
    /// </summary>
    public class PlayArea : MonoBehaviour
    {
        public Vector2 min = new Vector2(-20f, -20f);
        public Vector2 max = new Vector2(20f, 20f);
        [Tooltip("Below this height a bot has fallen out of the world (10 m under the floor).")]
        public float killY = -10f;

        /// <summary>Kill height, this far below the lowest geometry when derived from colliders.</summary>
        public const float KillDepth = 10f;

        /// <summary>The resolved area. <c>TopY</c> = highest geometry (where spawn rays start).</summary>
        public readonly struct Info
        {
            public readonly Vector2 Min, Max;
            public readonly float KillY, TopY;
            public readonly bool Explicit;
            /// <summary>Layers a bot can stand on and bumps into.</summary>
            public readonly int Solid;
            /// <summary>Where the game's player stands: the level is there, not at the largest floor.</summary>
            public readonly Vector3? Start;

            public Info(Vector2 min, Vector2 max, float killY, float topY, bool isExplicit, int solid = ~0,
                Vector3? start = null)
            {
                Solid = solid;
                Start = start;
                Min = min;
                Max = max;
                KillY = killY;
                TopY = topY;
                Explicit = isExplicit;
            }

            public bool Contains(Vector3 p) => p.x >= Min.x && p.x <= Max.x && p.z >= Min.y && p.z <= Max.y;
        }

        /// <param name="player">The game's player (<see cref="GamePlayer.Find"/>), if there is one.</param>
        public static Info Resolve(GameObject player = null)
        {
            var solid = GamePlayer.SolidFor(player != null ? player.layer : 0);
            var start = player != null ? player.transform.position : (Vector3?)null;
            var level = LevelBounds(solid);
            var top = level.HasValue ? level.Value.max.y : 10f;
            var area = FindFirstObjectByType<PlayArea>();
            if (area != null) return new Info(area.min, area.max, area.killY, top, true, solid, start);
            if (!level.HasValue) return new Info(new Vector2(-20f, -20f), new Vector2(20f, 20f), -10f, top, false, solid, start);
            var b = level.Value;
            return new Info(new Vector2(b.min.x, b.min.z), new Vector2(b.max.x, b.max.z), b.min.y - KillDepth, top,
                false, solid, start);
        }

        /// <summary>Union of all solid colliders of the level (no triggers, no bots).</summary>
        public static Bounds? LevelBounds(int layers = ~0)
        {
            Bounds? total = null;
            foreach (var c in FindObjectsByType<Collider>(FindObjectsSortMode.None))
            {
                if (!c.enabled || c.isTrigger || !c.gameObject.activeInHierarchy) continue;
                if ((layers & 1 << c.gameObject.layer) == 0) continue; // nothing a bot can touch
                if (c.GetComponentInParent<ITelemetrySource>() != null) continue; // a bot
                if (total.HasValue)
                {
                    var t = total.Value;
                    t.Encapsulate(c.bounds);
                    total = t;
                }
                else total = c.bounds;
            }
            return total;
        }
    }
}
