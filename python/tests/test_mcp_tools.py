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
