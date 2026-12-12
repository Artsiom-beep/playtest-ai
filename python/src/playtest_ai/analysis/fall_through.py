"""Fall-through detection: the bot ends up below the world (missing collider, gap in the floor)."""

from __future__ import annotations

import numpy as np
import polars as pl

from playtest_ai.analysis.findings import Finding, cluster_points


def find_fall_through(frames: pl.DataFrame, kill_y: float) -> list[Finding]:
    """For every drop below `kill_y`, report the last grounded position before the fall.

    That position is where the hole is, not where the bot ended up.
    """
    hits: list[tuple[float, float, float, float, str]] = []
    for (bot_id,), bot in frames.group_by(["bot_id"], maintain_order=True):
        t = bot["t"].to_numpy()
        pos = bot.select("x", "y", "z").to_numpy()
        grounded = bot["grounded"].to_numpy()
        below = pos[:, 1] < kill_y
        # Rising edges of "below the world".
        starts = np.flatnonzero(below & ~np.concatenate(([False], below[:-1])))
        for s in starts:
            ground_idx = np.flatnonzero(grounded[:s])
            k = ground_idx[-1] if len(ground_idx) else s
            x, y, z = pos[k]
            hits.append((float(x), float(y), float(z), float(t[k]), str(bot_id)))

    return cluster_points(
        "fall_through",
        hits,
        eps=2.5,
        details="Bot fell below kill_y; position is last ground contact.",
    )
