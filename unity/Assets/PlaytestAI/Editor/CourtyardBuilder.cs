using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static PlaytestAI.Editor.ArenaBuilder;

namespace PlaytestAI.Editor
{
    /// <summary>
    /// A second test level that plays the role of "somebody else's game": an L-shaped courtyard
    /// with a raised terrace, steps, a colonnade, a fountain and crates, in different textures and
    /// light. On purpose it has NO PlaytestSession, NO PlayArea, NO spawn points and NO planted
    /// bugs: a playtest there must find everything from the geometry (PlaytestBootstrap,
    /// SpawnFinder, PlayArea.Resolve) and bugs are injected at runtime (BugInjector). Detectors
    /// were never tuned on it, so its scores show how they generalise.
    /// Menu: PlaytestAI > Build Courtyard. Level is code: change this file, not the scene.
    /// </summary>
    public static class CourtyardBuilder
    {
        public const string ScenePath = Root + "/Scenes/Courtyard.unity";
        const float T = 8f; // ground tile size

        [MenuItem("PlaytestAI/Build Courtyard")]
        public static void Build()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            BuildLevel();
            var sun = Object.FindFirstObjectByType<Light>();
            if (sun != null)
            {
                // Low, warm evening sun: a different look from the arena's default light.
                sun.transform.rotation = Quaternion.Euler(28f, -60f, 0f);
                sun.color = new Color(1f, 0.86f, 0.7f);
                sun.intensity = 1.15f;
            }
            var cam = Camera.main;
            if (cam != null) cam.transform.SetPositionAndRotation(new Vector3(-8f, 40f, -30f), Quaternion.Euler(55f, 0f, 0f));
            EditorSceneManager.SaveScene(scene, ScenePath);
            AddToBuildSettings(ScenePath, first: false);
            Debug.Log($"[PlaytestAI] Courtyard built: {ScenePath}");
        }

        public static GameObject BuildLevel()
        {
            var root = new GameObject("Courtyard");
            var mats = CourtMaterials.Load();

            // Ground, top at y = 0: main yard 32 x 24 m and a north wing 16 x 16 m (grass).
            var ground = Child(root, "Ground");
            for (var ix = 0; ix < 4; ix++)
            for (var iz = 0; iz < 3; iz++)
                Paint(Box(ground, $"Yard_{ix}_{iz}", new Vector3(-24f + T * (ix + 0.5f), -0.5f, -12f + T * (iz + 0.5f)),
                    new Vector3(T, 1f, T)), mats.Cobble);
            for (var ix = 0; ix < 2; ix++)
            for (var iz = 0; iz < 2; iz++)
                Paint(Box(ground, $"Wing_{ix}_{iz}", new Vector3(-24f + T * (ix + 0.5f), -0.5f, 12f + T * (iz + 0.5f)),
                    new Vector3(T, 1f, T)), mats.Grass);

            // Boundary walls along the L, 4 m high.
            var walls = Child(root, "Walls");
            const float h = 4f;
            WallBox(walls, "Wall_S", new Vector3(-8f, h / 2f, -12.5f), new Vector3(34f, h, 1f), mats);
            WallBox(walls, "Wall_E", new Vector3(8.5f, h / 2f, 0f), new Vector3(1f, h, 24f), mats);
            WallBox(walls, "Wall_N_Yard", new Vector3(0.5f, h / 2f, 12.5f), new Vector3(17f, h, 1f), mats);
            WallBox(walls, "Wall_E_Wing", new Vector3(-7.5f, h / 2f, 20f), new Vector3(1f, h, 16f), mats);
            WallBox(walls, "Wall_N_Wing", new Vector3(-16f, h / 2f, 28.5f), new Vector3(18f, h, 1f), mats);
            WallBox(walls, "Wall_W", new Vector3(-24.5f, h / 2f, 8f), new Vector3(1f, h, 40f), mats);

            // Raised terrace in the south-east corner (1.5 m), reached by two 0.5 m steps.
            var terrace = Child(root, "Terrace");
            Paint(Box(terrace, "Terrace", new Vector3(4f, 0.75f, -8f), new Vector3(8f, 1.5f, 8f)), mats.Sandstone);
            Paint(Box(terrace, "Step_1", new Vector3(-2.25f, 0.25f, -8f), new Vector3(1.5f, 0.5f, 4f)), mats.Sandstone);
            Paint(Box(terrace, "Step_2", new Vector3(-0.75f, 0.5f, -8f), new Vector3(1.5f, 1f, 4f)), mats.Sandstone);

            // Colonnade across the yard and a fountain: visible obstacles bots bump into.
            var props = Child(root, "Props");
            for (var i = 0; i < 5; i++)
                Paint(Box(props, $"Pillar_{i}", new Vector3(-20f + 4f * i, 2f, 4f), new Vector3(1f, 4f, 1f)), mats.Sandstone);
            Paint(Box(props, "Fountain_Basin", new Vector3(-8f, 0.3f, -3f), new Vector3(4f, 0.6f, 4f)), mats.Sandstone);
            Paint(Box(props, "Fountain_Column", new Vector3(-8f, 1.3f, -3f), new Vector3(0.6f, 1.4f, 0.6f)), mats.Sandstone);
            // Crates and benches: ordinary boxes that are NOT bugs (hard negatives for the
            // missing-material classifier, ordinary blocks for the invisible-wall detector).
            Paint(Box(props, "Crate_1", new Vector3(-20f, 0.5f, 24f), new Vector3(1f, 1f, 1f)), mats.Wood);
            Paint(Box(props, "Crate_2", new Vector3(-11f, 0.5f, 19f), new Vector3(1.2f, 1f, 1.2f)), mats.Wood);
            Paint(Box(props, "Crate_3", new Vector3(5f, 0.6f, 9.5f), new Vector3(1.2f, 1.2f, 1.2f)), mats.Wood);
            Paint(Box(props, "Bench_1", new Vector3(-16f, 0.25f, -9f), new Vector3(3f, 0.5f, 0.8f)), mats.Wood);
            Paint(Box(props, "Bench_2", new Vector3(-2f, 0.25f, 9f), new Vector3(0.8f, 0.5f, 3f)), mats.Wood);
            return root;
        }

        static void WallBox(GameObject parent, string name, Vector3 c, Vector3 size, CourtMaterials mats) =>
            Paint(Box(parent, name, c, size), mats.Sandstone);

        static GameObject Paint(GameObject go, Material m)
        {
            go.GetComponent<Renderer>().sharedMaterial = m;
            return go;
        }

        /// <summary>Courtyard look: cobblestones, grass, sandstone, wood (generated 64 px textures).</summary>
        class CourtMaterials
        {
            public Material Cobble, Grass, Sandstone, Wood;

            public static CourtMaterials Load()
            {
                var grid = Shader.Find("PlaytestAI/WorldGrid");
                var m = new CourtMaterials
                {
                    Cobble = Materials.Mat("CourtCobble", grid, Materials.Texture("CourtCobble", CobblePixel), Color.white, 1f, Vector2.one),
                    Grass = Materials.Mat("CourtGrass", grid, Materials.Texture("CourtGrass", GrassPixel), Color.white, 0.25f, Vector2.one),
                    Sandstone = Materials.Mat("CourtSandstone", grid, Materials.Texture("CourtSandstone", SandstonePixel), Color.white, 0.5f, Vector2.one),
                    Wood = Materials.Mat("CourtWood", grid, Materials.Texture("CourtWood", WoodPixel), Color.white, 1f, Vector2.one),
                };
                AssetDatabase.SaveAssets();
                return m;
            }

            // Deterministic pseudo-random value in [0, 1) per integer cell.
            static float Hash(int x, int y) => Mathf.Repeat(Mathf.Sin(x * 12.9898f + y * 78.233f) * 43758.547f, 1f);

            // Irregular stones in offset rows; one tile = 1 m at scale 1.
            static Color CobblePixel(int x, int y)
            {
                var row = y / 13;
                var sx = (x + row * 7) / 11;
                if (y % 13 == 0 || (x + row * 7) % 11 == 0) return new Color(0.22f, 0.21f, 0.2f);
                var v = 0.38f + 0.12f * Hash(sx, row);
                return new Color(v, v * 0.97f, v * 0.92f);
            }

            static Color GrassPixel(int x, int y)
            {
                var n = 0.6f * Hash(x / 2, y / 2) + 0.4f * Hash(x / 5 + 100, y / 5);
                return new Color(0.2f + 0.08f * n, 0.38f + 0.18f * n, 0.14f + 0.06f * n);
            }

            static Color SandstonePixel(int x, int y)
            {
                var band = 0.04f * Mathf.Sin(y * 0.6f) + 0.05f * Hash(x / 8, y / 4);
                if (y % 32 == 0) return new Color(0.6f, 0.52f, 0.4f);
                return new Color(0.82f + band, 0.72f + band, 0.55f + band);
            }

            static Color WoodPixel(int x, int y)
            {
                if (x % 16 == 0) return new Color(0.25f, 0.16f, 0.08f);
                var grain = 0.06f * Mathf.Sin(y * 0.9f + Hash(x / 16, 0) * 6f);
                return new Color(0.5f + grain, 0.33f + grain, 0.17f + grain);
            }
        }
    }
}
