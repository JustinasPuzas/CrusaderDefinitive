using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class BenchmarkRegressionsB00655d9Checks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: Wave 2.4 regressions (b00655d9: BedouinStockade 10x10 [-2..+7] footprint & ally Ring 1 exclusion, Bow Ridge 55g Bread floor, post-R2 Tier B 150g/100g gate).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckBenchmarkRegressionsB00655d9();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class Wave24OrderSink : INativeOrderSink
    {
        public readonly List<Enums.Goods> Bought = new List<Enums.Goods>();
        public readonly List<Enums.Goods> Sold = new List<Enums.Goods>();
        public readonly List<Enums.eChimps> Recruited = new List<Enums.eChimps>();
        public readonly List<int[]> Built = new List<int[]>();
        public readonly List<int> StartedMappers = new List<int>();

        public int GameAction(int action, int structureId, int value, int value2)
        {
            var cmd = (Enums.GameActionCommand)action;
            if (cmd == Enums.GameActionCommand.BuyGoods) Bought.Add((Enums.Goods)value);
            else if (cmd == Enums.GameActionCommand.SellGoods) Sold.Add((Enums.Goods)value);
            else if (cmd == Enums.GameActionCommand.MakeTroop) Recruited.Add((Enums.eChimps)value);
            return 1;
        }

        public int StartMapAction(int mapper)
        {
            StartedMappers.Add(mapper);
            return 1;
        }

        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState)
        {
            Built.Add(new[] { mapper, x, y, constructingOnly ? 1 : 0, mouseState });
            return 1;
        }

        public void SetAppMode(int appMode, int appSubMode) { }

        public void Clear()
        {
            Bought.Clear();
            Sold.Clear();
            Recruited.Clear();
            Built.Clear();
            StartedMappers.Clear();
        }
    }

    internal static void CheckBenchmarkRegressionsB00655d9()
    {
        CheckBedouinStockade10x10FootprintAndAlliedExclusion();
        CheckBowRidgeWartime55gBreadCashFloor();
        CheckPostRing2TierBOutpost150gAnd100gGates();
    }

    private static void RequireW24(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Wave 2.4 check failed: " + reason);
    }

    private static int W24Key(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo W24Open(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000
        };
    }

    private static E.LogicDebugInfo W24Slope(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8008
        };
    }

    private static E.LogicDebugInfo W24Wall(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    private static void PaintW24Rect(Dictionary<int, E.LogicDebugInfo> tiles, int structId,
        int x0, int y0, int w, int h, int height = 8, int pathConn = 1, byte linkage = 255)
    {
        for (int dx = 0; dx < w; dx++)
            for (int dy = 0; dy < h; dy++)
                tiles[W24Key(x0 + dx, y0 + dy)] = new E.LogicDebugInfo {
                    structure_layer = structId,
                    path_connection_layer = pathConn, path_linkage_layer = linkage,
                    height_layer = height, default_height_layer = height,
                    logic_layer = 0x8000
                };
    }

    private static void PaintW24Gate(Dictionary<int, E.LogicDebugInfo> tiles, Building gate,
        bool ew, bool large, int height = 8)
    {
        int half = large ? 3 : 2;
        int cx = gate.X + half, cy = gate.Y + half;
        for (int dx = -half; dx <= half; dx++)
            for (int dy = -half; dy <= half; dy++)
            {
                bool lane = ew ? dy == 0 : dx == 0;
                tiles[W24Key(cx + dx, cy + dy)] = new E.LogicDebugInfo {
                    structure_layer = gate.Id,
                    path_connection_layer = lane ? 1 : 0,
                    path_linkage_layer = (byte)(lane ? (ew ? (0x04 | 0x40) : (0x01 | 0x10)) : 0),
                    height_layer = height + 90, default_height_layer = height,
                    wall_gfx_layer = 1, wall_owner_layer = gate.Owner - 1,
                    logic_layer = 0x8000
                };
            }
    }

    private static TeamEnclosure CreateW24BoxRing(Building keep, int l, int r, int t, int b,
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

        int g1Half = TeamEnclosure.GateHalfExtent(gate1Mapper);
        int g2Half = TeamEnclosure.GateHalfExtent(gate2Mapper);
        ring.Sites.Add(new TeamEnclosure.Site { X = gate1X, Y = gate1Y, Mapper = gate1Mapper });
        ring.Sites.Add(new TeamEnclosure.Site { X = gate2X, Y = gate2Y, Mapper = gate2Mapper });
        Func<int, int, bool> inGate = (x, y) =>
            (Math.Abs(x - gate1X) <= g1Half && Math.Abs(y - gate1Y) <= g1Half) ||
            (Math.Abs(x - gate2X) <= g2Half && Math.Abs(y - gate2Y) <= g2Half);
        for (int x = l; x <= r; x++)
        {
            if (!inGate(x, t)) ring.Sites.Add(new TeamEnclosure.Site { X = x, Y = t, Mapper = WallMapper });
            if (!inGate(x, b)) ring.Sites.Add(new TeamEnclosure.Site { X = x, Y = b, Mapper = WallMapper });
        }
        for (int y = t + 1; y < b; y++)
        {
            if (!inGate(l, y)) ring.Sites.Add(new TeamEnclosure.Site { X = l, Y = y, Mapper = WallMapper });
            if (!inGate(r, y)) ring.Sites.Add(new TeamEnclosure.Site { X = r, Y = y, Mapper = WallMapper });
        }
        ring.DeduplicateSites();
        return ring;
    }

    private static Captain CreateW24Captain(string lord, int seatId, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, out Wave24OrderSink sink, IEnumerable<int> allies = null)
    {
        sink = new Wave24OrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) =>
            typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(cap, val);
        var allySet = new HashSet<int>(allies ?? Enumerable.Empty<int>());
        var builders = new List<int> { seatId };
        builders.AddRange(allySet);
        set("seat", seatId);
        set("opponents", new HashSet<int> { enemyKeep.Owner });
        set("alliedLords", allySet);
        set("frontierName", lord);
        set("specialty", FrontierLords.Role(lord));
        set("frontierBuilders", builders.ToArray());
        set("home", keep);
        set("enemy", enemyKeep);
        set("playerOrders", new PlayerOrders(seatId, sink));
        set("gateTerrain", read);
        set("siegeTerrain", read);
        set("castleTerrain", read);
        set("layerTerrain", read);
        set("riderTerrain", read);
        set("formationTerrain", read);
        set("mineralTerrain", read);
        set("moatTerrain", read);
        set("resourceTerrain", read);
        set("shieldTerrain", read);
        set("counts", new Dictionary<int, int>());
        set("trials", new Dictionary<int, int>());
        set("lastTrial", new Dictionary<int, int>());
        set("events", new List<object>());
        set("frames", new List<object>());
        set("reviews", new List<object>());
        set("deposits", new Dictionary<int, List<int>>());
        set("closedWorkerGates", new Dictionary<int, ClosedWorkerGate>());
        set("allyDefenses", new Dictionary<int, AllyDefenses>());
        set("curtain", new List<Site>());
        set("previousPerimeters", new List<TeamEnclosure>());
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
        set("settlementRequests", new Dictionary<int, SettlementRequest>());
        set("estateRetries", new Dictionary<int, EstateRetry>());
        set("recruitSiteRetryAfter", new Dictionary<int, int>());
        set("stockpileSiteRetryAfter", new Dictionary<int, int>());
        set("stoneSiteTries", new Dictionary<int, int>());
        set("mineralRetryAfter", new Dictionary<int, int>());
        set("frontierRoster", new Dictionary<int, int>());
        set("frontierHireFloor", new Dictionary<int, int>());
        set("frontierHireTick", new Dictionary<int, int>());
        set("frontierHomeGuard", new HashSet<uint>());
        set("frontierColumn", new HashSet<uint>());
        set("batteryScreen", new HashSet<uint>());
        set("breachParty", new HashSet<uint>());
        set("resourcePatrol", new HashSet<uint>());
        set("resourceRoads", new HashSet<int>());
        set("reliefParty", new HashSet<uint>());
        set("reliefHomeGuard", new HashSet<uint>());
        set("towerWatch", new HashSet<uint>());
        set("castleFlank", new HashSet<uint>());
        set("castlePosting", new HashSet<uint>());
        set("frontierDiggers", new HashSet<uint>());
        set("gateCompany", new HashSet<uint>());
        set("raidTroops", new HashSet<uint>());
        set("raidScreen", new HashSet<uint>());
        set("siegeCoverTroops", new HashSet<uint>());
        set("frontierMoat", new List<MoatCell>());
        set("moatRejectedUntil", new Dictionary<int, int>());
        set("ownMix", new int[5]);
        set("marketRequests", new int[(int)Enums.Goods.Count]);
        set("pendingTrades", new List<ReplayTrade>());
        set("workforce", new WorkforceBudget());
        set("timberOutput", new WorkforceOutput());
        set("foodOutput", new WorkforceOutput());
        set("observedWorkplaceSlots", new Dictionary<int, int>());
        set("readScore", new Func<E.multiplayer_stats_export>(() => default(E.multiplayer_stats_export)));
        set("mapperAvailable", new Func<int, bool>(m => true));
        set("posture", "balanced");
        set("focus", "balanced");
        set("mapMin", 0);
        set("mapMax", 800);
        return cap;
    }

    // =========================================================================
    // 1. P0: BedouinStockade (mapper 79) 10x10 [-2..+7] Footprint & Ally Ring 1 Exclusion
    // =========================================================================
    private static void CheckBedouinStockade10x10FootprintAndAlliedExclusion()
    {
        // 1A. Exact DE 2.8.2 [-2..+7] bounds & StockpileExpansionBlocked protection
        int minOff, maxOff;
        BuildingFootprintBounds(BedouinStockade, out minOff, out maxOff);
        RequireW24(minOff == -2 && maxOff == 7,
            "1A: BuildingFootprintBounds(BedouinStockade) must be [-2..+7], got [" + minOff + ".." + maxOff + "]");

        var baseTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> baseRead = (x, y) => { E.LogicDebugInfo t; return baseTiles.TryGetValue(W24Key(x, y), out t) ? t : W24Open(); };
        var dummyKeep = new Building { Id = 1, Owner = 1, Type = 41, X = 300, Y = 300 };
        var dummyEnemy = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 300 };
        Wave24OrderSink dummySink;
        var dummyCap = CreateW24Captain("The Copper Rider", 1, dummyKeep, dummyEnemy, baseRead, out dummySink);

        var spTiles = new HashSet<int> { W24Key(350, 350) };
        RequireW24(dummyCap.StockpileExpansionBlocked(BedouinStockade, 343, 343, new List<Building> { dummyKeep }, spTiles),
            "1A: BedouinStockade at (343,343) whose (+7,+7)=(350,350) hits Stockpile #2 reserve must be blocked");
        RequireW24(!dummyCap.StockpileExpansionBlocked(BedouinStockade, 342, 342, new List<Building> { dummyKeep }, spTiles),
            "1A: BedouinStockade at (342,342) whose max (+7,+7)=(349,349) clears (350,350) must not be blocked");

        // BedouinStockadeFootprintValid + EstatePlacement + unlayered LayerPlacement must reject +7/+7 obstacle!
        RequireW24(CastleServicePolicy.BedouinStockadeFootprintValid(320, 320, baseRead),
            "1A: Flat open 10x10 [-2..+7] must pass BedouinStockadeFootprintValid");
        baseTiles[W24Key(327, 327)] = W24Slope();
        RequireW24(!CastleServicePolicy.BedouinStockadeFootprintValid(320, 320, baseRead),
            "1A: Slope at (+7,+7)=(327,327) must reject BedouinStockadeFootprintValid");
        var stockadePlanBase = new Plan("stockade", 1, 22);
        string epWhy;
        RequireW24(!dummyCap.EstatePlacement(stockadePlanBase, new List<Building> { dummyKeep }, new List<Building> { dummyKeep, dummyEnemy }, 320, 320, baseRead(320, 320), out epWhy),
            "1A: EstatePlacement must reject BedouinStockade with (+7,+7) slope");
        int ux = 320, uy = 320;
        RequireW24(!dummyCap.LayerPlacement(stockadePlanBase, new List<Building> { dummyKeep, dummyEnemy }, ref ux, ref uy),
            "1A: Unlayered LayerPlacement must reject BedouinStockade with (+7,+7) slope");
        baseTiles.Remove(W24Key(327, 327));

        // 1B. Crater Lake 1v1 exact collision repro: Copper BedouinStockade at (640,426) vs Ring 1 wall 638..641,432 & gatehouse 644,432!
        var clTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> clRead = (x, y) => { E.LogicDebugInfo t; return clTiles.TryGetValue(W24Key(x, y), out t) ? t : W24Open(); };
        var clKeep = new Building { Id = 1, Owner = 1, Type = 41, X = 640, Y = 406 };
        var clEnemy = new Building { Id = 2, Owner = 2, Type = 41, X = 180, Y = 400 };
        var clSp = new Building { Id = 10, Owner = 1, Type = Stockpile, X = 650, Y = 408 };
        var clGateS = new Building { Id = 20, Owner = 1, Type = InnerGate, X = 642, Y = 430 }; // center (644,432), 5x5 [642..646, 430..434]
        var clGateW = new Building { Id = 21, Owner = 1, Type = InnerGate, X = 620, Y = 408 }; // center (622,410)
        PaintW24Rect(clTiles, clKeep.Id, clKeep.X, clKeep.Y, 8, 8);
        PaintW24Rect(clTiles, clSp.Id, clSp.X, clSp.Y, 5, 5, pathConn: 0, linkage: 0);
        // First test BEFORE walls/gate at y=432 are even built (pure planned Ring 1 contour!)
        var clRing1 = CreateW24BoxRing(clKeep, 622, 666, 392, 432,
            644, 432, GateNorthSouthMapper, 622, 410, GateEastWestMapper, clRead, 1);
        var clBuildingsPlanned = new List<Building> { clKeep, clEnemy, clSp };
        Wave24OrderSink clSink;
        var clCap = CreateW24Captain("The Copper Rider", 1, clKeep, clEnemy, clRead, out clSink);
        clCap.shared = clRing1;
        clCap.ringStage = 1;
        clCap.layerPlacementTick = 2000;
        clCap.RefreshCurtain();

        RequireW24(clCap.LayerServiceRegion("stockade") == clRing1,
            "1B: LayerServiceRegion(\"stockade\") must route through castle layer region, not null");
        var stockadePlan = new Plan("stockade", 1, 22);
        int cx = 640, cy = 426;
        RequireW24(!clCap.LayerPlacement(stockadePlan, clBuildingsPlanned, ref cx, ref cy, (px, py) => px == 640 && py == 426, null, false),
            "1B: Crater Lake BedouinStockade at (640,426) whose [+7] reaches y=433 MUST be rejected against planned Ring 1 wall 638..641,432 & gatehouse 644,432");

        // Now materialize standing Ring 1 walls & gatehouses and verify BOTH (640,426) rejection AND valid outward placement!
        PaintW24Gate(clTiles, clGateS, false, false);
        PaintW24Gate(clTiles, clGateW, true, false);
        foreach (var w in clRing1.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
            clTiles[W24Key(w.X, w.Y)] = W24Wall(1);
        var clBuildingsStanding = new List<Building> { clKeep, clEnemy, clSp, clGateS, clGateW };
        cx = 640; cy = 426;
        RequireW24(!clCap.LayerPlacement(stockadePlan, clBuildingsStanding, ref cx, ref cy, (px, py) => px == 640 && py == 426, null, false),
            "1B: Crater Lake BedouinStockade at (640,426) MUST also be rejected against standing Ring 1 wall & gatehouse");

        // Clutter Crater Lake inner Ring 1 with slopes so no 10x10 pad fits inside Ring 1 -> must fall back outward to clean 10x10!
        for (int ix = 623; ix <= 665; ix++)
            for (int iy = 393; iy <= 431; iy++)
                if (!clTiles.ContainsKey(W24Key(ix, iy)))
                    clTiles[W24Key(ix, iy)] = W24Slope();
        int ox = clKeep.X, oy = clKeep.Y;
        RequireW24(clCap.LayerPlacement(stockadePlan, clBuildingsStanding, ref ox, ref oy, null, null, false),
            "1B: When Ring 1 has no flat 10x10 pad, BedouinStockade must succeed via outward fallback");
        RequireW24(!(ox == 640 && oy == 426),
            "1B: Outward BedouinStockade must never pick colliding (640,426)");
        for (int dx = -2; dx <= 7; dx++)
            for (int dy = -2; dy <= 7; dy++)
            {
                int px = ox + dx, py = oy + dy;
                RequireW24(!clRing1.Reserved(px, py) && !TeamEnclosure.Wall(clRead(px, py)) && clRead(px, py).structure_layer == 0,
                    "1B: Chosen BedouinStockade (" + ox + "," + oy + ") 10x10 footprint must not clip Ring 1 at (" + px + "," + py + ")");
            }

        // 1C. MP-Two Falls 2v2 exact collision repro:
        //     Seat 2 BedouinStockade at (314,371) overruns Seat 1's Ring 1 wall 312..318,369
        //     AND Seat 2's west gatehouse (310,367) & south wall (319,379)!
        var tfTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> tfRead = (x, y) => { E.LogicDebugInfo t; return tfTiles.TryGetValue(W24Key(x, y), out t) ? t : W24Open(); };
        var s1Keep = new Building { Id = 1, Owner = 1, Type = 41, X = 290, Y = 390 };
        var s2Keep = new Building { Id = 2, Owner = 2, Type = 41, X = 328, Y = 359 };
        var tfEnemy = new Building { Id = 3, Owner = 3, Type = 41, X = 600, Y = 220 };
        var s2GateW = new Building { Id = 22, Owner = 2, Type = InnerGate, X = 308, Y = 365 }; // center (310,367), 5x5 [308..312, 365..369]
        var s2GateE = new Building { Id = 23, Owner = 2, Type = InnerGate, X = 350, Y = 360 }; // center (352,362)
        PaintW24Rect(tfTiles, s1Keep.Id, s1Keep.X, s1Keep.Y, 8, 8);
        PaintW24Rect(tfTiles, s2Keep.Id, s2Keep.X, s2Keep.Y, 8, 8);
        PaintW24Gate(tfTiles, s2GateW, true, false);
        PaintW24Gate(tfTiles, s2GateE, true, false);
        var s2Ring1 = CreateW24BoxRing(s2Keep, 310, 352, 344, 379,
            310, 367, GateEastWestMapper, 352, 362, GateEastWestMapper, tfRead, 1);
        foreach (var w in s2Ring1.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
            tfTiles[W24Key(w.X, w.Y)] = W24Wall(2);
        // Seat 1's Ring 1 wall at (312..318, 369) (even inside/adjacent to Seat 2's west-south corner!)
        for (int wx = 312; wx <= 318; wx++)
            tfTiles[W24Key(wx, 369)] = W24Wall(1);

        var tfBuildings = new List<Building> { s1Keep, s2Keep, tfEnemy, s2GateW, s2GateE };
        Wave24OrderSink s2Sink;
        var s2Cap = CreateW24Captain("The Copper Rider", 2, s2Keep, tfEnemy, tfRead, out s2Sink, new[] { 1 });
        s2Cap.shared = s2Ring1;
        s2Cap.ringStage = 1;
        s2Cap.layerPlacementTick = 2000;
        s2Cap.RefreshCurtain();

        RequireW24(s2Cap.AlliedRing1ServiceBlocked(BedouinStockade, 314, 371, tfBuildings, tfRead),
            "1C: AlliedRing1ServiceBlocked must reject Seat 2 BedouinStockade at (314,371) clipping Seat 1 Ring 1 wall 312..318,369");
        int s2x = 314, s2y = 371;
        RequireW24(!s2Cap.LayerPlacement(stockadePlan, tfBuildings, ref s2x, ref s2y, (px, py) => px == 314 && py == 371, null, false),
            "1C: Seat 2 LayerPlacement must reject BedouinStockade at (314,371) overrunning Seat 1 wall & Seat 2 west gatehouse/south wall");

        // Also slope Seat 2's inner Ring 1 so Seat 2 must pick a valid outward site on Seat 2's OWN non-ally side!
        for (int ix = 311; ix <= 351; ix++)
            for (int iy = 345; iy <= 378; iy++)
                if (!tfTiles.ContainsKey(W24Key(ix, iy)))
                    tfTiles[W24Key(ix, iy)] = W24Slope();
        int out2X = s2Keep.X, out2Y = s2Keep.Y;
        RequireW24(s2Cap.LayerPlacement(stockadePlan, tfBuildings, ref out2X, ref out2Y, null, null, false),
            "1C: Seat 2 BedouinStockade must succeed outward on Seat 2's own non-ally side");
        RequireW24(!s2Cap.AlliedRing1ServiceBlocked(BedouinStockade, out2X, out2Y, tfBuildings, tfRead),
            "1C: Chosen Seat 2 BedouinStockade (" + out2X + "," + out2Y + ") must stay clear of Seat 1's Ring 1");
        for (int dx = -2; dx <= 7; dx++)
            for (int dy = -2; dy <= 7; dy++)
            {
                int px = out2X + dx, py = out2Y + dy;
                RequireW24(!s2Ring1.Reserved(px, py) && !TeamEnclosure.Wall(tfRead(px, py)) && tfRead(px, py).structure_layer == 0,
                    "1C: Chosen Seat 2 BedouinStockade (" + out2X + "," + out2Y + ") 10x10 must not clip Ring 1 at (" + px + "," + py + ")");
            }

        // 1D. Rocky estate flat-valley fallback for BedouinStockade (reusing StoneBarracks/MercenaryPost valley search!)
        var rvTiles = new Dictionary<int, E.LogicDebugInfo>();
        var rvKeep = new Building { Id = 1, Owner = 1, Type = 41, X = 418, Y = 364 };
        var rvEnemy = new Building { Id = 2, Owner = 2, Type = 41, X = 700, Y = 640 };
        var rvGateW = new Building { Id = 20, Owner = 1, Type = InnerGate, X = 400, Y = 365 };
        var rvBuildings = new List<Building> { rvKeep, rvEnemy, rvGateW };
        PaintW24Rect(rvTiles, rvKeep.Id, rvKeep.X, rvKeep.Y, 8, 8, height: 16);
        PaintW24Gate(rvTiles, rvGateW, true, false, height: 16);
        Func<int, int, E.LogicDebugInfo> rvRead = (x, y) => {
            E.LogicDebugInfo t;
            if (rvTiles.TryGetValue(W24Key(x, y), out t)) return t;
            if (x >= 326 && x <= 345 && y >= 358 && y <= 373) return W24Open(height: 16);
            if (x >= 320 && x <= 460 && y >= 340 && y <= 400) return W24Slope(height: 16);
            return new E.LogicDebugInfo { path_connection_layer = 1, path_linkage_layer = 255, height_layer = 216, default_height_layer = 216, logic_layer = 0x8008 };
        };
        var rvRing1 = CreateW24BoxRing(rvKeep, 402, 446, 350, 388, 402, 367, GateEastWestMapper, 422, 350, GateNorthSouthMapper, rvRead, 1);
        foreach (var w in rvRing1.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
            rvTiles[W24Key(w.X, w.Y)] = W24Wall(1, height: 16);
        Wave24OrderSink rvSink;
        var rvCap = CreateW24Captain("The Copper Rider", 1, rvKeep, rvEnemy, rvRead, out rvSink);
        rvCap.shared = rvRing1;
        rvCap.ringStage = 1;
        rvCap.layerPlacementTick = 2000;
        int vx = rvKeep.X, vy = rvKeep.Y;
        RequireW24(rvCap.LayerPlacement(stockadePlan, rvBuildings, ref vx, ref vy, null, null, false),
            "1D: Rocky estate BedouinStockade must find flat valley pad via Priority 3 outward valley fallback");
        RequireW24(CastleServicePolicy.BedouinStockadeFootprintValid(vx, vy, rvRead),
            "1D: Valley BedouinStockade cursor (" + vx + "," + vy + ") must pass exact 10x10 [-2..+7] BedouinStockadeFootprintValid");
    }

    // =========================================================================
    // 2. P1: Bow Ridge Sparse-Farm Wartime >= 55g Bread Emergency Cash Floor (Market + food <= 20)
    // =========================================================================
    private static void CheckBowRidgeWartime55gBreadCashFloor()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W24Key(x, y), out t) ? t : W24Open(); };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 200 };
        PaintW24Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        var ring1 = CreateW24BoxRing(keep, 178, 224, 178, 224, 224, 200, GateEastWestMapper, 178, 200, GateEastWestMapper, read, 1);

        Wave24OrderSink sink;
        var cap = CreateW24Captain("The Bellfounder", 1, keep, enemy, read, out sink);
        cap.SetPeaceMinutes(15);
        cap.peaceActive = false;
        cap.shared = ring1;
        cap.ringStage = 1;
        cap.counts[Market] = 1;
        cap.counts[Granary] = 1;
        cap.counts[Stockpile] = 4;
        cap.counts[StoneBarracks] = 0;
        cap.counts[MercenaryPost] = 1;
        cap.counts[BedouinStockade] = 1;
        cap.counts[Armoury] = 1;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Orchard, 0, 1, 1);
        cap.timberOutput.Observe(34000, 100, true);
        cap.timberOutput.Observe(35000, 120, true);
        cap.foodOutput.Observe(34000, 80, true);
        cap.foodOutput.Observe(35000, 90, true);

        E.PlayStateReturnData hud = default(E.PlayStateReturnData);
        hud.game_time = 35250;
        hud.population = 40;
        hud.housing_cap = 48;
        hud.popularity = 65;
        hud.peasants_available_for_troops = 14;
        hud.resources[GoodWood] = 40;
        hud.resources[GoodStone] = 0;
        hud.resources[GoodCrossbows] = 10;
        hud.resources[GoodLeatherArmour] = 10;
        hud.resources[GoodBows] = 10;
        hud.trade_buy_costs[GoodBread] = 40;
        hud.trade_buy_costs[GoodStone] = 70;
        hud.trade_buy_costs[GoodWood] = 20;
        hud.trade_buy_costs[GoodFlour] = 160;

        // 2A. Non-critical stone buys blocked in wartime when Market stands & food <= 20!
        hud.total_food = 20;
        hud.gold = 500;
        cap.nextLayerServiceStone = 0;
        sink.Clear();
        RequireW24(!cap.FundLayerServices(35250, &hud) && sink.Bought.Count == 0,
            "2A: FundLayerServices must NOT buy stone in wartime when Market stands and food <= 20");

        cap.nextStoneTrade = 0;
        cap.layerBreachObserved = true;
        hud.total_food = 20;
        hud.gold = 500;
        sink.Clear();
        RequireW24(!cap.TradeFrontierStone(35250, &hud) && !sink.Bought.Contains(Enums.Goods.STORED_STONE_BLOCKS),
            "2A: TradeFrontierStone must NOT buy stone in wartime when Market stands and food <= 20");

        // Stone export during food emergency at food <= 20 MUST remain allowed to raise Bread cash!
        cap.layerBreachObserved = false;
        hud.total_food = 10;
        hud.gold = 40;
        hud.resources[GoodStone] = 80;
        cap.nextStoneTrade = 0;
        sink.Clear();
        RequireW24(cap.TradeFrontierStone(35300, &hud) && sink.Sold.Contains(Enums.Goods.STORED_STONE_BLOCKS),
            "2A: TradeFrontierStone must still allow selling excess stone during food emergency to fund Bread");

        // TryBuyFrontierGoods protects >= 55g ahead of non-food buys, while ALWAYS allowing Bread!
        hud.resources[GoodStone] = 0;
        hud.total_food = 18;
        hud.gold = 70; // 70 - 20 = 50 < 55 -> wood buy blocked!
        sink.Clear();
        RequireW24(!cap.TryBuyFrontierGoods(&hud, Enums.Goods.STORED_WOOD_PLANKS, 0, true),
            "2A: TryBuyFrontierGoods(wood) at food=18, gold=70 (70-20=50 < 55) must be blocked by 55g Bread floor");
        hud.gold = 75; // 75 - 20 = 55 >= 55 -> allowed!
        RequireW24(cap.TryBuyFrontierGoods(&hud, Enums.Goods.STORED_WOOD_PLANKS, 0, true),
            "2A: TryBuyFrontierGoods(wood) at food=18, gold=75 (75-20=55 >= 55) preserves 55g Bread floor");
        hud.total_food = 10;
        hud.gold = 45; // Bread buy at 45g (45 - 40 = 5) MUST remain allowed!
        sink.Clear();
        RequireW24(cap.TryBuyFrontierGoods(&hud, Enums.Goods.STORED_FOOD_BREAD, 0, true) &&
            sink.Bought.Contains(Enums.Goods.STORED_FOOD_BREAD),
            "2A: TryBuyFrontierGoods(Bread) must NEVER be blocked by the 55g Bread floor");

        // 2B. Discretionary recruitment & critical famine (food <= 10) emergency recruitment preserve >= 55g!
        cap.counts[StoneBarracks] = 1;
        cap.firstRegularHireObserved = true;
        hud.total_food = 20;
        hud.gold = 74; // 74 - 20 = 54 < 55 -> discretionary 20g Crossbowman MUST be blocked!
        cap.nextFrontierHire = 0;
        sink.Clear();
        RequireW24(!cap.RecruitFrontierUnit(36000, &hud, Enums.eChimps.CHIMP_TYPE_XBOWMAN, false) && sink.Recruited.Count == 0,
            "2B: Discretionary RecruitFrontierUnit(XBOWMAN, 20g) at food=20, gold=74 (74-20=54 < 55) must be blocked");

        hud.gold = 75; // 75 - 20 = 55 >= 55 -> first hire allowed, leaving 55g; immediate 2nd hire blocked by pending debit!
        cap.nextFrontierHire = 0;
        sink.Clear();
        RequireW24(cap.RecruitFrontierUnit(36010, &hud, Enums.eChimps.CHIMP_TYPE_XBOWMAN, false) && sink.Recruited.Count == 1,
            "2B: Discretionary RecruitFrontierUnit(XBOWMAN, 20g) at food=20, gold=75 leaves exact 55g Bread floor");
        cap.nextFrontierHire = 0;
        RequireW24(!cap.RecruitFrontierUnit(36015, &hud, Enums.eChimps.CHIMP_TYPE_ARCHER, false) && sink.Recruited.Count == 1,
            "2B: Pending hire debit tracking must prevent immediate 2nd hire from draining below 55g before native debit settles");
        cap.ObserveRegularHireCompletion(36016, 1);

        // Policy=on aggressive low-reserve vector at food=20, gold=66 MUST still respect >= 55g floor!
        float[] lowResWeights = new float[FrontierRecruitPolicy.WeightCount];
        lowResWeights[FrontierRecruitPolicy.WeightReserveScaleIndex] = -5.0f;
        lowResWeights[(int)FrontierRecruitAction.Archer] = 5.0f;
        cap.SetFrontierRecruitPolicyWeights(lowResWeights);
        cap.frontierRoster[Crossbowman] = 16;
        cap.frontierRoster[Pikeman] = 6;
        hud.total_food = 20;
        hud.gold = 66; // 66 - 12 = 54 < 55 -> blocked!
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(36020, &hud);
        RequireW24(sink.Recruited.Count == 0,
            "2B: Even aggressive policy=on low-reserve vector at food=20, gold=66 must respect >= 55g Bread floor");
        cap.SetFrontierRecruitPolicyWeights(null);

        // Bow Ridge critical famine (food <= 10): emergency recruits (closeWorkforceThreat 4 & 7) preserve >= 55g!
        cap.closeWorkforceThreat = 4;
        cap.frontierThreat = 4;
        hud.total_food = 8;
        hud.gold = 70; // 70 - 20 = 50 < 55 -> crossbow blocked; 70 - 12 = 58 >= 55 -> archer ok, leaving 58g >= 55g!
        hud.resources[GoodBows] = 0;
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(36100, &hud);
        RequireW24(sink.Recruited.Count == 0,
            "2B: Bow Ridge food=8, gold=70 with closeWorkforceThreat=4 must refuse 20g crossbow (70-20=50 < 55)");

        cap.closeWorkforceThreat = 7;
        cap.defendersAtKeep = 0;
        cap.emergencyWorkforceHires = 0;
        cap.nextEmergencyHire = 0;
        cap.nextFrontierHire = 0;
        hud.peasants_available_for_troops = 2;
        hud.total_food = 8;
        hud.gold = 70;
        sink.Clear();
        cap.RecruitWorkforceEmergency(36120, &hud);
        RequireW24(sink.Recruited.Count == 0,
            "2B: RecruitWorkforceEmergency at food=8, gold=70 must refuse 20g crossbow to protect >= 55g Bread floor");
        hud.gold = 75;
        cap.RecruitWorkforceEmergency(36130, &hud);
        RequireW24(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_XBOWMAN,
            "2B: RecruitWorkforceEmergency at food=8, gold=75 allows 20g crossbow leaving exact 55g");
        cap.ObserveRegularHireCompletion(36131, 2);

        // 2C. Hard policy=off behavior parity on healthy food > 30 states!
        cap.closeWorkforceThreat = 0;
        cap.frontierThreat = 0;
        cap.frontierRoster.Clear();
        cap.frontierRoster[Crossbowman] = 4;
        cap.frontierRoster[Pikeman] = 2;
        hud.total_food = 31; // > 30 -> healthy food parity!
        hud.peasants_available_for_troops = 14;
        hud.resources[GoodBows] = 10;
        hud.resources[GoodCrossbows] = 0;
        hud.gold = 60; // fighters=6 < 8 & food>=25 -> legacy reserve=35 -> funds=25 -> hires 12g Archer leaving 48g!
        cap.SetFrontierRecruitPolicyWeights(null);
        RequireW24(cap.FrontierRecruitReserve(&hud, 6, 12, 2) == 35,
            "2C: policy=off healthy food=31 reserve must stay exact legacy 35g");
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(36200, &hud);
        RequireW24(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARCHER,
            "2C: policy=off healthy food=31, gold=60 must preserve exact baseline Archer hire (leaving 48g)");

        // FundLayerServices also remains unblocked at food=31!
        cap.counts[StoneBarracks] = 0;
        cap.nextLayerServiceStone = 0;
        hud.total_food = 31;
        hud.gold = 400;
        hud.resources[GoodStone] = 0;
        sink.Clear();
        RequireW24(cap.FundLayerServices(36250, &hud) && sink.Bought.Contains(Enums.Goods.STORED_STONE_BLOCKS),
            "2C: FundLayerServices must remain unblocked on healthy food=31 state");
    }

    // =========================================================================
    // 3. P2: Post-Ring-2 Tier B Stone-Only Outpost 150g/35f/bill+15s Survey & 100g/25f Build Gate
    // =========================================================================
    private static void CheckPostRing2TierBOutpost150gAnd100gGates()
    {
        int bill = 110;

        // 3A. Pure CanAffordTierBOutpost checks:
        // Pre-Ring-2 seal strictly retains 900g / 40f / bill+25s!
        RequireW24(!TeamEnclosure.CanAffordTierBOutpost(true, 150, 35, bill + 15, bill, true, false, 0),
            "3A: Pre-Ring-2 seal must NOT unlock at 150g/35f/bill+15s");
        RequireW24(!TeamEnclosure.CanAffordTierBOutpost(true, 500, 35, bill + 15, bill, true, false, 0),
            "3A: Pre-Ring-2 seal must NOT unlock at 500g/35f/bill+15s");
        RequireW24(!TeamEnclosure.CanAffordTierBOutpost(true, 899, 40, bill + 25, bill, true, false, 0),
            "3A: Pre-Ring-2 seal must still require >=900g");
        RequireW24(TeamEnclosure.CanAffordTierBOutpost(true, 900, 40, bill + 25, bill, true, false, 0),
            "3A: Pre-Ring-2 seal must pass at exact 900g/40f/bill+25s");

        // Post-Ring-2 seal with threatCount < 4 unlocks at exact 150g / 35f / bill+15s!
        RequireW24(TeamEnclosure.CanAffordTierBOutpost(true, 150, 35, bill + 15, bill, true, true, 0),
            "3A: Post-Ring-2 seal with threat=0 must pass at exact 150g/35f/bill+15s");
        RequireW24(TeamEnclosure.CanAffordTierBOutpost(true, 150, 35, bill + 15, bill, true, true, 3),
            "3A: Post-Ring-2 seal with threat=3 (<4) must pass at exact 150g/35f/bill+15s");
        RequireW24(TeamEnclosure.CanAffordTierBOutpost(true, 185, 36, bill + 20, bill, true, true, 1),
            "3A: River Crossing / Crater Lake 1v2 live post-R2 gold (~185g) must pass Tier B survey");
        RequireW24(!TeamEnclosure.CanAffordTierBOutpost(true, 149, 35, bill + 15, bill, true, true, 0),
            "3A: Post-Ring-2 seal must fail at gold=149 (<150)");
        RequireW24(!TeamEnclosure.CanAffordTierBOutpost(true, 150, 34, bill + 15, bill, true, true, 0),
            "3A: Post-Ring-2 seal must fail at food=34 (<35)");
        RequireW24(!TeamEnclosure.CanAffordTierBOutpost(true, 150, 35, bill + 14, bill, true, true, 0),
            "3A: Post-Ring-2 seal must fail at stone=bill+14 (<bill+15)");

        // Threat & safety guards remain intact:
        RequireW24(!TeamEnclosure.CanAffordTierBOutpost(true, 150, 35, bill + 15, bill, true, true, 4),
            "3A: Post-Ring-2 seal with threatCount>=4 must NOT use 150g relaxed gate");
        RequireW24(!TeamEnclosure.CanAffordTierBOutpost(true, 500, 35, bill + 15, bill, true, true, 4),
            "3A: Post-Ring-2 seal with threatCount>=4 must still require 900g");
        RequireW24(TeamEnclosure.CanAffordTierBOutpost(true, 900, 40, bill + 25, bill, true, true, 4),
            "3A: High-threat (>=4) falls back to 900g/40f/bill+25s reserve");
        RequireW24(!TeamEnclosure.CanAffordTierBOutpost(false, 1200, 80, bill + 50, bill, true, true, 0),
            "3A: Unsealed Ring 1 must ALWAYS fail even if ring2Sealed=true");
        RequireW24(!TeamEnclosure.CanAffordTierBOutpost(true, 1200, 80, bill + 50, bill, false, true, 0),
            "3A: Uncleared contested cluster must ALWAYS fail even after Ring 2 seal");

        // 3B. End-to-end post-Ring-2 dispatch (CanRunFrontierResourceOutpost), survey (150g/35f),
        // and BuildFrontierResourcePerimeter (100g/25f)!
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W24Key(x, y), out t) ? t : W24Open(); };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 200 };
        var barracks = new Building { Id = 10, Owner = 1, Type = StoneBarracks, X = 190, Y = 190 };
        var armoury = new Building { Id = 11, Owner = 1, Type = Armoury, X = 190, Y = 205 };
        var r1GateE = new Building { Id = 20, Owner = 1, Type = InnerGate, X = 222, Y = 198 };
        var r1GateW = new Building { Id = 21, Owner = 1, Type = InnerGate, X = 176, Y = 198 };
        var r2GateE = new Building { Id = 22, Owner = 1, Type = InnerGate, X = 237, Y = 197 };
        var r2GateW = new Building { Id = 23, Owner = 1, Type = InnerGate, X = 157, Y = 197 };
        var mine1 = new Building { Id = 30, Owner = 1, Type = IronMine, X = 286, Y = 196 };
        var mine2 = new Building { Id = 31, Owner = 1, Type = Quarry, X = 294, Y = 202 };
        var buildings = new List<Building> { keep, enemy, barracks, armoury, r1GateE, r1GateW, r2GateE, r2GateW, mine1, mine2 };

        PaintW24Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        PaintW24Rect(tiles, barracks.Id, barracks.X, barracks.Y, 10, 10, pathConn: 0, linkage: 0);
        PaintW24Rect(tiles, armoury.Id, armoury.X, armoury.Y, 4, 4, pathConn: 0, linkage: 0);
        PaintW24Gate(tiles, r1GateE, true, false);
        PaintW24Gate(tiles, r1GateW, true, false);
        PaintW24Gate(tiles, r2GateE, true, true);
        PaintW24Gate(tiles, r2GateW, true, true);
        PaintW24Rect(tiles, mine1.Id, mine1.X, mine1.Y, 4, 4, pathConn: 0, linkage: 0);
        PaintW24Rect(tiles, mine2.Id, mine2.X, mine2.Y, 6, 6, pathConn: 0, linkage: 0);

        var r1 = CreateW24BoxRing(keep, 178, 224, 178, 224,
            224, 200, GateEastWestMapper, 178, 200, GateEastWestMapper, read, 1);
        var r2 = CreateW24BoxRing(keep, 160, 240, 160, 240,
            240, 200, LargeGateEastWestMapper, 160, 200, LargeGateEastWestMapper, read, 2);
        foreach (var w in r1.Sites.Concat(r2.Sites).Where(s => s.Mapper == WallMapper && !s.TowerAccess))
            tiles[W24Key(w.X, w.Y)] = W24Wall(1);

        Wave24OrderSink sink;
        var cap = CreateW24Captain("The Copper Rider", 1, keep, enemy, read, out sink);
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
        hud.gold = 150; // exact post-R2 Tier B survey floor (< 650g LayerOptionalDefenseFunded!)
        hud.total_food = 35; // exact post-R2 Tier B food floor (< 50f LayerOptionalDefenseFunded!)
        hud.resources[GoodStone] = 260;
        hud.game_time = 70000;
        cap.nextResourceSurvey = 0;

        RequireW24(!cap.LayerOptionalDefenseFunded(&hud, own),
            "3B: Sanity check: LayerOptionalDefenseFunded is false at 150g/35f");
        RequireW24(cap.CanRunFrontierResourceOutpost(70000, &hud, own, buildings),
            "3B: Captain.Build dispatch gate CanRunFrontierResourceOutpost must unlock post-R2 Tier B survey at 150g/35f");
        E.PlayStateReturnData subSurveyGold = hud; subSurveyGold.gold = 149;
        RequireW24(!cap.CanRunFrontierResourceOutpost(70000, &subSurveyGold, own, buildings),
            "3B: CanRunFrontierResourceOutpost must pause post-R2 survey at gold=149 (<150)");

        cap.SurveyResourcePerimeter(70000, &hud, own, buildings, new List<Soldier>());
        RequireW24(cap.resourcePerimeter != null && cap.ResourceOutpostStatus == OutpostRecipeStatus.FullRecipe,
            "3B: Sealed Ring 1 + Ring 2 with threat<4 at gold=150, food=35 must commit Tier B FullRecipe outpost");

        // BuildFrontierResourcePerimeter & dispatch proceed down to exact 100g / 25f and pause at 99g or 24f!
        E.PlayStateReturnData lowGold = hud; lowGold.gold = 99; lowGold.total_food = 30;
        cap.nextResourceBuild = 0; sink.Clear();
        RequireW24(!cap.CanRunFrontierResourceOutpost(70080, &lowGold, own, buildings),
            "3B: CanRunFrontierResourceOutpost must pause committed outpost build below gold=100");
        RequireW24(!cap.BuildFrontierResourcePerimeter(70080, &lowGold, own, buildings, new List<Soldier>()),
            "3B: BuildFrontierResourcePerimeter must pause below gold=100");

        E.PlayStateReturnData lowFood = hud; lowFood.gold = 150; lowFood.total_food = 24;
        cap.nextResourceBuild = 0; sink.Clear();
        RequireW24(!cap.CanRunFrontierResourceOutpost(70140, &lowFood, own, buildings),
            "3B: CanRunFrontierResourceOutpost must pause committed outpost build below food=25");
        RequireW24(!cap.BuildFrontierResourcePerimeter(70140, &lowFood, own, buildings, new List<Soldier>()),
            "3B: BuildFrontierResourcePerimeter must pause below food=25");

        E.PlayStateReturnData exactBuild = hud; exactBuild.gold = 100; exactBuild.total_food = 25;
        cap.nextResourceBuild = 0; sink.Clear();
        RequireW24(cap.CanRunFrontierResourceOutpost(70200, &exactBuild, own, buildings),
            "3B: CanRunFrontierResourceOutpost must allow committed outpost build at exact gold=100, food=25");
        RequireW24(cap.BuildFrontierResourcePerimeter(70200, &exactBuild, own, buildings, new List<Soldier>()),
            "3B: BuildFrontierResourcePerimeter must build at exact gold=100, food=25 (100g/25f post-seal gate)");

        // 3C. Pre-Ring-2 dispatch must NOT bypass 900g/40f when Ring 2 is NOT sealed!
        Wave24OrderSink sinkPre;
        var capPre = CreateW24Captain("The Copper Rider", 1, keep, enemy, read, out sinkPre);
        capPre.shared = r1;
        capPre.ringStage = 1;
        capPre.enclosed = true;
        capPre.peaceActive = false;
        capPre.threatCount = 0;
        capPre.frontierThreat = 0;
        capPre.counts[StoneBarracks] = 1;
        capPre.counts[Armoury] = 1;
        capPre.nextResourceSurvey = 0;
        RequireW24(!capPre.CanRunFrontierResourceOutpost(70000, &hud, own, buildings),
            "3C: Pre-Ring-2 seal must NOT dispatch Tier B survey at 150g/35f");
        E.PlayStateReturnData preRich = hud; preRich.gold = 900; preRich.total_food = 40;
        RequireW24(capPre.CanRunFrontierResourceOutpost(70000, &preRich, own, buildings),
            "3C: Pre-Ring-2 seal dispatches Tier B survey at 900g/40f");
    }
}
