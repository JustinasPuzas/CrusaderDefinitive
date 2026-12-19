"""Offline integration & invariant checks for Castle Planning Phase 5 (All-A, Owner Decision 4A):
Tier A 1:1 ARAB_HORSEMAN + PORTABLE_SHIELD paced patrol (4 pairs start, 460g/0st, cap 6,
bijective patrolShieldByRider, 4-state speed-paced FSM: Assemble -> PacedTransit -> AnchorSkirmish -> MeleeBreakout)
graduating to Tier B fortified resource outpost (Ring 1 sealed, gold >= 2200, food >= 65, stone >= bill + 40,
Phase 1 Clearance FSM clear, haul gates + 4-5 +2 Lookouts 110 + 1 Square 113 w/ Ballista + verified stairs,
TowerBattery crew cap 70 -> 120, ARCHER -> XBOWMAN manning, Tier A release on graduation, and ConstrainedFallback)."""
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


class CastlePhase5Test(unittest.TestCase):
    def test_castle_phase5_checks(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="castle-phase5-") as temp:
            folder = Path(temp)
            exe = folder / "CastlePhase5Checks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("CastlePhase5Checks.cs"))
            _run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/optimize+", "/platform:x64", "/out:" + str(exe),
                  *["/r:" + str(path) for path in refs], *map(str, sources)])
            _run([str(exe), str(data / "Managed")], cwd=folder, timeout=30)

    def test_phase5_source_contracts(self):
        phase5_src = (ROOT / "Shared/Game/CastlePhase5Outpost.cs").read_text(encoding="utf-8")
        shields_src = (ROOT / "Mods/PlayerSkirmish/FrontierShields.cs").read_text(encoding="utf-8")
        cavalry_src = (ROOT / "Mods/PlayerSkirmish/FrontierCavalry.cs").read_text(encoding="utf-8")
        outpost_src = (ROOT / "Mods/PlayerSkirmish/FrontierResourcePerimeter.cs").read_text(encoding="utf-8")
        battery_src = (ROOT / "Mods/PlayerSkirmish/FrontierTowerBattery.cs").read_text(encoding="utf-8")
        siege_src = (ROOT / "Mods/PlayerSkirmish/FrontierSiege.cs").read_text(encoding="utf-8")

        self.assertIn("enum PatrolPairState", phase5_src)
        self.assertIn("Assemble = 0", phase5_src)
        self.assertIn("PacedTransit = 1", phase5_src)
        self.assertIn("AnchorSkirmish = 2", phase5_src)
        self.assertIn("MeleeBreakout = 3", phase5_src)
        self.assertIn("BasePairs = 4", phase5_src)
        self.assertIn("MaxPairs = 6", phase5_src)
        self.assertIn("GoldFloor = 500", phase5_src)
        self.assertIn("FoodFloor = 35", phase5_src)
        self.assertIn("OutpostMinTotalTowers = 2", phase5_src)
        self.assertIn("OutpostMinLookouts = 1", phase5_src)
        self.assertIn("OutpostPreferredLookouts = 4", phase5_src)
        self.assertIn("OutpostMaxLookouts = 5", phase5_src)
        self.assertIn("OutpostTargetSquares = 1", phase5_src)
        self.assertIn("MeetsOutpostTowerMinimum(", phase5_src)
        self.assertIn("OutpostGoldFloor = 2200", phase5_src)
        self.assertIn("OutpostFoodFloor = 65", phase5_src)
        self.assertIn("OutpostStoneReserveMargin = 40", phase5_src)
        self.assertIn("ConstrainedFallback", phase5_src)
        self.assertIn("PlanResourceOutpost(", phase5_src)

        self.assertIn("patrolShieldByRider", shields_src)
        self.assertIn("patrolRiderByShield", shields_src)
        self.assertIn("RunTierAResourcePatrol(", shields_src)
        self.assertIn("ReleaseTierAPatrol(", shields_src)
        self.assertIn("IsPatrolRiderInMeleeBreakout(", shields_src)

        self.assertIn("IsPatrolRiderInMeleeBreakout(", cavalry_src)

        self.assertIn("PlanResourceOutpost(", outpost_src)
        self.assertIn("IsTierBOutpostStandingAndManned(", outpost_src)
        self.assertIn("IsRemoteClusterContestedByClearance(", outpost_src)
        self.assertIn("ConstrainedFallback", outpost_src)

        self.assertIn("TowerBatteryCrewLookupRange=120", battery_src)
        self.assertIn("IsResourceOutpostTower(", battery_src)

        self.assertIn("TierAPatrolRidersNeeded", siege_src)
        self.assertIn("TierAPatrolEngineersNeeded", siege_src)
