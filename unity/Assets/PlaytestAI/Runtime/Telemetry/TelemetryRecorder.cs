using System;
using System.Collections.Generic;
using System.IO;
using PlaytestAI.BugInjection;
using UnityEngine;

namespace PlaytestAI.Telemetry
{
    /// <summary>
    /// Samples every registered <see cref="ITelemetrySource"/> at <see cref="tickHz"/> and appends
    /// records to data/runs/&lt;run_id&gt;/telemetry.jsonl. One recorder per scene.
    /// </summary>
    public class TelemetryRecorder : MonoBehaviour
    {
        public static TelemetryRecorder Instance { get; private set; }

        [Tooltip("Samples per second per bot.")]
        public float tickHz = 10f;

        readonly List<ITelemetrySource> _sources = new List<ITelemetrySource>();
        StreamWriter _writer;
        float _startTime;
        float _nextSample;

        public string RunId { get; private set; }
        public bool IsRecording => _writer != null;
        public float RunTime => Time.time - _startTime;

        void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Debug.LogWarning("[PlaytestAI] More than one TelemetryRecorder in the scene; disabling this one.");
                enabled = false;
                return;
            }
            Instance = this;
        }

        public void Register(ITelemetrySource source)
        {
            if (!_sources.Contains(source)) _sources.Add(source);
        }

        public IReadOnlyList<ITelemetrySource> Sources => _sources;

        public void Unregister(ITelemetrySource source) => _sources.Remove(source);

        public void Begin(string runId, int botCount, PlaytestAI.Session.PlayArea.Info area,
            bool botsCollide = true, IReadOnlyList<Vector3> walkable = null)
        {
            if (IsRecording) End();
            RunId = runId;
            var dir = Path.Combine(PlaytestPaths.RunsDir, runId);
            Directory.CreateDirectory(dir);
            _writer = new StreamWriter(Path.Combine(dir, "telemetry.jsonl"), false, new System.Text.UTF8Encoding(false));
            _startTime = Time.time;
            _nextSample = 0f;
            _frames = 0;

            var scene = gameObject.scene.name;
            _writer.WriteLine(TelemetryJson.Meta(runId, scene, Application.version,
                DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), tickHz, botCount, area.KillY, area.Min, area.Max,
                botsCollide));
            foreach (var bug in FindObjectsByType<PlantedBug>(FindObjectsSortMode.None))
                _writer.WriteLine(TelemetryJson.PlantedBug(bug.bugId, bug.KindName, bug.transform.position, bug.radius));
            // What the player can see. Lets analysis tell "blocked by a wall" (expected) from
            // "blocked by nothing visible" (invisible collision bug). Bots are excluded.
            var fit = new BoxFit();
            foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (!r.enabled || r.GetComponentInParent<ITelemetrySource>() != null) continue;
                _writer.WriteLine(TelemetryJson.VisibleBox(r.name, r.bounds.min, r.bounds.max, IsMoving(r),
                    IsTilted(r) || !fit.Fills(r)));
            }
            if (walkable != null && walkable.Count > 0) _writer.WriteLine(TelemetryJson.Walkable(walkable));
            Debug.Log($"[PlaytestAI] Recording run '{runId}' to {dir}");
        }

        /// <summary>Leaning by more than a few degrees: its world box says little about its shape.</summary>
        public static bool IsTilted(Renderer r)
        {
            // Any axis may be the upright one (models are often imported lying down).
            var up = 0f;
            foreach (var axis in new[] { r.transform.up, r.transform.right, r.transform.forward })
                up = Mathf.Max(up, Mathf.Abs(axis.y));
            return up < 0.996f; // cos 5 degrees
        }

        /// <summary>Marked by the game, or something physics or an animation moves (a ferry, a crate).</summary>
        public static bool IsMoving(Renderer r) =>
            r.GetComponentInParent<PlaytestAI.Mechanics.IDynamicPart>() != null ||
            r.GetComponentInParent<Rigidbody>() != null || r.GetComponentInParent<Animator>() != null;

        public void LogEvent(ITelemetrySource source, string name)
        {
            if (!IsRecording) return;
            _writer.WriteLine(TelemetryJson.Event(RunTime, source.BotId, name));
        }

        /// <summary>A game event; see <see cref="PlaytestEvents"/>.</summary>
        public void LogEvent(string botId, string name, string subject, float? value)
        {
            if (!IsRecording) return;
            _writer.WriteLine(TelemetryJson.Event(RunTime, botId, name, subject, value));
        }

        public void End()
        {
            if (_writer == null) return;
            _writer.Flush();
            _writer.Dispose();
            _writer = null;
            WriteMarker(RunId, "\"frames\":" + _frames + ",\"duration_s\":" + TelemetryJson.Num(RunTime));
            Debug.Log($"[PlaytestAI] Run '{RunId}' finished: {_frames} frames.");
        }

        /// <summary>The run broke: say why at once instead of letting the client wait for its timeout.</summary>
        public void Fail(string runId, string error)
        {
            _writer?.Dispose();
            _writer = null;
            Directory.CreateDirectory(Path.Combine(PlaytestPaths.RunsDir, runId));
            WriteMarker(runId, "\"error\":" + TelemetryJson.Str(error));
        }

        /// <summary>Marker that the run is over: the Python side waits for this file. Written to a
        /// temp file and renamed: Python polls for it and once read it half-written (empty), which
        /// crashed a benchmark.</summary>
        static void WriteMarker(string runId, string fields)
        {
            var marker = Path.Combine(PlaytestPaths.RunsDir, runId, "run_complete.json");
            var tmp = marker + ".tmp";
            File.WriteAllText(tmp, "{\"run_id\":" + TelemetryJson.Str(runId) + "," + fields + "}");
            if (File.Exists(marker)) File.Delete(marker);
            File.Move(tmp, marker);
        }

        int _frames;
        double _lastFrameAt, _realSeconds;
        int _realFrames;
        float _fps;

        /// <summary>Set by our own expensive work (screenshots): the frame says nothing about the game.</summary>
        public bool IgnoreThisFrame { get; set; }

        void Update()
        {
            // Real frame time by the wall clock: Time.unscaledDeltaTime is the simulated step in
            // fast runs. Averaged between two samples, so a slow place is charged to the bots
            // that are there now (a longer average would still show it when they have left).
            var now = Time.realtimeSinceStartupAsDouble;
            if (_lastFrameAt > 0 && !IgnoreThisFrame)
            {
                _realSeconds += now - _lastFrameAt;
                _realFrames++;
            }
            IgnoreThisFrame = false;
            _lastFrameAt = now;
        }

        void FixedUpdate()
        {
            if (!IsRecording) return;
            var t = RunTime;
            if (t < _nextSample) return;
            // Advance on a fixed grid so the effective rate stays at tickHz (no drift).
            _nextSample += 1f / tickHz;
            if (_nextSample < t) _nextSample = t + 1f / tickHz;
            if (_realFrames > 0 && _realSeconds > 0) _fps = (float)(_realFrames / _realSeconds);
            _realFrames = 0;
            _realSeconds = 0;
            foreach (var s in _sources)
            {
                _writer.WriteLine(TelemetryJson.Frame(t, s.BotId, s.Position, s.Velocity, s.Grounded, s.Input, _fps));
                _frames++;
            }
        }

        void OnDestroy()
        {
            End();
            if (Instance == this) Instance = null;
        }

        void OnApplicationQuit() => End();
    }
}
