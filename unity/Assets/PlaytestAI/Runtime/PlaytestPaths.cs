using System;
using System.IO;
using UnityEngine;

namespace PlaytestAI
{
    /// <summary>
    /// Where telemetry goes. In the Editor: &lt;repo&gt;/data (next to unity/ and python/).
    /// In a player build: pass "-playtestDataDir &lt;path&gt;" on the command line.
    /// </summary>
    public static class PlaytestPaths
    {
        public static string DataDir
        {
            get
            {
                var arg = CommandLineArg("-playtestDataDir");
                if (!string.IsNullOrEmpty(arg)) return arg;
                return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "data"));
            }
        }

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
