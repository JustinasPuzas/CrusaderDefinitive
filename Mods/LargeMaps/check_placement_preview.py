"""Compare managed cursor inputs and native footprint readback in the private map engine."""
import argparse
import csv
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

from probe import compile_engine, wide_environment
from Shared.game import GAME_NAME, NATIVE_SHA256, find_game

TERRAIN_FIELDS = (
    ("height", "height"),
    ("groundHeight", "ground_height"),
    ("logic", "logic"),
    ("logic2", "logic2"),
    ("wall", "wall"),
    ("organism", "organism"),
)
COMPARISON_WIDTHS = (800, 1600, 3200)
STOCK_CONTROL_PHASES = ("write", "stockpile-valid", "stockpile-occupied")
WIDTH_PHASES = ("write", "stockpile-valid", "stockpile-occupied", "placement")


def sha(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()


def validate_game_data(game):
    data = Path(game).resolve() / (GAME_NAME + "_Data")
    dll = data / "Plugins/x86_64/CrusaderDE.dll"
    if not dll.is_file():
        raise FileNotFoundError(f"Native DLL not found: {dll}")
    native = sha(dll)
    if native != NATIVE_SHA256:
        raise ValueError("Native DLL differs from the supported DE 2.8.2 build.")
    return data, native


def compact(tiles):
    return {
        "count": len(tiles),
        "bounds": [
            min(x for x, _ in tiles), min(y for _, y in tiles),
            max(x for x, _ in tiles), max(y for _, y in tiles),
        ] if tiles else None,
        "tiles": sorted(tiles, key=lambda point: (point[1], point[0])),
    }


def _parse_bool(value):
    return str(value).strip().lower() == "true"


def _parse_buildings(text):
    items = []
    for entry in (text or "").split(";"):
        entry = entry.strip()
        if not entry:
            continue
        meta, coords = entry.split("@", 1)
        bid, btype, owner = meta.split(":")
        bx, by = coords.split(",")
        items.append({
            "id": int(bid),
            "type": int(btype),
            "owner": int(owner),
            "anchor": [int(bx), int(by)],
        })
    return items


def _parse_stockpiles(text):
    items = []
    for entry in (text or "").split(";"):
        entry = entry.strip()
        if not entry:
            continue
        bid, coords = entry.split("@", 1)
        bx, by = coords.split(",")
        items.append({"id": int(bid), "anchor": [int(bx), int(by)]})
    return items


def _tile_snapshot(row):
    if row is None:
        return None
    snap = {
        "packed": int(row["packed"]),
        "structure": int(row["structure"]),
        "construction": int(row["construction"]),
        "alpha": int(row["alpha"]),
        "graphic": int(row["graphic"]),
    }
    for src, dst in TERRAIN_FIELDS:
        if src in row and row[src] != "":
            snap[dst] = int(row[src])
    return snap


def _funds_snapshot(row, suffix):
    return {
        "clock": int(row["clock" + suffix]),
        "gold": int(row["gold" + suffix]),
        "timber": int(row["timber" + suffix]),
        "stone": int(row["stone" + suffix]),
    }


def parse_summary(summary_path):
    records = {}
    if summary_path is None or not Path(summary_path).is_file():
        return records
    with Path(summary_path).open(newline="", encoding="utf-8") as source:
        for row in csv.DictReader(source, delimiter="\t"):
            records[row["case"]] = {
                "width": int(row["width"]),
                "seat": int(row["seat"]),
                "mapper": int(row["mapper"]),
                "mapper_size": int(row["mapperSize"]),
                "cursor": [int(row["cursorX"]), int(row["cursorY"])],
                "camera": [int(row["viewX"]), int(row["viewY"])],
                "attempts": int(row["attempts"]),
                "passed": _parse_bool(row["passed"]),
                "failure_reason": row["failureReason"],
                "starting_state": {
                    "valid": _parse_bool(row["startingStateValid"]),
                    "clear_footprint": _parse_bool(row["clearFootprint"]),
                    "owned_keep_at_center": _parse_bool(row["ownedKeepAtCenter"]),
                    "adjacent_stockpile": _parse_bool(row["adjacentStockpile"]),
                    "initial_stockpiles": _parse_stockpiles(row["initialStockpiles"]),
                },
                "action_results_summary": {
                    "hover": int(row["hoverResult"]),
                    "click": int(row["clickResult"]),
                },
                "preview_summary": {
                    "immediate_count": int(row["previewImmediate"]),
                    "settled_count": int(row["previewSettled"]),
                    "hover_mutated_structure": _parse_bool(row["hoverMutatedStructure"]),
                },
                "buildings": {
                    "added": _parse_buildings(row["addedBuildings"]),
                    "added_matching_count": int(row["addedMatchingCount"]),
                    "click_immediate_structure_changes": int(row["clickImmediateStructureChanges"]),
                    "settled_structure_changes": int(row["settledStructureChanges"]),
                    "committed_structure_tiles": int(row["committedStructureTiles"]),
                },
                "funds": {
                    "before": _funds_snapshot(row, "Before"),
                    "at_click": _funds_snapshot(row, "AtClick"),
                    "after_first_tick": _funds_snapshot(row, "AfterTick"),
                    "after_settle": _funds_snapshot(row, "After"),
                },
                "center_summary": {
                    "packed": int(row["centerPacked"]),
                    "structure_before": int(row["centerStructureBefore"]),
                    "structure_after": int(row["centerStructureAfter"]),
                    "height": int(row["centerHeight"]),
                    "ground_height": int(row["centerGroundHeight"]),
                    "logic": int(row["centerLogic"]),
                    "logic2": int(row["centerLogic2"]),
                    "wall": int(row["centerWall"]),
                    "organism": int(row["centerOrganism"]),
                },
                "stock_buffer_readback": {
                    "initial_non_zero_tiles": int(row["stockStructureInitialNonZero"]),
                    "hover_preview_changes": int(row["stockPreviewChanges"]),
                    "click_structure_changes": int(row["stockStructureChanges"]),
                },
            }
    return records


def summarize(tiles_path, summary_path=None):
    by_case = {}
    tiles_path = Path(tiles_path)
    if tiles_path.is_file():
        with tiles_path.open(newline="", encoding="utf-8") as source:
            for row in csv.DictReader(source, delimiter="\t"):
                case_stages = by_case.setdefault(row["case"], {})
                stage = case_stages.setdefault(row["stage"], {})
                stage[int(row["dx"]), int(row["dy"])] = row
    summaries = parse_summary(summary_path)
    results = {}
    all_cases = list(by_case.keys()) + [name for name in summaries if name not in by_case]
    for case_name in all_cases:
        stages = by_case.get(case_name, {})
        meta = summaries.get(case_name)
        before = stages.get("before", {})
        placed = stages.get("placed")
        clicked = stages.get("click-immediate")
        identity = next(iter(before.values())) if before else None
        action_results = {
            stage_name: int(next(iter(table.values()))["result"])
            for stage_name, table in stages.items()
            if table
        }
        masks = {}
        for method, table in stages.items():
            if not method.startswith("hover") or not before:
                continue
            masks[method] = {
                flag: compact([pos for pos, row in table.items() if pos in before and row[flag] != before[pos][flag]])
                for flag in ("construction", "alpha", "graphic", "structure")
            }

        def preview_union(stage_key):
            if stage_key not in masks:
                return 0
            changed = set(tuple(p) for p in masks[stage_key]["construction"]["tiles"])
            changed.update(tuple(p) for p in masks[stage_key]["alpha"]["tiles"])
            return len(changed)

        placed_tiles = (
            compact([
                pos for pos, row in placed.items()
                if pos in before and row["structure"] != before[pos]["structure"] and int(row["structure"]) > 0
            ])
            if placed and before else compact([])
        )
        click_imm_tiles = (
            compact([pos for pos, row in clicked.items() if pos in before and row["structure"] != before[pos]["structure"]])
            if clicked and before else None
        )
        entry = {
            "mapper": int(identity["mapper"]) if identity else meta["mapper"],
            "cursor": [int(identity["cursorX"]), int(identity["cursorY"])] if identity else meta["cursor"],
            "camera": [int(identity["viewX"]), int(identity["viewY"])] if identity else meta["camera"],
            "action_results": action_results,
            "tile_state": {
                "center_before": _tile_snapshot(before.get((0, 0))) if before else (meta["center_summary"] if meta else None),
                "center_after": _tile_snapshot(placed.get((0, 0))) if placed else None,
            },
            "placed": placed_tiles,
            "click_immediate": click_imm_tiles,
            "hover": masks,
            "preview": {
                "immediate_count": meta["preview_summary"]["immediate_count"] if meta else preview_union("hover-immediate"),
                "settled_count": meta["preview_summary"]["settled_count"] if meta else preview_union("hover-after-tick"),
                "hover_mutated_structure": (
                    meta["preview_summary"]["hover_mutated_structure"]
                    if meta else any(layer["structure"]["count"] > 0 for layer in masks.values())
                ),
            },
        }
        if meta:
            entry["width"] = meta["width"]
            entry["seat"] = meta["seat"]
            entry["mapper_size"] = meta["mapper_size"]
            entry["attempts"] = meta["attempts"]
            entry["passed"] = meta["passed"]
            entry["failure_reason"] = meta["failure_reason"]
            entry["starting_state"] = meta["starting_state"]
            entry["funds"] = meta["funds"]
            entry["buildings"] = meta["buildings"]
            entry["stock_buffer_readback"] = meta["stock_buffer_readback"]
        results[case_name] = entry
    return results


def _same_funds(left, right):
    return (
        left["gold"] == right["gold"]
        and left["timber"] == right["timber"]
        and left["stone"] == right["stone"]
    )


def validate_stock_controls(stock_result):
    errors = []
    phases = stock_result.get("phases", {})
    for phase_name in STOCK_CONTROL_PHASES:
        if phase_name not in phases:
            errors.append(f"Missing required stock control phase '{phase_name}'.")
            continue
        if phases[phase_name].get("exit_code") != 0:
            errors.append(f"Stock control phase '{phase_name}' exited with {phases[phase_name].get('exit_code')}.")

    valid_case = phases.get("stockpile-valid", {}).get("case")
    if not valid_case:
        errors.append("Missing recorded case for 'stockpile-valid'.")
    else:
        if valid_case.get("passed") is False:
            errors.append(f"stockpile-valid failed: {valid_case.get('failure_reason') or 'unknown reason'}")
        if valid_case["preview"]["immediate_count"] <= 0 or valid_case["preview"]["settled_count"] <= 0:
            errors.append("stockpile-valid did not draw a native placement preview.")
        if valid_case["preview"]["hover_mutated_structure"]:
            errors.append("stockpile-valid hover mutated native structure occupancy.")
        if valid_case["placed"]["count"] <= 0:
            errors.append("stockpile-valid did not commit any native structure tiles.")
        funds = valid_case.get("funds")
        if funds and not _same_funds(funds["before"], funds["at_click"]):
            errors.append("stockpile-valid funds were not settled before click.")

    occupied_case = phases.get("stockpile-occupied", {}).get("case")
    if not occupied_case:
        errors.append("Missing recorded case for 'stockpile-occupied'.")
    else:
        if occupied_case.get("passed") is False:
            errors.append(f"stockpile-occupied failed: {occupied_case.get('failure_reason') or 'unknown reason'}")
        if occupied_case["preview"]["immediate_count"] != 0 or occupied_case["preview"]["settled_count"] != 0:
            errors.append("stockpile-occupied unexpectedly drew preview tiles.")
        stock_rb = occupied_case.get("stock_buffer_readback")
        if stock_rb and (stock_rb.get("hover_preview_changes", 0) != 0 or stock_rb.get("click_structure_changes", 0) != 0):
            errors.append("stockpile-occupied unexpectedly mutated stock native preview/structure buffers.")
        if occupied_case["placed"]["count"] != 0:
            errors.append("stockpile-occupied unexpectedly committed structure tiles.")
        buildings = occupied_case.get("buildings")
        if buildings and buildings.get("added"):
            errors.append("stockpile-occupied unexpectedly added native structures.")
        funds = occupied_case.get("funds")
        if funds:
            base = funds["at_click"]
            if not (_same_funds(funds["before"], base)
                    and _same_funds(base, funds["after_first_tick"])
                    and _same_funds(base, funds["after_settle"])):
                errors.append("stockpile-occupied funds changed across refusal window.")

    return len(errors) == 0, errors


def run_phase(exe, data, work, width, phase, log_file):
    try:
        proc = subprocess.run([exe, data, work, f"match-{width}-{phase}"], cwd=work,
                              env=wide_environment(), timeout=180, capture_output=True)
        code, log = proc.returncode, proc.stdout + proc.stderr
    except subprocess.TimeoutExpired as error:
        code, log = 124, (error.stdout or b"") + (error.stderr or b"") + b"\nFixture timed out.\n"
    log_file.write_bytes(log)
    print(f"{width} {phase}: {code}", flush=True)
    if log:
        print(log.decode(errors="replace").strip(), flush=True)
    return code


def _collect_phase_artifacts(work, dest, phase, details):
    grid = work / "placement-tiles.tsv"
    summary = work / "placement-summary.tsv"
    tiles_copy = None
    summary_copy = None
    if grid.exists():
        tiles_copy = dest / f"{phase}-tiles.tsv"
        shutil.copyfile(grid, tiles_copy)
        details["tiles_file"] = tiles_copy.name
        with tiles_copy.open(newline="", encoding="utf-8") as source:
            responses = {row["stage"]: int(row["result"]) for row in csv.DictReader(source, delimiter="\t")}
        details["native_responses"] = {stage: value for stage, value in responses.items() if stage != "before"}
    if summary.exists():
        summary_copy = dest / f"{phase}-summary.tsv"
        shutil.copyfile(summary, summary_copy)
        details["summary_file"] = summary_copy.name
    if tiles_copy or summary_copy:
        cases = summarize(tiles_copy or grid, summary_copy)
        if phase in cases and len(cases) == 1:
            details["case"] = cases[phase]
        else:
            details["cases"] = cases
            if phase in cases:
                details["case"] = cases[phase]
        return cases
    return {}


def run_stock_controls(output, data, native, helper=None, *, runner=run_phase, compiler=compile_engine):
    if helper is not None and not Path(helper).is_file():
        raise FileNotFoundError(f"Precompiled stock helper not found: {helper}")
    output.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="stockpile-control-") as tmp:
        work = Path(tmp)
        exe = Path(helper).resolve() if helper else compiler(data, work)
        result = {
            "native_sha256": native,
            "helper_sha256": sha(exe),
            "requested_width": 800,
            "rotation": 0,
            "native_viewport_tiles": [32, 32],
            "navigation_zoom": 1,
            "phases": {},
        }
        grid = work / "placement-tiles.tsv"
        summary = work / "placement-summary.tsv"
        for phase in STOCK_CONTROL_PHASES:
            for artifact in (grid, summary):
                if artifact.exists():
                    artifact.unlink()
            code = runner(exe, data, work, 800, phase, output / f"{phase}.log")
            details = {"exit_code": code}
            result["phases"][phase] = details
            _collect_phase_artifacts(work, output, phase, details)
            if phase == "write":
                if code:
                    break
                result["map_sha256"] = sha(work / "six-keeps.map")
        controls_valid, control_errors = validate_stock_controls(result)
        result["controls_valid"] = controls_valid
        result["control_errors"] = control_errors
        return result


def build_width_comparison(widths_data):
    case_names = []
    for width_key in (str(w) for w in COMPARISON_WIDTHS):
        entry = widths_data.get(width_key, {})
        for case_name in entry.get("cases", {}):
            if case_name not in case_names:
                case_names.append(case_name)
    comparison = {}
    for case_name in case_names:
        per_width = {}
        for width in COMPARISON_WIDTHS:
            width_key = str(width)
            case = widths_data.get(width_key, {}).get("cases", {}).get(case_name)
            if case is None:
                per_width[width_key] = None
                continue
            buildings = case.get("buildings", {})
            funds = case.get("funds", {})
            stock_rb = case.get("stock_buffer_readback", {})
            per_width[width_key] = {
                "passed": case.get("passed"),
                "failure_reason": case.get("failure_reason", ""),
                "cursor": case.get("cursor"),
                "action_results": case.get("action_results", {}),
                "funds_before": funds.get("before"),
                "funds_after": funds.get("after_settle"),
                "preview_immediate": case["preview"]["immediate_count"],
                "preview_settled": case["preview"]["settled_count"],
                "placed_tiles": case["placed"]["count"],
                "settled_structure_changes": buildings.get("settled_structure_changes"),
                "added_matching_count": buildings.get("added_matching_count"),
                "added_buildings": buildings.get("added", []),
                "stock_preview_changes": stock_rb.get("hover_preview_changes"),
                "stock_structure_changes": stock_rb.get("click_structure_changes"),
                "center_tile_before": case["tile_state"].get("center_before"),
            }
        comparison[case_name] = per_width
    return comparison


def measure(output, game, *, stock_helper=None, runner=run_phase, compiler=compile_engine):
    data, native = validate_game_data(game)
    if stock_helper is not None and not Path(stock_helper).is_file():
        raise FileNotFoundError(f"Precompiled stock helper not found: {stock_helper}")
    output = Path(output)
    output.mkdir(parents=True, exist_ok=False)

    stock_controls = run_stock_controls(
        output / "stock-control", data, native, stock_helper, runner=runner, compiler=compiler
    )
    controls_valid = stock_controls["controls_valid"]
    control_errors = stock_controls["control_errors"]

    result = {
        "native_sha256": native,
        "map_rotation": 0,
        "native_viewport_tiles": [32, 32],
        "navigation_zoom": 1,
        "controls_valid": controls_valid,
        "control_errors": control_errors,
        "comparison_executed": False,
        "comparison_skipped_reason": None,
        "stock_controls": stock_controls,
        "widths": {},
        "comparison": None,
    }

    if not controls_valid:
        result["comparison_skipped_reason"] = "; ".join(control_errors)
        (output / "placement-result.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
        return 1

    result["comparison_executed"] = True
    any_width_failed = False
    for width in COMPARISON_WIDTHS:
        width_key = str(width)
        evidence = output / width_key
        evidence.mkdir()
        with tempfile.TemporaryDirectory(prefix="placement-probe-") as tmp:
            work = Path(tmp)
            exe = compiler(data, work, expanded=True, navigation=True, width=max(1600, width))
            details = {
                "helper_sha256": sha(exe),
                "exit_codes": {},
                "phases": {},
                "cases": {},
            }
            result["widths"][width_key] = details
            grid = work / "placement-tiles.tsv"
            summary = work / "placement-summary.tsv"
            for stage in WIDTH_PHASES:
                for artifact in (grid, summary):
                    if artifact.exists():
                        artifact.unlink()
                code = runner(exe, data, work, width, stage, evidence / f"{stage}.log")
                details["exit_codes"][stage] = code
                phase_info = {"exit_code": code}
                details["phases"][stage] = phase_info
                if code:
                    any_width_failed = True
                cases = _collect_phase_artifacts(work, evidence, stage, phase_info)
                details["cases"].update(cases)
                if code and stage == "write":
                    break
            reference = work / "six-keeps.map"
            if reference.exists():
                details["map_sha256"] = sha(reference)
    result["comparison"] = build_width_comparison(result["widths"])
    (output / "placement-result.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    return int(any_width_failed)


def measure_stock(output, game, helper=None, *, runner=run_phase, compiler=compile_engine):
    data, native = validate_game_data(game)
    if helper is not None and not Path(helper).is_file():
        raise FileNotFoundError(f"Precompiled stock helper not found: {helper}")
    output = Path(output)
    output.mkdir(parents=True, exist_ok=False)
    result = run_stock_controls(output, data, native, helper, runner=runner, compiler=compiler)
    (output / "placement-result.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    return int(not result["controls_valid"] or any(phase["exit_code"] for phase in result["phases"].values()))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--game", type=Path)
    parser.add_argument("--stock-control", action="store_true", help="Run the valid and occupied stockpile controls at width 800.")
    parser.add_argument("--stock-helper", type=Path, help="Use the precompiled stock control executable.")
    args = parser.parse_args()
    if args.stock_helper and not args.stock_control:
        parser.error("--stock-helper requires --stock-control")
    if args.stock_control:
        raise SystemExit(measure_stock(args.output.resolve(), args.game or find_game(), args.stock_helper))
    raise SystemExit(measure(args.output.resolve(), args.game or find_game()))
