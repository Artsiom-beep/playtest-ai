"""Common output type of all bug detectors."""

from __future__ import annotations

from typing import Literal

import numpy as np
from pydantic import BaseModel
from sklearn.cluster import DBSCAN

FindingKind = Literal[
    "stuck",
    "invisible_collision",
    "fall_through",
    "physics_anomaly",
    "perf_drop",
    "out_of_bounds",
    # From screenshots (analysis/visual.py):
    "missing_material",
    "render_hole",
    "stretched_texture",
    # Mechanics (analysis/mechanics.py, analysis/clipping.py):
    "rule_violation",
    "wall_clip",
]


class Finding(BaseModel):
    kind: FindingKind
    position: tuple[float, float, float]
    occurrences: int
    bot_ids: list[str]
    first_t: float
    score: float = 1.0
    details: str = ""


def cluster_points(
    kind: FindingKind,
    points: list[tuple[float, float, float, float, str]],
    eps: float = 2.0,
    details: str = "",
) -> list[Finding]:
    """Merge raw (x, y, z, t, bot_id) hits that are close on the XZ plane into one finding each.

    Many bots hitting the same spot is one bug, not many; DBSCAN groups them by location.
    """
    if not points:
        return []
    arr = np.array([(p[0], p[2]) for p in points])
    labels = DBSCAN(eps=eps, min_samples=1).fit_predict(arr)
    findings: list[Finding] = []
    for label in sorted(set(labels)):
        members = [p for p, lab in zip(points, labels, strict=True) if lab == label]
        xyz = np.array([(m[0], m[1], m[2]) for m in members]).mean(axis=0)
        findings.append(
            Finding(
                kind=kind,
                position=(
                    round(float(xyz[0]), 2),
                    round(float(xyz[1]), 2),
                    round(float(xyz[2]), 2),
                ),
                occurrences=len(members),
                bot_ids=sorted({m[4] for m in members}),
                first_t=round(min(m[3] for m in members), 2),
                details=details,
            )
        )
    return sorted(findings, key=lambda f: -f.occurrences)
