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
