"""Synthetic telemetry with known, planted bugs.

Lets the whole Python side (detectors, evaluation, MCP server, CI) be developed and tested
without Unity. The bot "physics" is deliberately simple; it only has to produce the same
signatures real bugs produce in Unity.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path

import numpy as np

from playtest_ai.telemetry.loader import TELEMETRY_FILE
from playtest_ai.telemetry.schema import Event, Frame, Meta, PlantedBug

ARENA_HALF = 20.0
SPEED = 4.0
GRAVITY = 9.81
STUCK_SECONDS = 5.0
RESPAWN_BELOW = -30.0

DEFAULT_BUGS = [
    PlantedBug(bug_id="stuck_corner_1", kind="stuck_corner", center=(15.0, 0.0, 15.0), radius=2.0),
    PlantedBug(
        bug_id="collider_hole_1", kind="collider_hole", center=(-15.0, 0.0, 5.0), radius=1.5
    ),
    PlantedBug(
        bug_id="invisible_wall_1", kind="invisible_wall", center=(0.0, 0.0, -12.0), radius=2.0
    ),
    PlantedBug(bug_id="physics_spike_1", kind="physics_spike", center=(8.0, 0.0, -6.0), radius=1.5),
]


@dataclass
class _Bot:
    bot_id: str
    pos: np.ndarray
    target: np.ndarray
    vel: np.ndarray = field(default_factory=lambda: np.zeros(3))
    grounded: bool = True
    state: str = "walk"  # walk | stuck | fall | air
    state_until: float = 0.0
    inp: np.ndarray = field(default_factory=lambda: np.zeros(3))
    last_bug: str | None = None


def _random_point(rng: np.random.Generator) -> np.ndarray:
    xz = rng.uniform(-ARENA_HALF + 1, ARENA_HALF - 1, size=2)
    return np.array([xz[0], 0.0, xz[1]])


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
        target = np.array(bugs[i % len(bugs)].center) if i < 2 * len(bugs) else _random_point(rng)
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

    steps = int(duration_s * tick_hz)
    for step in range(steps):
        t = round(step * dt, 4)
        for bot in state:
            events = _step(bot, t, dt, rng, bugs)
            fps = float(np.clip(rng.normal(60, 3), 20, 144))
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
    bot.pos = np.array([rng.uniform(-2, 2), 0.0, rng.uniform(-2, 2)])
    bot.vel = np.zeros(3)
    bot.grounded = True
    bot.state = "walk"
    bot.target = _random_point(rng)
    bot.last_bug = None


def _step(
    bot: _Bot, t: float, dt: float, rng: np.random.Generator, bugs: list[PlantedBug]
) -> list[str]:
    events: list[str] = []

    if bot.state == "stuck":
        bot.vel = np.zeros(3)  # input keeps pushing, nothing moves
        if t >= bot.state_until:
            _respawn(bot, rng)
            events.append("respawn")
        return events

    if bot.state in ("fall", "air"):
        bot.vel[1] -= GRAVITY * dt
        bot.pos = bot.pos + bot.vel * dt
        if bot.state == "air" and bot.pos[1] <= 0.0:
            bot.pos[1] = 0.0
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
    to_target = bot.target - bot.pos
    to_target[1] = 0.0
    dist = float(np.linalg.norm(to_target))
    if dist < 0.5:
        bot.target = _random_point(rng)
        to_target = bot.target - bot.pos
        to_target[1] = 0.0
        dist = float(np.linalg.norm(to_target))
    direction = to_target / max(dist, 1e-6)
    jump = rng.random() < 0.01
    bot.inp = np.array([direction[0], direction[2], 1.0 if jump else 0.0])
    bot.vel = direction * SPEED
    bot.pos = bot.pos + bot.vel * dt
    if jump:
        bot.vel[1] = 5.0
        bot.grounded = False
        bot.state = "air"
        events.append("jump")
        return events

    for bug in bugs:
        if np.hypot(bot.pos[0] - bug.center[0], bot.pos[2] - bug.center[2]) > bug.radius:
            continue
        if bug.kind in ("stuck_corner", "invisible_wall"):
            bot.state, bot.state_until = "stuck", t + STUCK_SECONDS
            bot.vel = np.zeros(3)
        elif bug.kind == "collider_hole":
            bot.state, bot.grounded = "fall", False
        elif bug.kind == "physics_spike" and bot.last_bug != bug.bug_id:
            bot.state, bot.grounded = "air", False
            bot.vel = np.array([rng.normal(0, 8), 25.0, rng.normal(0, 8)])
            events.append("launched")
        bot.last_bug = bug.bug_id
        break
    return events
