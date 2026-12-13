"""Offline unit tests for Tools/benchmark_suite.py and Tools/BenchmarkMatch.cs.

No live native game process or device reservation is used.
"""
from __future__ import annotations

import contextlib
import io
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))
if str(ROOT / "ModLoader") not in sys.path:
    sys.path.insert(0, str(ROOT / "ModLoader"))

from Shared import headless
from Shared.game import GAME_NAME, MANAGED, find_game, framework_dir
from Tools import benchmark_suite as bs


def make_map_bytes(
    filename: str,
    *,
    map_type: int = 1,
    max_players: int = 4,
    balanced: int = 1,
    keeps: tuple[tuple[int, int], ...] = ((30, 30), (160, 160), (40, 150), (150, 40)),
) -> bytes:
    """Build a minimal valid Stronghold Crusader DE .map binary header for offline tests."""
    parts = [struct.pack("<i", -2)]
    # Block 0 (radar), Block 1 (briefing), Block 2 (flags)
    for payload in (b"\x00" * 16, b"\x00" * 33, b"\x00" * 8):
        parts.append(struct.pack("<i", len(payload)))
        parts.append(payload)
    # Block 3: map_type at offset 0, max_players at offset 24
    b3 = struct.pack("<7i", map_type, 0, 0, 0, 0, 0, max_players)
    parts.append(struct.pack("<i", len(b3)))
    parts.append(b3)
    # Block 4: name header
    name_bytes = filename.encode("ascii")
    b4 = struct.pack("<4i", 0, 0, 0, len(name_bytes)) + name_bytes + b"\x00" * 4
    parts.append(struct.pack("<i", len(b4)))
    parts.append(b4)
    # Block 5: balanced flag + keep coordinates
    b5_ints = [0, 0, 10, balanced]
    for kx, ky in keeps[:8]:
        b5_ints.extend([kx, ky])
    b5 = struct.pack(f"<{len(b5_ints)}i", *b5_ints)
    parts.append(struct.pack("<i", len(b5)))
    parts.append(b5)
    return b"".join(parts)


def make_fake_environment(root: Path) -> tuple[Path, Path, Path]:
    """Create synthetic installed game maps, profile, and CustomLords assets inside root."""
    game = root / "FakeGame"
    data = game / (GAME_NAME + "_Data")
    maps_dir = data / "StreamingAssets/Maps"
    managed_dir = data / "Managed"
    maps_dir.mkdir(parents=True, exist_ok=True)
    managed_dir.mkdir(parents=True, exist_ok=True)
    for dll in MANAGED:
        (managed_dir / f"{dll}.dll").write_bytes(b"MZ-fake")

    canonical_maps = {
        "Crater Lake": 8,
        "Wide_Open_Plain": 7,
        "Bow Ridge": 2,
        "The Ford Across the River": 2,
        "Border Patrol": 4,
        "MP-Two Falls": 4,
    }
    for stem, max_p in canonical_maps.items():
        (maps_dir / f"{stem}.map").write_bytes(make_map_bytes(f"{stem}.map", map_type=1, max_players=max_p))

    profile = root / "LocalLow/Firefly Studios" / GAME_NAME
    (profile / "Maps").mkdir(parents=True, exist_ok=True)

    lords = root / "CustomLords"
    frontier_lords = [
        ("The Copper Rider", "The Bridle Courts"),
        ("The Bellfounder", "Bronze Court"),
        ("The Salt Widow", "The Salt Exchange"),
        ("The Orchard Keeper", "Citrus Court"),
    ]
    for name, castle in frontier_lords:
        folder = lords / name
        folder.mkdir(parents=True, exist_ok=True)
        (folder / f"{name}.lordjson").write_text(json.dumps({"lord": {"name": name}}), encoding="utf-8")
        (folder / f"{castle}.aivjson").write_text(json.dumps({"tiles": []}), encoding="utf-8")

    hard_lords = [
        ("The Iron Warden", "Iron Gate"),
        ("The Kestrel", "Falcon Roost"),
        ("The Sapper", "Breach Yard"),
    ]
    for name, castle in hard_lords:
        folder = lords / "Hard Lords" / name
        folder.mkdir(parents=True, exist_ok=True)
        (folder / f"{name}.lordjson").write_text(json.dumps({"lord": {"name": name}}), encoding="utf-8")
        (folder / f"{castle}.aivjson").write_text(json.dumps({"tiles": []}), encoding="utf-8")

    return game, profile, lords


def make_benchmark_report(
    scenario_id: str,
    *,
    outcome: str = "victory",
    survival_tick: int = 85000,
    peak_army: int = 92,
    total_recruits: int = 210,
    stone_mined: int = 440,
    iron_mined: int = 310,
    wall_seal_tick: int | None = 34200,
    buildings_lost: int = 4,
    shared_wall_adopted: bool = False,
    team_relief_events: int = 0,
    ally_gift_events: int = 0,
    map_name: str = "Crater Lake",
) -> dict:
    return {
        "schemaVersion": 3,
        "matchId": "abc123def4567890",
        "clock": "steps",
        "nativeTick": survival_tick,
        "map": map_name,
        "seed": 1234,
        "tick": survival_tick,
        "outcome": f"Frontier {outcome}",
        "scores": [
            {"seat": 1, "name": "The Copper Rider", "team": 1, "alive": outcome != "defeat",
             "winner": 1 if outcome == "victory" else 0, "recruits": total_recruits, "buildingsLost": buildings_lost},
            {"seat": 2, "name": "The Iron Warden", "team": 2, "alive": outcome != "victory",
             "winner": 1 if outcome == "defeat" else 0, "recruits": 140, "buildingsLost": 18},
        ],
        "frames": [{"tick": 1, "nativeTick": 1, "buildings": [], "troops": []}],
        "events": [],
        "benchmark": {
            "scenarioId": scenario_id,
            "map": map_name,
            "outcome": outcome,
            "outcomeDetail": f"Frontier {outcome}",
            "survivalTick": survival_tick,
            "peakArmy": peak_army,
            "totalRecruits": total_recruits,
            "rivalRecruits": 140,
            "stoneMined": stone_mined,
            "ironMined": iron_mined,
            "wallSealTick": wall_seal_tick,
            "buildingsLost": buildings_lost,
            "rivalBuildingsLost": 18,
            "sharedWallAdopted": shared_wall_adopted,
            "teamReliefEvents": team_relief_events,
            "allyGiftEvents": ally_gift_events,
            "seats": [],
        },
    }


class BenchmarkSuiteTestBase(unittest.TestCase):
    def setUp(self):
        base = headless.scratch() if os.name == "nt" and Path("D:/").is_dir() else None
        temp = tempfile.TemporaryDirectory(prefix="bench-test-", dir=base)
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.root_patch = patch.object(headless, "ROOT", self.root)
        self.root_patch.start()
        self.addCleanup(self.root_patch.stop)
        if self.root.drive.upper() != "D:":
            self.d_patch = patch.object(headless, "on_d", side_effect=lambda p: Path(p).resolve())
            self.d_patch.start()
            self.addCleanup(self.d_patch.stop)


class CanonicalManifestAndHeaderTests(BenchmarkSuiteTestBase):
    def test_canonical_suite_covers_six_distinct_topologies_and_2v2_allies(self):
        self.assertEqual(len(bs.CANONICAL_SCENARIOS), 6)
        ids = [s.id for s in bs.CANONICAL_SCENARIOS]
        self.assertEqual(len(set(ids)), 6)
        topologies = {s.topology for s in bs.CANONICAL_SCENARIOS}
        self.assertEqual(len(topologies), 6)

        # Scenario 1: Crater Lake 1v1 baseline (Copper Rider vs Iron Warden, 30m peace)
        baseline = bs.CANONICAL_SCENARIOS[0]
        self.assertEqual(baseline.map_name, "Crater Lake")
        self.assertEqual(baseline.peace_minutes, 30)
        self.assertEqual([s.name for s in baseline.seats], ["The Copper Rider", "The Iron Warden"])

        # All 4 Frontier lords appear across the canonical suite.
        frontier_used = {seat.name for sc in bs.CANONICAL_SCENARIOS for seat in sc.seats if seat.kind == "frontier"}
        self.assertEqual(frontier_used, set(bs.FRONTIER_LORDS))

        # Includes classic Firefly rival scenario.
        classic_scenarios = [sc for sc in bs.CANONICAL_SCENARIOS if any(s.kind == "classic" for s in sc.seats)]
        self.assertGreaterEqual(len(classic_scenarios), 1)

        # Includes 2v2 allied skirmish with 2 Frontier allies on Team 1 vs 2 rivals on Team 2.
        allied = [sc for sc in bs.CANONICAL_SCENARIOS if sc.mode == "2v2"]
        self.assertEqual(len(allied), 1)
        team1_frontier = [s for s in allied[0].seats if s.team == 1 and s.kind == "frontier"]
        team2_rivals = [s for s in allied[0].seats if s.team == 2 and s.kind != "frontier"]
        self.assertEqual(len(team1_frontier), 2)
        self.assertEqual(len(team2_rivals), 2)
        self.assertIn("shared_distance", allied[0].team_rules)

    def test_parse_map_header_reads_valid_skirmish_and_rejects_corrupt(self):
        good = self.root / "Sample.map"
        good.write_bytes(make_map_bytes("Sample.map", map_type=1, max_players=6, balanced=1,
                                        keeps=((10, 20), (180, 170))))
        info = bs.parse_map_header(good)
        self.assertEqual(info.map_type, 1)
        self.assertEqual(info.max_players, 6)
        self.assertTrue(info.balanced)
        self.assertEqual(info.keep_locations[:2], ((10, 20), (180, 170)))

        bad_magic = self.root / "Bad.map"
        bad_magic.write_bytes(struct.pack("<8i", 99, 0, 0, 0, 0, 0, 0, 0))
        with self.assertRaisesRegex(ValueError, "magic"):
            bs.parse_map_header(bad_magic)

        truncated = self.root / "Short.map"
        truncated.write_bytes(b"\xfe\xff\xff\xff")
        with self.assertRaisesRegex(ValueError, "truncated"):
            bs.parse_map_header(truncated)

    def test_validate_manifest_resolves_all_canonical_assets(self):
        game, profile, lords = make_fake_environment(self.root)
        resolved = bs.validate_manifest(bs.CANONICAL_SCENARIOS, game=game, profile=profile, lords_root=lords)
        self.assertEqual(len(resolved), 6)
        for item in resolved:
            self.assertTrue(item.map_path.is_file())
            self.assertEqual(item.map_header.map_type, 1)
            self.assertGreaterEqual(item.map_header.max_players, len(item.seats))
            for seat in item.seats:
                if seat.kind == "custom":
                    self.assertTrue(seat.profile_path.is_file())
                    self.assertTrue(seat.castle_path.is_file())
                    self.assertIn(seat.lord_type, range(30, 38))
                elif seat.kind == "classic":
                    self.assertEqual(seat.lord_type, 4)  # Saladin

    def test_validate_manifest_aggregates_missing_map_freebuild_capacity_and_lord_errors(self):
        game, profile, lords = make_fake_environment(self.root)
        maps_dir = game / (GAME_NAME + "_Data/StreamingAssets/Maps")
        # 1. Remove Crater Lake.map
        (maps_dir / "Crater Lake.map").unlink()
        # 2. Replace Wide_Open_Plain.map with a freebuild map (map_type=0)
        (maps_dir / "Wide_Open_Plain.map").write_bytes(make_map_bytes("Wide_Open_Plain.map", map_type=0, max_players=0))
        # 3. Replace MP-Two Falls.map with a 2-player map (insufficient for 2v2!)
        (maps_dir / "MP-Two Falls.map").write_bytes(make_map_bytes("MP-Two Falls.map", map_type=1, max_players=2))
        # 4. Remove The Sapper's castle .aivjson
        (lords / "Hard Lords/The Sapper/Breach Yard.aivjson").unlink()

        with self.assertRaises(bs.ManifestValidationError) as ctx:
            bs.validate_manifest(bs.CANONICAL_SCENARIOS, game=game, profile=profile, lords_root=lords)
        combined = "\n".join(ctx.exception.errors)
        self.assertIn("Crater Lake.map", combined)
        self.assertIn("not a skirmish map", combined)
        self.assertIn("supports 2 players", combined)
        self.assertIn("Breach Yard.aivjson", combined)

    def test_load_custom_manifest_and_filter_scenarios(self):
        manifest_file = self.root / "custom_manifest.json"
        manifest_file.write_text(json.dumps({
            "scenarios": [
                {
                    "id": "custom_duel",
                    "title": "Custom Duel",
                    "topology": "desert",
                    "map": "Crater Lake",
                    "peace_minutes": 5,
                    "ticks": 25000,
                    "seed": 42,
                    "seats": [
                        {"seat": 1, "team": 1, "kind": "frontier", "name": "The Salt Widow"},
                        {"seat": 2, "team": 2, "kind": "classic", "name": "Wolf"},
                    ],
                }
            ]
        }), encoding="utf-8")
        loaded = bs.load_manifest(manifest_file)
        self.assertEqual(len(loaded), 1)
        self.assertEqual(loaded[0].id, "custom_duel")
        self.assertEqual(loaded[0].mode, "1v1")

        # Filter comma-separated + repeated + case-insensitive
        filtered = bs.filter_scenarios(
            bs.CANONICAL_SCENARIOS,
            ["CRATER_LAKE_1V1,allied_2v2_skirmish", "crater_lake_1v1"],
        )
        self.assertEqual([s.id for s in filtered], ["crater_lake_1v1", "allied_2v2_skirmish"])

        with self.assertRaises(bs.ManifestValidationError):
            bs.filter_scenarios(bs.CANONICAL_SCENARIOS, ["nonexistent_scenario"])

        # Reject NaN in manifest JSON
        bad_manifest = self.root / "bad.json"
        bad_manifest.write_text('{"scenarios": [{"id": "x", "ticks": NaN}]}', encoding="utf-8")
        with self.assertRaises(bs.ManifestValidationError):
            bs.load_manifest(bad_manifest)


class DriveGuardrailAndSlotConcurrencyTests(BenchmarkSuiteTestBase):
    @unittest.skipUnless(os.name == "nt", "Windows drive-letter guardrails")
    def test_work_dir_rejects_non_d_drives_bare_root_and_protected_overlaps(self):
        for bad in (Path("C:/temp/bench"), Path("F:/SteamLibrary/bench"), Path("D:/")):
            with self.subTest(bad=bad), self.assertRaises(bs.DriveGuardrailError):
                bs.validate_work_dir(bad)

        game_on_d = self.root / "GameDir"
        profile_on_d = self.root / "ProfileDir"
        game_on_d.mkdir()
        profile_on_d.mkdir()
        with self.assertRaises(bs.DriveGuardrailError):
            bs.validate_work_dir(game_on_d / "sub", game=game_on_d)
        with self.assertRaises(bs.DriveGuardrailError):
            bs.validate_work_dir(profile_on_d, profile=profile_on_d)

        clean = bs.validate_work_dir(self.root / "valid-work", game=game_on_d, profile=profile_on_d)
        self.assertEqual(clean, (self.root / "valid-work").resolve())

    def test_slot_concurrency_caps_and_ram_floor(self):
        gib = 1024 ** 3
        floor = headless.RAM_FLOOR  # 2.5 GiB

        # Hard bounds validation
        for invalid in (0, -2, 5, 99, True, False):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                bs.compute_slot_plan(invalid, 16 * gib, 6)

        # Below 2.5 GiB floor fails fast during live runs
        with self.assertRaises(bs.InsufficientMemoryError):
            bs.compute_slot_plan(None, floor - 1, 6, enforce_ram_floor=True)

        # Dry-run mode reports insufficient RAM without raising
        dry_low = bs.compute_slot_plan(None, floor - 1, 6, enforce_ram_floor=False)
        self.assertFalse(dry_low.sufficient_ram)
        self.assertEqual(dry_low.effective, 0)

        # Adaptive scaling: 2.5 GiB -> 1, 5.5 GiB -> 2, 8.0 GiB -> 3, 20 GiB -> capped at 4
        self.assertEqual(bs.compute_slot_plan(None, floor, 6).effective, 1)
        self.assertEqual(bs.compute_slot_plan(None, int(5.5 * gib), 6).effective, 2)
        self.assertEqual(bs.compute_slot_plan(None, int(8.0 * gib), 6).effective, 3)
        self.assertEqual(bs.compute_slot_plan(None, 20 * gib, 6).effective, 4)

        # Explicit --slots is clamped by RAM cap and scenario count
        self.assertEqual(bs.compute_slot_plan(4, int(5.5 * gib), 6).effective, 2)
        self.assertEqual(bs.compute_slot_plan(4, 20 * gib, 2).effective, 2)
        self.assertEqual(bs.compute_slot_plan(2, 20 * gib, 6).effective, 2)


class HostAuditTests(BenchmarkSuiteTestBase):
    def test_host_audit_detects_install_locallow_hkcu_and_residual_process_mutations(self):
        install_dir = self.root / "install"
        local_low_dir = self.root / "locallow"
        captain_dir = self.root / "captain"
        for d in (install_dir, local_low_dir, captain_dir):
            d.mkdir()
        (install_dir / "game.dll").write_bytes(b"v1")
        (local_low_dir / "settings.cfg").write_text("ok", encoding="utf-8")
        (captain_dir / "frontier-teams.ini").write_text("default=local", encoding="utf-8")

        hkcu_state = {"": {"Width": (4, "1920")}}
        proc_state = [(100, "Captain.exe")]  # pre-existing process

        auditor = bs.HostAuditor(
            install_root=install_dir,
            local_low_root=local_low_dir,
            captain_root=captain_dir,
            hkcu_snapshot_fn=lambda _sub: {k: dict(v) for k, v in hkcu_state.items()},
            process_snapshot_fn=lambda: tuple(proc_state),
        )

        before = auditor.capture()
        after_clean = auditor.capture()
        clean_report = auditor.compare(before, after_clean)
        self.assertTrue(clean_report["passed"])
        self.assertEqual(clean_report["processes"]["preExistingCount"], 1)
        self.assertEqual(clean_report["processes"]["residualCount"], 0)

        # Mutate every audited surface
        (install_dir / "injected.tmp").write_bytes(b"oops")
        (local_low_dir / "settings.cfg").write_text("mutated-content", encoding="utf-8")
        hkcu_state[""]["Width"] = (4, "1280")
        hkcu_state["NewSubkey"] = {"Flag": (4, "1")}
        proc_state.append((202, "BenchmarkMatch.exe"))

        after_dirty = auditor.capture()
        dirty_report = auditor.compare(before, after_dirty)
        self.assertFalse(dirty_report["passed"])
        self.assertFalse(dirty_report["gameInstall"]["clean"])
        self.assertIn("injected.tmp", dirty_report["gameInstall"]["added"])
        self.assertFalse(dirty_report["localLow"]["clean"])
        self.assertIn("settings.cfg", dirty_report["localLow"]["modified"])
        self.assertFalse(dirty_report["hkcu"]["clean"])
        self.assertIn("Width", dirty_report["hkcu"]["modified"])
        self.assertIn("NewSubkey", dirty_report["hkcu"]["added"])
        self.assertFalse(dirty_report["processes"]["clean"])
        self.assertEqual(dirty_report["processes"]["residual"], [{"pid": 202, "name": "BenchmarkMatch.exe"}])

    def test_host_audit_allows_only_published_replay_paths_in_captain_dir(self):
        captain_dir = self.root / "captain"
        replays_dir = captain_dir / "Replays"
        replays_dir.mkdir(parents=True)
        (captain_dir / "frontier-teams.ini").write_text("default=local", encoding="utf-8")

        auditor = bs.HostAuditor(
            install_root=self.root / "missing_install",
            local_low_root=self.root / "missing_ll",
            captain_root=captain_dir,
            hkcu_snapshot_fn=lambda _sub: {},
            process_snapshot_fn=lambda: (),
        )
        before = auditor.capture()
        published = replays_dir / "2026-12-13_benchmark_crater.html"
        published.write_text("<html></html>", encoding="utf-8")
        after = auditor.capture()

        # Allowed when declared as published replay
        ok = auditor.compare(before, after, published_replay_paths=[published])
        self.assertTrue(ok["passed"])
        self.assertTrue(ok["crusaderCaptain"]["clean"])

        # Flagged if another file inside CrusaderCaptain changes unexpectedly
        (captain_dir / "frontier-teams.ini").write_text("default=both", encoding="utf-8")
        after_tampered = auditor.capture()
        tampered = auditor.compare(before, after_tampered, published_replay_paths=[published])
        self.assertFalse(tampered["passed"])
        self.assertIn("frontier-teams.ini", tampered["crusaderCaptain"]["modified"])


class WorkerExecutionAndOrchestrationTests(BenchmarkSuiteTestBase):
    def _clean_auditor(self, game: Path, profile: Path) -> bs.HostAuditor:
        return bs.HostAuditor(
            install_root=game,
            local_low_root=profile.parent.parent,
            captain_root=self.root / "empty-captain",
            hkcu_snapshot_fn=lambda _sub: {},
            process_snapshot_fn=lambda: (),
        )

    def test_parallel_mocked_execution_partial_failure_and_scorecards(self):
        game, profile, lords = make_fake_environment(self.root)
        work_dir = self.root / "suite-run"
        active_lock = threading.Lock()
        active_now = 0
        max_concurrent = 0
        compile_calls: list[bool] = []

        def fake_compile(data_dir, stage, *, slot, lockstep=False):
            compile_calls.append(lockstep)
            exe = stage / "BenchmarkMatch.exe"
            exe.write_bytes(b"exe")
            return exe

        def fake_worker(resolved, *, work_root, data_dir, runner_exe, lockstep, record_replay, timeout):
            nonlocal active_now, max_concurrent
            with active_lock:
                active_now += 1
                max_concurrent = max(max_concurrent, active_now)
            try:
                time.sleep(0.05)
                sc_dir = work_root / "scenarios" / resolved.spec.id
                sc_dir.mkdir(parents=True, exist_ok=True)
                log_path = sc_dir / "runner.log"
                log_path.write_text(f"ran {resolved.spec.id} lockstep={lockstep}\n", encoding="utf-8")
                report_path = sc_dir / "report.json"

                if resolved.spec.id == "open_desert_rush_1v1":
                    return 3, report_path, log_path, 0.12
                if resolved.spec.id == "river_crossing_1v1":
                    raise subprocess.TimeoutExpired(cmd=["BenchmarkMatch.exe"], timeout=timeout)

                is_2v2 = resolved.spec.mode == "2v2"
                payload = make_benchmark_report(
                    resolved.spec.id,
                    outcome="victory" if resolved.spec.id != "crater_lake_1v1" else "unresolved",
                    survival_tick=160000 if resolved.spec.id == "crater_lake_1v1" else 92000,
                    peak_army=110 if is_2v2 else 80,
                    total_recruits=250 if is_2v2 else 180,
                    stone_mined=500,
                    iron_mined=300,
                    wall_seal_tick=31000,
                    buildings_lost=2,
                    shared_wall_adopted=is_2v2,
                    team_relief_events=3 if is_2v2 else 0,
                    ally_gift_events=2 if is_2v2 else 0,
                    map_name=resolved.map_path.stem,
                )
                report_path.write_text(json.dumps(payload), encoding="utf-8")
                return 0, report_path, log_path, 0.25
            finally:
                with active_lock:
                    active_now -= 1

        summary = bs.run_suite(
            requested_slots=4,
            work_dir=work_dir,
            game=game,
            profile=profile,
            lords_root=lords,
            lockstep=True,
            available_ram_fn=lambda: 16 * 1024 ** 3,
            verify_engine_fn=lambda g: g / (GAME_NAME + "_Data"),
            compiler_fn=fake_compile,
            worker_runner_fn=fake_worker,
            auditor=self._clean_auditor(game, profile),
        )

        # Concurrency + lockstep forwarded
        self.assertEqual(compile_calls, [True])
        self.assertGreaterEqual(max_concurrent, 2)
        self.assertLessEqual(max_concurrent, 4)

        # Partial failures isolated without aborting sibling scenarios
        self.assertFalse(summary["passed"])
        agg = summary["aggregate"]
        self.assertEqual(agg["totalScenarios"], 6)
        self.assertEqual(agg["completedScenarios"], 4)
        self.assertEqual(agg["failedScenarios"], 2)
        self.assertEqual(agg["victories"], 3)
        self.assertEqual(agg["unresolved"], 1)
        self.assertEqual(agg["winRate"], 0.75)
        self.assertTrue(summary["hostAudit"]["passed"])

        # Both output files written on D:
        summary_file = work_dir / "suite-summary.json"
        report_md = work_dir / "SuiteReport.md"
        self.assertTrue(summary_file.is_file())
        self.assertTrue(report_md.is_file())
        parsed_disk = json.loads(summary_file.read_text(encoding="utf-8"))
        self.assertEqual(parsed_disk["aggregate"]["completedScenarios"], 4)
        md_text = report_md.read_text(encoding="utf-8")
        self.assertIn("2v2 Allied Coordination Checks", md_text)
        self.assertIn("Scenario Failures", md_text)
        self.assertIn("open_desert_rush_1v1", md_text)
        self.assertIn("timed out", md_text)

    def test_dry_run_skips_compilation_and_execution_and_writes_plan(self):
        game, profile, lords = make_fake_environment(self.root)
        work_dir = self.root / "dry-run-out"
        called = False

        def fail_if_called(*_a, **_kw):
            nonlocal called
            called = True
            raise AssertionError("Compiler/worker must not run in --dry-run mode")

        summary = bs.run_suite(
            work_dir=work_dir,
            game=game,
            profile=profile,
            lords_root=lords,
            dry_run=True,
            available_ram_fn=lambda: 12 * 1024 ** 3,
            compiler_fn=fail_if_called,
            worker_runner_fn=fail_if_called,
            auditor=self._clean_auditor(game, profile),
        )
        self.assertFalse(called)
        self.assertTrue(summary["passed"])
        self.assertTrue(summary["dryRun"])
        self.assertEqual(summary["aggregate"]["dryRunScenarios"], 6)
        self.assertTrue((work_dir / "suite-summary.json").is_file())
        self.assertTrue((work_dir / "SuiteReport.md").is_file())

    def test_publish_replays_writes_theater_compatible_html_atomically(self):
        game, profile, lords = make_fake_environment(self.root)
        work_dir = self.root / "publish-work"
        pub_dir = self.root / "captain/Replays"

        def fake_compile(_data, stage, *, slot, lockstep=False):
            exe = stage / "BenchmarkMatch.exe"
            exe.write_bytes(b"exe")
            return exe

        def fake_worker(resolved, *, work_root, data_dir, runner_exe, lockstep, record_replay, timeout):
            self.assertTrue(record_replay)
            sc_dir = work_root / "scenarios" / resolved.spec.id
            sc_dir.mkdir(parents=True, exist_ok=True)
            log_path = sc_dir / "runner.log"
            log_path.write_text("ok\n", encoding="utf-8")
            report_path = sc_dir / "report.json"
            payload = make_benchmark_report(resolved.spec.id, map_name=resolved.map_path.stem)
            payload["events"] = [{"tick": 100, "message": "</script><script>alert(1)</script>"}]
            report_path.write_text(json.dumps(payload), encoding="utf-8")
            return 0, report_path, log_path, 0.2

        auditor = bs.HostAuditor(
            install_root=game,
            local_low_root=profile.parent.parent,
            captain_root=self.root / "captain",
            hkcu_snapshot_fn=lambda _sub: {},
            process_snapshot_fn=lambda: (),
        )
        summary = bs.run_suite(
            scenario_filters=["crater_lake_1v1"],
            work_dir=work_dir,
            game=game,
            profile=profile,
            lords_root=lords,
            publish_replays=True,
            publish_replays_dir=pub_dir,
            available_ram_fn=lambda: 10 * 1024 ** 3,
            verify_engine_fn=lambda g: g / (GAME_NAME + "_Data"),
            compiler_fn=fake_compile,
            worker_runner_fn=fake_worker,
            auditor=auditor,
        )
        self.assertTrue(summary["passed"])
        self.assertTrue(summary["hostAudit"]["passed"])
        pub_path = Path(summary["scenarios"][0]["publishedReplayPath"])
        self.assertTrue(pub_path.is_file())
        self.assertEqual(list(pub_dir.glob("*.pending")), [])
        html_text = pub_path.read_text(encoding="utf-8")
        self.assertNotIn("</script><script>", html_text)
        self.assertIn("\\u003c/script>", html_text)

        # Verify ModLoader Replay Theater can scan and render the published replay cleanly.
        import replays as theater
        lib = theater.ReplayLibrary(live_dir=pub_dir, battles_dir=self.root / "empty-battles")
        scan = lib.scan()
        self.assertEqual(len(scan["replays"]), 1)
        rendered = lib.render_replay(scan["replays"][0]["id"])
        self.assertIn(b"Crater Lake", rendered)

    def test_run_scenario_worker_configures_isolated_slot_and_request(self):
        game, profile, lords = make_fake_environment(self.root)
        resolved = bs.validate_manifest(
            bs.filter_scenarios(bs.CANONICAL_SCENARIOS, ["allied_2v2_skirmish"]),
            game=game, profile=profile, lords_root=lords,
        )[0]
        captured = {}

        def fake_slot_run(slot, command, *, timeout, cwd=None, stdout=None, stderr=None):
            captured["env"] = dict(slot.env)
            captured["command"] = list(command)
            captured["cwd"] = cwd
            captured["timeout"] = timeout
            req = json.loads(Path(command[2]).read_text(encoding="utf-8"))
            captured["request"] = req
            return subprocess.CompletedProcess(command, 0)

        with patch.object(headless.Slot, "run", fake_slot_run):
            code, report_path, log_path, _elapsed = bs.run_scenario_worker(
                resolved,
                work_root=self.root / "worker-root",
                data_dir=game / (GAME_NAME + "_Data"),
                runner_exe=self.root / "BenchmarkMatch.exe",
                lockstep=True,
                record_replay=False,
                timeout=300,
            )
        self.assertEqual(code, 0)
        self.assertEqual(captured["env"]["FRONTIER_REPLAY_DIR"], "off")
        self.assertEqual(captured["env"]["FRONTIER_TEAM_RULES"], "default=local\nshared_distance=80")
        self.assertEqual(captured["env"]["CRUSADER_CONSOLE_UTF8"], "1")
        self.assertEqual(captured["request"]["scenarioId"], "allied_2v2_skirmish")
        self.assertTrue(captured["request"]["lockstep"])
        self.assertEqual(len(captured["request"]["seats"]), 4)
        self.assertEqual(Path(captured["request"]["reportPath"]), report_path)
        self.assertTrue(log_path.is_file())

    def test_cli_exit_codes_for_validation_error_and_clean_dry_run(self):
        game, profile, lords = make_fake_environment(self.root)
        with contextlib.redirect_stderr(io.StringIO()), \
                patch.object(bs, "default_profile", return_value=profile):
            # Non-existent scenario -> exit 2
            rc_bad = bs.main(["--game", str(game), "--scenarios", "no_such_case", "--dry-run"])
            self.assertEqual(rc_bad, 2)

        with contextlib.redirect_stdout(io.StringIO()) as out, \
                patch.object(bs, "default_profile", return_value=profile), \
                patch.object(bs, "ROOT", self.root), \
                patch.object(bs.HostAuditor, "capture", return_value=bs.HostAuditSnapshot("t", {}, {}, {}, {}, ())), \
                patch.object(headless, "available_bytes", return_value=12 * 1024 ** 3):
            rc_ok = bs.main(["--game", str(game), "--work-dir", str(self.root / "cli-dry"), "--dry-run"])
            self.assertEqual(rc_ok, 0)
            self.assertIn("PASS", out.getvalue())

        # Dirty post-audit during dry-run must fail with exit code 1 and report mutated paths
        snaps = [
            bs.HostAuditSnapshot("t1", {}, {}, {}, {"": {"W": (4, "1920")}}, ()),
            bs.HostAuditSnapshot("t2", {}, {}, {}, {"": {"W": (4, "1280")}}, ((777, "BenchmarkMatch.exe"),)),
        ]
        with contextlib.redirect_stdout(io.StringIO()) as out_dirty, \
                patch.object(bs, "default_profile", return_value=profile), \
                patch.object(bs, "ROOT", self.root), \
                patch.object(bs.HostAuditor, "capture", side_effect=snaps), \
                patch.object(headless, "available_bytes", return_value=12 * 1024 ** 3):
            rc_dirty = bs.main(["--game", str(game), "--work-dir", str(self.root / "cli-dirty"), "--dry-run"])
            self.assertEqual(rc_dirty, 1)
            self.assertIn("FAIL", out_dirty.getvalue())
            self.assertIn("BenchmarkMatch.exe", out_dirty.getvalue())
            self.assertIn("`W`", out_dirty.getvalue())

    def test_run_suite_compare_flag_writes_ab_diff_to_json_and_markdown(self):
        game, profile, lords = make_fake_environment(self.root)
        baseline_file = self.root / "prior-suite-summary.json"
        baseline_summary = {
            "schemaVersion": 1,
            "generatedAt": "2026-12-12T00:00:00+00:00",
            "aggregate": {
                "victories": 0, "defeats": 1, "unresolved": 0, "winRate": 0.0,
                "avgSurvivalTick": 100000.0, "avgPeakArmy": 55.0,
                "totalRecruits": 120, "totalStoneMined": 250, "totalIronMined": 180,
                "totalBuildingsLost": 18, "suiteWallClockSeconds": 40.0,
            },
            "scenarios": [
                {
                    "id": "crater_lake_1v1",
                    "status": "completed",
                    "metrics": bs.extract_scenario_metrics(
                        make_benchmark_report("crater_lake_1v1", outcome="defeat", survival_tick=100000,
                                              peak_army=55, total_recruits=120, stone_mined=250,
                                              iron_mined=180, wall_seal_tick=45000, buildings_lost=18),
                        wall_clock_seconds=40.0,
                    ),
                }
            ],
        }
        baseline_file.write_text(json.dumps(baseline_summary), encoding="utf-8")

        work_dir = self.root / "compare-run"
        def fake_compile(_data, stage, *, slot, lockstep=False):
            exe = stage / "BenchmarkMatch.exe"
            exe.write_bytes(b"exe")
            return exe

        def fake_worker(resolved, *, work_root, data_dir, runner_exe, lockstep, record_replay, timeout):
            sc_dir = work_root / "scenarios" / resolved.spec.id
            sc_dir.mkdir(parents=True, exist_ok=True)
            log_path = sc_dir / "runner.log"
            log_path.write_text("ok\n", encoding="utf-8")
            report_path = sc_dir / "report.json"
            report_path.write_text(json.dumps(make_benchmark_report(
                "crater_lake_1v1", outcome="victory", survival_tick=125000,
                peak_army=90, total_recruits=200, stone_mined=420,
                iron_mined=310, wall_seal_tick=36000, buildings_lost=4,
            )), encoding="utf-8")
            return 0, report_path, log_path, 35.0

        summary = bs.run_suite(
            scenario_filters=["crater_lake_1v1"],
            work_dir=work_dir,
            game=game,
            profile=profile,
            lords_root=lords,
            compare_path=baseline_file,
            available_ram_fn=lambda: 10 * 1024 ** 3,
            verify_engine_fn=lambda g: g / (GAME_NAME + "_Data"),
            compiler_fn=fake_compile,
            worker_runner_fn=fake_worker,
            auditor=self._clean_auditor(game, profile),
        )
        self.assertTrue(summary["passed"])
        self.assertEqual(summary["comparison"]["improved"], 1)
        self.assertEqual(summary["comparison"]["scenarios"][0]["deltas"]["wallSealTick"], -9000)
        md_text = (work_dir / "SuiteReport.md").read_text(encoding="utf-8")
        self.assertIn("Baseline Comparison", md_text)
        self.assertIn("-9000", md_text)


class ScorecardAndComparisonTests(BenchmarkSuiteTestBase):
    def test_extract_metrics_supports_legacy_captain_report_fallback(self):
        legacy = {
            "schemaVersion": 3,
            "map": "Crater Lake",
            "tick": 139750,
            "outcome": "The Copper Rider defeated",
            "peakArmy": 44,
            "captainRecruited": 64,
            "wardenRecruited": 120,
            "captainBuildingsLost": 15,
            "wardenBuildingsLost": 2,
            "ironProduced": 215,
            "economy": {"samples": [{"tick": 139750, "counters": {"stoneProduced": 380, "ironProduced": 215}}]},
            "castleLayerChanges": [
                {"tick": 18000, "tier": 1, "gap": True},
                {"tick": 41400, "tier": 1, "gap": False},
                {"tick": 60000, "tier": 2, "gap": False},
            ],
        }
        metrics = bs.extract_scenario_metrics(legacy, wall_clock_seconds=42.5)
        self.assertEqual(metrics["outcome"], "defeat")
        self.assertEqual(metrics["survivalTick"], 139750)
        self.assertEqual(metrics["peakArmy"], 44)
        self.assertEqual(metrics["totalRecruits"], 64)
        self.assertEqual(metrics["stoneMined"], 380)
        self.assertEqual(metrics["ironMined"], 215)
        self.assertEqual(metrics["wallSealTick"], 41400)
        self.assertEqual(metrics["buildingsLost"], 15)
        self.assertEqual(metrics["wallClockSeconds"], 42.5)

    def test_compare_suite_summaries_computes_exact_ab_deltas_and_verdicts(self):
        audit_ok = {
            "passed": True,
            "gameInstall": {"clean": True, "changeCount": 0},
            "localLow": {"clean": True, "changeCount": 0},
            "crusaderCaptain": {"clean": True, "changeCount": 0},
            "hkcu": {"clean": True, "changeCount": 0},
            "processes": {"clean": True, "residualCount": 0, "residual": []},
        }
        slot_plan = bs.compute_slot_plan(4, 16 * 1024 ** 3, 4)

        baseline = bs.aggregate_suite_summary(
            scenario_results=[
                {"id": "s_improve", "mode": "1v1", "topology": "lake", "map": "Crater Lake", "peaceMinutes": 30,
                 "status": "completed", "metrics": bs.extract_scenario_metrics(
                     make_benchmark_report("s_improve", outcome="defeat", survival_tick=110000, peak_army=50,
                                           total_recruits=100, stone_mined=200, iron_mined=100,
                                           wall_seal_tick=None, buildings_lost=25),
                     wall_clock_seconds=60.0)},
                {"id": "s_regress", "mode": "1v1", "topology": "desert", "map": "Wide_Open_Plain", "peaceMinutes": 0,
                 "status": "completed", "metrics": bs.extract_scenario_metrics(
                     make_benchmark_report("s_regress", outcome="victory", survival_tick=60000, peak_army=90,
                                           total_recruits=180, stone_mined=300, iron_mined=250,
                                           wall_seal_tick=20000, buildings_lost=1),
                     wall_clock_seconds=40.0)},
                {"id": "s_same", "mode": "1v1", "topology": "river", "map": "The Ford Across the River", "peaceMinutes": 15,
                 "status": "completed", "metrics": bs.extract_scenario_metrics(
                     make_benchmark_report("s_same", outcome="unresolved", survival_tick=130000, peak_army=70,
                                           total_recruits=150, stone_mined=350, iron_mined=200,
                                           wall_seal_tick=35000, buildings_lost=5),
                     wall_clock_seconds=50.0)},
                {"id": "s_removed", "mode": "1v1", "topology": "ridge", "map": "Bow Ridge", "peaceMinutes": 15,
                 "status": "completed", "metrics": bs.extract_scenario_metrics(
                     make_benchmark_report("s_removed", outcome="victory"), wall_clock_seconds=30.0)},
            ],
            slot_plan=slot_plan,
            work_dir=self.root / "base",
            game=self.root / "game",
            lockstep=True,
            dry_run=False,
            publish_replays=False,
            suite_wall_clock_seconds=90.0,
            host_audit=audit_ok,
        )

        current = bs.aggregate_suite_summary(
            scenario_results=[
                {"id": "s_improve", "mode": "1v1", "topology": "lake", "map": "Crater Lake", "peaceMinutes": 30,
                 "status": "completed", "metrics": bs.extract_scenario_metrics(
                     make_benchmark_report("s_improve", outcome="victory", survival_tick=135000, peak_army=95,
                                           total_recruits=220, stone_mined=450, iron_mined=320,
                                           wall_seal_tick=38000, buildings_lost=3),
                     wall_clock_seconds=55.0)},
                {"id": "s_regress", "mode": "1v1", "topology": "desert", "map": "Wide_Open_Plain", "peaceMinutes": 0,
                 "status": "completed", "metrics": bs.extract_scenario_metrics(
                     make_benchmark_report("s_regress", outcome="defeat", survival_tick=45000, peak_army=40,
                                           total_recruits=80, stone_mined=120, iron_mined=90,
                                           wall_seal_tick=None, buildings_lost=20),
                     wall_clock_seconds=45.0)},
                {"id": "s_same", "mode": "1v1", "topology": "river", "map": "The Ford Across the River", "peaceMinutes": 15,
                 "status": "completed", "metrics": bs.extract_scenario_metrics(
                     make_benchmark_report("s_same", outcome="unresolved", survival_tick=130000, peak_army=70,
                                           total_recruits=150, stone_mined=350, iron_mined=200,
                                           wall_seal_tick=35000, buildings_lost=5),
                     wall_clock_seconds=50.0)},
                {"id": "s_added", "mode": "2v2", "topology": "allied-2v2", "map": "MP-Two Falls", "peaceMinutes": 15,
                 "status": "completed", "metrics": bs.extract_scenario_metrics(
                     make_benchmark_report("s_added", outcome="victory", shared_wall_adopted=True, team_relief_events=2),
                     wall_clock_seconds=65.0)},
            ],
            slot_plan=slot_plan,
            work_dir=self.root / "cur",
            game=self.root / "game",
            lockstep=True,
            dry_run=False,
            publish_replays=False,
            suite_wall_clock_seconds=80.0,
            host_audit=audit_ok,
        )

        diff = bs.compare_suite_summaries(current, baseline, baseline_label="prior.json")
        self.assertEqual(diff["matchedScenarios"], 3)
        self.assertEqual(diff["improved"], 1)
        self.assertEqual(diff["regressed"], 1)
        self.assertEqual(diff["unchanged"], 1)
        by_id = {d["id"]: d for d in diff["scenarios"]}

        self.assertEqual(by_id["s_improve"]["verdict"], "improved")
        self.assertEqual(by_id["s_improve"]["deltas"]["survivalTick"], 25000)
        self.assertEqual(by_id["s_improve"]["deltas"]["peakArmy"], 45)
        self.assertEqual(by_id["s_improve"]["deltas"]["totalRecruits"], 120)
        self.assertEqual(by_id["s_improve"]["deltas"]["stoneMined"], 250)
        self.assertEqual(by_id["s_improve"]["deltas"]["ironMined"], 220)
        self.assertEqual(by_id["s_improve"]["deltas"]["buildingsLost"], -22)
        self.assertEqual(by_id["s_improve"]["deltas"]["wallClockSeconds"], -5.0)
        self.assertIsNone(by_id["s_improve"]["deltas"]["wallSealTick"])

        self.assertEqual(by_id["s_regress"]["verdict"], "regressed")
        self.assertEqual(by_id["s_regress"]["deltas"]["buildingsLost"], 19)
        self.assertEqual(by_id["s_same"]["verdict"], "unchanged")
        self.assertEqual(by_id["s_added"]["status"], "added")
        self.assertEqual(by_id["s_removed"]["status"], "removed")

        # Markdown renders A/B comparison table cleanly
        with_cmp = dict(current, comparison=diff)
        md = bs.render_suite_report_markdown(with_cmp)
        self.assertIn("## Baseline Comparison (`prior.json`)", md)
        self.assertIn("defeat -> victory", md)
        self.assertIn("+25000", md)
        self.assertIn("-22", md)

    def test_load_baseline_summary_rejects_corrupt_or_nan_json(self):
        bad = self.root / "nan-baseline.json"
        bad.write_text('{"scenarios": [{"id": "x", "metrics": {"wallClockSeconds": NaN}}]}', encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "non-finite"):
            bs.load_baseline_summary(bad)

        missing_key = self.root / "empty.json"
        missing_key.write_text('{"version": 1}', encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "scenarios"):
            bs.load_baseline_summary(missing_key)


class OfflineCSharpCompilationTests(BenchmarkSuiteTestBase):
    @unittest.skipUnless(os.name == "nt", "Windows .NET Framework compiler required")
    def test_benchmark_match_cs_compiles_offline_with_and_without_lockstep(self):
        fw = framework_dir()
        game = find_game()
        data = game / (GAME_NAME + "_Data") if game else None
        if not (fw / "csc.exe").is_file() or data is None or not all(
            (data / "Managed" / f"{n}.dll").is_file() for n in MANAGED
        ):
            self.skipTest("Installed DE managed assemblies or csc.exe unavailable on this host")

        for lockstep in (False, True):
            with self.subTest(lockstep=lockstep), headless.temporary_slot() as slot:
                exe = bs.compile_benchmark_runner(data, slot.work, slot=slot, lockstep=lockstep)
                self.assertTrue(exe.is_file())
                self.assertGreater(exe.stat().st_size, 0)


if __name__ == "__main__":
    unittest.main()
