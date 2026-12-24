# A recorded session

What an AI agent gets from the MCP server. The run is the one in the mechanics GIF of the
[README](../README.md) (16 random bots, 90 s, seed 21). The tool results below were recorded over
MCP stdio and only shortened; the text between them explains the steps and is not a chat log.

## 1. Play the level

```text
run_playtest(run_id="demo_mechanics", scene="MechanicsLab", bots=16, duration_s=90, seed=21)
wait_for_run(run_id="demo_mechanics")
```

Unity enters Play Mode, the bots play, and telemetry lands in `data/runs/demo_mechanics/`.
(For the GIF this step was started with `playtest-ai playtest`, which calls the same code.)

## 2. What is broken?

`find_bugs(run_id="demo_mechanics")` returns 4 findings:

| Kind | Where (x, z) | Times | Bots | Details |
|---|---|---|---|---|
| `stuck` | (6.64, -3.34) | 5 | 3 | Bot could not leave a small area while trying to move. |
| `wall_clip` | (-0.08, -4.4) | 5 | 5 | passed through 'GlassPane' |
| `rule_violation` | (4.33, -4.87) | 21 | 13 | rule 'a pulled lever opens its door' broken for Door_B: 21 of 22 times |
| `rule_violation` | (5.46, 3.64) | 4 | 3 | rule 'unlocking a door spends a key' broken for LockedDoor_B: 4 of 4 times |

It reads like a bug report: `Door_B` ignores its lever after the first pull, `LockedDoor_B` opens
without taking the key, and a dash goes through the glass. The `stuck` spot is next to `Door_B`:
bots push against the door that no longer opens.

This level has planted bugs, so the result is also scored: 3 of 3 found,
4 of 4 findings correct. This is one good run; averages over
several runs are in [results.md](results.md) and are lower (70% precision on this level).

## 3. Check something of your own

An agent that has read `LockedDoor.cs` can state what the script promises and test it on the same
run, without playing again:

```json
{
  "run_id": "demo_mechanics",
  "rules": [
    {
      "type": "expect_after",
      "name": "an unlocked door opens",
      "when": "door_unlocked",
      "expect": "door_opened",
      "cancelled_by": "door_closed",
      "within_s": 1
    }
  ]
}
```

`check_rules` answers:

```json
{
  "event_counts": {
    "dash": 425,
    "door_closed": 22,
    "door_locked": 40,
    "door_opened": 23,
    "door_unlocked": 14,
    "jump": 187,
    "key_picked": 17,
    "lever_pulled": 41
  },
  "findings": []
}
```

No findings after 14 unlocks, so the doors do open. `LockedDoor_B` has a problem with
the key only. The event counts show which events the game reports, and so what rules can be about.

## 4. Share it

`make_report(run_id="demo_mechanics")` writes `heatmap.png` and a self-contained `report.html` to
the run's folder:

![Heatmap of the run with the findings](img/heatmap_mechanics.png)
