# Ember Keeper

A small game made to test PlaytestAI on a project other than its own levels. Carry embers to the
four braziers and light them all at once; lava burns, portals and a ferry help you across.

It is a normal Unity 6.3 project. The only link to PlaytestAI is one line in
[Packages/manifest.json](Packages/manifest.json) (a relative path, so it works in any clone).

- **Play:** open this folder in Unity, open `Assets/Game/Scenes/EmberLevel`, press Play. WASD or
  arrows, Space to jump.
- **Bugs:** it has eight, on purpose. [BUGS.md](BUGS.md) has the list with the predictions written
  before the first playtest, and the results.
- **Rules:** [rules.json](rules.json) is what an agent passes to `check_rules` for this game.
- **Knowledge:** [EmberLevel.json](PlaytestData/knowledge/EmberLevel.json) is what an agent saves with
  `save_knowledge`: goals for the bots and the same rules. Runs use it automatically.
- **Level:** built by `EmberLevelBuilder` (menu Ember Keeper > Build Level). Change the builder, not
  the scene.

- **Bots play the real keeper:** [KeeperBody.cs](Assets/Game/Scripts/KeeperBody.cs) passes a bot's
  steps to the game's own controller. That is all the code it takes.

Three changes were made to the game after its first playtest. Two tell PlaytestAI what the game does
on purpose: `PlaytestEvents.Teleported` in `Keeper.MoveTo`, and `IDynamicPart` on `Gate`. The third
is `KeeperBody`, with a `remote` switch in `PlayerInput`.

## Playtest it

Close other Unity projects that use the bridge (one port), then from the repository root:

```powershell
& "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe" -batchmode -projectPath examples/EmberKeeper -playtestBridge -logFile ember.log
```

Unity runs in the background. The first start imports the project, which takes a few minutes; it is
ready when `uv run playtest-ai unity-status` says `"ready": true`. Then:

```powershell
cd python
$env:PLAYTEST_DATA_DIR = "$PWD\..\examples\EmberKeeper\PlaytestData"
uv run playtest-ai playtest --run-id ember1 --scene EmberLevel --bots 16 --duration 240
uv run playtest-ai analyze ember1
```

An agent does the same over MCP and adds the rules; set `PLAYTEST_DATA_DIR` in its MCP config as in
[docs/your-own-game.md](../../docs/your-own-game.md).
