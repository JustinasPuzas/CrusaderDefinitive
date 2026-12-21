"""Offline regression checks for Wave 2.6 (ticket fc25f67b):
1. P0 Allied standing wall counts as exists before BypassCurtain (kills MP-Two Falls 263x loop
   on Seat 2 wall 310,375 and seals Ring 1 cleanly while opposing enemy walls still trigger bypass).
2. P0 Quarry-to-stockpile ox-haul lane clearance:
   - 10x10 exterior fallback (BedouinStockade, StoneBarracks, MercenaryPost) rejects pads pinching
     straight-line and BFS quarry/ox-tether/iron-mine -> stockpile ox corridors (Border Patrol 257,372);
   - Ring 2 / Ring 3 contours open wide passable haul gates across active quarry/iron ox corridors
     and keep manufacturing/overflow pads and flush moats off the haul lane.
3. P1 River Crossing CPU/bypass spin elimination & wartime Ring 3 army-readiness throttle:
   - Per-tile BypassCurtain cooldown (>= 180 ticks) + per-tick cap (<= 2/tick) + no same-tile spin;
   - Wartime Ring 3 (tier >= 3) requires ownArmy >= 45 && threat < 4 && stone >= 40 in BuildCurtain
     and army/threat readiness in TradeFrontierStone while Ring 1/2 sealing and breach repairs proceed;
   - PlanRing3 outer-overflow wall cap tightens open rings and rejects unsustainable 396+ wall bloat.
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


class BenchmarkRegressionsFc25f67bTest(unittest.TestCase):
    def test_benchmark_regressions_fc25f67b_checks(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        tmp_base = Path("D:/tmp") if Path("D:/").exists() else None
        if tmp_base is not None:
            tmp_base.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix="fc25f67b-regression-checks-", dir=str(tmp_base) if tmp_base else None) as temp:
            folder = Path(temp)
            exe = folder / "BenchmarkRegressionsFc25f67bChecks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("BenchmarkRegressionsFc25f67bChecks.cs"))
            _run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/optimize+", "/platform:x64", "/out:" + str(exe),
                  *["/r:" + str(path) for path in refs], *map(str, sources)])
            _run([str(exe), str(data / "Managed")], cwd=folder, timeout=60)

    def test_wave26_source_contracts(self):
        castle_src = (ROOT / "Mods/PlayerSkirmish/Castle.cs").read_text(encoding="utf-8")
        layers_src = (ROOT / "Mods/PlayerSkirmish/FrontierCastleLayers.cs").read_text(encoding="utf-8")
        eco_src = (ROOT / "Mods/PlayerSkirmish/FrontierEconomy.cs").read_text(encoding="utf-8")
        enclosure_src = (ROOT / "Shared/Game/TeamEnclosure.cs").read_text(encoding="utf-8")
        phase2_src = (ROOT / "Shared/Game/CastlePhase2Planner.cs").read_text(encoding="utf-8")
        phase3_src = (ROOT / "Shared/Game/CastlePhase3AlliedUnion.cs").read_text(encoding="utf-8")

        self.assertIn("IsFriendlyWallOwner(", castle_src)
        self.assertIn("SyncAlliedOwnersToEnclosure(", castle_src)
        self.assertIn("SetAlliedOwners(", enclosure_src)
        self.assertIn("CollectMineralHaulCorridorTiles(", layers_src)
        self.assertIn("ComputeMineralHaulCorridors(", phase2_src)
        self.assertIn("ComputeMineralHaulCorridors(", phase3_src)
        self.assertIn("BypassTileCooldownTicks", castle_src)
        self.assertIn("MaxBypassCallsPerTick", castle_src)
        self.assertIn("IsBypassTileCooling(", castle_src)
        self.assertIn("Ring3WallThrottledForArmyReadiness(", castle_src)
        self.assertIn("IsRing3CurtainThrottled(", castle_src)
        self.assertIn("IsRing3CurtainThrottled(", eco_src)
        self.assertIn("MaxRing3BuiltWallSites", phase2_src)


if __name__ == "__main__":
    unittest.main()
