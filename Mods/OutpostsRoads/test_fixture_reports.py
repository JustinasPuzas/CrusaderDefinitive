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


def stock(gold=100, wood=50, stone=40, clock=300, tick=None, got_market=True,
          population=8, free_peasants=8, stone_buy_cost=70, stone_buy_amount=5,
          starting_goods_level=3, stockpile_count=1, **extra):
    base = {
        "Gold": gold,
        "Wood": wood,
        "Stone": stone,
        "Clock": clock,
        "Tick": clock if tick is None else tick,
        "GotMarket": got_market,
        "Population": population,
        "FreePeasants": free_peasants,
        "StoneBuyCost": stone_buy_cost,
        "StoneBuyAmount": stone_buy_amount,
        "StartingGoodsLevel": starting_goods_level,
        "StockpileCount": stockpile_count,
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


def quiet_samples(start, *, windows=3, quiet=True):
    samples = [dict(start)]
    tick = start["Tick"]
    clk = start["Clock"]
    total = windows if quiet else 40
    for idx in range(total):
        tick += 64
        if quiet:
            clk += 64
        else:
            clk += 64 if idx % 2 == 0 else 0
        samples.append({**start, "Tick": tick, "Clock": clk})
    return samples


def fallback_placement(role, point, request_tick, start_clock=None, end_clock=None,
                       building=None, seat=1, *, gold=10000, wood=35, stone=0, stockpile_count=1):
    s_clk = request_tick if start_clock is None else start_clock
    e_clk = request_tick + 12 if end_clock is None else end_clock
    after_count = stockpile_count + (1 if building is not None else 0)
    return {
        "Role": role,
        "Name": "stockpile",
        "Seat": seat,
        "ExpectedType": 10,
        "Requested": point,
        "RequestTick": request_tick,
        "Submitted": True,
        "Pad": {"Blocked": 0, "Elevation": 8},
        "TroopsWithin12": [],
        "Before": stock(gold=gold, wood=wood, stone=stone, clock=s_clk, tick=request_tick,
                        got_market=True, stockpile_count=stockpile_count),
        "After": stock(gold=gold, wood=wood, stone=stone, clock=e_clk, tick=request_tick + 12,
                       got_market=True, stockpile_count=after_count),
        "Observed": [building] if building else [],
        "Building": building,
        "Footprint": [[building["X"], building["Y"]]] if building else None,
    }


def supply_record(*, target_stone=30, min_wood=30, market_required=True, market_placed=True,
                  funded_stone=True, funded_wood=True, funded=True, quiet=True,
                  before=None, after_market=None, after_clear=None, after_initial_stone=None,
                  after_full_clear=None, before_adj=None, before_quiet=None, after=None,
                  unused_sells=0, wood_sells=2, stone_buys=6, wood_buys=0,
                  clear_wood_sells=None, initial_stone_buys=None, post_clear_stone_buys=0,
                  fallback_wood_sells=0, fallback_wood_stone_buys=0, post_stockpile_stone_buys=0,
                  quiet_sample_list=None, failure_reason=None, **extra):
    clear_wood = wood_sells - fallback_wood_sells if clear_wood_sells is None else clear_wood_sells
    init_stone = (
        stone_buys - post_clear_stone_buys - fallback_wood_stone_buys - post_stockpile_stone_buys
        if initial_stone_buys is None
        else initial_stone_buys
    )
    before = before if before is not None else stock(gold=10000, wood=55, stone=0, clock=250, tick=250, got_market=False)
    after_market = after_market if after_market is not None else stock(gold=10000, wood=50, stone=0, clock=274, tick=274, got_market=True)
    after_clear = after_clear if after_clear is not None else stock(gold=10000, wood=35, stone=0, clock=298, tick=298, got_market=True)
    before_quiet = before_quiet if before_quiet is not None else stock(gold=10200, wood=35, stone=30, clock=370, tick=370, got_market=True)
    has_wait = (market_required is True and market_placed is True)
    if after_initial_stone is None:
        if not has_wait:
            after_initial_stone = dict(after_clear)
        elif (fallback_wood_sells == 0 and fallback_wood_stone_buys == 0
              and post_stockpile_stone_buys == 0 and wood_buys == 0
              and not extra.get("UsedFullWoodClearFallback")
              and not extra.get("UsedAdjacentStockpileFallback")):
            after_initial_stone = dict(before_quiet)
        else:
            ais_tick = after_clear["Tick"] + init_stone * 12
            ais_clk = after_clear["Clock"] + init_stone * 12
            ais_wood = 0 if (extra.get("UsedAdjacentStockpileFallback") and not extra.get("UsedFullWoodClearFallback")) else after_clear["Wood"]
            after_initial_stone = {**after_clear, "Wood": ais_wood, "Clock": ais_clk, "Tick": ais_tick}
    if before_adj is None:
        if not has_wait:
            before_adj = dict(after_initial_stone)
        elif (fallback_wood_sells == 0 and fallback_wood_stone_buys == 0
              and not extra.get("UsedFullWoodClearFallback")):
            before_adj = dict(after_initial_stone)
        elif (after_full_clear is not None and fallback_wood_stone_buys == 0):
            before_adj = dict(after_full_clear)
        elif (not extra.get("UsedAdjacentStockpileFallback")
              and post_stockpile_stone_buys == 0 and wood_buys == 0):
            before_adj = dict(before_quiet)
        else:
            ba_tick = after_initial_stone["Tick"] + (fallback_wood_sells + fallback_wood_stone_buys) * 12
            ba_clk = after_initial_stone["Clock"] + (fallback_wood_sells + fallback_wood_stone_buys) * 12
            ba_base = after_full_clear if after_full_clear is not None else after_initial_stone
            ba_stone = before_quiet["Stone"] if not extra.get("UsedAdjacentStockpileFallback") else min(ba_base["Stone"], target_stone - 1)
            ba_wood = before_quiet["Wood"] if wood_buys == 0 else ba_base["Wood"]
            before_adj = {**ba_base, "Stone": ba_stone, "Wood": ba_wood, "Clock": ba_clk, "Tick": ba_tick}
    if quiet_sample_list is None:
        if has_wait:
            samples = quiet_samples(before_quiet, windows=3, quiet=bool(quiet))
        else:
            samples = []
    else:
        samples = quiet_sample_list
    if after is None:
        after = dict(samples[-1]) if samples else dict(before_quiet)
    rec = {
        "TargetStone": target_stone,
        "MinWood": min_wood,
        "MarketRequired": market_required,
        "MarketPlaced": market_placed,
        "UsedFullWoodClearFallback": False,
        "UsedAdjacentStockpileFallback": False,
        "AdjacentStockpilePlaced": False,
        "FundedStone": funded_stone,
        "FundedWood": funded_wood,
        "Funded": funded,
        "QuietAfterSupply": quiet,
        "UnusedSellOrders": unused_sells,
        "WoodSellOrders": wood_sells,
        "StoneBuyOrders": stone_buys,
        "WoodBuyOrders": wood_buys,
        "ClearWoodSellOrders": clear_wood,
        "InitialStoneBuyOrders": init_stone,
        "PostClearStoneBuyOrders": post_clear_stone_buys,
        "FallbackWoodSellOrders": fallback_wood_sells,
        "FallbackWoodStoneBuyOrders": fallback_wood_stone_buys,
        "PostStockpileStoneBuyOrders": post_stockpile_stone_buys,
        "ClearedGoods": {"Wood": wood_sells * 5} if wood_sells else {},
        "Before": before,
        "AfterMarket": after_market,
        "AfterClear": after_clear,
        "AfterInitialStoneBuys": after_initial_stone,
        "AfterFullWoodClear": after_full_clear,
        "BeforeAdjacentStockpile": before_adj,
        "BeforeQuietWait": before_quiet,
        "After": after,
        "QuietSamples": samples,
        "FailureReason": failure_reason,
    }
    rec.update(extra)
    return rec


def market_placement(seat, request_tick=262, clock=262, building_id=10):
    site = [328 if seat == 1 else 472, 396]
    building = {"Id": building_id, "Owner": seat, "Type": 26, "X": site[0], "Y": site[1], "Health": 200}
    return {
        "Role": "supply",
        "Name": "market",
        "Seat": seat,
        "ExpectedType": 26,
        "Requested": site,
        "RequestTick": request_tick,
        "Submitted": True,
        "Pad": {"Blocked": 0, "Elevation": 8},
        "TroopsWithin12": [],
        "IdleBefore": stock(gold=10000, wood=55, stone=0, clock=clock - 12, tick=request_tick - 12, got_market=False),
        "Before": stock(gold=10000, wood=55, stone=0, clock=clock, tick=request_tick, got_market=False),
        "After": stock(gold=10000, wood=50, stone=0, clock=clock + 12, tick=request_tick + 12, got_market=True),
        "Building": building,
        "Observed": [building],
        "Footprint": [site],
    }


def top_up_record(*, target_stone=25, funded_stone=True, funded_wood=True, funded=True, quiet=True,
                  before_stone=5, after_stone=25, start_clock=670, end_clock=None,
                  after_market_clock=None, after_initial_clock=None, after_clear_clock=None,
                  before_adj_clock=None, before_quiet_clock=None,
                  start_tick=None, end_tick=None, after_market_tick=None, after_initial_tick=None,
                  after_clear_tick=None, before_adj_tick=None, before_quiet_tick=None,
                  stone_buys=4, initial_stone_buys=None, post_clear_stone_buys=0,
                  post_stockpile_stone_buys=0, unused_sells=0, after_clear_stone=None, before_adj_stone=None,
                  quiet_sample_list=None, failure_reason=None, **extra):
    st_t = start_clock if start_tick is None else start_tick
    am_clk = start_clock if after_market_clock is None else after_market_clock
    am_t = st_t if after_market_tick is None else after_market_tick
    init_buys = (
        stone_buys - post_clear_stone_buys - post_stockpile_stone_buys
        if initial_stone_buys is None
        else initial_stone_buys
    )
    init_frames = init_buys * 12
    clear_frames = unused_sells * 12
    post_clear_frames = post_clear_stone_buys * 12
    post_frames = (post_clear_stone_buys + post_stockpile_stone_buys) * 12
    ac_t = am_t + init_frames + clear_frames if after_clear_tick is None else after_clear_tick
    ac_clk = am_clk + init_frames + clear_frames if after_clear_clock is None else after_clear_clock
    ais_t = (ac_t - clear_frames) if after_initial_tick is None else after_initial_tick
    ais_clk = (ac_clk - clear_frames) if after_initial_clock is None else after_initial_clock
    ba_t = ac_t + post_clear_frames if before_adj_tick is None else before_adj_tick
    ba_clk = ac_clk + post_clear_frames if before_adj_clock is None else before_adj_clock
    bq_t = ac_t + post_frames if before_quiet_tick is None else before_quiet_tick
    bq_clk = ac_clk + post_frames if before_quiet_clock is None else before_quiet_clock
    bq_snap = stock(gold=8900, wood=32, stone=after_stone, clock=bq_clk, tick=bq_t, got_market=True)
    has_wait = before_stone < target_stone
    if quiet_sample_list is None:
        samples = quiet_samples(bq_snap, windows=3, quiet=bool(quiet)) if has_wait else []
    else:
        samples = quiet_sample_list
    if end_tick is None and end_clock is None:
        after_snap = dict(samples[-1]) if samples else dict(bq_snap)
    else:
        et_t = (samples[-1]["Tick"] if samples else bq_t) if end_tick is None else end_tick
        et_clk = (samples[-1]["Clock"] if samples else bq_clk) if end_clock is None else end_clock
        after_snap = stock(gold=8900, wood=32, stone=after_stone, clock=et_clk, tick=et_t, got_market=True)
        if quiet_sample_list is None and samples:
            samples[-1] = dict(after_snap)
    ac_stone = after_stone if after_clear_stone is None else after_clear_stone
    ba_stone = (
        (ac_stone if extra.get("UsedAdjacentStockpileFallback") else after_stone)
        if before_adj_stone is None
        else before_adj_stone
    )
    before_snap = stock(gold=9000, wood=32, stone=before_stone, clock=start_clock, tick=st_t, got_market=True)
    am_snap = stock(gold=9000, wood=32, stone=before_stone, clock=am_clk, tick=am_t, got_market=True)
    if not has_wait:
        ais_snap = dict(before_snap)
        ac_snap = dict(before_snap)
        ba_snap = dict(before_snap)
    else:
        ac_snap = stock(gold=8900, wood=32, stone=ac_stone, clock=ac_clk, tick=ac_t, got_market=True)
        ais_snap = dict(ac_snap) if (ais_t == ac_t and ais_clk == ac_clk) else stock(
            gold=8900, wood=32, stone=ac_stone, clock=ais_clk, tick=ais_t, got_market=True,
        )
        ba_snap = dict(ac_snap) if (ba_t == ac_t and ba_clk == ac_clk) else stock(
            gold=8900, wood=32, stone=ba_stone, clock=ba_clk, tick=ba_t, got_market=True,
        )
    if "UsedAdjacentStockpileFallback" not in extra and has_wait and ba_stone < target_stone:
        extra = {**extra, "UsedAdjacentStockpileFallback": True}
    return supply_record(
        target_stone=target_stone,
        min_wood=0,
        market_required=False,
        market_placed=True,
        funded_stone=funded_stone,
        funded_wood=funded_wood,
        funded=funded,
        quiet=quiet,
        before=before_snap,
        after_market=am_snap,
        after_initial_stone=ais_snap,
        after_clear=ac_snap,
        before_adj=ba_snap,
        before_quiet=bq_snap,
        after=after_snap,
        unused_sells=unused_sells,
        wood_sells=0,
        stone_buys=stone_buys,
        wood_buys=0,
        clear_wood_sells=0,
        initial_stone_buys=init_buys,
        post_clear_stone_buys=post_clear_stone_buys,
        fallback_wood_sells=0,
        fallback_wood_stone_buys=0,
        post_stockpile_stone_buys=post_stockpile_stone_buys,
        quiet_sample_list=samples,
        failure_reason=failure_reason,
        ClearedGoods={},
        **extra,
    )


def shift_placement(p, request_tick, clock=None):
    clk = request_tick if clock is None else clock
    p["RequestTick"] = request_tick
    if p.get("IdleBefore") is not None:
        p["IdleBefore"] = {**p["IdleBefore"], "Tick": request_tick - 12, "Clock": clk - 12}
    p["Before"] = {**p["Before"], "Tick": request_tick, "Clock": clk}
    if p.get("After") is not None:
        p["After"] = {**p["After"], "Tick": request_tick + 12, "Clock": clk + 12}


def unfunded_stone_supply(*, stone=0, wood=35, funded_wood=True, quiet=True, failure_reason="native stone unfunded"):
    # Realistic unfunded stone run: 1 clear wood sell -> AfterClear (286), 2 initial stone buys ->
    # AfterInitialStoneBuys (310, wood=35, stone<30) -> full-wood-clear (2 wood sells -> AfterFullWoodClear 334,
    # 2 retry buys -> BeforeAdjacentStockpile 358) -> UsedAdjacentStockpileFallback (0 eligible pads) ->
    # wood buys (6 if wood>=30, else 2 stalled buys).
    wood_buys = 6 if wood >= 30 else 2
    bq_tick = 358 + wood_buys * 12
    bq = stock(gold=10200, wood=wood, stone=stone, clock=bq_tick, tick=bq_tick, got_market=True)
    return supply_record(
        funded=False,
        funded_stone=False,
        funded_wood=funded_wood,
        quiet=quiet,
        wood_sells=3, clear_wood_sells=1, fallback_wood_sells=2,
        stone_buys=4, initial_stone_buys=2, fallback_wood_stone_buys=2,
        wood_buys=wood_buys,
        after_clear=stock(gold=10000, wood=35, stone=0, clock=286, tick=286, got_market=True),
        after_initial_stone=stock(gold=10000, wood=35, stone=stone, clock=310, tick=310, got_market=True),
        after_full_clear=stock(gold=10000, wood=0, stone=stone, clock=334, tick=334, got_market=True),
        before_adj=stock(gold=10000, wood=0, stone=stone, clock=358, tick=358, got_market=True),
        before_quiet=bq,
        UsedFullWoodClearFallback=True,
        UsedAdjacentStockpileFallback=True,
        AdjacentStockpilePlaced=False,
        failure_reason=failure_reason,
    )


def gated_placement(base, code, reason, *, before=None):
    return {
        **base,
        "Submitted": False,
        "GateCode": code,
        "GateReason": reason,
        "RequestTick": 0,
        "IdleBefore": None,
        "Before": dict(before) if before is not None else base.get("Before"),
        "After": None,
        "Building": None,
        "Observed": [],
        "Footprint": None,
    }


def placement(seat, role, kind, site, cost, building_id, request_tick=300, clock=None, health=300):
    clk = request_tick if clock is None else clock
    before = stock(gold=100, wood=50, stone=40, clock=clk, tick=request_tick, got_market=True)
    after = {**before, "Clock": clk + 12, "Tick": request_tick + 12}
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
            "IdleBefore": {**before, "Clock": clk - 12, "Tick": request_tick - 12}, "Before": before, "After": after,
            "Building": building, "Observed": [building], "Footprint": footprint}


class Observations(unittest.TestCase):
    def test_equal_debit_and_stable_clock(self):
        control = placement(2, "near-hovel", "hovel", [340, 410], 6, 1)
        forward = placement(2, "forward-hovel", "hovel", [400, 409], 6, 2)
        self.assertEqual(assess(control, forward), "accepted at matched debit")
        failed = {**forward, "Building": None, "Observed": [], "Footprint": None,
                  "After": {**forward["Before"], "Clock": 312, "Tick": 312}}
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
        route = {"Completed": True, "Serial": 5, "Samples": [[40, 400, 432], [56, 370, 430], [64, 344, 429]]}
        self.assertTrue(observed_route(route, orchard, granary))
        self.assertFalse(observed_route({**route, "Samples": list(reversed(route["Samples"]))}, orchard, granary))
        self.assertFalse(observed_route({**route, "Samples": [[40, 400, 432], [56, 397, 432], [64, 344, 429]]},
                                        orchard, granary))
        self.assertFalse(observed_route({**route, "Serial": 0}, orchard, granary))
        self.assertFalse(observed_route({**route, "Samples": [[-24, 400, 432], [200, 370, 430], [304, 344, 429]]},
                                        orchard, granary))
        # Non-8-frame cadence or off-phase samples relative to trace_start_tick must fail.
        self.assertFalse(observed_route({**route, "Samples": [[40, 400, 432], [41, 370, 430], [42, 344, 429]]},
                                        orchard, granary))
        self.assertFalse(observed_route({**route, "Samples": [[40, 400, 432], [52, 370, 430], [60, 344, 429]]},
                                        orchard, granary))
        self.assertTrue(observed_route(route, orchard, granary, trace_start_tick=32, end_tick=64))
        self.assertFalse(observed_route(route, orchard, granary, trace_start_tick=31, end_tick=64))
        self.assertFalse(observed_route(route, orchard, granary, min_tick=41))
        self.assertTrue(observed_route(route, orchard, granary, min_tick=40, end_tick=64))
        self.assertFalse(observed_route(route, orchard, granary, min_tick=40, end_tick=63))
        over_budget = {"Completed": True, "Serial": 5, "Samples": [[40, 400, 432], [4040, 370, 430], [8040, 344, 429]]}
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
                market_placement(seat, request_tick=262, clock=262, building_id=10),
                placement(seat, "near-hovel", "hovel", [340 if seat == 1 else 460, 415], 6, 1,
                          request_tick=624, clock=624),
                placement(seat, "near-tower", "tower", [340 if seat == 1 else 460, 380], 10, 2,
                          request_tick=654, clock=654),
                placement(seat, "forward-hovel", "hovel", [400, 409], 6, 3,
                          request_tick=684, clock=684),
                placement(seat, "forward-tower", "tower", [400, 389], 10, 4,
                          request_tick=714, clock=714),
                {"Role": "route-granary", "Name": "granary", "Seat": seat, "ExpectedType": 19,
                 "Requested": [340 if seat == 1 else 460, 429], "Submitted": True, "RequestTick": 744,
                 "Pad": {"Blocked": 0, "Elevation": 8}, "TroopsWithin12": [],
                 "IdleBefore": stock(gold=100, wood=40, stone=20, clock=732, tick=732),
                 "Before": stock(gold=100, wood=40, stone=20, clock=744, tick=744),
                 "After": stock(gold=100, wood=35, stone=20, clock=756, tick=756),
                 "Building": {"Id": 6, "Owner": seat, "Type": 19, "X": 340 if seat == 1 else 460, "Y": 429, "Health": 200},
                 "Observed": [{"Id": 6, "Owner": seat, "Type": 19, "X": 340 if seat == 1 else 460, "Y": 429, "Health": 200}],
                 "Footprint": [[340 if seat == 1 else 460, 429]]},
                {"Role": "route-orchard", "Name": "orchard", "Seat": seat, "ExpectedType": 32,
                 "Requested": [400, 432], "Submitted": True, "RequestTick": 774,
                 "Pad": {"Blocked": 0, "Elevation": 8}, "TroopsWithin12": [],
                 "IdleBefore": stock(gold=100, wood=35, stone=20, clock=762, tick=762),
                 "Before": stock(gold=100, wood=35, stone=20, clock=774, tick=774),
                 "After": stock(gold=100, wood=30, stone=20, clock=786, tick=786),
                 "Building": {"Id": 5, "Owner": seat, "Type": 32, "X": 400, "Y": 432, "Health": 200},
                 "Observed": [{"Id": 5, "Owner": seat, "Type": 32, "X": 400, "Y": 432, "Health": 200}],
                 "Footprint": [[400, 432]]},
            ]
            shared = {"actingSeat": seat, "finalTick": 1500, "clock": 1501}
            supply = supply_record()
            all_buildings = [p["Building"] for p in orders]
            save_json(actor / f"seat-{seat}.json", {**shared, "seed": 615, "width": 800,
                      "seat": seat, "playerID": seat, "quietStock": True, "supply": supply,
                      "placements": orders, "buildings": all_buildings,
                      "route": {"Completed": True, "Serial": 100 + seat,
                                "Samples": [[850, 400, 432],
                                            [890, 370 if seat == 1 else 430, 430],
                                            [954, 344 if seat == 1 else 456, 429]]}})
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
            self.assertEqual(row["supply"]["clockAfterMarket"], 274)
            self.assertEqual(row["supply"]["clockAfterClear"], 298)
            self.assertEqual(row["supply"]["clockBeforeQuietWait"], 370)
            self.assertEqual(row["supply"]["clockAfter"], 562)
            self.assertEqual(row["supply"]["tickBefore"], 250)
            self.assertEqual(row["supply"]["tickAfterMarket"], 274)
            self.assertEqual(row["supply"]["tickAfterClear"], 298)
            self.assertEqual(row["supply"]["tickBeforeQuietWait"], 370)
            self.assertEqual(row["supply"]["tickAfter"], 562)
            self.assertEqual(row["supply"]["quietWindows"], 3)
            self.assertEqual(row["supply"]["stoneBefore"], 0)
            self.assertEqual(row["supply"]["stoneAfter"], 30)
            tower = row["controls"]["tower"]
            self.assertTrue(tower["passed"])
            self.assertTrue(tower["ownerMatchesSeat"])
            self.assertTrue(tower["replicaMatched"])
            self.assertEqual(tower["requested"], [340 if row["seat"] == 1 else 460, 380])
            self.assertEqual(tower["requestTick"], 654)
            self.assertEqual(tower["idleClockBefore"], 642)
            self.assertEqual(tower["clockBefore"], 654)
            self.assertEqual(tower["clockAfter"], 666)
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
            self.assertEqual(fwd_tower["requestTick"], 714)
            self.assertEqual(fwd_tower["clockBefore"], 714)
            self.assertEqual(fwd_tower["clockAfter"], 726)
            self.assertEqual(fwd_tower["stoneDebit"], 10)

    def test_forward_tower_must_not_be_submitted_when_near_tower_control_failed(self):
        path = self.folder / "acting-2/local-2/seat-2.json"
        replica_path = self.folder / "acting-2/local-1/replica.json"
        payload = read_json(path)
        near_tower = next(p for p in payload["placements"] if p["Role"] == "near-tower")
        near_tower["After"] = {
            **near_tower["Before"],
            "Clock": near_tower["Before"]["Clock"] + 12,
            "Tick": near_tower["Before"]["Tick"] + 12,
        }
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
        payload["supply"] = unfunded_stone_supply(stone=0, wood=35, funded_wood=True)
        for p in payload["placements"]:
            if p["Role"] in ("near-hovel", "forward-hovel", "route-granary", "route-orchard"):
                shift_placement(p, p["RequestTick"] + 64)
        payload["route"]["Samples"] = [[s[0] + 64, s[1], s[2]] for s in payload["route"]["Samples"]]
        near_tower = next(p for p in payload["placements"] if p["Role"] == "near-tower")
        near_tower["Submitted"] = False
        near_tower["GateCode"] = "supply_unfunded"
        near_tower["GateReason"] = "insufficient native stone after supply"
        near_tower["Before"] = {**near_tower["Before"], "Stone": 0, "Tick": 718, "Clock": 718}
        near_tower["After"] = None
        near_tower["IdleBefore"] = None
        near_tower["Building"] = None
        near_tower["Observed"] = []
        near_tower["Footprint"] = None
        fwd_tower = next(p for p in payload["placements"] if p["Role"] == "forward-tower")
        fwd_tower["Submitted"] = False
        fwd_tower["GateCode"] = "control_failed"
        fwd_tower["GateReason"] = "near-home control did not pass: placement was not submitted"
        fwd_tower["Before"] = {**fwd_tower["Before"], "Stone": 0, "Tick": 778, "Clock": 778}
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
        self.assertEqual(seat2["forwardDetails"]["tower"]["gateCode"], "control_failed")
        self.assertIn("near-home control", seat2["forwardDetails"]["tower"]["gateReason"])

    def test_forward_tower_requires_submitted_forward_hovel(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        payload = read_json(path)
        fwd_hovel = next(p for p in payload["placements"] if p["Role"] == "forward-hovel")
        fwd_hovel["Submitted"] = False
        fwd_hovel["GateCode"] = "control_failed"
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
                shift_placement(p, 734, clock=654)
            elif p["Role"] == "forward-tower":
                shift_placement(p, 714, clock=714)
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
        near_tower["After"] = {
            **near_tower["Before"],
            "Clock": near_tower["Before"]["Clock"] + 12,
            "Tick": near_tower["Before"]["Tick"] + 12,
        }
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
        payload["supply"] = unfunded_stone_supply(stone=20, wood=35, funded_wood=True)
        for p in payload["placements"]:
            if p["Role"] != "supply":
                shift_placement(p, p["RequestTick"] + 64)
        payload["route"]["Samples"] = [[s[0] + 64, s[1], s[2]] for s in payload["route"]["Samples"]]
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
        replica_path = self.folder / "acting-1/local-2/replica.json"
        replica = read_json(replica_path)
        replica["buildings"] = [b for b in replica["buildings"] if b["Type"] != 26]
        save_json(replica_path, replica)
        with self.assertRaisesRegex(ValueError, "supply missing on the other replica"):
            read_results(self.folder)

    def test_forward_hovel_must_precede_forward_tower_when_both_submitted(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        payload = read_json(path)
        for p in payload["placements"]:
            if p["Role"] == "forward-hovel":
                shift_placement(p, 734, clock=684)
            elif p["Role"] == "forward-tower":
                shift_placement(p, 714, clock=714)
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
            "Before": {**original["supply"]["Before"], "Clock": 620},
            "After": {**original["supply"]["After"], "Clock": 600},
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
        # with real non-overlapping top-up (670..920) and shifted forward/route windows.
        for p in base["placements"]:
            if p["Role"] == "near-tower":
                p["IdleBefore"]["Stone"] = 30
                p["Before"]["Stone"] = 30
                p["After"]["Stone"] = 5
            elif p["Role"] == "forward-hovel":
                shift_placement(p, 944)
            elif p["Role"] == "forward-tower":
                shift_placement(p, 974)
                p["IdleBefore"]["Stone"] = 25
                p["Before"]["Stone"] = 25
                p["After"]["Stone"] = 0
            elif p["Role"] == "route-granary":
                shift_placement(p, 1004)
            elif p["Role"] == "route-orchard":
                shift_placement(p, 1034)
        base["route"]["Samples"] = [[1110, 400, 432], [1150, 370, 430], [1214, 344, 429]]

        # Shortage without any top-up record must be rejected.
        save_json(path, base)
        with self.assertRaisesRegex(ValueError, "requires a recorded stone top-up"):
            read_results(self.folder)

        # Claimed funded top-up with zero stone remaining must be rejected.
        zero_stone_topup = {
            **base,
            "towerTopUp": top_up_record(after_stone=0),
        }
        save_json(path, zero_stone_topup)
        with self.assertRaisesRegex(ValueError, "top-up"):
            read_results(self.folder)

        # Equal clocks / no stone gained must be rejected.
        equal_clock_topup = {
            **base,
            "towerTopUp": top_up_record(
                start_clock=670, after_market_clock=670, after_clear_clock=670, before_quiet_clock=670, end_clock=670,
                start_tick=670, after_market_tick=670, after_clear_tick=718, before_quiet_tick=718, end_tick=910,
            ),
        }
        save_json(path, equal_clock_topup)
        with self.assertRaisesRegex(ValueError, "top-up|quiet"):
            read_results(self.folder)

        no_gain_topup = {
            **base,
            "towerTopUp": top_up_record(before_stone=25, after_stone=25, stone_buys=0),
        }
        save_json(path, no_gain_topup)
        with self.assertRaisesRegex(ValueError, "top-up"):
            read_results(self.folder)

        # Late top-up completing after forward hovel or forward tower starts must be rejected.
        overlapping_hovel_topup = {
            **base,
            "towerTopUp": top_up_record(start_clock=700, start_tick=700),
        }
        save_json(path, overlapping_hovel_topup)
        with self.assertRaisesRegex(ValueError, "Stone top-up must precede forward hovel"):
            read_results(self.folder)

        late_topup = {
            **base,
            "towerTopUp": top_up_record(start_clock=750, start_tick=750),
        }
        save_json(path, late_topup)
        with self.assertRaisesRegex(ValueError, "top-up|precede"):
            read_results(self.folder)

        # Real funded top-up transition preceding forward-hovel must pass and preserve all 5 stage clocks/ticks in result.json.
        valid_topup = {
            **base,
            "towerTopUp": top_up_record(),
        }
        save_json(path, valid_topup)
        result = read_results(self.folder)
        self.assertEqual(result[0]["forward"]["tower"], "accepted at matched debit")
        self.assertEqual(result[0]["towerTopUp"]["clockBefore"], 670)
        self.assertEqual(result[0]["towerTopUp"]["clockAfterMarket"], 670)
        self.assertEqual(result[0]["towerTopUp"]["clockAfterClear"], 718)
        self.assertEqual(result[0]["towerTopUp"]["clockBeforeQuietWait"], 718)
        self.assertEqual(result[0]["towerTopUp"]["clockAfter"], 910)
        self.assertEqual(result[0]["towerTopUp"]["tickBefore"], 670)
        self.assertEqual(result[0]["towerTopUp"]["tickAfterClear"], 718)
        self.assertEqual(result[0]["towerTopUp"]["tickBeforeQuietWait"], 718)
        self.assertEqual(result[0]["towerTopUp"]["tickAfter"], 910)
        self.assertEqual(result[0]["towerTopUp"]["quietWindows"], 3)
        self.assertEqual(result[0]["towerTopUp"]["stoneBefore"], 5)
        self.assertEqual(result[0]["towerTopUp"]["stoneAfter"], 25)

        # Failed non-quiet top-up (2 initial buys -> AfterClear 694 -> 2 post-clear buys -> 718 + 40*64=2560 frames -> 3278) is preserved.
        failed_topup = read_json(path)
        failed_topup["quietStock"] = False
        failed_topup["finalTick"] = 3400
        failed_topup["clock"] = 3401
        failed_topup["towerTopUp"] = top_up_record(
            funded_stone=False,
            funded=False,
            quiet=False,
            after_stone=5,
            after_clear_stone=5,
            stone_buys=4,
            initial_stone_buys=2,
            post_clear_stone_buys=2,
            failure_reason="stocks did not stabilize after stone top-up",
        )
        new_placements = []
        for p in failed_topup["placements"]:
            if p["Role"] in ("route-granary", "route-orchard"):
                continue
            if p["Role"] in ("forward-hovel", "forward-tower"):
                p = gated_placement(
                    p, "unstable_stock", "stocks did not stabilize before " + p["Role"],
                    before=failed_topup["towerTopUp"]["After"],
                )
            new_placements.append(p)
        failed_topup["placements"] = new_placements
        failed_topup["route"] = None
        remaining = [p["Building"] for p in failed_topup["placements"] if p.get("Building")]
        failed_topup["buildings"] = remaining
        save_json(path, failed_topup)
        replica = read_json(replica_path)
        replica["finalTick"] = 3400
        replica["clock"] = 3401
        replica["buildings"] = remaining
        save_json(replica_path, replica)
        inconclusive = read_results(self.folder)
        self.assertTrue(inconclusive[0]["forward"]["tower"].startswith("inconclusive:"))
        self.assertIn("towerTopUp", inconclusive[0])
        self.assertFalse(inconclusive[0]["towerTopUp"]["funded"])
        self.assertEqual(inconclusive[0]["towerTopUp"]["clockBefore"], 670)
        self.assertEqual(inconclusive[0]["towerTopUp"]["clockAfterMarket"], 670)
        self.assertEqual(inconclusive[0]["towerTopUp"]["clockAfterClear"], 694)
        self.assertEqual(inconclusive[0]["towerTopUp"]["clockBeforeQuietWait"], 718)
        self.assertEqual(inconclusive[0]["towerTopUp"]["tickAfter"], 3278)
        self.assertEqual(inconclusive[0]["towerTopUp"]["quietWindows"], 40)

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
        fwd_tower["After"] = {
            **fwd_tower["Before"],
            "Clock": fwd_tower["Before"]["Clock"] - 5,
            "Tick": fwd_tower["Before"]["Tick"] + 12,
        }
        save_json(path, backwards_clock)
        with self.assertRaisesRegex(ValueError, "out-of-order"):
            read_results(self.folder)

        # Genuine incomplete window (monotonic valid clocks, < 6 clocks elapsed) stays inconclusive.
        short_window = read_json(path)
        fwd_tower = next(p for p in short_window["placements"] if p["Role"] == "forward-tower")
        fwd_tower["After"] = {
            **fwd_tower["Before"],
            "Clock": fwd_tower["Before"]["Clock"] + 3,
            "Tick": fwd_tower["Before"]["Tick"] + 12,
        }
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

        # Failed supply record with gated measured orders still cannot exceed pair end clock.
        failed_supply = read_json(path)
        market_p = next(p for p in original["placements"] if p["Role"] == "supply")
        failed_supply["placements"] = [
            market_p,
            *[
                gated_placement(p, "supply_unfunded", "native supply was not funded")
                for p in original["placements"]
                if p["Role"] in native_fixture.MEASURED_ROLES
            ],
        ]
        failed_supply["buildings"] = [market_p["Building"]]
        failed_supply["route"] = None
        failed_supply["supply"] = unfunded_stone_supply(
            stone=0, wood=0, funded_wood=False, failure_reason="native stone remained at 0",
        )
        failed_samples = list(failed_supply["supply"]["QuietSamples"])
        failed_supply["supply"]["After"] = {**failed_samples[-1], "Clock": 2000}
        save_json(path, failed_supply)
        save_json(replica_path, {**original_replica, "buildings": [market_p["Building"]]})
        with self.assertRaisesRegex(ValueError, "Supply completion must precede pair end"):
            read_results(self.folder)

        # Bounded failed supply with gated measured orders yields clean inconclusive verdicts.
        failed_supply["supply"]["After"] = dict(failed_samples[-1])
        save_json(path, failed_supply)
        inconclusive = read_results(self.folder)
        self.assertTrue(inconclusive[0]["forward"]["hovel"].startswith("inconclusive:"))
        self.assertTrue(inconclusive[0]["forward"]["tower"].startswith("inconclusive:"))

    def test_near_tower_overlapping_forward_hovel_is_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        payload = read_json(path)
        for p in payload["placements"]:
            if p["Role"] == "near-tower":
                shift_placement(p, 689)
        save_json(path, payload)
        with self.assertRaisesRegex(ValueError, "Near-home tower control must precede forward hovel"):
            read_results(self.folder)

    def test_unsuccessful_stockpile_fallback_attempts_are_preserved_and_reconciled(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        payload = read_json(path)
        replica = read_json(replica_path)
        stockpile_b = {"Id": 88, "Owner": 1, "Type": 10, "X": 355, "Y": 398, "Health": 200}
        # AfterClear at 298 (wood=0) + 2 initial stone buys (24 frames -> AfterInitialStoneBuys 322),
        # 2 fallback attempts (322..334 failed, 334..346 placed),
        # 4 post-stockpile stone buys (346..394) + 6 wood buys (394..466 -> 598), shift measured orders +64.
        for p in payload["placements"]:
            if p["Role"] != "supply":
                shift_placement(p, p["RequestTick"] + 64)
        payload["route"]["Samples"] = [[s[0] + 64, s[1], s[2]] for s in payload["route"]["Samples"]]
        fb_ais = stock(gold=10000, wood=0, stone=0, clock=322, tick=322, got_market=True)
        fb_bq = stock(gold=10200, wood=30, stone=30, clock=466, tick=466, got_market=True, stockpile_count=2)
        payload["supply"] = supply_record(
            stone_buys=6,
            initial_stone_buys=2,
            post_stockpile_stone_buys=4,
            wood_buys=6,
            after_clear=stock(gold=10000, wood=0, stone=0, clock=298, tick=298, got_market=True),
            after_initial_stone=fb_ais,
            before_quiet=fb_bq,
            UsedAdjacentStockpileFallback=True,
            AdjacentStockpilePlaced=True,
        )
        failed_attempt = fallback_placement("supply-stockpile", [352, 398], 322, 322, 334, None, gold=10000, wood=0, stone=0)
        succeeded_attempt = fallback_placement("supply-stockpile-2", [355, 398], 334, 334, 346, stockpile_b, gold=10000, wood=0, stone=0)
        payload["placements"] = [payload["placements"][0], failed_attempt, succeeded_attempt, *payload["placements"][1:]]
        payload["buildings"] = [stockpile_b, *payload["buildings"]]
        replica["buildings"] = [stockpile_b, *replica["buildings"]]
        save_json(path, payload)
        save_json(replica_path, replica)
        fb_res = read_results(self.folder)
        self.assertEqual(fb_res[0]["forward"]["tower"], "accepted at matched debit")
        self.assertTrue(fb_res[0]["supply"]["usedAdjacentStockpileFallback"])
        self.assertTrue(fb_res[0]["supply"]["adjacentStockpilePlaced"])
        self.assertEqual(fb_res[0]["supply"]["initialStoneBuyOrders"], 2)
        self.assertEqual(fb_res[0]["supply"]["postStockpileStoneBuyOrders"], 4)

        # Unexpected structure observed on the unsuccessful stockpile attempt must reconcile with replica.
        payload["placements"][1]["Observed"] = [{"Id": 89, "Owner": 1, "Type": 10, "X": 352, "Y": 398, "Health": 200}]
        save_json(path, payload)
        with self.assertRaisesRegex(ValueError, "missing on the other replica"):
            read_results(self.folder)

    def test_replica_clock_tolerance_and_route_sample_window_bounds(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"

        # 1-clock difference on identical finalTick is within declared native loopback tolerance.
        replica = read_json(replica_path)
        replica["clock"] = 1500
        save_json(replica_path, replica)
        self.assertEqual(read_results(self.folder)[0]["forward"]["tower"], "accepted at matched debit")

        # 2-clock difference exceeds tolerance and must be rejected.
        replica["clock"] = 1499
        save_json(replica_path, replica)
        with self.assertRaisesRegex(ValueError, "different clocks"):
            read_results(self.folder)

        # Restore matching clocks and verify route samples before route buildings fail workerRoute.
        replica["clock"] = 1501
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
        fwd_tower["After"] = {
            **fwd_tower["Before"],
            "Clock": fwd_tower["Before"]["Clock"] + 12,
            "Tick": fwd_tower["Before"]["Tick"] + 12,
        }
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
        fwd_tower["After"] = {
            **fwd_tower["Before"],
            "Clock": fwd_tower["Before"]["Clock"] + 12,
            "Tick": fwd_tower["Before"]["Tick"] + 12,
        }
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
        fb_supply = supply_record(
            stone_buys=6,
            initial_stone_buys=2,
            post_stockpile_stone_buys=4,
            before_quiet=stock(gold=10200, wood=35, stone=30, clock=394, tick=394, got_market=True),
            UsedAdjacentStockpileFallback=True,
            AdjacentStockpilePlaced=True,
        )

        # Two fallback submissions at the same tick 322 with overlapping clocks 322-331 and 327-336 must fail.
        overlapping = read_json(path)
        overlapping["supply"] = dict(fb_supply)
        overlapping["placements"] = [
            original["placements"][0],
            fallback_placement("supply-stockpile", [352, 398], 322, 322, 331, None),
            fallback_placement("supply-stockpile-2", [355, 398], 322, 327, 336, stockpile_b),
            *original["placements"][1:],
        ]
        overlapping["buildings"] = [stockpile_b, *original["buildings"]]
        save_json(path, overlapping)
        save_json(replica_path, {**original_replica, "buildings": overlapping["buildings"]})
        with self.assertRaisesRegex(ValueError, "must precede|contiguous"):
            read_results(self.folder)

        # Missing Requested, Pad, TroopsWithin12, blocked Pad, unexpected IdleBefore, or off-pad Building/Footprint must fail.
        single_fb_supply = supply_record(
            stone_buys=6,
            initial_stone_buys=2,
            post_stockpile_stone_buys=4,
            before_quiet=stock(gold=10200, wood=35, stone=30, clock=382, tick=382, got_market=True),
            UsedAdjacentStockpileFallback=True,
            AdjacentStockpilePlaced=True,
        )
        for mutate, pattern in (
            (lambda fb: fb.pop("Requested"), "Requested"),
            (lambda fb: fb.pop("Pad"), "Pad"),
            (lambda fb: fb.update({"Pad": {"Blocked": 1, "Elevation": 8}}), "blocked"),
            (lambda fb: fb.pop("TroopsWithin12"), "TroopsWithin12"),
            (lambda fb: fb.update({"IdleBefore": stock(gold=10000, wood=35, stone=0, clock=310, tick=310)}), "IdleBefore"),
            (lambda fb: fb.update({"Footprint": [[370, 398]]}), "Footprint"),
            (lambda fb: fb.update({"Observed": []}), "Observed"),
        ):
            payload = read_json(path)
            payload["supply"] = dict(single_fb_supply)
            fb = fallback_placement("supply-stockpile", [355, 398], 322, 322, 334, stockpile_b)
            mutate(fb)
            payload["placements"] = [original["placements"][0], fb, *original["placements"][1:]]
            payload["buildings"] = [stockpile_b, *original["buildings"]]
            save_json(path, payload)
            save_json(replica_path, {**original_replica, "buildings": payload["buildings"]})
            with self.assertRaisesRegex(ValueError, pattern):
                read_results(self.folder)

    def test_failed_top_up_overlapping_route_and_unbounded_top_up_stage_clocks_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original_replica = read_json(replica_path)

        # With both forward orders gated, a failed top-up (670..910) overlapping route-granary (732..756) must fail.
        overlapping = read_json(path)
        for p in overlapping["placements"]:
            if p["Role"] == "near-tower":
                p["IdleBefore"]["Stone"] = 30
                p["Before"]["Stone"] = 30
                p["After"]["Stone"] = 5
            elif p["Role"] in ("forward-hovel", "forward-tower"):
                p.update(gated_placement(p, "insufficient_resources", "stone top-up did not fund comparison"))
        overlapping["towerTopUp"] = top_up_record(
            funded_stone=False, funded=False, quiet=True, after_stone=5, after_clear_stone=5,
            stone_buys=4, initial_stone_buys=2, post_clear_stone_buys=2,
            failure_reason="native stone top-up remained at 5",
        )
        remaining = [p["Building"] for p in overlapping["placements"] if p.get("Building")]
        overlapping["buildings"] = remaining
        save_json(path, overlapping)
        save_json(replica_path, {**original_replica, "buildings": remaining})
        with self.assertRaisesRegex(ValueError, "Stone top-up must precede route granary"):
            read_results(self.folder)

        # Shift route orders after the top-up (1004 / 1034) and verify unbounded AfterClear.Clock (10000) fails.
        for p in overlapping["placements"]:
            if p["Role"] == "route-granary":
                shift_placement(p, 1004)
            elif p["Role"] == "route-orchard":
                shift_placement(p, 1034)
        overlapping["route"]["Samples"] = [[1110, 400, 432], [1150, 370, 430], [1214, 344, 429]]
        overlapping["towerTopUp"]["AfterInitialStoneBuys"] = stock(gold=8900, wood=32, stone=5, clock=10000, tick=694, got_market=True)
        overlapping["towerTopUp"]["AfterClear"] = stock(gold=8900, wood=32, stone=5, clock=10000, tick=694, got_market=True)
        save_json(path, overlapping)
        with self.assertRaisesRegex(ValueError, "AfterClear must precede"):
            read_results(self.folder)

        # Valid bounded AfterMarket, AfterClear, and BeforeQuietWait on failed top-up preceding route-granary must pass.
        overlapping["towerTopUp"]["AfterInitialStoneBuys"] = stock(gold=8900, wood=32, stone=5, clock=694, tick=694, got_market=True)
        overlapping["towerTopUp"]["AfterClear"] = stock(gold=8900, wood=32, stone=5, clock=694, tick=694, got_market=True)
        save_json(path, overlapping)
        result = read_results(self.folder)
        self.assertTrue(result[0]["workerRoute"])
        self.assertFalse(result[0]["towerTopUp"]["funded"])
        self.assertEqual(result[0]["towerTopUp"]["clockAfterMarket"], 670)
        self.assertEqual(result[0]["towerTopUp"]["clockAfterClear"], 694)
        self.assertEqual(result[0]["towerTopUp"]["clockBeforeQuietWait"], 718)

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
        # route-orchard RequestTick=774 -> BuildTicks=12 -> trace start=786 -> valid 8-frame aligned ticks in [794, min(end, 8786)].
        payload = read_json(path)
        payload["route"]["Samples"] = [[775, 400, 432], [890, 370, 430], [954, 344, 429]]
        save_json(path, payload)
        self.assertFalse(read_results(self.folder)[0]["workerRoute"])

        payload["route"]["Samples"] = [[793, 400, 432], [890, 370, 430], [954, 344, 429]]
        save_json(path, payload)
        self.assertFalse(read_results(self.folder)[0]["workerRoute"])

        # Off-cadence samples (795, 796, 797 or 795, 803, 811 off-phase from trace_start=786) must fail.
        payload["route"]["Samples"] = [[795, 400, 432], [796, 370, 430], [797, 344, 429]]
        save_json(path, payload)
        self.assertFalse(read_results(self.folder)[0]["workerRoute"])

        payload["route"]["Samples"] = [[795, 400, 432], [803, 370, 430], [811, 344, 429]]
        save_json(path, payload)
        self.assertFalse(read_results(self.folder)[0]["workerRoute"])

        payload["route"]["Samples"] = [[794, 400, 432], [890, 370, 430], [954, 344, 429]]
        save_json(path, payload)
        self.assertTrue(read_results(self.folder)[0]["workerRoute"])

        # Extending finalTick to 10000: sample 8,550 frames after orchard request (tick 9330 > 8786) must fail.
        payload["finalTick"] = 10000
        payload["clock"] = 10001
        payload["route"]["Samples"] = [[794, 400, 432], [4826, 370, 430], [9330, 344, 429]]
        save_json(path, payload)
        replica = read_json(replica_path)
        replica["finalTick"] = 10000
        replica["clock"] = 10001
        save_json(replica_path, replica)
        self.assertFalse(read_results(self.folder)[0]["workerRoute"])

        # Sample right at budget ceiling 774 + 12 + 8000 = 8786 passes; 8794 fails.
        payload["route"]["Samples"] = [[794, 400, 432], [4826, 370, 430], [8786, 344, 429]]
        save_json(path, payload)
        self.assertTrue(read_results(self.folder)[0]["workerRoute"])

        payload["route"]["Samples"] = [[794, 400, 432], [4826, 370, 430], [8794, 344, 429]]
        save_json(path, payload)
        self.assertFalse(read_results(self.folder)[0]["workerRoute"])

    def test_frame_window_overlaps_and_incomplete_end_frame_are_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)

        # Forward hovel at tick 684 ([672..696]) and forward tower at tick 685 ([673..697]) overlap in frames.
        overlap_fwd = read_json(path)
        for p in overlap_fwd["placements"]:
            if p["Role"] == "forward-hovel":
                shift_placement(p, 684, clock=684)
            elif p["Role"] == "forward-tower":
                shift_placement(p, 685, clock=714)
        save_json(path, overlap_fwd)
        with self.assertRaisesRegex(ValueError, "frame overlap"):
            read_results(self.folder)

        # Forward tower requested 1 frame before pair end (1499 + 12 = 1511 > 1500) must be rejected.
        late_tower = read_json(path)
        late_tower["placements"] = [
            dict(p) for p in original["placements"]
            if p["Role"] not in ("route-granary", "route-orchard")
        ]
        for p in late_tower["placements"]:
            if p["Role"] == "forward-tower":
                shift_placement(p, 1499, clock=714)
        late_tower["buildings"] = [p["Building"] for p in late_tower["placements"]]
        late_tower["route"] = None
        save_json(path, late_tower)
        save_json(replica_path, {**original_replica, "buildings": late_tower["buildings"]})
        with self.assertRaisesRegex(ValueError, "frame window|exceeds pair finalTick"):
            read_results(self.folder)

        # Overlapping route building frame windows (granary 744 -> [732..756], orchard 759 -> [747..771]) must fail.
        overlap_route = {**original, "placements": [dict(p) for p in original["placements"]]}
        for p in overlap_route["placements"]:
            if p["Role"] == "route-orchard":
                shift_placement(p, 759, clock=774)
        save_json(path, overlap_route)
        save_json(replica_path, original_replica)
        with self.assertRaisesRegex(ValueError, "frame overlap"):
            read_results(self.folder)

        # Two supply fallbacks overlapping in frames (322 -> [322..334] vs 328 -> [328..340]) must fail even with disjoint clocks.
        stockpile_b = {"Id": 88, "Owner": 1, "Type": 10, "X": 355, "Y": 398, "Health": 200}
        overlap_fb = {
            **original,
            "supply": supply_record(
                stone_buys=6,
                initial_stone_buys=2,
                post_stockpile_stone_buys=4,
                before_quiet=stock(gold=10200, wood=35, stone=30, clock=394, tick=394, got_market=True),
                UsedAdjacentStockpileFallback=True,
                AdjacentStockpilePlaced=True,
            ),
            "placements": [
                original["placements"][0],
                fallback_placement("supply-stockpile", [352, 398], 322, 322, 327, None),
                fallback_placement("supply-stockpile-2", [355, 398], 328, 328, 333, stockpile_b),
                *original["placements"][1:],
            ],
        }
        overlap_fb["buildings"] = [stockpile_b, *original["buildings"]]
        save_json(path, overlap_fb)
        save_json(replica_path, {**original_replica, "buildings": overlap_fb["buildings"]})
        with self.assertRaisesRegex(ValueError, "frame overlap|contiguous|frame"):
            read_results(self.folder)

    def test_missing_supply_or_top_up_stage_snapshots_and_null_booleans_are_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        original = read_json(path)

        # Missing AfterMarket or AfterClear on supply must fail.
        for stage_key in ("AfterMarket", "AfterClear"):
            bad = read_json(path)
            bad["supply"] = {k: v for k, v in original["supply"].items() if k != stage_key}
            save_json(path, bad)
            with self.assertRaisesRegex(ValueError, f"missing required {stage_key}"):
                read_results(self.folder)

        # Explicit null boolean on supply must fail.
        for bool_key in ("MarketRequired", "MarketPlaced", "UsedAdjacentStockpileFallback", "FundedWood"):
            bad = read_json(path)
            bad["supply"] = {**original["supply"], bool_key: None}
            save_json(path, bad)
            with self.assertRaisesRegex(ValueError, "must be a boolean"):
                read_results(self.folder)

        # Funded top-up with FundedWood=None or missing AfterClear must fail.
        save_json(path, original)
        base_top = read_json(path)
        for p in base_top["placements"]:
            if p["Role"] == "near-tower":
                p["IdleBefore"]["Stone"] = 30
                p["Before"]["Stone"] = 30
                p["After"]["Stone"] = 5
            elif p["Role"] == "forward-hovel":
                shift_placement(p, 944)
            elif p["Role"] == "forward-tower":
                shift_placement(p, 974)
                p["IdleBefore"]["Stone"] = 25
                p["Before"]["Stone"] = 25
                p["After"]["Stone"] = 0
            elif p["Role"] == "route-granary":
                shift_placement(p, 1004)
            elif p["Role"] == "route-orchard":
                shift_placement(p, 1034)
        base_top["route"]["Samples"] = [[1110, 400, 432], [1150, 370, 430], [1214, 344, 429]]

        null_wood_topup = {**base_top, "towerTopUp": top_up_record(funded_wood=None)}
        save_json(path, null_wood_topup)
        with self.assertRaisesRegex(ValueError, "FundedWood must be a boolean"):
            read_results(self.folder)

        missing_clear_topup = {**base_top, "towerTopUp": top_up_record()}
        missing_clear_topup["towerTopUp"].pop("AfterClear")
        save_json(path, missing_clear_topup)
        with self.assertRaisesRegex(ValueError, "missing required AfterClear"):
            read_results(self.folder)

    def test_uncoded_withheld_rows_missing_measured_roles_and_quiet_stock_false_submissions_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)

        # Unsubmitted forward tower without structured GateCode/GateReason must be rejected.
        uncoded = read_json(path)
        for p in uncoded["placements"]:
            if p["Role"] == "forward-tower":
                p.update({
                    "Submitted": False, "GateCode": None, "GateReason": None,
                    "IdleBefore": None, "After": None, "Building": None, "Observed": [], "Footprint": None,
                })
        rem = [p["Building"] for p in uncoded["placements"] if p.get("Building")]
        uncoded["buildings"] = rem
        save_json(path, uncoded)
        save_json(replica_path, {**original_replica, "buildings": rem})
        with self.assertRaisesRegex(ValueError, "structured GateCode"):
            read_results(self.folder)

        # Submitted forward tower under quietStock=False (even with valid non-quiet top-up) must be rejected.
        submitted_unquiet = read_json(path)
        submitted_unquiet["finalTick"] = 3800
        submitted_unquiet["clock"] = 3801
        submitted_unquiet["placements"] = [dict(p) for p in original["placements"]]
        for p in submitted_unquiet["placements"]:
            if p["Role"] == "near-tower":
                p["IdleBefore"]["Stone"] = 30
                p["Before"]["Stone"] = 30
                p["After"]["Stone"] = 5
            elif p["Role"] == "forward-hovel":
                shift_placement(p, 3330)
            elif p["Role"] == "forward-tower":
                shift_placement(p, 3360)
                p["IdleBefore"]["Stone"] = 25
                p["Before"]["Stone"] = 25
                p["After"]["Stone"] = 0
            elif p["Role"] == "route-granary":
                shift_placement(p, 3390)
            elif p["Role"] == "route-orchard":
                shift_placement(p, 3420)
        submitted_unquiet["quietStock"] = False
        submitted_unquiet["towerTopUp"] = top_up_record(
            quiet=False, funded=False, funded_stone=False, after_stone=5, after_clear_stone=5,
            stone_buys=4, initial_stone_buys=2, post_clear_stone_buys=2,
        )
        submitted_unquiet["buildings"] = original["buildings"]
        save_json(path, submitted_unquiet)
        save_json(replica_path, {**original_replica, "finalTick": 3800, "clock": 3801})
        with self.assertRaisesRegex(ValueError, "cannot be submitted when quietStock is false|funded stone top-up"):
            read_results(self.folder)

        # Submitted forward-hovel under quietStock=False (with forward-tower gated) must also be rejected.
        submitted_hovel_unquiet = read_json(path)
        for p in submitted_hovel_unquiet["placements"]:
            if p["Role"] == "forward-tower":
                p.update(gated_placement(p, "unstable_stock", "stocks did not stabilize before forward-tower"))
        rem_h = [p["Building"] for p in submitted_hovel_unquiet["placements"] if p.get("Building")]
        submitted_hovel_unquiet["buildings"] = rem_h
        save_json(path, submitted_hovel_unquiet)
        save_json(replica_path, {**original_replica, "finalTick": 3800, "clock": 3801, "buildings": rem_h})
        with self.assertRaisesRegex(ValueError, "forward-hovel cannot be submitted when quietStock is false"):
            read_results(self.folder)

        # Early stock instability (quietStock=False, supply=None) omitting measured roles must be rejected.
        early_missing = {
            **original, "quietStock": False, "supply": None,
            "placements": [], "buildings": [], "route": None,
        }
        save_json(path, early_missing)
        save_json(replica_path, {**original_replica, "buildings": []})
        with self.assertRaisesRegex(ValueError, "missing required placement record"):
            read_results(self.folder)

        # Early stock instability emitting all 4 gated measured roles with GateCode=unstable_stock succeeds cleanly.
        early_valid = {
            **early_missing,
            "placements": [
                gated_placement(p, "unstable_stock", "stocks did not stabilize before supply")
                for p in original["placements"]
                if p["Role"] in native_fixture.MEASURED_ROLES
            ],
        }
        save_json(path, early_valid)
        result = read_results(self.folder)
        self.assertEqual(result[0]["forward"]["tower"], "inconclusive: stocks did not stabilize")
        self.assertEqual(result[0]["forwardDetails"]["tower"]["gateCode"], "unstable_stock")
        self.assertEqual(result[0]["controls"]["tower"]["gateCode"], "unstable_stock")

        # Live withholding from Match.Place (pad_blocked) succeeds cleanly preserving gateCode and gateReason.
        blocked_live = {
            **original,
            "placements": [
                gated_placement(p, "pad_blocked", "pad was blocked (2 blocked tiles)")
                if p["Role"] == "forward-tower" else dict(p)
                for p in original["placements"]
            ],
        }
        rem_b = [p["Building"] for p in blocked_live["placements"] if p.get("Building")]
        blocked_live["buildings"] = rem_b
        save_json(path, blocked_live)
        save_json(replica_path, {**original_replica, "buildings": rem_b})
        blocked_res = read_results(self.folder)
        self.assertEqual(blocked_res[0]["forward"]["tower"], "inconclusive: pad was blocked or resource reading was unstable")
        self.assertEqual(blocked_res[0]["forwardDetails"]["tower"]["gateCode"], "pad_blocked")
        self.assertIn("blocked", blocked_res[0]["forwardDetails"]["tower"]["gateReason"])

    def test_supply_top_up_frame_budget_and_unknown_role_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)

        # Near tower ends at frame 666, forward hovel starts at frame 666 (RequestTick 678):
        # claimed 4-buy top-up (5 -> 25 stone) in 0 frames must be rejected.
        zero_frame_top = read_json(path)
        for p in zero_frame_top["placements"]:
            if p["Role"] == "near-tower":
                p["IdleBefore"]["Stone"] = 30
                p["Before"]["Stone"] = 30
                p["After"]["Stone"] = 5
            elif p["Role"] == "forward-hovel":
                shift_placement(p, 678, clock=690)
            elif p["Role"] == "forward-tower":
                shift_placement(p, 714, clock=720)
                p["IdleBefore"]["Stone"] = 25
                p["Before"]["Stone"] = 25
                p["After"]["Stone"] = 0
        zero_frame_top["towerTopUp"] = top_up_record(
            start_clock=666, after_market_clock=666, after_clear_clock=666, before_quiet_clock=666, end_clock=678,
            start_tick=666, after_market_tick=666, after_clear_tick=666, before_quiet_tick=666, end_tick=666,
            stone_buys=4,
        )
        save_json(path, zero_frame_top)
        with self.assertRaisesRegex(ValueError, "frame|disagrees|funded stone top-up transition|conflicting"):
            read_results(self.folder)

        # Even 40 frames (666..706 < 4*12 + 192 = 240) must be rejected.
        short_frame_top = read_json(path)
        for p in short_frame_top["placements"]:
            if p["Role"] == "forward-hovel":
                shift_placement(p, 720, clock=720)
            elif p["Role"] == "forward-tower":
                shift_placement(p, 750, clock=750)
            elif p["Role"] == "route-granary":
                shift_placement(p, 780, clock=780)
            elif p["Role"] == "route-orchard":
                shift_placement(p, 810, clock=810)
        short_frame_top["towerTopUp"] = top_up_record(
            start_clock=666, after_market_clock=666, after_clear_clock=666, before_quiet_clock=666, end_clock=706,
            start_tick=666, after_market_tick=666, after_clear_tick=666, before_quiet_tick=666, end_tick=706,
            stone_buys=4,
        )
        save_json(path, short_frame_top)
        with self.assertRaisesRegex(ValueError, "frame|disagrees|conflicting|quiet"):
            read_results(self.folder)

        # Unrecognized submitted role sharing forward-tower's exact frame interval must be rejected.
        unknown_role = {**original, "placements": [
            *original["placements"],
            {
                **next(p for p in original["placements"] if p["Role"] == "forward-tower"),
                "Role": "custom-extra-order",
            },
        ]}
        save_json(path, unknown_role)
        save_json(replica_path, original_replica)
        with self.assertRaisesRegex(ValueError, "unrecognized role"):
            read_results(self.folder)

        bad_fallback_role = {**original, "placements": [
            *original["placements"],
            {
                "Role": "supply-stockpile-bogus", "Name": "stockpile", "Seat": 1, "ExpectedType": 10,
                "Requested": [355, 398], "RequestTick": 300, "Submitted": True,
                "Pad": {"Blocked": 0, "Elevation": 8}, "TroopsWithin12": [],
                "Before": stock(gold=10000, wood=35, stone=0, clock=300, tick=300),
                "After": stock(gold=10000, wood=35, stone=0, clock=312, tick=312),
                "Observed": [], "Building": None, "Footprint": None,
            },
        ]}
        save_json(path, bad_fallback_role)
        with self.assertRaisesRegex(ValueError, "unrecognized role"):
            read_results(self.folder)

    def test_ordinary_pre_order_gate_enforced_on_forward_hovel_prerequisite(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        original = read_json(path)

        # Changing submitted forward-hovel's Pad.Blocked to 1 must fail ingestion instead of letting forward-tower pass.
        blocked_hovel = read_json(path)
        fwd_hovel = next(p for p in blocked_hovel["placements"] if p["Role"] == "forward-hovel")
        fwd_hovel["Pad"]["Blocked"] = 1
        self.assertFalse(native_fixture.completed_placement_window(fwd_hovel))
        save_json(path, blocked_hovel)
        with self.assertRaisesRegex(ValueError, "pad is blocked"):
            read_results(self.folder)

        # Changing submitted forward-hovel's IdleBefore.Hops to 5 (idle drift) must fail ingestion.
        drifted_hovel = {**original, "placements": [dict(p) for p in original["placements"]]}
        fwd_hovel = next(p for p in drifted_hovel["placements"] if p["Role"] == "forward-hovel")
        fwd_hovel["IdleBefore"] = {**fwd_hovel["IdleBefore"], "Hops": 5}
        self.assertFalse(native_fixture.completed_placement_window(fwd_hovel))
        save_json(path, drifted_hovel)
        with self.assertRaisesRegex(ValueError, "unstable resources during pre-order idle window"):
            read_results(self.folder)

    def test_market_evidence_reconciled_and_already_funded_path_preserved(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)

        # Claiming MarketRequired=True & MarketPlaced=True with GotMarket=False throughout and no market order/building fails.
        no_market_evidence = read_json(path)
        no_market_evidence["placements"] = [p for p in original["placements"] if p["Role"] != "supply"]
        no_market_evidence["buildings"] = [p["Building"] for p in no_market_evidence["placements"] if p.get("Building")]
        for k in ("Before", "AfterMarket", "AfterClear", "AfterInitialStoneBuys", "BeforeAdjacentStockpile", "BeforeQuietWait", "After"):
            no_market_evidence["supply"][k] = {**no_market_evidence["supply"][k], "GotMarket": False}
        no_market_evidence["supply"]["QuietSamples"] = [
            {**s, "GotMarket": False} for s in no_market_evidence["supply"]["QuietSamples"]
        ]
        save_json(path, no_market_evidence)
        save_json(replica_path, {**original_replica, "buildings": no_market_evidence["buildings"]})
        with self.assertRaisesRegex(ValueError, "without a successful supply market order"):
            read_results(self.folder)

        # Including the supply market placement but keeping AfterMarket.GotMarket=False must also fail.
        bad_hud_market = read_json(path)
        bad_hud_market["placements"] = [dict(p) for p in original["placements"]]
        bad_hud_market["buildings"] = original["buildings"]
        bad_hud_market["supply"]["AfterMarket"]["GotMarket"] = False
        save_json(path, bad_hud_market)
        save_json(replica_path, original_replica)
        with self.assertRaisesRegex(ValueError, "disagrees with AfterMarket|GotMarket=true"):
            read_results(self.folder)

        # Already-funded start (MarketRequired=False, MarketPlaced=False, 0 trades, no market order or building) passes cleanly.
        already_funded = read_json(path)
        already_funded["placements"] = [p for p in original["placements"] if p["Role"] != "supply"]
        already_funded["buildings"] = [p["Building"] for p in already_funded["placements"] if p.get("Building")]
        snap_funded = stock(gold=10000, wood=50, stone=40, clock=250, tick=250, got_market=False)
        already_funded["supply"] = supply_record(
            market_required=False,
            market_placed=False,
            before=snap_funded,
            after_market=snap_funded,
            after_clear=snap_funded,
            before_quiet=snap_funded,
            after=snap_funded,
            unused_sells=0,
            wood_sells=0,
            stone_buys=0,
            wood_buys=0,
        )
        save_json(path, already_funded)
        save_json(replica_path, {**original_replica, "buildings": already_funded["buildings"]})
        self.assertEqual(read_results(self.folder)[0]["forward"]["tower"], "accepted at matched debit")

        # Pre-existing native market (MarketRequired=True, MarketPlaced=True, Before.GotMarket=True, market in replicas, no order) passes.
        pre_existing = read_json(path)
        pre_existing["placements"] = [p for p in original["placements"] if p["Role"] != "supply"]
        pre_existing["buildings"] = original["buildings"]  # includes Type 26 market
        pre_bq = stock(gold=10200, wood=35, stone=30, clock=346, tick=346, got_market=True)
        pre_existing["supply"] = supply_record(
            market_required=True,
            market_placed=True,
            before=stock(gold=10000, wood=55, stone=0, clock=250, tick=250, got_market=True),
            after_market=stock(gold=10000, wood=55, stone=0, clock=250, tick=250, got_market=True),
            after_clear=stock(gold=10000, wood=35, stone=0, clock=274, tick=274, got_market=True),
            before_quiet=pre_bq,
        )
        save_json(path, pre_existing)
        save_json(replica_path, original_replica)
        self.assertEqual(read_results(self.folder)[0]["forward"]["tower"], "accepted at matched debit")

    def test_explicit_empty_footprint_preserved_as_inconclusive_while_off_pad_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        original = read_json(path)

        # Clearing only forward-tower's Footprint to [] while retaining matched Building/Observed must stay inconclusive.
        empty_fp = read_json(path)
        fwd_tower = next(p for p in empty_fp["placements"] if p["Role"] == "forward-tower")
        fwd_tower["Footprint"] = []
        save_json(path, empty_fp)
        result = read_results(self.folder)
        self.assertEqual(result[0]["forward"]["hovel"], "accepted at matched debit")
        self.assertEqual(result[0]["forward"]["tower"], "inconclusive: readback or debit differs from control")
        self.assertFalse(result[0]["forwardDetails"]["tower"]["passed"])
        self.assertEqual(result[0]["forwardDetails"]["tower"]["footprint"], [])
        self.assertEqual(result[0]["forwardDetails"]["tower"]["footprintTiles"], 0)
        self.assertTrue(result[0]["forwardDetails"]["tower"]["replicaMatched"])

        # Clearing only route-orchard or route-granary Footprint to [] preserves ingestion and yields workerRoute=False.
        for route_role in ("route-orchard", "route-granary"):
            empty_route = {**original, "placements": [dict(p) for p in original["placements"]]}
            next(p for p in empty_route["placements"] if p["Role"] == route_role)["Footprint"] = []
            save_json(path, empty_route)
            route_res = read_results(self.folder)
            self.assertEqual(route_res[0]["forward"]["tower"], "accepted at matched debit")
            self.assertFalse(route_res[0]["workerRoute"])

        # Missing Footprint (None) on a placed building must still be rejected.
        null_fp = {**original, "placements": [dict(p) for p in original["placements"]]}
        next(p for p in null_fp["placements"] if p["Role"] == "forward-tower")["Footprint"] = None
        save_json(path, null_fp)
        with self.assertRaisesRegex(ValueError, "missing its Footprint list"):
            read_results(self.folder)

    def test_supply_sub_window_clearing_fallback_and_quiet_wait_boundaries(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)

        # Positive check: BeforeQuietWait tick/clock and quietWindows preserved in result.json.
        baseline = read_results(self.folder)
        self.assertEqual(baseline[0]["supply"]["clockBeforeQuietWait"], 370)
        self.assertEqual(baseline[0]["supply"]["tickBeforeQuietWait"], 370)
        self.assertEqual(baseline[0]["supply"]["quietWindows"], 3)

        # 2 wood sells and 15-wood drop between equal-tick AfterMarket (274) and AfterClear (274) must fail.
        equal_clear = read_json(path)
        equal_clear["supply"]["AfterClear"] = {
            **equal_clear["supply"]["AfterClear"], "Clock": 274, "Tick": 274,
        }
        save_json(path, equal_clear)
        with self.assertRaisesRegex(ValueError, "clearing window|conflicting stock or HUD state"):
            read_results(self.folder)

        # Adjacent stockpile attempt spanning 550..562 with supply ending at 562 (overlapping quiet wait) must fail.
        stockpile_b = {"Id": 88, "Owner": 1, "Type": 10, "X": 355, "Y": 398, "Health": 200}
        late_fb = {
            **original,
            "supply": {
                **original["supply"],
                "UsedAdjacentStockpileFallback": True,
                "AdjacentStockpilePlaced": True,
                "InitialStoneBuyOrders": 2,
                "PostStockpileStoneBuyOrders": 4,
            },
            "placements": [
                original["placements"][0],
                fallback_placement("supply-stockpile", [355, 398], 550, 550, 562, stockpile_b, gold=10200, stone=30),
                *original["placements"][1:],
            ],
            "buildings": [stockpile_b, *original["buildings"]],
        }
        save_json(path, late_fb)
        save_json(replica_path, {**original_replica, "buildings": late_fb["buildings"]})
        with self.assertRaisesRegex(ValueError, "BeforeQuietWait|frame overlap"):
            read_results(self.folder)

        # Missing BeforeQuietWait snapshot on supply must fail.
        missing_bq = {**original, "supply": {k: v for k, v in original["supply"].items() if k != "BeforeQuietWait"}}
        save_json(path, missing_bq)
        save_json(replica_path, original_replica)
        with self.assertRaisesRegex(ValueError, "missing required BeforeQuietWait"):
            read_results(self.folder)

        # Funded top-up with AfterClear only 10 frames after AfterMarket (670 -> 680) must fail.
        save_json(path, original)
        short_top_clear = read_json(path)
        for p in short_top_clear["placements"]:
            if p["Role"] == "near-tower":
                p["IdleBefore"] = {**p["IdleBefore"], "Stone": 30}
                p["Before"] = {**p["Before"], "Stone": 30}
                p["After"] = {**p["After"], "Stone": 5}
            elif p["Role"] == "forward-hovel":
                shift_placement(p, 944)
            elif p["Role"] == "forward-tower":
                shift_placement(p, 974)
                p["IdleBefore"] = {**p["IdleBefore"], "Stone": 25}
                p["Before"] = {**p["Before"], "Stone": 25}
                p["After"] = {**p["After"], "Stone": 0}
            elif p["Role"] == "route-granary":
                shift_placement(p, 1004)
            elif p["Role"] == "route-orchard":
                shift_placement(p, 1034)
        short_top_clear["route"]["Samples"] = [[1110, 400, 432], [1150, 370, 430], [1214, 344, 429]]
        short_top_clear["towerTopUp"] = top_up_record(
            start_clock=670, after_market_clock=670, after_clear_clock=680, before_quiet_clock=718,
            start_tick=670, after_market_tick=670, after_clear_tick=680, before_quiet_tick=718,
        )
        save_json(path, short_top_clear)
        with self.assertRaisesRegex(ValueError, "pre-AfterClear initial buy window|pre-AfterClear buy/clear window"):
            read_results(self.folder)

    def test_market_branch_same_frame_hud_readback_and_placement_got_market_reconciled(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)

        # Logging a successful replicated supply market order on the MarketRequired=False skip branch must fail.
        skip_with_market = read_json(path)
        snap_funded = stock(gold=10000, wood=55, stone=40, clock=250, tick=250, got_market=False)
        skip_with_market["supply"] = supply_record(
            market_required=False,
            market_placed=False,
            before=snap_funded,
            after_market=stock(gold=10000, wood=50, stone=40, clock=274, tick=274, got_market=True),
            after_clear=stock(gold=10000, wood=50, stone=40, clock=274, tick=274, got_market=True),
            before_quiet=stock(gold=10000, wood=50, stone=40, clock=274, tick=274, got_market=True),
            after=stock(gold=10000, wood=50, stone=40, clock=274, tick=274, got_market=True),
            unused_sells=0, wood_sells=0, stone_buys=0, wood_buys=0,
        )
        save_json(path, skip_with_market)
        with self.assertRaisesRegex(ValueError, "MarketRequired=false"):
            read_results(self.folder)

        # Market order whose After.GotMarket is False while AfterMarket.GotMarket is True on the same frame must fail.
        mismatch_hud = {**original, "placements": [dict(p) for p in original["placements"]]}
        mkt = next(p for p in mismatch_hud["placements"] if p["Role"] == "supply")
        mkt["After"] = {**mkt["After"], "GotMarket": False}
        save_json(path, mismatch_hud)
        with self.assertRaisesRegex(ValueError, "disagrees with AfterMarket"):
            read_results(self.folder)

        # Missing or null GotMarket on a placement stock snapshot must be rejected.
        for bad_got in ("missing", None):
            bad_snap = {**original, "placements": [dict(p) for p in original["placements"]]}
            fwd_tower = next(p for p in bad_snap["placements"] if p["Role"] == "forward-tower")
            before_copy = dict(fwd_tower["Before"])
            if bad_got == "missing":
                before_copy.pop("GotMarket", None)
            else:
                before_copy["GotMarket"] = None
            fwd_tower["Before"] = before_copy
            save_json(path, bad_snap)
            with self.assertRaisesRegex(ValueError, "incomplete Before stock snapshot"):
                read_results(self.folder)
        save_json(replica_path, original_replica)

    def test_stockpile_fallback_flags_reconciled_with_attempts_and_zero_pad_path_preserved(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)
        stockpile_b = {"Id": 88, "Owner": 1, "Type": 10, "X": 355, "Y": 398, "Health": 200}
        fb_ok = fallback_placement("supply-stockpile", [355, 398], 322, 322, 334, stockpile_b)
        fb_bq = stock(gold=10200, wood=35, stone=30, clock=382, tick=382, got_market=True)

        # Successful replicated adjacent stockpile with both fallback flags False must fail.
        flags_false = {
            **original,
            "supply": supply_record(
                stone_buys=6, initial_stone_buys=2, post_stockpile_stone_buys=4, before_quiet=fb_bq,
            ),
            "placements": [original["placements"][0], fb_ok, *original["placements"][1:]],
            "buildings": [stockpile_b, *original["buildings"]],
        }
        save_json(path, flags_false)
        save_json(replica_path, {**original_replica, "buildings": flags_false["buildings"]})
        with self.assertRaisesRegex(ValueError, "UsedAdjacentStockpileFallback=false"):
            read_results(self.folder)

        # UsedAdjacentStockpileFallback=True but AdjacentStockpilePlaced=False with a placed stockpile must fail.
        flags_mismatch = {
            **flags_false,
            "supply": {**flags_false["supply"], "UsedAdjacentStockpileFallback": True, "AdjacentStockpilePlaced": False},
        }
        save_json(path, flags_mismatch)
        with self.assertRaisesRegex(ValueError, "AdjacentStockpilePlaced=false despite placing"):
            read_results(self.folder)

        # AdjacentStockpilePlaced=True with no placed stockpile attempt must fail.
        phantom_placed = {
            **original,
            "supply": {
                **original["supply"],
                "UsedAdjacentStockpileFallback": True, "AdjacentStockpilePlaced": True,
                "InitialStoneBuyOrders": 2, "PostStockpileStoneBuyOrders": 4,
            },
        }
        save_json(path, phantom_placed)
        save_json(replica_path, original_replica)
        with self.assertRaisesRegex(ValueError, "without a matching successful final supply-stockpile attempt"):
            read_results(self.folder)

        # Fallback ran (UsedAdjacentStockpileFallback=True) but found no eligible clear pad (0 attempts, AdjacentStockpilePlaced=False)
        # while stone was at 25 (< 30) and settled to 30 during window 1 of WaitForQuietStock.
        no_eligible_pad = read_json(path)
        for p in no_eligible_pad["placements"]:
            if p["Role"] != "supply":
                shift_placement(p, p["RequestTick"] + 64)
        no_eligible_pad["route"]["Samples"] = [[s[0] + 64, s[1], s[2]] for s in no_eligible_pad["route"]["Samples"]]
        nep_ais = stock(gold=10200, wood=0, stone=25, clock=322, tick=322, got_market=True)
        nep_bq = stock(gold=10080, wood=30, stone=25, clock=394, tick=394, got_market=True)
        nep_w1 = stock(gold=10080, wood=30, stone=30, clock=458, tick=458, got_market=True)
        nep_samples = [nep_bq, *quiet_samples(nep_w1, windows=3, quiet=True)]
        no_eligible_pad["supply"] = supply_record(
            stone_buys=2, initial_stone_buys=2, wood_buys=6,
            after_clear=stock(gold=10000, wood=0, stone=0, clock=298, tick=298, got_market=True),
            after_initial_stone=nep_ais,
            before_quiet=nep_bq,
            quiet_sample_list=nep_samples,
            after=dict(nep_samples[-1]),
            UsedAdjacentStockpileFallback=True,
            AdjacentStockpilePlaced=False,
        )
        no_eligible_pad["placements"] = [
            p for p in no_eligible_pad["placements"] if not p["Role"].startswith("supply-stockpile")
        ]
        no_eligible_pad["buildings"] = original["buildings"]
        save_json(path, no_eligible_pad)
        save_json(replica_path, original_replica)
        res = read_results(self.folder)
        self.assertEqual(res[0]["forward"]["tower"], "accepted at matched debit")
        self.assertTrue(res[0]["supply"]["usedAdjacentStockpileFallback"])
        self.assertFalse(res[0]["supply"]["adjacentStockpilePlaced"])

    def test_recovery_orders_phase_placement_and_pass_accounting(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)
        stockpile_b = {"Id": 88, "Owner": 1, "Type": 10, "X": 355, "Y": 398, "Health": 200}

        # Full wood clearing with frames 286..358 completely occupied by 6 stone buys (0 frames left for recovery wood sell) must fail.
        zero_time_full_clear = {
            **original,
            "supply": supply_record(
                wood_sells=2, clear_wood_sells=1, fallback_wood_sells=1,
                stone_buys=6, initial_stone_buys=2, fallback_wood_stone_buys=4,
                after_clear=stock(gold=10000, wood=45, stone=0, clock=286, tick=286, got_market=True),
                after_full_clear=stock(gold=10000, wood=0, stone=0, clock=322, tick=322, got_market=True),
                before_quiet=stock(gold=10200, wood=35, stone=30, clock=358, tick=358, got_market=True),
                UsedFullWoodClearFallback=True,
            ),
        }
        save_json(path, zero_time_full_clear)
        with self.assertRaisesRegex(ValueError, "trade/fallback window.*disagrees with expected"):
            read_results(self.folder)

        # Realistic full wood clearing (1 clear sell 274..286, 2 initial buys + 2 fallback sells -> AfterFullWoodClear 334,
        # + 4 fallback buys + 2 wood buys = 120 frames 286..406, quiet 406..598) passes.
        valid_full_clear = {
            **original,
            "supply": supply_record(
                wood_sells=3, clear_wood_sells=1, fallback_wood_sells=2,
                stone_buys=6, initial_stone_buys=2, fallback_wood_stone_buys=4,
                wood_buys=2,
                after_clear=stock(gold=10000, wood=45, stone=0, clock=286, tick=286, got_market=True),
                after_full_clear=stock(gold=10000, wood=0, stone=0, clock=334, tick=334, got_market=True),
                before_quiet=stock(gold=10200, wood=35, stone=30, clock=406, tick=406, got_market=True),
                UsedFullWoodClearFallback=True,
            ),
        }
        save_json(path, valid_full_clear)
        fc_res = read_results(self.folder)
        self.assertEqual(fc_res[0]["forward"]["tower"], "accepted at matched debit")
        self.assertEqual(fc_res[0]["supply"]["clearWoodSellOrders"], 1)
        self.assertEqual(fc_res[0]["supply"]["fallbackWoodSellOrders"], 2)
        self.assertEqual(fc_res[0]["supply"]["fallbackWoodStoneBuyOrders"], 4)
        self.assertEqual(fc_res[0]["supply"]["clockAfterFullWoodClear"], 334)
        self.assertEqual(fc_res[0]["supply"]["tickAfterFullWoodClear"], 334)

        # Adjacent stockpile fallback starting directly on AfterClear frame 298 (before initial stone buys) must fail.
        fb_on_clear = {
            **original,
            "supply": supply_record(
                stone_buys=6, initial_stone_buys=2, post_stockpile_stone_buys=4,
                before_quiet=stock(gold=10200, wood=35, stone=30, clock=382, tick=382, got_market=True),
                UsedAdjacentStockpileFallback=True, AdjacentStockpilePlaced=True,
            ),
            "placements": [
                original["placements"][0],
                fallback_placement("supply-stockpile", [355, 398], 298, 298, 310, stockpile_b),
                *original["placements"][1:],
            ],
            "buildings": [stockpile_b, *original["buildings"]],
        }
        save_json(path, fb_on_clear)
        save_json(replica_path, {**original_replica, "buildings": fb_on_clear["buildings"]})
        with self.assertRaisesRegex(ValueError, "started at frame 298 instead of frame 322"):
            read_results(self.folder)

        # Four-buy top-up with AfterClear already at target (25 stone) after 12 frames (1 buy) and 3 buys after AfterClear must fail.
        save_json(path, original)
        save_json(replica_path, original_replica)
        early_target_top = read_json(path)
        for p in early_target_top["placements"]:
            if p["Role"] == "near-tower":
                p["IdleBefore"] = {**p["IdleBefore"], "Stone": 30}
                p["Before"] = {**p["Before"], "Stone": 30}
                p["After"] = {**p["After"], "Stone": 5}
            elif p["Role"] == "forward-hovel":
                shift_placement(p, 944)
            elif p["Role"] == "forward-tower":
                shift_placement(p, 974)
                p["IdleBefore"] = {**p["IdleBefore"], "Stone": 25}
                p["Before"] = {**p["Before"], "Stone": 25}
                p["After"] = {**p["After"], "Stone": 0}
            elif p["Role"] == "route-granary":
                shift_placement(p, 1004)
            elif p["Role"] == "route-orchard":
                shift_placement(p, 1034)
        early_target_top["route"]["Samples"] = [[1110, 400, 432], [1150, 370, 430], [1214, 344, 429]]
        early_target_top["towerTopUp"] = top_up_record(
            stone_buys=4, initial_stone_buys=1, post_clear_stone_buys=3,
            after_clear_stone=25, after_stone=25,
        )
        save_json(path, early_target_top)
        with self.assertRaisesRegex(ValueError, "already reaching TargetStone at AfterClear"):
            read_results(self.folder)

    def test_quiet_stock_window_evidence_and_64_frame_cadence(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        original = read_json(path)

        # 192-frame wait with a 30-stone gain during the wait and only 1 clock increment must fail.
        stone_gain_wait = read_json(path)
        bq_zero = stock(gold=10200, wood=35, stone=0, clock=442, tick=442, got_market=True)
        bad_samples = [
            bq_zero,
            stock(gold=10200, wood=35, stone=30, clock=442, tick=506, got_market=True),
            stock(gold=10200, wood=35, stone=30, clock=442, tick=570, got_market=True),
            stock(gold=10200, wood=35, stone=30, clock=443, tick=634, got_market=True),
        ]
        for p in stone_gain_wait["placements"]:
            if p["Role"] != "supply":
                shift_placement(p, p["RequestTick"] + 128)
        stone_gain_wait["route"]["Samples"] = [[s[0] + 128, s[1], s[2]] for s in stone_gain_wait["route"]["Samples"]]
        stone_gain_wait["supply"] = supply_record(
            stone_buys=6, initial_stone_buys=6, wood_buys=6,
            after_clear=stock(gold=10000, wood=0, stone=0, clock=298, tick=298, got_market=True),
            after_initial_stone=stock(gold=10000, wood=0, stone=0, clock=370, tick=370, got_market=True),
            before_adj=stock(gold=10000, wood=0, stone=0, clock=370, tick=370, got_market=True),
            before_quiet=bq_zero,
            quiet_sample_list=bad_samples,
            after=dict(bad_samples[-1]),
            UsedAdjacentStockpileFallback=True,
        )
        save_json(path, stone_gain_wait)
        with self.assertRaisesRegex(ValueError, "consecutive unchanged, clock-advancing 64-frame windows"):
            read_results(self.folder)

        # 193-frame wait (off-cadence 65-frame final window) must fail.
        off_cadence = read_json(path)
        off_cadence["supply"] = dict(original["supply"])
        off_samples = [dict(s) for s in original["supply"]["QuietSamples"]]
        off_samples[-1] = {**off_samples[-1], "Tick": off_samples[-1]["Tick"] + 1, "Clock": off_samples[-1]["Clock"] + 1}
        off_cadence["supply"]["QuietSamples"] = off_samples
        off_cadence["supply"]["After"] = dict(off_samples[-1])
        save_json(path, off_cadence)
        with self.assertRaisesRegex(ValueError, "advanced 65 frames"):
            read_results(self.folder)

        # Valid 4-window (256-frame) quiet wait: delayed stone delivery settles in window 1, then 3 consecutive quiet windows pass!
        settled_wait = read_json(path)
        for p in settled_wait["placements"]:
            if p["Role"] != "supply":
                shift_placement(p, p["RequestTick"] + 160)
        settled_wait["route"]["Samples"] = [[s[0] + 160, s[1], s[2]] for s in settled_wait["route"]["Samples"]]
        ais_25 = stock(gold=10200, wood=0, stone=25, clock=370, tick=370, got_market=True)
        bq_25 = stock(gold=10080, wood=35, stone=25, clock=442, tick=442, got_market=True)
        w1_30 = stock(gold=10080, wood=35, stone=30, clock=506, tick=506, got_market=True)
        four_win = [bq_25, *quiet_samples(w1_30, windows=3, quiet=True)]
        settled_wait["supply"] = supply_record(
            wood_buys=6,
            after_clear=stock(gold=10000, wood=0, stone=0, clock=298, tick=298, got_market=True),
            after_initial_stone=ais_25,
            before_adj=ais_25,
            before_quiet=bq_25, quiet_sample_list=four_win, after=dict(four_win[-1]),
            UsedAdjacentStockpileFallback=True,
        )
        save_json(path, settled_wait)
        res_4 = read_results(self.folder)
        self.assertEqual(res_4[0]["forward"]["tower"], "accepted at matched debit")
        self.assertEqual(res_4[0]["supply"]["quietWindows"], 4)

        # Valid startingStock + initialQuietSamples (58 -> 250, 3 x 64-frame windows) passes; 193-frame initial wait fails.
        with_init = {
            **original,
            "startingStock": stock(gold=10000, wood=55, stone=0, clock=58, tick=58, got_market=False),
            "initialQuietSamples": quiet_samples(
                stock(gold=10000, wood=55, stone=0, clock=58, tick=58, got_market=False), windows=3, quiet=True
            ),
        }
        save_json(path, with_init)
        self.assertEqual(read_results(self.folder)[0]["forward"]["tower"], "accepted at matched debit")
        with_init["initialQuietSamples"][1] = {**with_init["initialQuietSamples"][1], "Tick": 123}
        save_json(path, with_init)
        with self.assertRaisesRegex(ValueError, "advanced 65 frames"):
            read_results(self.folder)

    def test_same_frame_hud_and_failed_market_stock_state_reconciliation(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)

        # AfterMarket.GotMarket=True and AfterClear.GotMarket=False at the same tick and clock with 0 clearing orders must fail.
        zero_clear_hud = read_json(path)
        zero_clear_hud["supply"] = supply_record(
            wood_sells=0,
            clear_wood_sells=0,
            after_clear=stock(gold=10000, wood=50, stone=0, clock=274, tick=274, got_market=False),
            before_quiet=stock(gold=10200, wood=50, stone=30, clock=346, tick=346, got_market=True),
        )
        save_json(path, zero_clear_hud)
        with self.assertRaisesRegex(ValueError, "conflicting stock or HUD state"):
            read_results(self.folder)

        # Even when AfterClear is on a later tick (after clearing orders), AfterClear.GotMarket=False must fail.
        later_clear_hud = read_json(path)
        later_clear_hud["supply"] = dict(original["supply"])
        later_clear_hud["supply"]["AfterClear"] = {**original["supply"]["AfterClear"], "GotMarket": False}
        save_json(path, later_clear_hud)
        with self.assertRaisesRegex(ValueError, "GotMarket=true across all stages"):
            read_results(self.folder)

        # Failed market report with two different wood balances on its one readback frame (50 vs 55) must fail.
        failed_mkt_p = {
            **market_placement(1, request_tick=262, clock=262),
            "After": stock(gold=10000, wood=50, stone=0, clock=274, tick=274, got_market=False),
            "Building": None,
            "Observed": [],
            "Footprint": None,
        }
        mismatch_failed_mkt = {
            **original,
            "quietStock": False,
            "supply": supply_record(
                market_required=True,
                market_placed=False,
                funded=False,
                funded_stone=False,
                funded_wood=False,
                quiet=False,
                wood_sells=0,
                stone_buys=0,
                after_market=stock(gold=10000, wood=55, stone=0, clock=274, tick=274, got_market=False),
                after_clear=stock(gold=10000, wood=55, stone=0, clock=274, tick=274, got_market=False),
                before_quiet=stock(gold=10000, wood=55, stone=0, clock=274, tick=274, got_market=False),
                after=stock(gold=10000, wood=55, stone=0, clock=274, tick=274, got_market=False),
                failure_reason="market placement failed before stone supply",
            ),
            "placements": [
                failed_mkt_p,
                *[
                    gated_placement(p, "unstable_stock", "market placement failed before stone supply")
                    for p in original["placements"]
                    if p["Role"] in native_fixture.MEASURED_ROLES
                ],
            ],
            "buildings": [],
            "route": None,
        }
        save_json(path, mismatch_failed_mkt)
        save_json(replica_path, {**original_replica, "buildings": []})
        with self.assertRaisesRegex(ValueError, "failed market attempt snapshot disagrees with AfterMarket"):
            read_results(self.folder)

        # Matching wood=50 on both market After and AfterMarket produces a clean inconclusive summary.
        same_failed = stock(gold=10000, wood=50, stone=0, clock=274, tick=274, got_market=False)
        for stage_k in ("AfterMarket", "AfterClear", "AfterInitialStoneBuys", "BeforeAdjacentStockpile", "BeforeQuietWait", "After"):
            mismatch_failed_mkt["supply"][stage_k] = dict(same_failed)
        save_json(path, mismatch_failed_mkt)
        inc_res = read_results(self.folder)
        self.assertEqual(inc_res[0]["forward"]["tower"], "inconclusive: stocks did not stabilize")
        self.assertEqual(inc_res[0]["supply"]["quietWindows"], 0)

    def test_zero_retry_buy_recovery_when_stone_arrives_before_retry(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)
        stockpile_b = {"Id": 88, "Owner": 1, "Type": 10, "X": 355, "Y": 398, "Health": 200}

        # Case 1: stone reaches 30 during SellWoodDownTo(0) -> AfterFullWoodClear.Stone == 30, FallbackWoodStoneBuyOrders == 0.
        # 1 clear sell (274..286), 2 initial buys + 2 fallback wood sells -> AfterFullWoodClear at 334,
        # 0 retry stone buys, 6 wood replenishment buys (334..406), quiet 406..598.
        full_clear_arrived = {
            **original,
            "supply": supply_record(
                wood_sells=3, clear_wood_sells=1, fallback_wood_sells=2,
                stone_buys=2, initial_stone_buys=2, fallback_wood_stone_buys=0,
                wood_buys=6,
                after_clear=stock(gold=10000, wood=45, stone=0, clock=286, tick=286, got_market=True),
                after_full_clear=stock(gold=10100, wood=0, stone=30, clock=334, tick=334, got_market=True),
                before_quiet=stock(gold=9980, wood=30, stone=30, clock=406, tick=406, got_market=True),
                UsedFullWoodClearFallback=True,
            ),
        }
        save_json(path, full_clear_arrived)
        res_fc = read_results(self.folder)
        self.assertEqual(res_fc[0]["forward"]["tower"], "accepted at matched debit")
        self.assertEqual(res_fc[0]["supply"]["fallbackWoodStoneBuyOrders"], 0)
        self.assertEqual(res_fc[0]["supply"]["tickAfterFullWoodClear"], 334)

        # Missing AfterFullWoodClear when UsedFullWoodClearFallback=True must be rejected.
        missing_afwc = {**full_clear_arrived, "supply": {**full_clear_arrived["supply"], "AfterFullWoodClear": None}}
        save_json(path, missing_afwc)
        with self.assertRaisesRegex(ValueError, "missing required AfterFullWoodClear"):
            read_results(self.folder)

        # Zero retry stone buys when AfterFullWoodClear.Stone < TargetStone (10 < 30) must be rejected.
        short_afwc_snap = stock(gold=10100, wood=0, stone=10, clock=334, tick=334, got_market=True)
        still_short_afwc = {
            **full_clear_arrived,
            "supply": {
                **full_clear_arrived["supply"],
                "AfterFullWoodClear": dict(short_afwc_snap),
                "BeforeAdjacentStockpile": dict(short_afwc_snap),
            },
        }
        save_json(path, still_short_afwc)
        with self.assertRaisesRegex(ValueError, "without recording FallbackWoodStoneBuyOrders"):
            read_results(self.folder)

        # Case 2: stone reaches 30 during the 12-frame adjacent stockpile build -> PostStockpileStoneBuyOrders == 0,
        # Wood == 30 >= 30 -> WoodBuyOrders == 0, BeforeQuietWait shares frame 334 identically with stockpile After.
        fb_ais = stock(gold=10200, wood=0, stone=0, clock=322, tick=322, got_market=True)
        fb_arrived = fallback_placement("supply-stockpile", [355, 398], 322, 322, 334, stockpile_b, gold=10200, wood=0, stone=0)
        fb_arrived["After"] = stock(gold=10200, wood=35, stone=30, clock=334, tick=334, got_market=True, stockpile_count=2)
        stockpile_arrived = {
            **original,
            "supply": supply_record(
                stone_buys=2, initial_stone_buys=2, post_stockpile_stone_buys=0, wood_buys=0,
                after_clear=stock(gold=10000, wood=0, stone=0, clock=298, tick=298, got_market=True),
                after_initial_stone=fb_ais,
                before_quiet=dict(fb_arrived["After"]),
                UsedAdjacentStockpileFallback=True,
                AdjacentStockpilePlaced=True,
            ),
            "placements": [original["placements"][0], fb_arrived, *original["placements"][1:]],
            "buildings": [stockpile_b, *original["buildings"]],
        }
        save_json(path, stockpile_arrived)
        save_json(replica_path, {**original_replica, "buildings": stockpile_arrived["buildings"]})
        res_sp = read_results(self.folder)
        self.assertEqual(res_sp[0]["forward"]["tower"], "accepted at matched debit")
        self.assertEqual(res_sp[0]["supply"]["postStockpileStoneBuyOrders"], 0)
        self.assertTrue(res_sp[0]["supply"]["adjacentStockpilePlaced"])

        # Zero post-stockpile stone buys when stockpile After.Stone < TargetStone (10 < 30) must be rejected.
        fb_still_short = dict(fb_arrived)
        fb_still_short["After"] = stock(gold=10200, wood=35, stone=10, clock=334, tick=334, got_market=True, stockpile_count=2)
        stockpile_short = {
            **stockpile_arrived,
            "supply": supply_record(
                stone_buys=2, initial_stone_buys=2, post_stockpile_stone_buys=0, wood_buys=0,
                after_clear=stock(gold=10000, wood=0, stone=0, clock=298, tick=298, got_market=True),
                after_initial_stone=fb_ais,
                before_quiet=dict(fb_still_short["After"]),
                UsedAdjacentStockpileFallback=True,
                AdjacentStockpilePlaced=True,
                funded=False, funded_stone=False,
            ),
            "placements": [original["placements"][0], fb_still_short, *original["placements"][1:]],
        }
        save_json(path, stockpile_short)
        with self.assertRaisesRegex(ValueError, "without recording PostStockpileStoneBuyOrders"):
            read_results(self.folder)

        # Case 3: towerTopUp with stone arriving during adjacent stockpile build -> PostStockpileStoneBuyOrders == 0 passes.
        save_json(path, original)
        save_json(replica_path, original_replica)
        topup_arrived = read_json(path)
        for p in topup_arrived["placements"]:
            if p["Role"] == "near-tower":
                p["IdleBefore"] = {**p["IdleBefore"], "Stone": 30}
                p["Before"] = {**p["Before"], "Stone": 30}
                p["After"] = {**p["After"], "Stone": 5}
            elif p["Role"] == "forward-hovel":
                shift_placement(p, 960)
            elif p["Role"] == "forward-tower":
                shift_placement(p, 990)
                p["IdleBefore"] = {**p["IdleBefore"], "Stone": 25}
                p["Before"] = {**p["Before"], "Stone": 25}
                p["After"] = {**p["After"], "Stone": 0}
            elif p["Role"] == "route-granary":
                shift_placement(p, 1020)
            elif p["Role"] == "route-orchard":
                shift_placement(p, 1050)
        topup_arrived["route"]["Samples"] = [[1126, 400, 432], [1166, 370, 430], [1230, 344, 429]]
        top_fb = fallback_placement("supply-stockpile", [355, 398], 718, 718, 730, stockpile_b, gold=8900, wood=32, stone=5)
        top_fb["After"] = stock(gold=8900, wood=32, stone=25, clock=730, tick=730, got_market=True, stockpile_count=2)
        topup_arrived["placements"].insert(3, top_fb)
        topup_arrived["buildings"] = [stockpile_b, *topup_arrived["buildings"]]
        topup_arrived["towerTopUp"] = top_up_record(
            stone_buys=4, initial_stone_buys=2, post_clear_stone_buys=2, post_stockpile_stone_buys=0,
            after_clear_stone=5, after_stone=25,
            before_quiet_tick=730, before_quiet_clock=730,
            UsedAdjacentStockpileFallback=True, AdjacentStockpilePlaced=True,
        )
        topup_arrived["towerTopUp"]["BeforeQuietWait"] = dict(top_fb["After"])
        topup_arrived["towerTopUp"]["QuietSamples"] = quiet_samples(top_fb["After"], windows=3, quiet=True)
        topup_arrived["towerTopUp"]["After"] = dict(topup_arrived["towerTopUp"]["QuietSamples"][-1])
        save_json(path, topup_arrived)
        save_json(replica_path, {**original_replica, "buildings": topup_arrived["buildings"]})
        res_top = read_results(self.folder)
        self.assertEqual(res_top[0]["forward"]["tower"], "accepted at matched debit")
        self.assertEqual(res_top[0]["towerTopUp"]["postStockpileStoneBuyOrders"], 0)
        self.assertTrue(res_top[0]["towerTopUp"]["adjacentStockpilePlaced"])

    def test_shared_fallback_frame_readback_conflicts_are_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)
        stockpile_b = {"Id": 88, "Owner": 1, "Type": 10, "X": 355, "Y": 398, "Health": 200}

        # Two contiguous fallback attempts sharing frame 334 with conflicting clock, stone (0 vs 200), and GotMarket must fail.
        fb1 = fallback_placement("supply-stockpile", [352, 398], 322, 322, 334, None, gold=10000, wood=0, stone=0)
        fb2 = fallback_placement("supply-stockpile-2", [355, 398], 334, 334, 346, stockpile_b, gold=10000, wood=0, stone=0)
        fb2["Before"] = stock(gold=10000, wood=0, stone=200, clock=340, tick=334, got_market=False)
        fb_ais = stock(gold=10000, wood=0, stone=0, clock=322, tick=322, got_market=True)
        conflict_adj = {
            **original,
            "supply": supply_record(
                stone_buys=6, initial_stone_buys=2, post_stockpile_stone_buys=4,
                after_clear=stock(gold=10000, wood=0, stone=0, clock=298, tick=298, got_market=True),
                after_initial_stone=fb_ais,
                before_quiet=stock(gold=10200, wood=35, stone=30, clock=394, tick=394, got_market=True, stockpile_count=2),
                UsedAdjacentStockpileFallback=True, AdjacentStockpilePlaced=True,
            ),
            "placements": [original["placements"][0], fb1, fb2, *original["placements"][1:]],
            "buildings": [stockpile_b, *original["buildings"]],
        }
        save_json(path, conflict_adj)
        save_json(replica_path, {**original_replica, "buildings": conflict_adj["buildings"]})
        with self.assertRaisesRegex(ValueError, "GotMarket=true|conflicting stock or HUD state|already holding"):
            read_results(self.folder)

        # Even with matching GotMarket=True, conflicting stone (0 vs 20) on shared frame 334 between contiguous attempts must fail.
        fb2["Before"] = stock(gold=10000, wood=0, stone=20, clock=334, tick=334, got_market=True)
        save_json(path, conflict_adj)
        with self.assertRaisesRegex(ValueError, "share frame 334 with conflicting stock or HUD state"):
            read_results(self.folder)

        # Contiguous fallback attempts sharing frame 334 with conflicting StockpileCount (1 vs 9) must fail.
        fb2["Before"] = stock(gold=10000, wood=0, stone=0, clock=334, tick=334, got_market=True, stockpile_count=9)
        save_json(path, conflict_adj)
        with self.assertRaisesRegex(ValueError, "share frame 334 with conflicting stock or HUD state"):
            read_results(self.folder)

        # Conflicting fallback After and BeforeQuietWait on shared frame 334 (stone 30 vs 40) must fail.
        fb_single = fallback_placement("supply-stockpile", [355, 398], 322, 322, 334, stockpile_b, gold=10200, wood=0, stone=0)
        fb_single["After"] = stock(gold=10200, wood=35, stone=30, clock=334, tick=334, got_market=True, stockpile_count=2)
        conflict_bq = {
            **original,
            "supply": supply_record(
                stone_buys=2, initial_stone_buys=2, post_stockpile_stone_buys=0, wood_buys=0,
                after_clear=stock(gold=10000, wood=0, stone=0, clock=298, tick=298, got_market=True),
                after_initial_stone=stock(gold=10200, wood=0, stone=0, clock=322, tick=322, got_market=True),
                before_quiet=stock(gold=10200, wood=35, stone=40, clock=334, tick=334, got_market=True, stockpile_count=2),
                UsedAdjacentStockpileFallback=True, AdjacentStockpilePlaced=True,
            ),
            "placements": [original["placements"][0], fb_single, *original["placements"][1:]],
            "buildings": [stockpile_b, *original["buildings"]],
        }
        save_json(path, conflict_bq)
        with self.assertRaisesRegex(ValueError, "BeforeQuietWait share frame 334 with conflicting stock or HUD state"):
            read_results(self.folder)

    def test_failed_market_flags_and_no_trade_top_up_reused_market_hud_validated(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)

        # Failed market attempt claiming QuietAfterSupply=True and FundedWood=True with 0 quiet samples and quietStock=True must fail.
        failed_mkt_p = {
            **market_placement(1, request_tick=262, clock=262),
            "After": stock(gold=10000, wood=50, stone=0, clock=274, tick=274, got_market=False),
            "Building": None, "Observed": [], "Footprint": None,
        }
        failed_snap = stock(gold=10000, wood=50, stone=0, clock=274, tick=274, got_market=False)
        spoofed_failed_mkt_supply = supply_record(
            market_required=True, market_placed=False,
            funded=False, funded_stone=False, funded_wood=True, quiet=True,
            wood_sells=0, stone_buys=0,
            after_market=failed_snap, after_clear=failed_snap, before_quiet=failed_snap, after=failed_snap,
            quiet_sample_list=[],
            failure_reason="market placement failed before stone supply",
        )
        self.assertFalse(native_fixture.supply_funded_for(spoofed_failed_mkt_supply, "hovel"))
        spoofed_failed_mkt = {
            **original,
            "quietStock": True,
            "supply": spoofed_failed_mkt_supply,
            "placements": [
                failed_mkt_p,
                *[
                    gated_placement(p, "supply_unfunded", "native stone supply was not funded")
                    if p["Role"] in ("near-tower", "forward-tower") else dict(p)
                    for p in original["placements"]
                    if p["Role"] != "supply"
                ],
            ],
        }
        rem = [p["Building"] for p in spoofed_failed_mkt["placements"] if p.get("Building")]
        spoofed_failed_mkt["buildings"] = rem
        save_json(path, spoofed_failed_mkt)
        save_json(replica_path, {**original_replica, "buildings": rem})
        with self.assertRaisesRegex(ValueError, "failed market placement must report quiet, funding, and fallback flags false"):
            read_results(self.folder)

        # No-trade top-up claiming MarketPlaced=True with GotMarket=False throughout must be rejected.
        no_trade_bad_hud = read_json(path)
        no_trade_bad_hud["quietStock"] = True
        no_trade_bad_hud["supply"] = original["supply"]
        no_trade_bad_hud["placements"] = [
            gated_placement(p, "insufficient_resources", "test gate")
            if p["Role"] == "forward-tower" else dict(p)
            for p in original["placements"]
        ]
        rem_nt = [p["Building"] for p in no_trade_bad_hud["placements"] if p.get("Building")]
        no_trade_bad_hud["buildings"] = rem_nt
        no_hud_snap = stock(gold=9000, wood=32, stone=30, clock=670, tick=670, got_market=False)
        no_trade_bad_hud["towerTopUp"] = supply_record(
            target_stone=10, min_wood=0,
            market_required=False, market_placed=True,
            funded=True, funded_stone=True, funded_wood=True, quiet=True,
            unused_sells=0, wood_sells=0, stone_buys=0, wood_buys=0,
            before=no_hud_snap, after_market=no_hud_snap, after_clear=no_hud_snap,
            before_quiet=no_hud_snap, after=no_hud_snap,
            quiet_sample_list=[],
        )
        save_json(path, no_trade_bad_hud)
        save_json(replica_path, {**original_replica, "buildings": rem_nt})
        with self.assertRaisesRegex(ValueError, "claimed a reused native market without GotMarket=true"):
            read_results(self.folder)

        # With GotMarket=True across all 7 stages and the replicated market building present, no-trade top-up passes.
        hud_snap = stock(gold=9000, wood=32, stone=30, clock=670, tick=670, got_market=True)
        for stage_k in ("Before", "AfterMarket", "AfterInitialStoneBuys", "AfterClear", "BeforeAdjacentStockpile", "BeforeQuietWait", "After"):
            no_trade_bad_hud["towerTopUp"][stage_k] = dict(hud_snap)
        save_json(path, no_trade_bad_hud)
        ok_res = read_results(self.folder)
        self.assertEqual(ok_res[0]["forward"]["hovel"], "accepted at matched debit")
        self.assertEqual(ok_res[0]["towerTopUp"]["quietWindows"], 0)

    def test_supply_per_pass_order_counts_bounded_by_driver_limits(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)

        # Shift all post-supply orders right to leave room for 24/25 stone buys + quiet wait.
        shifted = read_json(path)
        for p in shifted["placements"]:
            if p["Role"] != "supply":
                shift_placement(p, p["RequestTick"] + 300)
        shifted["route"]["Samples"] = [[s[0] + 300, s[1], s[2]] for s in shifted["route"]["Samples"]]
        shifted["finalTick"] = 2000
        shifted["clock"] = 2001
        save_json(replica_path, {**original_replica, "finalTick": 2000, "clock": 2001})

        # 25 initial stone buys (300 frames: 298..598, quiet 598..790) exceeds driver MaxBuysPerPass=24 and must fail.
        over_buy = {
            **shifted,
            "supply": supply_record(
                stone_buys=25, initial_stone_buys=25,
                before_quiet=stock(gold=10200, wood=35, stone=30, clock=598, tick=598, got_market=True),
            ),
        }
        save_json(path, over_buy)
        with self.assertRaisesRegex(ValueError, "InitialStoneBuyOrders \\(25\\) exceeds driver limit 24"):
            read_results(self.folder)

        # Exactly 24 initial stone buys (288 frames: 298..586, quiet 586..778) is within driver limit and passes.
        max_buy = {
            **shifted,
            "supply": supply_record(
                stone_buys=24, initial_stone_buys=24,
                before_quiet=stock(gold=10200, wood=35, stone=30, clock=586, tick=586, got_market=True),
            ),
        }
        save_json(path, max_buy)
        self.assertEqual(read_results(self.folder)[0]["forward"]["tower"], "accepted at matched debit")

        # 65 ClearWoodSellOrders exceeds MaxWoodSells=64 and 321 UnusedSellOrders exceeds 40*8=320.
        over_wood = {
            **shifted,
            "supply": supply_record(
                wood_sells=65, clear_wood_sells=65,
                after_clear=stock(gold=10000, wood=35, stone=0, clock=1054, tick=1054, got_market=True),
                before_quiet=stock(gold=10200, wood=35, stone=30, clock=1126, tick=1126, got_market=True),
            ),
        }
        save_json(path, over_wood)
        with self.assertRaisesRegex(ValueError, "ClearWoodSellOrders \\(65\\) exceeds driver limit 64"):
            read_results(self.folder)

        over_unused = {
            **shifted,
            "supply": supply_record(
                unused_sells=321, wood_sells=0, clear_wood_sells=0,
                after_clear=stock(gold=10000, wood=35, stone=0, clock=4126, tick=4126, got_market=True),
                before_quiet=stock(gold=10200, wood=35, stone=30, clock=4198, tick=4198, got_market=True),
            ),
        }
        save_json(path, over_unused)
        with self.assertRaisesRegex(ValueError, "UnusedSellOrders \\(321\\) exceeds driver limit 320"):
            read_results(self.folder)

    def test_delayed_wood_delivery_during_initial_stone_buys_triggers_full_wood_clear(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        original = read_json(path)

        # AfterClear starts at 0 wood; wood arrives during 2 initial stone buys -> AfterInitialStoneBuys has wood=10, stone=0;
        # full-wood clear runs 2 wood sells during which 30 stone arrives -> AfterFullWoodClear has stone=30, wood=0,
        # zero retry stone buys, 6 wood replenishment buys -> BeforeQuietWait at 418, quiet 418..610 -> PASSES.
        delayed_wood = read_json(path)
        delayed_wood["supply"] = supply_record(
            wood_sells=2, clear_wood_sells=0, fallback_wood_sells=2,
            stone_buys=2, initial_stone_buys=2, fallback_wood_stone_buys=0,
            wood_buys=6,
            before=stock(gold=10000, wood=5, stone=0, clock=250, tick=250, got_market=False),
            after_market=stock(gold=10000, wood=0, stone=0, clock=274, tick=274, got_market=True),
            after_clear=stock(gold=10000, wood=0, stone=0, clock=274, tick=274, got_market=True),
            after_initial_stone=stock(gold=10000, wood=10, stone=0, clock=298, tick=298, got_market=True),
            after_full_clear=stock(gold=10040, wood=0, stone=30, clock=322, tick=322, got_market=True),
            before_quiet=stock(gold=9920, wood=30, stone=30, clock=394, tick=394, got_market=True),
            UsedFullWoodClearFallback=True,
        )
        # Align market placement IdleBefore/Before/After with Before(wood=5) -> AfterMarket(wood=0).
        mkt = next(p for p in delayed_wood["placements"] if p["Role"] == "supply")
        mkt["IdleBefore"] = stock(gold=10000, wood=5, stone=0, clock=250, tick=250, got_market=False)
        mkt["Before"] = stock(gold=10000, wood=5, stone=0, clock=262, tick=262, got_market=False)
        mkt["After"] = stock(gold=10000, wood=0, stone=0, clock=274, tick=274, got_market=True)
        save_json(path, delayed_wood)
        res = read_results(self.folder)
        self.assertEqual(res[0]["forward"]["tower"], "accepted at matched debit")
        self.assertEqual(res[0]["supply"]["tickAfterInitialStoneBuys"], 298)
        self.assertEqual(res[0]["supply"]["tickAfterFullWoodClear"], 322)
        self.assertEqual(res[0]["supply"]["fallbackWoodStoneBuyOrders"], 0)

        # Claiming UsedFullWoodClearFallback=True when AfterInitialStoneBuys.Wood == 0 must be rejected.
        zero_wood_ais = read_json(path)
        zero_wood_ais["supply"]["AfterInitialStoneBuys"] = {
            **zero_wood_ais["supply"]["AfterInitialStoneBuys"], "Wood": 0,
        }
        save_json(path, zero_wood_ais)
        with self.assertRaisesRegex(ValueError, "positive wood at AfterInitialStoneBuys"):
            read_results(self.folder)

        # Delayed stone arriving during market/clearing (0 StoneBuyOrders) and delayed wood arriving without WoodBuyOrders pass cleanly.
        delayed_by_clear = {**original, "placements": [dict(p) for p in original["placements"]]}
        delayed_by_clear["supply"] = supply_record(
            wood_sells=0, clear_wood_sells=0, stone_buys=0, initial_stone_buys=0, wood_buys=0,
            before=stock(gold=10000, wood=25, stone=0, clock=250, tick=250, got_market=False),
            after_market=stock(gold=10000, wood=35, stone=30, clock=274, tick=274, got_market=True),
            after_clear=stock(gold=10000, wood=35, stone=30, clock=274, tick=274, got_market=True),
            after_initial_stone=stock(gold=10000, wood=35, stone=30, clock=274, tick=274, got_market=True),
            before_quiet=stock(gold=10000, wood=35, stone=30, clock=274, tick=274, got_market=True),
        )
        mkt = next(p for p in delayed_by_clear["placements"] if p["Role"] == "supply")
        mkt["IdleBefore"] = stock(gold=10000, wood=25, stone=0, clock=250, tick=250, got_market=False)
        mkt["Before"] = stock(gold=10000, wood=25, stone=0, clock=262, tick=262, got_market=False)
        mkt["After"] = stock(gold=10000, wood=35, stone=30, clock=274, tick=274, got_market=True)
        save_json(path, delayed_by_clear)
        res = read_results(self.folder)
        self.assertEqual(res[0]["forward"]["tower"], "accepted at matched debit")
        self.assertEqual(res[0]["supply"]["stoneBuyOrders"], 0)
        self.assertEqual(res[0]["supply"]["woodBuyOrders"], 0)

    def test_same_frame_stock_and_hud_reconciled_across_phase_and_placement_boundaries(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        original = read_json(path)

        # Supply ends at frame 562 with 30 stone; near-hovel IdleBefore starts at frame 562 with 40 stone -> REJECTED.
        shared_conflict = read_json(path)
        for p in shared_conflict["placements"]:
            if p["Role"] == "near-hovel":
                shift_placement(p, 574)  # IdleBefore at frame 562 (stone=40 != supply.After stone=30)
        save_json(path, shared_conflict)
        with self.assertRaisesRegex(ValueError, "share frame 562 with conflicting stock or HUD state"):
            read_results(self.folder)

        # Aligning near-hovel IdleBefore and Before at frame 562/574 with supply.After's exact stock/HUD passes cleanly.
        aligned = read_json(path)
        nh = next(p for p in aligned["placements"] if p["Role"] == "near-hovel")
        nh["IdleBefore"] = dict(aligned["supply"]["After"])
        nh["Before"] = {**aligned["supply"]["After"], "Clock": 574, "Tick": 574}
        nh["After"] = {**nh["Before"], "Wood": nh["Before"]["Wood"] - 6, "Clock": 586, "Tick": 586}
        save_json(path, aligned)
        self.assertEqual(read_results(self.folder)[0]["forward"]["tower"], "accepted at matched debit")

        # Missing StockpileCount HUD field on a snapshot must be rejected.
        missing_hud = read_json(path)
        missing_hud["supply"]["After"] = {k: v for k, v in original["supply"]["After"].items() if k != "StockpileCount"}
        save_json(path, missing_hud)
        with self.assertRaisesRegex(ValueError, "incomplete"):
            read_results(self.folder)

    def test_adjacent_stockpile_recovery_stops_once_delayed_stone_meets_target(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)
        stockpile_b = {"Id": 88, "Owner": 1, "Type": 10, "X": 355, "Y": 398, "Health": 200}

        # Failed first attempt during which stone rose from 0 to 30, followed by a second attempt starting at 30 -> REJECTED.
        fb_ais = stock(gold=10000, wood=0, stone=0, clock=322, tick=322, got_market=True)
        fb1 = fallback_placement("supply-stockpile", [352, 398], 322, 322, 334, None, gold=10000, wood=0, stone=0)
        fb1["After"] = stock(gold=10000, wood=0, stone=30, clock=334, tick=334, got_market=True)
        fb2 = fallback_placement("supply-stockpile-2", [355, 398], 334, 334, 346, stockpile_b, gold=10000, wood=0, stone=30)
        fb2["After"] = stock(gold=10000, wood=0, stone=30, clock=346, tick=346, got_market=True, stockpile_count=2)
        extra_attempt = read_json(path)
        for p in extra_attempt["placements"]:
            if p["Role"] != "supply":
                shift_placement(p, p["RequestTick"] + 64)
        extra_attempt["route"]["Samples"] = [[s[0] + 64, s[1], s[2]] for s in extra_attempt["route"]["Samples"]]
        extra_attempt["supply"] = supply_record(
            stone_buys=2, initial_stone_buys=2, post_stockpile_stone_buys=0, wood_buys=6,
            after_clear=stock(gold=10000, wood=0, stone=0, clock=298, tick=298, got_market=True),
            after_initial_stone=fb_ais,
            before_quiet=stock(gold=9880, wood=30, stone=30, clock=418, tick=418, got_market=True, stockpile_count=2),
            UsedAdjacentStockpileFallback=True, AdjacentStockpilePlaced=True,
        )
        extra_attempt["placements"] = [extra_attempt["placements"][0], fb1, fb2, *extra_attempt["placements"][1:]]
        extra_attempt["buildings"] = [stockpile_b, *original["buildings"]]
        save_json(path, extra_attempt)
        save_json(replica_path, {**original_replica, "buildings": extra_attempt["buildings"]})
        with self.assertRaisesRegex(ValueError, "supply-stockpile-2 despite already holding 30 >= 30 stone"):
            read_results(self.folder)

        # Preserving the failed first attempt that preceded delivery and stopping cleanly without a second attempt -> PASSES.
        stopped_cleanly = read_json(path)
        stopped_cleanly["placements"] = [p for p in extra_attempt["placements"] if p["Role"] != "supply-stockpile-2"]
        stopped_cleanly["buildings"] = original["buildings"]
        stopped_cleanly["supply"] = supply_record(
            stone_buys=2, initial_stone_buys=2, post_stockpile_stone_buys=0, wood_buys=6,
            after_clear=stock(gold=10000, wood=0, stone=0, clock=298, tick=298, got_market=True),
            after_initial_stone=fb_ais,
            before_quiet=stock(gold=9880, wood=30, stone=30, clock=406, tick=406, got_market=True),
            UsedAdjacentStockpileFallback=True, AdjacentStockpilePlaced=False,
        )
        save_json(path, stopped_cleanly)
        save_json(replica_path, original_replica)
        res = read_results(self.folder)
        self.assertEqual(res[0]["forward"]["tower"], "accepted at matched debit")
        self.assertTrue(res[0]["supply"]["usedAdjacentStockpileFallback"])
        self.assertFalse(res[0]["supply"]["adjacentStockpilePlaced"])

    def test_already_funded_starting_stock_must_take_no_order_skip_branch(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)

        # Supply starting at 30 stone and 55 wood claiming MarketRequired=True with a new market and clearing orders must fail.
        over_supplied_market = read_json(path)
        over_supplied_market["supply"]["Before"] = stock(gold=10000, wood=55, stone=30, clock=250, tick=250, got_market=False)
        mkt = next(p for p in over_supplied_market["placements"] if p["Role"] == "supply")
        mkt["IdleBefore"]["Stone"] = 30
        mkt["Before"]["Stone"] = 30
        mkt["After"]["Stone"] = 30
        over_supplied_market["supply"]["AfterMarket"]["Stone"] = 30
        over_supplied_market["supply"]["AfterClear"]["Stone"] = 30
        save_json(path, over_supplied_market)
        with self.assertRaisesRegex(ValueError, "starting stock already met targets.*no-order skip branch"):
            read_results(self.folder)

        # Already-funded top-up (Before.Stone=25 >= TargetStone=25) claiming MarketRequired=True with a 24-frame market build must fail.
        funded_top_market = read_json(path)
        funded_top_market["supply"] = original["supply"]
        funded_top_market["placements"] = [
            gated_placement(p, "insufficient_resources", "test gate")
            if p["Role"] == "forward-tower" else dict(p)
            for p in original["placements"]
            if p["Role"] != "supply"
        ]
        # Replace supply with already-funded no-market skip so no market existed yet, then inject a 24-frame market build on top-up.
        snap_funded = stock(gold=10000, wood=50, stone=40, clock=250, tick=250, got_market=False)
        funded_top_market["supply"] = supply_record(
            market_required=False, market_placed=False,
            before=snap_funded, after_market=snap_funded, after_clear=snap_funded,
            after_initial_stone=snap_funded, before_quiet=snap_funded, after=snap_funded,
            unused_sells=0, wood_sells=0, stone_buys=0, wood_buys=0,
        )
        top_mkt = market_placement(1, request_tick=682, clock=682, building_id=10)
        top_mkt["IdleBefore"]["Stone"] = 30
        top_mkt["Before"]["Stone"] = 30
        top_mkt["After"]["Stone"] = 30
        funded_top_market["placements"].insert(2, top_mkt)
        for p in funded_top_market["placements"]:
            if p["Role"] in ("forward-hovel", "route-granary", "route-orchard"):
                shift_placement(p, p["RequestTick"] + 300)
        funded_top_market["route"]["Samples"] = [[s[0] + 300, s[1], s[2]] for s in funded_top_market["route"]["Samples"]]
        rem = [p["Building"] for p in funded_top_market["placements"] if p.get("Building")]
        funded_top_market["buildings"] = rem
        funded_top_market["towerTopUp"] = supply_record(
            target_stone=10, min_wood=0,
            market_required=True, market_placed=True,
            unused_sells=0, wood_sells=0, stone_buys=0, wood_buys=0,
            before=dict(top_mkt["IdleBefore"]),
            after_market=dict(top_mkt["After"]),
            after_initial_stone=dict(top_mkt["After"]),
            after_clear=dict(top_mkt["After"]),
            before_quiet=dict(top_mkt["After"]),
        )
        save_json(path, funded_top_market)
        save_json(replica_path, {**original_replica, "buildings": rem})
        with self.assertRaisesRegex(ValueError, "already met TargetStone.*no-order skip branch"):
            read_results(self.folder)

    def test_zero_buy_top_up_withholds_forward_tower_while_submitted_tower_rejected(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)

        # Near tower leaves 5 stone against a 25-stone cost; top-up builds a new market during which stone rises
        # from 5 to 25 (0 StoneBuyOrders), followed by 3 valid quiet windows.
        snap_funded = stock(gold=10000, wood=50, stone=30, clock=250, tick=250, got_market=False)
        base = read_json(path)
        base["supply"] = supply_record(
            market_required=False, market_placed=False,
            before=snap_funded, after_market=snap_funded, after_clear=snap_funded,
            after_initial_stone=snap_funded, before_adj=snap_funded, before_quiet=snap_funded, after=snap_funded,
            unused_sells=0, wood_sells=0, stone_buys=0, wood_buys=0,
        )
        base["placements"] = [dict(p) for p in original["placements"] if p["Role"] != "supply"]
        nh = next(p for p in base["placements"] if p["Role"] == "near-hovel")
        nh["IdleBefore"] = {**nh["IdleBefore"], "GotMarket": False}
        nh["Before"] = {**nh["Before"], "GotMarket": False}
        nh["After"] = {**nh["After"], "GotMarket": False}
        nt = next(p for p in base["placements"] if p["Role"] == "near-tower")
        nt["IdleBefore"] = {**nt["IdleBefore"], "Stone": 30, "GotMarket": False}
        nt["Before"] = {**nt["Before"], "Stone": 30, "GotMarket": False}
        nt["After"] = {**nt["After"], "Stone": 5, "GotMarket": False}  # cost = 25 stone, leaves 5 < 25

        top_mkt = market_placement(1, request_tick=682, clock=682, building_id=10)
        top_mkt["IdleBefore"] = stock(gold=9000, wood=40, stone=5, clock=670, tick=670, got_market=False)
        top_mkt["Before"] = stock(gold=9000, wood=40, stone=5, clock=682, tick=682, got_market=False)
        top_mkt["After"] = stock(gold=9000, wood=35, stone=25, clock=694, tick=694, got_market=True)
        base["placements"].insert(2, top_mkt)

        top_samples = quiet_samples(top_mkt["After"], windows=3, quiet=True)  # 694 -> 886
        base["towerTopUp"] = supply_record(
            target_stone=25, min_wood=0,
            market_required=True, market_placed=True,
            unused_sells=0, wood_sells=0, stone_buys=0, wood_buys=0,
            before=dict(top_mkt["IdleBefore"]),
            after_market=dict(top_mkt["After"]),
            after_initial_stone=dict(top_mkt["After"]),
            after_clear=dict(top_mkt["After"]),
            before_adj=dict(top_mkt["After"]),
            before_quiet=dict(top_mkt["After"]),
            quiet_sample_list=top_samples,
            after=dict(top_samples[-1]),
        )
        for p in base["placements"]:
            if p["Role"] in ("forward-hovel", "forward-tower", "route-granary", "route-orchard"):
                shift_placement(p, p["RequestTick"] + 300)
        ft = next(p for p in base["placements"] if p["Role"] == "forward-tower")
        ft["IdleBefore"]["Stone"] = 25
        ft["Before"]["Stone"] = 25
        ft["After"]["Stone"] = 0
        base["route"]["Samples"] = [[s[0] + 300, s[1], s[2]] for s in base["route"]["Samples"]]
        base["buildings"] = [p["Building"] for p in base["placements"] if p.get("Building")]

        # Submitting forward-tower after a zero-buy top-up violates ForwardPadControl.IsTopUpFunded and must be rejected.
        save_json(path, base)
        save_json(replica_path, {**original_replica, "buildings": base["buildings"]})
        with self.assertRaisesRegex(ValueError, "valid funded stone top-up transition"):
            read_results(self.folder)

        # Withholding forward-tower after that genuine zero-buy top-up is preserved cleanly as inconclusive.
        withheld = read_json(path)
        withheld["placements"] = [
            gated_placement(p, "insufficient_resources", "stone top-up did not issue stone buys", before=top_samples[-1])
            if p["Role"] == "forward-tower" else p
            for p in withheld["placements"]
        ]
        withheld["buildings"] = [p["Building"] for p in withheld["placements"] if p.get("Building")]
        save_json(path, withheld)
        save_json(replica_path, {**original_replica, "buildings": withheld["buildings"]})
        res = read_results(self.folder)
        self.assertTrue(res[0]["forward"]["tower"].startswith("inconclusive:"))
        self.assertEqual(res[0]["towerTopUp"]["stoneBuyOrders"], 0)
        self.assertEqual(res[0]["towerTopUp"]["tickBeforeAdjacentStockpile"], 694)

    def test_before_adjacent_stockpile_reconciles_fallback_entry_after_retry_and_wood_trades(self):
        path = self.folder / "acting-1/local-1/seat-1.json"
        replica_path = self.folder / "acting-1/local-2/replica.json"
        original = read_json(path)
        original_replica = read_json(replica_path)

        # Case 1: Full-wood-clear retry ends at 0 stone (BeforeAdjacentStockpile.Stone=0) with UsedAdjacentStockpileFallback=False,
        # wood replenishment runs (obscuring BeforeQuietWait), and 30 stone arrives in window 1 of quiet wait -> REJECTED.
        omitted_fb = read_json(path)
        for p in omitted_fb["placements"]:
            if p["Role"] != "supply":
                shift_placement(p, p["RequestTick"] + 256)
        omitted_fb["route"]["Samples"] = [[s[0] + 256, s[1], s[2]] for s in omitted_fb["route"]["Samples"]]
        bq_zero_stone = stock(gold=10000, wood=30, stone=0, clock=430, tick=430, got_market=True)
        w1_stone = stock(gold=10000, wood=30, stone=30, clock=494, tick=494, got_market=True)
        wait_samples = [bq_zero_stone, *quiet_samples(w1_stone, windows=3, quiet=True)]
        omitted_fb["supply"] = supply_record(
            wood_sells=3, clear_wood_sells=1, fallback_wood_sells=2,
            stone_buys=4, initial_stone_buys=2, fallback_wood_stone_buys=2,
            wood_buys=6,
            after_clear=stock(gold=10000, wood=35, stone=0, clock=286, tick=286, got_market=True),
            after_initial_stone=stock(gold=10000, wood=35, stone=0, clock=310, tick=310, got_market=True),
            after_full_clear=stock(gold=10000, wood=0, stone=0, clock=334, tick=334, got_market=True),
            before_adj=stock(gold=10000, wood=0, stone=0, clock=358, tick=358, got_market=True),
            before_quiet=bq_zero_stone,
            quiet_sample_list=wait_samples,
            after=dict(wait_samples[-1]),
            UsedFullWoodClearFallback=True,
            UsedAdjacentStockpileFallback=False,
            AdjacentStockpilePlaced=False,
        )
        save_json(path, omitted_fb)
        with self.assertRaisesRegex(ValueError, "without entering UsedAdjacentStockpileFallback"):
            read_results(self.folder)

        # Case 2: Genuine below-target no-eligible-pad path (UsedAdjacentStockpileFallback=True, 0 attempts, wood buys follow) -> PASSES.
        valid_no_pad = read_json(path)
        valid_no_pad["supply"]["UsedAdjacentStockpileFallback"] = True
        save_json(path, valid_no_pad)
        ok_res = read_results(self.folder)
        self.assertEqual(ok_res[0]["forward"]["tower"], "accepted at matched debit")
        self.assertTrue(ok_res[0]["supply"]["usedAdjacentStockpileFallback"])
        self.assertFalse(ok_res[0]["supply"]["adjacentStockpilePlaced"])
        self.assertEqual(ok_res[0]["supply"]["tickBeforeAdjacentStockpile"], 358)

        # Case 3: Retry already reached 30 stone at BeforeAdjacentStockpile, yet claims UsedAdjacentStockpileFallback=True (0 pads) -> REJECTED.
        false_fb = read_json(path)
        false_fb["supply"]["BeforeAdjacentStockpile"] = stock(gold=10000, wood=0, stone=30, clock=358, tick=358, got_market=True)
        false_fb["supply"]["BeforeQuietWait"] = stock(gold=10000, wood=30, stone=30, clock=430, tick=430, got_market=True)
        false_fb_samples = quiet_samples(false_fb["supply"]["BeforeQuietWait"], windows=3, quiet=True)
        false_fb["supply"]["QuietSamples"] = false_fb_samples
        false_fb["supply"]["After"] = dict(false_fb_samples[-1])
        save_json(path, false_fb)
        with self.assertRaisesRegex(ValueError, "despite holding 30 >= 30 stone at BeforeAdjacentStockpile"):
            read_results(self.folder)

        # Case 4: Top-up post-clear buys leave 10 < 25 stone at BeforeAdjacentStockpile with UsedAdjacentStockpileFallback=False -> REJECTED.
        tu_base = read_json(path)
        tu_base["supply"] = original["supply"]
        tu_base["placements"] = [dict(p) for p in original["placements"]]
        nt = next(p for p in tu_base["placements"] if p["Role"] == "near-tower")
        nt["After"] = {**nt["After"], "Stone": 5}
        for p in tu_base["placements"]:
            if p["Role"] in ("forward-hovel", "forward-tower", "route-granary", "route-orchard"):
                shift_placement(p, p["RequestTick"] + 450)
        tu_base["route"]["Samples"] = [[s[0] + 450, s[1], s[2]] for s in tu_base["route"]["Samples"]]
        tu_bq = stock(gold=8900, wood=32, stone=10, clock=730, tick=730, got_market=True)
        tu_w1 = stock(gold=8900, wood=32, stone=25, clock=794, tick=794, got_market=True)
        tu_samples = [tu_bq, *quiet_samples(tu_w1, windows=3, quiet=True)]
        tu_base["towerTopUp"] = top_up_record(
            target_stone=25, before_stone=5, after_stone=25,
            stone_buys=4, initial_stone_buys=2, post_clear_stone_buys=2, unused_sells=1,
            after_clear_stone=10, before_adj_stone=10,
            quiet_sample_list=tu_samples,
            UsedAdjacentStockpileFallback=False,
        )
        tu_base["towerTopUp"]["BeforeQuietWait"] = tu_bq
        tu_base["towerTopUp"]["After"] = dict(tu_samples[-1])
        save_json(path, tu_base)
        save_json(replica_path, original_replica)
        with self.assertRaisesRegex(ValueError, "without entering UsedAdjacentStockpileFallback"):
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
