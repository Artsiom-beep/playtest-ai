using System.Collections.Generic;
using System.IO;
using PlaytestAI.Bots;
using PlaytestAI.BugInjection;
using PlaytestAI.Movement;
using PlaytestAI.Npc;
using PlaytestAI.Session;
using PlaytestAI.Telemetry;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Demonstrations;
using Unity.MLAgents.Policies;
using Unity.MLAgents.Sensors;
using Unity.InferenceEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PlaytestAI.Editor
{
    /// <summary>
    /// Builds the test level from code so it is reproducible and reviewable in git.
    /// The level is a 40x40 m platformer arena with five bugs planted on purpose
    /// (positions are the ground truth for evaluation):
    ///   stuck_trap     (15, 0, 15)   3 m deep pit; jump height is only ~1.8 m
    ///   collider_hole  (-15, 0, 5)   floor patch that renders but has no collider
    ///   invisible_wall (0, 0, -12)   collider without renderer
    ///   physics_spike  (8, 0, -6)    jump pad with a 10x force typo
    ///   perf_hotspot   (-8, 0, -12)  zone with a per-frame, per-bot expensive effect
    /// and three visual bugs, found in screenshots (the held-out test set of the visual classifier):
    ///   missing_material  (-14, 0, -6)  crate drawn with the error shader (magenta)
    ///   render_hole       (-5, 0, -5)   floor you can walk on but is not drawn
    ///   stretched_texture (6, 0, 6)     floor patch with broken texture mapping
    ///
    /// Menu: PlaytestAI > Build Test Arena. CLI: -executeMethod PlaytestAI.Editor.ArenaBuilder.Build
    /// </summary>
    public static class ArenaBuilder
    {
        public const string Root = "Assets/PlaytestAI";
        public const string ScenePath = Root + "/Scenes/TestArena.unity";
        public const string PrefabDir = Root + "/Prefabs";
        /// <summary>Trained ONNX policies: Explorer.onnx, Npc.onnx (named after the behavior).</summary>
        public const string ModelDir = Root + "/Models";
        public const float Half = 20f;
        const float Tile = 10f;

        public static readonly Vector3 StuckTrap = new Vector3(15f, 0f, 15f);
        public static readonly Vector3 ColliderHole = new Vector3(-15f, 0f, 5f);
        public static readonly Vector3 InvisibleWall = new Vector3(0f, 0f, -12f);
        public static readonly Vector3 PhysicsSpike = new Vector3(8f, 0f, -6f);
        public static readonly Vector3 PerfHotspot = new Vector3(-8f, 0f, -12f);
        public static readonly Vector3 MissingMaterialBug = new Vector3(-14f, 0f, -6f);
        public static readonly Vector3 RenderHoleBug = new Vector3(-5f, 0f, -5f);
        public static readonly Vector3 StretchedTextureBug = new Vector3(6f, 0f, 6f);
        public const string MaterialDir = Root + "/Materials";

        [MenuItem("PlaytestAI/Build Test Arena")]
        public static void Build()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            Directory.CreateDirectory(PrefabDir);

            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            var arena = BuildLevel();
            var spawns = arena.transform.Find("SpawnPoints");

            var random = SavePrefab(CreateRandomBot(), "RandomWalkerBot");
            var explorer = SavePrefab(CreateExplorerBot(), "ExplorerBot");
            var npc = SavePrefab(CreateNpc(), "NpcCompanion");
            SavePrefabsAsset(random, explorer, npc);

            var sessionGo = new GameObject("PlaytestSession");
            var recorder = sessionGo.AddComponent<TelemetryRecorder>();
            recorder.tickHz = 10f;
            var session = sessionGo.AddComponent<PlaytestSession>();
            session.randomBotPrefab = random;
            session.explorerBotPrefab = explorer;
            session.npcPrefab = npc;
            var points = new List<Transform>();
            foreach (Transform t in spawns) points.Add(t);
            session.spawnPoints = points.ToArray();

            var cam = Camera.main;
            if (cam != null)
            {
                cam.transform.SetPositionAndRotation(new Vector3(0f, 45f, -30f), Quaternion.Euler(55f, 0f, 0f));
            }

            EditorSceneManager.SaveScene(scene, ScenePath);
            AddToBuildSettings(ScenePath);
            Debug.Log($"[PlaytestAI] Test arena built: {ScenePath}");
        }

        /// <summary>Creates the level geometry and planted bugs in the active scene. Used by tests.</summary>
        public static GameObject BuildLevel()
        {
            var arena = new GameObject("Arena");
            // Explicit play area: the inner faces of the outer walls and the original kill height,
            // so arena results stay comparable with every run before PlayArea existed.
            var area = arena.AddComponent<PlayArea>();
            area.min = new Vector2(-Half, -Half);
            area.max = new Vector2(Half, Half);
            area.killY = -10f;

            // Floor: 4x4 tiles of 10 m, top surface at y = 0. The tile containing the hole is split.
            var floor = Child(arena, "Floor");
            for (var ix = 0; ix < 4; ix++)
            for (var iz = 0; iz < 4; iz++)
            {
                var center = new Vector3(-Half + Tile * (ix + 0.5f), -0.5f, -Half + Tile * (iz + 0.5f));
                if (Mathf.Approximately(center.x, ColliderHole.x) && Mathf.Approximately(center.z, ColliderHole.z))
                    BuildTileWithHole(floor, center, holeSize: 3f);
                else if (Mathf.Approximately(center.x, StuckTrap.x) && Mathf.Approximately(center.z, StuckTrap.z))
                    BuildTileWithPit(floor, center, pitSize: 3f, depth: 3f);
                else
                    Box(floor, $"Tile_{ix}_{iz}", center, new Vector3(Tile, 1f, Tile));
            }

            // Outer walls. 6 m: the first 3 m walls were in jumping reach from the High_Platform
            // (2.4 m + 1.8 m jump), and the trained RL explorer walked out of the level that way.
            const float wallH = 6f;
            var walls = Child(arena, "Walls");
            Box(walls, "Wall_N", new Vector3(0f, wallH / 2f, Half + 0.5f), new Vector3(2 * Half + 2f, wallH, 1f));
            Box(walls, "Wall_S", new Vector3(0f, wallH / 2f, -Half - 0.5f), new Vector3(2 * Half + 2f, wallH, 1f));
            Box(walls, "Wall_E", new Vector3(Half + 0.5f, wallH / 2f, 0f), new Vector3(1f, wallH, 2 * Half));
            Box(walls, "Wall_W", new Vector3(-Half - 0.5f, wallH / 2f, 0f), new Vector3(1f, wallH, 2 * Half));

            // Platforming: steps up to a high platform, plus a ramp. All solid down to the floor:
            // the first version had floating slabs, and the Phase 1 benchmark found bots wedged
            // under their edges (real, unplanted level bugs - see docs/ai-workflow.md).
            var platforms = Child(arena, "Platforms");
            Box(platforms, "Step_1", new Vector3(-8f, 0.4f, 12f), new Vector3(4f, 0.8f, 4f));
            Box(platforms, "Step_2", new Vector3(-2f, 0.8f, 14f), new Vector3(4f, 1.6f, 4f));
            Box(platforms, "High_Platform", new Vector3(3f, 1.2f, 14f), new Vector3(6f, 2.4f, 6f));
            // Ramp: a thick box tilted 15 degrees whose underside is below the floor everywhere,
            // so there is no gap under it. Top surface rises from y=0 at z=-3.86 to y=2.07 at z=3.86.
            var ramp = Box(platforms, "Ramp", new Vector3(12f, -0.03f, 0.29f), new Vector3(3f, 2.2f, 8f));
            ramp.transform.rotation = Quaternion.Euler(-15f, 0f, 0f);

            // --- Planted bugs ---
            var bugs = Child(arena, "PlantedBugs");

            // 1. Stuck trap: a 3 m deep pit (built in the floor tile above). Jump height is ~1.8 m,
            //    so a player who drops in can never get out.
            var trap = Child(bugs, "StuckTrap");
            trap.transform.position = StuckTrap;
            Plant(trap, "stuck_trap_1", PlantedBugKind.StuckTrap, 2f);

            // 2. Collider hole: built inside the floor tile above; marker only here.
            var hole = Child(bugs, "ColliderHole");
            hole.transform.position = ColliderHole;
            Plant(hole, "collider_hole_1", PlantedBugKind.ColliderHole, 2f);

            // 3. Invisible wall in open floor.
            var inv = Box(bugs, "InvisibleWall", InvisibleWall + new Vector3(0f, 1.5f, 0f), new Vector3(4f, 3f, 0.5f));
            Object.DestroyImmediate(inv.GetComponent<MeshRenderer>());
            inv.transform.position = InvisibleWall + Vector3.up * 1.5f;
            var invMarker = Child(bugs, "InvisibleWallMarker");
            invMarker.transform.position = InvisibleWall;
            Plant(invMarker, "invisible_wall_1", PlantedBugKind.InvisibleWall, 2.5f);

            // 4. Physics spike: jump pad with the wrong force.
            var pad = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            pad.name = "BuggyJumpPad";
            pad.transform.SetParent(bugs.transform);
            pad.transform.position = PhysicsSpike + new Vector3(0f, 0.05f, 0f);
            pad.transform.localScale = new Vector3(2f, 0.05f, 2f);
            Object.DestroyImmediate(pad.GetComponent<Collider>());
            var trigger = pad.AddComponent<BoxCollider>();
            trigger.isTrigger = true;
            trigger.size = new Vector3(1f, 20f, 1f); // tall trigger so a walking capsule touches it
            pad.AddComponent<BuggyJumpPad>();
            Plant(pad, "physics_spike_1", PlantedBugKind.PhysicsSpike, 2f);

            // 5. Performance hotspot: invisible to the eye, visible in frame time.
            var lag = Child(bugs, "LaggyZone");
            lag.transform.position = PerfHotspot + Vector3.up;
            lag.AddComponent<LaggyZone>().radius = 2.5f;
            var lagMarker = Child(bugs, "LaggyZoneMarker");
            lagMarker.transform.position = PerfHotspot;
            Plant(lagMarker, "perf_hotspot_1", PlantedBugKind.PerfHotspot, 2.5f);

            // Surfaces: textured, so that a screenshot has something to look wrong against.
            var mats = Materials.Load();
            Paint(floor, mats.Floor);
            Paint(walls, mats.Wall);
            Paint(platforms, mats.Platform);
            pad.GetComponent<Renderer>().sharedMaterial = mats.JumpPad;

            // 6-8. Visual bugs: they play fine and look wrong. Fixed positions = held-out test set;
            //      training runs replace them with random ones (VisualBugFactory.SpawnRandom).
            Physics.SyncTransforms();
            VisualBugFactory.MissingMaterial(bugs.transform, "missing_material_1", MissingMaterialBug, 1.5f, mats.Error);
            VisualBugFactory.SplitTile(bugs.transform, "render_hole_1", FloorTile(floor, RenderHoleBug),
                new Vector2(RenderHoleBug.x, RenderHoleBug.z), new Vector2(3f, 3f), null);
            VisualBugFactory.SplitTile(bugs.transform, "stretched_texture_1", FloorTile(floor, StretchedTextureBug),
                new Vector2(StretchedTextureBug.x, StretchedTextureBug.z), new Vector2(3f, 3f), mats.Stretched);

            // Spawn points around the centre.
            var spawns = Child(arena, "SpawnPoints");
            for (var i = 0; i < 4; i++)
            {
                var s = Child(spawns, $"Spawn_{i}");
                var angle = i * Mathf.PI / 2f;
                s.transform.position = new Vector3(Mathf.Cos(angle) * 3f, 1f, Mathf.Sin(angle) * 3f);
            }

            return arena;
        }

        static void BuildTileWithPit(GameObject parent, Vector3 center, float pitSize, float depth)
        {
            var side = (Tile - pitSize) / 2f;
            var offset = pitSize / 2f + side / 2f;
            Box(parent, "PitTile_W", center + new Vector3(-offset, 0f, 0f), new Vector3(side, 1f, Tile));
            Box(parent, "PitTile_E", center + new Vector3(offset, 0f, 0f), new Vector3(side, 1f, Tile));
            Box(parent, "PitTile_S", center + new Vector3(0f, 0f, -offset), new Vector3(pitSize, 1f, side));
            Box(parent, "PitTile_N", center + new Vector3(0f, 0f, offset), new Vector3(pitSize, 1f, side));
            // Floor top at y = -depth; walls from the pit floor up to the surface (y = 0).
            var top = center.y + 0.5f;
            Box(parent, "Pit_Floor", new Vector3(center.x, top - depth - 0.5f, center.z), new Vector3(pitSize, 1f, pitSize));
            var wallY = top - depth / 2f;
            var h = pitSize / 2f + 0.1f;
            Box(parent, "Pit_Wall_W", new Vector3(center.x - h, wallY, center.z), new Vector3(0.2f, depth, pitSize));
            Box(parent, "Pit_Wall_E", new Vector3(center.x + h, wallY, center.z), new Vector3(0.2f, depth, pitSize));
            Box(parent, "Pit_Wall_S", new Vector3(center.x, wallY, center.z - h), new Vector3(pitSize, depth, 0.2f));
            Box(parent, "Pit_Wall_N", new Vector3(center.x, wallY, center.z + h), new Vector3(pitSize, depth, 0.2f));
        }

        static void BuildTileWithHole(GameObject parent, Vector3 center, float holeSize)
        {
            var side = (Tile - holeSize) / 2f;
            var offset = holeSize / 2f + side / 2f;
            Box(parent, "HoleTile_W", center + new Vector3(-offset, 0f, 0f), new Vector3(side, 1f, Tile));
            Box(parent, "HoleTile_E", center + new Vector3(offset, 0f, 0f), new Vector3(side, 1f, Tile));
            Box(parent, "HoleTile_S", center + new Vector3(0f, 0f, -offset), new Vector3(holeSize, 1f, side));
            Box(parent, "HoleTile_N", center + new Vector3(0f, 0f, offset), new Vector3(holeSize, 1f, side));
            // The bug: this patch is drawn like floor, but has no collider.
            var patch = Box(parent, "HoleTile_Patch_NoCollider", center, new Vector3(holeSize, 1f, holeSize));
            Object.DestroyImmediate(patch.GetComponent<Collider>());
        }

        static Renderer FloorTile(GameObject floor, Vector3 p)
        {
            foreach (var r in floor.GetComponentsInChildren<MeshRenderer>())
                if (r.name.StartsWith("Tile_") && r.bounds.min.x < p.x && p.x < r.bounds.max.x &&
                    r.bounds.min.z < p.z && p.z < r.bounds.max.z)
                    return r;
            throw new System.InvalidOperationException($"no plain floor tile at {p}");
        }

        static void Paint(GameObject group, Material m)
        {
            foreach (var r in group.GetComponentsInChildren<MeshRenderer>()) r.sharedMaterial = m;
        }

        /// <summary>
        /// Level materials. Textures are generated here (small PNGs under Materials/), so the
        /// level stays code. Delete the folder to regenerate them after changing a pattern.
        /// </summary>
        public class Materials
        {
            public Material Floor, Wall, Platform, JumpPad, Bot, Error, Stretched;

            public static Materials Load()
            {
                Directory.CreateDirectory(MaterialDir);
                var grid = Shader.Find("PlaytestAI/WorldGrid");
                var standard = Shader.Find("Standard");
                var floorTex = Texture("Floor", (x, y) => Checker(x, y, new Color(0.62f, 0.6f, 0.55f), new Color(0.5f, 0.48f, 0.44f)));
                var wallTex = Texture("Wall", Bricks);
                var platTex = Texture("Platform", (x, y) => Checker(x, y, new Color(0.42f, 0.52f, 0.62f), new Color(0.34f, 0.43f, 0.53f)));
                var m = new Materials
                {
                    Floor = Mat("Floor", grid, floorTex, Color.white, 0.5f, Vector2.one),
                    Wall = Mat("Wall", grid, wallTex, Color.white, 0.5f, Vector2.one),
                    Platform = Mat("Platform", grid, platTex, Color.white, 0.5f, Vector2.one),
                    JumpPad = Mat("JumpPad", standard, null, new Color(0.95f, 0.8f, 0.2f), 1f, Vector2.one),
                    Bot = Mat("Bot", standard, null, new Color(0.95f, 0.5f, 0.15f), 1f, Vector2.one),
                    Error = Mat("MissingMaterial", Shader.Find(VisualBugFactory.ErrorShader), null, Color.white, 1f, Vector2.one),
                    // Texture mapping squashed 8x along x: the planted stretched_texture bug.
                    Stretched = Mat("StretchedFloor", grid, floorTex, Color.white, 0.5f, new Vector2(0.12f, 1f)),
                };
                AssetDatabase.SaveAssets();
                return m;
            }

            // 64 px = 2x2 cells; at 0.5 tiles/m one cell is 1 m. Dark lines at cell edges.
            static Color Checker(int x, int y, Color a, Color b)
            {
                if (x % 32 == 0 || y % 32 == 0) return a * 0.7f;
                return (x / 32 + y / 32) % 2 == 0 ? a : b;
            }

            static Color Bricks(int x, int y)
            {
                var row = y / 16;
                var bx = (x + (row % 2) * 16) % 32;
                if (y % 16 == 0 || bx == 0) return new Color(0.75f, 0.72f, 0.68f); // mortar
                return row % 3 == 0 ? new Color(0.6f, 0.36f, 0.3f) : new Color(0.55f, 0.33f, 0.28f);
            }

            internal static Texture2D Texture(string name, System.Func<int, int, Color> pixel)
            {
                var path = $"{MaterialDir}/{name}.png";
                if (!File.Exists(path))
                {
                    var tex = new Texture2D(64, 64, TextureFormat.RGB24, false);
                    for (var y = 0; y < 64; y++)
                    for (var x = 0; x < 64; x++)
                        tex.SetPixel(x, y, pixel(x, y));
                    File.WriteAllBytes(path, tex.EncodeToPNG());
                    Object.DestroyImmediate(tex);
                    AssetDatabase.ImportAsset(path);
                    var importer = (TextureImporter)AssetImporter.GetAtPath(path);
                    importer.wrapMode = TextureWrapMode.Repeat;
                    importer.filterMode = FilterMode.Bilinear;
                    importer.SaveAndReimport();
                }
                return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            }

            internal static Material Mat(string name, Shader shader, Texture tex, Color color, float scale, Vector2 stretch)
            {
                var path = $"{MaterialDir}/{name}.mat";
                var m = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (m == null)
                {
                    m = new Material(shader);
                    AssetDatabase.CreateAsset(m, path);
                }
                m.shader = shader;
                // The error shader has no _MainTex/_Color: setting them would log errors.
                if (tex != null && m.HasProperty("_MainTex")) m.mainTexture = tex;
                if (m.HasProperty("_Color")) m.color = color;
                if (m.HasProperty("_Scale")) m.SetFloat("_Scale", scale);
                if (m.HasProperty("_Stretch")) m.SetVector("_Stretch", new Vector4(stretch.x, stretch.y, 0f, 0f));
                EditorUtility.SetDirty(m);
                return m;
            }
        }

        static GameObject CreateBotBase(string name)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            go.name = name;
            go.GetComponent<Renderer>().sharedMaterial = Materials.Load().Bot;
            Object.DestroyImmediate(go.GetComponent<Collider>());
            var capsule = go.AddComponent<CapsuleCollider>();
            capsule.height = 2f;
            capsule.radius = 0.4f;
            var rb = go.AddComponent<Rigidbody>();
            rb.mass = 70f;
            go.AddComponent<BotMotor>();
            return go;
        }

        static GameObject CreateRandomBot()
        {
            var go = CreateBotBase("RandomWalkerBot");
            go.AddComponent<RandomWalkerBot>();
            return go;
        }

        static void ConfigureAgent<T>(GameObject go, string behaviorName, int observationSize) where T : Agent
        {
            // Add the concrete Agent FIRST. DecisionRequester has [RequireComponent(typeof(Agent))]:
            // added before it, Unity silently adds a second, empty base Agent, and the requester
            // drives that one (0 observations, 0 reward). This broke the first training run.
            go.AddComponent<T>();
            var bp = go.GetComponent<BehaviorParameters>();
            if (bp == null) bp = go.AddComponent<BehaviorParameters>();
            bp.BehaviorName = behaviorName;
            bp.BrainParameters.VectorObservationSize = observationSize;
            bp.BrainParameters.ActionSpec = new ActionSpec(2, new[] { 2 });
            // Trained policy, if one was copied here after training (python/training/README).
            // Without a model the agent runs its Heuristic, or is driven by mlagents-learn.
            bp.Model = AssetDatabase.LoadAssetAtPath<ModelAsset>($"{ModelDir}/{behaviorName}.onnx");
            var dr = go.AddComponent<DecisionRequester>();
            dr.DecisionPeriod = 5;
            var rays = go.AddComponent<RayPerceptionSensorComponent3D>();
            rays.SensorName = behaviorName + "Rays";
            rays.RaysPerDirection = 4;
            rays.MaxRayDegrees = 90f;
            rays.RayLength = 12f;
            rays.StartVerticalOffset = 0f;
            rays.EndVerticalOffset = -1.5f; // angled down: lets the agent "see" holes in the floor
        }

        static GameObject CreateExplorerBot()
        {
            var go = CreateBotBase("ExplorerBot");
            ConfigureAgent<ExplorerAgent>(go, ExplorerAgent.BehaviorName, ExplorerAgent.ObservationSize);
            return go;
        }

        static GameObject CreateNpc()
        {
            var go = CreateBotBase("NpcCompanion");
            ConfigureAgent<NpcAgent>(go, NpcAgent.BehaviorName, NpcAgent.ObservationSize);
            // Tick "Record" in the inspector to save demonstrations for BC/GAIL (docs/npc-learning.md).
            // Relative directory is resolved from the Unity project folder -> <repo>/data/demos.
            var rec = go.AddComponent<DemonstrationRecorder>();
            rec.Record = false;
            rec.DemonstrationName = "NpcCompanion";
            rec.DemonstrationDirectory = "../data/demos";
            return go;
        }

        public const string ResourcesDir = Root + "/Resources";

        /// <summary>Bot prefabs for sessions created in other scenes (PlaytestBootstrap).</summary>
        static void SavePrefabsAsset(GameObject random, GameObject explorer, GameObject npc)
        {
            Directory.CreateDirectory(ResourcesDir);
            var path = $"{ResourcesDir}/{PlaytestPrefabs.ResourceName}.asset";
            var asset = AssetDatabase.LoadAssetAtPath<PlaytestPrefabs>(path);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<PlaytestPrefabs>();
                AssetDatabase.CreateAsset(asset, path);
            }
            asset.randomBot = random;
            asset.explorerBot = explorer;
            asset.npc = npc;
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
        }

        static GameObject SavePrefab(GameObject go, string name)
        {
            var path = $"{PrefabDir}/{name}.prefab";
            var prefab = PrefabUtility.SaveAsPrefabAsset(go, path);
            Object.DestroyImmediate(go);
            return prefab;
        }

        static void Plant(GameObject go, string id, PlantedBugKind kind, float radius)
        {
            var bug = go.AddComponent<PlantedBug>();
            bug.bugId = id;
            bug.kind = kind;
            bug.radius = radius;
        }

        internal static GameObject Child(GameObject parent, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent.transform, false);
            return go;
        }

        internal static GameObject Box(GameObject parent, string name, Vector3 position, Vector3 size)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent.transform, true);
            go.transform.position = position;
            go.transform.localScale = size;
            go.isStatic = true;
            return go;
        }

        /// <summary>The arena goes first (the training player opens scene 0); others are appended.</summary>
        internal static void AddToBuildSettings(string path, bool first = true)
        {
            var scenes = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            if (scenes.Exists(s => s.path == path)) return;
            if (first) scenes.Insert(0, new EditorBuildSettingsScene(path, true));
            else scenes.Add(new EditorBuildSettingsScene(path, true));
            EditorBuildSettings.scenes = scenes.ToArray();
        }
    }
}
