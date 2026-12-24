from __future__ import annotations

import polars as pl

from playtest_ai.analysis import (
    find_all,
    find_fall_through,
    find_invisible_collisions,
    find_trapped,
    only_in_control,
)
from playtest_ai.evaluation import evaluate
from playtest_ai.telemetry.loader import EVENT_SCHEMA, RunData
from playtest_ai.telemetry.schema import SCHEMA_VERSION, Meta, VisibleBox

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


def _dies_and_sinks(control_events: bool) -> tuple[pl.DataFrame, pl.DataFrame]:
    """A bot walks on a drawn floor, dies at 3 s, its body sinks through and lies there until the
    game puts it back at 20 s."""
    rows: list[Row] = []
    for i in range(240):
        t = i / 8
        dead = 3.0 <= t < 20.0
        y = max(1.0 - 4.0 * (t - 3.0), -4.0) if dead else 1.0
        x = 3.0 if dead else (t if t < 3 else (t - 20.0) * 0.5)
        rows.append((t, x, y, 0.0, not dead or y <= -4.0, 1.0))
    log = [(20.0, "b", "teleport", None, None)]
    if control_events:
        log += [(3.0, "b", "control_lost", None, None), (20.0, "b", "control_back", None, None)]
    return _frames(rows), pl.DataFrame(log, schema=EVENT_SCHEMA, orient="row").sort("t")


def test_a_dead_character_is_not_a_bug():
    floor = VisibleBox(name="Swamp", min=(-20, -0.5, -20), max=(20, 0, 20))
    meta = Meta(
        run_id="r",
        schema_version=SCHEMA_VERSION,
        scene="s",
        started_at="2026-12-24T00:00:00Z",
        tick_hz=8,
        bot_count=1,
        kill_y=-50.0,
    )
    found = {}
    for told in (False, True):
        frames, events = _dies_and_sinks(told)
        run = RunData(meta, [], [floor], frames, events)
        found[told] = {f.kind for f in find_all(run, include_anomalies=False)}
    assert {"stuck", "fall_through"} <= found[False]  # without the events it does look like bugs
    assert found[True] == set()


def test_walking_off_a_rock_is_not_a_hole():
    """The rock's box is larger than the rock: its edge is somewhere inside the box."""
    rows: list[Row] = [(i / 8, i / 8 * 4, 1.0, 0.0, True, 1.0) for i in range(17)]  # to x = 8
    rows += [(2 + i / 8, 8 + i / 16, 1.0 - 5 * (i / 8) ** 2, 0.0, False, 1.0) for i in range(1, 14)]
    rows += [(4 + i / 8, 9.0, -14.0, 0.0, True, 1.0) for i in range(8)]
    rock = VisibleBox(name="Rock", min=(-20, -4, -20), max=(20, 0, 20), tilted=True)
    solid = rock.model_copy(update={"tilted": False})
    none = pl.DataFrame(schema=EVENT_SCHEMA)
    assert find_fall_through(_frames(rows), -50.0, visible_boxes=[solid], events=none)
    assert not find_fall_through(_frames(rows), -50.0, visible_boxes=[rock], events=none)


def test_control_spans_are_per_bot_and_end_with_a_respawn():
    frames = pl.DataFrame({"t": [0.0, 1.0, 2.0, 3.0] * 2, "bot_id": ["a"] * 4 + ["b"] * 4})
    events = pl.DataFrame(
        [(1.0, "a", "control_lost", None, None), (3.0, "a", "respawn", None, None)],
        schema=EVENT_SCHEMA,
        orient="row",
    )
    kept = only_in_control(frames, events)
    assert kept.filter(pl.col("bot_id") == "a")["t"].to_list() == [0.0, 3.0]
    assert kept.filter(pl.col("bot_id") == "b").height == 4
    # Never given back: nothing after it counts.
    assert only_in_control(frames, events.head(1)).filter(pl.col("bot_id") == "a").height == 1
