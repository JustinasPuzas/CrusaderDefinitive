"""Zero-dependency MCP stdio JSON-RPC 2.0 server for CrusaderGuiMcp."""
from __future__ import annotations

import argparse
import json
import math
from pathlib import Path
import sys
from typing import Any, BinaryIO

if __package__ in (None, ""):
    sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
    from Tools.CrusaderGuiMcp.allowlist import WindowAllowlist
    from Tools.CrusaderGuiMcp.errors import GuiMcpError, ValidationError
    from Tools.CrusaderGuiMcp.models import AllowlistRule
    from Tools.CrusaderGuiMcp.safety import SafetyConfig, SafetyGuard, default_kill_switch_file
    from Tools.CrusaderGuiMcp.service import CrusaderGuiService, default_screenshot_dir
    from Tools.CrusaderGuiMcp.win32_backend import Win32WindowBackend
else:
    from .allowlist import WindowAllowlist
    from .errors import GuiMcpError, ValidationError
    from .models import AllowlistRule
    from .safety import SafetyConfig, SafetyGuard, default_kill_switch_file
    from .service import CrusaderGuiService, default_screenshot_dir
    from .win32_backend import Win32WindowBackend

SERVER_NAME = "crusader-gui-mcp"
SERVER_VERSION = "1.5.0"
SUPPORTED_PROTOCOL_VERSIONS = ("2025-06-18", "2025-03-26", "2024-11-05")
DEFAULT_PROTOCOL_VERSION = "2025-03-26"

MAX_MESSAGE_BYTES = 10 * 1024 * 1024
MAX_HEADER_LINE_BYTES = 8192
MAX_HEADER_COUNT = 64
MAX_JSON_INT_DIGITS = 1000
MAX_JSON_FLOAT_CHARS = 1000


def _parse_bounded_int(raw_digits: str) -> int:
    """Enforce a product-side JSON integer length bound independent of CPython's int_max_str_digits setting."""
    stripped = raw_digits[1:] if raw_digits.startswith("-") else raw_digits
    if len(stripped) > MAX_JSON_INT_DIGITS:
        raise ValueError(
            f"JSON integer exceeds maximum supported length of {MAX_JSON_INT_DIGITS} digits"
        )
    return int(raw_digits)


def _parse_bounded_float(raw_num: str) -> float:
    """Enforce a product-side JSON float token length and finiteness bound."""
    if len(raw_num) > MAX_JSON_FLOAT_CHARS:
        raise ValueError(
            f"JSON number exceeds maximum supported length of {MAX_JSON_FLOAT_CHARS} characters"
        )
    val = float(raw_num)
    if not math.isfinite(val):
        raise ValueError("JSON float is out of finite range")
    return val

_WINDOW_ID_SCHEMA = {
    "oneOf": [
        {"type": "string", "minLength": 1},
        {"type": "integer", "minimum": 1},
    ],
    "description": "Allowlisted window handle ID from list_game_windows ('hwnd:0x...:pid:...') or positive HWND.",
}

_COORDINATE_SPACE_SCHEMA = {
    "type": "string",
    "enum": ["client_px", "logical_px", "normalized"],
    "default": "client_px",
    "description": "Coordinate unit: physical client pixels, DPI-scaled logical pixels, or normalized [0.0..1.0].",
}

_FOCUS_POLICY_SCHEMA = {
    "type": "string",
    "enum": ["background_message_only", "verify_allowlisted"],
    "default": "background_message_only",
    "description": "Focus verification policy. Both modes deliver strictly HWND-bound Win32 window messages (never global SendInput and never focus-stealing): 'background_message_only' delivers directly to verified HWND/focused child without requiring foreground; 'verify_allowlisted' additionally verifies the allowlisted window is foreground, unobstructed, and free of capture/menu/modifier conflicts before posting.",
}

_MOUSE_BUTTON_SCHEMA = {
    "type": "string",
    "enum": ["left", "right", "middle"],
    "default": "left",
}

TOOL_DEFINITIONS: tuple[dict[str, Any], ...] = (
    {
        "name": "list_game_windows",
        "description": "List ONLY allowlisted Crusader DE (verified running EXE + Steam install + native DLL SHA-256, or pinned --game-exe), Crusader Mod Loader browser & native picker windows (attested live by kernel-TCP-verified ModLoader/app.py), and explicit test harness windows, plus any unsupported Mod Loader fallback notices.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "include_minimized": {
                    "type": "boolean",
                    "default": True,
                    "description": "Include minimized allowlisted windows in the listing.",
                },
            },
            "additionalProperties": False,
        },
        "annotations": {"readOnlyHint": True, "destructiveHint": False, "idempotentHint": True, "openWorldHint": False},
    },
    {
        "name": "get_window_info",
        "description": "Return live geometry, DPI scale, foreground/minimized state, and monitor info for a single allowlisted window. Hard-rejects any non-allowlisted HWND.",
        "inputSchema": {
            "type": "object",
            "properties": {"window_id": _WINDOW_ID_SCHEMA},
            "required": ["window_id"],
            "additionalProperties": False,
        },
        "annotations": {"readOnlyHint": True, "destructiveHint": False, "idempotentHint": True, "openWorldHint": False},
    },
    {
        "name": "capture_screenshot",
        "description": "Capture the client area or a cropped region of an allowlisted window into a PNG file confined inside --screenshot-dir with kernel-pinned directories. Uses strictly window-scoped PrintWindow (PW_RENDERFULLCONTENT) with window-scoped Windows Graphics Capture (WGC) fallback; never reads the desktop DC or changes focus, and discards frames if window geometry or DPI changes during capture.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "window_id": _WINDOW_ID_SCHEMA,
                "region": {
                    "type": "object",
                    "description": "Optional crop rectangle within the client area.",
                    "properties": {
                        "x": {"type": "number"},
                        "y": {"type": "number"},
                        "width": {"type": "number"},
                        "height": {"type": "number"},
                    },
                    "required": ["x", "y", "width", "height"],
                    "additionalProperties": False,
                },
                "coordinate_space": _COORDINATE_SPACE_SCHEMA,
                "filename": {
                    "type": "string",
                    "description": "Optional safe PNG filename placed inside the configured screenshot directory.",
                },
                "output_path": {
                    "type": "string",
                    "description": "Optional .png path confined inside the configured screenshot directory.",
                },
                "capture_mode": {
                    "type": "string",
                    "enum": ["auto", "print_window", "wgc"],
                    "default": "auto",
                    "description": "Window-scoped capture mode: 'auto' tries PrintWindow then WGC; 'print_window' uses PrintWindow only; 'wgc' uses Windows Graphics Capture only.",
                },
            },
            "required": ["window_id"],
            "additionalProperties": False,
        },
        "annotations": {"readOnlyHint": False, "destructiveHint": False, "idempotentHint": False, "openWorldHint": False},
    },
    {
        "name": "click",
        "description": "Click at window-client coordinates inside an allowlisted window.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "window_id": _WINDOW_ID_SCHEMA,
                "x": {"type": "number"},
                "y": {"type": "number"},
                "coordinate_space": _COORDINATE_SPACE_SCHEMA,
                "button": _MOUSE_BUTTON_SCHEMA,
                "hold_ms": {"type": "integer", "minimum": 0, "maximum": 5000, "default": 25},
                "focus_policy": _FOCUS_POLICY_SCHEMA,
            },
            "required": ["window_id", "x", "y"],
            "additionalProperties": False,
        },
        "annotations": {"readOnlyHint": False, "destructiveHint": False, "idempotentHint": False, "openWorldHint": False},
    },
    {
        "name": "double_click",
        "description": "Double-click at window-client coordinates inside an allowlisted window with live target revalidation on both clicks.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "window_id": _WINDOW_ID_SCHEMA,
                "x": {"type": "number"},
                "y": {"type": "number"},
                "coordinate_space": _COORDINATE_SPACE_SCHEMA,
                "button": _MOUSE_BUTTON_SCHEMA,
                "interval_ms": {"type": "integer", "minimum": 0, "maximum": 1000, "default": 60},
                "hold_ms": {"type": "integer", "minimum": 0, "maximum": 2000, "default": 20},
                "focus_policy": _FOCUS_POLICY_SCHEMA,
            },
            "required": ["window_id", "x", "y"],
            "additionalProperties": False,
        },
        "annotations": {"readOnlyHint": False, "destructiveHint": False, "idempotentHint": False, "openWorldHint": False},
    },
    {
        "name": "right_click",
        "description": "Right-click at window-client coordinates inside an allowlisted window.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "window_id": _WINDOW_ID_SCHEMA,
                "x": {"type": "number"},
                "y": {"type": "number"},
                "coordinate_space": _COORDINATE_SPACE_SCHEMA,
                "hold_ms": {"type": "integer", "minimum": 0, "maximum": 5000, "default": 25},
                "focus_policy": _FOCUS_POLICY_SCHEMA,
            },
            "required": ["window_id", "x", "y"],
            "additionalProperties": False,
        },
        "annotations": {"readOnlyHint": False, "destructiveHint": False, "idempotentHint": False, "openWorldHint": False},
    },
    {
        "name": "move_mouse",
        "description": "Deliver a strictly HWND-bound window-scoped WM_MOUSEMOVE hover event at window-client coordinates inside an allowlisted window without moving the global OS cursor (GetCursorPos is unchanged; system_cursor_moved is false).",
        "inputSchema": {
            "type": "object",
            "properties": {
                "window_id": _WINDOW_ID_SCHEMA,
                "x": {"type": "number"},
                "y": {"type": "number"},
                "coordinate_space": _COORDINATE_SPACE_SCHEMA,
                "focus_policy": _FOCUS_POLICY_SCHEMA,
            },
            "required": ["window_id", "x", "y"],
            "additionalProperties": False,
        },
        "annotations": {"readOnlyHint": False, "destructiveHint": False, "idempotentHint": True, "openWorldHint": False},
    },
    {
        "name": "drag",
        "description": "Drag between two window-client points inside an allowlisted window with live geometry, hit-target, focus-loss, and kill-switch checks on every step.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "window_id": _WINDOW_ID_SCHEMA,
                "start_x": {"type": "number"},
                "start_y": {"type": "number"},
                "end_x": {"type": "number"},
                "end_y": {"type": "number"},
                "coordinate_space": _COORDINATE_SPACE_SCHEMA,
                "button": _MOUSE_BUTTON_SCHEMA,
                "steps": {"type": "integer", "minimum": 1, "maximum": 200, "default": 12},
                "duration_ms": {"type": "integer", "minimum": 0, "maximum": 10000, "default": 200},
                "hold_ms": {"type": "integer", "minimum": 0, "maximum": 5000, "default": 30},
                "focus_policy": _FOCUS_POLICY_SCHEMA,
            },
            "required": ["window_id", "start_x", "start_y", "end_x", "end_y"],
            "additionalProperties": False,
        },
        "annotations": {"readOnlyHint": False, "destructiveHint": False, "idempotentHint": False, "openWorldHint": False},
    },
    {
        "name": "scroll",
        "description": "Scroll mouse wheel detents (positive=up/right, negative=down/left) at window-client coordinates or window center.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "window_id": _WINDOW_ID_SCHEMA,
                "delta": {
                    "anyOf": [
                        {"type": "integer", "minimum": -50, "maximum": -1},
                        {"type": "integer", "minimum": 1, "maximum": 50},
                    ],
                    "description": "Non-zero integer wheel detent count (-50..-1 or 1..50).",
                },
                "x": {"type": "number"},
                "y": {"type": "number"},
                "coordinate_space": _COORDINATE_SPACE_SCHEMA,
                "horizontal": {"type": "boolean", "default": False},
                "focus_policy": _FOCUS_POLICY_SCHEMA,
            },
            "required": ["window_id", "delta"],
            "additionalProperties": False,
        },
        "annotations": {"readOnlyHint": False, "destructiveHint": False, "idempotentHint": False, "openWorldHint": False},
    },
    {
        "name": "press_key",
        "description": "Press and release a single key (e.g. 'F8', 'Escape', 'Up', '1', 'Enter') on an allowlisted window.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "window_id": _WINDOW_ID_SCHEMA,
                "key": {"type": "string", "minLength": 1},
                "hold_ms": {"type": "integer", "minimum": 0, "maximum": 5000, "default": 40},
                "repeat": {"type": "integer", "minimum": 1, "maximum": 20, "default": 1},
                "interval_ms": {"type": "integer", "minimum": 0, "maximum": 2000, "default": 40},
                "focus_policy": _FOCUS_POLICY_SCHEMA,
            },
            "required": ["window_id", "key"],
            "additionalProperties": False,
        },
        "annotations": {"readOnlyHint": False, "destructiveHint": False, "idempotentHint": False, "openWorldHint": False},
    },
    {
        "name": "hotkey",
        "description": "Send a shortcut key or modifier chord (e.g. 'F8', 'Escape', 'Ctrl+S', 'Alt+A', 'Ctrl+Shift+S') strictly bound to the allowlisted window/thread without global SendInput. Single keys use PostMessageW; zero-clipboard Win32 Edit control chords ('Ctrl+A' -> EM_SETSEL, 'Ctrl+Z' -> EM_UNDO) send a single control message (omit hold_ms/step_delay_ms); all other modifier chords use target-thread-scoped AttachThreadInput + SetKeyboardState + PostMessageW (respecting hold_ms/step_delay_ms with per-step live revalidation and zero cross-process leakage). OS-escape chords (Alt+Tab, Ctrl+Alt+Delete, Win+*) are blocked with SHORTCUT_BLOCKED.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "window_id": _WINDOW_ID_SCHEMA,
                "keys": {
                    "oneOf": [
                        {"type": "string", "minLength": 1},
                        {"type": "array", "items": {"type": "string", "minLength": 1}, "minItems": 1, "maxItems": 5},
                    ],
                },
                "hold_ms": {
                    "type": "integer",
                    "minimum": 0,
                    "maximum": 5000,
                    "description": "Hold duration in ms for keydown/keyup sequences (default 45). Do not pass for single-message Win32 Edit control commands (Ctrl+A / Ctrl+Z).",
                },
                "step_delay_ms": {
                    "type": "integer",
                    "minimum": 0,
                    "maximum": 1000,
                    "description": "Delay in ms between modifier/key steps (default 15). Do not pass for single-message Win32 Edit control commands (Ctrl+A / Ctrl+Z).",
                },
                "focus_policy": _FOCUS_POLICY_SCHEMA,
            },
            "required": ["window_id", "keys"],
            "additionalProperties": False,
        },
        "annotations": {"readOnlyHint": False, "destructiveHint": False, "idempotentHint": False, "openWorldHint": False},
    },
    {
        "name": "type_text",
        "description": "Type Unicode text (including supplementary UTF-16 characters) into an allowlisted window with configurable per-character delay.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "window_id": _WINDOW_ID_SCHEMA,
                "text": {"type": "string", "minLength": 1, "maxLength": 1000},
                "interval_ms": {"type": "integer", "minimum": 0, "maximum": 500, "default": 15},
                "press_enter": {"type": "boolean", "default": False},
                "focus_policy": _FOCUS_POLICY_SCHEMA,
            },
            "required": ["window_id", "text"],
            "additionalProperties": False,
        },
        "annotations": {"readOnlyHint": False, "destructiveHint": False, "idempotentHint": False, "openWorldHint": False},
    },
    {
        "name": "get_safety_status",
        "description": "Inspect current kill-switch state, rate-limit budget, active allowlist rules, and screenshot directory.",
        "inputSchema": {
            "type": "object",
            "properties": {},
            "additionalProperties": False,
        },
        "annotations": {"readOnlyHint": True, "destructiveHint": False, "idempotentHint": True, "openWorldHint": False},
    },
)

_TOOL_SCHEMAS: dict[str, dict[str, Any]] = {tool["name"]: tool for tool in TOOL_DEFINITIONS}


def _validate_object_schema(schema: dict[str, Any], value: dict[str, Any], *, context: str) -> None:
    props = schema.get("properties", {})
    if schema.get("additionalProperties") is False:
        unknown = sorted(set(value.keys()) - set(props.keys()))
        if unknown:
            raise ValidationError(
                f"Unexpected argument(s) for '{context}': {', '.join(unknown)}",
                details={"context": context, "unknown_arguments": unknown},
            )
    missing = [req for req in schema.get("required", []) if req not in value]
    if missing:
        raise ValidationError(
            f"Missing required argument(s) for '{context}': {', '.join(missing)}",
            details={"context": context, "missing_arguments": missing},
        )
    for key, sub_schema in props.items():
        if key not in value:
            continue
        sub_val = value[key]
        if sub_val is None:
            raise ValidationError(
                f"Argument '{context}.{key}' must not be null",
                details={"context": context, "argument": key},
            )
        if sub_schema.get("type") == "object":
            if not isinstance(sub_val, dict):
                raise ValidationError(f"'{context}.{key}' must be a JSON object")
            _validate_object_schema(sub_schema, sub_val, context=f"{context}.{key}")


class McpServer:
    """JSON-RPC 2.0 MCP server dispatching strictly validated tool calls to CrusaderGuiService."""

    def __init__(self, service: CrusaderGuiService) -> None:
        self._service = service
        self._dispatch: dict[str, Any] = {
            "list_game_windows": service.list_game_windows,
            "get_window_info": service.get_window_info,
            "capture_screenshot": service.capture_screenshot,
            "click": service.click,
            "double_click": service.double_click,
            "right_click": service.right_click,
            "move_mouse": service.move_mouse,
            "drag": service.drag,
            "scroll": service.scroll,
            "press_key": service.press_key,
            "hotkey": service.hotkey,
            "type_text": service.type_text,
            "get_safety_status": service.get_safety_status,
        }

    def _validate_tool_arguments(self, tool_name: str, args: object) -> dict[str, Any]:
        if args is None:
            parsed: dict[str, Any] = {}
        elif isinstance(args, dict):
            parsed = dict(args)
        else:
            raise ValidationError("'arguments' must be a JSON object")

        schema = _TOOL_SCHEMAS[tool_name]["inputSchema"]
        _validate_object_schema(schema, parsed, context=tool_name)
        return parsed

    def call_tool(self, tool_name: str, arguments: object) -> dict[str, Any]:
        if tool_name not in self._dispatch:
            raise KeyError(tool_name)
        try:
            validated = self._validate_tool_arguments(tool_name, arguments)
            payload = self._dispatch[tool_name](**validated)
            return {
                "content": [{"type": "text", "text": json.dumps(payload, indent=2)}],
                "isError": False,
            }
        except GuiMcpError as exc:
            return {
                "content": [{"type": "text", "text": json.dumps(exc.to_dict(), indent=2, ensure_ascii=True)}],
                "isError": True,
            }
        except (UnicodeError, OverflowError, ValueError) as exc:
            err = ValidationError(f"Invalid argument value: {exc}")
            return {
                "content": [{"type": "text", "text": json.dumps(err.to_dict(), indent=2, ensure_ascii=True)}],
                "isError": True,
            }
        except OSError as exc:
            err = GuiMcpError(f"Win32 backend error: {exc}", code="BACKEND_OS_ERROR")
            return {
                "content": [{"type": "text", "text": json.dumps(err.to_dict(), indent=2, ensure_ascii=True)}],
                "isError": True,
            }

    def handle_message(self, message: object) -> dict[str, Any] | None:
        if not isinstance(message, dict) or message.get("jsonrpc") != "2.0":
            return {
                "jsonrpc": "2.0",
                "id": None,
                "error": {"code": -32600, "message": "Invalid JSON-RPC 2.0 request"},
            }

        has_id = "id" in message
        msg_id = message.get("id")
        method = message.get("method")
        params = message.get("params")

        if not isinstance(method, str) or not method:
            if not has_id:
                return None
            return {
                "jsonrpc": "2.0",
                "id": msg_id if isinstance(msg_id, (str, int)) and not isinstance(msg_id, bool) else None,
                "error": {"code": -32600, "message": "Missing or invalid 'method'"},
            }

        # Notifications MUST NOT include an 'id' and MUST NOT trigger request-only tool methods.
        if method == "notifications/initialized" or method.startswith("notifications/"):
            if has_id:
                return {
                    "jsonrpc": "2.0",
                    "id": msg_id if isinstance(msg_id, (str, int)) and not isinstance(msg_id, bool) else None,
                    "error": {"code": -32600, "message": f"Notification method '{method}' must not include 'id'"},
                }
            return None

        # Per MCP JSON-RPC 2.0 specification, all request methods require a non-null string/integer 'id'.
        if not has_id:
            # One-way notification for a request-only method: reject with zero side effects and no null-ID reply.
            return None
        if msg_id is None or isinstance(msg_id, bool) or not isinstance(msg_id, (str, int)):
            return {
                "jsonrpc": "2.0",
                "id": None,
                "error": {
                    "code": -32600,
                    "message": "MCP request 'id' must be a non-null string or integer",
                },
            }

        if params is None:
            params = {}
        elif not isinstance(params, dict):
            return {
                "jsonrpc": "2.0",
                "id": msg_id,
                "error": {"code": -32602, "message": "'params' must be a JSON object"},
            }

        if method == "initialize":
            requested = params.get("protocolVersion")
            negotiated = (
                requested
                if isinstance(requested, str) and requested in SUPPORTED_PROTOCOL_VERSIONS
                else DEFAULT_PROTOCOL_VERSION
            )
            return {
                "jsonrpc": "2.0",
                "id": msg_id,
                "result": {
                    "protocolVersion": negotiated,
                    "capabilities": {"tools": {"listChanged": False}},
                    "serverInfo": {"name": SERVER_NAME, "version": SERVER_VERSION},
                    "instructions": (
                        "CrusaderGuiMcp enforces a strict executable-hash and live TCP-attested HWND allowlist (Stronghold Crusader Definitive Edition, "
                        "active Crusader Mod Loader browser & picker sessions attested via read-only loopback endpoints, and explicitly marked test harness windows). "
                        "All input delivery and cleanup are strictly HWND-bound (never global SendInput); unsupported modifier chords fail closed with MODIFIER_CHORD_UNSUPPORTED."
                    ),
                },
            }

        if method == "ping":
            return {"jsonrpc": "2.0", "id": msg_id, "result": {}}

        if method == "tools/list":
            return {
                "jsonrpc": "2.0",
                "id": msg_id,
                "result": {"tools": list(TOOL_DEFINITIONS)},
            }

        if method == "tools/call":
            if not isinstance(params.get("name"), str) or not params["name"]:
                return {
                    "jsonrpc": "2.0",
                    "id": msg_id,
                    "error": {"code": -32602, "message": "tools/call requires non-empty string 'name'"},
                }
            tool_name = params["name"]
            arguments = params.get("arguments", {})
            try:
                result = self.call_tool(tool_name, arguments)
            except KeyError:
                return {
                    "jsonrpc": "2.0",
                    "id": msg_id,
                    "error": {"code": -32601, "message": f"Unknown tool '{tool_name}'"},
                }
            return {"jsonrpc": "2.0", "id": msg_id, "result": result}

        return {
            "jsonrpc": "2.0",
            "id": msg_id,
            "error": {"code": -32601, "message": f"Method not found: '{method}'"},
        }


class _FramingError(Exception):
    def __init__(self, message: str, *, code: int = -32700, framing: str = "jsonl", fatal: bool = False) -> None:
        super().__init__(message)
        self.code = code
        self.framing = framing
        self.fatal = fatal


def _drain_line_remainder(stream: BinaryIO, *, max_drain: int, framing: str) -> None:
    drained = 0
    while drained < max_drain:
        chunk = stream.readline(min(65536, max_drain - drained))
        if not chunk:
            return
        drained += len(chunk)
        if chunk.endswith(b"\n"):
            return
    raise _FramingError(
        "Oversized unterminated message line exceeded maximum drain bound.",
        code=-32600,
        framing=framing,
        fatal=True,
    )


def _readline_bounded(stream: BinaryIO, max_bytes: int, *, framing: str) -> bytes | None:
    line = stream.readline(max_bytes + 1)
    if not line:
        return None
    if len(line) > max_bytes:
        if not line.endswith(b"\n"):
            _drain_line_remainder(stream, max_drain=max(65536, max_bytes * 4), framing=framing)
        raise _FramingError(
            f"Incoming stdio line exceeded maximum allowed size ({max_bytes} bytes).",
            code=-32600,
            framing=framing,
            fatal=False,
        )
    return line


def _drain_exact(stream: BinaryIO, count: int) -> bool:
    remaining = count
    while remaining > 0:
        part = stream.read(min(65536, remaining))
        if not part:
            return False
        remaining -= len(part)
    return True


def _read_framed_message(
    stream: BinaryIO,
    *,
    max_message_bytes: int = MAX_MESSAGE_BYTES,
    max_header_line_bytes: int = MAX_HEADER_LINE_BYTES,
    max_header_count: int = MAX_HEADER_COUNT,
) -> tuple[bytes | None, str]:
    """Read a bounded Content-Length framed JSON-RPC message or newline-delimited JSON line."""
    while True:
        first_line = _readline_bounded(stream, max_message_bytes, framing="jsonl")
        if first_line is None:
            return None, "jsonl"
        stripped = first_line.strip()
        if not stripped:
            continue
        if stripped.lower().startswith(b"content-length:"):
            if len(first_line) > max_header_line_bytes:
                raise _FramingError(
                    f"Content-Length header line exceeded {max_header_line_bytes} bytes.",
                    code=-32600,
                    framing="content-length",
                    fatal=True,
                )
            headers: dict[str, str] = {}
            header_count = 0
            line: bytes | None = first_line
            while line is not None and line.strip():
                header_count += 1
                if header_count > max_header_count:
                    raise _FramingError(
                        f"Too many Content-Length headers (>{max_header_count}).",
                        code=-32600,
                        framing="content-length",
                        fatal=True,
                    )
                decoded = line.decode("ascii", errors="replace")
                if ":" in decoded:
                    k, v = decoded.split(":", 1)
                    headers[k.strip().lower()] = v.strip()
                try:
                    line = _readline_bounded(stream, max_header_line_bytes, framing="content-length")
                except _FramingError as exc:
                    raise _FramingError(str(exc), code=exc.code, framing="content-length", fatal=True) from exc
            raw_len = headers.get("content-length", "")
            if not raw_len or len(raw_len) > 16 or not raw_len.isdigit():
                raise _FramingError(
                    "Invalid Content-Length header value.",
                    code=-32600,
                    framing="content-length",
                    fatal=True,
                )
            length = int(raw_len)
            if length > max_message_bytes:
                # Drain moderately oversized bodies to keep stream alignment for subsequent valid requests.
                if length <= max_message_bytes * 2 and _drain_exact(stream, length):
                    raise _FramingError(
                        f"Content-Length {length} exceeds maximum allowed size ({max_message_bytes} bytes).",
                        code=-32600,
                        framing="content-length",
                        fatal=False,
                    )
                raise _FramingError(
                    f"Content-Length {length} exceeds maximum allowed size ({max_message_bytes} bytes).",
                    code=-32600,
                    framing="content-length",
                    fatal=True,
                )
            body = stream.read(length)
            if len(body) < length:
                return None, "content-length"
            return body, "content-length"
        return stripped, "jsonl"


def _write_framed_message(stream: BinaryIO, payload: dict[str, Any], framing: str) -> None:
    encoded = json.dumps(payload, separators=(",", ":"), ensure_ascii=True).encode("utf-8")
    if framing == "content-length":
        header = f"Content-Length: {len(encoded)}\r\n\r\n".encode("ascii")
        stream.write(header + encoded)
    else:
        stream.write(encoded + b"\n")
    stream.flush()


def run_stdio_server(
    server: McpServer,
    *,
    stdin: BinaryIO | None = None,
    stdout: BinaryIO | None = None,
    max_message_bytes: int = MAX_MESSAGE_BYTES,
    max_header_line_bytes: int = MAX_HEADER_LINE_BYTES,
    max_header_count: int = MAX_HEADER_COUNT,
) -> None:
    """Run the MCP server loop over binary stdio streams with bounded framing and parser-limit recovery."""
    in_stream = stdin if stdin is not None else sys.stdin.buffer
    out_stream = stdout if stdout is not None else sys.stdout.buffer

    while True:
        try:
            raw, framing = _read_framed_message(
                in_stream,
                max_message_bytes=max_message_bytes,
                max_header_line_bytes=max_header_line_bytes,
                max_header_count=max_header_count,
            )
        except _FramingError as exc:
            _write_framed_message(
                out_stream,
                {
                    "jsonrpc": "2.0",
                    "id": None,
                    "error": {"code": exc.code, "message": str(exc)},
                },
                exc.framing,
            )
            if exc.fatal:
                break
            continue

        if raw is None:
            break
        try:
            message = json.loads(
                raw.decode("utf-8"),
                parse_int=_parse_bounded_int,
                parse_float=_parse_bounded_float,
            )
        except (UnicodeDecodeError, json.JSONDecodeError, ValueError, RecursionError) as exc:
            _write_framed_message(
                out_stream,
                {
                    "jsonrpc": "2.0",
                    "id": None,
                    "error": {"code": -32700, "message": f"Parse error: {exc}"},
                },
                framing,
            )
            continue

        response = server.handle_message(message)
        if response is not None:
            _write_framed_message(out_stream, response, framing)


def build_arg_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        prog="crusader-gui-mcp",
        description="Allowlist-scoped Windows MCP server for Stronghold Crusader DE & Crusader Mod Loader UI testing.",
    )
    parser.add_argument(
        "--screenshot-dir",
        type=Path,
        default=None,
        help="Directory where captured PNG screenshots are saved (default: %%TEMP%%\\crusader-gui-mcp-screenshots).",
    )
    parser.add_argument(
        "--game-exe",
        type=Path,
        default=None,
        help="Optional explicit Stronghold Crusader Definitive Edition.exe path to pin for crusader_de.",
    )
    parser.add_argument(
        "--game-exe-sha256",
        type=str,
        default=None,
        help="Optional SHA-256 hex digest required for the running game executable (defaults to verified Crusader DE EXE digest).",
    )
    parser.add_argument(
        "--print-window-timeout",
        type=float,
        default=1.5,
        help="Maximum seconds to wait for isolated PrintWindow worker before killing it and falling back or failing with CAPTURE_TIMEOUT (default: 1.5).",
    )
    parser.add_argument(
        "--loader-sessions-dir",
        type=Path,
        default=None,
        help="Optional override directory for per-session ModLoader/app.py launch receipts.",
    )
    parser.add_argument(
        "--loader-app-script",
        type=Path,
        default=None,
        help="Optional explicit path to ModLoader/app.py used to verify live loader parent command lines.",
    )
    parser.add_argument(
        "--max-actions-per-window",
        type=int,
        default=30,
        help="Maximum input actions allowed per sliding window (default: 30).",
    )
    parser.add_argument(
        "--rate-window-seconds",
        type=float,
        default=10.0,
        help="Sliding rate-limit window duration in seconds (default: 10.0).",
    )
    parser.add_argument(
        "--max-session-actions",
        type=int,
        default=None,
        help="Optional hard cap on total input actions for this server session.",
    )
    parser.add_argument(
        "--kill-switch-file",
        type=Path,
        default=None,
        help="Sentinel file path that halts all input actions when present.",
    )
    parser.add_argument(
        "--allow-test-title-prefix",
        action="append",
        default=[],
        help="Operator-configured test harness title prefix (must be paired with --allow-test-class and --allow-test-process).",
    )
    parser.add_argument(
        "--allow-test-class",
        action="append",
        default=[],
        help="Operator-configured test harness window class (must be paired with --allow-test-title-prefix and --allow-test-process).",
    )
    parser.add_argument(
        "--allow-test-process",
        action="append",
        default=[],
        help="Operator-configured test harness process executable basename (must be paired with --allow-test-title-prefix and --allow-test-class).",
    )
    parser.add_argument(
        "--allow-test-pid",
        action="append",
        type=int,
        default=[],
        help="Optional PID pinning for the operator-configured test harness rule.",
    )
    return parser


def build_extra_test_rules(args: argparse.Namespace, parser: argparse.ArgumentParser) -> list[AllowlistRule]:
    any_test_flag = bool(
        args.allow_test_title_prefix
        or args.allow_test_class
        or args.allow_test_process
        or args.allow_test_pid
    )
    if not any_test_flag:
        return []
    if not (args.allow_test_title_prefix and args.allow_test_class and args.allow_test_process):
        parser.error(
            "Operator test harness rules require all three flags: "
            "--allow-test-title-prefix, --allow-test-class, and --allow-test-process."
        )
    if any(pid <= 0 for pid in args.allow_test_pid):
        parser.error("--allow-test-pid must be a positive integer.")
    return [
        AllowlistRule(
            name="operator_test_harness",
            description="Operator-configured test harness rule bound by title prefix, class, process, optional PID, and harness identity",
            title_prefixes=tuple(args.allow_test_title_prefix),
            class_names=tuple(args.allow_test_class),
            process_names=tuple(args.allow_test_process),
            trusted_pids=tuple(args.allow_test_pid),
            require_harness_marker=True,
        )
    ]


def main(argv: list[str] | None = None) -> int:
    parser = build_arg_parser()
    args = parser.parse_args(argv)
    extra_rules = build_extra_test_rules(args, parser)

    allowlist = WindowAllowlist(
        extra_rules=extra_rules,
        expected_game_exe=args.game_exe,
        expected_game_exe_sha256=args.game_exe_sha256,
        expected_loader_app=args.loader_app_script,
        sessions_dir=args.loader_sessions_dir,
    )
    safety = SafetyGuard(
        SafetyConfig(
            max_actions_per_window=args.max_actions_per_window,
            rate_window_seconds=args.rate_window_seconds,
            max_session_actions=args.max_session_actions,
            kill_switch_file=args.kill_switch_file or default_kill_switch_file(),
        )
    )
    backend = Win32WindowBackend(print_window_timeout_s=args.print_window_timeout)
    try:
        service = CrusaderGuiService(
            backend,
            allowlist=allowlist,
            safety=safety,
            screenshot_dir=args.screenshot_dir or default_screenshot_dir(),
        )
        server = McpServer(service)
        run_stdio_server(server)
    finally:
        backend.close()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
