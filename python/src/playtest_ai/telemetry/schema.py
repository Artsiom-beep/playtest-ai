"""Telemetry schema: the single source of truth for the JSONL format.

Unity (TelemetryRecorder.cs / TelemetryJson.cs) and the synthetic generator must write exactly
these records. Bump SCHEMA_VERSION and update docs/telemetry-schema.md on any change.

One run = one file `runs/<run_id>/telemetry.jsonl`. Every line is one record, discriminated by
the `type` field:

- meta         once, first line: run metadata
- planted_bug  ground-truth bugs placed in the level on purpose (used for evaluation only)
- visible_box  bounds of everything the player can see (renderers), excluding bots
- frame        one sample of one bot at time `t`
- event        discrete gameplay event (respawn, jump, gave_up, ...)

v2: added `visible_box`; planted kind `stuck_corner` became `stuck_trap`; `perf_hotspot`.
"""

from __future__ import annotations

from typing import Annotated, Literal

from pydantic import BaseModel, Field, TypeAdapter

SCHEMA_VERSION = 2

Vec3 = tuple[float, float, float]


class Meta(BaseModel):
    type: Literal["meta"] = "meta"
    schema_version: int = SCHEMA_VERSION
    run_id: str
    scene: str
    build: str = "dev"
    source: Literal["unity", "synthetic"] = "unity"
    started_at: str
    tick_hz: float = Field(gt=0)
    bot_count: int = Field(ge=0)
    kill_y: float = -10.0


PlantedBugKind = Literal[
    "stuck_trap", "collider_hole", "invisible_wall", "physics_spike", "perf_hotspot"
]


class PlantedBug(BaseModel):
    type: Literal["planted_bug"] = "planted_bug"
    bug_id: str
    kind: PlantedBugKind
    center: Vec3
    radius: float = Field(gt=0)


class VisibleBox(BaseModel):
    type: Literal["visible_box"] = "visible_box"
    name: str
    min: Vec3
    max: Vec3


class Frame(BaseModel):
    type: Literal["frame"] = "frame"
    t: float = Field(ge=0)
    bot_id: str
    pos: Vec3
    vel: Vec3
    grounded: bool
    # Movement intent of the bot: (move_x, move_z, jump). Needed to tell "stuck" from "standing".
    input: Vec3
    fps: float = Field(ge=0)


class Event(BaseModel):
    type: Literal["event"] = "event"
    t: float = Field(ge=0)
    bot_id: str
    name: str
    data: dict[str, float | int | str | bool] = Field(default_factory=dict)


Record = Annotated[Meta | PlantedBug | VisibleBox | Frame | Event, Field(discriminator="type")]
RecordAdapter: TypeAdapter[Record] = TypeAdapter(Record)


def parse_line(line: str) -> Record:
    return RecordAdapter.validate_json(line)


def dump_record(record: BaseModel) -> str:
    return record.model_dump_json()
