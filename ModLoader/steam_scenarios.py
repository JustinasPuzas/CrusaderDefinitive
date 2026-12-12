"""The Six Keeps release shipped with the loader. Steam peers supply only its ID."""
from contextlib import ExitStack
import hashlib
import io
import json
from pathlib import Path
import tempfile
import zipfile

from packages import ROOT, library
from Shared.game import NATIVE_SHA256


BUNDLE = ROOT / "ModLoader/resources/Six Keeps Steam 1600.zip"
RELEASE = "689bbed9b6f03ecfce0d8ba5f71c93481d59c4fb582675b48ae634379490439e"
PLUGIN = "SixKeepsSteam"
PREVIOUS_PLUGINS = {
    "999029faad6af01037ca609044133ccea1ecee79ef5e145a69fd4f8bb65ef768",
    "c8b15860f3d56acac29c21b0e228b8552c4a964d158780f7f7d53fb3156e5754",
    "cead4fdcb458433f128017c038041c7c248929694930d37e9eb14b8d278a3967",
    "dd7523565724eb9f7c8936f7f044157acc61f2c3b1611f18cf686d66d397056b",
}


class Release:
    def __init__(self):
        payload = BUNDLE.read_bytes()
        if hashlib.sha256(payload).hexdigest() != RELEASE:
            raise ValueError("Extract the matching Six Keeps release from your Steam loader ZIP.")
        self.archive = zipfile.ZipFile(io.BytesIO(payload))
        manifest = json.loads(self.archive.read("manifest.json"))
        self.units = {}
        self.markers = {}
        for member, signature in manifest.items():
            if member.startswith("game/BepInEx/plugins/" + PLUGIN + "/"):
                key = ("plugins", PLUGIN)
                relative = member.split("/", 4)[4]
            elif member.startswith("profile/CustomLords/"):
                _, _, lord, relative = member.split("/", 3)
                key = ("lords", lord)
            elif member.startswith("profile/Maps/"):
                self.markers[Path(member).name] = (member, signature)
                continue
            else:
                continue  # BepInEx itself is prepared locally by the loader.
            self.units.setdefault(key, {})[relative] = (member, signature)
        self.unit_keys = {(area, name.casefold()) for area, name in self.units}

    def close(self):
        self.archive.close()

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()

    def unit_manifests(self):
        return [{"area": area, "name": name, "files": {p: s for p, (_, s) in files.items()}}
                for (area, name), files in self.units.items()]

    def matches(self, root, files):
        for relative, (_, expected) in files.items():
            path = root / relative
            if path.resolve() != path or not path.is_file() or hashlib.sha256(path.read_bytes()).hexdigest() != expected:
                return False
        return True

    def ready(self, install):
        from lobby_sync import local_roots
        roots = local_roots(install)
        return (self.matches(install.profile / "Maps", self.markers) and
                all(self.matches(roots[area] / name, files) for (area, name), files in self.units.items()) and
                {p.relative_to(roots["plugins"] / PLUGIN).as_posix() for p in (roots["plugins"] / PLUGIN).rglob("*")
                 if p.is_file()} == self.units["plugins", PLUGIN].keys())

    def add_markers(self, install):
        # Install the native picker's public map previews before a first Steam invite.
        # A conflicting custom map stays in place. It only prevents wide play.
        from lobby_sync import atomic, child
        for name, (member, _) in self.markers.items():
            target = child(install.profile / "Maps", name)
            if not target.exists():
                atomic(target, self.archive.read(member))

    @staticmethod
    def previous_plugin(root):
        if not root.is_dir() or root.resolve() != root:
            return False
        files = {}
        for path in root.rglob("*"):
            if path.resolve() != path:
                return False
            if path.is_file():
                files[path.relative_to(root).as_posix()] = hashlib.sha256(path.read_bytes()).hexdigest()
        digest = hashlib.sha256(json.dumps(files, sort_keys=True, separators=(",", ":")).encode())
        return digest.hexdigest() in PREVIOUS_PLUGINS

    def enable_host(self, install):
        from lobby_sync import build_id, child, local_roots, require_profile_transaction_ready
        from manager import check_game, exclusive, require_closed
        check_game(install.game)
        with exclusive(install.profile), ExitStack() as cleanup:
            require_profile_transaction_ready(
                install,
                check_closed=require_closed,
                pending_message="Restore your lobby session in the loader before hosting",
            )
            if build_id(install) != NATIVE_SHA256:
                raise ValueError("Six Keeps Steam hosting requires Windows Crusader DE 2.8.2.")
            roots = local_roots(install)
            parked = {u.name: install.paths(m, u)[1] for m in library()[0] for u in m.units if u.area == "lords"}
            moves = []
            stages = {}
            def add_files(root, files):
                for relative, (member, expected) in files.items():
                    dest = child(root, relative)
                    if dest.exists():
                        if not self.matches(root, {relative: (member, expected)}):
                            raise ValueError("Back up the conflicting Six Keeps file before hosting: " + str(dest))
                        continue
                    volume = install.game if install.game in dest.parents else install.profile
                    if volume not in stages:
                        volume.mkdir(parents=True, exist_ok=True)
                        stages[volume] = Path(cleanup.enter_context(tempfile.TemporaryDirectory(dir=volume)))
                    staged = stages[volume] / str(len(moves))
                    staged.write_bytes(self.archive.read(member))
                    moves.append((staged, dest))

            add_files(install.profile / "Maps", self.markers)
            for (area, name), files in self.units.items():
                live = child(roots[area], name)
                disabled = parked.get(name) if area == "lords" else None
                if area == "plugins" and name == PLUGIN and self.previous_plugin(live):
                    stage = Path(cleanup.enter_context(tempfile.TemporaryDirectory(dir=install.game)))
                    replacement = stage / "new"
                    for relative, (member, expected) in files.items():
                        target = child(replacement, relative)
                        target.parent.mkdir(parents=True, exist_ok=True)
                        target.write_bytes(self.archive.read(member))
                    moves.extend([(live, stage / "previous"), (replacement, live)])
                elif disabled and disabled.exists():
                    if live.exists():
                        raise ValueError("Resolve active and disabled copies of " + name + " before hosting.")
                    add_files(disabled, files)
                    moves.append((disabled, live))
                else:
                    add_files(live, files)
            completed = []
            try:
                for src, dest in moves:
                    dest.parent.mkdir(parents=True, exist_ok=True)
                    src.rename(dest)
                    completed.append((src, dest))
                if not self.ready(install):
                    raise ValueError("Check the SixKeepsSteam folder for additional files before hosting.")
            except BaseException:
                for src, dest in reversed(completed):
                    dest.rename(src)
                raise
