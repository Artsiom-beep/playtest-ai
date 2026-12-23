using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace PlaytestAI.Telemetry
{
    /// <summary>
    /// Writes telemetry records as single-line JSON, matching python/src/playtest_ai/telemetry/schema.py.
    /// Numbers always use InvariantCulture: on a ru-RU machine "1,5" would break the format.
    /// </summary>
    public static class TelemetryJson
    {
        public const int SchemaVersion = 2;

        public static string Meta(string runId, string scene, string build, string startedAtIso,
            float tickHz, int botCount, float killY, Vector2 playMin, Vector2 playMax,
            bool botsCollide = true)
        {
            return "{\"type\":\"meta\",\"schema_version\":" + SchemaVersion +
                   ",\"run_id\":" + Str(runId) + ",\"scene\":" + Str(scene) + ",\"build\":" + Str(build) +
                   ",\"source\":\"unity\",\"started_at\":" + Str(startedAtIso) +
                   ",\"tick_hz\":" + Num(tickHz) + ",\"bot_count\":" + botCount.ToString(CultureInfo.InvariantCulture) +
                   ",\"kill_y\":" + Num(killY) +
                   ",\"play_area\":[" + Num(playMin.x) + "," + Num(playMin.y) + "," + Num(playMax.x) + "," + Num(playMax.y) + "]" +
                   (botsCollide ? "" : ",\"bots_collide\":false") + "}";
        }

        public static string PlantedBug(string bugId, string kind, Vector3 center, float radius)
        {
            return "{\"type\":\"planted_bug\",\"bug_id\":" + Str(bugId) + ",\"kind\":" + Str(kind) +
                   ",\"center\":" + Vec(center) + ",\"radius\":" + Num(radius) + "}";
        }

        /// <summary>Axis-aligned bounds of something the player can see (a Renderer).</summary>
        public static string VisibleBox(string name, Vector3 min, Vector3 max, bool dynamic = false, bool tilted = false)
        {
            // "dynamic": a moving part (a door); the field is left out for the usual static box.
            return "{\"type\":\"visible_box\",\"name\":" + Str(name) + ",\"min\":" + Vec(min) +
                   ",\"max\":" + Vec(max) + (dynamic ? ",\"dynamic\":true" : "") +
                   (tilted ? ",\"tilted\":true" : "") + "}";
        }

        /// <summary>Where bots could stand (capsule centres on a 2 m grid): one record per run.</summary>
        public static string Walkable(IReadOnlyList<Vector3> points)
        {
            var sb = new StringBuilder("{\"type\":\"walkable\",\"points\":[", points.Count * 16 + 40);
            for (var i = 0; i < points.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(Vec(points[i]));
            }
            return sb.Append("]}").ToString();
        }

        public static string Frame(float t, string botId, Vector3 pos, Vector3 vel, bool grounded,
            Vector3 input, float fps)
        {
            return "{\"type\":\"frame\",\"t\":" + Num(t) + ",\"bot_id\":" + Str(botId) +
                   ",\"pos\":" + Vec(pos) + ",\"vel\":" + Vec(vel) +
                   ",\"grounded\":" + (grounded ? "true" : "false") +
                   ",\"input\":" + Vec(input) + ",\"fps\":" + Num(fps) + "}";
        }

        public static string Event(float t, string botId, string name)
        {
            return "{\"type\":\"event\",\"t\":" + Num(t) + ",\"bot_id\":" + Str(botId) +
                   ",\"name\":" + Str(name) + "}";
        }

        /// <summary>A game event (mechanics): which object, and optionally a number such as the
        /// key count after the event. Goes into the event's "data" (schema.py Event.data).</summary>
        public static string Event(float t, string botId, string name, string subject, float? value)
        {
            var data = new List<string>(2);
            if (subject != null) data.Add("\"subject\":" + Str(subject));
            if (value.HasValue) data.Add("\"value\":" + Num(value.Value));
            if (data.Count == 0) return Event(t, botId, name);
            return "{\"type\":\"event\",\"t\":" + Num(t) + ",\"bot_id\":" + Str(botId) +
                   ",\"name\":" + Str(name) + ",\"data\":{" + string.Join(",", data) + "}}";
        }

        /// <summary>
        /// One screenshot of one bot (shots.jsonl). Per grid cell, row-major with row 0 at the top
        /// of the image: <paramref name="hits"/> = world point where the camera ray through the cell
        /// centre hits geometry (null = sky); <paramref name="labels"/> = planted visual bug kind
        /// drawn there, "" = none (ground truth, used for training and evaluation only).
        /// </summary>
        public static string Shot(float t, string botId, string file, Vector3 camPos, float yaw, float pitch,
            float fov, int grid, Vector3?[] hits, Vector3?[] near, string[] labels)
        {
            var sb = new StringBuilder(256 + hits.Length * 48);
            sb.Append("{\"type\":\"shot\",\"t\":").Append(Num(t)).Append(",\"bot_id\":").Append(Str(botId))
                .Append(",\"file\":").Append(Str(file)).Append(",\"cam_pos\":").Append(Vec(camPos))
                .Append(",\"yaw\":").Append(Num(yaw)).Append(",\"pitch\":").Append(Num(pitch))
                .Append(",\"fov\":").Append(Num(fov)).Append(",\"grid\":").Append(grid.ToString(CultureInfo.InvariantCulture))
                .Append(",\"hits\":[");
            for (var i = 0; i < hits.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(hits[i].HasValue ? Vec(hits[i].Value) : "null");
            }
            sb.Append("],\"near\":[");
            for (var i = 0; i < near.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(near[i].HasValue ? Vec(near[i].Value) : "null");
            }
            sb.Append("],\"labels\":[");
            for (var i = 0; i < labels.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(Str(labels[i] ?? ""));
            }
            return sb.Append("]}").ToString();
        }

        public static string Num(float v)
        {
            // 3 decimals = millimetre precision; keeps files small.
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }

        static string Vec(Vector3 v) => "[" + Num(v.x) + "," + Num(v.y) + "," + Num(v.z) + "]";

        internal static string Str(string s)
        {
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
