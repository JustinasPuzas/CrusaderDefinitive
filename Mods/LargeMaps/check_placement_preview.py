"""Compare managed cursor inputs and native footprint readback in the private map engine."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

from probe import compile_engine, wide_environment
import Shared.game as _shared_game
from Shared.game import GAME_NAME, NATIVE_SHA256, find_game

NO_WINDOW = getattr(_shared_game, "NO_WINDOW", getattr(subprocess, "CREATE_NO_WINDOW", 0))

PLACEMENT_RADIUS = 12
PLACEMENT_SIDE = PLACEMENT_RADIUS * 2 + 1
EXPECTED_GRID_COORDS = frozenset(
    (dx, dy)
    for dy in range(-PLACEMENT_RADIUS, PLACEMENT_RADIUS + 1)
    for dx in range(-PLACEMENT_RADIUS, PLACEMENT_RADIUS + 1)
)
EXPECTED_GRID_SIZE = len(EXPECTED_GRID_COORDS)

TERRAIN_FIELDS = (
    ("height", "height"),
    ("groundHeight", "ground_height"),
    ("logic", "logic"),
    ("logic2", "logic2"),
    ("wall", "wall"),
    ("organism", "organism"),
)
REQUIRED_TILE_COLUMNS = (
    "case", "attempt", "mapper", "stage", "cursorX", "cursorY", "viewX", "viewY", "result",
    "dx", "dy", "packed", "structure", "construction", "alpha", "graphic",
    "height", "groundHeight", "logic", "logic2", "wall", "organism",
)
REQUIRED_SUMMARY_COLUMNS = (
    "case", "attempt", "checkpoint", "width", "seat", "mapper", "mapperSize",
    "cursorX", "cursorY", "viewX", "viewY", "attempts",
    "passed", "failureReason", "fundsSettled", "hoverCollected", "clickCollected", "clickSkippedReason",
    "startingStateValid", "clearFootprint", "ownedKeepAtCenter",
    "adjacentStockpile", "initialStockpiles",
    "hoverResult", "panResult", "alternateResult", "restoredResult", "clickResult",
    "previewImmediate", "previewSettled",
    "previewPanImmediate", "previewPan",
    "previewAlternateImmediate", "previewAlternate",
    "previewRestoredImmediate", "previewRestored",
    "hoverMutatedStructure",
    "clickImmediateStructureChanges", "clickAfterTickStructureChanges", "settledStructureChanges", "committedStructureTiles",
    "addedBuildings", "addedMatchingCount",
    "clockBefore", "goldBefore", "timberBefore", "stoneBefore",
    "clockAtClick", "goldAtClick", "timberAtClick", "stoneAtClick",
    "clockAfterTick", "goldAfterTick", "timberAfterTick", "stoneAfterTick",
    "clockAfter", "goldAfter", "timberAfter", "stoneAfter",
    "centerPacked", "centerStructureBefore", "centerStructureAfter", "centerHeight",
    "centerGroundHeight", "centerLogic", "centerLogic2", "centerWall", "centerOrganism",
    "stockStructureInitialNonZero", "stockPreviewChanges", "stockHoverStructureChanges", "stockStructureChanges",
    "observedStockStructureChanges", "observedWatchedStructureChanges",
    "watchedHoverStructureChanges", "watchedClickStructureChanges",
    "observedAddedBuildings", "observedInitialBuildingChanges", "initialBuildingChanges",
    "observedStockPreviewChanges", "observedStockPreviewMismatches", "observedStockPreviewPacked",
)
CHECKPOINT_ORDER = {
    "setup-failed": 0,
    "pre-activation": 1,
    "mapper-activation": 2,
    "mapper-activation-tick": 3,
    "before": 4,
    "hover-immediate": 5,
    "hover-after-tick": 6,
    "hover-after-pan-immediate": 7,
    "hover-after-pan": 8,
    "alternate-mapper-activation": 9,
    "hover-after-alternate-mapper-immediate": 10,
    "hover-after-alternate-mapper": 11,
    "restoring-mapper-activation": 12,
    "hover-after-restoring-mapper-immediate": 13,
    "hover-after-restoring-mapper": 14,
    "click-immediate": 15,
    "click-after-tick": 16,
    "placed": 17,
    "final": 18,
}
VALID_CHECKPOINTS = frozenset(CHECKPOINT_ORDER.keys())
REQUIRED_CONTROL_CHECKPOINTS = (
    "pre-activation",
    "mapper-activation",
    "before",
    "hover-immediate",
    "hover-after-tick",
    "click-immediate",
    "click-after-tick",
    "final",
)
REQUIRED_SEAM_CHECKPOINTS = (
    "pre-activation",
    "mapper-activation",
    "before",
    "hover-immediate",
    "hover-after-tick",
    "hover-after-pan-immediate",
    "hover-after-pan",
    "alternate-mapper-activation",
    "hover-after-alternate-mapper-immediate",
    "hover-after-alternate-mapper",
    "restoring-mapper-activation",
    "hover-after-restoring-mapper-immediate",
    "hover-after-restoring-mapper",
    "click-immediate",
    "click-after-tick",
    "placed",
    "final",
)
REQUIRED_CONTROL_STAGES = (
    "pre-activation",
    "mapper-activation",
    "before",
    "hover-immediate",
    "hover-after-tick",
    "click-immediate",
    "click-after-tick",
    "placed",
)
REQUIRED_SEAM_STAGES = (
    "pre-activation",
    "mapper-activation",
    "before",
    "hover-immediate",
    "hover-after-tick",
    "hover-after-pan-immediate",
    "hover-after-pan",
    "alternate-mapper-activation",
    "hover-after-alternate-mapper-immediate",
    "hover-after-alternate-mapper",
    "restoring-mapper-activation",
    "hover-after-restoring-mapper-immediate",
    "hover-after-restoring-mapper",
    "click-immediate",
    "click-after-tick",
    "placed",
)
ACTIVATION_ZERO_RESULT_STAGES_CONTROL = ("pre-activation", "mapper-activation", "before")
ACTIVATION_ZERO_RESULT_STAGES_SEAM = (
    "pre-activation",
    "mapper-activation",
    "before",
    "alternate-mapper-activation",
    "restoring-mapper-activation",
)
HOVER_STAGES_CONTROL = ("hover-immediate", "hover-after-tick")
HOVER_STAGES_SEAM = (
    "hover-immediate",
    "hover-after-tick",
    "hover-after-pan-immediate",
    "hover-after-pan",
    "hover-after-alternate-mapper-immediate",
    "hover-after-alternate-mapper",
    "hover-after-restoring-mapper-immediate",
    "hover-after-restoring-mapper",
)
REQUIRED_FUNDS_CHECKPOINTS = ("before", "at_click", "after_first_tick", "after_settle")
COMPARISON_WIDTHS = (800, 1600, 3200)
STOCK_CONTROL_PHASES = ("write", "stockpile-valid", "stockpile-occupied")
SEAM_CASES = frozenset((
    "stockpile-near-home",
    "hovel-west-of-seam",
    "hovel-east-of-seam",
    "granary-east-of-seam",
))
WIDTH_PHASES = (
    "write",
    "stockpile-valid",
    "stockpile-occupied",
    "stockpile-near-home",
    "hovel-west-of-seam",
    "hovel-east-of-seam",
    "granary-east-of-seam",
)
REQUIRED_PHASE_CASES = {
    "write": (),
    "stockpile-valid": ("stockpile-valid",),
    "stockpile-occupied": ("stockpile-occupied",),
    "stockpile-near-home": ("stockpile-near-home",),
    "hovel-west-of-seam": ("hovel-west-of-seam",),
    "hovel-east-of-seam": ("hovel-east-of-seam",),
    "granary-east-of-seam": ("granary-east-of-seam",),
}
CASE_OWNING_PHASE = {
    case_name: phase_name
    for phase_name, case_names in REQUIRED_PHASE_CASES.items()
    for case_name in case_names
}
REQUIRED_COMPARISON_CASES = (
    "stockpile-valid",
    "stockpile-occupied",
    "stockpile-near-home",
    "hovel-west-of-seam",
    "hovel-east-of-seam",
    "granary-east-of-seam",
)
EXPECTED_CASE_MAPPERS = {
    "stockpile-valid": 52,
    "stockpile-occupied": 52,
    "stockpile-near-home": 52,
    "hovel-west-of-seam": 54,
    "hovel-east-of-seam": 54,
    "granary-east-of-seam": 80,
}
EXPECTED_CASE_STRUCTURE_TYPES = {
    "stockpile-valid": 10,
    "stockpile-occupied": 10,
    "stockpile-near-home": 10,
    "hovel-west-of-seam": 1,
    "hovel-east-of-seam": 1,
    "granary-east-of-seam": 19,
}
EXPECTED_CASE_MAPPER_SIZES = {
    "stockpile-valid": 5,
    "stockpile-occupied": 5,
    "stockpile-near-home": 5,
    "hovel-west-of-seam": 4,
    "hovel-east-of-seam": 4,
    "granary-east-of-seam": 4,
}
PREVIEW_COUNT_KEYS_CONTROL = ("immediate_count", "settled_count")
PREVIEW_COUNT_KEYS_SEAM = (
    "immediate_count",
    "settled_count",
    "pan_immediate_count",
    "pan_count",
    "alternate_immediate_count",
    "alternate_count",
    "restored_immediate_count",
    "restored_count",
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


def _parse_initial_changes(text):
    if text is None:
        raise ValueError("missing initial building changes column")
    items = []
    for entry in text.split(";"):
        entry = entry.strip()
        if not entry:
            continue
        if entry.startswith("missing:"):
            payload = entry[len("missing:"):]
            parsed = _parse_buildings(payload)
            if len(parsed) != 1:
                raise ValueError(f"invalid missing initial building entry {entry!r}")
            items.append(entry)
        elif entry.startswith("mutated:"):
            payload = entry[len("mutated:"):]
            if "->" not in payload:
                raise ValueError(f"invalid mutated initial building entry {entry!r}")
            left, right = payload.split("->", 1)
            if len(_parse_buildings(left)) != 1 or len(_parse_buildings(right)) != 1:
                raise ValueError(f"invalid mutated initial building entry {entry!r}")
            items.append(entry)
        else:
            raise ValueError(f"invalid initial building change {entry!r}")
    return items


def _parse_packed_list(text):
    if text is None:
        raise ValueError("missing observedStockPreviewPacked column")
    items = []
    truncated = False
    for raw in text.split(";"):
        entry = raw.strip()
        if not entry:
            continue
        if entry.startswith("+"):
            rem = int(entry[1:])
            if rem <= 0:
                raise ValueError(f"invalid packed truncation marker {entry!r}")
            truncated = True
            continue
        val = int(entry)
        if val < 0:
            raise ValueError(f"negative packed index {val}")
        items.append(val)
    return items, truncated


def _iter_tsv_rows(path, parse_errors):
    """Stream plain tab-delimited rows line-by-line without csv field-size limits or escaping csv.Error."""
    try:
        with path.open("r", encoding="utf-8", errors="replace", newline=None) as source:
            for line_no, raw_line in enumerate(source, start=1):
                line = raw_line.rstrip("\r\n")
                if "\x00" in line:
                    parse_errors.append(f"{path.name} line {line_no}: NUL byte in TSV row")
                    if line_no == 1:
                        return
                    continue
                yield line_no, line.split("\t")
    except (OSError, UnicodeError) as exc:
        parse_errors.append(f"{path.name}: failed to read TSV ({exc})")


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
        if str(row.get("centerStructureAfter", "")).strip() != "":
            raise ValueError("centerStructureAfter populated without baseline center fields")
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


def _validate_header(fieldnames, required_cols, filename, parse_errors):
    if not fieldnames:
        parse_errors.append(f"{filename}: empty or missing TSV header")
        return None
    if len(set(fieldnames)) != len(fieldnames):
        parse_errors.append(f"{filename}: duplicate columns in TSV header")
        return None
    missing = [col for col in required_cols if col not in fieldnames]
    if missing:
        parse_errors.append(f"{filename}: missing required columns {missing}")
        return None
    return {name: idx for idx, name in enumerate(fieldnames)}


def parse_summary(summary_path, errors=None):
    records = {}
    if summary_path is None or not Path(summary_path).is_file():
        return records
    path = Path(summary_path)
    parse_errors = errors if errors is not None else []
    seen_keys = set()
    final_cases = set()
    attempt_checkpoints = {}
    attempt_max_order = {}
    case_attempts = {}
    row_iter = _iter_tsv_rows(path, parse_errors)
    first_item = next(row_iter, None)
    header = first_item[1] if first_item is not None else None
    col_index = _validate_header(header, REQUIRED_SUMMARY_COLUMNS, path.name, parse_errors)
    if col_index is None:
        return records
    expected_len = len(header)
    for line_no, values in row_iter:
        if len(values) != expected_len:
            parse_errors.append(
                f"{path.name} line {line_no}: truncated or unaligned summary row "
                f"(expected {expected_len} columns, got {len(values)})"
            )
            continue
        row = {name: values[idx] for name, idx in col_index.items()}
        try:
            case_name = row["case"].strip()
            if not case_name:
                raise ValueError("empty case name")
            attempt_id = _parse_int(row["attempt"])
            if attempt_id < 0:
                raise ValueError(f"negative attempt id {attempt_id}")
            checkpoint = row["checkpoint"].strip()
            if checkpoint not in VALID_CHECKPOINTS:
                raise ValueError(f"unknown checkpoint {checkpoint!r}")
            passed = _parse_opt_bool(row["passed"])
            if checkpoint not in ("final", "setup-failed") and passed is True:
                raise ValueError(f"non-final checkpoint {checkpoint!r} cannot report passed=true")
            if checkpoint in ("final", "setup-failed") and passed is None:
                raise ValueError(f"terminal checkpoint {checkpoint!r} missing boolean passed status")

            if case_name in final_cases:
                parse_errors.append(
                    f"{path.name} line {line_no}: summary row {checkpoint!r} appeared after final row for case {case_name!r}"
                )
                continue

            key = (case_name, attempt_id, checkpoint)
            if key in seen_keys:
                parse_errors.append(
                    f"{path.name} line {line_no}: duplicate summary checkpoint {key}"
                )
                continue
            seen_keys.add(key)

            attempt_key = (case_name, attempt_id)
            cp_order = CHECKPOINT_ORDER[checkpoint]
            prev_order = attempt_max_order.get(attempt_key, -1)
            if cp_order <= prev_order:
                parse_errors.append(
                    f"{path.name} line {line_no}: out-of-order summary checkpoint {checkpoint!r} "
                    f"for case {case_name!r} attempt {attempt_id}"
                )
                continue
            attempt_max_order[attempt_key] = cp_order

            if checkpoint == "final":
                final_cases.add(case_name)

            obs_prev_packed, obs_prev_trunc = _parse_packed_list(row["observedStockPreviewPacked"])
            record = {
                "attempt": attempt_id,
                "checkpoint": checkpoint,
                "width": _parse_int(row["width"]),
                "seat": _parse_int(row["seat"]),
                "mapper": _parse_int(row["mapper"]),
                "mapper_size": _parse_opt_int(row["mapperSize"]),
                "cursor": [_parse_int(row["cursorX"]), _parse_int(row["cursorY"])],
                "camera": [_parse_int(row["viewX"]), _parse_int(row["viewY"])],
                "attempts": _parse_int(row["attempts"]),
                "passed": passed,
                "failure_reason": row["failureReason"],
                "collection": {
                    "funds_settled": _parse_opt_bool(row["fundsSettled"]),
                    "hover_collected": _parse_bool(row["hoverCollected"]),
                    "click_collected": _parse_bool(row["clickCollected"]),
                    "click_skipped_reason": row["clickSkippedReason"],
                },
                "starting_state": {
                    "valid": _parse_opt_bool(row["startingStateValid"]),
                    "clear_footprint": _parse_opt_bool(row["clearFootprint"]),
                    "owned_keep_at_center": _parse_opt_bool(row["ownedKeepAtCenter"]),
                    "adjacent_stockpile": _parse_opt_bool(row["adjacentStockpile"]),
                    "initial_stockpiles": _parse_stockpiles(row["initialStockpiles"]),
                },
                "action_results_summary": {
                    "hover": _parse_opt_int(row["hoverResult"]),
                    "pan": _parse_opt_int(row["panResult"]),
                    "alternate": _parse_opt_int(row["alternateResult"]),
                    "restored": _parse_opt_int(row["restoredResult"]),
                    "click": _parse_opt_int(row["clickResult"]),
                },
                "preview_summary": {
                    "immediate_count": _parse_opt_int(row["previewImmediate"]),
                    "settled_count": _parse_opt_int(row["previewSettled"]),
                    "pan_immediate_count": _parse_opt_int(row["previewPanImmediate"]),
                    "pan_count": _parse_opt_int(row["previewPan"]),
                    "alternate_immediate_count": _parse_opt_int(row["previewAlternateImmediate"]),
                    "alternate_count": _parse_opt_int(row["previewAlternate"]),
                    "restored_immediate_count": _parse_opt_int(row["previewRestoredImmediate"]),
                    "restored_count": _parse_opt_int(row["previewRestored"]),
                    "hover_mutated_structure": _parse_opt_bool(row["hoverMutatedStructure"]),
                },
                "buildings": {
                    "added": _parse_buildings(row["addedBuildings"]),
                    "observed_added": _parse_buildings(row["observedAddedBuildings"]),
                    "observed_initial_changes": _parse_initial_changes(row["observedInitialBuildingChanges"]),
                    "initial_changes": _parse_initial_changes(row["initialBuildingChanges"]),
                    "added_matching_count": _parse_opt_int(row["addedMatchingCount"]),
                    "click_immediate_structure_changes": _parse_opt_int(row["clickImmediateStructureChanges"]),
                    "click_after_tick_structure_changes": _parse_opt_int(row["clickAfterTickStructureChanges"]),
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
                    "initial_non_zero_tiles": _parse_opt_int(row["stockStructureInitialNonZero"]),
                    "hover_preview_changes": _parse_opt_int(row["stockPreviewChanges"]),
                    "hover_structure_changes": _parse_opt_int(row["stockHoverStructureChanges"]),
                    "click_structure_changes": _parse_opt_int(row["stockStructureChanges"]),
                    "observed_structure_changes": _parse_opt_int(row["observedStockStructureChanges"]),
                    "observed_preview_changes": _parse_opt_int(row["observedStockPreviewChanges"]),
                    "observed_preview_mismatches": _parse_opt_int(row["observedStockPreviewMismatches"]),
                    "observed_preview_packed": obs_prev_packed,
                    "observed_preview_packed_truncated": obs_prev_trunc,
                },
                "watched_readback": {
                    "observed_structure_changes": _parse_opt_int(row["observedWatchedStructureChanges"]),
                    "hover_structure_changes": _parse_opt_int(row["watchedHoverStructureChanges"]),
                    "click_structure_changes": _parse_opt_int(row["watchedClickStructureChanges"]),
                },
            }
            attempt_checkpoints.setdefault(attempt_key, []).append(dict(record))
            case_attempts.setdefault(case_name, set()).add(attempt_id)
            existing = records.get(case_name)
            if existing is None or existing["checkpoint"] != "final" or checkpoint == "final":
                records[case_name] = record
        except (ValueError, TypeError, KeyError) as exc:
            parse_errors.append(f"{path.name} line {line_no}: malformed summary row ({exc})")
    for case_name, record in records.items():
        history = list(attempt_checkpoints.get((case_name, record["attempt"]), []))
        record["checkpoints"] = [cp["checkpoint"] for cp in history]
        record["checkpoint_records"] = history
        all_aids = sorted(case_attempts.get(case_name, {record["attempt"]}))
        record["attempt_histories"] = {
            str(aid): list(attempt_checkpoints.get((case_name, aid), []))
            for aid in all_aids
        }
    return records


def parse_tiles(tiles_path, errors=None):
    by_case = {}
    parse_errors = errors if errors is not None else []
    if tiles_path is None or not Path(tiles_path).is_file():
        return by_case
    path = Path(tiles_path)
    row_iter = _iter_tsv_rows(path, parse_errors)
    first_item = next(row_iter, None)
    header = first_item[1] if first_item is not None else None
    col_index = _validate_header(header, REQUIRED_TILE_COLUMNS, path.name, parse_errors)
    if col_index is None:
        return by_case
    expected_len = len(header)
    idx_case = col_index["case"]
    idx_attempt = col_index["attempt"]
    idx_mapper = col_index["mapper"]
    idx_stage = col_index["stage"]
    idx_cx = col_index["cursorX"]
    idx_cy = col_index["cursorY"]
    idx_vx = col_index["viewX"]
    idx_vy = col_index["viewY"]
    idx_res = col_index["result"]
    idx_dx = col_index["dx"]
    idx_dy = col_index["dy"]
    idx_packed = col_index["packed"]
    idx_struct = col_index["structure"]
    idx_const = col_index["construction"]
    idx_alpha = col_index["alpha"]
    idx_gfx = col_index["graphic"]
    idx_height = col_index["height"]
    idx_gheight = col_index["groundHeight"]
    idx_logic = col_index["logic"]
    idx_logic2 = col_index["logic2"]
    idx_wall = col_index["wall"]
    idx_org = col_index["organism"]

    for line_no, values in row_iter:
        if len(values) != expected_len:
            parse_errors.append(
                f"{path.name} line {line_no}: truncated or unaligned tile row "
                f"(expected {expected_len} columns, got {len(values)})"
            )
            continue
        try:
            case_name = values[idx_case].strip()
            stage_name = values[idx_stage].strip()
            if not case_name or not stage_name:
                raise ValueError("empty case or stage")
            attempt_id = int(values[idx_attempt])
            if attempt_id < 1:
                raise ValueError(f"invalid attempt id {attempt_id}")
            mapper = int(values[idx_mapper])
            cx, cy = int(values[idx_cx]), int(values[idx_cy])
            vx, vy = int(values[idx_vx]), int(values[idx_vy])
            result = int(values[idx_res])
            dx, dy = int(values[idx_dx]), int(values[idx_dy])
            if abs(dx) > PLACEMENT_RADIUS or abs(dy) > PLACEMENT_RADIUS:
                raise ValueError(f"tile offset ({dx},{dy}) outside [-{PLACEMENT_RADIUS},{PLACEMENT_RADIUS}]")
            tile = {
                "packed": int(values[idx_packed]),
                "structure": int(values[idx_struct]),
                "construction": int(values[idx_const]),
                "alpha": int(values[idx_alpha]),
                "graphic": int(values[idx_gfx]),
                "height": int(values[idx_height]),
                "ground_height": int(values[idx_gheight]),
                "logic": int(values[idx_logic]),
                "logic2": int(values[idx_logic2]),
                "wall": int(values[idx_wall]),
                "organism": int(values[idx_org]),
            }
            attempts_map = by_case.setdefault(case_name, {})
            stages_map = attempts_map.setdefault(attempt_id, {})
            stage_obj = stages_map.get(stage_name)
            if stage_obj is None:
                stage_obj = {
                    "tiles": {},
                    "meta": {
                        "mapper": mapper,
                        "cursor": [cx, cy],
                        "camera": [vx, vy],
                        "result": result,
                    },
                    "inconsistent_rows": 0,
                }
                stages_map[stage_name] = stage_obj
            else:
                meta = stage_obj["meta"]
                if (meta["mapper"] != mapper
                        or meta["cursor"] != [cx, cy]
                        or meta["camera"] != [vx, vy]
                        or meta["result"] != result):
                    stage_obj["inconsistent_rows"] += 1
                    parse_errors.append(
                        f"{path.name} line {line_no}: stage {stage_name!r} metadata drifted "
                        f"within case {case_name!r} attempt {attempt_id}"
                    )
            pos = (dx, dy)
            if pos in stage_obj["tiles"]:
                parse_errors.append(
                    f"{path.name} line {line_no}: duplicate coordinate {pos} in "
                    f"case {case_name!r} attempt {attempt_id} stage {stage_name!r}"
                )
                continue
            stage_obj["tiles"][pos] = tile
        except (ValueError, TypeError, KeyError) as exc:
            parse_errors.append(f"{path.name} line {line_no}: malformed tile row ({exc})")
    return by_case


def _packed_diamond_address(x, y, width):
    mid = width // 2
    if y < mid:
        row_start = y * (y + 1)
    else:
        k = y - mid
        row_start = mid * (mid + 1) + k * (2 * mid + 1 - k)
    left = mid - min(y + 1, width - y)
    return row_start + (x - left)


def configured_case_candidates(case_name, width, *, occupied=False):
    mid = width // 2
    start_x, start_y = mid - 35, mid - 26
    ctrl_cam = (start_x + 7, start_y - 4)
    if case_name == "stockpile-occupied" or occupied:
        return ((start_x, start_y, ctrl_cam[0], ctrl_cam[1]),)
    if case_name in ("stockpile-valid", "stockpile-near-home"):
        return ((ctrl_cam[0], ctrl_cam[1], ctrl_cam[0], ctrl_cam[1]),)
    if case_name == "hovel-west-of-seam":
        return (
            (mid - 12, mid + 10, mid - 12, mid + 10),
            (mid - 12, mid + 15, mid - 12, mid + 15),
        )
    if case_name == "hovel-east-of-seam":
        return (
            (mid + 12, mid + 10, mid + 12, mid + 10),
            (mid + 12, mid + 15, mid + 12, mid + 15),
        )
    if case_name == "granary-east-of-seam":
        return (
            (mid + 21, mid + 22, mid + 21, mid + 22),
            (mid + 27, mid + 22, mid + 27, mid + 22),
        )
    return ((ctrl_cam[0], ctrl_cam[1], ctrl_cam[0], ctrl_cam[1]),)


def configured_case_sites(case_name, width, *, occupied=False):
    return configured_case_candidates(case_name, width, occupied=occupied)[0]


def _allowed_case_sites(case_name, width, initial_stockpiles=None):
    if not _is_int(width) or width <= 0 or case_name not in EXPECTED_CASE_MAPPERS:
        return None
    sites = {(cx, cy) for cx, cy, _, _ in configured_case_candidates(case_name, width)}
    if case_name == "stockpile-near-home":
        for sp in (initial_stockpiles or ()):
            anchor = sp.get("anchor") if isinstance(sp, dict) else None
            if isinstance(anchor, list) and len(anchor) == 2 and all(_is_int(v) for v in anchor):
                ax, ay = anchor
                for radius in range(1, 10):
                    for ox, oy in ((1, 0), (0, 1), (-1, 0), (0, -1)):
                        sites.add((ax + ox * radius, ay + oy * radius))
    return sites


def _inspect_attempt_stages(stages, expected_width):
    stage_completeness = {}
    stage_meta = {}
    action_results = {}
    stage_construction_packed = {}
    pre_act = stages["pre-activation"]["tiles"] if "pre-activation" in stages else None
    before = stages["before"]["tiles"] if "before" in stages else None
    const_base = pre_act if pre_act is not None else before
    for stage_name, stage_obj in stages.items():
        tiles_map = stage_obj["tiles"]
        tile_count = len(tiles_map)
        complete = (
            tile_count == EXPECTED_GRID_SIZE
            and len(EXPECTED_GRID_COORDS.difference(tiles_map.keys())) == 0
            and stage_obj["inconsistent_rows"] == 0
        )
        packed_mismatches = None
        packed_samples = []
        if expected_width is not None:
            scx, scy = stage_obj["meta"]["cursor"]
            packed_mismatches = 0
            for (tdx, tdy), tval in tiles_map.items():
                wx, wy = scx + tdx, scy + tdy
                if not _inside_active_diamond(wx, wy, expected_width):
                    packed_mismatches += 1
                    if len(packed_samples) < 3:
                        packed_samples.append([tdx, tdy, tval["packed"], None])
                else:
                    exp_packed = _packed_diamond_address(wx, wy, expected_width)
                    if tval["packed"] != exp_packed:
                        packed_mismatches += 1
                        if len(packed_samples) < 3:
                            packed_samples.append([tdx, tdy, tval["packed"], exp_packed])
        stage_completeness[stage_name] = {
            "tile_count": tile_count,
            "expected_tiles": EXPECTED_GRID_SIZE,
            "complete_grid": complete,
            "missing_tiles": EXPECTED_GRID_SIZE - tile_count,
            "inconsistent_rows": stage_obj["inconsistent_rows"],
            "packed_address_checked_width": expected_width,
            "packed_address_mismatches": packed_mismatches,
            "packed_address_mismatch_samples": packed_samples,
        }
        stage_meta[stage_name] = dict(stage_obj["meta"])
        action_results[stage_name] = stage_obj["meta"]["result"]
        if const_base is not None:
            stage_construction_packed[stage_name] = sorted(
                tval["packed"]
                for pos, tval in tiles_map.items()
                if pos in const_base and tval["construction"] != const_base[pos]["construction"]
            )
    return stage_completeness, stage_meta, action_results, stage_construction_packed


def _summarize_attempt_tile_diffs(stages):
    pre_act = stages["pre-activation"]["tiles"] if "pre-activation" in stages else None
    before = stages["before"]["tiles"] if "before" in stages else None
    base = before if before is not None else pre_act
    act_diffs = {}
    if pre_act is not None:
        for act_stage in ("mapper-activation", "mapper-activation-tick", "before"):
            if act_stage in stages:
                table = stages[act_stage]["tiles"]
                act_diffs[act_stage] = sum(
                    1 for pos, tile in table.items()
                    if pos in pre_act and tile["structure"] != pre_act[pos]["structure"]
                )
    if before is not None:
        for act_stage in ("alternate-mapper-activation", "restoring-mapper-activation"):
            if act_stage in stages:
                table = stages[act_stage]["tiles"]
                act_diffs[act_stage] = sum(
                    1 for pos, tile in table.items()
                    if pos in before and tile["structure"] != before[pos]["structure"]
                )
    hover_diffs = {}
    click_diffs = {}
    if base is not None:
        for stage_name, stage_obj in stages.items():
            table = stage_obj["tiles"]
            if stage_name.startswith("hover"):
                hover_diffs[stage_name] = sum(
                    1 for pos, tile in table.items()
                    if pos in base and tile["structure"] != base[pos]["structure"]
                )
            elif stage_name in ("click-immediate", "click-after-tick", "placed"):
                click_diffs[stage_name] = sum(
                    1 for pos, tile in table.items()
                    if pos in base and tile["structure"] != base[pos]["structure"]
                )
    return act_diffs, hover_diffs, click_diffs


def _footprint_bounds(mapper_size):
    min_off = -(mapper_size // 2)
    max_off = min_off + mapper_size - 1
    return min_off, max_off


def _footprint_fits_window(mapper_size):
    if not _is_int(mapper_size) or mapper_size <= 0:
        return False
    min_off, max_off = _footprint_bounds(mapper_size)
    return min_off >= -PLACEMENT_RADIUS and max_off <= PLACEMENT_RADIUS


def _derive_clear_footprint(before_tiles, mapper_size):
    if before_tiles is None or not _footprint_fits_window(mapper_size):
        return None, None
    min_off, max_off = _footprint_bounds(mapper_size)
    blocked = []
    for dy in range(min_off, max_off + 1):
        for dx in range(min_off, max_off + 1):
            tile = before_tiles.get((dx, dy))
            if tile is None:
                return None, None
            if tile["structure"] != 0 or tile["wall"] != 0 or tile["organism"] != 0:
                blocked.append([dx, dy])
    return len(blocked) == 0, blocked


def _changed_structure_map(before_tiles, stage_tiles):
    if before_tiles is None or stage_tiles is None:
        return None
    changed = {}
    for pos, tile in sorted(stage_tiles.items(), key=lambda kv: (kv[0][1], kv[0][0])):
        if pos in before_tiles and tile["structure"] != before_tiles[pos]["structure"]:
            changed[f"{pos[0]},{pos[1]}"] = tile["structure"]
    return changed


def _build_hover_masks_and_preview(stages, activation_diffs):
    before = stages["before"]["tiles"] if "before" in stages else None
    masks = {}
    if before is not None:
        for method, stage_obj in stages.items():
            if not method.startswith("hover"):
                continue
            table = stage_obj["tiles"]
            masks[method] = {
                flag: compact([pos for pos, tile in table.items() if pos in before and tile[flag] != before[pos][flag]])
                for flag in ("construction", "alpha", "graphic", "structure")
            }

    def preview_union(stage_key):
        if stage_key not in masks:
            return None
        changed = set(tuple(p) for p in masks[stage_key]["construction"]["tiles"])
        changed.update(tuple(p) for p in masks[stage_key]["alpha"]["tiles"])
        return len(changed)

    raw_act_mut = any(cnt > 0 for cnt in activation_diffs.values()) if activation_diffs else False
    if masks or activation_diffs:
        raw_hover_mutated = any(layer["structure"]["count"] > 0 for layer in masks.values()) or raw_act_mut
    else:
        raw_hover_mutated = None
    raw_preview = {
        "immediate_count": preview_union("hover-immediate"),
        "settled_count": preview_union("hover-after-tick"),
        "pan_immediate_count": preview_union("hover-after-pan-immediate"),
        "pan_count": preview_union("hover-after-pan"),
        "alternate_immediate_count": preview_union("hover-after-alternate-mapper-immediate"),
        "alternate_count": preview_union("hover-after-alternate-mapper"),
        "restored_immediate_count": preview_union("hover-after-restoring-mapper-immediate"),
        "restored_count": preview_union("hover-after-restoring-mapper"),
        "hover_mutated_structure": raw_hover_mutated,
    }
    return masks, raw_preview


def _build_stockpile_grid_matches(before, summary_rec, resolved_cursor):
    if before is None or summary_rec is None or resolved_cursor is None:
        return None
    matches = []
    for sp in ((summary_rec.get("starting_state") or {}).get("initial_stockpiles") or ()):
        dx = sp["anchor"][0] - resolved_cursor[0]
        dy = sp["anchor"][1] - resolved_cursor[1]
        if abs(dx) <= PLACEMENT_RADIUS and abs(dy) <= PLACEMENT_RADIUS and (dx, dy) in before:
            matches.append({
                "id": sp["id"],
                "anchor": list(sp["anchor"]),
                "offset": [dx, dy],
                "observed_structure": before[(dx, dy)]["structure"],
            })
    return matches


def summarize_with_errors(tiles_path, summary_path=None):
    parse_errors = []
    by_case = parse_tiles(tiles_path, parse_errors)
    summaries = parse_summary(summary_path, parse_errors)
    results = {}
    all_cases = list(by_case.keys()) + [name for name in summaries if name not in by_case]
    for case_name in all_cases:
        meta = summaries.get(case_name)
        attempts_map = by_case.get(case_name, {})
        if meta is not None and meta["attempt"] > 0:
            selected_attempt = meta["attempt"]
        elif attempts_map:
            selected_attempt = max(attempts_map.keys())
        else:
            selected_attempt = meta["attempt"] if meta is not None else None
        stages = attempts_map.get(selected_attempt, {}) if selected_attempt is not None else {}

        summary_width = meta["width"] if meta is not None and _is_int(meta.get("width")) and meta["width"] > 0 else None
        stage_completeness, stage_meta, action_results, stage_construction_packed = _inspect_attempt_stages(
            stages, summary_width
        )

        # Retain all non-selected attempts from the same simulation (including full
        # stage completeness, packed-address verification, hover masks, raw preview,
        # center tile snapshots, and derived starting clearance) so incomplete or
        # inconsistent retry histories are preserved and rejected.
        attempt_histories = (meta.get("attempt_histories") or {}) if meta is not None else {}
        all_attempt_ids = sorted(set(attempts_map.keys()) | {int(k) for k in attempt_histories.keys()})
        prior_attempts = []
        for aid in all_attempt_ids:
            if aid == selected_attempt:
                continue
            cp_recs = list(attempt_histories.get(str(aid), []))
            last_pa = cp_recs[-1] if cp_recs else None
            a_stages = attempts_map.get(aid, {})
            a_width = (
                last_pa["width"]
                if last_pa is not None and _is_int(last_pa.get("width")) and last_pa["width"] > 0
                else summary_width
            )
            a_comp, a_meta, a_res, a_const_packed = _inspect_attempt_stages(a_stages, a_width)
            a_before = a_stages["before"]["tiles"] if "before" in a_stages else None
            a_placed = a_stages["placed"]["tiles"] if "placed" in a_stages else None
            a_mapper_size = last_pa.get("mapper_size") if last_pa is not None else None
            a_raw_clear, a_fp_blocked = _derive_clear_footprint(a_before, a_mapper_size)
            raw_act, raw_hov, raw_clk = _summarize_attempt_tile_diffs(a_stages)
            a_masks, a_raw_preview = _build_hover_masks_and_preview(a_stages, raw_act)
            a_identity = (
                a_meta.get("before")
                or a_meta.get("pre-activation")
                or (next(iter(a_meta.values())) if a_meta else None)
            )
            a_cursor = (
                list(a_identity["cursor"])
                if a_identity is not None
                else (list(last_pa["cursor"]) if last_pa is not None else None)
            )
            a_sp_matches = _build_stockpile_grid_matches(a_before, last_pa, a_cursor)
            prior_attempts.append({
                "attempt": aid,
                "checkpoints": [r["checkpoint"] for r in cp_recs],
                "checkpoint_records": cp_recs,
                "tile_stages": sorted(a_stages.keys()),
                "stage_completeness": a_comp,
                "stage_meta": a_meta,
                "action_results": a_res,
                "stage_construction_packed": a_const_packed,
                "hover": a_masks,
                "raw_preview": a_raw_preview,
                "tile_state": {
                    "center_before": dict(a_before[(0, 0)]) if (a_before is not None and (0, 0) in a_before) else None,
                    "center_after": dict(a_placed[(0, 0)]) if (a_placed is not None and (0, 0) in a_placed) else None,
                    "raw_clear_footprint": a_raw_clear,
                    "footprint_blocked_tiles": a_fp_blocked,
                    "initial_stockpile_grid_matches": a_sp_matches,
                },
                "raw_activation_diffs": raw_act,
                "raw_hover_structure_diffs": raw_hov,
                "raw_click_structure_diffs": raw_clk,
            })

        pre_act = stages["pre-activation"]["tiles"] if "pre-activation" in stages else None
        before = stages["before"]["tiles"] if "before" in stages else None
        placed = stages["placed"]["tiles"] if "placed" in stages else None
        clicked = stages["click-immediate"]["tiles"] if "click-immediate" in stages else None
        clicked_after_tick = stages["click-after-tick"]["tiles"] if "click-after-tick" in stages else None
        identity = (
            stage_meta.get("before")
            or stage_meta.get("pre-activation")
            or (next(iter(stage_meta.values())) if stage_meta else None)
        )

        activation_structure_diffs, _, _ = _summarize_attempt_tile_diffs(stages)
        masks, raw_preview = _build_hover_masks_and_preview(stages, activation_structure_diffs)
        raw_hover_mutated = raw_preview["hover_mutated_structure"]

        placed_tiles = (
            compact([
                pos for pos, tile in placed.items()
                if pos in before and tile["structure"] != before[pos]["structure"] and tile["structure"] > 0
            ])
            if placed is not None and before is not None else None
        )
        settled_structure_diff = (
            compact([
                pos for pos, tile in placed.items()
                if pos in before and tile["structure"] != before[pos]["structure"]
            ])
            if placed is not None and before is not None else None
        )
        placed_added_ids = (
            sorted({
                tile["structure"] for pos, tile in placed.items()
                if pos in before and tile["structure"] != before[pos]["structure"] and tile["structure"] > 0
            })
            if placed is not None and before is not None else None
        )
        placed_tiles_by_id = None
        if placed is not None and before is not None:
            by_sid = {}
            for pos, tile in placed.items():
                if pos in before and tile["structure"] != before[pos]["structure"] and tile["structure"] > 0:
                    by_sid.setdefault(str(tile["structure"]), []).append([pos[0], pos[1]])
            placed_tiles_by_id = {
                sid: sorted(pts, key=lambda p: (p[1], p[0]))
                for sid, pts in sorted(by_sid.items(), key=lambda kv: int(kv[0]))
            }
        click_imm_tiles = (
            compact([
                pos for pos, tile in clicked.items()
                if pos in before and tile["structure"] != before[pos]["structure"]
            ])
            if clicked is not None and before is not None else None
        )
        click_tick_tiles = (
            compact([
                pos for pos, tile in clicked_after_tick.items()
                if pos in before and tile["structure"] != before[pos]["structure"]
            ])
            if clicked_after_tick is not None and before is not None else None
        )
        click_imm_tiles_map = _changed_structure_map(before, clicked)
        click_tick_tiles_map = _changed_structure_map(before, clicked_after_tick)
        placed_tiles_map = _changed_structure_map(before, placed)

        raw_clear_fp, fp_blocked = _derive_clear_footprint(
            before, meta["mapper_size"] if meta is not None else None
        )
        resolved_cursor = list(identity["cursor"]) if identity else (list(meta["cursor"]) if meta is not None else None)
        stockpile_grid_matches = _build_stockpile_grid_matches(before, meta, resolved_cursor)

        # Prefer raw observed tile metrics over summary counts so a contradictory summary
        # can never mask a raw tile readback; reconciliation checks compare both explicitly.
        stock_hover_struct = (
            meta["stock_buffer_readback"]["hover_structure_changes"] if meta is not None else None
        )
        watched_hover_struct = (
            meta["watched_readback"]["hover_structure_changes"] if meta is not None else None
        )
        summary_hover_mut = (
            meta["preview_summary"]["hover_mutated_structure"] if meta is not None else None
        )
        if (raw_hover_mutated is not None or stock_hover_struct is not None
                or watched_hover_struct is not None or summary_hover_mut is not None):
            effective_hover_mut = bool(
                (raw_hover_mutated is True)
                or (stock_hover_struct is not None and stock_hover_struct > 0)
                or (watched_hover_struct is not None and watched_hover_struct > 0)
                or (summary_hover_mut is True)
            )
        else:
            effective_hover_mut = None

        preview_dict = {
            key: (
                raw_preview[key]
                if raw_preview[key] is not None
                else (meta["preview_summary"][key] if meta else None)
            )
            for key in PREVIEW_COUNT_KEYS_SEAM
        }
        preview_dict["hover_mutated_structure"] = effective_hover_mut

        entry = {
            "attempt": selected_attempt,
            "mapper": identity["mapper"] if identity else meta["mapper"],
            "cursor": list(identity["cursor"]) if identity else list(meta["cursor"]),
            "camera": list(identity["camera"]) if identity else list(meta["camera"]),
            "action_results": action_results,
            "stage_completeness": stage_completeness,
            "stage_meta": stage_meta,
            "stage_construction_packed": stage_construction_packed,
            "tile_state": {
                "center_before": dict(before[(0, 0)]) if (before is not None and (0, 0) in before) else None,
                "center_after": dict(placed[(0, 0)]) if (placed is not None and (0, 0) in placed) else None,
                "raw_clear_footprint": raw_clear_fp,
                "footprint_blocked_tiles": fp_blocked,
                "initial_stockpile_grid_matches": stockpile_grid_matches,
            },
            "placed": placed_tiles,
            "settled_structure_diff": settled_structure_diff,
            "placed_added_ids": placed_added_ids,
            "placed_tiles_by_id": placed_tiles_by_id,
            "placed_tiles_map": placed_tiles_map,
            "click_immediate": click_imm_tiles,
            "click_immediate_tiles": click_imm_tiles_map,
            "click_after_tick": click_tick_tiles,
            "click_after_tick_tiles": click_tick_tiles_map,
            "activation_structure_diffs": activation_structure_diffs,
            "hover": masks,
            "raw_preview": raw_preview,
            "preview": preview_dict,
            "prior_attempts": prior_attempts,
        }
        if meta is not None:
            entry["checkpoint"] = meta["checkpoint"]
            entry["checkpoints"] = meta["checkpoints"]
            entry["checkpoint_records"] = meta["checkpoint_records"]
            entry["width"] = meta["width"]
            entry["seat"] = meta["seat"]
            entry["mapper_size"] = meta["mapper_size"]
            entry["attempts"] = meta["attempts"]
            entry["passed"] = meta["passed"]
            entry["failure_reason"] = meta["failure_reason"]
            entry["collection"] = meta["collection"]
            entry["starting_state"] = meta["starting_state"]
            entry["summary_identity"] = {
                "mapper": meta["mapper"],
                "cursor": list(meta["cursor"]),
                "camera": list(meta["camera"]),
            }
            entry["action_results_summary"] = meta["action_results_summary"]
            entry["preview_summary"] = meta["preview_summary"]
            entry["funds"] = meta["funds"]
            entry["buildings"] = meta["buildings"]
            entry["center_summary"] = meta["center_summary"]
            entry["stock_buffer_readback"] = meta["stock_buffer_readback"]
            entry["watched_readback"] = meta["watched_readback"]
        results[case_name] = entry
    return results, parse_errors


def summarize(tiles_path, summary_path=None):
    results, _ = summarize_with_errors(tiles_path, summary_path)
    return results


def _is_int(value):
    return isinstance(value, int) and not isinstance(value, bool)


def _inside_active_diamond(x, y, width):
    if not (_is_int(x) and _is_int(y) and _is_int(width) and width > 0):
        return False
    if x < 0 or x >= width or y < 0 or y >= width:
        return False
    mid = width // 2
    left = mid - min(y + 1, width - y)
    return left <= x < width - left


def _inside_keep_margin(x, y, width):
    if not (_is_int(x) and _is_int(y) and _is_int(width) and width > 0):
        return False
    if y < 5 or y >= width - 5:
        return False
    mid = width // 2
    left = mid - min(y + 1, width - y)
    return left + 5 <= x < width - left - 5


def _sampling_window_in_bounds(x, y, width):
    if not _inside_keep_margin(x, y, width):
        return False
    for dy in range(-PLACEMENT_RADIUS, PLACEMENT_RADIUS + 1):
        for dx in range(-PLACEMENT_RADIUS, PLACEMENT_RADIUS + 1):
            if not _inside_active_diamond(x + dx, y + dy, width):
                return False
    return True


def _outside_footprint(tiles, min_off, max_off):
    return [
        [dx, dy] for dx, dy in tiles
        if not (min_off <= dx <= max_off and min_off <= dy <= max_off)
    ]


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


def _expected_footprint_packed_list(cursor, mapper_size, width):
    if (not isinstance(cursor, list) or len(cursor) != 2 or not all(_is_int(v) for v in cursor)
            or not _footprint_fits_window(mapper_size) or not _is_int(width) or width <= 0):
        return None
    min_off, max_off = _footprint_bounds(mapper_size)
    packed = []
    for dy in range(min_off, max_off + 1):
        for dx in range(min_off, max_off + 1):
            wx, wy = cursor[0] + dx, cursor[1] + dy
            if not _inside_active_diamond(wx, wy, width):
                return None
            packed.append(_packed_diamond_address(wx, wy, width))
    return sorted(packed)


def _reconcile_action_results(ars, action_results, label, *, extended_hover=False):
    errors = []
    if not isinstance(ars, dict):
        return [f"{label}: missing summary action results."]
    if not isinstance(action_results, dict):
        return [f"{label}: missing tile stage action results."]
    if not _is_int(ars.get("hover")):
        errors.append(f"{label}: missing integer summary hoverResult.")
    else:
        for st in ("hover-immediate", "hover-after-tick"):
            if st in action_results and action_results[st] != ars["hover"]:
                errors.append(f"{label}: stage {st!r} result {action_results[st]} != summary hoverResult {ars['hover']}.")
    if not _is_int(ars.get("click")):
        errors.append(f"{label}: missing integer summary clickResult.")
    else:
        for st in ("click-immediate", "click-after-tick", "placed"):
            if st in action_results and action_results[st] != ars["click"]:
                errors.append(f"{label}: stage {st!r} result {action_results[st]} != summary clickResult {ars['click']}.")
    if extended_hover:
        for key, stages_for_key in (
            ("pan", ("hover-after-pan-immediate", "hover-after-pan")),
            ("alternate", ("hover-after-alternate-mapper-immediate", "hover-after-alternate-mapper")),
            ("restored", ("hover-after-restoring-mapper-immediate", "hover-after-restoring-mapper")),
        ):
            if not _is_int(ars.get(key)):
                errors.append(f"{label}: missing integer summary {key}Result.")
            else:
                for st in stages_for_key:
                    if st in action_results and action_results[st] != ars[key]:
                        errors.append(f"{label}: stage {st!r} result {action_results[st]} != summary {key}Result {ars[key]}.")
    return errors


def _reconcile_center_summary(center_summary, tile_state, cursor, expected_width, label, *, require_after=True):
    errors = []
    if not isinstance(tile_state, dict) or tile_state.get("center_before") is None:
        return [f"{label}: missing center_before tile_state."]
    if require_after and tile_state.get("center_after") is None:
        return [f"{label}: missing center_after tile_state."]
    if not isinstance(center_summary, dict):
        return [f"{label}: missing summary center tile snapshot."]
    cb = tile_state["center_before"]
    ca = tile_state.get("center_after")
    cursor_ok = isinstance(cursor, list) and len(cursor) == 2 and all(_is_int(v) for v in cursor)
    if cursor_ok and _is_int(expected_width) and expected_width > 0 and _inside_active_diamond(cursor[0], cursor[1], expected_width):
        exp_center_packed = _packed_diamond_address(cursor[0], cursor[1], expected_width)
        if cb.get("packed") != exp_center_packed:
            errors.append(
                f"{label}: center_before.packed ({cb.get('packed')}) != "
                f"expected diamond address {exp_center_packed} for {cursor} at width {expected_width}."
            )
    if center_summary.get("packed") != cb.get("packed"):
        errors.append(f"{label}: centerPacked {center_summary.get('packed')} != tile {cb.get('packed')}.")
    if center_summary.get("structure_before") != cb.get("structure"):
        errors.append(f"{label}: centerStructureBefore {center_summary.get('structure_before')} != tile {cb.get('structure')}.")
    if require_after and center_summary.get("structure_after") != ca.get("structure"):
        errors.append(f"{label}: centerStructureAfter {center_summary.get('structure_after')} != tile {ca.get('structure')}.")
    for field in ("height", "ground_height", "logic", "logic2", "wall", "organism"):
        if center_summary.get(field) != cb.get(field):
            errors.append(f"{label}: summary center {field}={center_summary.get(field)} != tile {cb.get(field)}.")
    return errors


def _validate_stock_construction_checkpoint(
    rec, cp_name, label, *, expected_width, expected_occupied, resolved_size,
    expected_fp_packed, expected_fp_packed_set, hover_cp_set, stage_const_packed,
    expected_peak, require_full_hover_footprint=True,
):
    errors = []
    cp_stock = rec.get("stock_buffer_readback") or {}
    cp_obs_prev = cp_stock.get("observed_preview_changes")
    cp_obs_prev_mis = cp_stock.get("observed_preview_mismatches")
    cp_obs_prev_packed = cp_stock.get("observed_preview_packed")
    cp_obs_prev_trunc = bool(cp_stock.get("observed_preview_packed_truncated"))
    cp_peak_prev = cp_stock.get("hover_preview_changes")

    if not _is_int(cp_peak_prev):
        errors.append(f"{label} checkpoint {cp_name!r}: missing stockPreviewChanges.")
    if not _is_int(cp_obs_prev):
        errors.append(f"{label} checkpoint {cp_name!r}: missing observedStockPreviewChanges.")
    if not _is_int(cp_obs_prev_mis):
        errors.append(f"{label} checkpoint {cp_name!r}: missing observedStockPreviewMismatches.")
    elif cp_obs_prev_mis != 0:
        errors.append(
            f"{label} checkpoint {cp_name!r}: observedStockPreviewMismatches={cp_obs_prev_mis} "
            f"(changed={cp_obs_prev}, packed={cp_obs_prev_packed})."
        )
    if not isinstance(cp_obs_prev_packed, list):
        errors.append(f"{label} checkpoint {cp_name!r}: missing observedStockPreviewPacked list.")
    elif _is_int(cp_obs_prev):
        if cp_obs_prev_trunc:
            errors.append(
                f"{label} checkpoint {cp_name!r}: observedStockPreviewPacked was truncated "
                f"({cp_obs_prev} cells); cannot certify exact packed cells."
            )
        elif len(cp_obs_prev_packed) != cp_obs_prev:
            errors.append(
                f"{label} checkpoint {cp_name!r}: len(observedStockPreviewPacked) "
                f"({len(cp_obs_prev_packed)}) != observedStockPreviewChanges ({cp_obs_prev})."
            )
        if cp_obs_prev_packed != sorted(set(cp_obs_prev_packed)):
            errors.append(
                f"{label} checkpoint {cp_name!r}: observedStockPreviewPacked is not sorted unique."
            )

    new_peak = expected_peak
    if _is_int(cp_obs_prev):
        new_peak = cp_obs_prev if expected_peak is None else max(expected_peak, cp_obs_prev)
        if _is_int(cp_peak_prev) and cp_peak_prev != new_peak:
            errors.append(
                f"{label} checkpoint {cp_name!r}: stockPreviewChanges peak ({cp_peak_prev}) != "
                f"running peak of observedStockPreviewChanges ({new_peak})."
            )
        if expected_width != 800:
            if cp_obs_prev != 0 or cp_obs_prev_packed or (_is_int(cp_peak_prev) and cp_peak_prev != 0):
                errors.append(
                    f"{label} checkpoint {cp_name!r}: wide width {expected_width} wrote "
                    f"{cp_obs_prev} cells into stock construction layer (packed={cp_obs_prev_packed})."
                )
        else:
            stage_key = "placed" if cp_name == "final" else cp_name
            raw_const_packed = stage_const_packed.get(stage_key)
            if cp_name in ("mapper-activation", "mapper-activation-tick", "before") or expected_occupied is True:
                if cp_obs_prev != 0 or cp_obs_prev_packed:
                    errors.append(
                        f"{label} checkpoint {cp_name!r}: expected 0 stock construction changes, "
                        f"got {cp_obs_prev} (packed={cp_obs_prev_packed})."
                    )
                if isinstance(raw_const_packed, list) and raw_const_packed:
                    errors.append(
                        f"{label} checkpoint {cp_name!r}: expected 0 local construction diffs, "
                        f"got {len(raw_const_packed)}."
                    )
            elif expected_occupied is False:
                if isinstance(raw_const_packed, list) and not cp_obs_prev_trunc and cp_obs_prev_packed != raw_const_packed:
                    errors.append(
                        f"{label} checkpoint {cp_name!r}: width-800 stock construction packed cells "
                        f"({len(cp_obs_prev_packed)}) disagreed with local construction diffs ({len(raw_const_packed)})."
                    )
                if require_full_hover_footprint and cp_name in hover_cp_set and isinstance(expected_fp_packed, list):
                    if cp_obs_prev != len(expected_fp_packed) or (not cp_obs_prev_trunc and cp_obs_prev_packed != expected_fp_packed):
                        errors.append(
                            f"{label} checkpoint {cp_name!r}: width-800 hover stock construction packed cells "
                            f"(count={cp_obs_prev}) disagreed with expected {resolved_size}x{resolved_size} footprint."
                        )
                elif isinstance(expected_fp_packed, list) and not cp_obs_prev_trunc:
                    outside_packed = [p for p in cp_obs_prev_packed if p not in expected_fp_packed_set]
                    if outside_packed:
                        errors.append(
                            f"{label} checkpoint {cp_name!r}: width-800 stock construction wrote outside "
                            f"permitted footprint: {outside_packed[:5]}."
                        )
    return errors, new_peak


def _validate_checkpoint_sequence(
    records, terminal_rec, label, *, expected_cps, expected_width, expected_seat,
    expected_mapper, expected_mapper_size, extended_hover, expected_occupied,
    stage_const_packed, mode="winning",
):
    """Shared progressive checkpoint validator for winning and prior retry attempts."""
    errors = []
    if not isinstance(records, list) or not records:
        return [f"{label}: missing retained checkpoint_records."]
    observed_cps = [rec.get("checkpoint") for rec in records]
    if observed_cps != expected_cps:
        errors.append(f"{label}: expected checkpoint sequence {expected_cps}, got {observed_cps}.")

    is_winning = mode == "winning"
    is_blocked = mode == "prior-blocked-start"
    is_clean_refusal = mode == "prior-clean-refusal"

    term_attempt = terminal_rec.get("attempt")
    term_width = terminal_rec.get("width")
    term_seat = terminal_rec.get("seat")
    term_id = terminal_rec.get("summary_identity") if is_winning else terminal_rec
    term_mapper = (term_id or {}).get("mapper")
    term_cursor = (term_id or {}).get("cursor")
    term_camera = (term_id or {}).get("camera")
    term_size = terminal_rec.get("mapper_size")
    term_starting = terminal_rec.get("starting_state") or {}
    term_ars = terminal_rec.get("action_results_summary") or {}
    term_ps = terminal_rec.get("preview_summary") or {}
    term_funds = terminal_rec.get("funds") or {}
    term_buildings = terminal_rec.get("buildings") or {}
    term_center = terminal_rec.get("center_summary") or {}
    term_stock = terminal_rec.get("stock_buffer_readback") or {}
    term_watched = terminal_rec.get("watched_readback") or {}
    term_collection = terminal_rec.get("collection") or {}

    resolved_size = expected_mapper_size if _is_int(expected_mapper_size) else term_size
    expected_fp_packed = (
        _expected_footprint_packed_list(term_cursor, resolved_size, expected_width)
        if expected_width == 800 and expected_occupied is False else []
    )
    expected_fp_packed_set = set(expected_fp_packed) if isinstance(expected_fp_packed, list) else set()
    hover_cp_set = set(HOVER_STAGES_SEAM if extended_hover else HOVER_STAGES_CONTROL)

    prev_click_stock = None
    prev_click_obs_stock = None
    expected_click_stock_peak = None
    expected_click_watched_peak = None
    expected_stock_preview_peak = None
    prev_added_matching = None
    prev_added_count = None
    prev_added_items = []
    final_added_list = list(term_buildings.get("added") or [])
    final_added_ids = [b.get("id") for b in final_added_list if isinstance(b, dict) and _is_int(b.get("id"))]
    if len(set(final_added_ids)) != len(final_added_ids):
        errors.append(f"{label}: final buildings.added contains duplicate building IDs (slot reuse): {final_added_list}.")
    final_added_by_id = {
        b["id"]: b for b in final_added_list
        if isinstance(b, dict) and _is_int(b.get("id"))
    }

    for rec in records:
        cp_name = rec.get("checkpoint")
        cp_order = CHECKPOINT_ORDER.get(cp_name, -1)
        if not is_winning and cp_name in ("final", "setup-failed"):
            errors.append(f"{label} checkpoint {cp_name!r}: emitted terminal checkpoint before retry.")
        if rec.get("attempt") != term_attempt:
            errors.append(f"{label} checkpoint {cp_name!r}: attempt {rec.get('attempt')} != {term_attempt}.")
        if rec.get("width") != expected_width or rec.get("width") != term_width:
            errors.append(f"{label} checkpoint {cp_name!r}: width {rec.get('width')} != {expected_width}.")
        if expected_seat is not None and rec.get("seat") != expected_seat:
            errors.append(f"{label} checkpoint {cp_name!r}: seat {rec.get('seat')} != {expected_seat}.")
        elif rec.get("seat") != term_seat:
            errors.append(f"{label} checkpoint {cp_name!r}: seat {rec.get('seat')} != {term_seat}.")
        if _is_int(expected_mapper) and rec.get("mapper") != expected_mapper:
            errors.append(f"{label} checkpoint {cp_name!r}: mapper {rec.get('mapper')} != expected {expected_mapper}.")
        elif rec.get("mapper") != term_mapper:
            errors.append(f"{label} checkpoint {cp_name!r}: mapper {rec.get('mapper')} != {term_mapper}.")
        if rec.get("cursor") != term_cursor:
            errors.append(f"{label} checkpoint {cp_name!r}: cursor {rec.get('cursor')} != {term_cursor}.")
        if rec.get("camera") != term_camera:
            errors.append(f"{label} checkpoint {cp_name!r}: camera {rec.get('camera')} != {term_camera}.")
        if rec.get("mapper_size") is not None and rec.get("mapper_size") != term_size:
            errors.append(f"{label} checkpoint {cp_name!r}: mapper_size {rec.get('mapper_size')} != {term_size}.")

        cp_col = rec.get("collection") or {}
        if cp_col.get("funds_settled") is not None and cp_col.get("funds_settled") != term_collection.get("funds_settled"):
            errors.append(f"{label} checkpoint {cp_name!r}: funds_settled disagrees with attempt terminal record.")
        if is_winning:
            if rec.get("passed") is False and terminal_rec.get("passed") is True:
                errors.append(f"{label} checkpoint {cp_name!r}: recorded passed=false later overridden by final passed=true.")
            if rec.get("failure_reason") and not terminal_rec.get("failure_reason"):
                errors.append(f"{label} checkpoint {cp_name!r}: recorded failure_reason {rec.get('failure_reason')!r} later cleared.")
            if cp_col.get("click_skipped_reason") and not term_collection.get("click_skipped_reason"):
                errors.append(
                    f"{label} checkpoint {cp_name!r}: recorded click_skipped_reason "
                    f"{cp_col.get('click_skipped_reason')!r} later cleared."
                )

        cp_start = rec.get("starting_state") or {}
        for key in ("valid", "clear_footprint", "owned_keep_at_center", "adjacent_stockpile"):
            if cp_start.get(key) is not None and cp_start.get(key) != term_starting.get(key):
                errors.append(f"{label} checkpoint {cp_name!r}: starting_state.{key} disagrees with attempt terminal record.")
        if cp_name != "setup-failed" and cp_start.get("initial_stockpiles") != term_starting.get("initial_stockpiles"):
            errors.append(f"{label} checkpoint {cp_name!r}: initial_stockpiles disagrees with attempt terminal record.")

        cp_ars = rec.get("action_results_summary") or {}
        for key in ("hover", "pan", "alternate", "restored", "click"):
            if cp_ars.get(key) is not None and cp_ars.get(key) != term_ars.get(key):
                errors.append(
                    f"{label} checkpoint {cp_name!r}: action_results_summary.{key} ({cp_ars.get(key)}) "
                    f"!= terminal ({term_ars.get(key)})."
                )

        cp_ps = rec.get("preview_summary") or {}
        for key in PREVIEW_COUNT_KEYS_SEAM:
            if cp_ps.get(key) is not None and cp_ps.get(key) != term_ps.get(key):
                errors.append(
                    f"{label} checkpoint {cp_name!r}: preview_summary.{key} ({cp_ps.get(key)}) "
                    f"!= terminal ({term_ps.get(key)})."
                )
        if cp_ps.get("hover_mutated_structure") is True and term_ps.get("hover_mutated_structure") is not True:
            errors.append(f"{label} checkpoint {cp_name!r}: recorded hover_mutated_structure=true later cleared.")

        cp_funds = rec.get("funds") or {}
        for key in REQUIRED_FUNDS_CHECKPOINTS:
            if cp_funds.get(key) is not None and cp_funds.get(key) != term_funds.get(key):
                errors.append(f"{label} checkpoint {cp_name!r}: funds.{key} disagrees with attempt terminal record.")

        cp_bld = rec.get("buildings") or {}
        for key in ("click_immediate_structure_changes", "click_after_tick_structure_changes",
                    "settled_structure_changes", "committed_structure_tiles"):
            if cp_bld.get(key) is not None and cp_bld.get(key) != term_buildings.get(key):
                errors.append(f"{label} checkpoint {cp_name!r}: buildings.{key} disagrees with attempt terminal record.")
        cp_added_match = cp_bld.get("added_matching_count")
        final_added_match = term_buildings.get("added_matching_count")
        if _is_int(cp_added_match):
            if prev_added_matching is not None and cp_added_match < prev_added_matching:
                errors.append(
                    f"{label} checkpoint {cp_name!r}: added_matching_count ({cp_added_match}) "
                    f"decreased from prior checkpoint ({prev_added_matching})."
                )
            if _is_int(final_added_match) and cp_added_match > final_added_match:
                errors.append(
                    f"{label} checkpoint {cp_name!r}: added_matching_count ({cp_added_match}) "
                    f"exceeds terminal ({final_added_match})."
                )
            if cp_order >= CHECKPOINT_ORDER["placed"] and cp_added_match != final_added_match:
                errors.append(f"{label} checkpoint {cp_name!r}: buildings.added_matching_count disagrees with terminal.")
            prev_added_matching = cp_added_match
        cp_added = cp_bld.get("added") or []
        cp_obs_added = cp_bld.get("observed_added") or []
        cp_obs_init_changes = cp_bld.get("observed_initial_changes") or []
        cp_init_changes = cp_bld.get("initial_changes") or []
        if cp_obs_init_changes:
            errors.append(f"{label} checkpoint {cp_name!r}: unexpected observed_initial_changes ({cp_obs_init_changes}).")
        if cp_init_changes:
            errors.append(f"{label} checkpoint {cp_name!r}: unexpected initial_changes ({cp_init_changes}).")
        if cp_order >= CHECKPOINT_ORDER["click-immediate"]:
            cp_added_ids = [b.get("id") for b in cp_added if isinstance(b, dict) and _is_int(b.get("id"))]
            if len(set(cp_added_ids)) != len(cp_added_ids):
                errors.append(f"{label} checkpoint {cp_name!r}: buildings.added contains duplicate building IDs: {cp_added}.")
            if cp_obs_added != cp_added:
                errors.append(
                    f"{label} checkpoint {cp_name!r}: live observed_added ({cp_obs_added}) "
                    f"disagrees with cumulative buildings.added ({cp_added})."
                )
            if prev_added_count is not None and len(cp_added) < prev_added_count:
                errors.append(
                    f"{label} checkpoint {cp_name!r}: buildings.added shrank from {prev_added_count} to {len(cp_added)}."
                )
            for prior_b in prev_added_items:
                if prior_b not in cp_obs_added:
                    errors.append(
                        f"{label} checkpoint {cp_name!r}: previously observed building {prior_b} disappeared or mutated."
                    )
            for b in cp_added:
                bid = b.get("id") if isinstance(b, dict) else None
                if bid not in final_added_by_id or final_added_by_id[bid] != b:
                    errors.append(
                        f"{label} checkpoint {cp_name!r}: building {b} missing or altered in terminal buildings.added."
                    )
            if cp_order >= CHECKPOINT_ORDER["placed"] and cp_added != term_buildings.get("added"):
                errors.append(f"{label} checkpoint {cp_name!r}: buildings.added disagrees with terminal.")
            if is_clean_refusal and (cp_added or cp_obs_added):
                errors.append(f"{label} checkpoint {cp_name!r}: clean-refusal retry added buildings ({cp_added}).")
            prev_added_count = len(cp_added)
            prev_added_items = list(cp_added)
        elif cp_added or cp_obs_added:
            errors.append(
                f"{label} checkpoint {cp_name!r}: unexpected buildings added before click "
                f"(added={cp_added}, observed={cp_obs_added})."
            )

        cp_center = rec.get("center_summary")
        if isinstance(cp_center, dict) and isinstance(term_center, dict):
            center_keys = (
                ("packed", "structure_before")
                if cp_name in ("pre-activation", "mapper-activation", "mapper-activation-tick")
                else tuple(cp_center.keys())
            )
            for key in center_keys:
                val = cp_center.get(key)
                if val is not None and val != term_center.get(key):
                    errors.append(f"{label} checkpoint {cp_name!r}: center_summary.{key} disagrees with terminal.")

        cp_stock = rec.get("stock_buffer_readback") or {}
        cp_watched = rec.get("watched_readback") or {}
        if (cp_stock.get("initial_non_zero_tiles") is not None
                and cp_stock.get("initial_non_zero_tiles") != term_stock.get("initial_non_zero_tiles")):
            errors.append(f"{label} checkpoint {cp_name!r}: stock initial_non_zero_tiles disagrees with terminal.")
        for mono_key in ("hover_preview_changes", "hover_structure_changes"):
            cval = cp_stock.get(mono_key)
            fval = term_stock.get(mono_key)
            if _is_int(cval) and _is_int(fval) and cval > fval:
                errors.append(f"{label} checkpoint {cp_name!r}: stock {mono_key} ({cval}) decreased to terminal ({fval}).")
        cp_obs_stock = cp_stock.get("observed_structure_changes")
        cp_obs_watched = cp_watched.get("observed_structure_changes")
        cp_watched_hover = cp_watched.get("hover_structure_changes")
        cp_watched_click = cp_watched.get("click_structure_changes")
        if _is_int(cp_watched_hover) and _is_int(term_watched.get("hover_structure_changes")):
            if cp_watched_hover > term_watched["hover_structure_changes"]:
                errors.append(
                    f"{label} checkpoint {cp_name!r}: watched hover_structure_changes ({cp_watched_hover}) "
                    f"decreased to terminal ({term_watched['hover_structure_changes']})."
                )
        cp_click_stock = cp_stock.get("click_structure_changes")
        final_click_stock = term_stock.get("click_structure_changes")
        if _is_int(cp_click_stock):
            if prev_click_stock is not None and cp_click_stock < prev_click_stock:
                errors.append(
                    f"{label} checkpoint {cp_name!r}: stock click_structure_changes ({cp_click_stock}) "
                    f"decreased from prior checkpoint ({prev_click_stock})."
                )
            if _is_int(final_click_stock) and cp_click_stock > final_click_stock:
                errors.append(
                    f"{label} checkpoint {cp_name!r}: stock click_structure_changes ({cp_click_stock}) "
                    f"decreased to terminal ({final_click_stock})."
                )
            if cp_order >= CHECKPOINT_ORDER["placed"] and cp_click_stock != final_click_stock:
                errors.append(f"{label} checkpoint {cp_name!r}: stock click_structure_changes disagrees with terminal.")
            prev_click_stock = cp_click_stock

        # Affirmative progressive field requirements shared across winning and prior attempts.
        if cp_order >= CHECKPOINT_ORDER["pre-activation"]:
            if cp_col.get("funds_settled") is not True:
                errors.append(f"{label} checkpoint {cp_name!r}: funds_settled must be true.")
            if not _valid_funds_snapshot(cp_funds.get("before")):
                errors.append(f"{label} checkpoint {cp_name!r}: missing funds.before snapshot.")
            if not _is_int(cp_stock.get("initial_non_zero_tiles")):
                errors.append(f"{label} checkpoint {cp_name!r}: missing stock initial_non_zero_tiles.")
            if not isinstance(cp_center, dict) or not _is_int(cp_center.get("packed")) or not _is_int(cp_center.get("structure_before")):
                errors.append(f"{label} checkpoint {cp_name!r}: missing baseline center_summary.")
        if cp_order < CHECKPOINT_ORDER["click-immediate"]:
            if cp_col.get("hover_collected") is not False or cp_col.get("click_collected") is not False:
                errors.append(f"{label} checkpoint {cp_name!r}: premature hover_collected/click_collected.")
        if cp_order >= CHECKPOINT_ORDER["mapper-activation"]:
            if not _is_int(rec.get("mapper_size")) or rec["mapper_size"] <= 0:
                errors.append(f"{label} checkpoint {cp_name!r}: missing positive mapper_size.")
            elif _is_int(expected_mapper_size) and rec["mapper_size"] != expected_mapper_size:
                errors.append(
                    f"{label} checkpoint {cp_name!r}: mapper_size {rec['mapper_size']} != expected {expected_mapper_size}."
                )
            if cp_ps.get("hover_mutated_structure") is not False:
                errors.append(f"{label} checkpoint {cp_name!r}: expected hover_mutated_structure=false.")
            if cp_stock.get("hover_structure_changes") != 0:
                errors.append(f"{label} checkpoint {cp_name!r}: expected stock hover_structure_changes=0.")
            if not _is_int(cp_obs_stock):
                errors.append(f"{label} checkpoint {cp_name!r}: missing observedStockStructureChanges.")
            if not _is_int(cp_obs_watched):
                errors.append(f"{label} checkpoint {cp_name!r}: missing observedWatchedStructureChanges.")
            if cp_watched_hover != 0:
                errors.append(f"{label} checkpoint {cp_name!r}: expected watchedHoverStructureChanges=0, got {cp_watched_hover!r}.")
            sc_errs, expected_stock_preview_peak = _validate_stock_construction_checkpoint(
                rec, cp_name, label,
                expected_width=expected_width,
                expected_occupied=expected_occupied,
                resolved_size=resolved_size,
                expected_fp_packed=expected_fp_packed,
                expected_fp_packed_set=expected_fp_packed_set,
                hover_cp_set=hover_cp_set,
                stage_const_packed=stage_const_packed,
                expected_peak=expected_stock_preview_peak,
                require_full_hover_footprint=is_winning,
            )
            errors.extend(sc_errs)
            if cp_order < CHECKPOINT_ORDER["click-immediate"]:
                if _is_int(cp_obs_stock) and cp_obs_stock != 0:
                    errors.append(f"{label} checkpoint {cp_name!r}: expected pre-click observedStockStructureChanges=0, got {cp_obs_stock}.")
                if _is_int(cp_obs_watched) and cp_obs_watched != 0:
                    errors.append(f"{label} checkpoint {cp_name!r}: expected pre-click observedWatchedStructureChanges=0, got {cp_obs_watched}.")
        if cp_order >= CHECKPOINT_ORDER["before"]:
            want_valid_start = False if is_blocked else True
            if cp_start.get("valid") is not want_valid_start:
                errors.append(
                    f"{label} checkpoint {cp_name!r}: expected starting_state.valid={want_valid_start}, "
                    f"got {cp_start.get('valid')!r}."
                )
            for s_key in ("clear_footprint", "owned_keep_at_center", "adjacent_stockpile"):
                if not isinstance(cp_start.get(s_key), bool):
                    errors.append(f"{label} checkpoint {cp_name!r}: missing boolean starting_state.{s_key}.")
        if cp_order >= CHECKPOINT_ORDER["hover-immediate"]:
            if not _is_int(cp_ars.get("hover")):
                errors.append(f"{label} checkpoint {cp_name!r}: missing hoverResult.")
            if not _is_int(cp_ps.get("immediate_count")):
                errors.append(f"{label} checkpoint {cp_name!r}: missing previewImmediate.")
            if not _is_int(cp_stock.get("hover_preview_changes")):
                errors.append(f"{label} checkpoint {cp_name!r}: missing stockPreviewChanges.")
            elif expected_width != 800 and cp_stock["hover_preview_changes"] != 0:
                errors.append(
                    f"{label} checkpoint {cp_name!r}: wide width {expected_width} wrote "
                    f"{cp_stock['hover_preview_changes']} preview tiles into stock construction layer."
                )
        if cp_order >= CHECKPOINT_ORDER["hover-after-tick"]:
            if not _is_int(cp_ps.get("settled_count")):
                errors.append(f"{label} checkpoint {cp_name!r}: missing previewSettled.")
        if extended_hover:
            if cp_order >= CHECKPOINT_ORDER["hover-after-pan-immediate"]:
                if not _is_int(cp_ars.get("pan")) or not _is_int(cp_ps.get("pan_immediate_count")):
                    errors.append(f"{label} checkpoint {cp_name!r}: missing panResult/previewPanImmediate.")
            if cp_order >= CHECKPOINT_ORDER["hover-after-pan"]:
                if not _is_int(cp_ps.get("pan_count")):
                    errors.append(f"{label} checkpoint {cp_name!r}: missing previewPan.")
            if cp_order >= CHECKPOINT_ORDER["hover-after-alternate-mapper-immediate"]:
                if not _is_int(cp_ars.get("alternate")) or not _is_int(cp_ps.get("alternate_immediate_count")):
                    errors.append(f"{label} checkpoint {cp_name!r}: missing alternateResult/previewAlternateImmediate.")
            if cp_order >= CHECKPOINT_ORDER["hover-after-alternate-mapper"]:
                if not _is_int(cp_ps.get("alternate_count")):
                    errors.append(f"{label} checkpoint {cp_name!r}: missing previewAlternate.")
            if cp_order >= CHECKPOINT_ORDER["hover-after-restoring-mapper-immediate"]:
                if not _is_int(cp_ars.get("restored")) or not _is_int(cp_ps.get("restored_immediate_count")):
                    errors.append(f"{label} checkpoint {cp_name!r}: missing restoredResult/previewRestoredImmediate.")
            if cp_order >= CHECKPOINT_ORDER["hover-after-restoring-mapper"]:
                if not _is_int(cp_ps.get("restored_count")):
                    errors.append(f"{label} checkpoint {cp_name!r}: missing previewRestored.")
        if cp_order >= CHECKPOINT_ORDER["click-immediate"]:
            if cp_col.get("hover_collected") is not True:
                errors.append(f"{label} checkpoint {cp_name!r}: expected hover_collected=true.")
            if cp_order < CHECKPOINT_ORDER["placed"] and cp_col.get("click_collected") is not False:
                errors.append(f"{label} checkpoint {cp_name!r}: premature click_collected=true.")
            if not _is_int(cp_ars.get("click")):
                errors.append(f"{label} checkpoint {cp_name!r}: missing clickResult.")
            if not _is_int(cp_bld.get("click_immediate_structure_changes")):
                errors.append(f"{label} checkpoint {cp_name!r}: missing clickImmediateStructureChanges.")
            elif is_clean_refusal and cp_bld["click_immediate_structure_changes"] != 0:
                errors.append(f"{label} checkpoint {cp_name!r}: clean-refusal clickImmediateStructureChanges != 0.")
            if not _is_int(cp_bld.get("added_matching_count")):
                errors.append(f"{label} checkpoint {cp_name!r}: missing buildings.added_matching_count.")
            elif is_clean_refusal and cp_bld["added_matching_count"] != 0:
                errors.append(f"{label} checkpoint {cp_name!r}: clean-refusal added_matching_count != 0.")
            if not _is_int(cp_stock.get("click_structure_changes")):
                errors.append(f"{label} checkpoint {cp_name!r}: missing stockStructureChanges.")
            elif is_clean_refusal and cp_stock["click_structure_changes"] != 0:
                errors.append(f"{label} checkpoint {cp_name!r}: clean-refusal stockStructureChanges != 0.")
            if not _is_int(cp_watched_click):
                errors.append(f"{label} checkpoint {cp_name!r}: missing watchedClickStructureChanges.")
            if not _valid_funds_snapshot(cp_funds.get("at_click")):
                errors.append(f"{label} checkpoint {cp_name!r}: missing funds.at_click snapshot.")
            if _is_int(cp_obs_stock):
                expected_click_stock_peak = (
                    cp_obs_stock if expected_click_stock_peak is None
                    else max(expected_click_stock_peak, cp_obs_stock)
                )
                if _is_int(cp_click_stock) and cp_click_stock != expected_click_stock_peak:
                    errors.append(
                        f"{label} checkpoint {cp_name!r}: stock click peak ({cp_click_stock}) != "
                        f"running peak of observed stock diffs ({expected_click_stock_peak})."
                    )
                if prev_click_obs_stock is not None and cp_obs_stock < prev_click_obs_stock:
                    errors.append(
                        f"{label} checkpoint {cp_name!r}: observedStockStructureChanges dropped from "
                        f"{prev_click_obs_stock} to {cp_obs_stock} (transient stock write)."
                    )
                prev_click_obs_stock = cp_obs_stock
                if is_clean_refusal:
                    if cp_obs_stock != 0:
                        errors.append(f"{label} checkpoint {cp_name!r}: clean-refusal observedStockStructureChanges={cp_obs_stock} != 0.")
                else:
                    stage_local_changes = (
                        cp_bld.get("click_immediate_structure_changes")
                        if cp_name == "click-immediate"
                        else (
                            cp_bld.get("click_after_tick_structure_changes")
                            if cp_name == "click-after-tick"
                            else cp_bld.get("settled_structure_changes")
                        )
                    )
                    if expected_width == 800:
                        if not _is_int(stage_local_changes) or cp_obs_stock != stage_local_changes:
                            errors.append(
                                f"{label} checkpoint {cp_name!r}: width-800 observedStockStructureChanges "
                                f"({cp_obs_stock}) != local changed tiles ({stage_local_changes})."
                            )
                    elif cp_obs_stock != 0:
                        errors.append(
                            f"{label} checkpoint {cp_name!r}: wide width {expected_width} wrote "
                            f"{cp_obs_stock} cells into stock structure buffer."
                        )
            if _is_int(cp_obs_watched):
                expected_click_watched_peak = (
                    cp_obs_watched if expected_click_watched_peak is None
                    else max(expected_click_watched_peak, cp_obs_watched)
                )
                if _is_int(cp_watched_click) and cp_watched_click != expected_click_watched_peak:
                    errors.append(
                        f"{label} checkpoint {cp_name!r}: watched click peak ({cp_watched_click}) != "
                        f"running peak of observed watched diffs ({expected_click_watched_peak})."
                    )
                if cp_obs_watched != 0:
                    errors.append(
                        f"{label} checkpoint {cp_name!r}: unexpected observedWatchedStructureChanges={cp_obs_watched}."
                    )
            if _is_int(cp_watched_click) and cp_watched_click != 0:
                errors.append(f"{label} checkpoint {cp_name!r}: unexpected watchedClickStructureChanges={cp_watched_click}.")
        if cp_order >= CHECKPOINT_ORDER["click-after-tick"]:
            if not _valid_funds_snapshot(cp_funds.get("after_first_tick")):
                errors.append(f"{label} checkpoint {cp_name!r}: missing funds.after_first_tick snapshot.")
            if not _is_int(cp_bld.get("click_after_tick_structure_changes")):
                errors.append(f"{label} checkpoint {cp_name!r}: missing clickAfterTickStructureChanges.")
            elif is_clean_refusal and cp_bld["click_after_tick_structure_changes"] != 0:
                errors.append(f"{label} checkpoint {cp_name!r}: clean-refusal clickAfterTickStructureChanges != 0.")
        if cp_order >= CHECKPOINT_ORDER["placed"]:
            if cp_col.get("click_collected") is not True:
                errors.append(f"{label} checkpoint {cp_name!r}: expected click_collected=true.")
            if not _valid_funds_snapshot(cp_funds.get("after_settle")):
                errors.append(f"{label} checkpoint {cp_name!r}: missing funds.after_settle snapshot.")
            if not _is_int(cp_stock.get("click_structure_changes")):
                errors.append(f"{label} checkpoint {cp_name!r}: missing stockStructureChanges.")
            if cp_obs_stock != term_stock.get("observed_structure_changes"):
                errors.append(f"{label} checkpoint {cp_name!r}: observedStockStructureChanges disagrees with terminal.")
            if cp_stock.get("observed_preview_changes") != term_stock.get("observed_preview_changes"):
                errors.append(f"{label} checkpoint {cp_name!r}: observedStockPreviewChanges disagrees with terminal.")
            if cp_stock.get("observed_preview_mismatches") != term_stock.get("observed_preview_mismatches"):
                errors.append(f"{label} checkpoint {cp_name!r}: observedStockPreviewMismatches disagrees with terminal.")
            if cp_stock.get("observed_preview_packed") != term_stock.get("observed_preview_packed"):
                errors.append(f"{label} checkpoint {cp_name!r}: observedStockPreviewPacked disagrees with terminal.")
            if cp_stock.get("hover_preview_changes") != term_stock.get("hover_preview_changes"):
                errors.append(f"{label} checkpoint {cp_name!r}: stockPreviewChanges disagrees with terminal.")
            if cp_obs_watched != term_watched.get("observed_structure_changes"):
                errors.append(f"{label} checkpoint {cp_name!r}: observedWatchedStructureChanges disagrees with terminal.")
            if cp_watched_click != term_watched.get("click_structure_changes"):
                errors.append(f"{label} checkpoint {cp_name!r}: watchedClickStructureChanges disagrees with terminal.")
            for b_key in ("settled_structure_changes", "committed_structure_tiles", "added_matching_count"):
                if not _is_int(cp_bld.get(b_key)):
                    errors.append(f"{label} checkpoint {cp_name!r}: missing buildings.{b_key}.")
                elif is_clean_refusal and cp_bld[b_key] != 0:
                    errors.append(f"{label} checkpoint {cp_name!r}: clean-refusal buildings.{b_key} != 0.")
            if not isinstance(cp_center, dict) or not _is_int(cp_center.get("structure_after")):
                errors.append(f"{label} checkpoint {cp_name!r}: missing centerStructureAfter.")

    return errors


def _reconcile_checkpoint_records(case, label, *, extended_hover=False,
                                  expected_occupied=None, expected_mapper_size=None):
    records = case.get("checkpoint_records")
    if not isinstance(records, list) or not records:
        return [f"{label}: missing retained checkpoint_records for selected attempt."]
    expected_cps = list(REQUIRED_SEAM_CHECKPOINTS if extended_hover else REQUIRED_CONTROL_CHECKPOINTS)
    summary_id = case.get("summary_identity") or {}
    return _validate_checkpoint_sequence(
        records, case, label,
        expected_cps=expected_cps,
        expected_width=case.get("width"),
        expected_seat=case.get("seat"),
        expected_mapper=summary_id.get("mapper"),
        expected_mapper_size=expected_mapper_size,
        extended_hover=extended_hover,
        expected_occupied=expected_occupied,
        stage_const_packed=case.get("stage_construction_packed") or {},
        mode="winning",
    )


def _validate_prior_attempts(case, expected_width, label, *, strict_stockpile_control=False,
                             case_name=None, expected_mapper=None, expected_mapper_size=None,
                             require_adjacent=False):
    errors = []
    selected_attempt = case.get("attempt")
    declared_attempts = case.get("attempts")
    prior_attempts = case.get("prior_attempts")
    if not isinstance(prior_attempts, list):
        prior_attempts = []
    if strict_stockpile_control:
        if selected_attempt != 1 or declared_attempts != 1 or prior_attempts:
            errors.append(
                f"{label}: stock control expected single attempt=1, got attempt={selected_attempt!r}, "
                f"attempts={declared_attempts!r}, prior_attempts={len(prior_attempts)}."
            )
            return errors
    else:
        if _is_int(selected_attempt) and _is_int(declared_attempts) and declared_attempts != selected_attempt:
            errors.append(
                f"{label}: declared attempts ({declared_attempts}) != winning attempt ({selected_attempt})."
            )
        if _is_int(selected_attempt) and selected_attempt > 1:
            present_ids = {pa.get("attempt") for pa in prior_attempts if isinstance(pa, dict)}
            missing_ids = [aid for aid in range(1, selected_attempt) if aid not in present_ids]
            if missing_ids:
                errors.append(f"{label}: missing prior attempt records {missing_ids} before attempt {selected_attempt}.")
        unexpected_ids = [
            pa.get("attempt") for pa in prior_attempts
            if isinstance(pa, dict) and (not _is_int(pa.get("attempt")) or pa["attempt"] < 1 or (_is_int(selected_attempt) and pa["attempt"] >= selected_attempt))
        ]
        if unexpected_ids:
            errors.append(f"{label}: unexpected prior attempt ids {unexpected_ids} relative to selected attempt {selected_attempt}.")

    final_funds_before = (case.get("funds") or {}).get("before")
    final_sp = (case.get("starting_state") or {}).get("initial_stockpiles")
    final_stock_init = (case.get("stock_buffer_readback") or {}).get("initial_non_zero_tiles")
    winning_cursor = tuple(case["cursor"]) if isinstance(case.get("cursor"), list) and len(case["cursor"]) == 2 else None
    seen_prior_cursors = set()
    allowed_sites = _allowed_case_sites(case_name, expected_width, final_sp) if case_name else None
    blocked_start_cps = ["pre-activation", "mapper-activation", "before"]
    clean_refusal_cps = list(REQUIRED_SEAM_CHECKPOINTS[:-1])

    for pa in prior_attempts:
        if not isinstance(pa, dict):
            continue
        aid = pa.get("attempt")
        pa_label = f"{label}: prior attempt {aid}"
        cp_recs = pa.get("checkpoint_records") or []
        observed_cps = [r.get("checkpoint") for r in cp_recs]
        tile_stages = pa.get("tile_stages") or []
        pa_comp = pa.get("stage_completeness") or {}
        pa_meta = pa.get("stage_meta") or {}
        pa_res = pa.get("action_results") or {}
        pa_const_packed = pa.get("stage_construction_packed") or {}
        pa_tile_state = pa.get("tile_state") or {}
        pa_hover = pa.get("hover") or {}
        pa_raw_preview = pa.get("raw_preview") or {}

        if not cp_recs:
            errors.append(f"{pa_label} is missing summary checkpoints (cannot certify safe retry).")
        if not tile_stages:
            errors.append(f"{pa_label} is missing tile grids (cannot certify safe retry).")

        if observed_cps == blocked_start_cps:
            retry_mode = "blocked-start"
            req_stages = tuple(blocked_start_cps)
            zero_stages = tuple(blocked_start_cps)
        elif observed_cps == clean_refusal_cps:
            retry_mode = "clean-refusal"
            req_stages = REQUIRED_SEAM_STAGES
            zero_stages = ACTIVATION_ZERO_RESULT_STAGES_SEAM
        else:
            retry_mode = None
            req_stages = ()
            zero_stages = ()
            if cp_recs:
                errors.append(
                    f"{pa_label} checkpoint sequence {observed_cps} does not prove "
                    f"a complete blocked-start ({blocked_start_cps}) or clean-refusal retry."
                )

        for diff_key in ("raw_activation_diffs", "raw_hover_structure_diffs", "raw_click_structure_diffs"):
            diff_map = pa.get(diff_key) or {}
            mutated = {st: cnt for st, cnt in diff_map.items() if _is_int(cnt) and cnt > 0}
            if mutated:
                errors.append(
                    f"{pa_label} mutated relocated structure tiles ({diff_key}={mutated}) "
                    f"before retry attempt {selected_attempt}."
                )

        if cp_recs:
            last_rec = cp_recs[-1]
            pa_cursor = last_rec.get("cursor")
            pa_camera = last_rec.get("camera")
            pa_cursor_ok = isinstance(pa_cursor, list) and len(pa_cursor) == 2 and all(_is_int(v) for v in pa_cursor)
            pa_camera_ok = isinstance(pa_camera, list) and len(pa_camera) == 2 and all(_is_int(v) for v in pa_camera)
            if not pa_cursor_ok or not pa_camera_ok:
                errors.append(f"{pa_label} missing valid cursor/camera.")
            else:
                if pa_cursor != pa_camera:
                    errors.append(f"{pa_label} cursor {pa_cursor} != camera {pa_camera}.")
                if not _sampling_window_in_bounds(pa_cursor[0], pa_cursor[1], expected_width):
                    errors.append(f"{pa_label} cursor {pa_cursor} sampling window out of bounds.")
                if allowed_sites is not None and tuple(pa_cursor) not in allowed_sites:
                    errors.append(
                        f"{pa_label} cursor {pa_cursor} is not an allowed configured site for {case_name!r}."
                    )
                if winning_cursor is not None and tuple(pa_cursor) == winning_cursor:
                    errors.append(f"{pa_label} reused winning cursor {pa_cursor}.")
                if tuple(pa_cursor) in seen_prior_cursors:
                    errors.append(f"{pa_label} duplicated earlier cursor {pa_cursor}.")
                seen_prior_cursors.add(tuple(pa_cursor))

            if retry_mode is not None:
                # Shared progressive checkpoint & stock-construction validation (eliminates drift vs winning attempts).
                errors.extend(_validate_checkpoint_sequence(
                    cp_recs, last_rec, pa_label,
                    expected_cps=blocked_start_cps if retry_mode == "blocked-start" else clean_refusal_cps,
                    expected_width=expected_width,
                    expected_seat=case.get("seat"),
                    expected_mapper=expected_mapper,
                    expected_mapper_size=expected_mapper_size,
                    extended_hover=(retry_mode == "clean-refusal"),
                    expected_occupied=False,
                    stage_const_packed=pa_const_packed,
                    mode="prior-blocked-start" if retry_mode == "blocked-start" else "prior-clean-refusal",
                ))

                missing_pa_stages = [s for s in req_stages if s not in pa_comp or not _is_int(pa_res.get(s))]
                if missing_pa_stages:
                    errors.append(f"{pa_label} ({retry_mode}) missing complete tile stages {missing_pa_stages}.")
                unexpected_pa_stages = [s for s in tile_stages if s not in req_stages]
                if unexpected_pa_stages:
                    errors.append(f"{pa_label} ({retry_mode}) recorded unexpected tile stages {unexpected_pa_stages}.")
                for st_name in req_stages:
                    comp = pa_comp.get(st_name)
                    if not isinstance(comp, dict):
                        continue
                    if not comp.get("complete_grid") or comp.get("tile_count") != EXPECTED_GRID_SIZE:
                        errors.append(
                            f"{pa_label} stage {st_name!r} incomplete grid "
                            f"({comp.get('tile_count')}/{EXPECTED_GRID_SIZE})."
                        )
                    if comp.get("packed_address_checked_width") != expected_width or comp.get("packed_address_mismatches") != 0:
                        errors.append(
                            f"{pa_label} stage {st_name!r} invalid packed addresses "
                            f"(checked={comp.get('packed_address_checked_width')}, mismatches={comp.get('packed_address_mismatches')})."
                        )
                    smeta = pa_meta.get(st_name) or {}
                    if smeta.get("mapper") != last_rec.get("mapper"):
                        errors.append(f"{pa_label} stage {st_name!r} mapper disagrees with summary.")
                    if smeta.get("cursor") != pa_cursor:
                        errors.append(f"{pa_label} stage {st_name!r} cursor disagrees with summary.")
                    if (retry_mode == "clean-refusal"
                            and st_name in ("hover-after-pan", "alternate-mapper-activation", "hover-after-alternate-mapper-immediate")
                            and pa_cursor_ok):
                        exp_cam = [pa_cursor[0] + 8, pa_cursor[1] - 6]
                    else:
                        exp_cam = pa_camera
                    if smeta.get("camera") != exp_cam:
                        errors.append(f"{pa_label} stage {st_name!r} camera {smeta.get('camera')} != {exp_cam}.")
                for zstage in zero_stages:
                    if zstage in pa_res and pa_res[zstage] != 0:
                        errors.append(f"{pa_label} stage {zstage!r} result expected 0, got {pa_res[zstage]}.")

                errors.extend(_reconcile_center_summary(
                    last_rec.get("center_summary"), pa_tile_state, pa_cursor, expected_width, pa_label,
                    require_after=(retry_mode == "clean-refusal"),
                ))

                sp_matches = pa_tile_state.get("initial_stockpile_grid_matches")
                if isinstance(sp_matches, list):
                    for m in sp_matches:
                        if m.get("observed_structure") != m.get("id"):
                            errors.append(
                                f"{pa_label}: initial stockpile {m.get('id')}@{m.get('anchor')} "
                                f"disagreed with before grid (observed structure={m.get('observed_structure')})."
                            )

                last_start = last_rec.get("starting_state") or {}
                last_col = last_rec.get("collection") or {}
                if retry_mode == "blocked-start":
                    if last_start.get("valid") is not False:
                        errors.append(
                            f"{pa_label} blocked-start retry expected starting_state.valid=false, "
                            f"got {last_start.get('valid')!r}."
                        )
                    if last_col.get("hover_collected") is not False or last_col.get("click_collected") is not False:
                        errors.append(f"{pa_label} blocked-start retry unexpectedly collected hover/click.")
                    raw_clear = pa_tile_state.get("raw_clear_footprint")
                    if not isinstance(raw_clear, bool):
                        errors.append(f"{pa_label} unable to derive footprint clearance from before grid.")
                    elif last_start.get("clear_footprint") != raw_clear:
                        errors.append(
                            f"{pa_label} summary clear_footprint ({last_start.get('clear_footprint')}) "
                            f"!= raw before grid ({raw_clear})."
                        )
                    derived_adj = True
                    if require_adjacent and pa_cursor_ok:
                        pa_sp = last_start.get("initial_stockpiles") or []
                        derived_adj = bool(pa_sp) and any(
                            abs(sp["anchor"][0] - pa_cursor[0]) <= 9 and abs(sp["anchor"][1] - pa_cursor[1]) <= 9
                            for sp in pa_sp
                            if isinstance(sp, dict) and isinstance(sp.get("anchor"), list) and len(sp["anchor"]) == 2
                        )
                        if last_start.get("adjacent_stockpile") != derived_adj:
                            errors.append(
                                f"{pa_label} summary adjacent_stockpile "
                                f"({last_start.get('adjacent_stockpile')}) != derived ({derived_adj})."
                            )
                    if raw_clear is True and derived_adj is True:
                        errors.append(
                            f"{pa_label} claimed blocked starting state despite clear, adjacent before grid."
                        )
                elif retry_mode == "clean-refusal":
                    if last_start.get("valid") is not True:
                        errors.append(f"{pa_label} clean-refusal retry missing starting_state.valid=true.")
                    if last_col.get("hover_collected") is not True or last_col.get("click_collected") is not True:
                        errors.append(f"{pa_label} clean-refusal retry did not complete hover/click.")
                    if not last_rec.get("failure_reason"):
                        errors.append(f"{pa_label} clean-refusal retry missing failure_reason.")
                    errors.extend(_reconcile_action_results(
                        last_rec.get("action_results_summary"), pa_res, pa_label, extended_hover=True,
                    ))
                    last_ps = last_rec.get("preview_summary") or {}
                    for pkey in PREVIEW_COUNT_KEYS_SEAM:
                        rval = pa_raw_preview.get(pkey)
                        sval = last_ps.get(pkey)
                        if not _is_int(rval) or not _is_int(sval) or rval != sval:
                            errors.append(
                                f"{pa_label} summary preview.{pkey} ({sval}) disagrees with raw tiles ({rval})."
                            )
                    resolved_pa_size = expected_mapper_size if _is_int(expected_mapper_size) else last_rec.get("mapper_size")
                    if _footprint_fits_window(resolved_pa_size):
                        pa_min_off, pa_max_off = _footprint_bounds(resolved_pa_size)
                        for h_stage in HOVER_STAGES_SEAM:
                            stage_mask = pa_hover.get(h_stage)
                            if not isinstance(stage_mask, dict):
                                errors.append(f"{pa_label} missing hover mask for {h_stage!r}.")
                                continue
                            preview_pts = set(tuple(p) for p in stage_mask["construction"]["tiles"])
                            preview_pts.update(tuple(p) for p in stage_mask["alpha"]["tiles"])
                            out_pts = _outside_footprint(preview_pts, pa_min_off, pa_max_off)
                            if out_pts:
                                errors.append(
                                    f"{pa_label} hover stage {h_stage!r} drew preview outside permitted "
                                    f"footprint (samples={out_pts[:4]})."
                                )
                    pa_fp_packed = (
                        _expected_footprint_packed_list(pa_cursor, resolved_pa_size, expected_width)
                        if pa_cursor_ok and _footprint_fits_window(resolved_pa_size) else None
                    )
                    if isinstance(pa_fp_packed, list):
                        pa_fp_set = set(pa_fp_packed)
                        for st_name, packed_list in pa_const_packed.items():
                            if st_name in ("pre-activation", "mapper-activation", "mapper-activation-tick", "before"):
                                if packed_list:
                                    errors.append(
                                        f"{pa_label} stage {st_name!r} unexpectedly modified local construction "
                                        f"before hover ({len(packed_list)} tiles)."
                                    )
                            else:
                                out_const = [p for p in packed_list if p not in pa_fp_set]
                                if out_const:
                                    errors.append(
                                        f"{pa_label} stage {st_name!r} modified local construction outside "
                                        f"permitted footprint: {out_const[:5]}."
                                    )
                    last_funds = last_rec.get("funds") or {}
                    missing_f = [fk for fk in REQUIRED_FUNDS_CHECKPOINTS if not _valid_funds_snapshot(last_funds.get(fk))]
                    if missing_f:
                        errors.append(f"{pa_label} clean-refusal retry missing funds {missing_f}.")
                    else:
                        pa_clocks = [last_funds[fk]["clock"] for fk in REQUIRED_FUNDS_CHECKPOINTS]
                        if not (pa_clocks[0] < pa_clocks[1] < pa_clocks[2] < pa_clocks[3]):
                            errors.append(f"{pa_label} funds clocks did not advance across checkpoints ({pa_clocks}).")

        # Cross-attempt invariants and side-effect checks (also run on incomplete prior attempts for diagnosis).
        for rec in cp_recs:
            cp_name = rec.get("checkpoint")
            if (rec.get("starting_state") or {}).get("initial_stockpiles") != final_sp:
                errors.append(f"{pa_label} checkpoint {cp_name!r} initial_stockpiles disagrees with winning attempt.")
            srb = rec.get("stock_buffer_readback") or {}
            if final_stock_init is not None and srb.get("initial_non_zero_tiles") != final_stock_init:
                errors.append(f"{pa_label} checkpoint {cp_name!r} stock initial_non_zero_tiles disagrees with winning attempt.")
            ps = rec.get("preview_summary") or {}
            if ps.get("hover_mutated_structure") is True:
                errors.append(f"{pa_label} checkpoint {cp_name!r} mutated structure during hover before retry.")
            for skey in ("hover_structure_changes", "click_structure_changes", "observed_structure_changes"):
                if _is_int(srb.get(skey)) and srb[skey] > 0:
                    errors.append(f"{pa_label} checkpoint {cp_name!r} mutated stock buffer ({skey}={srb[skey]}) before retry.")
            if expected_width != 800 and _is_int(srb.get("hover_preview_changes")) and srb["hover_preview_changes"] > 0:
                errors.append(
                    f"{pa_label} checkpoint {cp_name!r} leaked {srb['hover_preview_changes']} "
                    f"stock preview tiles on wide width {expected_width} before retry."
                )
            if (ps.get("immediate_count") == 0
                    and _is_int(srb.get("hover_preview_changes")) and srb["hover_preview_changes"] > 0):
                errors.append(f"{pa_label} checkpoint {cp_name!r} had split-brain stock preview write before retry.")
            wrb = rec.get("watched_readback") or {}
            for wkey in ("hover_structure_changes", "click_structure_changes", "observed_structure_changes"):
                if _is_int(wrb.get(wkey)) and wrb[wkey] > 0:
                    errors.append(f"{pa_label} checkpoint {cp_name!r} mutated watched relocated tiles ({wkey}={wrb[wkey]}) before retry.")
            bld = rec.get("buildings") or {}
            if bld.get("added") or bld.get("observed_added") or (_is_int(bld.get("added_matching_count")) and bld["added_matching_count"] > 0):
                errors.append(f"{pa_label} checkpoint {cp_name!r} added buildings before retry.")
            if bld.get("initial_changes") or bld.get("observed_initial_changes"):
                errors.append(f"{pa_label} checkpoint {cp_name!r} mutated initial buildings before retry.")
            for bkey in ("click_immediate_structure_changes", "click_after_tick_structure_changes",
                         "settled_structure_changes", "committed_structure_tiles"):
                if _is_int(bld.get(bkey)) and bld[bkey] > 0:
                    errors.append(f"{pa_label} checkpoint {cp_name!r} changed structure tiles ({bkey}={bld[bkey]}) before retry.")
            rec_funds = rec.get("funds") or {}
            f_before = rec_funds.get("before")
            if not _valid_funds_snapshot(f_before):
                errors.append(f"{pa_label} checkpoint {cp_name!r} missing funds.before snapshot.")
            else:
                for fk in ("at_click", "after_first_tick", "after_settle"):
                    if _valid_funds_snapshot(rec_funds.get(fk)) and not _same_funds(f_before, rec_funds[fk]):
                        errors.append(f"{pa_label} checkpoint {cp_name!r} changed native funds before retry.")
                if _valid_funds_snapshot(final_funds_before):
                    if not _same_funds(f_before, final_funds_before):
                        errors.append(
                            f"{label}: native funds changed between prior attempt {aid} and winning attempt {selected_attempt}."
                        )
                    if f_before["clock"] > final_funds_before["clock"]:
                        errors.append(
                            f"{pa_label} funds clock ({f_before['clock']}) > winning attempt ({final_funds_before['clock']})."
                        )
    return errors


def _validate_case_evidence(case, expected_width, label, *, require_pass=True,
                            expected_occupied=None, require_adjacent=False,
                            strict_stockpile_control=False,
                            extended_hover=False, expected_mapper=None,
                            expected_mapper_size=None, case_name=None):
    errors = []
    if not isinstance(case, dict):
        return [f"{label}: missing case record."]
    resolved_case_name = case_name if case_name is not None else (label if label in EXPECTED_CASE_MAPPERS else None)
    resolved_expected_mapper = (
        expected_mapper if expected_mapper is not None
        else EXPECTED_CASE_MAPPERS.get(resolved_case_name)
    )
    resolved_expected_size = (
        expected_mapper_size if expected_mapper_size is not None
        else EXPECTED_CASE_MAPPER_SIZES.get(resolved_case_name)
    )
    if case.get("width") != expected_width:
        errors.append(f"{label}: expected width {expected_width}, got {case.get('width')!r}.")
    if case.get("checkpoint") != "final":
        errors.append(f"{label}: summary checkpoint is {case.get('checkpoint')!r}, expected 'final'.")
    if not _is_int(case.get("attempt")) or case["attempt"] < 1:
        errors.append(f"{label}: invalid or missing attempt id {case.get('attempt')!r}.")
    if require_pass and case.get("passed") is not True:
        reason = case.get("failure_reason") or "missing explicit pass status"
        errors.append(f"{label}: did not pass ({reason}).")
    elif require_pass and case.get("failure_reason") not in ("", None):
        errors.append(f"{label}: non-empty failure_reason {case.get('failure_reason')!r}.")
    if not _is_int(case.get("mapper")) or case["mapper"] <= 0:
        errors.append(f"{label}: invalid or missing mapper {case.get('mapper')!r}.")
    elif resolved_expected_mapper is not None and case["mapper"] != resolved_expected_mapper:
        errors.append(f"{label}: expected mapper {resolved_expected_mapper}, got {case['mapper']}.")
    if not _is_int(case.get("mapper_size")) or case["mapper_size"] <= 0:
        errors.append(f"{label}: invalid or missing mapper_size {case.get('mapper_size')!r}.")
    elif not _footprint_fits_window(case["mapper_size"]):
        errors.append(f"{label}: mapper_size {case['mapper_size']} exceeds sampling radius {PLACEMENT_RADIUS}.")
    elif resolved_expected_size is not None and case["mapper_size"] != resolved_expected_size:
        errors.append(
            f"{label}: expected configured mapper_size {resolved_expected_size}, got {case['mapper_size']}."
        )

    cursor = case.get("cursor")
    camera = case.get("camera")
    cursor_ok = isinstance(cursor, list) and len(cursor) == 2 and all(_is_int(v) for v in cursor)
    camera_ok = isinstance(camera, list) and len(camera) == 2 and all(_is_int(v) for v in camera)
    if not cursor_ok:
        errors.append(f"{label}: missing or invalid cursor.")
    if not camera_ok:
        errors.append(f"{label}: missing or invalid camera.")
    if cursor_ok and not _sampling_window_in_bounds(cursor[0], cursor[1], expected_width):
        errors.append(
            f"{label}: cursor {cursor} radius-{PLACEMENT_RADIUS} sampling window extends outside "
            f"active map bounds (width {expected_width})."
        )
    if camera_ok and not _inside_active_diamond(camera[0], camera[1], expected_width):
        errors.append(f"{label}: camera {camera} is outside active map bounds (width {expected_width}).")
    if cursor_ok and camera_ok:
        if strict_stockpile_control:
            expected_cursor = [camera[0] - 7, camera[1] + 4] if expected_occupied is True else list(camera)
            if cursor != expected_cursor:
                errors.append(
                    f"{label}: control cursor {cursor} does not match expected {expected_cursor} "
                    f"for camera {camera} (occupied={expected_occupied})."
                )
            if resolved_case_name in ("stockpile-valid", "stockpile-occupied"):
                mid = expected_width // 2
                expected_cam = [mid - 28, mid - 30]
                if camera != expected_cam:
                    errors.append(
                        f"{label}: control camera {camera} does not match configured control camera {expected_cam} "
                        f"for width {expected_width}."
                    )
        elif extended_hover:
            if cursor != camera:
                errors.append(f"{label}: seam cursor {cursor} != camera {camera}.")
            pan_cam = [cursor[0] + 8, cursor[1] - 6]
            if not (0 <= pan_cam[0] < expected_width and 0 <= pan_cam[1] < expected_width):
                errors.append(f"{label}: panned camera {pan_cam} extends outside width {expected_width}.")
        if resolved_case_name is not None:
            starting_sp = ((case.get("starting_state") or {}).get("initial_stockpiles")
                           if isinstance(case.get("starting_state"), dict) else None)
            allowed_sites = _allowed_case_sites(resolved_case_name, expected_width, starting_sp)
            if allowed_sites is not None and tuple(cursor) not in allowed_sites:
                errors.append(
                    f"{label}: cursor {cursor} is not an allowed configured site for "
                    f"{resolved_case_name!r} at width {expected_width} (allowed={sorted(list(p) for p in allowed_sites)[:6]})."
                )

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
        if collection.get("click_skipped_reason") not in ("", None):
            errors.append(f"{label}: non-empty click_skipped_reason {collection.get('click_skipped_reason')!r}.")

    starting = case.get("starting_state")
    if not isinstance(starting, dict):
        errors.append(f"{label}: missing starting_state readback.")
    else:
        if starting.get("valid") is not True:
            errors.append(f"{label}: starting_state.valid is not true.")
        if require_adjacent:
            if starting.get("adjacent_stockpile") is not True:
                errors.append(f"{label}: adjacent_stockpile is not true.")
            stockpiles = starting.get("initial_stockpiles")
            if not isinstance(stockpiles, list) or not stockpiles:
                errors.append(f"{label}: require_adjacent is true but initial_stockpiles is empty.")
            elif (isinstance(cursor, list) and len(cursor) == 2
                  and isinstance(camera, list) and len(camera) == 2):
                valid_entries = all(
                    isinstance(sp, dict)
                    and isinstance(sp.get("anchor"), list)
                    and len(sp["anchor"]) == 2
                    and all(_is_int(v) for v in sp["anchor"])
                    for sp in stockpiles
                )
                if not valid_entries:
                    errors.append(f"{label}: malformed initial_stockpiles anchors.")
                else:
                    if strict_stockpile_control:
                        adj_anchor = camera if expected_occupied is True else cursor
                        derived_adj = any(
                            sp["anchor"][0] == adj_anchor[0] and sp["anchor"][1] == adj_anchor[1] + 3
                            for sp in stockpiles
                        )
                    else:
                        derived_adj = any(
                            abs(sp["anchor"][0] - cursor[0]) <= 9 and abs(sp["anchor"][1] - cursor[1]) <= 9
                            for sp in stockpiles
                        )
                    if not derived_adj:
                        errors.append(
                            f"{label}: initial_stockpiles {stockpiles} does not satisfy stockpile adjacency "
                            f"for cursor={cursor}, camera={camera} (strict={strict_stockpile_control})."
                        )
        if expected_occupied is True:
            if starting.get("owned_keep_at_center") is not True:
                errors.append(f"{label}: owned_keep_at_center is not true.")
            if starting.get("clear_footprint") is not False:
                errors.append(f"{label}: occupied control reported clear_footprint={starting.get('clear_footprint')!r}.")
        if expected_occupied is False and starting.get("clear_footprint") is not True:
            errors.append(f"{label}: clear_footprint is not true.")

    required_stages = REQUIRED_SEAM_STAGES if extended_hover else REQUIRED_CONTROL_STAGES
    required_hover_stages = HOVER_STAGES_SEAM if extended_hover else HOVER_STAGES_CONTROL

    action_results = case.get("action_results")
    stage_completeness = case.get("stage_completeness")
    stage_meta = case.get("stage_meta")
    if not isinstance(action_results, dict) or not isinstance(stage_completeness, dict) or not isinstance(stage_meta, dict):
        errors.append(f"{label}: missing tile stage readback.")
    else:
        missing_stages = [s for s in required_stages if s not in stage_completeness or not _is_int(action_results.get(s))]
        if missing_stages:
            errors.append(f"{label}: missing required tile/action stages {missing_stages}.")
        for stage_name in required_stages:
            comp = stage_completeness.get(stage_name)
            if isinstance(comp, dict):
                if not comp.get("complete_grid") or comp.get("tile_count") != EXPECTED_GRID_SIZE:
                    errors.append(
                        f"{label}: stage {stage_name!r} incomplete grid "
                        f"({comp.get('tile_count')}/{EXPECTED_GRID_SIZE}, inconsistent={comp.get('inconsistent_rows')})."
                    )
                if comp.get("packed_address_checked_width") != expected_width:
                    errors.append(
                        f"{label}: stage {stage_name!r} packed addresses not verified for width {expected_width} "
                        f"(checked={comp.get('packed_address_checked_width')!r})."
                    )
                elif comp.get("packed_address_mismatches") != 0:
                    errors.append(
                        f"{label}: stage {stage_name!r} had {comp.get('packed_address_mismatches')} "
                        f"packed address mismatches for width {expected_width} "
                        f"(samples={comp.get('packed_address_mismatch_samples')})."
                    )
        zero_result_stages = (
            ACTIVATION_ZERO_RESULT_STAGES_SEAM if extended_hover else ACTIVATION_ZERO_RESULT_STAGES_CONTROL
        )
        for zstage in zero_result_stages:
            if zstage in action_results and action_results[zstage] != 0:
                errors.append(
                    f"{label}: stage {zstage!r} result expected 0, got {action_results.get(zstage)!r}."
                )
        act_diffs = case.get("activation_structure_diffs")
        if isinstance(act_diffs, dict):
            for act_stage, diff_cnt in act_diffs.items():
                if diff_cnt > 0:
                    errors.append(f"{label}: stage {act_stage!r} mutated {diff_cnt} relocated structure tiles.")

    # Reconcile summary identity (mapper/cursor/camera) against every required tile stage.
    summary_id = case.get("summary_identity")
    if not isinstance(summary_id, dict):
        errors.append(f"{label}: missing summary identity fields.")
    elif isinstance(stage_meta, dict):
        sum_mapper = summary_id.get("mapper")
        sum_cursor = summary_id.get("cursor")
        sum_camera = summary_id.get("camera")
        if expected_mapper is not None and sum_mapper != expected_mapper:
            errors.append(f"{label}: summary mapper {sum_mapper} != expected {expected_mapper}.")
        for stage_name in required_stages:
            smeta = stage_meta.get(stage_name)
            if not isinstance(smeta, dict):
                continue
            if smeta.get("mapper") != sum_mapper:
                errors.append(f"{label}: stage {stage_name!r} mapper {smeta.get('mapper')} != summary mapper {sum_mapper}.")
            if smeta.get("cursor") != sum_cursor:
                errors.append(f"{label}: stage {stage_name!r} cursor {smeta.get('cursor')} != summary cursor {sum_cursor}.")
            if (extended_hover
                    and stage_name in (
                        "hover-after-pan",
                        "alternate-mapper-activation",
                        "hover-after-alternate-mapper-immediate",
                    )
                    and isinstance(sum_cursor, list) and len(sum_cursor) == 2):
                expected_cam = [sum_cursor[0] + 8, sum_cursor[1] - 6]
            else:
                expected_cam = sum_camera
            if smeta.get("camera") != expected_cam:
                errors.append(f"{label}: stage {stage_name!r} camera {smeta.get('camera')} != expected {expected_cam}.")

    # Reconcile summary action results against tile stage results.
    errors.extend(_reconcile_action_results(
        case.get("action_results_summary"), action_results, label, extended_hover=extended_hover,
    ))

    # Reconcile hover diffs, raw preview counts, and summary preview counts/mutation flag.
    hover = case.get("hover")
    if not isinstance(hover, dict):
        errors.append(f"{label}: missing hover preview diffs.")
    else:
        missing_hover = [s for s in required_hover_stages if s not in hover]
        if missing_hover:
            errors.append(f"{label}: missing hover diffs for stages {missing_hover}.")

    if case.get("click_immediate") is None or not isinstance(case.get("click_immediate_tiles"), dict):
        errors.append(f"{label}: missing click-immediate tile diff.")
    if case.get("click_after_tick") is None or not isinstance(case.get("click_after_tick_tiles"), dict):
        errors.append(f"{label}: missing click-after-tick tile diff.")
    if (case.get("placed") is None or case.get("settled_structure_diff") is None
            or not isinstance(case.get("placed_tiles_map"), dict)):
        errors.append(f"{label}: missing placed tile diff.")

    tile_state = case.get("tile_state")
    center_summary = case.get("center_summary")
    errors.extend(_reconcile_center_summary(
        center_summary, tile_state, cursor, expected_width, label, require_after=True,
    ))
    if isinstance(tile_state, dict) and tile_state.get("center_before") is not None:
        cb = tile_state["center_before"]
        raw_clear = tile_state.get("raw_clear_footprint")
        if not isinstance(raw_clear, bool):
            errors.append(f"{label}: unable to derive full footprint clearance from before tile grid.")
        else:
            if isinstance(starting, dict) and starting.get("clear_footprint") != raw_clear:
                errors.append(
                    f"{label}: summary clear_footprint ({starting.get('clear_footprint')}) != "
                    f"derived before-grid clearance ({raw_clear}, blocked={tile_state.get('footprint_blocked_tiles')})."
                )
            if expected_occupied is False and not raw_clear:
                errors.append(
                    f"{label}: clear footprint contains blocked tiles {tile_state.get('footprint_blocked_tiles')}."
                )
            if expected_occupied is True and raw_clear:
                errors.append(f"{label}: occupied control footprint has no occupied tiles.")
        if expected_occupied is True and cb.get("structure", 0) <= 0:
            errors.append(f"{label}: occupied control center_before.structure is {cb.get('structure')!r}, expected > 0.")
        if expected_occupied is False and (cb.get("structure", 0) != 0 or cb.get("wall", 0) != 0 or cb.get("organism", 0) != 0):
            errors.append(f"{label}: clear control center_before tile is unexpectedly occupied ({cb}).")

    stock_rb = case.get("stock_buffer_readback")
    if not isinstance(stock_rb, dict):
        errors.append(f"{label}: missing stock_buffer_readback.")
    else:
        for key in ("initial_non_zero_tiles", "hover_preview_changes",
                    "hover_structure_changes", "click_structure_changes",
                    "observed_structure_changes", "observed_preview_changes",
                    "observed_preview_mismatches"):
            if not _is_int(stock_rb.get(key)):
                errors.append(f"{label}: missing integer stock_buffer_readback.{key}.")
        if not isinstance(stock_rb.get("observed_preview_packed"), list):
            errors.append(f"{label}: missing list stock_buffer_readback.observed_preview_packed.")

    watched_rb = case.get("watched_readback")
    if not isinstance(watched_rb, dict):
        errors.append(f"{label}: missing watched_readback.")
    else:
        for key in ("observed_structure_changes", "hover_structure_changes", "click_structure_changes"):
            if not _is_int(watched_rb.get(key)):
                errors.append(f"{label}: missing integer watched_readback.{key}.")

    raw_preview = case.get("raw_preview")
    preview_summary = case.get("preview_summary")
    if not isinstance(raw_preview, dict) or not isinstance(preview_summary, dict):
        errors.append(f"{label}: missing raw_preview or preview_summary.")
    else:
        preview_keys = PREVIEW_COUNT_KEYS_SEAM if extended_hover else PREVIEW_COUNT_KEYS_CONTROL
        for key in preview_keys:
            rval = raw_preview.get(key)
            sval = preview_summary.get(key)
            if not _is_int(rval):
                errors.append(f"{label}: missing raw tile preview.{key}.")
            if not _is_int(sval):
                errors.append(f"{label}: missing summary preview.{key}.")
            if _is_int(rval) and _is_int(sval) and rval != sval:
                errors.append(f"{label}: summary preview.{key} ({sval}) disagrees with raw tiles ({rval}).")
        raw_mut = raw_preview.get("hover_mutated_structure")
        sum_mut = preview_summary.get("hover_mutated_structure")
        stock_hover_mut = (
            isinstance(stock_rb, dict)
            and _is_int(stock_rb.get("hover_structure_changes"))
            and stock_rb["hover_structure_changes"] > 0
        )
        watched_hover_mut = (
            isinstance(watched_rb, dict)
            and _is_int(watched_rb.get("hover_structure_changes"))
            and watched_rb["hover_structure_changes"] > 0
        )
        if not isinstance(raw_mut, bool):
            errors.append(f"{label}: missing raw hover_mutated_structure check.")
        if not isinstance(sum_mut, bool):
            errors.append(f"{label}: missing summary hover_mutated_structure flag.")
        elif isinstance(raw_mut, bool):
            expected_mut = raw_mut or stock_hover_mut or watched_hover_mut
            if sum_mut != expected_mut:
                errors.append(
                    f"{label}: summary hover_mutated_structure ({sum_mut}) disagrees with observed "
                    f"relocated={raw_mut}, stock_hover_structure={stock_hover_mut}, "
                    f"watched_hover_structure={watched_hover_mut}."
                )
        if raw_mut is not False or sum_mut is not False or stock_hover_mut or watched_hover_mut:
            errors.append(f"{label}: hover mutated native structure occupancy.")

    funds = case.get("funds")
    if not isinstance(funds, dict):
        errors.append(f"{label}: missing funds readback.")
    else:
        missing_funds = [cp for cp in REQUIRED_FUNDS_CHECKPOINTS if not _valid_funds_snapshot(funds.get(cp))]
        if missing_funds:
            errors.append(f"{label}: missing funds checkpoints {missing_funds}.")
        else:
            clocks = [funds[cp]["clock"] for cp in REQUIRED_FUNDS_CHECKPOINTS]
            if not (clocks[0] < clocks[1] < clocks[2] < clocks[3]):
                errors.append(f"{label}: funds clocks did not advance across checkpoints ({clocks}).")

    buildings = case.get("buildings")
    if not isinstance(buildings, dict):
        errors.append(f"{label}: missing buildings readback.")
    else:
        if not isinstance(buildings.get("added"), list):
            errors.append(f"{label}: missing buildings.added list.")
        for key in ("added_matching_count", "click_immediate_structure_changes",
                    "click_after_tick_structure_changes", "settled_structure_changes",
                    "committed_structure_tiles"):
            if not _is_int(buildings.get(key)):
                errors.append(f"{label}: missing integer buildings.{key}.")
        if (isinstance(buildings.get("added"), list)
                and _is_int(buildings.get("added_matching_count"))
                and buildings["added_matching_count"] > len(buildings["added"])):
            errors.append(
                f"{label}: added_matching_count ({buildings['added_matching_count']}) exceeds "
                f"len(buildings.added) ({len(buildings['added'])})."
            )
        if (isinstance(case.get("click_immediate"), dict)
                and _is_int(buildings.get("click_immediate_structure_changes"))
                and buildings["click_immediate_structure_changes"] != case["click_immediate"]["count"]):
            errors.append(
                f"{label}: summary click_immediate_structure_changes ({buildings['click_immediate_structure_changes']}) "
                f"!= raw click-immediate count ({case['click_immediate']['count']})."
            )
        if (isinstance(case.get("click_after_tick"), dict)
                and _is_int(buildings.get("click_after_tick_structure_changes"))
                and buildings["click_after_tick_structure_changes"] != case["click_after_tick"]["count"]):
            errors.append(
                f"{label}: summary click_after_tick_structure_changes ({buildings['click_after_tick_structure_changes']}) "
                f"!= raw click-after-tick count ({case['click_after_tick']['count']})."
            )
        if (isinstance(case.get("settled_structure_diff"), dict)
                and _is_int(buildings.get("settled_structure_changes"))
                and buildings["settled_structure_changes"] != case["settled_structure_diff"]["count"]):
            errors.append(
                f"{label}: summary settled_structure_changes ({buildings['settled_structure_changes']}) "
                f"!= raw placed structure diff ({case['settled_structure_diff']['count']})."
            )

    errors.extend(_reconcile_checkpoint_records(
        case, label,
        extended_hover=extended_hover,
        expected_occupied=expected_occupied,
        expected_mapper_size=resolved_expected_size,
    ))
    errors.extend(_validate_prior_attempts(
        case, expected_width, label,
        strict_stockpile_control=strict_stockpile_control,
        case_name=resolved_case_name,
        expected_mapper=resolved_expected_mapper,
        expected_mapper_size=resolved_expected_size,
        require_adjacent=require_adjacent,
    ))
    return errors


def _validate_case_outcome(case, label, *, occupied, check_pre_click_funds=False,
                           extended_hover=False, expected_structure_type=None,
                           expected_mapper_size=None, require_adjacent=False):
    errors = []
    raw_preview = case["raw_preview"]
    stock_rb = case["stock_buffer_readback"]
    watched_rb = case.get("watched_readback") or {}
    buildings = case["buildings"]
    if stock_rb["hover_structure_changes"] != 0:
        errors.append(f"{label}: hover mutated stock structure layer ({stock_rb['hover_structure_changes']} tiles).")
    if stock_rb.get("observed_preview_mismatches") != 0:
        errors.append(
            f"{label}: stock construction layer disagreed with width-{case.get('width')} expectation "
            f"(mismatches={stock_rb.get('observed_preview_mismatches')}, packed={stock_rb.get('observed_preview_packed')})."
        )
    if (watched_rb.get("hover_structure_changes") != 0
            or watched_rb.get("click_structure_changes") != 0
            or watched_rb.get("observed_structure_changes") != 0):
        errors.append(f"{label}: watched relocated tiles mutated ({watched_rb}).")
    if require_adjacent:
        sp_matches = (case.get("tile_state") or {}).get("initial_stockpile_grid_matches")
        if not isinstance(sp_matches, list) or not sp_matches:
            errors.append(f"{label}: no initial_stockpiles anchor fell inside the before sampling grid.")
        else:
            mismatched = [m for m in sp_matches if m.get("observed_structure") != m.get("id")]
            if mismatched:
                errors.append(
                    f"{label}: initial_stockpiles anchors disagreed with before tile grid ({mismatched})."
                )
    if buildings.get("initial_changes") or buildings.get("observed_initial_changes"):
        errors.append(
            f"{label}: initial native buildings disappeared or mutated "
            f"(observed={buildings.get('observed_initial_changes')}, cumulative={buildings.get('initial_changes')})."
        )
    if occupied:
        if raw_preview["immediate_count"] != 0 or raw_preview["settled_count"] != 0:
            errors.append(f"{label}: unexpectedly drew preview tiles.")
        for stage_name, layer in case["hover"].items():
            if layer["construction"]["count"] != 0 or layer["alpha"]["count"] != 0 or layer["structure"]["count"] != 0:
                errors.append(f"{label}: hover stage {stage_name!r} mutated native preview/structure tiles.")
        if (stock_rb["hover_preview_changes"] != 0
                or stock_rb.get("observed_preview_changes") != 0
                or stock_rb.get("observed_preview_packed")
                or stock_rb["click_structure_changes"] != 0
                or stock_rb["observed_structure_changes"] != 0):
            errors.append(f"{label}: unexpectedly mutated stock native preview/structure buffers.")
        if (case["placed"]["count"] != 0
                or case["settled_structure_diff"]["count"] != 0
                or case["click_immediate"]["count"] != 0
                or case["click_after_tick"]["count"] != 0):
            errors.append(f"{label}: unexpectedly committed structure tiles.")
        if (buildings["added"] or buildings["added_matching_count"] != 0
                or buildings["click_immediate_structure_changes"] != 0
                or buildings["click_after_tick_structure_changes"] != 0
                or buildings["settled_structure_changes"] != 0
                or buildings["committed_structure_tiles"] != 0):
            errors.append(f"{label}: unexpectedly added native structures or structure changes.")
        funds = case["funds"]
        base = funds["at_click"]
        if not (_same_funds(funds["before"], base)
                and _same_funds(base, funds["after_first_tick"])
                and _same_funds(base, funds["after_settle"])):
            errors.append(f"{label}: funds changed across refusal window.")
    else:
        mapper_size = case["mapper_size"]
        min_off, max_off = _footprint_bounds(mapper_size)
        expected_preview_set = {
            (dx, dy)
            for dy in range(min_off, max_off + 1)
            for dx in range(min_off, max_off + 1)
        }
        expected_preview_count = len(expected_preview_set)
        cursor = case["cursor"]
        if raw_preview["immediate_count"] != expected_preview_count or raw_preview["settled_count"] != expected_preview_count:
            errors.append(
                f"{label}: expected full {mapper_size}x{mapper_size} preview ({expected_preview_count} tiles), "
                f"got immediate={raw_preview['immediate_count']}, settled={raw_preview['settled_count']}."
            )
        if extended_hover:
            for key in ("pan_immediate_count", "pan_count", "alternate_immediate_count",
                        "alternate_count", "restored_immediate_count", "restored_count"):
                if raw_preview[key] != expected_preview_count:
                    errors.append(
                        f"{label}: extended hover {key} drew {raw_preview[key]}/{expected_preview_count} preview tiles."
                    )
        required_hover_stages = HOVER_STAGES_SEAM if extended_hover else HOVER_STAGES_CONTROL
        for hstage in required_hover_stages:
            layer = case["hover"][hstage]
            preview_coords = sorted({
                tuple(p) for p in layer["construction"]["tiles"]
            }.union(tuple(p) for p in layer["alpha"]["tiles"]))
            out_prev = _outside_footprint(preview_coords, min_off, max_off)
            if not preview_coords:
                errors.append(f"{label}: hover stage {hstage!r} drew 0 preview tiles.")
            elif out_prev:
                errors.append(
                    f"{label}: hover stage {hstage!r} drew preview tiles outside permitted "
                    f"[{min_off}..{max_off}] footprint for mapper_size={mapper_size}: {out_prev}."
                )
            elif set(preview_coords) != expected_preview_set:
                errors.append(
                    f"{label}: hover stage {hstage!r} drew incomplete preview "
                    f"({len(preview_coords)}/{expected_preview_count} tiles inside [{min_off}..{max_off}])."
                )
        for stage_label, diff_key in (
            ("click-immediate", "click_immediate"),
            ("click-after-tick", "click_after_tick"),
            ("placed", "settled_structure_diff"),
        ):
            out_struct = _outside_footprint(case[diff_key]["tiles"], min_off, max_off)
            if out_struct:
                errors.append(
                    f"{label}: stage {stage_label!r} mutated structure tiles outside permitted "
                    f"[{min_off}..{max_off}] footprint for mapper_size={mapper_size}: {out_struct}."
                )
        if case["placed"]["count"] <= 0:
            errors.append(f"{label}: did not commit any native structure tiles.")
        if buildings["added_matching_count"] <= 0:
            errors.append(f"{label}: did not add any matching structures.")
        if (buildings["committed_structure_tiles"] <= 0
                or buildings["committed_structure_tiles"] != buildings["settled_structure_changes"]
                or buildings["committed_structure_tiles"] != case["settled_structure_diff"]["count"]
                or buildings["committed_structure_tiles"] != case["placed"]["count"]):
            errors.append(f"{label}: committed structure tiles disagreed with tile readback.")
        if stock_rb["observed_structure_changes"] != stock_rb["click_structure_changes"]:
            errors.append(
                f"{label}: settled observed stock structure changes ({stock_rb['observed_structure_changes']}) "
                f"!= click peak ({stock_rb['click_structure_changes']}) (transient stock write)."
            )
        if case.get("width") == 800:
            if stock_rb["hover_preview_changes"] != expected_preview_count:
                errors.append(
                    f"{label}: width-800 stock hover_preview_changes ({stock_rb['hover_preview_changes']}) "
                    f"!= expected {expected_preview_count}."
                )
            if stock_rb["click_structure_changes"] != case["placed"]["count"]:
                errors.append(
                    f"{label}: width-800 stock click_structure_changes ({stock_rb['click_structure_changes']}) "
                    f"!= local placed tiles ({case['placed']['count']})."
                )
            if stock_rb["observed_structure_changes"] != case["placed"]["count"]:
                errors.append(
                    f"{label}: width-800 observed stock structure changes ({stock_rb['observed_structure_changes']}) "
                    f"!= local placed tiles ({case['placed']['count']})."
                )
        else:
            if (stock_rb["hover_preview_changes"] != 0
                    or stock_rb.get("observed_preview_changes") != 0
                    or stock_rb.get("observed_preview_packed")):
                errors.append(
                    f"{label}: wide width {case.get('width')} unexpectedly wrote "
                    f"{stock_rb['hover_preview_changes']} preview tiles into stock construction layer "
                    f"(observed={stock_rb.get('observed_preview_changes')}, packed={stock_rb.get('observed_preview_packed')})."
                )
            if stock_rb["click_structure_changes"] != 0 or stock_rb["observed_structure_changes"] != 0:
                errors.append(
                    f"{label}: wide width {case.get('width')} unexpectedly mutated "
                    f"stock structure cells (peak={stock_rb['click_structure_changes']}, "
                    f"observed={stock_rb['observed_structure_changes']})."
                )
        added_ids = [b.get("id") for b in buildings["added"] if isinstance(b, dict) and _is_int(b.get("id"))]
        if len(set(added_ids)) != len(added_ids):
            errors.append(f"{label}: buildings.added contains duplicate building IDs (slot reuse): {buildings['added']}.")
        seat = case.get("seat")
        if expected_structure_type is not None and _is_int(seat):
            unexpected_added = [
                b for b in buildings["added"]
                if b.get("owner") != seat or b.get("type") != expected_structure_type
            ]
            if unexpected_added:
                errors.append(
                    f"{label}: unexpected buildings added (expected seat={seat}, type={expected_structure_type}): "
                    f"{unexpected_added}."
                )
            matching = [b for b in buildings["added"] if b.get("owner") == seat and b.get("type") == expected_structure_type]
            if len(matching) != buildings["added_matching_count"]:
                errors.append(
                    f"{label}: added_matching_count ({buildings['added_matching_count']}) != "
                    f"matching buildings count ({len(matching)}) for seat={seat}, type={expected_structure_type}."
                )
            matching_ids = {b["id"] for b in matching}
        else:
            matching = list(buildings["added"])
            matching_ids = {b["id"] for b in matching}
        raw_ids = set(case.get("placed_added_ids") or [])
        if not raw_ids or raw_ids != matching_ids:
            errors.append(
                f"{label}: raw placed structure IDs {sorted(raw_ids)} != "
                f"matching added building IDs {sorted(matching_ids)}."
            )
        imm_map = case.get("click_immediate_tiles") or {}
        tick_map = case.get("click_after_tick_tiles") or {}
        placed_map = case.get("placed_tiles_map") or {}
        for pos_key, sid in imm_map.items():
            if sid not in matching_ids:
                errors.append(
                    f"{label}: click-immediate tile {pos_key} wrote foreign structure ID {sid} "
                    f"not in accepted {sorted(matching_ids)}."
                )
            if tick_map.get(pos_key) != sid or placed_map.get(pos_key) != sid:
                errors.append(
                    f"{label}: click-immediate tile {pos_key} structure {sid} did not persist "
                    f"(afterTick={tick_map.get(pos_key)!r}, placed={placed_map.get(pos_key)!r})."
                )
        for pos_key, sid in tick_map.items():
            if sid not in matching_ids:
                errors.append(
                    f"{label}: click-after-tick tile {pos_key} wrote foreign structure ID {sid} "
                    f"not in accepted {sorted(matching_ids)}."
                )
            if placed_map.get(pos_key) != sid:
                errors.append(
                    f"{label}: click-after-tick tile {pos_key} structure {sid} did not persist to placed "
                    f"(placed={placed_map.get(pos_key)!r})."
                )
        for pos_key, sid in placed_map.items():
            if sid not in matching_ids:
                errors.append(
                    f"{label}: placed tile {pos_key} wrote unexpected structure ID {sid} "
                    f"not in accepted {sorted(matching_ids)}."
                )
        by_id = case.get("placed_tiles_by_id") or {}
        for b in matching:
            bid_key = str(b["id"])
            pts = by_id.get(bid_key) or []
            if not pts:
                errors.append(f"{label}: matching building {b} has no placed tiles in grid.")
                continue
            out_pts = _outside_footprint(pts, min_off, max_off)
            if out_pts:
                errors.append(
                    f"{label}: building {b['id']} placed tiles outside [{min_off}..{max_off}] footprint: {out_pts}."
                )
            min_abs = [cursor[0] + min(p[0] for p in pts), cursor[1] + min(p[1] for p in pts)]
            anchor = b.get("anchor")
            rel_anchor = [anchor[0] - cursor[0], anchor[1] - cursor[1]] if isinstance(anchor, list) and len(anchor) == 2 else None
            in_footprint = (
                rel_anchor is not None
                and min_off <= rel_anchor[0] <= max_off
                and min_off <= rel_anchor[1] <= max_off
            )
            if not in_footprint or anchor != min_abs or rel_anchor not in pts:
                errors.append(
                    f"{label}: building {b['id']} anchor {anchor} disagrees with placed tiles "
                    f"(expected top-left {min_abs} inside [{min_off}..{max_off}] footprint)."
                )
        # Require complete controlled placement geometry unconditionally by case/structure type
        # (4x 2x2 stockpiles = 16 tiles; 1x 4x4 hovel/granary = 16 tiles), never skipping if
        # mapper_size is misreported.
        resolved_size = (
            expected_mapper_size if _is_int(expected_mapper_size)
            else (5 if expected_structure_type == 10 else (4 if expected_structure_type in (1, 19) else None))
        )
        if resolved_size is not None and mapper_size != resolved_size:
            errors.append(
                f"{label}: expected configured mapper_size {resolved_size}, got {mapper_size}."
            )
        if expected_structure_type == 10:
            expected_quads = ((-2, -2), (1, -2), (-2, 1), (1, 1))
            if len(matching) != 4 or case["placed"]["count"] != 16:
                errors.append(
                    f"{label}: incomplete stockpile placement (expected 4 buildings and 16 tiles; "
                    f"got {len(matching)} buildings and {case['placed']['count']} tiles)."
                )
            for qdx, qdy in expected_quads:
                exp_anchor = [cursor[0] + qdx, cursor[1] + qdy]
                q_matches = [b for b in matching if b.get("anchor") == exp_anchor]
                if len(q_matches) != 1:
                    errors.append(
                        f"{label}: expected 1 stockpile building at quadrant anchor {exp_anchor}, found {len(q_matches)}."
                    )
                    continue
                exp_block = {(qdx + ox, qdy + oy) for oy in (0, 1) for ox in (0, 1)}
                actual_block = {tuple(p) for p in (by_id.get(str(q_matches[0]["id"])) or [])}
                if actual_block != exp_block:
                    errors.append(
                        f"{label}: stockpile building {q_matches[0]['id']} at {exp_anchor} tiles "
                        f"{sorted(actual_block)} != expected 2x2 block {sorted(exp_block)}."
                    )
        elif expected_structure_type in (1, 19):
            exp_anchor = [cursor[0] - 2, cursor[1] - 2]
            if len(matching) != 1 or case["placed"]["count"] != 16:
                errors.append(
                    f"{label}: incomplete 4x4 placement (expected 1 building and 16 tiles; "
                    f"got {len(matching)} buildings and {case['placed']['count']} tiles)."
                )
            q_matches = [b for b in matching if b.get("anchor") == exp_anchor]
            if len(q_matches) != 1:
                errors.append(
                    f"{label}: expected 1 4x4 building at anchor {exp_anchor}, found {len(q_matches)}."
                )
            else:
                exp_block = {(dx, dy) for dy in range(-2, 2) for dx in range(-2, 2)}
                actual_block = {tuple(p) for p in (by_id.get(str(q_matches[0]["id"])) or [])}
                if actual_block != exp_block:
                    errors.append(
                        f"{label}: 4x4 building {q_matches[0]['id']} at {exp_anchor} tiles "
                        f"({len(actual_block)} tiles) != expected full 4x4 block."
                    )
        else:
            errors.append(
                f"{label}: unsupported or missing expected_structure_type {expected_structure_type!r} for complete placement check."
            )
        if check_pre_click_funds and not _same_funds(case["funds"]["before"], case["funds"]["at_click"]):
            errors.append(f"{label}: funds were not settled before click.")
    return errors


def _reconcile_stock_control_pair(valid_case, occupied_case, label_prefix):
    errors = []
    if not isinstance(valid_case, dict) or not isinstance(occupied_case, dict):
        return errors
    if valid_case.get("camera") != occupied_case.get("camera"):
        errors.append(
            f"{label_prefix}: stockpile-valid camera {valid_case.get('camera')} != "
            f"stockpile-occupied camera {occupied_case.get('camera')}."
        )
    if valid_case.get("seat") != occupied_case.get("seat"):
        errors.append(
            f"{label_prefix}: stockpile-valid seat {valid_case.get('seat')} != "
            f"stockpile-occupied seat {occupied_case.get('seat')}."
        )
    if valid_case.get("mapper") != occupied_case.get("mapper") or valid_case.get("mapper_size") != occupied_case.get("mapper_size"):
        errors.append(
            f"{label_prefix}: stockpile-valid mapper/size ({valid_case.get('mapper')}, {valid_case.get('mapper_size')}) != "
            f"stockpile-occupied ({occupied_case.get('mapper')}, {occupied_case.get('mapper_size')})."
        )
    v_sp = (valid_case.get("starting_state") or {}).get("initial_stockpiles")
    o_sp = (occupied_case.get("starting_state") or {}).get("initial_stockpiles")
    if v_sp != o_sp:
        errors.append(
            f"{label_prefix}: stockpile-valid initial_stockpiles {v_sp} != "
            f"stockpile-occupied initial_stockpiles {o_sp}."
        )
    v_init = (valid_case.get("stock_buffer_readback") or {}).get("initial_non_zero_tiles")
    o_init = (occupied_case.get("stock_buffer_readback") or {}).get("initial_non_zero_tiles")
    if v_init != o_init:
        errors.append(
            f"{label_prefix}: stockpile-valid stock initial_non_zero_tiles ({v_init}) != "
            f"stockpile-occupied ({o_init})."
        )
    return errors


def _phase_cases_map(phase, phase_name):
    if not isinstance(phase, dict):
        return {}
    if isinstance(phase.get("cases"), dict):
        return phase["cases"]
    if "case" in phase and phase["case"] is not None:
        return {phase_name: phase["case"]}
    return {}


def _resolve_width_phase_case(width_entry, case_name):
    if not isinstance(width_entry, dict):
        return None
    phases = width_entry.get("phases")
    owning_phase = CASE_OWNING_PHASE.get(case_name)
    if isinstance(phases, dict) and owning_phase is not None:
        return _phase_cases_map(phases.get(owning_phase), owning_phase).get(case_name)
    return width_entry.get("cases", {}).get(case_name)


def _validate_phase_records(phases, required_phases, label_prefix):
    errors = []
    if not isinstance(phases, dict):
        return [f"{label_prefix}: missing phases dictionary."]
    extra_phases = sorted(set(phases.keys()) - set(required_phases))
    if extra_phases:
        errors.append(f"{label_prefix}: unexpected phases {extra_phases}.")
    for phase_name in required_phases:
        if phase_name not in phases:
            errors.append(f"{label_prefix}: missing required phase '{phase_name}'.")
            continue
        phase = phases[phase_name]
        if phase.get("exit_code") != 0:
            errors.append(f"{label_prefix} phase '{phase_name}' exited with {phase.get('exit_code')}.")
        if phase.get("parse_errors"):
            errors.append(f"{label_prefix} phase '{phase_name}' had parse errors: {phase['parse_errors']}")
        phase_cases = _phase_cases_map(phase, phase_name)
        allowed = set(REQUIRED_PHASE_CASES.get(phase_name, ()))
        unexpected = sorted(set(phase_cases.keys()) - allowed)
        if unexpected:
            errors.append(f"{label_prefix} phase '{phase_name}' emitted unexpected cases {unexpected}.")
        if phase.get("unexpected_cases"):
            errors.append(f"{label_prefix} phase '{phase_name}' recorded unexpected_cases {phase['unexpected_cases']}.")
        if phase_name != "write":
            if not phase.get("tiles_file"):
                errors.append(f"{label_prefix} phase '{phase_name}' missing tiles_file.")
            if not phase.get("summary_file"):
                errors.append(f"{label_prefix} phase '{phase_name}' missing summary_file.")
    return errors


def validate_stock_controls(stock_result):
    errors = []
    phases = stock_result.get("phases", {})
    if not stock_result.get("map_sha256"):
        errors.append("Missing map_sha256 from stock control write phase.")
    errors.extend(_validate_phase_records(phases, STOCK_CONTROL_PHASES, "Stock control"))

    valid_case = _phase_cases_map(phases.get("stockpile-valid"), "stockpile-valid").get("stockpile-valid")
    valid_errs = _validate_case_evidence(
        valid_case, 800, "stockpile-valid",
        require_pass=True, expected_occupied=False, require_adjacent=True,
        strict_stockpile_control=True,
        extended_hover=False, expected_mapper=EXPECTED_CASE_MAPPERS["stockpile-valid"],
        expected_mapper_size=EXPECTED_CASE_MAPPER_SIZES["stockpile-valid"],
        case_name="stockpile-valid",
    )
    errors.extend(valid_errs)
    if not valid_errs:
        errors.extend(_validate_case_outcome(
            valid_case, "stockpile-valid", occupied=False, check_pre_click_funds=True,
            extended_hover=False, expected_structure_type=EXPECTED_CASE_STRUCTURE_TYPES["stockpile-valid"],
            expected_mapper_size=EXPECTED_CASE_MAPPER_SIZES["stockpile-valid"],
            require_adjacent=True,
        ))

    occupied_case = _phase_cases_map(phases.get("stockpile-occupied"), "stockpile-occupied").get("stockpile-occupied")
    occupied_errs = _validate_case_evidence(
        occupied_case, 800, "stockpile-occupied",
        require_pass=True, expected_occupied=True, require_adjacent=True,
        strict_stockpile_control=True,
        extended_hover=False, expected_mapper=EXPECTED_CASE_MAPPERS["stockpile-occupied"],
        expected_mapper_size=EXPECTED_CASE_MAPPER_SIZES["stockpile-occupied"],
        case_name="stockpile-occupied",
    )
    errors.extend(occupied_errs)
    if not occupied_errs:
        errors.extend(_validate_case_outcome(
            occupied_case, "stockpile-occupied", occupied=True, check_pre_click_funds=True,
            extended_hover=False, expected_structure_type=EXPECTED_CASE_STRUCTURE_TYPES["stockpile-occupied"],
            expected_mapper_size=EXPECTED_CASE_MAPPER_SIZES["stockpile-occupied"],
            require_adjacent=True,
        ))
    errors.extend(_reconcile_stock_control_pair(valid_case, occupied_case, "Stock control"))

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
        errors.extend(_validate_phase_records(phases, WIDTH_PHASES, f"Width {width_key}"))

        top_cases = entry.get("cases", {})
        unexpected_top = sorted(set(top_cases.keys()) - set(REQUIRED_COMPARISON_CASES))
        if unexpected_top:
            errors.append(f"Width {width_key}: unexpected top-level cases {unexpected_top}.")

        for case_name in REQUIRED_COMPARISON_CASES:
            owning_phase = CASE_OWNING_PHASE[case_name]
            case = _resolve_width_phase_case(entry, case_name)
            if case is None:
                errors.append(f"Width {width_key}: missing required case '{case_name}' from phase '{owning_phase}'.")
                continue
            if case_name in top_cases and top_cases[case_name] != case:
                errors.append(
                    f"Width {width_key}: top-level case '{case_name}' disagrees with owning phase '{owning_phase}' record."
                )
            is_extended = case_name in SEAM_CASES
            expected_occ = case_name == "stockpile-occupied"
            require_adj = case_name in ("stockpile-valid", "stockpile-occupied", "stockpile-near-home")
            strict_ctrl = case_name in ("stockpile-valid", "stockpile-occupied")
            case_label = f"width {width_key} {case_name}"
            case_errs = _validate_case_evidence(
                case, width, case_label,
                require_pass=True, expected_occupied=expected_occ, require_adjacent=require_adj,
                strict_stockpile_control=strict_ctrl,
                extended_hover=is_extended, expected_mapper=EXPECTED_CASE_MAPPERS.get(case_name),
                expected_mapper_size=EXPECTED_CASE_MAPPER_SIZES.get(case_name),
                case_name=case_name,
            )
            errors.extend(case_errs)
            if not case_errs:
                errors.extend(_validate_case_outcome(
                    case, case_label, occupied=expected_occ,
                    check_pre_click_funds=strict_ctrl,
                    extended_hover=is_extended,
                    expected_structure_type=EXPECTED_CASE_STRUCTURE_TYPES.get(case_name),
                    expected_mapper_size=EXPECTED_CASE_MAPPER_SIZES.get(case_name),
                    require_adjacent=require_adj,
                ))
        errors.extend(_reconcile_stock_control_pair(
            _resolve_width_phase_case(entry, "stockpile-valid"),
            _resolve_width_phase_case(entry, "stockpile-occupied"),
            f"Width {width_key}",
        ))
    return len(errors) == 0, errors


def _emit_output(text, stream=None, *, end="", flush=False):
    """Write console text without failing on narrow strict encodings; reuse Shared.game.emit_output when available."""
    target = sys.stdout if stream is None else stream
    if target is None:
        return
    shared_emit = getattr(_shared_game, "emit_output", None)
    if callable(shared_emit):
        try:
            shared_emit(text, target, end=end, flush=flush)
            return
        except UnicodeEncodeError:
            pass
    output = str(text) + end
    if not output:
        return
    try:
        target.write(output)
    except UnicodeEncodeError:
        encoding = getattr(target, "encoding", None) or "ascii"
        try:
            target.write(output.encode(encoding, errors="replace").decode(encoding))
        except UnicodeEncodeError:
            target.write(output.encode("ascii", errors="replace").decode("ascii"))
    if flush and hasattr(target, "flush"):
        target.flush()


def _as_bytes(chunk):
    if not chunk:
        return b""
    if isinstance(chunk, bytes):
        return chunk
    if isinstance(chunk, bytearray):
        return bytes(chunk)
    return str(chunk).encode("utf-8", errors="replace")


def run_phase(exe, data, work, width, phase, log_file):
    try:
        proc = subprocess.run(
            [exe, data, work, f"match-{width}-{phase}"],
            cwd=work,
            env=wide_environment(),
            timeout=180,
            capture_output=True,
            creationflags=NO_WINDOW,
        )
        code = proc.returncode
        log = _as_bytes(proc.stdout) + _as_bytes(proc.stderr)
    except subprocess.TimeoutExpired as error:
        code = 124
        log = _as_bytes(error.stdout) + _as_bytes(error.stderr) + b"\nFixture timed out.\n"
    log_file.write_bytes(log)
    _emit_output(f"{width} {phase}: {code}", sys.stdout, end="\n", flush=True)
    if log:
        _emit_output(log.decode("utf-8", errors="replace").strip(), sys.stdout, end="\n", flush=True)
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
        if cases:
            details["cases"] = cases
            if phase in cases:
                details["case"] = cases[phase]
        allowed = set(REQUIRED_PHASE_CASES.get(phase, ()))
        unexpected = sorted(set(cases.keys()) - allowed)
        if unexpected:
            details["unexpected_cases"] = unexpected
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
    comparison = {}
    for case_name in case_names:
        per_width = {}
        for width in COMPARISON_WIDTHS:
            width_key = str(width)
            case = _resolve_width_phase_case(widths_data.get(width_key), case_name)
            if case is None:
                per_width[width_key] = None
                continue
            buildings = case.get("buildings", {})
            funds = case.get("funds", {})
            stock_rb = case.get("stock_buffer_readback", {})
            watched_rb = case.get("watched_readback", {})
            collection = case.get("collection", {})
            placed = case.get("placed")
            preview_info = case.get("preview", {})
            tile_state = case.get("tile_state", {})
            per_width[width_key] = {
                "checkpoint": case.get("checkpoint"),
                "passed": case.get("passed"),
                "failure_reason": case.get("failure_reason", ""),
                "collection": collection if collection else None,
                "cursor": case.get("cursor"),
                "action_results": case.get("action_results", {}),
                "funds_before": funds.get("before"),
                "funds_after": funds.get("after_settle"),
                "preview_immediate": preview_info.get("immediate_count"),
                "preview_settled": preview_info.get("settled_count"),
                "placed_tiles": placed["count"] if placed is not None else None,
                "click_after_tick_structure_changes": buildings.get("click_after_tick_structure_changes"),
                "settled_structure_changes": buildings.get("settled_structure_changes"),
                "added_matching_count": buildings.get("added_matching_count"),
                "added_buildings": buildings.get("added", []),
                "stock_preview_changes": stock_rb.get("hover_preview_changes"),
                "stock_hover_structure_changes": stock_rb.get("hover_structure_changes"),
                "stock_structure_changes": stock_rb.get("click_structure_changes"),
                "watched_hover_structure_changes": watched_rb.get("hover_structure_changes"),
                "watched_click_structure_changes": watched_rb.get("click_structure_changes"),
                "center_tile_before": tile_state.get("center_before"),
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
                allowed_cases = set(REQUIRED_PHASE_CASES.get(stage, ()))
                for case_name, case_data in cases.items():
                    if case_name in allowed_cases and case_name not in details["cases"]:
                        details["cases"][case_name] = case_data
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
