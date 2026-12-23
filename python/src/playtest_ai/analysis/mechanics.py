"""Game mechanics: rules over game events ("a pulled lever opens its door within 2 s").

Movement telemetry cannot tell that a door did not open or a key was not spent: nothing looks
wrong in how bots move. The game reports what its mechanics do as events
(`PlaytestEvents.Log` in Unity: name, subject = which object, value = a number such as the key
count), and rules say what must follow from what. A broken rule that repeats is a finding.

Rules are data, not code, so an AI agent can read the game's scripts and write new ones for a
mechanic it has never seen (MCP tool `check_rules`). Three generic kinds cover most mechanics:

- `expect_after`: after event `when` on a subject, event `expect` on the same subject must follow
  within `within_s`. With `cancelled_by` it is a state: the subject must be in the `expect` state
  at the deadline (already open counts; door_closed undoes door_opened).
- `counter_change`: `counter_events` carry the counter's value after the event (keys, ammo,
  health); on event `on` the value must change by exactly `change`. After a `reset_on` event
  (death empties the pockets) the count is unknown until the next counter event.
- `needs`: event `event` may only happen while (or after) `needs` has: the vault is entered only
  when its brazier burns. The other direction of `expect_after`: it finds bypasses, ways round
  that the designer did not think of. Broken once is enough: a way in is a way in.
- `value_range`: the value of `events` must stay within `min`..`max` (health never above 100).
"""

from __future__ import annotations

from collections import defaultdict
from typing import Annotated, Any, Literal

import numpy as np
import polars as pl
from pydantic import BaseModel, Field, TypeAdapter, model_validator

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
    reset_on: list[EventName] = Field(default_factory=list, max_length=16)


class ValueRange(BaseModel):
    type: Literal["value_range"]
    name: str = Field(min_length=1, max_length=120)
    events: list[EventName] = Field(min_length=1, max_length=16)
    min: float | None = None
    max: float | None = None

    @model_validator(mode="after")
    def _has_a_limit(self) -> ValueRange:
        if self.min is None and self.max is None:
            raise ValueError("value_range needs min, max or both")
        return self


class Needs(BaseModel):
    type: Literal["needs"]
    name: str = Field(min_length=1, max_length=120)
    event: EventName
    needs: EventName
    undone_by: EventName | None = None  # e.g. brazier_out: from then on it is needed again
    subject: str | None = Field(default=None, max_length=120)  # only this object fulfils it
    same_bot: bool = False  # the bot itself must have done it (picked up the key)
    grace_s: float = Field(default=2.0, ge=0, le=60)  # still allowed this long after undone_by


AnyRule = ExpectAfter | CounterChange | ValueRange | Needs
Rule = Annotated[AnyRule, Field(discriminator="type")]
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


def parse_rules(rules: list[dict[str, Any]]) -> list[AnyRule]:
    """Validate rules from JSON (also from an MCP client): unknown types or fields fail."""
    return _RULES.validate_python(rules)


def default_rules() -> list[AnyRule]:
    return parse_rules(DEFAULT_RULES)


def check_rules(
    frames: pl.DataFrame,
    events: pl.DataFrame,
    rules: list[AnyRule],
    min_occurrences: int = 2,
) -> list[Finding]:
    """One `rule_violation` finding per (rule, subject) broken at least `min_occurrences` times
    (a single odd event can be a race between two bots; a bug repeats). Position: mean of where
    the bots were when the rule broke."""
    groups, totals = _evaluate(frames, events, rules)
    once = {r.name for r in rules if r.type == "needs"}
    findings = []
    for (rule_name, subject), bad in groups.items():
        if len(bad) < (1 if rule_name in once else min_occurrences):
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


def rule_checks(
    frames: pl.DataFrame, events: pl.DataFrame, rules: list[AnyRule]
) -> list[dict[str, Any]]:
    """How often each rule was tested, per object. No findings can mean "works" or "no bot ever
    got there"; a rule nothing tested is listed once with subject None and checked 0."""
    groups, totals = _evaluate(frames, events, rules)
    out = []
    for rule in rules:
        subjects = sorted(s for name, s in totals if name == rule.name)
        for s in subjects:
            key = (rule.name, s)
            out.append(
                {
                    "rule": rule.name,
                    "subject": s or None,
                    "checked": totals[key],
                    "broken": len(groups.get(key, [])),
                }
            )
        if not subjects:
            out.append({"rule": rule.name, "subject": None, "checked": 0, "broken": 0})
    return out


def _evaluate(frames: pl.DataFrame, events: pl.DataFrame, rules: list[AnyRule]):
    """(broken events, number of tests), both per (rule name, subject)."""
    groups: dict[tuple[str, str], list[dict[str, Any]]] = defaultdict(list)
    totals: dict[tuple[str, str], int] = defaultdict(int)
    if events.is_empty() or "subject" not in events.columns:
        return groups, totals
    ev = events.sort("t").to_dicts()
    end_t = float(frames["t"].max()) if frames.height else 0.0
    checkers = {
        "expect_after": _expect_after,
        "counter_change": _counter_change,
        "value_range": _value_range,
        "needs": _needs,
    }
    for rule in rules:
        for e, broken in checkers[rule.type](rule, ev, end_t):
            key = (rule.name, e["subject"] or "")
            totals[key] += 1
            if broken:
                groups[key].append(e)
    return groups, totals


def _value_range(rule: ValueRange, ev: list[dict[str, Any]], end_t: float):
    for e in ev:
        if e["name"] in rule.events and e["value"] is not None:
            low = rule.min is not None and e["value"] < rule.min
            high = rule.max is not None and e["value"] > rule.max
            yield e, low or high


def _needs(rule: Needs, ev: list[dict[str, Any]], end_t: float):
    since: dict[str, float] = {}  # who fulfilled it ("" = anybody) -> allowed until
    for e in ev:
        who = (e["bot_id"] or "") if rule.same_bot else ""
        ours = rule.subject is None or e["subject"] == rule.subject
        if e["name"] == rule.needs and ours:
            since[who] = float("inf")
        elif rule.undone_by and e["name"] == rule.undone_by and ours:
            # Undone by the world (a fire burns out) or by the bot itself.
            for k in [who] if rule.same_bot and who in since else list(since):
                since[k] = min(since[k], e["t"] + rule.grace_s)
        elif e["name"] == rule.event:
            yield e, e["t"] > since.get(who, -1.0)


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
        if e["name"] in rule.reset_on:
            last_value.pop(e["bot_id"], None)
            continue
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
