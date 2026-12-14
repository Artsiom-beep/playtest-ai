"""Out-of-bounds detection: a bot gets outside the playable area (over or through a boundary wall).

Not a planted bug: the trained RL explorer found the first one (climbing the NE corner of the
outer walls, see docs/bug-taxonomy.md). Random walkers never did.

The playable area comes from the run's meta (`play_area`): a scene's PlayArea component, or the
bounds of its geometry when it has none. Old runs without it were all on the 40 x 40 m arena.
"""

from __future__ import annotations

import numpy as np
import polars as pl

from playtest_ai.analysis.findings import Finding, cluster_points

PlayArea = tuple[float, float, float, float]  # min x, min z, max x, max z
ARENA_AREA: PlayArea = (-20.0, -20.0, 20.0, 20.0)
ARENA_KILL_Y = -10.0
# kill_y is 10 m under the level's floor (Unity's PlayArea default), so this is 1 m below it.
FLOOR_BELOW_KILL_Y = 9.0


def outside_mask(
    frames: pl.DataFrame, play_area: PlayArea, margin: float, floor_y: float = -1.0
) -> np.ndarray:
    """True where the bot centre is beyond the play area (+ margin) and not under the floor: a
    bot that fell through a hole and drifted past the wall plane below the level is a
    `fall_through`, not an escape."""
    x0, z0, x1, z1 = play_area
    x = frames["x"].to_numpy()
    z = frames["z"].to_numpy()
    y = frames["y"].to_numpy()
    out = (x < x0 - margin) | (x > x1 + margin) | (z < z0 - margin) | (z > z1 + margin)
    return out & (y >= floor_y)


def find_out_of_bounds(
    frames: pl.DataFrame,
    play_area: PlayArea | None = None,
    margin: float = 0.5,
    kill_y: float = ARENA_KILL_Y,
) -> list[Finding]:
    """Report the last in-bounds position before each exit (where the level leaks)."""
    area = play_area or ARENA_AREA
    floor_y = kill_y + FLOOR_BELOW_KILL_Y
    hits: list[tuple[float, float, float, float, str]] = []
    for (bot_id,), bot in frames.group_by(["bot_id"], maintain_order=True):
        t = bot["t"].to_numpy()
        pos = bot.select("x", "y", "z").to_numpy()
        out = outside_mask(bot, area, margin, floor_y)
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
