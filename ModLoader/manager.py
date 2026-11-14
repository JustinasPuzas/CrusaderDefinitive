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
import zipfile

from packages import CAPTAIN, LIBRARY, adaptive_marshal, frontier_lords, check_overlap, library, lord_folder, package

from Mods.CaptainDuel import setup as captain
from Mods.LargeMaps.editor_plugin import compile_plugin
from Shared.bepinex import get_loader
from Shared.game import GAME_NAME, NATIVE_SHA256, default_profile, find_game


STORE = ".crusader-mod-loader"
GAME_EXE = GAME_NAME + ".exe"
DATA = GAME_NAME + "_Data"
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)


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
                if item.key == mod.key or item.companion == target:
                    return item.key
        check_overlap(mod, others)
        if target.exists():
            raise FileExistsError("A package with this filename already exists in Mods.")
        staged.rename(target)
    return mod.key


def check_game(game):
    if not (game / GAME_EXE).is_file() or not (game / DATA / "Managed/Assembly-CSharp.dll").is_file():
        raise ValueError("Select the installation folder containing " + GAME_EXE + ".")


def require_closed(game):
    # Filter by executable path so a separate test installation can be managed independently.
    shell = Path(os.environ["WINDIR"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    script = ("[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)\n"
              "Get-Process -Name '" + GAME_NAME + "' -ErrorAction SilentlyContinue | "
              "ForEach-Object { if ($_.Path) { $_.Path } else { '?' } }\nexit 0")
    result = subprocess.run([str(shell), "-NoProfile", "-NonInteractive", "-Command", script],
                            capture_output=True, encoding="utf-8", check=True, creationflags=NO_WINDOW)
    for name in result.stdout.splitlines():
        if name == "?" or Path(name) == game / GAME_EXE:
            raise ValueError("Close Crusader, then try again. The game loads mods at startup.")


def runtime_files(game):
    files = get_loader()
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
    if mod.companion:
        profile, controller = lord_folder(mod.source), package(mod.companion)
        if adaptive_marshal(profile, controller) != mod:
            raise ValueError("The March Marshal package changed. Refresh the library.")
        result = payloads(controller, game, stage, runtime)
        result.update({(1, name): (profile.source / name).read_bytes() for name in profile.units[0].files})
        return result
    if mod.roster:
        if frontier_lords(mod.source) != mod:
            raise ValueError("The lord pack changed. Refresh the library and try again.")
        result = {(index, name): (folder / name).read_bytes() for index, folder in enumerate(mod.roster)
                  for name in mod.units[index].files}
        with zipfile.ZipFile(Path(__file__).resolve().parents[1] / "Mods/FrontierDefences/Frontier Defences.zip") as archive:
            result.update({(len(mod.roster), name): archive.read(name) for name in mod.units[-1].files})
        return result
    if mod.key == "captain":
        binaries = dict(runtime)
        captain.build(game / DATA, binaries, stage)
        result = {(0, name): binaries["game", mod.units[0].name + "/" + name] for name in mod.units[0].files}
        result.update({(1, name): data for name, data in captain.lord_files().items()})
        return result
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
    def __init__(self, game, profile=None):
        self.game = Path(game).resolve()
        self.profile = (profile or default_profile()).resolve()
        self.bases = {"game": self.game, "lords": self.profile}

    def paths(self, mod, unit):
        base = self.bases[unit.area]
        live_root = base / "CustomLords" if unit.area == "lords" else base
        active = live_root / unit.name
        parked = base / STORE / "disabled" / (unit.owner or mod.key) / unit.name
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
            if (unit.owner or mod.key).startswith(("import-", "source-lord-")) and state != "Available" and not self.receipt(mod, index).is_file():
                return "Conflict"
            states.add(state)
        if mod.roster and "Conflict" not in states and "Incomplete" not in states:
            unit = mod.units[-1]
            live, parked = self.paths(mod, unit)
            plugin = live if live.is_dir() else parked
            if plugin.is_dir():
                with zipfile.ZipFile(Path(__file__).resolve().parents[1] / "Mods/FrontierDefences/Frontier Defences.zip") as archive:
                    if any((plugin / name).read_bytes() != archive.read(name) for name in unit.files):
                        return "Update available"
        if mod.companion and "Conflict" not in states and "Incomplete" not in states:
            active, parked = self.paths(mod, mod.units[0])
            binary = (active if active.exists() else parked) / "MarchMarshal.dll"
            if binary.is_file() and file_version(binary) < (1, 2, 0, 0):
                return "Update available"
        if mod.key == "captain" and "Conflict" not in states:
            # The previous release can have the same filenames as the Steam
            # controller. Check the DLL version in either the active or parked set.
            pairs = [self.paths(mod, u) for u in mod.units]
            plugin, lord = [active if active.is_dir() else parked for active, parked in pairs]
            if (all((plugin / n).is_file() for n in ("CaptainDuel.dll", "CaptainPeer.exe")) and
                all((lord / n).is_file() for n in (CAPTAIN + ".lordjson", "Duel keep.aivjson"))):
                release_version = tuple(map(int, captain.PLUGIN_VERSION.split(".")))
                if "Incomplete" in states or file_version(plugin / "CaptainDuel.dll") < release_version:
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
            updates = [mod]
            if enable and mod.companion:
                captain_mod = next(item for item in library()[0] if item.key == "captain")
                captain_folder, _ = self.paths(captain_mod, captain_mod.units[0])
                if captain_folder.is_dir() and self.status(captain_mod) == "Update available":
                    updates.append(captain_mod)
            with ExitStack() as cleanup:
                moves = []
                destinations = set()
                for item in updates:
                    for src, dest in self._stage_change(item, enable, cleanup):
                        # Both plugins can need the same new BepInEx runtime files.
                        if dest not in destinations:
                            moves.append((src, dest))
                            destinations.add(dest)
                completed = []
                try:
                    for src, dest in moves:
                        dest.parent.mkdir(parents=True, exist_ok=True)
                        src.rename(dest)
                        completed.append((src, dest))
                except BaseException:
                    for src, dest in reversed(completed):
                        dest.rename(src)
                    raise

    def _stage_change(self, mod, enable, cleanup):
        status = self.status(mod)
        if status in {"Conflict", "Incomplete"}:
            raise ValueError("Check these mod paths for missing files, an existing unmanaged copy, or both "
                             "an active and disabled copy:\n" +
                             "\n".join(str(path) for u in mod.units for path in self.paths(mod, u) if path.exists()))
        if not enable and status in {"Available", "Disabled"}:
            return []
        if enable and (mod.key in {"captain", "terrain"} or mod.companion):
            native = self.game / DATA / "Plugins/x86_64/CrusaderDE.dll"
            if hashlib.sha256(native.read_bytes()).hexdigest() != NATIVE_SHA256:
                raise ValueError(mod.title + " requires Windows Crusader DE 2.8.2.")
        stage = Path(cleanup.enter_context(tempfile.TemporaryDirectory(prefix="crusader-build-")))
        runtime = runtime_files(self.game) if enable and mod.plugin else {}
        states = [self.unit_state(mod, unit) for unit in mod.units]
        updating = status == "Update available"
        data = payloads(mod, self.game, stage, runtime) if enable and ("Available" in states or updating) else {}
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
            if enable and updating and state != "Available":
                existing = active if active.is_dir() else parked
                for name in unit.files:
                    target = existing / name
                    if target.resolve() != target:
                        raise ValueError("Check linked mod file: " + str(target))
                    if target.exists():
                        if unit.area == "lords" or target.read_bytes() == data[i, name]:
                            continue
                        # Keep previous binaries and any local changes, even
                        # for installations predating ownership receipts.
                        backup_dir = "frontier-upgrades" if mod.roster else ("marshal-upgrades" if mod.companion else "captain-upgrades")
                        permanent = self.game / STORE / backup_dir / stage.name / name
                        if permanent.resolve() != permanent:
                            raise ValueError("The mod backup path is linked: " + str(permanent))
                        moves.append((target, permanent))
                    pending = staged(unit.area, "upgrade-" + name)
                    pending.write_bytes(data[i, name])
                    moves.append((pending, target))
                if existing == parked:
                    moves.append((parked, active))
            elif enable and state == "Available":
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
            elif not enable and (state == "Enabled" or (updating and active.is_dir())):
                moves.append((active, parked))
        if enable and mod.plugin:
            self.check_duplicate_plugins(mod)
        return moves

    def check_duplicate_plugins(self, mod):
        for unit in mod.units:
            if unit.area != "game":
                continue
            target, _ = self.paths(mod, unit)
            names = {Path(name).name.casefold() for name in unit.files or (unit.name,) if name.lower().endswith(".dll")}
            for dll in (self.game / "BepInEx/plugins").rglob("*.dll"):
                if dll.name.casefold() in names and dll != target and target not in dll.parents:
                    raise ValueError("A DLL with the same name is already active: " + str(dll))

    def launch(self):
        from lobby_sync import prepare, session_file
        from steam_scenarios import PLUGIN, Release
        if not session_file(self).exists():
            frontier = next((mod for mod in library()[0] if mod.key == "frontier-lords"), None)
            if frontier and all(self.unit_state(frontier, unit) == "Enabled" for unit in frontier.units[:-1]):
                # A previously enabled data-only pack gains its companion on the next launch.
                if self.unit_state(frontier, frontier.units[-1]) == "Available" or self.status(frontier) == "Update available":
                    self.change(frontier, True)
                if self.status(frontier) == "Enabled":
                    with Release() as release:
                        if release.previous_plugin(self.game / "BepInEx/plugins" / PLUGIN):
                            release.enable_host(self)
        prepare(self)
        subprocess.Popen([str(self.game / GAME_EXE)], cwd=self.game)
