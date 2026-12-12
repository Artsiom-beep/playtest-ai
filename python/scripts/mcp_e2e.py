"""End-to-end check of the MCP loop, exactly as an AI agent would use it.

Starts the `playtest-mcp` server over stdio (the same way Claude Code does via .mcp.json) and
calls: unity_status -> run_playtest -> wait_for_run -> find_bugs -> make_report.

Needs the Unity bridge running (Editor with the bridge enabled, or headless):
    Unity.exe -batchmode -projectPath unity -playtestBridge -logFile bridge.log
Run:
    uv run python scripts/mcp_e2e.py --run-id mcp_e2e --bots 12 --duration 60 --time-scale 5
"""

from __future__ import annotations

import argparse
import asyncio
import json
import sys

from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client


async def call(session: ClientSession, tool: str, **args: object) -> object:
    print(f"-> {tool}({', '.join(f'{k}={v!r}' for k, v in args.items())})")
    res = await session.call_tool(tool, args)
    if res.is_error:
        raise RuntimeError(f"{tool} failed: {res.content}")
    if res.structured_content is not None:
        data = res.structured_content.get("result", res.structured_content)
    else:
        data = json.loads(res.content[0].text)
    return data


async def main(args: argparse.Namespace) -> int:
    server = StdioServerParameters(
        command=sys.executable, args=["-m", "playtest_ai.mcp_server.server"]
    )
    async with stdio_client(server) as (read, write), ClientSession(read, write) as session:
        await session.initialize()
        tools = [t.name for t in (await session.list_tools()).tools]
        print("tools:", tools)

        status = await call(session, "unity_status")
        print("   ", status)
        started = await call(
            session,
            "run_playtest",
            run_id=args.run_id,
            bots=args.bots,
            duration_s=args.duration,
            seed=args.seed,
            time_scale=args.time_scale,
        )
        print("   ", started)
        done = await call(session, "wait_for_run", run_id=args.run_id, timeout_s=600)
        print("   ", done)
        bugs = await call(session, "find_bugs", run_id=args.run_id)
        ev = bugs["evaluation"]
        print(f"    {len(bugs['findings'])} findings, recall {ev['recall']:.0%}, ")
        print(f"    precision {ev['precision']:.0%}, missed {ev['missed']}")
        report = await call(session, "make_report", run_id=args.run_id)
        print("   ", report)
    return 0 if ev["recall"] >= args.min_recall else 1


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    p.add_argument("--run-id", default="mcp_e2e")
    p.add_argument("--bots", type=int, default=12)
    p.add_argument("--duration", type=float, default=60)
    p.add_argument("--seed", type=int, default=7)
    p.add_argument("--time-scale", type=float, default=5)
    p.add_argument("--min-recall", type=float, default=0.6)
    sys.exit(asyncio.run(main(p.parse_args())))
