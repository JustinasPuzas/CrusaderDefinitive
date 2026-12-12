"""Prepare a reproducible lobby pack and temporarily activate it on a guest PC."""
from collections import namedtuple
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
from Shared.game import NATIVE_SHA256, default_profile, find_all_games, framework_dir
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


PendingSessions = namedtuple("PendingSessions", ("available", "unavailable", "unresolved", "ambiguous_order"))
SessionInfo = namedtuple("SessionInfo", ("game", "sequence", "created_at_ns", "mtime_ns", "profile_keys"))


def session_file(install):
    return child(install.game, LOBBY_SESSION_FILE)


def active_sessions_file(profile):
    return child(Path(profile), SYNC / "active-sessions.json")


def _matches_default_profile(profile):
    try:
        return Path(profile).resolve() == default_profile().resolve()
    except (KeyError, OSError):
        return False


def _probe_game_session(game):
    """Classify a game path as 'pending', 'cleared', 'unreadable', or 'unavailable'."""
    path = Path(game)
    try:
        if not stat.S_ISDIR(os.stat(path).st_mode):
            return "unavailable"
    except OSError:
        return "unavailable"
    session = path / LOBBY_SESSION_FILE
    try:
        st = os.stat(session)
    except FileNotFoundError:
        try:
            if stat.S_ISREG(os.stat(path / GAME_EXE).st_mode):
                return "cleared"
        except OSError:
            return "unavailable"
        return "unavailable"
    except (NotADirectoryError, PermissionError):
        return "unreadable"
    except OSError:
        return "unavailable"
    return "pending" if stat.S_ISREG(st.st_mode) else "unreadable"


def _read_ledger(profile):
    """Return (next_seq, entries, error_message). Distinguishes absent ledger from unreadable/malformed."""
    path = active_sessions_file(profile)
    try:
        st = os.stat(path)
    except FileNotFoundError:
        return 1, [], None
    except OSError as exc:
        return 1, [], f"Lobby recovery ledger {path} cannot be accessed ({exc})."
    if not stat.S_ISREG(st.st_mode):
        return 1, [], f"Lobby recovery ledger {path} is not a regular file."
    try:
        data = json.loads(path.read_bytes())
    except (OSError, ValueError, UnicodeError, RecursionError) as exc:
        return 1, [], f"Lobby recovery ledger {path} is unreadable or damaged ({exc})."

    next_seq = 1
    entries = []
    if isinstance(data, list):
        for item in data:
            if not (isinstance(item, str) and item.strip()):
                return 1, [], f"Lobby recovery ledger {path} contains an invalid game entry."
            entries.append({"game": item, "token": None, "sequence": None})
        return next_seq, entries, None

    if not isinstance(data, dict) or not isinstance(data.get("sessions"), list):
        return 1, [], f"Lobby recovery ledger {path} has an invalid structure."
    if "next_sequence" in data:
        if type(data["next_sequence"]) is not int or data["next_sequence"] <= 0:
            return 1, [], f"Lobby recovery ledger {path} has an invalid sequence counter."
        next_seq = data["next_sequence"]
    for item in data["sessions"]:
        if not isinstance(item, dict):
            return 1, [], f"Lobby recovery ledger {path} contains a malformed session entry."
        game_str = item.get("game")
        if not (isinstance(game_str, str) and game_str.strip()):
            return 1, [], f"Lobby recovery ledger {path} contains an invalid game path."
        token = item.get("token")
        if token is not None and not (isinstance(token, str) and re.fullmatch("[0-9a-f]{32}", token)):
            return 1, [], f"Lobby recovery ledger {path} contains an invalid session token."
        seq = item.get("sequence")
        if seq is not None and (type(seq) is not int or seq <= 0):
            return 1, [], f"Lobby recovery ledger {path} contains an invalid session sequence."
        if seq is not None and seq >= next_seq:
            next_seq = seq + 1
        entries.append({"game": game_str, "token": token, "sequence": seq})
    return next_seq, entries, None


def _write_ledger(profile, next_seq, entries):
    path = active_sessions_file(profile)
    if not entries:
        try:
            path.unlink(missing_ok=True)
        except OSError:
            pass
        return
    atomic(path, json.dumps({"next_sequence": max(1, int(next_seq)), "sessions": entries}).encode())


def _norm_game_str(path):
    try:
        return str(Path(path).resolve())
    except OSError:
        return os.path.normpath(str(path))


def _update_ledger(profile, target_game, *, add_entry=None):
    next_seq, entries, ledger_err = _read_ledger(profile)
    if ledger_err:
        raise ValueError(ledger_err)
    target = _norm_game_str(target_game)
    target_key = os.path.normcase(target)
    kept = []
    for entry in entries:
        entry_game = _norm_game_str(entry["game"])
        if os.path.normcase(entry_game) == target_key:
            continue
        # Retain pending, unavailable, and unreadable entries; prune ONLY confirmed cleared installs.
        if _probe_game_session(entry_game) == "cleared":
            continue
        kept.append({"game": entry_game, "token": entry["token"], "sequence": entry["sequence"]})
    if add_entry is not None:
        kept.append(add_entry)
        seq = add_entry.get("sequence")
        if type(seq) is int and seq >= next_seq:
            next_seq = seq + 1
    _write_ledger(profile, next_seq, kept)


def _record_active_session(install, token, sequence):
    _update_ledger(
        install.profile,
        install.game,
        add_entry={"game": _norm_game_str(install.game), "token": token, "sequence": sequence},
    )


def _clear_active_session(install):
    _update_ledger(install.profile, install.game)


def _read_session_record(game):
    """Return (record_dict, error_message). Validates token, changes, units, scenario, sequence, and created_at_ns."""
    path = Path(game) / LOBBY_SESSION_FILE
    try:
        data = json.loads(path.read_bytes())
    except (OSError, ValueError, UnicodeError, RecursionError) as exc:
        return None, f"Lobby sync journal {path} is unreadable or damaged ({exc})."
    if not isinstance(data, dict):
        return None, f"Lobby sync journal {path} must be a JSON object."
    token = data.get("token")
    if not (isinstance(token, str) and re.fullmatch("[0-9a-f]{32}", token)):
        return None, f"Lobby sync journal {path} has an invalid token."
    changes = data.get("changes")
    if not isinstance(changes, list):
        return None, f"Lobby sync journal {path} is missing its change list."
    for unit in changes:
        if not isinstance(unit, dict):
            return None, f"Lobby sync journal {path} contains a malformed change entry."
        area, name = unit.get("area"), unit.get("name")
        if area not in ("plugins", "lords", "maps") or not isinstance(name, str) or type(unit.get("original")) is not bool:
            return None, f"Lobby sync journal {path} contains an invalid unit change."
        try:
            valid_name(area, name)
        except ValueError as exc:
            return None, f"Lobby sync journal {path} contains an invalid unit name ({exc})."
    if "units" in data:
        units = data["units"]
        if not isinstance(units, list):
            return None, f"Lobby sync journal {path} has an invalid unit manifest list."
        for unit in units:
            if not isinstance(unit, dict):
                return None, f"Lobby sync journal {path} contains a malformed unit manifest entry."
            area, name, files = unit.get("area"), unit.get("name"), unit.get("files")
            if area not in ("plugins", "lords", "maps") or not isinstance(name, str) or not isinstance(files, dict):
                return None, f"Lobby sync journal {path} contains an invalid unit manifest entry."
            try:
                valid_name(area, name)
                for rel, digest_hex in files.items():
                    if not isinstance(rel, str):
                        raise ValueError("invalid relative file path")
                    if rel:
                        safe_parts(rel)
                    if not (isinstance(digest_hex, str) and re.fullmatch("[0-9a-f]{64}", digest_hex)):
                        raise ValueError("invalid file hash")
            except ValueError as exc:
                return None, f"Lobby sync journal {path} contains an invalid unit manifest ({exc})."
    if "scenario" in data and data["scenario"] is not None and not isinstance(data["scenario"], str):
        return None, f"Lobby sync journal {path} has an invalid scenario identifier."
    seq = data.get("sequence")
    if seq is not None and (type(seq) is not int or seq <= 0):
        return None, f"Lobby sync journal {path} has an invalid sequence."
    created = data.get("created_at_ns")
    if created is not None and (type(created) is not int or created <= 0):
        return None, f"Lobby sync journal {path} has an invalid timestamp."
    return data, None


def remember_pending_session(install):
    """Index a visible pending or unreadable journal in the shared-profile ledger without fabricating sequence order."""
    if install is None:
        return
    status = _probe_game_session(install.game)
    if status not in ("pending", "unreadable"):
        return
    target = _norm_game_str(install.game)
    target_key = os.path.normcase(target)
    token = None
    seq = None
    if status == "pending":
        rec, rec_err = _read_session_record(install.game)
        if rec is not None and not rec_err:
            token = rec["token"]
            seq = rec.get("sequence")
    _, existing, ledger_err = _read_ledger(install.profile)
    if ledger_err:
        return
    for entry in existing:
        if (os.path.normcase(_norm_game_str(entry["game"])) == target_key
                and entry["token"] == token and entry["sequence"] == seq):
            return
    with exclusive(install.profile):
        if _probe_game_session(install.game) not in ("pending", "unreadable"):
            return
        if _read_ledger(install.profile)[2]:
            return
        _record_active_session(install, token, seq)


def inspect_pending_sessions(install=None, *, profile=None):
    """Discover pending/unavailable/unresolved lobby sessions for this profile and establish authoritative LIFO order."""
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

    available = []
    unavailable = []
    unresolved = []
    seen_avail = set()
    seen_unavail = set()
    seen_unres = set()
    ledger_meta = {}

    def add_available(path):
        resolved = Path(_norm_game_str(path))
        key = os.path.normcase(str(resolved))
        if key not in seen_avail:
            seen_avail.add(key)
            available.append(resolved)

    def add_unavailable(path):
        resolved = Path(_norm_game_str(path))
        key = os.path.normcase(str(resolved))
        if key not in seen_avail and key not in seen_unavail:
            seen_unavail.add(key)
            unavailable.append(resolved)

    def add_unresolved(msg):
        if msg not in seen_unres:
            seen_unres.add(msg)
            unresolved.append(msg)

    def inspect_candidate(path, *, track_unavailable=False):
        status = _probe_game_session(path)
        if status == "pending":
            add_available(path)
        elif status == "unreadable":
            add_unresolved(
                f"Lobby sync journal {Path(_norm_game_str(path)) / LOBBY_SESSION_FILE} cannot be read. "
                "Inspect .crusader-mod-loader/lobby before changing or restoring mods."
            )
        elif status == "unavailable" and track_unavailable:
            add_unavailable(path)

    if install is not None:
        inspect_candidate(install.game)

    if resolved_profile is not None:
        _, entries, ledger_err = _read_ledger(resolved_profile)
        if ledger_err:
            add_unresolved(ledger_err)
        for entry in entries:
            norm = _norm_game_str(entry["game"])
            ledger_meta[os.path.normcase(norm)] = entry
            inspect_candidate(norm, track_unavailable=True)

    if resolved_profile is None or _matches_default_profile(resolved_profile):
        for match in find_all_games(require_managed=False):
            inspect_candidate(match)

    records = []
    for g in available:
        rec, rec_err = _read_session_record(g)
        if rec_err:
            add_unresolved(rec_err)
        records.append(rec)

    if unresolved or len(available) <= 1:
        return PendingSessions(available, unavailable, unresolved, None)

    infos = []
    for g, rec in zip(available, records):
        key = os.path.normcase(str(g))
        rec_token = rec["token"]
        seq = rec.get("sequence")
        if seq is None:
            meta = ledger_meta.get(key)
            if meta and meta["sequence"] is not None and (meta["token"] is None or meta["token"] == rec_token):
                seq = meta["sequence"]
        created = rec.get("created_at_ns")
        try:
            mtime = (g / LOBBY_SESSION_FILE).stat().st_mtime_ns
        except OSError:
            mtime = 0
        pkeys = frozenset(
            (u["area"], u["name"].casefold())
            for u in rec["changes"]
            if u["area"] in ("lords", "maps")
        )
        infos.append(SessionInfo(g, seq, created, mtime, pkeys))

    def _authoritative_newer(a, b):
        """Establish order for overlapping sessions using ONE single authority for validation and sorting."""
        if a.sequence is not None and b.sequence is not None and a.sequence != b.sequence:
            return a if a.sequence > b.sequence else b
        if a.created_at_ns is not None and b.created_at_ns is not None and a.created_at_ns != b.created_at_ns:
            return a if a.created_at_ns > b.created_at_ns else b
        return None

    edges = {i: set() for i in range(len(infos))}
    indegree = [0] * len(infos)
    ambiguous_msg = (
        "Multiple overlapping lobby sync sessions cannot be ordered safely ("
        + ", ".join(str(info.game) for info in infos)
        + "). Both backups have been kept intact; inspect .crusader-mod-loader/lobby/sessions "
        "before restoring manually."
    )
    for i in range(len(infos)):
        for j in range(i + 1, len(infos)):
            if not (infos[i].profile_keys & infos[j].profile_keys):
                continue
            winner = _authoritative_newer(infos[i], infos[j])
            if winner is None:
                return PendingSessions(available, unavailable, [], ambiguous_msg)
            newer, older = (i, j) if winner is infos[i] else (j, i)
            if older not in edges[newer]:
                edges[newer].add(older)
                indegree[older] += 1

    # Topological sort ensures final restore order strictly obeys every overlapping authority edge.
    ready = [i for i in range(len(infos)) if indegree[i] == 0]
    ordered_indices = []
    while ready:
        ready.sort(
            key=lambda i: (
                infos[i].sequence or 0,
                infos[i].created_at_ns or 0,
                infos[i].mtime_ns,
                os.path.normcase(str(infos[i].game)),
            ),
            reverse=True,
        )
        current = ready.pop(0)
        ordered_indices.append(current)
        for nxt in edges[current]:
            indegree[nxt] -= 1
            if indegree[nxt] == 0:
                ready.append(nxt)
    if len(ordered_indices) != len(infos):
        return PendingSessions(available, unavailable, [], ambiguous_msg)
    return PendingSessions([infos[i].game for i in ordered_indices], unavailable, [], None)


def session_blocking_issues(state, *, unavailable_action="changing mods"):
    """Return blocking issue messages for unresolved metadata, unavailable drives, or ambiguous order."""
    issues = []
    if state.unresolved:
        issues.extend(state.unresolved)
    if state.unavailable:
        issues.append(
            f"Reconnect or make available the game folder with the pending lobby sync session "
            f"before {unavailable_action}: " + ", ".join(str(p) for p in state.unavailable) + "."
        )
    if state.ambiguous_order:
        issues.append(state.ambiguous_order)
    return issues


def _require_clean_recovery_state(state, *, unavailable_action="changing mods"):
    issues = session_blocking_issues(state, unavailable_action=unavailable_action)
    if issues:
        raise ValueError(issues[0])


def pending_lobby_games(install=None, *, profile=None):
    """Return currently accessible pending lobby-sync game directories in safe LIFO restore order."""
    return inspect_pending_sessions(install, profile=profile).available


def profile_consumer_games(install, extra_games=()):
    """Return deduplicated game directories sharing install.profile that must be closed before profile moves."""
    games = []
    seen = set()

    def add(path):
        norm = _norm_game_str(path)
        key = os.path.normcase(norm)
        if key not in seen:
            seen.add(key)
            games.append(Path(norm))

    add(install.game)
    for g in extra_games:
        add(g)
    for entry in _read_ledger(install.profile)[1]:
        add(entry["game"])
    if _matches_default_profile(install.profile):
        for match in find_all_games(require_managed=False):
            add(match)
    return games


def require_profile_closed(install, extra_games=(), *, check_closed=None):
    """Ensure the selected copy and every game installation sharing install.profile is closed."""
    checker = require_closed if check_closed is None else check_closed
    for game in profile_consumer_games(install, extra_games):
        checker(game)
    if _matches_default_profile(install.profile):
        checker(None)


def require_no_pending_sessions(
    install,
    *,
    allow_self=False,
    message_prefix="Restore your own mods in the loader before changing this lobby setup",
):
    """Shared-profile guard blocking mod changes or hosting while any lobby session is pending, unavailable, or unresolved."""
    state = inspect_pending_sessions(install)
    _require_clean_recovery_state(state, unavailable_action="changing mods")
    pending = [g for g in state.available if not (allow_self and g == install.game)]
    if pending:
        if any(g != install.game for g in pending):
            raise ValueError(f"{message_prefix} ({', '.join(str(p) for p in pending)}).")
        raise ValueError(f"{message_prefix}.")


def require_profile_transaction_ready(
    install,
    *,
    check_closed=None,
    allow_self_pending=False,
    pending_message="Restore your own mods in the loader before changing this lobby setup",
):
    """Single shared-profile transaction preflight used by manager, lobby sync, and Six Keeps hosting."""
    require_profile_closed(install, check_closed=check_closed)
    require_no_pending_sessions(install, allow_self=allow_self_pending, message_prefix=pending_message)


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


def _require_accessible_session_status(install):
    """Validate that install's session state is accessible ('pending' or 'cleared') before restoring."""
    status = _probe_game_session(install.game)
    if status == "unavailable":
        raise ValueError(
            "Reconnect or make available the game folder with the pending lobby sync session "
            "before restoring: " + str(install.game) + "."
        )
    if status == "unreadable":
        raise ValueError(
            f"Lobby sync journal {session_file(install)} cannot be read. "
            "Inspect .crusader-mod-loader/lobby before restoring."
        )
    return status


def session_matches(install, expected_session):
    """Return True iff install currently has a readable pending journal equal to expected_session."""
    if _probe_game_session(install.game) != "pending":
        return False
    try:
        return session_file(install).read_bytes() == expected_session
    except OSError:
        return False


def _refresh_restored_snapshots(targets):
    """Rebuild lobby offers only after all pending journals have been unwound."""
    for target in targets:
        native = target.game / DATA / "Plugins/x86_64/CrusaderDE.dll"
        if not native.is_file():
            location = child(target.game, SYNC)
            for name in ("out.zip", "offer.txt", "wide.zip", "wide-offer.txt", "wide-maps.txt"):
                (location / name).unlink(missing_ok=True)
            continue
        snapshot(target)


def restore_locked(install, *, state=None):
    if _require_accessible_session_status(install) == "cleared":
        _clear_active_session(install)
        return
    current_state = inspect_pending_sessions(install) if state is None else state
    _require_clean_recovery_state(current_state, unavailable_action="restoring")
    if current_state.available and current_state.available[0] != install.game:
        raise ValueError(
            "Restore the newer lobby sync session in " + str(current_state.available[0])
            + " before restoring " + str(install.game) + "."
        )
    record, rec_err = _read_session_record(install.game)
    if rec_err:
        raise ValueError(rec_err)
    path = session_file(install)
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
    (install.game / SYNC / "rejoin.txt").unlink(missing_ok=True)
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


def restore(install, *, check_closed=None):
    with exclusive(install.profile):
        state = inspect_pending_sessions(install)
        require_profile_closed(install, extra_games=state.available, check_closed=check_closed)
        _require_clean_recovery_state(state, unavailable_action="restoring")
        targets = [
            install if game == install.game else Installation(game, install.profile)
            for game in (state.available if state.available else [install.game])
        ]
        for target in targets:
            restore_locked(target)
        _refresh_restored_snapshots(targets)


def restore_matching_session(install, expected_session, *, cleanup_files=(), check_closed=None):
    """Restore install's lobby session only if it still matches expected_session and all profile consumers are closed."""
    with exclusive(install.profile):
        if _require_accessible_session_status(install) == "cleared":
            return False
        if session_file(install).read_bytes() != expected_session:
            return False
        for path in cleanup_files:
            Path(path).unlink(missing_ok=True)
        state = inspect_pending_sessions(install)
        require_profile_closed(install, extra_games=state.available, check_closed=check_closed)
        restore_locked(install, state=state)
        _refresh_restored_snapshots([install])
        return True


def apply_pack(install, archive_path, expected, *, check_closed=None):
    """Stage and verify all files before replacing any active units."""
    with exclusive(install.profile):
        check_game(install.game)
        initial_state = inspect_pending_sessions(install)
        require_profile_closed(install, extra_games=initial_state.available, check_closed=check_closed)
        _require_clean_recovery_state(initial_state, unavailable_action="changing mods")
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
                prior_state = inspect_pending_sessions(install)
                require_profile_closed(install, extra_games=prior_state.available, check_closed=check_closed)
                _require_clean_recovery_state(prior_state, unavailable_action="changing mods")
                restored_others = []
                for prior_game in prior_state.available:
                    prior_install = install if prior_game == install.game else Installation(prior_game, install.profile)
                    restore_locked(prior_install)
                    if prior_game != install.game:
                        restored_others.append(prior_install)
                _refresh_restored_snapshots(restored_others)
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
                sequence, _, ledger_err = _read_ledger(install.profile)
                if ledger_err:
                    raise ValueError(ledger_err)
                session_bytes = json.dumps({"token": token, "changes": changes, "units": list(wanted.values()),
                                            "scenario": manifest.get("scenario"),
                                            "sequence": sequence,
                                            "created_at_ns": time.time_ns()}).encode()
                atomic(session_file(install), session_bytes)
                _record_active_session(install, token, sequence)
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
                return session_bytes
            finally:
                # Uncommitted staging data is disposable. Never remove a backup.
                for base in dirs:
                    staging = base / "new"
                    if staging.is_dir():
                        shutil.rmtree(staging)


def prepare_locked(install, *, check_closed=None):
    """Build the bridge locally and refresh the pack while holding exclusive(install.profile)."""
    check_game(install.game)
    require_profile_transaction_ready(install, check_closed=check_closed, allow_self_pending=True)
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


def prepare(install, *, check_closed=None):
    """Build the bridge locally and refresh the pack before game startup."""
    check_game(install.game)
    with exclusive(install.profile):
        prepare_locked(install, check_closed=check_closed)
