using NUnit.Framework;
using PlaytestAI.Npc;
using UnityEngine;

namespace PlaytestAI.Tests
{
    public class NpcAgentTests
    {
        // ML-Agents sends clamp(policy output, -3, 3) / 3 to the agent, but behavioral cloning
        // fits the raw output to the teacher's actions. npc_v1-v4 copied the teacher's unit
        // vectors perfectly and still walked at a third of its speed.

        [Test]
        public void MoveInput_TrainerActionIsScaledBackToThePolicyOutput()
        {
            // Policy output (0.6, 0.8) arrives from the trainer as (0.2, 0.2667).
            var m = NpcAgent.MoveInput(0.6f / 3f, 0.8f / 3f);
            Assert.That(m.x, Is.EqualTo(0.6f).Within(1e-4f));
            Assert.That(m.y, Is.EqualTo(0.8f).Within(1e-4f));
        }

        [Test]
        public void MoveInput_TeacherUnitVectorKeepsItsDirectionAndLength()
        {
            // The scripted teacher writes unit vectors straight into the action buffer.
            var m = NpcAgent.MoveInput(0.6f, 0.8f);
            Assert.That(m.magnitude, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(Vector2.Angle(m, new Vector2(0.6f, 0.8f)), Is.LessThan(0.1f));
        }

        [Test]
        public void MoveInput_StopStaysStop()
        {
            Assert.That(NpcAgent.MoveInput(0f, 0f), Is.EqualTo(Vector2.zero));
        }

        [Test]
        public void DartMove_NoNoiseNeverOverridesTheTeacher()
        {
            var rng = new System.Random(1);
            for (var i = 0; i < 1000; i++)
                Assert.That(NpcAgent.DartMove(0f, rng), Is.Null);
        }

        [Test]
        public void DartMove_OverridesTheGivenShareOfDecisionsWithUnitVectors()
        {
            var rng = new System.Random(1);
            var overridden = 0;
            for (var i = 0; i < 10000; i++)
            {
                var m = NpcAgent.DartMove(0.3f, rng);
                if (m == null) continue;
                overridden++;
                Assert.That(m.Value.magnitude, Is.EqualTo(1f).Within(1e-4f));
            }
            Assert.That(overridden / 10000f, Is.EqualTo(0.3f).Within(0.02f));
        }
    }
}
