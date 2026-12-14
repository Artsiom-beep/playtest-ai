"""Map coverage: how much of the level the bots actually visited.

Bugs can only be found where bots go, so coverage is the main metric for comparing
the random walker with the RL explorer.
"""

from __future__ import annotations

import numpy as np
import polars as pl

from playtest_ai.analysis.out_of_bounds import ARENA_AREA, ARENA_KILL_Y, PlayArea


def coverage(
    frames: pl.DataFrame,
    cell: float = 2.0,
    by_time: tuple[float, ...] = (30.0, 60.0, 120.0),
    play_area: PlayArea | None = None,
    kill_y: float = ARENA_KILL_Y,
) -> dict[str, float]:
    """Fraction of `cell`-sized XZ cells of the play area visited at least once.

    The play area is a rectangle, so in a non-rectangular scene (L-shaped courtyard) some cells
    can never be visited: compare coverage between bot types on one scene, not across scenes.
    Also reports coverage reached by each time in `by_time` (game seconds), which shows how
    fast a bot type explores, not only how much.
    """
    x0, z0, x1, z1 = play_area or ARENA_AREA
    nx = max(1, int(round((x1 - x0) / cell)))
    nz = max(1, int(round((z1 - z0) / cell)))
    n = nx * nz
    inside = frames.filter(
        (pl.col("x") > x0)
        & (pl.col("x") < x1)
        & (pl.col("z") > z0)
        & (pl.col("z") < z1)
        & (pl.col("y") > kill_y + 5)  # arena: y > -5 as before
    ).with_columns(
        cx=((pl.col("x") - x0) / cell).floor().cast(pl.Int32),
        cz=((pl.col("z") - z0) / cell).floor().cast(pl.Int32),
    )
    result = {"cells_total": float(n)}
    first_visit = inside.group_by("cx", "cz").agg(pl.col("t").min().alias("t0"))
    result["coverage"] = round(first_visit.height / n, 3)
    t0 = first_visit["t0"].to_numpy()
    for limit in by_time:
        result[f"coverage_at_{int(limit)}s"] = round(float(np.sum(t0 <= limit)) / n, 3)
    return result
