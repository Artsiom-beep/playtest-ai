from __future__ import annotations

import polars as pl

from playtest_ai.analysis import find_fall_through, find_out_of_bounds


def _frames(path: list[tuple[float, float, float, bool]], bot_id: str = "b") -> pl.DataFrame:
    n = len(path)
    zero = [0.0] * n
    return pl.DataFrame(
        {
            "t": [0.1 * i for i in range(n)],
            "bot_id": [bot_id] * n,
            "x": [p[0] for p in path],
            "y": [p[1] for p in path],
            "z": [p[2] for p in path],
            "vx": zero,
            "vy": zero,
            "vz": zero,
            "grounded": [p[3] for p in path],
            "ix": zero,
            "iz": zero,
            "jump": zero,
            "fps": [60.0] * n,
        }
    )


def _corner_escape(bot_id: str) -> pl.DataFrame:
    """Real trace shape: run into the NE corner, climb, step over the wall, fall outside."""
    path = [(15 + 0.5 * k, 1.0, 15 + 0.5 * k, True) for k in range(10)]  # to (19.5, 19.5)
    path += [(19.6, 1.5 + 0.5 * k, 19.6, k == 4) for k in range(5)]  # wall-climb in the corner
    path += [(20.0 + 0.6 * k, 4.5 - 1.5 * k, 20.0 + 0.6 * k, False) for k in range(12)]  # falls out
    return _frames(path, bot_id)


def test_corner_escape_is_out_of_bounds_at_exit_point() -> None:
    frames = pl.concat([_corner_escape("a"), _corner_escape("b")])
    found = find_out_of_bounds(frames, half_size=20.0)
    assert len(found) == 1
    f = found[0]
    assert f.kind == "out_of_bounds" and f.occurrences == 2
    assert 19.0 <= f.position[0] <= 20.5 and 19.0 <= f.position[2] <= 20.5


def test_escape_is_not_reported_as_fall_through_too() -> None:
    # The bot fell because it left the level, not through a hole in the floor.
    assert find_fall_through(_corner_escape("a"), kill_y=-10.0) == []


def test_bot_inside_the_arena_is_not_out_of_bounds() -> None:
    path = [(-19.4 + 0.5 * k, 1.0, 19.4, True) for k in range(60)]  # walks along the north wall
    assert find_out_of_bounds(_frames(path), half_size=20.0) == []


def test_fall_through_of_a_jumping_bot_is_reported_at_the_hole() -> None:
    # RL explorers jump all the time: last ground contact 8 m before the hole at x = 10.
    path = [(-2.0 + 0.5 * k, 1.0, 0.0, True) for k in range(5)]  # last contact at x = 0
    path += [(0.5 + 0.8 * k, 1.5 + 0.3 * k - 0.05 * k * k, 0.0, False) for k in range(12)]
    path += [(10.0, -0.5 - 1.5 * k, 0.0, False) for k in range(10)]  # through the hole
    found = find_fall_through(_frames(path), kill_y=-10.0)
    assert len(found) == 1
    assert abs(found[0].position[0] - 10.0) < 1.0


def test_free_fall_below_kill_y_is_not_a_physics_anomaly() -> None:
    import polars as pl

    from playtest_ai.analysis import find_physics_anomalies

    # Two bots walk normally, then fall through a hole and keep accelerating below kill_y.
    def bot(bot_id: str) -> pl.DataFrame:
        path = [(-10.0 + 0.5 * (k % 40), 1.0, float(k // 40), True) for k in range(400)]
        path += [(5.0, 1.0 - 0.5 * k * k, 0.0, False) for k in range(1, 40)]
        df = _frames(path, bot_id)
        vy = [0.0] * 400 + [-10.0 * k for k in range(1, 40)]
        return df.with_columns(pl.Series("vy", vy))

    frames = pl.concat([bot("a"), bot("b")])
    events = pl.DataFrame(
        {"t": [], "bot_id": [], "name": []},
        schema={"t": pl.Float64, "bot_id": pl.Utf8, "name": pl.Utf8},
    )
    found = find_physics_anomalies(frames, events, contamination=0.05, kill_y=-10.0)
    assert all(f.position[1] >= -10.0 for f in found)


def test_normal_jumping_is_not_a_physics_anomaly() -> None:
    """IsolationForest with a fixed `contamination` always flags its top 0.2% of frames, so a
    jumpy but perfectly normal bot (the RL explorer) produced up to 7 'anomalies' per run.
    Findings now need an absolute score (>= 0.79): real bugs scored >= 0.81 in every benchmark
    run, false ones <= 0.77."""
    import math

    import polars as pl

    from playtest_ai.analysis import find_physics_anomalies

    def bot(bot_id: str, phase: float) -> pl.DataFrame:
        path, vy = [], []
        for k in range(1200):  # 120 s at 10 Hz: walk in a circle, jump every 1.2 s
            t = 0.1 * k
            hop = (t + phase) % 1.2
            y = 1.0 + max(0.0, 6.0 * hop - 4.9 * hop * hop)
            a = 0.5 * t + phase
            path.append((10 * math.cos(a), y, 10 * math.sin(a), y <= 1.0))
            vy.append(6.0 - 9.8 * hop if y > 1.0 else 0.0)
        return _frames(path, bot_id).with_columns(pl.Series("vy", vy))

    frames = pl.concat([bot("a", 0.0), bot("b", 0.4), bot("c", 0.8)])
    events = pl.DataFrame(
        {"t": [], "bot_id": [], "name": []},
        schema={"t": pl.Float64, "bot_id": pl.Utf8, "name": pl.Utf8},
    )
    assert find_physics_anomalies(frames, events, kill_y=-10.0) == []


def test_drifting_under_the_floor_after_a_hole_is_not_out_of_bounds() -> None:
    # Fell through a hole at x = -15 and drifted past the wall plane 25 m under the floor.
    path = [(-12.0 - 0.5 * k, 1.0, 5.0, True) for k in range(6)]  # walks into the hole
    path += [(-15.0 - 0.6 * k, -1.0 - 2.5 * k, 5.0, False) for k in range(12)]  # x: -15 -> -21.6
    assert find_out_of_bounds(_frames(path), half_size=20.0) == []
    assert len(find_fall_through(_frames(path), kill_y=-10.0)) == 1
