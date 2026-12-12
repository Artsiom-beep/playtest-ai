"""Read first-person screenshots written by Unity's ShotCapture (or vision.synthetic)."""

from __future__ import annotations

from pathlib import Path

import numpy as np
from PIL import Image

from playtest_ai.telemetry.schema import Shot, parse_shot

SHOTS_FILE = "shots.jsonl"


def has_shots(run_dir: Path) -> bool:
    return (run_dir / SHOTS_FILE).is_file()


def load_shots(run_dir: Path) -> list[Shot]:
    shots = []
    with (run_dir / SHOTS_FILE).open(encoding="utf-8") as fh:
        for lineno, line in enumerate(fh, start=1):
            if not line.strip():
                continue
            try:
                shots.append(parse_shot(line))
            except ValueError as exc:
                raise ValueError(f"{run_dir / SHOTS_FILE}:{lineno}: invalid shot: {exc}") from exc
    return shots


def load_image(run_dir: Path, shot: Shot) -> np.ndarray:
    """RGB image as float32 in [0, 1], shape (H, W, 3). The file must stay inside the run."""
    root = run_dir.resolve()
    path = (root / shot.file).resolve()
    if not path.is_relative_to(root):
        raise ValueError(f"shot file {shot.file!r} points outside the run directory")
    with Image.open(path) as im:
        return np.asarray(im.convert("RGB"), dtype=np.float32) / 255.0
