from __future__ import annotations

import polars as pl

from playtest_ai.analysis import (
    find_all,
    find_fall_through,
    find_invisible_collisions,
    find_trapped,
)
from playtest_ai.evaluation import evaluate
from playtest_ai.telemetry.schema import VisibleBox

Row = tuple[float, float, float, float, bool, float]  # t, x, y, z, grounded, input magnitude


def _frames(rows: list[Row], bot_id: str = "b") -> pl.DataFrame:
    n = len(rows)
    return pl.DataFrame(
        {
            "t": [r[0] for r in rows],
            "bot_id": [bot_id] * n,
            "x": [r[1] for r in rows],
            "y": [r[2] for r in rows],
            "z": [r[3] for r in rows],
            "vx": [0.0] * n,
            "vy": [0.0] * n,
            "vz": [0.0] * n,
            "grounded": [r[4] for r in rows],
            "ix": [r[5] for r in rows],
            "iz": [0.0] * n,
            "jump": [0.0] * n,
            "fps": [60.0] * n,
        }
    )


def _blocked_twice(x: float, z: float, bot_id: str = "b") -> pl.DataFrame:
    """Walk, get blocked at (x, z) for 1.5 s, walk away, come back, blocked again."""
    rows: list[Row] = []
    t = 0.0
    for _ in range(2):
        for k in range(10):  # approach
            rows.append((t, x - 5 + 0.5 * k, 1.0, z, True, 1.0))
            t += 0.1
        for _ in range(15):  # blocked
            rows.append((t, x, 1.0, z, True, 1.0))
            t += 0.1
        for k in range(10):  # leave
            rows.append((t, x - 0.2 * k, 1.0, z + 1.0 * k, True, 1.0))
            t += 0.1
    return _frames(rows, bot_id)


def test_trapped_when_cannot_leave_small_area() -> None:
    (f,) = find_trapped(_in_a_nook(13.0, "a"))
    assert f.kind == "stuck"


def _in_a_nook(seconds: float, bot_id: str) -> pl.DataFrame:
    n = int(seconds * 10)
    rows = [(i / 10, 5.0 + 0.3 * (i % 3), 1.0, 5.0, True, 1.0) for i in range(n)]
    rows += [((n + i) / 10, 5.0 + 0.6 * i, 1.0, 5.0, True, 1.0) for i in range(30)]  # walks off
    return _frames(rows, bot_id)


def test_one_bot_that_took_a_while_to_get_out_is_not_a_trap() -> None:
    # On a stranger's game most "stuck" findings were one bot in a nook that then walked off.
    assert find_trapped(_in_a_nook(10.0, "a")) == []
    # Two bots at the same place are more than bad luck.
    (f,) = find_trapped(pl.concat([_in_a_nook(10.0, "a"), _in_a_nook(10.0, "b")]))
    assert f.bot_ids == ["a", "b"]
    assert find_trapped(pl.concat([_in_a_nook(7.0, "a"), _in_a_nook(7.0, "b")])) == []


def test_short_block_is_not_trapped() -> None:
    assert find_trapped(_blocked_twice(0.0, 0.0)) == []


def test_standing_still_without_input_is_not_trapped() -> None:
    rows = [(i / 10, 5.0, 1.0, 5.0, True, 0.0) for i in range(100)]
    assert find_trapped(_frames(rows)) == []


def test_invisible_collision_in_open_space() -> None:
    (f,) = find_invisible_collisions(_blocked_twice(3.0, 3.0), boxes=[])
    assert f.kind == "invisible_collision"
    assert f.occurrences == 2


def test_block_next_to_visible_wall_is_expected() -> None:
    wall = VisibleBox(name="wall", min=(3.4, 0.0, 0.0), max=(4.0, 3.0, 6.0))
    assert find_invisible_collisions(_blocked_twice(3.0, 3.0), boxes=[wall]) == []


def test_floor_under_feet_does_not_explain_a_block() -> None:
    floor = VisibleBox(name="floor", min=(-10.0, -1.0, -10.0), max=(10.0, 0.0, 10.0))
    assert len(find_invisible_collisions(_blocked_twice(3.0, 3.0), boxes=[floor])) == 1


def test_block_by_another_bot_is_expected() -> None:
    blocked = _blocked_twice(3.0, 3.0, "a")
    other = blocked.with_columns(bot_id=pl.lit("b"), x=pl.lit(3.8), ix=pl.lit(0.0))
    both = pl.concat([blocked, other])
    assert find_invisible_collisions(both, boxes=[]) == []
    # Bots that pass through each other cannot be the reason.
    assert len(find_invisible_collisions(both, boxes=[], bots_collide=False)) == 1


def test_fall_through_reports_last_ground_contact() -> None:
    rows = [(i / 10, i * 0.4, 1.0, 0.0, True, 1.0) for i in range(10)]
    rows += [(1.0 + i / 10, 3.6, -2.0 * i, 0.0, False, 1.0) for i in range(1, 10)]
    (f,) = find_fall_through(_frames(rows), kill_y=-10.0)
    assert f.kind == "fall_through"
    assert abs(f.position[0] - 3.6) < 1e-6


def test_detectors_find_planted_bugs_in_synthetic_run(synthetic_run) -> None:
    findings = find_all(synthetic_run, include_anomalies=False)
    result = evaluate(findings, synthetic_run.planted_bugs)
    assert result.per_bug["stuck_trap_1"]
    assert result.per_bug["invisible_wall_1"]
    assert result.per_bug["collider_hole_1"]


def test_secondary_symptom_counts_for_precision_not_recall() -> None:
    from playtest_ai.analysis.findings import Finding
    from playtest_ai.evaluation import evaluate
    from playtest_ai.telemetry.schema import PlantedBug

    wall = PlantedBug(bug_id="w", kind="invisible_wall", center=(0.0, 0.0, 0.0), radius=2.0)
    stuck = Finding(
        kind="stuck", position=(0.5, 1.0, 0.0), occurrences=3, bot_ids=["a"], first_t=1.0
    )
    res = evaluate([stuck], [wall])
    assert res.precision == 1.0
    assert res.recall == 0.0
