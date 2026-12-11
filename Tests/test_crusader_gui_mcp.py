"""Unit and regression tests for Tools/CrusaderGuiMcp (py -3 -B -m unittest discover -s Tests -v)."""
from __future__ import annotations

from contextlib import redirect_stderr
import ctypes
from datetime import datetime, timezone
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
    WindowStateError,
)
from Tools.CrusaderGuiMcp.keys import KeySpec, parse_hotkey, parse_key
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
    TrustedLoaderSession,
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
TRUSTED_LOADER_SESSION = TrustedLoaderSession(
    loader_pid=4199,
    loader_creation_time=900001,
    loader_exe=LOADER_PY_EXE,
    browser_pid=4200,
    browser_creation_time=900002,
    browser_exe=EDGE_EXE,
)


class FakeWindowBackend:
    """In-memory WindowBackend mock recording every Win32 call for deterministic CI tests."""

    def __init__(self, windows: list[RawWindowRecord], *, foreground_hwnd: int = 0) -> None:
        self.windows: dict[int, RawWindowRecord] = {w.hwnd: w for w in windows}
        self.processes: dict[int, ProcessIdentity] = {
            4199: ProcessIdentity(pid=4199, process_path=LOADER_PY_EXE, creation_time=900001),
            4200: ProcessIdentity(pid=4200, process_path=EDGE_EXE, creation_time=900002),
            4100: ProcessIdentity(pid=4100, process_path=GAME_EXE_PATH, creation_time=900000),
            4300: ProcessIdentity(pid=4300, process_path=LOADER_PY_EXE, creation_time=900003),
        }
        self.foreground_hwnd = foreground_hwnd
        self.activate_result = True
        self.obstructing_hwnd_by_point: dict[tuple[int, int], int] = {}
        self.occluding_window: tuple[int, Rect] | None = None
        self.virtual_screen = Rect(-1920, 0, 1920, 1080)
        self.events: list[tuple] = []
        self.capture_override = None
        self.drop_focus_after_moves: int | None = None
        self.obstruct_after_taps: tuple[int, int] | None = None
        self.child_resolver = lambda hwnd, cx, cy: hwnd
        self._move_count = 0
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

    def find_occluding_window(self, hwnd: int, target_rect: Rect) -> tuple[int, Rect] | None:
        return self.occluding_window

    def get_virtual_screen_rect(self) -> Rect:
        return self.virtual_screen

    def supports_wgc(self) -> bool:
        return False

    def capture_window(
        self,
        record: RawWindowRecord,
        *,
        mode: CaptureMode,
        allow_foreground_fallback: bool,
        on_before_activate=None,
    ) -> CapturedFrame:
        self.events.append(("capture_window", record.hwnd, mode.value, allow_foreground_fallback))
        if self.capture_override is not None:
            return self.capture_override(record, mode, allow_foreground_fallback, on_before_activate)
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
        self._move_count += 1
        if self.drop_focus_after_moves is not None and self._move_count >= self.drop_focus_after_moves:
            self.foreground_hwnd = 0xDEAD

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

    def send_mouse_wheel(self, delta_detents: int, *, horizontal: bool = False) -> None:
        self.events.append(("send_mouse_wheel", delta_detents, horizontal))

    def send_mouse_move_and_wheel(
        self, screen_x: int, screen_y: int, delta_detents: int, *, horizontal: bool = False
    ) -> None:
        self.events.append(("send_mouse_move_and_wheel", screen_x, screen_y, delta_detents, horizontal))

    def send_key(self, key: KeySpec, *, down: bool) -> None:
        self.events.append(("send_key", key.canonical_name, key.vk, down))

    def send_unicode_char(self, ch: str) -> None:
        self.events.append(("send_unicode_char", ch))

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
        screen_x: int,
        screen_y: int,
        delta_detents: int,
        *,
        horizontal: bool = False,
    ) -> None:
        self.events.append(("post_mouse_wheel", hwnd, screen_x, screen_y, delta_detents, horizontal))

    def post_key(self, hwnd: int, key: KeySpec, *, down: bool) -> None:
        self.events.append(("post_key", hwnd, key.canonical_name, key.vk, down))

    def post_char(self, hwnd: int, ch: str) -> None:
        self.events.append(("post_char", hwnd, ch))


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
            hwnd=0x00100300,
            pid=4300,
            process_name="python.exe",
            process_path=LOADER_PY_EXE,
            process_creation_time=900003,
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
        # Ordinary Edge window with EXACT Mod Loader title & class, NOT bound to active ModLoader/app.py launch receipt!
        RawWindowRecord(
            hwnd=0x00200200,
            pid=5200,
            process_name="msedge.exe",
            process_path=EDGE_EXE,
            process_creation_time=910002,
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
        # Unrelated Python TkTopLevel sharing test harness title prefix WITHOUT harness marker!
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
        # Spoofed Unity executable outside a real Crusader DE game directory!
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
            process_creation_time=910003,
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


def _make_test_allowlist(backend: FakeWindowBackend, *, loader_session=TRUSTED_LOADER_SESSION) -> WindowAllowlist:
    return WindowAllowlist(
        game_exe_verifier=lambda exe: os.path.normcase(exe) == os.path.normcase(GAME_EXE_PATH),
        loader_session_provider=lambda: loader_session,
        process_lookup=backend.get_process_identity,
    )


class AllowlistTests(unittest.TestCase):
    def test_trusted_launch_identity_allows_legitimate_and_rejects_spoofs(self):
        backend = FakeWindowBackend(_sample_windows())
        allowlist = _make_test_allowlist(backend)
        windows = {w.hwnd: w for w in _sample_windows()}

        self.assertEqual(allowlist.authorize(windows[0x00100100]).matched_rule, "crusader_de")
        self.assertEqual(allowlist.authorize(windows[0x00100200]).matched_rule, "crusader_mod_loader")
        self.assertEqual(allowlist.authorize(windows[0x00100300]).matched_rule, "test_harness")

        # Spoofed Notepad, ordinary Edge browser with exact 'Crusader Mod Loader' title,
        # unmarked Python TkTopLevel, spoofed fake-path Unity exe, and Progman shell MUST ALL fail.
        for denied_hwnd in (0x00200100, 0x00200200, 0x00200250, 0x00200280, 0x00200300):
            with self.assertRaises(AllowlistDeniedError, msg=f"HWND 0x{denied_hwnd:08X} must be rejected"):
                allowlist.authorize(windows[denied_hwnd])

        # If the ModLoader/app.py process exits (dead loader PID), even the browser PID is rejected!
        del backend.processes[4199]
        with self.assertRaises(AllowlistDeniedError):
            allowlist.authorize(windows[0x00100200])

    def test_verify_game_install_exe_checks_real_data_layout(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            fake_exe = root / "Stronghold Crusader Definitive Edition.exe"
            fake_exe.touch()
            self.assertFalse(verify_game_install_exe(str(fake_exe)))
            managed = root / "Stronghold Crusader Definitive Edition_Data" / "Managed"
            managed.mkdir(parents=True)
            (managed / "Assembly-CSharp.dll").touch()
            self.assertTrue(verify_game_install_exe(str(fake_exe)))

    def test_modloader_open_window_writes_and_cleans_isolated_launch_receipt(self):
        import app as modloader_app

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            fake_edge = root / "Microsoft" / "Edge" / "Application" / "msedge.exe"
            fake_edge.parent.mkdir(parents=True)
            fake_edge.touch()
            receipt_file = root / "active-window.json"

            fake_proc = MagicMock()
            fake_proc.pid = 7777
            with (
                patch.dict(os.environ, {"ProgramFiles(x86)": str(root), "CRUSADER_MOD_LOADER_SESSION_FILE": str(receipt_file)}),
                patch.object(modloader_app.subprocess, "Popen", return_value=fake_proc) as popen_mock,
                patch.object(modloader_app, "_process_creation_time", side_effect=lambda pid: 1000 + int(pid)),
            ):
                with modloader_app.window_session("http://127.0.0.1:12345/secret/", open_browser=True) as receipt:
                    self.assertIsNotNone(receipt)
                    cmd = popen_mock.call_args.args[0]
                    self.assertTrue(any(arg.startswith("--user-data-dir=") for arg in cmd))
                    self.assertIn("--app=http://127.0.0.1:12345/secret/", cmd)
                    self.assertTrue(receipt_file.is_file())
                    saved = json.loads(receipt_file.read_text(encoding="utf-8"))
                    self.assertEqual(saved["browser_pid"], 7777)
                    self.assertEqual(saved["loader_pid"], os.getpid())
                # Receipt cleaned up on session exit
                self.assertFalse(receipt_file.exists())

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
        # Missing process or class or title constraints MUST fail
        with self.assertRaises(ValidationError):
            WindowAllowlist(extra_rules=[AllowlistRule(name="no_proc", description="no proc", title_prefixes=("X",), class_names=("Y",))])
        with self.assertRaises(ValidationError):
            WindowAllowlist(extra_rules=[AllowlistRule(name="no_class", description="no class", title_prefixes=("X",), process_names=("p.exe",))])
        with self.assertRaises(ValidationError):
            WindowAllowlist(extra_rules=[AllowlistRule(name="no_title", description="no title", class_names=("Y",), process_names=("p.exe",))])

        # CLI must reject single test flags without process + class + title prefix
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

    def test_blocked_os_escape_shortcuts_and_malformed_chords(self):
        for dangerous in ("Alt+Tab", "Alt+Shift+Tab", "Alt+Escape", "Ctrl+Escape", "Ctrl+Alt+Delete", "Ctrl+Shift+Escape", "Win+R", "LWin+L"):
            with self.assertRaises(BlockedShortcutError):
                parse_hotkey(dangerous)
        with self.assertRaises(BlockedShortcutError):
            parse_key("Win")
        for invalid in ("", "Ctrl+", "Ctrl+Ctrl+S", "NonExistentKey"):
            with self.assertRaises(ShortcutError):
                parse_hotkey(invalid)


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
        self.minimized_wid = make_window_id(0x00100300, 4300)

    def tearDown(self):
        self.tempdir.cleanup()

    def test_discovery_and_allowlist_hard_rejection(self):
        listed = self.service.list_game_windows(include_minimized=True)
        self.assertEqual(listed["count"], 3)
        self.assertEqual({w["hwnd"] for w in listed["windows"]}, {0x00100100, 0x00100200, 0x00100300})

        non_min = self.service.list_game_windows(include_minimized=False)
        self.assertEqual(non_min["count"], 2)

        for denied_hwnd in (0x00200100, 0x00200200, 0x00200250, 0x00200280, 0x00200300):
            with self.assertRaises(AllowlistDeniedError):
                self.service.get_window_info(window_id=denied_hwnd)
        with self.assertRaises(WindowNotFoundError):
            self.service.get_window_info(window_id=0x00999999)

    def test_screenshot_confinement_rejects_symlinks_and_ntfs_junctions(self):
        outside_dir = Path(self.tempdir.name) / "outside"
        outside_dir.mkdir()
        external_target = outside_dir / "protected.png"
        external_target.write_bytes(b"ORIGINAL_SECRET")

        # 1. File symlink placed inside screenshot_dir using basename filename=
        link_file = self.shot_dir / "evidence.png"
        try:
            os.symlink(str(external_target), str(link_file))
            created_symlink = True
        except OSError:
            created_symlink = False

        if created_symlink:
            with self.assertRaises(PathPolicyError):
                self.service.capture_screenshot(window_id=self.game_wid, filename="evidence.png")
            self.assertEqual(external_target.read_bytes(), b"ORIGINAL_SECRET")

        # 2. NTFS directory junction placed inside screenshot_dir using output_path=
        if os.name == "nt":
            junc_dir = self.shot_dir / "linked_sub"
            res = subprocess.run(
                ["cmd", "/c", "mklink", "/J", str(junc_dir), str(outside_dir)],
                capture_output=True,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            )
            if res.returncode == 0:
                with self.assertRaises(PathPolicyError):
                    self.service.capture_screenshot(window_id=self.game_wid, output_path=r"linked_sub\escape.png")
                self.assertFalse((outside_dir / "escape.png").exists())

        # Normal capture succeeds and writes cleanly inside shot_dir
        full = self.service.capture_screenshot(window_id=self.game_wid, filename="castle_view.png")
        self.assertEqual((full["width"], full["height"]), (944, 532))
        self.assertEqual(inspect_png(Path(full["path"]).read_bytes())["width"], 944)
        self.assertEqual(self.safety.status()["total_session_actions"], 0)  # PrintWindow uses 0 input budget

    def test_capture_focus_activation_consumes_safety_budget_and_checks_kill_switch(self):
        def _sim_activate(rec, mode, allow_fg, on_before_activate):
            if on_before_activate is not None:
                on_before_activate()
            return CapturedFrame(
                width=rec.client_rect.width,
                height=rec.client_rect.height,
                bgra=_make_bgra_pattern(rec.client_rect.width, rec.client_rect.height),
                method="foreground_bitblt",
                foreground_required=True,
                focus_changed=True,
            )

        self.backend.capture_override = _sim_activate
        # Consumes 1 safety action slot on activation
        res = self.service.capture_screenshot(
            window_id=self.loader_wid,
            capture_mode="foreground_bitblt",
            allow_foreground_fallback=True,
            filename="fg_ok.png",
        )
        self.assertTrue(res["focus_changed"])
        self.assertEqual(self.safety.status()["total_session_actions"], 1)

        # Blocked when kill-switch engaged right before activation!
        self.safety.engage_kill_switch("stop before activate")
        with self.assertRaises(SafetyTrippedError):
            self.service.capture_screenshot(
                window_id=self.loader_wid,
                capture_mode="foreground_bitblt",
                allow_foreground_fallback=True,
                filename="fg_blocked.png",
            )
        self.assertFalse((self.shot_dir / "fg_blocked.png").exists())

    def test_win32_backend_isolation_fails_closed_on_occlusion_movement_and_default_auto(self):
        if os.name != "nt":
            self.skipTest("Windows-specific backend isolation checks")
        wb = Win32WindowBackend(init_dpi_awareness=False)
        game = _sample_windows()[0]
        black = bytes(game.client_rect.width * game.client_rect.height * 4)

        # 1. Default capture_mode='auto' with allow_foreground_fallback=False NEVER silently uses desktop BitBlt!
        with (
            patch.object(wb, "get_window_record", return_value=game),
            patch.object(wb, "_try_print_window_client", return_value=black),
            patch.object(wb, "_try_print_window_full", return_value=black),
            patch.object(wb, "get_foreground_hwnd", return_value=game.hwnd),
            patch.object(wb, "_try_isolated_foreground_bitblt") as fg_mock,
        ):
            with self.assertRaises(CaptureError) as ctx:
                wb.capture_window(game, mode=CaptureMode.AUTO, allow_foreground_fallback=False)
            self.assertTrue(ctx.exception.details.get("foreground_required"))
            fg_mock.assert_not_called()

        # 2. Overlapping always-on-top window fails closed with WINDOW_OCCLUDED before BitBlt
        with (
            patch.object(wb, "get_window_record", return_value=game),
            patch.object(wb, "get_foreground_hwnd", return_value=game.hwnd),
            patch.object(wb, "find_occluding_window", return_value=(0xCAFE, Rect(120, 140, 220, 240))),
        ):
            with self.assertRaises(CaptureError) as ctx:
                wb._try_isolated_foreground_bitblt(game.hwnd, focus_changed=False)
            self.assertEqual(ctx.exception.code, "WINDOW_OCCLUDED")

        # 3. Window movement during BitBlt discards frame and fails closed with WINDOW_GEOMETRY_CHANGED
        moved = RawWindowRecord(**{**game.__dict__, "client_rect": Rect(200, 200, 1144, 732)})
        with (
            patch.object(wb, "get_window_record", side_effect=[game, moved]),
            patch.object(wb, "get_foreground_hwnd", return_value=game.hwnd),
            patch.object(wb, "find_occluding_window", return_value=None),
            patch.object(wb, "_capture_with_dib", return_value=black),
        ):
            with self.assertRaises(CaptureError) as ctx:
                wb._try_isolated_foreground_bitblt(game.hwnd, focus_changed=False)
            self.assertEqual(ctx.exception.code, "WINDOW_GEOMETRY_CHANGED")

    def test_foreground_atomic_batching_double_click_and_drag_per_step_revalidation(self):
        # Click uses atomic send_mouse_move_and_button (single syscall) + button release
        res = self.service.click(window_id=self.game_wid, x=100, y=40, coordinate_space="logical_px")
        self.assertEqual(res["screen_point"], {"x": 258, "y": 190})
        self.assertEqual(
            self.backend.events[-2:],
            [
                ("send_mouse_move_and_button", 258, 190, "left", True),
                ("send_mouse_button", "left", False),
            ],
        )

        # Scroll uses atomic send_mouse_move_and_wheel
        self.backend.events.clear()
        self.service.scroll(window_id=self.game_wid, delta=-2, x=50, y=50)
        self.assertEqual(
            self.backend.events,
            [("send_mouse_move_and_wheel", 158, 180, -2, False)],
        )

        # Double-click revalidates hit-target BEFORE the delayed second press!
        self.backend.foreground_hwnd = 0x00100200
        self.backend._tap_count = 0
        self.backend.obstruct_after_taps = (1, 0x00200100)
        with self.assertRaises(FocusPolicyError):
            self.service.double_click(window_id=self.loader_wid, x=10, y=10)
        self.backend.obstruct_after_taps = None
        self.backend.obstructing_hwnd_by_point.clear()

        # Drag revalidates EVERY intermediate point: if overlay obstructs midpoint, abort & release button!
        self.backend.events.clear()
        # Start (10,10)->(210,242), End (90,10)->(290,242), Midpoint (50,10)->(250,242) obstructed!
        self.backend.obstructing_hwnd_by_point[(250, 242)] = 0x00200100
        with self.assertRaises(FocusPolicyError):
            self.service.drag(window_id=self.loader_wid, start_x=10, start_y=10, end_x=90, end_y=10, steps=2)
        self.assertEqual(self.backend.events[-1], ("send_mouse_button", "left", False))
        self.backend.obstructing_hwnd_by_point.clear()

    def test_background_drag_preserves_child_target_and_held_button_and_utf16_surrogates(self):
        # Child 0xC1 on left half (x < 500), Child 0xC2 on right half (x >= 500)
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
        # EVERY move and the final release MUST go to original child 0xC1, and drag moves carry 'left' (MK_LBUTTON)!
        targets = {ev[2] for ev in self.backend.events if ev[0] in ("post_mouse_move", "post_mouse_button")}
        self.assertEqual(targets, {0xC1})
        drag_moves = [ev for ev in self.backend.events if ev[0] == "post_mouse_move"][1:]
        self.assertEqual(len(drag_moves), 3)
        self.assertTrue(all(ev[5] == "left" for ev in drag_moves))
        self.assertEqual(self.backend.events[-1][:7], ("post_mouse_button", 0x00100200, 0xC1, 700, 100, "left", False))

        # Background post_char sends UTF-16 surrogate pairs for supplementary Unicode characters!
        if os.name == "nt":
            wb = Win32WindowBackend(init_dpi_awareness=False)
            posted: list[tuple] = []
            wb._user32.PostMessageW = lambda hwnd, msg, wp, lp: posted.append((hwnd, msg, wp, lp)) or True
            wb.post_char(0x1234, "\U0001F3F0")  # Castle emoji U+1F3F0 -> 0xD83C, 0xDFF0
            wb.post_char(0x1234, "A")
            self.assertEqual(
                [(m, wp) for _, m, wp, _ in posted],
                [(WM_CHAR, 0xD83C), (WM_CHAR, 0xDFF0), (WM_CHAR, ord("A"))],
            )

    def test_mcp_protocol_rejects_idless_or_null_id_tool_calls_without_side_effects(self):
        # 1. ID-less tools/call MUST NOT execute tool or return null-ID reply!
        self.backend.events.clear()
        resp_no_id = self.server.handle_message({
            "jsonrpc": "2.0",
            "method": "tools/call",
            "params": {"name": "click", "arguments": {"window_id": self.game_wid, "x": 10, "y": 10}},
        })
        self.assertIsNone(resp_no_id)
        self.assertEqual(self.backend.events, [])
        self.assertEqual(self.safety.status()["total_session_actions"], 0)

        # 2. id=None tools/call MUST return -32600 with zero side effects!
        resp_null_id = self.server.handle_message({
            "jsonrpc": "2.0",
            "id": None,
            "method": "tools/call",
            "params": {"name": "click", "arguments": {"window_id": self.game_wid, "x": 10, "y": 10}},
        })
        self.assertEqual(resp_null_id["error"]["code"], -32600)
        self.assertEqual(self.backend.events, [])
        self.assertEqual(self.safety.status()["total_session_actions"], 0)

        # 3. Nested crop schema extra field is rejected at MCP dispatch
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

        # 4. capture_mode schema does NOT advertise unsupported 'wgc'
        cap_schema = next(t for t in TOOL_DEFINITIONS if t["name"] == "capture_screenshot")
        self.assertEqual(
            cap_schema["inputSchema"]["properties"]["capture_mode"]["enum"],
            ["auto", "print_window", "foreground_bitblt"],
        )

        # 5. Stdio JSONL & Content-Length framing roundtrips
        req_jsonl = (
            json.dumps({"jsonrpc": "2.0", "id": 10, "method": "ping"}) + "\n"
            + json.dumps({"jsonrpc": "2.0", "id": 11, "method": "tools/call", "params": {"name": "get_safety_status", "arguments": {}}}) + "\n"
        ).encode("utf-8")
        out_jsonl = io.BytesIO()
        run_stdio_server(self.server, stdin=io.BytesIO(req_jsonl), stdout=out_jsonl)
        lines = [json.loads(line) for line in out_jsonl.getvalue().decode("utf-8").splitlines()]
        self.assertEqual([m["id"] for m in lines], [10, 11])
        self.assertFalse(lines[1]["result"]["isError"])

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
