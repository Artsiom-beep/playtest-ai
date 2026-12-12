using System;
using System.Collections.Concurrent;
using System.IO;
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
    ///   GET  /status    {"ready":bool,"playing":bool,"scene":str,"run_id":str|null}
    ///   POST /playtest  PlaytestRequest JSON (see PlaytestSession.cs); 503 while not ready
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
        static string _pendingFile; // cached on the main thread: Application.dataPath is main-thread only
        static readonly object PendingLock = new object();
        static double _loadedAt;
        const double SettleSeconds = 2.0; // Editor must be idle this long after a (re)load

        static PlaytestBridgeServer()
        {
            _pendingFile = PlaytestAI.PlaytestPaths.PendingRequestFile;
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
            _ready = _listener != null && !busy && EditorApplication.timeSinceStartup - _loadedAt > SettleSeconds;

            var session = PlaytestSession.Current;
            var runId = EditorApplication.isPlaying && session != null && session.Request != null
                ? "\"" + session.Request.run_id + "\""
                : "null";
            _statusJson = "{\"ready\":" + (_ready ? "true" : "false") +
                          ",\"playing\":" + (_playing ? "true" : "false") +
                          ",\"scene\":\"" + EditorSceneManager.GetActiveScene().name + "\",\"run_id\":" + runId + "}";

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
                req.training = false; // training runs in the standalone player, never via the bridge
                lock (PendingLock)
                {
                    if (_playing || File.Exists(_pendingFile))
                    {
                        Reply(ctx, 409, "{\"error\":\"a playtest is already running\"}");
                        return;
                    }
                    if (!_ready)
                    {
                        Reply(ctx, 503, "{\"error\":\"editor is busy (importing, compiling or starting); retry\"}");
                        return;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(_pendingFile));
                    File.WriteAllText(_pendingFile, JsonUtility.ToJson(req));
                }
                Reply(ctx, 202, "{\"accepted\":true,\"run_id\":\"" + Escape(req.run_id) + "\"}");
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
            if (EditorSceneManager.GetActiveScene().path != ArenaBuilder.ScenePath)
            {
                if (!File.Exists(ArenaBuilder.ScenePath)) ArenaBuilder.Build();
                EditorSceneManager.OpenScene(ArenaBuilder.ScenePath);
            }
            _ready = false;
            _playing = true;
            EditorApplication.isPlaying = true;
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
