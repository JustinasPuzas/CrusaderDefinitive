using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class BenchmarkRegressions1e52c339Checks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: 1e52c339 regressions - 0 bread buy/sell ping-pong flips, broadened stockpile expansion & saturated 4-tile iron relief, buyingWood core IronMine #1, Quarry slope bit 0x0008, reachable-only oasisTiles, peace Leather food guard, and 0m-peace desert exemption.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckBenchmarkRegressions1e52c339();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class Reg1eOrderSink : INativeOrderSink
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

    internal static void CheckBenchmarkRegressions1e52c339()
    {
        CheckZeroBreadBuySellPingPong();
        CheckStockpileExpansionBroadeningAndIronRelief();
        CheckCoreIronMineAllowedWhileBuyingWood();
        CheckQuarrySlopeBit0x0008Acceptance();
        CheckReachableOnlyOasisCrossLakeExclusion();
        CheckPeaceLeatherStrandedFoodGuardAndZeroPeaceDesertExemption();
    }

    private static void Require1e(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("1e52c339 check failed: " + reason);
    }

    private static int Key1e(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo Ground1e(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = 0x00
        };
    }

    private static E.LogicDebugInfo Oasis1e(int height = 8, int oasis = 85)
    {
        return new E.LogicDebugInfo {
            town_oasis = oasis,
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = 0x80
        };
    }

    private static E.LogicDebugInfo Water1e(int height = 4)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x100000
        };
    }

    private static void PaintKeep1e(Dictionary<int, E.LogicDebugInfo> tiles, List<Building> buildings, Building keep, int height = 8)
    {
        buildings.Add(keep);
        for (int dx = 0; dx <= 6; dx++) {
            for (int dy = 0; dy <= 6; dy++) {
                int links = 255;
                if (dx == 0) links &= ~64;
                if (dx == 6) links &= ~4;
                if (dy == 0) links &= ~1;
                if (dy == 6) links &= ~16;
                tiles[Key1e(keep.X + dx, keep.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = keep.Id, path_connection_layer = 1, path_linkage_layer = links,
                    height_layer = height + 90, default_height_layer = height, logic_layer = 0x8000
                };
            }
        }
        for (int d = 0; d < 3; d++) {
            var door = new Building { Id = keep.Id + 100 + d, Owner = keep.Owner, Type = d == 0 ? 71 : d == 1 ? 73 : 72, X = keep.X + 2 + d, Y = keep.Y + 7 };
            buildings.Add(door);
            tiles[Key1e(door.X, door.Y)] = new E.LogicDebugInfo {
                structure_layer = door.Id, path_connection_layer = 1, path_linkage_layer = 255,
                height_layer = height, default_height_layer = height, logic_layer = 0x8000
            };
        }
    }

    private static void PaintBlock1e(Dictionary<int, E.LogicDebugInfo> tiles, int id, int x0, int x1, int y0, int y1, int height = 8)
    {
        for (int px = x0; px <= x1; px++)
            for (int py = y0; py <= y1; py++)
                tiles[Key1e(px, py)] = new E.LogicDebugInfo {
                    structure_layer = id, height_layer = height, default_height_layer = height,
                    path_connection_layer = 1, path_linkage_layer = 0, logic_layer = 0x8000
                };
    }

    private static TeamEnclosure BuildEnclosure1e(Building keep, int radius, int northGateX, int westGateY)
    {
        int l = keep.X - radius, r = keep.X + radius, t = keep.Y - radius, b = keep.Y + radius;
        var sites = new List<TeamEnclosure.Site>();
        sites.Add(new TeamEnclosure.Site { X = northGateX, Y = t, Mapper = 144 });
        sites.Add(new TeamEnclosure.Site { X = l, Y = westGateY, Mapper = 145 });
        for (int x = l; x <= r; x++) {
            if (Math.Abs(x - northGateX) > 2) sites.Add(new TeamEnclosure.Site { X = x, Y = t, Mapper = 25 });
            sites.Add(new TeamEnclosure.Site { X = x, Y = b, Mapper = 25 });
        }
        for (int y = t + 1; y < b; y++) {
            if (Math.Abs(y - westGateY) > 2) sites.Add(new TeamEnclosure.Site { X = l, Y = y, Mapper = 25 });
            sites.Add(new TeamEnclosure.Site { X = r, Y = y, Mapper = 25 });
        }
        var reserved = new HashSet<int>();
        Action<int, int, int> res = (cx, cy, rad) => {
            for (int dx = -rad; dx <= rad; dx++)
                for (int dy = -rad; dy <= rad; dy++)
                    if (GameWorld.ContainsCoordinate(cx + dx, cy + dy))
                        reserved.Add(Key1e(cx + dx, cy + dy));
        };
        foreach (var s in sites) res(s.X, s.Y, 3);
        using (var ms = new MemoryStream()) {
            using (var bw = new BinaryWriter(ms)) {
                bw.Write(1);
                bw.Write(l); bw.Write(r); bw.Write(t); bw.Write(b);
                bw.Write(0); bw.Write(0);
                bw.Write(1);
                bw.Write(keep.Owner); bw.Write(keep.X); bw.Write(keep.Y);
                bw.Write(sites.Count);
                foreach (var s in sites) {
                    bw.Write(s.X); bw.Write(s.Y); bw.Write(s.Mapper);
                    bw.Write(0); bw.Write(0);
                    bw.Write(false); bw.Write(false);
                    bw.Write(-1);
                }
                bw.Write(reserved.Count);
                foreach (int cell in reserved.OrderBy(c => c)) bw.Write(cell);
                bw.Flush();
            }
            return TeamEnclosure.Import(Convert.ToBase64String(ms.ToArray()), new List<Building> { keep });
        }
    }

    private static Captain Create1eCaptain(string lord, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, TeamEnclosure tier1, out Reg1eOrderSink sink)
    {
        sink = new Reg1eOrderSink();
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
    // 1. P0: Zero Bread Buy/Sell Ping-Pong Across Buy / Hybrid / Sell in Peace & War
    // =========================================================================
    private static void CheckZeroBreadBuySellPingPong()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 600 };
        Func<int, int, E.LogicDebugInfo> plain = (x, y) => Ground1e(8);

        string[] lords = { "The Salt Widow", "The Copper Rider", "The Bellfounder", "The Orchard Keeper" };
        // Sweep peace & war, Buy (0/mo), Hybrid (partial/mo), and Sell (high/mo), starting at key bread stocks
        // including exact 1e52c339 ping-pong traps (pop=28..32, food=25..40, gold=800 & gold=2500).
        double[] prodRates = { 0.0, 3.0, 22.0, 35.0 };
        int[] startFoods = { 15, 25, 35, 42, 65, 105 };
        int[] startGolds = { 800, 2500 };

        foreach (string lord in lords) {
            foreach (bool peace in new[] { true, false }) {
                foreach (double prodMo in prodRates) {
                    foreach (int startFood in startFoods) {
                        foreach (int startGold in startGolds) {
                            Reg1eOrderSink sink;
                            var cap = Create1eCaptain(lord, keep, enemy, plain, null, out sink);
                            cap.peaceActive = peace;
                            cap.peaceEndClock = peace ? 72001 : 0;
                            cap.frontierFarmland = 60; // fertile estate so raw wheat/flour don't mask bread decisions
                            cap.counts[Market] = 1;
                            cap.counts[Granary] = 1;
                            cap.counts[Stockpile] = 4;
                            cap.counts[Woodcutter] = 4;
                            cap.counts[WheatFarm] = 3;
                            cap.counts[Mill] = 1;
                            cap.counts[Bakery] = 6;
                            cap.workforce.Observe(Woodcutter, 0, 1, 1);
                            cap.workforce.Observe(Bakery, 0, 1, 1);
                            cap.timberOutput.Observe(500, 40, true);
                            cap.foodOutput.Observe(500, 40, true);
                            cap.foodProdMo = prodMo;
                            cap.foodProdSeeded = prodMo > 0.0;
                            cap.foodProdSampleClock = 50000; // freeze EWMA during sweep

                            var hud = default(E.PlayStateReturnData);
                            hud.population = 32;
                            hud.housing_cap = 40;
                            hud.popularity = 100;
                            hud.gold = startGold;
                            hud.total_food = startFood;
                            hud.resources[GoodBread] = startFood;
                            hud.resources[GoodWood] = 40;
                            hud.rationing = 2;
                            hud.tax_rate = 3;
                            hud.tax_popularity = 25;
                            hud.upcoming_total_popularity = 25;
                            hud.trade_buy_costs[GoodBread] = 40;
                            hud.trade_sell_costs[GoodBread] = 20;
                            hud.trade_buy_amounts[GoodBread] = 5;
                            hud.trade_sell_amounts[GoodBread] = 5;

                            int flips = 0;
                            int lastDir = 0; // +1 buy, -1 sell
                            int totalBuys = 0, totalSells = 0;

                            for (int step = 0; step < 30; step++) {
                                int tick = 2000 + step * 50;
                                hud.game_time = tick;
                                sink.Clear();
                                cap.RunFrontierEconomy(tick, &hud);

                                bool boughtBread = sink.Bought.Contains(Enums.Goods.STORED_FOOD_BREAD);
                                bool soldBread = sink.Sold.Contains(Enums.Goods.STORED_FOOD_BREAD);
                                Require1e(!(boughtBread && soldBread),
                                    "same-tick bread buy AND sell for " + lord + " peace=" + peace + " prod=" + prodMo);
                                if (soldBread) {
                                    Require1e(cap.lastEconomyDecision.Mode == FoodTradeMode.Sell,
                                        "sold bread outside Sell mode (mode=" + cap.lastEconomyDecision.Mode +
                                        ") for " + lord + " peace=" + peace + " food=" + hud.total_food);
                                    hud.resources[GoodBread] -= 5;
                                    hud.total_food -= 5;
                                    hud.gold += 20;
                                    totalSells++;
                                    if (lastDir == 1) flips++;
                                    lastDir = -1;
                                }
                                if (boughtBread) {
                                    hud.resources[GoodBread] += 5;
                                    hud.total_food += 5;
                                    hud.gold -= 40;
                                    totalBuys++;
                                    if (lastDir == -1) flips++;
                                    lastDir = 1;
                                }
                            }
                            Require1e(flips == 0,
                                "bread buy/sell ping-pong detected (" + flips + " flips, buys=" + totalBuys +
                                ", sells=" + totalSells + ", endGold=" + hud.gold + ") for " + lord +
                                " peace=" + peace + " prod=" + prodMo + " startFood=" + startFood + " startGold=" + startGold);
                        }
                    }
                }
            }
        }
    }

    // =========================================================================
    // 2a. P0: Broadened Stockpile Expansion & Saturated 4-Tile Stockpile Iron Relief
    // =========================================================================
    private static void CheckStockpileExpansionBroadeningAndIronRelief()
    {
        // --- Part A: Broadened Stockpile Expansion (Refused Inner Fallback + Minor Height Tolerance + Contact>=1) ---
        const int H = 130;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 400, Y = 400 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 180, Y = 400 };
        PaintKeep1e(tiles, buildings, keep, H);
        buildings.Add(enemy);

        // Initial 4-quadrant Stockpile #1 near the inner wall edge [408..412, 400..404].
        int[][] quads = { new[] { 408, 400 }, new[] { 411, 400 }, new[] { 408, 403 }, new[] { 411, 403 } };
        for (int q = 0; q < quads.Length; q++) {
            var sp = new Building { Id = 100 + q, Owner = 1, Type = Stockpile, X = quads[q][0], Y = quads[q][1] };
            buildings.Add(sp);
            PaintBlock1e(tiles, sp.Id, sp.X, sp.X + 1, sp.Y, sp.Y + 1, H);
        }
        // Block North [408..412, 395..399] and West [403..407, 400..404] completely.
        PaintBlock1e(tiles, 701, 408, 412, 395, 399, H);
        PaintBlock1e(tiles, 702, 403, 407, 400, 404, H);

        // Build an InnerLayer (radius 18 -> R=418) so South (410,407) is inside InnerLayer (x=410<=415, y=407<=415)
        // with full +/-3 clearance, while East (415,402) [413..417] sits inside the +/-3 wall margin (418-3=415)
        // and East/SE exterior edge (416,402) sits outside InnerLayer's 3-tile margin while staying clear of the wall at x=418!
        var inner = BuildEnclosure1e(keep, 19, keep.X + 3, keep.Y + 3);
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(Key1e(x, y), out t) ? t : Ground1e(H);
        };
        Reg1eOrderSink sink;
        var cap = Create1eCaptain("The Salt Widow", keep, enemy, read, inner, out sink);
        var own = buildings.Where(b => b.Owner == 1).ToList();
        var stockPlan = new Plan("stockpile", 12, 24);

        // First selection picks inside-InnerLayer South pad; simulate refusals on every normal South pad ->
        // MUST rotate across the East edge (even inside the +/-3 straight-wall margin while staying clear of wall +/-1)!
        var seenPads = new HashSet<int>();
        bool reachedEastEdge = false;
        for (int attempt = 0; attempt < 25; attempt++) {
            int clock = 3000 + attempt * 100;
            cap.layerPlacementTick = clock;
            int sx, sy;
            if (!cap.SelectStockpileExpansionSite(own, buildings, clock, out sx, out sy)) break;
            if (sx >= 415) {
                Require1e(cap.LayerPlacement(stockPlan, buildings, ref sx, ref sy),
                    "LayerPlacement must allow broadened adjacent stockpile expansion (" + sx + "," + sy + ") once primary inner cursors are cooling/blacklisted");
                Require1e(!cap.StrictStockpileWallBlocked(sx, sy),
                    "broadened stockpile pad must remain strictly clear of walls (+/-1), towers, and gate outlets");
                reachedEastEdge = true;
                break;
            }
            seenPads.Add(Key1e(sx, sy));
            // Simulate repeated native refusal on this cursor -> blacklist!
            cap.RecordStockpileSiteRefusal(sx, sy, clock);
            cap.RecordStockpileSiteRefusal(sx, sy, clock + 10);
        }
        Require1e(reachedEastEdge,
            "Stockpile expansion must rotate to unobstructed broadened adjacent faces instead of looping on refused inner cursors (tried " + seenPads.Count + " inner pads)");

        // Minor height tolerance check: block ALL exact-H sides (N/S/W), raise East pad [413..417, 400..404]
        // by +4 height with slope bit 0x0008 (DE-legal minor terrace) while placing a cliff (0x0080) further north.
        var slopeTiles = new Dictionary<int, E.LogicDebugInfo>(tiles);
        PaintBlock1e(slopeTiles, 703, 408, 412, 405, 409, H); // block South too -> ONLY East open
        for (int px = 413; px <= 417; px++)
            for (int py = 400; py <= 404; py++)
                slopeTiles[Key1e(px, py)] = new E.LogicDebugInfo {
                    path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = H + 4, default_height_layer = H + 4,
                    logic_layer = 0x8000 | 0x0008
                };
        Func<int, int, E.LogicDebugInfo> slopeRead = (x, y) => {
            E.LogicDebugInfo t;
            return slopeTiles.TryGetValue(Key1e(x, y), out t) ? t : Ground1e(H);
        };
        var ownPiles = own.Where(b => b.Type == Stockpile).ToList();
        var slopeCands = CastleServicePolicy.StockpileExpansionCandidates(ownPiles, slopeRead, null, null);
        Require1e(slopeCands.Count > 0 && slopeCands[0].X == 415 && slopeCands[0].Y == 402,
            "StockpileExpansionCandidates must fall back to DE-legal minor height-tolerance (+4) adjacent pad when all exact-height faces are blocked");

        // Cliff (0x0080) or River (0x100000) on that East pad must STILL be rejected!
        var cliffEast = slopeTiles[Key1e(415, 402)];
        cliffEast.logic_layer |= 0x0080;
        slopeTiles[Key1e(415, 402)] = cliffEast;
        var cliffCands = CastleServicePolicy.StockpileExpansionCandidates(ownPiles, slopeRead, null, null);
        Require1e(!cliffCands.Any(c => c.X == 415 && c.Y == 402),
            "StockpileExpansionCandidates must still reject cliff (0x0080) tiles on minor-height fallback");

        // --- Part B: Saturated 4-Tile Stockpile Iron-Slot Relief ---
        Reg1eOrderSink relSink;
        var relCap = Create1eCaptain("The Salt Widow", keep, enemy, (x, y) => Ground1e(8), null, out relSink);
        relCap.frontierIron = true;
        relCap.frontierFarmland = 40;
        relCap.counts[Market] = 1;
        relCap.counts[Granary] = 1;
        relCap.counts[Stockpile] = 4; // 4 Goods Yard quadrants
        relCap.counts[IronMine] = 1;
        relCap.counts[Woodcutter] = 4;
        relCap.counts[WheatFarm] = 2;
        relCap.counts[Mill] = 1;
        relCap.counts[Bakery] = 4;
        relCap.workforce.Observe(Woodcutter, 0, 1, 1);
        relCap.workforce.Observe(Bakery, 0, 1, 1);
        relCap.timberOutput.Observe(500, 40, true);
        relCap.foodOutput.Observe(500, 40, true);

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 4000;
        hud.population = 50;
        hud.housing_cap = 56;
        hud.popularity = 100;
        hud.gold = 900;
        hud.total_food = 50;
        hud.resources[GoodBread] = 50;
        hud.rationing = 2;
        hud.tax_rate = 3;
        hud.trade_sell_amounts[GoodWood] = 5;
        hud.trade_sell_amounts[GoodStone] = 5;
        hud.trade_sell_amounts[GoodWheat] = 5;
        hud.trade_sell_amounts[GoodFlour] = 5;

        // Case 1: Excess wood=52 (2 tiles) + stone=24 (1 tile) + wheat=10 (1 tile) = 4/4 slots, iron=0 -> sells 5 Wood!
        hud.resources[GoodWood] = 52;
        hud.resources[GoodStone] = 24;
        hud.resources[GoodWheat] = 10;
        hud.resources[GoodFlour] = 0;
        hud.resources[GoodIron] = 0;
        relSink.Clear();
        relCap.RunFrontierEconomy(4000, &hud);
        Require1e(relSink.Sold.Contains(Enums.Goods.STORED_WOOD_PLANKS),
            "Saturated 4-tile stockpile (wood=52[2]+stone=24[1]+wheat=10[1], iron=0) with IronMine standing must liquidate 1 lot of excess wood to open an iron slot");

        // Case 2: 4 distinct 1-tile stacks: wood=40(1) + stone=20(1) + wheat=8(1) + flour=5(1) = 4/4 slots, iron=0 -> sells 5 Flour & does NOT re-buy Flour!
        hud.game_time = 4500;
        hud.resources[GoodWood] = 40;
        hud.resources[GoodStone] = 20;
        hud.resources[GoodWheat] = 8;
        hud.resources[GoodFlour] = 5;
        hud.resources[GoodIron] = 0;
        relSink.Clear();
        relCap.RunFrontierEconomy(4500, &hud);
        Require1e((relSink.Sold.Contains(Enums.Goods.STORED_FLOUR) || relSink.Sold.Contains(Enums.Goods.STORED_RAW_WHEAT)) &&
            !relSink.Bought.Contains(Enums.Goods.STORED_FLOUR),
            "Saturated 4-tile stockpile with 4 distinct 1-tile stacks (wood/stone/wheat/flour, iron=0) must liquidate 1 surplus lot of flour/wheat without re-buying it");

        // Negative control: when iron=2 (existing partial iron tile has 14 free space), MUST NOT liquidate wood/stone/flour!
        hud.game_time = 5000;
        hud.resources[GoodWood] = 52;
        hud.resources[GoodStone] = 24;
        hud.resources[GoodWheat] = 0;
        hud.resources[GoodFlour] = 0;
        hud.resources[GoodIron] = 2; // 2 wood + 1 stone + 1 iron = 4/4 slots, yet iron tile has 14 free space!
        relSink.Clear();
        relCap.RunFrontierEconomy(5000, &hud);
        Require1e(!relSink.Sold.Contains(Enums.Goods.STORED_WOOD_PLANKS) &&
            !relSink.Sold.Contains(Enums.Goods.STORED_STONE_BLOCKS),
            "Stockpile with partial iron tile (iron=2) must NOT unnecessarily liquidate wood or stone");
    }

    // =========================================================================
    // 2b. P0: Core IronMine #1 Allowed While buyingWood == true (River Crossing)
    // =========================================================================
    private static void CheckCoreIronMineAllowedWhileBuyingWood()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 600 };
        Reg1eOrderSink sink;
        var cap = Create1eCaptain("The Salt Widow", keep, enemy, (x, y) => Ground1e(8), null, out sink);
        cap.frontierIron = true;
        cap.frontierStone = true;
        cap.frontierBuyingWood = true; // River Crossing: buying wood!
        cap.counts[Market] = 1;
        cap.counts[Granary] = 1;
        cap.counts[Stockpile] = 4;
        cap.counts[Woodcutter] = 2;
        cap.counts[WheatFarm] = 2;
        cap.counts[Quarry] = 0; // needsQuarry=true would raise woodReserve+20 to 50+!
        cap.counts[IronMine] = 0;

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 3000;
        hud.population = 40;
        hud.housing_cap = 48;
        hud.popularity = 100;
        hud.gold = 600;
        hud.total_food = 40;
        hud.resources[GoodBread] = 40;
        hud.resources[GoodWood] = 20; // exact IronMine wood cost!
        hud.resources[GoodIron] = 10;
        hud.peasants_available_for_troops = 6;
        hud.trade_buy_costs[GoodWood] = 20;

        var ironPlan = new Plan("iron", 8, 100);
        // Core IronMine #1 MUST be allowed when wood >= 20 even while buyingWood == true and needsQuarry == true!
        Require1e(cap.FrontierBuildAllowed(ironPlan, &hud),
            "Core IronMine #1 must be allowed at wood=20 even while buyingWood=true (River Crossing)");

        // Strict wood-surplus gate MUST remain on cash-crop raw iron EXPORT while buyingWood == true!
        sink.Clear();
        cap.ExportFrontierSurplus(&hud);
        Require1e(!sink.Sold.Contains(Enums.Goods.STORED_IRON_INGOTS),
            "Cash-crop iron export must remain blocked while buyingWood=true");

        // Strict wood-surplus gate MUST remain on IronMine #2+ while buyingWood == true!
        cap.counts[IronMine] = 1;
        Require1e(!cap.FrontierBuildAllowed(ironPlan, &hud),
            "Cash-crop IronMine #2 must remain gated off while buyingWood=true");

        // When IronMine == 0 and wood == 16 (< 20) while local timber is not flowing, RunFrontierEconomy buys wood to reach 20!
        cap.counts[IronMine] = 0;
        hud.resources[GoodWood] = 16;
        sink.Clear();
        cap.RunFrontierEconomy(3000, &hud);
        Require1e(sink.Bought.Contains(Enums.Goods.STORED_WOOD_PLANKS),
            "River Crossing needing core IronMine #1 at wood=16 (<20) with gold=600 must buy wood up to 20");
    }

    // =========================================================================
    // 3. P1: Bow Ridge QuarryAreaFootprint Accepts Slope Bit 0x0008 (<= 32 delta)
    // =========================================================================
    private static void CheckQuarrySlopeBit0x0008Acceptance()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 390, Y = 336 };
        var stockpile = new Building { Id = 9, Owner = 1, Type = 10, X = 398, Y = 336 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintBlock1e(tiles, stockpile.Id, stockpile.X, stockpile.X + 4, stockpile.Y, stockpile.Y + 4, 80);

        // Exact Bow Ridge (410, 336): 6x6 stone outcrop [407..412, 333..338] with height spread 29 AND SlopeFlag 0x0008!
        for (int px = 407; px <= 412; px++) {
            for (int py = 333; py <= 338; py++) {
                int h = 80 + (px - 407) * 5 + (py - 333 >= 4 ? 4 : py - 333); // 80..109 -> spread 29
                int flags = StoneHaulSurvey.StoneFlag | (h > 80 ? 0x0008 : 0);
                tiles[Key1e(px, py)] = new E.LogicDebugInfo {
                    path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = h, default_height_layer = h,
                    town_stone_value = 25, logic_layer = flags
                };
            }
        }
        // Flat quarry further away at (410, 360) for flattest-first ranking verification.
        for (int px = 407; px <= 412; px++) {
            for (int py = 357; py <= 362; py++) {
                tiles[Key1e(px, py)] = new E.LogicDebugInfo {
                    path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = 80, default_height_layer = 80,
                    town_stone_value = 25, logic_layer = StoneHaulSurvey.StoneFlag
                };
            }
        }

        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(Key1e(px, py), out v) ? v : Ground1e(80);
        };
        var survey = new StoneHaulSurvey(read, (px, py) => false, new[] { stockpile }, new Building[0]);

        int stoneTiles, spread;
        Require1e(survey.QuarryFootprint(410, 336, out stoneTiles, out spread) &&
            stoneTiles == 36 && spread == 29 && survey.Quarry(410, 336),
            "Bow Ridge sloped 6x6 Quarry at (410,336) with slope bit 0x0008 and height spread 29 must be accepted");

        // Flattest-first ranking still prefers flat (410,360) over closer sloped (410,336), falling back to (410,336)!
        int qx, qy;
        Require1e(SelectQuarrySite(keep, new[] { Key1e(410, 336), Key1e(410, 360) }, survey, null, out qx, out qy) &&
            qx == 410 && qy == 360,
            "SelectQuarrySite must still rank flattest valid quarry (410,360) ahead of sloped (410,336)");
        Require1e(SelectQuarrySite(keep, new[] { Key1e(410, 336) }, survey, null, out qx, out qy) &&
            qx == 410 && qy == 336,
            "SelectQuarrySite must pick 0x0008-sloped Bow Ridge quarry (410,336) when no flatter quarry exists");

        // Non-rock cliffs (0x0080), sea (0x0001), farm (0x0004), river (0x100000), ford (0x200000), marsh (0x20000000), moat must STILL fail,
        // while sloped rock 0x0080 within QuarryMaxHeightDelta = 32 is accepted!
        var orig = tiles[Key1e(412, 338)];
        var slopedRock0x80 = orig; slopedRock0x80.logic_layer |= StoneHaulSurvey.CliffFlag;
        tiles[Key1e(412, 338)] = slopedRock0x80;
        Require1e(new StoneHaulSurvey(read, (px, py) => false, new[] { stockpile }, new Building[0]).Quarry(410, 336),
            "Quarry must accept sloped rock 0x0080 within QuarryMaxHeightDelta = 32");
        var nonRockCliff = orig; nonRockCliff.logic_layer = (nonRockCliff.logic_layer & ~StoneHaulSurvey.StoneFlag) | StoneHaulSurvey.CliffFlag;
        tiles[Key1e(412, 338)] = nonRockCliff;
        Require1e(!new StoneHaulSurvey(read, (px, py) => false, new[] { stockpile }, new Building[0]).Quarry(410, 336),
            "Quarry must still reject non-rock 0x0080 cliff tile");
        foreach (int badFlag in new[] { 0x0001, 0x0004, 0x4000, 0x100000, 0x200000, 0x20000000, 0x40000000 }) {
            var bad = orig;
            bad.logic_layer |= badFlag;
            tiles[Key1e(412, 338)] = bad;
            Require1e(!new StoneHaulSurvey(read, (px, py) => false, new[] { stockpile }, new Building[0]).Quarry(410, 336),
                "Quarry must still reject unbuildable flag 0x" + badFlag.ToString("X"));
        }
        tiles[Key1e(412, 338)] = orig;
    }

    // =========================================================================
    // 4a. P1: Reachable-Only oasisTiles Excluding Unreachable Cross-Lake Fertile Tiles
    // =========================================================================
    private static void CheckReachableOnlyOasisCrossLakeExclusion()
    {
        // Crater Lake layout: Keep at (400, 400) on a dry peninsula/plateau; an impassable lake wall
        // at x = 365..370 (y = 220..580) separates the keep from a massive 60x60 cross-lake fertile oasis
        // at x = 310..360, y = 370..430 (225+ stride-4 samples = 3,600+ unreachable oasis tiles!).
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 400, Y = 400 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 200, Y = 400 };
        var buildings = new List<Building>();
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintKeep1e(tiles, buildings, keep, 8);
        buildings.Add(enemy);

        // Full impassable water barrier around the west lake separating x <= 364 from x >= 371.
        for (int py = 200; py <= 600; py++) {
            for (int px = 365; px <= 370; px++)
                tiles[Key1e(px, py)] = Water1e(4);
        }
        // Massive unreachable cross-lake fertile oasis (x=312..360, y=360..440) with path_connection_layer=1!
        for (int px = 312; px <= 360; px++)
            for (int py = 360; py <= 440; py++)
                tiles[Key1e(px, py)] = Oasis1e(8, 85);

        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(Key1e(px, py), out v) ? v : Ground1e(8);
        };

        Reg1eOrderSink sink;
        var cap = Create1eCaptain("The Copper Rider", keep, enemy, read, null, out sink);
        cap.lastSurveyBuildings = buildings;
        cap.counts[Market] = 1;
        cap.counts[Granary] = 1;
        cap.counts[Stockpile] = 4;
        cap.FrontierBuildPlans();

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 2000;
        hud.population = 60;
        hud.housing_cap = 68;
        hud.popularity = 100;
        hud.gold = 600;
        hud.total_food = 50;
        hud.rationing = 2;
        cap.RefreshFrontierFoodMix(&hud);

        Require1e(cap.frontierFarmland == 0,
            "Unreachable cross-lake fertile tiles must NOT be counted in frontierFarmland (got " + cap.frontierFarmland + ")");
        Require1e(cap.frontierFoodMix.ImportWheat,
            "With 0 reachable oasis tiles (all oasis across lake), EvaluateFoodMix must enable ImportWheat");
        Require1e(cap.frontierRangedComp.Mode == RangedCompositionMode.MajorityArchers,
            "With 0 reachable oasis tiles, EvaluateRangedComposition must detect low-grass MajorityArchers");

        // Now add a reachable fertile patch on OUR side of the lake (x=420..448, y=392..420, 8x8 stride-4 samples = 64 samples).
        for (int px = 420; px <= 448; px++)
            for (int py = 392; py <= 420; py++)
                tiles[Key1e(px, py)] = Oasis1e(8, 85);

        Reg1eOrderSink reachSink;
        var reachCap = Create1eCaptain("The Copper Rider", keep, enemy, read, null, out reachSink);
        reachCap.lastSurveyBuildings = buildings;
        reachCap.FrontierBuildPlans();
        Require1e(reachCap.frontierFarmland >= 36 && reachCap.frontierFarmland <= 80,
            "Reachable on-side fertile oasis must be counted while still excluding cross-lake oasis (got " + reachCap.frontierFarmland + ")");
    }

    // =========================================================================
    // 4b & 4c. P1: Peace Leather Food Guard (food=60, crossbows>leather) & 0m-Peace Desert Exemption
    // =========================================================================
    private static void CheckPeaceLeatherStrandedFoodGuardAndZeroPeaceDesertExemption()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 600 };
        Reg1eOrderSink sink;
        var cap = Create1eCaptain("The Copper Rider", keep, enemy, (x, y) => Ground1e(8), null, out sink);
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

        // Crater Lake peace state: Copper Rider, total_food = 60 (< old equipmentFood=80!), pop = 50,
        // crossbows = 12 > leather = 0, gold = 600 -> MUST buy 125g/5 Leather Armor instead of leaving crossbows stranded!
        var hud = default(E.PlayStateReturnData);
        hud.game_time = 2500;
        hud.population = 50;
        hud.housing_cap = 56;
        hud.popularity = 100;
        hud.gold = 600;
        hud.total_food = 60;
        hud.resources[GoodBread] = 60;
        hud.resources[GoodWood] = 60;
        hud.resources[GoodCrossbows] = 12;
        hud.resources[GoodLeatherArmour] = 0;
        hud.rationing = 2;
        hud.tax_rate = 3;
        hud.trade_buy_costs[GoodLeatherArmour] = 125;

        sink.Clear();
        cap.RunFrontierEconomy(2500, &hud);
        Require1e(sink.Bought.Contains(Enums.Goods.STORED_LEATHER_ARMOUR),
            "Peace Copper Rider with food=60 (<80, >=Math.Max(35,ResFlr)) and crossbows=12 > leather=0 must buy Leather Armor");

        // Negative control 1: food = 30 (< 35) must STILL block Leather buy!
        sink.Clear();
        hud.total_food = 30;
        hud.resources[GoodBread] = 30;
        cap.RunFrontierEconomy(2550, &hud);
        Require1e(!sink.Bought.Contains(Enums.Goods.STORED_LEATHER_ARMOUR),
            "Peace Leather buy must stay blocked when food=30 (< 35)");

        // Negative control 2: NOT stranded (crossbows=0, leather=0) at food=60 (<80) for Copper in peace stays deferred!
        sink.Clear();
        hud.total_food = 60;
        hud.resources[GoodBread] = 60;
        hud.resources[GoodCrossbows] = 0;
        hud.resources[GoodLeatherArmour] = 0;
        cap.RunFrontierEconomy(2600, &hud);
        Require1e(!sink.Bought.Contains(Enums.Goods.STORED_LEATHER_ARMOUR),
            "Non-stranded Copper Rider in peace at food=60 (<80) must retain standard food-first floor");

        // 4c: 0m-peace desert map (Wide_Open_Plain): exempt early income woodcutters (<6) and orchards (<5)
        //     from the <450g cash expansion lockout while STILL capping Woodcutter #9 / Orchard #6 at low gold!
        Reg1eOrderSink desertSink;
        var desertCap = Create1eCaptain("The Copper Rider", keep, enemy, (x, y) => Ground1e(8), null, out desertSink);
        desertCap.SetPeaceMinutes(0);
        desertCap.counts[Granary] = 1;
        desertCap.counts[Market] = 1;
        desertCap.counts[Stockpile] = 4;
        desertCap.counts[Woodcutter] = 4; // building #5 (<6)
        desertCap.counts[Orchard] = 3;    // building #4 (<5)
        desertCap.workforce.Observe(Woodcutter, 0, 4, 4);
        desertCap.workforce.Observe(Orchard, 0, 3, 3);
        desertCap.timberOutput.Observe(4000, 100, true);
        desertCap.timberOutput.Observe(5500, 140, true);
        desertCap.foodOutput.Observe(4000, 100, true);
        desertCap.foodOutput.Observe(5500, 140, true);

        var desertHud = default(E.PlayStateReturnData);
        desertHud.game_time = 6000;
        desertHud.gold = 250; // < 450g lockout!
        desertHud.total_food = 60;
        desertHud.population = 32;
        desertHud.housing_cap = 40;
        desertHud.resources[GoodWood] = 25;

        var woodPlan = new Plan("woodcutter", 16, 60);
        var orchardPlan = new Plan("orchard", 13, 85);
        Require1e(desertCap.FrontierBuildAllowed(woodPlan, &desertHud),
            "0m-peace desert map must exempt early Woodcutter #5 (<6) from <450g lockout");
        Require1e(desertCap.FrontierBuildAllowed(orchardPlan, &desertHud),
            "0m-peace desert map must exempt early Orchard #4 (<5) from <450g lockout");

        desertCap.counts[Woodcutter] = 8;
        desertCap.counts[Orchard] = 5;
        Require1e(!desertCap.FrontierBuildAllowed(woodPlan, &desertHud) &&
            !desertCap.FrontierBuildAllowed(orchardPlan, &desertHud),
            "0m-peace desert map must still block Woodcutter #9 and Orchard #6 at gold=250");
    }
}
