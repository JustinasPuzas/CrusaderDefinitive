"""Offline integration & benchmark checks for Castle Planning Phase 2 (All-A): <10ms/0B CastlePlanScratch, Ring 2 mfg + 3x3 lanes, Ring 3 weighted min-cut + 0 ford walls + 400w<=73 cap, Back2Back (83,321) 28-cycle pinch rejection, single-owner wall belt + CRENAL=26 DE 2.8.2 rules + flush moat, and Ring 3 overflow pad fallback."""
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


class CastlePhase2Test(unittest.TestCase):
    def test_castle_phase2_checks(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="castle-phase2-") as temp:
            folder = Path(temp)
            exe = folder / "CastlePhase2Checks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("CastlePhase2Checks.cs"))
            _run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/optimize+", "/platform:x64", "/out:" + str(exe),
                  *["/r:" + str(path) for path in refs], *map(str, sources)])
            _run([str(exe), str(data / "Managed")], cwd=folder, timeout=30)

    def test_phase2_source_contracts(self):
        scratch_src = (ROOT / "Shared/Game/CastlePlanScratch.cs").read_text(encoding="utf-8")
        enclosure_src = (ROOT / "Shared/Game/TeamEnclosure.cs").read_text(encoding="utf-8")
        planner_src = (ROOT / "Shared/Game/CastlePhase2Planner.cs").read_text(encoding="utf-8")
        wall_width_src = (ROOT / "Mods/PlayerSkirmish/FrontierWallWidth.cs").read_text(encoding="utf-8")
        layers_src = (ROOT / "Mods/PlayerSkirmish/FrontierCastleLayers.cs").read_text(encoding="utf-8")
        castle_src = (ROOT / "Mods/PlayerSkirmish/Castle.cs").read_text(encoding="utf-8")
        frontier_src = (ROOT / "Mods/PlayerSkirmish/Frontier.cs").read_text(encoding="utf-8")

        self.assertIn("MaxNodes = MaxDivGrid * MaxDivGrid + 2", scratch_src)
        self.assertIn("MaxEdges = MaxNodes * 10", scratch_src)
        self.assertIn("AllocateConnectedOverflowPads(", scratch_src)
        self.assertIn("ComputeSingleOwnerWallBelt(", scratch_src)
        self.assertIn("CrenelFlag = 0x0200", enclosure_src)
        self.assertIn("IsAllowedImportMapper(", enclosure_src)
        self.assertIn("PlanRing2(", planner_src)
        self.assertIn("PlanRing3(", planner_src)
        self.assertIn("MAPPER_CRENAL", wall_width_src)
        self.assertIn("AdjacentToLookoutTower(", wall_width_src)
        self.assertIn("HasCrenelSupportNeighbor(", wall_width_src)
        self.assertIn("TeamEnclosure.SolidWall(", wall_width_src)
        self.assertIn("Ring3Layer", layers_src)
        self.assertIn("PlanRingForStage(", castle_src)
        self.assertIn("ringStage==2", frontier_src)
