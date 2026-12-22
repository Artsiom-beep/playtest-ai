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

    If the level has planted (known) bugs, also returns recall/precision against them.
    """
    return tools.find_bugs(run_id, include_anomalies)


@tool
def check_rules(run_id: str, rules: list[dict[str, Any]]) -> dict[str, Any]:
    """Check rules about the game's mechanics on a run, from the game's own events.

    Read the game's scripts first, then state what they promise as rules. Three kinds:
    - {"type": "expect_after", "name": "...", "when": "lever_pulled", "expect": "door_opened",
       "cancelled_by": "door_closed", "within_s": 2}: after `when` on an object, that object
       must reach `expect` within the time (with `cancelled_by`: be in that state then).
    - {"type": "counter_change", "name": "...", "counter_events": ["key_picked",
       "door_unlocked"], "on": "door_unlocked", "change": -1}: events carry a count in their
       value; on `on` it must change by `change`. Add "reset_on": ["player_died"] for events
       that change the count without reporting it.
    - {"type": "value_range", "name": "...", "events": ["healed"], "min": 0, "max": 100}: the
       value of these events must stay within the limits (either one can be left out).
    Returns violations broken at least twice per object, `checks` (how often each rule was
    tested, per object) and how often each event occurred. An object missing from `checks` was
    never tested: no bot used it, so its rule is unproven, not passed.
    """
    return tools.check_rules(run_id, rules)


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
    )


@tool
def npc_quality(run_id: str) -> dict[str, Any]:
    """Companion-NPC metrics of a bot_type="npc" run: time in the 2-5 m follow band,
    mean distance to the leader, time lost (>15 m), falls and give-ups per NPC-minute."""
    return tools.npc_quality(run_id)


@tool
def wait_for_run(run_id: str, timeout_s: float = 300.0) -> dict[str, Any]:
    """Wait until a playtest run is complete (state 'complete') or timeout_s passes."""
    return tools.wait_for_run(run_id, min(timeout_s, 1800.0))


@tool
def unity_status() -> dict[str, Any]:
    """Whether the Unity Editor bridge is up, and whether a playtest is running."""
    return tools.unity_status()


def main() -> None:
    mcp.run()


if __name__ == "__main__":
    main()
