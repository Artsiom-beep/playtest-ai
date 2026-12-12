"""HTTP client for the Unity Editor bridge.

Server side: unity/Assets/PlaytestAI/Editor/Bridge/PlaytestBridgeServer.cs.

The bridge listens on 127.0.0.1 only. Endpoints:
    GET  /status    -> {"ready": bool, "playing": bool, "scene": str, "run_id": str | null}
    POST /playtest  -> body {"run_id", "bots", "duration_s", "bot_type", "seed", "time_scale",
                        "record_demos", "screenshots", "visual_bugs"}; starts Play Mode.
                        503 = Editor still importing or compiling (normal right after it
                        starts): retried for `busy_retry_s`.
"""

from __future__ import annotations

import time
from typing import Any

import httpx

from playtest_ai.config import UNITY_BRIDGE_URL


class UnityBridgeError(RuntimeError):
    pass


class UnityBridgeBusy(UnityBridgeError):
    """The Editor is up but importing/compiling; the request can be retried."""


class UnityClient:
    def __init__(
        self, base_url: str = UNITY_BRIDGE_URL, timeout: float = 5.0, busy_retry_s: float = 180.0
    ) -> None:
        self._client = httpx.Client(base_url=base_url, timeout=timeout)
        self.busy_retry_s = busy_retry_s

    def status(self) -> dict[str, Any]:
        return self._request("GET", "/status")

    def start_playtest(
        self,
        run_id: str,
        bots: int,
        duration_s: float,
        bot_type: str = "random",
        seed: int = 0,
        time_scale: float = 1.0,
        record_demos: bool = False,
        screenshots: bool = False,
        visual_bugs: str = "planted",
    ) -> dict[str, Any]:
        body = {
            "run_id": run_id,
            "bots": bots,
            "duration_s": duration_s,
            "bot_type": bot_type,
            "seed": seed,
            "time_scale": time_scale,
            "record_demos": record_demos,
            "screenshots": screenshots,
            "visual_bugs": visual_bugs,
        }
        deadline = time.monotonic() + self.busy_retry_s
        while True:
            try:
                return self._request("POST", "/playtest", json=body)
            except UnityBridgeBusy:
                if time.monotonic() > deadline:
                    raise
                time.sleep(1.0)

    def _request(self, method: str, path: str, **kwargs: Any) -> dict[str, Any]:
        try:
            resp = self._client.request(method, path, **kwargs)
        except httpx.ConnectError as exc:
            raise UnityBridgeError(
                "Unity Editor bridge is not reachable. Open unity/ in Unity 6.3 and check "
                "the menu PlaytestAI > Bridge is enabled."
            ) from exc
        if resp.status_code == 503:
            raise UnityBridgeBusy(resp.text)
        if resp.status_code >= 400:
            raise UnityBridgeError(f"Unity bridge {method} {path}: {resp.status_code} {resp.text}")
        return resp.json()
