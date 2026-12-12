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
REQUIRED_TILE_COLUMNS = (
    "case", "mapper", "stage", "cursorX", "cursorY", "viewX", "viewY", "result",
    "dx", "dy", "packed", "structure", "construction", "alpha", "graphic",
)
REQUIRED_SUMMARY_COLUMNS = (
    "case", "width", "seat", "mapper", "mapperSize", "cursorX", "cursorY", "viewX", "viewY",
    "attempts", "passed", "failureReason",
    "fundsSettled", "hoverCollected", "clickCollected", "clickSkippedReason",
    "startingStateValid", "clearFootprint", "ownedKeepAtCenter",
    "adjacentStockpile", "initialStockpiles", "hoverResult", "clickResult",
    "previewImmediate", "previewSettled", "hoverMutatedStructure",
    "clickImmediateStructureChanges", "settledStructureChanges", "committedStructureTiles",
    "addedBuildings", "addedMatchingCount",
    "clockBefore", "goldBefore", "timberBefore", "stoneBefore",
    "clockAtClick", "goldAtClick", "timberAtClick", "stoneAtClick",
    "clockAfterTick", "goldAfterTick", "timberAfterTick", "stoneAfterTick",
    "clockAfter", "goldAfter", "timberAfter", "stoneAfter",
    "centerPacked", "centerStructureBefore", "centerStructureAfter", "centerHeight",
    "centerGroundHeight", "centerLogic", "centerLogic2", "centerWall", "centerOrganism",
    "stockStructureInitialNonZero", "stockPreviewChanges", "stockStructureChanges",
)
REQUIRED_CONTROL_STAGES = ("before", "hover-immediate", "hover-after-tick", "click-immediate", "placed")
REQUIRED_FUNDS_CHECKPOINTS = ("before", "at_click", "after_first_tick", "after_settle")
COMPARISON_WIDTHS = (800, 1600, 3200)
STOCK_CONTROL_PHASES = ("write", "stockpile-valid", "stockpile-occupied")
WIDTH_PHASES = ("write", "stockpile-valid", "stockpile-occupied", "placement")
REQUIRED_PHASE_CASES = {
    "stockpile-valid": ("stockpile-valid",),
    "stockpile-occupied": ("stockpile-occupied",),
    "placement": (
        "stockpile-near-home",
        "hovel-west-of-seam",
        "hovel-east-of-seam",
        "granary-east-of-seam",
    ),
}
REQUIRED_COMPARISON_CASES = (
    "stockpile-valid",
    "stockpile-occupied",
    "stockpile-near-home",
    "hovel-west-of-seam",
    "hovel-east-of-seam",
    "granary-east-of-seam",
)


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
    if value is None:
        raise ValueError("missing boolean field")
    text = str(value).strip().lower()
    if text == "true":
        return True
    if text == "false":
        return False
    raise ValueError(f"invalid boolean {value!r}")


def _parse_opt_bool(value):
    if value is None:
        raise ValueError("missing optional boolean column")
    if str(value).strip() == "":
        return None
    return _parse_bool(value)


def _parse_int(value):
    if value is None:
        raise ValueError("missing integer field")
    return int(value)


def _parse_opt_int(value):
    if value is None:
        raise ValueError("missing optional integer column")
    if str(value).strip() == "":
        return None
    return int(value)


def _parse_buildings(text):
    if text is None:
        raise ValueError("missing addedBuildings column")
    items = []
    for entry in text.split(";"):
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
    if text is None:
        raise ValueError("missing initialStockpiles column")
    items = []
    for entry in text.split(";"):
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
        "packed": _parse_int(row["packed"]),
        "structure": _parse_int(row["structure"]),
        "construction": _parse_int(row["construction"]),
        "alpha": _parse_int(row["alpha"]),
        "graphic": _parse_int(row["graphic"]),
    }
    for src, dst in TERRAIN_FIELDS:
        if src in row and row[src] is not None and row[src] != "":
            snap[dst] = int(row[src])
    return snap


def _parse_opt_funds(row, suffix):
    raw = [row.get(prefix + suffix) for prefix in ("clock", "gold", "timber", "stone")]
    if any(v is None for v in raw):
        raise ValueError(f"truncated funds columns for {suffix}")
    if all(str(v).strip() == "" for v in raw):
        return None
    if any(str(v).strip() == "" for v in raw):
        raise ValueError(f"partial funds columns for {suffix}")
    return {
        "clock": int(raw[0]),
        "gold": int(raw[1]),
        "timber": int(raw[2]),
        "stone": int(raw[3]),
    }


def _parse_center_summary(row):
    raw_before = [
        row.get(key) for key in (
            "centerPacked", "centerStructureBefore", "centerHeight", "centerGroundHeight",
            "centerLogic", "centerLogic2", "centerWall", "centerOrganism",
        )
    ]
    if any(v is None for v in raw_before):
        raise ValueError("truncated center summary columns")
    if all(str(v).strip() == "" for v in raw_before):
        return None
    return {
        "packed": _parse_int(row["centerPacked"]),
        "structure_before": _parse_int(row["centerStructureBefore"]),
        "structure_after": _parse_opt_int(row["centerStructureAfter"]),
        "height": _parse_int(row["centerHeight"]),
        "ground_height": _parse_int(row["centerGroundHeight"]),
        "logic": _parse_int(row["centerLogic"]),
        "logic2": _parse_int(row["centerLogic2"]),
        "wall": _parse_int(row["centerWall"]),
        "organism": _parse_int(row["centerOrganism"]),
    }


def parse_summary(summary_path, errors=None):
    records = {}
    if summary_path is None or not Path(summary_path).is_file():
        return records
    path = Path(summary_path)
    parse_errors = errors if errors is not None else []
    try:
        with path.open(newline="", encoding="utf-8", errors="replace") as source:
            reader = csv.DictReader(source, delimiter="\t")
            fieldnames = reader.fieldnames or []
            missing_cols = [col for col in REQUIRED_SUMMARY_COLUMNS if col not in fieldnames]
            if missing_cols:
                parse_errors.append(f"{path.name}: missing required summary columns {missing_cols}")
                return records
            for line_no, row in enumerate(reader, start=2):
                if None in row or any(row.get(col) is None for col in REQUIRED_SUMMARY_COLUMNS):
                    parse_errors.append(f"{path.name} line {line_no}: truncated or unaligned summary row")
                    continue
                try:
                    case_name = row["case"].strip()
                    if not case_name:
                        raise ValueError("empty case name")
                    records[case_name] = {
                        "width": _parse_int(row["width"]),
                        "seat": _parse_int(row["seat"]),
                        "mapper": _parse_int(row["mapper"]),
                        "mapper_size": _parse_int(row["mapperSize"]),
                        "cursor": [_parse_int(row["cursorX"]), _parse_int(row["cursorY"])],
                        "camera": [_parse_int(row["viewX"]), _parse_int(row["viewY"])],
                        "attempts": _parse_int(row["attempts"]),
                        "passed": _parse_bool(row["passed"]),
                        "failure_reason": row["failureReason"],
                        "collection": {
                            "funds_settled": _parse_bool(row["fundsSettled"]),
                            "hover_collected": _parse_bool(row["hoverCollected"]),
                            "click_collected": _parse_bool(row["clickCollected"]),
                            "click_skipped_reason": row["clickSkippedReason"],
                        },
                        "starting_state": {
                            "valid": _parse_bool(row["startingStateValid"]),
                            "clear_footprint": _parse_bool(row["clearFootprint"]),
                            "owned_keep_at_center": _parse_bool(row["ownedKeepAtCenter"]),
                            "adjacent_stockpile": _parse_bool(row["adjacentStockpile"]),
                            "initial_stockpiles": _parse_stockpiles(row["initialStockpiles"]),
                        },
                        "action_results_summary": {
                            "hover": _parse_opt_int(row["hoverResult"]),
                            "click": _parse_opt_int(row["clickResult"]),
                        },
                        "preview_summary": {
                            "immediate_count": _parse_opt_int(row["previewImmediate"]),
                            "settled_count": _parse_opt_int(row["previewSettled"]),
                            "hover_mutated_structure": _parse_opt_bool(row["hoverMutatedStructure"]),
                        },
                        "buildings": {
                            "added": _parse_buildings(row["addedBuildings"]),
                            "added_matching_count": _parse_opt_int(row["addedMatchingCount"]),
                            "click_immediate_structure_changes": _parse_opt_int(row["clickImmediateStructureChanges"]),
                            "settled_structure_changes": _parse_opt_int(row["settledStructureChanges"]),
                            "committed_structure_tiles": _parse_opt_int(row["committedStructureTiles"]),
                        },
                        "funds": {
                            "before": _parse_opt_funds(row, "Before"),
                            "at_click": _parse_opt_funds(row, "AtClick"),
                            "after_first_tick": _parse_opt_funds(row, "AfterTick"),
                            "after_settle": _parse_opt_funds(row, "After"),
                        },
                        "center_summary": _parse_center_summary(row),
                        "stock_buffer_readback": {
                            "initial_non_zero_tiles": _parse_int(row["stockStructureInitialNonZero"]),
                            "hover_preview_changes": _parse_opt_int(row["stockPreviewChanges"]),
                            "click_structure_changes": _parse_opt_int(row["stockStructureChanges"]),
                        },
                    }
                except (ValueError, TypeError, KeyError) as exc:
                    parse_errors.append(f"{path.name} line {line_no}: malformed summary row ({exc})")
    except OSError as exc:
        parse_errors.append(f"{path.name}: failed to read summary ({exc})")
    return records


def parse_tiles(tiles_path, errors=None):
    by_case = {}
    parse_errors = errors if errors is not None else []
    if tiles_path is None or not Path(tiles_path).is_file():
        return by_case
    path = Path(tiles_path)
    try:
        with path.open(newline="", encoding="utf-8", errors="replace") as source:
            reader = csv.DictReader(source, delimiter="\t")
            fieldnames = reader.fieldnames or []
            missing_cols = [col for col in REQUIRED_TILE_COLUMNS if col not in fieldnames]
            if missing_cols:
                parse_errors.append(f"{path.name}: missing required tile columns {missing_cols}")
                return by_case
            present_terrain = [src for src, _ in TERRAIN_FIELDS if src in fieldnames]
            required_row_cols = list(REQUIRED_TILE_COLUMNS) + present_terrain
            for line_no, row in enumerate(reader, start=2):
                if None in row or any(row.get(col) is None for col in required_row_cols):
                    parse_errors.append(f"{path.name} line {line_no}: truncated or unaligned tile row")
                    continue
                try:
                    case_name = row["case"].strip()
                    stage_name = row["stage"].strip()
                    if not case_name or not stage_name:
                        raise ValueError("empty case or stage")
                    # Validate numeric tile fields eagerly so partial rows never leak into downstream diffs.
                    for col in ("mapper", "cursorX", "cursorY", "viewX", "viewY", "result",
                                "dx", "dy", "packed", "structure", "construction", "alpha", "graphic"):
                        int(row[col])
                    for col in present_terrain:
                        if row[col] != "":
                            int(row[col])
                    dx, dy = int(row["dx"]), int(row["dy"])
                    case_stages = by_case.setdefault(case_name, {})
                    stage = case_stages.setdefault(stage_name, {})
                    stage[dx, dy] = row
                except (ValueError, TypeError, KeyError) as exc:
                    parse_errors.append(f"{path.name} line {line_no}: malformed tile row ({exc})")
    except OSError as exc:
        parse_errors.append(f"{path.name}: failed to read tiles ({exc})")
    return by_case


def summarize_with_errors(tiles_path, summary_path=None):
    parse_errors = []
    by_case = parse_tiles(tiles_path, parse_errors)
    summaries = parse_summary(summary_path, parse_errors)
    results = {}
    all_cases = list(by_case.keys()) + [name for name in summaries if name not in by_case]
    for case_name in all_cases:
        stages = by_case.get(case_name, {})
        meta = summaries.get(case_name)
        before = stages.get("before", {})
        placed = stages.get("placed")
        clicked = stages.get("click-immediate")
        any_row = next((next(iter(table.values())) for table in stages.values() if table), None)
        identity = next(iter(before.values())) if before else any_row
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
                return None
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
                    if meta else (any(layer["structure"]["count"] > 0 for layer in masks.values()) if masks else None)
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
            entry["collection"] = meta["collection"]
            entry["starting_state"] = meta["starting_state"]
            entry["funds"] = meta["funds"]
            entry["buildings"] = meta["buildings"]
            entry["stock_buffer_readback"] = meta["stock_buffer_readback"]
        results[case_name] = entry
    return results, parse_errors


def summarize(tiles_path, summary_path=None):
    results, _ = summarize_with_errors(tiles_path, summary_path)
    return results


def _is_int(value):
    return isinstance(value, int) and not isinstance(value, bool)


def _valid_funds_snapshot(snap):
    return (
        isinstance(snap, dict)
        and all(_is_int(snap.get(k)) for k in ("clock", "gold", "timber", "stone"))
    )


def _same_funds(left, right):
    return (
        left["gold"] == right["gold"]
        and left["timber"] == right["timber"]
        and left["stone"] == right["stone"]
    )


def _validate_case_evidence(case, expected_width, label, *, require_pass=True,
                            expected_occupied=None, require_adjacent=False):
    errors = []
    if not isinstance(case, dict):
        return [f"{label}: missing case record."]
    if case.get("width") != expected_width:
        errors.append(f"{label}: expected width {expected_width}, got {case.get('width')!r}.")
    if require_pass and case.get("passed") is not True:
        reason = case.get("failure_reason") or "missing explicit pass status"
        errors.append(f"{label}: did not pass ({reason}).")
    elif require_pass and case.get("failure_reason") not in ("", None):
        errors.append(f"{label}: non-empty failure_reason {case.get('failure_reason')!r}.")
    if not _is_int(case.get("mapper_size")) or case["mapper_size"] <= 0:
        errors.append(f"{label}: invalid or missing mapper_size {case.get('mapper_size')!r}.")
    cursor = case.get("cursor")
    camera = case.get("camera")
    if not (isinstance(cursor, list) and len(cursor) == 2 and all(_is_int(v) for v in cursor)):
        errors.append(f"{label}: missing or invalid cursor.")
    if not (isinstance(camera, list) and len(camera) == 2 and all(_is_int(v) for v in camera)):
        errors.append(f"{label}: missing or invalid camera.")

    collection = case.get("collection")
    if not isinstance(collection, dict):
        errors.append(f"{label}: missing collection status (summary TSV absent or incomplete).")
    else:
        if collection.get("funds_settled") is not True:
            errors.append(f"{label}: startup funds were not settled.")
        if collection.get("hover_collected") is not True:
            errors.append(f"{label}: hover sample was not collected.")
        if collection.get("click_collected") is not True:
            skip_msg = collection.get("click_skipped_reason") or "click not collected"
            errors.append(f"{label}: click sample was not collected ({skip_msg}).")

    starting = case.get("starting_state")
    if not isinstance(starting, dict):
        errors.append(f"{label}: missing starting_state readback.")
    else:
        if starting.get("valid") is not True:
            errors.append(f"{label}: starting_state.valid is not true.")
        if require_adjacent and starting.get("adjacent_stockpile") is not True:
            errors.append(f"{label}: adjacent_stockpile is not true.")
        if expected_occupied is True and starting.get("owned_keep_at_center") is not True:
            errors.append(f"{label}: owned_keep_at_center is not true.")
        if expected_occupied is False and starting.get("clear_footprint") is not True:
            errors.append(f"{label}: clear_footprint is not true.")

    action_results = case.get("action_results")
    if not isinstance(action_results, dict):
        errors.append(f"{label}: missing action_results.")
    else:
        missing_stages = [s for s in REQUIRED_CONTROL_STAGES if not _is_int(action_results.get(s))]
        if missing_stages:
            errors.append(f"{label}: missing required tile/action stages {missing_stages}.")

    hover = case.get("hover")
    if not isinstance(hover, dict) or "hover-immediate" not in hover or "hover-after-tick" not in hover:
        errors.append(f"{label}: missing hover-immediate or hover-after-tick preview diffs.")
    if case.get("click_immediate") is None:
        errors.append(f"{label}: missing click-immediate tile diff.")
    tile_state = case.get("tile_state")
    if not isinstance(tile_state, dict) or tile_state.get("center_before") is None or tile_state.get("center_after") is None:
        errors.append(f"{label}: missing center_before or center_after tile_state.")

    preview_info = case.get("preview")
    if not isinstance(preview_info, dict):
        errors.append(f"{label}: missing preview summary.")
    else:
        if not _is_int(preview_info.get("immediate_count")) or not _is_int(preview_info.get("settled_count")):
            errors.append(f"{label}: missing integer preview counts.")
        if preview_info.get("hover_mutated_structure") is not False:
            errors.append(f"{label}: hover_mutated_structure is not false.")

    funds = case.get("funds")
    if not isinstance(funds, dict):
        errors.append(f"{label}: missing funds readback.")
    else:
        missing_funds = [cp for cp in REQUIRED_FUNDS_CHECKPOINTS if not _valid_funds_snapshot(funds.get(cp))]
        if missing_funds:
            errors.append(f"{label}: missing funds checkpoints {missing_funds}.")

    buildings = case.get("buildings")
    if not isinstance(buildings, dict):
        errors.append(f"{label}: missing buildings readback.")
    else:
        if not isinstance(buildings.get("added"), list):
            errors.append(f"{label}: missing buildings.added list.")
        for key in ("added_matching_count", "click_immediate_structure_changes",
                    "settled_structure_changes", "committed_structure_tiles"):
            if not _is_int(buildings.get(key)):
                errors.append(f"{label}: missing integer buildings.{key}.")

    stock_rb = case.get("stock_buffer_readback")
    if not isinstance(stock_rb, dict):
        errors.append(f"{label}: missing stock_buffer_readback.")
    else:
        for key in ("initial_non_zero_tiles", "hover_preview_changes", "click_structure_changes"):
            if not _is_int(stock_rb.get(key)):
                errors.append(f"{label}: missing integer stock_buffer_readback.{key}.")

    return errors


def _validate_case_outcome(case, label, *, occupied, check_pre_click_funds=False):
    errors = []
    if occupied:
        if case["preview"]["immediate_count"] != 0 or case["preview"]["settled_count"] != 0:
            errors.append(f"{label}: unexpectedly drew preview tiles.")
        stock_rb = case["stock_buffer_readback"]
        if stock_rb["hover_preview_changes"] != 0 or stock_rb["click_structure_changes"] != 0:
            errors.append(f"{label}: unexpectedly mutated stock native preview/structure buffers.")
        if case["placed"]["count"] != 0 or case["click_immediate"]["count"] != 0:
            errors.append(f"{label}: unexpectedly committed structure tiles.")
        buildings = case["buildings"]
        if (buildings["added"] or buildings["added_matching_count"] != 0
                or buildings["click_immediate_structure_changes"] != 0
                or buildings["settled_structure_changes"] != 0):
            errors.append(f"{label}: unexpectedly added native structures or structure changes.")
        funds = case["funds"]
        base = funds["at_click"]
        if not (_same_funds(funds["before"], base)
                and _same_funds(base, funds["after_first_tick"])
                and _same_funds(base, funds["after_settle"])):
            errors.append(f"{label}: funds changed across refusal window.")
    else:
        if case["preview"]["immediate_count"] <= 0 or case["preview"]["settled_count"] <= 0:
            errors.append(f"{label}: did not draw a native placement preview.")
        if case["placed"]["count"] <= 0:
            errors.append(f"{label}: did not commit any native structure tiles.")
        buildings = case["buildings"]
        if buildings["added_matching_count"] <= 0:
            errors.append(f"{label}: did not add any matching structures.")
        if (buildings["committed_structure_tiles"] <= 0
                or buildings["committed_structure_tiles"] != buildings["settled_structure_changes"]
                or buildings["committed_structure_tiles"] != case["placed"]["count"]):
            errors.append(f"{label}: committed structure tiles disagreed with tile readback.")
        if check_pre_click_funds and not _same_funds(case["funds"]["before"], case["funds"]["at_click"]):
            errors.append(f"{label}: funds were not settled before click.")
    return errors


def validate_stock_controls(stock_result):
    errors = []
    phases = stock_result.get("phases", {})
    if not stock_result.get("map_sha256"):
        errors.append("Missing map_sha256 from stock control write phase.")
    for phase_name in STOCK_CONTROL_PHASES:
        if phase_name not in phases:
            errors.append(f"Missing required stock control phase '{phase_name}'.")
            continue
        phase = phases[phase_name]
        if phase.get("exit_code") != 0:
            errors.append(f"Stock control phase '{phase_name}' exited with {phase.get('exit_code')}.")
        if phase.get("parse_errors"):
            errors.append(f"Stock control phase '{phase_name}' had parse errors: {phase['parse_errors']}")
        if phase_name != "write":
            if not phase.get("tiles_file"):
                errors.append(f"Stock control phase '{phase_name}' missing tiles_file.")
            if not phase.get("summary_file"):
                errors.append(f"Stock control phase '{phase_name}' missing summary_file.")

    valid_case = phases.get("stockpile-valid", {}).get("case")
    valid_errs = _validate_case_evidence(
        valid_case, 800, "stockpile-valid", require_pass=True, expected_occupied=False, require_adjacent=True
    )
    errors.extend(valid_errs)
    if not valid_errs:
        errors.extend(_validate_case_outcome(valid_case, "stockpile-valid", occupied=False, check_pre_click_funds=True))

    occupied_case = phases.get("stockpile-occupied", {}).get("case")
    occupied_errs = _validate_case_evidence(
        occupied_case, 800, "stockpile-occupied", require_pass=True, expected_occupied=True, require_adjacent=True
    )
    errors.extend(occupied_errs)
    if not occupied_errs:
        errors.extend(_validate_case_outcome(occupied_case, "stockpile-occupied", occupied=True, check_pre_click_funds=True))

    return len(errors) == 0, errors


def validate_width_comparison(widths_data):
    errors = []
    for width in COMPARISON_WIDTHS:
        width_key = str(width)
        entry = widths_data.get(width_key)
        if not isinstance(entry, dict):
            errors.append(f"Width {width_key}: missing comparison results.")
            continue
        phases = entry.get("phases", {})
        if not entry.get("map_sha256"):
            errors.append(f"Width {width_key}: missing map_sha256.")
        for phase_name in WIDTH_PHASES:
            if phase_name not in phases:
                errors.append(f"Width {width_key}: missing phase '{phase_name}'.")
                continue
            phase = phases[phase_name]
            if phase.get("exit_code") != 0:
                errors.append(f"Width {width_key} phase '{phase_name}' exited with {phase.get('exit_code')}.")
            if phase.get("parse_errors"):
                errors.append(f"Width {width_key} phase '{phase_name}' had parse errors: {phase['parse_errors']}")
            if phase_name != "write":
                if not phase.get("tiles_file"):
                    errors.append(f"Width {width_key} phase '{phase_name}' missing tiles_file.")
                if not phase.get("summary_file"):
                    errors.append(f"Width {width_key} phase '{phase_name}' missing summary_file.")
        cases = entry.get("cases", {})
        for phase_name, expected_cases in REQUIRED_PHASE_CASES.items():
            phase = phases.get(phase_name, {})
            phase_cases = (
                {phase_name: phase["case"]}
                if "case" in phase else phase.get("cases", {})
            )
            for case_name in expected_cases:
                case = phase_cases.get(case_name)
                if case is None or case_name not in cases:
                    errors.append(f"Width {width_key}: missing required case '{case_name}' from phase '{phase_name}'.")
                    continue
                expected_occ = True if case_name == "stockpile-occupied" else False
                require_adj = case_name in ("stockpile-valid", "stockpile-occupied", "stockpile-near-home")
                case_label = f"width {width_key} {case_name}"
                case_errs = _validate_case_evidence(
                    case, width, case_label,
                    require_pass=True, expected_occupied=expected_occ, require_adjacent=require_adj,
                )
                errors.extend(case_errs)
                if not case_errs:
                    errors.extend(_validate_case_outcome(
                        case, case_label, occupied=expected_occ,
                        check_pre_click_funds=(case_name in ("stockpile-valid", "stockpile-occupied")),
                    ))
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
    # Always copy both raw artifacts before parsing so partial or truncated output
    # from a timed-out helper is preserved intact.
    if grid.exists():
        tiles_copy = dest / f"{phase}-tiles.tsv"
        shutil.copyfile(grid, tiles_copy)
        details["tiles_file"] = tiles_copy.name
    if summary.exists():
        summary_copy = dest / f"{phase}-summary.tsv"
        shutil.copyfile(summary, summary_copy)
        details["summary_file"] = summary_copy.name

    parse_errors = []
    cases = {}
    if tiles_copy or summary_copy:
        cases, parse_errors = summarize_with_errors(tiles_copy, summary_copy)
        responses = {}
        for case_data in cases.values():
            for stage_name, value in case_data.get("action_results", {}).items():
                if stage_name != "before":
                    responses[stage_name] = value
        if responses:
            details["native_responses"] = responses
        if phase in cases and len(cases) == 1:
            details["case"] = cases[phase]
        elif cases:
            details["cases"] = cases
            if phase in cases:
                details["case"] = cases[phase]
    details["parse_errors"] = parse_errors
    return cases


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
                if (work / "six-keeps.map").is_file():
                    result["map_sha256"] = sha(work / "six-keeps.map")
        controls_valid, control_errors = validate_stock_controls(result)
        result["controls_valid"] = controls_valid
        result["control_errors"] = control_errors
        return result


def build_width_comparison(widths_data):
    case_names = list(REQUIRED_COMPARISON_CASES)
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
            collection = case.get("collection", {})
            per_width[width_key] = {
                "passed": case.get("passed"),
                "failure_reason": case.get("failure_reason", ""),
                "collection": collection if collection else None,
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
        "comparison_valid": False,
        "comparison_errors": [],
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
                cases = _collect_phase_artifacts(work, evidence, stage, phase_info)
                details["cases"].update(cases)
                if code and stage == "write":
                    break
            reference = work / "six-keeps.map"
            if reference.exists():
                details["map_sha256"] = sha(reference)
    result["comparison"] = build_width_comparison(result["widths"])
    comparison_valid, comparison_errors = validate_width_comparison(result["widths"])
    result["comparison_valid"] = comparison_valid
    result["comparison_errors"] = comparison_errors
    (output / "placement-result.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    return 0 if (controls_valid and comparison_valid) else 1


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
