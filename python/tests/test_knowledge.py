from __future__ import annotations

import asyncio
import json
import os
from pathlib import Path

import pytest
from mcp.server.mcpserver.exceptions import ToolError
from pydantic import ValidationError

from playtest_ai import knowledge
from playtest_ai.knowledge import Place
from playtest_ai.mcp_server import tools
from playtest_ai.mcp_server.server import mcp
from playtest_ai.telemetry.schema import SCHEMA_VERSION

GOALS = [
    {"name": "feed", "steps": [{"go_to": "EmberSource"}, {"go_to": "Brazier", "stay_s": 1}]},
    {"name": "heal", "steps": [{"go_to": "Spring_*"}]},
]
RULES = [
    {
        "type": "expect_after",
        "name": "a fed brazier burns",
        "when": "brazier_fed",
        "expect": "brazier_lit",
        "within_s": 1,
    },
    {"type": "value_range", "name": "health", "events": ["healed"], "max": 100},
]
SOURCE = "Assets/Game/Brazier.cs"


@pytest.fixture
def project(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> Path:
    """A game project that uses the package: its data folder is PlaytestData."""
    game = tmp_path / "Assets" / "Game"
    game.mkdir(parents=True)
    (game / "Brazier.cs").write_text("class Brazier {}")
    (game / "Level.unity").write_text("scene")
    monkeypatch.setenv("PLAYTEST_DATA_DIR", str(tmp_path / "PlaytestData"))
    return tmp_path


def _record(project: Path, run_id: str, events: list[tuple], scene: str = "Level") -> Path:
    run = project / "PlaytestData" / "runs" / run_id
    run.mkdir(parents=True)
    rows: list[dict] = [
        {
            "type": "meta",
            "schema_version": SCHEMA_VERSION,
            "run_id": run_id,
            "scene": scene,
            "tick_hz": 10,
            "started_at": "2026-01-01T00:00:00Z",
            "bot_count": 1,
        }
    ]
    for t, name, subject, value in events:
        data = {"subject": subject} | ({} if value is None else {"value": value})
        rows.append({"type": "event", "t": t, "bot_id": "bot_01", "name": name, "data": data})
    for t in (0.0, 60.0):
        rows.append(
            {
                "type": "frame",
                "t": t,
                "bot_id": "bot_01",
                "pos": [0, 1, 0],
                "vel": [0, 0, 0],
                "grounded": True,
                "input": [0, 0, 0],
                "fps": 60,
            }
        )
    path = run / "telemetry.jsonl"
    path.write_text("\n".join(json.dumps(r, separators=(",", ":")) for r in rows) + "\n")
    return path


def test_missing_knowledge_says_what_to_do(project: Path) -> None:
    out = tools.get_knowledge("Level")
    assert out["exists"] is False
    assert "save_knowledge" in out["next_step"]


def test_save_and_notice_changed_scripts(project: Path) -> None:
    saved = tools.save_knowledge("Assets/Game/Level.unity", GOALS, RULES, [SOURCE])
    assert saved["scene"] == "Level"
    assert (project / "PlaytestData/knowledge/Level.json").is_file()
    known = tools.get_knowledge("Level")
    assert known["stale_files"] == []
    assert known["sources"] == ["Assets/Game/Brazier.cs", "Assets/Game/Level.unity"]

    (project / "Assets/Game/Portal.cs").write_text("class Portal {}")  # a new mechanic
    (project / "Assets/Game/Level.unity").write_text("changed")
    assert tools.get_knowledge("Level")["stale_files"] == [
        "Assets/Game/Level.unity",
        "Assets/Game/Portal.cs",
    ]
    (project / SOURCE).write_bytes(b"class Brazier {}\r\n")
    assert SOURCE in tools.get_knowledge("Level")["stale_files"]
    (project / SOURCE).unlink()
    assert SOURCE in tools.get_knowledge("Level")["stale_files"]


@pytest.mark.parametrize(
    ("change", "message"),
    [
        ({"scene": "../x"}, None),
        ({"scene": ".."}, "scene"),
        ({"sources": ["../secret.cs"]}, "under Assets"),
        ({"sources": ["Assets/../../secret.cs"]}, "under Assets"),
        ({"sources": ["Assets/Game/nope.cs"]}, "no such file"),
        ({"sources": []}, "sources"),
        ({"goals": [{"name": "a b", "steps": [{"go_to": "X"}]}]}, "goals"),
        ({"goals": [{"name": "a", "steps": [{"go_to": "X", "position": [1, 2]}]}]}, "position"),
        ({"goals": [GOALS[0], GOALS[0]]}, "unique"),
        ({"rules": [{"type": "magic", "name": "x"}]}, "rules"),
    ],
)
def test_rejects_bad_input(project: Path, change: dict, message: str | None) -> None:
    args = {"scene": "Level", "goals": GOALS, "rules": RULES, "sources": [SOURCE]} | change
    if message is None:  # a path is reduced to its last part: never leaves the folder
        assert tools.save_knowledge(**args)["scene"] == "x"
        return
    with pytest.raises(ValueError, match=message):
        tools.save_knowledge(**args)


def test_progress_counts_only_runs_of_this_scene_since_saving(project: Path) -> None:
    old = _record(project, "old", [(1, "goal_done", "heal", None)])
    os.utime(old, (1, 1))
    tools.save_knowledge("Level", GOALS, RULES, [SOURCE])
    _record(project, "other", [(1, "goal_done", "heal", None)], scene="Elsewhere")
    fed = [
        (1, "goal_done", "feed", None),
        (2, "brazier_fed", "B1", 0),
        (2.1, "brazier_lit", "B1", None),
    ]
    path = _record(project, "new", [*fed, (5, "brazier_fed", "B2", 0)])
    later = knowledge.load("Level").saved_at + 5
    os.utime(path, (later, later))

    p = tools.get_knowledge("Level")["progress"]
    assert p["runs"] == ["new"]
    assert p["goals"]["feed"] == {"done": 1, "gave_up": 0}
    assert p["untested_goals"] == ["heal"]
    assert p["untested_rules"] == ["health"]
    assert {(r["subject"], r["checked"], r["broken"]) for r in p["rules"]} == {
        ("B1", 1, 0),
        ("B2", 1, 1),
    }
    weights = {g["name"]: g["weight"] for g in knowledge.goals_for_run(knowledge.load("Level"))}
    assert weights["heal"] == 1 > weights["feed"]


def test_find_bugs_checks_the_saved_rules(project: Path) -> None:
    tools.save_knowledge("Level", GOALS, RULES, [SOURCE])
    _record(project, "r", [(1, "brazier_fed", "B2", 0), (9, "brazier_fed", "B2", 0)])
    out = tools.find_bugs("r")
    assert [f["kind"] for f in out["findings"]] == ["rule_violation"]
    assert out["untested_rules"] == ["health"]


def test_runs_get_the_goals_and_can_go_without(
    project: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    sent = []

    class Client:
        def start_playtest(self, *args: object) -> dict:
            sent.append(args[-2])
            return {"accepted": True}

    monkeypatch.setattr(tools, "UnityClient", Client)
    assert "get_knowledge" in tools.run_playtest(scene="Level", run_id="a")["knowledge"]
    tools.save_knowledge("Level", GOALS, RULES, [SOURCE])
    assert tools.run_playtest(scene="Level", run_id="b")["knowledge"] == "used"
    assert tools.run_playtest(scene="Level", run_id="c", use_knowledge=False)["knowledge"] == "off"
    assert tools.run_playtest(scene="Level", run_id="d", bot_type="npc")["knowledge"] == "off"
    (project / SOURCE).write_text("class Brazier { int fuel; }")
    assert "stale" in tools.run_playtest(scene="Level", run_id="e")["knowledge"]
    assert [[g["name"] for g in goals] for goals in sent] == [
        [], ["feed", "heal"], [], [], ["feed", "heal"]
    ]  # fmt: skip


def test_an_agent_can_save_and_read_knowledge_over_mcp(project: Path) -> None:
    args = {"scene": "Level", "goals": GOALS, "rules": RULES, "sources": [SOURCE], "notes": "n"}
    asyncio.run(mcp.call_tool("save_knowledge", args))
    assert knowledge.load("Level").notes == "n"
    assert "untested_goals" in str(asyncio.run(mcp.call_tool("get_knowledge", {"scene": "Level"})))
    with pytest.raises(ToolError, match="no such file"):
        asyncio.run(mcp.call_tool("save_knowledge", args | {"sources": ["Assets/no.cs"]}))


def test_the_agent_says_what_a_run_tests(project: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    sent = []

    class Client:
        def start_playtest(self, *args: object) -> dict:
            sent.append(args[-2:])
            return {"accepted": True}

    monkeypatch.setattr(tools, "UnityClient", Client)
    places = [{"name": "vault", "around": "Altar", "radius": 4}]
    tools.save_knowledge("Level", GOALS, RULES, [SOURCE], places=places, avoid=["Lava"])
    new = {"name": "climb", "steps": [{"go_to": "Tower"}]}
    out = tools.run_playtest(
        scene="Level", run_id="a", goals=["heal", new], around="Altar", around_m=9, goal_share=1
    )
    assert out["goals"] == ["heal", "climb"]
    (goals, task) = sent[0]
    assert [g["steps"][0]["go_to"] for g in goals] == ["Spring_*", "Tower"]
    assert task == {
        "goal_share": 1,
        "game_player": True,
        "around": "Altar",
        "around_m": 9,
        "places": places,
        "avoid": ["Lava"],
    }
    for bad, message in [
        ({"goals": ["nope"]}, "no saved goal 'nope'"),
        ({"goals": []}, "1..32"),
        ({"goals": [{"name": "x"}]}, "invalid goal"),
        ({"goals": ["heal"], "bot_type": "npc"}, "bot_type"),
        ({"around": "../x"}, "around"),
        ({"around_m": 0}, "around_m"),
        ({"goal_share": 2}, "goal_share"),
    ]:
        with pytest.raises(ValueError, match=message):
            tools.run_playtest(scene="Level", run_id="b", **bad)


def test_find_bugs_lists_the_games_own_errors(project: Path) -> None:
    message = "NullReferenceException @ Brazier.Update () (at Assets/Game/Brazier.cs:4)"
    _record(project, "r", [(3, "game_error", message, None), (4, "game_error", message, None)])
    assert tools.find_bugs("r")["game_errors"] == [{"message": message, "count": 2, "first_t": 3.0}]


def test_find_bugs_lists_events_that_never_came(project: Path) -> None:
    code = """class Bog { void Hit(GameObject g) { PlaytestEvents.Log(g, "bog_fall", name);
      PlaytestEvents.Log(p != null ? p.gameObject : null, "bog_left"); } }"""
    (project / SOURCE).write_text(code)
    tools.save_knowledge("Level", GOALS, RULES, [SOURCE])
    _record(project, "r", [(3, "bog_left", "Bog", None)])
    assert tools.find_bugs("r")["events_not_seen"] == ["bog_fall"]


def test_find_bugs_passes_on_what_unity_could_not_do(project: Path) -> None:
    # "test around the pylons" fell back to the whole level, and only Unity's log knew.
    text = "around 'Pylon': no walkable floor there, bots play the whole level"
    _record(project, "r", [(0, "setup_problem", text, None)])
    assert tools.find_bugs("r")["warnings"] == [text]
    _record(project, "ok", [(3, "door_opened", "Door_A", None)])
    assert "warnings" not in tools.find_bugs("ok")


def test_place_is_a_circle_or_a_room_between_walls() -> None:
    room = Place(name="vault", between=["Vault_W", "Vault_S2"])
    assert room.model_dump(exclude_none=True)["between"] == ["Vault_W", "Vault_S2"]
    for wrong in ({}, {"around": "Altar", "between": ["A", "B"]}, {"between": ["Vault_W"]}):
        with pytest.raises(ValidationError):
            Place(name="vault", **wrong)
