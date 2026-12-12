"""Unit and regression tests for Tools/CrusaderGuiMcp (py -3 -B -m unittest discover -s Tests -v)."""
from __future__ import annotations

from contextlib import redirect_stderr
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
import unittest
from unittest.mock import MagicMock, patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(ROOT / "ModLoader"))

from Shared.loader_session import (
    is_modloader_app_cmdline,
    is_modloader_picker_cmdline,
    parse_isolated_browser_cmdline,
    write_session_receipt,
)
from Tools.CrusaderGuiMcp.allowlist import (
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
LOADER_BROWSER_CMDLINE = (
    f'"{EDGE_EXE}" --app=http://127.0.0.1:51234/tok/ '
    r'--user-data-dir=C:\Temp\crusader-modloader-edge-abc --window-size=1320,880'
)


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
                parent_pid=5300,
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
        self.foreground_hwnd = foreground_hwnd
        self.foreground_capture_hwnd = 0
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
            0x00100200: {0x00100200, 0x001002E1, 0xC1, 0xC2},
        }
        self.child_resolver = lambda hwnd, cx, cy: hwnd
        self.obstruct_after_taps: tuple[int, int] | None = None
        self.on_char_callback = None
        self.on_key_callback = None
        self.on_move_callback = None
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

    def get_foreground_capture_hwnd(self) -> int:
        return self.foreground_capture_hwnd

    def is_descendant_or_self(self, root_hwnd: int, candidate_hwnd: int) -> bool:
        if candidate_hwnd == root_hwnd:
            return root_hwnd in self.windows
        return candidate_hwnd in self.descendants_by_root.get(root_hwnd, set())

    def has_child_windows(self, hwnd: int) -> bool:
        return self.has_children_by_hwnd.get(hwnd, False)

    def get_active_modifier_vks(self) -> frozenset[int]:
        return self.active_modifier_vks

    def get_virtual_screen_rect(self) -> Rect:
        return self.virtual_screen

    def supports_wgc(self) -> bool:
        return self.wgc_supported

    def capture_window(
        self,
        record: RawWindowRecord,
        *,
        mode: CaptureMode,
    ) -> CapturedFrame:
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

    def send_mouse_wheel(self, delta_detents: int, *, horizontal: bool = False) -> None:
        self.events.append(("send_mouse_wheel", delta_detents, horizontal))

    def send_mouse_move_and_wheel(
        self, screen_x: int, screen_y: int, delta_detents: int, *, horizontal: bool = False
    ) -> None:
        self.events.append(("send_mouse_move_and_wheel", screen_x, screen_y, delta_detents, horizontal))

    def send_key(self, key: KeySpec, *, down: bool) -> None:
        self.events.append(("send_key", key.canonical_name, key.vk, down))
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
        # Native Mod Loader picker dialog owned by --pick child of live ModLoader/app.py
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
        # Ordinary Edge window sharing EXACT Mod Loader title & class (not launched by ModLoader/app.py)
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
        # Edge --app window launched by explorer.exe (wrong parent, NOT ModLoader/app.py!)
        RawWindowRecord(
            hwnd=0x00200210,
            pid=5201,
            process_name="msedge.exe",
            process_path=EDGE_EXE,
            process_creation_time=910003,
            parent_pid=5300,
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
        # Unrelated Python #32770 dialog sharing picker title WITHOUT --pick lineage
        RawWindowRecord(
            hwnd=0x00200220,
            pid=4300,
            process_name="python.exe",
            process_path=LOADER_PY_EXE,
            process_creation_time=900004,
            parent_pid=5300,
            command_line=f'"{LOADER_PY_EXE}" other_script.py',
            title="Import a Crusader mod",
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
        # Unrelated Python TkTopLevel sharing test harness title prefix WITHOUT harness marker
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
        # Spoofed Unity executable outside a real Crusader DE game directory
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


def _make_test_allowlist(
    backend: FakeWindowBackend, *, sessions_dir: Path | None = None
) -> WindowAllowlist:
    return WindowAllowlist(
        game_exe_verifier=lambda exe: os.path.normcase(exe) == os.path.normcase(GAME_EXE_PATH),
        expected_loader_app=LOADER_APP_PATH,
        sessions_dir=sessions_dir,
        process_lookup=backend.get_process_identity,
    )


class AllowlistTests(unittest.TestCase):
    def test_kernel_lineage_allows_legitimate_and_rejects_spoofs_and_forged_receipts(self):
        with tempfile.TemporaryDirectory() as tmp:
            sessions_dir = Path(tmp) / "sessions"
            backend = FakeWindowBackend(_sample_windows())
            # Forge a session receipt nominating unrelated explorer/Edge processes!
            write_session_receipt(
                {
                    "loader_pid": 5300,
                    "loader_creation_time": 800000,
                    "loader_exe": r"C:\Windows\explorer.exe",
                    "browser_pid": 5201,
                    "browser_creation_time": 910003,
                    "browser_exe": EDGE_EXE,
                    "app_url": "http://127.0.0.1:51234/tok/",
                    "user_data_dir": r"C:\Temp\crusader-modloader-edge-abc",
                },
                sessions_dir=sessions_dir,
            )
            allowlist = _make_test_allowlist(backend, sessions_dir=sessions_dir)
            windows = {w.hwnd: w for w in _sample_windows()}

            self.assertEqual(allowlist.authorize(windows[0x00100100]).matched_rule, "crusader_de")
            self.assertEqual(allowlist.authorize(windows[0x00100200]).matched_rule, "crusader_mod_loader")
            self.assertEqual(allowlist.authorize(windows[0x00100250]).matched_rule, "crusader_mod_loader_picker")
            self.assertEqual(allowlist.authorize(windows[0x00100300]).matched_rule, "test_harness")

            # Every spoof (including forged-receipt browser 0x00200210 & fake picker 0x00200220) MUST be rejected!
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

            # Recycled PPID guard: browser older than parent MUST fail!
            older_browser = RawWindowRecord(**{**windows[0x00100200].__dict__, "process_creation_time": 899999})
            with self.assertRaises(AllowlistDeniedError):
                allowlist.authorize(older_browser)

            # Unbound process_lookup MUST fail closed (never trust without OS verification)!
            unbound = WindowAllowlist(expected_loader_app=LOADER_APP_PATH, sessions_dir=sessions_dir)
            with self.assertRaises(AllowlistDeniedError):
                unbound.authorize(windows[0x00100200])
            with self.assertRaises(AllowlistDeniedError):
                unbound.authorize(windows[0x00100250])

            # Dead loader parent immediately revokes both browser and picker authorization!
            del backend.processes[4199]
            with self.assertRaises(AllowlistDeniedError):
                allowlist.authorize(windows[0x00100200])
            with self.assertRaises(AllowlistDeniedError):
                allowlist.authorize(windows[0x00100250])

    def test_verify_game_install_exe_rejects_placeholder_dlls_and_requires_sha256_or_pin(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            fake_exe = root / "Stronghold Crusader Definitive Edition.exe"
            fake_exe.touch()
            managed = root / "Stronghold Crusader Definitive Edition_Data" / "Managed"
            managed.mkdir(parents=True)
            (managed / "Assembly-CSharp.dll").touch()
            native_dir = root / "Stronghold Crusader Definitive Edition_Data" / "Plugins" / "x86_64"
            native_dir.mkdir(parents=True)
            native_dll = native_dir / "CrusaderDE.dll"
            native_dll.write_bytes(b"")  # Empty placeholder DLL MUST be rejected!

            self.assertFalse(verify_game_install_exe(str(fake_exe)))

            # Matching SHA-256 digest passes
            sample_bytes = b"genuine-crusader-native-dll-fixture"
            native_dll.write_bytes(sample_bytes)
            expected_hash = hashlib.sha256(sample_bytes).hexdigest()
            self.assertTrue(verify_game_install_exe(str(fake_exe), expected_native_sha256=expected_hash))

            # Explicit operator --game-exe pin passes even without hashing
            self.assertTrue(verify_game_install_exe(str(fake_exe), expected_game_exe=fake_exe))

    def test_modloader_sessions_concurrent_error_isolation_headless_and_fallback(self):
        import app as modloader_app

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            fake_edge = root / "Microsoft" / "Edge" / "Application" / "msedge.exe"
            fake_edge.parent.mkdir(parents=True)
            fake_edge.touch()
            sessions_dir = root / "sessions"

            # 1. Concurrent sessions (distinct loader PIDs) create distinct receipt files and do NOT clobber each other
            proc1 = MagicMock(pid=7771)
            proc2 = MagicMock(pid=7772)
            current_pid = [9001]
            with (
                patch.dict(os.environ, {"ProgramFiles(x86)": str(root), "CRUSADER_MOD_LOADER_SESSIONS_DIR": str(sessions_dir)}),
                patch.object(modloader_app.subprocess, "Popen", side_effect=[proc1, proc2]) as popen_mock,
                patch.object(modloader_app.os, "getpid", side_effect=lambda: current_pid[0]),
                patch.object(modloader_app, "process_creation_time", side_effect=lambda pid: 1000 + int(pid)),
            ):
                with modloader_app.window_session("http://127.0.0.1:12345/a/", open_browser=True) as s1:
                    self.assertTrue(s1["automation_supported"])
                    self.assertTrue(s1["receipt_written"])
                    r1 = Path(s1["receipt_path"])
                    self.assertEqual(r1.parent, sessions_dir.resolve())
                    self.assertTrue(r1.is_file())
                    current_pid[0] = 9002
                    with modloader_app.window_session("http://127.0.0.1:12346/b/", open_browser=True) as s2:
                        self.assertTrue(s2["receipt_written"])
                        r2 = Path(s2["receipt_path"])
                        self.assertEqual(r2.parent, sessions_dir.resolve())
                        self.assertTrue(r2.is_file())
                        self.assertNotEqual(r1, r2)
                    self.assertFalse(r2.exists())
                    self.assertTrue(r1.is_file())  # Session 1 receipt still intact!
                    current_pid[0] = 9001
                self.assertFalse(r1.exists())
                self.assertEqual(popen_mock.call_count, 2)

            # 2. --no-browser (open_browser=False) writes ZERO receipt files
            with (
                patch.dict(os.environ, {"CRUSADER_MOD_LOADER_SESSIONS_DIR": str(sessions_dir)}),
            ):
                with modloader_app.window_session("http://127.0.0.1:12345/headless/", open_browser=False) as sh:
                    self.assertIsNone(sh)
                    self.assertEqual(list(sessions_dir.glob("*.json")) if sessions_dir.exists() else [], [])

            # 3. Receipt write OSError after Popen MUST NOT launch duplicate browsers or call webbrowser.open!
            proc3 = MagicMock(pid=7773)
            with (
                patch.dict(os.environ, {"ProgramFiles(x86)": str(root), "CRUSADER_MOD_LOADER_SESSIONS_DIR": str(sessions_dir)}),
                patch.object(modloader_app.subprocess, "Popen", return_value=proc3) as popen_mock,
                patch.object(modloader_app, "write_session_receipt", side_effect=OSError("disk full")),
                patch.object(modloader_app.webbrowser, "open") as web_open_mock,
                patch.object(modloader_app, "process_creation_time", return_value=5000),
            ):
                info = modloader_app.open_window("http://127.0.0.1:12347/tok/")
                self.assertEqual(popen_mock.call_count, 1)
                web_open_mock.assert_not_called()
                self.assertEqual(info["browser_pid"], 7773)
                self.assertFalse(info["receipt_written"])
                self.assertIn("disk full", info["receipt_error"])

            # 4. Default-browser fallback explicitly reports automation_supported=False
            empty_root = root / "no_browsers"
            empty_root.mkdir()
            with (
                patch.dict(
                    os.environ,
                    {
                        "ProgramFiles(x86)": str(empty_root),
                        "ProgramFiles": str(empty_root),
                        "LOCALAPPDATA": str(empty_root),
                        "CRUSADER_MOD_LOADER_SESSIONS_DIR": str(sessions_dir),
                    },
                ),
                patch.object(modloader_app.webbrowser, "open") as web_open_mock,
            ):
                fallback = modloader_app.open_window("http://127.0.0.1:12348/tok/")
                web_open_mock.assert_called_once_with("http://127.0.0.1:12348/tok/")
                self.assertFalse(fallback["automation_supported"])
                self.assertEqual(fallback["fallback"], "default_browser")

    def test_cmdline_parsers_reject_argument_smuggling_and_url_userinfo_spoofs(self):
        self.assertTrue(is_modloader_app_cmdline(LOADER_CMDLINE, expected_app_path=LOADER_APP_PATH))
        self.assertTrue(
            is_modloader_app_cmdline(f'"C:\\Windows\\py.exe" -3 -B "{LOADER_APP_PATH}"', expected_app_path=LOADER_APP_PATH)
        )
        self.assertTrue(is_modloader_picker_cmdline(LOADER_PICKER_CMDLINE, expected_app_path=LOADER_APP_PATH))
        # Smuggling ModLoader/app.py after -c, -m, or another script MUST fail closed!
        for spoof_cmd in (
            f'"{LOADER_PY_EXE}" -c "import os" "{LOADER_APP_PATH}"',
            f'"{LOADER_PY_EXE}" -Bc "pass" "{LOADER_APP_PATH}"',
            f'"{LOADER_PY_EXE}" -m http.server "{LOADER_APP_PATH}"',
            f'"{LOADER_PY_EXE}" evil.py "{LOADER_APP_PATH}"',
            f'"{LOADER_PY_EXE}" evil.py "{LOADER_APP_PATH}" --pick folder',
        ):
            self.assertFalse(is_modloader_app_cmdline(spoof_cmd, expected_app_path=LOADER_APP_PATH), spoof_cmd)
            self.assertFalse(is_modloader_picker_cmdline(spoof_cmd, expected_app_path=LOADER_APP_PATH), spoof_cmd)

        # Userinfo URL bypass ('http://127.0.0.1:@evil.com/') MUST be rejected!
        self.assertIsNotNone(parse_isolated_browser_cmdline(LOADER_BROWSER_CMDLINE))
        for spoof_browser in (
            f'"{EDGE_EXE}" --app=http://127.0.0.1:@evil.com/ --user-data-dir=C:\\Temp\\u',
            f'"{EDGE_EXE}" --app=http://127.0.0.1.evil.com:8080/ --user-data-dir=C:\\Temp\\u',
            f'"{EDGE_EXE}" --app=https://127.0.0.1:8080/ --user-data-dir=C:\\Temp\\u',
            f'"{EDGE_EXE}" --app=http://127.0.0.1:8080/',
        ):
            self.assertIsNone(parse_isolated_browser_cmdline(spoof_browser), spoof_browser)

    def test_recycled_hwnd_with_mismatched_pid_is_rejected(self):
        backend = FakeWindowBackend(_sample_windows())
        allowlist = _make_test_allowlist(backend)
        game = _sample_windows()[0]
        with self.assertRaises(AllowlistDeniedError):
            allowlist.authorize(game, expected_pid=99999)

    def test_incomplete_wildcard_or_shell_class_rules_and_cli_flags_are_forbidden(self):
        with self.assertRaises(ValidationError):
            WindowAllowlist(
                extra_rules=[AllowlistRule(name="bad", description="wild", title_prefixes=("*",), class_names=("X",), process_names=("p.exe",))]
            )
        with self.assertRaises(ValidationError):
            WindowAllowlist(
                extra_rules=[AllowlistRule(name="shell", description="shell", title_prefixes=("X",), class_names=("Progman",), process_names=("p.exe",))]
            )
        with self.assertRaises(ValidationError):
            WindowAllowlist(extra_rules=[AllowlistRule(name="no_proc", description="no proc", title_prefixes=("X",), class_names=("Y",))])
        with self.assertRaises(ValidationError):
            WindowAllowlist(extra_rules=[AllowlistRule(name="no_class", description="no class", title_prefixes=("X",), process_names=("p.exe",))])
        with self.assertRaises(ValidationError):
            WindowAllowlist(extra_rules=[AllowlistRule(name="no_title", description="no title", class_names=("Y",), process_names=("p.exe",))])

        parser = build_arg_parser()
        for bad_cli in (
            ["--allow-test-class", "MyClass"],
            ["--allow-test-title-prefix", "[Test]"],
            ["--allow-test-title-prefix", "[Test]", "--allow-test-class", "MyClass"],
        ):
            args = parser.parse_args(bad_cli)
            with redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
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


class CoordinateTests(unittest.TestCase):
    def test_client_px_logical_px_and_normalized_transforms(self):
        self.assertEqual(
            resolve_client_point(10, 20, client_width=300, client_height=200, dpi_scale=1.5, coordinate_space=CoordinateSpace.CLIENT_PX),
            (10, 20),
        )
        self.assertEqual(
            resolve_client_point(100, 50, client_width=300, client_height=200, dpi_scale=1.5, coordinate_space=CoordinateSpace.LOGICAL_PX),
            (150, 75),
        )
        self.assertEqual(
            resolve_client_point(0.0, 0.0, client_width=101, client_height=201, dpi_scale=1.0, coordinate_space=CoordinateSpace.NORMALIZED),
            (0, 0),
        )
        self.assertEqual(
            resolve_client_point(0.5, 0.5, client_width=101, client_height=201, dpi_scale=1.0, coordinate_space=CoordinateSpace.NORMALIZED),
            (50, 100),
        )
        self.assertEqual(
            resolve_client_point(1.0, 1.0, client_width=101, client_height=201, dpi_scale=1.0, coordinate_space=CoordinateSpace.NORMALIZED),
            (100, 200),
        )

    def test_invalid_coordinates_and_crop_bounds_and_extra_keys_rejected(self):
        for bad_args in [
            (-1, 5, CoordinateSpace.CLIENT_PX),
            (300, 5, CoordinateSpace.CLIENT_PX),
            (1.1, 0.5, CoordinateSpace.NORMALIZED),
            (-0.01, 0.5, CoordinateSpace.NORMALIZED),
            (float("nan"), 10, CoordinateSpace.CLIENT_PX),
            (True, 10, CoordinateSpace.CLIENT_PX),
            (250, 10, CoordinateSpace.LOGICAL_PX),
        ]:
            with self.assertRaises(CoordinateError):
                resolve_client_point(
                    bad_args[0], bad_args[1], client_width=300, client_height=200, dpi_scale=1.5, coordinate_space=bad_args[2]
                )

        crop = resolve_crop_region(
            {"x": 0.25, "y": 0.5, "width": 0.5, "height": 0.5},
            client_width=400,
            client_height=200,
            dpi_scale=1.0,
            coordinate_space=CoordinateSpace.NORMALIZED,
        )
        self.assertEqual(crop, CropRegion(x=100, y=100, width=200, height=100))

        with self.assertRaises(CoordinateError):
            resolve_crop_region(
                {"x": 0, "y": 0, "width": 100, "height": 50, "extra": 1},
                client_width=400,
                client_height=200,
                dpi_scale=1.0,
            )

    def test_virtual_desktop_mapping_handles_negative_monitor_origin(self):
        virt = Rect(-1920, 0, 1920, 1080)
        self.assertEqual(screen_to_virtual_desktop_abs(-1920, 0, virt), (0, 0))
        self.assertEqual(screen_to_virtual_desktop_abs(1919, 1079, virt), (65535, 65535))


class ShortcutParserTests(unittest.TestCase):
    def test_keys_aliases_and_chords(self):
        self.assertEqual(parse_key("F8").vk, 0x77)
        self.assertEqual(parse_key("Esc").canonical_name, "escape")
        self.assertTrue(parse_key("ArrowRight").is_extended)
        self.assertEqual([k.canonical_name for k in parse_hotkey("Shift+Ctrl+s")], ["ctrl", "shift", "s"])
        self.assertEqual([k.canonical_name for k in parse_hotkey("Ctrl++")], ["ctrl", "equals"])
        self.assertEqual([k.canonical_name for k in parse_hotkey(["Alt", "Enter"])], ["alt", "enter"])

    def test_blocked_os_escape_shortcuts_and_physical_modifier_combinations(self):
        for dangerous in ("Alt+Tab", "Alt+Shift+Tab", "Alt+Escape", "Ctrl+Escape", "Ctrl+Alt+Delete", "Ctrl+Shift+Escape", "Win+R", "LWin+L"):
            with self.assertRaises(BlockedShortcutError):
                parse_hotkey(dangerous)
        with self.assertRaises(BlockedShortcutError):
            parse_key("Win")
        for invalid in ("", "Ctrl+", "Ctrl+Ctrl+S", "NonExistentKey"):
            with self.assertRaises(ShortcutError):
                parse_hotkey(invalid)

        # Effective physical modifier combinations
        with self.assertRaises(BlockedShortcutError):
            check_effective_chord((parse_key("Tab"),), held_modifier_vks=frozenset({VK_LMENU}))
        with self.assertRaises(BlockedShortcutError):
            check_effective_chord((parse_key("Escape"),), held_modifier_vks=frozenset({VK_LCONTROL}))
        with self.assertRaises(BlockedShortcutError):
            check_effective_chord((parse_key("Delete"),), held_modifier_vks=frozenset({VK_LCONTROL, VK_LMENU}))
        with self.assertRaises(BlockedShortcutError):
            check_effective_chord((parse_key("r"),), held_modifier_vks=frozenset({VK_LWIN}))
        check_effective_chord((parse_key("s"),), held_modifier_vks=frozenset({VK_LCONTROL}))

        # Physical modifiers for text
        check_physical_modifiers_for_text(frozenset({VK_LSHIFT}))
        for mod_vk in (VK_LCONTROL, VK_LMENU, VK_LWIN):
            with self.assertRaises(BlockedShortcutError):
                check_physical_modifiers_for_text(frozenset({mod_vk}))


class PngCodecTests(unittest.TestCase):
    def test_bgra_crop_encode_and_decode_roundtrip(self):
        bgra = _make_bgra_pattern(20, 12)
        rgb = bgra_to_rgb(bgra, 20, 12)
        self.assertFalse(is_blank_black_rgb(rgb))
        self.assertTrue(is_blank_black_rgb(bytes(20 * 12 * 3)))

        cropped = crop_rgb(rgb, 20, 12, CropRegion(x=4, y=2, width=8, height=6))
        png = encode_png_rgb(cropped, 8, 6)
        meta = inspect_png(png)
        self.assertEqual((meta["width"], meta["height"], meta["color_type"]), (8, 6, 2))
        dw, dh, decoded_rgb = decode_png_rgb(png)
        self.assertEqual((dw, dh), (8, 6))
        self.assertEqual(decoded_rgb, cropped)


class SafetyGuardTests(unittest.TestCase):
    def test_sliding_window_rate_limit_and_session_cap(self):
        clock = FakeClock(100.0)
        guard = SafetyGuard(
            SafetyConfig(max_actions_per_window=2, rate_window_seconds=5.0, max_session_actions=3, kill_switch_file=None),
            clock=clock,
            env={},
        )
        guard.acquire_action_slot("click")
        guard.acquire_action_slot("click")
        with self.assertRaises(RateLimitError) as ctx:
            guard.acquire_action_slot("click")
        self.assertAlmostEqual(ctx.exception.details["retry_after_seconds"], 5.0, places=2)

        clock.advance(5.01)
        guard.acquire_action_slot("click")
        clock.advance(10.0)
        with self.assertRaises(RateLimitError):
            guard.acquire_action_slot("click")

    def test_env_file_and_memory_kill_switches(self):
        with tempfile.TemporaryDirectory() as tmp:
            sentinel = Path(tmp) / "stop.kill"
            env = {}
            guard = SafetyGuard(SafetyConfig(kill_switch_file=sentinel), env=env)

            guard.engage_kill_switch("manual test")
            with self.assertRaises(SafetyTrippedError):
                guard.acquire_action_slot("click")
            guard.reset_in_memory_kill_switch()
            guard.acquire_action_slot("click")

            sentinel.write_text("STOP", encoding="utf-8")
            guard.reset_in_memory_kill_switch()
            with self.assertRaises(SafetyTrippedError) as ctx:
                guard.acquire_action_slot("click")
            self.assertEqual(ctx.exception.details["triggers"][0]["source"], "file")
            sentinel.unlink()

            env["CRUSADER_GUI_MCP_KILL_SWITCH"] = "1"
            with self.assertRaises(SafetyTrippedError) as ctx2:
                guard.acquire_action_slot("press_key")
            self.assertEqual(ctx2.exception.details["triggers"][0]["source"], "env")


class ServiceAndMcpServerTests(unittest.TestCase):
    def setUp(self):
        self.tempdir = tempfile.TemporaryDirectory()
        self.shot_dir = Path(self.tempdir.name) / "shots"
        self.shot_dir.mkdir(parents=True, exist_ok=True)
        self.clock = FakeClock(50.0)
        self.backend = FakeWindowBackend(_sample_windows(), foreground_hwnd=0x00100100)
        self.allowlist = _make_test_allowlist(self.backend)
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
            sleeper=lambda _s: None,
            now_utc=lambda: self.fixed_time,
        )
        self.server = McpServer(self.service)
        self.game_wid = make_window_id(0x00100100, 4100)
        self.loader_wid = make_window_id(0x00100200, 4200)
        self.picker_wid = make_window_id(0x00100250, 4201)
        self.minimized_wid = make_window_id(0x00100300, 4300)

    def tearDown(self):
        self.tempdir.cleanup()

    def test_discovery_and_allowlist_hard_rejection(self):
        listed = self.service.list_game_windows(include_minimized=True)
        self.assertEqual(listed["count"], 4)
        self.assertEqual({w["hwnd"] for w in listed["windows"]}, {0x00100100, 0x00100200, 0x00100250, 0x00100300})

        non_min = self.service.list_game_windows(include_minimized=False)
        self.assertEqual(non_min["count"], 3)

        for denied_hwnd in (0x00200100, 0x00200200, 0x00200210, 0x00200220, 0x00200250, 0x00200280, 0x00200300):
            with self.assertRaises(AllowlistDeniedError):
                self.service.get_window_info(window_id=denied_hwnd)
        with self.assertRaises(WindowNotFoundError):
            self.service.get_window_info(window_id=0x00999999)

    def test_screenshot_confinement_enforces_pinned_dirs_links_and_fail_closed_handle_lookup(self):
        outside_dir = Path(self.tempdir.name) / "outside"
        outside_dir.mkdir()
        external_target = outside_dir / "protected.png"
        external_target.write_bytes(b"ORIGINAL_SECRET")

        # 1. File symlink placed inside screenshot_dir using basename filename=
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

        # 2. NTFS directory junction placed inside screenshot_dir using output_path= (ALWAYS supported on Windows)
        ran_junction = False
        if os.name == "nt":
            junc_dir = self.shot_dir / "linked_sub"
            res = subprocess.run(
                ["cmd", "/c", "mklink", "/J", str(junc_dir), str(outside_dir)],
                capture_output=True,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            )
            self.assertEqual(res.returncode, 0, f"mklink /J must succeed in temp dir: {res.stderr}")
            ran_junction = True
            with self.assertRaises(PathPolicyError):
                self.service.capture_screenshot(window_id=self.game_wid, output_path=r"linked_sub\escape.png")
            self.assertFalse((outside_dir / "escape.png").exists())

            # 3. Configured screenshot_dir itself being a junction MUST fail closed!
            junc_root = Path(self.tempdir.name) / "root_junction"
            res2 = subprocess.run(
                ["cmd", "/c", "mklink", "/J", str(junc_root), str(outside_dir)],
                capture_output=True,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            )
            self.assertEqual(res2.returncode, 0)
            bad_svc = CrusaderGuiService(
                self.backend,
                allowlist=self.allowlist,
                safety=self.safety,
                screenshot_dir=junc_root,
                sleeper=lambda _s: None,
                now_utc=lambda: self.fixed_time,
            )
            with self.assertRaises(PathPolicyError):
                bad_svc.capture_screenshot(window_id=self.game_wid, filename="nope.png")

            # 4. Handle final-path lookup failure MUST fail closed (never silently proceed)!
            with patch.object(gui_service_mod, "_final_path_for_fd", return_value=None):
                with self.assertRaises(PathPolicyError):
                    self.service.capture_screenshot(window_id=self.game_wid, filename="handle_fail.png")
            self.assertFalse((self.shot_dir / "handle_fail.png").exists())

        self.assertTrue(ran_symlink or ran_junction, "At least one real link/junction assertion must execute")

        # 5. Normal capture into nested subdir succeeds with pinned directory handles
        full = self.service.capture_screenshot(window_id=self.game_wid, output_path=r"nested\castle_view.png")
        self.assertEqual((full["width"], full["height"]), (944, 532))
        self.assertEqual(inspect_png(Path(full["path"]).read_bytes())["width"], 944)
        self.assertEqual(self.safety.status()["total_session_actions"], 0)

    def test_window_scoped_capture_invariance_and_wgc_fallback_without_desktop_bitblt(self):
        # 1. If window resizes or changes DPI mid-capture, discard frame with WINDOW_STATE_CHANGED!
        def _resize_during_capture(rec, mode):
            resized = RawWindowRecord(**{**rec.__dict__, "client_rect": Rect(108, 130, 900, 600)})
            self.backend.windows[rec.hwnd] = resized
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
        self.assertFalse((self.shot_dir / "resized.png").exists())

        # Restore original geometry and test DPI change mid-capture
        self.backend.windows[0x00100100] = _sample_windows()[0]

        def _dpi_change_during_capture(rec, mode):
            rescaled = RawWindowRecord(**{**rec.__dict__, "dpi": 192})
            self.backend.windows[rec.hwnd] = rescaled
            return CapturedFrame(
                width=rec.client_rect.width,
                height=rec.client_rect.height,
                bgra=_make_bgra_pattern(rec.client_rect.width, rec.client_rect.height),
                method="print_window_client",
                foreground_required=False,
                focus_changed=False,
            )

        self.backend.capture_override = _dpi_change_during_capture
        with self.assertRaises(CaptureError) as ctx2:
            self.service.capture_screenshot(window_id=self.game_wid, filename="rescaled.png")
        self.assertEqual(ctx2.exception.code, "WINDOW_STATE_CHANGED")
        self.assertFalse((self.shot_dir / "rescaled.png").exists())

        # 2. Win32WindowBackend has NO desktop-DC BitBlt fallback and falls back strictly to WGC -> fail closed!
        if os.name == "nt":
            wb = Win32WindowBackend(init_dpi_awareness=False)
            self.assertFalse(hasattr(wb, "_try_isolated_foreground_bitblt"))
            game = _sample_windows()[0]
            black = bytes(game.client_rect.width * game.client_rect.height * 4)
            non_black = _make_bgra_pattern(game.client_rect.width, game.client_rect.height)

            # AUTO: blank PrintWindow -> WGC succeeds with isolated frame
            with (
                patch.object(wb, "_try_print_window_client", return_value=black),
                patch.object(wb, "_try_print_window_full", return_value=black),
                patch.object(wb, "_try_wgc_capture", return_value=non_black),
            ):
                frame = wb.capture_window(game, mode=CaptureMode.AUTO)
                self.assertEqual(frame.method, "wgc")
                self.assertFalse(frame.focus_changed)
                self.assertFalse(frame.foreground_required)

            # AUTO: blank PrintWindow + unavailable WGC -> fails closed with ISOLATED_CAPTURE_UNAVAILABLE
            with (
                patch.object(wb, "_try_print_window_client", return_value=black),
                patch.object(wb, "_try_print_window_full", return_value=black),
                patch.object(wb, "_try_wgc_capture", return_value=None),
            ):
                with self.assertRaises(CaptureError) as ctx3:
                    wb.capture_window(game, mode=CaptureMode.AUTO)
                self.assertEqual(ctx3.exception.code, "ISOLATED_CAPTURE_UNAVAILABLE")
                self.assertTrue(ctx3.exception.details.get("foreground_required"))

    def test_multi_step_input_aborts_when_authorization_or_child_ownership_lost(self):
        # 1. type_text aborts mid-string when foreground browser navigates to non-allowlisted title!
        self.backend.foreground_hwnd = 0x00100200
        typed_chars: list[str] = []

        def _navigate_after_two(ch: str) -> None:
            typed_chars.append(ch)
            if len(typed_chars) == 2:
                rec = self.backend.windows[0x00100200]
                self.backend.windows[0x00100200] = RawWindowRecord(**{**rec.__dict__, "title": "Bank Login - Edge"})

        self.backend.on_char_callback = _navigate_after_two
        with self.assertRaises(AllowlistDeniedError):
            self.service.type_text(window_id=self.loader_wid, text="ABCDEF", focus_policy="verify_allowlisted")
        self.assertEqual(typed_chars, ["A", "B"])  # Stopped immediately before 'C'!
        self.backend.on_char_callback = None

        # 2. press_key repeats abort mid-sequence when loader parent dies
        self.backend.windows[0x00100200] = _sample_windows()[1]
        key_downs = 0

        def _kill_parent_after_two(key: KeySpec, down: bool) -> None:
            nonlocal key_downs
            if down:
                key_downs += 1
                if key_downs == 2:
                    self.backend.processes.pop(4199, None)

        self.backend.on_key_callback = _kill_parent_after_two
        with self.assertRaises(AllowlistDeniedError):
            self.service.press_key(window_id=self.loader_wid, key="F8", repeat=5, focus_policy="verify_allowlisted")
        self.assertEqual(key_downs, 2)
        self.backend.on_key_callback = None

        # Restore parent process and test hotkey abort releases already-pressed modifier
        self.backend.processes[4199] = ProcessIdentity(
            pid=4199, process_path=LOADER_PY_EXE, creation_time=900001, parent_pid=100, command_line=LOADER_CMDLINE
        )
        self.backend.events.clear()

        def _revoke_after_ctrl(key: KeySpec, down: bool) -> None:
            if down and key.canonical_name == "ctrl":
                rec = self.backend.windows[0x00100200]
                self.backend.windows[0x00100200] = RawWindowRecord(**{**rec.__dict__, "title": "Navigated Away"})

        self.backend.on_key_callback = _revoke_after_ctrl
        with self.assertRaises(AllowlistDeniedError):
            self.service.hotkey(window_id=self.loader_wid, keys="Ctrl+S", focus_policy="verify_allowlisted")
        self.assertIn(("send_key", "ctrl", VK_LCONTROL, False), self.backend.events)
        self.assertNotIn(("send_key", "s", ord("S"), True), self.backend.events)
        self.backend.on_key_callback = None

        # 3. Background drag aborts if pinned child loses ownership, without posting release to unowned child!
        self.backend.windows[0x00100200] = _sample_windows()[1]
        self.backend.child_resolver = lambda hwnd, cx, cy: 0xC1
        self.backend.events.clear()
        moves = 0

        def _reparent_child_on_step_2(_cx: int, _cy: int) -> None:
            nonlocal moves
            moves += 1
            if moves == 2:  # initial move + step 1 -> reparent before step 2
                self.backend.descendants_by_root[0x00100200].discard(0xC1)

        self.backend.on_move_callback = _reparent_child_on_step_2
        with self.assertRaises(FocusPolicyError) as ctx:
            self.service.drag(
                window_id=self.loader_wid,
                start_x=10,
                start_y=10,
                end_x=100,
                end_y=10,
                steps=4,
                focus_policy="background_message_only",
            )
        self.assertEqual(ctx.exception.code, "CHILD_TARGET_LOST")
        # Must NOT have posted WM_LBUTTONUP to reparented/unowned child 0xC1!
        ups = [e for e in self.backend.events if e[0] == "post_mouse_button" and e[6] is False]
        self.assertEqual(ups, [])
        self.backend.on_move_callback = None

    def test_background_keyboard_routes_to_focused_descendant_and_fails_closed_when_unfocused(self):
        # 1. With hwndFocus = 0x001002E1, type_text and press_key target 0x001002E1 directly!
        self.backend.events.clear()
        res_type = self.service.type_text(
            window_id=self.loader_wid, text="Hi", focus_policy="background_message_only"
        )
        self.assertEqual(res_type["target_hwnd_hex"], "0x001002E1")
        self.assertEqual(
            self.backend.events,
            [
                ("post_char", 0x00100200, 0x001002E1, "H"),
                ("post_char", 0x00100200, 0x001002E1, "i"),
            ],
        )

        # 2. When hwndFocus == 0 and window has child controls, fail closed with BACKGROUND_FOCUS_UNAVAILABLE!
        self.backend.thread_focus_by_hwnd[0x00100200] = 0
        self.backend.has_children_by_hwnd[0x00100200] = True
        with self.assertRaises(FocusPolicyError) as ctx:
            self.service.press_key(window_id=self.loader_wid, key="F8", focus_policy="background_message_only")
        self.assertEqual(ctx.exception.code, "BACKGROUND_FOCUS_UNAVAILABLE")

        # 3. Single-HWND window with no child controls still delivers to top-level HWND
        self.backend.has_children_by_hwnd[0x00100100] = False
        self.backend.thread_focus_by_hwnd[0x00100100] = 0
        self.backend.events.clear()
        res_game = self.service.press_key(
            window_id=self.game_wid, key="F8", focus_policy="background_message_only"
        )
        self.assertEqual(res_game["target_hwnd_hex"], "0x00100100")

        # 4. Background scroll resolves child control under target point
        self.backend.child_resolver = lambda hwnd, cx, cy: 0xC1 if cx < 500 else 0xC2
        self.backend.events.clear()
        self.service.scroll(
            window_id=self.loader_wid, x=100, y=100, delta=3, focus_policy="background_message_only"
        )
        self.assertEqual(self.backend.events[0][:3], ("post_mouse_wheel", 0x00100200, 0xC1))

    def test_foreground_mouse_capture_conflict_and_physical_modifier_guards(self):
        # 1. Another window holding mouse capture blocks foreground pointer input with zero SendInput calls
        self.backend.foreground_hwnd = 0x00100100
        self.backend.foreground_capture_hwnd = 0x00999999
        self.backend.events.clear()
        with self.assertRaises(FocusPolicyError) as ctx:
            self.service.click(window_id=self.game_wid, x=50, y=50)
        self.assertEqual(ctx.exception.code, "MOUSE_CAPTURE_CONFLICT")
        self.assertEqual(self.backend.events, [])
        self.backend.foreground_capture_hwnd = 0

        # 2. Physical Alt held blocks press_key("Tab") and type_text("abc") BEFORE focus activation!
        self.backend.active_modifier_vks = frozenset({VK_LMENU})
        self.backend.events.clear()
        with self.assertRaises(BlockedShortcutError):
            self.service.press_key(window_id=self.loader_wid, key="Tab", focus_policy="activate_allowlisted")
        with self.assertRaises(BlockedShortcutError):
            self.service.type_text(window_id=self.loader_wid, text="abc", focus_policy="activate_allowlisted")
        self.assertEqual(self.backend.events, [])  # Never even activated window!
        self.backend.active_modifier_vks = frozenset()

    def test_foreground_atomic_batching_double_click_and_drag_per_step_revalidation(self):
        res = self.service.click(window_id=self.game_wid, x=100, y=40, coordinate_space="logical_px")
        self.assertEqual(res["screen_point"], {"x": 258, "y": 190})
        self.assertEqual(
            self.backend.events[-2:],
            [
                ("send_mouse_move_and_button", 258, 190, "left", True),
                ("send_mouse_move_and_button", 258, 190, "left", False),
            ],
        )

        self.backend.events.clear()
        self.service.scroll(window_id=self.game_wid, delta=-2, x=50, y=50)
        self.assertEqual(self.backend.events, [("send_mouse_move_and_wheel", 158, 180, -2, False)])

        self.backend.foreground_hwnd = 0x00100200
        self.backend._tap_count = 0
        self.backend.obstruct_after_taps = (1, 0x00200100)
        with self.assertRaises(FocusPolicyError):
            self.service.double_click(window_id=self.loader_wid, x=10, y=10)
        self.backend.obstruct_after_taps = None
        self.backend.obstructing_hwnd_by_point.clear()

        self.backend.events.clear()
        self.backend.obstructing_hwnd_by_point[(250, 242)] = 0x00200100
        with self.assertRaises(FocusPolicyError):
            self.service.drag(window_id=self.loader_wid, start_x=10, start_y=10, end_x=90, end_y=10, steps=2)
        # Button released safely in finally
        self.assertIn(self.backend.events[-1][0], ("send_mouse_button", "send_mouse_move_and_button"))
        self.assertIs(self.backend.events[-1][-1], False)
        self.backend.obstructing_hwnd_by_point.clear()

    def test_background_drag_preserves_child_target_and_held_button_and_utf16_surrogates(self):
        self.backend.child_resolver = lambda hwnd, cx, cy: 0xC1 if cx < 500 else 0xC2
        self.backend.events.clear()

        self.service.drag(
            window_id=self.loader_wid,
            start_x=100,
            start_y=100,
            end_x=700,
            end_y=100,
            steps=3,
            button="left",
            focus_policy="background_message_only",
        )
        targets = {ev[2] for ev in self.backend.events if ev[0] in ("post_mouse_move", "post_mouse_button")}
        self.assertEqual(targets, {0xC1})
        drag_moves = [ev for ev in self.backend.events if ev[0] == "post_mouse_move"][1:]
        self.assertEqual(len(drag_moves), 3)
        self.assertTrue(all(ev[5] == "left" for ev in drag_moves))
        self.assertEqual(self.backend.events[-1][:7], ("post_mouse_button", 0x00100200, 0xC1, 700, 100, "left", False))

        if os.name == "nt":
            wb = Win32WindowBackend(init_dpi_awareness=False)
            posted: list[tuple] = []
            wb._user32.PostMessageW = lambda hwnd, msg, wp, lp: posted.append((hwnd, msg, wp, lp)) or True
            wb.post_char(0x1234, "\U0001F3F0", target_hwnd=0x5678)
            wb.post_char(0x1234, "A", target_hwnd=0x5678)
            self.assertEqual(
                [(h, m, wp) for h, m, wp, _ in posted],
                [(0x5678, WM_CHAR, 0xD83C), (0x5678, WM_CHAR, 0xDFF0), (0x5678, WM_CHAR, ord("A"))],
            )

    def test_mcp_protocol_strict_validation_nulls_surrogates_and_framing(self):
        # 1. ID-less & id=None tools/call produce zero side effects
        self.backend.events.clear()
        resp_no_id = self.server.handle_message({
            "jsonrpc": "2.0",
            "method": "tools/call",
            "params": {"name": "click", "arguments": {"window_id": self.game_wid, "x": 10, "y": 10}},
        })
        self.assertIsNone(resp_no_id)
        self.assertEqual(self.backend.events, [])

        resp_null_id = self.server.handle_message({
            "jsonrpc": "2.0",
            "id": None,
            "method": "tools/call",
            "params": {"name": "click", "arguments": {"window_id": self.game_wid, "x": 10, "y": 10}},
        })
        self.assertEqual(resp_null_id["error"]["code"], -32600)
        self.assertEqual(self.safety.status()["total_session_actions"], 0)

        # 2. Explicit null for optional object ('region': null) MUST be rejected, never capture full window!
        null_crop = self.server.handle_message({
            "jsonrpc": "2.0",
            "id": 4,
            "method": "tools/call",
            "params": {"name": "capture_screenshot", "arguments": {"window_id": self.game_wid, "region": None}},
        })
        self.assertTrue(null_crop["result"]["isError"])
        self.assertEqual(json.loads(null_crop["result"]["content"][0]["text"])["error"]["code"], "INVALID_ARGUMENT")
        self.assertEqual(self.backend.events, [])

        # 3. Nested crop extra field rejected
        bad_crop = self.server.handle_message({
            "jsonrpc": "2.0",
            "id": 5,
            "method": "tools/call",
            "params": {
                "name": "capture_screenshot",
                "arguments": {
                    "window_id": self.game_wid,
                    "region": {"x": 0, "y": 0, "width": 10, "height": 10, "unexpected": 99},
                },
            },
        })
        self.assertTrue(bad_crop["result"]["isError"])
        self.assertEqual(json.loads(bad_crop["result"]["content"][0]["text"])["error"]["code"], "INVALID_ARGUMENT")

        # 4. Schema checks: capture_mode advertises window-scoped ['auto','print_window','wgc'] with no BitBlt flag,
        #    and scroll.delta excludes 0 via anyOf
        cap_schema = next(t for t in TOOL_DEFINITIONS if t["name"] == "capture_screenshot")
        self.assertEqual(
            cap_schema["inputSchema"]["properties"]["capture_mode"]["enum"],
            ["auto", "print_window", "wgc"],
        )
        self.assertNotIn("allow_foreground_fallback", cap_schema["inputSchema"]["properties"])

        scroll_schema = next(t for t in TOOL_DEFINITIONS if t["name"] == "scroll")
        self.assertIn("anyOf", scroll_schema["inputSchema"]["properties"]["delta"])
        zero_scroll = self.server.handle_message({
            "jsonrpc": "2.0",
            "id": 6,
            "method": "tools/call",
            "params": {"name": "scroll", "arguments": {"window_id": self.game_wid, "delta": 0}},
        })
        self.assertTrue(zero_scroll["result"]["isError"])
        self.assertEqual(json.loads(zero_scroll["result"]["content"][0]["text"])["error"]["code"], "INVALID_ARGUMENT")

        # 5. Lone UTF-16 surrogate in type_text rejected BEFORE safety budget/backend, and stdio loop stays alive!
        bad_surrogate_raw = (
            '{"jsonrpc":"2.0","id":7,"method":"tools/call","params":'
            f'{{"name":"type_text","arguments":{{"window_id":"{self.game_wid}","text":"\\uD800"}}}}}}\n'
            '{"jsonrpc":"2.0","id":8,"method":"ping"}\n'
        ).encode("utf-8")
        out_surrogate = io.BytesIO()
        run_stdio_server(self.server, stdin=io.BytesIO(bad_surrogate_raw), stdout=out_surrogate)
        surrogate_lines = [json.loads(line) for line in out_surrogate.getvalue().decode("utf-8").splitlines()]
        self.assertEqual([m["id"] for m in surrogate_lines], [7, 8])
        self.assertTrue(surrogate_lines[0]["result"]["isError"])
        self.assertEqual(
            json.loads(surrogate_lines[0]["result"]["content"][0]["text"])["error"]["code"],
            "INVALID_ARGUMENT",
        )
        self.assertEqual(self.safety.status()["total_session_actions"], 0)
        self.assertEqual(self.backend.events, [])

        # 6. Content-Length framing roundtrip
        body = json.dumps({"jsonrpc": "2.0", "id": 20, "method": "ping"}).encode("utf-8")
        framed_in = f"Content-Length: {len(body)}\r\n\r\n".encode("ascii") + body
        framed_out = io.BytesIO()
        run_stdio_server(self.server, stdin=io.BytesIO(framed_in), stdout=framed_out)
        self.assertTrue(framed_out.getvalue().startswith(b"Content-Length: "))

    def test_win32_ctypes_structure_sizes(self):
        expected_input = 40 if struct.calcsize("P") == 8 else 28
        self.assertEqual(ctypes.sizeof(INPUT), expected_input)
        self.assertEqual(ctypes.sizeof(BITMAPINFOHEADER), 40)
        if os.name == "nt":
            self.assertEqual(ctypes.sizeof(MONITORINFOEXW), 104)


if __name__ == "__main__":
    unittest.main()
