using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class FrontierManufacturingWiringChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: FrontierManufacturingWiringChecks (AridBreadLadder+DoubleRations, FourWayAleBreweryRamp, All9ChainHybridTopUps+ReserveDebits).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run() { Captain.CheckFrontierManufacturingWiringAll(); }
}

public sealed unsafe partial class Captain
{
    private sealed class MfgWiringOrderSink : INativeOrderSink
    {
        public readonly List<Enums.Goods> Bought = new List<Enums.Goods>();
        public readonly List<Enums.Goods> Sold = new List<Enums.Goods>();
        public readonly List<int> Rations = new List<int>();
        public readonly List<Enums.eChimps> Recruited = new List<Enums.eChimps>();

        public void Clear()
        {
            Bought.Clear();
            Sold.Clear();
            Rations.Clear();
            Recruited.Clear();
        }

        public int GameAction(int action, int structureId, int value, int value2)
        {
            var cmd = (Enums.GameActionCommand)action;
            if (cmd == Enums.GameActionCommand.BuyGoods) Bought.Add((Enums.Goods)value);
            else if (cmd == Enums.GameActionCommand.SellGoods) Sold.Add((Enums.Goods)value);
            else if (cmd == Enums.GameActionCommand.SetRationing) Rations.Add(value);
            else if (cmd == Enums.GameActionCommand.MakeTroop) Recruited.Add((Enums.eChimps)value);
            return 1;
        }

        public int StartMapAction(int mapper) { return 1; }
        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState) { return 1; }
        public void SetAppMode(int appMode, int appSubMode) { }
    }

    private static void RequireMfgWire(bool condition, string message)
    {
        if (!condition) throw new Exception("FrontierManufacturingWiring check failed: " + message);
    }

    private static Captain CreateMfgCaptain(string lord, out MfgWiringOrderSink sink)
    {
        sink = new MfgWiringOrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, value) => {
            var field = typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new MissingFieldException(typeof(Captain).Name, name);
            field.SetValue(cap, value);
        };
        set("seat", 1);
        set("opponents", new HashSet<int> { 2 });
        set("alliedLords", new HashSet<int>());
        set("events", new List<object>());
        set("counts", new Dictionary<int, int>());
        set("trials", new Dictionary<int, int>());
        set("lastTrial", new Dictionary<int, int>());
        set("deposits", new Dictionary<int, List<int>>());
        set("stoneSiteTries", new Dictionary<int, int>());
        set("mineralRetryAfter", new Dictionary<int, int>());
        set("marketRequests", new int[(int)Enums.Goods.Count]);
        set("pendingTrades", new List<ReplayTrade>());
        set("settlementRequests", new Dictionary<int, SettlementRequest>());
        set("estateRetries", new Dictionary<int, EstateRetry>());
        set("workforce", new WorkforceBudget());
        set("timberOutput", new WorkforceOutput());
        set("foodOutput", new WorkforceOutput());
        set("observedWorkplaceSlots", new Dictionary<int, int>());
        set("previousPerimeters", new List<TeamEnclosure>());
        set("allyDefenses", new Dictionary<int, AllyDefenses>());
        set("frontierRoster", new Dictionary<int, int>());
        set("frontierHireFloor", new Dictionary<int, int>());
        set("frontierHireTick", new Dictionary<int, int>());
        set("frontierHomeGuard", new HashSet<uint>());
        set("frontierMoat", new List<MoatCell>());
        set("ownMix", new int[5]);
        set("closedWorkerGates", new Dictionary<int, ClosedWorkerGate>());
        set("ownFletchers", new HashSet<int>());
        set("ownPoleturners", new HashSet<int>());
        set("playerOrders", new PlayerOrders(1, sink));
        set("readScore", (Func<E.multiplayer_stats_export>)(() => default(E.multiplayer_stats_export)));
        set("mapperAvailable", (Func<int, bool>)(m => true));
        Func<int, int, E.LogicDebugInfo> read = (x, y) => new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255, default_height_layer = 8, height_layer = 8
        };
        set("layerTerrain", read);
        set("mineralTerrain", read);
        set("frontierName", lord);
        set("specialty", FrontierLords.Role(lord));
        set("home", new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 });
        set("enemy", new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 600 });
        set("ownGranary", new Building { Id = 19, Owner = 1, Type = Granary, X = 206, Y = 206 });
        set("foodProdSampleClock", -1);
        set("observedRationing", 2);
        set("nextTax", int.MaxValue);
        set("nextVarietyBuy", int.MaxValue);
        cap.SetPeaceMinutes(30);
        return cap;
    }

    private static void MarkTimberAndFoodHealthy(Captain cap, int clock)
    {
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Bakery, 0, 1, 1);
        cap.timberOutput.Observe(Math.Max(100, clock - 600), 10, true);
        cap.timberOutput.Observe(Math.Max(200, clock - 100), 40, true);
        cap.foodOutput.Observe(Math.Max(100, clock - 600), 10, true);
        cap.foodOutput.Observe(Math.Max(200, clock - 100), 40, true);
    }

    internal static void CheckFrontierManufacturingWiringAll()
    {
        CheckAridBreadLadderAndDoubleRations();
        CheckFourWayAleBrewerySwitching();
        CheckAll9ChainHybridTopUpsAndReserveGuards();
    }

    // ---------------------------------------------------------------------------------------------
    // 1. Arid / Scarce-Grass Bread Ladder (BuyBread <=20 -> BuyFlour+Bakery 30..40 -> BuyWheat+Mill+Bakery >=80)
    //    and Discrete Double Rations
    // ---------------------------------------------------------------------------------------------
    private static void CheckAridBreadLadderAndDoubleRations()
    {
        MfgWiringOrderSink sink;
        var cap = CreateMfgCaptain("The Bellfounder", out sink);
        cap.frontierFarmland = 0; // Zero-oasis arid map!
        cap.counts[Market] = 1;
        cap.counts[Granary] = 1;
        cap.counts[Stockpile] = 4;
        cap.counts[Woodcutter] = 4;
        MarkTimberAndFoodHealthy(cap, 2500);

        var millPlan = new Plan("mill", 2, 30);
        var bakeryPlan = new Plan("bakery", 8, 34);

        var hud = default(E.PlayStateReturnData);
        hud.population = 20;
        hud.housing_cap = 24;
        hud.popularity = 100;
        hud.rationing = 2;
        hud.tax_rate = 3;
        hud.tax_popularity = 25;
        hud.upcoming_total_popularity = 25;
        hud.trade_buy_costs[GoodBread] = 40;
        hud.trade_sell_costs[GoodBread] = 20;
        hud.trade_buy_costs[GoodFlour] = 160;
        hud.trade_buy_costs[GoodWheat] = 115;

        // Rung 1: Small arid demand (<= 20 bread over short 5m horizon) -> BuyFinished (BuyBread), 0 Mills, 0 Bakeries.
        cap.peaceActive = true;
        cap.peaceEndClock = 6500; // 4000t = 5.0m remaining
        hud.game_time = 2500;
        hud.gold = 600;
        hud.total_food = 15;
        hud.resources[GoodBread] = 15;
        hud.resources[GoodWood] = 0;
        cap.RunFrontierEconomy(2500, &hud);
        RequireMfgWire(cap.frontierBreadPlan.Mode == ManufacturingMode.BuyFinished &&
            cap.FrontierSupplyGoal(millPlan, 2) == 0 &&
            cap.FrontierSupplyGoal(bakeryPlan, 8) == 0 &&
            !cap.FrontierBuildAllowed(millPlan, &hud) &&
            !cap.FrontierBuildAllowed(bakeryPlan, &hud) &&
            sink.Bought.Contains(Enums.Goods.STORED_FOOD_BREAD) &&
            !sink.Bought.Contains(Enums.Goods.STORED_FLOUR) &&
            !sink.Bought.Contains(Enums.Goods.STORED_RAW_WHEAT),
            "Arid small demand (<=20) must select BuyFinished (BuyBread), block Mill/Bakery, and buy Bread directly (got mode=" + cap.frontierBreadPlan.Mode + ")");

        // Rung 2: Mid arid demand (30..40 bread: P=40, H=6.0m War -> Q=39) -> BuyFlourAndBake + Bakery (NO Mill!).
        sink.Clear();
        cap.peaceActive = false; // War H = 6.0m
        hud.game_time = 3000;
        hud.population = 40;
        hud.housing_cap = 48;
        hud.gold = 700;
        hud.total_food = 26;
        hud.resources[GoodBread] = 26;
        hud.resources[GoodWood] = 0;
        hud.resources[GoodFlour] = 0;
        hud.resources[GoodWheat] = 0;
        cap.RefreshFrontierFoodMix(&hud);
        RequireMfgWire(cap.frontierBreadPlan.Mode == ManufacturingMode.BuyFlourAndBake &&
            cap.FrontierSupplyGoal(millPlan, 2) == 0 &&
            cap.FrontierSupplyGoal(bakeryPlan, 8) >= 1 &&
            cap.FrontierBakeryAllowedWithoutMill() &&
            !cap.FrontierMillAllowedByBreadPlan() &&
            cap.FrontierBuildAllowed(bakeryPlan, &hud) &&
            !cap.FrontierBuildAllowed(millPlan, &hud),
            "Arid mid demand (Q=39) must select BuyFlourAndBake, allow Bakery without Mill, and suppress Mill (got mode=" +
            cap.frontierBreadPlan.Mode + ", Q=" + cap.frontierBreadPlan.DemandUnits +
            ", bf=" + cap.frontierBreadPlan.CostBuyFinished + ", flour=" + cap.frontierBreadPlan.CostBuyFlour +
            ", wheat=" + cap.frontierBreadPlan.CostBuyRaw + ", ws=" + cap.frontierBreadPlan.TargetWorkshops +
            ", mills=" + cap.frontierBreadPlan.TargetMills + ", H=" + cap.FrontierEconomyHorizonMonths(&hud) +
            ", allowBakery=" + cap.FrontierBuildAllowed(bakeryPlan, &hud) + ", allowMill=" + cap.FrontierBuildAllowed(millPlan, &hud) + ")");

        // Once 2 Bakeries stand (Mill=0), RunFrontierEconomy buys Raw Flour (160g/5) and suppresses expensive Bread!
        cap.counts[Bakery] = 2;
        cap.counts[Mill] = 0;
        hud.total_food = 30;
        hud.resources[GoodBread] = 30;
        cap.RunFrontierEconomy(3000, &hud);
        RequireMfgWire(cap.lastFlourTopUp.ShouldBuy &&
            sink.Bought.Contains(Enums.Goods.STORED_FLOUR) &&
            !sink.Bought.Contains(Enums.Goods.STORED_FOOD_BREAD) &&
            !sink.Bought.Contains(Enums.Goods.STORED_RAW_WHEAT),
            "Arid BuyFlourAndBake with standing Bakeries (0 Mill) must buy STORED_FLOUR (160g/5) instead of Bread or Wheat");

        // OperatingCashReserve (200g) + PendingGoldDebits guard on Raw Flour (160g/5):
        // gold=400 with 50g pending debit -> avail=350 (< 200+160=360) -> strictly BLOCKED!
        sink.Clear();
        cap.nextFlourPurchase = 0;
        hud.game_time = 3300;
        hud.resources[GoodWood] = 20; // no competing wood purchase on this boundary check
        hud.gold = 400;
        cap.pendingTrades.Add(new ReplayTrade { Kind = "buy", Issued = 3300, Good = GoodWood, Quantity = 5, QuotedGold = -50 });
        cap.RunFrontierEconomy(3300, &hud);
        RequireMfgWire(!cap.lastFlourTopUp.ShouldBuy && cap.lastFlourTopUp.BlockedByCashReserve &&
            !sink.Bought.Contains(Enums.Goods.STORED_FLOUR),
            "Raw Flour top-up must be strictly blocked when gold - PendingGoldDebits - 160 < OperatingCashReserve (200)");
        cap.pendingTrades.Clear();
        sink.Clear();
        hud.gold = 360; // exact 200 + 160
        cap.RunFrontierEconomy(3350, &hud);
        RequireMfgWire(cap.lastFlourTopUp.ShouldBuy && sink.Bought.Contains(Enums.Goods.STORED_FLOUR),
            "Raw Flour top-up must unlock at exact gold=360 (200 reserve + 160 lot)");
        // Same-tick spend protection: with wood=0 and gold=360, Wood (20g) spends first (leaving 340g),
        // blocking same-tick Flour (340 - 160 = 180 < 200 OperatingCashReserve)!
        sink.Clear();
        cap.nextFlourPurchase = 0;
        hud.game_time = 3400;
        hud.resources[GoodWood] = 0;
        hud.gold = 360;
        cap.RunFrontierEconomy(3400, &hud);
        RequireMfgWire(sink.Bought.Contains(Enums.Goods.STORED_WOOD_PLANKS) &&
            !sink.Bought.Contains(Enums.Goods.STORED_FLOUR) &&
            cap.lastFlourTopUp.BlockedByCashReserve,
            "Same-tick Wood buy (20g) at gold=360 must block Flour (160g) so cash cannot breach OperatingCashReserve");

        // Rung 3: High arid demand (>= 80 bread: P=100, H=24m peace) -> BuyRawAndCraft (Mill + Bakery + BuyWheat).
        sink.Clear();
        cap.peaceActive = true;
        cap.peaceEndClock = 72001;
        cap.nextFlourPurchase = 0;
        cap.nextWheatPurchase = 0;
        hud.game_time = 4000;
        hud.population = 100;
        hud.housing_cap = 104;
        hud.gold = 1000;
        hud.total_food = 35;
        hud.resources[GoodBread] = 35;
        hud.resources[GoodWood] = 20;
        hud.resources[GoodFlour] = 0;
        hud.resources[GoodWheat] = 0;
        cap.counts[Mill] = 0;
        cap.counts[Bakery] = 2;
        cap.RefreshFrontierFoodMix(&hud);
        RequireMfgWire(cap.frontierBreadPlan.Mode == ManufacturingMode.BuyRawAndCraft &&
            cap.FrontierSupplyGoal(millPlan, 2) >= 1 &&
            cap.FrontierSupplyGoal(bakeryPlan, 8) >= 7 &&
            cap.FrontierMillAllowedByBreadPlan() &&
            cap.FrontierBuildAllowed(millPlan, &hud),
            "Arid high demand (P=100, H=24m) must select BuyRawAndCraft and allow building Mill + Bakeries");

        // While Mill #1 is still under construction (Mill=0, Bakery=2), bridge Bakeries with Flour (not Bread!).
        cap.RunFrontierEconomy(4000, &hud);
        RequireMfgWire(sink.Bought.Contains(Enums.Goods.STORED_FLOUR) &&
            !sink.Bought.Contains(Enums.Goods.STORED_FOOD_BREAD),
            "Standing Bakeries awaiting Mill #1 during BuyRawAndCraft upgrade must bridge with STORED_FLOUR");

        // Once Mill #1 stands (Mill=1, Bakery=2), switch to Raw Wheat (115g/5) and stop buying Flour/Bread!
        sink.Clear();
        cap.counts[Mill] = 1;
        cap.nextFlourPurchase = 0;
        cap.nextWheatPurchase = 0;
        hud.game_time = 4300;
        cap.RunFrontierEconomy(4300, &hud);
        RequireMfgWire(cap.lastWheatTopUp.ShouldBuy &&
            sink.Bought.Contains(Enums.Goods.STORED_RAW_WHEAT) &&
            !sink.Bought.Contains(Enums.Goods.STORED_FLOUR) &&
            !sink.Bought.Contains(Enums.Goods.STORED_FOOD_BREAD),
            "Arid BuyRawAndCraft with Mill+Bakeries must buy STORED_RAW_WHEAT (115g/5) instead of Flour or Bread");

        // Discrete Double Rations on Arid Map (P=60, base25=0, localFood=0, total_food=130, gold=1400):
        // (a) No Bakery/Mill (Bread-only 8g/u) -> must NOT jump to Double Rations!
        MfgWiringOrderSink drSink;
        var drCap = CreateMfgCaptain("The Salt Widow", out drSink);
        drCap.frontierFarmland = 0;
        drCap.counts[Market] = 1; drCap.counts[Granary] = 1; drCap.counts[Stockpile] = 4; drCap.counts[Woodcutter] = 4;
        MarkTimberAndFoodHealthy(drCap, 5000);
        var drHud = default(E.PlayStateReturnData);
        drHud.game_time = 5000;
        drHud.population = 60;
        drHud.housing_cap = 64;
        drHud.popularity = 100;
        drHud.gold = 1400;
        drHud.total_food = 130;
        drHud.resources[GoodBread] = 130;
        drHud.resources[GoodWood] = 40;
        drHud.rationing = 2;
        drHud.tax_rate = 3;
        drHud.tax_popularity = 25;
        drHud.upcoming_total_popularity = 25; // base25 = 0 (no Inns)
        drHud.trade_buy_costs[GoodBread] = 40;
        drHud.trade_sell_costs[GoodBread] = 20;
        drHud.trade_buy_costs[GoodFlour] = 160;
        drHud.trade_buy_costs[GoodWheat] = 115;

        drCap.RunFrontierEconomy(5000, &drHud);
        RequireMfgWire(!drCap.lastDoubleRationsDecision.UseDoubleRations && drCap.lastEconomyDecision.Ration <= 3,
            "Arid Bread-only town (0 Bakeries) must NOT run Double Rations (got rat=" + drCap.lastEconomyDecision.Ration + ")");

        // (b) Flour-backed Bakeries (Mill=0, Bakery=8) -> unlocks Double Rations (rat=4) via BuyFlourAndBake!
        drSink.Clear();
        drCap.counts[Bakery] = 8;
        drCap.counts[Mill] = 0;
        drCap.RunFrontierEconomy(5050, &drHud);
        RequireMfgWire(drCap.lastDoubleRationsDecision.UseDoubleRations &&
            drCap.lastDoubleRationsDecision.FoodSourceMode == ManufacturingMode.BuyFlourAndBake &&
            drCap.lastEconomyDecision.Ration == 4 &&
            drSink.Rations.Contains(4),
            "Arid Flour-backed Bakeries (0 Mill, 8 Bakeries) must unlock Double Rations (rat=4) via BuyFlourAndBake");

        // (c) Inn flip on Flour-backed arid town (base25=+200): reverts Double Rations back to Normal (rat=2)!
        drSink.Clear();
        drHud.rationing = 4;
        drHud.rationing_popularity = 200;
        drHud.upcoming_total_popularity = 425; // base25 = 425 - 25 - 200 = +200 (Inns!)
        drCap.RunFrontierEconomy(5100, &drHud);
        RequireMfgWire(!drCap.lastDoubleRationsDecision.UseDoubleRations &&
            drCap.lastEconomyDecision.Ration == 2 &&
            drSink.Rations.Contains(2),
            "Once Inns supply +8 popularity, Flour-backed arid Double Rations must flip back to Normal (rat=2)");

        // (d) Scarce-grass Wheat-backed Mill+Bakeries (P=100, localFood=16/mo, Mill=1, Bakery=8):
        //     unlocks Double Rations via BuyRawAndCraft without Inns, and flips back to Normal (2) with Inns!
        drSink.Clear();
        drCap.counts[Mill] = 1;
        drCap.counts[Bakery] = 8;
        drCap.foodProdMo = 16.0;
        drHud.population = 100;
        drHud.housing_cap = 104;
        drHud.total_food = 150;
        drHud.resources[GoodBread] = 150;
        drHud.rationing = 2;
        drHud.rationing_popularity = 0;
        drHud.upcoming_total_popularity = 25; // base25 = 0
        drCap.RunFrontierEconomy(5150, &drHud);
        RequireMfgWire(drCap.lastDoubleRationsDecision.UseDoubleRations &&
            drCap.lastDoubleRationsDecision.FoodSourceMode == ManufacturingMode.BuyRawAndCraft &&
            drCap.lastEconomyDecision.Ration == 4 &&
            drSink.Rations.Contains(4),
            "Scarce-grass Wheat-backed Mill+Bakeries (no Inns) must unlock Double Rations (rat=4) via BuyRawAndCraft");

        drSink.Clear();
        drHud.rationing = 4;
        drHud.rationing_popularity = 200;
        drHud.upcoming_total_popularity = 425; // base25 = +200 (Inns!)
        drCap.RunFrontierEconomy(5200, &drHud);
        RequireMfgWire(!drCap.lastDoubleRationsDecision.UseDoubleRations &&
            drCap.lastEconomyDecision.Ration == 2 &&
            drSink.Rations.Contains(2),
            "Once Inns supply +8 popularity, scarce-grass Wheat-backed Double Rations must flip back to Normal (rat=2)");

        // (e) Cash reserve + PendingGoldDebits must block unsafe arid Double Rations upgrade!
        drSink.Clear();
        drHud.rationing = 2;
        drHud.rationing_popularity = 0;
        drHud.upcoming_total_popularity = 25; // base25 = 0
        drHud.gold = 550; // 3 Wheat lots = 345g; 550 - 50 pending - 200 reserve = 300 < 345 -> blocked!
        drCap.pendingTrades.Add(new ReplayTrade { Kind = "buy", Issued = 5250, Good = GoodWood, Quantity = 5, QuotedGold = -50 });
        drHud.game_time = 5250;
        drCap.RunFrontierEconomy(5250, &drHud);
        RequireMfgWire(!drCap.lastDoubleRationsDecision.UseDoubleRations && drCap.lastEconomyDecision.Ration < 4,
            "PendingGoldDebits + OperatingCashReserve must gate off unsafe arid Double Rations upgrade");
        drCap.pendingTrades.Clear();
    }

    // ---------------------------------------------------------------------------------------------
    // 2. 4-Way Ale / Brewery Switching (D: BuyAle, B: BuyRawHops+Brew, C: Bridged Hybrid, A: LocalOnly)
    // ---------------------------------------------------------------------------------------------
    private static void CheckFourWayAleBrewerySwitching()
    {
        // BuildOption catalog & FrontierBuildPlans must include both hops and brewer.
        var hopsOpt = BuildOption.Find("hops");
        var brewerOpt = BuildOption.Find("brewer");
        RequireMfgWire(hopsOpt != null && hopsOpt.Mapper == Enums.eMappers.MAPPER_HOPSFARM && hopsOpt.Structure == Enums.eStructs.STRUCT_HOPSFARM &&
            brewerOpt != null && brewerOpt.Mapper == Enums.eMappers.MAPPER_BREWER && brewerOpt.Structure == Enums.eStructs.STRUCT_BREWERS_WORKSHOP,
            "BuildOption.Catalog must expose hops (MAPPER_HOPSFARM) and brewer (MAPPER_BREWER)");

        MfgWiringOrderSink sink;
        var cap = CreateMfgCaptain("The Orchard Keeper", out sink);
        var builtPlans = cap.FrontierBuildPlans();
        RequireMfgWire(builtPlans.Any(p => p.Type == HopsFarm) && builtPlans.Any(p => p.Type == Brewer),
            "FrontierBuildPlans must include both HopsFarm and Brewer plans");

        var hopsPlan = new Plan("hops", 4, 85);
        var brewerPlan = new Plan("brewer", 4, 32);

        cap.counts[Market] = 1;
        cap.counts[Granary] = 1;
        cap.counts[Stockpile] = 4;
        cap.counts[Woodcutter] = 4;
        cap.counts[Bakery] = 2;
        cap.counts[Mill] = 1;
        MarkTimberAndFoodHealthy(cap, 2500);

        var hud = default(E.PlayStateReturnData);
        hud.population = 60;
        hud.housing_cap = 72;
        hud.popularity = 100;
        hud.total_food = 60;
        hud.resources[GoodBread] = 60;
        hud.resources[GoodWheat] = 5;
        hud.rationing = 2;
        hud.tax_rate = 3;
        hud.tax_popularity = 25;
        hud.upcoming_total_popularity = 225;
        hud.trade_buy_costs[GoodAle] = 100;
        hud.trade_buy_costs[GoodHops] = 75;
        hud.trade_buy_costs[GoodWood] = 20;

        // Mode D: BuyAle on 0-oasis short horizon (H=6.0m, 1 Inn, empty Ale, 0 wood).
        cap.frontierFarmland = 0;
        cap.counts[Inn] = 1;
        cap.counts[Brewer] = 0;
        cap.counts[HopsFarm] = 0;
        cap.peaceActive = true;
        cap.peaceEndClock = 7300; // 4800t = 6.0m remaining
        hud.game_time = 2500;
        hud.gold = 800;
        hud.resources[GoodWood] = 0;
        hud.resources[GoodAle] = 0;
        hud.resources[GoodHops] = 0;
        cap.RunFrontierEconomy(2500, &hud);
        RequireMfgWire(cap.frontierAleDecision.Mode == AleSupplyMode.BuyAle &&
            cap.FrontierSupplyGoal(brewerPlan, 4) == 0 &&
            !cap.FrontierBuildAllowed(brewerPlan, &hud) &&
            sink.Bought.Contains(Enums.Goods.STORED_FOOD_ALE) &&
            !sink.Bought.Contains(Enums.Goods.STORED_RAW_HOPS),
            "Mode D (0-oasis H=6m, 1 Inn) must pick BuyAle, suppress Breweries, and buy finished Ale");

        // Mode B: BuyRawHopsAndBrew on 0-oasis H>=12m (2 Inns, 20 wood).
        sink.Clear();
        cap.nextAlePurchase = 0;
        cap.nextHopsPurchase = 0;
        cap.counts[Inn] = 2;
        cap.peaceEndClock = 12100; // 9600t = 12.0m remaining
        hud.game_time = 2500;
        hud.gold = 900;
        hud.resources[GoodWood] = 20;
        hud.resources[GoodAle] = 0;
        hud.resources[GoodHops] = 0;
        cap.RefreshFrontierFoodMix(&hud);
        RequireMfgWire(cap.frontierAleDecision.Mode == AleSupplyMode.BuyRawHopsAndBrew &&
            cap.FrontierSupplyGoal(brewerPlan, 4) >= 1 &&
            cap.FrontierSupplyGoal(hopsPlan, 4) == 0 &&
            cap.FrontierBuildAllowed(brewerPlan, &hud) &&
            !cap.FrontierBuildAllowed(hopsPlan, &hud),
            "Mode B (0-oasis H=12m, 2 Inns) must pick BuyRawHopsAndBrew, allow Brewery, and block HopsFarm");

        // Standing Brewery at StockAle=0, StockHops=0: MUST buy BOTH 1 bridging Ale lot AND Raw Hops (75g/5), and NEVER sell Hops!
        cap.counts[Brewer] = 1;
        hud.resources[GoodHops] = 0;
        cap.RunFrontierEconomy(2500, &hud);
        RequireMfgWire(sink.Bought.Contains(Enums.Goods.STORED_FOOD_ALE) &&
            sink.Bought.Contains(Enums.Goods.STORED_RAW_HOPS) &&
            cap.lastHopsTopUp.ShouldBuy &&
            !sink.Sold.Contains(Enums.Goods.STORED_RAW_HOPS),
            "Mode B standing Brewery with empty Ale+Hops must bridge 1 Ale lot AND buy Raw Hops without selling Hops");

        // Once bridging Ale arrives (StockAle=3), stop buying finished Ale and continue Raw Hops top-ups; protect Hops from sale!
        sink.Clear();
        cap.nextAlePurchase = 0;
        cap.nextHopsPurchase = 0;
        hud.game_time = 2800;
        hud.resources[GoodAle] = 3;
        hud.resources[GoodHops] = 1; // below trigger ceil(1 + 1.0*0.75) = 2
        cap.RunFrontierEconomy(2800, &hud);
        RequireMfgWire(!sink.Bought.Contains(Enums.Goods.STORED_FOOD_ALE) &&
            sink.Bought.Contains(Enums.Goods.STORED_RAW_HOPS) &&
            !sink.Sold.Contains(Enums.Goods.STORED_RAW_HOPS),
            "Mode B with buffered Ale (3) and low Hops (1) must buy only Raw Hops and never liquidate Hops");

        // PendingGoldDebits + OperatingCashReserve guard on Raw Hops (75g/5):
        // gold=324, pending=50 -> avail=274 (< 200+75=275) -> blocked; gold=325 -> allowed!
        sink.Clear();
        cap.nextHopsPurchase = 0;
        hud.game_time = 3100;
        hud.gold = 324;
        hud.resources[GoodHops] = 0;
        cap.pendingTrades.Add(new ReplayTrade { Kind = "buy", Issued = 3100, Good = GoodWood, Quantity = 5, QuotedGold = -50 });
        cap.RunFrontierEconomy(3100, &hud);
        RequireMfgWire(!cap.lastHopsTopUp.ShouldBuy && cap.lastHopsTopUp.BlockedByCashReserve &&
            !sink.Bought.Contains(Enums.Goods.STORED_RAW_HOPS),
            "Raw Hops top-up must be blocked when gold - PendingGoldDebits - 75 < OperatingCashReserve (200)");
        cap.pendingTrades.Clear();
        sink.Clear();
        hud.gold = 275; // exact 200 + 75
        cap.RunFrontierEconomy(3150, &hud);
        RequireMfgWire(cap.lastHopsTopUp.ShouldBuy && sink.Bought.Contains(Enums.Goods.STORED_RAW_HOPS),
            "Raw Hops top-up must unlock at exact gold=275 (200 reserve + 75 lot)");

        // Mode C: Hybrid Local Hops + Bridging on 1+ oasis H>=24m (4 Inns, never running Inns dry during 8m ramp!).
        MfgWiringOrderSink hybSink;
        var hybCap = CreateMfgCaptain("The Orchard Keeper", out hybSink);
        hybCap.frontierFarmland = 40; // 640 oasis tiles
        hybCap.counts[Market] = 1; hybCap.counts[Granary] = 1; hybCap.counts[Stockpile] = 4;
        hybCap.counts[Woodcutter] = 4; hybCap.counts[WheatFarm] = 2; hybCap.counts[Mill] = 1; hybCap.counts[Bakery] = 4;
        hybCap.counts[Inn] = 4;
        hybCap.peaceActive = true;
        hybCap.peaceEndClock = 72001; // H capped at 24.0m
        MarkTimberAndFoodHealthy(hybCap, 2500);

        var hybHud = hud;
        hybHud.game_time = 2500;
        hybHud.population = 100;
        hybHud.housing_cap = 112;
        hybHud.gold = 1200;
        hybHud.resources[GoodWood] = 100;
        hybHud.resources[GoodAle] = 0;
        hybHud.resources[GoodHops] = 0;
        hybCap.RefreshFrontierFoodMix(&hybHud);
        RequireMfgWire(hybCap.frontierAleDecision.Mode == AleSupplyMode.Hybrid &&
            hybCap.frontierAleDecision.NeedsBridgingAleLot &&
            hybCap.frontierAleDecision.TargetHopsFarms >= 2 &&
            hybCap.frontierAleDecision.TargetBreweries >= 1 &&
            hybCap.FrontierBuildAllowed(hopsPlan, &hybHud) &&
            hybCap.FrontierBuildAllowed(brewerPlan, &hybHud),
            "Mode C (fertile H=24m, 4 Inns, empty Ale) must select Hybrid, allow HopsFarm + Brewery, and require bridging Ale");

        // Before Brewery #1 finishes construction (Brewer=0, HopsFarm=1, StockAle=1 < 4 Inns),
        // bridge with STORED_FOOD_ALE so open Inns NEVER run dry!
        hybCap.counts[HopsFarm] = 1;
        hybCap.counts[Brewer] = 0;
        hybHud.resources[GoodAle] = 1;
        hybCap.RunFrontierEconomy(2450, &hybHud);
        RequireMfgWire(hybSink.Bought.Contains(Enums.Goods.STORED_FOOD_ALE) &&
            !hybSink.Bought.Contains(Enums.Goods.STORED_RAW_HOPS),
            "Mode C awaiting Brewery #1 construction must keep bridging Ale (never letting Inns run dry) and defer Hops");

        // Freshly built HopsFarm=2 + Brewer=2 during 8m ramp (not yet ramped!):
        // Cold start buys BOTH bridging Ale AND ramp Hops top-up!
        hybSink.Clear();
        hybCap.nextAlePurchase = 0;
        hybCap.nextHopsPurchase = 0;
        hybHud.resources[GoodAle] = 0;
        hybHud.resources[GoodHops] = 0;
        hybCap.counts[HopsFarm] = 2;
        hybCap.counts[Brewer] = 2;
        hybCap.RunFrontierEconomy(2500, &hybHud);
        RequireMfgWire(!hybCap.IsHopsFarmRamped(2500) &&
            hybSink.Bought.Contains(Enums.Goods.STORED_FOOD_ALE) &&
            hybSink.Bought.Contains(Enums.Goods.STORED_RAW_HOPS) &&
            !hybSink.Sold.Contains(Enums.Goods.STORED_RAW_HOPS),
            "Mode C during 8m Hops ramp must bridge Ale (stockAle=0) AND buy ramp Hops lots without selling Hops");

        // Same-tick spend protection: gold=350 -> buys bridging Ale (100g -> 250g left),
        // then blocks same-tick Raw Hops (250 - 75 = 175 < 200 OperatingCashReserve)!
        hybSink.Clear();
        hybCap.nextAlePurchase = 0;
        hybCap.nextHopsPurchase = 0;
        hybHud.game_time = 3000;
        hybHud.gold = 350;
        hybHud.resources[GoodAle] = 0;
        hybHud.resources[GoodHops] = 0;
        hybCap.RunFrontierEconomy(3000, &hybHud);
        RequireMfgWire(hybSink.Bought.Contains(Enums.Goods.STORED_FOOD_ALE) &&
            !hybSink.Bought.Contains(Enums.Goods.STORED_RAW_HOPS) &&
            hybCap.lastHopsTopUp.BlockedByCashReserve,
            "Same-tick bridging Ale (100g) at gold=350 must deduct spend before Hops check so gold stays >= 200 reserve");

        // Mode A: LocalOnly once Hops Farms finish 6.75m ramp (>= 5400t) and Ale/Hops are buffered!
        hybSink.Clear();
        hybCap.nextAlePurchase = 0;
        hybCap.nextHopsPurchase = 0;
        hybCap.counts[Inn] = 2; // 1.0/mo demand covered by 2 ramped HopsFarms (2.0/mo)
        hybHud.game_time = 2500 + 5500; // 8000 >= 2500 + 5400 -> ramped!
        hybHud.gold = 1200;
        hybHud.resources[GoodAle] = 5;
        hybHud.resources[GoodHops] = 4;
        hybCap.RunFrontierEconomy(8000, &hybHud);
        RequireMfgWire(hybCap.IsHopsFarmRamped(8000) &&
            hybCap.frontierAleDecision.Mode == AleSupplyMode.LocalOnly &&
            !hybSink.Bought.Contains(Enums.Goods.STORED_FOOD_ALE) &&
            !hybSink.Bought.Contains(Enums.Goods.STORED_RAW_HOPS),
            "Mode A once HopsFarms are ramped and Ale/Hops buffered must select LocalOnly with zero market purchases");
    }

    // ---------------------------------------------------------------------------------------------
    // 3. All-9-Chain Hybrid Make+Buy Raw-Material Top-Ups & Strict Reserve / PendingGoldDebits Guards
    // ---------------------------------------------------------------------------------------------
    private static void CheckAll9ChainHybridTopUpsAndReserveGuards()
    {
        // (a) Wood top-up (20g/5) for active Fletchers / Poleturners (Crossbow, Bow, Pike, Spear chains).
        MfgWiringOrderSink woodSink;
        var woodCap = CreateMfgCaptain("The Salt Widow", out woodSink);
        woodCap.frontierFarmland = 40;
        woodCap.counts[Market] = 1; woodCap.counts[Granary] = 1; woodCap.counts[Stockpile] = 4;
        woodCap.counts[Armoury] = 1; woodCap.counts[StoneBarracks] = 1;
        woodCap.counts[WheatFarm] = 3; woodCap.counts[Mill] = 1; woodCap.counts[Bakery] = 6;
        woodCap.counts[Woodcutter] = 0; // Timber depleted/stalled!
        woodCap.counts[Fletcher] = 2;   // 3.0 wood/mo
        woodCap.counts[Poleturner] = 1; // 1.0 wood/mo -> total 4.0 wood/mo deficit -> trigger ceil(3 + 3.0) = 6
        woodCap.workforce.Observe(Bakery, 0, 1, 1);
        woodCap.foodOutput.Observe(500, 10, true);
        woodCap.foodOutput.Observe(2000, 50, true);

        var wHud = default(E.PlayStateReturnData);
        wHud.game_time = 2500;
        wHud.population = 60;
        wHud.housing_cap = 68;
        wHud.popularity = 100;
        wHud.total_food = 60;
        wHud.resources[GoodBread] = 60;
        wHud.resources[GoodWood] = 2; // trough (< trigger 6)
        wHud.resources[GoodCrossbows] = 4;
        wHud.resources[GoodLeatherArmour] = 10;
        wHud.resources[GoodPikes] = 2;
        wHud.rationing = 2;
        wHud.tax_rate = 3;
        wHud.trade_buy_costs[GoodWood] = 20;

        // Gold=225 (below old 300g wood floor, above OperatingCashReserve 200 + 20 = 220!) -> hybrid Wood top-up fires!
        wHud.gold = 225;
        woodCap.RunFrontierEconomy(2500, &wHud);
        RequireMfgWire(woodCap.lastWoodTopUp.ShouldBuy &&
            woodCap.lastWoodTopUp.TriggerThreshold == 6 &&
            woodSink.Bought.Contains(Enums.Goods.STORED_WOOD_PLANKS),
            "Active Fletchers+Poleturners facing wood trough (2 < 6) at gold=225 must trigger 20g/5 Wood top-up");

        // PendingGoldDebits guard: gold=250 with 31g pending debit -> avail=219 (< 220) -> BLOCKED!
        woodSink.Clear();
        woodCap.nextWoodTopUp = 0;
        wHud.game_time = 2700;
        wHud.gold = 250;
        woodCap.pendingTrades.Add(new ReplayTrade { Kind = "buy", Issued = 2700, Good = GoodBread, Quantity = 5, QuotedGold = -31 });
        woodCap.RunFrontierEconomy(2700, &wHud);
        RequireMfgWire(!woodCap.lastWoodTopUp.ShouldBuy && woodCap.lastWoodTopUp.BlockedByCashReserve &&
            !woodSink.Bought.Contains(Enums.Goods.STORED_WOOD_PLANKS),
            "Wood hybrid top-up must be blocked when gold - PendingGoldDebits - 20 < OperatingCashReserve (200)");
        woodCap.pendingTrades.Clear();

        // Healthy local timber (4 Woodcutters = 16/mo > 4/mo workshop demand) -> 0 deficit -> no hybrid wood top-up!
        woodSink.Clear();
        woodCap.nextWoodTopUp = 0;
        woodCap.counts[Woodcutter] = 4;
        MarkTimberAndFoodHealthy(woodCap, 2900);
        wHud.game_time = 2900;
        wHud.gold = 250; // below 300 legacy floor so only hybrid top-up could fire
        woodCap.RunFrontierEconomy(2900, &wHud);
        RequireMfgWire(!woodCap.lastWoodTopUp.ShouldBuy && !woodSink.Bought.Contains(Enums.Goods.STORED_WOOD_PLANKS),
            "Flowing local woodcutters (16/mo > 4/mo demand) must not trigger unnecessary hybrid Wood top-ups");

        // (b) Hybrid Raw Wheat (115g/5) top-up on scarce-oasis map (1 ramped Wheat Farm + Mill + 6 Bakeries).
        MfgWiringOrderSink wheatSink;
        var wheatCap = CreateMfgCaptain("The Bellfounder", out wheatSink);
        wheatCap.frontierFarmland = 6; // ~96 tiles (1 Wheat Farm -> partial oasis Hybrid!)
        wheatCap.counts[Market] = 1; wheatCap.counts[Granary] = 1; wheatCap.counts[Stockpile] = 4;
        wheatCap.counts[Woodcutter] = 4; wheatCap.counts[WheatFarm] = 1; wheatCap.counts[Mill] = 1; wheatCap.counts[Bakery] = 6;
        wheatCap.hasObservedWheatFarm = true;
        wheatCap.firstWheatFarmClock = 0;
        MarkTimberAndFoodHealthy(wheatCap, 4000);

        var whHud = default(E.PlayStateReturnData);
        whHud.game_time = 4000; // >= 3200t -> WheatFarm #1 ramped (0.9375 wheat/mo < 1.96 wheat/mo demand -> Hybrid!)
        whHud.population = 100;
        whHud.housing_cap = 104;
        whHud.popularity = 100;
        whHud.total_food = 35;
        whHud.resources[GoodBread] = 35;
        whHud.resources[GoodWood] = 40;
        whHud.resources[GoodWheat] = 1; // < trigger ceil(1 + 1.02*0.75) = 2
        whHud.resources[GoodFlour] = 0;
        whHud.rationing = 2;
        whHud.tax_rate = 3;
        whHud.trade_buy_costs[GoodWheat] = 115;

        whHud.gold = 315; // exact 200 + 115
        wheatCap.RunFrontierEconomy(4000, &whHud);
        RequireMfgWire(wheatCap.frontierBreadPlan.Mode == ManufacturingMode.Hybrid &&
            wheatCap.lastWheatTopUp.ShouldBuy &&
            wheatSink.Bought.Contains(Enums.Goods.STORED_RAW_WHEAT),
            "Scarce-oasis 1-WheatFarm Hybrid Bread chain must trigger Raw Wheat (115g/5) top-up at exact gold=315");

        wheatSink.Clear();
        wheatCap.nextWheatPurchase = 0;
        whHud.game_time = 4400;
        whHud.gold = 364;
        wheatCap.pendingTrades.Add(new ReplayTrade { Kind = "buy", Issued = 4400, Good = GoodWood, Quantity = 5, QuotedGold = -50 });
        wheatCap.RunFrontierEconomy(4400, &whHud);
        RequireMfgWire(!wheatCap.lastWheatTopUp.ShouldBuy && wheatCap.lastWheatTopUp.BlockedByCashReserve &&
            !wheatSink.Bought.Contains(Enums.Goods.STORED_RAW_WHEAT),
            "Hybrid Raw Wheat top-up must respect PendingGoldDebits + OperatingCashReserve (364-50-115=199 < 200)");
        wheatCap.pendingTrades.Clear();

        // (c) Hybrid Raw Iron (225g/5) top-up for Armourers + Blacksmiths (MetalArmour, Mace, Sword chains)
        //     EVEN on a map WITH local iron when 1 IronMine (1.5/mo) trails 3 active iron workshops (3.0/mo)!
        MfgWiringOrderSink ironSink;
        var ironCap = CreateMfgCaptain("The Salt Widow", out ironSink);
        ironCap.frontierIron = true;
        ironCap.frontierFarmland = 40;
        ironCap.counts[Market] = 1; ironCap.counts[Granary] = 1; ironCap.counts[Stockpile] = 4;
        ironCap.counts[Armoury] = 1; ironCap.counts[StoneBarracks] = 1;
        ironCap.counts[Woodcutter] = 4; ironCap.counts[WheatFarm] = 3; ironCap.counts[Mill] = 1; ironCap.counts[Bakery] = 6;
        ironCap.counts[IronMine] = 1;
        ironCap.counts[Armourer] = 2;
        ironCap.counts[Blacksmith] = 1; // 3 active iron workshops (3.0/mo) vs 1 ramped mine (1.5/mo) -> 1.5/mo deficit!
        ironCap.hasObservedIronMine = true;
        ironCap.firstIronMineClock = 0;
        MarkTimberAndFoodHealthy(ironCap, 3000);

        var iHud = default(E.PlayStateReturnData);
        iHud.game_time = 3000;
        iHud.population = 60;
        iHud.housing_cap = 68;
        iHud.popularity = 100;
        iHud.total_food = 60;
        iHud.resources[GoodBread] = 60;
        iHud.resources[GoodWood] = 60;
        iHud.resources[GoodCrossbows] = 15;
        iHud.resources[GoodLeatherArmour] = 15;
        iHud.resources[GoodIron] = 2; // < trigger ceil(3 + 1.5*0.75) = 5
        iHud.resources[GoodMetalArmour] = 2;
        iHud.resources[GoodSwords] = 6;
        iHud.resources[GoodMaces] = 6;
        iHud.rationing = 2;
        iHud.tax_rate = 3;
        iHud.trade_buy_costs[GoodIron] = 225;

        iHud.gold = 425; // exact 200 + 225
        ironCap.RunFrontierEconomy(3000, &iHud);
        RequireMfgWire(ironCap.lastIronTopUp.ShouldBuy &&
            ironCap.lastIronTopUp.TriggerThreshold == 5 &&
            ironSink.Bought.Contains(Enums.Goods.STORED_IRON_INGOTS) &&
            !ironSink.Sold.Contains(Enums.Goods.STORED_IRON_INGOTS) &&
            !ironSink.Sold.Contains(Enums.Goods.STORED_SWORDS) &&
            !ironSink.Sold.Contains(Enums.Goods.STORED_MACES),
            "Hybrid iron town (3 forges vs 1 mine) with iron=2 (<5) at gold=425 must buy Raw Iron (225g/5) and preserve Swords/Maces");

        // PendingGoldDebits guard on Iron top-up: gold=474, pending=50 -> avail=424 < 425 -> BLOCKED!
        ironSink.Clear();
        ironCap.nextIronTopUp = 0;
        iHud.game_time = 3300;
        iHud.gold = 474;
        ironCap.pendingTrades.Add(new ReplayTrade { Kind = "buy", Issued = 3300, Good = GoodWood, Quantity = 5, QuotedGold = -50 });
        ironCap.RunFrontierEconomy(3300, &iHud);
        RequireMfgWire(!ironCap.lastIronTopUp.ShouldBuy && ironCap.lastIronTopUp.BlockedByCashReserve &&
            !ironSink.Bought.Contains(Enums.Goods.STORED_IRON_INGOTS),
            "Hybrid Raw Iron top-up must be blocked when gold - PendingGoldDebits - 225 < OperatingCashReserve (200)");
        ironCap.pendingTrades.Clear();

        // Verify FrontierSiege recruits Blacksmith Swordsmen and respects PendingGoldDebits for non-Copper Frontier lords!
        ironCap.peaceActive = false;
        ironCap.nextFrontierHire = 0;
        iHud.peasants_available_for_troops = 16;
        iHud.resources[GoodCrossbows] = 0;
        iHud.resources[GoodPikes] = 0;
        iHud.resources[GoodBows] = 0;
        iHud.resources[GoodSwords] = 5;
        iHud.resources[GoodMetalArmour] = 5;
        iHud.gold = 220;
        ironCap.pendingTrades.Add(new ReplayTrade { Kind = "buy", Issued = 3300, Good = GoodIron, Quantity = 5, QuotedGold = -200 });
        ironSink.Clear();
        ironCap.RecruitFrontier(3300, &iHud);
        RequireMfgWire(ironSink.Recruited.Count == 0,
            "RecruitFrontier must respect PendingGoldDebits for non-Copper Frontier lords so committed trade cash is not double-spent");
        ironCap.pendingTrades.Clear();
        iHud.gold = 300;
        ironCap.RecruitFrontier(3310, &iHud);
        RequireMfgWire(ironSink.Recruited.Count == 1 && ironSink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_SWORDSMAN,
            "RecruitFrontier must recruit stocked Swordsmen when Blacksmith Swords + Metal Armour are available");

        // Verify Maceman recruitment when Blacksmith Maces + Leather Armour are stocked.
        ironSink.Clear();
        ironCap.nextFrontierHire = 0;
        iHud.game_time = 3350;
        iHud.resources[GoodSwords] = 0;
        iHud.resources[GoodMaces] = 5;
        iHud.resources[GoodLeatherArmour] = 5;
        ironCap.RecruitFrontier(3350, &iHud);
        RequireMfgWire(ironSink.Recruited.Count == 1 && ironSink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_MACEMAN,
            "RecruitFrontier must recruit stocked Macemen when Blacksmith Maces + Leather Armour are available");

        // (d) Hybrid Leather (125g/5) top-up (Chain 9: BuyRaw infeasible -> Local Dairy+Tanner + BuyFinished Leather!):
        //     2 Fletchers (3.0/mo xbow demand) outpace 2 ramped Dairies + 1 Tanner (1.0/mo local leather -> 2.0/mo deficit);
        //     even when Crossbows == Leather (2 == 2, NOT yet stranded!), hybrid top-up buys Leather before a stall!
        MfgWiringOrderSink leatherSink;
        var leatherCap = CreateMfgCaptain("The Bellfounder", out leatherSink);
        leatherCap.frontierFarmland = 80; // 1,280 oasis tiles (oasis-rich -> CrossbowPrimary)
        leatherCap.counts[Market] = 1; leatherCap.counts[Granary] = 1; leatherCap.counts[Stockpile] = 4;
        leatherCap.counts[Armoury] = 1; leatherCap.counts[StoneBarracks] = 1;
        leatherCap.counts[Woodcutter] = 4; leatherCap.counts[WheatFarm] = 3; leatherCap.counts[Mill] = 1; leatherCap.counts[Bakery] = 6;
        leatherCap.counts[Fletcher] = 2;
        leatherCap.counts[DairyFarm] = 2;
        leatherCap.counts[Tanner] = 1;
        leatherCap.hasObservedDairyFarm = true;
        leatherCap.firstDairyFarmClock = 0;
        MarkTimberAndFoodHealthy(leatherCap, 3000);

        var lHud = default(E.PlayStateReturnData);
        lHud.game_time = 3000;
        lHud.population = 60;
        lHud.housing_cap = 68;
        lHud.popularity = 100;
        lHud.total_food = 60;
        lHud.resources[GoodBread] = 60;
        lHud.resources[GoodWood] = 60;
        lHud.resources[GoodCrossbows] = 2;
        lHud.resources[GoodLeatherArmour] = 2; // NOT stranded (2==2), yet < trigger ceil(2 + 2.0*0.75) = 4!
        lHud.rationing = 2;
        lHud.tax_rate = 3;
        lHud.trade_buy_costs[GoodLeatherArmour] = 125;

        lHud.gold = 325; // exact 200 + 125
        leatherCap.RunFrontierEconomy(3000, &lHud);
        RequireMfgWire(leatherCap.lastLeatherTopUp.ShouldBuy &&
            leatherCap.lastLeatherTopUp.TriggerThreshold == 4 &&
            leatherSink.Bought.Contains(Enums.Goods.STORED_LEATHER_ARMOUR),
            "Hybrid Dairy+Tanner trailing 2 Crossbow Fletchers (leather=2 < trigger 4) must trigger 125g/5 Leather top-up at gold=325");

        leatherSink.Clear();
        leatherCap.nextLeatherTopUp = 0;
        lHud.game_time = 3300;
        lHud.gold = 374;
        leatherCap.pendingTrades.Add(new ReplayTrade { Kind = "buy", Issued = 3300, Good = GoodWood, Quantity = 5, QuotedGold = -50 });
        leatherCap.RunFrontierEconomy(3300, &lHud);
        RequireMfgWire(!leatherCap.lastLeatherTopUp.ShouldBuy && leatherCap.lastLeatherTopUp.BlockedByCashReserve &&
            !leatherSink.Bought.Contains(Enums.Goods.STORED_LEATHER_ARMOUR),
            "Hybrid Leather top-up must be blocked when gold - PendingGoldDebits - 125 < OperatingCashReserve (200)");
    }
}
