# Playtest your own game

Tried on [Ember Keeper](../examples/EmberKeeper), a small separate Unity project written for this check (lava river, embers,
braziers, portals, a ferry, a vault). What it found, and what it did not, is at the end.

## 1. Add the package

In your project's `Packages/manifest.json` (Unity 6.3):

```json
"com.playtestai.core": "file:<path to this repository>/unity/Assets/PlaytestAI"
```

Your scenes need no changes: start points, the play area and the kill height come from the level's
colliders. Bots use their own body and movement, not your player controller, so check that your
level fits a 2 m tall character that walks at 5 m/s and jumps about 1.8 m.

## 2. Start the bridge and point the MCP server at your game's data

Open the project, enable **PlaytestAI > Bridge** (or start Unity with `-playtestBridge`). Runs are
written to `<your project>/PlaytestData`. Tell the MCP server to read them from there:

```json
{
  "mcpServers": {
    "playtest-ai": {
      "command": "uv",
      "args": ["run", "--directory", "<path to this repository>/python", "playtest-mcp"],
      "env": { "PLAYTEST_DATA_DIR": "<your project>/PlaytestData" }
    }
  }
}
```

Add `PlaytestData/` and `Assets/ML-Agents/` to your `.gitignore`: the second one is written by
ML-Agents during runs and contains local paths.

If the two folders differ, `run_playtest` is refused with a message that names the right one.
Then ask your agent for `run_playtest(scene="YourScene")`; `unity_status` lists the scenes.

## 3. Tell it what your game does on purpose

Two things look like bugs from the outside:

```csharp
PlaytestEvents.Teleported(player);              // after a portal, a checkpoint, a cutscene move
public class Gate : MonoBehaviour, IDynamicPart // scenery moved by a script (a gate, a lift)
```

Objects with a `Rigidbody` or an `Animator` are recognised as moving without the marker.

## 4. Report mechanics as events, let the agent write rules

```csharp
PlaytestEvents.Log(player, "ember_taken", name, player.embers); // what, which object, new count
```

One line per mechanic. The agent reads your scripts and passes rules to `check_rules`:

| Rule | Says | Example |
|---|---|---|
| `expect_after` | after A, B must follow | a fed brazier burns |
| `counter_change` | a count changes by exactly N (`reset_on`: events that empty it) | an ember gives one |
| `value_range` | a value stays within limits | health never above 100 |

Look at `checks` in the answer: it says how often each rule was tested per object. An object that is
missing there was never used by a bot, so nothing is proven about it. Bots do not know your goals
and use mechanics by accident: give them time (240 s of game time worked better than 120 s).

## 5. Screenshots: calibrate first

The bundled visual model has seen two art styles. On Ember Keeper it found the magenta rock every
time and added about 24 false findings per run. Six runs with random visual bugs planted in your
own scene fix most of that:

```powershell
$env:PLAYTEST_DATA_DIR = "<your project>/PlaytestData"
uv run playtest-ai benchmark cal --scene YourScene --seeds 6 --first-seed 101 --screenshots --visual-bugs random
uv run playtest-ai visual-train cal
```

The new model is saved to `PlaytestData/models` and used for this game only. In calibration runs
the game's own objects without a material are hidden, or the model would learn that they are fine.

## What to expect

Ember Keeper, ten runs of 240 s (details and caveats in the [README](../README.md#a-separate-game)):

| Bug | How | Found in |
|---|---|---|
| Ember that gives 2 instead of 1 | rule `counter_change` | 10 of 10 |
| Spring that heals above 100 | rule `value_range` | 10 of 10 |
| Leftover invisible collider | `invisible_collision` | 10 of 10 |
| Well too deep to jump out of | `stuck` | 10 of 10 |
| Rock without a material | `missing_material` | 10 of 10 |
| Bridge plank without a collider, over lava | `fall_through` | 9 of 10 |
| Vault gate that shuts the player in | `stuck` | 8 of 10 |
| Brazier that needs 2 embers instead of 1 | rule `expect_after` | 4 of 10 |

Integration took two lines (section 3) and seven `PlaytestEvents.Log` calls. Not covered: whether the
game can be won, UI, sound, multiplayer, or controls, since bots do not use your player controller.
