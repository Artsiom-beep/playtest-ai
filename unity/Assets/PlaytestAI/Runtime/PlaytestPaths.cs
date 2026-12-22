using System;
using System.IO;
using UnityEngine;

namespace PlaytestAI
{
    /// <summary>
    /// Where telemetry goes. In this repository: &lt;repo&gt;/data (next to unity/ and python/).
    /// In any other game that uses the package: &lt;project&gt;/PlaytestData; the MCP server has to
    /// read the same folder (environment variable PLAYTEST_DATA_DIR).
    /// "-playtestDataDir &lt;path&gt;" on the command line overrides both (needed in a player build).
    /// </summary>
    public static class PlaytestPaths
    {
        public static string DataDir
        {
            get
            {
                var arg = CommandLineArg("-playtestDataDir");
                if (!string.IsNullOrEmpty(arg)) return arg;
                return DataDirOf(Path.GetFullPath(Path.Combine(Application.dataPath, "..")));
            }
        }

        /// <summary>Default data folder of the Unity project at <paramref name="projectDir"/>.</summary>
        public static string DataDirOf(string projectDir) => InPlaytestRepo(projectDir)
            ? Path.GetFullPath(Path.Combine(projectDir, "..", "data"))
            : Path.Combine(projectDir, "PlaytestData");

        /// <summary>Is this the PlaytestAI repository itself (it has the test arena)?</summary>
        public static bool InPlaytestRepo(string projectDir) =>
            Directory.Exists(Path.Combine(projectDir, "..", "python", "src", "playtest_ai"));

        public static string RunsDir => Path.Combine(DataDir, "runs");

        /// <summary>Request file the Editor bridge writes before entering Play Mode.</summary>
        public static string PendingRequestFile =>
            Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library", "PlaytestAI", "pending_request.json"));

        public static string CommandLineArg(string name)
        {
            var args = Environment.GetCommandLineArgs();
            for (var i = 0; i < args.Length - 1; i++)
                if (args[i] == name) return args[i + 1];
            return null;
        }
    }
}
