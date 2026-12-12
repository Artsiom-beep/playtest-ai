using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using PlaytestAI.Bots;
using PlaytestAI.BugInjection;
using PlaytestAI.Movement;
using PlaytestAI.Npc;
using PlaytestAI.Telemetry;
using Unity.MLAgents;
using Unity.MLAgents.Demonstrations;
using Unity.MLAgents.Policies;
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
        /// <summary>Number of bots; for "npc" runs, number of leader + companion pairs.</summary>
        public int bots = 4;
        public float duration_s = 60f;
        /// <summary>
        /// "random", "explorer" (trained RL tester), "mixed" (explorers and random bots
        /// alternating), "npc" (trained NPC model) or "npc_teacher" (scripted NPC).
        /// </summary>
        public string bot_type = "random";
        /// <summary>0 = pick from the clock. Same seed + same build = same bot decisions.</summary>
        public int seed;
        /// <summary>Game-time speed-up for faster runs (physics stays at fixed timestep).</summary>
        public float time_scale = 1f;
        /// <summary>
        /// ML-Agents training (player build started by mlagents-learn): no telemetry, no time
        /// limit, episodes of <see cref="PlaytestSession.trainingEpisodeSteps"/>; the trainer
        /// controls the time scale.
        /// </summary>
        public bool training;
        /// <summary>NPC runs: save the NPCs' demonstrations to data/demos (for BC/GAIL).</summary>
        public bool record_demos;
        /// <summary>Save first-person screenshots of up to 8 bots (shots.jsonl + shots/*.png).</summary>
        public bool screenshots;
        /// <summary>
        /// "planted": the level's fixed visual bugs (the held-out test set). "random": those are
        /// removed and random ones planted instead (training data for the visual classifier).
        /// </summary>
        public string visual_bugs = "planted";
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
        public GameObject npcPrefab;
        public Transform[] spawnPoints;
        public float killY = -10f;
        public PlaytestRequest defaults = new PlaytestRequest();
        [Tooltip("Leave Play Mode / quit the player when the run ends.")]
        public bool stopWhenDone = true;
        [Tooltip("Agent.MaxStep while training (physics steps; 4000 = 80 s of game time).")]
        public int trainingEpisodeSteps = 4000;
        /// <summary>Share of teacher decisions replaced by a random move while recording demos (DART).</summary>
        public const float DemoTeacherNoise = 0.3f;
        /// <summary>visual_bugs = "random": bugs of each visual kind planted per run.</summary>
        public const int RandomVisualBugsPerKind = 3;

        public static PlaytestSession Current { get; private set; }

        /// <summary>Set by PlayMode tests: leaving Play Mode would abort the test runner.</summary>
        public static bool SuppressStop;

        public bool IsFinished { get; private set; }
        public PlaytestRequest Request { get; private set; }
        public bool Training => Request != null && Request.training;

        void Awake() => Current = this;

        IEnumerator Start()
        {
            Request = LoadRequest();
            var recorder = GetComponent<TelemetryRecorder>();
            var isNpc = Request.bot_type == "npc" || Request.bot_type == "npc_teacher";
            var mixed = Request.bot_type == "mixed";
            var prefab = Request.bot_type == "explorer" ? explorerBotPrefab : randomBotPrefab;
            if (prefab == null || ((isNpc || mixed) && (isNpc ? npcPrefab : explorerBotPrefab) == null))
            {
                Debug.LogError($"[PlaytestAI] No prefab for bot_type '{Request.bot_type}'.");
                yield break;
            }

            UnityEngine.Random.InitState(Request.seed);
            // Before the recorder starts: it lists planted bugs and visible renderers.
            if (Request.visual_bugs == "random")
                VisualBugFactory.SpawnRandom(new System.Random(Request.seed), RandomVisualBugsPerKind, transform);
            ShotCapture shots = null;
            if (!Request.training)
            {
                Time.timeScale = Request.time_scale;
                recorder.Begin(Request.run_id, isNpc ? Request.bots * 2 : Request.bots, killY);
                if (Request.screenshots)
                {
                    shots = GetComponent<ShotCapture>();
                    if (shots == null) shots = gameObject.AddComponent<ShotCapture>();
                    shots.Begin(Path.Combine(PlaytestPaths.RunsDir, Request.run_id));
                }
            }

            for (var i = 0; i < Request.bots; i++)
            {
                // Seeded jitter (up to 1 m): without it a trained (deterministic) explorer played
                // the exact same run for every seed, and a 5-seed benchmark was really 1 sample.
                var spawn = SpawnPoint(i);
                if (!Request.training)
                    spawn += new Vector3(UnityEngine.Random.Range(-1f, 1f), 0f, UnityEngine.Random.Range(-1f, 1f));
                var botPrefab = mixed && i % 2 == 0 ? explorerBotPrefab : prefab;
                var bot = SpawnBot(botPrefab, spawn, isNpc ? $"leader_{i:00}" : $"bot_{i:00}", i);
                if (isNpc) SpawnNpc(bot, spawn + new Vector3(-2f, 0f, 0f), i);
            }

            if (Request.training) yield break; // runs until mlagents-learn closes the player

            yield return new WaitForSeconds(Request.duration_s);
            if (shots != null) shots.End();
            recorder.End(); // last: writes run_complete.json, which Python waits for
            Time.timeScale = 1f;
            IsFinished = true;
            if (stopWhenDone && !SuppressStop) Stop();
        }

        public Vector3 SpawnPoint(int i)
        {
            if (spawnPoints == null || spawnPoints.Length == 0) return Vector3.up;
            var n = spawnPoints.Length;
            return spawnPoints[i % n].position + new Vector3(i / n * 1.2f, 0f, 0f);
        }

        /// <summary>A random spawn point with up to 1 m jitter (resets agents between training episodes).</summary>
        public Vector3 RandomSpawnPoint()
        {
            // Not SpawnPoint(Random.Range(0, 1024)): its per-index offset (i / n * 1.2 m) put most
            // agents hundreds of metres outside the arena, so episodes were a fall from the sky.
            if (spawnPoints == null || spawnPoints.Length == 0) return Vector3.up;
            var p = spawnPoints[UnityEngine.Random.Range(0, spawnPoints.Length)].position;
            return p + new Vector3(UnityEngine.Random.Range(-1f, 1f), 0f, UnityEngine.Random.Range(-1f, 1f));
        }

        GameObject SpawnBot(GameObject prefab, Vector3 spawn, string name, int i)
        {
            var bot = Instantiate(prefab, spawn, Quaternion.identity);
            bot.name = name;
            var motor = bot.GetComponent<BotMotor>();
            motor.botId = name;
            motor.SetSpawn(spawn);
            var walker = bot.GetComponent<RandomWalkerBot>();
            if (walker != null) walker.seed = Request.seed * 1000 + i + 1;
            if (Request.training && bot.TryGetComponent<Agent>(out var agent)) agent.MaxStep = trainingEpisodeSteps;
            TelemetryRecorder.Instance?.Register(motor);
            var shots = GetComponent<ShotCapture>();
            if (shots != null && shots.IsRecording) shots.Register(motor);
            return bot;
        }

        void SpawnNpc(GameObject leader, Vector3 spawn, int i)
        {
            var npc = SpawnBot(npcPrefab, spawn, $"npc_{i:00}", i);
            npc.GetComponent<NpcAgent>().SetLeader(leader.GetComponent<BotMotor>());

            // "npc_teacher" and demo recording use the scripted heuristic; "npc" uses the trained
            // model assigned to the prefab (ArenaBuilder) or, while training, the trainer.
            var bp = npc.GetComponent<BehaviorParameters>();
            if (Request.bot_type == "npc_teacher" || Request.record_demos)
                bp.BehaviorType = BehaviorType.HeuristicOnly;

            if (Request.record_demos && npc.TryGetComponent<DemonstrationRecorder>(out var rec))
            {
                rec.DemonstrationDirectory = Path.Combine(PlaytestPaths.DataDir, "demos");
                rec.DemonstrationName = $"npc_teacher_dart_s{Request.seed}";
                rec.Record = true;
                // DART: off-course states with the teacher's corrections (see NpcAgent.DartMove).
                var agent = npc.GetComponent<NpcAgent>();
                agent.teacherNoise = DemoTeacherNoise;
                agent.noiseRng = new System.Random(Request.seed * 1000 + i);
            }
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
            if (req.seed == 0) req.seed = Environment.TickCount & 0x7fff;
            req.time_scale = req.time_scale <= 0f ? 1f : Mathf.Clamp(req.time_scale, 0.1f, 10f);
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
