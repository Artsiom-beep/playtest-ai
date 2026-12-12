# How this project is built with AI

All code in this repository is written by AI coding agents (Claude Code). The human owner
sets direction, makes design decisions, reviews every change and must be able to explain it.

## Process

1. **Plan first.** Each phase starts with a written plan (scope, files, how it will be verified).
2. **Rules for the agent** live in [`CLAUDE.md`](../CLAUDE.md): tests first, one telemetry
   schema, measure detectors, level-as-code, security limits.
3. **Tests as the contract.** The agent is not trusted on "it works": every feature lands with tests,
   and detector changes must report recall/precision before and after.
4. **Cross-language fixtures.** The same JSON line is asserted in Python and C# tests so the
   two halves cannot drift apart silently.
5. **Review.** Diffs are read before commit; anything I can't explain is rewritten or removed.

## Log

Keep short entries here: what was delegated, where the agent was wrong, how it was caught.

| Date | What | Agent mistake / lesson |
|---|---|---|
| 2026-12-12 | Phase 0 scaffold | Unity respawned bots at the same height telemetry treats as "fell", so falls could be invisible in samples. Fixed by respawning at −30 below `kill_y` −10. |
| 2026-12-12 | Bot seeds | `PlaytestSession` set `RandomWalkerBot.seed` after `Instantiate`, but the bot had already created its RNG in `Awake`, so the seed did nothing and runs were not reproducible. Found while adding seeded benchmarks; RNG moved to `Start`. |
| 2026-12-12 | Window detectors | Sliding windows used `searchsorted(t - w)` on float sample times (`0.1 * k`); rounding pushed every window one sample short, so no window ever reached the minimum span and blocks went undetected. Unit test with exact 10 Hz data caught it; added a 1 ms tolerance. |
| 2026-12-12 | MCP server | Agent wrote the server against the MCP SDK 1.x API (`FastMCP`), but 2.x was installed (`MCPServer`). Unit tests only covered `tools.py`, so they passed. Caught by a stdio smoke test; added `test_mcp_server.py` and pinned `mcp>=2.3,<3`. |
| 2026-12-12 | Perf detector | First version fitted Lasso on raw frame times. On real Unity runs the first frame of Play Mode took 1.4 s and dominated the fit, so the planted lag zone (+6 ms per bot) was never found (0% recall on Unity, 100% on synthetic data). Fixed: skip the first 2 s, clip at p99.5, group neighbouring grid cells (the cost was split across cells). Lesson: synthetic data had no warm-up spike, so only the Unity benchmark could catch this. |
| 2026-12-12 | Benchmark → level bugs | Phase 1 Unity benchmark: precision 18%. Two causes, both found from the data, not by guessing: (1) bot capsules had default friction and "stuck" to walls mid-jump; fixed with a frictionless material (precision 55%). (2) Most remaining "false" `stuck` findings clustered under the floating platforms and the raised end of the ramp: bots wedged their heads under slab edges. These were **real, unplanted level bugs** the tool found; the level was fixed (solid blocks, a ramp without a gap) and an EditMode regression test now ray-casts under every platform. |
| 2026-12-12 | ML-Agents env | `mlagents 1.1.0` needs Python 3.10.1–3.10.12 exactly and still imports `pkg_resources` (removed in setuptools 81). The agent's first `uv sync` failed on both; pinned `requires-python` and `setuptools<81` in `python/training/pyproject.toml`. |
| 2026-12-12 | First RL training | Reward stayed exactly 0 and the player log flooded with "Fewer observations (0)". Cause: `ArenaBuilder` added `DecisionRequester` before `ExplorerAgent`; its `[RequireComponent(typeof(Agent))]` made Unity silently add an empty base `Agent`, and the requester drove that one. Found by reading ML-Agents source instead of tuning hyperparameters. Fixed the order; an EditMode test asserts each agent prefab has exactly one `Agent` of the right type. |
