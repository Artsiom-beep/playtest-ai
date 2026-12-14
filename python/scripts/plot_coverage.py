"""Plot map coverage over time for benchmark run sets (e.g. random walker vs RL explorer).

    uv run python scripts/plot_coverage.py p4_random p4_explorer --out ../docs/img/coverage.png

Each argument is a benchmark name; its runs are data/runs/<name>_s*. The line is the mean over
seeds, the band is min..max.
"""

from __future__ import annotations

import argparse
from pathlib import Path

import matplotlib

matplotlib.use("Agg")
import matplotlib.pyplot as plt  # noqa: E402
import numpy as np  # noqa: E402

from playtest_ai.analysis.coverage import coverage  # noqa: E402
from playtest_ai.config import runs_dir  # noqa: E402
from playtest_ai.telemetry import load_run  # noqa: E402


def curve(name: str, times: np.ndarray) -> np.ndarray:
    rows = []
    for folder in sorted(runs_dir().glob(f"{name}_s*")):
        run = load_run(folder)
        cov = coverage(
            run.frames,
            by_time=tuple(float(t) for t in times),
            play_area=run.meta.play_area,
            kill_y=run.meta.kill_y,
        )
        rows.append([cov[f"coverage_at_{int(t)}s"] for t in times])
    if not rows:
        raise SystemExit(f"no runs data/runs/{name}_s*")
    return np.array(rows)


def main() -> None:
    p = argparse.ArgumentParser()
    p.add_argument("names", nargs="+")
    p.add_argument("--labels", nargs="*")
    p.add_argument("--duration", type=float, default=120.0)
    p.add_argument("--out", type=Path, default=Path("coverage.png"))
    args = p.parse_args()

    times = np.arange(5, args.duration + 1, 5)
    labels = args.labels or args.names
    fig, ax = plt.subplots(figsize=(6.4, 3.6), dpi=150)
    for name, label in zip(args.names, labels, strict=True):
        c = curve(name, times) * 100
        line = ax.plot(times, c.mean(axis=0), label=f"{label} ({c.shape[0]} runs)", linewidth=2)
        ax.fill_between(times, c.min(axis=0), c.max(axis=0), color=line[0].get_color(), alpha=0.15)
    ax.set_xlabel("game time, s")
    ax.set_ylabel("map cells visited, %")
    ax.set_ylim(0, 100)
    ax.grid(alpha=0.3)
    ax.legend(loc="lower right", frameon=False)
    ax.set_title("Map coverage: 16 bots, 40×40 m arena, 2 m cells")
    fig.tight_layout()
    args.out.parent.mkdir(parents=True, exist_ok=True)
    fig.savefig(args.out)
    print(args.out)


if __name__ == "__main__":
    main()
