from __future__ import annotations

from pathlib import Path

from playtest_ai import benchmark
from playtest_ai.config import runs_dir
from playtest_ai.synthetic import generate_run


def _result(recall: float, precision: float, per_bug: dict[str, bool]) -> dict:
    return {
        "findings": [{"kind": "stuck"}],
        "evaluation": {
            "recall": recall,
            "precision": precision,
            "findings": 1,
            "per_bug": per_bug,
        },
    }


def test_summarize_means_and_detection_rates() -> None:
    s = benchmark.summarize(
        [_result(1.0, 0.5, {"a": True, "b": True}), _result(0.5, 1.0, {"a": True, "b": False})]
    )
    assert s["runs"] == 2
    assert s["recall"]["mean"] == 0.75
    assert s["precision"]["min"] == 0.5
    assert s["detection_rate_per_bug"] == {"a": 1.0, "b": 0.5}
    assert s["findings_by_kind"] == {"stuck": 2}


def test_rescore_writes_markdown(data_dir: Path) -> None:
    for seed in (1, 2):
        generate_run(runs_dir(), run_id=f"syn_s{seed}", duration_s=60, seed=seed)
    summary = benchmark.rescore("syn", ["syn_s1", "syn_s2"])
    assert summary["runs"] == 2
    md = (data_dir / "benchmarks" / "syn.md").read_text(encoding="utf-8")
    assert "| Planted bug |" in md


def test_summarize_npc_means_numeric_metrics() -> None:
    from playtest_ai.benchmark import summarize_npc

    runs = [
        {"run_id": "a", "pairs": 8, "time_in_band": 0.5, "falls_per_npc_minute": 0.2},
        {"run_id": "b", "pairs": 8, "time_in_band": 0.7, "falls_per_npc_minute": 0.0},
    ]
    assert summarize_npc(runs) == {"time_in_band": 0.6, "falls_per_npc_minute": 0.1}
