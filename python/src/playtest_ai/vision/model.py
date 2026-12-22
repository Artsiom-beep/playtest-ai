"""Train, save and score the per-cell visual bug classifier.

Training data: runs with `visual_bugs="random"` (random bugs, never at the level's fixed ones).
Test data: runs of the normal level, whose three fixed visual bugs the model has never seen.
Cells with no geometry at all (sky in all sub-rays) are skipped: a visual bug here is always
on geometry.
"""

from __future__ import annotations

import hashlib
import os
import zipfile
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field, fields
from pathlib import Path
from typing import Any

import joblib
import numpy as np
from sklearn.ensemble import HistGradientBoostingClassifier
from sklearn.metrics import confusion_matrix, precision_recall_fscore_support

from playtest_ai.config import data_dir
from playtest_ai.telemetry.schema import VISUAL_BUG_KINDS
from playtest_ai.vision import features
from playtest_ai.vision.features import FEATURE_NAMES, cell_features
from playtest_ai.vision.shots import SHOTS_FILE, load_image, load_shots

MODEL_FILE = "visual_classifier.joblib"
# Released model: trained on vis_train + court_train (arena and courtyard, random visual bugs).
BUNDLED_MODEL = Path(__file__).parent / "pretrained" / MODEL_FILE
CELLS_CACHE = "cells_cache.npz"
CACHE_VERSION = 1  # raise when the cached arrays change in a way features.py does not show
NONE = "none"
CLASSES = (NONE, *VISUAL_BUG_KINDS)


@dataclass
class VisualModel:
    classifier: Any
    classes: tuple[str, ...]
    feature_names: list[str]
    info: dict[str, Any] = field(default_factory=dict)

    def predict_proba(self, x: np.ndarray) -> np.ndarray:
        """(n, len(classes)) probabilities in the order of `classes`."""
        p = self.classifier.predict_proba(x)
        out = np.zeros((len(p), len(self.classes)))
        for i, c in enumerate(self.classifier.classes_):  # a kind absent in training stays at 0
            out[:, self.classes.index(c)] = p[:, i]
        return out


def model_path() -> Path:
    return data_dir() / "models" / MODEL_FILE


@dataclass
class CellData:
    x: np.ndarray  # features
    y: np.ndarray  # labels (CLASSES)
    points: np.ndarray  # (n, 3) nearest world point of each cell, where a finding is placed
    shot: np.ndarray  # global shot index, for "seen in N screenshots"
    t: np.ndarray
    bot: np.ndarray


def load_cells(run_dirs: list[Path]) -> CellData:
    """Cells of all shots of the given runs. Reading the images and computing features takes
    seconds per run, so each run's result is cached next to its shots."""
    parts = [p for p in (_run_cells(d) for d in run_dirs) if len(p.x)]
    if not parts:
        raise ValueError("no screenshots in the given runs")
    offset, shots = 0, []
    for p in parts:  # shot numbers are per run in the cache, global in the result
        shots.append(p.shot + offset)
        offset += int(p.shot.max()) + 1
    return CellData(
        x=np.vstack([p.x for p in parts]),
        y=np.concatenate([p.y for p in parts]),
        points=np.vstack([p.points for p in parts]),
        shot=np.concatenate(shots),
        t=np.concatenate([p.t for p in parts]),
        bot=np.concatenate([p.bot for p in parts]),
    )


def _run_cells(run_dir: Path) -> CellData:
    key = _cache_key(run_dir)
    cache = run_dir / CELLS_CACHE
    if cache.is_file():
        try:
            with np.load(cache, allow_pickle=False) as z:
                if str(z["key"]) == key:
                    return CellData(**{f.name: z[f.name] for f in fields(CellData)})
        except (OSError, ValueError, KeyError, zipfile.BadZipFile):
            pass  # damaged or from another version: compute again
    shots = load_shots(run_dir)
    # Threads: decoding and numpy release the GIL for most of the work.
    with ThreadPoolExecutor(max_workers=min(8, os.cpu_count() or 1)) as pool:
        feats = list(pool.map(lambda s: cell_features(load_image(run_dir, s), s), shots))
    keep = [[i for i, h in enumerate(s.near) if h is not None] for s in shots]
    n = [len(k) for k in keep]
    data = CellData(
        x=np.vstack([f[k] for f, k in zip(feats, keep, strict=True)])
        if shots
        else np.zeros((0, len(FEATURE_NAMES))),
        y=np.array([s.labels[i] or NONE for s, k in zip(shots, keep, strict=True) for i in k], "U"),
        points=np.array(
            [s.near[i] for s, k in zip(shots, keep, strict=True) for i in k], dtype=float
        ).reshape(-1, 3),
        shot=np.repeat(np.arange(len(shots)), n),
        t=np.repeat(np.array([s.t for s in shots], dtype=float), n),
        bot=np.repeat(np.array([s.bot_id for s in shots], "U"), n),
    )
    try:
        tmp = cache.with_name(f"{cache.stem}.{os.getpid()}.tmp.npz")
        np.savez(tmp, key=key, **{f.name: getattr(data, f.name) for f in fields(CellData)})
        tmp.replace(cache)  # never leaves a half-written cache behind
    except OSError:
        pass  # read-only run folder: works, just not faster next time
    return data


def _cache_key(run_dir: Path) -> str:
    """Changes when the run is recorded again or the feature code changes."""
    shots = (run_dir / SHOTS_FILE).stat()
    code = hashlib.sha256(Path(features.__file__).read_bytes()).hexdigest()[:16]
    return f"{CACHE_VERSION}:{code}:{shots.st_size}:{shots.st_mtime_ns}"


def train(run_dirs: list[Path], seed: int = 0) -> VisualModel:
    """Gradient-boosted trees on cell features.

    No class re-weighting, although bug cells are rare: with class_weight="balanced" the synthetic
    benchmark had 22 false stretched_texture findings on a clean level (precision 18%); without it,
    0 and 100%, at the same bug recall. A missed *cell* costs little, since a finding needs the spot
    in several screenshots anyway; a false cell anywhere on the floor becomes a false finding.
    """
    data = load_cells(run_dirs)
    clf = HistGradientBoostingClassifier(max_iter=300, learning_rate=0.1, random_state=seed)
    clf.fit(data.x, data.y)
    counts = {c: int((data.y == c).sum()) for c in CLASSES}
    return VisualModel(
        classifier=clf,
        classes=CLASSES,
        feature_names=list(FEATURE_NAMES),
        info={"train_runs": [d.name for d in run_dirs], "train_cells": counts},
    )


def cell_report(model: VisualModel, run_dirs: list[Path]) -> dict[str, Any]:
    """Per-class precision/recall/F1 over cells of the given (held-out) runs + confusion matrix."""
    data = load_cells(run_dirs)
    pred = np.array(model.classes)[model.predict_proba(data.x).argmax(axis=1)]
    p, r, f, support = precision_recall_fscore_support(
        data.y, pred, labels=list(VISUAL_BUG_KINDS), zero_division=0
    )
    per_class = {
        k: {
            "precision": round(float(p[i]), 3),
            "recall": round(float(r[i]), 3),
            "f1": round(float(f[i]), 3),
            "cells": int(support[i]),
        }
        for i, k in enumerate(VISUAL_BUG_KINDS)
    }
    cm = confusion_matrix(data.y, pred, labels=list(model.classes))
    return {
        "cells": int(len(data.y)),
        "per_class": per_class,
        "confusion_matrix": {"labels": list(model.classes), "rows_true_cols_pred": cm.tolist()},
    }


def save(model: VisualModel, path: Path | None = None) -> Path:
    path = path or model_path()
    path.parent.mkdir(parents=True, exist_ok=True)
    joblib.dump(model, path)
    return path


def load(path: Path | None = None) -> VisualModel | None:
    """The model at `path`. Without a path: your own (`playtest-ai visual-train`), else the
    released one shipped with the package, so a fresh clone can find visual bugs.

    joblib files are pickles, which can run code: only load files you trust (this repo's)."""
    if path is None:
        path = model_path() if model_path().is_file() else BUNDLED_MODEL
    return joblib.load(path) if path.is_file() else None
