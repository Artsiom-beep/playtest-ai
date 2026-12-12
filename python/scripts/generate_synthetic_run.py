"""Generate a synthetic run, analyse it and print recall against the planted bugs.

uv run python scripts/generate_synthetic_run.py
"""

from playtest_ai.config import runs_dir
from playtest_ai.mcp_server import tools
from playtest_ai.synthetic import generate_run

if __name__ == "__main__":
    path = generate_run(runs_dir(), run_id="demo")
    print(f"Wrote {path}")
    result = tools.find_bugs("demo")
    for f in result["findings"]:
        print(f"  {f['kind']:<16} at {f['position']}  hits={f['occurrences']}")
    ev = result["evaluation"]
    print(
        f"Recall {ev['recall']:.0%} ({ev['detected']}/{ev['planted']}), "
        f"precision {ev['precision']:.0%}, missed: {ev['missed'] or 'none'}"
    )
    print(f"Report: {tools.make_report('demo')['report']}")
