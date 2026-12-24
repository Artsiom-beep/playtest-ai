# CLAUDE.md: rules for AI agents working on PlaytestAI

This project is written by AI agents under human direction. The human owner must be able to
explain every line in an interview, so keep code simple, explicit and commented where the
*why* is not obvious.

## Project in one paragraph
Unity 6.3 bots play a 3D platformer test level and write telemetry (JSONL). Python detectors find
bugs in it and are scored against bugs planted in the level on purpose. An MCP server exposes
this to AI agents. The same data trains NPCs (ML-Agents: BC + GAIL, then PPO).

## Layout
- `unity/Assets/PlaytestAI/Runtime`: game-side code (`PlaytestAI.Runtime` asmdef)
- `unity/Assets/PlaytestAI/Editor`: `ArenaBuilder` (level from code), `CourtyardBuilder` (a second, "foreign" level: no session, spawns or planted bugs), `Bridge/PlaytestBridgeServer` (HTTP for MCP)
- `unity/Assets/PlaytestAI/Runtime/Mechanics`: levers, doors, keys (`Interactable`); games report mechanics with `PlaytestEvents.Log`, scenes enable bot actions with `PlaytestActions`; `MechanicsLabBuilder` builds the mechanics test level
- `unity/Assets/PlaytestAI/Runtime/Session`: `PlayArea`, `GamePlayer` (where the game's player stands, its layer), `SpawnFinder`, `PlaytestBootstrap` (a playtest in any scene); `Runtime/BugInjection/BugInjector` (random bugs in any scene)
- `unity/Assets/PlaytestAI/Tests/EditMode`: NUnit tests
- `python/src/playtest_ai`: `telemetry` (schema + loader), `analysis` (detectors), `vision` (screenshots, cell features, visual classifier), `evaluation`, `reports`, `bridge`, `mcp_server`
- `python/src/playtest_ai/knowledge.py` + `unity/.../Bots/GoalPlan.cs`: per-scene knowledge (goals, rules, source hashes) in `<data dir>/knowledge/`; goals name kinds of objects, never positions or suspected bugs
- `unity/.../Bots/RouteFinder.cs`: routes from *drawn* geometry (never from colliders: bots must still walk into invisible walls); `unity/.../Movement/BotBody.cs`: what a bot steers, `BotMotor` (our capsule) or `PlayerBody` (adapter to a game's own player); `Session/PlaceWatch.cs`: named places and the game's own errors
- `python/training`: separate uv env + ML-Agents YAML configs (mlagents pins old deps; never merge into the main env)
- `python/src/playtest_ai/vision/pretrained`: the released visual model (used when `data/models/` has none); after retraining for a release, copy the new file there
- `unity/Assets/PlaytestAI/package.json`: other Unity projects use this folder as a package (`docs/your-own-game.md`); nothing in it may assume this repository (paths, the arena)
- `examples/EmberKeeper`: a separate Unity game that uses the package; its bugs are listed in its `BUGS.md`, not planted (`PlantedBug`); level from `EmberLevelBuilder`
- `docs/`: keep in sync with code; `docs/img/*.gif` come from `python/scripts/make_demo_gif.py`

## Commands
```powershell
cd python; uv sync; uv run pytest; uv run ruff check .; uv run ruff format .
uv run playtest-ai synth --run-id demo; uv run playtest-ai analyze demo
# Headless playtest server + benchmark (Detector changes: rescore stored runs, no Unity needed):
& "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe" -batchmode -projectPath unity -playtestBridge -logFile bridge.log
uv run playtest-ai benchmark <name> --seeds 5 --bots 16 --duration 120
uv run playtest-ai benchmark <new_name> --rescore <old_name>
# Visual classifier: train on random visual bugs, test on the level's fixed ones (never tune on them)
uv run playtest-ai benchmark vis_train --seeds 8 --first-seed 101 --bots 8 --screenshots --visual-bugs random
uv run playtest-ai benchmark vis_test --seeds 5 --screenshots
uv run playtest-ai visual-train vis_train --test-prefix vis_test
# Any scene of the project ("" = arena): mutation testing with injected bugs, e.g. the courtyard
& "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe" -batchmode -quit -projectPath unity -executeMethod PlaytestAI.Editor.CourtyardBuilder.Build
uv run playtest-ai benchmark court_test --scene Courtyard --inject-bugs 1 --seeds 5 --screenshots --visual-bugs random
uv run playtest-ai visual-train vis_train court_train --test-prefix vis_test court_test
# Mechanics (levers, doors, keys, dash; rules over game events):
& "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe" -batchmode -quit -projectPath unity -executeMethod PlaytestAI.Editor.MechanicsLabBuilder.Build
uv run playtest-ai benchmark mech_test --scene MechanicsLab --seeds 5 --bots 16 --duration 120
# ML-Agents training (separate env in python/training, player build, see docs/npc-learning.md):
& "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe" -batchmode -quit -projectPath unity -executeMethod PlaytestAI.Editor.PlayerBuilder.BuildTrainingPlayer
./python/training/train.ps1 -Behavior Explorer -RunId explorer_v1   # or -Behavior Npc
# Unity tests (Editor must be closed):
& "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe" -batchmode -projectPath unity -runTests -testPlatform EditMode -testResults results.xml
```

## Rules
1. **Tests first.** New detector, tool or telemetry field: write the failing test, then the code.
   Python tests use synthetic telemetry (`playtest_ai.synthetic`); never require Unity in CI.
2. **One telemetry schema.** `python/src/playtest_ai/telemetry/schema.py` is the source of truth.
   Any format change updates, in the same change: `schema.py`, `TelemetryJson.cs`, the shared
   fixture string in `test_schema.py` *and* `TelemetryJsonTests.cs`, and `docs/telemetry-schema.md`.
   Bump `SCHEMA_VERSION` on breaking changes.
3. **Measure detectors.** Any change to a detector reports recall/precision before/after
   (`scripts/generate_synthetic_run.py`, later on Unity runs) in the PR/commit message.
4. **Planted bugs are ground truth.** Arena positions live in `ArenaBuilder.cs` and `synthetic.py`
   (change both together), the mechanics lab's in `MechanicsLabBuilder.cs`; update
   `docs/bug-taxonomy.md`. Other scenes get theirs from
   `BugInjector` at runtime. Report final numbers on fresh seeds (new bug positions) that were
   not looked at while designing the change.
5. **Level is code.** Do not hand-edit `TestArena.unity`, `Courtyard.unity` or `MechanicsLab.unity`; change the builder and rebuild.
6. **Security.** The bridge binds 127.0.0.1 only. MCP tools validate every argument (run ids are
   `[A-Za-z0-9_.-]{1,64}`, paths stay inside `data/`).
7. **Unity APIs:** Unity 6 names (`Rigidbody.linearVelocity`, `FindObjectsByType`). Numbers in
   JSON always via `CultureInfo.InvariantCulture`.
8. **Style.** Python: ruff (line length 100), type hints, pydantic for data crossing boundaries.
   C#: Unity conventions, namespaces `PlaytestAI.*`, no logic in `Update` that can live in `FixedUpdate` for physics.
9. **English only** in code, comments, docs and commit messages.
10. Keep `README.md` roadmap checkboxes and `docs/` current when a phase lands.
11. **ML-Agents prefabs:** add the concrete `Agent` before `DecisionRequester` (its
    `RequireComponent` otherwise adds a second, empty Agent). `AgentPrefabTests` guards this.
12. Training env pins (`python/training/pyproject.toml`): Python 3.10.12, `setuptools<81`,
    `torch 2.2.x` (torch 2.9+ exports ONNX through onnxscript/dynamo, untested with mlagents 1.1.0
    and the Inference Engine). Do not bump blindly.
