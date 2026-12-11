"""Measure native peasant arrivals with open housing and a drained campfire.

Run directly to retain a reproducible experiment folder. Ordinary player orders
construct the fixture, change taxes and recruit peasants. The C# probe reads
native peasant identities without writing game memory.
"""
from pathlib import Path
import argparse
import json
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir


def run(work, targets=(60, 80, 90, 100), duration=12000, seed=1234):
    work.mkdir(parents=True, exist_ok=True)
    data = find_game() / (GAME_NAME + '_Data')
    framework = framework_dir()
    exe = work / 'FrontierPopularityProbe.exe'
    refs = [framework / 'System.Web.Extensions.dll']
    refs.extend(data / 'Managed' / (name + '.dll') for name in MANAGED)
    sources = api_sources(offline=True) + [ROOT / 'Tests/FrontierPopularityProbe.cs']
    command = [str(framework / 'csc.exe'), '/nologo', '/unsafe', '/optimize+',
               '/platform:x64', '/out:' + str(exe)]
    command.extend('/r:' + str(path) for path in refs)
    command.extend(map(str, sources))
    subprocess.run(command, check=True)
    results = []
    for target in targets:
        folder = work / str(target)
        folder.mkdir(exist_ok=True)
        with (folder / 'probe.log').open('w', encoding='utf-8') as output:
            result = subprocess.run([str(exe), str(data), str(folder), str(target),
                                     str(duration), str(seed)], cwd=folder,
                                    stdout=output, stderr=subprocess.STDOUT, timeout=180)
        report = folder / ('popularity-' + str(target) + '.json')
        if report.is_file():
            observation = json.loads(report.read_text())
            results.append(observation)
            print(target, observation['arrivalCount'], observation['popularityMin'],
                  observation['popularityMax'], observation['minHousing'],
                  observation['maxPeasants'], result.returncode, flush=True)
        else:
            print((folder / 'probe.log').read_text(), flush=True)
        if result.returncode:
            raise RuntimeError('Native popularity probe failed for target ' + str(target))
    (work / 'results.json').write_text(json.dumps(results, indent=2))
    return results


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--work', type=Path, default=Path(tempfile.mkdtemp(prefix='frontier-popularity-')))
    parser.add_argument('--targets', nargs='+', type=int, choices=(60, 80, 90, 100),
                        default=[60, 80, 90, 100])
    parser.add_argument('--ticks', type=int, default=12000)
    parser.add_argument('--seed', type=int, default=1234)
    args = parser.parse_args()
    if args.ticks < 2000:
        parser.error('Use at least 2,000 measurement ticks.')
    print(args.work, flush=True)
    run(args.work, args.targets, args.ticks, args.seed)
