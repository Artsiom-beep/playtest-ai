"""Wall clips: a bot is on one side of a visible wall in one sample and on the other side in the
next, without going around it. Classic for fast movement (dashes, knockback): the collision
check of the ability misses a wall, or physics tunnels through a thin one.

Each pair of consecutive samples of a bot is a straight segment of its capsule centre. It is a
clip when both ends are outside a visible box, the segment passes through the box's footprint
from one face to the opposite one, and the box overlaps the bot's body at that point (not a
floor, step or low wall it went over).
"""

from __future__ import annotations

from collections.abc import Sequence

import numpy as np
import polars as pl

from playtest_ai.analysis.findings import Finding, cluster_points
from playtest_ai.analysis.stuck import BOT_HALF_HEIGHT
from playtest_ai.telemetry.schema import VisibleBox

# Boxes lower than this above the bot's feet are stepped or jumped over, not walls.
STEP_CLEARANCE = 0.6
# Footprint shrunk by this: sliding along a wall face is not passing through it.
MARGIN = 0.05
# Narrower than a bot in both directions: an ornament (a floating pickup), not a wall.
MIN_WALL_M = 0.9
# Samples further apart are not one movement (paused recording).
MAX_GAP_S = 0.25
# A step longer than this is a teleport, not movement: a dash is 5 m, plus 0.25 s of running.
# Old runs did not log teleports (NPC demo episode resets); new ones log a "teleport" event.
MAX_STEP_M = 10.0
# Events after which the next sample is somewhere else on purpose.
TELEPORT_EVENTS = ("respawn", "teleport")


def find_wall_clips(
    frames: pl.DataFrame,
    events: pl.DataFrame,
    visible_boxes: Sequence[VisibleBox],
    min_occurrences: int = 1,
) -> list[Finding]:
    """Moving parts (`dynamic` boxes: doors, pickups) are skipped: walking through an open door
    is fine. So are `tilted` objects, whose box is mostly empty.
    Respawns and teleports are not movement. One finding per wall.

    `min_occurrences` is 1: a step that goes in through one face of a wall and out through the
    opposite one is strong evidence on its own. Over 155 stored runs (arena, courtyard, NPC,
    RL explorer) a single crossing was never a false finding; with 2, a glass pane crossed
    once in a run was missed."""
    walls = [
        b
        for b in visible_boxes
        if not (b.dynamic or b.tilted)
        and max(b.max[0] - b.min[0], b.max[2] - b.min[2]) >= MIN_WALL_M
    ]
    if frames.is_empty() or not walls:
        return []
    respawns = events.filter(pl.col("name").is_in(TELEPORT_EVENTS)) if events.height else events
    hits: list[tuple[float, float, float, float, str, str]] = []
    for (bot_id,), bot in frames.group_by(["bot_id"], maintain_order=True):
        t = bot["t"].to_numpy()
        p = bot.select("x", "y", "z").to_numpy()
        if len(t) < 2:
            continue
        p0, p1, t0, t1 = p[:-1], p[1:], t[:-1], t[1:]
        step = np.hypot(p1[:, 0] - p0[:, 0], p1[:, 2] - p0[:, 2])
        ok = ((t1 - t0) <= MAX_GAP_S) & (step <= MAX_STEP_M)
        if respawns.height:
            rt = respawns.filter(pl.col("bot_id") == bot_id)["t"].to_numpy()
            for r in rt:
                ok &= ~((t0 < r + 1e-6) & (r <= t1 + 1e-6))
        for box in walls:
            for k in np.flatnonzero(ok & _crosses(p0, p1, box)):
                s = _mid_param(p0[k], p1[k], box)
                x, y, z = p0[k] + s * (p1[k] - p0[k])
                hits.append((float(x), float(y), float(z), float(t0[k]), str(bot_id), box.name))

    findings = []
    sizes = {b.name: max(b.max[0] - b.min[0], b.max[2] - b.min[2]) for b in walls}
    for name in sorted({h[5] for h in hits}):
        pts = [h[:5] for h in hits if h[5] == name]
        # eps as long as the wall: all clips through one wall are one finding (one wall to fix).
        eps = max(2.5, sizes[name])
        for f in cluster_points("wall_clip", pts, eps=eps, details=f"passed through '{name}'"):
            if f.occurrences >= min_occurrences:
                findings.append(f)
    return sorted(findings, key=lambda f: -f.occurrences)


def _crosses(p0: np.ndarray, p1: np.ndarray, b: VisibleBox) -> np.ndarray:
    lo = np.array([b.min[0] + MARGIN, b.min[2] + MARGIN])
    hi = np.array([b.max[0] - MARGIN, b.max[2] - MARGIN])
    if (hi <= lo).any():
        return np.zeros(len(p0), dtype=bool)
    a, c = p0[:, [0, 2]], p1[:, [0, 2]]
    inside_a = ((a > lo) & (a < hi)).all(axis=1)
    inside_c = ((c > lo) & (c < hi)).all(axis=1)
    # Slab test: the parameter range where the XZ segment is inside the footprint.
    d = c - a
    with np.errstate(divide="ignore", invalid="ignore"):
        t_lo = np.where(d != 0, (lo - a) / d, -np.inf)
        t_hi = np.where(d != 0, (hi - a) / d, np.inf)
    t_in = np.minimum(t_lo, t_hi)
    t_out = np.maximum(t_lo, t_hi)
    # An axis the segment does not move along: inside only if the start is within the slab.
    still = d == 0
    within = (a > lo) & (a < hi)
    t_in = np.where(still, np.where(within, -np.inf, np.inf), t_in)
    t_out = np.where(still, np.where(within, np.inf, -np.inf), t_out)
    # Clipped to the segment [0, 1]; a segment that misses the box gets enter >= leave.
    enter = np.clip(t_in.max(axis=1), 0.0, 1.0)
    leave = np.clip(t_out.min(axis=1), 0.0, 1.0)
    # Through = in through one face, out through the opposite one (same axis). Cutting a
    # corner (in through x, out through z) is what bots do to the empty corners of a tilted
    # object's axis-aligned box (the arena's ramp).
    same_axis = t_in.argmax(axis=1) == t_out.argmin(axis=1)
    passes = (enter < leave) & ~inside_a & ~inside_c & same_axis
    # Body height at the middle of the crossing must overlap the box (not over or under it).
    s = (enter + leave) / 2
    y = p0[:, 1] + s * (p1[:, 1] - p0[:, 1])
    feet, head = y - BOT_HALF_HEIGHT, y + BOT_HALF_HEIGHT
    body = (b.max[1] > feet + STEP_CLEARANCE) & (b.min[1] < head)
    return passes & body


def _mid_param(a: np.ndarray, c: np.ndarray, b: VisibleBox) -> float:
    """Parameter of the middle of the segment's crossing of the box footprint."""
    lo = np.array([b.min[0], b.min[2]])
    hi = np.array([b.max[0], b.max[2]])
    d = c[[0, 2]] - a[[0, 2]]
    ts = []
    for i in range(2):
        if d[i] != 0:
            ts += [(lo[i] - a[[0, 2]][i]) / d[i], (hi[i] - a[[0, 2]][i]) / d[i]]
    inside = [s for s in ts if 0 <= s <= 1]
    return float(np.mean(inside)) if inside else 0.5
