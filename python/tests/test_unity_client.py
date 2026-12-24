"""UnityClient against a fake bridge (httpx.MockTransport): no Unity needed."""

from __future__ import annotations

import json
from pathlib import Path

import httpx
import pytest

from playtest_ai.bridge.unity_client import (
    UnityBridgeBusy,
    UnityBridgeConflict,
    UnityBridgeUnreachable,
    UnityClient,
)


def _client(handler, busy_retry_s: float = 5.0) -> UnityClient:
    c = UnityClient(busy_retry_s=busy_retry_s)
    c._client = httpx.Client(base_url="http://bridge", transport=httpx.MockTransport(handler))
    return c


def test_start_playtest_retries_while_editor_is_busy(monkeypatch) -> None:
    monkeypatch.setattr("time.sleep", lambda s: None)
    calls = []

    def handler(request: httpx.Request) -> httpx.Response:
        calls.append(request)
        if len(calls) < 3:
            return httpx.Response(503, json={"error": "busy"})
        return httpx.Response(202, json={"accepted": True, "run_id": "r"})

    assert _client(handler).start_playtest("r", 4, 10)["accepted"] is True
    assert len(calls) == 3


def test_start_playtest_gives_up_after_retry_window(monkeypatch) -> None:
    monkeypatch.setattr("time.sleep", lambda s: None)
    with pytest.raises(UnityBridgeBusy):
        _client(lambda r: httpx.Response(503, json={}), busy_retry_s=0.0).start_playtest("r", 4, 10)


def test_lost_reply_of_an_accepted_playtest_is_not_an_error(monkeypatch) -> None:
    # Entering Play Mode reloads Unity's domain and closes the bridge's sockets: the 202 of an
    # accepted run can be lost. Sending again gets a 409 naming our run: that is a success.
    monkeypatch.setattr("time.sleep", lambda s: None)
    calls = []

    def handler(request: httpx.Request) -> httpx.Response:
        calls.append(request.url.path)
        if len(calls) == 1:
            raise httpx.ReadError("connection aborted", request=request)
        if len(calls) == 2:
            raise httpx.ConnectError("listener restarting", request=request)
        return httpx.Response(409, json={"error": "a playtest is already running", "run_id": "r"})

    assert _client(handler).start_playtest("r", 4, 10) == {"accepted": True, "run_id": "r"}
    assert len(calls) == 3


def test_lost_reply_of_a_request_that_never_arrived_is_sent_again(monkeypatch) -> None:
    monkeypatch.setattr("time.sleep", lambda s: None)
    calls = []

    def handler(request: httpx.Request) -> httpx.Response:
        calls.append(request.url.path)
        if len(calls) == 1:
            raise httpx.ReadError("connection aborted", request=request)
        return httpx.Response(202, json={"accepted": True, "run_id": "r"})

    assert _client(handler).start_playtest("r", 4, 10)["accepted"] is True
    assert len(calls) == 2


def test_someone_elses_run_is_a_conflict_and_a_closed_editor_fails_at_once(monkeypatch) -> None:
    monkeypatch.setattr("time.sleep", lambda s: None)
    other = _client(lambda r: httpx.Response(409, json={"error": "busy", "run_id": "other"}))
    with pytest.raises(UnityBridgeConflict):
        other.start_playtest("r", 4, 10)
    calls = []

    def closed(request: httpx.Request) -> httpx.Response:
        calls.append(request)
        raise httpx.ConnectError("refused", request=request)

    with pytest.raises(UnityBridgeUnreachable):
        _client(closed).start_playtest("r", 4, 10)
    assert len(calls) == 1


def test_a_run_that_just_finished_is_waited_for(monkeypatch, data_dir: Path) -> None:
    # The result file appears a moment before Unity leaves Play Mode: whoever starts the next run
    # right after reading it was told that the finished run is still going.
    monkeypatch.setattr("time.sleep", lambda s: None)
    done = data_dir / "runs" / "before"
    done.mkdir(parents=True)
    (done / "run_complete.json").write_text("{}", encoding="utf-8")
    calls = []

    def handler(request: httpx.Request) -> httpx.Response:
        calls.append(request)
        if len(calls) < 3:
            return httpx.Response(409, json={"error": "busy", "run_id": "before"})
        return httpx.Response(202, json={"accepted": True, "run_id": "r"})

    assert _client(handler).start_playtest("r", 4, 10)["accepted"] is True


def test_unity_is_told_where_runs_are_read_from(data_dir: Path) -> None:
    # A game outside this repository records into its own folder; without this check the client
    # would wait forever for a run that is written somewhere else.
    bodies = []

    def handler(r: httpx.Request) -> httpx.Response:
        bodies.append(json.loads(r.content))
        return httpx.Response(202, json={"accepted": True, "run_id": "r"})

    _client(handler).start_playtest("r", 4, 10)
    assert Path(bodies[0]["data_dir"]) == data_dir.resolve()
