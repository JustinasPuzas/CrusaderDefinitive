"""Real paid mineral placement and unique quarry transport allocation."""
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir


class FrontierMineralTest(unittest.TestCase):
    def test_native_mineral_placement(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="frontier-mineral-") as temp:
            work = Path(temp)
            exe = work / "FrontierMineralProbe.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(p for p in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if p.name != "Match.cs")
            sources.append(Path(__file__).with_name("FrontierMineralProbe.cs"))
            subprocess.run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe),
                            *["/r:" + str(p) for p in refs], *map(str, sources)], check=True)
            subprocess.run([str(exe), str(data)], cwd=work, check=True, timeout=90)
            results = {}
            for policy in ("legacy", "frontier"):
                run_dir = work / policy
                run_dir.mkdir()
                result = subprocess.run([str(exe), str(data), policy], cwd=run_dir,
                                        capture_output=True, text=True, timeout=90)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                print(result.stdout, end="")
                results[policy] = dict((name, int(count)) for name, count in
                                       re.findall(r"Native \w+ (iron|quarry) placements (\d+)", result.stdout))
            self.assertGreaterEqual(results["frontier"]["iron"], results["legacy"]["iron"])
            self.assertGreaterEqual(results["frontier"]["quarry"], results["legacy"]["quarry"])


if __name__ == "__main__":
    unittest.main()
