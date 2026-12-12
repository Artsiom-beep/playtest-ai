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
                new[] { PlantedBugKind.StuckCorner, PlantedBugKind.ColliderHole, PlantedBugKind.InvisibleWall, PlantedBugKind.PhysicsSpike },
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
        public void BugMarkers_MatchDocumentedPositions()
        {
            var bugs = _arena.GetComponentsInChildren<PlantedBug>().ToDictionary(b => b.kind, b => b.transform.position);
            Assert.That(Vector3.Distance(bugs[PlantedBugKind.StuckCorner], ArenaBuilder.StuckCorner), Is.LessThan(0.01f));
            Assert.That(Vector3.Distance(bugs[PlantedBugKind.ColliderHole], ArenaBuilder.ColliderHole), Is.LessThan(0.01f));
            Assert.That(Vector3.Distance(bugs[PlantedBugKind.InvisibleWall], ArenaBuilder.InvisibleWall), Is.LessThan(0.01f));
            Assert.That(Vector3.Distance(bugs[PlantedBugKind.PhysicsSpike], ArenaBuilder.PhysicsSpike), Is.LessThan(0.1f));
        }
    }
}
