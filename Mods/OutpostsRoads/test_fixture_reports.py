"""Acceptance checks for data emitted by the two-seat forward-pad fixture."""

from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

import native_fixture
from native_fixture import (
    assess,
    copy_frozen_fixture,
    digest,
    observed_route,
    paid,
    read_json,
    read_results,
    save_json,
)


def stock(gold=100, wood=50, stone=40, clock=300, **extra):
    base = {
        "Gold": gold,
        "Wood": wood,
        "Stone": stone,
        "Clock": clock,
        "WoodLogs": 0,
        "Hops": 0,
        "Iron": 0,
        "PitchRaw": 0,
        "PitchRefined": 0,
        "Wheat": 0,
        "Ale": 0,
        "Flour": 0,
    }
    base.update(extra)
    return base


def placement(seat, role, kind, site, cost, building_id, request_tick=300, clock=300, health=300):
    before = stock(gold=100, wood=50, stone=40, clock=clock)
    after = {**before, "Clock": clock + 12}
    after["Wood" if kind == "hovel" else "Stone"] -= cost
    building_type = 1 if kind == "hovel" else 74
    building = {"Id": building_id, "Owner": seat, "Type": building_type, "X": site[0], "Y": site[1], "Health": health}
    footprint = (
        [[site[0] + dx, site[1] + dy] for dx in (-1, 0, 1) for dy in (-1, 0, 1)]
        if kind == "tower"
        else [site]
    )
    return {"Role": role, "Name": kind, "Seat": seat, "ExpectedType": building_type, "Requested": site,
            "RequestTick": request_tick, "Submitted": True,
            "Pad": {"Blocked": 0, "Elevation": 8}, "TroopsWithin12": [],
            "IdleBefore": {**before, "Clock": clock - 12}, "Before": before, "After": after,
            "Building": building, "Observed": [building], "Footprint": footprint}


class Observations(unittest.TestCase):
    def test_equal_debit_and_stable_clock(self):
        control = placement(2, "near-hovel", "hovel", [340, 410], 6, 1)
        forward = placement(2, "forward-hovel", "hovel", [400, 409], 6, 2)
        self.assertEqual(assess(control, forward), "accepted at matched debit")
        failed = {**forward, "Building": None, "Observed": [], "Footprint": None,
                  "After": {**forward["Before"], "Clock": 312}}
        self.assertEqual(assess(control, failed), "rejected on this pad without debit")
        self.assertIn("clock", assess(control, {**failed, "After": forward["Before"]}))
        self.assertIn("elevation", assess(control, {**forward, "Pad": {"Blocked": 0, "Elevation": 12}}))
        self.assertIn("unstable", assess(control, {**failed, "Submitted": False}))
        self.assertIn("resources", assess(control, {**failed, "Before": {**forward["Before"], "Wood": 5}}))

    def test_tower_paid_requires_positive_stone_debit_and_valid_footprint(self):
        control = placement(2, "near-tower", "tower", [456, 382], 10, 2)
        forward = placement(2, "forward-tower", "tower", [400, 389], 10, 4)
        self.assertTrue(paid(control))
        self.assertEqual(assess(control, forward), "accepted at matched debit")

        zero_stone = {**control, "After": {**control["Before"], "Wood": 40, "Clock": 312}}
        self.assertFalse(paid(zero_stone))
        self.assertIn("near-home", assess(zero_stone, forward))

        wrong_owner = {**control, "Building": {**control["Building"], "Owner": 1}}
        self.assertFalse(paid(wrong_owner))

        empty_footprint = {**control, "Footprint": []}
        self.assertFalse(paid(empty_footprint))

        hovel_stone_only = placement(1, "near-hovel", "hovel", [330, 420], 0, 1)
        hovel_stone_only["After"] = {**hovel_stone_only["Before"], "Stone": 34, "Clock": 312}
        self.assertFalse(paid(hovel_stone_only))

        stockpile_drift = {
            **control,
            "IdleBefore": {**control["IdleBefore"], "Hops": 5},
            "Before": {**control["Before"], "Hops": 0},
            "After": {**control["After"], "Hops": 0},
        }
        self.assertFalse(paid(stockpile_drift))

        after_drift = {
            **control,
            "IdleBefore": {**control["IdleBefore"], "Iron": 0},
            "Before": {**control["Before"], "Iron": 0},
            "After": {**control["After"], "Iron": 5},
        }
        self.assertFalse(paid(after_drift))

        # Fixed structure type (74) and acting seat binding cannot be spoofed by mutating placement fields.
        spoofed_type = {
            **control,
            "ExpectedType": 26,
            "Building": {**control["Building"], "Type": 26},
            "Observed": [{**control["Building"], "Type": 26}],
        }
        self.assertFalse(paid(spoofed_type, seat=2, kind="tower"))
        self.assertFalse(paid(spoofed_type))

        spoofed_seat = {
            **control,
            "Seat": 1,
            "Building": {**control["Building"], "Owner": 1},
            "Observed": [{**control["Building"], "Owner": 1}],
        }
        self.assertFalse(paid(spoofed_seat, seat=2, kind="tower"))

    def test_blocked_pad_or_stalled_idle_clock_cannot_produce_clean_rejection(self):
        control = placement(2, "near-tower", "tower", [456, 382], 10, 2, request_tick=300, clock=300)
        rejected = {
            **placement(2, "forward-tower", "tower", [400, 389], 0, 4, request_tick=360, clock=360),
            "Building": None,
            "Observed": [],
            "Footprint": None,
        }
        self.assertEqual(assess(control, rejected, seat=2, kind="tower"), "rejected on this pad without debit")

        blocked_pad = {**rejected, "Pad": {"Blocked": 1, "Elevation": 8}}
        self.assertTrue(assess(control, blocked_pad, seat=2, kind="tower").startswith("inconclusive:"))

        stalled_idle = {**rejected, "IdleBefore": {**rejected["Before"]}}
        self.assertTrue(assess(control, stalled_idle, seat=2, kind="tower").startswith("inconclusive:"))

    def test_missing_observed_or_conflicting_final_building_blocks_conclusive_verdict(self):
        control = placement(2, "near-tower", "tower", [456, 382], 10, 2, request_tick=300, clock=300)
        self.assertFalse(paid({**control, "Observed": None}, seat=2, kind="tower"))
        no_obs_control = dict(control)
        no_obs_control.pop("Observed")
        self.assertFalse(paid(no_obs_control, seat=2, kind="tower"))

        rejected = {
            **placement(2, "forward-tower", "tower", [400, 389], 0, 4, request_tick=360, clock=360),
            "Building": None,
            "Observed": None,
            "Footprint": None,
        }
        self.assertTrue(assess(control, rejected, seat=2, kind="tower").startswith("inconclusive:"))
        no_obs_fwd = dict(rejected)
        no_obs_fwd.pop("Observed")
        self.assertTrue(assess(control, no_obs_fwd, seat=2, kind="tower").startswith("inconclusive:"))

        empty_obs_with_final_tower = {**rejected, "Observed": []}
        conflicting_final = [{"Id": 4, "Owner": 2, "Type": 74, "X": 400, "Y": 389, "Health": 300}]
        self.assertTrue(
            assess(control, empty_obs_with_final_tower, seat=2, kind="tower",
                   final_buildings=conflicting_final).startswith("inconclusive:")
        )

        # Contradictory footprint, missing troops, missing stock key, or bad survey elevation block clean rejection.
        contradictory_fp = {**empty_obs_with_final_tower, "Footprint": [[410, 389]]}
        self.assertTrue(assess(control, contradictory_fp, seat=2, kind="tower").startswith("inconclusive:"))

        missing_troops = dict(empty_obs_with_final_tower)
        missing_troops.pop("TroopsWithin12")
        self.assertTrue(assess(control, missing_troops, seat=2, kind="tower").startswith("inconclusive:"))

        missing_stock_key = {**empty_obs_with_final_tower, "After": dict(empty_obs_with_final_tower["After"])}
        missing_stock_key["After"].pop("Hops")
        self.assertTrue(assess(control, missing_stock_key, seat=2, kind="tower").startswith("inconclusive:"))
        self.assertFalse(paid({**control, "After": {k: v for k, v in control["After"].items() if k != "Hops"}},
                              seat=2, kind="tower"))

        self.assertTrue(
            assess(control, empty_obs_with_final_tower, seat=2, kind="tower",
                   expected_forward_elevation=12).startswith("inconclusive:")
        )

    def test_off_pad_request_origin_or_footprint_fails_paid(self):
        control = placement(2, "near-tower", "tower", [456, 382], 10, 2, request_tick=300, clock=300)
        self.assertTrue(paid(control, seat=2, kind="tower", expected_point=[456, 382]))
        self.assertFalse(paid(control, seat=2, kind="tower", expected_point=[466, 382]))

        drifted_origin = {
            **control,
            "Building": {**control["Building"], "X": 462, "Y": 382},
            "Observed": [{**control["Building"], "X": 462, "Y": 382}],
            "Footprint": [[462 + dx, 382 + dy] for dx in (-1, 0, 1) for dy in (-1, 0, 1)],
        }
        self.assertFalse(paid(drifted_origin, seat=2, kind="tower", expected_point=[456, 382]))

        detached_footprint = {
            **control,
            "Footprint": [[456, 382], [465, 382]],
        }
        self.assertFalse(paid(detached_footprint, seat=2, kind="tower", expected_point=[456, 382]))

    def test_route_validates_actual_travel_in_order(self):
        orchard, granary = {"X": 400, "Y": 432}, {"X": 340, "Y": 429}
        route = {"Completed": True, "Serial": 5, "Samples": [[40, 400, 432], [52, 370, 430], [60, 344, 429]]}
        self.assertTrue(observed_route(route, orchard, granary))
        self.assertFalse(observed_route({**route, "Samples": list(reversed(route["Samples"]))}, orchard, granary))
        self.assertFalse(observed_route({**route, "Samples": [[40,400,432],[52,397,432],[60,344,429]]},
                                        orchard, granary))
        self.assertFalse(observed_route({**route, "Serial": 0}, orchard, granary))
        self.assertFalse(observed_route({**route, "Samples": [[-20, 400, 432], [200, 370, 430], [300, 344, 429]]},
                                        orchard, granary))
        self.assertFalse(observed_route(route, orchard, granary, min_tick=41))
        self.assertTrue(observed_route(route, orchard, granary, min_tick=40, end_tick=60))
        self.assertFalse(observed_route(route, orchard, granary, min_tick=40, end_tick=59))
        over_budget = {"Completed": True, "Serial": 5, "Samples": [[40, 400, 432], [4000, 370, 430], [8033, 344, 429]]}
        self.assertFalse(observed_route(over_budget, orchard, granary))


class PairReports(unittest.TestCase):
    def setUp(self):
        storage = tempfile.TemporaryDirectory(prefix="forward-pad-report-")
        self.addCleanup(storage.cleanup)
        self.folder = Path(storage.name)
        for seat in (1, 2):
            actor, peer = (self.folder / f"acting-{seat}/local-{local}" for local in (seat, 3 - seat))
            for directory in (actor, peer):
                directory.mkdir(parents=True)
                save_json(directory / "game-terrain.json", {
                    "hovels": [
                        {"Point": [340, 415], "Pad": {"Blocked": 0, "Elevation": 8}},
                        {"Point": [460, 415], "Pad": {"Blocked": 0, "Elevation": 8}},
                    ],
                    "towers": [
                        {"Point": [340, 380], "Pad": {"Blocked": 0, "Elevation": 8}},
                        {"Point": [460, 380], "Pad": {"Blocked": 0, "Elevation": 8}},
                    ],
                    "granaries": [
                        {"Point": [340, 429], "Pad": {"Blocked": 0, "Elevation": 8}},
                        {"Point": [460, 429], "Pad": {"Blocked": 0, "Elevation": 8}},
                    ],
                    "markets": [
                        {"Point": [328, 396], "Pad": {"Blocked": 0, "Elevation": 8}},
                        {"Point": [472, 396], "Pad": {"Blocked": 0, "Elevation": 8}},
                    ],
                    "forwardHovel": {"Point": [400, 409], "Pad": {"Blocked": 0, "Elevation": 8}},
                    "forwardTower": {"Point": [400, 389], "Pad": {"Blocked": 0, "Elevation": 8}},
                    "orchardSite": {"Point": [400, 432], "Pad": {"Blocked": 0, "Elevation": 8}},
                })
            orders = [
                placement(seat, "near-hovel", "hovel", [340 if seat == 1 else 460, 415], 6, 1,
                          request_tick=300, clock=300),
                placement(seat, "near-tower", "tower", [340 if seat == 1 else 460, 380], 10, 2,
                          request_tick=330, clock=330),
                placement(seat, "forward-hovel", "hovel", [400, 409], 6, 3,
                          request_tick=360, clock=360),
                placement(seat, "forward-tower", "tower", [400, 389], 10, 4,
                          request_tick=390, clock=390),
                {"Role": "route-granary", "Name": "granary", "Seat": seat, "ExpectedType": 19,
                 "Requested": [340 if seat == 1 else 460, 429], "Submitted": True, "RequestTick": 420,
                 "Pad": {"Blocked": 0, "Elevation": 8}, "TroopsWithin12": [],
                 "IdleBefore": stock(gold=100, wood=40, stone=20, clock=408),
                 "Before": stock(gold=100, wood=40, stone=20, clock=420),
                 "After": stock(gold=100, wood=35, stone=20, clock=432),
                 "Building": {"Id": 6, "Owner": seat, "Type": 19, "X": 340 if seat == 1 else 460, "Y": 429, "Health": 200},
                 "Observed": [{"Id": 6, "Owner": seat, "Type": 19, "X": 340 if seat == 1 else 460, "Y": 429, "Health": 200}],
                 "Footprint": [[340 if seat == 1 else 460, 429]]},
                {"Role": "route-orchard", "Name": "orchard", "Seat": seat, "ExpectedType": 32,
                 "Requested": [400, 432], "Submitted": True, "RequestTick": 450,
                 "Pad": {"Blocked": 0, "Elevation": 8}, "TroopsWithin12": [],
                 "IdleBefore": stock(gold=100, wood=35, stone=20, clock=438),
                 "Before": stock(gold=100, wood=35, stone=20, clock=450),
                 "After": stock(gold=100, wood=30, stone=20, clock=462),
                 "Building": {"Id": 5, "Owner": seat, "Type": 32, "X": 400, "Y": 432, "Health": 200},
                 "Observed": [{"Id": 5, "Owner": seat, "Type": 32, "X": 400, "Y": 432, "Health": 200}],
                 "Footprint": [[400, 432]]},
            ]
            shared = {"actingSeat": seat, "finalTick": 900, "clock": 901}
            supply = {
                "TargetStone": 30,
                "MinWood": 30,
                "MarketRequired": True,
                "MarketPlaced": True,
                "FundedStone": True,
                "FundedWood": True,
                "Funded": True,
                "QuietAfterSupply": True,
                "WoodSellOrders": 31,
                "StoneBuyOrders": 6,
                "ClearedGoods": {"Wood": 155},
                "Before": stock(gold=10000, wood=192, stone=0, clock=250),
                "After": stock(gold=10200, wood=32, stone=30, clock=280),
                "FailureReason": None,
            }
            all_buildings = [p["Building"] for p in orders]
            save_json(actor / f"seat-{seat}.json", {**shared, "seed": 615, "width": 800,
                      "seat": seat, "playerID": seat, "quietStock": True, "supply": supply,
                      "placements": orders, "buildings": all_buildings,
                      "route": {"Completed": True, "Serial": 100 + seat,
                                "Samples": [[523, 400, 432],
                                            [564, 370 if seat == 1 else 430, 430],
                                            [631, 344 if seat == 1 else 456, 429]]}})
            save_json(peer / "replica.json", {**shared, "seat": 3 - seat, "playerID": 3 - seat,
                      "buildings": all_buildings})

    def test_two_independently_bound_seats_and_replica_readback(self):
        result = read_results(self.folder)
        self.assertEqual([r["seat"] for r in result], [1, 2])
        self.assertTrue(all(r["workerRoute"] for r in result))
        self.assertTrue(all(set(r["forward"].values()) == {"accepted at matched debit"} for r in result))
        for row in result:
            self.assertTrue(row["supply"]["funded"])
            self.assertEqual(row["supply"]["clockBefore"], 250)
            self.assertEqual(row["supply"]["clockAfter"], 280)
            self.assertEqual(row["supply"]["stoneBefore"], 0)
            self.assertEqual(row["supply"]["stoneAfter"], 30)
            tower = row["controls"]["tower"]
            self.assertTrue(tower["passed"])
            self.assertTrue(tower["ownerMatchesSeat"])
            self.assertTrue(tower["replicaMatched"])
            self.assertEqual(tower["requested"], [340 if row["seat"] == 1 else 460, 380])
            self.assertEqual(tower["requestTick"], 330)
            self.assertEqual(tower["idleClockBefore"], 318)
            self.assertEqual(tower["clockBefore"], 330)
            self.assertEqual(tower["clockAfter"], 342)
            self.assertEqual(tower["padElevation"], 8)
            self.assertEqual(tower["padBlocked"], 0)
            self.assertEqual(tower["troopsWithin12"], [])
            self.assertEqual(len(tower["observed"]), 1)
            self.assertEqual(tower["footprintTiles"], 9)
            self.assertEqual(tower["stoneBefore"], 40)
            self.assertEqual(tower["stoneAfter"], 30)
            self.assertEqual(tower["stoneDebit"], 10)
            fwd_tower = row["forwardDetails"]["tower"]
            self.assertTrue(fwd_tower["passed"])
            self.assertEqual(fwd_tower["requested"], [400, 389])
            self.assertEqual(fwd_tower["requestTick"], 390)
            self.assertEqual(fwd_tower["clockBefore"], 390)
            self.assertEqual(fwd_tower["clockAfter"], 402)
            self.assertEqual(fwd_tower["stoneDebit"], 10)

    def test_forward_tower_must_not_be_submitted_when_near_tower_control_failed(self):
        path = self.folder / "acting-2/local-2/seat-2.json"
        replica_path = self.folder / "acting-2/local-1/replica.json"
        payload = read_json(path)
        near_tower = next(p for p in payload["placements"] if p["Role"] == "near-tower")
        near_tower["After"] = {**near_tower["Before"], "Clock": near_tower["Before"]["Clock"] + 12}
        near_tower["Building"] = None
        near_tower["Observed"] = []
        near_tower["Footprint"] = None
        remaining = [p["Building"] for p in payload["placements"] if p.get("Building")]
        payload["buildings"] = remaining
        save_json(path, payload)
        replica = read_json(replica_path)
        replica["buildings"] = remaining
        save_json(replica_path, replica)
        with self.assertRaisesRegex(ValueError, "without a passing near-home tower control"):
            read_results(self.folder)

    def test_gated_forward_tower_records_inconclusive_without_submission(self):
        path = self.folder / "acting-2/local-2/seat-2.json"
        replica_path = self.folder / "acting-2/local-1/replica.json"
        payload = read_json(path)
        payload["supply"]["FundedStone"] = False
        payload["supply"]["Funded"] = False
        payload["supply"]["After"]["Stone"] = 0
        near_tower = next(p for p in payload["placements"] if p["Role"] == "near-tower")
        near_tower["Submitted"] = False
        near_tower["GateReason"] = "insufficient native stone after supply"
        near_tower["Before"] = {**near_tower["Before"], "Stone": 0}
        near_tower["After"] = None
        near_tower["IdleBefore"] = None
        near_tower["Building"] = None
        near_tower["Observed"] = []
        near_tower["Footprint"] = None
        fwd_tower = next(p for p in payload["placements"] if p["Role"] == "forward-tower")
        fwd_tower["Submitted"] = False
        fwd_tower["GateReason"] = "near-home control did not pass: placement was not submitted"
        fwd_tower["Before"] = {**fwd_tower["Before"], "Stone": 0}
        fwd_tower["After"] = None
        fwd_tower["IdleBefore"] = None
        fwd_tower["Building"] = None
        fwd_tower["Observed"] = []
        fwd_tower["Footprint"] = None
        remaining = [p["Building"] for p in payload["placements"] if p.get("Building")]
        payload["buildings"] = remaining
        save_json(path, payload)
        replica = read_json(replica_path)
        replica["buildings"] = remaining
        save_json(replica_path, replica)
        result = read_results(self.folder)
        seat2 = result[1]
        self.assertFalse(seat2["controls"]["tower"]["passed"])
        self.assertEqual(seat2["controls"]["tower"]["stoneBefore"], 0)
        self.assertTrue(seat2["forward"]["tower"].startswith("inconclusive:"))
        self.assertFalse(seat2["forwardDetails"]["tower"]["submitted"])
        self.assertIn("near-home control", seat2["forwardDetails"]["tower"]["gateReason"])

    def test_forward_tower_requires_submitted_forward_hovel(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        payload = read_json(path)
        fwd_hovel = next(p for p in payload["placements"] if p["Role"] == "forward-hovel")
        fwd_hovel["Submitted"] = False
        fwd_hovel["GateReason"] = "withheld"
        fwd_hovel["IdleBefore"] = None
        fwd_hovel["After"] = None
        fwd_hovel["Building"] = None
        fwd_hovel["Observed"] = []
        fwd_hovel["Footprint"] = None
        remaining = [p["Building"] for p in payload["placements"] if p.get("Building")]
        payload["buildings"] = remaining
        save_json(path, payload)
        replica = read_json(replica_path)
        replica["buildings"] = remaining
        save_json(replica_path, replica)
        with self.assertRaisesRegex(ValueError, "earlier submitted forward hovel"):
            read_results(self.folder)

    def test_near_tower_must_precede_forward_tower(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        payload = read_json(path)
        for p in payload["placements"]:
            if p["Role"] == "near-tower":
                p["RequestTick"] = 410
            elif p["Role"] == "forward-tower":
                p["RequestTick"] = 390
        save_json(path, payload)
        with self.assertRaisesRegex(ValueError, "Near-home tower control must precede forward tower"):
            read_results(self.folder)

    def test_failed_near_control_with_submitted_tower_rejected_even_when_not_quiet(self):
        path = self.folder / "acting-2/local-2/seat-2.json"
        replica_path = self.folder / "acting-2/local-1/replica.json"
        payload = read_json(path)
        payload["quietStock"] = False
        near_tower = next(p for p in payload["placements"] if p["Role"] == "near-tower")
        near_tower["Building"] = None
        near_tower["Observed"] = []
        near_tower["Footprint"] = None
        near_tower["After"] = {**near_tower["Before"], "Clock": near_tower["Before"]["Clock"] + 12}
        remaining = [p["Building"] for p in payload["placements"] if p.get("Building")]
        payload["buildings"] = remaining
        save_json(path, payload)
        replica = read_json(replica_path)
        replica["buildings"] = remaining
        save_json(replica_path, replica)
        with self.assertRaisesRegex(ValueError, "without a passing near-home tower control"):
            read_results(self.folder)

    def test_unfunded_stone_supply_rejects_submitted_tower(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        payload = read_json(path)
        payload["supply"]["FundedStone"] = False
        payload["supply"]["Funded"] = False
        payload["supply"]["After"]["Stone"] = 20
        save_json(path, payload)
        with self.assertRaisesRegex(ValueError, "funded native stone supply"):
            read_results(self.folder)

    def test_missing_supply_record_rejects_submitted_tower(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        payload = read_json(path)
        payload.pop("supply", None)
        save_json(path, payload)
        with self.assertRaisesRegex(ValueError, "funded native stone supply|funded native wood supply"):
            read_results(self.folder)

    def test_underfunded_forward_tower_submission_below_control_cost_is_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        payload = read_json(path)
        fwd_tower = next(p for p in payload["placements"] if p["Role"] == "forward-tower")
        fwd_tower["IdleBefore"]["Stone"] = 9
        fwd_tower["Before"]["Stone"] = 9
        fwd_tower["After"]["Stone"] = 9
        save_json(path, payload)
        with self.assertRaisesRegex(ValueError, "underfunded"):
            read_results(self.folder)

    def test_spoofed_owner_and_replica_on_tower_is_rejected(self):
        path = self.folder / "acting-2/local-2/seat-2.json"
        replica_path = self.folder / "acting-2/local-1/replica.json"
        payload = read_json(path)
        replica = read_json(replica_path)
        for p in payload["placements"]:
            if p["Role"] == "near-tower":
                p["Seat"] = 1
                p["Building"]["Owner"] = 1
                p["Observed"][0]["Owner"] = 1
        payload["buildings"] = [p["Building"] for p in payload["placements"]]
        replica["buildings"] = payload["buildings"]
        save_json(path, payload)
        save_json(replica_path, replica)
        with self.assertRaisesRegex(ValueError, "acting seat"):
            read_results(self.folder)

    def test_spoofed_structure_type_on_tower_is_rejected(self):
        path = self.folder / "acting-2/local-2/seat-2.json"
        replica_path = self.folder / "acting-2/local-1/replica.json"
        payload = read_json(path)
        replica = read_json(replica_path)
        for p in payload["placements"]:
            if p["Role"] == "near-tower":
                p["ExpectedType"] = 26
                p["Building"]["Type"] = 26
                p["Observed"][0]["Type"] = 26
        payload["buildings"] = [p["Building"] for p in payload["placements"]]
        replica["buildings"] = payload["buildings"]
        save_json(path, payload)
        save_json(replica_path, replica)
        with self.assertRaisesRegex(ValueError, "structure type|ExpectedType|tower"):
            read_results(self.folder)

    def test_unexpected_observed_structure_must_reconcile_with_replica(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        payload = read_json(path)
        fwd_tower = next(p for p in payload["placements"] if p["Role"] == "forward-tower")
        fwd_tower["Observed"].append({"Id": 77, "Owner": 2, "Type": 74, "X": 400, "Y": 389, "Health": 300})
        save_json(path, payload)
        with self.assertRaisesRegex(ValueError, "missing on the other replica"):
            read_results(self.folder)

    def test_supply_building_missing_on_replica_is_caught(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        payload = read_json(path)
        payload["placements"].insert(0, {
            "Role": "supply",
            "Name": "market",
            "Seat": 1,
            "ExpectedType": 26,
            "Requested": [328, 396],
            "RequestTick": 260,
            "Submitted": True,
            "Pad": {"Blocked": 0, "Elevation": 8},
            "TroopsWithin12": [],
            "IdleBefore": stock(gold=10000, wood=192, stone=0, clock=252),
            "Before": stock(gold=10000, wood=192, stone=0, clock=260),
            "After": stock(gold=10000, wood=187, stone=0, clock=272),
            "Building": {"Id": 99, "Owner": 1, "Type": 26, "X": 328, "Y": 396, "Health": 200},
            "Observed": [{"Id": 99, "Owner": 1, "Type": 26, "X": 328, "Y": 396, "Health": 200}],
            "Footprint": [[328, 396]],
        })
        save_json(path, payload)
        with self.assertRaisesRegex(ValueError, "supply missing on the other replica"):
            read_results(self.folder)

    def test_forward_hovel_must_precede_forward_tower_when_both_submitted(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        payload = read_json(path)
        for p in payload["placements"]:
            if p["Role"] == "forward-hovel":
                p["RequestTick"] = 410
            elif p["Role"] == "forward-tower":
                p["RequestTick"] = 390
        save_json(path, payload)
        with self.assertRaisesRegex(ValueError, "Forward hovel must precede forward tower|earlier submitted forward hovel"):
            read_results(self.folder)

    def test_seat_two_rebinding_is_rejected(self):
        path = self.folder / "acting-2/local-2/seat-2.json"
        save_json(path, {**read_json(path), "playerID": 1})
        with self.assertRaisesRegex(ValueError, "seat binding"):
            read_results(self.folder)

    def test_peer_must_observe_placement_under_same_owner(self):
        path = self.folder / "acting-2/local-1/replica.json"
        payload = read_json(path)
        payload["buildings"][2]["Owner"] = 1
        save_json(path, payload)
        with self.assertRaisesRegex(ValueError, "missing on the other replica"):
            read_results(self.folder)

    def test_pad_selection_has_to_agree_between_peers(self):
        path = self.folder / "acting-2/local-1/game-terrain.json"
        save_json(path, {**read_json(path), "forwardHovel": {"Point": [401, 409]}})
        with self.assertRaisesRegex(ValueError, "surveys disagree"):
            read_results(self.folder)

    def test_near_tower_below_funded_stone_target_is_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        payload = read_json(path)
        near_tower = next(p for p in payload["placements"] if p["Role"] == "near-tower")
        near_tower["IdleBefore"]["Stone"] = 20
        near_tower["Before"]["Stone"] = 20
        near_tower["After"]["Stone"] = 10
        save_json(path, payload)
        with self.assertRaisesRegex(ValueError, "funded stone target"):
            read_results(self.folder)

    def test_missing_supply_completion_clock_is_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        original = read_json(path)
        missing_clock = read_json(path)
        missing_clock["supply"]["After"].pop("Clock")
        save_json(path, missing_clock)
        with self.assertRaisesRegex(ValueError, "clock|Supply"):
            read_results(self.folder)

        inverted_clock = read_json(path)
        inverted_clock["supply"] = {
            **original["supply"],
            "Before": {**original["supply"]["Before"], "Clock": 290},
            "After": {**original["supply"]["After"], "Clock": 280},
        }
        save_json(path, inverted_clock)
        with self.assertRaisesRegex(ValueError, "Supply start must precede supply completion"):
            read_results(self.folder)

    def test_earlier_submitted_hovel_missing_completion_snapshot_is_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        payload = read_json(path)
        fwd_hovel = next(p for p in payload["placements"] if p["Role"] == "forward-hovel")
        fwd_hovel["After"] = None
        save_json(path, payload)
        with self.assertRaisesRegex(ValueError, "Forward hovel|clock|completion"):
            read_results(self.folder)

    def test_top_up_must_actually_fund_stone_and_precede_forward_tower(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        base = read_json(path)
        # Set up a 25-stone tower control starting at 30 stone, leaving 5 stone (< 25),
        # with non-overlapping forward-hovel (360..384) and forward-tower (390..414) windows.
        for p in base["placements"]:
            if p["Role"] == "near-tower":
                p["IdleBefore"]["Stone"] = 30
                p["Before"]["Stone"] = 30
                p["After"]["Stone"] = 5
            elif p["Role"] == "forward-hovel":
                p["RequestTick"] = 372
                p["IdleBefore"]["Clock"] = 360
                p["Before"]["Clock"] = 372
                p["After"]["Clock"] = 384
            elif p["Role"] == "forward-tower":
                p["RequestTick"] = 402
                p["IdleBefore"]["Clock"] = 390
                p["Before"]["Clock"] = 402
                p["After"]["Clock"] = 414
                p["IdleBefore"]["Stone"] = 25
                p["Before"]["Stone"] = 25
                p["After"]["Stone"] = 0
            elif p["Role"] == "route-granary":
                p["RequestTick"] = 432
                p["IdleBefore"]["Clock"] = 420
                p["Before"]["Clock"] = 432
                p["After"]["Clock"] = 444
            elif p["Role"] == "route-orchard":
                p["RequestTick"] = 462
                p["IdleBefore"]["Clock"] = 450
                p["Before"]["Clock"] = 462
                p["After"]["Clock"] = 474

        # Shortage without any top-up record must be rejected.
        save_json(path, base)
        with self.assertRaisesRegex(ValueError, "requires a recorded stone top-up"):
            read_results(self.folder)

        # Claimed funded top-up with zero stone remaining must be rejected.
        zero_stone_topup = {
            **base,
            "towerTopUp": {
                "TargetStone": 25,
                "Funded": True,
                "FundedStone": True,
                "QuietAfterSupply": True,
                "Before": stock(gold=9000, wood=32, stone=5, clock=345),
                "After": stock(gold=8900, wood=32, stone=0, clock=355),
            },
        }
        save_json(path, zero_stone_topup)
        with self.assertRaisesRegex(ValueError, "top-up"):
            read_results(self.folder)

        # Equal clocks / no stone gained must be rejected.
        equal_clock_topup = {
            **base,
            "towerTopUp": {
                "TargetStone": 25,
                "Funded": True,
                "FundedStone": True,
                "QuietAfterSupply": True,
                "Before": stock(gold=9000, wood=32, stone=5, clock=345),
                "After": stock(gold=8900, wood=32, stone=25, clock=345),
            },
        }
        save_json(path, equal_clock_topup)
        with self.assertRaisesRegex(ValueError, "top-up"):
            read_results(self.folder)

        no_gain_topup = {
            **base,
            "towerTopUp": {
                "TargetStone": 25,
                "Funded": True,
                "FundedStone": True,
                "QuietAfterSupply": True,
                "Before": stock(gold=9000, wood=32, stone=25, clock=345),
                "After": stock(gold=8900, wood=32, stone=25, clock=355),
            },
        }
        save_json(path, no_gain_topup)
        with self.assertRaisesRegex(ValueError, "top-up"):
            read_results(self.folder)

        # Late top-up completing after forward hovel or forward tower starts must be rejected.
        overlapping_hovel_topup = {
            **base,
            "towerTopUp": {
                "TargetStone": 25,
                "Funded": True,
                "FundedStone": True,
                "QuietAfterSupply": True,
                "Before": stock(gold=9000, wood=32, stone=5, clock=345),
                "After": stock(gold=8900, wood=32, stone=25, clock=365),
            },
        }
        save_json(path, overlapping_hovel_topup)
        with self.assertRaisesRegex(ValueError, "Stone top-up must precede forward hovel"):
            read_results(self.folder)

        late_topup = {
            **base,
            "towerTopUp": {
                "TargetStone": 25,
                "Funded": True,
                "FundedStone": True,
                "QuietAfterSupply": True,
                "Before": stock(gold=9000, wood=32, stone=5, clock=345),
                "After": stock(gold=8900, wood=32, stone=25, clock=420),
            },
        }
        save_json(path, late_topup)
        with self.assertRaisesRegex(ValueError, "top-up|precede"):
            read_results(self.folder)

        # Real funded top-up transition preceding forward-hovel must pass and preserve clocks in result.json.
        valid_topup = {
            **base,
            "towerTopUp": {
                "TargetStone": 25,
                "Funded": True,
                "FundedStone": True,
                "QuietAfterSupply": True,
                "Before": stock(gold=9000, wood=32, stone=5, clock=345),
                "After": stock(gold=8900, wood=32, stone=25, clock=355),
            },
        }
        save_json(path, valid_topup)
        result = read_results(self.folder)
        self.assertEqual(result[0]["forward"]["tower"], "accepted at matched debit")
        self.assertEqual(result[0]["towerTopUp"]["clockBefore"], 345)
        self.assertEqual(result[0]["towerTopUp"]["clockAfter"], 355)
        self.assertEqual(result[0]["towerTopUp"]["stoneBefore"], 5)
        self.assertEqual(result[0]["towerTopUp"]["stoneAfter"], 25)

        # Failed top-up with gated forward orders and quietStock=False must still be preserved in result.json.
        failed_topup = read_json(path)
        failed_topup["quietStock"] = False
        failed_topup["towerTopUp"] = {
            "TargetStone": 25,
            "Funded": False,
            "FundedStone": False,
            "QuietAfterSupply": False,
            "Before": stock(gold=9000, wood=32, stone=5, clock=345),
            "After": stock(gold=9000, wood=32, stone=5, clock=360),
            "FailureReason": "stocks did not stabilize after stone top-up",
        }
        for p in failed_topup["placements"]:
            if p["Role"] in ("forward-hovel", "forward-tower"):
                p["Submitted"] = False
                p["GateReason"] = "stocks did not stabilize before " + p["Role"]
                p["IdleBefore"] = None
                p["After"] = None
                p["Building"] = None
                p["Observed"] = []
                p["Footprint"] = None
        remaining = [p["Building"] for p in failed_topup["placements"] if p.get("Building")]
        failed_topup["buildings"] = remaining
        save_json(path, failed_topup)
        replica = read_json(replica_path)
        replica["buildings"] = remaining
        save_json(replica_path, replica)
        inconclusive = read_results(self.folder)
        self.assertTrue(inconclusive[0]["forward"]["tower"].startswith("inconclusive:"))
        self.assertIn("towerTopUp", inconclusive[0])
        self.assertFalse(inconclusive[0]["towerTopUp"]["funded"])
        self.assertEqual(inconclusive[0]["towerTopUp"]["clockBefore"], 345)
        self.assertEqual(inconclusive[0]["towerTopUp"]["clockAfter"], 360)

    def test_submitted_record_completeness_boolean_state_and_bounded_failed_supply(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)

        # Removing After from submitted forward-tower must be rejected at ingestion.
        missing_after = read_json(path)
        fwd_tower = next(p for p in missing_after["placements"] if p["Role"] == "forward-tower")
        fwd_tower["After"] = None
        fwd_tower["Building"] = None
        fwd_tower["Observed"] = []
        fwd_tower["Footprint"] = None
        remaining = [p["Building"] for p in missing_after["placements"] if p.get("Building")]
        missing_after["buildings"] = remaining
        save_json(path, missing_after)
        save_json(replica_path, {**original_replica, "buildings": remaining})
        with self.assertRaisesRegex(ValueError, "missing a complete completion snapshot"):
            read_results(self.folder)

        # Backwards completion clock (After.Clock < Before.Clock) must be rejected at ingestion.
        backwards_clock = read_json(path)
        fwd_tower = next(p for p in backwards_clock["placements"] if p["Role"] == "forward-tower")
        fwd_tower["After"] = {**fwd_tower["Before"], "Clock": fwd_tower["Before"]["Clock"] - 5}
        save_json(path, backwards_clock)
        with self.assertRaisesRegex(ValueError, "out-of-order"):
            read_results(self.folder)

        # Genuine incomplete window (monotonic valid clocks, < 6 clocks elapsed) stays inconclusive.
        short_window = read_json(path)
        fwd_tower = next(p for p in short_window["placements"] if p["Role"] == "forward-tower")
        fwd_tower["After"] = {**fwd_tower["Before"], "Clock": fwd_tower["Before"]["Clock"] + 3}
        save_json(path, short_window)
        result = read_results(self.folder)
        self.assertIn("clock", result[0]["forward"]["tower"])

        # Integer 1 for Submitted (non-boolean) must be rejected instead of bypassing checks.
        int_submitted = read_json(path)
        int_submitted["placements"] = [dict(p) for p in original["placements"]]
        int_submitted["buildings"] = original["buildings"]
        fwd_hovel = next(p for p in int_submitted["placements"] if p["Role"] == "forward-hovel")
        fwd_hovel["Submitted"] = 1
        save_json(path, int_submitted)
        save_json(replica_path, original_replica)
        with self.assertRaisesRegex(ValueError, "boolean Submitted"):
            read_results(self.folder)

        # Failed supply record with no measured orders submitted still cannot exceed pair end clock.
        failed_supply = read_json(path)
        failed_supply["placements"] = []
        failed_supply["buildings"] = []
        failed_supply["supply"]["Funded"] = False
        failed_supply["supply"]["FundedStone"] = False
        failed_supply["supply"]["FundedWood"] = False
        failed_supply["supply"]["After"]["Stone"] = 0
        failed_supply["supply"]["After"]["Wood"] = 0
        failed_supply["supply"]["After"]["Clock"] = 1200
        save_json(path, failed_supply)
        save_json(replica_path, {**original_replica, "buildings": []})
        with self.assertRaisesRegex(ValueError, "Supply completion must precede pair end"):
            read_results(self.folder)

        # Bounded failed supply with no measured orders yields clean inconclusive verdicts.
        failed_supply["supply"]["After"]["Clock"] = 280
        save_json(path, failed_supply)
        inconclusive = read_results(self.folder)
        self.assertTrue(inconclusive[0]["forward"]["hovel"].startswith("inconclusive:"))
        self.assertTrue(inconclusive[0]["forward"]["tower"].startswith("inconclusive:"))

    def test_near_tower_overlapping_forward_hovel_is_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        payload = read_json(path)
        for p in payload["placements"]:
            if p["Role"] == "near-tower":
                p["RequestTick"] = 365
                p["IdleBefore"]["Clock"] = 353
                p["Before"]["Clock"] = 365
                p["After"]["Clock"] = 377
        save_json(path, payload)
        with self.assertRaisesRegex(ValueError, "Near-home tower control must precede forward hovel"):
            read_results(self.folder)

    def test_unsuccessful_stockpile_fallback_attempts_are_preserved_and_reconciled(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        payload = read_json(path)
        replica = read_json(replica_path)
        stockpile_b = {"Id": 88, "Owner": 1, "Type": 10, "X": 355, "Y": 398, "Health": 200}
        failed_attempt = {
            "Role": "supply-stockpile",
            "Name": "stockpile",
            "Seat": 1,
            "ExpectedType": 10,
            "Requested": [352, 398],
            "RequestTick": 262,
            "Submitted": True,
            "Pad": {"Blocked": 0, "Elevation": 8},
            "TroopsWithin12": [],
            "Before": stock(gold=10000, wood=40, stone=0, clock=260),
            "After": stock(gold=10000, wood=40, stone=0, clock=266),
            "Observed": [],
            "Building": None,
            "Footprint": None,
        }
        succeeded_attempt = {
            "Role": "supply-stockpile-2",
            "Name": "stockpile",
            "Seat": 1,
            "ExpectedType": 10,
            "Requested": [355, 398],
            "RequestTick": 270,
            "Submitted": True,
            "Pad": {"Blocked": 0, "Elevation": 8},
            "TroopsWithin12": [],
            "Before": stock(gold=10000, wood=40, stone=0, clock=268),
            "After": stock(gold=10000, wood=40, stone=0, clock=274),
            "Observed": [stockpile_b],
            "Building": stockpile_b,
            "Footprint": [[355, 398]],
        }
        payload["placements"] = [failed_attempt, succeeded_attempt, *payload["placements"]]
        payload["buildings"] = [stockpile_b, *payload["buildings"]]
        replica["buildings"] = [stockpile_b, *replica["buildings"]]
        save_json(path, payload)
        save_json(replica_path, replica)
        self.assertEqual(read_results(self.folder)[0]["forward"]["tower"], "accepted at matched debit")

        # Unexpected structure observed on the unsuccessful stockpile attempt must reconcile with replica.
        payload["placements"][0]["Observed"] = [{"Id": 89, "Owner": 1, "Type": 10, "X": 352, "Y": 398, "Health": 200}]
        save_json(path, payload)
        with self.assertRaisesRegex(ValueError, "missing on the other replica"):
            read_results(self.folder)

    def test_replica_clock_tolerance_and_route_sample_window_bounds(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"

        # 1-clock difference on identical finalTick is within declared native loopback tolerance.
        replica = read_json(replica_path)
        replica["clock"] = 900
        save_json(replica_path, replica)
        self.assertEqual(read_results(self.folder)[0]["forward"]["tower"], "accepted at matched debit")

        # 2-clock difference exceeds tolerance and must be rejected.
        replica["clock"] = 899
        save_json(replica_path, replica)
        with self.assertRaisesRegex(ValueError, "different clocks"):
            read_results(self.folder)

        # Restore matching clocks and verify route samples before route buildings fail workerRoute.
        replica["clock"] = 901
        save_json(replica_path, replica)
        payload = read_json(path)
        payload["route"]["Samples"] = [[-20, 400, 432], [200, 370, 430], [300, 344, 429]]
        save_json(path, payload)
        self.assertFalse(read_results(self.folder)[0]["workerRoute"])

    def test_missing_request_ticks_or_out_of_bounds_timeline_is_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)

        # Removing all four measured RequestTicks must be rejected.
        no_ticks = read_json(path)
        for p in no_ticks["placements"]:
            if p["Role"] in ("near-hovel", "near-tower", "forward-hovel", "forward-tower"):
                p.pop("RequestTick")
        save_json(path, no_ticks)
        with self.assertRaisesRegex(ValueError, "RequestTick"):
            read_results(self.folder)

        # Moving pair finalTick and clock below placement tick/clock must be rejected.
        early_end = {**original, "finalTick": 350, "clock": 350}
        early_replica = {**original_replica, "finalTick": 350, "clock": 350}
        save_json(path, early_end)
        save_json(replica_path, early_replica)
        with self.assertRaisesRegex(ValueError, "RequestTick|pair end|exceeds"):
            read_results(self.folder)

        # Moving only clock below After.Clock must also be rejected.
        early_clock = {**original, "clock": 350}
        early_clock_replica = {**original_replica, "clock": 350}
        save_json(path, early_clock)
        save_json(replica_path, early_clock_replica)
        with self.assertRaisesRegex(ValueError, "clock|pair end|exceeds"):
            read_results(self.folder)

    def test_contradictory_footprint_missing_troops_bad_elevation_and_missing_stock_key(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)

        # Off-pad footprint on a placed tower must be rejected at ingestion, not downgraded to inconclusive.
        off_pad_fp = read_json(path)
        fwd_tower = next(p for p in off_pad_fp["placements"] if p["Role"] == "forward-tower")
        fwd_tower["Footprint"] = [[400, 389], [410, 389]]
        save_json(path, off_pad_fp)
        with self.assertRaisesRegex(ValueError, "Footprint"):
            read_results(self.folder)

        # Contradictory footprint with Building=None and Observed=[] must be rejected at ingestion.
        contradictory = read_json(path)
        contradictory["placements"] = [dict(p) for p in original["placements"]]
        fwd_tower = next(p for p in contradictory["placements"] if p["Role"] == "forward-tower")
        fwd_tower["Building"] = None
        fwd_tower["Observed"] = []
        fwd_tower["Footprint"] = [[410, 389]]
        fwd_tower["After"] = {**fwd_tower["Before"], "Clock": fwd_tower["Before"]["Clock"] + 12}
        remaining = [p["Building"] for p in contradictory["placements"] if p.get("Building")]
        contradictory["buildings"] = remaining
        save_json(path, contradictory)
        save_json(replica_path, {**original_replica, "buildings": remaining})
        with self.assertRaisesRegex(ValueError, "contradictory Footprint"):
            read_results(self.folder)

        # Missing TroopsWithin12 on a rejected forward tower must be rejected at ingestion.
        no_troops = read_json(path)
        fwd_tower = next(p for p in no_troops["placements"] if p["Role"] == "forward-tower")
        fwd_tower["Footprint"] = None
        fwd_tower.pop("TroopsWithin12")
        save_json(path, no_troops)
        with self.assertRaisesRegex(ValueError, "TroopsWithin12"):
            read_results(self.folder)

        # Elevation inconsistent with terrain survey must be rejected at ingestion.
        bad_elev = read_json(path)
        fwd_tower = next(p for p in bad_elev["placements"] if p["Role"] == "forward-tower")
        fwd_tower["TroopsWithin12"] = []
        fwd_tower["Pad"] = {"Blocked": 0, "Elevation": 12}
        save_json(path, bad_elev)
        with self.assertRaisesRegex(ValueError, "elevation"):
            read_results(self.folder)

        # Missing stockpile key in After snapshot must be rejected, not defaulted to zero.
        missing_stock = read_json(path)
        fwd_tower = next(p for p in missing_stock["placements"] if p["Role"] == "forward-tower")
        fwd_tower["Pad"] = {"Blocked": 0, "Elevation": 8}
        fwd_tower["After"] = {k: v for k, v in fwd_tower["After"].items() if k != "Hops"}
        save_json(path, missing_stock)
        with self.assertRaisesRegex(ValueError, "incomplete After stock snapshot"):
            read_results(self.folder)

    def test_final_building_health_mismatch_rejected_while_over_time_health_change_allowed(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"

        # Mismatched Health (300 vs 1) on the final forward tower snapshot must be rejected.
        replica = read_json(replica_path)
        for b in replica["buildings"]:
            if b["Id"] == 4:
                b["Health"] = 1
        save_json(replica_path, replica)
        with self.assertRaisesRegex(ValueError, "Final building snapshots disagree"):
            read_results(self.folder)

        # Restoring matching final Health=300 while placement-time Health was 100 must remain valid.
        for b in replica["buildings"]:
            if b["Id"] == 4:
                b["Health"] = 300
        save_json(replica_path, replica)
        payload = read_json(path)
        fwd_tower = next(p for p in payload["placements"] if p["Role"] == "forward-tower")
        fwd_tower["Building"]["Health"] = 100
        fwd_tower["Observed"][0]["Health"] = 100
        save_json(path, payload)
        result = read_results(self.folder)
        self.assertEqual(result[0]["forward"]["tower"], "accepted at matched debit")

    def test_missing_actor_final_buildings_or_observed_list_is_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        original = read_json(path)

        no_buildings = dict(original)
        no_buildings.pop("buildings")
        save_json(path, no_buildings)
        with self.assertRaisesRegex(ValueError, "final building list"):
            read_results(self.folder)

        no_observed = read_json(path)
        no_observed["buildings"] = original["buildings"]
        near_tower = next(p for p in no_observed["placements"] if p["Role"] == "near-tower")
        near_tower.pop("Observed")
        save_json(path, no_observed)
        with self.assertRaisesRegex(ValueError, "Observed"):
            read_results(self.folder)

    def test_omitted_or_empty_forward_observations_with_conflicting_final_tower_cannot_reject(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        payload = read_json(path)
        fwd_tower = next(p for p in payload["placements"] if p["Role"] == "forward-tower")
        fwd_tower["Building"] = None
        fwd_tower["Footprint"] = None
        fwd_tower["After"] = {**fwd_tower["Before"], "Clock": fwd_tower["Before"]["Clock"] + 12}
        fwd_tower.pop("Observed")
        save_json(path, payload)
        with self.assertRaisesRegex(ValueError, "Observed"):
            read_results(self.folder)

        fwd_tower["Observed"] = []
        save_json(path, payload)
        result = read_results(self.folder)
        self.assertTrue(result[0]["forward"]["tower"].startswith("inconclusive:"))

    def test_off_pad_forward_request_or_origin_is_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        payload = read_json(path)
        replica = read_json(replica_path)
        shifted = [410, 389]
        fwd_tower = next(p for p in payload["placements"] if p["Role"] == "forward-tower")
        fwd_tower["Requested"] = shifted
        fwd_tower["Building"] = {**fwd_tower["Building"], "X": 410, "Y": 389}
        fwd_tower["Observed"] = [fwd_tower["Building"]]
        fwd_tower["Footprint"] = [[410 + dx, 389 + dy] for dx in (-1, 0, 1) for dy in (-1, 0, 1)]
        payload["buildings"] = [p["Building"] for p in payload["placements"]]
        replica["buildings"] = payload["buildings"]
        save_json(path, payload)
        save_json(replica_path, replica)
        with self.assertRaisesRegex(ValueError, "surveyed pad"):
            read_results(self.folder)

        # Even if both replicas move game-terrain.json's forwardTower off the pinned [400, 389] pad, reject it.
        for terrain_path in (
            self.folder / "acting-1/local-1/game-terrain.json",
            self.folder / "acting-1/local-2/game-terrain.json",
        ):
            terrain = read_json(terrain_path)
            terrain["forwardTower"]["Point"] = shifted
            save_json(terrain_path, terrain)
        with self.assertRaisesRegex(ValueError, "differs from pinned pad"):
            read_results(self.folder)

    def test_overlapping_fallback_submissions_and_missing_fallback_telemetry_are_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)
        stockpile_b = {"Id": 88, "Owner": 1, "Type": 10, "X": 355, "Y": 398, "Health": 200}

        def make_fallback(role, point, tick, start_clk, end_clk, building=None):
            return {
                "Role": role,
                "Name": "stockpile",
                "Seat": 1,
                "ExpectedType": 10,
                "Requested": point,
                "RequestTick": tick,
                "Submitted": True,
                "Pad": {"Blocked": 0, "Elevation": 8},
                "TroopsWithin12": [],
                "Before": stock(gold=10000, wood=40, stone=0, clock=start_clk),
                "After": stock(gold=10000, wood=40, stone=0, clock=end_clk),
                "Observed": [building] if building else [],
                "Building": building,
                "Footprint": [[building["X"], building["Y"]]] if building else None,
            }

        # Two fallback submissions at the same tick 265 with overlapping clocks 260-269 and 265-274 must fail.
        overlapping = read_json(path)
        overlapping["placements"] = [
            make_fallback("supply-stockpile", [352, 398], 265, 260, 269, None),
            make_fallback("supply-stockpile-2", [355, 398], 265, 265, 274, stockpile_b),
            *original["placements"],
        ]
        overlapping["buildings"] = [stockpile_b, *original["buildings"]]
        save_json(path, overlapping)
        save_json(replica_path, {**original_replica, "buildings": overlapping["buildings"]})
        with self.assertRaisesRegex(ValueError, "must precede"):
            read_results(self.folder)

        # Missing Requested, Pad, TroopsWithin12, blocked Pad, or off-pad Building/Footprint on fallback must fail.
        for mutate, pattern in (
            (lambda fb: fb.pop("Requested"), "Requested"),
            (lambda fb: fb.pop("Pad"), "Pad"),
            (lambda fb: fb.update({"Pad": {"Blocked": 1, "Elevation": 8}}), "blocked"),
            (lambda fb: fb.pop("TroopsWithin12"), "TroopsWithin12"),
            (lambda fb: fb.update({"Footprint": [[370, 398]]}), "Footprint"),
            (lambda fb: fb.update({"Observed": []}), "Observed"),
        ):
            payload = read_json(path)
            fb = make_fallback("supply-stockpile", [355, 398], 265, 260, 269, stockpile_b)
            mutate(fb)
            payload["placements"] = [fb, *original["placements"]]
            payload["buildings"] = [stockpile_b, *original["buildings"]]
            save_json(path, payload)
            save_json(replica_path, {**original_replica, "buildings": payload["buildings"]})
            with self.assertRaisesRegex(ValueError, pattern):
                read_results(self.folder)

    def test_failed_top_up_overlapping_route_and_unbounded_top_up_stage_clocks_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)

        # With both forward orders gated, a failed top-up (342..440) overlapping route-granary (408..432) must fail.
        overlapping = read_json(path)
        for p in overlapping["placements"]:
            if p["Role"] == "near-tower":
                p["IdleBefore"]["Stone"] = 30
                p["Before"]["Stone"] = 30
                p["After"]["Stone"] = 5
            elif p["Role"] in ("forward-hovel", "forward-tower"):
                p["Submitted"] = False
                p["GateCode"] = "insufficient_resources"
                p["GateReason"] = "stone top-up did not fund comparison"
                p["IdleBefore"] = None
                p["After"] = None
                p["Building"] = None
                p["Observed"] = []
                p["Footprint"] = None
        overlapping["towerTopUp"] = {
            "TargetStone": 25,
            "Funded": False,
            "FundedStone": False,
            "QuietAfterSupply": True,
            "Before": stock(gold=9000, wood=32, stone=5, clock=342),
            "After": stock(gold=9000, wood=32, stone=5, clock=440),
            "FailureReason": "native stone top-up remained at 5",
        }
        remaining = [p["Building"] for p in overlapping["placements"] if p.get("Building")]
        overlapping["buildings"] = remaining
        save_json(path, overlapping)
        save_json(replica_path, {**original_replica, "buildings": remaining})
        with self.assertRaisesRegex(ValueError, "Stone top-up must precede route granary"):
            read_results(self.folder)

        # Unbounded AfterClear.Clock (10000 > pair end 901) on towerTopUp must fail.
        overlapping["towerTopUp"]["After"]["Clock"] = 360
        overlapping["towerTopUp"]["AfterClear"] = stock(gold=9000, wood=32, stone=5, clock=10000)
        save_json(path, overlapping)
        with self.assertRaisesRegex(ValueError, "AfterClear must precede"):
            read_results(self.folder)

        # Valid bounded AfterMarket and AfterClear on failed top-up preceding route-granary must pass.
        overlapping["towerTopUp"]["AfterMarket"] = stock(gold=9000, wood=32, stone=5, clock=345)
        overlapping["towerTopUp"]["AfterClear"] = stock(gold=9000, wood=32, stone=5, clock=350)
        save_json(path, overlapping)
        result = read_results(self.folder)
        self.assertTrue(result[0]["workerRoute"])
        self.assertFalse(result[0]["towerTopUp"]["funded"])

    def test_non_boolean_funding_and_quiet_stock_flags_are_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        original = read_json(path)

        # String "false" must never pass as truthy in supply_funded_for, summarize_supply, or read_results.
        string_supply = {
            **original["supply"],
            "Funded": "false",
            "FundedStone": "false",
            "FundedWood": "false",
            "QuietAfterSupply": "false",
        }
        self.assertFalse(native_fixture.supply_funded_for(string_supply, "tower"))
        self.assertFalse(native_fixture.supply_funded_for(string_supply, "hovel"))
        summary = native_fixture.summarize_supply(string_supply)
        self.assertFalse(summary["funded"])
        self.assertFalse(summary["fundedStone"])
        self.assertFalse(summary["fundedWood"])
        self.assertFalse(summary["quietAfterSupply"])

        for key in ("Funded", "FundedStone", "FundedWood", "QuietAfterSupply", "MarketPlaced"):
            bad = read_json(path)
            bad["supply"] = {**original["supply"], key: "false"}
            save_json(path, bad)
            with self.assertRaisesRegex(ValueError, "must be a boolean"):
                read_results(self.folder)

        bad_quiet = {**original, "quietStock": "false"}
        save_json(path, bad_quiet)
        with self.assertRaisesRegex(ValueError, "boolean quietStock"):
            read_results(self.folder)

    def test_mismatched_elevation_forward_submission_rejected_while_withheld_preserved(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        for terrain_path in (
            self.folder / "acting-1/local-1/game-terrain.json",
            self.folder / "acting-1/local-2/game-terrain.json",
            self.folder / "acting-2/local-1/game-terrain.json",
            self.folder / "acting-2/local-2/game-terrain.json",
        ):
            terrain = read_json(terrain_path)
            terrain["forwardTower"]["Pad"]["Elevation"] = 9
            save_json(terrain_path, terrain)
        for s in (1, 2):
            p_path = self.folder / f"acting-{s}/local-{s}/seat-{s}.json"
            payload = read_json(p_path)
            fwd_tower = next(p for p in payload["placements"] if p["Role"] == "forward-tower")
            fwd_tower["Pad"]["Elevation"] = 9
            save_json(p_path, payload)

        # Submitted forward tower with elevation 9 against near-home tower control at 8 must be rejected.
        with self.assertRaisesRegex(ValueError, "surveyed elevation 9 differing from near-home tower control elevation 8"):
            read_results(self.folder)

        # Properly withheld forward tower (Submitted=False, structured GateCode) must succeed as inconclusive.
        for s in (1, 2):
            p_path = self.folder / f"acting-{s}/local-{s}/seat-{s}.json"
            r_path = self.folder / f"acting-{s}/local-{3 - s}/replica.json"
            payload = read_json(p_path)
            fwd_tower = next(p for p in payload["placements"] if p["Role"] == "forward-tower")
            fwd_tower["Submitted"] = False
            fwd_tower["GateCode"] = "elevation_mismatch"
            fwd_tower["GateReason"] = "forward pad elevation (9) differs from near-home control (8)"
            fwd_tower["IdleBefore"] = None
            fwd_tower["After"] = None
            fwd_tower["Building"] = None
            fwd_tower["Observed"] = []
            fwd_tower["Footprint"] = None
            remaining = [p["Building"] for p in payload["placements"] if p.get("Building")]
            payload["buildings"] = remaining
            save_json(p_path, payload)
            replica = read_json(r_path)
            replica["buildings"] = remaining
            save_json(r_path, replica)
        result = read_results(self.folder)
        for row in result:
            self.assertEqual(row["forward"]["hovel"], "accepted at matched debit")
            self.assertEqual(row["forward"]["tower"], "inconclusive: pad elevation differs from control")
            self.assertFalse(row["forwardDetails"]["tower"]["submitted"])
            self.assertEqual(row["forwardDetails"]["tower"]["gateCode"], "elevation_mismatch")
            self.assertIn("elevation", row["forwardDetails"]["tower"]["gateReason"])

        # Structured GateCode drives assess classification without relying on GateReason wording.
        control = placement(1, "near-tower", "tower", [340, 380], 10, 2, request_tick=330, clock=330)
        withheld_res = {
            **placement(1, "forward-tower", "tower", [400, 389], 0, 4, request_tick=390, clock=390),
            "Submitted": False,
            "GateCode": "insufficient_resources",
            "GateReason": "custom diagnostic wording",
            "IdleBefore": None,
            "After": None,
            "Building": None,
            "Observed": [],
            "Footprint": None,
        }
        self.assertEqual(
            assess(control, withheld_res, seat=1, kind="tower"),
            "inconclusive: fewer resources than the matched near-home cost",
        )

    def test_worker_route_samples_bounded_by_placement_completion_and_trace_budget(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        # route-orchard RequestTick=450 -> BuildTicks=12 -> trace start=462 -> valid sample ticks in [470, min(end, 8462)].
        payload = read_json(path)
        payload["route"]["Samples"] = [[451, 400, 432], [564, 370, 430], [631, 344, 429]]
        save_json(path, payload)
        self.assertFalse(read_results(self.folder)[0]["workerRoute"])

        payload["route"]["Samples"] = [[469, 400, 432], [564, 370, 430], [631, 344, 429]]
        save_json(path, payload)
        self.assertFalse(read_results(self.folder)[0]["workerRoute"])

        payload["route"]["Samples"] = [[470, 400, 432], [564, 370, 430], [631, 344, 429]]
        save_json(path, payload)
        self.assertTrue(read_results(self.folder)[0]["workerRoute"])

        # Extending finalTick to 10000: sample 8,550 frames after orchard request (tick 9000 > 8462) must fail.
        payload["finalTick"] = 10000
        payload["clock"] = 10001
        payload["route"]["Samples"] = [[470, 400, 432], [4500, 370, 430], [9000, 344, 429]]
        save_json(path, payload)
        replica = read_json(replica_path)
        replica["finalTick"] = 10000
        replica["clock"] = 10001
        save_json(replica_path, replica)
        self.assertFalse(read_results(self.folder)[0]["workerRoute"])

        # Sample right at budget ceiling 450 + 12 + 8000 = 8462 passes; 8463 fails.
        payload["route"]["Samples"] = [[470, 400, 432], [4500, 370, 430], [8462, 344, 429]]
        save_json(path, payload)
        self.assertTrue(read_results(self.folder)[0]["workerRoute"])

        payload["route"]["Samples"] = [[470, 400, 432], [4500, 370, 430], [8463, 344, 429]]
        save_json(path, payload)
        self.assertFalse(read_results(self.folder)[0]["workerRoute"])


class FrozenBuild(unittest.TestCase):
    def _mock_data_dir(self, root):
        data = root / "Game_Data"
        (data / "Plugins/x86_64").mkdir(parents=True)
        (data / "Managed").mkdir(parents=True)
        engine = data / "Plugins/x86_64/CrusaderDE.dll"
        engine.write_bytes(b"mock-native-engine")
        for name in native_fixture.MANAGED:
            (data / "Managed" / f"{name}.dll").write_bytes(f"mock-{name}".encode("ascii"))
        return data, engine

    def test_frozen_artifact_and_inputs_are_checked_before_use(self):
        with tempfile.TemporaryDirectory(prefix="forward-pad-freeze-") as tmp:
            root = Path(tmp)
            data, engine = self._mock_data_dir(root)
            frozen = root / "frozen"
            frozen.mkdir()
            exe = frozen / "ForwardPadProbe.exe"
            exe.write_bytes(b"unexecutable mock")
            plan = native_fixture.build_plan(data)
            manifest = {
                "inputs": {key: digest(path) for key, path in plan.entries.items()},
                "executable": digest(exe),
            }
            save_json(frozen / "build.json", manifest)
            # Repository inputs must be keyed by repo-relative POSIX paths for cross-checkout staging.
            self.assertIn("Mods/OutpostsRoads/ForwardPadControl.cs", manifest["inputs"])

            output = root / "output"
            output.mkdir()
            copy, _, bound_data = copy_frozen_fixture(frozen, output, data, expected_engine_sha=digest(engine))
            self.assertEqual(copy.read_bytes(), b"unexecutable mock")
            self.assertEqual(bound_data, data.resolve())

            # Staging from a second checkout containing byte-identical repo files must succeed.
            second_checkout = root / "garran-checkout"
            for rel_key, src_path in plan.repo_entries.items():
                dest = second_checkout / rel_key
                dest.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(src_path, dest)
            out_garran = root / "out-garran"
            out_garran.mkdir()
            garran_copy, _, garran_data = copy_frozen_fixture(
                frozen, out_garran, data, expected_engine_sha=digest(engine), root=second_checkout
            )
            self.assertEqual(garran_copy.read_bytes(), b"unexecutable mock")
            self.assertEqual(garran_data, data.resolve())

            # Mutating one repo file in Garran's checkout must fail verification.
            (second_checkout / "Mods/OutpostsRoads/ForwardPadControl.cs").write_bytes(b"// altered")
            out_garran_bad = root / "out-garran-bad"
            out_garran_bad.mkdir()
            with self.assertRaisesRegex(ValueError, "has changed"):
                copy_frozen_fixture(
                    frozen, out_garran_bad, data, expected_engine_sha=digest(engine), root=second_checkout
                )

            # Removing ForwardPadControl.cs from build.json must fail.
            trimmed = {
                "inputs": {k: v for k, v in manifest["inputs"].items() if not k.endswith("ForwardPadControl.cs")},
                "executable": manifest["executable"],
            }
            save_json(frozen / "build.json", trimmed)
            out_missing = root / "out-missing"
            out_missing.mkdir()
            with self.assertRaisesRegex(ValueError, "missing required inputs"):
                copy_frozen_fixture(frozen, out_missing, data, expected_engine_sha=digest(engine))

            # Restoring manifest but running against a different game data directory must fail.
            save_json(frozen / "build.json", manifest)
            other_data, _ = self._mock_data_dir(root / "other")
            out_other = root / "out-other"
            out_other.mkdir()
            with self.assertRaisesRegex(ValueError, "missing required inputs|runtime paths"):
                copy_frozen_fixture(frozen, out_other, other_data, expected_engine_sha=digest(engine))

            # Engine SHA mismatch against pinned DE 2.8.2 hash must fail.
            out_engine = root / "out-engine"
            out_engine.mkdir()
            with self.assertRaisesRegex(ValueError, "supported DE 2.8.2"):
                copy_frozen_fixture(frozen, out_engine, data)

            # Mutated executable must fail.
            exe.write_bytes(b"changed")
            out_changed = root / "out-changed"
            out_changed.mkdir()
            with self.assertRaisesRegex(ValueError, "has changed"):
                copy_frozen_fixture(frozen, out_changed, data, expected_engine_sha=digest(engine))

    def test_native_launch_modes_require_frozen_build(self):
        with tempfile.TemporaryDirectory(prefix="forward-pad-cli-") as tmp:
            root = Path(tmp)
            baseline = root / "baseline.map"
            baseline.write_bytes(b"not-a-map")
            for flag in ("--run", "--preflight-only"):
                proc = subprocess.run(
                    [sys.executable, "-B", str(Path(native_fixture.__file__).resolve()),
                     str(root / f"out-{flag.strip('-')}"), flag, "--baseline", str(baseline)],
                    capture_output=True, text=True,
                )
                self.assertNotEqual(proc.returncode, 0)
                self.assertIn("requires --frozen-build", proc.stderr)

    def test_fixture_sources_track_control_module(self):
        names = [p.name for p in native_fixture.fixture_sources()]
        self.assertIn("ForwardPadControl.cs", names)
        self.assertIn("ForwardPadProbe.cs", names)
        self.assertIn("ForwardPadSession.cs", names)


if __name__ == "__main__":
    unittest.main()
