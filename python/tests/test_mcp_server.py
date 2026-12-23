"""The MCP server module must import and register every tool (catches SDK API changes)."""

from __future__ import annotations

import asyncio
import inspect
from pathlib import Path

import pytest
from mcp.server.mcpserver.exceptions import ToolError, UnexpectedToolError

from playtest_ai.bridge.unity_client import UnityBridgeError
from playtest_ai.mcp_server import tools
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
        "get_knowledge",
        "save_knowledge",
    }


def test_run_playtest_passes_every_argument_on(monkeypatch: pytest.MonkeyPatch) -> None:
    # The server once accepted scene and inject_bugs but dropped them: Unity played the arena,
    # and the run looked fine. Every argument the agent can give must reach tools.run_playtest.
    seen: dict = {}

    def fake(*args: object, **kwargs: object) -> dict:
        seen.update(inspect.signature(real).bind(*args, **kwargs).arguments)
        return {}

    real = tools.run_playtest
    monkeypatch.setattr(tools, "run_playtest", fake)
    given = {
        "bots": 3,
        "duration_s": 33.0,
        "bot_type": "npc_teacher",
        "seed": 5,
        "time_scale": 2.0,
        "run_id": "r1",
        "record_demos": True,
        "screenshots": True,
        "scene": "MechanicsLab",
        "inject_bugs": 2,
        "use_knowledge": False,
        "goals": ["heal"],
        "around": "Gate",
        "around_m": 9.0,
        "goal_share": 0.8,
        "game_player": False,
    }
    (tool,) = [t for t in asyncio.run(mcp.list_tools()) if t.name == "run_playtest"]
    assert set(tool.input_schema["properties"]) == set(given)
    asyncio.run(mcp.call_tool("run_playtest", given))
    assert seen == given


def test_agent_sees_why_a_call_failed(data_dir: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    # The SDK hides the text of unexpected exceptions; expected ones must explain themselves.
    def offline(*_: object, **__: object) -> dict:
        raise UnityBridgeError("is the Unity Editor open?")

    monkeypatch.setattr(tools.UnityClient, "start_playtest", offline)
    for name, args, reason in [
        ("find_bugs", {"run_id": "../etc"}, "Invalid run id"),
        ("find_bugs", {"run_id": "no_such_run"}, "no_such_run"),
        ("run_playtest", {"bots": 0}, "between 1 and 64"),
        ("run_playtest", {}, "is the Unity Editor open?"),
    ]:
        with pytest.raises(ToolError, match=reason) as e:
            asyncio.run(mcp.call_tool(name, args))
        assert not isinstance(e.value, UnexpectedToolError)
