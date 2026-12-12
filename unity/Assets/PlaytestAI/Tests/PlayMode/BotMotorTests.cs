using System.Collections;
using NUnit.Framework;
using PlaytestAI.Movement;
using UnityEngine;
using UnityEngine.TestTools;

namespace PlaytestAI.Tests
{
    /// <summary>Physics tests of the shared bot motor in small scenes built in code.</summary>
    public class BotMotorTests
    {
        GameObject _root;

        [TearDown]
        public void TearDown()
        {
            if (_root != null) Object.Destroy(_root);
        }

        // Same construction as ArenaBuilder.Box (scaled cube).
        void Box(string name, Vector3 center, Vector3 size)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(_root.transform);
            go.transform.position = center;
            go.transform.localScale = size;
        }

        // Same as ArenaBuilder.CreateBotBase: capsule h 2 / r 0.4, 70 kg.
        BotMotor Bot(Vector3 position)
        {
            var go = new GameObject("Bot");
            go.transform.SetParent(_root.transform);
            go.transform.position = position;
            var capsule = go.AddComponent<CapsuleCollider>();
            capsule.height = 2f;
            capsule.radius = 0.4f;
            go.AddComponent<Rigidbody>().mass = 70f;
            var motor = go.AddComponent<BotMotor>();
            motor.botId = "corner_test";
            return motor;
        }

        /// <summary>
        /// Regression for the out-of-bounds bug the trained RL explorer found: 16 explorers
        /// crowded into the NE corner, stood on each other's heads (the ground check counted
        /// another bot as ground), jumped from there onto the 3 m outer wall and left the level.
        /// </summary>
        [UnityTest, Timeout(60000)]
        public IEnumerator AnotherBotIsNotGround()
        {
            _root = new GameObject("StackTest");
            Box("Floor", new Vector3(0f, -0.5f, 0f), new Vector3(20f, 1f, 20f));
            Bot(new Vector3(0f, 1.05f, 0f));                   // standing still
            var top = Bot(new Vector3(0f, 3.1f, 0f));          // on its head, holding jump
            var maxY = 0f;
            for (var step = 0; step < 150; step++)  // 3 s
            {
                top.SetInput(Vector2.zero, true);
                yield return new WaitForFixedUpdate();
                if (step > 5) maxY = Mathf.Max(maxY, top.transform.position.y);
            }
            // Jumping off a head would reach ~3.1 + 1.8 = 4.9 m.
            Assert.That(maxY, Is.LessThan(3.3f), "bot jumped off another bot's head");
        }
    }
}