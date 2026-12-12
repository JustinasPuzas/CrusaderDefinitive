"""Headless JSON-RPC stdio client harness and live native Win32 smoke verifier."""
from __future__ import annotations

import argparse
import ctypes
from ctypes import wintypes
import json
import os
from pathlib import Path
import secrets
import subprocess
import sys
import tempfile
import threading
import time
from typing import Any, Callable

if __package__ in (None, ""):
    sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
    from Tools.CrusaderGuiMcp.allowlist import HARNESS_PROP_NAME, HARNESS_PROP_VALUE
    from Tools.CrusaderGuiMcp.png_codec import decode_png_rgb, inspect_png, is_blank_black_rgb
else:
    from .allowlist import HARNESS_PROP_NAME, HARNESS_PROP_VALUE
    from .png_codec import decode_png_rgb, inspect_png, is_blank_black_rgb

NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
SERVER_SCRIPT = Path(__file__).resolve().with_name("server.py")


class McpStdioClient:
    """Minimal JSON-RPC 2.0 client driving server.py over stdio with CREATE_NO_WINDOW."""

    def __init__(
        self,
        *,
        server_args: list[str] | None = None,
        framing: str = "jsonl",
        env: dict[str, str] | None = None,
    ) -> None:
        self._framing = framing
        self._next_id = 1
        cmd = [sys.executable, "-B", str(SERVER_SCRIPT), *(server_args or [])]
        merged_env = dict(os.environ)
        if env:
            merged_env.update(env)
        self._proc = subprocess.Popen(
            cmd,
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            creationflags=NO_WINDOW,
            env=merged_env,
        )

    def __enter__(self) -> "McpStdioClient":
        return self

    def __exit__(self, *_exc: object) -> None:
        self.close()

    def close(self) -> None:
        if self._proc.poll() is None:
            if self._proc.stdin:
                try:
                    self._proc.stdin.close()
                except OSError:
                    pass
            try:
                self._proc.wait(timeout=5)
            except subprocess.TimeoutExpired:
                self._proc.kill()
                self._proc.wait(timeout=5)

    def _send(self, payload: dict[str, Any]) -> None:
        assert self._proc.stdin is not None
        body = json.dumps(payload, separators=(",", ":"), ensure_ascii=True).encode("utf-8")
        if self._framing == "content-length":
            raw = f"Content-Length: {len(body)}\r\n\r\n".encode("ascii") + body
        else:
            raw = body + b"\n"
        self._proc.stdin.write(raw)
        self._proc.stdin.flush()

    def _recv(self) -> dict[str, Any]:
        assert self._proc.stdout is not None
        if self._framing == "content-length":
            headers: dict[str, str] = {}
            while True:
                line = self._proc.stdout.readline()
                if not line:
                    stderr = self._proc.stderr.read().decode("utf-8", errors="replace") if self._proc.stderr else ""
                    raise RuntimeError(f"MCP server closed stdout unexpectedly. stderr={stderr}")
                if not line.strip():
                    break
                k, v = line.decode("ascii").split(":", 1)
                headers[k.strip().lower()] = v.strip()
            body = self._proc.stdout.read(int(headers["content-length"]))
            return json.loads(body.decode("utf-8"))
        line = self._proc.stdout.readline()
        if not line:
            stderr = self._proc.stderr.read().decode("utf-8", errors="replace") if self._proc.stderr else ""
            raise RuntimeError(f"MCP server closed stdout unexpectedly. stderr={stderr}")
        return json.loads(line.decode("utf-8"))

    def request(self, method: str, params: dict[str, Any] | None = None) -> dict[str, Any]:
        req_id = self._next_id
        self._next_id += 1
        msg: dict[str, Any] = {"jsonrpc": "2.0", "id": req_id, "method": method}
        if params is not None:
            msg["params"] = params
        self._send(msg)
        return self._recv()

    def notify(self, method: str, params: dict[str, Any] | None = None) -> None:
        msg: dict[str, Any] = {"jsonrpc": "2.0", "method": method}
        if params is not None:
            msg["params"] = params
        self._send(msg)

    def initialize(self) -> dict[str, Any]:
        resp = self.request(
            "initialize",
            {
                "protocolVersion": "2025-03-26",
                "capabilities": {},
                "clientInfo": {"name": "crusader-gui-mcp-harness", "version": "1.3.0"},
            },
        )
        self.notify("notifications/initialized")
        return resp

    def call_tool(self, name: str, arguments: dict[str, Any] | None = None) -> tuple[bool, dict[str, Any]]:
        resp = self.request("tools/call", {"name": name, "arguments": arguments or {}})
        if "error" in resp:
            raise RuntimeError(f"JSON-RPC error calling {name}: {resp['error']}")
        result = resp["result"]
        is_error = bool(result.get("isError", False))
        payload = json.loads(result["content"][0]["text"])
        return is_error, payload


def _rgb(r: int, g: int, b: int) -> int:
    return (r & 0xFF) | ((g & 0xFF) << 8) | ((b & 0xFF) << 16)


def _signed16(val: int) -> int:
    val &= 0xFFFF
    return val - 0x10000 if val >= 0x8000 else val


def _wait_until(
    predicate: Callable[[], bool],
    *,
    timeout: float = 3.0,
    interval: float = 0.01,
    description: str = "condition",
) -> None:
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if predicate():
            return
        time.sleep(interval)
    if not predicate():
        raise AssertionError(f"Timed out after {timeout:.2f}s waiting for {description}")


# Native Win32 constants for live smoke fixture
_WS_OVERLAPPEDWINDOW = 0x00CF0000
_WS_VISIBLE = 0x10000000
_WS_CHILD = 0x40000000
_WS_BORDER = 0x00800000
_WS_EX_TOPMOST = 0x00000008
_WS_EX_NOACTIVATE = 0x08000000
_ES_AUTOHSCROLL = 0x0080
_SW_SHOWNOACTIVATE = 4
_SW_HIDE = 0
_WM_NULL = 0x0000
_WM_DESTROY = 0x0002
_WM_PAINT = 0x000F
_WM_COMMAND = 0x0111
_WM_PRINT = 0x0317
_WM_PRINTCLIENT = 0x0318
_EM_GETSEL = 0x00B0
_EN_CHANGE = 0x0300
_WM_MOUSEMOVE = 0x0200
_WM_LBUTTONDOWN = 0x0201
_WM_LBUTTONUP = 0x0202
_WM_MOUSEWHEEL = 0x020A
_WM_APP_SHOW_OVERLAY = 0x8001
_WM_APP_HIDE_OVERLAY = 0x8002
_WM_APP_FOCUS_EDIT1 = 0x8003
_WM_APP_FOCUS_EDIT2 = 0x8004
_WM_APP_CLEAR_FOCUS = 0x8005
_WM_APP_FREEZE = 0x8006
_WM_APP_QUIT = 0x8007
_WM_APP_VALIDATE = 0x8008
_ISMEX_SEND = 0x0001
_MK_LBUTTON = 0x0001
_DT_CENTER = 0x0001
_DT_VCENTER = 0x0004
_DT_SINGLELINE = 0x0020
_TRANSPARENT = 1
_FW_BOLD = 700
_LRESULT = ctypes.c_ssize_t
_WNDPROC = ctypes.WINFUNCTYPE(_LRESULT, wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM)


class _WNDCLASSEXW(ctypes.Structure):
    _fields_ = [
        ("cbSize", wintypes.UINT),
        ("style", wintypes.UINT),
        ("lpfnWndProc", _WNDPROC),
        ("cbClsExtra", ctypes.c_int),
        ("cbWndExtra", ctypes.c_int),
        ("hInstance", wintypes.HINSTANCE),
        ("hIcon", wintypes.HICON),
        ("hCursor", wintypes.HANDLE),
        ("hbrBackground", wintypes.HBRUSH),
        ("lpszMenuName", wintypes.LPCWSTR),
        ("lpszClassName", wintypes.LPCWSTR),
        ("hIconSm", wintypes.HICON),
    ]


class _PAINTSTRUCT(ctypes.Structure):
    _fields_ = [
        ("hdc", wintypes.HDC),
        ("fErase", wintypes.BOOL),
        ("rcPaint", wintypes.RECT),
        ("fRestore", wintypes.BOOL),
        ("fIncUpdate", wintypes.BOOL),
        ("rgbReserved", ctypes.c_byte * 32),
    ]


class _LiveSmokeWindowFixture:
    """Real Win32 Unicode multi-child window fixture with two unmodified EDIT controls and NO keyboard forwarding."""

    def __init__(self) -> None:
        self._u = ctypes.WinDLL("user32", use_last_error=True)
        self._g = ctypes.WinDLL("gdi32", use_last_error=True)
        self._k = ctypes.WinDLL("kernel32", use_last_error=True)
        self._configure_win32()
        self._ready = threading.Event()
        self._denied_ready = threading.Event()
        self._ack = threading.Event()
        self._freeze_started = threading.Event()
        self._unfreeze = threading.Event()
        self._stall_print_armed = False
        self._print_stall_entered = threading.Event()
        self._unblock_print_stall = threading.Event()
        self._thread: threading.Thread | None = None
        self._denied_thread: threading.Thread | None = None
        self.state: dict[str, Any] = {
            "allowlisted_hwnd": 0,
            "child1_hwnd": 0,
            "child2_hwnd": 0,
            "edit1_hwnd": 0,
            "edit2_hwnd": 0,
            "denied_hwnd": 0,
            "overlay_hwnd": 0,
            "child1_downs": [],
            "child1_moves": [],
            "child1_ups": [],
            "child1_wheels": [],
            "child2_events": [],
            "wm_null_after_arm": 0,
            "synchronous_print_stall_msg": None,
            "error": None,
            "denied_error": None,
        }

    def _configure_win32(self) -> None:
        u, g, k = self._u, self._g, self._k
        k.GetModuleHandleW.argtypes = [wintypes.LPCWSTR]
        k.GetModuleHandleW.restype = wintypes.HMODULE
        u.RegisterClassExW.argtypes = [ctypes.POINTER(_WNDCLASSEXW)]
        u.RegisterClassExW.restype = wintypes.ATOM
        u.UnregisterClassW.argtypes = [wintypes.LPCWSTR, wintypes.HINSTANCE]
        u.UnregisterClassW.restype = wintypes.BOOL
        u.AdjustWindowRectEx.argtypes = [
            ctypes.POINTER(wintypes.RECT), wintypes.DWORD, wintypes.BOOL, wintypes.DWORD
        ]
        u.AdjustWindowRectEx.restype = wintypes.BOOL
        u.CreateWindowExW.argtypes = [
            wintypes.DWORD, wintypes.LPCWSTR, wintypes.LPCWSTR, wintypes.DWORD,
            ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_int,
            wintypes.HWND, wintypes.HMENU, wintypes.HINSTANCE, wintypes.LPVOID,
        ]
        u.CreateWindowExW.restype = wintypes.HWND
        u.DefWindowProcW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
        u.DefWindowProcW.restype = _LRESULT
        u.SetPropW.argtypes = [wintypes.HWND, wintypes.LPCWSTR, wintypes.HANDLE]
        u.SetPropW.restype = wintypes.BOOL
        u.ShowWindow.argtypes = [wintypes.HWND, ctypes.c_int]
        u.ShowWindow.restype = wintypes.BOOL
        u.UpdateWindow.argtypes = [wintypes.HWND]
        u.UpdateWindow.restype = wintypes.BOOL
        u.ValidateRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
        u.ValidateRect.restype = wintypes.BOOL
        u.InSendMessageEx.argtypes = [ctypes.c_void_p]
        u.InSendMessageEx.restype = wintypes.DWORD
        u.InvalidateRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT), wintypes.BOOL]
        u.InvalidateRect.restype = wintypes.BOOL
        u.SetActiveWindow.argtypes = [wintypes.HWND]
        u.SetActiveWindow.restype = wintypes.HWND
        u.SetFocus.argtypes = [wintypes.HWND]
        u.SetFocus.restype = wintypes.HWND
        u.DestroyWindow.argtypes = [wintypes.HWND]
        u.DestroyWindow.restype = wintypes.BOOL
        u.GetMessageW.argtypes = [ctypes.POINTER(wintypes.MSG), wintypes.HWND, wintypes.UINT, wintypes.UINT]
        u.GetMessageW.restype = wintypes.BOOL
        u.TranslateMessage.argtypes = [ctypes.POINTER(wintypes.MSG)]
        u.TranslateMessage.restype = wintypes.BOOL
        u.DispatchMessageW.argtypes = [ctypes.POINTER(wintypes.MSG)]
        u.DispatchMessageW.restype = _LRESULT
        u.PostQuitMessage.argtypes = [ctypes.c_int]
        u.PostQuitMessage.restype = None
        u.PostMessageW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
        u.PostMessageW.restype = wintypes.BOOL
        u.SendMessageW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
        u.SendMessageW.restype = _LRESULT
        u.BeginPaint.argtypes = [wintypes.HWND, ctypes.POINTER(_PAINTSTRUCT)]
        u.BeginPaint.restype = wintypes.HDC
        u.EndPaint.argtypes = [wintypes.HWND, ctypes.POINTER(_PAINTSTRUCT)]
        u.EndPaint.restype = wintypes.BOOL
        u.FillRect.argtypes = [wintypes.HDC, ctypes.POINTER(wintypes.RECT), wintypes.HBRUSH]
        u.FillRect.restype = ctypes.c_int
        u.DrawTextW.argtypes = [wintypes.HDC, wintypes.LPCWSTR, ctypes.c_int, ctypes.POINTER(wintypes.RECT), wintypes.UINT]
        u.DrawTextW.restype = ctypes.c_int
        u.GetClientRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
        u.GetClientRect.restype = wintypes.BOOL
        u.MapWindowPoints.argtypes = [
            wintypes.HWND,
            wintypes.HWND,
            ctypes.POINTER(wintypes.POINT),
            wintypes.UINT,
        ]
        u.MapWindowPoints.restype = ctypes.c_int
        u.GetWindowTextLengthW.argtypes = [wintypes.HWND]
        u.GetWindowTextLengthW.restype = ctypes.c_int
        u.GetWindowTextW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
        u.GetWindowTextW.restype = ctypes.c_int
        g.CreateSolidBrush.argtypes = [wintypes.COLORREF]
        g.CreateSolidBrush.restype = wintypes.HBRUSH
        g.CreateFontW.argtypes = [
            ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_int,
            wintypes.DWORD, wintypes.DWORD, wintypes.DWORD, wintypes.DWORD,
            wintypes.DWORD, wintypes.DWORD, wintypes.DWORD, wintypes.DWORD, wintypes.LPCWSTR,
        ]
        g.CreateFontW.restype = wintypes.HFONT
        g.SelectObject.argtypes = [wintypes.HDC, wintypes.HGDIOBJ]
        g.SelectObject.restype = wintypes.HGDIOBJ
        g.SetBkMode.argtypes = [wintypes.HDC, ctypes.c_int]
        g.SetBkMode.restype = ctypes.c_int
        g.SetTextColor.argtypes = [wintypes.HDC, wintypes.COLORREF]
        g.SetTextColor.restype = wintypes.COLORREF
        g.DeleteObject.argtypes = [wintypes.HGDIOBJ]
        g.DeleteObject.restype = wintypes.BOOL

    def _read_control_text(self, hwnd: int) -> str:
        if not hwnd:
            return ""
        n = self._u.GetWindowTextLengthW(hwnd)
        if n <= 0:
            return ""
        buf = ctypes.create_unicode_buffer(n + 1)
        self._u.GetWindowTextW(hwnd, buf, n + 1)
        return buf.value

    def read_edit1_text(self) -> str:
        return self._read_control_text(self.state["edit1_hwnd"])

    def read_edit2_text(self) -> str:
        return self._read_control_text(self.state["edit2_hwnd"])

    def read_edit1_selection(self) -> tuple[int, int]:
        hwnd = self.state["edit1_hwnd"]
        if not hwnd:
            return 0, 0
        start = wintypes.DWORD(0)
        end = wintypes.DWORD(0)
        self._u.SendMessageW(
            hwnd,
            _EM_GETSEL,
            ctypes.cast(ctypes.byref(start), ctypes.c_void_p).value or 0,
            ctypes.cast(ctypes.byref(end), ctypes.c_void_p).value or 0,
        )
        return int(start.value), int(end.value)

    def arm_print_window_stall(self) -> None:
        self._send_ui_cmd(_WM_APP_VALIDATE)
        self.state["wm_null_after_arm"] = 0
        self.state["synchronous_print_stall_msg"] = None
        self._print_stall_entered.clear()
        self._unblock_print_stall.clear()
        self._stall_print_armed = True

    def release_print_window_stall(self) -> None:
        self._stall_print_armed = False
        self._unblock_print_stall.set()

    @property
    def print_stall_entered(self) -> bool:
        return self._print_stall_entered.is_set()

    def _send_ui_cmd(self, msg: int) -> None:
        self._ack.clear()
        self._u.PostMessageW(self.state["allowlisted_hwnd"], msg, 0, 0)
        if not self._ack.wait(timeout=3.0):
            raise RuntimeError(f"Timed out waiting for UI thread acknowledgement for msg 0x{msg:04X}")

    def focus_edit1(self) -> None:
        self._send_ui_cmd(_WM_APP_FOCUS_EDIT1)

    def focus_edit2(self) -> None:
        self._send_ui_cmd(_WM_APP_FOCUS_EDIT2)

    def clear_focus(self) -> None:
        self._send_ui_cmd(_WM_APP_CLEAR_FOCUS)

    def show_overlay(self) -> None:
        self._send_ui_cmd(_WM_APP_SHOW_OVERLAY)

    def hide_overlay(self) -> None:
        self._send_ui_cmd(_WM_APP_HIDE_OVERLAY)

    def freeze_ui_thread(self) -> None:
        self._freeze_started.clear()
        self._unfreeze.clear()
        self._u.PostMessageW(self.state["allowlisted_hwnd"], _WM_APP_FREEZE, 0, 0)
        if not self._freeze_started.wait(timeout=3.0):
            raise RuntimeError("Timed out entering synthetic UI freeze")

    def unfreeze_ui_thread(self) -> None:
        self._unfreeze.set()

    def __enter__(self) -> "_LiveSmokeWindowFixture":
        self._thread = threading.Thread(target=self._run_message_loop, daemon=True)
        self._denied_thread = threading.Thread(target=self._run_denied_message_loop, daemon=True)
        self._thread.start()
        self._denied_thread.start()
        if not self._ready.wait(timeout=10.0) or not self._denied_ready.wait(timeout=10.0):
            raise RuntimeError("Timed out starting native Win32 smoke windows")
        if self.state["error"]:
            raise RuntimeError(f"Native Win32 smoke setup failed: {self.state['error']}")
        if self.state["denied_error"]:
            raise RuntimeError(f"Native Win32 spoof window setup failed: {self.state['denied_error']}")
        return self

    def __exit__(self, *_exc: object) -> None:
        self._stall_print_armed = False
        self._unblock_print_stall.set()
        self._unfreeze.set()
        if self.state["allowlisted_hwnd"]:
            self._u.PostMessageW(self.state["allowlisted_hwnd"], _WM_APP_QUIT, 0, 0)
        if self.state["denied_hwnd"]:
            self._u.PostMessageW(self.state["denied_hwnd"], _WM_APP_QUIT, 0, 0)
        if self._thread is not None:
            self._thread.join(timeout=5.0)
        if self._denied_thread is not None:
            self._denied_thread.join(timeout=5.0)

    def _paint_rect(self, hdc, left: int, top: int, right: int, bottom: int, color: int) -> None:
        brush = self._g.CreateSolidBrush(color)
        try:
            rc = wintypes.RECT(left, top, right, bottom)
            self._u.FillRect(hdc, ctypes.byref(rc), brush)
        finally:
            self._g.DeleteObject(brush)

    def _draw_label(
        self, hdc, text: str, left: int, top: int, right: int, bottom: int, color: int, height: int = 18, bold: bool = False
    ) -> None:
        font = self._g.CreateFontW(
            -height, 0, 0, 0, _FW_BOLD if bold else 400, 0, 0, 0, 0, 0, 0, 0, 0, "Segoe UI"
        )
        old = self._g.SelectObject(hdc, font)
        try:
            self._g.SetBkMode(hdc, _TRANSPARENT)
            self._g.SetTextColor(hdc, color)
            rc = wintypes.RECT(left, top, right, bottom)
            self._u.DrawTextW(hdc, text, -1, ctypes.byref(rc), _DT_CENTER | _DT_VCENTER | _DT_SINGLELINE)
        finally:
            self._g.SelectObject(hdc, old)
            self._g.DeleteObject(font)

    def _run_message_loop(self) -> None:
        u, k = self._u, self._k
        hinst = k.GetModuleHandleW(None)
        suffix = f"{os.getpid()}_{secrets.token_hex(4)}"
        main_cls = "CrusaderGuiMcpTestWindow"
        child_cls = f"CrusaderGuiMcpTestChild_{suffix}"
        overlay_cls = f"CrusaderGuiMcpOverlayWindow_{suffix}"

        def _main_proc(hwnd, msg, wparam, lparam):
            if msg == _WM_NULL:
                if self._stall_print_armed:
                    self.state["wm_null_after_arm"] += 1
                return 0
            if msg in (_WM_PRINT, _WM_PRINTCLIENT) or (
                msg == _WM_PAINT and (int(u.InSendMessageEx(None)) & _ISMEX_SEND) != 0
            ):
                if self._stall_print_armed and self.state["wm_null_after_arm"] >= 1:
                    self._stall_print_armed = False
                    self.state["synchronous_print_stall_msg"] = f"0x{msg:04X}"
                    self._print_stall_entered.set()
                    self._unblock_print_stall.wait(timeout=5.0)
            if msg == _WM_PAINT:
                ps = _PAINTSTRUCT()
                hdc = u.BeginPaint(hwnd, ctypes.byref(ps))
                try:
                    self._paint_rect(hdc, 0, 0, 240, 160, _rgb(192, 57, 43))
                    self._paint_rect(hdc, 240, 0, 480, 160, _rgb(39, 174, 96))
                    self._paint_rect(hdc, 0, 160, 240, 320, _rgb(41, 128, 185))
                    self._paint_rect(hdc, 240, 160, 480, 320, _rgb(243, 156, 18))
                    self._paint_rect(hdc, 16, 14, 464, 56, _rgb(15, 23, 42))
                    status = (
                        f"CrusaderGuiMcp Smoke | Clicks={len(self.state['child1_downs'])} "
                        f"Edit1={self.read_edit1_text()}"
                    )
                    self._draw_label(hdc, status, 16, 14, 464, 56, _rgb(248, 250, 252), height=15, bold=True)
                finally:
                    u.EndPaint(hwnd, ctypes.byref(ps))
                return 0
            if msg == _WM_COMMAND:
                notify = int((wparam >> 16) & 0xFFFF)
                if notify == _EN_CHANGE:
                    u.InvalidateRect(hwnd, None, True)
                    return 0
            if msg == _WM_APP_VALIDATE:
                u.UpdateWindow(hwnd)
                u.ValidateRect(hwnd, None)
                self._ack.set()
                return 0
            if msg == _WM_APP_FOCUS_EDIT1:
                u.SetActiveWindow(hwnd)
                u.SetFocus(self.state["edit1_hwnd"])
                self._ack.set()
                return 0
            if msg == _WM_APP_FOCUS_EDIT2:
                u.SetActiveWindow(hwnd)
                u.SetFocus(self.state["edit2_hwnd"])
                self._ack.set()
                return 0
            if msg == _WM_APP_CLEAR_FOCUS:
                u.SetFocus(None)
                self._ack.set()
                return 0
            if msg == _WM_APP_FREEZE:
                self._freeze_started.set()
                self._unfreeze.wait(timeout=5.0)
                return 0
            if msg == _WM_APP_SHOW_OVERLAY:
                if self.state["overlay_hwnd"]:
                    u.ShowWindow(self.state["overlay_hwnd"], _SW_SHOWNOACTIVATE)
                    u.UpdateWindow(self.state["overlay_hwnd"])
                self._ack.set()
                return 0
            if msg == _WM_APP_HIDE_OVERLAY:
                if self.state["overlay_hwnd"]:
                    u.ShowWindow(self.state["overlay_hwnd"], _SW_HIDE)
                self._ack.set()
                return 0
            if msg == _WM_APP_QUIT:
                if self.state["overlay_hwnd"]:
                    u.DestroyWindow(self.state["overlay_hwnd"])
                u.DestroyWindow(hwnd)
                return 0
            if msg == _WM_DESTROY:
                u.PostQuitMessage(0)
                return 0
            return u.DefWindowProcW(hwnd, msg, wparam, lparam)

        def _child_proc(hwnd, msg, wparam, lparam):
            is_c1 = int(hwnd) == self.state["child1_hwnd"]
            if msg == _WM_PAINT:
                ps = _PAINTSTRUCT()
                hdc = u.BeginPaint(hwnd, ctypes.byref(ps))
                try:
                    rc = wintypes.RECT()
                    u.GetClientRect(hwnd, ctypes.byref(rc))
                    bg = _rgb(15, 23, 42) if is_c1 else _rgb(30, 41, 59)
                    self._paint_rect(hdc, rc.left, rc.top, rc.right, rc.bottom, bg)
                    label = (
                        f"Child 1 (D={len(self.state['child1_downs'])}, U={len(self.state['child1_ups'])}, W={len(self.state['child1_wheels'])})"
                        if is_c1
                        else f"Child 2 (Leaks={len(self.state['child2_events'])})"
                    )
                    self._draw_label(hdc, label, rc.left, rc.top, rc.right, rc.bottom, _rgb(56, 189, 248), height=13, bold=True)
                finally:
                    u.EndPaint(hwnd, ctypes.byref(ps))
                return 0
            if msg in (_WM_LBUTTONDOWN, _WM_MOUSEMOVE, _WM_LBUTTONUP, _WM_MOUSEWHEEL):
                x = _signed16(lparam)
                y = _signed16(lparam >> 16)
                if is_c1:
                    if msg == _WM_LBUTTONDOWN:
                        self.state["child1_downs"].append((x, y, int(wparam)))
                    elif msg == _WM_MOUSEMOVE:
                        self.state["child1_moves"].append((x, y, int(wparam)))
                    elif msg == _WM_LBUTTONUP:
                        self.state["child1_ups"].append((x, y, int(wparam)))
                    elif msg == _WM_MOUSEWHEEL:
                        self.state["child1_wheels"].append(_signed16(wparam >> 16))
                    u.InvalidateRect(hwnd, None, True)
                    u.InvalidateRect(self.state["allowlisted_hwnd"], None, True)
                else:
                    self.state["child2_events"].append((msg, x, y, int(wparam)))
                    u.InvalidateRect(hwnd, None, True)
                return 0
            return u.DefWindowProcW(hwnd, msg, wparam, lparam)

        def _simple_proc(hwnd, msg, wparam, lparam):
            if msg == _WM_PAINT:
                ps = _PAINTSTRUCT()
                hdc = u.BeginPaint(hwnd, ctypes.byref(ps))
                try:
                    rc = wintypes.RECT()
                    u.GetClientRect(hwnd, ctypes.byref(rc))
                    is_overlay = int(hwnd) == self.state["overlay_hwnd"]
                    color = _rgb(236, 72, 153) if is_overlay else _rgb(71, 85, 105)
                    self._paint_rect(hdc, rc.left, rc.top, rc.right, rc.bottom, color)
                    self._draw_label(
                        hdc,
                        "TOPMOST OVERLAY" if is_overlay else "NON-ALLOWLISTED SPOOF",
                        rc.left, rc.top, rc.right, rc.bottom, _rgb(255, 255, 255), height=14, bold=True,
                    )
                finally:
                    u.EndPaint(hwnd, ctypes.byref(ps))
                return 0
            return u.DefWindowProcW(hwnd, msg, wparam, lparam)

        main_cb = _WNDPROC(_main_proc)
        child_cb = _WNDPROC(_child_proc)
        simple_cb = _WNDPROC(_simple_proc)

        try:
            for cls_name, cb in (
                (main_cls, main_cb),
                (child_cls, child_cb),
                (overlay_cls, simple_cb),
            ):
                wc = _WNDCLASSEXW()
                wc.cbSize = ctypes.sizeof(_WNDCLASSEXW)
                wc.lpfnWndProc = cb
                wc.hInstance = hinst
                wc.lpszClassName = cls_name
                u.RegisterClassExW(ctypes.byref(wc))

            adj = wintypes.RECT(0, 0, 480, 320)
            u.AdjustWindowRectEx(ctypes.byref(adj), _WS_OVERLAPPEDWINDOW, False, 0)
            win_w = adj.right - adj.left
            win_h = adj.bottom - adj.top

            main_hwnd = int(
                u.CreateWindowExW(
                    0, main_cls, "[CrusaderGuiMcpTest] Live Smoke Harness",
                    _WS_OVERLAPPEDWINDOW, 120, 120, win_w, win_h,
                    None, None, hinst, None,
                )
            )
            if not main_hwnd:
                raise OSError(f"CreateWindowExW main failed (WinError {ctypes.get_last_error()})")
            u.SetPropW(main_hwnd, HARNESS_PROP_NAME, ctypes.c_void_p(HARNESS_PROP_VALUE))

            child1 = int(
                u.CreateWindowExW(
                    0, child_cls, "Child1", _WS_CHILD | _WS_VISIBLE | _WS_BORDER,
                    20, 74, 200, 160, main_hwnd, None, hinst, None,
                )
            )
            child2 = int(
                u.CreateWindowExW(
                    0, child_cls, "Child2", _WS_CHILD | _WS_VISIBLE | _WS_BORDER,
                    260, 74, 200, 160, main_hwnd, None, hinst, None,
                )
            )
            edit1_hwnd = int(
                u.CreateWindowExW(
                    0, "EDIT", "", _WS_CHILD | _WS_VISIBLE | _WS_BORDER | _ES_AUTOHSCROLL,
                    20, 256, 210, 38, main_hwnd, None, hinst, None,
                )
            )
            edit2_hwnd = int(
                u.CreateWindowExW(
                    0, "EDIT", "", _WS_CHILD | _WS_VISIBLE | _WS_BORDER | _ES_AUTOHSCROLL,
                    250, 256, 210, 38, main_hwnd, None, hinst, None,
                )
            )
            overlay_hwnd = int(
                u.CreateWindowExW(
                    _WS_EX_TOPMOST | _WS_EX_NOACTIVATE, overlay_cls, "Unrelated Topmost Overlay",
                    _WS_OVERLAPPEDWINDOW, 180, 180, 220, 140,
                    None, None, hinst, None,
                )
            )

            self.state.update(
                allowlisted_hwnd=main_hwnd,
                child1_hwnd=child1,
                child2_hwnd=child2,
                edit1_hwnd=edit1_hwnd,
                edit2_hwnd=edit2_hwnd,
                overlay_hwnd=overlay_hwnd,
            )

            u.ShowWindow(main_hwnd, _SW_SHOWNOACTIVATE)
            u.UpdateWindow(main_hwnd)
            self._ready.set()

            msg = wintypes.MSG()
            while u.GetMessageW(ctypes.byref(msg), None, 0, 0) > 0:
                u.TranslateMessage(ctypes.byref(msg))
                u.DispatchMessageW(ctypes.byref(msg))
        except Exception as exc:  # pragma: no cover - diagnostic capture
            self.state["error"] = repr(exc)
            self._ready.set()
        finally:
            for cls_name in (overlay_cls, child_cls, main_cls):
                u.UnregisterClassW(cls_name, hinst)

    def _run_denied_message_loop(self) -> None:
        """Host the non-allowlisted 'Crusader Mod Loader' spoof window on its own dedicated GUI thread."""
        u, k = self._u, self._k
        hinst = k.GetModuleHandleW(None)
        denied_cls = f"CrusaderGuiMcpDeniedWindow_{os.getpid()}_{secrets.token_hex(4)}"

        def _denied_proc(hwnd, msg, wparam, lparam):
            if msg == _WM_PAINT:
                ps = _PAINTSTRUCT()
                hdc = u.BeginPaint(hwnd, ctypes.byref(ps))
                try:
                    rc = wintypes.RECT()
                    u.GetClientRect(hwnd, ctypes.byref(rc))
                    self._paint_rect(hdc, rc.left, rc.top, rc.right, rc.bottom, _rgb(71, 85, 105))
                    self._draw_label(
                        hdc,
                        "NON-ALLOWLISTED SPOOF",
                        rc.left, rc.top, rc.right, rc.bottom, _rgb(255, 255, 255), height=14, bold=True,
                    )
                finally:
                    u.EndPaint(hwnd, ctypes.byref(ps))
                return 0
            if msg == _WM_APP_QUIT:
                u.DestroyWindow(hwnd)
                return 0
            if msg == _WM_DESTROY:
                u.PostQuitMessage(0)
                return 0
            return u.DefWindowProcW(hwnd, msg, wparam, lparam)

        denied_cb = _WNDPROC(_denied_proc)
        try:
            wc = _WNDCLASSEXW()
            wc.cbSize = ctypes.sizeof(_WNDCLASSEXW)
            wc.lpfnWndProc = denied_cb
            wc.hInstance = hinst
            wc.lpszClassName = denied_cls
            u.RegisterClassExW(ctypes.byref(wc))

            denied_hwnd = int(
                u.CreateWindowExW(
                    0, denied_cls, "Crusader Mod Loader",
                    _WS_OVERLAPPEDWINDOW, 660, 120, 260, 140,
                    None, None, hinst, None,
                )
            )
            if not denied_hwnd:
                raise OSError(f"CreateWindowExW denied failed (WinError {ctypes.get_last_error()})")
            self.state["denied_hwnd"] = denied_hwnd
            u.ShowWindow(denied_hwnd, _SW_SHOWNOACTIVATE)
            u.UpdateWindow(denied_hwnd)
            self._denied_ready.set()

            msg = wintypes.MSG()
            while u.GetMessageW(ctypes.byref(msg), None, 0, 0) > 0:
                u.TranslateMessage(ctypes.byref(msg))
                u.DispatchMessageW(ctypes.byref(msg))
        except Exception as exc:  # pragma: no cover - diagnostic capture
            self.state["denied_error"] = repr(exc)
            self._denied_ready.set()
        finally:
            u.UnregisterClassW(denied_cls, hinst)


def _verify_discovery_and_denial(
    client: McpStdioClient, fixture: _LiveSmokeWindowFixture
) -> tuple[dict[str, Any], dict[str, str]]:
    err, listed = client.call_tool("list_game_windows", {})
    assert not err, listed
    hwnds_listed = [w["hwnd"] for w in listed["windows"]]
    assert fixture.state["allowlisted_hwnd"] in hwnds_listed, (
        f"Allowlisted harness window missing from {hwnds_listed}"
    )
    assert fixture.state["denied_hwnd"] not in hwnds_listed, (
        "Spoofed 'Crusader Mod Loader' window leaked into list_game_windows!"
    )

    target_win = next(w for w in listed["windows"] if w["hwnd"] == fixture.state["allowlisted_hwnd"])
    window_id = target_win["window_id"]
    err, info = client.call_tool("get_window_info", {"window_id": window_id})
    assert not err and info["window"]["matched_rule"] == "test_harness", info

    err_info, denied_info = client.call_tool("get_window_info", {"window_id": fixture.state["denied_hwnd"]})
    assert err_info and denied_info["error"]["code"] == "ALLOWLIST_DENIED", denied_info

    err_shot, denied_shot = client.call_tool("capture_screenshot", {"window_id": fixture.state["denied_hwnd"]})
    assert err_shot and denied_shot["error"]["code"] == "ALLOWLIST_DENIED", denied_shot

    err_click, denied_click = client.call_tool(
        "click",
        {"window_id": fixture.state["denied_hwnd"], "x": 10, "y": 10},
    )
    assert err_click and denied_click["error"]["code"] == "ALLOWLIST_DENIED", denied_click

    # Global SendInput is removed: verify_allowlisted fails closed when window is not foreground,
    # and removed activate_allowlisted fails validation.
    err_fg, denied_fg = client.call_tool(
        "click",
        {"window_id": window_id, "x": 120, "y": 154, "focus_policy": "verify_allowlisted"},
    )
    assert err_fg and denied_fg["error"]["code"] == "FOCUS_POLICY_VIOLATION", denied_fg

    err_act, denied_act = client.call_tool(
        "click",
        {"window_id": window_id, "x": 120, "y": 154, "focus_policy": "activate_allowlisted"},
    )
    assert err_act and denied_act["error"]["code"] == "INVALID_ARGUMENT", denied_act

    err_status, status_payload = client.call_tool("get_safety_status", {})
    assert not err_status and status_payload["global_sendinput_enabled"] is False, status_payload
    assert status_payload["attach_thread_input_enabled"] is False, status_payload

    return target_win, {
        "get_window_info": denied_info["error"]["code"],
        "capture_screenshot": denied_shot["error"]["code"],
        "click": denied_click["error"]["code"],
        "verify_allowlisted_non_foreground": denied_fg["error"]["code"],
        "activate_allowlisted_removed": denied_act["error"]["code"],
    }


def _verify_background_pointer_and_scroll(
    client: McpStdioClient, fixture: _LiveSmokeWindowFixture, window_id: str
) -> dict[str, Any]:
    # Default focus_policy is strictly window-bound background_message_only.
    # Verify move_mouse delivers an authentic window-scoped WM_MOUSEMOVE hover event without moving OS cursor.
    err_move, bg_move = client.call_tool("move_mouse", {"window_id": window_id, "x": 90, "y": 124})
    assert not err_move and bg_move["delivery_method"] == "hwnd_post_message", bg_move
    assert bg_move.get("system_cursor_moved") is False, bg_move
    assert bg_move.get("event_scope") == "window_hover_message", bg_move
    assert bg_move.get("target_hwnd_hex") == f"0x{fixture.state['child1_hwnd']:08X}", bg_move
    exp_pt = wintypes.POINT(90, 124)
    fixture._u.MapWindowPoints(
        fixture.state["allowlisted_hwnd"],
        fixture.state["child1_hwnd"],
        ctypes.byref(exp_pt),
        1,
    )
    expected_hover = (int(exp_pt.x), int(exp_pt.y))
    _wait_until(
        lambda: any(m[2] == 0 and (m[0], m[1]) == expected_hover for m in fixture.state["child1_moves"]),
        description=f"native Win32 Child 1 WM_MOUSEMOVE hover receipt at mapped {expected_hover}",
    )
    assert fixture.state["child2_events"] == [], (
        f"move_mouse leaked into Child 2: {fixture.state['child2_events']}"
    )

    err_click, bg_click = client.call_tool("click", {"window_id": window_id, "x": 120, "y": 154})
    assert not err_click and bg_click["delivery_method"] == "hwnd_post_message", bg_click

    err_drag, bg_drag = client.call_tool(
        "drag",
        {
            "window_id": window_id,
            "start_x": 100,
            "start_y": 140,
            "end_x": 360,
            "end_y": 140,
            "steps": 4,
            "duration_ms": 20,
            "hold_ms": 10,
        },
    )
    assert not err_drag and bg_drag["delivery_method"] == "hwnd_post_message", bg_drag

    err_scroll, bg_scroll = client.call_tool(
        "scroll",
        {"window_id": window_id, "x": 120, "y": 154, "delta": 2},
    )
    assert not err_scroll and bg_scroll["delivery_method"] == "hwnd_post_message", bg_scroll

    _wait_until(
        lambda: (
            len(fixture.state["child1_downs"]) == 2
            and len(fixture.state["child1_ups"]) == 2
            and len(fixture.state["child1_wheels"]) == 1
        ),
        description="native Win32 Child 1 click, drag, and scroll receipt",
    )
    drag_moves_with_mk = [m for m in fixture.state["child1_moves"] if (m[2] & _MK_LBUTTON) == _MK_LBUTTON]
    assert len(drag_moves_with_mk) == 4, (
        f"Expected 4 WM_MOUSEMOVE events with MK_LBUTTON on Child 1, got {fixture.state['child1_moves']}"
    )
    assert fixture.state["child1_wheels"] == [240], (
        f"Expected +240 wheel delta on Child 1, got {fixture.state['child1_wheels']}"
    )
    assert fixture.state["child2_events"] == [], (
        f"Background pointer/scroll leaked into Child 2: {fixture.state['child2_events']}"
    )
    return {
        "child1_hover_verified_at": list(expected_hover),
        "move_mouse_system_cursor_moved": bg_move.get("system_cursor_moved"),
        "child1_downs": len(fixture.state["child1_downs"]),
        "child1_ups": len(fixture.state["child1_ups"]),
        "child1_drag_moves_with_mk_lbutton": len(drag_moves_with_mk),
        "child1_wheel_deltas": list(fixture.state["child1_wheels"]),
        "child2_boundary_leaks": len(fixture.state["child2_events"]),
    }


def _verify_background_unmodified_edits(
    client: McpStdioClient, fixture: _LiveSmokeWindowFixture, window_id: str
) -> dict[str, Any]:
    # 1. With no focused child control, background keyboard delivery MUST fail closed.
    fixture.clear_focus()
    err_unfocused, unfocused_res = client.call_tool(
        "type_text",
        {"window_id": window_id, "text": "NO"},
    )
    assert err_unfocused and unfocused_res["error"]["code"] == "BACKGROUND_FOCUS_UNAVAILABLE", unfocused_res
    assert fixture.read_edit1_text() == "" and fixture.read_edit2_text() == ""

    # 2. Focus unmodified Win32 Unicode EDIT #1; ZERO parent forwarding exists.
    fixture.focus_edit1()
    typed_input = "OK\U0001F3F0X"
    expected_final = "OK\U0001F3F0"
    err_type, bg_type = client.call_tool(
        "type_text",
        {"window_id": window_id, "text": typed_input, "interval_ms": 5},
    )
    assert not err_type and bg_type["characters_typed"] == len(typed_input), bg_type
    assert bg_type.get("target_hwnd_hex") == f"0x{fixture.state['edit1_hwnd']:08X}", bg_type

    err_bs, bg_bs = client.call_tool("press_key", {"window_id": window_id, "key": "Backspace"})
    assert not err_bs, bg_bs
    assert bg_bs.get("target_hwnd_hex") == f"0x{fixture.state['edit1_hwnd']:08X}", bg_bs

    _wait_until(
        lambda: fixture.read_edit1_text() == expected_final,
        description=f"unmodified Win32 EDIT #1 text == {expected_final!r}",
    )
    assert fixture.read_edit2_text() == ""

    # 3. Verify strictly HWND-bound hotkey contract on unmodified Win32 EDIT #1:
    #    - Modifier-only input ('Alt') fails closed with MODIFIER_ONLY_HOTKEY_UNSUPPORTED.
    #    - Unsupported modifier chords ('Ctrl+S', 'Alt+A') fail closed with MODIFIER_CHORD_UNSUPPORTED
    #      and insert zero stray text in EDIT #1.
    #    - Explicit timing options on single-message Edit commands ('Ctrl+A') are rejected.
    #    - Receiver-confirmed zero-clipboard Edit chord Ctrl+A selects all text (EM_GETSEL verified,
    #      delivery_method='hwnd_edit_control_message_sync', receiver_confirmed=True, timing_applied=False).
    #    - Backspace clears selection and receiver-confirmed Ctrl+Z restores it (EM_UNDO verified).
    err_mod_only, mod_only_res = client.call_tool("hotkey", {"window_id": window_id, "keys": "Alt"})
    assert err_mod_only and mod_only_res["error"]["code"] == "MODIFIER_ONLY_HOTKEY_UNSUPPORTED", mod_only_res

    err_cs, cs_res = client.call_tool("hotkey", {"window_id": window_id, "keys": "Ctrl+S"})
    assert err_cs and cs_res["error"]["code"] == "MODIFIER_CHORD_UNSUPPORTED", cs_res

    err_aa, aa_res = client.call_tool("hotkey", {"window_id": window_id, "keys": "Alt+A"})
    assert err_aa and aa_res["error"]["code"] == "MODIFIER_CHORD_UNSUPPORTED", aa_res

    assert fixture.read_edit1_text() == expected_final, (
        f"Rejected modifier chords inserted stray text into EDIT #1: {fixture.read_edit1_text()!r}"
    )

    err_bad_timing, bad_timing_res = client.call_tool(
        "hotkey", {"window_id": window_id, "keys": "Ctrl+A", "hold_ms": 10}
    )
    assert err_bad_timing and bad_timing_res["error"]["code"] == "INVALID_ARGUMENT", bad_timing_res

    expected_utf16_len = len(expected_final.encode("utf-16-le")) // 2
    err_sel, sel_res = client.call_tool("hotkey", {"window_id": window_id, "keys": "Ctrl+A"})
    assert not err_sel and sel_res["control_message"] == "EM_SETSEL", sel_res
    assert sel_res.get("delivery_method") == "hwnd_edit_control_message_sync", sel_res
    assert sel_res.get("receiver_confirmed") is True, sel_res
    assert sel_res.get("timing_applied") is False and "hold_ms" not in sel_res and "step_delay_ms" not in sel_res, sel_res
    _wait_until(
        lambda: fixture.read_edit1_selection() == (0, expected_utf16_len),
        description=f"unmodified Win32 EDIT #1 Ctrl+A selection == (0, {expected_utf16_len})",
    )
    err_clr, _ = client.call_tool("press_key", {"window_id": window_id, "key": "Backspace"})
    assert not err_clr
    _wait_until(lambda: fixture.read_edit1_text() == "", description="EDIT #1 cleared by Backspace after Ctrl+A")

    err_undo, undo_res = client.call_tool("hotkey", {"window_id": window_id, "keys": "Ctrl+Z"})
    assert not err_undo and undo_res["control_message"] == "EM_UNDO", undo_res
    assert undo_res.get("delivery_method") == "hwnd_edit_control_message_sync", undo_res
    assert undo_res.get("receiver_confirmed") is True, undo_res
    assert undo_res.get("timing_applied") is False and "hold_ms" not in undo_res, undo_res
    # Win32 EDIT coalesces consecutive Backspace deletions into one undo buffer (restoring typed_input).
    _wait_until(
        lambda: fixture.read_edit1_text() in (expected_final, typed_input),
        description=f"unmodified Win32 EDIT #1 restored by Ctrl+Z to {expected_final!r} or {typed_input!r}",
    )
    if fixture.read_edit1_text() == typed_input:
        err_end, _ = client.call_tool("press_key", {"window_id": window_id, "key": "End"})
        assert not err_end
        err_bs2, _ = client.call_tool("press_key", {"window_id": window_id, "key": "Backspace"})
        assert not err_bs2
        _wait_until(
            lambda: fixture.read_edit1_text() == expected_final,
            description=f"EDIT #1 normalized back to {expected_final!r}",
        )

    # 4. Deterministic mid-typing focus switch: wait for an observed first edit BEFORE switching to EDIT #2.
    def _switch_focus_after_observed_edit() -> None:
        _wait_until(
            lambda: len(fixture.read_edit1_text()) > len(expected_final),
            timeout=3.0,
            interval=0.005,
            description="at least one delayed character observed in EDIT #1 before focus switch",
        )
        fixture.focus_edit2()

    switcher = threading.Thread(target=_switch_focus_after_observed_edit, daemon=True)
    switcher.start()
    err_shift, shift_res = client.call_tool(
        "type_text",
        {"window_id": window_id, "text": "0123456789ABCDEF", "interval_ms": 35},
    )
    switcher.join(timeout=3.0)
    assert err_shift and shift_res["error"]["code"] == "BACKGROUND_FOCUS_CHANGED", shift_res
    assert fixture.read_edit2_text() == "", f"Focus-switch leaked text into EDIT #2: {fixture.read_edit2_text()!r}"
    edit1_after_abort = fixture.read_edit1_text()
    assert len(edit1_after_abort) > len(expected_final), (
        f"Expected at least one character observed in EDIT #1 before abort, got {edit1_after_abort!r}"
    )
    assert len(edit1_after_abort) < len(expected_final) + 16, (
        f"Delayed typing did not abort mid-string after focus switch: {edit1_after_abort!r}"
    )

    err_hk, blocked_hk = client.call_tool("hotkey", {"window_id": window_id, "keys": "Alt+Tab"})
    assert err_hk and blocked_hk["error"]["code"] == "SHORTCUT_BLOCKED", blocked_hk

    return {
        "unfocused_rejection_code": unfocused_res["error"]["code"],
        "focused_edit1_hwnd_hex": f"0x{fixture.state['edit1_hwnd']:08X}",
        "focused_edit2_hwnd_hex": f"0x{fixture.state['edit2_hwnd']:08X}",
        "unmodified_edit1_before_switch": expected_final,
        "modifier_only_rejection_code": mod_only_res["error"]["code"],
        "unsupported_ctrl_s_code": cs_res["error"]["code"],
        "unsupported_alt_a_code": aa_res["error"]["code"],
        "edit1_ctrl_a_selection_verified": [0, expected_utf16_len],
        "edit1_ctrl_z_undo_verified": True,
        "edit1_explicit_timing_rejection_code": bad_timing_res["error"]["code"],
        "unmodified_edit1_after_focus_switch_abort": edit1_after_abort,
        "unmodified_edit2_leaked_text": fixture.read_edit2_text(),
        "focus_switch_abort_code": shift_res["error"]["code"],
        "blocked_hotkey_code": blocked_hk["error"]["code"],
    }


def _verify_overlay_timeout_and_screenshots(
    client: McpStdioClient, fixture: _LiveSmokeWindowFixture, window_id: str, out_dir: Path
) -> dict[str, Any]:
    # 1. Live always-on-top magenta (#EC4899) overlapping window regression:
    #    Assert BOTH expected non-blank harness target pixels AND zero overlay magenta.
    fixture.show_overlay()
    err_pw_occ, pw_occ_shot = client.call_tool(
        "capture_screenshot",
        {"window_id": window_id, "filename": "smoke_printwindow_under_overlay.png", "capture_mode": "print_window"},
    )
    assert not err_pw_occ, pw_occ_shot
    _, _, occ_rgb = decode_png_rgb(Path(pw_occ_shot["path"]).read_bytes())
    assert not is_blank_black_rgb(occ_rgb), "PrintWindow under overlay returned an all-black frame!"
    assert bytes((15, 23, 42)) in occ_rgb and bytes((192, 57, 43)) in occ_rgb, (
        "Expected synthetic harness target pixels missing from PrintWindow capture under overlay!"
    )
    assert bytes((236, 72, 153)) not in occ_rgb, "Overlay pixels leaked into PrintWindow capture!"

    # 2. Window-scoped WGC mode under overlay with a unique per-run probe filename.
    wgc_probe_name = f"smoke_wgc_probe_{secrets.token_hex(4)}.png"
    err_wgc, wgc_res = client.call_tool(
        "capture_screenshot",
        {"window_id": window_id, "filename": wgc_probe_name, "capture_mode": "wgc"},
    )
    if not err_wgc:
        _, _, wgc_rgb = decode_png_rgb(Path(wgc_res["path"]).read_bytes())
        assert bytes((236, 72, 153)) not in wgc_rgb, "Overlay pixels leaked into WGC capture!"
        assert not is_blank_black_rgb(wgc_rgb), "WGC capture returned an all-black frame!"
        assert bytes((15, 23, 42)) in wgc_rgb, "Expected synthetic harness target pixels missing from WGC frame!"
        wgc_outcome = {"status": "captured_isolated", "method": wgc_res["capture_method"]}
    else:
        assert wgc_res["error"]["code"] == "ISOLATED_CAPTURE_UNAVAILABLE", wgc_res
        assert not (out_dir / wgc_probe_name).exists()
        wgc_outcome = {"status": "failed_closed", "error_code": wgc_res["error"]["code"]}

    fixture.hide_overlay()

    # 3. Live post-preflight stalled PrintWindow timeout recovery:
    #    WM_NULL preflight SUCCEEDS, then PrintWindow stalls inside WM_PAINT/WM_PRINT;
    #    the isolated worker subprocess is killed immediately (0 active workers) and stdio stays live.
    fixture.arm_print_window_stall()
    t0 = time.monotonic()
    try:
        err_hung, hung_res = client.call_tool(
            "capture_screenshot",
            {
                "window_id": window_id,
                "filename": f"smoke_stalled_pw_{secrets.token_hex(4)}.png",
                "capture_mode": "print_window",
            },
        )
        hung_elapsed_s = round(time.monotonic() - t0, 3)
        ping_after_hung = client.request("ping")
        err_st, status_after_hung = client.call_tool("get_safety_status", {})
    finally:
        fixture.release_print_window_stall()
    assert err_hung and hung_res["error"]["code"] == "CAPTURE_TIMEOUT", hung_res
    assert hung_res["error"]["details"].get("foreground_required") is True, hung_res
    assert hung_res["error"]["details"].get("active_print_window_workers") == 0, hung_res
    assert fixture.state["wm_null_after_arm"] >= 1, "WM_NULL preflight did not succeed before PrintWindow stall"
    assert fixture.print_stall_entered and fixture.state["synchronous_print_stall_msg"] is not None, (
        "PrintWindow did not enter the post-preflight synchronous stall handler"
    )
    assert hung_elapsed_s < 2.5, f"Bounded PrintWindow took too long on stalled capture: {hung_elapsed_s}s"
    assert ping_after_hung.get("result") == {}, ping_after_hung
    assert not err_st and status_after_hung["active_print_window_workers"] == 0, status_after_hung

    # 4. Clean full PNG and cropped PNG via default window-scoped auto mode after worker kill & recovery.
    err_full, full_shot = client.call_tool(
        "capture_screenshot",
        {"window_id": window_id, "filename": "smoke_full.png"},
    )
    assert not err_full, full_shot
    full_bytes = Path(full_shot["path"]).read_bytes()
    full_meta = inspect_png(full_bytes)
    fw, fh, frgb = decode_png_rgb(full_bytes)
    assert (fw, fh) == (full_shot["width"], full_shot["height"])
    assert not is_blank_black_rgb(frgb), "Full smoke screenshot should not be blank black"

    err_crop, crop_shot = client.call_tool(
        "capture_screenshot",
        {
            "window_id": window_id,
            "filename": "smoke_crop.png",
            "coordinate_space": "normalized",
            "region": {"x": 0.0, "y": 0.0, "width": 0.5, "height": 0.5},
        },
    )
    assert not err_crop, crop_shot
    crop_bytes = Path(crop_shot["path"]).read_bytes()
    crop_meta = inspect_png(crop_bytes)
    assert (crop_meta["width"], crop_meta["height"]) == (crop_shot["width"], crop_shot["height"])

    return {
        "occlusion_regression_verified": {
            "print_window_under_overlay_isolated": True,
            "wgc_under_overlay": wgc_outcome,
        },
        "post_preflight_stalled_print_window_verified": {
            "wm_null_preflight_succeeded": fixture.state["wm_null_after_arm"] >= 1,
            "entered_post_preflight_stall": fixture.print_stall_entered,
            "synchronous_print_stall_msg": fixture.state["synchronous_print_stall_msg"],
            "error_code": hung_res["error"]["code"],
            "foreground_required": hung_res["error"]["details"].get("foreground_required"),
            "active_workers_after_timeout": status_after_hung["active_print_window_workers"],
            "elapsed_seconds": hung_elapsed_s,
            "stdio_responsive_immediately_after": True,
        },
        "full_screenshot": {
            "path": full_shot["path"],
            "width": full_shot["width"],
            "height": full_shot["height"],
            "capture_method": full_shot["capture_method"],
            "foreground_required": full_shot["foreground_required"],
            "focus_changed": full_shot["focus_changed"],
            "is_blank_frame": full_shot["is_blank_frame"],
            "bytes": full_shot["bytes"],
            "png_ihdr": full_meta,
        },
        "cropped_screenshot": {
            "path": crop_shot["path"],
            "width": crop_shot["width"],
            "height": crop_shot["height"],
            "crop_region": crop_shot["crop_region"],
            "bytes": crop_shot["bytes"],
        },
    }


def run_live_smoke(screenshot_dir: Path | None = None) -> dict[str, Any]:
    """Run live end-to-end smoke verification against native Win32 Unicode multi-child windows."""
    if os.name != "nt":
        raise RuntimeError("Live smoke verification requires Windows.")

    out_dir = (screenshot_dir or Path(tempfile.mkdtemp(prefix="crusader-gui-mcp-smoke-"))).resolve()
    out_dir.mkdir(parents=True, exist_ok=True)

    with _LiveSmokeWindowFixture() as fixture:
        with McpStdioClient(
            server_args=["--screenshot-dir", str(out_dir), "--print-window-timeout", "0.35"]
        ) as client:
            init_resp = client.initialize()
            tools_resp = client.request("tools/list")
            tool_names = [t["name"] for t in tools_resp["result"]["tools"]]

            target_win, denial_codes = _verify_discovery_and_denial(client, fixture)
            window_id = target_win["window_id"]
            pointer_report = _verify_background_pointer_and_scroll(client, fixture, window_id)
            keyboard_report = _verify_background_unmodified_edits(client, fixture, window_id)
            capture_report = _verify_overlay_timeout_and_screenshots(client, fixture, window_id, out_dir)

            err_safety, safety_status = client.call_tool("get_safety_status", {})
            assert not err_safety and safety_status["safety"]["total_session_actions"] >= 6, safety_status

            return {
                "ok": True,
                "protocol_version": init_resp["result"]["protocolVersion"],
                "tool_count": len(tool_names),
                "tools": tool_names,
                "allowlisted_window": {
                    "window_id": window_id,
                    "title": target_win["title"],
                    "class_name": target_win["class_name"],
                    "dpi_scale": target_win["dpi_scale"],
                    "client_size": target_win["client_size"],
                },
                "denied_spoof_hwnd_hex": f"0x{fixture.state['denied_hwnd']:08X}",
                "allowlist_rejections_verified": denial_codes,
                "native_win32_background_pointer_verified": pointer_report,
                "native_win32_unmodified_edits_verified": keyboard_report,
                **capture_report,
                "safety_actions_recorded": safety_status["safety"]["total_session_actions"],
            }


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Local JSON-RPC stdio harness for CrusaderGuiMcp.")
    sub = parser.add_subparsers(dest="command", required=True)

    smoke_p = sub.add_parser("smoke", help="Run live native Win32 smoke verification.")
    smoke_p.add_argument("--screenshot-dir", type=Path, default=None)

    call_p = sub.add_parser("call", help="Send a single MCP tools/call over stdio.")
    call_p.add_argument("tool_name")
    call_p.add_argument("arguments_json", nargs="?", default="{}")
    call_p.add_argument("--screenshot-dir", type=Path, default=None)

    list_p = sub.add_parser("tools", help="List exposed MCP tools from the stdio server.")
    list_p.add_argument("--framing", choices=["jsonl", "content-length"], default="jsonl")

    args = parser.parse_args(argv)

    if args.command == "smoke":
        report = run_live_smoke(screenshot_dir=args.screenshot_dir)
        print(json.dumps(report, indent=2))
        return 0

    if args.command == "tools":
        with McpStdioClient(framing=args.framing) as client:
            client.initialize()
            resp = client.request("tools/list")
            print(json.dumps(resp["result"], indent=2))
        return 0

    if args.command == "call":
        extra = ["--screenshot-dir", str(args.screenshot_dir)] if args.screenshot_dir else []
        with McpStdioClient(server_args=extra) as client:
            client.initialize()
            is_err, payload = client.call_tool(args.tool_name, json.loads(args.arguments_json))
            print(json.dumps({"isError": is_err, "payload": payload}, indent=2))
            return 1 if is_err else 0

    return 2


if __name__ == "__main__":
    raise SystemExit(main())
