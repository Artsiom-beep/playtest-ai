"""Bug detectors over telemetry. Each returns a list of `Finding`."""

from __future__ import annotations

from playtest_ai.analysis.anomalies import find_physics_anomalies
from playtest_ai.analysis.fall_through import find_fall_through
from playtest_ai.analysis.findings import Finding
from playtest_ai.analysis.stuck import find_stuck
from playtest_ai.telemetry.loader import RunData


def find_all(run: RunData, include_anomalies: bool = True) -> list[Finding]:
    findings = find_stuck(run.frames) + find_fall_through(run.frames, run.meta.kill_y)
    if include_anomalies:
        findings += find_physics_anomalies(run.frames, run.events)
    return findings


__all__ = ["Finding", "find_all", "find_fall_through", "find_physics_anomalies", "find_stuck"]
