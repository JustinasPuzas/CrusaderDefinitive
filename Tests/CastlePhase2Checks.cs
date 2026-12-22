using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class CastlePhase2Checks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: Castle Planning Phase 2 (<10ms/0B CastlePlanScratch, Ring 2 mfg + 3x3 lanes, Ring 3 natural-barrier min-cut + 0 ford walls + 400w<=73 cap, Back2Back (83,321) 28-cycle pinch rejection, single-owner belt + CRENAL=26 4-phase drag/0x200/Lookout guard + flush moat, and Ring 3 overflow pad fallback).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckCastlePhase2();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class Phase2OrderSink : INativeOrderSink
    {
        public readonly List<int> StartedMappers = new List<int>();
        public readonly List<int[]> MapActions = new List<int[]>(); // [mapper, x, y, constructingOnly?1:0, mouseState]

        public int GameAction(int action, int structureId, int value, int value2) { return 1; }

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
            StartedMappers.Clear();
            MapActions.Clear();
        }
    }

    internal static void CheckCastlePhase2()
    {
        CheckScratchZeroAllocAndUnder10msBenchmark();
        CheckRing2MinimalMfgAnd3x3Lanes();
        CheckRing3WeightedMinCutZeroFordWallsAnd400Cap();
        CheckBack2Back83321PinchPointOverflowRejection();
        CheckSingleOwnerBeltCrenel26NativeRulesAndFlushMoat();
        CheckImportAllowlistAndRing3OverflowFallback();
    }

    private static void RequireP2(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("CastlePhase2 check failed: " + reason);
    }

    private static int P2Key(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo P2Open(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = 0x00
        };
    }

    private static E.LogicDebugInfo P2Wall(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    // Calibrated DE 2.8.2 CRENAL=26 readback (b1cba4cf):
    // structure_layer == 0, logic_layer & 0x200 and & 0x100 set, height == dh + 98, wall_gfx_layer == 0/1.
    private static E.LogicDebugInfo P2Crenel(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 56,
            structure_layer = 0,
            height_layer = height + 98, default_height_layer = height,
            wall_gfx_layer = 0, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8300 // 0x8000 | 0x200 (Crenel) | 0x100 (Wall)
        };
    }

    private static E.LogicDebugInfo P2River()
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = 0, default_height_layer = 0,
            logic_layer = 0x100000
        };
    }

    private static E.LogicDebugInfo P2Ford(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x200000
        };
    }

    private static E.LogicDebugInfo P2Cliff(int height = 40)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x0080
        };
    }

    private static E.LogicDebugInfo P2Rock(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x0400
        };
    }

    private static E.LogicDebugInfo P2Stair(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 32, default_height_layer = height,
            wall_gfx_layer = 2,
            logic_layer = 0x8000
        };
    }

    private static void PaintP2Block(Dictionary<int, E.LogicDebugInfo> tiles, int structureId, int x0, int y0, int w, int h, int height = 8)
    {
        for (int dx = 0; dx < w; dx++)
            for (int dy = 0; dy < h; dy++)
                tiles[P2Key(x0 + dx, y0 + dy)] = new E.LogicDebugInfo {
                    structure_layer = structureId, path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = height, default_height_layer = height, logic_layer = 0x8000
                };
    }

    private static void PaintP2Gate(Dictionary<int, E.LogicDebugInfo> tiles, Building gate, bool ew, int height = 8)
    {
        int cx = gate.X + 2, cy = gate.Y + 2;
        for (int dx = -2; dx <= 2; dx++)
            for (int dy = -2; dy <= 2; dy++)
            {
                bool lane = ew ? dy == 0 : dx == 0;
                tiles[P2Key(cx + dx, cy + dy)] = new E.LogicDebugInfo {
                    structure_layer = gate.Id, path_connection_layer = 1,
                    path_linkage_layer = lane ? (ew ? (0x04 | 0x40) : (0x01 | 0x10)) : 255,
                    height_layer = height + 90, default_height_layer = height, wall_gfx_layer = 1, logic_layer = 0x8000
                };
            }
    }

    private static Captain CreatePhase2Captain(string lord, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, out Phase2OrderSink sink)
    {
        sink = new Phase2OrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) =>
            typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(cap, val);
        set("seat", keep.Owner);
        set("opponents", new HashSet<int> { enemyKeep.Owner });
        set("alliedLords", new HashSet<int>());
        set("frontierName", lord);
        set("specialty", FrontierLords.Role(lord));
        set("frontierBuilders", new[] { keep.Owner });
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
        set("counts", new Dictionary<int, int>());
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
        set("frontierRoster", new Dictionary<int, int>());
        set("frontierHireFloor", new Dictionary<int, int>());
        set("frontierHireTick", new Dictionary<int, int>());
        set("frontierHomeGuard", new HashSet<uint>());
        set("frontierColumn", new HashSet<uint>());
        set("batteryScreen", new HashSet<uint>());
        set("breachParty", new HashSet<uint>());
        set("resourcePatrol", new HashSet<uint>());
        set("reliefParty", new HashSet<uint>());
        set("reliefHomeGuard", new HashSet<uint>());
        set("towerWatch", new HashSet<uint>());
        set("castleFlank", new HashSet<uint>());
        set("castlePosting", new HashSet<uint>());
        set("gateCompany", new HashSet<uint>());
        set("raidTroops", new HashSet<uint>());
        set("raidScreen", new HashSet<uint>());
        set("siegeCoverTroops", new HashSet<uint>());
        set("frontierDiggers", new HashSet<uint>());
        set("frontierMoat", new List<MoatCell>());
        set("moatRejectedUntil", new Dictionary<int, int>());
        set("nextWidthTrial", new Dictionary<int, int>());
        set("observedWallCourses", new HashSet<int>());
        set("observedCrenelCourses", new HashSet<int>());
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
        set("placement", new Random(502));
        set("mapperAvailable", new Func<int, bool>(m => true));
        set("readScore", new Func<E.multiplayer_stats_export>(() => default(E.multiplayer_stats_export)));
        cap.mapMin = 0;
        cap.mapMax = 800;
        return cap;
    }

    // =========================================================================
    // 1. Zero-Alloc CastlePlanScratch Benchmark (< 10 ms planning & 0 B GC)
    // =========================================================================
    private static void CheckScratchZeroAllocAndUnder10msBenchmark()
    {
        RequireP2(CastlePlanScratch.MaxW == 280, "MaxW must be 280");
        RequireP2(CastlePlanScratch.MaxNodes == 19602, "MaxNodes must be 19602");
        RequireP2(CastlePlanScratch.MaxEdges == 196020, "MaxEdges must be 196020");
        RequireP2(CastlePlanScratch.MaxSectors == 324, "MaxSectors must be 324");
        long estBytes = CastlePlanScratch.EstimatedMemoryBytes;
        RequireP2(estBytes >= 3500000 && estBytes <= 6000000,
            "EstimatedMemoryBytes should be ~4.5 MB (got " + estBytes + " B)");

        // Deterministic (Score, X, Y, Id/Serial) tie-breaking check
        RequireP2(CastlePlanScratch.DeterministicCompare(10, 5, 5, 1, 20, 1, 1, 1) < 0, "score must take priority");
        RequireP2(CastlePlanScratch.DeterministicCompare(10, 4, 9, 9, 10, 5, 1, 1) < 0, "X must break score ties");
        RequireP2(CastlePlanScratch.DeterministicCompare(10, 5, 4, 9, 10, 5, 5, 1) < 0, "Y must break X ties");
        RequireP2(CastlePlanScratch.DeterministicCompare(10, 5, 5, 1, 10, 5, 5, 2) < 0, "Id must break Y ties");
        RequireP2(CastlePlanScratch.DeterministicCompare(10, 5, 5, 1u, 10, 5, 5, 2u) < 0, "Serial must break Y ties");

        var scratch = new CastlePlanScratch();
        const int w = 248, h = 248, kx = 124, ky = 124;
        scratch.ClearWindow(w, h);
        for (int ly = 0; ly < h; ly++)
        {
            int ro = ly * w;
            for (int lx = 0; lx < w; lx++)
            {
                int i = ro + lx;
                if (lx < 4 || lx >= w - 4 || ly < 4 || ly >= h - 4)
                {
                    scratch.TerrainFlags[i] = CastlePlanScratch.FlagBarrier;
                    continue;
                }
                // Add realistic river on east (lx == 206..210) with a ford at ly == 118..130, and cliff on north (ly == 30..34)
                if (lx >= 206 && lx <= 210)
                {
                    if (ly >= 118 && ly <= 130)
                        scratch.TerrainFlags[i] = (ushort)(CastlePlanScratch.FlagConn | CastlePlanScratch.FlagFord | CastlePlanScratch.FlagUnbuildWalk);
                    else
                        scratch.TerrainFlags[i] = CastlePlanScratch.FlagBarrier;
                    continue;
                }
                if (ly >= 30 && ly <= 34 && lx >= 40 && lx <= 200)
                {
                    scratch.TerrainFlags[i] = CastlePlanScratch.FlagBarrier;
                    continue;
                }
                ushort fl = (ushort)(CastlePlanScratch.FlagConn | CastlePlanScratch.FlagBuildable |
                    CastlePlanScratch.FlagBuildableWall | CastlePlanScratch.FlagDiggableDry | CastlePlanScratch.FlagDiggableAny);
                if (lx >= 60 && lx <= 66 && ly >= 165 && ly <= 171) fl |= CastlePlanScratch.FlagResource;
                scratch.TerrainFlags[i] = fl;

                int dg = Math.Max(Math.Abs(lx - kx), Math.Abs(ly - ky));
                if (dg <= 105) scratch.DomainMask[i] = 1;
                if (dg <= 17) scratch.R1Mask[i] = 1;
            }
        }

        int r2w = 0, r3w = 0, r3n = 0, cr = 0, fm = 0, ov = 0, rej = 0;
        // JIT warmup
        for (int i = 0; i < 3; i++)
            scratch.RunCoreSolveBenchmark(w, h, 100, 100, kx, ky, false, out r2w, out r3w, out r3n, out cr, out fm, out ov, out rej);

        int baselineR2 = r2w, baselineR3 = r3w, baselineOv = ov;
        const int runs = 15;
        var times = new double[runs];
        var sw = new Stopwatch();
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        int g0b = GC.CollectionCount(0), g1b = GC.CollectionCount(1), g2b = GC.CollectionCount(2);
        long memBefore = GC.GetTotalMemory(false);

        for (int r = 0; r < runs; r++)
        {
            sw.Restart();
            scratch.RunCoreSolveBenchmark(w, h, 100, 100, kx, ky, false, out r2w, out r3w, out r3n, out cr, out fm, out ov, out rej);
            sw.Stop();
            times[r] = sw.Elapsed.TotalMilliseconds;
            RequireP2(r2w == baselineR2 && r3w == baselineR3 && ov == baselineOv,
                "CastlePlanScratch solve must be 100% deterministic across repeated runs");
        }
        long memAfter = GC.GetTotalMemory(false);
        int g0a = GC.CollectionCount(0), g1a = GC.CollectionCount(1), g2a = GC.CollectionCount(2);
        Array.Sort(times);
        double medianMs = times[runs / 2];
        double p95Ms = times[(int)(runs * 0.95)];
        long allocDelta = memAfter - memBefore;

        Console.WriteLine("BENCH CastlePlanScratch (248x248 R2+R3+Belt+28CycleOvfl): median=" +
            medianMs.ToString("F2") + " ms, p95=" + p95Ms.ToString("F2") + " ms | GC=" +
            (g0a - g0b) + "/" + (g1a - g1b) + "/" + (g2a - g2b) + " alloc=" + allocDelta +
            " B | R2w=" + r2w + " R3w=" + r3w + " nat=" + r3n + " crenel=" + cr + " flushMoat=" + fm + " ovfl=" + ov);

        RequireP2(medianMs < 10.0, "CastlePlanScratch core solve median must be < 10 ms (got " + medianMs.ToString("F2") + " ms)");
        RequireP2(g0a == g0b && g1a == g1b && g2a == g2b && allocDelta == 0,
            "CastlePlanScratch core solve must allocate 0 B (GC=" + (g0a - g0b) + "/" + (g1a - g1b) + "/" + (g2a - g2b) + ", alloc=" + allocDelta + " B)");
        RequireP2(r2w > 0 && r3w > 0 && r3n > 0 && cr > 0 && flushMoatCentersPositive(fm) && ov > 0,
            "Core solve must produce non-empty R2/R3 walls, natural barriers, crenels, flush moats, and overflow pads");

        // Steady-state 1,000-tick per-tick clearance + reservation benchmark: 0 B/tick GC!
        var foeX = new[] { 40, 110, 180, 210, 90, 150 };
        var foeY = new[] { 55, 130, 195, 75, 165, 120 };
        var foeSiege = new byte[] { 0, 1, 0, 0, 1, 0 };
        for (int i = 0; i < 10; i++) scratch.RunClearanceAndReservationTick(i, 257, 247, foeX, foeY, foeSiege, 6);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        int tg0b = GC.CollectionCount(0), tg1b = GC.CollectionCount(1), tg2b = GC.CollectionCount(2);
        long tmb = GC.GetTotalMemory(false);
        int acc = 0;
        sw.Restart();
        for (int tk = 0; tk < 1000; tk++)
            acc += scratch.RunClearanceAndReservationTick(tk * 10, 257, 247, foeX, foeY, foeSiege, 6);
        sw.Stop();
        long tma = GC.GetTotalMemory(false);
        int tg0a = GC.CollectionCount(0), tg1a = GC.CollectionCount(1), tg2a = GC.CollectionCount(2);
        Console.WriteLine("BENCH SteadyState (1000 ticks, 324 sectors): avg=" +
            (sw.Elapsed.TotalMilliseconds / 1000.0).ToString("F4") + " ms/tick | GC=" +
            (tg0a - tg0b) + "/" + (tg1a - tg1b) + "/" + (tg2a - tg2b) + " alloc=" + (tma - tmb) + " B | sum=" + acc);
        RequireP2(tg0a == tg0b && tg1a == tg1b && tg2a == tg2b && (tma - tmb) == 0,
            "Steady-state per-tick loop must allocate 0 B/tick (alloc=" + (tma - tmb) + " B)");
    }

    private static bool flushMoatCentersPositive(int fm) { return fm > 0; }

    // =========================================================================
    // 2. Minimal Ring 2 Manufacturing Enclosure + 3x3 Inter-Ring Lanes
    // =========================================================================
    private static void CheckRing2MinimalMfgAnd3x3Lanes()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 260 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintP2Block(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        var sp1 = new Building { Id = 10, Owner = 1, Type = Stockpile, X = keep.X + 8, Y = keep.Y + 2 };
        PaintP2Block(tiles, sp1.Id, sp1.X, sp1.Y, 4, 4);
        // Add a river + ford along x = 315 to verify Ring 2 snaps safely and places 0 walls on fords
        for (int y = 200; y <= 340; y++)
            for (int dx = 0; dx < 3; dx++)
                tiles[P2Key(315 + dx, y)] = (y >= 256 && y <= 268) ? P2Ford() : P2River();
        var buildings = new List<Building> { keep, enemyKeep, sp1 };
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(P2Key(x, y), out t) ? t : P2Open();
        };

        var scratch = new CastlePlanScratch();
        var r1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemyKeep, buildings, read, 800);
        RequireP2(r1 != null && r1.Ring1Info != null, "PlanRing1 fixture failed");

        var r2 = TeamEnclosure.PlanRing2(new List<Building> { keep }, enemyKeep, buildings, read, r1, scratch, 800);
        RequireP2(r2 != null && r2.Ring2Info != null && r2.BeltInfo != null, "PlanRing2 must succeed on open+river terrain");
        var info = r2.Ring2Info;
        RequireP2(info.ManufacturingPads.Count == 12,
            "Ring 2 must reserve 12 5x5 manufacturing pads/lord (got " + info.ManufacturingPads.Count + ")");
        RequireP2(info.TowerCount >= 3 && info.TowerCount <= 5,
            "Ring 2 must place 3-5 +2 projecting towers (got " + info.TowerCount + ")");
        RequireP2(info.VerifiedStairs == info.TowerCount,
            "All Ring 2 projecting towers must have verified TeamEnclosure:502-520 stairs");
        RequireP2(info.FordWallCount == 0, "Ring 2 must place 0 walls on fords (got " + info.FordWallCount + ")");
        RequireP2(info.FailedDryRoutes == 0, "All Ring 2 3x3 dry access lanes must pass on exact all_masonry (failed=" + info.FailedDryRoutes + ")");

        // Verify all 12 manufacturing pads are 5x5, strictly outside R1 interior & R1 outward belt + 2, and non-overlapping
        foreach (var pad in info.ManufacturingPads)
        {
            RequireP2(pad.Size == 5, "Ring 2 manufacturing pad must be 5x5");
            for (int dx = 0; dx < 5; dx++)
                for (int dy = 0; dy < 5; dy++)
                {
                    int px = pad.TopLeftX + dx, py = pad.TopLeftY + dy;
                    RequireP2(!r1.ContainsInterior(px, py, 0), "R2 pad must lie outside R1 interior");
                    RequireP2(!r1.Ring1Info.OutwardBeltReserve.Contains(P2Key(px, py)), "R2 pad must lie outside R1 belt");
                    RequireP2(!r2.BeltInfo.MasonryTiles.Contains(P2Key(px, py)), "R2 pad must not overlap R2 masonry");
                }
        }
        // Verify zero R1 gate-outlet obstruction by any R2 wall/tower/stair
        foreach (var s in r2.Sites)
            RequireP2(!r1.BlocksGateOutlet(s.X, s.Y, s.TowerAccess),
                "R2 site mapper " + s.Mapper + " at " + s.X + "," + s.Y + " must not obstruct R1 gate outlet");
        // Verify Export/Import roundtrip preserves min-cut contour & normals
        string exported = r2.Export();
        var imported = TeamEnclosure.Import(exported, new List<Building> { keep });
        RequireP2(imported.Export() == exported, "Min-cut Ring 2 Export/Import must round-trip losslessly");
        RequireP2(imported.ContainsInterior(keep.X + 3, keep.Y + 3, 1), "Imported Ring 2 must retain non-rectangular interior");
    }

    // =========================================================================
    // 3. Max-Area Ring 3 Weighted Min-Cut + 0 Ford Walls + 400x400 Cap <= 73
    // =========================================================================
    private static void CheckRing3WeightedMinCutZeroFordWallsAnd400Cap()
    {
        // 3A. 800-wide map with river, wide ford band, cliffs, rocks, and mineral deposits
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 260 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintP2Block(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        // River + ford band across the east border (x = 340..344, ford at y = 250..270)
        for (int y = 160; y <= 360; y++)
            for (int dx = 0; dx < 5; dx++)
                tiles[P2Key(340 + dx, y)] = (y >= 250 && y <= 270) ? P2Ford() : P2River();
        // North cliff barrier at y = 175..178
        for (int x = 160; x <= 350; x++)
            for (int dy = 0; dy < 4; dy++)
                tiles[P2Key(x, 175 + dy)] = P2Cliff();
        // West rock ridge at x = 170..173
        for (int y = 175; y <= 350; y++)
            for (int dx = 0; dx < 4; dx++)
                tiles[P2Key(170 + dx, y)] = P2Rock();
        var buildings = new List<Building> { keep, enemyKeep };
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(P2Key(x, y), out t) ? t : P2Open();
        };

        var scratch = new CastlePlanScratch();
        var r1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemyKeep, buildings, read, 800);
        var r2 = TeamEnclosure.PlanRing2(new List<Building> { keep }, enemyKeep, buildings, read, r1, scratch, 800);
        var r3 = TeamEnclosure.PlanRing3(new List<Building> { keep }, enemyKeep, buildings, read, r1, r2, scratch, 800);
        RequireP2(r3 != null && r3.Ring3Info != null && r3.BeltInfo != null, "PlanRing3 must succeed on 800-wide natural-barrier map");
        var r3i = r3.Ring3Info;
        RequireP2(r3i.MaxRadiusUsed == 105, "800-wide R3_max must be 105 (got " + r3i.MaxRadiusUsed + ")");
        RequireP2(r3i.NaturalBarrierTiles > 50, "Ring 3 weighted min-cut must leverage natural barriers (got " + r3i.NaturalBarrierTiles + ")");
        RequireP2(r3i.FordWallCount == 0, "Ring 3 must place 0 walls on fords (got " + r3i.FordWallCount + ")");
        // Independently verify EVERY single planned R3 wall/crenel/tower tile has 0 ford bits!
        foreach (int mk in r3.BeltInfo.MasonryTiles)
            RequireP2((read(mk / GameWorld.NativeWidth, mk % GameWorld.NativeWidth).logic_layer & 0x200000) == 0,
                "Independent ford audit failed: masonry placed on ford at " + (mk / GameWorld.NativeWidth) + "," + (mk % GameWorld.NativeWidth));
        RequireP2(r3i.FailedDryRoutes == 0, "Ring 3 3x3 dry access lanes must pass (failed=" + r3i.FailedDryRoutes + ")");
        RequireP2(r3i.OverflowPads.Count >= 10, "Ring 3 must allocate connected 6x6 overflow pads (got " + r3i.OverflowPads.Count + ")");
        RequireP2(r3i.LostInteriorFreeTiles == 0, "Ring 3 overflow pads must lose 0 interior free tiles (got " + r3i.LostInteriorFreeTiles + ")");

        // 3B. Calibrated DE 2.8.2 400x400 map wall radius cap <= 73 (b1cba4cf: dx=73 ok, dx=74 refused!)
        var keep400 = new Building { Id = 1, Owner = 1, Type = 41, X = 120, Y = 120 };
        var enemy400 = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 320 };
        var tiles400 = new Dictionary<int, E.LogicDebugInfo>();
        PaintP2Block(tiles400, keep400.Id, keep400.X, keep400.Y, 8, 8);
        var b400 = new List<Building> { keep400, enemy400 };
        Func<int, int, E.LogicDebugInfo> read400 = (x, y) => {
            if (x < 0 || y < 0 || x >= 400 || y >= 400) return new E.LogicDebugInfo { logic_layer = 0x10 };
            E.LogicDebugInfo t;
            return tiles400.TryGetValue(P2Key(x, y), out t) ? t : P2Open();
        };
        var r1_400 = TeamEnclosure.PlanRing1(new List<Building> { keep400 }, enemy400, b400, read400, 400);
        var r2_400 = TeamEnclosure.PlanRing2(new List<Building> { keep400 }, enemy400, b400, read400, r1_400, scratch, 400);
        var r3_400 = TeamEnclosure.PlanRing3(new List<Building> { keep400 }, enemy400, b400, read400, r1_400, r2_400, scratch, 400);
        RequireP2(r3_400 != null && r3_400.Ring3Info != null && r3_400.BeltInfo != null, "PlanRing3 must succeed on 400x400 map");
        RequireP2(r3_400.Ring3Info.MaxRadiusUsed == 73,
            "400x400 R3_max must equal calibrated WallRadiusCap400=73 (got " + r3_400.Ring3Info.MaxRadiusUsed + ")");
        foreach (var s in r3_400.Sites)
            RequireP2(Math.Abs(s.X - keep400.X) <= 73 && Math.Abs(s.Y - keep400.Y) <= 73,
                "400x400 R3 site at " + s.X + "," + s.Y + " exceeded calibrated radius cap 73 from keep " + keep400.X + "," + keep400.Y);
        RequireP2(r3_400.BeltInfo.MasonryTiles.Count > 0, "400x400 R3 BeltInfo.MasonryTiles must be populated");
        foreach (int mk in r3_400.BeltInfo.MasonryTiles)
        {
            int mx = mk / GameWorld.NativeWidth, my = mk % GameWorld.NativeWidth;
            RequireP2(Math.Abs(mx - keep400.X) <= 73 && Math.Abs(my - keep400.Y) <= 73,
                "400x400 R3 BeltInfo masonry tile at " + mx + "," + my + " (role=" + r3_400.WallBeltRoleAt(mx, my) +
                ") exceeded calibrated WallRadiusCap400=73 from keep " + keep400.X + "," + keep400.Y);
        }
        if (r2_400 != null && r2_400.BeltInfo != null)
        {
            foreach (int mk in r2_400.BeltInfo.MasonryTiles)
            {
                int mx = mk / GameWorld.NativeWidth, my = mk % GameWorld.NativeWidth;
                RequireP2(Math.Abs(mx - keep400.X) <= 73 && Math.Abs(my - keep400.Y) <= 73,
                    "400x400 R2 BeltInfo masonry tile at " + mx + "," + my + " exceeded calibrated WallRadiusCap400=73");
            }
        }
        RequireP2(r3_400.BeltInfo.FlushMoatTiles.Count > 0,
            "400x400 R3 must retain flush moat tiles outside the <=73 masonry cap");

        // 3C. Regression check: asymmetric 6x6 Square Tower (113, [-3..2]) outward wrap ordering on +x/-x/+y/-y
        // MUST NEVER place RoleCrenel inside RoleCourse3, AND flush moat stays continuous past projecting wraps!
        var seenSquareDirs = new HashSet<string>();
        int flushMoatWrappedTowers = 0;
        Action<TeamEnclosure, string> auditTowerWraps = (ring, tag) =>
        {
            RequireP2(ring != null && ring.BeltInfo != null, tag + " must have BeltInfo");
            foreach (var tw in ring.Sites.Where(s => s.Mapper == SquareTowerMapper || s.Mapper == LookoutTowerMapper))
            {
                int ox = tw.OutX, oy = tw.OutY;
                if (ox == 0 && oy == 0) continue;
                int edge = tw.Mapper == LookoutTowerMapper ? 1 : ((ox > 0 || oy > 0) ? 2 : 3);
                bool seenCrenel = false;
                bool sawFlushMoat = false;
                for (int step = 0; step <= edge + 6; step++)
                {
                    int px = tw.X + step * ox, py = tw.Y + step * oy;
                    byte role = ring.WallBeltRoleAt(px, py);
                    if (step <= edge)
                    {
                        RequireP2(role == CastlePlanScratch.RoleTower,
                            tag + " tower " + tw.Mapper + " at " + tw.X + "," + tw.Y + " out=(" + ox + "," + oy +
                            ") step=" + step + " expected RoleTower, got " + role);
                    }
                    else
                    {
                        if (role == CastlePlanScratch.RoleCrenel) seenCrenel = true;
                        RequireP2(!(seenCrenel && role == CastlePlanScratch.RoleCourse3),
                            tag + " tower " + tw.Mapper + " at " + tw.X + "," + tw.Y + " out=(" + ox + "," + oy +
                            ") inverted RoleCrenel inside RoleCourse3 at step=" + step);
                        if (role == CastlePlanScratch.RoleFlushMoat) sawFlushMoat = true;
                    }
                }
                if (tw.Mapper == SquareTowerMapper)
                {
                    seenSquareDirs.Add(ox + "," + oy);
                    // On open ground immediately past [lo..hi], step edge+1 must never be RoleCrenel!
                    byte r1Step = ring.WallBeltRoleAt(tw.X + (edge + 1) * ox, tw.Y + (edge + 1) * oy);
                    RequireP2(r1Step != CastlePlanScratch.RoleCrenel,
                        tag + " Square Tower at " + tw.X + "," + tw.Y + " out=(" + ox + "," + oy +
                        ") placed RoleCrenel directly against tower edge (step=" + (edge + 1) + ")");
                }
                if (sawFlushMoat) flushMoatWrappedTowers++;
            }
        };
        auditTowerWraps(r2, "800w-East-R2");
        auditTowerWraps(r3, "800w-East-R3");

        // Second orientation (enemy to NW, open terrain on all 4 faces) to exercise all 4 cardinal directions (+x,-x,+y,-y)
        var keepOpen = new Building { Id = 1, Owner = 1, Type = 41, X = 380, Y = 380 };
        var enemyNW = new Building { Id = 2, Owner = 2, Type = 41, X = 120, Y = 120 };
        var openTiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintP2Block(openTiles, keepOpen.Id, keepOpen.X, keepOpen.Y, 8, 8);
        var bOpen = new List<Building> { keepOpen, enemyNW };
        Func<int, int, E.LogicDebugInfo> readOpen = (x, y) => {
            E.LogicDebugInfo t;
            return openTiles.TryGetValue(P2Key(x, y), out t) ? t : P2Open();
        };
        var r1Open = TeamEnclosure.PlanRing1(new List<Building> { keepOpen }, enemyNW, bOpen, readOpen, 800);
        var r2Open = TeamEnclosure.PlanRing2(new List<Building> { keepOpen }, enemyNW, bOpen, readOpen, r1Open, scratch, 800);
        var r3Open = TeamEnclosure.PlanRing3(new List<Building> { keepOpen }, enemyNW, bOpen, readOpen, r1Open, r2Open, scratch, 800);
        auditTowerWraps(r2Open, "800w-OpenNW-R2");
        auditTowerWraps(r3Open, "800w-OpenNW-R3");
        RequireP2(seenSquareDirs.Contains("1,0") || seenSquareDirs.Contains("0,1"),
            "Regression must exercise +x/+y asymmetric Square Tower faces (seen: " + string.Join(";", seenSquareDirs.ToArray()) + ")");
        RequireP2(seenSquareDirs.Contains("-1,0") || seenSquareDirs.Contains("0,-1"),
            "Regression must exercise -x/-y asymmetric Square Tower faces (seen: " + string.Join(";", seenSquareDirs.ToArray()) + ")");
        RequireP2(flushMoatWrappedTowers >= 4,
            "Flush moat must remain continuous outside projecting tower wraps (got " + flushMoatWrappedTowers + ")");
    }

    // =========================================================================
    // 4. Back2Back (83, 321) Pinch-Point 28-Cycle Overflow Rejection Repro
    // =========================================================================
    private static void CheckBack2Back83321PinchPointOverflowRejection()
    {
        // Reproduce the exact Back to Back S1 SW canyon geometry around (83, 321):
        //   - Window x0 = 52, y0 = 290, w = 80, h = 100 (covers x = 52..131, y = 290..389).
        //   - Main R3 interior in north/east (y = 295..320, x = 80..124) connects southward into the SW canyon
        //     through a 6-tile-wide throat at y = 321..326, x = 83..88 (bounded west by the NW diagonal cliff
        //     at x <= 82 and east by the ridge outcrop at x = 89..91, y = 322..328), widening below y = 327
        //     into the SW canyon chamber x = 64..88, y = 327..378!
        //   - Placing a 6x6 pad at (83, 321) covers x = 83..88, y = 321..326 and completely seals the throat!
        //   - The O(1) 28-cycle boundary-arc guard MUST detect arcs >= 2, run early-exit r3_int BFS,
        //     REJECT (83, 321), keep the canyon highway open, and achieve 0 lost interior free tiles &
        //     100% reachable canyon pads on the fully occupied layout!
        var scratch = new CastlePlanScratch();
        const int x0 = 52, y0 = 290, w = 80, h = 100;
        scratch.ClearWindow(w, h);
        var r3Int = new byte[w * h];
        var solidObs = new byte[w * h];
        var ovflExcl = new byte[w * h];

        for (int ly = 0; ly < h; ly++)
        {
            int wy = y0 + ly;
            int ro = ly * w;
            for (int lx = 0; lx < w; lx++)
            {
                int wx = x0 + lx;
                int i = ro + lx;
                bool open = false;
                // North/East open R3 interior plaza connected to keep
                if (wy >= 295 && wy <= 320 && wx >= 83 && wx <= 125) open = true;
                // Throat at y = 321..326: NW diagonal cliff blocks x < 83 (and x < 82 at 322..326),
                // East ridge blocks x = 89..91 at y = 322..328, leaving x = 83..88 (exact 6-tile choke!)
                // and an east bypass around the ridge is closed so x = 83..88 is the sole throat into the SW canyon.
                if (wy == 321 && wx >= 83 && wx <= 93) open = true;
                if (wy >= 322 && wy <= 326 && wx >= 83 && wx <= 88) open = true;
                if (wy == 327 && wx >= 77 && wx <= 88) open = true;
                // Wide SW canyon chamber below the choke (y = 328..378, x = 64..88)
                if (wy >= 328 && wy <= 378 && wx >= 64 && wx <= 88) open = true;

                if (open)
                {
                    scratch.TerrainFlags[i] = (ushort)(CastlePlanScratch.FlagConn | CastlePlanScratch.FlagBuildable |
                        CastlePlanScratch.FlagBuildableWall);
                    r3Int[i] = 1;
                }
                else
                {
                    scratch.TerrainFlags[i] = CastlePlanScratch.FlagBarrier;
                    solidObs[i] = 1;
                    ovflExcl[i] = 1;
                }
            }
        }
        // Keep the north plaza (y < 321) excluded from overflow pads so the scan hits (83, 321) first!
        for (int ly = 0; ly < h; ly++)
        {
            int wy = y0 + ly;
            if (wy >= 321) continue;
            int ro = ly * w;
            for (int lx = 0; lx < w; lx++) ovflExcl[ro + lx] = 1;
        }

        // Seed flood-fill from north plaza (100, 305)
        var seeds = new[] { (305 - y0) * w + (100 - x0) };
        int initialFree = scratch.FloodInteriorFreeGrid(w, h, r3Int, solidObs, seeds, 1);
        RequireP2(initialFree > 1500, "Back2Back canyon fixture must have connected north+SW canyon interior");
        var preFree = new byte[w * h];
        Buffer.BlockCopy(scratch.FreeGrid, 0, preFree, 0, w * h);

        int accepted, rejected, pinchCalls;
        scratch.AllocateConnectedOverflowPads(w, h, x0, y0, r3Int, ovflExcl, CastlePlanScratch.MaxOverflowPads,
            out accepted, out rejected, out pinchCalls);
        int lostFree = scratch.CountLostInteriorFreeTiles(w, h, r3Int, preFree, seeds, 1);

        bool choke83321Rejected = false;
        for (int c = 0; c < Math.Min(rejected, CastlePlanScratch.MaxRejectedChokes); c++)
            if (scratch.RejectedChokeX[c] == 83 && scratch.RejectedChokeY[c] == 321) choke83321Rejected = true;
        bool choke83321Accepted = false;
        int canyonAccepted = 0;
        for (int p = 0; p < accepted; p++)
        {
            if (scratch.OvflPadX[p] == 83 && scratch.OvflPadY[p] == 321) choke83321Accepted = true;
            if (scratch.OvflPadY[p] >= 327) canyonAccepted++;
        }

        RequireP2(choke83321Rejected && !choke83321Accepted,
            "28-cycle pinch guard MUST reject Back2Back choke (83, 321) (rejected=" + rejected + ", pinchCalls=" + pinchCalls + ")");
        RequireP2(pinchCalls >= 1, "28-cycle guard must invoke pinch-point BFS on articulation candidate (83, 321)");
        RequireP2(canyonAccepted >= 5, "SW canyon below choke must still accept connected 6x6 overflow pads (got " + canyonAccepted + ")");
        RequireP2(lostFree == 0, "Occupied canyon layout must lose 0 interior free tiles (got " + lostFree + ")");

        // Independent 4-way interior BFS on the simultaneously occupied final layout verifying EVERY accepted pad
        // retains at least one orthogonal dry interior approach tile from north plaza (100, 305)!
        var occ = new byte[w * h];
        Buffer.BlockCopy(solidObs, 0, occ, 0, w * h);
        for (int p = 0; p < accepted; p++)
        {
            int plx = scratch.OvflPadX[p] - x0, ply = scratch.OvflPadY[p] - y0;
            for (int dy = 0; dy < 6; dy++)
                for (int dx = 0; dx < 6; dx++) occ[(ply + dy) * w + (plx + dx)] = 1;
        }
        var vis = new byte[w * h];
        var q = new Queue<int>();
        vis[seeds[0]] = 1; q.Enqueue(seeds[0]);
        while (q.Count > 0)
        {
            int u = q.Dequeue();
            int ulx = u % w, uly = u / w;
            int[] nb = { ulx > 0 ? u - 1 : -1, ulx < w - 1 ? u + 1 : -1, uly > 0 ? u - w : -1, uly < h - 1 ? u + w : -1 };
            for (int d = 0; d < 4; d++)
            {
                int ni = nb[d];
                if (ni >= 0 && r3Int[ni] != 0 && occ[ni] == 0 && vis[ni] == 0) { vis[ni] = 1; q.Enqueue(ni); }
            }
        }
        for (int p = 0; p < accepted; p++)
        {
            int plx = scratch.OvflPadX[p] - x0, ply = scratch.OvflPadY[p] - y0;
            bool reachable = false;
            for (int k = 0; k < 6 && !reachable; k++)
            {
                if (ply > 0 && vis[(ply - 1) * w + (plx + k)] != 0) reachable = true;
                if (ply + 6 < h && vis[(ply + 6) * w + (plx + k)] != 0) reachable = true;
                if (plx > 0 && vis[(ply + k) * w + (plx - 1)] != 0) reachable = true;
                if (plx + 6 < w && vis[(ply + k) * w + (plx + 6)] != 0) reachable = true;
            }
            RequireP2(reachable, "Accepted SW canyon pad at " + scratch.OvflPadX[p] + "," + scratch.OvflPadY[p] + " is unreachable on occupied layout!");
        }
    }

    // =========================================================================
    // 5. Single-Owner Belt Lock, 2-3 Wall Courses, CRENAL=26 DE 2.8.2 Rules & Flush Moat
    // =========================================================================
    private static void CheckSingleOwnerBeltCrenel26NativeRulesAndFlushMoat()
    {
        // 5A. Calibrated DE 2.8.2 CRENAL=26 cost & 0x200 readback discrimination
        RequireP2(TeamEnclosure.HalfStoneCost(1) == 1 && TeamEnclosure.HalfStoneCost(2) == 1 &&
            TeamEnclosure.HalfStoneCost(10) == 5 && TeamEnclosure.HalfStoneCost(11) == 6,
            "CRENAL=26 / WALL=25 calibrated 0.5 stone/tile accumulator mismatch");
        var crenelTile = P2Crenel(1);
        var solidWallTile = P2Wall(1);
        RequireP2(TeamEnclosure.Wall(crenelTile), "Calibrated CRENAL=26 readback must satisfy TeamEnclosure.Wall(t) == true");
        RequireP2(TeamEnclosure.Crenel(crenelTile), "TeamEnclosure.Crenel must identify logic_layer & 0x200");
        RequireP2(!TeamEnclosure.SolidWall(crenelTile), "TeamEnclosure.SolidWall MUST exclude 0x200 crenels");
        RequireP2(TeamEnclosure.SolidWall(solidWallTile) && !TeamEnclosure.Crenel(solidWallTile),
            "Plain WALL=25 must satisfy SolidWall == true and Crenel == false");
        RequireP2(!OwnWall(crenelTile, 1) && OwnCrenel(crenelTile, 1),
            "Captain.OwnWall MUST exclude 0x200 crenels when counting C1-C3 wall courses!");

        // 5B. Full Ring 2 single-owner belt lock + staged C1 -> C2 -> C3 -> CRENAL=26 (4-phase StepMapTool drag)
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 260 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintP2Block(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        var buildings = new List<Building> { keep, enemyKeep };
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(P2Key(x, y), out t) ? t : P2Open();
        };

        Phase2OrderSink sink;
        var cap = CreatePhase2Captain("The Copper Rider", keep, enemyKeep, read, out sink);
        cap.SetPeaceMinutes(0);
        var r1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemyKeep, buildings, read, 800);
        var r2 = TeamEnclosure.PlanRing2(new List<Building> { keep }, enemyKeep, buildings, read, r1, cap.CastleScratch, 800);
        RequireP2(r2 != null && r2.BeltInfo != null && r2.HasPlannedWallBelt, "Ring 2 must have planned single-owner wall belt");

        var belt = r2.BeltInfo;
        RequireP2(belt.Course1Tiles.Count > 0 && belt.Course2Tiles.Count > 0 &&
            belt.Course3Tiles.Count > 0 && belt.CrenelTiles.Count > 0 && belt.FlushMoatTiles.Count > 0,
            "Single-owner belt must populate C1, C2, C3, CRENAL=26, and zero-gap FlushMoat tiles");

        // Zero pairwise conflict check across ALL single-owner belt roles, pads, and dry corridors!
        var roleSets = new[] {
            belt.TowerTiles, belt.Course1Tiles, belt.Course2Tiles, belt.Course3Tiles,
            belt.CrenelTiles, belt.FlushMoatTiles, r2.Ring2Info.DryCorridorTiles, r2.Ring2Info.ManufacturingPadTiles
        };
        for (int a = 0; a < roleSets.Length; a++)
            for (int b = a + 1; b < roleSets.Length; b++)
                RequireP2(!roleSets[a].Overlaps(roleSets[b]),
                    "Single-owner belt violation: set " + a + " overlapped set " + b);

        // Zero crenels adjacent to any planned Lookout Tower (110)!
        RequireP2(!belt.CrenelTiles.Overlaps(belt.LookoutAdjacentTiles),
            "DE 2.8.2 rule: CRENAL=26 must NEVER be planned directly adjacent to Lookout Tower (110)");

        // Stand up Ring 2 C1, gates, towers, and stairs
        int nextId = 500;
        foreach (var s in r2.Sites)
        {
            if (s.Mapper == WallMapper) tiles[P2Key(s.X, s.Y)] = P2Wall(1);
            else if (IsStoneGateMapper(s.Mapper))
            {
                var g = new Building { Id = nextId++, Owner = 1, Type = InnerGate, X = s.X - 2, Y = s.Y - 2 };
                buildings.Add(g);
                PaintP2Gate(tiles, g, s.Mapper == GateEastWestMapper);
            }
            else if (CastleTowerMapper(s.Mapper))
            {
                int span = s.Mapper == LookoutTowerMapper ? 3 : 6;
                int off = s.Mapper == LookoutTowerMapper ? 1 : 3;
                var tw = new Building { Id = nextId++, Owner = 1, Type = TowerStructureForMapper(s.Mapper), X = s.X - off, Y = s.Y - off };
                buildings.Add(tw);
                PaintP2Block(tiles, tw.Id, tw.X, tw.Y, span, span);
            }
            else if (s.Mapper == StairMapper) tiles[P2Key(s.X, s.Y)] = P2Stair();
        }
        cap.previousPerimeters.Add(r1);
        cap.shared = r2;
        cap.ringStage = 2;
        cap.enclosed = true;
        cap.curtain = r2.Sites.Select(LocalSite).ToList();
        foreach (var s in cap.curtain) s.Confirmed = true;
        cap.counts[Market] = 1;
        cap.counts[StoneBarracks] = 1;
        cap.counts[Armoury] = 1;

        // While C2/C3/CRENAL=26 are unbuilt, SafeMoatCell must protect belt masonry tiles and MoatWallFrontage
        // must NOT dig a flush moat prematurely over unbuilt outer courses!
        var sampleC2 = belt.Course2Sites[0];
        var sampleCr = belt.CrenelSites[0];
        var masonryList = cap.MoatMasonry().ToList();
        RequireP2(!cap.SafeMoatCell(sampleC2.X, sampleC2.Y, buildings, masonryList),
            "SafeMoatCell must forbid planned C2 belt tile");
        RequireP2(!cap.SafeMoatCell(sampleCr.X, sampleCr.Y, buildings, masonryList),
            "SafeMoatCell must forbid planned CRENAL=26 belt tile");

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 25000;
        hud.gold = 2000;
        hud.total_food = 90;
        hud.resources[GoodStone] = 150;

        // Stage 1: C2 (d=1) placed first via WallMapper=25
        cap.nextWidthSurvey = 0; cap.drawing = null; sink.Clear();
        RequireP2(cap.WidenFrontierWall(25000, &hud, buildings), "WidenFrontierWall must place C2 (d=1) after C1 seal + towers");
        RequireP2(cap.drawing != null && cap.drawing.Mapper == WallMapper &&
            belt.Course2Tiles.Contains(P2Key(cap.drawing.X, cap.drawing.Y)),
            "First belt thickening stage must place RoleCourse2 (WALL=25)");
        cap.drawing = null;

        // Paint all C2 standing -> Stage 2: C3 (d=2) placed next!
        foreach (var s in belt.Course2Sites) tiles[P2Key(s.X, s.Y)] = P2Wall(1);
        cap.nextWidthSurvey = 0; cap.nextWidthTrial.Clear(); sink.Clear();
        RequireP2(cap.WidenFrontierWall(25300, &hud, buildings), "WidenFrontierWall must place C3 (d=2) after C2 stands");
        RequireP2(cap.drawing != null && cap.drawing.Mapper == WallMapper &&
            belt.Course3Tiles.Contains(P2Key(cap.drawing.X, cap.drawing.Y)),
            "Second belt thickening stage must place RoleCourse3 (WALL=25)");
        cap.drawing = null;

        // Paint all C3 standing -> Stage 3: CRENAL=26 (d=3) placed via EXACT 4-phase StepMapTool drag!
        foreach (var s in belt.Course3Sites) tiles[P2Key(s.X, s.Y)] = P2Wall(1);
        cap.nextWidthSurvey = 0; cap.nextWidthTrial.Clear(); sink.Clear();
        RequireP2(cap.WidenFrontierWall(25600, &hud, buildings), "WidenFrontierWall must place CRENAL=26 (d=3) after C3 stands");
        RequireP2(cap.drawing != null && cap.drawing.Mapper == CrenelMapper &&
            belt.CrenelTiles.Contains(P2Key(cap.drawing.X, cap.drawing.Y)),
            "Third belt stage must place RoleCrenel (MAPPER_CRENAL=26)");
        RequireP2(sink.StartedMappers.Contains(CrenelMapper), "BeginMapTool(MAPPER_CRENAL=26) must be called");
        // Drive DrawWall() 4 ticks and verify exact 4-phase StepMapTool drag (mouse = 0, 1, 2, 3; constructingOnly = true)!
        int crenelX = cap.drawing.X, crenelY = cap.drawing.Y;
        for (int phase = 0; phase < 4; phase++) cap.DrawWall();
        RequireP2(cap.drawing == null, "4-phase CRENAL=26 drag must complete cleanly in 4 ticks");
        RequireP2(sink.MapActions.Count == 4, "CRENAL=26 MUST execute exact 4-phase StepMapTool drag (got " + sink.MapActions.Count + " actions)");
        for (int phase = 0; phase < 4; phase++)
        {
            var act = sink.MapActions[phase];
            RequireP2(act[0] == CrenelMapper && act[1] == crenelX && act[2] == crenelY && act[3] == 1 && act[4] == phase,
                "CRENAL=26 drag phase " + phase + " mismatch: mapper=" + act[0] + " mouse=" + act[4]);
        }

        // Verify CRENAL=26 readback observation (logic_layer & 0x200)
        tiles[P2Key(crenelX, crenelY)] = P2Crenel(1);
        cap.nextWidthSurvey = 0; cap.WidenFrontierWall(26000, &hud, buildings);
        RequireP2(cap.ObservedCrenelCourses.Contains(P2Key(crenelX, crenelY)),
            "Completed CRENAL=26 tile (logic_layer & 0x200) must be recorded in ObservedCrenelCourses");
        cap.drawing = null;

        // 5C. Verify DE 2.8.2 CRENAL=26 refusal & acceptance guards explicitly:
        //   - Standalone tile -> REFUSED
        RequireP2(!cap.CrenelCourseClear(150, 150, buildings, null), "Standalone CRENAL=26 must be refused");
        //   - 1-tile gap from wall -> REFUSED
        tiles[P2Key(160, 160)] = P2Wall(1);
        RequireP2(!cap.CrenelCourseClear(162, 160, buildings, null), "CRENAL=26 with 1-tile gap must be refused");
        //   - Over existing wall -> REFUSED
        RequireP2(!cap.CrenelCourseClear(160, 160, buildings, null), "CRENAL=26 over existing wall must be refused");
        //   - Adjacent to C1-C3 wall -> ACCEPTED
        RequireP2(cap.CrenelCourseClear(161, 160, buildings, null), "CRENAL=26 adjacent to solid wall must succeed");
        //   - Chained CRENAL=26 -> ACCEPTED
        tiles[P2Key(161, 160)] = P2Crenel(1);
        RequireP2(cap.CrenelCourseClear(162, 160, buildings, null), "Chained CRENAL=26 adjacent to standing crenel must succeed");
        //   - Directly adjacent to Lookout Tower (110) -> REFUSED!
        var lookoutB = new Building { Id = nextId++, Owner = 1, Type = LookoutTower, X = 170, Y = 170 };
        buildings.Add(lookoutB);
        PaintP2Block(tiles, lookoutB.Id, lookoutB.X, lookoutB.Y, 3, 3);
        tiles[P2Key(174, 171)] = P2Wall(1); // Wall 1 tile east of lookout -> (173,171) is adjacent to BOTH wall and lookout!
        RequireP2(!cap.CrenelCourseClear(173, 171, buildings, null),
            "DE 2.8.2 rule: CRENAL=26 directly adjacent to Lookout Tower (110) MUST be refused");
        //   - Adjacent to Stone Gate (144) -> ACCEPTED (outside gate road)
        var gateB = new Building { Id = nextId++, Owner = 1, Type = InnerGate, X = 185, Y = 185 };
        buildings.Add(gateB);
        PaintP2Gate(tiles, gateB, false);
        RequireP2(cap.HasCrenelSupportNeighbor(190, 187, buildings), "CRENAL=26 must recognize Stone Gate (144) as valid support neighbor");

        // 5D. Once all Crenels stand at d=3, zero-gap flush moat at d=5 (3x3 brush [d=4..6]) passes MoatWallFrontage & SafeMoatPatch!
        foreach (var s in belt.CrenelSites) tiles[P2Key(s.X, s.Y)] = P2Crenel(1);
        bool foundFlushMoatAgainstCrenel = false;
        foreach (int centerKey in belt.FlushMoatCenters)
        {
            int mx = centerKey / GameWorld.NativeWidth, my = centerKey % GameWorld.NativeWidth;
            if (cap.MoatWallFrontage(mx, my) != null && cap.SafeMoatPatch(mx, my, buildings, masonryList))
            {
                foundFlushMoatAgainstCrenel = true;
                break;
            }
        }
        RequireP2(foundFlushMoatAgainstCrenel,
            "Zero-gap flush moat (d=5 center, 3x3 brush d=4..6) MUST anchor directly flush against C3 + CRENAL=26 (0-tile gap, no d=4 dry bank!)");
    }

    // =========================================================================
    // 6. Import Mapper Allowlist & Automatic Late-Game Ring 3 Overflow Fallback
    // =========================================================================
    private static void CheckImportAllowlistAndRing3OverflowFallback()
    {
        // 6A. TeamEnclosure.Import mapper allowlist (25, 26, 27, 105, 110, 113, 114, 144, 145, 146, 147; refuses 35!)
        int[] expectedAllowed = { 25, 26, 27, 105, 110, 113, 114, 144, 145, 146, 147 };
        foreach (int m in expectedAllowed)
            RequireP2(TeamEnclosure.IsAllowedImportMapper(m), "Import allowlist must permit mapper " + m);
        RequireP2(!TeamEnclosure.IsAllowedImportMapper(35), "Import allowlist must reject refused MAPPER_CRENAL2=35");

        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 260 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintP2Block(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        var buildings = new List<Building> { keep, enemyKeep };
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(P2Key(x, y), out t) ? t : P2Open();
        };

        var r1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemyKeep, buildings, read, 800);
        // Add a CRENAL=26, DRAWBRIDGE=105, ROUND_TOWER=114, and LARGE_GATE=146 site to verify Import() round-trip!
        r1.Sites.Add(new TeamEnclosure.Site { X = keep.X + 20, Y = keep.Y, Mapper = TeamEnclosure.CrenelMapper });
        r1.Sites.Add(new TeamEnclosure.Site { X = keep.X + 21, Y = keep.Y, Mapper = TeamEnclosure.DrawbridgeMapper });
        r1.Sites.Add(new TeamEnclosure.Site { X = keep.X + 22, Y = keep.Y, Mapper = TeamEnclosure.RoundTowerMapper });
        r1.Sites.Add(new TeamEnclosure.Site { X = keep.X + 23, Y = keep.Y, Mapper = TeamEnclosure.LargeGateNSMapper });
        var rt = TeamEnclosure.Import(r1.Export(), new List<Building> { keep });
        RequireP2(rt.Sites.Any(s => s.Mapper == 26) && rt.Sites.Any(s => s.Mapper == 105) &&
            rt.Sites.Any(s => s.Mapper == 114) && rt.Sites.Any(s => s.Mapper == 146),
            "TeamEnclosure.Import must round-trip CRENAL=26, DRAWBRIDGE=105, ROUND_TOWER=114, and LARGE_GATE=146");

        // 6B. Automatic Ring 3 connected 6x6 overflow pad spillover when Ring 2 fills up!
        Phase2OrderSink sink;
        var cap = CreatePhase2Captain("The Copper Rider", keep, enemyKeep, read, out sink);
        cap.SetPeaceMinutes(0);
        var cleanR1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemyKeep, buildings, read, 800);
        var scratchRef = cap.CastleScratch;
        var r2 = TeamEnclosure.PlanRing2(new List<Building> { keep }, enemyKeep, buildings, read, cleanR1, cap.CastleScratch, 800);
        var r3 = TeamEnclosure.PlanRing3(new List<Building> { keep }, enemyKeep, buildings, read, cleanR1, r2, cap.CastleScratch, 800);
        RequireP2(object.ReferenceEquals(scratchRef, cap.CastleScratch),
            "CastleScratch must be allocated once per lord and reused across Ring 2 and Ring 3");
        RequireP2(r2 != null && r3 != null && r3.Ring3Info != null && r3.Ring3Info.OverflowPads.Count >= 10,
            "Ring 2 & Ring 3 fixtures must be valid with connected overflow pads");

        cap.previousPerimeters.Add(cleanR1);
        cap.previousPerimeters.Add(r2);
        cap.shared = r3;
        cap.ringStage = 3;
        cap.enclosed = true;

        // First: while Ring 2 has open 5x5 pads, manufacturing places inside Ring 2!
        int bx = keep.X, by = keep.Y;
        var bakeryPlan = new Plan("bakery", 12, 40);
        RequireP2(cap.LayerPlacement(bakeryPlan, buildings, ref bx, ref by),
            "LayerPlacement must place bakery inside Ring 2 while Ring 2 has open pads");
        RequireP2(r2.ContainsInterior(bx, by, 1),
            "While Ring 2 has open manufacturing pads, bakery must go into Ring 2 (got " + bx + "," + by + ")");

        // Now fill ALL of Ring 2's interior so every Ring 2 pad and Ring 2 interior slot is occupied!
        int bId = 900;
        int r2MinX = r2.Sites.Min(s => s.X), r2MaxX = r2.Sites.Max(s => s.X);
        int r2MinY = r2.Sites.Min(s => s.Y), r2MaxY = r2.Sites.Max(s => s.Y);
        for (int x = r2MinX; x <= r2MaxX; x++)
            for (int y = r2MinY; y <= r2MaxY; y++)
            {
                if (!r2.ContainsInterior(x, y, 0) || cleanR1.ContainsInterior(x, y, 0)) continue;
                tiles[P2Key(x, y)] = new E.LogicDebugInfo {
                    structure_layer = bId, path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = 8, default_height_layer = 8, logic_layer = 0x8000
                };
            }
        foreach (var pad in r2.Ring2Info.ManufacturingPads)
            buildings.Add(new Building { Id = bId++, Owner = 1, Type = Bakery, X = pad.TopLeftX, Y = pad.TopLeftY });

        // Now spill late-game mill, bakery, and fletcher -> MUST automatically land on Ring 3 connected 6x6 overflow pads!
        foreach (string mfgName in new[] { "mill", "bakery", "fletcher" })
        {
            int ox = keep.X, oy = keep.Y;
            var mfgPlan = new Plan(mfgName, 12, 60);
            RequireP2(cap.LayerPlacement(mfgPlan, buildings, ref ox, ref oy),
                "When Ring 2 fills up, " + mfgName + " must spill into Ring 3 connected overflow pads");
            RequireP2(r3.ContainsInterior(ox, oy, 2) && !r2.ContainsInterior(ox, oy, 0),
                mfgName + " spillover at " + ox + "," + oy + " must sit inside Ring 3 exterior of Ring 2");
            RequireP2(r3.Ring3Info.OverflowPads.Any(p => p.X == ox && p.Y == oy),
                mfgName + " spillover at " + ox + "," + oy + " must use a connected Ring 3 6x6 overflow pad");
            RequireP2(!cap.ExteriorFallbackServices.Contains(mfgName),
                mfgName + " must spill into protected Ring 3 overflow pads BEFORE exterior fallback");
        }

        // 6C. Verify GrowFrontier 3-ring progression (ringStage 1 -> 2 -> 3) end-to-end reusing single CastleScratch!
        var gTiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintP2Block(gTiles, keep.Id, keep.X, keep.Y, 8, 8);
        var gBuildings = new List<Building> { keep, enemyKeep };
        Func<int, int, E.LogicDebugInfo> gRead = (x, y) => {
            E.LogicDebugInfo t;
            return gTiles.TryGetValue(P2Key(x, y), out t) ? t : P2Open();
        };
        Phase2OrderSink gSink;
        var gCap = CreatePhase2Captain("The Copper Rider", keep, enemyKeep, gRead, out gSink);
        gCap.SetPeaceMinutes(0);
        gCap.EnsureCastleLayers(50, gBuildings);
        RequireP2(gCap.ringStage == 1 && gCap.shared != null, "GrowFrontier test must start at ringStage 1");
        int gId = 200;
        // Add enough standing own buildings (14+) and seal Ring 1 (walls + gates + priority towers)
        for (int i = 0; i < 14; i++) gBuildings.Add(new Building { Id = gId++, Owner = 1, Type = Hovel, X = keep.X + 40 + (i % 5) * 4, Y = keep.Y + 40 + (i / 5) * 4 });
        Action<TeamEnclosure> standUpRing = ring =>
        {
            foreach (var s in ring.Sites)
            {
                if (s.Mapper == WallMapper) gTiles[P2Key(s.X, s.Y)] = P2Wall(1);
                else if (IsStoneGateMapper(s.Mapper))
                {
                    var gb = new Building { Id = gId++, Owner = 1, Type = InnerGate, X = s.X - 2, Y = s.Y - 2 };
                    gBuildings.Add(gb); PaintP2Gate(gTiles, gb, s.Mapper == GateEastWestMapper);
                }
                else if (CastleTowerMapper(s.Mapper))
                {
                    int span = s.Mapper == LookoutTowerMapper ? 3 : 6;
                    int off = s.Mapper == LookoutTowerMapper ? 1 : 3;
                    var tw = new Building { Id = gId++, Owner = 1, Type = TowerStructureForMapper(s.Mapper), X = s.X - off, Y = s.Y - off };
                    gBuildings.Add(tw); PaintP2Block(gTiles, tw.Id, tw.X, tw.Y, span, span);
                }
            }
        };
        standUpRing(gCap.shared);
        gCap.frontierRoster[Crossbowman] = 40; // >= 35 wartime Ring 2 army stability gate (Wave 2.7)
        var gHud = default(E.PlayStateReturnData);
        gHud.game_time = 20000; gHud.gold = 2500; gHud.total_food = 100; gHud.resources[GoodStone] = 120;
        gCap.nextGrowthSurvey = 0;
        gCap.GrowFrontier(20000, &gHud, gBuildings.Where(b => b.Owner == 1).ToList(), gBuildings);
        RequireP2(gCap.ringStage == 2 && gCap.shared != null && gCap.shared.Ring2Info != null,
            "GrowFrontier must advance sealed Ring 1 -> Ring 2 (PlanRing2)");
        var gScratch = gCap.CastleScratch;

        // Seal Ring 2 -> GrowFrontier advances Ring 2 -> Ring 3 (PlanRing3) reusing same CastleScratch!
        standUpRing(gCap.shared);
        gCap.nextGrowthSurvey = 0;
        gCap.GrowFrontier(22000, &gHud, gBuildings.Where(b => b.Owner == 1).ToList(), gBuildings);
        RequireP2(gCap.ringStage == 3 && gCap.shared != null && gCap.shared.Ring3Info != null &&
            gCap.shared.Ring3Info.OverflowPads.Count >= 10 && object.ReferenceEquals(gScratch, gCap.CastleScratch),
            "GrowFrontier must advance sealed Ring 2 -> Ring 3 (PlanRing3) reusing the single per-lord CastleScratch");
    }
}
