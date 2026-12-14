"""Synthetic telemetry with known, planted bugs.

Lets the whole Python side (detectors, evaluation, MCP server, CI) be developed and tested
without Unity. The bot "physics" is deliberately simple; it only has to produce the same
signatures real bugs produce in Unity, with the same player-like bot reactions as
RandomWalkerBot.cs (blocked -> short pause -> new target; trapped too long -> give up).

Positions are the capsule centre, like Unity: y = 1.0 when standing on the floor.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path

import numpy as np

from playtest_ai.telemetry.loader import TELEMETRY_FILE
from playtest_ai.telemetry.schema import Event, Frame, Meta, PlantedBug, VisibleBox

ARENA_HALF = 20.0
STAND_Y = 1.0
SPEED = 4.0
GRAVITY = 9.81
BLOCKED_SECONDS = 1.2  # RandomWalkerBot.retargetWhenBlockedAfter
GIVE_UP_SECONDS = 15.0  # RandomWalkerBot.giveUpAfter
RESPAWN_BELOW = -30.0

DEFAULT_BUGS = [
    PlantedBug(bug_id="stuck_trap_1", kind="stuck_trap", center=(15.0, 0.0, 15.0), radius=2.0),
    PlantedBug(
        bug_id="collider_hole_1", kind="collider_hole", center=(-15.0, 0.0, 5.0), radius=1.5
    ),
    PlantedBug(
        bug_id="invisible_wall_1", kind="invisible_wall", center=(0.0, 0.0, -12.0), radius=2.0
    ),
    PlantedBug(bug_id="physics_spike_1", kind="physics_spike", center=(8.0, 0.0, -6.0), radius=1.5),
    PlantedBug(bug_id="perf_hotspot_1", kind="perf_hotspot", center=(-8.0, 0.0, -12.0), radius=2.5),
]

BASE_FRAME_MS = 16.7
HOTSPOT_MS_PER_BOT = 6.0  # LaggyZone.costMsPerBot

DEFAULT_BOXES = [
    # The floor is drawn everywhere, also over the collider hole (it has no collider, not no mesh).
    VisibleBox(name="Floor", min=(-20.0, -1.0, -20.0), max=(20.0, 0.0, 20.0)),
    VisibleBox(name="Wall_N", min=(-21.0, 0.0, 20.0), max=(21.0, 6.0, 21.0)),
    VisibleBox(name="Wall_S", min=(-21.0, 0.0, -21.0), max=(21.0, 6.0, -20.0)),
    VisibleBox(name="Wall_E", min=(20.0, 0.0, -20.0), max=(21.0, 6.0, 20.0)),
    VisibleBox(name="Wall_W", min=(-21.0, 0.0, -20.0), max=(-20.0, 6.0, 20.0)),
    # The trap pit is visible (walls and floor): being trapped there is still a bug.
    VisibleBox(name="Pit", min=(13.5, -3.0, 13.5), max=(16.5, 0.0, 16.5)),
]


@dataclass
class _Bot:
    bot_id: str
    pos: np.ndarray
    target: np.ndarray
    vel: np.ndarray = field(default_factory=lambda: np.zeros(3))
    grounded: bool = True
    state: str = "walk"  # walk | blocked | trapped | fall | air
    state_until: float = 0.0
    inp: np.ndarray = field(default_factory=lambda: np.zeros(3))
    launched_from: str | None = None


def _random_point(rng: np.random.Generator) -> np.ndarray:
    xz = rng.uniform(-ARENA_HALF + 1, ARENA_HALF - 1, size=2)
    return np.array([xz[0], STAND_Y, xz[1]])


def generate_run(
    out_dir: Path,
    run_id: str = "synthetic",
    bots: int = 8,
    duration_s: float = 120.0,
    tick_hz: float = 10.0,
    seed: int = 7,
    bugs: list[PlantedBug] | None = None,
) -> Path:
    """Write `out_dir/<run_id>/telemetry.jsonl` and return its path."""
    rng = np.random.default_rng(seed)
    bugs = DEFAULT_BUGS if bugs is None else bugs
    dt = 1.0 / tick_hz
    kill_y = -10.0

    state = []
    for i in range(bots):
        pos = _random_point(rng)
        # The first bots are sent straight at a planted bug so every bug gets visited.
        if i < 2 * len(bugs):
            target = np.array(bugs[i % len(bugs)].center) + np.array([0.0, STAND_Y, 0.0])
        else:
            target = _random_point(rng)
        state.append(_Bot(bot_id=f"bot_{i:02d}", pos=pos, target=target))

    lines: list[str] = [
        Meta(
            run_id=run_id,
            scene="SyntheticArena",
            source="synthetic",
            started_at=datetime.now(timezone.utc).isoformat(timespec="seconds"),
            tick_hz=tick_hz,
            bot_count=bots,
            kill_y=kill_y,
        ).model_dump_json()
    ]
    lines += [b.model_dump_json() for b in bugs]
    lines += [b.model_dump_json() for b in DEFAULT_BOXES]

    steps = int(duration_s * tick_hz)
    hotspots = [b for b in bugs if b.kind == "perf_hotspot"]
    for step in range(steps):
        t = round(step * dt, 4)
        tick_events = [_step(bot, t, dt, rng, bugs) for bot in state]
        # FPS belongs to the frame: one value shared by every bot at this tick.
        in_hotspot = sum(
            np.hypot(bot.pos[0] - h.center[0], bot.pos[2] - h.center[2]) <= h.radius
            for bot in state
            for h in hotspots
        )
        frame_ms = max(BASE_FRAME_MS + rng.normal(0, 1.0) + HOTSPOT_MS_PER_BOT * in_hotspot, 5.0)
        fps = 1000.0 / frame_ms
        for bot, events in zip(state, tick_events, strict=True):
            lines.append(
                Frame(
                    t=t,
                    bot_id=bot.bot_id,
                    pos=tuple(round(float(v), 3) for v in bot.pos),
                    vel=tuple(round(float(v), 3) for v in bot.vel),
                    grounded=bot.grounded,
                    input=tuple(round(float(v), 3) for v in bot.inp),
                    fps=round(fps, 1),
                ).model_dump_json()
            )
            lines += [Event(t=t, bot_id=bot.bot_id, name=name).model_dump_json() for name in events]

    path = out_dir / run_id / TELEMETRY_FILE
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("\n".join(lines) + "\n", encoding="utf-8")
    return path


def _respawn(bot: _Bot, rng: np.random.Generator) -> None:
    bot.pos = np.array([rng.uniform(-2, 2), STAND_Y, rng.uniform(-2, 2)])
    bot.vel = np.zeros(3)
    bot.grounded = True
    bot.state = "walk"
    bot.target = _random_point(rng)
    bot.launched_from = None


def _direction(bot: _Bot) -> np.ndarray:
    to = bot.target - bot.pos
    to[1] = 0.0
    return to / max(float(np.linalg.norm(to)), 1e-6)


def _step(
    bot: _Bot, t: float, dt: float, rng: np.random.Generator, bugs: list[PlantedBug]
) -> list[str]:
    events: list[str] = []

    if bot.state == "blocked":  # pushing against an invisible wall
        bot.vel = np.zeros(3)
        if t >= bot.state_until:
            bot.target = _random_point(rng)
            bot.state = "walk"
        return events

    if bot.state == "trapped":  # in the pit: wanders a little, cannot climb out
        d = rng.normal(0, 1, size=2)
        d /= max(float(np.linalg.norm(d)), 1e-6)
        bot.inp = np.array([d[0], d[1], 1.0 if rng.random() < 0.1 else 0.0])
        bot.pos[[0, 2]] += rng.normal(0, 0.05, size=2)
        bot.vel = np.zeros(3)
        if t >= bot.state_until:
            events.append("gave_up")
            _respawn(bot, rng)
            events.append("respawn")
        return events

    if bot.state in ("fall", "air"):
        bot.vel[1] -= GRAVITY * dt
        bot.pos = bot.pos + bot.vel * dt
        bot.pos[[0, 2]] = np.clip(bot.pos[[0, 2]], -ARENA_HALF + 0.5, ARENA_HALF - 0.5)
        if bot.state == "air" and bot.pos[1] <= STAND_Y:
            bot.pos[1] = STAND_Y
            bot.vel[1] = 0.0
            bot.grounded = True
            bot.state = "walk"
            events.append("landed")
        elif bot.state == "fall" and bot.pos[1] < RESPAWN_BELOW:
            events.append("fell_out_of_world")
            _respawn(bot, rng)
            events.append("respawn")
        return events

    # walk
    if np.hypot(*(bot.target - bot.pos)[[0, 2]]) < 0.5:
        bot.target = _random_point(rng)
    direction = _direction(bot)
    jump = rng.random() < 0.01
    bot.inp = np.array([direction[0], direction[2], 1.0 if jump else 0.0])
    bot.vel = direction * SPEED
    new_pos = bot.pos + bot.vel * dt
    if jump:
        bot.pos = new_pos
        bot.vel[1] = 5.0
        bot.grounded = False
        bot.state = "air"
        events.append("jump")
        return events

    for bug in bugs:
        if np.hypot(new_pos[0] - bug.center[0], new_pos[2] - bug.center[2]) > bug.radius:
            continue
        if bug.kind == "invisible_wall":
            # Stop at the edge without entering, like hitting a collider.
            bot.state, bot.state_until = "blocked", t + BLOCKED_SECONDS
            bot.vel = np.zeros(3)
            return events
        if bug.kind == "stuck_trap":
            bot.pos = np.array([bug.center[0], -2.0, bug.center[2]]) + np.array(
                [rng.uniform(-1, 1), 0.0, rng.uniform(-1, 1)]
            )
            bot.state, bot.state_until = "trapped", t + GIVE_UP_SECONDS
            bot.vel = np.zeros(3)
            return events
        if bug.kind == "collider_hole":
            bot.pos = new_pos
            bot.state, bot.grounded = "fall", False
            return events
        if bug.kind == "physics_spike" and bot.launched_from != bug.bug_id:
            bot.pos = new_pos
            bot.state, bot.grounded = "air", False
            bot.vel = np.array([rng.normal(0, 8), 25.0, rng.normal(0, 8)])
            bot.launched_from = bug.bug_id
            events.append("launched")
            return events
    bot.pos = new_pos
    return events
