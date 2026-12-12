"""Pure-ctypes window-scoped Windows Graphics Capture (WGC) fallback.

Captures strictly the target HWND's own DWM compositor surface via
IGraphicsCaptureItemInterop::CreateForWindow and Direct3D11 staging readback,
validating actual frame ContentSize and balancing WinRT RoInitialize/RoUninitialize.
Never reads the shared desktop device context.
"""
from __future__ import annotations

import ctypes
from ctypes import wintypes
import os
import time
import uuid

from .models import Rect


class _GUID(ctypes.Structure):
    _fields_ = [
        ("Data1", wintypes.DWORD),
        ("Data2", wintypes.WORD),
        ("Data3", wintypes.WORD),
        ("Data4", ctypes.c_ubyte * 8),
    ]

    @classmethod
    def from_str(cls, text: str) -> "_GUID":
        u = uuid.UUID(text)
        return cls(u.time_low, u.time_mid, u.time_hi_version, (ctypes.c_ubyte * 8)(*u.bytes[8:]))


class _SIZE_INT32(ctypes.Structure):
    _fields_ = [("Width", ctypes.c_int32), ("Height", ctypes.c_int32)]


class _D3D11_TEXTURE2D_DESC(ctypes.Structure):
    _fields_ = [
        ("Width", wintypes.UINT),
        ("Height", wintypes.UINT),
        ("MipLevels", wintypes.UINT),
        ("ArraySize", wintypes.UINT),
        ("Format", wintypes.UINT),
        ("SampleDesc_Count", wintypes.UINT),
        ("SampleDesc_Quality", wintypes.UINT),
        ("Usage", wintypes.UINT),
        ("BindFlags", wintypes.UINT),
        ("CPUAccessFlags", wintypes.UINT),
        ("MiscFlags", wintypes.UINT),
    ]


class _D3D11_MAPPED_SUBRESOURCE(ctypes.Structure):
    _fields_ = [
        ("pData", ctypes.c_void_p),
        ("RowPitch", wintypes.UINT),
        ("DepthPitch", wintypes.UINT),
    ]


# Verified against Windows 10/11 SDK winrt/windows.graphics.capture.h
_IID_IDXGIDevice = _GUID.from_str("54EC77FA-1377-44E6-8C32-88FD5F44C84C")
_IID_IDirect3DDevice = _GUID.from_str("A37624AB-8D5F-4650-9D3E-9EAE3D9BC670")
_IID_IGraphicsCaptureSessionStatics = _GUID.from_str("2224A540-5974-49AA-B232-0882536F4CB5")
_IID_IGraphicsCaptureItemInterop = _GUID.from_str("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")
_IID_IGraphicsCaptureItem = _GUID.from_str("79C3F95B-31F7-4EC2-A464-632EF5D30760")
_IID_IDirect3D11CaptureFramePoolStatics2 = _GUID.from_str("589B103F-6BBC-5DF5-A991-02E28B3B66D5")
_IID_IDirect3DDxgiInterfaceAccess = _GUID.from_str("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")
_IID_ID3D11Texture2D = _GUID.from_str("6F15AAF2-D208-4E89-9AB4-489535D34F9C")
_IID_IClosable = _GUID.from_str("30D5A829-7FA4-4026-83BB-D75BAE4EA99E")
_IID_IGCS2 = _GUID.from_str("2C39AE40-7D2E-5044-804E-8B6799D4CF9E")
_IID_IGCS3 = _GUID.from_str("F2CDD966-22AE-5EA1-9596-3A289344C3BE")

_RPC_E_CHANGED_MODE = -2147417850  # 0x80010106 (signed 32-bit HRESULT)
_DXGI_FORMAT_B8G8R8A8_UNORM = 87


def validate_wgc_crop_rect(
    *,
    tex_width: int,
    tex_height: int,
    content_width: int,
    content_height: int,
    row_pitch: int,
    frame_rect: Rect,
    client_rect: Rect,
) -> tuple[int, int, int, int] | None:
    """Validate WGC frame ContentSize vs staging texture & client geometry; return (ox, oy, cw, ch) or None.

    Prevents reading undefined padding pixels outside IDirect3D11CaptureFrame::ContentSize when a
    window shrinks or resizes relative to the pool texture allocation.
    """
    cw, ch = client_rect.width, client_rect.height
    if cw <= 0 or ch <= 0:
        return None
    if tex_width <= 0 or tex_height <= 0:
        return None
    if content_width <= 0 or content_height <= 0:
        return None
    if content_width > tex_width or content_height > tex_height:
        return None
    if row_pitch < tex_width * 4:
        return None

    ox = client_rect.left - frame_rect.left
    oy = client_rect.top - frame_rect.top
    # Framed window capture: ContentSize must match the visual frame extent and enclose client crop.
    if (
        content_width == frame_rect.width
        and content_height == frame_rect.height
        and ox >= 0
        and oy >= 0
        and ox + cw <= content_width
        and oy + ch <= content_height
    ):
        return ox, oy, cw, ch
    # Client-only/borderless capture where ContentSize equals exact client dimensions.
    if content_width == cw and content_height == ch:
        return 0, 0, cw, ch
    return None


def _vcall(ptr: ctypes.c_void_p, slot: int, restype, *argtypes):
    vtbl = ctypes.cast(ptr, ctypes.POINTER(ctypes.c_void_p))[0]
    fn_ptr = ctypes.cast(vtbl, ctypes.POINTER(ctypes.c_void_p))[slot]
    return ctypes.WINFUNCTYPE(restype, ctypes.c_void_p, *argtypes)(fn_ptr)


def _release(ptr: ctypes.c_void_p | None) -> None:
    if ptr is not None and ptr.value:
        try:
            _vcall(ptr, 2, wintypes.ULONG)(ptr)
        except OSError:
            pass
        ptr.value = None


def _qi(ptr: ctypes.c_void_p, iid: _GUID) -> ctypes.c_void_p | None:
    out = ctypes.c_void_p()
    hr = _vcall(ptr, 0, ctypes.c_long, ctypes.POINTER(_GUID), ctypes.POINTER(ctypes.c_void_p))(
        ptr, ctypes.byref(iid), ctypes.byref(out)
    )
    return out if hr == 0 and out.value else None


def _close_winrt(ptr: ctypes.c_void_p | None) -> None:
    if ptr is None or not ptr.value:
        return
    closable = _qi(ptr, _IID_IClosable)
    if closable is not None:
        try:
            _vcall(closable, 6, ctypes.c_long)(closable)
        finally:
            _release(closable)


def _init_winrt() -> tuple[ctypes.WinDLL, ctypes.WinDLL, bool] | None:
    """Initialize WinRT MTA on the calling thread and return (combase, d3d11, must_uninitialize)."""
    if os.name != "nt":
        return None
    try:
        combase = ctypes.WinDLL("combase", use_last_error=True)
        d3d11 = ctypes.WinDLL("d3d11", use_last_error=True)
    except OSError:
        return None

    combase.RoInitialize.argtypes = [ctypes.c_int]
    combase.RoInitialize.restype = ctypes.c_long
    combase.RoUninitialize.argtypes = []
    combase.RoUninitialize.restype = None
    combase.WindowsCreateString.argtypes = [wintypes.LPCWSTR, wintypes.UINT, ctypes.POINTER(ctypes.c_void_p)]
    combase.WindowsCreateString.restype = ctypes.c_long
    combase.WindowsDeleteString.argtypes = [ctypes.c_void_p]
    combase.WindowsDeleteString.restype = ctypes.c_long
    combase.RoGetActivationFactory.argtypes = [
        ctypes.c_void_p, ctypes.POINTER(_GUID), ctypes.POINTER(ctypes.c_void_p)
    ]
    combase.RoGetActivationFactory.restype = ctypes.c_long

    d3d11.D3D11CreateDevice.argtypes = [
        ctypes.c_void_p, ctypes.c_int, ctypes.c_void_p, wintypes.UINT, ctypes.c_void_p,
        wintypes.UINT, wintypes.UINT, ctypes.POINTER(ctypes.c_void_p), ctypes.c_void_p,
        ctypes.POINTER(ctypes.c_void_p),
    ]
    d3d11.D3D11CreateDevice.restype = ctypes.c_long
    d3d11.CreateDirect3D11DeviceFromDXGIDevice.argtypes = [
        ctypes.c_void_p, ctypes.POINTER(ctypes.c_void_p)
    ]
    d3d11.CreateDirect3D11DeviceFromDXGIDevice.restype = ctypes.c_long

    # RO_INIT_MULTITHREADED = 1. Per MSDN, balance both S_OK (0) and S_FALSE (1) with RoUninitialize().
    hr = int(combase.RoInitialize(1))
    if hr in (0, 1):
        return combase, d3d11, True
    if hr == _RPC_E_CHANGED_MODE:
        return combase, d3d11, False
    return None


def _get_factory(combase: ctypes.WinDLL, class_name: str, iid: _GUID) -> ctypes.c_void_p | None:
    hs = ctypes.c_void_p()
    if combase.WindowsCreateString(class_name, len(class_name), ctypes.byref(hs)) != 0:
        return None
    try:
        out = ctypes.c_void_p()
        hr = combase.RoGetActivationFactory(hs, ctypes.byref(iid), ctypes.byref(out))
        return out if hr == 0 and out.value else None
    finally:
        combase.WindowsDeleteString(hs)


def is_wgc_supported() -> bool:
    """Return True if Windows.Graphics.Capture is supported on this OS."""
    libs = _init_winrt()
    if libs is None:
        return False
    combase, _, must_uninit = libs
    statics = None
    try:
        statics = _get_factory(
            combase, "Windows.Graphics.Capture.GraphicsCaptureSession", _IID_IGraphicsCaptureSessionStatics
        )
        if statics is None:
            return False
        supported = ctypes.c_ubyte(0)
        hr = _vcall(statics, 6, ctypes.c_long, ctypes.POINTER(ctypes.c_ubyte))(
            statics, ctypes.byref(supported)
        )
        return hr == 0 and bool(supported.value)
    except OSError:
        return False
    finally:
        _release(statics)
        if must_uninit:
            combase.RoUninitialize()


def capture_window_wgc(
    hwnd: int,
    *,
    frame_rect: Rect,
    client_rect: Rect,
    timeout_seconds: float = 0.6,
) -> bytes | None:
    """Capture window-scoped BGRA client pixels via Windows.Graphics.Capture, or None if unavailable."""
    cw, ch = client_rect.width, client_rect.height
    if cw <= 0 or ch <= 0:
        return None
    libs = _init_winrt()
    if libs is None:
        return None
    combase, d3d11, must_uninit = libs

    dev = ctypes.c_void_p()
    ctx = ctypes.c_void_p()
    dxgi_dev = insp = winrt_dev = item_interop = item = pool_statics = pool = session = None
    frame = surface = access = tex = staging = None

    try:
        # D3D_DRIVER_TYPE_HARDWARE=1, fallback D3D_DRIVER_TYPE_WARP=5; D3D11_CREATE_DEVICE_BGRA_SUPPORT=0x20
        created_d3d = False
        for driver_type in (1, 5):
            if (
                d3d11.D3D11CreateDevice(
                    None, driver_type, None, 0x20, None, 0, 7, ctypes.byref(dev), None, ctypes.byref(ctx)
                )
                == 0
                and dev.value
                and ctx.value
            ):
                created_d3d = True
                break
        if not created_d3d:
            return None
        dxgi_dev = _qi(dev, _IID_IDXGIDevice)
        if dxgi_dev is None:
            return None
        insp = ctypes.c_void_p()
        if d3d11.CreateDirect3D11DeviceFromDXGIDevice(dxgi_dev, ctypes.byref(insp)) != 0:
            return None
        winrt_dev = _qi(insp, _IID_IDirect3DDevice)
        if winrt_dev is None:
            return None

        item_interop = _get_factory(
            combase, "Windows.Graphics.Capture.GraphicsCaptureItem", _IID_IGraphicsCaptureItemInterop
        )
        if item_interop is None:
            return None
        item = ctypes.c_void_p()
        hr = _vcall(
            item_interop, 3, ctypes.c_long, wintypes.HWND, ctypes.POINTER(_GUID), ctypes.POINTER(ctypes.c_void_p)
        )(item_interop, hwnd, ctypes.byref(_IID_IGraphicsCaptureItem), ctypes.byref(item))
        if hr != 0 or not item.value:
            return None

        sz = _SIZE_INT32()
        if _vcall(item, 7, ctypes.c_long, ctypes.POINTER(_SIZE_INT32))(item, ctypes.byref(sz)) != 0:
            return None
        if sz.Width <= 0 or sz.Height <= 0:
            return None

        pool_statics = _get_factory(
            combase, "Windows.Graphics.Capture.Direct3D11CaptureFramePool", _IID_IDirect3D11CaptureFramePoolStatics2
        )
        if pool_statics is None:
            return None
        pool = ctypes.c_void_p()
        sz_packed = (sz.Width & 0xFFFFFFFF) | ((sz.Height & 0xFFFFFFFF) << 32)
        hr = _vcall(
            pool_statics,
            6,
            ctypes.c_long,
            ctypes.c_void_p,
            ctypes.c_int32,
            ctypes.c_int32,
            ctypes.c_uint64,
            ctypes.POINTER(ctypes.c_void_p),
        )(pool_statics, winrt_dev, _DXGI_FORMAT_B8G8R8A8_UNORM, 1, sz_packed, ctypes.byref(pool))
        if hr != 0 or not pool.value:
            return None

        session = ctypes.c_void_p()
        if _vcall(pool, 10, ctypes.c_long, ctypes.c_void_p, ctypes.POINTER(ctypes.c_void_p))(
            pool, item, ctypes.byref(session)
        ) != 0 or not session.value:
            return None

        # Disable cursor capture when supported; respect OS consent for optional border hiding.
        for iid in (_IID_IGCS2, _IID_IGCS3):
            iface = _qi(session, iid)
            if iface is not None:
                try:
                    # Slot 7 = put_IsCursorCaptureEnabled / put_IsBorderRequired; OS E_ACCESSDENIED is respected.
                    _vcall(iface, 7, ctypes.c_long, ctypes.c_ubyte)(iface, 0)
                finally:
                    _release(iface)

        if _vcall(session, 6, ctypes.c_long)(session) != 0:
            return None

        frame = ctypes.c_void_p()
        deadline = time.monotonic() + max(0.05, timeout_seconds)
        while time.monotonic() < deadline:
            hr = _vcall(pool, 7, ctypes.c_long, ctypes.POINTER(ctypes.c_void_p))(pool, ctypes.byref(frame))
            if hr == 0 and frame.value:
                break
            time.sleep(0.015)
        if not frame.value:
            return None

        # Read IDirect3D11CaptureFrame::get_ContentSize (vtable slot 8) to bound valid content pixels!
        content_size = _SIZE_INT32()
        if _vcall(frame, 8, ctypes.c_long, ctypes.POINTER(_SIZE_INT32))(frame, ctypes.byref(content_size)) != 0:
            return None

        surface = ctypes.c_void_p()
        if _vcall(frame, 6, ctypes.c_long, ctypes.POINTER(ctypes.c_void_p))(frame, ctypes.byref(surface)) != 0:
            return None
        access = _qi(surface, _IID_IDirect3DDxgiInterfaceAccess)
        if access is None:
            return None
        tex = ctypes.c_void_p()
        if _vcall(access, 3, ctypes.c_long, ctypes.POINTER(_GUID), ctypes.POINTER(ctypes.c_void_p))(
            access, ctypes.byref(_IID_ID3D11Texture2D), ctypes.byref(tex)
        ) != 0 or not tex.value:
            return None

        desc = _D3D11_TEXTURE2D_DESC()
        _vcall(tex, 10, None, ctypes.POINTER(_D3D11_TEXTURE2D_DESC))(tex, ctypes.byref(desc))
        if desc.Width <= 0 or desc.Height <= 0 or desc.Format != _DXGI_FORMAT_B8G8R8A8_UNORM:
            return None

        sdesc = _D3D11_TEXTURE2D_DESC(
            desc.Width, desc.Height, 1, 1, desc.Format, 1, 0,
            3,       # D3D11_USAGE_STAGING
            0,       # BindFlags
            0x20000, # D3D11_CPU_ACCESS_READ
            0,
        )
        staging = ctypes.c_void_p()
        if _vcall(
            dev,
            5,
            ctypes.c_long,
            ctypes.POINTER(_D3D11_TEXTURE2D_DESC),
            ctypes.c_void_p,
            ctypes.POINTER(ctypes.c_void_p),
        )(dev, ctypes.byref(sdesc), None, ctypes.byref(staging)) != 0 or not staging.value:
            return None

        _vcall(ctx, 47, None, ctypes.c_void_p, ctypes.c_void_p)(ctx, staging, tex)
        mapped = _D3D11_MAPPED_SUBRESOURCE()
        if _vcall(
            ctx,
            14,
            ctypes.c_long,
            ctypes.c_void_p,
            wintypes.UINT,
            wintypes.UINT,
            wintypes.UINT,
            ctypes.POINTER(_D3D11_MAPPED_SUBRESOURCE),
        )(ctx, staging, 0, 1, 0, ctypes.byref(mapped)) != 0 or not mapped.pData:
            return None

        try:
            validated = validate_wgc_crop_rect(
                tex_width=int(desc.Width),
                tex_height=int(desc.Height),
                content_width=int(content_size.Width),
                content_height=int(content_size.Height),
                row_pitch=int(mapped.RowPitch),
                frame_rect=frame_rect,
                client_rect=client_rect,
            )
            if validated is None:
                return None
            ox, oy, crop_w, crop_h = validated
            row_bytes = crop_w * 4
            out = bytearray(row_bytes * crop_h)
            for row in range(crop_h):
                src_addr = mapped.pData + (oy + row) * mapped.RowPitch + ox * 4
                chunk = ctypes.string_at(src_addr, row_bytes)
                out[row * row_bytes : (row + 1) * row_bytes] = chunk
            return bytes(out)
        finally:
            _vcall(ctx, 15, None, ctypes.c_void_p, wintypes.UINT)(ctx, staging, 0)
    except OSError:
        return None
    finally:
        _release(staging)
        _release(tex)
        _release(access)
        _release(surface)
        _close_winrt(frame)
        _release(frame)
        _close_winrt(session)
        _release(session)
        _close_winrt(pool)
        _release(pool)
        _release(pool_statics)
        _release(item)
        _release(item_interop)
        _release(winrt_dev)
        _release(insp)
        _release(dxgi_dev)
        _release(ctx)
        _release(dev)
        if must_uninit:
            combase.RoUninitialize()
