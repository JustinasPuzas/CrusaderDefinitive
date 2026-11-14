"""Read the pinned Windows x64 plugin runtime used by the loader and installers."""
import hashlib
import io
from pathlib import Path
import urllib.request
import zipfile


URL = "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.4/BepInEx_win_x64_5.4.23.4.zip"
LOADER_HASH = "f881201b79da03e513bf97cdf39607ffa7f9e0d31a519b1aeeca8eb60f8309e7"


def get_loader(archive=None):
    bundled = Path(__file__).with_name("BepInEx_5.4.23.4.zip")
    if archive is None and bundled.is_file():
        archive = bundled
    if archive:
        payload = archive.read_bytes()
    else:
        with urllib.request.urlopen(URL, timeout=30) as response:
            payload = response.read(8_000_000)
    if hashlib.sha256(payload).hexdigest() != LOADER_HASH:
        raise ValueError("BepInEx archive checksum differs from the pinned release.")
    loader = {}
    with zipfile.ZipFile(io.BytesIO(payload)) as pack:
        for name in pack.namelist():
            if name in {"winhttp.dll", ".doorstop_version", "doorstop_config.ini"} or (
                name.startswith("BepInEx/core/") and name.endswith(".dll")
            ):
                loader["game", name] = pack.read(name)
    return loader
