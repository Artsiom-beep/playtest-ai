from __future__ import annotations

import polars as pl
import pytest

from playtest_ai.analysis.npc import npc_metrics
from playtest_ai.telemetry.loader import RunData
from playtest_ai.telemetry.schema import Meta


def _run(npc_offset: float, falls: int = 0) -> RunData:
    rows = []
    for k in range(600):
        t = k / 10
        rows.append((t, "leader_00", k * 0.1, 1.0, 0.0))
        rows.append((t, "npc_00", k * 0.1 - npc_offset, 1.0, 0.0))
    frames = pl.DataFrame(rows, schema=["t", "bot_id", "x", "y", "z"], orient="row")
    events = pl.DataFrame(
        {"t": [1.0] * falls, "bot_id": ["npc_00"] * falls, "name": ["fell_out_of_world"] * falls},
        schema={"t": pl.Float64, "bot_id": pl.Utf8, "name": pl.Utf8},
    )
    meta = Meta(run_id="n", scene="s", started_at="x", tick_hz=10, bot_count=2)
    return RunData(meta=meta, planted_bugs=[], visible_boxes=[], frames=frames, events=events)


def test_follower_in_band() -> None:
    m = npc_metrics(_run(npc_offset=3.0, falls=1))
    assert m["time_in_band"] == 1.0
    assert m["mean_distance"] == 3.0
    assert m["falls_per_npc_minute"] == pytest.approx(60 / 59.9, abs=1e-3)  # 1 fall in 59.9 s


def test_lagging_follower_is_lost() -> None:
    m = npc_metrics(_run(npc_offset=20.0))
    assert m["time_in_band"] == 0.0
    assert m["time_lost"] == 1.0
