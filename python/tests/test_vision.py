"""Visual bug classifier on synthetic screenshots (no Unity needed)."""

from __future__ import annotations

from pathlib import Path

import numpy as np
import pytest

from playtest_ai.analysis.visual import find_visual_bugs
from playtest_ai.evaluation import evaluate
from playtest_ai.mcp_server import tools
from playtest_ai.synthetic import generate_run
from playtest_ai.vision import model as vmodel
from playtest_ai.vision.features import FEATURE_NAMES, cell_features
from playtest_ai.vision.shots import load_image, load_shots
from playtest_ai.vision.synthetic import SynthBug, random_bugs, write_shots

HELD_OUT = [
    SynthBug("missing_material", -12.0, -6.0, 1.5),
    SynthBug("render_hole", -4.0, 9.0, 3.0),
    SynthBug("stretched_texture", 8.0, 4.0, 3.0),
]


@pytest.fixture(scope="module")
def trained(tmp_path_factory: pytest.TempPathFactory):
    """A classifier trained on runs with random bugs (never at the held-out positions)."""
    root = tmp_path_factory.mktemp("train")
    dirs = []
    for seed in range(4):
        d = root / f"train_{seed}"
        write_shots(d, random_bugs(np.random.default_rng(100 + seed)), n_shots=150, seed=seed)
        dirs.append(d)
    return vmodel.train(dirs)


def test_synthetic_shot_labels_follow_the_bug(tmp_path: Path) -> None:
    hole = SynthBug("render_hole", 0.0, 6.0, 4.0)
    # aim_at_bugs=1: every shot looks at the hole.
    shots = write_shots(tmp_path, [hole], n_shots=10, seed=1, aim_at_bugs=1.0)
    labelled = [i for s in shots for i, lab in enumerate(s.labels) if lab == "render_hole"]
    assert labelled, "the hole should be visible in some cells"
    for s in shots:
        for hit, lab in zip(s.hits, s.labels, strict=True):
            if lab:
                assert hit is not None and abs(hit[1]) < 1e-6  # hole cells hit the floor collider


def test_cell_features_flag_magenta(tmp_path: Path) -> None:
    crate = SynthBug("missing_material", 0.0, 5.0, 2.0)
    shots = write_shots(tmp_path, [crate], n_shots=5, seed=2, aim_at_bugs=1.0)
    x = cell_features(load_image(tmp_path, shots[0]), shots[0])
    assert x.shape == (64, len(FEATURE_NAMES))
    magenta = x[:, FEATURE_NAMES.index("magenta")]
    is_crate = np.array([lab == "missing_material" for lab in shots[0].labels])
    assert is_crate.any()
    assert magenta[is_crate].min() > 0.3
    # Cells next to the crate may be partly magenta; the rest of the image is not.
    assert np.mean(magenta[~is_crate] < 0.01) > 0.9


def test_load_shots_rejects_paths_outside_the_run(tmp_path: Path) -> None:
    write_shots(tmp_path, [], n_shots=1, seed=3)
    shot = load_shots(tmp_path)[0].model_copy(update={"file": "../../secret.png"})
    with pytest.raises(ValueError, match="outside"):
        load_image(tmp_path, shot)


def test_classifier_finds_held_out_bugs(trained, tmp_path: Path) -> None:
    write_shots(tmp_path, HELD_OUT, n_shots=150, seed=42)
    findings = find_visual_bugs(tmp_path, trained)
    planted = [b.planted(f"{b.kind}_1") for b in HELD_OUT]
    ev = evaluate(findings, planted)
    assert ev.recall == 1.0, ev
    assert ev.precision >= 0.8, (ev, findings)


def test_clean_level_has_no_visual_findings(trained, tmp_path: Path) -> None:
    write_shots(tmp_path, [], n_shots=150, seed=43)
    assert find_visual_bugs(tmp_path, trained) == []


def test_find_bugs_scores_visual_bugs_only_with_screenshots(data_dir: Path, trained) -> None:
    path = generate_run(data_dir / "runs", run_id="vis", bots=8, duration_s=60, seed=7)
    run_dir = path.parent
    with path.open("a", encoding="utf-8") as fh:
        for b in HELD_OUT:
            fh.write(b.planted(f"{b.kind}_1").model_dump_json() + "\n")

    # No screenshots: visual planted bugs are not counted against the telemetry detectors.
    res = tools.find_bugs("vis")
    assert res["evaluation"]["planted"] == 5
    assert res["visual"]["status"] == "no screenshots"

    # Screenshots + a trained model: visual findings join the result and are scored.
    write_shots(run_dir, HELD_OUT, n_shots=150, seed=44)
    vmodel.save(trained)
    res = tools.find_bugs("vis")
    assert res["evaluation"]["planted"] == 8
    assert res["visual"]["status"] == "ok"
    kinds = {f["kind"] for f in res["findings"]}
    assert {"missing_material", "render_hole", "stretched_texture"} <= kinds
    assert all(res["evaluation"]["per_bug"][f"{b.kind}_1"] for b in HELD_OUT)


def test_cell_report_has_per_class_scores(trained, tmp_path: Path) -> None:
    write_shots(tmp_path, HELD_OUT, n_shots=60, seed=45)
    report = vmodel.cell_report(trained, [tmp_path])
    assert set(report["per_class"]) == {"missing_material", "render_hole", "stretched_texture"}
    assert report["per_class"]["missing_material"]["recall"] > 0.8


def test_one_finding_per_spot() -> None:
    from playtest_ai.analysis.findings import Finding
    from playtest_ai.analysis.visual import _one_per_spot

    def f(kind: str, x: float, n: int) -> Finding:
        return Finding(kind=kind, position=(x, 0.0, 0.0), occurrences=n, bot_ids=[], first_t=0.0)  # type: ignore[arg-type]

    kept = _one_per_spot(
        [f("stretched_texture", 1.0, 5), f("render_hole", 0.0, 50), f("render_hole", 9.0, 4)]
    )
    assert [(k.kind, k.position[0]) for k in kept] == [("render_hole", 0.0), ("render_hole", 9.0)]


def test_tune_uses_training_runs_only(tmp_path: Path) -> None:
    from playtest_ai.analysis.visual import tune

    dirs = []
    for s in range(3):
        d = tmp_path / f"tr{s}"
        bugs = random_bugs(np.random.default_rng(200 + s))
        write_shots(d, bugs, n_shots=60, seed=s)
        generate_run(tmp_path, run_id=f"tr{s}", bots=2, duration_s=10, seed=s)
        with (d / "telemetry.jsonl").open("a", encoding="utf-8") as fh:
            for i, b in enumerate(bugs):
                fh.write(b.planted(f"{b.kind}_{i}").model_dump_json() + "\n")
        dirs.append(d)
    res = tune(dirs, thresholds=(0.5, 0.9), min_shots=(2, 3))
    assert res["threshold"] in (0.5, 0.9) and res["min_shots"] in (2, 3)
    assert len(res["cv"]) == 4


def test_every_finding_kind_has_a_heatmap_marker() -> None:
    from typing import get_args

    from playtest_ai.analysis.findings import FindingKind
    from playtest_ai.analysis.heatmap import MARKERS

    assert set(get_args(FindingKind)) <= set(MARKERS)


def test_a_kind_missing_from_training_gets_probability_zero(tmp_path: Path) -> None:
    # Happened on a foreign game: no room for magenta crates in 4 runs, and training crashed.
    run = tmp_path / "r"
    write_shots(run, [SynthBug("render_hole", 0.0, 0.0, 3.0)], seed=1)
    model = vmodel.train([run])
    p = model.predict_proba(vmodel.load_cells([run]).x)
    assert p.shape[1] == len(vmodel.CLASSES)
    assert p[:, vmodel.CLASSES.index("missing_material")].max() == 0
    assert np.allclose(p.sum(axis=1), 1)


def test_cells_are_cached_until_the_run_or_the_code_changes(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    run = tmp_path / "r"
    write_shots(run, [SynthBug("missing_material", 0.0, 0.0, 1.5)], n_shots=20, seed=1)
    first = vmodel.load_cells([run])
    calls = []
    real = vmodel.cell_features
    monkeypatch.setattr(vmodel, "cell_features", lambda *a: calls.append(1) or real(*a))

    again = vmodel.load_cells([run, run])  # two runs: shot numbers must not collide
    assert not calls
    assert np.array_equal(again.x, np.vstack([first.x, first.x]))
    assert len(set(again.shot.tolist())) == 2 * len(set(first.shot.tolist()))
    for name in ("y", "points", "t", "bot"):
        assert np.array_equal(getattr(again, name)[: len(first.x)], getattr(first, name))

    (run / vmodel.CELLS_CACHE).write_bytes(b"damaged")
    vmodel.load_cells([run])
    assert len(calls) == 20
    write_shots(run, [], n_shots=25, seed=2)
    vmodel.load_cells([run])
    assert len(calls) == 45
