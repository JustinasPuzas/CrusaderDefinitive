"""Offline regression checks for live victory check 3ac5e3a2 (aad24941):
1. Verified breach ground path (rejects compact intact castle & intact enemy gatehouse) + 2100t assault stall watchdog / 3600t blacklist resuming siege bombardment.
2. 0-gold C2/C3/CRENAL=26 widening at ~180g wartime gold (60t cadence, independent sealed-ring widening), wartime PlanRing3 / GrowFrontier with resourcePerimeter + relaxed Ring 3 gates, and BypassCurtain on Ring 1 slopes & non-rectangular Ring 2 contours.
3. Sector-only Clearance pause (Open Desert), terraced exact-6x6 StoneBarracks fallback (Bow Ridge), and MP-Two Falls S1 close-ally keep-estate hovel/orchard/quarry fallback.
4. Wartime CombatSurge (+5) lean gold reserve (~200g Dancing Bear without churn) + wood-surplus Fletcher scaling.
"""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir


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


class BenchmarkRegressions3ac5e3a2Test(unittest.TestCase):
    def test_benchmark_regressions_3ac5e3a2_checks(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="3ac5e3a2-regression-checks-") as temp:
            folder = Path(temp)
            exe = folder / "BenchmarkRegressions3ac5e3a2Checks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("BenchmarkRegressions3ac5e3a2Checks.cs"))
            _run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe),
                  *["/r:" + str(path) for path in refs], *map(str, sources)])
            _run([str(exe), str(data / "Managed")], cwd=folder, timeout=60)


if __name__ == "__main__":
    unittest.main()
