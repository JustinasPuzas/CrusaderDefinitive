"""Run from the checkout root with py -3 -B -m unittest discover -s Tests -v."""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from Shared.catalog import custom_lords, lord_files, map_files
from Shared.game import GAME_NAME, MANAGED, ROOT, api_sources, find_game, framework_dir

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


class GameApiTest(unittest.TestCase):
    def test_catalog_preserves_map_sources_and_grouped_lords(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            game, profile = root / "game", root / "profile"
            for folder in (game / (GAME_NAME + "_Data") / "StreamingAssets/Maps", profile / "Maps"):
                folder.mkdir(parents=True)
                (folder / "Border Patrol.map").touch()
            self.assertEqual([m.source for m in map_files(game, profile)], ["stock", "user"])
            lord = root / "CustomLords/Group/Example"
            lord.mkdir(parents=True)
            (lord / "Example.lordjson").write_text('{"lord":{"strength":4}}', encoding="utf-8-sig")
            (lord / "Keep.aivjson").touch()
            asset, = custom_lords(root / "CustomLords")
            self.assertEqual(asset.read_profile(), {"strength": 4})
            self.assertEqual(asset.castles, (lord / "Keep.aivjson",))
            (lord / "Duplicate.lordjson").touch()
            with self.assertRaises(ValueError):
                lord_files(lord)

    def test_independent_native_consumer(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Plugins/x86_64/CrusaderDE.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        fw = framework_dir()
        with tempfile.TemporaryDirectory(prefix="game-api-probe-") as temp:
            work = Path(temp)
            exe = work / "GameApiProbe.exe"
            refs = [fw / "System.Web.Extensions.dll"] + [data / "Managed" / (n + ".dll") for n in MANAGED]
            sources = api_sources(offline=True, online=True) + [Path(__file__).with_name("GameApiProbe.cs")]
            sources += [path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs"]
            sources.append(Path(__file__).with_name("AllyReliefProbe.cs"))
            _run([str(fw / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe)]
                 + ["/r:" + str(p) for p in refs] + [str(p) for p in sources])
            _run([str(exe), str(data), str(work), str(ROOT / "CustomLords/Hard Lords/The Iron Warden")],
                 cwd=work, timeout=120)
