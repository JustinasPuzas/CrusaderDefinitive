"""Enable, park and restore Crusader mods in their native game locations."""
import builtins
from contextlib import contextmanager, ExitStack
import configparser
import ctypes
from ctypes import wintypes
import hashlib
import io
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import types
import uuid
import zipfile

_ORIGINAL_SUBPROCESS_RUN = subprocess.run
_ORIGINAL_OS_ENVIRON = os.environ

from packages import LIBRARY, RETIRED_LORDS, frontier_lords, check_overlap, library, lord_folder, package

from Mods.CaptainDuel import setup as captain
from Mods.LargeMaps.editor_plugin import compile_plugin
from Shared.bepinex import get_loader
from Shared import game as shared_game
from Shared.game import GAME_NAME, NATIVE_SHA256, ROOT, default_profile, find_game


STORE = ".crusader-mod-loader"
GAME_EXE = GAME_NAME + ".exe"
DATA = GAME_NAME + "_Data"
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
MAX_MIGRATION_BACKUPS = 5
MIGRATION_COMPLETED = ".completed"
MAX_PROVENANCE_FILE_BYTES = 256 * 1024
MAX_PROVENANCE_HASHES = 64
MIGRATION_ID_RE = re.compile(r"^[0-9a-f]{32}$")
SHA256_RE = re.compile(r"^[0-9a-f]{64}$")
ACTIVE_CONTROLLER_PREFIX = ("bepinex", "plugins", "captainduel")
PARKED_CONTROLLER_PREFIX = (STORE.casefold(), "disabled", "captain", "bepinex", "plugins", "captainduel")
COMPILED_CONTROLLER_FILES = frozenset({"captainduel.dll", "captainpeer.exe"})
# Immutable release digests for static Frontier controller assets (both clean LF
# Git blobs and clean CRLF Windows checkouts as archived by build_releases.py).
VERIFIED_STOCK_CONTROLLER_HASHES = {
    "adviser.py": frozenset({
        "1f62facba36156cf412f81c5d044cefd9e39b0c31e8b278ea1dca09032de4ece",  # LF
        "476281e15b3d48c6c492941b74e92c3cbd9dc287d8d95c6d4eac8e558e5ad037",  # CRLF
    }),
    "replay.html": frozenset({
        "b00b80fd0a5012d21faa6a805a77c7f444637b48f091e0c40046f86ea349ede3",  # LF
        "bca080717cb647e56922de1508054cc0bbd0446dc5fba932d078bc0cbff9426e",  # CRLF
    }),
}
# Immutable canonical-LF source-manifest digests for locally compiled Frontier binaries
# (covers Mods/CaptainDuel/setup.py, Shared/game.py, and every compiled .cs input).
# csc.exe embeds per-build MVID/timestamps, so output provenance is recorded only when
# all shipped sources, static assets, and Crusader DE 2.8.2 Managed references verify.
VERIFIED_CONTROLLER_SOURCE_MANIFESTS = {
    "captainduel.dll": frozenset({
        "ca0088f1167a15f0788e87fcad40cfb5aa86f60b94dd1a8ab7aec89df1bd4bd7",
    }),
    "captainpeer.exe": frozenset({
        "caec0187b08f1e1be4d6594e88366bab0b6b71efc52f9636203cec36d3b56036",
    }),
}
# Immutable Windows Crusader DE 2.8.2 Managed assembly references read by Mods/CaptainDuel/setup.py.
VERIFIED_MANAGED_REFERENCE_HASHES = {
    "Assembly-CSharp.dll": "bc8b6a395f01d48557db413600c8dd8d1fdfd3abdf97bfbbb68a3c56b04fd789",
    "UnityEngine.CoreModule.dll": "e468e19789d608b41e2c7fe4f367c7082fece7d1883f568e75870f6c5384cc86",
    "Noesis.NoesisGUI.dll": "98476d3ca84ae0f2dcfbaddcc64b01a1f65474bd44402673fd6856d1b5347648",
    "UnityEngine.dll": "6abba25864b843149b594c7831dbf5eb7afe87c55d5112a4739ca4da09b91280",
    "UnityEngine.IMGUIModule.dll": "efd1dc3aeea94bf0be394ab0f6d91bd2846109eff84dedbd22ad6751f0633de2",
    "UnityEngine.InputLegacyModule.dll": "5fa47c9e66e38a575d0ad43fec2318975a8484acf36d2c6a6a3b9069da16cec7",
    "com.rlabrecque.steamworks.net.dll": "71123ab0b6b8e8489a39ce16bfa3d7498b40904e0b43d7cb5369fe40b6552596",
}
# Immutable BepInEx 5.4.23.4 runtime reference assemblies compiled into CaptainDuel.dll.
VERIFIED_RUNTIME_REFERENCE_HASHES = {
    "BepInEx.dll": "a64ac503266928d4a939821fba912b0510ba4af50a9649072f0c408146abad63",
    "0Harmony.dll": "1a21cc03424fc82c3dd1346905d16494536b9595ae4162228d99fb7c285c1031",
}
CSC_RSP_MAX_BYTES = 64 * 1024
MAX_TOOLCHAIN_FILE_BYTES = 64 * 1024 * 1024
CSC_RSP_REF_RE = re.compile(r"^/r:([A-Za-z][A-Za-z0-9_.]*\.[Dd][Ll]{2})$")
BLOCKED_COMPILER_ENV_VARS = frozenset({
    "LIB",
    "DEVPATH",
    "COR_ENABLE_PROFILING",
    "COR_PROFILER",
    "COR_PROFILER_PATH",
    "COR_PROFILER_PATH_32",
    "COR_PROFILER_PATH_64",
    "DOTNET_STARTUP_HOOKS",
    "DOTNET_ADDITIONAL_DEPS",
})
BLOCKED_COMPILER_ENV_PREFIXES = ("COMPLUS_",)

TH32CS_SNAPPROCESS = 0x00000002
PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
STILL_ACTIVE = 259
ERROR_NO_MORE_FILES = 18
ERROR_INVALID_PARAMETER = 87
ERROR_INSUFFICIENT_BUFFER = 122
INVALID_HANDLE_VALUE = ctypes.c_void_p(-1).value
MAX_PROCESS_PATH = 32768
GENERIC_READ = 0x80000000
FILE_SHARE_READ = 0x00000001
OPEN_EXISTING = 3
FILE_ATTRIBUTE_DIRECTORY = 0x00000010
FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400
FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000
FILE_NOTIFY_CHANGE_ALL = 0x00000001 | 0x00000002 | 0x00000004 | 0x00000008 | 0x00000010 | 0x00000040
WAIT_TIMEOUT = 0x00000102
WTD_UI_NONE = 2
WTD_REVOKE_NONE = 0
WTD_CHOICE_FILE = 1
WTD_CHOICE_CATALOG = 2
WTD_STATEACTION_VERIFY = 1
WTD_STATEACTION_CLOSE = 2
WTD_CACHE_ONLY_URL_RETRIEVAL = 0x00001000
CERT_CHAIN_POLICY_MICROSOFT_ROOT = ctypes.c_void_p(7)


class PROCESSENTRY32W(ctypes.Structure):
    _fields_ = [
        ("dwSize", wintypes.DWORD),
        ("cntUsage", wintypes.DWORD),
        ("th32ProcessID", wintypes.DWORD),
        ("th32DefaultHeapID", ctypes.c_size_t),
        ("th32ModuleID", wintypes.DWORD),
        ("cntThreads", wintypes.DWORD),
        ("th32ParentProcessID", wintypes.DWORD),
        ("pcPriClassBase", wintypes.LONG),
        ("dwFlags", wintypes.DWORD),
        ("szExeFile", wintypes.WCHAR * 260),
    ]


class _GUID(ctypes.Structure):
    _fields_ = [
        ("Data1", wintypes.DWORD),
        ("Data2", wintypes.WORD),
        ("Data3", wintypes.WORD),
        ("Data4", ctypes.c_ubyte * 8),
    ]


class _BY_HANDLE_FILE_INFORMATION(ctypes.Structure):
    _fields_ = [
        ("dwFileAttributes", wintypes.DWORD),
        ("ftCreationTime", wintypes.FILETIME),
        ("ftLastAccessTime", wintypes.FILETIME),
        ("ftLastWriteTime", wintypes.FILETIME),
        ("dwVolumeSerialNumber", wintypes.DWORD),
        ("nFileSizeHigh", wintypes.DWORD),
        ("nFileSizeLow", wintypes.DWORD),
        ("nNumberOfLinks", wintypes.DWORD),
        ("nFileIndexHigh", wintypes.DWORD),
        ("nFileIndexLow", wintypes.DWORD),
    ]


class _CATALOG_INFO(ctypes.Structure):
    _fields_ = [
        ("cbStruct", wintypes.DWORD),
        ("wszCatalogFile", wintypes.WCHAR * 260),
    ]


class _WINTRUST_FILE_INFO(ctypes.Structure):
    _fields_ = [
        ("cbStruct", wintypes.DWORD),
        ("pcwszFilePath", wintypes.LPCWSTR),
        ("hFile", wintypes.HANDLE),
        ("pgKnownSubject", ctypes.POINTER(_GUID)),
    ]


class _WINTRUST_CATALOG_INFO(ctypes.Structure):
    _fields_ = [
        ("cbStruct", wintypes.DWORD),
        ("dwCatalogVersion", wintypes.DWORD),
        ("pcwszCatalogFilePath", wintypes.LPCWSTR),
        ("pcwszMemberTag", wintypes.LPCWSTR),
        ("pcwszMemberFilePath", wintypes.LPCWSTR),
        ("hMemberFile", wintypes.HANDLE),
        ("pbCalculatedFileHash", ctypes.POINTER(ctypes.c_ubyte)),
        ("cbCalculatedFileHash", wintypes.DWORD),
        ("pcCatalogContext", ctypes.c_void_p),
        ("hCatAdmin", wintypes.HANDLE),
    ]


class _WINTRUST_DATA_UNION(ctypes.Union):
    _fields_ = [
        ("pFile", ctypes.POINTER(_WINTRUST_FILE_INFO)),
        ("pCatalog", ctypes.POINTER(_WINTRUST_CATALOG_INFO)),
    ]


class _WINTRUST_DATA(ctypes.Structure):
    _fields_ = [
        ("cbStruct", wintypes.DWORD),
        ("pPolicyCallbackData", ctypes.c_void_p),
        ("pSIPClientData", ctypes.c_void_p),
        ("dwUIChoice", wintypes.DWORD),
        ("fdwRevocationChecks", wintypes.DWORD),
        ("dwUnionChoice", wintypes.DWORD),
        ("u", _WINTRUST_DATA_UNION),
        ("dwStateAction", wintypes.DWORD),
        ("hWVTStateData", wintypes.HANDLE),
        ("pwszURLReference", wintypes.LPCWSTR),
        ("dwProvFlags", wintypes.DWORD),
        ("dwUIContext", wintypes.DWORD),
        ("pSignatureSettings", ctypes.c_void_p),
    ]


class _CRYPT_PROVIDER_SGNR(ctypes.Structure):
    _fields_ = [
        ("cbStruct", wintypes.DWORD),
        ("sftVerifyAsOf", wintypes.FILETIME),
        ("csCertChain", wintypes.DWORD),
        ("pasCertChain", ctypes.c_void_p),
        ("dwSignerType", wintypes.DWORD),
        ("psSigner", ctypes.c_void_p),
        ("dwError", wintypes.DWORD),
        ("csCounterSigners", wintypes.DWORD),
        ("pasCounterSigners", ctypes.c_void_p),
        ("pChainContext", ctypes.c_void_p),
    ]


class _CERT_CHAIN_POLICY_PARA(ctypes.Structure):
    _fields_ = [
        ("cbSize", wintypes.DWORD),
        ("dwFlags", wintypes.DWORD),
        ("pvExtraPolicyPara", ctypes.c_void_p),
    ]


class _CERT_CHAIN_POLICY_STATUS(ctypes.Structure):
    _fields_ = [
        ("cbSize", wintypes.DWORD),
        ("dwError", wintypes.DWORD),
        ("lChainIndex", wintypes.LONG),
        ("lElementIndex", wintypes.LONG),
        ("pvExtraPolicyStatus", ctypes.c_void_p),
    ]


_WINTRUST_ACTION_GENERIC_VERIFY_V2 = _GUID(
    0x00AAC56B, 0xCD44, 0x11D0,
    (ctypes.c_ubyte * 8)(0x8C, 0xC2, 0x00, 0xC0, 0x4F, 0xC2, 0x95, 0xEE),
)
_DRIVER_ACTION_VERIFY = _GUID(
    0xF750E6C3, 0x38EE, 0x11D1,
    (ctypes.c_ubyte * 8)(0x85, 0xE5, 0x00, 0xC0, 0x4F, 0xC2, 0x95, 0xEE),
)


def file_version(path):
    """Read the Windows file version resource without loading the plugin."""
    api = ctypes.windll.version
    size = api.GetFileVersionInfoSizeW(str(path), None)
    if not size:
        return (0, 0, 0, 0)
    data = ctypes.create_string_buffer(size)
    block = ctypes.POINTER(ctypes.c_uint32)()
    length = ctypes.c_uint()
    if (not api.GetFileVersionInfoW(str(path), 0, size, data)
            or not api.VerQueryValueW(data, "\\", ctypes.byref(block), ctypes.byref(length))
            or length.value < 16 or block[0] != 0xFEEF04BD):
        return (0, 0, 0, 0)
    major_minor, build_revision = block[2], block[3]
    return major_minor >> 16, major_minor & 0xffff, build_revision >> 16, build_revision & 0xffff


@contextmanager
def exclusive(profile):
    """Serialize managers that share the same Windows player's custom lords."""
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    create = kernel.CreateMutexW
    create.argtypes = [ctypes.c_void_p, ctypes.c_bool, ctypes.c_wchar_p]
    create.restype = ctypes.c_void_p
    token = hashlib.sha256(str(profile).casefold().encode()).hexdigest()
    handle = create(None, False, "Local\\CrusaderModLoader-" + token)
    if not handle:
        raise ctypes.WinError(ctypes.get_last_error())
    exists = ctypes.get_last_error() == 183
    try:
        if exists:
            raise ValueError("Another mod operation is in progress. Try again when it finishes.")
        yield
    finally:
        kernel.CloseHandle(ctypes.c_void_p(handle))


def import_mod(source, folder=LIBRARY):
    source = Path(source).resolve(strict=True)
    folder.mkdir(parents=True, exist_ok=True)
    target = folder / source.name
    with tempfile.TemporaryDirectory(dir=folder) as tmp:
        staged = Path(tmp) / source.name
        shutil.copyfile(source, staged)
        mod = package(staged)
        others, _ = library(folder)
        if target.exists() and target.read_bytes() == staged.read_bytes():
            for item in others:
                if item.key == mod.key:
                    return item.key
        check_overlap(mod, others)
        if target.exists():
            raise FileExistsError("A package with this filename already exists in Mods.")
        staged.rename(target)
    return mod.key


def check_game(game):
    if not (game / GAME_EXE).is_file() or not (game / DATA / "Managed/Assembly-CSharp.dll").is_file():
        raise ValueError("Select the installation folder containing " + GAME_EXE + ".")


def _kernel32_process_api():
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.CreateToolhelp32Snapshot.argtypes = [wintypes.DWORD, wintypes.DWORD]
    kernel.CreateToolhelp32Snapshot.restype = wintypes.HANDLE
    kernel.Process32FirstW.argtypes = [wintypes.HANDLE, ctypes.POINTER(PROCESSENTRY32W)]
    kernel.Process32FirstW.restype = wintypes.BOOL
    kernel.Process32NextW.argtypes = [wintypes.HANDLE, ctypes.POINTER(PROCESSENTRY32W)]
    kernel.Process32NextW.restype = wintypes.BOOL
    kernel.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
    kernel.OpenProcess.restype = wintypes.HANDLE
    kernel.QueryFullProcessImageNameW.argtypes = [
        wintypes.HANDLE, wintypes.DWORD, wintypes.LPWSTR, ctypes.POINTER(wintypes.DWORD),
    ]
    kernel.QueryFullProcessImageNameW.restype = wintypes.BOOL
    kernel.GetExitCodeProcess.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.DWORD)]
    kernel.GetExitCodeProcess.restype = wintypes.BOOL
    kernel.CloseHandle.argtypes = [wintypes.HANDLE]
    kernel.CloseHandle.restype = wintypes.BOOL
    return kernel


def _normalize_win32_path(raw):
    if raw.startswith("\\\\?\\UNC\\"):
        return "\\\\" + raw[8:]
    if raw.startswith("\\\\?\\"):
        return raw[4:]
    return raw


def _query_process_image_path(kernel, pid):
    """Return Path for running PID, False if PID already exited, or None if path is inaccessible."""
    handle = kernel.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
    if not handle:
        if ctypes.get_last_error() == ERROR_INVALID_PARAMETER:
            return False
        return None
    try:
        size = 1024
        while True:
            buf = ctypes.create_unicode_buffer(size)
            length = wintypes.DWORD(size)
            if kernel.QueryFullProcessImageNameW(handle, 0, buf, ctypes.byref(length)):
                return Path(_normalize_win32_path(buf.value))
            err = ctypes.get_last_error()
            if err == ERROR_INSUFFICIENT_BUFFER and size < MAX_PROCESS_PATH:
                size = min(size * 2, MAX_PROCESS_PATH)
                continue
            exit_code = wintypes.DWORD(0)
            if kernel.GetExitCodeProcess(handle, ctypes.byref(exit_code)) and exit_code.value != STILL_ACTIVE:
                return False
            return None
    finally:
        kernel.CloseHandle(handle)


def running_process_paths(exe_name=GAME_EXE):
    """Enumerate running processes matching exe_name using native Win32 APIs (zero console flash)."""
    kernel = _kernel32_process_api()
    snapshot = kernel.CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0)
    if not snapshot or snapshot == INVALID_HANDLE_VALUE:
        raise ctypes.WinError(ctypes.get_last_error())
    paths = []
    target = exe_name.casefold()
    try:
        entry = PROCESSENTRY32W()
        entry.dwSize = ctypes.sizeof(PROCESSENTRY32W)
        if not kernel.Process32FirstW(snapshot, ctypes.byref(entry)):
            err = ctypes.get_last_error()
            if err == ERROR_NO_MORE_FILES:
                return paths
            raise ctypes.WinError(err)
        while True:
            if entry.szExeFile.casefold() == target:
                image = _query_process_image_path(kernel, entry.th32ProcessID)
                if image is not False:
                    paths.append(image)
            entry.dwSize = ctypes.sizeof(PROCESSENTRY32W)
            if not kernel.Process32NextW(snapshot, ctypes.byref(entry)):
                err = ctypes.get_last_error()
                if err == ERROR_NO_MORE_FILES:
                    break
                raise ctypes.WinError(err)
    finally:
        kernel.CloseHandle(snapshot)
    return paths


def _same_executable_path(first, second):
    try:
        left = os.path.normcase(os.path.realpath(first))
        right = os.path.normcase(os.path.realpath(second))
    except OSError:
        left = os.path.normcase(os.path.abspath(first))
        right = os.path.normcase(os.path.abspath(second))
    return left == right


def require_closed(game):
    # Filter by executable path so a separate test installation can be managed independently.
    expected = Path(game) / GAME_EXE
    for image in running_process_paths(GAME_EXE):
        if image is None or _same_executable_path(image, expected):
            raise ValueError("Close Crusader, then try again. The game loads mods at startup.")


def is_reparse_point(path):
    try:
        st = os.lstat(path)
    except OSError:
        return False
    return bool(getattr(st, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT) or os.path.islink(path)


class _DuplicateJsonKeyError(ValueError):
    pass


def _reject_duplicate_json_keys(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise _DuplicateJsonKeyError("Duplicate JSON key.")
        result[key] = value
    return result


def _loads_strict_json(raw_bytes):
    return json.loads(raw_bytes, object_pairs_hook=_reject_duplicate_json_keys)


def _stock_lord_manifests():
    """Return verified immutable (filename_cf, sha256) manifests per retired lord from the pinned Six Keeps release."""
    import steam_scenarios

    retired_cf = {name.casefold() for name in RETIRED_LORDS}
    bundle = steam_scenarios.BUNDLE
    try:
        if not bundle.is_file() or is_reparse_point(bundle):
            return {}
        payload = bundle.read_bytes()
        if hashlib.sha256(payload).hexdigest() != steam_scenarios.RELEASE:
            return {}
        with zipfile.ZipFile(io.BytesIO(payload)) as archive:
            infos = archive.infolist()
            raw_names = [info.filename for info in infos]
            if len(raw_names) != len(set(raw_names)):
                return {}
            file_members = {info.filename for info in infos if not info.is_dir()}
            if "manifest.json" not in file_members:
                return {}
            raw_manifest = _loads_strict_json(archive.read("manifest.json"))
            if not isinstance(raw_manifest, dict):
                return {}
            grouped = {}
            seen_names = {}
            manifest_retired = set()
            for member, digest in raw_manifest.items():
                if not isinstance(member, str) or not isinstance(digest, str) or not SHA256_RE.fullmatch(digest):
                    return {}
                if member not in file_members:
                    return {}
                parts = member.split("/")
                if len(parts) >= 3 and parts[0].casefold() == "profile" and parts[1].casefold() == "customlords":
                    lord_cf = parts[2].casefold()
                    if lord_cf in retired_cf:
                        if len(parts) != 4 or parts[0] != "profile" or parts[1] != "CustomLords" or not parts[2] or not parts[3]:
                            return {}
                        file_cf = parts[3].casefold()
                        lord_seen = seen_names.setdefault(lord_cf, set())
                        if file_cf in lord_seen:
                            return {}
                        lord_seen.add(file_cf)
                        manifest_retired.add(member)
                        grouped.setdefault(lord_cf, set()).add((file_cf, digest))
            archive_retired = set()
            for member in file_members:
                parts = member.split("/")
                if len(parts) >= 3 and parts[0].casefold() == "profile" and parts[1].casefold() == "customlords":
                    if parts[2].casefold() in retired_cf:
                        archive_retired.add(member)
            if archive_retired != manifest_retired:
                return {}
            for member in manifest_retired:
                if hashlib.sha256(archive.read(member)).hexdigest() != raw_manifest[member]:
                    return {}
    except (OSError, KeyError, ValueError, RecursionError, zipfile.BadZipFile):
        return {}
    return {lord_cf: {frozenset(entries)} for lord_cf, entries in grouped.items() if entries}


def _read_file_strict(path):
    """Return raw bytes for a regular non-reparse file, or None if missing, linked, or unreadable."""
    try:
        if is_reparse_point(path) or not path.is_file() or path.resolve() != path:
            return None
        return path.read_bytes()
    except OSError:
        return None


def _file_sha256_strict(path, *, normalize_eol=False):
    """Return SHA-256 hex for a regular non-reparse file, or None if missing, linked, or unreadable."""
    data = _read_file_strict(path)
    if data is None:
        return None
    if normalize_eol:
        data = data.replace(b"\r\n", b"\n")
    return hashlib.sha256(data).hexdigest()


def _const_signature(value):
    if isinstance(value, types.CodeType):
        return (types.CodeType, _code_signature(value))
    if isinstance(value, tuple):
        return (tuple, tuple(_const_signature(item) for item in value))
    if isinstance(value, frozenset):
        return (frozenset, frozenset(_const_signature(item) for item in value))
    return (type(value), value)


def _code_signature(code):
    return (
        code.co_argcount,
        code.co_posonlyargcount,
        code.co_kwonlyargcount,
        code.co_nlocals,
        code.co_flags,
        code.co_code,
        tuple(_const_signature(item) for item in code.co_consts),
        code.co_names,
        code.co_varnames,
        code.co_freevars,
        code.co_cellvars,
    )


def _find_compiled_function_code(source_bytes, func_name):
    module_code = compile(
        source_bytes.replace(b"\r\n", b"\n"),
        "<verify>",
        "exec",
        optimize=sys.flags.optimize,
    )
    matches = [
        item for item in module_code.co_consts
        if isinstance(item, types.CodeType) and item.co_name == func_name
    ]
    return matches[0] if len(matches) == 1 else None


def _has_standard_builtins(namespace):
    ns_builtins = namespace.get("__builtins__")
    return ns_builtins is builtins or ns_builtins is builtins.__dict__


def _loaded_builder_matches_verified(setup_bytes, game_py_bytes):
    """Verify the in-memory captain/shared_game builder functions and globals match the verified source bytes."""
    try:
        expected_build = _find_compiled_function_code(setup_bytes, "build")
        expected_api_sources = _find_compiled_function_code(game_py_bytes, "api_sources")
        expected_framework_dir = _find_compiled_function_code(game_py_bytes, "framework_dir")
        if expected_build is None or expected_api_sources is None or expected_framework_dir is None:
            return False

        build_fn = captain.build
        api_fn = shared_game.api_sources
        fw_fn = shared_game.framework_dir
        if not (isinstance(build_fn, types.FunctionType)
                and isinstance(api_fn, types.FunctionType)
                and isinstance(fw_fn, types.FunctionType)):
            return False

        captain_ns = captain.__dict__
        game_ns = shared_game.__dict__
        if (build_fn.__globals__ is not captain_ns
                or api_fn.__globals__ is not game_ns
                or fw_fn.__globals__ is not game_ns):
            return False
        if not (_has_standard_builtins(captain_ns) and _has_standard_builtins(game_ns)):
            return False
        if (build_fn.__closure__ is not None or build_fn.__defaults__ is not None or build_fn.__kwdefaults__ is not None
                or api_fn.__closure__ is not None or api_fn.__defaults__ is not None
                or api_fn.__kwdefaults__ != {"offline": False, "online": False, "steam": False}
                or fw_fn.__closure__ is not None or fw_fn.__defaults__ is not None or fw_fn.__kwdefaults__ is not None):
            return False

        if (_code_signature(build_fn.__code__) != _code_signature(expected_build)
                or _code_signature(api_fn.__code__) != _code_signature(expected_api_sources)
                or _code_signature(fw_fn.__code__) != _code_signature(expected_framework_dir)):
            return False

        if "str" in captain_ns or "sorted" in game_ns:
            return False
        if (captain_ns.get("framework_dir") is not fw_fn
                or captain_ns.get("api_sources") is not api_fn
                or captain_ns.get("subprocess") is not subprocess
                or subprocess.run is not _ORIGINAL_SUBPROCESS_RUN
                or not isinstance(subprocess.run, types.FunctionType)
                or subprocess.run.__module__ != "subprocess"
                or subprocess.run.__qualname__ != "run"
                or game_ns.get("Path") is not Path
                or game_ns.get("os") is not os
                or os.environ is not _ORIGINAL_OS_ENVIRON):
            return False

        managed = captain_ns.get("MANAGED")
        if type(managed) is not list or managed != ["Assembly-CSharp", "UnityEngine.CoreModule", "Noesis.NoesisGUI"]:
            return False

        expected_root = ROOT.resolve()
        expected_here = (ROOT / "Mods/CaptainDuel").resolve()
        path_type = type(expected_root)
        captain_root = captain_ns.get("ROOT")
        captain_here = captain_ns.get("HERE")
        captain_plugin = captain_ns.get("PLUGIN")
        game_root = game_ns.get("ROOT")
        if not (type(captain_root) is path_type and captain_root.resolve() == expected_root
                and type(captain_here) is path_type and captain_here.resolve() == expected_here
                and type(captain_plugin) is path_type and captain_plugin == Path("BepInEx/plugins/CaptainDuel")
                and type(game_root) is path_type and game_root.resolve() == expected_root):
            return False
    except (OSError, SyntaxError, ValueError, TypeError):
        return False
    return True


def _controller_source_files(name_cf):
    """Return the exact input files compiled into each Frontier controller binary by Mods/CaptainDuel/setup.py.

    Mods/CaptainDuel/setup.py and Shared/game.py are themselves hashed in the manifest
    and verified against the loaded in-memory builder functions before provenance is recorded.
    """
    here = ROOT / "Mods/CaptainDuel"
    build_meta = [here / "setup.py", ROOT / "Shared/game.py"]
    shared_duel = [here / n for n in ("DuelWire.cs", "DuelState.cs", "TeamMatch.cs", "SkirmishRoster.cs", "LobbyFrames.cs")]
    if name_cf == "captainduel.dll":
        return (
            build_meta
            + [here / n for n in (
                "Host.cs", "LocalAutosave.cs", "TeamGame.cs", "TeamMenu.cs",
                "TeamLeaderPicker.cs", "PickerSeats.cs", "PrivateLobby.cs",
                "SteamCaptain.cs", "SteamOrders.cs",
            )]
            + shared_game.api_sources(online=True, steam=True)
            + shared_duel
        )
    if name_cf == "captainpeer.exe":
        captain_cs = [ROOT / "Mods/PlayerSkirmish" / (n + ".cs") for n in (
            "Captain", "Commands", "Orders", "Strategy", "Castle", "WarRoom",
            "Allies", "AllyDefenses", "Frontier", "FrontierEconomy", "FrontierEstate",
            "FrontierSettlement", "FrontierWorkforce", "CopperRecruitPlacementTrace",
            "FrontierRecruitPlacement", "FrontierSupport", "FrontierSiege",
            "FrontierCastleDefense", "FrontierTowerBattery", "FrontierGateApproach",
            "FrontierMoat", "FrontierWallWidth", "FrontierCastleLayers",
            "FrontierResourcePerimeter", "FrontierWorkerGates", "FrontierShields",
            "FrontierCavalry", "FrontierRecording", "FrontierTacticalRecording",
            "ReplayEconomy", "FrontierFormation", "SteamReplay",
        )]
        return (
            build_meta
            + [here / "Peer.cs"]
            + shared_game.api_sources(online=True)
            + captain_cs
            + [ROOT / "Mods/MarchMarshal" / n for n in ("Marshal.cs", "PeaceClock.cs")]
            + shared_duel
        )
    return None


def _controller_source_manifest_digest(name_cf, cached_bytes=None):
    """Return canonical-LF SHA-256 over all input source files for a compiled Frontier binary, or None on error."""
    paths = _controller_source_files(name_cf)
    if not paths:
        return None
    manifest = {}
    for path in paths:
        if cached_bytes is not None and path in cached_bytes:
            digest = hashlib.sha256(cached_bytes[path].replace(b"\r\n", b"\n")).hexdigest()
        else:
            digest = _file_sha256_strict(path, normalize_eol=True)
        if digest is None:
            return None
        try:
            rel = path.relative_to(ROOT).as_posix()
        except ValueError:
            rel = path.as_posix()
        manifest[rel] = digest
    raw = json.dumps(manifest, ensure_ascii=True, sort_keys=True, separators=(",", ":")).encode("ascii")
    return hashlib.sha256(raw).hexdigest()


def _win32_file_lock_api():
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.GetSystemWindowsDirectoryW.argtypes = [wintypes.LPWSTR, wintypes.UINT]
    kernel.GetSystemWindowsDirectoryW.restype = wintypes.UINT
    kernel.CreateFileW.argtypes = [
        wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p,
        wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE,
    ]
    kernel.CreateFileW.restype = wintypes.HANDLE
    kernel.GetFileInformationByHandle.argtypes = [wintypes.HANDLE, ctypes.POINTER(_BY_HANDLE_FILE_INFORMATION)]
    kernel.GetFileInformationByHandle.restype = wintypes.BOOL
    kernel.ReadFile.argtypes = [
        wintypes.HANDLE, ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD), ctypes.c_void_p,
    ]
    kernel.ReadFile.restype = wintypes.BOOL
    kernel.SetFilePointerEx.argtypes = [
        wintypes.HANDLE, ctypes.c_longlong, ctypes.POINTER(ctypes.c_longlong), wintypes.DWORD,
    ]
    kernel.SetFilePointerEx.restype = wintypes.BOOL
    kernel.FindFirstChangeNotificationW.argtypes = [wintypes.LPCWSTR, wintypes.BOOL, wintypes.DWORD]
    kernel.FindFirstChangeNotificationW.restype = wintypes.HANDLE
    kernel.FindCloseChangeNotification.argtypes = [wintypes.HANDLE]
    kernel.FindCloseChangeNotification.restype = wintypes.BOOL
    kernel.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
    kernel.WaitForSingleObject.restype = wintypes.DWORD
    kernel.CloseHandle.argtypes = [wintypes.HANDLE]
    kernel.CloseHandle.restype = wintypes.BOOL
    return kernel


def _win32_trust_apis():
    kernel = _win32_file_lock_api()

    wintrust = ctypes.WinDLL("wintrust", use_last_error=True)
    wintrust.CryptCATAdminAcquireContext2.argtypes = [
        ctypes.POINTER(wintypes.HANDLE), ctypes.POINTER(_GUID), wintypes.LPCWSTR, ctypes.c_void_p, wintypes.DWORD,
    ]
    wintrust.CryptCATAdminAcquireContext2.restype = wintypes.BOOL
    wintrust.CryptCATAdminReleaseContext.argtypes = [wintypes.HANDLE, wintypes.DWORD]
    wintrust.CryptCATAdminReleaseContext.restype = wintypes.BOOL
    wintrust.CryptCATAdminCalcHashFromFileHandle2.argtypes = [
        wintypes.HANDLE, wintypes.HANDLE, ctypes.POINTER(wintypes.DWORD), ctypes.c_void_p, wintypes.DWORD,
    ]
    wintrust.CryptCATAdminCalcHashFromFileHandle2.restype = wintypes.BOOL
    wintrust.CryptCATAdminEnumCatalogFromHash.argtypes = [
        wintypes.HANDLE, ctypes.c_void_p, wintypes.DWORD, wintypes.DWORD, ctypes.POINTER(wintypes.HANDLE),
    ]
    wintrust.CryptCATAdminEnumCatalogFromHash.restype = wintypes.HANDLE
    wintrust.CryptCATCatalogInfoFromContext.argtypes = [
        wintypes.HANDLE, ctypes.POINTER(_CATALOG_INFO), wintypes.DWORD,
    ]
    wintrust.CryptCATCatalogInfoFromContext.restype = wintypes.BOOL
    wintrust.CryptCATAdminReleaseCatalogContext.argtypes = [wintypes.HANDLE, wintypes.HANDLE, wintypes.DWORD]
    wintrust.CryptCATAdminReleaseCatalogContext.restype = wintypes.BOOL
    wintrust.WinVerifyTrust.argtypes = [wintypes.HWND, ctypes.POINTER(_GUID), ctypes.c_void_p]
    wintrust.WinVerifyTrust.restype = wintypes.LONG
    wintrust.WTHelperProvDataFromStateData.argtypes = [wintypes.HANDLE]
    wintrust.WTHelperProvDataFromStateData.restype = ctypes.c_void_p
    wintrust.WTHelperGetProvSignerFromChain.argtypes = [
        ctypes.c_void_p, wintypes.DWORD, wintypes.BOOL, wintypes.DWORD,
    ]
    wintrust.WTHelperGetProvSignerFromChain.restype = ctypes.POINTER(_CRYPT_PROVIDER_SGNR)

    crypt32 = ctypes.WinDLL("crypt32", use_last_error=True)
    crypt32.CertVerifyCertificateChainPolicy.argtypes = [
        ctypes.c_void_p, ctypes.c_void_p, ctypes.POINTER(_CERT_CHAIN_POLICY_PARA),
        ctypes.POINTER(_CERT_CHAIN_POLICY_STATUS),
    ]
    crypt32.CertVerifyCertificateChainPolicy.restype = wintypes.BOOL
    return kernel, wintrust, crypt32


def open_locked_readonly_handle(path, kernel=None):
    """Open a regular non-reparse file read-only on Windows with FILE_SHARE_READ only (blocks concurrent writes/deletes)."""
    if os.name != "nt":
        raise OSError("Windows file locking is unavailable.")
    if is_reparse_point(path):
        raise OSError("Refusing to open reparse point: " + str(path))
    if kernel is None:
        kernel = _win32_file_lock_api()
    hf = kernel.CreateFileW(
        str(path),
        GENERIC_READ,
        FILE_SHARE_READ,
        None,
        OPEN_EXISTING,
        FILE_FLAG_OPEN_REPARSE_POINT,
        None,
    )
    if not hf or hf == INVALID_HANDLE_VALUE:
        raise ctypes.WinError(ctypes.get_last_error())
    info = _BY_HANDLE_FILE_INFORMATION()
    if not kernel.GetFileInformationByHandle(hf, ctypes.byref(info)):
        err = ctypes.get_last_error()
        kernel.CloseHandle(hf)
        raise ctypes.WinError(err)
    if info.dwFileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT):
        kernel.CloseHandle(hf)
        raise OSError("Path is not a regular file: " + str(path))
    return hf, info


def open_locked_readonly_stream(path):
    """Open a regular non-reparse file read-only while blocking concurrent writes/deletes on Windows."""
    if os.name != "nt":
        return Path(path).open("rb")
    import msvcrt

    kernel = _win32_file_lock_api()
    hf, _ = open_locked_readonly_handle(path, kernel=kernel)
    try:
        fd = msvcrt.open_osfhandle(hf, os.O_RDONLY | os.O_BINARY)
    except BaseException:
        kernel.CloseHandle(hf)
        raise
    try:
        return os.fdopen(fd, "rb")
    except BaseException:
        os.close(fd)
        raise


def _read_locked_handle_bytes(kernel, hf, info, *, max_bytes=MAX_TOOLCHAIN_FILE_BYTES):
    file_size = (info.nFileSizeHigh << 32) | info.nFileSizeLow
    if file_size > max_bytes:
        return None
    chunks = []
    read_buf = ctypes.create_string_buffer(65536)
    total = 0
    nread = wintypes.DWORD(0)
    while True:
        if not kernel.ReadFile(hf, read_buf, 65536, ctypes.byref(nread), None):
            return None
        if not nread.value:
            break
        total += nread.value
        if total > max_bytes:
            return None
        chunks.append(read_buf.raw[:nread.value])
    return b"".join(chunks)


def _lock_and_read_file_strict(kernel, stack, path, *, max_bytes=MAX_TOOLCHAIN_FILE_BYTES):
    """Lock a regular non-reparse file against writes/deletes for stack's lifetime and return its exact bytes."""
    path = Path(path)
    try:
        if is_reparse_point(path) or path.resolve() != path:
            return None
        hf, info = open_locked_readonly_handle(path, kernel=kernel)
    except OSError:
        return None
    data = _read_locked_handle_bytes(kernel, hf, info, max_bytes=max_bytes)
    if data is None:
        kernel.CloseHandle(hf)
        return None
    stack.callback(kernel.CloseHandle, hf)
    return data


def _watch_directory(kernel, stack, path):
    """Open a Win32 change notification handle on path and register cleanup on stack."""
    hn = kernel.FindFirstChangeNotificationW(str(path), False, FILE_NOTIFY_CHANGE_ALL)
    if not hn or hn == INVALID_HANDLE_VALUE:
        return None
    stack.callback(kernel.FindCloseChangeNotification, hn)
    return hn


def _check_compiler_env_clean(sys_win):
    for key, value in os.environ.items():
        if not value:
            continue
        upper = key.upper()
        if upper in BLOCKED_COMPILER_ENV_VARS or upper.startswith(BLOCKED_COMPILER_ENV_PREFIXES):
            return False
    windir = os.environ.get("WINDIR")
    if not windir or not Path(windir).is_absolute() or _has_reparse_component(windir) or not _same_executable_path(windir, sys_win):
        return False
    sysroot = os.environ.get("SYSTEMROOT")
    if sysroot and (not Path(sysroot).is_absolute() or _has_reparse_component(sysroot) or not _same_executable_path(sysroot, sys_win)):
        return False
    return True


def _check_runtime_binaries(binaries):
    digests = {}
    if binaries is None:
        return digests
    for dll_name, expected_sha in VERIFIED_RUNTIME_REFERENCE_HASHES.items():
        payload = binaries.get(("game", "BepInEx/core/" + dll_name))
        if not isinstance(payload, (bytes, bytearray)):
            return None
        digest = hashlib.sha256(payload).hexdigest()
        if digest != expected_sha:
            return None
        digests["runtime:" + dll_name.casefold()] = digest
    return digests


def _system_windows_dir(kernel=None):
    """Return the authoritative OS Windows directory via Win32 GetSystemWindowsDirectoryW."""
    if os.name != "nt":
        return None
    if kernel is None:
        kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel.GetSystemWindowsDirectoryW.argtypes = [wintypes.LPWSTR, wintypes.UINT]
        kernel.GetSystemWindowsDirectoryW.restype = wintypes.UINT
    size = 1024
    while size <= MAX_PROCESS_PATH:
        buf = ctypes.create_unicode_buffer(size)
        needed = kernel.GetSystemWindowsDirectoryW(buf, size)
        if not needed:
            return None
        if needed < size:
            return Path(buf.value)
        size = min(max(size * 2, needed + 1), MAX_PROCESS_PATH)
    return None


def _has_reparse_component(path):
    """Return True if path or any ancestor is a reparse point, uses '..' segments, or cannot be stat'd."""
    raw_path = Path(path)
    if ".." in raw_path.parts:
        return True
    try:
        current = Path(os.path.abspath(raw_path))
    except OSError:
        return True
    while True:
        try:
            st = os.lstat(current)
        except OSError:
            return True
        if bool(getattr(st, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT) or os.path.islink(current):
            return True
        if current.parent == current:
            return False
        current = current.parent


def _path_exists_or_link(path):
    """Return True if path exists, is a broken symlink/reparse point, or cannot be verified absent."""
    try:
        os.lstat(path)
        return True
    except (FileNotFoundError, NotADirectoryError):
        return False
    except OSError:
        return True


def _parse_stock_csc_rsp(raw_bytes):
    """Parse <fw>/csc.rsp strictly, permitting only comments and bare '/r:<Name>.dll' framework references."""
    if not isinstance(raw_bytes, (bytes, bytearray)) or len(raw_bytes) > CSC_RSP_MAX_BYTES:
        return None
    try:
        text = bytes(raw_bytes).decode("utf-8-sig")
    except UnicodeDecodeError:
        return None
    refs = []
    seen = set()
    for line in text.splitlines():
        stripped = line.strip()
        if not stripped or stripped.startswith("#"):
            continue
        match = CSC_RSP_REF_RE.fullmatch(stripped)
        if not match:
            return None
        dll_name = match.group(1)
        key = dll_name.casefold()
        if key not in seen:
            seen.add(key)
            refs.append(dll_name)
    if "system.dll" not in seen or "system.core.dll" not in seen:
        return None
    return refs


def _verify_wvt_microsoft_root(wintrust, crypt32, wd):
    """Run WinVerifyTrust and require the signer chain to terminate in a Microsoft Root CA."""
    try:
        res = wintrust.WinVerifyTrust(None, ctypes.byref(_WINTRUST_ACTION_GENERIC_VERIFY_V2), ctypes.byref(wd))
        if res != 0 or not wd.hWVTStateData:
            return False
        prov = wintrust.WTHelperProvDataFromStateData(wd.hWVTStateData)
        if not prov:
            return False
        sgnr = wintrust.WTHelperGetProvSignerFromChain(prov, 0, False, 0)
        if not sgnr or not sgnr.contents.pChainContext:
            return False
        para = _CERT_CHAIN_POLICY_PARA(cbSize=ctypes.sizeof(_CERT_CHAIN_POLICY_PARA), dwFlags=0)
        status = _CERT_CHAIN_POLICY_STATUS(cbSize=ctypes.sizeof(_CERT_CHAIN_POLICY_STATUS))
        ok = crypt32.CertVerifyCertificateChainPolicy(
            CERT_CHAIN_POLICY_MICROSOFT_ROOT,
            sgnr.contents.pChainContext,
            ctypes.byref(para),
            ctypes.byref(status),
        )
        return bool(ok) and status.dwError == 0
    finally:
        if wd.hWVTStateData:
            wd.dwStateAction = WTD_STATEACTION_CLOSE
            wintrust.WinVerifyTrust(None, ctypes.byref(_WINTRUST_ACTION_GENERIC_VERIFY_V2), ctypes.byref(wd))


def _verify_microsoft_signed_and_hash(
    path,
    *,
    hcat,
    kernel,
    wintrust,
    crypt32,
    allow_embedded,
    max_bytes=MAX_TOOLCHAIN_FILE_BYTES,
    return_bytes=False,
    stack=None,
):
    """Hash and verify Microsoft Windows Catalog / Authenticode signature on a write-locked non-reparse handle."""
    path = Path(path)
    try:
        if is_reparse_point(path) or path.resolve() != path:
            return (None, None)
        hf, info = open_locked_readonly_handle(path, kernel=kernel)
    except OSError:
        return (None, None)
    keep_handle = False
    try:
        file_size = (info.nFileSizeHigh << 32) | info.nFileSizeLow
        if file_size > max_bytes:
            return (None, None)

        hasher = hashlib.sha256()
        chunks = [] if return_bytes else None
        read_buf = ctypes.create_string_buffer(65536)
        total = 0
        nread = wintypes.DWORD(0)
        while True:
            if not kernel.ReadFile(hf, read_buf, 65536, ctypes.byref(nread), None):
                return (None, None)
            if not nread.value:
                break
            total += nread.value
            if total > max_bytes:
                return (None, None)
            chunk = read_buf.raw[:nread.value]
            hasher.update(chunk)
            if chunks is not None:
                chunks.append(chunk)
        digest = hasher.hexdigest()
        raw_bytes = b"".join(chunks) if chunks is not None else None

        if not kernel.SetFilePointerEx(hf, 0, None, 0):
            return (None, None)

        verified = False
        hash_size = wintypes.DWORD(0)
        wintrust.CryptCATAdminCalcHashFromFileHandle2(hcat, hf, ctypes.byref(hash_size), None, 0)
        if hash_size.value > 0:
            hash_buf = (ctypes.c_ubyte * hash_size.value)()
            if wintrust.CryptCATAdminCalcHashFromFileHandle2(hcat, hf, ctypes.byref(hash_size), hash_buf, 0):
                tag = bytes(hash_buf).hex().upper()
                prev_cat = wintypes.HANDLE(0)
                current_hc = None
                try:
                    while True:
                        current_hc = None
                        hc = wintrust.CryptCATAdminEnumCatalogFromHash(
                            hcat, hash_buf, hash_size.value, 0, ctypes.byref(prev_cat),
                        )
                        if not hc:
                            break
                        current_hc = hc
                        prev_cat = wintypes.HANDLE(hc)
                        ci = _CATALOG_INFO(cbStruct=ctypes.sizeof(_CATALOG_INFO))
                        if not wintrust.CryptCATCatalogInfoFromContext(hc, ctypes.byref(ci), 0):
                            continue
                        wci = _WINTRUST_CATALOG_INFO(
                            cbStruct=ctypes.sizeof(_WINTRUST_CATALOG_INFO),
                            pcwszCatalogFilePath=ci.wszCatalogFile,
                            pcwszMemberTag=tag,
                            pcwszMemberFilePath=str(path),
                            hMemberFile=hf,
                            pbCalculatedFileHash=hash_buf,
                            cbCalculatedFileHash=hash_size.value,
                            hCatAdmin=hcat,
                        )
                        wd = _WINTRUST_DATA(
                            cbStruct=ctypes.sizeof(_WINTRUST_DATA),
                            dwUIChoice=WTD_UI_NONE,
                            fdwRevocationChecks=WTD_REVOKE_NONE,
                            dwUnionChoice=WTD_CHOICE_CATALOG,
                            dwStateAction=WTD_STATEACTION_VERIFY,
                            dwProvFlags=WTD_CACHE_ONLY_URL_RETRIEVAL,
                        )
                        wd.u.pCatalog = ctypes.pointer(wci)
                        if _verify_wvt_microsoft_root(wintrust, crypt32, wd):
                            verified = True
                            break
                finally:
                    if current_hc:
                        wintrust.CryptCATAdminReleaseCatalogContext(hcat, current_hc, 0)

        if not verified and allow_embedded:
            if not kernel.SetFilePointerEx(hf, 0, None, 0):
                return (None, None)
            wfi = _WINTRUST_FILE_INFO(
                cbStruct=ctypes.sizeof(_WINTRUST_FILE_INFO),
                pcwszFilePath=str(path),
                hFile=hf,
            )
            wd = _WINTRUST_DATA(
                cbStruct=ctypes.sizeof(_WINTRUST_DATA),
                dwUIChoice=WTD_UI_NONE,
                fdwRevocationChecks=WTD_REVOKE_NONE,
                dwUnionChoice=WTD_CHOICE_FILE,
                dwStateAction=WTD_STATEACTION_VERIFY,
                dwProvFlags=WTD_CACHE_ONLY_URL_RETRIEVAL,
            )
            wd.u.pFile = ctypes.pointer(wfi)
            verified = _verify_wvt_microsoft_root(wintrust, crypt32, wd)

        if verified:
            if stack is not None:
                stack.callback(kernel.CloseHandle, hf)
                keep_handle = True
            return (digest, raw_bytes)
        return (None, None)
    finally:
        if not keep_handle:
            kernel.CloseHandle(hf)


def _verified_compiler_toolchain(*, stack=None, watches=None, apis=None):
    """Verify the effective .NET Framework 4 csc.exe environment, response files, and Microsoft-signed toolchain."""
    if os.name != "nt":
        return None
    try:
        kernel, wintrust, crypt32 = apis if apis is not None else _win32_trust_apis()
    except OSError:
        return None

    sys_win = _system_windows_dir(kernel)
    if sys_win is None or _has_reparse_component(sys_win) or not sys_win.is_dir():
        return None
    if not _check_compiler_env_clean(sys_win):
        return None

    try:
        fw = shared_game.framework_dir()
    except (KeyError, OSError, TypeError, ValueError):
        return None
    expected_fw = sys_win / "Microsoft.NET/Framework64/v4.0.30319"
    if _has_reparse_component(fw) or not fw.is_dir() or not _same_executable_path(fw, expected_fw):
        return None
    try:
        fw_resolved = fw.resolve()
        raw_cwd = Path.cwd()
        cwd_resolved = raw_cwd.resolve()
    except OSError:
        return None

    if stack is not None and watches is not None:
        watched_dirs = []
        seen_watch = set()
        for folder in (fw_resolved, raw_cwd, cwd_resolved):
            key = os.path.normcase(str(folder))
            if key not in seen_watch:
                seen_watch.add(key)
                watched_dirs.append(folder)
        for folder in watched_dirs:
            hn = _watch_directory(kernel, stack, folder)
            if hn is None:
                return None
            watches.append(hn)

    hcat = wintypes.HANDLE()
    if not wintrust.CryptCATAdminAcquireContext2(
        ctypes.byref(hcat), ctypes.byref(_DRIVER_ACTION_VERIFY), "SHA256", None, 0,
    ):
        return None
    try:
        rsp_digest, rsp_bytes = _verify_microsoft_signed_and_hash(
            fw_resolved / "csc.rsp",
            hcat=hcat,
            kernel=kernel,
            wintrust=wintrust,
            crypt32=crypt32,
            allow_embedded=False,
            max_bytes=CSC_RSP_MAX_BYTES,
            return_bytes=True,
            stack=stack,
        )
        rsp_dlls = _parse_stock_csc_rsp(rsp_bytes) if rsp_digest is not None else None
        if rsp_digest is None or rsp_dlls is None:
            return None

        framework_dlls = []
        seen_dlls = set()
        for dll_name in ("mscorlib.dll", "System.Web.Extensions.dll", *rsp_dlls):
            key = dll_name.casefold()
            if key not in seen_dlls:
                seen_dlls.add(key)
                framework_dlls.append(dll_name)

        # csc.exe (without /noconfig) loads <cwd>\csc.rsp and searches <cwd> before <fw> for bare /r: refs.
        if not _same_executable_path(cwd_resolved, fw_resolved):
            for cwd_dir in (raw_cwd, cwd_resolved):
                if _path_exists_or_link(cwd_dir / "csc.rsp"):
                    return None
                for dll_name in framework_dlls:
                    if _path_exists_or_link(cwd_dir / dll_name):
                        return None

        digests = {
            "toolchain:cwd": os.path.normcase(str(cwd_resolved)),
            "toolchain:raw_cwd": os.path.normcase(str(raw_cwd)),
            "toolchain:fw": os.path.normcase(str(fw_resolved)),
            "toolchain:csc.rsp": rsp_digest,
        }
        for filename in ("csc.exe", *framework_dlls):
            digest, _ = _verify_microsoft_signed_and_hash(
                fw_resolved / filename,
                hcat=hcat,
                kernel=kernel,
                wintrust=wintrust,
                crypt32=crypt32,
                allow_embedded=True,
                stack=stack,
            )
            if digest is None:
                return None
            digests["toolchain:" + filename.casefold()] = digest

        config_path = fw_resolved / "csc.exe.config"
        if _path_exists_or_link(config_path):
            config_digest, _ = _verify_microsoft_signed_and_hash(
                config_path,
                hcat=hcat,
                kernel=kernel,
                wintrust=wintrust,
                crypt32=crypt32,
                allow_embedded=False,
                max_bytes=CSC_RSP_MAX_BYTES,
                stack=stack,
            )
            if config_digest is None:
                return None
            digests["toolchain:csc.exe.config"] = config_digest
        else:
            digests["toolchain:csc.exe.config"] = "absent"
        return digests
    finally:
        wintrust.CryptCATAdminReleaseContext(hcat, 0)


class _VerifiedBuildLock:
    """Holds verification state and post-build watch checks while all input files stay write-locked."""

    def __init__(self, *, kernel, digests, watches, setup_bytes, game_py_bytes, sys_win, fw_resolved, raw_cwd, cwd_resolved):
        self._kernel = kernel
        self.digests = digests
        self._watches = watches
        self._setup_bytes = setup_bytes
        self._game_py_bytes = game_py_bytes
        self._sys_win = sys_win
        self._fw_resolved = fw_resolved
        self._raw_cwd = raw_cwd
        self._cwd_resolved = cwd_resolved

    def verify_post_build(self, binaries=None):
        for hn in self._watches:
            if self._kernel.WaitForSingleObject(hn, 0) != WAIT_TIMEOUT:
                return False
        if not _loaded_builder_matches_verified(self._setup_bytes, self._game_py_bytes):
            return False
        if not _check_compiler_env_clean(self._sys_win):
            return False
        try:
            if Path.cwd() != self._raw_cwd or Path.cwd().resolve() != self._cwd_resolved:
                return False
            fw = shared_game.framework_dir()
            if _has_reparse_component(fw) or not _same_executable_path(fw, self._fw_resolved):
                return False
        except (KeyError, OSError, TypeError, ValueError):
            return False
        runtime_digests = _check_runtime_binaries(binaries)
        if runtime_digests is None:
            return False
        for key, digest in runtime_digests.items():
            if key in self.digests and self.digests[key] != digest:
                return False
        return True


def _acquire_verified_build_lock(stack, game_data, binaries):
    if os.name != "nt":
        return None
    try:
        kernel, wintrust, crypt32 = _win32_trust_apis()
    except OSError:
        return None

    sys_win = _system_windows_dir(kernel)
    if sys_win is None or _has_reparse_component(sys_win) or not sys_win.is_dir():
        return None
    if not _check_compiler_env_clean(sys_win):
        return None

    watches = []
    shared_game_dir = ROOT / "Shared/Game"
    try:
        if _has_reparse_component(shared_game_dir) or not shared_game_dir.is_dir():
            return None
        shared_game_resolved = shared_game_dir.resolve()
        raw_cwd = Path.cwd()
        cwd_resolved = raw_cwd.resolve()
    except OSError:
        return None
    hn_game_dir = _watch_directory(kernel, stack, shared_game_resolved)
    if hn_game_dir is None:
        return None
    watches.append(hn_game_dir)

    setup_path = ROOT / "Mods/CaptainDuel/setup.py"
    game_py_path = ROOT / "Shared/game.py"
    setup_bytes = _lock_and_read_file_strict(kernel, stack, setup_path)
    game_py_bytes = _lock_and_read_file_strict(kernel, stack, game_py_path)
    if setup_bytes is None or game_py_bytes is None:
        return None
    if not _loaded_builder_matches_verified(setup_bytes, game_py_bytes):
        return None

    locked_bytes = {setup_path: setup_bytes, game_py_path: game_py_bytes}
    digests = {}
    for name_cf, allowed in VERIFIED_CONTROLLER_SOURCE_MANIFESTS.items():
        if not allowed:
            return None
        paths = _controller_source_files(name_cf)
        if not paths:
            return None
        manifest = {}
        for path in paths:
            if path not in locked_bytes:
                data = _lock_and_read_file_strict(kernel, stack, path)
                if data is None:
                    return None
                locked_bytes[path] = data
            digest = hashlib.sha256(locked_bytes[path].replace(b"\r\n", b"\n")).hexdigest()
            try:
                rel = path.relative_to(ROOT).as_posix()
            except ValueError:
                rel = path.as_posix()
            manifest[rel] = digest
        raw = json.dumps(manifest, ensure_ascii=True, sort_keys=True, separators=(",", ":")).encode("ascii")
        manifest_digest = hashlib.sha256(raw).hexdigest()
        if manifest_digest not in allowed:
            return None
        digests[name_cf] = manifest_digest

    for name_cf, rel in (("adviser.py", "Mods/PlayerSkirmish/adviser.py"), ("replay.html", "Mods/PlayerSkirmish/replay.html")):
        allowed = VERIFIED_STOCK_CONTROLLER_HASHES.get(name_cf, ())
        data = _lock_and_read_file_strict(kernel, stack, ROOT / rel)
        if not allowed or data is None:
            return None
        digest = hashlib.sha256(data).hexdigest()
        if digest not in allowed:
            return None
        digests[name_cf] = digest

    managed = Path(game_data) / "Managed"
    if _has_reparse_component(managed):
        return None
    for dll_name, expected_sha in VERIFIED_MANAGED_REFERENCE_HASHES.items():
        data = _lock_and_read_file_strict(kernel, stack, managed / dll_name)
        if data is None or hashlib.sha256(data).hexdigest() != expected_sha:
            return None
        digests["managed:" + dll_name.casefold()] = expected_sha

    runtime_digests = _check_runtime_binaries(binaries)
    if runtime_digests is None:
        return None
    digests.update(runtime_digests)

    toolchain = _verified_compiler_toolchain(
        stack=stack,
        watches=watches,
        apis=(kernel, wintrust, crypt32),
    )
    if toolchain is None:
        return None
    digests.update(toolchain)
    return _VerifiedBuildLock(
        kernel=kernel,
        digests=digests,
        watches=watches,
        setup_bytes=setup_bytes,
        game_py_bytes=game_py_bytes,
        sys_win=sys_win,
        fw_resolved=Path(toolchain["toolchain:fw"]),
        raw_cwd=raw_cwd,
        cwd_resolved=cwd_resolved,
    )


@contextmanager
def _locked_verified_controller_inputs(game_data, binaries=None):
    """Hold every verified Frontier build input write-locked and watch directories across captain.build()."""
    with ExitStack() as stack:
        lock = _acquire_verified_build_lock(stack, game_data, binaries)
        if lock is None:
            stack.close()
        yield lock


def _verified_controller_release_digests(game_data, binaries=None):
    """Return pinned release digests iff loaded builder, toolchain, sources, static assets, and refs verify."""
    with _locked_verified_controller_inputs(game_data, binaries) as lock:
        if lock is None or not lock.verify_post_build(binaries):
            return None
        return dict(lock.digests)


def _provenance_path(game):
    """Return the per-install compiled-binary provenance path if no segment under STORE is a reparse point."""
    try:
        base = Path(game).resolve()
    except OSError:
        return None
    current = base
    for segment in (STORE, "installed", "captain", "provenance.json"):
        current = current / segment
        try:
            if is_reparse_point(current):
                return None
            if current.exists() and current.resolve() != current:
                return None
        except OSError:
            return None
    return current


def _parse_provenance_json(raw):
    """Strictly parse compiled-controller provenance JSON, returning None on any malformed structure."""
    if not isinstance(raw, dict):
        return None
    parsed = {}
    for key, values in raw.items():
        if not isinstance(key, str) or key not in COMPILED_CONTROLLER_FILES or not isinstance(values, list):
            return None
        clean = []
        seen = set()
        for item in values:
            if not isinstance(item, str) or not SHA256_RE.fullmatch(item):
                return None
            if item not in seen:
                seen.add(item)
                clean.append(item)
        parsed[key] = clean[-MAX_PROVENANCE_HASHES:]
    return parsed


def _load_controller_provenance(game):
    """Load validated source-verified compiled binary digests for this installation, failing closed on any error."""
    if game is None:
        return {}
    path = _provenance_path(game)
    if path is None:
        return {}
    try:
        if not path.is_file() or path.stat().st_size > MAX_PROVENANCE_FILE_BYTES:
            return {}
        raw = _loads_strict_json(path.read_bytes())
    except (OSError, ValueError, RecursionError):
        return {}
    parsed = _parse_provenance_json(raw)
    return parsed if parsed is not None else {}


def _record_controller_provenance(game, installed_hashes):
    """Atomically append source-verified compiled binary digests to this installation's provenance record."""
    updates = {
        key: value for key, value in (installed_hashes or {}).items()
        if isinstance(key, str) and key in COMPILED_CONTROLLER_FILES
        and isinstance(value, str) and SHA256_RE.fullmatch(value)
    }
    if not updates:
        return
    path = _provenance_path(game)
    if path is None:
        return
    existing = {}
    if path.exists():
        try:
            if not path.is_file() or path.stat().st_size > MAX_PROVENANCE_FILE_BYTES:
                return
            parsed = _parse_provenance_json(_loads_strict_json(path.read_bytes()))
        except (OSError, ValueError, RecursionError):
            return
        if parsed is None:
            return
        existing = parsed
    for key, digest in updates.items():
        items = [h for h in existing.get(key, []) if h != digest]
        items.append(digest)
        existing[key] = items[-MAX_PROVENANCE_HASHES:]
    path.parent.mkdir(parents=True, exist_ok=True)
    if _provenance_path(game) != path:
        return
    payload = json.dumps(existing, ensure_ascii=True, sort_keys=True, separators=(",", ":")).encode("ascii")
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as stream:
        temp = Path(stream.name)
    try:
        temp.write_bytes(payload)
        os.replace(temp, path)
    finally:
        temp.unlink(missing_ok=True)


def _verified_controller_hashes(game=None):
    """Return immutable verified release SHA-256 hashes per Frontier controller filename."""
    allowed_names = {name.casefold() for name in captain.PLUGIN_FILES}
    hashes = {name: set() for name in allowed_names}
    for source in (VERIFIED_STOCK_CONTROLLER_HASHES, _load_controller_provenance(game)):
        if not isinstance(source, dict):
            continue
        for name, values in source.items():
            if not isinstance(name, str):
                continue
            key = name.casefold()
            if key not in hashes or isinstance(values, (str, bytes)):
                continue
            try:
                for value in values:
                    if isinstance(value, str) and SHA256_RE.fullmatch(value):
                        hashes[key].add(value)
            except TypeError:
                continue
    return hashes


def _is_completed_migration(migration_dir):
    marker = migration_dir / MIGRATION_COMPLETED
    try:
        return marker.is_file() and not is_reparse_point(marker) and marker.resolve() == marker
    except OSError:
        return False


def _mark_migration_completed(game, profile, backup_id):
    if not isinstance(backup_id, str) or not MIGRATION_ID_RE.fullmatch(backup_id):
        return
    for base in (game, profile):
        migration_dir = base / STORE / "frontier-migrations" / backup_id
        try:
            if not migration_dir.is_dir() or is_reparse_point(migration_dir) or migration_dir.resolve() != migration_dir:
                continue
            marker = migration_dir / MIGRATION_COMPLETED
            if is_reparse_point(marker):
                continue
            if marker.is_file() and marker.read_bytes() == b"completed\n":
                continue
            with tempfile.NamedTemporaryFile(dir=migration_dir, delete=False) as stream:
                temp = Path(stream.name)
            try:
                temp.write_bytes(b"completed\n")
                os.replace(temp, marker)
            finally:
                temp.unlink(missing_ok=True)
        except OSError:
            pass


def _is_verified_game_migration(entry, stock_controller):
    """Return True iff every file in a completed game migration matches an exact active/parked stock controller layout."""
    walk_failed = False

    def on_error(_err):
        nonlocal walk_failed
        walk_failed = True

    allowed_dir_prefixes = {
        ACTIVE_CONTROLLER_PREFIX[:i] for i in range(len(ACTIVE_CONTROLLER_PREFIX) + 1)
    } | {
        PARKED_CONTROLLER_PREFIX[:i] for i in range(len(PARKED_CONTROLLER_PREFIX) + 1)
    }
    seen_layouts = set()
    files_checked = 0
    try:
        for current, dirs, files in os.walk(entry, followlinks=False, onerror=on_error):
            if walk_failed:
                return False
            current_path = Path(current)
            if is_reparse_point(current_path):
                return False
            rel_dir = tuple(p.casefold() for p in current_path.relative_to(entry).parts)
            if rel_dir not in allowed_dir_prefixes:
                return False
            for d in dirs:
                if is_reparse_point(current_path / d):
                    return False
                if rel_dir + (d.casefold(),) not in allowed_dir_prefixes:
                    return False
            for filename in files:
                file_path = current_path / filename
                if is_reparse_point(file_path):
                    return False
                if rel_dir == () and filename == MIGRATION_COMPLETED:
                    continue
                rel_parts = rel_dir + (filename.casefold(),)
                if len(rel_parts) == len(ACTIVE_CONTROLLER_PREFIX) + 1 and rel_parts[:-1] == ACTIVE_CONTROLLER_PREFIX:
                    seen_layouts.add("active")
                elif len(rel_parts) == len(PARKED_CONTROLLER_PREFIX) + 1 and rel_parts[:-1] == PARKED_CONTROLLER_PREFIX:
                    seen_layouts.add("parked")
                else:
                    return False
                file_cf = rel_parts[-1]
                allowed_hashes = stock_controller.get(file_cf)
                if not allowed_hashes:
                    return False
                file_hash = hashlib.sha256(file_path.read_bytes()).hexdigest()
                if file_hash not in allowed_hashes:
                    return False
                files_checked += 1
    except OSError:
        return False
    return not walk_failed and files_checked > 0 and len(seen_layouts) == 1


def _is_verified_profile_migration(entry, stock_lords):
    """Return True iff every folder in a completed profile migration matches a complete verified stock lord manifest."""
    walk_failed = False

    def on_error(_err):
        nonlocal walk_failed
        walk_failed = True

    lord_dirs_seen = set()
    lord_files = {}
    try:
        for current, dirs, files in os.walk(entry, followlinks=False, onerror=on_error):
            if walk_failed:
                return False
            current_path = Path(current)
            if is_reparse_point(current_path):
                return False
            rel_dir = tuple(p.casefold() for p in current_path.relative_to(entry).parts)
            if len(rel_dir) > 2 or (len(rel_dir) >= 1 and rel_dir[0] != "customlords"):
                return False
            if len(rel_dir) == 2:
                lord_dirs_seen.add(rel_dir[1])
            for d in dirs:
                if is_reparse_point(current_path / d):
                    return False
                child_rel = rel_dir + (d.casefold(),)
                if len(child_rel) > 2 or child_rel[0] != "customlords":
                    return False
            for filename in files:
                file_path = current_path / filename
                if is_reparse_point(file_path):
                    return False
                if rel_dir == () and filename == MIGRATION_COMPLETED:
                    continue
                if len(rel_dir) != 2 or rel_dir[0] != "customlords":
                    return False
                lord_cf = rel_dir[1]
                if lord_cf not in stock_lords:
                    return False
                file_hash = hashlib.sha256(file_path.read_bytes()).hexdigest()
                lord_files.setdefault(lord_cf, set()).add((filename.casefold(), file_hash))
    except OSError:
        return False
    if walk_failed or not lord_dirs_seen or set(lord_files) != lord_dirs_seen:
        return False
    return all(frozenset(items) in stock_lords.get(lord_cf, ()) for lord_cf, items in lord_files.items())


def runtime_files(game, loader=None):
    files = get_loader(loader)
    for (_, name), payload in files.items():
        target = game / name
        if not target.exists() or target.read_bytes() == payload:
            continue
        if name == "doorstop_config.ini":
            config = configparser.ConfigParser(interpolation=None)
            config.read(target, encoding="utf-8-sig")
            if (config.getboolean("General", "enabled", fallback=False) and
                config.get("General", "target_assembly", fallback="").replace("\\", "/").lower()
                    == "bepinex/core/bepinex.preloader.dll"):
                continue
        raise ValueError("The existing BepInEx setup differs from the supported 5.4.23.4 runtime. Check " + str(target))
    return files


def payloads(mod, game, stage, runtime):
    if mod.key == "terrain":
        for (_, name), contents in runtime.items():
            if name.startswith("BepInEx/core/"):
                ref = stage / name
                ref.parent.mkdir(parents=True, exist_ok=True)
                ref.write_bytes(contents)
        assembly = stage / "LargeTerrainEditor.dll"
        compile_plugin(game / DATA, stage / "BepInEx/core", assembly)
        return {(0, ""): assembly.read_bytes()}
    # Revalidate the selected package if it changed while the window was open.
    if mod.source.is_dir():
        is_pack = mod.key == "hard-lords"
        if lord_folder(mod.source, hard_lords=is_pack) != mod:
            raise ValueError("The lord folder changed. Refresh the library and try again.")
        files = {}
        for index, unit in enumerate(mod.units):
            folder = mod.source / unit.name if is_pack else mod.source
            for name in unit.files:
                files[index, name] = (folder / name).read_bytes()
        return files
    if package(mod.source, hard_lords=mod.key == "hard-lords") != mod:
        raise ValueError("The package contents changed. Refresh the library and try again.")
    if mod.source.suffix.lower() == ".dll":
        return {(0, mod.source.name): mod.source.read_bytes()}
    with zipfile.ZipFile(mod.source) as archive:
        return {(index, name): archive.read(member) for index, name, member in mod.members}


class Installation:
    def __init__(self, game, profile=None, loader=None):
        self.game = Path(game).resolve()
        self.profile = (profile or default_profile()).resolve()
        self.bases = {"game": self.game, "lords": self.profile}
        self.loader = loader

    def paths(self, mod, unit):
        base = self.bases[unit.area]
        live_root = base / "CustomLords" if unit.area == "lords" else base
        active = live_root / unit.name
        parked = base / STORE / "disabled" / (unit.owner or mod.key) / unit.name
        if mod.key == "frontier-lords" and unit.area == "lords" and not active.exists() and not parked.exists():
            previous = list((base / STORE / "disabled").glob("*/" + unit.name))
            if len(previous) > 1:
                raise ValueError("Multiple disabled copies need attention: " + unit.name)
            if previous:
                parked = previous[0]
        for path in (active, parked):
            if path.resolve() != path:
                raise ValueError("A linked mod path needs manual attention: " + str(path))
        return active, parked

    def receipt(self, mod, index):
        base = self.bases[mod.units[index].area]
        unit = mod.units[index]
        path = base / STORE / "installed" / (unit.owner or mod.key) / str(0 if unit.owner else index)
        if path.resolve() != path:
            raise ValueError("The mod record is a link: " + str(path))
        return path

    def unit_state(self, mod, unit):
        active, parked = self.paths(mod, unit)
        if active.exists() and parked.exists():
            return "Conflict"
        if not active.exists() and not parked.exists():
            return "Available"
        path = active if active.exists() else parked
        if unit.files:
            complete = path.is_dir() and all((path / name).is_file() for name in unit.files)
        else:
            complete = path.is_file()
        if not complete:
            return "Incomplete"
        return "Enabled" if path == active else "Disabled"

    def status(self, mod):
        if not mod.units:
            return "Ready"
        states = set()
        for index, unit in enumerate(mod.units):
            state = self.unit_state(mod, unit)
            if mod.key != "frontier-lords" and (unit.owner or mod.key).startswith(("import-", "source-lord-")) and state != "Available" and not self.receipt(mod, index).is_file():
                return "Conflict"
            states.add(state)
        if mod.key == "frontier-lords":
            if "Conflict" in states:
                return "Conflict"
            for unit in mod.units:
                if any(path.exists() and not path.is_dir() for path in self.paths(mod, unit)):
                    return "Conflict"
            plugin = mod.units[-1]
            active, parked = self.paths(mod, plugin)
            binary = (active if active.is_dir() else parked) / "CaptainDuel.dll"
            if ("Incomplete" in states or self.retired_paths() or
                    (binary.is_file() and file_version(binary) < tuple(map(int, captain.PLUGIN_VERSION.split("."))))):
                return "Update available"
        for problem in ("Conflict", "Incomplete"):
            if problem in states:
                return problem
        return states.pop() if len(states) == 1 else "Mixed"

    def change(self, mod, enable):
        check_game(self.game)
        if not mod.units:
            raise ValueError("Use Run skirmish for this standalone tool.")
        with exclusive(self.profile):
            require_closed(self.game)
            if (self.game / STORE / "lobby/session.json").exists():
                raise ValueError("Restore your own mods in the loader before changing this lobby setup.")
            with ExitStack() as cleanup:
                self._last_migration_id = None
                self._verified_installed_controller = {}
                moves = self._stage_change(mod, enable, cleanup)
                completed = []
                try:
                    for src, dest in moves:
                        dest.parent.mkdir(parents=True, exist_ok=True)
                        src.rename(dest)
                        completed.append((src, dest))
                    # Steam can launch directly after a roster change. An existing
                    # lobby bridge must offer the same profiles as the new picker.
                    if mod.key == "frontier-lords":
                        from lobby_sync import BRIDGE, snapshot
                        if (self.game / "BepInEx/plugins" / BRIDGE).is_file():
                            snapshot(self, Path(cleanup.enter_context(tempfile.TemporaryDirectory(
                                dir=self.game / STORE))), completed)
                except BaseException:
                    for src, dest in reversed(completed):
                        dest.rename(src)
                    raise
                if mod.key == "frontier-lords":
                    _mark_migration_completed(self.game, self.profile, self._last_migration_id)
                    if self._verified_installed_controller:
                        try:
                            _record_controller_provenance(self.game, self._verified_installed_controller)
                        except OSError:
                            pass
                    try:
                        self.prune_frontier_migrations(preserve_id=self._last_migration_id)
                    except OSError:
                        pass

    def prune_frontier_migrations(self, max_backups=MAX_MIGRATION_BACKUPS, preserve_id=None):
        """Retain bounded completed verified-release frontier-migrations backups without deleting recovery or edited copies."""
        if max_backups < 0:
            raise ValueError("max_backups must be non-negative.")
        stock_lords = None
        stock_controller = None
        removed = 0
        for area, base in (("game", self.game), ("lords", self.profile)):
            root = base / STORE / "frontier-migrations"
            try:
                if not root.is_dir() or root.resolve() != root or is_reparse_point(root):
                    continue
                entries = list(root.iterdir())
            except OSError:
                continue
            if area == "lords" and stock_lords is None:
                stock_lords = _stock_lord_manifests()
            if area == "game" and stock_controller is None:
                stock_controller = _verified_controller_hashes(self.game)
            eligible = []
            for entry in entries:
                if not MIGRATION_ID_RE.fullmatch(entry.name) or entry.name == preserve_id:
                    continue
                try:
                    if not entry.is_dir() or is_reparse_point(entry) or entry.resolve() != entry:
                        continue
                except OSError:
                    continue
                # Require durable completion evidence so an interrupted migration or failed
                # rollback holding the only recovery copy is never deleted by a later change.
                if not _is_completed_migration(entry):
                    continue
                if area == "lords":
                    if not _is_verified_profile_migration(entry, stock_lords):
                        continue
                else:
                    if not _is_verified_game_migration(entry, stock_controller):
                        continue
                try:
                    mtime = entry.stat().st_mtime
                except OSError:
                    continue
                eligible.append((mtime, entry.name, entry))
            eligible.sort(key=lambda item: (item[0], item[1]), reverse=True)
            try:
                preserved_here = bool(preserve_id and (root / preserve_id).is_dir())
            except OSError:
                preserved_here = False
            keep_other = max(0, max_backups - (1 if preserved_here else 0))
            for _, _, old in eligible[keep_other:]:
                try:
                    shutil.rmtree(old)
                    removed += 1
                except OSError:
                    pass
        return removed

    def _stage_change(self, mod, enable, cleanup):
        if mod.key == "frontier-lords":
            return self._stage_frontier(mod, enable, cleanup)
        status = self.status(mod)
        if status in {"Conflict", "Incomplete"}:
            raise ValueError("Check these mod paths for missing files, an existing unmanaged copy, or both "
                             "an active and disabled copy:\n" +
                             "\n".join(str(path) for u in mod.units for path in self.paths(mod, u) if path.exists()))
        if not enable and status in {"Available", "Disabled"}:
            return []
        if enable and mod.key == "terrain":
            native = self.game / DATA / "Plugins/x86_64/CrusaderDE.dll"
            if hashlib.sha256(native.read_bytes()).hexdigest() != NATIVE_SHA256:
                raise ValueError(mod.title + " requires Windows Crusader DE 2.8.2.")
        stage = Path(cleanup.enter_context(tempfile.TemporaryDirectory(prefix="crusader-build-")))
        runtime = runtime_files(self.game) if enable and mod.plugin else {}
        states = [self.unit_state(mod, unit) for unit in mod.units]
        data = payloads(mod, self.game, stage, runtime) if enable and "Available" in states else {}
        # Stage on each destination volume. Every commit is a same-volume,
        # non-overwriting Windows rename, even with Steam on another drive.
        staging = {}
        moves = []

        def staged(area, name):
            if area not in staging:
                folder = self.bases[area] / STORE
                if folder.resolve() != folder:
                    raise ValueError("The staging folder is a link: " + str(folder))
                folder.mkdir(parents=True, exist_ok=True)
                staging[area] = Path(cleanup.enter_context(tempfile.TemporaryDirectory(dir=folder)))
            return staging[area] / name

        for (_, name), contents in runtime.items():
            target = self.game / name
            if target.resolve() != target:
                raise ValueError("The runtime path is a link: " + str(target))
            if not target.exists():
                pending = staged("game", "runtime/" + name)
                pending.parent.mkdir(parents=True, exist_ok=True)
                pending.write_bytes(contents)
                moves.append((pending, target))
        for i, (unit, state) in enumerate(zip(mod.units, states)):
            active, parked = self.paths(mod, unit)
            if enable and state == "Available":
                source = staged(unit.area, str(i))
                for name in unit.files or ("",):
                    file = source / name if name else source
                    file.parent.mkdir(parents=True, exist_ok=True)
                    file.write_bytes(data[i, name])
                moves.append((source, active))
                if (unit.owner or mod.key).startswith(("import-", "source-lord-")):
                    receipt = self.receipt(mod, i)
                    if not receipt.exists():
                        record = staged(unit.area, "record-" + str(i))
                        record.write_text(unit.name if unit.owner else mod.source.name, encoding="utf-8")
                        moves.append((record, receipt))
            elif enable and state == "Disabled":
                moves.append((parked, active))
            elif not enable and state == "Enabled":
                moves.append((active, parked))
        if enable and mod.plugin:
            self.check_duplicate_plugins(mod)
        return moves

    def retired_paths(self):
        """Find legacy picker profiles and controller copies, preserving other mods."""
        retired = []
        names = {name.casefold() for name in RETIRED_LORDS}
        root = self.profile / "CustomLords"
        if root.resolve() != root:
            raise ValueError("The custom lord directory is linked: " + str(root))
        for entry in root.iterdir() if root.is_dir() else ():
            profiles = list(entry.rglob("*.lordjson")) if entry.is_dir() else [entry]
            matching = [path for path in profiles
                        if path.suffix.casefold() == ".lordjson" and path.stem.casefold() in names]
            if matching:
                retired.extend([entry] if len(matching) == len(profiles) else matching)
        plugins = self.game / "BepInEx/plugins"
        controller = plugins / "CaptainDuel"
        for path in plugins.rglob("*") if plugins.is_dir() else ():
            if (not path.is_file() or controller in path.parents or
                    (plugins / "SixKeepsSteam") in path.parents):
                continue
            if path.name.casefold() in {"marchmarshal.dll", "marchmarshalpeer.exe", "captainduel.dll", "captainpeer.exe", "frontierdefences.dll"}:
                retired.append(path)
                survey = path.with_name("CastleSurvey.exe")
                if path.name.casefold() == "frontierdefences.dll" and survey.is_file():
                    retired.append(survey)
        for path in retired:
            if path.resolve() != path:
                raise ValueError("A legacy mod path is linked: " + str(path))
        return retired

    def _stage_frontier(self, mod, enable, cleanup):
        status = self.status(mod)
        if status == "Conflict":
            raise ValueError("Resolve the active and disabled copies or linked files before changing Frontier Lords.")
        moves = []
        staging = {}
        backup_id = uuid.uuid4().hex
        self._last_migration_id = backup_id

        def staged(area, name, data):
            if area not in staging:
                folder = self.bases[area] / STORE
                if folder.resolve() != folder:
                    raise ValueError("The staging folder is linked: " + str(folder))
                folder.mkdir(parents=True, exist_ok=True)
                staging[area] = Path(cleanup.enter_context(tempfile.TemporaryDirectory(dir=folder)))
            pending = staging[area] / name
            pending.parent.mkdir(parents=True, exist_ok=True)
            pending.write_bytes(data)
            return pending

        def archive(path, area):
            base = self.bases[area]
            backup = base / STORE / "frontier-migrations" / backup_id / path.relative_to(base)
            if backup.resolve() != backup:
                raise ValueError("The Frontier backup path is linked: " + str(backup))
            moves.append((path, backup))

        if not enable:
            for unit in mod.units:
                active, parked = self.paths(mod, unit)
                if active.exists():
                    moves.append((active, parked))
            return moves
        native = self.game / DATA / "Plugins/x86_64/CrusaderDE.dll"
        if hashlib.sha256(native.read_bytes()).hexdigest() != NATIVE_SHA256:
            raise ValueError("Frontier Lords requires Windows Crusader DE 2.8.2.")
        if frontier_lords(mod.source) != mod:
            raise ValueError("The Frontier pack changed. Refresh the library.")
        runtime = runtime_files(self.game, self.loader)
        for (_, name), contents in runtime.items():
            target = self.game / name
            if target.resolve() != target:
                raise ValueError("The runtime path is linked: " + str(target))
            if not target.exists():
                moves.append((staged("game", "runtime/" + name, contents), target))
        retired = self.retired_paths()
        for path in retired:
            archive(path, "lords" if self.profile / "CustomLords" in path.parents else "game")
        plugin = mod.units[-1]
        active, parked = self.paths(mod, plugin)
        existing = active if active.exists() else parked
        binary = existing / "CaptainDuel.dll"
        upgrade = (not all((existing / name).is_file() for name in plugin.files) or
                   file_version(binary) < tuple(map(int, captain.PLUGIN_VERSION.split("."))))
        binaries = dict(runtime)
        if upgrade:
            build = Path(cleanup.enter_context(tempfile.TemporaryDirectory(prefix="frontier-build-")))
            with _locked_verified_controller_inputs(self.game / DATA, binaries) as build_lock:
                captain.build(self.game / DATA, binaries, build)
                if build_lock is not None and build_lock.verify_post_build(binaries):
                    adviser_bytes = binaries.get(("game", "BepInEx/plugins/CaptainDuel/adviser.py"))
                    replay_bytes = binaries.get(("game", "BepInEx/plugins/CaptainDuel/replay.html"))
                    if (isinstance(adviser_bytes, (bytes, bytearray))
                            and hashlib.sha256(adviser_bytes).hexdigest() == build_lock.digests["adviser.py"]
                            and isinstance(replay_bytes, (bytes, bytearray))
                            and hashlib.sha256(replay_bytes).hexdigest() == build_lock.digests["replay.html"]):
                        for compiled_name in ("CaptainDuel.dll", "CaptainPeer.exe"):
                            payload = binaries.get(("game", "BepInEx/plugins/CaptainDuel/" + compiled_name))
                            if isinstance(payload, (bytes, bytearray)):
                                self._verified_installed_controller[compiled_name.casefold()] = hashlib.sha256(payload).hexdigest()
        for index, unit in enumerate(mod.units):
            active, parked = self.paths(mod, unit)
            existing = active if active.exists() else parked
            new_unit = not existing.exists()
            for name in unit.files:
                target = existing / name
                if target.resolve() != target or (target.exists() and not target.is_file()):
                    raise ValueError("Check this Frontier file: " + str(target))
                if unit.area == "lords":
                    if target.exists():
                        continue  # Preserve edited profiles, castles and portraits.
                    contents = (mod.roster[index] / name).read_bytes()
                elif upgrade:
                    contents = binaries["game", unit.name + "/" + name]
                    if target.exists():
                        if target.read_bytes() == contents:
                            continue
                        archive(target, unit.area)
                else:
                    continue
                pending = staged(unit.area, str(index) + "/" + name, contents)
                if not new_unit:
                    moves.append((pending, target))
            if new_unit:
                moves.append((staging[unit.area] / str(index), active))
            elif not active.exists():
                # Files were staged under the old parked location so the directory
                # can be restored intact, including player-created files.
                moves.append((parked, active))
            if unit.area == "lords":
                receipt = self.receipt(mod, index)
                if not receipt.exists():
                    record = staged(unit.area, "receipt-" + str(index), unit.name.encode())
                    moves.append((record, receipt))
        self.check_duplicate_plugins(mod, retired)
        return moves

    def check_duplicate_plugins(self, mod, ignored=()):
        for unit in mod.units:
            if unit.area != "game":
                continue
            target, _ = self.paths(mod, unit)
            names = {Path(name).name.casefold() for name in unit.files or (unit.name,) if name.lower().endswith(".dll")}
            for dll in (self.game / "BepInEx/plugins").rglob("*.dll"):
                if dll not in ignored and dll.name.casefold() in names and dll != target and target not in dll.parents:
                    raise ValueError("A DLL with the same name is already active: " + str(dll))

    def launch(self):
        from lobby_sync import prepare, session_file
        if not session_file(self).exists():
            frontier = next((m for m in library()[0] if m.key == "frontier-lords"), None)
            if frontier and all(self.unit_state(frontier, u) == "Enabled" for u in frontier.units[:-1]):
                if self.unit_state(frontier, frontier.units[-1]) == "Available" or self.status(frontier) == "Update available":
                    self.change(frontier, True)
        prepare(self)
        subprocess.Popen([str(self.game / GAME_EXE)], cwd=self.game)
