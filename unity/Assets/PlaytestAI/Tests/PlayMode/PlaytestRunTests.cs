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
    /// End-to-end: load TestArena, let random bots play, check the telemetry file.
    /// Leaves data/runs/playmode_smoke/ behind so the Python side can analyse real Unity data:
    ///   cd python; uv run playtest-ai analyze playmode_smoke
    /// Requires the scene (menu PlaytestAI > Build Test Arena).
    /// </summary>
    public class PlaytestRunTests
    {
        const string RunId = "playmode_smoke";
        const int Bots = 8;
        const float DurationS = 30f;
        const float TimeScale = 3f;

        [UnityTest, Timeout(120000)]
        public IEnumerator RandomBots_WriteValidTelemetry()
        {
#if UNITY_EDITOR
            var req = new PlaytestRequest { run_id = RunId, bots = Bots, duration_s = DurationS, bot_type = "random" };
            var pending = PlaytestPaths.PendingRequestFile;
            Directory.CreateDirectory(Path.GetDirectoryName(pending));
            File.WriteAllText(pending, JsonUtility.ToJson(req));
#else
            Assert.Ignore("Editor-only: uses the bridge request file.");
#endif
            PlaytestSession.SuppressStop = true;
            Time.timeScale = TimeScale;
            try
            {
                SceneManager.LoadScene("TestArena");
                yield return null;
                var deadline = Time.realtimeSinceStartup + DurationS / TimeScale + 30f;
                while ((PlaytestSession.Current == null || !PlaytestSession.Current.IsFinished)
                       && Time.realtimeSinceStartup < deadline)
                    yield return null;

                Assert.IsTrue(PlaytestSession.Current != null && PlaytestSession.Current.IsFinished, "run did not finish");
                var file = Path.Combine(PlaytestPaths.RunsDir, RunId, "telemetry.jsonl");
                Assert.IsTrue(File.Exists(file), file);
                var lines = File.ReadAllLines(file);
                StringAssert.StartsWith("{\"type\":\"meta\"", lines[0]);
                Assert.AreEqual(4, lines.Count(l => l.StartsWith("{\"type\":\"planted_bug\"")));
                var frames = lines.Count(l => l.StartsWith("{\"type\":\"frame\""));
                // 10 Hz * duration * bots, with slack for timing.
                Assert.That(frames, Is.GreaterThan(Bots * DurationS * 10f * 0.8f));
            }
            finally
            {
                Time.timeScale = 1f;
                PlaytestSession.SuppressStop = false;
            }
        }
    }
}
