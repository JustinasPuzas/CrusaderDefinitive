"""Offline integration & benchmark checks for Castle Planning Phase 3 (All-A Decision 2A): shared Allied Union Ring 2 + Ring 3 (<=16 gap, keeps <=72), zero-alloc 2x2 internal divider (<=19,602 nodes) clipped to r3_int \\ ring_m, 2 wide friendly gates (GATE_STONE2A/B, 20 stone), WorkFor split, stone savings, A<->B 3x3 dry pathing, closed-divider isolation, runtime breach-gate closure/reopen, and synced FrontierWallPath."""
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


class CastlePhase3Test(unittest.TestCase):
    def test_castle_phase3_checks(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="castle-phase3-") as temp:
            folder = Path(temp)
            exe = folder / "CastlePhase3Checks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("CastlePhase3Checks.cs"))
            _run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/optimize+", "/platform:x64", "/out:" + str(exe),
                  *["/r:" + str(path) for path in refs], *map(str, sources)])
            _run([str(exe), str(data / "Managed")], cwd=folder, timeout=30)

    def test_phase3_source_contracts(self):
        scratch_src = (ROOT / "Shared/Game/CastlePlanScratch.cs").read_text(encoding="utf-8")
        enclosure_src = (ROOT / "Shared/Game/TeamEnclosure.cs").read_text(encoding="utf-8")
        union_src = (ROOT / "Shared/Game/CastlePhase3AlliedUnion.cs").read_text(encoding="utf-8")
        castle_src = (ROOT / "Mods/PlayerSkirmish/Castle.cs").read_text(encoding="utf-8")
        gates_src = (ROOT / "Mods/PlayerSkirmish/FrontierWorkerGates.cs").read_text(encoding="utf-8")
        frontier_src = (ROOT / "Mods/PlayerSkirmish/Frontier.cs").read_text(encoding="utf-8")

        self.assertIn("SolveInternalDivider(", scratch_src)
        self.assertIn("VerifyClosedDividerIsolated(", scratch_src)
        self.assertIn("RoleDividerWall = 11", scratch_src)
        self.assertIn("AlliedUnionMaxKeepDistance = 72", enclosure_src)
        self.assertIn("AlliedUnionMaxTerritoryGap = 16", enclosure_src)
        self.assertIn("LargeGateStoneCost = 20", enclosure_src)
        self.assertIn("UnionGroup", enclosure_src)
        self.assertIn("DividerTag", enclosure_src)
        self.assertIn("PlanAlliedUnionRing2(", union_src)
        self.assertIn("PlanAlliedUnionRing3(", union_src)
        self.assertIn("ShouldFuseAlliedUnion(", union_src)
        self.assertIn("FrontierWallPath(List<Building> group,int stage,string unionGroup,string dividerTag)", castle_src)
        self.assertIn("ManageAlliedDividerGates(", gates_src)
        self.assertIn("TeamEnclosure.AlliedUnionMaxKeepDistance", frontier_src)
