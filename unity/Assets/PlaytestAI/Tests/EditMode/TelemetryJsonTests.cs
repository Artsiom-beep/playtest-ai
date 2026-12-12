using System.Globalization;
using System.Threading;
using NUnit.Framework;
using PlaytestAI.BugInjection;
using PlaytestAI.Telemetry;
using UnityEngine;

namespace PlaytestAI.Tests
{
    public class TelemetryJsonTests
    {
        CultureInfo _saved;

        [SetUp]
        public void SetUp()
        {
            // Russian locale uses ',' as decimal separator: the format must not depend on it.
            _saved = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = new CultureInfo("ru-RU");
        }

        [TearDown]
        public void TearDown() => Thread.CurrentThread.CurrentCulture = _saved;

        [Test]
        public void Frame_MatchesPythonSchemaFixture()
        {
            // Same string as UNITY_FRAME in python/tests/test_schema.py. Change both together.
            const string expected =
                "{\"type\":\"frame\",\"t\":1.5,\"bot_id\":\"bot_00\",\"pos\":[1.25,0,-3.5],\"vel\":[0,0,4]," +
                "\"grounded\":true,\"input\":[0,1,0],\"fps\":59.9}";
            var json = TelemetryJson.Frame(1.5f, "bot_00", new Vector3(1.25f, 0f, -3.5f), new Vector3(0f, 0f, 4f),
                true, new Vector3(0f, 1f, 0f), 59.9f);
            Assert.AreEqual(expected, json);
        }

        [Test]
        public void Strings_AreEscaped()
        {
            var json = TelemetryJson.Event(0f, "a\"b\\c", "x");
            StringAssert.Contains("\"bot_id\":\"a\\\"b\\\\c\"", json);
        }

        [Test]
        public void Meta_HasSchemaVersionAndUnitySource()
        {
            var json = TelemetryJson.Meta("r1", "TestArena", "0.1", "2026-01-01T00:00:00Z", 10f, 4, -10f);
            StringAssert.Contains("\"schema_version\":2", json);
            StringAssert.Contains("\"source\":\"unity\"", json);
            StringAssert.Contains("\"kill_y\":-10", json);
        }

        [Test]
        public void VisibleBox_MatchesPythonSchemaFixture()
        {
            // Same string as UNITY_VISIBLE_BOX in python/tests/test_schema.py.
            const string expected = "{\"type\":\"visible_box\",\"name\":\"Wall_N\",\"min\":[-21,0,20],\"max\":[21,3,21]}";
            Assert.AreEqual(expected, TelemetryJson.VisibleBox("Wall_N", new Vector3(-21f, 0f, 20f), new Vector3(21f, 3f, 21f)));
        }

        [Test]
        public void PlantedBugKinds_UsePythonNames()
        {
            Assert.AreEqual("stuck_trap", PlantedBug.ToSnakeCase(PlantedBugKind.StuckTrap));
            Assert.AreEqual("collider_hole", PlantedBug.ToSnakeCase(PlantedBugKind.ColliderHole));
            Assert.AreEqual("invisible_wall", PlantedBug.ToSnakeCase(PlantedBugKind.InvisibleWall));
            Assert.AreEqual("physics_spike", PlantedBug.ToSnakeCase(PlantedBugKind.PhysicsSpike));
            Assert.AreEqual("perf_hotspot", PlantedBug.ToSnakeCase(PlantedBugKind.PerfHotspot));
        }
    }
}
