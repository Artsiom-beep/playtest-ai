"""Paths and settings shared by the CLI, the MCP server and the analysis code."""

from __future__ import annotations

import os
from pathlib import Path

# python/src/playtest_ai/config.py -> repository root is three levels above "src".
REPO_ROOT = Path(__file__).resolve().parents[3]


def data_dir() -> Path:
    """Root of all generated data. Override with PLAYTEST_DATA_DIR."""
    override = os.environ.get("PLAYTEST_DATA_DIR")
    return Path(override) if override else REPO_ROOT / "data"


def runs_dir() -> Path:
    """Each playtest run lives in runs/<run_id>/telemetry.jsonl (written by Unity or synthetic)."""
    return data_dir() / "runs"


def run_path(run_id: str) -> Path:
    if not run_id or any(sep in run_id for sep in ("/", "\\", "..")):
        raise ValueError(f"Invalid run id: {run_id!r}")
    return runs_dir() / run_id


UNITY_BRIDGE_URL = os.environ.get("PLAYTEST_UNITY_URL", "http://127.0.0.1:8765")
