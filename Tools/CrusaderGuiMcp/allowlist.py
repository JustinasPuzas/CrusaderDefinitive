"""Strict immutable HWND allowlist with trusted launch-identity binding."""
from __future__ import annotations

import json
import os
from pathlib import Path
import re
import tempfile
from typing import Callable, Iterable

from .errors import AllowlistDeniedError, ValidationError
from .models import (
    AllowlistRule,
    ProcessIdentity,
    RawWindowRecord,
    TrustedLoaderSession,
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
        description="Stronghold Crusader Definitive Edition Unity game window (verified install path)",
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
        description="Crusader Mod Loader window bound to an active ModLoader/app.py launch receipt",
        exact_titles=("crusader mod loader",),
        class_names=("chrome_widgetwin_1", "tktoplevel", "#32770"),
        process_names=("msedge.exe", "chrome.exe", "python.exe", "pythonw.exe", "py.exe"),
        require_loader_session=True,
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
        process_names=("python.exe", "pythonw.exe", "py.exe"),
        require_harness_marker=True,
    ),
)

_WINDOW_ID_RE = re.compile(r"^hwnd:0x([0-9a-fA-F]+):pid:([0-9]+)$")
_HEX_HWND_RE = re.compile(r"^0x([0-9a-fA-F]+)$")
_DEC_HWND_RE = re.compile(r"^([0-9]+)$")


def default_loader_receipt_path() -> Path:
    override = os.environ.get("CRUSADER_MOD_LOADER_SESSION_FILE", "").strip()
    if override:
        return Path(override).resolve()
    base = Path(os.environ.get("LOCALAPPDATA") or tempfile.gettempdir())
    return (base / "CrusaderModLoader" / "active-window.json").resolve()


def _norm_path(path_str: str) -> str:
    if not path_str:
        return ""
    try:
        return os.path.normcase(str(Path(path_str).resolve()))
    except OSError:
        return os.path.normcase(path_str)


def verify_game_install_exe(exe_path: str, *, expected_game_exe: Path | None = None) -> bool:
    """Verify an executable path belongs to a real Crusader DE game directory."""
    if not exe_path:
        return False
    exe = Path(exe_path)
    if exe.name.lower() != "stronghold crusader definitive edition.exe":
        return False
    if expected_game_exe is not None:
        return _norm_path(str(exe)) == _norm_path(str(expected_game_exe))
    data_dir = exe.parent / "Stronghold Crusader Definitive Edition_Data"
    return (
        (data_dir / "Plugins" / "x86_64" / "CrusaderDE.dll").is_file()
        or (data_dir / "Managed" / "Assembly-CSharp.dll").is_file()
    )


def load_trusted_loader_session(receipt_path: Path | None = None) -> TrustedLoaderSession | None:
    """Read the runtime launch receipt emitted by ModLoader/app.py."""
    path = receipt_path or default_loader_receipt_path()
    try:
        if not path.is_file():
            return None
        data = json.loads(path.read_text(encoding="utf-8"))
        if not isinstance(data, dict) or data.get("version") != 1:
            return None
        loader_pid = data.get("loader_pid")
        loader_created = data.get("loader_creation_time")
        loader_exe = data.get("loader_exe")
        if (
            isinstance(loader_pid, bool)
            or not isinstance(loader_pid, int)
            or loader_pid <= 0
            or isinstance(loader_created, bool)
            or not isinstance(loader_created, int)
            or loader_created <= 0
            or not isinstance(loader_exe, str)
            or not loader_exe.strip()
        ):
            return None
        browser_pid = data.get("browser_pid")
        browser_created = data.get("browser_creation_time")
        browser_exe = data.get("browser_exe") or ""
        if browser_pid is not None:
            if (
                isinstance(browser_pid, bool)
                or not isinstance(browser_pid, int)
                or browser_pid <= 0
                or isinstance(browser_created, bool)
                or not isinstance(browser_created, int)
                or browser_created <= 0
                or not isinstance(browser_exe, str)
                or not browser_exe.strip()
            ):
                return None
        return TrustedLoaderSession(
            loader_pid=loader_pid,
            loader_creation_time=loader_created,
            loader_exe=loader_exe,
            browser_pid=browser_pid,
            browser_creation_time=browser_created,
            browser_exe=browser_exe,
            window_title=str(data.get("window_title") or "Crusader Mod Loader"),
        )
    except (OSError, ValueError):
        return None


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
        require_loader_session=bool(rule.require_loader_session),
        require_harness_marker=bool(rule.require_harness_marker),
        trusted_pids=pids,
    )


class WindowAllowlist:
    """Immutable allowlist enforcing strict multi-attribute + launch-identity window matching."""

    def __init__(
        self,
        rules: Iterable[AllowlistRule] | None = None,
        *,
        extra_rules: Iterable[AllowlistRule] = (),
        game_exe_verifier: Callable[[str], bool] | None = None,
        expected_game_exe: Path | None = None,
        loader_receipt_path: Path | None = None,
        loader_session_provider: Callable[[], TrustedLoaderSession | None] | None = None,
        process_lookup: Callable[[int], ProcessIdentity | None] | None = None,
    ) -> None:
        base = DEFAULT_ALLOWLIST_RULES if rules is None else tuple(rules)
        normalized = [_normalize_rule(r) for r in (*base, *extra_rules)]
        if not normalized:
            raise ValidationError("WindowAllowlist requires at least one allowlist rule")
        self._rules: tuple[AllowlistRule, ...] = tuple(normalized)
        self._expected_game_exe = expected_game_exe
        self._game_exe_verifier = game_exe_verifier or (
            lambda exe: verify_game_install_exe(exe, expected_game_exe=self._expected_game_exe)
        )
        self._loader_receipt_path = loader_receipt_path
        self._loader_session_provider = loader_session_provider or (
            lambda: load_trusted_loader_session(self._loader_receipt_path)
        )
        self._process_lookup = process_lookup

    @property
    def rules(self) -> tuple[AllowlistRule, ...]:
        return self._rules

    def bind_process_lookup(self, lookup: Callable[[int], ProcessIdentity | None]) -> None:
        """Bind a live process lookup function (used by CrusaderGuiService with its WindowBackend)."""
        if self._process_lookup is None:
            self._process_lookup = lookup

    def _verify_loader_identity(self, record: RawWindowRecord) -> bool:
        session = self._loader_session_provider()
        if session is None:
            return False

        # Verify that the ModLoader/app.py launcher process itself is still alive and unrecycled.
        if self._process_lookup is not None:
            loader_proc = self._process_lookup(session.loader_pid)
            if loader_proc is None:
                return False
            if loader_proc.creation_time != session.loader_creation_time:
                return False
            if _norm_path(loader_proc.process_path) != _norm_path(session.loader_exe):
                return False

        class_norm = record.class_name.strip().lower()
        if class_norm == "chrome_widgetwin_1":
            if session.browser_pid is None or session.browser_creation_time is None:
                return False
            if record.pid != session.browser_pid:
                return False
            if record.process_creation_time <= 0 or record.process_creation_time != session.browser_creation_time:
                return False
            if not record.process_path or _norm_path(record.process_path) != _norm_path(session.browser_exe):
                return False
            return True

        # Native Python Tk/MessageBox window belonging to the running ModLoader/app.py or its --pick child.
        if record.pid == session.loader_pid:
            return (
                record.process_creation_time > 0
                and record.process_creation_time == session.loader_creation_time
                and _norm_path(record.process_path) == _norm_path(session.loader_exe)
            )
        if record.parent_pid > 0 and record.parent_pid == session.loader_pid:
            return Path(record.process_name).name.lower() in {"python.exe", "pythonw.exe", "py.exe"}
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
            if rule.require_loader_session and not self._verify_loader_identity(record):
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
