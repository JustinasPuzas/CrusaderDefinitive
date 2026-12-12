"""Core orchestration service for allowlist-scoped window inspection, capture, and input."""
from __future__ import annotations

import ctypes
from ctypes import wintypes
from datetime import datetime, timezone
import hashlib
import os
from pathlib import Path
import re
import secrets
import stat
import tempfile
import time
from typing import Any, Callable, Sequence

from .allowlist import WindowAllowlist, parse_window_ref
from .coordinates import (
    client_to_screen,
    parse_coordinate_space,
    resolve_client_point,
    resolve_crop_region,
)
from .errors import (
    CaptureError,
    FocusPolicyError,
    PathPolicyError,
    ValidationError,
    WindowNotFoundError,
    WindowStateError,
)
from .keys import (
    KeySpec,
    check_effective_chord,
    check_physical_modifiers_for_text,
    parse_hotkey,
    parse_key,
)
from .models import (
    CaptureMode,
    CropRegion,
    FocusPolicy,
    MouseButton,
    RawWindowRecord,
    WindowInfo,
)
from .png_codec import bgra_to_rgb, crop_rgb, encode_png_rgb, is_blank_black_rgb
from .safety import SafetyGuard
from .win32_backend import WindowBackend

_SAFE_FILENAME_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,119}$")
_INVALID_PATH_CHARS = frozenset('<>|?"*')
_RESERVED_WIN_NAMES = frozenset({
    "con", "prn", "aux", "nul",
    *(f"com{i}" for i in range(1, 10)),
    *(f"lpt{i}" for i in range(1, 10)),
})
_MAX_OUTPUT_PATH_LEN = 512
_FILE_ATTRIBUTE_DIRECTORY = 0x0010
_FILE_ATTRIBUTE_REPARSE_POINT = 0x0400

_FILE_LIST_DIRECTORY = 0x00000001
_SYNCHRONIZE = 0x00100000
_FILE_SHARE_READ = 0x00000001
_FILE_SHARE_WRITE = 0x00000002
_OPEN_EXISTING = 3
_FILE_FLAG_BACKUP_SEMANTICS = 0x02000000
_FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000
_INVALID_HANDLE_VALUE = ctypes.c_void_p(-1).value


class _FILETIME(ctypes.Structure):
    _fields_ = [
        ("dwLowDateTime", wintypes.DWORD),
        ("dwHighDateTime", wintypes.DWORD),
    ]


class _BY_HANDLE_FILE_INFORMATION(ctypes.Structure):
    _fields_ = [
        ("dwFileAttributes", wintypes.DWORD),
        ("ftCreationTime", _FILETIME),
        ("ftLastAccessTime", _FILETIME),
        ("ftLastWriteTime", _FILETIME),
        ("dwVolumeSerialNumber", wintypes.DWORD),
        ("nFileSizeHigh", wintypes.DWORD),
        ("nFileSizeLow", wintypes.DWORD),
        ("nNumberOfLinks", wintypes.DWORD),
        ("nFileIndexHigh", wintypes.DWORD),
        ("nFileIndexLow", wintypes.DWORD),
    ]


def default_screenshot_dir() -> Path:
    env_dir = os.environ.get("CRUSADER_GUI_MCP_SCREENSHOT_DIR", "").strip()
    if env_dir:
        return Path(env_dir).absolute()
    return (Path(tempfile.gettempdir()) / "crusader-gui-mcp-screenshots").absolute()


def _norm_case(path: Path) -> str:
    return os.path.normcase(str(path))


def _is_path_within(path: Path, root: Path) -> bool:
    norm_root = _norm_case(root)
    return any(_norm_case(parent) == norm_root for parent in path.parents)


def _is_link_or_reparse(path: Path) -> bool:
    try:
        st = os.lstat(path)
    except FileNotFoundError:
        return False
    if stat.S_ISLNK(st.st_mode):
        return True
    attrs = getattr(st, "st_file_attributes", 0)
    return bool(attrs & _FILE_ATTRIBUTE_REPARSE_POINT)


def _strip_win_extended_prefix(raw: str) -> str:
    if raw.startswith("\\\\?\\UNC\\"):
        return "\\\\" + raw[8:]
    if raw.startswith("\\\\?\\"):
        return raw[4:]
    return raw


def _kernel32():
    k = ctypes.WinDLL("kernel32", use_last_error=True)
    k.CreateFileW.argtypes = [
        wintypes.LPCWSTR,
        wintypes.DWORD,
        wintypes.DWORD,
        ctypes.c_void_p,
        wintypes.DWORD,
        wintypes.DWORD,
        wintypes.HANDLE,
    ]
    k.CreateFileW.restype = wintypes.HANDLE
    k.CloseHandle.argtypes = [wintypes.HANDLE]
    k.CloseHandle.restype = wintypes.BOOL
    k.GetFileInformationByHandle.argtypes = [
        wintypes.HANDLE,
        ctypes.POINTER(_BY_HANDLE_FILE_INFORMATION),
    ]
    k.GetFileInformationByHandle.restype = wintypes.BOOL
    k.GetFinalPathNameByHandleW.argtypes = [
        wintypes.HANDLE,
        wintypes.LPWSTR,
        wintypes.DWORD,
        wintypes.DWORD,
    ]
    k.GetFinalPathNameByHandleW.restype = wintypes.DWORD
    return k


def _final_path_for_handle(handle: int) -> Path | None:
    if os.name != "nt":
        return None
    k = _kernel32()
    buf_len = 2048
    buf = ctypes.create_unicode_buffer(buf_len)
    length = int(k.GetFinalPathNameByHandleW(handle, buf, buf_len, 0))
    if length == 0:
        return None
    if length >= buf_len:
        buf = ctypes.create_unicode_buffer(length + 1)
        length2 = int(k.GetFinalPathNameByHandleW(handle, buf, length + 1, 0))
        if length2 == 0 or length2 > length:
            return None
    return Path(_strip_win_extended_prefix(buf.value))


def _final_path_for_fd(fd: int) -> Path | None:
    if os.name != "nt":
        return None
    import msvcrt

    fh = msvcrt.get_osfhandle(fd)
    return _final_path_for_handle(fh)


def _open_pinned_dir_handle(
    path: Path,
    *,
    expected_root: Path | None = None,
    expected_parent: Path | None = None,
) -> tuple[int, Path]:
    """Open a non-reparse Windows directory handle omitting FILE_SHARE_DELETE to prevent rename/swap races."""
    k = _kernel32()
    handle = k.CreateFileW(
        str(path),
        _FILE_LIST_DIRECTORY | _SYNCHRONIZE,
        _FILE_SHARE_READ | _FILE_SHARE_WRITE,
        None,
        _OPEN_EXISTING,
        _FILE_FLAG_BACKUP_SEMANTICS | _FILE_FLAG_OPEN_REPARSE_POINT,
        None,
    )
    if handle in (None, 0, -1, _INVALID_HANDLE_VALUE):
        err = ctypes.get_last_error()
        raise PathPolicyError(
            f"Failed to pin screenshot directory '{path}' (WinError {err}).",
            details={"path": str(path), "win_error": err},
        )
    try:
        info = _BY_HANDLE_FILE_INFORMATION()
        if not k.GetFileInformationByHandle(handle, ctypes.byref(info)):
            err = ctypes.get_last_error()
            raise PathPolicyError(
                f"Failed to verify directory attributes for '{path}' (WinError {err}).",
                details={"path": str(path), "win_error": err},
            )
        attrs = int(info.dwFileAttributes)
        if attrs & _FILE_ATTRIBUTE_REPARSE_POINT:
            raise PathPolicyError(
                f"Refusing to traverse symlink/reparse point '{path}' inside screenshot directory.",
                details={"path": str(path)},
            )
        if not (attrs & _FILE_ATTRIBUTE_DIRECTORY):
            raise PathPolicyError(
                f"Path '{path}' is not a regular directory.",
                details={"path": str(path)},
            )
        final_path = _final_path_for_handle(handle)
        if final_path is None:
            raise PathPolicyError(
                f"Failed to resolve kernel final path for screenshot directory '{path}'; refusing write.",
                details={"path": str(path)},
            )
        if expected_parent is not None:
            if _norm_case(final_path.parent) != _norm_case(expected_parent):
                raise PathPolicyError(
                    f"Kernel-resolved directory '{final_path}' escaped pinned parent '{expected_parent}'.",
                    details={"path": str(final_path), "expected_parent": str(expected_parent)},
                )
        if expected_root is not None:
            if _norm_case(final_path) != _norm_case(expected_root) and not _is_path_within(
                final_path, expected_root
            ):
                raise PathPolicyError(
                    f"Kernel-resolved directory '{final_path}' escaped screenshot root '{expected_root}'.",
                    details={"path": str(final_path), "screenshot_dir": str(expected_root)},
                )
        return int(handle), final_path
    except BaseException:
        k.CloseHandle(handle)
        raise


def _assert_no_link_components(root: Path, relative_parts: tuple[str, ...]) -> None:
    """Reject any symlink or NTFS junction/reparse point from root down to the leaf."""
    if root.exists() and _is_link_or_reparse(root):
        raise PathPolicyError(
            f"Configured screenshot directory '{root}' must not be a symlink or reparse point."
        )
    cur = root
    for part in relative_parts:
        cur = cur / part
        if cur.exists() or _is_link_or_reparse(cur):
            if _is_link_or_reparse(cur):
                raise PathPolicyError(
                    f"Refusing to traverse or overwrite symlink/reparse point '{cur}' inside screenshot directory.",
                    details={"path": str(cur), "screenshot_dir": str(root)},
                )


def _validate_raw_output_path_syntax(raw_str: str) -> str:
    """Validate path string syntax strictly BEFORE touching pathlib.resolve() or the OS."""
    stripped = raw_str.strip()
    if not stripped:
        raise ValidationError("'output_path' must be a non-empty string path")
    if len(stripped) > _MAX_OUTPUT_PATH_LEN:
        raise PathPolicyError(f"'output_path' exceeds maximum length of {_MAX_OUTPUT_PATH_LEN} characters")
    if "\x00" in stripped or any(ord(ch) < 32 for ch in stripped):
        raise PathPolicyError("'output_path' must not contain NUL or control characters")
    if stripped.startswith(("\\\\", "//")):
        raise PathPolicyError("UNC/network paths are forbidden for screenshot 'output_path'")

    # Allow at most one leading Windows drive letter 'X:\' or 'X:/'; reject drive-relative 'C:foo' and ADS 'a:b'.
    remainder = stripped
    if len(stripped) >= 2 and stripped[0].isalpha() and stripped[1] == ":":
        if len(stripped) < 3 or stripped[2] not in ("\\", "/"):
            raise PathPolicyError("Drive-relative paths (e.g. 'C:file.png') are forbidden for 'output_path'")
        remainder = stripped[3:]
    if ":" in remainder:
        raise PathPolicyError("Colons / NTFS alternate data streams are forbidden in 'output_path'")
    if any(ch in _INVALID_PATH_CHARS for ch in remainder):
        raise PathPolicyError("'output_path' contains illegal Windows path characters")

    segments = [seg for seg in re.split(r"[\\/]+", remainder) if seg != ""]
    if not segments:
        raise PathPolicyError("'output_path' must name a PNG file inside the screenshot directory")
    for seg in segments:
        if seg in (".", ".."):
            raise PathPolicyError("Relative traversal segments ('.' or '..') are forbidden in 'output_path'")
        if seg.endswith((" ", ".")):
            raise PathPolicyError(f"Path component '{seg}' must not end with a space or dot")
        if Path(seg).stem.lower() in _RESERVED_WIN_NAMES:
            raise PathPolicyError(f"Reserved Windows name '{seg}' is not allowed in 'output_path'")
    if not segments[-1].lower().endswith(".png"):
        raise PathPolicyError("Screenshot output path must end with '.png'")
    return stripped


def _write_confined_png(root: Path, dest: Path, png_bytes: bytes) -> Path:
    """Write PNG bytes strictly confined inside root with kernel-pinned directory handles."""
    if root.exists() and _is_link_or_reparse(root):
        raise PathPolicyError(
            f"Configured screenshot directory '{root}' must not be a symlink or reparse point."
        )
    root.mkdir(parents=True, exist_ok=True)
    if _is_link_or_reparse(root):
        raise PathPolicyError(
            f"Configured screenshot directory '{root}' must not be a symlink or reparse point."
        )
    real_root = root.resolve()

    try:
        rel_parts = dest.relative_to(real_root).parts
    except ValueError as exc:
        raise PathPolicyError(
            f"Destination '{dest}' is outside screenshot directory '{real_root}'.",
            details={"screenshot_dir": str(real_root)},
        ) from exc

    if not rel_parts or any(part in ("", ".", "..") for part in rel_parts):
        raise PathPolicyError(f"Invalid destination path '{dest}'")

    pinned_handles: list[int] = []
    k = _kernel32() if os.name == "nt" else None
    try:
        if os.name == "nt":
            h_root, pinned_root = _open_pinned_dir_handle(real_root)
            pinned_handles.append(h_root)
        else:
            pinned_root = real_root

        cur = pinned_root
        for part in rel_parts[:-1]:
            nxt = cur / part
            if _is_link_or_reparse(nxt):
                raise PathPolicyError(
                    f"Refusing to traverse symlink/reparse point '{nxt}' inside screenshot directory.",
                    details={"path": str(nxt), "screenshot_dir": str(pinned_root)},
                )
            if not nxt.exists():
                nxt.mkdir(exist_ok=True)
            if os.name == "nt":
                h_dir, pinned_dir = _open_pinned_dir_handle(
                    nxt, expected_root=pinned_root, expected_parent=cur
                )
                pinned_handles.append(h_dir)
                cur = pinned_dir
            else:
                if _is_link_or_reparse(nxt) or not nxt.is_dir():
                    raise PathPolicyError(f"Parent '{nxt}' is not a regular directory.")
                cur = nxt

        leaf = cur / rel_parts[-1]
        if _is_link_or_reparse(leaf):
            raise PathPolicyError(
                f"Refusing to overwrite symlink/reparse point '{leaf}' inside screenshot directory.",
                details={"path": str(leaf), "screenshot_dir": str(pinned_root)},
            )
        if leaf.exists() and leaf.is_dir():
            raise PathPolicyError(f"Destination '{leaf}' is a directory, not a PNG file.")

        tmp_name = f".{leaf.name}.{os.getpid()}.{secrets.token_hex(6)}.tmp"
        tmp_path = cur / tmp_name
        open_flags = os.O_WRONLY | os.O_CREAT | os.O_EXCL | getattr(os, "O_BINARY", 0)
        fd = os.open(str(tmp_path), open_flags, 0o600)
        try:
            if os.name == "nt":
                final_open = _final_path_for_fd(fd)
                if final_open is None:
                    raise PathPolicyError(
                        "Failed to verify kernel final path for output file handle; refusing write.",
                        details={"screenshot_dir": str(pinned_root)},
                    )
                if _norm_case(final_open.parent) != _norm_case(cur) or not _is_path_within(
                    final_open, pinned_root
                ):
                    raise PathPolicyError(
                        f"Kernel-resolved output handle '{final_open}' escaped screenshot directory '{pinned_root}'.",
                        details={"path": str(final_open), "screenshot_dir": str(pinned_root)},
                    )
            with os.fdopen(fd, "wb") as handle:
                fd = -1
                handle.write(png_bytes)
                handle.flush()

            if _is_link_or_reparse(leaf):
                raise PathPolicyError(
                    f"Refusing to overwrite symlink/reparse point '{leaf}' inside screenshot directory.",
                    details={"path": str(leaf), "screenshot_dir": str(pinned_root)},
                )
            os.replace(tmp_path, leaf)
        except BaseException:
            if fd >= 0:
                try:
                    os.close(fd)
                except OSError:
                    pass
            try:
                tmp_path.unlink(missing_ok=True)
            except OSError:
                pass
            raise

        if _is_link_or_reparse(leaf):
            raise PathPolicyError(f"Final screenshot path '{leaf}' unexpectedly became a link/reparse point.")
        resolved_leaf = leaf.resolve()
        if _norm_case(resolved_leaf) == _norm_case(pinned_root) or not _is_path_within(
            resolved_leaf, pinned_root
        ):
            raise PathPolicyError(
                f"Final screenshot path '{resolved_leaf}' escaped '{pinned_root}'."
            )
        return resolved_leaf
    finally:
        if k is not None:
            for handle in reversed(pinned_handles):
                k.CloseHandle(handle)


def _parse_focus_policy(value: object) -> FocusPolicy:
    if value is None:
        return FocusPolicy.BACKGROUND_MESSAGE_ONLY
    if not isinstance(value, str):
        raise ValidationError(f"'focus_policy' must be a string, got {type(value).__name__}")
    try:
        return FocusPolicy(value.strip().lower())
    except ValueError as exc:
        valid = ", ".join(item.value for item in FocusPolicy)
        raise ValidationError(f"Invalid focus_policy '{value}'. Valid options: {valid}") from exc


def _parse_mouse_button(value: object) -> MouseButton:
    if value is None:
        return MouseButton.LEFT
    if not isinstance(value, str):
        raise ValidationError(f"'button' must be a string, got {type(value).__name__}")
    try:
        return MouseButton(value.strip().lower())
    except ValueError as exc:
        valid = ", ".join(item.value for item in MouseButton)
        raise ValidationError(f"Invalid button '{value}'. Valid options: {valid}") from exc


def _parse_capture_mode(value: object) -> CaptureMode:
    if value is None:
        return CaptureMode.AUTO
    if not isinstance(value, str):
        raise ValidationError(f"'capture_mode' must be a string, got {type(value).__name__}")
    try:
        return CaptureMode(value.strip().lower())
    except ValueError as exc:
        valid = ", ".join(item.value for item in CaptureMode)
        raise ValidationError(f"Invalid capture_mode '{value}'. Valid options: {valid}") from exc


def _require_bool(value: object, name: str, *, default: bool) -> bool:
    if value is None:
        return default
    if not isinstance(value, bool):
        raise ValidationError(f"'{name}' must be a boolean, got {type(value).__name__}")
    return value


def _require_int_range(value: object, name: str, *, default: int, min_val: int, max_val: int) -> int:
    if value is None:
        return default
    if isinstance(value, bool) or not isinstance(value, int):
        raise ValidationError(f"'{name}' must be an integer, got {type(value).__name__}")
    if not (min_val <= value <= max_val):
        raise ValidationError(f"'{name}' must be between {min_val} and {max_val}, got {value}")
    return value


def _validate_unicode_text(text: object) -> str:
    if not isinstance(text, str) or not text:
        raise ValidationError("'text' must be a non-empty string")
    if len(text) > 1000:
        raise ValidationError(f"'text' length exceeds 1000 character limit ({len(text)})")
    if "\x00" in text:
        raise ValidationError("'text' must not contain NUL bytes")
    try:
        text.encode("utf-8", errors="strict")
        text.encode("utf-16-le", errors="strict")
    except UnicodeEncodeError as exc:
        raise ValidationError(
            "'text' contains invalid Unicode surrogate code points and cannot be typed safely."
        ) from exc
    return text


class CrusaderGuiService:
    """Allowlist-scoped window inspection, screenshot capture, and safe input controller."""

    def __init__(
        self,
        backend: WindowBackend,
        *,
        allowlist: WindowAllowlist | None = None,
        safety: SafetyGuard | None = None,
        screenshot_dir: Path | None = None,
        allow_foreground_sendinput: bool = False,
        sleeper: Callable[[float], None] | None = None,
        clock: Callable[[], float] | None = None,
        now_utc: Callable[[], datetime] | None = None,
    ) -> None:
        self._backend = backend
        self._allowlist = allowlist or WindowAllowlist()
        self._allowlist.bind_process_lookup(backend.get_process_identity)
        self._allowlist.bind_loopback_listener_lookup(backend.get_loopback_listener_pid)
        self._safety = safety or SafetyGuard()
        self._screenshot_dir = Path(screenshot_dir or default_screenshot_dir()).absolute()
        self._allow_foreground_sendinput = bool(allow_foreground_sendinput)
        self._sleep = sleeper or time.sleep
        self._clock = clock or time.monotonic
        self._now_utc = now_utc or (lambda: datetime.now(timezone.utc))

    @property
    def allowlist(self) -> WindowAllowlist:
        return self._allowlist

    @property
    def safety(self) -> SafetyGuard:
        return self._safety

    @property
    def screenshot_dir(self) -> Path:
        return self._screenshot_dir

    @property
    def allow_foreground_sendinput(self) -> bool:
        return self._allow_foreground_sendinput

    def _sleep_ms(self, ms: int) -> None:
        if ms > 0:
            self._sleep(ms / 1000.0)

    def _require_policy_permitted(self, policy: FocusPolicy) -> None:
        """Fail closed on global desktop-stream SendInput unless explicitly enabled at server startup."""
        if policy != FocusPolicy.BACKGROUND_MESSAGE_ONLY and not self._allow_foreground_sendinput:
            raise FocusPolicyError(
                f"focus_policy='{policy.value}' requires global Windows SendInput, which is disabled by default "
                "because SendInput targets the shared desktop stream rather than a kernel-bound HWND. "
                "Use window-bound focus_policy='background_message_only', or restart the MCP server with "
                "--allow-foreground-sendinput for interactive Direct3D/Unity testing.",
                code="FOREGROUND_INPUT_DISABLED",
                details={
                    "focus_policy": policy.value,
                    "allow_foreground_sendinput": False,
                },
            )

    def _resolve_authorized_window(
        self,
        window_id: object,
        *,
        require_non_minimized: bool = False,
        require_visible: bool = False,
    ) -> tuple[RawWindowRecord, WindowInfo]:
        hwnd, expected_pid = parse_window_ref(window_id)
        record = self._backend.get_window_record(hwnd)
        if record is None:
            raise WindowNotFoundError(
                f"Window handle 0x{hwnd:08X} does not exist or has closed.",
                details={"hwnd": hwnd, "hwnd_hex": f"0x{hwnd:08X}"},
            )
        info = self._allowlist.authorize(record, expected_pid=expected_pid)
        if require_visible and not info.is_visible:
            raise WindowStateError(
                f"Allowlisted window {info.window_id} ('{info.title}') is not visible.",
                details={"window_id": info.window_id, "is_visible": False},
            )
        if require_non_minimized and info.is_minimized:
            raise WindowStateError(
                f"Allowlisted window {info.window_id} ('{info.title}') is minimized; restore it before capture or input.",
                details={"window_id": info.window_id, "is_minimized": True},
            )
        return record, info

    def _resolve_screenshot_path(
        self,
        info: WindowInfo,
        *,
        filename: object = None,
        output_path: object = None,
        ts: datetime,
    ) -> Path:
        if filename is not None and output_path is not None:
            raise ValidationError("Specify at most one of 'filename' or 'output_path', not both")

        raw_root = self._screenshot_dir
        if raw_root.exists() and _is_link_or_reparse(raw_root):
            raise PathPolicyError(
                f"Configured screenshot directory '{raw_root}' must not be a symlink or reparse point."
            )
        root = raw_root.resolve()

        if output_path is not None:
            if not isinstance(output_path, str):
                raise ValidationError("'output_path' must be a non-empty string path")
            clean_str = _validate_raw_output_path_syntax(output_path)
            raw_path = Path(clean_str)
            logical = raw_path if raw_path.is_absolute() else (root / raw_path)
            try:
                candidate = logical.resolve()
            except (OSError, ValueError) as exc:
                raise PathPolicyError(f"Invalid screenshot output path '{output_path}': {exc}") from exc
            if _norm_case(candidate) == _norm_case(root) or not _is_path_within(candidate, root):
                raise PathPolicyError(
                    f"Output path '{output_path}' resolves outside allowed screenshot directory '{root}'.",
                    details={"screenshot_dir": str(root)},
                )
            if candidate.suffix.lower() != ".png":
                raise PathPolicyError("Screenshot output path must end with '.png'")
            if candidate.stem.lower() in _RESERVED_WIN_NAMES:
                raise PathPolicyError(f"Reserved Windows filename '{candidate.name}' is not allowed")
            try:
                raw_rel = logical.relative_to(root).parts
                if any(part == ".." for part in raw_rel):
                    raise PathPolicyError(f"Parent traversal ('..') is forbidden in '{output_path}'")
                _assert_no_link_components(root, raw_rel)
            except ValueError:
                pass
            _assert_no_link_components(root, candidate.relative_to(root).parts)
            return candidate

        if filename is not None:
            if not isinstance(filename, str) or not filename.strip():
                raise ValidationError("'filename' must be a non-empty string")
            name = filename.strip()
            if "\x00" in name or "/" in name or "\\" in name or ".." in name or ":" in name:
                raise PathPolicyError("'filename' must be a plain basename without separators, ':', or '..'")
            if not name.lower().endswith(".png"):
                name = name + ".png"
            if not _SAFE_FILENAME_RE.match(name) or Path(name).stem.lower() in _RESERVED_WIN_NAMES:
                raise PathPolicyError(
                    f"Invalid screenshot filename '{filename}'. Use alphanumeric, '.', '_', or '-' characters."
                )
            raw_target = root / name
            _assert_no_link_components(root, (name,))
            try:
                candidate = raw_target.resolve()
            except (OSError, ValueError) as exc:
                raise PathPolicyError(f"Invalid screenshot filename '{filename}': {exc}") from exc
            if _norm_case(candidate) == _norm_case(root) or not _is_path_within(candidate, root):
                raise PathPolicyError(
                    f"Screenshot filename '{filename}' resolves outside allowed screenshot directory '{root}'.",
                    details={"screenshot_dir": str(root)},
                )
            return candidate

        stamp = ts.strftime("%Y%m%dT%H%M%S_%fZ")
        slug = re.sub(r"[^a-z0-9]+", "_", info.matched_rule.lower()).strip("_") or "window"
        auto_name = f"{slug}_0x{info.hwnd:08X}_{stamp}.png"
        _assert_no_link_components(root, (auto_name,))
        return (root / auto_name).resolve()

    def _assert_foreground_safety(
        self,
        live: WindowInfo,
        *,
        client_point: tuple[int, int] | None = None,
        check_mouse_capture: bool = False,
    ) -> tuple[int, int] | None:
        fg = self._backend.get_foreground_hwnd()
        if fg != live.hwnd:
            raise FocusPolicyError(
                f"Allowlisted window {live.window_id} ('{live.title}') is not the foreground window.",
                details={
                    "window_id": live.window_id,
                    "foreground_hwnd_hex": f"0x{fg:08X}",
                },
            )
        if check_mouse_capture:
            gui_state = self._backend.get_foreground_gui_state()
            if gui_state is None:
                raise FocusPolicyError(
                    "Unable to determine foreground mouse-capture/UI state via GetGUIThreadInfo; "
                    "failing closed before foreground SendInput.",
                    code="CAPTURE_STATE_INDETERMINATE",
                    details={"window_id": live.window_id},
                )
            cap_hwnd, menu_hwnd, movesize_hwnd = gui_state
            if cap_hwnd != 0 and not self._backend.is_descendant_or_self(
                live.hwnd, cap_hwnd, expected_pid=live.pid
            ):
                raise FocusPolicyError(
                    f"Another window (HWND 0x{cap_hwnd:08X}) currently holds mouse capture; "
                    "refusing to inject foreground pointer input.",
                    code="MOUSE_CAPTURE_CONFLICT",
                    details={"window_id": live.window_id, "capture_hwnd_hex": f"0x{cap_hwnd:08X}"},
                )
            if menu_hwnd != 0 and not self._backend.is_descendant_or_self(
                live.hwnd, menu_hwnd, expected_pid=live.pid
            ):
                raise FocusPolicyError(
                    f"Another window (HWND 0x{menu_hwnd:08X}) currently owns an active OS menu loop; "
                    "refusing foreground input.",
                    code="FOREGROUND_MENU_CONFLICT",
                    details={"window_id": live.window_id, "menu_hwnd_hex": f"0x{menu_hwnd:08X}"},
                )
            if movesize_hwnd != 0 and not self._backend.is_descendant_or_self(
                live.hwnd, movesize_hwnd, expected_pid=live.pid
            ):
                raise FocusPolicyError(
                    f"Another window (HWND 0x{movesize_hwnd:08X}) is in a move/size loop; "
                    "refusing foreground input.",
                    code="FOREGROUND_MOVESIZE_CONFLICT",
                    details={"window_id": live.window_id, "movesize_hwnd_hex": f"0x{movesize_hwnd:08X}"},
                )

        if client_point is None:
            return None
        cx, cy = client_point
        if cx < 0 or cy < 0 or cx >= live.client_rect.width or cy >= live.client_rect.height:
            raise FocusPolicyError(
                f"Client point ({cx}, {cy}) is outside live window bounds "
                f"{live.client_rect.width}x{live.client_rect.height}; aborted safely.",
                details={
                    "window_id": live.window_id,
                    "client_point": {"x": cx, "y": cy},
                    "client_size": {"width": live.client_rect.width, "height": live.client_rect.height},
                },
            )
        sx, sy = client_to_screen(cx, cy, live.client_rect)
        hit_root = self._backend.get_root_hwnd_at_point(sx, sy)
        if hit_root != live.hwnd:
            raise FocusPolicyError(
                f"Target point ({sx}, {sy}) is obstructed by another window (root HWND 0x{hit_root:08X}); "
                "refusing to inject pointer input.",
                details={
                    "window_id": live.window_id,
                    "screen_point": {"x": sx, "y": sy},
                    "obstructing_hwnd_hex": f"0x{hit_root:08X}",
                },
            )
        return sx, sy

    def _revalidate_live_target(
        self,
        window_id: str,
        policy: FocusPolicy,
        *,
        client_point: tuple[int, int] | None = None,
        bg_target_hwnd: int | None = None,
        check_mouse_capture: bool = False,
    ) -> tuple[WindowInfo, tuple[int, int] | None]:
        """Re-verify kill-switch, live allowlist/PID/title/launcher identity, focus/capture, and child ownership."""
        self._safety.check_kill_switch()
        _, live = self._resolve_authorized_window(
            window_id, require_non_minimized=True, require_visible=True
        )
        if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
            if bg_target_hwnd is not None and not self._backend.is_descendant_or_self(
                live.hwnd, bg_target_hwnd, expected_pid=live.pid
            ):
                raise FocusPolicyError(
                    f"Pinned background control 0x{bg_target_hwnd:08X} is no longer owned by "
                    f"allowlisted window {live.window_id} (PID {live.pid}); aborted safely.",
                    code="CHILD_TARGET_LOST",
                    details={
                        "window_id": live.window_id,
                        "target_hwnd_hex": f"0x{bg_target_hwnd:08X}",
                    },
                )
            if client_point is None:
                return live, None
            cx, cy = client_point
            if cx < 0 or cy < 0 or cx >= live.client_rect.width or cy >= live.client_rect.height:
                raise FocusPolicyError(
                    f"Client point ({cx}, {cy}) is outside live window bounds "
                    f"{live.client_rect.width}x{live.client_rect.height}; aborted safely.",
                    details={
                        "window_id": live.window_id,
                        "client_point": {"x": cx, "y": cy},
                        "client_size": {"width": live.client_rect.width, "height": live.client_rect.height},
                    },
                )
            return live, client_to_screen(cx, cy, live.client_rect)

        screen_pt = self._assert_foreground_safety(
            live,
            client_point=client_point,
            check_mouse_capture=check_mouse_capture,
        )
        return live, screen_pt

    def _prepare_target(
        self,
        info: WindowInfo,
        policy: FocusPolicy,
        *,
        client_point: tuple[int, int] | None = None,
        check_mouse_capture: bool = False,
    ) -> tuple[WindowInfo, dict[str, Any], tuple[int, int] | None]:
        """Enforce focus_policy and live unobstructed hit-testing before input delivery."""
        focus_changed = False
        live_info = info

        if policy == FocusPolicy.ACTIVATE_ALLOWLISTED:
            fg = self._backend.get_foreground_hwnd()
            if fg != live_info.hwnd:
                if not self._backend.activate_window(live_info.hwnd):
                    raise FocusPolicyError(
                        f"Failed to activate allowlisted window {live_info.window_id} ('{live_info.title}') into foreground.",
                        details={"window_id": live_info.window_id, "focus_policy": policy.value},
                    )
                focus_changed = True

        live_info, screen_point = self._revalidate_live_target(
            live_info.window_id,
            policy,
            client_point=client_point,
            check_mouse_capture=check_mouse_capture,
        )
        return (
            live_info,
            {
                "focus_policy": policy.value,
                "focus_changed": focus_changed,
                "delivery_method": (
                    "background_post_message"
                    if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY
                    else "foreground_send_input"
                ),
            },
            screen_point,
        )

    def _resolve_bg_keyboard_target(self, live: WindowInfo) -> int:
        """Resolve an authorized same-PID focused descendant for background keyboard messages, or fail closed."""
        focus_hwnd, _ = self._backend.get_thread_gui_info(live.hwnd)
        if focus_hwnd != 0:
            if self._backend.is_descendant_or_self(live.hwnd, focus_hwnd, expected_pid=live.pid):
                return focus_hwnd
            raise FocusPolicyError(
                f"Thread keyboard focus (HWND 0x{focus_hwnd:08X}) is not a same-PID descendant of "
                f"allowlisted {live.window_id}; refusing background keyboard delivery.",
                code="BACKGROUND_FOCUS_UNAVAILABLE",
                details={
                    "window_id": live.window_id,
                    "focus_hwnd_hex": f"0x{focus_hwnd:08X}",
                },
            )
        if not self._backend.has_child_windows(live.hwnd):
            return live.hwnd
        raise FocusPolicyError(
            f"Allowlisted window {live.window_id} ('{live.title}') has child controls but no active "
            "focused control reported by GetGUIThreadInfo; background PostMessage keyboard delivery "
            "cannot target an unfocused child control reliably.",
            code="BACKGROUND_FOCUS_UNAVAILABLE",
            details={"window_id": live.window_id},
        )

    def _assert_foreground_keyboard_safe(
        self,
        specs: Sequence[KeySpec] | None = None,
        *,
        is_text: bool = False,
    ) -> None:
        """Fail closed if live physical OS modifiers combine with input into a blocked chord."""
        held = self._backend.get_active_modifier_vks()
        if is_text:
            check_physical_modifiers_for_text(held)
        if specs:
            check_effective_chord(specs, held_modifier_vks=held)

    def _revalidate_keyboard_step(
        self,
        window_id: str,
        policy: FocusPolicy,
        pinned_bg_target: int | None,
        *,
        specs: Sequence[KeySpec] | None = None,
        is_text: bool = False,
    ) -> WindowInfo:
        """Unified per-step revalidation for press_key, hotkey, and type_text.

        In background mode, re-verifies BOTH live allowlist/PID AND that the focused child control
        has not moved to a different control since the action started.
        """
        live, _ = self._revalidate_live_target(
            window_id, policy, bg_target_hwnd=pinned_bg_target, check_mouse_capture=False
        )
        if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
            current_target = self._resolve_bg_keyboard_target(live)
            if pinned_bg_target is not None and current_target != pinned_bg_target:
                raise FocusPolicyError(
                    f"Focused background control changed mid-action from 0x{pinned_bg_target:08X} "
                    f"to 0x{current_target:08X}; aborted safely to avoid typing into the wrong control.",
                    code="BACKGROUND_FOCUS_CHANGED",
                    details={
                        "window_id": live.window_id,
                        "initial_target_hwnd_hex": f"0x{pinned_bg_target:08X}",
                        "current_target_hwnd_hex": f"0x{current_target:08X}",
                    },
                )
            return live

        self._assert_foreground_keyboard_safe(specs, is_text=is_text)
        return live

    def _can_safely_release_bg(self, hwnd: int, expected_pid: int, target_hwnd: int) -> bool:
        """Confirm root HWND still belongs to the same PID and still owns target_hwnd before posting release."""
        rec = self._backend.get_window_record(hwnd)
        if rec is None or rec.pid != expected_pid:
            return False
        return self._backend.is_descendant_or_self(hwnd, target_hwnd, expected_pid=expected_pid)

    def _release_pressed_keys(
        self,
        live_info: WindowInfo,
        policy: FocusPolicy,
        pressed: Sequence[KeySpec],
        *,
        bg_target: int | None = None,
        step_delay_ms: int = 0,
        aborted: bool = False,
    ) -> None:
        """Attempt independent release of EVERY held key even if one release call fails."""
        first_error: OSError | None = None
        for spec in reversed(pressed):
            try:
                if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
                    if bg_target is not None and self._can_safely_release_bg(
                        live_info.hwnd, live_info.pid, bg_target
                    ):
                        self._backend.post_key(live_info.hwnd, spec, down=False, target_hwnd=bg_target)
                else:
                    self._backend.send_key(spec, down=False)
            except OSError as exc:
                if first_error is None:
                    first_error = exc
            if step_delay_ms > 0:
                self._sleep_ms(step_delay_ms)
        if first_error is not None and not aborted:
            raise first_error

    def _release_foreground_button_safely(
        self,
        window_id: str,
        policy: FocusPolicy,
        client_point: tuple[int, int],
        button: MouseButton,
    ) -> bool:
        """Release a held foreground button; returns True if released on verified client, False if emergency state recovery."""
        try:
            _, pt = self._revalidate_live_target(
                window_id, policy, client_point=client_point, check_mouse_capture=True
            )
            if pt is not None:
                self._backend.send_mouse_move_and_button(pt[0], pt[1], button, down=False)
                return True
        except Exception:
            pass
        # Explicit state recovery: release virtual button state without moving cursor to avoid stuck button.
        self._backend.send_mouse_button(button, down=False)
        return False

    def _execute_button_tap(
        self,
        info: WindowInfo,
        client_x: int,
        client_y: int,
        button: MouseButton,
        *,
        hold_ms: int,
        policy: FocusPolicy,
        double_click_msg: bool = False,
        bg_target: int | None = None,
    ) -> tuple[int, int]:
        """Unified press/hold/release lifecycle with live revalidation and guaranteed button-up cleanup."""
        if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
            target = (
                bg_target
                if bg_target is not None
                else self._backend.resolve_background_target(info.hwnd, client_x, client_y)
            )
            live, screen_pt = self._revalidate_live_target(
                info.window_id, policy, client_point=(client_x, client_y), bg_target_hwnd=target
            )
            assert screen_pt is not None
            self._backend.post_mouse_move(live.hwnd, client_x, client_y, target_hwnd=target)
            self._backend.post_mouse_button(
                live.hwnd,
                client_x,
                client_y,
                button,
                down=True,
                double_click=double_click_msg,
                target_hwnd=target,
            )
            aborted = False
            try:
                self._sleep_ms(hold_ms)
            except BaseException:
                aborted = True
                raise
            finally:
                if self._can_safely_release_bg(live.hwnd, live.pid, target):
                    try:
                        self._backend.post_mouse_button(
                            live.hwnd, client_x, client_y, button, down=False, target_hwnd=target
                        )
                    except OSError:
                        if not aborted:
                            raise
            return screen_pt

        _, screen_pt = self._revalidate_live_target(
            info.window_id, policy, client_point=(client_x, client_y), check_mouse_capture=True
        )
        assert screen_pt is not None
        sx, sy = screen_pt
        if hold_ms == 0:
            # Zero-hold foreground tap: single atomic SendInput(3, [MOVE, DOWN, UP]) syscall.
            self._backend.send_mouse_click_atomic(sx, sy, button)
            return sx, sy

        self._backend.send_mouse_move_and_button(sx, sy, button, down=True)
        aborted = False
        try:
            self._sleep_ms(hold_ms)
        except BaseException:
            aborted = True
            raise
        finally:
            try:
                self._release_foreground_button_safely(info.window_id, policy, (client_x, client_y), button)
            except OSError:
                if not aborted:
                    raise
        return sx, sy

    # ------------------------------------------------------------------
    # Discovery & Status Tools
    # ------------------------------------------------------------------

    def list_game_windows(self, *, include_minimized: object = True) -> dict[str, Any]:
        inc_min = _require_bool(include_minimized, "include_minimized", default=True)
        windows: list[dict[str, Any]] = []
        for record in self._backend.enumerate_windows():
            if not record.is_visible:
                continue
            if not inc_min and record.is_minimized:
                continue
            rule = self._allowlist.match(record)
            if rule is None:
                continue
            info = self._allowlist.authorize(record, expected_pid=record.pid)
            windows.append(info.to_dict())
        windows.sort(key=lambda w: (w["matched_rule"], not w["is_foreground"], w["hwnd"]))
        result: dict[str, Any] = {
            "ok": True,
            "count": len(windows),
            "windows": windows,
            "allowlist_rules": [
                {"name": r.name, "description": r.description} for r in self._allowlist.rules
            ],
        }
        notices = self._allowlist.collect_loader_automation_notices()
        if notices:
            result["loader_automation_notices"] = notices
        return result

    def get_window_info(self, *, window_id: object) -> dict[str, Any]:
        _, info = self._resolve_authorized_window(window_id)
        return {
            "ok": True,
            "window": info.to_dict(),
        }

    def get_safety_status(self) -> dict[str, Any]:
        return {
            "ok": True,
            "safety": self._safety.status(),
            "screenshot_dir": str(self._screenshot_dir),
            "wgc_available": self._backend.supports_wgc(),
            "default_focus_policy": FocusPolicy.BACKGROUND_MESSAGE_ONLY.value,
            "foreground_sendinput_enabled": self._allow_foreground_sendinput,
            "loader_automation_notices": self._allowlist.collect_loader_automation_notices(),
            "allowlist_rules": [
                {
                    "name": r.name,
                    "description": r.description,
                    "exact_titles": list(r.exact_titles),
                    "title_prefixes": list(r.title_prefixes),
                    "class_names": list(r.class_names),
                    "process_names": list(r.process_names),
                    "require_game_install": r.require_game_install,
                    "require_loader_browser": r.require_loader_browser,
                    "require_loader_picker": r.require_loader_picker,
                    "require_harness_marker": r.require_harness_marker,
                }
                for r in self._allowlist.rules
            ],
        }

    # ------------------------------------------------------------------
    # Screenshot Capture (Strictly Window-Scoped; Zero Desktop BitBlt)
    # ------------------------------------------------------------------

    def capture_screenshot(
        self,
        *,
        window_id: object,
        region: dict[str, Any] | None = None,
        coordinate_space: object = "client_px",
        filename: object = None,
        output_path: object = None,
        capture_mode: object = "auto",
    ) -> dict[str, Any]:
        coord_space = parse_coordinate_space(coordinate_space)
        mode = _parse_capture_mode(capture_mode)

        before_rec, before_info = self._resolve_authorized_window(
            window_id, require_non_minimized=True, require_visible=True
        )
        cw, ch = before_info.client_rect.width, before_info.client_rect.height
        if cw <= 0 or ch <= 0:
            raise WindowStateError(
                f"Allowlisted window {before_info.window_id} has empty client area ({cw}x{ch}).",
                details={"window_id": before_info.window_id},
            )

        crop: CropRegion | None = None
        if region is not None:
            crop = resolve_crop_region(
                region,
                client_width=cw,
                client_height=ch,
                dpi_scale=before_info.dpi_scale,
                coordinate_space=coord_space,
            )

        ts = self._now_utc()
        dest_path = self._resolve_screenshot_path(
            before_info, filename=filename, output_path=output_path, ts=ts
        )

        frame = self._backend.capture_window(before_rec, mode=mode)

        # Re-authorize and verify geometry/DPI invariance so frame, crop, and metadata never disagree.
        after_rec, after_info = self._resolve_authorized_window(
            before_info.window_id, require_non_minimized=True, require_visible=True
        )
        if (
            after_rec.client_rect != before_rec.client_rect
            or after_rec.dpi != before_rec.dpi
            or frame.width != cw
            or frame.height != ch
        ):
            raise CaptureError(
                f"Window {before_info.window_id} geometry or DPI changed during capture; "
                "discarded frame to prevent mismatched crop or metadata.",
                code="WINDOW_STATE_CHANGED",
                details={
                    "window_id": before_info.window_id,
                    "before_client": before_rec.client_rect.to_dict(),
                    "after_client": after_rec.client_rect.to_dict(),
                    "before_dpi": before_rec.dpi,
                    "after_dpi": after_rec.dpi,
                    "frame_size": {"width": frame.width, "height": frame.height},
                },
            )

        rgb = bgra_to_rgb(frame.bgra, frame.width, frame.height)
        out_w, out_h = frame.width, frame.height
        if crop is not None:
            if crop.x + crop.width > frame.width or crop.y + crop.height > frame.height:
                raise CaptureError(
                    f"Crop region {crop.to_dict()} exceeds captured frame {frame.width}x{frame.height}"
                )
            rgb = crop_rgb(rgb, frame.width, frame.height, crop)
            out_w, out_h = crop.width, crop.height

        blank = is_blank_black_rgb(rgb)
        png_bytes = encode_png_rgb(rgb, out_w, out_h)
        written_path = _write_confined_png(self._screenshot_dir, dest_path, png_bytes)

        return {
            "ok": True,
            "window_id": after_info.window_id,
            "title": after_info.title,
            "path": str(written_path),
            "width": out_w,
            "height": out_h,
            "client_width": frame.width,
            "client_height": frame.height,
            "crop_region": crop.to_dict() if crop is not None else None,
            "dpi": after_info.dpi,
            "dpi_scale": after_info.dpi_scale,
            "capture_method": frame.method,
            "foreground_required": frame.foreground_required,
            "focus_changed": frame.focus_changed,
            "is_blank_frame": blank,
            "warning": frame.warning,
            "bytes": len(png_bytes),
            "sha256": hashlib.sha256(png_bytes).hexdigest(),
            "timestamp_utc": ts.isoformat(),
        }

    # ------------------------------------------------------------------
    # Mouse Input Tools
    # ------------------------------------------------------------------

    def move_mouse(
        self,
        *,
        window_id: object,
        x: object,
        y: object,
        coordinate_space: object = "client_px",
        focus_policy: object = "background_message_only",
    ) -> dict[str, Any]:
        coord_space = parse_coordinate_space(coordinate_space)
        policy = _parse_focus_policy(focus_policy)
        self._require_policy_permitted(policy)
        _, info = self._resolve_authorized_window(
            window_id, require_non_minimized=True, require_visible=True
        )
        cx, cy = resolve_client_point(
            x,
            y,
            client_width=info.client_rect.width,
            client_height=info.client_rect.height,
            dpi_scale=info.dpi_scale,
            coordinate_space=coord_space,
        )

        budget = self._safety.acquire_action_slot("move_mouse")
        live_info, delivery, screen_pt = self._prepare_target(
            info, policy, client_point=(cx, cy), check_mouse_capture=True
        )
        assert screen_pt is not None
        sx, sy = screen_pt

        if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
            target = self._backend.resolve_background_target(live_info.hwnd, cx, cy)
            live_info, screen_pt = self._revalidate_live_target(
                live_info.window_id, policy, client_point=(cx, cy), bg_target_hwnd=target
            )
            assert screen_pt is not None
            sx, sy = screen_pt
            self._backend.post_mouse_move(live_info.hwnd, cx, cy, target_hwnd=target)
        else:
            self._backend.send_mouse_move(sx, sy)

        return {
            "ok": True,
            "action": "move_mouse",
            "window_id": live_info.window_id,
            "client_point": {"x": cx, "y": cy},
            "screen_point": {"x": sx, "y": sy},
            "dpi_scale": live_info.dpi_scale,
            **delivery,
            "safety": budget,
        }

    def click(
        self,
        *,
        window_id: object,
        x: object,
        y: object,
        coordinate_space: object = "client_px",
        button: object = "left",
        hold_ms: object = 25,
        focus_policy: object = "background_message_only",
    ) -> dict[str, Any]:
        coord_space = parse_coordinate_space(coordinate_space)
        btn = _parse_mouse_button(button)
        hold = _require_int_range(hold_ms, "hold_ms", default=25, min_val=0, max_val=5000)
        policy = _parse_focus_policy(focus_policy)
        self._require_policy_permitted(policy)

        _, info = self._resolve_authorized_window(
            window_id, require_non_minimized=True, require_visible=True
        )
        cx, cy = resolve_client_point(
            x,
            y,
            client_width=info.client_rect.width,
            client_height=info.client_rect.height,
            dpi_scale=info.dpi_scale,
            coordinate_space=coord_space,
        )

        budget = self._safety.acquire_action_slot("click")
        live_info, delivery, _ = self._prepare_target(
            info, policy, client_point=(cx, cy), check_mouse_capture=True
        )
        sx, sy = self._execute_button_tap(live_info, cx, cy, btn, hold_ms=hold, policy=policy)

        return {
            "ok": True,
            "action": "click",
            "button": btn.value,
            "window_id": live_info.window_id,
            "client_point": {"x": cx, "y": cy},
            "screen_point": {"x": sx, "y": sy},
            "hold_ms": hold,
            "dpi_scale": live_info.dpi_scale,
            **delivery,
            "safety": budget,
        }

    def right_click(
        self,
        *,
        window_id: object,
        x: object,
        y: object,
        coordinate_space: object = "client_px",
        hold_ms: object = 25,
        focus_policy: object = "background_message_only",
    ) -> dict[str, Any]:
        result = self.click(
            window_id=window_id,
            x=x,
            y=y,
            coordinate_space=coordinate_space,
            button="right",
            hold_ms=hold_ms,
            focus_policy=focus_policy,
        )
        result["action"] = "right_click"
        return result

    def double_click(
        self,
        *,
        window_id: object,
        x: object,
        y: object,
        coordinate_space: object = "client_px",
        button: object = "left",
        interval_ms: object = 60,
        hold_ms: object = 20,
        focus_policy: object = "background_message_only",
    ) -> dict[str, Any]:
        coord_space = parse_coordinate_space(coordinate_space)
        btn = _parse_mouse_button(button)
        interval = _require_int_range(interval_ms, "interval_ms", default=60, min_val=0, max_val=1000)
        hold = _require_int_range(hold_ms, "hold_ms", default=20, min_val=0, max_val=2000)
        policy = _parse_focus_policy(focus_policy)
        self._require_policy_permitted(policy)

        max_dbl_ms: int | None = None
        if policy != FocusPolicy.BACKGROUND_MESSAGE_ONLY:
            max_dbl_ms = self._backend.get_double_click_time_ms()
            if hold + interval > max_dbl_ms:
                raise ValidationError(
                    f"Foreground double_click timing (hold_ms={hold} + interval_ms={interval} = {hold + interval}ms) "
                    f"exceeds Windows GetDoubleClickTime() ({max_dbl_ms}ms); reduce hold_ms/interval_ms or invoke click twice.",
                    details={
                        "hold_ms": hold,
                        "interval_ms": interval,
                        "double_click_time_ms": max_dbl_ms,
                    },
                )

        _, info = self._resolve_authorized_window(
            window_id, require_non_minimized=True, require_visible=True
        )
        cx, cy = resolve_client_point(
            x,
            y,
            client_width=info.client_rect.width,
            client_height=info.client_rect.height,
            dpi_scale=info.dpi_scale,
            coordinate_space=coord_space,
        )

        budget = self._safety.acquire_action_slot("double_click")
        live_info, delivery, _ = self._prepare_target(
            info, policy, client_point=(cx, cy), check_mouse_capture=True
        )

        bg_target = (
            self._backend.resolve_background_target(live_info.hwnd, cx, cy)
            if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY
            else None
        )
        t_start = self._clock()
        sx, sy = self._execute_button_tap(
            live_info, cx, cy, btn, hold_ms=hold, policy=policy, double_click_msg=False, bg_target=bg_target
        )
        self._sleep_ms(interval)
        elapsed_ms = int(round((self._clock() - t_start) * 1000.0))
        sx, sy = self._execute_button_tap(
            live_info, cx, cy, btn, hold_ms=hold, policy=policy, double_click_msg=True, bg_target=bg_target
        )

        result: dict[str, Any] = {
            "ok": True,
            "action": "double_click",
            "button": btn.value,
            "window_id": live_info.window_id,
            "client_point": {"x": cx, "y": cy},
            "screen_point": {"x": sx, "y": sy},
            "interval_ms": interval,
            "hold_ms": hold,
            "dpi_scale": live_info.dpi_scale,
            **delivery,
            "safety": budget,
        }
        if max_dbl_ms is not None:
            result["double_click_time_ms"] = max_dbl_ms
            result["elapsed_between_downs_ms"] = elapsed_ms
            result["within_double_click_time"] = elapsed_ms <= max_dbl_ms
        return result

    def drag(
        self,
        *,
        window_id: object,
        start_x: object,
        start_y: object,
        end_x: object,
        end_y: object,
        coordinate_space: object = "client_px",
        button: object = "left",
        steps: object = 12,
        duration_ms: object = 200,
        hold_ms: object = 30,
        focus_policy: object = "background_message_only",
    ) -> dict[str, Any]:
        coord_space = parse_coordinate_space(coordinate_space)
        btn = _parse_mouse_button(button)
        step_count = _require_int_range(steps, "steps", default=12, min_val=1, max_val=200)
        duration = _require_int_range(duration_ms, "duration_ms", default=200, min_val=0, max_val=10000)
        hold = _require_int_range(hold_ms, "hold_ms", default=30, min_val=0, max_val=5000)
        policy = _parse_focus_policy(focus_policy)
        self._require_policy_permitted(policy)

        _, info = self._resolve_authorized_window(
            window_id, require_non_minimized=True, require_visible=True
        )
        scx, scy = resolve_client_point(
            start_x,
            start_y,
            client_width=info.client_rect.width,
            client_height=info.client_rect.height,
            dpi_scale=info.dpi_scale,
            coordinate_space=coord_space,
        )
        ecx, ecy = resolve_client_point(
            end_x,
            end_y,
            client_width=info.client_rect.width,
            client_height=info.client_rect.height,
            dpi_scale=info.dpi_scale,
            coordinate_space=coord_space,
        )

        budget = self._safety.acquire_action_slot("drag")
        live_info, delivery, start_screen = self._prepare_target(
            info, policy, client_point=(scx, scy), check_mouse_capture=True
        )
        assert start_screen is not None
        ssx, ssy = start_screen
        _, end_screen = self._revalidate_live_target(
            live_info.window_id, policy, client_point=(ecx, ecy), check_mouse_capture=True
        )
        assert end_screen is not None
        esx, esy = end_screen

        step_delay = (duration / step_count) if step_count > 0 else 0.0
        if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
            gesture_target = self._backend.resolve_background_target(live_info.hwnd, scx, scy)
            self._revalidate_live_target(
                live_info.window_id, policy, client_point=(scx, scy), bg_target_hwnd=gesture_target
            )
            self._backend.post_mouse_move(live_info.hwnd, scx, scy, target_hwnd=gesture_target)
            self._backend.post_mouse_button(
                live_info.hwnd, scx, scy, btn, down=True, target_hwnd=gesture_target
            )
            last_x, last_y = scx, scy
            aborted = False
            try:
                self._sleep_ms(hold)
                for idx in range(1, step_count + 1):
                    t = idx / step_count
                    next_x = int(round(scx + (ecx - scx) * t))
                    next_y = int(round(scy + (ecy - scy) * t))
                    self._revalidate_live_target(
                        live_info.window_id,
                        policy,
                        client_point=(next_x, next_y),
                        bg_target_hwnd=gesture_target,
                    )
                    last_x, last_y = next_x, next_y
                    self._backend.post_mouse_move(
                        live_info.hwnd,
                        last_x,
                        last_y,
                        held_button=btn,
                        target_hwnd=gesture_target,
                    )
                    if step_delay > 0:
                        self._sleep(step_delay / 1000.0)
            except BaseException:
                aborted = True
                raise
            finally:
                if self._can_safely_release_bg(live_info.hwnd, live_info.pid, gesture_target):
                    try:
                        self._backend.post_mouse_button(
                            live_info.hwnd, last_x, last_y, btn, down=False, target_hwnd=gesture_target
                        )
                    except OSError:
                        if not aborted:
                            raise
        else:
            _, start_pt = self._revalidate_live_target(
                live_info.window_id, policy, client_point=(scx, scy), check_mouse_capture=True
            )
            assert start_pt is not None
            ssx, ssy = start_pt
            self._backend.send_mouse_move_and_button(ssx, ssy, btn, down=True)
            last_cx, last_cy = scx, scy
            last_sx, last_sy = ssx, ssy
            aborted = False
            try:
                self._sleep_ms(hold)
                for idx in range(1, step_count + 1):
                    t = idx / step_count
                    cur_cx = int(round(scx + (ecx - scx) * t))
                    cur_cy = int(round(scy + (ecy - scy) * t))
                    _, step_pt = self._revalidate_live_target(
                        live_info.window_id, policy, client_point=(cur_cx, cur_cy), check_mouse_capture=True
                    )
                    assert step_pt is not None
                    last_cx, last_cy = cur_cx, cur_cy
                    last_sx, last_sy = step_pt
                    self._backend.send_mouse_move(last_sx, last_sy)
                    if step_delay > 0:
                        self._sleep(step_delay / 1000.0)
            except BaseException:
                aborted = True
                raise
            finally:
                try:
                    self._release_foreground_button_safely(
                        live_info.window_id, policy, (last_cx, last_cy), btn
                    )
                except OSError:
                    if not aborted:
                        raise
            esx, esy = last_sx, last_sy

        return {
            "ok": True,
            "action": "drag",
            "button": btn.value,
            "window_id": live_info.window_id,
            "start_client": {"x": scx, "y": scy},
            "end_client": {"x": ecx, "y": ecy},
            "start_screen": {"x": ssx, "y": ssy},
            "end_screen": {"x": esx, "y": esy},
            "steps": step_count,
            "duration_ms": duration,
            "dpi_scale": live_info.dpi_scale,
            **delivery,
            "safety": budget,
        }

    def scroll(
        self,
        *,
        window_id: object,
        delta: object,
        x: object = None,
        y: object = None,
        coordinate_space: object = "client_px",
        horizontal: object = False,
        focus_policy: object = "background_message_only",
    ) -> dict[str, Any]:
        if isinstance(delta, bool) or not isinstance(delta, int) or delta == 0 or not (-50 <= delta <= 50):
            raise ValidationError("'delta' must be a non-zero integer wheel detent count (-50..-1 or 1..50)")
        detents = delta
        horiz = _require_bool(horizontal, "horizontal", default=False)
        coord_space = parse_coordinate_space(coordinate_space)
        policy = _parse_focus_policy(focus_policy)
        self._require_policy_permitted(policy)

        _, info = self._resolve_authorized_window(
            window_id, require_non_minimized=True, require_visible=True
        )
        if (x is None) != (y is None):
            raise ValidationError("Provide both 'x' and 'y', or omit both to scroll at window center")
        if x is None:
            cx = info.client_rect.width // 2
            cy = info.client_rect.height // 2
        else:
            cx, cy = resolve_client_point(
                x,
                y,
                client_width=info.client_rect.width,
                client_height=info.client_rect.height,
                dpi_scale=info.dpi_scale,
                coordinate_space=coord_space,
            )

        budget = self._safety.acquire_action_slot("scroll")
        live_info, delivery, screen_pt = self._prepare_target(
            info, policy, client_point=(cx, cy), check_mouse_capture=True
        )
        assert screen_pt is not None
        sx, sy = screen_pt

        if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
            wheel_target = self._backend.resolve_background_target(live_info.hwnd, cx, cy)
            live_info, screen_pt = self._revalidate_live_target(
                live_info.window_id, policy, client_point=(cx, cy), bg_target_hwnd=wheel_target
            )
            assert screen_pt is not None
            sx, sy = screen_pt
            self._backend.post_mouse_wheel(
                live_info.hwnd, cx, cy, sx, sy, detents, horizontal=horiz, target_hwnd=wheel_target
            )
        else:
            self._backend.send_mouse_move_and_wheel(sx, sy, detents, horizontal=horiz)

        return {
            "ok": True,
            "action": "scroll",
            "window_id": live_info.window_id,
            "delta": detents,
            "horizontal": horiz,
            "client_point": {"x": cx, "y": cy},
            "screen_point": {"x": sx, "y": sy},
            "dpi_scale": live_info.dpi_scale,
            **delivery,
            "safety": budget,
        }

    # ------------------------------------------------------------------
    # Keyboard Input Tools (Unified Target Revalidation & Cleanup)
    # ------------------------------------------------------------------

    def press_key(
        self,
        *,
        window_id: object,
        key: object,
        hold_ms: object = 40,
        repeat: object = 1,
        interval_ms: object = 40,
        focus_policy: object = "background_message_only",
    ) -> dict[str, Any]:
        spec = parse_key(key)
        hold = _require_int_range(hold_ms, "hold_ms", default=40, min_val=0, max_val=5000)
        count = _require_int_range(repeat, "repeat", default=1, min_val=1, max_val=20)
        interval = _require_int_range(interval_ms, "interval_ms", default=40, min_val=0, max_val=2000)
        policy = _parse_focus_policy(focus_policy)
        self._require_policy_permitted(policy)

        _, info = self._resolve_authorized_window(
            window_id, require_non_minimized=True, require_visible=True
        )
        if policy != FocusPolicy.BACKGROUND_MESSAGE_ONLY:
            self._assert_foreground_keyboard_safe((spec,))
        budget = self._safety.acquire_action_slot("press_key")
        live_info, delivery, _ = self._prepare_target(info, policy)

        kb_target = (
            self._resolve_bg_keyboard_target(live_info)
            if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY
            else None
        )

        for idx in range(count):
            if idx > 0:
                self._sleep_ms(interval)
            live_info = self._revalidate_keyboard_step(
                live_info.window_id, policy, kb_target, specs=(spec,)
            )
            pressed = [spec]
            if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
                self._backend.post_key(live_info.hwnd, spec, down=True, target_hwnd=kb_target)
            else:
                self._backend.send_key(spec, down=True)
            aborted = False
            try:
                self._sleep_ms(hold)
            except BaseException:
                aborted = True
                raise
            finally:
                self._release_pressed_keys(
                    live_info, policy, pressed, bg_target=kb_target, aborted=aborted
                )

        result: dict[str, Any] = {
            "ok": True,
            "action": "press_key",
            "window_id": live_info.window_id,
            "key": spec.canonical_name,
            "vk": spec.vk,
            "repeat": count,
            "hold_ms": hold,
            **delivery,
            "safety": budget,
        }
        if kb_target is not None:
            result["target_hwnd_hex"] = f"0x{kb_target:08X}"
        return result

    def hotkey(
        self,
        *,
        window_id: object,
        keys: object,
        hold_ms: object = 45,
        step_delay_ms: object = 15,
        focus_policy: object = "background_message_only",
    ) -> dict[str, Any]:
        specs = parse_hotkey(keys)
        hold = _require_int_range(hold_ms, "hold_ms", default=45, min_val=0, max_val=5000)
        step_delay = _require_int_range(step_delay_ms, "step_delay_ms", default=15, min_val=0, max_val=1000)
        policy = _parse_focus_policy(focus_policy)
        self._require_policy_permitted(policy)

        _, info = self._resolve_authorized_window(
            window_id, require_non_minimized=True, require_visible=True
        )
        if policy != FocusPolicy.BACKGROUND_MESSAGE_ONLY:
            self._assert_foreground_keyboard_safe(specs)
        budget = self._safety.acquire_action_slot("hotkey")
        live_info, delivery, _ = self._prepare_target(info, policy)

        kb_target = (
            self._resolve_bg_keyboard_target(live_info)
            if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY
            else None
        )

        pressed: list[KeySpec] = []
        aborted = False
        try:
            for spec in specs:
                live_info = self._revalidate_keyboard_step(
                    live_info.window_id, policy, kb_target, specs=specs
                )
                if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
                    self._backend.post_key(live_info.hwnd, spec, down=True, target_hwnd=kb_target)
                else:
                    self._backend.send_key(spec, down=True)
                pressed.append(spec)
                self._sleep_ms(step_delay)
            self._sleep_ms(hold)
        except BaseException:
            aborted = True
            raise
        finally:
            self._release_pressed_keys(
                live_info,
                policy,
                pressed,
                bg_target=kb_target,
                step_delay_ms=step_delay,
                aborted=aborted,
            )

        result: dict[str, Any] = {
            "ok": True,
            "action": "hotkey",
            "window_id": live_info.window_id,
            "keys": [s.canonical_name for s in specs],
            "vks": [s.vk for s in specs],
            "hold_ms": hold,
            "step_delay_ms": step_delay,
            **delivery,
            "safety": budget,
        }
        if kb_target is not None:
            result["target_hwnd_hex"] = f"0x{kb_target:08X}"
        if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY and any(s.is_modifier for s in specs):
            result["caveat"] = (
                "Modifier chords delivered via PostMessageW may not update GetKeyState in DirectInput/Unity/Chromium apps; "
                "use --allow-foreground-sendinput with focus_policy='verify_allowlisted' if modifiers are ignored."
            )
        return result

    def type_text(
        self,
        *,
        window_id: object,
        text: object,
        interval_ms: object = 15,
        press_enter: object = False,
        focus_policy: object = "background_message_only",
    ) -> dict[str, Any]:
        validated_text = _validate_unicode_text(text)
        interval = _require_int_range(interval_ms, "interval_ms", default=15, min_val=0, max_val=500)
        enter_after = _require_bool(press_enter, "press_enter", default=False)
        policy = _parse_focus_policy(focus_policy)
        self._require_policy_permitted(policy)

        _, info = self._resolve_authorized_window(
            window_id, require_non_minimized=True, require_visible=True
        )
        if policy != FocusPolicy.BACKGROUND_MESSAGE_ONLY:
            self._assert_foreground_keyboard_safe(is_text=True)
        budget = self._safety.acquire_action_slot("type_text")
        live_info, delivery, _ = self._prepare_target(info, policy)

        kb_target = (
            self._resolve_bg_keyboard_target(live_info)
            if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY
            else None
        )

        enter_spec = parse_key("enter")
        tab_spec = parse_key("tab")
        typed_count = 0

        for idx, ch in enumerate(validated_text):
            if idx > 0:
                self._sleep_ms(interval)
            if ch == "\r":
                continue
            specs_check = (tab_spec,) if ch == "\t" else None
            live_info = self._revalidate_keyboard_step(
                live_info.window_id, policy, kb_target, specs=specs_check, is_text=True
            )
            if ch == "\n":
                if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
                    self._backend.post_key(live_info.hwnd, enter_spec, down=True, target_hwnd=kb_target)
                    self._backend.post_key(live_info.hwnd, enter_spec, down=False, target_hwnd=kb_target)
                else:
                    self._backend.send_key(enter_spec, down=True)
                    self._backend.send_key(enter_spec, down=False)
            elif ch == "\t":
                if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
                    self._backend.post_key(live_info.hwnd, tab_spec, down=True, target_hwnd=kb_target)
                    self._backend.post_key(live_info.hwnd, tab_spec, down=False, target_hwnd=kb_target)
                else:
                    self._backend.send_key(tab_spec, down=True)
                    self._backend.send_key(tab_spec, down=False)
            else:
                if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
                    self._backend.post_char(live_info.hwnd, ch, target_hwnd=kb_target)
                else:
                    self._backend.send_unicode_char(ch)
            typed_count += 1

        if enter_after:
            self._sleep_ms(interval)
            live_info = self._revalidate_keyboard_step(
                live_info.window_id, policy, kb_target, specs=(enter_spec,), is_text=True
            )
            if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
                self._backend.post_key(live_info.hwnd, enter_spec, down=True, target_hwnd=kb_target)
                self._backend.post_key(live_info.hwnd, enter_spec, down=False, target_hwnd=kb_target)
            else:
                self._backend.send_key(enter_spec, down=True)
                self._backend.send_key(enter_spec, down=False)

        result: dict[str, Any] = {
            "ok": True,
            "action": "type_text",
            "window_id": live_info.window_id,
            "characters_typed": typed_count,
            "pressed_enter": enter_after,
            "interval_ms": interval,
            **delivery,
            "safety": budget,
        }
        if kb_target is not None:
            result["target_hwnd_hex"] = f"0x{kb_target:08X}"
        return result
