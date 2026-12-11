"""Check accounting independently of the native simulation using the real HUD layout."""
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, find_game, framework_dir


class ReplayEconomyTest(unittest.TestCase):
    def test_orders_are_distinct_from_observed_payments(self):
        fw = framework_dir()
        managed = find_game() / (GAME_NAME + "_Data") / "Managed"
        if not (managed / "Assembly-CSharp.dll").is_file():
            self.skipTest("The installed native HUD declarations are required")
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            for name in MANAGED:
                shutil.copy2(managed / (name + ".dll"), work)
            exe = work / "EconomyTest.exe"
            subprocess.run([str(fw / "csc.exe"), "/nologo", "/unsafe", "/platform:x64",
                            "/out:" + str(exe), "/r:" + str(fw / "System.Web.Extensions.dll"),
                            *["/r:" + str(work / (n + ".dll")) for n in MANAGED],
                            str(ROOT / "Mods/PlayerSkirmish/ReplayEconomy.cs"),
                            str(ROOT / "Tests/ReplayEconomyData.cs")], check=True)
            result = subprocess.run([str(exe)], cwd=work, check=True, text=True, capture_output=True)
        data = json.loads(result.stdout)
        rows = sorted(data["ledger"], key=lambda r: r["issuedTick"])
        self.assertEqual([(r["kind"], r["status"]) for r in rows], [
            ("buy", "observed"), ("sell", "observed"), ("buy", "requested"),
            ("sell", "requested"), ("buy", "requested"), ("transfer", "dispatched"),
            ("buy", "requested"), ("buy", "observed")])
        self.assertEqual((rows[0]["quantity"], rows[0]["goldDelta"]), (5, -25))
        self.assertEqual((rows[1]["quantity"], rows[1]["goldDelta"]), (5, 10))
        self.assertIsNone(rows[2]["goldDelta"])
        self.assertEqual((rows[5]["otherSeat"], rows[5]["quantity"]), (4, 15))
        self.assertEqual(rows[-1]["tick"] - rows[-1]["issuedTick"], 8)
        self.assertEqual(rows[-1]["goldDelta"], -25)
        self.assertEqual([s["tick"] for s in data["samples"]], [1, 23, 24, 32])
        self.assertEqual(data["samples"][0]["upcomingPopularity"], 2)
        self.assertEqual(data["samples"][0]["factors"]["tax"], -2)
        self.assertEqual(data["samples"][-1]["observedGoldOut"], 75)
        self.assertEqual(data["samples"][-1]["observedGoldIn"], 210)
        self.assertEqual(data["samples"][-1]["observedFoodOut"], 15)
        self.assertEqual(data["samples"][0]["stocks"][4], 40)
        self.assertEqual(data["samples"][-1]["stocks"][4], 55)
        self.assertEqual(data["publicSamples"][0]["seat"], 4)
        self.assertEqual(data["publicSamples"][0]["counters"]["ironProduced"], 18)


if __name__ == "__main__":
    unittest.main()
