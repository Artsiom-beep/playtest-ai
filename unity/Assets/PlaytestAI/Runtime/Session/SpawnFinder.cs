using System;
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
        /// <param name="near">Optional: the region with the most points there instead of the largest
        /// one (a second island, when the agent wants just that one tested).</param>
        /// <param name="others">Optional: gets every other region that is large enough to be a part
        /// of the level.</param>
        public static List<Vector3> Walkable(PlayArea.Info area, bool forSpawns = true,
            Func<Vector3, bool> near = null, List<List<Vector3>> others = null)
        {
            Physics.SyncTransforms();
            var nx = Mathf.Max(1, Mathf.FloorToInt((area.Max.x - area.Min.x) / Step));
            var nz = Mathf.Max(1, Mathf.FloorToInt((area.Max.y - area.Min.y) / Step));
            var grid = new Vector3?[nx, nz];
            var bugs = forSpawns ? UnityEngine.Object.FindObjectsByType<PlantedBug>(FindObjectsSortMode.None) : new PlantedBug[0];
            for (var ix = 0; ix < nx; ix++)
            for (var iz = 0; iz < nz; iz++)
            {
                var x = area.Min.x + Step * (ix + 0.5f);
                var z = area.Min.y + Step * (iz + 0.5f);
                grid[ix, iz] = Probe(new Vector3(x, area.TopY + 2f, z), area, bugs);
            }
            return BestRegion(grid, nx, nz, forSpawns, near, others);
        }

        /// <summary>A spawn moved by a random offset, unless something stands there: a bot that
        /// started inside a torch pillar could not move, and came back there after each respawn.</summary>
        public static Vector3 Jitter(Vector3 spawn, Vector3 offset) =>
            Fits(spawn + offset + Vector3.down) ? spawn + offset : spawn;

        /// <summary>Room for a bot (2 m tall, radius 0.45) standing here.</summary>
        static bool Fits(Vector3 feet) => !Physics.CheckCapsule(feet + Vector3.up * (CapsuleRadius + 0.05f),
            feet + Vector3.up * (2f - CapsuleRadius), CapsuleRadius, ~0, QueryTriggerInteraction.Ignore);

        static Vector3? Probe(Vector3 from, PlayArea.Info area, PlantedBug[] bugs)
        {
            if (!Physics.Raycast(from, Vector3.down, out var hit, from.y - area.KillY, ~0, QueryTriggerInteraction.Ignore))
                return null;
            if (hit.normal.y < 0.9f) return null; // slope or wall edge
            var feet = hit.point;
            if (!Fits(feet)) return null; // under a platform, in a wall
            foreach (var b in bugs)
            {
                var d = new Vector2(feet.x - b.transform.position.x, feet.z - b.transform.position.z);
                if (d.magnitude < b.radius + 0.5f) return null; // never start inside a planted bug
            }
            return feet + Vector3.up; // capsule centre
        }

        /// <summary>So many points (4 m2 each) are a part of the level, not a roof or a rock.</summary>
        const int MinPart = 50;
        /// <summary>...of which so many with floor on all four sides. The top of a long outer wall has
        /// many points in a row, and was reported as a part of the level that nobody tested.</summary>
        const int MinInside = 20;

        static int Inside(List<Vector2Int> cells)
        {
            var all = new HashSet<Vector2Int>(cells);
            var count = 0;
            foreach (var c in cells)
            {
                var inside = true;
                foreach (var d in Neighbours) inside &= all.Contains(c + d);
                if (inside) count++;
            }
            return count;
        }

        static List<Vector3> BestRegion(Vector3?[,] grid, int nx, int nz, bool wallsSeparate,
            Func<Vector3, bool> near, List<List<Vector3>> others)
        {
            var bestScore = 0;
            var seen = new bool[nx, nz];
            var best = new List<Vector3>();
            var bestInside = 0;
            var queue = new Queue<Vector2Int>();
            for (var sx = 0; sx < nx; sx++)
            for (var sz = 0; sz < nz; sz++)
            {
                if (seen[sx, sz] || !grid[sx, sz].HasValue) continue;
                var region = new List<Vector3>();
                var cells = new List<Vector2Int>();
                seen[sx, sz] = true;
                queue.Enqueue(new Vector2Int(sx, sz));
                while (queue.Count > 0)
                {
                    var c = queue.Dequeue();
                    var p = grid[c.x, c.y].Value;
                    region.Add(p);
                    cells.Add(c);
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
                var score = 0;
                foreach (var p in region) if (near == null || near(p)) score++;
                var loser = region;
                var inside = others != null && region.Count >= MinPart ? Inside(cells) : 0;
                var loserInside = inside;
                if (score > bestScore)
                {
                    bestScore = score;
                    loser = best;
                    loserInside = bestInside;
                    best = region;
                    bestInside = inside;
                }
                if (loser.Count >= MinPart && loserInside >= MinInside) others?.Add(loser);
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
