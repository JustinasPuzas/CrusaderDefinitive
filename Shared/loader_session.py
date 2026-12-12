"""Shared Mod Loader launch-session helpers and Win32 process-identity parsing."""
from __future__ import annotations

import ctypes
from ctypes import wintypes
import hashlib
import json
import os
from pathlib import Path
import re
import secrets
import shlex
import tempfile
from typing import Any
from urllib.parse import urlparse
import urllib.request

SESSION_HINT_VERSION = 2

PICKER_TITLES: dict[str, str] = {
    "folder": "Choose your Crusader Definitive Edition installation",
    "import": "Import a Crusader mod",
}

_PY_LAUNCHER_VER_RE = re.compile(r"^-\d+(?:\.\d+)?(?:-(?:32|64))?$", re.IGNORECASE)
_PY_VALUE_OPTS = frozenset({"-W", "-X", "--check-hash-based-pycs"})
_ATTESTATION_PATH_RE = re.compile(r"^/attestation/[A-Za-z0-9_-]{8,128}$")


def process_creation_time(pid: int) -> int:
    """Return Win32 FILETIME creation ticks (100ns) for pid, or 0 if unavailable."""
    if os.name != "nt" or not pid or pid <= 0:
        return 0

    class _FILETIME(ctypes.Structure):
        _fields_ = [("dwLowDateTime", wintypes.DWORD), ("dwHighDateTime", wintypes.DWORD)]

    k = ctypes.WinDLL("kernel32", use_last_error=True)
    k.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
    k.OpenProcess.restype = wintypes.HANDLE
    k.GetProcessTimes.argtypes = [
        wintypes.HANDLE,
        ctypes.POINTER(_FILETIME),
        ctypes.POINTER(_FILETIME),
        ctypes.POINTER(_FILETIME),
        ctypes.POINTER(_FILETIME),
    ]
    k.GetProcessTimes.restype = wintypes.BOOL
    k.CloseHandle.argtypes = [wintypes.HANDLE]
    k.CloseHandle.restype = wintypes.BOOL

    handle = k.OpenProcess(0x1000, False, int(pid))
    if not handle:
        return 0
    try:
        created, exited, kernel, user = _FILETIME(), _FILETIME(), _FILETIME(), _FILETIME()
        if not k.GetProcessTimes(
            handle, ctypes.byref(created), ctypes.byref(exited), ctypes.byref(kernel), ctypes.byref(user)
        ):
            return 0
        return (int(created.dwHighDateTime) << 32) | int(created.dwLowDateTime)
    finally:
        k.CloseHandle(handle)


def default_sessions_dir() -> Path:
    override = (
        os.environ.get("CRUSADER_MOD_LOADER_SESSIONS_DIR", "").strip()
        or os.environ.get("CRUSADER_MOD_LOADER_SESSION_DIR", "").strip()
    )
    if override:
        return Path(override).resolve()
    base = Path(os.environ.get("LOCALAPPDATA") or tempfile.gettempdir())
    return (base / "CrusaderModLoader" / "sessions").resolve()


def session_file_for_pid(loader_pid: int, loader_creation_time: int, *, sessions_dir: Path | None = None) -> Path:
    root = (sessions_dir or default_sessions_dir()).resolve()
    return root / f"loader-{int(loader_pid)}-{int(loader_creation_time)}.json"


def build_session_hint_payload(
    *,
    loader_pid: int,
    loader_creation_time: int,
    loader_exe: str,
    loader_script: str,
    port: int,
    attestation_url: str,
    launch_mode: str,
    automation_supported: bool,
    fallback: str | None = None,
    reason: str | None = None,
) -> dict[str, Any]:
    """Build strictly read-only session discovery metadata (never contains the loader action URL)."""
    if parse_loopback_attestation_url(attestation_url) is None:
        raise ValueError("attestation_url must be a valid loopback /attestation/<token> URL")
    return {
        "version": SESSION_HINT_VERSION,
        "loader_pid": int(loader_pid),
        "loader_creation_time": int(loader_creation_time),
        "loader_exe": str(loader_exe),
        "loader_script": str(loader_script),
        "port": int(port),
        "attestation_url": str(attestation_url),
        "launch_mode": str(launch_mode),
        "automation_supported": bool(automation_supported),
        "fallback": fallback,
        "reason": reason,
    }


def write_session_receipt(
    payload: dict[str, Any],
    *,
    sessions_dir: Path | None = None,
) -> Path:
    if "app_url" in payload or "url" in payload or "prefix" in payload:
        raise ValueError("Session discovery hint must never persist the Mod Loader action URL/prefix")
    loader_pid = int(payload["loader_pid"])
    loader_created = int(payload["loader_creation_time"])
    dest = session_file_for_pid(loader_pid, loader_created, sessions_dir=sessions_dir)
    dest.parent.mkdir(parents=True, exist_ok=True)
    tmp = dest.with_name(f".{dest.name}.{secrets.token_hex(4)}.tmp")
    tmp.write_text(json.dumps(payload, indent=2), encoding="utf-8")
    os.replace(tmp, dest)
    return dest


def remove_session_receipt(
    loader_pid: int,
    loader_creation_time: int,
    *,
    sessions_dir: Path | None = None,
) -> None:
    path = session_file_for_pid(loader_pid, loader_creation_time, sessions_dir=sessions_dir)
    try:
        path.unlink(missing_ok=True)
    except OSError:
        pass


def iter_session_receipts(*, sessions_dir: Path | None = None) -> list[dict[str, Any]]:
    root = (sessions_dir or default_sessions_dir()).resolve()
    if not root.is_dir():
        return []
    receipts: list[dict[str, Any]] = []
    for path in sorted(root.glob("loader-*.json")):
        try:
            data = json.loads(path.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            continue
        if (
            isinstance(data, dict)
            and data.get("version") == SESSION_HINT_VERSION
            and isinstance(data.get("attestation_url"), str)
            and parse_loopback_attestation_url(data["attestation_url"]) is not None
        ):
            receipts.append(data)
    return receipts


def split_windows_cmdline(cmdline: str) -> list[str]:
    """Split a Windows process command line into argv tokens safely."""
    if not cmdline or not cmdline.strip():
        return []
    if os.name == "nt":
        shell32 = ctypes.WinDLL("shell32", use_last_error=True)
        k = ctypes.WinDLL("kernel32", use_last_error=True)
        shell32.CommandLineToArgvW.argtypes = [wintypes.LPCWSTR, ctypes.POINTER(ctypes.c_int)]
        shell32.CommandLineToArgvW.restype = ctypes.POINTER(wintypes.LPWSTR)
        k.LocalFree.argtypes = [ctypes.c_void_p]
        k.LocalFree.restype = ctypes.c_void_p
        argc = ctypes.c_int(0)
        argv_ptr = shell32.CommandLineToArgvW(cmdline, ctypes.byref(argc))
        if argv_ptr:
            try:
                return [argv_ptr[i] for i in range(argc.value) if argv_ptr[i] is not None]
            finally:
                k.LocalFree(argv_ptr)
    try:
        return shlex.split(cmdline, posix=False)
    except ValueError:
        return cmdline.split()


def normalize_path(path_str: str) -> str:
    """Canonicalize and case-normalize a Windows/POSIX path string."""
    if not path_str:
        return ""
    try:
        return os.path.normcase(str(Path(path_str).resolve()))
    except OSError:
        return os.path.normcase(path_str)


def url_sha256(url: str) -> str:
    """Return a SHA-256 hex commitment for a loader URL without disclosing the capability."""
    return hashlib.sha256(url.encode("utf-8")).hexdigest().lower()


def default_modloader_app_path() -> Path:
    return (Path(__file__).resolve().parent.parent / "ModLoader" / "app.py").resolve()


def _find_python_script_index(tokens: list[str]) -> int | None:
    """Locate the exact script-path token according to Python's CLI grammar (rejecting -c / -m)."""
    if len(tokens) < 2:
        return None
    exe_name = Path(tokens[0].strip('"')).name.lower()
    if exe_name not in {"python.exe", "pythonw.exe", "py.exe", "pyw.exe"}:
        return None
    idx = 1
    if exe_name in {"py.exe", "pyw.exe"} and idx < len(tokens):
        first = tokens[idx].strip('"')
        if _PY_LAUNCHER_VER_RE.match(first):
            idx += 1
    while idx < len(tokens):
        tok = tokens[idx].strip('"')
        if not tok:
            return None
        if tok == "--":
            return idx + 1 if idx + 1 < len(tokens) else None
        if tok in _PY_VALUE_OPTS:
            idx += 2
            continue
        if tok.startswith(("-W", "-X", "--check-hash-based-pycs=")):
            idx += 1
            continue
        if tok == "-c" or tok.startswith("-c") or tok == "-m" or tok.startswith("-m"):
            # Inline code (-c) or module (-m) invocation is never a direct script path launch.
            return None
        if tok.startswith("-") and tok != "-":
            # Reject bundled flags containing c or m (e.g. -Bc, -Bm)
            if not tok.startswith("--") and any(ch in tok[1:] for ch in ("c", "m")):
                return None
            idx += 1
            continue
        return idx
    return None


def is_modloader_app_cmdline(cmdline: str, *, expected_app_path: Path | None = None) -> bool:
    """Return True iff the live command line directly executes the trusted ModLoader/app.py script."""
    tokens = split_windows_cmdline(cmdline)
    script_idx = _find_python_script_index(tokens)
    if script_idx is None:
        return False
    script_tok = tokens[script_idx].strip('"')
    if not script_tok.lower().endswith(".py"):
        return False
    expected = normalize_path(str(expected_app_path or default_modloader_app_path()))
    return normalize_path(script_tok) == expected


def is_modloader_picker_cmdline(cmdline: str, *, expected_app_path: Path | None = None) -> bool:
    """Return True iff the live command line runs ModLoader/app.py --pick (folder|import)."""
    tokens = split_windows_cmdline(cmdline)
    script_idx = _find_python_script_index(tokens)
    if script_idx is None:
        return False
    script_tok = tokens[script_idx].strip('"')
    expected = normalize_path(str(expected_app_path or default_modloader_app_path()))
    if not script_tok.lower().endswith(".py") or normalize_path(script_tok) != expected:
        return False
    script_args = [t.strip('"') for t in tokens[script_idx + 1 :]]
    for idx, tok in enumerate(script_args):
        if tok == "--pick" and idx + 1 < len(script_args) and script_args[idx + 1] in ("folder", "import"):
            return True
    return False


def parse_loopback_app_url(app_url: str) -> tuple[int, str] | None:
    """Validate an isolated Mod Loader localhost URL and return (port, normalized_url)."""
    if not app_url or not isinstance(app_url, str):
        return None
    try:
        parsed = urlparse(app_url)
        port = parsed.port
    except ValueError:
        return None
    if (
        parsed.scheme != "http"
        or parsed.hostname != "127.0.0.1"
        or parsed.username is not None
        or parsed.password is not None
        or port is None
        or not (1 <= port <= 65535)
        or not parsed.path
        or parsed.path == "/"
    ):
        return None
    return int(port), app_url


def parse_loopback_attestation_url(attestation_url: str) -> tuple[int, str] | None:
    """Validate a read-only Mod Loader attestation URL (http://127.0.0.1:<port>/attestation/<token>)."""
    if not attestation_url or not isinstance(attestation_url, str):
        return None
    try:
        parsed = urlparse(attestation_url)
        port = parsed.port
    except ValueError:
        return None
    if (
        parsed.scheme != "http"
        or parsed.hostname != "127.0.0.1"
        or parsed.username is not None
        or parsed.password is not None
        or port is None
        or not (1 <= port <= 65535)
        or parsed.params
        or parsed.query
        or parsed.fragment
        or not _ATTESTATION_PATH_RE.match(parsed.path or "")
    ):
        return None
    return int(port), f"http://127.0.0.1:{int(port)}{parsed.path}"


def fetch_live_loader_session(attestation_url: str, *, timeout_s: float = 0.5) -> dict[str, Any] | None:
    """Query the live read-only ModLoader/app.py attestation endpoint over loopback (proxy-free)."""
    parsed = parse_loopback_attestation_url(attestation_url)
    if parsed is None:
        return None
    port, endpoint = parsed
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    req = urllib.request.Request(
        endpoint,
        headers={"Host": f"127.0.0.1:{port}", "Accept": "application/json"},
        method="GET",
    )
    try:
        with opener.open(req, timeout=max(0.05, timeout_s)) as resp:
            if getattr(resp, "status", 200) != 200:
                return None
            raw = resp.read(65536)
        data = json.loads(raw.decode("utf-8"))
        return data if isinstance(data, dict) else None
    except (OSError, ValueError):
        return None


def parse_isolated_browser_cmdline(cmdline: str) -> tuple[str, str] | None:
    """Extract (app_url, user_data_dir) from an isolated Mod Loader Chromium --app launch."""
    tokens = [t.strip('"') for t in split_windows_cmdline(cmdline)]
    app_url = ""
    user_data_dir = ""
    for tok in tokens[1:]:
        lower = tok.lower()
        if lower.startswith("--app="):
            app_url = tok[6:]
        elif lower.startswith("--user-data-dir="):
            user_data_dir = tok[16:]
    if not app_url or not user_data_dir:
        return None
    if parse_loopback_app_url(app_url) is None:
        return None
    return app_url, user_data_dir
