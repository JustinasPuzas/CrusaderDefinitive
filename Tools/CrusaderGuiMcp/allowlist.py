"""Strict immutable HWND allowlist for CrusaderGuiMcp."""
from __future__ import annotations

import re
from typing import Iterable

from .errors import AllowlistDeniedError, ValidationError
from .models import AllowlistRule, RawWindowRecord, WindowInfo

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
        description="Stronghold Crusader Definitive Edition Unity game window",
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
    ),
    AllowlistRule(
        name="crusader_mod_loader",
        description="Crusader Mod Loader standalone browser app or native Python window",
        exact_titles=("crusader mod loader",),
        class_names=("chrome_widgetwin_1", "tktoplevel", "#32770"),
        process_names=("msedge.exe", "chrome.exe", "python.exe", "pythonw.exe", "py.exe"),
    ),
    AllowlistRule(
        name="test_harness",
        description="Explicit CrusaderGuiMcp synthetic test harness window",
        exact_titles=("crusaderguimcp test harness",),
        title_prefixes=(
            "[crusaderguimcptest]",
            "[crusaderguimcp-test]",
            "crusaderguimcptest:",
        ),
        class_names=("tktoplevel", "crusaderguimcptestwindow"),
        process_names=("python.exe", "pythonw.exe", "py.exe"),
    ),
)

_WINDOW_ID_RE = re.compile(r"^hwnd:0x([0-9a-fA-F]+):pid:([0-9]+)$")
_HEX_HWND_RE = re.compile(r"^0x([0-9a-fA-F]+)$")
_DEC_HWND_RE = re.compile(r"^([0-9]+)$")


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

    if not exact and not prefixes and not classes:
        raise ValidationError(
            f"Allowlist rule '{rule.name}' must specify at least one title or window class constraint"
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
    )


class WindowAllowlist:
    """Immutable allowlist enforcing strict multi-attribute window matching."""

    def __init__(
        self,
        rules: Iterable[AllowlistRule] | None = None,
        *,
        extra_rules: Iterable[AllowlistRule] = (),
    ) -> None:
        base = DEFAULT_ALLOWLIST_RULES if rules is None else tuple(rules)
        normalized = [_normalize_rule(r) for r in (*base, *extra_rules)]
        if not normalized:
            raise ValidationError("WindowAllowlist requires at least one allowlist rule")
        self._rules: tuple[AllowlistRule, ...] = tuple(normalized)

    @property
    def rules(self) -> tuple[AllowlistRule, ...]:
        return self._rules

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
            if rule.class_names and class_norm not in rule.class_names:
                continue
            if rule.exact_titles or rule.title_prefixes:
                exact_ok = title_norm in rule.exact_titles
                prefix_ok = any(title_norm.startswith(prefix) for prefix in rule.title_prefixes)
                if not (exact_ok or prefix_ok):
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
