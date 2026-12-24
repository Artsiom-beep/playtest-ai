# Telemetry schema (v2)

File: `data/runs/<run_id>/telemetry.jsonl`, UTF-8, one JSON object per line.
Source of truth: `python/src/playtest_ai/telemetry/schema.py`. Writer in Unity: `TelemetryJson.cs`.
When a run ends, Unity also writes `run_complete.json` (`run_id`, `frames`, `duration_s`);
`wait_for_run` waits for that file. A run that broke while starting writes `run_id` and `error`
instead.

| `type` | When | Fields |
|---|---|---|
| `meta` | first line, once | `schema_version`, `run_id`, `scene`, `build`, `source` (`unity`/`synthetic`), `started_at` (ISO UTC), `tick_hz`, `bot_count`, `kill_y`, `play_area` [min x, min z, max x, max z] (optional), `bots_collide` (written only when `false`: bots pass through each other) |
| `planted_bug` | after meta, 0..n | `bug_id`, `kind` (`stuck_trap`, `collider_hole`, `invisible_wall`, `physics_spike`, `perf_hotspot`; visual: `missing_material`, `render_hole`, `stretched_texture`; mechanics: `broken_trigger`, `item_not_consumed`, `wall_clip`), `center` [x,y,z], `radius` |
| `visible_box` | after meta, 0..n | `name`, `min` [x,y,z], `max` [x,y,z]: world AABB of every enabled Renderer except bots; `dynamic: true` (optional) for parts that move or come and go, such as doors and pickups (`IDynamicPart`, or anything with a Rigidbody or Animator): their box is where they were at the start; `tilted: true` (optional) for objects that do not fill their box: leaning by more than 5°, or covering less than 85% of it seen from any side (a rock, a round floor, a door frame) |
| `walkable` | after `visible_box`, 0..1 | `points` [[x,y,z], …]: where a bot could stand (capsule centres, 2 m grid) on the floor this run was about: the connected part of the level, or only the surroundings of `around`. Not written for a level with its own spawn points (test arena) |
| `frame` | every tick, per bot | `t` (game seconds since start), `bot_id`, `pos` [x,y,z] (capsule centre), `vel` [x,y,z], `grounded`, `input` [move_x, move_z, jump], `fps` (real, unscaled) |
| `event` | on occurrence | `t`, `bot_id`, `name` (`jump`, `launched`, `fell_out_of_world`, `gave_up`, `respawn`, `teleport`, `control_lost` / `control_back` (dead, stunned, cutscene: detectors skip the frames between), `dash`, …), `data` (optional): game events from `PlaytestEvents.Log` carry `subject` (which object, e.g. `Door_B`) and `value` (a number after the event, e.g. the key count); `bot_id` is `world` for events no character caused |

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
{"type":"event","t":12.5,"bot_id":"bot_03","name":"door_unlocked","data":{"subject":"LockedDoor_B","value":1}}
```

Notes:
- `input` is the controller's *intent*. "Stuck" means intent without movement.
- `planted_bug` records are for evaluation only; detectors never read them.
- `visible_box` is what a player could see. Detectors use it to tell expected blocks
  (walls) from invisible collisions.
- Bots respawn 20 m below `kill_y`, so a fall is always visible in the samples.
- `play_area` and `kill_y` come from the scene's `PlayArea` component (test arena: ±20 m, −10),
  or, in a scene without one, from its colliders: their XZ bounds, and 10 m under the lowest
  one. Out-of-bounds, fall-through and coverage use them. Runs without `play_area` were all
  recorded on the test arena and get its values.
- Game events (mechanics) are what the game's own code reports: `PlaytestEvents.Log(actor,
  "door_opened", "Door_A")`, one line added where the mechanic happens. The mechanics lab
  reports `lever_pulled`, `door_opened`, `door_closed`, `door_locked`, `door_unlocked`,
  `key_picked`; rules over them are in `analysis/mechanics.py`.
- Numbers use `.` as the decimal separator regardless of OS locale.

## Screenshots (optional): `shots.jsonl` + `shots/*.png`

Written when a run is started with `screenshots: true` (Unity: `ShotCapture.cs`). Every second
of run time, each of up to 8 bots renders a 128 × 128 first-person PNG (eye height, facing where
it moves, 15° down, 70° FOV). One line per shot, `"type":"shot"`:

| Field | Meaning |
|---|---|
| `t`, `bot_id` | as in `frame` |
| `file` | PNG path relative to the run folder |
| `cam_pos`, `yaw`, `pitch`, `fov` | camera pose (degrees) |
| `grid` | the image is split into `grid` × `grid` cells (8 → 16 × 16 px), row-major, row 0 at the top |
| `hits` | per cell: world point where the ray through the cell centre hits geometry, `null` = sky (what a depth buffer gives a game) |
| `near` | per cell: nearest hit over 4 × 4 rays in the cell (min-pooled depth), `null` = all sky. A small crate in front of a wall is here even when the centre ray passes it; findings are placed at these points |
| `labels` | per cell: planted visual bug covering ≥ 1/4 of the cell's 16 rays, `""` = none. Ground truth: training and evaluation only |

```json
{"type":"shot","t":2.5,"bot_id":"bot_01","file":"shots/bot_01_000003.png","cam_pos":[1,1.6,-2.5],"yaw":90,"pitch":15,"fov":70,"grid":2,"hits":[null,null,[3.5,0,-2],[4,0,-1.25]],"near":[null,[2,1,-3],[3.5,0,-2],[3.75,0,-1.5]],"labels":["","","render_hole",""]}
```

## Changelog
- **v2, additive**: events `control_lost`, `control_back`; `visible_box.tilted` also for objects that are not box-shaped.
- **v2, additive**: `walkable`; world event `empty_reference` (subject = a field of a game script that points at nothing, e.g. `Barrier.wall on 'Shrine' (1 of 1)`); `error` in `run_complete.json`.
- **v2, additive**: `visible_box.tilted`; world event `setup_problem` (subject = what the run could not do as asked, or a part of the level without bots).
- **v2, additive**: `event.data` `subject`/`value` for game events; `visible_box.dynamic`; mechanics planted kinds.
- **v2, additive**: visual planted bug kinds; `shots.jsonl`; `meta.play_area` (old runs stay valid).
- **v2**: `visible_box` records; planted kind `stuck_corner` → `stuck_trap`; `run_complete.json`.
- **v1**: initial.
