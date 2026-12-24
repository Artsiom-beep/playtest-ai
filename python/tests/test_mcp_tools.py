from __future__ import annotations

from pathlib import Path

import pytest

from playtest_ai.mcp_server import tools


def test_list_runs_and_find_bugs(synthetic_run, data_dir: Path) -> None:
    assert tools.list_runs()["runs"][0]["run_id"] == "t1"
    result = tools.find_bugs("t1")
    assert result["findings"]
    assert result["evaluation"]["recall"] >= 0.75


def test_make_report_writes_files(synthetic_run, data_dir: Path) -> None:
    out = tools.make_report("t1")
    assert Path(out["report"]).is_file()
    assert Path(out["heatmap"]).is_file()


def test_compare_same_run_has_no_regressions(synthetic_run) -> None:
    diff = tools.compare_runs("t1", "t1")
    assert diff == {"new_findings": [], "fixed_findings": []}


@pytest.mark.parametrize("bad", ["../etc", "a/b", "", "x" * 65])
def test_rejects_unsafe_run_ids(bad: str, data_dir: Path) -> None:
    with pytest.raises(ValueError):
        tools.find_bugs(bad)


def test_run_playtest_validates_arguments() -> None:
    with pytest.raises(ValueError):
        tools.run_playtest(bots=0)


def test_run_playtest_rejects_bad_bot_args() -> None:
    import pytest

    with pytest.raises(ValueError, match="bot_type"):
        tools.run_playtest(bot_type="flying")
    with pytest.raises(ValueError, match="record_demos"):
        tools.run_playtest(bot_type="random", record_demos=True)


def test_half_written_marker_means_still_recording(data_dir: Path) -> None:
    # Regression: Python read run_complete.json while Unity was writing it (empty file) and
    # the benchmark crashed with JSONDecodeError.
    folder = data_dir / "runs" / "r1"
    folder.mkdir(parents=True)
    (folder / tools.COMPLETE_MARKER).write_text("", encoding="utf-8")
    assert tools.run_status("r1")["state"] == "recording"
    (folder / tools.COMPLETE_MARKER).write_text('{"run_id":"r1","frames":3}', encoding="utf-8")
    assert tools.run_status("r1")["state"] == "complete"


def test_run_playtest_rejects_unknown_visual_bug_mode() -> None:
    with pytest.raises(ValueError, match="visual_bugs"):
        tools.run_playtest(visual_bugs="everywhere")


@pytest.mark.parametrize(
    "scene", ["../Secrets.unity", "C:/Windows/x.unity", "/etc/passwd", "a" * 200, "Scene;rm"]
)
def test_run_playtest_rejects_unsafe_scene_names(scene: str) -> None:
    # Unity resolves the name through the AssetDatabase anyway; this keeps junk off the bridge.
    with pytest.raises(ValueError, match="scene"):
        tools.run_playtest(scene=scene)


def test_run_playtest_checks_injected_bug_count() -> None:
    with pytest.raises(ValueError, match="inject_bugs"):
        tools.run_playtest(inject_bugs=9)


def test_run_playtest_clears_the_marker_of_an_older_run_with_the_same_id(
    data_dir: Path, monkeypatch
) -> None:
    # Re-running a benchmark reuses run ids. The old run_complete.json made wait_for_run return
    # at once while the new run was still recording, and the next request got a 409.
    old = data_dir / "runs" / "bench_s1"
    old.mkdir(parents=True)
    (old / "run_complete.json").write_text('{"run_id":"bench_s1"}', encoding="utf-8")
    monkeypatch.setattr(
        tools.UnityClient, "start_playtest", lambda self, run_id, *a, **k: {"accepted": True}
    )
    tools.run_playtest(run_id="bench_s1")
    assert tools.run_status("bench_s1")["state"] != "complete"


def test_check_rules_runs_an_agents_own_rules(synthetic_run, data_dir: Path) -> None:
    # The synthetic run has bot events only: a rule on game events finds nothing, and the
    # event counts tell the agent which events the game reports.
    rule = {
        "type": "expect_after",
        "name": "every jump lands",
        "when": "jump",
        "expect": "landed",
        "within_s": 3,
    }
    out = tools.check_rules("t1", [rule])
    assert out["rules"] == ["every jump lands"]
    assert out["event_counts"].get("respawn", 0) >= 0 and isinstance(out["findings"], list)
    with pytest.raises(ValueError):
        tools.check_rules("t1", [{**rule, "when": "../etc"}])
    with pytest.raises(ValueError):
        tools.check_rules("t1", [rule] * 101)


def test_time_scale_zero_means_as_fast_as_possible(monkeypatch: pytest.MonkeyPatch) -> None:
    sent = []

    class Client:
        def start_playtest(self, *args: object) -> dict:
            sent.append(args)
            return {"accepted": True}

    monkeypatch.setattr(tools, "UnityClient", Client)
    assert tools.run_playtest(run_id="fast")["expected_wall_time_s"] is None
    assert tools.run_playtest(run_id="slow", duration_s=60, time_scale=2)[
        "expected_wall_time_s"
    ] == pytest.approx(30)
    assert [a[5] for a in sent] == [0, 2]
    assert tools.run_timeout_s(60, 0) > 60  # a heavy game may be no faster than real time
    with pytest.raises(ValueError, match="as fast as possible"):
        tools.run_playtest(run_id="r", time_scale=50)


def test_a_run_that_could_not_start_is_reported_at_once(data_dir: Path) -> None:
    # A game script that broke the start used to leave wait_for_run waiting for its timeout.
    folder = data_dir / "runs" / "r2"
    folder.mkdir(parents=True)
    (folder / tools.COMPLETE_MARKER).write_text(
        '{"run_id":"r2","error":"NullReferenceException: no hero"}', encoding="utf-8"
    )
    status = tools.wait_for_run("r2", timeout_s=5)
    assert status["state"] == "failed"
    assert "no hero" in status["error"]


def test_find_bugs_lists_empty_references_and_places_without_bots(data_dir: Path) -> None:
    from playtest_ai.synthetic import generate_run

    file = generate_run(data_dir / "runs", run_id="r3", bots=2, duration_s=20.0)
    with file.open("a", encoding="utf-8") as fh:
        fh.write('{"type":"walkable","points":[[500,1,500],[502,1,500],[504,1,500]]}\n')
        fh.write(
            '{"type":"event","t":19,"bot_id":"world","name":"empty_reference",'
            '"data":{"subject":"Barrier.wall on Shrine"}}\n'
        )
    result = tools.find_bugs("r3")
    assert result["empty_references"] == ["Barrier.wall on Shrine"]
    assert result["not_visited"][0]["position"] == [502.0, 1.0, 500.0]
    assert result["coverage"]["floor_coverage"] == 0.0


def test_find_bugs_says_when_bots_cannot_stand_on_the_level(data_dir: Path) -> None:
    """In a stranger's game the bots were on a layer that fell through every floor: 70 'bugs'."""
    from playtest_ai.synthetic import generate_run

    file = generate_run(data_dir / "runs", run_id="falls", bots=4, duration_s=20.0)
    assert "warnings" not in tools.find_bugs("falls")
    with file.open("a", encoding="utf-8") as fh:
        for t in range(1, 19, 3):
            for b in range(4):
                fh.write(
                    f'{{"type":"event","t":{t},"bot_id":"late_{b}","name":"fell_out_of_world"}}\n'
                )
    (warning,) = tools.find_bugs("falls")["warnings"]
    assert "26 times" in warning and "layer" in warning


def test_find_bugs_says_where_bots_fell_off_the_level_and_the_game_let_them(data_dir: Path) -> None:
    """In a stranger's game 336 falls in 5 runs ended in nothing: no death, no respawn."""
    from playtest_ai.synthetic import generate_run

    file = generate_run(data_dir / "runs", run_id="edge", bots=1, duration_s=20.0)
    frame = (
        '{{"type":"frame","t":{t},"bot_id":"{b}","pos":[{x},{y},7],"vel":[0,0,0],'
        '"grounded":{g},"input":[1,0,0],"fps":60}}\n'
    )
    with file.open("a", encoding="utf-8") as fh:
        for b in ("c1", "c2"):
            fh.write(frame.format(t=1, b=b, x=100, y=1, g="true"))
            fh.write(frame.format(t=2, b=b, x=103, y=-20, g="false"))
            fh.write(f'{{"type":"event","t":3,"bot_id":"{b}","name":"fell_out_of_world"}}\n')
    places = tools.find_bugs("edge")["fell_out_of_world"]["places"]
    assert {"left_floor_at": (100.0, 1.0, 7.0), "falls": 2, "bots": 2} in places
