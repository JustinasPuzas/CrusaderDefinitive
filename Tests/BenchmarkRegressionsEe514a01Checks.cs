using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class BenchmarkRegressionsEe514a01Checks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: Wave 2.5 regressions (ee514a01: Ring 2 0-attempt stall elimination, Bow Ridge food<=30 floor + wood sale + wartime tax, rear-safe 10x10 Stockade fallback & 2v2 shared-union wartime throttle).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckBenchmarkRegressionsEe514a01();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class Wave25OrderSink : INativeOrderSink
    {
        public readonly List<Enums.Goods> Bought = new List<Enums.Goods>();
        public readonly List<Enums.Goods> Sold = new List<Enums.Goods>();
        public readonly List<Enums.eChimps> Recruited = new List<Enums.eChimps>();
        public readonly List<int[]> Built = new List<int[]>();
        public readonly List<int> StartedMappers = new List<int>();
        public readonly List<int[]> AppModes = new List<int[]>();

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

        public void SetAppMode(int appMode, int appSubMode)
        {
            AppModes.Add(new[] { appMode, appSubMode });
        }

        public void Clear()
        {
            Bought.Clear();
            Sold.Clear();
            Recruited.Clear();
            Built.Clear();
            StartedMappers.Clear();
            AppModes.Clear();
        }
    }

    internal static void CheckBenchmarkRegressionsEe514a01()
    {
        CheckRing2ZeroAttemptStallElimination();
        CheckBowRidgeFoodLiquidityWoodSaleAndTax();
        CheckRearSafeStockadeFallbackAnd2v2UnionThrottle();
    }

    private static void RequireW25(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Wave 2.5 check failed: " + reason);
    }

    private static int W25Key(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo W25Open(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000
        };
    }

    private static E.LogicDebugInfo W25Slope(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8008
        };
    }

    private static E.LogicDebugInfo W25Water(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x0010
        };
    }

    private static E.LogicDebugInfo W25Rubble(int structId, int height = 8)
    {
        return new E.LogicDebugInfo {
            structure_layer = structId,
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000
        };
    }

    private static E.LogicDebugInfo W25Wall(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    private static void PaintW25Rect(Dictionary<int, E.LogicDebugInfo> tiles, int structId,
        int x0, int y0, int w, int h, int height = 8, int pathConn = 1, byte linkage = 255)
    {
        for (int dx = 0; dx < w; dx++)
            for (int dy = 0; dy < h; dy++)
                tiles[W25Key(x0 + dx, y0 + dy)] = new E.LogicDebugInfo {
                    structure_layer = structId,
                    path_connection_layer = pathConn, path_linkage_layer = linkage,
                    height_layer = height, default_height_layer = height,
                    logic_layer = 0x8000
                };
    }

    private static void PaintW25Gate(Dictionary<int, E.LogicDebugInfo> tiles, Building gate,
        bool ew, bool large, bool openLinks = true, int height = 8)
    {
        int half = large ? 3 : 2;
        int cx = gate.X + half, cy = gate.Y + half;
        int axisBits = ew ? (0x04 | 0x40) : (0x01 | 0x10);
        for (int dx = -half; dx <= half; dx++)
            for (int dy = -half; dy <= half; dy++)
            {
                bool lane = ew ? (large ? Math.Abs(dy) <= 1 : dy == 0) : (large ? Math.Abs(dx) <= 1 : dx == 0);
                tiles[W25Key(cx + dx, cy + dy)] = new E.LogicDebugInfo {
                    structure_layer = gate.Id,
                    path_connection_layer = lane ? 1 : 0,
                    path_linkage_layer = (byte)(lane && openLinks ? axisBits : 0),
                    height_layer = height + 90, default_height_layer = height,
                    wall_gfx_layer = 1, wall_owner_layer = gate.Owner - 1,
                    logic_layer = 0x8000
                };
            }
        int gdx = ew ? 1 : 0, gdy = 1 - gdx;
        int fwd = ew ? 0x04 : 0x10, bck = ew ? 0x40 : 0x01;
        var negT = W25Open(height);
        var posT = W25Open(height);
        if (!openLinks) { negT.path_linkage_layer &= (byte)~fwd; posT.path_linkage_layer &= (byte)~bck; }
        tiles[W25Key(cx - (half + 1) * gdx, cy - (half + 1) * gdy)] = negT;
        tiles[W25Key(cx + (half + 1) * gdx, cy + (half + 1) * gdy)] = posT;
    }

    private static TeamEnclosure CreateW25BoxRing(Building keep, int l, int r, int t, int b,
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
            if (!inGate(x, t) && !TeamEnclosure.NaturalBarrier(read(x, t))) ring.Sites.Add(new TeamEnclosure.Site { X = x, Y = t, Mapper = WallMapper });
            if (!inGate(x, b) && !TeamEnclosure.NaturalBarrier(read(x, b))) ring.Sites.Add(new TeamEnclosure.Site { X = x, Y = b, Mapper = WallMapper });
        }
        for (int y = t + 1; y < b; y++)
        {
            if (!inGate(l, y) && !TeamEnclosure.NaturalBarrier(read(l, y))) ring.Sites.Add(new TeamEnclosure.Site { X = l, Y = y, Mapper = WallMapper });
            if (!inGate(r, y) && !TeamEnclosure.NaturalBarrier(read(r, y))) ring.Sites.Add(new TeamEnclosure.Site { X = r, Y = y, Mapper = WallMapper });
        }
        ring.DeduplicateSites();
        return ring;
    }

    private static Captain CreateW25Captain(string lord, int seatId, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, out Wave25OrderSink sink, IEnumerable<int> allies = null)
    {
        sink = new Wave25OrderSink();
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
        set("raisedDrawbridges", new Dictionary<int, ClosedWorkerGate>());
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
        set("wallRequests", new Dictionary<int, string>());
        set("clearanceSectors", new Dictionary<int, ClearanceSector>());
        set("clearanceParty", new HashSet<uint>());
        set("ownMix", new int[5]);
        set("marketRequests", new int[(int)Enums.Goods.Count]);
        set("pendingTrades", new List<ReplayTrade>());
        set("workforce", new WorkforceBudget());
        set("timberOutput", new WorkforceOutput());
        set("foodOutput", new WorkforceOutput());
        set("observedWorkplaceSlots", new Dictionary<int, int>());
        set("placement", new Random(2501));
        set("readScore", new Func<E.multiplayer_stats_export>(() => default(E.multiplayer_stats_export)));
        set("mapperAvailable", new Func<int, bool>(m => true));
        set("posture", "balanced");
        set("focus", "balanced");
        set("mapMin", 0);
        set("mapMax", 800);
        return cap;
    }

    private static void StandCompleteRing(TeamEnclosure ring, List<Building> buildings,
        Dictionary<int, E.LogicDebugInfo> tiles, ref int nextId, int ownerSeat,
        HashSet<int> omitWallKeys = null, List<Building> outGates = null, List<Building> outTowers = null)
    {
        foreach (var gs in ring.Sites.Where(s => IsStoneGateMapper(s.Mapper)))
        {
            bool large = IsLargeStoneGateMapper(gs.Mapper);
            int half = GateFootprintHalf(gs.Mapper);
            var g = new Building { Id = nextId++, Owner = ownerSeat, Type = large ? 45 : InnerGate, X = gs.X - half, Y = gs.Y - half };
            buildings.Add(g);
            if (outGates != null) outGates.Add(g);
            PaintW25Gate(tiles, g, IsEastWestGateMapper(gs.Mapper), large, true);
        }
        foreach (var ts in ring.Sites.Where(s => CastleTowerMapper(s.Mapper)))
        {
            int span = ts.Mapper == LookoutTowerMapper ? 3 : 6;
            int off = ts.Mapper == LookoutTowerMapper ? 1 : 3;
            var tw = new Building { Id = nextId++, Owner = ownerSeat, Type = TowerStructureForMapper(ts.Mapper), X = ts.X - off, Y = ts.Y - off };
            buildings.Add(tw);
            if (outTowers != null) outTowers.Add(tw);
            PaintW25Rect(tiles, tw.Id, tw.X, tw.Y, span, span, height: 98, pathConn: 0, linkage: 0);
        }
        foreach (var st in ring.Sites.Where(s => s.Mapper == StairMapper))
        {
            int sdx = Math.Sign(st.EndX - st.X), sdy = Math.Sign(st.EndY - st.Y);
            int len = Math.Max(Math.Abs(st.EndX - st.X), Math.Abs(st.EndY - st.Y));
            for (int step = 0; step <= len; step++)
                tiles[W25Key(st.X + step * sdx, st.Y + step * sdy)] = new E.LogicDebugInfo {
                    path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = 40, default_height_layer = 8, wall_gfx_layer = 2, logic_layer = 0x8000
                };
        }
        foreach (var aw in ring.Sites.Where(s => s.Mapper == WallMapper && s.TowerAccess))
            tiles[W25Key(aw.X, aw.Y)] = W25Wall(ownerSeat);
        foreach (var ws in ring.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
        {
            if (omitWallKeys != null && omitWallKeys.Contains(W25Key(ws.X, ws.Y))) continue;
            tiles[W25Key(ws.X, ws.Y)] = W25Wall(ownerSeat);
        }
    }

    private static void MaterializeBuildCurtainStep(Captain cap, Wave25OrderSink sink,
        List<Building> buildings, List<Building> own, Dictionary<int, E.LogicDebugInfo> tiles,
        ref int nextId, int ownerSeat)
    {
        if (cap.drawing != null)
        {
            var d = cap.drawing;
            if (d.Mapper == WallMapper)
                tiles[W25Key(d.X, d.Y)] = W25Wall(ownerSeat);
            else if (d.Mapper == StairMapper)
            {
                int sdx = Math.Sign(d.EndX - d.X), sdy = Math.Sign(d.EndY - d.Y);
                int len = Math.Max(Math.Abs(d.EndX - d.X), Math.Abs(d.EndY - d.Y));
                for (int i = 0; i <= len; i++)
                    tiles[W25Key(d.X + i * sdx, d.Y + i * sdy)] = new E.LogicDebugInfo {
                        path_connection_layer = 1, path_linkage_layer = 255,
                        height_layer = 40, default_height_layer = 8, wall_gfx_layer = 2, logic_layer = 0x8000
                    };
            }
            cap.drawing = null;
            cap.drawPhase = 0;
        }
        foreach (var b in sink.Built)
        {
            int m = b[0], x = b[1], y = b[2];
            if (CastleTowerMapper(m))
            {
                int span = m == LookoutTowerMapper ? 3 : 6;
                int off = m == LookoutTowerMapper ? 1 : 3;
                var tw = new Building { Id = nextId++, Owner = ownerSeat, Type = TowerStructureForMapper(m), X = x - off, Y = y - off };
                buildings.Add(tw); own.Add(tw);
                PaintW25Rect(tiles, tw.Id, tw.X, tw.Y, span, span, height: 98, pathConn: 0, linkage: 0);
            }
            else if (IsStoneGateMapper(m))
            {
                bool large = IsLargeStoneGateMapper(m);
                int half = GateFootprintHalf(m);
                var g = new Building { Id = nextId++, Owner = ownerSeat, Type = large ? 45 : InnerGate, X = x - half, Y = y - half };
                buildings.Add(g); own.Add(g);
                PaintW25Gate(tiles, g, IsEastWestGateMapper(m), large, true);
            }
        }
    }

    // =========================================================================
    // 1. P0: Ring 2 Last-Few-Tile 0-Attempt Stall Elimination
    // =========================================================================
    private static void CheckRing2ZeroAttemptStallElimination()
    {
        // --- 1A: Standing closed Ring 2 gate(s) MUST NOT freeze abutting walls (dist <= 3) at Tries==0 ---
        {
            var tiles = new Dictionary<int, E.LogicDebugInfo>();
            Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W25Key(x, y), out t) ? t : W25Open(); };
            var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
            var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 260 };
            var market = new Building { Id = 3, Owner = 1, Type = Market, X = 268, Y = 262 };
            var barracks = new Building { Id = 4, Owner = 1, Type = StoneBarracks, X = 250, Y = 262 };
            var armoury = new Building { Id = 5, Owner = 1, Type = Armoury, X = 250, Y = 274 };
            PaintW25Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8);
            var buildings = new List<Building> { keep, enemy, market, barracks, armoury };

            var r1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemy, buildings, read, 800);
            var r2 = TeamEnclosure.PlanRing2(new List<Building> { keep }, enemy, buildings, read, r1, new CastlePlanScratch(), 800);
            RequireW25(r1 != null && r2 != null, "1A setup: PlanRing1/PlanRing2 must succeed");

            // 1B-i check right on fresh open-terrain PlanRing2: ZERO Ring 2 C1 walls inside BlocksGateOutlet!
            var outletViolations = r2.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess &&
                r1.BlocksGateOutlet(s.X, s.Y, false)).ToList();
            RequireW25(outletViolations.Count == 0,
                "1B-i: PlanRing2 on open terrain must emit 0 plain walls inside Ring 1 BlocksGateOutlet (found " + outletViolations.Count + ")");

            var r2Gates = r2.Sites.Where(s => IsStoneGateMapper(s.Mapper)).ToList();
            RequireW25(r2Gates.Count >= 2, "1A setup: Ring 2 must have >= 2 gates");
            var abuttingWalls = r2.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess &&
                r2Gates.Any(g => SupportDistance(s.X, s.Y, g.X, g.Y) <= GateFootprintHalf(g.Mapper) + 1)).ToList();
            RequireW25(abuttingWalls.Count >= 2,
                "1A setup: Ring 2 must have >= 2 plain wall tiles abutting planned Ring 2 gates at dist <= half+1 (got " + abuttingWalls.Count + ")");

            int nextId = 100;
            StandCompleteRing(r1, buildings, tiles, ref nextId, 1);
            var standingR2Gates = new List<Building>();
            var omitKeys = new HashSet<int>(abuttingWalls.Select(w => W25Key(w.X, w.Y)));
            StandCompleteRing(r2, buildings, tiles, ref nextId, 1, omitKeys, standingR2Gates);
            var own = buildings.Where(b => b.Owner == 1).ToList();

            Wave25OrderSink sink;
            var cap = CreateW25Captain("The Copper Rider", 1, keep, enemy, read, out sink);
            cap.previousPerimeters.Add(r1);
            cap.shared = r2;
            cap.ringStage = 2;
            cap.peaceActive = false;
            cap.frontierRoster[Crossbowman] = 40; // >= 35 wartime Ring 2 army stability gate (Wave 2.7)
            cap.counts[Market] = 1;
            cap.counts[StoneBarracks] = 1;
            cap.counts[Armoury] = 1;
            cap.RefreshCurtain();

            // Close ALL standing Ring 2 gates defensively during wartime!
            for (int i = 0; i < standingR2Gates.Count; i++)
            {
                var sg = standingR2Gates[i];
                PaintW25Gate(tiles, sg, IsEastWestGateMapper(r2Gates[i].Mapper), IsLargeStoneGateMapper(r2Gates[i].Mapper), false);
                cap.closedWorkerGates[sg.Id] = new ClosedWorkerGate { X = sg.X, Y = sg.Y, LastDanger = 89900 };
            }

            foreach (var aw in abuttingWalls)
            {
                var localW = cap.curtain.First(c => c.Mapper == WallMapper && c.X == aw.X && c.Y == aw.Y);
                RequireW25(!cap.CurtainWallBlockedByUnbuiltGate(localW, buildings, false, new List<Soldier>()),
                    "1A: Standing defensively-closed Ring 2 gate MUST NOT block abutting wall (" + aw.X + "," + aw.Y + ") once Ring 2 is underway");
            }

            E.PlayStateReturnData hud = default(E.PlayStateReturnData);
            hud.gold = 800; hud.total_food = 60; hud.resources[GoodStone] = 60;
            for (int tick = 90000; tick <= 92000; tick += 10)
            {
                hud.game_time = tick;
                sink.Clear();
                if (cap.BuildCurtain(tick, &hud, own, buildings, false))
                    MaterializeBuildCurtainStep(cap, sink, buildings, own, tiles, ref nextId, 1);
                cap.FinalizePerimeterEnclosure(tick, buildings);
                if (cap.enclosed && cap.shared.LayerSealed(buildings, read)) break;
            }
            RequireW25(cap.enclosed && cap.shared.LayerSealed(buildings, read),
                "1A: Ring 2 with standing defensively-closed gates must build all abutting walls and seal 100%");

            // Negative control: truly unbuilt gate (!LayerGatePresent) STILL protects its own aperture!
            var removedGate = standingR2Gates[0];
            buildings.Remove(removedGate);
            own.Remove(removedGate);
            var removedSite = r2Gates[0];
            int half0 = GateFootprintHalf(removedSite.Mapper);
            for (int dx = -half0; dx <= half0; dx++)
                for (int dy = -half0; dy <= half0; dy++)
                    tiles.Remove(W25Key(removedSite.X + dx, removedSite.Y + dy));
            var abutUnbuilt = cap.curtain.First(c => c.Mapper == WallMapper && !c.TowerAccess &&
                SupportDistance(c.X, c.Y, removedSite.X, removedSite.Y) <= half0 + 1);
            RequireW25(cap.CurtainWallBlockedByUnbuiltGate(abutUnbuilt, buildings, false, new List<Soldier>()),
                "1A neg: Truly unbuilt Ring 2 gate (!LayerGatePresent) must still protect its abutting aperture walls");
        }

        // --- 1B-ii & 1B-iii & 1B-iv: Inner-gate outlet multi-site bypass + cliff-blocked fallback outside immediate doorway ---
        {
            var tiles = new Dictionary<int, E.LogicDebugInfo>();
            Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W25Key(x, y), out t) ? t : W25Open(); };
            var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
            var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 260 };
            var market = new Building { Id = 3, Owner = 1, Type = Market, X = 268, Y = 262 };
            var barracks = new Building { Id = 4, Owner = 1, Type = StoneBarracks, X = 250, Y = 262 };
            PaintW25Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8);
            var buildings = new List<Building> { keep, enemy, market, barracks };

            // Box Ring 1: L=244, R=280, T=244, B=280 with East gate (280,262, EW) and West gate (244,262, EW).
            var r1 = CreateW25BoxRing(keep, 244, 280, 244, 280, 280, 262, GateEastWestMapper, 244, 262, GateEastWestMapper, read, 1);
            // Box Ring 2: L=235, R=289, T=230, B=294 — BOTH East (x=289, along=+9) and West (x=235, along=+9) walls
            // sit inside Ring 1's BlocksGateOutlet (along=9 <= 11, across<=4), while Ring 2 gates are on N/S!
            var r2 = CreateW25BoxRing(keep, 235, 289, 230, 294, 262, 230, GateNorthSouthMapper, 262, 294, GateNorthSouthMapper, read, 2);

            int nextId = 200;
            StandCompleteRing(r1, buildings, tiles, ref nextId, 1);
            // Leave East outlet tiles (289, 260..264) and West outlet tiles (235, 260..264) unbuilt.
            var omit = new HashSet<int>();
            for (int y = 260; y <= 264; y++) { omit.Add(W25Key(289, y)); omit.Add(W25Key(235, y)); }
            StandCompleteRing(r2, buildings, tiles, ref nextId, 1, omit);
            var own = buildings.Where(b => b.Owner == 1).ToList();

            Wave25OrderSink sink;
            var cap = CreateW25Captain("The Bellfounder", 1, keep, enemy, read, out sink);
            cap.previousPerimeters.Add(r1);
            cap.shared = r2;
            cap.ringStage = 2;
            cap.peaceActive = false;
            cap.frontierRoster[Crossbowman] = 40; // >= 35 wartime Ring 2 army stability gate (Wave 2.7)
            cap.counts[Market] = 1;
            cap.counts[StoneBarracks] = 1;
            cap.RefreshCurtain();

            // 1B-ii: BypassCurtain on East outlet (289,262) MUST succeed even while West outlet (235,260..264) still exists!
            RequireW25(cap.BypassCurtain(289, 262, buildings),
                "1B-ii: BypassCurtain on Gate 1 inner-outlet wall must NOT mutually deadlock on Gate 2's pre-existing outlet blockers");
            cap.RefreshCurtain();
            RequireW25(!cap.shared.Sites.Any(s => s.Mapper == WallMapper && s.X == 289 && s.Y == 262),
                "1B-ii: East inner-outlet wall (289,262) must be rerouted cleanly outside BlocksGateOutlet");

            // Now seal the East detour walls, and block ALL tiles west of x=235 (x=220..234, y=250..274) with lake water
            // so West outlet tiles (235,260..264) CANNOT detour outside along=11 — Crater Lake (645,421..423) scenario!
            foreach (var ws in cap.shared.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess && s.X >= 285))
                tiles[W25Key(ws.X, ws.Y)] = W25Wall(1);
            for (int x = 220; x <= 234; x++)
                for (int y = 250; y <= 274; y++)
                    tiles[W25Key(x, y)] = W25Water();
            cap.RefreshCurtain();

            RequireW25(r1.BlocksGateOutlet(235, 262, false) && !r1.BlocksImmediateGateDoorway(235, 262, false),
                "1B-iii setup: (235,262) must be inside BlocksGateOutlet (along=9) but outside BlocksImmediateGateDoorway (|along|<=5)");

            E.PlayStateReturnData hud = default(E.PlayStateReturnData);
            hud.gold = 800; hud.total_food = 60; hud.resources[GoodStone] = 60;
            cap.nextBypass = 0;
            for (int tick = 95000; tick <= 98000; tick += 10)
            {
                hud.game_time = tick;
                sink.Clear();
                if (cap.BuildCurtain(tick, &hud, own, buildings, false))
                    MaterializeBuildCurtainStep(cap, sink, buildings, own, tiles, ref nextId, 1);
                cap.FinalizePerimeterEnclosure(tick, buildings);
                if (cap.enclosed && cap.shared.LayerSealed(buildings, read)) break;
            }
            RequireW25(cap.enclosed && cap.shared.LayerSealed(buildings, read),
                "1B-iii: Unbypassable Ring 2 wall outside immediate inner doorway (along=9) must fall through to build and seal 100%");

            // 1B-iv negative control: tile inside BlocksImmediateGateDoorway (along=3, across=0) MUST NOT wall shut inner gate!
            RequireW25(r1.BlocksImmediateGateDoorway(283, 262, false),
                "1B-iv: (283,262) at along=+3 directly outside East inner gate (280,262) must hit BlocksImmediateGateDoorway");
            var throatSite = new TeamEnclosure.Site { X = 283, Y = 262, Mapper = WallMapper };
            r2.Sites.Add(throatSite);
            for (int x = 282; x <= 296; x++)
                for (int y = 254; y <= 270; y++)
                    if (x != 283 || y != 262) tiles[W25Key(x, y)] = W25Water();
            cap.enclosed = false;
            cap.RefreshCurtain();
            var localThroat = cap.curtain.First(c => c.Mapper == WallMapper && c.X == 283 && c.Y == 262);
            localThroat.OutletBypassAttempts = 5;
            cap.nextBypass = 0;
            cap.nextCurtainBuild = 0;
            sink.Clear();
            bool builtThroat = cap.BuildCurtain(99000, &hud, own, buildings, false);
            RequireW25(!builtThroat && localThroat.Tries == 0,
                "1B-iv neg: Wall tile inside BlocksImmediateGateDoorway (along=3) must NOT wall shut the inner gate doorway");
        }

        // --- 1C: Unaffordable SquareTower (stone=28 < 35) on final <=12 Ring 2 gap & sloped tower footprint ---
        {
            var tiles = new Dictionary<int, E.LogicDebugInfo>();
            Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W25Key(x, y), out t) ? t : W25Open(); };
            var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
            var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 260 };
            var market = new Building { Id = 3, Owner = 1, Type = Market, X = 268, Y = 262 };
            var barracks = new Building { Id = 4, Owner = 1, Type = StoneBarracks, X = 250, Y = 262 };
            var armoury = new Building { Id = 5, Owner = 1, Type = Armoury, X = 250, Y = 274 };
            PaintW25Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8);
            var buildings = new List<Building> { keep, enemy, market, barracks, armoury };

            var r1 = CreateW25BoxRing(keep, 244, 280, 244, 280, 280, 262, GateEastWestMapper, 244, 262, GateEastWestMapper, read, 1);
            var r2 = CreateW25BoxRing(keep, 230, 294, 230, 294, 262, 230, GateNorthSouthMapper, 262, 294, GateNorthSouthMapper, read, 2);
            var sqSite = new TeamEnclosure.Site { X = 294, Y = 248, Mapper = SquareTowerMapper };
            r2.Sites.Add(sqSite);

            int nextId = 300;
            StandCompleteRing(r1, buildings, tiles, ref nextId, 1);
            // Stand all Ring 2 gates & walls EXCEPT 2 walls inside SquareTower + 2 walls outside!
            var towerWalls = r2.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess &&
                InTowerFootprint(s.X, s.Y, sqSite.X, sqSite.Y, SquareTowerMapper)).ToList();
            var outsideWalls = r2.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess &&
                !InTowerFootprint(s.X, s.Y, sqSite.X, sqSite.Y, SquareTowerMapper)).Take(2).ToList();
            var omit = new HashSet<int>(towerWalls.Concat(outsideWalls).Select(w => W25Key(w.X, w.Y)));
            // Stand Ring 2 gates only (leave sqSite unbuilt)
            foreach (var gs in r2.Sites.Where(s => IsStoneGateMapper(s.Mapper)))
            {
                var g = new Building { Id = nextId++, Owner = 1, Type = InnerGate, X = gs.X - 2, Y = gs.Y - 2 };
                buildings.Add(g);
                PaintW25Gate(tiles, g, IsEastWestGateMapper(gs.Mapper), false, true);
            }
            foreach (var ws in r2.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
                if (!omit.Contains(W25Key(ws.X, ws.Y))) tiles[W25Key(ws.X, ws.Y)] = W25Wall(1);
            var own = buildings.Where(b => b.Owner == 1).ToList();

            Wave25OrderSink sink;
            var cap = CreateW25Captain("The Copper Rider", 1, keep, enemy, read, out sink);
            cap.previousPerimeters.Add(r1);
            cap.shared = r2;
            cap.ringStage = 2;
            cap.peaceActive = true; // Peacetime Ring 2: tests 28 stone (< 35 SquareTower) release without wartime 30-stone reserve (Wave 2.7)
            cap.counts[Market] = 1; cap.counts[StoneBarracks] = 1; cap.counts[Armoury] = 1;
            cap.RefreshCurtain();

            E.PlayStateReturnData hud = default(E.PlayStateReturnData);
            hud.gold = 900; hud.total_food = 60; hud.resources[GoodStone] = 28; // < 35 SquareTower!
            var reservedAt28 = cap.ActiveReservedUnbuiltTowers(90000, &hud, own, buildings, new List<Soldier>(),
                false, false, false, true, 0, read);
            RequireW25(reservedAt28.Count == 0,
                "1C: Unaffordable SquareTower (stone=28 < 35) on final <=12 Ring 2 gap must NOT be reserved");

            // Sloped tile inside tower footprint must make IsTowerFootprintClearToBuild return false even with 80 stone!
            tiles[W25Key(sqSite.X - 1, sqSite.Y - 1)] = W25Slope();
            var localSq = cap.curtain.First(c => c.Mapper == SquareTowerMapper && c.X == sqSite.X && c.Y == sqSite.Y);
            RequireW25(!cap.IsTowerFootprintClearToBuild(localSq, read, buildings),
                "1C: Tower footprint containing an unbuildable slope tile must fail IsTowerFootprintClearToBuild");
            tiles.Remove(W25Key(sqSite.X - 1, sqSite.Y - 1));

            for (int tick = 90000; tick <= 92000; tick += 10)
            {
                hud.game_time = tick;
                sink.Clear();
                if (cap.BuildCurtain(tick, &hud, own, buildings, false))
                    MaterializeBuildCurtainStep(cap, sink, buildings, own, tiles, ref nextId, 1);
                cap.FinalizePerimeterEnclosure(tick, buildings);
                if (cap.enclosed && cap.shared.LayerSealed(buildings, read)) break;
            }
            RequireW25(cap.enclosed && cap.shared.LayerSealed(buildings, read),
                "1C: Ring 2 with 28 stone (< 35 SquareTower) must release unaffordable tower and seal 100%");
        }

        // --- 1D: Foreign standing wall bypass + redundant 1-tile spur prune + failed redundant 2nd Ring 2 gate demotion ---
        {
            var tiles = new Dictionary<int, E.LogicDebugInfo>();
            Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W25Key(x, y), out t) ? t : W25Open(); };
            var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
            var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 260 };
            var market = new Building { Id = 3, Owner = 1, Type = Market, X = 268, Y = 262 };
            var barracks = new Building { Id = 4, Owner = 1, Type = StoneBarracks, X = 250, Y = 262 };
            PaintW25Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8);
            var buildings = new List<Building> { keep, enemy, market, barracks };

            var r1 = CreateW25BoxRing(keep, 244, 280, 244, 280, 280, 262, GateEastWestMapper, 244, 262, GateEastWestMapper, read, 1);
            var r2 = CreateW25BoxRing(keep, 230, 294, 230, 294, 262, 230, GateNorthSouthMapper, 262, 294, GateNorthSouthMapper, read, 2);
            // Add a redundant 1-tile exterior spur off corner (295, 294) that is unbuildable rubble.
            r2.Sites.Add(new TeamEnclosure.Site { X = 295, Y = 294, Mapper = WallMapper });
            tiles[W25Key(295, 294)] = W25Rubble(888);

            int nextId = 400;
            StandCompleteRing(r1, buildings, tiles, ref nextId, 1);
            // Stand Ring 2 Gate #1 (North 262,230), leave Gate #2 (South 262,294) unbuilt on rubble (struct 777),
            // and place a foreign (seat 2) standing wall at (294, 250)!
            var g1Site = r2.Sites.First(s => IsStoneGateMapper(s.Mapper) && s.Y == 230);
            var g2Site = r2.Sites.First(s => IsStoneGateMapper(s.Mapper) && s.Y == 294);
            var g1 = new Building { Id = nextId++, Owner = 1, Type = InnerGate, X = g1Site.X - 2, Y = g1Site.Y - 2 };
            buildings.Add(g1);
            PaintW25Gate(tiles, g1, false, false, true);
            tiles[W25Key(g2Site.X, g2Site.Y)] = W25Rubble(777);
            tiles[W25Key(294, 250)] = W25Wall(2); // Foreign standing wall!
            foreach (var ws in r2.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
            {
                if (ws.X == 295 && ws.Y == 294) continue;
                if (ws.X == 294 && ws.Y == 250) continue;
                if (SupportDistance(ws.X, ws.Y, g2Site.X, g2Site.Y) <= 3) continue; // abutting failed Gate #2!
                tiles[W25Key(ws.X, ws.Y)] = W25Wall(1);
            }
            var own = buildings.Where(b => b.Owner == 1).ToList();

            Wave25OrderSink sink;
            var cap = CreateW25Captain("The Copper Rider", 1, keep, enemy, read, out sink);
            cap.previousPerimeters.Add(r1);
            cap.shared = r2;
            cap.ringStage = 2;
            cap.peaceActive = false;
            cap.frontierRoster[Crossbowman] = 40; // >= 35 wartime Ring 2 army stability gate (Wave 2.7)
            cap.counts[Market] = 1; cap.counts[StoneBarracks] = 1;
            cap.RefreshCurtain();
            var localG2 = cap.curtain.First(c => IsStoneGateMapper(c.Mapper) && c.X == g2Site.X && c.Y == g2Site.Y);
            localG2.Tries = 6; localG2.Next = 999999;

            // Prune redundant 1-tile unbuildable spur cleanly while preserving PhysicalContour!
            RequireW25(cap.BypassCurtain(295, 294, buildings),
                "1D: ContourBypass must prune redundant 1-tile unbuildable spur when PhysicalContour remains sealed");
            cap.RefreshCurtain();
            RequireW25(!cap.shared.Sites.Any(s => s.X == 295 && s.Y == 294),
                "1D: Redundant spur (295,294) must be removed from Sites");

            // Now run BuildCurtain: foreign wall (294,250) must bypass, abutting walls near failed Gate #2 must build,
            // and failed/rubble redundant Gate #2 must demote to plain walls & bypass rubble so Ring 2 seals 100%!
            E.PlayStateReturnData hud = default(E.PlayStateReturnData);
            hud.gold = 900; hud.total_food = 60; hud.resources[GoodStone] = 70;
            cap.nextBypass = 0;
            for (int tick = 90000; tick <= 94000; tick += 10)
            {
                hud.game_time = tick;
                sink.Clear();
                if (cap.BuildCurtain(tick, &hud, own, buildings, false))
                    MaterializeBuildCurtainStep(cap, sink, buildings, own, tiles, ref nextId, 1);
                cap.FinalizePerimeterEnclosure(tick, buildings);
                if (cap.enclosed && cap.shared.LayerSealed(buildings, read)) break;
            }
            RequireW25(cap.enclosed && cap.shared.LayerSealed(buildings, read),
                "1D: Ring 2 with foreign wall + redundant rubble/failed 2nd gate must bypass, demote failed gate, and seal 100%");
        }
    }

    // =========================================================================
    // 2. P1: Bow Ridge Liquidity (food<=30 floor, surplus wood sale, wartime tax)
    // =========================================================================
    private static void CheckBowRidgeFoodLiquidityWoodSaleAndTax()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W25Key(x, y), out t) ? t : W25Open(); };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 200 };
        PaintW25Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8);

        Wave25OrderSink sink;
        var cap = CreateW25Captain("The Bellfounder", 1, keep, enemy, read, out sink);
        cap.SetPeaceMinutes(15);
        cap.peaceActive = false;
        cap.counts[Market] = 1;
        cap.counts[Granary] = 1;
        cap.counts[Stockpile] = 4;
        cap.counts[StoneBarracks] = 1;
        cap.counts[MercenaryPost] = 1;
        cap.counts[BedouinStockade] = 1;
        cap.counts[Armoury] = 1;
        cap.firstRegularHireObserved = true;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Orchard, 0, 1, 1);
        cap.timberOutput.Observe(38000, 100, true);
        cap.timberOutput.Observe(39000, 120, true);
        cap.foodOutput.Observe(38000, 80, true);
        cap.foodOutput.Observe(39000, 90, true);

        E.PlayStateReturnData hud = default(E.PlayStateReturnData);
        hud.game_time = 40000;
        hud.population = 40;
        hud.housing_cap = 48;
        hud.popularity = 100;
        hud.peasants_available_for_troops = 14;
        hud.resources[GoodCrossbows] = 10;
        hud.resources[GoodLeatherArmour] = 10;
        hud.resources[GoodBows] = 10;
        hud.trade_buy_costs[GoodBread] = 40;
        hud.trade_buy_costs[GoodStone] = 70;
        hud.trade_buy_costs[GoodWood] = 20;
        hud.trade_sell_amounts[GoodWood] = 5;

        // --- 2A: WartimeBreadEmergencyFoodAtOrBelow raised from 20 -> 30 (Bow Ridge food=21..24 gold drain!) ---
        RequireW25(WartimeBreadEmergencyCashFloor(true, false, true, 30, 40) == 55,
            "2A: WartimeBreadEmergencyCashFloor must arm >= 55g at food == 30");
        RequireW25(WartimeBreadEmergencyCashFloor(true, false, true, 24, 40) == 55,
            "2A: WartimeBreadEmergencyCashFloor must arm >= 55g at Bow Ridge food == 24");
        RequireW25(WartimeBreadEmergencyCashFloor(true, false, true, 31, 40) == 0,
            "2A: WartimeBreadEmergencyCashFloor must stay 0 on healthy food == 31 (policy=off parity)");

        hud.total_food = 24;
        hud.gold = 70; // 70 - 20 = 50 < 55 -> 20g Crossbowman MUST be blocked at food=24!
        cap.nextFrontierHire = 0;
        sink.Clear();
        RequireW25(!cap.RecruitFrontierUnit(40000, &hud, Enums.eChimps.CHIMP_TYPE_XBOWMAN, false) && sink.Recruited.Count == 0,
            "2A: Bow Ridge food=24, gold=70 must protect >= 55g Bread floor ahead of 20g Crossbowman hire");

        // Healthy food=31 preserves exact legacy policy=off reserve & hire!
        cap.frontierRoster[Crossbowman] = 4;
        cap.frontierRoster[Pikeman] = 2;
        hud.total_food = 31;
        hud.gold = 60;
        hud.resources[GoodCrossbows] = 0;
        cap.SetFrontierRecruitPolicyWeights(null);
        RequireW25(cap.FrontierRecruitReserve(&hud, 6, 12, 2) == 35,
            "2A: policy=off healthy food=31 reserve must remain exact legacy 35g");
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(40100, &hud);
        RequireW25(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARCHER,
            "2A: policy=off healthy food=31, gold=60 must preserve baseline Archer hire");

        // --- 2B: Surplus wood sale when Market stands, food<=25, gold<60, wood>45 (keeping >= 35 wood) ---
        RequireW25(ShouldEmergencySellWoodForFood(true, true, 0, 31, 227, 5),
            "2B: Bow Ridge food=0, gold=31, wood=227 must trigger surplus wood sale");
        RequireW25(ShouldEmergencySellWoodForFood(true, true, 25, 59, 46, 5),
            "2B: Boundary food=25, gold=59, wood=46 (46-5=41 >= 35) must trigger surplus wood sale");
        RequireW25(!ShouldEmergencySellWoodForFood(true, true, 25, 59, 45, 5),
            "2B neg: wood=45 (<= 45) must NOT trigger emergency wood sale");
        RequireW25(!ShouldEmergencySellWoodForFood(true, true, 25, 59, 46, 12),
            "2B neg: wood=46 with batch=12 (46-12=34 < 35) must keep >= 35 wood");
        RequireW25(!ShouldEmergencySellWoodForFood(true, true, 25, 60, 200, 5),
            "2B neg: gold=60 (>= 60) must NOT trigger emergency wood sale");
        RequireW25(!ShouldEmergencySellWoodForFood(true, true, 26, 30, 200, 5),
            "2B neg: food=26 (> 25) must NOT trigger emergency wood sale");
        RequireW25(!ShouldEmergencySellWoodForFood(true, false, 0, 20, 200, 5),
            "2B neg: missing Market must NOT trigger emergency wood sale");

        // Live ExportFrontierSurplus integration test at Bow Ridge 45k-58k state (food=0, gold=31, wood=227):
        hud.total_food = 0;
        hud.gold = 31;
        hud.resources[GoodWood] = 120; // < FrontierWoodReserve(200), > 45!
        sink.Clear();
        cap.ExportFrontierSurplus(&hud, -1, false);
        RequireW25(sink.Sold.Contains(Enums.Goods.STORED_WOOD_PLANKS),
            "2B: ExportFrontierSurplus must sell surplus wood at food=0, gold=31, wood=120 (< 200 normal reserve)");

        // Negative live control: wood=45 must NOT sell wood!
        hud.resources[GoodWood] = 45;
        sink.Clear();
        cap.ExportFrontierSurplus(&hud, -1, false);
        RequireW25(!sink.Sold.Contains(Enums.Goods.STORED_WOOD_PLANKS),
            "2B neg: ExportFrontierSurplus must keep wood untouched at wood=45");

        // --- 2C: Modest wartime liquidity tax when popularity >= 95 && gold < 100 && !peaceActive ---
        RequireW25(WartimeLiquidityTaxFloor(true, false, 100, 20, 0, 3) == 4,
            "2C: From taxRate=3 at pop=100, gold=20, food=0, wartime liquidity tax must step to 4 (-2)");
        RequireW25(WartimeLiquidityTaxFloor(true, false, 100, 20, 0, 4) == 5,
            "2C: From taxRate=4 at pop=100, gold=20, food=0, wartime liquidity tax must step to 5 (-4)");
        RequireW25(WartimeLiquidityTaxFloor(true, false, 95, 80, 40, 3) == 4,
            "2C: At pop=95, gold=80, food=40, wartime liquidity tax must apply modest 4 (-2)");
        RequireW25(WartimeLiquidityTaxFloor(true, true, 100, 20, 0, 3) == 0,
            "2C neg: PeaceActive must NOT apply wartime liquidity tax");
        RequireW25(WartimeLiquidityTaxFloor(true, false, 94, 20, 0, 3) == 0,
            "2C neg: popularity=94 (< 95) must NOT apply wartime liquidity tax");
        RequireW25(WartimeLiquidityTaxFloor(true, false, 100, 100, 0, 3) == 0,
            "2C neg: gold=100 (>= 100) must NOT apply wartime liquidity tax");

        // Live SetFrontierTax integration: food=0 drives non-tax happiness negative so raw FrontierTax == 3,
        // yet popularity == 100 && gold == 20 && !peaceActive MUST step proposedTax to 4 (not stay stuck at 3)!
        hud.popularity = 100;
        hud.gold = 20;
        hud.total_food = 0;
        hud.tax_rate = 3;
        hud.tax_popularity = 25; // +1 (taxRate=3)
        hud.upcoming_total_popularity = -100; // nonTax25 = -125 -> raw FrontierTax returns 3!
        cap.nextTax = 0;
        cap.drawing = null;
        sink.Clear();
        cap.SetFrontierTax(46000, &hud);
        RequireW25(sink.AppModes.Any(m => m[1] == (int)Enums.InBuildingModes.INSIDE_KEEP) && cap.proposedTax == 4,
            "2C: SetFrontierTax at pop=100, gold=20, food=0, taxRate=3 must open Keep and step proposedTax to 4 (got " + cap.proposedTax + ")");

        // Step from tax_rate=4 -> proposedTax=5 (-4)
        hud.tax_rate = 4;
        cap.nextTax = 0;
        sink.Clear();
        cap.SetFrontierTax(47500, &hud);
        RequireW25(sink.AppModes.Any(m => m[1] == (int)Enums.InBuildingModes.INSIDE_KEEP) && cap.proposedTax == 5,
            "2C: SetFrontierTax at pop=100, gold=20, food=0, taxRate=4 must step proposedTax to 5 (got " + cap.proposedTax + ")");

        // Negative live control: at popularity=94 (< 95), SetFrontierTax stays at 3 (does not open Keep to raise tax).
        hud.popularity = 94;
        hud.tax_rate = 3;
        cap.nextTax = 0;
        cap.proposedTax = 3;
        sink.Clear();
        cap.SetFrontierTax(49000, &hud);
        RequireW25(sink.AppModes.Count == 0 && cap.proposedTax == 3,
            "2C neg: SetFrontierTax at pop=94 must leave taxRate=3 unchanged");
    }

    // =========================================================================
    // 3. P1: Rear-Protected 10x10 Exterior Fallback & 2v2 Shared-Union Throttle
    // =========================================================================
    private static void CheckRearSafeStockadeFallbackAnd2v2UnionThrottle()
    {
        // --- 3A: Rear-protected 10x10 exterior fallback scoring (BedouinStockade, StoneBarracks, MercenaryPost) ---
        {
            var tiles = new Dictionary<int, E.LogicDebugInfo>();
            var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
            var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 200 }; // Enemy is due EAST (+X)!
            var gateE = new Building { Id = 20, Owner = 1, Type = InnerGate, X = 222, Y = 198 };
            var gateW = new Building { Id = 21, Owner = 1, Type = InnerGate, X = 176, Y = 198 };
            var buildings = new List<Building> { keep, enemy, gateE, gateW };
            PaintW25Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8);
            PaintW25Gate(tiles, gateE, true, false, true);
            PaintW25Gate(tiles, gateW, true, false, true);

            // Make ALL exterior tiles sloped EXCEPT:
            //   1. Closer ENEMY-FACING FRONT pad (East, x=228..241, y=208..221 -> cursor ~(230,210), dist ~32, Tier 2!)
            //      placed cleanly south of East Gate (224,200) outlet y=196..204 so it is 100% natively buildable!
            //   2. Farther REAR pad behind Ring 1 (West, x=150..163, y=208..221 -> cursor ~(152,210), dist ~48, Tier 0!)
            // Keep interior Ring 1 [178..224] sloped (except keep & gate approaches) so LayerPlacement uses exterior fallback!
            Func<int, int, E.LogicDebugInfo> read = (x, y) => {
                E.LogicDebugInfo t;
                if (tiles.TryGetValue(W25Key(x, y), out t)) return t;
                // Flat walkable roads from keep through both East and West gates to both candidate pads
                if (y >= 199 && y <= 203 && x >= 150 && x <= 245) return W25Open();
                if (x >= 236 && x <= 238 && y >= 200 && y <= 212) return W25Open();
                if (x >= 160 && x <= 162 && y >= 200 && y <= 212) return W25Open();
                // Front (enemy-facing East) 14x14 flat pad — CLOSER to keep (dist ~32), 100% buildable!
                if (x >= 228 && x <= 241 && y >= 208 && y <= 221) return W25Open();
                // Rear (protected West behind Ring 1) 14x14 flat pad — FARTHER from keep (dist ~48)!
                if (x >= 150 && x <= 163 && y >= 208 && y <= 221) return W25Open();
                return W25Slope();
            };
            var ring1 = CreateW25BoxRing(keep, 178, 224, 178, 224, 224, 200, GateEastWestMapper, 178, 200, GateEastWestMapper, read, 1);
            foreach (var w in ring1.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
                tiles[W25Key(w.X, w.Y)] = W25Wall(1);

            Wave25OrderSink sink;
            var cap = CreateW25Captain("The Copper Rider", 1, keep, enemy, read, out sink);
            cap.shared = ring1;
            cap.ringStage = 1;
            cap.layerPlacementTick = 2000;

            foreach (string svc in new[] { "stockade", "barracks", "post" })
            {
                var plan = new Plan(svc, 1, 22);
                int px = keep.X, py = keep.Y;
                RequireW25(cap.LayerPlacement(plan, buildings, ref px, ref py, null, null, false),
                    "3A: Exterior fallback must find a valid 10x10 pad for " + svc);
                RequireW25(px < keep.X,
                    "3A: " + svc + " exterior fallback must prefer REAR pad behind keep/Ring 1 (x < " + keep.X + ") over closer enemy-facing front pad (got " + px + "," + py + ")");
                RequireW25(ExteriorBarracksRearTier(px, py, keep.X, keep.Y, enemy.X, enemy.Y) == 0,
                    "3A: Selected " + svc + " pad (" + px + "," + py + ") must be in Tier 0 rear hemisphere");
                RequireW25(FourQuadBarracksFootprintValid(plan.Type, px, py, read),
                    "3A: Selected " + svc + " pad (" + px + "," + py + ") must satisfy exact 10x10 footprint");
            }

            // Priority 3 valley rear preference: block both d<=68 pads, place a closer FRONT valley at x=272..285 (dist ~74)
            // and a farther REAR valley at x=106..120 (dist ~90) -> must pick REAR valley!
            Func<int, int, E.LogicDebugInfo> valleyRead = (x, y) => {
                E.LogicDebugInfo t;
                if (tiles.TryGetValue(W25Key(x, y), out t)) return t;
                if (y >= 199 && y <= 203 && x >= 106 && x <= 286) return W25Open();
                if (x >= 272 && x <= 285 && y >= 194 && y <= 207) return W25Open(); // closer front valley!
                if (x >= 106 && x <= 120 && y >= 194 && y <= 207) return W25Open(); // farther rear valley!
                return W25Slope();
            };
            Wave25OrderSink vSink;
            var vCap = CreateW25Captain("The Copper Rider", 1, keep, enemy, valleyRead, out vSink);
            vCap.shared = ring1;
            vCap.ringStage = 1;
            vCap.layerPlacementTick = 2000;
            int vx = keep.X, vy = keep.Y;
            RequireW25(vCap.LayerPlacement(new Plan("stockade", 1, 22), buildings, ref vx, ref vy, null, null, false),
                "3A valley: BedouinStockade valley fallback must find a valid pad");
            RequireW25(vx < keep.X,
                "3A valley: BedouinStockade valley fallback must pick REAR valley (x < " + keep.X + ") over closer front valley (got " + vx + "," + vy + ")");

            // Fallback resilience: when ONLY the enemy-facing front pad is flat (rear & flank completely blocked),
            // LayerPlacement must still place cleanly on the front pad instead of refusing!
            Func<int, int, E.LogicDebugInfo> frontOnlyRead = (x, y) => {
                E.LogicDebugInfo t;
                if (tiles.TryGetValue(W25Key(x, y), out t)) return t;
                if (y >= 199 && y <= 203 && x >= 178 && x <= 245) return W25Open();
                if (x >= 236 && x <= 238 && y >= 200 && y <= 212) return W25Open();
                if (x >= 228 && x <= 241 && y >= 208 && y <= 221) return W25Open(); // ONLY front pad exists!
                return W25Slope();
            };
            Wave25OrderSink fSink;
            var fCap = CreateW25Captain("The Copper Rider", 1, keep, enemy, frontOnlyRead, out fSink);
            fCap.shared = ring1;
            fCap.ringStage = 1;
            fCap.layerPlacementTick = 2000;
            int fx = keep.X, fy = keep.Y;
            RequireW25(fCap.LayerPlacement(new Plan("stockade", 1, 22), buildings, ref fx, ref fy, null, null, false),
                "3A front-only: BedouinStockade must still fall back to Tier 2 front pad when zero rear/flank pads exist");
            RequireW25(fx > keep.X,
                "3A front-only: Expected front fallback pad (x > " + keep.X + "), got " + fx + "," + fy);
        }

        // --- 3B: 2v2 Shared-Union wartime under-garrisoned throttle (Castle.cs & TradeFrontierStone) ---
        {
            // Pure predicate truth table
            RequireW25(SharedUnionWallThrottledForDefense(true, false, true, 2, false, 18, 0, 0, 0),
                "3B: Wartime Shared Union Ring 2 with ownArmy=18 (<25) must be throttled");
            RequireW25(SharedUnionWallThrottledForDefense(true, false, true, 2, false, 30, 2, 0, 0),
                "3B: Wartime Shared Union Ring 2 with active closeWorkforceThreat=2 must be throttled");
            RequireW25(SharedUnionWallThrottledForDefense(true, false, true, 2, false, 30, 0, 5, 0),
                "3B: Wartime Shared Union Ring 2 with frontierThreat=5 must be throttled");
            RequireW25(SharedUnionWallThrottledForDefense(true, false, true, 2, false, 30, 0, 0, 1),
                "3B: Wartime Shared Union Ring 2 with castleIncomingCount=1 must be throttled");
            RequireW25(!SharedUnionWallThrottledForDefense(true, false, true, 2, false, 25, 0, 0, 0),
                "3B: Wartime Shared Union Ring 2 with ownArmy=25 (>=25) and 0 threat must NOT be throttled");
            RequireW25(!SharedUnionWallThrottledForDefense(true, false, true, 2, true, 10, 5, 8, 4),
                "3B neg: Observed breach repair must NEVER be throttled");
            RequireW25(!SharedUnionWallThrottledForDefense(true, true, true, 2, false, 0, 0, 0, 0),
                "3B neg: Peacetime Shared Union Ring 2 must NEVER be throttled");
            RequireW25(!SharedUnionWallThrottledForDefense(true, false, false, 2, false, 10, 3, 5, 2),
                "3B neg: Solo Ring 2 (!IsAlliedUnion) must NEVER be throttled");

            // End-to-end 2v2 PlanAlliedUnionRing2 BuildCurtain + TradeFrontierStone check!
            var tiles = new Dictionary<int, E.LogicDebugInfo>();
            Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W25Key(x, y), out t) ? t : W25Open(); };
            var keep1 = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
            var keep2 = new Building { Id = 2, Owner = 2, Type = 41, X = 314, Y = 260 };
            var enemyKeep = new Building { Id = 3, Owner = 3, Type = 41, X = 600, Y = 260 };
            var market2 = new Building { Id = 10, Owner = 2, Type = Market, X = 322, Y = 262 };
            var barracks2 = new Building { Id = 11, Owner = 2, Type = StoneBarracks, X = 304, Y = 262 };
            var armoury2 = new Building { Id = 12, Owner = 2, Type = Armoury, X = 304, Y = 274 };
            PaintW25Rect(tiles, keep1.Id, keep1.X, keep1.Y, 8, 8);
            PaintW25Rect(tiles, keep2.Id, keep2.X, keep2.Y, 8, 8);
            var buildings = new List<Building> { keep1, keep2, enemyKeep, market2, barracks2, armoury2 };

            var r1Seat1 = TeamEnclosure.PlanRing1(new List<Building> { keep1 }, enemyKeep, buildings, read, 800);
            var r1Seat2 = TeamEnclosure.PlanRing1(new List<Building> { keep2 }, enemyKeep, buildings, read, 800);
            RequireW25(r1Seat1 != null && r1Seat2 != null, "3B setup: Both allies' PlanRing1 must succeed");
            int nextId = 500;
            StandCompleteRing(r1Seat1, buildings, tiles, ref nextId, 1);
            StandCompleteRing(r1Seat2, buildings, tiles, ref nextId, 2);

            var unionR2 = TeamEnclosure.PlanAlliedUnionRing2(new List<Building> { keep1, keep2 }, enemyKeep, buildings, read,
                new[] { r1Seat1, r1Seat2 }, new CastlePlanScratch(), 800);
            RequireW25(unionR2 != null && unionR2.IsAlliedUnion && unionR2.PlanStage == 2,
                "3B setup: PlanAlliedUnionRing2 must succeed");

            // Stand union gates & towers so union walls are ready to build immediately when unthrottled.
            foreach (var gs in unionR2.Sites.Where(s => IsStoneGateMapper(s.Mapper)))
            {
                bool large = IsLargeStoneGateMapper(gs.Mapper);
                int half = GateFootprintHalf(gs.Mapper);
                var g = new Building { Id = nextId++, Owner = 2, Type = large ? 45 : InnerGate, X = gs.X - half, Y = gs.Y - half };
                buildings.Add(g);
                PaintW25Gate(tiles, g, IsEastWestGateMapper(gs.Mapper), large, true);
            }
            var own2 = buildings.Where(b => b.Owner == 2).ToList();

            Wave25OrderSink sink2;
            var cap2 = CreateW25Captain("The Copper Rider", 2, keep2, enemyKeep, read, out sink2, new[] { 1 });
            cap2.previousPerimeters.Add(r1Seat2);
            cap2.shared = unionR2;
            cap2.ringStage = 2;
            cap2.peaceActive = false;
            cap2.counts[Market] = 1; cap2.counts[StoneBarracks] = 1; cap2.counts[Armoury] = 1; cap2.counts[Stockpile] = 4;
            cap2.lastSurveyOwn = own2;
            cap2.lastSurveyBuildings = buildings;
            cap2.RefreshCurtain();

            E.PlayStateReturnData hud = default(E.PlayStateReturnData);
            hud.game_time = 60000;
            hud.gold = 2000;
            hud.total_food = 80;
            hud.popularity = 80;
            hud.population = 48;
            hud.resources[GoodStone] = 60;
            hud.trade_buy_costs[GoodStone] = 70;

            // 1) Under-garrisoned Seat 2 (ownArmy = 18 < 25): BuildCurtain throttles non-repair union walls AND TradeFrontierStone refuses stone buy!
            cap2.frontierRoster[Crossbowman] = 12;
            cap2.frontierRoster[Pikeman] = 6;
            cap2.closeWorkforceThreat = 0; cap2.frontierThreat = 0; cap2.castleIncomingCount = 0;
            cap2.nextCurtainBuild = 0;
            sink2.Clear();
            RequireW25(!cap2.BuildCurtain(60000, &hud, own2, buildings, false) && sink2.Built.Count == 0 && sink2.StartedMappers.Count == 0,
                "3B: Under-garrisoned Seat 2 (ownArmy=18 < 25) must throttle wartime Shared Union Ring 2 curtain building");

            hud.resources[GoodStone] = 10;
            cap2.nextStoneTrade = 0;
            sink2.Clear();
            RequireW25(!cap2.TradeFrontierStone(60000, &hud) && !sink2.Bought.Contains(Enums.Goods.STORED_STONE_BLOCKS),
                "3B: Under-garrisoned Seat 2 must not spend troop gold importing stone for throttled Shared Union Ring 2");
            hud.resources[GoodStone] = 60;

            // 2) Active close threat on own keep (ownArmy = 30 >= 25, closeWorkforceThreat = 3): STILL throttled!
            cap2.frontierRoster[Crossbowman] = 20;
            cap2.frontierRoster[Pikeman] = 10;
            cap2.closeWorkforceThreat = 3;
            cap2.nextCurtainBuild = 0;
            sink2.Clear();
            RequireW25(!cap2.BuildCurtain(60100, &hud, own2, buildings, false) && sink2.Built.Count == 0 && sink2.StartedMappers.Count == 0,
                "3B: Seat 2 under active close threat (closeWorkforceThreat=3) must throttle wartime Shared Union Ring 2");

            // 3) Observed Ring 1 breach repair while under-garrisoned (ownArmy = 10 < 25): NEVER throttled!
            cap2.frontierRoster[Crossbowman] = 6;
            cap2.frontierRoster[Pikeman] = 4;
            cap2.closeWorkforceThreat = 0;
            var r1Breach = r1Seat2.Sites.First(s => s.Mapper == WallMapper && !s.TowerAccess);
            tiles.Remove(W25Key(r1Breach.X, r1Breach.Y));
            cap2.ObserveLayerSite(LocalSite(r1Breach));
            cap2.nextCurtainBuild = 0;
            sink2.Clear();
            RequireW25(cap2.BuildCurtain(60200, &hud, own2, buildings, false),
                "3B neg: Under-garrisoned Seat 2 must STILL repair observed Ring 1 breach immediately");
            MaterializeBuildCurtainStep(cap2, sink2, buildings, own2, tiles, ref nextId, 2);

            // 4) Garrisoned & safe (ownArmy = 30 >= 25, threat = 0): UNTHROTTLED and builds union Ring 2!
            cap2.frontierRoster[Crossbowman] = 20;
            cap2.frontierRoster[Pikeman] = 10;
            cap2.closeWorkforceThreat = 0; cap2.frontierThreat = 0; cap2.castleIncomingCount = 0;
            cap2.nextCurtainBuild = 0;
            sink2.Clear();
            RequireW25(cap2.BuildCurtain(60300, &hud, own2, buildings, false),
                "3B: Garrisoned Seat 2 (ownArmy=30 >= 25, threat=0) must unthrottle and build wartime Shared Union Ring 2");
        }
    }
}
