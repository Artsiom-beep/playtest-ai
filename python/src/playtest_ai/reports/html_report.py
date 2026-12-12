"""Self-contained HTML report for one run: summary, heatmap, findings table, evaluation."""

from __future__ import annotations

import base64
import html
from pathlib import Path

from playtest_ai.analysis.findings import Finding
from playtest_ai.evaluation.planted_bugs import EvalResult
from playtest_ai.telemetry.loader import RunData


def write_report(
    run: RunData,
    findings: list[Finding],
    heatmap_png: Path,
    out: Path,
    evaluation: EvalResult | None = None,
) -> Path:
    img = base64.b64encode(heatmap_png.read_bytes()).decode("ascii")
    rows = "\n".join(
        f"<tr><td>{html.escape(f.kind)}</td><td>{f.position}</td><td>{f.occurrences}</td>"
        f"<td>{len(f.bot_ids)}</td><td>{f.first_t}</td><td>{html.escape(f.details)}</td></tr>"
        for f in findings
    )
    eval_html = ""
    if evaluation is not None:
        eval_html = (
            f"<h2>Evaluation vs planted bugs</h2><p>Recall <b>{evaluation.recall:.0%}</b> "
            f"({evaluation.detected}/{evaluation.planted}), precision "
            f"<b>{evaluation.precision:.0%}</b>. Missed: "
            f"{html.escape(', '.join(evaluation.missed) or 'none')}</p>"
        )
    m = run.meta
    doc = f"""<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8"><title>PlaytestAI report: {html.escape(m.run_id)}</title>
<style>body{{font-family:system-ui,sans-serif;max-width:960px;margin:2rem auto;padding:0 1rem}}
table{{border-collapse:collapse;width:100%}}td,th{{border:1px solid #ccc;padding:4px 8px;text-align:left}}</style>
</head><body>
<h1>Run {html.escape(m.run_id)}</h1>
<p>Scene <b>{html.escape(m.scene)}</b>, source {m.source}, {m.bot_count} bots,
{run.frames.height} frames, started {html.escape(m.started_at)}.</p>
{eval_html}
<h2>Findings ({len(findings)})</h2>
<table><tr><th>Kind</th><th>Position</th><th>Hits</th><th>Bots</th><th>First t</th><th>Details</th></tr>
{rows}</table>
<h2>Heatmap</h2><img alt="Bot position heatmap with findings" src="data:image/png;base64,{img}" width="640">
</body></html>"""
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(doc, encoding="utf-8")
    return out
