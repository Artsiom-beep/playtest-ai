"""Bug detectors over telemetry. Each returns a list of `Finding`."""

from __future__ import annotations

from playtest_ai.analysis.anomalies import find_physics_anomalies
from playtest_ai.analysis.clipping import find_wall_clips
from playtest_ai.analysis.control import only_in_control
from playtest_ai.analysis.fall_through import find_fall_through
from playtest_ai.analysis.findings import Finding
from playtest_ai.analysis.mechanics import check_rules, default_rules
from playtest_ai.analysis.out_of_bounds import find_out_of_bounds
from playtest_ai.analysis.perf import find_perf_hotspots
from playtest_ai.analysis.stuck import find_invisible_collisions, find_trapped
from playtest_ai.telemetry.loader import RunData


def find_all(run: RunData, include_anomalies: bool = True) -> list[Finding]:
    frames = only_in_control(run.frames, run.events)  # rules see everything: they check events
    findings = (
        find_trapped(frames)
        + find_invisible_collisions(frames, run.visible_boxes, bots_collide=run.meta.bots_collide)
        + find_fall_through(
            frames,
            run.meta.kill_y,
            run.meta.play_area,
            visible_boxes=run.visible_boxes or None,
            events=run.events,
        )
        + find_out_of_bounds(frames, run.meta.play_area, kill_y=run.meta.kill_y)
        + find_perf_hotspots(run.frames)
        + find_wall_clips(frames, run.events, run.visible_boxes)
        + check_rules(run.frames, run.events, default_rules())
    )
    if include_anomalies:
        findings += find_physics_anomalies(frames, run.events, kill_y=run.meta.kill_y)
    return findings


__all__ = [
    "Finding",
    "find_all",
    "only_in_control",
    "find_fall_through",
    "find_invisible_collisions",
    "find_out_of_bounds",
    "find_perf_hotspots",
    "find_physics_anomalies",
    "find_trapped",
    "find_wall_clips",
    "check_rules",
]
