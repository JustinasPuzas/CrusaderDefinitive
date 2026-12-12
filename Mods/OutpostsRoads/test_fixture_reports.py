"""Acceptance checks for data emitted by the two-seat forward-pad fixture."""

from pathlib import Path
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


def placement(seat, role, kind, site, cost, building_id):
    before = {"Gold": 100, "Wood": 50, "Stone": 40, "Clock": 300}
    after = {**before, "Clock": 312}
    after["Wood" if kind == "hovel" else "Stone"] -= cost
    building_type = 1 if kind == "hovel" else 74
    building = {"Id": building_id, "Owner": seat, "Type": building_type, "X": site[0], "Y": site[1]}
    footprint = (
        [[site[0] + dx, site[1] + dy] for dx in (-1, 0, 1) for dy in (-1, 0, 1)]
        if kind == "tower"
        else [site]
    )
    return {"Role": role, "Name": kind, "Seat": seat, "ExpectedType": building_type, "Requested": site,
            "Submitted": True, "Pad": {"Blocked": 0, "Elevation": 8}, "TroopsWithin12": [],
            "IdleBefore": {**before, "Clock": 288}, "Before": before, "After": after,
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
                save_json(directory / "game-terrain.json",
                          {"forwardHovel": {"Point": [400, 409]}, "forwardTower": {"Point": [400, 389]}})
            orders = [
                placement(seat, "near-hovel", "hovel", [340 if seat == 1 else 460, 415], 6, 1),
                placement(seat, "near-tower", "tower", [340 if seat == 1 else 460, 380], 10, 2),
                placement(seat, "forward-hovel", "hovel", [400, 409], 6, 3),
                placement(seat, "forward-tower", "tower", [400, 389], 10, 4),
                {"Role": "route-orchard", "Building": {"Id": 5, "Owner": seat, "Type": 32, "X": 400, "Y": 432}},
                {"Role": "route-granary", "Building": {"Id": 6, "Owner": seat, "Type": 19, "X": 340, "Y": 429}},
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
                "After": {"Gold": 10200, "Wood": 32, "Stone": 30, "Clock": 760},
                "FailureReason": None,
            }
            save_json(actor / f"seat-{seat}.json", {**shared, "seed": 615, "width": 800,
                      "seat": seat, "playerID": seat, "quietStock": True, "supply": supply,
                      "placements": orders,
                      "route": {"Completed": True, "Serial": 100 + seat,
                                "Samples": [[523, 400, 432], [564, 370, 430], [631, 344, 429]]}})
            save_json(peer / "replica.json", {**shared, "seat": 3 - seat, "playerID": 3 - seat,
                      "buildings": [p["Building"] for p in orders]})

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
        payload = read_json(path)
        near_tower = next(p for p in payload["placements"] if p["Role"] == "near-tower")
        near_tower["Before"] = {**near_tower["Before"], "Stone": 0}
        near_tower["After"] = {**near_tower["After"], "Stone": 0}
        near_tower["Building"] = None
        near_tower["Observed"] = []
        near_tower["Footprint"] = None
        save_json(path, payload)
        with self.assertRaisesRegex(ValueError, "without a passing near-home tower control"):
            read_results(self.folder)

    def test_gated_forward_tower_records_inconclusive_without_submission(self):
        path = self.folder / "acting-2/local-2/seat-2.json"
        payload = read_json(path)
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
        save_json(path, payload)
        result = read_results(self.folder)
        seat2 = result[1]
        self.assertFalse(seat2["controls"]["tower"]["passed"])
        self.assertEqual(seat2["controls"]["tower"]["stoneBefore"], 0)
        self.assertIn("near-home", seat2["forward"]["tower"])
        self.assertFalse(seat2["forwardDetails"]["tower"]["submitted"])
        self.assertIn("near-home control", seat2["forwardDetails"]["tower"]["gateReason"])

    def test_supply_building_missing_on_replica_is_caught(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        payload = read_json(path)
        payload["placements"].insert(0, {
            "Role": "supply",
            "Name": "market",
            "Seat": 1,
            "ExpectedType": 26,
            "Submitted": True,
            "Building": {"Id": 99, "Owner": 1, "Type": 26, "X": 328, "Y": 396},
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
                p["RequestTick"] = 700
            elif p["Role"] == "forward-tower":
                p["RequestTick"] = 650
        save_json(path, payload)
        with self.assertRaisesRegex(ValueError, "Forward hovel must precede forward tower"):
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


class FrozenBuild(unittest.TestCase):
    def test_frozen_artifact_and_inputs_are_checked_before_use(self):
        with tempfile.TemporaryDirectory(prefix="forward-pad-freeze-") as tmp:
            frozen = Path(tmp)
            exe = frozen / "ForwardPadProbe.exe"
            exe.write_bytes(b"unexecutable mock")
            script = Path(native_fixture.__file__).resolve()
            save_json(frozen / "build.json", {"inputs": {str(script): digest(script)}, "executable": digest(exe)})
            output = frozen / "output"
            output.mkdir()
            copy, _ = copy_frozen_fixture(frozen, output)
            self.assertEqual(copy.read_bytes(), b"unexecutable mock")
            exe.write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError, "has changed"):
                copy_frozen_fixture(frozen, output)

    def test_fixture_sources_track_control_module(self):
        names = [p.name for p in native_fixture.fixture_sources()]
        self.assertIn("ForwardPadControl.cs", names)
        self.assertIn("ForwardPadProbe.cs", names)
        self.assertIn("ForwardPadSession.cs", names)


if __name__ == "__main__":
    unittest.main()
