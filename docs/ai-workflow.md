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
| 2026-12-12 | MCP server | Agent wrote the server against the MCP SDK 1.x API (`FastMCP`), but 2.x was installed (`MCPServer`). Unit tests only covered `tools.py`, so they passed. Caught by a stdio smoke test; added `test_mcp_server.py` and pinned `mcp>=2.3,<3`. |
