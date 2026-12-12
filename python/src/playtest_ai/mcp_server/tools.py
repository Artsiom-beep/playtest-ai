"""MCP tool implementations as plain functions (easy to unit-test without an MCP client).

All return JSON-serialisable dicts. Paths are confined to the data directory.
"""

from __future__ import annotations

import re
from datetime import datetime, timezone
from typing import Any

from playtest_ai.analysis import find_all
from playtest_ai.analysis.heatmap import render_heatmap
from playtest_ai.bridge import UnityClient
from playtest_ai.config import run_path, runs_dir
from playtest_ai.evaluation import evaluate
from playtest_ai.reports import write_report
from playtest_ai.telemetry.loader import TELEMETRY_FILE, load_run

_RUN_ID = re.compile(r"^[A-Za-z0-9_.-]{1,64}$")


def _check_run_id(run_id: str) -> str:
    if not _RUN_ID.match(run_id):
        raise ValueError(f"Invalid run id {run_id!r}: use letters, digits, '_', '-', '.'")
    return run_id


def list_runs() -> dict[str, Any]:
    root = runs_dir()
    runs = []
    if root.exists():
        for d in sorted(root.iterdir()):
            f = d / TELEMETRY_FILE
            if f.is_file():
                runs.append({"run_id": d.name, "size_kb": round(f.stat().st_size / 1024, 1)})
    return {"runs": runs}


def find_bugs(run_id: str, include_anomalies: bool = True) -> dict[str, Any]:
    run = load_run(run_path(_check_run_id(run_id)))
    findings = find_all(run, include_anomalies=include_anomalies)
    result: dict[str, Any] = {
        "run_id": run_id,
        "scene": run.meta.scene,
        "findings": [f.model_dump() for f in findings],
    }
    if run.planted_bugs:
        result["evaluation"] = evaluate(findings, run.planted_bugs).model_dump()
    return result


def make_report(run_id: str) -> dict[str, Any]:
    """Render heatmap + HTML report into runs/<run_id>/ and return their paths."""
    folder = run_path(_check_run_id(run_id))
    run = load_run(folder)
    findings = find_all(run)
    png = render_heatmap(run.frames, folder / "heatmap.png", findings, title=f"Run {run_id}")
    ev = evaluate(findings, run.planted_bugs) if run.planted_bugs else None
    html = write_report(run, findings, png, folder / "report.html", ev)
    return {"heatmap": str(png), "report": str(html), "findings": len(findings)}


def compare_runs(baseline_run_id: str, candidate_run_id: str) -> dict[str, Any]:
    """Regression check: findings present in the candidate but not near any baseline finding."""
    base = find_bugs(baseline_run_id)["findings"]
    cand = find_bugs(candidate_run_id)["findings"]

    def near(a: dict[str, Any], b: dict[str, Any]) -> bool:
        ax, _, az = a["position"]
        bx, _, bz = b["position"]
        return a["kind"] == b["kind"] and ((ax - bx) ** 2 + (az - bz) ** 2) ** 0.5 < 3.0

    new = [c for c in cand if not any(near(c, b) for b in base)]
    fixed = [b for b in base if not any(near(b, c) for c in cand)]
    return {"new_findings": new, "fixed_findings": fixed}


def run_playtest(
    bots: int = 8, duration_s: float = 120.0, bot_type: str = "random"
) -> dict[str, Any]:
    """Ask the open Unity Editor to start a playtest. Telemetry appears in runs/<run_id>/."""
    if not 1 <= bots <= 64:
        raise ValueError("bots must be between 1 and 64")
    if not 5 <= duration_s <= 3600:
        raise ValueError("duration_s must be between 5 and 3600")
    if bot_type not in ("random", "explorer"):
        raise ValueError("bot_type must be 'random' or 'explorer'")
    run_id = datetime.now(timezone.utc).strftime("run_%Y%m%d_%H%M%S")
    reply = UnityClient().start_playtest(run_id, bots, duration_s, bot_type)
    return {"run_id": run_id, "unity": reply}


def unity_status() -> dict[str, Any]:
    return UnityClient().status()
