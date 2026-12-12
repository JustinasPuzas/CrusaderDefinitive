"""Prepare a reproducible lobby pack and temporarily activate it on a guest PC."""
from contextlib import contextmanager, ExitStack
import hashlib
import json
import os
from pathlib import Path
import re
import struct
import subprocess
import sys
import tempfile
import uuid
import zipfile

from manager import (
    DATA, DeleteTransaction, GAME_EXE, NO_WINDOW, STORE, _loads_strict_json, _win32_file_lock_api,
    check_game, directory_watch_clean, exclusive, is_reparse_point, open_locked_readonly_handle,
    open_locked_readonly_stream, read_locked_handle_bytes, remove_empty_dirs_bottom_up,
    require_closed, runtime_files, watch_directory_tree,
)
from Shared.game import NATIVE_SHA256, framework_dir
import steam_scenarios as scenarios
from packages import LIBRARY, ROOT, LORD_EXTENSIONS, library, safe_parts


BRIDGE = "CrusaderLobbySync.dll"
SYNC = Path(STORE) / "lobby"
LIMIT = 256 * 1024 * 1024
MAX_FILES = 4096
MAX_UNITS = 256
MAX_SCENARIO_UNITS = 16
MAX_SCENARIO_FILES = 128
MAX_COMPLETED_UNITS = MAX_UNITS + MAX_SCENARIO_UNITS
MAX_COMPLETED_FILES = MAX_FILES + MAX_SCENARIO_FILES
MAX_LOBBY_ZIP_CD_BYTES = 2 * 1024 * 1024
MAX_RETAINED_SESSIONS = 5
SESSION_COMPLETED = ".completed"
MAX_COMPLETED_MANIFEST_BYTES = 4 * 1024 * 1024
COMPLETED_JOURNAL_RE = re.compile(r"^completed-([0-9a-f]{32})\.json$")
SHA256_RE = re.compile(r"^[0-9a-f]{64}$")
TOKEN_RE = re.compile(r"^[0-9a-f]{32}$")
_ZIP_EOCD_SIG = b"PK\x05\x06"
_ZIP_EOCD_FMT = "<4sHHHHIIH"
_ZIP_EOCD_SIZE = struct.calcsize(_ZIP_EOCD_FMT)
_ZIP64_LOC_SIG = b"PK\x06\x07"
_ZIP64_LOC_FMT = "<4sIQI"
_ZIP64_LOC_SIZE = struct.calcsize(_ZIP64_LOC_FMT)
_ZIP64_EOCD_SIG = b"PK\x06\x06"
_ZIP64_EOCD_FMT = "<4sQHHIIQQQQ"
_ZIP64_EOCD_SIZE = struct.calcsize(_ZIP64_EOCD_FMT)


class ZipDirectoryTooLargeError(ValueError):
    """Raised when a ZIP archive's central directory exceeds memory or entry bounds."""


def check_zip_directory_bounds(fp, *, max_cd_bytes, max_entries):
    """Bound ZIP/Zip64 central directory size and entry count on an open stream before ZipFile parses it."""
    fp.seek(0, os.SEEK_END)
    filesize = fp.tell()
    if filesize < _ZIP_EOCD_SIZE:
        raise zipfile.BadZipFile("File is not a zip file")

    fp.seek(filesize - _ZIP_EOCD_SIZE, os.SEEK_SET)
    tail = fp.read(_ZIP_EOCD_SIZE)
    if len(tail) == _ZIP_EOCD_SIZE and tail[:4] == _ZIP_EOCD_SIG and tail[-2:] == b"\x00\x00":
        eocd_pos = filesize - _ZIP_EOCD_SIZE
        eocd = struct.unpack(_ZIP_EOCD_FMT, tail)
    else:
        search_start = max(filesize - (1 << 16) - _ZIP_EOCD_SIZE, 0)
        fp.seek(search_start, os.SEEK_SET)
        window = fp.read(filesize - search_start)
        idx = window.rfind(_ZIP_EOCD_SIG)
        if idx < 0 or len(window) - idx < _ZIP_EOCD_SIZE:
            raise zipfile.BadZipFile("File is not a zip file")
        eocd_pos = search_start + idx
        eocd = struct.unpack(_ZIP_EOCD_FMT, window[idx:idx + _ZIP_EOCD_SIZE])

    _, legacy_disk_num, legacy_disk_cd, entries_disk, entries_total, cd_size, _cd_offset, _comment_len = eocd
    z64_disk_num = 0
    z64_disk_cd = 0
    is_zip64 = False
    if eocd_pos >= _ZIP64_LOC_SIZE:
        fp.seek(eocd_pos - _ZIP64_LOC_SIZE, os.SEEK_SET)
        loc_data = fp.read(_ZIP64_LOC_SIZE)
        if len(loc_data) == _ZIP64_LOC_SIZE:
            loc_sig, loc_disk, loc_reloff, loc_disks = struct.unpack(_ZIP64_LOC_FMT, loc_data)
            if loc_sig == _ZIP64_LOC_SIG:
                if loc_disk != 0 or loc_disks > 1:
                    raise zipfile.BadZipFile("zipfiles that span multiple disks are not supported")
                eocd64_pos = eocd_pos - _ZIP64_LOC_SIZE - _ZIP64_EOCD_SIZE
                if eocd64_pos >= 0:
                    fp.seek(eocd64_pos, os.SEEK_SET)
                    eocd64_data = fp.read(_ZIP64_EOCD_SIZE)
                    if len(eocd64_data) == _ZIP64_EOCD_SIZE and eocd64_data[:4] == _ZIP64_EOCD_SIG:
                        z64 = struct.unpack(_ZIP64_EOCD_FMT, eocd64_data)
                        is_zip64 = True
                        z64_disk_num, z64_disk_cd, entries_disk, entries_total, cd_size = z64[4], z64[5], z64[6], z64[7], z64[8]
                if not is_zip64 and 0 <= loc_reloff <= eocd_pos - _ZIP64_LOC_SIZE - _ZIP64_EOCD_SIZE:
                    fp.seek(loc_reloff, os.SEEK_SET)
                    eocd64_data = fp.read(_ZIP64_EOCD_SIZE)
                    if len(eocd64_data) == _ZIP64_EOCD_SIZE and eocd64_data[:4] == _ZIP64_EOCD_SIG:
                        z64 = struct.unpack(_ZIP64_EOCD_FMT, eocd64_data)
                        if z64[4] != 0 or z64[5] != 0:
                            raise zipfile.BadZipFile("zipfiles that span multiple disks are not supported")
                        if z64[6] > max_entries or z64[7] > max_entries or z64[8] > max_cd_bytes:
                            raise ZipDirectoryTooLargeError("ZIP central directory exceeds allowed limits.")

    if is_zip64:
        if legacy_disk_num not in (0, 0xFFFF) or legacy_disk_cd not in (0, 0xFFFF):
            raise zipfile.BadZipFile("zipfiles that span multiple disks are not supported")
        if z64_disk_num != 0 or z64_disk_cd != 0:
            raise zipfile.BadZipFile("zipfiles that span multiple disks are not supported")
    elif legacy_disk_num != 0 or legacy_disk_cd != 0:
        raise zipfile.BadZipFile("zipfiles that span multiple disks are not supported")

    if cd_size > max_cd_bytes or entries_disk > max_entries or entries_total > max_entries:
        raise ZipDirectoryTooLargeError("ZIP central directory exceeds allowed limits.")

    start_dir = eocd_pos - cd_size - ((_ZIP64_EOCD_SIZE + _ZIP64_LOC_SIZE) if is_zip64 else 0)
    if start_dir < 0:
        raise zipfile.BadZipFile("Bad offset for central directory")
    fp.seek(0, os.SEEK_SET)


class _BoundedZipStream:
    """Stream proxy enforcing hard byte caps on every read during ZipFile central-directory parsing."""

    def __init__(self, raw, *, max_parse_read, max_parse_total):
        self._raw = raw
        self._max_parse_read = max(max_parse_read, _ZIP64_EOCD_SIZE)
        self._max_parse_total = max_parse_total
        self._parse_read_total = 0
        self._parsing = True

    def finish_parsing(self):
        self._parsing = False

    def read(self, size=-1):
        if not self._parsing:
            return self._raw.read(size)
        remaining = self._max_parse_total - self._parse_read_total
        if size is None or size < 0:
            limit = min(remaining, (1 << 16) + _ZIP_EOCD_SIZE)
            if limit < 0:
                raise ZipDirectoryTooLargeError("ZIP central directory exceeds allowed limits.")
            chunk = self._raw.read(limit + 1)
            if len(chunk) > limit:
                raise ZipDirectoryTooLargeError("ZIP central directory exceeds allowed limits.")
            self._parse_read_total += len(chunk)
            return chunk
        if size > self._max_parse_read or size > remaining:
            raise ZipDirectoryTooLargeError("ZIP central directory exceeds allowed limits.")
        chunk = self._raw.read(size)
        self._parse_read_total += len(chunk)
        if self._parse_read_total > self._max_parse_total:
            raise ZipDirectoryTooLargeError("ZIP central directory exceeds allowed limits.")
        return chunk

    def seek(self, offset, whence=os.SEEK_SET):
        return self._raw.seek(offset, whence)

    def tell(self):
        return self._raw.tell()

    def seekable(self):
        return self._raw.seekable()

    def readable(self):
        return self._raw.readable()

    def writable(self):
        return False

    @property
    def closed(self):
        return self._raw.closed

    def flush(self):
        return self._raw.flush()

    def close(self):
        return self._raw.close()


@contextmanager
def open_bounded_zip(path, *, max_cd_bytes, max_entries):
    """Open a ZIP write-locked on Windows, bound EOCD/Zip64 & parse-time reads, and yield ZipFile."""
    with open_locked_readonly_stream(path) as raw_fp:
        check_zip_directory_bounds(raw_fp, max_cd_bytes=max_cd_bytes, max_entries=max_entries)
        stream = _BoundedZipStream(
            raw_fp,
            max_parse_read=max_cd_bytes,
            max_parse_total=max_cd_bytes + (1 << 16) + 1024,
        )
        with zipfile.ZipFile(stream) as archive:
            stream.finish_parsing()
            if len(archive.infolist()) > max_entries:
                raise ZipDirectoryTooLargeError("ZIP central directory exceeds allowed entry limit.")
            yield archive


def atomic(path, data):
    if path.is_file() and path.read_bytes() == data:
        return
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as stream:
        temp = Path(stream.name)
    try:
        temp.write_bytes(data)
        os.replace(temp, path)
    finally:
        temp.unlink(missing_ok=True)


def checked(path):
    if path.resolve() != path or is_reparse_point(path):
        raise ValueError("Linked files cannot be shared or replaced: " + str(path))
    return path


def plugin_dll_hashes(units):
    """Return sorted unique SHA-256 hashes of all plugin .dll files in manifest units."""
    hashes = set()
    for unit in units:
        if unit.get("area") != "plugins":
            continue
        name = unit.get("name", "")
        for relative, signature in unit.get("files", {}).items():
            filename = relative or name
            if filename.lower().endswith(".dll"):
                if not isinstance(signature, str) or not SHA256_RE.fullmatch(signature):
                    raise ValueError("Invalid plugin hash.")
                hashes.add(signature)
    return sorted(hashes)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def build_id(install):
    return digest((install.game / DATA / "Plugins/x86_64/CrusaderDE.dll").read_bytes())


def local_roots(install):
    return {"plugins": install.game / "BepInEx/plugins", "lords": install.profile / "CustomLords",
            "maps": install.profile / "Maps"}


def valid_name(area, name):
    if area not in ("plugins", "lords", "maps") or len(safe_parts(name)) != 1 or name.casefold() == BRIDGE.casefold():
        raise ValueError("Invalid lobby mod destination.")
    if area == "maps" and not name.lower().endswith(".map"):
        raise ValueError("Invalid scenario map.")


def child(root, name):
    path = root / name
    if path.resolve() != path:
        raise ValueError("Linked mod destination: " + str(path))
    return path


def describe(install, folder=LIBRARY):
    """Select only mod payloads. Saves, runtime, installer receipts and profile settings stay private."""
    session = session_file(install)
    if session.is_file():
        record = json.loads(session.read_bytes())
        if not _is_session_restored(install, record) and "units" in record:
            roots = local_roots(install)
            return [(u["area"], u["name"], child(roots[u["area"]], u["name"]), [f for f in u["files"] if f])
                    for u in record["units"]]
    mods, _ = library(folder)
    active = []
    known = set()
    roots = local_roots(install)
    for mod in mods:
        for unit in mod.units:
            area = "plugins" if unit.area == "game" else "lords"
            name = Path(unit.name).name
            known.add((area, name.casefold()))
            path, _ = install.paths(mod, unit)
            if not path.exists():
                continue
            if (install.unit_state(mod, unit) != "Enabled" and
                    not (mod.key == "frontier-lords" and install.status(mod) == "Update available")):
                raise ValueError("Resolve the incomplete or conflicting mod before hosting: " + mod.title)
            files = list(unit.files)
            if area == "lords":
                files = [p.name for p in path.iterdir() if p.is_file() and p.suffix.lower() in LORD_EXTENSIONS]
            elif path.is_dir():
                files = [p.relative_to(path).as_posix() for p in path.rglob("*") if p.is_file()
                         and p.name.casefold() != "captain-install.json"]
            active.append((area, name, path, files))
    for area in ("plugins", "lords"):
        root = roots[area]
        if not root.is_dir():
            continue
        for path in root.iterdir():
            if (area, path.name.casefold()) in known or path.name.casefold() == BRIDGE.casefold():
                continue
            if area == "lords" and path.is_dir() and any(path.glob("*.lordjson")):
                files = [p.name for p in path.iterdir() if p.is_file() and p.suffix.lower() in LORD_EXTENSIONS]
                active.append((area, path.name, path, files))
            elif area == "plugins" and path.is_file() and path.suffix.lower() == ".dll":
                active.append((area, path.name, path, []))
            elif area == "plugins" and path.is_dir() and any(path.rglob("*.dll")):
                # For an unmanaged plugin directory, its adjacent assets are part of the install.
                files = [p.relative_to(path).as_posix() for p in path.rglob("*") if p.is_file()]
                active.append((area, path.name, path, files))
    return sorted(active, key=lambda item: (item[0], item[1].casefold()))


def write_pack(install, target, folder=LIBRARY, scenario=None):
    units = []
    objects = set()
    total = count = 0
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED, compresslevel=3) as archive:
        for area, name, base, files in describe(install, folder):
            if (area == "maps" or (area == "plugins" and name.casefold() == scenarios.PLUGIN.casefold())
                    or (scenario and (area, name.casefold()) in scenario.unit_keys)):
                continue
            valid_name(area, name)
            checked(base)
            entries = {}
            for relative in sorted(files or [""], key=str.casefold):
                if relative:
                    safe_parts(relative)
                path = checked(base / relative if relative else base)
                if path.name.casefold() == BRIDGE.casefold():
                    raise ValueError("Remove the duplicate lobby sync bridge at " + str(path))
                total += path.stat().st_size
                count += 1
                if total > LIMIT or count > MAX_FILES:
                    raise ValueError("Lobby mods exceed the 256 MiB or 4,096-file limit.")
                data = path.read_bytes()
                signature = digest(data)
                entries[relative] = signature
                if signature not in objects:
                    archive.writestr("files/" + signature, data)
                    objects.add(signature)
            units.append({"area": area, "name": name, "files": entries})
        manifest = {"version": 1, "build": build_id(install), "units": units}
        if scenario:
            manifest.update(version=2, scenario=scenarios.RELEASE)
        raw = json.dumps(manifest, ensure_ascii=True, sort_keys=True, separators=(",", ":")).encode()
        validate_manifest(raw)
        archive.writestr("manifest.json", raw)
    if target.stat().st_size > LIMIT:
        raise ValueError("Compressed lobby pack exceeds 256 MiB.")
    return digest(raw), units


def _validate_units(units, *, allowed_areas, max_units, max_files, allow_scenario_plugin=False):
    if not isinstance(units, list) or len(units) > max_units:
        raise ValueError("Unsupported lobby pack.")
    allowed_set = set(allowed_areas)
    seen = set()
    count = 0
    validated = []
    for unit in units:
        if not isinstance(unit, dict) or not all(k in unit for k in ("area", "name", "files")):
            raise ValueError("Invalid lobby unit.")
        area, name, files = unit["area"], unit["name"], unit["files"]
        if not isinstance(area, str) or not isinstance(name, str):
            raise ValueError("Invalid lobby unit.")
        valid_name(area, name)
        if area not in allowed_set:
            if area == "maps":
                raise ValueError("Six Keeps files must come from the local Steam loader release.")
            raise ValueError("Invalid lobby unit.")
        if not allow_scenario_plugin and area == "plugins" and name.casefold() == scenarios.PLUGIN.casefold():
            raise ValueError("Six Keeps files must come from the local Steam loader release.")
        key = (area, name.casefold())
        if key in seen or not isinstance(files, dict) or not files:
            raise ValueError("Invalid or duplicate lobby mod.")
        seen.add(key)
        count += len(files)
        if count > max_files:
            raise ValueError("Too many or duplicate lobby files.")
        if area == "maps" and set(files) != {""}:
            raise ValueError("Expected a standalone map file.")
        if "" in files and (
            len(files) != 1
            or (area == "plugins" and not name.lower().endswith(".dll"))
            or (area == "maps" and not name.lower().endswith(".map"))
            or area == "lords"
        ):
            raise ValueError("Expected a standalone plugin DLL.")
        paths = set()
        clean_files = {}
        for f, h in files.items():
            if not isinstance(f, str):
                raise ValueError("Invalid lobby unit.")
            f_cf = f.casefold()
            if f_cf in paths:
                raise ValueError("Too many or duplicate lobby files.")
            paths.add(f_cf)
            if f:
                parts = safe_parts(f)
                if parts[-1].casefold() == "captain-install.json":
                    raise ValueError("A lobby pack cannot supply local installer receipts.")
                if parts[-1].casefold() == BRIDGE.casefold():
                    raise ValueError("A lobby pack cannot supply the sync bridge.")
                if area == "lords" and (len(parts) != 1 or Path(f).suffix.lower() not in LORD_EXTENSIONS):
                    raise ValueError("Unexpected custom lord file.")
            if not isinstance(h, str) or not SHA256_RE.fullmatch(h):
                raise ValueError("Invalid file hash.")
            clean_files[f] = h
        for f in clean_files:
            if f:
                parts = f.split("/")
                if any("/".join(parts[:i]).casefold() in paths for i in range(1, len(parts))):
                    raise ValueError("File and directory names collide.")
        validated.append({"area": area, "name": name, "files": clean_files})
    return validated


def validate_manifest(raw):
    if len(raw) > 2 * 1024 * 1024:
        raise ValueError("Lobby manifest is too large.")
    manifest = json.loads(raw)
    if (not isinstance(manifest, dict) or manifest.get("version") not in (1, 2) or
        not isinstance(manifest.get("build"), str) or not SHA256_RE.fullmatch(manifest["build"])):
        raise ValueError("Unsupported lobby pack.")
    if manifest["version"] == 2:
        if manifest.get("scenario") != scenarios.RELEASE or manifest["build"] != NATIVE_SHA256:
            raise ValueError("Install the same Steam loader release as the host for this 1600 scenario.")
    elif "scenario" in manifest:
        raise ValueError("Unsupported lobby scenario.")
    _validate_units(
        manifest.get("units"),
        allowed_areas=("plugins", "lords"),
        max_units=MAX_UNITS,
        max_files=MAX_FILES,
        allow_scenario_plugin=False,
    )
    return manifest


def snapshot(install, stage=None, completed=None):
    location = child(install.game, SYNC)
    if stage is None:
        _snapshot(install, location)
        return
    # Prepare all offers before touching any live files. The caller rolls
    # these moves back together with the roster if a replacement fails.
    pending = stage / "new"
    _snapshot(install, pending)
    location.mkdir(parents=True, exist_ok=True)
    for name in ("out.zip", "offer.txt", "offer-plugins.txt", "wide.zip", "wide-offer.txt", "wide-plugins.txt", "wide-maps.txt"):
        active, replacement = location / name, pending / name
        if active.exists():
            backup = stage / name
            active.rename(backup)
            completed.append((active, backup))
        if replacement.exists():
            replacement.rename(active)
            completed.append((replacement, active))


def _snapshot(install, location):
    location.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=location) as tmp:
        pending = Path(tmp) / "out.zip"
        signature, units = write_pack(install, pending)
        os.replace(pending, location / "out.zip")
        names = list(dict.fromkeys(u["name"][4:] if u["name"].startswith("CML-") else u["name"] for u in units))
        title = ", ".join(names) if names else "No gameplay mods"
        title = "".join(c if c.isprintable() else " " for c in title)[:220]
        atomic(location / "offer.txt", (signature + "\n" + title).encode())
        normal_plugins = plugin_dll_hashes(units)
        atomic(location / "offer-plugins.txt", ("\n".join(normal_plugins) + ("\n" if normal_plugins else "")).encode())
        wide = location / "wide-offer.txt"
        wide_plugins_file = location / "wide-plugins.txt"
        supported = build_id(install) == NATIVE_SHA256
        if supported:
            with scenarios.Release() as release:
                # All clients know the preview names, including an unprepared guest.
                atomic(location / "wide-maps.txt", "\n".join(Path(n).stem for n in release.markers).encode())
                if release.ready(install):
                    signature, wide_units = write_pack(install, pending, scenario=release)
                    os.replace(pending, location / "wide.zip")
                    atomic(wide, signature.encode())
                    wide_plugins = plugin_dll_hashes(wide_units)
                    atomic(wide_plugins_file, ("\n".join(wide_plugins) + ("\n" if wide_plugins else "")).encode())
                    return
        wide.unlink(missing_ok=True)
        wide_plugins_file.unlink(missing_ok=True)
        (location / "wide.zip").unlink(missing_ok=True)
        if not supported:
            (location / "wide-maps.txt").unlink(missing_ok=True)


def session_file(install):
    return child(install.game, SYNC / "session.json")


def trusted_hosts(install):
    folder = child(install.game, SYNC)
    return [child(folder, path.name) for path in folder.glob("trusted-*-*.txt")
            if re.fullmatch(r"trusted-(?:v2-)?[0-9]{1,20}-[0-9]{1,20}\.txt", path.name) and path.is_file()]


def unit_paths(install, unit, token):
    area, name = unit["area"], unit["name"]
    valid_name(area, name)
    if not re.fullmatch("[0-9a-f]{32}", token):
        raise ValueError("Invalid lobby session record.")
    live = child(local_roots(install)[area], name)
    store = install.game if area == "plugins" else install.profile
    base = child(store, SYNC / "sessions" / token)
    if area == "maps":
        base = child(base, "maps")
    return live, child(base / "before", name), child(base / "after", name), child(base / "new", name)


def _completed_fallback_file(install, token):
    if not isinstance(token, str) or not TOKEN_RE.fullmatch(token):
        raise ValueError("Invalid lobby session token.")
    return child(install.game, SYNC / f"completed-{token}.json")


def _read_bounded_file(path, max_bytes):
    with path.open("rb") as stream:
        data = stream.read(max_bytes + 1)
    return None if len(data) > max_bytes else data


def _has_completed_fallback(install, token):
    try:
        fallback = _completed_fallback_file(install, token)
        if not fallback.is_file() or is_reparse_point(fallback) or fallback.resolve() != fallback:
            return False
        raw = _read_bounded_file(fallback, MAX_COMPLETED_MANIFEST_BYTES)
        return _read_completed_fallback(raw, token) is not None
    except (OSError, ValueError):
        return False


def _has_all_store_completed_markers(install, token):
    saw_store = False
    for root_base, allowed_areas in ((install.game, ("plugins",)), (install.profile, ("lords", "maps"))):
        session_dir = root_base / SYNC / "sessions" / token
        try:
            if not session_dir.exists():
                continue
            saw_store = True
            if not session_dir.is_dir() or is_reparse_point(session_dir) or session_dir.resolve() != session_dir:
                return False
            marker = session_dir / SESSION_COMPLETED
            if not marker.is_file() or is_reparse_point(marker) or marker.resolve() != marker:
                return False
            raw = _read_bounded_file(marker, MAX_COMPLETED_MANIFEST_BYTES)
            if _read_completed_manifest(raw, allowed_areas) is None:
                return False
        except (OSError, ValueError):
            return False
    return saw_store


def _has_pending_session_dirs(install, token):
    for root_base in (install.game, install.profile):
        session_dir = root_base / SYNC / "sessions" / token
        try:
            if session_dir.exists():
                return True
        except OSError:
            return True
    return False


def _is_session_restored(install, record):
    if not isinstance(record, dict):
        return False
    if record.get("restored") is True:
        return True
    token = record.get("token")
    if not isinstance(token, str) or not TOKEN_RE.fullmatch(token):
        return False
    return _has_completed_fallback(install, token) or _has_all_store_completed_markers(install, token)


def _validate_completed_units(units, allowed_areas):
    try:
        return _validate_units(
            units,
            allowed_areas=allowed_areas,
            max_units=MAX_COMPLETED_UNITS,
            max_files=MAX_COMPLETED_FILES,
            allow_scenario_plugin=True,
        )
    except ValueError:
        return None


def _read_completed_manifest(raw, allowed_areas):
    """Parse .completed marker: legacy b'completed\\n' (0 expected units) or strict v2 JSON unit manifest; None if invalid."""
    if raw is None or len(raw) > MAX_COMPLETED_MANIFEST_BYTES:
        return None
    if raw == b"completed\n":
        return []
    try:
        doc = _loads_strict_json(raw)
    except (ValueError, UnicodeDecodeError, RecursionError):
        return None
    if not isinstance(doc, dict) or set(doc) != {"version", "units"}:
        return None
    if type(doc["version"]) is not int or doc["version"] != 2:
        return None
    return _validate_completed_units(doc["units"], allowed_areas)


def _read_completed_fallback(raw, expected_token):
    """Parse durable fallback completion journal completed-<token>.json; return validated units or None."""
    if raw is None or len(raw) > MAX_COMPLETED_MANIFEST_BYTES:
        return None
    try:
        doc = _loads_strict_json(raw)
    except (ValueError, UnicodeDecodeError, RecursionError):
        return None
    if not isinstance(doc, dict) or set(doc) != {"version", "token", "units"}:
        return None
    if type(doc["version"]) is not int or doc["version"] != 2 or doc["token"] != expected_token:
        return None
    return _validate_completed_units(doc["units"], ("plugins", "lords", "maps"))


def _mark_session_completed(install, token, units=()):
    """Persist per-store v2 .completed manifests for existing session dirs; return True iff every existing store succeeded."""
    if not isinstance(token, str) or not TOKEN_RE.fullmatch(token):
        return False
    unit_list = list(units) if isinstance(units, (list, tuple)) else []
    all_ok = True
    for root_base, allowed_areas in ((install.game, ("plugins",)), (install.profile, ("lords", "maps"))):
        session_dir = root_base / SYNC / "sessions" / token
        try:
            if not session_dir.exists():
                continue
            if not session_dir.is_dir() or is_reparse_point(session_dir) or session_dir.resolve() != session_dir:
                all_ok = False
                continue
            marker = session_dir / SESSION_COMPLETED
            if is_reparse_point(marker):
                all_ok = False
                continue
            filtered = [u for u in unit_list if isinstance(u, dict) and u.get("area") in allowed_areas]
            validated = _validate_completed_units(filtered, allowed_areas)
            if validated is None:
                payload = b"completed\n"
            else:
                payload = json.dumps(
                    {"version": 2, "units": validated},
                    ensure_ascii=True, sort_keys=True, separators=(",", ":"),
                ).encode()
                if len(payload) > MAX_COMPLETED_MANIFEST_BYTES:
                    payload = b"completed\n"
            atomic(marker, payload)
        except (OSError, ValueError):
            all_ok = False
    return all_ok


def _persist_completed_fallback(install, token, units):
    """Persist durable fallback completion journal completed-<token>.json before dropping session.json."""
    try:
        validated = _validate_completed_units(list(units) if isinstance(units, (list, tuple)) else [], ("plugins", "lords", "maps"))
        if validated is None:
            return False
        payload = json.dumps(
            {"version": 2, "token": token, "units": validated},
            ensure_ascii=True, sort_keys=True, separators=(",", ":"),
        ).encode()
        if len(payload) > MAX_COMPLETED_MANIFEST_BYTES:
            return False
        target = _completed_fallback_file(install, token)
        if is_reparse_point(target):
            return False
        atomic(target, payload)
        return True
    except (OSError, ValueError):
        return False


def _finalize_restored_session_file(install, record_path, expected_token, kernel):
    """Recover an already-restored session.json by writing per-store .completed manifests before removing it."""
    try:
        with DeleteTransaction(kernel=kernel) as txn:
            hf, info = txn.open_file(record_path)
            raw = read_locked_handle_bytes(kernel, hf, info, max_bytes=MAX_COMPLETED_MANIFEST_BYTES)
            if raw is None:
                return False
            record = _loads_strict_json(raw)
            if (
                not isinstance(record, dict)
                or not _is_session_restored(install, record)
                or record.get("token") != expected_token
            ):
                return False
            units = record.get("units") if isinstance(record.get("units"), list) else []
            if not _mark_session_completed(install, expected_token, units):
                return False
            return txn.commit_delete(files=[(hf, info)])
    except (OSError, ValueError, UnicodeDecodeError, RecursionError):
        return False


def _recover_completed_fallback_journals(install, protected_tokens, kernel):
    """Replay durable completed-<token>.json fallback journals into per-store .completed markers before deleting them."""
    try:
        sync_dir = child(install.game, SYNC)
        if not sync_dir.is_dir() or sync_dir.resolve() != sync_dir or is_reparse_point(sync_dir):
            return
        entries = list(sync_dir.iterdir())
    except (OSError, ValueError):
        return
    for entry in entries:
        match = COMPLETED_JOURNAL_RE.fullmatch(entry.name)
        if not match:
            continue
        token = match.group(1)
        if token in protected_tokens:
            continue
        try:
            if not entry.is_file() or is_reparse_point(entry) or entry.resolve() != entry:
                continue
            with DeleteTransaction(kernel=kernel) as txn:
                hf, info = txn.open_file(entry)
                raw = read_locked_handle_bytes(kernel, hf, info, max_bytes=MAX_COMPLETED_MANIFEST_BYTES)
                units = _read_completed_fallback(raw, token)
                if units is not None and _mark_session_completed(install, token, units):
                    txn.commit_delete(files=[(hf, info)])
        except (OSError, ValueError):
            continue


def _retry_completed_session_units(session_dir, allowed_areas, kernel):
    """Retry atomic disposal of transiently locked unmodified after/ or new/ units using the v2 .completed manifest."""
    marker = session_dir / SESSION_COMPLETED
    try:
        if is_reparse_point(marker) or marker.resolve() != marker:
            return False
    except OSError:
        return False
    with ExitStack() as stack:
        try:
            hf, info = open_locked_readonly_handle(marker, kernel=kernel)
        except OSError:
            return False
        stack.callback(kernel.CloseHandle, hf)
        raw = read_locked_handle_bytes(kernel, hf, info, max_bytes=MAX_COMPLETED_MANIFEST_BYTES)
        units = _read_completed_manifest(raw, allowed_areas)
        if units is None:
            return False
        for unit in units:
            base = (session_dir / "maps") if unit["area"] == "maps" else session_dir
            for sub in ("after", "new"):
                try:
                    copy_path = child(base / sub, unit["name"])
                    if copy_path.exists():
                        _discard_unchanged_unit_copy(copy_path, unit["files"], kernel)
                except (OSError, ValueError):
                    pass
    return True


def _lock_and_verify_completed_session(session_dir, allowed_areas, txn):
    """Lock empty allowed directories and .completed in a completed session dir inside txn; preserve remaining files/extra dirs."""
    walk_failed = False

    def on_error(_err):
        nonlocal walk_failed
        walk_failed = True

    allowed_dirs = {
        (), ("before",), ("after",), ("new",),
        ("maps",), ("maps", "before"), ("maps", "after"), ("maps", "new"),
    }
    marker_entry = None
    dir_entries = []
    staging_dir_entries = []
    try:
        for current, dirs, files in os.walk(session_dir, followlinks=False, onerror=on_error):
            if walk_failed:
                return None
            current_path = Path(current)
            if is_reparse_point(current_path):
                return None
            rel = tuple(p.casefold() for p in current_path.relative_to(session_dir).parts)
            if rel not in allowed_dirs:
                return None
            entry_pair = txn.open_dir(current_path)
            dir_entries.append(entry_pair)
            if rel in {("new",), ("maps", "new")}:
                staging_dir_entries.append(entry_pair)
            for name in dirs:
                if is_reparse_point(current_path / name):
                    return None
                if rel + (name.casefold(),) not in allowed_dirs:
                    return None
            for name in files:
                file_path = current_path / name
                if is_reparse_point(file_path):
                    return None
                if rel == () and name == SESSION_COMPLETED:
                    hf, info = txn.open_file(file_path)
                    raw = read_locked_handle_bytes(txn.kernel, hf, info, max_bytes=MAX_COMPLETED_MANIFEST_BYTES)
                    if _read_completed_manifest(raw, allowed_areas) is None:
                        return None
                    marker_entry = (hf, info)
                    continue
                # Any remaining file in before/, after/, new/, or maps/* is preserved fail-closed.
                return None
    except OSError:
        return None
    if walk_failed or marker_entry is None:
        return None
    return marker_entry, dir_entries, staging_dir_entries


def _discard_unchanged_unit_copy(copy_path, expected_files, kernel):
    """Atomically verify and delete an unchanged lobby unit copy (after/ or new/) inside a Windows KTM transaction."""
    if is_reparse_point(copy_path) or copy_path.resolve() != copy_path:
        return
    if copy_path.is_file():
        if set(expected_files) != {""}:
            return
        with DeleteTransaction(kernel=kernel) as txn:
            hf, info = txn.open_file(copy_path)
            data = read_locked_handle_bytes(kernel, hf, info, max_bytes=LIMIT)
            if data is not None and digest(data) == expected_files[""]:
                txn.commit_delete(files=[(hf, info)])
        return
    if not copy_path.is_dir():
        return
    with ExitStack() as watch_stack, DeleteTransaction(kernel=kernel) as txn:
        watch = watch_directory_tree(kernel, watch_stack, copy_path, subtree=True)
        if watch is None:
            return
        walk_failed = False

        def on_error(_err):
            nonlocal walk_failed
            walk_failed = True

        allowed_dirs = {()}
        for rel_key in expected_files:
            if rel_key:
                parts = rel_key.split("/")[:-1]
                for i in range(1, len(parts) + 1):
                    allowed_dirs.add(tuple(p.casefold() for p in parts[:i]))
        dir_entries = []
        locked_handles = []
        seen_names = set()
        for current, dirs, files in os.walk(copy_path, followlinks=False, onerror=on_error):
            if walk_failed:
                return
            current_path = Path(current)
            if is_reparse_point(current_path):
                return
            rel_dir = tuple(p.casefold() for p in current_path.relative_to(copy_path).parts)
            if rel_dir not in allowed_dirs:
                return
            dir_entries.append(txn.open_dir(current_path))
            for name in dirs:
                if is_reparse_point(current_path / name):
                    return
                if rel_dir + (name.casefold(),) not in allowed_dirs:
                    return
            for name in files:
                file_path = current_path / name
                if is_reparse_point(file_path) or file_path.resolve() != file_path:
                    return
                rel = file_path.relative_to(copy_path).as_posix()
                if rel not in expected_files:
                    return
                hf, info = txn.open_file(file_path)
                data = read_locked_handle_bytes(kernel, hf, info, max_bytes=LIMIT)
                if data is None or digest(data) != expected_files[rel]:
                    return
                seen_names.add(rel)
                locked_handles.append((hf, info))
        if walk_failed or seen_names != set(expected_files) or not directory_watch_clean(kernel, watch):
            return
        txn.commit_delete(files=locked_handles, dirs=dir_entries, watch=watch)


def prune_sessions(install, max_sessions=MAX_RETAINED_SESSIONS, preserve_tokens=()):
    """Prune positively completed old sessions/<token>/ folders using atomic KTM-transacted deletion."""
    if max_sessions < 0:
        raise ValueError("max_sessions must be non-negative.")
    if os.name != "nt":
        return 0
    try:
        kernel = _win32_file_lock_api()
    except OSError:
        return 0
    protected_tokens = set(preserve_tokens)
    try:
        record_path = session_file(install)
        if record_path.exists():
            if is_reparse_point(record_path):
                return 0
            with ExitStack() as session_stack:
                shf, sinfo = open_locked_readonly_handle(record_path, kernel=kernel)
                session_stack.callback(kernel.CloseHandle, shf)
                sraw = read_locked_handle_bytes(kernel, shf, sinfo, max_bytes=MAX_COMPLETED_MANIFEST_BYTES)
            if sraw is None:
                return 0
            record = _loads_strict_json(sraw)
            token = record.get("token") if isinstance(record, dict) else None
            if not isinstance(token, str) or not TOKEN_RE.fullmatch(token):
                return 0
            if _is_session_restored(install, record):
                if token not in protected_tokens:
                    if not _finalize_restored_session_file(install, record_path, token, kernel):
                        protected_tokens.add(token)
            else:
                protected_tokens.add(token)
    except (OSError, ValueError, UnicodeDecodeError, RecursionError):
        return 0

    _recover_completed_fallback_journals(install, protected_tokens, kernel)

    removed = 0
    for root_base, allowed_areas in ((install.game, ("plugins",)), (install.profile, ("lords", "maps"))):
        sessions_root = root_base / SYNC / "sessions"
        try:
            if not sessions_root.is_dir() or sessions_root.resolve() != sessions_root or is_reparse_point(sessions_root):
                continue
            entries = list(sessions_root.iterdir())
        except OSError:
            continue
        candidates = []
        for entry in entries:
            if not TOKEN_RE.fullmatch(entry.name) or entry.name in protected_tokens:
                continue
            try:
                if not entry.is_dir() or is_reparse_point(entry) or entry.resolve() != entry:
                    continue
                mtime = entry.stat().st_mtime
            except OSError:
                continue
            candidates.append((mtime, entry.name, entry))
        candidates.sort(key=lambda item: (item[0], item[1]), reverse=True)
        verified_seen = 0
        for _, _, entry in candidates:
            if not _retry_completed_session_units(entry, allowed_areas, kernel):
                continue
            try:
                with ExitStack() as watch_stack, DeleteTransaction(kernel=kernel) as txn:
                    watch = watch_directory_tree(kernel, watch_stack, entry, subtree=True)
                    if watch is None:
                        continue
                    verified = _lock_and_verify_completed_session(entry, allowed_areas, txn)
                    if verified is None or not directory_watch_clean(kernel, watch):
                        continue
                    verified_seen += 1
                    marker_entry, dir_entries, staging_dir_entries = verified
                    if verified_seen <= max_sessions:
                        if staging_dir_entries:
                            txn.commit_delete(dirs=staging_dir_entries, watch=watch)
                    else:
                        if txn.commit_delete(files=[marker_entry], dirs=dir_entries, watch=watch):
                            removed += 1
            except OSError:
                continue
    return removed


def _best_effort_prune_sessions(install, *, preserve_tokens=()):
    try:
        prune_sessions(install, preserve_tokens=preserve_tokens)
    except OSError:
        pass


def restore_locked(install, *, prune=True):
    path = session_file(install)
    if not path.exists():
        return
    record = json.loads(path.read_bytes())
    token = record.get("token") if isinstance(record, dict) else None
    if not isinstance(token, str) or not TOKEN_RE.fullmatch(token):
        raise ValueError("Invalid lobby session record.")
    restore_write_error = None
    if not _is_session_restored(install, record):
        for unit in reversed(record["changes"]):
            live, before, after, pending = unit_paths(install, unit, token)
            if before.exists() or (not unit["original"] and not pending.exists()):
                if live.exists() and not after.exists():
                    after.parent.mkdir(parents=True, exist_ok=True)
                    live.rename(after)
                if before.exists():
                    before.rename(live)
            # Keep changes made to lobby files in "after". Retrying restoration
            # must never move an already restored original.
        # Persist restored=True atomically BEFORE writing completion markers or unlinking
        # session.json so an interruption or retry never replays already-committed live moves.
        try:
            atomic(
                path,
                json.dumps({**record, "restored": True}, ensure_ascii=True, sort_keys=True, separators=(",", ":")).encode(),
            )
            record["restored"] = True
        except OSError as exc:
            restore_write_error = exc
    units = record.get("units") if isinstance(record.get("units"), list) else []
    # Persist completion state and expected hashes recoverably BEFORE unlinking session.json.
    markers_saved = _mark_session_completed(install, token, units)
    completion_persisted = markers_saved or _persist_completed_fallback(install, token, units)
    if restore_write_error is not None and not _has_all_store_completed_markers(install, token):
        if _persist_completed_fallback(install, token, units):
            completion_persisted = True
    unlinked = False
    if completion_persisted:
        try:
            path.unlink()
            unlinked = True
        except OSError:
            pass
    if restore_write_error is not None and not unlinked and not _is_session_restored(install, record):
        raise restore_write_error
    # Discard unchanged downloads and unmoved staging copies atomically via KTM
    # transactions using the session manifest. Isolate all post-commit path resolution,
    # probing, and cleanup errors so restore() can always refresh the offer.
    kernel = None
    if os.name == "nt":
        try:
            kernel = _win32_file_lock_api()
        except OSError:
            kernel = None
    if kernel is not None:
        empty_staging_dirs = set()
        for unit in units:
            try:
                _, _, after, pending = unit_paths(install, unit, token)
            except (OSError, ValueError, KeyError):
                continue
            try:
                if after.exists():
                    _discard_unchanged_unit_copy(after, unit["files"], kernel)
            except (OSError, ValueError):
                pass  # Restoration succeeded. A locked, edited, or ADS-bearing copy can be kept.
            try:
                if pending.exists():
                    empty_staging_dirs.add(pending.parent)
                    _discard_unchanged_unit_copy(pending, unit["files"], kernel)
                elif pending.parent.is_dir():
                    empty_staging_dirs.add(pending.parent)
            except (OSError, ValueError):
                pass
        if empty_staging_dirs:
            try:
                remove_empty_dirs_bottom_up(empty_staging_dirs, kernel=kernel)
            except OSError:
                pass
    if prune:
        _best_effort_prune_sessions(install)


def restore(install):
    with exclusive(install.profile):
        require_closed(install.game)
        restore_locked(install)
        snapshot(install)


def apply_pack(install, archive_path, expected):
    """Stage and verify all files before replacing any active units."""
    with exclusive(install.profile):
        check_game(install.game)
        require_closed(install.game)
        if archive_path.stat().st_size > LIMIT:
            raise ValueError("Lobby download is too large.")
        with open_bounded_zip(
            archive_path,
            max_cd_bytes=MAX_LOBBY_ZIP_CD_BYTES,
            max_entries=MAX_FILES + 1,
        ) as z:
            index = {item.filename: item for item in z.infolist()}
            if (len(index) > MAX_FILES + 1 or len(index) != len(z.infolist())
                    or "manifest.json" not in index
                    or index["manifest.json"].file_size > 2 * 1024 * 1024):
                raise ValueError("Invalid lobby archive index.")
            if any(item.compress_type not in (zipfile.ZIP_STORED, zipfile.ZIP_DEFLATED) for item in index.values()):
                raise ValueError("Unsupported lobby archive compression.")
            with z.open(index["manifest.json"]) as stream:
                raw = stream.read(2 * 1024 * 1024 + 1)
            if len(raw) > 2 * 1024 * 1024:
                raise ValueError("Lobby manifest is too large.")
            if digest(raw) != expected:
                raise ValueError("Lobby manifest differs from the host's offer.")
            manifest = validate_manifest(raw)
            if manifest["build"] != build_id(install):
                raise ValueError("Both players need the same Crusader game build.")
            wanted = {(u["area"], u["name"].casefold()): u for u in manifest["units"]}
            hashes = [h for u in wanted.values() for h in u["files"].values()]
            if set(index) != {"manifest.json"} | {"files/" + h for h in hashes} or sum(index["files/" + h].file_size for h in hashes) > LIMIT:
                raise ValueError("Invalid lobby archive contents or size.")
            official = {}
            if manifest.get("scenario"):
                with scenarios.Release() as release:
                    for unit in release.unit_manifests():
                        key = (unit["area"], unit["name"].casefold())
                        if key in wanted:
                            raise ValueError("Lobby data overlaps the bundled Six Keeps release.")
                        wanted[key] = unit
                    for name, (_, h) in release.markers.items():
                        wanted["maps", name.casefold()] = {"area": "maps", "name": name, "files": {"": h}}
                    for files in [*release.units.values(), release.markers]:
                        for member, h in files.values():
                            official[h] = release.archive.read(member)
            token = uuid.uuid4().hex
            dirs = set()
            staged_units = {}
            read_total = 0
            session_written = False
            committed = False
            try:
                for u in wanted.values():
                    _, _, _, pending = unit_paths(install, u, token)
                    dirs.add(pending.parent.parent)
                    written = {}
                    staged_units[u["area"], u["name"].casefold()] = (pending, written)
                    for relative, h in u["files"].items():
                        if h in official:
                            data = official[h]
                        else:
                            remaining = LIMIT - read_total
                            with z.open(index["files/" + h]) as stream:
                                data = stream.read(remaining + 1)
                            read_total += len(data)
                            if read_total > LIMIT:
                                raise ValueError("Invalid lobby archive contents or size.")
                        if digest(data) != h:
                            raise ValueError("Damaged lobby file: " + (relative or u["name"]))
                        dest = pending / relative if relative else pending
                        dest.parent.mkdir(parents=True, exist_ok=True)
                        dest.write_bytes(data)
                        written[relative] = h
                # A second lobby always builds on the player's own setup. Defer
                # session pruning until after the newly staged token commits.
                restore_locked(install, prune=False)
                prev_session = session_file(install)
                if prev_session.exists():
                    prev_raw = (
                        None
                        if is_reparse_point(prev_session)
                        else _read_bounded_file(prev_session, MAX_COMPLETED_MANIFEST_BYTES)
                    )
                    prev_record = _loads_strict_json(prev_raw) if prev_raw is not None else None
                    prev_token = prev_record.get("token") if isinstance(prev_record, dict) else None
                    if (
                        not isinstance(prev_token, str)
                        or not TOKEN_RE.fullmatch(prev_token)
                        or prev_token == token
                        or (
                            _has_pending_session_dirs(install, prev_token)
                            and not _has_completed_fallback(install, prev_token)
                            and not _has_all_store_completed_markers(install, prev_token)
                        )
                    ):
                        raise ValueError(
                            "Could not finish recording the previous lobby session for cleanup. "
                            "Retry after closing any program using the lobby folder."
                        )
                local = {(a, n.casefold()): n for a, n, _, _ in describe(install)}
                if not official:
                    local.pop(("plugins", scenarios.PLUGIN.casefold()), None)
                changes = []
                for key in sorted(set(local) | set(wanted)):
                    u = wanted.get(key)
                    name = u["name"] if u else local[key]
                    unit = {"area": key[0], "name": name}
                    live, _, _, _ = unit_paths(install, unit, token)
                    if live.exists() and key not in local and key[0] != "maps":
                        raise ValueError("A local file or folder already uses " + str(live))
                    unit["original"] = live.exists()
                    changes.append(unit)
                session_written = True
                atomic(session_file(install), json.dumps({"token": token, "changes": changes, "units": list(wanted.values()),
                                                         "scenario": manifest.get("scenario")}).encode())
                try:
                    for unit in changes:
                        live, before, _, new = unit_paths(install, unit, token)
                        if unit["original"]:
                            before.parent.mkdir(parents=True, exist_ok=True)
                            live.rename(before)
                        if new.exists():
                            live.parent.mkdir(parents=True, exist_ok=True)
                            new.rename(live)
                except BaseException:
                    restore_locked(install, prune=False)
                    raise
                committed = True
            finally:
                # Remove only manifest-verified unmodified staging files and empty
                # stream-free directories when committed, never journaled, or rolled
                # back; leave pending files intact if session.json awaits recovery.
                if committed or not session_written:
                    can_clean_staging = True
                else:
                    try:
                        can_clean_staging = not session_file(install).exists()
                    except (OSError, ValueError):
                        can_clean_staging = False
                if can_clean_staging:
                    kernel = None
                    if os.name == "nt":
                        try:
                            kernel = _win32_file_lock_api()
                        except OSError:
                            kernel = None
                    if kernel is not None:
                        for pending, written in staged_units.values():
                            if not written:
                                continue
                            try:
                                if pending.exists():
                                    _discard_unchanged_unit_copy(pending, written, kernel)
                            except (OSError, ValueError):
                                pass
                        empty_dirs = {base / "new" for base in dirs}
                        if not session_written:
                            empty_dirs.update(dirs)
                            for base in dirs:
                                if base.name == "maps":
                                    empty_dirs.add(base.parent)
                        try:
                            remove_empty_dirs_bottom_up(empty_dirs, kernel=kernel)
                        except OSError:
                            pass
            if committed:
                _best_effort_prune_sessions(install, preserve_tokens=(token,))


def prepare(install):
    """Build the bridge locally and refresh the pack before game startup."""
    check_game(install.game)
    with exclusive(install.profile):
        require_closed(install.game)
        record_path = session_file(install)
        if record_path.is_file() and not is_reparse_point(record_path):
            try:
                raw_record = _read_bounded_file(record_path, MAX_COMPLETED_MANIFEST_BYTES)
                if raw_record is not None and _is_session_restored(install, _loads_strict_json(raw_record)):
                    restore_locked(install, prune=False)
            except (OSError, ValueError, UnicodeDecodeError, RecursionError):
                pass
        with tempfile.TemporaryDirectory(prefix="crusader-lobby-") as tmp:
            stage = Path(tmp)
            runtime = runtime_files(install.game)
            for (_, name), payload in runtime.items():
                target = child(install.game, name)
                if not target.exists():
                    atomic(target, payload)
            destination = child(install.game, "BepInEx/plugins/" + BRIDGE)
            state = child(install.game, SYNC)
            source = ROOT / "ModLoader/LobbySync.cs"
            marker = state / "bridge.sha256"
            fingerprint = digest(source.read_bytes()) + build_id(install)
            if not (destination.is_file() and marker.is_file() and
                    marker.read_text() == fingerprint + digest(destination.read_bytes())):
                if destination.exists() and not marker.exists():
                    raise ValueError("A different file already uses " + str(destination))
                refs = [install.game / "BepInEx/core" / n for n in ["BepInEx.dll", "0Harmony.dll"]]
                refs += [install.game / DATA / "Managed" / (n + ".dll") for n in
                         ["Assembly-CSharp", "UnityEngine", "UnityEngine.CoreModule", "UnityEngine.IMGUIModule",
                          "com.rlabrecque.steamworks.net", "Noesis.NoesisGUI"]]
                exe = framework_dir() / "csc.exe"
                output = stage / BRIDGE
                subprocess.run([str(exe), "/nologo", "/target:library", "/optimize+", "/out:" + str(output)] +
                               ["/r:" + str(ref) for ref in refs] + [str(source)],
                               check=True, creationflags=NO_WINDOW)
                blob = output.read_bytes()
                atomic(destination, blob)
                atomic(marker, (fingerprint + digest(blob)).encode())
            # Paths are local configuration. No path from the network is executed.
            atomic(state / "helper.txt", (sys.executable + "\n" + str(ROOT / "ModLoader/lobby_helper.py")).encode())
            if build_id(install) == NATIVE_SHA256:
                with scenarios.Release() as release:
                    release.add_markers(install)
            snapshot(install)
            _best_effort_prune_sessions(install)
