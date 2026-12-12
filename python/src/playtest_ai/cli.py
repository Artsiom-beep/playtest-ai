"""Command line: `uv run playtest-ai <command>`."""

from __future__ import annotations

import argparse
import json

from playtest_ai.config import runs_dir
from playtest_ai.mcp_server import tools
from playtest_ai.synthetic import generate_run


def main(argv: list[str] | None = None) -> None:
    parser = argparse.ArgumentParser(prog="playtest-ai")
    sub = parser.add_subparsers(dest="cmd", required=True)

    syn = sub.add_parser("synth", help="Generate a synthetic run with planted bugs")
    syn.add_argument("--run-id", default="synthetic")
    syn.add_argument("--bots", type=int, default=8)
    syn.add_argument("--duration", type=float, default=120.0)
    syn.add_argument("--seed", type=int, default=7)

    an = sub.add_parser("analyze", help="Find bugs in a run and print JSON")
    an.add_argument("run_id")

    rep = sub.add_parser("report", help="Write heatmap + HTML report for a run")
    rep.add_argument("run_id")

    sub.add_parser("runs", help="List runs")

    args = parser.parse_args(argv)
    if args.cmd == "synth":
        path = generate_run(runs_dir(), args.run_id, args.bots, args.duration, seed=args.seed)
        print(path)
    elif args.cmd == "analyze":
        print(json.dumps(tools.find_bugs(args.run_id), indent=2))
    elif args.cmd == "report":
        print(json.dumps(tools.make_report(args.run_id), indent=2))
    elif args.cmd == "runs":
        print(json.dumps(tools.list_runs(), indent=2))


if __name__ == "__main__":
    main()
