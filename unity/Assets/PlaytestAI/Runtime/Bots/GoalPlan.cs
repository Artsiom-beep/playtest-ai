using System;
using System.Collections.Generic;
using PlaytestAI.Telemetry;
using UnityEngine;

namespace PlaytestAI.Bots
{
    /// <summary>
    /// One thing a player does in this game ("take an ember, bring it to a brazier"), written by
    /// an AI agent that read the game's scripts (python: knowledge.py). Field names match the JSON.
    /// </summary>
    [Serializable]
    public class PlaytestGoal
    {
        public string name;
        /// <summary>How often to pick it; goals that runs have not finished yet weigh more.</summary>
        public float weight = 1f;
        public List<GoalStep> steps = new List<GoalStep>();
    }

    [Serializable]
    public class GoalStep
    {
        /// <summary>A kind of object: script class ("Brazier"), object name, or its start ("Ember_*").</summary>
        public string go_to;
        public bool interact;
        public float stay_s;
        /// <summary>Optional: the step only counts when the game logs this event for the bot
        /// ("brazier_fed"). Being there proves nothing: the ember may be lost on the way.</summary>
        public string until_event;
    }

    /// <summary>
    /// Follows goals for one bot: which object to go to next. It only knows what kind of object
    /// comes next in the game, not which ones are broken. Movement stays in
    /// <see cref="RandomWalkerBot"/>. Logs goal_done / goal_dropped (subject = goal name).
    /// </summary>
    public class GoalPlan
    {
        /// <summary>A step that takes longer is given up and another goal picked.</summary>
        public const float StepTimeout = 35f;
        /// <summary>At the object, but <see cref="GoalStep.until_event"/> does not come.</summary>
        public const float EventTimeout = 2f;
        public const int MaxRestarts = 2;

        readonly IReadOnlyList<PlaytestGoal> _goals;
        readonly System.Random _rng;
        readonly GameObject _bot;
        readonly Dictionary<Transform, int> _visits;
        readonly Func<Vector3, bool> _near;
        int _restarts;
        bool _eventSeen;
        PlaytestGoal _goal;
        int _step;
        float _stepSince, _arrivedAt;

        public Transform Target { get; private set; }
        public GoalStep Step => _goal?.steps[_step];

        /// <param name="visits">Shared by all bots of a run: how often each object was somebody's
        /// last step, so the bots divide the objects among themselves.</param>
        /// <param name="near">Optional: the part of the level this run is about. Objects there come
        /// first; others are used only when it has none of the kind.</param>
        public GoalPlan(IReadOnlyList<PlaytestGoal> goals, System.Random rng, GameObject bot,
            Dictionary<Transform, int> visits, Func<Vector3, bool> near = null)
        {
            _visits = visits;
            _near = near;
            PlaytestEvents.Logged += OnEvent;
            _goals = goals;
            _rng = rng;
            _bot = bot;
        }

        public void Dispose() => PlaytestEvents.Logged -= OnEvent;

        void OnEvent(GameObject actor, string name)
        {
            if (_goal != null && name == Step.until_event && actor == _bot) _eventSeen = true;
        }

        /// <summary>Forget the current goal (the bot respawned and may have lost what it carried).</summary>
        public void Reset()
        {
            _goal = null;
            Target = null;
        }

        /// <summary>Start a goal if there is none. False: nothing to go to (no such objects now).</summary>
        public bool Begin()
        {
            if (_goal != null && Target != null) return true;
            Reset();
            var total = 0f;
            foreach (var g in _goals) total += Mathf.Max(0f, g.weight);
            var r = (float)_rng.NextDouble() * total;
            foreach (var g in _goals)
            {
                r -= Mathf.Max(0f, g.weight);
                if (r > 0f) continue;
                if (g.steps.Count == 0) return false;
                _goal = g;
                _restarts = 0;
                return SetStep(0);
            }
            return false;
        }

        /// <summary>Call every frame while going to <see cref="Target"/>. Returns true when the bot
        /// should stand still (it has arrived and is waiting).</summary>
        public bool Tick(Vector3 position, Action interact)
        {
            if (_goal == null) return false;
            if (Target == null || !Target.gameObject.activeInHierarchy)
            {
                // Picked up or removed by somebody: look for another one of the kind.
                if (!SetStep(_step)) return false;
            }
            var needsEvent = !string.IsNullOrEmpty(Step.until_event);
            if (_arrivedAt < 0f)
            {
                if (!Arrived(position) && !(needsEvent && _eventSeen))
                {
                    if (Time.time - _stepSince > StepTimeout) Drop();
                    return false;
                }
                _arrivedAt = Time.time;
                if (Step.interact) interact();
            }
            if (Time.time - _arrivedAt < Step.stay_s) return true;
            if (needsEvent && !_eventSeen)
            {
                if (Time.time - _arrivedAt < EventTimeout) return true;
                // Something on the way went wrong (died, lost the key): from the beginning.
                if (++_restarts > MaxRestarts) Drop();
                else SetStep(0);
                return false;
            }
            if (_step + 1 < _goal.steps.Count)
            {
                SetStep(_step + 1);
                return false;
            }
            PlaytestEvents.Log(_bot, "goal_done", _goal.name);
            Reset();
            return false;
        }

        void Drop()
        {
            PlaytestEvents.Log(_bot, "goal_dropped", _goal.name);
            Reset();
        }

        bool SetStep(int step)
        {
            _step = step;
            _stepSince = Time.time;
            _arrivedAt = -1f;
            _eventSeen = false;
            var found = Find(_goal.steps[step].go_to);
            if (_near != null && found.Exists(t => _near(t.position))) found.RemoveAll(t => !_near(t.position));
            if (found.Count == 0)
            {
                Drop();
                return false;
            }
            // The last step is what the goal tests: take one that the fewest bots went to.
            // On the way there a player takes one that is near.
            var last = step == _goal.steps.Count - 1;
            if (!last)
            {
                var pos = _bot.transform.position;
                found.Sort((a, b) => (a.position - pos).sqrMagnitude.CompareTo((b.position - pos).sqrMagnitude));
            }
            else
            {
                var fewest = int.MaxValue;
                foreach (var t in found) fewest = Mathf.Min(fewest, Visits(t));
                found.RemoveAll(t => Visits(t) > fewest);
            }
            Target = found[_rng.Next(last ? found.Count : Mathf.Min(2, found.Count))];
            if (last) _visits[Target] = Visits(Target) + 1;
            return true;
        }

        int Visits(Transform t) => _visits.TryGetValue(t, out var n) ? n : 0;

        /// <summary>At its centre (triggers) or touching it (solid things have no reachable centre).</summary>
        bool Arrived(Vector3 position)
        {
            var to = Target.position - position;
            if (Mathf.Abs(to.y) > 4f) return false;
            to.y = 0f;
            if (Step.interact && to.magnitude < Mechanics.Interactable.Reach - 0.2f) return true;
            if (to.magnitude < 0.75f) return true;
            foreach (var c in Target.GetComponentsInChildren<Collider>())
            {
                if (c.isTrigger) continue;
                var near = c.bounds.ClosestPoint(position) - position;
                near.y = 0f;
                if (near.magnitude < 0.65f) return true; // the bots' capsule radius is 0.5
            }
            return false;
        }

        /// <summary>Active objects of a kind, in an order that is the same in every run.</summary>
        public static List<Transform> Find(string kind)
        {
            var found = new HashSet<Transform>();
            if (string.IsNullOrEmpty(kind)) return new List<Transform>();
            var prefix = kind.EndsWith("*") ? kind.Substring(0, kind.Length - 1) : null;
            foreach (var m in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
                if (m.GetType().Name == kind) found.Add(m.transform);
            if (found.Count == 0)
                foreach (var t in UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsSortMode.None))
                    if (prefix != null ? t.name.StartsWith(prefix, StringComparison.Ordinal) : t.name == kind)
                        found.Add(t);
            var list = new List<Transform>(found);
            list.Sort((a, b) =>
            {
                var byName = string.CompareOrdinal(a.name, b.name);
                if (byName != 0) return byName;
                var byX = a.position.x.CompareTo(b.position.x);
                return byX != 0 ? byX : a.position.z.CompareTo(b.position.z);
            });
            return list;
        }
    }
}
