"""Fall-through detection: the bot ends up below the world (missing collider, gap in the floor)."""

from __future__ import annotations

import numpy as np
import polars as pl

from playtest_ai.analysis.findings import Finding, cluster_points
from playtest_ai.analysis.out_of_bounds import outside_mask


def find_fall_through(
    frames: pl.DataFrame,
    kill_y: float,
    half_size: float = 20.0,
    margin: float = 0.5,
    floor_y: float = -1.0,
) -> list[Finding]:
    """For every drop below `kill_y`, report where the bot went through the floor: the first
    sample of that fall below `floor_y` (capsule centre 1 m under the floor top = fully inside
    the hole).

    The first version used the last ground contact. That works for walking bots, but the RL
    explorer jumps all the time and its last contact was up to 10 m before the hole.
    Falls that start outside the playable area are `out_of_bounds`, not holes, and are skipped.
    """
    hits: list[tuple[float, float, float, float, str]] = []
    for (bot_id,), bot in frames.group_by(["bot_id"], maintain_order=True):
        t = bot["t"].to_numpy()
        pos = bot.select("x", "y", "z").to_numpy()
        outside = outside_mask(bot, half_size, margin, floor_y)
        below = pos[:, 1] < kill_y
        # Rising edges of "below the world".
        starts = np.flatnonzero(below & ~np.concatenate(([False], below[:-1])))
        for s in starts:
            above = np.flatnonzero(pos[:s, 1] >= floor_y)
            k = min(above[-1] + 1, s) if len(above) else s  # first sample under the floor
            if k > 0 and outside[k - 1]:
                continue  # it was already outside the walls above the floor: out_of_bounds
            x, y, z = pos[k]
            hits.append((float(x), float(y), float(z), float(t[k]), str(bot_id)))

    return cluster_points(
        "fall_through",
        hits,
        eps=2.5,
        details="Bot fell below kill_y; position is where it went through the floor.",
    )
