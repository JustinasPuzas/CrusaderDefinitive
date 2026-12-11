"""Locate the Windows game, its profile and the compiler used by project plugins."""
import os
from pathlib import Path
import re
import subprocess
import sys


ROOT = Path(__file__).resolve().parent.parent
GAME_NAME = "Stronghold Crusader Definitive Edition"
NATIVE_SHA256 = "fbcb93195fc7efca9bdac5204852efdd76f9818f59a6711750d77c9cef2831e2"
MANAGED = ["Assembly-CSharp", "UnityEngine.CoreModule", "Noesis.NoesisGUI"]
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
_LEGACY_FALLBACK = Path(r"F:\SteamLibrary")


def _is_dir(path):
    try:
        return path.is_dir()
    except OSError:
        return False


def _child_stream(stream):
    if stream is None:
        return subprocess.DEVNULL
    try:
        fd = stream.fileno()
    except (AttributeError, OSError, ValueError):
        return subprocess.DEVNULL
    if fd < 0:
        return subprocess.DEVNULL
    if os.name == "nt":
        import msvcrt
        try:
            handle = msvcrt.get_osfhandle(fd)
        except OSError:
            return subprocess.DEVNULL
        if handle in (0, -1, -2):
            return subprocess.DEVNULL
    try:
        stream.flush()
    except (AttributeError, OSError, ValueError):
        pass
    return stream


def hidden_stdio(*, stdout=None, stderr=None):
    """Route child stdout/stderr explicitly so CREATE_NO_WINDOW preserves piped diagnostics."""
    return {
        "stdout": _child_stream(sys.stdout) if stdout is None else stdout,
        "stderr": _child_stream(sys.stderr) if stderr is None else stderr,
    }


def _is_file(path):
    try:
        return path.is_file()
    except OSError:
        return False


def _is_valid_install(game):
    data = game / (GAME_NAME + "_Data")
    return (_is_file(game / (GAME_NAME + ".exe"))
            and _is_file(data / "Managed/Assembly-CSharp.dll"))


def _steam_registry_roots():
    if os.name != "nt":
        return []
    import winreg
    roots = []
    locations = (
        (winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam", "SteamPath"),
        (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
        (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Valve\Steam", "InstallPath"),
    )
    for hive, subkey, value_name in locations:
        try:
            with winreg.OpenKey(hive, subkey) as key:
                value = winreg.QueryValueEx(key, value_name)[0]
            if value:
                roots.append(Path(value))
        except OSError:
            pass
    return roots


def _library_folders_from_vdf(steam_root):
    vdf = steam_root / "steamapps/libraryfolders.vdf"
    try:
        manifest = vdf.read_text(encoding="utf-8-sig")
    except (OSError, UnicodeError):
        return []
    return [Path(path.replace("\\\\", "\\")) for path in re.findall(r'"path"\s*"([^"]+)"', manifest) if path.strip()]


def _default_steam_root():
    return Path(os.environ.get("ProgramFiles(x86)") or r"C:\Program Files (x86)") / "Steam"


def _iter_libraries():
    seen = set()

    def fresh(library):
        key = os.path.normcase(os.path.normpath(str(library)))
        if key in seen:
            return False
        seen.add(key)
        return True

    for steam in _steam_registry_roots():
        if fresh(steam):
            yield steam
        for library in _library_folders_from_vdf(steam):
            if fresh(library):
                yield library

    default_steam = _default_steam_root()
    if fresh(default_steam):
        yield default_steam
    for library in _library_folders_from_vdf(default_steam):
        if fresh(library):
            yield library

    if _is_dir(_LEGACY_FALLBACK) and fresh(_LEGACY_FALLBACK):
        yield _LEGACY_FALLBACK


def find_game():
    first = None
    for library in _iter_libraries():
        candidate = library / "steamapps/common" / GAME_NAME
        if first is None:
            first = candidate
        if _is_valid_install(candidate):
            return candidate
    return first


def default_profile():
    return Path(os.environ["USERPROFILE"]) / "AppData/LocalLow/Firefly Studios" / GAME_NAME


def framework_dir():
    return Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319"


def api_sources(*, offline=False, online=False, steam=False):
    """C# sources to compile into a Windows x64 mod or its simulation helper."""
    shared = ROOT / "Shared"
    sources = [shared / "Battlefield.cs", *sorted((shared / "Game").glob("*.cs"))]
    if offline:
        sources.extend(sorted((shared / "Offline").glob("*.cs")))
    if online:
        sources.append(shared / "Online/OrderBatch.cs")
    if steam:
        sources.append(shared / "Online/SteamLobby.cs")
    return sources
