"""Enable, park and restore Crusader mods in their native game locations."""
from contextlib import contextmanager, ExitStack
import configparser
import ctypes
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import uuid
import zipfile

from packages import LIBRARY, RETIRED_LORDS, frontier_lords, check_overlap, library, lord_folder, package

from Mods.CaptainDuel import setup as captain
from Mods.LargeMaps import editor_plugin
from Mods.LargeMaps.editor_plugin import compile_plugin
from Shared.bepinex import get_loader
from Shared.game import GAME_NAME, NATIVE_SHA256, default_profile, find_game, find_game_matches


STORE = captain.LOADER_STORE
LOBBY_SESSION_FILE = captain.LOBBY_SESSION_FILE
GAME_EXE = GAME_NAME + ".exe"
DATA = GAME_NAME + "_Data"
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
LOADER_EXTRA_MANAGED = tuple(dict.fromkeys((*captain.EXTRA_MANAGED, *editor_plugin.EXTRA_MANAGED)))
FRONTIER_MARKER_FILES = captain.FRONTIER_MARKER_FILES


def detect_loader_game(profile=None):
    from lobby_sync import inspect_pending_sessions
    state = inspect_pending_sessions(None, profile=profile)
    if state.unavailable:
        paths = ", ".join(str(p) for p in state.unavailable)
        issue = (
            "Reconnect or make available the game folder with the pending lobby sync session "
            "before changing mods: " + paths + "."
        )
        target = state.available[0] if state.available else find_game(extra_managed=LOADER_EXTRA_MANAGED)
        return target, issue
    if len(state.available) == 1:
        return state.available[0], None
    if len(state.available) > 1:
        if state.ambiguous_order:
            return state.available[0], state.ambiguous_order
        paths = ", ".join(str(p) for p in state.available)
        issue = (
            "Multiple Crusader installations have a pending lobby sync session ("
            + paths
            + "). Click Restore my mods to recover them in safe order, or use Game folder to choose one."
        )
        return state.available[0], issue
    existing = find_game_matches(FRONTIER_MARKER_FILES)
    if len(existing) == 1:
        return existing[0], None
    if len(existing) > 1:
        paths = ", ".join(str(p) for p in existing)
        issue = (
            "Multiple Crusader installations contain Frontier Lords ("
            + paths
            + "). Use Game folder to select which installation to manage."
        )
        return existing[0], issue
    return find_game(extra_managed=LOADER_EXTRA_MANAGED), None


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


def require_closed(game=None):
    # Filter by executable path when an isolated installation is specified, or match any
    # running Crusader process when game is None (shared default Windows player profile).
    shell = Path(os.environ["WINDIR"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    script = ("[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)\n"
              "Get-Process -Name '" + GAME_NAME + "' -ErrorAction SilentlyContinue | "
              "ForEach-Object { if ($_.Path) { $_.Path } else { '?' } }\nexit 0")
    result = subprocess.run([str(shell), "-NoProfile", "-NonInteractive", "-Command", script],
                            capture_output=True, encoding="utf-8", check=True, creationflags=NO_WINDOW)
    target = None if game is None else Path(game) / GAME_EXE
    for name in result.stdout.splitlines():
        if name == "?" or target is None or Path(name) == target:
            raise ValueError("Close Crusader, then try again. The game loads mods at startup.")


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
        parked = base / captain.parked_unit_path(unit.owner or mod.key, unit.name, STORE)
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
            from lobby_sync import require_profile_transaction_ready
            require_profile_transaction_ready(self, check_closed=require_closed)
            with ExitStack() as cleanup:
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
        from lobby_sync import prepare, require_no_pending_sessions, session_file
        require_no_pending_sessions(self, allow_self=True)
        if not session_file(self).exists():
            frontier = next((m for m in library()[0] if m.key == "frontier-lords"), None)
            if frontier and all(self.unit_state(frontier, u) == "Enabled" for u in frontier.units[:-1]):
                if self.unit_state(frontier, frontier.units[-1]) == "Available" or self.status(frontier) == "Update available":
                    self.change(frontier, True)
        prepare(self)
        subprocess.Popen([str(self.game / GAME_EXE)], cwd=self.game)
