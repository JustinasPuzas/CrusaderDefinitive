"""Domain models and enums for CrusaderGuiMcp."""
from __future__ import annotations

from dataclasses import dataclass
from enum import Enum
from typing import Any


class CoordinateSpace(str, Enum):
    CLIENT_PX = "client_px"
    LOGICAL_PX = "logical_px"
    NORMALIZED = "normalized"


class FocusPolicy(str, Enum):
    VERIFY_ALLOWLISTED = "verify_allowlisted"
    ACTIVATE_ALLOWLISTED = "activate_allowlisted"
    BACKGROUND_MESSAGE_ONLY = "background_message_only"


class MouseButton(str, Enum):
    LEFT = "left"
    RIGHT = "right"
    MIDDLE = "middle"


class CaptureMode(str, Enum):
    AUTO = "auto"
    PRINT_WINDOW = "print_window"
    WGC = "wgc"
    FOREGROUND_BITBLT = "foreground_bitblt"


@dataclass(frozen=True)
class Rect:
    left: int
    top: int
    right: int
    bottom: int

    @property
    def width(self) -> int:
        return max(0, self.right - self.left)

    @property
    def height(self) -> int:
        return max(0, self.bottom - self.top)

    def to_dict(self) -> dict[str, int]:
        return {
            "left": self.left,
            "top": self.top,
            "right": self.right,
            "bottom": self.bottom,
            "width": self.width,
            "height": self.height,
        }


@dataclass(frozen=True)
class MonitorInfo:
    handle: int
    device_name: str
    is_primary: bool
    monitor_area: Rect
    work_area: Rect
    dpi: int

    @property
    def dpi_scale(self) -> float:
        return round(self.dpi / 96.0, 4)

    def to_dict(self) -> dict[str, Any]:
        return {
            "handle_hex": f"0x{self.handle:08X}",
            "device_name": self.device_name,
            "is_primary": self.is_primary,
            "monitor_area": self.monitor_area.to_dict(),
            "work_area": self.work_area.to_dict(),
            "dpi": self.dpi,
            "dpi_scale": self.dpi_scale,
        }


@dataclass(frozen=True)
class RawWindowRecord:
    """Live Win32 window snapshot returned by a WindowBackend."""

    hwnd: int
    pid: int
    process_name: str
    title: str
    class_name: str
    window_rect: Rect
    client_rect: Rect
    dpi: int
    is_visible: bool
    is_minimized: bool
    is_maximized: bool
    is_foreground: bool
    monitor: MonitorInfo | None = None

    @property
    def dpi_scale(self) -> float:
        return round((self.dpi if self.dpi > 0 else 96) / 96.0, 4)


@dataclass(frozen=True)
class AllowlistRule:
    """Strict immutable rule identifying an allowlisted target window."""

    name: str
    description: str
    exact_titles: tuple[str, ...] = ()
    title_prefixes: tuple[str, ...] = ()
    class_names: tuple[str, ...] = ()
    process_names: tuple[str, ...] = ()


@dataclass(frozen=True)
class WindowInfo:
    """Validated, allowlisted window representation exposed by MCP tools."""

    window_id: str
    hwnd: int
    pid: int
    process_name: str
    title: str
    class_name: str
    matched_rule: str
    window_rect: Rect
    client_rect: Rect
    dpi: int
    dpi_scale: float
    is_visible: bool
    is_minimized: bool
    is_maximized: bool
    is_foreground: bool
    monitor: MonitorInfo | None

    def to_dict(self) -> dict[str, Any]:
        return {
            "window_id": self.window_id,
            "hwnd": self.hwnd,
            "hwnd_hex": f"0x{self.hwnd:08X}",
            "pid": self.pid,
            "process_name": self.process_name,
            "title": self.title,
            "class_name": self.class_name,
            "matched_rule": self.matched_rule,
            "window_rect": self.window_rect.to_dict(),
            "client_rect": self.client_rect.to_dict(),
            "client_size": {
                "width": self.client_rect.width,
                "height": self.client_rect.height,
            },
            "dpi": self.dpi,
            "dpi_scale": self.dpi_scale,
            "is_visible": self.is_visible,
            "is_minimized": self.is_minimized,
            "is_maximized": self.is_maximized,
            "is_foreground": self.is_foreground,
            "monitor": self.monitor.to_dict() if self.monitor is not None else None,
        }


@dataclass(frozen=True)
class CropRegion:
    x: int
    y: int
    width: int
    height: int

    def to_dict(self) -> dict[str, int]:
        return {
            "x": self.x,
            "y": self.y,
            "width": self.width,
            "height": self.height,
        }


@dataclass(frozen=True)
class CapturedFrame:
    """Raw 32-bit BGRA frame captured from a window backend."""

    width: int
    height: int
    bgra: bytes
    method: str
    foreground_required: bool
    focus_changed: bool
    warning: str | None = None
