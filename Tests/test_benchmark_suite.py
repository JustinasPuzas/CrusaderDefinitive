"""Offline unit tests for Tools/benchmark_suite.py and Tools/BenchmarkMatch.cs.

No live native game process or device reservation is used.
"""
from __future__ import annotations

from concurrent.futures import ThreadPoolExecutor
import contextlib
import hashlib
import io
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import tarfile
import tempfile
import threading
import time
import unittest
from unittest.mock import MagicMock, patch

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
    valid_castle = json.dumps({
        "pauseDelayAmount": 30,
        "frames": [{"itemType": 61, "tilePositionOfsets": [5643], "shouldPause": False}],
        "miscItems": [{"itemType": 9020, "positionOfset": 3546, "number": 0}],
    })
    for name, castle in frontier_lords:
        folder = lords / name
        folder.mkdir(parents=True, exist_ok=True)
        (folder / f"{name}.lordjson").write_text(json.dumps({"lord": {"name": name}}), encoding="utf-8")
        (folder / f"{castle}.aivjson").write_text(valid_castle, encoding="utf-8")

    hard_lords = [
        ("The Iron Warden", "Iron Gate"),
        ("The Kestrel", "Falcon Roost"),
        ("The Sapper", "Breach Yard"),
    ]
    for name, castle in hard_lords:
        folder = lords / "Hard Lords" / name
        folder.mkdir(parents=True, exist_ok=True)
        (folder / f"{name}.lordjson").write_text(json.dumps({"lord": {"name": name}}), encoding="utf-8")
        (folder / f"{castle}.aivjson").write_text(valid_castle, encoding="utf-8")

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
    seed: int = 1234,
    match_id: str = "abc123def4567890",
    seed_verified: bool = True,
) -> dict:
    return {
        "schemaVersion": 3,
        "matchId": match_id,
        "clock": "steps",
        "nativeTick": survival_tick,
        "map": map_name,
        "seed": seed,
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
            "seed": seed,
            "seedVerified": seed_verified,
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

    def test_preflight_rejects_corrupt_castle_out_of_range_team_and_duplicate_custom_slot(self):
        game, profile, lords = make_fake_environment(self.root)
        # 1. Corrupt .aivjson (invalid JSON) fails preflight before launch
        castle_file = lords / "Hard Lords/The Iron Warden/Iron Gate.aivjson"
        castle_file.write_text("{corrupt json", encoding="utf-8")
        with self.assertRaises(bs.ManifestValidationError) as ctx:
            bs.validate_manifest(
                bs.filter_scenarios(bs.CANONICAL_SCENARIOS, ["crater_lake_1v1"]),
                game=game, profile=profile, lords_root=lords,
            )
        self.assertIn("Iron Gate.aivjson", "\n".join(ctx.exception.errors))

        # 2. Valid JSON but wrong AIVLoader.SaveData shape (missing frames list / wrong field type)
        castle_file.write_text(json.dumps({"tiles": []}), encoding="utf-8")
        with self.assertRaises(bs.ManifestValidationError) as ctx2:
            bs.validate_manifest(
                bs.filter_scenarios(bs.CANONICAL_SCENARIOS, ["crater_lake_1v1"]),
                game=game, profile=profile, lords_root=lords,
            )
        self.assertIn("frames", "\n".join(ctx2.exception.errors))

        castle_file.write_text(json.dumps({
            "pauseDelayAmount": 30,
            "frames": [{"itemType": "not-an-int"}],
            "miscItems": [],
        }), encoding="utf-8")
        with self.assertRaises(bs.ManifestValidationError) as ctx3:
            bs.validate_manifest(
                bs.filter_scenarios(bs.CANONICAL_SCENARIOS, ["crater_lake_1v1"]),
                game=game, profile=profile, lords_root=lords,
            )
        self.assertIn("itemType", "\n".join(ctx3.exception.errors))

        # Restore valid castle for team & slot checks
        castle_file.write_text(json.dumps({"pauseDelayAmount": 30, "frames": [], "miscItems": []}), encoding="utf-8")

        # 3. Out-of-range team IDs (9 and 0) fail preflight cleanly
        for bad_team in (0, 9):
            bad_team_spec = bs.ScenarioSpec(
                id="bad_team_case",
                title="Bad Team",
                topology="test",
                mode="1v1",
                map_name="Crater Lake",
                seats=(
                    bs.SeatSpec(seat=1, team=1, kind="frontier", name="The Copper Rider"),
                    bs.SeatSpec(seat=2, team=bad_team, kind="custom", name="The Iron Warden", castle_name="Iron Gate"),
                ),
                peace_minutes=10,
                ticks=10000,
            )
            with self.subTest(bad_team=bad_team), self.assertRaises(bs.ManifestValidationError) as tctx:
                bs.validate_manifest([bad_team_spec], game=game, profile=profile, lords_root=lords)
            self.assertIn("team must be in 1..8", "\n".join(tctx.exception.errors))

        # 4. Duplicate custom lord_type slot fails preflight
        dup_slot_spec = bs.ScenarioSpec(
            id="dup_slot_case",
            title="Dup Slot",
            topology="test",
            mode="2v2",
            map_name="MP-Two Falls",
            seats=(
                bs.SeatSpec(seat=1, team=1, kind="frontier", name="The Copper Rider"),
                bs.SeatSpec(seat=2, team=1, kind="frontier", name="The Bellfounder"),
                bs.SeatSpec(seat=3, team=2, kind="custom", name="The Iron Warden", castle_name="Iron Gate", lord_type=30),
                bs.SeatSpec(seat=4, team=2, kind="custom", name="The Kestrel", castle_name="Falcon Roost", lord_type=30),
            ),
            peace_minutes=10,
            ticks=10000,
        )
        with self.assertRaises(bs.ManifestValidationError) as dctx:
            bs.validate_manifest([dup_slot_spec], game=game, profile=profile, lords_root=lords)
        self.assertIn("duplicate custom lord_type", "\n".join(dctx.exception.errors))

    def test_manifest_rejects_traversal_and_reserved_scenario_ids(self):
        game, profile, lords = make_fake_environment(self.root)
        for bad_id in ("../escape", "sub/name", "sub\\name", "CON", "nul.txt", "a:b", " leading"):
            with self.subTest(bad_id=bad_id):
                manifest_file = self.root / f"bad_id_{abs(hash(bad_id))}.json"
                manifest_file.write_text(json.dumps({
                    "scenarios": [{
                        "id": bad_id,
                        "map": "Crater Lake",
                        "seats": [
                            {"seat": 1, "team": 1, "kind": "frontier", "name": "The Copper Rider"},
                            {"seat": 2, "team": 2, "kind": "classic", "name": "Saladin"},
                        ],
                    }]
                }), encoding="utf-8")
                with self.assertRaises(bs.ManifestValidationError):
                    bs.load_manifest(manifest_file)

                spec = bs.ScenarioSpec(
                    id=bad_id,
                    title="Bad",
                    topology="test",
                    mode="1v1",
                    map_name="Crater Lake",
                    seats=(
                        bs.SeatSpec(seat=1, team=1, kind="frontier", name="The Copper Rider"),
                        bs.SeatSpec(seat=2, team=2, kind="classic", name="Saladin", lord_type=4),
                    ),
                    peace_minutes=0,
                    ticks=1000,
                )
                with self.assertRaises(bs.ManifestValidationError):
                    bs.validate_manifest([spec], game=game, profile=profile, lords_root=lords)

    def test_windows_equivalent_case_only_and_trailing_dot_scenario_ids_rejected(self):
        game, profile, lords = make_fake_environment(self.root)
        # Trailing dot is stripped by Windows filesystem
        with self.assertRaises(ValueError):
            bs.validate_scenario_id("trial.")

        # Case-only variants ("Trial" vs "trial") collide on Windows directory names
        seats = (
            bs.SeatSpec(seat=1, team=1, kind="frontier", name="The Copper Rider"),
            bs.SeatSpec(seat=2, team=2, kind="classic", name="Saladin", lord_type=4),
        )
        s_upper = bs.ScenarioSpec(id="Trial", title="T1", topology="t", mode="1v1", map_name="Crater Lake",
                                  seats=seats, peace_minutes=0, ticks=1000)
        s_lower = bs.ScenarioSpec(id="trial", title="T2", topology="t", mode="1v1", map_name="Crater Lake",
                                  seats=seats, peace_minutes=0, ticks=1000)
        with self.assertRaises(bs.ManifestValidationError) as fctx:
            bs.filter_scenarios([s_upper, s_lower], None)
        self.assertIn("Windows-equivalent", "\n".join(fctx.exception.errors))

        with self.assertRaises(bs.ManifestValidationError) as vctx:
            bs.validate_manifest([s_upper, s_lower], game=game, profile=profile, lords_root=lords)
        self.assertIn("Windows-equivalent", "\n".join(vctx.exception.errors))

        dup_manifest = self.root / "case_dup_manifest.json"
        dup_manifest.write_text(json.dumps({
            "scenarios": [
                {
                    "id": "Trial", "map": "Crater Lake",
                    "seats": [
                        {"seat": 1, "team": 1, "kind": "frontier", "name": "The Copper Rider"},
                        {"seat": 2, "team": 2, "kind": "classic", "name": "Saladin"},
                    ],
                },
                {
                    "id": "trial", "map": "Crater Lake",
                    "seats": [
                        {"seat": 1, "team": 1, "kind": "frontier", "name": "The Copper Rider"},
                        {"seat": 2, "team": 2, "kind": "classic", "name": "Saladin"},
                    ],
                },
            ]
        }), encoding="utf-8")
        with self.assertRaises(bs.ManifestValidationError) as mctx:
            bs.load_manifest(dup_manifest)
        self.assertIn("Windows-equivalent", "\n".join(mctx.exception.errors))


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

    @unittest.skipUnless(os.name == "nt" and Path("D:/").is_dir(), "Windows D: extended prefix guardrails")
    def test_extended_prefix_paths_normalize_d_and_reject_non_d_or_unc(self):
        ext_work = Path("\\\\?\\" + str(self.root / "ext-work"))
        validated = bs.validate_work_dir(ext_work)
        self.assertEqual(validated, (self.root / "ext-work").resolve())
        self.assertFalse(str(validated).startswith("\\\\?\\"))

        ext_root = Path("\\\\?\\" + str(self.root))
        contained = bs.resolve_contained_path(ext_root, "scenarios", "crater_lake_1v1", require_d=True)
        self.assertEqual(contained, (self.root / "scenarios/crater_lake_1v1").resolve())
        self.assertFalse(str(contained).startswith("\\\\?\\"))

        for bad in (
            Path(r"\\?\C:\temp\bench"),
            Path(r"\\?\F:\SteamLibrary\bench"),
            Path(r"\\?\UNC\server\share\bench"),
            Path(r"\\?\unc\localhost\d$\CrusaderHeadless"),
            Path(r"\\?\D:"),
            Path(r"\\?\D:\\"),
        ):
            with self.subTest(bad=str(bad)), self.assertRaises(bs.DriveGuardrailError):
                bs.validate_work_dir(bad)

        for bad_base in (
            Path(r"\\?\C:\temp\bench"),
            Path(r"\\?\UNC\server\share\bench"),
            Path(r"\\?\D:"),
        ):
            with self.subTest(bad_base=str(bad_base)), self.assertRaises(bs.DriveGuardrailError):
                bs.resolve_contained_path(bad_base, "scenarios", "crater_lake_1v1", require_d=True)

    @unittest.skipUnless(os.name == "nt" and Path("D:/").is_dir(), "Windows D: work-dir path identity guardrails")
    def test_validate_work_dir_preserves_identity_and_rejects_extended_namespace_aliasing(self):
        protected_dir = self.root / "GameDir"
        protected_dir.mkdir()
        valid_dir = self.root / "ValidWork"
        valid_dir.mkdir()
        space_dir = Path("\\\\?\\" + str(self.root) + "\\GameDir ")
        dot_dir = Path("\\\\?\\" + str(self.root) + "\\GameDir.")
        os.mkdir(space_dir)
        os.mkdir(dot_dir)
        try:
            self.assertFalse(os.path.samefile(protected_dir, space_dir))
            self.assertFalse(os.path.samefile(protected_dir, dot_dir))

            # Trailing space/dot extended paths must never silently redirect to protected_dir.
            for bad_work in (
                space_dir,
                Path("\\\\?\\" + str(self.root) + "\\GameDir \\sub"),
                dot_dir,
                Path("\\\\?\\" + str(self.root) + "\\GameDir.\\sub"),
                Path(str(self.root) + "\\MissingWork "),
            ):
                with self.subTest(bad_work=str(bad_work)), self.assertRaises(bs.DriveGuardrailError):
                    bs.validate_work_dir(bad_work, game=protected_dir)

            # _assert_contained_path must also reject extended aliasing instead of stripping via abspath.
            with self.assertRaises(bs.DriveGuardrailError):
                bs._assert_contained_path(space_dir, self.root, label="report path", require_d=True)

            # Normal extended work_dir preserves exact samefile identity and detects extended protected overlap.
            ext_valid = Path("\\\\?\\" + str(valid_dir))
            ext_protected = Path("\\\\?\\" + str(protected_dir))
            validated = bs.validate_work_dir(ext_valid, game=ext_protected)
            self.assertEqual(validated, valid_dir.resolve())
            self.assertFalse(str(validated).startswith("\\\\?\\"))
            self.assertTrue(os.path.samefile(ext_valid, validated))

            with self.assertRaises(bs.DriveGuardrailError):
                bs.validate_work_dir(valid_dir, game=ext_valid)
        finally:
            for ext_path in (space_dir, dot_dir):
                if os.path.exists(ext_path):
                    os.rmdir(ext_path)

    def test_output_containment_and_protected_publish_replays_dir_guardrails(self):
        game, profile, lords = make_fake_environment(self.root)
        work_root = self.root / "contained-root"
        work_root.mkdir()

        # resolve_contained_path rejects traversal/separators/drive components
        for bad_part in ("..", ".", "a/b", "a\\b", "D:foo", ""):
            with self.subTest(bad_part=bad_part), self.assertRaises(bs.DriveGuardrailError):
                bs.resolve_contained_path(work_root, "scenarios", bad_part, require_d=True)

        # validate_publish_replays_dir rejects game install, profile, and LocalLow overlaps
        local_low = profile.parent.parent
        for bad_pub in (game, game / "Sub", profile, local_low, local_low / "Replays"):
            with self.subTest(bad_pub=bad_pub), self.assertRaises(bs.DriveGuardrailError):
                bs.validate_publish_replays_dir(bad_pub, game=game, profile=profile, local_low_root=local_low)

        # run_suite rejects protected --publish-replays-dir BEFORE pre-audit or any write
        capture_calls = 0

        class CountingAuditor(bs.HostAuditor):
            def capture(self):
                nonlocal capture_calls
                capture_calls += 1
                return super().capture()

        auditor = CountingAuditor(
            install_root=game,
            local_low_root=local_low,
            captain_root=self.root / "captain",
            hkcu_snapshot_fn=lambda _sub: {},
            process_snapshot_fn=lambda: (),
        )
        with self.assertRaises(bs.DriveGuardrailError):
            bs.run_suite(
                scenario_filters=["crater_lake_1v1"],
                work_dir=self.root / "work-protect",
                game=game,
                profile=profile,
                lords_root=lords,
                dry_run=True,
                publish_replays=True,
                publish_replays_dir=game / "BadReplays",
                available_ram_fn=lambda: 10 * 1024 ** 3,
                auditor=auditor,
            )
        self.assertEqual(capture_calls, 0)
        self.assertFalse((game / "BadReplays").exists())

        # Explicit work-dir overlapping D:-hosted audited CrusaderCaptain tree is rejected before pre-audit
        captain_on_d = self.root / "captain"
        with self.assertRaises(bs.DriveGuardrailError):
            bs.run_suite(
                scenario_filters=["crater_lake_1v1"],
                work_dir=captain_on_d / "dry-run-work",
                game=game,
                profile=profile,
                lords_root=lords,
                dry_run=True,
                available_ram_fn=lambda: 10 * 1024 ** 3,
                auditor=auditor,
            )
        self.assertEqual(capture_calls, 0)
        self.assertFalse((captain_on_d / "dry-run-work").exists())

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

    def test_host_audit_ignores_unchanged_captain_dir_metadata_but_flags_file_and_subdir_changes(self):
        install_dir = self.root / "install-dir-meta"
        local_low_dir = self.root / "locallow-dir-meta"
        captain_dir = self.root / "captain-dir-meta"
        install_sub = install_dir / "StreamingAssets"
        adviser_dir = captain_dir / "adviser"
        nested_dir = adviser_dir / "sub"
        empty_dir = adviser_dir / "empty_dir"
        for d in (install_sub, local_low_dir, nested_dir, empty_dir):
            d.mkdir(parents=True)

        plan_file = adviser_dir / "plan.json"
        plan_file.write_text('{"mode":"local"}', encoding="utf-8")
        note_file = nested_dir / "note.txt"
        note_file.write_text("unchanged", encoding="utf-8")
        teams_file = captain_dir / "frontier-teams.ini"
        teams_file.write_text("default=local", encoding="utf-8")

        auditor = bs.HostAuditor(
            install_root=install_dir,
            local_low_root=local_low_dir,
            captain_root=captain_dir,
            hkcu_snapshot_fn=lambda _sub: {},
            process_snapshot_fn=lambda: (),
        )
        before = auditor.capture()

        # 1. Benign NTFS directory mtime bumps on pre-existing dirs with 0 file changes MUST pass.
        for target_dir in (adviser_dir, nested_dir, empty_dir):
            bumped_ns = target_dir.stat().st_mtime_ns + 5_000_000_000
            os.utime(target_dir, ns=(bumped_ns, bumped_ns))
        after_dir_bump = auditor.capture()
        dir_bump_report = auditor.compare(before, after_dir_bump)
        self.assertTrue(dir_bump_report["passed"], dir_bump_report)
        self.assertTrue(dir_bump_report["crusaderCaptain"]["clean"], dir_bump_report["crusaderCaptain"])
        self.assertEqual(dir_bump_report["crusaderCaptain"]["modified"], [])

        # 2. Adding a file inside adviser MUST fail hostAudit.
        added_file = adviser_dir / "new.log"
        added_file.write_text("hello", encoding="utf-8")
        after_add_file = auditor.capture()
        add_file_report = auditor.compare(before, after_add_file)
        self.assertFalse(add_file_report["passed"])
        self.assertIn("adviser/new.log", add_file_report["crusaderCaptain"]["added"])
        added_file.unlink()

        # 3. Modifying a file (both content/size edit AND mtime-only bump) MUST fail hostAudit.
        orig_plan_stat = plan_file.lstat()
        plan_file.write_text('{"mode":"changed-size"}', encoding="utf-8")
        after_edit_file = auditor.capture()
        edit_file_report = auditor.compare(before, after_edit_file)
        self.assertFalse(edit_file_report["passed"])
        self.assertIn("adviser/plan.json", edit_file_report["crusaderCaptain"]["modified"])

        # Restore original content & size, bump only file mtime -> MUST still fail.
        plan_file.write_text('{"mode":"local"}', encoding="utf-8")
        os.utime(plan_file, ns=(orig_plan_stat.st_atime_ns, orig_plan_stat.st_mtime_ns + 2_000_000_000))
        after_mtime_file = auditor.capture()
        mtime_file_report = auditor.compare(before, after_mtime_file)
        self.assertFalse(mtime_file_report["passed"])
        self.assertIn("adviser/plan.json", mtime_file_report["crusaderCaptain"]["modified"])
        os.utime(plan_file, ns=(orig_plan_stat.st_atime_ns, orig_plan_stat.st_mtime_ns))

        # 4. Deleting a file inside adviser MUST fail hostAudit.
        plan_file.unlink()
        after_del_file = auditor.capture()
        del_file_report = auditor.compare(before, after_del_file)
        self.assertFalse(del_file_report["passed"])
        self.assertIn("adviser/plan.json", del_file_report["crusaderCaptain"]["removed"])
        plan_file.write_text('{"mode":"local"}', encoding="utf-8")
        os.utime(plan_file, ns=(orig_plan_stat.st_atime_ns, orig_plan_stat.st_mtime_ns))

        # 5. Creating an empty subdirectory MUST fail hostAudit.
        extra_subdir = adviser_dir / "new_subdir"
        extra_subdir.mkdir()
        after_add_dir = auditor.capture()
        add_dir_report = auditor.compare(before, after_add_dir)
        self.assertFalse(add_dir_report["passed"])
        self.assertIn("adviser/new_subdir", add_dir_report["crusaderCaptain"]["added"])
        extra_subdir.rmdir()

        # 6. Deleting a pre-existing empty subdirectory MUST fail hostAudit.
        empty_dir.rmdir()
        after_del_dir = auditor.capture()
        del_dir_report = auditor.compare(before, after_del_dir)
        self.assertFalse(del_dir_report["passed"])
        self.assertIn("adviser/empty_dir", del_dir_report["crusaderCaptain"]["removed"])

        # 7. Replacing a pre-existing directory with a regular file of the same name MUST fail hostAudit.
        empty_dir.write_text("now-a-file", encoding="utf-8")
        after_dir_to_file = auditor.capture()
        dir_to_file_report = auditor.compare(before, after_dir_to_file)
        self.assertFalse(dir_to_file_report["passed"])
        self.assertIn("adviser/empty_dir", dir_to_file_report["crusaderCaptain"]["modified"])
        empty_dir.unlink()
        empty_dir.mkdir()

        # 8. Replacing a pre-existing regular file with a directory of the same name MUST fail hostAudit.
        orig_teams_stat = teams_file.lstat()
        teams_file.unlink()
        teams_file.mkdir()
        after_file_to_dir = auditor.capture()
        file_to_dir_report = auditor.compare(before, after_file_to_dir)
        self.assertFalse(file_to_dir_report["passed"])
        self.assertIn("frontier-teams.ini", file_to_dir_report["crusaderCaptain"]["modified"])
        teams_file.rmdir()
        teams_file.write_text("default=local", encoding="utf-8")
        os.utime(teams_file, ns=(orig_teams_stat.st_atime_ns, orig_teams_stat.st_mtime_ns))

        # 9. Reparse point / symlink replacing a pre-existing directory MUST fail hostAudit.
        real_lstat = Path.lstat

        def fake_reparse_lstat(path_self):
            st = real_lstat(path_self)
            if path_self == adviser_dir:
                fake_st = MagicMock(wraps=st)
                fake_st.st_mode = st.st_mode
                fake_st.st_size = 0
                fake_st.st_mtime_ns = st.st_mtime_ns
                fake_st.st_file_attributes = getattr(st, "st_file_attributes", 0) | 0x0400
                return fake_st
            return st

        with patch.object(Path, "lstat", fake_reparse_lstat):
            after_reparse = auditor.capture()
        reparse_report = auditor.compare(before, after_reparse)
        self.assertFalse(reparse_report["passed"])
        self.assertIn("adviser", reparse_report["crusaderCaptain"]["modified"])

        # 10. gameInstall directory mtime bumps MUST remain strictly flagged (unchanged default behavior).
        bumped_install_ns = install_sub.stat().st_mtime_ns + 5_000_000_000
        os.utime(install_sub, ns=(bumped_install_ns, bumped_install_ns))
        after_install_bump = auditor.capture()
        install_bump_report = auditor.compare(before, after_install_bump)
        self.assertFalse(install_bump_report["passed"])
        self.assertIn("StreamingAssets", install_bump_report["gameInstall"]["modified"])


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
                    seed=resolved.spec.seed,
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
        self.assertTrue(Path(summary["runDir"]).is_dir())
        parsed_disk = json.loads(summary_file.read_text(encoding="utf-8"))
        self.assertEqual(parsed_disk["aggregate"]["completedScenarios"], 4)
        md_text = report_md.read_text(encoding="utf-8")
        self.assertIn("2v2 Allied Coordination Checks", md_text)
        self.assertIn("Scenario Failures", md_text)
        self.assertIn("open_desert_rush_1v1", md_text)
        self.assertIn("timed out", md_text)

    def test_parallel_replay_publication_race_on_first_use_succeeds(self):
        game, profile, lords = make_fake_environment(self.root)
        work_dir = self.root / "parallel-pub-work"
        pub_dir = self.root / "captain/FreshReplays/FirstUse"
        self.assertFalse(pub_dir.exists())

        # 1. Parallel workers inside run_suite with non-existent publish_dir
        worker_barrier = threading.Barrier(2)

        def fake_compile(_data, stage, *, slot, lockstep=False):
            exe = stage / "BenchmarkMatch.exe"
            exe.write_bytes(b"exe")
            return exe

        def fake_worker(resolved, *, work_root, data_dir, runner_exe, lockstep, record_replay, timeout):
            worker_barrier.wait(timeout=5)
            sc_dir = work_root / "scenarios" / resolved.spec.id
            sc_dir.mkdir(parents=True, exist_ok=True)
            log_path = sc_dir / "runner.log"
            log_path.write_text("ok\n", encoding="utf-8")
            report_path = sc_dir / "report.json"
            payload = make_benchmark_report(
                resolved.spec.id,
                map_name=resolved.map_path.stem,
                seed=resolved.spec.seed,
            )
            report_path.write_text(json.dumps(payload), encoding="utf-8")
            return 0, report_path, log_path, 0.15

        auditor = bs.HostAuditor(
            install_root=game,
            local_low_root=profile.parent.parent,
            captain_root=self.root / "captain",
            hkcu_snapshot_fn=lambda _sub: {},
            process_snapshot_fn=lambda: (),
        )
        summary = bs.run_suite(
            scenario_filters=["crater_lake_1v1", "open_desert_rush_1v1"],
            requested_slots=2,
            work_dir=work_dir,
            game=game,
            profile=profile,
            lords_root=lords,
            publish_replays=True,
            publish_replays_dir=pub_dir,
            available_ram_fn=lambda: 12 * 1024 ** 3,
            verify_engine_fn=lambda g: g / (GAME_NAME + "_Data"),
            compiler_fn=fake_compile,
            worker_runner_fn=fake_worker,
            auditor=auditor,
        )
        self.assertTrue(summary["passed"], summary)
        self.assertTrue(summary["hostAudit"]["passed"])
        self.assertEqual(summary["aggregate"]["completedScenarios"], 2)
        published_files = sorted(pub_dir.glob("*.html"))
        self.assertEqual(len(published_files), 2)
        self.assertEqual(list(pub_dir.glob("*.pending")), [])

        # 2. Direct synchronized mkdir race in publish_replay_file / _ensure_non_reparse_directory
        direct_pub = self.root / "captain/DirectRace/Nested"
        resolved_two = bs.validate_manifest(
            bs.filter_scenarios(bs.CANONICAL_SCENARIOS, ["crater_lake_1v1", "open_desert_rush_1v1"]),
            game=game, profile=profile, lords_root=lords,
        )
        src_html_a = self.root / "a.html"
        src_html_b = self.root / "b.html"
        src_html_a.write_text("<html>a</html>", encoding="utf-8")
        src_html_b.write_text("<html>b</html>", encoding="utf-8")

        mkdir_barrier = threading.Barrier(2)
        orig_mkdir = Path.mkdir

        def synced_mkdir(path_self, *args, **kwargs):
            if path_self == direct_pub:
                mkdir_barrier.wait(timeout=5)
            return orig_mkdir(path_self, *args, **kwargs)

        outcomes: list[Path] = []
        errors: list[Exception] = []

        def run_pub(src: Path, sc: bs.ResolvedScenario) -> None:
            try:
                outcomes.append(bs.publish_replay_file(src, sc, direct_pub, stamp="2026-12-13_12-00-00"))
            except Exception as exc:
                errors.append(exc)

        with patch.object(Path, "mkdir", synced_mkdir):
            t1 = threading.Thread(target=run_pub, args=(src_html_a, resolved_two[0]))
            t2 = threading.Thread(target=run_pub, args=(src_html_b, resolved_two[1]))
            t1.start()
            t2.start()
            t1.join(timeout=10)
            t2.join(timeout=10)

        self.assertEqual(errors, [])
        self.assertEqual(len(outcomes), 2)
        self.assertTrue(all(p.is_file() for p in outcomes))
        self.assertEqual(list(direct_pub.glob("*.pending")), [])

    def test_explicit_work_dir_is_reusable_and_setup_failure_still_post_audits(self):
        game, profile, lords = make_fake_environment(self.root)
        reused_work = self.root / "reusable-work"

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
            report_path.write_text(
                json.dumps(make_benchmark_report(resolved.spec.id, map_name=resolved.map_path.stem, seed=resolved.spec.seed)),
                encoding="utf-8",
            )
            return 0, report_path, log_path, 0.1

        # Two consecutive runs sharing the exact same explicit D: work_dir both pass cleanly
        first = bs.run_suite(
            scenario_filters=["crater_lake_1v1"],
            work_dir=reused_work,
            game=game,
            profile=profile,
            lords_root=lords,
            available_ram_fn=lambda: 10 * 1024 ** 3,
            verify_engine_fn=lambda g: g / (GAME_NAME + "_Data"),
            compiler_fn=fake_compile,
            worker_runner_fn=fake_worker,
            auditor=self._clean_auditor(game, profile),
        )
        second = bs.run_suite(
            scenario_filters=["crater_lake_1v1"],
            work_dir=reused_work,
            game=game,
            profile=profile,
            lords_root=lords,
            available_ram_fn=lambda: 10 * 1024 ** 3,
            verify_engine_fn=lambda g: g / (GAME_NAME + "_Data"),
            compiler_fn=fake_compile,
            worker_runner_fn=fake_worker,
            auditor=self._clean_auditor(game, profile),
        )
        self.assertTrue(first["passed"], first)
        self.assertTrue(second["passed"], second)
        self.assertNotEqual(first["runDir"], second["runDir"])
        self.assertTrue(Path(first["runDir"]).is_dir())
        self.assertTrue(Path(second["runDir"]).is_dir())

        # Injected compiler failure after pre-audit must STILL run post-audit and emit failure summary
        capture_count = 0

        class CountingAuditor(bs.HostAuditor):
            def capture(self):
                nonlocal capture_count
                capture_count += 1
                return super().capture()

        def failing_compile(_data, _stage, *, slot, lockstep=False):
            raise RuntimeError("injected csc.exe failure")

        failed_work = self.root / "setup-fail-work"
        failed_summary = bs.run_suite(
            scenario_filters=["crater_lake_1v1"],
            work_dir=failed_work,
            game=game,
            profile=profile,
            lords_root=lords,
            available_ram_fn=lambda: 10 * 1024 ** 3,
            verify_engine_fn=lambda g: g / (GAME_NAME + "_Data"),
            compiler_fn=failing_compile,
            worker_runner_fn=fake_worker,
            auditor=CountingAuditor(
                install_root=game,
                local_low_root=profile.parent.parent,
                captain_root=self.root / "empty-captain",
                hkcu_snapshot_fn=lambda _sub: {},
                process_snapshot_fn=lambda: (),
            ),
        )
        self.assertEqual(capture_count, 2)
        self.assertFalse(failed_summary["passed"])
        self.assertIn("injected csc.exe failure", failed_summary["setupError"])
        self.assertTrue(failed_summary["hostAudit"]["passed"])
        self.assertEqual(failed_summary["aggregate"]["failedScenarios"], 1)
        self.assertTrue((failed_work / "suite-summary.json").is_file())
        md = (failed_work / "SuiteReport.md").read_text(encoding="utf-8")
        self.assertIn("Suite Setup Failure", md)
        self.assertIn("injected csc.exe failure", md)

    def test_worker_returning_escaped_path_is_rejected_and_actual_seed_is_persisted(self):
        game, profile, lords = make_fake_environment(self.root)
        work_dir = self.root / "worker-bounds-work"
        outside_report = self.root / "escaped-report.json"
        outside_report.write_text(json.dumps(make_benchmark_report("crater_lake_1v1")), encoding="utf-8")

        def fake_compile(_data, stage, *, slot, lockstep=False):
            exe = stage / "BenchmarkMatch.exe"
            exe.write_bytes(b"exe")
            return exe

        def escaping_worker(resolved, *, work_root, data_dir, runner_exe, lockstep, record_replay, timeout):
            sc_dir = work_root / "scenarios" / resolved.spec.id
            sc_dir.mkdir(parents=True, exist_ok=True)
            log_path = sc_dir / "runner.log"
            log_path.write_text("ok\n", encoding="utf-8")
            if resolved.spec.id == "crater_lake_1v1":
                return 0, outside_report, log_path, 0.1
            report_path = sc_dir / "report.json"
            # Report an actual runtime seed distinct from requested seed
            report_path.write_text(
                json.dumps(make_benchmark_report(resolved.spec.id, map_name=resolved.map_path.stem, seed=77777)),
                encoding="utf-8",
            )
            return 0, report_path, log_path, 0.1

        pub_dir = self.root / "captain/SeedReplays"
        auditor = bs.HostAuditor(
            install_root=game,
            local_low_root=profile.parent.parent,
            captain_root=self.root / "captain",
            hkcu_snapshot_fn=lambda _sub: {},
            process_snapshot_fn=lambda: (),
        )
        summary = bs.run_suite(
            scenario_filters=["crater_lake_1v1", "open_desert_rush_1v1"],
            work_dir=work_dir,
            game=game,
            profile=profile,
            lords_root=lords,
            publish_replays=True,
            publish_replays_dir=pub_dir,
            available_ram_fn=lambda: 10 * 1024 ** 3,
            verify_engine_fn=lambda g: g / (GAME_NAME + "_Data"),
            compiler_fn=fake_compile,
            worker_runner_fn=escaping_worker,
            auditor=auditor,
        )
        by_id = {r["id"]: r for r in summary["scenarios"]}
        self.assertEqual(by_id["crater_lake_1v1"]["status"], "failed")
        self.assertIn("escapes validated root", by_id["crater_lake_1v1"]["error"])
        self.assertFalse(outside_report.with_suffix(".html").exists())

        self.assertEqual(by_id["open_desert_rush_1v1"]["status"], "completed")
        self.assertEqual(by_id["open_desert_rush_1v1"]["seed"], 77777)
        self.assertEqual(by_id["open_desert_rush_1v1"]["requestedSeed"], 1234)
        self.assertIn("seed-77777.html", by_id["open_desert_rush_1v1"]["publishedReplayPath"])

    def test_parallel_replay_publication_never_collides_on_sanitized_ids_or_duplicate_nonce(self):
        game, profile, lords = make_fake_environment(self.root)
        work_dir = self.root / "collide-pub-work"
        pub_dir = self.root / "captain/NoCollisionReplays"
        seats = (
            bs.SeatSpec(seat=1, team=1, kind="frontier", name="The Copper Rider"),
            bs.SeatSpec(seat=2, team=2, kind="custom", name="The Iron Warden", castle_name="Iron Gate"),
        )
        # Distinct valid IDs whose sanitized stems both collapse to "duel"
        sc_a = bs.ScenarioSpec(id="duel", title="Duel A", topology="lake", mode="1v1",
                               map_name="Crater Lake", seats=seats, peace_minutes=15, ticks=10000, seed=1234)
        sc_b = bs.ScenarioSpec(id="duel_", title="Duel B", topology="lake", mode="1v1",
                               map_name="Crater Lake", seats=seats, peace_minutes=15, ticks=10000, seed=1234)

        def fake_compile(_data, stage, *, slot, lockstep=False):
            exe = stage / "BenchmarkMatch.exe"
            exe.write_bytes(b"exe")
            return exe

        barrier = threading.Barrier(2)

        def fake_worker(resolved, *, work_root, data_dir, runner_exe, lockstep, record_replay, timeout):
            barrier.wait(timeout=5)
            sc_dir = work_root / "scenarios" / resolved.spec.id
            sc_dir.mkdir(parents=True, exist_ok=True)
            log_path = sc_dir / "runner.log"
            log_path.write_text("ok\n", encoding="utf-8")
            report_path = sc_dir / "report.json"
            mid = "1111111111111111" if resolved.spec.id == "duel" else "2222222222222222"
            payload = make_benchmark_report(
                resolved.spec.id,
                map_name=resolved.map_path.stem,
                seed=resolved.spec.seed,
                match_id=mid,
            )
            report_path.write_text(json.dumps(payload), encoding="utf-8")
            return 0, report_path, log_path, 0.1

        auditor = bs.HostAuditor(
            install_root=game,
            local_low_root=profile.parent.parent,
            captain_root=self.root / "captain",
            hkcu_snapshot_fn=lambda _sub: {},
            process_snapshot_fn=lambda: (),
        )
        summary = bs.run_suite(
            scenarios=[sc_a, sc_b],
            requested_slots=2,
            work_dir=work_dir,
            game=game,
            profile=profile,
            lords_root=lords,
            publish_replays=True,
            publish_replays_dir=pub_dir,
            available_ram_fn=lambda: 12 * 1024 ** 3,
            verify_engine_fn=lambda g: g / (GAME_NAME + "_Data"),
            compiler_fn=fake_compile,
            worker_runner_fn=fake_worker,
            auditor=auditor,
        )
        self.assertTrue(summary["passed"], summary)
        paths = [Path(r["publishedReplayPath"]) for r in summary["scenarios"]]
        self.assertEqual(len(paths), 2)
        self.assertNotEqual(paths[0], paths[1])
        self.assertTrue(all(p.is_file() for p in paths))
        self.assertEqual(len(list(pub_dir.glob("*.html"))), 2)
        self.assertEqual(list(pub_dir.glob("*.pending")), [])

        # Verify Replay Theater discovers both distinct published matches
        import replays as theater
        lib = theater.ReplayLibrary(live_dir=pub_dir, battles_dir=self.root / "empty-battles")
        self.assertEqual(len(lib.scan()["replays"]), 2)

        # Direct publish_replay_file test with identical stamp AND forced first-attempt UUID collision
        resolved_pair = bs.validate_manifest([sc_a, sc_b], game=game, profile=profile, lords_root=lords)
        direct_dir = self.root / "captain/DirectNonceCollision"
        html_a = self.root / "duel_a.html"
        html_b = self.root / "duel_b.html"
        html_a.write_text("<html>duel-a</html>", encoding="utf-8")
        html_b.write_text("<html>duel-b</html>", encoding="utf-8")

        class FakeUUID:
            def __init__(self, hex_val: str):
                self.hex = hex_val

        uuids = iter([FakeUUID("aaaaaaaa11111111"), FakeUUID("aaaaaaaa11111111"), FakeUUID("bbbbbbbb22222222")])
        with patch.object(bs.uuid, "uuid4", side_effect=lambda: next(uuids)):
            out_a = bs.publish_replay_file(html_a, resolved_pair[0], direct_dir, stamp="2026-12-13_12-00-00")
            out_b = bs.publish_replay_file(html_b, resolved_pair[1], direct_dir, stamp="2026-12-13_12-00-00")

        self.assertNotEqual(out_a, out_b)
        self.assertEqual(out_a.read_text(encoding="utf-8"), "<html>duel-a</html>")
        self.assertEqual(out_b.read_text(encoding="utf-8"), "<html>duel-b</html>")
        self.assertEqual(list(direct_dir.glob("*.pending")), [])

    def test_run_suite_compare_detects_changed_classic_lord_id_and_custom_castle(self):
        game, profile, lords = make_fake_environment(self.root)
        # Add a second castle for The Iron Warden under the same lord name
        alt_castle = lords / "Hard Lords/The Iron Warden/Alt Gate.aivjson"
        alt_castle.write_text(json.dumps({
            "pauseDelayAmount": 30,
            "frames": [{"itemType": 52, "tilePositionOfsets": [1111], "shouldPause": False}],
            "miscItems": [],
        }), encoding="utf-8")

        def fake_compile(_data, stage, *, slot, lockstep=False):
            exe = stage / "BenchmarkMatch.exe"
            exe.write_bytes(b"exe")
            return exe

        def make_worker(outcome: str):
            def _worker(resolved, *, work_root, data_dir, runner_exe, lockstep, record_replay, timeout):
                sc_dir = work_root / "scenarios" / resolved.spec.id
                sc_dir.mkdir(parents=True, exist_ok=True)
                log_path = sc_dir / "runner.log"
                log_path.write_text("ok\n", encoding="utf-8")
                report_path = sc_dir / "report.json"
                report_path.write_text(json.dumps(make_benchmark_report(
                    resolved.spec.id, outcome=outcome, map_name=resolved.map_path.stem, seed=resolved.spec.seed,
                )), encoding="utf-8")
                return 0, report_path, log_path, 1.0
            return _worker

        # Run 1 (baseline): classic lordType=4 (Saladin) + custom castle Iron Gate
        base_scenarios = [
            bs.ScenarioSpec(
                id="classic_case", title="Classic", topology="t", mode="1v1", map_name="Border Patrol",
                seats=(
                    bs.SeatSpec(seat=1, team=1, kind="frontier", name="The Orchard Keeper"),
                    bs.SeatSpec(seat=2, team=2, kind="classic", name="Rival", lord_type=4),
                ),
                peace_minutes=15, ticks=50000, seed=1234,
            ),
            bs.ScenarioSpec(
                id="castle_case", title="Castle", topology="t", mode="1v1", map_name="Crater Lake",
                seats=(
                    bs.SeatSpec(seat=1, team=1, kind="frontier", name="The Copper Rider"),
                    bs.SeatSpec(seat=2, team=2, kind="custom", name="The Iron Warden", castle_name="Iron Gate"),
                ),
                peace_minutes=30, ticks=50000, seed=1234,
            ),
        ]
        base_work = self.root / "ab-setup-base"
        base_summary = bs.run_suite(
            scenarios=base_scenarios, work_dir=base_work, game=game, profile=profile, lords_root=lords,
            available_ram_fn=lambda: 10 * 1024 ** 3, verify_engine_fn=lambda g: g / (GAME_NAME + "_Data"),
            compiler_fn=fake_compile, worker_runner_fn=make_worker("defeat"),
            auditor=self._clean_auditor(game, profile),
        )
        self.assertEqual(base_summary["schemaVersion"], 2)
        self.assertTrue(all(r["seedVerified"] is True for r in base_summary["scenarios"]))

        # Run 2 (changed): classic lordType=5 under same display name "Rival", and castle "Alt Gate" under same lord
        cur_scenarios = [
            bs.ScenarioSpec(
                id="classic_case", title="Classic", topology="t", mode="1v1", map_name="Border Patrol",
                seats=(
                    bs.SeatSpec(seat=1, team=1, kind="frontier", name="The Orchard Keeper"),
                    bs.SeatSpec(seat=2, team=2, kind="classic", name="Rival", lord_type=5),
                ),
                peace_minutes=15, ticks=50000, seed=1234,
            ),
            bs.ScenarioSpec(
                id="castle_case", title="Castle", topology="t", mode="1v1", map_name="Crater Lake",
                seats=(
                    bs.SeatSpec(seat=1, team=1, kind="frontier", name="The Copper Rider"),
                    bs.SeatSpec(seat=2, team=2, kind="custom", name="The Iron Warden", castle_name="Alt Gate"),
                ),
                peace_minutes=30, ticks=50000, seed=1234,
            ),
        ]
        cur_work = self.root / "ab-setup-cur"
        cur_summary = bs.run_suite(
            scenarios=cur_scenarios, work_dir=cur_work, game=game, profile=profile, lords_root=lords,
            compare_path=base_work / "suite-summary.json",
            available_ram_fn=lambda: 10 * 1024 ** 3, verify_engine_fn=lambda g: g / (GAME_NAME + "_Data"),
            compiler_fn=fake_compile, worker_runner_fn=make_worker("victory"),
            auditor=self._clean_auditor(game, profile),
        )
        cmp_out = cur_summary["comparison"]
        self.assertEqual(cmp_out["improved"], 0)
        self.assertEqual(cmp_out["comparableScenarios"], 0)
        self.assertEqual(cmp_out["nonComparable"], 2)
        by_id = {d["id"]: d for d in cmp_out["scenarios"]}
        self.assertEqual(by_id["classic_case"]["verdict"], "non_comparable")
        self.assertTrue(any("lordType" in m for m in by_id["classic_case"]["inputMismatches"]))
        self.assertEqual(by_id["castle_case"]["verdict"], "non_comparable")
        self.assertTrue(any("castle" in m for m in by_id["castle_case"]["inputMismatches"]))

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

    @unittest.skipUnless(os.name == "nt" and Path("D:/").is_dir(), "Windows D: realpath concurrency stress test")
    def test_four_slot_concurrent_resolve_and_precreated_scenarios_zero_of_thirty(self):
        # 1. Stress-test concurrent resolve_contained_path() + mkdir(parents=True) across 4 slots x 30 trials
        #    WITHOUT pre-creating scenarios/, reproducing the f1ac6a08 ntpath.realpath (\\?\D:) race.
        scenario_ids = (
            "crater_lake_1v1",
            "open_desert_rush_1v1",
            "mountain_chokepoint_1v1",
            "river_crossing_1v1",
        )
        trials = 30
        failed_trials = 0
        sample_error = None
        for trial in range(trials):
            run_root = self.root / f"stress-run-{trial:02d}"
            run_root.mkdir(parents=True, exist_ok=False)
            barrier = threading.Barrier(len(scenario_ids))

            def worker_prelude(sid: str):
                try:
                    barrier.wait(timeout=5)
                    log_p = bs.resolve_contained_path(run_root, "scenarios", sid, "runner.log", require_d=True)
                    sc_dir = bs.resolve_contained_path(run_root, "scenarios", sid, require_d=True)
                    sc_dir.mkdir(parents=True, exist_ok=True)
                    if str(log_p).startswith("\\\\?\\") or str(sc_dir).startswith("\\\\?\\"):
                        return f"extended prefix leaked: {log_p!r}, {sc_dir!r}"
                    return None
                except Exception as exc:
                    return f"{type(exc).__name__}: {exc}"

            with ThreadPoolExecutor(max_workers=4) as pool:
                errs = [err for err in pool.map(worker_prelude, scenario_ids) if err is not None]
            if errs:
                failed_trials += 1
                if sample_error is None:
                    sample_error = errs[0]

        self.assertEqual(
            failed_trials,
            0,
            f"Expected 0/{trials} 4-slot DriveGuardrailError race failures, got {failed_trials}/{trials} ({sample_error})",
        )

        # 2. Verify run_suite pre-creates run_root/scenarios BEFORE dispatching ThreadPoolExecutor workers
        #    and completes 4 concurrent real run_scenario_worker slots cleanly (no live game process).
        game, profile, lords = make_fake_environment(self.root)
        work_dir = self.root / "precreate-suite-work"
        scenarios_existed_on_entry: dict[str, bool] = {}
        entry_lock = threading.Lock()
        entry_barrier = threading.Barrier(4)

        def fake_compile(_data, stage, *, slot, lockstep=False):
            exe = stage / "BenchmarkMatch.exe"
            exe.write_bytes(b"exe")
            return exe

        def checked_worker(resolved, *, work_root, data_dir, runner_exe, lockstep, record_replay, timeout):
            # Must ALREADY exist before any worker starts creating its scenario subdir.
            existed = (work_root / "scenarios").is_dir()
            with entry_lock:
                scenarios_existed_on_entry[resolved.spec.id] = existed
            entry_barrier.wait(timeout=5)
            return bs.run_scenario_worker(
                resolved,
                work_root=work_root,
                data_dir=data_dir,
                runner_exe=runner_exe,
                lockstep=lockstep,
                record_replay=record_replay,
                timeout=timeout,
            )

        def fake_slot_run(slot, command, *, timeout, cwd=None, stdout=None, stderr=None):
            req = json.loads(Path(command[2]).read_text(encoding="utf-8"))
            report_path = Path(req["reportPath"])
            payload = make_benchmark_report(
                req["scenarioId"],
                map_name=req["mapName"],
                seed=req["seed"],
            )
            report_path.write_text(json.dumps(payload), encoding="utf-8")
            return subprocess.CompletedProcess(command, 0)

        with patch.object(headless.Slot, "run", fake_slot_run):
            summary = bs.run_suite(
                scenario_filters=list(scenario_ids),
                requested_slots=4,
                work_dir=work_dir,
                game=game,
                profile=profile,
                lords_root=lords,
                lockstep=True,
                available_ram_fn=lambda: 16 * 1024 ** 3,
                verify_engine_fn=lambda g: g / (GAME_NAME + "_Data"),
                compiler_fn=fake_compile,
                worker_runner_fn=checked_worker,
                auditor=self._clean_auditor(game, profile),
            )

        self.assertTrue(summary["passed"], summary)
        self.assertEqual(summary["aggregate"]["completedScenarios"], 4)
        self.assertEqual(summary["aggregate"]["failedScenarios"], 0)
        self.assertEqual(set(scenarios_existed_on_entry.keys()), set(scenario_ids))
        self.assertTrue(
            all(scenarios_existed_on_entry.values()),
            f"Expected run_root/scenarios to exist before worker dispatch: {scenarios_existed_on_entry}",
        )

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
            "schemaVersion": 2,
            "generatedAt": "2026-12-12T00:00:00+00:00",
            "lockstep": False,
            "aggregate": {
                "victories": 0, "defeats": 1, "unresolved": 0, "winRate": 0.0,
                "avgSurvivalTick": 100000.0, "avgPeakArmy": 55.0,
                "totalRecruits": 120, "totalStoneMined": 250, "totalIronMined": 180,
                "totalBuildingsLost": 18, "suiteWallClockSeconds": 40.0,
            },
            "scenarios": [
                {
                    "id": "crater_lake_1v1",
                    "mode": "1v1",
                    "map": "Crater Lake",
                    "peaceMinutes": 30,
                    "ticksLimit": 160000,
                    "seed": 1234,
                    "seedVerified": True,
                    "prebuilt": True,
                    "warChest": False,
                    "lockstep": False,
                    "teamRules": "default=local",
                    "seats": [
                        {"seat": 1, "team": 1, "kind": "frontier", "name": "The Copper Rider", "lordType": -1},
                        {"seat": 2, "team": 2, "kind": "custom", "name": "The Iron Warden", "lordType": 30, "castle": "Iron Gate"},
                    ],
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

        def _row(sid: str, topo: str, map_name: str, peace: int, metrics: dict, mode: str = "1v1") -> dict:
            return {
                "id": sid,
                "mode": mode,
                "topology": topo,
                "map": map_name,
                "peaceMinutes": peace,
                "ticksLimit": 130000,
                "seed": 1234,
                "seedVerified": True,
                "prebuilt": True,
                "warChest": False,
                "lockstep": True,
                "teamRules": "default=local",
                "seats": [
                    {"seat": 1, "team": 1, "kind": "frontier", "name": "The Copper Rider", "lordType": -1},
                    {"seat": 2, "team": 2, "kind": "custom", "name": "The Iron Warden", "lordType": 30, "castle": "Iron Gate"},
                ],
                "status": "completed",
                "metrics": metrics,
            }

        baseline = bs.aggregate_suite_summary(
            scenario_results=[
                _row("s_improve", "lake", "Crater Lake", 30, bs.extract_scenario_metrics(
                    make_benchmark_report("s_improve", outcome="defeat", survival_tick=110000, peak_army=50,
                                          total_recruits=100, stone_mined=200, iron_mined=100,
                                          wall_seal_tick=None, buildings_lost=25),
                    wall_clock_seconds=60.0)),
                _row("s_regress", "desert", "Wide_Open_Plain", 0, bs.extract_scenario_metrics(
                    make_benchmark_report("s_regress", outcome="victory", survival_tick=60000, peak_army=90,
                                          total_recruits=180, stone_mined=300, iron_mined=250,
                                          wall_seal_tick=20000, buildings_lost=1),
                    wall_clock_seconds=40.0)),
                _row("s_same", "river", "The Ford Across the River", 15, bs.extract_scenario_metrics(
                    make_benchmark_report("s_same", outcome="unresolved", survival_tick=130000, peak_army=70,
                                          total_recruits=150, stone_mined=350, iron_mined=200,
                                          wall_seal_tick=35000, buildings_lost=5),
                    wall_clock_seconds=50.0)),
                _row("s_removed", "ridge", "Bow Ridge", 15, bs.extract_scenario_metrics(
                    make_benchmark_report("s_removed", outcome="victory"), wall_clock_seconds=30.0)),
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
                _row("s_improve", "lake", "Crater Lake", 30, bs.extract_scenario_metrics(
                    make_benchmark_report("s_improve", outcome="victory", survival_tick=135000, peak_army=95,
                                          total_recruits=220, stone_mined=450, iron_mined=320,
                                          wall_seal_tick=38000, buildings_lost=3),
                    wall_clock_seconds=55.0)),
                _row("s_regress", "desert", "Wide_Open_Plain", 0, bs.extract_scenario_metrics(
                    make_benchmark_report("s_regress", outcome="defeat", survival_tick=45000, peak_army=40,
                                          total_recruits=80, stone_mined=120, iron_mined=90,
                                          wall_seal_tick=None, buildings_lost=20),
                    wall_clock_seconds=45.0)),
                _row("s_same", "river", "The Ford Across the River", 15, bs.extract_scenario_metrics(
                    make_benchmark_report("s_same", outcome="unresolved", survival_tick=130000, peak_army=70,
                                          total_recruits=150, stone_mined=350, iron_mined=200,
                                          wall_seal_tick=35000, buildings_lost=5),
                    wall_clock_seconds=50.0)),
                _row("s_added", "allied-2v2", "MP-Two Falls", 15, bs.extract_scenario_metrics(
                    make_benchmark_report("s_added", outcome="victory", shared_wall_adopted=True, team_relief_events=2),
                    wall_clock_seconds=65.0), mode="2v2"),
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

    def test_compare_marks_changed_match_inputs_as_non_comparable(self):
        audit_ok = {
            "passed": True,
            "gameInstall": {"clean": True, "changeCount": 0},
            "localLow": {"clean": True, "changeCount": 0},
            "crusaderCaptain": {"clean": True, "changeCount": 0},
            "hkcu": {"clean": True, "changeCount": 0},
            "processes": {"clean": True, "residualCount": 0, "residual": []},
        }
        slot_plan = bs.compute_slot_plan(2, 16 * 1024 ** 3, 2)
        seats_a = [
            {"seat": 1, "team": 1, "kind": "frontier", "name": "The Copper Rider", "lordType": -1},
            {"seat": 2, "team": 2, "kind": "custom", "name": "The Iron Warden", "lordType": 30, "castle": "Iron Gate"},
        ]
        seats_b = [
            {"seat": 1, "team": 1, "kind": "frontier", "name": "The Salt Widow", "lordType": -1},
            {"seat": 2, "team": 2, "kind": "custom", "name": "The Iron Warden", "lordType": 30, "castle": "Iron Gate"},
        ]

        baseline = bs.aggregate_suite_summary(
            scenario_results=[
                {
                    "id": "seed_changed", "mode": "1v1", "topology": "lake", "map": "Crater Lake",
                    "peaceMinutes": 30, "ticksLimit": 160000, "seed": 1234, "seedVerified": True,
                    "prebuilt": True, "warChest": False, "teamRules": "default=local",
                    "seats": seats_a, "status": "completed",
                    "metrics": bs.extract_scenario_metrics(
                        make_benchmark_report("seed_changed", outcome="defeat", seed=1234),
                        wall_clock_seconds=50.0,
                    ),
                },
                {
                    "id": "setup_changed", "mode": "1v1", "topology": "lake", "map": "Crater Lake",
                    "peaceMinutes": 30, "ticksLimit": 160000, "seed": 1234, "seedVerified": True,
                    "prebuilt": True, "warChest": False, "teamRules": "default=local",
                    "seats": seats_a, "status": "completed",
                    "metrics": bs.extract_scenario_metrics(
                        make_benchmark_report("setup_changed", outcome="defeat", seed=1234),
                        wall_clock_seconds=50.0,
                    ),
                },
            ],
            slot_plan=slot_plan,
            work_dir=self.root / "cmp-base",
            game=self.root / "game",
            lockstep=False,
            dry_run=False,
            publish_replays=False,
            suite_wall_clock_seconds=50.0,
            host_audit=audit_ok,
        )

        current = bs.aggregate_suite_summary(
            scenario_results=[
                {
                    "id": "seed_changed", "mode": "1v1", "topology": "lake", "map": "Crater Lake",
                    "peaceMinutes": 30, "ticksLimit": 160000, "seed": 9999, "seedVerified": True,
                    "prebuilt": True, "warChest": False, "teamRules": "default=local",
                    "seats": seats_a, "status": "completed",
                    "metrics": bs.extract_scenario_metrics(
                        make_benchmark_report("seed_changed", outcome="victory", seed=9999),
                        wall_clock_seconds=45.0,
                    ),
                },
                {
                    "id": "setup_changed", "mode": "1v1", "topology": "lake", "map": "Crater Lake",
                    "peaceMinutes": 15, "ticksLimit": 160000, "seed": 1234, "seedVerified": True,
                    "prebuilt": True, "warChest": False, "teamRules": "default=local",
                    "seats": seats_b, "status": "completed",
                    "metrics": bs.extract_scenario_metrics(
                        make_benchmark_report("setup_changed", outcome="victory", seed=1234),
                        wall_clock_seconds=45.0,
                    ),
                },
            ],
            slot_plan=slot_plan,
            work_dir=self.root / "cmp-cur",
            game=self.root / "game",
            lockstep=True,  # suite-level lockstep also differs!
            dry_run=False,
            publish_replays=False,
            suite_wall_clock_seconds=45.0,
            host_audit=audit_ok,
        )

        diff = bs.compare_suite_summaries(current, baseline, baseline_label="base.json")
        self.assertEqual(diff["improved"], 0)
        self.assertEqual(diff["regressed"], 0)
        self.assertEqual(diff["nonComparable"], 2)
        self.assertEqual(diff["comparableScenarios"], 0)
        by_id = {d["id"]: d for d in diff["scenarios"]}
        self.assertEqual(by_id["seed_changed"]["verdict"], "non_comparable")
        self.assertFalse(by_id["seed_changed"]["comparable"])
        self.assertTrue(any("seed" in m for m in by_id["seed_changed"]["inputMismatches"]))
        self.assertTrue(any("lockstep" in m for m in by_id["seed_changed"]["inputMismatches"]))
        self.assertEqual(by_id["setup_changed"]["verdict"], "non_comparable")
        self.assertTrue(any("peaceMinutes" in m for m in by_id["setup_changed"]["inputMismatches"]))
        self.assertTrue(any("seat 1 name" in m for m in by_id["setup_changed"]["inputMismatches"]))

        md = bs.render_suite_report_markdown(dict(current, comparison=diff))
        self.assertIn("**Non-comparable:** 2", md)
        self.assertIn("non_comparable", md)
        self.assertIn("Match inputs differ", md)

    def test_compare_rejects_legacy_unverified_seed_and_missing_resolved_setup(self):
        audit_ok = {
            "passed": True,
            "gameInstall": {"clean": True, "changeCount": 0},
            "localLow": {"clean": True, "changeCount": 0},
            "crusaderCaptain": {"clean": True, "changeCount": 0},
            "hkcu": {"clean": True, "changeCount": 0},
            "processes": {"clean": True, "residualCount": 0, "residual": []},
        }
        slot_plan = bs.compute_slot_plan(2, 16 * 1024 ** 3, 2)
        allied_seats = [
            {"seat": 1, "team": 1, "kind": "frontier", "name": "The Copper Rider", "lordType": -1},
            {"seat": 2, "team": 1, "kind": "frontier", "name": "The Bellfounder", "lordType": -1},
            {"seat": 3, "team": 2, "kind": "custom", "name": "The Iron Warden", "lordType": 30, "castle": "Iron Gate"},
            {"seat": 4, "team": 2, "kind": "custom", "name": "The Kestrel", "lordType": 31, "castle": "Falcon Roost"},
        ]

        # Round 1 legacy schemaVersion=1 non-lockstep 2v2 baseline without seedVerified provenance
        legacy_baseline = {
            "schemaVersion": 1,
            "generatedAt": "2026-12-13T11:30:00+00:00",
            "lockstep": False,
            "aggregate": {},
            "scenarios": [
                {
                    "id": "allied_2v2_skirmish",
                    "mode": "2v2",
                    "map": "MP-Two Falls",
                    "peaceMinutes": 15,
                    "ticksLimit": 130000,
                    "seed": 1234,
                    "prebuilt": True,
                    "warChest": False,
                    "teamRules": "default=local\nshared_distance=80",
                    "seats": allied_seats,
                    "status": "completed",
                    "metrics": bs.extract_scenario_metrics(
                        make_benchmark_report("allied_2v2_skirmish", outcome="defeat", seed=1234),
                        wall_clock_seconds=50.0,
                    ),
                },
                {
                    "id": "orchard_vs_saladin_1v1",
                    "mode": "1v1",
                    "map": "Border Patrol",
                    "peaceMinutes": 15,
                    "ticksLimit": 130000,
                    "seed": 1234,
                    "seedVerified": True,
                    "prebuilt": True,
                    "warChest": False,
                    "teamRules": "default=local",
                    # Classic seat omits resolved lordType!
                    "seats": [
                        {"seat": 1, "team": 1, "kind": "frontier", "name": "The Orchard Keeper", "lordType": -1},
                        {"seat": 2, "team": 2, "kind": "classic", "name": "Saladin"},
                    ],
                    "status": "completed",
                    "metrics": bs.extract_scenario_metrics(
                        make_benchmark_report("orchard_vs_saladin_1v1", outcome="defeat", seed=1234),
                        wall_clock_seconds=40.0,
                    ),
                },
            ],
        }

        current = bs.aggregate_suite_summary(
            scenario_results=[
                {
                    "id": "allied_2v2_skirmish",
                    "mode": "2v2",
                    "topology": "allied-2v2",
                    "map": "MP-Two Falls",
                    "peaceMinutes": 15,
                    "ticksLimit": 130000,
                    "seed": 1234,
                    "seedVerified": True,
                    "prebuilt": True,
                    "warChest": False,
                    "lockstep": False,
                    "teamRules": "default=local\nshared_distance=80",
                    "seats": allied_seats,
                    "status": "completed",
                    "metrics": bs.extract_scenario_metrics(
                        make_benchmark_report("allied_2v2_skirmish", outcome="victory", seed=1234),
                        wall_clock_seconds=45.0,
                    ),
                },
                {
                    "id": "orchard_vs_saladin_1v1",
                    "mode": "1v1",
                    "topology": "classic-skirmish",
                    "map": "Border Patrol",
                    "peaceMinutes": 15,
                    "ticksLimit": 130000,
                    "seed": 1234,
                    "seedVerified": True,
                    "prebuilt": True,
                    "warChest": False,
                    "lockstep": False,
                    "teamRules": "default=local",
                    "seats": [
                        {"seat": 1, "team": 1, "kind": "frontier", "name": "The Orchard Keeper", "lordType": -1},
                        {"seat": 2, "team": 2, "kind": "classic", "name": "Saladin", "lordType": 4},
                    ],
                    "status": "completed",
                    "metrics": bs.extract_scenario_metrics(
                        make_benchmark_report("orchard_vs_saladin_1v1", outcome="victory", seed=1234),
                        wall_clock_seconds=35.0,
                    ),
                },
            ],
            slot_plan=slot_plan,
            work_dir=self.root / "cur-verified",
            game=self.root / "game",
            lockstep=False,
            dry_run=False,
            publish_replays=False,
            suite_wall_clock_seconds=45.0,
            host_audit=audit_ok,
        )

        diff = bs.compare_suite_summaries(current, legacy_baseline, baseline_label="round1.json")
        self.assertEqual(diff["improved"], 0)
        self.assertEqual(diff["comparableScenarios"], 0)
        self.assertEqual(diff["nonComparable"], 2)
        by_id = {d["id"]: d for d in diff["scenarios"]}
        self.assertEqual(by_id["allied_2v2_skirmish"]["verdict"], "non_comparable")
        self.assertTrue(any("provenance" in m for m in by_id["allied_2v2_skirmish"]["inputMismatches"]))
        self.assertEqual(by_id["orchard_vs_saladin_1v1"]["verdict"], "non_comparable")
        self.assertTrue(any("lordType" in m for m in by_id["orchard_vs_saladin_1v1"]["inputMismatches"]))

    def test_aggregate_avg1v1_peak_army_separates_mp_two_falls_outposts_and_preserves_schema_v2_compare(self):
        # Canonical 6-scenario suite annotates MP-Two Falls as having pre-placed outposts and 1v1 maps as False.
        by_canonical_id = {sc.id: sc for sc in bs.CANONICAL_SCENARIOS}
        self.assertTrue(by_canonical_id["allied_2v2_skirmish"].has_preplaced_outposts)
        for sid in (
            "crater_lake_1v1",
            "open_desert_rush_1v1",
            "mountain_chokepoint_1v1",
            "river_crossing_1v1",
            "orchard_vs_saladin_1v1",
        ):
            self.assertFalse(by_canonical_id[sid].has_preplaced_outposts, sid)

        audit_ok = {
            "passed": True,
            "gameInstall": {"clean": True, "changeCount": 0},
            "localLow": {"clean": True, "changeCount": 0},
            "crusaderCaptain": {"clean": True, "changeCount": 0},
            "hkcu": {"clean": True, "changeCount": 0},
            "processes": {"clean": True, "residualCount": 0, "residual": []},
        }
        slot_plan = bs.compute_slot_plan(4, 16 * 1024 ** 3, 6)

        def _make_row(
            spec: bs.ScenarioSpec,
            peak_army: int,
            *,
            include_outpost_flag: bool = True,
            explicit_outpost_flag: bool | None = None,
        ) -> dict:
            seats_rows = []
            next_custom = 30
            for s in spec.seats:
                if s.kind == "frontier":
                    seats_rows.append({"seat": s.seat, "team": s.team, "kind": s.kind, "name": s.name, "lordType": -1})
                elif s.kind == "custom":
                    lt = s.lord_type if s.lord_type is not None else next_custom
                    next_custom += 1
                    seats_rows.append({
                        "seat": s.seat, "team": s.team, "kind": s.kind, "name": s.name,
                        "lordType": lt, "castle": s.castle_name or "Iron Gate",
                    })
                else:
                    seats_rows.append({
                        "seat": s.seat, "team": s.team, "kind": s.kind, "name": s.name,
                        "lordType": s.lord_type if s.lord_type is not None else 4,
                    })
            row = {
                "id": spec.id,
                "mode": spec.mode,
                "topology": spec.topology,
                "map": spec.map_name,
                "peaceMinutes": spec.peace_minutes,
                "ticksLimit": spec.ticks,
                "seed": spec.seed,
                "seedVerified": True,
                "prebuilt": spec.prebuilt,
                "warChest": spec.war_chest,
                "lockstep": True,
                "teamRules": spec.team_rules,
                "seats": seats_rows,
                "status": "completed",
                "metrics": bs.extract_scenario_metrics(
                    make_benchmark_report(spec.id, outcome="victory", peak_army=peak_army, map_name=spec.map_name),
                    wall_clock_seconds=40.0,
                ),
            }
            if include_outpost_flag:
                row["hasPreplacedOutposts"] = (
                    explicit_outpost_flag
                    if explicit_outpost_flag is not None
                    else bool(spec.has_preplaced_outposts)
                )
            return row

        # Full 6-scenario summary: 5 1v1 maps avg 80.0; MP-Two Falls inflated to 860 by 12 pre-placed outposts.
        peaks_cur = {
            "crater_lake_1v1": 72,
            "open_desert_rush_1v1": 84,
            "mountain_chokepoint_1v1": 68,
            "river_crossing_1v1": 91,
            "orchard_vs_saladin_1v1": 85,
            "allied_2v2_skirmish": 860,
        }
        cur_rows = [_make_row(sc, peaks_cur[sc.id]) for sc in bs.CANONICAL_SCENARIOS]
        cur_summary = bs.aggregate_suite_summary(
            scenario_results=cur_rows,
            slot_plan=slot_plan,
            work_dir=self.root / "cur-6map",
            game=self.root / "game",
            lockstep=True,
            dry_run=False,
            publish_replays=False,
            suite_wall_clock_seconds=120.0,
            host_audit=audit_ok,
        )
        self.assertEqual(cur_summary["schemaVersion"], 2)
        self.assertEqual(cur_summary["aggregate"]["avgPeakArmy"], 210.0)
        self.assertEqual(cur_summary["aggregate"]["avg1v1PeakArmy"], 80.0)
        self.assertEqual(cur_summary["aggregate"]["avgNonOutpostPeakArmy"], 80.0)
        sc_by_id = {r["id"]: r for r in cur_summary["scenarios"]}
        self.assertTrue(sc_by_id["allied_2v2_skirmish"]["hasPreplacedOutposts"])
        self.assertFalse(sc_by_id["crater_lake_1v1"]["hasPreplacedOutposts"])

        md_cur = bs.render_suite_report_markdown(cur_summary)
        self.assertIn("Avg 1v1 Peak Army", md_cur)
        self.assertIn("80.0", md_cur)
        self.assertIn("860*", md_cur)
        self.assertIn("pre-placed map outposts", md_cur)

        # 2v2-only (outpost-only) suite yields None for avg1v1PeakArmy and avgNonOutpostPeakArmy.
        only_2v2 = bs.aggregate_suite_summary(
            scenario_results=[_make_row(by_canonical_id["allied_2v2_skirmish"], 860)],
            slot_plan=bs.compute_slot_plan(1, 16 * 1024 ** 3, 1),
            work_dir=self.root / "only-2v2",
            game=self.root / "game",
            lockstep=True,
            dry_run=False,
            publish_replays=False,
            suite_wall_clock_seconds=60.0,
            host_audit=audit_ok,
        )
        self.assertEqual(only_2v2["aggregate"]["avgPeakArmy"], 860.0)
        self.assertIsNone(only_2v2["aggregate"]["avg1v1PeakArmy"])
        self.assertIsNone(only_2v2["aggregate"]["avgNonOutpostPeakArmy"])
        md_2v2 = bs.render_suite_report_markdown(only_2v2)
        self.assertIn("n/a", md_2v2)

        # Comparing two 2v2-only summaries cleanly sets avg1v1PeakArmy delta to None.
        diff_2v2 = bs.compare_suite_summaries(only_2v2, only_2v2, baseline_label="2v2-base.json")
        self.assertIsNone(diff_2v2["aggregateDeltas"]["avg1v1PeakArmy"])
        self.assertIsNone(diff_2v2["aggregateDeltas"]["avgNonOutpostPeakArmy"])

        # Schema v2 backward compatibility: compare new summary (1v1 avg 95.0, MP-Two Falls 600 -> avgPeakArmy 179.2)
        # against a legacy schema v2 baseline (1v1 avg 80.0, MP-Two Falls 950 -> avgPeakArmy 225.0) lacking
        # avg1v1PeakArmy, avgNonOutpostPeakArmy, and scenario hasPreplacedOutposts fields.
        peaks_legacy = {
            "crater_lake_1v1": 72,
            "open_desert_rush_1v1": 84,
            "mountain_chokepoint_1v1": 68,
            "river_crossing_1v1": 91,
            "orchard_vs_saladin_1v1": 85,
            "allied_2v2_skirmish": 950,
        }
        legacy_v2_baseline = {
            "schemaVersion": 2,
            "generatedAt": "2026-12-18T10:00:00+00:00",
            "passed": True,
            "dryRun": False,
            "lockstep": True,
            "aggregate": {
                "totalScenarios": 6,
                "completedScenarios": 6,
                "failedScenarios": 0,
                "victories": 6,
                "defeats": 0,
                "unresolved": 0,
                "winRate": 1.0,
                "avgSurvivalTick": 85000.0,
                "avgPeakArmy": 225.0,
                "totalRecruits": 1260,
                "totalStoneMined": 2640,
                "totalIronMined": 1860,
                "totalBuildingsLost": 24,
                "suiteWallClockSeconds": 120.0,
            },
            "scenarios": [
                _make_row(sc, peaks_legacy[sc.id], include_outpost_flag=False)
                for sc in bs.CANONICAL_SCENARIOS
            ],
        }
        peaks_improved = {
            "crater_lake_1v1": 87,
            "open_desert_rush_1v1": 99,
            "mountain_chokepoint_1v1": 83,
            "river_crossing_1v1": 106,
            "orchard_vs_saladin_1v1": 100,
            "allied_2v2_skirmish": 600,
        }
        improved_summary = bs.aggregate_suite_summary(
            scenario_results=[_make_row(sc, peaks_improved[sc.id]) for sc in bs.CANONICAL_SCENARIOS],
            slot_plan=slot_plan,
            work_dir=self.root / "improved-6map",
            game=self.root / "game",
            lockstep=True,
            dry_run=False,
            publish_replays=False,
            suite_wall_clock_seconds=115.0,
            host_audit=audit_ok,
        )
        self.assertEqual(improved_summary["aggregate"]["avg1v1PeakArmy"], 95.0)
        self.assertEqual(improved_summary["aggregate"]["avgPeakArmy"], 179.2)

        cmp_v2 = bs.compare_suite_summaries(improved_summary, legacy_v2_baseline, baseline_label="legacy-v2.json")
        self.assertEqual(cmp_v2["comparableScenarios"], 6)
        self.assertEqual(cmp_v2["nonComparable"], 0)
        # Raw 6-map avgPeakArmy drops (-45.8) due to MP-Two Falls outpost swing, while avg1v1PeakArmy shows true +15.0 gain.
        self.assertEqual(cmp_v2["aggregateDeltas"]["avgPeakArmy"], -45.8)
        self.assertEqual(cmp_v2["aggregateDeltas"]["avg1v1PeakArmy"], 15.0)
        self.assertEqual(cmp_v2["aggregateDeltas"]["avgNonOutpostPeakArmy"], 15.0)
        cmp_by_id = {d["id"]: d for d in cmp_v2["scenarios"]}
        self.assertTrue(cmp_by_id["allied_2v2_skirmish"]["hasPreplacedOutposts"])
        self.assertFalse(cmp_by_id["crater_lake_1v1"]["hasPreplacedOutposts"])

        md_cmp = bs.render_suite_report_markdown(dict(improved_summary, comparison=cmp_v2))
        self.assertIn("Aggregate Peak Army Δ:", md_cmp)
        self.assertIn("1v1 `+15.00`", md_cmp)

        # Custom manifest supports explicit boolean has_preplaced_outposts and distinguishes avg1v1PeakArmy vs avgNonOutpostPeakArmy.
        custom_manifest = self.root / "outpost_manifest.json"
        custom_manifest.write_text(json.dumps({
            "scenarios": [
                {
                    "id": "outpost_1v1",
                    "map": "Crater Lake",
                    "has_preplaced_outposts": True,
                    "seats": [
                        {"seat": 1, "team": 1, "kind": "frontier", "name": "The Copper Rider"},
                        {"seat": 2, "team": 2, "kind": "classic", "name": "Saladin"},
                    ],
                },
                {
                    "id": "clean_2v2",
                    "map": "Border Patrol",
                    "has_preplaced_outposts": False,
                    "seats": [
                        {"seat": 1, "team": 1, "kind": "frontier", "name": "The Copper Rider"},
                        {"seat": 2, "team": 1, "kind": "frontier", "name": "The Bellfounder"},
                        {"seat": 3, "team": 2, "kind": "classic", "name": "Saladin"},
                        {"seat": 4, "team": 2, "kind": "classic", "name": "Wolf"},
                    ],
                },
            ]
        }), encoding="utf-8")
        loaded_custom = bs.load_manifest(custom_manifest)
        self.assertIs(loaded_custom[0].has_preplaced_outposts, True)
        self.assertIs(loaded_custom[1].has_preplaced_outposts, False)
        roundtrip_dict = bs.scenario_spec_to_manifest_dict(loaded_custom[0])
        self.assertIs(roundtrip_dict["has_preplaced_outposts"], True)

        mixed_summary = bs.aggregate_suite_summary(
            scenario_results=[
                _make_row(loaded_custom[0], 500, explicit_outpost_flag=True),
                _make_row(loaded_custom[1], 110, explicit_outpost_flag=False),
            ],
            slot_plan=bs.compute_slot_plan(2, 16 * 1024 ** 3, 2),
            work_dir=self.root / "mixed-custom",
            game=self.root / "game",
            lockstep=True,
            dry_run=False,
            publish_replays=False,
            suite_wall_clock_seconds=50.0,
            host_audit=audit_ok,
        )
        self.assertEqual(mixed_summary["aggregate"]["avgPeakArmy"], 305.0)
        self.assertEqual(mixed_summary["aggregate"]["avg1v1PeakArmy"], 500.0)
        self.assertEqual(mixed_summary["aggregate"]["avgNonOutpostPeakArmy"], 110.0)

        bad_outpost_manifest = self.root / "bad_outpost_manifest.json"
        bad_outpost_manifest.write_text(json.dumps({
            "scenarios": [{
                "id": "bad_flag",
                "map": "Crater Lake",
                "has_preplaced_outposts": "yes",
                "seats": [
                    {"seat": 1, "team": 1, "kind": "frontier", "name": "The Copper Rider"},
                    {"seat": 2, "team": 2, "kind": "classic", "name": "Saladin"},
                ],
            }]
        }), encoding="utf-8")
        with self.assertRaises(bs.ManifestValidationError):
            bs.load_manifest(bad_outpost_manifest)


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

    @unittest.skipUnless(os.name == "nt", "Windows .NET Framework compiler required")
    def test_csharp_benchmark_event_tracker_and_telemetry_contracts(self):
        """Compile and run managed C# assertions against BenchmarkEventTracker (zero native DLL)."""
        fw = framework_dir()
        game = find_game()
        data = game / (GAME_NAME + "_Data") if game else None
        if not (fw / "csc.exe").is_file() or data is None or not all(
            (data / "Managed" / f"{n}.dll").is_file() for n in MANAGED
        ):
            self.skipTest("Installed DE managed assemblies or csc.exe unavailable on this host")

        driver_cs = r"""
using System;
using System.Collections.Generic;

internal static class BenchmarkEventTrackerSelfTest
{
    private static void Assert(bool cond, string message)
    {
        if (!cond) throw new Exception("Assertion failed: " + message);
    }

    public static int Main()
    {
        var events = new List<object>
        {
            new { tick = 100, message = "Team enclosure for seats 1, 2 with 12 terrain tiles." },
            new { tick = 120, message = "Adopted team enclosure 0 for seats 1,2." },
            new { tick = 500, message = "Providing relief to allied seat 2" },
            new { tick = 900, message = "Allied seat 2 has restored its defenses; ending relief." },
            new { tick = 1200, message = "Sent 25 STORED_STONE_BLOCKS to allied seat 2" },
            new { tick = 1800, message = "Sent 10 STORED_FOOD_APPLES to allied seat 1" },
            new { tick = 4200, message = "Assigned perimeter complete around 2 keeps. Standing perimeter tiles by seat: 1=40, 2=35." },
            new { tick = 8900, message = "Assigned perimeter complete around 2 keeps. Standing perimeter tiles by seat: 1=60, 2=55." },
        };

        // Wall seal event matching & CombineSealTicks
        Assert(BenchmarkEventTracker.FirstMatchingTick(events, BenchmarkEventTracker.IsWallSealMessage) == 4200,
            "Expected earliest wall seal tick 4200");
        Assert(BenchmarkEventTracker.CombineSealTicks(0, 0) == 0, "Unsealed must remain 0");
        Assert(BenchmarkEventTracker.CombineSealTicks(4201, 4200) == 4200, "Earliest seal tick must win");
        Assert(BenchmarkEventTracker.CombineSealTicks(0, 4200) == 4200, "Event tick must work when step flag missed");

        // Shared wall adoption excludes host publication and credits follower adoption only
        Assert(BenchmarkEventTracker.CountMatching(events, BenchmarkEventTracker.IsSharedWallAdoptionMessage) == 1,
            "Only 'Adopted team enclosure ' should match shared wall adoption message");
        Assert(!BenchmarkEventTracker.IsSharedWallAdoptionMessage("Team enclosure for seats 1, 2 with 12 terrain tiles."),
            "Host team enclosure publication must not match follower adoption message");
        Assert(!BenchmarkEventTracker.IsFollowerSharedWallState(1, new[] { 1, 2 }, "c:/plan"),
            "Host/architect seat must not be credited as follower adoption");
        Assert(BenchmarkEventTracker.IsFollowerSharedWallState(2, new[] { 1, 2 }, "c:/plan"),
            "Follower seat with 2-keep wallPlanPath must be credited as follower adoption");
        Assert(!BenchmarkEventTracker.IsFollowerSharedWallState(2, new[] { 2 }, "c:/plan"),
            "Single-keep plan must not be credited as shared wall adoption");
        Assert(!BenchmarkEventTracker.IsFollowerSharedWallState(2, new[] { 1, 2 }, null),
            "Missing wallPlanPath must not be credited");

        // Relief and ally gift counters must be strictly disjoint
        Assert(BenchmarkEventTracker.CountMatching(events, BenchmarkEventTracker.IsReliefMessage) == 1,
            "Relief count must count only 'Providing relief to allied seat '");
        Assert(BenchmarkEventTracker.CountMatching(events, BenchmarkEventTracker.IsAllyGiftMessage) == 2,
            "Gift count must count only 'Sent <amount> <good> to allied seat <id>'");
        Assert(!BenchmarkEventTracker.IsAllyGiftMessage("Providing relief to allied seat 2"),
            "Relief announcement must never match gift counter");
        Assert(!BenchmarkEventTracker.IsReliefMessage("Sent 25 STORED_STONE_BLOCKS to allied seat 2"),
            "Gift announcement must never match relief counter");

        return 0;
    }
}
"""
        with headless.temporary_slot() as slot:
            driver_path = slot.work / "BenchmarkEventTrackerSelfTest.cs"
            driver_path.write_text(driver_cs, encoding="utf-8")
            exe = slot.work / "BenchmarkEventTrackerSelfTest.exe"
            refs = [fw / "System.Web.Extensions.dll"] + [data / "Managed" / (name + ".dll") for name in MANAGED]
            command = [
                str(fw / "csc.exe"),
                "/nologo",
                "/utf8output",
                "/unsafe",
                "/platform:x64",
                "/main:BenchmarkEventTrackerSelfTest",
                "/out:" + str(exe),
                *("/r:" + str(ref) for ref in refs),
                *(str(src) for src in bs.benchmark_cs_sources()),
                str(driver_path),
            ]
            slot.compile(command)
            completed = slot.run([str(exe)], cwd=slot.work, timeout=30)
            self.assertEqual(completed.returncode, 0, completed.stderr or completed.stdout)


class PosixWineAndRemoteOffloadTests(BenchmarkSuiteTestBase):
    def _make_linux_direct_data_environment(self) -> tuple[Path, Path, Path]:
        """Create a direct Linux Data directory layout (~/.local/share/crushader-verification/Data)."""
        data = self.root / "Data"
        maps_dir = data / "StreamingAssets/Maps"
        managed_dir = data / "Managed"
        native_dll = data / "Plugins/x86_64/CrusaderDE.dll"
        maps_dir.mkdir(parents=True, exist_ok=True)
        managed_dir.mkdir(parents=True, exist_ok=True)
        native_dll.parent.mkdir(parents=True, exist_ok=True)
        native_dll.write_bytes(b"native-de-282")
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

        profile = self.root / "profile"
        (profile / "Maps").mkdir(parents=True, exist_ok=True)

        _win_game, _win_profile, lords = make_fake_environment(self.root / "lords-src")
        return data, profile, lords

    def _clean_auditor(self, game: Path, profile: Path) -> bs.HostAuditor:
        return bs.HostAuditor(
            install_root=game,
            local_low_root=profile.parent.parent if profile.parent.parent.exists() else profile,
            captain_root=self.root / "empty-captain",
            hkcu_snapshot_fn=lambda _sub: {},
            process_snapshot_fn=lambda: (),
        )

    def test_prebuilt_runner_sha256_verification_pass_tamper_reject_and_build_only(self):
        game, profile, lords = make_fake_environment(self.root)
        prebuilt = self.root / "prebuilt/BenchmarkMatch.exe"
        prebuilt.parent.mkdir(parents=True)
        payload_bytes = b"MZ-prebuilt-benchmark-runner-v1"
        prebuilt.write_bytes(payload_bytes)
        good_sha = hashlib.sha256(payload_bytes).hexdigest()
        wrong_sha = hashlib.sha256(b"MZ-tampered-runner").hexdigest()

        # Direct verification passes (including uppercase + surrounding whitespace) and rejects tamper/malformed/missing.
        resolved, actual = bs.verify_prebuilt_runner(prebuilt, good_sha)
        self.assertEqual(resolved, prebuilt.resolve())
        self.assertEqual(actual, good_sha)
        self.assertEqual(bs.verify_prebuilt_runner(prebuilt, "  " + good_sha.upper() + " ")[1], good_sha)

        with self.assertRaisesRegex(bs.PrebuiltRunnerError, "SHA-256 mismatch"):
            bs.verify_prebuilt_runner(prebuilt, wrong_sha)
        for bad_hash in ("", "   ", "abc123", "z" * 64, good_sha + "f"):
            with self.subTest(bad_hash=bad_hash), self.assertRaises(bs.PrebuiltRunnerError):
                bs.verify_prebuilt_runner(prebuilt, bad_hash)
        with self.assertRaises(FileNotFoundError):
            bs.verify_prebuilt_runner(self.root / "does-not-exist.exe", good_sha)

        # --runner-sha256 without --prebuilt-runner fails closed.
        with self.assertRaises(bs.PrebuiltRunnerError):
            bs.run_suite(
                scenario_filters=["crater_lake_1v1"],
                work_dir=self.root / "no-runner",
                game=game,
                profile=profile,
                lords_root=lords,
                runner_sha256=good_sha,
            )

        # Tampered --prebuilt-runner fails closed BEFORE HostAuditor.capture(), compiler, or worker runs.
        audit_calls = 0

        class CountingAuditor(bs.HostAuditor):
            def capture(self):
                nonlocal audit_calls
                audit_calls += 1
                return super().capture()

        auditor = CountingAuditor(
            install_root=game,
            local_low_root=profile.parent.parent,
            captain_root=self.root / "empty-captain",
            hkcu_snapshot_fn=lambda _sub: {},
            process_snapshot_fn=lambda: (),
        )
        with self.assertRaisesRegex(bs.PrebuiltRunnerError, "SHA-256 mismatch"):
            bs.run_suite(
                scenario_filters=["crater_lake_1v1"],
                work_dir=self.root / "tampered-run",
                game=game,
                profile=profile,
                lords_root=lords,
                prebuilt_runner=prebuilt,
                runner_sha256=wrong_sha,
                auditor=auditor,
            )
        self.assertEqual(audit_calls, 0)

        # Valid --prebuilt-runner + --runner-sha256 stages verified bytes and skips compiler_fn completely.
        seen_runner = {}

        def fake_worker(resolved_sc, *, work_root, data_dir, runner_exe, lockstep, record_replay, timeout):
            seen_runner["path"] = runner_exe
            seen_runner["bytes"] = Path(runner_exe).read_bytes()
            sc_dir = work_root / "scenarios" / resolved_sc.spec.id
            sc_dir.mkdir(parents=True, exist_ok=True)
            log_path = sc_dir / "runner.log"
            log_path.write_text("ok\n", encoding="utf-8")
            report_path = sc_dir / "report.json"
            report_path.write_text(
                json.dumps(make_benchmark_report(resolved_sc.spec.id, map_name=resolved_sc.map_path.stem)),
                encoding="utf-8",
            )
            return 0, report_path, log_path, 0.1

        summary = bs.run_suite(
            scenario_filters=["crater_lake_1v1"],
            work_dir=self.root / "prebuilt-ok",
            game=game,
            profile=profile,
            lords_root=lords,
            prebuilt_runner=prebuilt,
            runner_sha256=good_sha,
            available_ram_fn=lambda: 10 * 1024 ** 3,
            verify_engine_fn=lambda g: g / (GAME_NAME + "_Data"),
            compiler_fn=lambda *_a, **_kw: (_ for _ in ()).throw(AssertionError("compiler must not run")),
            worker_runner_fn=fake_worker,
            auditor=self._clean_auditor(game, profile),
        )
        self.assertTrue(summary["passed"], summary)
        self.assertEqual(summary["prebuiltRunnerSha256"], good_sha)
        self.assertEqual(seen_runner["bytes"], payload_bytes)
        self.assertEqual(Path(seen_runner["path"]).name, "BenchmarkMatch.exe")

        # --build-only compiles once, records runnerPath + runnerSha256, and runs zero scenarios.
        build_work = self.root / "build-only-work"

        def fake_compile(_data, stage, *, slot, lockstep=False):
            exe = stage / "BenchmarkMatch.exe"
            exe.write_bytes(payload_bytes)
            return exe

        build_res = bs.run_suite(
            work_dir=build_work,
            game=game,
            profile=profile,
            lords_root=lords,
            lockstep=True,
            build_only=True,
            verify_engine_fn=lambda g: g / (GAME_NAME + "_Data"),
            compiler_fn=fake_compile,
            worker_runner_fn=lambda *_a, **_kw: (_ for _ in ()).throw(AssertionError("worker must not run")),
        )
        self.assertTrue(build_res["passed"])
        self.assertTrue(build_res["buildOnly"])
        self.assertEqual(build_res["runnerSha256"], good_sha)
        self.assertTrue((build_work / "build-manifest.json").is_file())

        # POSIX live run without --prebuilt-runner fails closed.
        with patch.object(bs.os, "name", "posix"):
            with self.assertRaisesRegex(bs.PrebuiltRunnerError, "--prebuilt-runner"):
                bs.run_suite(
                    scenario_filters=["crater_lake_1v1"],
                    work_dir=self.root / "posix-missing-prebuilt",
                    game=game,
                    profile=profile,
                    lords_root=lords,
                )

    def test_posix_request_json_z_drive_translation_and_lc_all_utf8(self):
        data_dir, profile, lords = self._make_linux_direct_data_environment()
        headless_root = self.root / "posix-headless"
        headless_root.mkdir()
        prefix_template = self.root / "wine-template"
        (prefix_template / "dosdevices").mkdir(parents=True)
        (prefix_template / "system.reg").write_text("WINE REGISTRY Version 2\n", encoding="utf-8")

        resolved = bs.validate_manifest(
            bs.filter_scenarios(bs.CANONICAL_SCENARIOS, ["crater_lake_1v1"]),
            game=data_dir,
            profile=profile,
            lords_root=lords,
        )[0]

        # Direct build_scenario_request_payload check for wine_paths=True vs False.
        report_file = headless_root / "scenarios/crater_lake_1v1/report.json"
        wine_req = bs.build_scenario_request_payload(
            resolved, report_path=report_file, lockstep=True, record_replay=True, wine_paths=True,
        )
        self.assertTrue(wine_req["mapPath"].startswith("Z:\\") and "/" not in wine_req["mapPath"])
        self.assertTrue(wine_req["reportPath"].startswith("Z:\\") and "/" not in wine_req["reportPath"])
        for seat in wine_req["seats"]:
            if "profilePath" in seat:
                self.assertTrue(seat["profilePath"].startswith("Z:\\") and "/" not in seat["profilePath"])
            if "castlePath" in seat:
                self.assertTrue(seat["castlePath"].startswith("Z:\\") and "/" not in seat["castlePath"])

        win_req = bs.build_scenario_request_payload(
            resolved, report_path=report_file, lockstep=True, record_replay=True, wine_paths=False,
        )
        self.assertEqual(win_req["mapPath"], str(resolved.map_path))
        self.assertEqual(win_req["reportPath"], str(report_file))

        # Full run_scenario_worker under mocked POSIX: translates CLI args + request.json and sets LC_ALL=C.UTF-8.
        captured = {}
        real_realpath = os.path.realpath

        def fake_realpath(path, **kwargs):
            text = os.fspath(path)
            if text.replace("\\", "/").endswith("/dosdevices/z:"):
                return "/"
            return real_realpath(path, **kwargs)

        def fake_slot_run(slot, command, *, timeout, cwd=None, stdout=None, stderr=None):
            captured["command"] = list(command)
            captured["env"] = dict(slot.env)
            captured["isolate"] = slot._isolate_wineprefix
            captured["request_on_disk"] = json.loads((slot.work / "request.json").read_text(encoding="utf-8"))
            return subprocess.CompletedProcess(command, 0)

        with patch.object(headless.os, "name", "posix"), \
                patch.dict(os.environ, {
                    "CRUSADER_HEADLESS_ROOT": str(headless_root),
                    "CRUSADER_WINEPREFIX_TEMPLATE": str(prefix_template),
                }, clear=True), \
                patch.object(headless.os.path, "realpath", side_effect=fake_realpath), \
                patch.object(headless.Slot, "run", fake_slot_run):
            rc, report_path, log_path, _elapsed = bs.run_scenario_worker(
                resolved,
                work_root=headless_root / "run-1",
                data_dir=data_dir,
                runner_exe=headless_root / "BenchmarkMatch.exe",
                lockstep=True,
                record_replay=False,
                timeout=120,
            )

        self.assertEqual(rc, 0)
        self.assertTrue(captured["isolate"])
        self.assertEqual(captured["env"]["LC_ALL"], "C.UTF-8")
        self.assertTrue(captured["command"][1].startswith("Z:\\") and "/" not in captured["command"][1])
        self.assertTrue(captured["command"][2].startswith("Z:\\") and captured["command"][2].endswith(r"\request.json"))
        req_disk = captured["request_on_disk"]
        self.assertTrue(req_disk["mapPath"].startswith("Z:\\") and "/" not in req_disk["mapPath"])
        self.assertTrue(req_disk["reportPath"].startswith("Z:\\") and "/" not in req_disk["reportPath"])
        custom_seat = next(s for s in req_disk["seats"] if s["kind"] == "custom")
        self.assertTrue(custom_seat["profilePath"].startswith("Z:\\") and "/" not in custom_seat["profilePath"])
        self.assertTrue(custom_seat["castlePath"].startswith("Z:\\") and "/" not in custom_seat["castlePath"])
        self.assertTrue(log_path.is_file())
        self.assertEqual(report_path.name, "report.json")

    def test_posix_proc_audit_temp_dir_and_linux_wine_metadata(self):
        fake_proc = self.root / "proc"
        fake_tmp = self.root / "tmp"
        fake_data = self.root / "data"
        for d in (fake_proc, fake_tmp, fake_data):
            d.mkdir(parents=True)
        (fake_data / "CrusaderDE.dll").write_bytes(b"v1")

        def add_proc(pid: int, comm: str, cmdline: bytes) -> Path:
            pdir = fake_proc / str(pid)
            pdir.mkdir(parents=True, exist_ok=True)
            (pdir / "comm").write_text(comm + "\n", encoding="utf-8")
            (pdir / "cmdline").write_bytes(cmdline)
            return pdir

        # Benign host processes that mention BenchmarkMatch.exe or wine64 only as CLI args must NOT trigger false positives.
        add_proc(1001, "python3", b"python3\x00Tools/benchmark_suite.py\x00--prebuilt-runner\x00/opt/BenchmarkMatch.exe\x00")
        add_proc(1002, "bash", b"bash\x00-c\x00wine64 /opt/Captain.exe\x00")
        add_proc(1003, "sshd", b"/usr/sbin/sshd\x00-D\x00")
        add_proc(1004, "sh", b"sh -c 'Z:\\home\\ubuntu\\BenchmarkMatch.exe'\x00")

        self.assertEqual(bs.snapshot_posix_watched_processes(proc_root=fake_proc), ())

        # Clean linux-wine audit skips Windows HKCU/Toolhelp32 probes and records explicit platform metadata.
        auditor = bs.HostAuditor(
            install_root=fake_data,
            temp_root=fake_tmp,
            platform="linux-wine",
            proc_root=fake_proc,
        )
        with patch.object(bs, "snapshot_hkcu_tree", side_effect=AssertionError("HKCU must be skipped on linux-wine")):
            before = auditor.capture()
            after_clean = auditor.capture()
        clean = auditor.compare(before, after_clean)
        self.assertTrue(clean["passed"])
        self.assertEqual(clean["platform"], "linux-wine")
        self.assertTrue(clean["hkcu"]["skipped"])
        self.assertTrue(clean["hkcu"]["clean"])
        self.assertIsNone(clean["targets"]["hkcu"])
        self.assertEqual(clean["processes"]["probe"], "procfs")
        self.assertEqual(clean["processes"]["strayCount"], 0)
        self.assertTrue(clean["tempDir"]["clean"])

        # Stray wine64/wineserver/BenchmarkMatch.exe processes + dirty temp file fail the linux-wine audit.
        add_proc(4201, "wineserver", b"/usr/lib/x86_64-linux-gnu/wine/wineserver\x00")
        add_proc(4202, "wine64", b"/usr/bin/wine64\x00/home/ubuntu/Captain.exe\x00")
        add_proc(4203, "BenchmarkMatch.", b"Z:\\home\\ubuntu\\BenchmarkMatch.exe\x00Z:\\data\x00")
        (fake_tmp / "wine-stray.tmp").write_text("leftover", encoding="utf-8")

        detected = bs.snapshot_posix_watched_processes(proc_root=fake_proc)
        self.assertEqual(detected, ((4201, "wineserver"), (4202, "Captain.exe"), (4203, "BenchmarkMatch.exe")))

        after_dirty = auditor.capture()
        dirty = auditor.compare(before, after_dirty)
        self.assertFalse(dirty["passed"])
        self.assertEqual(dirty["platform"], "linux-wine")
        self.assertFalse(dirty["tempDir"]["clean"])
        self.assertIn("wine-stray.tmp", dirty["tempDir"]["added"])
        self.assertFalse(dirty["processes"]["clean"])
        self.assertEqual(dirty["processes"]["strayCount"], 3)
        self.assertEqual(dirty["processes"]["residualCount"], 3)

        # Even if a stray wineserver was already present before capture, linux-wine audit still fails zero-stray check.
        after_still_stray = auditor.capture()
        still_dirty = auditor.compare(after_dirty, after_still_stray)
        self.assertFalse(still_dirty["passed"])
        self.assertFalse(still_dirty["processes"]["clean"])
        self.assertEqual(still_dirty["processes"]["strayCount"], 3)

        # Markdown renders linux-wine platform metadata, Temp Dir row, and skipped HKCU cleanly.
        slot_plan = bs.compute_slot_plan(None, 8 * 1024 ** 3, 2, cpu_cores=4, posix_mode=True)
        md = bs.render_suite_report_markdown(bs.aggregate_suite_summary(
            scenario_results=[],
            slot_plan=slot_plan,
            work_dir=self.root / "w",
            game=fake_data,
            lockstep=True,
            dry_run=True,
            publish_replays=False,
            suite_wall_clock_seconds=0.1,
            host_audit=dirty,
        ))
        self.assertIn("platform: linux-wine", md)
        self.assertIn("skipped (linux-wine)", md)
        self.assertIn("Temp Dir", md)
        self.assertIn("wineserver", md)

    def test_posix_wine_tmp_container_lifecycle_and_single_string_proc_cmdline_regressions(self):
        # Regression #1: /tmp/.wine-<uid> container creation and mtime bump after clean server-* teardown MUST pass,
        # while leaked .wine-<uid>/server-* entries or non-directory .wine-* files MUST still fail.
        wine_tmp = self.root / "wine-tmp-regression"
        wine_tmp.mkdir()
        empty_proc = self.root / "empty-proc-regression"
        empty_proc.mkdir()
        fake_data = self.root / "data-regression"
        fake_data.mkdir()

        auditor = bs.HostAuditor(
            install_root=fake_data,
            temp_root=wine_tmp,
            platform="linux-wine",
            proc_root=empty_proc,
        )

        # Case A: .wine-1000 did not exist before; wineserver creates server-1-2 and removes it cleanly on shutdown.
        before_a = auditor.capture()
        wine_uid_dir = wine_tmp / ".wine-1000"
        server_a = wine_uid_dir / "server-1-2"
        server_a.mkdir(parents=True)
        (server_a / "socket").write_bytes(b"")
        (server_a / "socket").unlink()
        server_a.rmdir()
        after_a = auditor.capture()
        report_a = auditor.compare(before_a, after_a)
        self.assertTrue(report_a["passed"], report_a)
        self.assertTrue(report_a["tempDir"]["clean"], report_a["tempDir"])

        # Case B: pre-existing .wine-1000 gets its mtime bumped by a clean server-1-3 create + remove.
        before_b = auditor.capture()
        server_b = wine_uid_dir / "server-1-3"
        server_b.mkdir()
        server_b.rmdir()
        bumped_ns = wine_uid_dir.stat().st_mtime_ns + 5_000_000_000
        os.utime(wine_uid_dir, ns=(bumped_ns, bumped_ns))
        after_b = auditor.capture()
        report_b = auditor.compare(before_b, after_b)
        self.assertTrue(report_b["passed"], report_b)
        self.assertTrue(report_b["tempDir"]["clean"], report_b["tempDir"])

        # Case C: leaked .wine-1000/server-1-4 (and child socket) MUST fail tempDir audit.
        server_leaked = wine_uid_dir / "server-1-4"
        server_leaked.mkdir()
        (server_leaked / "socket").write_bytes(b"leaked")
        after_leaked = auditor.capture()
        report_leaked = auditor.compare(before_b, after_leaked)
        self.assertFalse(report_leaked["passed"])
        self.assertFalse(report_leaked["tempDir"]["clean"])
        self.assertIn(".wine-1000/server-1-4", report_leaked["tempDir"]["added"])
        self.assertIn(".wine-1000/server-1-4/socket", report_leaked["tempDir"]["added"])

        # Case D: stray regular file named .wine-file (not a container directory) MUST still fail.
        (server_leaked / "socket").unlink()
        server_leaked.rmdir()
        (wine_tmp / ".wine-stray-file").write_text("stray", encoding="utf-8")
        after_stray_file = auditor.capture()
        report_stray_file = auditor.compare(before_b, after_stray_file)
        self.assertFalse(report_stray_file["passed"])
        self.assertIn(".wine-stray-file", report_stray_file["tempDir"]["added"])

        # Regression #2: Wine overwrites /proc/<pid>/cmdline with a single NUL-terminated space-separated Windows line.
        wine_proc = self.root / "wine-proc-regression"
        wine_proc.mkdir()

        def add_proc(pid: int, comm: str, cmdline: bytes) -> None:
            pdir = wine_proc / str(pid)
            pdir.mkdir(parents=True, exist_ok=True)
            (pdir / "comm").write_text(comm + "\n", encoding="utf-8")
            (pdir / "cmdline").write_bytes(cmdline)

        add_proc(5555, "BenchmarkMatch.", b"Z:\\home\\ubuntu\\build\\BenchmarkMatch.exe Z:\\home\\ubuntu\\Data Z:\\home\\ubuntu\\request.json\x00")
        add_proc(5556, "Captain.exe", b"Z:\\home\\ubuntu\\Captain.exe Z:\\home\\ubuntu\\Data Z:\\home\\ubuntu\\work\x00")
        add_proc(5557, "Stronghold Crus", b'"Z:\\home\\ubuntu\\My Games\\Stronghold Crusader Definitive Edition.exe" --headless\x00')
        add_proc(5558, "BenchmarkMatch.", b"opaque-cmdline-without-exe\x00")
        add_proc(5559, "winedevice.exe", b"C:\\windows\\system32\\winedevice.exe --service\x00")
        # Benign shells/interpreters still ignored even with single-string cmdlines.
        add_proc(5560, "sh", b"sh -c 'Z:\\home\\ubuntu\\BenchmarkMatch.exe Z:\\data'\x00")
        add_proc(5561, "python3", b"python3\x00Tools/benchmark_suite.py\x00--prebuilt-runner\x00/opt/BenchmarkMatch.exe\x00")
        add_proc(5562, "sh", b"sh -c /tmp/BenchmarkMatch.exe\x00")

        detected = bs.snapshot_posix_watched_processes(proc_root=wine_proc)
        self.assertEqual(
            detected,
            (
                (5555, "BenchmarkMatch.exe"),
                (5556, "Captain.exe"),
                (5557, "Stronghold Crusader Definitive Edition.exe"),
                (5558, "BenchmarkMatch."),
                (5559, "winedevice.exe"),
            ),
        )

        # Non-blocking note checks: --remote-python ~/venv/bin/python3 expands $HOME and POSIX --build-only exits 2 cleanly.
        tilde_py_cmds = bs.build_remote_offload_commands(
            remote_host="msip",
            remote_data="~/.local/share/crushader-verification/Data",
            remote_work_root="~/.local/share/crushader-verification/headless",
            remote_run_dir="~/.local/share/crushader-verification/headless/offload-py",
            local_runner=self.root / "BenchmarkMatch.exe",
            local_bundle=self.root / "offload-bundle.tar.gz",
            local_work_dir=self.root / "local-out",
            runner_sha256="a" * 64,
            remote_python="~/venv/bin/python3",
        )
        self.assertIn('"$HOME"/venv/bin/python3 -B ', tilde_py_cmds["execute"][-1])

        data_dir, profile, _lords = self._make_linux_direct_data_environment()
        fake_dll_sha = hashlib.sha256((data_dir / bs.NATIVE_DLL_REL).read_bytes()).hexdigest()
        headless_root = self.root / "posix-build-only-root"
        headless_root.mkdir()
        with patch.object(headless.os, "name", "posix"), \
                patch.dict(os.environ, {"CRUSADER_HEADLESS_ROOT": str(headless_root)}, clear=True), \
                patch.object(bs, "NATIVE_SHA256", fake_dll_sha), \
                contextlib.redirect_stderr(io.StringIO()) as err_buf:
            rc = bs.main([
                "--build-only",
                "--game", str(data_dir),
                "--work-dir", str(headless_root / "build-only-posix"),
            ])
        self.assertEqual(rc, 2)
        self.assertIn("csc.exe", err_buf.getvalue())

    def test_posix_slot_caps_for_1v1_2v2_and_per_slot_isolated_wineprefix(self):
        gib = 1024 ** 3

        # /proc/cpuinfo parser accurately counts physical cores on hyperthreaded MSI GE72 (4C/8T) and 2C/4T hosts.
        cpuinfo_ge72 = self.root / "cpuinfo-ge72"
        stanzas_4c8t = []
        for idx in range(8):
            stanzas_4c8t.append(f"processor\t: {idx}\nphysical id\t: 0\ncore id\t\t: {idx % 4}\n")
        cpuinfo_ge72.write_text("\n".join(stanzas_4c8t), encoding="ascii")
        self.assertEqual(bs.detect_posix_cpu_cores(cpuinfo_ge72), 4)

        cpuinfo_2c4t = self.root / "cpuinfo-2c4t"
        stanzas_2c4t = []
        for idx in range(4):
            stanzas_2c4t.append(f"processor\t: {idx}\nphysical id\t: 0\ncore id\t\t: {idx % 2}\n")
        cpuinfo_2c4t.write_text("\n".join(stanzas_2c4t), encoding="ascii")
        self.assertEqual(bs.detect_posix_cpu_cores(cpuinfo_2c4t), 2)

        # POSIX slot caps: 4C (MSI GE72) -> 3 for 1v1, 2 for 2v2; 2C -> 2 for 1v1, 1 for 2v2.
        p_4c_1v1 = bs.compute_slot_plan(4, 11 * gib, 6, cpu_cores=4, has_multi_frontier=False, posix_mode=True)
        self.assertEqual(p_4c_1v1.cpu_cores, 4)
        self.assertEqual(p_4c_1v1.cpu_cap, 3)
        self.assertEqual(p_4c_1v1.effective, 3)
        self.assertEqual(p_4c_1v1.to_dict()["cpuCapSlots"], 3)

        p_4c_2v2 = bs.compute_slot_plan(4, 11 * gib, 6, cpu_cores=4, has_multi_frontier=True, posix_mode=True)
        self.assertEqual(p_4c_2v2.cpu_cap, 2)
        self.assertEqual(p_4c_2v2.effective, 2)

        p_2c_1v1 = bs.compute_slot_plan(4, 10 * gib, 6, cpu_cores=2, has_multi_frontier=False, posix_mode=True)
        self.assertEqual(p_2c_1v1.cpu_cap, 2)
        self.assertEqual(p_2c_1v1.effective, 2)

        p_2c_2v2 = bs.compute_slot_plan(4, 10 * gib, 6, cpu_cores=2, has_multi_frontier=True, posix_mode=True)
        self.assertEqual(p_2c_2v2.cpu_cap, 1)
        self.assertEqual(p_2c_2v2.effective, 1)

        # Below 2.5 GiB floor still raises InsufficientMemoryError on POSIX.
        with self.assertRaises(bs.InsufficientMemoryError):
            bs.compute_slot_plan(None, headless.RAM_FLOOR - 1, 2, cpu_cores=4, posix_mode=True)

        # Windows mode preserves exact 4-slot cap and omits POSIX-only keys from to_dict().
        p_win = bs.compute_slot_plan(None, 16 * gib, 6, posix_mode=False)
        self.assertEqual(p_win.effective, 4)
        self.assertNotIn("cpuCapSlots", p_win.to_dict())
        self.assertNotIn("cpuCores", p_win.to_dict())

        # Concurrent run_suite under POSIX gives each slot its own isolated WINEPREFIX (never sharing one wineserver).
        data_dir, profile, lords = self._make_linux_direct_data_environment()
        headless_root = self.root / "concurrent-posix-headless"
        headless_root.mkdir()
        template_prefix = self.root / "shared-prefix-template"
        (template_prefix / "dosdevices").mkdir(parents=True)
        (template_prefix / "system.reg").write_text("WINE REGISTRY Version 2\n", encoding="utf-8")

        prebuilt = self.root / "BenchmarkMatch.exe"
        prebuilt.write_bytes(b"MZ-linux-runner")
        prebuilt_sha = hashlib.sha256(b"MZ-linux-runner").hexdigest()

        real_realpath = os.path.realpath

        def fake_realpath(path, **kwargs):
            text = os.fspath(path)
            if text.replace("\\", "/").endswith("/dosdevices/z:"):
                return "/"
            return real_realpath(path, **kwargs)

        observed_prefixes: dict[str, str] = {}
        observed_lock = threading.Lock()
        ws_prefixes: list[str] = []

        host_path = type(self.root)

        def fake_popen(cmd, **kwargs):
            env = kwargs["env"]
            cwd = host_path(kwargs["cwd"])
            req = json.loads((cwd / "request.json").read_text(encoding="utf-8"))
            with observed_lock:
                observed_prefixes[req["scenarioId"]] = env["WINEPREFIX"]
            (cwd / "report.json").write_text(
                json.dumps(make_benchmark_report(req["scenarioId"], map_name=req["mapName"], seed=req["seed"])),
                encoding="utf-8",
            )
            proc = MagicMock()
            proc.pid = 7000 + len(observed_prefixes)
            proc.stdin = None
            proc.stdout = None
            proc.stderr = None
            proc.communicate.return_value = ("", "")
            proc.poll.return_value = 0
            proc.returncode = 0
            proc.wait.return_value = 0
            return proc

        def fake_ws_run(cmd, **kwargs):
            with observed_lock:
                ws_prefixes.append(kwargs["env"]["WINEPREFIX"])
            return subprocess.CompletedProcess(cmd, 0)

        fake_proc_dir = self.root / "empty-proc"
        fake_proc_dir.mkdir()
        fake_tmp_dir = self.root / "clean-tmp"
        fake_tmp_dir.mkdir()
        fake_meminfo = self.root / "meminfo-ge72"
        fake_meminfo.write_text(
            "MemTotal:       11468800 kB\nMemAvailable:    8388608 kB\n",
            encoding="ascii",
        )
        exec_paths = {"/usr/lib/x86_64-linux-gnu/wine/wineserver"}

        with patch.object(headless.os, "name", "posix"), \
                patch.object(headless, "PROC_MEMINFO", fake_meminfo), \
                patch.dict(os.environ, {
                    "CRUSADER_HEADLESS_ROOT": str(headless_root),
                    "WINEPREFIX": str(template_prefix),
                    "PATH": "/usr/bin",
                }, clear=True), \
                patch.object(headless.os.path, "realpath", side_effect=fake_realpath), \
                patch.object(headless.os.path, "isfile", side_effect=lambda p: p in exec_paths), \
                patch.object(headless.os, "access", side_effect=lambda p, m: p in exec_paths), \
                patch.object(headless.shutil, "which", side_effect=lambda n: "/usr/bin/wine64" if n == "wine64" else None), \
                patch.object(headless.subprocess, "Popen", side_effect=fake_popen), \
                patch.object(headless.subprocess, "run", side_effect=fake_ws_run):
            summary = bs.run_suite(
                scenario_filters=["crater_lake_1v1", "open_desert_rush_1v1"],
                requested_slots=2,
                work_dir=headless_root / "suite-out",
                game=data_dir,
                profile=profile,
                lords_root=lords,
                lockstep=True,
                prebuilt_runner=prebuilt,
                runner_sha256=prebuilt_sha,
                available_ram_fn=headless.available_bytes,
                verify_engine_fn=lambda g: bs._resolve_data_dir(g),
                auditor=bs.HostAuditor(
                    install_root=data_dir,
                    temp_root=fake_tmp_dir,
                    platform="linux-wine",
                    proc_root=fake_proc_dir,
                ),
                cpu_cores=4,
            )

        self.assertTrue(summary["passed"], summary)
        self.assertEqual(summary["hostAudit"]["platform"], "linux-wine")
        self.assertEqual(set(observed_prefixes.keys()), {"crater_lake_1v1", "open_desert_rush_1v1"})
        p_a = observed_prefixes["crater_lake_1v1"]
        p_b = observed_prefixes["open_desert_rush_1v1"]
        self.assertNotEqual(p_a, p_b)
        self.assertNotEqual(p_a, str(template_prefix))
        self.assertNotEqual(p_b, str(template_prefix))
        self.assertTrue((Path(p_a) / "system.reg").is_file())
        self.assertTrue((Path(p_b) / "system.reg").is_file())
        # Each private prefix had its own scoped wineserver -w exit wait.
        self.assertEqual(set(ws_prefixes), {p_a, p_b})

    def test_remote_ssh_offload_command_construction_dry_run_and_mocked_flow(self):
        game, profile, lords = make_fake_environment(self.root)

        # Input validation rejects unsafe SSH host / option injection / traversal remote paths.
        for bad_host in ("", "-oProxyCommand=id", "msip;rm -rf /", "msip host", "user@host\n"):
            with self.subTest(bad_host=bad_host), self.assertRaises(ValueError):
                bs.validate_remote_host(bad_host)
        for bad_path in ("", "relative/path", "~/../etc/passwd", "/tmp/../etc", r"C:\Windows", "/bad\x00path"):
            with self.subTest(bad_path=bad_path), self.assertRaises(ValueError):
                bs.validate_remote_posix_path(bad_path, label="--remote-data")
        for bad_py in ("", "-c", "python3;id", "python 3"):
            with self.subTest(bad_py=bad_py), self.assertRaises(ValueError):
                bs.validate_remote_python(bad_py)

        # Command construction enforces BatchMode=yes, StrictHostKeyChecking=yes, --prebuilt-runner, --runner-sha256, LC_ALL.
        sample_sha = "a" * 64
        cmds = bs.build_remote_offload_commands(
            remote_host="msip",
            remote_data="~/.local/share/crushader-verification/Data",
            remote_work_root="~/.local/share/crushader-verification/headless",
            remote_run_dir="~/.local/share/crushader-verification/headless/offload-test",
            local_runner=self.root / "BenchmarkMatch.exe",
            local_bundle=self.root / "offload-bundle.tar.gz",
            local_work_dir=self.root / "local-out",
            runner_sha256=sample_sha,
            requested_slots=3,
            lockstep=True,
            publish_replays=True,
            timeout=900,
            remote_wineprefix="~/.local/share/crushader-verification/prefix",
        )
        for step_name in ("mkdir", "upload", "execute", "downloadSummary", "downloadReport", "downloadReplays"):
            argv = cmds[step_name]
            self.assertIn("BatchMode=yes", argv, step_name)
            self.assertIn("StrictHostKeyChecking=yes", argv, step_name)
            self.assertIn("--", argv, step_name)
        self.assertIn("msip:.local/share/crushader-verification/headless/offload-test/", cmds["upload"])
        exec_shell = cmds["execute"][-1]
        self.assertIn("--prebuilt-runner", exec_shell)
        self.assertIn(f"--runner-sha256 {sample_sha}", exec_shell)
        self.assertIn("LC_ALL=C.UTF-8", exec_shell)
        self.assertIn("CRUSADER_HEADLESS_ROOT=", exec_shell)
        self.assertIn("CRUSADER_WINEPREFIX_TEMPLATE=", exec_shell)
        self.assertIn("--lockstep", exec_shell)
        self.assertIn("--publish-replays", exec_shell)
        self.assertIn("--slots 3", exec_shell)
        self.assertIn('"$HOME"/.local/share/crushader-verification/Data', exec_shell)
        spaced_cmds = bs.build_remote_offload_commands(
            remote_host="msip",
            remote_data="~/My Verification Data",
            remote_work_root="~/.local/share/crushader-verification/headless",
            remote_run_dir="~/.local/share/crushader-verification/headless/offload-spaced",
            local_runner=self.root / "BenchmarkMatch.exe",
            local_bundle=self.root / "offload-bundle.tar.gz",
            local_work_dir=self.root / "local-out",
            runner_sha256=sample_sha,
        )
        self.assertIn('"$HOME"/\'My Verification Data\'', spaced_cmds["execute"][-1])

        # Dry-run flow executes ZERO subprocesses and writes offload-plan.json on D:.
        dry_work = self.root / "offload-dry"
        plan = bs.run_remote_offload(
            remote_host="msip",
            remote_data="~/.local/share/crushader-verification/Data",
            scenario_filters=["crater_lake_1v1", "allied_2v2_skirmish"],
            requested_slots=2,
            work_dir=dry_work,
            lords_root=lords,
            lockstep=True,
            dry_run=True,
            publish_replays=True,
            command_runner_fn=lambda *_a, **_kw: (_ for _ in ()).throw(AssertionError("no ssh/scp in dry-run")),
        )
        self.assertTrue(plan["passed"])
        self.assertTrue(plan["dryRun"])
        self.assertEqual(plan["remoteHost"], "msip")
        self.assertEqual(plan["scenarioIds"], ["crater_lake_1v1", "allied_2v2_skirmish"])
        self.assertIn("Tools/benchmark_suite.py", plan["bundleFiles"])
        self.assertIn("Shared/headless.py", plan["bundleFiles"])
        self.assertIn("manifest.json", plan["bundleFiles"])
        self.assertTrue((dry_work / "offload-plan.json").is_file())

        # CLI --remote-host --dry-run exits 0 and renders plan Markdown.
        with contextlib.redirect_stdout(io.StringIO()) as cli_out:
            rc = bs.main([
                "--remote-host", "msip",
                "--remote-data", "~/.local/share/crushader-verification/Data",
                "--scenarios", "crater_lake_1v1",
                "--work-dir", str(self.root / "cli-offload-dry"),
                "--dry-run",
            ])
        self.assertEqual(rc, 0)
        self.assertIn("Remote SSH Offload Plan", cli_out.getvalue())
        self.assertIn("BatchMode=yes", cli_out.getvalue())

        # End-to-end mocked offload: builds runner locally, computes SHA-256, bundles archive,
        # executes ssh/scp steps, pulls summary + replays, verifies seedVerified=True, and applies local --compare.
        runner_bytes = b"MZ-compiled-on-msi-pc"
        expected_sha = hashlib.sha256(runner_bytes).hexdigest()

        def fake_compile(_data, stage, *, slot, lockstep=False):
            exe = stage / "BenchmarkMatch.exe"
            exe.write_bytes(runner_bytes)
            return exe

        baseline_file = self.root / "msi-pc-baseline.json"
        baseline_file.write_text(json.dumps({
            "schemaVersion": 2,
            "generatedAt": "2026-12-13T10:00:00+00:00",
            "lockstep": True,
            "aggregate": {"victories": 0, "defeats": 1, "unresolved": 0, "winRate": 0.0,
                          "avgSurvivalTick": 90000.0, "avgPeakArmy": 60.0, "totalRecruits": 140,
                          "totalStoneMined": 300, "totalIronMined": 200, "totalBuildingsLost": 15,
                          "suiteWallClockSeconds": 40.0},
            "scenarios": [{
                "id": "crater_lake_1v1", "mode": "1v1", "topology": "baseline-lake",
                "map": "Crater Lake", "peaceMinutes": 30, "ticksLimit": 160000,
                "seed": 1234, "seedVerified": True, "prebuilt": True, "warChest": False,
                "lockstep": True, "teamRules": "default=local",
                "seats": [
                    {"seat": 1, "team": 1, "kind": "frontier", "name": "The Copper Rider", "lordType": -1},
                    {"seat": 2, "team": 2, "kind": "custom", "name": "The Iron Warden", "lordType": 30, "castle": "Iron Gate"},
                ],
                "status": "completed",
                "metrics": bs.extract_scenario_metrics(
                    make_benchmark_report("crater_lake_1v1", outcome="defeat", survival_tick=90000),
                    wall_clock_seconds=40.0,
                ),
            }],
        }), encoding="utf-8")

        remote_summary_payload = {
            "schemaVersion": 2,
            "generatedAt": "2026-12-13T19:00:00+00:00",
            "passed": True,
            "dryRun": False,
            "lockstep": True,
            "publishReplays": True,
            "workDir": "/home/ubuntu/.local/share/crushader-verification/headless/offload/work",
            "gameDir": "/home/ubuntu/.local/share/crushader-verification/Data",
            "slots": {"requestedSlots": 2, "ramCapSlots": 3, "effectiveSlots": 1, "maxSlots": 4,
                      "scenarioCount": 1, "availableRamBytes": 8 * 1024 ** 3, "availableRamGiB": 8.0,
                      "ramFloorBytes": headless.RAM_FLOOR, "sufficientRam": True, "cpuCores": 4, "cpuCapSlots": 3},
            "aggregate": {"totalScenarios": 1, "completedScenarios": 1, "failedScenarios": 0, "dryRunScenarios": 0,
                          "victories": 1, "defeats": 0, "unresolved": 0, "winRate": 1.0,
                          "avgSurvivalTick": 85000.0, "avgPeakArmy": 92.0, "totalRecruits": 210,
                          "totalStoneMined": 440, "totalIronMined": 310, "totalBuildingsLost": 4,
                          "wallSealedScenarios": 1, "avgWallSealTick": 34200.0,
                          "suiteWallClockSeconds": 35.0, "sumScenarioWallClockSeconds": 35.0},
            "hostAudit": {
                "platform": "linux-wine",
                "passed": True,
                "gameInstall": {"clean": True, "changeCount": 0},
                "localLow": {"clean": True, "changeCount": 0},
                "crusaderCaptain": {"clean": True, "changeCount": 0},
                "tempDir": {"clean": True, "changeCount": 0},
                "hkcu": {"clean": True, "skipped": True, "changeCount": 0},
                "processes": {"clean": True, "probe": "procfs", "residualCount": 0, "strayCount": 0, "residual": [], "stray": []},
            },
            "scenarios": [{
                "id": "crater_lake_1v1", "mode": "1v1", "topology": "baseline-lake",
                "map": "Crater Lake", "peaceMinutes": 30, "ticksLimit": 160000,
                "seed": 1234, "seedVerified": True, "prebuilt": True, "warChest": False,
                "lockstep": True, "teamRules": "default=local",
                "seats": [
                    {"seat": 1, "team": 1, "kind": "frontier", "name": "The Copper Rider", "lordType": -1},
                    {"seat": 2, "team": 2, "kind": "custom", "name": "The Iron Warden", "lordType": 30, "castle": "Iron Gate"},
                ],
                "status": "completed",
                "metrics": bs.extract_scenario_metrics(
                    make_benchmark_report("crater_lake_1v1", outcome="victory", survival_tick=85000),
                    wall_clock_seconds=35.0,
                ),
            }],
        }

        seen_cmds: list[list[str]] = []

        def fake_offload_runner(argv, *, timeout):
            seen_cmds.append(list(argv))
            if argv[0] == "scp" and argv[-2].endswith("suite-summary.json"):
                Path(argv[-1]).write_text(json.dumps(remote_summary_payload), encoding="utf-8")
            elif argv[0] == "scp" and argv[-2].endswith("SuiteReport.md"):
                Path(argv[-1]).write_text("# Remote Report\n", encoding="utf-8")
            elif argv[0] == "scp" and "-r" in argv:
                replays_dest = Path(argv[-1]) / "replays"
                replays_dest.mkdir(parents=True, exist_ok=True)
                (replays_dest / "2026-12-13_benchmark_crater_lake_1v1_seed-1234.html").write_text("<html></html>", encoding="utf-8")
            return subprocess.CompletedProcess(argv, 0, "ok\n", "")

        live_work = self.root / "offload-live"
        offload_summary = bs.run_remote_offload(
            remote_host="msip",
            remote_data="~/.local/share/crushader-verification/Data",
            scenario_filters=["crater_lake_1v1"],
            requested_slots=2,
            work_dir=live_work,
            game=game,
            lords_root=lords,
            lockstep=True,
            publish_replays=True,
            compare_path=baseline_file,
            verify_engine_fn=lambda g: g / (GAME_NAME + "_Data"),
            compiler_fn=fake_compile,
            command_runner_fn=fake_offload_runner,
        )
        self.assertTrue(offload_summary["passed"])
        self.assertEqual(offload_summary["remoteOffload"]["host"], "msip")
        self.assertEqual(offload_summary["remoteOffload"]["runnerSha256"], expected_sha)
        self.assertEqual(offload_summary["comparison"]["improved"], 1)
        self.assertEqual(len(seen_cmds), 6)
        self.assertIn(expected_sha, seen_cmds[2][-1])
        self.assertTrue((live_work / "suite-summary.json").is_file())
        self.assertTrue((live_work / "SuiteReport.md").is_file())
        self.assertTrue((live_work / "replays/2026-12-13_benchmark_crater_lake_1v1_seed-1234.html").is_file())
        # Verify staged offload bundle archive contains suite + CustomLords + manifest.json.
        with tarfile.open(live_work / "stage/offload-bundle.tar.gz", "r:gz") as tar:
            names = set(tar.getnames())
        self.assertIn("manifest.json", names)
        self.assertIn("Tools/benchmark_suite.py", names)
        self.assertIn("Shared/headless.py", names)
        self.assertIn("Mods/PlayerSkirmish/replay.html", names)
        self.assertTrue(any(n.endswith("Iron Gate.aivjson") for n in names))

        # Fail closed when remote summary reports seedVerified: false.
        unverified_payload = json.loads(json.dumps(remote_summary_payload))
        unverified_payload["scenarios"][0]["seedVerified"] = False

        def unverified_runner(argv, *, timeout):
            if argv[0] == "scp" and argv[-2].endswith("suite-summary.json"):
                Path(argv[-1]).write_text(json.dumps(unverified_payload), encoding="utf-8")
            return subprocess.CompletedProcess(argv, 0, "", "")

        with self.assertRaisesRegex(bs.RemoteOffloadError, "seedVerified"):
            bs.run_remote_offload(
                remote_host="msip",
                scenario_filters=["crater_lake_1v1"],
                work_dir=self.root / "offload-unverified",
                game=game,
                lords_root=lords,
                verify_engine_fn=lambda g: g / (GAME_NAME + "_Data"),
                compiler_fn=fake_compile,
                command_runner_fn=unverified_runner,
            )

        # Fail closed when remote ssh execute exits non-zero.
        def failing_exec_runner(argv, *, timeout):
            if argv[0] == "ssh" and "--prebuilt-runner" in argv[-1]:
                return subprocess.CompletedProcess(argv, 2, "", "SHA-256 mismatch")
            return subprocess.CompletedProcess(argv, 0, "", "")

        with self.assertRaisesRegex(bs.RemoteOffloadError, "exited with code 2"):
            bs.run_remote_offload(
                remote_host="msip",
                scenario_filters=["crater_lake_1v1"],
                work_dir=self.root / "offload-fail-rc",
                game=game,
                lords_root=lords,
                verify_engine_fn=lambda g: g / (GAME_NAME + "_Data"),
                compiler_fn=fake_compile,
                command_runner_fn=failing_exec_runner,
            )

    def test_cross_platform_compare_suite_summaries_windows_msi_pc_vs_linux_ge72(self):
        shared_seats = [
            {"seat": 1, "team": 1, "kind": "frontier", "name": "The Copper Rider", "lordType": -1},
            {
                "seat": 2, "team": 2, "kind": "custom", "name": "The Iron Warden", "lordType": 30,
                "profile": "The Iron Warden", "profileSha256": "1111222233334444",
                "castle": "Iron Gate", "castleSha256": "aaaabbbbccccdddd",
            },
        ]
        win_audit = {
            "passed": True,
            "gameInstall": {"clean": True, "changeCount": 0},
            "localLow": {"clean": True, "changeCount": 0},
            "crusaderCaptain": {"clean": True, "changeCount": 0},
            "hkcu": {"clean": True, "changeCount": 0},
            "processes": {"clean": True, "residualCount": 0, "residual": []},
        }
        linux_audit = {
            "platform": "linux-wine",
            "passed": True,
            "gameInstall": {"clean": True, "changeCount": 0},
            "localLow": {"clean": True, "changeCount": 0},
            "crusaderCaptain": {"clean": True, "changeCount": 0},
            "tempDir": {"clean": True, "changeCount": 0},
            "hkcu": {"clean": True, "skipped": True, "changeCount": 0},
            "processes": {"clean": True, "probe": "procfs", "residualCount": 0, "strayCount": 0, "residual": [], "stray": []},
        }

        win_slots = bs.compute_slot_plan(4, 16 * 1024 ** 3, 2, posix_mode=False)
        linux_slots = bs.compute_slot_plan(4, 11 * 1024 ** 3, 2, cpu_cores=4, posix_mode=True)

        win_summary = bs.aggregate_suite_summary(
            scenario_results=[
                {
                    "id": "crater_lake_1v1", "mode": "1v1", "topology": "baseline-lake",
                    "map": "Crater Lake", "mapSha256": "9999888877776666",
                    "mapPath": r"F:\SteamLibrary\steamapps\common\Stronghold Crusader Definitive Edition\Stronghold Crusader Definitive Edition_Data\StreamingAssets\Maps\Crater Lake.map",
                    "peaceMinutes": 30, "ticksLimit": 160000, "seed": 1234, "seedVerified": True,
                    "prebuilt": True, "warChest": False, "lockstep": True, "teamRules": "default=local\r\n",
                    "seats": shared_seats, "status": "completed",
                    "metrics": bs.extract_scenario_metrics(
                        make_benchmark_report("crater_lake_1v1", outcome="defeat", survival_tick=110000,
                                              peak_army=60, total_recruits=140, stone_mined=300,
                                              iron_mined=200, wall_seal_tick=42000, buildings_lost=14),
                        wall_clock_seconds=45.0,
                    ),
                },
                {
                    "id": "open_desert_rush_1v1", "mode": "1v1", "topology": "open-desert",
                    "map": "Wide_Open_Plain", "mapSha256": "5555444433332222",
                    "mapPath": r"F:\SteamLibrary\...\Wide_Open_Plain.map",
                    "peaceMinutes": 0, "ticksLimit": 100000, "seed": 1234, "seedVerified": True,
                    "prebuilt": True, "warChest": False, "lockstep": True, "teamRules": "default=local",
                    "seats": shared_seats, "status": "completed",
                    "metrics": bs.extract_scenario_metrics(
                        make_benchmark_report("open_desert_rush_1v1", outcome="victory", survival_tick=70000,
                                              peak_army=85, total_recruits=190, stone_mined=410,
                                              iron_mined=280, wall_seal_tick=25000, buildings_lost=3),
                        wall_clock_seconds=30.0,
                    ),
                },
            ],
            slot_plan=win_slots,
            work_dir=Path(r"D:\CrusaderHeadless\msi-pc-base"),
            game=Path(r"F:\SteamLibrary\steamapps\common\Stronghold Crusader Definitive Edition"),
            lockstep=True,
            dry_run=False,
            publish_replays=False,
            suite_wall_clock_seconds=50.0,
            host_audit=win_audit,
        )

        linux_summary = bs.aggregate_suite_summary(
            scenario_results=[
                {
                    "id": "crater_lake_1v1", "mode": "1v1", "topology": "baseline-lake",
                    "map": "Crater Lake", "mapSha256": "9999888877776666",
                    "mapPath": "/home/ubuntu/.local/share/crushader-verification/Data/StreamingAssets/Maps/Crater Lake.map",
                    "peaceMinutes": 30, "ticksLimit": 160000, "seed": 1234, "seedVerified": True,
                    "prebuilt": True, "warChest": False, "lockstep": True, "teamRules": "default=local\n",
                    "seats": shared_seats, "status": "completed",
                    "metrics": bs.extract_scenario_metrics(
                        make_benchmark_report("crater_lake_1v1", outcome="victory", survival_tick=120000,
                                              peak_army=95, total_recruits=220, stone_mined=460,
                                              iron_mined=320, wall_seal_tick=35000, buildings_lost=4),
                        wall_clock_seconds=52.0,
                    ),
                },
                {
                    "id": "open_desert_rush_1v1", "mode": "1v1", "topology": "open-desert",
                    "map": "Wide_Open_Plain", "mapSha256": "5555444433332222",
                    "mapPath": "/home/ubuntu/.local/share/crushader-verification/Data/StreamingAssets/Maps/Wide_Open_Plain.map",
                    "peaceMinutes": 0, "ticksLimit": 100000, "seed": 1234, "seedVerified": True,
                    "prebuilt": True, "warChest": False, "lockstep": True, "teamRules": "default=local",
                    "seats": shared_seats, "status": "completed",
                    "metrics": bs.extract_scenario_metrics(
                        make_benchmark_report("open_desert_rush_1v1", outcome="victory", survival_tick=70000,
                                              peak_army=85, total_recruits=190, stone_mined=410,
                                              iron_mined=280, wall_seal_tick=25000, buildings_lost=3),
                        wall_clock_seconds=34.0,
                    ),
                },
            ],
            slot_plan=linux_slots,
            work_dir=Path("/home/ubuntu/.local/share/crushader-verification/headless/ge72-run"),
            game=Path("/home/ubuntu/.local/share/crushader-verification/Data"),
            lockstep=True,
            dry_run=False,
            publish_replays=False,
            suite_wall_clock_seconds=58.0,
            host_audit=linux_audit,
            prebuilt_runner_sha256="b" * 64,
        )

        diff = bs.compare_suite_summaries(linux_summary, win_summary, baseline_label="msi-pc.json")
        self.assertEqual(diff["matchedScenarios"], 2)
        self.assertEqual(diff["comparableScenarios"], 2)
        self.assertEqual(diff["nonComparable"], 0)
        self.assertEqual(diff["improved"], 1)
        self.assertEqual(diff["unchanged"], 1)
        by_id = {d["id"]: d for d in diff["scenarios"]}
        self.assertEqual(by_id["crater_lake_1v1"]["verdict"], "improved")
        self.assertEqual(by_id["crater_lake_1v1"]["deltas"]["wallSealTick"], -7000)
        self.assertEqual(by_id["open_desert_rush_1v1"]["verdict"], "unchanged")

        md = bs.render_suite_report_markdown(dict(linux_summary, comparison=diff))
        self.assertIn("platform: linux-wine", md)
        self.assertIn("## Baseline Comparison (`msi-pc.json`)", md)
        self.assertIn("defeat -> victory", md)


if __name__ == "__main__":
    unittest.main()
