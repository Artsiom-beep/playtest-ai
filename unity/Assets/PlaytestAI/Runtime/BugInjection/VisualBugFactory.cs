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

        /// <summary>
        /// A copy of the floor material with broken texture mapping. The level's WorldGrid shader
        /// has its own _Stretch; any other material gets its main texture scale squashed instead.
        /// </summary>
        public static Material Stretched(Material floor, Vector2 stretch)
        {
            var m = new Material(floor) { name = "StretchedTexture" };
            if (m.HasProperty("_Stretch")) m.SetVector("_Stretch", new Vector4(stretch.x, stretch.y, 0f, 0f));
            else m.mainTextureScale = Vector2.Scale(m.mainTextureScale, stretch);
            return m;
        }

        /// <summary>
        /// Training-data runs: removes the level's fixed visual bugs (they are the test set) and
        /// plants <paramref name="perKind"/> random ones of each kind on floor pieces found by
        /// geometry (<see cref="LevelGeometry.FloorPieces"/>), so this works in any scene.
        /// Bugs keep <see cref="BugInjector.MinDistance"/> from each other and from other bugs.
        /// </summary>
        public static List<VisualBug> SpawnRandom(System.Random rng, int perKind, Transform parent)
        {
            foreach (var old in Object.FindObjectsByType<VisualBug>(FindObjectsSortMode.None)) old.Remove();
            // A game's own magenta objects are not labelled: the model would learn that they are fine.
            foreach (var r in Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
                if (r.enabled && r.sharedMaterial == null) r.enabled = false;

            var tiles = LevelGeometry.FloorPieces();
            LevelGeometry.Shuffle(tiles, rng);
            var taken = LevelGeometry.PlantedPositions();
            var bugs = new List<VisualBug>();
            var error = new Material(Shader.Find(ErrorShader));
            var next = 0;

            // Picks the next tile with room for a rectangle far from other bugs.
            bool NextRect(out Renderer tile, out Vector2 centre, out Vector2 size)
            {
                for (; next < tiles.Count; next++)
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    centre = LevelGeometry.RandomRect(rng, tiles[next].bounds, 1.5f, 4f, out size);
                    if (!LevelGeometry.FarFrom(new Vector3(centre.x, 0f, centre.y), taken, BugInjector.MinDistance)) continue;
                    if (!LevelGeometry.RectIsFree(tiles[next].bounds, centre, size)) continue;
                    tile = tiles[next++];
                    taken.Add(new Vector3(centre.x, 0f, centre.y));
                    return true;
                }
                tile = null;
                centre = size = Vector2.zero;
                return false;
            }

            for (var k = 0; k < perKind; k++)
            {
                if (NextRect(out var hole, out var hc, out var hs))
                    bugs.Add(SplitTile(parent, $"render_hole_r{k}", hole, hc, hs, null));
                if (NextRect(out var patchTile, out var pc, out var ps))
                {
                    var s = LevelGeometry.Range(rng, 0.05f, 0.25f);
                    var stretch = rng.NextDouble() < 0.5 ? new Vector2(s, 1f) : new Vector2(1f, s);
                    bugs.Add(SplitTile(parent, $"stretched_texture_r{k}", patchTile, pc, ps,
                        Stretched(patchTile.sharedMaterial, stretch)));
                }
            }
            // Crates: on unused tiles first, then on any tile (a level can have few, large floors).
            for (int k = 0, tries = 0; k < perKind && tries < 20 * tiles.Count; tries++, next++)
            {
                var t = tiles[next % tiles.Count].bounds;
                var size = LevelGeometry.Range(rng, 0.6f, 2f);
                var p = new Vector3(LevelGeometry.Range(rng, t.min.x + 1.5f, t.max.x - 1.5f), t.max.y,
                    LevelGeometry.Range(rng, t.min.z + 1.5f, t.max.z - 1.5f));
                if (!LevelGeometry.FarFrom(p, taken, BugInjector.MinDistance)) continue;
                if (LevelGeometry.Blocked(p, Vector3.one * (size / 2f), Quaternion.identity)) continue;
                bugs.Add(MissingMaterial(parent, $"missing_material_r{k}", p, size, error));
                taken.Add(p);
                k++;
            }
            return bugs;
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
    }
}
