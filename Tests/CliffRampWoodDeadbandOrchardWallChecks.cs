using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class CliffRampWoodDeadbandOrchardWallChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: cliff-ramp wide-margin StoneHaulSurvey fallback, opening wood 15..19 deadband & pre-survey stone sell suppression, and Tier 2 standing-orchard wall exclusion.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckCliffRampWoodDeadbandAndOrchardWalls();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class FixOrderSink : INativeOrderSink
    {
        internal readonly List<Enums.Goods> Bought = new List<Enums.Goods>();
        internal readonly List<Enums.Goods> Sold = new List<Enums.Goods>();
        internal readonly List<Tuple<Enums.eMappers, int, int>> PlacedMapTools = new List<Tuple<Enums.eMappers, int, int>>();

        public int GameAction(int action, int structureId, int value, int value2)
        {
            if (action == (int)Enums.GameActionCommand.BuyGoods) Bought.Add((Enums.Goods)value);
            else if (action == (int)Enums.GameActionCommand.SellGoods) Sold.Add((Enums.Goods)value);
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

    internal static void CheckCliffRampWoodDeadbandAndOrchardWalls()
    {
        CheckCliffRampWideMarginFallback();
        CheckOpeningWoodDeadbandAndEarlyStoneSellSuppression();
        CheckTier2OuterWallsExcludeStandingOrchardAndFarmFootprints();
    }

    private static void RequireFix(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static int FixKey(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo FixGround(int height)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1,
            path_linkage_layer = 255,
            height_layer = height,
            default_height_layer = height,
            logic_layer = 0x8000
        };
    }

    private static E.LogicDebugInfo FixCliff(int height)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0,
            path_linkage_layer = 0,
            height_layer = height,
            default_height_layer = height,
            logic_layer = 0x80
        };
    }

    private static Captain CreateFixCaptain(Building keep, Building enemyKeep, Func<int, int, E.LogicDebugInfo> read,
        out FixOrderSink sink)
    {
        sink = new FixOrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) =>
            typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(cap, val);
        set("seat", 1);
        set("opponents", new HashSet<int> { 2 });
        set("frontierName", "The Copper Rider");
        set("specialty", FrontierLords.Specialty.Cavalry);
        set("home", keep);
        set("enemy", enemyKeep);
        set("playerOrders", new PlayerOrders(1, sink));
        set("readScore", (Func<E.multiplayer_stats_export>)(() => default(E.multiplayer_stats_export)));
        set("layerTerrain", read);
        set("mineralTerrain", read);
        set("castleTerrain", read);
        set("frontierStoneTarget", 20);
        set("frontierRoster", new Dictionary<int, int>());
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
        set("alliedLords", new HashSet<int>());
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
        return cap;
    }

    private static void CheckCliffRampWideMarginFallback()
    {
        // 1. Exact Crater Lake geometry from cc00d3cc:
        //    Keep (654,448) & Stockpile #1 (664,450) on h=130 plateau;
        //    flat 16/16 iron veins at (645..669, 350..374) on h=80 basin;
        //    cliff wall separates basin from plateau across y=400..405 EXCEPT an east walkable ramp at x=695..698
        //    (dx=+31 past stockpile -> clipped by fast RouteMargin=16 maxX=686, accepted by WideRouteMargin=64).
        const int Plateau = 130, Basin = 80;
        var keep = new Building { Id = 3, Owner = 1, Type = 41, X = 654, Y = 448 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 220, Y = 220 };
        var stockpile = new Building { Id = 9, Owner = 1, Type = 10, X = 664, Y = 450 };

        Func<int, Func<int, int, E.LogicDebugInfo>> buildRampTerrain = rampX => {
            var stockTile = FixGround(Plateau);
            stockTile.structure_layer = stockpile.Id;
            var ironTile = FixGround(Basin);
            ironTile.town_iron = 16;
            ironTile.logic_layer = StoneHaulSurvey.IronFlag;
            var stoneTile = FixGround(Basin);
            stoneTile.town_stone_value = 25;
            stoneTile.logic_layer = StoneHaulSurvey.StoneFlag;
            return (px, py) => {
                if (px >= stockpile.X && px < stockpile.X + 5 && py >= stockpile.Y && py < stockpile.Y + 5)
                    return stockTile;
                // Cliff dividing h=80 northern basin from h=130 southern plateau along y=400..405,
                // except the walkable ramp corridor [rampX .. rampX + 3].
                if (py >= 400 && py <= 405) {
                    if (px >= rampX && px <= rampX + 3) {
                        int rampHeight = Basin + ((py - 399) * (Plateau - Basin)) / 7;
                        return FixGround(rampHeight);
                    }
                    return FixCliff(Plateau);
                }
                if (py < 400) {
                    if (px >= 645 && px <= 669 && py >= 350 && py <= 374)
                        return ironTile;
                    if (px >= 645 && px <= 660 && py >= 380 && py <= 392)
                        return stoneTile;
                    return FixGround(Basin);
                }
                return FixGround(Plateau);
            };
        };

        // Case A: Crater Lake ramp at x=695 (detour margin ~31, > 16 and <= 64).
        var craterRead = buildRampTerrain(695);
        var craterSurvey = new StoneHaulSurvey(craterRead, (px, py) => false, new[] { stockpile }, new Building[0]);
        RequireFix(craterSurvey.IronMine(655, 360),
            "Crater Lake cliff-ramp iron vein at (655,360) with ramp at x=695 must pass via wide-margin BFS fallback");
        RequireFix(craterSurvey.Quarry(652, 386),
            "cliff-ramp quarry at (652,386) with ramp at x=695 must also pass via wide-margin BFS fallback");
        // Verify production FrontierMineralSite + ResourceSite selects an iron cursor on this cliff-ramp basin!
        FixOrderSink sink;
        var cap = CreateFixCaptain(keep, enemy, craterRead, out sink);
        var buildings = new List<Building> { keep, stockpile, enemy };
        var ironPlan = new Plan("iron", 8, 100);
        int ix = 0, iy = 0;
        RequireFix(cap.ResourceSite(ironPlan, 0, buildings, ref ix, ref iy) && ix >= 645 && ix <= 669 && iy >= 350 && iy <= 374,
            "production ResourceSite must select a Crater Lake cliff-ramp iron mine cursor, got (" + ix + "," + iy + ")");

        // Case B: Wide cliff-ramp detour at x = stockpile.X + 58 and exact WideRouteMargin=64 boundary (x = stockpile.X + 64).
        var wideRead = buildRampTerrain(stockpile.X + 58);
        var wideSurvey = new StoneHaulSurvey(wideRead, (px, py) => false, new[] { stockpile }, new Building[0]);
        RequireFix(wideSurvey.IronMine(655, 360),
            "cliff-ramp iron vein requiring margin=58 detour (ramp at x=722) must pass wide-margin fallback");
        var edge64Read = buildRampTerrain(stockpile.X + 64);
        var edge64Survey = new StoneHaulSurvey(edge64Read, (px, py) => false, new[] { stockpile }, new Building[0]);
        RequireFix(edge64Survey.IronMine(655, 360),
            "cliff-ramp iron vein at exact margin=64 boundary must pass wide-margin fallback");

        // Case C: Negative boundedness control — ramp at x = stockpile.X + 82 = 746 (exceeds WideRouteMargin=64 + 6 = 70).
        var tooFarRead = buildRampTerrain(stockpile.X + 82);
        var tooFarSurvey = new StoneHaulSurvey(tooFarRead, (px, py) => false, new[] { stockpile }, new Building[0]);
        RequireFix(!tooFarSurvey.IronMine(655, 360),
            "detour requiring margin=82 beyond bounded WideRouteMargin=64 must still be rejected");

        // Case D: Fast-pass preservation — local iron vein within margin=16 must NEVER expand outside margin=16!
        int localOutOfMarginReads = 0;
        Func<int, int, E.LogicDebugInfo> localRead = (px, py) => {
            if (px > stockpile.X + 22 || px < 650 - 16) localOutOfMarginReads++;
            if (px >= stockpile.X && px < stockpile.X + 5 && py >= stockpile.Y && py < stockpile.Y + 5) {
                var st = FixGround(Plateau); st.structure_layer = stockpile.Id; return st;
            }
            if (px >= 650 && px <= 656 && py >= 445 && py <= 451) {
                var ir = FixGround(Plateau); ir.town_iron = 16; ir.logic_layer = StoneHaulSurvey.IronFlag; return ir;
            }
            return FixGround(Plateau);
        };
        var localSurvey = new StoneHaulSurvey(localRead, (px, py) => false, new[] { stockpile }, new Building[0]);
        RequireFix(localSurvey.IronMine(653, 448), "local plateau iron vein must pass fast RouteMargin=16 pass");
        RequireFix(localOutOfMarginReads == 0,
            "local iron vein unexpectedly expanded outside RouteMargin=16 (" + localOutOfMarginReads + " reads)");

        // Case E: Non-clipped isolated iron pocket — completely ringed by cliffs inside margin=16 must NOT run wide pass!
        int isolatedWideReads = 0;
        Func<int, int, E.LogicDebugInfo> isolatedRead = (px, py) => {
            if (px < 653 - 20 || px > stockpile.X + 24 || py < 430 - 20 || py > stockpile.Y + 24)
                isolatedWideReads++;
            if (px >= stockpile.X && px < stockpile.X + 5 && py >= stockpile.Y && py < stockpile.Y + 5) {
                var st = FixGround(Plateau); st.structure_layer = stockpile.Id; return st;
            }
            // Ring [649..657, 426..434] with cliffs so BFS terminates without ever hitting margin=16 bounds.
            if (px >= 649 && px <= 657 && py >= 426 && py <= 434 &&
                (px == 649 || px == 657 || py == 426 || py == 434))
                return FixCliff(Plateau);
            if (px >= 651 && px <= 655 && py >= 428 && py <= 432) {
                var ir = FixGround(Plateau); ir.town_iron = 16; ir.logic_layer = StoneHaulSurvey.IronFlag; return ir;
            }
            return FixGround(Plateau);
        };
        var isolatedSurvey = new StoneHaulSurvey(isolatedRead, (px, py) => false, new[] { stockpile }, new Building[0]);
        RequireFix(!isolatedSurvey.IronMine(653, 430), "cliff-ringed isolated iron vein must be rejected");
        RequireFix(isolatedWideReads == 0,
            "unclipped isolated iron pocket must skip wide-margin pass (" + isolatedWideReads + " wide reads)");
    }

    private static void CheckOpeningWoodDeadbandAndEarlyStoneSellSuppression()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 320 };

        // 1. Reproduce cc00d3cc wood = 15..19 opening deadband (13,480-tick stall):
        //    Copper has wood = 16, 1,500g, 24 idle peasants, healthy food, Market + Granary + Stockpile + Woodcutter #1
        //    (!timberOutput.Delivered -> FrontierCoreReady == false -> OpeningTimberStartupBuildAllowed gates at wood >= 20).
        //    RunFrontierEconomy MUST buy wood for EVERY wood value in 15..19 (eliminating the deadband!),
        //    lifting 16 -> 21 so Stockpile #2, Quarry #1, IronMine #1, StoneBarracks, Orchard, EngineersGuild unblock immediately!
        FixOrderSink sink;
        var cap = CreateFixCaptain(keep, enemy, (x, y) => FixGround(130), out sink);
        cap.SetPeaceMinutes(30);
        cap.counts[Granary] = 1;
        cap.counts[Market] = 1;
        cap.counts[Stockpile] = 4;
        cap.counts[Woodcutter] = 1;
        cap.counts[Orchard] = 1;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Orchard, 0, 1, 1);
        cap.timberOutput.Observe(1500, 0, true); // staffed, NOT delivered yet
        cap.foodOutput.Observe(1500, 30, true);
        cap.foodOutput.Observe(1900, 45, true);

        var hud = new E.PlayStateReturnData {
            game_time = 1961, gold = 1500, total_food = 90, population = 28, housing_cap = 32,
            peasants_available_for_troops = 24, popularity = 100
        };
        hud.trade_buy_costs[GoodWood] = 20;
        hud.trade_buy_amounts[GoodWood] = 5;
        hud.trade_buy_costs[GoodBread] = 40;
        hud.trade_buy_amounts[GoodBread] = 5;
        hud.rationing = 3; // avoid SetRationing Battlefield lookup

        var stockPlan = new Plan("stockpile", 12, 24);
        var quarryPlan = new Plan("quarry", 4, 95);
        var ironPlan = new Plan("iron", 8, 100);
        var barracksPlan = new Plan("barracks", 1, 22);
        var orchardPlan = new Plan("orchard", 9, 85);

        RequireFix(!cap.FrontierCoreReady(&hud),
            "precondition: FrontierCoreReady must be false while opening woodcutter has 0 deliveries");
        for (int w = 15; w <= 19; w++) {
            sink.Bought.Clear();
            hud.resources[GoodWood] = w;
            cap.nextTax = int.MaxValue;
            cap.RunFrontierEconomy(1950 + (w - 15) * 50, &hud);
            RequireFix(sink.Bought.Contains(Enums.Goods.STORED_WOOD_PLANKS),
                "opening timber startup stranded in wood=" + w + " deadband with 1,500g and 24 idle peasants (RunFrontierEconomy did not buy wood)");
        }
        // Buying 5 wood from 16 -> 21 immediately unblocks opening builds and stops extra startup wood buys at >= 20!
        hud.resources[GoodWood] = 21;
        foreach (var p in new[] { stockPlan, quarryPlan, ironPlan, barracksPlan, orchardPlan }) {
            RequireFix(cap.EstateBuildReady(p, &hud),
                "after opening wood buy lifts 16 -> 21, EstateBuildReady must unblock " + p.Name);
        }
        sink.Bought.Clear();
        cap.RunFrontierEconomy(2250, &hud);
        RequireFix(!sink.Bought.Contains(Enums.Goods.STORED_WOOD_PLANKS),
            "opening timber startup must stop buying wood once wood reaches 21 (>= 20)");

        // Negative: once local timber IS actively flowing, wood=16 must NOT buy wood (normal 15-wood threshold kept).
        cap.timberOutput.Observe(2300, 12, true); // Delivered=true, Stalled=false
        RequireFix(cap.FrontierCoreReady(&hud),
            "precondition: flowing local timber + food must satisfy FrontierCoreReady");
        sink.Bought.Clear();
        hud.resources[GoodWood] = 16;
        cap.RunFrontierEconomy(2350, &hud);
        RequireFix(!sink.Bought.Contains(Enums.Goods.STORED_WOOD_PLANKS),
            "once local timber is flowing, wood=16 must not trigger opening startup wood purchase");

        // Negative: low cash below Copper's 280g post-debit floor must NOT buy wood even in opening startup.
        FixOrderSink poorSink;
        var poorCap = CreateFixCaptain(keep, enemy, (x, y) => FixGround(130), out poorSink);
        poorCap.SetPeaceMinutes(30);
        poorCap.counts[Granary] = 1;
        poorCap.counts[Market] = 1;
        poorCap.counts[Stockpile] = 4;
        poorCap.counts[Woodcutter] = 1;
        poorCap.workforce.Observe(Woodcutter, 0, 1, 1);
        poorCap.timberOutput.Observe(1500, 0, true);
        poorCap.nextTax = int.MaxValue;
        var poorHud = hud;
        poorHud.resources[GoodWood] = 16;
        poorHud.gold = 290; // 290 - 20 quote = 270 < 280 reserve
        poorHud.rationing = 2;
        poorCap.RunFrontierEconomy(1950, &poorHud);
        RequireFix(!poorSink.Bought.Contains(Enums.Goods.STORED_WOOD_PLANKS),
            "opening startup wood buy must still respect Copper's 280g post-debit cash floor");

        // 2. Reproduce cc00d3cc early stone sell-buy thrash at ticks 502 / 802 before SurveyStoneSupply initializes
        //    the real fortification target (20 -> 100 at tick 1,300):
        //    Case A: TradeFrontierStone at tick 502 & 802 BEFORE SurveyStoneSupply has run (frontierStoneTarget == 20,
        //    quarries == 0, stone == 40, gold == 1200) MUST NOT sell starting stone!
        FixOrderSink stoneSink;
        var stoneCap = CreateFixCaptain(keep, enemy, (x, y) => FixGround(130), out stoneSink);
        stoneCap.SetPeaceMinutes(30);
        stoneCap.counts[Market] = 1;
        stoneCap.counts[Granary] = 1;
        stoneCap.counts[Stockpile] = 4;
        stoneCap.counts[Quarry] = 0;
        stoneCap.frontierStone = true;
        var stoneHud = new E.PlayStateReturnData {
            game_time = 502, gold = 1200, total_food = 60, population = 24, popularity = 100
        };
        stoneHud.resources[GoodStone] = 40;
        stoneHud.trade_sell_amounts[GoodStone] = 5;
        stoneHud.trade_buy_amounts[GoodStone] = 5;
        stoneHud.trade_buy_costs[GoodStone] = 70;
        stoneCap.TradeFrontierStone(502, &stoneHud);
        RequireFix(stoneSink.Sold.Count == 0,
            "pre-SurveyStoneSupply tick 502 must NOT export starting stone (sold " + stoneSink.Sold.Count + " batches)");
        stoneHud.game_time = 802;
        stoneCap.TradeFrontierStone(802, &stoneHud);
        RequireFix(stoneSink.Sold.Count == 0,
            "pre-SurveyStoneSupply tick 802 must NOT export starting stone");

        //    Case B: SurveyStoneSupply ran early when curtain was empty/null (setting frontierStoneTarget=20, nextStoneReview=1300),
        //    and then Tier 1 curtain was planned with 90+ pending wall sites before tick 502 -> TradeFrontierStone MUST
        //    suppress stone export both before curtain creation and once curtain has pending walls!
        stoneCap.SurveyStoneSupply(100, &stoneHud, new List<Building> { keep });
        stoneCap.nextStoneTrade = 0;
        stoneHud.game_time = 502;
        stoneCap.TradeFrontierStone(502, &stoneHud);
        RequireFix(stoneSink.Sold.Count == 0,
            "early SurveyStoneSupply with empty/null curtain must NOT unlock stone export at tick 502");
        for (int i = 0; i < 90; i++)
            stoneCap.curtain.Add(new Site { X = 630 + (i % 45), Y = 424 + (i / 45), Mapper = WallMapper });
        stoneCap.nextStoneTrade = 0;
        stoneHud.game_time = 502;
        stoneCap.TradeFrontierStone(502, &stoneHud);
        RequireFix(stoneSink.Sold.Count == 0,
            "pending Tier 1 curtain with stale frontierStoneTarget=20 must NOT sell stone at tick 502");

        //    Case C: Once SurveyStoneSupply runs on a fully sealed curtain (pending == 0, stoneSupplySurveyed == true),
        //    surplus stone above target(20)+10=30 exports cleanly!
        stoneCap.curtain.Clear();
        stoneCap.shared = (TeamEnclosure)FormatterServices.GetUninitializedObject(typeof(TeamEnclosure));
        stoneCap.nextStoneReview = 0;
        stoneCap.nextStoneTrade = 0;
        stoneHud.game_time = 20000;
        stoneHud.resources[GoodStone] = 45;
        stoneCap.SurveyStoneSupply(20000, &stoneHud, new List<Building> { keep });
        RequireFix(stoneCap.TradeFrontierStone(20000, &stoneHud) && stoneSink.Sold.Contains(Enums.Goods.STORED_STONE_BLOCKS),
            "post-SurveyStoneSupply sealed castle with 45 surplus stone above 20+10 reserve should still export cleanly");

        //    Case D: Pre-survey famine emergency (total_food < 25 && gold < 160) must still allow emergency stone liquidation.
        FixOrderSink famineSink;
        var famineCap = CreateFixCaptain(keep, enemy, (x, y) => FixGround(130), out famineSink);
        famineCap.SetPeaceMinutes(30);
        famineCap.counts[Market] = 1;
        var famineHud = stoneHud;
        famineHud.game_time = 502;
        famineHud.total_food = 10;
        famineHud.gold = 80;
        famineHud.resources[GoodStone] = 35;
        RequireFix(famineCap.TradeFrontierStone(502, &famineHud) && famineSink.Sold.Contains(Enums.Goods.STORED_STONE_BLOCKS),
            "genuine famine emergency (food=10, gold=80) must still allow emergency stone liquidation");
    }

    private static void PaintFixKeepAndDoors(Dictionary<int, E.LogicDebugInfo> tiles, List<Building> buildings, Building keep, int height)
    {
        buildings.Add(keep);
        for (int dx = 0; dx <= 6; dx++) {
            for (int dy = 0; dy <= 6; dy++) {
                int links = 255;
                if (dx == 0) links &= ~64;
                if (dx == 6) links &= ~4;
                if (dy == 0) links &= ~1;
                if (dy == 6) links &= ~16;
                tiles[FixKey(keep.X + dx, keep.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = keep.Id, path_connection_layer = 1, path_linkage_layer = links,
                    height_layer = height + 90, default_height_layer = height, logic_layer = 0x8000
                };
            }
        }
        for (int d = 0; d < 3; d++) {
            var door = new Building { Id = keep.Id + 100 + d, Owner = keep.Owner, Type = d == 0 ? 71 : d == 1 ? 73 : 72, X = keep.X + 2 + d, Y = keep.Y + 7 };
            buildings.Add(door);
            tiles[FixKey(door.X, door.Y)] = new E.LogicDebugInfo {
                structure_layer = door.Id, path_connection_layer = 1, path_linkage_layer = 255,
                height_layer = height, default_height_layer = height, logic_layer = 0x8000
            };
        }
    }

    private static void PaintFixOrchard(Dictionary<int, E.LogicDebugInfo> tiles, Building orchard, int height, bool paintPlotFlag)
    {
        // Native Orchard: 3x3 shed at [ox..ox+2, oy..oy+2] has structure_layer = orchard.Id;
        // remaining 91 tiles of 10x10 plot [ox..ox+9, oy..oy+9] have structure_layer = 0, logic_layer |= 0x0004 (farm plot),
        // and 8 planted apple trees have path_linkage_layer = 0.
        int ox = orchard.X, oy = orchard.Y;
        for (int dx = 0; dx < 10; dx++) {
            for (int dy = 0; dy < 10; dy++) {
                bool shed = dx < 3 && dy < 3;
                bool tree = !shed && (dx == 1 || dx == 5 || dx == 9) && (dy == 1 || dy == 5 || dy == 9);
                tiles[FixKey(ox + dx, oy + dy)] = new E.LogicDebugInfo {
                    structure_layer = shed ? orchard.Id : 0,
                    path_connection_layer = 1,
                    path_linkage_layer = (shed || tree) ? 0 : 255,
                    height_layer = height,
                    default_height_layer = height,
                    logic_layer = 0x8000 | (paintPlotFlag ? 0x0004 : 0)
                };
            }
        }
    }

    private static void PaintFixWheatFarm(Dictionary<int, E.LogicDebugInfo> tiles, Building farm, int height, bool paintPlotFlag)
    {
        int ox = farm.X, oy = farm.Y;
        for (int dx = 0; dx < 9; dx++) {
            for (int dy = 0; dy < 9; dy++) {
                bool shed = dx < 3 && dy < 3;
                tiles[FixKey(ox + dx, oy + dy)] = new E.LogicDebugInfo {
                    structure_layer = shed ? farm.Id : 0,
                    path_connection_layer = 1,
                    path_linkage_layer = shed ? 0 : 255,
                    height_layer = height,
                    default_height_layer = height,
                    logic_layer = 0x8000 | (paintPlotFlag ? 0x0004 : 0)
                };
            }
        }
    }

    private static bool SiteOverlapsBox(TeamEnclosure.Site site, int minX, int maxX, int minY, int maxY)
    {
        if (site.Mapper == 27) {
            int sx = Math.Sign(site.EndX - site.X), sy = Math.Sign(site.EndY - site.Y);
            int len = Math.Max(Math.Abs(site.EndX - site.X), Math.Abs(site.EndY - site.Y));
            for (int i = 0; i <= len; i++) {
                int px = site.X + i * sx, py = site.Y + i * sy;
                if (px >= minX && px <= maxX && py >= minY && py <= maxY) return true;
            }
            return false;
        }
        int r = site.Mapper == 113 ? 3 : (site.Mapper == 110 || site.Mapper == 144 || site.Mapper == 145) ? 2 : 0;
        return site.X + r >= minX && site.X - r <= maxX && site.Y + r >= minY && site.Y - r <= maxY;
    }

    private static void MaterializeFixEnclosure(TeamEnclosure plan, Dictionary<int, E.LogicDebugInfo> tiles,
        List<Building> buildings, Func<int, int, E.LogicDebugInfo> baseRead, ref int nextId,
        Func<int, int, bool> nativeRefusesWall)
    {
        foreach (var s in plan.Sites.Where(p => p.Mapper == 25 && !p.TowerAccess)) {
            var cur = baseRead(s.X, s.Y);
            if (cur.structure_layer != 0 || TeamEnclosure.NaturalBarrier(cur)) continue;
            if (nativeRefusesWall != null && nativeRefusesWall(s.X, s.Y)) continue; // mimics native refusal on farm plots!
            tiles[FixKey(s.X, s.Y)] = new E.LogicDebugInfo {
                path_connection_layer = 1, path_linkage_layer = 0,
                height_layer = cur.default_height_layer + 90, default_height_layer = cur.default_height_layer,
                wall_gfx_layer = 1, wall_owner_layer = 0, logic_layer = 0x0100
            };
        }
        foreach (var s in plan.Sites.Where(p => p.Mapper == 144 || p.Mapper == 145)) {
            if (buildings.Any(b => TeamEnclosure.Gate(b.Type) && Math.Max(Math.Abs(b.X + 2 - s.X), Math.Abs(b.Y + 2 - s.Y)) <= 3))
                continue;
            var gate = new Building { Id = nextId++, Owner = 1, Type = 46, X = s.X - 2, Y = s.Y - 2 };
            buildings.Add(gate);
            int h = baseRead(s.X, s.Y).default_height_layer;
            bool ew = s.Mapper == 145;
            for (int dx = -2; dx <= 2; dx++) {
                for (int dy = -2; dy <= 2; dy++) {
                    bool passage = ew ? dy == 0 : dx == 0;
                    tiles[FixKey(s.X + dx, s.Y + dy)] = new E.LogicDebugInfo {
                        structure_layer = gate.Id, path_connection_layer = 1,
                        path_linkage_layer = passage ? (ew ? (4 | 64) : (1 | 16)) : 0,
                        height_layer = h + 90, default_height_layer = h, wall_gfx_layer = 1, logic_layer = 0x8000
                    };
                }
            }
        }
    }

    private static void CheckTier2OuterWallsExcludeStandingOrchardAndFarmFootprints()
    {
        const int H = 130;

        // 1. Primary Tier 2 planning: standing Orchards + WheatFarm intersecting candidate radius-42 Tier 2 walls
        //    STRICTLY on their non-shed plot tiles (structure_layer == 0!).
        //    - Orchard #1 at (608, 444) [608..617, 444..453] (with 0x0004 flag): intersects west candidate wall x=612 on open plot tiles.
        //    - Orchard #2 at (648, 400) [648..657, 400..409] (with 0x0004 flag): intersects north candidate wall y=406 on open plot tiles.
        //    - WheatFarm #1 at (690, 444) [690..698, 444..452] (WITHOUT 0x0004 flag!): verifies building-list farm exclusion too!
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 320 };
        var granary = new Building { Id = 19, Owner = 1, Type = 19, X = 644, Y = 448 };
        var stockpile = new Building { Id = 10, Owner = 1, Type = 10, X = 664, Y = 450 };
        PaintFixKeepAndDoors(tiles, buildings, home, H);
        buildings.Add(enemy);
        buildings.Add(granary);
        buildings.Add(stockpile);
        for (int dx = 0; dx < 4; dx++)
            for (int dy = 0; dy < 4; dy++) {
                tiles[FixKey(granary.X + dx, granary.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = granary.Id, path_connection_layer = 1, path_linkage_layer = 0,
                    height_layer = H, default_height_layer = H, logic_layer = 0x8000
                };
                tiles[FixKey(stockpile.X + dx, stockpile.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = stockpile.Id, path_connection_layer = 1, path_linkage_layer = 0,
                    height_layer = H, default_height_layer = H, logic_layer = 0x8000
                };
            }

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(FixKey(x, y), out t) ? t : FixGround(H);
        };

        var tier1 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, null, 1);
        RequireFix(tier1 != null, "Tier 1 plan failed in orchard exclusion fixture");
        int nextId = 400;
        MaterializeFixEnclosure(tier1, tiles, buildings, read, ref nextId, null);
        string reason;
        RequireFix(tier1.LayerFunctional(buildings, read, null, out reason), "Tier 1 should be functional: " + reason);

        var orchard1 = new Building { Id = 321, Owner = 1, Type = Orchard, X = 608, Y = 444 };
        var orchard2 = new Building { Id = 322, Owner = 1, Type = Orchard, X = 648, Y = 400 };
        var wheat1 = new Building { Id = 323, Owner = 1, Type = WheatFarm, X = 690, Y = 444 };
        buildings.Add(orchard1);
        buildings.Add(orchard2);
        buildings.Add(wheat1);
        PaintFixOrchard(tiles, orchard1, H, true);
        PaintFixOrchard(tiles, orchard2, H, true);
        PaintFixWheatFarm(tiles, wheat1, H, false); // test building-list exclusion even without 0x0004 flag!

        Func<int, int, bool> onAnyFarm = (px, py) =>
            (px >= 608 && px <= 617 && py >= 444 && py <= 453) ||
            (px >= 648 && px <= 657 && py >= 400 && py <= 409) ||
            (px >= 690 && px <= 698 && py >= 444 && py <= 452);

        var tier2 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, tier1, 2);
        RequireFix(tier2 != null, "Tier 2 plan should route cleanly around standing orchards and farms");
        foreach (var site in tier2.Sites) {
            RequireFix(!SiteOverlapsBox(site, 608, 617, 444, 453),
                "Tier 2 site mapper=" + site.Mapper + " at (" + site.X + "," + site.Y + ") overlapped standing Orchard #1 [608..617,444..453]");
            RequireFix(!SiteOverlapsBox(site, 648, 657, 400, 409),
                "Tier 2 site mapper=" + site.Mapper + " at (" + site.X + "," + site.Y + ") overlapped standing Orchard #2 [648..657,400..409]");
            RequireFix(!SiteOverlapsBox(site, 690, 698, 444, 452),
                "Tier 2 site mapper=" + site.Mapper + " at (" + site.X + "," + site.Y + ") overlapped standing WheatFarm #1 [690..698,444..452]");
        }
        // Materialize Tier 2 with native farm-plot wall refusal enforced -> Tier 2 MUST seal functionally!
        MaterializeFixEnclosure(tier2, tiles, buildings, read, ref nextId, onAnyFarm);
        RequireFix(tier2.LayerSealed(buildings, read) && tier2.LayerFunctional(buildings, read, null, out reason),
            "Tier 2 routed around standing orchards must seal and become functional: " + reason);

        // 2. Runtime TryBypass + BuildCurtain when a standing Orchard overlaps an ALREADY-PLANNED Tier 2 wall line
        //    (e.g., late orchard built at Crater Lake R2 style [ox..ox+9, oy..oy+9] intersecting west wall on non-shed tiles):
        var tiles2 = new Dictionary<int, E.LogicDebugInfo>();
        var buildings2 = new List<Building>();
        PaintFixKeepAndDoors(tiles2, buildings2, home, H);
        buildings2.Add(enemy);
        buildings2.Add(granary);
        for (int dx = 0; dx < 4; dx++)
            for (int dy = 0; dy < 4; dy++)
                tiles2[FixKey(granary.X + dx, granary.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = granary.Id, path_connection_layer = 1, path_linkage_layer = 0,
                    height_layer = H, default_height_layer = H, logic_layer = 0x8000
                };
        Func<int, int, E.LogicDebugInfo> read2 = (x, y) => {
            E.LogicDebugInfo t;
            return tiles2.TryGetValue(FixKey(x, y), out t) ? t : FixGround(H);
        };
        var t1b = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings2, read2, null, 1);
        RequireFix(t1b != null, "bypass fixture Tier 1 failed");
        int nid2 = 600;
        MaterializeFixEnclosure(t1b, tiles2, buildings2, read2, ref nid2, null);
        var t2b = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings2, read2, t1b, 2);
        RequireFix(t2b != null, "bypass fixture Tier 2 failed");

        // Find a clear Tier 2 wall tile well away from Tier 2 gates and corners, then place a standing Orchard
        // so its non-shed plot [ox..ox+9, oy..oy+9] cuts directly across that wall tile (shed sits clear of wall!).
        var gates2 = t2b.Sites.Where(s => s.Mapper == 144 || s.Mapper == 145).ToList();
        int t2MinX = t2b.Sites.Where(s => s.Mapper == 25 && !s.TowerAccess).Min(s => s.X);
        int t2MaxX = t2b.Sites.Where(s => s.Mapper == 25 && !s.TowerAccess).Max(s => s.X);
        int t2MinY = t2b.Sites.Where(s => s.Mapper == 25 && !s.TowerAccess).Min(s => s.Y);
        int t2MaxY = t2b.Sites.Where(s => s.Mapper == 25 && !s.TowerAccess).Max(s => s.Y);
        var hitWall = t2b.Sites
            .Where(s => s.Mapper == 25 && !s.TowerAccess && (s.X == t2MinX || s.X == t2MaxX) &&
                s.Y >= t2MinY + 14 && s.Y <= t2MaxY - 14 &&
                gates2.All(g => Math.Max(Math.Abs(g.X - s.X), Math.Abs(g.Y - s.Y)) >= 18))
            .OrderByDescending(s => gates2.Min(g => Math.Max(Math.Abs(g.X - s.X), Math.Abs(g.Y - s.Y))))
            .ThenBy(s => Math.Abs(s.Y - home.Y)).FirstOrDefault();
        RequireFix(hitWall != null, "bypass fixture requires a straight vertical wall tile away from Tier 2 gates and corners");
        var lateOrchard = new Building { Id = 350, Owner = 1, Type = Orchard, X = hitWall.X - 5, Y = hitWall.Y - 4 };
        buildings2.Add(lateOrchard);
        PaintFixOrchard(tiles2, lateOrchard, H, true);
        RequireFix(read2(hitWall.X, hitWall.Y).structure_layer == 0,
            "precondition: hitWall must intersect the non-shed orchard plot tiles (structure_layer == 0)");

        // TryBypass MUST route around BOTH standing Orchards sequentially even when a second late Orchard also
        // intersects another wall side before the first bypass completes!
        var hitNorth = t2b.Sites
            .Where(s => s.Mapper == 25 && !s.TowerAccess && s.Y == t2MinY &&
                s.X >= t2MinX + 14 && s.X <= t2MaxX - 14 &&
                gates2.All(g => Math.Max(Math.Abs(g.X - s.X), Math.Abs(g.Y - s.Y)) >= 18))
            .OrderByDescending(s => gates2.Min(g => Math.Max(Math.Abs(g.X - s.X), Math.Abs(g.Y - s.Y))))
            .FirstOrDefault();
        RequireFix(hitNorth != null, "bypass fixture requires a straight north wall tile for dual-orchard bypass check");
        var lateOrchardB = new Building { Id = 351, Owner = 1, Type = Orchard, X = hitNorth.X - 4, Y = hitNorth.Y - 5 };
        buildings2.Add(lateOrchardB);
        PaintFixOrchard(tiles2, lateOrchardB, H, true);

        bool bypassed = t2b.TryBypass(hitWall.X, hitWall.Y, buildings2, read2, new[] { t1b });
        RequireFix(bypassed, "TryBypass failed to route Tier 2 wall around first standing Orchard while second Orchard stood on north wall");
        bool bypassedB = t2b.TryBypass(hitNorth.X, hitNorth.Y, buildings2, read2, new[] { t1b });
        RequireFix(bypassedB, "TryBypass failed to route Tier 2 north wall around second standing Orchard");
        foreach (var ws in t2b.Sites.Where(p => p.Mapper == 25 && !p.TowerAccess)) {
            RequireFix(!(ws.X >= lateOrchard.X && ws.X <= lateOrchard.X + 9 && ws.Y >= lateOrchard.Y && ws.Y <= lateOrchard.Y + 9),
                "TryBypass left Tier 2 wall at (" + ws.X + "," + ws.Y + ") inside standing Orchard A");
            RequireFix(!(ws.X >= lateOrchardB.X && ws.X <= lateOrchardB.X + 9 && ws.Y >= lateOrchardB.Y && ws.Y <= lateOrchardB.Y + 9),
                "TryBypass left Tier 2 wall at (" + ws.X + "," + ws.Y + ") inside standing Orchard B");
        }
        MaterializeFixEnclosure(t2b, tiles2, buildings2, read2, ref nid2,
            (px, py) => (px >= lateOrchard.X && px <= lateOrchard.X + 9 && py >= lateOrchard.Y && py <= lateOrchard.Y + 9) ||
                        (px >= lateOrchardB.X && px <= lateOrchardB.X + 9 && py >= lateOrchardB.Y && py <= lateOrchardB.Y + 9));
        RequireFix(t2b.LayerSealed(buildings2, read2) && t2b.LayerFunctional(buildings2, read2, null, out reason),
            "Tier 2 after dual-orchard TryBypass must seal and become functional: " + reason);

        // 3. BuildCurtain immediate farm-plot bypass check: when a planned wall tile sits on a standing Orchard's
        //    non-shed plot tile (structure_layer == 0, logic_layer |= 0x0004), BuildCurtain MUST trigger bypass
        //    instead of wasting a native MAPPER_HIGH_WALL placement on the orchard plot!
        var tiles3 = new Dictionary<int, E.LogicDebugInfo>();
        var buildings3 = new List<Building>();
        PaintFixKeepAndDoors(tiles3, buildings3, home, H);
        buildings3.Add(enemy);
        buildings3.Add(granary);
        var market3 = new Building { Id = 26, Owner = 1, Type = Market, X = 661, Y = 455 };
        buildings3.Add(market3);
        for (int dx = 0; dx < 4; dx++)
            for (int dy = 0; dy < 4; dy++) {
                tiles3[FixKey(granary.X + dx, granary.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = granary.Id, path_connection_layer = 1, path_linkage_layer = 0,
                    height_layer = H, default_height_layer = H, logic_layer = 0x8000
                };
                tiles3[FixKey(market3.X + dx, market3.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = market3.Id, path_connection_layer = 1, path_linkage_layer = 0,
                    height_layer = H, default_height_layer = H, logic_layer = 0x8000
                };
            }
        Func<int, int, E.LogicDebugInfo> read3 = (x, y) => {
            E.LogicDebugInfo t;
            return tiles3.TryGetValue(FixKey(x, y), out t) ? t : FixGround(H);
        };
        var t1c = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings3, read3, null, 1);
        int nid3 = 800;
        MaterializeFixEnclosure(t1c, tiles3, buildings3, read3, ref nid3, null);
        var t2c = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings3, read3, t1c, 2);
        // Materialize Tier 2 gates so Tier 2 walls are unblocked, and place a late orchard on one wall tile.
        foreach (var g in t2c.Sites.Where(s => s.Mapper == 144 || s.Mapper == 145)) {
            var gate = new Building { Id = nid3++, Owner = 1, Type = 46, X = g.X - 2, Y = g.Y - 2 };
            buildings3.Add(gate);
            bool ew = g.Mapper == 145;
            for (int dx = -2; dx <= 2; dx++)
                for (int dy = -2; dy <= 2; dy++)
                    tiles3[FixKey(g.X + dx, g.Y + dy)] = new E.LogicDebugInfo {
                        structure_layer = gate.Id, path_connection_layer = 1,
                        path_linkage_layer = (ew ? dy == 0 : dx == 0) ? (ew ? (4 | 64) : (1 | 16)) : 0,
                        height_layer = H + 90, default_height_layer = H, wall_gfx_layer = 1, logic_layer = 0x8000
                    };
        }
        var gates3 = t2c.Sites.Where(s => s.Mapper == 144 || s.Mapper == 145).ToList();
        int t2cMinX = t2c.Sites.Where(s => s.Mapper == 25 && !s.TowerAccess).Min(s => s.X);
        int t2cMaxX = t2c.Sites.Where(s => s.Mapper == 25 && !s.TowerAccess).Max(s => s.X);
        int t2cMinY = t2c.Sites.Where(s => s.Mapper == 25 && !s.TowerAccess).Min(s => s.Y);
        int t2cMaxY = t2c.Sites.Where(s => s.Mapper == 25 && !s.TowerAccess).Max(s => s.Y);
        var hitWall3 = t2c.Sites
            .Where(s => s.Mapper == 25 && !s.TowerAccess && (s.X == t2cMinX || s.X == t2cMaxX) &&
                s.Y >= t2cMinY + 14 && s.Y <= t2cMaxY - 14 &&
                gates3.All(g => Math.Max(Math.Abs(g.X - s.X), Math.Abs(g.Y - s.Y)) >= 18))
            .OrderByDescending(s => gates3.Min(g => Math.Max(Math.Abs(g.X - s.X), Math.Abs(g.Y - s.Y))))
            .ThenBy(s => Math.Abs(s.Y - home.Y)).FirstOrDefault();
        RequireFix(hitWall3 != null, "BuildCurtain bypass fixture requires a clear vertical wall tile");
        var lateOrchard3 = new Building { Id = 360, Owner = 1, Type = Orchard, X = hitWall3.X - 5, Y = hitWall3.Y - 4 };
        buildings3.Add(lateOrchard3);
        PaintFixOrchard(tiles3, lateOrchard3, H, true);

        FixOrderSink buildSink;
        var buildCap = CreateFixCaptain(home, enemy, read3, out buildSink);
        buildCap.SetPeaceMinutes(30);
        buildCap.counts[Market] = 1;
        buildCap.counts[StoneBarracks] = 1;
        buildCap.previousPerimeters.Add(t1c);
        buildCap.shared = t2c;
        buildCap.ringStage = 2;
        buildCap.frontierBuilders = new[] { 1 };
        // Mark all other Tier 2 wall/tower/stair sites confirmed so BuildCurtain visits hitWall3 immediately!
        buildCap.curtain = t2c.Sites.Select(LocalSite).ToList();
        foreach (var cs in buildCap.curtain) {
            if (cs.X == hitWall3.X && cs.Y == hitWall3.Y && cs.Mapper == WallMapper) continue;
            cs.Confirmed = true;
            cs.Next = 999999;
        }
        // Also place a climbable tower so towers-first priority does not override hitWall3.
        var buildTower = new Building { Id = nid3++, Owner = 1, Type = LookoutTower, X = 630, Y = 430 };
        buildings3.Add(buildTower);
        buildCap.curtain.Add(new Site { Mapper = StairMapper, X = 633, Y = 430, EndX = 638, EndY = 430, Confirmed = true, Next = 999999 });
        // Evaluate in P1 Pre-Bell Fortify (rem = 6001 <= 7200) where curtain fortification is active.
        var buildHud = new E.PlayStateReturnData { game_time = 66000, gold = 1500, total_food = 80, population = 40 };
        buildHud.resources[GoodStone] = 80;
        var own3 = buildings3.Where(b => b.Owner == 1).ToList();
        buildCap.BuildCurtain(66000, &buildHud, own3, buildings3, false);
        RequireFix(buildCap.drawing == null && buildSink.PlacedMapTools.Count == 0,
            "BuildCurtain must bypass (not draw wall on) a non-shed Orchard plot tile");
        RequireFix(!t2c.Sites.Any(p => p.Mapper == 25 && !p.TowerAccess &&
                p.X >= lateOrchard3.X && p.X <= lateOrchard3.X + 9 && p.Y >= lateOrchard3.Y && p.Y <= lateOrchard3.Y + 9),
            "BuildCurtain must invoke BypassCurtain around standing Orchard 10x10 plot immediately on encounter");
    }
}
