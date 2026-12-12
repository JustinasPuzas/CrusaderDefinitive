using System;
using System.Collections.Generic;
using System.Linq;

// Pure-C# tests for ForwardPadControl.cs. No game DLL is referenced or loaded.
internal static class ForwardPadControlTests
{
    private sealed class FakeStockpilePort : ISupplyPort
    {
        internal int PadCapacity = 48;
        internal int PadsPerStockpile = 4;
        internal int StockpileCount = 1;
        internal bool MarketBuilt;
        internal bool AllowMarket = true;
        internal bool AllowAdjacentStockpile = true;
        internal bool QuietSucceeds = true;
        internal bool BlockStoneUntilWoodZero;
        internal bool BlockStoneUntilExtraStockpile;
        internal bool DeliverWoodDuringInitialStoneBuy;
        internal bool DeliverStoneWhenWoodReachesZero;
        internal bool DeliverStoneOnStockpilePlacement;
        internal bool DeliverStoneOnFailedStockpileAttempt;
        internal int StockpileAttemptCount;
        internal bool IgnoreStoneBuys;
        internal bool StallHopsSell;
        internal int Gold = 10000;
        internal int Clock = 200;
        internal int Tick = 200;
        internal readonly Dictionary<int, int> Goods = new Dictionary<int, int>();
        internal readonly List<string> Log = new List<string>();

        internal FakeStockpilePort()
        {
            Goods[StockpileGoods.WoodPlanks] = 0;
            Goods[StockpileGoods.StoneBlocks] = 0;
            Goods[StockpileGoods.RawHops] = 0;
            Goods[StockpileGoods.IronIngots] = 0;
            Goods[StockpileGoods.PitchRaw] = 0;
            Goods[StockpileGoods.PitchRefined] = 0;
            Goods[StockpileGoods.RawWheat] = 0;
            Goods[StockpileGoods.Ale] = 0;
            Goods[StockpileGoods.Flour] = 0;
            Goods[StockpileGoods.WoodLogs] = 0;
        }

        private int Get(int id)
        {
            int v;
            return Goods.TryGetValue(id, out v) ? v : 0;
        }

        private int OccupiedPads()
        {
            int total = 0;
            foreach (var kv in Goods) {
                if (kv.Value > 0)
                    total += (kv.Value + PadCapacity - 1) / PadCapacity;
            }
            return total;
        }

        private int TotalPads()
        {
            return StockpileCount * PadsPerStockpile;
        }

        public StockSnapshot ReadStock()
        {
            return new StockSnapshot {
                Gold = Gold,
                Wood = Get(StockpileGoods.WoodPlanks),
                Stone = Get(StockpileGoods.StoneBlocks),
                WoodLogs = Get(StockpileGoods.WoodLogs),
                Hops = Get(StockpileGoods.RawHops),
                Iron = Get(StockpileGoods.IronIngots),
                PitchRaw = Get(StockpileGoods.PitchRaw),
                PitchRefined = Get(StockpileGoods.PitchRefined),
                Wheat = Get(StockpileGoods.RawWheat),
                Ale = Get(StockpileGoods.Ale),
                Flour = Get(StockpileGoods.Flour),
                Population = 8,
                FreePeasants = 8,
                Clock = Clock,
                Tick = Tick,
                GotMarket = MarketBuilt,
                StoneBuyCost = 70,
                StoneBuyAmount = 5,
                StartingGoodsLevel = 3,
                StockpileCount = StockpileCount
            };
        }

        public bool WaitForQuietStock(out StockSnapshot[] samples)
        {
            var recorded = new List<StockSnapshot>();
            recorded.Add(ReadStock());
            int windows = QuietSucceeds ? ForwardPadControl.QuietWindowsRequired : ForwardPadControl.QuietMaxWindows;
            for (int i = 0; i < windows; i++) {
                Tick += ForwardPadControl.QuietWindowTicks;
                if (QuietSucceeds) {
                    Clock += ForwardPadControl.QuietWindowTicks;
                } else {
                    Clock += (i % 2 == 0) ? ForwardPadControl.QuietWindowTicks : 0;
                }
                recorded.Add(ReadStock());
            }
            samples = recorded.ToArray();
            Log.Add("wait-quiet");
            return QuietSucceeds;
        }

        public bool PlaceMarket()
        {
            Clock += 24;
            Tick += 24;
            Log.Add("place-market");
            if (!AllowMarket || Get(StockpileGoods.WoodPlanks) < 5) return false;
            Goods[StockpileGoods.WoodPlanks] -= 5;
            MarketBuilt = true;
            return true;
        }

        public bool PlaceAdjacentStockpile(int targetStone)
        {
            for (int candidate = 0; candidate < 2; candidate++) {
                if (ReadStock().Stone >= targetStone)
                    return false;
                StockpileAttemptCount++;
                Clock += 12;
                Tick += 12;
                Log.Add("place-stockpile");
                if (DeliverStoneOnFailedStockpileAttempt) {
                    Goods[StockpileGoods.StoneBlocks] = Math.Max(Get(StockpileGoods.StoneBlocks), targetStone);
                    continue;
                }
                if (!AllowAdjacentStockpile) return false;
                StockpileCount++;
                if (DeliverStoneOnStockpilePlacement)
                    Goods[StockpileGoods.StoneBlocks] = Math.Max(Get(StockpileGoods.StoneBlocks), targetStone);
                return true;
            }
            return false;
        }

        public void Sell(int goodsId)
        {
            Clock += 12;
            Tick += 12;
            Log.Add("sell:" + goodsId);
            if (!MarketBuilt) return;
            if (StallHopsSell && goodsId == StockpileGoods.RawHops) return;
            int current = Get(goodsId);
            if (current <= 0) return;
            int sold = Math.Min(5, current);
            Goods[goodsId] = current - sold;
            Gold += sold * 4;
            if (DeliverStoneWhenWoodReachesZero && goodsId == StockpileGoods.WoodPlanks && Goods[goodsId] == 0)
                Goods[StockpileGoods.StoneBlocks] = Math.Max(Get(StockpileGoods.StoneBlocks), 30);
        }

        public void Buy(int goodsId)
        {
            Clock += 12;
            Tick += 12;
            Log.Add("buy:" + goodsId);
            if (!MarketBuilt) return;
            if (goodsId == StockpileGoods.StoneBlocks) {
                if (DeliverWoodDuringInitialStoneBuy && Get(StockpileGoods.WoodPlanks) == 0)
                    Goods[StockpileGoods.WoodPlanks] = 10;
                if (IgnoreStoneBuys) return;
                if (BlockStoneUntilWoodZero && Get(StockpileGoods.WoodPlanks) > 0) return;
                if (BlockStoneUntilExtraStockpile && StockpileCount < 2) return;
            }
            int batch = 5;
            int cost = goodsId == StockpileGoods.StoneBlocks ? 70 : 20;
            if (Gold < cost) return;
            int current = Get(goodsId);
            int padsBefore = OccupiedPads();
            int padsWithGood = current > 0 ? (current + PadCapacity - 1) / PadCapacity : 0;
            int padsAfterGood = (current + batch + PadCapacity - 1) / PadCapacity;
            if (padsBefore - padsWithGood + padsAfterGood > TotalPads()) return;
            Goods[goodsId] = current + batch;
            Gold -= cost;
        }
    }

    private static StockSnapshot[] MakeQuietSamples(StockSnapshot start, int windows)
    {
        var list = new List<StockSnapshot>();
        list.Add(start);
        for (int i = 1; i <= windows; i++) {
            list.Add(new StockSnapshot {
                Gold = start.Gold,
                Wood = start.Wood,
                Stone = start.Stone,
                WoodLogs = start.WoodLogs,
                Hops = start.Hops,
                Iron = start.Iron,
                PitchRaw = start.PitchRaw,
                PitchRefined = start.PitchRefined,
                Wheat = start.Wheat,
                Ale = start.Ale,
                Flour = start.Flour,
                Population = start.Population,
                FreePeasants = start.FreePeasants,
                Clock = start.Clock + i * ForwardPadControl.QuietWindowTicks,
                Tick = start.Tick + i * ForwardPadControl.QuietWindowTicks,
                GotMarket = start.GotMarket,
                StoneBuyCost = start.StoneBuyCost,
                StoneBuyAmount = start.StoneBuyAmount,
                StartingGoodsLevel = start.StartingGoodsLevel,
                StockpileCount = start.StockpileCount
            });
        }
        return list.ToArray();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static int Main()
    {
        TestFullWoodStockpileTrimsAndFundsStone();
        TestMixedStartingGoodsClearedBeforeStonePurchase();
        TestFullWoodClearFallbackWhenTrimNotEnough();
        TestAdjacentStockpileFallbackWhenClearingBlocked();
        TestDelayedStoneArrivalDuringRecoveryAllowsZeroRetryBuys();
        TestDelayedWoodDeliveryAndStockpileStopOnTarget();
        TestUnfundedStoneReportsFailureAndStops();
        TestStallGuardStopsUnresponsiveSell();
        TestTopUpStoneWhenNearTowerCostExceedsRemainder();
        TestIsTopUpFundedRequiresRealTransition();
        TestCanAttemptNearControlsRequiresFundedSupply();
        TestVerifyControlRequiresStoneDebitAndOwnership();
        TestVerifyControlEnforcesGeometryPadAndTick();
        TestCanCompareForwardGatesOnControlAndRemainingStone();
        TestCanCompareForwardTowerRequiresCompletedHovelWindow();
        TestAdjacentStockpileCandidatesAvoidReservedPads();
        Console.WriteLine("All 16 ForwardPadControl pure-C# checks passed.");
        return 0;
    }

    private static int[][] TowerFootprint(int cx, int cy)
    {
        var cells = new List<int[]>();
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
                cells.Add(new[] { cx + dx, cy + dy });
        return cells.ToArray();
    }

    private static void TestFullWoodStockpileTrimsAndFundsStone()
    {
        var port = new FakeStockpilePort();
        port.Goods[StockpileGoods.WoodPlanks] = 192; // 4 full pads of 48 wood!
        var report = ForwardPadSupply.Fund(port, 30, 30, 35);
        Require(report.MarketRequired && report.MarketPlaced, "Expected market to be placed.");
        Require(report.Funded && report.FundedStone && report.FundedWood, "Expected supply to succeed.");
        Require(report.After.Stone >= 30, "Expected at least 30 stone, got " + report.After.Stone);
        Require(report.After.Wood >= 30 && report.After.Wood <= 35, "Expected wood trimmed into [30,35], got " + report.After.Wood);
        Require(report.WoodSellOrders > 0 && report.StoneBuyOrders >= 6, "Expected wood sells and stone buys.");
        Require(!report.UsedFullWoodClearFallback && !report.UsedAdjacentStockpileFallback, "Should not need fallbacks.");
        Require(report.AfterFullWoodClear == null, "AfterFullWoodClear must be null when full-wood-clear did not run.");
        Require(ForwardPadControl.HasOrderedSupplyStages(report), "Expected valid ordered stages on normal supply.");
    }

    private static void TestMixedStartingGoodsClearedBeforeStonePurchase()
    {
        var port = new FakeStockpilePort();
        port.Goods[StockpileGoods.WoodPlanks] = 40;
        port.Goods[StockpileGoods.RawHops] = 12;
        port.Goods[StockpileGoods.IronIngots] = 10;
        port.Goods[StockpileGoods.PitchRaw] = 8; // 4 pads occupied (Wood, Hops, Iron, Pitch)
        var report = ForwardPadSupply.Fund(port, 30, 30, 35);
        Require(report.Funded && report.After.Stone >= 30 && report.After.Wood >= 30,
            "Expected clearing unused stockpile goods to free pads for stone.");
        Require(report.After.Hops == 0 && report.After.Iron == 0 && report.After.PitchRaw == 0,
            "Expected unused stockpile goods cleared to zero.");
        Require(report.ClearedGoods["Hops"] == 12 && report.ClearedGoods["Iron"] == 10 && report.ClearedGoods["PitchRaw"] == 8,
            "Expected cleared goods amounts logged.");
        Require(!report.UsedAdjacentStockpileFallback, "Should not need extra stockpile.");
    }

    private static void TestFullWoodClearFallbackWhenTrimNotEnough()
    {
        var port = new FakeStockpilePort();
        port.Goods[StockpileGoods.WoodPlanks] = 60;
        port.BlockStoneUntilWoodZero = true;
        var report = ForwardPadSupply.Fund(port, 30, 30, 35);
        Require(report.UsedFullWoodClearFallback, "Expected full-wood-clear fallback to activate.");
        Require(report.AfterFullWoodClear != null && report.AfterFullWoodClear.Stone < 30,
            "Expected AfterFullWoodClear recorded before retry stone buys.");
        Require(ForwardPadControl.HasOrderedSupplyStages(report), "Expected valid ordered stages with AfterFullWoodClear.");
        Require(report.ClearWoodSellOrders > 0 && report.FallbackWoodSellOrders > 0
            && report.ClearWoodSellOrders + report.FallbackWoodSellOrders == report.WoodSellOrders,
            "Expected clear and fallback wood sells to sum to WoodSellOrders.");
        Require(report.InitialStoneBuyOrders > 0 && report.FallbackWoodStoneBuyOrders > 0
            && report.InitialStoneBuyOrders + report.FallbackWoodStoneBuyOrders == report.StoneBuyOrders,
            "Expected initial and fallback stone buys to sum to StoneBuyOrders.");
        Require(report.Funded && report.After.Stone >= 30 && report.After.Wood >= 30,
            "Expected stone funded and wood replenished after full-wood-clear fallback.");
        Require(report.WoodBuyOrders >= 6, "Expected wood replenished back to >= 30.");
    }

    private static void TestAdjacentStockpileFallbackWhenClearingBlocked()
    {
        var port = new FakeStockpilePort();
        port.Goods[StockpileGoods.WoodPlanks] = 40;
        port.BlockStoneUntilExtraStockpile = true;
        var report = ForwardPadSupply.Fund(port, 30, 30, 35);
        Require(report.UsedAdjacentStockpileFallback && report.AdjacentStockpilePlaced,
            "Expected adjacent stockpile fallback to succeed.");
        Require(report.InitialStoneBuyOrders > 0 && report.PostStockpileStoneBuyOrders > 0
            && report.InitialStoneBuyOrders + report.FallbackWoodStoneBuyOrders + report.PostStockpileStoneBuyOrders == report.StoneBuyOrders,
            "Expected initial, fallback, and post-stockpile stone buys to sum to StoneBuyOrders.");
        Require(report.Funded && report.After.Stone >= 30 && report.After.Wood >= 30,
            "Expected stone and wood funded after adjacent stockpile fallback.");
    }

    private static void TestDelayedStoneArrivalDuringRecoveryAllowsZeroRetryBuys()
    {
        // Case 1: stone arrives during SellWoodDownTo(0) before the retry stone buy pass.
        var fullClearPort = new FakeStockpilePort();
        fullClearPort.Goods[StockpileGoods.WoodPlanks] = 40;
        fullClearPort.BlockStoneUntilWoodZero = true;
        fullClearPort.DeliverStoneWhenWoodReachesZero = true;
        var fullClearReport = ForwardPadSupply.Fund(fullClearPort, 30, 30, 35);
        Require(fullClearReport.UsedFullWoodClearFallback && !fullClearReport.UsedAdjacentStockpileFallback,
            "Expected full-wood-clear recovery without needing an extra stockpile.");
        Require(fullClearReport.AfterFullWoodClear != null && fullClearReport.AfterFullWoodClear.Stone >= 30,
            "Expected AfterFullWoodClear to capture delayed stone arrival before retry.");
        Require(fullClearReport.InitialStoneBuyOrders == 2 && fullClearReport.FallbackWoodStoneBuyOrders == 0,
            "Expected zero retry stone buys once delayed stone reached target during wood clearing.");
        Require(fullClearReport.Funded && ForwardPadControl.HasOrderedSupplyStages(fullClearReport),
            "Expected full-wood-clear zero-retry-buy recovery to pass stage and quiet validation.");
        Require(ForwardPadControl.CanAttemptNearTower(fullClearReport, fullClearReport.After).Allowed,
            "Expected near-tower allowed after delayed stone arrival during full-wood-clear recovery.");

        // Case 2: stone arrives during the 12-frame adjacent stockpile placement before retry buys.
        var stockpilePort = new FakeStockpilePort();
        stockpilePort.Goods[StockpileGoods.WoodPlanks] = 40;
        stockpilePort.BlockStoneUntilExtraStockpile = true;
        stockpilePort.DeliverStoneOnStockpilePlacement = true;
        var stockpileReport = ForwardPadSupply.Fund(stockpilePort, 30, 30, 35);
        Require(stockpileReport.UsedAdjacentStockpileFallback && stockpileReport.AdjacentStockpilePlaced,
            "Expected adjacent stockpile fallback to place a stockpile.");
        Require(stockpileReport.PostStockpileStoneBuyOrders == 0,
            "Expected zero post-stockpile stone buys when stone reached target during stockpile build.");
        Require(stockpileReport.Funded && ForwardPadControl.HasOrderedSupplyStages(stockpileReport),
            "Expected adjacent-stockpile zero-retry-buy recovery to pass stage and quiet validation.");
        Require(ForwardPadControl.CanAttemptNearTower(stockpileReport, stockpileReport.After).Allowed,
            "Expected near-tower allowed after delayed stone arrival during stockpile placement.");
    }

    private static void TestDelayedWoodDeliveryAndStockpileStopOnTarget()
    {
        // Case 1: AfterClear has 0 wood, wood arrives during initial stone buys -> AfterInitialStoneBuys records Wood > 0,
        // full-wood clear runs and delayed 30 stone arrives during recovery sell -> zero retry stone buys.
        var port = new FakeStockpilePort();
        port.MarketBuilt = true;
        port.Goods[StockpileGoods.WoodPlanks] = 0;
        port.BlockStoneUntilWoodZero = true;
        port.DeliverWoodDuringInitialStoneBuy = true;
        port.DeliverStoneWhenWoodReachesZero = true;
        var report = ForwardPadSupply.Fund(port, 30, 30, 35);
        Require(report.AfterClear.Wood == 0 && report.AfterInitialStoneBuys != null && report.AfterInitialStoneBuys.Wood > 0,
            "Expected AfterInitialStoneBuys to capture wood delivered during initial stone buys.");
        Require(report.UsedFullWoodClearFallback && report.AfterFullWoodClear != null && report.AfterFullWoodClear.Stone >= 30,
            "Expected full-wood-clear fallback triggered by AfterInitialStoneBuys.Wood > 0.");
        Require(report.FallbackWoodStoneBuyOrders == 0 && !report.UsedAdjacentStockpileFallback,
            "Expected zero retry buys after delayed stone arrival during recovery wood sell.");
        Require(report.Funded && ForwardPadControl.HasOrderedSupplyStages(report, false),
            "Expected delayed-wood full-wood-clear recovery to pass stage validation.");
        Require(ForwardPadControl.CanAttemptNearTower(report, report.After).Allowed,
            "Expected near-tower allowed after delayed-wood recovery.");

        // Case 2: first stockpile attempt fails while delayed stone reaches target -> stops without issuing a second attempt.
        var stopPort = new FakeStockpilePort();
        stopPort.Goods[StockpileGoods.WoodPlanks] = 40;
        stopPort.BlockStoneUntilExtraStockpile = true;
        stopPort.DeliverStoneOnFailedStockpileAttempt = true;
        var stopReport = ForwardPadSupply.Fund(stopPort, 30, 30, 35);
        Require(stopReport.UsedAdjacentStockpileFallback && !stopReport.AdjacentStockpilePlaced,
            "Expected adjacent stockpile fallback to stop without placing a second stockpile.");
        Require(stopPort.StockpileAttemptCount == 1 && stopReport.PostStockpileStoneBuyOrders == 0,
            "Expected exactly 1 failed stockpile attempt and 0 post-stockpile buys once target stone arrived.");
        Require(stopReport.Funded && ForwardPadControl.HasOrderedSupplyStages(stopReport, false),
            "Expected stopped stockpile recovery to pass stage and quiet validation.");
        Require(ForwardPadControl.CanAttemptNearTower(stopReport, stopReport.After).Allowed,
            "Expected near-tower allowed after failed attempt preceded delayed stone delivery.");

        // Case 3: SameState must detect conflicting StockpileCount on the same frame.
        var s1 = new StockSnapshot { Gold = 100, Wood = 35, Stone = 30, Clock = 334, Tick = 334, GotMarket = true, StockpileCount = 1 };
        var s2 = new StockSnapshot { Gold = 100, Wood = 35, Stone = 30, Clock = 334, Tick = 334, GotMarket = true, StockpileCount = 9 };
        Require(!s1.SameState(s2), "SameState must reject differing StockpileCount on the same frame.");
    }

    private static void TestUnfundedStoneReportsFailureAndStops()
    {
        var port = new FakeStockpilePort();
        port.Goods[StockpileGoods.WoodPlanks] = 40;
        port.IgnoreStoneBuys = true;
        var report = ForwardPadSupply.Fund(port, 30, 30, 35);
        Require(!report.Funded && !report.FundedStone, "Expected unfunded supply when stone stays at 0.");
        Require(report.After.Stone == 0, "Expected stone still 0.");
        Require(!String.IsNullOrEmpty(report.FailureReason), "Expected diagnostic failure reason.");
        Require(report.StoneBuyOrders <= 10, "Expected stall guards to avoid burning excessive frames; got " + report.StoneBuyOrders);
    }

    private static void TestStallGuardStopsUnresponsiveSell()
    {
        var port = new FakeStockpilePort();
        port.Goods[StockpileGoods.WoodPlanks] = 80;
        port.Goods[StockpileGoods.RawHops] = 5;
        port.StallHopsSell = true;
        var report = ForwardPadSupply.Fund(port, 30, 30, 35);
        Require(report.StalledGoods.Contains("Hops"), "Expected stalled hops clear recorded.");
        Require(report.Funded && report.After.Stone >= 30, "Expected wood trim still freed pads for stone.");
    }

    private static void TestTopUpStoneWhenNearTowerCostExceedsRemainder()
    {
        var port = new FakeStockpilePort();
        port.MarketBuilt = true;
        port.Goods[StockpileGoods.WoodPlanks] = 30;
        port.Goods[StockpileGoods.StoneBlocks] = 5;
        var report = ForwardPadSupply.TopUpStone(port, 15, true);
        Require(report.Funded && report.After.Stone >= 15, "Expected stone top-up to reach 15.");
        Require(report.QuietAfterSupply, "Expected quiet stock wait after top-up.");
        Require(report.BeforeAdjacentStockpile != null
            && report.AfterClear.Tick <= report.BeforeAdjacentStockpile.Tick
            && report.BeforeAdjacentStockpile.Tick <= report.BeforeQuietWait.Tick,
            "Expected BeforeAdjacentStockpile recorded between AfterClear and BeforeQuietWait.");
        Require(report.BeforeQuietWait != null && report.AfterClear.Tick <= report.BeforeQuietWait.Tick
            && report.After.Tick - report.BeforeQuietWait.Tick == 192
            && report.QuietSamples != null && report.QuietSamples.Length == 4,
            "Expected BeforeQuietWait and 4 quiet samples (3 x 64-frame windows).");
        Require(report.InitialStoneBuyOrders == report.StoneBuyOrders && report.PostClearStoneBuyOrders == 0,
            "Expected direct top-up buys accounted under InitialStoneBuyOrders.");
        Require(ForwardPadControl.IsTopUpFunded(report, 15), "Expected real top-up transition to pass IsTopUpFunded.");
    }

    private static void TestIsTopUpFundedRequiresRealTransition()
    {
        var equalClockNoGain = new SupplyReport {
            TargetStone = 25,
            Funded = true,
            FundedStone = true,
            QuietAfterSupply = true,
            Before = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 5, Clock = 530 },
            AfterMarket = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 5, Clock = 530 },
            AfterClear = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 5, Clock = 530 },
            After = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 25, Clock = 530 }
        };
        Require(!ForwardPadControl.IsTopUpFunded(equalClockNoGain, 25),
            "Equal-clock top-up must fail IsTopUpFunded.");

        var zeroGain = new SupplyReport {
            TargetStone = 25,
            Funded = true,
            FundedStone = true,
            QuietAfterSupply = true,
            Before = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 25, Clock = 530 },
            AfterMarket = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 25, Clock = 530 },
            AfterClear = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 25, Clock = 535 },
            After = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 25, Clock = 542 }
        };
        Require(!ForwardPadControl.IsTopUpFunded(zeroGain, 25),
            "Zero-gain / no-shortage top-up must fail IsTopUpFunded.");

        var missingStage = new SupplyReport {
            TargetStone = 25,
            Funded = true,
            FundedStone = true,
            QuietAfterSupply = true,
            Before = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 5, Clock = 530 },
            AfterMarket = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 5, Clock = 530 },
            AfterClear = null,
            After = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 25, Clock = 542 }
        };
        Require(!ForwardPadControl.IsTopUpFunded(missingStage, 25),
            "Top-up missing AfterClear stage snapshot must fail IsTopUpFunded.");

        var validBeforeQuiet = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 25, Clock = 580, Tick = 580, GotMarket = true };
        var validQuietSamples = MakeQuietSamples(validBeforeQuiet, 3);
        var valid = new SupplyReport {
            TargetStone = 25,
            MarketRequired = false,
            MarketPlaced = true,
            Funded = true,
            FundedStone = true,
            QuietAfterSupply = true,
            StoneBuyOrders = 4,
            InitialStoneBuyOrders = 4,
            Before = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 5, Clock = 532, Tick = 532, GotMarket = true },
            AfterMarket = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 5, Clock = 532, Tick = 532, GotMarket = true },
            AfterInitialStoneBuys = validBeforeQuiet,
            AfterClear = validBeforeQuiet,
            BeforeAdjacentStockpile = validBeforeQuiet,
            BeforeQuietWait = validBeforeQuiet,
            After = validQuietSamples[3],
            QuietSamples = validQuietSamples
        };
        Require(ForwardPadControl.IsTopUpFunded(valid, 25),
            "Funded stone top-up with positive stone gain, ordered stages, buy orders, valid quiet samples, and clock/tick advance must pass.");

        var missingBeforeAdj = new SupplyReport {
            TargetStone = 25,
            MarketRequired = false,
            MarketPlaced = true,
            Funded = true,
            FundedStone = true,
            QuietAfterSupply = true,
            StoneBuyOrders = 4,
            InitialStoneBuyOrders = 4,
            Before = valid.Before,
            AfterMarket = valid.AfterMarket,
            AfterInitialStoneBuys = valid.AfterInitialStoneBuys,
            AfterClear = valid.AfterClear,
            BeforeAdjacentStockpile = null,
            BeforeQuietWait = valid.BeforeQuietWait,
            After = valid.After,
            QuietSamples = valid.QuietSamples
        };
        Require(!ForwardPadControl.IsTopUpFunded(missingBeforeAdj, 25),
            "Top-up missing BeforeAdjacentStockpile stage snapshot must fail IsTopUpFunded.");

        var badCadence = new SupplyReport {
            TargetStone = 25,
            MarketRequired = false,
            MarketPlaced = true,
            Funded = true,
            FundedStone = true,
            QuietAfterSupply = true,
            StoneBuyOrders = 4,
            InitialStoneBuyOrders = 4,
            Before = valid.Before,
            AfterMarket = valid.AfterMarket,
            AfterInitialStoneBuys = valid.AfterInitialStoneBuys,
            AfterClear = valid.AfterClear,
            BeforeAdjacentStockpile = valid.BeforeAdjacentStockpile,
            BeforeQuietWait = valid.BeforeQuietWait,
            After = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 25, Clock = 773, Tick = 773, GotMarket = true },
            QuietSamples = new[] {
                validQuietSamples[0], validQuietSamples[1], validQuietSamples[2],
                new StockSnapshot { Gold = 5000, Wood = 30, Stone = 25, Clock = 773, Tick = 773, GotMarket = true }
            }
        };
        Require(!ForwardPadControl.IsTopUpFunded(badCadence, 25),
            "193-frame off-cadence quiet wait must fail IsTopUpFunded.");

        var missingBeforeQuiet = new SupplyReport {
            TargetStone = 25,
            Funded = true,
            FundedStone = true,
            QuietAfterSupply = true,
            StoneBuyOrders = 4,
            Before = valid.Before,
            AfterMarket = valid.AfterMarket,
            AfterClear = valid.AfterClear,
            BeforeQuietWait = null,
            After = valid.After
        };
        Require(!ForwardPadControl.IsTopUpFunded(missingBeforeQuiet, 25),
            "Top-up missing BeforeQuietWait stage snapshot must fail IsTopUpFunded.");

        var zeroFrame = new SupplyReport {
            TargetStone = 25,
            Funded = true,
            FundedStone = true,
            QuietAfterSupply = true,
            StoneBuyOrders = 4,
            Before = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 5, Clock = 530, Tick = 530 },
            AfterMarket = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 5, Clock = 532, Tick = 530 },
            AfterClear = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 15, Clock = 536, Tick = 530 },
            BeforeQuietWait = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 25, Clock = 538, Tick = 530 },
            After = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 25, Clock = 542, Tick = 530 }
        };
        Require(!ForwardPadControl.IsTopUpFunded(zeroFrame, 25),
            "Zero-frame top-up must fail IsTopUpFunded.");

        var zeroBuysAfterMarket = new StockSnapshot { Gold = 5000, Wood = 30, Stone = 25, Clock = 556, Tick = 556, GotMarket = true };
        var zeroBuysSamples = MakeQuietSamples(zeroBuysAfterMarket, 3);
        var zeroBuys = new SupplyReport {
            TargetStone = 25,
            MarketRequired = true,
            MarketPlaced = true,
            Funded = true,
            FundedStone = true,
            QuietAfterSupply = true,
            StoneBuyOrders = 0,
            Before = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 5, Clock = 532, Tick = 532, GotMarket = false },
            AfterMarket = zeroBuysAfterMarket,
            AfterInitialStoneBuys = zeroBuysAfterMarket,
            AfterClear = zeroBuysAfterMarket,
            BeforeAdjacentStockpile = zeroBuysAfterMarket,
            BeforeQuietWait = zeroBuysAfterMarket,
            After = zeroBuysSamples[3],
            QuietSamples = zeroBuysSamples
        };
        Require(ForwardPadControl.HasOrderedSupplyStages(zeroBuys, true),
            "Zero-buy top-up where stone arrived during market build still has valid ordered stages.");
        Require(!ForwardPadControl.IsTopUpFunded(zeroBuys, 25),
            "Top-up with zero StoneBuyOrders must fail IsTopUpFunded even with ordered stages and quiet samples.");
    }

    private static void TestCanAttemptNearControlsRequiresFundedSupply()
    {
        var underfundedBeforeQuiet = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 20, Clock = 558, Tick = 558, GotMarket = true };
        var underfundedSamples = MakeQuietSamples(underfundedBeforeQuiet, 3);
        var underfundedStone = new SupplyReport {
            TargetStone = 30,
            MinWood = 30,
            MarketRequired = true,
            MarketPlaced = true,
            QuietAfterSupply = true,
            FundedWood = true,
            FundedStone = false,
            Funded = false,
            StoneBuyOrders = 4,
            InitialStoneBuyOrders = 4,
            Before = new StockSnapshot { Gold = 10000, Wood = 192, Stone = 0, Clock = 450, Tick = 450, GotMarket = false },
            AfterMarket = new StockSnapshot { Gold = 10000, Wood = 187, Stone = 0, Clock = 474, Tick = 474, GotMarket = true },
            AfterClear = new StockSnapshot { Gold = 10000, Wood = 35, Stone = 0, Clock = 510, Tick = 510, GotMarket = true },
            AfterInitialStoneBuys = underfundedBeforeQuiet,
            BeforeAdjacentStockpile = underfundedBeforeQuiet,
            BeforeQuietWait = underfundedBeforeQuiet,
            After = underfundedSamples[3],
            QuietSamples = underfundedSamples
        };
        var nearTowerDenied = ForwardPadControl.CanAttemptNearTower(underfundedStone, underfundedStone.After);
        Require(!nearTowerDenied.Allowed && nearTowerDenied.Code == GateCodes.SupplyUnfunded
            && nearTowerDenied.Reason.Contains("stone"),
            "Near tower must be gated when stone supply did not reach target even if >= 10.");
        var nearHovelAllowed = ForwardPadControl.CanAttemptNearHovel(underfundedStone, underfundedStone.After);
        Require(nearHovelAllowed.Allowed && nearHovelAllowed.Code == null && nearHovelAllowed.Reason == null,
            "Near hovel may proceed when wood supply reached target and stocks are quiet.");

        var fundedBeforeQuiet = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 30, Clock = 582, Tick = 582, GotMarket = true };
        var fundedSamples = MakeQuietSamples(fundedBeforeQuiet, 3);
        var fullyFunded = new SupplyReport {
            TargetStone = 30,
            MinWood = 30,
            MarketRequired = true,
            MarketPlaced = true,
            QuietAfterSupply = true,
            FundedWood = true,
            FundedStone = true,
            Funded = true,
            StoneBuyOrders = 6,
            InitialStoneBuyOrders = 6,
            Before = new StockSnapshot { Gold = 10000, Wood = 192, Stone = 0, Clock = 450, Tick = 450, GotMarket = false },
            AfterMarket = new StockSnapshot { Gold = 10000, Wood = 187, Stone = 0, Clock = 474, Tick = 474, GotMarket = true },
            AfterClear = new StockSnapshot { Gold = 10000, Wood = 35, Stone = 0, Clock = 510, Tick = 510, GotMarket = true },
            AfterInitialStoneBuys = fundedBeforeQuiet,
            BeforeAdjacentStockpile = fundedBeforeQuiet,
            BeforeQuietWait = fundedBeforeQuiet,
            After = fundedSamples[3],
            QuietSamples = fundedSamples
        };
        var nearTowerAllowed = ForwardPadControl.CanAttemptNearTower(fullyFunded, fullyFunded.After);
        Require(nearTowerAllowed.Allowed && nearTowerAllowed.Code == null && nearTowerAllowed.Reason == null,
            "Near tower should proceed when stone supply reached target and stocks are quiet.");

        var missingMarketStage = new SupplyReport {
            TargetStone = 30,
            MinWood = 30,
            MarketRequired = true,
            MarketPlaced = true,
            QuietAfterSupply = true,
            FundedWood = true,
            FundedStone = true,
            Funded = true,
            StoneBuyOrders = 6,
            InitialStoneBuyOrders = 6,
            Before = fullyFunded.Before,
            AfterMarket = null,
            AfterClear = fullyFunded.AfterClear,
            AfterInitialStoneBuys = fullyFunded.AfterInitialStoneBuys,
            BeforeAdjacentStockpile = fullyFunded.BeforeAdjacentStockpile,
            BeforeQuietWait = fullyFunded.BeforeQuietWait,
            After = fullyFunded.After,
            QuietSamples = fullyFunded.QuietSamples
        };
        var missingStageDecision = ForwardPadControl.CanAttemptNearTower(missingMarketStage, fullyFunded.After);
        Require(!missingStageDecision.Allowed && missingStageDecision.Code == GateCodes.SupplyUnfunded,
            "Near tower must fail if supply report is missing AfterMarket stage snapshot.");

        var belowTargetCurrent = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 25, Clock = 780, Tick = 780, GotMarket = true };
        var belowTargetDecision = ForwardPadControl.CanAttemptNearTower(fullyFunded, belowTargetCurrent);
        Require(!belowTargetDecision.Allowed && belowTargetDecision.Code == GateCodes.SupplyUnfunded
            && belowTargetDecision.Reason.Contains("stone"),
            "Near tower must fail if live stone dropped below target.");

        var missingSupply = ForwardPadControl.CanAttemptNearTower(null, fullyFunded.After);
        Require(!missingSupply.Allowed && missingSupply.Code == GateCodes.SupplyUnfunded
            && missingSupply.Reason.Contains("supply"), "Missing supply must gate near tower.");

        var failedMarketClaimingWood = new SupplyReport {
            TargetStone = 30,
            MinWood = 30,
            MarketRequired = true,
            MarketPlaced = false,
            QuietAfterSupply = true,
            FundedWood = true,
            FundedStone = false,
            Funded = false,
            Before = fullyFunded.Before,
            AfterMarket = fullyFunded.Before,
            AfterClear = fullyFunded.Before,
            AfterInitialStoneBuys = fullyFunded.Before,
            BeforeAdjacentStockpile = fullyFunded.Before,
            BeforeQuietWait = fullyFunded.Before,
            After = fullyFunded.Before,
            QuietSamples = new StockSnapshot[0]
        };
        Require(!ForwardPadControl.HasOrderedSupplyStages(failedMarketClaimingWood, false),
            "Failed market claiming quiet/funded wood must fail HasOrderedSupplyStages.");
        var failedMarketHovel = ForwardPadControl.CanAttemptNearHovel(failedMarketClaimingWood, failedMarketClaimingWood.After);
        Require(!failedMarketHovel.Allowed && failedMarketHovel.Code == GateCodes.SupplyUnfunded,
            "Failed market must gate near-hovel even if FundedWood/QuietAfterSupply were spoofed true.");

        var overPassLimit = new SupplyReport {
            TargetStone = 30,
            MinWood = 30,
            MarketRequired = true,
            MarketPlaced = true,
            QuietAfterSupply = true,
            FundedWood = true,
            FundedStone = true,
            Funded = true,
            StoneBuyOrders = 25,
            InitialStoneBuyOrders = 25,
            Before = fullyFunded.Before,
            AfterMarket = fullyFunded.AfterMarket,
            AfterClear = fullyFunded.AfterClear,
            AfterInitialStoneBuys = fullyFunded.AfterInitialStoneBuys,
            BeforeAdjacentStockpile = fullyFunded.BeforeAdjacentStockpile,
            BeforeQuietWait = fullyFunded.BeforeQuietWait,
            After = fullyFunded.After,
            QuietSamples = fullyFunded.QuietSamples
        };
        Require(!ForwardPadControl.HasOrderedSupplyStages(overPassLimit, false),
            "InitialStoneBuyOrders > 24 must fail HasOrderedSupplyStages.");

        var alreadyFundedClaimingMarket = new SupplyReport {
            TargetStone = 30,
            MinWood = 30,
            MarketRequired = true,
            MarketPlaced = true,
            QuietAfterSupply = true,
            FundedWood = true,
            FundedStone = true,
            Funded = true,
            Before = new StockSnapshot { Gold = 10000, Wood = 55, Stone = 30, Clock = 450, Tick = 450, GotMarket = false },
            AfterMarket = fullyFunded.AfterMarket,
            AfterClear = fullyFunded.AfterClear,
            AfterInitialStoneBuys = fullyFunded.AfterInitialStoneBuys,
            BeforeAdjacentStockpile = fullyFunded.BeforeAdjacentStockpile,
            BeforeQuietWait = fullyFunded.BeforeQuietWait,
            After = fullyFunded.After,
            QuietSamples = fullyFunded.QuietSamples
        };
        Require(!ForwardPadControl.HasOrderedSupplyStages(alreadyFundedClaimingMarket, false),
            "Already-funded starting stock claiming MarketRequired=true must fail HasOrderedSupplyStages.");
    }

    private static ControlEvidence TowerEvidence(
        int seat, int x, int y, StockSnapshot idle, StockSnapshot before, StockSnapshot after)
    {
        return new ControlEvidence {
            Seat = seat,
            ExpectedType = 74,
            Window = new PlacementWindow {
                Submitted = true,
                RequestTick = 512,
                IdleBefore = idle,
                Before = before,
                After = after
            },
            PadBlocked = 0,
            PadElevation = 8,
            Requested = new[] { x, y },
            HasBuilding = true,
            BuildingOwner = seat,
            BuildingType = 74,
            BuildingX = x,
            BuildingY = y,
            ObservedCount = 1,
            Footprint = TowerFootprint(x, y),
            Required = PaidResource.Stone
        };
    }

    private static void TestCanCompareForwardTowerRequiresCompletedHovelWindow()
    {
        var idle = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 30, Clock = 500 };
        var before = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 30, Clock = 512 };
        var after = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 20, Clock = 524 };
        var passed = ForwardPadControl.VerifyControl(TowerEvidence(1, 340, 380, idle, before, after));

        var hovelIdle = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 20, Clock = 530 };
        var hovelBefore = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 20, Clock = 542 };
        var hovelAfterShort = new StockSnapshot { Gold = 5000, Wood = 29, Stone = 20, Clock = 545 };
        var hovelAfterOk = new StockSnapshot { Gold = 5000, Wood = 29, Stone = 20, Clock = 554 };
        var currentOk = new StockSnapshot { Gold = 5000, Wood = 29, Stone = 20, Clock = 556 };
        var currentEarly = new StockSnapshot { Gold = 5000, Wood = 29, Stone = 20, Clock = 550 };
        var validHovel = new PlacementWindow {
            Submitted = true, RequestTick = 542, IdleBefore = hovelIdle, Before = hovelBefore, After = hovelAfterOk
        };

        GateDecision d = ForwardPadControl.CanCompareForwardTower(
            passed, new PlacementWindow { Submitted = false }, currentOk, 8);
        Require(!d.Allowed && d.Code == GateCodes.PrerequisiteIncomplete && d.Reason.Contains("forward-hovel"),
            "Forward tower must be withheld when forward hovel was not submitted.");
        d = ForwardPadControl.CanCompareForwardTower(
            passed, new PlacementWindow { Submitted = true, RequestTick = 542, IdleBefore = hovelIdle, Before = hovelBefore, After = null },
            currentOk, 8);
        Require(!d.Allowed && d.Code == GateCodes.PrerequisiteIncomplete && d.Reason.Contains("window"),
            "Forward tower must be withheld when forward hovel is missing After snapshot.");
        d = ForwardPadControl.CanCompareForwardTower(
            passed, new PlacementWindow { Submitted = true, RequestTick = 542, IdleBefore = hovelIdle, Before = hovelBefore, After = hovelAfterShort },
            currentOk, 8);
        Require(!d.Allowed && d.Code == GateCodes.PrerequisiteIncomplete && d.Reason.Contains("window"),
            "Forward tower must be withheld when forward hovel did not complete a 6-clock window.");
        d = ForwardPadControl.CanCompareForwardTower(
            passed, new PlacementWindow { Submitted = true, RequestTick = 542, IdleBefore = hovelBefore, Before = hovelBefore, After = hovelAfterOk },
            currentOk, 8);
        Require(!d.Allowed && d.Code == GateCodes.PrerequisiteIncomplete && d.Reason.Contains("window"),
            "Forward tower must be withheld when forward hovel idle clock did not advance.");
        d = ForwardPadControl.CanCompareForwardTower(
            passed, new PlacementWindow { Submitted = true, RequestTick = 0, IdleBefore = hovelIdle, Before = hovelBefore, After = hovelAfterOk },
            currentOk, 8);
        Require(!d.Allowed && d.Code == GateCodes.PrerequisiteIncomplete && d.Reason.Contains("window"),
            "Forward tower must be withheld when forward hovel lacks a positive RequestTick.");
        d = ForwardPadControl.CanCompareForwardTower(
            passed, new PlacementWindow { Submitted = true, RequestTick = 542, PadBlocked = 1, IdleBefore = hovelIdle, Before = hovelBefore, After = hovelAfterOk },
            currentOk, 8);
        Require(!d.Allowed && d.Code == GateCodes.PrerequisiteIncomplete && d.Reason.Contains("window"),
            "Forward tower must be withheld when forward hovel pad was blocked.");
        var driftedHovelIdle = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 20, Hops = 5, Clock = 530 };
        d = ForwardPadControl.CanCompareForwardTower(
            passed, new PlacementWindow { Submitted = true, RequestTick = 542, PadBlocked = 0, IdleBefore = driftedHovelIdle, Before = hovelBefore, After = hovelAfterOk },
            currentOk, 8);
        Require(!d.Allowed && d.Code == GateCodes.PrerequisiteIncomplete && d.Reason.Contains("window"),
            "Forward tower must be withheld when forward hovel had idle stockpile drift.");
        d = ForwardPadControl.CanCompareForwardTower(passed, validHovel, currentEarly, 8);
        Require(!d.Allowed && d.Code == GateCodes.ClockPrecedesPrerequisite && d.Reason.Contains("precedes"),
            "Forward tower must be withheld if current clock precedes forward-hovel completion.");
        d = ForwardPadControl.CanCompareForwardTower(passed, validHovel, currentOk, 12);
        Require(!d.Allowed && d.Code == GateCodes.ElevationMismatch && d.Reason.Contains("elevation"),
            "Forward tower must be withheld when forward pad elevation differs from near-home control.");
        d = ForwardPadControl.CanCompareForwardTower(passed, validHovel, currentOk, 8);
        Require(d.Allowed && d.Code == null && d.Reason == null,
            "Forward tower should proceed when near tower passed, elevation matches, forward hovel completed its window, and stone suffices.");
    }

    private static void TestVerifyControlRequiresStoneDebitAndOwnership()
    {
        var idle = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 30, Clock = 500 };
        var before = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 30, Clock = 512 };
        var after = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 20, Clock = 524 };

        var ok = ForwardPadControl.VerifyControl(TowerEvidence(2, 460, 380, idle, before, after));
        Require(ok.Passed && ok.StoneDebit == 10 && ok.FootprintTiles == 9 && ok.FootprintValid && ok.PadElevation == 8,
            "Expected valid paid tower control.");

        var zeroStone = ForwardPadControl.VerifyControl(TowerEvidence(2, 460, 380, idle, before,
            new StockSnapshot { Gold = 5000, Wood = 35, Stone = 30, Clock = 524 }));
        Require(!zeroStone.Passed, "Tower with zero stone debit must fail.");

        var woodInsteadOfStone = ForwardPadControl.VerifyControl(TowerEvidence(2, 460, 380, idle, before,
            new StockSnapshot { Gold = 5000, Wood = 25, Stone = 30, Clock = 524 }));
        Require(!woodInsteadOfStone.Passed, "Tower with only wood debit and zero stone debit must fail.");

        var wrongOwnerEv = TowerEvidence(2, 460, 380, idle, before, after);
        wrongOwnerEv.BuildingOwner = 1;
        Require(!ForwardPadControl.VerifyControl(wrongOwnerEv).Passed, "Tower owned by wrong seat must fail.");

        var emptyFpEv = TowerEvidence(2, 460, 380, idle, before, after);
        emptyFpEv.Footprint = new int[0][];
        Require(!ForwardPadControl.VerifyControl(emptyFpEv).Passed, "Tower with empty footprint must fail.");

        var driftedStockpile = ForwardPadControl.VerifyControl(TowerEvidence(2, 460, 380,
            new StockSnapshot { Gold = 5000, Wood = 35, Stone = 30, Hops = 5, Clock = 500 },
            before, after));
        Require(!driftedStockpile.Passed, "Unstable idle stockpile good must fail control.");

        var unrelatedDriftAfter = ForwardPadControl.VerifyControl(TowerEvidence(2, 460, 380,
            idle, before,
            new StockSnapshot { Gold = 5000, Wood = 35, Stone = 20, Iron = 4, Clock = 524 }));
        Require(!unrelatedDriftAfter.Passed, "Unrelated stockpile drift during placement must fail control.");
    }

    private static void TestVerifyControlEnforcesGeometryPadAndTick()
    {
        var idle = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 30, Clock = 500 };
        var before = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 30, Clock = 512 };
        var after = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 20, Clock = 524 };

        var driftedEv = TowerEvidence(2, 460, 380, idle, before, after);
        driftedEv.BuildingX = 466;
        driftedEv.Footprint = TowerFootprint(466, 380);
        var driftedOrigin = ForwardPadControl.VerifyControl(driftedEv);
        Require(!driftedOrigin.Passed && !driftedOrigin.FootprintValid,
            "Building origin > 5 tiles off requested pad must fail control.");

        var offPadEv = TowerEvidence(2, 460, 380, idle, before, after);
        offPadEv.Footprint = new[] { new[] { 460, 380 }, new[] { 468, 380 } };
        var offPadCell = ForwardPadControl.VerifyControl(offPadEv);
        Require(!offPadCell.Passed && !offPadCell.FootprintValid,
            "Footprint cell > 5 tiles off requested pad must fail control.");

        var detachedEv = TowerEvidence(2, 460, 380, idle, before, after);
        detachedEv.BuildingX = 463;
        detachedEv.Footprint = new[] { new[] { 460, 380 } };
        var detachedCell = ForwardPadControl.VerifyControl(detachedEv);
        Require(!detachedCell.Passed && !detachedCell.FootprintValid,
            "Footprint not anchored within 1 tile of building origin must fail control.");

        var dupEv = TowerEvidence(2, 460, 380, idle, before, after);
        dupEv.Footprint = new[] { new[] { 460, 380 }, new[] { 460, 380 } };
        var duplicateCell = ForwardPadControl.VerifyControl(dupEv);
        Require(!duplicateCell.Passed && !duplicateCell.FootprintValid,
            "Duplicate footprint cells must fail control.");

        var blockedEv = TowerEvidence(2, 460, 380, idle, before, after);
        blockedEv.PadBlocked = 1;
        Require(!ForwardPadControl.VerifyControl(blockedEv).Passed, "Blocked pad must fail control.");

        var extraObsEv = TowerEvidence(2, 460, 380, idle, before, after);
        extraObsEv.ObservedCount = 2;
        Require(!ForwardPadControl.VerifyControl(extraObsEv).Passed, "Multiple observed structures must fail control.");

        var missingTickEv = TowerEvidence(2, 460, 380, idle, before, after);
        missingTickEv.Window.RequestTick = 0;
        Require(!ForwardPadControl.VerifyControl(missingTickEv).Passed, "Non-positive RequestTick must fail control.");
    }

    private static void TestCanCompareForwardGatesOnControlAndRemainingStone()
    {
        var idle = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 30, Clock = 500 };
        var before = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 30, Clock = 512 };
        var after = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 20, Clock = 524 };
        var passed = ForwardPadControl.VerifyControl(TowerEvidence(1, 340, 380, idle, before, after));
        GateDecision d = ForwardPadControl.CanCompareForward(passed, after, PaidResource.Stone, 8);
        Require(d.Allowed && d.Code == null && d.Reason == null,
            "Expected forward comparison allowed when control passed, elevation matches, and 20 >= 10 stone.");

        d = ForwardPadControl.CanCompareForward(passed, after, PaidResource.Stone, 12);
        Require(!d.Allowed && d.Code == GateCodes.ElevationMismatch && d.Reason.Contains("elevation"),
            "Expected forward comparison gated when forward pad elevation differs from near-home control.");

        var lowStone = new StockSnapshot { Gold = 5000, Wood = 35, Stone = 9, Clock = 524 };
        d = ForwardPadControl.CanCompareForward(passed, lowStone, PaidResource.Stone, 8);
        Require(!d.Allowed && d.Code == GateCodes.InsufficientResources && d.Reason.Contains("stone"),
            "Expected forward comparison gated when remaining stone < control cost.");

        var failedEv = TowerEvidence(1, 340, 380, idle, before, before);
        failedEv.Window.Submitted = false;
        failedEv.Window.RequestTick = 0;
        failedEv.HasBuilding = false;
        failedEv.ObservedCount = 0;
        failedEv.Footprint = null;
        var failedControl = ForwardPadControl.VerifyControl(failedEv);
        d = ForwardPadControl.CanCompareForward(failedControl, before, PaidResource.Stone, 8);
        Require(!d.Allowed && d.Code == GateCodes.ControlFailed && d.Reason.Contains("control"),
            "Expected forward comparison gated when control failed.");
    }

    private static void TestAdjacentStockpileCandidatesAvoidReservedPads()
    {
        var reserved = new[] { new[] { 351, 394 }, new[] { 344, 382 } };
        var candidates = ForwardPadControl.AdjacentStockpileCandidates(350, 354, 397, 401, reserved, 10);
        Require(candidates.Length > 0, "Expected non-empty adjacent stockpile candidates.");
        foreach (var pt in candidates) {
            foreach (var r in reserved) {
                int dist = Math.Max(Math.Abs(pt[0] - r[0]), Math.Abs(pt[1] - r[1]));
                Require(dist >= 10, "Candidate too close to reserved pad: " + pt[0] + "," + pt[1]);
            }
        }
    }
}
