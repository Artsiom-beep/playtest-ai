"""Fall-through detection: the bot ends up below the world (missing collider, gap in the floor)."""

from __future__ import annotations

from collections.abc import Sequence

import numpy as np
import polars as pl

from playtest_ai.analysis.findings import Finding, cluster_points
from playtest_ai.analysis.out_of_bounds import (
    ARENA_AREA,
    FLOOR_BELOW_KILL_Y,
    PlayArea,
    outside_mask,
)
from playtest_ai.telemetry.schema import VisibleBox


def find_fall_through(
    frames: pl.DataFrame,
    kill_y: float,
    play_area: PlayArea | None = None,
    margin: float = 0.5,
    max_rise_m: float = 8.0,
    visible_boxes: Sequence[VisibleBox] | None = None,
) -> list[Finding]:
    """For every drop below `kill_y`, report where the bot went through the floor: the first
    sample of that fall below `floor_y` (capsule centre 1 m under the floor top = fully inside
    the hole).

    The first version used the last ground contact. That works for walking bots, but the RL
    explorer jumps all the time and its last contact was up to 10 m before the hole.
    Falls that start outside the playable area are `out_of_bounds`, not holes, and are skipped.
    So are falls of a bot that rose more than `max_rise_m` above the floor since it last touched
    the ground: a jump is ~1.8 m, but a broken jump pad throws bots tens of metres up and they
    can land in a gap of a non-rectangular level (inside its bounding box). That is the pad's
    symptom, not a hole where they land. (Height, not airtime: the RL explorer hops non-stop and
    is sampled "grounded" only every few seconds; it fell into a real hole after 3.9 s "in the
    air" in release_mixed_s2.)
    With `visible_boxes`, a fall also counts only where something is drawn above it: a hole in
    the floor is drawn floor without a collider. A level that is not a rectangle has empty
    corners inside its bounding box; a bot that got over a wall and dropped there left the level.
    `floor_y` is 1 m under the floor: kill_y is 10 m under it (Unity's PlayArea).
    """
    area = play_area or ARENA_AREA
    floor_y = kill_y + FLOOR_BELOW_KILL_Y
    hits: list[tuple[float, float, float, float, str]] = []
    for (bot_id,), bot in frames.group_by(["bot_id"], maintain_order=True):
        t = bot["t"].to_numpy()
        pos = bot.select("x", "y", "z").to_numpy()
        outside = outside_mask(bot, area, margin, floor_y)
        grounded = bot["grounded"].to_numpy()
        below = pos[:, 1] < kill_y
        # Rising edges of "below the world".
        starts = np.flatnonzero(below & ~np.concatenate(([False], below[:-1])))
        for s in starts:
            above = np.flatnonzero(pos[:s, 1] >= floor_y)
            k = min(above[-1] + 1, s) if len(above) else s  # first sample under the floor
            if k > 0 and outside[k - 1]:
                continue  # it was already outside the walls above the floor: out_of_bounds
            on_ground = np.flatnonzero(grounded[:k])
            since = on_ground[-1] if len(on_ground) else 0
            if pos[since : k + 1, 1].max() - (floor_y + 1.0) > max_rise_m:
                continue  # thrown, not fallen through (see docstring)
            x, y, z = pos[k]
            if visible_boxes is not None and not _drawn_above(visible_boxes, x, z):
                continue  # nothing drawn here: not a hole in the floor (see docstring)
            hits.append((float(x), float(y), float(z), float(t[k]), str(bot_id)))

    return cluster_points(
        "fall_through",
        hits,
        eps=2.5,
        details="Bot fell below kill_y; position is where it went through the floor.",
    )


def _drawn_above(boxes: Sequence[VisibleBox], x: float, z: float) -> bool:
    return any(b.min[0] <= x <= b.max[0] and b.min[2] <= z <= b.max[2] for b in boxes)
