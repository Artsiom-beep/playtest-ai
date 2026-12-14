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
    "stuck_trap": "stuck",
    "invisible_wall": "invisible_collision",
    "collider_hole": "fall_through",
    "physics_spike": "physics_anomaly",
    "perf_hotspot": "perf_drop",
    # Visual bugs, found by the screenshot classifier (analysis/visual.py).
    "missing_material": "missing_material",
    "render_hole": "render_hole",
    "stretched_texture": "stretched_texture",
    # Mechanics: rules over game events (analysis/mechanics.py) and wall clips (clipping.py).
    "broken_trigger": "rule_violation",
    "item_not_consumed": "rule_violation",
    "wall_clip": "wall_clip",
}


# Secondary symptoms: other finding kinds a planted bug legitimately causes. They count as
# correct findings for precision (they point at the real bug), but recall still requires the
# expected kind. E.g. bots repeatedly walking into an invisible wall also get "stuck" there,
# a capsule can hang on the edge of a floor hole, and the broken jump pad throws bots out.
SECONDARY_KINDS: dict[PlantedBugKind, set[FindingKind]] = {
    "invisible_wall": {"stuck"},
    "collider_hole": {"stuck"},
    # The 10x jump pad launches bots over the outer walls: they fall out of the world.
    "physics_spike": {"fall_through"},
    # A door that stays shut leaves bots pushing against it.
    "broken_trigger": {"stuck"},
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


def _near(f: Finding, bug: PlantedBug, tolerance: float) -> bool:
    dist = math.hypot(f.position[0] - bug.center[0], f.position[2] - bug.center[2])
    return dist <= bug.radius + tolerance


def _matches(f: Finding, bug: PlantedBug, tolerance: float) -> bool:
    """The finding is the expected detection of this bug (counts for recall)."""
    return f.kind == EXPECTED_KIND[bug.kind] and _near(f, bug, tolerance)


def _explained(f: Finding, bug: PlantedBug, tolerance: float) -> bool:
    """The finding points at this bug, as the main or a secondary symptom (counts for precision)."""
    ok_kinds = {EXPECTED_KIND[bug.kind]} | SECONDARY_KINDS.get(bug.kind, set())
    return f.kind in ok_kinds and _near(f, bug, tolerance)


def evaluate(findings: list[Finding], bugs: list[PlantedBug], tolerance: float = 1.5) -> EvalResult:
    per_bug = {b.bug_id: any(_matches(f, b, tolerance) for f in findings) for b in bugs}
    tp_findings = sum(any(_explained(f, b, tolerance) for b in bugs) for f in findings)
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
