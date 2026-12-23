using System.Collections.Generic;
using PlaytestAI.Telemetry;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PlaytestAI.Session
{
    /// <summary>
    /// Keeps a run going in a game made for one player: such games pause themselves (a menu) or
    /// load a scene when somebody dies or wins, which would end the run for all bots. Neither is a
    /// bug, so both are written down as "setup_problem": the agent has to know that this was not
    /// played on. Lives only while a run is recorded.
    /// </summary>
    public class GameGuard : MonoBehaviour
    {
        /// <summary>Real seconds. Shorter stops are effects (a hit stop), not a menu.</summary>
        const float PauseSeconds = 1f;

        readonly HashSet<string> _told = new HashSet<string>();
        SceneManagerAPI _before;
        float _speed = 1f;
        float _pausedAt = -1f;

        void OnEnable()
        {
            _before = SceneManagerAPI.overrideAPI;
            SceneManagerAPI.overrideAPI = new KeepScene(this);
        }

        void OnDisable() => SceneManagerAPI.overrideAPI = _before;

        void Update()
        {
            if (Time.timeScale > 0f)
            {
                _speed = Time.timeScale;
                _pausedAt = -1f;
                return;
            }
            var now = Time.realtimeSinceStartup;
            if (_pausedAt < 0f) _pausedAt = now;
            if (now - _pausedAt < PauseSeconds) return;
            Time.timeScale = _speed;
            _pausedAt = -1f;
            Tell("the game paused itself (Time.timeScale = 0, a menu?): the run went on without the pause");
        }

        void Tell(string text)
        {
            if (!_told.Add(text)) return;
            Debug.LogWarning("[PlaytestAI] " + text);
            TelemetryRecorder.Instance?.LogEvent(PlaytestEvents.World, "setup_problem", text, null);
        }

        class KeepScene : SceneManagerAPI
        {
            readonly GameGuard _guard;
            public KeepScene(GameGuard guard) => _guard = guard;

            protected override AsyncOperation LoadSceneAsyncByNameOrIndex(string sceneName, int sceneBuildIndex,
                LoadSceneParameters parameters, bool mustCompleteNextFrame)
            {
                if (parameters.loadSceneMode == LoadSceneMode.Additive)
                    return base.LoadSceneAsyncByNameOrIndex(sceneName, sceneBuildIndex, parameters, mustCompleteNextFrame);
                var name = string.IsNullOrEmpty(sceneName) ? $"number {sceneBuildIndex}" : $"'{sceneName}'";
                _guard.Tell($"the game wanted to load scene {name} (somebody died, won or left?): this scene was kept");
                return null;
            }
        }
    }
}
