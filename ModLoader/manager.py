"""Enable, park and restore Crusader mods in their native game locations."""
from contextlib import contextmanager, ExitStack
import configparser
import ctypes
from ctypes import wintypes
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import uuid
import zipfile

from packages import LIBRARY, LORD_EXTENSIONS, RETIRED_LORDS, ROOT, frontier_lords, check_overlap, library, lord_folder, package

from Mods.CaptainDuel import setup as captain
from Mods.LargeMaps.editor_plugin import compile_plugin
from Shared.bepinex import get_loader
from Shared.game import GAME_NAME, NATIVE_SHA256, default_profile, find_game


STORE = ".crusader-mod-loader"
GAME_EXE = GAME_NAME + ".exe"
DATA = GAME_NAME + "_Data"
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
MAX_MIGRATION_BACKUPS = 5
MAX_PROVENANCE_HASHES_PER_FILE = 64
MIGRATION_ID_RE = re.compile(r"^[0-9a-f]{32}$")
SHA256_RE = re.compile(r"^[0-9a-f]{64}$")
ACTIVE_CONTROLLER_PREFIX = ("bepinex", "plugins", "captainduel")
PARKED_CONTROLLER_PREFIX = (STORE.casefold(), "disabled", "captain", "bepinex", "plugins", "captainduel")

TH32CS_SNAPPROCESS = 0x00000002
PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
STILL_ACTIVE = 259
ERROR_NO_MORE_FILES = 18
ERROR_INVALID_PARAMETER = 87
ERROR_INSUFFICIENT_BUFFER = 122
INVALID_HANDLE_VALUE = ctypes.c_void_p(-1).value
MAX_PROCESS_PATH = 32768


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


def _is_reparse_point(path):
    try:
        st = os.lstat(path)
    except OSError:
        return False
    return bool(getattr(st, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT) or os.path.islink(path)


def _stock_lord_manifests():
    """Return exact complete (filename_cf, sha256) manifests per canonical retired stock lord."""
    retired_cf = {name.casefold() for name in RETIRED_LORDS}
    manifests = {}

    def add_folder(folder):
        if not folder.is_dir() or _is_reparse_point(folder):
            return
        lord_cf = folder.name.casefold()
        if lord_cf not in retired_cf:
            return
        entries = set()
        try:
            for item in folder.iterdir():
                if _is_reparse_point(item) or not item.is_file():
                    continue
                if item.suffix.lower() not in LORD_EXTENSIONS:
                    continue
                entries.add((item.name.casefold(), hashlib.sha256(item.read_bytes()).hexdigest()))
        except OSError:
            return
        if entries:
            manifests.setdefault(lord_cf, set()).add(frozenset(entries))

    lords_root = ROOT / "CustomLords"
    if lords_root.is_dir() and not _is_reparse_point(lords_root):
        for name in RETIRED_LORDS:
            add_folder(lords_root / name)
            add_folder(lords_root / "Hard Lords" / name)

    bundle = ROOT / "ModLoader/resources/Six Keeps Steam 1600.zip"
    if bundle.is_file() and not _is_reparse_point(bundle):
        try:
            with zipfile.ZipFile(bundle) as archive:
                raw_manifest = json.loads(archive.read("manifest.json"))
            grouped = {}
            for member, digest in raw_manifest.items():
                if not isinstance(member, str) or not isinstance(digest, str) or not SHA256_RE.fullmatch(digest):
                    continue
                parts = member.split("/")
                if len(parts) == 4 and parts[0] == "profile" and parts[1] == "CustomLords":
                    lord_cf = parts[2].casefold()
                    if lord_cf in retired_cf and parts[3]:
                        grouped.setdefault(lord_cf, set()).add((parts[3].casefold(), digest))
            for lord_cf, entries in grouped.items():
                if entries:
                    manifests.setdefault(lord_cf, set()).add(frozenset(entries))
        except (OSError, KeyError, ValueError, zipfile.BadZipFile):
            pass
    return manifests


def _controller_provenance_path(game):
    return game / STORE / "installed/captain/provenance.json"


def _stock_controller_provenance(game):
    """Return verified stock SHA-256 hashes per Frontier controller filename."""
    allowed_names = {name.casefold() for name in captain.PLUGIN_FILES}
    hashes = {name: set() for name in allowed_names}

    # Include current unmodified shipped script/viewer assets from the repository.
    for filename, source in (
        ("adviser.py", ROOT / "Mods/PlayerSkirmish/adviser.py"),
        ("replay.html", ROOT / "Mods/PlayerSkirmish/replay.html"),
    ):
        try:
            if source.is_file() and not _is_reparse_point(source):
                hashes[filename.casefold()].add(hashlib.sha256(source.read_bytes()).hexdigest())
        except OSError:
            pass

    path = _controller_provenance_path(game)
    try:
        if path.is_file() and not _is_reparse_point(path) and path.resolve() == path:
            data = json.loads(path.read_bytes())
            if isinstance(data, dict) and data.get("version") == 1 and isinstance(data.get("files"), dict):
                for name, values in data["files"].items():
                    if not isinstance(name, str) or not isinstance(values, list):
                        continue
                    key = name.casefold()
                    if key not in hashes:
                        continue
                    for value in values:
                        if isinstance(value, str) and SHA256_RE.fullmatch(value):
                            hashes[key].add(value)
    except (OSError, ValueError):
        pass
    return hashes


def _record_controller_provenance(game, file_hashes):
    """Persist loader-installed Frontier controller SHA-256 provenance atomically."""
    if not file_hashes:
        return
    path = _controller_provenance_path(game)
    if path.exists() and (_is_reparse_point(path) or path.resolve() != path):
        return
    allowed_names = {name.casefold(): name for name in captain.PLUGIN_FILES}
    stored = {}
    if path.is_file():
        try:
            data = json.loads(path.read_bytes())
            if isinstance(data, dict) and data.get("version") == 1 and isinstance(data.get("files"), dict):
                for name, values in data["files"].items():
                    if isinstance(name, str) and name.casefold() in allowed_names and isinstance(values, list):
                        canonical = allowed_names[name.casefold()]
                        stored[canonical] = [v for v in values if isinstance(v, str) and SHA256_RE.fullmatch(v)]
        except (OSError, ValueError):
            stored = {}
    for name, digest in file_hashes.items():
        if not isinstance(name, str) or name.casefold() not in allowed_names:
            continue
        if not isinstance(digest, str) or not SHA256_RE.fullmatch(digest):
            continue
        canonical = allowed_names[name.casefold()]
        history = [h for h in stored.get(canonical, []) if h != digest]
        history.append(digest)
        stored[canonical] = history[-MAX_PROVENANCE_HASHES_PER_FILE:]
    if not stored:
        return
    path.parent.mkdir(parents=True, exist_ok=True)
    if _is_reparse_point(path.parent) or path.parent.resolve() != path.parent:
        return
    payload = json.dumps({"version": 1, "files": stored}, ensure_ascii=True, sort_keys=True, separators=(",", ":")).encode()
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as stream:
        temp = Path(stream.name)
    try:
        temp.write_bytes(payload)
        os.replace(temp, path)
    finally:
        temp.unlink(missing_ok=True)


def _is_verified_game_migration(entry, stock_controller):
    """Return True iff every file in a game migration matches an exact active/parked stock controller layout."""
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
            if _is_reparse_point(current_path):
                return False
            rel_dir = tuple(p.casefold() for p in current_path.relative_to(entry).parts)
            if rel_dir not in allowed_dir_prefixes:
                return False
            for d in dirs:
                if _is_reparse_point(current_path / d):
                    return False
                if rel_dir + (d.casefold(),) not in allowed_dir_prefixes:
                    return False
            for filename in files:
                file_path = current_path / filename
                if _is_reparse_point(file_path):
                    return False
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
    """Return True iff every folder in a profile migration matches a complete verified stock lord manifest."""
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
            if _is_reparse_point(current_path):
                return False
            rel_dir = tuple(p.casefold() for p in current_path.relative_to(entry).parts)
            if len(rel_dir) > 2 or (len(rel_dir) >= 1 and rel_dir[0] != "customlords"):
                return False
            if len(rel_dir) == 2:
                lord_dirs_seen.add(rel_dir[1])
            for d in dirs:
                if _is_reparse_point(current_path / d):
                    return False
                child_rel = rel_dir + (d.casefold(),)
                if len(child_rel) > 2 or child_rel[0] != "customlords":
                    return False
            for filename in files:
                file_path = current_path / filename
                if _is_reparse_point(file_path):
                    return False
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
                self._last_controller_hashes = None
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
                    try:
                        if self._last_controller_hashes:
                            _record_controller_provenance(self.game, self._last_controller_hashes)
                        self.prune_frontier_migrations(preserve_id=self._last_migration_id)
                    except OSError:
                        pass

    def prune_frontier_migrations(self, max_backups=MAX_MIGRATION_BACKUPS, preserve_id=None):
        """Retain bounded verified-stock frontier-migrations backups while never deleting edited or unknown copies."""
        if max_backups < 0:
            raise ValueError("max_backups must be non-negative.")
        stock_lords = None
        stock_controller = None
        removed = 0
        for area, base in (("game", self.game), ("lords", self.profile)):
            root = base / STORE / "frontier-migrations"
            try:
                if not root.is_dir() or root.resolve() != root or _is_reparse_point(root):
                    continue
                entries = list(root.iterdir())
            except OSError:
                continue
            if area == "lords" and stock_lords is None:
                stock_lords = _stock_lord_manifests()
            if area == "game" and stock_controller is None:
                stock_controller = _stock_controller_provenance(self.game)
            eligible = []
            for entry in entries:
                if not MIGRATION_ID_RE.fullmatch(entry.name) or entry.name == preserve_id:
                    continue
                try:
                    if not entry.is_dir() or _is_reparse_point(entry) or entry.resolve() != entry:
                        continue
                except OSError:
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
            captain.build(self.game / DATA, binaries, build)
            self._last_controller_hashes = {
                name: hashlib.sha256(binaries["game", plugin.name + "/" + name]).hexdigest()
                for name in plugin.files
            }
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
