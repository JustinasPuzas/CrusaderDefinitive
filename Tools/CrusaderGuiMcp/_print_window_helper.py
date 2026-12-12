"""Isolated, terminable PrintWindow helper subprocess for CrusaderGuiMcp.

Runs headless (launched with CREATE_NO_WINDOW) and speaks a minimal length-prefixed
binary protocol over stdin/stdout so the parent MCP server can immediately kill and
reclaim threads + GDI objects if a target window stalls inside PrintWindow.
"""
from __future__ import annotations

import ctypes
from ctypes import wintypes
import os
import struct
import sys

_REQ_STRUCT = struct.Struct("<QIII")  # hwnd, width, height, flags
_RESP_HDR = struct.Struct("<BI")  # ok (0/1), payload_length
_MAX_DIM = 16384
_MAX_BYTES = 256 * 1024 * 1024
_BI_RGB = 0
_DIB_RGB_COLORS = 0
_DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = ctypes.c_void_p(-4)


class _BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [
        ("biSize", wintypes.DWORD),
        ("biWidth", wintypes.LONG),
        ("biHeight", wintypes.LONG),
        ("biPlanes", wintypes.WORD),
        ("biBitCount", wintypes.WORD),
        ("biCompression", wintypes.DWORD),
        ("biSizeImage", wintypes.DWORD),
        ("biXPelsPerMeter", wintypes.LONG),
        ("biYPelsPerMeter", wintypes.LONG),
        ("biClrUsed", wintypes.DWORD),
        ("biClrImportant", wintypes.DWORD),
    ]


class _RGBQUAD(ctypes.Structure):
    _fields_ = [
        ("rgbBlue", ctypes.c_ubyte),
        ("rgbGreen", ctypes.c_ubyte),
        ("rgbRed", ctypes.c_ubyte),
        ("rgbReserved", ctypes.c_ubyte),
    ]


class _BITMAPINFO(ctypes.Structure):
    _fields_ = [
        ("bmiHeader", _BITMAPINFOHEADER),
        ("bmiColors", _RGBQUAD * 1),
    ]


def _read_exact(stream, size: int) -> bytes:
    chunks: list[bytes] = []
    remaining = size
    while remaining > 0:
        part = stream.read(remaining)
        if not part:
            return b""
        chunks.append(part)
        remaining -= len(part)
    return b"".join(chunks)


def _capture_once(user32, gdi32, hwnd: int, width: int, height: int, flags: int) -> bytes | None:
    if hwnd <= 0 or width <= 0 or height <= 0 or width > _MAX_DIM or height > _MAX_DIM:
        return None
    byte_count = width * height * 4
    if byte_count > _MAX_BYTES:
        return None

    screen_dc = user32.GetDC(0)
    if not screen_dc:
        return None
    mem_dc = None
    hbitmap = None
    try:
        mem_dc = gdi32.CreateCompatibleDC(screen_dc)
        if not mem_dc:
            return None
        hbitmap = gdi32.CreateCompatibleBitmap(screen_dc, width, height)
        if not hbitmap:
            return None
        old_obj = gdi32.SelectObject(mem_dc, hbitmap)
        try:
            ok = bool(user32.PrintWindow(hwnd, mem_dc, flags))
        finally:
            gdi32.SelectObject(mem_dc, old_obj)
        if not ok:
            return None

        bmi = _BITMAPINFO()
        bmi.bmiHeader.biSize = ctypes.sizeof(_BITMAPINFOHEADER)
        bmi.bmiHeader.biWidth = width
        bmi.bmiHeader.biHeight = -height
        bmi.bmiHeader.biPlanes = 1
        bmi.bmiHeader.biBitCount = 32
        bmi.bmiHeader.biCompression = _BI_RGB

        buf = (ctypes.c_ubyte * byte_count)()
        lines = gdi32.GetDIBits(mem_dc, hbitmap, 0, height, buf, ctypes.byref(bmi), _DIB_RGB_COLORS)
        if lines != height:
            return None
        return bytes(buf)
    finally:
        if hbitmap:
            gdi32.DeleteObject(hbitmap)
        if mem_dc:
            gdi32.DeleteDC(mem_dc)
        user32.ReleaseDC(0, screen_dc)


def main() -> int:
    if os.name != "nt":
        return 1
    user32 = ctypes.WinDLL("user32", use_last_error=True)
    gdi32 = ctypes.WinDLL("gdi32", use_last_error=True)

    if hasattr(user32, "SetProcessDpiAwarenessContext"):
        user32.SetProcessDpiAwarenessContext.argtypes = [ctypes.c_void_p]
        user32.SetProcessDpiAwarenessContext.restype = wintypes.BOOL
        user32.SetProcessDpiAwarenessContext(_DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2)

    user32.GetDC.argtypes = [wintypes.HWND]
    user32.GetDC.restype = wintypes.HDC
    user32.ReleaseDC.argtypes = [wintypes.HWND, wintypes.HDC]
    user32.ReleaseDC.restype = ctypes.c_int
    user32.PrintWindow.argtypes = [wintypes.HWND, wintypes.HDC, wintypes.UINT]
    user32.PrintWindow.restype = wintypes.BOOL

    gdi32.CreateCompatibleDC.argtypes = [wintypes.HDC]
    gdi32.CreateCompatibleDC.restype = wintypes.HDC
    gdi32.CreateCompatibleBitmap.argtypes = [wintypes.HDC, ctypes.c_int, ctypes.c_int]
    gdi32.CreateCompatibleBitmap.restype = wintypes.HBITMAP
    gdi32.SelectObject.argtypes = [wintypes.HDC, wintypes.HGDIOBJ]
    gdi32.SelectObject.restype = wintypes.HGDIOBJ
    gdi32.GetDIBits.argtypes = [
        wintypes.HDC,
        wintypes.HBITMAP,
        wintypes.UINT,
        wintypes.UINT,
        ctypes.c_void_p,
        ctypes.POINTER(_BITMAPINFO),
        wintypes.UINT,
    ]
    gdi32.GetDIBits.restype = ctypes.c_int
    gdi32.DeleteObject.argtypes = [wintypes.HGDIOBJ]
    gdi32.DeleteObject.restype = wintypes.BOOL
    gdi32.DeleteDC.argtypes = [wintypes.HDC]
    gdi32.DeleteDC.restype = wintypes.BOOL

    stdin = sys.stdin.buffer
    stdout = sys.stdout.buffer

    while True:
        req = _read_exact(stdin, _REQ_STRUCT.size)
        if not req:
            return 0
        hwnd, width, height, flags = _REQ_STRUCT.unpack(req)
        data = _capture_once(user32, gdi32, int(hwnd), int(width), int(height), int(flags))
        if data is None:
            stdout.write(_RESP_HDR.pack(0, 0))
        else:
            stdout.write(_RESP_HDR.pack(1, len(data)))
            stdout.write(data)
        stdout.flush()


if __name__ == "__main__":
    raise SystemExit(main())
