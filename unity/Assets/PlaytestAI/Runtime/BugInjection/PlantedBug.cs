using UnityEngine;

namespace PlaytestAI.BugInjection
{
    public enum PlantedBugKind
    {
        StuckTrap,
        ColliderHole,
        InvisibleWall,
        PhysicsSpike,
        PerfHotspot,
        // Visual bugs: found in screenshots, not in movement telemetry (see VisualBug).
        MissingMaterial,
        RenderHole,
        StretchedTexture,
        // Mechanics bugs: found from the game's events (rules) or from bots passing through walls.
        BrokenTrigger,
        ItemNotConsumed,
        WallClip,
    }

    /// <summary>
    /// Ground-truth marker for a bug placed in the level on purpose. Written to telemetry so the
    /// Python evaluation can measure recall/precision of the detectors. Never ship this in a game.
    /// </summary>
    public class PlantedBug : MonoBehaviour
    {
        public string bugId = "bug";
        public PlantedBugKind kind;
        [Min(0.1f)] public float radius = 2f;

        /// <summary>snake_case name used in telemetry (see PlantedBugKind in schema.py).</summary>
        public string KindName => ToSnakeCase(kind);

        public static string ToSnakeCase(PlantedBugKind k)
        {
            switch (k)
            {
                case PlantedBugKind.StuckTrap: return "stuck_trap";
                case PlantedBugKind.ColliderHole: return "collider_hole";
                case PlantedBugKind.InvisibleWall: return "invisible_wall";
                case PlantedBugKind.PhysicsSpike: return "physics_spike";
                case PlantedBugKind.PerfHotspot: return "perf_hotspot";
                case PlantedBugKind.MissingMaterial: return "missing_material";
                case PlantedBugKind.RenderHole: return "render_hole";
                case PlantedBugKind.StretchedTexture: return "stretched_texture";
                case PlantedBugKind.BrokenTrigger: return "broken_trigger";
                case PlantedBugKind.ItemNotConsumed: return "item_not_consumed";
                case PlantedBugKind.WallClip: return "wall_clip";
                default: throw new System.ArgumentOutOfRangeException(nameof(k), k, null);
            }
        }

        void OnDrawGizmos()
        {
            Gizmos.color = new Color(1f, 0.2f, 0.6f, 0.8f);
            Gizmos.DrawWireSphere(transform.position, radius);
        }
    }
}
