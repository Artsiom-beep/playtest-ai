using System.Collections.Generic;
using PlaytestAI.Telemetry;
using UnityEngine;

namespace PlaytestAI.BugInjection
{
    /// <summary>
    /// Finds level pieces to plant bugs in, by geometry only (no names), so injection works in
    /// any scene: a "floor piece" is an axis-aligned box (renderer + box collider) at least 4 m
    /// wide in both directions whose top is flat and walkable. Holes and patches are cut into
    /// such boxes by splitting them (<see cref="VisualBugFactory.SplitTile"/>, <see cref="BugInjector"/>).
    /// Floors made of one big arbitrary mesh are skipped: they cannot be split without
    /// re-meshing, a limit documented in docs/bug-taxonomy.md.
    /// </summary>
    public static class LevelGeometry
    {
        public const float MinPieceSize = 4f;

        public static List<MeshRenderer> FloorPieces()
        {
            Physics.SyncTransforms();
            var pieces = new List<MeshRenderer>();
            foreach (var r in Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
            {
                if (!r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (r.GetComponentInParent<ITelemetrySource>() != null) continue; // a bot
                if (!r.TryGetComponent<BoxCollider>(out var box) || !box.enabled || box.isTrigger) continue;
                if (Quaternion.Angle(r.transform.rotation, Quaternion.identity) > 0.5f) continue; // ramps
                var b = r.bounds;
                if (b.size.x < MinPieceSize || b.size.z < MinPieceSize) continue;
                // From high above: a ray starting inside a box on top (a terrace) would not hit it.
                var top = new Vector3(b.center.x, b.max.y + 50f, b.center.z);
                if (!Physics.Raycast(top, Vector3.down, out var hit, 51f, ~0, QueryTriggerInteraction.Ignore)) continue;
                if (hit.collider != box || hit.normal.y < 0.9f) continue; // something stands on it
                pieces.Add(r);
            }
            // Deterministic for a seed: FindObjectsByType order is not guaranteed.
            pieces.Sort((a, b) =>
            {
                var c = a.bounds.center.x.CompareTo(b.bounds.center.x);
                return c != 0 ? c : a.bounds.center.z.CompareTo(b.bounds.center.z);
            });
            return pieces;
        }

        /// <summary>Positions of bugs already in the level (planted or injected).</summary>
        public static List<Vector3> PlantedPositions()
        {
            var list = new List<Vector3>();
            foreach (var b in Object.FindObjectsByType<PlantedBug>(FindObjectsSortMode.None))
                if (b.gameObject.activeInHierarchy) list.Add(b.transform.position);
            return list;
        }

        public static bool FarFrom(Vector3 p, List<Vector3> taken, float minDistance)
        {
            foreach (var t in taken)
                if (new Vector2(p.x - t.x, p.z - t.z).magnitude < minDistance) return false;
            return true;
        }

        /// <summary>True if a box standing on the floor at <paramref name="feet"/> would overlap
        /// anything except the floor itself (walls, platforms, ramps, other bugs).</summary>
        public static bool Blocked(Vector3 feet, Vector3 halfExtents, Quaternion rotation)
        {
            var hits = Physics.OverlapBox(feet + Vector3.up * (halfExtents.y + 0.05f), halfExtents, rotation, ~0,
                QueryTriggerInteraction.Collide);
            foreach (var h in hits)
                if (h.bounds.max.y > feet.y + 0.05f) return true;
            return false;
        }

        public static float Range(System.Random rng, float a, float b) => a + (float)rng.NextDouble() * (b - a);

        public static void Shuffle<T>(IList<T> list, System.Random rng)
        {
            for (var i = list.Count - 1; i > 0; i--)
            {
                var j = rng.Next(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
        }

        /// <summary>Nothing stands on this rectangle of a floor piece's top (a bug there would be
        /// hidden or would overlap a wall, step or prop).</summary>
        public static bool RectIsFree(Bounds piece, Vector2 centre, Vector2 size) =>
            !Blocked(new Vector3(centre.x, piece.max.y, centre.y), new Vector3(size.x / 2f, 1f, size.y / 2f), Quaternion.identity);

        /// <summary>A random rectangle (centre, size) inside a floor piece, 0.5 m from its edges.</summary>
        public static Vector2 RandomRect(System.Random rng, Bounds piece, float minSize, float maxSize, out Vector2 size)
        {
            var maxX = Mathf.Min(maxSize, piece.size.x - 1f);
            var maxZ = Mathf.Min(maxSize, piece.size.z - 1f);
            size = new Vector2(Range(rng, Mathf.Min(minSize, maxX), maxX), Range(rng, Mathf.Min(minSize, maxZ), maxZ));
            return new Vector2(Range(rng, piece.min.x + 0.5f + size.x / 2f, piece.max.x - 0.5f - size.x / 2f),
                Range(rng, piece.min.z + 0.5f + size.y / 2f, piece.max.z - 0.5f - size.y / 2f));
        }
    }
}
