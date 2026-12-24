# Playtest your own game

Tried on [Ember Keeper](../examples/EmberKeeper), a small separate Unity project written for this check (lava river, embers,
braziers, portals, a ferry, a vault). What it found, and what it did not, is at the end.

## 1. Add the package

In your project's `Packages/manifest.json` (Unity 6.3):

```json
"com.playtestai.core": "file:<path to this repository>/unity/Assets/PlaytestAI"
```

Your scenes need no changes: start points, the play area and the kill height come from the level's
colliders. Bots start on the part of the level where your player stands (found by your `PlayerBody`,
the tag `Player`, or the only `CharacterController`), not on the backdrop around it, and only on
floors that the player's layer collides with. By default bots use their own body: a 2 m tall capsule that walks at 5 m/s and jumps
about 1.8 m, with the `Player` tag and your player's layer, so triggers that look for those react.

### Let bots play your own character (recommended)

Then your controller, its size and speed, and every script that needs a component of the player are
tested too. Add one small class to the player object; an agent can write it from your scripts:

```csharp
public class HeroBody : PlaytestAI.Movement.PlayerBody
{
    Hero _hero;
    void Awake() => _hero = GetComponent<Hero>();
    protected override void OnBecomeBot() => _hero.readKeyboard = false;   // once per bot copy
    protected override void Drive(Vector3 direction, bool jump)            // every physics step
    {
        _hero.move = direction;   // world space, length 0..1
        if (jump) _hero.Jump();
    }
    public override bool Interact() { _hero.Use(); return true; }          // optional
}
```

A playtest copies the player once per bot and switches off the copies' cameras. In normal play the
component does nothing. `Rigidbody` and `CharacterController` players both work.
`run_playtest(game_player=false)` goes back to PlaytestAI's capsule.

Games are usually written for one player, and an adapter has to bridge that:

- **Scene events that point at the player object** (a pickup calls `Player.Heal()`) reach the scene's
  own player, who is switched off, not a bot. Pass them on to the nearest bot.
- **Singletons** (`PlayerInput.Instance`, a shared screen fade) are shared by all bots. Two bots dying
  at once can block each other in a way one player never could. Make such effects instant, and do not
  write rules about what they delay.
- **Children that switch themselves off in `Awake`** are copied in that state, and their `Awake` runs
  late, at the first use. An error about them in `game_errors` may come from the copy.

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

Add `PlaytestData/*`, `!PlaytestData/knowledge/` and `Assets/ML-Agents/` to your `.gitignore`: the last one is written by
ML-Agents during runs and contains local paths.

If the two folders differ, `run_playtest` is refused with a message that names the right one.
Then ask your agent for `run_playtest(scene="YourScene")`; `unity_status` lists the scenes.

## 3. Tell it what your game does on purpose

Three things look like bugs from the outside:

```csharp
PlaytestEvents.Teleported(player);              // after a portal, a checkpoint, a cutscene move
PlaytestEvents.ControlLost(player);             // dead, stunned, in a cutscene ...
PlaytestEvents.ControlBack(player);             // ... until here nothing it does is a finding
public class Gate : MonoBehaviour, IDynamicPart // scenery moved by a script (a gate, a lift)
```

Without the second pair a dead body that sinks into a swamp is reported as a hole in the floor.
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
| `needs` | A only while (or after) B | nobody is in the vault before its brazier burns |

Look at `checks` in the answer: it says how often each rule was tested per object. An object that is
missing there was never used by a bot, so nothing is proven about it.

### Save it as the scene's knowledge

Bots do not know your game and use mechanics by accident. Ask your agent to read the scripts once
and call `save_knowledge`:

```json
{
  "scene": "EmberLevel",
  "goals": [
    {"name": "feed_brazier", "steps": [
      {"go_to": "EmberSource"},
      {"go_to": "Brazier", "until_event": "brazier_fed"}
    ]}
  ],
  "rules": [{"type": "value_range", "name": "health stays within 0..100", "events": ["keeper_healed"], "max": 100}],
  "sources": ["Assets/Game/Scripts/Brazier.cs"]
}
```

- `go_to`: a script's class name, an object's name, or its start (`Ember_*`). Never a position.
- `until_event`: the step counts only if the game logs this event for the bot. Without it, "done"
  only means "was there".
- Optional: `interact` (press the interact button), `stay_s` (wait there).

A bot that gets nowhere near its goal for 6 s walks off and tries again later. Half of the bots follow the goals, least tested first; the others keep wandering. `find_bugs`
checks the rules on every run. `get_knowledge` shows what runs have tested since, and
`stale_files` when scripts changed. The file is `PlaytestData/knowledge/<scene>.json`: commit it
(ignore `PlaytestData/*` but not `PlaytestData/knowledge/`). A full example:
[EmberLevel.json](../examples/EmberKeeper/PlaytestData/knowledge/EmberLevel.json).

### Bypasses

Many bugs are ways round: a wall one can climb, a gate one can slip through. Give the place a name
and say what it needs. No code in the game:

```json
"places": [{"name": "vault", "between": ["Vault_W", "Vault_S2"]}],
"avoid": ["Lava"],
"goals": [{"name": "vault_without_ember", "steps": [{"go_to": "Vault_Altar"}]}],
"rules": [{"type": "needs", "name": "the vault is shut without its brazier",
           "event": "entered:vault", "needs": "brazier_lit", "undone_by": "brazier_out",
           "subject": "Brazier_NE"}]
```

A room is given by walls that enclose it (`between`); a spot in the open by a circle around an object
(`"around": "Vault_Altar", "radius": 4`). The goal sends bots straight at the locked place. Where the
way ends they try other ways in, also over crates, ledges and roofs, and the rule reports it if one
gets there. In a normal run only a few bots try this; to test one place properly, give it a run of
its own (next section).

### Tell a run what to test

Bots do not have to play the whole game. The agent picks the part and the mechanics per run:

| `run_playtest` | |
|---|---|
| `goals=["feed_brazier"]` | only these saved goals; new ones can be written out in full |
| `around="Vault_Gate", around_m=12` | start and wander only near these objects |
| `goal_share=1.0` | every bot does the goals, nobody wanders |

A level can have parts that no floor connects: islands, a second planet. Bots start on the
part the player starts on, and `find_bugs` lists the others under `warnings`; test each with `around`
an object there. A name that fits several objects (`around="Checkpoint"`) covers all of them, also on
parts that are not connected: a quick way to spread bots over a long level. If
the game normally takes the player there (a flight), your `PlayerBody` can set up what the player
would have by then; log that as an event, so that nobody mistakes it for the game's own doing.

### What did not happen

`untested_rules` are rules no bot tested. `events_not_seen` are events your scripts would log that
never came in this run: a mechanic nobody reached, or one that does not work. So hook up every
promise, hazards too, and list those scripts in `sources`.

It is worth logging how far away the player was when using something, with a `value_range` rule. In
one game this showed that objects could be used from any distance, even from another planet.

### Where nobody was

`coverage.floor_coverage` is the share of the floor bots could reach and did. `not_visited` lists the
largest pieces they did not, each with an object close by: pass its name as `around` in the next run.

### Fields that point at nothing

`empty_references` lists fields of your scripts that are still empty when the run ends, for example
`Barrier.wall on 'Shrine' (1 of 1)`: a barrier without its collider stops nobody, and no error says
so. These are hints: many fields are optional. Those filled on some objects and empty on others come
first; sounds, particles and materials are left out.

The first line may be about colliders: `MeshCollider without a mesh, so without collision: Bush (28 of
1093)`. The mesh file was deleted or never committed. The object is drawn and stops nobody.

### Falling off the level

`fell_out_of_world` lists where bots left the level and the game did nothing: no death, no respawn. A
player who steps off there falls forever. Check whether a player can get there: bots may have started
on a roof.

### Menus, game over, broken starts

If the game pauses itself (`Time.timeScale = 0`) for more than a second, or loads another scene
because somebody died or won, the run goes on in the same scene and `warnings` says what happened.
A run that cannot start ends at once with state `failed` and the error.

### Errors of the game itself

`find_bugs` returns `game_errors`: exceptions and errors your scripts logged while the bots played,
with the line in your code. This works without any integration.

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

With saved knowledge (seeds 91–100) the brazier and the vault were found in 10 of 10 runs instead
of 6 and 7; see the [README](../README.md#knowledge-base-per-project).

Integration took two lines (section 3) and seven `PlaytestEvents.Log` calls. Not covered: whether the
game can be won, UI, sound, multiplayer, or controls, since bots do not use your player controller.
