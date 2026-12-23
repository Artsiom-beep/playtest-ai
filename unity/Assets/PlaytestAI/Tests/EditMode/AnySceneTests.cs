using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PlaytestAI.BugInjection;
using PlaytestAI.Editor;
using PlaytestAI.Session;
using PlaytestAI.Telemetry;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace PlaytestAI.Tests
{
    /// <summary>
    /// Playtests in scenes that know nothing about PlaytestAI: no session object, no spawn
    /// points, no play area, no planted bugs. Everything has to come from the geometry.
    /// </summary>
    public class AnySceneTests
    {
        [SetUp]
        public void SetUp() => EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        static GameObject Box(string name, Vector3 center, Vector3 size)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.position = center;
            go.transform.localScale = size;
            return go;
        }

        /// <summary>Floor of 10 m tiles named like a foreign game would ("Ground_..."), top at y = 0.</summary>
        static void Ground(int tilesX, int tilesZ, Vector2 origin)
        {
            for (var ix = 0; ix < tilesX; ix++)
            for (var iz = 0; iz < tilesZ; iz++)
                Box($"Ground_{ix}_{iz}", new Vector3(origin.x + 10f * ix + 5f, -0.5f, origin.y + 10f * iz + 5f),
                    new Vector3(10f, 1f, 10f));
            Physics.SyncTransforms();
        }

        [Test]
        public void PlayArea_ComponentWins()
        {
            Ground(2, 2, new Vector2(-10f, -10f));
            var a = new GameObject("Area").AddComponent<PlayArea>();
            a.min = new Vector2(-3f, -4f);
            a.max = new Vector2(5f, 6f);
            a.killY = -7f;
            var area = PlayArea.Resolve();
            Assert.AreEqual(new Vector2(-3f, -4f), area.Min);
            Assert.AreEqual(new Vector2(5f, 6f), area.Max);
            Assert.AreEqual(-7f, area.KillY);
            Assert.IsTrue(area.Explicit);
        }

        [Test]
        public void PlayArea_FromGeometry_WhenTheSceneHasNone()
        {
            Box("Floor", new Vector3(5f, -0.5f, 0f), new Vector3(20f, 1f, 10f));
            Box("Pillar", new Vector3(14f, 2f, 4f), new Vector3(1f, 4f, 1f));
            Physics.SyncTransforms();
            var area = PlayArea.Resolve();
            Assert.IsFalse(area.Explicit);
            Assert.AreEqual(-5f, area.Min.x, 1e-3);
            Assert.AreEqual(-5f, area.Min.y, 1e-3);
            Assert.AreEqual(15f, area.Max.x, 1e-3);
            Assert.AreEqual(5f, area.Max.y, 1e-3);
            Assert.AreEqual(-11f, area.KillY, 1e-3, "10 m under the lowest geometry (floor bottom -1)");
            Assert.AreEqual(4f, area.TopY, 1e-3);
        }

        [Test]
        public void SpawnFinder_UsesTheLargestWalkableRegion()
        {
            Ground(2, 2, new Vector2(-10f, -10f));
            // A tall wall splits the floor 17 m | 2 m; its 1 m top is walkable but no place to start.
            Box("Wall", new Vector3(7.5f, 2f, 0f), new Vector3(1f, 4f, 20f));
            Physics.SyncTransforms();
            var points = SpawnFinder.Walkable(PlayArea.Resolve());
            Assert.That(points.Count, Is.GreaterThan(30));
            foreach (var p in points)
            {
                Assert.AreEqual(1f, p.y, 0.05f, $"{p} is not 1 m above the floor (capsule centre)");
                Assert.Less(p.x, 7f, $"{p} is on the wall or in the small region behind it");
            }
        }

        [Test]
        public void SpawnFinder_FindsTheOtherIsland()
        {
            // Two "planets": bots start on the larger one, but the agent may ask for the other.
            Ground(4, 4, new Vector2(-20f, -20f));
            for (var i = 0; i < 6; i++) Box("Far_" + i, new Vector3(10f * (i % 3), -0.5f, 200f + 10f * (i / 3)), new Vector3(10f, 1f, 10f));
            Physics.SyncTransforms();
            var others = new List<List<Vector3>>();
            Assert.IsTrue(SpawnFinder.Walkable(PlayArea.Resolve(), others: others).All(p => p.z < 25f));
            Assert.AreEqual(1, others.Count, "the agent is told about the other part");
            Assert.IsTrue(others[0].All(p => p.z > 190f));
            var far = SpawnFinder.Walkable(PlayArea.Resolve(), true, p => p.z > 195f);
            Assert.That(far.Count, Is.GreaterThan(50));
            Assert.IsTrue(far.All(p => p.z > 190f));
            Assert.IsEmpty(SpawnFinder.Walkable(PlayArea.Resolve(), true, p => p.z > 500f));
        }

        [Test]
        public void SpawnFinder_TheTopOfAWallIsNotAPartOfTheLevel()
        {
            Ground(6, 6, new Vector2(-30f, -30f));
            Box("LongWall", new Vector3(0f, 3f, 31.5f), new Vector3(130f, 6f, 3f));
            Box("Causeway", new Vector3(63.5f, 3f, 0f), new Vector3(3f, 6f, 60f));
            Physics.SyncTransforms();
            var others = new List<List<Vector3>>();
            SpawnFinder.Walkable(PlayArea.Resolve(), false, others: others);
            Assert.IsEmpty(others);
        }

        [Test]
        public void Jitter_NeverEndsInsideSomething()
        {
            Ground(1, 1, new Vector2(-5f, -5f));
            Box("Torch", new Vector3(0.8f, 0.7f, 0f), new Vector3(0.4f, 1.4f, 0.4f));
            Physics.SyncTransforms();
            var spawn = new Vector3(0f, 1f, 0f);
            Assert.AreEqual(spawn, SpawnFinder.Jitter(spawn, new Vector3(0.8f, 0f, 0f)));
            Assert.AreEqual(new Vector3(-0.8f, 1f, 0f), SpawnFinder.Jitter(spawn, new Vector3(-0.8f, 0f, 0f)));
        }

        [Test]
        public void Goals_StayInThePartUnderTest()
        {
            Box("Mushroom", new Vector3(0f, 0f, 200f), Vector3.one);
            var here = Box("Mushroom", new Vector3(3f, 0f, 3f), Vector3.one);
            var goal = new Bots.PlaytestGoal { name = "bounce" };
            goal.steps.Add(new Bots.GoalStep { go_to = "Mushroom" });
            for (var seed = 0; seed < 8; seed++)
            {
                var plan = new Bots.GoalPlan(new[] { goal }, new System.Random(seed), here,
                    new Dictionary<Transform, int>(), p => p.z < 50f);
                Assert.IsTrue(plan.Begin());
                Assert.AreEqual(here.transform, plan.Target);
                plan.Dispose();
            }
        }

        [Test]
        public void LeaningObjects_AreMarked()
        {
            var box = Box("Rail", Vector3.zero, Vector3.one).GetComponent<Renderer>();
            foreach (var (angles, tilted) in new[] { (Vector3.zero, false), (new Vector3(0f, 30f, 0f), false),
                         (new Vector3(-90f, 0f, 0f), false), (new Vector3(14f, 0f, 0f), true) })
            {
                box.transform.eulerAngles = angles;
                Assert.AreEqual(tilted, TelemetryRecorder.IsTilted(box), angles.ToString());
            }
        }

        [Test]
        public void SpawnFinder_NeverStartsInAClosedRoom()
        {
            Ground(3, 3, new Vector2(-15f, -15f));
            // A closed room x 3..11, z 3..11 with walls thin enough to fit between grid points.
            Box("N", new Vector3(7f, 1.5f, 11f), new Vector3(8.3f, 3f, 0.3f));
            Box("S", new Vector3(7f, 1.5f, 3f), new Vector3(8.3f, 3f, 0.3f));
            Box("E", new Vector3(11f, 1.5f, 7f), new Vector3(0.3f, 3f, 8.3f));
            Box("W", new Vector3(3f, 1.5f, 7f), new Vector3(0.3f, 3f, 8.3f));
            Physics.SyncTransforms();
            bool InRoom(Vector3 p) => p.x > 3f && p.x < 11f && p.z > 3f && p.z < 11f;
            var spawns = SpawnFinder.Walkable(PlayArea.Resolve());
            Assert.That(spawns.Count, Is.GreaterThan(50));
            Assert.IsFalse(spawns.Any(InRoom));
            // Still a place to head for: its door may open.
            Assert.IsTrue(SpawnFinder.Walkable(PlayArea.Resolve(), forSpawns: false).Any(InRoom));
        }

        [Test]
        public void DataDir_OfAForeignProjectIsInsideIt()
        {
            var here = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, ".."));
            Assert.IsTrue(PlaytestPaths.InPlaytestRepo(here));
            StringAssert.EndsWith("data", PlaytestPaths.DataDirOf(here));
            var other = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SomeGame");
            Assert.AreEqual(System.IO.Path.Combine(other, "PlaytestData"), PlaytestPaths.DataDirOf(other));
        }

        [Test]
        public void Bridge_RefusesRunsTheClientWouldNotFind()
        {
            string Problem(string scene, string dir, bool arena) => PlaytestAI.Editor.Bridge.PlaytestBridgeServer
                .RequestProblem(new PlaytestRequest { scene = scene, data_dir = dir }, new[] { "Assets/Game/Level1.unity" }, "C:/game/PlaytestData", arena);
            Assert.IsNull(Problem("Level1", "", false));
            Assert.IsNull(Problem("Level1", "C:\\Game\\PlaytestData\\", false));
            StringAssert.Contains("PLAYTEST_DATA_DIR", Problem("Level1", "C:/repo/data", false));
            StringAssert.Contains("unknown scene", Problem("Level2", "", false));
            // No scene = the test arena, which only this repository has (never build it in a game).
            Assert.IsNull(Problem("", "", true));
            StringAssert.Contains("scene is required", Problem("", "", false));
        }

        [Test]
        public void SpawnFinder_KeepsAwayFromPlantedBugs()
        {
            Ground(2, 2, new Vector2(-10f, -10f));
            var bug = new GameObject("Bug").AddComponent<PlantedBug>();
            bug.radius = 3f;
            var points = SpawnFinder.Walkable(PlayArea.Resolve());
            Assert.That(points.Count, Is.GreaterThan(30));
            Assert.IsFalse(points.Any(p => new Vector2(p.x, p.z).magnitude < 3.5f), "spawn inside a planted bug");
            // Walk targets must not leak the ground truth: bots have to walk into bugs too.
            var targets = SpawnFinder.Walkable(PlayArea.Resolve(), forSpawns: false);
            Assert.IsTrue(targets.Any(p => new Vector2(p.x, p.z).magnitude < 3.5f), "walk targets avoid the bug");
        }

        [Test]
        public void BugInjector_PlantsEveryGameplayKindInAForeignScene()
        {
            Ground(4, 4, new Vector2(-20f, -20f));
            var parent = new GameObject("Injected").transform;
            var area = PlayArea.Resolve();
            var bugs = BugInjector.InjectRandom(new System.Random(3), 1, area, new List<Vector3>(), parent);
            Physics.SyncTransforms();

            CollectionAssert.AreEquivalent(
                new[] { PlantedBugKind.ColliderHole, PlantedBugKind.InvisibleWall, PlantedBugKind.PhysicsSpike, PlantedBugKind.PerfHotspot },
                bugs.Select(b => b.kind).ToArray());
            for (var i = 0; i < bugs.Count; i++)
            for (var j = i + 1; j < bugs.Count; j++)
                Assert.GreaterOrEqual(Vector3.Distance(bugs[i].transform.position, bugs[j].transform.position), 6f);

            var hole = bugs.Single(b => b.kind == PlantedBugKind.ColliderHole).transform.position;
            Assert.IsFalse(Physics.Raycast(hole + Vector3.up * 3f, Vector3.down, 10f), "the collider hole still has a collider");
            Assert.IsTrue(Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None)
                .Any(r => r.enabled && r.bounds.Contains(hole + Vector3.down * 0.5f)), "the collider hole must still be drawn");

            var wall = bugs.Single(b => b.kind == PlantedBugKind.InvisibleWall).transform.position;
            var hits = Physics.OverlapSphere(wall + Vector3.up, 0.5f);
            Assert.IsTrue(hits.Any(h => h.GetComponent<Renderer>() == null), "no invisible collider at the wall marker");
        }

        [Test]
        public void VisualBugs_NeedNoTileNames()
        {
            Ground(4, 4, new Vector2(-20f, -20f));
            var bugs = VisualBugFactory.SpawnRandom(new System.Random(5), 2, new GameObject("Visual").transform);
            CollectionAssert.IsSubsetOf(
                new[] { PlantedBugKind.MissingMaterial, PlantedBugKind.RenderHole, PlantedBugKind.StretchedTexture },
                bugs.Select(b => b.kind).Distinct().ToArray());
        }

        [Test]
        public void VisualBugs_FitOnFewLargeFloors()
        {
            Box("West", new Vector3(-14f, -0.5f, 0f), new Vector3(20f, 1f, 36f));
            Box("East", new Vector3(14f, -0.5f, 0f), new Vector3(20f, 1f, 36f));
            var rock = Box("Rock", new Vector3(8f, 0.5f, -4f), Vector3.one).GetComponent<Renderer>();
            rock.sharedMaterial = null; // the game's own bug: unlabelled, so kept out of training
            Physics.SyncTransforms();
            var bugs = VisualBugFactory.SpawnRandom(new System.Random(5), 2, new GameObject("Visual").transform);
            Assert.AreEqual(2, bugs.Count(b => b.kind == PlantedBugKind.MissingMaterial));
            Assert.IsFalse(rock.enabled);
        }

        [Test]
        public void Bootstrap_CreatesASessionWithThePrefabs()
        {
            var prefabs = ScriptableObject.CreateInstance<PlaytestPrefabs>();
            prefabs.randomBot = new GameObject("RandomBotStub");
            var session = PlaytestBootstrap.Create(prefabs);
            Assert.IsNotNull(session.GetComponent<TelemetryRecorder>());
            Assert.AreSame(prefabs.randomBot, session.randomBotPrefab);
            Assert.IsEmpty(session.spawnPoints ?? new Transform[0], "spawns come from the geometry");
        }

        [Test]
        public void Courtyard_IsAForeignScene()
        {
            CourtyardBuilder.BuildLevel();
            Physics.SyncTransforms();
            Assert.IsNull(Object.FindFirstObjectByType<PlaytestSession>());
            Assert.IsNull(Object.FindFirstObjectByType<PlayArea>());
            Assert.IsEmpty(Object.FindObjectsByType<PlantedBug>(FindObjectsSortMode.None));
            var area = PlayArea.Resolve();
            Assert.That(area.Max.x - area.Min.x, Is.GreaterThan(30f));
            Assert.That(SpawnFinder.Walkable(area).Count, Is.GreaterThan(64));
        }

        [Test]
        public void Bridge_ResolvesScenesByNameOrPathOnly()
        {
            var scenes = new[] { "Assets/PlaytestAI/Scenes/Courtyard.unity", "Assets/Game/Level1.unity", "Assets/Old/Level1.unity" };
            Assert.AreEqual(ArenaBuilder.ScenePath, PlaytestAI.Editor.Bridge.PlaytestBridgeServer.ResolveScene("", scenes));
            Assert.AreEqual(scenes[0], PlaytestAI.Editor.Bridge.PlaytestBridgeServer.ResolveScene("Courtyard", scenes));
            Assert.AreEqual(scenes[1], PlaytestAI.Editor.Bridge.PlaytestBridgeServer.ResolveScene("Assets/Game/Level1.unity", scenes));
            Assert.IsNull(PlaytestAI.Editor.Bridge.PlaytestBridgeServer.ResolveScene("Level1", scenes), "ambiguous name");
            Assert.IsNull(PlaytestAI.Editor.Bridge.PlaytestBridgeServer.ResolveScene("../../secret.unity", scenes));
        }

        [Test]
        public void Arena_KeepsItsExplicitPlayArea()
        {
            ArenaBuilder.BuildLevel();
            var area = PlayArea.Resolve();
            Assert.IsTrue(area.Explicit);
            Assert.AreEqual(new Vector2(-20f, -20f), area.Min);
            Assert.AreEqual(new Vector2(20f, 20f), area.Max);
            Assert.AreEqual(-10f, area.KillY);
        }
    }
}
