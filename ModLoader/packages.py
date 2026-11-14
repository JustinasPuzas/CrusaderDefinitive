"""Describe the project mods and read drop-in BepInEx and custom lord packages."""
import hashlib
import os
import re
import sys
import zipfile
from dataclasses import dataclass, replace
from pathlib import Path, PureWindowsPath


sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from Shared.game import ROOT
from Shared.catalog import lord_files
LIBRARY = ROOT / "Mods"
PLUGIN_ROOT = "BepInEx/plugins/"
CAPTAIN = "The Captain - Local Duel"
FRONTIER_LORDS = {
    "The Salt Widow": "Armourers, crossbowmen and pikemen defend the Salt Exchange.",
    "The Copper Rider": "Horse archers raid from the Bridle Courts, with swordsmen and foot archers in reserve.",
    "The Bellfounder": "Two engineers' guilds equip Bronze Court for sieges under crossbow cover.",
    "The Orchard Keeper": "The orchards, mills and bakeries of Citrus Court feed a large ranged garrison.",
}
MARSHAL_CONTROLLER = "March Marshal Controller.zip"
MARSHAL_LORD = "The March Marshal"
LORD_EXTENSIONS = {".lordjson", ".aivjson", ".png"}
BAD_NAME = re.compile(r'[<>:"\\|?*\x00-\x1f]')


@dataclass(frozen=True)
class Unit:
    area: str
    name: str
    # Expected paths inside a directory. An empty tuple denotes a single file.
    files: tuple = ()
    # A collection reuses the original mod's parked folder and ownership receipt.
    owner: str = ""


@dataclass(frozen=True)
class Mod:
    key: str
    title: str
    kind: str
    description: str
    use: str
    units: tuple = ()
    source: Path = None
    members: tuple = ()  # (unit index, relative output, ZIP member)

    page: Path = None  # Directory containing index.html, or the source ZIP with modpage/index.html.
    roster: tuple = ()
    companion: Path = None  # Plugin archive installed together with its picker profile.

    @property
    def plugin(self):
        return any(unit.area == "game" for unit in self.units)


def safe_parts(name):
    parts = name.split("/")
    reserved = getattr(os.path, "isreserved", None)
    if any(not part or part in {".", ".."} or BAD_NAME.search(part)
           or part.endswith((" ", ".")) or (reserved(part) if reserved else PureWindowsPath(part).is_reserved())
           for part in parts):
        raise ValueError("Unsupported package path: " + name)
    return parts


def folder_page(folder):
    entry = folder / "index.html"
    return folder if entry.is_file() and entry.resolve() == entry.absolute() else None


def lord_folder(folder, *, hard_lords=False):
    """Use editable lord assets directly in the same shape as an imported ZIP."""
    page = folder_page(folder / "modpage")
    folders = sorted(p for p in folder.iterdir() if p.is_dir() and p != page) if hard_lords else [folder]
    units = []
    for lord in folders:
        safe_parts(lord.name)
        assets = lord_files(lord)
        files = tuple(sorted(p.name for p in (assets.profile, *assets.castles, *assets.portraits)))
        for name in files:
            safe_parts(name)
        units.append(Unit("lords", lord.name, files))
    if not units:
        raise ValueError("No custom lords found in " + str(folder))
    key = "hard-lords" if hard_lords else "source-lord-" + hashlib.sha256(folder.name.casefold().encode()).hexdigest()[:16]
    description = "Adds " + ", ".join(u.name for u in units) + " to the custom lord picker."
    usage = "Open Custom Skirmish and pick a lord for an opponent's seat."
    if folder.name in FRONTIER_LORDS and not hard_lords:
        description = FRONTIER_LORDS[folder.name]
        usage = "Choose this lord for a CPU seat in Custom Skirmish or a private lobby. Put allied lords on the same team. Open the guide for the portrait and play style."
    if folder.name == MARSHAL_LORD and not hard_lords:
        description = "The native AI lord with the March Gate castle and the Marshal's army preferences."
        usage = "In Custom Skirmish or a private lobby, choose The March Marshal for an AI seat to play against the native March Gate profile."
    return Mod(key, folder.name, "Custom lords", description, usage, tuple(units), folder, page=page)


def package(path, *, hard_lords=False):
    """Map archive members to dedicated plugin or lord folders without running installers."""
    safe_parts(path.name)
    key = "import-" + hashlib.sha256(path.name.casefold().encode()).hexdigest()[:16]
    title = path.stem
    destination = PLUGIN_ROOT + "CML-" + title
    if path.suffix.lower() == ".dll":
        return Mod(key, title, "BepInEx plugin", "A local BepInEx plugin for Crusader.",
                   "Enable the plugin and start Crusader. Its controls depend on the mod.",
                   (Unit("game", destination, (path.name,)),), path)
    if path.suffix.lower() != ".zip":
        raise ValueError("Choose a BepInEx DLL, plugin ZIP or custom lord ZIP.")
    with zipfile.ZipFile(path) as archive:
        entries = [entry for entry in archive.infolist() if not entry.is_dir()]
        if sum(entry.file_size for entry in entries) > 256 * 1024 * 1024 or len(entries) > 4096:
            raise ValueError("The package exceeds the 256 MB or 4,096-file import limit.")
        names = [entry.filename for entry in entries]
        if not names or len({name.casefold() for name in names}) != len(names):
            raise ValueError("The ZIP is empty or contains duplicate filenames.")
        for entry in entries:
            safe_parts(entry.orig_filename)
    page = path if "modpage/index.html" in names else None
    if page:
        names = [name for name in names if not name.startswith("modpage/")]
    if any(name.lower().endswith(".lordjson") for name in names):
        folders = {}
        members = []
        for name in names:
            parts = safe_parts(name)
            if len(parts) != 2 or Path(name).suffix.lower() not in LORD_EXTENSIONS:
                raise ValueError("Lord ZIPs need one folder per lord with its .lordjson, castle layouts and optional portrait.")
            folder, filename = parts
            folders.setdefault(folder, []).append(filename)
        if len({folder.casefold() for folder in folders}) != len(folders):
            raise ValueError("Two lord folders have the same Windows name.")
        units = []
        for index, (folder, files) in enumerate(folders.items()):
            if sum(f.lower().endswith(".lordjson") for f in files) != 1:
                raise ValueError("Expected one .lordjson in " + folder)
            units.append(Unit("lords", folder, tuple(files)))
            members.extend((index, f, folder + "/" + f) for f in files)
        return Mod("hard-lords" if hard_lords else key, title, "Custom lords",
                   "Adds " + ", ".join(folders) + " to the custom lord picker.",
                   "Open Custom Skirmish and pick a lord for an opponent's seat.",
                   tuple(units), path, tuple(members), page=page)
    # Only the contents of the plugin tree are installed. Full installers and
    # Doorstop/runtime packages require a different installation procedure.
    prefix = PLUGIN_ROOT.lower()
    wrapped = any(n.lower().startswith(prefix) for n in names)
    if wrapped:
        extra = [n for n in names if not n.lower().startswith(prefix)
                 and Path(n).suffix.lower() not in {".txt", ".md"}]
        if extra:
            raise ValueError("This ZIP contains files outside BepInEx/plugins. Import the plugin files separately.")
    elif any(n.lower().startswith("bepinex/") or Path(n).name.lower() == "winhttp.dll" for n in names):
        raise ValueError("Import the mod's plugin files. The loader supplies BepInEx.")
    members = tuple((0, n[len(prefix):] if wrapped else n, n) for n in names
                    if not wrapped or n.lower().startswith(prefix))
    files = tuple(relative for _, relative, _ in members)
    if not any(f.lower().endswith(".dll") for f in files):
        raise ValueError("No plugin DLL or custom lord was found in this ZIP.")
    description = "Installs the plugin and its bundled files together."
    usage = "Enable the plugin and start Crusader. Its controls depend on the mod."
    if path.name == MARSHAL_CONTROLLER and set(files) == {"MarchMarshal.dll", "MarchMarshalPeer.exe"}:
        description = "An adaptive player for private 2v1 matches or your own human seat."
        usage = ("Enable the controller on both PCs. From the main menu, press F5 to host or join a private LAN/VPN "
                 "2v1 on Border Patrol. Each friend commands a settlement. The host shares the invite code and a "
                 "reachable IPv4 address (TCP 37283). In a regular private Steam skirmish, press F6 to hand your "
                 "own settlement to the Marshal. Press F6 again to take it back.")
    return Mod(key, title, "BepInEx plugin", description, usage,
               (Unit("game", destination, files),), path, members, page=page)


def frontier_lords(root):
    members = [lord_folder(root / name) for name in FRONTIER_LORDS]
    units = tuple(replace(member.units[0], owner=member.key) for member in members)
    units += (Unit("game", PLUGIN_ROOT + "FrontierDefences", ("FrontierDefences.dll", "CastleSurvey.exe")),)
    return Mod("frontier-lords", "Frontier Lords", "Custom lords",
               "Four native AI opponents: the Salt Widow, Copper Rider, Bellfounder and Orchard Keeper.",
               "Choose Frontier Lords on the same team in Custom Skirmish or a Steam lobby. Nearby allies check the terrain "
               "and build a shared courtyard when both wings and gates fit. Other starts use each lord’s own castle.",
               units, root, roster=tuple(member.source for member in members))


def builtins():
    from manager import captain
    return [
        Mod("captain", "Captain Duel", "Game plugin",
            "Add the Captain's strategy controller to a Steam multiplayer lobby or local skirmish.",
            "Put two or more custom CPU lords on one team in Custom Skirmish or a private Steam lobby. They automatically elect a leader. "
            "You can also add The Captain - Local Duel directly. "
            "Invite your friend through Steam. In a private Co-op or Co-op Extreme skirmish, put the Captain on the enemy side. "
            "Choose a map with four starts for two humans, the Captain and an allied lord. "
            "The host runs the Captain and can use their configured Terra adviser.",
            (Unit("game", PLUGIN_ROOT + "CaptainDuel", captain.PLUGIN_FILES),
             Unit("lords", CAPTAIN, tuple(captain.lord_files()))), page=folder_page(ROOT / "Mods/CaptainDuel/modpage")),
        Mod("terrain", "Large Terrain Editor", "Experimental editor plugin",
            "Paint a 1600-tile terrain project through the game's 800-tile editor window. "
            "The prototype supports grass and dirt brushes.",
            "Open a saved 800 map in the editor and press F8. Save the terrain as a .clterrain project.",
            (Unit("game", PLUGIN_ROOT + "LargeTerrainEditor.dll"),), page=folder_page(ROOT / "Mods/LargeMaps/modpage")),
        Mod("skirmish", "Warden Skirmish", "Standalone tool",
            "Simulate the Captain against the Iron Warden with the installed game engine.",
            "Run the skirmish to generate Latest skirmish.html and open the battle replay in your browser.",
            page=folder_page(ROOT / "Mods/PlayerSkirmish/modpage")),
        Mod("six-keeps", "Six Keeps Crossing", "Standalone tool",
            "Play a seeded 2v4 against the Iron Warden, Kestrel, Sapper and March Marshal in a separate tactical window.",
            "Choose Host 1600 through Steam, pick a 1600 user map in a private Co-op lobby and invite a friend. "
            "Your friend uses Launch Crusader in the same loader and can install the scenario when they join. "
            "Each player can build and command their own army. Use Save for a shared checkpoint.",
            page=folder_page(ROOT / "Mods/LargeMaps/six-keeps/modpage")),
        Mod("map-generator", "Skirmish Map Generator", "Standalone tool",
            "Generate an 800-wide battlefield with mirrored starts for 1v1 or 2v2, or give two defenders "
            "a second economy each against four attackers.",
            "Find the saved map by name in Custom Skirmish or Multiplayer. Use map positions 1–2 against "
            "3–6 for 2v4, or 1–2 against 3–4 for 2v2. Set alliances and starting goods in the lobby.",
            page=folder_page(ROOT / "Mods/LargeMaps/map-generator/modpage"))
    ]


def adaptive_marshal(lord, controller):
    return replace(lord, description="An adaptive opponent who builds, trades and raises an army from his own settlement.",
                   use="Choose The March Marshal for an AI seat in Custom Skirmish or a private lobby. "
                       "He starts automatically and you keep your settlement. F5 also opens his dedicated LAN 2v1.",
                   units=(replace(controller.units[0], owner=controller.key), replace(lord.units[0], owner=lord.key)),
                   companion=controller.source)


def check_overlap(mod, others):
    targets = {(u.area, u.name.casefold()) for u in mod.units}
    for other in others:
        if any((u.area, u.name.casefold()) in targets for u in other.units):
            raise ValueError("This package uses a folder or file already listed under " + other.title + ".")


def library(folder=LIBRARY, lords_folder=None):
    mods = builtins()
    issues = []
    if lords_folder is None:
        lords_folder = ROOT / "CustomLords"
    roster_names = set()
    marshal_archive = folder / MARSHAL_CONTROLLER
    bundled_marshal = False
    if all((lords_folder / name).is_dir() for name in FRONTIER_LORDS):
        try:
            mods.append(frontier_lords(lords_folder))
            roster_names = set(FRONTIER_LORDS)
        except (OSError, ValueError) as exc:
            issues.append("Frontier Lords: " + str(exc))
    for path in sorted(lords_folder.iterdir()):
        if not path.is_dir() or path.name in {CAPTAIN, "Hard Lords"} or path.name in roster_names or not any(path.glob("*.lordjson")):
            continue
        try:
            mod = lord_folder(path)
            if path.name == MARSHAL_LORD and marshal_archive.is_file():
                controller = package(marshal_archive)
                if set(controller.units[0].files) == {"MarchMarshal.dll", "MarchMarshalPeer.exe"}:
                    mod = adaptive_marshal(mod, controller)
                    bundled_marshal = True
            check_overlap(mod, mods)
            mods.append(mod)
        except (OSError, ValueError, zipfile.BadZipFile) as exc:
            issues.append(path.name + ": " + str(exc))
    if folder.is_dir():
        for path in sorted(folder.iterdir()):
            if bundled_marshal and path == marshal_archive:
                continue
            if path.suffix.lower() not in {".dll", ".zip"} or not path.is_file():
                continue
            try:
                mod = package(path)
                check_overlap(mod, mods)
                mods.append(mod)
            except (OSError, ValueError, zipfile.BadZipFile) as exc:
                issues.append(path.name + ": " + str(exc))
    return mods, issues
