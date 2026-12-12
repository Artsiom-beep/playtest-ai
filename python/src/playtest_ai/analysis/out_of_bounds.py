"""Out-of-bounds detection: a bot gets outside the playable area (over or through a boundary wall).

Not a planted bug: the trained RL explorer found the first one (climbing the NE corner of the
outer walls, see docs/bug-taxonomy.md). Random walkers never did.
"""

from __future__ import annotations

import numpy as np
import polars as pl

from playtest_ai.analysis.findings import Finding, cluster_points


def outside_mask(
    frames: pl.DataFrame, half_size: float, margin: float, floor_y: float = -1.0
) -> np.ndarray:
    """True where the bot centre is beyond the inner face of the outer walls (+ margin) and
    not under the floor: a bot that fell through a hole and drifted past the wall plane below
    the level is a `fall_through`, not an escape."""
    limit = half_size + margin
    x = frames["x"].to_numpy()
    z = frames["z"].to_numpy()
    y = frames["y"].to_numpy()
    return ((np.abs(x) > limit) | (np.abs(z) > limit)) & (y >= floor_y)


def find_out_of_bounds(
    frames: pl.DataFrame, half_size: float = 20.0, margin: float = 0.5
) -> list[Finding]:
    """Report the last in-bounds position before each exit (where the level leaks)."""
    hits: list[tuple[float, float, float, float, str]] = []
    for (bot_id,), bot in frames.group_by(["bot_id"], maintain_order=True):
        t = bot["t"].to_numpy()
        pos = bot.select("x", "y", "z").to_numpy()
        out = outside_mask(bot, half_size, margin)
        # Rising edges of "outside": one exit per edge.
        starts = np.flatnonzero(out & ~np.concatenate(([False], out[:-1])))
        for s in starts:
            k = max(s - 1, 0)
            x, y, z = pos[k]
            hits.append((float(x), float(y), float(z), float(t[k]), str(bot_id)))

    return cluster_points(
        "out_of_bounds",
        hits,
        eps=2.5,
        details="Bot left the playable area; position is the last point inside it.",
    )
