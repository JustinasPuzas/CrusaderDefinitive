"""Fetch and activate a loader release from the locally configured catalog."""
import argparse
from contextlib import contextmanager
import hashlib
import json
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import time
from urllib.parse import urljoin, urlsplit
from urllib.request import build_opener, HTTPRedirectHandler
import uuid
import zipfile

from loader_release import ACTIVE, HERE, PROJECT, SOURCE, active_directory, current, release_info, version_tuple
from lobby_helper import launch_rejoin, wait_for_game
from lobby_sync import SYNC, atomic, child, prepare, restore, session_file
from manager import Installation, exclusive
from packages import safe_parts


CATALOG_LIMIT = 64 * 1024
ARCHIVE_LIMIT = 64 * 1024 * 1024
ARCHIVE_NAME = re.compile(r"Crusader-Mod-Loader-[0-9.]+\.zip")
REQUIRED = {"app.py", "loader_release.py", "loader_update.py", "lobby_helper.py", "lobby_sync.py",
            "LobbySync.cs", "LobbyCompatibility.cs", "LobbyLoaderUpdate.cs", "loader-release.json", "web/index.html"}


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        raise ValueError("The official update source redirected the request.")


def configured_source():
    if not SOURCE.is_file():
        return None
    value = SOURCE.read_text(encoding="utf-8-sig").strip()
    local = Path(value)
    if local.is_absolute() and not value.startswith(("\\\\", "//")):
        return local
    url = urlsplit(value)
    if url.scheme == "https" and url.hostname and not (url.username or url.password or url.query or url.fragment):
        return value
    raise ValueError("The loader's update catalog must be a local file or a direct HTTPS URL.")


@contextmanager
def open_source(location):
    if isinstance(location, Path):
        with location.open("rb") as stream:
            yield stream
    else:
        with build_opener(NoRedirect()).open(location, timeout=15) as stream:
            yield stream


def select_release(source, remote_min, remote_max):
    with open_source(source) as stream:
        raw = stream.read(CATALOG_LIMIT + 1)
    if len(raw) > CATALOG_LIMIT:
        raise ValueError("The loader update catalog is too large.")
    catalog = json.loads(raw)
    if not isinstance(catalog, dict) or catalog.get("schema") != 1 or not isinstance(catalog.get("releases"), list):
        raise ValueError("The official loader catalog has an unsupported format.")
    installed = version_tuple(current()["version"])
    choices = []
    for row in catalog["releases"]:
        info = release_info(row)
        version = version_tuple(info["version"])
        if version <= installed or info["protocolMin"] > remote_max or info["protocolMax"] < remote_min:
            continue
        name, size, sha = row.get("archive"), row.get("bytes"), row.get("sha256")
        if (not isinstance(name, str) or not ARCHIVE_NAME.fullmatch(name) or
                name != "Crusader-Mod-Loader-" + info["version"] + ".zip" or
                type(size) is not int or not 0 < size <= ARCHIVE_LIMIT or
                not isinstance(sha, str) or not re.fullmatch(r"[0-9a-f]{64}", sha)):
            raise ValueError("The official loader catalog contains an invalid archive entry.")
        choices.append((version, info, name, size, sha))
    if not choices:
        raise ValueError("The official source has no newer loader compatible with this lobby.")
    _, info, name, size, sha = max(choices, key=lambda row: row[0])
    location = source.parent / name if isinstance(source, Path) else urljoin(source, name)
    return info, location, size, sha


def extract_payload(archive, target, info):
    with zipfile.ZipFile(archive) as pack:
        entries = pack.infolist()
        if len(entries) > 1024 or sum(x.file_size for x in entries) > ARCHIVE_LIMIT:
            raise ValueError("The official loader archive exceeds the extraction limit.")
        seen = set()
        for item in entries:
            parts = safe_parts(item.orig_filename)
            mode = item.external_attr >> 16
            if (len(parts) < 2 or parts[0] != "ModLoader" or item.is_dir() or stat.S_ISLNK(mode)
                    or parts[1].casefold() in {"active-loader.json", "update-source.txt", "__pycache__"}
                    or item.filename.casefold() in seen):
                raise ValueError("The official loader archive contains an unsupported path.")
            seen.add(item.filename.casefold())
            destination = target.joinpath(*parts[1:])
            destination.parent.mkdir(parents=True, exist_ok=True)
            with pack.open(item) as reader, destination.open("xb") as writer:
                shutil.copyfileobj(reader, writer)
    if (not all((target / name).is_file() for name in REQUIRED)
            or release_info(json.loads((target / "loader-release.json").read_bytes())) != info):
        raise ValueError("The downloaded loader does not match the official catalog.")


def fetch(source, remote_min, remote_max, target, cancelled):
    info, location, size, expected = select_release(source, remote_min, remote_max)
    with tempfile.TemporaryDirectory(prefix="crusader-official-") as temporary:
        archive = Path(temporary) / "release.zip"
        seen = 0
        digest = hashlib.sha256()
        with open_source(location) as stream, archive.open("xb") as out:
            while True:
                if cancelled():
                    raise ValueError("Loader update cancelled.")
                block = stream.read(128 * 1024)
                if not block:
                    break
                seen += len(block)
                if seen > size:
                    raise ValueError("The official loader download is larger than expected.")
                digest.update(block)
                out.write(block)
        if seen != size or digest.hexdigest() != expected:
            raise ValueError("The loader download failed its size or SHA-256 check.")
        extract_payload(archive, target, info)
        return info


def stage_prepare(slot, game):
    python = Path(sys.executable)
    if python.name.casefold() == "pythonw.exe":
        python = python.with_name("python.exe")
    result = subprocess.run([str(python), "-B", str(slot / "loader_update.py"), "--prepare", str(game)],
                            cwd=PROJECT, capture_output=True, text=True, errors="replace",
                            timeout=120, creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode:
        details = (result.stderr or result.stdout).strip().splitlines()
        raise ValueError("Could not prepare the updated Steam bridge. " + (details[-1] if details else "Check the game installation."))


def activate(install, stage, info, lobby, prepare_candidate=stage_prepare, rejoin=launch_rejoin):
    slot = PROJECT / ("ModLoader-" + info["version"] + "-" + uuid.uuid4().hex[:12])
    folder = child(install.game, SYNC)
    with exclusive(PROJECT):
        if active_directory() != HERE:
            raise ValueError("The active loader changed. Open the loader again.")
        previous = ACTIVE.read_bytes() if ACTIVE.is_file() else None
        stage.rename(slot)
        try:
            prepare_candidate(slot, install.game)
            atomic(ACTIVE, json.dumps({"slot": slot.name}).encode())
            (folder / "mod-restart.txt").unlink(missing_ok=True)
            rejoin(folder, lobby)
        except BaseException:
            if previous is None:
                ACTIVE.unlink(missing_ok=True)
            else:
                atomic(ACTIVE, previous)
            try:
                prepare_candidate(HERE, install.game)
            except (OSError, ValueError, subprocess.SubprocessError):
                # If Steam started but has the DLL open, the next normal
                # launch prepares the previous bridge again.
                pass
            raise
    return slot


def prepare_after_shutdown(install):
    # A prior mod-sync helper can still be restoring this profile as Unity exits.
    for attempt in range(24):
        try:
            if session_file(install).exists():
                restore(install)
            prepare(install)
            return
        except ValueError as error:
            if attempt == 23 or "Another mod operation" not in str(error):
                raise
            time.sleep(0.5)


def update(args):
    install = Installation(args.game)
    folder = child(install.game, SYNC)
    request = child(folder, "update-" + args.request)
    status = request.with_suffix(".status")
    cancel = request.with_suffix(".cancel")
    commit = request.with_suffix(".commit")
    committed = False
    try:
        source = configured_source()
        if source is None:
            raise ValueError("No official update catalog is configured for this loader.")
        with tempfile.TemporaryDirectory(prefix="loader-stage-", dir=PROJECT) as pending:
            stage = Path(pending) / "payload"
            stage.mkdir()
            info = fetch(source, args.minimum, args.maximum, stage, cancel.is_file)
            if cancel.exists():
                return
            atomic(status, ("ready\n" + info["version"]).encode())
            deadline = time.monotonic() + 45
            while not commit.is_file() and not cancel.exists() and time.monotonic() < deadline:
                time.sleep(0.20)
            if cancel.exists():
                return
            if not commit.is_file():
                raise ValueError("The verified update timed out before restart. You can try again.")
            committed = True
            wait_for_game(args.pid, 120000)
            activate(install, stage, info, args.lobby)
    except Exception as exc:
        if not cancel.exists():
            message = "Loader update failed. " + str(exc)
            if committed:
                import ctypes
                ctypes.windll.user32.MessageBoxW(None, message, "Crusader Mod Loader", 16)
            else:
                atomic(status, ("error\n" + message).encode())
    finally:
        commit.unlink(missing_ok=True)
        if committed or cancel.exists():
            status.unlink(missing_ok=True)
        cancel.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--prepare", type=Path, help=argparse.SUPPRESS)
    parser.add_argument("--game", type=Path)
    parser.add_argument("--pid", type=int)
    parser.add_argument("--lobby", type=int)
    parser.add_argument("--request")
    parser.add_argument("--minimum", type=int)
    parser.add_argument("--maximum", type=int)
    args = parser.parse_args()
    if args.prepare:
        prepare_after_shutdown(Installation(args.prepare))
        return
    if (args.game is None or not re.fullmatch(r"[0-9a-f]{32}", args.request or "") or
            not 0 < (args.lobby or 0) < 2**64 or not (args.pid or 0) > 0 or
            args.minimum is None or args.maximum is None or not 1 <= args.minimum <= args.maximum <= 999):
        parser.error("Invalid loader update request.")
    update(args)


if __name__ == "__main__":
    main()
