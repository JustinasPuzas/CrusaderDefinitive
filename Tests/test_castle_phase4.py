"""Offline integration & invariant checks for Castle Planning Phase 4 (All-A 1A+5A):
Adaptive Lush-map protection (>=35% oasis, 240 fertile farm tiles + minerals),
atomic 9/9 3x3 zero-gap flush moats across all 3 rings (outer R3 -> flanks -> R2 -> R1),
dh>=130 plateau skip, segmented projecting-tower frontage (a88e69d8 fix),
dry Ring 1 crossings, DRAWBRIDGE=105 pre-dig sequencing + PlayerOrders.SetDrawbridgeRaised(1008),
0 self-trapping across 3 rings, digger sourcing guardrails, and Phase 1 Clearance FSM."""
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


class CastlePhase4Test(unittest.TestCase):
    def test_castle_phase4_checks(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="castle-phase4-") as temp:
            folder = Path(temp)
            exe = folder / "CastlePhase4Checks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("CastlePhase4Checks.cs"))
            _run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/optimize+", "/platform:x64", "/out:" + str(exe),
                  *["/r:" + str(path) for path in refs], *map(str, sources)])
            _run([str(exe), str(data / "Managed")], cwd=folder, timeout=30)

    def test_phase4_source_contracts(self):
        orders_src = (ROOT / "Shared/Game/PlayerOrders.cs").read_text(encoding="utf-8")
        enclosure_src = (ROOT / "Shared/Game/TeamEnclosure.cs").read_text(encoding="utf-8")
        layers_src = (ROOT / "Shared/Game/CastleLayers.cs").read_text(encoding="utf-8")
        phase2_src = (ROOT / "Shared/Game/CastlePhase2Planner.cs").read_text(encoding="utf-8")
        moat_src = (ROOT / "Mods/PlayerSkirmish/FrontierMoat.cs").read_text(encoding="utf-8")
        width_src = (ROOT / "Mods/PlayerSkirmish/FrontierWallWidth.cs").read_text(encoding="utf-8")
        gates_src = (ROOT / "Mods/PlayerSkirmish/FrontierWorkerGates.cs").read_text(encoding="utf-8")

        self.assertIn("SetDrawbridgeRaised(int id, bool raised)", orders_src)
        self.assertIn("Enums.GameActionCommand.DrawbridgeState", orders_src)
        self.assertIn("Enums.GameActionValues.RAISE_DRAWBRIDGE", orders_src)
        self.assertIn("Enums.GameActionValues.LOWER_DRAWBRIDGE", orders_src)

        self.assertIn("LushOasisThresholdPercent = 35", enclosure_src)
        self.assertIn("LushInnerFarmReserveTarget = 240", enclosure_src)
        self.assertIn("DrawbridgeStructureType = 49", enclosure_src)
        self.assertIn("TryComputeDrawbridgeCursor(", enclosure_src)
        self.assertIn("SurveyLushEstate(", enclosure_src)
        self.assertIn("ReserveLushFarmTilesFromSurvey(", enclosure_src)
        self.assertIn("InnerFarmReserve", enclosure_src)

        self.assertIn("DrawbridgeStructureType", layers_src)
        self.assertIn("ReserveLushInnerFarmTiles(", phase2_src)

        self.assertIn("IsFrontierLushMap(", moat_src)
        self.assertIn("IsOasisTileAllowedForDefense(", moat_src)
        self.assertIn("TryPlacePendingDrawbridge(", moat_src)
        self.assertIn("MoatBlockedByPendingDrawbridge(", moat_src)
        self.assertIn("MoatPatchesJoin(", moat_src)
        self.assertIn("MoatCellPriority(", moat_src)
        self.assertIn("MAPPER_DRAWBRIDGE", moat_src)

        self.assertIn("IsOasisTileAllowedForDefense(", width_src)
        self.assertIn("ManageFrontierDrawbridges(", gates_src)
        self.assertIn("SetDrawbridgeRaised(", gates_src)
