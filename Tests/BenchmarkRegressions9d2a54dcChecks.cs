using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class BenchmarkRegressions9d2a54dcChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: BenchmarkRegressions9d2a54dcChecks (Wave 2.3 regressions).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckBenchmarkRegressions9d2a54dc();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class Wave23OrderSink : INativeOrderSink
    {
        public readonly List<Enums.Goods> Bought = new List<Enums.Goods>();
        public readonly List<Enums.Goods> Sold = new List<Enums.Goods>();
        public readonly List<int[]> MapActions = new List<int[]>();
        public readonly List<int> StartedMappers = new List<int>();

        public int GameAction(int action, int structureId, int value, int value2)
        {
            if (action == (int)Enums.GameActionCommand.BuyGoods) Bought.Add((Enums.Goods)value);
            else if (action == (int)Enums.GameActionCommand.SellGoods) Sold.Add((Enums.Goods)value);
            return 1;
        }

        public int StartMapAction(int mapper)
        {
            StartedMappers.Add(mapper);
            return 1;
        }

        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState)
        {
            MapActions.Add(new[] { mapper, x, y, constructingOnly ? 1 : 0, mouseState });
            return 1;
        }

        public void SetAppMode(int appMode, int appSubMode) { }

        public void Clear()
        {
            Bought.Clear();
            Sold.Clear();
            MapActions.Clear();
            StartedMappers.Clear();
        }
    }

    internal static void CheckBenchmarkRegressions9d2a54dc()
    {
        CheckRiverCrossingWoodDeadlockAndSameBankWoodcutters();
        CheckOpenDesertEarlyFletcherAndBowRidgeEmergencyFood();
        CheckMpTwoFallsTwoTileGateObstacleBypassAndClearanceUnpause();
        CheckCraterLakePostRing2TierBOutpost500gGate();
    }

    private static void RequireW23(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Wave2.3 regression check failed: " + message);
    }

    private static int W23Key(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo W23Open(int height = 8, int oasis = 0)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1,
            path_linkage_layer = 255,
            height_layer = height,
            default_height_layer = height,
            town_oasis = oasis,
            logic_layer = 0x8000
        };
    }

    private static E.LogicDebugInfo W23Wall(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1,
            path_linkage_layer = 255,
            height_layer = height + 90,
            default_height_layer = height,
            wall_gfx_layer = 1,
            wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    private static E.LogicDebugInfo W23Tree(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1,
            path_linkage_layer = 255,
            height_layer = height,
            default_height_layer = height,
            organism_layer = 42,
            logic_layer = 0x9000
        };
    }

    private static E.LogicDebugInfo W23River()
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0,
            path_linkage_layer = 0,
            height_layer = 0,
            default_height_layer = 0,
            logic_layer = 0x100000
        };
    }

    private static E.LogicDebugInfo W23Ford(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1,
            path_linkage_layer = 255,
            height_layer = height,
            default_height_layer = height,
            logic_layer = 0x208000
        };
    }

    private static void PaintW23Rect(Dictionary<int, E.LogicDebugInfo> tiles, int structId, int x0, int y0, int w, int h,
        int pathConn = 1, int linkage = 255, int height = 8)
    {
        for (int dx = 0; dx < w; dx++)
            for (int dy = 0; dy < h; dy++)
                tiles[W23Key(x0 + dx, y0 + dy)] = new E.LogicDebugInfo {
                    structure_layer = structId,
                    path_connection_layer = pathConn,
                    path_linkage_layer = linkage,
                    height_layer = height,
                    default_height_layer = height,
                    logic_layer = 0x8000
                };
    }

    private static void PaintW23Gate(Dictionary<int, E.LogicDebugInfo> tiles, Building gate, bool eastWest, bool large = false)
    {
        int span = large ? 7 : 5;
        int center = span / 2;
        for (int dx = 0; dx < span; dx++)
            for (int dy = 0; dy < span; dy++)
            {
                bool passage = eastWest ? (dy >= center - 1 && dy <= center + 1) : (dx >= center - 1 && dx <= center + 1);
                tiles[W23Key(gate.X + dx, gate.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = gate.Id,
                    path_connection_layer = passage ? 1 : 0,
                    path_linkage_layer = passage ? 255 : 0,
                    height_layer = passage ? 8 : 110,
                    default_height_layer = 8,
                    logic_layer = 0x8000
                };
            }
    }

    private static Captain CreateW23Captain(string lord, int seatId, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, out Wave23OrderSink sink)
    {
        sink = new Wave23OrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) =>
            typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(cap, val);
        set("seat", seatId);
        set("counts", new Dictionary<int, int>());
        set("lastTrial", new Dictionary<int, int>());
        set("trials", new Dictionary<int, int>());
        set("alliedLords", new HashSet<int>());
        set("opponents", new HashSet<int> { enemyKeep.Owner });
        set("marketRequests", new int[32]);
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
        set("placement", new Random(438));
        set("timberImport", new TimberImport());
        set("orchardTimeouts", new Dictionary<int, int>());
        set("innTimeouts", new Dictionary<int, int>());
        set("stockpileSiteRetryAfter", new Dictionary<int, int>());
        set("resourceRoads", new HashSet<int>());
        set("layerObservedSites", new HashSet<string>());
        set("layerRepairSites", new Dictionary<TeamEnclosure, List<Site>>());
        set("layerCapacity", new Dictionary<TeamEnclosure, List<TeamEnclosure.CapacitySite>>());
        set("castleLayerChanges", new List<object>());
        set("castleServiceChanges", new List<object>());
        set("layerRejectedSites", new Dictionary<string, int>());
        set("layerServiceDiagnostics", new Dictionary<string, int>());
        set("layerSiteRefusalCounts", new Dictionary<string, int>());
        set("layerServiceRefusalCounts", new Dictionary<string, int>());
        set("layerBlacklistedSites", new HashSet<string>());
        set("layerExteriorFallbackServices", new HashSet<string>());
        set("layerPlacementRetryAfter", new Dictionary<string, int>());
        set("layerServiceAttempts", new List<LayerServiceAttempt>());
        set("events", new List<object>());
        set("curtain", new List<Site>());
        set("clearanceSectors", new Dictionary<int, ClearanceSector>());
        set("clearanceParty", new HashSet<uint>());
        set("wallRequests", new Dictionary<int, string>());
        set("playerOrders", new PlayerOrders(seatId, sink));
        set("readScore", (Func<E.multiplayer_stats_export>)(() => default(E.multiplayer_stats_export)));
        set("mapperAvailable", (Func<int, bool>)(m => true));
        set("gateTerrain", read);
        set("siegeTerrain", read);
        set("layerTerrain", read);
        set("castleTerrain", read);
        set("resourceTerrain", read);
        set("mineralTerrain", read);
        set("moatTerrain", read);
        set("frontierName", lord);
        set("specialty", FrontierLords.Role(lord));
        set("frontierBuilders", new[] { seatId });
        set("home", keep);
        set("enemy", enemyKeep);
        set("ownGranary", new Building { Id = 19, Owner = seatId, Type = Granary, X = keep.X + 6, Y = keep.Y + 6 });
        set("foodProdSampleClock", -1);
        set("observedRationing", 2);
        set("nextTax", int.MaxValue);
        set("nextVarietyBuy", int.MaxValue);
        cap.mapMin = 0;
        cap.mapMax = 800;
        cap.SetPeaceMinutes(15);
        return cap;
    }

    private static TeamEnclosure CreateW23BoxRing(Building keep, int l, int r, int t, int b,
        int gate1X, int gate1Y, int gate1Mapper, int gate2X, int gate2Y, int gate2Mapper,
        Func<int, int, E.LogicDebugInfo> read, int stage = 1)
    {
        var ctor = typeof(TeamEnclosure).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(List<Building>) }, null);
        var ring = (TeamEnclosure)ctor.Invoke(new object[] { new List<Building> { keep } });
        typeof(TeamEnclosure).GetProperty("PlanStage").SetValue(ring, stage, null);
        var boundsType = typeof(TeamEnclosure).GetNestedType("Bounds", BindingFlags.NonPublic);
        object bounds = Activator.CreateInstance(boundsType);
        boundsType.GetField("L", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(bounds, l);
        boundsType.GetField("R", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(bounds, r);
        boundsType.GetField("T", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(bounds, t);
        boundsType.GetField("B", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(bounds, b);
        typeof(TeamEnclosure).GetField("boundary", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(ring, bounds);

        var gates = new List<TeamEnclosure.Site>();
        if (gate1Mapper != 0) gates.Add(new TeamEnclosure.Site { X = gate1X, Y = gate1Y, Mapper = gate1Mapper, AssignedOwner = keep.Owner });
        if (gate2Mapper != 0) gates.Add(new TeamEnclosure.Site { X = gate2X, Y = gate2Y, Mapper = gate2Mapper, AssignedOwner = keep.Owner });
        foreach (var g in gates) ring.Sites.Add(g);
        Func<int, int, bool> inGate = (px, py) => gates.Any(g => {
            int half = TeamEnclosure.GateHalfExtent(g.Mapper);
            return Math.Abs(px - g.X) <= half && Math.Abs(py - g.Y) <= half;
        });
        for (int px = l; px <= r; px++)
        {
            if (!inGate(px, t) && !TeamEnclosure.NaturalBarrier(read(px, t)))
                ring.Sites.Add(new TeamEnclosure.Site { X = px, Y = t, Mapper = WallMapper, AssignedOwner = keep.Owner });
            if (!inGate(px, b) && !TeamEnclosure.NaturalBarrier(read(px, b)))
                ring.Sites.Add(new TeamEnclosure.Site { X = px, Y = b, Mapper = WallMapper, AssignedOwner = keep.Owner });
        }
        for (int py = t + 1; py < b; py++)
        {
            if (!inGate(l, py) && !TeamEnclosure.NaturalBarrier(read(l, py)))
                ring.Sites.Add(new TeamEnclosure.Site { X = l, Y = py, Mapper = WallMapper, AssignedOwner = keep.Owner });
            if (!inGate(r, py) && !TeamEnclosure.NaturalBarrier(read(r, py)))
                ring.Sites.Add(new TeamEnclosure.Site { X = r, Y = py, Mapper = WallMapper, AssignedOwner = keep.Owner });
        }
        ring.DeduplicateSites();
        return ring;
    }

    // =========================================================================
    // 1. P0: River Crossing 11-Wood Deadlock Recovery + Farm Wood Reserve + Same-Bank Woodcutters
    // =========================================================================
    private static void CheckRiverCrossingWoodDeadlockAndSameBankWoodcutters()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W23Key(x, y), out t) ? t : W23Open(); };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 220 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 220 };

        // 1A. Market emergency wood auto-buy breaks the River Crossing 11-wood deadlock up to >= 30 wood!
        Wave23OrderSink sink;
        var cap = CreateW23Captain("The Salt Widow", 1, keep, enemy, read, out sink);
        cap.frontierFarmland = 40;
        cap.counts[Market] = 1;
        cap.counts[Granary] = 1;
        cap.counts[Stockpile] = 4;
        cap.counts[Mill] = 1;
        cap.counts[Bakery] = 2;
        cap.counts[Woodcutter] = 6;
        cap.counts[Hovel] = 6;
        cap.counts[WheatFarm] = 0;
        cap.counts[Fletcher] = 0;

        int woodProducedNow = 0;
        cap.readScore = () => {
            var s = default(E.multiplayer_stats_export);
            s.wood_produced[1] = woodProducedNow;
            return s;
        };

        E.PlayStateReturnData hud = default(E.PlayStateReturnData);
        hud.game_time = 2500;
        hud.population = 32;
        hud.housing_cap = 56;
        hud.popularity = 80;
        hud.total_food = 40;
        hud.resources[GoodBread] = 40;
        hud.resources[GoodWood] = 11;
        hud.gold = 160;
        hud.trade_buy_costs[GoodWood] = 20;
        hud.trade_buy_costs[GoodBread] = 40;

        // Steps wood from 11 -> 16 -> 21 -> 26 -> 31, stopping cleanly once wood >= 30!
        int[] expectedWoodSteps = { 11, 16, 21, 26 };
        for (int i = 0; i < expectedWoodSteps.Length; i++)
        {
            hud.resources[GoodWood] = expectedWoodSteps[i];
            hud.game_time = 2500 + i * 50;
            sink.Clear();
            cap.RunFrontierEconomy(hud.game_time, &hud);
            RequireW23(sink.Bought.Contains(Enums.Goods.STORED_WOOD_PLANKS),
                "1A: River Crossing wood=" + expectedWoodSteps[i] + " with woodProduced==0 & gold=160 must auto-buy wood to reach >=30");
        }
        hud.resources[GoodWood] = 31;
        hud.game_time = 2700;
        sink.Clear();
        cap.RunFrontierEconomy(2700, &hud);
        RequireW23(!sink.Bought.Contains(Enums.Goods.STORED_WOOD_PLANKS),
            "1A: Emergency wood auto-buy must stop once wood recovers to >=30 (got wood=31)");

        // Stagnation-by-clock check (>= 400 ticks without wood gain when woodProduced > 0):
        woodProducedNow = 25;
        hud.game_time = 3000;
        hud.resources[GoodWood] = 18;
        hud.gold = 160;
        sink.Clear();
        cap.RunFrontierEconomy(3000, &hud); // observes wood gain at 3000 -> NOT stagnant
        RequireW23(!sink.Bought.Contains(Enums.Goods.STORED_WOOD_PLANKS),
            "1A: Fresh local wood gain at t=3000 must NOT trigger emergency wood auto-buy");
        hud.game_time = 3350; // 350t < 400t -> still not stagnant
        sink.Clear();
        cap.RunFrontierEconomy(3350, &hud);
        RequireW23(!sink.Bought.Contains(Enums.Goods.STORED_WOOD_PLANKS),
            "1A: 350t (<400t) without wood gain must wait before emergency wood auto-buy");
        hud.game_time = 3400; // 400t >= 400t -> stagnant -> MUST auto-buy!
        sink.Clear();
        cap.RunFrontierEconomy(3400, &hud);
        RequireW23(sink.Bought.Contains(Enums.Goods.STORED_WOOD_PLANKS),
            "1A: >=400t without wood gain at wood=18, gold=160 must trigger emergency wood auto-buy");

        // Starvation reserve & gold >= 80 guard:
        RequireW23(!ShouldEmergencyBuyFrontierWood(true, true, false, 11, 79, 40, 40, 20, 0, true, true, false),
            "1A: Emergency wood must refuse below gold=80");
        RequireW23(ShouldEmergencyBuyFrontierWood(true, true, false, 11, 80, 40, 40, 20, 0, true, true, false),
            "1A: Emergency wood must allow exact gold=80 when food is safe");
        RequireW23(!ShouldEmergencyBuyFrontierWood(true, true, false, 11, 100, 12, 40, 20, 0, true, true, false),
            "1A: Emergency wood must protect starvation bread reserve when food<20 (100 < 80+40)");
        RequireW23(ShouldEmergencyBuyFrontierWood(true, true, false, 11, 120, 12, 40, 20, 0, true, true, false),
            "1A: Emergency wood may buy when gold>=80+breadReserve even at food<20");

        // 0m-peace (!FrontierEconomyActive) Economy() fallback also recovers from wood=11!
        Wave23OrderSink zeroPeaceSink;
        var zpCap = CreateW23Captain("The Copper Rider", 1, keep, enemy, read, out zeroPeaceSink);
        zpCap.SetPeaceMinutes(0);
        zpCap.frontierFarmland = 25;
        zpCap.counts[Market] = 1;
        zpCap.counts[Granary] = 1;
        zpCap.counts[Stockpile] = 2;
        zpCap.counts[Woodcutter] = 2;
        E.PlayStateReturnData zpHud = hud;
        zpHud.game_time = 3000;
        zpHud.resources[GoodWood] = 11;
        zpHud.gold = 120;
        zpHud.total_food = 35;
        zpCap.Economy(3000, &zpHud);
        RequireW23(zeroPeaceSink.Bought.Contains(Enums.Goods.STORED_WOOD_PLANKS),
            "1A: 0m-peace (!FrontierEconomyActive) Economy() must also auto-buy wood at wood=11, gold=120");

        // 1B. Opening 15-wood farm reserve ahead of 4th-6th hovel/woodcutter when wood <= 30 & farms == 0!
        var hovelPlan = new Plan("hovel", 8, 22);
        var woodPlan = new Plan("woodcutter", 6, 30);
        var wheatPlan = new Plan("wheat", 3, 35);
        cap.counts[WheatFarm] = 0;
        cap.counts[Orchard] = 0;
        cap.counts[Hovel] = 3;
        cap.counts[Woodcutter] = 3;
        cap.frontierFarmland = 40;
        hud.resources[GoodWood] = 24;
        hud.gold = 500;
        hud.total_food = 40;
        RequireW23(!cap.FrontierBuildAllowed(hovelPlan, &hud),
            "1B: 4th hovel must be blocked when farms==0 and wood<=30 to preserve 15w for WheatFarm/AppleFarm");
        RequireW23(!cap.FrontierBuildAllowed(woodPlan, &hud),
            "1B: 4th woodcutter must be blocked when farms==0 and wood<=30 to preserve 15w for WheatFarm/AppleFarm");
        RequireW23(cap.FrontierBuildAllowed(wheatPlan, &hud),
            "1B: WheatFarm #1 must remain allowed while 4th hovel/woodcutter are held back");
        cap.counts[Hovel] = 2;
        cap.counts[Woodcutter] = 2;
        RequireW23(cap.FrontierBuildAllowed(hovelPlan, &hud) && cap.FrontierBuildAllowed(woodPlan, &hud),
            "1B: 1st-3rd hovel and woodcutter must still be allowed when wood<=30");
        cap.counts[Hovel] = 3;
        cap.counts[Woodcutter] = 3;
        cap.counts[WheatFarm] = 1;
        RequireW23(cap.FrontierBuildAllowed(hovelPlan, &hud) && cap.FrontierBuildAllowed(woodPlan, &hud),
            "1B: Once 1 active food farm stands, 4th hovel and woodcutter must immediately unlock");
        cap.counts[WheatFarm] = 0;
        hud.resources[GoodWood] = 31;
        RequireW23(cap.FrontierBuildAllowed(hovelPlan, &hud) && cap.FrontierBuildAllowed(woodPlan, &hud),
            "1B: When wood > 30, 4th hovel and woodcutter must unlock cleanly");

        // 1C. Same-bank woodcutter preference over closer straight-line across-river trees!
        var riverTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> readRiver = (x, y) => { E.LogicDebugInfo t; return riverTiles.TryGetValue(W23Key(x, y), out t) ? t : W23Open(); };
        var rKeep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 220 };
        var rStock = new Building { Id = 10, Owner = 1, Type = Stockpile, X = 200, Y = 212 };
        var rWorld = new List<Building> { rKeep, rStock, enemy };
        PaintW23Rect(riverTiles, rKeep.Id, rKeep.X, rKeep.Y, 8, 8);
        PaintW23Rect(riverTiles, rStock.Id, rStock.X, rStock.Y, 5, 5, pathConn: 0, linkage: 0);
        // Full-width east-west river across y = 204, with a narrow ford to the east at x = 248..250!
        for (int rx = 0; rx < GameWorld.NativeWidth; rx++)
            riverTiles[W23Key(rx, 204)] = (rx >= 248 && rx <= 250) ? W23Ford() : W23River();
        // Across-river trees only 14 tiles straight north of stockpile (y = 198, across ford -> ~110 walk steps)
        for (int dx = -1; dx <= 1; dx++)
            riverTiles[W23Key(200 + dx, 198)] = W23Tree();
        // Same-bank trees 28 tiles south of stockpile (y = 240, dry south bank -> ~28 walk steps)
        for (int dx = -1; dx <= 1; dx++)
            riverTiles[W23Key(200 + dx, 240)] = W23Tree();

        int wx, wy, usedR;
        List<int> foundTrees;
        bool picked = SelectFrontierWoodcutterSite(rKeep, 40, 1000, new List<Building> { rKeep, rStock }, rWorld,
            null, null, null, readRiver, null, null, out wx, out wy, out foundTrees, out usedR);
        RequireW23(picked && wy > 204,
            "1C: Same-bank woodcutter preference must choose dry south bank (y>204) ahead of closer Chebyshev across-river tree (got " + wx + "," + wy + ")");

        // Fallback check: remove same-bank trees -> across-ford tree still works cleanly!
        for (int dx = -1; dx <= 1; dx++)
            riverTiles.Remove(W23Key(200 + dx, 240));
        picked = SelectFrontierWoodcutterSite(rKeep, 40, 1000, new List<Building> { rKeep, rStock }, rWorld,
            null, null, null, readRiver, null, null, out wx, out wy, out foundTrees, out usedR);
        RequireW23(picked && wy < 204,
            "1C: When no same-bank trees exist, woodcutter must still fall back to reachable across-ford bank (got " + wx + "," + wy + ")");
    }

    // =========================================================================
    // 2. P1: Open Desert Early Fletcher #1 & Bow Ridge Market Emergency Food Recovery
    // =========================================================================
    private static void CheckOpenDesertEarlyFletcherAndBowRidgeEmergencyFood()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W23Key(x, y), out t) ? t : W23Open(); };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 200 };

        // 2A. Open Desert (0m peace) & Peacetime (peaceRemaining <= 14,000t) early Fletcher #1 scheduling
        Wave23OrderSink sink;
        var desertCap = CreateW23Captain("The Copper Rider", 1, keep, enemy, read, out sink);
        desertCap.SetPeaceMinutes(0);
        desertCap.counts[Stockpile] = 1;
        desertCap.counts[Granary] = 1;
        desertCap.counts[Market] = 1;
        desertCap.counts[Woodcutter] = 2;
        desertCap.counts[Orchard] = 1;
        desertCap.counts[Armoury] = 1;
        desertCap.counts[Fletcher] = 0;

        E.PlayStateReturnData hud = default(E.PlayStateReturnData);
        hud.game_time = 6000;
        hud.population = 22;
        hud.housing_cap = 32;
        hud.total_food = 24;
        hud.gold = 220;
        hud.resources[GoodWood] = 20;
        hud.peasants_available_for_troops = 4;

        RequireW23(IsOpeningInfrastructureDuringTimberStartup(Fletcher, 0, 0),
            "2A: Fletcher #1 must be included in IsOpeningInfrastructureDuringTimberStartup");
        RequireW23(OpeningTimberStartupBuildAllowed(Fletcher, 0, 1, 0, 20, 1, false, true, 20, 24, 4),
            "2A: OpeningTimberStartupBuildAllowed must allow Fletcher #1 at wood=20 on Open Desert");
        RequireW23(desertCap.IsPriorityFirstFletcherWindow(&hud),
            "2A: Open Desert (0m peace) with baseline food+stockpile+woodcutters must activate IsPriorityFirstFletcherWindow");

        // Peacetime check (15m peace = 27,000t): gated above 14,000t remaining, unlocked at <= 14,000t remaining!
        Wave23OrderSink peaceSink;
        var peaceCap = CreateW23Captain("The Bellfounder", 1, keep, enemy, read, out peaceSink);
        peaceCap.SetPeaceMinutes(15);
        peaceCap.peaceActive = true;
        peaceCap.peaceEndClock = 27000;
        peaceCap.counts[Stockpile] = 2;
        peaceCap.counts[Granary] = 1;
        peaceCap.counts[Market] = 1;
        peaceCap.counts[Woodcutter] = 3;
        peaceCap.counts[WheatFarm] = 1;
        peaceCap.counts[Armoury] = 1;
        peaceCap.counts[Fletcher] = 0;
        var fletcherPlan = new Plan("fletcher", 4, 30);

        hud.game_time = 7000; // 20,000t remaining > 14,000t
        hud.gold = 220; hud.total_food = 24; hud.population = 22; hud.resources[GoodWood] = 25;
        RequireW23(!peaceCap.IsPriorityFirstFletcherWindow(&hud),
            "2A: Early peace (>14,000t remaining) must keep P0 eco boom priority ahead of Fletcher #1");
        RequireW23(!peaceCap.FrontierBuildAllowed(fletcherPlan, &hud),
            "2A: Early peace (>14,000t remaining) at gold=220, wood=25 must keep 600g/35f/45pop gate");

        hud.game_time = 13000; // 14,000t remaining <= 14,000t
        RequireW23(peaceCap.IsPriorityFirstFletcherWindow(&hud),
            "2A: Peace with peaceRemaining <= 14,000t and baseline eco online must activate IsPriorityFirstFletcherWindow");
        RequireW23(peaceCap.FrontierBuildAllowed(fletcherPlan, &hud),
            "2A: Fletcher #1 must be allowed at gold=220, food=24, pop=22 once peaceRemaining <= 14,000t");

        // Verify BuildLayerServices allows Fletcher #1 during IsPriorityFirstFletcherWindow once Armoury stands,
        // without deferring behind StoneBarracks!
        var svcKeep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var svcTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> readSvc = (x, y) => { E.LogicDebugInfo t; return svcTiles.TryGetValue(W23Key(x, y), out t) ? t : W23Open(); };
        PaintW23Rect(svcTiles, svcKeep.Id, svcKeep.X, svcKeep.Y, 8, 8);
        var svcRing = CreateW23BoxRing(svcKeep, 178, 224, 178, 224, 224, 200, GateEastWestMapper, 178, 200, GateEastWestMapper, readSvc, 1);
        Wave23OrderSink svcSink;
        var svcCap = CreateW23Captain("The Bellfounder", 1, svcKeep, enemy, readSvc, out svcSink);
        svcCap.SetPeaceMinutes(15);
        svcCap.peaceActive = true;
        svcCap.peaceEndClock = 27000;
        svcCap.shared = svcRing;
        svcCap.ringStage = 1;
        svcCap.counts[Granary] = 1;
        svcCap.counts[Market] = 1;
        svcCap.counts[Stockpile] = 2;
        svcCap.counts[Woodcutter] = 3;
        svcCap.counts[WheatFarm] = 1;
        svcCap.counts[Mill] = 1;
        svcCap.counts[Bakery] = 3;
        svcCap.counts[MercenaryPost] = 1;
        svcCap.counts[Armoury] = 1;
        svcCap.counts[StoneBarracks] = 0; // Deliberately missing StoneBarracks!
        svcCap.counts[Fletcher] = 0;
        svcCap.workforce.Observe(Woodcutter, 0, 1, 1);
        svcCap.workforce.Observe(Bakery, 0, 1, 1);
        svcCap.timberOutput.Observe(12400, 10, true);
        svcCap.timberOutput.Observe(12900, 40, true);
        svcCap.foodOutput.Observe(12400, 10, true);
        svcCap.foodOutput.Observe(12900, 40, true);
        var svcOwn = new List<Building> {
            svcKeep,
            new Building { Id = 10, Owner = 1, Type = Granary, X = 192, Y = 200 },
            new Building { Id = 11, Owner = 1, Type = Market, X = 192, Y = 208 },
            new Building { Id = 12, Owner = 1, Type = Stockpile, X = 210, Y = 200 },
            new Building { Id = 13, Owner = 1, Type = Woodcutter, X = 210, Y = 208 },
            new Building { Id = 14, Owner = 1, Type = WheatFarm, X = 192, Y = 192 },
            new Building { Id = 15, Owner = 1, Type = Mill, X = 200, Y = 190 },
            new Building { Id = 16, Owner = 1, Type = Bakery, X = 206, Y = 190 },
            new Building { Id = 17, Owner = 1, Type = Bakery, X = 212, Y = 190 },
            new Building { Id = 18, Owner = 1, Type = Bakery, X = 216, Y = 190 },
            new Building { Id = 20, Owner = 1, Type = MercenaryPost, X = 186, Y = 214 },
            new Building { Id = 21, Owner = 1, Type = Armoury, X = 204, Y = 214 }
        };
        var svcBlds = new List<Building>(svcOwn) { enemy };
        E.PlayStateReturnData svcHud = default(E.PlayStateReturnData);
        svcHud.game_time = 13000;
        svcHud.population = 32;
        svcHud.housing_cap = 40;
        svcHud.total_food = 30;
        svcHud.gold = 260;
        svcHud.resources[GoodWood] = 24;
        svcHud.resources[GoodStone] = 0; // Cannot build StoneBarracks (needs 15s) -> Fletcher #1 must proceed!
        svcHud.peasants_available_for_troops = 5;
        bool builtSvcFletcher = svcCap.BuildLayerServices(13000, &svcHud, svcOwn, svcBlds, null);
        RequireW23(builtSvcFletcher && svcCap.settlementRequests.ContainsKey(Fletcher),
            "2A: BuildLayerServices must place Fletcher #1 during IsPriorityFirstFletcherWindow once Armoury stands without waiting for StoneBarracks");

        // Negative control: Fletcher #2 still respects 600g/35f/45pop when wood < 80
        peaceCap.counts[Fletcher] = 1;
        RequireW23(!peaceCap.IsPriorityFirstFletcherWindow(&hud) && !peaceCap.FrontierBuildAllowed(fletcherPlan, &hud),
            "2A: Fletcher #2+ must still respect standard 600g/35f/45pop gate when wood < 80");

        // 2B. Bow Ridge Market emergency food recovery at food <= 10, gold >= 100
        Wave23OrderSink foodSink;
        var bowCap = CreateW23Captain("The Bellfounder", 1, keep, enemy, read, out foodSink);
        bowCap.SetPeaceMinutes(15);
        bowCap.peaceActive = false;
        bowCap.counts[Market] = 1;
        bowCap.counts[Granary] = 1;
        bowCap.counts[Stockpile] = 4;
        bowCap.counts[Inn] = 1;
        bowCap.counts[Brewer] = 1;
        bowCap.counts[StoneBarracks] = 0; // FundLayerServices would otherwise preempt Economy()!
        bowCap.frontierAleDecision = new AleModeDecision { Mode = AleSupplyMode.BuyAle, NeedsBridgingAleLot = true };

        E.PlayStateReturnData bowHud = default(E.PlayStateReturnData);
        bowHud.game_time = 50000;
        bowHud.population = 40;
        bowHud.housing_cap = 48;
        bowHud.popularity = 65;
        bowHud.total_food = 8; // <= 10 critical food collapse!
        bowHud.resources[GoodBread] = 8;
        bowHud.resources[GoodStone] = 0;
        bowHud.resources[GoodWood] = 20;
        bowHud.gold = 140; // >= 100
        bowHud.trade_buy_costs[GoodBread] = 40;
        bowHud.trade_buy_costs[GoodCheese] = 40;
        bowHud.trade_buy_costs[GoodFruit] = 40;
        bowHud.trade_buy_costs[GoodStone] = 70;
        bowHud.trade_buy_costs[GoodAle] = 100;

        bowCap.Economy(50000, &bowHud);
        int breadBuys = foodSink.Bought.Count(g => g == Enums.Goods.STORED_FOOD_BREAD);
        bool boughtSecondFood = foodSink.Bought.Contains(Enums.Goods.STORED_FOOD_CHEESE) ||
            foodSink.Bought.Contains(Enums.Goods.STORED_FOOD_FRUIT);
        RequireW23(breadBuys == 1 && boughtSecondFood,
            "2B: Bow Ridge food<=10 with gold=140 must buy Bread (once) + 2nd distinct food lot ahead of stone/ale/wood (got " +
            string.Join(",", foodSink.Bought.Select(g => g.ToString()).ToArray()) + ")");
        RequireW23(!foodSink.Bought.Contains(Enums.Goods.STORED_STONE_BLOCKS) &&
            !foodSink.Bought.Contains(Enums.Goods.STORED_FOOD_ALE) &&
            !foodSink.Bought.Contains(Enums.Goods.STORED_RAW_HOPS),
            "2B: Emergency food tick at food<=10 must NOT let stone/ale/hops preempt or drain famine cash");

        // Direct RunFrontierEconomy invocation at food=10, gold=110 also buys emergency food reliably!
        foodSink.Clear();
        bowHud.game_time = 50050;
        bowHud.total_food = 10;
        bowHud.resources[GoodBread] = 10;
        bowHud.gold = 110;
        bowCap.RunFrontierEconomy(50050, &bowHud);
        RequireW23(foodSink.Bought.Contains(Enums.Goods.STORED_FOOD_BREAD),
            "2B: Direct RunFrontierEconomy at food=10, gold=110 must buy emergency bread reliably");
        RequireW23(!ShouldEmergencyBuyFrontierFood(true, true, 11, 140, 40, 0),
            "2B: Emergency food helper must not trigger above food=10");
        RequireW23(!ShouldEmergencyBuyFrontierFood(true, false, 5, 140, 40, 0),
            "2B: Emergency food helper must require an existing Granary");
    }

    // =========================================================================
    // 3. P1: MP-Two Falls 2-Tile Gate-Obstacle BypassCurtain + Clearance Un-Pause + Allied Union
    // =========================================================================
    private static void CheckMpTwoFallsTwoTileGateObstacleBypassAndClearanceUnpause()
    {
        // 3A. Seat 2 MP-Two Falls geometry: east Ring 1 wall at x=310, 5x5 E/W gate at (310,367) [308..312, 365..369],
        //     and 4x4 obstacle struct 461 at [307..310, 360..363] immediately north of gate-abutment tile (310,364),
        //     plus south gate-abutment tile (310,370) failing native placement.
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W23Key(x, y), out t) ? t : W23Open(); };
        var keep = new Building { Id = 1, Owner = 2, Type = 41, X = 278, Y = 363 };
        var enemy = new Building { Id = 2, Owner = 3, Type = 41, X = 560, Y = 363 };
        var eastGate = new Building { Id = 30, Owner = 2, Type = InnerGate, X = 308, Y = 365 };
        var westGate = new Building { Id = 31, Owner = 2, Type = InnerGate, X = 264, Y = 365 };
        var struct461 = new Building { Id = 461, Owner = 0, Type = 15, X = 307, Y = 360 }; // 4x4 blocking obstacle!
        var buildings = new List<Building> { keep, enemy, eastGate, westGate, struct461 };

        PaintW23Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        PaintW23Gate(tiles, eastGate, true, false);
        PaintW23Gate(tiles, westGate, true, false);
        PaintW23Rect(tiles, struct461.Id, 307, 360, 4, 4, pathConn: 0, linkage: 0);

        var ring1 = CreateW23BoxRing(keep, 266, 310, 348, 386,
            310, 367, GateEastWestMapper, 266, 367, GateEastWestMapper, read, 1);

        // Materialize all existing Ring 1 walls EXCEPT the obstacle-blocked run (310,360..364) and south gap (310,370)
        foreach (var w in ring1.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
        {
            if (w.X == 310 && ((w.Y >= 360 && w.Y <= 364) || w.Y == 370)) continue;
            tiles[W23Key(w.X, w.Y)] = W23Wall(2);
        }

        // Bypass north 1-2 tile gap (310,364) abutting struct 461 (310,360..363) and gate flank (310,365)!
        var failedKeys = new HashSet<int> { W23Key(310, 364), W23Key(310, 370) };
        bool okNorth = ring1.TryBypass(310, 364, buildings, read, null, failedKeys);
        RequireW23(okNorth,
            "3A: BypassCurtain must detour cleanly around 4x4 struct 461 (310,360-363) abutting gate-flank gap 310,364");

        // Materialize newly bypassed north walls
        foreach (var w in ring1.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
        {
            if (w.X == 310 && w.Y == 370) continue;
            if (!TeamEnclosure.Wall(read(w.X, w.Y)))
                tiles[W23Key(w.X, w.Y)] = W23Wall(2);
        }

        // Bypass south 1-tile gap (310,370) abutting south gate flank (310,369)!
        bool okSouth = ring1.TryBypass(310, 370, buildings, read, null, failedKeys);
        RequireW23(okSouth,
            "3A: BypassCurtain must seal 1-tile gap 310,370 immediately abutting 5x5 gate south flank 310,369");

        // Verify NO wall was erroneously placed onto the gate footprint [308..312, 365..369] or its doorway lane!
        foreach (var w in ring1.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
        {
            bool inGateBody = Math.Abs(w.X - 310) <= 2 && Math.Abs(w.Y - 367) <= 2;
            bool inDoorway = Math.Abs(w.Y - 367) <= 2 && Math.Abs(w.X - 310) <= 7;
            RequireW23(!inGateBody && !inDoorway,
                "3A: Bypass wall at " + w.X + "," + w.Y + " must NOT intrude onto 5x5 gate footprint or E/W doorway lane");
            if (!TeamEnclosure.Wall(read(w.X, w.Y)))
                tiles[W23Key(w.X, w.Y)] = W23Wall(2);
        }
        RequireW23(ring1.IsClosed(buildings, read) && ring1.LayerSealed(buildings, read),
            "3A: After bypassing 310,364 (struct 461) and 310,370, Ring 1 must be 100% closed and sealed (isClosed=" +
            ring1.IsClosed(buildings, read) + ", sealed=" + ring1.LayerSealed(buildings, read) +
            ", nearEast=" + string.Join(" ", ring1.Sites.Where(s => s.X >= 304 && s.Y >= 357 && s.Y <= 373)
                .OrderBy(s => s.Y).ThenBy(s => s.X).Select(s => s.X + "," + s.Y + "(" + s.Mapper + ")").ToArray()) + ")");

        // 3A-bis. Barrier-to-barrier 1-tile gap: friendly Tower at (310,360-363) and Gate at (310,365-369), gap (310,364)!
        var btTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> readBt = (x, y) => { E.LogicDebugInfo t; return btTiles.TryGetValue(W23Key(x, y), out t) ? t : W23Open(); };
        var btTower = new Building { Id = 462, Owner = 2, Type = LookoutTower, X = 309, Y = 361 };
        var btBuildings = new List<Building> { keep, enemy, eastGate, westGate, btTower };
        PaintW23Rect(btTiles, keep.Id, keep.X, keep.Y, 8, 8);
        PaintW23Gate(btTiles, eastGate, true, false);
        PaintW23Gate(btTiles, westGate, true, false);
        PaintW23Rect(btTiles, btTower.Id, 309, 361, 3, 3, pathConn: 0, linkage: 0);
        var btRing = CreateW23BoxRing(keep, 266, 310, 348, 386,
            310, 367, GateEastWestMapper, 266, 367, GateEastWestMapper, readBt, 1);
        btRing.Sites.RemoveAll(s => s.Mapper == WallMapper && s.X == 310 && s.Y >= 361 && s.Y <= 363);
        foreach (var w in btRing.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
            if (!(w.X == 310 && w.Y == 364)) btTiles[W23Key(w.X, w.Y)] = W23Wall(2);
        bool okTowerGateGap = btRing.TryBypass(310, 364, btBuildings, readBt, null, new HashSet<int> { W23Key(310, 364) });
        RequireW23(okTowerGateGap,
            "3A-bis: BypassCurtain must seal 1-tile gap 310,364 sandwiched between friendly Tower and Gatehouse");
        foreach (var w in btRing.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
            if (!TeamEnclosure.Wall(readBt(w.X, w.Y))) btTiles[W23Key(w.X, w.Y)] = W23Wall(2);
        RequireW23(btRing.IsClosed(btBuildings, readBt),
            "3A-bis: Ring 1 must be 100% closed after sealing barrier-to-barrier 1-tile Tower-Gate gap");

        // 3B. Seat 1 319,379 Clearance un-pause: moat sector isolation + DynamicExtra decay + no infinite Tries>=2 pause!
        var cTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> readC = (x, y) => { E.LogicDebugInfo t; return cTiles.TryGetValue(W23Key(x, y), out t) ? t : W23Open(); };
        var keep1 = new Building { Id = 1, Owner = 1, Type = 41, X = 290, Y = 363 };
        var gate1E = new Building { Id = 40, Owner = 1, Type = InnerGate, X = 317, Y = 365 };
        var gate1W = new Building { Id = 41, Owner = 1, Type = InnerGate, X = 276, Y = 365 };
        var blds1 = new List<Building> { keep1, enemy, gate1E, gate1W };
        PaintW23Rect(cTiles, keep1.Id, keep1.X, keep1.Y, 8, 8);
        PaintW23Gate(cTiles, gate1E, true, false);
        PaintW23Gate(cTiles, gate1W, true, false);
        var seat1Ring = CreateW23BoxRing(keep1, 278, 319, 348, 386,
            319, 367, GateEastWestMapper, 278, 367, GateEastWestMapper, readC, 1);
        foreach (var w in seat1Ring.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
            if (!(w.X == 319 && w.Y == 379)) cTiles[W23Key(w.X, w.Y)] = W23Wall(1);

        Wave23OrderSink cSink;
        var cap1 = CreateW23Captain("The Copper Rider", 1, keep1, enemy, readC, out cSink);
        cap1.SetPeaceMinutes(0);
        cap1.peaceActive = false;
        cap1.shared = seat1Ring;
        cap1.ringStage = 1;
        cap1.counts[Stockpile] = 4;
        cap1.counts[Granary] = 1;
        cap1.counts[Market] = 1;
        cap1.RefreshCurtain();

        // Moat at (319,374) and wall at (319,379) share the exact same 16x16 sector (19,23) and dist 5 <= 6!
        var distantSiege = new List<Soldier> {
            new Soldier { Id = 900, Serial = 900, Owner = 3, Type = FieldCatapult, X = 359, Y = 374, Health = 1000, MaxHealth = 1000 }
        };
        RequireW23(cap1.IsMoatSiteContestedByClearance(30000, 319, 374, distantSiege),
            "3B: Moat site (319,374) must contest against enemy siege 40t away (< 52t moat siege radius)");
        RequireW23(!cap1.IsBuildSiteContestedByClearance(30000, 319, 379, WallMapper, 0, distantSiege),
            "3B: Wall site (319,379) MUST NOT be contaminated by same-sector moat 52t clearance radius");

        // DynamicExtra must decay cleanly back to 0 when VerifyClear -> Clear finishes!
        cap1.ReportBuildSiteProblemBuild(31000, 319, 379, WallMapper, 0);
        int sk = ClearancePolicy.SectorKey(319, 379);
        RequireW23(cap1.ClearanceSectors[sk].DynamicExtra == 4 && cap1.ClearanceSectors[sk].TriggerRadius == 19,
            "3B: ReportBuildSiteProblemBuild must widen DynamicExtra to +4");
        var farFoe = new List<Soldier> {
            new Soldier { Id = 901, Serial = 901, Owner = 3, Type = Swordsman, X = 355, Y = 379, Health = 1000, MaxHealth = 1000 }
        };
        cap1.IsBuildSiteContestedByClearance(31050, 319, 379, WallMapper, 0, farFoe); // Contested -> VerifyClear (until 31350)
        RequireW23(!cap1.IsBuildSiteContestedByClearance(31350, 319, 379, WallMapper, 0, farFoe),
            "3B: Sector must reach Clear at +300t when enemies are distant");
        RequireW23(cap1.ClearanceSectors[sk].DynamicExtra == 0 && cap1.ClearanceSectors[sk].TriggerRadius == 15,
            "3B: VerifyClear -> Clear must decay DynamicExtra back to 0 and restore base TriggerRadius=15");

        // Stale peace Tries==2 on final wall (319,379) with enemy 22t away (15 < 22 < 31) must NOT infinitely pause BuildCurtain!
        var gapSite = cap1.curtain.First(s => s.X == 319 && s.Y == 379 && s.Mapper == WallMapper);
        gapSite.Tries = 2;
        gapSite.LastAttempt = 25000;
        gapSite.LastAttemptInPeace = true;
        gapSite.Next = 0;
        cap1.observedAllEnemyUnits = new List<Soldier> {
            new Soldier { Id = 902, Serial = 902, Owner = 3, Type = Swordsman, X = 341, Y = 379, Health = 1000, MaxHealth = 1000 }
        };
        cap1.nextCurtainBuild = 0;
        E.PlayStateReturnData cHud = default(E.PlayStateReturnData);
        cHud.game_time = 32000;
        cHud.resources[GoodStone] = 40;
        cHud.gold = 500;
        cHud.total_food = 50;
        cSink.Clear();
        bool builtGap = cap1.BuildCurtain(32000, &cHud, blds1.Where(b => b.Owner == 1).ToList(), blds1, false);
        RequireW23(builtGap && cSink.StartedMappers.Contains(WallMapper) && cap1.drawing != null &&
            cap1.drawing.X == 319 && cap1.drawing.Y == 379,
            "3B: BuildCurtain must attempt final gap (319,379) instead of infinitely re-pausing on stale peace Tries>=2 with distant enemy at 22t");

        // 3C. Once both close allies seal Ring 1 (MP-Two Falls <=80t separation), Shared Allied Union Ring 2 is adopted!
        var uTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> readU = (x, y) => { E.LogicDebugInfo t; return uTiles.TryGetValue(W23Key(x, y), out t) ? t : W23Open(); };
        var uKeep1 = new Building { Id = 1, Owner = 1, Type = 41, X = 280, Y = 300 };
        var uKeep2 = new Building { Id = 2, Owner = 2, Type = 41, X = 328, Y = 300 }; // distance 48 <= 80 close allies!
        var uEnemy = new Building { Id = 3, Owner = 3, Type = 41, X = 600, Y = 300 };
        var uBlds = new List<Building> { uKeep1, uKeep2, uEnemy };
        PaintW23Rect(uTiles, uKeep1.Id, uKeep1.X, uKeep1.Y, 8, 8);
        PaintW23Rect(uTiles, uKeep2.Id, uKeep2.X, uKeep2.Y, 8, 8);
        var uRing1A = CreateW23BoxRing(uKeep1, 264, 300, 284, 320, 300, 302, GateEastWestMapper, 264, 302, GateEastWestMapper, readU, 1);
        var uRing1B = CreateW23BoxRing(uKeep2, 312, 348, 284, 320, 348, 302, GateEastWestMapper, 312, 302, GateEastWestMapper, readU, 1);
        var uUnion = TeamEnclosure.PlanAlliedUnionRing2(new List<Building> { uKeep1, uKeep2 }, uEnemy, uBlds, readU,
            new List<TeamEnclosure> { uRing1A, uRing1B }, null, 1);
        RequireW23(uUnion != null && uUnion.IsAlliedUnion && uUnion.PlanStage == 2,
            "3C: Once both close MP-Two Falls allies seal Ring 1, PlanAlliedUnionRing2 must adopt Shared Allied Union Ring 2");
    }

    // =========================================================================
    // 4. P2: Crater Lake Tier B Outpost Post-Ring-2-Seal 500g / 35f / bill+15s Gate
    // =========================================================================
    private static void CheckCraterLakePostRing2TierBOutpost500gGate()
    {
        int bill = 110;

        // 4A. Pure CanAffordTierBOutpost gate checks:
        // Before Ring 2 seals: strictly retains 900g / 40f / bill+25s!
        RequireW23(!TeamEnclosure.CanAffordTierBOutpost(true, 500, 35, bill + 15, bill, true, false, 0),
            "4A: Pre-Ring-2 seal must NOT unlock at 500g/35f/bill+15s");
        RequireW23(!TeamEnclosure.CanAffordTierBOutpost(true, 899, 40, bill + 25, bill, true, false, 0),
            "4A: Pre-Ring-2 seal must still require >=900g");
        RequireW23(TeamEnclosure.CanAffordTierBOutpost(true, 900, 40, bill + 25, bill, true, false, 0),
            "4A: Pre-Ring-2 seal must pass at exact 900g/40f/bill+25s");

        // After Ring 1 + Ring 2 seal with threatCount < 4: unlocks at exact 150g / 35f / bill+15s (Wave 2.4)!
        RequireW23(TeamEnclosure.CanAffordTierBOutpost(true, 150, 35, bill + 15, bill, true, true, 0),
            "4A: Post-Ring-2 seal with threat=0 must pass at exact 150g/35f/bill+15s");
        RequireW23(TeamEnclosure.CanAffordTierBOutpost(true, 500, 35, bill + 15, bill, true, true, 3),
            "4A: Post-Ring-2 seal with threat=3 (<4) must pass at 500g/35f/bill+15s");
        RequireW23(!TeamEnclosure.CanAffordTierBOutpost(true, 149, 35, bill + 15, bill, true, true, 0),
            "4A: Post-Ring-2 seal must fail at gold=149 (<150)");
        RequireW23(!TeamEnclosure.CanAffordTierBOutpost(true, 150, 34, bill + 15, bill, true, true, 0),
            "4A: Post-Ring-2 seal must fail at food=34 (<35)");
        RequireW23(!TeamEnclosure.CanAffordTierBOutpost(true, 150, 35, bill + 14, bill, true, true, 0),
            "4A: Post-Ring-2 seal must fail at stone=bill+14 (<bill+15)");

        // Threat & safety guards intact:
        RequireW23(!TeamEnclosure.CanAffordTierBOutpost(true, 500, 35, bill + 15, bill, true, true, 4),
            "4A: Post-Ring-2 seal with threatCount>=4 must NOT use 500g relaxed gate");
        RequireW23(TeamEnclosure.CanAffordTierBOutpost(true, 900, 40, bill + 25, bill, true, true, 4),
            "4A: High-threat (>=4) falls back to 900g/40f/bill+25s reserve");
        RequireW23(!TeamEnclosure.CanAffordTierBOutpost(false, 1200, 80, bill + 50, bill, true, true, 0),
            "4A: Unsealed Ring 1 must ALWAYS fail even if ring2Sealed=true");
        RequireW23(!TeamEnclosure.CanAffordTierBOutpost(true, 1200, 80, bill + 50, bill, false, true, 0),
            "4A: Uncleared contested cluster must ALWAYS fail even after Ring 2 seal");

        // 4B. End-to-end SurveyResourcePerimeter + BuildFrontierResourcePerimeter with Ring 1 + Ring 2 both sealed!
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W23Key(x, y), out t) ? t : W23Open(); };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 200 };
        var r1GateE = new Building { Id = 20, Owner = 1, Type = InnerGate, X = 222, Y = 198 };
        var r1GateW = new Building { Id = 21, Owner = 1, Type = InnerGate, X = 176, Y = 198 };
        var r2GateE = new Building { Id = 22, Owner = 1, Type = InnerGate, X = 237, Y = 197 };
        var r2GateW = new Building { Id = 23, Owner = 1, Type = InnerGate, X = 157, Y = 197 };
        var mine1 = new Building { Id = 30, Owner = 1, Type = IronMine, X = 286, Y = 196 };
        var mine2 = new Building { Id = 31, Owner = 1, Type = Quarry, X = 294, Y = 202 };
        var buildings = new List<Building> { keep, enemy, r1GateE, r1GateW, r2GateE, r2GateW, mine1, mine2 };

        PaintW23Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        PaintW23Gate(tiles, r1GateE, true, false);
        PaintW23Gate(tiles, r1GateW, true, false);
        PaintW23Gate(tiles, r2GateE, true, true);
        PaintW23Gate(tiles, r2GateW, true, true);
        PaintW23Rect(tiles, mine1.Id, mine1.X, mine1.Y, 4, 4, pathConn: 0, linkage: 0);
        PaintW23Rect(tiles, mine2.Id, mine2.X, mine2.Y, 6, 6, pathConn: 0, linkage: 0);

        var r1 = CreateW23BoxRing(keep, 178, 224, 178, 224,
            224, 200, GateEastWestMapper, 178, 200, GateEastWestMapper, read, 1);
        var r2 = CreateW23BoxRing(keep, 160, 240, 160, 240,
            240, 200, LargeGateEastWestMapper, 160, 200, LargeGateEastWestMapper, read, 2);
        foreach (var w in r1.Sites.Concat(r2.Sites).Where(s => s.Mapper == WallMapper && !s.TowerAccess))
            tiles[W23Key(w.X, w.Y)] = W23Wall(1);

        Wave23OrderSink sink;
        var cap = CreateW23Captain("The Copper Rider", 1, keep, enemy, read, out sink);
        cap.previousPerimeters.Add(r1);
        cap.shared = r2;
        cap.ringStage = 2;
        cap.enclosed = true;
        cap.peaceActive = false;
        cap.threatCount = 1;
        cap.frontierThreat = 1;
        cap.counts[StoneBarracks] = 1;
        cap.counts[Armoury] = 1;
        cap.counts[Market] = 1;
        cap.RefreshCurtain();

        var own = buildings.Where(b => b.Owner == 1).ToList();
        E.PlayStateReturnData hud = default(E.PlayStateReturnData);
        hud.gold = 540; // < 900 pre-R2 floor, yet >= 500 post-R2 floor!
        hud.total_food = 36; // < 40 pre-R2 floor, yet >= 35 post-R2 floor!
        hud.resources[GoodStone] = 260;
        hud.game_time = 70000;
        cap.nextResourceSurvey = 0;
        cap.SurveyResourcePerimeter(70000, &hud, own, buildings, new List<Soldier>());
        RequireW23(cap.resourcePerimeter != null && cap.ResourceOutpostStatus == OutpostRecipeStatus.FullRecipe,
            "4B: Sealed Ring 1 + Ring 2 with threat<4 at gold=540, food=36 must commit Tier B FullRecipe outpost");

        // BuildFrontierResourcePerimeter proceeds down to 100g / 25f (Wave 2.4) and pauses below 100g or 25f!
        E.PlayStateReturnData lowGold = hud; lowGold.gold = 99; lowGold.total_food = 30;
        cap.nextResourceBuild = 0; sink.Clear();
        RequireW23(!cap.BuildFrontierResourcePerimeter(70080, &lowGold, own, buildings, new List<Soldier>()),
            "4B: BuildFrontierResourcePerimeter must pause below gold=100");

        E.PlayStateReturnData lowFood = hud; lowFood.gold = 350; lowFood.total_food = 24;
        cap.nextResourceBuild = 0; sink.Clear();
        RequireW23(!cap.BuildFrontierResourcePerimeter(70140, &lowFood, own, buildings, new List<Soldier>()),
            "4B: BuildFrontierResourcePerimeter must pause below food=25");

        E.PlayStateReturnData okBuild = hud; okBuild.gold = 110; okBuild.total_food = 26;
        cap.nextResourceBuild = 0; sink.Clear();
        RequireW23(cap.BuildFrontierResourcePerimeter(70200, &okBuild, own, buildings, new List<Soldier>()),
            "4B: BuildFrontierResourcePerimeter must build at gold=110, food=26 (100g/25f post-seal gate)");
    }
}
