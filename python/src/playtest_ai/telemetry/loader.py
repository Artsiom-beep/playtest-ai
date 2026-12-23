"""Load a telemetry JSONL file into validated, columnar data."""

from __future__ import annotations

from dataclasses import dataclass, field
from pathlib import Path

import duckdb
import polars as pl

from playtest_ai.telemetry.schema import (
    SCHEMA_VERSION,
    Event,
    Frame,
    Meta,
    PlantedBug,
    VisibleBox,
    Walkable,
    parse_line,
)

TELEMETRY_FILE = "telemetry.jsonl"


@dataclass
class RunData:
    meta: Meta
    planted_bugs: list[PlantedBug]
    visible_boxes: list[VisibleBox]
    frames: pl.DataFrame  # columns: t, bot_id, x, y, z, vx, vy, vz, grounded, ix, iz, jump, fps
    events: pl.DataFrame  # columns: t, bot_id, name, subject, value
    # Floor points bots could reach; empty for runs written before they existed.
    walkable: list[tuple[float, float, float]] = field(default_factory=list)

    def to_duckdb(self) -> duckdb.DuckDBPyConnection:
        """In-memory DuckDB with `frames` and `events` tables, for ad-hoc SQL analysis."""
        con = duckdb.connect()
        con.register("frames", self.frames.to_arrow())
        con.register("events", self.events.to_arrow())
        return con


def load_run(path: Path) -> RunData:
    """Load `path` (a run directory or a .jsonl file). Validates every line against the schema."""
    file = path / TELEMETRY_FILE if path.is_dir() else path
    meta: Meta | None = None
    bugs: list[PlantedBug] = []
    boxes: list[VisibleBox] = []
    walkable: list[tuple[float, float, float]] = []
    frames: list[Frame] = []
    events: list[Event] = []

    with file.open(encoding="utf-8") as fh:
        for lineno, line in enumerate(fh, start=1):
            if not line.strip():
                continue
            try:
                rec = parse_line(line)
            except ValueError as exc:
                raise ValueError(f"{file}:{lineno}: invalid telemetry record: {exc}") from exc
            if isinstance(rec, Meta):
                meta = rec
            elif isinstance(rec, PlantedBug):
                bugs.append(rec)
            elif isinstance(rec, VisibleBox):
                boxes.append(rec)
            elif isinstance(rec, Walkable):
                walkable += rec.points
            elif isinstance(rec, Frame):
                frames.append(rec)
            else:
                events.append(rec)

    if meta is None:
        raise ValueError(f"{file}: missing 'meta' record")
    if meta.schema_version != SCHEMA_VERSION:
        raise ValueError(f"{file}: schema_version {meta.schema_version}, expected {SCHEMA_VERSION}")

    frame_df = pl.DataFrame(
        {
            "t": [f.t for f in frames],
            "bot_id": [f.bot_id for f in frames],
            "x": [f.pos[0] for f in frames],
            "y": [f.pos[1] for f in frames],
            "z": [f.pos[2] for f in frames],
            "vx": [f.vel[0] for f in frames],
            "vy": [f.vel[1] for f in frames],
            "vz": [f.vel[2] for f in frames],
            "grounded": [f.grounded for f in frames],
            "ix": [f.input[0] for f in frames],
            "iz": [f.input[1] for f in frames],
            "jump": [f.input[2] for f in frames],
            "fps": [f.fps for f in frames],
        },
        schema={
            "t": pl.Float64,
            "bot_id": pl.Utf8,
            "x": pl.Float64,
            "y": pl.Float64,
            "z": pl.Float64,
            "vx": pl.Float64,
            "vy": pl.Float64,
            "vz": pl.Float64,
            "grounded": pl.Boolean,
            "ix": pl.Float64,
            "iz": pl.Float64,
            "jump": pl.Float64,
            "fps": pl.Float64,
        },
    ).sort(["bot_id", "t"])
    # Game events (mechanics) say which object (`subject`) and carry a number (`value`, e.g.
    # the key count after the event) in `data`; bot events (jump, respawn) have neither.
    event_df = pl.DataFrame(
        {
            "t": [e.t for e in events],
            "bot_id": [e.bot_id for e in events],
            "name": [e.name for e in events],
            "subject": [_subject(e) for e in events],
            "value": [_value(e) for e in events],
        },
        schema=EVENT_SCHEMA,
    )
    return RunData(
        meta=meta,
        planted_bugs=bugs,
        visible_boxes=boxes,
        frames=frame_df,
        events=event_df,
        walkable=walkable,
    )


EVENT_SCHEMA = {
    "t": pl.Float64,
    "bot_id": pl.Utf8,
    "name": pl.Utf8,
    "subject": pl.Utf8,
    "value": pl.Float64,
}


def _subject(e: Event) -> str | None:
    s = e.data.get("subject")
    return None if s is None else str(s)


def _value(e: Event) -> float | None:
    v = e.data.get("value")
    return float(v) if isinstance(v, (int, float)) and not isinstance(v, bool) else None
