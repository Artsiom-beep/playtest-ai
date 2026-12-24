"""MCP server (stdio) exposing PlaytestAI to AI agents such as Claude Code.

Run: `uv run playtest-mcp` (configured for Claude Code in the repo's .mcp.json).
"""

from __future__ import annotations

import functools
from collections.abc import Callable
from typing import Any

from mcp.server.mcpserver import MCPServer
from mcp.server.mcpserver.exceptions import ToolError

from playtest_ai import regression
from playtest_ai.bridge.unity_client import UnityBridgeError
from playtest_ai.mcp_server import tools

mcp = MCPServer("playtest-ai")

# Failures an agent can act on: a bad argument, an unknown run, Unity not open.
EXPECTED_ERRORS = (ValueError, FileNotFoundError, UnityBridgeError)


def tool(fn: Callable[..., dict[str, Any]]) -> Callable[..., dict[str, Any]]:
    """Register an MCP tool that tells the agent why a call failed.

    The SDK replaces the text of any exception but ToolError with "Error executing tool", so
    the agent could not know that, say, the run id was wrong.
    """

    @functools.wraps(fn)
    def wrapper(*args: Any, **kwargs: Any) -> dict[str, Any]:
        try:
            return fn(*args, **kwargs)
        except EXPECTED_ERRORS as exc:
            raise ToolError(str(exc)) from exc

    mcp.tool()(wrapper)
    return wrapper


@tool
def list_runs() -> dict[str, Any]:
    """List recorded playtest runs (Unity or synthetic) available for analysis."""
    return tools.list_runs()


@tool
def find_bugs(run_id: str, include_anomalies: bool = True) -> dict[str, Any]:
    """Detect bugs in a run: stuck spots, falls through the world, physics anomalies, frame-time
    hotspots, out-of-bounds escapes, bots passing through walls, broken mechanics rules (doors,
    keys; see check_rules) and, for runs with screenshots, visual bugs (missing
    material, holes in rendering, stretched textures) located from the screenshots.
    `game_errors` lists errors and exceptions of the game's own scripts during the run.
    `warnings`: what the run could not do as asked, or a part of the level no bot started in.
    `untested_rules`, `events_not_seen` (needs saved knowledge): mechanics nobody reached, or
    that do not work. Check them before saying that something is fine.
    `coverage.floor_coverage`: share of the reachable floor visited; `not_visited`: its largest
    pieces without bots, each with an object close by to pass as `around` in the next run.
    `fell_out_of_world`: places where bots left the level and the game did nothing (no death, no
    respawn). A player would fall forever; check whether a player can get there.
    `empty_references`: fields of the game's scripts that point at nothing. Hints, not bugs: read
    the script to see whether the field is needed (a barrier without its collider stops nobody).

    If the level has planted (known) bugs, also returns recall/precision against them.
    """
    return tools.find_bugs(run_id, include_anomalies)


@tool
def check_rules(run_id: str, rules: list[dict[str, Any]]) -> dict[str, Any]:
    """Check rules about the game's mechanics on a run, from the game's own events.

    Read the game's scripts first, then state what they promise as rules. Four kinds:
    - {"type": "expect_after", "name": "...", "when": "lever_pulled", "expect": "door_opened",
       "cancelled_by": "door_closed", "within_s": 2}: after `when` on an object, that object
       must reach `expect` within the time (with `cancelled_by`: be in that state then).
    - {"type": "counter_change", "name": "...", "counter_events": ["key_picked",
       "door_unlocked"], "on": "door_unlocked", "change": -1}: events carry a count in their
       value; on `on` it must change by `change`. Add "reset_on": ["player_died"] for events
       that change the count without reporting it.
    - {"type": "value_range", "name": "...", "events": ["healed"], "min": 0, "max": 100}: the
       value of these events must stay within the limits (either one can be left out).
    - {"type": "needs", "name": "...", "event": "entered:vault", "needs": "brazier_lit",
       "undone_by": "brazier_out", "subject": "Brazier_NE"}: `event` may only happen while
       `needs` holds. Finds bypasses. Optional "same_bot": true (that bot has the key).
    Returns violations broken at least twice per object, `checks` (how often each rule was
    tested, per object) and how often each event occurred. An object missing from `checks` was
    never tested: no bot used it, so its rule is unproven, not passed.
    """
    return tools.check_rules(run_id, rules)


@tool
def get_knowledge(scene: str = "") -> dict[str, Any]:
    """What is known about a scene's mechanics ("" = the test arena): goals for the bots, rules,
    which of them recorded runs have tested, and `stale_files` (scripts changed since: read them
    again and save the knowledge again). Call this before testing a scene. If nothing is saved
    yet, read the game's scripts and call save_knowledge: bots then use the mechanics on purpose
    instead of by accident."""
    return tools.get_knowledge(scene)


@tool
def save_knowledge(
    scene: str,
    goals: list[dict[str, Any]],
    rules: list[dict[str, Any]],
    sources: list[str],
    notes: str = "",
    places: list[dict[str, Any]] | None = None,
    avoid: list[str] | None = None,
) -> dict[str, Any]:
    """Save what you learned from the game's scripts about one scene (replaces what was saved).

    goals: what a player does, [{"name": "feed_brazier", "steps": [{"go_to": "EmberSource"},
        {"go_to": "Brazier"}]}]. `go_to` is a script's class name, an object's name or its
        start ("Ember_*"). Early steps use a near object, the last step any object of that kind,
        so every one gets tested. Optional per step: "interact": true (press the interact
        button), "stay_s": 3 (wait there), "until_event": "brazier_fed" (counts only when the
        game logs this event for the bot; use it on the last step wherever there is one).
        Cover every mechanic, also short ones (one step).
    rules: what the scripts promise, as in check_rules. find_bugs then checks them on every run.
    places: parts of the level with a name. A room: [{"name": "vault", "between": ["Vault_W",
        "Vault_S2"]}], walls that enclose it; a spot: [{"name": "altar", "around": "Vault_Altar",
        "radius": 4}]. "entered:vault" is then logged when a bot comes in, for `needs` rules.
    avoid: kinds of objects a player keeps away from (["Lava"]); only wandering bots walk in.
    Look for bypasses too: a goal that goes straight for something locked makes bots try every way
    in, and a `needs` rule tells you if one of them got there.
    sources: the files you read ("Assets/Game/Brazier.cs"), to notice later changes.
    Describe how the game is meant to be played, not where you suspect a bug: half of the bots
    follow the goals, the rest explore freely.
    """
    return tools.save_knowledge(scene, goals, rules, sources, notes, places, avoid)


@tool
def make_report(run_id: str) -> dict[str, Any]:
    """Render a heatmap PNG and a self-contained HTML report for a run; returns file paths."""
    return tools.make_report(run_id)


@tool
def compare_runs(baseline_run_id: str, candidate_run_id: str) -> dict[str, Any]:
    """Regression check between two builds: new findings and findings that disappeared."""
    return tools.compare_runs(baseline_run_id, candidate_run_id)


@tool
def compare_builds(baseline_prefix: str, candidate_prefix: str) -> dict[str, Any]:
    """Regression check over run SETS (several seeds per build): runs <prefix>_s1, _s2, ...
    (e.g. from benchmark). Reports findings persistent (>= 50% of runs) in the candidate but not
    in the baseline ("new" = regressions) and the other way round ("fixed")."""
    for p in (baseline_prefix, candidate_prefix):
        tools._check_run_id(p)
    return regression.compare_benchmarks(baseline_prefix, candidate_prefix)


@tool
def run_playtest(
    bots: int = 8,
    duration_s: float = 120.0,
    bot_type: str = "random",
    seed: int = 0,
    time_scale: float = 0.0,
    run_id: str | None = None,
    record_demos: bool = False,
    screenshots: bool = False,
    scene: str = "",
    inject_bugs: int = 0,
    use_knowledge: bool = True,
    goals: list[str | dict[str, Any]] | None = None,
    around: str = "",
    around_m: float = 15.0,
    goal_share: float = 0.5,
    game_player: bool = True,
) -> dict[str, Any]:
    """Start a playtest in the open Unity Editor (Play Mode) with N bots for duration_s seconds.

    bot_type: 'random' (baseline walker), 'explorer' (trained RL policy), 'mixed' (explorers
        and random walkers alternating: best coverage + recall), 'npc' (walker
        leaders, each followed by a trained companion NPC; score with npc_quality) or
        'npc_teacher' (same, NPCs driven by the scripted teacher).
    seed: 0 = random; fix it to reproduce a run.
    time_scale: 0 = as fast as possible (default; minutes of game time take seconds, and the same
        seed gives the same run). 0.1-10 = fixed speed, 1 to watch the bots play.
    run_id: optional name (letters, digits, _ - .); generated when empty.
    record_demos: npc_teacher only, save imitation-learning demos to data/demos.
    screenshots: also save first-person screenshots, so find_bugs can look for visual bugs
        (missing materials, holes in rendering, stretched textures).
    scene: name or Assets/ path of any scene in the project (unity_status lists them);
        empty = the test arena.
    inject_bugs: plant 0-5 random gameplay bugs of each kind, to measure how well the detectors
        do on a scene without known bugs.
    use_knowledge: half of the random walkers follow the scene's saved goals, least tested ones
        first (get_knowledge). False = all wander; also needed to repeat a seed exactly, because
        what counts as least tested changes with every run.
    You decide what a run tests:
    goals: only these: names of saved goals and/or new goals written out as in save_knowledge
        (a one-off task needs no saving). Default: all saved goals.
    around, around_m: bots start and wander only near objects of this kind ("Vault_Gate"), to
        test one part of a level. Default: everywhere.
    goal_share: share of the walkers that do the goals (0-1); 1 = nobody wanders.
    game_player: true = play the game's own player character if it has a PlayerBody adapter
        (docs/your-own-game.md), so its controller is tested too.
    Returns the run_id; then call wait_for_run(run_id) and find_bugs(run_id).
    """
    return tools.run_playtest(
        bots=bots,
        duration_s=duration_s,
        bot_type=bot_type,
        seed=seed,
        time_scale=time_scale,
        run_id=run_id,
        record_demos=record_demos,
        screenshots=screenshots,
        scene=scene,
        inject_bugs=inject_bugs,
        use_knowledge=use_knowledge,
        goals=goals,
        around=around,
        around_m=around_m,
        goal_share=goal_share,
        game_player=game_player,
    )


@tool
def npc_quality(run_id: str) -> dict[str, Any]:
    """Companion-NPC metrics of a bot_type="npc" run: time in the 2-5 m follow band,
    mean distance to the leader, time lost (>15 m), falls and give-ups per NPC-minute."""
    return tools.npc_quality(run_id)


@tool
def wait_for_run(run_id: str, timeout_s: float = 300.0) -> dict[str, Any]:
    """Wait until a playtest run is complete (state 'complete'), broke ('failed', with `error`) or
    timeout_s passes."""
    return tools.wait_for_run(run_id, min(timeout_s, 1800.0))


@tool
def unity_status() -> dict[str, Any]:
    """Whether the Unity Editor bridge is up, and whether a playtest is running."""
    return tools.unity_status()


def main() -> None:
    mcp.run()


if __name__ == "__main__":
    main()
