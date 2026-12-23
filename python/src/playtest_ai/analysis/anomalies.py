"""Physics anomaly detection (baseline): unsupervised outliers in motion features.

TODO(roadmap: phase 3): replace/extend with a sequence autoencoder over trajectories and
measure precision/recall against `physics_spike` planted bugs.
"""

from __future__ import annotations

import numpy as np
import polars as pl
from sklearn.ensemble import IsolationForest

from playtest_ai.analysis.clipping import TELEPORT_EVENTS
from playtest_ai.analysis.findings import Finding, cluster_points


def motion_features(frames: pl.DataFrame, events: pl.DataFrame) -> pl.DataFrame:
    """Per-frame features: speed, acceleration, vertical speed, implied vs reported speed.

    Frames right after a respawn or a teleport reported by the game are dropped: the jump in
    position is legitimate.
    """
    respawns = events.filter(pl.col("name").is_in(TELEPORT_EVENTS)).select("bot_id", "t")
    # Skip each bot's first second: spawning drops the bot onto the floor.
    frames = frames.filter(pl.col("t") - pl.col("t").min().over("bot_id") > 1.0)
    df = frames.with_columns(
        dt=pl.col("t").diff().over("bot_id"),
        dx=pl.col("x").diff().over("bot_id"),
        dy=pl.col("y").diff().over("bot_id"),
        dz=pl.col("z").diff().over("bot_id"),
        speed=(pl.col("vx") ** 2 + pl.col("vy") ** 2 + pl.col("vz") ** 2).sqrt(),
    ).drop_nulls("dt")
    df = df.with_columns(
        implied_speed=(pl.col("dx") ** 2 + pl.col("dy") ** 2 + pl.col("dz") ** 2).sqrt()
        / pl.col("dt"),
        accel=pl.col("speed").diff().over("bot_id").abs() / pl.col("dt"),
        push=pl.col("speed").diff().over("bot_id") / pl.col("dt"),
    ).drop_nulls("accel")
    if respawns.height:
        df = df.join_asof(
            respawns.rename({"t": "respawn_t"}).sort("respawn_t"),
            left_on="t",
            right_on="respawn_t",
            by="bot_id",
            strategy="backward",
            check_sortedness=False,  # frames are sorted by (bot_id, t) in the loader
        ).filter(pl.col("respawn_t").is_null() | (pl.col("t") - pl.col("respawn_t") > 0.5))
    return df


# How much harder than usual (99th percentile of this run's own changes of speed) a push must be.
# In 138 stored runs all 63 real findings were >= 4.0; 49 of 54 false ones were <= 2.8, among them
# all 47 from a stranger's game, whose player and mushrooms simply jump higher than ours.
MIN_KICK = 3.5
KICK_RADIUS_M = 3.0

FEATURES = ["speed", "implied_speed", "accel", "vy"]


def find_physics_anomalies(
    frames: pl.DataFrame,
    events: pl.DataFrame,
    contamination: float = 0.002,
    seed: int = 0,
    min_bots: int = 2,
    kill_y: float | None = None,
    min_score: float = 0.79,
    min_kick: float = MIN_KICK,
) -> list[Finding]:
    """`min_bots`: a real physics bug is reproducible, so it must affect at least this many
    different bots at the same place. One-off outliers (a single awkward landing) are dropped.

    `kill_y`: frames below it are ignored. A bot there has already fallen out of the world
    (a `fall_through` / `out_of_bounds` finding); its free fall is not a physics bug.

    `min_score`: IsolationForest anomaly score (0.5 = ordinary, near 1 = isolated) a finding
    must reach. `contamination` alone always flags its top 0.2% of frames, even in runs with no
    bug, e.g. the RL explorer's normal jumps. Over 25 benchmark runs every real anomaly scored
    >= 0.81 and every false one <= 0.77.

    `min_kick`: the score only says "rare in this run", and the rarest thing in a healthy game is
    its highest jump. So some frame there must also gain speed `min_kick` times faster than the
    99th percentile of changes in the same run. Gain, not lose: a bot thrown by a broken pad lands
    just as hard somewhere else, and that is still the pad's bug."""
    if kill_y is not None:
        frames = frames.filter(pl.col("y") >= kill_y)
    feats = motion_features(frames, events)
    if feats.height < 50:
        return []
    x = feats.select(FEATURES).to_numpy()
    model = IsolationForest(contamination=contamination, random_state=seed)
    labels = model.fit_predict(x)
    scores = -model.score_samples(x)
    outliers = feats.with_columns(score=pl.Series(scores)).filter(pl.Series(labels == -1))
    hits = [
        (r["x"], r["y"], r["z"], r["t"], r["bot_id"])
        for r in outliers.select("x", "y", "z", "t", "bot_id").iter_rows(named=True)
    ]
    findings = cluster_points(
        "physics_anomaly", hits, eps=3.0, details="Outlier in speed/acceleration (IsolationForest)."
    )
    findings = [f for f in findings if len(f.bot_ids) >= min_bots]
    usual = float(np.quantile(feats["accel"].to_numpy(), 0.99))
    ox, oz, osc = (outliers[c].to_numpy() for c in ("x", "z", "score"))
    kicks = []
    for f in findings:
        near = np.hypot(ox - f.position[0], oz - f.position[2]) <= 3.0
        f.score = round(float(osc[near].max()), 3) if near.any() else 0.0
        there = feats.filter(
            pl.col("bot_id").is_in(f.bot_ids)
            & (
                (pl.col("x") - f.position[0]) ** 2 + (pl.col("z") - f.position[2]) ** 2
                <= KICK_RADIUS_M**2
            )
        )
        kicks.append(float(there["push"].max() or 0.0))
    return [
        f
        for f, kick in zip(findings, kicks, strict=True)
        if f.score >= min_score and kick >= min_kick * usual
    ]
