using System.Collections.Generic;
using System.IO;
using PlaytestAI.BugInjection;
using PlaytestAI.Movement;
using UnityEngine;

namespace PlaytestAI.Telemetry
{
    /// <summary>
    /// First-person screenshots for the visual bug classifier. Every <see cref="intervalS"/> of run
    /// time, renders what each registered bot looks at (eye height, facing where it moves, tilted
    /// down) into a small PNG, and writes one line per shot to data/runs/&lt;run_id&gt;/shots.jsonl:
    /// camera pose, the 3D point behind each grid cell (from a ray cast, like a depth buffer), and
    /// the ground-truth label of each cell (which planted <see cref="VisualBug"/> is drawn there).
    /// </summary>
    public class ShotCapture : MonoBehaviour
    {
        public const string ShotsFile = "shots.jsonl";

        [Tooltip("Image width and height in pixels.")] public int size = 128;
        [Tooltip("Cells per side; the classifier works on size/grid pixel patches.")] public int grid = 8;
        public float fov = 70f;
        [Tooltip("Degrees below the horizon.")] public float pitch = 15f;
        [Tooltip("Eye height above the bot's centre (capsule centre is 1 m above the feet).")]
        public float eyeHeight = 0.6f;
        public float intervalS = 1f;
        public int maxBots = 8;
        public float maxRayDistance = 60f;

        readonly List<BotMotor> _bots = new List<BotMotor>();
        readonly Dictionary<BotMotor, float> _yaw = new Dictionary<BotMotor, float>();
        Camera _cam;
        RenderTexture _rt;
        Texture2D _tex;
        StreamWriter _writer;
        string _dir;
        float _next;
        int _shots;

        public bool IsRecording => _writer != null;
        public int Shots => _shots;

        public void Begin(string runDir)
        {
            End();
            _dir = Path.Combine(runDir, "shots");
            Directory.CreateDirectory(_dir);
            _writer = new StreamWriter(Path.Combine(runDir, ShotsFile), false, new System.Text.UTF8Encoding(false));
            _next = 0f;
            _shots = 0;
            if (_cam == null)
            {
                var go = new GameObject("ShotCamera");
                go.transform.SetParent(transform, false);
                _cam = go.AddComponent<Camera>();
                _cam.enabled = false; // rendered by hand, never to the screen
                _cam.fieldOfView = fov;
                _cam.nearClipPlane = 0.1f;
                _rt = new RenderTexture(size, size, 24);
                _cam.targetTexture = _rt;
                _tex = new Texture2D(size, size, TextureFormat.RGB24, false);
            }
        }

        public void Register(BotMotor bot)
        {
            if (_bots.Count < maxBots && !_bots.Contains(bot)) _bots.Add(bot);
        }

        public void End()
        {
            if (_writer == null) return;
            _writer.Flush();
            _writer.Dispose();
            _writer = null;
            Debug.Log($"[PlaytestAI] {_shots} screenshots written to {_dir}");
        }

        void LateUpdate()
        {
            if (_writer == null || TelemetryRecorder.Instance == null) return;
            var t = TelemetryRecorder.Instance.RunTime;
            if (t < _next) return;
            _next += intervalS;
            if (_next < t) _next = t + intervalS;
            TelemetryRecorder.Instance.IgnoreThisFrame = true;
            var bugs = FindObjectsByType<VisualBug>(FindObjectsSortMode.None);
            foreach (var bot in _bots)
                if (bot != null) Capture(bot, t, bugs);
        }

        void Capture(BotMotor bot, float t, VisualBug[] bugs)
        {
            var v = bot.Velocity;
            if (!_yaw.TryGetValue(bot, out var yaw)) yaw = 0f;
            if (new Vector2(v.x, v.z).sqrMagnitude > 0.25f) yaw = Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg;
            _yaw[bot] = yaw;

            var camPos = bot.transform.position + Vector3.up * eyeHeight;
            _cam.transform.SetPositionAndRotation(camPos, Quaternion.Euler(pitch, yaw, 0f));
            _cam.Render();
            var previous = RenderTexture.active;
            RenderTexture.active = _rt;
            _tex.ReadPixels(new Rect(0, 0, size, size), 0, 0);
            _tex.Apply();
            RenderTexture.active = previous;

            var file = $"shots/{bot.name}_{_shots:000000}.png";
            File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(_dir), file), _tex.EncodeToPNG());

            var n = grid * grid;
            var hits = new Vector3?[n];
            var near = new Vector3?[n];
            var labels = new string[n];
            var votes = new Dictionary<string, int>();
            for (var row = 0; row < grid; row++)
            for (var col = 0; col < grid; col++)
            {
                var i = row * grid + col;
                // Centre ray: the cell's geometry (a pit shows as a deep hit point).
                hits[i] = Cast(col + 0.5f, row + 0.5f, out _);
                // Sub-rays: the nearest point (a small crate in front of a wall) and the label,
                // which needs the bug to cover a quarter of the cell, not just its centre.
                votes.Clear();
                var best = float.MaxValue;
                for (var sy = 0; sy < SubRays; sy++)
                for (var sx = 0; sx < SubRays; sx++)
                {
                    var p = Cast(col + (sx + 0.5f) / SubRays, row + (sy + 0.5f) / SubRays, out var dist);
                    if (p == null) continue;
                    if (dist < best) { best = dist; near[i] = p; }
                    var label = LabelAt(p.Value, bugs);
                    if (label.Length > 0) votes[label] = votes.TryGetValue(label, out var c) ? c + 1 : 1;
                }
                labels[i] = "";
                var top = 0;
                foreach (var kv in votes)
                    if (kv.Value > top) { top = kv.Value; labels[i] = kv.Key; }
                if (top * 4 < SubRays * SubRays) labels[i] = "";
            }
            _writer.WriteLine(TelemetryJson.Shot(t, bot.BotId, file, camPos, yaw, pitch, fov, grid, hits, near, labels));
            _shots++;
        }

        const int SubRays = 4;

        /// <summary>Ray through image point (x, y) in cell units, row 0 at the top of the PNG.</summary>
        Vector3? Cast(float x, float y, out float distance)
        {
            // Viewport y grows upwards.
            var ray = _cam.ViewportPointToRay(new Vector3(x / grid, 1f - y / grid, 0f));
            distance = 0f;
            if (!Physics.Raycast(ray, out var hit, maxRayDistance, ~0, QueryTriggerInteraction.Ignore)) return null;
            distance = hit.distance;
            return hit.point;
        }

        /// <summary>Ground truth for one cell: the planted visual bug drawn at this world point.</summary>
        public static string LabelAt(Vector3 point, IEnumerable<VisualBug> bugs)
        {
            foreach (var b in bugs)
                if (b != null && b.isActiveAndEnabled && b.Shows(point)) return PlantedBug.ToSnakeCase(b.kind);
            return "";
        }

        void OnDestroy()
        {
            End();
            if (_rt != null) _rt.Release();
        }
    }
}
