"""Command line: `uv run playtest-ai <command>`."""

from __future__ import annotations

import argparse
import json
from pathlib import Path

from playtest_ai import benchmark, regression
from playtest_ai.analysis import visual
from playtest_ai.config import data_dir, runs_dir
from playtest_ai.mcp_server import tools
from playtest_ai.synthetic import generate_run
from playtest_ai.vision import model as vision_model
from playtest_ai.vision.shots import has_shots

SPEED_HELP = "0 = as fast as possible (default), 0.1-10 = fixed speed"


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
    play.add_argument("--time-scale", type=float, default=0.0, help=SPEED_HELP)
    play.add_argument("--no-wait", action="store_true", help="Return right after starting")
    play.add_argument(
        "--record-demos", action="store_true", help="npc_teacher: save demos to data/demos"
    )
    _visual_args(play)

    bench = sub.add_parser("benchmark", help="Score detectors over many Unity runs")
    bench.add_argument("name", help="Benchmark name; runs are called <name>_s<seed>")
    bench.add_argument("--seeds", type=int, default=5)
    bench.add_argument("--bots", type=int, default=16)
    bench.add_argument("--duration", type=float, default=120.0)
    bench.add_argument("--time-scale", type=float, default=0.0, help=SPEED_HELP)
    bench.add_argument("--bot-type", default="random", choices=list(tools.BOT_TYPES))
    bench.add_argument(
        "--rescore", metavar="RUN_PREFIX", help="Only re-score existing runs <prefix>_s*"
    )
    bench.add_argument("--first-seed", type=int, default=1)
    _visual_args(bench)

    vt = sub.add_parser("visual-train", help="Train the visual bug classifier on screenshots")
    vt.add_argument(
        "train_prefix",
        nargs="+",
        help="Runs <prefix>_s* made with --screenshots --visual-bugs random (one or more scenes)",
    )
    vt.add_argument(
        "--test-prefix", nargs="+", help="Held-out runs (other seeds or scenes): per-cell report"
    )

    nb = sub.add_parser("npc-benchmark", help="Companion-NPC metrics over many Unity runs")
    nb.add_argument("name")
    nb.add_argument("--bot-type", default="npc", choices=["npc", "npc_teacher"])
    nb.add_argument("--seeds", type=int, default=3)
    nb.add_argument("--pairs", type=int, default=8)
    nb.add_argument("--duration", type=float, default=180.0)
    nb.add_argument("--time-scale", type=float, default=0.0, help=SPEED_HELP)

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
            screenshots=args.screenshots,
            visual_bugs=args.visual_bugs,
            scene=args.scene,
            inject_bugs=args.inject_bugs,
        )
        print(json.dumps(started, indent=2))
        if not args.no_wait:
            timeout = tools.run_timeout_s(args.duration, args.time_scale)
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
            seeds = list(range(args.first_seed, args.first_seed + args.seeds))
            summary = benchmark.run_unity(
                args.name,
                seeds,
                args.bots,
                args.duration,
                args.time_scale,
                args.bot_type,
                screenshots=args.screenshots,
                visual_bugs=args.visual_bugs,
                scene=args.scene,
                inject_bugs=args.inject_bugs,
            )
        print(json.dumps(summary, indent=2))
    elif args.cmd == "visual-train":
        print(json.dumps(_visual_train(args.train_prefix, args.test_prefix), indent=2))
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


def _visual_args(p: argparse.ArgumentParser) -> None:
    """Options shared by `playtest` and `benchmark`: scene, injected bugs, screenshots."""
    p.add_argument("--scene", default="", help="Scene name or Assets/ path (default: test arena)")
    p.add_argument(
        "--inject-bugs",
        type=int,
        default=0,
        help="Plant N random gameplay bugs of each kind (mutation testing)",
    )
    p.add_argument(
        "--screenshots", action="store_true", help="Save bot screenshots (visual bug classifier)"
    )
    p.add_argument(
        "--visual-bugs",
        default="planted",
        choices=list(tools.VISUAL_BUG_MODES),
        help="random: replace the level's visual bugs by random ones (training data)",
    )


def _runs_with_prefix(prefix: str) -> list[Path]:
    tools._check_run_id(prefix)
    dirs = sorted(d for d in runs_dir().glob(f"{prefix}_s*") if has_shots(d))
    if not dirs:
        raise SystemExit(f"no runs {prefix}_s* with screenshots in {runs_dir()}")
    return dirs


def _visual_train(train_prefixes: list[str], test_prefixes: list[str] | None) -> dict:
    train_dirs = [d for p in train_prefixes for d in _runs_with_prefix(p)]
    detector = visual.tune(train_dirs)  # leave-one-run-out on the training runs only
    model = vision_model.train(train_dirs)
    model.info["detector"] = detector
    if test_prefixes:
        test_dirs = [d for p in test_prefixes for d in _runs_with_prefix(p)]
        model.info["test_report"] = vision_model.cell_report(model, test_dirs)
    path = vision_model.save(model)
    out = data_dir() / "benchmarks" / "visual_classifier.json"
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(model.info, indent=2), encoding="utf-8")
    return {"model": str(path), "report": str(out), **model.info}


if __name__ == "__main__":
    main()
