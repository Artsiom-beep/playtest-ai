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
            var json = TelemetryJson.Meta("r1", "TestArena", "0.1", "2026-01-01T00:00:00Z", 10f, 4, -10f,
                new Vector2(-20f, -20f), new Vector2(20f, 20f));
            StringAssert.Contains("\"schema_version\":2", json);
            StringAssert.Contains("\"source\":\"unity\"", json);
            StringAssert.Contains("\"kill_y\":-10", json);
        }

        [Test]
        public void Meta_MatchesPythonSchemaFixture()
        {
            // Same string as UNITY_META in python/tests/test_schema.py. Change both together.
            const string expected =
                "{\"type\":\"meta\",\"schema_version\":2,\"run_id\":\"court_s1\",\"scene\":\"Courtyard\",\"build\":\"0.1\"," +
                "\"source\":\"unity\",\"started_at\":\"2026-12-14T10:00:00Z\",\"tick_hz\":10,\"bot_count\":16," +
                "\"kill_y\":-11.5,\"play_area\":[-24.5,-12,8,28.25],\"bots_collide\":false}";
            var json = TelemetryJson.Meta("court_s1", "Courtyard", "0.1", "2026-12-14T10:00:00Z", 10f, 16, -11.5f,
                new Vector2(-24.5f, -12f), new Vector2(8f, 28.25f), botsCollide: false);
            Assert.AreEqual(expected, json);
        }

        [Test]
        public void Walkable_MatchesPythonSchemaFixture()
        {
            // Same string as UNITY_WALKABLE in python/tests/test_schema.py.
            Assert.AreEqual("{\"type\":\"walkable\",\"points\":[[1,1,-3],[3,1.5,-3]]}",
                TelemetryJson.Walkable(new[] { new Vector3(1f, 1f, -3f), new Vector3(3f, 1.5f, -3f) }));
        }

        [Test]
        public void VisibleBox_MatchesPythonSchemaFixture()
        {
            // Same string as UNITY_VISIBLE_BOX in python/tests/test_schema.py.
            const string expected = "{\"type\":\"visible_box\",\"name\":\"Wall_N\",\"min\":[-21,0,20],\"max\":[21,3,21]}";
            Assert.AreEqual(expected, TelemetryJson.VisibleBox("Wall_N", new Vector3(-21f, 0f, 20f), new Vector3(21f, 3f, 21f)));
        }

        [Test]
        public void GameEventAndDynamicBox_MatchPythonSchemaFixtures()
        {
            // Same strings as UNITY_GAME_EVENT and UNITY_DYNAMIC_BOX in python/tests/test_schema.py.
            Assert.AreEqual(
                "{\"type\":\"event\",\"t\":12.5,\"bot_id\":\"bot_03\",\"name\":\"door_unlocked\",\"data\":{\"subject\":\"LockedDoor_B\",\"value\":1}}",
                TelemetryJson.Event(12.5f, "bot_03", "door_unlocked", "LockedDoor_B", 1f));
            Assert.AreEqual(
                "{\"type\":\"visible_box\",\"name\":\"Door_A\",\"min\":[-1,0,-0.1],\"max\":[1,3,0.1],\"dynamic\":true}",
                TelemetryJson.VisibleBox("Door_A", new Vector3(-1f, 0f, -0.1f), new Vector3(1f, 3f, 0.1f), true));
            // Same string as UNITY_TILTED_BOX.
            Assert.AreEqual(
                "{\"type\":\"visible_box\",\"name\":\"Rail\",\"min\":[13.9,0.1,1.4],\"max\":[14.2,2.9,11],\"tilted\":true}",
                TelemetryJson.VisibleBox("Rail", new Vector3(13.9f, 0.1f, 1.4f), new Vector3(14.2f, 2.9f, 11f), tilted: true));
            // No subject and no value: the plain event, as before.
            Assert.AreEqual(TelemetryJson.Event(1f, "b", "jump"), TelemetryJson.Event(1f, "b", "jump", null, null));
        }

        [Test]
        public void PlantedBugKinds_UsePythonNames()
        {
            Assert.AreEqual("stuck_trap", PlantedBug.ToSnakeCase(PlantedBugKind.StuckTrap));
            Assert.AreEqual("collider_hole", PlantedBug.ToSnakeCase(PlantedBugKind.ColliderHole));
            Assert.AreEqual("invisible_wall", PlantedBug.ToSnakeCase(PlantedBugKind.InvisibleWall));
            Assert.AreEqual("physics_spike", PlantedBug.ToSnakeCase(PlantedBugKind.PhysicsSpike));
            Assert.AreEqual("perf_hotspot", PlantedBug.ToSnakeCase(PlantedBugKind.PerfHotspot));
            Assert.AreEqual("missing_material", PlantedBug.ToSnakeCase(PlantedBugKind.MissingMaterial));
            Assert.AreEqual("render_hole", PlantedBug.ToSnakeCase(PlantedBugKind.RenderHole));
            Assert.AreEqual("stretched_texture", PlantedBug.ToSnakeCase(PlantedBugKind.StretchedTexture));
        }

        [Test]
        public void Shot_MatchesPythonSchemaFixture()
        {
            // Same string as UNITY_SHOT in python/tests/test_schema.py. Change both together.
            const string expected =
                "{\"type\":\"shot\",\"t\":2.5,\"bot_id\":\"bot_01\",\"file\":\"shots/bot_01_000003.png\"," +
                "\"cam_pos\":[1,1.6,-2.5],\"yaw\":90,\"pitch\":15,\"fov\":70,\"grid\":2," +
                "\"hits\":[null,null,[3.5,0,-2],[4,0,-1.25]],\"near\":[null,[2,1,-3],[3.5,0,-2],[3.75,0,-1.5]],\"labels\":[\"\",\"\",\"render_hole\",\"\"]}";
            var json = TelemetryJson.Shot(2.5f, "bot_01", "shots/bot_01_000003.png", new Vector3(1f, 1.6f, -2.5f),
                90f, 15f, 70f, 2, new Vector3?[] { null, null, new Vector3(3.5f, 0f, -2f), new Vector3(4f, 0f, -1.25f) },
                new Vector3?[] { null, new Vector3(2f, 1f, -3f), new Vector3(3.5f, 0f, -2f), new Vector3(3.75f, 0f, -1.5f) },
                new[] { "", "", "render_hole", "" });
            Assert.AreEqual(expected, json);
        }
    }
}
