using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PlaytestAI.Bots;
using PlaytestAI.Session;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace PlaytestAI.Tests
{
    /// <summary>
    /// End-to-end: load TestArena, let bots play, check the telemetry file.
    /// Leaves data/runs/playmode_*/ behind so the Python side can analyse real Unity data:
    ///   cd python; uv run playtest-ai analyze playmode_smoke
    /// Requires the scene (menu PlaytestAI > Build Test Arena).
    /// </summary>
    public class PlaytestRunTests
    {
        const float TimeScale = 3f;

        [UnityTest, Timeout(120000)]
        public IEnumerator RandomBots_WriteValidTelemetry()
        {
            const int bots = 8;
            const float duration = 30f;
            string[] lines = null;
            yield return Run(new PlaytestRequest { run_id = "playmode_smoke", bots = bots, duration_s = duration, bot_type = "random" },
                l => lines = l);

            StringAssert.StartsWith("{\"type\":\"meta\"", lines[0]);
            Assert.AreEqual(8, lines.Count(l => l.StartsWith("{\"type\":\"planted_bug\""))); // 5 + 3 visual
            var frames = lines.Count(l => l.StartsWith("{\"type\":\"frame\""));
            // 10 Hz * duration * bots, with slack for timing.
            Assert.That(frames, Is.GreaterThan(bots * duration * 10f * 0.8f));
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator NpcTeacher_SpawnsLeaderAndCompanionPairs()
        {
            string[] lines = null;
            yield return Run(new PlaytestRequest { run_id = "playmode_npc", bots = 2, duration_s = 10f, bot_type = "npc_teacher" },
                l => lines = l);

            var frames = lines.Where(l => l.StartsWith("{\"type\":\"frame\"")).ToArray();
            foreach (var id in new[] { "leader_00", "npc_00", "leader_01", "npc_01" })
                Assert.That(frames.Any(f => f.Contains($"\"bot_id\":\"{id}\"")), $"no frames for {id}");
            StringAssert.Contains("\"bot_count\":4", lines[0]);
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator Screenshots_AreWrittenWithLabels()
        {
            yield return Run(new PlaytestRequest
            {
                run_id = "playmode_shots", bots = 2, duration_s = 6f, bot_type = "random",
                screenshots = true, visual_bugs = "random",
            }, _ => { });

            var dir = Path.Combine(PlaytestPaths.RunsDir, "playmode_shots");
            var shots = File.ReadAllLines(Path.Combine(dir, "shots.jsonl"));
            // 2 bots, one shot per second of run time.
            Assert.That(shots.Length, Is.GreaterThanOrEqualTo(2 * 5));
            StringAssert.StartsWith("{\"type\":\"shot\"", shots[0]);
            var png = System.Text.RegularExpressions.Regex.Match(shots[0], "\"file\":\"([^\"]+)\"").Groups[1].Value;
            Assert.That(new FileInfo(Path.Combine(dir, png)).Length, Is.GreaterThan(1000), "empty screenshot");
            // Random visual bugs replace the fixed ones: 3 kinds x RandomVisualBugsPerKind.
            var telemetry = File.ReadAllLines(Path.Combine(dir, "telemetry.jsonl"));
            Assert.AreEqual(5 + 3 * PlaytestSession.RandomVisualBugsPerKind,
                telemetry.Count(l => l.StartsWith("{\"type\":\"planted_bug\"")));
            Assert.IsFalse(telemetry.Any(l => l.Contains("\"bug_id\":\"render_hole_1\"")), "fixed visual bug not removed");
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator ForeignScene_PlaysWithInjectedBugs()
        {
            // Courtyard has no session, spawn points, play area or planted bugs (CourtyardBuilder).
            string[] lines = null;
            yield return Run(new PlaytestRequest
            {
                run_id = "playmode_courtyard", bots = 8, duration_s = 20f, bot_type = "random", inject_bugs = 1,
            }, l => lines = l, "Courtyard");

            StringAssert.Contains("\"scene\":\"Courtyard\"", lines[0]);
            StringAssert.Contains("\"play_area\":[-25,-13,9,29]", lines[0]); // outer faces of its walls
            StringAssert.Contains("\"kill_y\":-11", lines[0]);
            Assert.AreEqual(4, lines.Count(l => l.StartsWith("{\"type\":\"planted_bug\"")), "one bug of each injectable kind");
            var frames = lines.Where(l => l.StartsWith("{\"type\":\"frame\"")).ToArray();
            Assert.That(frames.Length, Is.GreaterThan(8 * 20f * 10f * 0.8f));
            for (var i = 0; i < 8; i++)
                Assert.That(frames.Any(f => f.Contains($"\"bot_id\":\"bot_{i:00}\"")), $"bot_{i:00} has no frames");
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator FastRun_IsFastAndRepeatable()
        {
            var runs = new System.Collections.Generic.List<string[]>();
            var started = Time.realtimeSinceStartup;
            for (var i = 0; i < 2; i++)
                yield return Run(new PlaytestRequest { run_id = $"playmode_fast{i}", bots = 8, duration_s = 60f, bot_type = "random" },
                    l => runs.Add(l), speed: 0f);
            Assert.That(Time.realtimeSinceStartup - started, Is.LessThan(40f), "2 x 60 s of game time");
            Assert.AreEqual(0f, Time.captureDeltaTime, "speed not reset");

            // Same seed, same run (all but the real frame rate). Only the first 3 s here: both runs
            // share one Play Mode, so the physics engine is not fresh for the second one and tiny
            // differences grow. Runs through the bridge start a new Play Mode and match to the end.
            string[] Moves(string[] lines) => lines.Where(l => l.StartsWith("{\"type\":\"frame\""))
                .Select(l => l.Substring(0, l.IndexOf(",\"fps\""))).ToArray();
            var a = Moves(runs[0]);
            Assert.That(a.Length, Is.GreaterThanOrEqualTo(8 * 599));
            CollectionAssert.AreEqual(a.Take(8 * 30), Moves(runs[1]).Take(8 * 30));
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator Goals_AreFollowedByHalfOfTheBots()
        {
            string[] lines = null;
            var goal = new PlaytestGoal { name = "open_with_key" };
            goal.steps.Add(new GoalStep { go_to = "KeyPickup" });
            goal.steps.Add(new GoalStep { go_to = "LockedDoor", interact = true, until_event = "door_unlocked" });
            var missing = new PlaytestGoal { name = "no_such_thing", weight = 0.2f };
            missing.steps.Add(new GoalStep { go_to = "Dragon" });
            var req = new PlaytestRequest { run_id = "playmode_goals", bots = 8, duration_s = 120f, bot_type = "random" };
            req.goals.Add(goal);
            req.goals.Add(missing);
            yield return Run(req, l => lines = l, "MechanicsLab", speed: 0f);

            var done = lines.Where(l => l.Contains("\"goal_done\"")).ToArray();
            Assert.That(done.Length, Is.GreaterThanOrEqualTo(1), "goals finished");
            Assert.IsTrue(done.All(l => l.Contains("\"subject\":\"open_with_key\"")));
            Assert.IsTrue(lines.Any(l => l.Contains("\"goal_dropped\"") && l.Contains("no_such_thing")));
            // Counted only when the game says so: as many unlocked doors by goal bots or more.
            Assert.That(lines.Count(l => l.Contains("\"door_unlocked\"")), Is.GreaterThanOrEqualTo(done.Length));
            foreach (var l in done) // bots 1, 3, 5, 7
                StringAssert.IsMatch("\"bot_id\":\"bot_0[1357]\"", l);
        }

        /// <summary>A barrier somebody forgot to connect, and a game that pauses and changes scenes.</summary>
        class RudeGame : MonoBehaviour
        {
            public Collider wall;
            public Transform door;
            [HideInInspector] public Transform cached;

            void Awake() => door = transform;

            IEnumerator Start()
            {
                yield return new WaitForSeconds(2f);
                Time.timeScale = 0f; // "Game over, press any key"
                yield return new WaitForSeconds(2f);
                SceneManager.LoadScene("TestArena");
            }
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator AGameThatPausesAndLoadsScenes_DoesNotEndTheRun()
        {
            string[] lines = null;
            yield return Run(new PlaytestRequest { run_id = "playmode_rude", bots = 4, duration_s = 20f, bot_type = "random" },
                l => lines = l, "Courtyard", speed: 0f, onStart: () => new GameObject("Gate").AddComponent<RudeGame>());

            Assert.That(lines.Count(l => l.StartsWith("{\"type\":\"frame\"")), Is.GreaterThan(4 * 20 * 10 * 0.8f), "cut short");
            Assert.AreEqual("Courtyard", SceneManager.GetActiveScene().name);
            Assert.AreEqual(1, lines.Count(l => l.Contains("setup_problem") && l.Contains("paused itself")));
            Assert.AreEqual(1, lines.Count(l => l.Contains("setup_problem") && l.Contains("load scene 'TestArena'")));
            var empty = lines.Where(l => l.Contains("\"empty_reference\"") && l.Contains("RudeGame")).ToArray();
            Assert.AreEqual(1, empty.Length, "wall only: door is filled when the game starts, cached is hidden");
            StringAssert.Contains("RudeGame.wall on 'Gate' (1 of 1)", empty[0]);
            Assert.AreEqual(1, lines.Count(l => l.StartsWith("{\"type\":\"walkable\"")));
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator ARunThatCannotStart_SaysSoAtOnce()
        {
#if UNITY_EDITOR
            var marker = Path.Combine(PlaytestPaths.RunsDir, "playmode_broken", "run_complete.json");
            if (File.Exists(marker)) File.Delete(marker);
            Directory.CreateDirectory(Path.GetDirectoryName(PlaytestPaths.PendingRequestFile));
            File.WriteAllText(PlaytestPaths.PendingRequestFile,
                JsonUtility.ToJson(new PlaytestRequest { run_id = "playmode_broken", time_scale = 1f }));
            PlaytestSession.SuppressStop = true;
            LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("no prefab"));
            var go = new GameObject("Broken session");
            try
            {
                go.AddComponent<PlaytestAI.Telemetry.TelemetryRecorder>();
                var session = go.AddComponent<PlaytestSession>(); // without bot prefabs
                for (var i = 0; i < 10 && !session.IsFinished; i++) yield return null;
                StringAssert.Contains("\"error\":\"InvalidOperationException: no prefab", File.ReadAllText(marker));
            }
            finally
            {
                PlaytestSession.SuppressStop = false;
                Object.Destroy(go);
            }
            yield return null;
#else
            yield break;
#endif
        }

        static IEnumerator Run(PlaytestRequest req, System.Action<string[]> onLines, string scene = "TestArena",
            float speed = TimeScale, System.Action onStart = null)
        {
#if UNITY_EDITOR
            req.time_scale = speed;
            req.seed = 1;
            var pending = PlaytestPaths.PendingRequestFile;
            Directory.CreateDirectory(Path.GetDirectoryName(pending));
            File.WriteAllText(pending, JsonUtility.ToJson(req));
#else
            Assert.Ignore("Editor-only: uses the bridge request file.");
#endif
            PlaytestSession.SuppressStop = true;
            try
            {
                SceneManager.LoadScene(scene);
                yield return null;
                onStart?.Invoke();
                var deadline = Time.realtimeSinceStartup + req.duration_s + 30f;
                while ((PlaytestSession.Current == null || !PlaytestSession.Current.IsFinished)
                       && Time.realtimeSinceStartup < deadline)
                    yield return null;

                Assert.IsTrue(PlaytestSession.Current != null && PlaytestSession.Current.IsFinished, "run did not finish");
                var file = Path.Combine(PlaytestPaths.RunsDir, req.run_id, "telemetry.jsonl");
                Assert.IsTrue(File.Exists(file), file);
                onLines(File.ReadAllLines(file));
            }
            finally
            {
                Time.timeScale = 1f;
                Time.captureDeltaTime = 0f;
                PlaytestSession.SuppressStop = false;
            }
        }
    }
}
