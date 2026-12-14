using System.IO;
using PlaytestAI.Telemetry;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PlaytestAI.Session
{
    /// <summary>
    /// Makes any scene playtestable: when a scene loads while a playtest is requested and the
    /// scene has no <see cref="PlaytestSession"/>, one is created with the bot prefabs from
    /// Resources. Spawn points and the play area then come from the scene's geometry.
    /// Nothing happens in normal play (no pending request), so this is safe to ship in a build.
    /// </summary>
    public static class PlaytestBootstrap
    {
        // sceneLoaded fires for every scene load, including SceneManager.LoadScene in PlayMode
        // tests; RuntimeInitializeOnLoad(AfterSceneLoad) would only cover the first scene.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Register()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (!RequestPending() || Object.FindFirstObjectByType<PlaytestSession>() != null) return;
            var prefabs = Resources.Load<PlaytestPrefabs>(PlaytestPrefabs.ResourceName);
            if (prefabs == null)
            {
                Debug.LogError("[PlaytestAI] Resources/PlaytestPrefabs is missing: run PlaytestAI > Build Test Arena once.");
                return;
            }
            Create(prefabs);
            Debug.Log($"[PlaytestAI] Scene '{scene.name}' has no PlaytestSession: created one (spawns and play area from geometry).");
        }

        static bool RequestPending()
        {
#if UNITY_EDITOR
            if (File.Exists(PlaytestPaths.PendingRequestFile)) return true;
#endif
            return !string.IsNullOrEmpty(PlaytestPaths.CommandLineArg("-playtestRequest"));
        }

        /// <summary>A session object like the arena's, without spawn points.</summary>
        public static PlaytestSession Create(PlaytestPrefabs prefabs)
        {
            var go = new GameObject("PlaytestSession (auto)");
            go.AddComponent<TelemetryRecorder>().tickHz = 10f;
            var session = go.AddComponent<PlaytestSession>();
            session.randomBotPrefab = prefabs.randomBot;
            session.explorerBotPrefab = prefabs.explorerBot;
            session.npcPrefab = prefabs.npc;
            return session;
        }
    }
}
