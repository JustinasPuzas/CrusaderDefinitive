"""Unit and regression tests for Tools/CrusaderGuiMcp (py -3 -B -m unittest discover -s Tests -v)."""
from __future__ import annotations

from contextlib import ExitStack, redirect_stderr
import ctypes
from datetime import datetime, timezone
import hashlib
import io
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import threading
import unittest
from unittest.mock import MagicMock, patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(ROOT / "ModLoader"))

from Shared.loader_session import (
    fetch_live_loader_session,
    is_modloader_app_cmdline,
    is_modloader_picker_cmdline,
    parse_isolated_browser_cmdline,
    write_session_receipt,
)
from Tools.CrusaderGuiMcp.allowlist import (
    GAME_EXE_SHA256,
    WindowAllowlist,
    make_window_id,
    parse_window_ref,
    verify_game_install_exe,
)
from Tools.CrusaderGuiMcp.coordinates import (
    resolve_client_point,
    resolve_crop_region,
    screen_to_virtual_desktop_abs,
)
from Tools.CrusaderGuiMcp.errors import (
    AllowlistDeniedError,
    BlockedShortcutError,
    CaptureError,
    CoordinateError,
    FocusPolicyError,
    PathPolicyError,
    RateLimitError,
    SafetyTrippedError,
    ShortcutError,
    ValidationError,
    WindowNotFoundError,
)
from Tools.CrusaderGuiMcp.keys import (
    KeySpec,
    VK_LCONTROL,
    VK_LMENU,
    VK_LSHIFT,
    VK_LWIN,
    check_effective_chord,
    check_physical_modifiers_for_text,
    parse_hotkey,
    parse_key,
)
from Tools.CrusaderGuiMcp.models import (
    AllowlistRule,
    CapturedFrame,
    CaptureMode,
    CoordinateSpace,
    CropRegion,
    MonitorInfo,
    MouseButton,
    ProcessIdentity,
    RawWindowRecord,
    Rect,
)
from Tools.CrusaderGuiMcp.png_codec import (
    bgra_to_rgb,
    crop_rgb,
    decode_png_rgb,
    encode_png_rgb,
    inspect_png,
    is_blank_black_rgb,
)
from Tools.CrusaderGuiMcp.safety import SafetyConfig, SafetyGuard
from Tools.CrusaderGuiMcp.server import (
    McpServer,
    TOOL_DEFINITIONS,
    build_arg_parser,
    build_extra_test_rules,
    run_stdio_server,
)
from Tools.CrusaderGuiMcp import service as gui_service_mod
from Tools.CrusaderGuiMcp.service import CrusaderGuiService
from Tools.CrusaderGuiMcp import wgc_capture as wgc_mod
from Tools.CrusaderGuiMcp.wgc_capture import validate_wgc_crop_rect
from Tools.CrusaderGuiMcp.win32_backend import (
    BITMAPINFOHEADER,
    INPUT,
    MONITORINFOEXW,
    WM_CHAR,
    Win32WindowBackend,
)


def _make_bgra_pattern(width: int, height: int) -> bytes:
    """Deterministic non-black BGRA buffer where pixel (x, y) encodes distinct RGB channels."""
    buf = bytearray(width * height * 4)
    idx = 0
    for y in range(height):
        for x in range(width):
            r = (x * 17 + 31) % 256
            g = (y * 23 + 47) % 256
            b = ((x + y) * 11 + 61) % 256
            buf[idx] = b
            buf[idx + 1] = g
            buf[idx + 2] = r
            buf[idx + 3] = 0
            idx += 4
    return bytes(buf)


class FakeClock:
    def __init__(self, start: float = 100.0) -> None:
        self.now = start

    def __call__(self) -> float:
        return self.now

    def advance(self, seconds: float) -> None:
        self.now += seconds


GAME_EXE_PATH = r"F:\SteamLibrary\steamapps\common\Stronghold Crusader Definitive Edition\Stronghold Crusader Definitive Edition.exe"
LOADER_PY_EXE = r"C:\Python313\python.exe"
EDGE_EXE = r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"
LOADER_APP_PATH = (ROOT / "ModLoader" / "app.py").resolve()
LOADER_CMDLINE = f'"{LOADER_PY_EXE}" -B "{LOADER_APP_PATH}"'
LOADER_PICKER_CMDLINE = f'"{LOADER_PY_EXE}" -B "{LOADER_APP_PATH}" --pick folder'
LOADER_APP_URL = "http://127.0.0.1:51234/secret-token-abc/"
LOADER_USER_DATA_DIR = r"C:\Temp\crusader-modloader-edge-abc"
LOADER_BROWSER_CMDLINE = (
    f'"{EDGE_EXE}" --app={LOADER_APP_URL} '
    f'--user-data-dir={LOADER_USER_DATA_DIR} --window-size=1320,880'
)


def _default_live_loader_session() -> dict:
    return {
        "version": 1,
        "loader_pid": 4199,
        "loader_creation_time": 900001,
        "loader_script": str(LOADER_APP_PATH),
        "app_url": LOADER_APP_URL,
        "automation_supported": True,
        "fallback": None,
        "reason": None,
        "browser": {
            "pid": 4200,
            "creation_time": 900002,
            "exe": EDGE_EXE,
            "user_data_dir": LOADER_USER_DATA_DIR,
            "app_url": LOADER_APP_URL,
        },
        "active_pickers": [
            {
                "pid": 4201,
                "creation_time": 900003,
                "kind": "folder",
                "title": "Choose your Crusader Definitive Edition installation",
            }
        ],
    }


class FakeWindowBackend:
    """In-memory WindowBackend mock recording every Win32 call for deterministic CI tests."""

    def __init__(self, windows: list[RawWindowRecord], *, foreground_hwnd: int = 0) -> None:
        self.windows: dict[int, RawWindowRecord] = {w.hwnd: w for w in windows}
        self.processes: dict[int, ProcessIdentity] = {
            4100: ProcessIdentity(pid=4100, process_path=GAME_EXE_PATH, creation_time=900000, parent_pid=100),
            4199: ProcessIdentity(
                pid=4199,
                process_path=LOADER_PY_EXE,
                creation_time=900001,
                parent_pid=100,
                command_line=LOADER_CMDLINE,
            ),
            4200: ProcessIdentity(
                pid=4200,
                process_path=EDGE_EXE,
                creation_time=900002,
                parent_pid=4199,
                command_line=LOADER_BROWSER_CMDLINE,
            ),
            4201: ProcessIdentity(
                pid=4201,
                process_path=LOADER_PY_EXE,
                creation_time=900003,
                parent_pid=4199,
                command_line=LOADER_PICKER_CMDLINE,
            ),
            4300: ProcessIdentity(pid=4300, process_path=LOADER_PY_EXE, creation_time=900004, parent_pid=100),
            5200: ProcessIdentity(
                pid=5200,
                process_path=EDGE_EXE,
                creation_time=910002,
                parent_pid=100,
                command_line=f'"{EDGE_EXE}" https://example.com',
            ),
            5201: ProcessIdentity(
                pid=5201,
                process_path=EDGE_EXE,
                creation_time=910003,
                parent_pid=4199,  # Spoofed PPID matching ModLoader/app.py, NOT registered in LocalServer!
                command_line=LOADER_BROWSER_CMDLINE,
            ),
            5300: ProcessIdentity(
                pid=5300,
                process_path=r"C:\Windows\explorer.exe",
                creation_time=800000,
                parent_pid=1,
                command_line=r"C:\Windows\explorer.exe",
            ),
        }
        self.loopback_listeners: dict[int, int] = {51234: 4199}
        self.live_sessions: dict[str, dict] = {LOADER_APP_URL: _default_live_loader_session()}
        self.foreground_hwnd = foreground_hwnd
        self.foreground_gui_state: tuple[int, int, int] | None = (0, 0, 0)
        self.double_click_time_ms = 500
        self.activate_result = True
        self.obstructing_hwnd_by_point: dict[tuple[int, int], int] = {}
        self.virtual_screen = Rect(-1920, 0, 1920, 1080)
        self.events: list[tuple] = []
        self.capture_override = None
        self.wgc_supported = True
        self.active_modifier_vks: frozenset[int] = frozenset()
        self.thread_focus_by_hwnd: dict[int, int] = {0x00100200: 0x001002E1}
        self.has_children_by_hwnd: dict[int, bool] = {0x00100200: True}
        self.descendants_by_root: dict[int, set[int]] = {
            0x00100200: {0x00100200, 0x001002E1, 0x001002E2, 0xC1, 0xC2},
        }
        self.child_pid_override: dict[int, int] = {}
        self.child_resolver = lambda hwnd, cx, cy: hwnd
        self.obstruct_after_taps: tuple[int, int] | None = None
        self.on_char_callback = None
        self.on_key_callback = None
        self.on_move_callback = None
        self.fail_key_up_vks: set[int] = set()
        self._tap_count = 0

    def enumerate_windows(self) -> list[RawWindowRecord]:
        return list(self.windows.values())

    def get_window_record(self, hwnd: int) -> RawWindowRecord | None:
        rec = self.windows.get(hwnd)
        if rec is None:
            return None
        return RawWindowRecord(
            hwnd=rec.hwnd,
            pid=rec.pid,
            process_name=rec.process_name,
            title=rec.title,
            class_name=rec.class_name,
            window_rect=rec.window_rect,
            client_rect=rec.client_rect,
            dpi=rec.dpi,
            is_visible=rec.is_visible,
            is_minimized=rec.is_minimized,
            is_maximized=rec.is_maximized,
            is_foreground=(rec.hwnd == self.foreground_hwnd),
            monitor=rec.monitor,
            process_path=rec.process_path,
            process_creation_time=rec.process_creation_time,
            parent_pid=rec.parent_pid,
            command_line=rec.command_line,
            has_harness_marker=rec.has_harness_marker,
        )

    def get_process_identity(self, pid: int) -> ProcessIdentity | None:
        return self.processes.get(pid)

    def get_loopback_listener_pid(self, port: int) -> int | None:
        return self.loopback_listeners.get(port)

    def fetch_session(self, app_url: str) -> dict | None:
        return self.live_sessions.get(app_url)

    def get_foreground_hwnd(self) -> int:
        return self.foreground_hwnd

    def activate_window(self, hwnd: int, timeout_ms: int = 500) -> bool:
        self.events.append(("activate_window", hwnd))
        if self.activate_result and hwnd in self.windows:
            self.foreground_hwnd = hwnd
            return True
        return False

    def get_root_hwnd_at_point(self, screen_x: int, screen_y: int) -> int:
        if (screen_x, screen_y) in self.obstructing_hwnd_by_point:
            return self.obstructing_hwnd_by_point[(screen_x, screen_y)]
        return self.foreground_hwnd

    def get_thread_gui_info(self, hwnd: int) -> tuple[int, int]:
        return self.thread_focus_by_hwnd.get(hwnd, 0), 0

    def get_foreground_gui_state(self) -> tuple[int, int, int] | None:
        return self.foreground_gui_state

    def get_double_click_time_ms(self) -> int:
        return self.double_click_time_ms

    def is_descendant_or_self(
        self, root_hwnd: int, candidate_hwnd: int, *, expected_pid: int | None = None
    ) -> bool:
        rec = self.windows.get(root_hwnd)
        if rec is None:
            return False
        cand_pid = self.child_pid_override.get(candidate_hwnd, rec.pid)
        if expected_pid is not None and (rec.pid != expected_pid or cand_pid != expected_pid):
            return False
        if cand_pid != rec.pid:
            return False
        if candidate_hwnd == root_hwnd:
            return True
        return candidate_hwnd in self.descendants_by_root.get(root_hwnd, set())

    def has_child_windows(self, hwnd: int) -> bool:
        return self.has_children_by_hwnd.get(hwnd, False)

    def get_active_modifier_vks(self) -> frozenset[int]:
        return self.active_modifier_vks

    def get_virtual_screen_rect(self) -> Rect:
        return self.virtual_screen

    def supports_wgc(self) -> bool:
        return self.wgc_supported

    def capture_window(self, record: RawWindowRecord, *, mode: CaptureMode) -> CapturedFrame:
        self.events.append(("capture_window", record.hwnd, mode.value))
        if self.capture_override is not None:
            return self.capture_override(record, mode)
        w, h = record.client_rect.width, record.client_rect.height
        return CapturedFrame(
            width=w,
            height=h,
            bgra=_make_bgra_pattern(w, h),
            method="print_window_client",
            foreground_required=False,
            focus_changed=False,
        )

    def send_mouse_move(self, screen_x: int, screen_y: int) -> None:
        self.events.append(("send_mouse_move", screen_x, screen_y))
        if self.on_move_callback is not None:
            self.on_move_callback(screen_x, screen_y)

    def send_mouse_button(self, button: MouseButton, *, down: bool) -> None:
        self.events.append(("send_mouse_button", button.value, down))
        if not down:
            self._tap_count += 1
            if self.obstruct_after_taps is not None and self._tap_count >= self.obstruct_after_taps[0]:
                self.obstructing_hwnd_by_point[(210, 242)] = self.obstruct_after_taps[1]

    def send_mouse_move_and_button(
        self, screen_x: int, screen_y: int, button: MouseButton, *, down: bool
    ) -> None:
        self.events.append(("send_mouse_move_and_button", screen_x, screen_y, button.value, down))
        if not down:
            self._tap_count += 1
            if self.obstruct_after_taps is not None and self._tap_count >= self.obstruct_after_taps[0]:
                self.obstructing_hwnd_by_point[(210, 242)] = self.obstruct_after_taps[1]

    def send_mouse_click_atomic(self, screen_x: int, screen_y: int, button: MouseButton) -> None:
        self.events.append(("send_mouse_click_atomic", screen_x, screen_y, button.value))
        self._tap_count += 1
        if self.obstruct_after_taps is not None and self._tap_count >= self.obstruct_after_taps[0]:
            self.obstructing_hwnd_by_point[(210, 242)] = self.obstruct_after_taps[1]

    def send_mouse_wheel(self, delta_detents: int, *, horizontal: bool = False) -> None:
        self.events.append(("send_mouse_wheel", delta_detents, horizontal))

    def send_mouse_move_and_wheel(
        self, screen_x: int, screen_y: int, delta_detents: int, *, horizontal: bool = False
    ) -> None:
        self.events.append(("send_mouse_move_and_wheel", screen_x, screen_y, delta_detents, horizontal))

    def send_key(self, key: KeySpec, *, down: bool) -> None:
        self.events.append(("send_key", key.canonical_name, key.vk, down))
        if not down and key.vk in self.fail_key_up_vks:
            raise OSError(f"Simulated SendInput failure releasing {key.canonical_name}")
        if self.on_key_callback is not None:
            self.on_key_callback(key, down)

    def send_unicode_char(self, ch: str) -> None:
        self.events.append(("send_unicode_char", ch))
        if self.on_char_callback is not None:
            self.on_char_callback(ch)

    def resolve_background_target(self, hwnd: int, client_x: int, client_y: int) -> int:
        return int(self.child_resolver(hwnd, client_x, client_y))

    def post_mouse_move(
        self,
        hwnd: int,
        client_x: int,
        client_y: int,
        *,
        held_button: MouseButton | None = None,
        target_hwnd: int | None = None,
    ) -> None:
        target = target_hwnd if target_hwnd is not None else self.resolve_background_target(hwnd, client_x, client_y)
        self.events.append(
            ("post_mouse_move", hwnd, target, client_x, client_y, held_button.value if held_button else None)
        )
        if self.on_move_callback is not None:
            self.on_move_callback(client_x, client_y)

    def post_mouse_button(
        self,
        hwnd: int,
        client_x: int,
        client_y: int,
        button: MouseButton,
        *,
        down: bool,
        double_click: bool = False,
        target_hwnd: int | None = None,
    ) -> None:
        target = target_hwnd if target_hwnd is not None else self.resolve_background_target(hwnd, client_x, client_y)
        self.events.append(
            ("post_mouse_button", hwnd, target, client_x, client_y, button.value, down, double_click)
        )

    def post_mouse_wheel(
        self,
        hwnd: int,
        client_x: int,
        client_y: int,
        screen_x: int,
        screen_y: int,
        delta_detents: int,
        *,
        horizontal: bool = False,
        target_hwnd: int | None = None,
    ) -> None:
        target = target_hwnd if target_hwnd is not None else self.resolve_background_target(hwnd, client_x, client_y)
        self.events.append(
            ("post_mouse_wheel", hwnd, target, client_x, client_y, screen_x, screen_y, delta_detents, horizontal)
        )

    def post_key(self, hwnd: int, key: KeySpec, *, down: bool, target_hwnd: int | None = None) -> None:
        target = target_hwnd if target_hwnd is not None else hwnd
        self.events.append(("post_key", hwnd, target, key.canonical_name, key.vk, down))
        if not down and key.vk in self.fail_key_up_vks:
            raise OSError(f"Simulated PostMessageW failure releasing {key.canonical_name}")
        if self.on_key_callback is not None:
            self.on_key_callback(key, down)

    def post_char(self, hwnd: int, ch: str, *, target_hwnd: int | None = None) -> None:
        target = target_hwnd if target_hwnd is not None else hwnd
        self.events.append(("post_char", hwnd, target, ch))
        if self.on_char_callback is not None:
            self.on_char_callback(ch)


def _sample_windows() -> list[RawWindowRecord]:
    mon = MonitorInfo(
        handle=0x10001,
        device_name=r"\\.\DISPLAY1",
        is_primary=True,
        monitor_area=Rect(0, 0, 2560, 1440),
        work_area=Rect(0, 0, 2560, 1400),
        dpi=144,
    )
    return [
        RawWindowRecord(
            hwnd=0x00100100,
            pid=4100,
            process_name="Stronghold Crusader Definitive Edition.exe",
            process_path=GAME_EXE_PATH,
            process_creation_time=900000,
            parent_pid=100,
            title="Stronghold Crusader Definitive Edition",
            class_name="UnityWndClass",
            window_rect=Rect(100, 100, 1060, 670),
            client_rect=Rect(108, 130, 1052, 662),  # 944x532
            dpi=144,  # 1.5x scale
            is_visible=True,
            is_minimized=False,
            is_maximized=False,
            is_foreground=True,
            monitor=mon,
        ),
        RawWindowRecord(
            hwnd=0x00100200,
            pid=4200,
            process_name="msedge.exe",
            process_path=EDGE_EXE,
            process_creation_time=900002,
            parent_pid=4199,
            command_line=LOADER_BROWSER_CMDLINE,
            title="Crusader Mod Loader",
            class_name="Chrome_WidgetWin_1",
            window_rect=Rect(200, 200, 1520, 1080),
            client_rect=Rect(200, 232, 1520, 1080),  # 1320x848
            dpi=96,
            is_visible=True,
            is_minimized=False,
            is_maximized=False,
            is_foreground=False,
            monitor=mon,
        ),
        RawWindowRecord(
            hwnd=0x00100250,
            pid=4201,
            process_name="python.exe",
            process_path=LOADER_PY_EXE,
            process_creation_time=900003,
            parent_pid=4199,
            command_line=LOADER_PICKER_CMDLINE,
            title="Choose your Crusader Definitive Edition installation",
            class_name="#32770",
            window_rect=Rect(300, 200, 900, 650),
            client_rect=Rect(308, 230, 892, 642),
            dpi=96,
            is_visible=True,
            is_minimized=False,
            is_maximized=False,
            is_foreground=False,
            monitor=mon,
        ),
        RawWindowRecord(
            hwnd=0x00100300,
            pid=4300,
            process_name="python.exe",
            process_path=LOADER_PY_EXE,
            process_creation_time=900004,
            parent_pid=100,
            title="[CrusaderGuiMcpTest] Sample Dialog",
            class_name="TkTopLevel",
            window_rect=Rect(50, 50, 250, 200),
            client_rect=Rect(58, 80, 158, 160),  # 100x80
            dpi=120,  # 1.25x scale
            is_visible=True,
            is_minimized=True,
            is_maximized=False,
            is_foreground=False,
            monitor=mon,
            has_harness_marker=True,
        ),
        # Non-allowlisted / spoofed windows that MUST ALWAYS be rejected:
        RawWindowRecord(
            hwnd=0x00200100,
            pid=5100,
            process_name="notepad.exe",
            process_path=r"C:\Windows\System32\notepad.exe",
            process_creation_time=910001,
            parent_pid=5300,
            title="Stronghold Crusader Definitive Edition - Notepad",
            class_name="Notepad",
            window_rect=Rect(0, 0, 800, 600),
            client_rect=Rect(8, 30, 792, 592),
            dpi=96,
            is_visible=True,
            is_minimized=False,
            is_maximized=False,
            is_foreground=False,
            monitor=mon,
        ),
        RawWindowRecord(
            hwnd=0x00200200,
            pid=5200,
            process_name="msedge.exe",
            process_path=EDGE_EXE,
            process_creation_time=910002,
            parent_pid=100,
            command_line=f'"{EDGE_EXE}" https://example.com',
            title="Crusader Mod Loader",
            class_name="Chrome_WidgetWin_1",
            window_rect=Rect(0, 0, 1280, 720),
            client_rect=Rect(0, 80, 1280, 720),
            dpi=96,
            is_visible=True,
            is_minimized=False,
            is_maximized=False,
            is_foreground=False,
            monitor=mon,
        ),
        # Spoofed PPID (parent_pid=4199 matching ModLoader!) + copied cmdline, NOT registered in LocalServer!
        RawWindowRecord(
            hwnd=0x00200210,
            pid=5201,
            process_name="msedge.exe",
            process_path=EDGE_EXE,
            process_creation_time=910003,
            parent_pid=4199,
            command_line=LOADER_BROWSER_CMDLINE,
            title="Crusader Mod Loader",
            class_name="Chrome_WidgetWin_1",
            window_rect=Rect(0, 0, 1280, 720),
            client_rect=Rect(0, 80, 1280, 720),
            dpi=96,
            is_visible=True,
            is_minimized=False,
            is_maximized=False,
            is_foreground=False,
            monitor=mon,
        ),
        RawWindowRecord(
            hwnd=0x00200220,
            pid=4300,
            process_name="python.exe",
            process_path=LOADER_PY_EXE,
            process_creation_time=900004,
            parent_pid=4199,
            command_line=LOADER_PICKER_CMDLINE,  # Spoofed picker NOT registered in active_pickers!
            title="Choose your Crusader Definitive Edition installation",
            class_name="#32770",
            window_rect=Rect(0, 0, 500, 400),
            client_rect=Rect(8, 30, 492, 392),
            dpi=96,
            is_visible=True,
            is_minimized=False,
            is_maximized=False,
            is_foreground=False,
            monitor=mon,
        ),
        RawWindowRecord(
            hwnd=0x00200250,
            pid=5250,
            process_name="python.exe",
            process_path=LOADER_PY_EXE,
            process_creation_time=910004,
            title="[CrusaderGuiMcpTest] Unmarked Python App",
            class_name="TkTopLevel",
            window_rect=Rect(0, 0, 400, 300),
            client_rect=Rect(8, 30, 392, 292),
            dpi=96,
            is_visible=True,
            is_minimized=False,
            is_maximized=False,
            is_foreground=False,
            monitor=mon,
            has_harness_marker=False,
        ),
        RawWindowRecord(
            hwnd=0x00200280,
            pid=5280,
            process_name="Stronghold Crusader Definitive Edition.exe",
            process_path=r"C:\Temp\FakeGame\Stronghold Crusader Definitive Edition.exe",
            process_creation_time=910005,
            title="Stronghold Crusader Definitive Edition",
            class_name="UnityWndClass",
            window_rect=Rect(0, 0, 800, 600),
            client_rect=Rect(0, 0, 800, 600),
            dpi=96,
            is_visible=True,
            is_minimized=False,
            is_maximized=False,
            is_foreground=False,
            monitor=mon,
        ),
        RawWindowRecord(
            hwnd=0x00200300,
            pid=5300,
            process_name="explorer.exe",
            process_path=r"C:\Windows\explorer.exe",
            process_creation_time=800000,
            title="Program Manager",
            class_name="Progman",
            window_rect=Rect(0, 0, 2560, 1440),
            client_rect=Rect(0, 0, 2560, 1440),
            dpi=96,
            is_visible=True,
            is_minimized=False,
            is_maximized=False,
            is_foreground=False,
            monitor=mon,
        ),
    ]


def _make_test_allowlist(backend: FakeWindowBackend, *, sessions_dir: Path) -> WindowAllowlist:
    write_session_receipt(
        {
            "version": 1,
            "loader_pid": 4199,
            "loader_creation_time": 900001,
            "app_url": LOADER_APP_URL,
        },
        sessions_dir=sessions_dir,
    )
    return WindowAllowlist(
        game_exe_verifier=lambda exe: os.path.normcase(exe) == os.path.normcase(GAME_EXE_PATH),
        expected_loader_app=LOADER_APP_PATH,
        sessions_dir=sessions_dir,
        process_lookup=backend.get_process_identity,
        loopback_listener_lookup=backend.get_loopback_listener_pid,
        session_fetcher=backend.fetch_session,
    )


class AllowlistTests(unittest.TestCase):
    def test_live_tcp_attested_sessions_allow_registered_and_reject_spoofed_ppid_or_forged_receipt(self):
        with tempfile.TemporaryDirectory() as tmp:
            sessions_dir = Path(tmp) / "sessions"
            backend = FakeWindowBackend(_sample_windows())
            # Forge a receipt pointing at an unrelated listener owned by explorer.exe (5300)
            backend.loopback_listeners[59999] = 5300
            write_session_receipt(
                {
                    "version": 1,
                    "loader_pid": 5300,
                    "loader_creation_time": 800000,
                    "app_url": "http://127.0.0.1:59999/fake/",
                },
                sessions_dir=sessions_dir,
            )
            allowlist = _make_test_allowlist(backend, sessions_dir=sessions_dir)
            windows = {w.hwnd: w for w in _sample_windows()}

            self.assertEqual(allowlist.authorize(windows[0x00100100]).matched_rule, "crusader_de")
            self.assertEqual(allowlist.authorize(windows[0x00100200]).matched_rule, "crusader_mod_loader")
            self.assertEqual(allowlist.authorize(windows[0x00100250]).matched_rule, "crusader_mod_loader_picker")
            self.assertEqual(allowlist.authorize(windows[0x00100300]).matched_rule, "test_harness")

            # Every spoof — including spoofed-PPID browser (0x00200210) & unregistered picker (0x00200220) — fails!
            for denied_hwnd in (
                0x00200100,
                0x00200200,
                0x00200210,
                0x00200220,
                0x00200250,
                0x00200280,
                0x00200300,
            ):
                with self.assertRaises(AllowlistDeniedError, msg=f"HWND 0x{denied_hwnd:08X} must be rejected"):
                    allowlist.authorize(windows[denied_hwnd])

            # Unbound process_lookup or loopback_listener_lookup MUST fail closed!
            unbound = WindowAllowlist(expected_loader_app=LOADER_APP_PATH, sessions_dir=sessions_dir)
            with self.assertRaises(AllowlistDeniedError):
                unbound.authorize(windows[0x00100200])
            with self.assertRaises(AllowlistDeniedError):
                unbound.authorize(windows[0x00100250])

            # If TCP listener port is no longer owned by live ModLoader/app.py, both browser and picker fail!
            backend.loopback_listeners[51234] = 5300
            with self.assertRaises(AllowlistDeniedError):
                allowlist.authorize(windows[0x00100200])
            with self.assertRaises(AllowlistDeniedError):
                allowlist.authorize(windows[0x00100250])

    def test_live_modloader_localserver_loopback_attestation_and_fallback_surfacing(self):
        import app as modloader_app
        from manager import DATA, GAME_EXE, Installation

        with ExitStack() as stack:
            tmp = Path(stack.enter_context(tempfile.TemporaryDirectory()))
            game = tmp / "game"
            managed = game / DATA / "Managed"
            managed.mkdir(parents=True)
            (game / GAME_EXE).touch()
            (managed / "Assembly-CSharp.dll").touch()
            sessions_dir = tmp / "sessions"

            server = stack.enter_context(modloader_app.LocalServer(modloader_app.LibraryWindow(Installation(game, tmp / "profile"))))
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            stack.callback(thread.join)
            stack.callback(server.shutdown)

            # 1. Verify kernel GetExtendedTcpTable returns OUR exact PID for server.server_port on Windows!
            if os.name == "nt":
                wb = Win32WindowBackend(init_dpi_awareness=False)
                self.assertEqual(wb.get_loopback_listener_pid(server.server_port), os.getpid())

            # 2. Register an active picker + isolated browser and verify real HTTP /api/automation-session attestation!
            server.set_automation_session({
                "version": 1,
                "automation_supported": True,
                "browser_pid": 8800,
                "browser_creation_time": 999999,
                "browser_exe": EDGE_EXE,
                "user_data_dir": LOADER_USER_DATA_DIR,
                "app_url": server.url,
            })
            unreg = server.register_picker(8801, 999998, "folder", "Choose your Crusader Definitive Edition installation")
            live = fetch_live_loader_session(server.url)
            self.assertIsNotNone(live)
            self.assertTrue(live["automation_supported"])
            self.assertEqual(live["browser"]["pid"], 8800)
            self.assertEqual(len(live["active_pickers"]), 1)
            self.assertEqual(live["active_pickers"][0]["pid"], 8801)
            unreg()
            live_after = fetch_live_loader_session(server.url)
            self.assertEqual(live_after["active_pickers"], [])

            # 3. Default-browser fallback surfaces in /api/state, /api/automation-session, stderr, AND MCP notices!
            empty_dir = tmp / "no_browsers"
            empty_dir.mkdir()
            stderr_buf = io.StringIO()
            env_patch = {
                "ProgramFiles(x86)": str(empty_dir),
                "ProgramFiles": str(empty_dir),
                "LOCALAPPDATA": str(empty_dir),
                "CRUSADER_MOD_LOADER_SESSIONS_DIR": str(sessions_dir),
            }
            with patch.dict(os.environ, env_patch):
                with patch.object(modloader_app.webbrowser, "open", return_value=True):
                    with redirect_stderr(stderr_buf):
                        with modloader_app.window_session(server.url, open_browser=True, sessions_dir=sessions_dir, server=server) as fb:
                            self.assertFalse(fb["automation_supported"])
                            self.assertEqual(fb["fallback"], "default_browser")
                            # Surfaced on stderr!
                            self.assertIn("excluded from GUI MCP automation", stderr_buf.getvalue())
                            # Surfaced in /api/state (UI issues banner + automation field)!
                            state = server.window.state()
                            self.assertFalse(state["automation"]["supported"])
                            self.assertEqual(state["automation"]["fallback"], "default_browser")
                            self.assertTrue(any("excluded from GUI MCP automation" in msg for msg in state["issues"]))
                            # Surfaced in live /api/automation-session!
                            live_fb = fetch_live_loader_session(server.url)
                            self.assertFalse(live_fb["automation_supported"])
                            self.assertEqual(live_fb["fallback"], "default_browser")
                            # Surfaced in WindowAllowlist.collect_loader_automation_notices()!
                            al = WindowAllowlist(
                                expected_loader_app=LOADER_APP_PATH,
                                sessions_dir=sessions_dir,
                                process_lookup=lambda pid: ProcessIdentity(
                                    pid=os.getpid(),
                                    process_path=LOADER_PY_EXE,
                                    creation_time=server.loader_creation_time,
                                    command_line=LOADER_CMDLINE,
                                ) if pid == os.getpid() else None,
                                loopback_listener_lookup=lambda port: os.getpid() if port == server.server_port else None,
                            )
                            notices = al.collect_loader_automation_notices()
                            self.assertEqual(len(notices), 1)
                            self.assertEqual(notices[0]["fallback"], "default_browser")

    def test_verify_game_install_exe_requires_running_exe_hash_and_registered_install_or_pin(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            steam_dir = root / "SteamGame"
            untrusted_dir = root / "UntrustedCopy"
            for d in (steam_dir, untrusted_dir):
                native_dir = d / "Stronghold Crusader Definitive Edition_Data" / "Plugins" / "x86_64"
                native_dir.mkdir(parents=True)
                (native_dir / "CrusaderDE.dll").write_bytes(b"real-native-dll")

            dll_hash = hashlib.sha256(b"real-native-dll").hexdigest()
            real_exe_bytes = b"genuine-crusader-exe-binary"
            real_exe_hash = hashlib.sha256(real_exe_bytes).hexdigest()

            steam_exe = steam_dir / "Stronghold Crusader Definitive Edition.exe"
            untrusted_exe = untrusted_dir / "Stronghold Crusader Definitive Edition.exe"
            steam_exe.write_bytes(b"rogue-exe-in-steam-dir")
            untrusted_exe.write_bytes(real_exe_bytes)

            # 1. Untrusted directory with BOTH matching DLL and matching EXE hash MUST fail default check!
            self.assertFalse(
                verify_game_install_exe(
                    str(untrusted_exe),
                    expected_exe_sha256=real_exe_hash,
                    expected_native_sha256=dll_hash,
                    registered_game_dir=steam_dir,
                )
            )
            # 2. Rogue EXE inside Steam-registered directory with valid adjacent DLL MUST fail!
            self.assertFalse(
                verify_game_install_exe(
                    str(steam_exe),
                    expected_exe_sha256=real_exe_hash,
                    expected_native_sha256=dll_hash,
                    registered_game_dir=steam_dir,
                )
            )
            # 3. Genuine EXE hash + Steam-registered directory + matching DLL hash passes!
            steam_exe.write_bytes(real_exe_bytes)
            self.assertTrue(
                verify_game_install_exe(
                    str(steam_exe),
                    expected_exe_sha256=real_exe_hash,
                    expected_native_sha256=dll_hash,
                    registered_game_dir=steam_dir,
                )
            )
            # 4. Operator --game-exe pin with optional --game-exe-sha256 enforces exact digest
            self.assertTrue(
                verify_game_install_exe(str(untrusted_exe), expected_game_exe=untrusted_exe, expected_exe_sha256=real_exe_hash)
            )
            self.assertFalse(
                verify_game_install_exe(str(untrusted_exe), expected_game_exe=untrusted_exe, expected_exe_sha256="0" * 64)
            )
            self.assertEqual(len(GAME_EXE_SHA256), 64)

    def test_modloader_sessions_concurrent_error_isolation_headless_and_profile_cleanup(self):
        import app as modloader_app

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            fake_edge = root / "Microsoft" / "Edge" / "Application" / "msedge.exe"
            fake_edge.parent.mkdir(parents=True)
            fake_edge.touch()
            sessions_dir = root / "sessions"

            # 1. Concurrent sessions create distinct receipt files in sessions_dir and never clobber each other
            proc1 = MagicMock(pid=7771)
            proc2 = MagicMock(pid=7772)
            current_pid = [9001]
            with ExitStack() as stack:
                stack.enter_context(
                    patch.dict(os.environ, {"ProgramFiles(x86)": str(root), "CRUSADER_MOD_LOADER_SESSIONS_DIR": str(sessions_dir)})
                )
                popen_mock = stack.enter_context(patch.object(modloader_app.subprocess, "Popen", side_effect=[proc1, proc2]))
                stack.enter_context(patch.object(modloader_app.os, "getpid", side_effect=lambda: current_pid[0]))
                stack.enter_context(patch.object(modloader_app, "process_creation_time", side_effect=lambda pid: 1000 + int(pid)))

                with modloader_app.window_session("http://127.0.0.1:12345/a/", open_browser=True) as s1:
                    self.assertTrue(s1["automation_supported"])
                    r1 = Path(s1["receipt_path"])
                    self.assertEqual(r1.parent, sessions_dir.resolve())
                    self.assertTrue(r1.is_file())
                    current_pid[0] = 9002
                    with modloader_app.window_session("http://127.0.0.1:12346/b/", open_browser=True) as s2:
                        r2 = Path(s2["receipt_path"])
                        self.assertEqual(r2.parent, sessions_dir.resolve())
                        self.assertTrue(r2.is_file())
                        self.assertNotEqual(r1, r2)
                    self.assertFalse(r2.exists())
                    self.assertTrue(r1.is_file())
                    current_pid[0] = 9001
                self.assertFalse(r1.exists())
                self.assertEqual(popen_mock.call_count, 2)

            # 2. --no-browser writes ZERO receipts
            with patch.dict(os.environ, {"CRUSADER_MOD_LOADER_SESSIONS_DIR": str(sessions_dir)}):
                with modloader_app.window_session("http://127.0.0.1:12345/headless/", open_browser=False) as sh:
                    self.assertIsNone(sh)
                    self.assertEqual(list(sessions_dir.glob("*.json")) if sessions_dir.exists() else [], [])

            # 3. Receipt write OSError after Popen MUST NOT launch duplicate browsers
            proc3 = MagicMock(pid=7773)
            with ExitStack() as stack:
                stack.enter_context(
                    patch.dict(os.environ, {"ProgramFiles(x86)": str(root), "CRUSADER_MOD_LOADER_SESSIONS_DIR": str(sessions_dir)})
                )
                popen_mock = stack.enter_context(patch.object(modloader_app.subprocess, "Popen", return_value=proc3))
                stack.enter_context(patch.object(modloader_app, "write_session_receipt", side_effect=OSError("disk full")))
                web_open_mock = stack.enter_context(patch.object(modloader_app.webbrowser, "open"))
                stack.enter_context(patch.object(modloader_app, "process_creation_time", return_value=5000))
                info = modloader_app.open_window("http://127.0.0.1:12347/tok/")
                self.assertEqual(popen_mock.call_count, 1)
                web_open_mock.assert_not_called()
                self.assertEqual(info["browser_pid"], 7773)
                self.assertFalse(info["receipt_written"])

            # 4. Launch exception in open_window MUST clean up temporary profile_dir!
            created_profiles: list[Path] = []
            real_mkdtemp = tempfile.mkdtemp

            def _track_mkdtemp(**kwargs):
                p = Path(real_mkdtemp(**kwargs))
                created_profiles.append(p)
                return str(p)

            with ExitStack() as stack:
                stack.enter_context(patch.object(modloader_app.tempfile, "mkdtemp", side_effect=_track_mkdtemp))
                stack.enter_context(patch.object(modloader_app, "open_window", side_effect=OSError("launch boom")))
                with self.assertRaises(OSError):
                    with modloader_app.window_session("http://127.0.0.1:12349/tok/", open_browser=True, sessions_dir=sessions_dir):
                        pass
            self.assertEqual(len(created_profiles), 1)
            self.assertFalse(created_profiles[0].exists(), "Temporary profile dir leaked after launch failure!")

    def test_cmdline_parsers_reject_argument_smuggling_and_url_userinfo_spoofs(self):
        self.assertTrue(is_modloader_app_cmdline(LOADER_CMDLINE, expected_app_path=LOADER_APP_PATH))
        self.assertTrue(
            is_modloader_app_cmdline(f'"C:\\Windows\\py.exe" -3 -B "{LOADER_APP_PATH}"', expected_app_path=LOADER_APP_PATH)
        )
        self.assertTrue(is_modloader_picker_cmdline(LOADER_PICKER_CMDLINE, expected_app_path=LOADER_APP_PATH))
        for spoof_cmd in (
            f'"{LOADER_PY_EXE}" -c "import os" "{LOADER_APP_PATH}"',
            f'"{LOADER_PY_EXE}" -Bc "pass" "{LOADER_APP_PATH}"',
            f'"{LOADER_PY_EXE}" -m http.server "{LOADER_APP_PATH}"',
            f'"{LOADER_PY_EXE}" evil.py "{LOADER_APP_PATH}"',
            f'"{LOADER_PY_EXE}" evil.py "{LOADER_APP_PATH}" --pick folder',
        ):
            self.assertFalse(is_modloader_app_cmdline(spoof_cmd, expected_app_path=LOADER_APP_PATH), spoof_cmd)
            self.assertFalse(is_modloader_picker_cmdline(spoof_cmd, expected_app_path=LOADER_APP_PATH), spoof_cmd)

        self.assertIsNotNone(parse_isolated_browser_cmdline(LOADER_BROWSER_CMDLINE))
        for spoof_browser in (
            f'"{EDGE_EXE}" --app=http://127.0.0.1:@evil.com/ --user-data-dir=C:\\Temp\\u',
            f'"{EDGE_EXE}" --app=http://127.0.0.1.evil.com:8080/ --user-data-dir=C:\\Temp\\u',
            f'"{EDGE_EXE}" --app=https://127.0.0.1:8080/x/ --user-data-dir=C:\\Temp\\u',
            f'"{EDGE_EXE}" --app=http://127.0.0.1:8080/ --user-data-dir=C:\\Temp\\u',
            f'"{EDGE_EXE}" --app=http://127.0.0.1:8080/tok/',
        ):
            self.assertIsNone(parse_isolated_browser_cmdline(spoof_browser), spoof_browser)

    def test_recycled_hwnd_and_rule_and_cli_constraints(self):
        with tempfile.TemporaryDirectory() as tmp:
            backend = FakeWindowBackend(_sample_windows())
            allowlist = _make_test_allowlist(backend, sessions_dir=Path(tmp))
            with self.assertRaises(AllowlistDeniedError):
                allowlist.authorize(_sample_windows()[0], expected_pid=99999)

        for bad_rule in (
            AllowlistRule(name="bad", description="wild", title_prefixes=("*",), class_names=("X",), process_names=("p.exe",)),
            AllowlistRule(name="shell", description="shell", title_prefixes=("X",), class_names=("Progman",), process_names=("p.exe",)),
            AllowlistRule(name="no_proc", description="no proc", title_prefixes=("X",), class_names=("Y",)),
            AllowlistRule(name="no_class", description="no class", title_prefixes=("X",), process_names=("p.exe",)),
            AllowlistRule(name="no_title", description="no title", class_names=("Y",), process_names=("p.exe",)),
        ):
            with self.assertRaises(ValidationError):
                WindowAllowlist(extra_rules=[bad_rule])

        parser = build_arg_parser()
        for bad_cli in (
            ["--allow-test-class", "MyClass"],
            ["--allow-test-title-prefix", "[Test]"],
            ["--allow-test-title-prefix", "[Test]", "--allow-test-class", "MyClass"],
        ):
            args = parser.parse_args(bad_cli)
            with redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit):
                    build_extra_test_rules(args, parser)

        good_args = parser.parse_args([
            "--allow-test-title-prefix", "[CustomHarness]",
            "--allow-test-class", "CustomTestWnd",
            "--allow-test-process", "python.exe",
            "--allow-test-pid", "4321",
        ])
        rules = build_extra_test_rules(good_args, parser)
        self.assertEqual(len(rules), 1)
        self.assertEqual(rules[0].trusted_pids, (4321,))

    def test_parse_window_ref_formats(self):
        wid = make_window_id(0x00100100, 4100)
        self.assertEqual(wid, "hwnd:0x00100100:pid:4100")
        self.assertEqual(parse_window_ref(wid), (0x00100100, 4100))
        self.assertEqual(parse_window_ref("0x100100"), (0x00100100, None))
        self.assertEqual(parse_window_ref(1048832), (1048832, None))
        for bad in (0, -5, True, "", "hwnd:bad", "abc"):
            with self.assertRaises(ValidationError):
                parse_window_ref(bad)


class CoordinateAndWgcTests(unittest.TestCase):
    def test_client_px_logical_px_normalized_and_overflow_bounds(self):
        self.assertEqual(
            resolve_client_point(10, 20, client_width=300, client_height=200, dpi_scale=1.5, coordinate_space=CoordinateSpace.CLIENT_PX),
            (10, 20),
        )
        self.assertEqual(
            resolve_client_point(100, 50, client_width=300, client_height=200, dpi_scale=1.5, coordinate_space=CoordinateSpace.LOGICAL_PX),
            (150, 75),
        )
        self.assertEqual(
            resolve_client_point(0.5, 0.5, client_width=101, client_height=201, dpi_scale=1.0, coordinate_space=CoordinateSpace.NORMALIZED),
            (50, 100),
        )
        for bad_args in [
            (-1, 5, CoordinateSpace.CLIENT_PX),
            (300, 5, CoordinateSpace.CLIENT_PX),
            (1.1, 0.5, CoordinateSpace.NORMALIZED),
            (float("nan"), 10, CoordinateSpace.CLIENT_PX),
            (True, 10, CoordinateSpace.CLIENT_PX),
            (10 ** 400, 10, CoordinateSpace.CLIENT_PX),  # int -> float OverflowError guarded!
            (1e308, 10, CoordinateSpace.LOGICAL_PX),     # scaling overflow guarded!
        ]:
            with self.assertRaises(CoordinateError):
                resolve_client_point(
                    bad_args[0], bad_args[1], client_width=300, client_height=200, dpi_scale=1.5, coordinate_space=bad_args[2]
                )

        with self.assertRaises(CoordinateError):
            resolve_crop_region(
                {"x": 0, "y": 0, "width": 100, "height": 50, "extra": 1},
                client_width=400,
                client_height=200,
                dpi_scale=1.0,
            )

        virt = Rect(-1920, 0, 1920, 1080)
        self.assertEqual(screen_to_virtual_desktop_abs(-1920, 0, virt), (0, 0))
        self.assertEqual(screen_to_virtual_desktop_abs(1919, 1079, virt), (65535, 65535))

    def test_wgc_content_size_validation_sdk_iid_and_balanced_rouninitialize(self):
        frame_rect = Rect(100, 100, 600, 460)   # 500x360 visual frame
        client_rect = Rect(108, 130, 588, 450)  # 480x320 client inside frame

        # 1. Exact framed ContentSize succeeds
        self.assertEqual(
            validate_wgc_crop_rect(
                tex_width=500,
                tex_height=360,
                content_width=500,
                content_height=360,
                row_pitch=2048,
                frame_rect=frame_rect,
                client_rect=client_rect,
            ),
            (8, 30, 480, 320),
        )
        # 2. Window shrunk during capture: texture stays 500x360 while ContentSize shrunk to 400x300 -> MUST reject!
        self.assertIsNone(
            validate_wgc_crop_rect(
                tex_width=500,
                tex_height=360,
                content_width=400,
                content_height=300,
                row_pitch=2048,
                frame_rect=frame_rect,
                client_rect=client_rect,
            )
        )
        # 3. ContentSize larger than texture allocation or invalid row_pitch -> MUST reject!
        self.assertIsNone(
            validate_wgc_crop_rect(
                tex_width=400,
                tex_height=300,
                content_width=500,
                content_height=360,
                row_pitch=1600,
                frame_rect=frame_rect,
                client_rect=client_rect,
            )
        )
        self.assertIsNone(
            validate_wgc_crop_rect(
                tex_width=500,
                tex_height=360,
                content_width=500,
                content_height=360,
                row_pitch=100,
                frame_rect=frame_rect,
                client_rect=client_rect,
            )
        )
        # 4. SDK-verified IGraphicsCaptureSession3 GUID (windows.graphics.capture.h)
        expected_igcs3 = wgc_mod._GUID.from_str("f2cdd966-22ae-5ea1-9596-3a289344c3be")
        self.assertEqual(bytes(wgc_mod._IID_IGCS3), bytes(expected_igcs3))

        # 5. RoUninitialize balanced on S_OK (0) & S_FALSE (1), NOT called on RPC_E_CHANGED_MODE
        for hr_val, expect_uninit in ((0, True), (1, True), (wgc_mod._RPC_E_CHANGED_MODE, False)):
            fake_combase = MagicMock()
            fake_combase.RoInitialize.return_value = hr_val
            fake_combase.WindowsCreateString.return_value = 1  # Force early return after init
            with patch.object(wgc_mod, "_init_winrt", return_value=(fake_combase, MagicMock(), hr_val in (0, 1))):
                self.assertFalse(wgc_mod.is_wgc_supported())
                if expect_uninit:
                    fake_combase.RoUninitialize.assert_called_once()
                else:
                    fake_combase.RoUninitialize.assert_not_called()


class ShortcutAndCodecAndSafetyTests(unittest.TestCase):
    def test_shortcuts_and_physical_modifiers(self):
        self.assertEqual(parse_key("F8").vk, 0x77)
        self.assertEqual([k.canonical_name for k in parse_hotkey("Shift+Ctrl+s")], ["ctrl", "shift", "s"])
        for dangerous in ("Alt+Tab", "Alt+Shift+Tab", "Alt+Escape", "Ctrl+Escape", "Ctrl+Alt+Delete", "Ctrl+Shift+Escape", "Win+R"):
            with self.assertRaises(BlockedShortcutError):
                parse_hotkey(dangerous)
        with self.assertRaises(BlockedShortcutError):
            check_effective_chord((parse_key("Tab"),), held_modifier_vks=frozenset({VK_LMENU}))
        check_physical_modifiers_for_text(frozenset({VK_LSHIFT}))
        for mod_vk in (VK_LCONTROL, VK_LMENU, VK_LWIN):
            with self.assertRaises(BlockedShortcutError):
                check_physical_modifiers_for_text(frozenset({mod_vk}))

    def test_png_codec_roundtrip(self):
        bgra = _make_bgra_pattern(20, 12)
        rgb = bgra_to_rgb(bgra, 20, 12)
        self.assertFalse(is_blank_black_rgb(rgb))
        self.assertTrue(is_blank_black_rgb(bytes(20 * 12 * 3)))
        cropped = crop_rgb(rgb, 20, 12, CropRegion(x=4, y=2, width=8, height=6))
        png = encode_png_rgb(cropped, 8, 6)
        dw, dh, decoded_rgb = decode_png_rgb(png)
        self.assertEqual((dw, dh, decoded_rgb), (8, 6, cropped))

    def test_rate_limit_and_kill_switches(self):
        clock = FakeClock(100.0)
        with tempfile.TemporaryDirectory() as tmp:
            sentinel = Path(tmp) / "stop.kill"
            env: dict[str, str] = {}
            guard = SafetyGuard(
                SafetyConfig(max_actions_per_window=2, rate_window_seconds=5.0, max_session_actions=3, kill_switch_file=sentinel),
                clock=clock,
                env=env,
            )
            guard.acquire_action_slot("click")
            guard.acquire_action_slot("click")
            with self.assertRaises(RateLimitError):
                guard.acquire_action_slot("click")
            clock.advance(5.01)
            sentinel.write_text("STOP", encoding="utf-8")
            with self.assertRaises(SafetyTrippedError):
                guard.acquire_action_slot("click")
            sentinel.unlink()
            env["CRUSADER_GUI_MCP_KILL_SWITCH"] = "1"
            with self.assertRaises(SafetyTrippedError):
                guard.acquire_action_slot("click")


class ServiceAndMcpServerTests(unittest.TestCase):
    def setUp(self):
        self.tempdir = tempfile.TemporaryDirectory()
        self.shot_dir = Path(self.tempdir.name) / "shots"
        self.shot_dir.mkdir(parents=True, exist_ok=True)
        self.sessions_dir = Path(self.tempdir.name) / "sessions"
        self.clock = FakeClock(50.0)
        self.backend = FakeWindowBackend(_sample_windows(), foreground_hwnd=0x00100100)
        self.allowlist = _make_test_allowlist(self.backend, sessions_dir=self.sessions_dir)
        self.safety = SafetyGuard(
            SafetyConfig(max_actions_per_window=50, rate_window_seconds=10.0, kill_switch_file=None),
            clock=self.clock,
            env={},
        )
        self.fixed_time = datetime(2026, 12, 11, 22, 30, 0, tzinfo=timezone.utc)
        # Default service has global SendInput DISABLED (window-bound background_message_only default).
        self.service = CrusaderGuiService(
            self.backend,
            allowlist=self.allowlist,
            safety=self.safety,
            screenshot_dir=self.shot_dir,
            sleeper=lambda s: self.clock.advance(s),
            clock=self.clock,
            now_utc=lambda: self.fixed_time,
        )
        # Opt-in foreground service for testing --allow-foreground-sendinput guards.
        self.fg_service = CrusaderGuiService(
            self.backend,
            allowlist=self.allowlist,
            safety=self.safety,
            screenshot_dir=self.shot_dir,
            allow_foreground_sendinput=True,
            sleeper=lambda s: self.clock.advance(s),
            clock=self.clock,
            now_utc=lambda: self.fixed_time,
        )
        self.server = McpServer(self.service)
        self.game_wid = make_window_id(0x00100100, 4100)
        self.loader_wid = make_window_id(0x00100200, 4200)
        self.picker_wid = make_window_id(0x00100250, 4201)

    def tearDown(self):
        self.tempdir.cleanup()

    def test_discovery_allowlist_and_default_foreground_sendinput_disabled(self):
        listed = self.service.list_game_windows(include_minimized=True)
        self.assertEqual(listed["count"], 4)
        self.assertEqual({w["hwnd"] for w in listed["windows"]}, {0x00100100, 0x00100200, 0x00100250, 0x00100300})

        status = self.service.get_safety_status()
        self.assertFalse(status["foreground_sendinput_enabled"])
        self.assertEqual(status["default_focus_policy"], "background_message_only")

        # Global SendInput MUST fail closed by default when allow_foreground_sendinput=False!
        for policy in ("verify_allowlisted", "activate_allowlisted"):
            with self.assertRaises(FocusPolicyError) as ctx:
                self.service.click(window_id=self.game_wid, x=10, y=10, focus_policy=policy)
            self.assertEqual(ctx.exception.code, "FOREGROUND_INPUT_DISABLED")
        self.assertEqual(self.backend.events, [])

        for denied_hwnd in (0x00200100, 0x00200200, 0x00200210, 0x00200220, 0x00200250, 0x00200280, 0x00200300):
            with self.assertRaises(AllowlistDeniedError):
                self.service.get_window_info(window_id=denied_hwnd)
        with self.assertRaises(WindowNotFoundError):
            self.service.get_window_info(window_id=0x00999999)

    def test_screenshot_confinement_pinned_dirs_links_and_fail_closed_handle_lookup(self):
        outside_dir = Path(self.tempdir.name) / "outside"
        outside_dir.mkdir()
        external_target = outside_dir / "protected.png"
        external_target.write_bytes(b"ORIGINAL_SECRET")

        link_file = self.shot_dir / "evidence.png"
        ran_symlink = False
        try:
            os.symlink(str(external_target), str(link_file))
            ran_symlink = True
        except OSError:
            pass
        if ran_symlink:
            with self.assertRaises(PathPolicyError):
                self.service.capture_screenshot(window_id=self.game_wid, filename="evidence.png")
            self.assertEqual(external_target.read_bytes(), b"ORIGINAL_SECRET")

        ran_junction = False
        if os.name == "nt":
            junc_dir = self.shot_dir / "linked_sub"
            res = subprocess.run(
                ["cmd", "/c", "mklink", "/J", str(junc_dir), str(outside_dir)],
                capture_output=True,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            )
            self.assertEqual(res.returncode, 0, f"mklink /J must succeed: {res.stderr}")
            ran_junction = True
            with self.assertRaises(PathPolicyError):
                self.service.capture_screenshot(window_id=self.game_wid, output_path=r"linked_sub\escape.png")
            self.assertFalse((outside_dir / "escape.png").exists())

            with patch.object(gui_service_mod, "_final_path_for_fd", return_value=None):
                with self.assertRaises(PathPolicyError):
                    self.service.capture_screenshot(window_id=self.game_wid, filename="handle_fail.png")
            self.assertFalse((self.shot_dir / "handle_fail.png").exists())

        self.assertTrue(ran_symlink or ran_junction)

        full = self.service.capture_screenshot(window_id=self.game_wid, output_path=r"nested\castle_view.png")
        self.assertEqual((full["width"], full["height"]), (944, 532))
        self.assertEqual(inspect_png(Path(full["path"]).read_bytes())["width"], 944)

    def test_window_scoped_capture_invariance_wgc_and_bounded_printwindow_timeout(self):
        def _resize_during_capture(rec, mode):
            self.backend.windows[rec.hwnd] = RawWindowRecord(**{**rec.__dict__, "client_rect": Rect(108, 130, 900, 600)})
            return CapturedFrame(
                width=rec.client_rect.width,
                height=rec.client_rect.height,
                bgra=_make_bgra_pattern(rec.client_rect.width, rec.client_rect.height),
                method="print_window_client",
                foreground_required=False,
                focus_changed=False,
            )

        self.backend.capture_override = _resize_during_capture
        with self.assertRaises(CaptureError) as ctx:
            self.service.capture_screenshot(window_id=self.game_wid, filename="resized.png")
        self.assertEqual(ctx.exception.code, "WINDOW_STATE_CHANGED")

        if os.name == "nt":
            wb = Win32WindowBackend(init_dpi_awareness=False, print_window_timeout_s=0.2)
            game = _sample_windows()[0]
            black = bytes(game.client_rect.width * game.client_rect.height * 4)
            non_black = _make_bgra_pattern(game.client_rect.width, game.client_rect.height)

            # Hung PrintWindow under PRINT_WINDOW mode -> CAPTURE_TIMEOUT!
            with patch.object(wb, "_try_print_window_client", return_value=(None, True)):
                with self.assertRaises(CaptureError) as ctx_to:
                    wb.capture_window(game, mode=CaptureMode.PRINT_WINDOW)
                self.assertEqual(ctx_to.exception.code, "CAPTURE_TIMEOUT")

            # Hung PrintWindow under AUTO mode -> immediately falls back to WGC!
            with ExitStack() as stack:
                stack.enter_context(patch.object(wb, "_try_print_window_client", return_value=(None, True)))
                stack.enter_context(patch.object(wb, "_try_wgc_capture", return_value=non_black))
                frame = wb.capture_window(game, mode=CaptureMode.AUTO)
                self.assertEqual(frame.method, "wgc")

            # Blank PrintWindow + unavailable WGC -> ISOLATED_CAPTURE_UNAVAILABLE!
            with ExitStack() as stack:
                stack.enter_context(patch.object(wb, "_try_print_window_client", return_value=(black, False)))
                stack.enter_context(patch.object(wb, "_try_print_window_full", return_value=(black, False)))
                stack.enter_context(patch.object(wb, "_try_wgc_capture", return_value=None))
                with self.assertRaises(CaptureError) as ctx_unavail:
                    wb.capture_window(game, mode=CaptureMode.AUTO)
                self.assertEqual(ctx_unavail.exception.code, "ISOLATED_CAPTURE_UNAVAILABLE")

    def test_background_keyboard_aborts_on_mid_action_focus_shift_and_cross_pid_child(self):
        # 1. Mid-type_text focus moves from child 0x001002E1 to sibling 0x001002E2 -> ABORT immediately!
        typed: list[str] = []

        def _shift_focus_after_two(ch: str) -> None:
            typed.append(ch)
            if len(typed) == 2:
                self.backend.thread_focus_by_hwnd[0x00100200] = 0x001002E2

        self.backend.on_char_callback = _shift_focus_after_two
        with self.assertRaises(FocusPolicyError) as ctx:
            self.service.type_text(window_id=self.loader_wid, text="ABCDEF")
        self.assertEqual(ctx.exception.code, "BACKGROUND_FOCUS_CHANGED")
        self.assertEqual(typed, ["A", "B"])
        self.backend.on_char_callback = None

        # 2. Mid-press_key repeat focus shift -> ABORT immediately!
        self.backend.thread_focus_by_hwnd[0x00100200] = 0x001002E1
        downs = 0

        def _shift_after_one_key(_spec, down: bool) -> None:
            nonlocal downs
            if down:
                downs += 1
                if downs == 1:
                    self.backend.thread_focus_by_hwnd[0x00100200] = 0x001002E2

        self.backend.on_key_callback = _shift_after_one_key
        with self.assertRaises(FocusPolicyError) as ctx2:
            self.service.press_key(window_id=self.loader_wid, key="F8", repeat=4)
        self.assertEqual(ctx2.exception.code, "BACKGROUND_FOCUS_CHANGED")
        self.assertEqual(downs, 1)

        # 3. Mid-hotkey focus shift -> ABORT & release already-pressed Ctrl on ORIGINAL verified recipient (0xE1)!
        self.backend.thread_focus_by_hwnd[0x00100200] = 0x001002E1
        self.backend.events.clear()
        downs = 0
        with self.assertRaises(FocusPolicyError) as ctx3:
            self.service.hotkey(window_id=self.loader_wid, keys="Ctrl+S")
        self.assertEqual(ctx3.exception.code, "BACKGROUND_FOCUS_CHANGED")
        self.assertIn(("post_key", 0x00100200, 0x001002E1, "ctrl", VK_LCONTROL, False), self.backend.events)
        self.backend.on_key_callback = None

        # 4. Cross-process child HWND (different PID) MUST be rejected!
        self.backend.thread_focus_by_hwnd[0x00100200] = 0x001002E1
        self.backend.child_pid_override[0x001002E1] = 99999
        with self.assertRaises(FocusPolicyError) as ctx4:
            self.service.type_text(window_id=self.loader_wid, text="X")
        self.assertEqual(ctx4.exception.code, "BACKGROUND_FOCUS_UNAVAILABLE")
        self.backend.child_pid_override.clear()

    def test_foreground_indeterminate_capture_double_click_time_atomic_click_and_hotkey_cleanup(self):
        # 1. Indeterminate GetGUIThreadInfo(0) -> fails closed with CAPTURE_STATE_INDETERMINATE!
        self.backend.foreground_hwnd = 0x00100100
        self.backend.foreground_gui_state = None
        with self.assertRaises(FocusPolicyError) as ctx:
            self.fg_service.click(window_id=self.game_wid, x=10, y=10, focus_policy="verify_allowlisted")
        self.assertEqual(ctx.exception.code, "CAPTURE_STATE_INDETERMINATE")

        # 2. Active OS menu / move-size loop -> fails closed!
        self.backend.foreground_gui_state = (0, 0x7777, 0)
        with self.assertRaises(FocusPolicyError) as ctx_menu:
            self.fg_service.click(window_id=self.game_wid, x=10, y=10, focus_policy="verify_allowlisted")
        self.assertEqual(ctx_menu.exception.code, "FOREGROUND_MENU_CONFLICT")
        self.backend.foreground_gui_state = (0, 0, 0)

        # 3. Zero-hold foreground click uses single atomic SendInput(3, [MOVE, DOWN, UP])!
        self.backend.events.clear()
        self.fg_service.click(window_id=self.game_wid, x=10, y=10, hold_ms=0, focus_policy="verify_allowlisted")
        self.assertEqual(self.backend.events, [("send_mouse_click_atomic", 118, 140, "left")])

        # 4. Foreground double_click rejects hold_ms + interval_ms > GetDoubleClickTime() BEFORE touching input!
        self.backend.double_click_time_ms = 500
        self.backend.events.clear()
        with self.assertRaises(ValidationError):
            self.fg_service.double_click(
                window_id=self.game_wid, x=10, y=10, hold_ms=300, interval_ms=250, focus_policy="verify_allowlisted"
            )
        self.assertEqual(self.backend.events, [])

        dbl_ok = self.fg_service.double_click(
            window_id=self.game_wid, x=10, y=10, hold_ms=20, interval_ms=60, focus_policy="verify_allowlisted"
        )
        self.assertEqual(dbl_ok["double_click_time_ms"], 500)
        self.assertTrue(dbl_ok["within_double_click_time"])

        # 5. Hotkey cleanup releases ALL remaining pressed keys even if releasing the first key fails!
        self.backend.events.clear()
        self.backend.fail_key_up_vks = {ord("S")}
        with self.assertRaises(OSError):
            self.fg_service.hotkey(window_id=self.game_wid, keys="Ctrl+Shift+S", focus_policy="verify_allowlisted")
        self.backend.fail_key_up_vks.clear()
        # Even though releasing 'S' raised OSError, BOTH 'shift' AND 'ctrl' MUST still have been released!
        key_ups = [ev[1] for ev in self.backend.events if ev[0] == "send_key" and ev[3] is False]
        self.assertEqual(key_ups, ["s", "shift", "ctrl"])

    def test_mcp_stdio_survives_overflow_bad_paths_surrogates_and_null_args(self):
        # Craft raw JSONL requests covering numeric overflow, invalid path syntax, null region, delta=0, lone surrogate,
        # followed by a valid ping proving stdio stays alive and responsive!
        huge_int_req = (
            '{"jsonrpc":"2.0","id":1,"method":"tools/call","params":'
            f'{{"name":"click","arguments":{{"window_id":"{self.game_wid}","x":' + ("9" * 400) + ',"y":10}}}\n'
        )
        huge_float_req = (
            '{"jsonrpc":"2.0","id":8,"method":"tools/call","params":'
            f'{{"name":"click","arguments":{{"window_id":"{self.game_wid}","x":1e308,"y":10,"coordinate_space":"logical_px"}}}}}}\n'
        )
        bad_path_req = (
            '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":'
            f'{{"name":"capture_screenshot","arguments":{{"window_id":"{self.game_wid}","output_path":"bad\\u0000.png"}}}}}}\n'
        )
        ads_path_req = (
            '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":'
            f'{{"name":"capture_screenshot","arguments":{{"window_id":"{self.game_wid}","output_path":"shot.png:ads"}}}}}}\n'
        )
        null_region_req = (
            '{"jsonrpc":"2.0","id":4,"method":"tools/call","params":'
            f'{{"name":"capture_screenshot","arguments":{{"window_id":"{self.game_wid}","region":null}}}}}}\n'
        )
        zero_scroll_req = (
            '{"jsonrpc":"2.0","id":5,"method":"tools/call","params":'
            f'{{"name":"scroll","arguments":{{"window_id":"{self.game_wid}","delta":0}}}}}}\n'
        )
        surrogate_req = (
            '{"jsonrpc":"2.0","id":6,"method":"tools/call","params":'
            f'{{"name":"type_text","arguments":{{"window_id":"{self.game_wid}","text":"\\uD800"}}}}}}\n'
        )
        ping_req = '{"jsonrpc":"2.0","id":7,"method":"ping"}\n'

        raw_in = (
            huge_int_req + huge_float_req + bad_path_req + ads_path_req + null_region_req + zero_scroll_req + surrogate_req + ping_req
        ).encode("utf-8")
        out = io.BytesIO()
        run_stdio_server(self.server, stdin=io.BytesIO(raw_in), stdout=out)
        responses = [json.loads(line) for line in out.getvalue().decode("utf-8").splitlines()]
        self.assertEqual([r["id"] for r in responses], [1, 8, 2, 3, 4, 5, 6, 7])
        for err_resp in responses[:7]:
            self.assertTrue(err_resp["result"]["isError"], err_resp)
        self.assertEqual(responses[7]["result"], {})  # Final ping succeeded cleanly!
        self.assertEqual(self.safety.status()["total_session_actions"], 0)
        self.assertEqual(self.backend.events, [])

        # Verify schema defaults: focus_policy defaults to window-bound background_message_only
        click_schema = next(t for t in TOOL_DEFINITIONS if t["name"] == "click")
        self.assertEqual(click_schema["inputSchema"]["properties"]["focus_policy"]["default"], "background_message_only")

    def test_win32_ctypes_structure_sizes(self):
        expected_input = 40 if struct.calcsize("P") == 8 else 28
        self.assertEqual(ctypes.sizeof(INPUT), expected_input)
        self.assertEqual(ctypes.sizeof(BITMAPINFOHEADER), 40)
        if os.name == "nt":
            self.assertEqual(ctypes.sizeof(MONITORINFOEXW), 104)
            wb = Win32WindowBackend(init_dpi_awareness=False)
            posted: list[tuple] = []
            wb._user32.PostMessageW = lambda hwnd, msg, wp, lp: posted.append((hwnd, msg, wp, lp)) or True
            wb.post_char(0x1234, "\U0001F3F0", target_hwnd=0x5678)
            self.assertEqual([(h, m, wp) for h, m, wp, _ in posted], [(0x5678, WM_CHAR, 0xD83C), (0x5678, WM_CHAR, 0xDFF0)])


if __name__ == "__main__":
    unittest.main()
