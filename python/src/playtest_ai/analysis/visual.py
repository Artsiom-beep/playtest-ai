"""Visual bug detector: screenshot cells classified as buggy -> located findings.

Each buggy cell has a 3D point (the nearest point its camera rays hit), so cells from many
screenshots and bots that show the same broken spot land in one place and are clustered into
one finding. A spot must be seen in `min_shots` different screenshots: one odd cell is noise, a
bug looks wrong from every angle. One spot is one bug: where findings of different kinds
overlap, only the one seen in most cells is kept (the rim of a render hole looks a little like
a stretched texture, the floor at a crate's foot a little like a hole).
"""

from __future__ import annotations

import math
from pathlib import Path
from typing import Any

import numpy as np
from sklearn.cluster import DBSCAN

from playtest_ai.analysis.findings import Finding
from playtest_ai.telemetry.schema import VISUAL_BUG_KINDS
from playtest_ai.vision.model import NONE, CellData, VisualModel, load_cells

# Defaults when the model has no tuned values (see `tune`).
THRESHOLD = 0.5
MIN_SHOTS = 3
EPS = 1.5
SAME_SPOT_M = 2.5


def find_visual_bugs(
    run_dir: Path,
    model: VisualModel,
    threshold: float | None = None,
    min_shots: int | None = None,
    data: CellData | None = None,
    proba: np.ndarray | None = None,
) -> list[Finding]:
    """Findings for one run. `data`/`proba` let tuning reuse cells it has already scored."""
    tuned = model.info.get("detector", {})
    threshold = threshold if threshold is not None else tuned.get("threshold", THRESHOLD)
    min_shots = min_shots if min_shots is not None else tuned.get("min_shots", MIN_SHOTS)
    data = data if data is not None else load_cells([run_dir])
    proba = proba if proba is not None else model.predict_proba(data.x)
    best = proba.argmax(axis=1)
    findings: list[Finding] = []
    for k, kind in enumerate(model.classes):
        if kind == NONE:
            continue
        sel = (best == k) & (proba[:, k] >= threshold)
        if not sel.any():
            continue
        pts = data.points[sel]
        labels = DBSCAN(eps=EPS, min_samples=1).fit_predict(pts[:, [0, 2]])
        for lab in set(labels):
            m = labels == lab
            shots = set(data.shot[sel][m].tolist())
            if len(shots) < min_shots:
                continue
            centre = np.median(pts[m], axis=0)
            findings.append(
                Finding(
                    kind=kind,  # type: ignore[arg-type]
                    position=(
                        round(float(centre[0]), 2),
                        round(float(centre[1]), 2),
                        round(float(centre[2]), 2),
                    ),
                    occurrences=int(m.sum()),
                    bot_ids=sorted(set(data.bot[sel][m].tolist())),
                    first_t=round(float(data.t[sel][m].min()), 2),
                    score=round(float(proba[sel][m, k].mean()), 3),
                    details=f"seen in {len(shots)} screenshots",
                )
            )
    return _one_per_spot(findings)


def _one_per_spot(findings: list[Finding]) -> list[Finding]:
    kept: list[Finding] = []
    for f in sorted(findings, key=lambda f: -f.occurrences):
        p = (f.position[0], f.position[2])
        if all(math.dist(p, (k.position[0], k.position[2])) > SAME_SPOT_M for k in kept):
            kept.append(f)
    return kept


def tune(
    run_dirs: list[Path],
    thresholds: tuple[float, ...] = (0.5, 0.6, 0.7, 0.8, 0.9),
    min_shots: tuple[int, ...] = (2, 3, 5, 8),
) -> dict[str, Any]:
    """Pick threshold and min_shots by leave-one-run-out over the *training* runs (random bugs):
    each run is scored by a model trained on the others. The test runs (the level's fixed bugs)
    are never used to choose anything, so their score stays an honest estimate."""
    from playtest_ai.evaluation import evaluate  # local: evaluation imports analysis
    from playtest_ai.telemetry.loader import load_run
    from playtest_ai.vision.model import train

    if len(run_dirs) < 2:
        raise ValueError("tuning needs at least 2 training runs")
    counts = {(th, ms): [0, 0, 0] for th in thresholds for ms in min_shots}  # tp, findings, bugs
    for i, held in enumerate(run_dirs):
        model = train(run_dirs[:i] + run_dirs[i + 1 :])
        data = load_cells([held])
        proba = model.predict_proba(data.x)
        bugs = [b for b in load_run(held).planted_bugs if b.kind in VISUAL_BUG_KINDS]
        for th, ms in counts:
            found = find_visual_bugs(held, model, th, ms, data=data, proba=proba)
            ev = evaluate(found, bugs)
            c = counts[(th, ms)]
            c[0] += ev.true_positive_findings
            c[1] += ev.findings
            c[2] += ev.detected
    n_bugs = sum(
        sum(b.kind in VISUAL_BUG_KINDS for b in load_run(d).planted_bugs) for d in run_dirs
    )
    table = []
    for (th, ms), (tp, nf, det) in counts.items():
        recall = det / n_bugs if n_bugs else 0.0
        precision = tp / nf if nf else 0.0
        f1 = 2 * recall * precision / (recall + precision) if recall + precision else 0.0
        table.append(
            {
                "threshold": th,
                "min_shots": ms,
                "recall": round(recall, 3),
                "precision": round(precision, 3),
                "f1": round(f1, 3),
            }
        )
    # Best F1; on ties the stricter setting (fewer false alarms on new levels).
    best = max(table, key=lambda r: (r["f1"], r["threshold"], r["min_shots"]))
    return {"threshold": best["threshold"], "min_shots": best["min_shots"], "cv": table}
