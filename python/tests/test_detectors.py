from __future__ import annotations

import polars as pl

from playtest_ai.analysis import find_all, find_fall_through, find_stuck
from playtest_ai.evaluation import evaluate


def _frames(rows: list[tuple[float, float, float, float, bool, float]]) -> pl.DataFrame:
    """rows: (t, x, y, z, grounded, input_magnitude) for a single bot."""
    return pl.DataFrame(
        {
            "t": [r[0] for r in rows],
            "bot_id": ["b"] * len(rows),
            "x": [r[1] for r in rows],
            "y": [r[2] for r in rows],
            "z": [r[3] for r in rows],
            "vx": [0.0] * len(rows),
            "vy": [0.0] * len(rows),
            "vz": [0.0] * len(rows),
            "grounded": [r[4] for r in rows],
            "ix": [r[5] for r in rows],
            "iz": [0.0] * len(rows),
            "jump": [0.0] * len(rows),
            "fps": [60.0] * len(rows),
        }
    )


def test_stuck_detected_when_pushing_without_moving() -> None:
    frames = _frames([(i / 10, 5.0, 0.0, 5.0, True, 1.0) for i in range(60)])
    (f,) = find_stuck(frames)
    assert f.kind == "stuck"
    assert f.position[0] == 5.0


def test_standing_still_without_input_is_not_stuck() -> None:
    frames = _frames([(i / 10, 5.0, 0.0, 5.0, True, 0.0) for i in range(60)])
    assert find_stuck(frames) == []


def test_fall_through_reports_last_ground_contact() -> None:
    rows = [(i / 10, i * 0.4, 0.0, 0.0, True, 1.0) for i in range(10)]
    rows += [(1.0 + i / 10, 3.6, -2.0 * i, 0.0, False, 1.0) for i in range(1, 10)]
    (f,) = find_fall_through(_frames(rows), kill_y=-10.0)
    assert f.kind == "fall_through"
    assert abs(f.position[0] - 3.6) < 1e-6


def test_detectors_find_planted_stuck_and_holes(synthetic_run) -> None:
    findings = find_all(synthetic_run, include_anomalies=False)
    result = evaluate(findings, synthetic_run.planted_bugs)
    assert result.per_bug["stuck_corner_1"]
    assert result.per_bug["invisible_wall_1"]
    assert result.per_bug["collider_hole_1"]
