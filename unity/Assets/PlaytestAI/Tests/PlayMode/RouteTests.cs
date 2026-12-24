using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PlaytestAI.Bots;
using PlaytestAI.Movement;
using PlaytestAI.Session;
using PlaytestAI.Telemetry;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace PlaytestAI.Tests
{
    /// <summary>Routes, the game's own player, places and errors, on a small level made here.</summary>
    public class RouteTests
    {
        readonly List<Object> _made = new List<Object>();
        readonly RouteFinder _routes = new RouteFinder();

        static PlayArea.Info Area => new PlayArea.Info(new Vector2(-10f, -10f), new Vector2(10f, 10f), -10f, 4f, true);

        GameObject Box(string name, Vector3 centre, Vector3 size)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.position = centre;
            go.transform.localScale = size;
            _made.Add(go);
            return go;
        }

        /// <summary>A floor with a wall across it; the way round is at x = 8..10.</summary>
        GameObject LevelWithWall()
        {
            Box("Floor", new Vector3(0f, -0.5f, 0f), new Vector3(20f, 1f, 20f));
            return Box("Wall", new Vector3(-1f, 2f, 0f), new Vector3(18f, 4f, 0.5f));
        }

        /// <summary>An empty scene: the tests before leave the arena loaded.</summary>
        [UnitySetUp]
        public IEnumerator SetUp()
        {
            var old = SceneManager.GetActiveScene();
            SceneManager.SetActiveScene(SceneManager.CreateScene("Routes" + ++_scenes));
            if (old.name != "" && !old.name.StartsWith("InitTestScene")) yield return SceneManager.UnloadSceneAsync(old);
        }

        static int _scenes;

        [TearDown]
        public void TearDown()
        {
            _routes.Remove();
            foreach (var o in _made) if (o != null) Object.DestroyImmediate(o);
            _made.Clear();
        }

        static readonly Vector3 South = new Vector3(-5f, 1f, -6f), North = new Vector3(-5f, 1f, 6f);

        [Test]
        public void Route_GoesRoundAWall()
        {
            LevelWithWall();
            _routes.Build(Area, null);
            var way = new List<Vector3>();
            Assert.IsTrue(_routes.Find(South, North, way));
            Assert.That(way.Max(p => p.x), Is.GreaterThan(7.5f), "not round the open end");
        }

        [Test]
        public void Route_GoesThroughWhatAPlayerCannotSee()
        {
            // An invisible wall is still a wall, but nobody sees it: routes must lead into it.
            LevelWithWall().GetComponent<Renderer>().enabled = false;
            _routes.Build(Area, null);
            var way = new List<Vector3>();
            Assert.IsTrue(_routes.Find(South, North, way));
            Assert.That(way.Max(p => p.x), Is.LessThan(0f), "walks round an invisible wall");
        }

        [Test]
        public void Route_CrossesAFloorWithoutACollider()
        {
            Box("FloorS", new Vector3(0f, -0.5f, -6f), new Vector3(20f, 1f, 8f));
            Object.DestroyImmediate(Box("Hole", new Vector3(0f, -0.5f, 0f), new Vector3(20f, 1f, 4f)).GetComponent<Collider>());
            Box("FloorN", new Vector3(0f, -0.5f, 6f), new Vector3(20f, 1f, 8f));
            _routes.Build(Area, null);
            Assert.IsTrue(_routes.Find(South, North, new List<Vector3>()), "avoids a hole nobody can see");
        }

        [Test]
        public void Route_KeepsAwayFromWhatThePlayerAvoids()
        {
            Box("Floor", new Vector3(0f, -0.5f, 0f), new Vector3(20f, 1f, 20f));
            Box("Lava", new Vector3(-3f, 0.02f, 0f), new Vector3(14f, 0.04f, 3f));
            var way = new List<Vector3>();
            _routes.Build(Area, null);
            Assert.IsTrue(_routes.Find(South, North, way));
            Assert.That(way.Max(p => p.x), Is.LessThan(0f));
            way.Clear();
            _routes.Build(Area, new[] { "Lava" });
            Assert.IsTrue(_routes.Find(South, North, way));
            Assert.That(way.Max(p => p.x), Is.GreaterThan(3.5f), "straight through the lava");
        }

        /// <summary>A closed room (walls 2.6 m, too high to jump) with an altar, and beside its
        /// south wall, if asked for, a crate somebody forgot: the way in nobody designed.</summary>
        IEnumerator PlayLockedRoom(bool crate, System.Action<int> onEntered)
        {
            Box("Floor", new Vector3(0f, -0.5f, 0f), new Vector3(20f, 1f, 20f));
            Box("RoomS", new Vector3(0f, 1.3f, 0f), new Vector3(8f, 2.6f, 0.5f));
            Box("RoomN", new Vector3(0f, 1.3f, 8f), new Vector3(8f, 2.6f, 0.5f));
            Box("RoomW", new Vector3(-4f, 1.3f, 4f), new Vector3(0.5f, 2.6f, 8.5f));
            Box("RoomE", new Vector3(4f, 1.3f, 4f), new Vector3(0.5f, 2.6f, 8.5f));
            Box("Altar", new Vector3(0f, 0.25f, 4f), new Vector3(0.8f, 0.5f, 0.8f));
            if (crate) Box("Crate", new Vector3(2f, 0.65f, -1.05f), new Vector3(1.6f, 1.3f, 1.6f));

            var session = new GameObject("Recorder");
            _made.Add(session);
            var recorder = session.AddComponent<TelemetryRecorder>();
            var run = crate ? "playmode_bypass" : "playmode_no_bypass";
            const int count = 14; // 4 bots got in 0 to 3 times, depending on luck
            recorder.Begin(run, count, Area);
            _routes.Build(Area, null);
            var goal = new PlaytestGoal { name = "altar" };
            goal.steps.Add(new GoalStep { go_to = "Altar" });
            var bots = new List<BotBody>();
            for (var i = 0; i < count; i++)
            {
                var bot = new GameObject("bot_" + i);
                _made.Add(bot);
                bot.transform.position = new Vector3(-8f + 16f * i / (count - 1), 1.1f, -7f);
                bot.AddComponent<Rigidbody>();
                bot.AddComponent<CapsuleCollider>().height = 2f;
                bots.Add(bot.AddComponent<BotMotor>());
                bots[i].botId = bot.name;
                var walker = bot.AddComponent<RandomWalkerBot>();
                walker.seed = i + 1;
                walker.routes = _routes;
                walker.goals = new[] { goal };
                walker.arena = new Bounds(Vector3.zero, new Vector3(18f, 10f, 18f));
            }
            BotBody.IgnoreEachOther(bots);
            session.AddComponent<PlaceWatch>().Begin(
                new[] { new PlaytestPlace { name = "room", between = { "RoomS", "RoomN" } } }, recorder.Sources);
            Time.timeScale = 10f;
            yield return new WaitForSeconds(90f);
            Time.timeScale = 1f;
            recorder.End();
            onEntered(File.ReadAllLines(Path.Combine(PlaytestPaths.RunsDir, run, "telemetry.jsonl"))
                .Count(l => l.Contains("\"entered:room\"")));
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator Bots_FindTheWayInNobodyDesigned()
        {
            var entered = 0;
            yield return PlayLockedRoom(crate: true, n => entered = n);
            Assert.That(entered, Is.GreaterThan(0), "over the crate and the wall");
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator Bots_DoNotEnterARoomWithoutAWayIn()
        {
            var entered = -1;
            yield return PlayLockedRoom(crate: false, n => entered = n);
            Assert.AreEqual(0, entered);
        }

        /// <summary>Says it is moving while it pushes at a wall, as the player of a stranger's game did.</summary>
        class TremblingMotor : BotMotor
        {
            public override Vector3 Velocity => new Vector3(Input.x, 0f, Input.y) * 3f;
        }

        /// <summary>Bots with a goal behind closed walls. Returns the longest time one of them stayed
        /// within 2.5 m (what `stuck` in the Python detectors looks at).</summary>
        IEnumerator PlayGoalOutOfReach(Vector3 start, float spread, int count, System.Action<float> onLongest)
        {
            _routes.Build(Area, null);
            var goal = new PlaytestGoal { name = "altar" };
            goal.steps.Add(new GoalStep { go_to = "Altar" });
            var bots = new List<BotBody>();
            for (var i = 0; i < count; i++)
            {
                var bot = new GameObject("bot_" + i);
                _made.Add(bot);
                bot.transform.position = start + Vector3.right * (count > 1 ? spread * i / (count - 1) : 0f);
                bot.AddComponent<Rigidbody>();
                bot.AddComponent<CapsuleCollider>().height = 2f;
                bots.Add(i % 2 == 0 ? bot.AddComponent<BotMotor>() : bot.AddComponent<TremblingMotor>());
                bots[i].botId = bot.name;
                var walker = bot.AddComponent<RandomWalkerBot>();
                walker.seed = i + 1;
                walker.routes = _routes;
                walker.goals = new[] { goal };
                walker.giveUpAfter = 1000f; // measured here instead
                walker.arena = new Bounds(Vector3.zero, new Vector3(18f, 10f, 18f));
            }
            BotBody.IgnoreEachOther(bots);
            var at = bots.Select(b => b.transform.position).ToArray();
            var since = bots.Select(_ => Time.time).ToArray();
            var longest = 0f;
            Time.timeScale = 10f;
            for (var end = Time.time + 60f; Time.time < end;)
            {
                yield return new WaitForFixedUpdate();
                for (var i = 0; i < count; i++)
                {
                    var moved = bots[i].transform.position - at[i];
                    moved.y = 0f;
                    if (moved.magnitude > 2.5f)
                    {
                        at[i] = bots[i].transform.position;
                        since[i] = Time.time;
                    }
                    longest = Mathf.Max(longest, Time.time - since[i]);
                }
            }
            Time.timeScale = 1f;
            onLongest(longest);
        }

        void Walls(Vector3 centre, float half)
        {
            Box("WallS", centre + new Vector3(0f, 2f, -half), new Vector3(2f * half + 0.5f, 4f, 0.5f));
            Box("WallN", centre + new Vector3(0f, 2f, half), new Vector3(2f * half + 0.5f, 4f, 0.5f));
            Box("WallW", centre + new Vector3(-half, 2f, 0f), new Vector3(0.5f, 4f, 2f * half));
            Box("WallE", centre + new Vector3(half, 2f, 0f), new Vector3(0.5f, 4f, 2f * half));
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator Bots_TurnAwayFromAGoalTheyCannotReach()
        {
            Box("Floor", new Vector3(0f, -0.5f, 0f), new Vector3(20f, 1f, 20f));
            Walls(new Vector3(0f, 0f, 4f), 4f);
            Box("Altar", new Vector3(0f, 0.25f, 4f), new Vector3(0.8f, 0.5f, 0.8f));
            var longest = 0f;
            yield return PlayGoalOutOfReach(new Vector3(-7f, 1.1f, -7f), 14f, 12, t => longest = t);
            // One bot is "stuck" after 12 s (python: find_trapped); a climb may take 10 s.
            TestContext.WriteLine($"longest {longest:F1} s");
            Assert.That(longest, Is.LessThan(12f), "a shut door looks like a trap");
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator ABotInATrap_StaysThere()
        {
            Box("Floor", new Vector3(0f, -0.5f, 0f), new Vector3(20f, 1f, 20f));
            Walls(new Vector3(-6f, 0f, -6f), 1.4f);
            Box("Altar", new Vector3(5f, 0.25f, 5f), new Vector3(0.8f, 0.5f, 0.8f));
            var longest = 0f;
            yield return PlayGoalOutOfReach(new Vector3(-6f, 1.1f, -6f), 0f, 1, t => longest = t);
            Assert.That(longest, Is.GreaterThan(50f), "a real trap must still be found");
        }

        [UnityTest, Timeout(30000)]
        public IEnumerator APlace_IsLeftOnlyWhenTwiceAsFar()
        {
            Box("Altar", new Vector3(0f, 0.25f, 0f), Vector3.one * 0.5f);
            var session = new GameObject("Recorder");
            _made.Add(session);
            var recorder = session.AddComponent<TelemetryRecorder>();
            recorder.Begin("playmode_place", 1, Area);
            var bot = new GameObject("bot_0");
            _made.Add(bot);
            bot.AddComponent<Rigidbody>().isKinematic = true;
            bot.AddComponent<CapsuleCollider>();
            bot.AddComponent<BotMotor>().botId = "bot_0";
            session.AddComponent<PlaceWatch>().Begin(
                new[] { new PlaytestPlace { name = "room", around = "Altar", radius = 2f } }, recorder.Sources);
            foreach (var x in new[] { 6f, 1f, 3f, 1f, 6f, 1f }) // in, to the door and back, out, in
            {
                bot.transform.position = new Vector3(x, 1f, 0f);
                bot.GetComponent<Rigidbody>().position = bot.transform.position;
                yield return new WaitForFixedUpdate();
                yield return new WaitForFixedUpdate();
            }
            recorder.End();
            Assert.AreEqual(2, File.ReadAllLines(Path.Combine(PlaytestPaths.RunsDir, "playmode_place", "telemetry.jsonl"))
                .Count(l => l.Contains("\"entered:room\"")));
        }

        /// <summary>A "game's player": CharacterController, pivot at the feet, its own script.</summary>
        class Hero : MonoBehaviour
        {
            public Vector3 move;
            float _fall;

            void Update()
            {
                var cc = GetComponent<CharacterController>();
                _fall = cc.isGrounded ? -1f : _fall - 9.81f * Time.deltaTime;
                cc.Move((move * 4f + Vector3.up * _fall) * Time.deltaTime);
            }
        }

        class HeroBody : PlayerBody
        {
            protected override void Drive(Vector3 direction, bool jump) => GetComponent<Hero>().move = direction;
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator Bot_PlaysTheGamesOwnPlayer_PlacesAndErrorsAreLogged()
        {
            LevelWithWall();
            var hero = new GameObject("Hero");
            _made.Add(hero);
            var cc = hero.AddComponent<CharacterController>();
            cc.center = Vector3.up; // pivot at the feet
            hero.AddComponent<Hero>();
            hero.AddComponent<Camera>();
            var template = hero.AddComponent<HeroBody>();
            hero.SetActive(false);
            var goal = Box("Altar", North + Vector3.down * 0.5f, Vector3.one);

            var session = new GameObject("Recorder");
            _made.Add(session);
            var recorder = session.AddComponent<TelemetryRecorder>();
            recorder.Begin("playmode_hero", 1, Area);
            var errors = new ErrorWatch();
            try
            {
                _routes.Build(Area, null);
                var body = PlayerBody.Copy(template, South, "bot_00");
                _made.Add(body.gameObject);
                Assert.IsFalse(body.GetComponent<Camera>().enabled);
                var walker = body.gameObject.AddComponent<RandomWalkerBot>();
                walker.seed = 1;
                walker.sideRouteChance = 0f;
                walker.routes = _routes;
                walker.arena = new Bounds(Vector3.zero, new Vector3(18f, 10f, 18f));
                var toAltar = new PlaytestGoal { name = "altar" };
                toAltar.steps.Add(new GoalStep { go_to = "Altar" });
                walker.goals = new[] { toAltar };
                session.AddComponent<PlaceWatch>().Begin(
                    new[] { new PlaytestPlace { name = "north", around = "Altar", radius = 3f } }, recorder.Sources);
                Assert.That(Vector3.Distance(body.Position, South), Is.LessThan(0.2f), "feet, not pivot, on the floor");

                LogAssert.Expect(LogType.Error, "the hero lost its hat");
                Debug.LogError("the hero lost its hat");
                Time.timeScale = 5f;
                var file = Path.Combine(PlaytestPaths.RunsDir, "playmode_hero", "telemetry.jsonl");
                for (var until = Time.time + 60f; Time.time < until && Vector3.Distance(body.Position, goal.transform.position) > 2f;)
                    yield return null;
                Assert.That(Vector3.Distance(body.Position, goal.transform.position), Is.LessThan(2f), "did not get round the wall");
                yield return new WaitForSeconds(0.5f);
                recorder.End();
                var text = File.ReadAllText(file);
                StringAssert.Contains("\"entered:north\"", text);
                StringAssert.Contains("the hero lost its hat", text);
                StringAssert.Contains("\"goal_done\"", text);
            }
            finally
            {
                errors.Dispose();
                Time.timeScale = 1f;
            }
        }

        /// <summary>Fast and heavy: it cannot stop at a corner of the route (the player of a
        /// stranger's game, 6.9 m/s; bots circled around such corners until they gave up).</summary>
        class SlidingHero : MonoBehaviour
        {
            public Vector3 move;
            Vector3 _velocity;

            void Update()
            {
                _velocity = Vector3.MoveTowards(_velocity, move * 7f, 14f * Time.deltaTime);
                GetComponent<CharacterController>().Move((_velocity + Vector3.down) * Time.deltaTime);
            }
        }

        class SlidingBody : PlayerBody
        {
            protected override void Drive(Vector3 direction, bool jump) => GetComponent<SlidingHero>().move = direction;
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator AFastPlayer_DoesNotCircleAroundCorners()
        {
            // A zigzag: every way north has three corners.
            Box("Floor", new Vector3(0f, -0.5f, 0f), new Vector3(20f, 1f, 20f));
            Box("WallA", new Vector3(-2f, 2f, -3f), new Vector3(16f, 4f, 0.5f));
            Box("WallB", new Vector3(2f, 2f, 3f), new Vector3(16f, 4f, 0.5f));
            Box("Altar", new Vector3(7f, 0.5f, 7f), Vector3.one);
            var hero = new GameObject("Hero");
            _made.Add(hero);
            hero.AddComponent<CharacterController>().center = Vector3.up;
            hero.AddComponent<SlidingHero>();
            var template = hero.AddComponent<SlidingBody>();
            hero.SetActive(false);
            var session = new GameObject("Recorder");
            _made.Add(session);
            var recorder = session.AddComponent<TelemetryRecorder>();
            recorder.Begin("playmode_corners", 6, Area);
            _routes.Build(Area, null);
            var goal = new PlaytestGoal { name = "altar" };
            goal.steps.Add(new GoalStep { go_to = "Altar" });
            var bodies = new List<BotBody>();
            for (var i = 0; i < 6; i++)
            {
                var body = PlayerBody.Copy(template, new Vector3(-7f + 2.5f * i, 1.1f, -7f), "bot_" + i);
                _made.Add(body.gameObject);
                bodies.Add(body);
                var walker = body.gameObject.AddComponent<RandomWalkerBot>();
                walker.seed = i + 1;
                walker.routes = _routes;
                walker.sideRouteChance = 0f;
                walker.goals = new[] { goal };
                walker.arena = new Bounds(Vector3.zero, new Vector3(18f, 10f, 18f));
            }
            BotBody.IgnoreEachOther(bodies);
            Time.timeScale = 5f;
            yield return new WaitForSeconds(90f);
            Time.timeScale = 1f;
            recorder.End();
            var lines = File.ReadAllLines(Path.Combine(PlaytestPaths.RunsDir, "playmode_corners", "telemetry.jsonl"));
            Assert.AreEqual(0, lines.Count(l => l.Contains("\"gave_up\"")), "gave up");
            Assert.That(lines.Count(l => l.Contains("\"goal_done\"")), Is.GreaterThanOrEqualTo(12));
        }
    }
}
