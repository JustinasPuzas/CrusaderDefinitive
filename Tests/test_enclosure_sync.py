"""Shared plans preserve roads, work ownership and physical enclosure checks."""
from pathlib import Path
import subprocess
import sys
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir
from Shared import headless

NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)


def _run(command, **kwargs):
    result = subprocess.run(
        command, capture_output=True, text=True, errors="replace",
        creationflags=NO_WINDOW, **kwargs)
    if result.stdout:
        sys.stdout.write(result.stdout)
        sys.stdout.flush()
    if result.stderr:
        sys.stderr.write(result.stderr)
        sys.stderr.flush()
    result.check_returncode()
    return result


class EnclosureSyncTest(unittest.TestCase):
    def test_shared_blueprint_and_peer_adoption(self):
        self.check_enclosure(False)

    def test_lockstep_publication_order_with_close_allies(self):
        self.check_enclosure(True)

    def check_enclosure(self, lockstep):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with headless.temporary_slot() as slot:
            folder = slot.work
            exe = folder / "EnclosureSyncProbe.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("EnclosureSyncProbe.cs"))
            _run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe),
                  *(["/define:HEADLESS_LOCKSTEP"] if lockstep else []),
                  *["/r:" + str(path) for path in refs], *map(str, sources)], env=slot.env)
            _run([str(exe), str(data), str(folder)], cwd=folder, env=slot.env, timeout=30)
