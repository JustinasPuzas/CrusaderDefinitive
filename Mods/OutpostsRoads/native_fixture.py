"""Build the forward-pad fixture or execute it in the project's native runner."""

import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, NATIVE_SHA256, api_sources, default_profile, find_game, framework_dir


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def save_json(path, data):
    path.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")


def compile_fixture(output, data):
    here = Path(__file__).resolve().parent
    inputs = [here / "ForwardPadProbe.cs", ROOT / "Mods/LargeMaps/NativeMapSession.cs", *api_sources(offline=True)]
    framework = framework_dir()
    references = [framework / "System.Web.Extensions.dll",
                  *(data / "Managed" / (name + ".dll") for name in MANAGED)]
    engine = data / "Plugins/x86_64/CrusaderDE.dll"
    exe = output / "ForwardPadProbe.exe"
    if digest(engine) != NATIVE_SHA256:
        raise ValueError("The fixture uses the supported DE 2.8.2 native build.")
    tracked = inputs + [Path(__file__), engine, *references]
    before = {path: digest(path) for path in tracked}
    cmd = [str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe)]
    cmd += ["/r:" + str(p) for p in references]
    cmd += [str(p) for p in inputs]
    subprocess.run(cmd, cwd=output, check=True)
    manifest = {
        "inputs": {str(path): sha for path, sha in before.items()},
        "executable": digest(exe),
    }
    save_json(output / "build.json", manifest)
    return exe, before


def debit(placement, start="Before", end="After"):
    keys = ("Gold", "Wood", "Stone")
    return tuple(placement[start][key] - placement[end][key] for key in keys)


def paid(placement):
    building = placement["Building"]
    return (
        building is not None
        and building["Owner"] == placement["Seat"]
        and building["Type"] == placement["ExpectedType"]
        and bool(placement["Footprint"])
        and debit(placement, "IdleBefore", "Before") == (0, 0, 0)
        and all(amount >= 0 for amount in debit(placement))
        and any(debit(placement))
    )


def assess(control, forward):
    if not paid(control):
        return "inconclusive: matched near-home placement or debit failed"
    cost = debit(control)
    if not forward["Submitted"]:
        return "inconclusive: pad survey prevented placement"
    if forward["Pad"]["Elevation"] != control["Pad"]["Elevation"]:
        return "inconclusive: pad elevation differs from control"
    if forward["TroopsWithin12"]:
        return "inconclusive: troops present at the forward pad"
    if any(forward["Before"][key] < amount for key, amount in zip(("Gold", "Wood", "Stone"), cost)):
        return "inconclusive: fewer resources than the matched near-home cost"
    if paid(forward) and debit(forward) == cost:
        return "accepted at matched debit"
    if (not forward["Observed"] and debit(forward) == (0, 0, 0)
            and debit(forward, "IdleBefore", "Before") == (0, 0, 0)):
        return "rejected on this pad without debit"
    return "inconclusive: readback or debit differs from control"


def read_results(output):
    seats = [json.loads((output / f"seat-{seat}/seat-{seat}.json").read_text(encoding="utf-8"))
             for seat in (1, 2)]
    assert [row["seat"] for row in seats] == [1, 2]
    assert all(row["playerID"] == row["seat"] and row["seed"] == 615 and row["width"] == 800 for row in seats)
    assert [[(keep["Owner"], keep["X"], keep["Y"]) for keep in row["keeps"]] for row in seats][0] == [
        (keep["Owner"], keep["X"], keep["Y"]) for keep in seats[1]["keeps"]
    ]
    summaries = []
    for row in seats:
        orders = {p["Role"]: p for p in row["placements"]}
        findings = {name: assess(orders[f"near-{name}"], orders[f"forward-{name}"])
                    for name in ("hovel", "tower")}
        route = row["route"]
        summaries.append({
            "seat": row["seat"],
            "forward": findings,
            "workerRoute": bool(route and route["Completed"]),
            "workerSerial": route["Serial"] if route else None,
            "routeSamples": len(route["Samples"]) if route else 0,
        })
    for name in ("hovel", "tower"):
        points = [next(p["Requested"] for p in row["placements"] if p["Role"] == f"forward-{name}")
                  for row in seats]
        if points[0] != points[1]:
            raise ValueError(f"Mismatched forward {name} pads across seats.")
    return summaries


def run_fixture(exe, output, data, inputs):
    map_path = output / "forward-pad.map"
    outputs = {}
    for phase in ("write", "1", "2"):
        folder = output / ("editor" if phase == "write" else f"seat-{phase}")
        folder.mkdir()
        with (folder / "native.log").open("wb") as log:
            subprocess.run([str(exe), str(data), str(folder), str(map_path), phase],
                           cwd=folder, stdout=log, stderr=subprocess.STDOUT, timeout=120, check=True)
        if phase == "write":
            map_hash = digest(map_path)
        elif digest(map_path) != map_hash:
            raise ValueError("The two seats must load byte-identical maps.")
        outputs[str((folder / "native.log").relative_to(output))] = digest(folder / "native.log")
        if phase != "write":
            report = folder / f"seat-{phase}.json"
            outputs[str(report.relative_to(output))] = digest(report)
    if any(digest(path) != sha for path, sha in inputs.items()):
        raise ValueError("The fixture inputs changed during the run.")
    build = json.loads((output / "build.json").read_text(encoding="utf-8"))
    if digest(exe) != build["executable"]:
        raise ValueError("The fixture executable changed during the run.")
    summary = {"map": map_hash, "outputs": outputs, "seats": read_results(output)}
    save_json(output / "result.json", summary)
    print(json.dumps(summary["seats"], indent=2))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="new private build or experiment directory")
    parser.add_argument("--run", action="store_true", help="launch native phases serially (native runner only)")
    args = parser.parse_args()
    game = find_game().resolve()
    output = args.output.resolve()
    if output.is_relative_to(game) or output.is_relative_to(default_profile().resolve()):
        parser.error("use a disposable directory outside the game and its profile")
    output.mkdir(parents=True)
    data = game / (GAME_NAME + "_Data")
    exe, inputs = compile_fixture(output, data)
    if args.run:
        run_fixture(exe, output, data, inputs)
    else:
        print(f"Compiled without launching the simulation. Artifacts under {output}")


if __name__ == "__main__":
    main()
