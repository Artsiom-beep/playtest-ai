using System.Collections.Generic;
using PlaytestAI.BugInjection;
using UnityEngine;

namespace PlaytestAI.Session
{
    /// <summary>
    /// Finds where bots can start in a scene without spawn points. Casts rays straight down on a
    /// grid over the play area; a hit is walkable if the surface is flat and a bot capsule fits
    /// above it. Only the largest connected walkable region is kept: a wall top is flat too, but
    /// starting there is no playtest (and a small region behind a wall is a trap, not a start).
    /// </summary>
    public static class SpawnFinder
    {
        public const float Step = 2f;
        /// <summary>Neighbouring grid points are connected when the height changes at most this much
        /// (a bot jumps ~1.8 m; steps and ramps stay connected, 2.4 m platforms do not).</summary>
        public const float MaxStepUp = 1f;
        /// <summary>Neighbouring points are not connected through a wall higher than this above the
        /// floor (a jump clears less). A thin wall fits between two grid points, so without this
        /// check a closed room counted as part of the level and bots started locked in.</summary>
        public const float WallHeight = 1.9f;
        const float CapsuleRadius = 0.45f;

        /// <summary>Capsule-centre positions (1 m above the surface) of the main walkable region,
        /// away from planted bugs, in a fixed order (row by row).</summary>
        /// <param name="forSpawns">True for spawn spots: never inside a bug, never in a closed room.
        /// False for walk targets: bots must not know where the bugs are, or they would never walk
        /// into them, and a room behind a shut door is worth heading for (the door may open).</param>
        public static List<Vector3> Walkable(PlayArea.Info area, bool forSpawns = true)
        {
            Physics.SyncTransforms();
            var nx = Mathf.Max(1, Mathf.FloorToInt((area.Max.x - area.Min.x) / Step));
            var nz = Mathf.Max(1, Mathf.FloorToInt((area.Max.y - area.Min.y) / Step));
            var grid = new Vector3?[nx, nz];
            var bugs = forSpawns ? Object.FindObjectsByType<PlantedBug>(FindObjectsSortMode.None) : new PlantedBug[0];
            for (var ix = 0; ix < nx; ix++)
            for (var iz = 0; iz < nz; iz++)
            {
                var x = area.Min.x + Step * (ix + 0.5f);
                var z = area.Min.y + Step * (iz + 0.5f);
                grid[ix, iz] = Probe(new Vector3(x, area.TopY + 2f, z), area, bugs);
            }
            return LargestRegion(grid, nx, nz, wallsSeparate: forSpawns);
        }

        static Vector3? Probe(Vector3 from, PlayArea.Info area, PlantedBug[] bugs)
        {
            if (!Physics.Raycast(from, Vector3.down, out var hit, from.y - area.KillY, ~0, QueryTriggerInteraction.Ignore))
                return null;
            if (hit.normal.y < 0.9f) return null; // slope or wall edge
            var feet = hit.point;
            // The capsule (radius 0.45, 2 m tall) must fit: not under a platform, not in a wall.
            if (Physics.CheckCapsule(feet + Vector3.up * (CapsuleRadius + 0.05f), feet + Vector3.up * (2f - CapsuleRadius),
                    CapsuleRadius, ~0, QueryTriggerInteraction.Ignore))
                return null;
            foreach (var b in bugs)
            {
                var d = new Vector2(feet.x - b.transform.position.x, feet.z - b.transform.position.z);
                if (d.magnitude < b.radius + 0.5f) return null; // never start inside a planted bug
            }
            return feet + Vector3.up; // capsule centre
        }

        static List<Vector3> LargestRegion(Vector3?[,] grid, int nx, int nz, bool wallsSeparate)
        {
            var seen = new bool[nx, nz];
            var best = new List<Vector3>();
            var queue = new Queue<Vector2Int>();
            for (var sx = 0; sx < nx; sx++)
            for (var sz = 0; sz < nz; sz++)
            {
                if (seen[sx, sz] || !grid[sx, sz].HasValue) continue;
                var region = new List<Vector3>();
                seen[sx, sz] = true;
                queue.Enqueue(new Vector2Int(sx, sz));
                while (queue.Count > 0)
                {
                    var c = queue.Dequeue();
                    var p = grid[c.x, c.y].Value;
                    region.Add(p);
                    foreach (var d in Neighbours)
                    {
                        var n = c + d;
                        if (n.x < 0 || n.y < 0 || n.x >= nx || n.y >= nz || seen[n.x, n.y]) continue;
                        var q = grid[n.x, n.y];
                        if (!q.HasValue || Mathf.Abs(q.Value.y - p.y) > MaxStepUp) continue;
                        if (wallsSeparate && WallBetween(p, q.Value)) continue;
                        seen[n.x, n.y] = true;
                        queue.Enqueue(n);
                    }
                }
                if (region.Count > best.Count) best = region;
            }
            best.Sort((a, b) => a.z != b.z ? a.z.CompareTo(b.z) : a.x.CompareTo(b.x));
            return best;
        }

        static bool WallBetween(Vector3 a, Vector3 b)
        {
            var up = Vector3.up * (WallHeight - 1f); // the points are 1 m above the floor
            return Physics.Linecast(a + up, b + up, ~0, QueryTriggerInteraction.Ignore);
        }

        static readonly Vector2Int[] Neighbours =
            { new Vector2Int(1, 0), new Vector2Int(-1, 0), new Vector2Int(0, 1), new Vector2Int(0, -1) };
    }
}
