using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class BenchmarkRegressions30b3737fChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: BenchmarkRegressions30b3737fChecks (Wave 2.2 regressions).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckBenchmarkRegressions30b3737f();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class Wave22OrderSink : INativeOrderSink
    {
        public readonly List<int[]> MapActions = new List<int[]>();
        public readonly List<int> StartedMappers = new List<int>();
        public int GameAction(int action, int structureId, int value, int value2) { return 1; }
        public int StartMapAction(int mapper) { StartedMappers.Add(mapper); return 1; }
        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState)
        {
            MapActions.Add(new[] { mapper, x, y, constructingOnly ? 1 : 0, mouseState });
            return 1;
        }
        public void SetAppMode(int appMode, int appSubMode) { }
        public void Clear() { MapActions.Clear(); StartedMappers.Clear(); }
    }

    internal static void CheckBenchmarkRegressions30b3737f()
    {
        CheckRing2CompactSizingAndZeroAttemptWallStall();
        CheckRubbleAndMultiTileBuildingBypassCurtain();
        CheckAlliedRing1ServiceExclusion();
        CheckRockyEstateStoneBarracksValleyFallback();
        CheckTierBOutpost900gThresholdAndBuildGate();
    }

    private static void RequireW22(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Wave2.2 regression check failed: " + message);
    }

    private static int W22Key(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo W22Open(int height = 8, int oasis = 0)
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

    private static E.LogicDebugInfo W22Wall(int ownerSeat, int height = 8)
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

    private static E.LogicDebugInfo W22River()
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0,
            path_linkage_layer = 0,
            height_layer = 0,
            default_height_layer = 0,
            logic_layer = 0x100000
        };
    }

    private static E.LogicDebugInfo W22Rubble(int structId, int height = 8)
    {
        return new E.LogicDebugInfo {
            structure_layer = structId,
            path_connection_layer = 0,
            path_linkage_layer = 0,
            height_layer = height,
            default_height_layer = height,
            logic_layer = 0x8000
        };
    }

    private static E.LogicDebugInfo W22Slope(int height = 24)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1,
            path_linkage_layer = 255,
            height_layer = height,
            default_height_layer = height,
            logic_layer = 0x8008
        };
    }

    private static void PaintW22Rect(Dictionary<int, E.LogicDebugInfo> tiles, int structId, int x0, int y0, int w, int h, int height = 8, int pathConn = 1, byte linkage = 255)
    {
        for (int dx = 0; dx < w; dx++)
            for (int dy = 0; dy < h; dy++)
                tiles[W22Key(x0 + dx, y0 + dy)] = new E.LogicDebugInfo {
                    structure_layer = structId,
                    path_connection_layer = pathConn,
                    path_linkage_layer = linkage,
                    height_layer = height,
                    default_height_layer = height,
                    logic_layer = 0x8000
                };
    }

    private static void PaintW22Gate(Dictionary<int, E.LogicDebugInfo> tiles, Building gate, bool ew, bool open, int height = 8)
    {
        int half = GateStructureHalf(gate.Type);
        int cx = gate.X + half, cy = gate.Y + half;
        for (int dx = -half; dx <= half; dx++)
            for (int dy = -half; dy <= half; dy++)
            {
                bool lane = ew ? dy == 0 : dx == 0;
                bool passable = open && lane;
                byte link = passable ? (byte)(ew ? (0x04 | 0x40) : (0x01 | 0x10)) : (byte)0;
                tiles[W22Key(cx + dx, cy + dy)] = new E.LogicDebugInfo {
                    structure_layer = gate.Id,
                    path_connection_layer = passable ? 1 : 0,
                    path_linkage_layer = link,
                    height_layer = height + 90,
                    default_height_layer = height,
                    wall_gfx_layer = 1,
                    wall_owner_layer = gate.Owner - 1,
                    logic_layer = 0x8000
                };
            }
    }

    private static void RequireW22NoDuplicates(TeamEnclosure plan, string tag)
    {
        RequireW22(plan != null && plan.Sites != null, tag + ": plan must be non-null");
        var seen = new HashSet<string>();
        foreach (var s in plan.Sites)
        {
            string k = s.X + "," + s.Y + "," + s.Mapper;
            RequireW22(seen.Add(k), tag + ": duplicate site " + k);
        }
    }

    private static Captain CreateW22Captain(string lord, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, out Wave22OrderSink sink, int[] alliedSeats = null)
    {
        sink = new Wave22OrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) =>
            typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(cap, val);
        var allies = alliedSeats == null ? new HashSet<int>() : new HashSet<int>(alliedSeats);
        var builders = new List<int> { keep.Owner };
        foreach (int a in allies) if (!builders.Contains(a)) builders.Add(a);
        builders.Sort();
        set("seat", keep.Owner);
        set("opponents", new HashSet<int> { enemyKeep.Owner });
        set("alliedLords", allies);
        set("frontierName", lord);
        set("specialty", FrontierLords.Role(lord));
        set("frontierBuilders", builders.ToArray());
        set("home", keep);
        set("enemy", enemyKeep);
        set("playerOrders", new PlayerOrders(keep.Owner, sink));
        set("gateTerrain", read);
        set("siegeTerrain", read);
        set("castleTerrain", read);
        set("layerTerrain", read);
        set("riderTerrain", read);
        set("formationTerrain", read);
        set("mineralTerrain", read);
        set("moatTerrain", read);
        set("resourceTerrain", read);
        set("counts", new Dictionary<int, int>());
        set("frontierRoster", new Dictionary<int, int>());
        set("trials", new Dictionary<int, int>());
        set("lastTrial", new Dictionary<int, int>());
        set("events", new List<object>());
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
        set("wallRequests", new Dictionary<int, string>());
        set("clearanceSectors", new Dictionary<int, ClearanceSector>());
        set("clearanceParty", new HashSet<uint>());
        set("resourceRoads", new HashSet<int>());
        set("marketRequests", new int[(int)Enums.Goods.Count]);
        set("settlementRequests", new Dictionary<int, SettlementRequest>());
        set("workforce", new WorkforceBudget());
        set("timberOutput", new WorkforceOutput());
        set("foodOutput", new WorkforceOutput());
        set("pendingTrades", new List<ReplayTrade>());
        set("stoneSiteTries", new Dictionary<int, int>());
        set("mineralRetryAfter", new Dictionary<int, int>());
        set("deposits", new Dictionary<int, List<int>>());
        set("estateRetries", new Dictionary<int, EstateRetry>());
        set("frontierMoat", new List<MoatCell>());
        set("observedWorkplaceSlots", new Dictionary<int, int>());
        set("placement", new Random(3022));
        set("mapperAvailable", new Func<int, bool>(m => true));
        set("readScore", new Func<E.multiplayer_stats_export>(() => default(E.multiplayer_stats_export)));
        cap.mapMin = 0;
        cap.mapMax = 800;
        return cap;
    }

    // =========================================================================
    // 1. P0: Crater Lake Ring 2 Compact Sizing (no 253->396 bloat) & Zero 0-Try Stall
    // =========================================================================
    private static void CheckRing2CompactSizingAndZeroAttemptWallStall()
    {
        // --- 1A: Crater Lake-like peninsula with exterior 10x10 Barracks/Post + buildings/oasis ---
        // Around Ring 1 (r = 22..35), only ~7 pads fit tightly due to lake on west/north and
        // exterior 10x10 barracks/post + farms/hovels on east/south-east, while open ground extends
        // to r = 48 in the south/east. PlanRing2 MUST stay compact (<= 310 C1 walls, pads within compact
        // band) instead of chasing pads #8..12 out to r = 45..48 and bloating to ~396 walls!
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 600, Y = 420 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 200, Y = 420 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintW22Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        var sp1 = new Building { Id = 10, Owner = 1, Type = Stockpile, X = keep.X + 8, Y = keep.Y + 2 };
        PaintW22Rect(tiles, sp1.Id, sp1.X, sp1.Y, 4, 4);

        // Open dry plateau around keep with Crater Lake-style oasis & exterior peace-time buildings
        // (10x10 StoneBarracks, 10x10 MercenaryPost, farms) crowding the r = 24..38 band on the
        // east and south while dry flat land sits further out at r = 40..48 (y = 460..475).
        // Before fix: PlanRing2 chases pads #7..12 out to r = 44..48 -> >340 walls (Crater Lake 396w bloat).
        // After fix: compact Ring 2 places >= 6 pads inside compactMaxR <= 36 and stays <= 290 C1 walls!
        var buildings = new List<Building> { keep, enemy, sp1 };
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(W22Key(x, y), out t) ? t : W22Open();
        };
        var scratch = new CastlePlanScratch();
        var r1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemy, buildings, read, 800);
        RequireW22(r1 != null && r1.Ring1Info != null, "1A setup: PlanRing1 must succeed");

        for (int x = keep.X - 42; x <= keep.X + 46; x++)
        {
            for (int y = keep.Y - 42; y <= keep.Y + 46; y++)
            {
                if (tiles.ContainsKey(W22Key(x, y))) continue;
                int d = SupportDistance(x, y, keep.X + 3, keep.Y + 3);
                // Oasis covers east/south/north-east r = 24..39 while west/north-west holds ~6 compact dry pads
                if (d >= 24 && d <= 39 && (x >= keep.X + 4 || y >= keep.Y + 12))
                    tiles[W22Key(x, y)] = W22Open(height: 8, oasis: 1);
            }
        }
        var extBarracks = new Building { Id = 30, Owner = 1, Type = StoneBarracks, X = keep.X + 24, Y = keep.Y - 12 };
        var extPost = new Building { Id = 31, Owner = 1, Type = MercenaryPost, X = keep.X + 24, Y = keep.Y + 2 };
        var extFarm1 = new Building { Id = 32, Owner = 1, Type = Orchard, X = keep.X - 10, Y = keep.Y + 26 };
        var extFarm2 = new Building { Id = 33, Owner = 1, Type = Orchard, X = keep.X + 4, Y = keep.Y + 26 };
        buildings.AddRange(new[] { extBarracks, extPost, extFarm1, extFarm2 });
        PaintW22Rect(tiles, extBarracks.Id, extBarracks.X, extBarracks.Y, 10, 10);
        PaintW22Rect(tiles, extPost.Id, extPost.X, extPost.Y, 10, 10);
        PaintW22Rect(tiles, extFarm1.Id, extFarm1.X, extFarm1.Y, 10, 10);
        PaintW22Rect(tiles, extFarm2.Id, extFarm2.X, extFarm2.Y, 10, 10);

        var r2 = TeamEnclosure.PlanRing2(new List<Building> { keep }, enemy, buildings, read, r1, scratch, 800);
        RequireW22(r2 != null && r2.Ring2Info != null, "1A: PlanRing2 must succeed on Crater Lake-like plateau");
        RequireW22NoDuplicates(r2, "1A PlanRing2");
        int r2Walls = r2.Ring2Info.BuiltWallTiles;
        int maxPadDist = r2.Ring2Info.ManufacturingPads.Max(p => SupportDistance(p.X, p.Y, keep.X + 3, keep.Y + 3));
        Console.WriteLine("1A Crater Lake-like PlanRing2: walls=" + r2Walls + ", pads=" + r2.Ring2Info.ManufacturingPads.Count + ", maxPadDist=" + maxPadDist);
        RequireW22(r2.Ring2Info.ManufacturingPads.Count >= 4,
            "1A: Ring 2 must place >= 4 compact manufacturing pads (got " + r2.Ring2Info.ManufacturingPads.Count + ")");
        RequireW22(r2Walls <= 310,
            "1A: Compact Ring 2 must avoid 253->396 perimeter bloat (got " + r2Walls + " C1 walls, pads=" + r2.Ring2Info.ManufacturingPads.Count + ", maxPadDist=" + maxPadDist + ")");
        RequireW22(maxPadDist <= 36,
            "1A: Ring 2 pads must stay compact instead of chasing outliers at r=44..48 (got maxPadDist=" + maxPadDist + ")");

        // --- 1B: Zero 0-attempt Ring 2 wall stall (Crater Lake closed defensive gate / rubble 2nd gate + River Crossing sealingFallback) ---
        var r2Tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> r2Read = (x, y) => {
            E.LogicDebugInfo t;
            return r2Tiles.TryGetValue(W22Key(x, y), out t) ? t : W22Open();
        };
        var k2 = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var e2 = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 260 };
        var market2 = new Building { Id = 3, Owner = 1, Type = Market, X = 268, Y = 262 };
        var barracks2 = new Building { Id = 4, Owner = 1, Type = StoneBarracks, X = 250, Y = 262 };
        var armoury2 = new Building { Id = 5, Owner = 1, Type = Armoury, X = 250, Y = 274 };
        PaintW22Rect(r2Tiles, k2.Id, k2.X, k2.Y, 8, 8);
        var b2 = new List<Building> { k2, e2, market2, barracks2, armoury2 };

        var sr1 = TeamEnclosure.PlanRing1(new List<Building> { k2 }, e2, b2, r2Read, 800);
        var sr2 = TeamEnclosure.PlanRing2(new List<Building> { k2 }, e2, b2, r2Read, sr1, new CastlePlanScratch(), 800);
        RequireW22(sr1 != null && sr2 != null, "1B setup: PlanRing1/PlanRing2 must succeed");

        // Stand Ring 1 completely + build both Ring 2 gates + build most Ring 2 walls leaving 22 walls unbuilt at Tries==0
        int nextId = 100;
        var r1Gates = sr1.Sites.Where(s => IsStoneGateMapper(s.Mapper)).ToList();
        foreach (var gs in r1Gates)
        {
            var g = new Building { Id = nextId++, Owner = 1, Type = InnerGate, X = gs.X - 2, Y = gs.Y - 2 };
            b2.Add(g);
            PaintW22Gate(r2Tiles, g, IsEastWestGateMapper(gs.Mapper), true);
        }
        foreach (var ws in sr1.Sites.Where(s => s.Mapper == WallMapper))
            r2Tiles[W22Key(ws.X, ws.Y)] = W22Wall(1);
        foreach (var ts in sr1.Sites.Where(s => CastleTowerMapper(s.Mapper)))
        {
            int span = ts.Mapper == LookoutTowerMapper ? 3 : 6;
            int off = ts.Mapper == LookoutTowerMapper ? 1 : 3;
            var tw = new Building { Id = nextId++, Owner = 1, Type = TowerStructureForMapper(ts.Mapper), X = ts.X - off, Y = ts.Y - off };
            b2.Add(tw);
            PaintW22Rect(r2Tiles, tw.Id, tw.X, tw.Y, span, span, height: 98, pathConn: 0, linkage: 0);
        }
        foreach (var st in sr1.Sites.Where(s => s.Mapper == StairMapper))
        {
            int sdx = Math.Sign(st.EndX - st.X), sdy = Math.Sign(st.EndY - st.Y);
            for (int step = 0; step <= 5; step++)
                r2Tiles[W22Key(st.X + step * sdx, st.Y + step * sdy)] = new E.LogicDebugInfo {
                    path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = 40, default_height_layer = 8, wall_gfx_layer = 2, logic_layer = 0x8000
                };
        }

        var r2Gates = sr2.Sites.Where(s => IsStoneGateMapper(s.Mapper)).ToList();
        RequireW22(r2Gates.Count >= 2, "1B setup: Ring 2 must have >= 2 gates");
        var standingR2Gates = new List<Building>();
        foreach (var gs in r2Gates)
        {
            var g = new Building { Id = nextId++, Owner = 1, Type = InnerGate, X = gs.X - 2, Y = gs.Y - 2 };
            b2.Add(g);
            standingR2Gates.Add(g);
            PaintW22Gate(r2Tiles, g, IsEastWestGateMapper(gs.Mapper), true);
        }
        // Stand all Ring 2 towers & stairs so ONLY 22 plain walls remain unbuilt
        foreach (var ts in sr2.Sites.Where(s => CastleTowerMapper(s.Mapper)))
        {
            int span = ts.Mapper == LookoutTowerMapper ? 3 : 6;
            int off = ts.Mapper == LookoutTowerMapper ? 1 : 3;
            var tw = new Building { Id = nextId++, Owner = 1, Type = TowerStructureForMapper(ts.Mapper), X = ts.X - off, Y = ts.Y - off };
            b2.Add(tw);
            PaintW22Rect(r2Tiles, tw.Id, tw.X, tw.Y, span, span, height: 98, pathConn: 0, linkage: 0);
        }
        foreach (var st in sr2.Sites.Where(s => s.Mapper == StairMapper))
        {
            int sdx = Math.Sign(st.EndX - st.X), sdy = Math.Sign(st.EndY - st.Y);
            for (int step = 0; step <= 5; step++)
                r2Tiles[W22Key(st.X + step * sdx, st.Y + step * sdy)] = new E.LogicDebugInfo {
                    path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = 40, default_height_layer = 8, wall_gfx_layer = 2, logic_layer = 0x8000
                };
        }
        foreach (var aw in sr2.Sites.Where(s => s.Mapper == WallMapper && s.TowerAccess))
            r2Tiles[W22Key(aw.X, aw.Y)] = W22Wall(1);
        var r2PlainWalls = sr2.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess).ToList();
        RequireW22(r2PlainWalls.Count > 30, "1B setup: Ring 2 must have > 30 plain walls");
        var unbuilt22 = r2PlainWalls.Take(22).ToList();
        var unbuiltSet = new HashSet<int>(unbuilt22.Select(w => W22Key(w.X, w.Y)));
        foreach (var ws in r2PlainWalls)
            if (!unbuiltSet.Contains(W22Key(ws.X, ws.Y)))
                r2Tiles[W22Key(ws.X, ws.Y)] = W22Wall(1);

        Wave22OrderSink sink;
        var cap = CreateW22Captain("The Copper Rider", k2, e2, r2Read, out sink);
        cap.previousPerimeters.Add(sr1);
        cap.shared = sr2;
        cap.ringStage = 2;
        cap.peaceActive = false;
        cap.frontierRoster[Crossbowman] = 40; // >= 35 wartime Ring 2 army stability gate (Wave 2.7)
        cap.counts[Market] = 1;
        cap.counts[StoneBarracks] = 1;
        cap.counts[Armoury] = 1;
        cap.RefreshCurtain();

        // Simulate Crater Lake at tick 90,000: Gate #2 is closed defensively during wartime combat!
        var closedGate = standingR2Gates[1];
        PaintW22Gate(r2Tiles, closedGate, IsEastWestGateMapper(r2Gates[1].Mapper), false);
        cap.closedWorkerGates[closedGate.Id] = new ClosedWorkerGate { X = closedGate.X, Y = closedGate.Y, LastDanger = 89900 };

        E.PlayStateReturnData hud = default(E.PlayStateReturnData);
        hud.gold = 900; hud.total_food = 55; hud.resources[GoodStone] = 60; hud.game_time = 90000;
        var own2 = b2.Where(b => b.Owner == 1).ToList();

        sink.Clear();
        cap.nextCurtainBuild = 0;
        bool builtWithClosedGate = cap.BuildCurtain(90000, &hud, own2, b2, false);
        int attempted22 = cap.curtain.Count(s => s.Mapper == WallMapper && !s.TowerAccess && unbuiltSet.Contains(W22Key(s.X, s.Y)) && s.Tries > 0);
        RequireW22(builtWithClosedGate && attempted22 >= 1,
            "1B-i: Defensively closed Ring 2 gate MUST NOT freeze the remaining 22 Ring 2 walls at 0 attempts (built=" + builtWithClosedGate + ", attempted=" + attempted22 + ")");

        // Scenario 1B-ii: Gate #2 destroyed onto rubble (struct != 0) while Gate #1 stands & works!
        cap.drawing = null;
        cap.closedWorkerGates.Remove(closedGate.Id);
        b2.Remove(closedGate);
        own2.Remove(closedGate);
        r2Tiles[W22Key(r2Gates[1].X, r2Gates[1].Y)] = W22Rubble(777);
        foreach (var s in cap.curtain.Where(c => c.Mapper == WallMapper && unbuiltSet.Contains(W22Key(c.X, c.Y)))) { s.Tries = 0; s.Next = 0; }
        var g2Site = cap.curtain.First(c => IsStoneGateMapper(c.Mapper) && c.X == r2Gates[1].X && c.Y == r2Gates[1].Y);
        g2Site.Tries = 6;
        g2Site.Next = 999999;
        cap.nextCurtainBuild = 0;
        sink.Clear();
        bool builtWithDestroyedSecondGate = cap.BuildCurtain(90200, &hud, own2, b2, false);
        int attemptedAfterRubble = cap.curtain.Count(s => s.Mapper == WallMapper && !s.TowerAccess && unbuiltSet.Contains(W22Key(s.X, s.Y)) && s.Tries > 0);
        RequireW22(builtWithDestroyedSecondGate && attemptedAfterRubble >= 1,
            "1B-ii: Destroyed/rubble 2nd Ring 2 gate while 1st gate works MUST NOT freeze remaining Ring 2 walls at 0 attempts");

        // Scenario 1B-iii (Negative control): Brand-new Ring 2 with NO standing gates MUST still prioritize gates over walls!
        var freshR2Buildings = new List<Building> { k2, e2, market2, barracks2, armoury2 };
        var freshTiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintW22Rect(freshTiles, k2.Id, k2.X, k2.Y, 8, 8);
        Func<int, int, E.LogicDebugInfo> freshRead = (x, y) => { E.LogicDebugInfo t; return freshTiles.TryGetValue(W22Key(x, y), out t) ? t : W22Open(); };
        Wave22OrderSink freshSink;
        var freshCap = CreateW22Captain("The Copper Rider", k2, e2, freshRead, out freshSink);
        freshCap.previousPerimeters.Add(sr1);
        freshCap.shared = sr2;
        freshCap.ringStage = 2;
        freshCap.peaceActive = false;
        freshCap.counts[Market] = 1; freshCap.counts[StoneBarracks] = 1; freshCap.counts[Armoury] = 1;
        freshCap.RefreshCurtain();
        var sampleWall = freshCap.curtain.First(c => c.Mapper == WallMapper && !c.TowerAccess);
        RequireW22(freshCap.CurtainWallBlockedByUnbuiltGate(sampleWall, freshR2Buildings, false, new List<Soldier>()),
            "1B-iii: Brand-new Ring 2 with 0 standing gates must still require planned replacement gates before plain walls");

        // Scenario 1B-iv (River Crossing 268/273 sealingFallback deadlock):
        // Observed Ring 1 breach is paused by enemy proximity (initialBreach == true), while Ring 2 has an
        // unbuilt buildable tower overlapping contour walls -> pass==1 sealingFallback MUST NOT stall forever!
        cap.drawing = null;
        // Restore Gate #2 open and remove one standing Ring 2 tower so it's unbuilt & clear
        var restoreG2 = new Building { Id = 888, Owner = 1, Type = InnerGate, X = r2Gates[1].X - 2, Y = r2Gates[1].Y - 2 };
        b2.Add(restoreG2); own2.Add(restoreG2);
        PaintW22Gate(r2Tiles, restoreG2, IsEastWestGateMapper(r2Gates[1].Mapper), true);
        // Stand all remaining 22 walls except those inside the first Ring 2 tower
        foreach (var w in unbuilt22) r2Tiles[W22Key(w.X, w.Y)] = W22Wall(1);
        var testTowerSite = sr2.Sites.First(s => CastleTowerMapper(s.Mapper));
        var standingTower = b2.First(b => b.Owner == 1 && b.Type == TowerStructureForMapper(testTowerSite.Mapper) &&
            SupportDistance(b.X, b.Y, testTowerSite.X, testTowerSite.Y) <= 3);
        b2.Remove(standingTower); own2.Remove(standingTower);
        int tSpan = testTowerSite.Mapper == LookoutTowerMapper ? 3 : 6;
        for (int dx = 0; dx < tSpan; dx++)
            for (int dy = 0; dy < tSpan; dy++)
                r2Tiles.Remove(W22Key(standingTower.X + dx, standingTower.Y + dy));
        // Add a Ring 2 plain wall inside the unbuilt tower footprint (matching a partial/demoted gap) and breach 1 Ring 1 wall with enemy camping it
        var r1BreachWall = sr1.Sites.First(s => s.Mapper == WallMapper && !s.TowerAccess);
        r2Tiles.Remove(W22Key(r1BreachWall.X, r1BreachWall.Y));
        cap.ObserveLayerSite(LocalSite(r1BreachWall));
        cap.observedAllEnemyUnits = new List<Soldier> {
            new Soldier { Id = 9001, Serial = 9001, Owner = 2, Type = Swordsman, X = r1BreachWall.X + 2, Y = r1BreachWall.Y, Health = 1000, MaxHealth = 1000 }
        };
        cap.RefreshCurtain();
        var capTower = cap.curtain.First(c => c.Mapper == testTowerSite.Mapper && c.X == testTowerSite.X && c.Y == testTowerSite.Y);
        capTower.Confirmed = false; capTower.Tries = 0; capTower.Next = 0;
        cap.nextCurtainBuild = 0;
        sink.Clear();
        bool builtUnderBreachFallback = cap.BuildCurtain(91000, &hud, own2, b2, false);
        RequireW22(builtUnderBreachFallback,
            "1B-iv: When Ring 1 breach is enemy-paused, pass==1 sealingFallback must build actively reserved Ring 2 tower instead of deadlocking at 268/273");
    }

    private static TeamEnclosure CreateW22BoxRing1(Building keep, int l, int r, int t, int b,
        int gate1X, int gate1Y, int gate1Mapper, int gate2X, int gate2Y, int gate2Mapper,
        Func<int, int, E.LogicDebugInfo> read)
    {
        var ctor = typeof(TeamEnclosure).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(List<Building>) }, null);
        var ring = (TeamEnclosure)ctor.Invoke(new object[] { new List<Building> { keep } });
        typeof(TeamEnclosure).GetProperty("PlanStage").SetValue(ring, 1, null);
        var boundsType = typeof(TeamEnclosure).GetNestedType("Bounds", BindingFlags.NonPublic);
        object bounds = Activator.CreateInstance(boundsType);
        boundsType.GetField("L", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(bounds, l);
        boundsType.GetField("R", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(bounds, r);
        boundsType.GetField("T", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(bounds, t);
        boundsType.GetField("B", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(bounds, b);
        typeof(TeamEnclosure).GetField("boundary", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(ring, bounds);

        var gates = new List<TeamEnclosure.Site> {
            new TeamEnclosure.Site { X = gate1X, Y = gate1Y, Mapper = gate1Mapper },
            new TeamEnclosure.Site { X = gate2X, Y = gate2Y, Mapper = gate2Mapper }
        };
        foreach (var g in gates) ring.Sites.Add(g);
        Func<int, int, bool> inGate = (x, y) => gates.Any(g => Math.Abs(x - g.X) <= 2 && Math.Abs(y - g.Y) <= 2);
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

    // =========================================================================
    // 2. P0 Open Desert Post-Demotion Rubble Deadlock (412,422, struct 117, path 0)
    //    & 3(b)/4(b) Multi-Tile Building/Farm/Slope BypassCurtain Detours
    // =========================================================================
    private static void CheckRubbleAndMultiTileBuildingBypassCurtain()
    {
        // --- 2A: Open Desert exact rubble deadlock after demoting Lookout 413,423 (destroyed id=117 at 412,422) ---
        var odTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> odRead = (x, y) => { E.LogicDebugInfo t; return odTiles.TryGetValue(W22Key(x, y), out t) ? t : W22Open(); };
        var odKeep = new Building { Id = 1, Owner = 1, Type = 41, X = 386, Y = 407 };
        var odEnemy = new Building { Id = 2, Owner = 2, Type = 41, X = 620, Y = 407 };
        var odGranary = new Building { Id = 10, Owner = 1, Type = Granary, X = 378, Y = 407 };
        var odEastFarm = new Building { Id = 11, Owner = 1, Type = Orchard, X = 420, Y = 420 };
        var odEastGate = new Building { Id = 20, Owner = 1, Type = InnerGate, X = 410, Y = 409 }; // center 412,411
        var odWestGate = new Building { Id = 21, Owner = 1, Type = InnerGate, X = 367, Y = 409 }; // center 369,411
        PaintW22Rect(odTiles, odKeep.Id, odKeep.X, odKeep.Y, 8, 8);
        PaintW22Rect(odTiles, odGranary.Id, odGranary.X, odGranary.Y, 4, 4);
        PaintW22Rect(odTiles, odEastFarm.Id, odEastFarm.X, odEastFarm.Y, 10, 10);
        // Both gates closed defensively during wartime attack at tick 35,670 (DE clears path_connection_layer=0),
        // AND exterior Orchard at 420,420 sits just outside the 412,422..424 breach while outward x=415..419 has slopes!
        PaintW22Gate(odTiles, odEastGate, true, open: false);
        PaintW22Gate(odTiles, odWestGate, true, open: false);
        for (int sx = 415; sx <= 419; sx++)
            for (int sy = 419; sy <= 427; sy++)
                odTiles[W22Key(sx, sy)] = W22Slope();

        var odRing = CreateW22BoxRing1(odKeep, 369, 412, 392, 428, 412, 411, GateEastWestMapper, 369, 411, GateEastWestMapper, odRead);
        // Replace walls 412,422..424 with planned Lookout tower at 413,423 (projecting off east wall x=412)
        odRing.Sites.RemoveAll(s => s.Mapper == WallMapper && s.X == 412 && s.Y >= 422 && s.Y <= 424);
        var odTower = new TeamEnclosure.Site { X = 413, Y = 423, Mapper = LookoutTowerMapper };
        odRing.Sites.Add(odTower);
        odRing.Sites.Add(new TeamEnclosure.Site { X = 411, Y = 423, Mapper = WallMapper, TowerAccess = true, ForTower = odTower });
        odRing.Sites.Add(new TeamEnclosure.Site { X = 410, Y = 423, EndX = 405, EndY = 423, Mapper = StairMapper, ForTower = odTower });
        // Stand all other walls (165/168 standing!)
        foreach (var w in odRing.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
            odTiles[W22Key(w.X, w.Y)] = W22Wall(1);
        // Destroyed Lookout id=117 leaves 3x3 rubble patch [412..414, 422..424] with struct=117, path=0!
        for (int rx = 412; rx <= 414; rx++)
            for (int ry = 422; ry <= 424; ry++)
                odTiles[W22Key(rx, ry)] = W22Rubble(117);

        var odBuildings = new List<Building> { odKeep, odEnemy, odGranary, odEastFarm, odEastGate, odWestGate };
        Wave22OrderSink odSink;
        var odCap = CreateW22Captain("The Copper Rider", odKeep, odEnemy, odRead, out odSink);
        odCap.shared = odRing;
        odCap.ringStage = 1;
        odCap.peaceActive = false;
        odCap.closedWorkerGates[odEastGate.Id] = new ClosedWorkerGate { X = odEastGate.X, Y = odEastGate.Y, LastDanger = 35600 };
        odCap.RefreshCurtain();
        var odCapTower = odCap.curtain.First(c => c.Mapper == LookoutTowerMapper && c.X == 413 && c.Y == 423);

        // Demote tower 413,423 -> restores contour walls across 412,422..424, which sit on rubble (struct 117, path 0)!
        bool demoted = odCap.DemoteUnbuildableTowerToCurtainWall(35670, odCapTower, odBuildings, odRead);
        RequireW22(demoted, "2A: DemoteUnbuildableTowerToCurtainWall must succeed on destroyed Lookout 413,423");
        RequireW22NoDuplicates(odRing, "2A after demotion");
        // If rubble tile 412,422 is still in Sites, BypassCurtain MUST route cleanly around it (never 'Wall bypass unavailable')!
        if (odRing.Sites.Any(s => s.Mapper == WallMapper && !s.TowerAccess && s.X == 412 && s.Y == 422))
        {
            bool bypassedRubble = odCap.BypassCurtain(412, 422, odBuildings);
            RequireW22(bypassedRubble, "2A: BypassCurtain must route cleanly around post-demotion 3x3 rubble patch (412,422, struct 117, path 0)");
            odCap.RefreshCurtain();
        }
        RequireW22NoDuplicates(odRing, "2A after rubble bypass");
        RequireW22(!odRing.Sites.Any(s => s.Mapper == WallMapper && !s.TowerAccess && s.X >= 412 && s.X <= 414 && s.Y >= 422 && s.Y <= 424),
            "2A: Zero planned curtain walls may remain on rubble tiles [412..414, 422..424]");
        // Stand the new bypass walls and verify Ring 1 physically seals!
        foreach (var w in odRing.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
            if (!TeamEnclosure.Wall(odRead(w.X, w.Y))) odTiles[W22Key(w.X, w.Y)] = W22Wall(1);
        RequireW22(odRing.LayerSealed(odBuildings, odRead),
            "2A: Standing post-demotion rubble bypass walls must seal Open Desert Ring 1 (LayerSealed == true)");

        // --- 2B: MP-Two Falls multi-tile 6x6 ally STRUCT_ENGINEERS_GUILD (id=532 at 318,405) blocking S1 east wall 319,407..409 near SE corner ---
        var mfTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> mfRead = (x, y) => { E.LogicDebugInfo t; return mfTiles.TryGetValue(W22Key(x, y), out t) ? t : W22Open(); };
        var mfKeep1 = new Building { Id = 1, Owner = 1, Type = 41, X = 292, Y = 390 };
        var mfKeep2 = new Building { Id = 2, Owner = 2, Type = 41, X = 324, Y = 359 };
        var mfEnemy = new Building { Id = 3, Owner = 3, Type = 41, X = 560, Y = 220 };
        var mfGateW = new Building { Id = 30, Owner = 1, Type = InnerGate, X = 270, Y = 391 }; // center 272,393
        var mfGateN = new Building { Id = 31, Owner = 1, Type = InnerGate, X = 294, Y = 374 }; // center 296,376
        var s2Guild = new Building { Id = 532, Owner = 2, Type = EngineersGuild, X = 318, Y = 405 }; // 6x6 [318..323, 405..410]
        PaintW22Rect(mfTiles, mfKeep1.Id, mfKeep1.X, mfKeep1.Y, 8, 8);
        PaintW22Rect(mfTiles, mfKeep2.Id, mfKeep2.X, mfKeep2.Y, 8, 8);
        PaintW22Gate(mfTiles, mfGateW, true, open: true);
        PaintW22Gate(mfTiles, mfGateN, false, open: true);
        // S2's 6x6 Engineers Guild covers [318..323, 405..410] with struct=532, path=0 — right across S1's east wall x=319 & SE corner (319,410)!
        // Outward ground east/south of S2's guild (x>=324 or y>=411 near the guild) is blocked by S2's estate/slopes,
        // so BypassCurtain MUST detour INWARD around the 6x6 building footprint, AND S1 has an exterior orchard
        // (short raw breach walk vs longer gate route) so CaptureBypassBaseline must compare preVirtual vs postVirtual!
        PaintW22Rect(mfTiles, s2Guild.Id, s2Guild.X, s2Guild.Y, 6, 6, pathConn: 0, linkage: 0);
        for (int sx = 324; sx <= 338; sx++)
            for (int sy = 400; sy <= 426; sy++)
                mfTiles[W22Key(sx, sy)] = W22Slope();
        for (int sx = 314; sx <= 338; sx++)
            for (int sy = 411; sy <= 426; sy++)
                mfTiles[W22Key(sx, sy)] = W22Slope();
        var mfGranary = new Building { Id = 32, Owner = 1, Type = Granary, X = 304, Y = 398 };
        var mfOrchard = new Building { Id = 33, Owner = 1, Type = Orchard, X = 322, Y = 390 };
        PaintW22Rect(mfTiles, mfGranary.Id, mfGranary.X, mfGranary.Y, 4, 4);
        PaintW22Rect(mfTiles, mfOrchard.Id, mfOrchard.X, mfOrchard.Y, 10, 10);

        var mfRing1 = CreateW22BoxRing1(mfKeep1, 272, 319, 376, 410, 272, 393, GateEastWestMapper, 296, 376, GateNorthSouthMapper, mfRead);
        // Stand all unblocked walls
        foreach (var w in mfRing1.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
            if (mfRead(w.X, w.Y).structure_layer == 0) mfTiles[W22Key(w.X, w.Y)] = W22Wall(1);

        var mfBuildings = new List<Building> { mfKeep1, mfKeep2, mfEnemy, mfGateW, mfGateN, s2Guild, mfGranary, mfOrchard };
        Wave22OrderSink mfSink;
        var mfCap = CreateW22Captain("The Copper Rider", mfKeep1, mfEnemy, mfRead, out mfSink, new[] { 2 });
        mfCap.shared = mfRing1;
        mfCap.ringStage = 1;
        mfCap.RefreshCurtain();

        bool bypassedGuild = mfCap.BypassCurtain(319, 407, mfBuildings);
        RequireW22(bypassedGuild, "2B: BypassCurtain must detour cleanly around 6x6 ally STRUCT_ENGINEERS_GUILD (318..323, 405..410) straddling SE corner");
        mfCap.RefreshCurtain();
        RequireW22NoDuplicates(mfRing1, "2B after 6x6 guild bypass");
        RequireW22(!mfRing1.Sites.Any(s => s.Mapper == WallMapper && !s.TowerAccess && s.X >= 318 && s.X <= 323 && s.Y >= 405 && s.Y <= 410),
            "2B: Bypassed Ring 1 must have zero wall sites inside 6x6 guild footprint");
        foreach (var w in mfRing1.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
            if (!TeamEnclosure.Wall(mfRead(w.X, w.Y))) mfTiles[W22Key(w.X, w.Y)] = W22Wall(1);
        RequireW22(mfRing1.LayerSealed(mfBuildings, mfRead),
            "2B: Detour around 6x6 ally building must physically seal S1 Ring 1 (LayerSealed == true)");

        // --- 2C: Bow Ridge 10x10 enemy STRUCT_APPLEFARM (id=74 at 437,387) + slope run (440..443,388) abutting east cliff ---
        var brTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> brRead = (x, y) => { E.LogicDebugInfo t; return brTiles.TryGetValue(W22Key(x, y), out t) ? t : W22Open(); };
        var brKeep = new Building { Id = 1, Owner = 1, Type = 41, X = 418, Y = 364 };
        var brEnemy = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 540 };
        var brGateW = new Building { Id = 40, Owner = 1, Type = InnerGate, X = 400, Y = 365 }; // center 402,367
        var brGateN = new Building { Id = 41, Owner = 1, Type = InnerGate, X = 420, Y = 348 }; // center 422,350
        var enemyFarm = new Building { Id = 74, Owner = 2, Type = Orchard, X = 437, Y = 387 }; // 10x10 [437..446, 387..396]
        PaintW22Rect(brTiles, brKeep.Id, brKeep.X, brKeep.Y, 8, 8);
        PaintW22Gate(brTiles, brGateW, true, open: true);
        PaintW22Gate(brTiles, brGateN, false, open: true);
        // Natural cliff wall along x >= 446 (east side of Bow Ridge plateau), with south-east corner cliff
        // & steep slope ridge below y >= 390 so outward south detour is completely blocked by farm + cliff;
        // ContourBypass MUST detour INWARD (north around y=386) and terminate cleanly against the east cliff
        // even though west-end contour bends at (436,388) and east wall runs along cliff x=446!
        for (int x = 446; x <= 462; x++)
            for (int y = 345; y <= 408; y++)
                brTiles[W22Key(x, y)] = new E.LogicDebugInfo { path_connection_layer = 0, height_layer = 64, default_height_layer = 64, logic_layer = 0x80 };
        for (int x = 434; x <= 445; x++)
            for (int y = 397; y <= 408; y++)
                brTiles[W22Key(x, y)] = new E.LogicDebugInfo { path_connection_layer = 0, height_layer = 64, default_height_layer = 64, logic_layer = 0x80 };
        // Enemy 10x10 Apple Farm [437..445, 387..396] + unbuildable slopes 440..443,388
        // Plus unbuildable slope at (445,387) & (446,387) right against the cliff corner!
        for (int fx = 437; fx <= 445; fx++)
            for (int fy = 387; fy <= 396; fy++)
                brTiles[W22Key(fx, fy)] = new E.LogicDebugInfo {
                    structure_layer = (fx < 440 && fy < 390) ? enemyFarm.Id : 0,
                    path_connection_layer = (fx < 440 && fy < 390) ? 0 : 1,
                    path_linkage_layer = (byte)((fx < 440 && fy < 390) ? 0 : 255),
                    height_layer = 8, default_height_layer = 8,
                    logic_layer = 0x8004 // FarmPlotFlag
                };
        for (int sx = 440; sx <= 443; sx++)
            brTiles[W22Key(sx, 388)] = W22Slope();
        // Steep Bow Ridge plateau edge: one Ring 1 gate (brGateN at 422,350) has a rock at +7 (422,343),
        // AND S1 has an exterior orchard south-west of the gap (short raw walk through 437..443 breach vs West gate).
        brTiles[W22Key(422, 343)] = new E.LogicDebugInfo { path_connection_layer = 0, height_layer = 64, default_height_layer = 64, logic_layer = 0x80 };
        var brGranary = new Building { Id = 42, Owner = 1, Type = Granary, X = 428, Y = 374 };
        var brOrchard = new Building { Id = 43, Owner = 1, Type = Orchard, X = 424, Y = 394 };
        PaintW22Rect(brTiles, brGranary.Id, brGranary.X, brGranary.Y, 4, 4);
        PaintW22Rect(brTiles, brOrchard.Id, brOrchard.X, brOrchard.Y, 10, 10);

        var brRing = CreateW22BoxRing1(brKeep, 402, 446, 350, 388, 402, 367, GateEastWestMapper, 422, 350, GateNorthSouthMapper, brRead);
        // Add a diagonal/stepped contour notch at (436,387) just like Bow Ridge's irregular contour so anchors has 2 west tiles!
        brRing.Sites.Add(new TeamEnclosure.Site { X = 436, Y = 387, Mapper = WallMapper });
        brRing.DeduplicateSites();
        foreach (var w in brRing.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
            if (TeamEnclosure.IsBuildableTile(brRead(w.X, w.Y)) && !TeamEnclosure.OnStandingFarmFootprint(new[] { enemyFarm }, w.X, w.Y))
                brTiles[W22Key(w.X, w.Y)] = W22Wall(1);

        var brBuildings = new List<Building> { brKeep, brEnemy, brGateW, brGateN, enemyFarm, brGranary, brOrchard };
        Wave22OrderSink brSink;
        var brCap = CreateW22Captain("The Copper Rider", brKeep, brEnemy, brRead, out brSink);
        brCap.shared = brRing;
        brCap.ringStage = 1;
        brCap.RefreshCurtain();

        bool bypassedFarm = brCap.BypassCurtain(437, 388, brBuildings);
        RequireW22(bypassedFarm, "2C: BypassCurtain must detour cleanly around enemy 10x10 STRUCT_APPLEFARM (437,387) + slopes (440..443,388) into east cliff");
        brCap.RefreshCurtain();
        RequireW22NoDuplicates(brRing, "2C after Bow Ridge farm+slope bypass");
        RequireW22(!brRing.Sites.Any(s => s.Mapper == WallMapper && !s.TowerAccess && s.X >= 437 && s.X <= 445 && s.Y >= 387 && s.Y <= 396),
            "2C: Bypassed Bow Ridge Ring 1 must have zero wall sites on enemy farm or slopes");
        foreach (var w in brRing.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
            if (!TeamEnclosure.Wall(brRead(w.X, w.Y))) brTiles[W22Key(w.X, w.Y)] = W22Wall(1);
        RequireW22(brRing.LayerSealed(brBuildings, brRead),
            "2C: Bow Ridge detour around enemy farm + slopes into cliff must seal Ring 1 (LayerSealed == true)");
    }

    // =========================================================================
    // 3. P1: MP-Two Falls Cross-Ally Peace Service Exclusion (solo Ring 1 contours)
    // =========================================================================
    private static void CheckAlliedRing1ServiceExclusion()
    {
        // Exact MP-Two Falls keep coordinates: S1=(292,390), S2=(324,359), enemy=(560,220).
        // Neither ally has adopted Shared Allied Union Ring 2 yet (solo Ring 1 peace phase).
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W22Key(x, y), out t) ? t : W22Open(); };
        var s1Keep = new Building { Id = 1, Owner = 1, Type = 41, X = 292, Y = 390 };
        var s2Keep = new Building { Id = 2, Owner = 2, Type = 41, X = 324, Y = 359 };
        var enemyKeep = new Building { Id = 3, Owner = 3, Type = 41, X = 560, Y = 220 };
        var s1Sp = new Building { Id = 10, Owner = 1, Type = Stockpile, X = 300, Y = 392 };
        var s2Sp = new Building { Id = 11, Owner = 2, Type = Stockpile, X = 332, Y = 361 };
        PaintW22Rect(tiles, s1Keep.Id, s1Keep.X, s1Keep.Y, 8, 8);
        PaintW22Rect(tiles, s2Keep.Id, s2Keep.X, s2Keep.Y, 8, 8);
        PaintW22Rect(tiles, s1Sp.Id, s1Sp.X, s1Sp.Y, 4, 4);
        PaintW22Rect(tiles, s2Sp.Id, s2Sp.X, s2Sp.Y, 4, 4);

        var buildings = new List<Building> { s1Keep, s2Keep, enemyKeep, s1Sp, s2Sp };
        var s1Ring1 = CreateW22BoxRing1(s1Keep, 272, 319, 376, 410, 272, 393, GateEastWestMapper, 296, 410, GateNorthSouthMapper, read);
        var s2Ring1 = CreateW22BoxRing1(s2Keep, 307, 352, 341, 382, 352, 362, GateEastWestMapper, 327, 341, GateNorthSouthMapper, read);
        // Paint partially standing solo Ring 1 walls for both allies (exact peace-time construction state),
        // leaving the cross-ally collision contours open/unbuilt just as on MP-Two Falls during peace.
        foreach (var w in s1Ring1.Sites.Where(s => s.Mapper == WallMapper && s.X < 316))
            tiles[W22Key(w.X, w.Y)] = W22Wall(1);
        foreach (var w in s2Ring1.Sites.Where(s => s.Mapper == WallMapper && s.Y < 345 && s.X > 316 && s.X < 346))
            tiles[W22Key(w.X, w.Y)] = W22Wall(2);

        // Occupy S1 and S2 inner Ring 1 courtyards away from the contour edges so LayerPlacement must fall back
        // to TryLayerServiceExteriorFallback, while leaving (318,405), (310,348), (350,352), (326,378) completely flat!
        var s1InnerFill = new Building { Id = 12, Owner = 1, Type = Armoury, X = 280, Y = 384 };
        var s1InnerFill2 = new Building { Id = 13, Owner = 1, Type = Market, X = 280, Y = 398 };
        var s1InnerFill3 = new Building { Id = 14, Owner = 1, Type = Granary, X = 304, Y = 384 };
        var s1InnerFill4 = new Building { Id = 15, Owner = 1, Type = StoneBarracks, X = 302, Y = 396 };
        var s2InnerFill = new Building { Id = 16, Owner = 2, Type = Armoury, X = 314, Y = 354 };
        var s2InnerFill2 = new Building { Id = 17, Owner = 2, Type = Market, X = 314, Y = 368 };
        var s2InnerFill3 = new Building { Id = 18, Owner = 2, Type = Granary, X = 336, Y = 352 };
        var s2InnerFill4 = new Building { Id = 19, Owner = 2, Type = StoneBarracks, X = 334, Y = 366 };
        buildings.AddRange(new[] { s1InnerFill, s1InnerFill2, s1InnerFill3, s1InnerFill4, s2InnerFill, s2InnerFill2, s2InnerFill3, s2InnerFill4 });
        foreach (var fb in new[] { s1InnerFill, s1InnerFill2, s1InnerFill3, s2InnerFill, s2InnerFill2, s2InnerFill3 })
            PaintW22Rect(tiles, fb.Id, fb.X, fb.Y, 6, 6, pathConn: 0, linkage: 0);
        PaintW22Rect(tiles, s1InnerFill4.Id, s1InnerFill4.X, s1InnerFill4.Y, 8, 8, pathConn: 0, linkage: 0);
        PaintW22Rect(tiles, s2InnerFill4.Id, s2InnerFill4.X, s2InnerFill4.Y, 8, 8, pathConn: 0, linkage: 0);
        var s1GateW = new Building { Id = 20, Owner = 1, Type = InnerGate, X = 270, Y = 391 };
        var s1GateS = new Building { Id = 21, Owner = 1, Type = InnerGate, X = 294, Y = 408 };
        var s2GateE = new Building { Id = 22, Owner = 2, Type = InnerGate, X = 350, Y = 360 };
        var s2GateN = new Building { Id = 23, Owner = 2, Type = InnerGate, X = 325, Y = 339 };
        buildings.AddRange(new[] { s1GateW, s1GateS, s2GateE, s2GateN });
        PaintW22Gate(tiles, s1GateW, true, true);
        PaintW22Gate(tiles, s1GateS, false, true);
        PaintW22Gate(tiles, s2GateE, true, true);
        PaintW22Gate(tiles, s2GateN, false, true);

        Wave22OrderSink s1Sink, s2Sink;
        var s1Cap = CreateW22Captain("The Copper Rider", s1Keep, enemyKeep, read, out s1Sink, new[] { 2 });
        s1Cap.shared = s1Ring1; s1Cap.ringStage = 1; s1Cap.layerPlacementTick = 2000;
        var s2Cap = CreateW22Captain("The Copper Rider", s2Keep, enemyKeep, read, out s2Sink, new[] { 1 });
        s2Cap.shared = s2Ring1; s2Cap.ringStage = 1; s2Cap.layerPlacementTick = 2000;

        // 3A: Direct negative assertions on ALL 4 exact offending live MP-Two Falls placements!
        var engPlan = new Plan("engineers", 1, 20);
        int ex = 318, ey = 405;
        RequireW22(!s2Cap.LayerPlacement(engPlan, buildings, ref ex, ref ey, (cx, cy) => cx == 318 && cy == 405, null, false),
            "3A-1: S2 must NOT place EngineersGuild at (318,405) inside S1's solo Ring 1 contour");

        var fletchPlan = new Plan("fletcher", 2, 30);
        int fx = 310, fy = 348;
        RequireW22(!s1Cap.LayerPlacement(fletchPlan, buildings, ref fx, ref fy, (cx, cy) => cx == 310 && cy == 348, null, false),
            "3A-2: S1 must NOT place Fletcher at (310,348) inside S2's solo Ring 1 contour");

        var armPlan = new Plan("armourer", 2, 33);
        int ax1 = 350, ay1 = 352;
        RequireW22(!s1Cap.LayerPlacement(armPlan, buildings, ref ax1, ref ay1, (cx, cy) => cx == 350 && cy == 352, null, false),
            "3A-3: S1 must NOT place Armourer at (350,352) inside S2's solo Ring 1 contour");

        int ax2 = 326, ay2 = 378;
        RequireW22(!s1Cap.LayerPlacement(armPlan, buildings, ref ax2, ref ay2, (cx, cy) => cx == 326 && cy == 378, null, false),
            "3A-4: S1 must NOT place Armourer at (326,378) inside S2's solo Ring 1 contour");

        // 3B: Positive assertions — unrestricted exterior fallback for S1 & S2 MUST succeed on their OWN non-ally sides!
        int sx = s1Keep.X, sy = s1Keep.Y;
        RequireW22(s1Cap.LayerPlacement(fletchPlan, buildings, ref sx, ref sy, null, null, false),
            "3B-1: S1 Fletcher exterior fallback must still succeed on S1's own non-ally side");
        RequireW22(SupportDistance(sx, sy, s2Keep.X + 3, s2Keep.Y + 3) > 28,
            "3B-1: S1 chosen Fletcher site (" + sx + "," + sy + ") must stay outside S2's solo Ring 1 band");

        int gx2 = s2Keep.X, gy2 = s2Keep.Y;
        RequireW22(s2Cap.LayerPlacement(engPlan, buildings, ref gx2, ref gy2, null, null, false),
            "3B-2: S2 EngineersGuild exterior fallback must still succeed on S2's own non-ally side");
        RequireW22(SupportDistance(gx2, gy2, s1Keep.X + 3, s1Keep.Y + 3) > 28,
            "3B-2: S2 chosen EngineersGuild site (" + gx2 + "," + gy2 + ") must stay outside S1's solo Ring 1 band");
    }

    // =========================================================================
    // 4. P1: Bow Ridge Rocky Estate StoneBarracks (10x10 [-2..+7]) Flat-Valley Fallback
    // =========================================================================
    private static void CheckRockyEstateStoneBarracksValleyFallback()
    {
        // Rocky Bow Ridge plateau: keep at (418,364), Ring 1 [402..446, 350..388], NO flat 10x10 pad
        // inside Ring 1 OR anywhere within d <= 72 (slopes & elevation > 200 everywhere near keep).
        // A walkable ramp leads west down into a flat 10x10 valley shelf at x=[326..345], y=[358..373] (d = 75..92).
        // The nearer half of the shelf (x >= 338) holds a stone deposit + resource road, which MUST be respected!
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 418, Y = 364 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 700, Y = 640 };
        var gateW = new Building { Id = 20, Owner = 1, Type = InnerGate, X = 400, Y = 365 }; // center 402,367
        var buildings = new List<Building> { keep, enemy, gateW };

        // Paint keep + open West gate + walkable stepped ramp from keep (418,367) west to valley (326..345, 358..373)
        PaintW22Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8, height: 16);
        PaintW22Gate(tiles, gateW, true, true, height: 16);
        // Walkable sloped ground across the plateau & ramp (walkable path_connection_layer=1, but SlopeFlag blocks 10x10 Barracks!)
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            if (tiles.TryGetValue(W22Key(x, y), out t)) return t;
            // Flat valley floor [326..345, 358..373] at height=16 (reachable via ramp, d=73..92 from keep 418,364)
            if (x >= 326 && x <= 345 && y >= 358 && y <= 373) {
                var v = W22Open(height: 16);
                if (x >= 339 && x <= 344 && y >= 360 && y <= 368) {
                    v.town_stone_value = 25;
                    v.logic_layer |= StoneHaulSurvey.StoneFlag;
                }
                return v;
            }
            // Walkable sloped ridge & ramp (elevation <= 200 but SlopeFlag set -> walkable for ground routes, unbuildable for StoneBarracks!)
            if (x >= 320 && x <= 460 && y >= 340 && y <= 400)
                return W22Slope(height: 16);
            // Everywhere else is steep rocky ridge (elevation 216 > MaxNativeServiceElevation 200 + SlopeFlag)
            return new E.LogicDebugInfo {
                path_connection_layer = 1, path_linkage_layer = 255,
                height_layer = 216, default_height_layer = 216,
                logic_layer = 0x8008
            };
        };

        var ring1 = CreateW22BoxRing1(keep, 402, 446, 350, 388, 402, 367, GateEastWestMapper, 422, 350, GateNorthSouthMapper, read);
        foreach (var w in ring1.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
            tiles[W22Key(w.X, w.Y)] = W22Wall(1, height: 16);

        Wave22OrderSink sink;
        var cap = CreateW22Captain("The Copper Rider", keep, enemy, read, out sink);
        cap.shared = ring1;
        cap.ringStage = 1;
        cap.layerPlacementTick = 2000;
        // Reserve a resource road strip at x=338, y=358..373 (must not build barracks on resource road)
        for (int ry = 358; ry <= 373; ry++) cap.resourceRoads.Add(W22Key(338, ry));

        var barracksPlan = new Plan("barracks", 1, 22);
        int bx = keep.X, by = keep.Y;
        bool placed = cap.LayerPlacement(barracksPlan, buildings, ref bx, ref by, null, null, false);
        RequireW22(placed,
            "4: Rocky Bow Ridge estate with zero flat 10x10 inner/near cursors must find flat valley StoneBarracks cursor via outward valley fallback");
        RequireW22(CastleServicePolicy.StoneBarracksFootprintValid(bx, by, read),
            "4: Chosen valley StoneBarracks cursor (" + bx + "," + by + ") must pass exact 10x10 [-2..+7] StoneBarracksFootprintValid");
        for (int dx = CastleServicePolicy.StoneBarracksMinOffset; dx <= CastleServicePolicy.StoneBarracksMaxOffset; dx++)
            for (int dy = CastleServicePolicy.StoneBarracksMinOffset; dy <= CastleServicePolicy.StoneBarracksMaxOffset; dy++)
            {
                int px = bx + dx, py = by + dy;
                RequireW22(!cap.resourceRoads.Contains(W22Key(px, py)),
                    "4: Valley StoneBarracks footprint must respect resource road exclusion at (" + px + "," + py + ")");
                RequireW22(read(px, py).town_stone_value == 0,
                    "4: Valley StoneBarracks footprint must respect mineral exclusion at (" + px + "," + py + ")");
            }
        string estateWhy;
        RequireW22(cap.EstatePlacement(barracksPlan, buildings.Where(b => b.Owner == 1).ToList(), buildings, bx, by, read(bx, by), out estateWhy),
            "4: Valley StoneBarracks cursor (" + bx + "," + by + ") must also pass EstatePlacement: " + estateWhy);
    }

    // =========================================================================
    // 5. P1: Tier B Fortified Resource Outpost 900g / 40f / bill+25s Gate
    // =========================================================================
    private static void CheckTierBOutpost900gThresholdAndBuildGate()
    {
        int bill = 95;
        // Exact boundary checks for CanAffordTierBOutpost (900g / 40f / bill+25s)
        RequireW22(TeamEnclosure.CanAffordTierBOutpost(true, 900, 40, bill + 25, bill, true),
            "5A: CanAffordTierBOutpost must pass at exact 900g / 40f / bill+25s");
        RequireW22(TeamEnclosure.CanAffordTierBOutpost(true, 1471, 55, bill + 30, bill, true),
            "5A: Crater Lake live post-66k peak gold (1471g) must pass CanAffordTierBOutpost");
        RequireW22(!TeamEnclosure.CanAffordTierBOutpost(true, 899, 40, bill + 25, bill, true),
            "5A: Gold 899 (< 900) must fail CanAffordTierBOutpost");
        RequireW22(!TeamEnclosure.CanAffordTierBOutpost(true, 900, 39, bill + 25, bill, true),
            "5A: Food 39 (< 40) must fail CanAffordTierBOutpost");
        RequireW22(!TeamEnclosure.CanAffordTierBOutpost(true, 900, 40, bill + 24, bill, true),
            "5A: Stone bill+24 (< bill+25) must fail CanAffordTierBOutpost");
        RequireW22(!TeamEnclosure.CanAffordTierBOutpost(false, 2500, 80, bill + 50, bill, true),
            "5A: Unsealed Ring 1 must still fail CanAffordTierBOutpost");
        RequireW22(!TeamEnclosure.CanAffordTierBOutpost(true, 2500, 80, bill + 50, bill, false),
            "5A: Uncleared contested cluster must still fail CanAffordTierBOutpost");

        // Live BuildFrontierResourcePerimeter check: after Tier B surveys at 900g / 40f / bill+25s,
        // BuildFrontierResourcePerimeter must still build at midgame wartime gold=550, food=35 (above 500g / 30f)
        // and pause below 500g or 30f!
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W22Key(x, y), out t) ? t : W22Open(); };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 200 };
        var gateE = new Building { Id = 20, Owner = 1, Type = InnerGate, X = 222, Y = 198 };
        var gateW = new Building { Id = 21, Owner = 1, Type = InnerGate, X = 176, Y = 198 };
        var mine1 = new Building { Id = 30, Owner = 1, Type = IronMine, X = 286, Y = 196 };
        var mine2 = new Building { Id = 31, Owner = 1, Type = Quarry, X = 294, Y = 202 };
        var buildings = new List<Building> { keep, enemy, gateE, gateW, mine1, mine2 };
        PaintW22Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        PaintW22Gate(tiles, gateE, true, true);
        PaintW22Gate(tiles, gateW, true, true);
        PaintW22Rect(tiles, mine1.Id, mine1.X, mine1.Y, 4, 4, pathConn: 0, linkage: 0);
        PaintW22Rect(tiles, mine2.Id, mine2.X, mine2.Y, 6, 6, pathConn: 0, linkage: 0);

        var r1 = CreateW22BoxRing1(keep, 178, 224, 178, 224, 224, 200, GateEastWestMapper, 178, 200, GateEastWestMapper, read);
        foreach (var w in r1.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess))
            tiles[W22Key(w.X, w.Y)] = W22Wall(1);

        Wave22OrderSink sink;
        var cap = CreateW22Captain("The Copper Rider", keep, enemy, read, out sink);
        cap.shared = r1;
        cap.ringStage = 1;
        cap.enclosed = true;
        cap.peaceActive = false;
        cap.counts[StoneBarracks] = 1;
        cap.counts[Armoury] = 1;
        cap.counts[Market] = 1;
        cap.RefreshCurtain();

        var own = buildings.Where(b => b.Owner == 1).ToList();
        E.PlayStateReturnData hud = default(E.PlayStateReturnData);
        hud.gold = 950; hud.total_food = 42; hud.resources[GoodStone] = 260; hud.game_time = 66660;
        cap.nextResourceSurvey = 0;
        cap.SurveyResourcePerimeter(66660, &hud, own, buildings, new List<Soldier>());
        RequireW22(cap.resourcePerimeter != null && cap.ResourceOutpostStatus == OutpostRecipeStatus.FullRecipe,
            "5B: Sealed Ring 1 with gold=950, food=42, stone>=bill+25 must commit Tier B FullRecipe outpost");

        // Pause below 100g or 25f (Wave 2.4 post-seal build gate)
        E.PlayStateReturnData lowGoldHud = hud; lowGoldHud.gold = 99; lowGoldHud.total_food = 35;
        cap.nextResourceBuild = 0; sink.Clear();
        RequireW22(!cap.BuildFrontierResourcePerimeter(66720, &lowGoldHud, own, buildings, new List<Soldier>()),
            "5C: BuildFrontierResourcePerimeter must pause when gold < 100");

        E.PlayStateReturnData lowFoodHud = hud; lowFoodHud.gold = 350; lowFoodHud.total_food = 24;
        cap.nextResourceBuild = 0; sink.Clear();
        RequireW22(!cap.BuildFrontierResourcePerimeter(66780, &lowFoodHud, own, buildings, new List<Soldier>()),
            "5C: BuildFrontierResourcePerimeter must pause when food < 25");

        // Proceed cleanly at midgame wartime gold=150, food=28 (above 100g / 25f)
        E.PlayStateReturnData midHud = hud; midHud.gold = 150; midHud.total_food = 28;
        cap.nextResourceBuild = 0; sink.Clear();
        RequireW22(cap.BuildFrontierResourcePerimeter(66840, &midHud, own, buildings, new List<Soldier>()),
            "5D: BuildFrontierResourcePerimeter must issue build order at gold=150, food=28 (aligned 100g/25f build gate)");
    }
}
