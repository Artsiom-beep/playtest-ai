from __future__ import annotations

import numpy as np
import polars as pl

from playtest_ai.analysis import find_perf_hotspots


def _run(hot: tuple[float, float] | None, seed: int = 0) -> pl.DataFrame:
    """4 bots random-walk on a 20x20 map for 200 s; frame time +8 ms per bot near `hot`."""
    rng = np.random.default_rng(seed)
    rows = []
    pos = rng.uniform(-10, 10, size=(4, 2))
    for k in range(2000):
        t = k / 10
        pos = np.clip(pos + rng.normal(0, 0.4, size=pos.shape), -10, 10)
        n_hot = 0 if hot is None else int((np.hypot(*(pos - hot).T) < 2.0).sum())
        fps = 1000.0 / (16.7 + rng.normal(0, 1.0) + 8.0 * n_hot)
        for b in range(4):
            rows.append((t, f"b{b}", pos[b, 0], 1.0, pos[b, 1], fps))
    return pl.DataFrame(rows, schema=["t", "bot_id", "x", "y", "z", "fps"], orient="row")


def test_finds_the_slow_place() -> None:
    findings = find_perf_hotspots(_run(hot=(5.0, -5.0)))
    assert findings, "expected a perf hotspot"
    best = max(findings, key=lambda f: f.score)
    assert np.hypot(best.position[0] - 5.0, best.position[2] + 5.0) < 3.0
    assert best.score > 4.0  # extra milliseconds per frame


def test_no_hotspot_no_finding() -> None:
    assert find_perf_hotspots(_run(hot=None)) == []
