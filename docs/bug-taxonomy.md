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

## Detectors

| Finding | Rule |
|---|---|
| `stuck` | bot stays within 2.5 m (XZ) for ≥ 6 s while its mean input is ≥ 0.5 |
| `invisible_collision` | grounded bot pushing (input ≥ 0.5) but either moving < 0.25 m over 0.8 s, or making < 0.5 m/s progress *in the input direction* for ≥ 0.3 s (frictionless capsules slide along obstacles); **not** next to any `visible_box` overlapping the bot's body height and **not** next to another bot; ≥ 2 occurrences at the same spot |
| `fall_through` | bot drops below `kill_y`; reported where it went through the floor (first sample of the fall with the capsule centre 1 m under the floor top). The first version used the last ground contact, which for the jumping RL explorer was up to 10 m before the hole. Falls that start outside the playable area are `out_of_bounds` instead |
| `out_of_bounds` | bot centre gets more than 0.5 m past the inner face of the outer walls (|x| or |z| > 20.5); reported at the last point inside |
| `physics_anomaly` | IsolationForest outliers in speed / implied speed / acceleration / vertical speed, clustered; must affect ≥ 2 different bots (reproducible) **and** reach an anomaly score ≥ 0.79. `contamination` alone always flags the top 0.2% of frames, even in a run without bugs; over 25 benchmark runs real anomalies scored ≥ 0.81 and false ones ≤ 0.77. Frames below `kill_y` are ignored (the bot already fell out) |
| `perf_drop` | frame time (ms) per sample = sum of per-cell costs × bots in the cell (2 m grid), fitted with non-negative Lasso; adjacent cells with weight > 1 ms are grouped, and a group is reported if its total cost is ≥ 4 ms **and** ≥ 30% of the median frame time. The first 2 s (Play Mode start) are skipped and frame times are clipped at the 99.5th percentile |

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
