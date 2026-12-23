from __future__ import annotations

from pathlib import Path

import pytest

from playtest_ai.telemetry.loader import load_run
from playtest_ai.telemetry.schema import (
    Frame,
    Meta,
    VisibleBox,
    Walkable,
    parse_line,
    parse_shot,
)

# Exactly what Unity's TelemetryJson.cs writes (keep in sync with its EditMode test).
UNITY_FRAME = (
    '{"type":"frame","t":1.5,"bot_id":"bot_00","pos":[1.25,0,-3.5],"vel":[0,0,4],'
    '"grounded":true,"input":[0,1,0],"fps":59.9}'
)


UNITY_VISIBLE_BOX = '{"type":"visible_box","name":"Wall_N","min":[-21,0,20],"max":[21,3,21]}'


# Same string as Meta_MatchesPythonSchemaFixture in TelemetryJsonTests.cs.
UNITY_META = (
    '{"type":"meta","schema_version":2,"run_id":"court_s1","scene":"Courtyard","build":"0.1",'
    '"source":"unity","started_at":"2026-12-14T10:00:00Z","tick_hz":10,"bot_count":16,'
    '"kill_y":-11.5,"play_area":[-24.5,-12,8,28.25],"bots_collide":false}'
)


def test_parses_unity_meta_with_play_area() -> None:
    meta = parse_line(UNITY_META)
    assert isinstance(meta, Meta)
    assert meta.play_area == (-24.5, -12.0, 8.0, 28.25)
    assert not meta.bots_collide
    # Runs written before play_area existed were all on the test arena.
    old = parse_line(UNITY_META.replace(',"play_area":[-24.5,-12,8,28.25]', ""))
    assert isinstance(old, Meta) and old.play_area is None


# Same string as Shot_MatchesPythonSchemaFixture in TelemetryJsonTests.cs.
UNITY_SHOT = (
    '{"type":"shot","t":2.5,"bot_id":"bot_01","file":"shots/bot_01_000003.png",'
    '"cam_pos":[1,1.6,-2.5],"yaw":90,"pitch":15,"fov":70,"grid":2,'
    '"hits":[null,null,[3.5,0,-2],[4,0,-1.25]],"near":[null,[2,1,-3],[3.5,0,-2],[3.75,0,-1.5]],"labels":["","","render_hole",""]}'
)


def test_parses_unity_shot() -> None:
    shot = parse_shot(UNITY_SHOT)
    assert shot.grid == 2
    assert shot.hits[0] is None
    assert shot.hits[2] == (3.5, 0.0, -2.0)
    assert shot.labels[2] == "render_hole"
    # A cell whose centre ray sees sky can still contain geometry (nearest sub-ray hit).
    assert shot.near[1] == (2.0, 1.0, -3.0)


def test_shot_cells_must_match_grid() -> None:
    with pytest.raises(ValueError, match="grid"):
        parse_shot(UNITY_SHOT.replace('"grid":2', '"grid":3'))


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


UNITY_GAME_EVENT = (
    '{"type":"event","t":12.5,"bot_id":"bot_03","name":"door_unlocked",'
    '"data":{"subject":"LockedDoor_B","value":1}}'
)
UNITY_DYNAMIC_BOX = (
    '{"type":"visible_box","name":"Door_A","min":[-1,0,-0.1],"max":[1,3,0.1],"dynamic":true}'
)


UNITY_TILTED_BOX = (
    '{"type":"visible_box","name":"Rail","min":[13.9,0.1,1.4],"max":[14.2,2.9,11],"tilted":true}'
)


def test_parses_unity_tilted_box() -> None:
    assert parse_line(UNITY_TILTED_BOX).tilted is True
    assert parse_line(UNITY_VISIBLE_BOX).tilted is False


def test_parses_unity_game_event_and_dynamic_box(tmp_path) -> None:
    from playtest_ai.telemetry.loader import load_run

    ev = parse_line(UNITY_GAME_EVENT)
    assert ev.data == {"subject": "LockedDoor_B", "value": 1}
    box = parse_line(UNITY_DYNAMIC_BOX)
    assert box.dynamic is True and parse_line(UNITY_VISIBLE_BOX).dynamic is False
    run = tmp_path / "r"
    run.mkdir()
    lines = [UNITY_META, UNITY_DYNAMIC_BOX, UNITY_FRAME, UNITY_GAME_EVENT]
    (run / "telemetry.jsonl").write_text("\n".join(lines) + "\n", encoding="utf-8")
    events = load_run(run).events
    assert events.row(0, named=True) == {
        "t": 12.5,
        "bot_id": "bot_03",
        "name": "door_unlocked",
        "subject": "LockedDoor_B",
        "value": 1.0,
    }


# Same string as Walkable_MatchesPythonSchemaFixture in TelemetryJsonTests.cs.
UNITY_WALKABLE = '{"type":"walkable","points":[[1,1,-3],[3,1.5,-3]]}'


def test_parses_unity_walkable() -> None:
    rec = parse_line(UNITY_WALKABLE)
    assert isinstance(rec, Walkable)
    assert rec.points == [(1.0, 1.0, -3.0), (3.0, 1.5, -3.0)]
