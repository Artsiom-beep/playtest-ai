using System.Collections.Generic;
using PlaytestAI.Session;
using UnityEngine;

namespace PlaytestAI.BugInjection
{
    /// <summary>
    /// Mutation testing for levels: plants random gameplay bugs into any scene at runtime, so the
    /// detectors get recall/precision on a scene nobody planted bugs in by hand. Same bug kinds and
    /// sizes as the test arena's fixed ones (ArenaBuilder). Not injected: the stuck trap, since
    /// digging a pit into an arbitrary floor needs re-meshing.
    /// Bugs keep 6 m from each other, from bugs already in the level and from spawn points.
    /// </summary>
    public static class BugInjector
    {
        public const float MinDistance = 6f;

        public static List<PlantedBug> InjectRandom(System.Random rng, int perKind, PlayArea.Info area,
            List<Vector3> keepClear, Transform parent)
        {
            var taken = LevelGeometry.PlantedPositions();
            taken.AddRange(keepClear);
            var walkable = SpawnFinder.Walkable(area);
            LevelGeometry.Shuffle(walkable, rng);
            var pieces = LevelGeometry.FloorPieces();
            LevelGeometry.Shuffle(pieces, rng);

            var bugs = new List<PlantedBug>();
            for (var k = 0; k < perKind; k++)
            {
                Add(bugs, taken, ColliderHole(rng, parent, $"collider_hole_r{k}", pieces, taken));
                Add(bugs, taken, AtFreeSpot(walkable, taken, new Vector3(2.2f, 1.5f, 2.2f),
                    feet => InvisibleWall(parent, $"invisible_wall_r{k}", feet, rng.Next(2) * 90f)));
                Add(bugs, taken, AtFreeSpot(walkable, taken, new Vector3(1.2f, 0.5f, 1.2f),
                    feet => JumpPad(parent, $"physics_spike_r{k}", feet)));
                Add(bugs, taken, AtFreeSpot(walkable, taken, new Vector3(0.5f, 0.5f, 0.5f),
                    feet => LagZone(parent, $"perf_hotspot_r{k}", feet)));
            }
            Physics.SyncTransforms();
            return bugs;
        }

        static void Add(List<PlantedBug> bugs, List<Vector3> taken, PlantedBug bug)
        {
            if (bug == null) return; // no room left: fewer bugs, never overlapping ones
            bugs.Add(bug);
            taken.Add(bug.transform.position);
        }

        static PlantedBug AtFreeSpot(List<Vector3> walkable, List<Vector3> taken, Vector3 halfExtents,
            System.Func<Vector3, PlantedBug> build)
        {
            foreach (var centre in walkable)
            {
                var feet = centre + Vector3.down;
                // A clear spot: an invisible wall next to a real wall would be invisible to any
                // detector by design ("blocked where nothing is drawn" needs open floor).
                if (!LevelGeometry.FarFrom(feet, taken, MinDistance)) continue;
                if (LevelGeometry.Blocked(feet, halfExtents, Quaternion.identity)) continue;
                return build(feet);
            }
            return null;
        }

        /// <summary>A floor patch that is drawn but has no collider: bots fall through.</summary>
        static PlantedBug ColliderHole(System.Random rng, Transform parent, string id, List<MeshRenderer> pieces,
            List<Vector3> taken)
        {
            foreach (var tile in pieces)
            {
                if (!tile.TryGetComponent<BoxCollider>(out var box) || !box.enabled) continue;
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    var b = tile.bounds;
                    var c = LevelGeometry.RandomRect(rng, b, 2.5f, 3f, out var size);
                    var marker = new Vector3(c.x, b.max.y, c.y);
                    if (!LevelGeometry.FarFrom(marker, taken, MinDistance)) continue;
                    if (!LevelGeometry.RectIsFree(b, c, size)) continue;
                    SplitCollider(parent, id, tile, box, c, size);
                    return Marker(parent, id, PlantedBugKind.ColliderHole, marker, Mathf.Max(size.x, size.y) / 2f + 0.5f);
                }
            }
            return null;
        }

        /// <summary>Replaces a tile's collider by four collider-only boxes around a rectangle.
        /// The tile stays drawn whole, so the hole cannot be seen.</summary>
        static void SplitCollider(Transform parent, string id, MeshRenderer tile, BoxCollider box, Vector2 c, Vector2 size)
        {
            var b = tile.bounds;
            float x0 = c.x - size.x / 2f, x1 = c.x + size.x / 2f, z0 = c.y - size.y / 2f, z1 = c.y + size.y / 2f;
            ColliderPiece(parent, id + "_W", b.min.x, x0, b.min.z, b.max.z, b);
            ColliderPiece(parent, id + "_E", x1, b.max.x, b.min.z, b.max.z, b);
            ColliderPiece(parent, id + "_S", x0, x1, b.min.z, z0, b);
            ColliderPiece(parent, id + "_N", x0, x1, z1, b.max.z, b);
            box.enabled = false;
        }

        static void ColliderPiece(Transform parent, string name, float x0, float x1, float z0, float z1, Bounds tile)
        {
            if (x1 - x0 < 0.01f || z1 - z0 < 0.01f) return;
            var go = new GameObject(name);
            go.transform.SetParent(parent, true);
            go.transform.position = new Vector3((x0 + x1) / 2f, tile.center.y, (z0 + z1) / 2f);
            go.AddComponent<BoxCollider>().size = new Vector3(x1 - x0, tile.size.y, z1 - z0);
        }

        /// <summary>4 x 3 x 0.5 m collider without a renderer (as the arena's).</summary>
        static PlantedBug InvisibleWall(Transform parent, string id, Vector3 feet, float yaw)
        {
            var wall = new GameObject(id + "_Collider");
            wall.transform.SetParent(parent, true);
            wall.transform.SetPositionAndRotation(feet + Vector3.up * 1.5f, Quaternion.Euler(0f, yaw, 0f));
            wall.AddComponent<BoxCollider>().size = new Vector3(4f, 3f, 0.5f);
            return Marker(parent, id, PlantedBugKind.InvisibleWall, feet, 2.5f);
        }

        /// <summary>Jump pad with the force typo (25 instead of 2.5), as the arena's.</summary>
        static PlantedBug JumpPad(Transform parent, string id, Vector3 feet)
        {
            var pad = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            pad.name = id + "_Pad";
            pad.transform.SetParent(parent, true);
            pad.transform.position = feet + new Vector3(0f, 0.05f, 0f);
            pad.transform.localScale = new Vector3(2f, 0.05f, 2f);
            Object.DestroyImmediate(pad.GetComponent<Collider>()); // also runs in EditMode tests
            var trigger = pad.AddComponent<BoxCollider>();
            trigger.isTrigger = true;
            trigger.size = new Vector3(1f, 20f, 1f); // tall trigger so a walking capsule touches it
            pad.AddComponent<BuggyJumpPad>();
            return Marker(parent, id, PlantedBugKind.PhysicsSpike, feet, 2f);
        }

        /// <summary>Costs 6 ms per frame per bot within 2.5 m, as the arena's.</summary>
        static PlantedBug LagZone(Transform parent, string id, Vector3 feet)
        {
            var lag = new GameObject(id + "_Zone");
            lag.transform.SetParent(parent, true);
            lag.transform.position = feet + Vector3.up;
            lag.AddComponent<LaggyZone>().radius = 2.5f;
            return Marker(parent, id, PlantedBugKind.PerfHotspot, feet, 2.5f);
        }

        static PlantedBug Marker(Transform parent, string id, PlantedBugKind kind, Vector3 position, float radius)
        {
            var go = new GameObject(id);
            go.transform.SetParent(parent, true);
            go.transform.position = position;
            var bug = go.AddComponent<PlantedBug>();
            bug.bugId = id;
            bug.kind = kind;
            bug.radius = radius;
            return bug;
        }
    }
}
