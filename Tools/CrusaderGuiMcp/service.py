"""Core orchestration service for allowlist-scoped window inspection, capture, and input."""
from __future__ import annotations

from datetime import datetime, timezone
import hashlib
import os
from pathlib import Path
import re
import tempfile
import time
from typing import Any, Callable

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
from .keys import KeySpec, parse_hotkey, parse_key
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
_RESERVED_WIN_NAMES = frozenset({
    "con", "prn", "aux", "nul",
    *(f"com{i}" for i in range(1, 10)),
    *(f"lpt{i}" for i in range(1, 10)),
})


def default_screenshot_dir() -> Path:
    env_dir = os.environ.get("CRUSADER_GUI_MCP_SCREENSHOT_DIR", "").strip()
    if env_dir:
        return Path(env_dir).resolve()
    return (Path(tempfile.gettempdir()) / "crusader-gui-mcp-screenshots").resolve()


def _parse_focus_policy(value: object) -> FocusPolicy:
    if value is None:
        return FocusPolicy.VERIFY_ALLOWLISTED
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


class CrusaderGuiService:
    """Allowlist-scoped window inspection, screenshot capture, and safe input controller."""

    def __init__(
        self,
        backend: WindowBackend,
        *,
        allowlist: WindowAllowlist | None = None,
        safety: SafetyGuard | None = None,
        screenshot_dir: Path | None = None,
        sleeper: Callable[[float], None] | None = None,
        now_utc: Callable[[], datetime] | None = None,
    ) -> None:
        self._backend = backend
        self._allowlist = allowlist or WindowAllowlist()
        self._safety = safety or SafetyGuard()
        self._screenshot_dir = (screenshot_dir or default_screenshot_dir()).resolve()
        self._sleep = sleeper or time.sleep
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

        root = self._screenshot_dir.resolve()

        if output_path is not None:
            if not isinstance(output_path, str) or not output_path.strip():
                raise ValidationError("'output_path' must be a non-empty string path")
            raw_path = Path(output_path.strip())
            if raw_path.is_absolute():
                candidate = raw_path.resolve()
            else:
                candidate = (root / raw_path).resolve()
            if candidate != root and root not in candidate.parents:
                raise PathPolicyError(
                    f"Output path '{output_path}' resolves outside allowed screenshot directory '{root}'.",
                    details={"screenshot_dir": str(root)},
                )
            if candidate.suffix.lower() != ".png":
                raise PathPolicyError("Screenshot output path must end with '.png'")
            stem = candidate.stem.lower()
            if stem in _RESERVED_WIN_NAMES:
                raise PathPolicyError(f"Reserved Windows filename '{candidate.name}' is not allowed")
            return candidate

        if filename is not None:
            if not isinstance(filename, str) or not filename.strip():
                raise ValidationError("'filename' must be a non-empty string")
            name = filename.strip()
            if "/" in name or "\\" in name or ".." in name:
                raise PathPolicyError("'filename' must be a plain basename without directory separators or '..'")
            if not name.lower().endswith(".png"):
                name = name + ".png"
            if not _SAFE_FILENAME_RE.match(name) or Path(name).stem.lower() in _RESERVED_WIN_NAMES:
                raise PathPolicyError(
                    f"Invalid screenshot filename '{filename}'. Use alphanumeric, '.', '_', or '-' characters."
                )
            return (root / name).resolve()

        stamp = ts.strftime("%Y%m%dT%H%M%S_%fZ")
        slug = re.sub(r"[^a-z0-9]+", "_", info.matched_rule.lower()).strip("_") or "window"
        return (root / f"{slug}_0x{info.hwnd:08X}_{stamp}.png").resolve()

    def _prepare_foreground_target(
        self,
        info: WindowInfo,
        policy: FocusPolicy,
        *,
        screen_point: tuple[int, int] | None = None,
    ) -> dict[str, Any]:
        """Enforce focus_policy and unobstructed hit-testing before foreground SendInput."""
        focus_changed = False
        if policy == FocusPolicy.VERIFY_ALLOWLISTED:
            fg = self._backend.get_foreground_hwnd()
            if fg != info.hwnd:
                raise FocusPolicyError(
                    f"Target allowlisted window {info.window_id} ('{info.title}') is not the foreground window. "
                    "Focus it first, or specify focus_policy='activate_allowlisted' or 'background_message_only'.",
                    details={
                        "window_id": info.window_id,
                        "foreground_hwnd_hex": f"0x{fg:08X}",
                        "focus_policy": policy.value,
                    },
                )
        elif policy == FocusPolicy.ACTIVATE_ALLOWLISTED:
            fg = self._backend.get_foreground_hwnd()
            if fg != info.hwnd:
                if not self._backend.activate_window(info.hwnd):
                    raise FocusPolicyError(
                        f"Failed to activate allowlisted window {info.window_id} ('{info.title}') into foreground.",
                        details={"window_id": info.window_id, "focus_policy": policy.value},
                    )
                focus_changed = True
                # Re-verify allowlist & foreground after activation (TOCTOU guard).
                self._resolve_authorized_window(
                    info.window_id, require_non_minimized=True, require_visible=True
                )
                if self._backend.get_foreground_hwnd() != info.hwnd:
                    raise FocusPolicyError(
                        f"Window {info.window_id} lost foreground focus immediately after activation.",
                        details={"window_id": info.window_id},
                    )

        if screen_point is not None and policy in (
            FocusPolicy.VERIFY_ALLOWLISTED,
            FocusPolicy.ACTIVATE_ALLOWLISTED,
        ):
            sx, sy = screen_point
            hit_root = self._backend.get_root_hwnd_at_point(sx, sy)
            if hit_root != info.hwnd:
                raise FocusPolicyError(
                    f"Target point ({sx}, {sy}) is obstructed by another window (root HWND 0x{hit_root:08X}); "
                    "refusing to inject pointer input.",
                    details={
                        "window_id": info.window_id,
                        "screen_point": {"x": sx, "y": sy},
                        "obstructing_hwnd_hex": f"0x{hit_root:08X}",
                    },
                )

        return {
            "focus_policy": policy.value,
            "focus_changed": focus_changed,
            "delivery_method": (
                "background_post_message"
                if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY
                else "foreground_send_input"
            ),
        }

    def _assert_still_foreground(self, info: WindowInfo, policy: FocusPolicy) -> None:
        self._safety.check_kill_switch()
        if policy in (FocusPolicy.VERIFY_ALLOWLISTED, FocusPolicy.ACTIVATE_ALLOWLISTED):
            if self._backend.get_foreground_hwnd() != info.hwnd:
                raise FocusPolicyError(
                    f"Allowlisted window {info.window_id} lost foreground focus mid-action; aborted safely.",
                    details={"window_id": info.window_id},
                )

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
        return {
            "ok": True,
            "count": len(windows),
            "windows": windows,
            "allowlist_rules": [
                {"name": r.name, "description": r.description} for r in self._allowlist.rules
            ],
        }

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
            "allowlist_rules": [
                {
                    "name": r.name,
                    "description": r.description,
                    "exact_titles": list(r.exact_titles),
                    "title_prefixes": list(r.title_prefixes),
                    "class_names": list(r.class_names),
                    "process_names": list(r.process_names),
                }
                for r in self._allowlist.rules
            ],
        }

    # ------------------------------------------------------------------
    # Screenshot Capture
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
        allow_foreground_fallback: object = False,
    ) -> dict[str, Any]:
        coord_space = parse_coordinate_space(coordinate_space)
        mode = _parse_capture_mode(capture_mode)
        allow_fg = _require_bool(allow_foreground_fallback, "allow_foreground_fallback", default=False)
        if allow_fg:
            self._safety.check_kill_switch()

        record, info = self._resolve_authorized_window(
            window_id, require_non_minimized=True, require_visible=True
        )
        cw, ch = info.client_rect.width, info.client_rect.height
        if cw <= 0 or ch <= 0:
            raise WindowStateError(
                f"Allowlisted window {info.window_id} has empty client area ({cw}x{ch}).",
                details={"window_id": info.window_id},
            )

        crop: CropRegion | None = None
        if region is not None:
            crop = resolve_crop_region(
                region,
                client_width=cw,
                client_height=ch,
                dpi_scale=info.dpi_scale,
                coordinate_space=coord_space,
            )

        ts = self._now_utc()
        dest_path = self._resolve_screenshot_path(info, filename=filename, output_path=output_path, ts=ts)

        frame = self._backend.capture_window(
            record, mode=mode, allow_foreground_fallback=allow_fg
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

        dest_path.parent.mkdir(parents=True, exist_ok=True)
        dest_path.write_bytes(png_bytes)

        return {
            "ok": True,
            "window_id": info.window_id,
            "title": info.title,
            "path": str(dest_path),
            "width": out_w,
            "height": out_h,
            "client_width": frame.width,
            "client_height": frame.height,
            "crop_region": crop.to_dict() if crop is not None else None,
            "dpi": info.dpi,
            "dpi_scale": info.dpi_scale,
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
        focus_policy: object = "verify_allowlisted",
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
        sx, sy = client_to_screen(cx, cy, info.client_rect)

        budget = self._safety.acquire_action_slot("move_mouse")
        delivery = self._prepare_foreground_target(info, policy, screen_point=(sx, sy))

        if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
            self._backend.post_mouse_move(info.hwnd, cx, cy)
        else:
            self._backend.send_mouse_move(sx, sy)

        return {
            "ok": True,
            "action": "move_mouse",
            "window_id": info.window_id,
            "client_point": {"x": cx, "y": cy},
            "screen_point": {"x": sx, "y": sy},
            "dpi_scale": info.dpi_scale,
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
        focus_policy: object = "verify_allowlisted",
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
        sx, sy = client_to_screen(cx, cy, info.client_rect)

        budget = self._safety.acquire_action_slot("click")
        delivery = self._prepare_foreground_target(info, policy, screen_point=(sx, sy))

        if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
            self._backend.post_mouse_move(info.hwnd, cx, cy)
            self._backend.post_mouse_button(info.hwnd, cx, cy, btn, down=True)
            try:
                self._sleep_ms(hold)
            finally:
                self._backend.post_mouse_button(info.hwnd, cx, cy, btn, down=False)
        else:
            self._backend.send_mouse_move(sx, sy)
            self._backend.send_mouse_button(btn, down=True)
            try:
                self._sleep_ms(hold)
            finally:
                self._backend.send_mouse_button(btn, down=False)

        return {
            "ok": True,
            "action": "click",
            "button": btn.value,
            "window_id": info.window_id,
            "client_point": {"x": cx, "y": cy},
            "screen_point": {"x": sx, "y": sy},
            "hold_ms": hold,
            "dpi_scale": info.dpi_scale,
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
        focus_policy: object = "verify_allowlisted",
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
        focus_policy: object = "verify_allowlisted",
    ) -> dict[str, Any]:
        coord_space = parse_coordinate_space(coordinate_space)
        btn = _parse_mouse_button(button)
        interval = _require_int_range(interval_ms, "interval_ms", default=60, min_val=0, max_val=1000)
        hold = _require_int_range(hold_ms, "hold_ms", default=20, min_val=0, max_val=2000)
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
        sx, sy = client_to_screen(cx, cy, info.client_rect)

        budget = self._safety.acquire_action_slot("double_click")
        delivery = self._prepare_foreground_target(info, policy, screen_point=(sx, sy))

        if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
            self._backend.post_mouse_move(info.hwnd, cx, cy)
            self._backend.post_mouse_button(info.hwnd, cx, cy, btn, down=True)
            self._sleep_ms(hold)
            self._backend.post_mouse_button(info.hwnd, cx, cy, btn, down=False)
            self._sleep_ms(interval)
            self._safety.check_kill_switch()
            self._backend.post_mouse_button(info.hwnd, cx, cy, btn, down=True, double_click=True)
            self._sleep_ms(hold)
            self._backend.post_mouse_button(info.hwnd, cx, cy, btn, down=False)
        else:
            self._backend.send_mouse_move(sx, sy)
            for idx in range(2):
                if idx == 1:
                    self._sleep_ms(interval)
                    self._assert_still_foreground(info, policy)
                self._backend.send_mouse_button(btn, down=True)
                try:
                    self._sleep_ms(hold)
                finally:
                    self._backend.send_mouse_button(btn, down=False)

        return {
            "ok": True,
            "action": "double_click",
            "button": btn.value,
            "window_id": info.window_id,
            "client_point": {"x": cx, "y": cy},
            "screen_point": {"x": sx, "y": sy},
            "interval_ms": interval,
            "hold_ms": hold,
            "dpi_scale": info.dpi_scale,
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
        focus_policy: object = "verify_allowlisted",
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
        ssx, ssy = client_to_screen(scx, scy, info.client_rect)
        esx, esy = client_to_screen(ecx, ecy, info.client_rect)

        budget = self._safety.acquire_action_slot("drag")
        delivery = self._prepare_foreground_target(info, policy, screen_point=(ssx, ssy))
        if policy in (FocusPolicy.VERIFY_ALLOWLISTED, FocusPolicy.ACTIVATE_ALLOWLISTED):
            # Also check end point is unobstructed before starting the drag.
            hit_end = self._backend.get_root_hwnd_at_point(esx, esy)
            if hit_end != info.hwnd:
                raise FocusPolicyError(
                    f"Drag destination ({esx}, {esy}) is obstructed by another window (root HWND 0x{hit_end:08X}).",
                    details={"window_id": info.window_id, "obstructing_hwnd_hex": f"0x{hit_end:08X}"},
                )

        step_delay = (duration / step_count) if step_count > 0 else 0.0
        if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
            self._backend.post_mouse_move(info.hwnd, scx, scy)
            self._backend.post_mouse_button(info.hwnd, scx, scy, btn, down=True)
            last_x, last_y = scx, scy
            try:
                self._sleep_ms(hold)
                for idx in range(1, step_count + 1):
                    self._safety.check_kill_switch()
                    t = idx / step_count
                    last_x = int(round(scx + (ecx - scx) * t))
                    last_y = int(round(scy + (ecy - scy) * t))
                    self._backend.post_mouse_move(info.hwnd, last_x, last_y)
                    if step_delay > 0:
                        self._sleep(step_delay / 1000.0)
            finally:
                self._backend.post_mouse_button(info.hwnd, last_x, last_y, btn, down=False)
        else:
            self._backend.send_mouse_move(ssx, ssy)
            self._backend.send_mouse_button(btn, down=True)
            try:
                self._sleep_ms(hold)
                for idx in range(1, step_count + 1):
                    self._assert_still_foreground(info, policy)
                    t = idx / step_count
                    cur_x = int(round(ssx + (esx - ssx) * t))
                    cur_y = int(round(ssy + (esy - ssy) * t))
                    self._backend.send_mouse_move(cur_x, cur_y)
                    if step_delay > 0:
                        self._sleep(step_delay / 1000.0)
            finally:
                self._backend.send_mouse_button(btn, down=False)

        return {
            "ok": True,
            "action": "drag",
            "button": btn.value,
            "window_id": info.window_id,
            "start_client": {"x": scx, "y": scy},
            "end_client": {"x": ecx, "y": ecy},
            "start_screen": {"x": ssx, "y": ssy},
            "end_screen": {"x": esx, "y": esy},
            "steps": step_count,
            "duration_ms": duration,
            "dpi_scale": info.dpi_scale,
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
        focus_policy: object = "verify_allowlisted",
    ) -> dict[str, Any]:
        detents = _require_int_range(delta, "delta", default=0, min_val=-50, max_val=50)
        if detents == 0:
            raise ValidationError("'delta' must be a non-zero integer wheel detent count (-50..50)")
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
        sx, sy = client_to_screen(cx, cy, info.client_rect)

        budget = self._safety.acquire_action_slot("scroll")
        delivery = self._prepare_foreground_target(info, policy, screen_point=(sx, sy))

        if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
            self._backend.post_mouse_wheel(info.hwnd, sx, sy, detents, horizontal=horiz)
        else:
            self._backend.send_mouse_move(sx, sy)
            self._backend.send_mouse_wheel(detents, horizontal=horiz)

        return {
            "ok": True,
            "action": "scroll",
            "window_id": info.window_id,
            "delta": detents,
            "horizontal": horiz,
            "client_point": {"x": cx, "y": cy},
            "screen_point": {"x": sx, "y": sy},
            "dpi_scale": info.dpi_scale,
            **delivery,
            "safety": budget,
        }

    # ------------------------------------------------------------------
    # Keyboard Input Tools
    # ------------------------------------------------------------------

    def press_key(
        self,
        *,
        window_id: object,
        key: object,
        hold_ms: object = 40,
        repeat: object = 1,
        interval_ms: object = 40,
        focus_policy: object = "verify_allowlisted",
    ) -> dict[str, Any]:
        spec = parse_key(key)
        hold = _require_int_range(hold_ms, "hold_ms", default=40, min_val=0, max_val=5000)
        count = _require_int_range(repeat, "repeat", default=1, min_val=1, max_val=20)
        interval = _require_int_range(interval_ms, "interval_ms", default=40, min_val=0, max_val=2000)
        policy = _parse_focus_policy(focus_policy)

        _, info = self._resolve_authorized_window(
            window_id, require_non_minimized=True, require_visible=True
        )
        budget = self._safety.acquire_action_slot("press_key")
        delivery = self._prepare_foreground_target(info, policy)

        for idx in range(count):
            if idx > 0:
                self._sleep_ms(interval)
                self._assert_still_foreground(info, policy)
            if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
                self._backend.post_key(info.hwnd, spec, down=True)
                try:
                    self._sleep_ms(hold)
                finally:
                    self._backend.post_key(info.hwnd, spec, down=False)
            else:
                self._backend.send_key(spec, down=True)
                try:
                    self._sleep_ms(hold)
                finally:
                    self._backend.send_key(spec, down=False)

        return {
            "ok": True,
            "action": "press_key",
            "window_id": info.window_id,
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
        hold_ms: object = 45,
        step_delay_ms: object = 15,
        focus_policy: object = "verify_allowlisted",
    ) -> dict[str, Any]:
        specs = parse_hotkey(keys)
        hold = _require_int_range(hold_ms, "hold_ms", default=45, min_val=0, max_val=5000)
        step_delay = _require_int_range(step_delay_ms, "step_delay_ms", default=15, min_val=0, max_val=1000)
        policy = _parse_focus_policy(focus_policy)

        _, info = self._resolve_authorized_window(
            window_id, require_non_minimized=True, require_visible=True
        )
        budget = self._safety.acquire_action_slot("hotkey")
        delivery = self._prepare_foreground_target(info, policy)

        pressed: list[KeySpec] = []
        try:
            for spec in specs:
                self._assert_still_foreground(info, policy)
                if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
                    self._backend.post_key(info.hwnd, spec, down=True)
                else:
                    self._backend.send_key(spec, down=True)
                pressed.append(spec)
                self._sleep_ms(step_delay)
            self._sleep_ms(hold)
        finally:
            for spec in reversed(pressed):
                if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
                    self._backend.post_key(info.hwnd, spec, down=False)
                else:
                    self._backend.send_key(spec, down=False)
                self._sleep_ms(step_delay)

        result: dict[str, Any] = {
            "ok": True,
            "action": "hotkey",
            "window_id": info.window_id,
            "keys": [s.canonical_name for s in specs],
            "vks": [s.vk for s in specs],
            "hold_ms": hold,
            "step_delay_ms": step_delay,
            **delivery,
            "safety": budget,
        }
        if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY and any(s.is_modifier for s in specs):
            result["caveat"] = (
                "Modifier chords delivered via PostMessageW may not update GetKeyState in DirectInput/Unity/Chromium apps; "
                "use focus_policy='verify_allowlisted' or 'activate_allowlisted' if modifiers are ignored."
            )
        return result

    def type_text(
        self,
        *,
        window_id: object,
        text: object,
        interval_ms: object = 15,
        press_enter: object = False,
        focus_policy: object = "verify_allowlisted",
    ) -> dict[str, Any]:
        if not isinstance(text, str) or not text:
            raise ValidationError("'text' must be a non-empty string")
        if len(text) > 1000:
            raise ValidationError(f"'text' length exceeds 1000 character limit ({len(text)})")
        if "\x00" in text:
            raise ValidationError("'text' must not contain NUL bytes")

        interval = _require_int_range(interval_ms, "interval_ms", default=15, min_val=0, max_val=500)
        enter_after = _require_bool(press_enter, "press_enter", default=False)
        policy = _parse_focus_policy(focus_policy)

        _, info = self._resolve_authorized_window(
            window_id, require_non_minimized=True, require_visible=True
        )
        budget = self._safety.acquire_action_slot("type_text")
        delivery = self._prepare_foreground_target(info, policy)

        enter_spec = parse_key("enter")
        tab_spec = parse_key("tab")
        typed_count = 0

        for idx, ch in enumerate(text):
            if idx > 0:
                self._sleep_ms(interval)
            self._assert_still_foreground(info, policy)
            if ch == "\r":
                continue
            if ch == "\n":
                if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
                    self._backend.post_key(info.hwnd, enter_spec, down=True)
                    self._backend.post_key(info.hwnd, enter_spec, down=False)
                else:
                    self._backend.send_key(enter_spec, down=True)
                    self._backend.send_key(enter_spec, down=False)
            elif ch == "\t":
                if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
                    self._backend.post_key(info.hwnd, tab_spec, down=True)
                    self._backend.post_key(info.hwnd, tab_spec, down=False)
                else:
                    self._backend.send_key(tab_spec, down=True)
                    self._backend.send_key(tab_spec, down=False)
            else:
                if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
                    self._backend.post_char(info.hwnd, ch)
                else:
                    self._backend.send_unicode_char(ch)
            typed_count += 1

        if enter_after:
            self._sleep_ms(interval)
            self._assert_still_foreground(info, policy)
            if policy == FocusPolicy.BACKGROUND_MESSAGE_ONLY:
                self._backend.post_key(info.hwnd, enter_spec, down=True)
                self._backend.post_key(info.hwnd, enter_spec, down=False)
            else:
                self._backend.send_key(enter_spec, down=True)
                self._backend.send_key(enter_spec, down=False)

        return {
            "ok": True,
            "action": "type_text",
            "window_id": info.window_id,
            "characters_typed": typed_count,
            "pressed_enter": enter_after,
            "interval_ms": interval,
            **delivery,
            "safety": budget,
        }
