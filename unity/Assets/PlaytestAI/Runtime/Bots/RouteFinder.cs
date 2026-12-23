using System.Collections.Generic;
using PlaytestAI.Session;
using PlaytestAI.Telemetry;
using Unity.Collections;
using UnityEngine;
using UnityEngine.AI;

namespace PlaytestAI.Bots
{
    /// <summary>
    /// Ways through the level as a player would see them: a NavMesh built at the start of a run
    /// from what is RENDERED, not from colliders. That is the point of it for bug finding: a floor
    /// patch without a collider looks like floor and an invisible wall is not seen, so bots walk
    /// right into both. Doors and other moving parts are left out, so a shut door is something to
    /// walk up to and try, not a wall. Uses its own agent type: the game's NavMesh is not touched.
    /// </summary>
    public class RouteFinder
    {
        const int AvoidArea = 3; // first area Unity leaves free for the user
        const float AvoidCost = 30f;

        NavMeshDataInstance _instance;
        NavMeshQueryFilter _filter;
        int _agentType = -1;
        NavMeshPath _path; // not in the field initialiser: Unity forbids it there

        public bool Ready => _instance.valid;

        /// <param name="avoid">Kinds of objects a player keeps away from (lava): routes cross them
        /// only when there is no other way. Wandering bots still walk in.</param>
        public void Build(PlayArea.Info area, IReadOnlyList<string> avoid)
        {
            Remove();
            _path = new NavMeshPath();
            Physics.SyncTransforms(); // collider bounds of objects placed this frame
            var bounds = new Bounds();
            bounds.SetMinMax(new Vector3(area.Min.x, area.KillY, area.Min.y),
                new Vector3(area.Max.x, area.TopY + 3f, area.Max.y));
            var sources = VisibleGeometry();
            if (avoid != null)
                foreach (var kind in avoid)
                foreach (var t in GoalPlan.Find(kind))
                    if (TryBounds(t, out var b))
                        sources.Add(new NavMeshBuildSource
                        {
                            shape = NavMeshBuildSourceShape.ModifierBox,
                            transform = Matrix4x4.Translate(b.center),
                            size = b.size + new Vector3(1f, 1f, 1f),
                            area = AvoidArea,
                        });

            var settings = NavMesh.CreateSettings();
            _agentType = settings.agentTypeID;
            settings.agentRadius = 0.6f; // the capsule is 0.5: room to turn at a corner
            settings.agentHeight = 2f;
            settings.agentSlope = 45f;
            settings.agentClimb = 1.5f; // a bot that is blocked jumps, about 1.8 m
            var data = NavMeshBuilder.BuildNavMeshData(settings, sources, bounds, Vector3.zero, Quaternion.identity);
            foreach (var m in _copies.Values) Object.Destroy(m);
            _copies.Clear();
            if (data == null) return;
            _instance = NavMesh.AddNavMeshData(data);
            _filter = new NavMeshQueryFilter { agentTypeID = _agentType, areaMask = NavMesh.AllAreas };
            for (var i = 0; i < 32; i++) _filter.SetAreaCost(i, i == AvoidArea ? AvoidCost : 1f);
        }

        /// <summary>
        /// Everything drawn that does not move. Not NavMeshBuilder.CollectSources: static batching
        /// merges a level's meshes into big ones that scripts may not read, and it logs an error
        /// for each (in the Editor they can be read all the same, see <see cref="Readable"/>).
        /// </summary>
        List<NavMeshBuildSource> VisibleGeometry()
        {
            var sources = new List<NavMeshBuildSource>();
            foreach (var r in Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.InstanceID))
            {
                if (!r.enabled || !r.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh == null) continue;
                if (r.GetComponentInParent<ITelemetrySource>() != null || TelemetryRecorder.IsMoving(r)) continue;
                var mesh = Readable(filter.sharedMesh, r);
                if (mesh == null) continue;
                sources.Add(new NavMeshBuildSource
                {
                    shape = NavMeshBuildSourceShape.Mesh,
                    sourceObject = mesh,
                    // A batched mesh is already in world space.
                    transform = r.isPartOfStaticBatch ? Matrix4x4.identity : r.transform.localToWorldMatrix,
                });
            }
#if PLAYTEST_TERRAIN // a game may have switched the terrain module off
            foreach (var t in Terrain.activeTerrains)
                sources.Add(new NavMeshBuildSource
                {
                    shape = NavMeshBuildSourceShape.Terrain,
                    sourceObject = t.terrainData,
                    transform = Matrix4x4.Translate(t.transform.position),
                });
#endif
            return sources;
        }

        readonly Dictionary<(Mesh, int), Mesh> _copies = new Dictionary<(Mesh, int), Mesh>();

        /// <summary>The mesh itself, or a readable copy of the part this renderer draws.</summary>
        Mesh Readable(Mesh mesh, MeshRenderer r)
        {
            if (!r.isPartOfStaticBatch && mesh.isReadable) return mesh;
            var first = r.isPartOfStaticBatch ? r.subMeshStartIndex : 0;
            if (_copies.TryGetValue((mesh, first), out var copy)) return copy;
#if UNITY_EDITOR
            using var all = UnityEditor.MeshUtility.AcquireReadOnlyMeshData(mesh);
            var data = all[0];
            using var vertices = new NativeArray<Vector3>(data.vertexCount, Allocator.Temp);
            data.GetVertices(vertices);
            var points = new List<Vector3>();
            var triangles = new List<int>();
            var index = new Dictionary<int, int>();
            var last = r.isPartOfStaticBatch ? Mathf.Min(first + r.sharedMaterials.Length, data.subMeshCount) : data.subMeshCount;
            for (var s = first; s < last; s++)
            {
                var sub = data.GetSubMesh(s);
                if (sub.topology != MeshTopology.Triangles) continue;
                using var indices = new NativeArray<int>(sub.indexCount, Allocator.Temp);
                data.GetIndices(indices, s); // base vertex applied
                foreach (var i in indices)
                {
                    if (!index.TryGetValue(i, out var j))
                    {
                        index[i] = j = points.Count;
                        points.Add(vertices[i]);
                    }
                    triangles.Add(j);
                }
            }
            copy = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            copy.SetVertices(points);
            copy.SetTriangles(triangles, 0);
#else
            copy = null; // a player build cannot read it: no route over this object
#endif
            _copies[(mesh, first)] = copy;
            return copy;
        }

        /// <summary>Corners of a way from one place to another, added to <paramref name="corners"/>.
        /// True if it leads all the way; false = as close as one can get (a closed room), or no
        /// way at all (nothing added).</summary>
        public bool Find(Vector3 from, Vector3 to, List<Vector3> corners)
        {
            if (!Ready || !NavMesh.SamplePosition(from, out var a, 3f, _filter) ||
                !NavMesh.SamplePosition(to, out var b, 3f, _filter) ||
                !NavMesh.CalculatePath(a.position, b.position, _filter, _path)) return false;
            var c = _path.corners;
            for (var i = 1; i < c.Length; i++) corners.Add(c[i]);
            return _path.status == NavMeshPathStatus.PathComplete;
        }

        /// <summary>
        /// A random place near a goal that can be reached but is not where the bot already is.
        /// Heights are drawn too, so crates, ledges and roofs come up far more often than their
        /// size: they are how players get over a wall.
        /// </summary>
        public bool TryPlaceNear(Vector3 from, Vector3 goal, float radius, System.Random rng, out Vector3 place)
        {
            for (var i = 0; i < 20; i++)
            {
                var p = goal + new Vector3(Range(rng, -radius, radius), 0f, Range(rng, -radius, radius));
                p.y = from.y + Range(rng, -1f, 6f);
                if (!NavMesh.SamplePosition(p, out var hit, 1.5f, _filter)) continue;
                place = hit.position;
                var higher = place.y - from.y > HigherPlace;
                if (!higher && (place - from).sqrMagnitude < 25f) continue;
                _probe.Clear();
                if (Find(from, place, _probe)) return true;
            }
            place = default;
            return false;
        }

        /// <summary>So much above the feet is a place to jump on from.</summary>
        public const float HigherPlace = 0.8f;
        readonly List<Vector3> _probe = new List<Vector3>();
        static float Range(System.Random rng, float min, float max) => min + (max - min) * (float)rng.NextDouble();

        public void Remove()
        {
            if (_instance.valid) _instance.Remove();
            if (_agentType >= 0) NavMesh.RemoveSettings(_agentType);
            _agentType = -1;
        }

        internal static bool TryBounds(Transform t, out Bounds bounds)
        {
            bounds = default;
            var any = false;
            foreach (var c in t.GetComponentsInChildren<Collider>()) Add(c.bounds, ref bounds, ref any);
            if (!any) foreach (var r in t.GetComponentsInChildren<Renderer>()) Add(r.bounds, ref bounds, ref any);
            return any;
        }

        internal static void Add(Bounds b, ref Bounds total, ref bool any)
        {
            if (any) total.Encapsulate(b);
            else total = b;
            any = true;
        }
    }
}
