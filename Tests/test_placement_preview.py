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
from Shared.game import GAME_NAME, NATIVE_SHA256


TILES_HEADER = (
    "case\tmapper\tstage\tcursorX\tcursorY\tviewX\tviewY\tresult\t"
    "dx\tdy\tpacked\tstructure\tconstruction\talpha\tgraphic\t"
    "height\tgroundHeight\tlogic\tlogic2\twall\torganism"
)

SUMMARY_HEADER = (
    "case\twidth\tseat\tmapper\tmapperSize\tcursorX\tcursorY\tviewX\tviewY\tattempts\t"
    "passed\tfailureReason\tstartingStateValid\tclearFootprint\townedKeepAtCenter\t"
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


def summary_row(
    case, width=800, seat=1, mapper=52, mapper_size=5, cx=372, cy=370, vx=372, vy=370,
    attempts=1, passed=True, failure_reason="", starting_state_valid=True,
    clear_footprint=True, owned_keep=False, adjacent_stockpile=True,
    initial_stockpiles="6@369,373;7@372,373", hover_result=-1, click_result=-1,
    preview_imm=25, preview_settled=25, hover_mutated=False,
    click_imm_changes=0, settled_changes=16, committed_tiles=16,
    added_buildings="55:10:1@370,368", added_matching=1,
    funds_before=(1152, 10000, 150, 0),
    funds_at_click=(1153, 10000, 150, 0),
    funds_after_tick=(1154, 10000, 150, 0),
    funds_after=(1185, 10000, 150, 0),
    center=(137613, 0, 0, 8, 8, 0x8000, 2, 0, 0),
    stock_readback=(750, 25, 16),
):
    return "\t".join(str(v) for v in (
        case, width, seat, mapper, mapper_size, cx, cy, vx, vy, attempts,
        str(passed).lower(), failure_reason, str(starting_state_valid).lower(),
        str(clear_footprint).lower(), str(owned_keep).lower(),
        str(adjacent_stockpile).lower(), initial_stockpiles, hover_result, click_result,
        preview_imm, preview_settled, str(hover_mutated).lower(),
        click_imm_changes, settled_changes, committed_tiles,
        added_buildings, added_matching,
        *funds_before, *funds_at_click, *funds_after_tick, *funds_after,
        *center, *stock_readback,
    ))


def write_case_artifacts(work: Path, case: str, *, width=800, passed=True,
                         occupied=False, preview_tiles=25, placed_tiles=16,
                         funds_after=(1185, 10000, 150, 0),
                         added_buildings="55:10:1@370,368", added_matching=1,
                         failure_reason="", stock_preview=25, stock_struct=16,
                         include_placed_stage=True):
    cx, cy = (365, 374) if occupied else (372, 370)
    vx, vy = 372, 370
    if width == 1600:
        cx, cy = (765, 774) if occupied else (772, 770)
        vx, vy = 772, 770
    elif width == 3200:
        cx, cy = (1565, 1574) if occupied else (1572, 1570)
        vx, vy = 1572, 1570

    rows = [TILES_HEADER]
    base_struct = 1 if (occupied and width != 3200) else 0
    base_logic = 0x8000 if width == 800 else 0
    rows.append(tile_row(case, 52, "before", cx, cy, vx, vy, 0, 0, 0, structure=base_struct, logic=base_logic))
    rows.append(tile_row(case, 52, "before", cx, cy, vx, vy, 0, 1, 0, structure=0, logic=base_logic))

    hover_const = 99 if preview_tiles > 0 else 0
    rows.append(tile_row(case, 52, "hover-immediate", cx, cy, vx, vy, -1, 0, 0, structure=base_struct, construction=hover_const, logic=base_logic))
    rows.append(tile_row(case, 52, "hover-immediate", cx, cy, vx, vy, -1, 1, 0, structure=0, construction=hover_const, logic=base_logic))
    rows.append(tile_row(case, 52, "hover-after-tick", cx, cy, vx, vy, -1, 0, 0, structure=base_struct, construction=hover_const, logic=base_logic))
    rows.append(tile_row(case, 52, "hover-after-tick", cx, cy, vx, vy, -1, 1, 0, structure=0, construction=hover_const, logic=base_logic))
    rows.append(tile_row(case, 52, "click-immediate", cx, cy, vx, vy, -1, 0, 0, structure=base_struct, logic=base_logic))
    rows.append(tile_row(case, 52, "click-immediate", cx, cy, vx, vy, -1, 1, 0, structure=0, logic=base_logic))
    if include_placed_stage:
        after_struct = 55 if placed_tiles > 0 else 0
        rows.append(tile_row(case, 52, "placed", cx, cy, vx, vy, -1, 0, 0, structure=base_struct, logic=base_logic))
        rows.append(tile_row(case, 52, "placed", cx, cy, vx, vy, -1, 1, 0, structure=after_struct, logic=base_logic))
    (work / "placement-tiles.tsv").write_text("\n".join(rows) + "\n", encoding="utf-8")

    s_rows = [
        SUMMARY_HEADER,
        summary_row(
            case, width=width, cx=cx, cy=cy, vx=vx, vy=vy,
            passed=passed, failure_reason=failure_reason,
            starting_state_valid=(not occupied) or width != 3200,
            clear_footprint=not occupied,
            owned_keep=occupied and width != 3200,
            preview_imm=preview_tiles, preview_settled=preview_tiles,
            settled_changes=placed_tiles, committed_tiles=placed_tiles,
            added_buildings=added_buildings, added_matching=added_matching,
            funds_after=funds_after,
            center=(137613, base_struct, base_struct, 8, 8, 0x8000 if width == 800 else 0, 2, 0, 0),
            stock_readback=(750 if width == 800 else 0, stock_preview, stock_struct),
        ),
    ]
    (work / "placement-summary.tsv").write_text("\n".join(s_rows) + "\n", encoding="utf-8")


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

    def test_summarize_handles_missing_placed_stage_without_crashing(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            write_case_artifacts(
                work, "stockpile-occupied", width=3200, passed=False, occupied=True,
                preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                failure_reason="Starting keep tile missing from relocated structure layer.",
                include_placed_stage=False,
            )
            cases = preview.summarize(work / "placement-tiles.tsv", work / "placement-summary.tsv")
            case = cases["stockpile-occupied"]
            self.assertEqual(case["cursor"], [1565, 1574])
            self.assertEqual(case["placed"]["count"], 0)
            self.assertIsNone(case["tile_state"]["center_after"])
            self.assertFalse(case["starting_state"]["owned_keep_at_center"])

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
                    # Simulate unsettled funds failure on stock 800 occupied control.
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
            # Only stock 800 control phases ran; 1600 and 3200 were never invoked.
            self.assertEqual(calls, [(800, "write"), (800, "stockpile-valid"), (800, "stockpile-occupied")])
            report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
            self.assertFalse(report["controls_valid"])
            self.assertFalse(report["comparison_executed"])
            self.assertTrue(report["comparison_skipped_reason"])
            self.assertEqual(report["widths"], {})
            # Failed control still recorded funds, tile state, cursor, action result, and preview.
            occ = report["stock_controls"]["phases"]["stockpile-occupied"]["case"]
            self.assertEqual(occ["cursor"], [365, 374])
            self.assertEqual(occ["funds"]["after_settle"]["gold"], 10800)
            self.assertEqual(occ["action_results"]["click-immediate"], -1)
            self.assertEqual(occ["preview"]["immediate_count"], 0)
            self.assertIn("center_before", occ["tile_state"])

    def test_measure_runs_800_1600_3200_comparison_only_once_controls_are_valid(self):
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
                    (work / "six-keeps.map").write_bytes(f"map-{width}".encode())
                    return 0
                if phase == "stockpile-valid":
                    ok = width == 800
                    write_case_artifacts(
                        work, "stockpile-valid", width=width, passed=ok, occupied=False,
                        preview_tiles=25 if ok else 0, placed_tiles=16 if ok else 0,
                        added_buildings="55:10:1@370,368" if width != 1600 else "",
                        added_matching=4 if width != 1600 else 0,
                        failure_reason="" if ok else f"Width {width} failed relocated placement.",
                        stock_preview=25 if width != 3200 else 5,
                        stock_struct=16 if width == 800 else (0 if width == 1600 else 4),
                    )
                    return 0 if ok else 1
                if phase == "stockpile-occupied":
                    ok = width != 3200
                    write_case_artifacts(
                        work, "stockpile-occupied", width=width, passed=ok, occupied=True,
                        preview_tiles=0, placed_tiles=0, added_buildings="", added_matching=0,
                        failure_reason="" if ok else "Keep missing from relocated structure layer.",
                        stock_preview=0, stock_struct=0,
                    )
                    return 0 if ok else 1
                if phase == "placement":
                    ok = width == 800
                    write_case_artifacts(
                        work, "stockpile-near-home", width=width, passed=ok, occupied=False,
                        preview_tiles=25 if ok else 0, placed_tiles=16 if ok else 0,
                        added_buildings="55:10:1@370,368" if width != 1600 else "",
                        added_matching=4 if width != 1600 else 0,
                        failure_reason="" if ok else f"Width {width} placement failed.",
                        stock_preview=25 if width != 3200 else 5,
                        stock_struct=16 if width == 800 else (0 if width == 1600 else 4),
                    )
                    return 0 if ok else 1
                raise AssertionError(f"Unexpected phase {phase}")

            old_sha = preview.NATIVE_SHA256
            preview.NATIVE_SHA256 = hashlib.sha256(b"stub-dll").hexdigest()
            try:
                rc = preview.measure(out, game, runner=fake_run, compiler=fake_compile)
            finally:
                preview.NATIVE_SHA256 = old_sha

            self.assertEqual(rc, 1)  # 1600 and 3200 failed, so overall exit is non-zero
            report = json.loads((out / "placement-result.json").read_text(encoding="utf-8"))
            self.assertTrue(report["controls_valid"])
            self.assertTrue(report["comparison_executed"])
            self.assertIsNone(report["comparison_skipped_reason"])
            self.assertEqual(set(report["widths"].keys()), {"800", "1600", "3200"})
            # Comparison table contains all three widths for stockpile-valid
            comp = report["comparison"]["stockpile-valid"]
            self.assertTrue(comp["800"]["passed"])
            self.assertFalse(comp["1600"]["passed"])
            self.assertFalse(comp["3200"]["passed"])
            self.assertEqual(comp["1600"]["preview_immediate"], 0)
            self.assertEqual(comp["1600"]["stock_preview_changes"], 25)
            self.assertEqual(comp["3200"]["added_matching_count"], 4)
            self.assertEqual(comp["3200"]["settled_structure_changes"], 0)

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

    def test_validate_stock_controls_rejects_drifted_funds_even_with_zero_exit(self):
        with tempfile.TemporaryDirectory() as tmp:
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
                        funds_after=(1185, 10800, 158, 0),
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
            self.assertTrue(any("funds changed" in msg for msg in report["control_errors"]))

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

    def test_validate_stock_controls_rejects_occupied_stock_buffer_preview_leak(self):
        with tempfile.TemporaryDirectory() as tmp:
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
                        stock_preview=25, stock_struct=0,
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
            self.assertTrue(any("stock native preview" in msg for msg in report["control_errors"]))


if __name__ == "__main__":
    unittest.main()
