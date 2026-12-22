"""A fresh clone has no data/models/: the released visual classifier ships with the package."""

from __future__ import annotations

import warnings
from pathlib import Path

import numpy as np

from playtest_ai.vision import model as vision_model


def test_bundled_model_is_used_when_none_was_trained(data_dir: Path) -> None:
    assert not vision_model.model_path().exists()
    with warnings.catch_warnings():
        # scikit-learn warns when a pickle was saved by another version: retrain on upgrade.
        warnings.simplefilter("error")
        m = vision_model.load()
    assert m is not None and m.classes == vision_model.CLASSES
    proba = m.predict_proba(np.zeros((2, len(m.feature_names))))
    assert proba.shape == (2, len(vision_model.CLASSES))


def test_own_trained_model_wins_over_the_bundled_one(data_dir: Path) -> None:
    own = vision_model.VisualModel(None, vision_model.CLASSES, [], {"mine": True})
    vision_model.save(own)
    assert vision_model.load().info == {"mine": True}


def test_explicit_missing_path_has_no_fallback(tmp_path: Path) -> None:
    assert vision_model.load(tmp_path / "nope.joblib") is None
