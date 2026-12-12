"""Zero-dependency pure-Python PNG encoder, cropper, and verifier for BGRA/RGB buffers."""
from __future__ import annotations

import struct
from typing import Any
import zlib

from .errors import CaptureError, CoordinateError
from .models import CropRegion

PNG_SIGNATURE = b"\x89PNG\r\n\x1a\n"


def bgra_to_rgb(bgra: bytes, width: int, height: int) -> bytes:
    """Convert top-down 32-bit BGRX/BGRA pixels into packed 24-bit RGB bytes."""
    if width <= 0 or height <= 0:
        raise CaptureError(f"Invalid image dimensions {width}x{height}")
    expected = width * height * 4
    if len(bgra) != expected:
        raise CaptureError(
            f"BGRA buffer size mismatch: expected {expected} bytes for {width}x{height}, got {len(bgra)}"
        )
    rgb = bytearray(width * height * 3)
    rgb[0::3] = bgra[2::4]
    rgb[1::3] = bgra[1::4]
    rgb[2::3] = bgra[0::4]
    return bytes(rgb)


def crop_rgb(rgb: bytes, width: int, height: int, region: CropRegion) -> bytes:
    """Crop a packed 24-bit RGB buffer to the given pixel CropRegion."""
    if width <= 0 or height <= 0:
        raise CaptureError(f"Invalid source image dimensions {width}x{height}")
    expected = width * height * 3
    if len(rgb) != expected:
        raise CaptureError(
            f"RGB buffer size mismatch: expected {expected} bytes for {width}x{height}, got {len(rgb)}"
        )
    if (
        region.x < 0
        or region.y < 0
        or region.width <= 0
        or region.height <= 0
        or region.x + region.width > width
        or region.y + region.height > height
    ):
        raise CoordinateError(
            f"Crop region {region.to_dict()} is out of bounds for {width}x{height} image"
        )
    src_stride = width * 3
    row_start = region.x * 3
    row_len = region.width * 3
    mv = memoryview(rgb)
    rows = [
        mv[row * src_stride + row_start : row * src_stride + row_start + row_len]
        for row in range(region.y, region.y + region.height)
    ]
    return b"".join(rows)


def is_blank_black_rgb(rgb: bytes) -> bool:
    """Return True if every RGB byte in the frame is zero (typical blank Direct3D PrintWindow result)."""
    return bool(rgb) and rgb.count(0) == len(rgb)


def _png_chunk(chunk_type: bytes, data: bytes) -> bytes:
    crc = zlib.crc32(chunk_type)
    crc = zlib.crc32(data, crc) & 0xFFFFFFFF
    return struct.pack(">I", len(data)) + chunk_type + data + struct.pack(">I", crc)


def encode_png_rgb(rgb: bytes, width: int, height: int, *, compression_level: int = 6) -> bytes:
    """Encode packed 24-bit RGB pixels into a standard lossless PNG byte string."""
    if width <= 0 or height <= 0:
        raise CaptureError(f"Invalid PNG dimensions {width}x{height}")
    expected = width * height * 3
    if len(rgb) != expected:
        raise CaptureError(
            f"RGB buffer size mismatch: expected {expected} bytes for {width}x{height}, got {len(rgb)}"
        )

    ihdr = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    stride = width * 3
    mv = memoryview(rgb)
    # Prepend filter type 0 (None) to each scanline.
    scanlines = bytearray((stride + 1) * height)
    dst = 0
    for row in range(height):
        scanlines[dst] = 0
        start = row * stride
        scanlines[dst + 1 : dst + 1 + stride] = mv[start : start + stride]
        dst += stride + 1

    compressed = zlib.compress(scanlines, level=compression_level)
    return (
        PNG_SIGNATURE
        + _png_chunk(b"IHDR", ihdr)
        + _png_chunk(b"IDAT", compressed)
        + _png_chunk(b"IEND", b"")
    )


def inspect_png(data: bytes) -> dict[str, Any]:
    """Verify PNG signature, chunk CRCs, and decode basic IHDR metadata + raw RGB payload."""
    if len(data) < 33 or not data.startswith(PNG_SIGNATURE):
        raise CaptureError("Invalid PNG signature")

    pos = len(PNG_SIGNATURE)
    width = height = bit_depth = color_type = 0
    idat_parts: list[bytes] = []
    saw_ihdr = False
    saw_iend = False

    while pos + 12 <= len(data):
        length = struct.unpack(">I", data[pos : pos + 4])[0]
        chunk_type = data[pos + 4 : pos + 8]
        chunk_end = pos + 8 + length
        if chunk_end + 4 > len(data):
            raise CaptureError(f"Truncated PNG chunk {chunk_type!r}")
        payload = data[pos + 8 : chunk_end]
        expected_crc = struct.unpack(">I", data[chunk_end : chunk_end + 4])[0]
        actual_crc = zlib.crc32(payload, zlib.crc32(chunk_type)) & 0xFFFFFFFF
        if actual_crc != expected_crc:
            raise CaptureError(f"CRC mismatch in PNG chunk {chunk_type!r}")
        pos = chunk_end + 4

        if chunk_type == b"IHDR":
            if length != 13:
                raise CaptureError("Invalid IHDR chunk length")
            width, height, bit_depth, color_type, _, _, _ = struct.unpack(">IIBBBBB", payload)
            saw_ihdr = True
        elif chunk_type == b"IDAT":
            idat_parts.append(payload)
        elif chunk_type == b"IEND":
            saw_iend = True
            break

    if not saw_ihdr or not saw_iend:
        raise CaptureError("PNG missing required IHDR or IEND chunk")

    return {
        "width": width,
        "height": height,
        "bit_depth": bit_depth,
        "color_type": color_type,
        "idat_bytes": sum(len(part) for part in idat_parts),
    }


def decode_png_rgb(data: bytes) -> tuple[int, int, bytes]:
    """Decode an uncompressed/filter-0 24-bit RGB PNG generated by encode_png_rgb."""
    meta = inspect_png(data)
    if meta["bit_depth"] != 8 or meta["color_type"] != 2:
        raise CaptureError("decode_png_rgb only supports 8-bit RGB (color_type=2) PNGs")

    pos = len(PNG_SIGNATURE)
    idat_parts: list[bytes] = []
    while pos + 12 <= len(data):
        length = struct.unpack(">I", data[pos : pos + 4])[0]
        chunk_type = data[pos + 4 : pos + 8]
        payload = data[pos + 8 : pos + 8 + length]
        pos += 12 + length
        if chunk_type == b"IDAT":
            idat_parts.append(payload)
        elif chunk_type == b"IEND":
            break

    raw = zlib.decompress(b"".join(idat_parts))
    width, height = meta["width"], meta["height"]
    stride = width * 3
    if len(raw) != (stride + 1) * height:
        raise CaptureError("Decompressed PNG scanline length mismatch")
    rgb = bytearray(stride * height)
    for row in range(height):
        src = row * (stride + 1)
        if raw[src] != 0:
            raise CaptureError(f"Unsupported PNG filter type {raw[src]} on row {row}")
        rgb[row * stride : (row + 1) * stride] = raw[src + 1 : src + 1 + stride]
    return width, height, bytes(rgb)
