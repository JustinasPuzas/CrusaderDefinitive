using System;
using System.Collections.Generic;
using System.Linq;

// Engine-independent stone supply and control-gating logic for ForwardPadProbe.
internal static class StockpileGoods
{
    internal const int WoodLogs = 1;
    internal const int WoodPlanks = 2;
    internal const int RawHops = 3;
    internal const int StoneBlocks = 4;
    internal const int IronIngots = 6;
    internal const int PitchRaw = 7;
    internal const int PitchRefined = 8;
    internal const int RawWheat = 9;
    internal const int Ale = 14;
    internal const int Flour = 16;

    internal static readonly int[] Unused = {
        RawHops, PitchRaw, PitchRefined, IronIngots, RawWheat, Flour, Ale, WoodLogs
    };

    internal static string Name(int goodsId)
    {
        switch (goodsId) {
        case WoodLogs: return "WoodLogs";
        case WoodPlanks: return "Wood";
        case RawHops: return "Hops";
        case StoneBlocks: return "Stone";
        case IronIngots: return "Iron";
        case PitchRaw: return "PitchRaw";
        case PitchRefined: return "PitchRefined";
        case RawWheat: return "Wheat";
        case Ale: return "Ale";
        case Flour: return "Flour";
        default: return "Good" + goodsId;
        }
    }
}

internal sealed class StockSnapshot
{
    public int Gold, Wood, Stone;
    public int WoodLogs, Hops, Iron, PitchRaw, PitchRefined, Wheat, Ale, Flour;
    public int Population, FreePeasants, Clock, Tick;
    public bool GotMarket;
    public int StoneBuyCost, StoneBuyAmount, StartingGoodsLevel, StockpileCount;

    internal int StockOf(int goodsId)
    {
        switch (goodsId) {
        case StockpileGoods.WoodLogs: return WoodLogs;
        case StockpileGoods.WoodPlanks: return Wood;
        case StockpileGoods.RawHops: return Hops;
        case StockpileGoods.StoneBlocks: return Stone;
        case StockpileGoods.IronIngots: return Iron;
        case StockpileGoods.PitchRaw: return PitchRaw;
        case StockpileGoods.PitchRefined: return PitchRefined;
        case StockpileGoods.RawWheat: return Wheat;
        case StockpileGoods.Ale: return Ale;
        case StockpileGoods.Flour: return Flour;
        default: return 0;
        }
    }

    internal bool SameResources(StockSnapshot other)
    {
        return other != null &&
            Gold == other.Gold &&
            Wood == other.Wood &&
            Stone == other.Stone &&
            WoodLogs == other.WoodLogs &&
            Hops == other.Hops &&
            Iron == other.Iron &&
            PitchRaw == other.PitchRaw &&
            PitchRefined == other.PitchRefined &&
            Wheat == other.Wheat &&
            Ale == other.Ale &&
            Flour == other.Flour;
    }

    internal bool SameState(StockSnapshot other)
    {
        return other != null &&
            Clock == other.Clock &&
            Tick == other.Tick &&
            GotMarket == other.GotMarket &&
            Population == other.Population &&
            FreePeasants == other.FreePeasants &&
            StoneBuyCost == other.StoneBuyCost &&
            StoneBuyAmount == other.StoneBuyAmount &&
            StartingGoodsLevel == other.StartingGoodsLevel &&
            StockpileCount == other.StockpileCount &&
            SameResources(other);
    }
}

internal interface ISupplyPort
{
    StockSnapshot ReadStock();
    bool WaitForQuietStock(out StockSnapshot[] samples);
    bool PlaceMarket();
    bool PlaceAdjacentStockpile(int targetStone);
    void Sell(int goodsId);
    void Buy(int goodsId);
}

internal sealed class SupplyReport
{
    public int TargetStone, MinWood, TrimWoodCap;
    public bool MarketRequired, MarketPlaced;
    public bool UsedFullWoodClearFallback, UsedAdjacentStockpileFallback, AdjacentStockpilePlaced;
    public bool QuietAfterSupply, FundedStone, FundedWood, Funded;
    public int UnusedSellOrders, WoodSellOrders, StoneBuyOrders, WoodBuyOrders;
    public int ClearWoodSellOrders, InitialStoneBuyOrders, PostClearStoneBuyOrders;
    public int FallbackWoodSellOrders, FallbackWoodStoneBuyOrders, PostStockpileStoneBuyOrders;
    public Dictionary<string, int> ClearedGoods = new Dictionary<string, int>();
    public List<string> StalledGoods = new List<string>();
    public StockSnapshot Before, AfterMarket, AfterClear, AfterInitialStoneBuys, AfterFullWoodClear, BeforeAdjacentStockpile, BeforeQuietWait, After;
    public StockSnapshot[] QuietSamples = new StockSnapshot[0];
    public string FailureReason;
}

internal static class ForwardPadSupply
{
    internal const int DefaultTargetStone = 30;
    internal const int DefaultMinWood = 30;
    internal const int DefaultTrimWoodCap = 35;
    private const int StallLimit = 2;
    internal const int MaxUnusedSellsPerGood = 40;
    internal const int MaxWoodSells = 64;
    internal const int MaxBuysPerPass = 24;

    internal static SupplyReport Fund(ISupplyPort port, int targetStone, int minWood, int trimWoodCap)
    {
        if (port == null) throw new ArgumentNullException("port");
        var report = new SupplyReport {
            TargetStone = targetStone,
            MinWood = minWood,
            TrimWoodCap = trimWoodCap,
            Before = port.ReadStock()
        };

        if (report.Before.Stone >= targetStone && report.Before.Wood >= minWood) {
            report.MarketRequired = false;
            report.MarketPlaced = report.Before.GotMarket;
            report.AfterMarket = report.Before;
            report.AfterClear = report.Before;
            report.AfterInitialStoneBuys = report.Before;
            report.BeforeAdjacentStockpile = report.Before;
            report.BeforeQuietWait = report.Before;
            report.After = report.Before;
            report.QuietAfterSupply = true;
            report.FundedStone = true;
            report.FundedWood = true;
            report.Funded = true;
            return report;
        }

        report.MarketRequired = true;
        report.MarketPlaced = report.Before.GotMarket || port.PlaceMarket();
        report.AfterMarket = port.ReadStock();
        if (!report.MarketPlaced) {
            report.AfterClear = report.AfterMarket;
            report.AfterInitialStoneBuys = report.AfterMarket;
            report.BeforeAdjacentStockpile = report.AfterMarket;
            report.BeforeQuietWait = report.AfterMarket;
            report.After = report.AfterMarket;
            report.FailureReason = "market placement failed before stone supply";
            return report;
        }

        ClearUnusedStockpileGoods(port, report);
        report.ClearWoodSellOrders += SellWoodDownTo(port, trimWoodCap, report);
        report.AfterClear = port.ReadStock();

        report.InitialStoneBuyOrders += BuyUntil(port, StockpileGoods.StoneBlocks, targetStone, report, true);
        report.AfterInitialStoneBuys = port.ReadStock();

        if (report.AfterInitialStoneBuys.Stone < targetStone && report.AfterInitialStoneBuys.Wood > 0) {
            report.UsedFullWoodClearFallback = true;
            report.FallbackWoodSellOrders += SellWoodDownTo(port, 0, report);
            report.AfterFullWoodClear = port.ReadStock();
            report.FallbackWoodStoneBuyOrders += BuyUntil(port, StockpileGoods.StoneBlocks, targetStone, report, true);
        }

        report.BeforeAdjacentStockpile = port.ReadStock();
        if (report.BeforeAdjacentStockpile.Stone < targetStone) {
            report.UsedAdjacentStockpileFallback = true;
            report.AdjacentStockpilePlaced = port.PlaceAdjacentStockpile(targetStone);
            if (report.AdjacentStockpilePlaced)
                report.PostStockpileStoneBuyOrders += BuyUntil(port, StockpileGoods.StoneBlocks, targetStone, report, true);
        }

        if (port.ReadStock().Wood < minWood)
            BuyUntil(port, StockpileGoods.WoodPlanks, minWood, report, false);

        report.BeforeQuietWait = port.ReadStock();
        StockSnapshot[] quietSamples;
        report.QuietAfterSupply = port.WaitForQuietStock(out quietSamples);
        report.QuietSamples = quietSamples ?? new StockSnapshot[0];
        report.After = port.ReadStock();
        report.FundedStone = report.After.Stone >= targetStone;
        report.FundedWood = report.After.Wood >= minWood;
        report.Funded = report.QuietAfterSupply && report.FundedStone && report.FundedWood;

        if (!report.Funded) {
            if (!report.FundedStone) {
                report.FailureReason = String.Format(
                    "native stone remained at {0} after supply (target {1}, gotMarket={2}, stoneBuyCost={3}, stoneBuyAmount={4}, stockpiles={5})",
                    report.After.Stone, targetStone, report.After.GotMarket,
                    report.After.StoneBuyCost, report.After.StoneBuyAmount, report.After.StockpileCount);
            } else if (!report.FundedWood) {
                report.FailureReason = String.Format(
                    "native wood remained at {0} after supply (target {1})",
                    report.After.Wood, minWood);
            } else {
                report.FailureReason = "stocks did not stabilize after supply";
            }
        }
        return report;
    }

    internal static SupplyReport TopUpStone(ISupplyPort port, int requiredStone, bool marketAlreadyPlaced)
    {
        if (port == null) throw new ArgumentNullException("port");
        var report = new SupplyReport {
            TargetStone = requiredStone,
            Before = port.ReadStock()
        };
        if (report.Before.Stone >= requiredStone) {
            report.MarketRequired = false;
            report.MarketPlaced = marketAlreadyPlaced || report.Before.GotMarket;
            report.AfterMarket = report.Before;
            report.AfterInitialStoneBuys = report.Before;
            report.AfterClear = report.Before;
            report.BeforeAdjacentStockpile = report.Before;
            report.BeforeQuietWait = report.Before;
            report.After = report.Before;
            report.QuietAfterSupply = true;
            report.FundedStone = true;
            report.FundedWood = true;
            report.Funded = true;
            return report;
        }

        report.MarketRequired = !marketAlreadyPlaced && !report.Before.GotMarket;
        report.MarketPlaced = marketAlreadyPlaced || report.Before.GotMarket || port.PlaceMarket();
        report.AfterMarket = port.ReadStock();
        if (!report.MarketPlaced) {
            report.AfterInitialStoneBuys = report.AfterMarket;
            report.AfterClear = report.AfterMarket;
            report.BeforeAdjacentStockpile = report.AfterMarket;
            report.BeforeQuietWait = report.AfterMarket;
            report.After = report.AfterMarket;
            report.FailureReason = "market unavailable for stone top-up";
            return report;
        }

        report.InitialStoneBuyOrders += BuyUntil(port, StockpileGoods.StoneBlocks, requiredStone, report, true);
        report.AfterInitialStoneBuys = port.ReadStock();
        if (report.AfterInitialStoneBuys.Stone < requiredStone) {
            ClearUnusedStockpileGoods(port, report);
            report.AfterClear = port.ReadStock();
            report.PostClearStoneBuyOrders += BuyUntil(port, StockpileGoods.StoneBlocks, requiredStone, report, true);
        }
        if (report.AfterClear == null) report.AfterClear = report.AfterInitialStoneBuys;
        report.BeforeAdjacentStockpile = port.ReadStock();
        if (report.BeforeAdjacentStockpile.Stone < requiredStone) {
            report.UsedAdjacentStockpileFallback = true;
            report.AdjacentStockpilePlaced = port.PlaceAdjacentStockpile(requiredStone);
            if (report.AdjacentStockpilePlaced)
                report.PostStockpileStoneBuyOrders += BuyUntil(port, StockpileGoods.StoneBlocks, requiredStone, report, true);
        }

        report.BeforeQuietWait = port.ReadStock();
        StockSnapshot[] quietSamples;
        report.QuietAfterSupply = port.WaitForQuietStock(out quietSamples);
        report.QuietSamples = quietSamples ?? new StockSnapshot[0];
        report.After = port.ReadStock();
        report.FundedStone = report.After.Stone >= requiredStone;
        report.FundedWood = true;
        report.Funded = report.QuietAfterSupply && report.FundedStone;
        if (!report.Funded) {
            report.FailureReason = !report.FundedStone
                ? String.Format("native stone top-up remained at {0} (required {1})", report.After.Stone, requiredStone)
                : "stocks did not stabilize after stone top-up";
        }
        return report;
    }

    private static void ClearUnusedStockpileGoods(ISupplyPort port, SupplyReport report)
    {
        foreach (int goodsId in StockpileGoods.Unused) {
            int start = port.ReadStock().StockOf(goodsId);
            if (start <= 0) continue;
            string name = StockpileGoods.Name(goodsId);
            int stalled = 0;
            int current = start;
            for (int i = 0; i < MaxUnusedSellsPerGood && current > 0; i++) {
                port.Sell(goodsId);
                report.UnusedSellOrders++;
                int after = port.ReadStock().StockOf(goodsId);
                if (after < current) {
                    stalled = 0;
                } else if (++stalled >= StallLimit) {
                    if (!report.StalledGoods.Contains(name))
                        report.StalledGoods.Add(name);
                    break;
                }
                current = after;
            }
            int cleared = start - current;
            if (cleared > 0) {
                int existing;
                report.ClearedGoods[name] = report.ClearedGoods.TryGetValue(name, out existing)
                    ? existing + cleared : cleared;
            }
        }
    }

    private static int SellWoodDownTo(ISupplyPort port, int cap, SupplyReport report)
    {
        int start = port.ReadStock().Wood;
        if (start <= cap) return 0;
        int issued = 0;
        int stalled = 0;
        int current = start;
        for (int i = 0; i < MaxWoodSells && current > cap; i++) {
            port.Sell(StockpileGoods.WoodPlanks);
            issued++;
            report.WoodSellOrders++;
            int after = port.ReadStock().Wood;
            if (after < current) {
                stalled = 0;
            } else if (++stalled >= StallLimit) {
                if (!report.StalledGoods.Contains("Wood"))
                    report.StalledGoods.Add("Wood");
                break;
            }
            current = after;
        }
        int cleared = start - current;
        if (cleared > 0) {
            int existing;
            report.ClearedGoods["Wood"] = report.ClearedGoods.TryGetValue("Wood", out existing)
                ? existing + cleared : cleared;
        }
        return issued;
    }

    private static int BuyUntil(ISupplyPort port, int goodsId, int target, SupplyReport report, bool isStone)
    {
        int issued = 0;
        int stalled = 0;
        int current = port.ReadStock().StockOf(goodsId);
        for (int i = 0; i < MaxBuysPerPass && current < target; i++) {
            port.Buy(goodsId);
            issued++;
            if (isStone) report.StoneBuyOrders++;
            else report.WoodBuyOrders++;
            int after = port.ReadStock().StockOf(goodsId);
            if (after > current) {
                stalled = 0;
            } else if (++stalled >= StallLimit) {
                break;
            }
            current = after;
        }
        return issued;
    }
}

internal static class GateCodes
{
    internal const string ControlFailed = "control_failed";
    internal const string ElevationMismatch = "elevation_mismatch";
    internal const string InsufficientResources = "insufficient_resources";
    internal const string PadBlocked = "pad_blocked";
    internal const string UnstableStock = "unstable_stock";
    internal const string SupplyUnfunded = "supply_unfunded";
    internal const string PrerequisiteIncomplete = "prerequisite_incomplete";
    internal const string ClockPrecedesPrerequisite = "clock_precedes_prerequisite";
}

internal sealed class GateDecision
{
    public bool Allowed;
    public string Code;
    public string Reason;

    internal static GateDecision Allow()
    {
        return new GateDecision { Allowed = true };
    }

    internal static GateDecision Deny(string code, string reason)
    {
        return new GateDecision { Allowed = false, Code = code, Reason = reason };
    }
}

internal enum PaidResource
{
    Wood,
    Stone
}

internal sealed class PlacementWindow
{
    public bool Submitted;
    public int RequestTick, PadBlocked;
    public StockSnapshot IdleBefore, Before, After;
}

internal sealed class ControlEvidence
{
    public int Seat, ExpectedType;
    public PlacementWindow Window;
    public int PadBlocked, PadElevation;
    public int[] Requested;
    public bool HasBuilding;
    public int BuildingOwner, BuildingType, BuildingX, BuildingY;
    public int ObservedCount;
    public int[][] Footprint;
    public PaidResource Required;
}

internal sealed class ControlCheck
{
    public bool Passed;
    public string Reason;
    public int RequestTick, IdleClockBefore, ClockBefore, ClockAfter;
    public int PadElevation;
    public int GoldDebit, WoodDebit, StoneDebit;
    public int FootprintTiles;
    public bool FootprintValid;
}

internal static class ForwardPadControl
{
    internal const int MinControlClockAdvance = 6;
    internal const int PlacementOriginTolerance = 5;
    internal const int MinNearTowerStone = 10;
    internal const int MinNearHovelWood = 6;

    internal static int Chebyshev(int ax, int ay, int bx, int by)
    {
        return Math.Max(Math.Abs(ax - bx), Math.Abs(ay - by));
    }

    internal static bool FootprintMatchesPad(int[][] footprint, int[] requested, int buildingX, int buildingY)
    {
        if (footprint == null || footprint.Length == 0 || requested == null || requested.Length != 2)
            return false;
        int rx = requested[0], ry = requested[1];
        if (Chebyshev(buildingX, buildingY, rx, ry) > PlacementOriginTolerance)
            return false;
        var seen = new HashSet<long>();
        bool anchored = false;
        foreach (var cell in footprint) {
            if (cell == null || cell.Length != 2)
                return false;
            int cx = cell[0], cy = cell[1];
            long key = ((long)cx << 32) | (uint)cy;
            if (!seen.Add(key))
                return false;
            if (Chebyshev(cx, cy, rx, ry) > PlacementOriginTolerance ||
                Chebyshev(cx, cy, buildingX, buildingY) > PlacementOriginTolerance)
                return false;
            if (Chebyshev(cx, cy, buildingX, buildingY) <= 1)
                anchored = true;
        }
        return anchored;
    }

    internal static bool HasCompletedWindow(PlacementWindow window)
    {
        return window != null &&
            window.Submitted &&
            window.RequestTick > 0 &&
            window.PadBlocked == 0 &&
            window.IdleBefore != null &&
            window.Before != null &&
            window.After != null &&
            window.Before.SameResources(window.IdleBefore) &&
            window.Before.Clock > window.IdleBefore.Clock &&
            window.After.Clock >= window.Before.Clock + MinControlClockAdvance &&
            window.IdleBefore.Tick <= window.Before.Tick &&
            window.Before.Tick <= window.After.Tick;
    }

    internal const int QuietWindowTicks = 64;
    internal const int QuietWindowsRequired = 3;
    internal const int QuietMaxWindows = 40;

    internal static bool IsQuietStep(StockSnapshot prior, StockSnapshot current)
    {
        return prior != null &&
            current != null &&
            current.Tick - prior.Tick == QuietWindowTicks &&
            current.Clock > prior.Clock &&
            current.SameResources(prior);
    }

    internal static int AdvanceQuietStreak(int streak, StockSnapshot prior, StockSnapshot current)
    {
        return IsQuietStep(prior, current) ? streak + 1 : 0;
    }

    internal static bool HasValidQuietSamples(SupplyReport report)
    {
        if (report == null || report.BeforeQuietWait == null || report.After == null || report.QuietSamples == null)
            return false;
        if (report.After.Tick == report.BeforeQuietWait.Tick)
            return report.QuietSamples.Length == 0 && report.After.SameState(report.BeforeQuietWait);
        var samples = report.QuietSamples;
        int windows = samples.Length - 1;
        if (windows < 1 || windows > QuietMaxWindows)
            return false;
        if (!report.BeforeQuietWait.SameState(samples[0]) || !report.After.SameState(samples[windows]))
            return false;
        int streak = 0;
        for (int i = 1; i < samples.Length; i++) {
            var prev = samples[i - 1];
            var curr = samples[i];
            if (prev == null || curr == null)
                return false;
            if (curr.Tick - prev.Tick != QuietWindowTicks || curr.Clock < prev.Clock)
                return false;
            streak = AdvanceQuietStreak(streak, prev, curr);
            if (streak == QuietWindowsRequired)
                return report.QuietAfterSupply && i == windows;
        }
        return !report.QuietAfterSupply && windows == QuietMaxWindows;
    }

    private static bool HasOrderedStageChain(StockSnapshot[] chain)
    {
        for (int i = 0; i < chain.Length; i++) {
            if (chain[i] == null)
                return false;
            if (i > 0) {
                var prev = chain[i - 1];
                var curr = chain[i];
                if (prev.Clock > curr.Clock || prev.Tick > curr.Tick)
                    return false;
                if (prev.Tick == curr.Tick && !prev.SameState(curr))
                    return false;
            }
        }
        return true;
    }

    internal static bool HasOrderedSupplyStages(SupplyReport report, bool isTopUp = false)
    {
        if (report == null ||
            report.Before == null ||
            report.AfterMarket == null ||
            report.AfterClear == null ||
            report.AfterInitialStoneBuys == null ||
            report.BeforeAdjacentStockpile == null ||
            report.BeforeQuietWait == null ||
            report.After == null)
            return false;
        if (report.MarketRequired && !report.MarketPlaced &&
            (report.QuietAfterSupply || report.FundedStone || report.FundedWood || report.Funded))
            return false;
        if (!isTopUp) {
            bool alreadyFunded = report.Before.Stone >= report.TargetStone && report.Before.Wood >= report.MinWood;
            if (alreadyFunded == report.MarketRequired)
                return false;
        } else {
            if (report.Before.Stone >= report.TargetStone && report.MarketRequired)
                return false;
            if (report.Before.GotMarket && report.MarketRequired)
                return false;
        }
        if (report.UnusedSellOrders < 0 ||
            report.UnusedSellOrders > ForwardPadSupply.MaxUnusedSellsPerGood * StockpileGoods.Unused.Length ||
            report.ClearWoodSellOrders < 0 || report.ClearWoodSellOrders > ForwardPadSupply.MaxWoodSells ||
            report.FallbackWoodSellOrders < 0 || report.FallbackWoodSellOrders > ForwardPadSupply.MaxWoodSells ||
            report.InitialStoneBuyOrders < 0 || report.InitialStoneBuyOrders > ForwardPadSupply.MaxBuysPerPass ||
            report.PostClearStoneBuyOrders < 0 || report.PostClearStoneBuyOrders > ForwardPadSupply.MaxBuysPerPass ||
            report.FallbackWoodStoneBuyOrders < 0 || report.FallbackWoodStoneBuyOrders > ForwardPadSupply.MaxBuysPerPass ||
            report.PostStockpileStoneBuyOrders < 0 || report.PostStockpileStoneBuyOrders > ForwardPadSupply.MaxBuysPerPass ||
            report.WoodBuyOrders < 0 || report.WoodBuyOrders > ForwardPadSupply.MaxBuysPerPass ||
            report.ClearWoodSellOrders + report.FallbackWoodSellOrders != report.WoodSellOrders ||
            report.InitialStoneBuyOrders + report.PostClearStoneBuyOrders +
                report.FallbackWoodStoneBuyOrders + report.PostStockpileStoneBuyOrders != report.StoneBuyOrders)
            return false;
        StockSnapshot[] chain;
        if (isTopUp) {
            if (report.UsedFullWoodClearFallback || report.AfterFullWoodClear != null)
                return false;
            chain = new[] {
                report.Before, report.AfterMarket, report.AfterInitialStoneBuys,
                report.AfterClear, report.BeforeAdjacentStockpile, report.BeforeQuietWait, report.After
            };
        } else if (report.UsedFullWoodClearFallback) {
            if (report.AfterFullWoodClear == null)
                return false;
            chain = new[] {
                report.Before, report.AfterMarket, report.AfterClear,
                report.AfterInitialStoneBuys, report.AfterFullWoodClear,
                report.BeforeAdjacentStockpile, report.BeforeQuietWait, report.After
            };
        } else {
            if (report.AfterFullWoodClear != null)
                return false;
            chain = new[] {
                report.Before, report.AfterMarket, report.AfterClear,
                report.AfterInitialStoneBuys, report.BeforeAdjacentStockpile,
                report.BeforeQuietWait, report.After
            };
        }
        return HasOrderedStageChain(chain) && HasValidQuietSamples(report);
    }

    internal static bool IsTopUpFunded(SupplyReport topUp, int requiredStone)
    {
        return HasOrderedSupplyStages(topUp, true) &&
            topUp.Funded &&
            topUp.FundedStone &&
            topUp.QuietAfterSupply &&
            topUp.StoneBuyOrders > 0 &&
            topUp.TargetStone >= requiredStone &&
            topUp.Before.Stone < requiredStone &&
            topUp.After.Stone > topUp.Before.Stone &&
            topUp.After.Clock > topUp.Before.Clock &&
            topUp.After.Tick > topUp.Before.Tick &&
            topUp.After.Stone >= topUp.TargetStone &&
            topUp.After.Stone >= requiredStone;
    }

    private static GateDecision CheckSupplyPreconditions(SupplyReport supply, string roleName)
    {
        if (supply == null)
            return GateDecision.Deny(GateCodes.SupplyUnfunded, "missing supply report before " + roleName);
        if (supply.MarketRequired && !supply.MarketPlaced)
            return GateDecision.Deny(GateCodes.SupplyUnfunded, "market placement failed before supply");
        if (!supply.QuietAfterSupply)
            return GateDecision.Deny(GateCodes.UnstableStock, "stocks did not stabilize after supply");
        if (!HasOrderedSupplyStages(supply, false))
            return GateDecision.Deny(GateCodes.SupplyUnfunded, "supply report is missing valid chronological snapshots");
        return null;
    }

    internal static GateDecision CanAttemptNearHovel(SupplyReport supply, StockSnapshot current)
    {
        var denied = CheckSupplyPreconditions(supply, "near-hovel");
        if (denied != null)
            return denied;
        int minWood = Math.Max(supply.MinWood, ForwardPadSupply.DefaultMinWood);
        if (!supply.FundedWood || current == null ||
            current.Clock < supply.After.Clock || current.Tick < supply.After.Tick || current.Wood < minWood) {
            return GateDecision.Deny(GateCodes.SupplyUnfunded,
                String.Format("native wood supply did not reach target ({0} < {1})",
                    current != null ? current.Wood : 0, minWood));
        }
        return GateDecision.Allow();
    }

    internal static GateDecision CanAttemptNearTower(SupplyReport supply, StockSnapshot current)
    {
        var denied = CheckSupplyPreconditions(supply, "near-tower");
        if (denied != null)
            return denied;
        int targetStone = Math.Max(supply.TargetStone, ForwardPadSupply.DefaultTargetStone);
        if (!supply.Funded || !supply.FundedStone || current == null ||
            current.Clock < supply.After.Clock || current.Tick < supply.After.Tick || current.Stone < targetStone) {
            return GateDecision.Deny(GateCodes.SupplyUnfunded,
                String.Format("native stone supply did not reach target ({0} < {1})",
                    current != null ? current.Stone : 0, targetStone));
        }
        return GateDecision.Allow();
    }

    internal static GateDecision CanCompareForwardTower(
        ControlCheck nearTowerControl,
        PlacementWindow forwardHovelWindow,
        StockSnapshot currentStock,
        int forwardPadElevation)
    {
        var baseDecision = CanCompareForward(nearTowerControl, currentStock, PaidResource.Stone, forwardPadElevation);
        if (!baseDecision.Allowed)
            return baseDecision;
        if (forwardHovelWindow == null || !forwardHovelWindow.Submitted)
            return GateDecision.Deny(GateCodes.PrerequisiteIncomplete, "forward-hovel was not submitted before forward-tower");
        if (!HasCompletedWindow(forwardHovelWindow))
            return GateDecision.Deny(GateCodes.PrerequisiteIncomplete, "forward-hovel did not complete a valid placement window before forward-tower");
        if (currentStock.Clock < forwardHovelWindow.After.Clock || currentStock.Tick < forwardHovelWindow.After.Tick)
            return GateDecision.Deny(GateCodes.ClockPrecedesPrerequisite, "current clock precedes forward-hovel completion");
        return GateDecision.Allow();
    }

    internal static ControlCheck VerifyControl(ControlEvidence evidence)
    {
        if (evidence == null) {
            return new ControlCheck { Reason = "missing control evidence" };
        }
        var window = evidence.Window;
        var idleBefore = window != null ? window.IdleBefore : null;
        var before = window != null ? window.Before : null;
        var after = window != null ? window.After : null;
        var check = new ControlCheck {
            RequestTick = window != null ? window.RequestTick : 0,
            IdleClockBefore = idleBefore != null ? idleBefore.Clock : -1,
            ClockBefore = before != null ? before.Clock : -1,
            ClockAfter = after != null ? after.Clock : -1,
            PadElevation = evidence.PadElevation,
            FootprintTiles = evidence.Footprint != null ? evidence.Footprint.Length : 0
        };
        if (window == null || !window.Submitted) {
            check.Reason = "placement was not submitted";
            return check;
        }
        if (window.RequestTick <= 0) {
            check.Reason = "missing positive request tick";
            return check;
        }
        if (evidence.PadBlocked != 0) {
            check.Reason = "placement pad was blocked";
            return check;
        }
        if (evidence.Requested == null || evidence.Requested.Length != 2) {
            check.Reason = "missing requested pad coordinates";
            return check;
        }
        if (idleBefore == null || before == null || after == null) {
            check.Reason = "missing before/after resource snapshots";
            return check;
        }
        if (!before.SameResources(idleBefore) || before.Clock <= idleBefore.Clock) {
            check.Reason = "pre-placement idle window was unstable";
            return check;
        }
        if (!HasCompletedWindow(window)) {
            check.Reason = "native clock did not advance through placement window";
            return check;
        }
        check.GoldDebit = before.Gold - after.Gold;
        check.WoodDebit = before.Wood - after.Wood;
        check.StoneDebit = before.Stone - after.Stone;
        if (!evidence.HasBuilding || evidence.ObservedCount != 1) {
            check.Reason = "no single matching building observed";
            return check;
        }
        if (evidence.BuildingOwner != evidence.Seat) {
            check.Reason = "building owner does not match acting seat";
            return check;
        }
        if (evidence.BuildingType != evidence.ExpectedType) {
            check.Reason = "building type does not match requested structure";
            return check;
        }
        check.FootprintValid = FootprintMatchesPad(
            evidence.Footprint, evidence.Requested, evidence.BuildingX, evidence.BuildingY);
        if (!check.FootprintValid) {
            check.Reason = "building origin or footprint failed placement pad tolerance";
            return check;
        }
        if (check.GoldDebit < 0 || check.WoodDebit < 0 || check.StoneDebit < 0) {
            check.Reason = "negative resource debit during placement window";
            return check;
        }
        foreach (int goodsId in StockpileGoods.Unused) {
            if (before.StockOf(goodsId) != after.StockOf(goodsId)) {
                check.Reason = "unrelated stockpile good changed during placement window";
                return check;
            }
        }
        if (evidence.Required == PaidResource.Stone && check.StoneDebit <= 0) {
            check.Reason = "no native stone debit recorded for tower";
            return check;
        }
        if (evidence.Required == PaidResource.Wood && check.WoodDebit <= 0) {
            check.Reason = "no native wood debit recorded for hovel";
            return check;
        }
        check.Passed = true;
        return check;
    }

    internal static GateDecision CanCompareForward(
        ControlCheck control,
        StockSnapshot currentStock,
        PaidResource required,
        int forwardPadElevation)
    {
        if (control == null || !control.Passed) {
            return GateDecision.Deny(GateCodes.ControlFailed,
                "near-home control did not pass: " + (control == null ? "missing" : control.Reason));
        }
        if (forwardPadElevation != control.PadElevation) {
            return GateDecision.Deny(GateCodes.ElevationMismatch,
                String.Format("forward pad elevation ({0}) differs from near-home control ({1})",
                    forwardPadElevation, control.PadElevation));
        }
        if (currentStock == null)
            return GateDecision.Deny(GateCodes.UnstableStock, "missing current stock snapshot");
        if (currentStock.Clock < control.ClockAfter)
            return GateDecision.Deny(GateCodes.ClockPrecedesPrerequisite, "current clock precedes near-home control completion");
        int neededGold = control.GoldDebit;
        int neededWood = control.WoodDebit;
        int neededStone = control.StoneDebit;
        if (required == PaidResource.Stone && currentStock.Stone < neededStone) {
            return GateDecision.Deny(GateCodes.InsufficientResources,
                String.Format("insufficient native stone ({0} < {1})", currentStock.Stone, neededStone));
        }
        if (required == PaidResource.Wood && currentStock.Wood < neededWood) {
            return GateDecision.Deny(GateCodes.InsufficientResources,
                String.Format("insufficient native wood ({0} < {1})", currentStock.Wood, neededWood));
        }
        if (currentStock.Gold < neededGold || currentStock.Wood < neededWood || currentStock.Stone < neededStone) {
            return GateDecision.Deny(GateCodes.InsufficientResources, "fewer resources than the matched near-home cost");
        }
        return GateDecision.Allow();
    }

    internal static int[][] AdjacentStockpileCandidates(
        int minX,
        int maxX,
        int minY,
        int maxY,
        int[][] reservedPoints,
        int minReservedDistance)
    {
        int midX = (minX + maxX) / 2;
        int midY = (minY + maxY) / 2;
        var raw = new[] {
            new[] { midX, minY - 3 }, new[] { minX, minY - 3 }, new[] { midX - 1, minY - 3 }, new[] { midX + 1, minY - 3 },
            new[] { midX, maxY + 3 }, new[] { minX, maxY + 3 }, new[] { midX - 1, maxY + 3 }, new[] { midX + 1, maxY + 3 },
            new[] { minX - 3, midY }, new[] { minX - 3, minY }, new[] { minX - 3, midY - 1 }, new[] { minX - 3, midY + 1 },
            new[] { maxX + 3, midY }, new[] { maxX + 3, minY }, new[] { maxX + 3, midY - 1 }, new[] { maxX + 3, midY + 1 }
        };
        var seen = new HashSet<long>();
        var result = new List<int[]>();
        foreach (var pt in raw) {
            int x = pt[0], y = pt[1];
            if (x < 10 || x > 790 || y < 10 || y > 790) continue;
            long key = ((long)x << 16) | (uint)y;
            if (!seen.Add(key)) continue;
            bool clear = true;
            if (reservedPoints != null) {
                foreach (var r in reservedPoints) {
                    if (r == null || r.Length < 2) continue;
                    int dist = Math.Max(Math.Abs(x - r[0]), Math.Abs(y - r[1]));
                    if (dist < minReservedDistance) {
                        clear = false;
                        break;
                    }
                }
            }
            if (clear) result.Add(pt);
        }
        return result.ToArray();
    }
}
