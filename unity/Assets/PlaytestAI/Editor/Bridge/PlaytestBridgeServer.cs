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
    ///   GET  /status    {"playing":bool,"scene":str,"run_id":str|null}
    ///   POST /playtest  {"run_id":str,"bots":int,"duration_s":float,"bot_type":"random"|"explorer"}
    /// </summary>
    [InitializeOnLoad]
    public static class PlaytestBridgeServer
    {
        public const int Port = 8765;
        const string EnabledKey = "PlaytestAI.BridgeEnabled";
        const string MenuPath = "PlaytestAI/Bridge Enabled";

        static HttpListener _listener;
        static Thread _thread;
        static readonly ConcurrentQueue<Action> MainThread = new ConcurrentQueue<Action>();
        static volatile string _statusJson = "{}";

        static PlaytestBridgeServer()
        {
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
            var session = PlaytestSession.Current;
            var runId = EditorApplication.isPlaying && session != null && session.Request != null
                ? "\"" + session.Request.run_id + "\""
                : "null";
            _statusJson = "{\"playing\":" + (EditorApplication.isPlaying ? "true" : "false") +
                          ",\"scene\":\"" + EditorSceneManager.GetActiveScene().name + "\",\"run_id\":" + runId + "}";
            while (MainThread.TryDequeue(out var action)) action();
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
            req.training = false; // training runs in the standalone player, never via the bridge
                if (req == null || string.IsNullOrEmpty(req.run_id))
                {
                    Reply(ctx, 400, "{\"error\":\"run_id is required\"}");
                    return;
                }
                if (_statusJson.Contains("\"playing\":true"))
                {
                    Reply(ctx, 409, "{\"error\":\"a playtest is already running\"}");
                    return;
                }
                MainThread.Enqueue(() => StartPlaytest(req));
                Reply(ctx, 202, "{\"accepted\":true,\"run_id\":\"" + Escape(req.run_id) + "\"}");
                return;
            }
            Reply(ctx, 404, "{\"error\":\"not found\"}");
        }

        static void StartPlaytest(PlaytestRequest req)
        {
            if (EditorApplication.isPlaying) return;
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            if (EditorSceneManager.GetActiveScene().path != ArenaBuilder.ScenePath)
            {
                if (!File.Exists(ArenaBuilder.ScenePath)) ArenaBuilder.Build();
                EditorSceneManager.OpenScene(ArenaBuilder.ScenePath);
            }
            var file = PlaytestAI.PlaytestPaths.PendingRequestFile;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, JsonUtility.ToJson(req));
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
