"""README GIF: a filmed run, then what the detectors found in it, drawn in place.

Film a run (Unity writes data/runs/<run_id>/demo/, see DemoCapture.cs):
    Unity.exe -batchmode -projectPath unity -playtestBridge -demoCapture 10 -logFile bridge.log
    uv run playtest-ai playtest --run-id demo_arena --bots 16 --duration 90 --screenshots
Then:
    uv run python scripts/make_demo_gif.py demo_arena --out ../docs/img/demo_arena.gif

The markers are the real findings of a whole run (the filmed one, or --findings-from); nothing is
placed by hand.
"""

from __future__ import annotations

import argparse
import json
import re
from pathlib import Path

import matplotlib
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

from playtest_ai.config import run_path
from playtest_ai.mcp_server import tools
from playtest_ai.telemetry.loader import load_run
from playtest_ai.telemetry.schema import VisibleBox

FONT = Path(matplotlib.get_data_path()) / "fonts" / "ttf" / "DejaVuSans-Bold.ttf"
SHOW_FINDINGS_S = 5.0


def project(point: list[float], cam: dict) -> tuple[float, float]:
    """World point -> pixel, with the camera matrix Unity saved."""
    m = np.array(cam["world_to_clip"]).reshape(4, 4)
    x, y, _, w = m @ np.array([*point, 1.0])
    return (x / w + 1) / 2 * cam["width"], (1 - y / w) / 2 * cam["height"]


def level_crop(boxes: list[VisibleBox], cam: dict) -> tuple[int, int, int, int]:
    """The part of the picture the level covers (all visible boxes), with room for labels."""
    corners = [
        project([x, y, z], cam)
        for b in boxes
        for x in (b.min[0], b.max[0])
        for y in (b.min[1], b.max[1])
        for z in (b.min[2], b.max[2])
        if y > -1.5  # not the bottom of the pit
    ]
    xs, ys = [c[0] for c in corners], [c[1] for c in corners]
    return (
        max(0, int(min(xs)) - 30),
        max(0, int(min(ys)) - 55),  # the banner goes here
        min(cam["width"], int(max(xs)) + 30),
        min(cam["height"], int(max(ys)) + 15),
    )


def banner(img: Image.Image, text: str) -> None:
    draw = ImageDraw.Draw(img, "RGBA")
    font = ImageFont.truetype(str(FONT), 18)
    draw.rectangle((0, 0, img.width, 40), fill=(15, 18, 25, 215))
    draw.text((14, 8), text, font=font, fill="white")


def draw_findings(
    img: Image.Image, findings: list[dict], cam: dict, area: tuple[int, int, int, int]
) -> None:
    draw = ImageDraw.Draw(img, "RGBA")
    font = ImageFont.truetype(str(FONT), 13)
    points = [project(f["position"], cam) for f in findings]
    # Labels must not cover a marker or another label.
    taken = [(x - 13, y - 13, x + 13, y + 13) for x, y in points]
    for f, (x, y) in zip(findings, points, strict=True):
        draw.ellipse((x - 11, y - 11, x + 11, y + 11), outline=(255, 60, 60, 255), width=4)
        label = f["kind"]
        # Which object, when the detector names one: "... broken for Door_B: 3 of 4 times",
        # "passed through 'GlassPane'".
        if m := re.search(r"broken for (\w+)|passed through '(\w+)'", f["details"]):
            label += f": {m[1] or m[2]}"
        w = draw.textlength(label, font=font) + 12
        # The nearest free place around the marker.
        places = [
            (x + side, y - 12 + dy)
            for gap in (16, 50)
            for dy in (0, 26, -26, 52, -52, 78, -78)
            for side in (gap, -gap - w)
        ]
        free = [
            (px, py)
            for px, py in places
            if area[0] <= px
            and px + w <= area[2]
            and area[1] + 45 <= py
            and py + 24 <= area[3]
            and not any(px < b[2] and px + w > b[0] and py < b[3] and py + 24 > b[1] for b in taken)
        ]
        lx, ly = free[0] if free else places[0]
        taken.append((lx, ly, lx + w, ly + 24))
        draw.rectangle(taken[-1], fill=(15, 18, 25, 225), outline=(255, 60, 60, 255))
        draw.text((lx + 6, ly + 3), label, font=font, fill="white")


def main() -> None:
    p = argparse.ArgumentParser()
    p.add_argument("run_id")
    p.add_argument("--out", type=Path, required=True)
    p.add_argument("--seconds", type=float, default=8.0)
    p.add_argument("--width", type=int, default=720)
    p.add_argument("--colors", type=int, default=255)
    p.add_argument(
        "--findings-from",
        help="Take the findings from this run: filming costs frame time and can cause perf_drop",
    )
    args = p.parse_args()

    folder = run_path(args.run_id)
    cam = json.loads((folder / "demo" / "camera.json").read_text())
    files = sorted((folder / "demo").glob("*.jpg"))[: int(args.seconds * cam["fps"])]
    result = tools.find_bugs(args.findings_from or args.run_id)
    ev = result.get("evaluation")  # only a level with planted (known) bugs can be scored
    run = load_run(folder)
    bots = run.frames["bot_id"].n_unique()

    frames = [Image.open(f).convert("RGB") for f in files]
    found = frames[-1].copy()
    crop = level_crop(run.visible_boxes, cam)
    draw_findings(found, result["findings"], cam, crop)
    found.save(folder / "demo" / "findings.png")
    size = (args.width, round(args.width * (crop[3] - crop[1]) / (crop[2] - crop[0])))
    small = [
        i.crop(crop).resize(size, Image.Resampling.LANCZOS).filter(ImageFilter.SHARPEN)
        for i in [*frames, found]
    ]
    for img in small[:-1]:
        banner(img, f"1. {bots} bots play the level")
    if ev:
        summary = f"{ev['detected']} of {ev['planted']} planted bugs found"
        summary += f", {ev['findings'] - ev['true_positive_findings']} false"
    else:
        summary = f"{len(result['findings'])} findings"
    banner(small[-1], f"2. Detectors: {summary}")
    # One palette for all frames (made from the last two): no colour flicker, smaller file.
    # Small but important colours get a strip of their own, or the palette drops them: the
    # error shader's magenta and the markers' red.
    both = Image.new("RGB", (size[0], size[1] * 2 + 40), (255, 0, 255))
    both.paste((255, 60, 60), (0, size[1] * 2 + 20, size[0], size[1] * 2 + 40))
    both.paste(small[-2], (0, 0))
    both.paste(small[-1], (0, size[1]))
    palette = both.quantize(args.colors)
    small = [i.quantize(palette=palette, dither=Image.Dither.NONE) for i in small]
    durations = [round(1000 / cam["fps"])] * len(frames) + [round(SHOW_FINDINGS_S * 1000)]
    args.out.parent.mkdir(parents=True, exist_ok=True)
    small[0].save(
        args.out, save_all=True, append_images=small[1:], duration=durations, loop=0, optimize=True
    )
    print(f"{args.out}: {len(small)} frames, {args.out.stat().st_size / 1e6:.1f} MB; {summary}")
    for f in result["findings"]:
        print(f"  {f['kind']:20} {f['position']}")


if __name__ == "__main__":
    main()
