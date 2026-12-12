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
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PlaytestAI.Editor
{
    /// <summary>
    /// Builds the test level from code so it is reproducible and reviewable in git.
    /// The level is a 40x40 m platformer arena with four bugs planted on purpose
    /// (positions are the ground truth for evaluation):
    ///   stuck_corner   (15, 0, 15)   acute wedge between two walls
    ///   collider_hole  (-15, 0, 5)   floor patch that renders but has no collider
    ///   invisible_wall (0, 0, -12)   collider without renderer
    ///   physics_spike  (8, 0, -6)    jump pad with a 10x force typo
    ///
    /// Menu: PlaytestAI > Build Test Arena. CLI: -executeMethod PlaytestAI.Editor.ArenaBuilder.Build
    /// </summary>
    public static class ArenaBuilder
    {
        public const string Root = "Assets/PlaytestAI";
        public const string ScenePath = Root + "/Scenes/TestArena.unity";
        public const string PrefabDir = Root + "/Prefabs";
        public const float Half = 20f;
        const float Tile = 10f;

        public static readonly Vector3 StuckCorner = new Vector3(15f, 0f, 15f);
        public static readonly Vector3 ColliderHole = new Vector3(-15f, 0f, 5f);
        public static readonly Vector3 InvisibleWall = new Vector3(0f, 0f, -12f);
        public static readonly Vector3 PhysicsSpike = new Vector3(8f, 0f, -6f);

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
            SavePrefab(CreateNpc(), "NpcCompanion");

            var sessionGo = new GameObject("PlaytestSession");
            var recorder = sessionGo.AddComponent<TelemetryRecorder>();
            recorder.tickHz = 10f;
            var session = sessionGo.AddComponent<PlaytestSession>();
            session.randomBotPrefab = random;
            session.explorerBotPrefab = explorer;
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

            // Floor: 4x4 tiles of 10 m, top surface at y = 0. The tile containing the hole is split.
            var floor = Child(arena, "Floor");
            for (var ix = 0; ix < 4; ix++)
            for (var iz = 0; iz < 4; iz++)
            {
                var center = new Vector3(-Half + Tile * (ix + 0.5f), -0.5f, -Half + Tile * (iz + 0.5f));
                if (Mathf.Approximately(center.x, ColliderHole.x) && Mathf.Approximately(center.z, ColliderHole.z))
                    BuildTileWithHole(floor, center, holeSize: 3f);
                else
                    Box(floor, $"Tile_{ix}_{iz}", center, new Vector3(Tile, 1f, Tile));
            }

            // Outer walls.
            var walls = Child(arena, "Walls");
            Box(walls, "Wall_N", new Vector3(0f, 1.5f, Half + 0.5f), new Vector3(2 * Half + 2f, 3f, 1f));
            Box(walls, "Wall_S", new Vector3(0f, 1.5f, -Half - 0.5f), new Vector3(2 * Half + 2f, 3f, 1f));
            Box(walls, "Wall_E", new Vector3(Half + 0.5f, 1.5f, 0f), new Vector3(1f, 3f, 2 * Half));
            Box(walls, "Wall_W", new Vector3(-Half - 0.5f, 1.5f, 0f), new Vector3(1f, 3f, 2 * Half));

            // Platforming: steps up to a high platform, plus a ramp.
            var platforms = Child(arena, "Platforms");
            Box(platforms, "Step_1", new Vector3(-8f, 0.4f, 12f), new Vector3(4f, 0.8f, 4f));
            Box(platforms, "Step_2", new Vector3(-3f, 1.2f, 14f), new Vector3(4f, 0.8f, 4f));
            Box(platforms, "High_Platform", new Vector3(3f, 2.0f, 14f), new Vector3(6f, 0.8f, 6f));
            var ramp = Box(platforms, "Ramp", new Vector3(12f, 0.9f, 0f), new Vector3(3f, 0.4f, 8f));
            ramp.transform.rotation = Quaternion.Euler(-15f, 0f, 0f);

            // --- Planted bugs ---
            var bugs = Child(arena, "PlantedBugs");

            // 1. Stuck corner: two walls meeting at a sharp angle, opening toward the arena centre.
            var wedge = Child(bugs, "StuckCorner");
            wedge.transform.position = StuckCorner;
            var a = Box(wedge, "WedgeA", StuckCorner + new Vector3(-1.5f, 1f, 0.3f), new Vector3(4f, 2f, 0.3f));
            a.transform.rotation = Quaternion.Euler(0f, 12f, 0f);
            var b = Box(wedge, "WedgeB", StuckCorner + new Vector3(0.3f, 1f, -1.5f), new Vector3(0.3f, 2f, 4f));
            b.transform.rotation = Quaternion.Euler(0f, -12f, 0f);
            Plant(wedge, "stuck_corner_1", PlantedBugKind.StuckCorner, 2.5f);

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

        static GameObject CreateBotBase(string name)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            go.name = name;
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

        static void ConfigureAgent(GameObject go, string behaviorName, int observationSize)
        {
            var bp = go.GetComponent<BehaviorParameters>();
            if (bp == null) bp = go.AddComponent<BehaviorParameters>();
            bp.BehaviorName = behaviorName;
            bp.BrainParameters.VectorObservationSize = observationSize;
            bp.BrainParameters.ActionSpec = new ActionSpec(2, new[] { 2 });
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
            ConfigureAgent(go, ExplorerAgent.BehaviorName, ExplorerAgent.ObservationSize);
            go.AddComponent<ExplorerAgent>();
            return go;
        }

        static GameObject CreateNpc()
        {
            var go = CreateBotBase("NpcCompanion");
            ConfigureAgent(go, NpcAgent.BehaviorName, NpcAgent.ObservationSize);
            go.AddComponent<NpcAgent>();
            // Tick "Record" in the inspector to save demonstrations for BC/GAIL (docs/npc-learning.md).
            // Relative directory is resolved from the Unity project folder -> <repo>/data/demos.
            var rec = go.AddComponent<DemonstrationRecorder>();
            rec.Record = false;
            rec.DemonstrationName = "NpcCompanion";
            rec.DemonstrationDirectory = "../data/demos";
            return go;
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

        static GameObject Child(GameObject parent, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent.transform, false);
            return go;
        }

        static GameObject Box(GameObject parent, string name, Vector3 position, Vector3 size)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent.transform, true);
            go.transform.position = position;
            go.transform.localScale = size;
            go.isStatic = true;
            return go;
        }

        static void AddToBuildSettings(string path)
        {
            var scenes = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            if (scenes.Exists(s => s.path == path)) return;
            scenes.Insert(0, new EditorBuildSettingsScene(path, true));
            EditorBuildSettings.scenes = scenes.ToArray();
        }
    }
}
