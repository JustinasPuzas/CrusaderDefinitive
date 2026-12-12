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
STOCK_CORE_KEYS = ("Gold", "Wood", "Stone", "Clock", "Tick")
STOCKPILE_EXTRA_KEYS = ("WoodLogs", "Hops", "Iron", "PitchRaw", "PitchRefined", "Wheat", "Ale", "Flour")
STOCK_ALL_KEYS = (*STOCK_CORE_KEYS, *STOCKPILE_EXTRA_KEYS)
STOCK_HUD_INT_KEYS = (
    "Population",
    "FreePeasants",
    "StoneBuyCost",
    "StoneBuyAmount",
    "StartingGoodsLevel",
    "StockpileCount",
)
STOCK_STATE_KEYS = (*STOCK_ALL_KEYS, *STOCK_HUD_INT_KEYS)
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
BUILD_TICKS = 12
QUIET_WINDOW_TICKS = 64
QUIET_WINDOWS_REQUIRED = 3
QUIET_MAX_WINDOWS = 40
QUIET_MIN_TICKS = QUIET_WINDOW_TICKS * QUIET_WINDOWS_REQUIRED
QUIET_FAIL_TICKS = QUIET_WINDOW_TICKS * QUIET_MAX_WINDOWS
MAX_UNUSED_SELLS_PER_GOOD = 40
MAX_UNUSED_SELL_ORDERS = MAX_UNUSED_SELLS_PER_GOOD * len(STOCKPILE_EXTRA_KEYS)
MAX_WOOD_SELLS_PER_PASS = 64
MAX_BUYS_PER_PASS = 24
ROUTE_STEP_TICKS = 8
ROUTE_BUDGET_TICKS = 8000
NATIVE_TIMEOUT = 180

SUPPLY_BOOL_FIELDS = (
    "MarketRequired",
    "MarketPlaced",
    "UsedFullWoodClearFallback",
    "UsedAdjacentStockpileFallback",
    "AdjacentStockpilePlaced",
    "QuietAfterSupply",
    "FundedStone",
    "FundedWood",
    "Funded",
)
SUPPLY_ORDER_FIELDS = (
    "UnusedSellOrders",
    "WoodSellOrders",
    "StoneBuyOrders",
    "WoodBuyOrders",
)
SUPPLY_PASS_ORDER_FIELDS = (
    "ClearWoodSellOrders",
    "InitialStoneBuyOrders",
    "PostClearStoneBuyOrders",
    "FallbackWoodSellOrders",
    "FallbackWoodStoneBuyOrders",
    "PostStockpileStoneBuyOrders",
)
SUPPLY_ORDER_LIMITS = {
    "UnusedSellOrders": MAX_UNUSED_SELL_ORDERS,
    "ClearWoodSellOrders": MAX_WOOD_SELLS_PER_PASS,
    "FallbackWoodSellOrders": MAX_WOOD_SELLS_PER_PASS,
    "InitialStoneBuyOrders": MAX_BUYS_PER_PASS,
    "PostClearStoneBuyOrders": MAX_BUYS_PER_PASS,
    "FallbackWoodStoneBuyOrders": MAX_BUYS_PER_PASS,
    "PostStockpileStoneBuyOrders": MAX_BUYS_PER_PASS,
    "WoodBuyOrders": MAX_BUYS_PER_PASS,
}
SUPPLY_STAGE_KEYS = (
    "Before",
    "AfterMarket",
    "AfterClear",
    "AfterInitialStoneBuys",
    "BeforeAdjacentStockpile",
    "BeforeQuietWait",
    "After",
)
TOP_UP_STAGE_KEYS = (
    "Before",
    "AfterMarket",
    "AfterInitialStoneBuys",
    "AfterClear",
    "BeforeAdjacentStockpile",
    "BeforeQuietWait",
    "After",
)
VALID_GATE_CODES = frozenset((
    "control_failed",
    "elevation_mismatch",
    "insufficient_resources",
    "pad_blocked",
    "unstable_stock",
    "supply_unfunded",
    "prerequisite_incomplete",
    "clock_precedes_prerequisite",
))
POST_TOP_UP_STAGE_KEYS = frozenset((
    "forward-hovel",
    "forward-tower",
    "route-granary",
    "route-orchard",
))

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


@dataclass(frozen=True)
class TimelineStage:
    key: str
    label: str
    start_clock: int
    end_clock: int
    start_tick: int = None
    request_tick: int = None
    end_tick: int = None


@dataclass
class SupplyPhaseEvidence:
    stages: list
    stockpile_orders: list
    market_order: dict = None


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
        and all(key in snapshot and is_int(snapshot[key]) for key in STOCK_STATE_KEYS)
        and snapshot["Clock"] >= 0
        and snapshot["Tick"] >= 0
        and snapshot["StockpileCount"] >= 0
        and isinstance(snapshot.get("GotMarket"), bool)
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


def placement_frame_interval(role, request_tick):
    if isinstance(role, str) and role.startswith("supply-stockpile"):
        return request_tick, request_tick + BUILD_TICKS
    return request_tick - BUILD_TICKS, request_tick + BUILD_TICKS


def require_precedes(earlier_label, earlier_clock, later_label, later_clock, seat,
                     earlier_end_tick=None, later_start_tick=None,
                     earlier_tick=None, later_tick=None, require_ticks=False):
    lead = earlier_label[:1].upper() + earlier_label[1:] if earlier_label else earlier_label
    if not (is_int(earlier_clock) and is_int(later_clock)):
        raise ValueError(
            f"Missing clock to verify {earlier_label} precedes {later_label} in pair {seat}."
        )
    if earlier_clock > later_clock:
        raise ValueError(f"{lead} must precede {later_label} in pair {seat}.")
    check_frames = (
        require_ticks
        or earlier_end_tick is not None
        or later_start_tick is not None
        or earlier_tick is not None
        or later_tick is not None
    )
    if check_frames:
        if earlier_end_tick is not None or later_start_tick is not None:
            if not (is_int(earlier_end_tick) and is_int(later_start_tick)
                    and earlier_end_tick > 0 and later_start_tick >= 0):
                raise ValueError(
                    f"Missing frame interval to verify {earlier_label} precedes {later_label} in pair {seat}."
                )
            if earlier_end_tick > later_start_tick:
                raise ValueError(
                    f"{lead} must precede {later_label} without frame overlap "
                    f"(ends {earlier_end_tick}, next starts {later_start_tick}) in pair {seat}."
                )
        if require_ticks or earlier_tick is not None or later_tick is not None:
            if not (is_int(earlier_tick) and is_int(later_tick) and earlier_tick > 0 and later_tick > 0):
                raise ValueError(
                    f"Missing RequestTick to verify {earlier_label} precedes {later_label} in pair {seat}."
                )
            if earlier_tick >= later_tick:
                raise ValueError(f"{lead} must precede {later_label} in pair {seat}.")


def is_known_role(role):
    if not isinstance(role, str) or not role:
        return False
    if role in ROLE_STRUCTURE_TYPES:
        return True
    if role.startswith("supply-stockpile-"):
        suffix = role[len("supply-stockpile-"):]
        return suffix.isdigit() and int(suffix) >= 2
    return False


def role_structure_type(role):
    if is_known_role(role) and role.startswith("supply-stockpile"):
        return STOCKPILE_STRUCTURE_TYPE
    return ROLE_STRUCTURE_TYPES.get(role)


def stage_from_placement(role, label, placement):
    f_start, f_end = placement_frame_interval(role, placement["RequestTick"])
    start_clock = (
        placement["IdleBefore"]["Clock"]
        if placement.get("IdleBefore") is not None
        else placement["Before"]["Clock"]
    )
    return TimelineStage(
        key=role,
        label=label,
        start_clock=start_clock,
        end_clock=placement["After"]["Clock"],
        start_tick=f_start,
        request_tick=placement["RequestTick"],
        end_tick=f_end,
    )


def stage_from_supply(key, label, record):
    return TimelineStage(
        key=key,
        label=label,
        start_clock=record["Before"]["Clock"],
        end_clock=record["After"]["Clock"],
        start_tick=record["Before"]["Tick"],
        end_tick=record["After"]["Tick"],
    )


def require_stage_precedes(earlier, later, seat):
    has_frames = earlier.end_tick is not None or later.start_tick is not None
    has_req_ticks = earlier.request_tick is not None and later.request_tick is not None
    require_precedes(
        earlier.label,
        earlier.end_clock,
        later.label,
        later.start_clock,
        seat,
        earlier_end_tick=earlier.end_tick if has_frames else None,
        later_start_tick=later.start_tick if has_frames else None,
        earlier_tick=earlier.request_tick if has_req_ticks else None,
        later_tick=later.request_tick if has_req_ticks else None,
        require_ticks=has_req_ticks,
    )


def same_resources(left, right):
    return (
        left["Gold"] == right["Gold"]
        and left["Wood"] == right["Wood"]
        and left["Stone"] == right["Stone"]
        and all(left[key] == right[key] for key in STOCKPILE_EXTRA_KEYS)
    )


def same_snapshot_state(left, right):
    return (
        all(left[key] == right[key] for key in STOCK_STATE_KEYS)
        and left["GotMarket"] is right["GotMarket"]
    )


def reconcile_same_frame_snapshots(named_snapshots, seat):
    by_tick = {}
    for label, snap in named_snapshots:
        if snap is None:
            continue
        tick = snap["Tick"]
        prior = by_tick.get(tick)
        if prior is None:
            by_tick[tick] = (label, snap)
        elif not same_snapshot_state(prior[1], snap):
            raise ValueError(
                f"{prior[0]} and {label} share frame {tick} "
                f"with conflicting stock or HUD state in pair {seat}."
            )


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


def supply_requires_quiet_wait(record, *, is_top_up):
    if is_top_up:
        return (
            is_int(record.get("TargetStone"))
            and record["Before"]["Stone"] < record["TargetStone"]
            and record["MarketPlaced"] is True
        )
    return record["MarketRequired"] is True and record["MarketPlaced"] is True


def failed_market_flag_error(record, label, suffix="", *, stockpile_attempts=0):
    if (record["QuietAfterSupply"] is True or record["FundedStone"] is True
            or record["FundedWood"] is True or record["Funded"] is True
            or record["UsedFullWoodClearFallback"] is True
            or record["UsedAdjacentStockpileFallback"] is True
            or record["AdjacentStockpilePlaced"] is True
            or stockpile_attempts > 0
            or any(record[key] > 0 for key in SUPPLY_ORDER_FIELDS)):
        return (
            f"{label} failed market placement must report quiet, funding, and fallback flags false "
            f"with zero trade orders{suffix}."
        )
    return None


def supply_record_error(record, label, end_tick=None, end_clock=None, seat=None, *, is_top_up=False):
    suffix = f" in pair {seat}" if seat is not None else ""
    if not isinstance(record, dict):
        return f"Invalid {label.lower()} record{suffix}."
    for key in ("TargetStone", "MinWood"):
        if not (is_int(record.get(key)) and record[key] >= 0):
            return f"{label} field {key} must be a non-negative integer{suffix}."
    for key in SUPPLY_BOOL_FIELDS:
        if not isinstance(record.get(key), bool):
            return f"{label} field {key} must be a boolean{suffix}."
    for key in (*SUPPLY_ORDER_FIELDS, *SUPPLY_PASS_ORDER_FIELDS):
        if not (is_int(record.get(key)) and record[key] >= 0):
            return f"{label} field {key} must be a non-negative integer{suffix}."
    for key, limit in SUPPLY_ORDER_LIMITS.items():
        if record[key] > limit:
            return f"{label} field {key} ({record[key]}) exceeds driver limit {limit}{suffix}."
    if record["ClearWoodSellOrders"] + record["FallbackWoodSellOrders"] != record["WoodSellOrders"]:
        return f"{label} wood sell pass counts do not sum to WoodSellOrders{suffix}."
    stone_sum = (
        record["InitialStoneBuyOrders"]
        + record["PostClearStoneBuyOrders"]
        + record["FallbackWoodStoneBuyOrders"]
        + record["PostStockpileStoneBuyOrders"]
    )
    if stone_sum != record["StoneBuyOrders"]:
        return f"{label} stone buy pass counts do not sum to StoneBuyOrders{suffix}."
    if record["MarketRequired"] is True and record["MarketPlaced"] is False:
        err = failed_market_flag_error(record, label, suffix=suffix)
        if err is not None:
            return err
    if record["Funded"] is True and not (
        record["QuietAfterSupply"] is True and record["FundedStone"] is True and record["FundedWood"] is True
    ):
        return f"{label} claimed Funded=true without QuietAfterSupply, FundedStone, and FundedWood all true{suffix}."
    stage_keys = TOP_UP_STAGE_KEYS if is_top_up else SUPPLY_STAGE_KEYS
    stages = {}
    for stage_name in stage_keys:
        stage = record.get(stage_name)
        if stage is None:
            return f"{label} is missing required {stage_name} snapshot{suffix}."
        if not valid_stock(stage):
            return f"{label} {stage_name} snapshot is incomplete{suffix}."
        stages[stage_name] = stage
    before = stages["Before"]
    after = stages["After"]
    if before["Clock"] > after["Clock"]:
        return f"{label} start must precede {label.lower()} completion{suffix}."
    if end_clock is not None and after["Clock"] > end_clock:
        return f"{label} completion must precede pair end{suffix}."
    if before["Tick"] > after["Tick"] or (end_tick is not None and after["Tick"] > end_tick):
        return (
            f"{label} frame interval [{before['Tick']}..{after['Tick']}] is out of order "
            f"or exceeds finalTick {end_tick}{suffix}."
        )
    if not is_top_up:
        already_funded = before["Stone"] >= record["TargetStone"] and before["Wood"] >= record["MinWood"]
        if already_funded and record["MarketRequired"] is True:
            return (
                f"{label} starting stock already met targets ({before['Stone']} stone, {before['Wood']} wood) "
                f"and must take the no-order skip branch (MarketRequired=false){suffix}."
            )
        if not already_funded and record["MarketRequired"] is False:
            return (
                f"{label} starting stock was below targets ({before['Stone']} stone, {before['Wood']} wood) "
                f"and must require a market (MarketRequired=true){suffix}."
            )
    else:
        if before["Stone"] >= record["TargetStone"] and record["MarketRequired"] is True:
            return (
                f"{label} starting stone ({before['Stone']}) already met TargetStone ({record['TargetStone']}) "
                f"and must take the no-order skip branch (MarketRequired=false){suffix}."
            )
        if before["GotMarket"] is True and record["MarketRequired"] is True:
            return f"{label} cannot report MarketRequired=true when Before.GotMarket is already true{suffix}."
    prev_name = "Before"
    prev_stage = before
    for stage_name in stage_keys[1:]:
        stage = stages[stage_name]
        if prev_stage["Clock"] > stage["Clock"]:
            return f"{label} {prev_name} must precede {label.lower()} {stage_name}{suffix}."
        if prev_stage["Tick"] > stage["Tick"]:
            return (
                f"{label} {prev_name} must precede {label.lower()} {stage_name} without frame overlap "
                f"(ends {prev_stage['Tick']}, next starts {stage['Tick']}){suffix}."
            )
        if prev_stage["Tick"] == stage["Tick"] and not same_snapshot_state(prev_stage, stage):
            return (
                f"{label} {prev_name} and {stage_name} share frame {stage['Tick']} "
                f"with conflicting stock or HUD state{suffix}."
            )
        prev_name = stage_name
        prev_stage = stage
    after_full_clear = record.get("AfterFullWoodClear")
    if record["UsedFullWoodClearFallback"] is True:
        if is_top_up:
            return f"{label} cannot record UsedFullWoodClearFallback=true{suffix}."
        if after_full_clear is None:
            return f"{label} is missing required AfterFullWoodClear snapshot{suffix}."
        if not valid_stock(after_full_clear):
            return f"{label} AfterFullWoodClear snapshot is incomplete{suffix}."
        after_initial = stages["AfterInitialStoneBuys"]
        before_adj = stages["BeforeAdjacentStockpile"]
        if after_initial["Clock"] > after_full_clear["Clock"] or after_full_clear["Clock"] > before_adj["Clock"]:
            return f"{label} AfterFullWoodClear clock must fall between AfterInitialStoneBuys and BeforeAdjacentStockpile{suffix}."
        if after_initial["Tick"] > after_full_clear["Tick"] or after_full_clear["Tick"] > before_adj["Tick"]:
            return f"{label} AfterFullWoodClear frame must fall between AfterInitialStoneBuys and BeforeAdjacentStockpile{suffix}."
        if after_initial["Tick"] == after_full_clear["Tick"] and not same_snapshot_state(after_initial, after_full_clear):
            return (
                f"{label} AfterInitialStoneBuys and AfterFullWoodClear share frame {after_full_clear['Tick']} "
                f"with conflicting stock or HUD state{suffix}."
            )
        if after_full_clear["Tick"] == before_adj["Tick"] and not same_snapshot_state(after_full_clear, before_adj):
            return (
                f"{label} AfterFullWoodClear and BeforeAdjacentStockpile share frame {before_adj['Tick']} "
                f"with conflicting stock or HUD state{suffix}."
            )
    elif after_full_clear is not None:
        return f"{label} cannot record AfterFullWoodClear when UsedFullWoodClearFallback is false{suffix}."
    if record["FundedStone"] is True and after["Stone"] < record["TargetStone"]:
        return (
            f"{label} claimed FundedStone=true with After.Stone {after['Stone']} "
            f"< TargetStone {record['TargetStone']}{suffix}."
        )
    if record["FundedWood"] is True and after["Wood"] < record["MinWood"]:
        return (
            f"{label} claimed FundedWood=true with After.Wood {after['Wood']} "
            f"< MinWood {record['MinWood']}{suffix}."
        )
    samples = record.get("QuietSamples")
    if not isinstance(samples, list):
        return f"{label} is missing required QuietSamples list{suffix}."
    for idx, sample in enumerate(samples):
        if not valid_stock(sample):
            return f"{label} QuietSamples[{idx}] snapshot is incomplete{suffix}."
    return None


def validate_supply_record(record, label, end_tick, end_clock, seat, *, is_top_up=False):
    err = supply_record_error(
        record, label, end_tick=end_tick, end_clock=end_clock, seat=seat, is_top_up=is_top_up,
    )
    if err is not None:
        raise ValueError(err)


def validate_supply_market_evidence(record, label, market_items, market_order, stockpile_attempts,
                                    trade_orders, seat_buildings, seat, *, is_top_up):
    has_seat_market = any(
        b["Owner"] == seat and b["Type"] == MARKET_STRUCTURE_TYPE for b in seat_buildings
    )
    before = record["Before"]
    after_market = record["AfterMarket"]
    after_clear = record["AfterClear"]
    after_initial = record["AfterInitialStoneBuys"]
    after_full_clear = record.get("AfterFullWoodClear")
    before_adj = record["BeforeAdjacentStockpile"]
    before_quiet = record["BeforeQuietWait"]
    after = record["After"]
    post_market_stages = tuple(
        s for s in (after_market, after_clear, after_initial, after_full_clear, before_adj, before_quiet, after)
        if s is not None
    )

    if record["MarketRequired"] is True:
        if record["MarketPlaced"] is True:
            if before["GotMarket"] is True:
                if market_items or market_order is not None:
                    raise ValueError(
                        f"{label} reused an existing native market but also logged a supply market attempt in pair {seat}."
                    )
                if not same_snapshot_state(before, after_market):
                    raise ValueError(
                        f"{label} reused an existing native market but Before disagrees with AfterMarket in pair {seat}."
                    )
                if not (all(s["GotMarket"] is True for s in post_market_stages) and has_seat_market):
                    raise ValueError(
                        f"{label} claimed pre-existing market without matching GotMarket across all stages and replicated market building in pair {seat}."
                    )
                return 0
            if not (len(market_items) == 1 and market_order is not None
                    and is_submitted(market_order) and market_order.get("Building") is not None):
                raise ValueError(
                    f"{label} required and claimed a newly placed market without a successful supply market order in pair {seat}."
                )
            if not same_snapshot_state(before, market_order["IdleBefore"]):
                raise ValueError(
                    f"{label} Before snapshot disagrees with supply market IdleBefore on the same frame in pair {seat}."
                )
            if market_order["Before"]["GotMarket"] is not False:
                raise ValueError(
                    f"{label} new market placement reported Before.GotMarket=true in pair {seat}."
                )
            if not same_snapshot_state(market_order["After"], after_market):
                raise ValueError(
                    f"{label} market placement After snapshot disagrees with AfterMarket on the same frame in pair {seat}."
                )
            if not (all(s["GotMarket"] is True for s in post_market_stages) and has_seat_market):
                raise ValueError(
                    f"{label} claimed placed market without GotMarket=true across all stages and replicated market building in pair {seat}."
                )
            return 2 * BUILD_TICKS

        if before["GotMarket"] is True:
            raise ValueError(f"{label} cannot report MarketPlaced=false when Before.GotMarket is true in pair {seat}.")
        flag_err = failed_market_flag_error(
            record, label, suffix=f" in pair {seat}", stockpile_attempts=stockpile_attempts,
        )
        if flag_err is not None:
            raise ValueError(flag_err)
        if market_order is None or market_order.get("Building") is not None:
            raise ValueError(
                f"{label} required a market that failed without recording a failed/withheld supply market attempt in pair {seat}."
            )
        if is_submitted(market_order):
            if not same_snapshot_state(before, market_order["IdleBefore"]):
                raise ValueError(
                    f"{label} Before snapshot disagrees with failed market IdleBefore on the same frame in pair {seat}."
                )
            m_end = market_order["After"]
            market_frames = 2 * BUILD_TICKS
        else:
            m_before = market_order.get("Before")
            m_idle = market_order.get("IdleBefore")
            m_start = m_idle if m_idle is not None else m_before
            if not valid_stock(m_before) or not valid_stock(m_start):
                raise ValueError(f"{label} withheld market attempt is missing valid stock snapshots in pair {seat}.")
            if not same_snapshot_state(before, m_start):
                raise ValueError(
                    f"{label} Before snapshot disagrees with withheld market starting snapshot in pair {seat}."
                )
            if not (before["Clock"] <= m_start["Clock"] <= m_before["Clock"] <= after_market["Clock"]
                    and before["Tick"] <= m_start["Tick"] <= m_before["Tick"] <= after_market["Tick"]):
                raise ValueError(
                    f"{label} withheld market attempt falls outside [{before['Tick']}..{after_market['Tick']}] in pair {seat}."
                )
            m_end = m_before
            market_frames = BUILD_TICKS if m_idle is not None else 0
        if not same_snapshot_state(m_end, after_market) or after_market["GotMarket"] is not False:
            raise ValueError(
                f"{label} failed market attempt snapshot disagrees with AfterMarket on the same frame in pair {seat}."
            )
        if not all(same_snapshot_state(after_market, s) for s in (after_clear, after_initial, before_adj, before_quiet, after)):
            raise ValueError(
                f"{label} snapshots changed after failed market placement in pair {seat}."
            )
        return market_frames

    if market_items or market_order is not None:
        raise ValueError(
            f"{label} logged a supply market attempt while claiming MarketRequired=false in pair {seat}."
        )
    if not same_snapshot_state(before, after_market):
        raise ValueError(
            f"{label} Before snapshot disagrees with AfterMarket when MarketRequired=false in pair {seat}."
        )
    if not is_top_up:
        if (trade_orders > 0 or stockpile_attempts > 0
                or record["UsedFullWoodClearFallback"] is True
                or record["UsedAdjacentStockpileFallback"] is True
                or record["AdjacentStockpilePlaced"] is True):
            raise ValueError(
                f"{label} recorded trades or fallbacks while claiming MarketRequired=false in pair {seat}."
            )
        if record["MarketPlaced"] is not before["GotMarket"]:
            raise ValueError(
                f"{label} reported MarketPlaced={record['MarketPlaced']} inconsistent with "
                f"Before.GotMarket={before['GotMarket']} when MarketRequired=false in pair {seat}."
            )
        if record["MarketPlaced"] is True and not (
            has_seat_market and all(s["GotMarket"] is True for s in post_market_stages)
        ):
            raise ValueError(
                f"{label} claimed pre-existing market on no-market skip branch without GotMarket=true "
                f"and replicated market building in pair {seat}."
            )
        stone_target = max(record["TargetStone"], TARGET_STONE)
        wood_target = max(record["MinWood"], MIN_WOOD)
        if before["Stone"] < stone_target or before["Wood"] < wood_target:
            raise ValueError(
                f"{label} skipped market placement while starting resources were below funded targets in pair {seat}."
            )
        if not (record["QuietAfterSupply"] is True and record["FundedStone"] is True
                and record["FundedWood"] is True and record["Funded"] is True):
            raise ValueError(
                f"{label} already-funded zero-market skip branch must report quiet and funded flags true in pair {seat}."
            )
        if not all(same_snapshot_state(after_market, s) for s in (after_clear, after_initial, before_adj, before_quiet, after)):
            raise ValueError(
                f"{label} snapshots changed on the already-funded zero-market skip branch in pair {seat}."
            )
    else:
        if before["Stone"] >= record["TargetStone"]:
            if (trade_orders > 0 or stockpile_attempts > 0
                    or record["UsedFullWoodClearFallback"] is True
                    or record["UsedAdjacentStockpileFallback"] is True
                    or record["AdjacentStockpilePlaced"] is True):
                raise ValueError(
                    f"{label} recorded trades or fallbacks despite already meeting TargetStone in pair {seat}."
                )
            if not (record["QuietAfterSupply"] is True and record["FundedStone"] is True
                    and record["FundedWood"] is True and record["Funded"] is True):
                raise ValueError(
                    f"{label} already-funded no-trade top-up branch must report quiet and funded flags true in pair {seat}."
                )
            if not all(same_snapshot_state(after_market, s) for s in (after_initial, after_clear, before_adj, before_quiet, after)):
                raise ValueError(
                    f"{label} snapshots changed on the already-funded no-trade top-up branch in pair {seat}."
                )
        elif record["MarketPlaced"] is not True:
            raise ValueError(
                f"{label} required stone trades with MarketRequired=false but reported MarketPlaced=false in pair {seat}."
            )
        if record["MarketPlaced"] is True:
            if not (before["GotMarket"] is True
                    and all(s["GotMarket"] is True for s in post_market_stages)
                    and has_seat_market):
                raise ValueError(
                    f"{label} claimed a reused native market without GotMarket=true across all stages "
                    f"and a replicated market building in pair {seat}."
                )
        elif before["GotMarket"] is True:
            raise ValueError(
                f"{label} reported MarketPlaced=false despite Before.GotMarket=true in pair {seat}."
            )
    return 0


def validate_supply_fallback_evidence(record, label, stockpile_orders, seat):
    stockpile_attempts = len(stockpile_orders)
    placed_stockpiles = [p for p in stockpile_orders if p.get("Building") is not None]
    if stockpile_attempts > 0 and record["UsedAdjacentStockpileFallback"] is False:
        raise ValueError(
            f"{label} submitted adjacent stockpile fallback attempts with UsedAdjacentStockpileFallback=false in pair {seat}."
        )
    if record["AdjacentStockpilePlaced"] is True:
        if record["UsedAdjacentStockpileFallback"] is False:
            raise ValueError(
                f"{label} reported AdjacentStockpilePlaced=true with UsedAdjacentStockpileFallback=false in pair {seat}."
            )
        if len(placed_stockpiles) != 1 or stockpile_orders[-1].get("Building") is None:
            raise ValueError(
                f"{label} reported AdjacentStockpilePlaced=true without a matching successful final supply-stockpile attempt in pair {seat}."
            )
        post_build_stone = stockpile_orders[-1]["After"]["Stone"]
        target_stone = record["TargetStone"]
        if post_build_stone >= target_stone:
            if record["PostStockpileStoneBuyOrders"] != 0:
                raise ValueError(
                    f"{label} recorded PostStockpileStoneBuyOrders despite reaching TargetStone "
                    f"({post_build_stone} >= {target_stone}) during adjacent stockpile placement in pair {seat}."
                )
        elif record["PostStockpileStoneBuyOrders"] <= 0:
            raise ValueError(
                f"{label} placed an adjacent stockpile with {post_build_stone} < {target_stone} stone "
                f"without recording PostStockpileStoneBuyOrders in pair {seat}."
            )
    elif len(placed_stockpiles) > 0:
        raise ValueError(
            f"{label} reported AdjacentStockpilePlaced=false despite placing an adjacent stockpile building in pair {seat}."
        )
    if record["AdjacentStockpilePlaced"] is False and record["PostStockpileStoneBuyOrders"] > 0:
        raise ValueError(
            f"{label} recorded PostStockpileStoneBuyOrders without placing an adjacent stockpile in pair {seat}."
        )


def validate_quiet_wait_samples(samples, start_snap, end_snap, expected_quiet, label, seat, *, quiet_ran):
    if not isinstance(samples, list):
        raise ValueError(f"{label} is missing QuietSamples list in pair {seat}.")
    if not quiet_ran:
        if len(samples) != 0 or not same_snapshot_state(start_snap, end_snap):
            raise ValueError(
                f"{label} no-wait branch must record empty QuietSamples and unchanged BeforeQuietWait/After in pair {seat}."
            )
        return 0
    if len(samples) < 2:
        raise ValueError(
            f"{label} quiet-stock wait is missing qualifying 64-frame QuietSamples in pair {seat}."
        )
    for idx, sample in enumerate(samples):
        if not valid_stock(sample):
            raise ValueError(f"{label} QuietSamples[{idx}] is incomplete in pair {seat}.")
    if not same_snapshot_state(samples[0], start_snap):
        raise ValueError(f"{label} QuietSamples[0] disagrees with quiet-wait start snapshot in pair {seat}.")
    if not same_snapshot_state(samples[-1], end_snap):
        raise ValueError(f"{label} final QuietSamples entry disagrees with quiet-wait completion snapshot in pair {seat}.")
    windows = len(samples) - 1
    if windows < 1 or windows > QUIET_MAX_WINDOWS:
        raise ValueError(
            f"{label} quiet-stock wait recorded {windows} windows outside [1..{QUIET_MAX_WINDOWS}] in pair {seat}."
        )
    streak = 0
    for idx in range(1, len(samples)):
        prev_s = samples[idx - 1]
        curr_s = samples[idx]
        step_frames = curr_s["Tick"] - prev_s["Tick"]
        if step_frames != QUIET_WINDOW_TICKS:
            raise ValueError(
                f"{label} quiet-stock window {idx} advanced {step_frames} frames "
                f"(expected {QUIET_WINDOW_TICKS}) in pair {seat}."
            )
        if curr_s["Clock"] < prev_s["Clock"]:
            raise ValueError(f"{label} quiet-stock window {idx} game clock moved backwards in pair {seat}.")
        if curr_s["Clock"] > prev_s["Clock"] and same_resources(prev_s, curr_s):
            streak += 1
            if streak == QUIET_WINDOWS_REQUIRED:
                if not expected_quiet:
                    raise ValueError(
                        f"{label} claimed quiet=false despite reaching {QUIET_WINDOWS_REQUIRED} consecutive quiet windows in pair {seat}."
                    )
                if idx != windows:
                    raise ValueError(
                        f"{label} continued quiet-stock sampling past {QUIET_WINDOWS_REQUIRED} consecutive quiet windows in pair {seat}."
                    )
                return windows
        else:
            streak = 0
    if expected_quiet:
        raise ValueError(
            f"{label} claimed quiet=true without {QUIET_WINDOWS_REQUIRED} consecutive unchanged, "
            f"clock-advancing 64-frame windows in pair {seat}."
        )
    if windows != QUIET_MAX_WINDOWS:
        raise ValueError(
            f"{label} failed quiet-stock wait recorded {windows} windows (expected {QUIET_MAX_WINDOWS}) in pair {seat}."
        )
    return windows


def validate_fallback_window(record, label, stockpile_orders, stockpile_stages,
                             expected_fb_start, expected_fb_end,
                             preceding_label, following_label, seat, *, is_top_up):
    stockpile_attempts = len(stockpile_orders)
    if stockpile_attempts == 0:
        return
    stockpile_frames = stockpile_attempts * BUILD_TICKS
    if stockpile_stages[0].start_tick != expected_fb_start:
        raise ValueError(
            f"{label} adjacent stockpile fallback started at frame {stockpile_stages[0].start_tick} "
            f"instead of frame {expected_fb_start} after {preceding_label} in pair {seat}."
        )
    if stockpile_stages[-1].end_tick != expected_fb_end:
        raise ValueError(
            f"{label} adjacent stockpile fallback ended at frame {stockpile_stages[-1].end_tick} "
            f"instead of frame {expected_fb_end} before {following_label} in pair {seat}."
        )
    if stockpile_stages[-1].end_tick - stockpile_stages[0].start_tick != stockpile_frames:
        raise ValueError(
            f"{label} adjacent stockpile attempts must span contiguous {stockpile_frames} frames in pair {seat}."
        )
    target_stone = record["TargetStone"]
    first_before = stockpile_orders[0]["Before"]
    after_initial = record["AfterInitialStoneBuys"]
    if after_initial["Clock"] > first_before["Clock"]:
        raise ValueError(
            f"{label} AfterInitialStoneBuys must precede adjacent stockpile fallback in pair {seat}."
        )
    after_full_clear = record.get("AfterFullWoodClear")
    if after_full_clear is not None and after_full_clear["Clock"] > first_before["Clock"]:
        raise ValueError(
            f"{label} AfterFullWoodClear must precede adjacent stockpile fallback in pair {seat}."
        )
    before_adj = record["BeforeAdjacentStockpile"]
    if before_adj["Clock"] > first_before["Clock"]:
        raise ValueError(
            f"{label} BeforeAdjacentStockpile must precede adjacent stockpile fallback in pair {seat}."
        )
    for p in stockpile_orders:
        if p["Before"]["Stone"] >= target_stone:
            raise ValueError(
                f"{label} submitted adjacent stockpile fallback {p['Role']} despite already holding "
                f"{p['Before']['Stone']} >= {target_stone} stone in pair {seat}."
            )
        if p["Before"]["GotMarket"] is not True or p["After"]["GotMarket"] is not True:
            raise ValueError(
                f"{label} adjacent stockpile fallback {p['Role']} must report GotMarket=true in pair {seat}."
            )
    for prev_p, curr_p in zip(stockpile_orders, stockpile_orders[1:]):
        if prev_p["After"]["Tick"] != curr_p["Before"]["Tick"]:
            raise ValueError(
                f"{label} adjacent stockpile attempts {prev_p['Role']} and {curr_p['Role']} "
                f"must be contiguous without frame gaps in pair {seat}."
            )
        if not same_snapshot_state(prev_p["After"], curr_p["Before"]):
            raise ValueError(
                f"{label} adjacent stockpile attempts {prev_p['Role']} and {curr_p['Role']} "
                f"share frame {curr_p['Before']['Tick']} with conflicting stock or HUD state in pair {seat}."
            )
    for stage_name in (
        "Before", "AfterMarket", "AfterClear", "AfterInitialStoneBuys",
        "AfterFullWoodClear", "BeforeAdjacentStockpile",
    ):
        stage = record.get(stage_name)
        if stage is not None and stage["Tick"] == first_before["Tick"]:
            if not same_snapshot_state(stage, first_before):
                raise ValueError(
                    f"{label} {stage_name} and {stockpile_orders[0]['Role']} Before share frame "
                    f"{first_before['Tick']} with conflicting stock or HUD state in pair {seat}."
                )
    last_after = stockpile_orders[-1]["After"]
    before_quiet = record["BeforeQuietWait"]
    if last_after["Tick"] == before_quiet["Tick"] and not same_snapshot_state(last_after, before_quiet):
        raise ValueError(
            f"{label} {stockpile_orders[-1]['Role']} After and BeforeQuietWait share frame "
            f"{before_quiet['Tick']} with conflicting stock or HUD state in pair {seat}."
        )
    if not is_top_up and record["PostStockpileStoneBuyOrders"] == 0:
        min_wood = record["MinWood"]
        if last_after["Wood"] >= min_wood and record["WoodBuyOrders"] != 0:
            raise ValueError(
                f"{label} recorded WoodBuyOrders despite holding {last_after['Wood']} >= {min_wood} wood "
                f"after adjacent stockpile fallback in pair {seat}."
            )
        if last_after["Wood"] < min_wood and record["WoodBuyOrders"] <= 0:
            raise ValueError(
                f"{label} held {last_after['Wood']} < {min_wood} wood after adjacent stockpile fallback "
                f"without recording WoodBuyOrders in pair {seat}."
            )


def validate_supply_sub_windows(record, label, market_frames, stockpile_orders, stockpile_stages,
                                seat, *, is_top_up, quiet_ran):
    before = record["Before"]
    after_market = record["AfterMarket"]
    after_clear = record["AfterClear"]
    after_initial = record["AfterInitialStoneBuys"]
    after_full_clear = record.get("AfterFullWoodClear")
    before_adj = record["BeforeAdjacentStockpile"]
    before_quiet = record["BeforeQuietWait"]
    after = record["After"]
    unused_sells = record["UnusedSellOrders"]
    clear_wood_sells = record["ClearWoodSellOrders"]
    fallback_wood_sells = record["FallbackWoodSellOrders"]
    initial_stone_buys = record["InitialStoneBuyOrders"]
    post_clear_stone_buys = record["PostClearStoneBuyOrders"]
    fallback_wood_stone_buys = record["FallbackWoodStoneBuyOrders"]
    post_stockpile_stone_buys = record["PostStockpileStoneBuyOrders"]
    stone_buys = record["StoneBuyOrders"]
    wood_buys = record["WoodBuyOrders"]
    stockpile_attempts = len(stockpile_stages)
    target_stone = record["TargetStone"]
    min_wood = record["MinWood"]

    actual_market_frames = after_market["Tick"] - before["Tick"]
    if actual_market_frames != market_frames:
        raise ValueError(
            f"{label} market sub-window ({actual_market_frames} frames) disagrees with "
            f"expected {market_frames} frames in pair {seat}."
        )

    if not is_top_up:
        if post_clear_stone_buys != 0:
            raise ValueError(f"{label} cannot record PostClearStoneBuyOrders on initial supply in pair {seat}.")
        wood_dropped_in_clear = after_clear["Wood"] < after_market["Wood"]
        unused_dropped_in_clear = any(after_clear[k] < after_market[k] for k in STOCKPILE_EXTRA_KEYS)
        if wood_dropped_in_clear and clear_wood_sells <= 0:
            raise ValueError(f"{label} wood dropped before AfterClear without recording ClearWoodSellOrders in pair {seat}.")
        if unused_dropped_in_clear and unused_sells <= 0:
            raise ValueError(f"{label} unused stockpile goods dropped before AfterClear without recording UnusedSellOrders in pair {seat}.")
        expected_clear_frames = (unused_sells + clear_wood_sells) * BUILD_TICKS
        actual_clear_frames = after_clear["Tick"] - after_market["Tick"]
        if actual_clear_frames != expected_clear_frames:
            raise ValueError(
                f"{label} clearing window ({actual_clear_frames} frames) disagrees with expected "
                f"{expected_clear_frames} frames between AfterMarket and AfterClear in pair {seat}."
            )
        expected_initial_frames = initial_stone_buys * BUILD_TICKS
        actual_initial_frames = after_initial["Tick"] - after_clear["Tick"]
        if actual_initial_frames != expected_initial_frames:
            raise ValueError(
                f"{label} initial stone buy window ({actual_initial_frames} frames) disagrees with expected "
                f"{expected_initial_frames} frames between AfterClear and AfterInitialStoneBuys in pair {seat}."
            )
        if record["UsedFullWoodClearFallback"] is False:
            if fallback_wood_sells != 0 or fallback_wood_stone_buys != 0:
                raise ValueError(
                    f"{label} recorded full-wood-clear fallback orders with UsedFullWoodClearFallback=false in pair {seat}."
                )
        else:
            if initial_stone_buys <= 0 or after_initial["Stone"] >= target_stone or after_initial["Wood"] <= 0 or fallback_wood_sells <= 0:
                raise ValueError(
                    f"{label} UsedFullWoodClearFallback=true requires initial stone buys, below-target stone and positive wood "
                    f"at AfterInitialStoneBuys, and fallback wood sells in pair {seat}."
                )
            expected_afwc_tick = after_initial["Tick"] + fallback_wood_sells * BUILD_TICKS
            if after_full_clear["Tick"] != expected_afwc_tick:
                raise ValueError(
                    f"{label} AfterFullWoodClear frame {after_full_clear['Tick']} disagrees with expected frame "
                    f"{expected_afwc_tick} after initial stone buys and fallback wood sells in pair {seat}."
                )
            if after_full_clear["Stone"] >= target_stone:
                if (fallback_wood_stone_buys != 0 or record["UsedAdjacentStockpileFallback"] is True
                        or record["AdjacentStockpilePlaced"] is True or stockpile_attempts != 0
                        or post_stockpile_stone_buys != 0):
                    raise ValueError(
                        f"{label} recorded retry stone buys or stockpile fallback despite reaching TargetStone "
                        f"({after_full_clear['Stone']} >= {target_stone}) at AfterFullWoodClear in pair {seat}."
                    )
                if after_full_clear["Wood"] >= min_wood and wood_buys != 0:
                    raise ValueError(
                        f"{label} recorded WoodBuyOrders despite holding {after_full_clear['Wood']} >= {min_wood} wood "
                        f"at AfterFullWoodClear in pair {seat}."
                    )
                if after_full_clear["Wood"] < min_wood and wood_buys <= 0:
                    raise ValueError(
                        f"{label} held {after_full_clear['Wood']} < {min_wood} wood at AfterFullWoodClear "
                        f"without recording WoodBuyOrders in pair {seat}."
                    )
            elif fallback_wood_stone_buys <= 0:
                raise ValueError(
                    f"{label} remained at {after_full_clear['Stone']} < {target_stone} stone at AfterFullWoodClear "
                    f"without recording FallbackWoodStoneBuyOrders in pair {seat}."
                )
        if quiet_ran:
            if after_clear["Stone"] < target_stone:
                if initial_stone_buys <= 0:
                    raise ValueError(
                        f"{label} remained below TargetStone at AfterClear without recording InitialStoneBuyOrders in pair {seat}."
                    )
            else:
                if initial_stone_buys != 0:
                    raise ValueError(
                        f"{label} recorded InitialStoneBuyOrders despite already meeting TargetStone at AfterClear in pair {seat}."
                    )
            if after_initial["Stone"] >= target_stone:
                if (record["UsedFullWoodClearFallback"] is True
                        or record["UsedAdjacentStockpileFallback"] is True or record["AdjacentStockpilePlaced"] is True
                        or post_stockpile_stone_buys != 0 or stockpile_attempts != 0):
                    raise ValueError(
                        f"{label} recorded stone fallbacks despite already meeting TargetStone at AfterInitialStoneBuys in pair {seat}."
                    )
                if after_initial["Wood"] >= min_wood and wood_buys != 0:
                    raise ValueError(
                        f"{label} recorded WoodBuyOrders despite already meeting TargetStone and MinWood at AfterInitialStoneBuys in pair {seat}."
                    )
                if after_initial["Wood"] < min_wood and wood_buys <= 0:
                    raise ValueError(
                        f"{label} remained below MinWood at AfterInitialStoneBuys without recording WoodBuyOrders in pair {seat}."
                    )
            elif after_initial["Wood"] > 0:
                if record["UsedFullWoodClearFallback"] is False:
                    raise ValueError(
                        f"{label} remained below TargetStone with positive wood at AfterInitialStoneBuys "
                        f"without running UsedFullWoodClearFallback in pair {seat}."
                    )
            else:
                if record["UsedAdjacentStockpileFallback"] is False:
                    raise ValueError(
                        f"{label} remained below TargetStone with zero wood at AfterInitialStoneBuys "
                        f"without entering UsedAdjacentStockpileFallback in pair {seat}."
                    )
            if before_adj["Stone"] >= target_stone:
                if (record["UsedAdjacentStockpileFallback"] is True
                        or record["AdjacentStockpilePlaced"] is True
                        or stockpile_attempts != 0
                        or post_stockpile_stone_buys != 0):
                    raise ValueError(
                        f"{label} recorded adjacent stockpile fallback despite holding "
                        f"{before_adj['Stone']} >= {target_stone} stone at BeforeAdjacentStockpile in pair {seat}."
                    )
            else:
                if record["UsedAdjacentStockpileFallback"] is False:
                    raise ValueError(
                        f"{label} held {before_adj['Stone']} < {target_stone} stone at BeforeAdjacentStockpile "
                        f"without entering UsedAdjacentStockpileFallback in pair {seat}."
                    )
            if stockpile_attempts == 0:
                if before_adj["Wood"] >= min_wood and wood_buys != 0:
                    raise ValueError(
                        f"{label} recorded WoodBuyOrders despite holding {before_adj['Wood']} >= {min_wood} wood "
                        f"at BeforeAdjacentStockpile in pair {seat}."
                    )
                if before_adj["Wood"] < min_wood and wood_buys <= 0:
                    raise ValueError(
                        f"{label} held {before_adj['Wood']} < {min_wood} wood at BeforeAdjacentStockpile "
                        f"without recording WoodBuyOrders in pair {seat}."
                    )
            if wood_buys == 0 and before_quiet["Wood"] < min_wood:
                raise ValueError(
                    f"{label} held {before_quiet['Wood']} < {min_wood} wood at BeforeQuietWait "
                    f"without recording WoodBuyOrders in pair {seat}."
                )
        if record["UsedAdjacentStockpileFallback"] is True and initial_stone_buys <= 0:
            raise ValueError(
                f"{label} ran adjacent stockpile fallback without an initial stone buy pass in pair {seat}."
            )
        pre_fallback_orders = fallback_wood_sells + fallback_wood_stone_buys
        post_fallback_orders = post_stockpile_stone_buys + wood_buys
        expected_post_initial_frames = (pre_fallback_orders + stockpile_attempts + post_fallback_orders) * BUILD_TICKS
        actual_post_initial_frames = before_quiet["Tick"] - after_initial["Tick"]
        if actual_post_initial_frames != expected_post_initial_frames:
            raise ValueError(
                f"{label} trade/fallback window ({actual_post_initial_frames} frames) disagrees with expected "
                f"{expected_post_initial_frames} frames between AfterInitialStoneBuys and BeforeQuietWait in pair {seat}."
            )
        expected_before_adj_tick = after_initial["Tick"] + pre_fallback_orders * BUILD_TICKS
        if before_adj["Tick"] != expected_before_adj_tick:
            raise ValueError(
                f"{label} BeforeAdjacentStockpile frame {before_adj['Tick']} disagrees with expected frame "
                f"{expected_before_adj_tick} after preceding buys/sells in pair {seat}."
            )
        validate_fallback_window(
            record, label, stockpile_orders, stockpile_stages,
            expected_before_adj_tick,
            before_quiet["Tick"] - post_fallback_orders * BUILD_TICKS,
            "preceding buys/sells", "subsequent buys", seat, is_top_up=False,
        )
    else:
        if (clear_wood_sells != 0 or fallback_wood_sells != 0 or fallback_wood_stone_buys != 0
                or wood_buys != 0 or record["UsedFullWoodClearFallback"] is True):
            raise ValueError(f"{label} cannot record wood trade or full-wood-clear fallback orders in pair {seat}.")
        expected_initial_frames = initial_stone_buys * BUILD_TICKS
        actual_initial_frames = after_initial["Tick"] - after_market["Tick"]
        if actual_initial_frames != expected_initial_frames:
            raise ValueError(
                f"{label} pre-AfterClear initial buy window ({actual_initial_frames} frames) disagrees with "
                f"expected {expected_initial_frames} frames in pair {seat}."
            )
        expected_clear_frames = unused_sells * BUILD_TICKS
        actual_clear_frames = after_clear["Tick"] - after_initial["Tick"]
        if actual_clear_frames != expected_clear_frames:
            raise ValueError(
                f"{label} pre-AfterClear buy/clear window ({actual_clear_frames} frames) disagrees with "
                f"expected {expected_clear_frames} frames in pair {seat}."
            )
        if quiet_ran:
            if after_market["Stone"] < target_stone:
                if initial_stone_buys <= 0:
                    raise ValueError(
                        f"{label} remained below TargetStone at AfterMarket without recording InitialStoneBuyOrders in pair {seat}."
                    )
            elif initial_stone_buys != 0:
                raise ValueError(
                    f"{label} recorded InitialStoneBuyOrders despite already meeting TargetStone at AfterMarket in pair {seat}."
                )
            if after_initial["Stone"] >= target_stone:
                if unused_sells != 0 or not same_snapshot_state(after_initial, after_clear):
                    raise ValueError(
                        f"{label} ran unused-good clearing despite already reaching TargetStone at AfterInitialStoneBuys in pair {seat}."
                    )
            if after_clear["Stone"] >= target_stone:
                if (post_clear_stone_buys != 0 or record["UsedAdjacentStockpileFallback"] is True
                        or record["AdjacentStockpilePlaced"] is True or post_stockpile_stone_buys != 0
                        or stockpile_attempts != 0 or not same_snapshot_state(after_clear, before_quiet)):
                    raise ValueError(
                        f"{label} recorded post-AfterClear buys or fallbacks despite already reaching TargetStone at AfterClear in pair {seat}."
                    )
            else:
                if post_clear_stone_buys <= 0:
                    raise ValueError(
                        f"{label} remained below TargetStone at AfterClear without recording PostClearStoneBuyOrders in pair {seat}."
                    )
            if before_adj["Stone"] >= target_stone:
                if (record["UsedAdjacentStockpileFallback"] is True
                        or record["AdjacentStockpilePlaced"] is True
                        or stockpile_attempts != 0
                        or post_stockpile_stone_buys != 0
                        or not same_snapshot_state(before_adj, before_quiet)):
                    raise ValueError(
                        f"{label} recorded adjacent stockpile fallback despite holding "
                        f"{before_adj['Stone']} >= {target_stone} stone at BeforeAdjacentStockpile in pair {seat}."
                    )
            else:
                if record["UsedAdjacentStockpileFallback"] is False:
                    raise ValueError(
                        f"{label} held {before_adj['Stone']} < {target_stone} stone at BeforeAdjacentStockpile "
                        f"without entering UsedAdjacentStockpileFallback in pair {seat}."
                    )
        if record["UsedAdjacentStockpileFallback"] is True and post_clear_stone_buys <= 0:
            raise ValueError(
                f"{label} ran adjacent stockpile fallback without a post-clear stone buy pass in pair {seat}."
            )
        expected_post_clear_frames = (post_clear_stone_buys + stockpile_attempts + post_stockpile_stone_buys) * BUILD_TICKS
        actual_post_clear_frames = before_quiet["Tick"] - after_clear["Tick"]
        if actual_post_clear_frames != expected_post_clear_frames:
            raise ValueError(
                f"{label} post-AfterClear window ({actual_post_clear_frames} frames) disagrees with expected "
                f"{expected_post_clear_frames} frames before BeforeQuietWait in pair {seat}."
            )
        expected_before_adj_tick = after_clear["Tick"] + post_clear_stone_buys * BUILD_TICKS
        if before_adj["Tick"] != expected_before_adj_tick:
            raise ValueError(
                f"{label} BeforeAdjacentStockpile frame {before_adj['Tick']} disagrees with expected frame "
                f"{expected_before_adj_tick} after PostClearStoneBuyOrders in pair {seat}."
            )
        validate_fallback_window(
            record, label, stockpile_orders, stockpile_stages,
            expected_before_adj_tick,
            before_quiet["Tick"] - post_stockpile_stone_buys * BUILD_TICKS,
            "PostClearStoneBuyOrders", "PostStockpileStoneBuyOrders", seat, is_top_up=True,
        )


def collect_supply_phase_evidence(supply_placements, market_order, raw_supply, raw_top_up, seat):
    phases = {
        "supply": SupplyPhaseEvidence(stages=[], stockpile_orders=[]),
        "top_up": SupplyPhaseEvidence(stages=[], stockpile_orders=[]),
    }
    seen_top_up_placement = False
    for role, p in supply_placements:
        item_stage = stage_from_placement(role, f"supply placement {role}", p)
        start_clock, end_p_clock = item_stage.start_clock, item_stage.end_clock
        f_start, f_end = item_stage.start_tick, item_stage.end_tick
        in_supply = (
            isinstance(raw_supply, dict)
            and raw_supply["Before"]["Clock"] <= start_clock
            and end_p_clock <= raw_supply["After"]["Clock"]
            and raw_supply["Before"]["Tick"] <= f_start
            and f_end <= raw_supply["After"]["Tick"]
        )
        in_top_up = (
            isinstance(raw_top_up, dict)
            and raw_top_up["Before"]["Clock"] <= start_clock
            and end_p_clock <= raw_top_up["After"]["Clock"]
            and raw_top_up["Before"]["Tick"] <= f_start
            and f_end <= raw_top_up["After"]["Tick"]
        )
        if in_supply:
            if seen_top_up_placement:
                raise ValueError(
                    f"Seat {seat} supply placement {role} cannot appear after a stone top-up placement."
                )
            phase_name, phase_record = "supply", raw_supply
        elif in_top_up:
            seen_top_up_placement = True
            phase_name, phase_record = "top_up", raw_top_up
        else:
            raise ValueError(
                f"Seat {seat} supply placement {role} (clocks {start_clock}..{end_p_clock}, frames {f_start}..{f_end}) "
                f"falls outside supply/top-up windows."
            )
        if role == "supply":
            require_precedes(
                f"supply placement {role}", end_p_clock,
                f"{phase_name} AfterMarket", phase_record["AfterMarket"]["Clock"], seat,
                earlier_end_tick=f_end, later_start_tick=phase_record["AfterMarket"]["Tick"],
            )
            phases[phase_name].market_order = p
        if role.startswith("supply-stockpile"):
            require_precedes(
                f"{phase_name} AfterClear", phase_record["AfterClear"]["Clock"],
                f"supply placement {role}", start_clock, seat,
                earlier_end_tick=phase_record["AfterClear"]["Tick"], later_start_tick=f_start,
            )
            require_precedes(
                f"supply placement {role}", end_p_clock,
                f"{phase_name} BeforeQuietWait", phase_record["BeforeQuietWait"]["Clock"], seat,
                earlier_end_tick=f_end, later_start_tick=phase_record["BeforeQuietWait"]["Tick"],
            )
            phases[phase_name].stockpile_orders.append(p)
        phases[phase_name].stages.append(item_stage)

    for phase_name, ev in phases.items():
        seen_stockpile = False
        prev_item = None
        for item in ev.stages:
            if item.key == "supply" and seen_stockpile:
                raise ValueError(
                    f"Seat {seat} market placement {item.key} cannot follow stockpile fallback in {phase_name}."
                )
            if item.key.startswith("supply-stockpile"):
                seen_stockpile = True
            if prev_item is not None:
                require_stage_precedes(prev_item, item, seat)
            prev_item = item

    if market_order is not None and not is_submitted(market_order):
        if raw_top_up is not None and raw_top_up["MarketRequired"] is True and raw_top_up["MarketPlaced"] is False:
            phases["top_up"].market_order = market_order
        elif raw_supply is not None:
            phases["supply"].market_order = market_order
        else:
            phases["top_up"].market_order = market_order
    return phases


def validate_supply_phase_evidence(record, label, evidence, seat_buildings, seat, *, is_top_up):
    trade_orders = sum(record[key] for key in SUPPLY_ORDER_FIELDS)
    market_items = [item for item in evidence.stages if item.key == "supply"]
    stockpile_stages = [item for item in evidence.stages if item.key.startswith("supply-stockpile")]
    market_frames = validate_supply_market_evidence(
        record, label, market_items, evidence.market_order, len(evidence.stockpile_orders),
        trade_orders, seat_buildings, seat, is_top_up=is_top_up,
    )
    validate_supply_fallback_evidence(record, label, evidence.stockpile_orders, seat)
    quiet_ran = supply_requires_quiet_wait(record, is_top_up=is_top_up)
    validate_supply_sub_windows(
        record, label, market_frames, evidence.stockpile_orders, stockpile_stages, seat,
        is_top_up=is_top_up, quiet_ran=quiet_ran,
    )
    validate_quiet_wait_samples(
        record["QuietSamples"], record["BeforeQuietWait"], record["After"],
        record["QuietAfterSupply"], label, seat, quiet_ran=quiet_ran,
    )


def supply_funded_for(supply, kind, end_tick=None, end_clock=None, *, verify_quiet=True):
    if supply_record_error(supply, "Supply", end_tick=end_tick, end_clock=end_clock) is not None:
        return False
    if supply["MarketRequired"] is True and supply["MarketPlaced"] is False:
        return False
    if supply["QuietAfterSupply"] is not True:
        return False
    if verify_quiet:
        quiet_ran = supply_requires_quiet_wait(supply, is_top_up=False)
        try:
            validate_quiet_wait_samples(
                supply["QuietSamples"], supply["BeforeQuietWait"], supply["After"],
                True, "Supply", None, quiet_ran=quiet_ran,
            )
        except ValueError:
            return False
    after = supply["After"]
    if kind == "tower":
        target_stone = supply["TargetStone"]
        min_wood = supply["MinWood"]
        return (
            supply["Funded"] is True
            and supply["FundedStone"] is True
            and supply["FundedWood"] is True
            and target_stone >= TARGET_STONE
            and after["Stone"] >= target_stone
            and min_wood >= MIN_WOOD
            and after["Wood"] >= min_wood
        )
    if kind == "hovel":
        min_wood = supply["MinWood"]
        return (
            supply["FundedWood"] is True
            and min_wood >= MIN_WOOD
            and after["Wood"] >= min_wood
        )
    return False


def is_submitted(placement):
    return isinstance(placement, dict) and placement.get("Submitted") is True


def ordinary_pre_order_error(placement, end_tick=None, end_clock=None):
    if not is_submitted(placement):
        return "placement was not submitted"
    request_tick = placement.get("RequestTick")
    if not (is_int(request_tick) and request_tick >= BUILD_TICKS):
        return f"has missing or out-of-bounds RequestTick {request_tick!r}"
    frame_start, frame_end = request_tick - BUILD_TICKS, request_tick + BUILD_TICKS
    if end_tick is not None and frame_end > end_tick:
        return f"frame window [{frame_start}..{frame_end}] (RequestTick={request_tick}) exceeds pair bounds [0..{end_tick}]"
    pad = placement.get("Pad")
    if not (isinstance(pad, dict) and is_int(pad.get("Blocked")) and is_int(pad.get("Elevation"))):
        return "is missing valid Pad telemetry"
    if pad["Blocked"] != 0:
        return "pad is blocked"
    idle = placement.get("IdleBefore")
    before = placement.get("Before")
    after = placement.get("After")
    if idle is None or before is None or after is None:
        return "is missing a complete completion snapshot (IdleBefore/Before/After)"
    if not (valid_stock(idle) and valid_stock(before) and valid_stock(after)):
        return "has incomplete IdleBefore/Before/After stock snapshot"
    if idle["Tick"] != frame_start or before["Tick"] != request_tick or after["Tick"] != frame_end:
        return (
            f"snapshot ticks [{idle['Tick']}, {before['Tick']}, {after['Tick']}] "
            f"disagree with frame window [{frame_start}, {request_tick}, {frame_end}]"
        )
    if end_clock is not None and after["Clock"] > end_clock:
        return f"After clock {after['Clock']} exceeds pair end clock {end_clock}"
    if not (idle["Clock"] <= before["Clock"] <= after["Clock"]):
        return "has out-of-order IdleBefore/Before/After clocks"
    if before["Clock"] <= idle["Clock"]:
        return "pre-order idle clock did not advance"
    if debit(placement, "IdleBefore", "Before") != (0, 0, 0) or not stockpile_unchanged(idle, before):
        return "had unstable resources during pre-order idle window"
    return None


def completed_placement_window(placement, end_tick=None, end_clock=None):
    return (
        ordinary_pre_order_error(placement, end_tick=end_tick, end_clock=end_clock) is None
        and placement["After"]["Clock"] >= placement["Before"]["Clock"] + MIN_PLACEMENT_CLOCK_ADVANCE
    )


def validate_top_up(raw_top_up, near_tower, forward_hovel, forward_tower, control_cost, end_tick, end_clock, seat):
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
    validate_supply_record(raw_top_up, "Stone top-up", end_tick, end_clock, seat, is_top_up=True)
    top_before = raw_top_up["Before"]
    top_after = raw_top_up["After"]
    near_after = near_tower.get("After") if is_submitted(near_tower) else None
    if not valid_stock(near_after):
        raise ValueError(f"Recorded stone top-up is missing a valid near-home tower snapshot in pair {seat}.")
    if top_before["Stone"] != near_after["Stone"]:
        raise ValueError(
            f"Stone top-up starting stone {top_before['Stone']} disagrees with post-control stone {near_after['Stone']} in pair {seat}."
        )
    top_up_stage = stage_from_supply("tower-top-up", "stone top-up", raw_top_up)
    near_tower_stage = stage_from_placement("near-tower", "near-home tower control", near_tower)
    require_stage_precedes(near_tower_stage, top_up_stage, seat)
    if fwd_hovel_submitted:
        require_stage_precedes(top_up_stage, stage_from_placement("forward-hovel", "forward hovel", forward_hovel), seat)
    if fwd_tower_submitted:
        if not (raw_top_up.get("Funded") is True
                and raw_top_up.get("FundedStone") is True
                and raw_top_up.get("QuietAfterSupply") is True
                and is_int(raw_top_up.get("TargetStone")) and raw_top_up["TargetStone"] >= control_cost[2]
                and raw_top_up["StoneBuyOrders"] > 0
                and top_before["Stone"] < control_cost[2]
                and top_after["Stone"] > top_before["Stone"]
                and top_after["Clock"] > top_before["Clock"]
                and top_after["Tick"] > top_before["Tick"]
                and top_after["Stone"] >= raw_top_up["TargetStone"]
                and top_after["Stone"] >= control_cost[2]):
            raise ValueError(f"Forward tower was submitted without a valid funded stone top-up transition in pair {seat}.")
        require_stage_precedes(top_up_stage, stage_from_placement("forward-tower", "forward tower", forward_tower), seat)


def paid(placement, seat=None, kind=None, expected_point=None, expected_elevation=None,
         end_tick=None, end_clock=None):
    if not completed_placement_window(placement, end_tick=end_tick, end_clock=end_clock):
        return False
    pad = placement["Pad"]
    before = placement["Before"]
    after = placement["After"]
    building = placement.get("Building")
    requested = placement.get("Requested")
    if not (valid_point(requested) and valid_troops(placement.get("TroopsWithin12")) and building is not None):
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
        gate_code = forward.get("GateCode")
        pad = forward.get("Pad")
        if gate_code == "elevation_mismatch" or (
            isinstance(pad, dict) and is_int(pad.get("Elevation"))
            and pad["Elevation"] != control["Pad"]["Elevation"]
        ):
            return "inconclusive: pad elevation differs from control"
        if gate_code == "insufficient_resources":
            return "inconclusive: fewer resources than the matched near-home cost"
        return "inconclusive: pad was blocked or resource reading was unstable"
    request_tick = forward.get("RequestTick")
    if not (is_int(request_tick) and request_tick >= BUILD_TICKS) or (
        end_tick is not None and request_tick + BUILD_TICKS > end_tick
    ):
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
    if not completed_placement_window(forward, end_tick=end_tick, end_clock=end_clock):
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
    if not isinstance(supply, dict):
        return None
    before = supply.get("Before") or {}
    after_market = supply.get("AfterMarket") or {}
    after_clear = supply.get("AfterClear") or {}
    after_initial = supply.get("AfterInitialStoneBuys")
    after_full_clear = supply.get("AfterFullWoodClear")
    before_adj = supply.get("BeforeAdjacentStockpile")
    before_quiet = supply.get("BeforeQuietWait") or {}
    after = supply.get("After") or {}
    return {
        "targetStone": supply.get("TargetStone"),
        "minWood": supply.get("MinWood"),
        "marketRequired": supply["MarketRequired"] if isinstance(supply.get("MarketRequired"), bool) else None,
        "marketPlaced": supply["MarketPlaced"] if isinstance(supply.get("MarketPlaced"), bool) else None,
        "fundedStone": supply.get("FundedStone") is True,
        "fundedWood": supply.get("FundedWood") is True,
        "funded": supply.get("Funded") is True,
        "quietAfterSupply": supply.get("QuietAfterSupply") is True,
        "usedFullWoodClearFallback": supply.get("UsedFullWoodClearFallback") is True,
        "usedAdjacentStockpileFallback": supply.get("UsedAdjacentStockpileFallback") is True,
        "adjacentStockpilePlaced": supply.get("AdjacentStockpilePlaced") is True,
        "unusedSellOrders": supply.get("UnusedSellOrders", 0),
        "woodSellOrders": supply.get("WoodSellOrders", 0),
        "clearWoodSellOrders": supply.get("ClearWoodSellOrders", 0),
        "fallbackWoodSellOrders": supply.get("FallbackWoodSellOrders", 0),
        "stoneBuyOrders": supply.get("StoneBuyOrders", 0),
        "initialStoneBuyOrders": supply.get("InitialStoneBuyOrders", 0),
        "postClearStoneBuyOrders": supply.get("PostClearStoneBuyOrders", 0),
        "fallbackWoodStoneBuyOrders": supply.get("FallbackWoodStoneBuyOrders", 0),
        "postStockpileStoneBuyOrders": supply.get("PostStockpileStoneBuyOrders", 0),
        "woodBuyOrders": supply.get("WoodBuyOrders", 0),
        "quietWindows": max(0, len(supply.get("QuietSamples") or []) - 1),
        "clearedGoods": supply.get("ClearedGoods") or {},
        "stalledGoods": supply.get("StalledGoods") or [],
        "clockBefore": before.get("Clock"),
        "clockAfterMarket": after_market.get("Clock"),
        "clockAfterClear": after_clear.get("Clock"),
        "clockAfterInitialStoneBuys": after_initial.get("Clock") if isinstance(after_initial, dict) else None,
        "clockAfterFullWoodClear": after_full_clear.get("Clock") if isinstance(after_full_clear, dict) else None,
        "clockBeforeAdjacentStockpile": before_adj.get("Clock") if isinstance(before_adj, dict) else None,
        "clockBeforeQuietWait": before_quiet.get("Clock"),
        "clockAfter": after.get("Clock"),
        "tickBefore": before.get("Tick"),
        "tickAfterMarket": after_market.get("Tick"),
        "tickAfterClear": after_clear.get("Tick"),
        "tickAfterInitialStoneBuys": after_initial.get("Tick") if isinstance(after_initial, dict) else None,
        "tickAfterFullWoodClear": after_full_clear.get("Tick") if isinstance(after_full_clear, dict) else None,
        "tickBeforeAdjacentStockpile": before_adj.get("Tick") if isinstance(before_adj, dict) else None,
        "tickBeforeQuietWait": before_quiet.get("Tick"),
        "tickAfter": after.get("Tick"),
        "stoneBefore": before.get("Stone"),
        "stoneAfter": after.get("Stone"),
        "woodBefore": before.get("Wood"),
        "woodAfter": after.get("Wood"),
        "goldBefore": before.get("Gold"),
        "goldAfter": after.get("Gold"),
        "gotMarket": after["GotMarket"] if isinstance(after.get("GotMarket"), bool) else None,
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
        "gateCode": placement.get("GateCode"),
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


def observed_route(route, orchard, granary, min_tick=None, end_tick=None, trace_start_tick=None):
    if not (isinstance(route, dict) and route.get("Completed") is True
            and is_int(route.get("Serial")) and route["Serial"] > 0 and orchard and granary):
        return False
    samples = route.get("Samples")
    if not (isinstance(samples, list) and len(samples) >= 3
            and all(isinstance(s, list) and len(s) == 3 and all(is_int(v) for v in s) for s in samples)):
        return False
    if samples[0][0] <= 0:
        return False
    if any(b[0] - a[0] < ROUTE_STEP_TICKS or (b[0] - a[0]) % ROUTE_STEP_TICKS != 0
           for a, b in zip(samples, samples[1:])):
        return False
    if samples[-1][0] - samples[0][0] > ROUTE_BUDGET_TICKS - ROUTE_STEP_TICKS:
        return False
    if trace_start_tick is not None:
        if any((s[0] - trace_start_tick) % ROUTE_STEP_TICKS != 0 for s in samples):
            return False
        expected_min = trace_start_tick + ROUTE_STEP_TICKS
        if min_tick is None or expected_min > min_tick:
            min_tick = expected_min
        expected_max = trace_start_tick + ROUTE_BUDGET_TICKS
        if end_tick is None or expected_max < end_tick:
            end_tick = expected_max
    if min_tick is not None and samples[0][0] < min_tick:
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
        if not isinstance(row.get("quietStock"), bool):
            raise ValueError(f"Seat {seat} report must have boolean quietStock.")
        if not isinstance(row.get("placements"), list):
            raise ValueError(f"Seat {seat} report is missing placements list.")
        raw_route = row.get("route")
        if raw_route is not None:
            if not isinstance(raw_route, dict) or not isinstance(raw_route.get("Completed"), bool):
                raise ValueError(f"Seat {seat} report route must be an object with boolean Completed.")
            if raw_route.get("Samples") is not None and not isinstance(raw_route.get("Samples"), list):
                raise ValueError(f"Seat {seat} report route Samples must be a list.")
        actor_buildings = row.get("buildings")
        twin_buildings = twin.get("buildings")
        if not isinstance(actor_buildings, list) or not isinstance(twin_buildings, list):
            raise ValueError(f"Missing final building list in pair {seat}.")
        actor_snapshots = Counter(building_snapshot(b) for b in actor_buildings)
        twin_snapshots = Counter(building_snapshot(b) for b in twin_buildings)
        actor_identities = Counter(building_identity(b) for b in actor_buildings)
        twin_identities = Counter(building_identity(b) for b in twin_buildings)
        orders = {}
        supply_placements = []
        for p in row["placements"]:
            if not isinstance(p, dict) or not isinstance(p.get("Role"), str) or not p["Role"]:
                raise ValueError(f"Invalid placement entry in pair {seat}.")
            role = p["Role"]
            if not is_known_role(role):
                raise ValueError(f"Seat {seat} placement has unrecognized role {role!r}.")
            if role in orders:
                raise ValueError(f"Duplicate placement role {role!r} in pair {seat}.")
            orders[role] = p
            if p.get("Seat") != seat:
                raise ValueError(f"Seat {seat} placement {role} seat {p.get('Seat')} does not match acting seat.")
            if p.get("GateCode") is not None and not isinstance(p.get("GateCode"), str):
                raise ValueError(f"Seat {seat} placement {role} GateCode must be a string when present.")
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
                    if snap["Tick"] < 0 or snap["Tick"] > end_tick:
                        raise ValueError(
                            f"Seat {seat} placement {role} {snap_name} tick {snap['Tick']} exceeds pair finalTick {end_tick}."
                        )
            requested = p.get("Requested")
            if submitted:
                if p.get("GateCode") is not None:
                    raise ValueError(f"Seat {seat} submitted placement {role} cannot carry a GateCode.")
                req_tick = p.get("RequestTick")
                if not (is_int(req_tick) and req_tick > 0):
                    raise ValueError(
                        f"Seat {seat} submitted placement {role} has missing or out-of-bounds RequestTick {req_tick!r} (finalTick={end_tick})."
                    )
                frame_start, frame_end = placement_frame_interval(role, req_tick)
                if frame_start < 0 or frame_end > end_tick:
                    raise ValueError(
                        f"Seat {seat} submitted placement {role} frame window [{frame_start}..{frame_end}] "
                        f"(RequestTick={req_tick}) exceeds pair bounds [0..{end_tick}]."
                    )
                if not isinstance(p.get("Observed"), list):
                    raise ValueError(f"Seat {seat} submitted placement {role} is missing its Observed list.")
                if not valid_point(requested):
                    raise ValueError(f"Seat {seat} submitted placement {role} is missing valid Requested coordinates.")
                if not valid_troops(p.get("TroopsWithin12")):
                    raise ValueError(f"Seat {seat} submitted placement {role} is missing valid TroopsWithin12 telemetry.")
                pad = p.get("Pad")
                if not (isinstance(pad, dict) and is_int(pad.get("Blocked")) and is_int(pad.get("Elevation"))):
                    raise ValueError(f"Seat {seat} submitted placement {role} is missing valid Pad telemetry.")
                if pad["Blocked"] != 0:
                    raise ValueError(f"Seat {seat} submitted placement {role} pad is blocked.")
                if role.startswith("supply-stockpile"):
                    if idle_snap is not None:
                        raise ValueError(
                            f"Seat {seat} submitted fallback {role} must not carry an IdleBefore snapshot."
                        )
                    if before_snap is None or after_snap is None:
                        raise ValueError(
                            f"Seat {seat} submitted placement {role} is missing a complete completion snapshot (Before/After)."
                        )
                    if before_snap["Tick"] != frame_start or after_snap["Tick"] != frame_end:
                        raise ValueError(
                            f"Seat {seat} submitted fallback {role} snapshot ticks [{before_snap['Tick']}..{after_snap['Tick']}] "
                            f"disagree with frame window [{frame_start}..{frame_end}]."
                        )
                    if before_snap["Clock"] > after_snap["Clock"]:
                        raise ValueError(
                            f"Seat {seat} submitted placement {role} has completion clock before order clock."
                        )
                else:
                    pre_err = ordinary_pre_order_error(p, end_tick=end_tick, end_clock=end_clock)
                    if pre_err is not None:
                        raise ValueError(f"Seat {seat} submitted placement {role} {pre_err}.")
                if role == "supply" or role.startswith("supply-stockpile"):
                    supply_placements.append((role, p))
            else:
                gate_code = p.get("GateCode")
                gate_reason = p.get("GateReason")
                if gate_code not in VALID_GATE_CODES:
                    raise ValueError(
                        f"Seat {seat} unsubmitted placement {role} must carry a valid structured GateCode."
                    )
                if not isinstance(gate_reason, str) or not gate_reason.strip():
                    raise ValueError(
                        f"Seat {seat} unsubmitted placement {role} must carry a non-empty GateReason."
                    )
                if after_snap is not None or building is not None:
                    raise ValueError(
                        f"Seat {seat} unsubmitted placement {role} cannot record After snapshot or Building."
                    )
                if isinstance(p.get("Observed"), list) and len(p["Observed"]) > 0:
                    raise ValueError(
                        f"Seat {seat} unsubmitted placement {role} cannot record observed structures."
                    )
                if idle_snap is not None and before_snap is not None:
                    if idle_snap["Clock"] > before_snap["Clock"] or idle_snap["Tick"] > before_snap["Tick"]:
                        raise ValueError(
                            f"Seat {seat} unsubmitted placement {role} has out-of-order IdleBefore/Before clocks."
                        )
            if role in pads:
                expected_pad = pads[role]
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
            footprint = p.get("Footprint")
            if building is None and footprint not in (None, []):
                raise ValueError(f"Seat {seat} placement {role} has contradictory Footprint without a Building.")
            if building is not None:
                building_snapshot(building)
                identity = building_identity(building)
                if valid_point(requested) and chebyshev([building["X"], building["Y"]], requested) > PLACEMENT_ORIGIN_TOLERANCE:
                    raise ValueError(
                        f"Seat {seat} placement {role} building origin {[building['X'], building['Y']]} exceeds placement pad tolerance."
                    )
                if not isinstance(footprint, list):
                    raise ValueError(
                        f"Seat {seat} placement {role} is missing its Footprint list for a placed Building."
                    )
                if len(footprint) > 0 and not footprint_matches_pad(footprint, requested, building):
                    raise ValueError(
                        f"Seat {seat} placement {role} Footprint does not match requested pad {requested}."
                    )
                if twin_identities[identity] == 0:
                    raise ValueError(f"Seat {seat} placement {role} missing on the other replica.")
                if actor_identities[identity] == 0:
                    raise ValueError(f"Seat {seat} placement {role} missing from actor final building list.")
            observed_list = p.get("Observed") if isinstance(p.get("Observed"), list) else []
            for observed in observed_list:
                building_snapshot(observed)
                identity = building_identity(observed)
                if valid_point(requested) and chebyshev([observed["X"], observed["Y"]], requested) > PLACEMENT_ORIGIN_TOLERANCE:
                    raise ValueError(
                        f"Seat {seat} observed structure in {role} at {[observed['X'], observed['Y']]} exceeds placement pad tolerance."
                    )
                if twin_identities[identity] == 0:
                    raise ValueError(f"Seat {seat} observed structure in {role} missing on the other replica.")
                if actor_identities[identity] == 0:
                    raise ValueError(f"Seat {seat} observed structure in {role} missing from actor final building list.")
            if building is not None and not (
                len(observed_list) == 1 and building_identity(observed_list[0]) == building_identity(building)
            ):
                raise ValueError(
                    f"Seat {seat} placement {role} Building does not match its Observed readback."
                )
        if actor_snapshots != twin_snapshots:
            raise ValueError(f"Final building snapshots disagree between replicas in pair {seat}.")

        for required_measured in MEASURED_ROLES:
            if required_measured not in orders:
                raise ValueError(
                    f"Seat {seat} report is missing required placement record for {required_measured}."
                )

        raw_supply = row.get("supply")
        raw_top_up = row.get("towerTopUp")
        if raw_supply is not None:
            validate_supply_record(raw_supply, "Supply", end_tick, end_clock, seat, is_top_up=False)
        if raw_top_up is not None:
            validate_supply_record(raw_top_up, "Stone top-up", end_tick, end_clock, seat, is_top_up=True)

        # Bucket and validate supply/top-up phase market, fallback, sub-window, and quiet evidence
        # before applying downstream funding and quietStock gates.
        market_order = orders.get("supply")
        phase_evidence = {
            "supply": SupplyPhaseEvidence(stages=[], stockpile_orders=[]),
            "top_up": SupplyPhaseEvidence(stages=[], stockpile_orders=[]),
        }
        if raw_supply is not None or raw_top_up is not None:
            phase_evidence = collect_supply_phase_evidence(
                supply_placements, market_order, raw_supply, raw_top_up, seat,
            )
            if raw_supply is not None:
                validate_supply_phase_evidence(
                    raw_supply, "Supply", phase_evidence["supply"], twin_buildings, seat, is_top_up=False,
                )
            if raw_top_up is not None:
                validate_supply_phase_evidence(
                    raw_top_up, "Stone top-up", phase_evidence["top_up"], twin_buildings, seat, is_top_up=True,
                )

        if "initialQuietSamples" in row or "startingStock" in row:
            start_stock = row.get("startingStock")
            init_samples = row.get("initialQuietSamples")
            if not valid_stock(start_stock):
                raise ValueError(f"Seat {seat} report has incomplete startingStock snapshot.")
            if not isinstance(init_samples, list) or len(init_samples) < 2:
                raise ValueError(f"Seat {seat} report is missing valid initialQuietSamples.")
            init_end = raw_supply["Before"] if raw_supply is not None else init_samples[-1]
            if not valid_stock(init_end) or init_end["Tick"] > end_tick or init_end["Clock"] > end_clock:
                raise ValueError(f"Seat {seat} initial quiet-stock wait exceeds pair bounds.")
            validate_quiet_wait_samples(
                init_samples, start_stock, init_end, raw_supply is not None,
                "Initial quiet-stock wait", seat, quiet_ran=True,
            )

        # Reconcile every recorded stock/HUD snapshot sharing a simulation frame across the seat report.
        seat_snapshots = []
        if "startingStock" in row:
            seat_snapshots.append(("startingStock", row["startingStock"]))
        if "initialQuietSamples" in row:
            for idx, sample in enumerate(row["initialQuietSamples"]):
                seat_snapshots.append((f"initialQuietSamples[{idx}]", sample))
        for phase_label, record, stage_keys in (
            ("Supply", raw_supply, SUPPLY_STAGE_KEYS),
            ("Stone top-up", raw_top_up, TOP_UP_STAGE_KEYS),
        ):
            if record is not None:
                for stage_name in stage_keys:
                    seat_snapshots.append((f"{phase_label} {stage_name}", record[stage_name]))
                if record.get("AfterFullWoodClear") is not None:
                    seat_snapshots.append((f"{phase_label} AfterFullWoodClear", record["AfterFullWoodClear"]))
                for idx, sample in enumerate(record["QuietSamples"]):
                    seat_snapshots.append((f"{phase_label} QuietSamples[{idx}]", sample))
        for p in row["placements"]:
            role = p["Role"]
            for snap_name in ("IdleBefore", "Before", "After"):
                if p.get(snap_name) is not None:
                    seat_snapshots.append((f"placement {role} {snap_name}", p[snap_name]))
        reconcile_same_frame_snapshots(seat_snapshots, seat)

        supply_stage = stage_from_supply("supply", "supply", raw_supply) if raw_supply is not None else None
        near_tower_cost = None
        for name in PLACEMENT_TYPES:
            control = orders.get(f"near-{name}")
            forward = orders.get(f"forward-{name}")
            control_pad = pads[f"near-{name}"]
            forward_pad = pads[f"forward-{name}"]
            if (is_submitted(control) or is_submitted(forward)) and not supply_funded_for(
                raw_supply, name, end_tick=end_tick, end_clock=end_clock, verify_quiet=False,
            ):
                resource_word = "stone" if name == "tower" else "wood"
                raise ValueError(f"{name.capitalize()} placement was submitted without funded native {resource_word} supply in pair {seat}.")
            if is_submitted(control):
                ctrl_stage = stage_from_placement(f"near-{name}", f"near-home {name} control", control)
                require_stage_precedes(supply_stage, ctrl_stage, seat)
                ctrl_idle = control["IdleBefore"]
                ctrl_before = control["Before"]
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
                if forward_pad["elevation"] != control_pad["elevation"]:
                    raise ValueError(
                        f"Forward {name} was submitted with surveyed elevation {forward_pad['elevation']} "
                        f"differing from near-home {name} control elevation {control_pad['elevation']} in pair {seat}."
                    )
                require_stage_precedes(
                    stage_from_placement(f"near-{name}", f"near-home {name} control", control),
                    stage_from_placement(f"forward-{name}", f"forward {name}", forward),
                    seat,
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
        route_granary = orders.get("route-granary")
        route_orchard = orders.get("route-orchard")

        validate_top_up(raw_top_up, near_tower, fwd_hovel, fwd_tower,
                        near_tower_cost, end_tick, end_clock, seat)

        # Reconcile overall quietStock gate against recorded supply/top-up states and submitted orders.
        if row["quietStock"] is True:
            if raw_supply is None or raw_supply["QuietAfterSupply"] is not True:
                raise ValueError(
                    f"Seat {seat} report has quietStock=true without a quiet supply phase."
                )
            if raw_top_up is not None and raw_top_up["QuietAfterSupply"] is not True:
                raise ValueError(
                    f"Seat {seat} report has quietStock=true after a non-quiet stone top-up."
                )
        else:
            supply_was_quiet = raw_supply is not None and raw_supply["QuietAfterSupply"] is True
            top_up_unstable = raw_top_up is not None and raw_top_up["QuietAfterSupply"] is False
            if supply_was_quiet and not top_up_unstable:
                raise ValueError(
                    f"Seat {seat} report has quietStock=false despite quiet supply and no non-quiet top-up."
                )
            for forbidden_role in ("forward-hovel", "forward-tower", "route-granary", "route-orchard"):
                if is_submitted(orders.get(forbidden_role)):
                    raise ValueError(
                        f"Seat {seat} {forbidden_role} cannot be submitted when quietStock is false."
                    )
            if not supply_was_quiet:
                for forbidden_role in ("near-hovel", "near-tower"):
                    if is_submitted(orders.get(forbidden_role)):
                        raise ValueError(
                            f"Seat {seat} {forbidden_role} cannot be submitted when initial/supply stocks were not quiet."
                        )
                if raw_top_up is not None:
                    raise ValueError(
                        f"Seat {seat} stone top-up cannot run when initial/supply stocks were not quiet."
                    )

        if is_submitted(fwd_tower):
            if not is_submitted(fwd_hovel):
                raise ValueError(f"Forward tower requires an earlier submitted forward hovel in pair {seat}.")
            if not completed_placement_window(fwd_hovel, end_tick=end_tick, end_clock=end_clock):
                raise ValueError(f"Forward hovel is missing a valid completion snapshot before forward tower in pair {seat}.")

        # Enforce non-overlapping clock and frame chronology across every stage that actually ran.
        active_stages = []
        if supply_stage is not None:
            active_stages.append(supply_stage)
        for stage_key, stage_label, stage_order in (
            ("near-hovel", "near-home hovel control", near_hovel),
            ("near-tower", "near-home tower control", near_tower),
        ):
            if is_submitted(stage_order):
                active_stages.append(stage_from_placement(stage_key, stage_label, stage_order))
        if raw_top_up is not None:
            active_stages.append(stage_from_supply("tower-top-up", "stone top-up", raw_top_up))
        for stage_key, stage_label, stage_order in (
            ("forward-hovel", "forward hovel", fwd_hovel),
            ("forward-tower", "forward tower", fwd_tower),
            ("route-granary", "route granary", route_granary),
            ("route-orchard", "route orchard", route_orchard),
        ):
            if is_submitted(stage_order):
                active_stages.append(stage_from_placement(stage_key, stage_label, stage_order))
        prev_stage = None
        last_tick_stage = None
        for curr_stage in active_stages:
            if prev_stage is not None:
                require_stage_precedes(prev_stage, curr_stage, seat)
            if curr_stage.request_tick is not None:
                if last_tick_stage is not None and last_tick_stage is not prev_stage:
                    require_stage_precedes(last_tick_stage, curr_stage, seat)
                last_tick_stage = curr_stage
            prev_stage = curr_stage

        # Reject orphan supply placements when neither supply nor top-up ran, and enforce cross-stage ordering.
        if raw_supply is None and raw_top_up is None:
            if supply_placements:
                role, p = supply_placements[0]
                item_stage = stage_from_placement(role, f"supply placement {role}", p)
                raise ValueError(
                    f"Seat {seat} supply placement {role} (clocks {item_stage.start_clock}..{item_stage.end_clock}, "
                    f"frames {item_stage.start_tick}..{item_stage.end_tick}) falls outside supply/top-up windows."
                )
            if market_order is not None:
                raise ValueError(f"Seat {seat} logged a supply market placement without a supply or top-up record.")

        post_supply_stage = next((s for s in active_stages if s.request_tick is not None), None)
        post_top_up_stage = next(
            (s for s in active_stages if s.key in POST_TOP_UP_STAGE_KEYS),
            None,
        )
        near_tower_stage = next((s for s in active_stages if s.key == "near-tower"), None)
        for phase_name, ev in phase_evidence.items():
            for item in ev.stages:
                if phase_name == "supply" and post_supply_stage is not None:
                    require_stage_precedes(item, post_supply_stage, seat)
                if phase_name == "top_up":
                    if near_tower_stage is not None:
                        require_stage_precedes(near_tower_stage, item, seat)
                    if post_top_up_stage is not None:
                        require_stage_precedes(item, post_top_up_stage, seat)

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
        if row["quietStock"] is False:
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
            if not supply_funded_for(raw_supply, name, end_tick=end_tick, end_clock=end_clock, verify_quiet=False):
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
        route = raw_route
        route_ready = (
            is_submitted(route_granary)
            and is_submitted(route_orchard)
            and completed_placement_window(route_granary, end_tick=end_tick, end_clock=end_clock)
            and completed_placement_window(route_orchard, end_tick=end_tick, end_clock=end_clock)
            and route_granary.get("Building") is not None
            and route_orchard.get("Building") is not None
            and footprint_matches_pad(
                route_granary.get("Footprint"), route_granary.get("Requested"), route_granary["Building"]
            )
            and footprint_matches_pad(
                route_orchard.get("Footprint"), route_orchard.get("Requested"), route_orchard["Building"]
            )
        )
        orchard = route_orchard.get("Building") if route_ready else None
        granary = route_granary.get("Building") if route_ready else None
        trace_start_tick = (
            max(route_granary["RequestTick"], route_orchard["RequestTick"]) + BUILD_TICKS
            if route_ready
            else None
        )
        summary = {
            "seat": seat,
            "supply": supply,
            "controls": controls,
            "forward": findings,
            "forwardDetails": forward_details,
            "workerRoute": observed_route(
                route, orchard, granary, end_tick=end_tick, trace_start_tick=trace_start_tick
            ),
            "workerSerial": route.get("Serial") if route else None,
            "routeSamples": len(route.get("Samples") or []) if route else 0,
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
