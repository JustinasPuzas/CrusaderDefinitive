"""Offline regression checks for live checkpoint 82676cac (388c65c8) Wave 2 polish:
1. Wartime C2/C3/CRENAL=26 widening throttle behind army/gold parity (stone>=65 + parity/gold>=260, or stone>=95 overflow) + hard unsealed-ring invariant.
2. Ring 2 CoreAccessReady relaxation for pre-Ring-2 straddling STRUCT_ENGINEERS_GUILD (type 24) + Border Patrol 292/292 LayerSealed=true & demoted tower contour restoration -> PlanRing3 unlock.
3. MP-Two Falls close allied cluster (keeps (292,390) & (324,359), dist=44.6) Ring 1 ally-keep collision avoidance + architect Shared Allied Union Ring 2 publish & follower adoption (sharedWallAdopted=true).
4. Bow Ridge StoneBarracks (mapper 87) DE 2.8.2 footprint validation + exact 5x5 terrace fallback, BypassCurtain deferral & trigger at Tries>=4 on (436,388), and CombatSurge Positive Fear +1 target & compact fallback.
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


class BenchmarkRegressions82676cacTest(unittest.TestCase):
    def test_benchmark_regressions_82676cac_checks(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="82676cac-regression-checks-") as temp:
            folder = Path(temp)
            exe = folder / "BenchmarkRegressions82676cacChecks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("BenchmarkRegressions82676cacChecks.cs"))
            _run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe),
                  *["/r:" + str(path) for path in refs], *map(str, sources)])
            _run([str(exe), str(data / "Managed")], cwd=folder, timeout=60)


if __name__ == "__main__":
    unittest.main()
