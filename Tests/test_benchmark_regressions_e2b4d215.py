"""Offline regression checks for Wave 2.1 follow-ups (ticket e2b4d215, from Grand Benchmark 2af7cb09):
1. P0 MP-Two Falls S1 PlanRing1 == null regression (keeps (292,390) & (324,359), dist=44.6) & follower-triggered Shared Allied Union Ring 2 publish/adoption (sharedWallAdopted == true).
2. P1 Bow Ridge StoneBarracks (mapper 87) DE 2.8.2 true 10x10 [-2..+7] flat footprint validation + terraced fallback, and Ring 1 wall (436,388) BypassCurtain after 4 attempts even with enemies in 16..31t ProblemBand/Clearance hysteresis (while keeping <=15t native Clearance pause).
3. P1 Tier B fortified outpost minimum lowered to >=2 total towers (>=1 Square + >=1 Lookout or >=2 Lookouts) for constrained Crater Lake / River Crossing mineral patches while preserving 4-5 Lookouts + 1 Square on wide open sites.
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


class BenchmarkRegressionsE2b4d215Test(unittest.TestCase):
    def test_benchmark_regressions_e2b4d215_checks(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="e2b4d215-regression-checks-") as temp:
            folder = Path(temp)
            exe = folder / "BenchmarkRegressionsE2b4d215Checks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("BenchmarkRegressionsE2b4d215Checks.cs"))
            _run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe),
                  *["/r:" + str(path) for path in refs], *map(str, sources)])
            _run([str(exe), str(data / "Managed")], cwd=folder, timeout=60)

    def test_wave21_source_contracts(self):
        layers_src = (ROOT / "Shared/Game/CastleLayers.cs").read_text(encoding="utf-8")
        service_src = (ROOT / "Shared/Game/CastleServicePolicy.cs").read_text(encoding="utf-8")
        outpost_src = (ROOT / "Shared/Game/CastlePhase5Outpost.cs").read_text(encoding="utf-8")
        castle_src = (ROOT / "Mods/PlayerSkirmish/Castle.cs").read_text(encoding="utf-8")
        frontier_src = (ROOT / "Mods/PlayerSkirmish/Frontier.cs").read_text(encoding="utf-8")
        perimeter_src = (ROOT / "Mods/PlayerSkirmish/FrontierResourcePerimeter.cs").read_text(encoding="utf-8")

        self.assertIn("Ring1AllyKeepHalo = 4", layers_src)
        self.assertIn("bool allowFollowerPublish=false", castle_src)
        self.assertIn("FollowerAlliedUnionStage2Ready(", frontier_src)

        self.assertIn("StoneBarracksMinOffset = -2", service_src)
        self.assertIn("StoneBarracksMaxOffset = 7", service_src)
        self.assertIn("nativeWallEnemyBlocked", castle_src)

        self.assertIn("OutpostMinTotalTowers = 2", outpost_src)
        self.assertIn("OutpostPreferredLookouts = 4", outpost_src)
        self.assertIn("MeetsOutpostTowerMinimum(", outpost_src)
        self.assertIn("MeetsOutpostTowerMinimum(", perimeter_src)


if __name__ == "__main__":
    unittest.main()
