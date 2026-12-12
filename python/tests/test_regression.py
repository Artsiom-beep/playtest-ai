from __future__ import annotations

from playtest_ai.regression import compare_sets, group_findings


def f(kind: str, x: float, z: float, occ: int = 2) -> dict:
    return {"kind": kind, "position": [x, 1.0, z], "occurrences": occ}


def test_group_findings_merges_nearby_same_kind_across_runs() -> None:
    groups = group_findings([[f("stuck", 0, 0)], [f("stuck", 1, 0), f("fall_through", 1, 0)]])
    stuck = [g for g in groups if g.kind == "stuck"]
    assert len(stuck) == 1 and stuck[0].runs_present == 1.0 and stuck[0].occurrences == 4
    assert len(groups) == 2


def test_persistent_new_finding_is_a_regression_one_off_is_not() -> None:
    base = [[f("stuck", 0, 0)], [f("stuck", 0, 0)]]
    cand = [
        [f("stuck", 0, 0), f("invisible_collision", 10, 10), f("physics_anomaly", -9, 5)],
        [f("stuck", 0.5, 0), f("invisible_collision", 10.5, 10)],
        [f("invisible_collision", 9.5, 10)],
    ]  # the anomaly appears in 1 of 3 runs only: noise, not a regression
    res = compare_sets(base, cand)
    assert [g["kind"] for g in res["new"]] == ["invisible_collision"]
    assert res["fixed"] == []


def test_fixed_finding_reported() -> None:
    res = compare_sets([[f("stuck", 5, 5)], [f("stuck", 5, 5)]], [[], []])
    assert [g["kind"] for g in res["fixed"]] == ["stuck"]
