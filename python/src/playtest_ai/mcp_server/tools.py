"""MCP tool implementations as plain functions (easy to unit-test without an MCP client).

All return JSON-serialisable dicts. Paths are confined to the data directory.
"""

from __future__ import annotations

import json
import re
import time
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

import polars as pl
from pydantic import ValidationError

from playtest_ai import knowledge
from playtest_ai.analysis import find_all
from playtest_ai.analysis.coverage import coverage, not_visited
from playtest_ai.analysis.findings import Finding
from playtest_ai.analysis.heatmap import render_heatmap
from playtest_ai.analysis.mechanics import check_rules as check_mechanics
from playtest_ai.analysis.mechanics import parse_rules, rule_checks
from playtest_ai.analysis.npc import npc_metrics
from playtest_ai.analysis.out_of_bounds import falls_nobody_caught
from playtest_ai.analysis.visual import find_visual_bugs
from playtest_ai.bridge import UnityClient
from playtest_ai.config import run_path, runs_dir
from playtest_ai.evaluation import evaluate
from playtest_ai.reports import write_report
from playtest_ai.telemetry.loader import TELEMETRY_FILE, RunData, load_run
from playtest_ai.telemetry.schema import VISUAL_BUG_KINDS, PlantedBug
from playtest_ai.vision import model as vision_model
from playtest_ai.vision.shots import has_shots

COMPLETE_MARKER = "run_complete.json"
_RUN_ID = re.compile(r"^[A-Za-z0-9_.-]{1,64}$")


def _check_run_id(run_id: str) -> str:
    if not _RUN_ID.match(run_id):
        raise ValueError(f"Invalid run id {run_id!r}: use letters, digits, '_', '-', '.'")
    return run_id


def list_runs() -> dict[str, Any]:
    root = runs_dir()
    runs = []
    if root.exists():
        for d in sorted(root.iterdir()):
            f = d / TELEMETRY_FILE
            if f.is_file():
                runs.append({"run_id": d.name, "size_kb": round(f.stat().st_size / 1024, 1)})
    return {"runs": runs}


def _analyse(
    folder: Path, include_anomalies: bool = True
) -> tuple[RunData, list[Finding], list[PlantedBug], str]:
    """All detectors on one run: telemetry detectors, plus the screenshot classifier when the run
    has screenshots and a model was trained. Returns the planted bugs the result can be scored
    against: visual planted bugs only count when screenshots were actually analysed."""
    run = load_run(folder)
    findings = find_all(run, include_anomalies=include_anomalies)
    known = knowledge.load(run.meta.scene) if run.meta.scene else None
    if known and known.rules:  # the level's own rules, next to the built-in ones
        findings += check_mechanics(run.frames, run.events, parse_rules(known.rules))
    if not has_shots(folder):
        status = "no screenshots"
    elif (model := vision_model.load()) is None:
        status = "no model: run `playtest-ai visual-train`"
    else:
        findings += find_visual_bugs(folder, model)
        status = "ok"
    bugs = [b for b in run.planted_bugs if status == "ok" or b.kind not in VISUAL_BUG_KINDS]
    return run, findings, bugs, status


def _game_errors(run: RunData) -> list[dict[str, Any]]:
    if run.events.is_empty() or "subject" not in run.events.columns:
        return []
    errors = run.events.filter(pl.col("name") == "game_error")
    return (
        errors.group_by("subject")
        .agg(pl.len().alias("count"), pl.col("t").min().round(2).alias("first_t"))
        .sort("first_t")
        .rename({"subject": "message"})
        .to_dicts()
    )


def _world_notes(run: RunData, event: str) -> list[str]:
    """What only Unity knows and the agent has to: `setup_problem` = what the run could not do as
    asked, or left out; `empty_reference` = a field of a game script with nothing in it."""
    if run.events.is_empty() or "subject" not in run.events.columns:
        return []
    return run.events.filter(pl.col("name") == event)["subject"].drop_nulls().to_list()


# Falls out of the world per bot and minute. One bad hole costs a bot about one; a bot that no
# floor holds falls every 3 seconds.
HOPELESS_FALLS = 6.0


def _cannot_stand(run: RunData) -> list[str]:
    """Then the run says nothing about the level, and its many findings even less."""
    if run.events.is_empty() or run.frames.is_empty():
        return []
    falls = run.events.filter(pl.col("name") == "fell_out_of_world").height
    minutes = float(run.frames["t"].max()) / 60 * run.frames["bot_id"].n_unique()  # type: ignore[arg-type]
    if falls < HOPELESS_FALLS * minutes:
        return []
    return [
        f"the bots fell out of the world {falls} times: most of them could not stand on the level, "
        "so do not trust this run's findings. Is the game's player in the scene (tag 'Player' or a "
        "PlayerBody)? Bots take its layer and start near it."
    ]


def find_bugs(run_id: str, include_anomalies: bool = True) -> dict[str, Any]:
    run, findings, bugs, visual = _analyse(run_path(_check_run_id(run_id)), include_anomalies)
    result: dict[str, Any] = {
        "run_id": run_id,
        "scene": run.meta.scene,
        "findings": [f.model_dump() for f in findings],
        # How much of the map the bots saw: bugs can only be found where bots go.
        "coverage": coverage(
            run.frames,
            play_area=run.meta.play_area,
            kill_y=run.meta.kill_y,
            walkable=run.walkable,
        ),
        "visual": {"status": visual},
        # Errors and exceptions of the game's own scripts while the bots played.
        "game_errors": _game_errors(run),
    }
    if warnings := _cannot_stand(run) + _world_notes(run, "setup_problem"):
        result["warnings"] = warnings
    if falls := falls_nobody_caught(run.frames, run.events):
        result["fell_out_of_world"] = falls
    # Reachable floor where no bot was: aim the next run there.
    if gaps := not_visited(run.frames, run.walkable, run.visible_boxes):
        result["not_visited"] = gaps
    # Hints, not findings: some are optional, some are why a door does not close.
    if empty := _world_notes(run, "empty_reference"):
        result["empty_references"] = empty
    if known := knowledge.load(run.meta.scene) if run.meta.scene else None:
        checks = rule_checks(run.frames, run.events, parse_rules(known.rules))
        # A rule no bot tested is unproven, not passed.
        result["untested_rules"] = [c["rule"] for c in checks if not c["checked"]]
        seen = set(run.events["name"].to_list()) if not run.events.is_empty() else set()
        # Never happened: nobody got there, or it is broken.
        if silent := knowledge.silent_events(known, seen):
            result["events_not_seen"] = silent
        if stale := knowledge.stale_files(known):
            result["knowledge_stale"] = stale
    if bugs:
        result["evaluation"] = evaluate(findings, bugs).model_dump()
    return result


def get_knowledge(scene: str = "") -> dict[str, Any]:
    """What is known about a scene's mechanics, what runs have tested of it, and what is stale."""
    known = knowledge.load(scene)
    if known is None:
        return {
            "scene": knowledge.scene_key(scene),
            "exists": False,
            "project_dir": str(knowledge.project_dir()),
            "next_step": "Read the scene's scripts, then call save_knowledge with goals and rules.",
        }
    return {
        "exists": True,
        **known.model_dump(exclude={"sources", "saved_at"}),
        "sources": sorted(known.sources),
        "stale_files": knowledge.stale_files(known),
        "progress": knowledge.progress(known),
    }


def save_knowledge(
    scene: str,
    goals: list[dict[str, Any]],
    rules: list[dict[str, Any]],
    sources: list[str],
    notes: str = "",
    places: list[dict[str, Any]] | None = None,
    avoid: list[str] | None = None,
) -> dict[str, Any]:
    """Create or replace a scene's knowledge (see knowledge.py)."""
    known = knowledge.save(scene, goals, rules, sources, notes, places, avoid)
    return {
        "scene": known.scene,
        "goals": [g.name for g in known.goals],
        "rules": [r["name"] for r in known.rules],
        "watched_files": len(known.sources),
    }


MAX_RULES = 100


def check_rules(run_id: str, rules: list[dict[str, Any]]) -> dict[str, Any]:
    """Check game-mechanics rules (see analysis/mechanics.py) on a recorded run.

    For an agent that read the game's scripts and wants to test what they promise. Returns
    the violations and how often each event occurred (which events the game reports).
    """
    if not isinstance(rules, list) or not 1 <= len(rules) <= MAX_RULES:
        raise ValueError(f"rules must be a list of 1..{MAX_RULES} rules")
    try:
        parsed = parse_rules(rules)
    except ValidationError as exc:
        raise ValueError(f"invalid rules: {exc.errors(include_url=False)}") from exc
    run = load_run(run_path(_check_run_id(run_id)))
    counts = run.events.group_by("name").len().sort("name").rows()
    findings = check_mechanics(run.frames, run.events, parsed)
    return {
        "run_id": run_id,
        "rules": [r.name for r in parsed],
        "event_counts": {name: n for name, n in counts},
        "checks": rule_checks(run.frames, run.events, parsed),
        "findings": [f.model_dump() for f in findings],
    }


def make_report(run_id: str) -> dict[str, Any]:
    """Render heatmap + HTML report into runs/<run_id>/ and return their paths."""
    folder = run_path(_check_run_id(run_id))
    run, findings, bugs, _ = _analyse(folder)
    png = render_heatmap(run.frames, folder / "heatmap.png", findings, title=f"Run {run_id}")
    ev = evaluate(findings, bugs) if bugs else None
    html = write_report(run, findings, png, folder / "report.html", ev)
    return {"heatmap": str(png), "report": str(html), "findings": len(findings)}


def npc_quality(run_id: str) -> dict[str, Any]:
    """Companion-NPC metrics of a run started with bot_type="npc" (see analysis/npc.py)."""
    run = load_run(run_path(_check_run_id(run_id)))
    return {"run_id": run_id, **npc_metrics(run)}


def compare_runs(baseline_run_id: str, candidate_run_id: str) -> dict[str, Any]:
    """Regression check: findings present in the candidate but not near any baseline finding."""
    base = find_bugs(baseline_run_id)["findings"]
    cand = find_bugs(candidate_run_id)["findings"]

    def near(a: dict[str, Any], b: dict[str, Any]) -> bool:
        ax, _, az = a["position"]
        bx, _, bz = b["position"]
        return a["kind"] == b["kind"] and ((ax - bx) ** 2 + (az - bz) ** 2) ** 0.5 < 3.0

    new = [c for c in cand if not any(near(c, b) for b in base)]
    fixed = [b for b in base if not any(near(b, c) for c in cand)]
    return {"new_findings": new, "fixed_findings": fixed}


# random: scripted walker; explorer: trained RL policy; mixed: both, alternating;
# npc / npc_teacher: walker leaders, each followed by a companion NPC driven by the trained
# model / by the scripted teacher.
BOT_TYPES = ("random", "explorer", "mixed", "npc", "npc_teacher")
VISUAL_BUG_MODES = ("planted", "random")
# Scene name or project-relative path; no drive letters, no leading slash, no '..'.
SCENE_RE = re.compile(r"[A-Za-z0-9_][A-Za-z0-9_ ./-]{0,127}")


def run_playtest(
    bots: int = 8,
    duration_s: float = 120.0,
    bot_type: str = "random",
    seed: int = 0,
    time_scale: float = 0.0,
    run_id: str | None = None,
    record_demos: bool = False,
    screenshots: bool = False,
    visual_bugs: str = "planted",
    scene: str = "",
    inject_bugs: int = 0,
    use_knowledge: bool = True,
    goals: list[str | dict[str, Any]] | None = None,
    around: str = "",
    around_m: float = 15.0,
    goal_share: float = 0.5,
    game_player: bool = True,
) -> dict[str, Any]:
    """Ask the open Unity Editor to start a playtest. Telemetry appears in runs/<run_id>/.

    record_demos (npc_teacher only): also save ML-Agents demonstrations to data/demos.
    screenshots: also save first-person screenshots of up to 8 bots (visual bug classifier).
    visual_bugs: "planted" (the level's fixed visual bugs) or "random" (training data).
    scene: "" = the test arena; otherwise a scene name or "Assets/....unity" path in the project
        (any scene: spawn points, play area and kill height come from its geometry).
    inject_bugs: plant this many random gameplay bugs of each kind (invisible wall, collider
        hole, jump pad with a force typo, lag zone) at random walkable spots: mutation testing,
        which measures the detectors on a scene that has no bugs planted by hand.
    use_knowledge: half of the walkers follow the goals saved for the scene (save_knowledge).
    goals: only these: names of saved goals and new ones written out in full.
    around, around_m: test only the part of the level near objects of this kind.
    goal_share: share of the walkers that follow goals; the rest wanders.
    game_player: play the game's own player if it has a PlayerBody adapter.
    """
    if visual_bugs not in VISUAL_BUG_MODES:
        raise ValueError(f"visual_bugs must be one of {VISUAL_BUG_MODES}")
    if scene and (not SCENE_RE.fullmatch(scene) or ".." in scene):
        raise ValueError("scene must be a scene name or an Assets/... path inside the project")
    if not 0 <= inject_bugs <= 5:
        raise ValueError("inject_bugs must be between 0 and 5")
    if not 1 <= bots <= 64:
        raise ValueError("bots must be between 1 and 64")
    if not 5 <= duration_s <= 3600:
        raise ValueError("duration_s must be between 5 and 3600")
    if bot_type not in BOT_TYPES:
        raise ValueError(f"bot_type must be one of {BOT_TYPES}")
    if time_scale != 0 and not 0.1 <= time_scale <= 10:
        raise ValueError("time_scale must be 0 (as fast as possible) or between 0.1 and 10")
    if not 0 <= seed <= 1_000_000:
        raise ValueError("seed must be between 0 and 1000000")
    if record_demos and bot_type != "npc_teacher":
        raise ValueError("record_demos needs bot_type 'npc_teacher'")
    # Not for NPC runs: their leaders' paths are part of what npc_quality compares.
    use_knowledge = use_knowledge and bot_type in ("random", "mixed")
    known = knowledge.load(scene) if use_knowledge else None
    if goals is not None and bot_type not in ("random", "mixed"):
        raise ValueError("goals need bot_type 'random' or 'mixed'")
    if not 0 <= goal_share <= 1:
        raise ValueError("goal_share must be between 0 and 1")
    if not 3 <= around_m <= 200:
        raise ValueError("around_m must be between 3 and 200")
    chosen = knowledge.pick_goals(known, goals)
    task: dict[str, Any] = {"goal_share": goal_share, "game_player": game_player}
    if around:
        try:
            task |= {"around": knowledge.check_object(around), "around_m": around_m}
        except ValidationError as exc:
            raise ValueError(
                "around must be a script class or object name, like 'Brazier'"
            ) from exc
    if known:
        task |= {
            "places": [p.model_dump(exclude_none=True) for p in known.places],
            "avoid": known.avoid,
        }
    run_id = _check_run_id(run_id or datetime.now(timezone.utc).strftime("run_%Y%m%d_%H%M%S"))
    # A rerun with the same id (benchmarks) must not look complete before Unity has written it.
    (run_path(run_id) / COMPLETE_MARKER).unlink(missing_ok=True)
    reply = UnityClient().start_playtest(
        run_id,
        bots,
        duration_s,
        bot_type,
        seed,
        time_scale,
        record_demos,
        screenshots,
        visual_bugs,
        scene,
        inject_bugs,
        chosen,
        task,
    )
    if known:
        stale = knowledge.stale_files(known)
        used = f"stale, update it: {', '.join(stale[:10])}" if stale else "used"
    else:
        used = "off" if not use_knowledge else "none for this scene: see get_knowledge"
    return {
        "run_id": run_id,
        "unity": reply,
        "knowledge": used,
        "goals": [g["name"] for g in chosen],
        # Fast runs take what the machine needs, usually a few seconds.
        "expected_wall_time_s": round(duration_s / time_scale, 1) if time_scale else None,
    }


def run_status(run_id: str) -> dict[str, Any]:
    """'complete' once Unity wrote run_complete.json ('failed' if it says why the run broke),
    'recording' while telemetry grows."""
    folder = run_path(_check_run_id(run_id))
    marker = folder / COMPLETE_MARKER
    if marker.is_file():
        try:
            info = json.loads(marker.read_text("utf-8"))
        except json.JSONDecodeError:
            # Unity is still writing the marker (seen as an empty file): not complete yet.
            return {"run_id": run_id, "state": "recording"}
        if info.get("error"):  # the run could not start or play on
            return {"run_id": run_id, "state": "failed", **info}
        return {"run_id": run_id, "state": "complete", **info}
    if (folder / TELEMETRY_FILE).is_file():
        return {"run_id": run_id, "state": "recording"}
    return {"run_id": run_id, "state": "pending"}


def run_timeout_s(duration_s: float, time_scale: float) -> float:
    """When to give up on a run. A fast run (0) of a heavy game may be no faster than real time."""
    return duration_s / (time_scale or 1.0) * 4 + 120


def wait_for_run(run_id: str, timeout_s: float = 600.0, poll_s: float = 0.1) -> dict[str, Any]:
    """Block until the run is complete or the timeout expires."""
    deadline = time.monotonic() + timeout_s
    while True:
        status = run_status(run_id)
        if status["state"] in ("complete", "failed") or time.monotonic() >= deadline:
            return status
        time.sleep(poll_s)


def unity_status() -> dict[str, Any]:
    return UnityClient().status()
