"""Train, save and score the per-cell visual bug classifier.

Training data: runs with `visual_bugs="random"` (random bugs, never at the level's fixed ones).
Test data: runs of the normal level, whose three fixed visual bugs the model has never seen.
Cells with no geometry at all (sky in all sub-rays) are skipped: a visual bug here is always
on geometry.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

import joblib
import numpy as np
from sklearn.ensemble import HistGradientBoostingClassifier
from sklearn.metrics import confusion_matrix, precision_recall_fscore_support

from playtest_ai.config import data_dir
from playtest_ai.telemetry.schema import VISUAL_BUG_KINDS
from playtest_ai.vision.features import FEATURE_NAMES, cell_features
from playtest_ai.vision.shots import load_image, load_shots

MODEL_FILE = "visual_classifier.joblib"
# Released model: trained on vis_train + court_train (arena and courtyard, random visual bugs).
BUNDLED_MODEL = Path(__file__).parent / "pretrained" / MODEL_FILE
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
    xs, ys, points, shot_ids, ts, bots = [], [], [], [], [], []
    k = 0
    for d in run_dirs:
        for s in load_shots(d):
            feats = cell_features(load_image(d, s), s)
            keep = [i for i, h in enumerate(s.near) if h is not None]
            xs.append(feats[keep])
            ys += [s.labels[i] or NONE for i in keep]
            points += [s.near[i] for i in keep]
            shot_ids += [k] * len(keep)
            ts += [s.t] * len(keep)
            bots += [s.bot_id] * len(keep)
            k += 1
    if not xs:
        raise ValueError("no screenshots in the given runs")
    return CellData(
        x=np.vstack(xs),
        y=np.array(ys),
        points=np.array(points, dtype=float),
        shot=np.array(shot_ids),
        t=np.array(ts),
        bot=np.array(bots),
    )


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
