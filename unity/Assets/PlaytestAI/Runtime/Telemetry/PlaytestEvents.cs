using UnityEngine;

namespace PlaytestAI.Telemetry
{
    /// <summary>
    /// The one call a game adds to its mechanics so playtests can check them:
    /// <c>PlaytestEvents.Log(player, "door_opened", "Door_A")</c>. Movement telemetry cannot tell
    /// that a door did not open or a key was not spent; these events can, checked against rules
    /// (python: analysis/mechanics.py, MCP tool check_rules).
    /// Does nothing when no playtest is recording, so it can stay in the shipped game.
    /// </summary>
    public static class PlaytestEvents
    {
        /// <summary>Bot id used for events not caused by a character (a door closing on a timer).</summary>
        public const string World = "world";

        /// <summary>Raised for every logged event of a character (actor, name): goal bots wait for
        /// what the game says happened.</summary>
        internal static event System.Action<GameObject, string> Logged;

        /// <summary>Tell the playtest that the game itself moved a character (portal, checkpoint).
        /// Without it the jump looks like walking through the walls in between.</summary>
        public static void Teleported(GameObject actor) => Log(actor, "teleport");

        /// <summary>The character no longer does what its player wants: dead, stunned, in a
        /// cutscene. Until <see cref="ControlBack"/> the detectors ignore how it moves, so a body
        /// that sinks into a swamp is not reported as a hole in the floor.</summary>
        public static void ControlLost(GameObject actor) => Log(actor, "control_lost");

        public static void ControlBack(GameObject actor) => Log(actor, "control_back");

        /// <param name="actor">Who caused it (a bot or the player); null = the world.</param>
        /// <param name="name">What happened, snake_case: lever_pulled, door_opened, key_picked.</param>
        /// <param name="subject">Which object (its name), so rules can follow one door.</param>
        /// <param name="value">A number after the event, e.g. the actor's key count.</param>
        public static void Log(GameObject actor, string name, string subject = null, float? value = null)
        {
            var recorder = TelemetryRecorder.Instance;
            if (recorder == null || !recorder.IsRecording) return;
            var source = actor != null ? actor.GetComponentInParent<ITelemetrySource>() : null;
            recorder.LogEvent(source != null ? source.BotId : World, name, subject, value);
            if (actor != null) Logged?.Invoke(actor, name);
        }
    }
}
