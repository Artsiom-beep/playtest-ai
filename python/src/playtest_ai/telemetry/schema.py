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
Additive since v2 (old runs stay valid): visual planted bug kinds, and the optional
`runs/<run_id>/shots.jsonl` of `shot` records (first-person screenshots, see `Shot`).
"""

from __future__ import annotations

from typing import Annotated, Literal

from pydantic import BaseModel, Field, TypeAdapter, model_validator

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
    # Playable area (min x, min z, max x, max z): the scene's PlayArea, or its geometry bounds.
    # None in runs written before it existed (all on the 40 x 40 m test arena).
    play_area: tuple[float, float, float, float] | None = None
    # False = bots pass through each other (written only then; older runs and NPC runs collide).
    bots_collide: bool = True


VisualBugKind = Literal["missing_material", "render_hole", "stretched_texture"]
VISUAL_BUG_KINDS: tuple[str, ...] = ("missing_material", "render_hole", "stretched_texture")

PlantedBugKind = Literal[
    "stuck_trap",
    "collider_hole",
    "invisible_wall",
    "physics_spike",
    "perf_hotspot",
    # Visual bugs: they play fine and look wrong; found in screenshots, not in movement.
    "missing_material",
    "render_hole",
    "stretched_texture",
    # Mechanics bugs: found from game events (rules) or from bots passing through walls.
    "broken_trigger",
    "item_not_consumed",
    "wall_clip",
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
    # A part that moves or comes and goes (a door, a pickup): where it is at the start is not
    # where it always is, so the wall-clip check skips it.
    dynamic: bool = False
    # The object does not fill this axis-aligned box: it leans (a ramp, its rails) or is not
    # box-shaped (a rock, a door frame, a bush). Passing through the box proves nothing.
    tilted: bool = False


class Walkable(BaseModel):
    """Where bots could stand in this run: grid points 2 m apart on the connected floor (only near
    the objects a run was aimed at, if it was). Lets coverage ignore empty air and rock."""

    type: Literal["walkable"] = "walkable"
    points: list[Vec3]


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


Record = Annotated[
    Meta | PlantedBug | VisibleBox | Walkable | Frame | Event, Field(discriminator="type")
]
RecordAdapter: TypeAdapter[Record] = TypeAdapter(Record)


def parse_line(line: str) -> Record:
    return RecordAdapter.validate_json(line)


class Shot(BaseModel):
    """One first-person screenshot (a line of shots.jsonl; image in `file`, relative to the run).

    The image is split into `grid` x `grid` cells, listed row-major with row 0 at the top.
    `hits[i]`: world point where the camera ray through the centre of cell i hits geometry, None
    for sky (what a depth buffer gives a game). `near[i]`: the nearest point of cell i over a
    4 x 4 grid of rays (min-pooled depth): a small object in front of a wall is in `near`, while
    the centre ray may pass it. `labels[i]`: the planted visual bug covering at least a quarter of
    the cell's rays, "" for none. Labels are ground truth: training and evaluation only.
    """

    type: Literal["shot"] = "shot"
    t: float = Field(ge=0)
    bot_id: str
    file: str
    cam_pos: Vec3
    yaw: float
    pitch: float
    fov: float
    grid: int = Field(ge=1, le=64)
    hits: list[Vec3 | None]
    near: list[Vec3 | None]
    labels: list[Literal["", "missing_material", "render_hole", "stretched_texture"]]

    @model_validator(mode="after")
    def _cells_match_grid(self) -> Shot:
        n = self.grid * self.grid
        if not len(self.hits) == len(self.near) == len(self.labels) == n:
            raise ValueError(f"shot needs grid*grid = {n} hits, near points and labels")
        return self


def parse_shot(line: str) -> Shot:
    return Shot.model_validate_json(line)


def dump_record(record: BaseModel) -> str:
    return record.model_dump_json()
