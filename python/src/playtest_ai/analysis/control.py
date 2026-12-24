"""Leave out what a character does while nobody controls it."""

from __future__ import annotations

import polars as pl

LOST = "control_lost"
# `respawn`: the playtest itself put the bot somewhere else, so it plays again.
BACK = ("control_back", "respawn")


def only_in_control(frames: pl.DataFrame, events: pl.DataFrame) -> pl.DataFrame:
    """Frames without the spans the game reported as out of control (dead, stunned, cutscene).

    A dead body that sinks through the swamp or lies still for ten seconds is not a hole in the
    floor and not a trap. Games say so with `PlaytestEvents.ControlLost` / `ControlBack`.
    """
    if events.is_empty() or frames.is_empty():
        return frames
    marks = events.filter(pl.col("name").is_in([LOST, *BACK]))
    if marks.filter(pl.col("name") == LOST).is_empty():
        return frames
    # The latest mark before each frame says whether the bot is in control.
    marks = marks.select(
        "bot_id", pl.col("t").alias("mark_t"), (pl.col("name") == LOST).alias("lost")
    ).sort("mark_t")
    return (
        frames.sort("t")
        .join_asof(
            marks,
            left_on="t",
            right_on="mark_t",
            by="bot_id",
            strategy="backward",
            check_sortedness=False,  # sorted above; polars cannot check it per bot
        )
        .filter(~pl.col("lost").fill_null(False))
        .drop("lost", "mark_t", strict=False)
        .sort(["bot_id", "t"])
    )
