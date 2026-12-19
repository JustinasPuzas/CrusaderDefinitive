using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class BenchmarkRegressions9cbec5dcChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: 9cbec5dc regressions - 0 Leather buy/sell ping-pong flips, saturated-stockpile stone block & wood-first relief & pre-seal stone protection, Bow Ridge sloped Quarry cursor expansion/0x0080 rock, and exposed/state-3 Woodcutter cooldown & cap.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckBenchmarkRegressions9cbec5dc();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class Reg9cOrderSink : INativeOrderSink
    {
        internal readonly List<Enums.Goods> Bought = new List<Enums.Goods>();
        internal readonly List<Enums.Goods> Sold = new List<Enums.Goods>();
        internal readonly List<Tuple<Enums.eMappers, int, int>> PlacedMapTools = new List<Tuple<Enums.eMappers, int, int>>();

        public void Clear()
        {
            Bought.Clear();
            Sold.Clear();
            PlacedMapTools.Clear();
        }

        public int GameAction(int action, int structureId, int value, int value2)
        {
            var cmd = (Enums.GameActionCommand)action;
            if (cmd == Enums.GameActionCommand.BuyGoods) Bought.Add((Enums.Goods)value);
            else if (cmd == Enums.GameActionCommand.SellGoods) Sold.Add((Enums.Goods)value);
            return 1;
        }

        public int StartMapAction(int mapper) { return 1; }
        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState)
        {
            PlacedMapTools.Add(Tuple.Create((Enums.eMappers)mapper, x, y));
            return 1;
        }
        public void SetAppMode(int appMode, int appSubMode) { }
    }

    internal static void CheckBenchmarkRegressions9cbec5dc()
    {
        CheckCraterLakeZeroLeatherPingPong();
        CheckBorderPatrolStonePingPongAndPreSealProtection();
        CheckBowRidgeSlopedQuarryCursorExpansionAndCliffRules();
        CheckRiverCrossingWoodcutterZoneCooldownAndState3Cap();
    }

    private static void Require9c(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("9cbec5dc check failed: " + reason);
    }

    private static int Key9c(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo Ground9c(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = 0x00
        };
    }

    private static Captain Create9cCaptain(string lord, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, TeamEnclosure tier1, out Reg9cOrderSink sink)
    {
        sink = new Reg9cOrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) =>
            typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(cap, val);
        set("seat", 1);
        set("opponents", new HashSet<int> { 2 });
        set("alliedLords", new HashSet<int>());
        set("frontierName", lord);
        set("specialty", FrontierLords.Role(lord));
        set("frontierBuilders", new[] { 1 });
        set("home", keep);
        set("enemy", enemyKeep);
        set("ownGranary", new Building { Id = 19, Owner = 1, Type = Granary, X = keep.X + 8, Y = keep.Y });
        set("playerOrders", new PlayerOrders(1, sink));
        set("readScore", (Func<E.multiplayer_stats_export>)(() => default(E.multiplayer_stats_export)));
        set("mapperAvailable", (Func<int, bool>)(_ => true));
        set("layerTerrain", read);
        set("mineralTerrain", read);
        set("castleTerrain", read);
        set("shared", tier1);
        set("ringStage", tier1 == null ? 0 : 1);
        set("counts", new Dictionary<int, int>());
        set("trials", new Dictionary<int, int>());
        set("lastTrial", new Dictionary<int, int>());
        set("events", new List<object>());
        set("stoneSiteTries", new Dictionary<int, int>());
        set("mineralRetryAfter", new Dictionary<int, int>());
        set("settlementRequests", new Dictionary<int, SettlementRequest>());
        set("estateRetries", new Dictionary<int, EstateRetry>());
        set("orchardTimeouts", new Dictionary<int, int>());
        set("innTimeouts", new Dictionary<int, int>());
        set("pendingTrades", new List<ReplayTrade>());
        set("closedWorkerGates", new Dictionary<int, ClosedWorkerGate>());
        set("allyDefenses", new Dictionary<int, AllyDefenses>());
        set("curtain", new List<Site>());
        set("previousPerimeters", new List<TeamEnclosure>());
        set("frontierMoat", new List<MoatCell>());
        set("resourceRoads", new HashSet<int>());
        set("deposits", new Dictionary<int, List<int>>());
        set("marketRequests", new int[(int)Enums.Goods.Count]);
        set("workforce", new WorkforceBudget());
        set("timberOutput", new WorkforceOutput());
        set("foodOutput", new WorkforceOutput());
        set("observedWorkplaceSlots", new Dictionary<int, int>());
        set("layerObservedSites", new HashSet<string>());
        set("layerRepairSites", new Dictionary<TeamEnclosure, List<Site>>());
        set("layerCapacity", new Dictionary<TeamEnclosure, List<TeamEnclosure.CapacitySite>>());
        set("castleLayerChanges", new List<object>());
        set("castleServiceChanges", new List<object>());
        set("layerServiceDiagnostics", new Dictionary<string, int>());
        set("layerServiceAttempts", new List<LayerServiceAttempt>());
        set("layerPlacementRetryAfter", new Dictionary<string, int>());
        set("layerRejectedSites", new Dictionary<string, int>());
        set("recruitSiteRetryAfter", new Dictionary<int, int>());
        set("stockpileSiteRetryAfter", new Dictionary<int, int>());
        set("frontierRoster", new Dictionary<int, int>());
        set("frontierHireFloor", new Dictionary<int, int>());
        set("frontierHireTick", new Dictionary<int, int>());
        set("frontierHomeGuard", new HashSet<uint>());
        set("ownMix", new int[5]);
        set("ownFletchers", new HashSet<int>());
        set("ownPoleturners", new HashSet<int>());
        set("placement", new Random(438));
        set("foodProdSampleClock", -1);
        set("observedRationing", 2);
        set("nextTax", int.MaxValue);
        set("nextVarietyBuy", int.MaxValue);
        set("previousFoodBuy", -1);
        set("lastFoodBuy", -1);
        set("previousWoodBuy", -1);
        set("lastWoodBuy", -1);
        cap.SetPeaceMinutes(30);
        return cap;
    }

    // =========================================================================
    // 1. P0: Zero Leather Buy/Sell Ping-Pong at pop<=80 with crossbows=21 (Crater Lake)
    // =========================================================================
    private static void CheckCraterLakeZeroLeatherPingPong()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 600 };
        Func<int, int, E.LogicDebugInfo> plain = (x, y) => Ground9c(8);

        foreach (int pop in new[] { 48, 64, 80, 100 }) {
            foreach (int startLeather in new[] { 15, 20, 25, 31, 36, 45 }) {
                Reg9cOrderSink sink;
                var cap = Create9cCaptain("The Copper Rider", keep, enemy, plain, null, out sink);
                cap.peaceActive = true;
                cap.peaceEndClock = 72001;
                cap.frontierFarmland = 40;
                cap.counts[Market] = 1;
                cap.counts[Granary] = 1;
                cap.counts[Stockpile] = 4;
                cap.counts[Armoury] = 1;
                cap.counts[StoneBarracks] = 1;
                cap.counts[Fletcher] = 2;
                cap.counts[Woodcutter] = 4;
                cap.counts[WheatFarm] = 2;
                cap.counts[Mill] = 1;
                cap.counts[Bakery] = 4;
                cap.workforce.Observe(Woodcutter, 0, 1, 1);
                cap.workforce.Observe(Bakery, 0, 1, 1);
                cap.timberOutput.Observe(500, 40, true);
                cap.foodOutput.Observe(500, 40, true);

                var hud = default(E.PlayStateReturnData);
                hud.population = pop;
                hud.housing_cap = pop + 8;
                hud.popularity = 100;
                hud.gold = 1500;
                hud.total_food = 120;
                hud.resources[GoodBread] = 120;
                hud.resources[GoodWood] = 60;
                hud.resources[GoodCrossbows] = 21;
                hud.resources[GoodLeatherArmour] = startLeather;
                hud.rationing = 2;
                hud.tax_rate = 3;
                hud.trade_buy_costs[GoodLeatherArmour] = 125;
                hud.trade_sell_costs[GoodLeatherArmour] = 60;
                hud.trade_buy_amounts[GoodLeatherArmour] = 5;
                hud.trade_sell_amounts[GoodLeatherArmour] = 5;

                int flips = 0, lastDir = 0, buys = 0, sells = 0;
                for (int step = 0; step < 40; step++) {
                    int tick = 5000 + step * 50;
                    hud.game_time = tick;
                    sink.Clear();
                    cap.RunFrontierEconomy(tick, &hud);
                    bool bought = sink.Bought.Contains(Enums.Goods.STORED_LEATHER_ARMOUR);
                    bool sold = sink.Sold.Contains(Enums.Goods.STORED_LEATHER_ARMOUR);
                    Require9c(!(bought && sold),
                        "same-tick Leather buy AND sell at pop=" + pop + " leather=" + hud.resources[GoodLeatherArmour]);
                    if (sold) {
                        hud.resources[GoodLeatherArmour] -= 5;
                        hud.gold += 60;
                        sells++;
                        if (lastDir == 1) flips++;
                        lastDir = -1;
                    }
                    if (bought) {
                        hud.resources[GoodLeatherArmour] += 5;
                        hud.gold -= 125;
                        buys++;
                        if (lastDir == -1) flips++;
                        lastDir = 1;
                    }
                }
                Require9c(flips == 0,
                    "Leather buy/sell ping-pong detected (" + flips + " flips, buys=" + buys + ", sells=" + sells +
                    ", endLeather=" + hud.resources[GoodLeatherArmour] + ", endGold=" + hud.gold +
                    ") at pop=" + pop + " crossbows=21 startLeather=" + startLeather);
                if (pop <= 80 && startLeather == 25) {
                    Require9c(sells == 0,
                        "pop<=80 with crossbows=21 and leather=25 must NOT sell Leather (sold " + sells + " times)");
                }
                if (pop <= 80 && startLeather == 45) {
                    Require9c(sells > 0 && hud.resources[GoodLeatherArmour] >= 31,
                        "true excess Leather (45 vs crossbows=21) may export down to >= crossbows+10 (31), ended at " +
                        hud.resources[GoodLeatherArmour] + " sells=" + sells);
                }
            }
        }
    }

    // =========================================================================
    // 2. P1: Border Patrol Saturated-Stockpile Stone Ping-Pong, Wood-Before-Stone Relief,
    //        and Crater Lake Pre-Seal Stone Protection (CurtainWallStartDeferred / Tier 1)
    // =========================================================================
    private static void CheckBorderPatrolStonePingPongAndPreSealProtection()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 600 };
        Func<int, int, E.LogicDebugInfo> plain = (x, y) => Ground9c(8);

        // Part A: Saturated 4-tile stockpile with wood=60 (2 tiles) + stone=26 (2 tiles), iron=0 ->
        // TryRelieveSaturatedStockpileForIron MUST strictly prefer liquidating Wood ahead of Stone!
        Reg9cOrderSink sink;
        var cap = Create9cCaptain("The Salt Widow", keep, enemy, plain, null, out sink);
        cap.peaceActive = true;
        cap.peaceEndClock = 72001;
        cap.frontierIron = true;
        cap.frontierStone = false;
        cap.frontierFarmland = 40;
        cap.shared = (TeamEnclosure)FormatterServices.GetUninitializedObject(typeof(TeamEnclosure));
        cap.ringStage = 1;
        cap.enclosed = false;
        cap.frontierStoneTarget = 100;
        cap.counts[Market] = 1;
        cap.counts[Granary] = 1;
        cap.counts[Stockpile] = 4; // 4 Goods Yard quadrants
        cap.counts[IronMine] = 1;
        cap.counts[Woodcutter] = 4;
        cap.counts[Inn] = 1;
        cap.counts[Bakery] = 4;
        cap.counts[WheatFarm] = 2;
        cap.counts[Mill] = 1;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Bakery, 0, 1, 1);
        cap.timberOutput.Observe(500, 40, true);
        cap.foodOutput.Observe(500, 40, true);

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 10000;
        hud.population = 48;
        hud.housing_cap = 56;
        hud.popularity = 100;
        hud.gold = 1200;
        hud.total_food = 80;
        hud.resources[GoodBread] = 80;
        hud.resources[GoodWood] = 60;  // 2 slots (60 > 48, does NOT release tile in 1 sale of 5!)
        hud.resources[GoodStone] = 26; // 2 slots (26 -> 21 WOULD release tile in 1 sale!)
        hud.resources[GoodIron] = 0;   // 4/4 saturated!
        hud.rationing = 2;
        hud.tax_rate = 3;
        hud.trade_buy_costs[GoodStone] = 70;
        hud.trade_sell_costs[GoodStone] = 35;
        hud.trade_buy_amounts[GoodStone] = 5;
        hud.trade_sell_amounts[GoodStone] = 5;
        hud.trade_sell_amounts[GoodWood] = 5;

        sink.Clear();
        int relieved = cap.TryRelieveSaturatedStockpileForIron(&hud, false, false);
        Require9c(relieved == GoodWood && sink.Sold.Contains(Enums.Goods.STORED_WOOD_PLANKS) &&
            !sink.Sold.Contains(Enums.Goods.STORED_STONE_BLOCKS),
            "Saturated 4-tile stockpile with wood=60 (>48) and stone=26 must strictly prefer Wood ahead of Stone (relieved=" + relieved + ")");

        // Part B: Border Patrol multi-step loop when wood<=48 (1 tile) + stone=50 (3 tiles) = 4/4 saturated, iron=0:
        // Relief may trim excess stone to free slot 4 for iron, and TradeFrontierStone MUST NOT re-buy stone
        // 450..600t later to re-saturate tile 4 (0 stone buy/sell flips!).
        hud.resources[GoodWood] = 40;  // 1 slot
        hud.resources[GoodStone] = 50; // 3 slots (49..72) -> 4/4 saturated!
        hud.resources[GoodIron] = 0;
        int stoneFlips = 0, lastStoneDir = 0;
        for (int step = 0; step < 30; step++) {
            int tick = 12000 + step * 150;
            hud.game_time = tick;
            sink.Clear();
            cap.TradeFrontierStone(tick, &hud);
            cap.TryRelieveSaturatedStockpileForIron(&hud, false, false);
            bool boughtStone = sink.Bought.Contains(Enums.Goods.STORED_STONE_BLOCKS);
            bool soldStone = sink.Sold.Contains(Enums.Goods.STORED_STONE_BLOCKS);
            Require9c(!(boughtStone && soldStone), "same-tick stone buy AND sell at tick " + tick);
            if (soldStone) {
                hud.resources[GoodStone] = Math.Max(0, hud.resources[GoodStone] - 5);
                hud.gold += 35;
                if (lastStoneDir == 1) stoneFlips++;
                lastStoneDir = -1;
            }
            if (boughtStone) {
                hud.resources[GoodStone] += 5;
                hud.gold -= 70;
                if (lastStoneDir == -1) stoneFlips++;
                lastStoneDir = 1;
            }
        }
        Require9c(stoneFlips == 0,
            "Border Patrol saturated-stockpile stone buy/sell ping-pong detected (" + stoneFlips + " flips, stone=" + hud.resources[GoodStone] + ")");

        // Part C: TradeFrontierStone MUST block purchases whenever GoodsYardSlotsUsed >= totalSlots (even with IronMine == 0!).
        // Evaluated in P1 Pre-Bell Fortify (rem = 6001 <= 7200) where stone buys are unlocked.
        cap.counts[IronMine] = 0;
        cap.nextStoneTrade = 0;
        cap.stockpileIronReliefUntil = 0;
        hud.game_time = 66000;
        hud.gold = 2000;
        hud.resources[GoodWood] = 60;  // 2 slots
        hud.resources[GoodWheat] = 10; // 1 slot
        hud.resources[GoodStone] = 20; // 1 slot -> 4/4 slots used!
        hud.resources[GoodIron] = 0;
        sink.Clear();
        Require9c(!cap.TradeFrontierStone(66000, &hud) && sink.Bought.Count == 0,
            "TradeFrontierStone must block stone purchase when GoodsYardSlotsUsed (4) >= totalSlots (4)");

        // Freeing a slot (e.g. Stockpile expands to 8 quadrants) immediately unlocks stone purchase again!
        cap.counts[Stockpile] = 8;
        cap.nextStoneTrade = 0;
        sink.Clear();
        Require9c(cap.TradeFrontierStone(66000, &hud) && sink.Bought.Contains(Enums.Goods.STORED_STONE_BLOCKS),
            "TradeFrontierStone should resume buying stone once Stockpile has free Goods Yard slots (4/8)");

        // Part D: Crater Lake pre-seal stone selling protection (CurtainWallStartDeferred / unsealed Tier 1):
        // With 2 stockpiles (8 quads -> CurtainWallStartDeferred threshold 60), active quarry, gold=600,
        // and unsealed Tier 1 curtain, MUST NOT sell stone at 40, 45, 55, or 59!
        Reg9cOrderSink craterSink;
        var crater = Create9cCaptain("The Copper Rider", keep, enemy, plain, null, out craterSink);
        crater.peaceActive = true;
        crater.peaceEndClock = 72001;
        crater.frontierStone = true;
        crater.shared = (TeamEnclosure)FormatterServices.GetUninitializedObject(typeof(TeamEnclosure));
        crater.ringStage = 1;
        crater.enclosed = false;
        crater.stoneSupplySurveyed = true;
        crater.counts[Market] = 1;
        crater.counts[Granary] = 1;
        crater.counts[Stockpile] = 8; // 2 stockpiles -> CurtainWallStartDeferred threshold = 60
        crater.counts[Quarry] = 1;
        crater.counts[StoneBarracks] = 1;
        crater.frontierStoneTarget = 100;
        for (int i = 0; i < 70; i++)
            crater.curtain.Add(new Site { Mapper = WallMapper, X = 180 + (i % 35), Y = 180 + (i / 35), Confirmed = false });
        crater.ObserveQuarryStoneOutput(8000, 24, 1);

        var cHud = default(E.PlayStateReturnData);
        cHud.game_time = 10000;
        cHud.gold = 600;
        cHud.total_food = 80;
        cHud.population = 48;
        cHud.popularity = 100;
        cHud.trade_sell_amounts[GoodStone] = 5;
        cHud.trade_buy_amounts[GoodStone] = 5;
        cHud.trade_buy_costs[GoodStone] = 70;

        foreach (int testStone in new[] { 40, 45, 55, 59, 80 }) {
            craterSink.Clear();
            crater.nextStoneTrade = 0;
            cHud.resources[GoodStone] = testStone;
            crater.TradeFrontierStone(10000, &cHud);
            Require9c(!craterSink.Sold.Contains(Enums.Goods.STORED_STONE_BLOCKS),
                "Pre-seal unsealed Tier 1 / CurtainWallStartDeferred must block discretionary stone sale at stone=" + testStone);
        }

        // True excess above wall/tower requirements (stone=120 > target=100+10, and >= 60 so !CurtainWallStartDeferred) may sell!
        craterSink.Clear();
        crater.nextStoneTrade = 0;
        cHud.resources[GoodStone] = 120;
        Require9c(crater.TradeFrontierStone(10000, &cHud) && craterSink.Sold.Contains(Enums.Goods.STORED_STONE_BLOCKS),
            "True stone excess (120 > target 100 + 10) with CurtainWallStartDeferred false should still be allowed to sell");

        // Once Tier 1 perimeter seals (enclosed = true, curtain built, target = 20), excess at stone=45 sells cleanly!
        crater.enclosed = true;
        crater.curtain.Clear();
        crater.frontierStoneTarget = 20;
        craterSink.Clear();
        crater.nextStoneTrade = 0;
        cHud.resources[GoodStone] = 45;
        Require9c(crater.TradeFrontierStone(20000, &cHud) && craterSink.Sold.Contains(Enums.Goods.STORED_STONE_BLOCKS),
            "Post-seal Tier 1 with target=20 and stone=45 should export excess stone cleanly");
    }

    // =========================================================================
    // 3. P1: Bow Ridge Sloped 6x6 Quarry [411..416, 334..339] (cursor 414,337):
    //        24 stone tiles, cursor town_stone_value==0, spread=21, sloped edge 0x0080 / !DryLinked
    // =========================================================================
    private static void CheckBowRidgeSlopedQuarryCursorExpansionAndCliffRules()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 390, Y = 345 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 120, Y = 345 };
        var stockpile = new Building { Id = 9, Owner = 1, Type = Stockpile, X = 398, Y = 345 };
        var buildings = new List<Building> { keep, stockpile, enemy };
        var own = new List<Building> { keep, stockpile };

        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        for (int dx = 0; dx < 5; dx++)
            for (int dy = 0; dy < 5; dy++)
                tiles[Key9c(stockpile.X + dx, stockpile.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = stockpile.Id, path_connection_layer = 1, path_linkage_layer = 0,
                    height_layer = 8, default_height_layer = 8, logic_layer = 0x8000
                };

        // Block surrounding non-box tiles north/west/east of [411..416, 334..339] with impassable non-rock cliff
        // so cursor (414, 337) is uniquely forced to [411..416, 334..339], leaving the south haul edge y=340 open!
        var nonRockCliff = new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = 80, default_height_layer = 80, logic_layer = 0x0080
        };
        for (int px = 408; px <= 419; px++) tiles[Key9c(px, 333)] = nonRockCliff;
        for (int py = 333; py <= 340; py++) {
            tiles[Key9c(410, py)] = nonRockCliff;
            tiles[Key9c(417, py)] = nonRockCliff;
        }
        // Place a tree at (411, 340) so shifting south to [411..416, 335..340] is blocked while
        // keeping the south haul edge (412..416, 340) wide open to the stockpile.
        var treeEdge = Ground9c(8);
        treeEdge.logic_layer |= 0x1000;
        treeEdge.organism_layer = 55;
        tiles[Key9c(411, 340)] = treeEdge;

        // Paint exact Bow Ridge Sapper-legal Quarry box [411..416, 334..339] (cursor 414,337):
        // - 24 stone tiles (rows y=334..336 full 6x3=18 + cols x=415..416, y=337..339 = 6)
        // - 12 clear ground tiles (x=411..414, y=337..339), including cursor (414,337) with town_stone_value == 0!
        // - Heights 8..29 (spread = 21 <= 32), sloped rock rows y=334..335 carry 0x0080 and !DryLinked!
        int[] rowHeights = { 29, 24, 18, 12, 10, 8 }; // y=334..339
        for (int px = 411; px <= 416; px++) {
            for (int py = 334; py <= 339; py++) {
                int h = rowHeights[py - 334];
                bool isRock = py <= 336 || px >= 415;
                bool slopedCliffEdge = isRock && py <= 335;
                tiles[Key9c(px, py)] = new E.LogicDebugInfo {
                    town_stone_value = isRock ? 20 : 0,
                    path_connection_layer = slopedCliffEdge ? 0 : 1,
                    path_linkage_layer = slopedCliffEdge ? 0 : 255,
                    height_layer = h,
                    default_height_layer = h,
                    logic_layer = isRock
                        ? (StoneHaulSurvey.StoneFlag | (slopedCliffEdge ? 0x0080 : (h > 8 ? StoneHaulSurvey.SlopeFlag : 0)))
                        : (0x8000 | (h > 8 ? StoneHaulSurvey.SlopeFlag : 0))
                };
            }
        }

        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(Key9c(px, py), out t) ? t : Ground9c(8);
        };

        Require9c(read(414, 337).town_stone_value == 0 && (read(414, 337).logic_layer & StoneHaulSurvey.StoneFlag) == 0,
            "fixture precondition: cursor (414,337) must have town_stone_value == 0 and no StoneFlag");

        var survey = new StoneHaulSurvey(read, (px, py) => false, new[] { stockpile }, new Building[0]);
        int stoneTiles, spread;
        Require9c(survey.QuarryFootprint(414, 337, out stoneTiles, out spread) &&
            stoneTiles == 24 && spread == 21 && survey.Quarry(414, 337),
            "Bow Ridge sloped 6x6 Quarry [411..416,334..339] (24 stone, spread=21, cursor town_stone_value==0, sloped rock 0x0080/!DryLinked) must be accepted (stone=" + stoneTiles + ", spread=" + spread + ")");

        // End-to-end discovery through Captain.ResourceSite + StoneHaulPreSubmitValid!
        Reg9cOrderSink sink;
        var cap = Create9cCaptain("The Salt Widow", keep, enemy, read, null, out sink);
        var quarryPlan = new Plan("quarry", 6, 95);
        int qx = 0, qy = 0;
        Require9c(cap.ResourceSite(quarryPlan, 0, buildings, ref qx, ref qy) && qx == 414 && qy == 337,
            "Captain.ResourceSite must expand stone rock tiles into 6x6 cursors and discover Bow Ridge cursor (414,337), got (" + qx + "," + qy + ")");
        string preWhy;
        Require9c(cap.StoneHaulPreSubmitValid(quarryPlan, own, buildings, qx, qy, read(qx, qy), out preWhy),
            "StoneHaulPreSubmitValid must accept Bow Ridge cursor (414,337) with town_stone_value==0: " + preWhy);

        // Negative controls: sheer cliff (>32 spread), non-rock 0x0080 cliff, water, marsh, river, ford, farm, moat,
        // wall, building, occupancy, reservation, and fully isolated perimeter must STILL be rejected!
        var origRock = tiles[Key9c(411, 334)];
        var sheerRock = origRock; sheerRock.height_layer = sheerRock.default_height_layer = 50; // 50 - 8 = 42 > 32
        tiles[Key9c(411, 334)] = sheerRock;
        Require9c(!new StoneHaulSurvey(read, (px, py) => false, new[] { stockpile }, new Building[0]).Quarry(414, 337),
            "Quarry must reject sheer cliff height spread 42 (> 32)");
        tiles[Key9c(411, 334)] = origRock;

        var origGround = tiles[Key9c(412, 338)];
        var badNonRockCliff = origGround; badNonRockCliff.logic_layer |= 0x0080;
        tiles[Key9c(412, 338)] = badNonRockCliff;
        Require9c(!new StoneHaulSurvey(read, (px, py) => false, new[] { stockpile }, new Building[0]).Quarry(414, 337),
            "Quarry must reject non-rock 0x0080 cliff tile inside footprint");
        foreach (int badFlag in new[] { 0x0001, 0x0004, 0x4000, 0x100000, 0x200000, 0x20000000, 0x40000000 }) {
            var badTile = origRock; badTile.logic_layer |= badFlag;
            tiles[Key9c(411, 334)] = badTile;
            Require9c(!new StoneHaulSurvey(read, (px, py) => false, new[] { stockpile }, new Building[0]).Quarry(414, 337),
                "Quarry must reject unbuildable flag 0x" + badFlag.ToString("X"));
        }
        tiles[Key9c(411, 334)] = origRock;
        tiles[Key9c(412, 338)] = origGround;

        var occupied = origGround; occupied.occupancy_layer = 1;
        tiles[Key9c(412, 338)] = occupied;
        Require9c(!new StoneHaulSurvey(read, (px, py) => false, new[] { stockpile }, new Building[0]).Quarry(414, 337),
            "Quarry must reject occupied footprint tile");
        tiles[Key9c(412, 338)] = origGround;

        Require9c(!new StoneHaulSurvey(read, (px, py) => px == 412 && py == 338, new[] { stockpile }, new Building[0]).Quarry(414, 337),
            "Quarry must reject reserved footprint tile");

        // Block south exit edge y=340 with cliff -> zero walkable perimeter exits -> MUST reject!
        for (int px = 411; px <= 416; px++) tiles[Key9c(px, 340)] = nonRockCliff;
        Require9c(!new StoneHaulSurvey(read, (px, py) => false, new[] { stockpile }, new Building[0]).QuarryFootprint(414, 337, out stoneTiles, out spread),
            "QuarryFootprint must reject quarry with zero DryLinked walkable perimeter exits");
        for (int px = 411; px <= 416; px++) tiles.Remove(Key9c(px, 340));

        // Flattest / highest-stone ranking: adding a flat 36/36 stone box farther away at (414, 370) must rank ahead of sloped (414, 337)!
        for (int px = 411; px <= 416; px++)
            for (int py = 367; py <= 372; py++)
                tiles[Key9c(px, py)] = new E.LogicDebugInfo {
                    town_stone_value = 25, path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = 8, default_height_layer = 8, logic_layer = StoneHaulSurvey.StoneFlag
                };
        cap.deposits.Clear();
        qx = qy = 0;
        Require9c(cap.ResourceSite(quarryPlan, 0, buildings, ref qx, ref qy) && qx == 414 && qy == 370,
            "SelectQuarrySite must rank flat 36/36 quarry (414,370) ahead of sloped 24/36 (414,337), got (" + qx + "," + qy + ")");
    }

    // =========================================================================
    // 4. P1: River Crossing Exposed / State-3 Woodcutter Rebuild Loop Prevention
    // =========================================================================
    private static void CheckRiverCrossingWoodcutterZoneCooldownAndState3Cap()
    {
        // Keep at (310, 380), enemy keep at (560, 380).
        // Two forest groves:
        //  - Closer exposed eastern grove at (354, 380) (matches River Crossing eastern zone 347..361, 353..413!)
        //  - Safer western grove at (260, 380) (farther from stockpile/east, away from enemy raids!)
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 310, Y = 380 };
        var door = new Building { Id = 3, Owner = 1, Type = 73, X = 313, Y = 387 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 380 };
        var stockpile = new Building { Id = 11, Owner = 1, Type = Stockpile, X = 324, Y = 380 };
        var own = new List<Building> { keep, door, stockpile };
        var world = new List<Building>(own) { enemy };

        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        for (int kx = keep.X; kx < keep.X + 7; kx++)
            for (int ky = keep.Y; ky < keep.Y + 7; ky++)
                tiles[Key9c(kx, ky)] = new E.LogicDebugInfo {
                    structure_layer = keep.Id, height_layer = 220, default_height_layer = 8,
                    path_connection_layer = 1, path_linkage_layer = 0, logic_layer = 0x8000
                };
        tiles[Key9c(door.X, door.Y)] = new E.LogicDebugInfo {
            structure_layer = door.Id, height_layer = 8, default_height_layer = 8,
            path_connection_layer = 1, path_linkage_layer = 255, logic_layer = 0x8000
        };
        for (int sx = stockpile.X; sx < stockpile.X + 5; sx++)
            for (int sy = stockpile.Y; sy < stockpile.Y + 5; sy++)
                tiles[Key9c(sx, sy)] = new E.LogicDebugInfo {
                    structure_layer = stockpile.Id, height_layer = 8, default_height_layer = 8,
                    path_connection_layer = 1, path_linkage_layer = 0, logic_layer = 0x8000
                };

        var wildTree = new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = 8, default_height_layer = 8,
            logic_layer = 0x9000, organism_layer = 77
        };
        // Exposed eastern grove (354..358, 378..382) — closer to Stockpile (324,380) at dist ~30!
        for (int tx = 354; tx <= 358; tx++)
            for (int ty = 378; ty <= 382; ty++)
                tiles[Key9c(tx, ty)] = wildTree;
        // Safe western grove (260..264, 378..382) — farther from Stockpile (324,380) at dist ~60!
        for (int tx = 260; tx <= 264; tx++)
            for (int ty = 378; ty <= 382; ty++)
                tiles[Key9c(tx, ty)] = wildTree;

        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(Key9c(px, py), out t) ? t : Ground9c(8);
        };

        Reg9cOrderSink sink;
        var cap = Create9cCaptain("The Salt Widow", keep, enemy, read, null, out sink);
        cap.peaceActive = false; // war!
        cap.peaceEndClock = 0;
        cap.frontierThreat = 4;
        cap.counts[Stockpile] = 4;
        cap.counts[Granary] = 1;
        cap.counts[Market] = 1;
        cap.observedGold = 900;

        var woodPlan = new Plan("woodcutter", 10, 60);
        var hud = default(E.PlayStateReturnData);
        hud.game_time = 20000;
        hud.gold = 900;
        hud.total_food = 80;
        hud.population = 48;
        hud.housing_cap = 56;
        hud.resources[GoodWood] = 40;
        hud.peasants_available_for_troops = 10;

        // Baseline: initially picks the closer eastern grove near x=346..362!
        int wx1, wy1;
        string why;
        Require9c(cap.FindFrontierWoodcutterSite(woodPlan, 20000, hud.game_time, own, world, out wx1, out wy1, out why) &&
            wx1 >= 342 && wx1 <= 364,
            "initial woodcutter selection should pick closer eastern grove near (354,380), got (" + wx1 + "," + wy1 + ")");

        // Part A: Build Woodcutter #1 at eastern site, observe it in SurveyFrontierSettlement, then enemy destroys it ->
        // per-area radius-12 cooldown MUST immediately push next woodcutter away from eastern zone to western grove!
        var eastHut1 = new Building { Id = 80, Serial = 8001, Owner = 1, Type = Woodcutter, X = wx1 - 1, Y = wy1 - 1 };
        var ownWithHut1 = new List<Building>(own) { eastHut1 };
        cap.SurveyFrontierSettlement(20050, &hud, null, ownWithHut1, world);
        // Enemy destroys eastHut1 at clock 20500!
        hud.game_time = 20500;
        cap.SurveyFrontierSettlement(20500, &hud, null, own, world);

        int wx2, wy2;
        Require9c(cap.FindFrontierWoodcutterSite(woodPlan, 20600, hud.game_time, own, world, out wx2, out wy2, out why) &&
            Math.Max(Math.Abs(wx2 - wx1), Math.Abs(wy2 - wy1)) > 12 && wx2 <= 275,
            "after enemy destroys eastern woodcutter (" + wx1 + "," + wy1 + "), radius-12 zone cooldown must shift rebuild to western grove, got (" + wx2 + "," + wy2 + ")");

        // After 1st cooldown expires, a 2nd enemy loss in the same ~12-tile eastern zone MUST blacklist it while under threat!
        hud.game_time = 20500 + 3600 + 100;
        var eastHut2 = new Building { Id = 81, Serial = 8002, Owner = 1, Type = Woodcutter, X = wx1 - 1, Y = wy1 - 1 };
        cap.SurveyFrontierSettlement(24200, &hud, null, new List<Building>(own) { eastHut2 }, world);
        hud.game_time += 200;
        cap.SurveyFrontierSettlement(24400, &hud, null, own, world);
        // Even 30,000 ticks later during war/threat, the blacklisted eastern zone stays avoided!
        int wx3, wy3;
        Require9c(cap.FindFrontierWoodcutterSite(woodPlan, 55000, hud.game_time + 30000, own, world, out wx3, out wy3, out why) &&
            wx3 <= 275,
            "2nd enemy loss in eastern woodcutter zone must blacklist that radius-12 zone under threat, got (" + wx3 + "," + wy3 + ")");

        // Part B: State-3 / 0-wood stalled woodcutter cap <= 4 AND repeated non-producing zone cooldown!
        Reg9cOrderSink stallSink;
        var stallCap = Create9cCaptain("The Salt Widow", keep, enemy, read, null, out stallSink);
        stallCap.peaceActive = true;
        stallCap.peaceEndClock = 72001;
        stallCap.counts[Stockpile] = 4;
        stallCap.counts[Granary] = 1;
        stallCap.counts[Market] = 1;
        stallCap.counts[StoneBarracks] = 1;
        stallCap.counts[Woodcutter] = 4;
        stallCap.observedGold = 1200;
        stallCap.workforce.Observe(Woodcutter, 0, 4, 4);
        stallCap.timberOutput.Observe(2000, 0, true); // 0 wood produced!

        var stalledHuts = new List<Building>(own) {
            new Building { Id = 91, Serial = 9101, Owner = 1, Type = Woodcutter, X = 349, Y = 379 },
            new Building { Id = 92, Serial = 9102, Owner = 1, Type = Woodcutter, X = 349, Y = 383 },
            new Building { Id = 93, Serial = 9103, Owner = 1, Type = Woodcutter, X = 353, Y = 385 },
            new Building { Id = 94, Serial = 9104, Owner = 1, Type = Woodcutter, X = 357, Y = 385 }
        };
        // Simulate all 4 woodcutter workers stuck stationary in state 3 at (350,380) carrying=0 for 2,600 ticks with 0 wood produced.
        stallCap.readWoodcutterWorkers = (b, huts) => huts.Select(h => new long[] {
            1, WoodcutterWorker, h.X, h.Y, h.Serial + 1000, h.Id, 3, 3, 0, 0, 0
        }).ToList();
        var sHud = hud;
        sHud.game_time = 2000;
        sHud.gold = 1200;
        sHud.resources[GoodWood] = 25;
        stallCap.observedClock = 2000;
        stallCap.SurveyFrontierSettlement(2000, &sHud, null, stalledHuts, world);
        for (int t = 2200; t <= 4800; t += 200) {
            sHud.game_time = t;
            stallCap.observedClock = t;
            stallCap.SurveyFrontierSettlement(t, &sHud, null, stalledHuts, world);
        }

        // With localWoodProduced == 0 and 4 stalled state-3 woodcutters, MUST cap woodcutters <= 4!
        Require9c(stallCap.FrontierSupplyGoal(woodPlan, 10) <= 4,
            "stalled state-3 woodcutters with 0 wood produced must cap FrontierSupplyGoal <= 4 (got " + stallCap.FrontierSupplyGoal(woodPlan, 10) + ")");
        Require9c(!stallCap.FrontierBuildAllowed(woodPlan, &sHud),
            "FrontierBuildAllowed must stop spamming Woodcutter #5 when 4 existing woodcutters are stalled in state 3 with 0 wood produced");
        Require9c(!stallCap.EstateBuildReady(woodPlan, &sHud),
            "EstateBuildReady must NOT bypass <=4 cap when 4 existing woodcutters are stalled in state 3 with 0 wood produced");

        // Moreover, because the eastern huts repeatedly failed to deliver any wood, the eastern zone must be cooled/blacklisted
        // so even if count drops to 3, the next woodcutter moves to the western grove!
        int wx4, wy4;
        Require9c(stallCap.FindFrontierWoodcutterSite(woodPlan, 4900, sHud.game_time, own, world, out wx4, out wy4, out why) &&
            wx4 <= 275,
            "repeatedly non-producing state-3 eastern woodcutter zone must cool/blacklist and redirect new woodcutters to western grove, got (" + wx4 + "," + wy4 + ")");

        // Positive control: once local wood IS actually produced (wood_produced = 48 > 0), cap lifts cleanly above 4!
        stallCap.ObserveLocalWoodProduction(5000, 48);
        stallCap.timberOutput.Observe(5000, 48, true);
        sHud.game_time = 5000;
        stallCap.observedClock = 5000;
        Require9c(stallCap.FrontierSupplyGoal(woodPlan, 10) >= 8 && stallCap.FrontierBuildAllowed(woodPlan, &sHud),
            "once local wood is produced (48 > 0), woodcutter expansion above 4 must resume cleanly");

        // Part C: Active raiding enemies near the eastern grove during war divert placement to the western grove immediately!
        Reg9cOrderSink raidSink;
        var raidCap = Create9cCaptain("The Salt Widow", keep, enemy, read, null, out raidSink);
        raidCap.peaceActive = false;
        raidCap.frontierThreat = 5;
        raidCap.observedEnemyTroops = new List<Soldier> {
            new Soldier { Id = 501, Owner = 2, Type = 22, X = 356, Y = 380 }
        };
        int wx5, wy5;
        Require9c(raidCap.FindFrontierWoodcutterSite(woodPlan, 22000, 22000, own, world, out wx5, out wy5, out why) &&
            wx5 <= 275,
            "active raiding enemies near eastern grove must divert woodcutter placement to western grove, got (" + wx5 + "," + wy5 + ")");
    }
}
