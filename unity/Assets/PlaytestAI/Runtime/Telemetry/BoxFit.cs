using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

namespace PlaytestAI.Telemetry
{
    /// <summary>
    /// Does a drawn object fill its world box? Detectors only know the box. For a crate or a wall
    /// that is the shape; a rock, a round floor, a door frame or a bush leaves much of it empty, and
    /// a bot that walks off the rock's edge seemed to fall through it.
    /// </summary>
    public sealed class BoxFit
    {
        const int Cells = 12;
        const float Full = 0.85f; // a circle covers 0.79 of its square
        const float Thin = 0.05f; // metres: a plane has no sides to look at
        const float Smallest = 0.9f; // metres: detectors ignore smaller things

        readonly Dictionary<Mesh, (Vector3[] vertices, int[][] triangles)> _meshes =
            new Dictionary<Mesh, (Vector3[], int[][])>();
        readonly bool[] _seen = new bool[Cells * Cells];

        /// <summary>True when unknown (not a mesh, or one that cannot be read in a build).</summary>
        public bool Fills(Renderer r)
        {
            var size = r.bounds.size;
            if (!(r is MeshRenderer) || Mathf.Max(size.x, size.z) < Smallest) return true;
            var filter = r.GetComponent<MeshFilter>();
            var mesh = filter != null ? filter.sharedMesh : null;
            if (mesh == null || !Read(mesh, out var data)) return true;
            // Static batching puts many objects into one mesh, already in world space.
            var batched = r.isPartOfStaticBatch;
            var first = batched ? ((MeshRenderer)r).subMeshStartIndex : 0;
            var count = batched ? r.sharedMaterials.Length : data.triangles.Length;
            var toWorld = batched ? Matrix4x4.identity : r.transform.localToWorldMatrix;
            for (var axis = 0; axis < 3; axis++)
            {
                int u = (axis + 1) % 3, v = (axis + 2) % 3;
                if (size[u] < Thin || size[v] < Thin) continue;
                System.Array.Clear(_seen, 0, _seen.Length);
                for (var s = first; s < first + count && s < data.triangles.Length; s++)
                    Draw(data.vertices, data.triangles[s], toWorld, r.bounds.min, size, u, v);
                var covered = 0;
                foreach (var c in _seen) if (c) covered++;
                if (covered < Full * _seen.Length) return false;
            }
            return true;
        }

        /// <summary>The shadow of the triangles on one side of the box.</summary>
        void Draw(Vector3[] vertices, int[] triangles, Matrix4x4 toWorld, Vector3 min, Vector3 size, int u, int v)
        {
            Vector2 Cell(int index)
            {
                var p = toWorld.MultiplyPoint3x4(vertices[index]) - min;
                return new Vector2(p[u] / size[u] * Cells - 0.5f, p[v] / size[v] * Cells - 0.5f); // centres on integers
            }
            for (var i = 0; i + 2 < triangles.Length; i += 3)
            {
                Vector2 a = Cell(triangles[i]), b = Cell(triangles[i + 1]), c = Cell(triangles[i + 2]);
                var x1 = Mathf.Min(Cells - 1, Mathf.FloorToInt(Mathf.Max(a.x, b.x, c.x)));
                var y1 = Mathf.Min(Cells - 1, Mathf.FloorToInt(Mathf.Max(a.y, b.y, c.y)));
                for (var x = Mathf.Max(0, Mathf.CeilToInt(Mathf.Min(a.x, b.x, c.x))); x <= x1; x++)
                for (var y = Mathf.Max(0, Mathf.CeilToInt(Mathf.Min(a.y, b.y, c.y))); y <= y1; y++)
                    if (!_seen[x * Cells + y] && Inside(new Vector2(x, y), a, b, c)) _seen[x * Cells + y] = true;
            }
        }

        static bool Inside(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = Side(p, a, b), d2 = Side(p, b, c), d3 = Side(p, c, a);
            const float e = 1e-4f; // centres on the edge between two triangles belong to both
            return !((d1 < -e || d2 < -e || d3 < -e) && (d1 > e || d2 > e || d3 > e));
        }

        static float Side(Vector2 p, Vector2 a, Vector2 b) => (p.x - b.x) * (a.y - b.y) - (a.x - b.x) * (p.y - b.y);

        bool Read(Mesh mesh, out (Vector3[] vertices, int[][] triangles) data)
        {
            if (_meshes.TryGetValue(mesh, out data)) return data.vertices != null;
#if UNITY_EDITOR
            // Also reads imported models without "Read/Write".
            using var all = UnityEditor.MeshUtility.AcquireReadOnlyMeshData(mesh);
#else
            if (!mesh.isReadable)
            {
                _meshes[mesh] = default;
                return false;
            }
            using var all = Mesh.AcquireReadOnlyMeshData(mesh);
#endif
            var source = all[0];
            using var vertices = new NativeArray<Vector3>(source.vertexCount, Allocator.Temp);
            source.GetVertices(vertices);
            data.vertices = vertices.ToArray();
            data.triangles = new int[source.subMeshCount][];
            for (var s = 0; s < source.subMeshCount; s++)
            {
                var part = source.GetSubMesh(s);
                if (part.topology != MeshTopology.Triangles)
                {
                    data.triangles[s] = System.Array.Empty<int>();
                    continue;
                }
                using var indices = new NativeArray<int>(part.indexCount, Allocator.Temp);
                source.GetIndices(indices, s);
                data.triangles[s] = indices.ToArray();
            }
            _meshes[mesh] = data;
            return true;
        }
    }
}
