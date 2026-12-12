"""Map coverage: how much of the level the bots actually visited.

Bugs can only be found where bots go, so coverage is the main metric for comparing
the random walker with the RL explorer.
"""

from __future__ import annotations

import numpy as np
import polars as pl


def coverage(
    frames: pl.DataFrame,
    cell: float = 2.0,
    half_size: float = 20.0,
    by_time: tuple[float, ...] = (30.0, 60.0, 120.0),
) -> dict[str, float]:
    """Fraction of `cell`-sized XZ cells inside ±half_size visited at least once.

    Also reports coverage reached by each time in `by_time` (game seconds), which shows how
    fast a bot type explores, not only how much.
    """
    n = int(round(2 * half_size / cell))
    inside = frames.filter(
        (pl.col("x").abs() < half_size) & (pl.col("z").abs() < half_size) & (pl.col("y") > -5)
    ).with_columns(
        cx=((pl.col("x") + half_size) / cell).floor().cast(pl.Int32),
        cz=((pl.col("z") + half_size) / cell).floor().cast(pl.Int32),
    )
    result = {"cells_total": float(n * n)}
    first_visit = inside.group_by("cx", "cz").agg(pl.col("t").min().alias("t0"))
    result["coverage"] = round(first_visit.height / (n * n), 3)
    t0 = first_visit["t0"].to_numpy()
    for limit in by_time:
        result[f"coverage_at_{int(limit)}s"] = round(float(np.sum(t0 <= limit)) / (n * n), 3)
    return result
