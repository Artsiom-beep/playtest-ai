from __future__ import annotations

import polars as pl

from playtest_ai.analysis.coverage import coverage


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
