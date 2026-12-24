# Bug taxonomy and planted bugs

| Planted kind | Arena position | How it is built | Expected finding | Detector |
|---|---|---|---|---|
| `stuck_trap` | (15, 0, 15) | 3×3 m pit, 3 m deep; jump height is ~1.8 m | `stuck` | `find_trapped` |
| `invisible_wall` | (0, 0, -12) | box collider with no renderer | `invisible_collision` | `find_invisible_collisions` |
| `collider_hole` | (-15, 0, 5) | 3×3 m floor patch rendered without a collider | `fall_through` | `find_fall_through` |
| `physics_spike` | (8, 0, -6) | `BuggyJumpPad` with force 25 instead of 2.5 | `physics_anomaly` | `find_physics_anomalies` |
| `perf_hotspot` | (-8, 0, -12) | `LaggyZone`: busy-waits 6 ms per frame for every bot within 2.5 m (like an unoptimised per-character effect) | `perf_drop` | `find_perf_hotspots` |
| `missing_material` | (-14, 0, -6) | 1.5 m crate drawn with Unity's error shader (magenta) | `missing_material` | `find_visual_bugs` |
| `render_hole` | (-5, 0, -5) | 3×3 m of a floor tile not drawn, collider kept: you see through a floor you walk on | `render_hole` | `find_visual_bugs` |
| `stretched_texture` | (6, 0, 6) | 3×3 m floor patch with texture mapping squashed 8× along x (`WorldGrid._Stretch`) | `stretched_texture` | `find_visual_bugs` |

Visual bugs need screenshots (`screenshots: true`) and are only scored when the run has them.
Training runs (`visual_bugs: "random"`) remove these three and plant 3 random ones of each kind
on random floor tiles (`VisualBugFactory.SpawnRandom`), so the fixed three stay a held-out test.

## Injected bugs (any scene, mutation testing)

A scene that is not ours has no planted bugs, so there is nothing to score against. With
`inject_bugs: n` the session plants n random bugs of each gameplay kind at runtime
(`BugInjector`), the same idea as mutation testing: break the level on purpose and check that
the detectors notice. Positions come from the scene's own geometry (`LevelGeometry.FloorPieces`:
axis-aligned box floors at least 4 m wide whose top is walkable), at least 6 m from each other
and from the scene's spawn points, on floor with nothing standing on it (spawn spots found by
`SpawnFinder` keep away from bugs). Ids end in `_r<k>`.

| Kind | How it is injected |
|---|---|
| `collider_hole` | a 2.5–3 m rectangle of a floor piece keeps its renderer, loses its collider (the piece's collider is split into collider-only boxes around the hole) |
| `invisible_wall` | 4 × 3 × 0.5 m box collider with no renderer, rotated 0° or 90° |
| `physics_spike` | `BuggyJumpPad` (yellow disc, force 25) |
| `perf_hotspot` | `LaggyZone` (6 ms busy-wait per bot within 2.5 m) |

Not injected: `stuck_trap` (a pit has to be cut into the level's mesh; a box floor can be split,
an arbitrary mesh cannot). Floors made of one big mesh collider are skipped: there is no box to
split. `visual_bugs: "random"` plants the three visual kinds the same way in any scene.

## Mechanics bugs (MechanicsLab)

Walking telemetry cannot tell that a door did not open or a key was not spent. The game reports
what its mechanics do (`PlaytestEvents.Log`, see [telemetry-schema.md](telemetry-schema.md)),
bots press the same buttons as a player (interact, dash; enabled by the scene's
`PlaytestActions`), and rules say what must follow what. `MechanicsLabBuilder` builds three
rooms in a row; each inner wall has an archway, a lever door (a lever on each side) and a locked
door; one key per room; glass panes and thin walls. Each planted bug has a twin without it, so a
finding at the twin is a false positive.

| Planted kind | Lab position | How it is built (a typical real bug) | Expected finding | Detector |
|---|---|---|---|---|
| `broken_trigger` | (6, 0, -4) `Door_B` | `Door.resetsAfterClose = false`: the door never clears its "open" flag, so it opens once; every later pull only extends a timer. Twin: `Door_A` | `rule_violation` (also `stuck`: bots pushing against the shut door) | `check_rules` |
| `item_not_consumed` | (6, 0, 4) `LockedDoor_B` | `LockedDoor.consumesKey = false`: opens and keeps the key. Twin: `LockedDoor_A` | `rule_violation` | `check_rules` |
| `wall_clip` | boxes narrower than 0.9 m both ways (floating pickups) are not walls; (0, 0, -4.5) `GlassPane` | the pane is on layer TransparentFX, which `BotMotor.dashBlockers` (Default only) misses: walking is blocked, a dash goes through. Twins: `Partition_A`/`_B` | `wall_clip` | `find_wall_clips` |

Default rules (`analysis/mechanics.py`; agents pass their own to the MCP tool `check_rules`):

| Rule | Type | Meaning |
|---|---|---|
| a pulled lever opens its door | `expect_after` | `lever_pulled` (subject = door) → `door_opened` of that door within 2 s, unless the door is already open (`cancelled_by: door_closed` tracks its state) |
| unlocking a door spends a key | `counter_change` | `key_picked` / `door_unlocked` carry the actor's key count; on `door_unlocked` it must drop by 1 |

Agents can also use `value_range` (a value stays within `min`..`max`) and `reset_on` for `counter_change`
(events that change the count without reporting it, such as dying). `needs` finds bypasses: an event
(`entered:vault`) may only happen while or after another one (`brazier_lit`, until `undone_by`); one
violation is enough for a finding. `checks` in the answer of
`check_rules` says how often each rule was tested per object.

## Detectors

Movement detectors skip the time between `control_lost` and `control_back` (dead, stunned, cutscene).
Boxes marked `tilted` (the object does not fill its box: leaning, round, a rock, a door frame) are no
evidence for `fall_through` through drawn floor or for `wall_clip`.

| Finding | Rule |
|---|---|
| `stuck` | bot stays within 2.5 m (XZ) while its mean input is ≥ 0.5: one bot for ≥ 12 s, or two bots at the same place for ≥ 9 s each (6 s until Phase 14: 162 false findings in 55 stored runs, now 25, with all 25 planted traps still found) |
| `invisible_collision` | grounded bot pushing (input ≥ 0.5) but either moving < 0.25 m over 0.8 s, or making < 0.5 m/s progress *in the input direction* for ≥ 0.3 s (frictionless capsules slide along obstacles); **not** next to any `visible_box` overlapping the bot's body height and **not** next to another bot; ≥ 2 occurrences at the same spot |
| `fall_through` | two signs. (1) A floor with something under it: from the last ground contact the bot goes straight through a fixed drawn box at that height, top to bottom, with its centre inside the footprint (a bridge plank over lava that returns the player to a checkpoint). Not counted for bots thrown > 8 m up: they land fast enough to tunnel through solid floors. (2) Bot drops below `kill_y`; reported where it went through the floor (first sample of the fall with the capsule centre 1 m under the floor top). The first version used the last ground contact, which for the jumping RL explorer was up to 10 m before the hole. Falls that start outside the playable area are `out_of_bounds` instead. Not counted: falls of a bot that rose > 8 m above the floor since it last touched the ground (thrown by a broken jump pad: that is the pad's symptom), and falls where nothing is drawn above (a hole is drawn floor without a collider; an empty corner of an L-shaped level's bounding box is not a hole) |
| `out_of_bounds` | bot centre gets more than 0.5 m outside `meta.play_area` (arena: the inner faces of the outer walls, |x| or |z| > 20.5) while above the floor; reported at the last point inside |
| `physics_anomaly` | IsolationForest outliers in speed / implied speed / acceleration / vertical speed, clustered; must affect ≥ 2 different bots (reproducible) **and** reach an anomaly score ≥ 0.79. `contamination` alone always flags the top 0.2% of frames, even in a run without bugs; over 25 benchmark runs real anomalies scored ≥ 0.81 and false ones ≤ 0.77. The score only says "rare in this run", and in a healthy game the rarest thing is its highest jump, so since Phase 15 a frame there must also gain speed ≥ 3.5 times faster than the 99th percentile of the changes in the same run (158 stored runs: all 73 real findings kept, no false one left; 47 of the old ones came from a stranger's game). Gain, not lose: a bot thrown by a broken pad lands just as hard elsewhere. Frames below `kill_y` are ignored (the bot already fell out) |
| `perf_drop` | frame time (ms) per sample = sum of per-cell costs × bots in the cell (2 m grid), fitted with non-negative Lasso; adjacent cells with weight > 1 ms are grouped, and a group is reported if its total cost is ≥ 4 ms **and** ≥ 30% of the median frame time. The first 2 s (Play Mode start) are skipped and frame times are clipped at the 99.5th percentile |

| `rule_violation` | a mechanics rule broken; grouped by (rule, subject), reported when it happened ≥ 2 times; placed at the actor's position at the first violation. Deadlines that fall after the end of the run are not violations |
| `wall_clip` | boxes narrower than 0.9 m both ways (floating pickups) are not walls; the straight segment between two consecutive samples of a bot (≤ 0.25 s apart, not a respawn) passes through a visible box that is neither `dynamic` nor `tilted` (a leaning rail 0.3 m high has a box 2.8 m high) from one face to the opposite one, with both ends outside it, and the box overlaps the body at that point (more than 0.6 m above the feet: not a step or a low wall jumped over). In through one face and out through a side face is not counted: tilted objects (the arena ramp) have empty corners in their axis-aligned box. Steps after a `respawn`/`teleport` event, or longer than 10 m (an unlogged teleport), are skipped. One finding per box; one crossing is enough (none in 155 stored runs of other levels) |

| visual kinds | per screenshot cell (8×8 grid of 16 px): colour, gradients, structure tensor of the cell and of its 3×3 neighbourhood, geometry from the camera rays (distance, hit height, nearest point, depth gap, min/max height around). Gradient-boosted trees classify each cell; buggy cells' nearest points are clustered, a spot must be seen in `min_shots` screenshots, one finding per spot. `threshold`/`min_shots` are chosen by leave-one-run-out on the training runs |

Hits are clustered by XZ position with DBSCAN (many bots, one bug).

## Scoring

A finding matches a planted bug when its kind is the expected one and its XZ position is within
`radius + 1.5 m` of the bug centre (`evaluation/planted_bugs.py`).

- **Recall** = planted bugs detected (by the expected kind) / planted bugs
- **Precision** = findings that point at some planted bug / all findings. Besides the expected
  kind, a few *secondary symptoms* count (`SECONDARY_KINDS`): bots repeatedly blocked by the
  invisible wall, or hanging on the edge of the collider hole, are also reported as `stuck`
  there. Those findings lead a developer to the real bug, so they are not false positives.

Findings that match no planted bug are not always false positives. Sometimes they are *real*
unplanted bugs, so review them before tuning them away.

## Real (unplanted) bugs found so far

| Bug | Found by | Evidence | Fix | Guard |
|---|---|---|---|---|
| Floating `High_Platform` and raised ramp end: bots wedge underneath | random bots, `stuck` FPs in the Phase 1 benchmark | `regress p1_nofriction p2_random`: 2 persistent `stuck` groups fixed | platforms solid to the floor | `ArenaBuilderTests.Platforms_HaveNoGapUnderneath` |
| **Out of bounds by stacking:** bots stand on each other's heads in the NE corner, jump onto the 3 m outer wall and leave the level | the trained RL explorer (`explorer_v3`); random bots never did it in 10 runs | `out_of_bounds` at (20.2, 19.8) in 5/5 runs, 143 exits; telemetry shows three `jump` events in 40 ms at 2.8–3.3 m height | `BotMotor.CheckGrounded` ignores other characters | PlayMode `BotMotorTests.AnotherBotIsNotGround` |

The second one is the classic "boosting" exploit. A real game with a player and a companion NPC
would have it too, so taller outer walls or a boundary collider would be the level-side fix.

## Why no z-fighting bug
The first visual bug list had z-fighting (two coplanar surfaces flickering). Unity 6 renders with
a reversed-Z depth buffer, and a coplanar quad simply lost to the floor in every frame: there was
nothing to see. Faking the flicker in a shader would have made the classifier learn the fake, so
it was replaced by `stretched_texture`.
