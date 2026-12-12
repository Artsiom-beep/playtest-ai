using System;
using System.Collections;
using System.IO;
using PlaytestAI.Bots;
using PlaytestAI.Movement;
using PlaytestAI.Telemetry;
using UnityEngine;

namespace PlaytestAI.Session
{
    /// <summary>
    /// Body of the request the Editor bridge (or a CLI build) passes to a run.
    /// Field names are snake_case to match the JSON sent by python/src/playtest_ai/bridge.
    /// </summary>
    [Serializable]
    public class PlaytestRequest
    {
        public string run_id;
        public int bots = 4;
        public float duration_s = 60f;
        public string bot_type = "random";
    }

    /// <summary>
    /// Runs one playtest: spawns bots, starts the recorder, stops after duration_s.
    /// Request source, in order: bridge request file (Editor), "-playtestRequest &lt;file&gt;" (build),
    /// otherwise the inspector defaults (just press Play).
    /// </summary>
    [RequireComponent(typeof(TelemetryRecorder))]
    public class PlaytestSession : MonoBehaviour
    {
        public GameObject randomBotPrefab;
        public GameObject explorerBotPrefab;
        public Transform[] spawnPoints;
        public float killY = -10f;
        public PlaytestRequest defaults = new PlaytestRequest();
        [Tooltip("Leave Play Mode / quit the player when the run ends.")]
        public bool stopWhenDone = true;

        public static PlaytestSession Current { get; private set; }

        /// <summary>Set by PlayMode tests: leaving Play Mode would abort the test runner.</summary>
        public static bool SuppressStop;

        public bool IsFinished { get; private set; }
        public PlaytestRequest Request { get; private set; }

        void Awake() => Current = this;

        IEnumerator Start()
        {
            Request = LoadRequest();
            var recorder = GetComponent<TelemetryRecorder>();
            var prefab = Request.bot_type == "explorer" ? explorerBotPrefab : randomBotPrefab;
            if (prefab == null)
            {
                Debug.LogError($"[PlaytestAI] No prefab for bot_type '{Request.bot_type}'.");
                yield break;
            }

            recorder.Begin(Request.run_id, Request.bots, killY);
            for (var i = 0; i < Request.bots; i++)
            {
                var spawn = spawnPoints != null && spawnPoints.Length > 0
                    ? spawnPoints[i % spawnPoints.Length].position
                    : Vector3.up;
                spawn += new Vector3((i / Math.Max(1, spawnPoints?.Length ?? 1)) * 1.2f, 0f, 0f);
                var bot = Instantiate(prefab, spawn, Quaternion.identity);
                bot.name = $"bot_{i:00}";
                var motor = bot.GetComponent<BotMotor>();
                motor.botId = bot.name;
                motor.SetSpawn(spawn);
                var walker = bot.GetComponent<RandomWalkerBot>();
                if (walker != null) walker.seed = 1000 + i;
                recorder.Register(motor);
            }

            yield return new WaitForSeconds(Request.duration_s);
            recorder.End();
            IsFinished = true;
            if (stopWhenDone && !SuppressStop) Stop();
        }

        PlaytestRequest LoadRequest()
        {
            PlaytestRequest req = null;
            var cliFile = PlaytestPaths.CommandLineArg("-playtestRequest");
#if UNITY_EDITOR
            var pending = PlaytestPaths.PendingRequestFile;
            if (File.Exists(pending))
            {
                req = JsonUtility.FromJson<PlaytestRequest>(File.ReadAllText(pending));
                File.Delete(pending);
            }
#endif
            if (req == null && !string.IsNullOrEmpty(cliFile) && File.Exists(cliFile))
                req = JsonUtility.FromJson<PlaytestRequest>(File.ReadAllText(cliFile));
            req ??= JsonUtility.FromJson<PlaytestRequest>(JsonUtility.ToJson(defaults));
            if (string.IsNullOrEmpty(req.run_id))
                req.run_id = "manual_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
            req.bots = Mathf.Clamp(req.bots, 1, 64);
            return req;
        }

        static void Stop()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }
    }
}
