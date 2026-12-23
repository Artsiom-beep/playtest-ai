using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PlaytestAI.Telemetry;
using UnityEngine;

namespace PlaytestAI.Session
{
    /// <summary>
    /// Fields of the game's own scripts that should point at an object and point at nothing: a
    /// barrier without its collider stops nobody, and no error says so. Hints, not bugs: a field may
    /// be optional. Read at the end of a run, when the game has filled what it fills itself.
    /// </summary>
    public static class SceneCheck
    {
        const int MaxHints = 40;

        // Looks and sounds: often left empty on purpose, and nothing in the rules depends on them.
        static readonly Type[] Cosmetic =
        {
            typeof(AudioClip), typeof(AudioSource), typeof(ParticleSystem), typeof(Material), typeof(Texture), typeof(Sprite),
        };

        /// <summary>"Barrier.wall on 'Shrine'", or "... on 'Shrine' and 2 more (3 of 8)".</summary>
        /// <param name="bots">Copies of the player with parts switched off: only the original is checked.</param>
        public static List<string> EmptyReferences(IReadOnlyList<ITelemetrySource> bots)
        {
            var total = new Dictionary<FieldInfo, int>();
            var empty = new Dictionary<FieldInfo, List<string>>();
            foreach (var script in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include,
                         FindObjectsSortMode.None))
            {
                if (script == null || !IsGameCode(script.GetType())) continue;
                var bot = script.GetComponentInParent<ITelemetrySource>(true);
                if (bot != null && bots.Contains(bot)) continue;
                foreach (var field in Fields(script.GetType()))
                {
                    total[field] = total.TryGetValue(field, out var n) ? n + 1 : 1;
                    if (!IsEmpty(field.GetValue(script))) continue;
                    if (!empty.TryGetValue(field, out var names)) empty[field] = names = new List<string>();
                    names.Add(script.name);
                }
            }
            return empty
                // Filled on some objects and empty on others is the likelier mistake.
                .OrderBy(e => e.Value.Count == total[e.Key] ? 1 : 0)
                .ThenBy(e => e.Key.DeclaringType?.Name, StringComparer.Ordinal)
                .ThenBy(e => e.Key.Name, StringComparer.Ordinal)
                .Take(MaxHints)
                .Select(e =>
                {
                    var names = e.Value.OrderBy(n => n, StringComparer.Ordinal).ToList();
                    var more = names.Count > 1 ? $" and {names.Count - 1} more" : "";
                    return $"{e.Key.DeclaringType?.Name}.{e.Key.Name} on '{names[0]}'{more} ({names.Count} of {total[e.Key]})";
                }).ToList();
        }

        /// <summary>Never set. A destroyed object (a pickup somebody took) also compares equal to
        /// null, but it keeps its id.</summary>
        static bool IsEmpty(object value) =>
            value == null || (value is UnityEngine.Object o && o == null && o.GetInstanceID() == 0);

        static bool IsGameCode(Type type)
        {
            var name = type.Assembly.GetName().Name;
            return name != "UnityEngine" && !name.StartsWith("UnityEngine.") && !name.StartsWith("Unity.") &&
                   name != "PlaytestAI.Runtime" && name != "PlaytestAI.Editor";
        }

        /// <summary>What the Inspector shows: public or [SerializeField], also of base classes.</summary>
        static IEnumerable<FieldInfo> Fields(Type type)
        {
            const BindingFlags own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (var t = type; t != null && t != typeof(MonoBehaviour) && IsGameCode(t); t = t.BaseType)
                foreach (var f in t.GetFields(own))
                    if (typeof(UnityEngine.Object).IsAssignableFrom(f.FieldType) &&
                        (f.IsPublic || f.IsDefined(typeof(SerializeField))) && !f.IsNotSerialized &&
                        !f.IsDefined(typeof(HideInInspector)) &&
                        !Cosmetic.Any(c => c.IsAssignableFrom(f.FieldType)))
                        yield return f;
        }
    }
}
