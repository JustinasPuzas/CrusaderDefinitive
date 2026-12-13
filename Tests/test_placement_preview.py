"""Unit tests for Mods/LargeMaps/check_placement_preview.py and PlacementFootprintProbe.cs."""
import ast
import hashlib
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from typing import Optional
import unittest
from unittest import mock

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(ROOT / "Mods/LargeMaps"))

import check_placement_preview as preview
import Shared.game as shared_game
from Shared.game import GAME_NAME, framework_dir

NO_WINDOW = getattr(shared_game, "NO_WINDOW", getattr(subprocess, "CREATE_NO_WINDOW", 0))


TILES_HEADER = "\t".join(preview.REQUIRED_TILE_COLUMNS)
SUMMARY_HEADER = "\t".join(preview.REQUIRED_SUMMARY_COLUMNS)
SUMMARY_COL_IDX = {name: idx for idx, name in enumerate(preview.REQUIRED_SUMMARY_COLUMNS)}
GRID_COORDS = tuple(
    (dx, dy)
    for dy in range(-preview.PLACEMENT_RADIUS, preview.PLACEMENT_RADIUS + 1)
    for dx in range(-preview.PLACEMENT_RADIUS, preview.PLACEMENT_RADIUS + 1)
)
SEAM_CASE_SPECS = {
    "stockpile-near-home": (52, 5, 10),
    "hovel-west-of-seam": (54, 4, 1),
    "hovel-east-of-seam": (54, 4, 1),
    "granary-east-of-seam": (80, 4, 19),
}


def write_fake_game(root: Path, dll_bytes: Optional[bytes] = None) -> Path:
    game = root / "game"
    dll = game / (GAME_NAME + "_Data") / "Plugins/x86_64/CrusaderDE.dll"
    dll.parent.mkdir(parents=True)
    dll.write_bytes(dll_bytes if dll_bytes is not None else b"stub-dll")
    return game


def tile_row(
    case, mapper, stage, cx, cy, vx, vy, result, dx, dy, *,
    attempt=1, packed=100, structure=0, construction=0, alpha=0, graphic=10,
    height=8, ground_height=8, logic=0x8000, logic2=2, wall=0, organism=0,
):
    return (
        f"{case}\t{attempt}\t{mapper}\t{stage}\t{cx}\t{cy}\t{vx}\t{vy}\t{result}\t"
        f"{dx}\t{dy}\t{packed}\t{structure}\t{construction}\t{alpha}\t{graphic}\t"
        f"{height}\t{ground_height}\t{logic}\t{logic2}\t{wall}\t{organism}"
    )


def default_case_sites(case: str, width: int, *, occupied: bool = False):
    return preview.configured_case_sites(case, width, occupied=occupied)


def _full_placement_spec(cx: int, cy: int, mapper_size: int, struct_type: int):
    if struct_type == 10 and mapper_size == 5:
        quads = ((-2, -2), (1, -2), (-2, 1), (1, 1))
        tile_ids = {}
        b_parts = []
        for idx, (qdx, qdy) in enumerate(quads):
            bid = 55 + idx
            b_parts.append(f"{bid}:10:1@{cx + qdx},{cy + qdy}")
            for oy in (0, 1):
                for ox in (0, 1):
                    tile_ids[(qdx + ox, qdy + oy)] = bid
        return tile_ids, ";".join(b_parts), 4
    if struct_type in (1, 19) and mapper_size == 4:
        tile_ids = {(dx, dy): 55 for dy in range(-2, 2) for dx in range(-2, 2)}
        return tile_ids, f"55:{struct_type}:1@{cx - 2},{cy - 2}", 1
    return None, None, None


def _stage_grid_rows(
    case, mapper, stage, cx, cy, vx, vy, result, *,
    attempt=1, width=800, center_struct=0, base_logic=0x8000,
    center_packed=None, packed_override_all=None, overrides=None,
):
    prefix = f"{case}\t{attempt}\t{mapper}\t{stage}\t{cx}\t{cy}\t{vx}\t{vy}\t{result}\t"
    ov = dict(overrides) if overrides else {}
    rows = []
    for dx, dy in GRID_COORDS:
        cell = ov.get((dx, dy))
        if (dx, dy) == (0, 0):
            default_packed = (
                center_packed
                if center_packed is not None
                else preview._packed_diamond_address(cx, cy, width)
            )
        elif packed_override_all is not None:
            default_packed = packed_override_all
        else:
            default_packed = preview._packed_diamond_address(cx + dx, cy + dy, width)
        if cell is not None or (dx, dy) == (0, 0):
            c = cell or {}
            packed = c.get("packed", default_packed)
            struct = c.get("structure", center_struct if (dx, dy) == (0, 0) else 0)
            const = c.get("construction", 0)
            alpha = c.get("alpha", 0)
            gfx = c.get("graphic", 10)
            height = c.get("height", 8)
            gheight = c.get("ground_height", 8)
            logic = c.get("logic", base_logic)
            logic2 = c.get("logic2", 2)
            wall = c.get("wall", 0)
            org = c.get("organism", 0)
            rows.append(
                f"{prefix}{dx}\t{dy}\t{packed}\t{struct}\t{const}\t{alpha}\t{gfx}\t"
                f"{height}\t{gheight}\t{logic}\t{logic2}\t{wall}\t{org}"
            )
        else:
            rows.append(f"{prefix}{dx}\t{dy}\t{default_packed}\t0\t0\t0\t10\t8\t8\t{base_logic}\t2\t0\t0")
    return rows


def _fmt(val):
    if val is None:
        return ""
    if isinstance(val, bool):
        return "true" if val else "false"
    return str(val)


def _fmt_funds(quad):
    if quad is None:
        return ("", "", "", "")
    return tuple(str(v) for v in quad)


def summary_row(
    case, *, attempt=1, checkpoint="final", width=800, seat=1, mapper=52, mapper_size=5,
    cx=372, cy=370, vx=372, vy=370, attempts=1, passed=True, failure_reason="",
    funds_settled=True, hover_collected=True, click_collected=True, click_skipped_reason="",
    starting_state_valid=True, clear_footprint=True, owned_keep=False, adjacent_stockpile=True,
    initial_stockpiles="6@369,373;7@372,373",
    hover_result=-1, pan_result=None, alternate_result=None, restored_result=None, click_result=-1,
    preview_imm=25, preview_settled=25,
    preview_pan_imm=None, preview_pan=None,
    preview_alternate_imm=None, preview_alternate=None,
    preview_restored_imm=None, preview_restored=None,
    hover_mutated=False,
    click_imm_changes=0, click_after_tick_changes=16, settled_changes=16, committed_tiles=16,
    added_buildings="55:10:1@370,368;56:10:1@373,368;57:10:1@370,371;58:10:1@373,371", added_matching=4,
    funds_before=(1152, 10000, 150, 0),
    funds_at_click=(1153, 10000, 150, 0),
    funds_after_tick=(1154, 10000, 150, 0),
    funds_after=(1185, 10000, 150, 0),
    center=(137613, 0, 0, 8, 8, 0x8000, 2, 0, 0),
    stock_readback=(750, 25, 0, 16),
    observed_stock=16,
    watched_readback=(0, 0, 0),
    observed_added=None,
    observed_initial_changes="",
    initial_changes="",
    observed_stock_preview=None,
    observed_stock_preview_mismatches=None,
    observed_stock_preview_packed="",
):
    obs_add = added_buildings if observed_added is None else observed_added
    return "\t".join([
        _fmt(case), _fmt(attempt), _fmt(checkpoint),
        _fmt(width), _fmt(seat), _fmt(mapper), _fmt(mapper_size),
        _fmt(cx), _fmt(cy), _fmt(vx), _fmt(vy), _fmt(attempts),
        _fmt(passed), _fmt(failure_reason),
        _fmt(funds_settled), _fmt(hover_collected), _fmt(click_collected), _fmt(click_skipped_reason),
        _fmt(starting_state_valid), _fmt(clear_footprint), _fmt(owned_keep),
        _fmt(adjacent_stockpile), _fmt(initial_stockpiles),
        _fmt(hover_result), _fmt(pan_result), _fmt(alternate_result), _fmt(restored_result), _fmt(click_result),
        _fmt(preview_imm), _fmt(preview_settled),
        _fmt(preview_pan_imm), _fmt(preview_pan),
        _fmt(preview_alternate_imm), _fmt(preview_alternate),
        _fmt(preview_restored_imm), _fmt(preview_restored),
        _fmt(hover_mutated),
        _fmt(click_imm_changes), _fmt(click_after_tick_changes), _fmt(settled_changes), _fmt(committed_tiles),
        _fmt(added_buildings), _fmt(added_matching),
        *_fmt_funds(funds_before),
        *_fmt_funds(funds_at_click),
        *_fmt_funds(funds_after_tick),
        *_fmt_funds(funds_after),
        *(_fmt(v) for v in center),
        *(_fmt(v) for v in stock_readback),
        _fmt(observed_stock),
        *(_fmt(v) for v in watched_readback),
        _fmt(obs_add),
        _fmt(observed_initial_changes),
        _fmt(initial_changes),
        _fmt(observed_stock_preview),
        _fmt(observed_stock_preview_mismatches),
        _fmt(observed_stock_preview_packed),
    ])


def default_stockpiles_for_width(width):
    if width == 1600:
        return "6@769,773;7@772,773"
    if width == 3200:
        return "6@1569,1573;7@1572,1573"
    return "6@369,373;7@372,373"


def build_case_rows(
    case: str, *, width=800, passed=True, occupied=False, extended_hover=False,
    mapper=52, mapper_size=5, struct_type=None, preview_tiles=None, placed_tiles=None,
    funds_before=(1152, 10000, 150, 0),
    funds_at_click=(1153, 10000, 150, 0),
    funds_after_tick=(1154, 10000, 150, 0),
    funds_after=(1185, 10000, 150, 0),
    added_buildings=None, added_matching=None,
    initial_stockpiles=None,
    failure_reason="", stock_preview=None, stock_hover_struct=0, stock_struct=None,
    include_hover=True, include_click=True, include_click_after_tick_stage=True,
    include_placed_stage=True, include_activation_stages=True,
    funds_settled=True, starting_state_valid=None, clear_footprint_override=None,
    click_skipped_reason="", checkpoint="final", checkpoint_seq=None, attempt=1, attempts=None,
    before_overrides=None, activation_overrides=None,
    preview_offsets_override=None, placed_offsets_override=None,
    click_immediate_overrides=None, click_after_tick_overrides=None,
    paint_stockpiles_in_before=True,
    cx_override=None, cy_override=None, vx_override=None, vy_override=None,
    packed_override_all=None,
    observed_initial_changes="", initial_changes="",
    final_only=False,
):
    cx, cy, vx, vy = default_case_sites(case, width, occupied=occupied)
    if cx_override is not None:
        cx = cx_override
    if cy_override is not None:
        cy = cy_override
    if vx_override is not None:
        vx = vx_override
    if vy_override is not None:
        vy = vy_override

    min_off, _ = preview._footprint_bounds(mapper_size)
    if struct_type is None:
        struct_type = preview.EXPECTED_CASE_STRUCTURE_TYPES.get(case, 10)
    if preview_tiles is None:
        preview_tiles = 0 if occupied else (mapper_size * mapper_size)
    if placed_tiles is None:
        placed_tiles = 0 if occupied else 16

    placed_tile_ids = {}
    default_added_str = ""
    default_added_matching = 0
    if placed_offsets_override is not None:
        for item in placed_offsets_override:
            if len(item) == 3:
                placed_tile_ids[(item[0], item[1])] = item[2]
            else:
                placed_tile_ids[(item[0], item[1])] = 55
        if placed_tile_ids:
            ax = cx + min(p[0] for p in placed_tile_ids)
            ay = cy + min(p[1] for p in placed_tile_ids)
            default_added_str = f"55:{struct_type}:1@{ax},{ay}"
            default_added_matching = 1
    elif not occupied and placed_tiles == 16 and (
        (struct_type == 10 and mapper_size == 5)
        or (struct_type in (1, 19) and mapper_size == 4)
    ):
        full_tiles, full_added, full_matching = _full_placement_spec(cx, cy, mapper_size, struct_type)
        placed_tile_ids = full_tiles
        default_added_str = full_added
        default_added_matching = full_matching
    elif not occupied and placed_tiles > 0:
        for idx in range(placed_tiles):
            placed_tile_ids[(min_off + idx % mapper_size, min_off + idx // mapper_size)] = 55
        default_added_str = f"55:{struct_type}:1@{cx + min_off},{cy + min_off}"
        default_added_matching = 1

    if added_buildings is None:
        added_buildings = default_added_str
    if added_matching is None:
        added_matching = default_added_matching if added_buildings else 0

    stockpile_str = default_stockpiles_for_width(width) if initial_stockpiles is None else initial_stockpiles
    base_struct = 1 if occupied else 0
    base_logic = 0x8000 if width == 800 else 0
    base_ov = {}
    if paint_stockpiles_in_before and stockpile_str:
        for sp in preview._parse_stockpiles(stockpile_str):
            dx = sp["anchor"][0] - cx
            dy = sp["anchor"][1] - cy
            if abs(dx) <= preview.PLACEMENT_RADIUS and abs(dy) <= preview.PLACEMENT_RADIUS and (dx, dy) != (0, 0):
                base_ov[(dx, dy)] = {"structure": sp["id"]}
    if before_overrides:
        for k, v in before_overrides.items():
            base_ov.setdefault(k, {}).update(v)
    act_ov = {k: dict(v) for k, v in base_ov.items()}
    if activation_overrides:
        for k, v in activation_overrides.items():
            act_ov.setdefault(k, {}).update(v)

    center_packed = preview._packed_diamond_address(cx, cy, width)
    grid_kw = dict(
        attempt=attempt, width=width, center_struct=base_struct,
        base_logic=base_logic, center_packed=center_packed,
        packed_override_all=packed_override_all,
    )

    t_rows = []
    if include_activation_stages:
        t_rows.extend(_stage_grid_rows(case, mapper, "pre-activation", cx, cy, vx, vy, 0, overrides=base_ov, **grid_kw))
        t_rows.extend(_stage_grid_rows(case, mapper, "mapper-activation", cx, cy, vx, vy, 0, overrides=act_ov, **grid_kw))
    t_rows.extend(_stage_grid_rows(case, mapper, "before", cx, cy, vx, vy, 0, overrides=base_ov, **grid_kw))

    hover_ov = {k: dict(v) for k, v in base_ov.items()}
    if preview_offsets_override is not None:
        preview_positions = list(preview_offsets_override)
    elif preview_tiles > 0:
        preview_positions = [
            (min_off + idx % mapper_size, min_off + idx // mapper_size)
            for idx in range(preview_tiles)
        ]
    else:
        preview_positions = []
    for pos in preview_positions:
        cell = hover_ov.setdefault(pos, {})
        cell["construction"] = 99
    effective_preview_count = len(set(preview_positions))

    if include_hover:
        t_rows.extend(_stage_grid_rows(case, mapper, "hover-immediate", cx, cy, vx, vy, -1, overrides=hover_ov, **grid_kw))
        t_rows.extend(_stage_grid_rows(case, mapper, "hover-after-tick", cx, cy, vx, vy, -1, overrides=hover_ov, **grid_kw))
        if extended_hover:
            pan_vx, pan_vy = cx + 8, cy - 6
            t_rows.extend(_stage_grid_rows(case, mapper, "hover-after-pan-immediate", cx, cy, vx, vy, -1, overrides=hover_ov, **grid_kw))
            t_rows.extend(_stage_grid_rows(case, mapper, "hover-after-pan", cx, cy, pan_vx, pan_vy, -1, overrides=hover_ov, **grid_kw))
            if include_activation_stages:
                t_rows.extend(_stage_grid_rows(case, mapper, "alternate-mapper-activation", cx, cy, pan_vx, pan_vy, 0, overrides=base_ov, **grid_kw))
            t_rows.extend(_stage_grid_rows(case, mapper, "hover-after-alternate-mapper-immediate", cx, cy, pan_vx, pan_vy, -1, overrides=hover_ov, **grid_kw))
            t_rows.extend(_stage_grid_rows(case, mapper, "hover-after-alternate-mapper", cx, cy, vx, vy, -1, overrides=hover_ov, **grid_kw))
            if include_activation_stages:
                t_rows.extend(_stage_grid_rows(case, mapper, "restoring-mapper-activation", cx, cy, vx, vy, 0, overrides=base_ov, **grid_kw))
            t_rows.extend(_stage_grid_rows(case, mapper, "hover-after-restoring-mapper-immediate", cx, cy, vx, vy, -1, overrides=hover_ov, **grid_kw))
            t_rows.extend(_stage_grid_rows(case, mapper, "hover-after-restoring-mapper", cx, cy, vx, vy, -1, overrides=hover_ov, **grid_kw))

    placed_ov = {k: dict(v) for k, v in base_ov.items()}
    for pos, sid in placed_tile_ids.items():
        cell = placed_ov.setdefault(pos, {})
        cell["structure"] = sid
    effective_placed_count = len(placed_tile_ids)

    if stock_preview is None:
        stock_preview = 0 if (occupied or width != 800 or effective_preview_count == 0) else effective_preview_count
    if stock_struct is None:
        stock_struct = 0 if (occupied or width != 800 or effective_placed_count == 0) else effective_placed_count

    if include_click:
        if click_immediate_overrides is not None:
            imm_ov = {k: dict(v) for k, v in base_ov.items()}
            for k, v in click_immediate_overrides.items():
                imm_ov.setdefault(k, {}).update(v)
        else:
            imm_ov = base_ov
        t_rows.extend(_stage_grid_rows(case, mapper, "click-immediate", cx, cy, vx, vy, -1, overrides=imm_ov, **grid_kw))
        if include_click_after_tick_stage:
            if click_after_tick_overrides is not None:
                tick_ov = {k: dict(v) for k, v in base_ov.items()}
                for k, v in click_after_tick_overrides.items():
                    tick_ov.setdefault(k, {}).update(v)
            elif include_placed_stage:
                tick_ov = placed_ov
            else:
                tick_ov = base_ov
            t_rows.extend(_stage_grid_rows(case, mapper, "click-after-tick", cx, cy, vx, vy, -1, overrides=tick_ov, **grid_kw))

    if include_click and include_placed_stage:
        t_rows.extend(_stage_grid_rows(case, mapper, "placed", cx, cy, vx, vy, -1, overrides=placed_ov, **grid_kw))

    if click_immediate_overrides is not None:
        imm_struct_changes = sum(
            1 for pos, cell in click_immediate_overrides.items()
            if "structure" in cell and cell["structure"] != base_ov.get(pos, {}).get("structure", base_struct if pos == (0, 0) else 0)
        )
    else:
        imm_struct_changes = 0

    if click_after_tick_overrides is not None:
        tick_struct_changes = sum(
            1 for pos, cell in click_after_tick_overrides.items()
            if "structure" in cell and cell["structure"] != base_ov.get(pos, {}).get("structure", base_struct if pos == (0, 0) else 0)
        )
    elif include_placed_stage:
        tick_struct_changes = effective_placed_count
    else:
        tick_struct_changes = 0

    valid_start = True if starting_state_valid is None else starting_state_valid
    stock_init = 750 if width == 800 else 0
    center_b_ov = base_ov.get((0, 0), {})
    center_b_struct = center_b_ov.get("structure", base_struct)
    center_b_wall = center_b_ov.get("wall", 0)
    center_b_org = center_b_ov.get("organism", 0)
    center_b_height = center_b_ov.get("height", 8)
    center_b_gheight = center_b_ov.get("ground_height", 8)
    center_b_logic = center_b_ov.get("logic", base_logic)
    center_b_logic2 = center_b_ov.get("logic2", 2)
    center_after_struct = placed_ov.get((0, 0), {}).get("structure", center_b_struct)
    center_base = (
        center_packed, center_b_struct, None,
        center_b_height, center_b_gheight, center_b_logic, center_b_logic2, center_b_wall, center_b_org,
    )
    center_final = (
        center_packed, center_b_struct, center_after_struct,
        center_b_height, center_b_gheight, center_b_logic, center_b_logic2, center_b_wall, center_b_org,
    )
    total_attempts = attempt if attempts is None else attempts

    preview_packed_sorted = sorted(
        preview._packed_diamond_address(cx + dx, cy + dy, width)
        for dx, dy in set(preview_positions)
    ) if width == 800 else []
    hover_cp_names = set(preview.HOVER_STAGES_SEAM if extended_hover else preview.HOVER_STAGES_CONTROL)

    def _make_cp_row(cp_name):
        order = preview.CHECKPOINT_ORDER[cp_name]
        is_terminal = cp_name in ("final", "setup-failed")
        at_or_after_act = order >= preview.CHECKPOINT_ORDER["mapper-activation"]
        at_or_after_before = order >= preview.CHECKPOINT_ORDER["before"]
        at_or_after_h_imm = include_hover and order >= preview.CHECKPOINT_ORDER["hover-immediate"]
        at_or_after_h_tick = include_hover and order >= preview.CHECKPOINT_ORDER["hover-after-tick"]
        at_or_after_pan_imm = include_hover and extended_hover and order >= preview.CHECKPOINT_ORDER["hover-after-pan-immediate"]
        at_or_after_pan = include_hover and extended_hover and order >= preview.CHECKPOINT_ORDER["hover-after-pan"]
        at_or_after_alt_imm = include_hover and extended_hover and order >= preview.CHECKPOINT_ORDER["hover-after-alternate-mapper-immediate"]
        at_or_after_alt = include_hover and extended_hover and order >= preview.CHECKPOINT_ORDER["hover-after-alternate-mapper"]
        at_or_after_res_imm = include_hover and extended_hover and order >= preview.CHECKPOINT_ORDER["hover-after-restoring-mapper-immediate"]
        at_or_after_res = include_hover and extended_hover and order >= preview.CHECKPOINT_ORDER["hover-after-restoring-mapper"]
        at_or_after_click_imm = include_click and order >= preview.CHECKPOINT_ORDER["click-immediate"]
        at_or_after_click_tick = include_click and order >= preview.CHECKPOINT_ORDER["click-after-tick"]
        at_or_after_placed = include_click and include_placed_stage and order >= preview.CHECKPOINT_ORDER["placed"]
        if at_or_after_click_tick and include_placed_stage:
            cp_added = added_buildings
            cp_obs_added = added_buildings
            cp_added_matching = added_matching
            cp_stock_click = stock_struct
            cp_obs_stock = stock_struct
        elif at_or_after_click_imm:
            cp_added = ""
            cp_obs_added = ""
            cp_added_matching = 0
            cp_obs_stock = imm_struct_changes if width == 800 else 0
            cp_stock_click = cp_obs_stock
        else:
            cp_added = ""
            cp_obs_added = ""
            cp_added_matching = None
            cp_stock_click = None
            cp_obs_stock = stock_hover_struct if at_or_after_act else None
        cp_obs_watched = 0 if at_or_after_act else None
        cp_watched_hover = 0 if at_or_after_act else None
        cp_watched_click = 0 if at_or_after_click_imm else None
        cp_stock_prev = stock_preview if at_or_after_h_imm else (0 if at_or_after_act else None)
        if not at_or_after_act:
            cp_obs_prev = None
            cp_obs_prev_mis = None
            cp_obs_prev_packed = ""
        elif cp_name in hover_cp_names and include_hover:
            cp_obs_prev = stock_preview
            if width == 800:
                if occupied:
                    cp_obs_prev_packed = ";".join(str(1000 + i) for i in range(stock_preview)) if stock_preview > 0 else ""
                    cp_obs_prev_mis = stock_preview
                elif stock_preview == len(preview_packed_sorted):
                    cp_obs_prev_packed = ";".join(str(p) for p in preview_packed_sorted)
                    cp_obs_prev_mis = 0
                else:
                    cp_obs_prev_packed = ";".join(str(1000 + i) for i in range(stock_preview)) if stock_preview > 0 else ""
                    cp_obs_prev_mis = abs(stock_preview - len(preview_packed_sorted))
            else:
                cp_obs_prev_packed = ";".join(str(1000 + i) for i in range(stock_preview)) if stock_preview > 0 else ""
                cp_obs_prev_mis = stock_preview
        else:
            cp_obs_prev = 0
            cp_obs_prev_mis = 0
            cp_obs_prev_packed = ""
        eff_clear = (not occupied) if clear_footprint_override is None else clear_footprint_override
        return summary_row(
            case, attempt=attempt, checkpoint=cp_name, width=width,
            mapper=mapper, mapper_size=mapper_size if at_or_after_act else None,
            cx=cx, cy=cy, vx=vx, vy=vy, attempts=total_attempts,
            passed=passed if is_terminal else None,
            failure_reason=failure_reason if (is_terminal or cp_name == "placed" or (cp_name == "before" and valid_start is False)) else "",
            funds_settled=funds_settled,
            hover_collected=include_hover and (order >= preview.CHECKPOINT_ORDER["click-immediate"]),
            click_collected=at_or_after_placed,
            click_skipped_reason=click_skipped_reason if (is_terminal or (cp_name == "before" and valid_start is False)) else "",
            starting_state_valid=valid_start if at_or_after_before else None,
            clear_footprint=eff_clear if at_or_after_before else None,
            owned_keep=occupied if at_or_after_before else None,
            adjacent_stockpile=True if at_or_after_before else None,
            initial_stockpiles=stockpile_str,
            hover_result=-1 if at_or_after_h_imm else None,
            pan_result=-1 if at_or_after_pan_imm else None,
            alternate_result=-1 if at_or_after_alt_imm else None,
            restored_result=-1 if at_or_after_res_imm else None,
            click_result=-1 if at_or_after_click_imm else None,
            preview_imm=effective_preview_count if at_or_after_h_imm else None,
            preview_settled=effective_preview_count if at_or_after_h_tick else None,
            preview_pan_imm=effective_preview_count if at_or_after_pan_imm else None,
            preview_pan=effective_preview_count if at_or_after_pan else None,
            preview_alternate_imm=effective_preview_count if at_or_after_alt_imm else None,
            preview_alternate=effective_preview_count if at_or_after_alt else None,
            preview_restored_imm=effective_preview_count if at_or_after_res_imm else None,
            preview_restored=effective_preview_count if at_or_after_res else None,
            hover_mutated=(stock_hover_struct > 0) if at_or_after_act else None,
            click_imm_changes=imm_struct_changes if at_or_after_click_imm else None,
            click_after_tick_changes=tick_struct_changes if at_or_after_click_tick else None,
            settled_changes=effective_placed_count if at_or_after_placed else None,
            committed_tiles=effective_placed_count if at_or_after_placed else None,
            added_buildings=cp_added,
            added_matching=cp_added_matching,
            funds_before=funds_before,
            funds_at_click=funds_at_click if at_or_after_click_imm else None,
            funds_after_tick=funds_after_tick if at_or_after_click_tick else None,
            funds_after=funds_after if at_or_after_placed else None,
            center=center_final if at_or_after_placed else center_base,
            stock_readback=(
                stock_init,
                cp_stock_prev,
                stock_hover_struct if at_or_after_act else None,
                cp_stock_click,
            ),
            observed_stock=cp_obs_stock,
            watched_readback=(cp_obs_watched, cp_watched_hover, cp_watched_click),
            observed_added=cp_obs_added,
            observed_initial_changes=observed_initial_changes if at_or_after_click_imm else "",
            initial_changes=initial_changes if at_or_after_click_imm else "",
            observed_stock_preview=cp_obs_prev,
            observed_stock_preview_mismatches=cp_obs_prev_mis,
            observed_stock_preview_packed=cp_obs_prev_packed,
        )

    if checkpoint_seq is not None:
        s_rows = [_make_cp_row(cp) for cp in checkpoint_seq]
    elif final_only or checkpoint != "final" or not (include_hover and include_click and include_placed_stage):
        s_rows = [_make_cp_row(checkpoint)]
    else:
        cp_seq = preview.REQUIRED_SEAM_CHECKPOINTS if extended_hover else preview.REQUIRED_CONTROL_CHECKPOINTS
        s_rows = [_make_cp_row(cp) for cp in cp_seq]
    return t_rows, s_rows


def write_case_artifacts(work: Path, case: str, **kwargs):
    t_rows, s_rows = build_case_rows(case, **kwargs)
    (work / "placement-tiles.tsv").write_text("\n".join([TILES_HEADER, *t_rows]) + "\n", encoding="utf-8")
    (work / "placement-summary.tsv").write_text("\n".join([SUMMARY_HEADER, *s_rows]) + "\n", encoding="utf-8")


def write_seam_phase_artifacts(
    work: Path, case_name: str, *, width=800, passed=True, extended_hover=True,
    extra_cases=None, final_only=False, stock_preview_override=None,
    cx_override=None, cy_override=None, vx_override=None, vy_override=None,
):
    mapper, mapper_size, struct_type = SEAM_CASE_SPECS[case_name]
    cx, cy, _, _ = default_case_sites(case_name, width)
    min_off, _ = preview._footprint_bounds(mapper_size)
    if passed:
        kw = dict(
            width=width, mapper=mapper, mapper_size=mapper_size, struct_type=struct_type,
            passed=True, occupied=False, extended_hover=extended_hover,
            stock_preview=stock_preview_override,
            stock_hover_struct=0,
            cx_override=cx_override, cy_override=cy_override,
            vx_override=vx_override, vy_override=vy_override,
            final_only=final_only,
        )
    else:
        kw = dict(
            width=width, mapper=mapper, mapper_size=mapper_size, struct_type=struct_type,
            passed=False, occupied=False, extended_hover=extended_hover,
            preview_tiles=0, placed_tiles=0,
            added_buildings=f"55:{struct_type}:1@{cx + min_off},{cy + min_off}" if width == 3200 else "",
            added_matching=1 if width == 3200 else 0,
            failure_reason=f"Width {width} {case_name} failed.",
            stock_preview=(25 if width != 3200 else 5) if stock_preview_override is None else stock_preview_override,
            stock_hover_struct=0,
            stock_struct=0 if width == 1600 else 4,
            cx_override=cx_override, cy_override=cy_override,
            vx_override=vx_override, vy_override=vy_override,
            final_only=final_only,
        )
    t_rows, s_rows = build_case_rows(case_name, **kw)
    all_tiles = [TILES_HEADER, *t_rows]
    all_summaries = [SUMMARY_HEADER, *s_rows]
    if extra_cases:
        for extra_t, extra_s in extra_cases:
            all_tiles.extend(extra_t)
            all_summaries.extend(extra_s)
    (work / "placement-tiles.tsv").write_text("\n".join(all_tiles) + "\n", encoding="utf-8")
    (work / "placement-summary.tsv").write_text("\n".join(all_summaries) + "\n", encoding="utf-8")


CSHARP_SAMPLER_STUB = r"""
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

internal static class Enums
{
    internal enum Goods { STORED_WOOD_PLANKS = 2, STORED_STONE_BLOCKS = 4 }
    internal enum eMappers { MAPPER_STOCKPILE = 52, MAPPER_HOVEL = 54, MAPPER_GRANARY = 80 }
}

internal static unsafe class EngineInterface
{
    internal struct LoadMapReturnData { public int mapSize, playerID, errorCode, multiplayerMap; }
    internal struct LogicDebugInfo
    {
        public int structure_layer, construction_gfx_layer, alpha_gfx_layer, gfx_layer, mapOfset;
        public int height_layer, default_height_layer, logic_layer, logic2_layer, wall_gfx_layer, organism_layer;
    }

    internal static string Scenario = "normal";
    internal static int MapWidth = 800;
    internal static int HoverCalls, ClickCalls, TickCalls, StartActionCalls, TileReadCalls, PostClickTicks;
    internal static int MutatedRelocatedStructure = 0;
    internal static IntPtr StockModuleBase;
    internal static List<Crusader.Game.Building> LiveBuildings = new List<Crusader.Game.Building>();
    internal static int Clock = 1150, Gold = 10000, Wood = 150, Stone = 0;
    internal static Dictionary<long, int> PlacedTiles = new Dictionary<long, int>();
    internal static Dictionary<long, int> WallTiles = new Dictionary<long, int>();
    internal static bool HoverActive = false;
    internal static bool AlphaOnlyHover = false;
    internal static int HoverX = -1, HoverY = -1, HoverMinOff = -2, HoverMaxOff = 2;
    internal static int ActiveClickX = -1, ActiveClickY = -1, ActiveClickMapper = 52;

    private static long TileKey(int x, int y) { return ((long)x << 32) | (uint)y; }

    internal static void Reset(string scenario, IntPtr moduleBase)
    {
        Scenario = scenario;
        MapWidth = scenario.StartsWith("wide1600-") ? 1600 : 800;
        int mid = MapWidth / 2;
        int keepX = mid - 35, keepY = mid - 26;
        int spX = mid - 28, spY = mid - 27;
        StockModuleBase = moduleBase;
        HoverCalls = 0; ClickCalls = 0; TickCalls = 0; StartActionCalls = 0; TileReadCalls = 0; PostClickTicks = 0;
        MutatedRelocatedStructure = 0;
        PlacedTiles.Clear();
        WallTiles.Clear();
        HoverActive = false; AlphaOnlyHover = false; HoverX = -1; HoverY = -1; HoverMinOff = -2; HoverMaxOff = 2;
        ActiveClickX = -1; ActiveClickY = -1; ActiveClickMapper = 52;
        Clock = 1150; Gold = 10000; Wood = 150; Stone = 0;
        LiveBuildings = new List<Crusader.Game.Building>
        {
            new Crusader.Game.Building { Id = 1, Type = 40, Owner = 1, X = keepX, Y = keepY },
            new Crusader.Game.Building { Id = 6, Type = 10, Owner = 1, X = spX, Y = spY }
        };
        if (scenario == "missing-home-stockpile")
            LiveBuildings.RemoveAll(b => b.Type == 10);
        else
            PlacedTiles[TileKey(spX, spY)] = 6;
        if (scenario == "hovel-neighbor-blocker-at-plus2")
        {
            // Place walls and structure blockers at offset (+2,0) and (0,+2) from BOTH hovel-west-of-seam candidates (388,410) and (388,415).
            WallTiles[TileKey(388 + 2, 410)] = 5;
            PlacedTiles[TileKey(388, 410 + 2)] = 88;
            WallTiles[TileKey(388 + 2, 415)] = 5;
            PlacedTiles[TileKey(388, 415 + 2)] = 88;
        }
        ZeroStockBuffers();
    }

    internal static void KillAbruptly()
    {
        Console.WriteLine("COUNTS:hovers={0},clicks={1},ticks={2},tilereads={3}",
            HoverCalls, ClickCalls, TickCalls, TileReadCalls);
        Console.Out.Flush();
        Process.GetCurrentProcess().Kill();
    }

    private static void ZeroStockBuffers()
    {
        byte* image = (byte*)StockModuleBase.ToPointer();
        uint* cLayer = (uint*)(image + 0x4411fb0);
        ushort* sLayer = (ushort*)(image + 0x4b6aa50);
        for (int i = 0; i < 320800; i++) { cLayer[i] = 0; sLayer[i] = 0; }
    }

    internal static void ClearStockConstruction()
    {
        byte* image = (byte*)StockModuleBase.ToPointer();
        uint* cLayer = (uint*)(image + 0x4411fb0);
        for (int i = 0; i < 320800; i++) cLayer[i] = 0;
    }

    internal static void MutateStockConstruction(int idx, uint val)
    {
        byte* image = (byte*)StockModuleBase.ToPointer();
        uint* cLayer = (uint*)(image + 0x4411fb0);
        cLayer[idx] = val;
    }

    internal static void PaintStockPreview(int mapper, int cx, int cy, bool writeStock, int stockDx = 0, int stockDy = 0)
    {
        int sz = DLL_GetMapperSize(mapper);
        int minOff = -(sz / 2);
        int maxOff = minOff + sz - 1;
        HoverActive = true;
        HoverX = cx;
        HoverY = cy;
        HoverMinOff = minOff;
        HoverMaxOff = maxOff;
        ClearStockConstruction();
        if (!writeStock) return;
        byte* image = (byte*)StockModuleBase.ToPointer();
        uint* cLayer = (uint*)(image + 0x4411fb0);
        for (int dy = minOff; dy <= maxOff; dy++)
            for (int dx = minOff; dx <= maxOff; dx++)
                cLayer[WideMatchProbe.PackedDiamondAddress(cx + stockDx + dx, cy + stockDy + dy, 800)] = 42;
    }

    internal static void PlaceFullBuilding(int mapper, int x, int y, bool writeStock, int baseId)
    {
        if (mapper == 52)
        {
            int[][] quads = { new[] { -2, -2 }, new[] { 1, -2 }, new[] { -2, 1 }, new[] { 1, 1 } };
            for (int qi = 0; qi < quads.Length; qi++)
            {
                int bid = baseId + qi;
                int ax = x + quads[qi][0];
                int ay = y + quads[qi][1];
                LiveBuildings.Add(new Crusader.Game.Building { Id = bid, Type = 10, Owner = 1, X = ax, Y = ay });
                for (int oy = 0; oy < 2; oy++)
                    for (int ox = 0; ox < 2; ox++)
                    {
                        int tx = ax + ox, ty = ay + oy;
                        PlacedTiles[TileKey(tx, ty)] = bid;
                        if (writeStock && MapWidth == 800)
                            MutateStockStructure(WideMatchProbe.PackedDiamondAddress(tx, ty, 800), (ushort)bid);
                    }
            }
        }
        else
        {
            int bType = mapper == 54 ? 1 : 19;
            int ax = x - 2, ay = y - 2;
            LiveBuildings.Add(new Crusader.Game.Building { Id = baseId, Type = bType, Owner = 1, X = ax, Y = ay });
            for (int oy = 0; oy < 4; oy++)
                for (int ox = 0; ox < 4; ox++)
                {
                    int tx = ax + ox, ty = ay + oy;
                    PlacedTiles[TileKey(tx, ty)] = baseId;
                    if (writeStock && MapWidth == 800)
                        MutateStockStructure(WideMatchProbe.PackedDiamondAddress(tx, ty, 800), (ushort)baseId);
                }
        }
    }

    internal static void MutateStockStructure(int idx, ushort val)
    {
        byte* image = (byte*)StockModuleBase.ToPointer();
        ushort* sLayer = (ushort*)(image + 0x4b6aa50);
        sLayer[idx] = val;
    }

    internal static void DLL_StartMapAction(int mapper)
    {
        StartActionCalls++;
        HoverActive = false;
        AlphaOnlyHover = false;
        ClearStockConstruction();
        if (Scenario == "activation-imm-relocated-mut" && StartActionCalls == 1)
            MutatedRelocatedStructure = 88;
        if (Scenario == "remote-relocated-write-during-activation" && StartActionCalls == 1)
            PlacedTiles[TileKey(388, 410)] = 91; // First west-hovel site, outside stockpile's 25x25 window!
        if (Scenario == "fallback-attempt-33-remote-write" && StartActionCalls == 1)
            PlacedTiles[TileKey(393, 373)] = 91; // Offset (12,0) from fallback attempt 33 at (381,373)!
        if (Scenario == "timber-spend-then-activation-abort" && mapper == 54)
            MutateStockStructure(107, 44);
        if (Scenario == "alt-activation-stock" && StartActionCalls == 2)
            MutateStockStructure(105, 66);
        if (Scenario == "wide1600-activation-stock-construction-write" && StartActionCalls == 1)
        {
            MutateStockConstruction(500, 42);
            MutateStockConstruction(501, 42);
            MutateStockConstruction(502, 42);
        }
    }
    internal static int DLL_GetMapperSize(int mapper)
    {
        if (Scenario == "stockpile-wrong-mapper-size-4" && mapper == 52) return 4;
        return mapper == 52 ? 5 : 4;
    }

    internal static int DLL_MapAction(int mapper, int x, int y, int arg, int seat, bool a, bool isHover, int clickFlag)
    {
        if (isHover)
        {
            HoverCalls++;
            if (Scenario == "occupied-transient-click-stock" || Scenario == "interrupt-click-first-tick")
            {
                HoverActive = false;
                ClearStockConstruction();
            }
            else if (Scenario == "displaced-preview-and-placement")
            {
                // Draw preview displaced by (+10,+10) at (382,380) instead of cursor (372,370)!
                PaintStockPreview(mapper, x + 10, y + 10, true);
            }
            else if (Scenario == "stock-preview-displaced-800")
            {
                // Local preview is exact at (x,y), but stock 0x4411fb0 writes 25 cells displaced by (+20,0)!
                PaintStockPreview(mapper, x, y, true, 20, 0);
            }
            else if (Scenario == "stock-preview-missing-on-immediate-hover-800")
            {
                // Immediate hover leaves stock 0x4411fb0 untouched (written only later during TickAt!).
                PaintStockPreview(mapper, x, y, HoverCalls > 1);
            }
            else if (Scenario == "alpha-only-immediate-hover-then-tick1-stock-800" && HoverCalls == 1)
            {
                // Draw full immediate footprint using alpha alone (0 local construction, 0 stock construction);
                // TickAt will populate construction + stock construction on tick 1.
                AlphaOnlyHover = true;
                PaintStockPreview(mapper, x, y, false);
            }
            else
            {
                AlphaOnlyHover = false;
                PaintStockPreview(mapper, x, y, MapWidth == 800);
            }
            if ((Scenario == "stock-hover-imm" || Scenario == "seam-taint-isolation") && HoverCalls == 1)
                MutateStockStructure(100, 99);
            if (Scenario == "relocated-hover-imm" && HoverCalls == 1)
                MutatedRelocatedStructure = 77;
            if (Scenario == "pan-imm-stock" && HoverCalls == 2)
                MutateStockStructure(101, 88);
        }
        else
        {
            ClickCalls++;
            PostClickTicks = 0;
            ActiveClickX = x; ActiveClickY = y; ActiveClickMapper = mapper;
            HoverActive = false;
            AlphaOnlyHover = false;
            ClearStockConstruction();
            if (Scenario == "displaced-preview-and-placement" || Scenario == "displaced-placement-only")
            {
                int newId = 55;
                LiveBuildings.Add(new Crusader.Game.Building { Id = newId, Type = 10, Owner = 1, X = x + 10, Y = y + 10 });
                PlacedTiles[TileKey(x + 10, y + 10)] = newId;
                PlacedTiles[TileKey(x + 11, y + 10)] = newId;
            }
            else if (Scenario == "occupied-transient-click-stock" || Scenario == "interrupt-click-first-tick")
            {
                MutateStockStructure(250, 77);
            }
            else if (Scenario == "seam-transient-click-taint" && ClickCalls == 1)
            {
                MutateStockStructure(251, 88);
                PlacedTiles[TileKey(388, 410)] = 88;
                LiveBuildings.Add(new Crusader.Game.Building { Id = 99, Type = 10, Owner = 1, X = x, Y = y });
            }
            else if (Scenario == "valid-plus-transient-stock-write" && ClickCalls == 1)
            {
                // Transient stock write at index 250 immediately on click; cleared on tick 1 when the full valid 16-tile placement lands.
                MutateStockStructure(250, 77);
            }
            else if (Scenario == "valid-plus-transient-in-footprint-relocated" && ClickCalls == 1)
            {
                PlaceFullBuilding(52, x, y, true, 55);
                PlacedTiles[TileKey(x, y)] = 77;
            }
            else if (Scenario == "valid-plus-reused-building-slot" && ClickCalls == 1)
            {
                LiveBuildings.Add(new Crusader.Game.Building { Id = 55, Type = 1, Owner = 1, X = x + 1, Y = y });
            }
            else if (Scenario == "valid-stockpile-zero-stock-writes" && ClickCalls == 1)
            {
                // Full 4-quadrant 16-tile local placement with ZERO writes to stock structure buffer 0x4b6aa50.
                PlaceFullBuilding(52, x, y, false, 55);
            }
            else if (Scenario == "valid-stockpile-partial-single-tile" && ClickCalls == 1)
            {
                // Full 25-tile preview, but only 1 stockpile building and 1 tile (both local & stock).
                int ax = x - 2, ay = y - 2;
                LiveBuildings.Add(new Crusader.Game.Building { Id = 55, Type = 10, Owner = 1, X = ax, Y = ay });
                PlacedTiles[TileKey(ax, ay)] = 55;
                MutateStockStructure(WideMatchProbe.PackedDiamondAddress(ax, ay, 800), 55);
            }
            else if (Scenario == "stockpile-wrong-mapper-size-4" && ClickCalls == 1)
            {
                int ax = x - 2, ay = y - 2;
                LiveBuildings.Add(new Crusader.Game.Building { Id = 55, Type = 10, Owner = 1, X = ax, Y = ay });
                PlacedTiles[TileKey(ax, ay)] = 55;
                MutateStockStructure(WideMatchProbe.PackedDiamondAddress(ax, ay, 800), 55);
            }
            else if ((Scenario == "wide1600-click-stock-construction-write" ||
                      Scenario == "wide1600-interrupt-after-click-stock-construction-write") && ClickCalls == 1)
            {
                PlaceFullBuilding(mapper, x, y, false, 55);
                MutateStockConstruction(600, 99);
                MutateStockConstruction(601, 99);
            }
            else if (Scenario == "interrupt-click-tick2-disappeared-buildings" && ClickCalls == 1)
            {
                LiveBuildings.Add(new Crusader.Game.Building { Id = 55, Type = 10, Owner = 1, X = x - 2, Y = y - 2 });
            }
            else if (Scenario == "interrupt-click-watched-write" && ClickCalls == 1)
            {
                PlacedTiles[TileKey(388, 410)] = 99;
            }
            else if (Scenario == "failed-click-stock-corruption" && mapper == 52)
            {
                // Mimic 3200 stockpile-near-home: writes 4 stock structure tiles and 0 relocated tiles!
                MutateStockStructure(200, 47);
                MutateStockStructure(201, 48);
                MutateStockStructure(202, 49);
                MutateStockStructure(203, 50);
                LiveBuildings.Add(new Crusader.Game.Building { Id = 47, Type = 10, Owner = 1, X = x, Y = y });
            }
            else if (Scenario == "transient-funds-drop-stops-fallback")
            {
                // Click 1 (stockpile-near-home) succeeds cleanly; Click 2 (hovel-west-of-seam attempt 1) refuses with 0 occupancy change
                // while TickAt transiently drops timber 150 -> 140 on tick 1 and restores 150 before settle.
                if (mapper == 52)
                    PlaceFullBuilding(mapper, x, y, true, 55);
                else if (ClickCalls >= 3)
                    PlaceFullBuilding(mapper, x, y, true, 65);
            }
            else if (Scenario == "clean-refusal-retries-fallback")
            {
                // Attempt 1 (ClickCalls == 1) cleanly refuses with 0 occupancy / 0 funds change;
                // Attempt 2 (ClickCalls == 2) places a full valid 4x4 hovel.
                if (ClickCalls >= 2)
                {
                    PlaceFullBuilding(mapper, x, y, true, 55);
                    Wood -= 6;
                }
            }
            else if (Scenario == "missing-home-stockpile" || Scenario == "normal" ||
                     Scenario == "seam-taint-isolation" || Scenario == "timber-spend-then-activation-abort" ||
                     Scenario == "single-seam-clean" || Scenario == "interrupt-click-settle" ||
                     Scenario == "hovel-neighbor-blocker-at-plus2" ||
                     Scenario == "stock-preview-displaced-800" ||
                     Scenario == "stock-preview-missing-on-immediate-hover-800")
            {
                int baseId = 55 + (ClickCalls - 1) * 4;
                PlaceFullBuilding(mapper, x, y, MapWidth == 800, baseId);
                if (Scenario == "timber-spend-then-activation-abort" && mapper == 52)
                    Wood -= 10;
            }
        }
        return -1;
    }

    internal static void DLL_GetLayerDebug(int x, int y, byte* raw)
    {
        TileReadCalls++;
        var info = (LogicDebugInfo*)raw;
        int packed = WideMatchProbe.PackedDiamondAddress(x, y, MapWidth);
        if (Scenario == "bad-hover-packed-address" && HoverCalls == 1 && x == HoverX && y == HoverY)
            packed = 999999;
        info->mapOfset = packed;
        info->height_layer = 8; info->default_height_layer = 8;
        info->logic_layer = 0x8000; info->logic2_layer = 2;
        int wallVal;
        info->wall_gfx_layer = WallTiles.TryGetValue(TileKey(x, y), out wallVal) ? wallVal : 0;
        info->organism_layer = 0;
        info->gfx_layer = 10;
        bool inHoverBox = HoverActive && x >= HoverX + HoverMinOff && x <= HoverX + HoverMaxOff &&
                          y >= HoverY + HoverMinOff && y <= HoverY + HoverMaxOff;
        info->alpha_gfx_layer = (inHoverBox && AlphaOnlyHover) ? 42 : 0;
        info->construction_gfx_layer = (inHoverBox && !AlphaOnlyHover) ? 42 : 0;
        int mid = MapWidth / 2;
        int placedId;
        if (x == mid - 35 && y == mid - 26) info->structure_layer = 1;
        else if (MutatedRelocatedStructure != 0 && x == mid - 28 && y == mid - 30) info->structure_layer = MutatedRelocatedStructure;
        else if (PlacedTiles.TryGetValue(TileKey(x, y), out placedId)) info->structure_layer = placedId;
        else info->structure_layer = 0;
    }
}

namespace Crusader.Game
{
    internal static class GameBuild
    {
        internal static IntPtr RequireSupportedModule() { return EngineInterface.StockModuleBase; }
    }
    internal sealed class Building { internal int Id, Type, Owner, X, Y; }
    internal sealed class BuildOption
    {
        internal string Name; internal Enums.eMappers Mapper; internal int Structure;
        internal static BuildOption Find(string name)
        {
            if (name == "stockpile") return new BuildOption { Name = "stockpile", Mapper = Enums.eMappers.MAPPER_STOCKPILE, Structure = 10 };
            if (name == "hovel") return new BuildOption { Name = "hovel", Mapper = Enums.eMappers.MAPPER_HOVEL, Structure = 1 };
            if (name == "granary") return new BuildOption { Name = "granary", Mapper = Enums.eMappers.MAPPER_GRANARY, Structure = 19 };
            throw new ArgumentException(name);
        }
    }
    internal sealed class PlayerEconomy
    {
        internal int Clock, Gold, Wood, Stone;
        internal int Stock(Enums.Goods g) { return g == Enums.Goods.STORED_WOOD_PLANKS ? Wood : Stone; }
    }
    internal sealed class Battlefield
    {
        internal IEnumerable<Building> Buildings() { return EngineInterface.LiveBuildings.ToList(); }
    }
}

internal sealed unsafe partial class WideMatchProbe
{
    private readonly int width, mid;
    private readonly string dir;
    private bool checkApproaches;
    internal int LocalSeat = 1;
    internal int StartX(int seat) { return mid - 35; }
    internal int StartY(int seat) { return mid - 26; }
    internal bool Inside(int x, int y)
    {
        if (y < 5 || y >= width - 5) return false;
        int left = mid - Math.Min(y + 1, width - y);
        return x >= left + 5 && x < width - left - 5;
    }
    private WideMatchProbe(string dir, int mapWidth) { this.dir = dir; this.width = mapWidth; this.mid = mapWidth / 2; }

    private Crusader.Game.PlayerEconomy Economy()
    {
        return new Crusader.Game.PlayerEconomy
        {
            Clock = EngineInterface.Clock, Gold = EngineInterface.Gold,
            Wood = EngineInterface.Wood, Stone = EngineInterface.Stone
        };
    }

    private void TickAt(int mx, int my, int vx, int vy)
    {
        EngineInterface.Clock++;
        EngineInterface.TickCalls++;
        if (EngineInterface.ClickCalls > 0) EngineInterface.PostClickTicks++;
        if (EngineInterface.Scenario == "stock-preview-missing-on-immediate-hover-800" && EngineInterface.HoverCalls == 1 && EngineInterface.ClickCalls == 0)
            EngineInterface.PaintStockPreview(52, EngineInterface.HoverX, EngineInterface.HoverY, true);
        if (EngineInterface.Scenario == "alpha-only-immediate-hover-then-tick1-stock-800" && EngineInterface.HoverCalls == 1 && EngineInterface.ClickCalls == 0)
        {
            EngineInterface.AlphaOnlyHover = false;
            EngineInterface.PaintStockPreview(52, EngineInterface.HoverX, EngineInterface.HoverY, true);
        }
        if (EngineInterface.Scenario == "transient-funds-drop-stops-fallback" && EngineInterface.ActiveClickMapper == 54 && EngineInterface.ClickCalls == 2)
        {
            if (EngineInterface.PostClickTicks == 1) EngineInterface.Wood -= 10;
            else if (EngineInterface.PostClickTicks == 2) EngineInterface.Wood += 10;
        }
        if (EngineInterface.Scenario == "interrupt-activation-tick" && EngineInterface.StartActionCalls == 1 && EngineInterface.HoverCalls == 0)
            EngineInterface.KillAbruptly();
        if (EngineInterface.Scenario == "activation-tick-stock" && EngineInterface.StartActionCalls == 1 && EngineInterface.HoverCalls == 0)
            EngineInterface.MutateStockStructure(104, 55);
        if (EngineInterface.Scenario == "tick-after-hover-stock" && EngineInterface.HoverCalls == 1 && EngineInterface.ClickCalls == 0)
            EngineInterface.MutateStockStructure(102, 77);
        if (EngineInterface.Scenario == "interrupt-pan-tick" && EngineInterface.HoverCalls == 2)
            EngineInterface.KillAbruptly();
        if (EngineInterface.Scenario == "occupied-transient-click-stock" && EngineInterface.ClickCalls == 1 && EngineInterface.PostClickTicks == 1)
            EngineInterface.MutateStockStructure(250, 0);
        if (EngineInterface.Scenario == "interrupt-click-first-tick" && EngineInterface.ClickCalls == 1 && EngineInterface.PostClickTicks == 1)
            EngineInterface.KillAbruptly();
        if (EngineInterface.Scenario == "wide1600-interrupt-after-click-stock-construction-write" && EngineInterface.ClickCalls == 1 && EngineInterface.PostClickTicks == 1)
            EngineInterface.KillAbruptly();
        if (EngineInterface.Scenario == "seam-transient-click-taint" && EngineInterface.ClickCalls == 1 && EngineInterface.PostClickTicks == 1)
        {
            EngineInterface.MutateStockStructure(251, 0);
            EngineInterface.PlacedTiles.Remove(((long)388 << 32) | 410u);
            EngineInterface.LiveBuildings.RemoveAll(b => b.Id == 99);
        }
        if (EngineInterface.Scenario == "valid-plus-transient-stock-write" && EngineInterface.ClickCalls == 1 && EngineInterface.PostClickTicks == 1)
        {
            EngineInterface.MutateStockStructure(250, 0);
            EngineInterface.PlaceFullBuilding(52, EngineInterface.ActiveClickX, EngineInterface.ActiveClickY, true, 55);
        }
        if (EngineInterface.Scenario == "valid-plus-transient-in-footprint-relocated" && EngineInterface.ClickCalls == 1 && EngineInterface.PostClickTicks == 1)
            EngineInterface.PlacedTiles.Remove(((long)mx << 32) | (uint)my);
        if (EngineInterface.Scenario == "valid-plus-reused-building-slot" && EngineInterface.ClickCalls == 1 && EngineInterface.PostClickTicks == 1)
        {
            EngineInterface.LiveBuildings.RemoveAll(b => b.Id == 55);
            EngineInterface.PlaceFullBuilding(52, EngineInterface.ActiveClickX, EngineInterface.ActiveClickY, true, 55);
        }
        if (EngineInterface.Scenario == "interrupt-click-tick2-disappeared-buildings" && EngineInterface.ClickCalls == 1)
        {
            if (EngineInterface.PostClickTicks == 1)
            {
                EngineInterface.LiveBuildings.RemoveAll(b => b.Id == 1 || b.Id == 55);
            }
            else if (EngineInterface.PostClickTicks == 2)
            {
                EngineInterface.KillAbruptly();
            }
        }
        if (EngineInterface.Scenario == "interrupt-click-watched-write" && EngineInterface.ClickCalls == 1 && EngineInterface.PostClickTicks == 1)
            EngineInterface.KillAbruptly();
        if (EngineInterface.Scenario == "interrupt-click-settle" && EngineInterface.ClickCalls == 1 && EngineInterface.PostClickTicks == 5)
            EngineInterface.KillAbruptly();
    }

    private void CheckKeeps(string when)
    {
        if (EngineInterface.Scenario == "keep-check-fail")
            throw new InvalidDataException("Missing or misplaced keep. Live seats: 1@0,0");
    }

    private EngineInterface.LoadMapReturnData Start(bool verifyResources = false, bool verifyKeeps = true)
    {
        if (EngineInterface.Scenario == "start-fail")
            throw new IOException("Simulated early match load failure.");
        if (verifyKeeps) CheckKeeps("Skirmish");
        return new EngineInterface.LoadMapReturnData { mapSize = width, playerID = 1, errorCode = 1, multiplayerMap = 1 };
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAlloc(IntPtr addr, UIntPtr size, uint allocType, uint protect);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFree(IntPtr addr, UIntPtr size, uint freeType);

    public static int Main(string[] args)
    {
        string scenario = args[0];
        string work = args[1];
        IntPtr mem = VirtualAlloc(IntPtr.Zero, (UIntPtr)0x4c50000, 0x3000, 0x04);
        if (mem == IntPtr.Zero) return 99;
        try
        {
            EngineInterface.Reset(scenario, mem);
            var probe = new WideMatchProbe(work, EngineInterface.MapWidth);
            bool extended = scenario == "pan-imm-stock" || scenario == "stock-hover-imm" ||
                            scenario == "relocated-hover-imm" || scenario == "tick-after-hover-stock" ||
                            scenario == "interrupt-pan-tick" || scenario == "alt-activation-stock";
            if (scenario == "constructor-keeps-fail")
            {
                WritePlacementConstructorFailure(work, 800, "hovel-west-of-seam", "Expected six starting sites.");
            }
            else if (scenario == "start-fail" || scenario == "keep-check-fail" ||
                     scenario == "displaced-preview-and-placement" ||
                     scenario == "displaced-placement-only" ||
                     scenario == "alpha-only-immediate-hover-then-tick1-stock-800" ||
                     scenario == "stockpile-wrong-mapper-size-4" ||
                     scenario == "bad-hover-packed-address" ||
                     scenario == "wide1600-activation-stock-construction-write" ||
                     scenario == "wide1600-click-stock-construction-write")
            {
                try { probe.CheckStockpileControl(false); }
                catch (Exception ex) { Console.WriteLine("CAUGHT:" + ex.Message); }
            }
            else if (scenario == "occupied-transient-click-stock" || scenario == "interrupt-click-first-tick")
            {
                try { probe.CheckStockpileControl(true); }
                catch (Exception ex) { Console.WriteLine("CAUGHT:" + ex.Message); }
            }
            else if (scenario == "single-seam-clean" || scenario == "hovel-neighbor-blocker-at-plus2" ||
                     scenario == "clean-refusal-retries-fallback")
            {
                probe.CheckSingleSeamCase("hovel-west-of-seam");
            }
            else if (scenario == "missing-home-stockpile" || scenario == "seam-taint-isolation" ||
                     scenario == "timber-spend-then-activation-abort" ||
                     scenario == "remote-relocated-write-during-activation" ||
                     scenario == "failed-click-stock-corruption" ||
                     scenario == "seam-transient-click-taint" ||
                     scenario == "fallback-attempt-33-remote-write" ||
                     scenario == "valid-plus-transient-stock-write" ||
                     scenario == "valid-plus-transient-in-footprint-relocated" ||
                     scenario == "valid-plus-reused-building-slot" ||
                     scenario == "valid-stockpile-zero-stock-writes" ||
                     scenario == "valid-stockpile-partial-single-tile" ||
                     scenario == "stock-preview-displaced-800" ||
                     scenario == "stock-preview-missing-on-immediate-hover-800" ||
                     scenario == "transient-funds-drop-stops-fallback" ||
                     scenario == "interrupt-click-watched-write")
            {
                try { probe.CheckPlacementFootprints(); }
                catch (Exception ex) { Console.WriteLine("CAUGHT:" + ex.Message); }
            }
            else if (scenario == "interrupt-click-settle" ||
                     scenario == "interrupt-click-tick2-disappeared-buildings" ||
                     scenario == "wide1600-interrupt-after-click-stock-construction-write")
            {
                probe.CheckStockpileControl(false);
            }
            else
            {
                var loaded = new EngineInterface.LoadMapReturnData { mapSize = 800, playerID = 1 };
                var board = new Crusader.Game.Battlefield();
                var stockpile = Crusader.Game.BuildOption.Find("stockpile");
                var settle = new FundsSettleResult { Settled = true, Snapshot = probe.Economy(), Error = "" };
                var home = board.Buildings().Where(b => b.Owner == 1 && b.Type == 10).ToList();
                int cx = scenario == "out-of-window-bounds" ? 400 : 372;
                int cy = scenario == "out-of-window-bounds" ? 6 : 370;
                using (var report = File.CreateText(Path.Combine(work, "placement-tiles.tsv")))
                using (var summary = File.CreateText(Path.Combine(work, "placement-summary.tsv")))
                {
                    report.WriteLine(PlacementHeader); report.Flush();
                    summary.WriteLine(SummaryHeader); summary.Flush();
                    try
                    {
                        probe.SamplePlacementAttempt(
                            report, summary, loaded, board, "stockpile-near-home", stockpile,
                            cx, cy, cx, cy, 1, 1, false, extended, settle, null, home, true, false, true);
                    }
                    catch (TimeoutException ex) { Console.WriteLine("INTERRUPTED:" + ex.Message); }
                }
            }
            Console.WriteLine("COUNTS:hovers={0},clicks={1},ticks={2},tilereads={3}",
                EngineInterface.HoverCalls, EngineInterface.ClickCalls,
                EngineInterface.TickCalls, EngineInterface.TileReadCalls);
            return 0;
        }
        finally { VirtualFree(mem, UIntPtr.Zero, 0x8000); }
    }
}
"""


class PlacementPreviewTests(unittest.TestCase):
    def test_python_38_ast_compatibility(self):
        """Standards finding: modified Python files must parse under Python 3.8 grammar and avoid PEP 604 unions."""
        for rel in ("Mods/LargeMaps/check_placement_preview.py", "Tests/test_placement_preview.py"):
            path = ROOT / rel
            source = path.read_text(encoding="utf-8")
            tree = ast.parse(source, filename=str(path), feature_version=(3, 8))
            for node in ast.walk(tree):
                if isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef)):
                    annotations = [arg.annotation for arg in node.args.args + node.args.kwonlyargs]
                    if node.args.vararg:
                        annotations.append(node.args.vararg.annotation)
                    if node.args.kwarg:
                        annotations.append(node.args.kwarg.annotation)
                    annotations.append(node.returns)
                    for ann in annotations:
                        if ann is None:
                            continue
                        for sub in ast.walk(ann):
                            if isinstance(sub, ast.BinOp) and isinstance(sub.op, ast.BitOr):
                                self.fail(f"{rel}: PEP 604 union annotation '|' is incompatible with Python 3.8/3.9")

    def test_summarize_records_funds_tile_state_cursor_action_result_and_preview_on_failure(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            write_case_artifacts(
                work, "stockpile-valid", width=1600, passed=False, occupied=False,
                preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                failure_reason="Relocated preview and structure layers stayed empty.",
                stock_preview=25, stock_hover_struct=0, stock_struct=0,
            )
            cases, errors = preview.summarize_with_errors(work / "placement-tiles.tsv", work / "placement-summary.tsv")
            self.assertEqual(errors, [])
            self.assertIn("stockpile-valid", cases)
            case = cases["stockpile-valid"]

            self.assertEqual(case["cursor"], [772, 770])
            self.assertEqual(case["camera"], [772, 770])
            self.assertFalse(case["passed"])
            self.assertIn("empty", case["failure_reason"])
            self.assertEqual(case["action_results"]["hover-immediate"], -1)
            self.assertEqual(case["action_results"]["click-immediate"], -1)
            self.assertEqual(case["funds"]["before"]["gold"], 10000)
            self.assertEqual(case["funds"]["before"]["timber"], 150)
            self.assertEqual(case["funds"]["after_settle"]["gold"], 10000)
            self.assertEqual(case["tile_state"]["center_before"]["height"], 8)
            self.assertEqual(case["tile_state"]["center_before"]["logic"], 0)
            self.assertEqual(case["preview"]["immediate_count"], 0)
            self.assertEqual(case["preview"]["settled_count"], 0)
            self.assertEqual(case["placed"]["count"], 0)
            self.assertEqual(case["stock_buffer_readback"]["hover_preview_changes"], 25)
            self.assertEqual(case["stock_buffer_readback"]["hover_structure_changes"], 0)

    def test_summarize_and_comparison_report_none_for_uncollected_placed_stage(self):
        """QA Finding 3 (round 2): missing placed stage must report None, never 0."""
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            write_case_artifacts(
                work, "stockpile-valid", width=800, passed=False, occupied=False,
                include_hover=False, include_click=False, include_placed_stage=False,
                funds_settled=False, starting_state_valid=False,
                failure_reason="Startup native funds did not stabilize.",
                click_skipped_reason="Startup funds did not settle.",
            )
            cases, errors = preview.summarize_with_errors(work / "placement-tiles.tsv", work / "placement-summary.tsv")
            self.assertEqual(errors, [])
            case = cases["stockpile-valid"]
            self.assertFalse(case["passed"])
            self.assertIsNone(case["placed"])
            self.assertIsNone(case["click_immediate"])
            comparison = preview.build_width_comparison({"800": {"cases": cases}})
            self.assertIsNone(comparison["stockpile-valid"]["800"]["placed_tiles"])

    def test_stock_gate_requires_full_checkpoints_control_cursor_and_sampling_window(self):
        """QA Finding 1 (round 4): reject final-only summaries, moved/mismatched control cursors, out-of-window cursors, missing activation stages, and activation mutations."""
        scenarios = (
            "final_only_summary",
            "valid_cursor_moved_to_400_400",
            "valid_cursor_moved_to_1_1",
            "occupied_cursor_wrong_offset",
            "cursor_out_of_sampling_window",
            "missing_activation_tile_stage",
            "activation_mutated_relocated_tiles",
        )
        for scenario in scenarios:
            with self.subTest(scenario=scenario), tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                game = write_fake_game(root)
                out = root / "out"

                def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                    exe = work / f"EditorProbe-{width}.exe"
                    exe.write_bytes(b"fake-exe")
                    return exe

                def fake_run(exe, data, work, width, phase, log_file):
                    log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                    if phase == "write":
                        (work / "six-keeps.map").write_bytes(b"map")
                        return 0
                    if phase == "stockpile-valid":
                        kwargs = dict(width=800, passed=True, occupied=False)
                        if scenario == "final_only_summary":
                            kwargs["final_only"] = True
                        elif scenario == "valid_cursor_moved_to_400_400":
                            kwargs["cx_override"] = 400
                            kwargs["cy_override"] = 400
                        elif scenario == "valid_cursor_moved_to_1_1":
                            kwargs["cx_override"] = 1
                            kwargs["cy_override"] = 1
                        elif scenario == "cursor_out_of_sampling_window":
                            kwargs["cx_override"] = 400
                            kwargs["cy_override"] = 6
                            kwargs["vx_override"] = 400
                            kwargs["vy_override"] = 6
                            kwargs["initial_stockpiles"] = "6@400,9"
                        elif scenario == "missing_activation_tile_stage":
                            kwargs["include_activation_stages"] = False
                        elif scenario == "activation_mutated_relocated_tiles":
                            kwargs["activation_overrides"] = {(2, 2): {"structure": 91}}
                        write_case_artifacts(work, "stockpile-valid", **kwargs)
                        return 0
                    if phase == "stockpile-occupied":
                        occ_kwargs = dict(
                            width=800, passed=True, occupied=True,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            stock_preview=0, stock_hover_struct=0, stock_struct=0,
                        )
                        if scenario == "occupied_cursor_wrong_offset":
                            occ_kwargs["cx_override"] = 372
                            occ_kwargs["cy_override"] = 370
                        write_case_artifacts(work, "stockpile-occupied", **occ_kwargs)
                        return 0
                    raise AssertionError(f"Comparison should not run for {scenario}: {width} {phase}")

                old_sha = preview.NATIVE_SHA256
                preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
                try:
                    rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
                finally:
                    preview.NATIVE_SHA256 = old_sha

                self.assertEqual(rc, 1)
                report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
                self.assertFalse(report["controls_valid"])
                self.assertFalse(report["comparison_executed"])
                self.assertTrue(len(report["control_errors"]) >= 1)

    def test_stock_gate_rejects_contradictory_evidence_wall_adjacency_checkpoint_and_extra_building(self):
        """QA Finding 1 (round 3): reject walls inside clear footprint, empty/non-adjacent initial stockpiles, conflicting intermediate checkpoint rows, and missing matching building IDs."""
        scenarios = (
            "wall_inside_clear_footprint",
            "empty_initial_stockpiles",
            "non_adjacent_initial_stockpiles",
            "conflicting_intermediate_hover_result",
            "conflicting_intermediate_failure_state",
            "second_matching_building_absent_from_placed_grid",
        )
        for scenario in scenarios:
            with self.subTest(scenario=scenario), tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                game = write_fake_game(root)
                out = root / "out"

                def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                    exe = work / f"EditorProbe-{width}.exe"
                    exe.write_bytes(b"fake-exe")
                    return exe

                def fake_run(exe, data, work, width, phase, log_file):
                    log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                    if phase == "write":
                        (work / "six-keeps.map").write_bytes(b"map")
                        return 0
                    if phase == "stockpile-valid":
                        extra_before = {(1, 0): {"wall": 5}} if scenario == "wall_inside_clear_footprint" else None
                        sp_str = None
                        if scenario == "empty_initial_stockpiles":
                            sp_str = ""
                        elif scenario == "non_adjacent_initial_stockpiles":
                            sp_str = "6@100,100;7@105,105"
                        added_b = None
                        added_m = None
                        if scenario == "second_matching_building_absent_from_placed_grid":
                            added_b = "55:10:1@370,368;56:10:1@373,368;57:10:1@370,371;58:10:1@373,371;59:10:1@372,370"
                            added_m = 5
                        t_rows, s_rows = build_case_rows(
                            "stockpile-valid", width=800, passed=True, occupied=False,
                            initial_stockpiles=sp_str,
                            added_buildings=added_b, added_matching=added_m,
                            before_overrides=extra_before,
                        )
                        if scenario in ("conflicting_intermediate_hover_result", "conflicting_intermediate_failure_state"):
                            for idx, line in enumerate(s_rows):
                                parts = line.split("\t")
                                if parts[SUMMARY_COL_IDX["checkpoint"]] == "hover-immediate":
                                    if scenario == "conflicting_intermediate_hover_result":
                                        parts[SUMMARY_COL_IDX["hoverResult"]] = "7"
                                    else:
                                        parts[SUMMARY_COL_IDX["passed"]] = "false"
                                        parts[SUMMARY_COL_IDX["failureReason"]] = "Hover failed earlier"
                                    s_rows[idx] = "\t".join(parts)
                                    break
                        (work / "placement-tiles.tsv").write_text("\n".join([TILES_HEADER, *t_rows]) + "\n", encoding="utf-8")
                        (work / "placement-summary.tsv").write_text("\n".join([SUMMARY_HEADER, *s_rows]) + "\n", encoding="utf-8")
                        return 0
                    if phase == "stockpile-occupied":
                        write_case_artifacts(
                            work, "stockpile-occupied", width=800, passed=True, occupied=True,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            stock_preview=0, stock_hover_struct=0, stock_struct=0,
                        )
                        return 0
                    raise AssertionError(f"Comparison should not run for {scenario}: {width} {phase}")

                old_sha = preview.NATIVE_SHA256
                preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
                try:
                    rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
                finally:
                    preview.NATIVE_SHA256 = old_sha

                self.assertEqual(rc, 1)
                report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
                self.assertFalse(report["controls_valid"])
                self.assertFalse(report["comparison_executed"])
                self.assertTrue(len(report["control_errors"]) >= 1)

    def test_measure_rejects_unexpected_phase_case_and_keeps_comparison_phase_bound(self):
        """QA Finding 2 (round 3): an unexpected stockpile-valid row inside a later 1600 seam phase must fail validation and never overwrite the stockpile-valid phase record in comparison."""
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            game = write_fake_game(root)
            out = root / "out"

            def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                exe = work / f"EditorProbe-{width}.exe"
                exe.write_bytes(b"fake-exe")
                return exe

            def fake_run(exe, data, work, width, phase, log_file):
                log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                if phase == "write":
                    (work / "six-keeps.map").write_bytes(f"map-{width}".encode())
                    return 0
                if phase == "stockpile-valid":
                    write_case_artifacts(work, "stockpile-valid", width=width, passed=True, occupied=False)
                    return 0
                if phase == "stockpile-occupied":
                    write_case_artifacts(
                        work, "stockpile-occupied", width=width, passed=True, occupied=True,
                        preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                        stock_preview=0, stock_hover_struct=0, stock_struct=0,
                    )
                    return 0
                if phase in SEAM_CASE_SPECS:
                    extra = None
                    if width == 1600 and phase == "stockpile-near-home":
                        rogue_tiles, rogue_summaries = build_case_rows(
                            "stockpile-valid", width=1600, passed=False, occupied=False,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            failure_reason="Rogue seam-phase stockpile-valid overwrite",
                        )
                        extra = [(rogue_tiles, rogue_summaries)]
                    write_seam_phase_artifacts(work, phase, width=width, passed=True, extended_hover=True, extra_cases=extra)
                    return 0
                raise AssertionError(phase)

            old_sha = preview.NATIVE_SHA256
            preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
            try:
                rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
            finally:
                preview.NATIVE_SHA256 = old_sha

            self.assertEqual(rc, 1)
            report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
            self.assertTrue(report["controls_valid"])
            self.assertTrue(report["comparison_executed"])
            self.assertFalse(report["comparison_valid"])
            self.assertTrue(any("unexpected" in err.lower() for err in report["comparison_errors"]))
            self.assertEqual(report["widths"]["1600"]["phases"]["stockpile-near-home"]["unexpected_cases"], ["stockpile-valid"])
            # Comparison stays tied to the owning stockpile-valid phase record (passed=True), NOT overwritten!
            self.assertTrue(report["comparison"]["stockpile-valid"]["1600"]["passed"])

    def test_stock_gate_rejects_incomplete_grid_blank_summary_results_and_contradictory_tsvs(self):
        """QA Finding 1 (round 2): reject partial grids, blank summary action results, raw preview/mutation contradictions, and metadata drift."""
        scenarios = (
            "single_tile_grid",
            "blank_summary_action_results",
            "raw_occupied_preview_contradiction",
            "raw_hover_mutation_contradiction",
            "cursor_mismatch",
            "center_summary_mismatch",
            "duplicate_tile_coord",
        )
        for scenario in scenarios:
            with self.subTest(scenario=scenario), tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                game = write_fake_game(root)
                out = root / "out"

                def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                    exe = work / f"EditorProbe-{width}.exe"
                    exe.write_bytes(b"fake-exe")
                    return exe

                def fake_run(exe, data, work, width, phase, log_file):
                    log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                    if phase == "write":
                        (work / "six-keeps.map").write_bytes(b"map")
                        return 0
                    if phase == "stockpile-valid":
                        write_case_artifacts(work, "stockpile-valid", width=800, passed=True, occupied=False)
                        return 0
                    if phase == "stockpile-occupied":
                        if scenario == "single_tile_grid":
                            rows = [
                                tile_row("stockpile-occupied", 52, st, 365, 374, 372, 370, 0 if st in ("pre-activation", "mapper-activation", "before") else -1, 0, 0, structure=1)
                                for st in preview.REQUIRED_CONTROL_STAGES
                            ]
                            _, s_rows = build_case_rows(
                                "stockpile-occupied", width=800, passed=True, occupied=True,
                                preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                                stock_preview=0, stock_hover_struct=0, stock_struct=0,
                            )
                            (work / "placement-tiles.tsv").write_text("\n".join([TILES_HEADER, *rows]) + "\n", encoding="utf-8")
                            (work / "placement-summary.tsv").write_text("\n".join([SUMMARY_HEADER, *s_rows]) + "\n", encoding="utf-8")
                            return 0

                        t_rows, s_rows = build_case_rows(
                            "stockpile-occupied", width=800, passed=True, occupied=True,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            stock_preview=0, stock_hover_struct=0, stock_struct=0,
                        )
                        if scenario == "blank_summary_action_results":
                            parts = s_rows[-1].split("\t")
                            parts[SUMMARY_COL_IDX["hoverResult"]] = ""
                            parts[SUMMARY_COL_IDX["clickResult"]] = ""
                            s_rows[-1] = "\t".join(parts)
                        elif scenario == "raw_occupied_preview_contradiction":
                            for idx, line in enumerate(t_rows):
                                parts = line.split("\t")
                                if parts[3] == "hover-immediate" and parts[9] == "0" and parts[10] == "0":
                                    parts[13] = "99"
                                    t_rows[idx] = "\t".join(parts)
                                    break
                        elif scenario == "raw_hover_mutation_contradiction":
                            for idx, line in enumerate(t_rows):
                                parts = line.split("\t")
                                if parts[3] == "hover-immediate" and parts[9] == "1" and parts[10] == "0":
                                    parts[12] = "77"
                                    t_rows[idx] = "\t".join(parts)
                                    break
                        elif scenario == "cursor_mismatch":
                            for idx, line in enumerate(s_rows):
                                parts = line.split("\t")
                                parts[SUMMARY_COL_IDX["cursorX"]] = "366"
                                s_rows[idx] = "\t".join(parts)
                        elif scenario == "center_summary_mismatch":
                            parts = s_rows[-1].split("\t")
                            parts[SUMMARY_COL_IDX["centerStructureBefore"]] = "0"
                            s_rows[-1] = "\t".join(parts)
                        elif scenario == "duplicate_tile_coord":
                            t_rows.append(t_rows[0])

                        (work / "placement-tiles.tsv").write_text("\n".join([TILES_HEADER, *t_rows]) + "\n", encoding="utf-8")
                        (work / "placement-summary.tsv").write_text("\n".join([SUMMARY_HEADER, *s_rows]) + "\n", encoding="utf-8")
                        return 0
                    raise AssertionError(f"Comparison should not have run for {scenario}: {width} {phase}")

                old_sha = preview.NATIVE_SHA256
                preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
                try:
                    rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
                finally:
                    preview.NATIVE_SHA256 = old_sha

                self.assertEqual(rc, 1)
                report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
                self.assertFalse(report["controls_valid"])
                self.assertFalse(report["comparison_executed"])
                if scenario == "raw_occupied_preview_contradiction":
                    occ = report["stock_controls"]["phases"]["stockpile-occupied"]["case"]
                    self.assertEqual(occ["raw_preview"]["immediate_count"], 1)
                    self.assertEqual(occ["preview"]["immediate_count"], 1)

    def test_measure_rejects_seam_cases_missing_extended_hover_stages(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            game = write_fake_game(root)
            out = root / "out"

            def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                exe = work / f"EditorProbe-{width}.exe"
                exe.write_bytes(b"fake-exe")
                return exe

            def fake_run(exe, data, work, width, phase, log_file):
                log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                if phase == "write":
                    (work / "six-keeps.map").write_bytes(f"map-{width}".encode())
                    return 0
                if phase == "stockpile-valid":
                    write_case_artifacts(work, "stockpile-valid", width=width, passed=True, occupied=False)
                    return 0
                if phase == "stockpile-occupied":
                    write_case_artifacts(
                        work, "stockpile-occupied", width=width, passed=True, occupied=True,
                        preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                        stock_preview=0, stock_hover_struct=0, stock_struct=0,
                    )
                    return 0
                if phase in SEAM_CASE_SPECS:
                    write_seam_phase_artifacts(work, phase, width=width, passed=True, extended_hover=(width != 1600))
                    return 0
                raise AssertionError(phase)

            old_sha = preview.NATIVE_SHA256
            preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
            try:
                rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
            finally:
                preview.NATIVE_SHA256 = old_sha

            self.assertEqual(rc, 1)
            report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
            self.assertTrue(report["controls_valid"])
            self.assertTrue(report["comparison_executed"])
            self.assertFalse(report["comparison_valid"])
            self.assertTrue(any("hover-after-pan" in err for err in report["comparison_errors"]))

    def test_measure_exits_nonzero_when_zero_exit_comparison_is_empty_or_has_failed_case(self):
        for mode in ("empty", "failed_case"):
            with self.subTest(mode=mode), tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                game = write_fake_game(root)
                out = root / "out"

                def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                    exe = work / f"EditorProbe-{width}.exe"
                    exe.write_bytes(b"fake-exe")
                    return exe

                def fake_run(exe, data, work, width, phase, log_file):
                    log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                    if phase == "write":
                        (work / "six-keeps.map").write_bytes(f"map-{width}".encode())
                        return 0
                    if phase == "stockpile-valid":
                        if mode == "empty" and width == 1600:
                            return 0
                        ok = not (mode == "failed_case" and width == 1600)
                        write_case_artifacts(
                            work, "stockpile-valid", width=width, passed=ok, occupied=False,
                            preview_tiles=None if ok else 0, placed_tiles=None if ok else 0,
                            failure_reason="" if ok else "Simulated failure with zero exit.",
                        )
                        return 0
                    if phase == "stockpile-occupied":
                        write_case_artifacts(
                            work, "stockpile-occupied", width=width, passed=True, occupied=True,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            stock_preview=0, stock_hover_struct=0, stock_struct=0,
                        )
                        return 0
                    if phase in SEAM_CASE_SPECS:
                        if mode == "empty" and width == 1600:
                            return 0
                        write_seam_phase_artifacts(work, phase, width=width, passed=True)
                        return 0
                    raise AssertionError(phase)

                old_sha = preview.NATIVE_SHA256
                preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
                try:
                    rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
                finally:
                    preview.NATIVE_SHA256 = old_sha

                self.assertEqual(rc, 1)
                report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
                self.assertTrue(report["controls_valid"])
                self.assertTrue(report["comparison_executed"])
                self.assertFalse(report["comparison_valid"])
                self.assertIsNotNone(report["comparison"]["stockpile-valid"]["800"])
                self.assertIsNotNone(report["comparison"]["stockpile-valid"]["3200"])

    def test_measure_returns_zero_when_all_controls_and_all_widths_pass_with_full_grids_and_checkpoints(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            game = write_fake_game(root)
            out = root / "out"
            seen_phases = []

            def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                exe = work / f"EditorProbe-{width}.exe"
                exe.write_bytes(b"fake-exe")
                return exe

            def fake_run(exe, data, work, width, phase, log_file):
                seen_phases.append((width, phase))
                log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                if phase == "write":
                    (work / "six-keeps.map").write_bytes(f"map-{width}".encode())
                    return 0
                if phase == "stockpile-valid":
                    write_case_artifacts(work, "stockpile-valid", width=width, passed=True, occupied=False)
                    return 0
                if phase == "stockpile-occupied":
                    write_case_artifacts(
                        work, "stockpile-occupied", width=width, passed=True, occupied=True,
                        preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                        stock_preview=0, stock_hover_struct=0, stock_struct=0,
                    )
                    return 0
                if phase in SEAM_CASE_SPECS:
                    write_seam_phase_artifacts(work, phase, width=width, passed=True, extended_hover=True)
                    return 0
                raise AssertionError(phase)

            old_sha = preview.NATIVE_SHA256
            preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
            try:
                rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
            finally:
                preview.NATIVE_SHA256 = old_sha

            self.assertEqual(rc, 0)
            report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
            self.assertTrue(report["controls_valid"])
            self.assertTrue(report["comparison_executed"])
            self.assertTrue(report["comparison_valid"])
            self.assertEqual(report["comparison_errors"], [])
            # Verify each seam case ran in its own fresh simulation phase per width.
            for w in preview.COMPARISON_WIDTHS:
                for seam_phase in SEAM_CASE_SPECS:
                    self.assertIn((w, seam_phase), seen_phases)
            seam_case = report["widths"]["800"]["cases"]["hovel-west-of-seam"]
            self.assertEqual(seam_case["checkpoints"], list(preview.REQUIRED_SEAM_CHECKPOINTS))
            for stage in preview.REQUIRED_SEAM_STAGES:
                self.assertTrue(seam_case["stage_completeness"][stage]["complete_grid"])
                self.assertEqual(seam_case["stage_completeness"][stage]["tile_count"], 625)

    def test_interrupted_helper_preserves_raw_files_complete_rows_and_runs_next_width(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            game = write_fake_game(root)
            out = root / "out"
            seen_widths = set()

            def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                exe = work / f"EditorProbe-{width}.exe"
                exe.write_bytes(b"fake-exe")
                return exe

            def fake_run(exe, data, work, width, phase, log_file):
                seen_widths.add(width)
                log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                if phase == "write":
                    (work / "six-keeps.map").write_bytes(f"map-{width}".encode())
                    return 0
                if phase == "stockpile-valid":
                    write_case_artifacts(
                        work, "stockpile-valid", width=width, passed=(width == 800), occupied=False,
                        preview_tiles=None if width == 800 else 0, placed_tiles=None if width == 800 else 0,
                        failure_reason="" if width == 800 else "Relocated failure",
                    )
                    return 0 if width == 800 else 1
                if phase == "stockpile-occupied":
                    write_case_artifacts(
                        work, "stockpile-occupied", width=width, passed=True, occupied=True,
                        preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                        stock_preview=0, stock_hover_struct=0, stock_struct=0,
                    )
                    return 0
                if phase in SEAM_CASE_SPECS:
                    if width == 1600 and phase == "hovel-west-of-seam":
                        mid_tiles, mid_summaries = build_case_rows(
                            "hovel-west-of-seam", width=1600, mapper=54, mapper_size=4,
                            passed=None, extended_hover=True, checkpoint="click-immediate",
                            include_hover=True, include_click=True, include_placed_stage=False,
                            preview_tiles=0, placed_tiles=0, stock_preview=4, stock_hover_struct=0,
                        )
                        truncated_tile = "hovel-west-of-seam\t1\t54\tplaced\t788\t810"
                        truncated_summary = "hovel-west-of-seam\t1\tfinal\t1600\t1\t54"
                        (work / "placement-tiles.tsv").write_text(
                            "\n".join([TILES_HEADER, *mid_tiles, truncated_tile]) + "\n", encoding="utf-8"
                        )
                        (work / "placement-summary.tsv").write_text(
                            "\n".join([SUMMARY_HEADER, *mid_summaries, truncated_summary]) + "\n", encoding="utf-8"
                        )
                        return 124
                    write_seam_phase_artifacts(work, phase, width=width, passed=(width == 800))
                    return 0 if width == 800 else 1
                raise AssertionError(phase)

            old_sha = preview.NATIVE_SHA256
            preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
            try:
                rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
            finally:
                preview.NATIVE_SHA256 = old_sha

            self.assertEqual(rc, 1)
            self.assertEqual(seen_widths, {800, 1600, 3200})
            self.assertTrue((out / "1600/hovel-west-of-seam-tiles.tsv").is_file())
            self.assertTrue((out / "1600/hovel-west-of-seam-summary.tsv").is_file())
            report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
            phase_1600 = report["widths"]["1600"]["phases"]["hovel-west-of-seam"]
            self.assertEqual(phase_1600["exit_code"], 124)
            self.assertTrue(len(phase_1600["parse_errors"]) >= 2)
            self.assertIn("stockpile-near-home", report["widths"]["1600"]["cases"])
            mid_case = report["widths"]["1600"]["cases"]["hovel-west-of-seam"]
            self.assertEqual(mid_case["checkpoint"], "click-immediate")
            self.assertIsNone(mid_case["placed"])
            self.assertIsNone(report["comparison"]["hovel-west-of-seam"]["1600"]["placed_tiles"])
            self.assertIn("granary-east-of-seam", report["widths"]["3200"]["cases"])

    def test_measure_skips_width_comparison_when_stock_control_fails(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            game = write_fake_game(root)
            out = root / "out"
            calls = []

            def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                exe = work / f"EditorProbe-{width}-{int(expanded)}.exe"
                exe.write_bytes(b"fake-exe")
                return exe

            def fake_run(exe, data, work, width, phase, log_file):
                calls.append((width, phase))
                log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                if phase == "write":
                    (work / "six-keeps.map").write_bytes(b"map")
                    return 0
                if phase == "stockpile-valid":
                    write_case_artifacts(work, "stockpile-valid", width=800, passed=True, occupied=False)
                    return 0
                if phase == "stockpile-occupied":
                    write_case_artifacts(
                        work, "stockpile-occupied", width=800, passed=False, occupied=True,
                        preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                        funds_after=(1185, 10800, 158, 0),
                        failure_reason="Funds drifted during occupied control.",
                        stock_preview=0, stock_hover_struct=0, stock_struct=0,
                    )
                    return 1
                raise AssertionError(f"Unexpected call after failed control: {width} {phase}")

            old_sha = preview.NATIVE_SHA256
            preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
            try:
                rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
            finally:
                preview.NATIVE_SHA256 = old_sha

            self.assertEqual(rc, 1)
            self.assertEqual(calls, [(800, "write"), (800, "stockpile-valid"), (800, "stockpile-occupied")])
            report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
            self.assertFalse(report["controls_valid"])
            self.assertFalse(report["comparison_executed"])
            self.assertEqual(report["widths"], {})

    def test_validate_native_dll_rejects_mismatched_hash(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            game = write_fake_game(root, b"wrong-dll")
            out1 = root / "out"
            out2 = root / "out2"
            with self.assertRaises(ValueError):
                preview.measure(out1, game)
            with self.assertRaises(ValueError):
                preview.measure_stock(out2, game, None)
            self.assertFalse(out1.exists())
            self.assertFalse(out2.exists())

    def test_validate_stock_controls_rejects_drifted_funds_and_stock_buffer_leak(self):
        for scenario in ("drifted_funds", "stock_preview_leak", "stock_hover_structure_leak"):
            with self.subTest(scenario=scenario), tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                game = write_fake_game(root)
                out = root / "out"

                def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                    exe = work / "EditorProbe.exe"
                    exe.write_bytes(b"fake-exe")
                    return exe

                def fake_run(exe, data, work, width, phase, log_file):
                    log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                    if phase == "write":
                        (work / "six-keeps.map").write_bytes(b"map")
                        return 0
                    if phase == "stockpile-valid":
                        write_case_artifacts(work, "stockpile-valid", width=800, passed=True, occupied=False)
                        return 0
                    if phase == "stockpile-occupied":
                        write_case_artifacts(
                            work, "stockpile-occupied", width=800, passed=True, occupied=True,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            funds_after=(1185, 10800, 158, 0) if scenario == "drifted_funds" else (1185, 10000, 150, 0),
                            stock_preview=25 if scenario == "stock_preview_leak" else 0,
                            stock_hover_struct=1 if scenario == "stock_hover_structure_leak" else 0,
                            stock_struct=0,
                        )
                        return 0
                    raise AssertionError(f"Should not run {width} {phase}")

                old_sha = preview.NATIVE_SHA256
                preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
                try:
                    rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
                finally:
                    preview.NATIVE_SHA256 = old_sha

                self.assertEqual(rc, 1)
                report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
                self.assertFalse(report["controls_valid"])
                self.assertFalse(report["comparison_executed"])

    def test_measure_stock_returns_zero_when_controls_valid_and_rejects_missing_helper(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            game = write_fake_game(root)
            old_sha = preview.NATIVE_SHA256
            preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
            try:
                with self.assertRaises(FileNotFoundError):
                    preview.measure_stock(root / "missing-helper-out", game, root / "no-such-helper.exe")
                self.assertFalse((root / "missing-helper-out").exists())

                def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                    exe = work / "EditorProbe.exe"
                    exe.write_bytes(b"fake-exe")
                    return exe

                def fake_run(exe, data, work, width, phase, log_file):
                    log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                    if phase == "write":
                        (work / "six-keeps.map").write_bytes(b"map")
                        return 0
                    if phase == "stockpile-valid":
                        write_case_artifacts(work, "stockpile-valid", width=800, passed=True, occupied=False)
                        return 0
                    if phase == "stockpile-occupied":
                        write_case_artifacts(
                            work, "stockpile-occupied", width=800, passed=True, occupied=True,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            stock_preview=0, stock_hover_struct=0, stock_struct=0,
                        )
                        return 0
                    raise AssertionError(phase)

                out = root / "stock-ok"
                rc = preview.measure_stock(out, game, runner=fake_run, compiler=fake_compile)
            finally:
                preview.NATIVE_SHA256 = old_sha

            self.assertEqual(rc, 0)
            report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
            self.assertTrue(report["controls_valid"])
            self.assertEqual(report["control_errors"], [])

    def test_stock_gate_rejects_wrong_width_invalid_start_or_uncollected_click(self):
        for bad_kind in ("wrong_width", "invalid_start", "uncollected_click", "unsettled_funds"):
            with self.subTest(bad_kind=bad_kind), tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                game = write_fake_game(root)
                out = root / "out"

                def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                    exe = work / "EditorProbe.exe"
                    exe.write_bytes(b"fake-exe")
                    return exe

                def fake_run(exe, data, work, width, phase, log_file):
                    log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                    if phase == "write":
                        (work / "six-keeps.map").write_bytes(b"map")
                        return 0
                    if phase == "stockpile-valid":
                        write_case_artifacts(
                            work, "stockpile-valid",
                            width=1600 if bad_kind == "wrong_width" else 800,
                            passed=True, occupied=False,
                            starting_state_valid=bad_kind != "invalid_start",
                            include_click=bad_kind != "uncollected_click",
                            funds_settled=bad_kind != "unsettled_funds",
                        )
                        return 0
                    if phase == "stockpile-occupied":
                        write_case_artifacts(
                            work, "stockpile-occupied", width=800, passed=True, occupied=True,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            stock_preview=0, stock_hover_struct=0, stock_struct=0,
                        )
                        return 0
                    raise AssertionError(f"Comparison should not run for {bad_kind}: {width} {phase}")

                old_sha = preview.NATIVE_SHA256
                preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
                try:
                    rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
                finally:
                    preview.NATIVE_SHA256 = old_sha

                self.assertEqual(rc, 1)
                report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
                self.assertFalse(report["controls_valid"])
                self.assertFalse(report["comparison_executed"])

    def test_summarize_without_before_stage_or_summary_does_not_crash(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            tiles = work / "placement-tiles.tsv"
            tiles.write_text(
                TILES_HEADER + "\n" + tile_row("stockpile-valid", 52, "hover-immediate", 372, 370, 372, 370, -1, 0, 0) + "\n",
                encoding="utf-8",
            )
            cases, errors = preview.summarize_with_errors(tiles, None)
            self.assertEqual(errors, [])
            self.assertEqual(cases["stockpile-valid"]["cursor"], [372, 370])
            self.assertIsNone(cases["stockpile-valid"]["tile_state"]["center_before"])
            self.assertIsNone(cases["stockpile-valid"]["preview"]["immediate_count"])
            self.assertIsNone(cases["stockpile-valid"]["placed"])

    def test_stock_gate_validates_footprint_anchors_control_pair_and_click_monotonicity(self):
        """QA Round 5 Findings 1 & 2: reject displaced preview/placement, anchor mismatch, mismatched control pair, missing before-grid stockpiles, missing click-after-tick stage, and shrinking transient click readbacks."""
        scenarios = (
            "displaced_preview_and_placement",
            "displaced_preview_only",
            "anchor_disagrees_with_placed_tiles",
            "mismatched_control_cameras",
            "mismatched_control_initial_stockpiles",
            "initial_stockpile_missing_from_before_grid",
            "missing_click_after_tick_stage",
            "shrinking_click_stock_count",
            "disappearing_click_added_building",
            "occupied_transient_click_after_tick_local_tile",
        )
        for scenario in scenarios:
            with self.subTest(scenario=scenario), tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                game = write_fake_game(root)
                out = root / "out"

                def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                    exe = work / f"EditorProbe-{width}.exe"
                    exe.write_bytes(b"fake-exe")
                    return exe

                def fake_run(exe, data, work, width, phase, log_file):
                    log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                    if phase == "write":
                        (work / "six-keeps.map").write_bytes(b"map")
                        return 0
                    if phase == "stockpile-valid":
                        kwargs = dict(width=800, passed=True, occupied=False)
                        if scenario == "displaced_preview_and_placement":
                            kwargs["preview_offsets_override"] = [(10, 10), (11, 10)]
                            kwargs["placed_offsets_override"] = [(10, 10)]
                            kwargs["added_buildings"] = "55:10:1@382,380"
                        elif scenario == "displaced_preview_only":
                            kwargs["preview_offsets_override"] = [(8, 8), (9, 8)]
                        elif scenario == "anchor_disagrees_with_placed_tiles":
                            kwargs["placed_offsets_override"] = [(-2, -2), (-1, -2)]
                            kwargs["added_buildings"] = "55:10:1@372,370"
                        elif scenario == "mismatched_control_cameras":
                            kwargs["cx_override"] = 400
                            kwargs["cy_override"] = 400
                            kwargs["vx_override"] = 400
                            kwargs["vy_override"] = 400
                            kwargs["initial_stockpiles"] = "6@397,403;7@400,403"
                        elif scenario == "mismatched_control_initial_stockpiles":
                            kwargs["initial_stockpiles"] = "6@369,373;7@372,373;8@369,376"
                        elif scenario == "initial_stockpile_missing_from_before_grid":
                            kwargs["paint_stockpiles_in_before"] = False
                        elif scenario == "missing_click_after_tick_stage":
                            kwargs["include_click_after_tick_stage"] = False
                        t_rows, s_rows = build_case_rows("stockpile-valid", **kwargs)
                        if scenario == "shrinking_click_stock_count":
                            for idx, line in enumerate(s_rows):
                                parts = line.split("\t")
                                if parts[SUMMARY_COL_IDX["checkpoint"]] == "click-immediate":
                                    parts[SUMMARY_COL_IDX["stockStructureChanges"]] = "5"
                                    s_rows[idx] = "\t".join(parts)
                                    break
                        elif scenario == "disappearing_click_added_building":
                            for idx, line in enumerate(s_rows):
                                parts = line.split("\t")
                                if parts[SUMMARY_COL_IDX["checkpoint"]] == "click-immediate":
                                    parts[SUMMARY_COL_IDX["addedBuildings"]] = "99:10:1@370,368"
                                    parts[SUMMARY_COL_IDX["addedMatchingCount"]] = "1"
                                    s_rows[idx] = "\t".join(parts)
                                    break
                        (work / "placement-tiles.tsv").write_text("\n".join([TILES_HEADER, *t_rows]) + "\n", encoding="utf-8")
                        (work / "placement-summary.tsv").write_text("\n".join([SUMMARY_HEADER, *s_rows]) + "\n", encoding="utf-8")
                        return 0
                    if phase == "stockpile-occupied":
                        occ_kwargs = dict(
                            width=800, passed=True, occupied=True,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            stock_preview=0, stock_hover_struct=0, stock_struct=0,
                        )
                        if scenario == "occupied_transient_click_after_tick_local_tile":
                            occ_kwargs["click_after_tick_overrides"] = {(1, 0): {"structure": 77}}
                        write_case_artifacts(work, "stockpile-occupied", **occ_kwargs)
                        return 0
                    raise AssertionError(f"Comparison should not run for {scenario}: {width} {phase}")

                old_sha = preview.NATIVE_SHA256
                preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
                try:
                    rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
                finally:
                    preview.NATIVE_SHA256 = old_sha

                self.assertEqual(rc, 1)
                report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
                self.assertFalse(report["controls_valid"])
                self.assertFalse(report["comparison_executed"])
                self.assertTrue(len(report["control_errors"]) >= 1)

    def test_round6_positive_transient_writes_observed_diffs_and_size4_clearance(self):
        """QA Round 6 Findings 1-3: reject transient in-footprint tick-1 tiles, dropped/excess observed stock diffs, watched click diffs, duplicate building IDs, and unify size-4 [-2..+1] clearance bounds."""
        negative_scenarios = (
            "positive_tick1_extra_in_footprint_foreign_id",
            "positive_tick1_extra_in_footprint_same_id_cleared",
            "positive_click_immediate_transient_tile_reverted",
            "positive_observed_stock_drop_with_peak_retained",
            "positive_observed_stock_exceeds_local_count",
            "positive_watched_click_nonzero",
            "positive_duplicate_building_id_slot_reuse",
        )
        for scenario in negative_scenarios:
            with self.subTest(scenario=scenario), tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                game = write_fake_game(root)
                out = root / "out"

                def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                    exe = work / f"EditorProbe-{width}.exe"
                    exe.write_bytes(b"fake-exe")
                    return exe

                def fake_run(exe, data, work, width, phase, log_file):
                    log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                    if phase == "write":
                        (work / "six-keeps.map").write_bytes(b"map")
                        return 0
                    if phase == "stockpile-valid":
                        kwargs = dict(width=800, passed=True, occupied=False)
                        full_sp_ov, _, _ = _full_placement_spec(372, 370, 5, 10)
                        full_sp_cells = {pos: {"structure": sid} for pos, sid in full_sp_ov.items()}
                        if scenario == "positive_tick1_extra_in_footprint_foreign_id":
                            extra = dict(full_sp_cells)
                            extra[(0, 0)] = {"structure": 77}
                            kwargs["click_after_tick_overrides"] = extra
                        elif scenario == "positive_tick1_extra_in_footprint_same_id_cleared":
                            extra = dict(full_sp_cells)
                            extra[(0, 0)] = {"structure": 55}
                            kwargs["click_after_tick_overrides"] = extra
                        elif scenario == "positive_click_immediate_transient_tile_reverted":
                            kwargs["click_immediate_overrides"] = {(0, 0): {"structure": 55}}
                        elif scenario == "positive_duplicate_building_id_slot_reuse":
                            kwargs["added_buildings"] = "55:1:1@371,368;55:10:1@370,368;56:10:1@373,368;57:10:1@370,371;58:10:1@373,371"
                            kwargs["added_matching"] = 4
                        t_rows, s_rows = build_case_rows("stockpile-valid", **kwargs)
                        if scenario == "positive_observed_stock_drop_with_peak_retained":
                            for idx, line in enumerate(s_rows):
                                parts = line.split("\t")
                                cp = parts[SUMMARY_COL_IDX["checkpoint"]]
                                if cp == "click-immediate":
                                    parts[SUMMARY_COL_IDX["observedStockStructureChanges"]] = "16"
                                    parts[SUMMARY_COL_IDX["stockStructureChanges"]] = "16"
                                    s_rows[idx] = "\t".join(parts)
                                elif cp in ("click-after-tick", "final"):
                                    parts[SUMMARY_COL_IDX["observedStockStructureChanges"]] = "0"
                                    parts[SUMMARY_COL_IDX["stockStructureChanges"]] = "16"
                                    s_rows[idx] = "\t".join(parts)
                        elif scenario == "positive_observed_stock_exceeds_local_count":
                            for idx, line in enumerate(s_rows):
                                parts = line.split("\t")
                                cp = parts[SUMMARY_COL_IDX["checkpoint"]]
                                if cp in ("click-after-tick", "final"):
                                    parts[SUMMARY_COL_IDX["observedStockStructureChanges"]] = "17"
                                    parts[SUMMARY_COL_IDX["stockStructureChanges"]] = "17"
                                    s_rows[idx] = "\t".join(parts)
                        elif scenario == "positive_watched_click_nonzero":
                            for idx, line in enumerate(s_rows):
                                parts = line.split("\t")
                                cp = parts[SUMMARY_COL_IDX["checkpoint"]]
                                if cp in ("click-immediate", "click-after-tick", "final"):
                                    parts[SUMMARY_COL_IDX["observedWatchedStructureChanges"]] = "1"
                                    parts[SUMMARY_COL_IDX["watchedClickStructureChanges"]] = "1"
                                    s_rows[idx] = "\t".join(parts)
                        (work / "placement-tiles.tsv").write_text("\n".join([TILES_HEADER, *t_rows]) + "\n", encoding="utf-8")
                        (work / "placement-summary.tsv").write_text("\n".join([SUMMARY_HEADER, *s_rows]) + "\n", encoding="utf-8")
                        return 0
                    if phase == "stockpile-occupied":
                        write_case_artifacts(
                            work, "stockpile-occupied", width=800, passed=True, occupied=True,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            stock_preview=0, stock_hover_struct=0, stock_struct=0,
                        )
                        return 0
                    raise AssertionError(f"Comparison should not run for {scenario}: {width} {phase}")

                old_sha = preview.NATIVE_SHA256
                preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
                try:
                    rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
                finally:
                    preview.NATIVE_SHA256 = old_sha

                self.assertEqual(rc, 1)
                report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
                self.assertFalse(report["controls_valid"])
                self.assertFalse(report["comparison_executed"])
                self.assertTrue(len(report["control_errors"]) >= 1)

        # Finding 3: size-4 hovel and granary sites allow [-2..+1]; blockers at (+2,0), (0,+2), (+2,+2) MUST NOT mark footprint blocked.
        for case_name, (mapper, mapper_size, struct_type) in (
            ("hovel-west-of-seam", (54, 4, 1)),
            ("granary-east-of-seam", (80, 4, 19)),
        ):
            with self.subTest(size4_clear_case=case_name), tempfile.TemporaryDirectory() as tmp:
                work = Path(tmp)
                write_case_artifacts(
                    work, case_name, width=800, passed=True, occupied=False, extended_hover=True,
                    mapper=mapper, mapper_size=mapper_size, struct_type=struct_type,
                    before_overrides={(2, 0): {"wall": 5}, (0, 2): {"structure": 88}, (2, 2): {"organism": 3}},
                )
                cases, errs = preview.summarize_with_errors(work / "placement-tiles.tsv", work / "placement-summary.tsv")
                self.assertEqual(errs, [])
                case = cases[case_name]
                self.assertTrue(case["tile_state"]["raw_clear_footprint"])
                self.assertEqual(case["tile_state"]["footprint_blocked_tiles"], [])
                ev_errs = preview._validate_case_evidence(
                    case, 800, case_name,
                    require_pass=True, expected_occupied=False, require_adjacent=False,
                    extended_hover=True, expected_mapper=mapper,
                )
                self.assertEqual(ev_errs, [])
                out_errs = preview._validate_case_outcome(
                    case, case_name, occupied=False, extended_hover=True,
                    expected_structure_type=struct_type, require_adjacent=False,
                )
                self.assertEqual(out_errs, [])

            with self.subTest(size4_blocked_case=case_name), tempfile.TemporaryDirectory() as tmp:
                work = Path(tmp)
                write_case_artifacts(
                    work, case_name, width=800, passed=True, occupied=False, extended_hover=True,
                    mapper=mapper, mapper_size=mapper_size, struct_type=struct_type,
                    before_overrides={(1, 0): {"wall": 5}},
                )
                cases, errs = preview.summarize_with_errors(work / "placement-tiles.tsv", work / "placement-summary.tsv")
                self.assertEqual(errs, [])
                case = cases[case_name]
                self.assertFalse(case["tile_state"]["raw_clear_footprint"])
                self.assertEqual(case["tile_state"]["footprint_blocked_tiles"], [[1, 0]])
                ev_errs = preview._validate_case_evidence(
                    case, 800, case_name,
                    require_pass=True, expected_occupied=False, require_adjacent=False,
                    extended_hover=True, expected_mapper=mapper,
                )
                self.assertTrue(any("blocked tiles" in e or "clear_footprint" in e for e in ev_errs))

    def test_round7_layer_agreement_packed_sites_retry_taint_and_overlong_tsv(self):
        """QA Round 7 Findings 1-5: enforce width-800 stock agreement, full stockpile geometry, zero wide stock preview, packed diamond addresses, configured seam sites, retry taint detection, and CSV-free overlong TSV resilience."""
        # 1. Stock-control rejections (Findings 1 & 2): zero stock writes at 800, partial 1-tile stockpile, wrong non-center packed addresses, live observed_added disappearance, initial building mutation.
        control_rejects = (
            "zero_stock_writes_at_800",
            "partial_single_tile_stockpile",
            "wrong_non_center_packed_addresses",
            "live_observed_added_disappeared",
            "initial_building_disappeared",
        )
        for scenario in control_rejects:
            with self.subTest(control_reject=scenario), tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                game = write_fake_game(root)
                out = root / "out"

                def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                    exe = work / f"EditorProbe-{width}.exe"
                    exe.write_bytes(b"fake-exe")
                    return exe

                def fake_run(exe, data, work, width, phase, log_file):
                    log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                    if phase == "write":
                        (work / "six-keeps.map").write_bytes(b"map")
                        return 0
                    if phase == "stockpile-valid":
                        kw = dict(width=800, passed=True, occupied=False)
                        if scenario == "zero_stock_writes_at_800":
                            kw["stock_struct"] = 0
                        elif scenario == "partial_single_tile_stockpile":
                            kw["placed_tiles"] = 1
                            kw["stock_struct"] = 1
                        elif scenario == "wrong_non_center_packed_addresses":
                            kw["packed_override_all"] = 100
                        elif scenario == "initial_building_disappeared":
                            kw["observed_initial_changes"] = "missing:1:40:1@365,374"
                            kw["initial_changes"] = "missing:1:40:1@365,374"
                        t_rows, s_rows = build_case_rows("stockpile-valid", **kw)
                        if scenario == "live_observed_added_disappeared":
                            for idx, line in enumerate(s_rows):
                                parts = line.split("\t")
                                if parts[SUMMARY_COL_IDX["checkpoint"]] == "click-after-tick":
                                    parts[SUMMARY_COL_IDX["observedAddedBuildings"]] = ""
                                    s_rows[idx] = "\t".join(parts)
                        (work / "placement-tiles.tsv").write_text("\n".join([TILES_HEADER, *t_rows]) + "\n", encoding="utf-8")
                        (work / "placement-summary.tsv").write_text("\n".join([SUMMARY_HEADER, *s_rows]) + "\n", encoding="utf-8")
                        return 0
                    if phase == "stockpile-occupied":
                        write_case_artifacts(
                            work, "stockpile-occupied", width=800, passed=True, occupied=True,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            stock_preview=0, stock_hover_struct=0, stock_struct=0,
                        )
                        return 0
                    raise AssertionError(f"Comparison should not run for {scenario}: {width} {phase}")

                old_sha = preview.NATIVE_SHA256
                preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
                try:
                    rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
                finally:
                    preview.NATIVE_SHA256 = old_sha

                self.assertEqual(rc, 1)
                report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
                self.assertFalse(report["controls_valid"])
                self.assertFalse(report["comparison_executed"])
                self.assertTrue(len(report["control_errors"]) >= 1)

        # 2. Comparison rejections (Findings 1, 2, 3): wide stock preview leak (2 or 5), east seam site placed west of seam, and retry after watched occupancy write on attempt 1.
        comp_scenarios = (
            "wide_stock_preview_leak_1600",
            "wide_stock_preview_leak_3200",
            "east_seam_case_placed_west_of_seam",
            "retry_after_watched_occupancy_write",
            "clean_retry_after_blocked_start_passes",
        )
        for scenario in comp_scenarios:
            with self.subTest(comp_scenario=scenario), tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                game = write_fake_game(root)
                out = root / "out"

                def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                    exe = work / f"EditorProbe-{width}.exe"
                    exe.write_bytes(b"fake-exe")
                    return exe

                def fake_run(exe, data, work, width, phase, log_file):
                    log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                    if phase == "write":
                        (work / "six-keeps.map").write_bytes(f"map-{width}".encode())
                        return 0
                    if phase == "stockpile-valid":
                        write_case_artifacts(work, "stockpile-valid", width=width, passed=True, occupied=False)
                        return 0
                    if phase == "stockpile-occupied":
                        write_case_artifacts(
                            work, "stockpile-occupied", width=width, passed=True, occupied=True,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            stock_preview=0, stock_hover_struct=0, stock_struct=0,
                        )
                        return 0
                    if phase in SEAM_CASE_SPECS:
                        if scenario == "wide_stock_preview_leak_1600" and width == 1600 and phase == "hovel-west-of-seam":
                            write_seam_phase_artifacts(work, phase, width=width, passed=True, stock_preview_override=2)
                            return 0
                        if scenario == "wide_stock_preview_leak_3200" and width == 3200 and phase == "hovel-west-of-seam":
                            write_seam_phase_artifacts(work, phase, width=width, passed=True, stock_preview_override=5)
                            return 0
                        if scenario == "east_seam_case_placed_west_of_seam" and width == 1600 and phase == "hovel-east-of-seam":
                            # Run hovel-east-of-seam at (772, 770) west of seam instead of configured (812, 810)!
                            write_seam_phase_artifacts(
                                work, phase, width=width, passed=True,
                                cx_override=772, cy_override=770, vx_override=772, vy_override=770,
                            )
                            return 0
                        if scenario == "retry_after_watched_occupancy_write" and width == 800 and phase == "hovel-west-of-seam":
                            # Attempt 1 suffers a watched occupancy write on hover-immediate and fails; attempt 2 retries cleanly at candidate 2 (388, 415) and passes.
                            a1_tiles, a1_sum = build_case_rows(
                                "hovel-west-of-seam", width=800, mapper=54, mapper_size=4, struct_type=1,
                                passed=False, extended_hover=True, attempt=1, attempts=1,
                                checkpoint="hover-immediate", include_hover=True, include_click=False,
                                include_placed_stage=False, failure_reason="Watched occupancy mutated on attempt 1",
                            )
                            parts = a1_sum[-1].split("\t")
                            parts[SUMMARY_COL_IDX["hoverMutatedStructure"]] = "true"
                            parts[SUMMARY_COL_IDX["observedWatchedStructureChanges"]] = "1"
                            parts[SUMMARY_COL_IDX["watchedHoverStructureChanges"]] = "1"
                            a1_sum[-1] = "\t".join(parts)
                            a2_tiles, a2_sum = build_case_rows(
                                "hovel-west-of-seam", width=800, mapper=54, mapper_size=4, struct_type=1,
                                passed=True, extended_hover=True, attempt=2, attempts=2,
                                cx_override=388, cy_override=415, vx_override=388, vy_override=415,
                            )
                            (work / "placement-tiles.tsv").write_text("\n".join([TILES_HEADER, *a1_tiles, *a2_tiles]) + "\n", encoding="utf-8")
                            (work / "placement-summary.tsv").write_text("\n".join([SUMMARY_HEADER, *a1_sum, *a2_sum]) + "\n", encoding="utf-8")
                            return 0
                        if scenario == "clean_retry_after_blocked_start_passes" and width == 800 and phase == "hovel-west-of-seam":
                            # Attempt 1 finds blocked starting state at (388,410) with ZERO occupancy writes and complete 3-stage grids; attempt 2 cleanly passes at candidate 2 (388,415).
                            a1_tiles, a1_sum = build_case_rows(
                                "hovel-west-of-seam", width=800, mapper=54, mapper_size=4, struct_type=1,
                                passed=None, extended_hover=True, attempt=1, attempts=1,
                                checkpoint="before", checkpoint_seq=["pre-activation", "mapper-activation", "before"],
                                include_hover=False, include_click=False,
                                include_placed_stage=False, starting_state_valid=False,
                                clear_footprint_override=False,
                                before_overrides={(0, 0): {"wall": 5}},
                                failure_reason="Starting tile state invalid.",
                                click_skipped_reason="Skipped hover and click because starting tile state was invalid.",
                            )
                            a2_tiles, a2_sum = build_case_rows(
                                "hovel-west-of-seam", width=800, mapper=54, mapper_size=4, struct_type=1,
                                passed=True, extended_hover=True, attempt=2, attempts=2,
                                cx_override=388, cy_override=415, vx_override=388, vy_override=415,
                            )
                            (work / "placement-tiles.tsv").write_text("\n".join([TILES_HEADER, *a1_tiles, *a2_tiles]) + "\n", encoding="utf-8")
                            (work / "placement-summary.tsv").write_text("\n".join([SUMMARY_HEADER, *a1_sum, *a2_sum]) + "\n", encoding="utf-8")
                            return 0
                        write_seam_phase_artifacts(work, phase, width=width, passed=True, extended_hover=True)
                        return 0
                    raise AssertionError(phase)

                old_sha = preview.NATIVE_SHA256
                preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
                try:
                    rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
                finally:
                    preview.NATIVE_SHA256 = old_sha

                report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
                self.assertTrue(report["controls_valid"])
                self.assertTrue(report["comparison_executed"])
                if scenario == "clean_retry_after_blocked_start_passes":
                    self.assertEqual(rc, 0)
                    self.assertTrue(report["comparison_valid"])
                    hw = report["widths"]["800"]["cases"]["hovel-west-of-seam"]
                    self.assertEqual(hw["attempt"], 2)
                    self.assertEqual(len(hw["prior_attempts"]), 1)
                else:
                    self.assertEqual(rc, 1)
                    self.assertFalse(report["comparison_valid"])
                    if scenario == "retry_after_watched_occupancy_write":
                        hw = report["widths"]["800"]["cases"]["hovel-west-of-seam"]
                        self.assertEqual(len(hw["prior_attempts"]), 1)
                        self.assertTrue(any("prior attempt 1" in e for e in report["comparison_errors"]))
                    elif scenario == "east_seam_case_placed_west_of_seam":
                        self.assertTrue(any("not an allowed configured site" in e for e in report["comparison_errors"]))
                    else:
                        self.assertTrue(any("stock construction layer" in e for e in report["comparison_errors"]))

        # 3. Finding 5: overlong (>200 KiB) partial TSV field AND >150 KiB legitimate building metadata must NOT crash with csv.Error; raw files copied, complete rows preserved, width 3200 still runs, placement-result.json written.
        with self.subTest(finding="overlong_tsv_fields"), tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            game = write_fake_game(root)
            out = root / "out"
            seen_widths = set()

            def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                exe = work / f"EditorProbe-{width}.exe"
                exe.write_bytes(b"fake-exe")
                return exe

            def fake_run(exe, data, work, width, phase, log_file):
                seen_widths.add(width)
                log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                if phase == "write":
                    (work / "six-keeps.map").write_bytes(f"map-{width}".encode())
                    return 0
                if phase == "stockpile-valid":
                    write_case_artifacts(work, "stockpile-valid", width=width, passed=True, occupied=False)
                    return 0
                if phase == "stockpile-occupied":
                    write_case_artifacts(
                        work, "stockpile-occupied", width=width, passed=True, occupied=True,
                        preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                        stock_preview=0, stock_hover_struct=0, stock_struct=0,
                    )
                    return 0
                if phase in SEAM_CASE_SPECS:
                    if width == 1600 and phase == "hovel-west-of-seam":
                        mid_tiles, mid_summaries = build_case_rows(
                            "hovel-west-of-seam", width=1600, mapper=54, mapper_size=4, struct_type=1,
                            passed=None, extended_hover=True, checkpoint="click-immediate",
                            include_hover=True, include_click=True, include_placed_stage=False,
                            preview_tiles=0, placed_tiles=0, stock_preview=4, stock_hover_struct=0,
                        )
                        overlong_partial = "hovel-west-of-seam\t1\tfinal\t1600\t" + ("X" * 200000)
                        (work / "placement-tiles.tsv").write_text("\n".join([TILES_HEADER, *mid_tiles]) + "\n", encoding="utf-8")
                        (work / "placement-summary.tsv").write_text("\n".join([SUMMARY_HEADER, *mid_summaries, overlong_partial]) + "\n", encoding="utf-8")
                        return 124
                    if width == 3200 and phase == "stockpile-near-home":
                        # Overlong >150 KiB legitimate addedBuildings metadata (would trip default 128 KiB csv.field_size_limit!).
                        huge_added = ";".join(f"{100 + i}:10:1@1570,1568" for i in range(9000))
                        self.assertGreater(len(huge_added), 150000)
                        t_rows, s_rows = build_case_rows(
                            "stockpile-near-home", width=3200, mapper=52, mapper_size=5, struct_type=10,
                            passed=False, extended_hover=True, preview_tiles=0, placed_tiles=0,
                            added_buildings=huge_added, added_matching=9000,
                            failure_reason="Many phantom buildings added.",
                            stock_preview=5, stock_struct=4,
                        )
                        (work / "placement-tiles.tsv").write_text("\n".join([TILES_HEADER, *t_rows]) + "\n", encoding="utf-8")
                        (work / "placement-summary.tsv").write_text("\n".join([SUMMARY_HEADER, *s_rows]) + "\n", encoding="utf-8")
                        return 1
                    write_seam_phase_artifacts(work, phase, width=width, passed=(width == 800))
                    return 0 if width == 800 else 1
                raise AssertionError(phase)

            old_sha = preview.NATIVE_SHA256
            preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
            try:
                rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
            finally:
                preview.NATIVE_SHA256 = old_sha

            self.assertEqual(rc, 1)
            self.assertEqual(seen_widths, {800, 1600, 3200})
            self.assertTrue((out / "placement-result.json").is_file())
            self.assertTrue((out / "1600/hovel-west-of-seam-tiles.tsv").is_file())
            self.assertTrue((out / "1600/hovel-west-of-seam-summary.tsv").is_file())
            report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
            p1600 = report["widths"]["1600"]["phases"]["hovel-west-of-seam"]
            self.assertTrue(len(p1600["parse_errors"]) >= 1)
            self.assertEqual(report["widths"]["1600"]["cases"]["hovel-west-of-seam"]["checkpoint"], "click-immediate")
            p3200 = report["widths"]["3200"]["phases"]["stockpile-near-home"]
            self.assertEqual(p3200["parse_errors"], [])
            self.assertEqual(len(report["widths"]["3200"]["cases"]["stockpile-near-home"]["buildings"]["added"]), 9000)

    def test_independent_golden_packed_diamond_addresses(self):
        """Standards note (round 7): verify packed diamond addresses against independent live-DE golden vectors and a direct row-summation oracle."""
        # Empirically observed mapOfset values from live DE 2.8.2 (CrusaderDE.dll SHA-256 fbcb9319...) across widths 800, 1600, 3200.
        golden_vectors = [
            # Width 800: stockpile-valid, occupied keep, west hovel, east hovel, east granary
            (800, 372, 370, 137613),
            (800, 365, 374, 140590),
            (800, 388, 410, 168688),
            (800, 412, 410, 168712),
            (800, 421, 422, 177937),
            # Width 1600
            (1600, 772, 770, 594413),
            (1600, 765, 774, 600590),
            (1600, 788, 810, 657488),
            (1600, 812, 810, 657512),
            (1600, 821, 822, 676337),
            # Width 3200
            (3200, 1572, 1570, 2468013),
            (3200, 1565, 1574, 2480590),
            (3200, 1588, 1610, 2595088),
            (3200, 1612, 1610, 2595112),
            (3200, 1621, 1622, 2633137),
        ]
        for width, x, y, expected_packed in golden_vectors:
            with self.subTest(golden=(width, x, y)):
                self.assertEqual(preview._packed_diamond_address(x, y, width), expected_packed)

        # Independent direct row-length summation oracle (does not reuse the closed-form formula in check_placement_preview.py).
        def oracle_packed(x, y, width):
            mid = width // 2
            total_before = 0
            for row in range(y):
                half_span = (row + 1) if row < mid else (width - row)
                total_before += 2 * half_span
            row_left = mid - ((y + 1) if y < mid else (width - y))
            return total_before + (x - row_left)

        for width in (800, 1600, 3200):
            mid = width // 2
            probe_points = [
                (mid - 1, 0), (mid, 0),
                (mid - 20, 19), (mid + 19, 19),
                (0, mid - 1), (width - 1, mid - 1),
                (0, mid), (width - 1, mid),
                (mid - 20, width - 20), (mid + 19, width - 20),
                (mid - 1, width - 1), (mid, width - 1),
            ]
            for x, y in probe_points:
                with self.subTest(oracle=(width, x, y)):
                    self.assertEqual(preview._packed_diamond_address(x, y, width), oracle_packed(x, y, width))

    def test_round8_mapper_size_stock_construction_checkpoints_and_safe_retry_proof(self):
        """QA Round 8 Findings 1, 2, 3: configured mapper size, per-checkpoint stock construction packed reconciliation, and complete prior-attempt retry proof."""
        # 1. Control-gate rejections: size-4 stockpile control, displaced 25 stock cells at 800, 0->25 immediate-hover stock preview at 800, and truncated packed list.
        control_scenarios = (
            "stockpile_controls_size_4_one_tile",
            "stock_preview_displaced_25_cells_forged_zero_mismatch",
            "stock_preview_missing_on_immediate_hover_800",
            "stock_preview_packed_truncated",
        )
        for scenario in control_scenarios:
            with self.subTest(control_scenario=scenario), tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                game = write_fake_game(root)
                out = root / "out"

                def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                    exe = work / f"EditorProbe-{width}.exe"
                    exe.write_bytes(b"fake-exe")
                    return exe

                def fake_run(exe, data, work, width, phase, log_file):
                    log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                    if phase == "write":
                        (work / "six-keeps.map").write_bytes(b"map")
                        return 0
                    if phase == "stockpile-valid":
                        if scenario == "stockpile_controls_size_4_one_tile":
                            t_rows, s_rows = build_case_rows(
                                "stockpile-valid", width=800, mapper=52, mapper_size=4, struct_type=10,
                                passed=True, occupied=False, preview_tiles=16, placed_tiles=1, stock_struct=1,
                            )
                        else:
                            t_rows, s_rows = build_case_rows("stockpile-valid", width=800, passed=True, occupied=False)
                        if scenario == "stock_preview_displaced_25_cells_forged_zero_mismatch":
                            displaced_packed = ";".join(str(50000 + i) for i in range(25))
                            for idx, line in enumerate(s_rows):
                                parts = line.split("\t")
                                if parts[SUMMARY_COL_IDX["checkpoint"]] in ("hover-immediate", "hover-after-tick"):
                                    parts[SUMMARY_COL_IDX["observedStockPreviewChanges"]] = "25"
                                    parts[SUMMARY_COL_IDX["observedStockPreviewMismatches"]] = "0"
                                    parts[SUMMARY_COL_IDX["observedStockPreviewPacked"]] = displaced_packed
                                    s_rows[idx] = "\t".join(parts)
                        elif scenario == "stock_preview_missing_on_immediate_hover_800":
                            for idx, line in enumerate(s_rows):
                                parts = line.split("\t")
                                if parts[SUMMARY_COL_IDX["checkpoint"]] == "hover-immediate":
                                    parts[SUMMARY_COL_IDX["stockPreviewChanges"]] = "0"
                                    parts[SUMMARY_COL_IDX["observedStockPreviewChanges"]] = "0"
                                    parts[SUMMARY_COL_IDX["observedStockPreviewMismatches"]] = "0"
                                    parts[SUMMARY_COL_IDX["observedStockPreviewPacked"]] = ""
                                    s_rows[idx] = "\t".join(parts)
                        elif scenario == "stock_preview_packed_truncated":
                            for idx, line in enumerate(s_rows):
                                parts = line.split("\t")
                                if parts[SUMMARY_COL_IDX["checkpoint"]] == "hover-immediate":
                                    parts[SUMMARY_COL_IDX["observedStockPreviewPacked"]] = (
                                        parts[SUMMARY_COL_IDX["observedStockPreviewPacked"]] + ";...+1"
                                    )
                                    s_rows[idx] = "\t".join(parts)
                        (work / "placement-tiles.tsv").write_text("\n".join([TILES_HEADER, *t_rows]) + "\n", encoding="utf-8")
                        (work / "placement-summary.tsv").write_text("\n".join([SUMMARY_HEADER, *s_rows]) + "\n", encoding="utf-8")
                        return 0
                    if phase == "stockpile-occupied":
                        occ_size = 4 if scenario == "stockpile_controls_size_4_one_tile" else 5
                        write_case_artifacts(
                            work, "stockpile-occupied", width=800, mapper=52, mapper_size=occ_size,
                            passed=True, occupied=True, preview_tiles=0, placed_tiles=0,
                            added_buildings="", added_matching=0,
                            stock_preview=0, stock_hover_struct=0, stock_struct=0,
                        )
                        return 0
                    raise AssertionError(f"Comparison should not run for {scenario}: {width} {phase}")

                old_sha = preview.NATIVE_SHA256
                preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
                try:
                    rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
                finally:
                    preview.NATIVE_SHA256 = old_sha

                self.assertEqual(rc, 1)
                report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
                self.assertFalse(report["controls_valid"])
                self.assertFalse(report["comparison_executed"])
                self.assertTrue(len(report["control_errors"]) >= 1)

        # 2. Comparison scenarios: wrong mapper_size on seam case, wide 1600 activation/click stock construction writes, incomplete/fake prior attempts, and valid complete clean-refusal retry!
        comp_scenarios = (
            "seam_hovel_wrong_mapper_size_5",
            "wide1600_activation_stock_construction_write",
            "wide1600_click_stock_construction_write",
            "prior_attempt_single_pre_activation_tile_only",
            "prior_attempt_single_pre_activation_summary_only",
            "prior_attempt_fake_blocked_start_with_clear_grid",
            "prior_attempt_complete_clean_refusal_retry_passes",
        )
        for scenario in comp_scenarios:
            with self.subTest(comp_scenario=scenario), tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                game = write_fake_game(root)
                out = root / "out"

                def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                    exe = work / f"EditorProbe-{width}.exe"
                    exe.write_bytes(b"fake-exe")
                    return exe

                def fake_run(exe, data, work, width, phase, log_file):
                    log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                    if phase == "write":
                        (work / "six-keeps.map").write_bytes(f"map-{width}".encode())
                        return 0
                    if phase == "stockpile-valid":
                        write_case_artifacts(work, "stockpile-valid", width=width, passed=True, occupied=False)
                        return 0
                    if phase == "stockpile-occupied":
                        write_case_artifacts(
                            work, "stockpile-occupied", width=width, passed=True, occupied=True,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            stock_preview=0, stock_hover_struct=0, stock_struct=0,
                        )
                        return 0
                    if phase in SEAM_CASE_SPECS:
                        if scenario == "seam_hovel_wrong_mapper_size_5" and width == 800 and phase == "hovel-west-of-seam":
                            t_rows, s_rows = build_case_rows(
                                "hovel-west-of-seam", width=800, mapper=54, mapper_size=5, struct_type=1,
                                passed=True, extended_hover=True, preview_tiles=25, placed_tiles=16,
                            )
                            (work / "placement-tiles.tsv").write_text("\n".join([TILES_HEADER, *t_rows]) + "\n", encoding="utf-8")
                            (work / "placement-summary.tsv").write_text("\n".join([SUMMARY_HEADER, *s_rows]) + "\n", encoding="utf-8")
                            return 0
                        if scenario in ("wide1600_activation_stock_construction_write", "wide1600_click_stock_construction_write") and width == 1600 and phase == "hovel-west-of-seam":
                            t_rows, s_rows = build_case_rows(
                                "hovel-west-of-seam", width=1600, mapper=54, mapper_size=4, struct_type=1,
                                passed=True, extended_hover=True,
                            )
                            target_cp = "mapper-activation" if scenario == "wide1600_activation_stock_construction_write" else "click-immediate"
                            seen_target = False
                            for idx, line in enumerate(s_rows):
                                parts = line.split("\t")
                                cp_name = parts[SUMMARY_COL_IDX["checkpoint"]]
                                if cp_name == target_cp:
                                    seen_target = True
                                    parts[SUMMARY_COL_IDX["observedStockPreviewChanges"]] = "1"
                                    parts[SUMMARY_COL_IDX["observedStockPreviewMismatches"]] = "1"
                                    parts[SUMMARY_COL_IDX["observedStockPreviewPacked"]] = "500"
                                if seen_target:
                                    parts[SUMMARY_COL_IDX["stockPreviewChanges"]] = "1"
                                s_rows[idx] = "\t".join(parts)
                            (work / "placement-tiles.tsv").write_text("\n".join([TILES_HEADER, *t_rows]) + "\n", encoding="utf-8")
                            (work / "placement-summary.tsv").write_text("\n".join([SUMMARY_HEADER, *s_rows]) + "\n", encoding="utf-8")
                            return 0
                        if width == 800 and phase == "hovel-west-of-seam" and scenario.startswith("prior_attempt_"):
                            a2_tiles, a2_sum = build_case_rows(
                                "hovel-west-of-seam", width=800, mapper=54, mapper_size=4, struct_type=1,
                                passed=True, extended_hover=True, attempt=2, attempts=2,
                                cx_override=388, cy_override=415, vx_override=388, vy_override=415,
                            )
                            if scenario == "prior_attempt_single_pre_activation_tile_only":
                                full_a1_tiles, _ = build_case_rows(
                                    "hovel-west-of-seam", width=800, mapper=54, mapper_size=4, struct_type=1,
                                    passed=None, extended_hover=True, attempt=1, attempts=1,
                                    checkpoint="pre-activation", checkpoint_seq=["pre-activation"],
                                    include_hover=False, include_click=False, include_placed_stage=False,
                                )
                                a1_tiles, a1_sum = full_a1_tiles[:1], []
                            elif scenario == "prior_attempt_single_pre_activation_summary_only":
                                _, full_a1_sum = build_case_rows(
                                    "hovel-west-of-seam", width=800, mapper=54, mapper_size=4, struct_type=1,
                                    passed=None, extended_hover=True, attempt=1, attempts=1,
                                    checkpoint="pre-activation", checkpoint_seq=["pre-activation"],
                                    include_hover=False, include_click=False, include_placed_stage=False,
                                )
                                a1_tiles, a1_sum = [], full_a1_sum[:1]
                            elif scenario == "prior_attempt_fake_blocked_start_with_clear_grid":
                                a1_tiles, a1_sum = build_case_rows(
                                    "hovel-west-of-seam", width=800, mapper=54, mapper_size=4, struct_type=1,
                                    passed=None, extended_hover=True, attempt=1, attempts=1,
                                    checkpoint="before", checkpoint_seq=["pre-activation", "mapper-activation", "before"],
                                    include_hover=False, include_click=False, include_placed_stage=False,
                                    starting_state_valid=False, clear_footprint_override=True,
                                    failure_reason="Claimed blocked despite clear grid",
                                    click_skipped_reason="Skipped hover and click because starting tile state was invalid.",
                                )
                            elif scenario == "prior_attempt_complete_clean_refusal_retry_passes":
                                a1_tiles, a1_sum = build_case_rows(
                                    "hovel-west-of-seam", width=800, mapper=54, mapper_size=4, struct_type=1,
                                    passed=None, extended_hover=True, attempt=1, attempts=1,
                                    checkpoint="placed", checkpoint_seq=list(preview.REQUIRED_SEAM_CHECKPOINTS[:-1]),
                                    include_hover=True, include_click=True, include_placed_stage=True,
                                    placed_tiles=0, stock_struct=0, added_buildings="", added_matching=0,
                                    failure_reason="Placement click refused cleanly with zero side effects.",
                                )
                            (work / "placement-tiles.tsv").write_text("\n".join([TILES_HEADER, *a1_tiles, *a2_tiles]) + "\n", encoding="utf-8")
                            (work / "placement-summary.tsv").write_text("\n".join([SUMMARY_HEADER, *a1_sum, *a2_sum]) + "\n", encoding="utf-8")
                            return 0
                        write_seam_phase_artifacts(work, phase, width=width, passed=True, extended_hover=True)
                        return 0
                    raise AssertionError(phase)

                old_sha = preview.NATIVE_SHA256
                preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
                try:
                    rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
                finally:
                    preview.NATIVE_SHA256 = old_sha

                report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
                self.assertTrue(report["controls_valid"])
                self.assertTrue(report["comparison_executed"])
                if scenario == "prior_attempt_complete_clean_refusal_retry_passes":
                    self.assertEqual(rc, 0, report["comparison_errors"])
                    self.assertTrue(report["comparison_valid"])
                    hw = report["widths"]["800"]["cases"]["hovel-west-of-seam"]
                    self.assertEqual(hw["attempt"], 2)
                    self.assertEqual(len(hw["prior_attempts"]), 1)
                else:
                    self.assertEqual(rc, 1)
                    self.assertFalse(report["comparison_valid"])
                    if scenario.startswith("prior_attempt_"):
                        hw = report["widths"]["800"]["cases"]["hovel-west-of-seam"]
                        self.assertEqual(len(hw["prior_attempts"]), 1)
                        self.assertTrue(any("prior attempt 1" in e for e in report["comparison_errors"]))

    def test_round9_prior_attempt_affirmative_readback_actions_and_out_of_footprint_writes(self):
        """QA Round 9 Finding 1: reject prior retry attempts with omitted stock/watched readbacks, contradictory action results, cursor drift, or transient out-of-footprint stock construction writes."""
        scenarios = (
            "clean_refusal_omitted_stock_and_watched_observations",
            "clean_refusal_contradictory_hover_result",
            "clean_refusal_out_of_footprint_const_at_alternate_activation",
            "clean_refusal_out_of_footprint_const_at_click_immediate",
            "blocked_start_omitted_stock_and_watched_observations",
            "clean_refusal_intermediate_cursor_drift",
        )
        for scenario in scenarios:
            with self.subTest(scenario=scenario), tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                game = write_fake_game(root)
                out = root / "out"

                def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                    exe = work / f"EditorProbe-{width}.exe"
                    exe.write_bytes(b"fake-exe")
                    return exe

                def fake_run(exe, data, work, width, phase, log_file):
                    log_file.write_text(f"{width} {phase}\n", encoding="utf-8")
                    if phase == "write":
                        (work / "six-keeps.map").write_bytes(f"map-{width}".encode())
                        return 0
                    if phase == "stockpile-valid":
                        write_case_artifacts(work, "stockpile-valid", width=width, passed=True, occupied=False)
                        return 0
                    if phase == "stockpile-occupied":
                        write_case_artifacts(
                            work, "stockpile-occupied", width=width, passed=True, occupied=True,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            stock_preview=0, stock_hover_struct=0, stock_struct=0,
                        )
                        return 0
                    if phase in SEAM_CASE_SPECS:
                        if width == 800 and phase == "hovel-west-of-seam":
                            a2_tiles, a2_sum = build_case_rows(
                                "hovel-west-of-seam", width=800, mapper=54, mapper_size=4, struct_type=1,
                                passed=True, extended_hover=True, attempt=2, attempts=2,
                                cx_override=388, cy_override=415, vx_override=388, vy_override=415,
                            )
                            if scenario == "blocked_start_omitted_stock_and_watched_observations":
                                a1_tiles, a1_sum = build_case_rows(
                                    "hovel-west-of-seam", width=800, mapper=54, mapper_size=4, struct_type=1,
                                    passed=None, extended_hover=True, attempt=1, attempts=1,
                                    checkpoint="before", checkpoint_seq=["pre-activation", "mapper-activation", "before"],
                                    include_hover=False, include_click=False, include_placed_stage=False,
                                    starting_state_valid=False, clear_footprint_override=False,
                                    before_overrides={(0, 0): {"wall": 5}},
                                    failure_reason="Starting tile state invalid.",
                                    click_skipped_reason="Skipped hover and click because starting tile state was invalid.",
                                )
                                for idx, line in enumerate(a1_sum):
                                    parts = line.split("\t")
                                    for col in ("stockHoverStructureChanges", "observedStockStructureChanges",
                                                "observedWatchedStructureChanges", "watchedHoverStructureChanges"):
                                        parts[SUMMARY_COL_IDX[col]] = ""
                                    a1_sum[idx] = "\t".join(parts)
                            else:
                                a1_tiles, a1_sum = build_case_rows(
                                    "hovel-west-of-seam", width=800, mapper=54, mapper_size=4, struct_type=1,
                                    passed=None, extended_hover=True, attempt=1, attempts=1,
                                    checkpoint="placed", checkpoint_seq=list(preview.REQUIRED_SEAM_CHECKPOINTS[:-1]),
                                    include_hover=True, include_click=True, include_placed_stage=True,
                                    placed_tiles=0, stock_struct=0, added_buildings="", added_matching=0,
                                    failure_reason="Placement click refused cleanly with zero side effects.",
                                )
                                if scenario == "clean_refusal_omitted_stock_and_watched_observations":
                                    for idx, line in enumerate(a1_sum):
                                        parts = line.split("\t")
                                        for col in ("stockHoverStructureChanges", "stockStructureChanges",
                                                    "observedStockStructureChanges", "observedWatchedStructureChanges",
                                                    "watchedHoverStructureChanges", "watchedClickStructureChanges"):
                                            parts[SUMMARY_COL_IDX[col]] = ""
                                        a1_sum[idx] = "\t".join(parts)
                                elif scenario == "clean_refusal_contradictory_hover_result":
                                    for idx, line in enumerate(a1_sum):
                                        parts = line.split("\t")
                                        if parts[SUMMARY_COL_IDX["hoverResult"]] != "":
                                            parts[SUMMARY_COL_IDX["hoverResult"]] = "0"
                                        a1_sum[idx] = "\t".join(parts)
                                elif scenario in ("clean_refusal_out_of_footprint_const_at_alternate_activation",
                                                  "clean_refusal_out_of_footprint_const_at_click_immediate"):
                                    target_stage = (
                                        "alternate-mapper-activation"
                                        if scenario == "clean_refusal_out_of_footprint_const_at_alternate_activation"
                                        else "click-immediate"
                                    )
                                    # Write construction tile 10 cells from cursor (dx=+10, dy=0 -> 398,410) in BOTH tile grid and summary, clearing on next stage.
                                    far_packed = str(preview._packed_diamond_address(388 + 10, 410, 800))
                                    for idx, line in enumerate(a1_tiles):
                                        parts = line.split("\t")
                                        if parts[3] == target_stage and parts[9] == "10" and parts[10] == "0":
                                            parts[13] = "99"
                                            a1_tiles[idx] = "\t".join(parts)
                                    for idx, line in enumerate(a1_sum):
                                        parts = line.split("\t")
                                        if parts[SUMMARY_COL_IDX["checkpoint"]] == target_stage:
                                            parts[SUMMARY_COL_IDX["observedStockPreviewChanges"]] = "1"
                                            parts[SUMMARY_COL_IDX["observedStockPreviewMismatches"]] = "0"
                                            parts[SUMMARY_COL_IDX["observedStockPreviewPacked"]] = far_packed
                                            a1_sum[idx] = "\t".join(parts)
                                elif scenario == "clean_refusal_intermediate_cursor_drift":
                                    for idx, line in enumerate(a1_sum):
                                        parts = line.split("\t")
                                        if parts[SUMMARY_COL_IDX["checkpoint"]] == "hover-immediate":
                                            parts[SUMMARY_COL_IDX["cursorX"]] = "389"
                                            a1_sum[idx] = "\t".join(parts)
                            (work / "placement-tiles.tsv").write_text("\n".join([TILES_HEADER, *a1_tiles, *a2_tiles]) + "\n", encoding="utf-8")
                            (work / "placement-summary.tsv").write_text("\n".join([SUMMARY_HEADER, *a1_sum, *a2_sum]) + "\n", encoding="utf-8")
                            return 0
                        write_seam_phase_artifacts(work, phase, width=width, passed=True, extended_hover=True)
                        return 0
                    raise AssertionError(phase)

                old_sha = preview.NATIVE_SHA256
                preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
                try:
                    rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
                finally:
                    preview.NATIVE_SHA256 = old_sha

                self.assertEqual(rc, 1)
                report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
                self.assertTrue(report["controls_valid"])
                self.assertTrue(report["comparison_executed"])
                self.assertFalse(report["comparison_valid"])
                self.assertTrue(any("prior attempt 1" in e for e in report["comparison_errors"]), report["comparison_errors"])

    def test_csharp_sampler_guards_bounds_activation_flushing_and_phase_isolation(self):
        """QA Rounds 2-9: compile real PlacementFootprintProbe.cs against a 42-scenario x64 C# stub with abrupt OS process kills."""
        csc = framework_dir() / "csc.exe"
        if not csc.is_file():
            self.skipTest(".NET Framework csc.exe is unavailable")

        with tempfile.TemporaryDirectory(prefix="placement-sampler-stub-") as tmp:
            root = Path(tmp)
            stub_cs = root / "SamplerStub.cs"
            stub_cs.write_text(CSHARP_SAMPLER_STUB, encoding="utf-8")
            exe = root / "SamplerStub.exe"
            subprocess.run(
                [
                    str(csc), "/nologo", "/unsafe", "/platform:x64",
                    "/out:" + str(exe),
                    str(ROOT / "Mods/LargeMaps/PlacementFootprintProbe.cs"),
                    str(stub_cs),
                ],
                check=True,
                capture_output=True,
                text=True,
                creationflags=NO_WINDOW,
            )

            def run_scenario(name, *, expect_abrupt_exit=False):
                sdir = root / name
                sdir.mkdir()
                proc = subprocess.run(
                    [str(exe), name, str(sdir)],
                    capture_output=True,
                    text=True,
                    creationflags=NO_WINDOW,
                )
                if expect_abrupt_exit:
                    self.assertNotEqual(proc.returncode, 0, f"{name} should exit abruptly without stack unwinding")
                else:
                    self.assertEqual(proc.returncode, 0, f"{name} failed:\n{proc.stdout}\n{proc.stderr}")
                counts = {}
                for line in proc.stdout.splitlines():
                    if line.startswith("COUNTS:"):
                        for part in line[len("COUNTS:"):].split(","):
                            k, v = part.split("=")
                            counts[k] = int(v)
                cases, errs = preview.summarize_with_errors(sdir / "placement-tiles.tsv", sdir / "placement-summary.tsv")
                return counts, cases, errs, sdir

            # 1. Stock-only hover mutation stops immediately after 1 hover, 0 post-hover ticks, 0 clicks.
            counts, cases, errs, _ = run_scenario("stock-hover-imm")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 1)
            self.assertEqual(counts["clicks"], 0)
            self.assertEqual(counts["ticks"], 1)
            case = cases["stockpile-near-home"]
            self.assertFalse(case["passed"])
            self.assertTrue(case["preview"]["hover_mutated_structure"])
            self.assertEqual(case["stock_buffer_readback"]["hover_structure_changes"], 1)
            self.assertFalse(case["collection"]["click_collected"])
            self.assertIsNone(case["placed"])

            # 2. Relocated hover mutation stops immediately after 1 hover, 0 post-hover ticks, 0 clicks.
            counts, cases, errs, _ = run_scenario("relocated-hover-imm")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 1)
            self.assertEqual(counts["clicks"], 0)
            self.assertEqual(counts["ticks"], 1)
            self.assertTrue(cases["stockpile-near-home"]["preview"]["hover_mutated_structure"])
            self.assertIsNone(cases["stockpile-near-home"]["placed"])

            # 3. Stock structure mutated during hover-after-tick stops before extended hovers and click.
            counts, cases, errs, _ = run_scenario("tick-after-hover-stock")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 1)
            self.assertEqual(counts["clicks"], 0)
            self.assertEqual(counts["ticks"], 2)
            self.assertEqual(cases["stockpile-near-home"]["stock_buffer_readback"]["hover_structure_changes"], 1)

            # 4. Extended hover-after-pan immediate mutation stops BEFORE pan tick, alternate/restored hovers, and click.
            counts, cases, errs, _ = run_scenario("pan-imm-stock")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 2)
            self.assertEqual(counts["clicks"], 0)
            self.assertEqual(counts["ticks"], 2)
            self.assertIn("hover-after-pan-immediate", cases["stockpile-near-home"]["action_results"])
            self.assertNotIn("hover-after-pan", cases["stockpile-near-home"]["action_results"])
            self.assertNotIn("hover-after-alternate-mapper", cases["stockpile-near-home"]["action_results"])

            # 5. Abrupt process exit during pan tick (before stack unwinding) STILL preserves flushed hover-after-pan-immediate action & preview.
            counts, cases, errs, _ = run_scenario("interrupt-pan-tick", expect_abrupt_exit=True)
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 2)
            self.assertEqual(counts["clicks"], 0)
            pan_int = cases["stockpile-near-home"]
            self.assertEqual(pan_int["checkpoint"], "hover-after-pan-immediate")
            self.assertEqual(pan_int["action_results_summary"]["pan"], -1)
            self.assertEqual(pan_int["action_results"]["hover-after-pan-immediate"], -1)
            self.assertTrue(pan_int["preview"]["pan_immediate_count"] > 0)
            self.assertTrue(pan_int["stage_completeness"]["hover-after-pan-immediate"]["complete_grid"])
            self.assertIsNone(pan_int["placed"])

            # 6. Abrupt process exit during click settle loop AFTER first post-click tick preserves flushed click-after-tick grid & after_first_tick funds!
            counts, cases, errs, _ = run_scenario("interrupt-click-settle", expect_abrupt_exit=True)
            self.assertEqual(errs, [])
            self.assertEqual(counts["clicks"], 1)
            interrupted = cases["stockpile-valid"]
            self.assertEqual(interrupted["checkpoint"], "click-after-tick")
            self.assertIsNone(interrupted["placed"])
            for st in ("pre-activation", "mapper-activation", "before", "hover-immediate", "hover-after-tick", "click-immediate", "click-after-tick"):
                self.assertTrue(interrupted["stage_completeness"][st]["complete_grid"])
            self.assertIsNotNone(interrupted["funds"]["before"])
            self.assertIsNotNone(interrupted["funds"]["at_click"])
            self.assertIsNotNone(interrupted["funds"]["after_first_tick"])
            self.assertIsNone(interrupted["funds"]["after_settle"])
            self.assertIsNotNone(interrupted["stock_buffer_readback"]["click_structure_changes"])

            # 7. Constructor keep-config failure writes setup-failed record for single-case seam phase too.
            _, cases, errs, sdir = run_scenario("constructor-keeps-fail")
            self.assertEqual(errs, [])
            self.assertTrue((sdir / "placement-tiles.tsv").is_file())
            self.assertTrue((sdir / "placement-summary.tsv").is_file())
            self.assertIn("hovel-west-of-seam", cases)
            self.assertEqual(cases["hovel-west-of-seam"]["checkpoint"], "setup-failed")
            self.assertFalse(cases["hovel-west-of-seam"]["passed"])
            self.assertIn("Expected six starting sites", cases["hovel-west-of-seam"]["failure_reason"])

            # 8. Mapper activation tick mutating stock occupancy flushes pre-activation, mapper-activation, and mapper-activation-tick grids & aborts (0 hovers, 0 clicks).
            counts, cases, errs, _ = run_scenario("activation-tick-stock")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 0)
            self.assertEqual(counts["clicks"], 0)
            act_case = cases["stockpile-near-home"]
            self.assertFalse(act_case["passed"])
            self.assertTrue(act_case["preview"]["hover_mutated_structure"])
            self.assertEqual(act_case["stock_buffer_readback"]["hover_structure_changes"], 1)
            self.assertIn("mapper-activation-tick", act_case["failure_reason"])
            for st in ("pre-activation", "mapper-activation", "mapper-activation-tick"):
                self.assertTrue(act_case["stage_completeness"][st]["complete_grid"])
            self.assertIsNone(act_case["placed"])

            # 9. Alternate mapper activation mutating stock occupancy flushes alternate-mapper-activation grid and stops before alternate DLL_MapAction.
            counts, cases, errs, _ = run_scenario("alt-activation-stock")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 2)  # Only primary + pan; NO alternate hover!
            self.assertEqual(counts["clicks"], 0)
            self.assertTrue(cases["stockpile-near-home"]["stage_completeness"]["alternate-mapper-activation"]["complete_grid"])
            self.assertIn("alternate-mapper-activation", cases["stockpile-near-home"]["failure_reason"])

            # 10. Seam-phase hover mutation taints phase so remaining 3 cases run 0 hovers/0 clicks and record uncollected failures.
            counts, cases, errs, _ = run_scenario("seam-taint-isolation")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 1)  # Only the 1 mutating hover across the ENTIRE seam phase!
            self.assertEqual(counts["clicks"], 0)
            self.assertFalse(cases["stockpile-near-home"]["passed"])
            for skipped_case in ("hovel-west-of-seam", "hovel-east-of-seam", "granary-east-of-seam"):
                self.assertIn(skipped_case, cases)
                sc = cases[skipped_case]
                self.assertEqual(sc["checkpoint"], "setup-failed")
                self.assertFalse(sc["passed"])
                self.assertFalse(sc["collection"]["hover_collected"])
                self.assertFalse(sc["collection"]["click_collected"])
                self.assertIn("tainted", sc["failure_reason"].lower())
                self.assertIsNone(sc["placed"])

            # 11. Custom keep site inside margin-5 (400,6) with radius-12 window extending outside bounds makes 0 tile reads, 0 hovers, 0 clicks.
            counts, cases, errs, _ = run_scenario("out-of-window-bounds")
            self.assertEqual(errs, [])
            self.assertEqual(counts["tilereads"], 0)
            self.assertEqual(counts["hovers"], 0)
            self.assertEqual(counts["clicks"], 0)
            oob = cases["stockpile-near-home"]
            self.assertFalse(oob["passed"])
            self.assertFalse(oob["starting_state"]["valid"])
            self.assertIn("outside active map bounds", oob["failure_reason"])
            self.assertIsNone(oob["placed"])

            # 12. Early Start() failure and CheckKeeps() failure preserve setup-failure records.
            _, cases, errs, _ = run_scenario("start-fail")
            self.assertEqual(errs, [])
            self.assertEqual(cases["stockpile-valid"]["checkpoint"], "setup-failed")
            self.assertFalse(cases["stockpile-valid"]["passed"])

            _, cases, errs, _ = run_scenario("keep-check-fail")
            self.assertEqual(errs, [])
            kf = cases["stockpile-valid"]
            self.assertEqual(kf["checkpoint"], "final")
            self.assertFalse(kf["passed"])
            self.assertTrue(kf["stage_completeness"]["pre-activation"]["complete_grid"])
            self.assertTrue(kf["stage_completeness"]["before"]["complete_grid"])
            self.assertIsNone(kf["placed"])

            # 13. Missing home stockpile (no occupancy mutation!) records setup failure AND still runs independent hovel & granary cases cleanly.
            _, cases, errs, _ = run_scenario("missing-home-stockpile")
            self.assertEqual(errs, [])
            self.assertFalse(cases["stockpile-near-home"]["passed"])
            self.assertIsNone(cases["stockpile-near-home"]["placed"])
            for indep in ("hovel-west-of-seam", "hovel-east-of-seam", "granary-east-of-seam"):
                self.assertIn(indep, cases)
                self.assertTrue(cases[indep]["passed"])
                ev_errs = preview._validate_case_evidence(
                    cases[indep], 800, indep,
                    require_pass=True, expected_occupied=False, require_adjacent=False,
                    extended_hover=True, expected_mapper=preview.EXPECTED_CASE_MAPPERS[indep],
                )
                self.assertEqual(ev_errs, [])
                out_errs = preview._validate_case_outcome(
                    cases[indep], indep, occupied=False, extended_hover=True,
                    expected_structure_type=preview.EXPECTED_CASE_STRUCTURE_TYPES[indep],
                )
                self.assertEqual(out_errs, [])

            # 14. Finding 2A (round 4) + abrupt process kill: abrupt exit on initial activation tick preserves flushed pre-activation AND mapper-activation 625-tile grids & summaries!
            counts, cases, errs, _ = run_scenario("interrupt-activation-tick", expect_abrupt_exit=True)
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 0)
            self.assertEqual(counts["clicks"], 0)
            int_act = cases["stockpile-near-home"]
            self.assertEqual(int_act["checkpoint"], "mapper-activation")
            self.assertEqual(int_act["checkpoints"], ["pre-activation", "mapper-activation"])
            self.assertTrue(int_act["stage_completeness"]["pre-activation"]["complete_grid"])
            self.assertTrue(int_act["stage_completeness"]["mapper-activation"]["complete_grid"])
            self.assertEqual(int_act["funds"]["before"]["timber"], 150)

            # 15. Finding 2B (round 4): Relocated mutation inside DLL_StartMapAction persists BOTH pre-activation and the MUTATED mapper-activation 625-tile grid (0 ticks, 0 hovers, 0 clicks).
            counts, cases, errs, _ = run_scenario("activation-imm-relocated-mut")
            self.assertEqual(errs, [])
            self.assertEqual(counts["ticks"], 0)
            self.assertEqual(counts["hovers"], 0)
            self.assertEqual(counts["clicks"], 0)
            imm_mut = cases["stockpile-near-home"]
            self.assertFalse(imm_mut["passed"])
            self.assertTrue(imm_mut["stage_completeness"]["pre-activation"]["complete_grid"])
            self.assertTrue(imm_mut["stage_completeness"]["mapper-activation"]["complete_grid"])
            self.assertEqual(imm_mut["activation_structure_diffs"]["mapper-activation"], 1)
            self.assertIn("mapper-activation", imm_mut["failure_reason"])

            # 16. Finding 2C (round 4): Case 1 spends 10 timber (150->140); Case 2 activation abort records live timber=140 (NOT stale startup 150) and isolates later cases.
            counts, cases, errs, _ = run_scenario("timber-spend-then-activation-abort")
            self.assertEqual(errs, [])
            self.assertTrue(cases["stockpile-near-home"]["passed"])
            hw_abort = cases["hovel-west-of-seam"]
            self.assertFalse(hw_abort["passed"])
            self.assertEqual(hw_abort["funds"]["before"]["timber"], 140)
            self.assertEqual(cases["hovel-east-of-seam"]["checkpoint"], "setup-failed")
            self.assertEqual(cases["granary-east-of-seam"]["checkpoint"], "setup-failed")

            # 17. Finding 3A (round 4): Remote relocated write at west-hovel site (388,410) during stockpile activation is caught immediately (0 hovers, 0 clicks) and isolates all later seam cases!
            counts, cases, errs, _ = run_scenario("remote-relocated-write-during-activation")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 0)
            self.assertEqual(counts["clicks"], 0)
            self.assertFalse(cases["stockpile-near-home"]["passed"])
            self.assertIn("remoteRelocated=1", cases["stockpile-near-home"]["failure_reason"])
            for isolated in ("hovel-west-of-seam", "hovel-east-of-seam", "granary-east-of-seam"):
                self.assertEqual(cases[isolated]["checkpoint"], "setup-failed")
                self.assertFalse(cases[isolated]["passed"])
                self.assertFalse(cases[isolated]["collection"]["hover_collected"])
                self.assertFalse(cases[isolated]["collection"]["click_collected"])

            # 18. Finding 3B (round 4): Failed click writing stock structure without relocated placement taints remaining in-process cases (0 further hovers/clicks), while single-seam fresh simulation passes cleanly.
            counts, cases, errs, _ = run_scenario("failed-click-stock-corruption")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 4)  # Only stockpile-near-home's 4 hovers; 0 hovers for later cases!
            self.assertEqual(counts["clicks"], 1)  # Only stockpile-near-home's 1 click; 0 clicks for later cases!
            self.assertFalse(cases["stockpile-near-home"]["passed"])
            self.assertEqual(cases["stockpile-near-home"]["stock_buffer_readback"]["click_structure_changes"], 4)
            for isolated in ("hovel-west-of-seam", "hovel-east-of-seam", "granary-east-of-seam"):
                self.assertEqual(cases[isolated]["checkpoint"], "setup-failed")
                self.assertFalse(cases[isolated]["passed"])
                self.assertFalse(cases[isolated]["collection"]["hover_collected"])
                self.assertFalse(cases[isolated]["collection"]["click_collected"])

            counts, cases, errs, _ = run_scenario("single-seam-clean")
            self.assertEqual(errs, [])
            self.assertEqual(list(cases.keys()), ["hovel-west-of-seam"])
            hw_clean = cases["hovel-west-of-seam"]
            self.assertTrue(hw_clean["passed"])
            self.assertEqual(hw_clean["checkpoints"], list(preview.REQUIRED_SEAM_CHECKPOINTS))
            self.assertEqual(
                preview._validate_case_evidence(
                    hw_clean, 800, "hovel-west-of-seam",
                    require_pass=True, expected_occupied=False, require_adjacent=False,
                    extended_hover=True, expected_mapper=54,
                ),
                [],
            )
            self.assertEqual(
                preview._validate_case_outcome(
                    hw_clean, "hovel-west-of-seam", occupied=False, extended_hover=True,
                    expected_structure_type=1, require_adjacent=False,
                ),
                [],
            )

            # 19. Finding 1 (round 5) + Finding 2 (round 9): Displaced hover preview at (382,380) when targeting (372,370) on width-800 stock control MUST fail AND suppress the placement click!
            counts, cases, errs, _ = run_scenario("displaced-preview-and-placement")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 1)
            self.assertEqual(counts["clicks"], 0)
            disp = cases["stockpile-valid"]
            self.assertFalse(disp["passed"])
            self.assertFalse(disp["collection"]["click_collected"])
            self.assertIsNone(disp["placed"])
            self.assertIn("width-800 stock construction footprint mismatch", disp["failure_reason"])

            # 20. Finding 2A (round 5) + Finding 2 (round 6): Occupied click transiently writes stock tile that clears on tick 1 -> MUST fail, preserve individual 1->0->0 observed stock diffs, and retain peak=1.
            counts, cases, errs, _ = run_scenario("occupied-transient-click-stock")
            self.assertEqual(errs, [])
            occ_tr = cases["stockpile-occupied"]
            self.assertFalse(occ_tr["passed"])
            self.assertEqual(occ_tr["stock_buffer_readback"]["click_structure_changes"], 1)
            self.assertEqual(occ_tr["stock_buffer_readback"]["observed_structure_changes"], 0)
            self.assertIn("changed stock structure layer (1 immediate, 0 afterTick, 0 settled)", occ_tr["failure_reason"])
            occ_by_cp = {rec["checkpoint"]: rec for rec in occ_tr["checkpoint_records"]}
            self.assertEqual(occ_by_cp["click-immediate"]["stock_buffer_readback"]["observed_structure_changes"], 1)
            self.assertEqual(occ_by_cp["click-immediate"]["stock_buffer_readback"]["click_structure_changes"], 1)
            self.assertEqual(occ_by_cp["click-after-tick"]["stock_buffer_readback"]["observed_structure_changes"], 0)
            self.assertEqual(occ_by_cp["click-after-tick"]["stock_buffer_readback"]["click_structure_changes"], 1)
            self.assertEqual(occ_by_cp["final"]["stock_buffer_readback"]["observed_structure_changes"], 0)
            self.assertEqual(occ_by_cp["final"]["stock_buffer_readback"]["click_structure_changes"], 1)

            # 21. Finding 2B (round 5) + abrupt process kill: Abrupt exit on tick 1 after occupied click stock write preserves non-blank click-immediate stock count on disk!
            counts, cases, errs, _ = run_scenario("interrupt-click-first-tick", expect_abrupt_exit=True)
            self.assertEqual(errs, [])
            self.assertEqual(counts["clicks"], 1)
            occ_kill = cases["stockpile-occupied"]
            self.assertEqual(occ_kill["checkpoint"], "click-immediate")
            self.assertEqual(occ_kill["stock_buffer_readback"]["click_structure_changes"], 1)
            self.assertTrue(occ_kill["stage_completeness"]["click-immediate"]["complete_grid"])
            self.assertIsNone(occ_kill["placed"])

            # 22. Finding 2C (round 5): Seam click transiently writes stock + watched relocated + adds building, all clearing on tick 1 -> MUST fail, stop retries (0 retries), and isolate all 3 later seam cases!
            counts, cases, errs, _ = run_scenario("seam-transient-click-taint")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 4)  # Only stockpile-near-home attempt 1's 4 hovers; 0 retries, 0 later cases!
            self.assertEqual(counts["clicks"], 1)  # Only 1 click; 0 retries, 0 later cases!
            tr_seam = cases["stockpile-near-home"]
            self.assertFalse(tr_seam["passed"])
            self.assertEqual(tr_seam["attempts"], 1)
            self.assertEqual(tr_seam["stock_buffer_readback"]["click_structure_changes"], 1)
            self.assertEqual([b["id"] for b in tr_seam["buildings"]["added"]], [99])
            self.assertIn("watched relocated structure tiles (immediate=1", tr_seam["failure_reason"])
            self.assertIn("transiently added buildings", tr_seam["failure_reason"])
            for isolated in ("hovel-west-of-seam", "hovel-east-of-seam", "granary-east-of-seam"):
                self.assertEqual(cases[isolated]["checkpoint"], "setup-failed")
                self.assertFalse(cases[isolated]["passed"])
                self.assertFalse(cases[isolated]["collection"]["hover_collected"])
                self.assertFalse(cases[isolated]["collection"]["click_collected"])

            # 23. Finding 3 (round 5): Relocated write at (393,373) (offset (12,0) from fallback attempt 33 at (381,373)) during attempt 1 activation is caught IMMEDIATELY on attempt 1 (0 hovers, 0 clicks, 0 retries) and isolates all 3 later seam cases!
            counts, cases, errs, _ = run_scenario("fallback-attempt-33-remote-write")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 0)
            self.assertEqual(counts["clicks"], 0)
            fb33 = cases["stockpile-near-home"]
            self.assertFalse(fb33["passed"])
            self.assertEqual(fb33["attempts"], 1)
            self.assertIn("remoteRelocated=1", fb33["failure_reason"])
            for isolated in ("hovel-west-of-seam", "hovel-east-of-seam", "granary-east-of-seam"):
                self.assertEqual(cases[isolated]["checkpoint"], "setup-failed")
                self.assertFalse(cases[isolated]["passed"])
                self.assertFalse(cases[isolated]["collection"]["hover_collected"])
                self.assertFalse(cases[isolated]["collection"]["click_collected"])

            # 24. Finding 1A + 2 (round 6) & Finding 1 (round 7): Full valid 16-tile placement + transient stock write at index 250 on click-immediate (cleared on tick 1 when the 16 valid stock tiles land) MUST fail, preserve 1->16->16 individual observations, and taint/isolate all 3 later seam cases!
            counts, cases, errs, _ = run_scenario("valid-plus-transient-stock-write")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 4)
            self.assertEqual(counts["clicks"], 1)
            vts = cases["stockpile-near-home"]
            self.assertFalse(vts["passed"])
            self.assertIn("stock structure buffer disagreed", vts["failure_reason"])
            self.assertIn("transient=1", vts["failure_reason"])
            self.assertIn("mismatches imm=1/tick=0/settled=0", vts["failure_reason"])
            vts_by_cp = {rec["checkpoint"]: rec for rec in vts["checkpoint_records"]}
            self.assertEqual(vts_by_cp["click-immediate"]["stock_buffer_readback"]["observed_structure_changes"], 1)
            self.assertEqual(vts_by_cp["click-immediate"]["stock_buffer_readback"]["click_structure_changes"], 1)
            self.assertEqual(vts_by_cp["click-after-tick"]["stock_buffer_readback"]["observed_structure_changes"], 16)
            self.assertEqual(vts_by_cp["click-after-tick"]["stock_buffer_readback"]["click_structure_changes"], 16)
            self.assertEqual(vts_by_cp["final"]["stock_buffer_readback"]["observed_structure_changes"], 16)
            self.assertEqual(vts_by_cp["final"]["stock_buffer_readback"]["click_structure_changes"], 16)
            for isolated in ("hovel-west-of-seam", "hovel-east-of-seam", "granary-east-of-seam"):
                self.assertEqual(cases[isolated]["checkpoint"], "setup-failed")
                self.assertFalse(cases[isolated]["passed"])
                self.assertFalse(cases[isolated]["collection"]["hover_collected"])
                self.assertFalse(cases[isolated]["collection"]["click_collected"])

            # 25. Finding 1B (round 6): Full valid 16-tile placement + transient in-footprint relocated write (ID 77 at (0,0), cleared on tick 1) MUST fail and taint/isolate all 3 later seam cases!
            counts, cases, errs, _ = run_scenario("valid-plus-transient-in-footprint-relocated")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 4)
            self.assertEqual(counts["clicks"], 1)
            vtr = cases["stockpile-near-home"]
            self.assertFalse(vtr["passed"])
            self.assertIn("transient or foreign relocated tile writes", vtr["failure_reason"])
            for isolated in ("hovel-west-of-seam", "hovel-east-of-seam", "granary-east-of-seam"):
                self.assertEqual(cases[isolated]["checkpoint"], "setup-failed")
                self.assertFalse(cases[isolated]["passed"])
                self.assertFalse(cases[isolated]["collection"]["hover_collected"])
                self.assertFalse(cases[isolated]["collection"]["click_collected"])

            # 26. Finding 1C (round 6): Building slot reuse (slot 55 created as Type=1 at (x+1,y) then replaced by full valid Type=10 stockpile 55..58 on tick 1) MUST preserve prior metadata without overwriting, fail, and isolate all 3 later seam cases!
            counts, cases, errs, _ = run_scenario("valid-plus-reused-building-slot")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 4)
            self.assertEqual(counts["clicks"], 1)
            vrs = cases["stockpile-near-home"]
            self.assertFalse(vrs["passed"])
            self.assertIn("slot reused with changed metadata", vrs["failure_reason"])
            self.assertEqual(len(vrs["buildings"]["added"]), 5)
            self.assertEqual([b["type"] for b in vrs["buildings"]["added"]], [1, 10, 10, 10, 10])
            for isolated in ("hovel-west-of-seam", "hovel-east-of-seam", "granary-east-of-seam"):
                self.assertEqual(cases[isolated]["checkpoint"], "setup-failed")
                self.assertFalse(cases[isolated]["passed"])
                self.assertFalse(cases[isolated]["collection"]["hover_collected"])
                self.assertFalse(cases[isolated]["collection"]["click_collected"])

            # 27. Finding 2 (round 6) + abrupt OS process kill: Click writes watched tile (388,410) then kills abruptly during tick 1 -> flushed click-immediate row preserves observedWatchedStructureChanges=1 and watchedClickStructureChanges=1!
            counts, cases, errs, _ = run_scenario("interrupt-click-watched-write", expect_abrupt_exit=True)
            self.assertEqual(errs, [])
            self.assertEqual(counts["clicks"], 1)
            w_kill = cases["stockpile-near-home"]
            self.assertEqual(w_kill["checkpoint"], "click-immediate")
            self.assertEqual(w_kill["watched_readback"]["observed_structure_changes"], 1)
            self.assertEqual(w_kill["watched_readback"]["click_structure_changes"], 1)
            self.assertTrue(w_kill["stage_completeness"]["click-immediate"]["complete_grid"])
            self.assertIsNone(w_kill["placed"])

            # 28. Finding 3 (round 6): Size-4 hovel with blockers at (+2,0) and (0,+2) from BOTH candidates stays eligible on attempt 1, hovers, clicks, and passes BOTH C# and Python validation!
            counts, cases, errs, _ = run_scenario("hovel-neighbor-blocker-at-plus2")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 4)
            self.assertEqual(counts["clicks"], 1)
            hb = cases["hovel-west-of-seam"]
            self.assertTrue(hb["passed"])
            self.assertEqual(hb["attempts"], 1)
            self.assertTrue(hb["starting_state"]["clear_footprint"])
            self.assertTrue(hb["tile_state"]["raw_clear_footprint"])
            self.assertEqual(hb["tile_state"]["footprint_blocked_tiles"], [])
            self.assertEqual(
                preview._validate_case_evidence(
                    hb, 800, "hovel-west-of-seam",
                    require_pass=True, expected_occupied=False, require_adjacent=False,
                    extended_hover=True, expected_mapper=54,
                ),
                [],
            )
            self.assertEqual(
                preview._validate_case_outcome(
                    hb, "hovel-west-of-seam", occupied=False, extended_hover=True,
                    expected_structure_type=1, require_adjacent=False,
                ),
                [],
            )

            # 29. Finding 1A (round 7): Full 25-tile preview, 4 valid quadrant buildings, 16 relocated tiles, ZERO stock structure writes at width 800 -> MUST FAIL in C# and taint/isolate all 3 later seam cases!
            counts, cases, errs, _ = run_scenario("valid-stockpile-zero-stock-writes")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 4)
            self.assertEqual(counts["clicks"], 1)
            zsw = cases["stockpile-near-home"]
            self.assertFalse(zsw["passed"])
            self.assertEqual(zsw["stock_buffer_readback"]["click_structure_changes"], 0)
            self.assertIn("stock structure buffer disagreed", zsw["failure_reason"])
            self.assertIn("mismatches imm=16/tick=16/settled=16", zsw["failure_reason"])
            for isolated in ("hovel-west-of-seam", "hovel-east-of-seam", "granary-east-of-seam"):
                self.assertEqual(cases[isolated]["checkpoint"], "setup-failed")
                self.assertFalse(cases[isolated]["passed"])
                self.assertFalse(cases[isolated]["collection"]["hover_collected"])
                self.assertFalse(cases[isolated]["collection"]["click_collected"])

            # 30. Finding 1B (round 7): Full 25-tile preview, but only 1 building and 1 tile (both local & stock) -> MUST FAIL incomplete stockpile placement and taint/isolate all 3 later seam cases!
            counts, cases, errs, _ = run_scenario("valid-stockpile-partial-single-tile")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 4)
            self.assertEqual(counts["clicks"], 1)
            pst = cases["stockpile-near-home"]
            self.assertFalse(pst["passed"])
            self.assertIn("Incomplete stockpile placement (expected 4 buildings and 16 tiles", pst["failure_reason"])
            for isolated in ("hovel-west-of-seam", "hovel-east-of-seam", "granary-east-of-seam"):
                self.assertEqual(cases[isolated]["checkpoint"], "setup-failed")
                self.assertFalse(cases[isolated]["passed"])
                self.assertFalse(cases[isolated]["collection"]["hover_collected"])
                self.assertFalse(cases[isolated]["collection"]["click_collected"])

            # 31. Finding 4 (round 7) + abrupt OS process kill on tick 2: Both initial keep 1 and immediately added building 55 disappear on tick 1, then process dies abruptly on tick 2 -> durable click-after-tick row flushes live disappearance (observed_added=[], observed_initial_changes=[missing:1...]) while retaining cumulative buildings.added=[55]!
            counts, cases, errs, _ = run_scenario("interrupt-click-tick2-disappeared-buildings", expect_abrupt_exit=True)
            self.assertEqual(errs, [])
            self.assertEqual(counts["clicks"], 1)
            db_kill = cases["stockpile-valid"]
            self.assertEqual(db_kill["checkpoint"], "click-after-tick")
            self.assertIsNone(db_kill["placed"])
            db_by_cp = {rec["checkpoint"]: rec for rec in db_kill["checkpoint_records"]}
            self.assertEqual([b["id"] for b in db_by_cp["click-immediate"]["buildings"]["observed_added"]], [55])
            self.assertEqual([b["id"] for b in db_by_cp["click-immediate"]["buildings"]["added"]], [55])
            self.assertEqual(db_by_cp["click-immediate"]["buildings"]["observed_initial_changes"], [])
            self.assertEqual(db_by_cp["click-after-tick"]["buildings"]["observed_added"], [])
            self.assertEqual([b["id"] for b in db_by_cp["click-after-tick"]["buildings"]["added"]], [55])
            self.assertEqual(db_by_cp["click-after-tick"]["buildings"]["observed_initial_changes"], ["missing:1:40:1@365,374"])
            self.assertEqual(db_by_cp["click-after-tick"]["buildings"]["initial_changes"], ["missing:1:40:1@365,374"])

            # 32. Finding 1 (round 8): Stockpile mapper 52 reporting wrong size 4 -> refused BEFORE hover or click (0 hovers, 0 clicks, passed=False).
            counts, cases, errs, _ = run_scenario("stockpile-wrong-mapper-size-4")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 0)
            self.assertEqual(counts["clicks"], 0)
            ws4 = cases["stockpile-valid"]
            self.assertFalse(ws4["passed"])
            self.assertEqual(ws4["mapper_size"], 4)
            self.assertFalse(ws4["starting_state"]["valid"])
            self.assertIn("Unexpected native mapper size 4 (expected 5", ws4["failure_reason"])
            self.assertIsNone(ws4["placed"])

            # 33. Finding 2A (round 8): Width-800 hover has valid local 25-tile preview, but stock construction buffer 0x4411fb0 writes 25 displaced cells (+20,0) -> MUST fail and isolate all 3 later seam cases!
            counts, cases, errs, _ = run_scenario("stock-preview-displaced-800")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 4)
            self.assertEqual(counts["clicks"], 1)
            spd = cases["stockpile-near-home"]
            self.assertFalse(spd["passed"])
            self.assertIn("stock construction layer disagreed", spd["failure_reason"])
            spd_by_cp = {rec["checkpoint"]: rec for rec in spd["checkpoint_records"]}
            self.assertEqual(spd_by_cp["hover-immediate"]["stock_buffer_readback"]["observed_preview_changes"], 25)
            self.assertEqual(spd_by_cp["hover-immediate"]["stock_buffer_readback"]["observed_preview_mismatches"], 50)
            for isolated in ("hovel-west-of-seam", "hovel-east-of-seam", "granary-east-of-seam"):
                self.assertEqual(cases[isolated]["checkpoint"], "setup-failed")
                self.assertFalse(cases[isolated]["passed"])

            # 34. Finding 2B (round 8): Width-800 hover has 0 stock preview on immediate hover and 25 on hover-after-tick -> MUST fail on immediate mismatch (0!=25) and isolate all 3 later seam cases!
            counts, cases, errs, _ = run_scenario("stock-preview-missing-on-immediate-hover-800")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 4)
            self.assertEqual(counts["clicks"], 1)
            spm = cases["stockpile-near-home"]
            self.assertFalse(spm["passed"])
            self.assertIn("stock construction layer disagreed", spm["failure_reason"])
            spm_by_cp = {rec["checkpoint"]: rec for rec in spm["checkpoint_records"]}
            self.assertEqual(spm_by_cp["hover-immediate"]["stock_buffer_readback"]["observed_preview_changes"], 0)
            self.assertEqual(spm_by_cp["hover-immediate"]["stock_buffer_readback"]["observed_preview_mismatches"], 25)
            self.assertEqual(spm_by_cp["hover-after-tick"]["stock_buffer_readback"]["observed_preview_changes"], 25)
            self.assertEqual(spm_by_cp["hover-after-tick"]["stock_buffer_readback"]["observed_preview_mismatches"], 0)
            for isolated in ("hovel-west-of-seam", "hovel-east-of-seam", "granary-east-of-seam"):
                self.assertEqual(cases[isolated]["checkpoint"], "setup-failed")
                self.assertFalse(cases[isolated]["passed"])

            # 35. Finding 2C (round 8): Width-1600 unexpected stock construction write during initial mapper activation -> aborts BEFORE hover/click (0 hovers, 0 clicks) and preserves exact packed cells [500, 501, 502]!
            counts, cases, errs, _ = run_scenario("wide1600-activation-stock-construction-write")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 0)
            self.assertEqual(counts["clicks"], 0)
            w16_act = cases["stockpile-valid"]
            self.assertFalse(w16_act["passed"])
            self.assertEqual(w16_act["stock_buffer_readback"]["hover_preview_changes"], 3)
            self.assertIn("stock construction layer", w16_act["failure_reason"])
            w16_act_by_cp = {rec["checkpoint"]: rec for rec in w16_act["checkpoint_records"]}
            self.assertEqual(w16_act_by_cp["mapper-activation"]["stock_buffer_readback"]["observed_preview_changes"], 3)
            self.assertEqual(w16_act_by_cp["mapper-activation"]["stock_buffer_readback"]["observed_preview_packed"], [500, 501, 502])

            # 36. Finding 2D (round 8): Width-1600 valid-looking placement with unexpected stock construction write on click -> MUST fail and preserve exact packed cells [600, 601] at click-immediate, click-after-tick, and final!
            counts, cases, errs, _ = run_scenario("wide1600-click-stock-construction-write")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 1)
            self.assertEqual(counts["clicks"], 1)
            w16_clk = cases["stockpile-valid"]
            self.assertFalse(w16_clk["passed"])
            self.assertEqual(w16_clk["stock_buffer_readback"]["hover_preview_changes"], 2)
            self.assertIn("stock construction layer", w16_clk["failure_reason"])
            w16_clk_by_cp = {rec["checkpoint"]: rec for rec in w16_clk["checkpoint_records"]}
            self.assertEqual(w16_clk_by_cp["hover-immediate"]["stock_buffer_readback"]["observed_preview_changes"], 0)
            self.assertEqual(w16_clk_by_cp["click-immediate"]["stock_buffer_readback"]["observed_preview_changes"], 2)
            self.assertEqual(w16_clk_by_cp["click-immediate"]["stock_buffer_readback"]["observed_preview_packed"], [600, 601])
            self.assertEqual(w16_clk_by_cp["final"]["stock_buffer_readback"]["observed_preview_packed"], [600, 601])

            # 37. Finding 2E (round 8) + abrupt OS process kill: Width-1600 click writes stock construction [600, 601] then kills abruptly on tick 1 -> flushed click-immediate row preserves observed_preview_changes=2 and packed [600, 601]!
            counts, cases, errs, _ = run_scenario("wide1600-interrupt-after-click-stock-construction-write", expect_abrupt_exit=True)
            self.assertEqual(errs, [])
            self.assertEqual(counts["clicks"], 1)
            w16_kill = cases["stockpile-valid"]
            self.assertEqual(w16_kill["checkpoint"], "click-immediate")
            self.assertEqual(w16_kill["stock_buffer_readback"]["observed_preview_changes"], 2)
            self.assertEqual(w16_kill["stock_buffer_readback"]["observed_preview_packed"], [600, 601])
            self.assertIsNone(w16_kill["placed"])

            # 38. Additional spec note (round 8): Wrong hover packed address aborts immediately on hover-immediate (1 hover, 0 clicks), preserves the bad grid, and fails in C#!
            counts, cases, errs, _ = run_scenario("bad-hover-packed-address")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 1)
            self.assertEqual(counts["clicks"], 0)
            bad_p = cases["stockpile-valid"]
            self.assertFalse(bad_p["passed"])
            self.assertIn("packed tile addresses disagreed", bad_p["failure_reason"])
            self.assertGreater(bad_p["stage_completeness"]["hover-immediate"]["packed_address_mismatches"], 0)
            self.assertIsNone(bad_p["placed"])

            # 39. Displaced placement only (valid hover preview inside [-2..2], click places at (382,380)) -> MUST fail both C# and Python footprint & anchor validation!
            counts, cases, errs, _ = run_scenario("displaced-placement-only")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 1)
            self.assertEqual(counts["clicks"], 1)
            disp_pl = cases["stockpile-valid"]
            self.assertFalse(disp_pl["passed"])
            self.assertIn("outside permitted [-2..2] footprint", disp_pl["failure_reason"])
            self.assertIn("disagrees with placed tiles", disp_pl["failure_reason"])
            out_errs = preview._validate_case_outcome(
                disp_pl, "stockpile-valid", occupied=False, check_pre_click_funds=True,
                extended_hover=False, expected_structure_type=10, require_adjacent=True,
            )
            self.assertTrue(any("outside permitted [-2..2]" in e for e in out_errs))

            # 40. Finding 2 (round 9): Width-800 stockpile control draws immediate hover with alpha alone (0 construction / 0 stock construction), then 25 stock construction writes on tick 1 -> MUST fail AND suppress the placement click (0 clicks) while preserving both hover checkpoints!
            counts, cases, errs, _ = run_scenario("alpha-only-immediate-hover-then-tick1-stock-800")
            self.assertEqual(errs, [])
            self.assertEqual(counts["hovers"], 1)
            self.assertEqual(counts["clicks"], 0)
            ao = cases["stockpile-valid"]
            self.assertFalse(ao["passed"])
            self.assertTrue(ao["collection"]["hover_collected"])
            self.assertFalse(ao["collection"]["click_collected"])
            self.assertIsNone(ao["placed"])
            self.assertIn("hover-immediate width-800 stock construction footprint mismatch", ao["failure_reason"])
            ao_by_cp = {rec["checkpoint"]: rec for rec in ao["checkpoint_records"]}
            self.assertEqual(ao_by_cp["hover-immediate"]["stock_buffer_readback"]["observed_preview_changes"], 0)
            self.assertEqual(ao_by_cp["hover-after-tick"]["stock_buffer_readback"]["observed_preview_changes"], 25)

            # 41. Finding 3A (round 9): West-hovel attempt 1 click leaves occupancy unchanged and transiently drops timber 150 -> 140 on tick 1 before returning to 150 at settle -> MUST stop fallback (0 second hovel click!), preserve 150/150/140/150, fail attempt 1, and isolate remaining seam cases!
            counts, cases, errs, _ = run_scenario("transient-funds-drop-stops-fallback")
            self.assertEqual(errs, [])
            self.assertEqual(counts["clicks"], 2)  # 1 stockpile-near-home + 1 hovel-west-of-seam attempt 1; ZERO fallback or later-case clicks!
            self.assertTrue(cases["stockpile-near-home"]["passed"])
            tf = cases["hovel-west-of-seam"]
            self.assertFalse(tf["passed"])
            self.assertEqual(tf["attempt"], 1)
            self.assertEqual(tf["attempts"], 1)
            self.assertEqual(tf["funds"]["before"]["timber"], 150)
            self.assertEqual(tf["funds"]["at_click"]["timber"], 150)
            self.assertEqual(tf["funds"]["after_first_tick"]["timber"], 140)
            self.assertEqual(tf["funds"]["after_settle"]["timber"], 150)
            for isolated in ("hovel-east-of-seam", "granary-east-of-seam"):
                self.assertEqual(cases[isolated]["checkpoint"], "setup-failed")
                self.assertFalse(cases[isolated]["passed"])
                self.assertFalse(cases[isolated]["collection"]["hover_collected"])
                self.assertFalse(cases[isolated]["collection"]["click_collected"])

            # 42. Finding 3B (round 9) positive control: Clean-refusal west-hovel attempt 1 (0 occupancy / 0 funds change, valid 16-tile hover) retries candidate 2 (388,415) and passes BOTH C# and full Python validation (including unified prior-attempt certification)!
            counts, cases, errs, _ = run_scenario("clean-refusal-retries-fallback")
            self.assertEqual(errs, [])
            self.assertEqual(counts["clicks"], 2)
            cr = cases["hovel-west-of-seam"]
            self.assertTrue(cr["passed"])
            self.assertEqual(cr["attempt"], 2)
            self.assertEqual(cr["attempts"], 2)
            self.assertEqual(cr["cursor"], [388, 415])
            self.assertEqual(len(cr["prior_attempts"]), 1)
            self.assertEqual(
                preview._validate_case_evidence(
                    cr, 800, "hovel-west-of-seam",
                    require_pass=True, expected_occupied=False, require_adjacent=False,
                    extended_hover=True, expected_mapper=54,
                ),
                [],
            )
            self.assertEqual(
                preview._validate_case_outcome(
                    cr, "hovel-west-of-seam", occupied=False, extended_hover=True,
                    expected_structure_type=1, require_adjacent=False,
                ),
                [],
            )

    def test_placement_runner_subprocess_zero_flash_ast_contract(self):
        """Integration overlap finding: check_placement_preview.py must use NO_WINDOW and routed stdio on every subprocess launch."""
        expected_flag = getattr(subprocess, "CREATE_NO_WINDOW", 0)
        self.assertEqual(preview.NO_WINDOW, expected_flag)
        if os.name == "nt":
            self.assertEqual(preview.NO_WINDOW, subprocess.CREATE_NO_WINDOW)
            self.assertNotEqual(preview.NO_WINDOW, 0)

        source_path = ROOT / "Mods/LargeMaps/check_placement_preview.py"
        tree = ast.parse(source_path.read_text(encoding="utf-8"), filename=str(source_path))
        calls = []
        for node in ast.walk(tree):
            if (
                isinstance(node, ast.Call)
                and isinstance(node.func, ast.Attribute)
                and isinstance(node.func.value, ast.Name)
                and node.func.value.id == "subprocess"
                and node.func.attr in ("run", "Popen")
            ):
                calls.append(node)
        self.assertGreaterEqual(len(calls), 1, "Expected at least one subprocess call in check_placement_preview.py")
        for call in calls:
            kw_map = {kw.arg: kw.value for kw in call.keywords if kw.arg is not None}
            self.assertIn("creationflags", kw_map, f"line {call.lineno}: missing creationflags")
            cf = kw_map["creationflags"]
            self.assertTrue(
                isinstance(cf, ast.Name) and cf.id == "NO_WINDOW",
                f"line {call.lineno}: creationflags must reference NO_WINDOW",
            )
            capture_true = isinstance(kw_map.get("capture_output"), ast.Constant) and kw_map["capture_output"].value is True
            self.assertTrue(
                capture_true or ("stdout" in kw_map and "stderr" in kw_map),
                f"line {call.lineno}: subprocess call must capture or route stdout/stderr",
            )
            for text_kw in ("text", "universal_newlines"):
                val = kw_map.get(text_kw)
                if isinstance(val, ast.Constant) and val.value is True:
                    self.assertIn("encoding", kw_map, f"line {call.lineno}: {text_kw}=True requires explicit encoding")

    def test_run_phase_encoding_safe_relay_and_no_window_under_strict_cp1252(self):
        """Integration overlap blocking & related findings: strict cp1252 redirected stdout and NO_WINDOW survive failing and timed-out children."""
        expected_flag = getattr(subprocess, "CREATE_NO_WINDOW", 0)
        stdout_non_cp1252 = "diag failed \u2603 \u4e2d ".encode("utf-8") + b"\x93\xff\n"
        stderr_non_cp1252 = "native err \u2717 \U0001f525\n".encode("utf-8")

        # 1. Direct run_phase: failing child with non-cp1252 stdout+stderr under strict cp1252 stream
        #    and timeout child with non-cp1252 stdout+stderr both preserve raw bytes, exit codes, and NO_WINDOW.
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            log_fail = work / "fail.log"
            log_timeout = work / "timeout.log"
            seen_flags = []

            def fake_subproc_fail(cmd, **kwargs):
                seen_flags.append((kwargs.get("creationflags"), kwargs.get("capture_output")))
                return subprocess.CompletedProcess(cmd, 7, stdout_non_cp1252, stderr_non_cp1252)

            strict_buf = io.BytesIO()
            strict_out = io.TextIOWrapper(strict_buf, encoding="cp1252", errors="strict")
            with mock.patch.object(preview.subprocess, "run", side_effect=fake_subproc_fail), \
                    mock.patch.object(sys, "stdout", strict_out):
                rc = preview.run_phase("EditorProbe.exe", "data", work, 1600, "stockpile-valid", log_fail)
            strict_out.flush()
            self.assertEqual(rc, 7)
            self.assertEqual(log_fail.read_bytes(), stdout_non_cp1252 + stderr_non_cp1252)
            self.assertEqual(seen_flags, [(expected_flag, True)])
            relayed = strict_buf.getvalue().decode("cp1252")
            self.assertIn("1600 stockpile-valid: 7", relayed)
            self.assertIn("diag failed", relayed)

            def fake_subproc_timeout(cmd, **kwargs):
                raise subprocess.TimeoutExpired(cmd, 180, output=stdout_non_cp1252, stderr=stderr_non_cp1252)

            timeout_buf = io.BytesIO()
            timeout_out = io.TextIOWrapper(timeout_buf, encoding="cp1252", errors="strict")
            with mock.patch.object(preview.subprocess, "run", side_effect=fake_subproc_timeout), \
                    mock.patch.object(sys, "stdout", timeout_out):
                rc_to = preview.run_phase("EditorProbe.exe", "data", work, 1600, "stockpile-valid", log_timeout)
            timeout_out.flush()
            self.assertEqual(rc_to, 124)
            self.assertEqual(
                log_timeout.read_bytes(),
                stdout_non_cp1252 + stderr_non_cp1252 + b"\nFixture timed out.\n",
            )
            self.assertIn("1600 stockpile-valid: 124", timeout_buf.getvalue().decode("cp1252"))

        # 2. Reuse Shared.game.emit_output when available, and stay safe on strict streams with encoding=None.
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            log_shared = work / "shared.log"
            emitted = []

            def spy_emit(text, stream=None, *, end="", flush=False):
                emitted.append((text, stream, end, flush))

            def fake_subproc_ok(cmd, **kwargs):
                return subprocess.CompletedProcess(cmd, 2, stdout_non_cp1252, stderr_non_cp1252)

            with mock.patch.object(shared_game, "emit_output", side_effect=spy_emit, create=True), \
                    mock.patch.object(preview.subprocess, "run", side_effect=fake_subproc_ok):
                rc_shared = preview.run_phase("EditorProbe.exe", "data", work, 800, "stockpile-valid", log_shared)
            self.assertEqual(rc_shared, 2)
            self.assertEqual(log_shared.read_bytes(), stdout_non_cp1252 + stderr_non_cp1252)
            self.assertEqual(len(emitted), 2)
            self.assertEqual(emitted[0][0], "800 stockpile-valid: 2")
            self.assertIn("diag failed", emitted[1][0])

            class StrictAsciiNoEncodingStream:
                encoding = None

                def __init__(self):
                    self.parts = []

                def write(self, data):
                    data.encode("ascii")
                    self.parts.append(data)
                    return len(data)

                def flush(self):
                    pass

            no_enc_stream = StrictAsciiNoEncodingStream()
            had_shared_emit = hasattr(shared_game, "emit_output")
            orig_shared_emit = getattr(shared_game, "emit_output", None)
            try:
                if had_shared_emit:
                    delattr(shared_game, "emit_output")
                with mock.patch.object(preview.subprocess, "run", side_effect=fake_subproc_ok), \
                        mock.patch.object(sys, "stdout", no_enc_stream):
                    rc_no_enc = preview.run_phase("EditorProbe.exe", "data", work, 800, "stockpile-valid", work / "noenc.log")
            finally:
                if had_shared_emit:
                    setattr(shared_game, "emit_output", orig_shared_emit)
            self.assertEqual(rc_no_enc, 2)
            self.assertIn("800 stockpile-valid: 2", "".join(no_enc_stream.parts))

        # 3. End-to-end measure_stock and measure (control failure + comparison failure) with real run_phase
        #    under strict cp1252 stdout: exit code, raw TSVs, raw logs, NO_WINDOW, and placement-result.json survive.
        for mode in ("measure_stock_control_fail", "measure_control_fail", "measure_comparison_fail"):
            with self.subTest(mode=mode), tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                game = write_fake_game(root)
                out = root / "out"
                launch_flags = []

                def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                    exe = work / f"EditorProbe-{width}.exe"
                    exe.write_bytes(b"fake-exe")
                    return exe

                def fake_subprocess_run(cmd, *, cwd=None, env=None, timeout=None, capture_output=False, creationflags=None, **extra):
                    launch_flags.append((creationflags, capture_output))
                    work = Path(cwd)
                    tag = str(cmd[3])
                    _, width_s, phase = tag.split("-", 2)
                    width = int(width_s)
                    if phase == "write":
                        (work / "six-keeps.map").write_bytes(b"map")
                        return subprocess.CompletedProcess(cmd, 0, b"wrote map\n", b"")
                    if mode in ("measure_stock_control_fail", "measure_control_fail") and phase == "stockpile-valid":
                        write_case_artifacts(
                            work, "stockpile-valid", width=800, passed=False, occupied=False,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            stock_preview=0, stock_hover_struct=0, stock_struct=0,
                            failure_reason="Simulated strict-stdout failure.",
                        )
                        return subprocess.CompletedProcess(cmd, 3, stdout_non_cp1252, stderr_non_cp1252)
                    if mode == "measure_comparison_fail" and width == 1600 and phase == "stockpile-valid":
                        write_case_artifacts(
                            work, "stockpile-valid", width=1600, passed=False, occupied=False,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            stock_preview=25, stock_hover_struct=0, stock_struct=0,
                            failure_reason="Wide 1600 unrelocated preview.",
                        )
                        return subprocess.CompletedProcess(cmd, 5, stdout_non_cp1252, stderr_non_cp1252)
                    if phase == "stockpile-valid":
                        write_case_artifacts(
                            work, "stockpile-valid", width=width, passed=True, occupied=False,
                            stock_preview=25 if width == 800 else 0,
                            stock_struct=16 if width == 800 else 0,
                        )
                        return subprocess.CompletedProcess(cmd, 0, b"ok\n", b"")
                    if phase == "stockpile-occupied":
                        write_case_artifacts(
                            work, "stockpile-occupied", width=width, passed=True, occupied=True,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            stock_preview=0, stock_hover_struct=0, stock_struct=0,
                        )
                        return subprocess.CompletedProcess(cmd, 0, b"ok\n", b"")
                    mapper, mapper_size, struct_type = SEAM_CASE_SPECS[phase]
                    write_case_artifacts(
                        work, phase, width=width, mapper=mapper, mapper_size=mapper_size,
                        struct_type=struct_type, extended_hover=True,
                        passed=True, occupied=False,
                        preview_tiles=mapper_size * mapper_size,
                        stock_preview=(mapper_size * mapper_size) if width == 800 else 0,
                        stock_struct=16 if width == 800 else 0,
                    )
                    return subprocess.CompletedProcess(cmd, 0, b"ok\n", b"")

                strict_buf = io.BytesIO()
                strict_out = io.TextIOWrapper(strict_buf, encoding="cp1252", errors="strict")
                old_sha = preview.NATIVE_SHA256
                preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
                try:
                    with mock.patch.object(preview.subprocess, "run", side_effect=fake_subprocess_run), \
                            mock.patch.object(sys, "stdout", strict_out):
                        if mode == "measure_stock_control_fail":
                            rc = preview.measure_stock(out, game, compiler=fake_compile)
                        else:
                            rc = preview.measure(out, game, compiler=fake_compile)
                finally:
                    preview.NATIVE_SHA256 = old_sha
                strict_out.flush()

                self.assertEqual(rc, 1)
                self.assertTrue(launch_flags, "Expected at least one helper subprocess launch")
                self.assertTrue(
                    all(cf == expected_flag and cap is True for cf, cap in launch_flags),
                    f"Unexpected launch flags: {launch_flags}",
                )
                result_path = out / "placement-result.json"
                self.assertTrue(result_path.is_file(), f"{mode}: placement-result.json missing")
                payload = json.loads(result_path.read_text(encoding="utf-8"))
                if mode == "measure_stock_control_fail":
                    self.assertFalse(payload["controls_valid"])
                    self.assertEqual(payload["phases"]["stockpile-valid"]["exit_code"], 3)
                    self.assertEqual((out / "stockpile-valid.log").read_bytes(), stdout_non_cp1252 + stderr_non_cp1252)
                    self.assertTrue((out / "stockpile-valid-tiles.tsv").is_file())
                    self.assertTrue((out / "stockpile-valid-summary.tsv").is_file())
                elif mode == "measure_control_fail":
                    self.assertFalse(payload["controls_valid"])
                    self.assertFalse(payload["comparison_executed"])
                    self.assertEqual(payload["stock_controls"]["phases"]["stockpile-valid"]["exit_code"], 3)
                    ctrl_dir = out / "stock-control"
                    self.assertEqual((ctrl_dir / "stockpile-valid.log").read_bytes(), stdout_non_cp1252 + stderr_non_cp1252)
                    self.assertTrue((ctrl_dir / "stockpile-valid-tiles.tsv").is_file())
                    self.assertTrue((ctrl_dir / "stockpile-valid-summary.tsv").is_file())
                else:
                    self.assertTrue(payload["controls_valid"])
                    self.assertTrue(payload["comparison_executed"])
                    self.assertFalse(payload["comparison_valid"])
                    self.assertEqual(payload["widths"]["1600"]["exit_codes"]["stockpile-valid"], 5)
                    self.assertEqual(payload["widths"]["1600"]["phases"]["stockpile-valid"]["exit_code"], 5)
                    w1600_dir = out / "1600"
                    self.assertEqual((w1600_dir / "stockpile-valid.log").read_bytes(), stdout_non_cp1252 + stderr_non_cp1252)
                    self.assertTrue((w1600_dir / "stockpile-valid-tiles.tsv").is_file())
                    self.assertTrue((w1600_dir / "stockpile-valid-summary.tsv").is_file())


if __name__ == "__main__":
    unittest.main()
