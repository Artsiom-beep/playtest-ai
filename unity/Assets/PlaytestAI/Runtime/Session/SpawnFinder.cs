using System.Collections.Generic;
using PlaytestAI.BugInjection;
using UnityEngine;

namespace PlaytestAI.Session
{
    /// <summary>
    /// Finds where bots can start in a scene without spawn points. Casts rays straight down on a
    /// grid over the play area; a hit is walkable if the surface is flat and a bot capsule fits
    /// above it. Only one connected region is kept, the one with the game's player or else the
    /// largest: a wall top is flat too, but starting there is no playtest (and a small region
    /// behind a wall is a trap, not a start).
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

        /// <summary>A connected piece of walkable floor: capsule-centre positions (1 m above the
        /// surface) in a fixed order (row by row).</summary>
        sealed class Part
        {
            public List<Vector3> Points;
            public int Inside; // points with floor on all four sides

            public bool IsLevel => Points.Count >= MinPart && Inside >= MinInside;

            public float DistanceTo(Vector3 place)
            {
                var best = float.PositiveInfinity;
                foreach (var p in Points) best = Mathf.Min(best, (p - place).sqrMagnitude);
                return best;
            }
        }

        /// <summary>The main walkable part of the level: the one where the game's player stands, or
        /// else the largest one.</summary>
        /// <param name="forSpawns">True for spawn spots: never inside a bug, never in a closed room.
        /// False for walk targets: bots must not know where the bugs are, or they would never walk
        /// into them, and a room behind a shut door is worth heading for (the door may open).</param>
        /// <param name="others">Optional: gets every other part that is large enough to matter.</param>
        public static List<Vector3> Walkable(PlayArea.Info area, bool forSpawns = true,
            List<List<Vector3>> others = null)
        {
            var parts = Parts(area, forSpawns);
            var main = Main(parts, area);
            foreach (var p in parts)
                if (p != main && p.IsLevel) others?.Add(p.Points);
            return main?.Points ?? new List<Vector3>();
        }

        /// <summary>
        /// Walkable places at most <paramref name="metres"/> (horizontally) from any of these places.
        /// They may lie on different parts of the level (islands, planets): each place counts the
        /// part closest to it, not the sea bed below or the roof above.
        /// </summary>
        public static List<Vector3> WalkableNear(PlayArea.Info area, bool forSpawns, IReadOnlyList<Vector3> places,
            float metres)
        {
            const int enough = 8; // points: one or two are an edge or a windowsill
            const float smallPenalty = 4f; // metres; a roof is further away than that
            var parts = Parts(area, forSpawns);
            var main = Main(parts, area);
            var found = new HashSet<Vector3>();
            foreach (var place in places)
            {
                var best = new List<Vector3>();
                var closest = float.PositiveInfinity;
                foreach (var part in parts)
                {
                    var near = part.Points.FindAll(p => new Vector2(p.x - place.x, p.z - place.z).magnitude <= metres);
                    if (near.Count < enough) continue;
                    var distance = Mathf.Sqrt(part.DistanceTo(place));
                    // A small piece may be a locked room behind the gate that is meant.
                    if (part != main && !part.IsLevel) distance += smallPenalty;
                    if (distance >= closest) continue;
                    closest = distance;
                    best = near;
                }
                found.UnionWith(best);
            }
            var list = new List<Vector3>(found);
            list.Sort(RowByRow);
            return list;
        }

        static Part Main(List<Part> parts, PlayArea.Info area)
        {
            Part best = null;
            if (area.Start.HasValue)
            {
                var closest = float.PositiveInfinity;
                foreach (var p in parts)
                {
                    if (!p.IsLevel) continue; // a player may start on a small rock or in a ship
                    var distance = p.DistanceTo(area.Start.Value);
                    if (distance >= closest) continue;
                    closest = distance;
                    best = p;
                }
                if (best != null) return best;
            }
            foreach (var p in parts)
                if (best == null || p.Points.Count > best.Points.Count) best = p;
            return best;
        }

        static List<Part> Parts(PlayArea.Info area, bool forSpawns)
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
            return Connect(grid, nx, nz, forSpawns, area.Solid);
        }

        /// <summary>A spawn moved by a random offset, unless something stands there: a bot that
        /// started inside a torch pillar could not move, and came back there after each respawn.</summary>
        public static Vector3 Jitter(Vector3 spawn, Vector3 offset, int solid = ~0) =>
            Fits(spawn + offset + Vector3.down, solid) ? spawn + offset : spawn;

        /// <summary>Room for a bot (2 m tall, radius 0.45) standing here.</summary>
        static bool Fits(Vector3 feet, int solid) => !Physics.CheckCapsule(feet + Vector3.up * (CapsuleRadius + 0.05f),
            feet + Vector3.up * (2f - CapsuleRadius), CapsuleRadius, solid, QueryTriggerInteraction.Ignore);

        static Vector3? Probe(Vector3 from, PlayArea.Info area, PlantedBug[] bugs)
        {
            if (!Physics.Raycast(from, Vector3.down, out var hit, from.y - area.KillY, area.Solid,
                    QueryTriggerInteraction.Ignore))
                return null;
            if (hit.normal.y < 0.9f) return null; // slope or wall edge
            var feet = hit.point;
            if (!Fits(feet, area.Solid)) return null; // under a platform, in a wall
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

        static List<Part> Connect(Vector3?[,] grid, int nx, int nz, bool wallsSeparate, int solid)
        {
            var parts = new List<Part>();
            var seen = new bool[nx, nz];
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
                        if (wallsSeparate && WallBetween(p, q.Value, solid)) continue;
                        seen[n.x, n.y] = true;
                        queue.Enqueue(n);
                    }
                }
                region.Sort(RowByRow);
                parts.Add(new Part { Points = region, Inside = region.Count >= MinPart ? Inside(cells) : 0 });
            }
            return parts;
        }

        static int RowByRow(Vector3 a, Vector3 b) => a.z != b.z ? a.z.CompareTo(b.z) : a.x.CompareTo(b.x);

        static bool WallBetween(Vector3 a, Vector3 b, int solid)
        {
            var up = Vector3.up * (WallHeight - 1f); // the points are 1 m above the floor
            return Physics.Linecast(a + up, b + up, solid, QueryTriggerInteraction.Ignore);
        }

        static readonly Vector2Int[] Neighbours =
            { new Vector2Int(1, 0), new Vector2Int(-1, 0), new Vector2Int(0, 1), new Vector2Int(0, -1) };
    }
}
