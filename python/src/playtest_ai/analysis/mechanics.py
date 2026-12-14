"""Game mechanics: rules over game events ("a pulled lever opens its door within 2 s").

Movement telemetry cannot tell that a door did not open or a key was not spent: nothing looks
wrong in how bots move. The game reports what its mechanics do as events
(`PlaytestEvents.Log` in Unity: name, subject = which object, value = a number such as the key
count), and rules say what must follow from what. A broken rule that repeats is a finding.

Rules are data, not code, so an AI agent can read the game's scripts and write new ones for a
mechanic it has never seen (MCP tool `check_rules`). Two generic kinds cover most mechanics:

- `expect_after`: after event `when` on a subject, event `expect` on the same subject must follow
  within `within_s`. With `cancelled_by` it is a state: the subject must be in the `expect` state
  at the deadline (already open counts; door_closed undoes door_opened).
- `counter_change`: `counter_events` carry the counter's value after the event (keys, ammo,
  health); on event `on` the value must change by exactly `change`.
"""

from __future__ import annotations

from collections import defaultdict
from typing import Annotated, Any, Literal

import numpy as np
import polars as pl
from pydantic import BaseModel, Field, TypeAdapter

from playtest_ai.analysis.findings import Finding

EventName = Annotated[str, Field(pattern=r"^[A-Za-z0-9_.:-]{1,64}$")]


class ExpectAfter(BaseModel):
    type: Literal["expect_after"]
    name: str = Field(min_length=1, max_length=120)
    when: EventName
    expect: EventName
    cancelled_by: EventName | None = None
    within_s: float = Field(default=2.0, gt=0, le=60)
    same_subject: bool = True


class CounterChange(BaseModel):
    type: Literal["counter_change"]
    name: str = Field(min_length=1, max_length=120)
    counter_events: list[EventName] = Field(min_length=1, max_length=16)
    on: EventName
    change: float


Rule = Annotated[ExpectAfter | CounterChange, Field(discriminator="type")]
_RULES: TypeAdapter[list[Rule]] = TypeAdapter(list[Rule])

# Rules for the mechanics in this project's levels (Lever, Door, KeyPickup, LockedDoor in
# Unity's Runtime/Mechanics). Written from reading those scripts, the way an agent would for a
# new game. Rules whose events never occur (the arena has no doors) find nothing.
DEFAULT_RULES: list[dict[str, Any]] = [
    {
        "type": "expect_after",
        "name": "a pulled lever opens its door",
        "when": "lever_pulled",
        "expect": "door_opened",
        "cancelled_by": "door_closed",
        "within_s": 2.0,
    },
    {
        "type": "counter_change",
        "name": "unlocking a door spends a key",
        "counter_events": ["key_picked", "door_unlocked"],
        "on": "door_unlocked",
        "change": -1,
    },
]


def parse_rules(rules: list[dict[str, Any]]) -> list[ExpectAfter | CounterChange]:
    """Validate rules from JSON (also from an MCP client): unknown types or fields fail."""
    return _RULES.validate_python(rules)


def default_rules() -> list[ExpectAfter | CounterChange]:
    return parse_rules(DEFAULT_RULES)


def check_rules(
    frames: pl.DataFrame,
    events: pl.DataFrame,
    rules: list[ExpectAfter | CounterChange],
    min_occurrences: int = 2,
) -> list[Finding]:
    """One `rule_violation` finding per (rule, subject) broken at least `min_occurrences` times
    (a single odd event can be a race between two bots; a bug repeats). Position: mean of where
    the bots were when the rule broke."""
    if events.is_empty() or "subject" not in events.columns:
        return []
    ev = events.sort("t").to_dicts()
    end_t = float(frames["t"].max()) if frames.height else 0.0
    groups: dict[tuple[str, str], list[dict[str, Any]]] = defaultdict(list)
    totals: dict[tuple[str, str], int] = defaultdict(int)
    for rule in rules:
        checker = _expect_after if isinstance(rule, ExpectAfter) else _counter_change
        for e, broken in checker(rule, ev, end_t):
            key = (rule.name, e["subject"] or "")
            totals[key] += 1
            if broken:
                groups[key].append(e)

    findings = []
    for (rule_name, subject), bad in groups.items():
        if len(bad) < min_occurrences:
            continue
        pos = np.array([_position(frames, e["bot_id"], e["t"]) for e in bad]).mean(axis=0)
        findings.append(
            Finding(
                kind="rule_violation",
                position=(
                    round(float(pos[0]), 2),
                    round(float(pos[1]), 2),
                    round(float(pos[2]), 2),
                ),
                occurrences=len(bad),
                bot_ids=sorted({e["bot_id"] for e in bad}),
                first_t=round(min(e["t"] for e in bad), 2),
                details=f"rule '{rule_name}' broken for {subject or '(no subject)'}: "
                f"{len(bad)} of {totals[(rule_name, subject)]} times",
            )
        )
    return sorted(findings, key=lambda f: -f.occurrences)


def _expect_after(rule: ExpectAfter, ev: list[dict[str, Any]], end_t: float):
    for e in ev:
        if e["name"] != rule.when:
            continue
        deadline = e["t"] + rule.within_s
        if deadline > end_t:
            continue  # the run ended before we could know

        def related(o: dict[str, Any], e: dict[str, Any] = e) -> bool:
            return not rule.same_subject or o["subject"] == e["subject"]

        if rule.cancelled_by is None:
            ok = any(
                o["name"] == rule.expect and related(o) and e["t"] <= o["t"] <= deadline for o in ev
            )
        else:  # a state: the last of expect / cancelled_by before the deadline must be expect
            last = None
            for o in ev:
                if o["t"] > deadline:
                    break
                if o["name"] in (rule.expect, rule.cancelled_by) and related(o):
                    last = o["name"]
            ok = last == rule.expect
        yield e, not ok


def _counter_change(rule: CounterChange, ev: list[dict[str, Any]], end_t: float):
    last_value: dict[str, float] = {}
    for e in ev:
        if e["name"] not in rule.counter_events or e["value"] is None:
            continue
        before = last_value.get(e["bot_id"])
        if e["name"] == rule.on and before is not None:
            yield e, abs(e["value"] - (before + rule.change)) > 1e-6
        last_value[e["bot_id"]] = e["value"]


def _position(frames: pl.DataFrame, bot_id: str, t: float) -> tuple[float, float, float]:
    """Where the bot was at time t (nearest sample); the event itself carries no position."""
    bot = frames.filter(pl.col("bot_id") == bot_id)
    if bot.is_empty():
        return (0.0, 0.0, 0.0)
    i = int(np.abs(bot["t"].to_numpy() - t).argmin())
    return (float(bot["x"][i]), float(bot["y"][i]), float(bot["z"][i]))
