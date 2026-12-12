"""Synthetic screenshots with planted visual bugs, so the vision code is tested without Unity.

A tiny ray caster: a checkered floor at y = 0 under a sky, seen by first-person cameras. Visual
bugs look like their Unity counterparts (ShotCapture.cs / VisualBugFactory.cs):
- missing_material: a magenta crate,
- render_hole: a floor rectangle that still has a "collider" (cell hits are on the floor) but is
  drawn dark, as if you saw through it,
- stretched_texture: a floor rectangle whose checker is squashed along x.
Shots are written in the same format as Unity's (shots.jsonl + shots/*.png).
"""

from __future__ import annotations

import math
from dataclasses import dataclass
from pathlib import Path

import numpy as np
from PIL import Image

from playtest_ai.telemetry.schema import PlantedBug, Shot
from playtest_ai.vision.shots import SHOTS_FILE

SKY = np.array([0.62, 0.75, 0.93])
FLOOR_A = np.array([0.62, 0.60, 0.55])
FLOOR_B = np.array([0.50, 0.48, 0.44])
HOLE = np.array([0.16, 0.16, 0.18])
MAGENTA = np.array([1.0, 0.0, 1.0])
EYE_Y = 1.6
MAX_DIST = 60.0


@dataclass
class SynthBug:
    kind: str  # missing_material | render_hole | stretched_texture
    x: float
    z: float
    size: float  # crate edge or rectangle side, metres

    def planted(self, bug_id: str) -> PlantedBug:
        return PlantedBug(
            bug_id=bug_id,
            kind=self.kind,  # type: ignore[arg-type]
            center=(self.x, 0.0, self.z),
            radius=self.size / 2 + 0.5,
        )


def _rays(yaw: float, pitch: float, fov: float, size: int) -> np.ndarray:
    """Unit ray directions (size, size, 3); row 0 is the top of the image."""
    f = math.tan(math.radians(fov) / 2)
    v, u = np.meshgrid(
        1 - (np.arange(size) + 0.5) / size, (np.arange(size) + 0.5) / size, indexing="ij"
    )
    d = np.stack([(2 * u - 1) * f, (2 * v - 1) * f, np.ones_like(u)], axis=-1)
    p, y = math.radians(pitch), math.radians(yaw)
    # Pitch down around x, then yaw around y (Unity: Quaternion.Euler(pitch, yaw, 0)).
    rx = np.array([[1, 0, 0], [0, math.cos(p), -math.sin(p)], [0, math.sin(p), math.cos(p)]])
    ry = np.array([[math.cos(y), 0, math.sin(y)], [0, 1, 0], [-math.sin(y), 0, math.cos(y)]])
    d = d @ (ry @ rx).T
    return d / np.linalg.norm(d, axis=-1, keepdims=True)


def _crate_hit(cam: np.ndarray, d: np.ndarray, b: SynthBug) -> np.ndarray:
    """Distance along each ray to the crate (inf if missed); slab method."""
    h = b.size / 2
    lo = np.array([b.x - h, 0.0, b.z - h])
    hi = np.array([b.x + h, b.size, b.z + h])
    with np.errstate(divide="ignore", invalid="ignore"):
        t1 = (lo - cam) / d
        t2 = (hi - cam) / d
    tmin = np.nanmax(np.minimum(t1, t2), axis=-1)
    tmax = np.nanmin(np.maximum(t1, t2), axis=-1)
    return np.where((tmax >= tmin) & (tmax > 0), np.maximum(tmin, 0), np.inf)


def _in_rect(p: np.ndarray, b: SynthBug) -> np.ndarray:
    h = b.size / 2
    return (np.abs(p[..., 0] - b.x) <= h) & (np.abs(p[..., 2] - b.z) <= h)


def render(
    cam: np.ndarray, yaw: float, bugs: list[SynthBug], size: int = 64, pitch: float = 15.0
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Image (size, size, 3), hit points (size, size, 3) with NaN for sky, labels (size, size)."""
    d = _rays(yaw, pitch, 70.0, size)
    with np.errstate(divide="ignore"):
        t_floor = np.where(d[..., 1] < 0, -cam[1] / d[..., 1], np.inf)
    t = t_floor.copy()
    label = np.full((size, size), "", dtype=object)
    crate = np.zeros((size, size), dtype=bool)
    for b in bugs:
        if b.kind == "missing_material":
            tc = _crate_hit(cam, d, b)
            closer = tc < t
            t = np.where(closer, tc, t)
            crate |= closer  # t only gets smaller, so a nearer crate simply overwrites
            label[closer] = b.kind
    sky = ~np.isfinite(t) | (t > MAX_DIST)
    hit = cam + d * np.where(sky, 0.0, t)[..., None]  # sky: any finite point, masked below

    cell = (np.floor(hit[..., 0]) + np.floor(hit[..., 2])) % 2 == 0
    img = np.where(cell[..., None], FLOOR_A, FLOOR_B)
    on_floor = ~sky & ~crate
    for b in bugs:
        inside = on_floor & _in_rect(hit, b)
        if b.kind == "render_hole":
            img[inside] = HOLE
            label[inside] = b.kind
        elif b.kind == "stretched_texture":
            squashed = (np.floor(hit[..., 0] * 0.12) + np.floor(hit[..., 2])) % 2 == 0
            img[inside] = np.where(squashed[inside][:, None], FLOOR_A, FLOOR_B)
            label[inside] = b.kind
    img[crate] = MAGENTA
    img[sky] = SKY
    label[sky] = ""
    hit[sky] = np.nan
    return img, hit, label


def _point(h: np.ndarray) -> tuple[float, float, float] | None:
    return None if np.isnan(h).any() else (float(h[0]), float(h[1]), float(h[2]))


def write_shots(
    run_dir: Path,
    bugs: list[SynthBug],
    n_shots: int = 120,
    seed: int = 0,
    size: int = 64,
    grid: int = 8,
    aim_at_bugs: float = 0.5,
) -> list[Shot]:
    """Write n_shots shots; a share of them look at a bug from 3-12 m, like a bot walking by."""
    rng = np.random.default_rng(seed)
    (run_dir / "shots").mkdir(parents=True, exist_ok=True)
    shots: list[Shot] = []
    with (run_dir / SHOTS_FILE).open("w", encoding="utf-8") as fh:
        for i in range(n_shots):
            if bugs and rng.random() < aim_at_bugs:
                b = bugs[rng.integers(len(bugs))]
                ang, dist = rng.uniform(0, 2 * math.pi), rng.uniform(3, 12)
                cam = np.array([b.x + math.sin(ang) * dist, EYE_Y, b.z + math.cos(ang) * dist])
                yaw = math.degrees(math.atan2(b.x - cam[0], b.z - cam[2])) + rng.uniform(-25, 25)
            else:
                cam = np.array([rng.uniform(-18, 18), EYE_Y, rng.uniform(-18, 18)])
                yaw = rng.uniform(-180, 180)
            img, hit, label = render(cam, yaw, bugs, size)
            img = np.clip(img + rng.normal(0, 0.01, img.shape), 0, 1)
            file = f"shots/bot_{i % 8:02d}_{i:06d}.png"
            Image.fromarray((img * 255).astype(np.uint8)).save(run_dir / file)

            px = size // grid
            centre = np.arange(grid) * px + px // 2
            cells_hit = hit[np.ix_(centre, centre)].reshape(-1, 3)
            cells_label = label[np.ix_(centre, centre)].reshape(-1)
            # Nearest point per cell (as Unity's 4 x 4 sub-rays): every pixel of the cell here.
            blocks = hit.reshape(grid, px, grid, px, 3).transpose(0, 2, 1, 3, 4)
            blocks = blocks.reshape(grid * grid, px * px, 3)
            dist = np.linalg.norm(blocks - cam, axis=2)
            dist = np.where(np.isnan(dist), np.inf, dist)
            nearest = blocks[np.arange(grid * grid), dist.argmin(axis=1)]
            shot = Shot(
                t=float(i),
                bot_id=f"bot_{i % 8:02d}",
                file=file,
                cam_pos=(float(cam[0]), float(cam[1]), float(cam[2])),
                yaw=float(yaw),
                pitch=15.0,
                fov=70.0,
                grid=grid,
                hits=[_point(h) for h in cells_hit],
                near=[_point(h) for h in nearest],
                labels=[str(lab) for lab in cells_label],
            )
            fh.write(shot.model_dump_json() + "\n")
            shots.append(shot)
    return shots


def random_bugs(rng: np.random.Generator, per_kind: int = 2) -> list[SynthBug]:
    """Random, non-overlapping bugs of every kind inside the 40 x 40 m arena."""
    bugs: list[SynthBug] = []
    for kind in ("missing_material", "render_hole", "stretched_texture"):
        placed = 0
        while placed < per_kind:
            b = SynthBug(kind, rng.uniform(-16, 16), rng.uniform(-16, 16), rng.uniform(1.5, 3.5))
            if all(math.hypot(b.x - o.x, b.z - o.z) > 6 for o in bugs):
                bugs.append(b)
                placed += 1
    return bugs
