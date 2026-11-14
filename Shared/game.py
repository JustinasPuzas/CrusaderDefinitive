"""Locate the Windows game, its profile and the compiler used by project plugins."""
import os
from pathlib import Path
import re


ROOT = Path(__file__).resolve().parent.parent
GAME_NAME = "Stronghold Crusader Definitive Edition"
NATIVE_SHA256 = "fbcb93195fc7efca9bdac5204852efdd76f9818f59a6711750d77c9cef2831e2"
MANAGED = ["Assembly-CSharp", "UnityEngine.CoreModule", "Noesis.NoesisGUI"]

def find_game():
    libraries = [Path(r"F:\SteamLibrary")]
    if os.name == "nt":
        import winreg
        try:
            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam") as key:
                steam = Path(winreg.QueryValueEx(key, "SteamPath")[0])
            libraries.append(steam)
            manifest = (steam / "steamapps/libraryfolders.vdf").read_text(encoding="utf-8-sig")
            for path in re.findall(r'"path"\s*"([^"]+)"', manifest):
                libraries.append(Path(path.replace("\\\\", "\\")))
        except OSError:
            pass
    options = [library / "steamapps/common" / GAME_NAME for library in libraries]
    return next((p for p in options if (p / (GAME_NAME + "_Data")).is_dir()), options[0])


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
