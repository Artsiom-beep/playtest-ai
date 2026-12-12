"""MCP server (stdio) exposing PlaytestAI to AI agents such as Claude Code.

Run: `uv run playtest-mcp` (configured for Claude Code in the repo's .mcp.json).
"""

from __future__ import annotations

from typing import Any

from mcp.server.mcpserver import MCPServer

from playtest_ai.mcp_server import tools

mcp = MCPServer("playtest-ai")


@mcp.tool()
def list_runs() -> dict[str, Any]:
    """List recorded playtest runs (Unity or synthetic) available for analysis."""
    return tools.list_runs()


@mcp.tool()
def find_bugs(run_id: str, include_anomalies: bool = True) -> dict[str, Any]:
    """Detect bugs in a run: stuck spots, falls through the world, physics anomalies.

    If the level has planted (known) bugs, also returns recall/precision against them.
    """
    return tools.find_bugs(run_id, include_anomalies)


@mcp.tool()
def make_report(run_id: str) -> dict[str, Any]:
    """Render a heatmap PNG and a self-contained HTML report for a run; returns file paths."""
    return tools.make_report(run_id)


@mcp.tool()
def compare_runs(baseline_run_id: str, candidate_run_id: str) -> dict[str, Any]:
    """Regression check between two builds: new findings and findings that disappeared."""
    return tools.compare_runs(baseline_run_id, candidate_run_id)


@mcp.tool()
def run_playtest(
    bots: int = 8, duration_s: float = 120.0, bot_type: str = "random"
) -> dict[str, Any]:
    """Start a playtest in the open Unity Editor (Play Mode) with N bots for duration_s seconds.

    bot_type: 'random' (baseline walker) or 'explorer' (trained ML-Agents policy).
    Returns the run_id; call find_bugs(run_id) after the run finishes (see unity_status).
    """
    return tools.run_playtest(bots, duration_s, bot_type)


@mcp.tool()
def unity_status() -> dict[str, Any]:
    """Whether the Unity Editor bridge is up, and whether a playtest is running."""
    return tools.unity_status()


def main() -> None:
    mcp.run()


if __name__ == "__main__":
    main()
