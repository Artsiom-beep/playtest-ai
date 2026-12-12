"""Score detectors against bugs planted in the level on purpose (ground truth).

This is how the project proves the detectors work: "found 17 of 20 planted bugs, 8% false
positives" instead of "looks right to me".
"""

from __future__ import annotations

import math

from pydantic import BaseModel

from playtest_ai.analysis.findings import Finding, FindingKind
from playtest_ai.telemetry.schema import PlantedBug, PlantedBugKind

# Which finding kind is the correct detection of each planted bug kind.
EXPECTED_KIND: dict[PlantedBugKind, FindingKind] = {
    "stuck_corner": "stuck",
    "invisible_wall": "stuck",
    "collider_hole": "fall_through",
    "physics_spike": "physics_anomaly",
}


class EvalResult(BaseModel):
    planted: int
    detected: int
    findings: int
    true_positive_findings: int
    recall: float
    precision: float
    missed: list[str]
    per_bug: dict[str, bool]


def _matches(f: Finding, bug: PlantedBug, tolerance: float) -> bool:
    if f.kind != EXPECTED_KIND[bug.kind]:
        return False
    dist = math.hypot(f.position[0] - bug.center[0], f.position[2] - bug.center[2])
    return dist <= bug.radius + tolerance


def evaluate(findings: list[Finding], bugs: list[PlantedBug], tolerance: float = 1.5) -> EvalResult:
    per_bug = {b.bug_id: any(_matches(f, b, tolerance) for f in findings) for b in bugs}
    tp_findings = sum(any(_matches(f, b, tolerance) for b in bugs) for f in findings)
    detected = sum(per_bug.values())
    return EvalResult(
        planted=len(bugs),
        detected=detected,
        findings=len(findings),
        true_positive_findings=tp_findings,
        recall=round(detected / len(bugs), 3) if bugs else 1.0,
        precision=round(tp_findings / len(findings), 3) if findings else 1.0,
        missed=[bug_id for bug_id, ok in per_bug.items() if not ok],
        per_bug=per_bug,
    )
