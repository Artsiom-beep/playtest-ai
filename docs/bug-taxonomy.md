# Bug taxonomy and planted bugs

| Planted kind | Arena position | How it is built | Expected finding | Detector |
|---|---|---|---|---|
| `stuck_corner` | (15, 0, 15) | two walls meeting at a sharp angle | `stuck` | `analysis/stuck.py` |
| `invisible_wall` | (0, 0, -12) | box collider with no renderer | `stuck` | `analysis/stuck.py` |
| `collider_hole` | (-15, 0, 5) | 3×3 m floor patch rendered without a collider | `fall_through` | `analysis/fall_through.py` |
| `physics_spike` | (8, 0, -6) | `BuggyJumpPad` with force 25 instead of 2.5 | `physics_anomaly` | `analysis/anomalies.py` |

A finding matches a planted bug when its kind is the expected one and its XZ position is within
`radius + 1.5 m` of the bug centre (`evaluation/planted_bugs.py`).

- **Recall** = planted bugs detected / planted bugs
- **Precision** = findings that match some planted bug / all findings

Findings that match no planted bug are not always false positives. Sometimes they are *real*
unplanted bugs, so review them before tuning them away.

## Planned
- `perf_drop`: FPS dips clustered by location (heavy geometry, particle spam).
- Visual bugs: missing textures, black frames. Classifier trained on screenshots with
  synthetically broken materials.
