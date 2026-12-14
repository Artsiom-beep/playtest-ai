"""The MCP server module must import and register every tool (catches SDK API changes)."""

from __future__ import annotations

import asyncio

from playtest_ai.mcp_server.server import mcp


def test_server_registers_all_tools() -> None:
    names = {t.name for t in asyncio.run(mcp.list_tools())}
    assert names == {
        "list_runs",
        "find_bugs",
        "make_report",
        "compare_runs",
        "run_playtest",
        "wait_for_run",
        "unity_status",
        "npc_quality",
        "compare_builds",
        "check_rules",
    }
