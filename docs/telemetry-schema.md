# Telemetry schema (v1)

File: `data/runs/<run_id>/telemetry.jsonl`, UTF-8, one JSON object per line.
Source of truth: `python/src/playtest_ai/telemetry/schema.py`. Writer in Unity: `TelemetryJson.cs`.

| `type` | When | Fields |
|---|---|---|
| `meta` | first line, once | `schema_version`, `run_id`, `scene`, `build`, `source` (`unity`/`synthetic`), `started_at` (ISO UTC), `tick_hz`, `bot_count`, `kill_y` |
| `planted_bug` | after meta, 0..n | `bug_id`, `kind` (`stuck_corner`, `collider_hole`, `invisible_wall`, `physics_spike`), `center` [x,y,z], `radius` |
| `frame` | every tick, per bot | `t` (s since start), `bot_id`, `pos` [x,y,z], `vel` [x,y,z], `grounded`, `input` [move_x, move_z, jump], `fps` |
| `event` | on occurrence | `t`, `bot_id`, `name` (`jump`, `launched`, `fell_out_of_world`, `respawn`, …) |

Example:

```json
{"type":"meta","schema_version":1,"run_id":"demo","scene":"TestArena","build":"0.1","source":"unity","started_at":"2026-12-12T10:00:00Z","tick_hz":10,"bot_count":4,"kill_y":-10}
{"type":"planted_bug","bug_id":"collider_hole_1","kind":"collider_hole","center":[-15,0,5],"radius":2}
{"type":"frame","t":1.5,"bot_id":"bot_00","pos":[1.25,0,-3.5],"vel":[0,0,4],"grounded":true,"input":[0,1,0],"fps":59.9}
{"type":"event","t":7.2,"bot_id":"bot_02","name":"respawn"}
```

Notes:
- `input` is the controller's *intent*. "Stuck" means intent without movement.
- Bots respawn at y < -30, below `kill_y` (-10), so a fall is always visible in the samples.
- Numbers use `.` as the decimal separator regardless of OS locale.
