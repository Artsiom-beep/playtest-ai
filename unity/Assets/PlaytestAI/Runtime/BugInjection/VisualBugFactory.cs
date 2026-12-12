using System.Collections.Generic;
using UnityEngine;

namespace PlaytestAI.BugInjection
{
    /// <summary>
    /// Creates visual bugs. Used by ArenaBuilder (the fixed planted bugs, held out for evaluation)
    /// and by <see cref="SpawnRandom"/> (random bugs for training-data runs).
    /// </summary>
    public static class VisualBugFactory
    {
        public const string ErrorShader = "Hidden/InternalErrorShader";

        /// <summary>A crate drawn with Unity's error shader: the magenta "missing material" look.</summary>
        public static VisualBug MissingMaterial(Transform parent, string id, Vector3 floorPoint, float size,
            Material error)
        {
            var crate = GameObject.CreatePrimitive(PrimitiveType.Cube);
            crate.name = id + "_Crate";
            crate.transform.SetParent(parent, true);
            crate.transform.position = floorPoint + Vector3.up * (size / 2f);
            crate.transform.localScale = Vector3.one * size;
            crate.GetComponent<Renderer>().sharedMaterial = error;

            var bug = Marker(parent, id, PlantedBugKind.MissingMaterial, floorPoint,
                new Bounds(crate.transform.position, Vector3.one * (size + 0.1f)));
            bug.created.Add(crate);
            return bug;
        }

        /// <summary>
        /// Redraws a floor tile as visual-only pieces around a rectangle, keeping the tile's collider.
        /// <paramref name="patch"/> null: nothing is drawn in the rectangle (render hole: you see
        /// through a floor you can walk on). Otherwise the rectangle is drawn with that material
        /// (stretched texture).
        /// </summary>
        public static VisualBug SplitTile(Transform parent, string id, Renderer tile, Vector2 center, Vector2 size,
            Material patch)
        {
            var b = tile.bounds;
            var top = b.max.y;
            float x0 = center.x - size.x / 2f, x1 = center.x + size.x / 2f;
            float z0 = center.y - size.y / 2f, z1 = center.y + size.y / 2f;
            var kind = patch == null ? PlantedBugKind.RenderHole : PlantedBugKind.StretchedTexture;
            var bug = Marker(parent, id, kind, new Vector3(center.x, top, center.y),
                new Bounds(new Vector3(center.x, top, center.y), new Vector3(size.x, 0.2f, size.y)));

            var mat = tile.sharedMaterial;
            // Four pieces around the rectangle (W and E span the whole tile depth).
            Piece(bug, id + "_W", mat, b.min.x, x0, b.min.z, b.max.z, b);
            Piece(bug, id + "_E", mat, x1, b.max.x, b.min.z, b.max.z, b);
            Piece(bug, id + "_S", mat, x0, x1, b.min.z, z0, b);
            Piece(bug, id + "_N", mat, x0, x1, z1, b.max.z, b);
            if (patch != null) Piece(bug, id + "_Patch", patch, x0, x1, z0, z1, b);

            tile.enabled = false;
            bug.hiddenRenderer = tile;
            return bug;
        }

        /// <summary>A copy of the floor material with broken texture mapping (WorldGrid _Stretch).</summary>
        public static Material Stretched(Material floor, Vector2 stretch)
        {
            var m = new Material(floor) { name = "StretchedTexture" };
            m.SetVector("_Stretch", new Vector4(stretch.x, stretch.y, 0f, 0f));
            return m;
        }

        /// <summary>
        /// Training-data runs: removes the fixed planted visual bugs (they are the test set) and
        /// plants <paramref name="perKind"/> random ones of each kind on free floor tiles.
        /// </summary>
        public static List<VisualBug> SpawnRandom(System.Random rng, int perKind, Transform parent)
        {
            foreach (var old in Object.FindObjectsByType<VisualBug>(FindObjectsSortMode.None)) old.Remove();

            var tiles = new List<Renderer>();
            foreach (var r in Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
                if (r.enabled && r.name.StartsWith("Tile_")) tiles.Add(r);
            tiles.Sort((a, b) => string.CompareOrdinal(a.name, b.name)); // deterministic for a seed
            Shuffle(tiles, rng);

            var bugs = new List<VisualBug>();
            var error = new Material(Shader.Find(ErrorShader));
            var next = 0;
            for (var k = 0; k < perKind && next + 1 < tiles.Count; k++)
            {
                var hole = tiles[next++];
                bugs.Add(SplitTile(parent, $"render_hole_r{k}", hole, RandomRect(rng, hole.bounds, out var hs), hs, null));
                var patchTile = tiles[next++];
                var s = Range(rng, 0.05f, 0.25f);
                var stretch = rng.NextDouble() < 0.5 ? new Vector2(s, 1f) : new Vector2(1f, s);
                var rect = RandomRect(rng, patchTile.bounds, out var ps);
                bugs.Add(SplitTile(parent, $"stretched_texture_r{k}", patchTile, rect, ps,
                    Stretched(patchTile.sharedMaterial, stretch)));
            }
            // Crates on the remaining full tiles.
            for (var k = 0; k < perKind && next < tiles.Count; next++)
            {
                var t = tiles[next].bounds;
                var p = new Vector3(Range(rng, t.min.x + 1.5f, t.max.x - 1.5f), t.max.y, Range(rng, t.min.z + 1.5f, t.max.z - 1.5f));
                var size = Range(rng, 0.6f, 2f);
                if (Blocked(p, size)) continue; // inside a platform, a step or the ramp
                bugs.Add(MissingMaterial(parent, $"missing_material_r{k}", p, size, error));
                k++;
            }
            return bugs;
        }

        static bool Blocked(Vector3 floorPoint, float size)
        {
            var hits = Physics.OverlapBox(floorPoint + Vector3.up * (size / 2f + 0.05f), Vector3.one * (size / 2f),
                Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
            foreach (var h in hits)
                if (!h.name.StartsWith("Tile_")) return true;
            return false;
        }

        static Vector2 RandomRect(System.Random rng, Bounds tile, out Vector2 size)
        {
            size = new Vector2(Range(rng, 1.5f, 4f), Range(rng, 1.5f, 4f));
            return new Vector2(Range(rng, tile.min.x + 0.5f + size.x / 2f, tile.max.x - 0.5f - size.x / 2f),
                Range(rng, tile.min.z + 0.5f + size.y / 2f, tile.max.z - 0.5f - size.y / 2f));
        }

        static VisualBug Marker(Transform parent, string id, PlantedBugKind kind, Vector3 position, Bounds zone)
        {
            var go = new GameObject(id);
            go.transform.SetParent(parent, true);
            go.transform.position = position;
            var planted = go.AddComponent<PlantedBug>();
            planted.bugId = id;
            planted.kind = kind;
            planted.radius = Mathf.Max(zone.extents.x, zone.extents.z) + 0.5f;
            var bug = go.AddComponent<VisualBug>();
            bug.kind = kind;
            bug.zone = zone;
            return bug;
        }

        static void Piece(VisualBug bug, string name, Material mat, float x0, float x1, float z0, float z1, Bounds tile)
        {
            if (x1 - x0 < 0.01f || z1 - z0 < 0.01f) return;
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(bug.transform.parent, true);
            go.transform.position = new Vector3((x0 + x1) / 2f, tile.center.y, (z0 + z1) / 2f);
            go.transform.localScale = new Vector3(x1 - x0, tile.size.y, z1 - z0);
            Object.DestroyImmediate(go.GetComponent<Collider>()); // the original tile still collides
            go.GetComponent<Renderer>().sharedMaterial = mat;
            bug.created.Add(go);
        }

        static float Range(System.Random rng, float a, float b) => a + (float)rng.NextDouble() * (b - a);

        static void Shuffle<T>(IList<T> list, System.Random rng)
        {
            for (var i = list.Count - 1; i > 0; i--)
            {
                var j = rng.Next(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
        }
    }
}
