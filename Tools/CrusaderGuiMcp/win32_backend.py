"""Win32 ctypes backend and WindowBackend protocol for CrusaderGuiMcp."""
from __future__ import annotations

import atexit
import ctypes
from ctypes import wintypes
import os
from pathlib import Path
import socket
import struct
import subprocess
import sys
import threading
import time
from typing import Callable, Protocol, Sequence, TypeVar, runtime_checkable

from .allowlist import HARNESS_PROP_NAME, HARNESS_PROP_VALUE
from .errors import CaptureError, ShortcutError, WindowNotFoundError
from .keys import (
    KeySpec,
    VK_LCONTROL,
    VK_LMENU,
    VK_LSHIFT,
    VK_LWIN,
    VK_RCONTROL,
    VK_RMENU,
    VK_RSHIFT,
    VK_RWIN,
    WIN32_EDIT_CHORDS,
    modifier_state_vks,
)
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
from .wgc_capture import capture_window_wgc, is_wgc_supported

_T = TypeVar("_T")


@runtime_checkable
class WindowBackend(Protocol):
    """Abstract OS backend so service logic can be tested without launching real games."""

    def enumerate_windows(self) -> list[RawWindowRecord]: ...

    def get_window_record(self, hwnd: int) -> RawWindowRecord | None: ...

    def get_process_identity(self, pid: int) -> ProcessIdentity | None: ...

    def get_loopback_listener_pid(self, port: int) -> int | None: ...

    def get_foreground_hwnd(self) -> int: ...

    def get_hit_hwnd_at_point(self, screen_x: int, screen_y: int) -> tuple[int, int]: ...

    def get_window_class_name(self, hwnd: int) -> str: ...

    def get_thread_gui_info(self, hwnd: int) -> tuple[int, int]: ...

    def get_foreground_gui_state(self) -> tuple[int, int, int] | None: ...

    def get_double_click_time_ms(self) -> int: ...

    def is_descendant_or_self(
        self, root_hwnd: int, candidate_hwnd: int, *, expected_pid: int | None = None
    ) -> bool: ...

    def has_child_windows(self, hwnd: int) -> bool: ...

    def get_active_modifier_vks(self) -> frozenset[int]: ...

    def get_virtual_screen_rect(self) -> Rect: ...

    def capture_window(
        self,
        record: RawWindowRecord,
        *,
        mode: CaptureMode,
    ) -> CapturedFrame: ...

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
        client_x: int,
        client_y: int,
        screen_x: int,
        screen_y: int,
        delta_detents: int,
        *,
        horizontal: bool = False,
        target_hwnd: int | None = None,
    ) -> None: ...

    def post_key(
        self,
        hwnd: int,
        key: KeySpec,
        *,
        down: bool,
        target_hwnd: int | None = None,
        alt_down: bool = False,
    ) -> None: ...

    def post_char(self, hwnd: int, ch: str, *, target_hwnd: int | None = None) -> None: ...

    def post_edit_control_chord(self, hwnd: int, chord_name: str, *, target_hwnd: int) -> str: ...

    def run_with_target_thread_modifiers(
        self,
        hwnd: int,
        target_hwnd: int,
        expected_pid: int,
        modifier_specs: Sequence[KeySpec],
        action: Callable[[Callable[[], None]], _T],
    ) -> _T: ...

    def supports_wgc(self) -> bool: ...

    @property
    def active_print_window_workers(self) -> int: ...

    def close(self) -> None: ...


# ---------------------------------------------------------------------------
# Win32 constants & ctypes structures (64-bit safe)
# ---------------------------------------------------------------------------

ULONG_PTR = ctypes.c_size_t
LRESULT = ctypes.c_ssize_t

# DPI awareness
DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = ctypes.c_void_p(-4)
PROCESS_PER_MONITOR_DPI_AWARE = 2
MDT_EFFECTIVE_DPI = 0

# Window / monitor flags
MONITOR_DEFAULTTONEAREST = 2
MONITORINFOF_PRIMARY = 1
GA_ROOT = 2
PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
PROCESS_BASIC_INFORMATION_CLASS = 0
PROCESS_COMMAND_LINE_INFORMATION_CLASS = 60
DWMWA_EXTENDED_FRAME_BOUNDS = 9
DWMWA_CLOAKED = 14
CWP_SKIPINVISIBLE = 0x0001
CWP_SKIPDISABLED = 0x0002
CWP_SKIPTRANSPARENT = 0x0004
SMTO_BLOCK = 0x0001
SMTO_ABORTIFHUNG = 0x0002
WM_NULL = 0x0000
AF_INET = 2
TCP_TABLE_OWNER_PID_LISTENER = 3
LOOPBACK_ADDR_NBO = 0x0100007F  # 127.0.0.1 in network byte order

# System metrics for virtual desktop
SM_XVIRTUALSCREEN = 76
SM_YVIRTUALSCREEN = 77
SM_CXVIRTUALSCREEN = 78
SM_CYVIRTUALSCREEN = 79

# PrintWindow flags (window-scoped only; desktop BitBlt and SendInput are intentionally absent)
PW_CLIENTONLY = 0x00000001
PW_RENDERFULLCONTENT = 0x00000002
WHEEL_DELTA = 120
MAPVK_VK_TO_VSC = 0
PM_NOREMOVE = 0x0000
JOB_OBJECT_EXTENDED_LIMIT_INFORMATION_CLASS = 9
JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000

# Window messages for strictly HWND-bound delivery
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

_PW_HELPER_SCRIPT = Path(__file__).resolve().with_name("_print_window_helper.py")
_PW_REQ_STRUCT = struct.Struct("<QIII")
_PW_RESP_HDR = struct.Struct("<BI")

MK_LBUTTON = 0x0001
MK_RBUTTON = 0x0002
MK_MBUTTON = 0x0010

_BUTTON_MK_FLAG: dict[MouseButton, int] = {
    MouseButton.LEFT: MK_LBUTTON,
    MouseButton.RIGHT: MK_RBUTTON,
    MouseButton.MIDDLE: MK_MBUTTON,
}

_PHYSICAL_MODIFIER_VKS: tuple[int, ...] = (
    VK_LCONTROL,
    VK_RCONTROL,
    VK_LMENU,
    VK_RMENU,
    VK_LSHIFT,
    VK_RSHIFT,
    VK_LWIN,
    VK_RWIN,
)


class FILETIME(ctypes.Structure):
    _fields_ = [
        ("dwLowDateTime", wintypes.DWORD),
        ("dwHighDateTime", wintypes.DWORD),
    ]


class PROCESS_BASIC_INFORMATION(ctypes.Structure):
    _fields_ = [
        ("Reserved1", ctypes.c_void_p),
        ("PebBaseAddress", ctypes.c_void_p),
        ("Reserved2", ctypes.c_void_p * 2),
        ("UniqueProcessId", ctypes.c_size_t),
        ("InheritedFromUniqueProcessId", ctypes.c_size_t),
    ]


class UNICODE_STRING(ctypes.Structure):
    _fields_ = [
        ("Length", wintypes.USHORT),
        ("MaximumLength", wintypes.USHORT),
        ("Buffer", ctypes.c_void_p),
    ]


class MIB_TCPROW_OWNER_PID(ctypes.Structure):
    _fields_ = [
        ("dwState", wintypes.DWORD),
        ("dwLocalAddr", wintypes.DWORD),
        ("dwLocalPort", wintypes.DWORD),
        ("dwRemoteAddr", wintypes.DWORD),
        ("dwRemotePort", wintypes.DWORD),
        ("dwOwningPid", wintypes.DWORD),
    ]


class GUITHREADINFO(ctypes.Structure):
    _fields_ = [
        ("cbSize", wintypes.DWORD),
        ("flags", wintypes.DWORD),
        ("hwndActive", wintypes.HWND),
        ("hwndFocus", wintypes.HWND),
        ("hwndCapture", wintypes.HWND),
        ("hwndMenuOwner", wintypes.HWND),
        ("hwndMoveSize", wintypes.HWND),
        ("hwndCaret", wintypes.HWND),
        ("rcCaret", wintypes.RECT),
    ]


class MONITORINFOEXW(ctypes.Structure):
    _fields_ = [
        ("cbSize", wintypes.DWORD),
        ("rcMonitor", wintypes.RECT),
        ("rcWork", wintypes.RECT),
        ("dwFlags", wintypes.DWORD),
        ("szDevice", wintypes.WCHAR * 32),
    ]


class JOBOBJECT_BASIC_LIMIT_INFORMATION(ctypes.Structure):
    _fields_ = [
        ("PerProcessUserTimeLimit", ctypes.c_int64),
        ("PerJobUserTimeLimit", ctypes.c_int64),
        ("LimitFlags", wintypes.DWORD),
        ("MinimumWorkingSetSize", ctypes.c_size_t),
        ("MaximumWorkingSetSize", ctypes.c_size_t),
        ("ActiveProcessLimit", wintypes.DWORD),
        ("Affinity", ctypes.c_size_t),
        ("PriorityClass", wintypes.DWORD),
        ("SchedulingClass", wintypes.DWORD),
    ]


class IO_COUNTERS(ctypes.Structure):
    _fields_ = [
        ("ReadOperationCount", ctypes.c_uint64),
        ("WriteOperationCount", ctypes.c_uint64),
        ("OtherOperationCount", ctypes.c_uint64),
        ("ReadTransferCount", ctypes.c_uint64),
        ("WriteTransferCount", ctypes.c_uint64),
        ("OtherTransferCount", ctypes.c_uint64),
    ]


class JOBOBJECT_EXTENDED_LIMIT_INFORMATION(ctypes.Structure):
    _fields_ = [
        ("BasicLimitInformation", JOBOBJECT_BASIC_LIMIT_INFORMATION),
        ("IoInfo", IO_COUNTERS),
        ("ProcessMemoryLimit", ctypes.c_size_t),
        ("JobMemoryLimit", ctypes.c_size_t),
        ("PeakProcessMemoryUsed", ctypes.c_size_t),
        ("PeakJobMemoryUsed", ctypes.c_size_t),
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


def _read_pipe_exact(stream, size: int) -> bytes:
    chunks: list[bytes] = []
    remaining = size
    while remaining > 0:
        part = stream.read(remaining)
        if not part:
            return b""
        chunks.append(part)
        remaining -= len(part)
    return b"".join(chunks)


def _create_kill_on_close_job(kernel32) -> int:
    """Create a Windows Job Object configured with JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE."""
    job = kernel32.CreateJobObjectW(None, None)
    if not job:
        raise OSError(f"CreateJobObjectW failed (WinError {ctypes.get_last_error()})")
    info = JOBOBJECT_EXTENDED_LIMIT_INFORMATION()
    info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
    if not kernel32.SetInformationJobObject(
        job,
        JOB_OBJECT_EXTENDED_LIMIT_INFORMATION_CLASS,
        ctypes.byref(info),
        ctypes.sizeof(info),
    ):
        err = ctypes.get_last_error()
        kernel32.CloseHandle(job)
        raise OSError(f"SetInformationJobObject(KILL_ON_JOB_CLOSE) failed (WinError {err})")
    return int(job)


class _PrintWindowSubprocessWorker:
    """Single-slot, Job-Object-bound terminable headless helper subprocess for PrintWindow.

    Every helper process is bound to a Windows Job Object with
    JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE so abrupt MCP server termination cannot
    leave a stalled helper alive. Process references are retained until
    proc.poll() observes actual OS termination.
    """

    def __init__(self, *, helper_command: Sequence[str] | None = None) -> None:
        self._lock = threading.Lock()
        self._helper_command: list[str] = (
            list(helper_command)
            if helper_command is not None
            else [sys.executable, "-B", str(_PW_HELPER_SCRIPT)]
        )
        self._proc: subprocess.Popen[bytes] | None = None
        self._terminating_procs: list[subprocess.Popen[bytes]] = []
        self._in_flight = False
        self._job_handle: int = 0
        self._kernel32 = None
        if os.name == "nt":
            k = ctypes.WinDLL("kernel32", use_last_error=True)
            k.CreateJobObjectW.argtypes = [ctypes.c_void_p, wintypes.LPCWSTR]
            k.CreateJobObjectW.restype = wintypes.HANDLE
            k.SetInformationJobObject.argtypes = [
                wintypes.HANDLE,
                ctypes.c_int,
                ctypes.c_void_p,
                wintypes.DWORD,
            ]
            k.SetInformationJobObject.restype = wintypes.BOOL
            k.AssignProcessToJobObject.argtypes = [wintypes.HANDLE, wintypes.HANDLE]
            k.AssignProcessToJobObject.restype = wintypes.BOOL
            k.CloseHandle.argtypes = [wintypes.HANDLE]
            k.CloseHandle.restype = wintypes.BOOL
            self._kernel32 = k

    def _reap_exited_locked(self) -> None:
        if self._proc is not None and self._proc.poll() is not None:
            self._close_pipes(self._proc)
            self._proc = None
        still_alive: list[subprocess.Popen[bytes]] = []
        for proc in self._terminating_procs:
            if proc.poll() is not None:
                self._close_pipes(proc)
            else:
                still_alive.append(proc)
        self._terminating_procs = still_alive

    @staticmethod
    def _close_pipes(proc: subprocess.Popen[bytes]) -> None:
        for pipe in (proc.stdin, proc.stdout):
            if pipe is not None:
                try:
                    pipe.close()
                except OSError:
                    pass

    def _ensure_job_locked(self) -> int:
        if self._kernel32 is None:
            return 0
        if not self._job_handle:
            self._job_handle = _create_kill_on_close_job(self._kernel32)
        return self._job_handle

    @property
    def active_workers(self) -> int:
        with self._lock:
            self._reap_exited_locked()
            return (1 if self._in_flight else 0) + len(self._terminating_procs)

    def _terminate_proc_locked(
        self,
        proc: subprocess.Popen[bytes],
        *,
        wait_timeout_s: float = 2.0,
        reader: threading.Thread | None = None,
    ) -> bool:
        """Kill proc first (unblocking any reader thread on stdout), join reader, then close pipes."""
        try:
            if proc.poll() is None:
                proc.kill()
        except OSError:
            pass
        try:
            proc.wait(timeout=wait_timeout_s)
        except (OSError, subprocess.TimeoutExpired):
            pass
        if reader is not None:
            reader.join(timeout=1.0)
        if proc.poll() is not None:
            self._close_pipes(proc)
            return True
        if proc not in self._terminating_procs:
            self._terminating_procs.append(proc)
        return False

    def _terminate_locked(self, *, reader: threading.Thread | None = None) -> None:
        self._reap_exited_locked()
        proc = self._proc
        if proc is not None:
            exited = self._terminate_proc_locked(proc, reader=reader)
            self._proc = None
            if not exited and proc not in self._terminating_procs:
                self._terminating_procs.append(proc)
        for pending in list(self._terminating_procs):
            if self._terminate_proc_locked(pending, wait_timeout_s=0.5):
                self._terminating_procs.remove(pending)

    def _ensure_proc(self) -> subprocess.Popen[bytes]:
        self._reap_exited_locked()
        if self._terminating_procs:
            raise OSError(
                "Previous PrintWindow helper process has not confirmed exit yet; refusing to spawn another worker."
            )
        if self._proc is not None and self._proc.poll() is None:
            return self._proc
        self._terminate_locked()
        if self._terminating_procs:
            raise OSError(
                "Previous PrintWindow helper process has not confirmed exit yet; refusing to spawn another worker."
            )
        job = self._ensure_job_locked()
        creationflags = getattr(subprocess, "CREATE_NO_WINDOW", 0)
        proc = subprocess.Popen(
            list(self._helper_command),
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            creationflags=creationflags,
        )
        if self._kernel32 is not None and job:
            proc_handle = int(getattr(proc, "_handle", 0) or 0)
            if not proc_handle or not self._kernel32.AssignProcessToJobObject(job, proc_handle):
                err = ctypes.get_last_error()
                self._terminate_proc_locked(proc)
                raise OSError(
                    f"AssignProcessToJobObject failed for PrintWindow helper (WinError {err})"
                )
        self._proc = proc
        return proc

    def close(self) -> None:
        with self._lock:
            self._terminate_locked()
            if self._kernel32 is not None and self._job_handle:
                # Closing the Job Object instructs the Windows kernel to terminate all job members immediately.
                self._kernel32.CloseHandle(self._job_handle)
                self._job_handle = 0
                for pending in list(self._terminating_procs):
                    try:
                        pending.wait(timeout=1.0)
                    except (OSError, subprocess.TimeoutExpired):
                        pass
                self._reap_exited_locked()
            self._in_flight = False

    def capture(
        self, hwnd: int, width: int, height: int, flags: int, *, timeout_s: float
    ) -> tuple[bytes | None, bool]:
        with self._lock:
            self._reap_exited_locked()
            if self._terminating_procs:
                return None, True
            self._in_flight = True
            try:
                try:
                    proc = self._ensure_proc()
                except OSError:
                    return None, True
                assert proc.stdin is not None and proc.stdout is not None
                req = _PW_REQ_STRUCT.pack(int(hwnd), int(width), int(height), int(flags))
                try:
                    proc.stdin.write(req)
                    proc.stdin.flush()
                except OSError:
                    self._terminate_locked()
                    return None, False

                result_box: list[bytes | None] = [None]
                done = threading.Event()
                expected_bytes = width * height * 4

                def _read_response() -> None:
                    try:
                        hdr = _read_pipe_exact(proc.stdout, _PW_RESP_HDR.size)
                        if len(hdr) != _PW_RESP_HDR.size:
                            return
                        ok_flag, payload_len = _PW_RESP_HDR.unpack(hdr)
                        if not ok_flag or payload_len != expected_bytes:
                            if payload_len > 0:
                                _read_pipe_exact(proc.stdout, payload_len)
                            return
                        data = _read_pipe_exact(proc.stdout, payload_len)
                        if len(data) == expected_bytes:
                            result_box[0] = data
                    except OSError:
                        pass
                    finally:
                        done.set()

                reader = threading.Thread(target=_read_response, daemon=True)
                reader.start()
                if not done.wait(timeout=timeout_s):
                    # Kill the stalled worker, join reader, and retain ownership until OS termination is observed.
                    self._terminate_locked(reader=reader)
                    return None, True
                reader.join(timeout=0.5)
                if proc.poll() is not None:
                    self._terminate_locked()
                return result_box[0], False
            finally:
                self._in_flight = False


class Win32WindowBackend:
    """Real Windows ctypes backend with Per-Monitor V2 DPI, isolated capture, and strictly HWND-bound input."""

    def __init__(
        self,
        *,
        init_dpi_awareness: bool = True,
        print_window_timeout_s: float = 1.5,
        print_window_helper_command: Sequence[str] | None = None,
    ) -> None:
        if os.name != "nt":
            raise RuntimeError("Win32WindowBackend is only supported on Windows.")

        self._print_window_timeout_s = max(0.1, float(print_window_timeout_s))
        self._pw_worker = _PrintWindowSubprocessWorker(
            helper_command=print_window_helper_command
        )
        atexit.register(self.close)
        self._user32 = ctypes.WinDLL("user32", use_last_error=True)
        self._kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        try:
            self._iphlpapi = ctypes.WinDLL("iphlpapi", use_last_error=True)
        except OSError:
            self._iphlpapi = None
        try:
            self._ntdll = ctypes.WinDLL("ntdll", use_last_error=True)
        except OSError:
            self._ntdll = None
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
        u.IsChild.argtypes = [wintypes.HWND, wintypes.HWND]
        u.IsChild.restype = wintypes.BOOL
        u.FindWindowExW.argtypes = [wintypes.HWND, wintypes.HWND, wintypes.LPCWSTR, wintypes.LPCWSTR]
        u.FindWindowExW.restype = wintypes.HWND
        u.GetForegroundWindow.argtypes = []
        u.GetForegroundWindow.restype = wintypes.HWND
        u.GetGUIThreadInfo.argtypes = [wintypes.DWORD, ctypes.POINTER(GUITHREADINFO)]
        u.GetGUIThreadInfo.restype = wintypes.BOOL
        u.GetDoubleClickTime.argtypes = []
        u.GetDoubleClickTime.restype = wintypes.UINT
        u.SendMessageTimeoutW.argtypes = [
            wintypes.HWND,
            wintypes.UINT,
            wintypes.WPARAM,
            wintypes.LPARAM,
            wintypes.UINT,
            wintypes.UINT,
            ctypes.POINTER(ULONG_PTR),
        ]
        u.SendMessageTimeoutW.restype = LRESULT
        u.GetAsyncKeyState.argtypes = [ctypes.c_int]
        u.GetAsyncKeyState.restype = ctypes.c_short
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
        u.PostMessageW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
        u.PostMessageW.restype = wintypes.BOOL
        u.MapVirtualKeyW.argtypes = [wintypes.UINT, wintypes.UINT]
        u.MapVirtualKeyW.restype = wintypes.UINT
        u.AttachThreadInput.argtypes = [wintypes.DWORD, wintypes.DWORD, wintypes.BOOL]
        u.AttachThreadInput.restype = wintypes.BOOL
        u.GetKeyboardState.argtypes = [ctypes.POINTER(ctypes.c_ubyte)]
        u.GetKeyboardState.restype = wintypes.BOOL
        u.SetKeyboardState.argtypes = [ctypes.POINTER(ctypes.c_ubyte)]
        u.SetKeyboardState.restype = wintypes.BOOL
        u.PeekMessageW.argtypes = [
            ctypes.POINTER(wintypes.MSG),
            wintypes.HWND,
            wintypes.UINT,
            wintypes.UINT,
            wintypes.UINT,
        ]
        u.PeekMessageW.restype = wintypes.BOOL

        if hasattr(u, "GetDpiForWindow"):
            u.GetDpiForWindow.argtypes = [wintypes.HWND]
            u.GetDpiForWindow.restype = wintypes.UINT
        if hasattr(u, "SetProcessDpiAwarenessContext"):
            u.SetProcessDpiAwarenessContext.argtypes = [ctypes.c_void_p]
            u.SetProcessDpiAwarenessContext.restype = wintypes.BOOL
        if hasattr(u, "SetProcessDPIAware"):
            u.SetProcessDPIAware.argtypes = []
            u.SetProcessDPIAware.restype = wintypes.BOOL

        k.GetCurrentThreadId.argtypes = []
        k.GetCurrentThreadId.restype = wintypes.DWORD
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

        if self._iphlpapi is not None and hasattr(self._iphlpapi, "GetExtendedTcpTable"):
            self._iphlpapi.GetExtendedTcpTable.argtypes = [
                ctypes.c_void_p,
                ctypes.POINTER(wintypes.DWORD),
                wintypes.BOOL,
                wintypes.ULONG,
                ctypes.c_int,
                wintypes.ULONG,
            ]
            self._iphlpapi.GetExtendedTcpTable.restype = wintypes.DWORD

        if self._ntdll is not None and hasattr(self._ntdll, "NtQueryInformationProcess"):
            self._ntdll.NtQueryInformationProcess.argtypes = [
                wintypes.HANDLE,
                ctypes.c_int,
                ctypes.c_void_p,
                wintypes.ULONG,
                ctypes.POINTER(wintypes.ULONG),
            ]
            self._ntdll.NtQueryInformationProcess.restype = ctypes.c_long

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

    def _query_parent_pid(self, proc_handle: int) -> int:
        if self._ntdll is None or not hasattr(self._ntdll, "NtQueryInformationProcess"):
            return 0
        pbi = PROCESS_BASIC_INFORMATION()
        ret = wintypes.ULONG(0)
        st = self._ntdll.NtQueryInformationProcess(
            proc_handle,
            PROCESS_BASIC_INFORMATION_CLASS,
            ctypes.byref(pbi),
            ctypes.sizeof(pbi),
            ctypes.byref(ret),
        )
        return int(pbi.InheritedFromUniqueProcessId) if st == 0 else 0

    def _query_command_line(self, proc_handle: int) -> str:
        if self._ntdll is None or not hasattr(self._ntdll, "NtQueryInformationProcess"):
            return ""
        size = 8192
        for _ in range(2):
            buf = (ctypes.c_ubyte * size)()
            ret = wintypes.ULONG(0)
            st = self._ntdll.NtQueryInformationProcess(
                proc_handle,
                PROCESS_COMMAND_LINE_INFORMATION_CLASS,
                buf,
                size,
                ctypes.byref(ret),
            )
            if st == 0:
                us = UNICODE_STRING.from_buffer(buf)
                if us.Buffer and us.Length > 0:
                    return ctypes.wstring_at(us.Buffer, us.Length // 2)
                return ""
            if ret.value > size and ret.value <= 65536:
                size = int(ret.value) + 64
                continue
            return ""
        return ""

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
            parent_pid = self._query_parent_pid(handle)
            command_line = self._query_command_line(handle)
            if not path and creation_time <= 0:
                return None
            return ProcessIdentity(
                pid=pid,
                process_path=path,
                creation_time=creation_time,
                parent_pid=parent_pid,
                command_line=command_line,
            )
        finally:
            self._kernel32.CloseHandle(handle)

    def get_loopback_listener_pid(self, port: int) -> int | None:
        """Query Windows kernel TCP listener table to find the exact PID listening on 127.0.0.1:port."""
        if self._iphlpapi is None or not (1 <= int(port) <= 65535):
            return None
        size = wintypes.DWORD(0)
        self._iphlpapi.GetExtendedTcpTable(
            None, ctypes.byref(size), False, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0
        )
        if size.value <= 0 or size.value > 16 * 1024 * 1024:
            return None
        for _ in range(2):
            alloc = int(size.value) + 1024
            buf = (ctypes.c_ubyte * alloc)()
            cur_size = wintypes.DWORD(alloc)
            res = int(
                self._iphlpapi.GetExtendedTcpTable(
                    buf, ctypes.byref(cur_size), False, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0
                )
            )
            if res == 0:
                count = int(ctypes.c_uint32.from_buffer(buf, 0).value)
                row_size = ctypes.sizeof(MIB_TCPROW_OWNER_PID)
                max_rows = max(0, (alloc - 4) // row_size)
                for idx in range(min(count, max_rows)):
                    row = MIB_TCPROW_OWNER_PID.from_buffer(buf, 4 + idx * row_size)
                    lport = socket.ntohs(int(row.dwLocalPort) & 0xFFFF)
                    if lport == int(port) and int(row.dwLocalAddr) in (LOOPBACK_ADDR_NBO, 0):
                        return int(row.dwOwningPid)
                return None
            if res == 122 and cur_size.value > alloc and cur_size.value <= 16 * 1024 * 1024:
                size = cur_size
                continue
            return None
        return None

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
        parent_pid = proc_id.parent_pid if proc_id is not None else 0
        command_line = proc_id.command_line if proc_id is not None else ""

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
            parent_pid=parent_pid,
            command_line=command_line,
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

    def get_hit_hwnd_at_point(self, screen_x: int, screen_y: int) -> tuple[int, int]:
        """Return (actual_hit_hwnd, root_hwnd) at the given screen coordinate."""
        hit = int(self._user32.WindowFromPoint(wintypes.POINT(screen_x, screen_y)) or 0)
        if not hit:
            return 0, 0
        root = int(self._user32.GetAncestor(hit, GA_ROOT) or 0)
        return hit, (root or hit)

    def get_window_class_name(self, hwnd: int) -> str:
        if hwnd <= 0 or not self._user32.IsWindow(hwnd):
            return ""
        buf = ctypes.create_unicode_buffer(256)
        length = self._user32.GetClassNameW(hwnd, buf, 256)
        return buf.value if length > 0 else ""

    @property
    def active_print_window_workers(self) -> int:
        return self._pw_worker.active_workers

    def close(self) -> None:
        self._pw_worker.close()

    def get_thread_gui_info(self, hwnd: int) -> tuple[int, int]:
        pid_dword = wintypes.DWORD(0)
        tid = int(self._user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid_dword)) or 0)
        if not tid:
            return 0, 0
        gti = GUITHREADINFO(cbSize=ctypes.sizeof(GUITHREADINFO))
        if not self._user32.GetGUIThreadInfo(tid, ctypes.byref(gti)):
            return 0, 0
        return int(gti.hwndFocus or 0), int(gti.hwndCapture or 0)

    def get_foreground_gui_state(self) -> tuple[int, int, int] | None:
        """Return (hwndCapture, hwndMenuOwner, hwndMoveSize) for the foreground thread, or None if indeterminate."""
        gti = GUITHREADINFO(cbSize=ctypes.sizeof(GUITHREADINFO))
        if not self._user32.GetGUIThreadInfo(0, ctypes.byref(gti)):
            return None
        return (
            int(gti.hwndCapture or 0),
            int(gti.hwndMenuOwner or 0),
            int(gti.hwndMoveSize or 0),
        )

    def get_double_click_time_ms(self) -> int:
        val = int(self._user32.GetDoubleClickTime() or 0)
        return val if val > 0 else 500

    def is_descendant_or_self(
        self, root_hwnd: int, candidate_hwnd: int, *, expected_pid: int | None = None
    ) -> bool:
        if root_hwnd <= 0 or candidate_hwnd <= 0:
            return False
        if not self._user32.IsWindow(root_hwnd) or not self._user32.IsWindow(candidate_hwnd):
            return False
        root_pid = wintypes.DWORD(0)
        cand_pid = wintypes.DWORD(0)
        self._user32.GetWindowThreadProcessId(root_hwnd, ctypes.byref(root_pid))
        self._user32.GetWindowThreadProcessId(candidate_hwnd, ctypes.byref(cand_pid))
        if root_pid.value <= 0 or cand_pid.value != root_pid.value:
            return False
        if expected_pid is not None and int(cand_pid.value) != int(expected_pid):
            return False
        if candidate_hwnd == root_hwnd:
            return True
        if not self._user32.IsChild(root_hwnd, candidate_hwnd):
            return False
        anc = int(self._user32.GetAncestor(candidate_hwnd, GA_ROOT) or 0)
        return anc == root_hwnd

    def has_child_windows(self, hwnd: int) -> bool:
        return bool(self._user32.FindWindowExW(hwnd, None, None, None))

    def get_active_modifier_vks(self) -> frozenset[int]:
        held: set[int] = set()
        for vk in _PHYSICAL_MODIFIER_VKS:
            if self._user32.GetAsyncKeyState(vk) & 0x8000:
                held.add(vk)
        return frozenset(held)

    def get_virtual_screen_rect(self) -> Rect:
        left = int(self._user32.GetSystemMetrics(SM_XVIRTUALSCREEN))
        top = int(self._user32.GetSystemMetrics(SM_YVIRTUALSCREEN))
        width = int(self._user32.GetSystemMetrics(SM_CXVIRTUALSCREEN))
        height = int(self._user32.GetSystemMetrics(SM_CYVIRTUALSCREEN))
        return Rect(left, top, left + max(1, width), top + max(1, height))

    def supports_wgc(self) -> bool:
        return is_wgc_supported()

    def _is_window_responsive(self, hwnd: int, timeout_ms: int) -> bool:
        result = ULONG_PTR(0)
        ok = self._user32.SendMessageTimeoutW(
            hwnd,
            WM_NULL,
            0,
            0,
            SMTO_ABORTIFHUNG | SMTO_BLOCK,
            max(50, int(timeout_ms)),
            ctypes.byref(result),
        )
        return bool(ok)

    def _run_print_window_bounded(
        self, hwnd: int, width: int, height: int, flags: int
    ) -> tuple[bytes | None, bool]:
        """Run PrintWindow with hung-window preflight and a Job-Object-bound terminable helper."""
        probe_ms = min(500, max(50, int(self._print_window_timeout_s * 1000)))
        if not self._is_window_responsive(hwnd, probe_ms):
            return None, True
        return self._pw_worker.capture(
            hwnd, width, height, flags, timeout_s=self._print_window_timeout_s
        )

    def _try_print_window_client(self, record: RawWindowRecord) -> tuple[bytes | None, bool]:
        w, h = record.client_rect.width, record.client_rect.height
        return self._run_print_window_bounded(record.hwnd, w, h, PW_CLIENTONLY | PW_RENDERFULLCONTENT)

    def _try_print_window_full(self, record: RawWindowRecord) -> tuple[bytes | None, bool]:
        ww, wh = record.window_rect.width, record.window_rect.height
        cw, ch = record.client_rect.width, record.client_rect.height
        if ww <= 0 or wh <= 0 or cw <= 0 or ch <= 0:
            return None, False
        full, timed_out = self._run_print_window_bounded(record.hwnd, ww, wh, PW_RENDERFULLCONTENT)
        if timed_out or full is None:
            return None, timed_out
        ox = record.client_rect.left - record.window_rect.left
        oy = record.client_rect.top - record.window_rect.top
        if ox < 0 or oy < 0 or ox + cw > ww or oy + ch > wh:
            return None, False
        return _crop_bgra(full, ww, wh, ox, oy, cw, ch), False

    def _try_wgc_capture(self, record: RawWindowRecord) -> bytes | None:
        frame_rect = self._get_visual_frame_rect(record.hwnd)
        return capture_window_wgc(
            record.hwnd,
            frame_rect=frame_rect,
            client_rect=record.client_rect,
        )

    def capture_window(
        self,
        record: RawWindowRecord,
        *,
        mode: CaptureMode,
    ) -> CapturedFrame:
        """Capture strictly window-scoped client pixels (bounded PrintWindow / WGC). Never reads desktop DC."""
        w, h = record.client_rect.width, record.client_rect.height
        if w <= 0 or h <= 0:
            raise CaptureError(f"Window client area is empty ({w}x{h})")

        if mode == CaptureMode.WGC:
            bgra = self._try_wgc_capture(record)
            if bgra is None:
                raise CaptureError(
                    "Window-scoped Windows Graphics Capture (WGC) could not acquire a valid frame "
                    "(desktop may be locked/headless, frame resized, or surface unavailable).",
                    code="ISOLATED_CAPTURE_UNAVAILABLE",
                    details={"foreground_required": True, "wgc_supported": self.supports_wgc()},
                )
            rgb_probe = bgra_to_rgb(bgra, w, h)
            blank = is_blank_black_rgb(rgb_probe)
            return CapturedFrame(
                width=w,
                height=h,
                bgra=bgra,
                method="wgc",
                foreground_required=blank,
                focus_changed=False,
                warning=(
                    "WGC returned an all-black frame; verify the Direct3D/Unity window is actively rendering."
                    if blank
                    else None
                ),
            )

        blank_candidate: tuple[bytes, str] | None = None
        pw_timed_out = False
        for method, fn in (
            ("print_window_client", self._try_print_window_client),
            ("print_window_window", self._try_print_window_full),
        ):
            bgra, timed_out = fn(record)
            if timed_out:
                pw_timed_out = True
                break  # Target UI thread unresponsive; do not stall again on second PrintWindow call.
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
            if pw_timed_out:
                raise CaptureError(
                    f"PrintWindow timed out after {self._print_window_timeout_s:.2f}s because the target window UI thread is unresponsive.",
                    code="CAPTURE_TIMEOUT",
                    details={
                        "timed_out": True,
                        "timeout_s": self._print_window_timeout_s,
                        "foreground_required": True,
                        "wgc_supported": self.supports_wgc(),
                        "active_print_window_workers": self.active_print_window_workers,
                    },
                )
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
                        "Use capture_mode='auto' or 'wgc' on an active desktop for window-scoped WGC capture."
                    ),
                )
            raise CaptureError(
                "Non-intrusive PrintWindow failed for this window; window-scoped WGC or an active Direct3D frame may be required.",
                code="ISOLATED_CAPTURE_UNAVAILABLE",
                details={"foreground_required": True, "wgc_supported": self.supports_wgc()},
            )

        # mode == AUTO: fall back to strictly window-scoped WGC (never desktop BitBlt).
        wgc_bgra = self._try_wgc_capture(record)
        if wgc_bgra is not None:
            rgb_probe = bgra_to_rgb(wgc_bgra, w, h)
            if not is_blank_black_rgb(rgb_probe):
                return CapturedFrame(
                    width=w,
                    height=h,
                    bgra=wgc_bgra,
                    method="wgc",
                    foreground_required=False,
                    focus_changed=False,
                )

        if pw_timed_out:
            raise CaptureError(
                f"Target window UI thread was unresponsive to PrintWindow (>{self._print_window_timeout_s:.2f}s) "
                "and window-scoped WGC fallback could not acquire a frame.",
                code="CAPTURE_TIMEOUT",
                details={
                    "timed_out": True,
                    "timeout_s": self._print_window_timeout_s,
                    "foreground_required": True,
                    "wgc_supported": self.supports_wgc(),
                    "active_print_window_workers": self.active_print_window_workers,
                },
            )

        raise CaptureError(
            "Window-scoped PrintWindow and Windows Graphics Capture (WGC) could not isolate a non-blank frame "
            "(typical of exclusive Direct3D/Unity swapchains or a locked/headless desktop). "
            "Desktop BitBlt is disabled to prevent leaking unrelated desktop pixels; switch the game to borderless/windowed mode on an active desktop.",
            code="ISOLATED_CAPTURE_UNAVAILABLE",
            details={
                "foreground_required": True,
                "wgc_supported": self.supports_wgc(),
                "is_foreground": self.get_foreground_hwnd() == record.hwnd,
            },
        )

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
        msg = WM_MOUSEHWHEEL if horizontal else WM_MOUSEWHEEL
        delta_word = (int(delta_detents * WHEEL_DELTA)) & 0xFFFF
        wparam = delta_word << 16
        lparam = _make_lparam_xy(screen_x, screen_y)
        if not self._user32.PostMessageW(target, msg, wparam, lparam):
            raise OSError(f"PostMessageW(0x{msg:04X}) failed (WinError {ctypes.get_last_error()})")

    def post_key(
        self,
        hwnd: int,
        key: KeySpec,
        *,
        down: bool,
        target_hwnd: int | None = None,
        alt_down: bool = False,
    ) -> None:
        target = target_hwnd if target_hwnd is not None else hwnd
        scan = int(self._user32.MapVirtualKeyW(key.vk, MAPVK_VK_TO_VSC)) & 0xFF
        ext_bit = (1 << 24) if key.is_extended else 0
        is_alt_key = key.vk in (0x12, 0xA4, 0xA5)
        use_sys = is_alt_key or alt_down
        alt_bit = (1 << 29) if alt_down else 0
        if down:
            msg = WM_SYSKEYDOWN if use_sys else WM_KEYDOWN
            lparam = 1 | (scan << 16) | ext_bit | alt_bit
        else:
            msg = WM_SYSKEYUP if use_sys else WM_KEYUP
            lparam = 1 | (scan << 16) | ext_bit | alt_bit | (1 << 30) | (1 << 31)
        if not self._user32.PostMessageW(target, msg, key.vk, lparam):
            raise OSError(f"PostMessageW(0x{msg:04X}) failed (WinError {ctypes.get_last_error()})")

    def post_char(self, hwnd: int, ch: str, *, target_hwnd: int | None = None) -> None:
        target = target_hwnd if target_hwnd is not None else hwnd
        utf16 = ch.encode("utf-16-le")
        for idx in range(0, len(utf16), 2):
            code_unit = int.from_bytes(utf16[idx : idx + 2], "little")
            if not self._user32.PostMessageW(target, WM_CHAR, code_unit, 1):
                raise OSError(f"PostMessageW(WM_CHAR) failed (WinError {ctypes.get_last_error()})")

    def post_edit_control_chord(self, hwnd: int, chord_name: str, *, target_hwnd: int) -> str:
        """Deliver strictly HWND-bound, zero-clipboard Edit control messages from WIN32_EDIT_CHORDS."""
        target = target_hwnd if target_hwnd else hwnd
        key = chord_name.strip().lower()
        entry = WIN32_EDIT_CHORDS.get(key)
        if entry is None:
            raise ValueError(f"Unsupported Win32 Edit control chord '{chord_name}'")
        msg_name, msg_id, wparam, lparam = entry
        if not self._user32.PostMessageW(target, msg_id, wparam, lparam):
            raise OSError(f"PostMessageW({msg_name}) failed (WinError {ctypes.get_last_error()})")
        return msg_name

    def run_with_target_thread_modifiers(
        self,
        hwnd: int,
        target_hwnd: int,
        expected_pid: int,
        modifier_specs: Sequence[KeySpec],
        action: Callable[[Callable[[], None]], _T],
    ) -> _T:
        """Execute a modifier chord with AttachThreadInput + SetKeyboardState scoped strictly to target_hwnd's thread.

        Runs on a dedicated short-lived windowless worker thread so the MCP server
        main thread is never attached, preflights target responsiveness first, raises
        only missing modifier bits in the target thread's synchronous GetKeyState
        table (never global SendInput or GetAsyncKeyState), and unconditionally
        clears only the raised bits and detaches in finally.
        """
        probe_ms = min(500, max(50, int(self._print_window_timeout_s * 1000)))
        if not self.is_descendant_or_self(hwnd, target_hwnd, expected_pid=expected_pid):
            raise ShortcutError(
                f"Target control 0x{target_hwnd:08X} is not a same-PID descendant of allowlisted window 0x{hwnd:08X}.",
                code="CHILD_TARGET_LOST",
                details={"hwnd_hex": f"0x{hwnd:08X}", "target_hwnd_hex": f"0x{target_hwnd:08X}"},
            )
        pid_dword = wintypes.DWORD(0)
        target_tid = int(self._user32.GetWindowThreadProcessId(target_hwnd, ctypes.byref(pid_dword)) or 0)
        if target_tid <= 0 or int(pid_dword.value) != int(expected_pid):
            raise ShortcutError(
                f"Target control 0x{target_hwnd:08X} does not belong to expected PID {expected_pid}.",
                code="CHILD_TARGET_LOST",
                details={"target_hwnd_hex": f"0x{target_hwnd:08X}", "expected_pid": expected_pid},
            )
        if not self._is_window_responsive(target_hwnd, probe_ms):
            raise ShortcutError(
                f"Target window thread (HWND 0x{target_hwnd:08X}) is unresponsive; refusing thread-scoped chord delivery.",
                code="TARGET_UNRESPONSIVE",
                details={"target_hwnd_hex": f"0x{target_hwnd:08X}", "timeout_ms": probe_ms},
            )

        mod_vks: list[int] = []
        seen_vks: set[int] = set()
        for spec in modifier_specs:
            for vk in modifier_state_vks(spec):
                if 0 <= vk < 256 and vk not in seen_vks:
                    seen_vks.add(vk)
                    mod_vks.append(vk)

        result_box: list[_T] = []
        error_box: list[BaseException] = []

        def _worker() -> None:
            msg = wintypes.MSG()
            self._user32.PeekMessageW(ctypes.byref(msg), 0, 0, 0, PM_NOREMOVE)
            worker_tid = int(self._kernel32.GetCurrentThreadId() or 0)
            if worker_tid <= 0 or worker_tid == target_tid:
                error_box.append(
                    ShortcutError(
                        "Cannot attach a thread to itself for thread-scoped modifier delivery.",
                        code="MODIFIER_CHORD_DELIVERY_FAILED",
                    )
                )
                return
            if not self._user32.AttachThreadInput(worker_tid, target_tid, True):
                err = ctypes.get_last_error()
                error_box.append(
                    ShortcutError(
                        f"AttachThreadInput to allowlisted window thread failed (WinError {err}); "
                        "target may run at a higher integrity level (UIPI) or lack an input queue.",
                        code="MODIFIER_CHORD_DELIVERY_FAILED",
                        details={"target_hwnd_hex": f"0x{target_hwnd:08X}", "win_error": err},
                    )
                )
                return

            raised_vks: list[int] = []
            cleared = [False]
            attached_at = time.monotonic()

            def _clear_modifiers(*, settle: bool = False) -> None:
                if cleared[0]:
                    return
                cleared[0] = True
                if settle:
                    elapsed = time.monotonic() - attached_at
                    if elapsed < 0.015:
                        time.sleep(0.015 - elapsed)
                if raised_vks:
                    cur_state = (ctypes.c_ubyte * 256)()
                    if self._user32.GetKeyboardState(cur_state):
                        for vk in raised_vks:
                            cur_state[vk] &= 0x7F
                        self._user32.SetKeyboardState(cur_state)

            try:
                state = (ctypes.c_ubyte * 256)()
                if not self._user32.GetKeyboardState(state):
                    err = ctypes.get_last_error()
                    raise ShortcutError(
                        f"GetKeyboardState failed on attached allowlisted thread (WinError {err}).",
                        code="MODIFIER_CHORD_DELIVERY_FAILED",
                        details={"win_error": err},
                    )
                for vk in mod_vks:
                    if not (state[vk] & 0x80):
                        state[vk] |= 0x80
                        raised_vks.append(vk)
                if raised_vks and not self._user32.SetKeyboardState(state):
                    err = ctypes.get_last_error()
                    raised_vks.clear()
                    raise ShortcutError(
                        f"SetKeyboardState failed on attached allowlisted thread (WinError {err}).",
                        code="MODIFIER_CHORD_DELIVERY_FAILED",
                        details={"win_error": err},
                    )
                res = action(lambda: _clear_modifiers(settle=True))
                result_box.append(res)
            except BaseException as exc:
                error_box.append(exc)
            finally:
                _clear_modifiers(settle=False)
                self._user32.AttachThreadInput(worker_tid, target_tid, False)

        thread = threading.Thread(target=_worker, daemon=True)
        thread.start()
        thread.join()
        if error_box:
            raise error_box[0]
        return result_box[0]
