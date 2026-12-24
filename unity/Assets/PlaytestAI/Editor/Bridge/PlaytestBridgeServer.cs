using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using PlaytestAI.Session;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace PlaytestAI.Editor.Bridge
{
    /// <summary>
    /// Local HTTP bridge so the MCP server (python/src/playtest_ai/bridge) can drive the Editor.
    /// Binds 127.0.0.1 only. Requests are handled on a background thread; anything touching
    /// Unity APIs is queued to the main thread via EditorApplication.update.
    ///
    ///   GET  /status    {"ready":bool,"playing":bool,"scene":str,"run_id":str|null,"scenes":[str]}
    ///   POST /playtest  PlaytestRequest JSON (see PlaytestSession.cs); 503 while not ready,
    ///                   400 for a scene that is not in the project ("scenes" lists them)
    ///
    /// Any scene of the project can be played: "scene" is a scene name or an Assets/ path and is
    /// only ever resolved through the AssetDatabase, never as a file system path.
    ///
    /// A freshly started Editor imports and recompiles, which reloads the domain and wipes every
    /// static field. So an accepted request is written to the pending-request file at once (not
    /// kept in memory), and Pump starts Play Mode from that file once the Editor is ready again.
    /// </summary>
    [InitializeOnLoad]
    public static class PlaytestBridgeServer
    {
        public const int Port = 8765;
        const string EnabledKey = "PlaytestAI.BridgeEnabled";
        const string MenuPath = "PlaytestAI/Bridge Enabled";

        static HttpListener _listener;
        static Thread _thread;
        static volatile string _statusJson = "{}";
        static volatile bool _ready;
        static volatile bool _playing;
        static volatile bool _broken; // the project's scripts do not compile
        static string _pendingFile; // cached on the main thread: Application.dataPath is main-thread only
        static string _dataDir;
        static bool _hasArena;
        static readonly object PendingLock = new object();
        static double _loadedAt;
        static volatile string[] _scenes = new string[0]; // project scene paths, refreshed in Pump
        // Run ids for the 409 reply, from the listener thread: the request just accepted (lost on
        // a domain reload, which resets statics), else the pending file, else the running session.
        static volatile string _acceptedRunId = "";
        static volatile string _runningRunId = "";
        static double _scenesAt = -100.0;
        const double SettleSeconds = 0.5; // Editor must be idle this long after a (re)load

        static PlaytestBridgeServer()
        {
            _pendingFile = PlaytestAI.PlaytestPaths.PendingRequestFile;
            _dataDir = PlaytestAI.PlaytestPaths.DataDir;
            _hasArena = PlaytestAI.PlaytestPaths.InPlaytestRepo(Path.GetFullPath(Path.Combine(Application.dataPath, "..")));
            _loadedAt = EditorApplication.timeSinceStartup;
            EditorApplication.update += Pump;
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            EditorApplication.quitting += Stop;
            // In batch mode the bridge is off unless "-playtestBridge" is passed: that turns a
            // headless Editor into a playtest server (CI, benchmarks, overnight runs).
            var headlessServer = Array.IndexOf(Environment.GetCommandLineArgs(), "-playtestBridge") >= 0;
            if (headlessServer || (!Application.isBatchMode && EditorPrefs.GetBool(EnabledKey, true))) Start();
        }

        [MenuItem(MenuPath)]
        static void Toggle()
        {
            var enabled = !EditorPrefs.GetBool(EnabledKey, true);
            EditorPrefs.SetBool(EnabledKey, enabled);
            if (enabled) Start(); else Stop();
        }

        [MenuItem(MenuPath, true)]
        static bool ToggleValidate()
        {
            Menu.SetChecked(MenuPath, EditorPrefs.GetBool(EnabledKey, true));
            return true;
        }

        static void Start()
        {
            if (_listener != null) return;
            try
            {
                _listener = new HttpListener();
                _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
                _listener.Start();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[PlaytestAI] Bridge could not start on port {Port}: {e.Message}");
                _listener = null;
                return;
            }
            _thread = new Thread(Serve) { IsBackground = true, Name = "PlaytestAI Bridge" };
            _thread.Start();
            Debug.Log($"[PlaytestAI] Bridge listening on http://127.0.0.1:{Port}/");
        }

        static void Stop()
        {
            if (_listener == null) return;
            try { _listener.Stop(); _listener.Close(); } catch (ObjectDisposedException) { }
            _listener = null;
        }

        static void Pump()
        {
            var busy = EditorApplication.isCompiling || EditorApplication.isUpdating ||
                       EditorApplication.isPlayingOrWillChangePlaymode;
            if (busy) _loadedAt = EditorApplication.timeSinceStartup;
            _playing = EditorApplication.isPlayingOrWillChangePlaymode;
            _broken = !busy && EditorUtility.scriptCompilationFailed;
            // Not ready before the scene list is read: every request would be an unknown scene.
            _ready = _listener != null && !busy && _scenesAt > 0.0 && EditorApplication.timeSinceStartup - _loadedAt > SettleSeconds;

            if ((_scenesAt <= 0.0 || EditorApplication.timeSinceStartup - _scenesAt > 5.0) && !busy)
            {
                _scenes = AssetDatabase.FindAssets("t:Scene", new[] { "Assets" })
                    .Select(AssetDatabase.GUIDToAssetPath).OrderBy(p => p, StringComparer.Ordinal).ToArray();
                _scenesAt = EditorApplication.timeSinceStartup;
            }

            var session = PlaytestSession.Current;
            _runningRunId = EditorApplication.isPlaying && session != null && session.Request != null
                ? session.Request.run_id
                : "";
            var runId = _runningRunId != "" ? "\"" + Escape(_runningRunId) + "\"" : "null";
            _statusJson = "{\"ready\":" + (_ready ? "true" : "false") +
                          ",\"playing\":" + (_playing ? "true" : "false") +
                          ",\"scene\":\"" + Escape(EditorSceneManager.GetActiveScene().name) + "\",\"run_id\":" + runId +
                          ",\"scenes\":[" + string.Join(",", _scenes.Select(p => "\"" + Escape(p) + "\"")) + "]}";

            // Start a run accepted over HTTP (possibly before a domain reload). Only when this
            // Editor is a bridge: PlayMode tests use the same file and load the scene themselves.
            if (_ready && File.Exists(_pendingFile)) StartPlaytest();
        }

        static void Serve()
        {
            while (_listener != null && _listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = _listener.GetContext(); }
                catch (Exception) { return; } // listener stopped
                try { Handle(ctx); }
                catch (Exception e) { Reply(ctx, 500, "{\"error\":\"" + Escape(e.Message) + "\"}"); }
            }
        }

        static void Handle(HttpListenerContext ctx)
        {
            var path = ctx.Request.Url.AbsolutePath;
            var method = ctx.Request.HttpMethod;
            if (method == "GET" && path == "/status")
            {
                Reply(ctx, 200, _statusJson);
                return;
            }
            if (method == "POST" && path == "/playtest")
            {
                string body;
                using (var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8)) body = reader.ReadToEnd();
                var req = JsonUtility.FromJson<PlaytestRequest>(body);
                if (req == null || string.IsNullOrEmpty(req.run_id))
                {
                    Reply(ctx, 400, "{\"error\":\"run_id is required\"}");
                    return;
                }
                if (_broken) // Unity refuses Play Mode then, and the client would wait for nothing
                {
                    Reply(ctx, 400, "{\"error\":\"the project's scripts do not compile: fix the errors in Unity's console first\"}");
                    return;
                }
                req.training = false; // training runs in the standalone player, never via the bridge
                lock (PendingLock)
                {
                    if (_playing || File.Exists(_pendingFile))
                    {
                        // run_id of the accepted run: a client whose 202 was lost (domain reload)
                        // sends again and recognises its own run here.
                        Reply(ctx, 409, "{\"error\":\"a playtest is already running\",\"run_id\":\"" + Escape(BusyRunId()) + "\"}");
                        return;
                    }
                    if (!_ready)
                    {
                        Reply(ctx, 503, "{\"error\":\"editor is busy (importing, compiling or starting); retry\"}");
                        return;
                    }
                    // Only now: until the Editor is ready the scene list is empty, and a request sent
                    // right after a run was refused as "unknown scene".
                    var problem = RequestProblem(req, _scenes, _dataDir, _hasArena);
                    if (problem != null)
                    {
                        Reply(ctx, 400, "{\"error\":\"" + Escape(problem) + "\"}");
                        return;
                    }
                    // Reply BEFORE the main thread can see the request: it enters Play Mode, which
                    // reloads the domain and closes this listener. With the request file written
                    // first, a scene switch made that race visible (client got "connection
                    // aborted" for an accepted run). Write aside, reply, then publish by rename.
                    Directory.CreateDirectory(Path.GetDirectoryName(_pendingFile));
                    var staged = _pendingFile + ".new";
                    File.WriteAllText(staged, JsonUtility.ToJson(req));
                    _acceptedRunId = req.run_id;
                    Reply(ctx, 202, "{\"accepted\":true,\"run_id\":\"" + Escape(req.run_id) + "\"}");
                    File.Move(staged, _pendingFile);
                }
                return;
            }
            Reply(ctx, 404, "{\"error\":\"not found\"}");
        }

        /// <summary>Main thread. PlaytestSession reads and deletes the pending file on Start.</summary>
        static void StartPlaytest()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                File.Delete(_pendingFile); // user cancelled: drop the request
                return;
            }
            var req = JsonUtility.FromJson<PlaytestRequest>(File.ReadAllText(_pendingFile));
            var path = ResolveScene(req.scene, _scenes);
            if (path == null)
            {
                Debug.LogError($"[PlaytestAI] Unknown scene '{req.scene}': request dropped.");
                File.Delete(_pendingFile);
                return;
            }
            if (path == ArenaBuilder.ScenePath && !File.Exists(path)) ArenaBuilder.Build();
            if (EditorSceneManager.GetActiveScene().path != path) EditorSceneManager.OpenScene(path);
            _ready = false;
            _playing = true;
            EditorApplication.isPlaying = true;
        }

        static string BusyRunId()
        {
            if (_acceptedRunId != "") return _acceptedRunId;
            try
            {
                if (File.Exists(_pendingFile))
                    return JsonUtility.FromJson<PlaytestRequest>(File.ReadAllText(_pendingFile)).run_id ?? "";
            }
            catch (IOException) { } // being deleted by the main thread right now
            return _runningRunId;
        }

        /// <summary>Why this project cannot run the request, in words the client can act on; null = fine.</summary>
        public static string RequestProblem(PlaytestRequest req, string[] scenes, string dataDir, bool hasArena)
        {
            if (string.IsNullOrEmpty(req.scene) && !hasArena)
                return "scene is required: this project has no test arena. Scenes: " + string.Join(", ", scenes);
            if (ResolveScene(req.scene, scenes) == null)
                return $"unknown scene '{req.scene}'. Scenes: " + string.Join(", ", scenes);
            if (!string.IsNullOrEmpty(req.data_dir) && !SameFolder(req.data_dir, dataDir))
                return $"this Unity project records to '{dataDir}', but the client reads '{req.data_dir}': " +
                       $"set PLAYTEST_DATA_DIR={dataDir} for the MCP server";
            return null;
        }

        static bool SameFolder(string a, string b)
        {
            string Norm(string p) => Path.GetFullPath(p).Replace('\\', '/').TrimEnd('/');
            return string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// "" = the test arena; otherwise an exact Assets/ path from <paramref name="scenes"/>, or a
        /// scene name that matches exactly one of them. Null if unknown or ambiguous.
        /// </summary>
        public static string ResolveScene(string scene, string[] scenes)
        {
            if (string.IsNullOrEmpty(scene)) return ArenaBuilder.ScenePath;
            if (scenes.Contains(scene)) return scene;
            var byName = scenes.Where(p => Path.GetFileNameWithoutExtension(p) == scene).ToArray();
            return byName.Length == 1 ? byName[0] : null;
        }

        static void Reply(HttpListenerContext ctx, int status, string json)
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "application/json";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.OutputStream.Close();
        }

        static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }
}
