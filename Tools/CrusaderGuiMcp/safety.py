"""Safety rate-limiter and multi-channel kill-switch for CrusaderGuiMcp."""
from __future__ import annotations

from collections import deque
from dataclasses import dataclass
import os
from pathlib import Path
import tempfile
import threading
import time
from typing import Any, Callable, Mapping

from .errors import RateLimitError, SafetyTrippedError, ValidationError

DEFAULT_KILL_SWITCH_ENV = "CRUSADER_GUI_MCP_KILL_SWITCH"
DEFAULT_KILL_SWITCH_FILENAME = "crusader_gui_mcp.kill"
_TRUTHY_ENV = frozenset({"1", "true", "yes", "on", "engaged", "stop"})


@dataclass(frozen=True)
class SafetyConfig:
    max_actions_per_window: int = 30
    rate_window_seconds: float = 10.0
    max_session_actions: int | None = None
    kill_switch_env: str = DEFAULT_KILL_SWITCH_ENV
    kill_switch_file: Path | None = None

    def __post_init__(self) -> None:
        if self.max_actions_per_window <= 0:
            raise ValidationError("max_actions_per_window must be > 0")
        if self.rate_window_seconds <= 0:
            raise ValidationError("rate_window_seconds must be > 0")
        if self.max_session_actions is not None and self.max_session_actions <= 0:
            raise ValidationError("max_session_actions must be > 0 when set")


def default_kill_switch_file() -> Path:
    return Path(tempfile.gettempdir()) / DEFAULT_KILL_SWITCH_FILENAME


class SafetyGuard:
    """Thread-safe input rate limiter and fail-closed kill-switch."""

    def __init__(
        self,
        config: SafetyConfig | None = None,
        *,
        clock: Callable[[], float] | None = None,
        env: Mapping[str, str] | None = None,
    ) -> None:
        if config is None:
            config = SafetyConfig(kill_switch_file=default_kill_switch_file())
        self._config = config
        self._clock = clock or time.monotonic
        self._env = os.environ if env is None else env
        self._lock = threading.Lock()
        self._timestamps: deque[float] = deque()
        self._total_actions: int = 0
        self._manual_kill: bool = False
        self._manual_kill_reason: str | None = None

    @property
    def config(self) -> SafetyConfig:
        return self._config

    def _active_kill_sources(self) -> list[dict[str, str]]:
        sources: list[dict[str, str]] = []
        if self._manual_kill:
            sources.append({
                "source": "in_memory",
                "reason": self._manual_kill_reason or "Engaged in memory",
            })
        if self._config.kill_switch_env:
            raw = self._env.get(self._config.kill_switch_env, "")
            if raw.strip().lower() in _TRUTHY_ENV:
                sources.append({
                    "source": "env",
                    "variable": self._config.kill_switch_env,
                    "reason": f"Environment variable {self._config.kill_switch_env} is active",
                })
        if self._config.kill_switch_file is not None:
            try:
                if self._config.kill_switch_file.exists():
                    sources.append({
                        "source": "file",
                        "path": str(self._config.kill_switch_file),
                        "reason": f"Kill-switch sentinel file exists at {self._config.kill_switch_file}",
                    })
            except OSError as exc:
                sources.append({
                    "source": "file_error",
                    "path": str(self._config.kill_switch_file),
                    "reason": f"Failed to stat kill-switch sentinel file (fail-closed): {exc}",
                })
        return sources

    def check_kill_switch(self) -> None:
        """Raise SafetyTrippedError if any kill-switch channel is engaged."""
        with self._lock:
            sources = self._active_kill_sources()
        if sources:
            summary = "; ".join(item["reason"] for item in sources)
            raise SafetyTrippedError(
                f"Input blocked by kill-switch: {summary}",
                details={"triggers": sources},
            )

    def acquire_action_slot(self, action_name: str) -> dict[str, Any]:
        """Enforce kill-switch, session cap, and sliding-window rate limit."""
        with self._lock:
            sources = self._active_kill_sources()
            if sources:
                summary = "; ".join(item["reason"] for item in sources)
                raise SafetyTrippedError(
                    f"Action '{action_name}' blocked by kill-switch: {summary}",
                    details={"action": action_name, "triggers": sources},
                )

            if (
                self._config.max_session_actions is not None
                and self._total_actions >= self._config.max_session_actions
            ):
                raise RateLimitError(
                    f"Session input action cap reached ({self._config.max_session_actions}).",
                    details={
                        "action": action_name,
                        "total_actions": self._total_actions,
                        "max_session_actions": self._config.max_session_actions,
                    },
                )

            now = float(self._clock())
            cutoff = now - self._config.rate_window_seconds
            while self._timestamps and self._timestamps[0] <= cutoff:
                self._timestamps.popleft()

            if len(self._timestamps) >= self._config.max_actions_per_window:
                retry_after = max(0.0, (self._timestamps[0] + self._config.rate_window_seconds) - now)
                raise RateLimitError(
                    f"Rate limit exceeded for '{action_name}': "
                    f"{self._config.max_actions_per_window} actions per {self._config.rate_window_seconds:g}s.",
                    details={
                        "action": action_name,
                        "max_actions_per_window": self._config.max_actions_per_window,
                        "rate_window_seconds": self._config.rate_window_seconds,
                        "retry_after_seconds": round(retry_after, 3),
                    },
                )

            self._timestamps.append(now)
            self._total_actions += 1
            remaining = self._config.max_actions_per_window - len(self._timestamps)
            return {
                "remaining_in_window": remaining,
                "total_session_actions": self._total_actions,
            }

    def engage_kill_switch(self, reason: str = "Emergency stop engaged") -> None:
        with self._lock:
            self._manual_kill = True
            self._manual_kill_reason = reason

    def reset_in_memory_kill_switch(self) -> None:
        """Clear only the in-memory flag; external env/file switches remain authoritative."""
        with self._lock:
            self._manual_kill = False
            self._manual_kill_reason = None

    def status(self) -> dict[str, Any]:
        with self._lock:
            now = float(self._clock())
            cutoff = now - self._config.rate_window_seconds
            while self._timestamps and self._timestamps[0] <= cutoff:
                self._timestamps.popleft()
            sources = self._active_kill_sources()
            return {
                "kill_switch_engaged": bool(sources),
                "kill_switch_triggers": sources,
                "kill_switch_env": self._config.kill_switch_env,
                "kill_switch_file": str(self._config.kill_switch_file) if self._config.kill_switch_file else None,
                "rate_limit": {
                    "max_actions_per_window": self._config.max_actions_per_window,
                    "rate_window_seconds": self._config.rate_window_seconds,
                    "used_in_window": len(self._timestamps),
                    "remaining_in_window": self._config.max_actions_per_window - len(self._timestamps),
                },
                "total_session_actions": self._total_actions,
                "max_session_actions": self._config.max_session_actions,
            }
