using System;
using System.Collections.Generic;
using PlaytestAI.Bots;
using PlaytestAI.Telemetry;
using UnityEngine;

namespace PlaytestAI.Session
{
    /// <summary>A part of the level the agent gave a name: a circle around every object of a kind,
    /// or a room, the rectangle that its walls enclose.</summary>
    [Serializable]
    public class PlaytestPlace
    {
        public string name;
        public string around;
        public float radius = 3f;
        public List<string> between = new List<string>();
    }

    /// <summary>
    /// Logs "entered:&lt;place&gt;" when a bot comes into a place. The game does not have to report
    /// it, so a rule can say "nobody is in the vault before its brazier burns" for any game.
    /// </summary>
    public class PlaceWatch : MonoBehaviour
    {
        class Watched
        {
            public PlaytestPlace Place;
            public List<Transform> Centres; // null = a room
            public Bounds Room;

            /// <param name="leaving">A little further out than coming in, so that a bot on the
            /// edge is not counted again and again. A circle is smaller than most rooms, so a bot
            /// that walks to the door and back has not left it.</param>
            public bool Contains(Vector3 p, bool leaving)
            {
                if (Centres != null) return PlaceWatch.Contains(Centres, Place.radius * (leaving ? 2f : 1f), p);
                var margin = leaving ? 0f : -1f; // inside, not on top of the wall
                return p.x > Room.min.x - margin && p.x < Room.max.x + margin &&
                       p.z > Room.min.z - margin && p.z < Room.max.z + margin &&
                       p.y > Room.min.y - 1f && p.y < Room.max.y + 1f;
            }
        }

        readonly List<Watched> _places = new List<Watched>();
        readonly HashSet<(string, string)> _inside = new HashSet<(string, string)>();
        IReadOnlyList<ITelemetrySource> _bots;

        public void Begin(IEnumerable<PlaytestPlace> places, IReadOnlyList<ITelemetrySource> bots)
        {
            _bots = bots;
            foreach (var p in places)
            {
                var w = new Watched { Place = p };
                if (p.between == null || p.between.Count == 0) w.Centres = GoalPlan.Find(p.around);
                else
                {
                    var any = false;
                    foreach (var wall in p.between)
                    foreach (var t in GoalPlan.Find(wall))
                        if (RouteFinder.TryBounds(t, out var b)) RouteFinder.Add(b, ref w.Room, ref any);
                    if (!any) continue; // no such walls: its rules show up as untested
                }
                _places.Add(w);
            }
        }

        void FixedUpdate()
        {
            if (_bots == null) return;
            foreach (var bot in _bots)
            foreach (var watched in _places)
            {
                var name = watched.Place.name;
                var key = (bot.BotId, name);
                if (_inside.Contains(key))
                {
                    if (!watched.Contains(bot.Position, leaving: true)) _inside.Remove(key);
                }
                else if (watched.Contains(bot.Position, leaving: false) && _inside.Add(key))
                    TelemetryRecorder.Instance.LogEvent(bot.BotId, "entered:" + name, name, null);
            }
        }

        static bool Contains(List<Transform> centres, float radius, Vector3 p)
        {
            foreach (var c in centres)
            {
                if (c == null) continue;
                var d = c.position - p;
                if (Mathf.Abs(d.y) < 4f && d.x * d.x + d.z * d.z < radius * radius) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// The game's own errors and exceptions while the bots play. A crash in a script often shows
    /// nowhere in how bots move, and in a game nobody instrumented it is the first thing to know.
    /// Written as "game_error" events, one per occurrence up to a limit per message.
    /// </summary>
    public sealed class ErrorWatch : IDisposable
    {
        const int MaxPerMessage = 20, MaxMessages = 50;
        readonly Dictionary<string, int> _seen = new Dictionary<string, int>();

        public ErrorWatch() => Application.logMessageReceived += OnLog;
        public void Dispose() => Application.logMessageReceived -= OnLog;

        void OnLog(string message, string stack, LogType type)
        {
            if (type != LogType.Exception && type != LogType.Error && type != LogType.Assert) return;
            var recorder = TelemetryRecorder.Instance;
            if (recorder == null || !recorder.IsRecording || message.StartsWith("[PlaytestAI]")) return;
            var text = message.Split('\n')[0];
            var at = FirstGameLine(stack);
            if (at != null) text += " @ " + at;
            if (text.Length > 300) text = text.Substring(0, 300);
            _seen.TryGetValue(text, out var n);
            if (n >= MaxPerMessage || (n == 0 && _seen.Count >= MaxMessages)) return;
            _seen[text] = n + 1;
            recorder.LogEvent(PlaytestEvents.World, "game_error", text, null);
        }

        /// <summary>"Brazier.Update () (at Assets/.../Brazier.cs:41)": where in the game's own code.</summary>
        static string FirstGameLine(string stack)
        {
            if (string.IsNullOrEmpty(stack)) return null;
            foreach (var line in stack.Split('\n'))
                if (line.Contains("(at Assets/")) return line.Trim();
            return null;
        }
    }
}
