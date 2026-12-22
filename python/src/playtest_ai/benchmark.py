"""Benchmark the detectors over many runs: mean ± std recall/precision, per-bug detection rate.

One run proves little (bots are random). A benchmark runs N seeds through the Unity bridge,
or re-scores runs already on disk after a detector change, and writes a JSON + Markdown table
to data/benchmarks/<name>.*.
"""

from __future__ import annotations

import json
import statistics
import time
from pathlib import Path
from typing import Any

import httpx

from playtest_ai.bridge.unity_client import UnityBridgeError
from playtest_ai.config import data_dir
from playtest_ai.mcp_server import tools


def summarize(results: list[dict[str, Any]]) -> dict[str, Any]:
    """`results`: find_bugs() outputs that include an `evaluation`."""
    evals = [r["evaluation"] for r in results if "evaluation" in r]
    if not evals:
        raise ValueError("no evaluated runs")

    def stat(key: str) -> dict[str, float]:
        vals = [e[key] for e in evals]
        return {
            "mean": round(statistics.fmean(vals), 3),
            "std": round(statistics.pstdev(vals), 3),
            "min": round(min(vals), 3),
        }

    bug_ids = sorted({b for e in evals for b in e["per_bug"]})
    per_bug = {
        b: round(sum(e["per_bug"].get(b, False) for e in evals) / len(evals), 3) for b in bug_ids
    }
    kinds: dict[str, int] = {}
    for r in results:
        for f in r["findings"]:
            kinds[f["kind"]] = kinds.get(f["kind"], 0) + 1
    cov = [r["coverage"]["coverage"] for r in results if "coverage" in r]
    return {
        "runs": len(evals),
        "coverage": round(statistics.fmean(cov), 3) if cov else None,
        "recall": stat("recall"),
        "precision": stat("precision"),
        "findings_per_run": round(statistics.fmean(e["findings"] for e in evals), 2),
        "detection_rate_per_bug": per_bug,
        "findings_by_kind": kinds,
    }


def to_markdown(name: str, summary: dict[str, Any], config: dict[str, Any]) -> str:
    r, p = summary["recall"], summary["precision"]
    cov = f"{summary['coverage']:.0%}" if summary.get("coverage") is not None else "n/a"
    lines = [
        f"### Benchmark `{name}`",
        "",
        f"Config: {json.dumps(config)}",
        "",
        "| Runs | Recall (mean ± std) | Precision (mean ± std) | Findings / run | Map coverage |",
        "|---|---|---|---|---|",
        f"| {summary['runs']} | {r['mean']:.0%} ± {r['std']:.0%} | "
        f"{p['mean']:.0%} ± {p['std']:.0%} | {summary['findings_per_run']} | {cov} |",
        "",
        "| Planted bug | Detected in % of runs |",
        "|---|---|",
    ]
    lines += [f"| {b} | {v:.0%} |" for b, v in summary["detection_rate_per_bug"].items()]
    return "\n".join(lines) + "\n"


def save(name: str, summary: dict[str, Any], config: dict[str, Any], run_ids: list[str]) -> Path:
    out = data_dir() / "benchmarks"
    out.mkdir(parents=True, exist_ok=True)
    payload = {"name": name, "config": config, "run_ids": run_ids, "summary": summary}
    (out / f"{name}.json").write_text(json.dumps(payload, indent=2), encoding="utf-8")
    md = out / f"{name}.md"
    md.write_text(to_markdown(name, summary, config), encoding="utf-8")
    return md


def rescore(name: str, run_ids: list[str]) -> dict[str, Any]:
    """Re-run the current detectors on runs already on disk (no Unity needed)."""
    results = [tools.find_bugs(r) for r in run_ids]
    summary = summarize(results)
    save(name, summary, {"rescored": True}, run_ids)
    return summary


def run_unity(
    name: str,
    seeds: list[int],
    bots: int = 16,
    duration_s: float = 120.0,
    time_scale: float = 0.0,
    bot_type: str = "random",
    screenshots: bool = False,
    visual_bugs: str = "planted",
    scene: str = "",
    inject_bugs: int = 0,
) -> dict[str, Any]:
    """Run one Unity playtest per seed through the Editor bridge, then score them all."""
    config = {
        "bots": bots,
        "duration_s": duration_s,
        "time_scale": time_scale,
        "bot_type": bot_type,
        "seeds": seeds,
        "screenshots": screenshots,
        "visual_bugs": visual_bugs,
        "scene": scene,
        "inject_bugs": inject_bugs,
    }
    run_ids = []
    for seed in seeds:
        run_id = f"{name}_s{seed}"
        _wait_until_idle(timeout_s=300)
        print(f"[benchmark] {run_id}: starting", flush=True)
        tools.run_playtest(
            bots,
            duration_s,
            bot_type,
            seed,
            time_scale,
            run_id,
            screenshots=screenshots,
            visual_bugs=visual_bugs,
            scene=scene,
            inject_bugs=inject_bugs,
        )
        status = tools.wait_for_run(run_id, timeout_s=tools.run_timeout_s(duration_s, time_scale))
        if status["state"] != "complete":
            raise RuntimeError(f"run {run_id} did not complete: {status}")
        _wait_until_idle()
        run_ids.append(run_id)
    if visual_bugs == "random" and not inject_bugs:
        return {"runs": run_ids}  # training data for the visual classifier, not a benchmark
    return score(name, config, run_ids)


def score(name: str, config: dict[str, Any], run_ids: list[str]) -> dict[str, Any]:
    """Analyse runs already on disk and save the benchmark (also for runs of other scenes)."""
    results = [tools.find_bugs(r) for r in run_ids]
    summary = summarize(results)
    save(name, summary, config, run_ids)
    return summary


def _wait_until_idle(timeout_s: float = 60.0) -> None:
    """Wait until the bridge answers and the Editor is not in Play Mode.

    Needed between runs (the run is written before Play Mode exits) and at the start: a freshly
    launched headless Editor may still be importing assets.
    """
    deadline = time.monotonic() + timeout_s
    while time.monotonic() < deadline:
        try:
            status = tools.unity_status()
            if status.get("ready", True) and not status.get("playing", False):
                return
        except (UnityBridgeError, httpx.HTTPError):
            pass  # not up yet
        time.sleep(0.2)
    raise RuntimeError(f"Unity bridge not idle after {timeout_s:.0f} s")


def run_npc_unity(
    name: str,
    seeds: list[int],
    bot_type: str = "npc",
    pairs: int = 8,
    duration_s: float = 180.0,
    time_scale: float = 0.0,
) -> dict[str, Any]:
    """Companion-NPC benchmark: same seeds for "npc" (trained) and "npc_teacher" (scripted)."""
    if bot_type not in ("npc", "npc_teacher"):
        raise ValueError("bot_type must be 'npc' or 'npc_teacher'")
    run_ids = []
    for seed in seeds:
        run_id = f"{name}_s{seed}"
        _wait_until_idle(timeout_s=300)
        print(f"[npc-benchmark] {run_id}: starting", flush=True)
        tools.run_playtest(pairs, duration_s, bot_type, seed, time_scale, run_id)
        status = tools.wait_for_run(run_id, timeout_s=tools.run_timeout_s(duration_s, time_scale))
        if status["state"] != "complete":
            raise RuntimeError(f"run {run_id} did not complete: {status}")
        run_ids.append(run_id)
    _wait_until_idle()
    return save_npc(name, [tools.npc_quality(r) for r in run_ids], {"bot_type": bot_type})


def summarize_npc(results: list[dict[str, Any]]) -> dict[str, float]:
    keys = [k for k, v in results[0].items() if isinstance(v, (int, float)) and k != "pairs"]
    return {k: round(statistics.fmean(r[k] for r in results), 3) for k in keys}


def save_npc(name: str, results: list[dict[str, Any]], config: dict[str, Any]) -> dict[str, Any]:
    summary = summarize_npc(results)
    out = data_dir() / "benchmarks"
    out.mkdir(parents=True, exist_ok=True)
    payload = {"name": name, "config": config, "runs": results, "summary": summary}
    (out / f"{name}.json").write_text(json.dumps(payload, indent=2), encoding="utf-8")
    return summary
