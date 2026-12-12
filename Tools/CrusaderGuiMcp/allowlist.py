"""Strict immutable HWND allowlist with kernel-verified launch identity."""
from __future__ import annotations

import hashlib
import os
from pathlib import Path
import re
from typing import Callable, Iterable

from Shared.game import GAME_NAME, NATIVE_SHA256
from Shared.loader_session import (
    default_modloader_app_path,
    is_modloader_app_cmdline,
    is_modloader_picker_cmdline,
    iter_session_receipts,
    parse_isolated_browser_cmdline,
)

from .errors import AllowlistDeniedError, ValidationError
from .models import (
    AllowlistRule,
    ProcessIdentity,
    RawWindowRecord,
    WindowInfo,
)

# Win32 window property name and magic marker proving explicit test-harness opt-in.
HARNESS_PROP_NAME = "CrusaderGuiMcp.TestHarness"
HARNESS_PROP_VALUE = 0x43474D54  # 'CGMT'

# Shell/desktop classes are hard-denied regardless of title or extra rules.
FORBIDDEN_CLASSES: frozenset[str] = frozenset({
    "progman",
    "workerw",
    "shell_traywnd",
    "shell_secondarytraywnd",
    "dv2controlhost",
    "windows.ui.core.corewindow",
    "applicationframewindow",
    "multitaskingviewframe",
    "foregroundstaging",
    "notifyiconoverflowwindow",
    "immersivelauncher",
    "shell_charmwindow",
})

DEFAULT_ALLOWLIST_RULES: tuple[AllowlistRule, ...] = (
    AllowlistRule(
        name="crusader_de",
        description="Stronghold Crusader Definitive Edition Unity window (verified native DLL SHA-256 or pinned --game-exe)",
        exact_titles=(
            "stronghold crusader definitive edition",
            "stronghold crusader: definitive edition",
        ),
        title_prefixes=(
            "stronghold crusader definitive edition",
            "stronghold crusader: definitive edition",
        ),
        class_names=("unitywndclass",),
        process_names=("stronghold crusader definitive edition.exe",),
        require_game_install=True,
    ),
    AllowlistRule(
        name="crusader_mod_loader",
        description="Crusader Mod Loader isolated Chromium --app window owned by live ModLoader/app.py process",
        exact_titles=("crusader mod loader",),
        class_names=("chrome_widgetwin_1",),
        process_names=("msedge.exe", "chrome.exe"),
        require_loader_browser=True,
    ),
    AllowlistRule(
        name="crusader_mod_loader_picker",
        description="Crusader Mod Loader native picker or dialog owned by live ModLoader/app.py process",
        exact_titles=(
            "choose your crusader definitive edition installation",
            "import a crusader mod",
            "crusader mod loader",
        ),
        class_names=("#32770", "tktoplevel"),
        process_names=("python.exe", "pythonw.exe", "py.exe", "pyw.exe"),
        require_loader_picker=True,
    ),
    AllowlistRule(
        name="test_harness",
        description="Explicit CrusaderGuiMcp test harness window carrying dedicated harness property marker",
        exact_titles=("crusaderguimcp test harness",),
        title_prefixes=(
            "[crusaderguimcptest]",
            "[crusaderguimcp-test]",
            "crusaderguimcptest:",
        ),
        class_names=("crusaderguimcptestwindow", "tktoplevel"),
        process_names=("python.exe", "pythonw.exe", "py.exe", "pyw.exe"),
        require_harness_marker=True,
    ),
)

_WINDOW_ID_RE = re.compile(r"^hwnd:0x([0-9a-fA-F]+):pid:([0-9]+)$")
_HEX_HWND_RE = re.compile(r"^0x([0-9a-fA-F]+)$")
_DEC_HWND_RE = re.compile(r"^([0-9]+)$")

# Cache verified native DLL hashes by (normalized_path, mtime_ns, size) to avoid re-hashing every call.
_DLL_HASH_CACHE: dict[tuple[str, int, int], str] = {}


def _norm_path(path_str: str) -> str:
    if not path_str:
        return ""
    try:
        return os.path.normcase(str(Path(path_str).resolve()))
    except OSError:
        return os.path.normcase(path_str)


def _sha256_file_cached(path: Path) -> str:
    st = path.stat()
    key = (_norm_path(str(path)), st.st_mtime_ns, st.st_size)
    cached = _DLL_HASH_CACHE.get(key)
    if cached is not None:
        return cached
    digest = hashlib.sha256()
    with path.open("rb") as fh:
        for chunk in iter(lambda: fh.read(65536), b""):
            digest.update(chunk)
    hex_digest = digest.hexdigest().lower()
    _DLL_HASH_CACHE[key] = hex_digest
    return hex_digest


def verify_game_install_exe(
    exe_path: str,
    *,
    expected_game_exe: Path | None = None,
    expected_native_sha256: str = NATIVE_SHA256,
) -> bool:
    """Verify an executable belongs to a genuine Crusader DE install (SHA-256 of CrusaderDE.dll or pinned exe)."""
    if not exe_path:
        return False
    exe = Path(exe_path)
    if exe.name.lower() != f"{GAME_NAME.lower()}.exe":
        return False
    if expected_game_exe is not None:
        return _norm_path(str(exe)) == _norm_path(str(expected_game_exe))
    native_dll = exe.parent / f"{GAME_NAME}_Data" / "Plugins" / "x86_64" / "CrusaderDE.dll"
    try:
        if not native_dll.is_file():
            return False
        return _sha256_file_cached(native_dll) == expected_native_sha256.lower()
    except OSError:
        return False


def make_window_id(hwnd: int, pid: int) -> str:
    return f"hwnd:0x{hwnd:08X}:pid:{pid}"


def parse_window_ref(window_ref: object) -> tuple[int, int | None]:
    """Parse a stable window_id ('hwnd:0x...:pid:...') or raw positive HWND."""
    if isinstance(window_ref, bool):
        raise ValidationError("'window_id' must be a window_id string or integer HWND, not bool")
    if isinstance(window_ref, int):
        if window_ref <= 0:
            raise ValidationError(f"HWND must be a positive integer, got {window_ref}")
        return window_ref, None
    if not isinstance(window_ref, str) or not window_ref.strip():
        raise ValidationError("'window_id' must be a non-empty window_id string or integer HWND")

    raw = window_ref.strip()
    match = _WINDOW_ID_RE.match(raw)
    if match:
        hwnd = int(match.group(1), 16)
        pid = int(match.group(2), 10)
        if hwnd <= 0 or pid <= 0:
            raise ValidationError(f"Invalid window_id handle/PID values in '{raw}'")
        return hwnd, pid

    hex_match = _HEX_HWND_RE.match(raw)
    if hex_match:
        hwnd = int(hex_match.group(1), 16)
        if hwnd <= 0:
            raise ValidationError(f"HWND must be positive, got '{raw}'")
        return hwnd, None

    dec_match = _DEC_HWND_RE.match(raw)
    if dec_match:
        hwnd = int(dec_match.group(1), 10)
        if hwnd <= 0:
            raise ValidationError(f"HWND must be positive, got '{raw}'")
        return hwnd, None

    raise ValidationError(
        f"Malformed window_id '{raw}'. Expected 'hwnd:0x<HEX>:pid:<PID>', '0x<HEX>', or positive integer HWND."
    )


def _normalize_rule(rule: AllowlistRule) -> AllowlistRule:
    exact = tuple(t.strip().lower() for t in rule.exact_titles if t and t.strip())
    prefixes = tuple(p.strip().lower() for p in rule.title_prefixes if p and p.strip())
    classes = tuple(c.strip().lower() for c in rule.class_names if c and c.strip())
    procs = tuple(p.strip().lower() for p in rule.process_names if p and p.strip())
    pids = tuple(int(pid) for pid in rule.trusted_pids if not isinstance(pid, bool) and int(pid) > 0)

    if not exact and not prefixes:
        raise ValidationError(
            f"Allowlist rule '{rule.name}' must specify at least one exact title or title prefix"
        )
    if not classes:
        raise ValidationError(
            f"Allowlist rule '{rule.name}' must specify at least one window class constraint"
        )
    if not procs and not pids:
        raise ValidationError(
            f"Allowlist rule '{rule.name}' must specify a process executable name or trusted PID constraint"
        )
    for token in (*exact, *prefixes, *classes, *procs):
        if token in {"*", ".*", "**"}:
            raise ValidationError(
                f"Wildcard token '{token}' is forbidden in allowlist rule '{rule.name}'"
            )
    for cls in classes:
        if cls in FORBIDDEN_CLASSES:
            raise ValidationError(
                f"Shell/desktop class '{cls}' is forbidden in allowlist rule '{rule.name}'"
            )
    return AllowlistRule(
        name=rule.name,
        description=rule.description,
        exact_titles=exact,
        title_prefixes=prefixes,
        class_names=classes,
        process_names=procs,
        require_game_install=bool(rule.require_game_install),
        require_loader_browser=bool(rule.require_loader_browser),
        require_loader_picker=bool(rule.require_loader_picker),
        require_harness_marker=bool(rule.require_harness_marker),
        trusted_pids=pids,
    )


class WindowAllowlist:
    """Immutable allowlist enforcing kernel-verified multi-attribute window matching."""

    def __init__(
        self,
        rules: Iterable[AllowlistRule] | None = None,
        *,
        extra_rules: Iterable[AllowlistRule] = (),
        game_exe_verifier: Callable[[str], bool] | None = None,
        expected_game_exe: Path | None = None,
        expected_loader_app: Path | None = None,
        sessions_dir: Path | None = None,
        process_lookup: Callable[[int], ProcessIdentity | None] | None = None,
    ) -> None:
        base = DEFAULT_ALLOWLIST_RULES if rules is None else tuple(rules)
        normalized = [_normalize_rule(r) for r in (*base, *extra_rules)]
        if not normalized:
            raise ValidationError("WindowAllowlist requires at least one allowlist rule")
        self._rules: tuple[AllowlistRule, ...] = tuple(normalized)
        self._expected_game_exe = expected_game_exe
        self._expected_loader_app = (expected_loader_app or default_modloader_app_path()).resolve()
        self._sessions_dir = sessions_dir
        self._game_exe_verifier = game_exe_verifier or (
            lambda exe: verify_game_install_exe(exe, expected_game_exe=self._expected_game_exe)
        )
        self._process_lookup = process_lookup

    @property
    def rules(self) -> tuple[AllowlistRule, ...]:
        return self._rules

    def bind_process_lookup(self, lookup: Callable[[int], ProcessIdentity | None]) -> None:
        """Bind a live OS process lookup function (required for fail-closed loader identity checks)."""
        if self._process_lookup is None:
            self._process_lookup = lookup

    def _verify_live_loader_parent(self, parent_pid: int) -> ProcessIdentity | None:
        """Verify parent_pid is a live Python process executing this repository's ModLoader/app.py."""
        if self._process_lookup is None or parent_pid <= 0:
            return None
        parent = self._process_lookup(parent_pid)
        if parent is None or parent.creation_time <= 0:
            return None
        if Path(parent.process_path).name.lower() not in {"python.exe", "pythonw.exe", "py.exe", "pyw.exe"}:
            return None
        if not is_modloader_app_cmdline(parent.command_line, expected_app_path=self._expected_loader_app):
            return None
        return parent

    def _verify_loader_browser(self, record: RawWindowRecord) -> bool:
        """Verify an isolated Chromium --app window directly via kernel PPID and live command lines."""
        # Fail closed when process lookup is unbound: never trust a receipt file alone.
        if self._process_lookup is None:
            return False
        parsed = parse_isolated_browser_cmdline(record.command_line)
        if parsed is None:
            return False
        app_url, user_data_dir = parsed

        # Browser process MUST be a direct child of a live ModLoader/app.py process (kernel-verified).
        parent = self._verify_live_loader_parent(record.parent_pid)
        if parent is None:
            return False

        # Ensure browser started at or after its ModLoader/app.py parent (prevents recycled PPID spoofing).
        if record.process_creation_time <= 0 or record.process_creation_time < parent.creation_time:
            return False

        # If a session receipt exists for this loader PID, cross-check consistency (cannot widen trust).
        for receipt in iter_session_receipts(sessions_dir=self._sessions_dir):
            if (
                receipt.get("loader_pid") == parent.pid
                and receipt.get("loader_creation_time") == parent.creation_time
            ):
                if receipt.get("browser_pid") != record.pid:
                    return False
                if receipt.get("browser_creation_time") not in (None, 0, record.process_creation_time):
                    return False
                if receipt.get("user_data_dir") and _norm_path(receipt["user_data_dir"]) != _norm_path(user_data_dir):
                    return False
                if receipt.get("app_url") and receipt["app_url"] != app_url:
                    return False
                break
        return True

    def _verify_loader_picker(self, record: RawWindowRecord) -> bool:
        """Verify native Mod Loader pickers (--pick child) or in-process ModLoader/app.py dialogs."""
        if self._process_lookup is None:
            return False
        title_norm = record.title.strip().lower()
        if is_modloader_picker_cmdline(record.command_line, expected_app_path=self._expected_loader_app):
            parent = self._verify_live_loader_parent(record.parent_pid)
            if parent is None:
                return False
            if record.process_creation_time <= 0 or record.process_creation_time < parent.creation_time:
                return False
            return True
        # In-process ModLoader/app.py native error/info MessageBox ("Crusader Mod Loader")
        if title_norm == "crusader mod loader" and is_modloader_app_cmdline(
            record.command_line, expected_app_path=self._expected_loader_app
        ):
            return True
        return False

    def match(self, record: RawWindowRecord) -> AllowlistRule | None:
        """Return the first matching rule, or None if the window is NOT allowlisted."""
        if record.hwnd <= 0 or record.pid <= 0:
            return None

        title_norm = record.title.strip().lower()
        class_norm = record.class_name.strip().lower()
        proc_norm = record.process_name.strip().lower()

        if not title_norm or class_norm in FORBIDDEN_CLASSES:
            return None

        for rule in self._rules:
            if rule.process_names and proc_norm not in rule.process_names:
                continue
            if rule.trusted_pids and record.pid not in rule.trusted_pids:
                continue
            if rule.class_names and class_norm not in rule.class_names:
                continue
            if rule.exact_titles or rule.title_prefixes:
                exact_ok = title_norm in rule.exact_titles
                prefix_ok = any(title_norm.startswith(prefix) for prefix in rule.title_prefixes)
                if not (exact_ok or prefix_ok):
                    continue
            if rule.require_game_install and not self._game_exe_verifier(record.process_path):
                continue
            if rule.require_loader_browser and not self._verify_loader_browser(record):
                continue
            if rule.require_loader_picker and not self._verify_loader_picker(record):
                continue
            if rule.require_harness_marker and not record.has_harness_marker:
                continue
            return rule
        return None

    def authorize(self, record: RawWindowRecord, *, expected_pid: int | None = None) -> WindowInfo:
        """Validate a live window snapshot against the allowlist and optional pinned PID."""
        if expected_pid is not None and record.pid != expected_pid:
            raise AllowlistDeniedError(
                f"Window handle 0x{record.hwnd:08X} PID changed (expected {expected_pid}, found {record.pid}); "
                "refusing potentially recycled HWND.",
                details={
                    "hwnd": record.hwnd,
                    "hwnd_hex": f"0x{record.hwnd:08X}",
                    "expected_pid": expected_pid,
                    "actual_pid": record.pid,
                },
            )

        rule = self.match(record)
        if rule is None:
            raise AllowlistDeniedError(
                f"HWND 0x{record.hwnd:08X} is not allowlisted for CrusaderGuiMcp control.",
                details={
                    "hwnd": record.hwnd,
                    "hwnd_hex": f"0x{record.hwnd:08X}",
                    "allowed_rules": [r.name for r in self._rules],
                },
            )

        dpi = record.dpi if record.dpi > 0 else 96
        return WindowInfo(
            window_id=make_window_id(record.hwnd, record.pid),
            hwnd=record.hwnd,
            pid=record.pid,
            process_name=record.process_name,
            title=record.title,
            class_name=record.class_name,
            matched_rule=rule.name,
            window_rect=record.window_rect,
            client_rect=record.client_rect,
            dpi=dpi,
            dpi_scale=round(dpi / 96.0, 4),
            is_visible=record.is_visible,
            is_minimized=record.is_minimized,
            is_maximized=record.is_maximized,
            is_foreground=record.is_foreground,
            monitor=record.monitor,
        )
