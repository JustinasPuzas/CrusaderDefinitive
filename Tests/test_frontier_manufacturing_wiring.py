"""Behavioral tests for live FrontierEconomy/Captain/FrontierSiege wiring of EconomyPolicy.Manufacturing lot-5 policies."""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir, has_windows_compiler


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


class FrontierManufacturingWiringTest(unittest.TestCase):
    def test_frontier_manufacturing_wiring_checks(self):
        """Verifies arid Bread ladder, discrete Double Rations, 4-way bridged Ale/Brewery ramp, and all-9-chain hybrid top-ups."""
        if not has_windows_compiler():
            self.skipTest(".NET Framework compiler unavailable")
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="frontier-mfg-wiring-") as temp:
            folder = Path(temp)
            exe = folder / "FrontierManufacturingWiringChecks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("FrontierManufacturingWiringChecks.cs"))
            _run([
                str(framework / "csc.exe"), "/nologo", "/utf8output", "/unsafe", "/platform:x64",
                "/out:" + str(exe),
                *["/r:" + str(path) for path in refs],
                *map(str, sources),
            ])
            result = _run([str(exe), str(data / "Managed")], cwd=folder, timeout=30)
            self.assertIn("PASS: FrontierManufacturingWiringChecks", result.stdout)


if __name__ == "__main__":
    unittest.main()
