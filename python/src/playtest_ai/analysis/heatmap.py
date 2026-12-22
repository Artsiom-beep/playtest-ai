"""Position heatmaps on the XZ plane (where bots spend time / get stuck)."""

from __future__ import annotations

from pathlib import Path

import matplotlib

matplotlib.use("Agg")  # headless: used from the MCP server and CI
import matplotlib.pyplot as plt
import numpy as np
import polars as pl

from playtest_ai.analysis.findings import Finding

MARKERS = {
    "stuck": "x",
    "invisible_collision": "D",
    "fall_through": "v",
    "physics_anomaly": "*",
    "perf_drop": "s",
    "out_of_bounds": "^",
    "missing_material": "P",
    "render_hole": "o",
    "stretched_texture": "h",
    "rule_violation": "P",
    "wall_clip": "|",
}


def position_histogram(frames: pl.DataFrame, cell: float = 1.0) -> tuple[np.ndarray, list[float]]:
    x, z = frames["x"].to_numpy(), frames["z"].to_numpy()
    bins_x = np.arange(np.floor(x.min()), np.ceil(x.max()) + cell, cell)
    bins_z = np.arange(np.floor(z.min()), np.ceil(z.max()) + cell, cell)
    hist, _, _ = np.histogram2d(x, z, bins=[bins_x, bins_z])
    return hist, [bins_x[0], bins_x[-1], bins_z[0], bins_z[-1]]


def render_heatmap(
    frames: pl.DataFrame, out: Path, findings: list[Finding] | None = None, title: str = ""
) -> Path:
    above = frames.filter(pl.col("y") > -5)  # ignore bots falling out of the world
    hist, extent = position_histogram(above)
    # The figure follows the level's shape: a long level gets a flat picture.
    aspect = (extent[3] - extent[2]) / max(extent[1] - extent[0], 1e-6)
    map_height = 5.5 * min(max(aspect, 0.3), 1.5)  # inches; the map is about 5.5 wide
    fig, ax = plt.subplots(figsize=(7, map_height + 1.0))
    im = ax.imshow(np.log1p(hist.T), origin="lower", extent=extent, cmap="magma")
    fig.colorbar(im, ax=ax, label="log(1 + samples)", fraction=0.046 * aspect, pad=0.03)
    for f in findings or []:
        ax.scatter(
            f.position[0], f.position[2], marker=MARKERS[f.kind], s=120, c="cyan", label=f.kind
        )
    if findings:
        handles, labels = ax.get_legend_handles_labels()
        uniq = dict(zip(labels, handles, strict=True))
        # Below the map: inside it, the legend hid findings in the upper right.
        ax.legend(
            uniq.values(),
            uniq.keys(),
            loc="upper center",
            bbox_to_anchor=(0.5, -0.55 / map_height),  # under the axis label
            ncol=3,
        )
    ax.set_xlabel("x")
    ax.set_ylabel("z")
    ax.set_title(title or "Bot position density")
    out.parent.mkdir(parents=True, exist_ok=True)
    fig.savefig(out, dpi=110, bbox_inches="tight")
    plt.close(fig)
    return out
