"""DPI-aware coordinate and crop region transforms for window-client operations."""
from __future__ import annotations

import math
from typing import Any

from .errors import CoordinateError, ValidationError
from .models import CoordinateSpace, CropRegion, Rect

_MAX_COORD_ABS = 1_000_000.0
_MAX_DPI_SCALE = 32.0


def parse_coordinate_space(value: object) -> CoordinateSpace:
    if value is None:
        return CoordinateSpace.CLIENT_PX
    if not isinstance(value, str):
        raise ValidationError(f"'coordinate_space' must be a string, got {type(value).__name__}")
    try:
        return CoordinateSpace(value.strip().lower())
    except ValueError as exc:
        valid = ", ".join(item.value for item in CoordinateSpace)
        raise ValidationError(
            f"Invalid coordinate_space '{value}'. Valid options: {valid}"
        ) from exc


def _require_finite_number(value: object, name: str) -> float:
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        raise CoordinateError(f"'{name}' must be a finite number, got {type(value).__name__}")
    try:
        num = float(value)
    except (OverflowError, ValueError) as exc:
        raise CoordinateError(f"'{name}' numeric value overflows supported coordinate range") from exc
    if not math.isfinite(num):
        raise CoordinateError(f"'{name}' must be finite, got {value!r}")
    if abs(num) > _MAX_COORD_ABS:
        raise CoordinateError(
            f"'{name}' magnitude exceeds maximum allowed coordinate bound ({int(_MAX_COORD_ABS)})",
            details={"field": name, "max_abs": _MAX_COORD_ABS},
        )
    return num


def _scale_to_int(value: float, factor: float, name: str) -> int:
    scaled = value * factor
    if not math.isfinite(scaled) or abs(scaled) > _MAX_COORD_ABS * _MAX_DPI_SCALE:
        raise CoordinateError(f"Scaled coordinate for '{name}' overflows supported range")
    return int(round(scaled))


def resolve_client_point(
    x: object,
    y: object,
    *,
    client_width: int,
    client_height: int,
    dpi_scale: float,
    coordinate_space: CoordinateSpace = CoordinateSpace.CLIENT_PX,
) -> tuple[int, int]:
    """Convert client coordinates (px, logical px, or normalized) into physical client pixels."""
    if client_width <= 0 or client_height <= 0:
        raise CoordinateError(
            f"Target window client area is empty ({client_width}x{client_height})"
        )
    if dpi_scale <= 0 or not math.isfinite(dpi_scale) or dpi_scale > _MAX_DPI_SCALE:
        raise CoordinateError(f"Invalid DPI scale {dpi_scale!r}")

    nx = _require_finite_number(x, "x")
    ny = _require_finite_number(y, "y")

    if coordinate_space == CoordinateSpace.NORMALIZED:
        if not (0.0 <= nx <= 1.0) or not (0.0 <= ny <= 1.0):
            raise CoordinateError(
                f"Normalized coordinates must be within [0.0, 1.0], got ({nx}, {ny})",
                details={"x": nx, "y": ny, "coordinate_space": coordinate_space.value},
            )
        cx = _scale_to_int(nx, float(client_width - 1), "x")
        cy = _scale_to_int(ny, float(client_height - 1), "y")
        return cx, cy

    if coordinate_space == CoordinateSpace.LOGICAL_PX:
        if nx < 0 or ny < 0:
            raise CoordinateError(
                f"Logical client coordinates must be non-negative, got ({nx}, {ny})"
            )
        cx = _scale_to_int(nx, dpi_scale, "x")
        cy = _scale_to_int(ny, dpi_scale, "y")
    else:
        if nx < 0 or ny < 0:
            raise CoordinateError(
                f"Client pixel coordinates must be non-negative, got ({nx}, {ny})"
            )
        cx = int(round(nx))
        cy = int(round(ny))

    if cx < 0 or cx >= client_width or cy < 0 or cy >= client_height:
        raise CoordinateError(
            f"Resolved client point ({cx}, {cy}) is outside client bounds {client_width}x{client_height}",
            details={
                "resolved": {"x": cx, "y": cy},
                "client_size": {"width": client_width, "height": client_height},
                "coordinate_space": coordinate_space.value,
                "dpi_scale": dpi_scale,
            },
        )
    return cx, cy


def resolve_crop_region(
    region: dict[str, Any],
    *,
    client_width: int,
    client_height: int,
    dpi_scale: float,
    coordinate_space: CoordinateSpace = CoordinateSpace.CLIENT_PX,
) -> CropRegion:
    """Validate and resolve a screenshot crop box in physical client pixels."""
    if not isinstance(region, dict):
        raise CoordinateError("'region' must be an object with x, y, width, height")
    if client_width <= 0 or client_height <= 0:
        raise CoordinateError(f"Target window client area is empty ({client_width}x{client_height})")
    if dpi_scale <= 0 or not math.isfinite(dpi_scale) or dpi_scale > _MAX_DPI_SCALE:
        raise CoordinateError(f"Invalid DPI scale {dpi_scale!r}")

    allowed_fields = {"x", "y", "width", "height"}
    extra_fields = sorted(set(region.keys()) - allowed_fields)
    if extra_fields:
        raise CoordinateError(
            f"Unexpected key(s) in 'region': {', '.join(extra_fields)}",
            details={"unknown_fields": extra_fields},
        )
    for field in ("x", "y", "width", "height"):
        if field not in region:
            raise CoordinateError(f"'region.{field}' is required")

    rx = _require_finite_number(region["x"], "region.x")
    ry = _require_finite_number(region["y"], "region.y")
    rw = _require_finite_number(region["width"], "region.width")
    rh = _require_finite_number(region["height"], "region.height")

    if coordinate_space == CoordinateSpace.NORMALIZED:
        if rx < 0.0 or ry < 0.0 or rw <= 0.0 or rh <= 0.0:
            raise CoordinateError(
                f"Normalized region requires x>=0, y>=0, width>0, height>0; got {region}"
            )
        if rx + rw > 1.0 + 1e-9 or ry + rh > 1.0 + 1e-9:
            raise CoordinateError(
                f"Normalized region exceeds [0.0, 1.0] bounds: x+width={rx + rw}, y+height={ry + rh}"
            )
        px = _scale_to_int(rx, float(client_width), "region.x")
        py = _scale_to_int(ry, float(client_height), "region.y")
        pw = _scale_to_int(rw, float(client_width), "region.width")
        ph = _scale_to_int(rh, float(client_height), "region.height")
        if px + pw > client_width and rx + rw <= 1.0 + 1e-9:
            pw = client_width - px
        if py + ph > client_height and ry + rh <= 1.0 + 1e-9:
            ph = client_height - py
    elif coordinate_space == CoordinateSpace.LOGICAL_PX:
        if rx < 0 or ry < 0 or rw <= 0 or rh <= 0:
            raise CoordinateError(
                f"Logical region requires x>=0, y>=0, width>0, height>0; got {region}"
            )
        px = _scale_to_int(rx, dpi_scale, "region.x")
        py = _scale_to_int(ry, dpi_scale, "region.y")
        pw = _scale_to_int(rw, dpi_scale, "region.width")
        ph = _scale_to_int(rh, dpi_scale, "region.height")
    else:
        if rx < 0 or ry < 0 or rw <= 0 or rh <= 0:
            raise CoordinateError(
                f"Pixel region requires x>=0, y>=0, width>0, height>0; got {region}"
            )
        px = int(round(rx))
        py = int(round(ry))
        pw = int(round(rw))
        ph = int(round(rh))

    if pw <= 0 or ph <= 0:
        raise CoordinateError(f"Resolved crop region has non-positive size ({pw}x{ph})")
    if px < 0 or py < 0 or px + pw > client_width or py + ph > client_height:
        raise CoordinateError(
            f"Resolved crop region ({px}, {py}, {pw}x{ph}) exceeds client bounds {client_width}x{client_height}",
            details={
                "resolved": {"x": px, "y": py, "width": pw, "height": ph},
                "client_size": {"width": client_width, "height": client_height},
            },
        )
    return CropRegion(x=px, y=py, width=pw, height=ph)


def client_to_screen(cx: int, cy: int, client_rect: Rect) -> tuple[int, int]:
    """Translate physical client coordinates to physical virtual-screen coordinates."""
    return client_rect.left + cx, client_rect.top + cy


def screen_to_virtual_desktop_abs(sx: int, sy: int, virtual_screen: Rect) -> tuple[int, int]:
    """Map physical screen coordinates to 0..65535 SendInput VIRTUALDESK units."""
    width = max(1, virtual_screen.width)
    height = max(1, virtual_screen.height)
    denom_x = max(1, width - 1)
    denom_y = max(1, height - 1)
    vx = int(round(((sx - virtual_screen.left) * 65535) / denom_x))
    vy = int(round(((sy - virtual_screen.top) * 65535) / denom_y))
    return max(0, min(65535, vx)), max(0, min(65535, vy))
