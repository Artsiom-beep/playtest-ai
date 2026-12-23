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
        /// <summary>
        /// Game-time speed-up (physics stays at its fixed timestep). 0 = as fast as this machine
        /// can: every frame advances the game by exactly one physics step, however short the frame
        /// really was. The game sees a steady 50 fps, so nothing breaks at high speed, a heavy game
        /// simply gets less speed-up, and the same seed gives the same run.
        /// </summary>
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
        /// <summary>Scene to play (name or Assets/ path); "" = the test arena. Read by the bridge.</summary>
        public string scene = "";
        /// <summary>Folder the client reads runs from; "" = not checked. The bridge refuses a run
        /// that would be recorded somewhere else: the client would wait for it forever.</summary>
        public string data_dir = "";
        /// <summary>Mutation testing: random gameplay bugs of each kind to plant (BugInjector).</summary>
        public int inject_bugs;
        /// <summary>What players do in this scene; a share of the walkers follows these goals.</summary>
        public List<PlaytestGoal> goals = new List<PlaytestGoal>();
        /// <summary>Not all by default: goals lead to what the agent thought of, wandering to the rest.</summary>
        public float goal_share = 0.5f;
        /// <summary>Test only this part of the level: bots start and wander around objects of this
        /// kind ("" = everywhere). Goals may lead out of it.</summary>
        public string around = "";
        public float around_m = 15f;
        /// <summary>Named parts of the level: "entered:name" is logged when a bot comes in.</summary>
        public List<PlaytestPlace> places = new List<PlaytestPlace>();
        /// <summary>Kinds of objects routes keep away from (lava).</summary>
        public List<string> avoid = new List<string>();
        /// <summary>Who walks along routes: 0 = nobody, 1 = bots with goals, 2 = also every second
        /// wandering bot. The rest walks straight at things and bumps into them.</summary>
        public int routes = 1;
        /// <summary>false = PlaytestAI's own capsule even if the game's player has a PlayerBody.</summary>
        public bool game_player = true;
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
        [Tooltip("Optional. Empty: spawns are found on the scene's walkable floor (SpawnFinder).")]
        public Transform[] spawnPoints;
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
        public PlayArea.Info Area { get; private set; }

        readonly List<Vector3> _spawns = new List<Vector3>();
        // Scene without spawn points: walk targets, all walkable floor, bugs included (bots must
        // not avoid what they are testing; spawns do keep away from bugs).
        List<Vector3> _walkTargets;
        readonly RouteFinder _routes = new RouteFinder();
        PlayerBody _playerTemplate;
        GameGuard _guard;
        int _wanderers;
        readonly Dictionary<Transform, int> _goalVisits = new Dictionary<Transform, int>();

        void Awake() => Current = this;

        /// <summary>An exception inside a coroutine only stops it: nobody would end the run.</summary>
        IEnumerator Start()
        {
            Request = LoadRequest();
            var run = Play();
            while (true)
            {
                try
                {
                    if (!run.MoveNext()) yield break;
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    if (!Request.training) Fail($"{e.GetType().Name}: {e.Message}");
                    yield break;
                }
                yield return run.Current;
            }
        }

        void Fail(string error)
        {
            GetComponent<TelemetryRecorder>().Fail(Request.run_id, error);
            ResetSpeed();
            IsFinished = true;
            if (stopWhenDone && !SuppressStop) Stop();
        }

        IEnumerator Play()
        {
            var recorder = GetComponent<TelemetryRecorder>();
            var isNpc = Request.bot_type == "npc" || Request.bot_type == "npc_teacher";
            var mixed = Request.bot_type == "mixed";
            var prefab = Request.bot_type == "explorer" ? explorerBotPrefab : randomBotPrefab;
            if (prefab == null || ((isNpc || mixed) && (isNpc ? npcPrefab : explorerBotPrefab) == null))
            {
                throw new InvalidOperationException($"no prefab for bot_type '{Request.bot_type}'");
            }

            UnityEngine.Random.InitState(Request.seed);
            Area = PlayArea.Resolve();
            // Before the recorder starts: it lists planted bugs and visible renderers.
            if (Request.visual_bugs == "random")
                VisualBugFactory.SpawnRandom(new System.Random(Request.seed), RandomVisualBugsPerKind, transform);
            var explicitSpawns = new List<Vector3>();
            if (spawnPoints != null)
                foreach (var p in spawnPoints) if (p != null) explicitSpawns.Add(p.position);
            if (Request.inject_bugs > 0)
                BugInjector.InjectRandom(new System.Random(Request.seed + 7), Mathf.Min(Request.inject_bugs, 5), Area,
                    explicitSpawns, transform);
            FindSpawns(explicitSpawns);
            if (!Request.training && !isNpc)
            {
                FocusOnPart();
                if (Request.routes > 0) _routes.Build(Area, Request.avoid);
                if (Request.game_player && Request.bot_type == "random")
                    _playerTemplate = FindFirstObjectByType<PlayerBody>(FindObjectsInactive.Include);
                if (_playerTemplate != null) _playerTemplate.gameObject.SetActive(false); // bots play it
            }

            ShotCapture shots = null;
            if (!Request.training)
            {
                yield return SetSpeed(Request.time_scale);
                recorder.Begin(Request.run_id, isNpc ? Request.bots * 2 : Request.bots, Area,
                    botsCollide: isNpc, walkable: _walkTargets);
                _guard = gameObject.AddComponent<GameGuard>();
                foreach (var p in _problems)
                    recorder.LogEvent(PlaytestEvents.World, "setup_problem", p, null);
                if (Request.screenshots)
                {
                    shots = GetComponent<ShotCapture>();
                    if (shots == null) shots = gameObject.AddComponent<ShotCapture>();
                    shots.Begin(Path.Combine(PlaytestPaths.RunsDir, Request.run_id));
                }
            }

            using var errors = new ErrorWatch();
            var bodies = new List<BotBody>();
            for (var i = 0; i < Request.bots; i++)
            {
                // Seeded jitter (up to 1 m): without it a trained (deterministic) explorer played
                // the exact same run for every seed, and a 5-seed benchmark was really 1 sample.
                var spawn = SpawnPoint(i);
                if (!Request.training)
                    spawn = SpawnFinder.Jitter(spawn, new Vector3(UnityEngine.Random.Range(-1f, 1f), 0f,
                        UnityEngine.Random.Range(-1f, 1f)));
                var botPrefab = mixed && i % 2 == 0 ? explorerBotPrefab : prefab;
                var bot = SpawnBot(botPrefab, spawn, isNpc ? $"leader_{i:00}" : $"bot_{i:00}", i);
                bodies.Add(bot.GetComponent<BotBody>());
                if (isNpc) SpawnNpc(bot, spawn + new Vector3(-2f, 0f, 0f), i);
            }
            // Companions and trainees learned with collisions; they stay as they were.
            if (!isNpc && !Request.training) BotBody.IgnoreEachOther(bodies);

            if (Request.training) yield break; // runs until mlagents-learn closes the player
            if (_playerTemplate != null) recorder.LogEvent(PlaytestEvents.World, "bot_body", _playerTemplate.name, null);
            if (Request.places != null && Request.places.Count > 0)
                gameObject.AddComponent<PlaceWatch>().Begin(Request.places, recorder.Sources);

            yield return new WaitForSeconds(Request.duration_s);
            if (shots != null) shots.End();
            foreach (var empty in SceneCheck.EmptyReferences(recorder.Sources))
                recorder.LogEvent(PlaytestEvents.World, "empty_reference", empty, null);
            Destroy(_guard); // the game may load scenes again
            recorder.End(); // last: writes run_complete.json, which Python waits for
            ResetSpeed();
            IsFinished = true;
            if (stopWhenDone && !SuppressStop) Stop();
        }

        int _vSync = -1, _targetFps;

        IEnumerator SetSpeed(float scale)
        {
            if (scale > 0f)
            {
                Time.timeScale = scale;
                yield break;
            }
            Time.timeScale = 1f;
            // The display must not slow the run down.
            _vSync = QualitySettings.vSyncCount;
            _targetFps = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            // Loading the scene took a random time, so frames lie at a random point between two
            // physics steps. One longer or shorter frame puts them in the middle: exactly one step
            // per frame from here on, and the same run every time.
            var step = Time.fixedDeltaTime;
            Time.captureDeltaTime = 1.5f * step - (Time.time - Time.fixedTime);
            yield return null;
            Time.captureDeltaTime = step;
        }

        void ResetSpeed()
        {
            Time.timeScale = 1f;
            Time.captureDeltaTime = 0f;
            if (_vSync < 0) return;
            QualitySettings.vSyncCount = _vSync;
            Application.targetFrameRate = _targetFps;
            _vSync = -1;
        }

        void OnDestroy() // also when Play Mode is stopped by hand
        {
            ResetSpeed();
            _routes.Remove();
        }

        /// <summary>What this run could not do as asked, or leaves out. Goes into the telemetry:
        /// the agent does not read Unity's log.</summary>
        readonly List<string> _problems = new List<string>();
        System.Func<Vector3, bool> _near; // the part of the level this run is about; null = all

        void Problem(string text)
        {
            _problems.Add(text);
            Debug.LogWarning("[PlaytestAI] " + text);
        }

        /// <summary>Keep the starts and walk targets near the objects the agent asked for.</summary>
        void FocusOnPart()
        {
            if (string.IsNullOrEmpty(Request.around)) return;
            var centres = GoalPlan.Find(Request.around);
            bool Near(Vector3 p)
            {
                foreach (var c in centres)
                    if (new Vector2(p.x - c.position.x, p.z - c.position.z).magnitude <= Request.around_m) return true;
                return false;
            }
            _problems.Clear(); // about parts of the level this run is not about
            var targets = (_walkTargets ?? SpawnFinder.Walkable(Area, forSpawns: false)).FindAll(Near);
            var starts = SpawnFinder.Walkable(Area).FindAll(Near);
            if (targets.Count == 0 || starts.Count == 0)
            {
                // Not on the main part of the level: another island, another planet.
                targets = SpawnFinder.Walkable(Area, false, Near).FindAll(Near);
                starts = SpawnFinder.Walkable(Area, true, Near).FindAll(Near);
            }
            if (targets.Count == 0 || starts.Count == 0)
            {
                Problem($"around '{Request.around}': " + (centres.Count == 0 ? "no such object" : "no walkable floor there") +
                        ", the bots played the whole level");
                return;
            }
            _near = Near;
            _walkTargets = targets;
            LevelGeometry.Shuffle(starts, new System.Random(Request.seed));
            _spawns.Clear();
            _spawns.AddRange(starts);
        }

        /// <summary>Many games know the player by its tag and layer: look like it.</summary>
        static void LookLikeThePlayer(GameObject bot)
        {
            var player = GameObject.FindWithTag("Player");
            if (player != null && player.GetComponentInParent<ITelemetrySource>() == null)
                foreach (var t in bot.GetComponentsInChildren<Transform>()) t.gameObject.layer = player.layer;
            bot.tag = "Player";
        }

        /// <summary>
        /// The scene's spawn points if it has some (the arena), otherwise walkable floor found by
        /// <see cref="SpawnFinder"/>, shuffled with the run's seed so that bots start spread over
        /// the level (the finder lists them row by row).
        /// </summary>
        void FindSpawns(List<Vector3> explicitSpawns)
        {
            _spawns.Clear();
            if (explicitSpawns.Count > 0)
            {
                _spawns.AddRange(explicitSpawns);
                return;
            }
            var others = new List<List<Vector3>>();
            _walkTargets = SpawnFinder.Walkable(Area, forSpawns: false, others: others);
            foreach (var part in others)
            {
                var middle = part[part.Count / 2];
                Problem($"a separate part of the level near x {middle.x:0}, z {middle.z:0} (about " +
                        $"{part.Count * SpawnFinder.Step * SpawnFinder.Step:0} m2) is not connected by floor: no bot " +
                        "starts there; test it with 'around' an object there");
            }
            var found = SpawnFinder.Walkable(Area);
            LevelGeometry.Shuffle(found, new System.Random(Request.seed));
            _spawns.AddRange(found);
            if (_spawns.Count == 0)
                Problem("no walkable floor found: bots start at the origin. Is the level built at runtime, or has it no colliders?");
            Debug.Log($"[PlaytestAI] {found.Count} walkable spawn spots found in the scene.");
        }

        /// <summary>Before Start (tests): the inspector's spawn points.</summary>
        List<Vector3> Spawns()
        {
            if (_spawns.Count == 0 && spawnPoints != null)
                foreach (var p in spawnPoints) if (p != null) _spawns.Add(p.position);
            return _spawns;
        }

        public Vector3 SpawnPoint(int i)
        {
            if (Spawns().Count == 0) return Vector3.up;
            var n = _spawns.Count;
            return _spawns[i % n] + new Vector3(i / n * 1.2f, 0f, 0f);
        }

        /// <summary>A random spawn point with up to 1 m jitter (resets agents between training episodes).</summary>
        public Vector3 RandomSpawnPoint()
        {
            // Not SpawnPoint(Random.Range(0, 1024)): its per-index offset (i / n * 1.2 m) put most
            // agents hundreds of metres outside the arena, so episodes were a fall from the sky.
            if (Spawns().Count == 0) return Vector3.up;
            var p = _spawns[UnityEngine.Random.Range(0, _spawns.Count)];
            return p + new Vector3(UnityEngine.Random.Range(-1f, 1f), 0f, UnityEngine.Random.Range(-1f, 1f));
        }

        GameObject SpawnBot(GameObject prefab, Vector3 spawn, string name, int i)
        {
            GameObject bot;
            if (_playerTemplate != null)
            {
                bot = PlayerBody.Copy(_playerTemplate, spawn, name).gameObject;
                bot.AddComponent<RandomWalkerBot>();
            }
            else
            {
                bot = Instantiate(prefab, spawn, Quaternion.identity);
                bot.name = name;
                LookLikeThePlayer(bot);
            }
            var motor = bot.GetComponent<BotBody>();
            motor.botId = name;
            motor.SetSpawn(spawn);
            motor.respawnY = Area.KillY - 20f; // well under kill_y, so telemetry sees the fall
            var actions = FindFirstObjectByType<PlaytestActions>();
            motor.canDash = actions != null && actions.dash;
            var walker = bot.GetComponent<RandomWalkerBot>();
            if (walker != null)
            {
                walker.seed = Request.seed * 1000 + i + 1;
                // Targets inside the play area, 1 m from its edges (arena: +-19 m as before).
                var size = Area.Max - Area.Min - new Vector2(2f, 2f);
                var centre = (Area.Min + Area.Max) / 2f;
                walker.arena = new Bounds(new Vector3(centre.x, 0f, centre.y), new Vector3(size.x, 10f, size.y));
                if (_walkTargets != null) walker.targets = _walkTargets; // walk only to reachable floor
                walker.useInteractables = actions != null && actions.interact;
                // Spread evenly: with a share of 0.5, bots 1, 3, 5...
                var share = Request.goals != null && Request.goals.Count > 0 ? Mathf.Clamp01(Request.goal_share) : 0f;
                var hasGoals = Mathf.FloorToInt((i + 1) * share) > Mathf.FloorToInt(i * share);
                if (hasGoals)
                {
                    walker.goals = Request.goals;
                    walker.goalVisits = _goalVisits;
                    walker.goalsNear = _near;
                }
                if (_routes.Ready && (hasGoals ? Request.routes >= 1 : Request.routes >= 2 && _wanderers++ % 2 == 1))
                    walker.routes = _routes;
            }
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
            if (req.time_scale != 0f) req.time_scale = Mathf.Clamp(req.time_scale, 0.1f, 10f);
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
