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
            List<Vector3> Near(params Vector3[] places) => SpawnFinder.WalkableNear(PlayArea.Resolve(), true, places, 12f);
            var far = Near(new Vector3(10f, 0f, 205f));
            Assert.That(far.Count, Is.GreaterThan(50));
            Assert.IsTrue(far.All(p => p.z > 190f));
            Assert.IsEmpty(Near(new Vector3(0f, 0f, 500f)));
            // The same kind of object on both: neither is left out.
            var both = Near(new Vector3(0f, 0f, 0f), new Vector3(10f, 0f, 205f));
            Assert.IsTrue(both.Any(p => p.z < 25f) && both.Any(p => p.z > 190f));
        }

        [Test]
        public void SpawnFinder_StartsWhereTheGamesPlayerIs()
        {
            // Scenery far larger than the level: a stranger's game had a sea bed around its island.
            Box("SeaBed", new Vector3(0f, -10.5f, 0f), new Vector3(200f, 1f, 200f));
            for (var i = 0; i < 9; i++) Box("Island_" + i, new Vector3(10f * (i % 3), -0.5f, 10f * (i / 3)), new Vector3(10f, 1f, 10f));
            var hero = new GameObject("Hero", typeof(CharacterController)); // not tagged
            hero.transform.position = new Vector3(5f, 1f, 5f);
            Physics.SyncTransforms();
            Assert.AreEqual(hero, GamePlayer.Find());
            Assert.IsTrue(SpawnFinder.Walkable(PlayArea.Resolve()).All(p => p.y < 0f), "no player known: the largest floor");
            var spawns = SpawnFinder.Walkable(PlayArea.Resolve(hero));
            Assert.That(spawns.Count, Is.GreaterThan(100));
            Assert.IsTrue(spawns.All(p => p.y > 0f));
            // Around something at the island's edge: the island, not the sea bed below it.
            Assert.IsTrue(SpawnFinder.WalkableNear(PlayArea.Resolve(), true, new[] { new Vector3(24f, 1f, 10f) }, 12f).All(p => p.y > 0f));
        }

        [Test]
        public void SpawnFinder_AroundAnObject_IsItsOwnFloor()
        {
            // A yard of 100 m2 between wide wall tops: the yard is meant, not the larger roof.
            Box("Yard", new Vector3(0f, -0.5f, 0f), new Vector3(10f, 1f, 10f));
            Box("Roof", new Vector3(25f, 5f, 0f), new Vector3(40f, 10f, 40f));
            // A gate in the wall of a small locked room: the outside is meant.
            Ground(4, 4, new Vector2(-20f, 100f));
            Box("N", new Vector3(5f, 1.5f, 130f), new Vector3(10f, 3f, 0.3f));
            Box("E", new Vector3(10f, 1.5f, 125f), new Vector3(0.3f, 3f, 10f));
            Box("W", new Vector3(0f, 1.5f, 125f), new Vector3(0.3f, 3f, 10f));
            Box("Gate", new Vector3(5f, 1.5f, 120f), new Vector3(10f, 3f, 0.3f));
            Physics.SyncTransforms();
            List<Vector3> Near(Vector3 p) => SpawnFinder.WalkableNear(PlayArea.Resolve(), true, new[] { p }, 12f);
            var yard = Near(new Vector3(0f, 1f, 0f));
            Assert.That(yard.Count, Is.GreaterThan(15));
            Assert.IsTrue(yard.All(p => p.y < 2f));
            var gate = Near(new Vector3(5f, 1.5f, 120f));
            Assert.That(gate.Count, Is.GreaterThan(30));
            Assert.IsFalse(gate.Any(p => p.x > 0f && p.x < 10f && p.z > 120f && p.z < 130f), "locked in");
        }

        [Test]
        public void SpawnFinder_OnlyFloorThePlayersLayerStandsOn()
        {
            Ground(4, 4, new Vector2(-20f, -20f));
            var ghost = Box("CameraBlocker", new Vector3(0f, 5f, 0f), new Vector3(60f, 1f, 60f));
            ghost.layer = 4;
            var hero = new GameObject("Hero") { tag = "Player", layer = 5 };
            Physics.SyncTransforms();
            Physics.IgnoreLayerCollision(4, 5, true);
            try
            {
                var area = PlayArea.Resolve(GamePlayer.Find());
                Assert.AreEqual(20f, area.Max.x, 1e-3, "nothing a bot can touch is no part of the level");
                var spawns = SpawnFinder.Walkable(area);
                Assert.That(spawns.Count, Is.GreaterThan(300));
                Assert.IsTrue(spawns.All(p => Mathf.Abs(p.y - 1f) < 0.05f));
            }
            finally
            {
                Physics.IgnoreLayerCollision(4, 5, false);
            }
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
        public void BoxFit_OnlyBoxesFillTheirBox()
        {
            bool Fills(PrimitiveType type, Vector3 angles, Vector3 size)
            {
                var go = GameObject.CreatePrimitive(type);
                go.transform.localScale = size;
                go.transform.eulerAngles = angles;
                return new BoxFit().Fills(go.GetComponent<Renderer>());
            }
            Assert.IsTrue(Fills(PrimitiveType.Cube, Vector3.zero, new Vector3(6f, 3f, 0.3f)), "wall");
            Assert.IsTrue(Fills(PrimitiveType.Cube, new Vector3(0f, 90f, 0f), new Vector3(6f, 3f, 0.3f)), "turned wall");
            Assert.IsTrue(Fills(PrimitiveType.Plane, Vector3.zero, Vector3.one), "plane: has no sides");
            Assert.IsFalse(Fills(PrimitiveType.Cylinder, Vector3.zero, new Vector3(9f, 0.2f, 9f)), "round floor");
            Assert.IsFalse(Fills(PrimitiveType.Sphere, Vector3.zero, Vector3.one * 4f), "rock");
            Assert.IsFalse(Fills(PrimitiveType.Cube, new Vector3(0f, 45f, 0f), new Vector3(6f, 3f, 0.3f)), "diagonal wall");

            // A door frame: two posts and a beam in one mesh, a hole in the middle.
            var cube = Box("Cube", Vector3.zero, Vector3.one).GetComponent<MeshFilter>().sharedMesh;
            CombineInstance Part(Vector3 at, Vector3 size) =>
                new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(at, Quaternion.identity, size) };
            var frame = new Mesh();
            frame.CombineMeshes(new[]
            {
                Part(new Vector3(-1.2f, 1.5f, 0f), new Vector3(0.3f, 3f, 0.3f)),
                Part(new Vector3(1.2f, 1.5f, 0f), new Vector3(0.3f, 3f, 0.3f)),
                Part(new Vector3(0f, 2.85f, 0f), new Vector3(2.7f, 0.3f, 0.3f)),
            });
            var door = new GameObject("Frame", typeof(MeshFilter), typeof(MeshRenderer));
            door.GetComponent<MeshFilter>().sharedMesh = frame;
            Assert.IsFalse(new BoxFit().Fills(door.GetComponent<Renderer>()), "door frame");
        }

        [Test]
        public void ColliderWithoutMesh_IsReported()
        {
            Assert.IsEmpty(SceneCheck.EmptyReferences(new List<ITelemetrySource>()));
            Box("Wall", Vector3.zero, Vector3.one).AddComponent<MeshCollider>(); // takes the filter's mesh
            for (var i = 0; i < 2; i++) new GameObject("Bush").AddComponent<MeshCollider>();
            new GameObject("Off").AddComponent<MeshCollider>().enabled = false;
            var hint = SceneCheck.EmptyReferences(new List<ITelemetrySource>()).Single();
            Assert.AreEqual("MeshCollider without a mesh, so without collision: Bush (2 of 3)", hint);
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
