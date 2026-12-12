using System.Linq;
using NUnit.Framework;
using PlaytestAI.BugInjection;
using PlaytestAI.Editor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace PlaytestAI.Tests
{
    public class ArenaBuilderTests
    {
        GameObject _arena;

        [SetUp]
        public void SetUp()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            _arena = ArenaBuilder.BuildLevel();
        }

        [Test]
        public void PlantsOneBugOfEachKind()
        {
            var kinds = _arena.GetComponentsInChildren<PlantedBug>().Select(b => b.kind).OrderBy(k => k).ToArray();
            CollectionAssert.AreEqual(
                new[] { PlantedBugKind.StuckTrap, PlantedBugKind.ColliderHole, PlantedBugKind.InvisibleWall, PlantedBugKind.PhysicsSpike, PlantedBugKind.PerfHotspot },
                kinds);
        }

        [Test]
        public void ColliderHole_IsVisibleButHasNoCollider()
        {
            var patch = _arena.GetComponentsInChildren<Transform>().First(t => t.name == "HoleTile_Patch_NoCollider");
            Assert.IsNotNull(patch.GetComponent<MeshRenderer>());
            Assert.IsNull(patch.GetComponent<Collider>());
        }

        [Test]
        public void InvisibleWall_HasColliderButNoRenderer()
        {
            var wall = _arena.GetComponentsInChildren<Transform>().First(t => t.name == "InvisibleWall");
            Assert.IsNotNull(wall.GetComponent<Collider>());
            Assert.IsNull(wall.GetComponent<MeshRenderer>());
        }

        [Test]
        public void StuckTrap_IsDeeperThanJumpHeight()
        {
            var floor = _arena.GetComponentsInChildren<Transform>().First(t => t.name == "Pit_Floor");
            var pitFloorTop = floor.GetComponent<Renderer>().bounds.max.y;
            // BotMotor jump: v = 6 m/s -> h = v^2 / 2g ~ 1.83 m. The pit must be deeper.
            Assert.That(0f - pitFloorTop, Is.GreaterThan(2.5f));
        }

        [Test]
        public void Platforms_HaveNoGapUnderneath()
        {
            // Regression test: floating slabs let bots wedge under their edges (found by the
            // Phase 1 benchmark). A ray cast upward from just above the floor starts inside a
            // solid platform and hits nothing; under a floating slab it would hit the slab.
            Physics.SyncTransforms();
            var platforms = _arena.transform.Find("Platforms");
            foreach (Transform p in platforms)
            {
                var b = p.GetComponent<Collider>().bounds;
                for (var x = b.min.x + 0.3f; x < b.max.x; x += 0.5f)
                for (var z = b.min.z + 0.3f; z < b.max.z; z += 0.5f)
                {
                    if (!p.GetComponent<Collider>().Raycast(new Ray(new Vector3(x, 10f, z), Vector3.down), out _, 20f))
                        continue; // outside the (rotated) platform's footprint
                    var hitFromBelow = Physics.Raycast(new Vector3(x, 0.05f, z), Vector3.up, out var hit, 5f)
                                       && hit.collider.transform.IsChildOf(platforms);
                    Assert.IsFalse(hitFromBelow, $"{p.name} has a gap underneath at ({x:0.0}, {z:0.0})");
                }
            }
        }

        [Test]
        public void OuterWalls_AreOutOfJumpingReach()
        {
            // Regression test: the trained RL explorer jumped from the High_Platform (top 2.4 m)
            // onto the 3 m north wall and walked out of the level (out_of_bounds). The highest
            // the feet can get is the highest platform top plus a jump: v^2 / (2 g).
            Physics.SyncTransforms();
            var probe = new GameObject("Probe").AddComponent<PlaytestAI.Movement.BotMotor>();
            var jumpVelocity = probe.jumpVelocity;
            Object.DestroyImmediate(probe.gameObject);
            var jumpHeight = jumpVelocity * jumpVelocity / (2f * -Physics.gravity.y);
            var highestTop = _arena.transform.Find("Platforms").GetComponentsInChildren<Collider>()
                .Max(c => c.bounds.max.y);
            const float margin = 1f;  // the capsule needs to get its bottom over the edge
            foreach (Transform wall in _arena.transform.Find("Walls"))
            {
                var top = wall.GetComponent<Collider>().bounds.max.y;
                Assert.That(top, Is.GreaterThan(highestTop + jumpHeight + margin),
                    $"{wall.name} top {top:0.0} m is reachable from a {highestTop:0.0} m platform " +
                    $"(jump {jumpHeight:0.0} m)");
            }
        }

        [Test]
        public void BugMarkers_MatchDocumentedPositions()
        {
            var bugs = _arena.GetComponentsInChildren<PlantedBug>().ToDictionary(b => b.kind, b => b.transform.position);
            Assert.That(Vector3.Distance(bugs[PlantedBugKind.StuckTrap], ArenaBuilder.StuckTrap), Is.LessThan(0.01f));
            Assert.That(Vector3.Distance(bugs[PlantedBugKind.ColliderHole], ArenaBuilder.ColliderHole), Is.LessThan(0.01f));
            Assert.That(Vector3.Distance(bugs[PlantedBugKind.InvisibleWall], ArenaBuilder.InvisibleWall), Is.LessThan(0.01f));
            Assert.That(Vector3.Distance(bugs[PlantedBugKind.PhysicsSpike], ArenaBuilder.PhysicsSpike), Is.LessThan(0.1f));
            Assert.That(Vector3.Distance(bugs[PlantedBugKind.PerfHotspot], ArenaBuilder.PerfHotspot), Is.LessThan(0.01f));
        }
    }
}
