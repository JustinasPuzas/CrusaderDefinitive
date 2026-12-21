"""Offline regression checks for FrontierSettlement lockstep raw status -1 async confirmation,
in-flight settlementRequests pad collision protection, and exact DE 2.8.2 Mercenary Post (86) 10x10 [-2..+7] footprint.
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


class SettlementLockstepAndMercenaryPostTest(unittest.TestCase):
    def test_settlement_lockstep_and_mercenary_post_checks(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="settlement-lockstep-mercpost-") as temp:
            folder = Path(temp)
            exe = folder / "SettlementLockstepAndMercenaryPostChecks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("SettlementLockstepAndMercenaryPostChecks.cs"))
            _run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe),
                  *["/r:" + str(path) for path in refs], *map(str, sources)])
            _run([str(exe), str(data / "Managed")], cwd=folder, timeout=60)

    def test_settlement_and_mercenary_post_source_contracts(self):
        settlement = (ROOT / "Mods/PlayerSkirmish/FrontierSettlement.cs").read_text(encoding="utf-8")
        service = (ROOT / "Shared/Game/CastleServicePolicy.cs").read_text(encoding="utf-8")
        layers = (ROOT / "Mods/PlayerSkirmish/FrontierCastleLayers.cs").read_text(encoding="utf-8")
        recruit = (ROOT / "Mods/PlayerSkirmish/FrontierRecruitPlacement.cs").read_text(encoding="utf-8")

        # Stale status < 0 immediate-failure whitelist must be removed; all builds confirm asynchronously.
        self.assertNotIn("status < 0 && !initialRecruit", settlement)
        self.assertNotIn('"native placement response "', settlement)
        self.assertIn("public bool AcceptsRawFailure { get { return true; } }", settlement)
        self.assertIn("FootprintOverlapsInFlightSettlement(", settlement)
        self.assertIn("RecordSettlementSiteRefusal(", settlement)

        # DE 2.8.2 MAPPER_BARRACKS_WOOD (86) exact 10x10 [-2..+7] bounds enforced across policy, layers & recruit.
        self.assertIn("MercenaryPostMinOffset = -2", service)
        self.assertIn("MercenaryPostMaxOffset = 7", service)
        self.assertIn("MercenaryPostFootprintValid(", service)
        self.assertIn("MercenaryPostFootprintValid(", layers)
        self.assertIn("MercenaryPostFootprintValid(", recruit)


if __name__ == "__main__":
    unittest.main()
