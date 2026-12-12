"""Physics anomaly detection (baseline): unsupervised outliers in motion features.

TODO(roadmap: phase 3): replace/extend with a sequence autoencoder over trajectories and
measure precision/recall against `physics_spike` planted bugs.
"""

from __future__ import annotations

import numpy as np
import polars as pl
from sklearn.ensemble import IsolationForest

from playtest_ai.analysis.findings import Finding, cluster_points


def motion_features(frames: pl.DataFrame, events: pl.DataFrame) -> pl.DataFrame:
    """Per-frame features: speed, acceleration, vertical speed, implied vs reported speed.

    Frames right after a respawn are dropped: a respawn is a legitimate teleport.
    """
    respawns = events.filter(pl.col("name") == "respawn").select("bot_id", "t")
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


FEATURES = ["speed", "implied_speed", "accel", "vy"]


def find_physics_anomalies(
    frames: pl.DataFrame,
    events: pl.DataFrame,
    contamination: float = 0.002,
    seed: int = 0,
) -> list[Finding]:
    feats = motion_features(frames, events)
    if feats.height < 50:
        return []
    x = feats.select(FEATURES).to_numpy()
    model = IsolationForest(contamination=contamination, random_state=seed)
    labels = model.fit_predict(x)
    outliers = feats.filter(pl.Series(labels == -1))
    hits = [
        (r["x"], r["y"], r["z"], r["t"], r["bot_id"])
        for r in outliers.select("x", "y", "z", "t", "bot_id").iter_rows(named=True)
    ]
    findings = cluster_points(
        "physics_anomaly", hits, eps=3.0, details="Outlier in speed/acceleration (IsolationForest)."
    )
    scores = -model.score_samples(x)
    for f in findings:
        f.score = round(float(np.quantile(scores, 0.99)), 3)
    return findings
