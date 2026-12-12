using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace PlaytestAI.Editor
{
    /// <summary>
    /// Builds the standalone Windows player that ML-Agents trains against
    /// (mlagents-learn --env unity/Builds/Training/PlaytestAI.exe, see docs/npc-learning.md).
    /// A build trains much faster than the Editor: no Editor overhead, -nographics, several
    /// copies in parallel (--num-envs).
    ///
    /// CLI: Unity.exe -batchmode -quit -projectPath unity -executeMethod PlaytestAI.Editor.PlayerBuilder.BuildTrainingPlayer
    /// </summary>
    public static class PlayerBuilder
    {
        public const string OutputPath = "Builds/Training/PlaytestAI.exe";

        [MenuItem("PlaytestAI/Build Training Player")]
        public static void BuildTrainingPlayer()
        {
            ArenaBuilder.Build(); // always train on the current level-as-code

            PlayerSettings.runInBackground = true;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultScreenWidth = 640;
            PlayerSettings.defaultScreenHeight = 360;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.usePlayerLog = true;

            // "-playtestBuildPath <exe>" builds elsewhere, e.g. while another training run
            // still has the default player's files open.
            var output = PlaytestAI.PlaytestPaths.CommandLineArg("-playtestBuildPath") ?? OutputPath;
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            var options = new BuildPlayerOptions
            {
                scenes = new[] { ArenaBuilder.ScenePath },
                locationPathName = output,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None,
            };
            var report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result != BuildResult.Succeeded)
                throw new System.Exception($"[PlaytestAI] Player build failed: {report.summary.result}");
            Debug.Log($"[PlaytestAI] Training player built: {Path.GetFullPath(output)} " +
                      $"({report.summary.totalSize / (1024 * 1024)} MB)");
        }
    }
}
