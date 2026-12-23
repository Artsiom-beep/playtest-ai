using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace EmberKeeper.EditorTools
{
    /// <summary>Builds the only level from code. Menu: Ember Keeper > Build Level.
    /// Its known bugs are listed in BUGS.md, not in the scene.</summary>
    public static class EmberLevelBuilder
    {
        const string ScenePath = "Assets/Game/Scenes/EmberLevel.unity", MatDir = "Assets/Game/Materials";
        static GameObject _root;
        static Material _stone, _brick, _wood, _lava, _ember, _iron, _water, _portal, _rock, _hero;

        [MenuItem("Ember Keeper/Build Level")]
        public static void Build()
        {
            Directory.CreateDirectory("Assets/Game/Scenes");
            Directory.CreateDirectory(MatDir);
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            _root = new GameObject("Level");
            Materials();
            Mood();

            // Two banks of a lava river (x -3..3). The west bank has a dry well at (-14, -12).
            Floor("West_N", -24f, -3f, -10.5f, 18f);
            Floor("West_S", -24f, -3f, -18f, -13.5f);
            Floor("West_WellW", -24f, -15.5f, -13.5f, -10.5f);
            Floor("West_WellE", -12.5f, -3f, -13.5f, -10.5f);
            Box("Well_Bottom", new Vector3(-14f, -3.3f, -12f), new Vector3(3f, 1f, 3f), _brick);
            Floor("East", 3f, 24f, -18f, 18f);
            Box("Wall_N", new Vector3(0f, 1.5f, 18.5f), new Vector3(50f, 5f, 1f), _brick);
            Box("Wall_S", new Vector3(0f, 1.5f, -18.5f), new Vector3(50f, 5f, 1f), _brick);
            Box("Wall_E", new Vector3(24.5f, 1.5f, 0f), new Vector3(1f, 5f, 36f), _brick);
            Box("Wall_W", new Vector3(-24.5f, 1.5f, 0f), new Vector3(1f, 5f, 36f), _brick);

            Crossings();

            var embers = new[] { Ember("Ember_W", -6f, 8f, 1), Ember("Ember_SW", -19f, -6f, 1), Ember("Ember_NE", 12f, 6f, 2), Ember("Ember_SE", 8f, -14f, 1) };
            var ne = Brazier("Brazier_NE", 12f, 13f, 1);
            var braziers = new[] { Brazier("Brazier_NW", -21f, 15f, 1), ne, Brazier("Brazier_SW", -8f, -14f, 1), Brazier("Brazier_SE", 19f, -13f, 2) };

            // The vault: a room whose gate opens while Brazier_NE burns.
            Box("Vault_W", new Vector3(15f, 1.75f, 13.5f), new Vector3(0.5f, 3.5f, 9f), _brick);
            Box("Vault_S1", new Vector3(16.25f, 1.75f, 9f), new Vector3(2.5f, 3.5f, 0.5f), _brick);
            Box("Vault_S2", new Vector3(22.25f, 1.75f, 9f), new Vector3(3.5f, 3.5f, 0.5f), _brick);
            var gate = Box("Vault_Gate", new Vector3(19f, 1.5f, 9f), new Vector3(3f, 3f, 0.3f), _iron);
            gate.AddComponent<Gate>().brazier = ne;
            Box("Vault_Altar", new Vector3(20f, 0.5f, 15.5f), new Vector3(2f, 1f, 1f), _rock);

            // A ruined wall with a portal through it, and a portal across the river.
            Box("Ruin", new Vector3(-16f, 1.5f, 12f), new Vector3(0.6f, 3f, 9f), _brick);
            Link(Portal("Portal_RuinW", -19f, 12f), Portal("Portal_RuinE", -13f, 12f));
            Link(Portal("Portal_SW", -21.5f, -15.5f), Portal("Portal_E", 21.5f, -5f));

            var spring = Disc("Spring", new Vector3(-18f, 0.03f, 0f), 3f, _water);
            Trigger(spring, "Spring", 1.5f).AddComponent<HealingSpring>();

            Box("Rock_1", new Vector3(-10f, 0.6f, -5f), new Vector3(1.6f, 1.2f, 1.4f), _rock, 25f);
            Box("Rock_2", new Vector3(16f, 0.7f, 2f), new Vector3(1.8f, 1.4f, 1.6f), _rock, 50f);
            Box("Rock_3", new Vector3(8f, 0.75f, -4f), new Vector3(1.5f, 1.5f, 1.5f), null, 10f);
            // Collider of a statue that was cut from the level.
            Box("Statue", new Vector3(-9f, 1.5f, 3f), new Vector3(4f, 3f, 0.5f), _rock).GetComponent<Renderer>().enabled = false;

            var player = Player(new Vector3(-12f, 1.1f, 6f));
            var hud = new GameObject("Hud").AddComponent<Hud>();
            hud.player = player;
            hud.braziers = braziers;

            EditorSceneManager.SaveScene(scene, ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
            AssetDatabase.SaveAssets();
            Debug.Log($"[EmberKeeper] Level built, {embers.Length} embers, {braziers.Length} braziers.");
        }

        static void Crossings()
        {
            foreach (var (name, z) in new[] { ("BridgeN", 10f), ("BridgeS", -10f) })
                for (var i = 0; i < 4; i++)
                {
                    var plank = Box($"{name}_Plank{i}", new Vector3(-2.25f + 1.5f * i, -0.15f, z), new Vector3(1.5f, 0.3f, 4f), _wood);
                    if (name == "BridgeS" && i == 2) Object.DestroyImmediate(plank.GetComponent<Collider>());
                }
            var ferry = Box("Ferry", new Vector3(0f, -0.2f, 0f), new Vector3(2.6f, 0.4f, 3f), _wood);
            ferry.AddComponent<Rigidbody>().isKinematic = true;
            ferry.AddComponent<Ferry>();

            var lava = Box("Lava", new Vector3(0f, -3f, 0f), new Vector3(6f, 1f, 36f), _lava);
            lava.GetComponent<BoxCollider>().isTrigger = true;
            var script = lava.AddComponent<Lava>();
            script.checkpoints = new[] { Checkpoint("Checkpoint_W", -7f), Checkpoint("Checkpoint_E", 7f) };
            for (var z = -12f; z <= 12f; z += 12f) PointLight(new Vector3(0f, -1f, z), new Color(1f, 0.45f, 0.1f), 11f, 2.2f);
        }

        static Transform Checkpoint(string name, float x)
        {
            var go = Disc(name, new Vector3(x, 0.02f, 0f), 1.6f, _iron);
            var point = new GameObject(name + "_Point").transform;
            point.SetParent(go.transform.parent);
            point.position = new Vector3(x, 1.05f, 0f);
            return point;
        }

        static EmberSource Ember(string name, float x, float z, int amount)
        {
            var stone = Disc(name + "_Stone", new Vector3(x, 0.05f, z), 1.2f, _rock);
            var ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Object.DestroyImmediate(ball.GetComponent<Collider>());
            Place(ball, name + "_Glow", new Vector3(x, 0.45f, z), Vector3.one * 0.5f, _ember);
            var ember = Trigger(stone, name, 0.9f).AddComponent<EmberSource>();
            ember.amount = amount;
            ember.glow = ball.GetComponent<Renderer>();
            return ember;
        }

        static Brazier Brazier(string name, float x, float z, int fuelNeeded)
        {
            var bowl = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Place(bowl, name + "_Bowl", new Vector3(x, 0.5f, z), new Vector3(1.2f, 0.5f, 1.2f), _iron);
            var flame = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Object.DestroyImmediate(flame.GetComponent<Collider>());
            Place(flame, name + "_Flame", new Vector3(x, 1.4f, z), new Vector3(0.7f, 1.1f, 0.7f), _ember);
            var brazier = Trigger(bowl, name, 1.6f).AddComponent<Brazier>();
            brazier.fuelNeeded = fuelNeeded;
            brazier.flame = flame.GetComponent<Renderer>();
            brazier.glow = PointLight(new Vector3(x, 2f, z), new Color(1f, 0.6f, 0.2f), 9f, 2.5f);
            return brazier;
        }

        static Portal Portal(string name, float x, float z)
        {
            var ring = Disc(name + "_Ring", new Vector3(x, 0.03f, z), 1.6f, _portal);
            return Trigger(ring, name, 0.7f).AddComponent<Portal>();
        }

        static void Link(Portal a, Portal b)
        {
            a.twin = b;
            b.twin = a;
        }

        static Keeper Player(Vector3 position)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            Place(go, "Player", position, Vector3.one, _hero);
            var slick = new PhysicsMaterial("Slick") { dynamicFriction = 0f, staticFriction = 0f, frictionCombine = PhysicsMaterialCombine.Minimum };
            AssetDatabase.CreateAsset(slick, MatDir + "/Slick.physicMaterial");
            go.GetComponent<Collider>().sharedMaterial = slick;
            go.AddComponent<Rigidbody>().constraints = RigidbodyConstraints.FreezeRotation;
            go.AddComponent<PlayerInput>();
            go.AddComponent<KeeperBody>();
            return go.AddComponent<Keeper>();
        }

        // --- helpers ---

        static void Floor(string name, float x0, float x1, float z0, float z1) =>
            Box("Floor_" + name, new Vector3((x0 + x1) / 2f, -2f, (z0 + z1) / 2f), new Vector3(x1 - x0, 4f, z1 - z0), _stone);

        static GameObject Box(string name, Vector3 centre, Vector3 size, Material mat, float turn = 0f)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Place(go, name, centre, size, mat);
            go.transform.rotation = Quaternion.Euler(0f, turn, 0f);
            return go;
        }

        static GameObject Disc(string name, Vector3 centre, float diameter, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Object.DestroyImmediate(go.GetComponent<Collider>());
            Place(go, name, centre, new Vector3(diameter, 0.03f, diameter), mat);
            return go;
        }

        static void Place(GameObject go, string name, Vector3 centre, Vector3 size, Material mat)
        {
            go.name = name;
            go.transform.SetParent(_root.transform);
            go.transform.position = centre;
            go.transform.localScale = size;
            go.GetComponent<Renderer>().sharedMaterial = mat; // null = Unity's magenta
        }

        static GameObject Trigger(GameObject at, string name, float radius)
        {
            var go = new GameObject(name);
            go.transform.SetParent(_root.transform);
            go.transform.position = new Vector3(at.transform.position.x, 0f, at.transform.position.z);
            var c = go.AddComponent<SphereCollider>();
            c.isTrigger = true;
            c.radius = radius;
            c.center = Vector3.up * 0.5f;
            return go;
        }

        static Light PointLight(Vector3 at, Color color, float range, float intensity)
        {
            var light = new GameObject("Light").AddComponent<Light>();
            light.transform.SetParent(_root.transform);
            light.transform.position = at;
            light.type = LightType.Point;
            light.color = color;
            light.range = range;
            light.intensity = intensity;
            return light;
        }

        static void Mood()
        {
            RenderSettings.skybox = null;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.36f, 0.34f, 0.46f);
            var sun = Object.FindFirstObjectByType<Light>();
            sun.color = new Color(0.75f, 0.72f, 1f);
            sun.intensity = 0.8f;
            sun.transform.rotation = Quaternion.Euler(52f, 35f, 0f);
            var cam = Camera.main;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.07f, 0.06f, 0.12f);
            cam.transform.SetPositionAndRotation(new Vector3(0f, 36f, -26f), Quaternion.Euler(56f, 0f, 0f));
        }

        static void Materials()
        {
            _stone = Mat("Stone", new Color(0.62f, 0.62f, 0.7f), Slabs(), new Vector2(6f, 9f));
            _brick = Mat("Brick", new Color(0.5f, 0.42f, 0.5f), Slabs(), new Vector2(5f, 1f));
            _wood = Mat("Wood", new Color(0.55f, 0.36f, 0.2f));
            _rock = Mat("Rock", new Color(0.4f, 0.42f, 0.45f));
            _iron = Mat("Iron", new Color(0.25f, 0.26f, 0.32f));
            _hero = Mat("Hero", new Color(0.2f, 0.7f, 0.65f));
            _water = Glow(Mat("Water", new Color(0.2f, 0.6f, 0.9f)), new Color(0.05f, 0.25f, 0.4f));
            _portal = Glow(Mat("Portal", new Color(0.5f, 0.25f, 0.9f)), new Color(0.35f, 0.1f, 0.8f));
            _lava = Glow(Mat("Lava", new Color(0.9f, 0.3f, 0.05f)), new Color(1f, 0.28f, 0.03f));
            _ember = Glow(Mat("Ember", new Color(1f, 0.6f, 0.15f)), new Color(1.6f, 0.7f, 0.15f));
        }

        static Material Mat(string name, Color color, Texture2D tex = null, Vector2? tiling = null)
        {
            var m = new Material(Shader.Find("Standard")) { color = color };
            m.SetFloat("_Glossiness", 0.15f);
            if (tex != null)
            {
                m.mainTexture = tex;
                m.mainTextureScale = tiling ?? Vector2.one;
            }
            AssetDatabase.CreateAsset(m, $"{MatDir}/{name}.mat");
            return m;
        }

        static Material Glow(Material m, Color emission)
        {
            m.EnableKeyword("_EMISSION");
            m.SetColor("_EmissionColor", emission);
            return m;
        }

        static Texture2D Slabs()
        {
            const string path = MatDir + "/Slabs.png";
            var existing = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (existing != null) return existing;
            var tex = new Texture2D(128, 128);
            var rng = new System.Random(1);
            var tones = new float[4];
            for (var i = 0; i < 4; i++) tones[i] = 0.8f + 0.2f * (float)rng.NextDouble();
            for (var y = 0; y < 128; y++)
            for (var x = 0; x < 128; x++)
            {
                var joint = x % 64 < 2 || y % 64 < 2;
                var v = joint ? 0.45f : tones[x / 64 + 2 * (y / 64)] - 0.08f * (float)rng.NextDouble();
                tex.SetPixel(x, y, new Color(v, v, v));
            }
            File.WriteAllBytes(path, tex.EncodeToPNG());
            AssetDatabase.ImportAsset(path);
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }
    }
}
