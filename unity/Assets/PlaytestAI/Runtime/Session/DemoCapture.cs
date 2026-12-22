using System.IO;
using PlaytestAI.Telemetry;
using UnityEngine;

namespace PlaytestAI.Session
{
    /// <summary>
    /// Films a run from the scene's main camera for the README. Off unless Unity is started with
    /// "-demoCapture &lt;seconds&gt;"; then the first seconds of every run are written to
    /// data/runs/&lt;run_id&gt;/demo/ as numbered JPGs, plus camera.json, with which
    /// python/scripts/make_demo_gif.py draws the detectors' findings at the right place.
    /// </summary>
    public class DemoCapture : MonoBehaviour
    {
        const int Width = 960, Height = 540, Fps = 12;

        float _seconds, _next;
        int _frame;
        string _dir;
        Camera _cam;
        RenderTexture _rt;
        Texture2D _tex;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            var arg = PlaytestPaths.CommandLineArg("-demoCapture");
            if (!float.TryParse(arg, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var seconds)) return;
            new GameObject("DemoCapture").AddComponent<DemoCapture>()._seconds = seconds;
        }

        void LateUpdate()
        {
            var recorder = TelemetryRecorder.Instance;
            if (recorder == null || !recorder.IsRecording || PlaytestSession.Current == null || Camera.main == null) return;
            if (_dir == null) Begin();
            var t = recorder.RunTime;
            if (t < _next || t > _seconds) return;
            _next += 1f / Fps;

            _cam.Render();
            var previous = RenderTexture.active;
            RenderTexture.active = _rt;
            _tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
            RenderTexture.active = previous;
            File.WriteAllBytes(Path.Combine(_dir, $"{_frame++:0000}.jpg"), _tex.EncodeToJPG(92));
        }

        void Begin()
        {
            _dir = Path.Combine(PlaytestPaths.RunsDir, PlaytestSession.Current.Request.run_id, "demo");
            Directory.CreateDirectory(_dir);
            _cam = gameObject.AddComponent<Camera>();
            _cam.CopyFrom(Camera.main);
            _cam.enabled = false; // rendered by hand
            _rt = new RenderTexture(Width, Height, 24) { antiAliasing = 4 };
            _cam.targetTexture = _rt;
            _cam.aspect = (float)Width / Height;
            _tex = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            // World point -> clip space, row by row.
            var m = _cam.projectionMatrix * _cam.worldToCameraMatrix;
            var values = new string[16];
            for (var i = 0; i < 16; i++) values[i] = TelemetryJson.Num(m[i / 4, i % 4]);
            File.WriteAllText(Path.Combine(_dir, "camera.json"),
                $"{{\"width\":{Width},\"height\":{Height},\"fps\":{Fps},\"world_to_clip\":[{string.Join(",", values)}]}}");
        }

        void OnDestroy()
        {
            if (_rt != null) _rt.Release();
        }
    }
}
