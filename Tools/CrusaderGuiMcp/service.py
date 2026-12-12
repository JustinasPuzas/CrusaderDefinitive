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
    ShortcutError,
    ValidationError,
    WindowNotFoundError,
    WindowStateError,
)
from .keys import (
    KeySpec,
    WIN32_EDIT_CHORDS,
    check_effective_chord,
    check_physical_modifiers_for_text,
    modifier_family,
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


def _file_id_from_info(info: _BY_HANDLE_FILE_INFORMATION) -> tuple[int, int]:
    return (
        int(info.dwVolumeSerialNumber),
        (int(info.nFileIndexHigh) << 32) | int(info.nFileIndexLow),
    )


def _assert_no_reparse_ancestors(path: Path) -> None:
    """Reject any symlink or NTFS reparse point along path or any of its existing ancestors."""
    for comp in list(reversed(path.parents)) + [path]:
        if _is_link_or_reparse(comp):
            raise PathPolicyError(
                f"Configured screenshot directory '{path}' traverses a symlink or reparse point at '{comp}'.",
                details={"path": str(path), "reparse_component": str(comp)},
            )


def _open_pinned_dir_handle(
    path: Path,
    *,
    expected_root: Path | None = None,
    expected_parent: Path | None = None,
    expected_exact_path: Path | None = None,
    expected_file_id: tuple[int, int] | None = None,
) -> tuple[int, Path, tuple[int, int]]:
    """Open a non-reparse Windows directory handle omitting FILE_SHARE_DELETE and verifying canonical identity."""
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
        file_id = _file_id_from_info(info)
        final_path = _final_path_for_handle(handle)
        if final_path is None:
            raise PathPolicyError(
                f"Failed to resolve kernel final path for screenshot directory '{path}'; refusing write.",
                details={"path": str(path)},
            )
        if expected_exact_path is not None:
            if _norm_case(final_path) != _norm_case(expected_exact_path):
                raise PathPolicyError(
                    f"Kernel-resolved screenshot directory '{final_path}' does not match "
                    f"operator-configured canonical root '{expected_exact_path}'.",
                    details={
                        "path": str(final_path),
                        "expected_path": str(expected_exact_path),
                    },
                )
        if expected_file_id is not None and file_id != expected_file_id:
            raise PathPolicyError(
                f"Screenshot directory '{path}' NTFS file identity changed unexpectedly; refusing write.",
                details={
                    "path": str(final_path),
                    "expected_file_id": list(expected_file_id),
                    "actual_file_id": list(file_id),
                },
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
        return int(handle), final_path, file_id
    except BaseException:
        k.CloseHandle(handle)
        raise


def _anchor_configured_root(
    configured_root: Path,
) -> tuple[Path, tuple[int, int] | None, Path | None, tuple[int, int] | None]:
    """Resolve and pin the operator-configured screenshot root identity from a verified non-reparse anchor."""
    raw = Path(os.path.abspath(str(configured_root)))
    _assert_no_reparse_ancestors(raw)
    if os.name != "nt":
        resolved = raw.resolve() if raw.exists() else raw
        return resolved, None, None, None
    k = _kernel32()
    if raw.exists():
        h_root, final_root, root_fid = _open_pinned_dir_handle(raw)
        k.CloseHandle(h_root)
        return final_root, root_fid, None, None
    # Root does not yet exist: anchor against the nearest existing non-reparse ancestor.
    for anc in raw.parents:
        if anc.exists():
            h_anc, final_anc, anc_fid = _open_pinned_dir_handle(anc)
            k.CloseHandle(h_anc)
            rel = raw.relative_to(anc)
            return final_anc / rel, None, final_anc, anc_fid
    raise PathPolicyError(
        f"Configured screenshot directory '{raw}' has no existing local ancestor directory."
    )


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


def _write_confined_png_anchored(
    root: Path,
    dest: Path,
    png_bytes: bytes,
    *,
    expected_root_path: Path | None = None,
    expected_root_file_id: tuple[int, int] | None = None,
    expected_ancestor_path: Path | None = None,
    expected_ancestor_file_id: tuple[int, int] | None = None,
) -> tuple[Path, Path, tuple[int, int] | None]:
    """Write PNG bytes strictly confined inside an operator-anchored, kernel-pinned root."""
    raw_root = Path(os.path.abspath(str(root)))
    _assert_no_reparse_ancestors(raw_root)

    if expected_root_path is not None:
        anchor_root = expected_root_path
    else:
        anchor_root, expected_root_file_id, expected_ancestor_path, expected_ancestor_file_id = (
            _anchor_configured_root(raw_root)
        )

    try:
        rel_parts = dest.relative_to(anchor_root).parts
    except ValueError:
        try:
            rel_parts = dest.relative_to(raw_root).parts
        except ValueError as exc:
            raise PathPolicyError(
                f"Destination '{dest}' is outside screenshot directory '{anchor_root}'.",
                details={"screenshot_dir": str(anchor_root)},
            ) from exc

    if not rel_parts or any(part in ("", ".", "..") for part in rel_parts):
        raise PathPolicyError(f"Invalid destination path '{dest}'")

    pinned_handles: list[int] = []
    k = _kernel32() if os.name == "nt" else None
    root_file_id: tuple[int, int] | None = None
    h_root = 0
    try:
        if os.name == "nt":
            if raw_root.exists():
                h_root, pinned_root, root_file_id = _open_pinned_dir_handle(
                    raw_root,
                    expected_exact_path=anchor_root,
                    expected_file_id=expected_root_file_id,
                )
                pinned_handles.append(h_root)
            else:
                # Pin the verified existing ancestor before creating the missing root components step by step.
                anc_base: Path | None = None
                for anc in raw_root.parents:
                    if anc.exists():
                        anc_base = anc
                        break
                if anc_base is None:
                    raise PathPolicyError(
                        f"Configured screenshot directory '{raw_root}' has no existing ancestor."
                    )
                h_anc, pinned_anc, _ = _open_pinned_dir_handle(
                    anc_base,
                    expected_exact_path=expected_ancestor_path if expected_ancestor_path is not None else anc_base,
                    expected_file_id=expected_ancestor_file_id,
                )
                pinned_handles.append(h_anc)
                cur_anc = pinned_anc
                missing_parts = raw_root.relative_to(anc_base).parts
                if not missing_parts:
                    raise PathPolicyError(f"Invalid screenshot root '{raw_root}'")
                for part in missing_parts:
                    nxt_root = cur_anc / part
                    if _is_link_or_reparse(nxt_root):
                        raise PathPolicyError(
                            f"Refusing to traverse symlink/reparse point '{nxt_root}' while creating screenshot root."
                        )
                    nxt_root.mkdir(exist_ok=True)
                    h_step, pinned_step, step_fid = _open_pinned_dir_handle(
                        nxt_root, expected_parent=cur_anc
                    )
                    pinned_handles.append(h_step)
                    cur_anc = pinned_step
                    h_root = h_step
                    root_file_id = step_fid
                pinned_root = cur_anc
                if _norm_case(pinned_root) != _norm_case(anchor_root):
                    raise PathPolicyError(
                        f"Created screenshot root '{pinned_root}' does not match expected canonical root '{anchor_root}'."
                    )
                if expected_root_file_id is not None and root_file_id != expected_root_file_id:
                    raise PathPolicyError(
                        f"Screenshot root '{pinned_root}' file identity mismatch after open."
                    )
        else:
            anchor_root.mkdir(parents=True, exist_ok=True)
            if _is_link_or_reparse(anchor_root):
                raise PathPolicyError(
                    f"Configured screenshot directory '{anchor_root}' must not be a symlink or reparse point."
                )
            pinned_root = anchor_root.resolve()

        cur = pinned_root
        cur_dir_handle = h_root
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
                h_dir, pinned_dir, _ = _open_pinned_dir_handle(
                    nxt, expected_root=pinned_root, expected_parent=cur
                )
                pinned_handles.append(h_dir)
                cur = pinned_dir
                cur_dir_handle = h_dir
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

            if os.name == "nt":
                # Re-verify pinned root and parent kernel paths right before atomic replace.
                live_root_final = _final_path_for_handle(h_root)
                live_cur_final = _final_path_for_handle(cur_dir_handle)
                if (
                    live_root_final is None
                    or _norm_case(live_root_final) != _norm_case(anchor_root)
                    or live_cur_final is None
                    or _norm_case(live_cur_final) != _norm_case(cur)
                ):
                    raise PathPolicyError(
                        "Pinned screenshot directory identity shifted before replacement; aborted write.",
                        details={"screenshot_dir": str(anchor_root)},
                    )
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
        return resolved_leaf, pinned_root, root_file_id
    finally:
        if k is not None:
            for handle in reversed(pinned_handles):
                k.CloseHandle(handle)


def _write_confined_png(
    root: Path,
    dest: Path,
    png_bytes: bytes,
    *,
    expected_root_path: Path | None = None,
    expected_root_file_id: tuple[int, int] | None = None,
) -> Path:
    """Write PNG bytes strictly confined inside an operator-anchored, kernel-pinned root."""
    written, _, _ = _write_confined_png_anchored(
        root,
        dest,
        png_bytes,
        expected_root_path=expected_root_path,
        expected_root_file_id=expected_root_file_id,
    )
    return written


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
    """Allowlist-scoped window inspection, window-scoped screenshot capture, and strictly HWND-bound input."""

    def __init__(
        self,
        backend: WindowBackend,
        *,
        allowlist: WindowAllowlist | None = None,
        safety: SafetyGuard | None = None,
        screenshot_dir: Path | None = None,
        sleeper: Callable[[float], None] | None = None,
        clock: Callable[[], float] | None = None,
        now_utc: Callable[[], datetime] | None = None,
    ) -> None:
        self._backend = backend
        self._allowlist = allowlist or WindowAllowlist()
        self._allowlist.bind_process_lookup(backend.get_process_identity)
        self._allowlist.bind_loopback_listener_lookup(backend.get_loopback_listener_pid)
        self._safety = safety or SafetyGuard()
        self._screenshot_dir = Path(os.path.abspath(str(screenshot_dir or default_screenshot_dir())))
        self._root_anchor_error: PathPolicyError | None = None
        self._root_expected_path: Path | None = None
        self._root_expected_file_id: tuple[int, int] | None = None
        self._root_ancestor_path: Path | None = None
        self._root_ancestor_file_id: tuple[int, int] | None = None
        try:
            (
                self._root_expected_path,
                self._root_expected_file_id,
                self._root_ancestor_path,
                self._root_ancestor_file_id,
            ) = _anchor_configured_root(self._screenshot_dir)
        except PathPolicyError as exc:
            self._root_anchor_error = exc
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

    def close(self) -> None:
        self._backend.close()

    def _sleep_ms(self, ms: int) -> None:
        if ms > 0:
            self._sleep(ms / 1000.0)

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

        if self._root_anchor_error is not None:
            raise self._root_anchor_error
        raw_root = self._screenshot_dir
        _assert_no_reparse_ancestors(raw_root)
        root = self._root_expected_path if self._root_expected_path is not None else raw_root.resolve()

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
    ) -> tuple[int, int, int] | None:
        """Verify live foreground ownership, fail-closed GUI state, and unobstructed hit-target HWND."""
        fg = self._backend.get_foreground_hwnd()
        if fg != live.hwnd:
            raise FocusPolicyError(
                f"Allowlisted window {live.window_id} ('{live.title}') is not the foreground window.",
                details={
                    "window_id": live.window_id,
                    "foreground_hwnd_hex": f"0x{fg:08X}",
                },
            )
        gui_state = self._backend.get_foreground_gui_state()
        if gui_state is None:
            raise FocusPolicyError(
                "Unable to determine foreground UI/capture state via GetGUIThreadInfo; "
                "failing closed before foreground-verified input.",
                code="CAPTURE_STATE_INDETERMINATE",
                details={"window_id": live.window_id},
            )
        cap_hwnd, menu_hwnd, movesize_hwnd = gui_state
        if check_mouse_capture and cap_hwnd != 0 and not self._backend.is_descendant_or_self(
            live.hwnd, cap_hwnd, expected_pid=live.pid
        ):
            raise FocusPolicyError(
                f"Another window (HWND 0x{cap_hwnd:08X}) currently holds mouse capture; "
                "refusing pointer input.",
                code="MOUSE_CAPTURE_CONFLICT",
                details={"window_id": live.window_id, "capture_hwnd_hex": f"0x{cap_hwnd:08X}"},
            )
        if menu_hwnd != 0 and not self._backend.is_descendant_or_self(
            live.hwnd, menu_hwnd, expected_pid=live.pid
        ):
            raise FocusPolicyError(
                f"Another window (HWND 0x{menu_hwnd:08X}) currently owns an active OS menu loop; "
                "refusing input.",
                code="FOREGROUND_MENU_CONFLICT",
                details={"window_id": live.window_id, "menu_hwnd_hex": f"0x{menu_hwnd:08X}"},
            )
        if movesize_hwnd != 0 and not self._backend.is_descendant_or_self(
            live.hwnd, movesize_hwnd, expected_pid=live.pid
        ):
            raise FocusPolicyError(
                f"Another window (HWND 0x{movesize_hwnd:08X}) is in a move/size loop; "
                "refusing input.",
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
        hit_hwnd, hit_root = self._backend.get_hit_hwnd_at_point(sx, sy)
        if (
            hit_hwnd == 0
            or hit_root != live.hwnd
            or not self._backend.is_descendant_or_self(live.hwnd, hit_hwnd, expected_pid=live.pid)
        ):
            raise FocusPolicyError(
                f"Target point ({sx}, {sy}) is obstructed or outside same-PID ownership "
                f"(hit HWND 0x{hit_hwnd:08X}, root HWND 0x{hit_root:08X}); refusing pointer input.",
                details={
                    "window_id": live.window_id,
                    "screen_point": {"x": sx, "y": sy},
                    "hit_hwnd_hex": f"0x{hit_hwnd:08X}",
                    "obstructing_hwnd_hex": f"0x{hit_root:08X}",
                },
            )
        return sx, sy, hit_hwnd

    def _revalidate_live_target(
        self,
        window_id: str,
        policy: FocusPolicy,
        *,
        client_point: tuple[int, int] | None = None,
        target_hwnd: int | None = None,
        check_mouse_capture: bool = False,
    ) -> tuple[WindowInfo, tuple[int, int] | None, int | None]:
        """Re-verify kill-switch, live allowlist/PID/title/launcher identity, focus/capture, and same-PID child ownership."""
        self._safety.check_kill_switch()
        _, live = self._resolve_authorized_window(
            window_id, require_non_minimized=True, require_visible=True
        )
        if target_hwnd is not None and not self._backend.is_descendant_or_self(
            live.hwnd, target_hwnd, expected_pid=live.pid
        ):
            raise FocusPolicyError(
                f"Pinned control 0x{target_hwnd:08X} is no longer owned by "
                f"allowlisted window {live.window_id} (PID {live.pid}); aborted safely.",
                code="CHILD_TARGET_LOST",
                details={
                    "window_id": live.window_id,
                    "target_hwnd_hex": f"0x{target_hwnd:08X}",
                },
            )

        if policy == FocusPolicy.VERIFY_ALLOWLISTED:
            fg_hit = self._assert_foreground_safety(
                live,
                client_point=client_point,
                check_mouse_capture=check_mouse_capture,
            )
            if fg_hit is None:
                return live, None, target_hwnd
            sx, sy, hit_hwnd = fg_hit
            return live, (sx, sy), hit_hwnd

        if client_point is None:
            return live, None, target_hwnd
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
        return live, client_to_screen(cx, cy, live.client_rect), target_hwnd

    def _prepare_target(
        self,
        info: WindowInfo,
        policy: FocusPolicy,
        *,
        client_point: tuple[int, int] | None = None,
        check_mouse_capture: bool = False,
    ) -> tuple[WindowInfo, dict[str, Any], tuple[int, int] | None, int | None]:
        """Enforce focus_policy and live unobstructed verification before HWND-bound input delivery."""
        live_info, screen_point, hit_hwnd = self._revalidate_live_target(
            info.window_id,
            policy,
            client_point=client_point,
            check_mouse_capture=check_mouse_capture,
        )
        return (
            live_info,
            {
                "focus_policy": policy.value,
                "focus_changed": False,
                "delivery_method": "hwnd_post_message",
            },
            screen_point,
            hit_hwnd,
        )

    def _resolve_pointer_target(
        self, live: WindowInfo, client_x: int, client_y: int, *, hit_hwnd: int | None = None
    ) -> int:
        """Resolve and verify a same-PID target HWND for strictly HWND-bound pointer delivery."""
        if (
            hit_hwnd is not None
            and hit_hwnd != 0
            and self._backend.is_descendant_or_self(live.hwnd, hit_hwnd, expected_pid=live.pid)
        ):
            target = hit_hwnd
        else:
            target = self._backend.resolve_background_target(live.hwnd, client_x, client_y)
        if not self._backend.is_descendant_or_self(live.hwnd, target, expected_pid=live.pid):
            raise FocusPolicyError(
                f"Resolved pointer control 0x{target:08X} is not a same-PID descendant of "
                f"allowlisted {live.window_id}; refusing pointer delivery.",
                code="CHILD_TARGET_LOST",
                details={"window_id": live.window_id, "target_hwnd_hex": f"0x{target:08X}"},
            )
        return target

    def _resolve_keyboard_target(self, live: WindowInfo) -> int:
        """Resolve an authorized same-PID focused descendant for HWND-bound keyboard messages, or fail closed."""
        focus_hwnd, _ = self._backend.get_thread_gui_info(live.hwnd)
        if focus_hwnd != 0:
            if self._backend.is_descendant_or_self(live.hwnd, focus_hwnd, expected_pid=live.pid):
                return focus_hwnd
            raise FocusPolicyError(
                f"Thread keyboard focus (HWND 0x{focus_hwnd:08X}) is not a same-PID descendant of "
                f"allowlisted {live.window_id}; refusing keyboard delivery.",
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
            "focused control reported by GetGUIThreadInfo; HWND-bound PostMessage keyboard delivery "
            "cannot target an unfocused child control reliably.",
            code="BACKGROUND_FOCUS_UNAVAILABLE",
            details={"window_id": live.window_id},
        )

    def _assert_physical_modifiers_safe(
        self,
        specs: Sequence[KeySpec] | None = None,
        *,
        is_text: bool = False,
    ) -> None:
        """Fail closed if live physical OS modifiers combine with foreground-verified input into a blocked chord."""
        held = self._backend.get_active_modifier_vks()
        if is_text:
            check_physical_modifiers_for_text(held)
        if specs:
            check_effective_chord(specs, held_modifier_vks=held)

    def _revalidate_keyboard_step(
        self,
        window_id: str,
        policy: FocusPolicy,
        pinned_target: int,
        *,
        specs: Sequence[KeySpec] | None = None,
        is_text: bool = False,
    ) -> WindowInfo:
        """Unified per-step revalidation for press_key, hotkey, and type_text.

        Re-verifies live allowlist/PID, focus policy, same-PID child ownership, AND that the
        focused descendant has not moved to a different control since the action started.
        """
        live, _, _ = self._revalidate_live_target(
            window_id, policy, target_hwnd=pinned_target, check_mouse_capture=False
        )
        current_target = self._resolve_keyboard_target(live)
        if current_target != pinned_target:
            raise FocusPolicyError(
                f"Focused control changed mid-action from 0x{pinned_target:08X} "
                f"to 0x{current_target:08X}; aborted safely to avoid typing into the wrong control.",
                code="BACKGROUND_FOCUS_CHANGED",
                details={
                    "window_id": live.window_id,
                    "initial_target_hwnd_hex": f"0x{pinned_target:08X}",
                    "current_target_hwnd_hex": f"0x{current_target:08X}",
                },
            )
        if policy == FocusPolicy.VERIFY_ALLOWLISTED:
            self._assert_physical_modifiers_safe(specs, is_text=is_text)
        return live

    def _can_safely_release_hwnd(self, hwnd: int, expected_pid: int, target_hwnd: int) -> bool:
        """Confirm root HWND still belongs to the same PID and still owns target_hwnd before posting release."""
        rec = self._backend.get_window_record(hwnd)
        if rec is None or rec.pid != expected_pid:
            return False
        return self._backend.is_descendant_or_self(hwnd, target_hwnd, expected_pid=expected_pid)

    def _release_pressed_keys(
        self,
        live_info: WindowInfo,
        pressed: Sequence[KeySpec],
        *,
        target_hwnd: int,
        step_delay_ms: int = 0,
        aborted: bool = False,
        alt_down: bool = False,
    ) -> None:
        """Attempt independent HWND-bound release of EVERY held key even if one release call fails."""
        first_error: OSError | None = None
        for spec in reversed(pressed):
            try:
                if self._can_safely_release_hwnd(live_info.hwnd, live_info.pid, target_hwnd):
                    self._backend.post_key(
                        live_info.hwnd,
                        spec,
                        down=False,
                        target_hwnd=target_hwnd,
                        alt_down=alt_down,
                    )
            except OSError as exc:
                if first_error is None:
                    first_error = exc
            if step_delay_ms > 0:
                self._sleep_ms(step_delay_ms)
        if first_error is not None and not aborted:
            raise first_error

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
        target_hwnd: int,
        require_exact_target: bool = False,
        before_down_hook: Callable[[], None] | None = None,
    ) -> tuple[tuple[int, int], int]:
        """Unified strictly HWND-bound press/hold/release lifecycle targeting the latest verified hit HWND."""
        live, screen_pt, hit_hwnd = self._revalidate_live_target(
            info.window_id,
            policy,
            client_point=(client_x, client_y),
            target_hwnd=target_hwnd if require_exact_target else None,
            check_mouse_capture=(policy == FocusPolicy.VERIFY_ALLOWLISTED),
        )
        assert screen_pt is not None
        dispatch_target = self._resolve_pointer_target(
            live,
            client_x,
            client_y,
            hit_hwnd=hit_hwnd if policy == FocusPolicy.VERIFY_ALLOWLISTED else None,
        )
        if require_exact_target and dispatch_target != target_hwnd:
            raise FocusPolicyError(
                f"Target control at ({client_x}, {client_y}) changed mid-action from "
                f"0x{target_hwnd:08X} to 0x{dispatch_target:08X}; aborted safely before second click.",
                code="DOUBLE_CLICK_TARGET_CHANGED",
                details={
                    "window_id": live.window_id,
                    "initial_target_hwnd_hex": f"0x{target_hwnd:08X}",
                    "current_target_hwnd_hex": f"0x{dispatch_target:08X}",
                    "first_click_delivered": True,
                    "second_click_delivered": False,
                },
            )
        if before_down_hook is not None:
            before_down_hook()
        self._backend.post_mouse_move(live.hwnd, client_x, client_y, target_hwnd=dispatch_target)
        self._backend.post_mouse_button(
            live.hwnd,
            client_x,
            client_y,
            button,
            down=True,
            double_click=double_click_msg,
            target_hwnd=dispatch_target,
        )
        aborted = False
        try:
            self._sleep_ms(hold_ms)
        except BaseException:
            aborted = True
            raise
        finally:
            if self._can_safely_release_hwnd(live.hwnd, live.pid, dispatch_target):
                try:
                    self._backend.post_mouse_button(
                        live.hwnd, client_x, client_y, button, down=False, target_hwnd=dispatch_target
                    )
                except OSError:
                    if not aborted:
                        raise
        return screen_pt, dispatch_target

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
            "active_print_window_workers": self._backend.active_print_window_workers,
            "default_focus_policy": FocusPolicy.BACKGROUND_MESSAGE_ONLY.value,
            "supported_focus_policies": [p.value for p in FocusPolicy],
            "global_sendinput_enabled": False,
            "input_delivery_capabilities": {
                "pointer": "hwnd_post_message",
                "move_mouse": "hwnd_wm_mousemove_hover_only (system_cursor_moved=false)",
                "single_key": "hwnd_post_message",
                "unicode_text": "hwnd_post_message_utf16",
                "modifier_chords": {
                    "win32_edit": [
                        f"{chord} ({entry[0]})" for chord, entry in sorted(WIN32_EDIT_CHORDS.items())
                    ],
                    "thread_scoped_hwnd": (
                        "AttachThreadInput + SetKeyboardState + PostMessageW "
                        "(strictly target-thread & HWND bound; zero global SendInput)"
                    ),
                },
            },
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
        written_path, pinned_root, root_file_id = _write_confined_png_anchored(
            self._screenshot_dir,
            dest_path,
            png_bytes,
            expected_root_path=self._root_expected_path,
            expected_root_file_id=self._root_expected_file_id,
            expected_ancestor_path=self._root_ancestor_path,
            expected_ancestor_file_id=self._root_ancestor_file_id,
        )
        if self._root_expected_path is None:
            self._root_expected_path = pinned_root
        if self._root_expected_file_id is None and root_file_id is not None:
            self._root_expected_file_id = root_file_id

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
        live_info, delivery, _, _ = self._prepare_target(
            info, policy, client_point=(cx, cy), check_mouse_capture=True
        )
        live_info, screen_pt, latest_hit_hwnd = self._revalidate_live_target(
            live_info.window_id,
            policy,
            client_point=(cx, cy),
            check_mouse_capture=(policy == FocusPolicy.VERIFY_ALLOWLISTED),
        )
        assert screen_pt is not None
        sx, sy = screen_pt
        target = self._resolve_pointer_target(
            live_info,
            cx,
            cy,
            hit_hwnd=latest_hit_hwnd if policy == FocusPolicy.VERIFY_ALLOWLISTED else None,
        )
        self._backend.post_mouse_move(live_info.hwnd, cx, cy, target_hwnd=target)

        return {
            "ok": True,
            "action": "move_mouse",
            "window_id": live_info.window_id,
            "target_hwnd_hex": f"0x{target:08X}",
            "client_point": {"x": cx, "y": cy},
            "screen_point": {"x": sx, "y": sy},
            "dpi_scale": live_info.dpi_scale,
            "event_scope": "window_hover_message",
            "system_cursor_moved": False,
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
        live_info, delivery, _, hit_hwnd = self._prepare_target(
            info, policy, client_point=(cx, cy), check_mouse_capture=True
        )
        initial_target = self._resolve_pointer_target(live_info, cx, cy, hit_hwnd=hit_hwnd)
        (sx, sy), target = self._execute_button_tap(
            live_info,
            cx,
            cy,
            btn,
            hold_ms=hold,
            policy=policy,
            target_hwnd=initial_target,
            require_exact_target=False,
        )

        return {
            "ok": True,
            "action": "click",
            "button": btn.value,
            "window_id": live_info.window_id,
            "target_hwnd_hex": f"0x{target:08X}",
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

        max_dbl_ms = self._backend.get_double_click_time_ms()
        if hold + interval > max_dbl_ms:
            raise ValidationError(
                f"double_click timing (hold_ms={hold} + interval_ms={interval} = {hold + interval}ms) "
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
        live_info, delivery, _, hit_hwnd = self._prepare_target(
            info, policy, client_point=(cx, cy), check_mouse_capture=True
        )
        initial_target = self._resolve_pointer_target(live_info, cx, cy, hit_hwnd=hit_hwnd)

        first_down_at = [0.0]

        def _mark_first_down() -> None:
            first_down_at[0] = self._clock()

        (sx, sy), tap1_target = self._execute_button_tap(
            live_info,
            cx,
            cy,
            btn,
            hold_ms=hold,
            policy=policy,
            double_click_msg=False,
            target_hwnd=initial_target,
            require_exact_target=False,
            before_down_hook=_mark_first_down,
        )
        self._sleep_ms(interval)

        measured_elapsed = [0]

        def _assert_double_click_deadline_at_delivery() -> None:
            elapsed_ms = int(round((self._clock() - first_down_at[0]) * 1000.0))
            measured_elapsed[0] = elapsed_ms
            if elapsed_ms > max_dbl_ms:
                raise FocusPolicyError(
                    f"Double-click timing window expired before second tap ({elapsed_ms}ms > {max_dbl_ms}ms); "
                    "aborted before second click so two unrelated single clicks are not reported as a double-click.",
                    code="DOUBLE_CLICK_TIMEOUT_EXCEEDED",
                    details={
                        "window_id": live_info.window_id,
                        "target_hwnd_hex": f"0x{tap1_target:08X}",
                        "first_click_delivered": True,
                        "second_click_delivered": False,
                        "elapsed_between_downs_ms": elapsed_ms,
                        "double_click_time_ms": max_dbl_ms,
                    },
                )

        (sx, sy), target = self._execute_button_tap(
            live_info,
            cx,
            cy,
            btn,
            hold_ms=hold,
            policy=policy,
            double_click_msg=True,
            target_hwnd=tap1_target,
            require_exact_target=True,
            before_down_hook=_assert_double_click_deadline_at_delivery,
        )

        return {
            "ok": True,
            "action": "double_click",
            "button": btn.value,
            "window_id": live_info.window_id,
            "target_hwnd_hex": f"0x{target:08X}",
            "client_point": {"x": cx, "y": cy},
            "screen_point": {"x": sx, "y": sy},
            "interval_ms": interval,
            "hold_ms": hold,
            "double_click_time_ms": max_dbl_ms,
            "elapsed_between_downs_ms": measured_elapsed[0],
            "within_double_click_time": True,
            "dpi_scale": live_info.dpi_scale,
            **delivery,
            "safety": budget,
        }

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
        live_info, delivery, start_screen, _ = self._prepare_target(
            info, policy, client_point=(scx, scy), check_mouse_capture=True
        )
        assert start_screen is not None
        _, end_screen, _ = self._revalidate_live_target(
            live_info.window_id,
            policy,
            client_point=(ecx, ecy),
            check_mouse_capture=(policy == FocusPolicy.VERIFY_ALLOWLISTED),
        )
        assert end_screen is not None
        esx, esy = end_screen

        step_delay = (duration / step_count) if step_count > 0 else 0.0
        live_info, pre_down_screen, pre_down_hit = self._revalidate_live_target(
            live_info.window_id,
            policy,
            client_point=(scx, scy),
            check_mouse_capture=(policy == FocusPolicy.VERIFY_ALLOWLISTED),
        )
        assert pre_down_screen is not None
        ssx, ssy = pre_down_screen
        gesture_target = self._resolve_pointer_target(
            live_info,
            scx,
            scy,
            hit_hwnd=pre_down_hit if policy == FocusPolicy.VERIFY_ALLOWLISTED else None,
        )
        self._backend.post_mouse_move(live_info.hwnd, scx, scy, target_hwnd=gesture_target)
        self._backend.post_mouse_button(
            live_info.hwnd, scx, scy, btn, down=True, target_hwnd=gesture_target
        )
        last_x, last_y = scx, scy
        last_sx, last_sy = ssx, ssy
        aborted = False
        try:
            self._sleep_ms(hold)
            for idx in range(1, step_count + 1):
                t = idx / step_count
                next_x = int(round(scx + (ecx - scx) * t))
                next_y = int(round(scy + (ecy - scy) * t))
                _, step_screen, _ = self._revalidate_live_target(
                    live_info.window_id,
                    policy,
                    client_point=(next_x, next_y),
                    target_hwnd=gesture_target,
                    check_mouse_capture=(policy == FocusPolicy.VERIFY_ALLOWLISTED),
                )
                assert step_screen is not None
                last_x, last_y = next_x, next_y
                last_sx, last_sy = step_screen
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
            if self._can_safely_release_hwnd(live_info.hwnd, live_info.pid, gesture_target):
                try:
                    self._backend.post_mouse_button(
                        live_info.hwnd, last_x, last_y, btn, down=False, target_hwnd=gesture_target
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
            "target_hwnd_hex": f"0x{gesture_target:08X}",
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
        live_info, delivery, _, _ = self._prepare_target(
            info, policy, client_point=(cx, cy), check_mouse_capture=True
        )
        live_info, screen_pt, latest_hit_hwnd = self._revalidate_live_target(
            live_info.window_id,
            policy,
            client_point=(cx, cy),
            check_mouse_capture=(policy == FocusPolicy.VERIFY_ALLOWLISTED),
        )
        assert screen_pt is not None
        sx, sy = screen_pt
        wheel_target = self._resolve_pointer_target(
            live_info,
            cx,
            cy,
            hit_hwnd=latest_hit_hwnd if policy == FocusPolicy.VERIFY_ALLOWLISTED else None,
        )
        self._backend.post_mouse_wheel(
            live_info.hwnd, cx, cy, sx, sy, detents, horizontal=horiz, target_hwnd=wheel_target
        )

        return {
            "ok": True,
            "action": "scroll",
            "window_id": live_info.window_id,
            "target_hwnd_hex": f"0x{wheel_target:08X}",
            "delta": detents,
            "horizontal": horiz,
            "client_point": {"x": cx, "y": cy},
            "screen_point": {"x": sx, "y": sy},
            "dpi_scale": live_info.dpi_scale,
            **delivery,
            "safety": budget,
        }

    # ------------------------------------------------------------------
    # Keyboard Input Tools (Strictly HWND-Bound, Per-Step Focus Checks)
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

        _, info = self._resolve_authorized_window(
            window_id, require_non_minimized=True, require_visible=True
        )
        if policy == FocusPolicy.VERIFY_ALLOWLISTED:
            self._assert_physical_modifiers_safe((spec,))
        budget = self._safety.acquire_action_slot("press_key")
        live_info, delivery, _, _ = self._prepare_target(info, policy)
        kb_target = self._resolve_keyboard_target(live_info)

        for idx in range(count):
            if idx > 0:
                self._sleep_ms(interval)
            live_info = self._revalidate_keyboard_step(
                live_info.window_id, policy, kb_target, specs=(spec,)
            )
            pressed = [spec]
            self._backend.post_key(live_info.hwnd, spec, down=True, target_hwnd=kb_target)
            aborted = False
            try:
                self._sleep_ms(hold)
            except BaseException:
                aborted = True
                raise
            finally:
                self._release_pressed_keys(
                    live_info, pressed, target_hwnd=kb_target, aborted=aborted
                )

        return {
            "ok": True,
            "action": "press_key",
            "window_id": live_info.window_id,
            "target_hwnd_hex": f"0x{kb_target:08X}",
            "key": spec.canonical_name,
            "vk": spec.vk,
            "repeat": count,
            "hold_ms": hold,
            **delivery,
            "safety": budget,
        }

    def hotkey(
        self,
        *,
        window_id: object,
        keys: object,
        hold_ms: object = None,
        step_delay_ms: object = None,
        focus_policy: object = "background_message_only",
    ) -> dict[str, Any]:
        specs = parse_hotkey(keys)
        explicit_timing = hold_ms is not None or step_delay_ms is not None
        hold = _require_int_range(hold_ms, "hold_ms", default=45, min_val=0, max_val=5000)
        step_delay = _require_int_range(step_delay_ms, "step_delay_ms", default=15, min_val=0, max_val=1000)
        policy = _parse_focus_policy(focus_policy)

        _, info = self._resolve_authorized_window(
            window_id, require_non_minimized=True, require_visible=True
        )
        if policy == FocusPolicy.VERIFY_ALLOWLISTED:
            self._assert_physical_modifiers_safe(specs)

        modifiers = [s for s in specs if s.is_modifier]
        primaries = [s for s in specs if not s.is_modifier]
        has_modifiers = bool(modifiers)

        budget = self._safety.acquire_action_slot("hotkey")
        live_info, delivery, _, _ = self._prepare_target(info, policy)
        kb_target = self._resolve_keyboard_target(live_info)

        if has_modifiers:
            chord_sig = "+".join(spec.canonical_name for spec in specs)
            target_class = self._backend.get_window_class_name(kb_target)
            if target_class.strip().lower() == "edit" and chord_sig in WIN32_EDIT_CHORDS:
                if explicit_timing:
                    raise ValidationError(
                        "'hold_ms' and 'step_delay_ms' do not apply to single-message Win32 Edit "
                        f"control command '{chord_sig}' ({WIN32_EDIT_CHORDS[chord_sig][0]}); omit timing options.",
                        details={
                            "chord": chord_sig,
                            "control_message": WIN32_EDIT_CHORDS[chord_sig][0],
                        },
                    )
                live_info = self._revalidate_keyboard_step(
                    live_info.window_id, policy, kb_target, specs=specs
                )
                control_msg = self._backend.post_edit_control_chord(
                    live_info.hwnd, chord_sig, target_hwnd=kb_target
                )
                return {
                    "ok": True,
                    "action": "hotkey",
                    "window_id": live_info.window_id,
                    "target_hwnd_hex": f"0x{kb_target:08X}",
                    "target_class": target_class,
                    "keys": [s.canonical_name for s in specs],
                    "vks": [s.vk for s in specs],
                    "timing_applied": False,
                    "focus_policy": policy.value,
                    "focus_changed": False,
                    "delivery_method": "hwnd_edit_control_message",
                    "control_message": control_msg,
                    "safety": budget,
                }

            # Strictly target-thread & HWND-bound modifier chord delivery (zero global SendInput).
            mod_families = {modifier_family(s.vk) for s in modifiers}
            alt_without_ctrl = ("alt" in mod_families) and ("ctrl" not in mod_families)
            non_alt_mods = [s for s in modifiers if modifier_family(s.vk) != "alt"]

            def _deliver_thread_chord(clear_thread_modifiers: Callable[[], None]) -> WindowInfo:
                cur_live = live_info
                pressed_mods: list[KeySpec] = []
                pressed_primaries: list[KeySpec] = []
                aborted = False
                try:
                    for mod_spec in non_alt_mods:
                        cur_live = self._revalidate_keyboard_step(
                            cur_live.window_id, policy, kb_target, specs=specs
                        )
                        self._backend.post_key(
                            cur_live.hwnd, mod_spec, down=True, target_hwnd=kb_target
                        )
                        pressed_mods.append(mod_spec)
                        self._sleep_ms(step_delay)
                    for idx, prim_spec in enumerate(primaries):
                        cur_live = self._revalidate_keyboard_step(
                            cur_live.window_id, policy, kb_target, specs=specs
                        )
                        self._backend.post_key(
                            cur_live.hwnd,
                            prim_spec,
                            down=True,
                            target_hwnd=kb_target,
                            alt_down=alt_without_ctrl,
                        )
                        pressed_primaries.append(prim_spec)
                        if idx + 1 < len(primaries):
                            self._sleep_ms(step_delay)
                    self._sleep_ms(hold)
                except BaseException:
                    aborted = True
                    raise
                finally:
                    first_err: BaseException | None = None
                    try:
                        self._release_pressed_keys(
                            cur_live,
                            pressed_primaries,
                            target_hwnd=kb_target,
                            step_delay_ms=step_delay,
                            aborted=aborted,
                            alt_down=alt_without_ctrl,
                        )
                    except BaseException as exc:
                        first_err = exc
                    try:
                        clear_thread_modifiers()
                    except BaseException as exc:
                        if first_err is None:
                            first_err = exc
                    try:
                        self._release_pressed_keys(
                            cur_live,
                            pressed_mods,
                            target_hwnd=kb_target,
                            step_delay_ms=step_delay,
                            aborted=aborted or (first_err is not None),
                        )
                    except BaseException as exc:
                        if first_err is None:
                            first_err = exc
                    if first_err is not None and not aborted:
                        raise first_err
                return cur_live

            live_info = self._backend.run_with_target_thread_modifiers(
                live_info.hwnd,
                kb_target,
                live_info.pid,
                modifiers,
                _deliver_thread_chord,
            )
            return {
                "ok": True,
                "action": "hotkey",
                "window_id": live_info.window_id,
                "target_hwnd_hex": f"0x{kb_target:08X}",
                "target_class": target_class,
                "keys": [s.canonical_name for s in specs],
                "vks": [s.vk for s in specs],
                "hold_ms": hold,
                "step_delay_ms": step_delay,
                "timing_applied": True,
                "focus_policy": policy.value,
                "focus_changed": False,
                "delivery_method": "hwnd_thread_scoped_chord",
                "safety": budget,
            }

        # Single non-modifier key via strictly HWND-bound PostMessageW.
        pressed: list[KeySpec] = []
        aborted = False
        try:
            for spec in specs:
                live_info = self._revalidate_keyboard_step(
                    live_info.window_id, policy, kb_target, specs=specs
                )
                self._backend.post_key(live_info.hwnd, spec, down=True, target_hwnd=kb_target)
                pressed.append(spec)
                self._sleep_ms(step_delay)
            self._sleep_ms(hold)
        except BaseException:
            aborted = True
            raise
        finally:
            self._release_pressed_keys(
                live_info,
                pressed,
                target_hwnd=kb_target,
                step_delay_ms=step_delay,
                aborted=aborted,
            )

        return {
            "ok": True,
            "action": "hotkey",
            "window_id": live_info.window_id,
            "target_hwnd_hex": f"0x{kb_target:08X}",
            "keys": [s.canonical_name for s in specs],
            "vks": [s.vk for s in specs],
            "hold_ms": hold,
            "step_delay_ms": step_delay,
            "timing_applied": True,
            **delivery,
            "safety": budget,
        }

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

        _, info = self._resolve_authorized_window(
            window_id, require_non_minimized=True, require_visible=True
        )
        if policy == FocusPolicy.VERIFY_ALLOWLISTED:
            self._assert_physical_modifiers_safe(is_text=True)
        budget = self._safety.acquire_action_slot("type_text")
        live_info, delivery, _, _ = self._prepare_target(info, policy)
        kb_target = self._resolve_keyboard_target(live_info)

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
                self._backend.post_key(live_info.hwnd, enter_spec, down=True, target_hwnd=kb_target)
                self._backend.post_key(live_info.hwnd, enter_spec, down=False, target_hwnd=kb_target)
            elif ch == "\t":
                self._backend.post_key(live_info.hwnd, tab_spec, down=True, target_hwnd=kb_target)
                self._backend.post_key(live_info.hwnd, tab_spec, down=False, target_hwnd=kb_target)
            else:
                self._backend.post_char(live_info.hwnd, ch, target_hwnd=kb_target)
            typed_count += 1

        if enter_after:
            self._sleep_ms(interval)
            live_info = self._revalidate_keyboard_step(
                live_info.window_id, policy, kb_target, specs=(enter_spec,), is_text=True
            )
            self._backend.post_key(live_info.hwnd, enter_spec, down=True, target_hwnd=kb_target)
            self._backend.post_key(live_info.hwnd, enter_spec, down=False, target_hwnd=kb_target)

        return {
            "ok": True,
            "action": "type_text",
            "window_id": live_info.window_id,
            "target_hwnd_hex": f"0x{kb_target:08X}",
            "characters_typed": typed_count,
            "pressed_enter": enter_after,
            "interval_ms": interval,
            **delivery,
            "safety": budget,
        }
