"""Build the forward-pad fixture or execute it in the project's native runner."""

import argparse
from collections import Counter
from dataclasses import dataclass
import hashlib
import json
from pathlib import Path, PurePosixPath
import shutil
import subprocess
import sys
import time

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, NATIVE_SHA256, api_sources, default_profile, find_game, framework_dir

BASELINE_MAP_SHA256 = "f9245bf11325c7faafae1d5a2d5f429713f897765c2584d909bc70e5bd01ab49"
PLACEMENT_TYPES = ("hovel", "tower")
MEASURED_ROLES = ("near-hovel", "near-tower", "forward-hovel", "forward-tower")
STOCK_CORE_KEYS = ("Gold", "Wood", "Stone", "Clock")
STOCKPILE_EXTRA_KEYS = ("WoodLogs", "Hops", "Iron", "PitchRaw", "PitchRefined", "Wheat", "Ale", "Flour")
STOCK_ALL_KEYS = (*STOCK_CORE_KEYS, *STOCKPILE_EXTRA_KEYS)
HOVEL_STRUCTURE_TYPE = 1
STOCKPILE_STRUCTURE_TYPE = 10
GRANARY_STRUCTURE_TYPE = 19
MARKET_STRUCTURE_TYPE = 26
ORCHARD_STRUCTURE_TYPE = 32
TOWER_STRUCTURE_TYPE = 74
TARGET_STONE = 30
MIN_WOOD = 30
FORWARD_HOVEL_POINT = [400, 409]
FORWARD_TOWER_POINT = [400, 389]
ORCHARD_PAD_POINT = [400, 432]
PLACEMENT_ORIGIN_TOLERANCE = 5
MIN_PLACEMENT_CLOCK_ADVANCE = 6
MAX_FINAL_CLOCK_DELTA = 1
NATIVE_TIMEOUT = 180

KIND_STRUCTURE_TYPES = {
    "hovel": HOVEL_STRUCTURE_TYPE,
    "tower": TOWER_STRUCTURE_TYPE,
}
ROLE_STRUCTURE_TYPES = {
    "near-hovel": HOVEL_STRUCTURE_TYPE,
    "forward-hovel": HOVEL_STRUCTURE_TYPE,
    "near-tower": TOWER_STRUCTURE_TYPE,
    "forward-tower": TOWER_STRUCTURE_TYPE,
    "supply": MARKET_STRUCTURE_TYPE,
    "supply-stockpile": STOCKPILE_STRUCTURE_TYPE,
    "route-granary": GRANARY_STRUCTURE_TYPE,
    "route-orchard": ORCHARD_STRUCTURE_TYPE,
}


@dataclass(frozen=True)
class BuildPlan:
    data: Path
    framework: Path
    sources: tuple
    references: tuple
    engine: Path
    engine_key: str
    repo_entries: dict
    entries: dict


def fixture_sources(root=ROOT):
    root = Path(root).resolve()
    shared_rel = [path.resolve().relative_to(ROOT.resolve()) for path in api_sources(online=True)]
    return [
        root / "Mods/OutpostsRoads/ForwardPadProbe.cs",
        root / "Mods/OutpostsRoads/ForwardPadSession.cs",
        root / "Mods/OutpostsRoads/ForwardPadControl.cs",
        root / "Mods/LargeMaps/NativeMapSession.cs",
        *(root / rel for rel in shared_rel),
    ]


def build_plan(data, root=ROOT):
    root = Path(root).resolve()
    data = Path(data).resolve()
    framework = framework_dir().resolve()
    sources = tuple(path.resolve() for path in fixture_sources(root=root))
    references = tuple([
        framework / "System.Web.Extensions.dll",
        *(data / "Managed" / (name + ".dll") for name in MANAGED),
    ])
    engine = (data / "Plugins/x86_64/CrusaderDE.dll").resolve()
    repo_files = [
        *sources,
        (root / "Mods/OutpostsRoads/native_fixture.py").resolve(),
        (root / "Shared/game.py").resolve(),
    ]
    repo_entries = {path.relative_to(root).as_posix(): path for path in repo_files}
    runtime_entries = {str(path): path for path in (engine, *references)}
    entries = {**repo_entries, **runtime_entries}
    return BuildPlan(
        data=data,
        framework=framework,
        sources=sources,
        references=references,
        engine=engine,
        engine_key=str(engine),
        repo_entries=repo_entries,
        entries=entries,
    )


def expected_inputs(data, root=ROOT):
    return list(build_plan(data, root=root).entries.values())


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def save_json(path, data):
    path.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")


def normalize_manifest_key(key):
    if not isinstance(key, str) or not key:
        raise ValueError("Invalid input key in frozen build manifest.")
    candidate = Path(key)
    if candidate.is_absolute():
        return str(candidate.resolve())
    posix = PurePosixPath(key.replace("\\", "/"))
    if posix.is_absolute() or ".." in posix.parts:
        raise ValueError(f"Unsafe relative input key in frozen build manifest: {key!r}")
    return posix.as_posix()


def compile_fixture(output, data, root=ROOT):
    plan = build_plan(data, root=root)
    exe = output / "ForwardPadProbe.exe"
    if digest(plan.engine) != NATIVE_SHA256:
        raise ValueError("The fixture uses the supported DE 2.8.2 native build.")
    before = {key: digest(path) for key, path in plan.entries.items()}
    cmd = [str(plan.framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe)]
    cmd += ["/r:" + str(p) for p in plan.references]
    cmd += [str(p) for p in plan.sources]
    subprocess.run(cmd, cwd=output, check=True)
    manifest = {
        "inputs": before,
        "executable": digest(exe),
    }
    save_json(output / "build.json", manifest)
    tracked_paths = {path: before[key] for key, path in plan.entries.items()}
    return exe, tracked_paths, plan.data


def copy_frozen_fixture(source, output, data, *, expected_engine_sha=NATIVE_SHA256, root=ROOT):
    plan = build_plan(data, root=root)
    manifest = read_json(source / "build.json")
    raw_inputs = manifest.get("inputs")
    if not isinstance(raw_inputs, dict):
        raise ValueError("Frozen build manifest is missing its inputs table.")
    inputs = {}
    for key, sha in raw_inputs.items():
        normalized = normalize_manifest_key(key)
        if normalized in inputs and inputs[normalized] != sha:
            raise ValueError("Conflicting duplicate input keys in frozen build manifest.")
        inputs[normalized] = sha
    required_keys = set(plan.entries.keys())
    missing = sorted(required_keys - set(inputs.keys()))
    if missing:
        raise ValueError("Frozen build manifest is missing required inputs: " + ", ".join(missing))
    extra = sorted(set(inputs.keys()) - required_keys)
    if extra:
        raise ValueError("Frozen build manifest does not match the active runtime paths: " + ", ".join(extra))
    if inputs[plan.engine_key] != expected_engine_sha or not plan.engine.is_file() or digest(plan.engine) != expected_engine_sha:
        raise ValueError("The fixture uses the supported DE 2.8.2 native build.")
    exe = source / "ForwardPadProbe.exe"
    if not exe.is_file() or any(not path.is_file() for path in plan.entries.values()):
        raise ValueError("A frozen executable or its input is missing.")
    if digest(exe) != manifest["executable"] or any(
        digest(path) != inputs[key] for key, path in plan.entries.items()
    ):
        raise ValueError("A frozen executable or its input has changed.")
    target = output / exe.name
    shutil.copyfile(exe, target)
    normalized_manifest = {"inputs": inputs, "executable": manifest["executable"]}
    save_json(output / "build.json", normalized_manifest)
    if digest(target) != manifest["executable"]:
        raise ValueError("The staged executable differs from the frozen build.")
    tracked_paths = {path: inputs[key] for key, path in plan.entries.items()}
    return target, tracked_paths, plan.data


def debit(placement, start="Before", end="After"):
    keys = ("Gold", "Wood", "Stone")
    return tuple(placement[start][key] - placement[end][key] for key in keys)


def stockpile_unchanged(start_stock, end_stock):
    return (
        valid_stock(start_stock)
        and valid_stock(end_stock)
        and all(start_stock[key] == end_stock[key] for key in STOCKPILE_EXTRA_KEYS)
    )


def valid_footprint(footprint):
    if not isinstance(footprint, list) or not footprint:
        return False
    seen = set()
    for cell in footprint:
        if not valid_point(cell):
            return False
        seen.add((cell[0], cell[1]))
    return len(seen) == len(footprint)


def is_int(value):
    return isinstance(value, int) and not isinstance(value, bool)


def valid_stock(snapshot):
    return (
        isinstance(snapshot, dict)
        and all(key in snapshot and is_int(snapshot[key]) for key in STOCK_ALL_KEYS)
        and snapshot["Clock"] >= 0
    )


def valid_troops(troops):
    return isinstance(troops, list) and all(is_int(owner) for owner in troops)


def valid_point(point):
    return isinstance(point, list) and len(point) == 2 and all(is_int(v) for v in point)


def chebyshev(a, b):
    return max(abs(a[0] - b[0]), abs(a[1] - b[1]))


def footprint_matches_pad(footprint, requested, building):
    if not (valid_footprint(footprint) and valid_point(requested) and isinstance(building, dict)):
        return False
    bx, by = building.get("X"), building.get("Y")
    if not (is_int(bx) and is_int(by)):
        return False
    origin = [bx, by]
    if chebyshev(origin, requested) > PLACEMENT_ORIGIN_TOLERANCE:
        return False
    if any(
        chebyshev(cell, requested) > PLACEMENT_ORIGIN_TOLERANCE
        or chebyshev(cell, origin) > PLACEMENT_ORIGIN_TOLERANCE
        for cell in footprint
    ):
        return False
    return any(chebyshev(cell, origin) <= 1 for cell in footprint)


def surveyed_pads(terrain, seat):
    if not isinstance(terrain, dict):
        raise ValueError(f"Invalid game-terrain.json in pair {seat}.")
    index = seat - 1
    pads = {}
    for role, key in (
        ("near-hovel", "hovels"),
        ("near-tower", "towers"),
        ("route-granary", "granaries"),
        ("supply", "markets"),
    ):
        entries = terrain.get(key)
        if isinstance(entries, list) and len(entries) == 2 and isinstance(entries[index], dict):
            pt = entries[index].get("Point")
            pad = entries[index].get("Pad")
            if valid_point(pt):
                if not isinstance(pad, dict) or pad.get("Blocked") != 0 or not is_int(pad.get("Elevation")):
                    raise ValueError(f"Surveyed pad for {role} is blocked or missing Pad telemetry in pair {seat}.")
                pads[role] = {"point": pt, "elevation": pad["Elevation"]}
    for role, key, fixed in (
        ("forward-hovel", "forwardHovel", FORWARD_HOVEL_POINT),
        ("forward-tower", "forwardTower", FORWARD_TOWER_POINT),
        ("route-orchard", "orchardSite", ORCHARD_PAD_POINT),
    ):
        site = terrain.get(key)
        if isinstance(site, dict) and valid_point(site.get("Point")):
            if site["Point"] != fixed:
                raise ValueError(f"Surveyed {role} point {site['Point']} differs from pinned pad {fixed}.")
            pad = site.get("Pad")
            if not isinstance(pad, dict) or pad.get("Blocked") != 0 or not is_int(pad.get("Elevation")):
                raise ValueError(f"Surveyed pad for {role} is blocked or missing Pad telemetry in pair {seat}.")
            pads[role] = {"point": site["Point"], "elevation": pad["Elevation"]}
    for required_role in (
        "near-hovel", "near-tower", "forward-hovel", "forward-tower",
        "route-granary", "route-orchard", "supply",
    ):
        if required_role not in pads:
            raise ValueError(f"Missing surveyed pad point for {required_role} in pair {seat}.")
    for name in PLACEMENT_TYPES:
        if chebyshev(pads[f"near-{name}"]["point"], pads[f"forward-{name}"]["point"]) <= PLACEMENT_ORIGIN_TOLERANCE:
            raise ValueError(f"Surveyed near-{name} and forward-{name} pads overlap in pair {seat}.")
    return pads


def require_precedes(earlier_label, earlier_clock, later_label, later_clock, seat,
                     earlier_tick=None, later_tick=None, require_ticks=False):
    if not (is_int(earlier_clock) and is_int(later_clock)):
        raise ValueError(
            f"Missing clock to verify {earlier_label} precedes {later_label} in pair {seat}."
        )
    if earlier_clock > later_clock:
        raise ValueError(f"{earlier_label} must precede {later_label} in pair {seat}.")
    if require_ticks or earlier_tick is not None or later_tick is not None:
        if not (is_int(earlier_tick) and is_int(later_tick) and earlier_tick > 0 and later_tick > 0):
            raise ValueError(
                f"Missing RequestTick to verify {earlier_label} precedes {later_label} in pair {seat}."
            )
        if earlier_tick >= later_tick:
            raise ValueError(f"{earlier_label} must precede {later_label} in pair {seat}.")


def role_structure_type(role):
    if isinstance(role, str) and role.startswith("supply-stockpile"):
        return STOCKPILE_STRUCTURE_TYPE
    return ROLE_STRUCTURE_TYPES.get(role)


def expected_structure_type(placement, kind=None):
    if kind in KIND_STRUCTURE_TYPES:
        return KIND_STRUCTURE_TYPES[kind]
    role = placement.get("Role", "") if placement else ""
    by_role = role_structure_type(role)
    if by_role is not None:
        return by_role
    name = placement.get("Name", "") if placement else ""
    return KIND_STRUCTURE_TYPES.get(name)


def required_resource_index(placement, kind=None):
    fixed_type = expected_structure_type(placement, kind)
    if fixed_type == TOWER_STRUCTURE_TYPE:
        return 2
    if fixed_type == HOVEL_STRUCTURE_TYPE:
        return 1
    return None


def supply_funded_for(supply, kind, end_clock=None):
    if not isinstance(supply, dict) or not supply.get("QuietAfterSupply"):
        return False
    before = supply.get("Before")
    after = supply.get("After")
    if not (valid_stock(before) and valid_stock(after) and before["Clock"] <= after["Clock"]):
        return False
    if end_clock is not None and after["Clock"] > end_clock:
        return False
    if kind == "tower":
        target_stone = supply.get("TargetStone")
        min_wood = supply.get("MinWood")
        return (
            bool(supply.get("Funded"))
            and bool(supply.get("FundedStone"))
            and is_int(target_stone) and target_stone >= TARGET_STONE
            and after["Stone"] >= target_stone
            and is_int(min_wood) and min_wood >= MIN_WOOD
            and after["Wood"] >= min_wood
        )
    if kind == "hovel":
        min_wood = supply.get("MinWood")
        return (
            bool(supply.get("FundedWood"))
            and is_int(min_wood) and min_wood >= MIN_WOOD
            and after["Wood"] >= min_wood
        )
    return False


def is_submitted(placement):
    return isinstance(placement, dict) and placement.get("Submitted") is True


def completed_placement_window(placement, end_tick=None, end_clock=None):
    if not is_submitted(placement):
        return False
    request_tick = placement.get("RequestTick")
    if not (is_int(request_tick) and request_tick > 0):
        return False
    if end_tick is not None and request_tick > end_tick:
        return False
    idle = placement.get("IdleBefore")
    before = placement.get("Before")
    after = placement.get("After")
    if not (valid_stock(idle) and valid_stock(before) and valid_stock(after)):
        return False
    if end_clock is not None and after["Clock"] > end_clock:
        return False
    return (
        before["Clock"] > idle["Clock"]
        and after["Clock"] >= before["Clock"] + MIN_PLACEMENT_CLOCK_ADVANCE
    )


def validate_top_up(raw_top_up, near_tower, forward_hovel, forward_tower, control_cost, end_clock, seat):
    fwd_hovel_submitted = is_submitted(forward_hovel)
    fwd_tower_submitted = is_submitted(forward_tower)
    if raw_top_up is None:
        if fwd_tower_submitted and control_cost is not None:
            after_stone = (near_tower.get("After") or {}).get("Stone") if isinstance(near_tower, dict) else None
            if not is_int(after_stone) or after_stone < control_cost[2]:
                raise ValueError(
                    f"Forward tower requires a recorded stone top-up after near-home tower left "
                    f"{after_stone} < {control_cost[2]} stone in pair {seat}."
                )
        return
    if not isinstance(raw_top_up, dict):
        raise ValueError(f"Invalid stone top-up record in pair {seat}.")
    top_before = raw_top_up.get("Before")
    top_after = raw_top_up.get("After")
    near_after = near_tower.get("After") if isinstance(near_tower, dict) else None
    if not (valid_stock(top_before) and valid_stock(top_after) and valid_stock(near_after)):
        raise ValueError(f"Recorded stone top-up is missing valid prerequisite snapshots in pair {seat}.")
    if top_before["Stone"] != near_after["Stone"]:
        raise ValueError(
            f"Stone top-up starting stone {top_before['Stone']} disagrees with post-control stone {near_after['Stone']} in pair {seat}."
        )
    require_precedes("Near-home tower control", near_after["Clock"], "stone top-up", top_before["Clock"], seat)
    require_precedes("Stone top-up start", top_before["Clock"], "stone top-up completion", top_after["Clock"], seat)
    require_precedes("Stone top-up completion", top_after["Clock"], "pair end", end_clock, seat)
    if fwd_hovel_submitted:
        require_precedes("Stone top-up", top_after["Clock"], "forward hovel",
                         (forward_hovel.get("IdleBefore") or {}).get("Clock"), seat)
    if fwd_tower_submitted:
        if not (raw_top_up.get("Funded") is True
                and raw_top_up.get("FundedStone") is True
                and raw_top_up.get("QuietAfterSupply") is True
                and is_int(raw_top_up.get("TargetStone")) and raw_top_up["TargetStone"] >= control_cost[2]
                and top_before["Stone"] < control_cost[2]
                and top_after["Stone"] > top_before["Stone"]
                and top_after["Clock"] > top_before["Clock"]
                and top_after["Stone"] >= raw_top_up["TargetStone"]
                and top_after["Stone"] >= control_cost[2]):
            raise ValueError(f"Forward tower was submitted without a valid funded stone top-up transition in pair {seat}.")
        require_precedes("Stone top-up", top_after["Clock"], "forward tower",
                         (forward_tower.get("IdleBefore") or {}).get("Clock"), seat)


def paid(placement, seat=None, kind=None, expected_point=None, expected_elevation=None,
         end_tick=None, end_clock=None):
    if not completed_placement_window(placement, end_tick=end_tick, end_clock=end_clock):
        return False
    pad = placement.get("Pad")
    idle = placement["IdleBefore"]
    before = placement["Before"]
    after = placement["After"]
    building = placement.get("Building")
    requested = placement.get("Requested")
    if not (isinstance(pad, dict) and pad.get("Blocked") == 0 and is_int(pad.get("Elevation"))
            and valid_point(requested) and valid_troops(placement.get("TroopsWithin12"))
            and building is not None):
        return False
    if expected_point is not None and requested != expected_point:
        return False
    if expected_elevation is not None and pad["Elevation"] != expected_elevation:
        return False
    expected_seat = seat if seat is not None else placement.get("Seat")
    if expected_seat not in (1, 2) or placement.get("Seat") != expected_seat or building.get("Owner") != expected_seat:
        return False
    fixed_type = expected_structure_type(placement, kind)
    if fixed_type is not None:
        if placement.get("ExpectedType") != fixed_type or building.get("Type") != fixed_type:
            return False
    elif building.get("Type") != placement.get("ExpectedType"):
        return False
    observed = placement.get("Observed")
    if not (isinstance(observed, list) and len(observed) == 1
            and building_identity(observed[0]) == building_identity(building)):
        return False
    cost = debit(placement)
    required_index = required_resource_index(placement, kind)
    resource_paid = cost[required_index] > 0 if required_index is not None else any(cost)
    return (
        footprint_matches_pad(placement.get("Footprint"), requested, building)
        and debit(placement, "IdleBefore", "Before") == (0, 0, 0)
        and stockpile_unchanged(idle, before)
        and stockpile_unchanged(before, after)
        and all(amount >= 0 for amount in cost)
        and resource_paid
    )


def assess(control, forward, seat=None, kind=None, expected_control_point=None,
           expected_forward_point=None, expected_control_elevation=None,
           expected_forward_elevation=None, final_buildings=None,
           end_tick=None, end_clock=None):
    if not control or not paid(
        control, seat=seat, kind=kind, expected_point=expected_control_point,
        expected_elevation=expected_control_elevation, end_tick=end_tick, end_clock=end_clock,
    ):
        return "inconclusive: matched near-home placement or debit failed"
    cost = debit(control)
    if not forward:
        return "inconclusive: forward placement was not attempted"
    if seat is not None and forward.get("Seat") != seat:
        return "inconclusive: forward placement seat differs from acting seat"
    fixed_type = expected_structure_type(forward, kind) or expected_structure_type(control, kind)
    if fixed_type is not None and forward.get("ExpectedType") != fixed_type:
        return "inconclusive: forward placement type differs from expected structure"
    requested = forward.get("Requested")
    if not valid_point(requested) or (expected_forward_point is not None and requested != expected_forward_point):
        return "inconclusive: forward request differs from surveyed pad"
    if not is_submitted(forward):
        gate_reason = (forward.get("GateReason") or "").lower()
        if "elevation" in gate_reason:
            return "inconclusive: pad elevation differs from control"
        if "insufficient" in gate_reason or "fewer resources" in gate_reason:
            return "inconclusive: fewer resources than the matched near-home cost"
        return "inconclusive: pad was blocked or resource reading was unstable"
    request_tick = forward.get("RequestTick")
    if not (is_int(request_tick) and request_tick > 0) or (end_tick is not None and request_tick > end_tick):
        return "inconclusive: missing or out-of-bounds placement request tick"
    pad = forward.get("Pad")
    if not isinstance(pad, dict) or pad.get("Blocked") != 0 or not is_int(pad.get("Elevation")):
        return "inconclusive: pad was blocked or resource reading was unstable"
    if expected_forward_elevation is not None and pad["Elevation"] != expected_forward_elevation:
        return "inconclusive: pad elevation disagrees with terrain survey"
    if pad["Elevation"] != control["Pad"]["Elevation"]:
        return "inconclusive: pad elevation differs from control"
    troops = forward.get("TroopsWithin12")
    if not valid_troops(troops):
        return "inconclusive: missing troop telemetry at the forward pad"
    if troops:
        return "inconclusive: troops present at the forward pad"
    idle = forward.get("IdleBefore")
    before = forward.get("Before")
    after = forward.get("After")
    if not (valid_stock(idle) and valid_stock(before) and valid_stock(after)):
        return "inconclusive: pad was blocked or resource reading was unstable"
    if after["Clock"] < before["Clock"] + MIN_PLACEMENT_CLOCK_ADVANCE or (end_clock is not None and after["Clock"] > end_clock):
        return "inconclusive: native clock did not advance through the placement window"
    if any(before[key] < amount for key, amount in zip(("Gold", "Wood", "Stone"), cost)):
        return "inconclusive: fewer resources than the matched near-home cost"
    if (not completed_placement_window(forward, end_tick=end_tick, end_clock=end_clock)
            or debit(forward, "IdleBefore", "Before") != (0, 0, 0)
            or not stockpile_unchanged(idle, before)):
        return "inconclusive: pad was blocked or resource reading was unstable"
    observed = forward.get("Observed")
    if not isinstance(observed, list):
        return "inconclusive: missing placement observations"
    if (paid(forward, seat=seat, kind=kind, expected_point=expected_forward_point,
             expected_elevation=expected_forward_elevation, end_tick=end_tick, end_clock=end_clock)
            and debit(forward) == cost):
        return "accepted at matched debit"
    if (len(observed) == 0 and forward.get("Building") is None
            and forward.get("Footprint") in (None, [])
            and debit(forward) == (0, 0, 0)
            and stockpile_unchanged(before, after)):
        if final_buildings is not None and any(
            chebyshev([b["X"], b["Y"]], requested) <= PLACEMENT_ORIGIN_TOLERANCE
            for b in final_buildings
        ):
            return "inconclusive: conflicting structure present at the forward pad"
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
        "clockBefore": before.get("Clock"),
        "clockAfter": after.get("Clock"),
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


def summarize_placement(placement, twin_buildings, seat=None, kind=None, expected_point=None,
                        expected_elevation=None, end_tick=None, end_clock=None):
    if not placement:
        return None
    building = placement.get("Building")
    footprint = placement.get("Footprint") or []
    pad = placement.get("Pad")
    idle = placement.get("IdleBefore")
    before = placement.get("Before")
    after = placement.get("After")
    expected_seat = seat if seat is not None else placement.get("Seat")
    return {
        "role": placement["Role"],
        "passed": paid(
            placement, seat=seat, kind=kind, expected_point=expected_point,
            expected_elevation=expected_elevation, end_tick=end_tick, end_clock=end_clock,
        ),
        "submitted": is_submitted(placement),
        "gateReason": placement.get("GateReason"),
        "requested": placement.get("Requested"),
        "requestTick": placement.get("RequestTick"),
        "idleClockBefore": idle["Clock"] if isinstance(idle, dict) else None,
        "clockBefore": before["Clock"] if isinstance(before, dict) else None,
        "clockAfter": after["Clock"] if isinstance(after, dict) else None,
        "padBlocked": pad.get("Blocked") if isinstance(pad, dict) else None,
        "padElevation": pad.get("Elevation") if isinstance(pad, dict) else None,
        "troopsWithin12": placement.get("TroopsWithin12"),
        "observed": placement.get("Observed"),
        "building": building,
        "ownerMatchesSeat": bool(
            building and placement.get("Seat") == expected_seat and building["Owner"] == expected_seat
        ),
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
    if not isinstance(building, dict):
        raise ValueError("Invalid building record.")
    values = tuple(building.get(key) for key in ("Id", "Owner", "Type", "X", "Y"))
    if not all(is_int(v) for v in values):
        raise ValueError(f"Building record is missing integer identity fields: {building!r}")
    return values


def building_snapshot(building):
    identity = building_identity(building)
    health = building.get("Health")
    if not is_int(health):
        raise ValueError(f"Building record is missing integer Health field: {building!r}")
    return (*identity, health)


def observed_route(route, orchard, granary, min_tick=None, end_tick=None):
    if not (isinstance(route, dict) and route.get("Completed") is True
            and is_int(route.get("Serial")) and route["Serial"] > 0 and orchard and granary):
        return False
    samples = route.get("Samples")
    if not (isinstance(samples, list) and len(samples) >= 3
            and all(isinstance(s, list) and len(s) == 3 and all(is_int(v) for v in s) for s in samples)):
        return False
    if samples[0][0] <= 0 or any(a[0] >= b[0] for a, b in zip(samples, samples[1:])):
        return False
    if min_tick is not None and samples[0][0] <= min_tick:
        return False
    if end_tick is not None and samples[-1][0] > end_tick:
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
        if not (is_int(row.get("finalTick")) and is_int(twin.get("finalTick"))
                and is_int(row.get("clock")) and is_int(twin.get("clock"))
                and row["finalTick"] > 0 and row["clock"] > 0 and twin["clock"] > 0):
            raise ValueError(f"Invalid final tick or clock in pair {seat}.")
        if row["finalTick"] != twin["finalTick"] or abs(row["clock"] - twin["clock"]) > MAX_FINAL_CLOCK_DELTA:
            raise ValueError(f"The two replicas finished on different clocks in pair {seat}.")
        end_tick = row["finalTick"]
        end_clock = min(row["clock"], twin["clock"])
        terrain = read_json(active / "game-terrain.json")
        if terrain != read_json(passive / "game-terrain.json"):
            raise ValueError(f"Independent native terrain surveys disagree in pair {seat}.")
        pads = surveyed_pads(terrain, seat)
        actor_buildings = row.get("buildings")
        twin_buildings = twin.get("buildings")
        if not isinstance(actor_buildings, list) or not isinstance(twin_buildings, list):
            raise ValueError(f"Missing final building list in pair {seat}.")
        actor_snapshots = Counter(building_snapshot(b) for b in actor_buildings)
        twin_snapshots = Counter(building_snapshot(b) for b in twin_buildings)
        actor_identities = Counter(building_identity(b) for b in actor_buildings)
        twin_identities = Counter(building_identity(b) for b in twin_buildings)
        orders = {}
        for p in row["placements"]:
            role = p["Role"]
            if role in orders:
                raise ValueError(f"Duplicate placement role {role!r} in pair {seat}.")
            orders[role] = p
            if p.get("Seat") != seat:
                raise ValueError(f"Seat {seat} placement {role} seat {p.get('Seat')} does not match acting seat.")
            fixed_type = role_structure_type(role)
            building = p.get("Building")
            if fixed_type is not None:
                if p.get("ExpectedType") != fixed_type:
                    raise ValueError(
                        f"Seat {seat} placement {role} has unexpected structure type {p.get('ExpectedType')} (expected {fixed_type})."
                    )
                if building is not None:
                    if building.get("Owner") != seat:
                        raise ValueError(f"Seat {seat} placement {role} building owner does not match acting seat.")
                    if building.get("Type") != fixed_type:
                        raise ValueError(
                            f"Seat {seat} placement {role} building type {building.get('Type')} does not match expected structure type {fixed_type}."
                        )
            raw_submitted = p.get("Submitted")
            if not isinstance(raw_submitted, bool):
                raise ValueError(f"Seat {seat} placement {role} must have boolean Submitted state.")
            submitted = raw_submitted is True
            idle_snap = p.get("IdleBefore")
            before_snap = p.get("Before")
            after_snap = p.get("After")
            for snap_name, snap in (("IdleBefore", idle_snap), ("Before", before_snap), ("After", after_snap)):
                if snap is not None:
                    if not valid_stock(snap):
                        raise ValueError(f"Seat {seat} placement {role} has incomplete {snap_name} stock snapshot.")
                    if snap["Clock"] < 0 or snap["Clock"] > end_clock:
                        raise ValueError(
                            f"Seat {seat} placement {role} {snap_name} clock {snap['Clock']} exceeds pair end clock {end_clock}."
                        )
            if submitted:
                req_tick = p.get("RequestTick")
                if not (is_int(req_tick) and 0 < req_tick <= end_tick):
                    raise ValueError(
                        f"Seat {seat} submitted placement {role} has missing or out-of-bounds RequestTick {req_tick!r} (finalTick={end_tick})."
                    )
                if not isinstance(p.get("Observed"), list):
                    raise ValueError(f"Seat {seat} submitted placement {role} is missing its Observed list.")
                if role.startswith("supply-stockpile"):
                    if before_snap is None or after_snap is None:
                        raise ValueError(
                            f"Seat {seat} submitted placement {role} is missing a complete completion snapshot (Before/After)."
                        )
                    if idle_snap is not None and idle_snap["Clock"] > before_snap["Clock"]:
                        raise ValueError(
                            f"Seat {seat} submitted placement {role} has out-of-order IdleBefore/Before clocks."
                        )
                    if before_snap["Clock"] > after_snap["Clock"]:
                        raise ValueError(
                            f"Seat {seat} submitted placement {role} has completion clock before order clock."
                        )
                else:
                    if idle_snap is None or before_snap is None or after_snap is None:
                        raise ValueError(
                            f"Seat {seat} submitted placement {role} is missing a complete completion snapshot (IdleBefore/Before/After)."
                        )
                    if not (idle_snap["Clock"] <= before_snap["Clock"] <= after_snap["Clock"]):
                        raise ValueError(
                            f"Seat {seat} submitted placement {role} has out-of-order IdleBefore/Before/After clocks."
                        )
                if role in MEASURED_ROLES:
                    if not valid_troops(p.get("TroopsWithin12")):
                        raise ValueError(f"Seat {seat} submitted placement {role} is missing valid TroopsWithin12 telemetry.")
                    pad = p.get("Pad")
                    if not (isinstance(pad, dict) and is_int(pad.get("Blocked")) and is_int(pad.get("Elevation"))):
                        raise ValueError(f"Seat {seat} submitted placement {role} is missing valid Pad telemetry.")
            else:
                if after_snap is not None or building is not None:
                    raise ValueError(
                        f"Seat {seat} unsubmitted placement {role} cannot record After snapshot or Building."
                    )
                if isinstance(p.get("Observed"), list) and len(p["Observed"]) > 0:
                    raise ValueError(
                        f"Seat {seat} unsubmitted placement {role} cannot record observed structures."
                    )
                if idle_snap is not None and before_snap is not None and idle_snap["Clock"] > before_snap["Clock"]:
                    raise ValueError(
                        f"Seat {seat} unsubmitted placement {role} has out-of-order IdleBefore/Before clocks."
                    )
            if role in pads:
                expected_pad = pads[role]
                requested = p.get("Requested")
                if requested != expected_pad["point"]:
                    raise ValueError(
                        f"Seat {seat} placement {role} requested {requested} instead of surveyed pad {expected_pad['point']}."
                    )
                pad = p.get("Pad")
                if pad is not None:
                    if not (isinstance(pad, dict) and is_int(pad.get("Elevation"))
                            and pad["Elevation"] == expected_pad["elevation"]):
                        raise ValueError(
                            f"Seat {seat} placement {role} elevation {pad.get('Elevation') if isinstance(pad, dict) else None!r} "
                            f"disagrees with terrain survey {expected_pad['elevation']}."
                        )
                if building is not None and chebyshev([building["X"], building["Y"]], expected_pad["point"]) > PLACEMENT_ORIGIN_TOLERANCE:
                    raise ValueError(
                        f"Seat {seat} placement {role} building origin {[building['X'], building['Y']]} exceeds surveyed pad tolerance."
                    )
            footprint = p.get("Footprint")
            if building is None and footprint not in (None, []):
                raise ValueError(f"Seat {seat} placement {role} has contradictory Footprint without a Building.")
            if role in MEASURED_ROLES and building is not None:
                if not footprint_matches_pad(footprint, pads[role]["point"], building):
                    raise ValueError(
                        f"Seat {seat} placement {role} Footprint does not match surveyed pad {pads[role]['point']}."
                    )
            if building:
                building_snapshot(building)
                identity = building_identity(building)
                if twin_identities[identity] == 0:
                    raise ValueError(f"Seat {seat} placement {role} missing on the other replica.")
                if actor_identities[identity] == 0:
                    raise ValueError(f"Seat {seat} placement {role} missing from actor final building list.")
            for observed in (p.get("Observed") if isinstance(p.get("Observed"), list) else []):
                building_snapshot(observed)
                identity = building_identity(observed)
                if role in pads and chebyshev([observed["X"], observed["Y"]], pads[role]["point"]) > PLACEMENT_ORIGIN_TOLERANCE:
                    raise ValueError(
                        f"Seat {seat} observed structure in {role} at {[observed['X'], observed['Y']]} exceeds surveyed pad tolerance."
                    )
                if twin_identities[identity] == 0:
                    raise ValueError(f"Seat {seat} observed structure in {role} missing on the other replica.")
                if actor_identities[identity] == 0:
                    raise ValueError(f"Seat {seat} observed structure in {role} missing from actor final building list.")
        if actor_snapshots != twin_snapshots:
            raise ValueError(f"Final building snapshots disagree between replicas in pair {seat}.")

        raw_supply = row.get("supply")
        raw_top_up = row.get("towerTopUp")
        if raw_supply is not None:
            if not isinstance(raw_supply, dict):
                raise ValueError(f"Invalid supply record in pair {seat}.")
            supply_before = raw_supply.get("Before")
            supply_after = raw_supply.get("After")
            require_precedes(
                "Supply start",
                supply_before.get("Clock") if isinstance(supply_before, dict) else None,
                "supply completion",
                supply_after.get("Clock") if isinstance(supply_after, dict) else None,
                seat,
            )
            require_precedes(
                "Supply completion",
                supply_after.get("Clock") if isinstance(supply_after, dict) else None,
                "pair end",
                end_clock,
                seat,
            )
            if not (valid_stock(supply_before) and valid_stock(supply_after)):
                raise ValueError(f"Supply record has incomplete stock snapshots in pair {seat}.")
            prev_stage_clock = supply_before["Clock"]
            for stage_name in ("AfterMarket", "AfterClear"):
                stage = raw_supply.get(stage_name)
                if stage is not None:
                    if not valid_stock(stage):
                        raise ValueError(f"Supply {stage_name} snapshot is incomplete in pair {seat}.")
                    require_precedes("Supply stage", prev_stage_clock, f"supply {stage_name}", stage["Clock"], seat)
                    require_precedes(f"Supply {stage_name}", stage["Clock"], "supply completion", supply_after["Clock"], seat)
                    prev_stage_clock = stage["Clock"]

        near_tower_cost = None
        for name in PLACEMENT_TYPES:
            control = orders.get(f"near-{name}")
            forward = orders.get(f"forward-{name}")
            control_pad = pads[f"near-{name}"]
            if (is_submitted(control) or is_submitted(forward)) and not supply_funded_for(raw_supply, name, end_clock=end_clock):
                resource_word = "stone" if name == "tower" else "wood"
                raise ValueError(f"{name.capitalize()} placement was submitted without funded native {resource_word} supply in pair {seat}.")
            if is_submitted(control):
                supply_after_clock = raw_supply["After"]["Clock"]
                ctrl_idle = control["IdleBefore"]
                ctrl_before = control["Before"]
                require_precedes("Supply", supply_after_clock, f"near-home {name} control", ctrl_idle["Clock"], seat)
                if name == "tower":
                    stone_target = max(raw_supply["TargetStone"], TARGET_STONE)
                    if not (ctrl_idle["Stone"] >= stone_target and ctrl_before["Stone"] >= stone_target):
                        raise ValueError(
                            f"Near-home tower control began below the funded stone target ({stone_target}) in pair {seat}."
                        )
                else:
                    wood_target = max(raw_supply["MinWood"], MIN_WOOD)
                    if not (ctrl_idle["Wood"] >= wood_target and ctrl_before["Wood"] >= wood_target):
                        raise ValueError(
                            f"Near-home hovel control began below the funded wood target ({wood_target}) in pair {seat}."
                        )
            if is_submitted(forward):
                if not (control and paid(
                    control, seat=seat, kind=name, expected_point=control_pad["point"],
                    expected_elevation=control_pad["elevation"], end_tick=end_tick, end_clock=end_clock,
                )):
                    raise ValueError(f"Forward {name} was submitted without a passing near-home {name} control.")
                require_precedes(
                    f"Near-home {name} control",
                    control["After"]["Clock"],
                    f"forward {name}",
                    forward["IdleBefore"]["Clock"],
                    seat,
                    earlier_tick=control["RequestTick"],
                    later_tick=forward["RequestTick"],
                    require_ticks=True,
                )
                control_cost = debit(control)
                if name == "tower":
                    near_tower_cost = control_cost
                fwd_before = forward["Before"]
                if any(fwd_before[k] < amount for k, amount in zip(("Gold", "Wood", "Stone"), control_cost)):
                    raise ValueError(f"Forward {name} was submitted underfunded relative to near-home {name} cost in pair {seat}.")

        near_hovel = orders.get("near-hovel")
        near_tower = orders.get("near-tower")
        fwd_hovel = orders.get("forward-hovel")
        fwd_tower = orders.get("forward-tower")
        if is_submitted(near_hovel) and is_submitted(near_tower):
            require_precedes(
                "Near-home hovel control",
                near_hovel["After"]["Clock"],
                "near-home tower control",
                near_tower["IdleBefore"]["Clock"],
                seat,
                earlier_tick=near_hovel["RequestTick"],
                later_tick=near_tower["RequestTick"],
                require_ticks=True,
            )
        if is_submitted(near_tower) and is_submitted(fwd_hovel):
            require_precedes(
                "Near-home tower control",
                near_tower["After"]["Clock"],
                "forward hovel",
                fwd_hovel["IdleBefore"]["Clock"],
                seat,
                earlier_tick=near_tower["RequestTick"],
                later_tick=fwd_hovel["RequestTick"],
                require_ticks=True,
            )
        validate_top_up(raw_top_up, near_tower, fwd_hovel, fwd_tower,
                        near_tower_cost, end_clock, seat)

        for role, p in orders.items():
            if not is_submitted(p) or not (role == "supply" or role.startswith("supply-stockpile")):
                continue
            start_clock = p["IdleBefore"]["Clock"] if p.get("IdleBefore") is not None else p["Before"]["Clock"]
            end_p_clock = p["After"]["Clock"]
            in_supply = (
                isinstance(raw_supply, dict)
                and raw_supply["Before"]["Clock"] <= start_clock
                and end_p_clock <= raw_supply["After"]["Clock"]
            )
            in_top_up = (
                isinstance(raw_top_up, dict)
                and raw_top_up["Before"]["Clock"] <= start_clock
                and end_p_clock <= raw_top_up["After"]["Clock"]
            )
            if not (in_supply or in_top_up):
                raise ValueError(
                    f"Seat {seat} supply placement {role} ({start_clock}..{end_p_clock}) falls outside supply/top-up windows."
                )

        if is_submitted(fwd_tower):
            if not is_submitted(fwd_hovel):
                raise ValueError(f"Forward tower requires an earlier submitted forward hovel in pair {seat}.")
            if not completed_placement_window(fwd_hovel, end_tick=end_tick, end_clock=end_clock):
                raise ValueError(f"Forward hovel is missing a valid completion snapshot before forward tower in pair {seat}.")
            require_precedes(
                "Forward hovel",
                fwd_hovel["After"]["Clock"],
                "forward tower",
                fwd_tower["IdleBefore"]["Clock"],
                seat,
                earlier_tick=fwd_hovel["RequestTick"],
                later_tick=fwd_tower["RequestTick"],
                require_ticks=True,
            )

        route_granary = orders.get("route-granary")
        route_orchard = orders.get("route-orchard")
        last_measured = None
        for measured_role in ("near-hovel", "near-tower", "forward-hovel", "forward-tower"):
            candidate = orders.get(measured_role)
            if is_submitted(candidate):
                last_measured = (measured_role, candidate)
        if last_measured is not None:
            if is_submitted(route_granary):
                require_precedes(
                    last_measured[0],
                    last_measured[1]["After"]["Clock"],
                    "route granary",
                    route_granary["IdleBefore"]["Clock"],
                    seat,
                    earlier_tick=last_measured[1]["RequestTick"],
                    later_tick=route_granary["RequestTick"],
                    require_ticks=True,
                )
            elif is_submitted(route_orchard):
                require_precedes(
                    last_measured[0],
                    last_measured[1]["After"]["Clock"],
                    "route orchard",
                    route_orchard["IdleBefore"]["Clock"],
                    seat,
                    earlier_tick=last_measured[1]["RequestTick"],
                    later_tick=route_orchard["RequestTick"],
                    require_ticks=True,
                )
        if is_submitted(route_granary) and is_submitted(route_orchard):
            require_precedes(
                "Route granary",
                route_granary["After"]["Clock"],
                "route orchard",
                route_orchard["IdleBefore"]["Clock"],
                seat,
                earlier_tick=route_granary["RequestTick"],
                later_tick=route_orchard["RequestTick"],
                require_ticks=True,
            )

        supply = summarize_supply(raw_supply)
        controls = {
            name: summarize_placement(
                orders.get(f"near-{name}"), twin_buildings, seat=seat, kind=name,
                expected_point=pads[f"near-{name}"]["point"],
                expected_elevation=pads[f"near-{name}"]["elevation"],
                end_tick=end_tick, end_clock=end_clock,
            )
            for name in PLACEMENT_TYPES
        }
        forward_details = {
            name: summarize_placement(
                orders.get(f"forward-{name}"), twin_buildings, seat=seat, kind=name,
                expected_point=pads[f"forward-{name}"]["point"],
                expected_elevation=pads[f"forward-{name}"]["elevation"],
                end_tick=end_tick, end_clock=end_clock,
            )
            for name in PLACEMENT_TYPES
        }
        if not row["quietStock"]:
            summary = {
                "seat": seat,
                "supply": supply,
                "controls": controls,
                "forward": {name: "inconclusive: stocks did not stabilize" for name in PLACEMENT_TYPES},
                "forwardDetails": forward_details,
                "workerRoute": False,
            }
            if raw_top_up is not None:
                summary["towerTopUp"] = summarize_supply(raw_top_up)
            summaries.append(summary)
            scenarios.append(terrain)
            continue
        findings = {}
        for name in PLACEMENT_TYPES:
            if not supply_funded_for(raw_supply, name, end_clock=end_clock):
                resource_word = "stone" if name == "tower" else "wood"
                findings[name] = f"inconclusive: native {resource_word} supply was not funded"
            else:
                findings[name] = assess(
                    orders.get(f"near-{name}"),
                    orders.get(f"forward-{name}"),
                    seat=seat,
                    kind=name,
                    expected_control_point=pads[f"near-{name}"]["point"],
                    expected_forward_point=pads[f"forward-{name}"]["point"],
                    expected_control_elevation=pads[f"near-{name}"]["elevation"],
                    expected_forward_elevation=pads[f"forward-{name}"]["elevation"],
                    final_buildings=twin_buildings,
                    end_tick=end_tick,
                    end_clock=end_clock,
                )
        route = row["route"]
        orchard = route_orchard.get("Building") if is_submitted(route_orchard) else None
        granary = route_granary.get("Building") if is_submitted(route_granary) else None
        route_min_tick = (
            max(route_granary["RequestTick"], route_orchard["RequestTick"])
            if (is_submitted(route_granary) and is_submitted(route_orchard))
            else None
        )
        summary = {
            "seat": seat,
            "supply": supply,
            "controls": controls,
            "forward": findings,
            "forwardDetails": forward_details,
            "workerRoute": observed_route(route, orchard, granary, min_tick=route_min_tick, end_tick=end_tick),
            "workerSerial": route["Serial"] if route else None,
            "routeSamples": len(route["Samples"]) if route else 0,
        }
        if raw_top_up is not None:
            summary["towerTopUp"] = summarize_supply(raw_top_up)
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
    if digest(data / "Plugins/x86_64/CrusaderDE.dll") != NATIVE_SHA256:
        raise ValueError("The fixture uses the supported DE 2.8.2 native build.")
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
    if (args.run or args.preflight_only) and not args.frozen_build:
        parser.error("native execution requires --frozen-build pointing to a verified compile-only build")
    if (args.run or args.preflight_only) and (
        not args.baseline or not args.baseline.is_file() or digest(args.baseline) != BASELINE_MAP_SHA256
    ):
        parser.error("pass the verified archived 4922814 forward-pad.map as --baseline")
    output.mkdir(parents=True)
    data = (game / (GAME_NAME + "_Data")).resolve()
    if args.frozen_build:
        exe, inputs, verified_data = copy_frozen_fixture(args.frozen_build, output, data)
    else:
        exe, inputs, verified_data = compile_fixture(output, data)
    if args.run or args.preflight_only:
        run_fixture(exe, output, verified_data, inputs, args.baseline.resolve(), args.preflight_only)
    elif args.frozen_build:
        print(f"Verified and staged frozen build without launching the simulation. Artifacts under {output}")
    else:
        print(f"Compiled without launching the simulation. Artifacts under {output}")


if __name__ == "__main__":
    main()
