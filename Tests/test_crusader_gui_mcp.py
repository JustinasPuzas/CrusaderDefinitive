"""Unit and regression tests for Tools/CrusaderGuiMcp (py -3 -B -m unittest discover -s Tests -v)."""
from __future__ import annotations

from contextlib import ExitStack, redirect_stderr
import ctypes
from datetime import datetime, timezone
import hashlib
import http.client
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from unittest.mock import MagicMock, patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(ROOT / "ModLoader"))

from Shared.loader_session import (
    PICKER_TITLES,
    SESSION_HINT_VERSION,
    build_session_hint_payload,
    fetch_live_loader_session,
    is_modloader_app_cmdline,
    is_modloader_picker_cmdline,
    normalize_path,
    parse_isolated_browser_cmdline,
    parse_loopback_attestation_url,
    url_sha256,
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
    WIN32_EDIT_CHORDS,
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
    FocusPolicy,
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
    GUITHREADINFO,
    JOBOBJECT_EXTENDED_LIMIT_INFORMATION,
    MIB_TCPROW_OWNER_PID,
    MONITORINFOEXW,
    SMTO_ABORTIFHUNG,
    SMTO_BLOCK,
    WM_CHAR,
    Win32WindowBackend,
    _EDIT_CHORD_TIMEOUT_MS,
    _PrintWindowSubprocessWorker,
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
LOADER_PORT = 51234
LOADER_APP_URL = f"http://127.0.0.1:{LOADER_PORT}/action-secret-xyz/"
LOADER_ATTESTATION_URL = f"http://127.0.0.1:{LOADER_PORT}/attestation/readonly-token-abc123"
LOADER_USER_DATA_DIR = r"C:\Temp\crusader-modloader-edge-abc"
LOADER_BROWSER_CMDLINE = (
    f'"{EDGE_EXE}" --app={LOADER_APP_URL} '
    f'--user-data-dir={LOADER_USER_DATA_DIR} --window-size=1320,880'
)


def _default_live_loader_session() -> dict:
    return {
        "version": SESSION_HINT_VERSION,
        "loader_pid": 4199,
        "loader_creation_time": 900001,
        "loader_script": str(LOADER_APP_PATH),
        "port": LOADER_PORT,
        "app_url_sha256": url_sha256(LOADER_APP_URL),
        "launch_mode": "isolated_browser",
        "automation_supported": True,
        "fallback": None,
        "reason": None,
        "hint_published": True,
        "hint_error": None,
        "browser": {
            "pid": 4200,
            "creation_time": 900002,
            "exe": EDGE_EXE,
            "user_data_dir": LOADER_USER_DATA_DIR,
        },
        "active_pickers": [
            {
                "pid": 4201,
                "creation_time": 900003,
                "kind": "folder",
                "title": PICKER_TITLES["folder"],
            }
        ],
    }


class FakeWindowBackend:
    """In-memory strictly HWND-bound WindowBackend mock for deterministic CI tests."""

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
        self.loopback_listeners: dict[int, int] = {LOADER_PORT: 4199}
        self.live_sessions: dict[str, dict] = {LOADER_ATTESTATION_URL: _default_live_loader_session()}
        self.foreground_hwnd = foreground_hwnd
        self.foreground_gui_state: tuple[int, int, int] | None = (0, 0, 0)
        self.double_click_time_ms = 500
        self.hit_override_by_point: dict[tuple[int, int], tuple[int, int]] = {}
        self.hit_sequence: list[tuple[int, int]] = []
        self.virtual_screen = Rect(-1920, 0, 1920, 1080)
        self.events: list[tuple] = []
        self.capture_override = None
        self.wgc_supported = True
        self._active_pw_workers = 0
        self.active_modifier_vks: frozenset[int] = frozenset()
        self.thread_focus_by_hwnd: dict[int, int] = {0x00100200: 0x001002E1}
        self.has_children_by_hwnd: dict[int, bool] = {0x00100200: True}
        self.descendants_by_root: dict[int, set[int]] = {
            0x00100200: {0x00100200, 0x001002E1, 0x001002E2, 0xC1, 0xC2},
        }
        self.window_classes_by_hwnd: dict[int, str] = {
            0x00100100: "UnityWndClass",
            0x00100200: "Chrome_WidgetWin_1",
            0x001002E1: "Edit",
            0x001002E2: "Edit",
        }
        self.child_pid_override: dict[int, int] = {}
        self.child_resolver = lambda hwnd, cx, cy: hwnd
        self.on_char_callback = None
        self.on_key_callback = None
        self.on_move_callback = None
        self.fail_key_up_vks: set[int] = set()
        self.fail_edit_chord_exc: BaseException | None = None

    @property
    def active_print_window_workers(self) -> int:
        return self._active_pw_workers

    def close(self) -> None:
        pass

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

    def fetch_session(self, attestation_url: str) -> dict | None:
        return self.live_sessions.get(attestation_url)

    def get_foreground_hwnd(self) -> int:
        return self.foreground_hwnd

    def get_hit_hwnd_at_point(self, screen_x: int, screen_y: int) -> tuple[int, int]:
        if self.hit_sequence:
            return self.hit_sequence.pop(0)
        if (screen_x, screen_y) in self.hit_override_by_point:
            return self.hit_override_by_point[(screen_x, screen_y)]
        return self.foreground_hwnd, self.foreground_hwnd

    def get_window_class_name(self, hwnd: int) -> str:
        if hwnd in self.window_classes_by_hwnd:
            return self.window_classes_by_hwnd[hwnd]
        rec = self.windows.get(hwnd)
        return rec.class_name if rec is not None else ""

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

    def post_key(
        self,
        hwnd: int,
        key: KeySpec,
        *,
        down: bool,
        target_hwnd: int | None = None,
    ) -> None:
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

    def post_edit_control_chord(self, hwnd: int, chord_name: str, *, target_hwnd: int) -> str:
        if self.fail_edit_chord_exc is not None:
            raise self.fail_edit_chord_exc
        key = chord_name.strip().lower()
        msg_name = WIN32_EDIT_CHORDS[key][0]
        self.events.append(("post_edit_control_chord", hwnd, target_hwnd, key, msg_name))
        return msg_name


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
            title=PICKER_TITLES["folder"],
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
            command_line=LOADER_PICKER_CMDLINE,
            title=PICKER_TITLES["folder"],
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
    hint = build_session_hint_payload(
        loader_pid=4199,
        loader_creation_time=900001,
        loader_exe=LOADER_PY_EXE,
        loader_script=str(LOADER_APP_PATH),
        port=LOADER_PORT,
        attestation_url=LOADER_ATTESTATION_URL,
        launch_mode="isolated_browser",
        automation_supported=True,
    )
    write_session_receipt(hint, sessions_dir=sessions_dir)
    return WindowAllowlist(
        game_exe_verifier=lambda exe: normalize_path(exe) == normalize_path(GAME_EXE_PATH),
        expected_loader_app=LOADER_APP_PATH,
        sessions_dir=sessions_dir,
        process_lookup=backend.get_process_identity,
        loopback_listener_lookup=backend.get_loopback_listener_pid,
        session_fetcher=backend.fetch_session,
    )


class AllowlistTests(unittest.TestCase):
    def test_live_tcp_attested_sessions_allow_registered_and_reject_spoofed_ppid_or_forged_hint(self):
        with tempfile.TemporaryDirectory() as tmp:
            sessions_dir = Path(tmp) / "sessions"
            backend = FakeWindowBackend(_sample_windows())

            # Persisting action URL into a session hint MUST be rejected!
            with self.assertRaises(ValueError):
                write_session_receipt(
                    {
                        "version": SESSION_HINT_VERSION,
                        "loader_pid": 4199,
                        "loader_creation_time": 900001,
                        "app_url": LOADER_APP_URL,
                    },
                    sessions_dir=sessions_dir,
                )

            # Forge a read-only hint pointing at an unrelated listener owned by explorer.exe (5300)
            backend.loopback_listeners[59999] = 5300
            write_session_receipt(
                build_session_hint_payload(
                    loader_pid=5300,
                    loader_creation_time=800000,
                    loader_exe=r"C:\Windows\explorer.exe",
                    loader_script=str(LOADER_APP_PATH),
                    port=59999,
                    attestation_url="http://127.0.0.1:59999/attestation/forged-token-123",
                    launch_mode="isolated_browser",
                    automation_supported=True,
                ),
                sessions_dir=sessions_dir,
            )
            allowlist = _make_test_allowlist(backend, sessions_dir=sessions_dir)
            windows = {w.hwnd: w for w in _sample_windows()}

            self.assertEqual(allowlist.authorize(windows[0x00100100]).matched_rule, "crusader_de")
            self.assertEqual(allowlist.authorize(windows[0x00100200]).matched_rule, "crusader_mod_loader")
            self.assertEqual(allowlist.authorize(windows[0x00100250]).matched_rule, "crusader_mod_loader_picker")
            self.assertEqual(allowlist.authorize(windows[0x00100300]).matched_rule, "test_harness")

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

            # Mismatched app_url_sha256 commitment rejects the browser without ever disclosing action URL!
            backend.live_sessions[LOADER_ATTESTATION_URL]["app_url_sha256"] = "0" * 64
            with self.assertRaises(AllowlistDeniedError):
                allowlist.authorize(windows[0x00100200])
            backend.live_sessions[LOADER_ATTESTATION_URL]["app_url_sha256"] = url_sha256(LOADER_APP_URL)

            # Unbound process_lookup or loopback_listener_lookup MUST fail closed!
            unbound = WindowAllowlist(expected_loader_app=LOADER_APP_PATH, sessions_dir=sessions_dir)
            with self.assertRaises(AllowlistDeniedError):
                unbound.authorize(windows[0x00100200])
            with self.assertRaises(AllowlistDeniedError):
                unbound.authorize(windows[0x00100250])

            # If TCP listener port is no longer owned by live ModLoader/app.py, both browser and picker fail!
            backend.loopback_listeners[LOADER_PORT] = 5300
            with self.assertRaises(AllowlistDeniedError):
                allowlist.authorize(windows[0x00100200])
            with self.assertRaises(AllowlistDeniedError):
                allowlist.authorize(windows[0x00100250])

    def test_live_modloader_readonly_attestation_idle_shutdown_and_no_browser_pickers(self):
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

            server = stack.enter_context(
                modloader_app.LocalServer(modloader_app.LibraryWindow(Installation(game, tmp / "profile")))
            )
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            stack.callback(thread.join)
            stack.callback(server.shutdown)

            if os.name == "nt":
                wb = Win32WindowBackend(init_dpi_awareness=False)
                stack.callback(wb.close)
                self.assertEqual(wb.get_loopback_listener_pid(server.server_port), os.getpid())

            # 1. Separate read-only attestation capability: NEVER exposes action URL/prefix, rejects POST/state!
            self.assertNotIn(server.prefix.strip("/"), server.attestation_url)
            self.assertIsNotNone(parse_loopback_attestation_url(server.attestation_url))
            conn = http.client.HTTPConnection(server.host_port, timeout=3)
            try:
                conn.request("POST", server.attestation_path, body="{}", headers={"Origin": server.origin, "Content-Type": "application/json"})
                self.assertEqual(conn.getresponse().status, 403)
                conn.request("GET", f"/{server.attestation_token}/api/state", headers={"Host": server.host_port})
                self.assertEqual(conn.getresponse().status, 404)
            finally:
                conn.close()

            # 2. --no-browser publishes lifecycle-bound read-only hint (NO action URL) enabling picker discovery!
            with modloader_app.window_session(server.url, open_browser=False, sessions_dir=sessions_dir, server=server) as nb:
                self.assertEqual(nb["launch_mode"], "no_browser")
                self.assertTrue(nb["hint_published"])
                hint_path = Path(nb["hint_path"])
                hint_text = hint_path.read_text(encoding="utf-8")
                self.assertNotIn(server.prefix.strip("/"), hint_text)
                self.assertNotIn("app_url", hint_text)
                self.assertIn(server.attestation_url, hint_text)

                picker_created = server.loader_creation_time + 100
                unreg = server.register_picker(8801, picker_created, "folder", PICKER_TITLES["folder"])
                try:
                    live = fetch_live_loader_session(server.attestation_url)
                    self.assertIsNotNone(live)
                    self.assertNotIn("app_url", live)
                    self.assertEqual(live["app_url_sha256"], url_sha256(server.url))
                    self.assertEqual(len(live["active_pickers"]), 1)

                    picker_rec = RawWindowRecord(
                        hwnd=0x00100255,
                        pid=8801,
                        process_name="python.exe",
                        process_path=LOADER_PY_EXE,
                        process_creation_time=picker_created,
                        command_line=LOADER_PICKER_CMDLINE,
                        title=PICKER_TITLES["folder"],
                        class_name="#32770",
                        window_rect=Rect(0, 0, 500, 400),
                        client_rect=Rect(0, 0, 500, 400),
                        dpi=96,
                        is_visible=True,
                        is_minimized=False,
                        is_maximized=False,
                        is_foreground=False,
                    )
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
                    # Registered picker IS authorized in --no-browser mode!
                    self.assertEqual(al.authorize(picker_rec).matched_rule, "crusader_mod_loader_picker")
                finally:
                    unreg()
                self.assertEqual(fetch_live_loader_session(server.attestation_url)["active_pickers"], [])
            # Hint file is removed cleanly when --no-browser window_session exits!
            self.assertFalse(hint_path.exists())

            # 3. Default-browser fallback & hint publish failure surface cleanly across state, attestation, stderr & MCP!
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
                            self.assertTrue(fb["hint_published"])
                            self.assertIn("excluded from GUI MCP automation", stderr_buf.getvalue())
                            state = server.window.state()
                            self.assertFalse(state["automation"]["supported"])
                            self.assertTrue(state["automation"]["hint_published"])
                            self.assertTrue(any("excluded from GUI MCP automation" in msg for msg in state["issues"]))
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

            # Simulate hint-publishing OSError and verify clear runtime status exposure!
            err_stderr = io.StringIO()
            with patch.object(modloader_app, "write_session_receipt", side_effect=OSError("read-only dir")):
                with redirect_stderr(err_stderr):
                    with modloader_app.window_session(server.url, open_browser=False, sessions_dir=sessions_dir, server=server) as failed_hint:
                        self.assertFalse(failed_hint["hint_published"])
                        self.assertIn("read-only dir", failed_hint["hint_error"])
                        self.assertIn("Failed to publish automation discovery hint", err_stderr.getvalue())
                        st_err = server.window.state()
                        self.assertFalse(st_err["automation"]["hint_published"])
                        self.assertIn("read-only dir", st_err["automation"]["hint_error"])
                        self.assertTrue(any("discovery hint" in msg for msg in st_err["issues"]))

        # 4. Continuous read-only attestation polling MUST NOT keep serve_window() alive after browser closes!
        with ExitStack() as stack:
            tmp2 = Path(stack.enter_context(tempfile.TemporaryDirectory()))
            game2 = tmp2 / "game"
            (game2 / DATA / "Managed").mkdir(parents=True)
            (game2 / GAME_EXE).touch()
            (game2 / DATA / "Managed" / "Assembly-CSharp.dll").touch()
            idle_server = stack.enter_context(
                modloader_app.LocalServer(modloader_app.LibraryWindow(Installation(game2, tmp2 / "profile")))
            )
            exited = threading.Event()

            def _run_idle_server() -> None:
                try:
                    idle_server.serve_window(idle_timeout_s=0.3)
                finally:
                    exited.set()

            srv_thread = threading.Thread(target=_run_idle_server, daemon=True)
            srv_thread.start()
            polls = 0
            deadline = time.monotonic() + 2.0
            while not exited.is_set() and time.monotonic() < deadline:
                res = fetch_live_loader_session(idle_server.attestation_url, timeout_s=0.2)
                if res is not None:
                    polls += 1
                time.sleep(0.025)
            srv_thread.join(timeout=2.0)
            self.assertTrue(exited.is_set(), "Attestation polling prevented ModLoader idle shutdown!")
            self.assertGreaterEqual(polls, 2, "Expected at least 2 live attestation polls before idle shutdown")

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

            self.assertFalse(
                verify_game_install_exe(
                    str(untrusted_exe),
                    expected_exe_sha256=real_exe_hash,
                    expected_native_sha256=dll_hash,
                    registered_game_dir=steam_dir,
                )
            )
            self.assertFalse(
                verify_game_install_exe(
                    str(steam_exe),
                    expected_exe_sha256=real_exe_hash,
                    expected_native_sha256=dll_hash,
                    registered_game_dir=steam_dir,
                )
            )
            steam_exe.write_bytes(real_exe_bytes)
            self.assertTrue(
                verify_game_install_exe(
                    str(steam_exe),
                    expected_exe_sha256=real_exe_hash,
                    expected_native_sha256=dll_hash,
                    registered_game_dir=steam_dir,
                )
            )
            self.assertTrue(
                verify_game_install_exe(str(untrusted_exe), expected_game_exe=untrusted_exe, expected_exe_sha256=real_exe_hash)
            )
            self.assertFalse(
                verify_game_install_exe(str(untrusted_exe), expected_game_exe=untrusted_exe, expected_exe_sha256="0" * 64)
            )
            self.assertEqual(len(GAME_EXE_SHA256), 64)

    def test_modloader_sessions_concurrent_error_isolation_and_profile_cleanup(self):
        import app as modloader_app

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            fake_edge = root / "Microsoft" / "Edge" / "Application" / "msedge.exe"
            fake_edge.parent.mkdir(parents=True)
            fake_edge.touch()
            sessions_dir = root / "sessions"

            proc1 = MagicMock(pid=7771)
            proc2 = MagicMock(pid=7772)
            srv1 = MagicMock(
                loader_pid=9001,
                loader_creation_time=10001,
                server_port=12345,
                attestation_url="http://127.0.0.1:12345/attestation/tok-session-1",
            )
            srv2 = MagicMock(
                loader_pid=9002,
                loader_creation_time=10002,
                server_port=12346,
                attestation_url="http://127.0.0.1:12346/attestation/tok-session-2",
            )
            with ExitStack() as stack:
                stack.enter_context(
                    patch.dict(os.environ, {"ProgramFiles(x86)": str(root), "CRUSADER_MOD_LOADER_SESSIONS_DIR": str(sessions_dir)})
                )
                popen_mock = stack.enter_context(patch.object(modloader_app.subprocess, "Popen", side_effect=[proc1, proc2]))
                stack.enter_context(patch.object(modloader_app, "process_creation_time", side_effect=lambda pid: 1000 + int(pid)))

                with modloader_app.window_session("http://127.0.0.1:12345/a/", open_browser=True, server=srv1) as s1:
                    self.assertTrue(s1["automation_supported"])
                    self.assertTrue(s1["hint_published"])
                    r1 = Path(s1["hint_path"])
                    self.assertTrue(r1.is_file())
                    with modloader_app.window_session("http://127.0.0.1:12346/b/", open_browser=True, server=srv2) as s2:
                        r2 = Path(s2["hint_path"])
                        self.assertTrue(r2.is_file())
                        self.assertNotEqual(r1, r2)
                    self.assertFalse(r2.exists())
                    self.assertTrue(r1.is_file())
                self.assertFalse(r1.exists())
                self.assertEqual(popen_mock.call_count, 2)

            # Hint write OSError after Popen MUST NOT launch duplicate browsers!
            proc3 = MagicMock(pid=7773)
            with ExitStack() as stack:
                stack.enter_context(
                    patch.dict(os.environ, {"ProgramFiles(x86)": str(root), "CRUSADER_MOD_LOADER_SESSIONS_DIR": str(sessions_dir)})
                )
                popen_mock = stack.enter_context(patch.object(modloader_app.subprocess, "Popen", return_value=proc3))
                stack.enter_context(patch.object(modloader_app, "write_session_receipt", side_effect=OSError("disk full")))
                web_open_mock = stack.enter_context(patch.object(modloader_app.webbrowser, "open"))
                stack.enter_context(patch.object(modloader_app, "process_creation_time", return_value=5000))
                info = modloader_app.open_window(
                    "http://127.0.0.1:12347/tok/",
                    attestation_url="http://127.0.0.1:12347/attestation/tok-session-3",
                )
                self.assertEqual(popen_mock.call_count, 1)
                web_open_mock.assert_not_called()
                self.assertEqual(info["browser_pid"], 7773)
                self.assertFalse(info["hint_published"])

            # Launch exception in open_window MUST clean up temporary profile_dir!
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

        for bad_att in (
            "http://127.0.0.1:51234/action-secret/",
            "http://127.0.0.1:51234/attestation/tok?x=1",
            "http://127.0.0.1:51234/attestation/a/b",
            "http://127.0.0.1:@evil.com/attestation/abcdef1234",
            "https://127.0.0.1:51234/attestation/abcdef1234",
        ):
            self.assertIsNone(parse_loopback_attestation_url(bad_att), bad_att)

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
        # Pinning --allow-test-pid tightens the rule and MUST keep require_harness_marker=True!
        self.assertTrue(rules[0].require_harness_marker)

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
            (10 ** 400, 10, CoordinateSpace.CLIENT_PX),
            (1e308, 10, CoordinateSpace.LOGICAL_PX),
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
        frame_rect = Rect(100, 100, 600, 460)
        client_rect = Rect(108, 130, 588, 450)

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
        expected_igcs3 = wgc_mod._GUID.from_str("f2cdd966-22ae-5ea1-9596-3a289344c3be")
        self.assertEqual(bytes(wgc_mod._IID_IGCS3), bytes(expected_igcs3))

        for hr_val, expect_uninit in ((0, True), (1, True), (wgc_mod._RPC_E_CHANGED_MODE, False)):
            fake_combase = MagicMock()
            fake_combase.RoInitialize.return_value = hr_val
            fake_combase.WindowsCreateString.return_value = 1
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
        self.service = CrusaderGuiService(
            self.backend,
            allowlist=self.allowlist,
            safety=self.safety,
            screenshot_dir=self.shot_dir,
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

    def test_discovery_allowlist_and_strict_hwnd_bound_policies(self):
        listed = self.service.list_game_windows(include_minimized=True)
        self.assertEqual(listed["count"], 4)
        self.assertEqual({w["hwnd"] for w in listed["windows"]}, {0x00100100, 0x00100200, 0x00100250, 0x00100300})

        status = self.service.get_safety_status()
        self.assertFalse(status["global_sendinput_enabled"])
        self.assertFalse(status["attach_thread_input_enabled"])
        self.assertEqual(status["default_focus_policy"], "background_message_only")
        self.assertEqual(status["supported_focus_policies"], ["background_message_only", "verify_allowlisted"])
        self.assertEqual(status["input_delivery_capabilities"]["pointer"], "hwnd_post_message")
        self.assertEqual(status["input_delivery_capabilities"]["modifier_chords"]["other_targets"], "unsupported_fail_closed")

        # Removed activate_allowlisted policy fails validation with zero backend calls!
        with self.assertRaises(ValidationError):
            self.service.click(window_id=self.game_wid, x=10, y=10, focus_policy="activate_allowlisted")
        self.assertEqual(self.backend.events, [])

        # Global SendInput and AttachThreadInput methods MUST NOT exist on Win32WindowBackend!
        for forbidden_attr in (
            "send_mouse_move",
            "send_mouse_button",
            "send_key",
            "send_unicode_char",
            "activate_window",
            "run_with_target_thread_modifiers",
        ):
            self.assertFalse(hasattr(Win32WindowBackend, forbidden_attr), forbidden_attr)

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

            # Ancestor junction on configured screenshot root fails closed!
            anc_junc = Path(self.tempdir.name) / "junc_ancestor"
            res_anc = subprocess.run(
                ["cmd", "/c", "mklink", "/J", str(anc_junc), str(outside_dir)],
                capture_output=True,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            )
            self.assertEqual(res_anc.returncode, 0, f"mklink /J ancestor must succeed: {res_anc.stderr}")
            svc_junc = CrusaderGuiService(
                self.backend,
                allowlist=self.allowlist,
                safety=self.safety,
                screenshot_dir=anc_junc / "sub",
                sleeper=lambda s: self.clock.advance(s),
                clock=self.clock,
                now_utc=lambda: self.fixed_time,
            )
            with self.assertRaises(PathPolicyError):
                svc_junc.capture_screenshot(window_id=self.game_wid, filename="anc_escape.png")
            self.assertFalse((outside_dir / "sub" / "anc_escape.png").exists())

            # Mismatched canonical root identity (simulating ancestor redirection before open) fails closed!
            with self.assertRaises(PathPolicyError):
                gui_service_mod._write_confined_png(
                    self.shot_dir,
                    self.shot_dir / "redir.png",
                    b"PNG",
                    expected_root_path=outside_dir,
                )
            self.assertFalse((self.shot_dir / "redir.png").exists())
            self.assertFalse((outside_dir / "redir.png").exists())

            # Swapping/recreating screenshot_dir after service startup changes its NTFS File ID -> fail closed!
            swapped_dir = Path(self.tempdir.name) / "swapped_shots"
            swapped_dir.mkdir()
            svc_pinned = CrusaderGuiService(
                self.backend,
                allowlist=self.allowlist,
                safety=self.safety,
                screenshot_dir=swapped_dir,
                sleeper=lambda s: self.clock.advance(s),
                clock=self.clock,
                now_utc=lambda: self.fixed_time,
            )
            ok_before = svc_pinned.capture_screenshot(window_id=self.game_wid, filename="before_swap.png")
            self.assertTrue(Path(ok_before["path"]).is_file())
            Path(ok_before["path"]).unlink()
            swapped_dir.rmdir()
            swapped_dir.mkdir()  # Fresh directory at same pathname -> different NTFS file index!
            with self.assertRaises(PathPolicyError):
                svc_pinned.capture_screenshot(window_id=self.game_wid, filename="after_swap.png")
            self.assertFalse((swapped_dir / "after_swap.png").exists())

            # Deferred nested root: creating a legitimate intermediate dir after startup MUST succeed on first
            # capture and then pin the created root's NTFS File ID, while turning the intermediate dir into a
            # junction MUST fail closed!
            late_mid = Path(self.tempdir.name) / "late_mid"
            late_root = late_mid / "shots"
            svc_deferred = CrusaderGuiService(
                self.backend,
                allowlist=self.allowlist,
                safety=self.safety,
                screenshot_dir=late_root,
                sleeper=lambda s: self.clock.advance(s),
                clock=self.clock,
                now_utc=lambda: self.fixed_time,
            )
            late_mid.mkdir()  # Created legitimately between startup and first screenshot!
            ok_late = svc_deferred.capture_screenshot(window_id=self.game_wid, filename="first_late.png")
            self.assertTrue(Path(ok_late["path"]).is_file())
            self.assertEqual(Path(ok_late["path"]).parent.resolve(), late_root.resolve())
            Path(ok_late["path"]).unlink()
            late_root.rmdir()
            late_root.mkdir()  # Swap after first capture -> pinned File ID rejects!
            with self.assertRaises(PathPolicyError):
                svc_deferred.capture_screenshot(window_id=self.game_wid, filename="after_late_swap.png")
            self.assertFalse((late_root / "after_late_swap.png").exists())

            junc_mid = Path(self.tempdir.name) / "junc_mid"
            svc_junc_mid = CrusaderGuiService(
                self.backend,
                allowlist=self.allowlist,
                safety=self.safety,
                screenshot_dir=junc_mid / "shots",
                sleeper=lambda s: self.clock.advance(s),
                clock=self.clock,
                now_utc=lambda: self.fixed_time,
            )
            res_mid = subprocess.run(
                ["cmd", "/c", "mklink", "/J", str(junc_mid), str(outside_dir)],
                capture_output=True,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            )
            self.assertEqual(res_mid.returncode, 0, f"mklink /J junc_mid must succeed: {res_mid.stderr}")
            with self.assertRaises(PathPolicyError):
                svc_junc_mid.capture_screenshot(window_id=self.game_wid, filename="junc_mid_escape.png")
            self.assertFalse((outside_dir / "shots" / "junc_mid_escape.png").exists())

        self.assertTrue(ran_symlink or ran_junction)

        full = self.service.capture_screenshot(window_id=self.game_wid, output_path=r"nested\castle_view.png")
        self.assertEqual((full["width"], full["height"]), (944, 532))
        self.assertEqual(inspect_png(Path(full["path"]).read_bytes())["width"], 944)

        # Live Mod Loader browser navigation changing title immediately revokes authorization!
        loader_rec = self.backend.windows[0x00100200]
        self.backend.windows[0x00100200] = RawWindowRecord(**{**loader_rec.__dict__, "title": "Example Domain"})
        try:
            with self.assertRaises(AllowlistDeniedError):
                self.service.get_window_info(window_id=self.loader_wid)
        finally:
            self.backend.windows[0x00100200] = loader_rec

    def test_window_scoped_capture_invariance_wgc_and_bounded_printwindow_workers(self):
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
            wb = Win32WindowBackend(init_dpi_awareness=False, print_window_timeout_s=0.15)
            self.addCleanup(wb.close)
            game = _sample_windows()[0]
            black = bytes(game.client_rect.width * game.client_rect.height * 4)
            non_black = _make_bgra_pattern(game.client_rect.width, game.client_rect.height)

            # 1. Explicit PRINT_WINDOW timeout MUST include foreground_required=True metadata!
            with patch.object(wb, "_try_print_window_client", return_value=(None, True)):
                with self.assertRaises(CaptureError) as ctx_to:
                    wb.capture_window(game, mode=CaptureMode.PRINT_WINDOW)
                self.assertEqual(ctx_to.exception.code, "CAPTURE_TIMEOUT")
                self.assertTrue(ctx_to.exception.details.get("foreground_required"))

            # 2. Hung PrintWindow under AUTO mode -> immediately falls back to WGC!
            with ExitStack() as stack:
                stack.enter_context(patch.object(wb, "_try_print_window_client", return_value=(None, True)))
                stack.enter_context(patch.object(wb, "_try_wgc_capture", return_value=non_black))
                frame = wb.capture_window(game, mode=CaptureMode.AUTO)
                self.assertEqual(frame.method, "wgc")

            # 3. Blank PrintWindow + unavailable WGC -> ISOLATED_CAPTURE_UNAVAILABLE!
            with ExitStack() as stack:
                stack.enter_context(patch.object(wb, "_try_print_window_client", return_value=(black, False)))
                stack.enter_context(patch.object(wb, "_try_print_window_full", return_value=(black, False)))
                stack.enter_context(patch.object(wb, "_try_wgc_capture", return_value=None))
                with self.assertRaises(CaptureError) as ctx_unavail:
                    wb.capture_window(game, mode=CaptureMode.AUTO)
                self.assertEqual(ctx_unavail.exception.code, "ISOLATED_CAPTURE_UNAVAILABLE")

            # 4. Production _PrintWindowSubprocessWorker: repeated stalled captures kill & reap cleanly (0 lingering),
            #    confirmed-exit tracking refuses new spawns while an unexited process remains, AND Windows Job Object
            #    KILL_ON_JOB_CLOSE kills a stalled helper automatically on abrupt server crash!
            stall_helper_cmd = [
                sys.executable,
                "-B",
                "-c",
                "import sys, time; sys.stdin.buffer.read(20); time.sleep(30)",
            ]
            wb_bound = Win32WindowBackend(
                init_dpi_awareness=False,
                print_window_timeout_s=0.12,
                print_window_helper_command=stall_helper_cmd,
            )
            self.addCleanup(wb_bound.close)
            with patch.object(wb_bound, "_is_window_responsive", return_value=True):
                for _ in range(3):
                    data, timed_out = wb_bound._run_print_window_bounded(0x1234, 64, 64, 3)
                    self.assertIsNone(data)
                    self.assertTrue(timed_out)
                    self.assertEqual(wb_bound.active_print_window_workers, 0)

            # Confirmed-exit tracking: if a terminating process hasn't exited yet (poll() is None),
            # active_workers remains 1 and capture() refuses to spawn another worker until poll() confirms exit.
            worker = _PrintWindowSubprocessWorker(helper_command=stall_helper_cmd)
            self.addCleanup(worker.close)
            fake_stubborn = MagicMock()
            fake_stubborn.stdin = None
            fake_stubborn.stdout = None
            fake_stubborn.poll.return_value = None
            worker._terminating_procs.append(fake_stubborn)
            self.assertEqual(worker.active_workers, 1)
            data_blk, to_blk = worker.capture(0x1234, 64, 64, 3, timeout_s=0.1)
            self.assertIsNone(data_blk)
            self.assertTrue(to_blk)
            self.assertEqual(worker.active_workers, 1)
            fake_stubborn.poll.return_value = 1
            self.assertEqual(worker.active_workers, 0)

            # Real Windows Job Object KILL_ON_JOB_CLOSE verification: parent spawns a helper via
            # _PrintWindowSubprocessWorker and crashes via os._exit(1); kernel MUST kill the grandchild helper!
            job_probe_script = (
                "import os, sys; "
                f"sys.path.insert(0, {str(ROOT)!r}); "
                "from Tools.CrusaderGuiMcp.win32_backend import _PrintWindowSubprocessWorker; "
                "w = _PrintWindowSubprocessWorker(helper_command=[sys.executable, '-B', '-c', 'import time; time.sleep(30)']); "
                "p = w._ensure_proc(); "
                "print(p.pid, flush=True); "
                "os._exit(1)"
            )
            parent_res = subprocess.run(
                [sys.executable, "-B", "-c", job_probe_script],
                capture_output=True,
                text=True,
                timeout=10,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            )
            self.assertEqual(parent_res.returncode, 1)
            grandchild_pid = int(parent_res.stdout.strip().splitlines()[-1])
            k32 = ctypes.WinDLL("kernel32", use_last_error=True)
            k32.OpenProcess.argtypes = [ctypes.c_uint32, ctypes.c_int, ctypes.c_uint32]
            k32.OpenProcess.restype = ctypes.c_void_p
            k32.WaitForSingleObject.argtypes = [ctypes.c_void_p, ctypes.c_uint32]
            k32.WaitForSingleObject.restype = ctypes.c_uint32
            k32.CloseHandle.argtypes = [ctypes.c_void_p]
            gh = k32.OpenProcess(0x00100000, False, grandchild_pid)  # SYNCHRONIZE
            if gh:
                try:
                    wait_rc = int(k32.WaitForSingleObject(gh, 3000))
                    self.assertEqual(wait_rc, 0, f"Grandchild helper PID {grandchild_pid} survived parent exit!")
                finally:
                    k32.CloseHandle(gh)

    def test_background_keyboard_aborts_on_mid_action_focus_shift_and_cross_pid_child(self):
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
        self.backend.on_key_callback = None

        # Cross-process child HWND (different PID) MUST be rejected!
        self.backend.thread_focus_by_hwnd[0x00100200] = 0x001002E1
        self.backend.child_pid_override[0x001002E1] = 99999
        with self.assertRaises(FocusPolicyError) as ctx4:
            self.service.type_text(window_id=self.loader_wid, text="X")
        self.assertEqual(ctx4.exception.code, "BACKGROUND_FOCUS_UNAVAILABLE")
        self.backend.child_pid_override.clear()

    def test_verify_allowlisted_guards_double_click_deadline_and_honest_hotkey_chords(self):
        # 1. verify_allowlisted fails closed on indeterminate GetGUIThreadInfo(0) & foreign menu/capture/hit-target!
        self.backend.foreground_hwnd = 0x00100100
        self.backend.foreground_gui_state = None
        with self.assertRaises(FocusPolicyError) as ctx:
            self.service.click(window_id=self.game_wid, x=10, y=10, focus_policy="verify_allowlisted")
        self.assertEqual(ctx.exception.code, "CAPTURE_STATE_INDETERMINATE")

        self.backend.foreground_gui_state = (0, 0x7777, 0)
        with self.assertRaises(FocusPolicyError) as ctx_menu:
            self.service.click(window_id=self.game_wid, x=10, y=10, focus_policy="verify_allowlisted")
        self.assertEqual(ctx_menu.exception.code, "FOREGROUND_MENU_CONFLICT")
        self.backend.foreground_gui_state = (0, 0, 0)

        # Obstructed/foreign actual pointer-hit HWND fails closed even if root matches!
        self.backend.hit_override_by_point[(118, 140)] = (0x00999999, 0x00100100)
        with self.assertRaises(FocusPolicyError):
            self.service.click(window_id=self.game_wid, x=10, y=10, focus_policy="verify_allowlisted")
        self.backend.hit_override_by_point.clear()

        # Valid verify_allowlisted click delivers strictly via HWND-bound PostMessageW (never SendInput)!
        self.backend.events.clear()
        clicked = self.service.click(window_id=self.game_wid, x=10, y=10, hold_ms=0, focus_policy="verify_allowlisted")
        self.assertEqual(clicked["delivery_method"], "hwnd_post_message")
        self.assertFalse(clicked["focus_changed"])
        self.assertEqual(
            [ev[0] for ev in self.backend.events],
            ["post_mouse_move", "post_mouse_button", "post_mouse_button"],
        )

        # 2. double_click checks Windows GetDoubleClickTime() up front AND right at second-tap delivery!
        self.backend.double_click_time_ms = 500
        self.backend.events.clear()
        with self.assertRaises(ValidationError):
            self.service.double_click(window_id=self.game_wid, x=10, y=10, hold_ms=300, interval_ms=250)
        self.assertEqual(self.backend.events, [])

        # If elapsed time expires BEFORE second tap delivery, abort BEFORE sending the second click!
        def _slow_sleep(seconds: float) -> None:
            self.clock.advance(seconds + 0.60)  # Exceeds 500ms budget before second click

        slow_service = CrusaderGuiService(
            self.backend,
            allowlist=self.allowlist,
            safety=self.safety,
            screenshot_dir=self.shot_dir,
            sleeper=_slow_sleep,
            clock=self.clock,
            now_utc=lambda: self.fixed_time,
        )
        self.backend.events.clear()
        with self.assertRaises(FocusPolicyError) as ctx_dbl_exp:
            slow_service.double_click(window_id=self.game_wid, x=10, y=10, hold_ms=20, interval_ms=50)
        self.assertEqual(ctx_dbl_exp.exception.code, "DOUBLE_CLICK_TIMEOUT_EXCEEDED")
        self.assertTrue(ctx_dbl_exp.exception.details["first_click_delivered"])
        self.assertFalse(ctx_dbl_exp.exception.details["second_click_delivered"])
        button_events = [ev for ev in self.backend.events if ev[0] == "post_mouse_button"]
        # Strictly 1 click (down + up), NEVER a second click!
        self.assertEqual(len(button_events), 2)

        dbl_ok = self.service.double_click(window_id=self.game_wid, x=10, y=10, hold_ms=20, interval_ms=60)
        self.assertEqual(dbl_ok["double_click_time_ms"], 500)
        self.assertTrue(dbl_ok["within_double_click_time"])

        # 2b. Latest verified hit-target routing & fail-closed verify_allowlisted ownership:
        #     - Fresh click, move_mouse, and scroll MUST dispatch to the verified hit HWND (0xC2).
        #     - double_click MUST abort tap 2 (DOUBLE_CLICK_TARGET_CHANGED) if hit HWND changes between taps.
        #     - drag MUST preserve the initial authorized gesture_target (0xC1) across steps and release.
        #     - Under verify_allowlisted, if hit_hwnd fails ownership check in _resolve_pointer_target,
        #       it MUST fail closed (CHILD_TARGET_LOST) and NEVER fall back to resolve_background_target!
        self.backend.foreground_hwnd = 0x00100200
        self.backend.events.clear()
        self.backend.hit_sequence = [(0xC2, 0x00100200)]
        clk_sib = self.service.click(window_id=self.loader_wid, x=10, y=10, hold_ms=0, focus_policy="verify_allowlisted")
        self.assertEqual(clk_sib["target_hwnd_hex"], "0x000000C2")
        self.assertEqual({ev[2] for ev in self.backend.events}, {0xC2})

        self.backend.events.clear()
        self.backend.hit_sequence = [(0xC2, 0x00100200)]
        mv_sib = self.service.move_mouse(window_id=self.loader_wid, x=10, y=10, focus_policy="verify_allowlisted")
        self.assertEqual(mv_sib["target_hwnd_hex"], "0x000000C2")
        self.assertFalse(mv_sib["system_cursor_moved"])
        self.assertEqual(mv_sib["event_scope"], "window_hover_message")
        self.assertEqual([ev[2] for ev in self.backend.events], [0xC2])

        self.backend.events.clear()
        self.backend.hit_sequence = [(0xC2, 0x00100200)]
        scr_sib = self.service.scroll(window_id=self.loader_wid, delta=1, x=10, y=10, focus_policy="verify_allowlisted")
        self.assertEqual(scr_sib["target_hwnd_hex"], "0x000000C2")
        self.assertEqual([ev[2] for ev in self.backend.events], [0xC2])

        # Racing ownership failure on hit_hwnd under verify_allowlisted MUST fail closed without background fallback!
        orig_child_resolver = self.backend.child_resolver
        orig_is_desc = self.backend.is_descendant_or_self
        try:
            def _forbid_bg_fallback(_hwnd, _cx, _cy):
                raise AssertionError("verify_allowlisted must NEVER fall back to resolve_background_target")

            self.backend.child_resolver = _forbid_bg_fallback
            for op_name, op_call in (
                ("click", lambda: self.service.click(window_id=self.loader_wid, x=10, y=10, hold_ms=0, focus_policy="verify_allowlisted")),
                ("move_mouse", lambda: self.service.move_mouse(window_id=self.loader_wid, x=10, y=10, focus_policy="verify_allowlisted")),
                ("scroll", lambda: self.service.scroll(window_id=self.loader_wid, delta=1, x=10, y=10, focus_policy="verify_allowlisted")),
            ):
                self.backend.events.clear()
                self.backend.hit_sequence = [(0xC1, 0x00100200)]
                desc_calls = [0]

                def _race_desc(root_h, cand_h, *, expected_pid=None, _calls=desc_calls):
                    _calls[0] += 1
                    # Pass inside _assert_foreground_safety (call 1), then fail ownership right at _resolve_pointer_target (call 2)!
                    if cand_h == 0xC1 and _calls[0] >= 2:
                        return False
                    return orig_is_desc(root_h, cand_h, expected_pid=expected_pid)

                self.backend.is_descendant_or_self = _race_desc
                with self.assertRaises(FocusPolicyError, msg=op_name) as ctx_race:
                    op_call()
                self.assertEqual(ctx_race.exception.code, "CHILD_TARGET_LOST", op_name)
                self.assertEqual(self.backend.events, [], op_name)
        finally:
            self.backend.is_descendant_or_self = orig_is_desc
            self.backend.child_resolver = orig_child_resolver

        self.backend.events.clear()
        # Tap 1 dispatch -> 0xC1, Tap 2 dispatch -> sibling 0xC2!
        self.backend.hit_sequence = [(0xC1, 0x00100200), (0xC2, 0x00100200)]
        with self.assertRaises(FocusPolicyError) as ctx_dbl_sib:
            self.service.double_click(
                window_id=self.loader_wid, x=10, y=10, hold_ms=10, interval_ms=20, focus_policy="verify_allowlisted"
            )
        self.assertEqual(ctx_dbl_sib.exception.code, "DOUBLE_CLICK_TARGET_CHANGED")
        self.assertTrue(ctx_dbl_sib.exception.details["first_click_delivered"])
        self.assertFalse(ctx_dbl_sib.exception.details["second_click_delivered"])
        self.assertEqual({ev[2] for ev in self.backend.events}, {0xC1})

        self.backend.events.clear()
        # Drag: check end (0xC2), pre-down start (0xC1), step 1..2 (0xC2) -> all go to 0xC1!
        self.backend.hit_sequence = [
            (0xC2, 0x00100200),
            (0xC1, 0x00100200),
            (0xC2, 0x00100200),
            (0xC2, 0x00100200),
        ]
        drag_sib = self.service.drag(
            window_id=self.loader_wid,
            start_x=10,
            start_y=10,
            end_x=50,
            end_y=10,
            steps=2,
            duration_ms=0,
            hold_ms=0,
            focus_policy="verify_allowlisted",
        )
        self.assertEqual(drag_sib["target_hwnd_hex"], "0x000000C1")
        self.assertEqual({ev[2] for ev in self.backend.events}, {0xC1})
        self.backend.hit_sequence.clear()
        self.backend.foreground_hwnd = 0x00100100

        # 3. Strictly HWND-bound hotkey semantics (zero SendInput, zero AttachThreadInput):
        #    - Single non-modifier key (F8) succeeds via HWND-bound post_key (timing_applied=True)
        #    - Modifier-only inputs ('Alt', 'Ctrl', 'Ctrl+Shift') fail closed with MODIFIER_ONLY_HOTKEY_UNSUPPORTED
        #      and post zero messages!
        #    - Receiver-confirmed Win32 Edit commands Ctrl+A / Ctrl+Z succeed via SendMessageTimeoutW
        #      (delivery_method='hwnd_edit_control_message_sync', receiver_confirmed=True, timing_applied=False,
        #      omitting unused hold_ms/step_delay_ms, and rejecting explicit timing arguments!)
        #    - Unresponsive Edit command propagates TARGET_UNRESPONSIVE cleanly.
        #    - Unsupported external modifier chords (Ctrl+S, Alt+A, Ctrl+Shift+S, or Ctrl+A on non-Edit)
        #      fail closed with MODIFIER_CHORD_UNSUPPORTED and post zero messages!
        self.backend.events.clear()
        hk_single = self.service.hotkey(window_id=self.loader_wid, keys="F8")
        self.assertEqual(hk_single["delivery_method"], "hwnd_post_message")
        self.assertTrue(hk_single["timing_applied"])

        for mod_only in ("Alt", "Ctrl", "Ctrl+Shift"):
            self.backend.events.clear()
            with self.assertRaises(ShortcutError, msg=mod_only) as ctx_mod_only:
                self.service.hotkey(window_id=self.loader_wid, keys=mod_only)
            self.assertEqual(ctx_mod_only.exception.code, "MODIFIER_ONLY_HOTKEY_UNSUPPORTED", mod_only)
            self.assertEqual(self.backend.events, [], mod_only)

        self.backend.events.clear()
        hk_edit_a = self.service.hotkey(window_id=self.loader_wid, keys="Ctrl+A")
        self.assertEqual(hk_edit_a["delivery_method"], "hwnd_edit_control_message_sync")
        self.assertTrue(hk_edit_a["receiver_confirmed"])
        self.assertEqual(hk_edit_a["control_message"], "EM_SETSEL")
        self.assertFalse(hk_edit_a["timing_applied"])
        self.assertNotIn("hold_ms", hk_edit_a)
        self.assertNotIn("step_delay_ms", hk_edit_a)

        with self.assertRaises(ValidationError):
            self.service.hotkey(window_id=self.loader_wid, keys="Ctrl+A", hold_ms=10)
        with self.assertRaises(ValidationError):
            self.service.hotkey(window_id=self.loader_wid, keys="Ctrl+Z", step_delay_ms=5)

        hk_edit_z = self.service.hotkey(window_id=self.loader_wid, keys="Ctrl+Z")
        self.assertEqual(hk_edit_z["delivery_method"], "hwnd_edit_control_message_sync")
        self.assertTrue(hk_edit_z["receiver_confirmed"])
        self.assertEqual(hk_edit_z["control_message"], "EM_UNDO")
        self.assertFalse(hk_edit_z["timing_applied"])

        # Unresponsive Edit control surfaces TARGET_UNRESPONSIVE without claiming success!
        self.backend.fail_edit_chord_exc = ShortcutError("Edit timed out", code="TARGET_UNRESPONSIVE")
        try:
            with self.assertRaises(ShortcutError) as ctx_unresp:
                self.service.hotkey(window_id=self.loader_wid, keys="Ctrl+A")
            self.assertEqual(ctx_unresp.exception.code, "TARGET_UNRESPONSIVE")
        finally:
            self.backend.fail_edit_chord_exc = None

        # Unsupported modifier chords fail closed with MODIFIER_CHORD_UNSUPPORTED and ZERO posted messages!
        for target_wid, chord in (
            (self.loader_wid, "Ctrl+S"),
            (self.loader_wid, "Alt+A"),
            (self.loader_wid, "Ctrl+Shift+S"),
            (self.game_wid, "Ctrl+A"),
            (self.game_wid, "Ctrl+S"),
        ):
            self.backend.events.clear()
            with self.assertRaises(ShortcutError, msg=chord) as ctx_unsup:
                self.service.hotkey(window_id=target_wid, keys=chord)
            self.assertEqual(ctx_unsup.exception.code, "MODIFIER_CHORD_UNSUPPORTED", chord)
            self.assertEqual(self.backend.events, [], chord)

        # 4. Independent per-key release cleanup continues releasing remaining keys even if one fails!
        live_info = self.allowlist.authorize(self.backend.get_window_record(0x00100200))
        self.backend.events.clear()
        self.backend.fail_key_up_vks = {ord("S")}
        with self.assertRaises(OSError):
            self.service._release_pressed_keys(
                live_info,
                parse_hotkey("Ctrl+Shift+S"),
                target_hwnd=0x001002E1,
            )
        self.backend.fail_key_up_vks.clear()
        released = [ev[3] for ev in self.backend.events if ev[0] == "post_key" and ev[5] is False]
        self.assertEqual(released, ["s", "shift", "ctrl"])

    def test_mcp_stdio_survives_parser_limits_framing_bounds_and_invalid_tool_args(self):
        # 1. Product-side bounded JSON integer/float limits MUST reject oversized numbers even if CPython's
        #    int_max_str_digits setting is disabled (0) or absent (Python 3.10.0-3.10.6)!
        int_limit_line = '{"jsonrpc":"2.0","id":10,"method":"ping","params":{"x":' + ("9" * 1500) + '}}\n'
        huge_float_line = '{"jsonrpc":"2.0","id":12,"method":"ping","params":{"x":1e500}}\n'
        deep_nest_line = ("[" * 3500) + ("]" * 3500) + "\n"
        oversized_jsonl = '{"jsonrpc":"2.0","id":11,"method":"ping","pad":"' + ("a" * 9000) + '"}\n'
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
            int_limit_line
            + huge_float_line
            + deep_nest_line
            + oversized_jsonl
            + huge_int_req
            + huge_float_req
            + bad_path_req
            + ads_path_req
            + null_region_req
            + zero_scroll_req
            + surrogate_req
            + ping_req
        ).encode("utf-8")
        out = io.BytesIO()
        prev_digits = sys.get_int_max_str_digits() if hasattr(sys, "get_int_max_str_digits") else None
        try:
            if hasattr(sys, "set_int_max_str_digits"):
                sys.set_int_max_str_digits(0)
            run_stdio_server(self.server, stdin=io.BytesIO(raw_in), stdout=out, max_message_bytes=8192)
        finally:
            if prev_digits is not None and hasattr(sys, "set_int_max_str_digits"):
                sys.set_int_max_str_digits(prev_digits)
        responses = [json.loads(line) for line in out.getvalue().decode("utf-8").splitlines()]
        self.assertEqual(len(responses), 12)
        # First 4 are protocol/parse errors (-32700 / -32600), next 7 are tool isError=True, final is ping ok!
        self.assertEqual(responses[0]["error"]["code"], -32700)
        self.assertEqual(responses[1]["error"]["code"], -32700)
        self.assertEqual(responses[2]["error"]["code"], -32700)
        self.assertEqual(responses[3]["error"]["code"], -32600)
        self.assertEqual([r["id"] for r in responses[4:]], [1, 8, 2, 3, 4, 5, 6, 7])
        for err_resp in responses[4:11]:
            self.assertTrue(err_resp["result"]["isError"], err_resp)
        self.assertEqual(responses[11]["result"], {})
        self.assertEqual(self.safety.status()["total_session_actions"], 0)
        self.assertEqual(self.backend.events, [])

        # 2. Content-Length framing bounds: oversized frame drains cleanly and next valid framed ping succeeds!
        big_body = (b'{"jsonrpc":"2.0","id":20,"pad":"' + (b"x" * 9000) + b'"}')
        ok_body = b'{"jsonrpc":"2.0","id":21,"method":"ping"}'
        cl_stream = (
            f"Content-Length: {len(big_body)}\r\n\r\n".encode("ascii")
            + big_body
            + f"Content-Length: {len(ok_body)}\r\n\r\n".encode("ascii")
            + ok_body
        )
        cl_out = io.BytesIO()
        run_stdio_server(self.server, stdin=io.BytesIO(cl_stream), stdout=cl_out, max_message_bytes=8192)
        cl_text = cl_out.getvalue().decode("utf-8")
        self.assertIn("-32600", cl_text)
        self.assertIn('"id":21', cl_text)

        # Schema defaults & enums: only strictly HWND-bound policies exposed!
        click_schema = next(t for t in TOOL_DEFINITIONS if t["name"] == "click")
        fp_schema = click_schema["inputSchema"]["properties"]["focus_policy"]
        self.assertEqual(fp_schema["default"], "background_message_only")
        self.assertEqual(fp_schema["enum"], ["background_message_only", "verify_allowlisted"])

    def test_win32_ctypes_structure_sizes_and_hwnd_messages(self):
        self.assertEqual(ctypes.sizeof(MIB_TCPROW_OWNER_PID), 24)
        self.assertGreaterEqual(ctypes.sizeof(GUITHREADINFO), 48)
        self.assertGreaterEqual(ctypes.sizeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION), 112)
        if os.name == "nt":
            self.assertEqual(ctypes.sizeof(MONITORINFOEXW), 104)
            wb = Win32WindowBackend(init_dpi_awareness=False)
            self.addCleanup(wb.close)
            posted: list[tuple] = []
            wb._user32.PostMessageW = lambda hwnd, msg, wp, lp: posted.append((hwnd, msg, wp, lp)) or True
            wb.post_char(0x1234, "\U0001F3F0", target_hwnd=0x5678)
            self.assertEqual([(h, m, wp) for h, m, wp, _ in posted], [(0x5678, WM_CHAR, 0xD83C), (0x5678, WM_CHAR, 0xDFF0)])

            sent: list[tuple] = []
            wb._user32.SendMessageTimeoutW = (
                lambda hwnd, msg, wp, lp, flags, timeout_ms, _res: sent.append((hwnd, msg, flags, timeout_ms)) or 1
            )
            self.assertEqual(wb.post_edit_control_chord(0x1234, "ctrl+a", target_hwnd=0x5678), "EM_SETSEL")
            self.assertEqual(wb.post_edit_control_chord(0x1234, "ctrl+z", target_hwnd=0x5678), "EM_UNDO")
            self.assertEqual(
                sent,
                [
                    (0x5678, WIN32_EDIT_CHORDS["ctrl+a"][1], SMTO_ABORTIFHUNG | SMTO_BLOCK, _EDIT_CHORD_TIMEOUT_MS),
                    (0x5678, WIN32_EDIT_CHORDS["ctrl+z"][1], SMTO_ABORTIFHUNG | SMTO_BLOCK, _EDIT_CHORD_TIMEOUT_MS),
                ],
            )
            # Timed-out / failed SendMessageTimeoutW fails closed with TARGET_UNRESPONSIVE!
            wb._user32.SendMessageTimeoutW = lambda *_args: 0
            with self.assertRaises(ShortcutError) as ctx_edit_to:
                wb.post_edit_control_chord(0x1234, "ctrl+a", target_hwnd=0x5678)
            self.assertEqual(ctx_edit_to.exception.code, "TARGET_UNRESPONSIVE")


if __name__ == "__main__":
    unittest.main()
