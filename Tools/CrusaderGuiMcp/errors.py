"""Typed exception hierarchy for CrusaderGuiMcp."""
from __future__ import annotations

from typing import Any


class GuiMcpError(Exception):
    """Base error with machine-readable code and structured details."""

    code: str = "GUI_MCP_ERROR"

    def __init__(self, message: str, *, code: str | None = None, details: dict[str, Any] | None = None) -> None:
        super().__init__(message)
        self.message = message
        if code is not None:
            self.code = code
        self.details: dict[str, Any] = dict(details or {})

    def to_dict(self) -> dict[str, Any]:
        payload: dict[str, Any] = {
            "ok": False,
            "error": {
                "code": self.code,
                "message": self.message,
            },
        }
        if self.details:
            payload["error"]["details"] = self.details
        return payload


class ValidationError(GuiMcpError):
    code = "INVALID_ARGUMENT"


class AllowlistDeniedError(GuiMcpError):
    code = "ALLOWLIST_DENIED"


class WindowNotFoundError(GuiMcpError):
    code = "WINDOW_NOT_FOUND"


class WindowStateError(GuiMcpError):
    code = "WINDOW_STATE_INVALID"


class FocusPolicyError(GuiMcpError):
    code = "FOCUS_POLICY_VIOLATION"


class CoordinateError(GuiMcpError):
    code = "INVALID_COORDINATE"


class ShortcutError(GuiMcpError):
    code = "INVALID_SHORTCUT"


class BlockedShortcutError(ShortcutError):
    code = "SHORTCUT_BLOCKED"


class SafetyTrippedError(GuiMcpError):
    code = "KILL_SWITCH_ACTIVE"


class RateLimitError(GuiMcpError):
    code = "RATE_LIMIT_EXCEEDED"


class CaptureError(GuiMcpError):
    code = "CAPTURE_FAILED"


class PathPolicyError(GuiMcpError):
    code = "PATH_DENIED"
