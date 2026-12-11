"""Win32 ctypes backend and WindowBackend protocol for CrusaderGuiMcp."""
from __future__ import annotations

import ctypes
from ctypes import wintypes
import os
from pathlib import Path
import time
from typing import Callable, Protocol, runtime_checkable

from .allowlist import HARNESS_PROP_NAME, HARNESS_PROP_VALUE
from .coordinates import screen_to_virtual_desktop_abs
from .errors import CaptureError, WindowNotFoundError
from .keys import KeySpec
from .models import (
    CapturedFrame,
    CaptureMode,
    MonitorInfo,
    MouseButton,
    ProcessIdentity,
    RawWindowRecord,
    Rect,
)
from .png_codec import bgra_to_rgb, is_blank_black_rgb


@runtime_checkable
class WindowBackend(Protocol):
    """Abstract OS backend so service logic can be tested without launching real games."""

    def enumerate_windows(self) -> list[RawWindowRecord]: ...

    def get_window_record(self, hwnd: int) -> RawWindowRecord | None: ...

    def get_process_identity(self, pid: int) -> ProcessIdentity | None: ...

    def get_foreground_hwnd(self) -> int: ...

    def activate_window(self, hwnd: int, timeout_ms: int = 500) -> bool: ...

    def get_root_hwnd_at_point(self, screen_x: int, screen_y: int) -> int: ...

    def find_occluding_window(self, hwnd: int, target_rect: Rect) -> tuple[int, Rect] | None: ...

    def get_virtual_screen_rect(self) -> Rect: ...

    def capture_window(
        self,
        record: RawWindowRecord,
        *,
        mode: CaptureMode,
        allow_foreground_fallback: bool,
        on_before_activate: Callable[[], None] | None = None,
    ) -> CapturedFrame: ...

    def send_mouse_move(self, screen_x: int, screen_y: int) -> None: ...

    def send_mouse_button(self, button: MouseButton, *, down: bool) -> None: ...

    def send_mouse_move_and_button(
        self, screen_x: int, screen_y: int, button: MouseButton, *, down: bool
    ) -> None: ...

    def send_mouse_wheel(self, delta_detents: int, *, horizontal: bool = False) -> None: ...

    def send_mouse_move_and_wheel(
        self, screen_x: int, screen_y: int, delta_detents: int, *, horizontal: bool = False
    ) -> None: ...

    def send_key(self, key: KeySpec, *, down: bool) -> None: ...

    def send_unicode_char(self, ch: str) -> None: ...

    def resolve_background_target(self, hwnd: int, client_x: int, client_y: int) -> int: ...

    def post_mouse_move(
        self,
        hwnd: int,
        client_x: int,
        client_y: int,
        *,
        held_button: MouseButton | None = None,
        target_hwnd: int | None = None,
    ) -> None: ...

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
    ) -> None: ...

    def post_mouse_wheel(
        self,
        hwnd: int,
        screen_x: int,
        screen_y: int,
        delta_detents: int,
        *,
        horizontal: bool = False,
    ) -> None: ...

    def post_key(self, hwnd: int, key: KeySpec, *, down: bool) -> None: ...

    def post_char(self, hwnd: int, ch: str) -> None: ...

    def supports_wgc(self) -> bool: ...


# ---------------------------------------------------------------------------
# Win32 constants & ctypes structures (64-bit safe)
# ---------------------------------------------------------------------------

ULONG_PTR = ctypes.c_size_t
LRESULT = ctypes.c_ssize_t

# DPI awareness
DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = ctypes.c_void_p(-4)
PROCESS_PER_MONITOR_DPI_AWARE = 2
MDT_EFFECTIVE_DPI = 0

# Window / monitor / Z-order flags
MONITOR_DEFAULTTONEAREST = 2
MONITORINFOF_PRIMARY = 1
GA_ROOT = 2
GW_HWNDPREV = 3
GWL_EXSTYLE = -20
WS_EX_TOPMOST = 0x00000008
WS_EX_LAYERED = 0x00080000
LWA_ALPHA = 0x00000002
PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
DWMWA_EXTENDED_FRAME_BOUNDS = 9
DWMWA_CLOAKED = 14
CWP_SKIPINVISIBLE = 0x0001
CWP_SKIPDISABLED = 0x0002
CWP_SKIPTRANSPARENT = 0x0004

# System metrics for virtual desktop
SM_XVIRTUALSCREEN = 76
SM_YVIRTUALSCREEN = 77
SM_CXVIRTUALSCREEN = 78
SM_CYVIRTUALSCREEN = 79

# GDI / PrintWindow flags
PW_CLIENTONLY = 0x00000001
PW_RENDERFULLCONTENT = 0x00000002
SRCCOPY = 0x00CC0020
BI_RGB = 0
DIB_RGB_COLORS = 0

# SendInput constants
INPUT_MOUSE = 0
INPUT_KEYBOARD = 1
MOUSEEVENTF_MOVE = 0x0001
MOUSEEVENTF_LEFTDOWN = 0x0002
MOUSEEVENTF_LEFTUP = 0x0004
MOUSEEVENTF_RIGHTDOWN = 0x0008
MOUSEEVENTF_RIGHTUP = 0x0010
MOUSEEVENTF_MIDDLEDOWN = 0x0020
MOUSEEVENTF_MIDDLEUP = 0x0040
MOUSEEVENTF_WHEEL = 0x0800
MOUSEEVENTF_HWHEEL = 0x1000
MOUSEEVENTF_VIRTUALDESK = 0x4000
MOUSEEVENTF_ABSOLUTE = 0x8000
WHEEL_DELTA = 120

KEYEVENTF_EXTENDEDKEY = 0x0001
KEYEVENTF_KEYUP = 0x0002
KEYEVENTF_UNICODE = 0x0004
MAPVK_VK_TO_VSC = 0

# Window messages for background_message_only
WM_KEYDOWN = 0x0100
WM_KEYUP = 0x0101
WM_CHAR = 0x0102
WM_SYSKEYDOWN = 0x0104
WM_SYSKEYUP = 0x0105
WM_MOUSEMOVE = 0x0200
WM_LBUTTONDOWN = 0x0201
WM_LBUTTONUP = 0x0202
WM_LBUTTONDBLCLK = 0x0203
WM_RBUTTONDOWN = 0x0204
WM_RBUTTONUP = 0x0205
WM_RBUTTONDBLCLK = 0x0206
WM_MBUTTONDOWN = 0x0207
WM_MBUTTONUP = 0x0208
WM_MBUTTONDBLCLK = 0x0209
WM_MOUSEWHEEL = 0x020A
WM_MOUSEHWHEEL = 0x020E

MK_LBUTTON = 0x0001
MK_RBUTTON = 0x0002
MK_MBUTTON = 0x0010

_BUTTON_MK_FLAG: dict[MouseButton, int] = {
    MouseButton.LEFT: MK_LBUTTON,
    MouseButton.RIGHT: MK_RBUTTON,
    MouseButton.MIDDLE: MK_MBUTTON,
}


class FILETIME(ctypes.Structure):
    _fields_ = [
        ("dwLowDateTime", wintypes.DWORD),
        ("dwHighDateTime", wintypes.DWORD),
    ]


class MONITORINFOEXW(ctypes.Structure):
    _fields_ = [
        ("cbSize", wintypes.DWORD),
        ("rcMonitor", wintypes.RECT),
        ("rcWork", wintypes.RECT),
        ("dwFlags", wintypes.DWORD),
        ("szDevice", wintypes.WCHAR * 32),
    ]


class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [
        ("biSize", wintypes.DWORD),
        ("biWidth", wintypes.LONG),
        ("biHeight", wintypes.LONG),
        ("biPlanes", wintypes.WORD),
        ("biBitCount", wintypes.WORD),
        ("biCompression", wintypes.DWORD),
        ("biSizeImage", wintypes.DWORD),
        ("biXPelsPerMeter", wintypes.LONG),
        ("biYPelsPerMeter", wintypes.LONG),
        ("biClrUsed", wintypes.DWORD),
        ("biClrImportant", wintypes.DWORD),
    ]


class RGBQUAD(ctypes.Structure):
    _fields_ = [
        ("rgbBlue", ctypes.c_ubyte),
        ("rgbGreen", ctypes.c_ubyte),
        ("rgbRed", ctypes.c_ubyte),
        ("rgbReserved", ctypes.c_ubyte),
    ]


class BITMAPINFO(ctypes.Structure):
    _fields_ = [
        ("bmiHeader", BITMAPINFOHEADER),
        ("bmiColors", RGBQUAD * 1),
    ]


class MOUSEINPUT(ctypes.Structure):
    _fields_ = [
        ("dx", wintypes.LONG),
        ("dy", wintypes.LONG),
        ("mouseData", wintypes.DWORD),
        ("dwFlags", wintypes.DWORD),
        ("time", wintypes.DWORD),
        ("dwExtraInfo", ULONG_PTR),
    ]


class KEYBDINPUT(ctypes.Structure):
    _fields_ = [
        ("wVk", wintypes.WORD),
        ("wScan", wintypes.WORD),
        ("dwFlags", wintypes.DWORD),
        ("time", wintypes.DWORD),
        ("dwExtraInfo", ULONG_PTR),
    ]


class HARDWAREINPUT(ctypes.Structure):
    _fields_ = [
        ("uMsg", wintypes.DWORD),
        ("wParamL", wintypes.WORD),
        ("wParamH", wintypes.WORD),
    ]


class _INPUT_UNION(ctypes.Union):
    _fields_ = [
        ("mi", MOUSEINPUT),
        ("ki", KEYBDINPUT),
        ("hi", HARDWAREINPUT),
    ]


class INPUT(ctypes.Structure):
    _anonymous_ = ("_u",)
    _fields_ = [
        ("type", wintypes.DWORD),
        ("_u", _INPUT_UNION),
    ]


def _make_lparam_xy(x: int, y: int) -> int:
    return ((y & 0xFFFF) << 16) | (x & 0xFFFF)


def _crop_bgra(bgra: bytes, src_w: int, src_h: int, x: int, y: int, w: int, h: int) -> bytes:
    if x < 0 or y < 0 or w <= 0 or h <= 0 or x + w > src_w or y + h > src_h:
        raise CaptureError(
            f"Client offset ({x},{y},{w}x{h}) out of window capture bounds ({src_w}x{src_h})"
        )
    stride = src_w * 4
    row_start = x * 4
    row_len = w * 4
    mv = memoryview(bgra)
    return b"".join(
        mv[row * stride + row_start : row * stride + row_start + row_len]
        for row in range(y, y + h)
    )


class Win32WindowBackend:
    """Real Windows ctypes backend with Per-Monitor V2 DPI awareness."""

    def __init__(self, *, init_dpi_awareness: bool = True) -> None:
        if os.name != "nt":
            raise RuntimeError("Win32WindowBackend is only supported on Windows.")

        self._user32 = ctypes.WinDLL("user32", use_last_error=True)
        self._gdi32 = ctypes.WinDLL("gdi32", use_last_error=True)
        self._kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        try:
            self._shcore = ctypes.WinDLL("shcore", use_last_error=True)
        except OSError:
            self._shcore = None
        try:
            self._dwmapi = ctypes.WinDLL("dwmapi", use_last_error=True)
        except OSError:
            self._dwmapi = None

        self._configure_signatures()
        if init_dpi_awareness:
            self._enable_dpi_awareness()

    def _configure_signatures(self) -> None:
        u = self._user32
        g = self._gdi32
        k = self._kernel32

        self._enum_proc_type = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)

        u.EnumWindows.argtypes = [self._enum_proc_type, wintypes.LPARAM]
        u.EnumWindows.restype = wintypes.BOOL
        u.IsWindow.argtypes = [wintypes.HWND]
        u.IsWindow.restype = wintypes.BOOL
        u.IsWindowVisible.argtypes = [wintypes.HWND]
        u.IsWindowVisible.restype = wintypes.BOOL
        u.IsIconic.argtypes = [wintypes.HWND]
        u.IsIconic.restype = wintypes.BOOL
        u.IsZoomed.argtypes = [wintypes.HWND]
        u.IsZoomed.restype = wintypes.BOOL
        u.GetForegroundWindow.argtypes = []
        u.GetForegroundWindow.restype = wintypes.HWND
        u.SetForegroundWindow.argtypes = [wintypes.HWND]
        u.SetForegroundWindow.restype = wintypes.BOOL
        u.GetWindow.argtypes = [wintypes.HWND, wintypes.UINT]
        u.GetWindow.restype = wintypes.HWND
        u.GetWindowLongW.argtypes = [wintypes.HWND, ctypes.c_int]
        u.GetWindowLongW.restype = wintypes.LONG
        u.GetLayeredWindowAttributes.argtypes = [
            wintypes.HWND,
            ctypes.POINTER(wintypes.COLORREF),
            ctypes.POINTER(ctypes.c_ubyte),
            ctypes.POINTER(wintypes.DWORD),
        ]
        u.GetLayeredWindowAttributes.restype = wintypes.BOOL
        u.GetPropW.argtypes = [wintypes.HWND, wintypes.LPCWSTR]
        u.GetPropW.restype = wintypes.HANDLE
        u.GetWindowTextLengthW.argtypes = [wintypes.HWND]
        u.GetWindowTextLengthW.restype = ctypes.c_int
        u.GetWindowTextW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
        u.GetWindowTextW.restype = ctypes.c_int
        u.GetClassNameW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
        u.GetClassNameW.restype = ctypes.c_int
        u.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
        u.GetWindowThreadProcessId.restype = wintypes.DWORD
        u.GetWindowRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
        u.GetWindowRect.restype = wintypes.BOOL
        u.GetClientRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
        u.GetClientRect.restype = wintypes.BOOL
        u.ClientToScreen.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.POINT)]
        u.ClientToScreen.restype = wintypes.BOOL
        u.MonitorFromWindow.argtypes = [wintypes.HWND, wintypes.DWORD]
        u.MonitorFromWindow.restype = wintypes.HMONITOR
        u.GetMonitorInfoW.argtypes = [wintypes.HMONITOR, ctypes.POINTER(MONITORINFOEXW)]
        u.GetMonitorInfoW.restype = wintypes.BOOL
        u.GetSystemMetrics.argtypes = [ctypes.c_int]
        u.GetSystemMetrics.restype = ctypes.c_int
        u.WindowFromPoint.argtypes = [wintypes.POINT]
        u.WindowFromPoint.restype = wintypes.HWND
        u.GetAncestor.argtypes = [wintypes.HWND, wintypes.UINT]
        u.GetAncestor.restype = wintypes.HWND
        u.ChildWindowFromPointEx.argtypes = [wintypes.HWND, wintypes.POINT, wintypes.UINT]
        u.ChildWindowFromPointEx.restype = wintypes.HWND
        u.MapWindowPoints.argtypes = [
            wintypes.HWND,
            wintypes.HWND,
            ctypes.POINTER(wintypes.POINT),
            wintypes.UINT,
        ]
        u.MapWindowPoints.restype = ctypes.c_int
        u.GetDC.argtypes = [wintypes.HWND]
        u.GetDC.restype = wintypes.HDC
        u.ReleaseDC.argtypes = [wintypes.HWND, wintypes.HDC]
        u.ReleaseDC.restype = ctypes.c_int
        u.PrintWindow.argtypes = [wintypes.HWND, wintypes.HDC, wintypes.UINT]
        u.PrintWindow.restype = wintypes.BOOL
        u.SendInput.argtypes = [wintypes.UINT, ctypes.POINTER(INPUT), ctypes.c_int]
        u.SendInput.restype = wintypes.UINT
        u.PostMessageW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
        u.PostMessageW.restype = wintypes.BOOL
        u.MapVirtualKeyW.argtypes = [wintypes.UINT, wintypes.UINT]
        u.MapVirtualKeyW.restype = wintypes.UINT

        if hasattr(u, "GetDpiForWindow"):
            u.GetDpiForWindow.argtypes = [wintypes.HWND]
            u.GetDpiForWindow.restype = wintypes.UINT
        if hasattr(u, "SetProcessDpiAwarenessContext"):
            u.SetProcessDpiAwarenessContext.argtypes = [ctypes.c_void_p]
            u.SetProcessDpiAwarenessContext.restype = wintypes.BOOL
        if hasattr(u, "SetProcessDPIAware"):
            u.SetProcessDPIAware.argtypes = []
            u.SetProcessDPIAware.restype = wintypes.BOOL

        g.CreateCompatibleDC.argtypes = [wintypes.HDC]
        g.CreateCompatibleDC.restype = wintypes.HDC
        g.CreateCompatibleBitmap.argtypes = [wintypes.HDC, ctypes.c_int, ctypes.c_int]
        g.CreateCompatibleBitmap.restype = wintypes.HBITMAP
        g.SelectObject.argtypes = [wintypes.HDC, wintypes.HGDIOBJ]
        g.SelectObject.restype = wintypes.HGDIOBJ
        g.BitBlt.argtypes = [
            wintypes.HDC,
            ctypes.c_int,
            ctypes.c_int,
            ctypes.c_int,
            ctypes.c_int,
            wintypes.HDC,
            ctypes.c_int,
            ctypes.c_int,
            wintypes.DWORD,
        ]
        g.BitBlt.restype = wintypes.BOOL
        g.GetDIBits.argtypes = [
            wintypes.HDC,
            wintypes.HBITMAP,
            wintypes.UINT,
            wintypes.UINT,
            ctypes.c_void_p,
            ctypes.POINTER(BITMAPINFO),
            wintypes.UINT,
        ]
        g.GetDIBits.restype = ctypes.c_int
        g.DeleteObject.argtypes = [wintypes.HGDIOBJ]
        g.DeleteObject.restype = wintypes.BOOL
        g.DeleteDC.argtypes = [wintypes.HDC]
        g.DeleteDC.restype = wintypes.BOOL

        k.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
        k.OpenProcess.restype = wintypes.HANDLE
        k.QueryFullProcessImageNameW.argtypes = [
            wintypes.HANDLE,
            wintypes.DWORD,
            wintypes.LPWSTR,
            ctypes.POINTER(wintypes.DWORD),
        ]
        k.QueryFullProcessImageNameW.restype = wintypes.BOOL
        k.GetProcessTimes.argtypes = [
            wintypes.HANDLE,
            ctypes.POINTER(FILETIME),
            ctypes.POINTER(FILETIME),
            ctypes.POINTER(FILETIME),
            ctypes.POINTER(FILETIME),
        ]
        k.GetProcessTimes.restype = wintypes.BOOL
        k.CloseHandle.argtypes = [wintypes.HANDLE]
        k.CloseHandle.restype = wintypes.BOOL

        if self._shcore is not None:
            if hasattr(self._shcore, "SetProcessDpiAwareness"):
                self._shcore.SetProcessDpiAwareness.argtypes = [ctypes.c_int]
                self._shcore.SetProcessDpiAwareness.restype = ctypes.c_long
            if hasattr(self._shcore, "GetDpiForMonitor"):
                self._shcore.GetDpiForMonitor.argtypes = [
                    wintypes.HMONITOR,
                    ctypes.c_int,
                    ctypes.POINTER(wintypes.UINT),
                    ctypes.POINTER(wintypes.UINT),
                ]
                self._shcore.GetDpiForMonitor.restype = ctypes.c_long

        if self._dwmapi is not None and hasattr(self._dwmapi, "DwmGetWindowAttribute"):
            self._dwmapi.DwmGetWindowAttribute.argtypes = [
                wintypes.HWND,
                wintypes.DWORD,
                ctypes.c_void_p,
                wintypes.DWORD,
            ]
            self._dwmapi.DwmGetWindowAttribute.restype = ctypes.c_long

    def _enable_dpi_awareness(self) -> None:
        try:
            if hasattr(self._user32, "SetProcessDpiAwarenessContext"):
                if self._user32.SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2):
                    return
        except OSError:
            pass
        try:
            if self._shcore is not None and hasattr(self._shcore, "SetProcessDpiAwareness"):
                self._shcore.SetProcessDpiAwareness(PROCESS_PER_MONITOR_DPI_AWARE)
                return
        except OSError:
            pass
        try:
            if hasattr(self._user32, "SetProcessDPIAware"):
                self._user32.SetProcessDPIAware()
        except OSError:
            pass

    def get_process_identity(self, pid: int) -> ProcessIdentity | None:
        if pid <= 0:
            return None
        handle = self._kernel32.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
        if not handle:
            return None
        try:
            size = wintypes.DWORD(1024)
            buf = ctypes.create_unicode_buffer(size.value)
            path = ""
            if self._kernel32.QueryFullProcessImageNameW(handle, 0, buf, ctypes.byref(size)):
                path = buf.value
            created, exited, kernel, user = FILETIME(), FILETIME(), FILETIME(), FILETIME()
            creation_time = 0
            if self._kernel32.GetProcessTimes(
                handle,
                ctypes.byref(created),
                ctypes.byref(exited),
                ctypes.byref(kernel),
                ctypes.byref(user),
            ):
                creation_time = (int(created.dwHighDateTime) << 32) | int(created.dwLowDateTime)
            if not path and creation_time <= 0:
                return None
            return ProcessIdentity(pid=pid, process_path=path, creation_time=creation_time)
        finally:
            self._kernel32.CloseHandle(handle)

    def _is_cloaked(self, hwnd: int) -> bool:
        if self._dwmapi is None or not hasattr(self._dwmapi, "DwmGetWindowAttribute"):
            return False
        cloaked = wintypes.DWORD(0)
        hr = self._dwmapi.DwmGetWindowAttribute(
            hwnd, DWMWA_CLOAKED, ctypes.byref(cloaked), ctypes.sizeof(cloaked)
        )
        return hr == 0 and cloaked.value != 0

    def _get_visual_frame_rect(self, hwnd: int) -> Rect:
        if self._dwmapi is not None and hasattr(self._dwmapi, "DwmGetWindowAttribute"):
            rc = wintypes.RECT()
            hr = self._dwmapi.DwmGetWindowAttribute(
                hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, ctypes.byref(rc), ctypes.sizeof(rc)
            )
            if hr == 0 and rc.right > rc.left and rc.bottom > rc.top:
                return Rect(rc.left, rc.top, rc.right, rc.bottom)
        rc = wintypes.RECT()
        self._user32.GetWindowRect(hwnd, ctypes.byref(rc))
        return Rect(rc.left, rc.top, rc.right, rc.bottom)

    def _is_fully_transparent_layered(self, hwnd: int) -> bool:
        exstyle = int(self._user32.GetWindowLongW(hwnd, GWL_EXSTYLE))
        if not (exstyle & WS_EX_LAYERED):
            return False
        cr = wintypes.COLORREF(0)
        alpha = ctypes.c_ubyte(255)
        flags = wintypes.DWORD(0)
        if self._user32.GetLayeredWindowAttributes(
            hwnd, ctypes.byref(cr), ctypes.byref(alpha), ctypes.byref(flags)
        ):
            if (flags.value & LWA_ALPHA) and alpha.value == 0:
                return True
        return False

    def find_occluding_window(
        self, hwnd: int, target_rect: Rect, *, topmost_only: bool = False
    ) -> tuple[int, Rect] | None:
        """Walk Z-order above hwnd (including WS_EX_TOPMOST) and return any visible overlapping window."""
        if target_rect.width <= 0 or target_rect.height <= 0:
            return None
        cur = int(self._user32.GetWindow(hwnd, GW_HWNDPREV) or 0)
        visited: set[int] = {int(hwnd)}
        steps = 0
        while cur and cur not in visited and steps < 4096:
            visited.add(cur)
            steps += 1
            if (
                self._user32.IsWindowVisible(cur)
                and not self._user32.IsIconic(cur)
                and not self._is_cloaked(cur)
                and not self._is_fully_transparent_layered(cur)
            ):
                if topmost_only:
                    exstyle = int(self._user32.GetWindowLongW(cur, GWL_EXSTYLE))
                    if not (exstyle & WS_EX_TOPMOST):
                        cur = int(self._user32.GetWindow(cur, GW_HWNDPREV) or 0)
                        continue
                other_rect = self._get_visual_frame_rect(cur)
                overlap = target_rect.intersect(other_rect)
                if overlap is not None:
                    return cur, overlap
            cur = int(self._user32.GetWindow(cur, GW_HWNDPREV) or 0)
        return None

    def _get_monitor_info(self, hwnd: int, fallback_dpi: int) -> MonitorInfo | None:
        hmon = self._user32.MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST)
        if not hmon:
            return None
        info = MONITORINFOEXW()
        info.cbSize = ctypes.sizeof(MONITORINFOEXW)
        if not self._user32.GetMonitorInfoW(hmon, ctypes.byref(info)):
            return None
        dpi = fallback_dpi
        if self._shcore is not None and hasattr(self._shcore, "GetDpiForMonitor"):
            dpi_x = wintypes.UINT(0)
            dpi_y = wintypes.UINT(0)
            hr = self._shcore.GetDpiForMonitor(hmon, MDT_EFFECTIVE_DPI, ctypes.byref(dpi_x), ctypes.byref(dpi_y))
            if hr == 0 and dpi_x.value > 0:
                dpi = int(dpi_x.value)
        return MonitorInfo(
            handle=int(hmon),
            device_name=info.szDevice,
            is_primary=bool(info.dwFlags & MONITORINFOF_PRIMARY),
            monitor_area=Rect(
                info.rcMonitor.left, info.rcMonitor.top, info.rcMonitor.right, info.rcMonitor.bottom
            ),
            work_area=Rect(
                info.rcWork.left, info.rcWork.top, info.rcWork.right, info.rcWork.bottom
            ),
            dpi=dpi if dpi > 0 else 96,
        )

    def get_window_record(self, hwnd: int) -> RawWindowRecord | None:
        if hwnd <= 0 or not self._user32.IsWindow(hwnd):
            return None

        length = self._user32.GetWindowTextLengthW(hwnd)
        title = ""
        if length > 0:
            buf = ctypes.create_unicode_buffer(length + 1)
            self._user32.GetWindowTextW(hwnd, buf, length + 1)
            title = buf.value

        cls_buf = ctypes.create_unicode_buffer(256)
        cls_len = self._user32.GetClassNameW(hwnd, cls_buf, 256)
        class_name = cls_buf.value if cls_len > 0 else ""

        pid_dword = wintypes.DWORD(0)
        self._user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid_dword))
        pid = int(pid_dword.value)
        proc_id = self.get_process_identity(pid)
        process_path = proc_id.process_path if proc_id is not None else ""
        process_name = Path(process_path).name if process_path else ""
        process_creation_time = proc_id.creation_time if proc_id is not None else 0

        prop_val = int(self._user32.GetPropW(hwnd, HARNESS_PROP_NAME) or 0)
        has_harness_marker = prop_val == HARNESS_PROP_VALUE

        win_rc = wintypes.RECT()
        self._user32.GetWindowRect(hwnd, ctypes.byref(win_rc))
        window_rect = Rect(win_rc.left, win_rc.top, win_rc.right, win_rc.bottom)

        cli_rc = wintypes.RECT()
        self._user32.GetClientRect(hwnd, ctypes.byref(cli_rc))
        top_left = wintypes.POINT(cli_rc.left, cli_rc.top)
        bot_right = wintypes.POINT(cli_rc.right, cli_rc.bottom)
        self._user32.ClientToScreen(hwnd, ctypes.byref(top_left))
        self._user32.ClientToScreen(hwnd, ctypes.byref(bot_right))
        client_rect = Rect(top_left.x, top_left.y, bot_right.x, bot_right.y)

        dpi = 96
        if hasattr(self._user32, "GetDpiForWindow"):
            got_dpi = int(self._user32.GetDpiForWindow(hwnd))
            if got_dpi > 0:
                dpi = got_dpi

        is_visible = bool(self._user32.IsWindowVisible(hwnd)) and not self._is_cloaked(hwnd)
        is_minimized = bool(self._user32.IsIconic(hwnd))
        is_maximized = bool(self._user32.IsZoomed(hwnd))
        fg = int(self._user32.GetForegroundWindow() or 0)
        monitor = self._get_monitor_info(hwnd, dpi)

        return RawWindowRecord(
            hwnd=int(hwnd),
            pid=pid,
            process_name=process_name,
            title=title,
            class_name=class_name,
            window_rect=window_rect,
            client_rect=client_rect,
            dpi=dpi,
            is_visible=is_visible,
            is_minimized=is_minimized,
            is_maximized=is_maximized,
            is_foreground=(fg == int(hwnd)),
            monitor=monitor,
            process_path=process_path,
            process_creation_time=process_creation_time,
            has_harness_marker=has_harness_marker,
        )

    def enumerate_windows(self) -> list[RawWindowRecord]:
        hwnds: list[int] = []

        @self._enum_proc_type
        def _callback(hwnd: int, _lparam: int) -> bool:
            if hwnd:
                hwnds.append(int(hwnd))
            return True

        self._user32.EnumWindows(_callback, 0)
        records: list[RawWindowRecord] = []
        for hwnd in hwnds:
            rec = self.get_window_record(hwnd)
            if rec is not None:
                records.append(rec)
        return records

    def get_foreground_hwnd(self) -> int:
        return int(self._user32.GetForegroundWindow() or 0)

    def activate_window(self, hwnd: int, timeout_ms: int = 500) -> bool:
        if not self._user32.IsWindow(hwnd):
            raise WindowNotFoundError(f"Window 0x{hwnd:08X} no longer exists")
        self._user32.SetForegroundWindow(hwnd)
        deadline = time.monotonic() + max(0, timeout_ms) / 1000.0
        while True:
            if self.get_foreground_hwnd() == hwnd:
                return True
            if time.monotonic() >= deadline:
                return False
            time.sleep(0.015)

    def get_root_hwnd_at_point(self, screen_x: int, screen_y: int) -> int:
        hit = int(self._user32.WindowFromPoint(wintypes.POINT(screen_x, screen_y)) or 0)
        if not hit:
            return 0
        root = int(self._user32.GetAncestor(hit, GA_ROOT) or 0)
        return root or hit

    def get_virtual_screen_rect(self) -> Rect:
        left = int(self._user32.GetSystemMetrics(SM_XVIRTUALSCREEN))
        top = int(self._user32.GetSystemMetrics(SM_YVIRTUALSCREEN))
        width = int(self._user32.GetSystemMetrics(SM_CXVIRTUALSCREEN))
        height = int(self._user32.GetSystemMetrics(SM_CYVIRTUALSCREEN))
        return Rect(left, top, left + max(1, width), top + max(1, height))

    def supports_wgc(self) -> bool:
        return False

    def _capture_with_dib(self, width: int, height: int, draw_fn) -> bytes | None:
        screen_dc = self._user32.GetDC(0)
        if not screen_dc:
            return None
        mem_dc = None
        hbitmap = None
        try:
            mem_dc = self._gdi32.CreateCompatibleDC(screen_dc)
            if not mem_dc:
                return None
            hbitmap = self._gdi32.CreateCompatibleBitmap(screen_dc, width, height)
            if not hbitmap:
                return None
            old_obj = self._gdi32.SelectObject(mem_dc, hbitmap)
            try:
                ok = draw_fn(screen_dc, mem_dc)
            finally:
                # MSDN requires deselecting hbitmap from DC before GetDIBits.
                self._gdi32.SelectObject(mem_dc, old_obj)
            if not ok:
                return None

            bmi = BITMAPINFO()
            bmi.bmiHeader.biSize = ctypes.sizeof(BITMAPINFOHEADER)
            bmi.bmiHeader.biWidth = width
            bmi.bmiHeader.biHeight = -height  # top-down DIB
            bmi.bmiHeader.biPlanes = 1
            bmi.bmiHeader.biBitCount = 32
            bmi.bmiHeader.biCompression = BI_RGB

            buf = (ctypes.c_ubyte * (width * height * 4))()
            lines = self._gdi32.GetDIBits(
                mem_dc, hbitmap, 0, height, buf, ctypes.byref(bmi), DIB_RGB_COLORS
            )
            if lines != height:
                return None
            return bytes(buf)
        finally:
            if hbitmap:
                self._gdi32.DeleteObject(hbitmap)
            if mem_dc:
                self._gdi32.DeleteDC(mem_dc)
            self._user32.ReleaseDC(0, screen_dc)

    def _try_print_window_client(self, record: RawWindowRecord) -> bytes | None:
        w, h = record.client_rect.width, record.client_rect.height
        return self._capture_with_dib(
            w,
            h,
            lambda _sdc, mdc: bool(
                self._user32.PrintWindow(record.hwnd, mdc, PW_CLIENTONLY | PW_RENDERFULLCONTENT)
            ),
        )

    def _try_print_window_full(self, record: RawWindowRecord) -> bytes | None:
        ww, wh = record.window_rect.width, record.window_rect.height
        cw, ch = record.client_rect.width, record.client_rect.height
        if ww <= 0 or wh <= 0 or cw <= 0 or ch <= 0:
            return None
        full = self._capture_with_dib(
            ww,
            wh,
            lambda _sdc, mdc: bool(self._user32.PrintWindow(record.hwnd, mdc, PW_RENDERFULLCONTENT)),
        )
        if full is None:
            return None
        ox = record.client_rect.left - record.window_rect.left
        oy = record.client_rect.top - record.window_rect.top
        if ox < 0 or oy < 0 or ox + cw > ww or oy + ch > wh:
            return None
        return _crop_bgra(full, ww, wh, ox, oy, cw, ch)

    def _try_isolated_foreground_bitblt(self, hwnd: int, *, focus_changed: bool) -> CapturedFrame:
        """Capture foreground client rect only if live geometry is stable and completely unobstructed."""
        before = self.get_window_record(hwnd)
        if before is None or not before.is_visible or before.is_minimized:
            raise CaptureError(
                f"Window 0x{hwnd:08X} became unavailable before foreground capture.",
                code="WINDOW_GEOMETRY_CHANGED",
            )
        if self.get_foreground_hwnd() != hwnd:
            raise CaptureError(
                f"Window 0x{hwnd:08X} is not foreground; refusing desktop BitBlt.",
                details={"foreground_required": True, "is_foreground": False},
            )
        c = before.client_rect
        if c.width <= 0 or c.height <= 0:
            raise CaptureError(f"Window client area is empty ({c.width}x{c.height})")

        occ_before = self.find_occluding_window(hwnd, c)
        if occ_before is not None:
            occ_hwnd, overlap = occ_before
            raise CaptureError(
                f"Foreground capture blocked: allowlisted window 0x{hwnd:08X} is occluded by "
                f"overlapping window 0x{occ_hwnd:08X}. Refusing to capture unrelated desktop pixels.",
                code="WINDOW_OCCLUDED",
                details={
                    "occluding_hwnd_hex": f"0x{occ_hwnd:08X}",
                    "overlap_rect": overlap.to_dict(),
                },
            )

        bgra = self._capture_with_dib(
            c.width,
            c.height,
            lambda sdc, mdc: bool(
                self._gdi32.BitBlt(mdc, 0, 0, c.width, c.height, sdc, c.left, c.top, SRCCOPY)
            ),
        )
        if bgra is None:
            raise CaptureError("Foreground BitBlt capture failed.")

        # Post-capture verification: discard pixels if window moved, resized, lost focus, or became occluded.
        after = self.get_window_record(hwnd)
        if (
            after is None
            or not after.is_visible
            or after.is_minimized
            or after.client_rect != c
            or self.get_foreground_hwnd() != hwnd
        ):
            raise CaptureError(
                f"Window 0x{hwnd:08X} moved, resized, or lost focus during foreground capture; discarded frame.",
                code="WINDOW_GEOMETRY_CHANGED",
            )
        occ_after = self.find_occluding_window(hwnd, after.client_rect)
        if occ_after is not None:
            occ_hwnd, overlap = occ_after
            raise CaptureError(
                f"An overlapping window (0x{occ_hwnd:08X}) appeared over 0x{hwnd:08X} during capture; discarded frame.",
                code="WINDOW_OCCLUDED",
                details={
                    "occluding_hwnd_hex": f"0x{occ_hwnd:08X}",
                    "overlap_rect": overlap.to_dict(),
                },
            )

        return CapturedFrame(
            width=c.width,
            height=c.height,
            bgra=bgra,
            method="foreground_bitblt",
            foreground_required=True,
            focus_changed=focus_changed,
        )

    def capture_window(
        self,
        record: RawWindowRecord,
        *,
        mode: CaptureMode,
        allow_foreground_fallback: bool,
        on_before_activate: Callable[[], None] | None = None,
    ) -> CapturedFrame:
        live = self.get_window_record(record.hwnd) or record
        w, h = live.client_rect.width, live.client_rect.height
        if w <= 0 or h <= 0:
            raise CaptureError(f"Window client area is empty ({w}x{h})")

        if mode in (CaptureMode.AUTO, CaptureMode.PRINT_WINDOW):
            blank_candidate: tuple[bytes, str] | None = None
            for method, fn in (
                ("print_window_client", self._try_print_window_client),
                ("print_window_window", self._try_print_window_full),
            ):
                bgra = fn(live)
                if bgra is None:
                    continue
                rgb_probe = bgra_to_rgb(bgra, w, h)
                if not is_blank_black_rgb(rgb_probe):
                    return CapturedFrame(
                        width=w,
                        height=h,
                        bgra=bgra,
                        method=method,
                        foreground_required=False,
                        focus_changed=False,
                    )
                if blank_candidate is None:
                    blank_candidate = (bgra, method)

            if mode == CaptureMode.PRINT_WINDOW:
                if blank_candidate is not None:
                    bgra, method = blank_candidate
                    return CapturedFrame(
                        width=w,
                        height=h,
                        bgra=bgra,
                        method=method,
                        foreground_required=True,
                        focus_changed=False,
                        warning=(
                            "Non-intrusive PrintWindow returned an all-black frame (typical of Direct3D/Unity swapchains). "
                            "Ensure the allowlisted window is unobstructed in the foreground and pass allow_foreground_fallback=true."
                        ),
                    )
                raise CaptureError(
                    "Non-intrusive PrintWindow failed for this window; foreground capture may be required for Direct3D/Unity frames.",
                    details={"foreground_required": True},
                )

            # mode == AUTO: NEVER silently read desktop DC when allow_foreground_fallback is False.
            if not allow_foreground_fallback:
                raise CaptureError(
                    "Window-scoped PrintWindow could not isolate a non-blank frame (typical for Direct3D/Unity swapchains). "
                    "Refusing desktop BitBlt fallback unless allow_foreground_fallback=true is explicitly passed.",
                    details={
                        "foreground_required": True,
                        "is_foreground": self.get_foreground_hwnd() == live.hwnd,
                        "wgc_available": self.supports_wgc(),
                    },
                )

            already_fg = self.get_foreground_hwnd() == live.hwnd
            focus_changed = False
            if not already_fg:
                top_occ = self.find_occluding_window(live.hwnd, live.client_rect, topmost_only=True)
                if top_occ is not None:
                    occ_hwnd, overlap = top_occ
                    raise CaptureError(
                        f"Foreground capture blocked: allowlisted window 0x{live.hwnd:08X} is occluded by "
                        f"always-on-top window 0x{occ_hwnd:08X}. Refusing focus change and desktop capture.",
                        code="WINDOW_OCCLUDED",
                        details={
                            "occluding_hwnd_hex": f"0x{occ_hwnd:08X}",
                            "overlap_rect": overlap.to_dict(),
                        },
                    )
                if on_before_activate is not None:
                    on_before_activate()
                if not self.activate_window(live.hwnd):
                    raise CaptureError(
                        "Foreground capture is required for this Direct3D/Unity window, but Windows denied focus activation.",
                        details={"foreground_required": True, "focus_changed": False},
                    )
                focus_changed = True
            return self._try_isolated_foreground_bitblt(live.hwnd, focus_changed=focus_changed)

        # Explicit FOREGROUND_BITBLT mode
        already_fg = self.get_foreground_hwnd() == live.hwnd
        focus_changed = False
        if not already_fg:
            if not allow_foreground_fallback:
                raise CaptureError(
                    "capture_mode='foreground_bitblt' requires the window to be foreground "
                    "(or set allow_foreground_fallback=true).",
                    details={"foreground_required": True, "is_foreground": False},
                )
            top_occ = self.find_occluding_window(live.hwnd, live.client_rect, topmost_only=True)
            if top_occ is not None:
                occ_hwnd, overlap = top_occ
                raise CaptureError(
                    f"Foreground capture blocked: allowlisted window 0x{live.hwnd:08X} is occluded by "
                    f"always-on-top window 0x{occ_hwnd:08X}. Refusing focus change and desktop capture.",
                    code="WINDOW_OCCLUDED",
                    details={
                        "occluding_hwnd_hex": f"0x{occ_hwnd:08X}",
                        "overlap_rect": overlap.to_dict(),
                    },
                )
            if on_before_activate is not None:
                on_before_activate()
            if not self.activate_window(live.hwnd):
                raise CaptureError(
                    "Windows denied foreground activation for foreground_bitblt capture.",
                    details={"foreground_required": True, "focus_changed": False},
                )
            focus_changed = True

        return self._try_isolated_foreground_bitblt(live.hwnd, focus_changed=focus_changed)

    def _send_inputs(self, inputs: list[INPUT]) -> None:
        if not inputs:
            return
        arr = (INPUT * len(inputs))(*inputs)
        sent = self._user32.SendInput(len(inputs), arr, ctypes.sizeof(INPUT))
        if sent != len(inputs):
            err = ctypes.get_last_error()
            raise OSError(f"SendInput delivered {sent}/{len(inputs)} events (WinError {err})")

    def _make_mouse_move_input(self, screen_x: int, screen_y: int) -> INPUT:
        virt = self.get_virtual_screen_rect()
        vx, vy = screen_to_virtual_desktop_abs(screen_x, screen_y, virt)
        inp = INPUT(type=INPUT_MOUSE)
        inp.mi = MOUSEINPUT(
            dx=vx,
            dy=vy,
            mouseData=0,
            dwFlags=MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK,
            time=0,
            dwExtraInfo=0,
        )
        return inp

    def _make_mouse_button_input(self, button: MouseButton, *, down: bool) -> INPUT:
        flag_map = {
            (MouseButton.LEFT, True): MOUSEEVENTF_LEFTDOWN,
            (MouseButton.LEFT, False): MOUSEEVENTF_LEFTUP,
            (MouseButton.RIGHT, True): MOUSEEVENTF_RIGHTDOWN,
            (MouseButton.RIGHT, False): MOUSEEVENTF_RIGHTUP,
            (MouseButton.MIDDLE, True): MOUSEEVENTF_MIDDLEDOWN,
            (MouseButton.MIDDLE, False): MOUSEEVENTF_MIDDLEUP,
        }
        inp = INPUT(type=INPUT_MOUSE)
        inp.mi = MOUSEINPUT(dx=0, dy=0, mouseData=0, dwFlags=flag_map[(button, down)], time=0, dwExtraInfo=0)
        return inp

    def _make_mouse_wheel_input(self, delta_detents: int, *, horizontal: bool) -> INPUT:
        amount = int(delta_detents * WHEEL_DELTA) & 0xFFFFFFFF
        inp = INPUT(type=INPUT_MOUSE)
        inp.mi = MOUSEINPUT(
            dx=0,
            dy=0,
            mouseData=amount,
            dwFlags=MOUSEEVENTF_HWHEEL if horizontal else MOUSEEVENTF_WHEEL,
            time=0,
            dwExtraInfo=0,
        )
        return inp

    def send_mouse_move(self, screen_x: int, screen_y: int) -> None:
        self._send_inputs([self._make_mouse_move_input(screen_x, screen_y)])

    def send_mouse_button(self, button: MouseButton, *, down: bool) -> None:
        self._send_inputs([self._make_mouse_button_input(button, down=down)])

    def send_mouse_move_and_button(
        self, screen_x: int, screen_y: int, button: MouseButton, *, down: bool
    ) -> None:
        self._send_inputs([
            self._make_mouse_move_input(screen_x, screen_y),
            self._make_mouse_button_input(button, down=down),
        ])

    def send_mouse_wheel(self, delta_detents: int, *, horizontal: bool = False) -> None:
        self._send_inputs([self._make_mouse_wheel_input(delta_detents, horizontal=horizontal)])

    def send_mouse_move_and_wheel(
        self, screen_x: int, screen_y: int, delta_detents: int, *, horizontal: bool = False
    ) -> None:
        self._send_inputs([
            self._make_mouse_move_input(screen_x, screen_y),
            self._make_mouse_wheel_input(delta_detents, horizontal=horizontal),
        ])

    def send_key(self, key: KeySpec, *, down: bool) -> None:
        scan = int(self._user32.MapVirtualKeyW(key.vk, MAPVK_VK_TO_VSC)) & 0xFF
        flags = 0
        if key.is_extended:
            flags |= KEYEVENTF_EXTENDEDKEY
        if not down:
            flags |= KEYEVENTF_KEYUP
        inp = INPUT(type=INPUT_KEYBOARD)
        inp.ki = KEYBDINPUT(wVk=key.vk, wScan=scan, dwFlags=flags, time=0, dwExtraInfo=0)
        self._send_inputs([inp])

    def send_unicode_char(self, ch: str) -> None:
        utf16 = ch.encode("utf-16-le")
        inputs: list[INPUT] = []
        for idx in range(0, len(utf16), 2):
            code_unit = int.from_bytes(utf16[idx : idx + 2], "little")
            down = INPUT(type=INPUT_KEYBOARD)
            down.ki = KEYBDINPUT(wVk=0, wScan=code_unit, dwFlags=KEYEVENTF_UNICODE, time=0, dwExtraInfo=0)
            up = INPUT(type=INPUT_KEYBOARD)
            up.ki = KEYBDINPUT(
                wVk=0, wScan=code_unit, dwFlags=KEYEVENTF_UNICODE | KEYEVENTF_KEYUP, time=0, dwExtraInfo=0
            )
            inputs.extend((down, up))
        self._send_inputs(inputs)

    def _resolve_child_target(self, hwnd: int, client_x: int, client_y: int) -> tuple[int, int, int]:
        """Descend into visible enabled child controls (e.g. Win32 child or Chrome render host)."""
        target = hwnd
        tx, ty = client_x, client_y
        flags = CWP_SKIPINVISIBLE | CWP_SKIPDISABLED | CWP_SKIPTRANSPARENT
        for _ in range(16):
            child = int(self._user32.ChildWindowFromPointEx(target, wintypes.POINT(tx, ty), flags) or 0)
            if not child or child == target:
                break
            pt = wintypes.POINT(tx, ty)
            self._user32.MapWindowPoints(target, child, ctypes.byref(pt), 1)
            target = child
            tx, ty = int(pt.x), int(pt.y)
        return target, tx, ty

    def _map_client_to_target(
        self, hwnd: int, target_hwnd: int, client_x: int, client_y: int
    ) -> tuple[int, int]:
        if target_hwnd == hwnd:
            return client_x, client_y
        pt = wintypes.POINT(client_x, client_y)
        self._user32.MapWindowPoints(hwnd, target_hwnd, ctypes.byref(pt), 1)
        return int(pt.x), int(pt.y)

    def resolve_background_target(self, hwnd: int, client_x: int, client_y: int) -> int:
        target, _, _ = self._resolve_child_target(hwnd, client_x, client_y)
        return target

    def post_mouse_move(
        self,
        hwnd: int,
        client_x: int,
        client_y: int,
        *,
        held_button: MouseButton | None = None,
        target_hwnd: int | None = None,
    ) -> None:
        if target_hwnd is not None:
            target = target_hwnd
            tx, ty = self._map_client_to_target(hwnd, target, client_x, client_y)
        else:
            target, tx, ty = self._resolve_child_target(hwnd, client_x, client_y)
        wparam = _BUTTON_MK_FLAG[held_button] if held_button is not None else 0
        if not self._user32.PostMessageW(target, WM_MOUSEMOVE, wparam, _make_lparam_xy(tx, ty)):
            raise OSError(f"PostMessageW(WM_MOUSEMOVE) failed (WinError {ctypes.get_last_error()})")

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
        if target_hwnd is not None:
            target = target_hwnd
            tx, ty = self._map_client_to_target(hwnd, target, client_x, client_y)
        else:
            target, tx, ty = self._resolve_child_target(hwnd, client_x, client_y)
        if double_click:
            msg_map = {
                MouseButton.LEFT: (WM_LBUTTONDBLCLK, MK_LBUTTON),
                MouseButton.RIGHT: (WM_RBUTTONDBLCLK, MK_RBUTTON),
                MouseButton.MIDDLE: (WM_MBUTTONDBLCLK, MK_MBUTTON),
            }
            msg, wparam = msg_map[button]
        elif down:
            msg_map = {
                MouseButton.LEFT: (WM_LBUTTONDOWN, MK_LBUTTON),
                MouseButton.RIGHT: (WM_RBUTTONDOWN, MK_RBUTTON),
                MouseButton.MIDDLE: (WM_MBUTTONDOWN, MK_MBUTTON),
            }
            msg, wparam = msg_map[button]
        else:
            msg_map = {
                MouseButton.LEFT: (WM_LBUTTONUP, 0),
                MouseButton.RIGHT: (WM_RBUTTONUP, 0),
                MouseButton.MIDDLE: (WM_MBUTTONUP, 0),
            }
            msg, wparam = msg_map[button]
        if not self._user32.PostMessageW(target, msg, wparam, _make_lparam_xy(tx, ty)):
            raise OSError(f"PostMessageW(0x{msg:04X}) failed (WinError {ctypes.get_last_error()})")

    def post_mouse_wheel(
        self,
        hwnd: int,
        screen_x: int,
        screen_y: int,
        delta_detents: int,
        *,
        horizontal: bool = False,
    ) -> None:
        msg = WM_MOUSEHWHEEL if horizontal else WM_MOUSEWHEEL
        delta_word = (int(delta_detents * WHEEL_DELTA)) & 0xFFFF
        wparam = delta_word << 16
        lparam = _make_lparam_xy(screen_x, screen_y)
        if not self._user32.PostMessageW(hwnd, msg, wparam, lparam):
            raise OSError(f"PostMessageW(0x{msg:04X}) failed (WinError {ctypes.get_last_error()})")

    def post_key(self, hwnd: int, key: KeySpec, *, down: bool) -> None:
        scan = int(self._user32.MapVirtualKeyW(key.vk, MAPVK_VK_TO_VSC)) & 0xFF
        ext_bit = (1 << 24) if key.is_extended else 0
        is_alt = key.vk in (0x12, 0xA4, 0xA5)
        if down:
            msg = WM_SYSKEYDOWN if is_alt else WM_KEYDOWN
            lparam = 1 | (scan << 16) | ext_bit
        else:
            msg = WM_SYSKEYUP if is_alt else WM_KEYUP
            lparam = 1 | (scan << 16) | ext_bit | (1 << 30) | (1 << 31)
        if not self._user32.PostMessageW(hwnd, msg, key.vk, lparam):
            raise OSError(f"PostMessageW(0x{msg:04X}) failed (WinError {ctypes.get_last_error()})")

    def post_char(self, hwnd: int, ch: str) -> None:
        utf16 = ch.encode("utf-16-le")
        for idx in range(0, len(utf16), 2):
            code_unit = int.from_bytes(utf16[idx : idx + 2], "little")
            if not self._user32.PostMessageW(hwnd, WM_CHAR, code_unit, 1):
                raise OSError(f"PostMessageW(WM_CHAR) failed (WinError {ctypes.get_last_error()})")
