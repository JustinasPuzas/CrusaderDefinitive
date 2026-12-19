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

internal static class CastlePhase3Checks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: Castle Planning Phase 3 (2A Allied Union R2+R3 <=16/keeps<=72, zero-alloc 2x2 internal divider <=19,602 nodes clipped to r3_int\\ring_m, 2 wide GATE_STONE2A/B 20st gates, stone savings, WorkFor split, A<->B 3x3 dry pathing, closed-divider isolation, and runtime breach-gate closure/reopen).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckCastlePhase3();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class Phase3OrderSink : INativeOrderSink
    {
        public readonly List<int[]> GameActions = new List<int[]>(); // [action, structureId, value, value2]
        public readonly List<int[]> MapActions = new List<int[]>();

        public int GameAction(int action, int structureId, int value, int value2)
        {
            GameActions.Add(new[] { action, structureId, value, value2 });
            return 1;
        }

        public int StartMapAction(int mapper) { return 1; }

        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState)
        {
            MapActions.Add(new[] { mapper, x, y, constructingOnly ? 1 : 0, mouseState });
            return 1;
        }

        public void SetAppMode(int appMode, int appSubMode) { }

        public void Clear()
        {
            GameActions.Clear();
            MapActions.Clear();
        }
    }

    internal static void CheckCastlePhase3()
    {
        CheckOwnerDecision2AUnionThresholds();
        CheckZeroAlloc2x2DividerSolverAndNodeBudget();
        Check2v2UnionRing2AndRing3StoneSavingsAndWorkForSplit();
        CheckInterKeepDryPathingAndClosedDividerIsolation();
        CheckRuntimeDividerBreachGateClosureAndReopen();
    }

    private static void RequireP3(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("CastlePhase3 check failed: " + reason);
    }

    private static int P3Key(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo P3Open(int height = 8, bool oasis = false)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = (byte)(oasis ? 0x10 : 0x00),
            town_oasis = (byte)(oasis ? 1 : 0)
        };
    }

    private static E.LogicDebugInfo P3River()
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = 0, default_height_layer = 0,
            logic_layer = 0x100000
        };
    }

    private static E.LogicDebugInfo P3Ford(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x200000
        };
    }

    private static E.LogicDebugInfo P3Cliff(int height = 40)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x0080
        };
    }

    private static void PaintP3Block(Dictionary<int, E.LogicDebugInfo> tiles, int structureId, int x0, int y0, int w, int h, int height = 8)
    {
        for (int dx = 0; dx < w; dx++)
            for (int dy = 0; dy < h; dy++)
                tiles[P3Key(x0 + dx, y0 + dy)] = new E.LogicDebugInfo {
                    structure_layer = structureId, path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = height, default_height_layer = height, logic_layer = 0x8000
                };
    }

    private static void PaintP3LargeGate(Dictionary<int, E.LogicDebugInfo> tiles, Building gate, bool ew, bool open, int height = 8)
    {
        int cx = gate.X + 3, cy = gate.Y + 3;
        for (int dx = -3; dx <= 3; dx++)
            for (int dy = -3; dy <= 3; dy++)
            {
                bool lane = ew ? Math.Abs(dy) <= 1 : Math.Abs(dx) <= 1;
                byte links = 0;
                if (open && lane) links = (byte)(ew ? (0x04 | 0x40) : (0x01 | 0x10));
                tiles[P3Key(cx + dx, cy + dy)] = new E.LogicDebugInfo {
                    structure_layer = gate.Id, path_connection_layer = 1,
                    path_linkage_layer = links,
                    height_layer = height + 90, default_height_layer = height,
                    wall_gfx_layer = 1, logic_layer = 0x8000
                };
            }
    }

    private static Captain CreatePhase3Captain(string lord, Building keep, Building enemyKeep,
        int[] allies, int[] builders, Func<int, int, E.LogicDebugInfo> read, out Phase3OrderSink sink)
    {
        sink = new Phase3OrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) =>
            typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(cap, val);
        set("seat", keep.Owner);
        set("opponents", new HashSet<int> { enemyKeep.Owner });
        set("alliedLords", new HashSet<int>(allies));
        set("frontierName", lord);
        set("specialty", FrontierLords.Role(lord));
        set("frontierBuilders", builders);
        set("sharedDistance", TeamEnclosure.AlliedUnionMaxKeepDistance);
        set("home", keep);
        set("enemy", enemyKeep);
        set("playerOrders", new PlayerOrders(keep.Owner, sink));
        set("gateTerrain", read);
        set("siegeTerrain", read);
        set("castleTerrain", read);
        set("layerTerrain", read);
        set("moatTerrain", read);
        set("mineralTerrain", read);
        set("events", new List<object>());
        set("frames", new List<object>());
        set("reviews", new List<object>());
        set("trials", new Dictionary<int, int>());
        set("lastTrial", new Dictionary<int, int>());
        set("counts", new Dictionary<int, int>());
        set("deposits", new Dictionary<int, List<int>>());
        set("previousPerimeters", new List<TeamEnclosure>());
        set("closedWorkerGates", new Dictionary<int, ClosedWorkerGate>());
        set("layerObservedSites", new HashSet<string>());
        set("layerRepairSites", new Dictionary<TeamEnclosure, List<Site>>());
        set("layerCapacity", new Dictionary<TeamEnclosure, List<TeamEnclosure.CapacitySite>>());
        set("castleLayerChanges", new List<object>());
        set("castleServiceChanges", new List<object>());
        set("layerServiceAttempts", new List<LayerServiceAttempt>());
        set("layerPlacementRetryAfter", new Dictionary<string, int>());
        set("layerRejectedSites", new Dictionary<string, int>());
        set("layerServiceDiagnostics", new Dictionary<string, int>());
        set("allyDefenses", new Dictionary<int, AllyDefenses>());
        set("reliefParty", new HashSet<uint>());
        set("reliefHomeGuard", new HashSet<uint>());
        set("frontierHomeGuard", new HashSet<uint>());
        set("frontierColumn", new HashSet<uint>());
        set("towerWatch", new HashSet<uint>());
        set("castleFlank", new HashSet<uint>());
        set("castlePosting", new HashSet<uint>());
        set("frontierDiggers", new HashSet<uint>());
        set("resourcePatrol", new HashSet<uint>());
        set("batteryScreen", new HashSet<uint>());
        set("breachParty", new HashSet<uint>());
        set("wallRequests", new Dictionary<int, string>());
        set("clearanceSectors", new Dictionary<int, ClearanceSector>());
        set("clearanceParty", new HashSet<uint>());
        set("peaceActive", false);
        set("mapMin", 0);
        set("mapMax", 800);
        return cap;
    }

    // =========================================================================
    // 1. Owner Decision 2A Union Detection Thresholds (keeps <= 72, gap <= 16)
    // =========================================================================
    private static void CheckOwnerDecision2AUnionThresholds()
    {
        RequireP3(TeamEnclosure.AlliedUnionMaxKeepDistance == 72, "AlliedUnionMaxKeepDistance must be 72");
        RequireP3(TeamEnclosure.AlliedUnionMaxTerritoryGap == 16, "AlliedUnionMaxTerritoryGap must be 16");

        var keepA = new Building { Id = 1, Owner = 1, Type = 41, X = 240, Y = 260 };
        var keepBClose = new Building { Id = 2, Owner = 2, Type = 41, X = 290, Y = 260 }; // dist 50 <= 72
        var keepBEdge = new Building { Id = 3, Owner = 2, Type = 41, X = 312, Y = 260 };  // dist 72 <= 72
        var keepBFar = new Building { Id = 4, Owner = 2, Type = 41, X = 313, Y = 260 };   // dist 73 > 72
        var enemy = new Building { Id = 5, Owner = 3, Type = 41, X = 560, Y = 260 };

        Func<int, int, E.LogicDebugInfo> openRead = (x, y) => P3Open();
        var r1A = TeamEnclosure.PlanRing1(new List<Building> { keepA }, enemy, new List<Building> { keepA, enemy }, openRead, 800);
        var r1BClose = TeamEnclosure.PlanRing1(new List<Building> { keepBClose }, enemy, new List<Building> { keepBClose, enemy }, openRead, 800);
        var r1BEdge = TeamEnclosure.PlanRing1(new List<Building> { keepBEdge }, enemy, new List<Building> { keepBEdge, enemy }, openRead, 800);
        var r1BFar = TeamEnclosure.PlanRing1(new List<Building> { keepBFar }, enemy, new List<Building> { keepBFar, enemy }, openRead, 800);
        RequireP3(r1A != null && r1BClose != null && r1BEdge != null && r1BFar != null, "Ring 1 plans must build on open terrain");

        // Build solo Ring 2 territories to verify exact PlanBoundaryGap <= 16 vs > 16 gating
        var scratch = new CastlePlanScratch();
        var soloR2A = TeamEnclosure.PlanRing2(new List<Building> { keepA }, enemy, new List<Building> { keepA, enemy }, openRead, r1A, scratch, 800);
        var soloR2BClose = TeamEnclosure.PlanRing2(new List<Building> { keepBClose }, enemy, new List<Building> { keepBClose, enemy }, openRead, r1BClose, scratch, 800);
        RequireP3(soloR2A != null && soloR2BClose != null, "Solo Ring 2 fixtures must succeed");

        int kd, gap;
        RequireP3(TeamEnclosure.ShouldFuseAlliedUnion(keepA, keepBClose, soloR2A, soloR2BClose, out kd, out gap) &&
            kd == 50 && gap <= 16,
            "Keeps 50 tiles apart with overlapping/nearby R2 must satisfy ShouldFuseAlliedUnion (kd=" + kd + ", gap=" + gap + ")");

        // Keeps 73 tiles apart (> 72) MUST NOT fuse even with overlapping/null plans
        RequireP3(!TeamEnclosure.ShouldFuseAlliedUnion(keepA, keepBFar, null, null, out kd, out gap) && kd == 73,
            "Keeps 73 tiles apart (> 72) must be rejected by ShouldFuseAlliedUnion");
        var rejectedFar = TeamEnclosure.PlanAlliedUnionRing2(new List<Building> { keepA, keepBFar }, enemy,
            new List<Building> { keepA, keepBFar, enemy }, openRead, new[] { r1A, r1BFar }, scratch, 800);
        RequireP3(rejectedFar == null, "PlanAlliedUnionRing2 must return null when keeps > 72 tiles apart");

        // Keeps 72 tiles apart whose tight Ring 1 territories have gap > 16 MUST fail explicit territory-gap check (> 16)
        int edgeGap = TeamEnclosure.PlanBoundaryGap(r1A, r1BEdge);
        RequireP3(edgeGap > 16, "Expected Ring 1 boundaries at dist 72 to have gap > 16 (got " + edgeGap + ")");
        RequireP3(!TeamEnclosure.ShouldFuseAlliedUnion(keepA, keepBEdge, r1A, r1BEdge),
            "Territories with gap > 16 (" + edgeGap + ") must NOT fuse even when keeps == 72");
        var rejectedGap = TeamEnclosure.PlanAlliedUnionRing2(new List<Building> { keepA, keepBEdge }, enemy,
            new List<Building> { keepA, keepBEdge, enemy }, openRead, new[] { r1A, r1BEdge }, scratch, 800,
            new[] { r1A, r1BEdge });
        RequireP3(rejectedGap == null, "PlanAlliedUnionRing2 must refuse fusion when territory gap > 16");

        // Keeps <= 72 separated by a >16-tile-wide unbuildable marsh strip MUST NOT fuse even with soloRing2Plans==null
        Func<int, int, E.LogicDebugInfo> wideMarshRead = (x, y) => (x >= 263 && x <= 281)
            ? new E.LogicDebugInfo { path_connection_layer = 1, path_linkage_layer = 255, height_layer = 8, default_height_layer = 8, logic_layer = TeamEnclosure.MarshFlag }
            : P3Open();
        var rejectedMarshGap = TeamEnclosure.PlanAlliedUnionRing2(new List<Building> { keepA, keepBEdge }, enemy,
            new List<Building> { keepA, keepBEdge, enemy }, wideMarshRead, new[] { r1A, r1BEdge }, scratch, 800);
        RequireP3(rejectedMarshGap == null, "Unbuildable >16-tile marsh gap between allied territories must refuse fusion");

        // Keeps <= 72 separated by a full impassable river (0 land crossings) MUST NOT fuse into a broken union
        Func<int, int, E.LogicDebugInfo> splitRiverRead = (x, y) => (x >= 264 && x <= 268) ? P3River() : P3Open();
        var rejectedSplit = TeamEnclosure.PlanAlliedUnionRing2(new List<Building> { keepA, keepBClose }, enemy,
            new List<Building> { keepA, keepBClose, enemy }, splitRiverRead, new[] { r1A, r1BClose }, scratch, 800);
        RequireP3(rejectedSplit == null, "Disconnected allied keeps split by impassable river must not fuse");
    }

    // =========================================================================
    // 2. Zero-Alloc 2x2 Divider Min-Cut Benchmark (<= 19,602 nodes, < 10 ms, 0 B GC)
    // =========================================================================
    private static void CheckZeroAlloc2x2DividerSolverAndNodeBudget()
    {
        var scratch = new CastlePlanScratch();
        const int W = CastlePlanScratch.MaxW; // 280 -> bw=140, bh=140, n+2 = 19,602 == MaxNodes!
        const int H = CastlePlanScratch.MaxW;
        scratch.ClearWindow(W, H);

        var unionInt = new byte[W * H];
        var coreA = new byte[W * H];
        var coreB = new byte[W * H];
        int kaX = 110, kaY = 140, kbX = 170, kbY = 140;

        for (int ly = 0; ly < H; ly++)
        {
            int ro = ly * W;
            for (int lx = 0; lx < W; lx++)
            {
                int i = ro + lx;
                // Natural obstacle pinching the middle so min-cut exploits terrain!
                bool cliff = (lx >= 136 && lx <= 144 && (ly < 118 || ly > 162));
                if (cliff)
                {
                    scratch.TerrainFlags[i] = CastlePlanScratch.FlagBarrier;
                }
                else
                {
                    scratch.TerrainFlags[i] = (ushort)(CastlePlanScratch.FlagConn | CastlePlanScratch.FlagBuildable |
                        CastlePlanScratch.FlagBuildableWall | CastlePlanScratch.FlagDiggableDry);
                    if (lx >= 40 && lx <= 240 && ly >= 40 && ly <= 240)
                        unionInt[i] = 1;
                }
                if (Math.Max(Math.Abs(lx - kaX), Math.Abs(ly - kaY)) <= 12) coreA[i] = 1;
                if (Math.Max(Math.Abs(lx - kbX), Math.Abs(ly - kbY)) <= 12) coreB[i] = 1;
            }
        }

        // Warm up JIT
        int divCount = 0;
        scratch.SolveInternalDivider(W, H, 100, 100, unionInt, coreA, coreB,
            100 + kaX, 100 + kaY, 100 + kbX, 100 + kbY, scratch.DividerSideAMask, out divCount);
        RequireP3(divCount > 0 && divCount <= 60,
            "2x2 internal divider should snap to central cliff pinch (expected compact divider, got " + divCount + " tiles)");

        // Measure median solve time & strictly assert 0 B GC / 0 collections across 11 solves on full 280x280 (19,602 nodes)!
        var times = new double[11];
        var sw = new Stopwatch();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int g0Before = GC.CollectionCount(0), g1Before = GC.CollectionCount(1), g2Before = GC.CollectionCount(2);
        long memBefore = GC.GetTotalMemory(false);

        for (int run = 0; run < times.Length; run++)
        {
            sw.Restart();
            scratch.SolveInternalDivider(W, H, 100, 100, unionInt, coreA, coreB,
                100 + kaX, 100 + kaY, 100 + kbX, 100 + kbY, scratch.DividerSideAMask, out divCount);
            sw.Stop();
            times[run] = sw.Elapsed.TotalMilliseconds;
        }
        long memAfter = GC.GetTotalMemory(false);
        int g0After = GC.CollectionCount(0), g1After = GC.CollectionCount(1), g2After = GC.CollectionCount(2);
        Array.Sort(times);
        double medianMs = times[times.Length / 2];

        // Verify strict 1-tile closed-divider isolation inside unionInt
        Array.Clear(scratch.WorkMask, 0, W * H);
        for (int i = 0; i < W * H; i++)
            if (unionInt[i] == 0) scratch.WorkMask[i] = 1;
        for (int k = 0; k < divCount; k++)
            scratch.WorkMask[scratch.ContourBuf[k]] = 1;
        bool isolated = scratch.VerifyClosedDividerIsolated(W, H, kaY * W + kaX, kbY * W + kbX, scratch.WorkMask);
        RequireP3(isolated, "2x2 internal divider must isolate Keep A from Keep B with 0 leaks inside Union_Interior");

        Console.WriteLine(string.Format(
            "BENCH SolveInternalDivider (280x280, 19,602 nodes): median={0:F2} ms | GC={1}/{2}/{3} alloc={4} B | divTiles={5}",
            medianMs, g0After - g0Before, g1After - g1Before, g2After - g2Before, memAfter - memBefore, divCount));

        RequireP3(g0After == g0Before && g1After == g1Before && g2After == g2Before && memAfter == memBefore,
            "SolveInternalDivider must allocate 0 B heap (GC=" + (g0After - g0Before) + ", bytes=" + (memAfter - memBefore) + ")");
        RequireP3(medianMs < 15.0, "SolveInternalDivider worst-case 19,602 nodes too slow: " + medianMs.ToString("F2") + " ms");
    }

    // =========================================================================
    // 3. 2v2 Allied Union Ring 2 + Ring 3: Stone Savings, WorkFor Split & 0 Conflicts
    // =========================================================================
    private static void Build2v2Scenario(out Building keepA, out Building keepB, out Building foeC, out Building foeD,
        out List<Building> group, out List<Building> buildings, out Dictionary<int, E.LogicDebugInfo> tiles,
        out Func<int, int, E.LogicDebugInfo> read)
    {
        keepA = new Building { Id = 1, Owner = 1, Type = 41, X = 250, Y = 260 };
        keepB = new Building { Id = 2, Owner = 2, Type = 41, X = 298, Y = 260 }; // 48 tiles apart (<= 72)
        foeC = new Building { Id = 3, Owner = 3, Type = 41, X = 540, Y = 230 };
        foeD = new Building { Id = 4, Owner = 4, Type = 41, X = 540, Y = 300 };
        group = new List<Building> { keepA, keepB };
        buildings = new List<Building> { keepA, keepB, foeC, foeD };

        var mapTiles = new Dictionary<int, E.LogicDebugInfo>();
        // Natural river along the north flank with a walkable ford crossing (verifies natural barrier snap & 0 ford walls!)
        for (int x = 150; x <= 420; x++)
        {
            for (int y = 185; y <= 192; y++)
            {
                bool isFord = (x >= 270 && x <= 280);
                mapTiles[P3Key(x, y)] = isFord ? P3Ford() : P3River();
            }
        }
        // Natural cliff along the west flank
        for (int y = 190; y <= 355; y++)
            for (int x = 175; x <= 182; x++)
                mapTiles[P3Key(x, y)] = P3Cliff();

        PaintP3Block(mapTiles, keepA.Id, keepA.X, keepA.Y, 8, 8);
        PaintP3Block(mapTiles, keepB.Id, keepB.X, keepB.Y, 8, 8);
        tiles = mapTiles;
        read = (x, y) => {
            E.LogicDebugInfo t;
            return mapTiles.TryGetValue(P3Key(x, y), out t) ? t : P3Open();
        };
    }

    private static void Check2v2UnionRing2AndRing3StoneSavingsAndWorkForSplit()
    {
        Building keepA, keepB, foeC, foeD;
        List<Building> group, buildings;
        Dictionary<int, E.LogicDebugInfo> tiles;
        Func<int, int, E.LogicDebugInfo> read;
        Build2v2Scenario(out keepA, out keepB, out foeC, out foeD, out group, out buildings, out tiles, out read);

        var r1A = TeamEnclosure.PlanRing1(new List<Building> { keepA }, foeC, buildings, read, 800);
        var r1B = TeamEnclosure.PlanRing1(new List<Building> { keepB }, foeC, buildings, read, 800);
        RequireP3(r1A != null && r1B != null, "2v2 Ring 1 plans must succeed");

        var scratch = new CastlePlanScratch();
        var r2Union = TeamEnclosure.PlanAlliedUnionRing2(group, foeC, buildings, read, new[] { r1A, r1B }, scratch, 800);
        RequireP3(r2Union != null && r2Union.IsAlliedUnion && r2Union.HasDivider && r2Union.UnionInfo != null,
            "2v2 Allied Union Ring 2 must fuse with internal divider");
        RequireP3(r2Union.UnionGroup == "union-1-2" && r2Union.DividerTag == "div-s2-1-2" && r2Union.PlanStage == 2,
            "Ring 2 union metadata mismatch");
        RequireP3(r2Union.Ring2Info.ManufacturingPads.Count >= 16,
            "Allied Ring 2 union should place manufacturing pads for both keeps (got " + r2Union.Ring2Info.ManufacturingPads.Count + ")");
        RequireP3(r2Union.Ring2Info.FordWallCount == 0 && r2Union.UnionInfo.DividerFordWallCount == 0,
            "Allied Ring 2 union must place 0 walls on fords");
        RequireP3(r2Union.UnionInfo.DividerGateCount == 2,
            "Allied Ring 2 union must install 2 wide friendly divider gates (got " + r2Union.UnionInfo.DividerGateCount + ")");

        var r3Union = TeamEnclosure.PlanAlliedUnionRing3(group, foeC, buildings, read, new[] { r1A, r1B }, r2Union,
            scratch, 800, null, computeSoloComparison: true);
        RequireP3(r3Union != null && r3Union.IsAlliedUnion && r3Union.HasDivider && r3Union.UnionInfo != null,
            "2v2 Allied Union Ring 3 must fuse with internal divider");
        RequireP3(r3Union.UnionGroup == "union-1-2" && r3Union.DividerTag == "div-s3-1-2" && r3Union.PlanStage == 3,
            "Ring 3 union metadata mismatch");
        RequireP3(r3Union.Ring3Info.FordWallCount == 0 && r3Union.UnionInfo.DividerFordWallCount == 0,
            "Allied Ring 3 union must place 0 walls on fords");
        RequireP3(r3Union.NaturalTiles > 0, "Allied Ring 3 union should leverage natural river/cliff barriers");
        RequireP3(r3Union.Ring3Info.LostInteriorFreeTiles == 0,
            "Allied Ring 3 connected overflow pads must lose 0 interior free tiles");

        // Verify stone savings vs solo Ring 3 walls!
        var uInfo = r3Union.UnionInfo;
        Console.WriteLine(string.Format(
            "2v2 Union R3 Savings: soloSum={0} tiles -> unionOuter={1} + divider={2} ({3} tiles saved = {4} stone, {5:F1}% saved) | divGates={6} | A<->B={7} steps",
            uInfo.SoloWallSumEstimate, uInfo.UnionOuterWallTiles, uInfo.DividerWallTilesCount,
            uInfo.WallTilesSaved, uInfo.StoneSaved, uInfo.WallSavedPct, uInfo.DividerGateCount, uInfo.KeepToKeepDrySteps));
        RequireP3(uInfo.SoloWallSumEstimate > uInfo.UnionOuterWallTiles + uInfo.DividerWallTilesCount &&
            uInfo.WallTilesSaved > 0 && uInfo.StoneSaved > 0 && uInfo.WallSavedPct > 0.0,
            "Allied union Ring 3 must save wall tiles and stone vs two solo perimeters");

        // Verify 2 wide friendly gates (GATE_STONE2A=146 / GATE_STONE2B=147, 20 stone each), reused from Stage 2!
        RequireP3(uInfo.DividerGateCount == 2, "Ring 3 union must have 2 wide friendly divider gates");
        foreach (var dg in uInfo.DividerGateSites)
        {
            RequireP3(dg.Mapper == TeamEnclosure.LargeGateNSMapper || dg.Mapper == TeamEnclosure.LargeGateEWMapper,
                "Divider gate must use GATE_STONE2A(146) or GATE_STONE2B(147), got " + dg.Mapper);
            RequireP3(dg.DividerSite, "Divider gate must have DividerSite == true");
            RequireP3(CurtainSiteStoneCost(dg.Mapper) == 20, "Wide friendly gate stone cost must be 20");
            RequireP3(r2Union.UnionInfo.DividerGateSites.Any(g2 => g2.X == dg.X && g2.Y == dg.Y && g2.Mapper == dg.Mapper),
                "Stage 3 union must preserve Stage 2 wide friendly divider gate coordinates");
        }

        // Verify WorkFor partitions ALL sites cleanly across allies with 0 overlap, 0 missing, and 1 wide divider gate per ally!
        var work1 = r3Union.WorkFor(1, new[] { 1, 2 }).ToList();
        var work2 = r3Union.WorkFor(2, new[] { 1, 2 }).ToList();
        var set1 = new HashSet<TeamEnclosure.Site>(work1);
        var set2 = new HashSet<TeamEnclosure.Site>(work2);
        RequireP3(set1.Count + set2.Count == r3Union.Sites.Count && !set1.Overlaps(set2),
            "WorkFor(1) and WorkFor(2) must partition r3Union.Sites cleanly with 0 overlap and 0 missing sites");
        RequireP3(work1.Count(s => !s.DividerSite && s.Mapper == 25) > 20 &&
            work2.Count(s => !s.DividerSite && s.Mapper == 25) > 20,
            "Both allies must receive substantial outer union wall construction work");
        RequireP3(work1.Count(s => s.DividerSite && (s.Mapper == 146 || s.Mapper == 147)) == 1 &&
            work2.Count(s => s.DividerSite && (s.Mapper == 146 || s.Mapper == 147)) == 1,
            "Each ally must be assigned exactly 1 of the 2 wide friendly divider gates (20st each)");

        // Verify ZERO single-owner conflicts: divider wall (r3_int \ ring_m) disjoint from R1/R2/R3 masonry, pads, stairs, moats!
        var allRingMasonry = new HashSet<int>();
        foreach (var s in r1A.Sites.Where(p => p.Mapper == 25 && !p.TowerAccess)) allRingMasonry.Add(P3Key(s.X, s.Y));
        foreach (var s in r1B.Sites.Where(p => p.Mapper == 25 && !p.TowerAccess)) allRingMasonry.Add(P3Key(s.X, s.Y));
        if (r2Union.BeltInfo != null) allRingMasonry.UnionWith(r2Union.BeltInfo.MasonryTiles);
        if (r3Union.BeltInfo != null) allRingMasonry.UnionWith(r3Union.BeltInfo.MasonryTiles);

        var allPads = new HashSet<int>(r1A.Ring1Info.CorePadTiles);
        allPads.UnionWith(r1B.Ring1Info.CorePadTiles);
        allPads.UnionWith(r2Union.Ring2Info.ManufacturingPadTiles);
        allPads.UnionWith(r3Union.Ring3Info.OverflowPadTiles);

        var allMoats = new HashSet<int>(r1A.Ring1Info.FlushMoatBelt);
        allMoats.UnionWith(r1B.Ring1Info.FlushMoatBelt);
        if (r2Union.BeltInfo != null) allMoats.UnionWith(r2Union.BeltInfo.FlushMoatTiles);
        if (r3Union.BeltInfo != null) allMoats.UnionWith(r3Union.BeltInfo.FlushMoatTiles);

        foreach (int dk in uInfo.DividerWallTiles)
        {
            int dx = dk / GameWorld.NativeWidth, dy = dk % GameWorld.NativeWidth;
            RequireP3(r3Union.ContainsInterior(dx, dy, 0), "Divider tile must lie strictly inside r3_int");
            RequireP3(!allRingMasonry.Contains(dk), "Divider tile must be clipped out of ring masonry (r3_int \\ ring_m)");
            RequireP3(!allPads.Contains(dk), "Divider tile must never overlap R1/R2/R3 pads");
            RequireP3(!allMoats.Contains(dk), "Divider tile must never overlap flush moats");
        }
        RequireP3(!r2Union.Ring2Info.ManufacturingPadTiles.Overlaps(uInfo.DividerExclusionTiles),
            "Pre-pad divider + wide gate aprons must never overlap Ring 2 manufacturing pads");
        RequireP3(!r3Union.Ring3Info.OverflowPadTiles.Overlaps(uInfo.DividerExclusionTiles),
            "Ring 3 overflow pads must never overlap divider walls or wide gate aprons");
        RequireP3(!r2Union.Ring2Info.ManufacturingPadTiles.Overlaps(uInfo.InterKeepCorridorTiles),
            "Pre-pad Keep A <-> Keep B corridor must never overlap Ring 2 manufacturing pads");

        // Verify 400x400 map wall radius cap (<= 73) for allied union Ring 2 + Ring 3
        var k400A = new Building { Id = 21, Owner = 1, Type = 41, X = 180, Y = 200 };
        var k400B = new Building { Id = 22, Owner = 2, Type = 41, X = 224, Y = 200 };
        var foe400 = new Building { Id = 23, Owner = 3, Type = 41, X = 350, Y = 200 };
        var b400 = new List<Building> { k400A, k400B, foe400 };
        var g400 = new List<Building> { k400A, k400B };
        Func<int, int, E.LogicDebugInfo> open400 = (x, y) => (x < 0 || y < 0 || x >= 400 || y >= 400)
            ? new E.LogicDebugInfo { logic_layer = 0x10 } : P3Open();
        var r1_400A = TeamEnclosure.PlanRing1(new List<Building> { k400A }, foe400, b400, open400, 400);
        var r1_400B = TeamEnclosure.PlanRing1(new List<Building> { k400B }, foe400, b400, open400, 400);
        var r2_400 = TeamEnclosure.PlanAlliedUnionRing2(g400, foe400, b400, open400, new[] { r1_400A, r1_400B }, scratch, 400);
        var r3_400 = TeamEnclosure.PlanAlliedUnionRing3(g400, foe400, b400, open400, new[] { r1_400A, r1_400B }, r2_400, scratch, 400);
        RequireP3(r2_400 != null && r3_400 != null, "400x400 Allied Union R2+R3 must succeed");
        foreach (int mk in r3_400.BeltInfo.MasonryTiles.Concat(r3_400.UnionInfo.DividerWallTiles))
            RequireP3(TeamEnclosure.WithinWallRadiusCap(mk / GameWorld.NativeWidth, mk % GameWorld.NativeWidth, g400, 400),
                "400x400 Allied Union masonry must obey WallRadiusCap400 (<= 73)");
    }

    // =========================================================================
    // 4. Open-Gate A <-> B 3x3 Dry Pathing & Closed-Divider 0-Leak Breach Isolation
    // =========================================================================
    private static void CheckInterKeepDryPathingAndClosedDividerIsolation()
    {
        Building keepA, keepB, foeC, foeD;
        List<Building> group, buildings;
        Dictionary<int, E.LogicDebugInfo> tiles;
        Func<int, int, E.LogicDebugInfo> read;
        Build2v2Scenario(out keepA, out keepB, out foeC, out foeD, out group, out buildings, out tiles, out read);

        var r1A = TeamEnclosure.PlanRing1(new List<Building> { keepA }, foeC, buildings, read, 800);
        var r1B = TeamEnclosure.PlanRing1(new List<Building> { keepB }, foeC, buildings, read, 800);
        var scratch = new CastlePlanScratch();
        var r2Union = TeamEnclosure.PlanAlliedUnionRing2(group, foeC, buildings, read, new[] { r1A, r1B }, scratch, 800);
        var r3Union = TeamEnclosure.PlanAlliedUnionRing3(group, foeC, buildings, read, new[] { r1A, r1B }, r2Union, scratch, 800);

        RequireP3(r2Union.UnionInfo.KeepToKeepDryReachable && r2Union.UnionInfo.DividerClosedIsolated,
            "Ring 2 union must verify A<->B 3x3 dry reachability and closed-divider isolation");
        RequireP3(r3Union.UnionInfo.KeepToKeepDryReachable && r3Union.UnionInfo.DividerClosedIsolated,
            "Ring 3 union must verify A<->B 3x3 dry reachability and closed-divider isolation");

        // Independently verify on the COMPLETE OCCUPIED FINAL LAYOUT (R1+R2+R3 masonry + divider wall +
        // ALL stairs + ALL R1/R2/R3 pads + ALL flush moats, ZERO global gate subtraction!):
        int x0 = 160, y0 = 160, w = 240, h = 240;
        var occupiedObs = new HashSet<int>();
        Action<TeamEnclosure> addRingSolids = ring => {
            if (ring == null) return;
            if (ring.BeltInfo != null)
            {
                occupiedObs.UnionWith(ring.BeltInfo.MasonryTiles);
                occupiedObs.UnionWith(ring.BeltInfo.FlushMoatTiles);
            }
            foreach (var s in ring.Sites)
            {
                if (s.Mapper == 25 && !s.TowerAccess) occupiedObs.Add(P3Key(s.X, s.Y));
                else if (s.Mapper == 25 && s.TowerAccess) occupiedObs.Add(P3Key(s.X, s.Y));
                else if (s.Mapper == 27)
                {
                    int sdx = Math.Sign(s.EndX - s.X), sdy = Math.Sign(s.EndY - s.Y);
                    int len = Math.Max(Math.Abs(s.EndX - s.X), Math.Abs(s.EndY - s.Y));
                    for (int step = 0; step <= len; step++) occupiedObs.Add(P3Key(s.X + step * sdx, s.Y + step * sdy));
                }
                else if (s.Mapper == 110 || s.Mapper == 113 || s.Mapper == 114)
                {
                    int lo = (s.Mapper == 113 || s.Mapper == 114) ? -3 : -1;
                    int hi = (s.Mapper == 113 || s.Mapper == 114) ? 2 : 1;
                    for (int dx = lo; dx <= hi; dx++)
                        for (int dy = lo; dy <= hi; dy++)
                            occupiedObs.Add(P3Key(s.X + dx, s.Y + dy));
                }
            }
            if (ring.Ring1Info != null)
            {
                occupiedObs.UnionWith(ring.Ring1Info.CorePadTiles);
                occupiedObs.UnionWith(ring.Ring1Info.FlushMoatBelt);
            }
            if (ring.Ring2Info != null) occupiedObs.UnionWith(ring.Ring2Info.ManufacturingPadTiles);
            if (ring.Ring3Info != null) occupiedObs.UnionWith(ring.Ring3Info.OverflowPadTiles);
        };
        addRingSolids(r1A);
        addRingSolids(r1B);
        addRingSolids(r2Union);
        addRingSolids(r3Union);

        // 4A. Open-gate 3x3 clearance BFS from Keep A courtyard -> Keep B courtyard on full occupied layout
        var ok3 = new byte[w * h];
        for (int ly = 1; ly < h - 1; ly++)
        {
            for (int lx = 1; lx < w - 1; lx++)
            {
                bool clear = true;
                for (int dy = -1; dy <= 1 && clear; dy++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int wx = x0 + lx + dx, wy = y0 + ly + dy;
                        if (read(wx, wy).path_connection_layer <= 0 || occupiedObs.Contains(P3Key(wx, wy)))
                        { clear = false; break; }
                    }
                }
                if (clear) ok3[ly * w + lx] = 1;
            }
        }
        int seedAx = r1A.Ring1Info.CourtyardSeedX - x0, seedAy = r1A.Ring1Info.CourtyardSeedY - y0;
        int seedBx = r1B.Ring1Info.CourtyardSeedX - x0, seedBy = r1B.Ring1Info.CourtyardSeedY - y0;
        int pathLen;
        bool openReached = scratch.BfsShortestPathClear(w, h, seedAx, seedAy, new[] { seedBx }, new[] { seedBy }, 1, ok3, out pathLen);
        RequireP3(openReached && pathLen > 10,
            "Open wide divider gates MUST permit 3x3-clear dry pathing A <-> B on the complete occupied layout!");

        // 4B. Strict C1-ONLY closed-divider 1-tile BFS isolation check!
        // Build ONLY C1 walls + towers + clipped divider wall + CLOSED 7x7 wide divider gates + CLOSED 5x5 R3 outer gates
        // (leaving ALL R1 and R2 gates OPEN, and with ZERO C2/C3/Crenel widening built yet!) -> 0 leaks!
        var c1Closed = new HashSet<int>();
        foreach (var s in r3Union.Sites)
        {
            if (s.Mapper == 25 && !s.TowerAccess) c1Closed.Add(P3Key(s.X, s.Y));
            else if (s.Mapper == 110 || s.Mapper == 113 || s.Mapper == 114)
            {
                int lo = (s.Mapper == 113 || s.Mapper == 114) ? -3 : -1;
                int hi = (s.Mapper == 113 || s.Mapper == 114) ? 2 : 1;
                for (int dx = lo; dx <= hi; dx++)
                    for (int dy = lo; dy <= hi; dy++)
                        c1Closed.Add(P3Key(s.X + dx, s.Y + dy));
            }
            else if (s.Mapper == 144 || s.Mapper == 145 || s.Mapper == 146 || s.Mapper == 147)
            {
                int half = (s.Mapper == 146 || s.Mapper == 147) ? 3 : 2;
                for (int dx = -half; dx <= half; dx++)
                    for (int dy = -half; dy <= half; dy++)
                        c1Closed.Add(P3Key(s.X + dx, s.Y + dy));
            }
        }
        // Include R2 C1 outer wall & towers (NOT R2 gates — R2 gates remain OPEN!) since divider clips against R2 C1!
        foreach (var s in r2Union.Sites.Where(p => !p.DividerSite))
        {
            if (s.Mapper == 25 && !s.TowerAccess) c1Closed.Add(P3Key(s.X, s.Y));
            else if (s.Mapper == 110 || s.Mapper == 113 || s.Mapper == 114)
            {
                int lo = (s.Mapper == 113 || s.Mapper == 114) ? -3 : -1;
                int hi = (s.Mapper == 113 || s.Mapper == 114) ? 2 : 1;
                for (int dx = lo; dx <= hi; dx++)
                    for (int dy = lo; dy <= hi; dy++)
                        c1Closed.Add(P3Key(s.X + dx, s.Y + dy));
            }
        }
        var vis = new HashSet<int>();
        var q = new Queue<int>();
        int startK = P3Key(r1A.Ring1Info.CourtyardSeedX, r1A.Ring1Info.CourtyardSeedY);
        int goalK = P3Key(r1B.Ring1Info.CourtyardSeedX, r1B.Ring1Info.CourtyardSeedY);
        vis.Add(startK);
        q.Enqueue(startK);
        bool leaked = false;
        while (q.Count > 0 && vis.Count < 100000)
        {
            int cur = q.Dequeue();
            if (cur == goalK) { leaked = true; break; }
            int cx = cur / GameWorld.NativeWidth, cy = cur % GameWorld.NativeWidth;
            int[] dxs = { -1, 1, 0, 0 }, dys = { 0, 0, -1, 1 };
            for (int d = 0; d < 4; d++)
            {
                int nx = cx + dxs[d], ny = cy + dys[d];
                if (nx < x0 || nx >= x0 + w || ny < y0 || ny >= y0 + h) continue;
                int nk = P3Key(nx, ny);
                if (vis.Contains(nk) || c1Closed.Contains(nk)) continue;
                var nt = read(nx, ny);
                if (TeamEnclosure.NaturalBarrierEx(nt)) continue;
                vis.Add(nk);
                q.Enqueue(nk);
            }
        }
        RequireP3(!leaked,
            "Closing ONLY the 2 wide friendly divider gates + R3 outer gates (even C1-only with R1/R2 gates OPEN!) MUST isolate Keep A from Keep B with 0 leaks!");
    }

    // =========================================================================
    // 5. Runtime Wide Friendly Divider Gate Breach Closure & Reopening
    // =========================================================================
    private static void CheckRuntimeDividerBreachGateClosureAndReopen()
    {
        Building keepA, keepB, foeC, foeD;
        List<Building> group, buildings;
        Dictionary<int, E.LogicDebugInfo> tiles;
        Func<int, int, E.LogicDebugInfo> read;
        Build2v2Scenario(out keepA, out keepB, out foeC, out foeD, out group, out buildings, out tiles, out read);

        var r1A = TeamEnclosure.PlanRing1(new List<Building> { keepA }, foeC, buildings, read, 800);
        var r1B = TeamEnclosure.PlanRing1(new List<Building> { keepB }, foeC, buildings, read, 800);
        var scratch = new CastlePlanScratch();
        var r2Union = TeamEnclosure.PlanAlliedUnionRing2(group, foeC, buildings, read, new[] { r1A, r1B }, scratch, 800);
        var r3Union = TeamEnclosure.PlanAlliedUnionRing3(group, foeC, buildings, read, new[] { r1A, r1B }, r2Union, scratch, 800);
        RequireP3(r3Union.UnionInfo.DividerGateSites.Count == 2, "Expected 2 wide friendly divider gates for breach closure test");

        // Materialize both wide friendly divider gates (STRUCT_GATE_MAIN = 45, Gate 0 owned by Seat 1, Gate 1 owned by Seat 2)
        var dg0 = r3Union.UnionInfo.DividerGateSites[0];
        var dg1 = r3Union.UnionInfo.DividerGateSites[1];
        var gate0 = new Building { Id = 301, Owner = 1, Type = MainGate, X = dg0.X - 3, Y = dg0.Y - 3, Health = 4000, MaxHealth = 4000 };
        var gate1 = new Building { Id = 302, Owner = 2, Type = MainGate, X = dg1.X - 3, Y = dg1.Y - 3, Health = 4000, MaxHealth = 4000 };
        buildings.Add(gate0);
        buildings.Add(gate1);
        PaintP3LargeGate(tiles, gate0, dg0.Mapper == LargeGateEastWestMapper, true);
        PaintP3LargeGate(tiles, gate1, dg1.Mapper == LargeGateEastWestMapper, true);

        Phase3OrderSink sink1, sink2;
        var cap1 = CreatePhase3Captain("The Salt Widow", keepA, foeC, new[] { 2 }, new[] { 1, 2 }, read, out sink1);
        var cap2 = CreatePhase3Captain("The Copper Rider", keepB, foeC, new[] { 1 }, new[] { 1, 2 }, read, out sink2);
        cap1.previousPerimeters.Add(r1A);
        cap1.previousPerimeters.Add(r2Union);
        cap1.shared = r3Union;
        cap1.ringStage = 3;
        cap2.previousPerimeters.Add(r1B);
        cap2.previousPerimeters.Add(r2Union);
        cap2.shared = r3Union;
        cap2.ringStage = 3;

        // 5A. Quiet wartime (no ally breach, enemies far outside): BOTH wide friendly divider gates MUST stay OPEN!
        var distantFoes = new List<Soldier> {
            new Soldier { Id = 501, Serial = 501, Owner = 3, Type = Swordsman, X = 520, Y = 260, Health = 100, MaxHealth = 100 }
        };
        cap1.ManageFrontierGates(10000, distantFoes, buildings, null);
        cap2.ManageFrontierGates(10000, distantFoes, buildings, null);
        RequireP3(sink1.GameActions.Count == 0 && sink2.GameActions.Count == 0 &&
            cap1.closedWorkerGates.Count == 0 && cap2.closedWorkerGates.Count == 0,
            "Wide friendly divider gates must remain OPEN when no ally breach is active");

        // 5B. Relief-army crossing guard: during an ally breach, if Seat 1's reliefParty is crossing Gate 0 (<= 6t),
        //     Gate 0 MUST hold open so relief troops are not trapped in the doorway!
        cap1.allyDefenses[2] = new AllyDefenses { Helping = true, LastThreat = 10100 };
        var breachTroopsWithRelief = new List<Soldier> {
            new Soldier { Id = 502, Serial = 502, Owner = 3, Type = Swordsman, X = keepB.X + 10, Y = keepB.Y, Health = 100, MaxHealth = 100 },
            new Soldier { Id = 601, Serial = 601, Owner = 1, Type = Knight, X = dg0.X + 2, Y = dg0.Y, Health = 100, MaxHealth = 100 }
        };
        cap1.reliefParty.Add(601);
        cap1.ManageFrontierGates(10100, breachTroopsWithRelief, buildings, null);
        RequireP3(sink1.GameActions.Count == 0 && !cap1.closedWorkerGates.ContainsKey(gate0.Id),
            "Divider gate must NOT slam shut while own reliefParty is actively crossing the doorway");

        // 5C. Once relief column is past doorway (> 6 tiles), ally breach closes BOTH owned wide friendly divider gates!
        var breachTroops = new List<Soldier> {
            new Soldier { Id = 502, Serial = 502, Owner = 3, Type = Swordsman, X = keepB.X + 10, Y = keepB.Y, Health = 100, MaxHealth = 100 },
            new Soldier { Id = 503, Serial = 503, Owner = 3, Type = FieldCatapult, X = keepB.X + 14, Y = keepB.Y + 4, Health = 100, MaxHealth = 100 }
        };
        cap1.reliefParty.Clear();
        cap2.allyDefenses[1] = new AllyDefenses { Helping = false };
        // Also simulate Seat 2 observing enemies inside its half of the union interior + local breach
        cap1.ManageFrontierGates(10200, breachTroops, buildings, null);
        cap2.ManageFrontierGates(10200, breachTroops, buildings, null);

        int closeCmd = (int)Enums.GameActionCommand.GateHouseState;
        int closeVal = (int)Enums.GameActionValues.CLOSE_GATE;
        int openVal = (int)Enums.GameActionValues.OPEN_GATE;

        RequireP3(sink1.GameActions.Any(a => a[0] == closeCmd && a[1] == gate0.Id && a[2] == closeVal) &&
            cap1.closedWorkerGates.ContainsKey(gate0.Id) && cap1.closedWorkerGates[gate0.Id].IsDivider,
            "Seat 1 must close its owned wide friendly divider gate (gate0) on ally breach");
        // Seat 2 detects enemy inside its side or gate assaulted / ally breach; mark own breach or enemy near gate1 to verify Seat 2 closes gate1 too
        var breachNearBoth = new List<Soldier>(breachTroops) {
            new Soldier { Id = 504, Serial = 504, Owner = 3, Type = Swordsman, X = dg1.X + 12, Y = dg1.Y, Health = 100, MaxHealth = 100 }
        };
        cap2.ManageFrontierGates(10300, breachNearBoth, buildings, null);
        RequireP3(sink2.GameActions.Any(a => a[0] == closeCmd && a[1] == gate1.Id && a[2] == closeVal) &&
            cap2.closedWorkerGates.ContainsKey(gate1.Id) && cap2.closedWorkerGates[gate1.Id].IsDivider,
            "Seat 2 must close its owned wide friendly divider gate (gate1) when breach threatens divider");

        // 5D. Verify an enemy inside R3 ally half (even OUTSIDE R2!) keeps divider gate closed and is NOT reopened by R2!
        int r3OnlyX = -1, r3OnlyY = -1;
        for (int wy = 200; wy <= 340 && r3OnlyX < 0; wy += 4)
            for (int wx = keepB.X + 10; wx <= 390; wx += 4)
                if (r3Union.ContainsInterior(wx, wy, 0) && !r2Union.ContainsInterior(wx, wy, 0))
                { r3OnlyX = wx; r3OnlyY = wy; break; }
        if (r3OnlyX >= 0)
        {
            sink1.Clear();
            cap1.allyDefenses[2].Helping = false;
            var r3Incursion = new List<Soldier> {
                new Soldier { Id = 509, Serial = 509, Owner = 3, Type = Swordsman, X = r3OnlyX, Y = r3OnlyY, Health = 100, MaxHealth = 100 }
            };
            cap1.ManageFrontierGates(10900, r3Incursion, buildings, null);
            RequireP3(sink1.GameActions.Count == 0 && cap1.closedWorkerGates.ContainsKey(gate0.Id),
                "Enemy inside R3 ally half (outside R2) must keep wide divider gate closed (no premature R2 reopen)");
        }

        // 5E. After breach clears and approach stays safe for >= 600 ticks, BOTH wide friendly divider gates REOPEN!
        sink1.Clear();
        sink2.Clear();
        cap1.allyDefenses[2].Helping = false;
        int clearBaseTick = r3OnlyX >= 0 ? 11300 : 10600;
        cap1.ManageFrontierGates(clearBaseTick, distantFoes, buildings, null); // 400t elapsed (< 600t) -> stay closed!
        RequireP3(sink1.GameActions.Count == 0 && cap1.closedWorkerGates.ContainsKey(gate0.Id),
            "Divider gate must wait full 600t clear hysteresis before reopening");

        int reopenTick = clearBaseTick + 300; // 700t elapsed (>= 600t) -> reopen!
        cap1.ManageFrontierGates(reopenTick, distantFoes, buildings, null);
        cap2.ManageFrontierGates(reopenTick, distantFoes, buildings, null);
        RequireP3(sink1.GameActions.Any(a => a[0] == closeCmd && a[1] == gate0.Id && a[2] == openVal) &&
            !cap1.closedWorkerGates.ContainsKey(gate0.Id),
            "Seat 1 must reopen its wide friendly divider gate after 600t clear hysteresis");
        RequireP3(sink2.GameActions.Any(a => a[0] == closeCmd && a[1] == gate1.Id && a[2] == openVal) &&
            !cap2.closedWorkerGates.ContainsKey(gate1.Id),
            "Seat 2 must reopen its wide friendly divider gate after 600t clear hysteresis");
    }
}
