"""Game mechanics: rule checks over game events, and bots passing through walls."""

from __future__ import annotations

import polars as pl
import pytest
from pydantic import ValidationError

from playtest_ai.analysis.clipping import find_wall_clips
from playtest_ai.analysis.fall_through import find_fall_through
from playtest_ai.analysis.mechanics import check_rules, default_rules, parse_rules, rule_checks
from playtest_ai.telemetry.schema import VisibleBox

EVENT_SCHEMA = {
    "t": pl.Float64,
    "bot_id": pl.Utf8,
    "name": pl.Utf8,
    "subject": pl.Utf8,
    "value": pl.Float64,
}


def _events(rows: list[tuple[float, str, str, str | None, float | None]]) -> pl.DataFrame:
    return pl.DataFrame(
        {k: [r[i] for r in rows] for i, k in enumerate(EVENT_SCHEMA)}, schema=EVENT_SCHEMA
    )


def _frames(path: list[tuple[float, float, float]], bot_id: str = "b", dt: float = 0.1):
    n = len(path)
    zero = [0.0] * n
    return pl.DataFrame(
        {
            "t": [dt * i for i in range(n)],
            "bot_id": [bot_id] * n,
            "x": [p[0] for p in path],
            "y": [p[1] for p in path],
            "z": [p[2] for p in path],
            "vx": zero,
            "vy": zero,
            "vz": zero,
            "grounded": [True] * n,
            "ix": zero,
            "iz": zero,
            "jump": zero,
            "fps": [60.0] * n,
        }
    )


LEVER_RULE = {
    "type": "expect_after",
    "name": "a pulled lever opens its door",
    "when": "lever_pulled",
    "expect": "door_opened",
    "cancelled_by": "door_closed",
    "within_s": 2.0,
}
KEY_RULE = {
    "type": "counter_change",
    "name": "unlocking a door spends a key",
    "counter_events": ["key_picked", "door_unlocked"],
    "on": "door_unlocked",
    "change": -1,
}


def test_lever_that_stops_opening_its_door_is_a_rule_violation() -> None:
    # Door_B opens once, then never again ("works once" bug); Door_A always opens.
    rows = []
    for k in range(4):
        t = 10.0 * k
        rows += [
            (t, "b", "lever_pulled", "Door_A", None),
            (t + 0.3, "b", "door_opened", "Door_A", None),
        ]
        rows += [(t + 5.0, "b", "door_closed", "Door_A", None)]
        rows += [(t + 1.0, "c", "lever_pulled", "Door_B", None)]
        if k == 0:
            rows += [(t + 1.2, "c", "door_opened", "Door_B", None)]
            rows += [(t + 6.0, "c", "door_closed", "Door_B", None)]
    frames = pl.concat(
        [_frames([(-5.0, 1.0, 0.0)] * 400, "b"), _frames([(5.0, 1.0, 0.0)] * 400, "c")]
    )
    (f,) = check_rules(frames, _events(rows), parse_rules([LEVER_RULE]))
    assert f.kind == "rule_violation" and f.occurrences == 3
    assert "Door_B" in f.details and "a pulled lever opens its door" in f.details
    assert f.position[0] == pytest.approx(5.0)  # where the bot pulled the lever


def test_pulling_the_lever_of_an_open_door_is_fine() -> None:
    # The door is already open: no new door_opened, but it is open at the deadline.
    rows = [
        (1.0, "b", "lever_pulled", "Door_A", None),
        (1.2, "b", "door_opened", "Door_A", None),
        (2.0, "c", "lever_pulled", "Door_A", None),  # still open
        (3.0, "c", "lever_pulled", "Door_A", None),
    ]
    frames = pl.concat([_frames([(0.0, 1.0, 0.0)] * 50, "b"), _frames([(0.0, 1.0, 0.0)] * 50, "c")])
    assert check_rules(frames, _events(rows), parse_rules([LEVER_RULE])) == []


def test_door_that_does_not_spend_the_key_is_a_rule_violation() -> None:
    rows = []
    for k in range(3):  # Lock_A spends a key every time; Lock_B never does
        t = 20.0 * k
        rows += [
            (t, "b", "key_picked", "Key_1", 1.0),
            (t + 2.0, "b", "door_unlocked", "Lock_A", 0.0),
        ]
        rows += [(t + 5.0, "c", "key_picked", "Key_2", 1.0)]
        rows += [(t + 7.0, "c", "door_unlocked", "Lock_B", 1.0)]  # still 1 key
        rows += [(t + 9.0, "c", "door_unlocked", "Lock_B", 1.0)]
    frames = pl.concat(
        [_frames([(0.0, 1.0, 0.0)] * 700, "b"), _frames([(9.0, 1.0, 3.0)] * 700, "c")]
    )
    (f,) = check_rules(frames, _events(rows), parse_rules([KEY_RULE]))
    assert "Lock_B" in f.details and f.occurrences == 6
    assert f.position[0] == pytest.approx(9.0)


def test_a_single_violation_is_not_reported() -> None:
    # One odd event can be a race; a bug repeats.
    rows = [(1.0, "b", "lever_pulled", "Door_A", None)]
    assert (
        check_rules(_frames([(0.0, 1.0, 0.0)] * 50), _events(rows), parse_rules([LEVER_RULE])) == []
    )


def test_rules_are_validated() -> None:
    with pytest.raises(ValidationError):
        parse_rules([{**LEVER_RULE, "within_s": -1}])
    with pytest.raises(ValidationError):
        parse_rules([{"type": "run_shell", "name": "x"}])
    assert {r.name for r in default_rules()} >= {LEVER_RULE["name"], KEY_RULE["name"]}


GLASS = VisibleBox(name="GlassPane", min=(-3.0, 0.0, -0.1), max=(3.0, 3.0, 0.1))
FLOOR = VisibleBox(name="Floor", min=(-20.0, -1.0, -20.0), max=(20.0, 0.0, 20.0))
STEP = VisibleBox(name="Step", min=(-3.0, 0.0, 2.0), max=(3.0, 0.5, 3.0))


def _no_events() -> pl.DataFrame:
    return _events([])


def test_dash_through_a_thin_wall_is_a_wall_clip() -> None:
    # Two bots dash 5 m in 0.1 s from one side of a 0.2 m glass pane to the other.
    path = [(0.0, 1.0, -3.0 + 0.5 * k) for k in range(4)] + [(0.0, 1.0, 3.5), (0.0, 1.0, 4.0)]
    frames = pl.concat([_frames(path, "a"), _frames([(x + 1.0, y, z) for x, y, z in path], "b")])
    (f,) = find_wall_clips(frames, _no_events(), [GLASS, FLOOR, STEP])
    assert f.kind == "wall_clip" and f.occurrences == 2
    assert abs(f.position[2]) < 0.5 and "GlassPane" in f.details


def test_walking_next_to_walls_and_over_steps_is_not_a_clip() -> None:
    along = [(-4.0 + 0.5 * k, 1.0, 0.6) for k in range(16)]  # along the pane, 0.6 m away
    over_step = [
        (0.0, 1.0 + (0.5 if 2.0 <= 1.5 + 0.5 * k <= 3.0 else 0.0), 1.5 + 0.5 * k) for k in range(6)
    ]
    jump_over = [(4.0, 1.0, -1.0), (4.0, 3.6, -0.2), (4.0, 3.6, 0.6), (4.0, 1.0, 1.4)]
    frames = pl.concat([_frames(along, "a"), _frames(over_step, "b"), _frames(jump_over, "c")])
    low = VisibleBox(name="LowWall", min=(3.0, 0.0, -0.1), max=(5.0, 1.0, 0.1))
    assert find_wall_clips(frames, _no_events(), [GLASS, FLOOR, STEP, low]) == []


def test_respawn_and_moving_doors_are_not_clips() -> None:
    path = [(0.0, 1.0, -3.0), (0.0, 1.0, 4.0), (0.0, 1.0, 4.0)]  # teleported back to spawn
    respawn = _events([(0.1, "a", "respawn", None, None), (0.1, "b", "respawn", None, None)])
    frames = pl.concat([_frames(path, "a"), _frames(path, "b")])
    assert find_wall_clips(frames, respawn, [GLASS]) == []
    door = VisibleBox(name="Door_A", min=(-3.0, 0.0, -0.1), max=(3.0, 3.0, 0.1), dynamic=True)
    walk = [(0.0, 1.0, -1.0 + 0.5 * k) for k in range(5)]
    frames = pl.concat([_frames(walk, "a"), _frames(walk, "b")])
    assert find_wall_clips(frames, _no_events(), [door]) == []


def test_a_tilted_objects_box_is_not_its_shape() -> None:
    # In a stranger's game a ramp has rails 0.3 m high. It is tilted by 14 degrees, so a rail's
    # axis-aligned box is 2.8 m high, and bots stepping over the rail were 11 "clips".
    rail = VisibleBox(name="Rail", min=(13.9, 0.1, 1.4), max=(14.2, 2.9, 11.0), tilted=True)
    walk = [(12.6 + 0.6 * k, 1.8, 6.6) for k in range(5)]
    assert find_wall_clips(_frames(walk, "a"), _no_events(), [rail]) == []
    upright = rail.model_copy(update={"tilted": False})
    assert len(find_wall_clips(_frames(walk, "a"), _no_events(), [upright])) == 1


def test_cutting_the_corner_of_a_rotated_objects_box_is_not_a_clip() -> None:
    # A tilted ramp's axis-aligned box has empty corners. Bots on the arena walked across the
    # corner of the Ramp's box: in through one face, out through the side face.
    ramp = VisibleBox(name="Ramp", min=(10.5, -2.1, -3.86), max=(13.5, 2.07, 4.44))
    path = [(10.05, 1.0, -3.45), (10.45, 1.06, -3.71), (10.88, 1.11, -3.96), (11.31, 1.05, -4.22)]
    frames = pl.concat([_frames(path, "a"), _frames(path, "b")])
    assert find_wall_clips(frames, _no_events(), [ramp]) == []


def test_teleports_are_not_clips() -> None:
    # A logged teleport (episode reset), and an unlogged one in old runs: 20 m in one sample is
    # no movement ability (the NPC demo runs reset bots from the arena pit like this).
    path = [(0.0, 1.0, -10.0), (0.0, 1.0, 10.0), (0.0, 1.0, 10.0)]
    frames = pl.concat([_frames(path, "a"), _frames(path, "b")])
    teleport = _events([(0.1, "a", "teleport", None, None), (0.1, "b", "teleport", None, None)])
    for events in (teleport, _no_events()):
        assert find_wall_clips(frames, events, [GLASS]) == []


def test_clips_through_one_wall_are_one_finding() -> None:
    # The same pane crossed at both ends, 5 m apart: one wall to fix, one finding.
    left = [(-2.5, 1.0, -3.0), (-2.5, 1.0, 2.0)]
    right = [(2.5, 1.0, 3.0), (2.5, 1.0, -2.0)]
    frames = pl.concat([_frames(left, "a"), _frames(right, "b")])
    (f,) = find_wall_clips(frames, _no_events(), [GLASS])
    assert f.occurrences == 2 and sorted(f.bot_ids) == ["a", "b"]


def test_value_out_of_range_is_a_rule_violation() -> None:
    # Found missing on a foreign game: a spring healed above the maximum health of 100.
    rule = {
        "type": "value_range",
        "name": "health stays within 0..100",
        "events": ["healed", "burned"],
        "min": 0,
        "max": 100,
    }
    events = _events(
        [
            (1.0, "b", "healed", "Spring", 100),
            (2.0, "b", "healed", "Spring", 110),
            (3.0, "b", "healed", "Spring", 120),
            (4.0, "b", "burned", "Lava", 80),
            (5.0, "b", "other", "Spring", 999),
        ]
    )
    (f,) = check_rules(_frames([(0, 1, 0)] * 100), events, parse_rules([rule]))
    assert f.occurrences == 2
    assert "Spring: 2 of 3 times" in f.details
    with pytest.raises(ValidationError):
        parse_rules([{"type": "value_range", "name": "no limit", "events": ["healed"]}])


def test_counter_is_unknown_after_a_reset() -> None:
    # Dying empties the pockets without an event carrying the new count: the next pickup
    # says nothing about whether pickups work.
    rule = {**KEY_RULE, "name": "a pickup gives one", "on": "key_picked", "change": 1}
    rows = []
    for i in range(3):
        rows += [
            (3.0 * i + 1, "b", "key_picked", "Key", 1),
            (3.0 * i + 2, "b", "died", "Lava", 100),
        ]
    frames = _frames([(0, 1, 0)] * 120)
    assert check_rules(frames, _events(rows), parse_rules([rule]))  # misled without reset_on
    fixed = parse_rules([{**rule, "reset_on": ["died"]}])
    assert check_rules(frames, _events(rows), fixed) == []


def test_rule_checks_tell_what_was_never_tested() -> None:
    rules = parse_rules([KEY_RULE, LEVER_RULE])
    events = _events([(1.0, "b", "key_picked", "Key", 1), (2.0, "b", "door_unlocked", "Door_A", 0)])
    assert rule_checks(_frames([(0, 1, 0)] * 100), events, rules) == [
        {"rule": KEY_RULE["name"], "subject": "Door_A", "checked": 1, "broken": 0},
        {"rule": LEVER_RULE["name"], "subject": None, "checked": 0, "broken": 0},
    ]


PLANK = VisibleBox(type="visible_box", name="Plank", min=(0, -0.3, -2), max=(1.5, 0, 2))
FALL_Y = [1.0, 1.0, 0.8, 0.4, -0.2, -0.9]


def _fall(x: float, end: tuple[float, float, float] | None = None):
    path = [(-1.0, 1.0, 0.0)] + [(x, y, 0.0) for y in FALL_Y] + ([end] * 3 if end else [])
    frames = _frames(path)
    grounded = [i < 2 or i > len(FALL_Y) for i in range(len(path))]
    return frames.with_columns(pl.Series("grounded", grounded))


def test_falling_through_a_drawn_floor_is_found_above_the_kill_height() -> None:
    # A bridge plank without a collider over lava: the game puts the bot back at a checkpoint
    # long before it is "below the world".
    end = (7.0, 1.0, 0.0)
    teleport = _events([(0.65, "b", "teleport", None, None)])
    (f,) = find_fall_through(_fall(0.7, end), -14.0, visible_boxes=[PLANK], events=teleport)
    assert f.kind == "fall_through"
    assert abs(f.position[0] - 0.7) < 0.1
    # Next to the plank, through a ferry (moves), or put there by a teleport: not a hole.
    assert find_fall_through(_fall(3.0, end), -14.0, visible_boxes=[PLANK], events=teleport) == []
    ferry = PLANK.model_copy(update={"dynamic": True})
    assert find_fall_through(_fall(0.7, end), -14.0, visible_boxes=[ferry], events=teleport) == []
    moved = _events([(0.35, "b", "teleport", None, None)])
    assert find_fall_through(_fall(0.7, end), -14.0, visible_boxes=[PLANK], events=moved) == []


def test_a_bot_thrown_into_the_sky_that_tunnels_is_not_a_hole() -> None:
    # Seen in 4 of 163 stored runs: a broken jump pad throws a bot 30 m up, it lands at 28 m/s.
    path = [(0.7, y, 0.0) for y in (1.0, 9.0, 13.0, 7.0, 4.0, 1.1, -1.7, -4.6)]
    frames = _frames(path).with_columns(pl.Series("grounded", [True] + [False] * 7))
    assert find_fall_through(frames, -14.0, visible_boxes=[PLANK], events=_no_events()) == []


def test_one_fall_out_of_the_world_is_counted_once() -> None:
    frames = _fall(0.7, (0.7, -20.0, 0.0)).with_columns(grounded=pl.col("t") < 0.15)
    (f,) = find_fall_through(frames, -10.0, visible_boxes=[PLANK], events=_no_events())
    assert f.occurrences == 1


def test_walking_through_a_floating_pickup_is_not_a_wall_clip() -> None:
    # A 0.5 m glowing ember without a collider, crossed in one sample.
    ember = VisibleBox(
        type="visible_box", name="Ember", min=(-0.25, 0.2, -0.25), max=(0.25, 0.7, 0.25)
    )
    path = [(-0.9, 1.0, 0.0), (-0.3, 1.0, 0.0), (0.3, 1.0, 0.0), (0.9, 1.0, 0.0)]
    assert find_wall_clips(_frames(path), _no_events(), [ember]) == []


def test_a_teleport_reported_by_the_game_is_not_a_physics_anomaly() -> None:
    from playtest_ai.analysis.anomalies import motion_features

    path = [(0.5 * i, 1.0, 0.0) for i in range(20)] + [(50 + 0.5 * i, 1.0, 0.0) for i in range(20)]
    jump = _events([(1.95, "b", "teleport", None, None)])
    assert motion_features(_frames(path), _no_events())["implied_speed"].max() > 100
    assert motion_features(_frames(path), jump)["implied_speed"].max() < 6


VAULT_RULE = {
    "type": "needs",
    "name": "the vault is shut without its brazier",
    "event": "entered:vault",
    "needs": "brazier_lit",
    "undone_by": "brazier_out",
    "subject": "Brazier_NE",
}


def test_a_way_round_a_locked_place_is_found() -> None:
    ev = _events(
        [
            (1.0, "a", "brazier_lit", "Brazier_NW", None),  # the wrong one
            (2.0, "a", "entered:vault", "vault", None),  # bypass
            (5.0, "a", "brazier_lit", "Brazier_NE", None),
            (6.0, "b", "entered:vault", "vault", None),  # fine
            (50.0, "world", "brazier_out", "Brazier_NE", None),
            (51.0, "b", "entered:vault", "vault", None),  # the gate is still closing
            (60.0, "b", "entered:vault", "vault", None),  # bypass
        ]
    )
    frames = _frames([(0.0, 1.0, 0.0)] * 700, "a")
    rules = parse_rules([VAULT_RULE])
    (finding,) = check_rules(frames, ev, rules)
    assert finding.occurrences == 2
    assert rule_checks(frames, ev, rules)[0]["checked"] == 4
    # One bypass is enough: unlike a race between two bots, a way in is a way in.
    assert check_rules(frames, ev.filter(pl.col("t") < 55), rules)[0].occurrences == 1


def test_needs_can_ask_for_the_same_bot() -> None:
    rule = {
        "type": "needs",
        "name": "own key",
        "event": "entered:room",
        "needs": "key_picked",
        "same_bot": True,
    }
    ev = _events(
        [
            (1.0, "a", "key_picked", "Key", 1),
            (2.0, "a", "entered:room", "room", None),
            (3.0, "b", "entered:room", "room", None),
        ]
    )
    (finding,) = check_rules(_frames([(0.0, 1.0, 0.0)] * 50, "b"), ev, parse_rules([rule]))
    assert finding.bot_ids == ["b"]
