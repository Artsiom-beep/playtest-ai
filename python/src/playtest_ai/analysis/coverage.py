"""Map coverage: how much of the level the bots actually visited.

Bugs can only be found where bots go, so coverage is the main metric for comparing
the random walker with the RL explorer.
"""

from __future__ import annotations

from collections.abc import Sequence
from typing import Any

import numpy as np
import polars as pl
from scipy.spatial import cKDTree
from sklearn.cluster import DBSCAN

from playtest_ai.analysis.out_of_bounds import ARENA_AREA, ARENA_KILL_Y, PlayArea
from playtest_ai.telemetry.schema import VisibleBox

Points = Sequence[tuple[float, float, float]]
FLOOR_STEP_M = 2.0  # distance between floor points (SpawnFinder.Step in Unity)
VISITED_M = 1.5  # a bot this close was there: just over half the diagonal of a grid cell
SAME_STOREY_M = 2.5  # higher or lower than this is another storey (a jump is 1.8 m)
MIN_GAP_POINTS = 3  # smaller unvisited spots are corners, not places
LANDMARK_M = 10.0  # wider things (the ground, a long wall) do not tell where a place is


def coverage(
    frames: pl.DataFrame,
    cell: float = 2.0,
    by_time: tuple[float, ...] = (30.0, 60.0, 120.0),
    play_area: PlayArea | None = None,
    kill_y: float = ARENA_KILL_Y,
    walkable: Points = (),
) -> dict[str, float]:
    """Fraction of `cell`-sized XZ cells of the play area visited at least once.

    The play area is a rectangle, so in a non-rectangular scene (L-shaped courtyard) some cells
    can never be visited: compare coverage between bot types on one scene, not across scenes.
    Also reports coverage reached by each time in `by_time` (game seconds), which shows how
    fast a bot type explores, not only how much.
    With `walkable`, `floor_coverage` is the share of the reachable floor that was visited: the
    number to look at in a game whose bounding rectangle is mostly air, water or rock.
    """
    x0, z0, x1, z1 = play_area or ARENA_AREA
    nx = max(1, int(round((x1 - x0) / cell)))
    nz = max(1, int(round((z1 - z0) / cell)))
    n = nx * nz
    inside = frames.filter(
        (pl.col("x") > x0)
        & (pl.col("x") < x1)
        & (pl.col("z") > z0)
        & (pl.col("z") < z1)
        & (pl.col("y") > kill_y + 5)  # arena: y > -5 as before
    ).with_columns(
        cx=((pl.col("x") - x0) / cell).floor().cast(pl.Int32),
        cz=((pl.col("z") - z0) / cell).floor().cast(pl.Int32),
    )
    result = {"cells_total": float(n)}
    first_visit = inside.group_by("cx", "cz").agg(pl.col("t").min().alias("t0"))
    result["coverage"] = round(first_visit.height / n, 3)
    t0 = first_visit["t0"].to_numpy()
    for limit in by_time:
        result[f"coverage_at_{int(limit)}s"] = round(float(np.sum(t0 <= limit)) / n, 3)
    if len(walkable):
        result["floor_coverage"] = round(float(_visited(frames, walkable).mean()), 3)
    return result


def _visited(frames: pl.DataFrame, walkable: Points) -> np.ndarray:
    """For every floor point, whether some bot was there."""
    points = np.asarray(walkable, dtype=float)
    if frames.is_empty():
        return np.zeros(len(points), dtype=bool)
    # Height is squeezed so that one distance checks both limits.
    scale = np.array([1.0, VISITED_M / SAME_STOREY_M, 1.0])
    tree = cKDTree(frames.select("x", "y", "z").to_numpy() * scale)
    distance, _ = tree.query(points * scale, distance_upper_bound=VISITED_M)
    return np.isfinite(distance)


def not_visited(
    frames: pl.DataFrame,
    walkable: Points,
    boxes: Sequence[VisibleBox] = (),
    limit: int = 5,
) -> list[dict[str, Any]]:
    """The largest pieces of reachable floor where no bot was, with the name of something close by:
    what to pass as `around` in the next run."""
    if not len(walkable):
        return []
    points = np.asarray(walkable, dtype=float)[~_visited(frames, walkable)]
    if not len(points):
        return []
    labels = DBSCAN(eps=1.5 * FLOOR_STEP_M, min_samples=1).fit_predict(points)
    pieces = [points[labels == label] for label in set(labels)]
    pieces = [p for p in pieces if len(p) >= MIN_GAP_POINTS]
    pieces.sort(key=lambda p: (-len(p), *p[0]))
    result = []
    for piece in pieces[:limit]:
        middle = piece[np.argmin(np.linalg.norm(piece - piece.mean(axis=0), axis=1))]
        result.append(
            {
                "position": [round(float(v), 1) for v in middle],
                "area_m2": round(len(piece) * FLOOR_STEP_M**2),
                "near": _landmark(piece, boxes),
            }
        )
    return result


def _landmark(piece: np.ndarray, boxes: Sequence[VisibleBox]) -> str | None:
    best, best_distance = None, LANDMARK_M
    middle = piece.mean(axis=0)
    for box in boxes:
        low, high = np.array(box.min), np.array(box.max)
        if max(high[0] - low[0], high[2] - low[2]) > LANDMARK_M:
            continue
        distance = float(np.linalg.norm(middle - np.clip(middle, low, high)))
        if distance < best_distance:
            best, best_distance = box.name, distance
    return best
