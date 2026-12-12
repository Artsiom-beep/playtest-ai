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

        public void Unregister(ITelemetrySource source) => _sources.Remove(source);

        public void Begin(string runId, int botCount, float killY)
        {
            if (IsRecording) End();
            RunId = runId;
            var dir = Path.Combine(PlaytestPaths.RunsDir, runId);
            Directory.CreateDirectory(dir);
            _writer = new StreamWriter(Path.Combine(dir, "telemetry.jsonl"), false, new System.Text.UTF8Encoding(false));
            _startTime = Time.time;
            _nextSample = 0f;

            var scene = gameObject.scene.name;
            _writer.WriteLine(TelemetryJson.Meta(runId, scene, Application.version,
                DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), tickHz, botCount, killY));
            foreach (var bug in FindObjectsByType<PlantedBug>(FindObjectsSortMode.None))
                _writer.WriteLine(TelemetryJson.PlantedBug(bug.bugId, bug.KindName, bug.transform.position, bug.radius));
            Debug.Log($"[PlaytestAI] Recording run '{runId}' to {dir}");
        }

        public void LogEvent(ITelemetrySource source, string name)
        {
            if (!IsRecording) return;
            _writer.WriteLine(TelemetryJson.Event(RunTime, source.BotId, name));
        }

        public void End()
        {
            if (_writer == null) return;
            _writer.Flush();
            _writer.Dispose();
            _writer = null;
            Debug.Log($"[PlaytestAI] Run '{RunId}' finished.");
        }

        void FixedUpdate()
        {
            if (!IsRecording) return;
            var t = RunTime;
            if (t < _nextSample) return;
            _nextSample = t + 1f / tickHz;
            var fps = Time.smoothDeltaTime > 0 ? 1f / Time.smoothDeltaTime : 0f;
            foreach (var s in _sources)
                _writer.WriteLine(TelemetryJson.Frame(t, s.BotId, s.Position, s.Velocity, s.Grounded, s.Input, fps));
        }

        void OnDestroy()
        {
            End();
            if (Instance == this) Instance = null;
        }

        void OnApplicationQuit() => End();
    }
}
