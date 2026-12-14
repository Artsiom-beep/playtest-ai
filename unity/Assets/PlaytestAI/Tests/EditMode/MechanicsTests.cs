using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PlaytestAI.BugInjection;
using PlaytestAI.Editor;
using PlaytestAI.Mechanics;
using PlaytestAI.Movement;
using PlaytestAI.Session;
using UnityEngine;

namespace PlaytestAI.Tests
{
    public class MechanicsTests
    {
        GameObject _actor;
        HashSet<GameObject> _before;

        [SetUp]
        public void SetUp()
        {
            _before = new HashSet<GameObject>(Object.FindObjectsByType<GameObject>(FindObjectsSortMode.None));
            _actor = new GameObject("Actor");
        }

        [TearDown]
        public void TearDown()
        {
            // Only what this test made.
            foreach (var go in Object.FindObjectsByType<GameObject>(FindObjectsSortMode.None))
                if (go != null && go.transform.parent == null && !_before.Contains(go)) Object.DestroyImmediate(go);
        }

        static Door NewDoor(bool resets)
        {
            var door = GameObject.CreatePrimitive(PrimitiveType.Cube).AddComponent<Door>();
            door.resetsAfterClose = resets;
            return door;
        }

        [Test]
        public void Door_OpensEveryTime()
        {
            var door = NewDoor(resets: true);
            for (var i = 0; i < 3; i++)
            {
                door.Open(_actor);
                Assert.IsTrue(door.IsRaised, $"open #{i + 1}");
                door.Close();
                Assert.IsFalse(door.IsRaised);
            }
        }

        [Test]
        public void BuggyDoor_OpensOnlyOnce()
        {
            // The planted broken_trigger bug: the 'open' flag is never cleared on close.
            var door = NewDoor(resets: false);
            door.Open(_actor);
            Assert.IsTrue(door.IsRaised);
            door.Close();
            door.Open(_actor);
            Assert.IsFalse(door.IsRaised, "the buggy door opened a second time");
        }

        [Test]
        public void LockedDoor_SpendsAKey_ExceptTheBuggyOne()
        {
            var good = NewDoor(true).gameObject.AddComponent<LockedDoor>();
            var buggy = NewDoor(true).gameObject.AddComponent<LockedDoor>();
            buggy.consumesKey = false;
            Inventory.Of(_actor).keys = 1;
            good.Interact(_actor);
            Assert.AreEqual(0, Inventory.Of(_actor).keys);
            Assert.IsTrue(good.GetComponent<Door>().IsRaised);
            good.Interact(_actor); // already open: nothing happens
            Inventory.Of(_actor).keys = 1;
            buggy.Interact(_actor);
            Assert.IsTrue(buggy.GetComponent<Door>().IsRaised);
            Assert.AreEqual(1, Inventory.Of(_actor).keys, "the buggy door took the key");
            // No key: stays shut.
            var shut = NewDoor(true).gameObject.AddComponent<LockedDoor>();
            Inventory.Of(_actor).keys = 0;
            shut.Interact(_actor);
            Assert.IsFalse(shut.GetComponent<Door>().IsRaised);
        }

        [Test]
        public void Dash_StopsAtWalls_ButNotAtGlassOutsideItsMask()
        {
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.transform.position = new Vector3(0f, 1f, 2f);
            wall.transform.localScale = new Vector3(4f, 3f, 0.2f);
            Physics.SyncTransforms();
            var mask = new GameObject("Bot").AddComponent<BotMotor>().dashBlockers;
            var blocked = BotMotor.DashDistance(Vector3.up, Vector3.forward, 0.36f, 5f, mask);
            Assert.That(blocked, Is.InRange(1.4f, 1.6f), "stops in front of a Default-layer wall");
            wall.layer = 1; // TransparentFX, like the lab's glass panes
            Physics.SyncTransforms();
            Assert.AreEqual(5f, BotMotor.DashDistance(Vector3.up, Vector3.forward, 0.36f, 5f, mask),
                "the planted bug: the dash's mask misses the glass layer");
        }

        [Test]
        public void MechanicsLab_HasItsMechanicsAndOneBugOfEachKind()
        {
            var root = MechanicsLabBuilder.BuildLevel();
            Assert.IsNotNull(root.GetComponent<PlaytestActions>());
            Assert.AreEqual(4, root.GetComponentsInChildren<Lever>().Length);
            Assert.AreEqual(4, root.GetComponentsInChildren<Door>().Length);
            Assert.AreEqual(2, root.GetComponentsInChildren<LockedDoor>().Length);
            Assert.AreEqual(3, root.GetComponentsInChildren<KeyPickup>().Length);
            Assert.AreEqual(1, root.GetComponentsInChildren<Door>().Count(d => !d.resetsAfterClose));
            Assert.AreEqual(1, root.GetComponentsInChildren<LockedDoor>().Count(d => !d.consumesKey));
            Assert.AreEqual(1, root.GetComponentsInChildren<Transform>().Count(t => t.gameObject.layer == 1), "one glass pane");
            CollectionAssert.AreEquivalent(
                new[] { PlantedBugKind.BrokenTrigger, PlantedBugKind.ItemNotConsumed, PlantedBugKind.WallClip },
                root.GetComponentsInChildren<PlantedBug>().Select(b => b.kind).ToArray());
            // A foreign-style scene: the session comes from PlaytestBootstrap.
            Assert.IsNull(Object.FindFirstObjectByType<PlaytestSession>());
        }
    }
}
