"""Prepare a reproducible lobby pack and temporarily activate it on a guest PC."""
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
import time
import uuid
import zipfile

from manager import (
    DATA, GAME_EXE, LOBBY_SESSION_FILE, STORE,
    Installation, check_game, exclusive, require_closed, runtime_files,
)
from Shared.game import NATIVE_SHA256, default_profile, find_game_matches, framework_dir
import steam_scenarios as scenarios
from packages import LIBRARY, ROOT, LORD_EXTENSIONS, library, safe_parts


BRIDGE = "CrusaderLobbySync.dll"
SYNC = LOBBY_SESSION_FILE.parent
LIMIT = 256 * 1024 * 1024
MAX_FILES = 4096
MAX_UNITS = 256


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
    if path.resolve() != path or getattr(path.stat(), "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
        raise ValueError("Linked files cannot be shared or replaced: " + str(path))
    return path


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
        if "units" in record:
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


def validate_manifest(raw):
    if len(raw) > 2 * 1024 * 1024:
        raise ValueError("Lobby manifest is too large.")
    manifest = json.loads(raw)
    sha = re.compile("[0-9a-f]{64}")
    if (not isinstance(manifest, dict) or manifest.get("version") not in (1, 2) or
        not isinstance(manifest.get("build"), str) or not sha.fullmatch(manifest["build"]) or
        not isinstance(manifest.get("units"), list) or len(manifest["units"]) > MAX_UNITS):
        raise ValueError("Unsupported lobby pack.")
    if manifest["version"] == 2:
        if manifest.get("scenario") != scenarios.RELEASE or manifest["build"] != NATIVE_SHA256:
            raise ValueError("Install the same Steam loader release as the host for this 1600 scenario.")
    elif "scenario" in manifest:
        raise ValueError("Unsupported lobby scenario.")
    seen = set()
    count = 0
    for unit in manifest["units"]:
        area, name, files = unit["area"], unit["name"], unit["files"]
        valid_name(area, name)
        if area == "maps" or (area == "plugins" and name.casefold() == scenarios.PLUGIN.casefold()):
            raise ValueError("Six Keeps files must come from the local Steam loader release.")
        key = (area, name.casefold())
        if key in seen or not isinstance(files, dict) or not files:
            raise ValueError("Invalid or duplicate lobby mod.")
        seen.add(key)
        count += len(files)
        paths = {f.casefold() for f in files}
        if count > MAX_FILES or len(paths) != len(files):
            raise ValueError("Too many or duplicate lobby files.")
        if "" in files and (len(files) != 1 or area != "plugins" or not name.lower().endswith(".dll")):
            raise ValueError("Expected a standalone plugin DLL.")
        for f, h in files.items():
            if f:
                parts = safe_parts(f)
                if parts[-1].casefold() == "captain-install.json":
                    raise ValueError("A lobby pack cannot supply local installer receipts.")
                if parts[-1].casefold() == BRIDGE.casefold():
                    raise ValueError("A lobby pack cannot supply the sync bridge.")
                if any("/".join(parts[:i]).casefold() in paths for i in range(1, len(parts))):
                    raise ValueError("File and directory names collide.")
                if area == "lords" and (len(parts) != 1 or Path(f).suffix.lower() not in LORD_EXTENSIONS):
                    raise ValueError("Unexpected custom lord file.")
            if not isinstance(h, str) or not sha.fullmatch(h):
                raise ValueError("Invalid file hash.")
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
    for name in ("out.zip", "offer.txt", "wide.zip", "wide-offer.txt", "wide-maps.txt"):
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
        wide = location / "wide-offer.txt"
        supported = build_id(install) == NATIVE_SHA256
        if supported:
            with scenarios.Release() as release:
                # All clients know the preview names, including an unprepared guest.
                atomic(location / "wide-maps.txt", "\n".join(Path(n).stem for n in release.markers).encode())
                if release.ready(install):
                    signature, _ = write_pack(install, pending, scenario=release)
                    os.replace(pending, location / "wide.zip")
                    atomic(wide, signature.encode())
                    return
        wide.unlink(missing_ok=True)
        (location / "wide.zip").unlink(missing_ok=True)
        if not supported:
            (location / "wide-maps.txt").unlink(missing_ok=True)


def session_file(install):
    return child(install.game, LOBBY_SESSION_FILE)


def active_sessions_file(profile):
    return child(Path(profile), SYNC / "active-sessions.json")


def _matches_default_profile(profile):
    try:
        return Path(profile).resolve() == default_profile().resolve()
    except (KeyError, OSError):
        return False


def _read_active_sessions(profile):
    path = active_sessions_file(profile)
    try:
        if not path.is_file():
            return []
        data = json.loads(path.read_bytes())
        return [item for item in data if isinstance(item, str) and item.strip()] if isinstance(data, list) else []
    except (OSError, ValueError, UnicodeError):
        return []


def _write_active_sessions(profile, entries):
    path = active_sessions_file(profile)
    if not entries:
        try:
            path.unlink(missing_ok=True)
        except OSError:
            pass
        return
    atomic(path, json.dumps(entries).encode())


def _is_pending_game(game):
    try:
        return Path(game).is_dir() and (Path(game) / LOBBY_SESSION_FILE).is_file()
    except OSError:
        return False


def _record_active_session(install):
    target = str(install.game.resolve())
    target_key = os.path.normcase(target)
    kept = []
    for raw in _read_active_sessions(install.profile):
        try:
            resolved = Path(raw).resolve()
        except OSError:
            continue
        if os.path.normcase(str(resolved)) == target_key or not _is_pending_game(resolved):
            continue
        kept.append(str(resolved))
    kept.append(target)
    _write_active_sessions(install.profile, kept)


def _clear_active_session(install):
    target_key = os.path.normcase(str(install.game.resolve()))
    kept = []
    for raw in _read_active_sessions(install.profile):
        try:
            resolved = Path(raw).resolve()
        except OSError:
            continue
        if os.path.normcase(str(resolved)) == target_key or not _is_pending_game(resolved):
            continue
        kept.append(str(resolved))
    _write_active_sessions(install.profile, kept)


def _session_record(game):
    try:
        data = json.loads((game / LOBBY_SESSION_FILE).read_bytes())
        return data if isinstance(data, dict) else {}
    except (OSError, ValueError, UnicodeError):
        return {}


def _backup_unit_path(profile, token, area, name):
    if not (isinstance(token, str) and re.fullmatch("[0-9a-f]{32}", token)):
        return None
    try:
        valid_name(area, name)
    except ValueError:
        return None
    base = child(profile, SYNC / "sessions" / token)
    if area == "maps":
        base = child(base, "maps")
    return child(base / "before", name)


def _unit_matches_backup(backup_path, expected_files):
    if not backup_path.exists() or not isinstance(expected_files, dict) or not expected_files:
        return False
    try:
        if backup_path.is_dir():
            names = [p.relative_to(backup_path).as_posix() for p in backup_path.rglob("*") if p.is_file()]
        else:
            names = [""]
        if set(names) != set(expected_files):
            return False
        return all(
            digest(checked(backup_path / n if n else backup_path).read_bytes()) == expected_files[n]
            for n in names
        )
    except (OSError, ValueError):
        return False


def _happened_after(later_rec, earlier_rec, profile):
    """Return True when later_rec's shared-profile backups/changes depend on earlier_rec having run first."""
    later_token = later_rec.get("token")
    later_changes = {
        (u.get("area"), str(u.get("name", "")).casefold()): u
        for u in later_rec.get("changes", [])
        if isinstance(u, dict) and u.get("area") in ("lords", "maps")
    }
    earlier_units = {
        (u.get("area"), str(u.get("name", "")).casefold()): u
        for u in earlier_rec.get("units", [])
        if isinstance(u, dict) and u.get("area") in ("lords", "maps")
    }
    earlier_changes = {
        (u.get("area"), str(u.get("name", "")).casefold()): u
        for u in earlier_rec.get("changes", [])
        if isinstance(u, dict) and u.get("area") in ("lords", "maps")
    }
    for key, unit in earlier_units.items():
        change = later_changes.get(key)
        if not (change and change.get("original")):
            continue
        # Rule 1: exact backup match or Rule 3: earlier created the unit from scratch and later backed it up.
        earlier_change = earlier_changes.get(key)
        if earlier_change is not None and not earlier_change.get("original"):
            return True
        backup = _backup_unit_path(profile, later_token, unit["area"], change["name"])
        if backup is not None and _unit_matches_backup(backup, unit.get("files")):
            return True
    for u in earlier_rec.get("changes", []):
        if not isinstance(u, dict) or u.get("area") not in ("lords", "maps") or not u.get("original"):
            continue
        key = (u["area"], str(u.get("name", "")).casefold())
        if key in earlier_units:
            continue
        later_change = later_changes.get(key)
        if later_change is not None and not later_change.get("original"):
            return True
    return False


def pending_lobby_games(install=None, *, profile=None):
    """Return pending lobby-sync game directories for this player profile in safe LIFO restore order."""
    if profile is None:
        if install is not None:
            resolved_profile = install.profile
        else:
            try:
                resolved_profile = default_profile().resolve()
            except (KeyError, OSError):
                resolved_profile = None
    else:
        resolved_profile = Path(profile).resolve()

    candidates = []
    seen = set()

    def add(path):
        try:
            resolved = Path(path).resolve()
        except OSError:
            return
        if not _is_pending_game(resolved):
            return
        key = os.path.normcase(str(resolved))
        if key not in seen:
            seen.add(key)
            candidates.append(resolved)

    if install is not None:
        add(install.game)
    active_index = {}
    if resolved_profile is not None:
        for idx, raw in enumerate(_read_active_sessions(resolved_profile)):
            try:
                resolved = Path(raw).resolve()
            except OSError:
                continue
            active_index[os.path.normcase(str(resolved))] = idx
            add(resolved)
    if resolved_profile is None or _matches_default_profile(resolved_profile):
        for match in find_game_matches((LOBBY_SESSION_FILE,)):
            add(match)

    if len(candidates) <= 1:
        return candidates

    records = [_session_record(g) for g in candidates]
    ranks = []
    for g, rec in zip(candidates, records):
        stack_pos = active_index.get(os.path.normcase(str(g)), -1)
        created = rec.get("created_at_ns") if type(rec.get("created_at_ns")) is int else 0
        try:
            mtime = (g / LOBBY_SESSION_FILE).stat().st_mtime_ns
        except OSError:
            mtime = 0
        ranks.append((stack_pos, created, mtime, os.path.normcase(str(g))))

    deps = [set() for _ in candidates]
    if resolved_profile is not None:
        for i in range(len(candidates)):
            for j in range(len(candidates)):
                if i == j:
                    continue
                if (_happened_after(records[i], records[j], resolved_profile)
                        and not _happened_after(records[j], records[i], resolved_profile)):
                    # i happened after j, so i must be restored before j.
                    deps[j].add(i)

    ordered = []
    remaining = set(range(len(candidates)))
    while remaining:
        ready = [i for i in remaining if not (deps[i] & remaining)]
        pick_idx = max(ready if ready else remaining, key=lambda i: ranks[i])
        ordered.append(candidates[pick_idx])
        remaining.remove(pick_idx)
    return ordered


def trusted_hosts(install):
    folder = child(install.game, SYNC)
    return [child(folder, path.name) for path in folder.glob("trusted-*-*.txt")
            if re.fullmatch(r"trusted-[0-9]{1,20}-[0-9]{1,20}\.txt", path.name) and path.is_file()]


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


def restore_locked(install):
    path = session_file(install)
    if not path.exists():
        _clear_active_session(install)
        return
    pending = pending_lobby_games(install)
    if pending and pending[0] != install.game:
        raise ValueError(
            "Restore the newer lobby sync session in " + str(pending[0])
            + " before restoring " + str(install.game) + "."
        )
    record = json.loads(path.read_bytes())
    for unit in reversed(record["changes"]):
        live, before, after, pending = unit_paths(install, unit, record["token"])
        if before.exists() or (not unit["original"] and not pending.exists()):
            if live.exists() and not after.exists():
                after.parent.mkdir(parents=True, exist_ok=True)
                live.rename(after)
            if before.exists():
                before.rename(live)
        # Keep changes made to lobby files in "after". Retrying restoration
        # must never move an already restored original.
    path.unlink()
    _clear_active_session(install)
    # Discard unchanged downloads. Keep only session copies with player edits.
    for unit in record.get("units", []):
        _, _, after, _ = unit_paths(install, unit, record["token"])
        if not after.exists():
            continue
        try:
            names = [p.relative_to(after).as_posix() for p in after.rglob("*") if p.is_file()] if after.is_dir() else [""]
            if set(names) == set(unit["files"]) and all(
                digest(checked(after / n if n else after).read_bytes()) == unit["files"][n] for n in names
            ):
                if after.is_dir():
                    shutil.rmtree(after)
                else:
                    after.unlink()
        except (OSError, ValueError):
            pass  # Restoration succeeded. A locked session copy can be kept.


def restore(install):
    with exclusive(install.profile):
        pending = pending_lobby_games(install)
        targets = pending if pending else [install.game]
        for game in targets:
            require_closed(game)
        for game in targets:
            target = install if game == install.game else Installation(game, install.profile)
            restore_locked(target)
            snapshot(target)


def apply_pack(install, archive_path, expected):
    """Stage and verify all files before replacing any active units."""
    with exclusive(install.profile):
        check_game(install.game)
        require_closed(install.game)
        if archive_path.stat().st_size > LIMIT:
            raise ValueError("Lobby download is too large.")
        with zipfile.ZipFile(archive_path) as z:
            index = {item.filename: item for item in z.infolist()}
            if len(index) > MAX_FILES + 1 or len(index) != len(z.infolist()) or index["manifest.json"].file_size > 2*1024*1024:
                raise ValueError("Invalid lobby archive index.")
            raw = z.read("manifest.json")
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
            try:
                for u in wanted.values():
                    _, _, _, pending = unit_paths(install, u, token)
                    dirs.add(pending.parent.parent)
                    for relative, h in u["files"].items():
                        data = official[h] if h in official else z.read("files/" + h)
                        if digest(data) != h:
                            raise ValueError("Damaged lobby file: " + (relative or u["name"]))
                        dest = pending / relative if relative else pending
                        dest.parent.mkdir(parents=True, exist_ok=True)
                        dest.write_bytes(data)
                # A second lobby always builds on the player's own setup, including any pending
                # session left by another game installation sharing this player profile.
                prior_pending = pending_lobby_games(install)
                for prior_game in prior_pending:
                    require_closed(prior_game)
                for prior_game in prior_pending:
                    prior_install = install if prior_game == install.game else Installation(prior_game, install.profile)
                    restore_locked(prior_install)
                    if prior_game != install.game:
                        snapshot(prior_install)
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
                atomic(session_file(install), json.dumps({"token": token, "changes": changes, "units": list(wanted.values()),
                                                         "scenario": manifest.get("scenario"),
                                                         "created_at_ns": time.time_ns()}).encode())
                _record_active_session(install)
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
                    restore_locked(install)
                    raise
            finally:
                # Uncommitted staging data is disposable. Never remove a backup.
                for base in dirs:
                    staging = base / "new"
                    if staging.is_dir():
                        shutil.rmtree(staging)


def prepare(install):
    """Build the bridge locally and refresh the pack before game startup."""
    check_game(install.game)
    with exclusive(install.profile):
        require_closed(install.game)
        other_pending = [g for g in pending_lobby_games(install) if g != install.game]
        if other_pending:
            raise ValueError(
                "Restore your own mods in the loader before changing this lobby setup ("
                + ", ".join(str(p) for p in other_pending) + ")."
            )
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
                               ["/r:" + str(ref) for ref in refs] + [str(source)], check=True)
                blob = output.read_bytes()
                atomic(destination, blob)
                atomic(marker, (fingerprint + digest(blob)).encode())
            # Paths are local configuration. No path from the network is executed.
            atomic(state / "helper.txt", (sys.executable + "\n" + str(ROOT / "ModLoader/lobby_helper.py")).encode())
            if build_id(install) == NATIVE_SHA256:
                with scenarios.Release() as release:
                    release.add_markers(install)
            snapshot(install)
