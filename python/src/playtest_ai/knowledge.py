"""What an AI agent learned about one level's mechanics: the "knowledge base" of a scene.

PlaytestAI cannot know a game's mechanics in advance, and bots that only wander use them by
accident ("carry an ember to a brazier" needs two right steps in a row). So the agent reads the
game's scripts once and saves:

- goals: what a player does, as steps between kinds of objects. Half of the bots follow them, the
  other half keeps wandering, because goals only lead to what the agent already thought of;
- rules: what the scripts promise (analysis/mechanics.py), checked on every later run;
- sources: the files this was read from. When they change, the knowledge is reported as stale.

One JSON file per scene in <data dir>/knowledge/, so every game project has its own. Steps name a
kind of object ("Brazier"), never a position: knowledge says how the game is played, not where
its bugs are. What was tested is not stored here but counted from the recorded runs, so it cannot
disagree with them.
"""

from __future__ import annotations

import hashlib
import json
import re
from collections import Counter
from datetime import datetime, timezone
from pathlib import Path
from typing import Annotated, Any, Literal

import polars as pl
from pydantic import (
    BaseModel,
    ConfigDict,
    Field,
    TypeAdapter,
    ValidationError,
    field_validator,
    model_validator,
)

from playtest_ai.analysis.mechanics import EventName, parse_rules, rule_checks
from playtest_ai.config import REPO_ROOT, data_dir, runs_dir
from playtest_ai.telemetry.loader import TELEMETRY_FILE

DEFAULT_SCENE = "TestArena"
SOURCE_SUFFIXES = {".cs", ".unity", ".prefab", ".asset"}
MAX_RUNS = 10  # progress looks at this many latest runs
GOAL_DONE, GOAL_DROPPED = "goal_done", "goal_dropped"  # logged by the bots (GoalPlan.cs)
_SCENE = re.compile(r"[A-Za-z0-9_][A-Za-z0-9_ .-]{0,63}")

ObjectName = Annotated[str, Field(pattern=r"^[A-Za-z_][A-Za-z0-9_ .()-]{0,63}\*?$")]

_OBJECT: TypeAdapter[str] = TypeAdapter(ObjectName)


class Step(BaseModel):
    model_config = ConfigDict(extra="forbid")
    # A script's class name ("Brazier"), an object's name ("Ember_NE") or its start ("Ember_*").
    go_to: ObjectName
    interact: bool = False  # press the interact button there (PlaytestAI's Interactable)
    stay_s: float = Field(default=0.0, ge=0, le=10)
    # The step counts only when the game logs this event for the bot; otherwise the goal starts
    # again. Without it "done" means "was there", even if the ember was lost on the way.
    until_event: EventName | Literal[""] = ""


class Goal(BaseModel):
    model_config = ConfigDict(extra="forbid")
    name: str = Field(pattern=r"^[A-Za-z0-9_.:-]{1,64}$")
    steps: list[Step] = Field(min_length=1, max_length=8)


class Place(BaseModel):
    """A part of the level with a name. Unity logs "entered:<name>" when a bot comes in, so rules
    can use it without any code in the game. Either a circle around objects, or a room: the
    rectangle between its walls. For a room the circle is wrong: a bot in a corner is not in it."""

    model_config = ConfigDict(extra="forbid")
    name: str = Field(pattern=r"^[A-Za-z0-9_.-]{1,48}$")
    around: ObjectName | None = None
    radius: float = Field(default=3.0, gt=0, le=100)
    between: list[ObjectName] | None = Field(default=None, min_length=2, max_length=8)

    @model_validator(mode="after")
    def _one_shape(self) -> Place:
        if (self.around is None) == (self.between is None):
            raise ValueError("a place needs 'around' or 'between', not both")
        return self


class Knowledge(BaseModel):
    model_config = ConfigDict(extra="forbid")
    scene: str
    goals: list[Goal] = Field(default_factory=list, max_length=32)
    rules: list[dict[str, Any]] = Field(default_factory=list, max_length=100)
    places: list[Place] = Field(default_factory=list, max_length=32)
    avoid: list[ObjectName] = Field(default_factory=list, max_length=16)  # lava, spikes
    notes: str = Field(default="", max_length=4000)
    sources: dict[str, str] = Field(default_factory=dict)  # project-relative path -> sha256
    saved_at: float = 0.0  # Unix time; runs before it say nothing about this version

    @field_validator("goals")
    @classmethod
    def _unique_names(cls, goals: list[Goal]) -> list[Goal]:
        if len({g.name for g in goals}) != len(goals):
            raise ValueError("goal names must be unique")
        return goals

    @field_validator("rules")
    @classmethod
    def _valid_rules(cls, rules: list[dict[str, Any]]) -> list[dict[str, Any]]:
        parse_rules(rules)
        return rules


def project_dir() -> Path:
    """The Unity project the runs come from: the folder that holds PlaytestData, or unity/."""
    data = data_dir().resolve()
    return data.parent if data.name == "PlaytestData" else REPO_ROOT / "unity"


def scene_key(scene: str) -> str:
    """Scene name as in the telemetry: "" is the arena, a path is its file name."""
    name = re.sub(r"\.unity$", "", scene.rsplit("/", 1)[-1]) if scene else DEFAULT_SCENE
    if not _SCENE.fullmatch(name):
        raise ValueError(f"invalid scene name {scene!r}")
    return name


def _file(scene: str) -> Path:
    return data_dir() / "knowledge" / f"{scene_key(scene)}.json"


def load(scene: str) -> Knowledge | None:
    path = _file(scene)
    if not path.is_file():
        return None
    try:
        return Knowledge.model_validate_json(path.read_text("utf-8"))
    except ValidationError as exc:
        raise ValueError(f"{path}: {exc.errors(include_url=False)}") from exc


def save(
    scene: str,
    goals: list[dict[str, Any]],
    rules: list[dict[str, Any]],
    sources: list[str],
    notes: str = "",
    places: list[dict[str, Any]] | None = None,
    avoid: list[str] | None = None,
) -> Knowledge:
    if not sources:
        raise ValueError("sources: list the scripts you read (Assets/...), to notice changes")
    try:
        known = Knowledge(
            scene=scene_key(scene),
            goals=goals,
            rules=rules,
            notes=notes,
            places=places or [],
            avoid=avoid or [],
            sources=_hashes(sources, scene_key(scene)),
            saved_at=datetime.now(timezone.utc).timestamp(),
        )
    except ValidationError as exc:
        raise ValueError(f"invalid knowledge: {exc.errors(include_url=False)}") from exc
    path = _file(scene)
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_suffix(".tmp")
    tmp.write_text(known.model_dump_json(indent=1) + "\n", encoding="utf-8")
    tmp.replace(path)
    return known


def _hashes(sources: list[str], scene: str) -> dict[str, str]:
    """Hashes of the given files, the other scripts in their folders (a new mechanic is usually a
    new file there) and the scene itself."""
    root = project_dir().resolve()
    assets = root / "Assets"
    files: set[Path] = set()
    for s in sources:
        path = (root / s).resolve()
        if not path.is_relative_to(assets) or path.suffix not in SOURCE_SUFFIXES:
            raise ValueError(f"source {s!r}: must be a script, scene or asset under Assets/")
        if not path.is_file():
            raise ValueError(f"source {s!r}: no such file in {root}")
        files.add(path)
        if path.suffix == ".cs":
            files.update(path.parent.glob("*.cs"))
    files.update(sorted(assets.rglob(f"{scene}.unity"))[:1])

    def digest(f: Path) -> str:  # git may change line endings on checkout: not a change
        return hashlib.sha256(f.read_bytes().replace(b"\r\n", b"\n")).hexdigest()

    return {f.relative_to(root).as_posix(): digest(f) for f in sorted(files)}


def stale_files(known: Knowledge) -> list[str]:
    """Files changed, added or deleted since the knowledge was saved."""
    root = project_dir()
    existing = [s for s in known.sources if (root / s).is_file()]
    now = _hashes(existing, known.scene) if existing else {}
    return sorted(
        s for s in known.sources.keys() | now.keys() if known.sources.get(s) != now.get(s)
    )


_EVENT_LOG = re.compile(r'PlaytestEvents\s*\.\s*Log\s*\([^;"]*"([A-Za-z0-9_]+)"')


def silent_events(known: Knowledge, seen: set[str]) -> list[str]:
    """Events the game's scripts would log that did not happen in a run: a mechanic nobody
    reached, or one that does not work. (In one game a bog should throw the player out; its
    event was wired up, never came, and nothing said so.)"""
    names: set[str] = set()
    for source in known.sources:
        path = project_dir() / source
        if path.suffix == ".cs" and path.is_file():
            names.update(_EVENT_LOG.findall(path.read_text(encoding="utf-8", errors="replace")))
    return sorted(names - seen)


def progress(known: Knowledge) -> dict[str, Any]:
    """What the runs since the knowledge was saved have tested."""
    done: Counter[str] = Counter()
    dropped: Counter[str] = Counter()
    tested: dict[tuple[str, str | None], list[int]] = {}
    rules = parse_rules(known.rules)
    runs = _runs_since(known)
    for run in runs:
        events, end_t = _events(run)
        for name, subject in events.select("name", "subject").iter_rows():
            if name == GOAL_DONE:
                done[subject] += 1
            elif name == GOAL_DROPPED:
                dropped[subject] += 1
        for c in rule_checks(pl.DataFrame({"t": [end_t]}), events, rules):
            total = tested.setdefault((c["rule"], c["subject"]), [0, 0])
            total[0] += c["checked"]
            total[1] += c["broken"]
    ever = {rule for (rule, _), (checked, _) in tested.items() if checked}
    return {
        "runs": [r.name for r in runs],
        "goals": {g.name: {"done": done[g.name], "gave_up": dropped[g.name]} for g in known.goals},
        "rules": [
            {"rule": rule, "subject": subject, "checked": n, "broken": bad}
            for (rule, subject), (n, bad) in sorted(tested.items(), key=str)
            if n
        ],
        "untested_goals": [g.name for g in known.goals if not done[g.name]],
        "untested_rules": [r.name for r in rules if r.name not in ever],
    }


def pick_goals(
    known: Knowledge | None, wanted: list[str | dict[str, Any]] | None
) -> list[dict[str, Any]]:
    """The goals of one run: all saved ones, or what the agent asked for: names of saved goals
    and new ones written out in full."""
    saved = {g["name"]: g for g in goals_for_run(known)} if known else {}
    if wanted is None:
        return list(saved.values())
    if not 1 <= len(wanted) <= 32:
        raise ValueError("goals must be a list of 1..32 goals")
    out = {}
    for w in wanted:
        if isinstance(w, str):
            if w not in saved:
                raise ValueError(f"no saved goal {w!r}; saved: {sorted(saved) or 'none'}")
            out[w] = saved[w]
        else:
            try:
                goal = Goal.model_validate(w)
            except ValidationError as exc:
                raise ValueError(f"invalid goal: {exc.errors(include_url=False)}") from exc
            out[goal.name] = {**goal.model_dump(), "weight": 1.0}
    return list(out.values())


def check_object(kind: str) -> str:
    return _OBJECT.validate_python(kind)


def goals_for_run(known: Knowledge) -> list[dict[str, Any]]:
    """Goals as Unity's PlaytestRequest expects them. Rarely finished goals weigh more, so the
    next run starts with what is still untested."""
    done = progress(known)["goals"]
    return [
        {**g.model_dump(), "weight": round(1.0 / (1 + done[g.name]["done"]) ** 0.5, 4)}
        for g in known.goals
    ]


def _runs_since(known: Knowledge) -> list[Path]:
    root = runs_dir()
    if not root.is_dir():
        return []
    files = [f for f in root.glob(f"*/{TELEMETRY_FILE}") if f.stat().st_mtime >= known.saved_at]
    files.sort(key=lambda f: f.stat().st_mtime, reverse=True)
    out: list[Path] = []
    for f in files:
        with f.open(encoding="utf-8") as fh:
            try:
                scene = json.loads(fh.readline()).get("scene")
            except json.JSONDecodeError:
                continue  # still being written
        if scene == known.scene:
            out.append(f.parent)
        if len(out) == MAX_RUNS:
            break
    return out


def _events(run: Path) -> tuple[pl.DataFrame, float]:
    """Only the events and the end time: 100 times less to parse than the whole telemetry."""
    rows, last_frame = [], ""
    with (run / TELEMETRY_FILE).open(encoding="utf-8") as fh:
        for line in fh:
            if line.startswith('{"type":"event"'):
                try:
                    e = json.loads(line)
                except json.JSONDecodeError:
                    continue  # last line of a run in progress
                data = e.get("data", {})
                rows.append(
                    (e["t"], e["bot_id"], e["name"], data.get("subject"), data.get("value"))
                )
            elif line.startswith('{"type":"frame"'):
                last_frame = line
    m = re.search(r'"t":([0-9.]+)', last_frame)
    end_t = float(m.group(1)) if m else 0.0
    schema = {
        "t": pl.Float64,
        "bot_id": pl.String,
        "name": pl.String,
        "subject": pl.String,
        "value": pl.Float64,
    }
    return pl.DataFrame(rows, schema=schema, orient="row"), end_t
