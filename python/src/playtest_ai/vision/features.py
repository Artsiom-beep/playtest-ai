"""Per-cell features of a screenshot: what the cell looks like, and where it is in 3D.

A visual bug is often "looks like X where the geometry says Y": a render hole looks like a pit
but the floor is there (the camera ray hits it at floor height); a stretched texture is floor
with fewer edges than the floor around it at the same distance. So each cell gets colour and
texture statistics, plus geometry from the cell's camera ray (a depth buffer in a real game),
plus how it differs from ordinary floor cells in the same image row (= similar distance).
"""

from __future__ import annotations

import warnings
from collections.abc import Callable

import numpy as np

from playtest_ai.telemetry.schema import Shot

FEATURE_NAMES = [
    "mean_r",
    "mean_g",
    "mean_b",
    "std_r",
    "std_g",
    "std_b",
    "saturation",
    "value",
    "magenta",  # min(r, b) - g: the colour of Unity's error shader
    "grad_x",
    "grad_y",
    "grad_anisotropy",
    "row",
    "col",
    "has_hit",
    "distance",
    "hit_height",
    "floor_level",
    "value_vs_row",
    "grad_x_vs_row",
    "grad_y_vs_row",
    # Edge structure (structure tensor). A checker floor has edges in two directions; a
    # stretched texture has them in one (high coherence), and fewer of them (low energy).
    "edge_energy",
    "coherence",
    "orient_cos",
    "orient_sin",
    # The same over the 3 x 3 cells around the cell (48 x 48 px): one 16 px cell close to the
    # camera holds less than one checker square, so it cannot show a stretch on its own.
    "ctx_edge_energy",
    "ctx_coherence",
    "ctx_orient_cos",
    "ctx_orient_sin",
    "value_vs_ctx",
    "edge_energy_vs_ctx",
    # Geometry from the 4 x 4 sub-rays and the neighbours' centre rays.
    "near_distance",
    "near_height",
    "depth_gap",  # centre-ray distance - nearest distance: an object edge inside the cell
    "ctx_min_height",  # a real pit has deep hit points around it; a render hole does not
    "ctx_max_height",
]
NO_HIT_DISTANCE = 60.0
FLOOR_TOLERANCE = 0.15


def _tensor(jxx: np.ndarray, jyy: np.ndarray, jxy: np.ndarray) -> list[np.ndarray]:
    """energy, coherence (0 = no main direction, 1 = one direction), orientation (cos, sin 2θ)."""
    energy = jxx + jyy
    diff = np.sqrt((jxx - jyy) ** 2 + 4 * jxy**2)
    coherence = diff / (energy + 1e-6)
    return [energy, coherence, (jxx - jyy) / (diff + 1e-6), 2 * jxy / (diff + 1e-6)]


def _neighbourhood_sum(v: np.ndarray, g: int) -> np.ndarray:
    """Sum of a per-cell value over the cell and its (up to) 8 neighbours."""
    a = np.pad(v.reshape(g, g), 1)
    return sum(
        a[1 + dy : 1 + dy + g, 1 + dx : 1 + dx + g] for dy in (-1, 0, 1) for dx in (-1, 0, 1)
    )


def _neighbourhood(v: np.ndarray, g: int, reduce: Callable[..., np.ndarray]) -> np.ndarray:
    """reduce (np.nanmin / np.nanmax) over each cell's 3 x 3 neighbourhood; NaN = no value,
    0 when the whole neighbourhood has none (sky)."""
    a = np.pad(v.reshape(g, g), 1, constant_values=np.nan)
    stack = np.stack(
        [a[1 + dy : 1 + dy + g, 1 + dx : 1 + dx + g] for dy in (-1, 0, 1) for dx in (-1, 0, 1)]
    )
    with np.errstate(all="ignore"), warnings.catch_warnings():
        warnings.simplefilter("ignore", RuntimeWarning)  # all-NaN neighbourhoods
        out = reduce(stack, axis=0)
    return np.nan_to_num(out, nan=0.0).ravel()


def _structure(gray: np.ndarray, g: int) -> tuple[list[np.ndarray], list[np.ndarray]]:
    """Structure-tensor features per cell and per 3 x 3 neighbourhood. gray: (g*g, p, p)."""
    gx = np.zeros_like(gray)
    gy = np.zeros_like(gray)
    gx[:, :, 1:-1] = (gray[:, :, 2:] - gray[:, :, :-2]) / 2
    gy[:, 1:-1, :] = (gray[:, 2:, :] - gray[:, :-2, :]) / 2
    sums = [(gx * gx).mean(axis=(1, 2)), (gy * gy).mean(axis=(1, 2)), (gx * gy).mean(axis=(1, 2))]
    count = _neighbourhood_sum(np.ones(g * g), g).ravel()
    ctx = [_neighbourhood_sum(s, g).ravel() / count for s in sums]
    return _tensor(*sums), _tensor(*ctx)


def _cells(img: np.ndarray, grid: int) -> np.ndarray:
    """(grid * grid, p, p, 3) cell pixel blocks, row-major, row 0 at the top."""
    p = img.shape[0] // grid
    a = img[: grid * p, : grid * p].reshape(grid, p, grid, p, 3).transpose(0, 2, 1, 3, 4)
    return a.reshape(grid * grid, p, p, 3)


def cell_features(img: np.ndarray, shot: Shot) -> np.ndarray:
    """Feature matrix (grid * grid, len(FEATURE_NAMES)) for one screenshot."""
    g = shot.grid
    cells = _cells(img, g)
    n = g * g
    mean = cells.mean(axis=(1, 2))
    std = cells.std(axis=(1, 2))
    mx, mn = cells.max(axis=3), cells.min(axis=3)
    saturation = (mx - mn).mean(axis=(1, 2))
    value = mx.mean(axis=(1, 2))
    magenta = np.clip(np.minimum(cells[..., 0], cells[..., 2]) - cells[..., 1], 0, 1).mean(
        axis=(1, 2)
    )
    gray = cells.mean(axis=3)
    grad_x = np.abs(np.diff(gray, axis=2)).mean(axis=(1, 2))
    grad_y = np.abs(np.diff(gray, axis=1)).mean(axis=(1, 2))
    anis = (grad_x - grad_y) / (grad_x + grad_y + 1e-6)
    cell_tensor, ctx_tensor = _structure(gray, g)
    count = _neighbourhood_sum(np.ones(n), g).ravel()
    idx = np.arange(n)
    row, col = idx // g / g, idx % g / g

    cam = np.array(shot.cam_pos)
    has_hit = np.array([h is not None for h in shot.hits], dtype=float)
    hits = np.array([h if h is not None else shot.cam_pos for h in shot.hits], dtype=float)
    distance = np.where(has_hit > 0, np.linalg.norm(hits - cam, axis=1), NO_HIT_DISTANCE)
    height = hits[:, 1]
    has_near = np.array([h is not None for h in shot.near])
    near_pts = np.array([h if h is not None else shot.cam_pos for h in shot.near], dtype=float)
    near_dist = np.where(has_near, np.linalg.norm(near_pts - cam, axis=1), NO_HIT_DISTANCE)
    floor = (has_hit > 0) & (np.abs(height) < FLOOR_TOLERANCE)

    def vs_row(v: np.ndarray) -> np.ndarray:
        out = np.zeros(n)
        for r in range(g):
            sl = slice(r * g, (r + 1) * g)
            ref = v[sl][floor[sl]]
            if ref.size:
                out[sl] = v[sl] - np.median(ref)
        return out

    return np.column_stack(
        [
            mean,
            std,
            saturation,
            value,
            magenta,
            grad_x,
            grad_y,
            anis,
            row,
            col,
            has_hit,
            distance,
            height,
            floor.astype(float),
            vs_row(value),
            vs_row(grad_x),
            vs_row(grad_y),
            *cell_tensor,
            *ctx_tensor,
            value - _neighbourhood_sum(value, g).ravel() / count,
            cell_tensor[0] - ctx_tensor[0],
            near_dist,
            near_pts[:, 1],
            distance - near_dist,
            _neighbourhood(np.where(has_hit > 0, height, np.nan), g, np.nanmin),
            _neighbourhood(np.where(has_hit > 0, height, np.nan), g, np.nanmax),
        ]
    ).astype(np.float32)
