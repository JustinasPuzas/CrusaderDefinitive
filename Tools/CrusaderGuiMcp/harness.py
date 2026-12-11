"""Headless JSON-RPC stdio client harness and live native Win32 smoke verifier."""
from __future__ import annotations

import argparse
import ctypes
from ctypes import wintypes
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import time
from typing import Any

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
        body = json.dumps(payload, separators=(",", ":")).encode("utf-8")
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
                "clientInfo": {"name": "crusader-gui-mcp-harness", "version": "1.1.0"},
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


def run_live_smoke(screenshot_dir: Path | None = None) -> dict[str, Any]:
    """Run live end-to-end smoke verification against native Win32 Unicode multi-child windows."""
    if os.name != "nt":
        raise RuntimeError("Live smoke verification requires Windows.")

    out_dir = (screenshot_dir or Path(tempfile.mkdtemp(prefix="crusader-gui-mcp-smoke-"))).resolve()
    out_dir.mkdir(parents=True, exist_ok=True)

    # Native Win32 constants
    WS_OVERLAPPEDWINDOW = 0x00CF0000
    WS_VISIBLE = 0x10000000
    WS_CHILD = 0x40000000
    WS_BORDER = 0x00800000
    WS_EX_TOPMOST = 0x00000008
    WS_EX_NOACTIVATE = 0x08000000
    ES_AUTOHSCROLL = 0x0080
    SW_SHOW = 5
    SW_SHOWNOACTIVATE = 4
    SW_HIDE = 0
    WM_DESTROY = 0x0002
    WM_PAINT = 0x000F
    WM_KEYDOWN = 0x0100
    WM_CHAR = 0x0102
    WM_MOUSEMOVE = 0x0200
    WM_LBUTTONDOWN = 0x0201
    WM_LBUTTONUP = 0x0202
    WM_APP_SHOW_OVERLAY = 0x8001
    WM_APP_HIDE_OVERLAY = 0x8002
    WM_APP_QUIT = 0x8003
    MK_LBUTTON = 0x0001
    DT_CENTER = 0x0001
    DT_VCENTER = 0x0004
    DT_SINGLELINE = 0x0020
    TRANSPARENT = 1
    FW_BOLD = 700

    LRESULT = ctypes.c_ssize_t
    WNDPROC = ctypes.WINFUNCTYPE(LRESULT, wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM)

    class WNDCLASSEXW(ctypes.Structure):
        _fields_ = [
            ("cbSize", wintypes.UINT),
            ("style", wintypes.UINT),
            ("lpfnWndProc", WNDPROC),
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

    class PAINTSTRUCT(ctypes.Structure):
        _fields_ = [
            ("hdc", wintypes.HDC),
            ("fErase", wintypes.BOOL),
            ("rcPaint", wintypes.RECT),
            ("fRestore", wintypes.BOOL),
            ("fIncUpdate", wintypes.BOOL),
            ("rgbReserved", ctypes.c_byte * 32),
        ]

    u = ctypes.WinDLL("user32", use_last_error=True)
    g = ctypes.WinDLL("gdi32", use_last_error=True)
    k = ctypes.WinDLL("kernel32", use_last_error=True)

    k.GetModuleHandleW.argtypes = [wintypes.LPCWSTR]
    k.GetModuleHandleW.restype = wintypes.HMODULE
    u.RegisterClassExW.argtypes = [ctypes.POINTER(WNDCLASSEXW)]
    u.RegisterClassExW.restype = wintypes.ATOM
    u.UnregisterClassW.argtypes = [wintypes.LPCWSTR, wintypes.HINSTANCE]
    u.UnregisterClassW.restype = wintypes.BOOL
    u.AdjustWindowRectEx.argtypes = [ctypes.POINTER(wintypes.RECT), wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
    u.AdjustWindowRectEx.restype = wintypes.BOOL
    u.CreateWindowExW.argtypes = [
        wintypes.DWORD, wintypes.LPCWSTR, wintypes.LPCWSTR, wintypes.DWORD,
        ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_int,
        wintypes.HWND, wintypes.HMENU, wintypes.HINSTANCE, wintypes.LPVOID,
    ]
    u.CreateWindowExW.restype = wintypes.HWND
    u.DefWindowProcW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
    u.DefWindowProcW.restype = LRESULT
    u.SetPropW.argtypes = [wintypes.HWND, wintypes.LPCWSTR, wintypes.HANDLE]
    u.SetPropW.restype = wintypes.BOOL
    u.ShowWindow.argtypes = [wintypes.HWND, ctypes.c_int]
    u.ShowWindow.restype = wintypes.BOOL
    u.UpdateWindow.argtypes = [wintypes.HWND]
    u.UpdateWindow.restype = wintypes.BOOL
    u.InvalidateRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT), wintypes.BOOL]
    u.InvalidateRect.restype = wintypes.BOOL
    u.DestroyWindow.argtypes = [wintypes.HWND]
    u.DestroyWindow.restype = wintypes.BOOL
    u.GetMessageW.argtypes = [ctypes.POINTER(wintypes.MSG), wintypes.HWND, wintypes.UINT, wintypes.UINT]
    u.GetMessageW.restype = wintypes.BOOL
    u.TranslateMessage.argtypes = [ctypes.POINTER(wintypes.MSG)]
    u.TranslateMessage.restype = wintypes.BOOL
    u.DispatchMessageW.argtypes = [ctypes.POINTER(wintypes.MSG)]
    u.DispatchMessageW.restype = LRESULT
    u.PostQuitMessage.argtypes = [ctypes.c_int]
    u.PostQuitMessage.restype = None
    u.PostMessageW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
    u.PostMessageW.restype = wintypes.BOOL
    u.SendMessageW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
    u.SendMessageW.restype = LRESULT
    u.BeginPaint.argtypes = [wintypes.HWND, ctypes.POINTER(PAINTSTRUCT)]
    u.BeginPaint.restype = wintypes.HDC
    u.EndPaint.argtypes = [wintypes.HWND, ctypes.POINTER(PAINTSTRUCT)]
    u.EndPaint.restype = wintypes.BOOL
    u.FillRect.argtypes = [wintypes.HDC, ctypes.POINTER(wintypes.RECT), wintypes.HBRUSH]
    u.FillRect.restype = ctypes.c_int
    u.DrawTextW.argtypes = [wintypes.HDC, wintypes.LPCWSTR, ctypes.c_int, ctypes.POINTER(wintypes.RECT), wintypes.UINT]
    u.DrawTextW.restype = ctypes.c_int
    u.GetClientRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
    u.GetClientRect.restype = wintypes.BOOL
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

    ready = threading.Event()
    overlay_changed = threading.Event()
    state: dict[str, Any] = {
        "allowlisted_hwnd": 0,
        "child1_hwnd": 0,
        "child2_hwnd": 0,
        "edit_hwnd": 0,
        "denied_hwnd": 0,
        "overlay_hwnd": 0,
        "keys_vk": [],
        "child1_downs": [],
        "child1_moves": [],
        "child1_ups": [],
        "child2_events": [],
        "edit_text": "",
        "error": None,
    }

    def _window_thread() -> None:
        hinst = k.GetModuleHandleW(None)
        main_cls = "CrusaderGuiMcpTestWindow"
        child_cls = f"CrusaderGuiMcpTestChild_{os.getpid()}_{int(time.time() * 1000)}"
        denied_cls = f"CrusaderGuiMcpDeniedWindow_{os.getpid()}_{int(time.time() * 1000)}"
        overlay_cls = f"CrusaderGuiMcpOverlayWindow_{os.getpid()}_{int(time.time() * 1000)}"

        def _paint_rect(hdc, left, top, right, bottom, color) -> None:
            brush = g.CreateSolidBrush(color)
            try:
                rc = wintypes.RECT(left, top, right, bottom)
                u.FillRect(hdc, ctypes.byref(rc), brush)
            finally:
                g.DeleteObject(brush)

        def _draw_label(hdc, text, left, top, right, bottom, color, height=18, bold=False) -> None:
            font = g.CreateFontW(
                -height, 0, 0, 0, FW_BOLD if bold else 400, 0, 0, 0, 0, 0, 0, 0, 0, "Segoe UI"
            )
            old = g.SelectObject(hdc, font)
            try:
                g.SetBkMode(hdc, TRANSPARENT)
                g.SetTextColor(hdc, color)
                rc = wintypes.RECT(left, top, right, bottom)
                u.DrawTextW(hdc, text, -1, ctypes.byref(rc), DT_CENTER | DT_VCENTER | DT_SINGLELINE)
            finally:
                g.SelectObject(hdc, old)
                g.DeleteObject(font)

        def _read_edit_text() -> str:
            eh = state["edit_hwnd"]
            if not eh:
                return ""
            n = u.GetWindowTextLengthW(eh)
            if n <= 0:
                return ""
            buf = ctypes.create_unicode_buffer(n + 1)
            u.GetWindowTextW(eh, buf, n + 1)
            return buf.value

        def _main_proc(hwnd, msg, wparam, lparam):
            if msg == WM_PAINT:
                ps = PAINTSTRUCT()
                hdc = u.BeginPaint(hwnd, ctypes.byref(ps))
                try:
                    # Four colored quadrants behind the child controls
                    _paint_rect(hdc, 0, 0, 240, 160, _rgb(192, 57, 43))
                    _paint_rect(hdc, 240, 0, 480, 160, _rgb(39, 174, 96))
                    _paint_rect(hdc, 0, 160, 240, 320, _rgb(41, 128, 185))
                    _paint_rect(hdc, 240, 160, 480, 320, _rgb(243, 156, 18))
                    _paint_rect(hdc, 16, 14, 464, 56, _rgb(15, 23, 42))
                    status = (
                        f"CrusaderGuiMcp Smoke | Keys={len(state['keys_vk'])} "
                        f"Clicks={len(state['child1_downs'])} Text={_read_edit_text()}"
                    )
                    _draw_label(hdc, status, 16, 14, 464, 56, _rgb(248, 250, 252), height=16, bold=True)
                finally:
                    u.EndPaint(hwnd, ctypes.byref(ps))
                return 0
            if msg == WM_KEYDOWN:
                state["keys_vk"].append(int(wparam))
                u.InvalidateRect(hwnd, None, True)
                return 0
            if msg == WM_CHAR:
                # Forward UTF-16 code units directly into the real Win32 Unicode EDIT control.
                if state["edit_hwnd"]:
                    u.SendMessageW(state["edit_hwnd"], WM_CHAR, wparam, lparam)
                    state["edit_text"] = _read_edit_text()
                u.InvalidateRect(hwnd, None, True)
                return 0
            if msg == WM_APP_SHOW_OVERLAY:
                if state["overlay_hwnd"]:
                    u.ShowWindow(state["overlay_hwnd"], SW_SHOWNOACTIVATE)
                    u.UpdateWindow(state["overlay_hwnd"])
                overlay_changed.set()
                return 0
            if msg == WM_APP_HIDE_OVERLAY:
                if state["overlay_hwnd"]:
                    u.ShowWindow(state["overlay_hwnd"], SW_HIDE)
                overlay_changed.set()
                return 0
            if msg == WM_APP_QUIT:
                if state["overlay_hwnd"]:
                    u.DestroyWindow(state["overlay_hwnd"])
                if state["denied_hwnd"]:
                    u.DestroyWindow(state["denied_hwnd"])
                u.DestroyWindow(hwnd)
                return 0
            if msg == WM_DESTROY:
                u.PostQuitMessage(0)
                return 0
            return u.DefWindowProcW(hwnd, msg, wparam, lparam)

        def _child_proc(hwnd, msg, wparam, lparam):
            is_c1 = int(hwnd) == state["child1_hwnd"]
            if msg == WM_PAINT:
                ps = PAINTSTRUCT()
                hdc = u.BeginPaint(hwnd, ctypes.byref(ps))
                try:
                    rc = wintypes.RECT()
                    u.GetClientRect(hwnd, ctypes.byref(rc))
                    bg = _rgb(15, 23, 42) if is_c1 else _rgb(30, 41, 59)
                    _paint_rect(hdc, rc.left, rc.top, rc.right, rc.bottom, bg)
                    label = (
                        f"Child 1 (Downs={len(state['child1_downs'])}, Ups={len(state['child1_ups'])})"
                        if is_c1
                        else f"Child 2 (Leaks={len(state['child2_events'])})"
                    )
                    _draw_label(hdc, label, rc.left, rc.top, rc.right, rc.bottom, _rgb(56, 189, 248), height=14, bold=True)
                finally:
                    u.EndPaint(hwnd, ctypes.byref(ps))
                return 0
            if msg in (WM_LBUTTONDOWN, WM_MOUSEMOVE, WM_LBUTTONUP):
                x = _signed16(lparam)
                y = _signed16(lparam >> 16)
                if is_c1:
                    if msg == WM_LBUTTONDOWN:
                        state["child1_downs"].append((x, y, int(wparam)))
                    elif msg == WM_MOUSEMOVE:
                        state["child1_moves"].append((x, y, int(wparam)))
                    elif msg == WM_LBUTTONUP:
                        state["child1_ups"].append((x, y, int(wparam)))
                    u.InvalidateRect(hwnd, None, True)
                else:
                    state["child2_events"].append((msg, x, y, int(wparam)))
                    u.InvalidateRect(hwnd, None, True)
                return 0
            return u.DefWindowProcW(hwnd, msg, wparam, lparam)

        def _simple_proc(hwnd, msg, wparam, lparam):
            if msg == WM_PAINT:
                ps = PAINTSTRUCT()
                hdc = u.BeginPaint(hwnd, ctypes.byref(ps))
                try:
                    rc = wintypes.RECT()
                    u.GetClientRect(hwnd, ctypes.byref(rc))
                    is_overlay = int(hwnd) == state["overlay_hwnd"]
                    color = _rgb(236, 72, 153) if is_overlay else _rgb(71, 85, 105)
                    _paint_rect(hdc, rc.left, rc.top, rc.right, rc.bottom, color)
                    _draw_label(
                        hdc,
                        "TOPMOST OVERLAY" if is_overlay else "NON-ALLOWLISTED SPOOF",
                        rc.left, rc.top, rc.right, rc.bottom, _rgb(255, 255, 255), height=14, bold=True,
                    )
                finally:
                    u.EndPaint(hwnd, ctypes.byref(ps))
                return 0
            return u.DefWindowProcW(hwnd, msg, wparam, lparam)

        main_cb = WNDPROC(_main_proc)
        child_cb = WNDPROC(_child_proc)
        simple_cb = WNDPROC(_simple_proc)

        try:
            for cls_name, cb in (
                (main_cls, main_cb),
                (child_cls, child_cb),
                (denied_cls, simple_cb),
                (overlay_cls, simple_cb),
            ):
                wc = WNDCLASSEXW()
                wc.cbSize = ctypes.sizeof(WNDCLASSEXW)
                wc.lpfnWndProc = cb
                wc.hInstance = hinst
                wc.lpszClassName = cls_name
                u.RegisterClassExW(ctypes.byref(wc))

            adj = wintypes.RECT(0, 0, 480, 320)
            u.AdjustWindowRectEx(ctypes.byref(adj), WS_OVERLAPPEDWINDOW, False, 0)
            win_w = adj.right - adj.left
            win_h = adj.bottom - adj.top

            main_hwnd = int(
                u.CreateWindowExW(
                    0, main_cls, "[CrusaderGuiMcpTest] Live Smoke Harness",
                    WS_OVERLAPPEDWINDOW, 120, 120, win_w, win_h,
                    None, None, hinst, None,
                )
            )
            if not main_hwnd:
                raise OSError(f"CreateWindowExW main failed (WinError {ctypes.get_last_error()})")
            u.SetPropW(main_hwnd, HARNESS_PROP_NAME, ctypes.c_void_p(HARNESS_PROP_VALUE))

            child1 = int(
                u.CreateWindowExW(
                    0, child_cls, "Child1", WS_CHILD | WS_VISIBLE | WS_BORDER,
                    20, 74, 200, 160, main_hwnd, None, hinst, None,
                )
            )
            child2 = int(
                u.CreateWindowExW(
                    0, child_cls, "Child2", WS_CHILD | WS_VISIBLE | WS_BORDER,
                    260, 74, 200, 160, main_hwnd, None, hinst, None,
                )
            )
            edit_hwnd = int(
                u.CreateWindowExW(
                    0, "EDIT", "", WS_CHILD | WS_VISIBLE | WS_BORDER | ES_AUTOHSCROLL,
                    20, 256, 440, 38, main_hwnd, None, hinst, None,
                )
            )

            # Non-allowlisted window spoofing the Mod Loader title without a trusted loader receipt.
            denied_hwnd = int(
                u.CreateWindowExW(
                    0, denied_cls, "Crusader Mod Loader",
                    WS_OVERLAPPEDWINDOW, 660, 120, 260, 140,
                    None, None, hinst, None,
                )
            )

            # Always-on-top unrelated overlay window created hidden; shown during occlusion regression.
            overlay_hwnd = int(
                u.CreateWindowExW(
                    WS_EX_TOPMOST | WS_EX_NOACTIVATE, overlay_cls, "Unrelated Topmost Overlay",
                    WS_OVERLAPPEDWINDOW, 180, 180, 220, 140,
                    None, None, hinst, None,
                )
            )

            state["allowlisted_hwnd"] = main_hwnd
            state["child1_hwnd"] = child1
            state["child2_hwnd"] = child2
            state["edit_hwnd"] = edit_hwnd
            state["denied_hwnd"] = denied_hwnd
            state["overlay_hwnd"] = overlay_hwnd

            u.ShowWindow(main_hwnd, SW_SHOWNOACTIVATE)
            u.UpdateWindow(main_hwnd)
            u.ShowWindow(denied_hwnd, SW_SHOWNOACTIVATE)
            u.UpdateWindow(denied_hwnd)
            ready.set()

            msg = wintypes.MSG()
            while u.GetMessageW(ctypes.byref(msg), None, 0, 0) > 0:
                u.TranslateMessage(ctypes.byref(msg))
                u.DispatchMessageW(ctypes.byref(msg))
        except Exception as exc:  # pragma: no cover - diagnostic capture
            state["error"] = repr(exc)
            ready.set()
        finally:
            for cls_name in (overlay_cls, denied_cls, child_cls, main_cls):
                u.UnregisterClassW(cls_name, hinst)

    thread = threading.Thread(target=_window_thread, daemon=True)
    thread.start()
    if not ready.wait(timeout=10.0):
        raise RuntimeError("Timed out starting native Win32 smoke windows")
    if state["error"]:
        raise RuntimeError(f"Native Win32 smoke setup failed: {state['error']}")

    report: dict[str, Any] = {}
    try:
        with McpStdioClient(server_args=["--screenshot-dir", str(out_dir)]) as client:
            init_resp = client.initialize()
            tools_resp = client.request("tools/list")
            tool_names = [t["name"] for t in tools_resp["result"]["tools"]]

            err, listed = client.call_tool("list_game_windows", {})
            assert not err, listed
            hwnds_listed = [w["hwnd"] for w in listed["windows"]]
            assert state["allowlisted_hwnd"] in hwnds_listed, (
                f"Allowlisted harness window missing from {hwnds_listed}"
            )
            assert state["denied_hwnd"] not in hwnds_listed, (
                "Spoofed 'Crusader Mod Loader' window leaked into list_game_windows!"
            )

            target_win = next(w for w in listed["windows"] if w["hwnd"] == state["allowlisted_hwnd"])
            window_id = target_win["window_id"]

            err, info = client.call_tool("get_window_info", {"window_id": window_id})
            assert not err and info["window"]["matched_rule"] == "test_harness", info

            # 1. Hard-rejection of spoofed non-allowlisted HWND across info, capture, and input.
            err_info, denied_info = client.call_tool("get_window_info", {"window_id": state["denied_hwnd"]})
            assert err_info and denied_info["error"]["code"] == "ALLOWLIST_DENIED", denied_info

            err_shot, denied_shot = client.call_tool("capture_screenshot", {"window_id": state["denied_hwnd"]})
            assert err_shot and denied_shot["error"]["code"] == "ALLOWLIST_DENIED", denied_shot

            err_click, denied_click = client.call_tool(
                "click",
                {"window_id": state["denied_hwnd"], "x": 10, "y": 10, "focus_policy": "background_message_only"},
            )
            assert err_click and denied_click["error"]["code"] == "ALLOWLIST_DENIED", denied_click

            # 2. Real native Win32 background click on Child 1 (center of Child 1 is client (120, 154)).
            err_bg_click, bg_click = client.call_tool(
                "click",
                {
                    "window_id": window_id,
                    "x": 120,
                    "y": 154,
                    "focus_policy": "background_message_only",
                },
            )
            assert not err_bg_click and bg_click["delivery_method"] == "background_post_message", bg_click

            # 3. Real native Win32 background drag starting in Child 1 (100, 140) and ending over Child 2 (360, 140).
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
                    "focus_policy": "background_message_only",
                },
            )
            assert not err_drag and bg_drag["delivery_method"] == "background_post_message", bg_drag

            # 4. Real native Win32 background key (F8) + supplementary Unicode text ('OK🏰').
            err_key, bg_key = client.call_tool(
                "press_key",
                {"window_id": window_id, "key": "F8", "focus_policy": "background_message_only"},
            )
            assert not err_key, bg_key

            sample_unicode = "OK\U0001F3F0"
            err_type, bg_type = client.call_tool(
                "type_text",
                {
                    "window_id": window_id,
                    "text": sample_unicode,
                    "interval_ms": 5,
                    "focus_policy": "background_message_only",
                },
            )
            assert not err_type and bg_type["characters_typed"] == len(sample_unicode), bg_type
            time.sleep(0.25)

            # Assert ACTUAL native Win32 control receipt!
            assert len(state["child1_downs"]) == 2, f"Expected click+drag down on Child 1, got {state['child1_downs']}"
            assert len(state["child1_ups"]) == 2, f"Expected click+drag release on Child 1, got {state['child1_ups']}"
            drag_moves_with_mk = [m for m in state["child1_moves"] if (m[2] & MK_LBUTTON) == MK_LBUTTON]
            assert len(drag_moves_with_mk) == 4, (
                f"Expected 4 WM_MOUSEMOVE events with MK_LBUTTON on Child 1, got {state['child1_moves']}"
            )
            assert state["child2_events"] == [], (
                f"Background drag leaked messages across child boundary into Child 2: {state['child2_events']}"
            )
            assert 0x77 in state["keys_vk"], f"Expected VK_F8 (0x77), got {state['keys_vk']}"
            assert state["edit_text"] == sample_unicode, (
                f"Expected Win32 EDIT control to receive exact UTF-16 '{sample_unicode!r}', got {state['edit_text']!r}"
            )

            # 5. Blocked OS-escape hotkey.
            err_hk, blocked_hk = client.call_tool(
                "hotkey",
                {"window_id": window_id, "keys": "Alt+Tab", "focus_policy": "background_message_only"},
            )
            assert err_hk and blocked_hk["error"]["code"] == "SHORTCUT_BLOCKED", blocked_hk

            # 6. Live always-on-top overlapping window occlusion regression!
            overlay_changed.clear()
            u.PostMessageW(state["allowlisted_hwnd"], WM_APP_SHOW_OVERLAY, 0, 0)
            assert overlay_changed.wait(timeout=3.0)
            time.sleep(0.15)

            # Window-scoped PrintWindow MUST still succeed and capture ONLY the allowlisted window (zero overlay).
            err_pw_occ, pw_occ_shot = client.call_tool(
                "capture_screenshot",
                {"window_id": window_id, "filename": "smoke_printwindow_under_overlay.png", "capture_mode": "print_window"},
            )
            assert not err_pw_occ, pw_occ_shot
            _, _, occ_rgb = decode_png_rgb(Path(pw_occ_shot["path"]).read_bytes())
            assert bytes((236, 72, 153)) not in occ_rgb, "Overlay pixels leaked into PrintWindow capture!"

            # Foreground BitBlt MUST fail closed with WINDOW_OCCLUDED when always-on-top overlay overlaps client!
            err_fg_occ, fg_occ_res = client.call_tool(
                "capture_screenshot",
                {
                    "window_id": window_id,
                    "filename": "smoke_should_fail_occluded.png",
                    "capture_mode": "foreground_bitblt",
                    "allow_foreground_fallback": True,
                },
            )
            assert err_fg_occ and fg_occ_res["error"]["code"] == "WINDOW_OCCLUDED", fg_occ_res
            assert not (out_dir / "smoke_should_fail_occluded.png").exists()

            overlay_changed.clear()
            u.PostMessageW(state["allowlisted_hwnd"], WM_APP_HIDE_OVERLAY, 0, 0)
            assert overlay_changed.wait(timeout=3.0)
            time.sleep(0.1)

            # 7. Capture clean full PNG and cropped PNG via non-intrusive PrintWindow.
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

            err_safety, safety_status = client.call_tool("get_safety_status", {})
            assert not err_safety and safety_status["safety"]["total_session_actions"] >= 4, safety_status

            report = {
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
                "denied_spoof_hwnd_hex": f"0x{state['denied_hwnd']:08X}",
                "allowlist_rejections_verified": {
                    "get_window_info": denied_info["error"]["code"],
                    "capture_screenshot": denied_shot["error"]["code"],
                    "click": denied_click["error"]["code"],
                },
                "blocked_hotkey_verified": blocked_hk["error"]["code"],
                "native_win32_background_verified": {
                    "child1_downs": len(state["child1_downs"]),
                    "child1_ups": len(state["child1_ups"]),
                    "child1_drag_moves_with_mk_lbutton": len(drag_moves_with_mk),
                    "child2_boundary_leaks": len(state["child2_events"]),
                    "keys_vk": list(state["keys_vk"]),
                    "unicode_edit_text": state["edit_text"],
                },
                "occlusion_regression_verified": {
                    "print_window_under_overlay_ok": not err_pw_occ,
                    "foreground_bitblt_under_overlay_error": fg_occ_res["error"]["code"],
                },
                "safety_actions_recorded": safety_status["safety"]["total_session_actions"],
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
    finally:
        if state["allowlisted_hwnd"]:
            u.PostMessageW(state["allowlisted_hwnd"], WM_APP_QUIT, 0, 0)
        thread.join(timeout=5.0)

    return report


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
        report = run_live_smoke(args.screenshot_dir)
        print(json.dumps(report, indent=2))
        return 0
    if args.command == "tools":
        with McpStdioClient(framing=args.framing) as client:
            client.initialize()
            resp = client.request("tools/list")
            print(json.dumps(resp["result"], indent=2))
        return 0
    if args.command == "call":
        server_args = ["--screenshot-dir", str(args.screenshot_dir)] if args.screenshot_dir else []
        with McpStdioClient(server_args=server_args) as client:
            client.initialize()
            is_err, payload = client.call_tool(args.tool_name, json.loads(args.arguments_json))
            print(json.dumps(payload, indent=2))
            return 1 if is_err else 0
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
