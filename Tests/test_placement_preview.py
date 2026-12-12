"""Unit tests for Mods/LargeMaps/check_placement_preview.py."""
import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(ROOT / "Mods/LargeMaps"))

import check_placement_preview as preview
from Shared.game import GAME_NAME


TILES_HEADER = (
    "case\tmapper\tstage\tcursorX\tcursorY\tviewX\tviewY\tresult\t"
    "dx\tdy\tpacked\tstructure\tconstruction\talpha\tgraphic\t"
    "height\tgroundHeight\tlogic\tlogic2\twall\torganism"
)

SUMMARY_HEADER = (
    "case\twidth\tseat\tmapper\tmapperSize\tcursorX\tcursorY\tviewX\tviewY\tattempts\t"
    "passed\tfailureReason\tfundsSettled\thoverCollected\tclickCollected\tclickSkippedReason\t"
    "startingStateValid\tclearFootprint\townedKeepAtCenter\t"
    "adjacentStockpile\tinitialStockpiles\thoverResult\tclickResult\t"
    "previewImmediate\tpreviewSettled\thoverMutatedStructure\t"
    "clickImmediateStructureChanges\tsettledStructureChanges\tcommittedStructureTiles\t"
    "addedBuildings\taddedMatchingCount\t"
    "clockBefore\tgoldBefore\ttimberBefore\tstoneBefore\t"
    "clockAtClick\tgoldAtClick\ttimberAtClick\tstoneAtClick\t"
    "clockAfterTick\tgoldAfterTick\ttimberAfterTick\tstoneAfterTick\t"
    "clockAfter\tgoldAfter\ttimberAfter\tstoneAfter\t"
    "centerPacked\tcenterStructureBefore\tcenterStructureAfter\tcenterHeight\t"
    "centerGroundHeight\tcenterLogic\tcenterLogic2\tcenterWall\tcenterOrganism\t"
    "stockStructureInitialNonZero\tstockPreviewChanges\tstockStructureChanges"
)


def write_fake_game(root: Path, dll_bytes: bytes | None = None) -> Path:
    game = root / "game"
    dll = game / (GAME_NAME + "_Data") / "Plugins/x86_64/CrusaderDE.dll"
    dll.parent.mkdir(parents=True)
    dll.write_bytes(dll_bytes if dll_bytes is not None else b"stub-dll")
    return game


def tile_row(
    case, mapper, stage, cx, cy, vx, vy, result, dx, dy,
    packed=100, structure=0, construction=0, alpha=0, graphic=10,
    height=8, ground_height=8, logic=0x8000, logic2=2, wall=0, organism=0,
):
    return "\t".join(str(v) for v in (
        case, mapper, stage, cx, cy, vx, vy, result,
        dx, dy, packed, structure, construction, alpha, graphic,
        height, ground_height, logic, logic2, wall, organism,
    ))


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
    case, width=800, seat=1, mapper=52, mapper_size=5, cx=372, cy=370, vx=372, vy=370,
    attempts=1, passed=True, failure_reason="",
    funds_settled=True, hover_collected=True, click_collected=True, click_skipped_reason="",
    starting_state_valid=True, clear_footprint=True, owned_keep=False, adjacent_stockpile=True,
    initial_stockpiles="6@369,373;7@372,373", hover_result=-1, click_result=-1,
    preview_imm=25, preview_settled=25, hover_mutated=False,
    click_imm_changes=0, settled_changes=1, committed_tiles=1,
    added_buildings="55:10:1@370,368", added_matching=1,
    funds_before=(1152, 10000, 150, 0),
    funds_at_click=(1153, 10000, 150, 0),
    funds_after_tick=(1154, 10000, 150, 0),
    funds_after=(1185, 10000, 150, 0),
    center=(137613, 0, 0, 8, 8, 0x8000, 2, 0, 0),
    stock_readback=(750, 25, 1),
):
    return "\t".join([
        _fmt(case), _fmt(width), _fmt(seat), _fmt(mapper), _fmt(mapper_size),
        _fmt(cx), _fmt(cy), _fmt(vx), _fmt(vy), _fmt(attempts),
        _fmt(passed), _fmt(failure_reason),
        _fmt(funds_settled), _fmt(hover_collected), _fmt(click_collected), _fmt(click_skipped_reason),
        _fmt(starting_state_valid), _fmt(clear_footprint), _fmt(owned_keep),
        _fmt(adjacent_stockpile), _fmt(initial_stockpiles),
        _fmt(hover_result), _fmt(click_result),
        _fmt(preview_imm), _fmt(preview_settled), _fmt(hover_mutated),
        _fmt(click_imm_changes), _fmt(settled_changes), _fmt(committed_tiles),
        _fmt(added_buildings), _fmt(added_matching),
        *_fmt_funds(funds_before),
        *_fmt_funds(funds_at_click),
        *_fmt_funds(funds_after_tick),
        *_fmt_funds(funds_after),
        *(_fmt(v) for v in center),
        *(_fmt(v) for v in stock_readback),
    ])


def build_case_rows(case: str, *, width=800, passed=True, occupied=False,
                    mapper=52, preview_tiles=2, placed_tiles=1,
                    funds_before=(1152, 10000, 150, 0),
                    funds_at_click=(1153, 10000, 150, 0),
                    funds_after_tick=(1154, 10000, 150, 0),
                    funds_after=(1185, 10000, 150, 0),
                    added_buildings="55:10:1@370,368", added_matching=1,
                    failure_reason="", stock_preview=2, stock_struct=1,
                    include_hover=True, include_click=True, include_placed_stage=True,
                    funds_settled=True, starting_state_valid=None,
                    click_skipped_reason=""):
    cx, cy = (365, 374) if occupied else (372, 370)
    vx, vy = 372, 370
    if width == 1600:
        cx, cy = (765, 774) if occupied else (772, 770)
        vx, vy = 772, 770
    elif width == 3200:
        cx, cy = (1565, 1574) if occupied else (1572, 1570)
        vx, vy = 1572, 1570

    base_struct = 1 if occupied else 0
    base_logic = 0x8000 if width == 800 else 0
    t_rows = [
        tile_row(case, mapper, "before", cx, cy, vx, vy, 0, 0, 0, structure=base_struct, logic=base_logic),
        tile_row(case, mapper, "before", cx, cy, vx, vy, 0, 1, 0, structure=0, logic=base_logic),
    ]
    if include_hover:
        hover_const = 99 if preview_tiles > 0 else 0
        t_rows.append(tile_row(case, mapper, "hover-immediate", cx, cy, vx, vy, -1, 0, 0, structure=base_struct, construction=hover_const, logic=base_logic))
        t_rows.append(tile_row(case, mapper, "hover-immediate", cx, cy, vx, vy, -1, 1, 0, structure=0, construction=hover_const, logic=base_logic))
        t_rows.append(tile_row(case, mapper, "hover-after-tick", cx, cy, vx, vy, -1, 0, 0, structure=base_struct, construction=hover_const, logic=base_logic))
        t_rows.append(tile_row(case, mapper, "hover-after-tick", cx, cy, vx, vy, -1, 1, 0, structure=0, construction=hover_const, logic=base_logic))
    if include_click:
        t_rows.append(tile_row(case, mapper, "click-immediate", cx, cy, vx, vy, -1, 0, 0, structure=base_struct, logic=base_logic))
        t_rows.append(tile_row(case, mapper, "click-immediate", cx, cy, vx, vy, -1, 1, 0, structure=0, logic=base_logic))
    if include_click and include_placed_stage:
        after_struct = 55 if placed_tiles > 0 else 0
        t_rows.append(tile_row(case, mapper, "placed", cx, cy, vx, vy, -1, 0, 0, structure=base_struct, logic=base_logic))
        t_rows.append(tile_row(case, mapper, "placed", cx, cy, vx, vy, -1, 1, 0, structure=after_struct, logic=base_logic))

    valid_start = True if starting_state_valid is None else starting_state_valid
    s_row = summary_row(
        case, width=width, mapper=mapper, cx=cx, cy=cy, vx=vx, vy=vy,
        passed=passed, failure_reason=failure_reason,
        funds_settled=funds_settled,
        hover_collected=include_hover,
        click_collected=include_click and include_placed_stage,
        click_skipped_reason=click_skipped_reason,
        starting_state_valid=valid_start,
        clear_footprint=not occupied,
        owned_keep=occupied,
        hover_result=-1 if include_hover else None,
        click_result=-1 if include_click else None,
        preview_imm=preview_tiles if include_hover else None,
        preview_settled=preview_tiles if include_hover else None,
        hover_mutated=False if include_hover else None,
        click_imm_changes=0 if include_click else None,
        settled_changes=placed_tiles if (include_click and include_placed_stage) else None,
        committed_tiles=placed_tiles if (include_click and include_placed_stage) else None,
        added_buildings=added_buildings if include_click else "",
        added_matching=added_matching if include_click else None,
        funds_before=funds_before,
        funds_at_click=funds_at_click if include_hover else None,
        funds_after_tick=funds_after_tick if include_click else None,
        funds_after=funds_after if (include_click and include_placed_stage) else None,
        center=(137613, base_struct, base_struct if (include_click and include_placed_stage) else None, 8, 8, base_logic, 2, 0, 0),
        stock_readback=(
            750 if width == 800 else 0,
            stock_preview if include_hover else None,
            stock_struct if (include_click and include_placed_stage) else None,
        ),
    )
    return t_rows, s_row


def write_case_artifacts(work: Path, case: str, **kwargs):
    t_rows, s_row = build_case_rows(case, **kwargs)
    (work / "placement-tiles.tsv").write_text("\n".join([TILES_HEADER, *t_rows]) + "\n", encoding="utf-8")
    (work / "placement-summary.tsv").write_text("\n".join([SUMMARY_HEADER, s_row]) + "\n", encoding="utf-8")


def write_placement_suite_artifacts(work: Path, *, width=800, passed=True):
    all_tiles = [TILES_HEADER]
    all_summaries = [SUMMARY_HEADER]
    specs = (
        ("stockpile-near-home", 52),
        ("hovel-west-of-seam", 54),
        ("hovel-east-of-seam", 54),
        ("granary-east-of-seam", 80),
    )
    for case_name, mapper in specs:
        t_rows, s_row = build_case_rows(
            case_name, width=width, mapper=mapper, passed=passed, occupied=False,
            preview_tiles=2 if passed else 0,
            placed_tiles=1 if passed else 0,
            added_buildings="55:10:1@370,368" if (passed or width == 3200) else "",
            added_matching=1 if (passed or width == 3200) else 0,
            failure_reason="" if passed else f"Width {width} {case_name} failed.",
            stock_preview=2 if width != 3200 else 5,
            stock_struct=1 if width == 800 else (0 if width == 1600 else 4),
        )
        all_tiles.extend(t_rows)
        all_summaries.append(s_row)
    (work / "placement-tiles.tsv").write_text("\n".join(all_tiles) + "\n", encoding="utf-8")
    (work / "placement-summary.tsv").write_text("\n".join(all_summaries) + "\n", encoding="utf-8")


class PlacementPreviewTests(unittest.TestCase):
    def test_summarize_records_funds_tile_state_cursor_action_result_and_preview_on_failure(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            write_case_artifacts(
                work, "stockpile-valid", width=1600, passed=False, occupied=False,
                preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                failure_reason="Relocated preview and structure layers stayed empty.",
                stock_preview=25, stock_struct=0,
            )
            cases = preview.summarize(work / "placement-tiles.tsv", work / "placement-summary.tsv")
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

    def test_summarize_preserves_explicit_uncollected_setup_failure_fields(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            write_case_artifacts(
                work, "stockpile-valid", width=800, passed=False, occupied=False,
                include_hover=False, include_click=False, include_placed_stage=False,
                funds_settled=False, starting_state_valid=False,
                failure_reason="Startup native funds did not stabilize.",
                click_skipped_reason="Startup funds did not settle.",
            )
            cases = preview.summarize(work / "placement-tiles.tsv", work / "placement-summary.tsv")
            case = cases["stockpile-valid"]
            self.assertFalse(case["passed"])
            self.assertFalse(case["collection"]["funds_settled"])
            self.assertFalse(case["collection"]["hover_collected"])
            self.assertFalse(case["collection"]["click_collected"])
            self.assertEqual(case["collection"]["click_skipped_reason"], "Startup funds did not settle.")
            self.assertIsNone(case["preview"]["immediate_count"])
            self.assertIsNone(case["preview"]["settled_count"])
            self.assertIsNone(case["funds"]["at_click"])
            self.assertIsNone(case["funds"]["after_settle"])
            self.assertIsNone(case["tile_state"]["center_after"])

    def test_stock_gate_rejects_zero_exit_occupied_control_with_single_tile_and_no_summary(self):
        """QA Finding 1: missing summary/stages/readbacks must fail closed and skip comparison."""
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            game = write_fake_game(root)
            out = root / "out"
            calls = []

            def fake_compile(data, work, expanded=False, navigation=False, width=1600):
                exe = work / f"EditorProbe-{width}.exe"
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
                    # Single baseline tile, no summary file, exit 0 -> MUST NOT pass control gate!
                    (work / "placement-tiles.tsv").write_text(
                        TILES_HEADER + "\n" + tile_row("stockpile-occupied", 52, "before", 365, 374, 372, 370, 0, 0, 0, structure=1) + "\n",
                        encoding="utf-8",
                    )
                    return 0
                raise AssertionError(f"Comparison should not have run: {width} {phase}")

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
            # Partial tile evidence is preserved
            self.assertIn("case", report["stock_controls"]["phases"]["stockpile-occupied"])
            self.assertTrue(len(report["control_errors"]) >= 1)

    def test_measure_exits_nonzero_when_zero_exit_comparison_is_empty_or_has_failed_case(self):
        """QA Finding 2: exit code must verify required comparative cases and verdicts, not just subprocess exit codes."""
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
                            return 0  # Zero exit with no files written
                        ok = not (mode == "failed_case" and width == 1600)
                        write_case_artifacts(
                            work, "stockpile-valid", width=width, passed=ok, occupied=False,
                            preview_tiles=2 if ok else 0, placed_tiles=1 if ok else 0,
                            failure_reason="" if ok else "Simulated failure with zero exit.",
                        )
                        return 0
                    if phase == "stockpile-occupied":
                        write_case_artifacts(
                            work, "stockpile-occupied", width=width, passed=True, occupied=True,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            stock_preview=0, stock_struct=0,
                        )
                        return 0
                    if phase == "placement":
                        if mode == "empty" and width == 1600:
                            return 0
                        write_placement_suite_artifacts(work, width=width, passed=True)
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
                self.assertTrue(len(report["comparison_errors"]) >= 1)
                self.assertIsNotNone(report["comparison"])
                # Partial comparison preserved for 800 and 3200
                self.assertIsNotNone(report["comparison"]["stockpile-valid"]["800"])
                self.assertIsNotNone(report["comparison"]["stockpile-valid"]["3200"])

    def test_measure_returns_zero_when_all_controls_and_all_widths_pass(self):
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
                        stock_preview=0, stock_struct=0,
                    )
                    return 0
                if phase == "placement":
                    write_placement_suite_artifacts(work, width=width, passed=True)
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

    def test_interrupted_helper_preserves_raw_files_complete_rows_and_runs_next_width(self):
        """QA Finding 4: partial/truncated TSV rows on timeout must copy both raw files, record parse_errors, keep complete rows, and still run width 3200."""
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
                    write_case_artifacts(work, "stockpile-valid", width=width, passed=(width == 800), occupied=False,
                                         preview_tiles=2 if width == 800 else 0, placed_tiles=1 if width == 800 else 0,
                                         failure_reason="" if width == 800 else "Relocated failure")
                    return 0 if width == 800 else 1
                if phase == "stockpile-occupied":
                    write_case_artifacts(
                        work, "stockpile-occupied", width=width, passed=True, occupied=True,
                        preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                        stock_preview=0, stock_struct=0,
                    )
                    return 0
                if phase == "placement":
                    if width == 1600:
                        # Write 1 complete case + 1 truncated tile row + 1 truncated summary row (simulating timeout kill)
                        good_tiles, good_summary = build_case_rows(
                            "stockpile-near-home", width=1600, passed=False,
                            preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                            failure_reason="Relocated failure", stock_preview=25, stock_struct=0,
                        )
                        truncated_tile = "hovel-west-of-seam\t54\tbefore\t788\t810"  # cut mid-line!
                        truncated_summary = "hovel-west-of-seam\t1600\t1\t54\t4\t788"  # cut mid-line!
                        (work / "placement-tiles.tsv").write_text(
                            "\n".join([TILES_HEADER, *good_tiles, truncated_tile]) + "\n", encoding="utf-8"
                        )
                        (work / "placement-summary.tsv").write_text(
                            "\n".join([SUMMARY_HEADER, good_summary, truncated_summary]) + "\n", encoding="utf-8"
                        )
                        return 124
                    write_placement_suite_artifacts(work, width=width, passed=(width == 800))
                    return 0 if width == 800 else 1
                raise AssertionError(phase)

            old_sha = preview.NATIVE_SHA256
            preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
            try:
                rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
            finally:
                preview.NATIVE_SHA256 = old_sha

            self.assertEqual(rc, 1)
            # Width 3200 MUST still have run after width 1600 timed out with partial TSVs!
            self.assertEqual(seen_widths, {800, 1600, 3200})
            self.assertTrue((out / "1600/placement-tiles.tsv").is_file())
            self.assertTrue((out / "1600/placement-summary.tsv").is_file())
            report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
            phase_1600 = report["widths"]["1600"]["phases"]["placement"]
            self.assertEqual(phase_1600["exit_code"], 124)
            self.assertEqual(phase_1600["tiles_file"], "placement-tiles.tsv")
            self.assertEqual(phase_1600["summary_file"], "placement-summary.tsv")
            self.assertTrue(len(phase_1600["parse_errors"]) >= 2)
            # Complete row before truncation is preserved!
            self.assertIn("stockpile-near-home", report["widths"]["1600"]["cases"])
            # Subsequent width 3200 results are preserved!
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
                        stock_preview=0, stock_struct=0,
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
            self.assertTrue(report["comparison_skipped_reason"])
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
        for scenario in ("drifted_funds", "stock_leak"):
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
                            stock_preview=25 if scenario == "stock_leak" else 0,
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
                            stock_preview=0, stock_struct=0,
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
                            stock_preview=0, stock_struct=0,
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


if __name__ == "__main__":
    unittest.main()
