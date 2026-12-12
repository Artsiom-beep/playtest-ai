# Telemetry schema (v2)

File: `data/runs/<run_id>/telemetry.jsonl`, UTF-8, one JSON object per line.
Source of truth: `python/src/playtest_ai/telemetry/schema.py`. Writer in Unity: `TelemetryJson.cs`.
When a run ends, Unity also writes `run_complete.json` (`run_id`, `frames`, `duration_s`);
`wait_for_run` waits for that file.

| `type` | When | Fields |
|---|---|---|
| `meta` | first line, once | `schema_version`, `run_id`, `scene`, `build`, `source` (`unity`/`synthetic`), `started_at` (ISO UTC), `tick_hz`, `bot_count`, `kill_y` |
| `planted_bug` | after meta, 0..n | `bug_id`, `kind` (`stuck_trap`, `collider_hole`, `invisible_wall`, `physics_spike`), `center` [x,y,z], `radius` |
| `visible_box` | after meta, 0..n | `name`, `min` [x,y,z], `max` [x,y,z]: world AABB of every enabled Renderer except bots |
| `frame` | every tick, per bot | `t` (game seconds since start), `bot_id`, `pos` [x,y,z] (capsule centre), `vel` [x,y,z], `grounded`, `input` [move_x, move_z, jump], `fps` (real, unscaled) |
| `event` | on occurrence | `t`, `bot_id`, `name` (`jump`, `launched`, `fell_out_of_world`, `gave_up`, `respawn`, …) |

Bot ids: `bot_XX` for `random` / `explorer` runs. `npc` / `npc_teacher` runs spawn pairs
`leader_XX` (random walker playing the "player") and `npc_XX` (its companion); `meta.bot_count`
counts both.

Example:

```json
{"type":"meta","schema_version":2,"run_id":"demo","scene":"TestArena","build":"0.1","source":"unity","started_at":"2026-12-12T10:00:00Z","tick_hz":10,"bot_count":4,"kill_y":-10}
{"type":"planted_bug","bug_id":"collider_hole_1","kind":"collider_hole","center":[-15,0,5],"radius":2}
{"type":"visible_box","name":"Wall_N","min":[-21,0,20],"max":[21,3,21]}
{"type":"frame","t":1.5,"bot_id":"bot_00","pos":[1.25,1,-3.5],"vel":[0,0,4],"grounded":true,"input":[0,1,0],"fps":59.9}
{"type":"event","t":7.2,"bot_id":"bot_02","name":"respawn"}
```

Notes:
- `input` is the controller's *intent*. "Stuck" means intent without movement.
- `planted_bug` records are for evaluation only; detectors never read them.
- `visible_box` is what a player could see. Detectors use it to tell expected blocks
  (walls) from invisible collisions.
- Bots respawn at y < -30, below `kill_y` (-10), so a fall is always visible in the samples.
- Numbers use `.` as the decimal separator regardless of OS locale.

## Changelog
- **v2**: `visible_box` records; planted kind `stuck_corner` → `stuck_trap`; `run_complete.json`.
- **v1**: initial.
