from __future__ import annotations

from pathlib import Path

import pytest

from playtest_ai.telemetry.loader import load_run
from playtest_ai.telemetry.schema import Frame, VisibleBox, parse_line

# Exactly what Unity's TelemetryJson.cs writes (keep in sync with its EditMode test).
UNITY_FRAME = (
    '{"type":"frame","t":1.5,"bot_id":"bot_00","pos":[1.25,0,-3.5],"vel":[0,0,4],'
    '"grounded":true,"input":[0,1,0],"fps":59.9}'
)


UNITY_VISIBLE_BOX = '{"type":"visible_box","name":"Wall_N","min":[-21,0,20],"max":[21,3,21]}'


def test_parses_unity_visible_box() -> None:
    rec = parse_line(UNITY_VISIBLE_BOX)
    assert isinstance(rec, VisibleBox)
    assert rec.max == (21.0, 3.0, 21.0)


def test_parses_unity_frame() -> None:
    rec = parse_line(UNITY_FRAME)
    assert isinstance(rec, Frame)
    assert rec.pos == (1.25, 0.0, -3.5)
    assert rec.grounded


def test_rejects_unknown_type() -> None:
    with pytest.raises(ValueError):
        parse_line('{"type":"nope"}')


def test_loader_requires_meta(tmp_path: Path) -> None:
    f = tmp_path / "telemetry.jsonl"
    f.write_text(UNITY_FRAME + "\n", encoding="utf-8")
    with pytest.raises(ValueError, match="meta"):
        load_run(f)


def test_synthetic_run_roundtrip(synthetic_run) -> None:
    assert synthetic_run.meta.source == "synthetic"
    assert synthetic_run.frames.height == 8 * 90 * 10
    assert len(synthetic_run.planted_bugs) == 5
    con = synthetic_run.to_duckdb()
    (bots,) = con.execute("select count(distinct bot_id) from frames").fetchone()
    assert bots == 8
