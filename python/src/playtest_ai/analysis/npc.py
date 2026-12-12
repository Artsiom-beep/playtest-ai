"""Quality metrics for the companion NPC.

A run with bot_type "npc" spawns pairs `leader_XX` (a random walker playing the "player") and
`npc_XX` (the companion following it). Good companion = stays in the comfort band around its
leader and does not fall off the level.
"""

from __future__ import annotations

import statistics

import polars as pl

from playtest_ai.telemetry.loader import RunData


def npc_metrics(run: RunData, band: tuple[float, float] = (2.0, 5.0)) -> dict[str, float]:
    f = run.frames
    npcs = sorted(b for b in f["bot_id"].unique().to_list() if b.startswith("npc_"))
    if not npcs:
        raise ValueError("run has no npc_XX bots")

    in_band, mean_dist, far = [], [], []
    for npc in npcs:
        leader = "leader_" + npc.removeprefix("npc_")
        pair = (
            f.filter(pl.col("bot_id") == npc)
            .select("t", "x", "y", "z")
            .join(
                f.filter(pl.col("bot_id") == leader).select("t", lx="x", ly="y", lz="z"),
                on="t",
            )
            .with_columns(
                d=((pl.col("x") - pl.col("lx")) ** 2 + (pl.col("z") - pl.col("lz")) ** 2).sqrt()
            )
        )
        if pair.height == 0:
            continue
        d = pair["d"]
        in_band.append(float(((d >= band[0]) & (d <= band[1])).mean()))
        mean_dist.append(float(d.mean()))
        far.append(float((d > 3 * band[1]).mean()))

    minutes = max(f["t"].max() / 60.0, 1e-9)
    ev = run.events.filter(pl.col("bot_id").str.starts_with("npc_"))
    falls = ev.filter(pl.col("name") == "fell_out_of_world").height
    gave_up = ev.filter(pl.col("name") == "gave_up").height
    return {
        "pairs": len(in_band),
        "time_in_band": round(statistics.fmean(in_band), 3),
        "mean_distance": round(statistics.fmean(mean_dist), 2),
        "time_lost": round(statistics.fmean(far), 3),  # farther than 3x the band
        "falls_per_npc_minute": round(falls / len(in_band) / minutes, 3),
        "gave_up_per_npc_minute": round(gave_up / len(in_band) / minutes, 3),
    }
