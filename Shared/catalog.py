"""Read map locations and editable custom lord assets without launching Crusader."""
from dataclasses import dataclass
import json
from pathlib import Path

from .game import GAME_NAME, ROOT, default_profile, find_game


@dataclass(frozen=True)
class MapFile:
    source: str
    path: Path


def map_files(game=None, profile=None):
    """List .map files by source. Keep equal filenames in different locations."""
    game = find_game() if game is None else Path(game)
    profile = default_profile() if profile is None else Path(profile)
    roots = (("stock", game / (GAME_NAME + "_Data") / "StreamingAssets/Maps"),
             ("user", profile / "Maps"), ("workshop", profile / "UserWorkshopMaps"))
    return [MapFile(source, path) for source, root in roots
            for path in sorted(root.rglob("*.map")) if path.is_file()]


@dataclass(frozen=True)
class LordFiles:
    profile: Path
    castles: tuple
    portraits: tuple

    def read_profile(self):
        """The game stores editable lord settings under the top-level lord key."""
        return json.loads(self.profile.read_text(encoding="utf-8-sig"))["lord"]


def lord_files(folder):
    """Read the immediate assets in one editable or installed lord folder."""
    files = sorted(p for p in Path(folder).iterdir() if p.is_file())
    profiles = [p for p in files if p.suffix.lower() == ".lordjson"]
    if len(profiles) != 1:
        raise ValueError("Expected one .lordjson in " + str(folder))
    return LordFiles(profiles[0], tuple(p for p in files if p.suffix.lower() == ".aivjson"),
                     tuple(p for p in files if p.suffix.lower() == ".png"))


def custom_lords(root=None):
    """Discover profiles in an editable tree or an installed CustomLords directory."""
    root = ROOT / "CustomLords" if root is None else Path(root)
    folders = sorted({profile.parent for profile in root.rglob("*.lordjson") if profile.is_file()})
    return [lord_files(folder) for folder in folders]
