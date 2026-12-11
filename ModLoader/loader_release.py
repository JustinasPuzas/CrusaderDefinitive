"""Version and activation metadata for the launcher and Steam bridge."""
import json
from pathlib import Path
import re
import subprocess
import sys


HERE = Path(__file__).resolve().parent
PROJECT = HERE.parent
BASE = PROJECT / "ModLoader"
ACTIVE = BASE / "active-loader.json"
INFO = HERE / "loader-release.json"
SOURCE = BASE / "update-source.txt"
VERSION_PATTERN = r"(?:0|[1-9][0-9]{0,3})(?:\.(?:0|[1-9][0-9]{0,3})){2}"
SLOT = re.compile(r"ModLoader-" + VERSION_PATTERN + r"-[0-9a-f]{12}")
RUNTIME_ABI = 1


def version_tuple(version):
    if not isinstance(version, str) or not re.fullmatch(VERSION_PATTERN, version):
        raise ValueError("Invalid launcher version.")
    return tuple(map(int, version.split(".")))


def release_info(value):
    if not isinstance(value, dict):
        raise ValueError("Invalid launcher release metadata.")
    version_tuple(value.get("version"))
    low, high = value.get("protocolMin"), value.get("protocolMax")
    if (type(low) is not int or type(high) is not int or not 1 <= low <= high <= 999
            or type(value.get("runtimeAbi")) is not int or value["runtimeAbi"] != RUNTIME_ABI):
        raise ValueError("This launcher needs a different base installation.")
    return {k: value[k] for k in ("version", "protocolMin", "protocolMax", "runtimeAbi")}


def current():
    return release_info(json.loads(INFO.read_bytes()))


def active_directory():
    try:
        slot = json.loads(ACTIVE.read_bytes())["slot"]
    except FileNotFoundError:
        return BASE
    except (OSError, ValueError, KeyError, TypeError):
        return BASE
    if isinstance(slot, str) and SLOT.fullmatch(slot):
        path = PROJECT / slot
        if path.resolve() == path and (path / "app.py").is_file() and (path / INFO.name).is_file():
            return path
    return BASE


def dispatch(arguments):
    active = active_directory()
    if active == HERE:
        return None
    return subprocess.call([sys.executable, "-B", str(active / "app.py"), *arguments], cwd=PROJECT)


def announcement():
    info = current()
    return "{version}:{protocolMin}:{protocolMax}".format(**info)
