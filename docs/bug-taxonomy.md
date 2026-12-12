# Bug taxonomy and planted bugs

| Planted kind | Arena position | How it is built | Expected finding | Detector |
|---|---|---|---|---|
| `stuck_trap` | (15, 0, 15) | 3×3 m pit, 3 m deep; jump height is ~1.8 m | `stuck` | `find_trapped` |
| `invisible_wall` | (0, 0, -12) | box collider with no renderer | `invisible_collision` | `find_invisible_collisions` |
| `collider_hole` | (-15, 0, 5) | 3×3 m floor patch rendered without a collider | `fall_through` | `find_fall_through` |
| `physics_spike` | (8, 0, -6) | `BuggyJumpPad` with force 25 instead of 2.5 | `physics_anomaly` | `find_physics_anomalies` |
| `perf_hotspot` | (-8, 0, -12) | `LaggyZone`: busy-waits 6 ms per frame for every bot within 2.5 m (like an unoptimised per-character effect) | `perf_drop` | `find_perf_hotspots` |

## Detectors

| Finding | Rule |
|---|---|
| `stuck` | bot stays within 2.5 m (XZ) for ≥ 6 s while its mean input is ≥ 0.5 |
| `invisible_collision` | grounded bot pushing (input ≥ 0.5) but either moving < 0.25 m over 0.8 s, or making < 0.5 m/s progress *in the input direction* for ≥ 0.3 s (frictionless capsules slide along obstacles); **not** next to any `visible_box` overlapping the bot's body height and **not** next to another bot; ≥ 2 occurrences at the same spot |
| `fall_through` | bot drops below `kill_y`; reported at the last ground contact |
| `physics_anomaly` | IsolationForest outliers in speed / implied speed / acceleration / vertical speed, clustered; must affect ≥ 2 different bots (reproducible) |
| `perf_drop` | frame time (ms) per sample = sum of per-cell costs × bots in the cell (2 m grid), fitted with non-negative Lasso; adjacent cells with weight > 1 ms are grouped, and a group is reported if its total cost is ≥ 4 ms **and** ≥ 30% of the median frame time. The first 2 s (Play Mode start) are skipped and frame times are clipped at the 99.5th percentile |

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

## Planned
- Visual bugs: missing textures, black frames. Classifier trained on screenshots with
  synthetically broken materials.
