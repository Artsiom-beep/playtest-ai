from __future__ import annotations

import polars as pl

from playtest_ai.analysis.coverage import coverage, not_visited
from playtest_ai.telemetry.schema import VisibleBox


def test_coverage_counts_visited_cells() -> None:
    # One bot walks along x from -20 to 20 at z = 0.5: 20 cells of 2 m in one row of 20.
    xs = [-19.5 + i for i in range(40)]
    frames = pl.DataFrame(
        {"t": [float(i) for i in range(40)], "x": xs, "y": [1.0] * 40, "z": [0.5] * 40}
    )
    c = coverage(frames, by_time=(10.0,))
    assert c["cells_total"] == 400
    assert c["coverage"] == 0.05
    assert c["coverage_at_10s"] == round(6 / 400, 3)


def test_bots_below_the_world_do_not_count() -> None:
    frames = pl.DataFrame({"t": [0.0], "x": [0.0], "y": [-20.0], "z": [0.0]})
    assert coverage(frames)["coverage"] == 0.0


def _walk(xs: list[float], z: float = 1.0, y: float = 1.0) -> pl.DataFrame:
    n = len(xs)
    return pl.DataFrame({"t": [0.1 * i for i in range(n)], "x": xs, "y": [y] * n, "z": [z] * n})


# Two strips of floor, 10 x 1 points each, 2 m apart as Unity writes them; 40 m between them.
STRIPS = [(2.0 * i + 1, 1.0, z) for z in (1.0, 41.0) for i in range(10)]


def test_floor_coverage_counts_only_floor_bots_could_reach() -> None:
    # The play area is a rectangle around both strips; almost all of it is empty air.
    c = coverage(_walk([0.5 * i for i in range(41)]), play_area=(0, 0, 20, 42), walkable=STRIPS)
    assert c["coverage"] < 0.1
    assert c["floor_coverage"] == 0.5


def test_a_bot_on_the_storey_below_did_not_visit_the_one_above() -> None:
    above = [(x, 6.0, z) for x, _, z in STRIPS]
    c = coverage(_walk([1.0, 3.0, 5.0]), play_area=(0, 0, 20, 42), walkable=above)
    assert c["floor_coverage"] == 0.0


def test_not_visited_names_the_place() -> None:
    boxes = [
        VisibleBox(name="Ground", min=(-50, -1, -50), max=(50, 0, 50)),
        VisibleBox(name="Shrine", min=(9, 0, 42), max=(11, 3, 44)),
    ]
    gaps = not_visited(_walk([0.5 * i for i in range(41)]), STRIPS, boxes)
    assert len(gaps) == 1
    assert gaps[0]["near"] == "Shrine"  # not the ground: it is everywhere
    assert gaps[0]["area_m2"] == 40
    assert gaps[0]["position"][2] == 41.0
    assert not_visited(_walk([1.0]), [], boxes) == []
