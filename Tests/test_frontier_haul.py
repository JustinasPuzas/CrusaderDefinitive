"""Native quarry delivery throughput at two distances and one to four ox tethers."""
from pathlib import Path
import argparse
import json
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir


def run(work, duration=30000, counts=(1, 2, 3, 4), distances=(30, 90)):
    work.mkdir(parents=True, exist_ok=True)
    data = find_game() / (GAME_NAME + "_Data")
    framework = framework_dir()
    exe = work / "FrontierHaulProbe.exe"
    refs = [framework / "System.Web.Extensions.dll"]
    refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
    sources = api_sources(offline=True)
    sources += [Path(__file__).with_name("FrontierHaulProbe.cs"), ROOT / "Mods/LargeMaps/NativeMapSession.cs"]
    subprocess.run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe),
                    *["/r:" + str(p) for p in refs], *map(str, sources)], check=True)
    subprocess.run([str(exe), str(data), str(work), "fixture"], cwd=work, check=True, timeout=60)
    results = []
    for distance in distances:
        for count in counts:
            log = work / f"haul-{distance}-{count}.log"
            with log.open("w", encoding="utf-8") as output:
                subprocess.run([str(exe), str(data), str(work), str(distance), str(count), str(duration)],
                               cwd=work, stdout=output, stderr=subprocess.STDOUT, check=True, timeout=180)
            result = json.loads((work / f"haul-{distance}-{count}.json").read_text())
            results.append(result)
            print(distance, count, result["delivered"], result["produced"], flush=True)
    (work / "results.json").write_text(json.dumps(results, indent=2))
    return results


class FrontierHaulTest(unittest.TestCase):
    def test_quarry_deliveries(self):
        with tempfile.TemporaryDirectory(prefix="frontier-haul-") as temp:
            results = run(Path(temp), 8000, (1, 3), (30,))
            self.assertTrue(all(item["delivered"] > 0 for item in results))
            self.assertTrue(all(item["quarryWorkers"] == item["quarryNeeded"] == 3 for item in results))
            self.assertGreaterEqual(results[1]["delivered"], results[0]["delivered"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--work", type=Path, default=Path(tempfile.mkdtemp(prefix="frontier-haul-")))
    parser.add_argument("--ticks", type=int, default=30000)
    parser.add_argument("--counts", type=int, nargs="+", choices=range(1, 9), default=[1, 2, 3, 4])
    parser.add_argument("--distances", type=int, nargs="+", choices=(30, 90), default=[30, 90])
    args = parser.parse_args()
    if args.ticks < 8000:
        parser.error("Use at least 8000 ticks to cover the first delivery cycle.")
    print(args.work, flush=True)
    run(args.work.resolve(), args.ticks, args.counts, args.distances)
