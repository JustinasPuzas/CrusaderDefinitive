"""Offline regression checks for Wave 2.2 (ticket 30b3737f, from 3594ee35 on ef4caba5):
1. P0 Crater Lake Ring 2 compact sizing (no 253->396 bloat) & zero 0-attempt Ring 2 wall stall (Crater Lake / River Crossing).
2. P0 Open Desert post-demotion rubble tile (struct != 0, path == 0) BypassCurtain routing + zero-duplicate RefreshCurtain.
3. P1 MP-Two Falls cross-ally Ring 1 service exclusion + multi-tile (3x3-10x10 building footprint) BypassCurtain detour.
4. P1 Bow Ridge rocky keep estate StoneBarracks (10x10 [-2..+7]) outward flat-valley fallback search + farm/slope BypassCurtain.
5. P1 Tier B fortified resource outpost 900g / 40f / bill+25s gate & BuildFrontierResourcePerimeter alignment.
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


class BenchmarkRegressions30b3737fTest(unittest.TestCase):
    def test_benchmark_regressions_30b3737f_checks(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        tmp_base = Path("D:/tmp") if Path("D:/").exists() else None
        if tmp_base is not None:
            tmp_base.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix="30b3737f-regression-checks-", dir=str(tmp_base) if tmp_base else None) as temp:
            folder = Path(temp)
            exe = folder / "BenchmarkRegressions30b3737fChecks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("BenchmarkRegressions30b3737fChecks.cs"))
            _run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe),
                  *["/r:" + str(path) for path in refs], *map(str, sources)])
            _run([str(exe), str(data / "Managed")], cwd=folder, timeout=60)

    def test_wave22_source_contracts(self):
        phase2_src = (ROOT / "Shared/Game/CastlePhase2Planner.cs").read_text(encoding="utf-8")
        castle_src = (ROOT / "Mods/PlayerSkirmish/Castle.cs").read_text(encoding="utf-8")
        layers_src = (ROOT / "Shared/Game/CastleLayers.cs").read_text(encoding="utf-8")
        enclosure_src = (ROOT / "Shared/Game/TeamEnclosure.cs").read_text(encoding="utf-8")
        frontier_layers_src = (ROOT / "Mods/PlayerSkirmish/FrontierCastleLayers.cs").read_text(encoding="utf-8")
        phase5_src = (ROOT / "Shared/Game/CastlePhase5Outpost.cs").read_text(encoding="utf-8")
        outpost_src = (ROOT / "Mods/PlayerSkirmish/FrontierResourcePerimeter.cs").read_text(encoding="utf-8")

        self.assertIn("CompactRing2MinPads", phase2_src)
        self.assertIn("GateStandingDefensively(", castle_src)
        self.assertIn("OwnGateOutlets", layers_src)
        self.assertIn("blockedRun.Count<48", enclosure_src)
        self.assertIn("AlliedRing1ServiceBlocked(", frontier_layers_src)
        self.assertIn("valley barracks fallback", frontier_layers_src)
        self.assertIn("OutpostGoldFloor = 900", phase5_src)
        self.assertIn("OutpostFoodFloor = 40", phase5_src)
        self.assertIn("OutpostStoneReserveMargin = 25", phase5_src)
        self.assertIn("gold>=900, food>=40, stone>=bill+25", outpost_src)
        self.assertIn("hud->gold<500 || hud->total_food<30", outpost_src)


if __name__ == "__main__":
    unittest.main()
