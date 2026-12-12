"""Build the forward-pad fixture or execute it in the project's native runner."""

import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import time

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, NATIVE_SHA256, api_sources, default_profile, find_game, framework_dir

BASELINE_MAP_SHA256 = "f9245bf11325c7faafae1d5a2d5f429713f897765c2584d909bc70e5bd01ab49"
PLACEMENT_TYPES = ("hovel", "tower")
STOCKPILE_EXTRA_KEYS = ("WoodLogs", "Hops", "Iron", "PitchRaw", "PitchRefined", "Wheat", "Ale", "Flour")
TOWER_STRUCTURE_TYPE = 74
HOVEL_STRUCTURE_TYPE = 1
NATIVE_TIMEOUT = 180


def fixture_sources():
    here = Path(__file__).resolve().parent
    return [
        here / "ForwardPadProbe.cs",
        here / "ForwardPadSession.cs",
        here / "ForwardPadControl.cs",
        ROOT / "Mods/LargeMaps/NativeMapSession.cs",
        *api_sources(online=True),
    ]


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def save_json(path, data):
    path.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")


def compile_fixture(output, data):
    inputs = fixture_sources()
    framework = framework_dir()
    references = [framework / "System.Web.Extensions.dll",
                  *(data / "Managed" / (name + ".dll") for name in MANAGED)]
    engine = data / "Plugins/x86_64/CrusaderDE.dll"
    exe = output / "ForwardPadProbe.exe"
    if digest(engine) != NATIVE_SHA256:
        raise ValueError("The fixture uses the supported DE 2.8.2 native build.")
    tracked = inputs + [Path(__file__).resolve(), ROOT / "Shared/game.py", engine, *references]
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


def copy_frozen_fixture(source, output):
    manifest = read_json(source / "build.json")
    inputs = {Path(path): sha for path, sha in manifest["inputs"].items()}
    if inputs.get(Path(__file__).resolve()) != digest(Path(__file__).resolve()):
        raise ValueError("The frozen build uses a different fixture launcher.")
    exe = source / "ForwardPadProbe.exe"
    if digest(exe) != manifest["executable"] or any(digest(path) != sha for path, sha in inputs.items()):
        raise ValueError("A frozen executable or its input has changed.")
    target = output / exe.name
    shutil.copyfile(exe, target)
    save_json(output / "build.json", manifest)
    if digest(target) != manifest["executable"]:
        raise ValueError("The staged executable differs from the frozen build.")
    return target, inputs


def debit(placement, start="Before", end="After"):
    keys = ("Gold", "Wood", "Stone")
    return tuple(placement[start][key] - placement[end][key] for key in keys)


def stockpile_unchanged(start_stock, end_stock):
    return all(start_stock.get(key, 0) == end_stock.get(key, 0) for key in STOCKPILE_EXTRA_KEYS)


def valid_footprint(footprint):
    if not isinstance(footprint, list) or not footprint:
        return False
    seen = set()
    for cell in footprint:
        if not (isinstance(cell, list) and len(cell) == 2 and all(isinstance(v, int) for v in cell)):
            return False
        seen.add((cell[0], cell[1]))
    return len(seen) == len(footprint)


def required_resource_index(placement):
    expected = placement.get("ExpectedType")
    role = placement.get("Role", "")
    name = placement.get("Name", "")
    if expected == TOWER_STRUCTURE_TYPE or name == "tower" or role.endswith("-tower"):
        return 2
    if expected == HOVEL_STRUCTURE_TYPE or name == "hovel" or role.endswith("-hovel"):
        return 1
    return None


def paid(placement):
    if not placement or not placement.get("Submitted"):
        return False
    idle = placement.get("IdleBefore")
    before = placement.get("Before")
    after = placement.get("After")
    building = placement.get("Building")
    if not (idle and before and after and building is not None):
        return False
    cost = debit(placement)
    required_index = required_resource_index(placement)
    resource_paid = cost[required_index] > 0 if required_index is not None else any(cost)
    return (
        building["Owner"] == placement["Seat"]
        and building["Type"] == placement["ExpectedType"]
        and valid_footprint(placement.get("Footprint"))
        and before["Clock"] > idle["Clock"]
        and after["Clock"] >= before["Clock"] + 6
        and debit(placement, "IdleBefore", "Before") == (0, 0, 0)
        and stockpile_unchanged(idle, before)
        and stockpile_unchanged(before, after)
        and all(amount >= 0 for amount in cost)
        and resource_paid
    )


def assess(control, forward):
    if not control or not paid(control):
        return "inconclusive: matched near-home placement or debit failed"
    cost = debit(control)
    if not forward:
        return "inconclusive: forward placement was not attempted"
    if not forward.get("Submitted"):
        gate_reason = (forward.get("GateReason") or "").lower()
        if "insufficient" in gate_reason or "fewer resources" in gate_reason:
            return "inconclusive: fewer resources than the matched near-home cost"
        return "inconclusive: pad was blocked or resource reading was unstable"
    if forward["Pad"]["Elevation"] != control["Pad"]["Elevation"]:
        return "inconclusive: pad elevation differs from control"
    if forward["TroopsWithin12"]:
        return "inconclusive: troops present at the forward pad"
    if forward["After"]["Clock"] < forward["Before"]["Clock"] + 6:
        return "inconclusive: native clock did not advance through the placement window"
    if any(forward["Before"][key] < amount for key, amount in zip(("Gold", "Wood", "Stone"), cost)):
        return "inconclusive: fewer resources than the matched near-home cost"
    if paid(forward) and debit(forward) == cost:
        return "accepted at matched debit"
    if (not forward["Observed"] and debit(forward) == (0, 0, 0)
            and debit(forward, "IdleBefore", "Before") == (0, 0, 0)
            and stockpile_unchanged(forward["IdleBefore"], forward["Before"])
            and stockpile_unchanged(forward["Before"], forward["After"])):
        return "rejected on this pad without debit"
    return "inconclusive: readback or debit differs from control"


def summarize_supply(supply):
    if not supply:
        return None
    before = supply.get("Before") or {}
    after = supply.get("After") or {}
    return {
        "targetStone": supply.get("TargetStone"),
        "minWood": supply.get("MinWood"),
        "marketRequired": supply.get("MarketRequired"),
        "marketPlaced": supply.get("MarketPlaced"),
        "fundedStone": bool(supply.get("FundedStone")),
        "fundedWood": bool(supply.get("FundedWood")),
        "funded": bool(supply.get("Funded")),
        "quietAfterSupply": bool(supply.get("QuietAfterSupply")),
        "usedFullWoodClearFallback": bool(supply.get("UsedFullWoodClearFallback")),
        "usedAdjacentStockpileFallback": bool(supply.get("UsedAdjacentStockpileFallback")),
        "adjacentStockpilePlaced": bool(supply.get("AdjacentStockpilePlaced")),
        "unusedSellOrders": supply.get("UnusedSellOrders", 0),
        "woodSellOrders": supply.get("WoodSellOrders", 0),
        "stoneBuyOrders": supply.get("StoneBuyOrders", 0),
        "woodBuyOrders": supply.get("WoodBuyOrders", 0),
        "clearedGoods": supply.get("ClearedGoods") or {},
        "stalledGoods": supply.get("StalledGoods") or [],
        "stoneBefore": before.get("Stone"),
        "stoneAfter": after.get("Stone"),
        "woodBefore": before.get("Wood"),
        "woodAfter": after.get("Wood"),
        "goldBefore": before.get("Gold"),
        "goldAfter": after.get("Gold"),
        "gotMarket": after.get("GotMarket"),
        "stoneBuyCost": after.get("StoneBuyCost"),
        "stoneBuyAmount": after.get("StoneBuyAmount"),
        "stockpileCount": after.get("StockpileCount"),
        "failureReason": supply.get("FailureReason"),
    }


def summarize_placement(placement, twin_buildings):
    if not placement:
        return None
    building = placement.get("Building")
    footprint = placement.get("Footprint") or []
    before = placement.get("Before")
    after = placement.get("After")
    return {
        "role": placement["Role"],
        "passed": paid(placement),
        "submitted": bool(placement.get("Submitted")),
        "gateReason": placement.get("GateReason"),
        "building": building,
        "ownerMatchesSeat": bool(building and building["Owner"] == placement["Seat"]),
        "footprint": footprint,
        "footprintTiles": len(footprint),
        "stoneBefore": before["Stone"] if before else None,
        "stoneAfter": after["Stone"] if after else None,
        "stoneDebit": (before["Stone"] - after["Stone"]) if (before and after) else None,
        "woodBefore": before["Wood"] if before else None,
        "woodAfter": after["Wood"] if after else None,
        "woodDebit": (before["Wood"] - after["Wood"]) if (before and after) else None,
        "goldBefore": before["Gold"] if before else None,
        "goldAfter": after["Gold"] if after else None,
        "goldDebit": (before["Gold"] - after["Gold"]) if (before and after) else None,
        "replicaMatched": bool(
            building and any(building_identity(b) == building_identity(building) for b in twin_buildings)
        ),
    }


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8"))


def building_identity(building):
    return tuple(building[key] for key in ("Id", "Owner", "Type", "X", "Y"))


def observed_route(route, orchard, granary):
    if not (route and route["Completed"] and route["Serial"] > 0 and orchard and granary):
        return False
    samples = route["Samples"]
    if len(samples) < 3 or any(a[0] >= b[0] for a, b in zip(samples, samples[1:])):
        return False

    def near(sample, building):
        _, x, y = sample
        return max(abs(x - building["X"]), abs(y - building["Y"])) <= 5

    return (near(samples[0], orchard) and near(samples[-1], granary)
            and any(not near(sample, orchard) and not near(sample, granary) for sample in samples[1:-1]))


def read_results(output):
    summaries, scenarios = [], []
    for seat in (1, 2):
        active = output / f"acting-{seat}/local-{seat}"
        passive = output / f"acting-{seat}/local-{3 - seat}"
        row = read_json(active / f"seat-{seat}.json")
        twin = read_json(passive / "replica.json")
        reports = (row, twin)
        if (row["seed"] != 615 or row["width"] != 800 or row["seat"] != seat
                or twin["seat"] != 3 - seat
                or any(report["playerID"] != report["seat"] or report["actingSeat"] != seat for report in reports)):
            raise ValueError(f"Incorrect native seat binding in pair {seat}.")
        if row["finalTick"] != twin["finalTick"] or abs(row["clock"] - twin["clock"]) > 1:
            raise ValueError(f"The two replicas finished on different clocks in pair {seat}.")
        terrain = read_json(active / "game-terrain.json")
        if terrain != read_json(passive / "game-terrain.json"):
            raise ValueError(f"Independent native terrain surveys disagree in pair {seat}.")
        for p in row["placements"]:
            building = p.get("Building")
            if building and not any(building_identity(b) == building_identity(building) for b in twin["buildings"]):
                raise ValueError(f"Seat {seat} placement {p['Role']} missing on the other replica.")
        orders = {p["Role"]: p for p in row["placements"]}
        supply = summarize_supply(row.get("supply"))
        controls = {name: summarize_placement(orders.get(f"near-{name}"), twin["buildings"])
                    for name in PLACEMENT_TYPES}
        forward_details = {name: summarize_placement(orders.get(f"forward-{name}"), twin["buildings"])
                           for name in PLACEMENT_TYPES}
        if not row["quietStock"]:
            summaries.append({
                "seat": seat,
                "supply": supply,
                "controls": controls,
                "forward": {name: "inconclusive: stocks did not stabilize" for name in PLACEMENT_TYPES},
                "forwardDetails": forward_details,
                "workerRoute": False,
            })
            scenarios.append(terrain)
            continue
        for name in PLACEMENT_TYPES:
            control = orders.get(f"near-{name}")
            forward = orders.get(f"forward-{name}")
            if forward and forward.get("Submitted") and not (control and paid(control)):
                raise ValueError(f"Forward {name} was submitted without a passing near-home {name} control.")
        fwd_hovel = orders.get("forward-hovel")
        fwd_tower = orders.get("forward-tower")
        if (fwd_hovel and fwd_tower and fwd_hovel.get("Submitted") and fwd_tower.get("Submitted")
                and fwd_hovel.get("RequestTick") is not None and fwd_tower.get("RequestTick") is not None
                and fwd_hovel["RequestTick"] >= fwd_tower["RequestTick"]):
            raise ValueError(f"Forward hovel must precede forward tower in pair {seat}.")
        findings = {name: assess(orders.get(f"near-{name}"), orders.get(f"forward-{name}"))
                    for name in PLACEMENT_TYPES}
        route = row["route"]
        orchard = (orders.get("route-orchard") or {}).get("Building")
        granary = (orders.get("route-granary") or {}).get("Building")
        summary = {
            "seat": seat,
            "supply": supply,
            "controls": controls,
            "forward": findings,
            "forwardDetails": forward_details,
            "workerRoute": observed_route(route, orchard, granary),
            "workerSerial": route["Serial"] if route else None,
            "routeSamples": len(route["Samples"]) if route else 0,
        }
        if row.get("towerTopUp"):
            summary["towerTopUp"] = summarize_supply(row["towerTopUp"])
        summaries.append(summary)
        scenarios.append(terrain)
    if scenarios[0] != scenarios[1]:
        raise ValueError("Matched starts or pads differ between the two fresh pairs.")
    return summaries


def await_port(proc, file, deadline):
    while time.monotonic() < deadline:
        if proc.poll() is not None:
            raise RuntimeError(f"Native host exited {proc.returncode}; see {file.parent / 'native.log'}.")
        if file.is_file():
            try:
                port = int(file.read_text(encoding="ascii"))
            except ValueError:
                port = 0
            if 1 <= port <= 65535:
                return port
        time.sleep(0.05)
    raise TimeoutError(f"Native host did not publish a loopback port: {file}")


def run_pair(exe, output, data, map_path, acting_seat):
    deadline = time.monotonic() + NATIVE_TIMEOUT
    host_dir = output / f"acting-{acting_seat}/local-1"
    guest_dir = output / f"acting-{acting_seat}/local-2"
    host_dir.mkdir(parents=True)
    guest_dir.mkdir()
    children = []
    with (host_dir / "native.log").open("wb") as host_log, (guest_dir / "native.log").open("wb") as guest_log:
        try:
            args = [str(exe), str(data)]
            host = subprocess.Popen([*args, str(host_dir), str(map_path), "seat", "1", str(acting_seat), "0"],
                                    cwd=host_dir, stdout=host_log, stderr=subprocess.STDOUT)
            children.append(host)
            port = await_port(host, host_dir / "loopback-port.txt", min(deadline, time.monotonic() + 20))
            guest = subprocess.Popen([*args, str(guest_dir), str(map_path), "seat", "2", str(acting_seat), str(port)],
                                     cwd=guest_dir, stdout=guest_log, stderr=subprocess.STDOUT)
            children.append(guest)
            while time.monotonic() < deadline:
                codes = [child.poll() for child in children]
                for folder, code in zip((host_dir, guest_dir), codes):
                    if code not in (0, None):
                        raise RuntimeError(f"Native replica exited {code}; see {folder / 'native.log'}.")
                if codes == [0, 0]:
                    return
                time.sleep(0.05)
            raise TimeoutError(f"Forward-pad pair exceeded {NATIVE_TIMEOUT} seconds: {host_dir.parent}")
        finally:
            for child in children:
                if child.poll() is None:
                    child.kill()
            for child in children:
                child.wait()


def run_fixture(exe, output, data, inputs, baseline, preflight_only):
    source = output / "baseline-4922814.map"
    shutil.copyfile(baseline, source)
    if digest(source) != BASELINE_MAP_SHA256:
        raise ValueError("Expected the archived map from native experiment 4922814.")
    map_path = output / "forward-pad.map"
    for phase in ("write", "verify"):
        folder = output / f"editor-{phase}"
        folder.mkdir()
        with (folder / "native.log").open("wb") as log:
            args = [str(exe), str(data), str(folder), str(map_path), phase]
            if phase == "write":
                args.append(str(source))
            subprocess.run(args, cwd=folder, stdout=log, stderr=subprocess.STDOUT,
                           timeout=60, check=True)
        if phase == "write":
            map_hash = digest(map_path)
    if not preflight_only:
        for seat in (1, 2):
            run_pair(exe, output, data, map_path, seat)
            if digest(map_path) != map_hash:
                raise ValueError("The match seat must read the frozen fixture map.")
    if digest(map_path) != map_hash or digest(baseline) != BASELINE_MAP_SHA256:
        raise ValueError("An input map changed during the fixture.")
    if any(digest(path) != sha for path, sha in inputs.items()):
        raise ValueError("The fixture inputs changed during the run.")
    build = read_json(output / "build.json")
    if digest(exe) != build["executable"]:
        raise ValueError("The fixture executable changed during the run.")
    outputs = {path.relative_to(output).as_posix(): digest(path) for path in sorted(output.rglob("*"))
               if path.is_file() and path.suffix in (".json", ".log")}
    summary = {"baselineMap": BASELINE_MAP_SHA256, "map": map_hash, "outputs": outputs,
               "seats": [] if preflight_only else read_results(output)}
    save_json(output / "result.json", summary)
    print(json.dumps(summary["seats"], indent=2))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="new private build or experiment directory")
    launch = parser.add_mutually_exclusive_group()
    launch.add_argument("--run", action="store_true", help="run two sequential pairs (native runner only)")
    launch.add_argument("--preflight-only", action="store_true", help="editor write/reopen only (native runner only)")
    parser.add_argument("--baseline", type=Path, help="archived 4922814 map, read-only source")
    parser.add_argument("--frozen-build", type=Path, help="use a verified build manifest and executable")
    args = parser.parse_args()
    game = find_game().resolve()
    output = args.output.resolve()
    if output.is_relative_to(game) or output.is_relative_to(default_profile().resolve()):
        parser.error("use a disposable directory outside the game and its profile")
    if (args.run or args.preflight_only) and (not args.baseline or digest(args.baseline) != BASELINE_MAP_SHA256):
        parser.error("pass the verified archived 4922814 forward-pad.map as --baseline")
    output.mkdir(parents=True)
    data = game / (GAME_NAME + "_Data")
    if args.frozen_build:
        exe, inputs = copy_frozen_fixture(args.frozen_build, output)
    else:
        exe, inputs = compile_fixture(output, data)
    if args.run or args.preflight_only:
        run_fixture(exe, output, data, inputs, args.baseline.resolve(), args.preflight_only)
    else:
        print(f"Compiled without launching the simulation. Artifacts under {output}")


if __name__ == "__main__":
    main()
