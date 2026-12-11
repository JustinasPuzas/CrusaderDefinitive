"""Unit tests for Tools/CrusaderGuiMcp (run with py -3 -B -m unittest discover -s Tests -v)."""
from __future__ import annotations

import ctypes
from datetime import datetime, timezone
import io
import json
import os
from pathlib import Path
import struct
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from Tools.CrusaderGuiMcp.allowlist import (
    WindowAllowlist,
    make_window_id,
    parse_window_ref,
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
from Tools.CrusaderGuiMcp.server import McpServer, TOOL_DEFINITIONS, run_stdio_server
from Tools.CrusaderGuiMcp.service import CrusaderGuiService
from Tools.CrusaderGuiMcp.win32_backend import BITMAPINFOHEADER, INPUT, MONITORINFOEXW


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
            buf[idx + 3] = 0  # GDI often leaves alpha=0; PNG encoder must still emit opaque RGB.
            idx += 4
    return bytes(buf)


class FakeClock:
    def __init__(self, start: float = 100.0) -> None:
        self.now = start

    def __call__(self) -> float:
        return self.now

    def advance(self, seconds: float) -> None:
        self.now += seconds


class FakeWindowBackend:
    """In-memory WindowBackend mock recording every Win32 call for deterministic CI tests."""

    def __init__(self, windows: list[RawWindowRecord], *, foreground_hwnd: int = 0) -> None:
        self.windows: dict[int, RawWindowRecord] = {w.hwnd: w for w in windows}
        self.foreground_hwnd = foreground_hwnd
        self.activate_result = True
        self.obstructing_hwnd_by_point: dict[tuple[int, int], int] = {}
        self.virtual_screen = Rect(-1920, 0, 1920, 1080)
        self.events: list[tuple] = []
        self.capture_override = None
        self.drop_focus_after_moves: int | None = None
        self._move_count = 0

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
        )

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
    ) -> CapturedFrame:
        self.events.append(("capture_window", record.hwnd, mode.value, allow_foreground_fallback))
        if self.capture_override is not None:
            return self.capture_override(record, mode, allow_foreground_fallback)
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

    def send_mouse_wheel(self, delta_detents: int, *, horizontal: bool = False) -> None:
        self.events.append(("send_mouse_wheel", delta_detents, horizontal))

    def send_key(self, key: KeySpec, *, down: bool) -> None:
        self.events.append(("send_key", key.canonical_name, key.vk, down))

    def send_unicode_char(self, ch: str) -> None:
        self.events.append(("send_unicode_char", ch))

    def post_mouse_move(self, hwnd: int, client_x: int, client_y: int) -> None:
        self.events.append(("post_mouse_move", hwnd, client_x, client_y))

    def post_mouse_button(
        self,
        hwnd: int,
        client_x: int,
        client_y: int,
        button: MouseButton,
        *,
        down: bool,
        double_click: bool = False,
    ) -> None:
        self.events.append(("post_mouse_button", hwnd, client_x, client_y, button.value, down, double_click))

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
        ),
        # Non-allowlisted windows that MUST ALWAYS be rejected:
        RawWindowRecord(
            hwnd=0x00200100,
            pid=5100,
            process_name="notepad.exe",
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
            process_name="chrome.exe",
            title="Crusader Mod Loader - GitHub - Google Chrome",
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
            hwnd=0x00200300,
            pid=5300,
            process_name="explorer.exe",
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


class AllowlistTests(unittest.TestCase):
    def test_default_rules_allow_legitimate_and_reject_spoofed_or_shell_windows(self):
        allowlist = WindowAllowlist()
        windows = {w.hwnd: w for w in _sample_windows()}

        self.assertEqual(allowlist.authorize(windows[0x00100100]).matched_rule, "crusader_de")
        self.assertEqual(allowlist.authorize(windows[0x00100200]).matched_rule, "crusader_mod_loader")
        self.assertEqual(allowlist.authorize(windows[0x00100300]).matched_rule, "test_harness")

        # Spoofed Notepad title, normal Chrome tab with Mod Loader in title, and Progman shell MUST fail.
        for denied_hwnd in (0x00200100, 0x00200200, 0x00200300):
            with self.assertRaises(AllowlistDeniedError):
                allowlist.authorize(windows[denied_hwnd])

    def test_recycled_hwnd_with_mismatched_pid_is_rejected(self):
        allowlist = WindowAllowlist()
        game = _sample_windows()[0]
        with self.assertRaises(AllowlistDeniedError):
            allowlist.authorize(game, expected_pid=99999)

    def test_wildcard_or_shell_class_rules_are_forbidden(self):
        with self.assertRaises(ValidationError):
            WindowAllowlist(extra_rules=[AllowlistRule(name="bad", description="wild", title_prefixes=("*",))])
        with self.assertRaises(ValidationError):
            WindowAllowlist(extra_rules=[AllowlistRule(name="shell", description="shell", class_names=("Progman",))])
        with self.assertRaises(ValidationError):
            WindowAllowlist(extra_rules=[AllowlistRule(name="empty", description="empty")])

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
        # Logical (100, 50) at 1.5x DPI -> physical (150, 75)
        self.assertEqual(
            resolve_client_point(100, 50, client_width=300, client_height=200, dpi_scale=1.5, coordinate_space=CoordinateSpace.LOGICAL_PX),
            (150, 75),
        )
        # Normalized corners and midpoint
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

    def test_invalid_coordinates_and_crop_bounds_rejected(self):
        for bad_args in [
            (-1, 5, CoordinateSpace.CLIENT_PX),
            (300, 5, CoordinateSpace.CLIENT_PX),
            (1.1, 0.5, CoordinateSpace.NORMALIZED),
            (-0.01, 0.5, CoordinateSpace.NORMALIZED),
            (float("nan"), 10, CoordinateSpace.CLIENT_PX),
            (True, 10, CoordinateSpace.CLIENT_PX),
            (250, 10, CoordinateSpace.LOGICAL_PX),  # 250 * 1.5 = 375 >= 300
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
                {"x": 350, "y": 10, "width": 100, "height": 50},
                client_width=400,
                client_height=200,
                dpi_scale=1.0,
            )

    def test_virtual_desktop_mapping_handles_negative_monitor_origin(self):
        virt = Rect(-1920, 0, 1920, 1080)  # dual 1920x1080 monitors, left one negative X
        self.assertEqual(screen_to_virtual_desktop_abs(-1920, 0, virt), (0, 0))
        self.assertEqual(screen_to_virtual_desktop_abs(1919, 1079, virt), (65535, 65535))
        mid_x, mid_y = screen_to_virtual_desktop_abs(0, 540, virt)
        self.assertAlmostEqual(mid_x, 32776, delta=20)
        self.assertAlmostEqual(mid_y, 32798, delta=40)


class ShortcutParserTests(unittest.TestCase):
    def test_keys_aliases_and_chords(self):
        self.assertEqual(parse_key("F8").vk, 0x77)
        self.assertEqual(parse_key("Esc").canonical_name, "escape")
        self.assertTrue(parse_key("ArrowRight").is_extended)
        self.assertEqual(parse_key("1").vk, ord("1"))

        chord = parse_hotkey("Shift+Ctrl+s")
        # Modifiers normalized to ctrl -> shift -> primary key
        self.assertEqual([k.canonical_name for k in chord], ["ctrl", "shift", "s"])

        plus_chord = parse_hotkey("Ctrl++")
        self.assertEqual([k.canonical_name for k in plus_chord], ["ctrl", "equals"])

        list_chord = parse_hotkey(["Alt", "Enter"])
        self.assertEqual([k.canonical_name for k in list_chord], ["alt", "enter"])

    def test_blocked_os_escape_shortcuts_and_malformed_chords(self):
        for dangerous in ("Alt+Tab", "Alt+Shift+Tab", "Alt+Escape", "Ctrl+Escape", "Ctrl+Alt+Delete", "Ctrl+Shift+Escape", "Win+R", "LWin+L"):
            with self.assertRaises(BlockedShortcutError, msg=f"{dangerous} must be blocked"):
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
        self.assertEqual(meta["width"], 8)
        self.assertEqual(meta["height"], 6)
        self.assertEqual(meta["color_type"], 2)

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
        guard.acquire_action_slot("click")  # 3rd total action succeeds
        clock.advance(10.0)
        with self.assertRaises(RateLimitError):  # session cap of 3 reached
            guard.acquire_action_slot("click")

    def test_env_file_and_memory_kill_switches(self):
        with tempfile.TemporaryDirectory() as tmp:
            sentinel = Path(tmp) / "stop.kill"
            env = {}
            guard = SafetyGuard(SafetyConfig(kill_switch_file=sentinel), env=env)

            # In-memory kill-switch
            guard.engage_kill_switch("manual test")
            with self.assertRaises(SafetyTrippedError):
                guard.acquire_action_slot("click")
            guard.reset_in_memory_kill_switch()
            guard.acquire_action_slot("click")

            # Sentinel file kill-switch cannot be bypassed by in-memory reset
            sentinel.write_text("STOP", encoding="utf-8")
            guard.reset_in_memory_kill_switch()
            with self.assertRaises(SafetyTrippedError) as ctx:
                guard.acquire_action_slot("click")
            self.assertEqual(ctx.exception.details["triggers"][0]["source"], "file")
            sentinel.unlink()

            # Environment variable kill-switch
            env["CRUSADER_GUI_MCP_KILL_SWITCH"] = "1"
            with self.assertRaises(SafetyTrippedError) as ctx2:
                guard.acquire_action_slot("press_key")
            self.assertEqual(ctx2.exception.details["triggers"][0]["source"], "env")


class ServiceAndMcpServerTests(unittest.TestCase):
    def setUp(self):
        self.tempdir = tempfile.TemporaryDirectory()
        self.shot_dir = Path(self.tempdir.name) / "shots"
        self.clock = FakeClock(50.0)
        self.backend = FakeWindowBackend(_sample_windows(), foreground_hwnd=0x00100100)
        self.safety = SafetyGuard(
            SafetyConfig(max_actions_per_window=50, rate_window_seconds=10.0, kill_switch_file=None),
            clock=self.clock,
            env={},
        )
        self.fixed_time = datetime(2026, 12, 11, 22, 30, 0, tzinfo=timezone.utc)
        self.service = CrusaderGuiService(
            self.backend,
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

        info = self.service.get_window_info(window_id=self.game_wid)
        self.assertEqual(info["window"]["dpi_scale"], 1.5)
        self.assertEqual(info["window"]["client_size"], {"width": 944, "height": 532})
        self.assertTrue(info["window"]["monitor"]["is_primary"])

        # Hard reject non-allowlisted HWNDs on every surface.
        with self.assertRaises(AllowlistDeniedError):
            self.service.get_window_info(window_id=0x00200100)
        with self.assertRaises(AllowlistDeniedError):
            self.service.capture_screenshot(window_id=0x00200200)
        with self.assertRaises(AllowlistDeniedError):
            self.service.click(window_id=0x00200300, x=10, y=10)
        with self.assertRaises(WindowNotFoundError):
            self.service.get_window_info(window_id=0x00999999)

    def test_capture_screenshot_full_cropped_path_confinement_and_d3d_warning(self):
        full = self.service.capture_screenshot(window_id=self.game_wid, filename="castle_view.png")
        self.assertTrue(full["ok"])
        self.assertEqual((full["width"], full["height"]), (944, 532))
        self.assertEqual(full["dpi_scale"], 1.5)
        self.assertEqual(full["capture_method"], "print_window_client")
        self.assertFalse(full["foreground_required"])
        self.assertFalse(full["is_blank_frame"])
        self.assertEqual(full["timestamp_utc"], "2026-12-11T22:30:00+00:00")
        png_data = Path(full["path"]).read_bytes()
        self.assertEqual(inspect_png(png_data)["width"], 944)

        # Logical-pixel crop on 1.5x DPI window: (20, 10, 100x80) -> (30, 15, 150x120)
        cropped = self.service.capture_screenshot(
            window_id=self.game_wid,
            coordinate_space="logical_px",
            region={"x": 20, "y": 10, "width": 100, "height": 80},
            filename="crop_dpi",
        )
        self.assertEqual(cropped["crop_region"], {"x": 30, "y": 15, "width": 150, "height": 120})
        self.assertEqual((cropped["width"], cropped["height"]), (150, 120))
        self.assertTrue(cropped["path"].endswith("crop_dpi.png"))

        # Minimized window capture rejected cleanly
        with self.assertRaises(WindowStateError):
            self.service.capture_screenshot(window_id=self.minimized_wid)

        # Path traversal & outside path & non-png & reserved Windows filename rejected
        for bad_path in (r"..\escape.png", str(Path(self.tempdir.name) / "outside.png"), "bad.txt", "CON.png"):
            with self.assertRaises(PathPolicyError):
                self.service.capture_screenshot(window_id=self.game_wid, output_path=bad_path)

        # Simulated Direct3D blank frame warning propagation
        self.backend.capture_override = lambda rec, mode, fg: CapturedFrame(
            width=rec.client_rect.width,
            height=rec.client_rect.height,
            bgra=bytes(rec.client_rect.width * rec.client_rect.height * 4),
            method="print_window_client",
            foreground_required=True,
            focus_changed=False,
            warning="Blank D3D frame detected",
        )
        blank_res = self.service.capture_screenshot(window_id=self.game_wid, capture_mode="print_window")
        self.assertTrue(blank_res["is_blank_frame"])
        self.assertTrue(blank_res["foreground_required"])
        self.assertIn("Blank D3D", blank_res["warning"])

    def test_mouse_keyboard_focus_policies_and_safe_release_on_focus_loss(self):
        # Foreground click on game (client origin 108,130, DPI 1.5): logical (100, 40) -> client (150, 60) -> screen (258, 190)
        res = self.service.click(window_id=self.game_wid, x=100, y=40, coordinate_space="logical_px")
        self.assertEqual(res["client_point"], {"x": 150, "y": 60})
        self.assertEqual(res["screen_point"], {"x": 258, "y": 190})
        self.assertEqual(
            self.backend.events[-3:],
            [
                ("send_mouse_move", 258, 190),
                ("send_mouse_button", "left", True),
                ("send_mouse_button", "left", False),
            ],
        )

        # Obstructed point under verify_allowlisted is refused
        self.backend.obstructing_hwnd_by_point[(258, 190)] = 0x00200100
        with self.assertRaises(FocusPolicyError):
            self.service.click(window_id=self.game_wid, x=150, y=60)
        self.backend.obstructing_hwnd_by_point.clear()

        # Unfocused loader fails under verify_allowlisted, succeeds under background_message_only
        with self.assertRaises(FocusPolicyError):
            self.service.click(window_id=self.loader_wid, x=50, y=50, focus_policy="verify_allowlisted")

        bg = self.service.right_click(
            window_id=self.loader_wid, x=50, y=60, focus_policy="background_message_only"
        )
        self.assertEqual(bg["delivery_method"], "background_post_message")
        self.assertFalse(bg["focus_changed"])
        self.assertEqual(self.backend.foreground_hwnd, 0x00100100)  # focus untouched!

        # activate_allowlisted brings loader forward and executes double_click + scroll
        dc = self.service.double_click(
            window_id=self.loader_wid, x=10, y=10, focus_policy="activate_allowlisted"
        )
        self.assertTrue(dc["focus_changed"])
        self.assertEqual(self.backend.foreground_hwnd, 0x00100200)

        sc = self.service.scroll(window_id=self.loader_wid, delta=-3)
        self.assertEqual(sc["client_point"], {"x": 660, "y": 424})

        # Hotkey presses modifiers in order and releases in reverse order
        self.backend.events.clear()
        hk = self.service.hotkey(window_id=self.loader_wid, keys="Ctrl+Shift+F8")
        self.assertEqual(hk["keys"], ["ctrl", "shift", "f8"])
        key_seq = [(ev[1], ev[3]) for ev in self.backend.events if ev[0] == "send_key"]
        self.assertEqual(
            key_seq,
            [
                ("ctrl", True),
                ("shift", True),
                ("f8", True),
                ("f8", False),
                ("shift", False),
                ("ctrl", False),
            ],
        )

        # Background hotkey includes modifier caveat
        bg_hk = self.service.hotkey(
            window_id=self.game_wid, keys="Ctrl+S", focus_policy="background_message_only"
        )
        self.assertIn("caveat", bg_hk)

        # type_text with newline + press_enter
        self.backend.events.clear()
        typed = self.service.type_text(window_id=self.loader_wid, text="Hi\n!", press_enter=True)
        self.assertEqual(typed["characters_typed"], 4)
        self.assertIn(("send_unicode_char", "H"), self.backend.events)
        self.assertIn(("send_key", "enter", 0x0D, True), self.backend.events)

        # Mid-drag focus loss MUST still release the held mouse button safely!
        self.backend.events.clear()
        self.backend._move_count = 0
        self.backend.drop_focus_after_moves = 2
        with self.assertRaises(FocusPolicyError):
            self.service.drag(
                window_id=self.loader_wid, start_x=10, start_y=10, end_x=100, end_y=100, steps=5
            )
        self.assertEqual(self.backend.events[-1], ("send_mouse_button", "left", False))

    def test_mcp_protocol_tools_list_and_stdio_framings(self):
        init = self.server.handle_message({
            "jsonrpc": "2.0",
            "id": 1,
            "method": "initialize",
            "params": {"protocolVersion": "2025-03-26"},
        })
        self.assertEqual(init["result"]["protocolVersion"], "2025-03-26")
        self.assertIsNone(self.server.handle_message({"jsonrpc": "2.0", "method": "notifications/initialized"}))

        listed = self.server.handle_message({"jsonrpc": "2.0", "id": 2, "method": "tools/list"})
        names = {t["name"] for t in listed["result"]["tools"]}
        expected = {
            "list_game_windows",
            "get_window_info",
            "capture_screenshot",
            "click",
            "double_click",
            "right_click",
            "drag",
            "scroll",
            "move_mouse",
            "press_key",
            "hotkey",
            "type_text",
            "get_safety_status",
        }
        self.assertEqual(names, expected)
        self.assertEqual(len(TOOL_DEFINITIONS), len(expected))

        # Verify tool call returns structured error on allowlist denial
        denied = self.server.handle_message({
            "jsonrpc": "2.0",
            "id": 3,
            "method": "tools/call",
            "params": {"name": "get_window_info", "arguments": {"window_id": 0x00200100}},
        })
        self.assertTrue(denied["result"]["isError"])
        err_body = json.loads(denied["result"]["content"][0]["text"])
        self.assertEqual(err_body["error"]["code"], "ALLOWLIST_DENIED")

        # Unknown argument rejected cleanly
        bad_arg = self.server.handle_message({
            "jsonrpc": "2.0",
            "id": 4,
            "method": "tools/call",
            "params": {"name": "list_game_windows", "arguments": {"unexpected": 1}},
        })
        self.assertTrue(bad_arg["result"]["isError"])
        self.assertEqual(json.loads(bad_arg["result"]["content"][0]["text"])["error"]["code"], "INVALID_ARGUMENT")

        # Stdio JSONL roundtrip
        req_jsonl = (
            json.dumps({"jsonrpc": "2.0", "id": 10, "method": "ping"}) + "\n"
            + json.dumps({"jsonrpc": "2.0", "id": 11, "method": "tools/call", "params": {"name": "get_safety_status", "arguments": {}}}) + "\n"
        ).encode("utf-8")
        out_jsonl = io.BytesIO()
        run_stdio_server(self.server, stdin=io.BytesIO(req_jsonl), stdout=out_jsonl)
        lines = [json.loads(line) for line in out_jsonl.getvalue().decode("utf-8").splitlines()]
        self.assertEqual([m["id"] for m in lines], [10, 11])
        self.assertFalse(lines[1]["result"]["isError"])

        # Stdio Content-Length framed roundtrip
        body = json.dumps({"jsonrpc": "2.0", "id": 20, "method": "ping"}).encode("utf-8")
        framed_in = f"Content-Length: {len(body)}\r\n\r\n".encode("ascii") + body
        framed_out = io.BytesIO()
        run_stdio_server(self.server, stdin=io.BytesIO(framed_in), stdout=framed_out)
        raw_out = framed_out.getvalue()
        self.assertTrue(raw_out.startswith(b"Content-Length: "))
        _, json_part = raw_out.split(b"\r\n\r\n", 1)
        self.assertEqual(json.loads(json_part.decode("utf-8"))["id"], 20)

    def test_win32_ctypes_structure_sizes(self):
        expected_input = 40 if struct.calcsize("P") == 8 else 28
        self.assertEqual(ctypes.sizeof(INPUT), expected_input)
        self.assertEqual(ctypes.sizeof(BITMAPINFOHEADER), 40)
        if os.name == "nt":
            self.assertEqual(ctypes.sizeof(MONITORINFOEXW), 104)


if __name__ == "__main__":
    unittest.main()
