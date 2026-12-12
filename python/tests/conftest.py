from __future__ import annotations

from pathlib import Path

import pytest

from playtest_ai.synthetic import generate_run
from playtest_ai.telemetry.loader import RunData, load_run


@pytest.fixture
def data_dir(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> Path:
    """Isolated data dir so tests never touch the repo's data/."""
    monkeypatch.setenv("PLAYTEST_DATA_DIR", str(tmp_path))
    return tmp_path


@pytest.fixture
def synthetic_run(data_dir: Path) -> RunData:
    path = generate_run(data_dir / "runs", run_id="t1", bots=8, duration_s=90, seed=7)
    return load_run(path.parent)
