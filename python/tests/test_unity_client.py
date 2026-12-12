"""UnityClient against a fake bridge (httpx.MockTransport): no Unity needed."""

from __future__ import annotations

import httpx
import pytest

from playtest_ai.bridge.unity_client import UnityBridgeBusy, UnityClient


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
