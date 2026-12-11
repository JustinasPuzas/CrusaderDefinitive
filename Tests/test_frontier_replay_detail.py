"""A real workplace changes staffing, goes to sleep and reopens in the recorded timeline."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir


def record(work, data):
    framework = framework_dir()
    exe = work / "FrontierReplayDetailProbe.exe"
    refs = [framework / "System.Web.Extensions.dll", *(data / "Managed" / (name + ".dll") for name in MANAGED)]
    sources = [*api_sources(offline=True), *(p for p in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if p.name != "Match.cs"),
               Path(__file__).with_name("FrontierReplayDetailProbe.cs")]
    subprocess.run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe),
                    *["/r:" + str(ref) for ref in refs], *map(str, sources)], check=True)
    subprocess.run([str(exe), str(data), str(work)], cwd=work, check=True, timeout=120)
    return json.loads((work / "workplaces.json").read_text(encoding="utf-8-sig"))


class FrontierReplayDetailTest(unittest.TestCase):
    def test_paid_sleep_and_staffing_timeline(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Definitive Edition assemblies unavailable")
        with tempfile.TemporaryDirectory(prefix="replay-detail-") as tmp:
            match = record(Path(tmp), data)
        frames = match["frames"]
        sleep = next(frame for frame in frames if any(row[1] == 3 and row[6] == 1 for row in frame["buildingStates"]))
        sleeping = [row for row in sleep["buildingStates"] if row[1] == 3]
        self.assertEqual(len(sleeping), 2)
        self.assertTrue(all(row[6:9] == [1, 0, 1] for row in sleeping))
        ids = {row[4] for row in sleeping}
        self.assertFalse(any(worker[5] in ids for worker in sleep["workerStates"]))
        self.assertTrue(any(frame["tick"] > sleep["tick"] and all(row[6:9] == [0, 1, 1] for row in frame["buildingStates"] if row[4] in ids)
                            and {w[5] for w in frame["workerStates"] if w[1] == 3} == ids for frame in frames))
        self.assertTrue(any(w[1] == 3 and w[6] == 5 for f in frames for w in f["workerStates"]))
        self.assertTrue(all(value.startswith("data:image/png;base64,") for value in match["fortificationArt"].values()))
        self.assertIn("77", match["fortificationArt"])
