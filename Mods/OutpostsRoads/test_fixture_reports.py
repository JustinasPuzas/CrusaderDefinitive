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


def placement(seat, role, kind, site, cost, building_id, request_tick=300, clock=300):
    before = {"Gold": 100, "Wood": 50, "Stone": 40, "Clock": clock}
    after = {**before, "Clock": clock + 12}
    after["Wood" if kind == "hovel" else "Stone"] -= cost
    building_type = 1 if kind == "hovel" else 74
    building = {"Id": building_id, "Owner": seat, "Type": building_type, "X": site[0], "Y": site[1]}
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
        failed = {**forward, "Building": None, "Observed": [], "After": {**forward["Before"], "Clock": 312}}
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
        conflicting_final = [{"Id": 4, "Owner": 2, "Type": 74, "X": 400, "Y": 389}]
        self.assertTrue(
            assess(control, empty_obs_with_final_tower, seat=2, kind="tower",
                   final_buildings=conflicting_final).startswith("inconclusive:")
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
                {"Role": "route-orchard", "Name": "orchard", "Seat": seat, "ExpectedType": 32,
                 "Requested": [400, 432], "Submitted": True, "RequestTick": 420,
                 "Building": {"Id": 5, "Owner": seat, "Type": 32, "X": 400, "Y": 432},
                 "Observed": [{"Id": 5, "Owner": seat, "Type": 32, "X": 400, "Y": 432}]},
                {"Role": "route-granary", "Name": "granary", "Seat": seat, "ExpectedType": 19,
                 "Requested": [340 if seat == 1 else 460, 429], "Submitted": True, "RequestTick": 450,
                 "Building": {"Id": 6, "Owner": seat, "Type": 19, "X": 340 if seat == 1 else 460, "Y": 429},
                 "Observed": [{"Id": 6, "Owner": seat, "Type": 19, "X": 340 if seat == 1 else 460, "Y": 429}]},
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
                "Before": {"Gold": 10000, "Wood": 192, "Stone": 0, "Clock": 250},
                "After": {"Gold": 10200, "Wood": 32, "Stone": 30, "Clock": 280},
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
            self.assertEqual(row["supply"]["stoneBefore"], 0)
            self.assertEqual(row["supply"]["stoneAfter"], 30)
            tower = row["controls"]["tower"]
            self.assertTrue(tower["passed"])
            self.assertTrue(tower["ownerMatchesSeat"])
            self.assertTrue(tower["replicaMatched"])
            self.assertEqual(tower["footprintTiles"], 9)
            self.assertEqual(tower["stoneBefore"], 40)
            self.assertEqual(tower["stoneAfter"], 30)
            self.assertEqual(tower["stoneDebit"], 10)
            fwd_tower = row["forwardDetails"]["tower"]
            self.assertTrue(fwd_tower["passed"])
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
        fwd_tower["Observed"].append({"Id": 77, "Owner": 2, "Type": 74, "X": 400, "Y": 389})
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
            "Submitted": True,
            "Building": {"Id": 99, "Owner": 1, "Type": 26, "X": 328, "Y": 396},
            "Observed": [{"Id": 99, "Owner": 1, "Type": 26, "X": 328, "Y": 396}],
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
        base = read_json(path)

        zero_stone_topup = {
            **base,
            "towerTopUp": {
                "TargetStone": 10,
                "Funded": True,
                "FundedStone": True,
                "QuietAfterSupply": True,
                "Before": {"Gold": 9000, "Wood": 32, "Stone": 5, "Clock": 345},
                "After": {"Gold": 8900, "Wood": 32, "Stone": 0, "Clock": 355},
            },
        }
        save_json(path, zero_stone_topup)
        with self.assertRaisesRegex(ValueError, "top-up"):
            read_results(self.folder)

        late_topup = {
            **base,
            "towerTopUp": {
                "TargetStone": 10,
                "Funded": True,
                "FundedStone": True,
                "QuietAfterSupply": True,
                "Before": {"Gold": 9000, "Wood": 32, "Stone": 5, "Clock": 345},
                "After": {"Gold": 8900, "Wood": 32, "Stone": 15, "Clock": 420},
            },
        }
        save_json(path, late_topup)
        with self.assertRaisesRegex(ValueError, "top-up|precede"):
            read_results(self.folder)

        valid_topup = {
            **base,
            "towerTopUp": {
                "TargetStone": 10,
                "Funded": True,
                "FundedStone": True,
                "QuietAfterSupply": True,
                "Before": {"Gold": 9000, "Wood": 32, "Stone": 5, "Clock": 345},
                "After": {"Gold": 8900, "Wood": 32, "Stone": 15, "Clock": 355},
            },
        }
        save_json(path, valid_topup)
        self.assertEqual(read_results(self.folder)[0]["forward"]["tower"], "accepted at matched debit")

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
