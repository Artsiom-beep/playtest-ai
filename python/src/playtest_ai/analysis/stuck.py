"""Movement-blocking bugs.

Two different questions, two detectors:

* `find_trapped`: the bot wants to move but cannot leave a small area for a long time
  (a pit you cannot jump out of, geometry that pins the capsule). Visibility does not matter:
  being trapped is a bug even if the trap is visible.
* `find_invisible_collisions`: the bot is blocked at a spot where nothing visible explains it
  (collider without renderer). Blocks next to visible geometry are expected (walls are
  supposed to block) and blocks caused by another bot are ignored.
"""

from __future__ import annotations

import numpy as np
import polars as pl

from playtest_ai.analysis.findings import Finding, cluster_points
from playtest_ai.telemetry.schema import VisibleBox

Hit = tuple[float, float, float, float, str]

BOT_RADIUS = 0.4
BOT_HALF_HEIGHT = 1.0


def _per_bot(frames: pl.DataFrame):
    for (bot_id,), bot in frames.group_by(["bot_id"], maintain_order=True):
        t = bot["t"].to_numpy()
        pos = bot.select("x", "y", "z").to_numpy()
        inp = np.hypot(bot["ix"].to_numpy(), bot["iz"].to_numpy())
        grounded = bot["grounded"].to_numpy()
        yield str(bot_id), t, pos, inp, grounded


def _push_speed(frames: pl.DataFrame) -> pl.DataFrame:
    """Per sample: input strength and horizontal speed *in the input direction* (m/s)."""
    inp = (pl.col("ix") ** 2 + pl.col("iz") ** 2).sqrt()
    along = (pl.col("vx") * pl.col("ix") + pl.col("vz") * pl.col("iz")) / pl.max_horizontal(
        inp, pl.lit(1e-6)
    )
    return frames.with_columns(inp=inp, along=along)


def _intervals(flagged: np.ndarray) -> list[tuple[int, int]]:
    """[start, end] index pairs of consecutive True runs."""
    out = []
    i = 0
    n = len(flagged)
    while i < n:
        if not flagged[i]:
            i += 1
            continue
        j = i
        while j + 1 < n and flagged[j + 1]:
            j += 1
        out.append((i, j))
        i = j + 1
    return out


def find_trapped(
    frames: pl.DataFrame,
    radius: float = 2.5,
    min_duration_s: float = 12.0,
    shared_duration_s: float = 9.0,
    min_input: float = 0.5,
) -> list[Finding]:
    """Bots stayed within `radius` (XZ) while trying to move: one for `min_duration_s`, or two
    of them at the same place for `shared_duration_s` each.

    Shorter is just clumsy: at 6 s (the first version) 162 of 187 findings in 55 stored runs
    were bots that needed a while to get out of a corner and then walked on. With these limits
    25 are left, and all 25 planted traps are still found."""
    alone = _trapped_hits(frames, radius, min_duration_s, min_input)
    findings = _cluster_trapped(alone)
    for f in _cluster_trapped(_trapped_hits(frames, radius, shared_duration_s, min_input)):
        far = all(np.hypot(f.position[0] - g[0], f.position[2] - g[2]) > 3.0 for g in alone)
        if len(f.bot_ids) >= 2 and far:
            findings.append(f)
    return findings


def _cluster_trapped(hits: list[Hit]) -> list[Finding]:
    return cluster_points(
        "stuck", hits, eps=3.0, details="Bot could not leave a small area while trying to move."
    )


def _trapped_hits(
    frames: pl.DataFrame, radius: float, min_duration_s: float, min_input: float
) -> list[Hit]:
    hits: list[Hit] = []
    for bot_id, t, pos, inp, _ in _per_bot(frames):
        xz = pos[:, [0, 2]]
        start = np.searchsorted(t, t - min_duration_s - 1e-3, side="left")
        flagged = np.zeros(len(t), dtype=bool)
        for i in range(len(t)):
            j = start[i]
            if t[i] - t[j] < min_duration_s * 0.9:
                continue
            if inp[j : i + 1].mean() < min_input:
                continue
            spread = np.linalg.norm(xz[j : i + 1] - xz[i], axis=1).max()
            flagged[i] = spread <= radius
        for a, _b in _intervals(flagged):
            x, y, z = pos[a]
            hits.append((float(x), float(y), float(z), float(t[a]), bot_id))
    return hits


def _pushing_hits(
    frames: pl.DataFrame, min_input: float, max_along: float, min_duration_s: float
) -> list[Hit]:
    """Grounded bot pushes (input >= min_input) but makes < max_along m/s of progress in the
    input direction. Catches blocks where a frictionless capsule slides *along* an obstacle,
    which the displacement rule misses."""
    hits: list[Hit] = []
    f = _push_speed(frames)
    for (bot_id,), bot in f.group_by(["bot_id"], maintain_order=True):
        t = bot["t"].to_numpy()
        flagged = (
            bot["grounded"].to_numpy()
            & (bot["inp"].to_numpy() >= min_input)
            & (bot["along"].to_numpy() < max_along)
        )
        pos = bot.select("x", "y", "z").to_numpy()
        for a, b in _intervals(flagged):
            if t[b] - t[a] >= min_duration_s:
                x, y, z = pos[a]
                hits.append((float(x), float(y), float(z), float(t[a]), str(bot_id)))
    return hits


def _blocked_hits(
    frames: pl.DataFrame,
    window_s: float,
    max_displacement: float,
    min_input: float,
    min_duration_s: float,
) -> list[Hit]:
    hits: list[Hit] = []
    for bot_id, t, pos, inp, grounded in _per_bot(frames):
        xz = pos[:, [0, 2]]
        # -1e-3: float sample times (0.1 * k) must still include the boundary sample.
        start = np.searchsorted(t, t - window_s - 1e-3, side="left")
        flagged = np.zeros(len(t), dtype=bool)
        for i in range(len(t)):
            j = start[i]
            if t[i] - t[j] < window_s * 0.9 or not grounded[i]:
                continue
            moved = np.linalg.norm(xz[i] - xz[j])  # horizontal only: jumping is not moving
            flagged[i] = moved < max_displacement and inp[j : i + 1].mean() >= min_input
        for a, b in _intervals(flagged):
            if t[b] - t[a] >= min_duration_s:
                x, y, z = pos[a]
                hits.append((float(x), float(y), float(z), float(t[a]), bot_id))
    return hits


def _explained_by_geometry(hit: Hit, boxes: list[VisibleBox], margin: float) -> bool:
    x, y, z = hit[0], hit[1], hit[2]
    body_lo, body_hi = y - BOT_HALF_HEIGHT + 0.25, y + BOT_HALF_HEIGHT  # ignore the floor underfoot
    for b in boxes:
        if b.max[1] <= body_lo or b.min[1] >= body_hi:
            continue
        dx = max(b.min[0] - x, 0.0, x - b.max[0])
        dz = max(b.min[2] - z, 0.0, z - b.max[2])
        if (dx * dx + dz * dz) ** 0.5 <= BOT_RADIUS + margin:
            return True
    return False


def _explained_by_other_bot(hit: Hit, frames: pl.DataFrame, clearance: float) -> bool:
    x, _, z, t, bot_id = hit
    near = frames.filter(
        (pl.col("bot_id") != bot_id)
        & ((pl.col("t") - t).abs() <= 0.5)
        & (((pl.col("x") - x) ** 2 + (pl.col("z") - z) ** 2) <= clearance**2)
    )
    return near.height > 0


def find_invisible_collisions(
    frames: pl.DataFrame,
    boxes: list[VisibleBox],
    window_s: float = 0.8,
    max_displacement: float = 0.25,
    min_input: float = 0.5,
    min_duration_s: float = 0.3,
    margin: float = 0.7,
    bot_clearance: float = 1.5,
    max_along: float = 0.5,
    bots_collide: bool = True,
) -> list[Finding]:
    candidates = _blocked_hits(frames, window_s, max_displacement, min_input, min_duration_s)
    if {"vx", "vz"} <= set(frames.columns):
        candidates += _pushing_hits(frames, min_input, max_along, min_duration_s)
    hits = [
        h
        for h in candidates
        if not _explained_by_geometry(h, boxes, margin)
        and not (bots_collide and _explained_by_other_bot(h, frames, bot_clearance))
    ]
    findings = cluster_points(
        "invisible_collision",
        hits,
        eps=2.5,
        details="Blocked where no visible geometry or other bot explains it.",
    )
    # One block can be a fluke (physics jitter); a bug blocks repeatedly.
    return [f for f in findings if f.occurrences >= 2]
