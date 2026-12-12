"""Performance hotspots: places on the map that make the whole game slow.

FPS is a property of the frame, not of a bot: when one bot walks into an expensive area,
every bot's sample at that moment shows the drop. So we cannot just average FPS per location.
Instead we attribute frame time to locations with a sparse, non-negative linear model:

    frame_time(t) ≈ base + Σ_cell  w_cell · [some bot is in cell at t]

fitted with Lasso(positive=True). Cells with a large weight are where the cost comes from.
"""

from __future__ import annotations

import numpy as np
import polars as pl
from sklearn.cluster import DBSCAN
from sklearn.linear_model import Lasso

from playtest_ai.analysis.findings import Finding


def frame_times(
    frames: pl.DataFrame, warmup_s: float = 2.0, clip_quantile: float = 0.995
) -> pl.DataFrame:
    """One row per sample time: frame time in ms (median over bots, they share the frame).

    The first `warmup_s` seconds are dropped (entering Play Mode costs >1 s in one frame) and
    the rest is clipped at `clip_quantile`, so one-off hitches cannot dominate the fit.
    """
    ft = (
        frames.filter((pl.col("fps") > 0) & (pl.col("t") >= warmup_s))
        .group_by("t")
        .agg((1000.0 / pl.col("fps")).median().alias("ms"))
        .sort("t")
    )
    if ft.height == 0:
        return ft
    cap = ft["ms"].quantile(clip_quantile)
    return ft.with_columns(pl.col("ms").clip(upper_bound=cap))


def find_perf_hotspots(
    frames: pl.DataFrame,
    cell: float = 2.0,
    min_extra_ms: float = 4.0,
    min_relative: float = 0.3,
    noise_ms: float = 1.0,
    min_samples: int = 10,
    alpha: float = 0.01,
) -> list[Finding]:
    """Areas whose presence adds ≥ `min_extra_ms` and ≥ `min_relative` × the median frame time.

    `noise_ms`: per-cell weights below this are treated as noise before grouping.
    """
    ft = frame_times(frames)
    if ft.height < 50:
        return []
    cells = frames.select(
        "t",
        "bot_id",
        (pl.col("x") / cell).floor().cast(pl.Int32).alias("cx"),
        (pl.col("z") / cell).floor().cast(pl.Int32).alias("cz"),
        "x",
        "y",
        "z",
    )
    counts = cells.group_by("cx", "cz").len()
    keep = counts.filter(pl.col("len") >= min_samples).select("cx", "cz")
    if keep.height == 0:
        return []
    keys = [(int(a), int(b)) for a, b in keep.iter_rows()]
    index = {k: i for i, k in enumerate(keys)}
    t_index = {t: i for i, t in enumerate(ft["t"].to_list())}

    occ = np.zeros((ft.height, len(keys)), dtype=np.float32)
    for t, cx, cz in cells.select("t", "cx", "cz").iter_rows():
        i, j = t_index.get(t), index.get((cx, cz))
        if i is not None and j is not None:
            occ[i, j] = 1.0

    y = ft["ms"].to_numpy()
    base = float(np.median(y))
    model = Lasso(alpha=alpha, positive=True, max_iter=5000)
    model.fit(occ, y - base)
    threshold = max(min_extra_ms, min_relative * base)

    # A hotspot rarely fits one grid cell, so its cost is split over neighbouring cells.
    # Group adjacent cells with a positive weight and judge each group by its total cost.
    cand = [(k, float(w)) for k, w in zip(keys, model.coef_, strict=True) if w > noise_ms]
    if not cand:
        return []
    centers = np.array([((cx + 0.5) * cell, (cz + 0.5) * cell) for (cx, cz), _ in cand])
    labels = DBSCAN(eps=cell * 1.5, min_samples=1).fit_predict(centers)

    findings = []
    for label in sorted(set(labels)):
        group = [c for c, lab in zip(cand, labels, strict=True) if lab == label]
        total = sum(w for _, w in group)
        if total < threshold:
            continue
        ws = np.array([w for _, w in group])
        xy = centers[labels == label]
        cx, cz = (xy * ws[:, None]).sum(axis=0) / ws.sum()
        sub = cells.join(
            pl.DataFrame({"cx": [k[0] for k, _ in group], "cz": [k[1] for k, _ in group]}),
            on=["cx", "cz"],
            how="semi",
        )
        findings.append(
            Finding(
                kind="perf_drop",
                position=(
                    round(float(cx), 2),
                    round(float(sub["y"].mean()), 2),
                    round(float(cz), 2),
                ),
                occurrences=sub.height,
                bot_ids=sorted(sub["bot_id"].unique().to_list()),
                first_t=round(float(sub["t"].min()), 2),
                score=round(total, 2),  # extra milliseconds per frame per bot in the area
                details=f"+{total:.1f} ms/frame per bot here (median frame {base:.1f} ms).",
            )
        )
    return sorted(findings, key=lambda f: -f.score)
