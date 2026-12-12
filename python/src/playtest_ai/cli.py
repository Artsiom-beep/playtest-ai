"""Command line: `uv run playtest-ai <command>`."""

from __future__ import annotations

import argparse
import json

from playtest_ai import benchmark, regression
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

    play = sub.add_parser("playtest", help="Run a playtest in Unity through the Editor bridge")
    play.add_argument("--run-id")
    play.add_argument("--bots", type=int, default=8)
    play.add_argument("--duration", type=float, default=60.0)
    play.add_argument("--bot-type", default="random", choices=list(tools.BOT_TYPES))
    play.add_argument("--seed", type=int, default=0)
    play.add_argument("--time-scale", type=float, default=1.0)
    play.add_argument("--no-wait", action="store_true", help="Return right after starting")
    play.add_argument(
        "--record-demos", action="store_true", help="npc_teacher: save demos to data/demos"
    )

    bench = sub.add_parser("benchmark", help="Score detectors over many Unity runs")
    bench.add_argument("name", help="Benchmark name; runs are called <name>_s<seed>")
    bench.add_argument("--seeds", type=int, default=5)
    bench.add_argument("--bots", type=int, default=16)
    bench.add_argument("--duration", type=float, default=120.0)
    bench.add_argument("--time-scale", type=float, default=5.0)
    bench.add_argument("--bot-type", default="random", choices=list(tools.BOT_TYPES))
    bench.add_argument(
        "--rescore", metavar="RUN_PREFIX", help="Only re-score existing runs <prefix>_s*"
    )

    nb = sub.add_parser("npc-benchmark", help="Companion-NPC metrics over many Unity runs")
    nb.add_argument("name")
    nb.add_argument("--bot-type", default="npc", choices=["npc", "npc_teacher"])
    nb.add_argument("--seeds", type=int, default=3)
    nb.add_argument("--pairs", type=int, default=8)
    nb.add_argument("--duration", type=float, default=180.0)
    nb.add_argument("--time-scale", type=float, default=5.0)

    rg = sub.add_parser("regress", help="Build-to-build check: compare run sets <prefix>_s*")
    rg.add_argument("baseline", help="Run-set prefix of the baseline build")
    rg.add_argument("candidate", help="Run-set prefix of the candidate build")
    rg.add_argument("--min-fraction", type=float, default=0.5)
    rg.add_argument("--fail-on-new", action="store_true", help="Exit 1 on new findings (CI)")

    an = sub.add_parser("analyze", help="Find bugs in a run and print JSON")
    an.add_argument("run_id")

    rep = sub.add_parser("report", help="Write heatmap + HTML report for a run")
    rep.add_argument("run_id")

    npc = sub.add_parser("npc-quality", help="Companion-NPC metrics of an npc run")
    npc.add_argument("run_id")

    sub.add_parser("runs", help="List runs")
    sub.add_parser("unity-status", help="Ping the Unity Editor bridge")

    args = parser.parse_args(argv)
    if args.cmd == "synth":
        path = generate_run(runs_dir(), args.run_id, args.bots, args.duration, seed=args.seed)
        print(path)
    elif args.cmd == "playtest":
        started = tools.run_playtest(
            args.bots,
            args.duration,
            args.bot_type,
            args.seed,
            args.time_scale,
            args.run_id,
            record_demos=args.record_demos,
        )
        print(json.dumps(started, indent=2))
        if not args.no_wait:
            timeout = started["expected_wall_time_s"] * 3 + 120
            status = tools.wait_for_run(started["run_id"], timeout_s=timeout)
            print(json.dumps(status, indent=2))
            if status["state"] != "complete":
                raise SystemExit(f"Run did not complete within {timeout:.0f} s")
    elif args.cmd == "benchmark":
        if args.rescore:
            run_ids = sorted(
                r["run_id"]
                for r in tools.list_runs()["runs"]
                if r["run_id"].startswith(args.rescore + "_s")
            )
            summary = benchmark.rescore(args.name, run_ids)
        else:
            seeds = list(range(1, args.seeds + 1))
            summary = benchmark.run_unity(
                args.name, seeds, args.bots, args.duration, args.time_scale, args.bot_type
            )
        print(json.dumps(summary, indent=2))
    elif args.cmd == "analyze":
        print(json.dumps(tools.find_bugs(args.run_id), indent=2))
    elif args.cmd == "report":
        print(json.dumps(tools.make_report(args.run_id), indent=2))
    elif args.cmd == "npc-benchmark":
        seeds = list(range(1, args.seeds + 1))
        summary = benchmark.run_npc_unity(
            args.name, seeds, args.bot_type, args.pairs, args.duration, args.time_scale
        )
        print(json.dumps(summary, indent=2))
    elif args.cmd == "regress":
        res = regression.compare_benchmarks(
            args.baseline, args.candidate, min_fraction=args.min_fraction
        )
        print(json.dumps(res, indent=2))
        if args.fail_on_new and res["new"]:
            raise SystemExit(f"{len(res['new'])} new finding(s): regression")
    elif args.cmd == "npc-quality":
        print(json.dumps(tools.npc_quality(args.run_id), indent=2))
    elif args.cmd == "runs":
        print(json.dumps(tools.list_runs(), indent=2))
    elif args.cmd == "unity-status":
        print(json.dumps(tools.unity_status(), indent=2))


if __name__ == "__main__":
    main()
