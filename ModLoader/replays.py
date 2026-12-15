"""Discover, group, and safely render recorded Crusader matches in Replay Theater."""
from bisect import bisect_right
from contextlib import contextmanager
import ctypes
from ctypes import wintypes
from dataclasses import dataclass
from datetime import datetime, timezone
import hashlib
import json
import math
import os
from pathlib import Path
import re
import secrets
import threading

from manager import is_reparse_point
from packages import ROOT, safe_parts


REPLAY_EXTENSIONS = frozenset({".html", ".htm", ".json"})
IGNORED_SUFFIXES = (".pending", ".tmp", ".part")
MAX_REPLAY_FILE_BYTES = 64 * 1024 * 1024
MAX_COMBINED_RENDER_BYTES = 96 * 1024 * 1024
MAX_TEMPLATE_BYTES = 4 * 1024 * 1024
MAX_FILES_PER_ROOT = 500
MAX_SCAN_DEPTH = 2
CHUNK_BYTES = 64 * 1024
TICKS_PER_SECOND = 40
MAX_SAFE_NUMERIC_MAGNITUDE = 1e15
MAX_JSON_INT_DIGITS = 32
MAX_COMPARE_POINTS = 240
MAX_COMPARE_TOTAL_BYTES = 2 * MAX_COMBINED_RENDER_BYTES
COMPARE_METRICS = ("gold", "food", "population", "army", "recruits", "masonry")

REPLAY_ID_RE = re.compile(r"^(?:match|rec)-(?:live|battles)-[0-9a-f]{16}$")
_SCRIPT_OPEN_RE = re.compile(r"<script\b([^>]{0,512})>", re.IGNORECASE)
_ID_DATA_RE = re.compile(r"""\bid\s*=\s*(?:"data"|'data')""", re.IGNORECASE)
_TYPE_JSON_RE = re.compile(r"""\btype\s*=\s*(?:"application/json"|'application/json')""", re.IGNORECASE)
_SCRIPT_CLOSE_RE = re.compile(r"</script\s*>", re.IGNORECASE)
_FILENAME_SEAT_RE = re.compile(r"_seat-(\d+)_([^_]+?)(?:_[0-9a-f]{32})?$", re.IGNORECASE)
_HUD_EVENT_RE = re.compile(r"^Population (\d+)/(\d+), food (\d+), gold (-?\d+), army (\d+), popularity (\d+)$")
_COMMIT_SUFFIX_RE = re.compile(r"(?:^|[_-])([0-9a-f]{7,12})$", re.IGNORECASE)
_DATE_8DIGIT_RE = re.compile(r"^(?:19|20)\d{6}$")
_SURROGATE_ESCAPE_RE = re.compile(r"\\u[dD][89a-fA-F][0-9a-fA-F]{2}")
_SURROGATE_CHAR_RE = re.compile(r"[\ud800-\udfff]")

# Win32 constants for publication-compatible, handle-confined replay reads.
_GENERIC_READ = 0x80000000
_FILE_READ_ATTRIBUTES = 0x00000080
_FILE_SHARE_READ = 0x00000001
_FILE_SHARE_WRITE = 0x00000002
_FILE_SHARE_DELETE = 0x00000004
_FILE_SHARE_ALL = _FILE_SHARE_READ | _FILE_SHARE_WRITE | _FILE_SHARE_DELETE
_OPEN_EXISTING = 3
_FILE_ATTRIBUTE_DIRECTORY = 0x00000010
_FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400
_FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000
_FILE_FLAG_BACKUP_SEMANTICS = 0x02000000
_FILE_NAME_NORMALIZED = 0x0
_VOLUME_NAME_DOS = 0x0
_INVALID_HANDLE_VALUE = ctypes.c_void_p(-1).value


class _FILETIME(ctypes.Structure):
    _fields_ = [("dwLowDateTime", wintypes.DWORD), ("dwHighDateTime", wintypes.DWORD)]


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


_WIN32_KERNEL = None


def _win32_kernel():
    global _WIN32_KERNEL
    if _WIN32_KERNEL is None:
        kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel.CreateFileW.argtypes = [
            wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p,
            wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE,
        ]
        kernel.CreateFileW.restype = wintypes.HANDLE
        kernel.GetFileInformationByHandle.argtypes = [
            wintypes.HANDLE, ctypes.POINTER(_BY_HANDLE_FILE_INFORMATION),
        ]
        kernel.GetFileInformationByHandle.restype = wintypes.BOOL
        kernel.GetFinalPathNameByHandleW.argtypes = [
            wintypes.HANDLE, wintypes.LPWSTR, wintypes.DWORD, wintypes.DWORD,
        ]
        kernel.GetFinalPathNameByHandleW.restype = wintypes.DWORD
        kernel.GetLongPathNameW.argtypes = [wintypes.LPCWSTR, wintypes.LPWSTR, wintypes.DWORD]
        kernel.GetLongPathNameW.restype = wintypes.DWORD
        kernel.CloseHandle.argtypes = [wintypes.HANDLE]
        kernel.CloseHandle.restype = wintypes.BOOL
        _WIN32_KERNEL = kernel
    return _WIN32_KERNEL


class ReplayError(ValueError):
    """Base exception for replay discovery, confinement, and rendering errors."""


class ReplayNotFoundError(ReplayError):
    """Raised when a requested replay entry or file cannot be found."""


class ReplayPathError(ReplayError):
    """Raised when a replay path escapes its allowed root or traverses a link/junction."""


class ReplayTooLargeError(ReplayError):
    """Raised when a replay file or combined render exceeds allowed size limits."""


class ReplayFormatError(ReplayError):
    """Raised when a replay file lacks a valid inert JSON match payload."""


def default_live_replays_dir():
    local_app_data = os.environ.get("LOCALAPPDATA")
    base = Path(local_app_data) if local_app_data else (Path.home() / "AppData" / "Local")
    return base / "CrusaderCaptain" / "Replays"


def default_battles_dir():
    return ROOT / "Mods" / "PlayerSkirmish" / "Battles"


def default_template_path():
    return ROOT / "Mods" / "PlayerSkirmish" / "replay.html"


def _is_within(child, parent):
    try:
        child.relative_to(parent)
        return True
    except ValueError:
        return False


def _strip_win_extended_prefix(path_str):
    if path_str.startswith("\\\\?\\UNC\\"):
        return "\\\\" + path_str[8:]
    if path_str.startswith("\\\\?\\"):
        return path_str[4:]
    return path_str


def _norm_path_key(path_str):
    return os.path.normcase(os.path.normpath(str(path_str)))


def _win32_final_path(kernel, hf):
    size = kernel.GetFinalPathNameByHandleW(hf, None, 0, _FILE_NAME_NORMALIZED | _VOLUME_NAME_DOS)
    if size == 0:
        raise ctypes.WinError(ctypes.get_last_error())
    buf = ctypes.create_unicode_buffer(size + 1)
    written = kernel.GetFinalPathNameByHandleW(hf, buf, size + 1, _FILE_NAME_NORMALIZED | _VOLUME_NAME_DOS)
    if written == 0 or written > size:
        raise ctypes.WinError(ctypes.get_last_error())
    return _strip_win_extended_prefix(buf.value[:written])


def _win32_long_path(kernel, abs_path_str):
    size = kernel.GetLongPathNameW(abs_path_str, None, 0)
    if size == 0:
        return abs_path_str
    buf = ctypes.create_unicode_buffer(size + 1)
    written = kernel.GetLongPathNameW(abs_path_str, buf, size + 1)
    if written == 0 or written > size:
        return abs_path_str
    return buf.value[:written]


def _check_ancestors_not_reparse(abs_path, *, require_all_dirs=False):
    """Verify no existing ancestor component from the volume root down to abs_path is a reparse point."""
    chain = []
    cur = Path(abs_path)
    while True:
        chain.append(cur)
        if cur.parent == cur:
            break
        cur = cur.parent
    for node in reversed(chain):
        if node.parent == node:
            continue
        if not node.exists():
            if require_all_dirs:
                raise ReplayPathError("Replay root is unavailable.")
            continue
        if is_reparse_point(node):
            raise ReplayPathError("Linked replay root or ancestor is not allowed.")
        if not node.is_dir():
            raise ReplayPathError("Replay root ancestor is not a directory.")


def validate_trusted_root(root_dir):
    """Validate root_dir and its full ancestry are real non-reparse directories and return its verified Path."""
    abs_path = Path(os.path.abspath(str(root_dir)))
    _check_ancestors_not_reparse(abs_path, require_all_dirs=True)

    if os.name == "nt":
        kernel = _win32_kernel()
        hf = kernel.CreateFileW(
            str(abs_path),
            _FILE_READ_ATTRIBUTES,
            _FILE_SHARE_ALL,
            None,
            _OPEN_EXISTING,
            _FILE_FLAG_BACKUP_SEMANTICS | _FILE_FLAG_OPEN_REPARSE_POINT,
            None,
        )
        if not hf or hf == _INVALID_HANDLE_VALUE:
            raise ReplayPathError("Replay root is unavailable.")
        try:
            info = _BY_HANDLE_FILE_INFORMATION()
            if not kernel.GetFileInformationByHandle(hf, ctypes.byref(info)):
                raise ReplayPathError("Could not inspect replay root.")
            if (info.dwFileAttributes & _FILE_ATTRIBUTE_REPARSE_POINT) or not (
                info.dwFileAttributes & _FILE_ATTRIBUTE_DIRECTORY
            ):
                raise ReplayPathError("Replay root is linked or not a directory.")
            final_path = _win32_final_path(kernel, hf)
        except ReplayError:
            raise
        except OSError as exc:
            raise ReplayPathError("Could not validate replay root: " + str(exc)) from exc
        finally:
            kernel.CloseHandle(hf)
        expected_long = _win32_long_path(kernel, str(abs_path))
        if _norm_path_key(final_path) != _norm_path_key(expected_long):
            raise ReplayPathError("Linked replay root or ancestor is not allowed.")
        return Path(final_path)

    resolved = abs_path.resolve()
    if resolved != abs_path or not resolved.is_dir():
        raise ReplayPathError("Linked replay root or ancestor is not allowed.")
    return resolved


def _is_ignored_filename(name):
    lower = name.lower()
    if any(lower.endswith(suffix) for suffix in IGNORED_SUFFIXES):
        return True
    return Path(name).suffix.lower() not in REPLAY_EXTENSIONS


def _validate_relative_parts(relative_path, *, max_depth=MAX_SCAN_DEPTH, require_replay_ext=True):
    if not isinstance(relative_path, str) or not relative_path:
        raise ReplayPathError("Replay path is empty.")
    if "\\" in relative_path or relative_path.startswith("/") or "\x00" in relative_path or _SURROGATE_CHAR_RE.search(relative_path):
        raise ReplayPathError("Unsupported replay path: " + repr(relative_path))
    try:
        parts = safe_parts(relative_path)
    except ValueError as exc:
        raise ReplayPathError(str(exc)) from exc
    if not 1 <= len(parts) <= max_depth:
        raise ReplayPathError("Replay path depth is outside allowed limits.")
    if require_replay_ext and _is_ignored_filename(parts[-1]):
        raise ReplayPathError("Unsupported or pending replay file: " + parts[-1])
    return parts


def resolve_confined_replay_path(root_dir, relative_path, *, max_depth=MAX_SCAN_DEPTH, require_replay_ext=True):
    """Validate trusted root ancestry and resolve a replay file strictly inside root_dir without following links."""
    parts = _validate_relative_parts(relative_path, max_depth=max_depth, require_replay_ext=require_replay_ext)
    trusted_root = validate_trusted_root(root_dir)
    root_norm = Path(_norm_path_key(trusted_root))

    current = trusted_root
    for part in parts:
        current = current / part
        if is_reparse_point(current):
            raise ReplayPathError("Linked replay paths are not allowed.")
        try:
            resolved = current.resolve()
        except OSError as exc:
            raise ReplayPathError("Could not resolve replay path.") from exc
        if _norm_path_key(resolved) != _norm_path_key(current) or not _is_within(Path(_norm_path_key(resolved)), root_norm):
            raise ReplayPathError("Replay path escapes its allowed folder.")
    if not current.is_file():
        raise ReplayNotFoundError("Replay file not found.")
    return current


@contextmanager
def open_confined_replay_stream(root_dir, relative_path, *, max_bytes=MAX_REPLAY_FILE_BYTES, max_depth=MAX_SCAN_DEPTH, require_replay_ext=True):
    """Open a replay file read-only with publication-safe sharing and handle-verified confinement.

    Uses FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE on Windows so concurrent
    atomic checkpoint publication (File.Replace / ReplaceFileW) is never blocked, while
    validating non-reparse attributes and GetFinalPathNameByHandleW on the opened handle.
    """
    parts = _validate_relative_parts(relative_path, max_depth=max_depth, require_replay_ext=require_replay_ext)
    trusted_root = validate_trusted_root(root_dir)
    current = trusted_root
    for part in parts:
        current = current / part
        if is_reparse_point(current):
            raise ReplayPathError("Linked replay paths are not allowed.")
    expected_final_key = _norm_path_key(trusted_root.joinpath(*parts))
    root_norm = Path(_norm_path_key(trusted_root))

    if os.name == "nt":
        import msvcrt

        kernel = _win32_kernel()
        hf = kernel.CreateFileW(
            str(current),
            _GENERIC_READ,
            _FILE_SHARE_ALL,
            None,
            _OPEN_EXISTING,
            _FILE_FLAG_OPEN_REPARSE_POINT,
            None,
        )
        if not hf or hf == _INVALID_HANDLE_VALUE:
            err = ctypes.get_last_error()
            if err in (2, 3):  # ERROR_FILE_NOT_FOUND, ERROR_PATH_NOT_FOUND
                raise ReplayNotFoundError("Replay file not found.")
            raise ReplayPathError(f"Could not safely open replay file (WinError {err}).")
        try:
            info = _BY_HANDLE_FILE_INFORMATION()
            if not kernel.GetFileInformationByHandle(hf, ctypes.byref(info)):
                raise ReplayPathError("Could not inspect opened replay handle.")
            if info.dwFileAttributes & (_FILE_ATTRIBUTE_DIRECTORY | _FILE_ATTRIBUTE_REPARSE_POINT):
                raise ReplayPathError("Replay path is linked or not a regular file.")
            file_size = (info.nFileSizeHigh << 32) | info.nFileSizeLow
            if file_size > max_bytes:
                raise ReplayTooLargeError("Replay file exceeds the maximum allowed size.")
            handle_final = _win32_final_path(kernel, hf)
            handle_key = _norm_path_key(handle_final)
            if handle_key != expected_final_key or not _is_within(Path(handle_key), root_norm):
                raise ReplayPathError("Opened replay handle escapes its allowed folder.")
            fd = msvcrt.open_osfhandle(hf, os.O_RDONLY | os.O_BINARY)
        except BaseException:
            kernel.CloseHandle(hf)
            raise
        try:
            stream = os.fdopen(fd, "rb")
        except BaseException:
            os.close(fd)
            raise
        with stream:
            yield stream
        return

    flags = os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0)
    try:
        fd = os.open(str(current), flags)
    except FileNotFoundError as exc:
        raise ReplayNotFoundError("Replay file not found.") from exc
    except OSError as exc:
        raise ReplayPathError("Could not safely open replay file: " + str(exc)) from exc
    try:
        st = os.fstat(fd)
        if not os.path.isfile(current) or st.st_size > max_bytes:
            if st.st_size > max_bytes:
                raise ReplayTooLargeError("Replay file exceeds the maximum allowed size.")
            raise ReplayPathError("Replay path is not a regular file.")
        if _norm_path_key(current.resolve()) != expected_final_key:
            raise ReplayPathError("Replay path escapes its allowed folder.")
        stream = os.fdopen(fd, "rb")
    except BaseException:
        os.close(fd)
        raise
    with stream:
        yield stream


def _read_confined_bytes_and_stat(root_dir, relative_path, *, max_bytes, max_depth=MAX_SCAN_DEPTH, require_replay_ext=True):
    try:
        with open_confined_replay_stream(
            root_dir,
            relative_path,
            max_bytes=max_bytes,
            max_depth=max_depth,
            require_replay_ext=require_replay_ext,
        ) as stream:
            st = os.fstat(stream.fileno())
            if st.st_size > max_bytes:
                raise ReplayTooLargeError("Replay file exceeds the maximum allowed size.")
            chunks = []
            total = 0
            while True:
                chunk = stream.read(min(CHUNK_BYTES, max_bytes - total + 1))
                if not chunk:
                    break
                total += len(chunk)
                if total > max_bytes:
                    raise ReplayTooLargeError("Replay file exceeds the maximum allowed size.")
                chunks.append(chunk)
            return b"".join(chunks), total, st.st_mtime, st.st_mtime_ns
    except ReplayError:
        raise
    except FileNotFoundError as exc:
        raise ReplayNotFoundError("Replay file not found.") from exc
    except OSError as exc:
        raise ReplayPathError("Could not safely read replay file: " + str(exc)) from exc


def _reject_nonstandard_json_constant(token):
    raise ReplayFormatError("Replay JSON contains unsupported numeric constant: " + str(token))


def _parse_finite_float(token):
    value = float(token)
    if not math.isfinite(value):
        raise ReplayFormatError("Replay JSON contains non-finite float: " + str(token))
    return value


def _parse_bounded_int(token):
    digits = token[1:] if token.startswith("-") else token
    if len(digits) > MAX_JSON_INT_DIGITS:
        raise ReplayFormatError("Replay JSON integer exceeds allowed digit length.")
    return int(token)


def _reject_unpaired_surrogates(value):
    """Iteratively verify no decoded JSON string key or value contains unpaired UTF-16 surrogates."""
    stack = [value]
    while stack:
        current = stack.pop()
        if isinstance(current, str):
            if _SURROGATE_CHAR_RE.search(current):
                raise ReplayFormatError("Replay JSON contains unpaired Unicode surrogates.")
        elif isinstance(current, list):
            stack.extend(current)
        elif isinstance(current, dict):
            for key, item in current.items():
                if isinstance(key, str) and _SURROGATE_CHAR_RE.search(key):
                    raise ReplayFormatError("Replay JSON contains unpaired Unicode surrogates.")
                stack.append(item)


def extract_replay_payload(source_text, *, is_json_file=False):
    """Extract inert JSON replay payload from HTML or raw JSON without executing markup."""
    if not isinstance(source_text, str):
        raise ReplayFormatError("Replay content must be text.")
    stripped = source_text.lstrip()
    if is_json_file or stripped.startswith("{"):
        if not stripped.startswith("{"):
            raise ReplayFormatError("Replay JSON must start with an object.")
        raw_json = stripped
    else:
        data_tag = None
        for match in _SCRIPT_OPEN_RE.finditer(source_text):
            attrs = match.group(1)
            if _ID_DATA_RE.search(attrs) and _TYPE_JSON_RE.search(attrs):
                data_tag = match
                break
        if data_tag is None:
            raise ReplayFormatError("Missing replay data element.")
        close_match = _SCRIPT_CLOSE_RE.search(source_text, data_tag.end())
        if close_match is None:
            raise ReplayFormatError("Incomplete replay data element.")
        raw_json = source_text[data_tag.end():close_match.start()].strip()
        if not raw_json or raw_json == "__MATCH_DATA__" or not raw_json.startswith("{"):
            raise ReplayFormatError("Replay data element is empty or unpopulated.")
    if _SURROGATE_CHAR_RE.search(raw_json):
        raise ReplayFormatError("Replay JSON contains unpaired Unicode surrogates.")
    try:
        payload = json.loads(
            raw_json,
            parse_constant=_reject_nonstandard_json_constant,
            parse_float=_parse_finite_float,
            parse_int=_parse_bounded_int,
        )
    except ReplayError:
        raise
    except (json.JSONDecodeError, ValueError, TypeError, RecursionError, OverflowError) as exc:
        raise ReplayFormatError("Replay payload is not valid JSON.") from exc
    if _SURROGATE_ESCAPE_RE.search(raw_json):
        _reject_unpaired_surrogates(payload)
    return payload


def extract_records(payload):
    """Validate replay payload shape and return (records_list, is_multi_container)."""
    if not isinstance(payload, dict):
        raise ReplayFormatError("Replay payload must be a JSON object.")
    is_container = isinstance(payload.get("recordings"), list)
    records = payload["recordings"] if is_container else [payload]
    if not records:
        raise ReplayFormatError("Replay contains no recordings.")
    for rec in records:
        if not isinstance(rec, dict):
            raise ReplayFormatError("Replay recording entry must be an object.")
        has_frames = isinstance(rec.get("frames"), list)
        has_tactical = isinstance(rec.get("tactical"), dict) and bool(rec.get("tactical"))
        has_economy = isinstance(rec.get("economy"), dict) and bool(rec.get("economy"))
        if not (has_frames or has_tactical or has_economy):
            raise ReplayFormatError("No supported replay payload found.")
    return records, is_container


def _is_finite_number(value):
    if not isinstance(value, (int, float)) or isinstance(value, bool):
        return False
    try:
        return math.isfinite(value) and abs(value) <= MAX_SAFE_NUMERIC_MAGNITUDE
    except OverflowError:
        return False


def _safe_int(value, default=0):
    if not _is_finite_number(value):
        return default
    try:
        return int(value)
    except (ValueError, OverflowError):
        return default


def _is_native_record(record):
    sv = record.get("schemaVersion")
    return _is_finite_number(sv) and sv >= 3


def _raw_map_name(record):
    raw_map = record.get("map")
    return raw_map if isinstance(raw_map, str) and raw_map.strip() else None


def _raw_match_id(record):
    raw_id = record.get("matchId")
    return raw_id if isinstance(raw_id, str) and raw_id.strip() else None


def _as_native(record, tick):
    if not _is_finite_number(tick):
        return None
    anchors = record.get("clockMap")
    if not isinstance(anchors, list) or not anchors:
        return tick
    valid = [
        row for row in anchors
        if isinstance(row, list) and len(row) >= 2 and _is_finite_number(row[0]) and _is_finite_number(row[1])
    ]
    if not valid:
        return tick
    steps = [row[0] for row in valid]
    idx = bisect_right(steps, tick) - 1
    step, native = valid[max(0, idx)]
    result = native + tick - step
    return result if _is_finite_number(result) else None


def _source_seat(record):
    seat = record.get("recordingSeat")
    if isinstance(seat, int) and not isinstance(seat, bool) and 0 < seat <= 1024:
        return seat
    scores = record.get("scores")
    if isinstance(scores, list) and scores and isinstance(scores[0], dict):
        first_seat = scores[0].get("seat")
        if isinstance(first_seat, int) and not isinstance(first_seat, bool) and 0 < first_seat <= 1024:
            return first_seat
    return 1


def _filename_seat_hint(filename):
    stem = Path(filename).stem
    match = _FILENAME_SEAT_RE.search(stem)
    if not match:
        return None, None
    try:
        seat = int(match.group(1))
    except ValueError:
        seat = None
    lord = match.group(2).strip() or None
    return seat, lord


def _record_has_world(record):
    tactical = record.get("tactical")
    if isinstance(tactical, dict):
        chunks = tactical.get("chunks")
        if isinstance(chunks, list) and chunks:
            return True
    frames = record.get("frames")
    if isinstance(frames, list):
        for frame in frames:
            if not isinstance(frame, dict):
                continue
            if frame.get("worldRecorded") is False:
                continue
            if isinstance(frame.get("troops"), list) or isinstance(frame.get("buildings"), list):
                return True
    return False


def _record_ticks(record, is_native):
    def clock(t):
        if not _is_finite_number(t):
            return None
        return _as_native(record, t) if is_native else t

    def frame_tick(frame):
        if is_native and _is_finite_number(frame.get("nativeTick")):
            return frame["nativeTick"]
        raw = frame.get("tick")
        return clock(raw) if _is_finite_number(raw) else None

    frames = record.get("frames") if isinstance(record.get("frames"), list) else []
    eco = record.get("economy") if isinstance(record.get("economy"), dict) else {}
    eco_samples = eco.get("samples") if isinstance(eco.get("samples"), list) else []
    tactical = record.get("tactical") if isinstance(record.get("tactical"), dict) else {}
    chunks = tactical.get("chunks") if isinstance(tactical.get("chunks"), list) else []

    start_candidates = []
    if frames and isinstance(frames[0], dict):
        t0 = frame_tick(frames[0])
        if _is_finite_number(t0):
            start_candidates.append(t0)
    if eco_samples and isinstance(eco_samples[0], dict) and _is_finite_number(eco_samples[0].get("tick")):
        start_candidates.append(eco_samples[0]["tick"])
    if chunks and isinstance(chunks[0], dict) and _is_finite_number(chunks[0].get("tick")):
        start_candidates.append(chunks[0]["tick"])

    end_candidates = [0]
    if is_native and _is_finite_number(record.get("nativeTick")):
        end_candidates.append(record["nativeTick"])
    elif _is_finite_number(record.get("tick")):
        t_rec = clock(record["tick"])
        if _is_finite_number(t_rec):
            end_candidates.append(t_rec)
    if eco_samples and isinstance(eco_samples[-1], dict) and _is_finite_number(eco_samples[-1].get("tick")):
        end_candidates.append(eco_samples[-1]["tick"])
    if frames and isinstance(frames[-1], dict):
        tl = frame_tick(frames[-1])
        if _is_finite_number(tl):
            end_candidates.append(tl)
    if chunks and isinstance(chunks[-1], dict):
        last_chunk = chunks[-1]
        chunk_samples = last_chunk.get("samples") if isinstance(last_chunk.get("samples"), list) else []
        if chunk_samples and isinstance(chunk_samples[-1], dict) and _is_finite_number(chunk_samples[-1].get("tick")):
            end_candidates.append(chunk_samples[-1]["tick"])
        elif _is_finite_number(last_chunk.get("tick")):
            end_candidates.append(last_chunk["tick"])

    first_tick = _safe_int(min(start_candidates), 0) if start_candidates else 0
    last_tick = _safe_int(max(end_candidates), 0) if end_candidates else 0
    if last_tick < first_tick:
        last_tick = first_tick
    return first_tick, last_tick


def _outcome_tone(outcome_text):
    lower = (outcome_text or "").strip().lower()
    if not lower:
        return "neutral"
    if "victorious" in lower or lower.startswith("won by "):
        return "victory"
    if "defeated" in lower or "eliminated" in lower:
        return "defeat"
    if lower == "recording":
        return "recording"
    return "neutral"


def _merged_outcome(lords, outcomes):
    winners = [p["name"] for p in lords if p.get("winner") or p.get("outcome") == "Frontier lord victorious"]
    if winners:
        return "Won by " + ", ".join(winners)
    eliminated = [p["name"] for p in lords if p.get("outcome") == "Frontier lord eliminated"]
    if eliminated:
        return ", ".join(eliminated) + " eliminated"
    non_empty = [o for o in outcomes if o]
    if non_empty and all(o == non_empty[0] for o in non_empty) and len(non_empty) == len(outcomes):
        return non_empty[0]
    if len(outcomes) > 1:
        return "Partial seat recordings"
    return non_empty[0] if non_empty else "Outcome unrecorded"


@dataclass(frozen=True)
class _RecordSummary:
    schema_version: object
    is_native: bool
    raw_map: object
    map_display: str
    match_id: object
    seat: int
    lord_name: str
    outcome: object
    first_tick: int
    last_tick: int
    peace_minutes: object
    has_world: bool
    scores: tuple  # tuple of (seat, name, winner_bool, eliminated_bool, outcome_str_or_None)


@dataclass(frozen=True)
class _FileSummary:
    root_key: str
    relative_path: str
    filename: str
    stem: str
    file_size: int
    mtime: float
    mtime_ns: int
    is_container: bool
    records: tuple  # tuple of _RecordSummary


@dataclass(frozen=True)
class _SeatSelection:
    root_key: str
    relative_path: str
    filename: str
    file_size: int
    mtime: float
    mtime_ns: int
    is_container: bool
    summary: _RecordSummary


@dataclass(frozen=True)
class _RecordSelector:
    root_key: str
    relative_path: str
    seat: int
    match_id: object
    raw_map: object
    is_native: bool


@dataclass(frozen=True)
class _RenderTarget:
    replay_id: str
    is_combined: bool
    is_native: bool
    selectors: tuple  # tuple of _RecordSelector
    title: str = ""


def _summarize_record(rec, filename):
    try:
        sv = rec.get("schemaVersion")
        is_native = _is_native_record(rec)
        raw_map = _raw_map_name(rec)
        map_display = raw_map.strip() if raw_map else "Unknown map"
        match_id = _raw_match_id(rec)
        seat = _source_seat(rec)
        raw_outcome = rec.get("outcome")
        outcome = raw_outcome.strip() if isinstance(raw_outcome, str) and raw_outcome.strip() else None
        peace = rec.get("peaceMinutes")
        peace_minutes = _safe_int(peace, None) if _is_finite_number(peace) else None
        first_tick, last_tick = _record_ticks(rec, is_native)
        has_world = _record_has_world(rec)

        parsed_scores = []
        lord_name = None
        if isinstance(rec.get("scores"), list):
            for entry in rec["scores"]:
                if not isinstance(entry, dict):
                    continue
                p_seat = entry.get("seat")
                if not (isinstance(p_seat, int) and not isinstance(p_seat, bool) and 0 < p_seat <= 1024):
                    continue
                raw_name = entry.get("name")
                p_name = raw_name.strip() if isinstance(raw_name, str) and raw_name.strip() else f"Seat {p_seat}"
                p_winner = entry.get("winner") in (1, True)
                p_elim = bool(_is_finite_number(entry.get("eliminationTick")) and entry.get("eliminationTick") > 0)
                p_out = entry.get("outcome") if isinstance(entry.get("outcome"), str) and entry.get("outcome").strip() else None
                parsed_scores.append((p_seat, p_name, p_winner, p_elim, p_out))
                if p_seat == seat:
                    lord_name = p_name
        if not lord_name:
            hint_seat, hint_lord = _filename_seat_hint(filename)
            if hint_lord and (hint_seat is None or hint_seat == seat):
                lord_name = hint_lord
            else:
                lord_name = f"Seat {seat}"
        return _RecordSummary(
            schema_version=_safe_int(sv, None) if _is_finite_number(sv) else None,
            is_native=is_native,
            raw_map=raw_map,
            map_display=map_display,
            match_id=match_id,
            seat=seat,
            lord_name=lord_name,
            outcome=outcome,
            first_tick=first_tick,
            last_tick=last_tick,
            peace_minutes=peace_minutes,
            has_world=has_world,
            scores=tuple(parsed_scores),
        )
    except ReplayError:
        raise
    except (ValueError, TypeError, OverflowError, KeyError, IndexError, ArithmeticError, RecursionError) as exc:
        raise ReplayFormatError("Malformed replay metadata.") from exc


def _record_matches_selector(rec, selector):
    return (
        _source_seat(rec) == selector.seat
        and _raw_match_id(rec) == selector.match_id
        and _raw_map_name(rec) == selector.raw_map
        and _is_native_record(rec) == selector.is_native
    )


def _deterministic_id(prefix, root_key, key_material):
    digest = hashlib.sha256(f"{prefix}:{root_key}:{key_material}".encode("utf-8")).hexdigest()[:16]
    return f"{prefix}-{root_key}-{digest}"


def _format_seat_coverage(recorded_seats, total_seats, *, is_legacy, source_key):
    count = len(recorded_seats)
    if count > 1:
        if total_seats > count:
            return f"{count} of {total_seats} seats recorded"
        return f"{count} seats combined"
    if source_key == "battles":
        if total_seats > 0:
            return f"{total_seats} lords · Legacy skirmish" if is_legacy else f"{total_seats} lords"
        return "Skirmish battle"
    seat_num = recorded_seats[0]
    if total_seats > 1:
        return f"Seat {seat_num} of {total_seats} recorded"
    return f"Seat {seat_num} recorded"


def _duration_seconds(first_tick, last_tick):
    return _safe_int(round(max(0, last_tick - first_tick) / float(TICKS_PER_SECOND)), 0)


def _display_ticks(first_tick, last_tick):
    return max(0, last_tick - (0 if first_tick == 1 else first_tick))


def _iso_utc(timestamp):
    try:
        return datetime.fromtimestamp(timestamp, tz=timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    except (ValueError, OSError, OverflowError):
        return ""


def _safe_json_for_script(payload):
    try:
        return (
            json.dumps(payload, ensure_ascii=False, separators=(",", ":"), allow_nan=False)
            .replace("<", "\\u003c")
            .replace("\u2028", "\\u2028")
            .replace("\u2029", "\\u2029")
        )
    except (TypeError, ValueError, OverflowError, RecursionError) as exc:
        raise ReplayFormatError("Replay payload could not be serialized safely.") from exc


def ensure_trusted_replays_dir(folder):
    """Validate ancestry, create the live replays directory step-by-step without crossing links, and return verified Path."""
    abs_target = Path(os.path.abspath(str(folder)))
    _check_ancestors_not_reparse(abs_target, require_all_dirs=False)

    # Create missing leaf directories one component at a time, checking every step for reparse points.
    missing = []
    cur = abs_target
    while not cur.exists():
        missing.append(cur)
        if cur.parent == cur:
            break
        cur = cur.parent
    for directory in reversed(missing):
        directory.mkdir(exist_ok=True)
        if is_reparse_point(directory) or not directory.is_dir():
            raise ReplayPathError("Refusing to use a linked replays folder.")

    return validate_trusted_root(abs_target)


def open_replays_folder(folder):
    """Validate ancestry, create the live replays directory step-by-step without crossing links, and open it."""
    trusted = ensure_trusted_replays_dir(folder)
    if hasattr(os, "startfile"):
        os.startfile(str(trusted))
    else:
        raise ReplayError("Opening folders is only supported on Windows.")
    return trusted


def publish_replay_html(source_path, live_dir, *, filename):
    """Validate a staged Replay Theater HTML file and atomically publish it into live_dir."""
    parts = _validate_relative_parts(filename, max_depth=1, require_replay_ext=True)
    safe_name = parts[0]
    if Path(safe_name).suffix.lower() != ".html":
        raise ReplayPathError("Published replay filename must end with .html.")

    src = Path(source_path)
    raw_bytes, read_size, _, _ = _read_confined_bytes_and_stat(
        src.parent,
        src.name,
        max_bytes=MAX_REPLAY_FILE_BYTES,
        max_depth=1,
        require_replay_ext=True,
    )
    if read_size == 0:
        raise ReplayFormatError("Generated replay file is empty.")
    try:
        text = raw_bytes.decode("utf-8-sig")
    except UnicodeDecodeError as exc:
        raise ReplayFormatError("Generated replay file is not valid UTF-8.") from exc
    payload = extract_replay_payload(text, is_json_file=False)
    extract_records(payload)

    trusted_dir = ensure_trusted_replays_dir(live_dir)
    final_path = trusted_dir / safe_name
    if is_reparse_point(final_path):
        raise ReplayPathError("Refusing to overwrite a linked replay file.")
    root_norm = Path(_norm_path_key(trusted_dir))
    if not _is_within(Path(_norm_path_key(final_path)), root_norm):
        raise ReplayPathError("Published replay path escapes the allowed folder.")

    pending_path = trusted_dir / f"{safe_name}.{secrets.token_hex(8)}.pending"
    flags = os.O_WRONLY | os.O_CREAT | os.O_EXCL | getattr(os, "O_BINARY", 0)
    try:
        fd = os.open(str(pending_path), flags, 0o600)
        try:
            handle = os.fdopen(fd, "wb")
        except BaseException:
            os.close(fd)
            raise
        with handle:
            handle.write(raw_bytes)
            handle.flush()
            os.fsync(handle.fileno())
        if is_reparse_point(final_path):
            raise ReplayPathError("Refusing to overwrite a linked replay file.")
        os.replace(pending_path, final_path)
    finally:
        try:
            if pending_path.exists():
                pending_path.unlink()
        except OSError:
            pass
    return final_path, read_size


def _downsample_series(points, max_points=MAX_COMPARE_POINTS):
    """Downsample sorted [tick, value] pairs while preserving endpoints and bucket min/max peaks."""
    if not points:
        return []
    # Deduplicate same-tick points keeping the latest observation at each tick.
    ordered = []
    for tick, val in sorted(points, key=lambda row: row[0]):
        if ordered and ordered[-1][0] == tick:
            ordered[-1] = [tick, val]
        else:
            ordered.append([tick, val])
    if len(ordered) <= max_points:
        return ordered
    first = ordered[0]
    last = ordered[-1]
    interior = ordered[1:-1]
    bucket_count = max(1, (max_points - 2) // 2)
    step = len(interior) / float(bucket_count)
    reduced = [first]
    for idx in range(bucket_count):
        start = int(idx * step)
        end = int((idx + 1) * step) if idx + 1 < bucket_count else len(interior)
        if start >= end:
            continue
        bucket = interior[start:end]
        min_i = 0
        max_i = 0
        for pos, item in enumerate(bucket):
            if item[1] < bucket[min_i][1]:
                min_i = pos
            if item[1] > bucket[max_i][1]:
                max_i = pos
        if min_i == max_i:
            reduced.append(bucket[min_i])
        elif min_i < max_i:
            reduced.append(bucket[min_i])
            reduced.append(bucket[max_i])
        else:
            reduced.append(bucket[max_i])
            reduced.append(bucket[min_i])
    if reduced[-1][0] != last[0] or reduced[-1][1] != last[1]:
        reduced.append(last)
    return reduced


def _series_stats(raw_points):
    if not raw_points:
        return None, None, None
    peak_tick, peak_val = raw_points[0]
    for tick, val in raw_points[1:]:
        if val > peak_val:
            peak_val = val
            peak_tick = tick
    final_val = raw_points[-1][1]
    return peak_val, peak_tick, final_val


def _clean_short_str(value, max_len=64):
    if not isinstance(value, str):
        return None
    cleaned = value.strip()
    if not cleaned or len(cleaned) > max_len:
        return None
    return cleaned


def _extract_commit_metadata(records, filename):
    explicit_build = None
    for rec in records:
        for field in ("commit", "gitCommit", "revision"):
            val = _clean_short_str(rec.get(field), 64)
            if val:
                return val, _clean_short_str(rec.get("build"), 64)
        if explicit_build is None:
            explicit_build = _clean_short_str(rec.get("build"), 64)
    if filename:
        stem = Path(filename).stem
        # Strip a 32-hex matchId suffix if present before looking for short commit tags.
        trimmed = re.sub(r"_[0-9a-f]{32}$", "", stem, flags=re.IGNORECASE)
        match = _COMMIT_SUFFIX_RE.search(trimmed)
        if match:
            candidate = match.group(1)
            if not _DATE_8DIGIT_RE.fullmatch(candidate):
                return candidate, explicit_build
    return explicit_build, explicit_build


def _extract_comparison_side(replay_id, target, selected_records, file_meta, *, requested_seat=None):
    """Extract normalized headline metrics and downsampled curves for one replay side."""
    ordered_records = sorted(selected_records, key=_source_seat)
    is_native = all(_is_native_record(rec) for rec in ordered_records)
    is_combined = target.is_combined and len(ordered_records) > 1
    first_rec = ordered_records[0]

    def clock(rec, tick):
        if not _is_finite_number(tick):
            return None
        return _as_native(rec, tick) if is_native else tick

    def frame_tick(rec, frame):
        if is_native and _is_finite_number(frame.get("nativeTick")):
            return frame["nativeTick"]
        raw = frame.get("tick")
        return clock(rec, raw) if _is_finite_number(raw) else None

    # Merge scoreboard & participant metadata across selected recordings.
    people = {}
    score_map = {}
    seat_outcomes = {}
    recorded_seats = []
    for rec, sel in zip(ordered_records, sorted(target.selectors, key=lambda s: s.seat)):
        seat = _source_seat(rec)
        if seat not in recorded_seats:
            recorded_seats.append(seat)
        raw_out = rec.get("outcome")
        out_str = raw_out.strip() if isinstance(raw_out, str) and raw_out.strip() else None
        if is_native and out_str:
            seat_outcomes[seat] = out_str
            people.setdefault(seat, f"Seat {seat}")
        scores = rec.get("scores")
        if isinstance(scores, list):
            for entry in scores:
                if not isinstance(entry, dict):
                    continue
                p_seat = entry.get("seat")
                if not (isinstance(p_seat, int) and not isinstance(p_seat, bool) and 0 < p_seat <= 1024):
                    continue
                raw_name = entry.get("name")
                p_name = raw_name.strip() if isinstance(raw_name, str) and raw_name.strip() else f"Seat {p_seat}"
                raw_elim = entry.get("eliminationTick")
                elim_tick = _safe_int(clock(rec, raw_elim), 0) if _is_finite_number(raw_elim) and raw_elim > 0 else 0
                raw_recruits = entry.get("recruits")
                raw_lost = entry.get("buildingsLost")
                raw_p_out = entry.get("outcome")
                p_out = raw_p_out.strip() if isinstance(raw_p_out, str) and raw_p_out.strip() else None
                existing = score_map.get(p_seat)
                if existing is None or p_seat == seat:
                    score_map[p_seat] = {
                        "seat": p_seat,
                        "name": p_name,
                        "winner": entry.get("winner") in (1, True),
                        "eliminationTick": elim_tick,
                        "recruits": _safe_int(raw_recruits, None) if _is_finite_number(raw_recruits) else None,
                        "buildingsLost": _safe_int(raw_lost, None) if _is_finite_number(raw_lost) else None,
                        "outcome": p_out,
                    }
                if p_name and (p_seat not in people or p_seat == seat or re.fullmatch(r"Seat \d+", people[p_seat])):
                    people[p_seat] = p_name
        if seat not in people or re.fullmatch(r"Seat \d+", people[seat]):
            hint_seat, hint_lord = _filename_seat_hint(Path(sel.relative_path).name)
            if hint_lord and (hint_seat is None or hint_seat == seat):
                people[seat] = hint_lord
            else:
                people[seat] = f"Seat {seat}"

    available_seat_ids = sorted(set(recorded_seats) | set(people.keys()))
    if not available_seat_ids:
        available_seat_ids = [_source_seat(first_rec)]

    if requested_seat is not None:
        if requested_seat not in available_seat_ids:
            raise ValueError(f"Seat {requested_seat} is not present in replay {replay_id}.")
        target_seat = requested_seat
    else:
        target_seat = recorded_seats[0]

    seat_rec = next((r for r in ordered_records if _source_seat(r) == target_seat), first_rec)
    seat_is_recorded = target_seat in recorded_seats

    # Timeline bounds across selected records.
    tick_bounds = [_record_ticks(rec, is_native) for rec in ordered_records]
    first_tick = min(b[0] for b in tick_bounds)
    last_tick = max(b[1] for b in tick_bounds)

    # Identify world publisher record(s) (aligned with replay.html prepareReplay).
    world_seat = next(
        (r.get("battlefieldSeat") for r in ordered_records if isinstance(r.get("battlefieldSeat"), int) and not isinstance(r.get("battlefieldSeat"), bool)),
        None,
    )
    world_records = [r for r in ordered_records if _source_seat(r) == world_seat] if (is_native and world_seat is not None) else ordered_records
    if not world_records:
        world_records = ordered_records
    world_rec = next(
        (
            r for r in world_records
            if isinstance(r.get("tactical"), dict)
            and isinstance(r["tactical"].get("chunks"), list)
            and r["tactical"]["chunks"]
        ),
        world_records[0],
    )

    # 1. Economy series: Gold, Food, Population + production counters + optional explicit recruits.
    gold_map = {}
    food_map = {}
    pop_map = {}
    explicit_recruits_map = {}
    counters_latest = {}
    eco_source = None

    # First read private economy.samples for target_seat across records.
    has_v3_eco = False
    for rec in ordered_records:
        eco = rec.get("economy")
        if not isinstance(eco, dict):
            continue
        samples = eco.get("samples")
        if isinstance(samples, list):
            for sample in samples:
                if not isinstance(sample, dict) or sample.get("seat") != target_seat:
                    continue
                t = sample.get("tick")
                if not _is_finite_number(t):
                    continue
                ti = _safe_int(t, None)
                if ti is None or ti < 0:
                    continue
                has_v3_eco = True
                if _is_finite_number(sample.get("gold")):
                    gold_map[ti] = _safe_int(sample["gold"])
                if _is_finite_number(sample.get("food")):
                    food_map[ti] = _safe_int(sample["food"])
                if _is_finite_number(sample.get("population")):
                    pop_map[ti] = _safe_int(sample["population"])
                if _is_finite_number(sample.get("recruits")):
                    explicit_recruits_map[ti] = _safe_int(sample["recruits"])
                counters = sample.get("counters")
                if isinstance(counters, dict):
                    for ckey in ("stoneProduced", "ironProduced", "foodProduced", "woodProduced"):
                        if _is_finite_number(counters.get(ckey)):
                            prev_t, _ = counters_latest.get(ckey, (-1, 0))
                            if ti >= prev_t:
                                counters_latest[ckey] = (ti, _safe_int(counters[ckey]))
        public_samples = eco.get("publicSamples")
        if isinstance(public_samples, list):
            for sample in public_samples:
                if not isinstance(sample, dict) or sample.get("seat") != target_seat:
                    continue
                t = sample.get("tick")
                if not _is_finite_number(t):
                    continue
                ti = _safe_int(t, None)
                if ti is None or ti < 0:
                    continue
                counters = sample.get("counters")
                if isinstance(counters, dict):
                    for ckey in ("stoneProduced", "ironProduced", "foodProduced", "woodProduced"):
                        if _is_finite_number(counters.get(ckey)):
                            prev_t, _ = counters_latest.get(ckey, (-1, 0))
                            if ti >= prev_t:
                                counters_latest[ckey] = (ti, _safe_int(counters[ckey]))

    if has_v3_eco:
        eco_source = "economy.samples"
    elif seat_is_recorded:
        # Legacy/non-economy fallback: frames, reviews, and HUD log events.
        if not is_native and isinstance(seat_rec.get("events"), list):
            for ev in seat_rec["events"]:
                if not isinstance(ev, dict):
                    continue
                msg = ev.get("message")
                t = ev.get("tick")
                if not isinstance(msg, str) or not _is_finite_number(t):
                    continue
                m = _HUD_EVENT_RE.match(msg)
                if not m:
                    continue
                ti = _safe_int(t, None)
                if ti is None or ti < 0:
                    continue
                pop_map[ti] = int(m.group(1))
                food_map[ti] = int(m.group(3))
                gold_map[ti] = int(m.group(4))
                eco_source = eco_source or "events"
        frames_list = seat_rec.get("frames") if isinstance(seat_rec.get("frames"), list) else []
        for frame in frames_list:
            if not isinstance(frame, dict):
                continue
            t = frame_tick(seat_rec, frame)
            if not _is_finite_number(t):
                continue
            ti = _safe_int(t, None)
            if ti is None or ti < 0:
                continue
            if _is_finite_number(frame.get("gold")):
                gold_map[ti] = _safe_int(frame["gold"])
                eco_source = "frames"
            if _is_finite_number(frame.get("food")):
                food_map[ti] = _safe_int(frame["food"])
                eco_source = eco_source or "frames"
            if _is_finite_number(frame.get("population")):
                pop_map[ti] = _safe_int(frame["population"])
                eco_source = eco_source or "frames"
            if _is_finite_number(frame.get("recruits")):
                explicit_recruits_map[ti] = _safe_int(frame["recruits"])
        reviews_list = seat_rec.get("reviews") if isinstance(seat_rec.get("reviews"), list) else []
        for review in reviews_list:
            if not isinstance(review, dict):
                continue
            r_seat = review.get("seat")
            if r_seat is not None and r_seat != target_seat:
                continue
            t = clock(seat_rec, review.get("tick"))
            if not _is_finite_number(t):
                continue
            ti = _safe_int(t, None)
            if ti is None or ti < 0:
                continue
            if _is_finite_number(review.get("gold")) and ti not in gold_map:
                gold_map[ti] = _safe_int(review["gold"])
                eco_source = eco_source or "reviews"
            if _is_finite_number(review.get("food")) and ti not in food_map:
                food_map[ti] = _safe_int(review["food"])
                eco_source = eco_source or "reviews"
            if _is_finite_number(review.get("population")) and ti not in pop_map:
                pop_map[ti] = _safe_int(review["population"])
                eco_source = eco_source or "reviews"

    # 2. Army Size & Recruits series from tactical chunks + world frames + fallback reviews/events.
    army_map = {}
    first_seen_serial_tick = {}
    army_source = None

    def _record_serial_tick(serial, tick_val):
        prev_t = first_seen_serial_tick.get(serial)
        if prev_t is None or tick_val < prev_t:
            first_seen_serial_tick[serial] = tick_val

    tactical = world_rec.get("tactical") if isinstance(world_rec.get("tactical"), dict) else None
    tactical_chunks = tactical.get("chunks") if isinstance(tactical, dict) and isinstance(tactical.get("chunks"), list) else []
    if tactical_chunks:
        army_source = "tactical"
        sorted_chunks = sorted(
            (c for c in tactical_chunks if isinstance(c, dict) and _is_finite_number(c.get("tick"))),
            key=lambda c: c["tick"],
        )
        for chunk in sorted_chunks:
            ct = _safe_int(chunk["tick"], None)
            if ct is None or ct < 0:
                continue
            active_units = {}
            target_alive = 0
            units = chunk.get("units") if isinstance(chunk.get("units"), list) else []
            for row in units:
                if not isinstance(row, list) or len(row) < 2:
                    continue
                u_seat = row[0]
                u_type = row[1]
                is_target = u_seat == target_seat and u_type != 55
                if len(row) >= 5 and _is_finite_number(row[4]):
                    serial = _safe_int(row[4])
                    prev = active_units.get(serial)
                    if prev is True:
                        target_alive -= 1
                    active_units[serial] = is_target
                    if is_target:
                        target_alive += 1
                        _record_serial_tick(serial, ct)
                elif is_target:
                    target_alive += 1
            army_map[ct] = target_alive

            deltas = chunk.get("samples") if isinstance(chunk.get("samples"), list) else []
            for delta in deltas:
                if not isinstance(delta, dict) or not _is_finite_number(delta.get("tick")):
                    continue
                dt = _safe_int(delta["tick"], None)
                if dt is None or dt < 0:
                    continue
                removed = delta.get("removed")
                if isinstance(removed, list):
                    for raw_id in removed:
                        if _is_finite_number(raw_id):
                            prev = active_units.pop(_safe_int(raw_id), None)
                            if prev is True:
                                target_alive -= 1
                upsert = delta.get("upsert")
                if isinstance(upsert, list):
                    for row in upsert:
                        if not isinstance(row, list) or len(row) < 5 or not _is_finite_number(row[4]):
                            continue
                        serial = _safe_int(row[4])
                        is_target = row[0] == target_seat and row[1] != 55
                        prev = active_units.get(serial)
                        if prev is True:
                            target_alive -= 1
                        active_units[serial] = is_target
                        if is_target:
                            target_alive += 1
                            _record_serial_tick(serial, dt)
                army_map[dt] = max(0, target_alive)

    # Merge frame troop censuses (primary for legacy replays, supplement for gaps in native).
    for rec in world_records:
        frames_list = rec.get("frames") if isinstance(rec.get("frames"), list) else []
        for frame in frames_list:
            if not isinstance(frame, dict) or frame.get("worldRecorded") is False:
                continue
            troops = frame.get("troops")
            if not isinstance(troops, list):
                continue
            t = frame_tick(rec, frame)
            if not _is_finite_number(t):
                continue
            ti = _safe_int(t, None)
            if ti is None or ti < 0:
                continue
            count = 0
            for row in troops:
                if not isinstance(row, list) or len(row) < 2:
                    continue
                if row[0] == target_seat and row[1] != 55:
                    count += 1
                    if len(row) >= 5 and _is_finite_number(row[4]):
                        _record_serial_tick(_safe_int(row[4]), ti)
            if ti not in army_map:
                army_map[ti] = count
                army_source = army_source or "frames"

    if not army_map and seat_is_recorded:
        reviews_list = seat_rec.get("reviews") if isinstance(seat_rec.get("reviews"), list) else []
        for review in reviews_list:
            if not isinstance(review, dict):
                continue
            r_seat = review.get("seat")
            if r_seat is not None and r_seat != target_seat:
                continue
            t = clock(seat_rec, review.get("tick"))
            if not _is_finite_number(t):
                continue
            ti = _safe_int(t, None)
            if ti is None or ti < 0:
                continue
            if _is_finite_number(review.get("fieldArmy")) or _is_finite_number(review.get("keepGuard")):
                army_map[ti] = _safe_int(review.get("fieldArmy"), 0) + _safe_int(review.get("keepGuard"), 0)
                army_source = "reviews"
        if not army_map and not is_native and isinstance(seat_rec.get("events"), list):
            for ev in seat_rec["events"]:
                if not isinstance(ev, dict):
                    continue
                msg = ev.get("message")
                t = ev.get("tick")
                if isinstance(msg, str) and _is_finite_number(t):
                    m = _HUD_EVENT_RE.match(msg)
                    if m:
                        ti = _safe_int(t, None)
                        if ti is not None and ti >= 0:
                            army_map[ti] = int(m.group(5))
                            army_source = "events"

    raw_army = sorted([t, v] for t, v in army_map.items())

    # Recruits curve priority: explicit recorded -> monotonic cumulative unique serials -> cumulative positive army increases.
    recruits_source = None
    if explicit_recruits_map:
        raw_recruits = sorted([t, v] for t, v in explicit_recruits_map.items())
        recruits_source = "recorded"
    elif first_seen_serial_tick:
        tick_counts = {}
        for seen_t in first_seen_serial_tick.values():
            tick_counts[seen_t] = tick_counts.get(seen_t, 0) + 1
        raw_recruits = []
        cum = 0
        for seen_t in sorted(tick_counts):
            cum += tick_counts[seen_t]
            raw_recruits.append([seen_t, cum])
        if raw_recruits[0][0] > first_tick:
            raw_recruits.insert(0, [first_tick, 0])
        if raw_recruits[-1][0] < last_tick:
            raw_recruits.append([last_tick, raw_recruits[-1][1]])
        recruits_source = "observed_units"
    elif raw_army:
        raw_recruits = []
        cum = 0
        prev_val = 0
        for t, val in raw_army:
            if val > prev_val:
                cum += val - prev_val
            prev_val = val
            raw_recruits.append([t, cum])
        recruits_source = "army_increases"
    else:
        raw_recruits = []

    # 3. Masonry curve: standing masonry tiles owned by target_seat over time.
    masonry_events = []
    seen_masonry_keys = set()
    for rec in ordered_records:
        changes = rec.get("masonryChanges")
        if isinstance(changes, list):
            for row in changes:
                if not isinstance(row, list) or len(row) < 5:
                    continue
                t = clock(rec, row[0])
                if not (_is_finite_number(t) and _is_finite_number(row[1]) and _is_finite_number(row[2])
                        and _is_finite_number(row[3]) and _is_finite_number(row[4])):
                    continue
                ti = _safe_int(t, None)
                if ti is None or ti < 0:
                    continue
                item = (ti, _safe_int(row[1]), _safe_int(row[2]), _safe_int(row[3]), _safe_int(row[4]))
                if item not in seen_masonry_keys:
                    seen_masonry_keys.add(item)
                    masonry_events.append(item)

    raw_masonry = []
    masonry_source = None
    if masonry_events:
        masonry_source = "masonryChanges"
        masonry_events.sort(key=lambda r: r[0])
        tiles = {}
        target_count = 0
        idx = 0
        total_ev = len(masonry_events)
        while idx < total_ev:
            cur_tick = masonry_events[idx][0]
            while idx < total_ev and masonry_events[idx][0] == cur_tick:
                _, owner, kind, x, y = masonry_events[idx]
                coord = (x, y)
                prev_owner = tiles.get(coord)
                if kind == 0:
                    if prev_owner is not None and (owner == 0 or prev_owner == owner):
                        tiles.pop(coord, None)
                        if prev_owner == target_seat:
                            target_count -= 1
                else:
                    if prev_owner == target_seat:
                        target_count -= 1
                    tiles[coord] = owner
                    if owner == target_seat:
                        target_count += 1
                idx += 1
            if not raw_masonry or raw_masonry[-1][1] != target_count:
                raw_masonry.append([cur_tick, target_count])
        if raw_masonry:
            if raw_masonry[0][0] > first_tick:
                raw_masonry.insert(0, [first_tick, 0])
            if raw_masonry[-1][0] < last_tick:
                raw_masonry.append([last_tick, raw_masonry[-1][1]])
    else:
        # Fallback 1: constructionChanges with kind < 0 (walls/stairs/moat).
        con_masonry = []
        seen_con = set()
        for rec in ordered_records:
            con = rec.get("constructionChanges")
            if isinstance(con, list):
                for row in con:
                    if not isinstance(row, list) or len(row) < 6:
                        continue
                    what = row[2]
                    if what not in ("built", "lost"):
                        continue
                    t = clock(rec, row[0])
                    if not (_is_finite_number(t) and _is_finite_number(row[1]) and _is_finite_number(row[3])
                            and _is_finite_number(row[4]) and _is_finite_number(row[5])):
                        continue
                    kind = _safe_int(row[3])
                    owner = _safe_int(row[1])
                    if kind >= 0 or owner != target_seat:
                        continue
                    ti = _safe_int(t, None)
                    if ti is None or ti < 0:
                        continue
                    key = (ti, owner, what, kind, _safe_int(row[4]), _safe_int(row[5]))
                    if key not in seen_con:
                        seen_con.add(key)
                        con_masonry.append(key)
        if con_masonry:
            masonry_source = "constructionChanges"
            con_masonry.sort(key=lambda r: r[0])
            standing_sites = set()
            idx = 0
            while idx < len(con_masonry):
                cur_tick = con_masonry[idx][0]
                while idx < len(con_masonry) and con_masonry[idx][0] == cur_tick:
                    _, _, what, kind, x, y = con_masonry[idx]
                    site = (kind, x, y)
                    if what == "built":
                        standing_sites.add(site)
                    else:
                        standing_sites.discard(site)
                    idx += 1
                cnt = len(standing_sites)
                if not raw_masonry or raw_masonry[-1][1] != cnt:
                    raw_masonry.append([cur_tick, cnt])
            if raw_masonry:
                if raw_masonry[0][0] > first_tick:
                    raw_masonry.insert(0, [first_tick, 0])
                if raw_masonry[-1][0] < last_tick:
                    raw_masonry.append([last_tick, raw_masonry[-1][1]])
        elif seat_is_recorded:
            # Fallback 2: reviews widenedWallTiles + dugMoatTiles.
            review_masonry = {}
            reviews_list = seat_rec.get("reviews") if isinstance(seat_rec.get("reviews"), list) else []
            for review in reviews_list:
                if not isinstance(review, dict):
                    continue
                r_seat = review.get("seat")
                if r_seat is not None and r_seat != target_seat:
                    continue
                if not (_is_finite_number(review.get("widenedWallTiles")) or _is_finite_number(review.get("dugMoatTiles"))):
                    continue
                t = clock(seat_rec, review.get("tick"))
                if not _is_finite_number(t):
                    continue
                ti = _safe_int(t, None)
                if ti is not None and ti >= 0:
                    review_masonry[ti] = _safe_int(review.get("widenedWallTiles"), 0) + _safe_int(review.get("dugMoatTiles"), 0)
            if review_masonry:
                raw_masonry = sorted([t, v] for t, v in review_masonry.items())
                masonry_source = "reviews"

    raw_gold = sorted([t, v] for t, v in gold_map.items())
    raw_food = sorted([t, v] for t, v in food_map.items())
    raw_pop = sorted([t, v] for t, v in pop_map.items())

    raw_series = {
        "gold": raw_gold,
        "food": raw_food,
        "population": raw_pop,
        "army": raw_army,
        "recruits": raw_recruits,
        "masonry": raw_masonry,
    }
    series_sources = {
        "gold": eco_source,
        "food": eco_source,
        "population": eco_source,
        "army": army_source,
        "recruits": recruits_source,
        "masonry": masonry_source,
    }

    series_out = {}
    series_meta = {}
    for key in COMPARE_METRICS:
        raw_pts = raw_series[key]
        peak_val, peak_tick, final_val = _series_stats(raw_pts)
        series_out[key] = _downsample_series(raw_pts)
        series_meta[key] = {
            "available": bool(raw_pts),
            "source": series_sources[key],
            "pointCount": len(raw_pts),
            "peak": peak_val,
            "peakTick": peak_tick,
            "final": final_val,
        }

    # Headline summary metrics (prefer authoritative match summary fields, fall back cleanly to curves).
    seat_score = score_map.get(target_seat, {})
    lords_list = []
    for p_seat in available_seat_ids:
        info = score_map.get(p_seat, {})
        p_out = seat_outcomes.get(p_seat) or info.get("outcome")
        lords_list.append({
            "seat": p_seat,
            "name": people.get(p_seat, f"Seat {p_seat}"),
            "recorded": p_seat in recorded_seats,
            "winner": bool(info.get("winner")) or p_out == "Frontier lord victorious",
            "eliminated": bool(info.get("eliminationTick")) or p_out == "Frontier lord eliminated",
            "outcome": p_out,
        })

    if is_combined:
        overall_outcome = _merged_outcome(lords_list, [r.get("outcome") if isinstance(r.get("outcome"), str) else None for r in ordered_records])
        subject_outcome = seat_outcomes.get(target_seat) or seat_score.get("outcome") or overall_outcome
    else:
        raw_out = seat_rec.get("outcome")
        winners = [p["name"] for p in lords_list if p["winner"]]
        if winners and is_native:
            overall_outcome = "Won by " + ", ".join(winners)
        else:
            overall_outcome = (raw_out.strip() if isinstance(raw_out, str) and raw_out.strip() else None) or (
                "Won by " + ", ".join(winners) if winners else "Outcome unrecorded"
            )
        subject_outcome = seat_outcomes.get(target_seat) or seat_score.get("outcome") or overall_outcome

    elim_tick = seat_score.get("eliminationTick") or 0
    survival_tick = elim_tick if elim_tick > 0 else _display_ticks(first_tick, last_tick)
    duration_seconds = _duration_seconds(first_tick, survival_tick if elim_tick > 0 else last_tick)

    # Peak Army: honor higher of series peak and authoritative peakArmy when matching recordingSeat.
    peak_army = series_meta["army"]["peak"]
    if target_seat == _source_seat(seat_rec) and _is_finite_number(seat_rec.get("peakArmy")):
        rec_peak = _safe_int(seat_rec["peakArmy"])
        if peak_army is None or rec_peak > peak_army:
            peak_army = rec_peak

    # Authoritative Recruits.
    recruits_total = seat_score.get("recruits")
    if recruits_total is None and seat_is_recorded:
        if target_seat == 1 and _is_finite_number(seat_rec.get("captainRecruited")):
            recruits_total = _safe_int(seat_rec["captainRecruited"])
        elif target_seat == 2 and _is_finite_number(seat_rec.get("wardenRecruited")):
            recruits_total = _safe_int(seat_rec["wardenRecruited"])
    if recruits_total is None:
        recruits_total = series_meta["recruits"]["final"]

    # Authoritative Buildings Lost.
    buildings_lost = seat_score.get("buildingsLost")
    if buildings_lost is None and seat_is_recorded:
        if target_seat == 1 and _is_finite_number(seat_rec.get("captainBuildingsLost")):
            buildings_lost = _safe_int(seat_rec["captainBuildingsLost"])
        elif target_seat == 2 and _is_finite_number(seat_rec.get("wardenBuildingsLost")):
            buildings_lost = _safe_int(seat_rec["wardenBuildingsLost"])
    if buildings_lost is None:
        lost_sites = set()
        has_con = False
        for rec in ordered_records:
            con = rec.get("constructionChanges")
            if isinstance(con, list) and con:
                has_con = True
                for row in con:
                    if (isinstance(row, list) and len(row) >= 6 and row[2] == "lost"
                            and _is_finite_number(row[0]) and _is_finite_number(row[1])
                            and _is_finite_number(row[3]) and _is_finite_number(row[4]) and _is_finite_number(row[5])):
                        if _safe_int(row[1]) == target_seat and _safe_int(row[3]) > 0:
                            lost_sites.add((_safe_int(clock(rec, row[0]), 0), _safe_int(row[3]), _safe_int(row[4]), _safe_int(row[5])))
        if has_con:
            buildings_lost = len(lost_sites)

    def _production_total(counter_key, top_key=None):
        if counter_key in counters_latest:
            return counters_latest[counter_key][1]
        if top_key and target_seat == _source_seat(seat_rec) and _is_finite_number(seat_rec.get(top_key)):
            return _safe_int(seat_rec[top_key])
        return None

    stone_produced = _production_total("stoneProduced", "stoneProduced")
    iron_produced = _production_total("ironProduced", "ironProduced")
    food_produced = _production_total("foodProduced", "foodProduced")
    wood_produced = _production_total("woodProduced", "woodProduced")

    first_sel = target.selectors[0]
    primary_filename = Path(first_sel.relative_path).name
    commit_str, build_str = _extract_commit_metadata(ordered_records, primary_filename)
    seed_val = next((_safe_int(r.get("seed")) for r in ordered_records if _is_finite_number(r.get("seed"))), None)
    peace_val = next((_safe_int(r.get("peaceMinutes")) for r in ordered_records if _is_finite_number(r.get("peaceMinutes"))), None)
    gold_start = next((_safe_int(r.get("goldPerSeat")) for r in ordered_records if _is_finite_number(r.get("goldPerSeat"))), None)
    raw_map = _raw_map_name(first_rec)
    map_display = raw_map.strip() if raw_map else "Unknown map"
    title = target.title or (Path(first_sel.relative_path).stem if first_sel.root_key == "battles" else map_display)
    latest_mtime = max((meta[1] for meta in file_meta.values()), default=0.0)

    return {
        "id": replay_id,
        "watchUrl": "replays/" + replay_id,
        "source": first_sel.root_key,
        "sourceLabel": "Live match" if first_sel.root_key == "live" else "Skirmish battle",
        "title": title,
        "filename": primary_filename,
        "map": map_display,
        "seed": seed_val,
        "commit": commit_str,
        "build": build_str,
        "matchId": _raw_match_id(first_rec),
        "peaceMinutes": peace_val,
        "goldPerSeat": gold_start,
        "recordedAt": _iso_utc(latest_mtime) if latest_mtime else "",
        "isCombined": is_combined,
        "isLegacy": not is_native,
        "seat": target_seat,
        "lord": people.get(target_seat, f"Seat {target_seat}"),
        "opponents": [p["name"] for p in lords_list if p["seat"] != target_seat],
        "availableSeats": [
            {"seat": p["seat"], "name": p["name"], "recorded": p["recorded"]}
            for p in lords_list
        ],
        "summary": {
            "outcome": subject_outcome,
            "outcomeTone": _outcome_tone(subject_outcome),
            "overallOutcome": overall_outcome,
            "eliminated": bool(elim_tick > 0 or seat_score.get("outcome") == "Frontier lord eliminated" or "defeated" in subject_outcome.lower() or "eliminated" in subject_outcome.lower()),
            "survivalTick": survival_tick,
            "durationSeconds": duration_seconds,
            "firstTick": first_tick,
            "lastTick": last_tick,
            "peakArmy": peak_army,
            "finalArmy": series_meta["army"]["final"],
            "recruits": recruits_total,
            "buildingsLost": buildings_lost,
            "stoneProduced": stone_produced,
            "ironProduced": iron_produced,
            "foodProduced": food_produced,
            "woodProduced": wood_produced,
            "peakGold": series_meta["gold"]["peak"],
            "finalGold": series_meta["gold"]["final"],
            "peakFood": series_meta["food"]["peak"],
            "finalFood": series_meta["food"]["final"],
            "peakPopulation": series_meta["population"]["peak"],
            "finalPopulation": series_meta["population"]["final"],
            "peakMasonry": series_meta["masonry"]["peak"],
            "finalMasonry": series_meta["masonry"]["final"],
        },
        "series": series_out,
        "seriesMeta": series_meta,
    }


def _compute_metric_delta(val_a, val_b):
    if val_a is None or val_b is None:
        return {"a": val_a, "b": val_b, "delta": None, "pct": None}
    delta = val_b - val_a
    pct = round((delta / float(val_a)) * 100.0, 1) if val_a != 0 else None
    return {"a": val_a, "b": val_b, "delta": delta, "pct": pct}


class ReplayLibrary:
    """Thread-safe confined replay discovery, grouping, and Replay Theater renderer."""

    def __init__(self, *, live_dir=None, battles_dir=None, template_path=None):
        self.live_dir = Path(live_dir) if live_dir is not None else default_live_replays_dir()
        self.battles_dir = Path(battles_dir) if battles_dir is not None else default_battles_dir()
        self.template_path = Path(template_path) if template_path is not None else default_template_path()
        self._lock = threading.Lock()
        self._metadata_cache = {}
        self._targets = {}

    def _root_for(self, root_key):
        if root_key == "live":
            return self.live_dir
        if root_key == "battles":
            return self.battles_dir
        raise ReplayPathError("Unknown replay root: " + str(root_key))

    def _scan_root_files(self, root_key, root_dir, *, allow_subdirs):
        discovered = []
        skipped = 0
        issues = []
        if not root_dir.exists():
            return discovered, skipped, issues
        try:
            trusted_root = validate_trusted_root(root_dir)
        except ReplayPathError:
            issues.append(f"Skipped {root_key} replay folder because it is linked or unreadable.")
            return discovered, skipped, issues

        candidates = []

        def walk_dir(directory, rel_prefix, depth):
            try:
                entries = sorted(os.scandir(directory), key=lambda e: e.name.casefold())
            except OSError:
                return
            for entry in entries:
                if len(candidates) >= MAX_FILES_PER_ROOT:
                    return
                name = entry.name
                if name.startswith(".") or name == "__pycache__":
                    continue
                rel = f"{rel_prefix}/{name}" if rel_prefix else name
                path = Path(entry.path)
                if is_reparse_point(path):
                    continue
                if entry.is_dir(follow_symlinks=False):
                    if allow_subdirs and depth + 1 < MAX_SCAN_DEPTH:
                        walk_dir(path, rel, depth + 1)
                    continue
                if not entry.is_file(follow_symlinks=False):
                    continue
                if _is_ignored_filename(name):
                    continue
                candidates.append(rel)

        walk_dir(trusted_root, "", 0)
        max_depth = MAX_SCAN_DEPTH if allow_subdirs else 1

        for rel in candidates:
            try:
                resolved = resolve_confined_replay_path(trusted_root, rel, max_depth=max_depth)
                st = resolved.stat()
            except (ReplayError, OSError):
                skipped += 1
                continue
            if st.st_size == 0 or st.st_size > MAX_REPLAY_FILE_BYTES:
                skipped += 1
                continue
            cache_key = (_norm_path_key(resolved), st.st_mtime_ns, st.st_size)
            cached = self._metadata_cache.get(cache_key)
            if cached is not None:
                discovered.append(cached)
                continue
            try:
                raw_bytes, read_size, handle_mtime, handle_mtime_ns = _read_confined_bytes_and_stat(
                    trusted_root,
                    rel,
                    max_bytes=MAX_REPLAY_FILE_BYTES,
                    max_depth=max_depth,
                )
                if read_size == 0:
                    skipped += 1
                    continue
                try:
                    text = raw_bytes.decode("utf-8-sig")
                except UnicodeDecodeError as exc:
                    raise ReplayFormatError("Replay file is not valid UTF-8.") from exc
                payload = extract_replay_payload(text, is_json_file=resolved.suffix.lower() == ".json")
                records, is_container = extract_records(payload)
                summaries = tuple(_summarize_record(rec, resolved.name) for rec in records)
                summary = _FileSummary(
                    root_key=root_key,
                    relative_path=rel,
                    filename=resolved.name,
                    stem=resolved.stem,
                    file_size=read_size,
                    mtime=handle_mtime,
                    mtime_ns=handle_mtime_ns,
                    is_container=is_container,
                    records=summaries,
                )
                handle_cache_key = (_norm_path_key(resolved), handle_mtime_ns, read_size)
                self._metadata_cache[handle_cache_key] = summary
                discovered.append(summary)
            except (ReplayError, OSError, UnicodeError, ValueError, TypeError, OverflowError, ArithmeticError, RecursionError):
                skipped += 1
                continue
        return discovered, skipped, issues

    def _build_match_entry(self, *, root_key, group_key_material, title, seat_selections, has_whole_match_file, targets):
        ordered = sorted(seat_selections, key=lambda item: item.summary.seat)
        is_combined = len(ordered) > 1
        is_native = all(item.summary.is_native for item in ordered)
        is_legacy = not is_native
        first_summary = ordered[0].summary
        map_display = first_summary.map_display
        match_id = first_summary.match_id if all(item.summary.match_id == first_summary.match_id for item in ordered) else None

        # Merge scores across all recorded seats (matching replay.html's prepareReplay seat-authoritative logic).
        people = {}
        score_map = {}
        seat_outcomes = {}
        recorded_set = {item.summary.seat for item in ordered}
        for item in ordered:
            rec = item.summary
            if rec.is_native and rec.outcome:
                seat_outcomes[rec.seat] = rec.outcome
                people.setdefault(rec.seat, rec.lord_name)
            for p_seat, p_name, p_winner, p_elim, p_out in rec.scores:
                existing = score_map.get(p_seat)
                if existing is None or p_seat == rec.seat:
                    score_map[p_seat] = {
                        "seat": p_seat,
                        "name": p_name,
                        "winner": p_winner,
                        "eliminated": p_elim,
                        "outcome": p_out,
                    }
                if p_name and (p_seat not in people or p_seat == rec.seat or re.fullmatch(r"Seat \d+", people[p_seat])):
                    people[p_seat] = p_name
            if rec.seat not in people or re.fullmatch(r"Seat \d+", people[rec.seat]):
                people[rec.seat] = rec.lord_name

        lords = []
        for p_seat in sorted(people):
            info = score_map.get(p_seat, {})
            p_outcome = seat_outcomes.get(p_seat) or info.get("outcome")
            lords.append({
                "seat": p_seat,
                "name": people[p_seat],
                "recorded": p_seat in recorded_set,
                "winner": bool(info.get("winner")) or p_outcome == "Frontier lord victorious",
                "eliminated": bool(info.get("eliminated")) or p_outcome == "Frontier lord eliminated",
                "outcome": p_outcome,
            })

        first_tick = min(item.summary.first_tick for item in ordered)
        last_tick = max(item.summary.last_tick for item in ordered)
        ticks = _display_ticks(first_tick, last_tick)
        duration_seconds = _duration_seconds(first_tick, last_tick)

        if is_combined:
            outcome = _merged_outcome(lords, [item.summary.outcome for item in ordered])
        else:
            winners = [p["name"] for p in lords if p["winner"]]
            if winners and first_summary.is_native:
                outcome = "Won by " + ", ".join(winners)
            else:
                outcome = first_summary.outcome or ("Won by " + ", ".join(winners) if winners else "Outcome unrecorded")

        # Unique source file sizes represented in this match (avoid double-counting container file).
        unique_files = {}
        for item in ordered:
            unique_files[(item.root_key, item.relative_path)] = item.file_size
        total_file_size = sum(unique_files.values())
        latest_mtime = max(item.mtime for item in ordered)
        peace_minutes = next((item.summary.peace_minutes for item in ordered if item.summary.peace_minutes is not None), None)

        seat_entries = []
        selectors = []
        for item in ordered:
            sel = _RecordSelector(
                root_key=item.root_key,
                relative_path=item.relative_path,
                seat=item.summary.seat,
                match_id=item.summary.match_id,
                raw_map=item.summary.raw_map,
                is_native=item.summary.is_native,
            )
            selectors.append(sel)
            # Identity-bound seat ID (never bound to a positional array index).
            seat_identity = (
                f"{item.relative_path}|seat={sel.seat}|match={sel.match_id or ''}"
                f"|map={sel.raw_map or ''}|native={int(sel.is_native)}"
            )
            seat_id = _deterministic_id("rec", item.root_key, seat_identity)
            targets[seat_id] = _RenderTarget(
                replay_id=seat_id,
                is_combined=False,
                is_native=item.summary.is_native,
                selectors=(sel,),
                title=title if not is_combined else f"{title} · {people.get(item.summary.seat, item.summary.lord_name)}",
            )
            s_ticks = _display_ticks(item.summary.first_tick, item.summary.last_tick)
            seat_entries.append({
                "id": seat_id,
                "watchUrl": "replays/" + seat_id,
                "seat": item.summary.seat,
                "lord": people.get(item.summary.seat, item.summary.lord_name),
                "filename": item.filename,
                "relativePath": item.relative_path,
                "outcome": item.summary.outcome or "Outcome unrecorded",
                "outcomeTone": _outcome_tone(item.summary.outcome),
                "ticks": s_ticks,
                "durationSeconds": _duration_seconds(item.summary.first_tick, item.summary.last_tick),
                "fileSize": item.file_size,
                "hasWorld": item.summary.has_world,
                "fromWholeMatch": item.is_container,
            })

        if is_combined:
            match_token = _deterministic_id("match", root_key, group_key_material)
            targets[match_token] = _RenderTarget(
                replay_id=match_token,
                is_combined=True,
                is_native=is_native,
                selectors=tuple(selectors),
                title=title,
            )
            primary_id = match_token
        else:
            primary_id = seat_entries[0]["id"]

        recorded_seats = [item.summary.seat for item in ordered]
        seat_coverage = _format_seat_coverage(
            recorded_seats,
            len(lords),
            is_legacy=is_legacy,
            source_key=root_key,
        )

        return {
            "id": primary_id,
            "watchUrl": "replays/" + primary_id,
            "source": root_key,
            "sourceLabel": "Live match" if root_key == "live" else "Skirmish battle",
            "title": title,
            "map": map_display,
            "matchId": match_id,
            "schemaVersion": first_summary.schema_version,
            "isLegacy": is_legacy,
            "isCombined": is_combined,
            "hasWholeMatchFile": has_whole_match_file,
            "recordedAt": _iso_utc(latest_mtime),
            "timestampEpoch": latest_mtime,
            "outcome": outcome,
            "outcomeTone": _outcome_tone(outcome),
            "ticks": ticks,
            "durationSeconds": duration_seconds,
            "fileSize": total_file_size,
            "peaceMinutes": peace_minutes,
            "seatCoverage": seat_coverage,
            "recordedSeatCount": len(ordered),
            "totalSeatCount": len(lords),
            "recordingLabel": None if (is_combined or root_key == "battles") else f"Seat {ordered[0].summary.seat} · {seat_entries[0]['lord']}",
            "filename": ordered[0].filename if not is_combined else None,
            "lords": lords,
            "seats": seat_entries,
        }

    def scan(self):
        """Scan allowed replay roots, group multi-seat matches, and return API payload."""
        with self._lock:
            live_files, live_skipped, live_issues = self._scan_root_files("live", self.live_dir, allow_subdirs=True)
            battles_files, battles_skipped, battles_issues = self._scan_root_files("battles", self.battles_dir, allow_subdirs=False)

            # Evict stale metadata cache entries no longer on disk.
            active_keys = set()
            for f in live_files + battles_files:
                try:
                    resolved = resolve_confined_replay_path(self._root_for(f.root_key), f.relative_path)
                    active_keys.add((_norm_path_key(resolved), f.mtime_ns, f.file_size))
                except ReplayError:
                    pass
            if len(self._metadata_cache) > len(active_keys) + 64:
                self._metadata_cache = {k: v for k, v in self._metadata_cache.items() if k in active_keys}

            targets = {}
            matches = []

            # Group records sharing an exact raw matchId, exact raw map, and schema mode
            # (strictly aligned with replay.html's prepareReplay equality checks).
            grouped = {}
            grouped_whole_flags = {}
            standalone_files = []

            for fsum in live_files + battles_files:
                if fsum.records and all(rec.match_id is not None for rec in fsum.records):
                    for rec in fsum.records:
                        gkey = (fsum.root_key, rec.match_id, rec.raw_map, rec.is_native)
                        bucket = grouped.setdefault(gkey, {})
                        if fsum.is_container:
                            grouped_whole_flags[gkey] = True
                        candidate = _SeatSelection(
                            root_key=fsum.root_key,
                            relative_path=fsum.relative_path,
                            filename=fsum.filename,
                            file_size=fsum.file_size,
                            mtime=fsum.mtime,
                            mtime_ns=fsum.mtime_ns,
                            is_container=fsum.is_container,
                            summary=rec,
                        )
                        existing = bucket.get(rec.seat)
                        if existing is None:
                            bucket[rec.seat] = candidate
                        else:
                            cand_rank = (rec.last_tick, fsum.mtime_ns, 0 if fsum.is_container else 1)
                            prev_rank = (existing.summary.last_tick, existing.mtime_ns, 0 if existing.is_container else 1)
                            if cand_rank > prev_rank:
                                bucket[rec.seat] = candidate
                else:
                    standalone_files.append(fsum)

            for gkey, seat_map in grouped.items():
                root_key, raw_match_id, raw_map, is_native = gkey
                selections = list(seat_map.values())
                title = selections[0].summary.map_display
                matches.append(self._build_match_entry(
                    root_key=root_key,
                    group_key_material=f"{raw_match_id}|{raw_map or ''}|{int(is_native)}",
                    title=title,
                    seat_selections=selections,
                    has_whole_match_file=bool(grouped_whole_flags.get(gkey)),
                    targets=targets,
                ))

            for fsum in standalone_files:
                # For standalone containers without matchId, keep only seats that agree on exact map & schema.
                first_raw_map = fsum.records[0].raw_map if fsum.records else None
                first_native = fsum.records[0].is_native if fsum.records else False
                seat_map = {}
                for rec in fsum.records:
                    if rec.raw_map != first_raw_map or rec.is_native != first_native:
                        continue
                    candidate = _SeatSelection(
                        root_key=fsum.root_key,
                        relative_path=fsum.relative_path,
                        filename=fsum.filename,
                        file_size=fsum.file_size,
                        mtime=fsum.mtime,
                        mtime_ns=fsum.mtime_ns,
                        is_container=fsum.is_container,
                        summary=rec,
                    )
                    prev = seat_map.get(rec.seat)
                    if prev is None or rec.last_tick > prev.summary.last_tick:
                        seat_map[rec.seat] = candidate
                selections = list(seat_map.values())
                if not selections:
                    continue
                first_map = selections[0].summary.map_display
                title = fsum.stem if fsum.root_key == "battles" else first_map
                matches.append(self._build_match_entry(
                    root_key=fsum.root_key,
                    group_key_material=fsum.relative_path,
                    title=title,
                    seat_selections=selections,
                    has_whole_match_file=fsum.is_container,
                    targets=targets,
                ))

            # Sort live matches first (newest recorded first), then skirmish battles (newest / alphabetical).
            matches.sort(key=lambda m: (
                0 if m["source"] == "live" else 1,
                -m["timestampEpoch"],
                m["title"].casefold(),
                m["id"],
            ))

            self._targets = targets
            try:
                template_ok = resolve_confined_replay_path(
                    self.template_path.parent,
                    self.template_path.name,
                    max_depth=1,
                    require_replay_ext=True,
                ).is_file()
            except ReplayError:
                template_ok = False
            issues = live_issues + battles_issues
            if not template_ok:
                issues.append("Replay Theater template (Mods/PlayerSkirmish/replay.html) is missing.")

            live_folder_ok = False
            try:
                validate_trusted_root(self.live_dir)
                live_folder_ok = True
            except ReplayError:
                pass
            battles_folder_ok = False
            try:
                validate_trusted_root(self.battles_dir)
                battles_folder_ok = True
            except ReplayError:
                pass

            live_count = sum(1 for m in matches if m["source"] == "live")
            battles_count = sum(1 for m in matches if m["source"] == "battles")
            return {
                "replays": matches,
                "counts": {
                    "all": len(matches),
                    "live": live_count,
                    "battles": battles_count,
                },
                "liveFolder": str(self.live_dir),
                "liveFolderExists": live_folder_ok,
                "battlesFolder": str(self.battles_dir),
                "battlesFolderExists": battles_folder_ok,
                "templateAvailable": template_ok,
                "skippedCount": live_skipped + battles_skipped,
                "issues": issues,
            }

    def _load_template(self):
        raw_bytes, _, _, _ = _read_confined_bytes_and_stat(
            self.template_path.parent,
            self.template_path.name,
            max_bytes=MAX_TEMPLATE_BYTES,
            max_depth=1,
            require_replay_ext=True,
        )
        try:
            template = raw_bytes.decode("utf-8-sig")
        except UnicodeDecodeError as exc:
            raise ReplayFormatError("Replay Theater template is not valid UTF-8.") from exc
        if template.count("__MATCH_DATA__") != 1:
            raise ReplayFormatError("Replay Theater template has an invalid match data slot.")
        return template

    def _load_target_records(self, replay_id):
        """Safely resolve, read, and validate all records for a discovered replay ID."""
        if not isinstance(replay_id, str) or not REPLAY_ID_RE.fullmatch(replay_id):
            raise ReplayNotFoundError("Unknown replay.")
        with self._lock:
            target = self._targets.get(replay_id)
        if target is None:
            self.scan()
            with self._lock:
                target = self._targets.get(replay_id)
        if target is None:
            raise ReplayNotFoundError("Replay not found.")

        loaded_files = {}
        file_meta = {}
        cumulative_bytes = 0
        selected_records = []

        for selector in target.selectors:
            cache_key = (selector.root_key, selector.relative_path)
            if cache_key not in loaded_files:
                root_dir = self._root_for(selector.root_key)
                max_depth = MAX_SCAN_DEPTH if selector.root_key == "live" else 1
                raw_bytes, read_size, handle_mtime, _ = _read_confined_bytes_and_stat(
                    root_dir,
                    selector.relative_path,
                    max_bytes=MAX_REPLAY_FILE_BYTES,
                    max_depth=max_depth,
                )
                cumulative_bytes += read_size
                if cumulative_bytes > MAX_COMBINED_RENDER_BYTES:
                    raise ReplayTooLargeError("Combined replay exceeds the maximum allowed size.")
                try:
                    text = raw_bytes.decode("utf-8-sig")
                except UnicodeDecodeError as exc:
                    raise ReplayFormatError("Replay file is not valid UTF-8.") from exc
                payload = extract_replay_payload(
                    text,
                    is_json_file=Path(selector.relative_path).suffix.lower() == ".json",
                )
                records, _ = extract_records(payload)
                loaded_files[cache_key] = records
                file_meta[cache_key] = (read_size, handle_mtime)
            records = loaded_files[cache_key]
            # Resolve by verified recording identity on the opened snapshot (never by stale array index).
            try:
                matching = [rec for rec in records if _record_matches_selector(rec, selector)]
                if not matching:
                    raise ReplayNotFoundError("Requested seat recording is no longer present in this replay.")
                if len(matching) == 1:
                    chosen = matching[0]
                else:
                    chosen = max(
                        matching,
                        key=lambda rec: _record_ticks(rec, selector.is_native)[1],
                    )
            except ReplayError:
                raise
            except (ValueError, TypeError, OverflowError, KeyError, IndexError, ArithmeticError, RecursionError) as exc:
                raise ReplayFormatError("Malformed replay metadata.") from exc
            selected_records.append(chosen)

        if not selected_records:
            raise ReplayNotFoundError("Replay contains no records.")

        if target.is_combined and len(selected_records) > 1:
            first = selected_records[0]
            first_map = _raw_map_name(first)
            first_native = _is_native_record(first)
            first_match_id = _raw_match_id(first)
            seen_seats = set()
            for rec in selected_records:
                if _raw_map_name(rec) != first_map:
                    raise ReplayFormatError("Combined seat recordings reference different maps.")
                if _is_native_record(rec) != first_native:
                    raise ReplayFormatError("Combined seat recordings mix legacy and native schemas.")
                if first_native and (not first_match_id or _raw_match_id(rec) != first_match_id):
                    raise ReplayFormatError("Combined seat recordings have mismatched match IDs.")
                seat = _source_seat(rec)
                if seat in seen_seats:
                    raise ReplayFormatError("Duplicate seat in combined replay.")
                seen_seats.add(seat)

        return target, selected_records, cumulative_bytes, file_meta

    def render_replay(self, replay_id):
        """Render any discovered single, legacy, or combined replay into the latest replay.html."""
        target, selected_records, _, _ = self._load_target_records(replay_id)
        if target.is_combined and len(selected_records) > 1:
            first_native = _is_native_record(selected_records[0])
            output_payload = (
                {"schemaVersion": 3, "recordings": selected_records}
                if first_native
                else {"recordings": selected_records}
            )
        else:
            output_payload = selected_records[0]

        serialized = _safe_json_for_script(output_payload)
        try:
            serialized_bytes = serialized.encode("utf-8")
        except UnicodeEncodeError as exc:
            raise ReplayFormatError("Replay payload contains invalid Unicode.") from exc
        if len(serialized_bytes) > MAX_COMBINED_RENDER_BYTES:
            raise ReplayTooLargeError("Rendered replay exceeds the maximum allowed size.")
        template = self._load_template()
        head, tail = template.split("__MATCH_DATA__", 1)
        if 'rel="icon"' not in head and "</title>" in head:
            head = head.replace("</title>", '</title><link rel="icon" href="data:,">', 1)
        try:
            return (head + serialized + tail).encode("utf-8")
        except UnicodeEncodeError as exc:
            raise ReplayFormatError("Replay output could not be encoded as UTF-8.") from exc

    def compare_replays(self, id_a, id_b, *, seat_a=None, seat_b=None):
        """Extract normalized side-by-side curves, headline metrics, and B-vs-A deltas for two replays."""
        if not isinstance(id_a, str) or not isinstance(id_b, str) or not id_a or not id_b:
            raise ValueError("Select two replays to compare.")
        if id_a == id_b:
            raise ValueError("Choose two different replays to compare.")

        target_a, records_a, bytes_a, meta_a = self._load_target_records(id_a)
        target_b, records_b, bytes_b, meta_b = self._load_target_records(id_b)
        if bytes_a + bytes_b > MAX_COMPARE_TOTAL_BYTES:
            raise ReplayTooLargeError("Combined comparison replays exceed the maximum allowed size.")

        try:
            side_a = _extract_comparison_side(id_a, target_a, records_a, meta_a, requested_seat=seat_a)
            side_b = _extract_comparison_side(id_b, target_b, records_b, meta_b, requested_seat=seat_b)
        except ReplayError:
            raise
        except ValueError:
            raise
        except (AttributeError, TypeError, OverflowError, KeyError, IndexError, ArithmeticError, RecursionError) as exc:
            raise ReplayFormatError("Malformed replay comparison data.") from exc

        sum_a = side_a["summary"]
        sum_b = side_b["summary"]
        delta_fields = (
            "survivalTick",
            "durationSeconds",
            "peakArmy",
            "finalArmy",
            "recruits",
            "buildingsLost",
            "stoneProduced",
            "ironProduced",
            "foodProduced",
            "woodProduced",
            "peakGold",
            "finalGold",
            "peakFood",
            "finalFood",
            "peakPopulation",
            "finalPopulation",
            "peakMasonry",
            "finalMasonry",
        )
        deltas = {field: _compute_metric_delta(sum_a.get(field), sum_b.get(field)) for field in delta_fields}
        max_tick = max(sum_a["lastTick"], sum_b["lastTick"], 1)
        return {
            "a": side_a,
            "b": side_b,
            "deltas": deltas,
            "maxTick": max_tick,
            "metrics": list(COMPARE_METRICS),
        }
