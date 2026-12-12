"""Stuck detection: the bot keeps trying to move but its position does not change."""

from __future__ import annotations

import numpy as np
import polars as pl

from playtest_ai.analysis.findings import Finding, cluster_points


def find_stuck(
    frames: pl.DataFrame,
    window_s: float = 2.0,
    max_displacement: float = 0.3,
    min_input: float = 0.5,
    min_duration_s: float = 1.5,
) -> list[Finding]:
    """Flag intervals where, over the last `window_s` seconds, the bot moved less than
    `max_displacement` metres while its mean input magnitude was at least `min_input`.

    Each interval that lasts `min_duration_s` or more becomes one raw hit; hits are then
    clustered by location.
    """
    hits: list[tuple[float, float, float, float, str]] = []
    for (bot_id,), bot in frames.group_by(["bot_id"], maintain_order=True):
        t = bot["t"].to_numpy()
        pos = bot.select("x", "y", "z").to_numpy()
        inp = np.hypot(bot["ix"].to_numpy(), bot["iz"].to_numpy())
        # Index of the frame `window_s` seconds earlier for every frame.
        start = np.searchsorted(t, t - window_s, side="left")
        flagged = np.zeros(len(t), dtype=bool)
        for i in range(len(t)):
            j = start[i]
            if t[i] - t[j] < window_s * 0.9:  # not enough history yet
                continue
            moved = np.linalg.norm(pos[i] - pos[j])
            if moved < max_displacement and inp[j : i + 1].mean() >= min_input:
                flagged[i] = True
        hits.extend(_intervals_to_hits(str(bot_id), t, pos, flagged, min_duration_s))

    return cluster_points("stuck", hits, details="Bot pushes against geometry but does not move.")


def _intervals_to_hits(
    bot_id: str, t: np.ndarray, pos: np.ndarray, flagged: np.ndarray, min_duration_s: float
) -> list[tuple[float, float, float, float, str]]:
    hits = []
    i = 0
    while i < len(flagged):
        if not flagged[i]:
            i += 1
            continue
        j = i
        while j + 1 < len(flagged) and flagged[j + 1]:
            j += 1
        if t[j] - t[i] >= min_duration_s:
            x, y, z = pos[i]
            hits.append((float(x), float(y), float(z), float(t[i]), bot_id))
        i = j + 1
    return hits
