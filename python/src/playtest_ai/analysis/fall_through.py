"""Fall-through detection: the bot goes through a floor that is drawn but not solid.

Two signs: it ends up below the world (`kill_y`), or, for floors with something under them (a
bridge over lava that returns the player to a checkpoint), it drops straight through the drawn
box it should have been standing on.
"""

from __future__ import annotations

from collections.abc import Sequence

import numpy as np
import polars as pl

from playtest_ai.analysis.clipping import MAX_GAP_S, TELEPORT_EVENTS
from playtest_ai.analysis.findings import Finding, cluster_points
from playtest_ai.analysis.out_of_bounds import (
    ARENA_AREA,
    FLOOR_BELOW_KILL_Y,
    PlayArea,
    outside_mask,
)
from playtest_ai.analysis.stuck import BOT_HALF_HEIGHT
from playtest_ai.telemetry.schema import VisibleBox

# The floor a bot falls through is the one it was just walking on: same height, +- a step.
SAME_FLOOR_M = 0.6
# Footprint shrunk by this. A bot at the edge of a solid floor has its centre outside it.
EDGE_M = 0.1
# Falls of the same bot this close in time are one fall seen by both checks.
SAME_FALL_S = 3.0


def find_fall_through(
    frames: pl.DataFrame,
    kill_y: float,
    play_area: PlayArea | None = None,
    margin: float = 0.5,
    max_rise_m: float = 8.0,
    visible_boxes: Sequence[VisibleBox] | None = None,
    events: pl.DataFrame | None = None,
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

    With `events` as well, falls through a drawn floor that end above `kill_y` are added
    (see `_through_drawn_floor`); events are needed to tell a fall from a teleport.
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

    if visible_boxes and events is not None:
        for h in _through_drawn_floor(frames, events, visible_boxes, max_rise_m):
            if not any(h[4] == k[4] and abs(h[3] - k[3]) < SAME_FALL_S for k in hits):
                hits.append(h)

    return cluster_points(
        "fall_through",
        hits,
        eps=2.5,
        details="Bot fell through a drawn floor; position is where it went through.",
    )


def _through_drawn_floor(
    frames: pl.DataFrame,
    events: pl.DataFrame,
    boxes: Sequence[VisibleBox],
    max_rise_m: float,
) -> list[tuple[float, float, float, float, str]]:
    """Drops through a fixed drawn box whose top is at the height the bot last stood on.

    From the moment the feet are under the top until the bot's centre is under the bottom, the
    centre must stay inside the box's footprint: impossible if the box were solid. Falling off
    an edge keeps the centre outside. Moving parts (a ferry) are skipped, as are teleports and
    bots thrown higher than `max_rise_m` (a broken jump pad).
    """
    # `tilted`: the object does not fill its box (a rock, a round floor), so its edge is unknown.
    floors = [b for b in boxes if not (b.dynamic or b.tilted)]
    teleports = events.filter(pl.col("name").is_in(TELEPORT_EVENTS)) if events.height else events
    hits: list[tuple[float, float, float, float, str]] = []
    for (bot_id,), bot in frames.group_by(["bot_id"], maintain_order=True):
        t = bot["t"].to_numpy()
        pos = bot.select("x", "y", "z").to_numpy()
        feet = pos[:, 1] - BOT_HALF_HEIGHT
        grounded = np.flatnonzero(bot["grounded"].to_numpy())
        if not len(grounded):
            continue
        jumps = teleports.filter(pl.col("bot_id") == bot_id)["t"].to_numpy()
        breaks = np.flatnonzero(np.diff(t) > MAX_GAP_S) + 1
        # Each stretch in the air: from the last ground contact to the next one.
        for g, nxt in zip(grounded, [*grounded[1:], len(t)], strict=True):
            end = nxt
            later = breaks[breaks > g]
            if len(later):
                end = min(end, later[0])
            jumped = jumps[jumps > t[g]]
            if len(jumped):
                end = min(end, int(np.searchsorted(t, jumped[0] - 1e-6)))
            air = np.arange(g + 1, end)
            if not len(air) or feet[air].min() > feet[g] - BOT_HALF_HEIGHT:
                continue
            if feet[air].max() - feet[g] > max_rise_m:
                continue  # thrown: lands so fast that it can tunnel through a solid floor
            for b in floors:
                if abs(b.max[1] - feet[g]) > SAME_FLOOR_M:
                    continue
                under = air[pos[air, 1] < b.min[1]]
                if not len(under):
                    continue
                part = np.arange(g + 1, under[0] + 1)
                part = part[feet[part] < b.max[1] - 0.1]
                x, z = pos[part, 0], pos[part, 2]
                inside = (
                    (x > b.min[0] + EDGE_M)
                    & (x < b.max[0] - EDGE_M)
                    & (z > b.min[2] + EDGE_M)
                    & (z < b.max[2] - EDGE_M)
                )
                if inside.all():
                    k = part[0]
                    hits.append((*(float(v) for v in pos[k]), float(t[k]), str(bot_id)))
                    break
    return hits


def _drawn_above(boxes: Sequence[VisibleBox], x: float, z: float) -> bool:
    return any(b.min[0] <= x <= b.max[0] and b.min[2] <= z <= b.max[2] for b in boxes)
