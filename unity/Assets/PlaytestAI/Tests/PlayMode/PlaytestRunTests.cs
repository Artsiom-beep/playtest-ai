using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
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

        static IEnumerator Run(PlaytestRequest req, System.Action<string[]> onLines, string scene = "TestArena")
        {
#if UNITY_EDITOR
            req.time_scale = TimeScale;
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
                var deadline = Time.realtimeSinceStartup + req.duration_s / TimeScale + 30f;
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
                PlaytestSession.SuppressStop = false;
            }
        }
    }
}
