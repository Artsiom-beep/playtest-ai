"""Build-to-build regression check over run sets.

One run per build is noisy: random bots find a borderline spot in one run and miss it in the
next. So each build is played with several seeds, findings are grouped across runs, and only
*persistent* groups (present in >= `min_fraction` of the runs) count:

* new   = persistent in the candidate, not near any finding of the baseline -> regression
* fixed = persistent in the baseline, not near any finding of the candidate
"""

from __future__ import annotations

import math
from typing import Any

from pydantic import BaseModel

from playtest_ai.mcp_server import tools


class Group(BaseModel):
    kind: str
    position: tuple[float, float, float]
    runs_present: float  # fraction of runs that had a finding here
    occurrences: int


def _xz_dist(a: tuple[float, float, float], b: tuple[float, float, float]) -> float:
    return math.hypot(a[0] - b[0], a[2] - b[2])


def group_findings(per_run: list[list[dict[str, Any]]], radius: float = 3.0) -> list[Group]:
    """Greedy grouping of findings of the same kind within `radius` m (XZ) across runs."""
    groups: list[dict[str, Any]] = []
    for run_idx, findings in enumerate(per_run):
        for f in findings:
            pos = tuple(f["position"])
            g = next(
                (
                    g
                    for g in groups
                    if g["kind"] == f["kind"] and _xz_dist(g["position"], pos) <= radius
                ),
                None,
            )
            if g is None:
                g = {"kind": f["kind"], "position": pos, "runs": set(), "occ": 0, "pts": []}
                groups.append(g)
            g["runs"].add(run_idx)
            g["occ"] += f["occurrences"]
            g["pts"].append(pos)
            n = len(g["pts"])
            g["position"] = tuple(round(sum(p[i] for p in g["pts"]) / n, 2) for i in range(3))
    n_runs = max(len(per_run), 1)
    return [
        Group(
            kind=g["kind"],
            position=g["position"],
            runs_present=round(len(g["runs"]) / n_runs, 2),
            occurrences=g["occ"],
        )
        for g in groups
    ]


def compare_sets(
    base: list[list[dict[str, Any]]],
    cand: list[list[dict[str, Any]]],
    min_fraction: float = 0.5,
    radius: float = 3.0,
) -> dict[str, Any]:
    base_groups = group_findings(base, radius)
    cand_groups = group_findings(cand, radius)

    def near(g: Group, others: list[Group]) -> bool:
        return any(o.kind == g.kind and _xz_dist(o.position, g.position) <= radius for o in others)

    new = [g for g in cand_groups if g.runs_present >= min_fraction and not near(g, base_groups)]
    fixed = [g for g in base_groups if g.runs_present >= min_fraction and not near(g, cand_groups)]
    return {
        "baseline_runs": len(base),
        "candidate_runs": len(cand),
        "new": [g.model_dump() for g in sorted(new, key=lambda g: -g.runs_present)],
        "fixed": [g.model_dump() for g in sorted(fixed, key=lambda g: -g.runs_present)],
    }


def compare_benchmarks(base_prefix: str, cand_prefix: str, **kwargs: Any) -> dict[str, Any]:
    """Compare run sets <base_prefix>_s* and <cand_prefix>_s* found in data/runs."""

    def findings(prefix: str) -> list[list[dict[str, Any]]]:
        ids = sorted(
            r["run_id"] for r in tools.list_runs()["runs"] if r["run_id"].startswith(prefix + "_s")
        )
        if not ids:
            raise ValueError(f"no runs named {prefix}_s*")
        return [tools.find_bugs(r)["findings"] for r in ids]

    return {
        "baseline": base_prefix,
        "candidate": cand_prefix,
        **compare_sets(findings(base_prefix), findings(cand_prefix), **kwargs),
    }
