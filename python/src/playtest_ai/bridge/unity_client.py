"""HTTP client for the Unity Editor bridge.

Server side: unity/Assets/PlaytestAI/Editor/Bridge/PlaytestBridgeServer.cs.

The bridge listens on 127.0.0.1 only. Endpoints:
    GET  /status    -> {"ready": bool, "playing": bool, "scene": str, "run_id": str | null}
    POST /playtest  -> body {"run_id", "bots", "duration_s", "bot_type", "seed", "time_scale",
                        "record_demos", "screenshots", "visual_bugs", "scene",
                        "inject_bugs"}; starts Play Mode.
                        503 = Editor still importing or compiling (normal right after it
                        starts): retried for `busy_retry_s`.
"""

from __future__ import annotations

import time
from typing import Any

import httpx

from playtest_ai.config import UNITY_BRIDGE_URL, data_dir


class UnityBridgeError(RuntimeError):
    pass


class UnityBridgeBusy(UnityBridgeError):
    """The Editor is up but importing/compiling; the request can be retried."""


class UnityBridgeUnreachable(UnityBridgeError):
    """Nothing listens on the bridge port (Editor closed, or reloading its domain)."""


class UnityBridgeConflict(UnityBridgeError):
    """409: a playtest is already running; `run_id` is that run's id ("" if not known yet)."""

    def __init__(self, message: str, run_id: str) -> None:
        super().__init__(message)
        self.run_id = run_id


def _finished(run_id: str) -> bool:
    """Its result is written and Unity is only leaving Play Mode: free in a moment."""
    return bool(run_id) and (data_dir() / "runs" / run_id / "run_complete.json").is_file()


class UnityClient:
    def __init__(
        self, base_url: str = UNITY_BRIDGE_URL, timeout: float = 5.0, busy_retry_s: float = 180.0
    ) -> None:
        # No keep-alive: Unity reloads its scripting domain when it enters Play Mode, which
        # closes the bridge's sockets; a pooled connection would then fail the next request.
        self._client = httpx.Client(
            base_url=base_url, timeout=timeout, limits=httpx.Limits(max_keepalive_connections=0)
        )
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
        time_scale: float = 0.0,
        record_demos: bool = False,
        screenshots: bool = False,
        visual_bugs: str = "planted",
        scene: str = "",
        inject_bugs: int = 0,
        goals: list[dict[str, Any]] | None = None,
        task: dict[str, Any] | None = None,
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
            "scene": scene,
            "inject_bugs": inject_bugs,
            "goals": goals or [],
            **(task or {}),  # around, goal_share, places, avoid, game_player
            # Unity refuses the run if it would record somewhere we do not look.
            "data_dir": str(data_dir().resolve()),
        }
        # Retried: 503 (Editor busy) and a lost reply. Entering Play Mode reloads Unity's domain,
        # which closes the bridge's sockets, so the 202 of an accepted run can be lost. Sending
        # again is safe: a 409 names the run in progress, and if it is ours it was accepted.
        deadline = time.monotonic() + self.busy_retry_s
        lost_reply = False
        while True:
            try:
                return self._request("POST", "/playtest", json=body)
            except UnityBridgeConflict as exc:
                if exc.run_id == run_id:
                    return {"accepted": True, "run_id": run_id}
                unknown = lost_reply and exc.run_id == ""
                if not (unknown or _finished(exc.run_id)) or time.monotonic() > deadline:
                    raise  # someone else's run (or out of time)
            except UnityBridgeBusy:
                if time.monotonic() > deadline:
                    raise
            except (httpx.ReadError, httpx.RemoteProtocolError):
                lost_reply = True
                if time.monotonic() > deadline:
                    raise
            except UnityBridgeUnreachable:
                # Right after a lost reply the listener is restarting (domain reload); otherwise
                # the Editor is simply not open: fail at once.
                if not lost_reply or time.monotonic() > deadline:
                    raise
            time.sleep(1.0)

    def _request(self, method: str, path: str, **kwargs: Any) -> dict[str, Any]:
        try:
            resp = self._client.request(method, path, **kwargs)
        except httpx.ConnectError as exc:
            raise UnityBridgeUnreachable(
                "Unity Editor bridge is not reachable. Open unity/ in Unity 6.3 and check "
                "the menu PlaytestAI > Bridge is enabled."
            ) from exc
        if resp.status_code == 503:
            raise UnityBridgeBusy(resp.text)
        if resp.status_code == 409:
            run_id = str(resp.json().get("run_id") or "")
            raise UnityBridgeConflict(f"Unity bridge {method} {path}: 409 {resp.text}", run_id)
        if resp.status_code >= 400:
            raise UnityBridgeError(f"Unity bridge {method} {path}: {resp.status_code} {resp.text}")
        return resp.json()
