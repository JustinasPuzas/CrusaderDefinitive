"""Offline regression checks for P0 Captain.RefreshCurtain duplicate-key ArgumentException (c428c277):
1. Reproduces DemoteUnbuildableTowerToCurtainWall -> RestoreContourWallsForRemovedTower -> RefreshCurtain()
   with overlapping TowerAccess + contour wall tiles and repeated demotions; confirms zero ArgumentException,
   deduplicated shared.Sites & curtain, and intact curtain sealing (IsClosed + LayerSealed).
2. Verifies RefreshCurtain() deterministic duplicate merging (Confirmed, higher Tries / active TowerAccess,
   newest LastAttempt / Next) and CurtainWork() deduplication regardless of input order.
3. Verifies stepped min-cut contours (PlanRing1/PlanRing2/PlanRing3/PlanAlliedUnionRing2/PlanResourceOutpost)
   never emit duplicate (X, Y, Mapper) sites.
4. Verifies TryBypass/ReplaceWalls (plus rollback), TryRelocateFailedTowerStair, Export/Import,
   SyncFrontierWalls, and audited dictionary lookups stay duplicate-free and never throw ArgumentException.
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


class RefreshCurtainDeduplicationTest(unittest.TestCase):
    def test_refresh_curtain_deduplication_checks(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="c428c277-refresh-curtain-") as temp:
            folder = Path(temp)
            exe = folder / "RefreshCurtainDeduplicationChecks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("RefreshCurtainDeduplicationChecks.cs"))
            _run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe),
                  *["/r:" + str(path) for path in refs], *map(str, sources)])
            _run([str(exe), str(data / "Managed")], cwd=folder, timeout=60)

    def test_no_raw_to_dictionary_in_castle_or_enclosure_sources(self):
        for rel in (
            "Mods/PlayerSkirmish/Castle.cs",
            "Shared/Game/TeamEnclosure.cs",
            "Shared/Game/CastleLayers.cs",
        ):
            src = (ROOT / rel).read_text(encoding="utf-8")
            self.assertFalse(".ToDictionary(" in src, f"Raw .ToDictionary( remains in {rel}")


if __name__ == "__main__":
    unittest.main()
