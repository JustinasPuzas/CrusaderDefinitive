using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Threading;
using Crusader.Game;
using E = EngineInterface;

internal static class BenchmarkRegressionsE2b4d215Checks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: BenchmarkRegressionsE2b4d215Checks (1: MP-Two Falls S1/S2 PlanRing1 non-null/non-colliding + relaxed-halo 48-iter latch + follower-first Shared Allied Union Ring 2 publish & adoption, 2: StoneBarracks mapper 87 true 10x10 [-2..+7] footprint + Bow Ridge (436,388) 4-fail BypassCurtain past 16..31t ProblemBand with <=15t Clearance negative control, 3: Tier B outpost >=2 tower threshold [1Sq+1Lk Crater Lake & >=2Lk Lookouts-only River Crossing] + wide-open 4-5Lk+1Sq preference + <2 ConstrainedFallback).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckBenchmarkRegressionsE2b4d215();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class RegE2OrderSink : INativeOrderSink
    {
        internal struct MapCall
        {
            public int Mapper, X, Y, MouseState;
        }

        internal readonly List<MapCall> MapCalls = new List<MapCall>();
        internal readonly List<int> StartedMappers = new List<int>();
        internal readonly List<int> Actions = new List<int>();

        public void Clear()
        {
            MapCalls.Clear();
            StartedMappers.Clear();
            Actions.Clear();
        }

        public int GameAction(int action, int structureId, int value, int value2)
        {
            Actions.Add(action);
            return 1;
        }

        public int StartMapAction(int mapper)
        {
            StartedMappers.Add(mapper);
            return 1;
        }

        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState)
        {
            MapCalls.Add(new MapCall { Mapper = mapper, X = x, Y = y, MouseState = mouseState });
            return 1;
        }

        public void SetAppMode(int appMode, int appSubMode) { }
    }

    internal static void CheckBenchmarkRegressionsE2b4d215()
    {
        CheckMpTwoFallsPlanRing1AndFollowerTriggeredUnion();
        CheckBowRidgeStoneBarracksTrue10x10AndBypassCurtainAt4Fails();
        CheckTierBOutpostTwoTowerThresholdAndWideOpenPreference();
    }

    private static void RequireE2(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("e2b4d215 check failed: " + reason);
    }

    private static int CellE2(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo OpenE2(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = 0x00
        };
    }

    private static E.LogicDebugInfo WallE2(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    private static E.LogicDebugInfo StairE2(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 40, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    private static E.LogicDebugInfo CliffE2(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x0080
        };
    }

    private static E.LogicDebugInfo SlopeE2(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000 | 0x0008
        };
    }

    private static void PaintStructureE2(Dictionary<int, E.LogicDebugInfo> tiles, int id, int x0, int y0, int w, int h, int height = 8)
    {
        for (int dx = 0; dx < w; dx++)
            for (int dy = 0; dy < h; dy++) {
                tiles[CellE2(x0 + dx, y0 + dy)] = new E.LogicDebugInfo {
                    structure_layer = id, path_connection_layer = 0, path_linkage_layer = 0,
                    height_layer = height, default_height_layer = height, logic_layer = 0x8000
                };
            }
    }

    private static void PaintKeepAndDoorsE2(Dictionary<int, E.LogicDebugInfo> tiles, List<Building> buildings, Building keep, int doorBaseId, int height = 8)
    {
        buildings.Add(keep);
        for (int dx = 0; dx <= 6; dx++)
            for (int dy = 0; dy <= 6; dy++) {
                int links = 255;
                if (dx == 0) links &= ~64;
                if (dx == 6) links &= ~4;
                if (dy == 0) links &= ~1;
                if (dy == 6) links &= ~16;
                tiles[CellE2(keep.X + dx, keep.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = keep.Id, path_connection_layer = 1, path_linkage_layer = links,
                    height_layer = height + 90, default_height_layer = height, logic_layer = 0x8000
                };
            }
        for (int d = 0; d < 3; d++) {
            var door = new Building { Id = doorBaseId + d, Owner = keep.Owner, Type = d == 0 ? 71 : d == 1 ? 73 : 72, X = keep.X + 2 + d, Y = keep.Y + 7 };
            buildings.Add(door);
            tiles[CellE2(door.X, door.Y)] = new E.LogicDebugInfo {
                structure_layer = door.Id, path_connection_layer = 1, path_linkage_layer = 255,
                height_layer = height, default_height_layer = height, logic_layer = 0x8000
            };
        }
    }

    private static void MaterializePlanE2(TeamEnclosure plan, int ownerSeat,
        Dictionary<int, E.LogicDebugInfo> tiles, List<Building> buildings, ref int nextId,
        HashSet<int> skipWalls = null, int height = 8)
    {
        foreach (var s in plan.Sites) {
            if (s.Mapper == WallMapper) {
                if (skipWalls != null && skipWalls.Contains(CellE2(s.X, s.Y))) continue;
                tiles[CellE2(s.X, s.Y)] = WallE2(ownerSeat, height);
            } else if (s.Mapper == StairMapper) {
                int sdx = Math.Sign(s.EndX - s.X), sdy = Math.Sign(s.EndY - s.Y);
                int len = Math.Max(Math.Abs(s.EndX - s.X), Math.Abs(s.EndY - s.Y));
                for (int step = 0; step <= len; step++)
                    tiles[CellE2(s.X + sdx * step, s.Y + sdy * step)] = StairE2(ownerSeat, height);
            } else if (IsStoneGateMapper(s.Mapper)) {
                int type = IsEastWestGateMapper(s.Mapper) ? 47 : 46;
                var g = new Building { Id = nextId++, Owner = ownerSeat, Type = type, X = s.X - 2, Y = s.Y - 2 };
                buildings.Add(g);
                for (int dx = -2; dx <= 2; dx++)
                    for (int dy = -2; dy <= 2; dy++) {
                        bool passage = IsEastWestGateMapper(s.Mapper) ? Math.Abs(dy) <= 1 : Math.Abs(dx) <= 1;
                        tiles[CellE2(s.X + dx, s.Y + dy)] = new E.LogicDebugInfo {
                            structure_layer = g.Id,
                            path_connection_layer = passage ? 1 : 0,
                            path_linkage_layer = passage ? 255 : 0,
                            height_layer = height, default_height_layer = height, logic_layer = 0x8000
                        };
                    }
            } else if (CastleTowerMapper(s.Mapper)) {
                int type = TowerStructureForMapper(s.Mapper);
                int lo = s.Mapper == SquareTowerMapper ? -3 : -1;
                int hi = s.Mapper == SquareTowerMapper ? 2 : 1;
                var tw = new Building { Id = nextId++, Owner = ownerSeat, Type = type, X = s.X + lo, Y = s.Y + lo };
                buildings.Add(tw);
                for (int dx = lo; dx <= hi; dx++)
                    for (int dy = lo; dy <= hi; dy++)
                        tiles[CellE2(s.X + dx, s.Y + dy)] = new E.LogicDebugInfo {
                            structure_layer = tw.Id, path_connection_layer = 1, path_linkage_layer = 255,
                            height_layer = height + 90, default_height_layer = height, logic_layer = 0x8000
                        };
            }
        }
    }

    private static TeamEnclosure BuildBoxPlanE2(Building keep, int l, int r, int t, int b, int gx, int gy, int gateMapper, HashSet<int> omitWalls = null)
    {
        var sites = new List<TeamEnclosure.Site>();
        bool ewGate = IsEastWestGateMapper(gateMapper);
        for (int x = l; x <= r; x++) {
            if (!(t == gy && Math.Abs(x - gx) <= 2) && (omitWalls == null || !omitWalls.Contains(CellE2(x, t))))
                sites.Add(new TeamEnclosure.Site { X = x, Y = t, Mapper = WallMapper });
            if (!(b == gy && Math.Abs(x - gx) <= 2) && (omitWalls == null || !omitWalls.Contains(CellE2(x, b))))
                sites.Add(new TeamEnclosure.Site { X = x, Y = b, Mapper = WallMapper });
        }
        for (int y = t + 1; y < b; y++) {
            if (!(l == gx && Math.Abs(y - gy) <= 2) && (omitWalls == null || !omitWalls.Contains(CellE2(l, y))))
                sites.Add(new TeamEnclosure.Site { X = l, Y = y, Mapper = WallMapper });
            if (!(r == gx && Math.Abs(y - gy) <= 2) && (omitWalls == null || !omitWalls.Contains(CellE2(r, y))))
                sites.Add(new TeamEnclosure.Site { X = r, Y = y, Mapper = WallMapper });
        }
        sites.Add(new TeamEnclosure.Site { X = gx, Y = gy, Mapper = gateMapper, OutX = ewGate ? (gx == l ? -1 : 1) : 0, OutY = ewGate ? 0 : (gy == t ? -1 : 1) });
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
                    bw.Write(s.EndX); bw.Write(s.EndY);
                    bw.Write(s.KeepPost); bw.Write(s.TowerAccess);
                    bw.Write(-1);
                }
                bw.Write(0);
                bw.Flush();
            }
            return TeamEnclosure.Import(Convert.ToBase64String(ms.ToArray()), new List<Building> { keep });
        }
    }

    private static Captain CreateCaptainE2(string lordName, Building homeKeep, Building foeKeep,
        Func<int, int, E.LogicDebugInfo> read, TeamEnclosure activePlan, out RegE2OrderSink sink,
        int[] enemySeats = null, int[] allySeats = null)
    {
        sink = new RegE2OrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) => {
            var field = typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (field == null) throw new MissingFieldException(typeof(Captain).Name, name);
            field.SetValue(cap, val);
        };
        set("seat", homeKeep.Owner);
        set("opponents", new HashSet<int>(enemySeats ?? new[] { foeKeep.Owner }));
        set("alliedLords", new HashSet<int>(allySeats ?? new int[0]));
        set("frontierName", lordName);
        set("specialty", FrontierLords.Role(lordName));
        set("frontierBuilders", allySeats == null || allySeats.Length == 0
            ? new[] { homeKeep.Owner }
            : new[] { homeKeep.Owner }.Concat(allySeats).Distinct().OrderBy(s => s).ToArray());
        set("home", homeKeep);
        set("enemy", foeKeep);
        set("playerOrders", new PlayerOrders(homeKeep.Owner, sink));
        set("readScore", (Func<E.multiplayer_stats_export>)(() => default(E.multiplayer_stats_export)));
        set("mapperAvailable", (Func<int, bool>)(m => true));
        set("gateTerrain", read);
        set("siegeTerrain", read);
        set("castleTerrain", read);
        set("layerTerrain", read);
        set("mineralTerrain", read);
        set("riderTerrain", read);
        set("resourceTerrain", read);
        set("shared", activePlan);
        set("ringStage", activePlan == null ? 0 : Math.Max(1, activePlan.PlanStage));
        set("counts", new Dictionary<int, int>());
        set("trials", new Dictionary<int, int>());
        set("lastTrial", new Dictionary<int, int>());
        set("events", new List<object>());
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
        set("closedWorkerGates", new Dictionary<int, ClosedWorkerGate>());
        set("allyDefenses", new Dictionary<int, AllyDefenses>());
        set("previousPerimeters", new List<TeamEnclosure>());
        set("layerObservedSites", new HashSet<string>());
        set("layerRepairSites", new Dictionary<TeamEnclosure, List<Site>>());
        set("layerCapacity", new Dictionary<TeamEnclosure, List<TeamEnclosure.CapacitySite>>());
        set("castleLayerChanges", new List<object>());
        set("castleServiceChanges", new List<object>());
        set("layerRejectedSites", new Dictionary<string, int>());
        set("layerServiceDiagnostics", new Dictionary<string, int>());
        set("layerPlacementRetryAfter", new Dictionary<string, int>());
        set("layerServiceAttempts", new List<LayerServiceAttempt>());
        set("recruitSiteRetryAfter", new Dictionary<int, int>());
        set("stockpileSiteRetryAfter", new Dictionary<int, int>());
        set("wallRequests", new Dictionary<int, string>());
        set("resourceRoads", new HashSet<int>());
        set("clearanceSectors", new Dictionary<int, ClearanceSector>());
        set("mannedMounts", new HashSet<uint>());
        set("frontierMoat", new List<MoatCell>());
        set("placement", new Random(42));
        cap.sharedDistance = TeamEnclosure.AlliedUnionMaxKeepDistance;
        cap.outerMargin = 30;
        cap.mapMin = 0;
        cap.mapMax = 800;
        cap.curtain = activePlan == null ? new List<Site>() : cap.CurtainWork().Select(LocalSite).ToList();
        return cap;
    }

    // -------------------------------------------------------------------------
    // 1. P0: MP-Two Falls S1 PlanRing1 regression & Follower-Triggered Shared Allied Union
    // -------------------------------------------------------------------------
    private static void CheckMpTwoFallsPlanRing1AndFollowerTriggeredUnion()
    {
        // 1A: Exact MP-Two Falls keep pair (292,390) & (324,359) (euclid=44.6) with cramped terrain around S1
        //     where the roomy allyBoxHalo=10 pass fails on S1's east/north edge (slopes at x=304..313 on y=392),
        //     forcing relaxed narrow keep-footprint halo (Ring1AllyKeepHalo=4) so BOTH S1 & S2 succeed cleanly!
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(CellE2(x, y), out t) ? t : OpenE2();
        };

        var s1Keep = new Building { Id = 10, Owner = 1, Type = 41, X = 292, Y = 390 };
        var s2Keep = new Building { Id = 11, Owner = 2, Type = 41, X = 324, Y = 359 };
        var foeKeep = new Building { Id = 20, Owner = 3, Type = 41, X = 120, Y = 120 };
        var buildings = new List<Building>();
        PaintKeepAndDoorsE2(tiles, buildings, s1Keep, 100);
        PaintKeepAndDoorsE2(tiles, buildings, s2Keep, 110);
        buildings.Add(foeKeep);

        // Place realistic S1 obstacle ridge blocking S1's east wall across the entire roomy-halo band [303..313] at y=392
        // (leaving 314..319 open under relaxed Ring1AllyKeepHalo=4 where safeR = 324 - 4 - 1 = 319!),
        // AND slopes north of S1 across [377..386] at x=295 (leaving 371..376 open under safeT = 359+7+4+1 = 371!).
        for (int sx = 303; sx <= 313; sx++) tiles[CellE2(sx, 392)] = SlopeE2();
        for (int sy = 377; sy <= 386; sy++) tiles[CellE2(295, sy)] = SlopeE2();

        var alliedKeeps = new List<Building> { s1Keep, s2Keep };
        TeamEnclosure r1S1 = null, r1S2 = null;
        Exception planErr = null;
        var worker = new Thread(() => {
            try {
                r1S1 = TeamEnclosure.PlanRing1(new List<Building> { s1Keep }, foeKeep, buildings, read, 800, alliedKeeps);
                r1S2 = TeamEnclosure.PlanRing1(new List<Building> { s2Keep }, foeKeep, buildings, read, 800, alliedKeeps);
            } catch (Exception ex) { planErr = ex; }
        });
        worker.IsBackground = true;
        worker.Start();
        RequireE2(worker.Join(1500) && planErr == null,
            "1A: PlanRing1 on cramped MP-Two Falls keeps (292,390)/(324,359) must terminate cleanly without exception or hang");
        RequireE2(r1S1 != null && r1S2 != null,
            "1A: BOTH S1 and S2 on cramped MP-Two Falls (292,390)/(324,359) must produce non-null PlanRing1 (s1=" +
            (r1S1 != null) + ", s2=" + (r1S2 != null) + ")");

        // Neither solo Ring 1 may collide with the other's actual 8x8 keep footprint + narrow door clearance (<= 4t outside keep)
        bool s1HitsS2Keep = r1S1.Sites.Any(s => s.X >= s2Keep.X - 3 && s.X <= s2Keep.X + 10 && s.Y >= s2Keep.Y - 3 && s.Y <= s2Keep.Y + 10);
        bool s2HitsS1Keep = r1S2.Sites.Any(s => s.X >= s1Keep.X - 3 && s.X <= s1Keep.X + 10 && s.Y >= s1Keep.Y - 3 && s.Y <= s1Keep.Y + 10);
        RequireE2(!s1HitsS2Keep, "1A: S1 Ring 1 must clear S2's 8x8 keep + narrow door clearance");
        RequireE2(!s2HitsS1Keep, "1A: S2 Ring 1 must clear S1's 8x8 keep + narrow door clearance");

        // Verify keep-core clearance invariant on S1 (walls must surround keep with >= 4 tiles clearance on all sides)
        int s1MinX = r1S1.Sites.Where(s => s.Mapper == WallMapper).Min(s => s.X);
        int s1MaxX = r1S1.Sites.Where(s => s.Mapper == WallMapper).Max(s => s.X);
        int s1MinY = r1S1.Sites.Where(s => s.Mapper == WallMapper).Min(s => s.Y);
        int s1MaxY = r1S1.Sites.Where(s => s.Mapper == WallMapper).Max(s => s.Y);
        RequireE2(s1MinX <= s1Keep.X - 4 && s1MaxX >= s1Keep.X + 11 && s1MinY <= s1Keep.Y - 4 && s1MaxY >= s1Keep.Y + 11,
            "1A: S1 relaxed Ring 1 must preserve keep-core clearance invariant (got [" + s1MinX + ".." + s1MaxX + "," + s1MinY + ".." + s1MaxY + "])");

        // 1B: Bounded 48-iteration latch termination specifically inside the relaxed halo pass (Ring1AllyKeepHalo=4):
        //     Block Pass 0 (210..221) so Pass 1 (halo=4, safeR=227) runs, and put 2 slopes at (227,203) & (226,203).
        var latchTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> latchRead = (x, y) => {
            E.LogicDebugInfo t;
            return latchTiles.TryGetValue(CellE2(x, y), out t) ? t : OpenE2();
        };
        var lk1 = new Building { Id = 30, Owner = 1, Type = 41, X = 200, Y = 200 };
        var lk2 = new Building { Id = 31, Owner = 2, Type = 41, X = 232, Y = 200 };
        var lFoe = new Building { Id = 32, Owner = 3, Type = 41, X = 100, Y = 200 };
        var lBuildings = new List<Building>();
        PaintKeepAndDoorsE2(latchTiles, lBuildings, lk1, 130);
        PaintKeepAndDoorsE2(latchTiles, lBuildings, lk2, 140);
        lBuildings.Add(lFoe);
        int relaxedSafeR = lk2.X - TeamEnclosure.Ring1AllyKeepHalo - 1; // 227
        for (int sx = lk1.X + 10; sx <= lk2.X - TeamEnclosure.PreferredRing1AllyKeepHalo - 1; sx++)
            latchTiles[CellE2(sx, 203)] = SlopeE2();
        latchTiles[CellE2(relaxedSafeR, 203)] = SlopeE2();
        latchTiles[CellE2(relaxedSafeR - 1, 203)] = SlopeE2();
        TeamEnclosure latchPlan = null;
        var latchThread = new Thread(() => {
            latchPlan = TeamEnclosure.PlanRing1(new List<Building> { lk1 }, lFoe, lBuildings, latchRead, 800, new List<Building> { lk1, lk2 });
        });
        latchThread.IsBackground = true;
        latchThread.Start();
        RequireE2(latchThread.Join(1500) && latchPlan != null,
            "1B: Relaxed halo=4 pass must latch trimR past 2-tile obstacle at safeR/safeR-1 and terminate cleanly");
        int latchMaxX = latchPlan.Sites.Where(s => s.Mapper == WallMapper).Max(s => s.X);
        RequireE2(latchMaxX < relaxedSafeR - 1 && latchMaxX >= lk1.X + 11,
            "1B: Relaxed trimmed east wall must sit cleanly in (221..225), got " + latchMaxX);

        // 1C: Follower-triggered Shared Allied Union Ring 2 on exact MP-Two Falls keeps (292,390)/(324,359):
        //     S2 (follower, seat 2) seals Ring 1 FIRST while S1 (architect, seat 1) has NO Ring 1 towers and
        //     unsealed Ring 1 -> S2 plans & publishes Shared Allied Union Ring 2, and S1 adopts it live!
        var unionTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> unionRead = (x, y) => {
            E.LogicDebugInfo t;
            return unionTiles.TryGetValue(CellE2(x, y), out t) ? t : OpenE2();
        };
        var uBuildings = new List<Building>();
        PaintKeepAndDoorsE2(unionTiles, uBuildings, s1Keep, 200);
        PaintKeepAndDoorsE2(unionTiles, uBuildings, s2Keep, 210);
        uBuildings.Add(foeKeep);
        var uR1S1 = TeamEnclosure.PlanRing1(new List<Building> { s1Keep }, foeKeep, uBuildings, unionRead, 800, alliedKeeps);
        var uR1S2 = TeamEnclosure.PlanRing1(new List<Building> { s2Keep }, foeKeep, uBuildings, unionRead, 800, alliedKeeps);
        RequireE2(uR1S1 != null && uR1S2 != null, "1C setup: both open MP-Two Falls Ring 1 plans must succeed");

        // Materialize ONLY S2's Ring 1 (sealed!), leaving S1's Ring 1 unbuilt (0 towers, unsealed).
        int nextId = 500;
        MaterializePlanE2(uR1S2, 2, unionTiles, uBuildings, ref nextId);
        RequireE2(uR1S2.IsClosed(uBuildings, unionRead) && !uR1S1.IsClosed(uBuildings, unionRead),
            "1C setup: S2 Ring 1 must be sealed while S1 Ring 1 remains unsealed");

        string tmpDir = Path.Combine(Path.GetTempPath(), "mp-two-falls-e2b4d215-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try {
            string council = Path.Combine(tmpDir, "council.txt");
            RegE2OrderSink sink1, sink2;
            var cap1 = CreateCaptainE2("The Copper Rider", s1Keep, foeKeep, unionRead, uR1S1, out sink1, new[] { 3 }, new[] { 2 });
            var cap2 = CreateCaptainE2("The Bellfounder", s2Keep, foeKeep, unionRead, uR1S2, out sink2, new[] { 3 }, new[] { 1 });
            cap1.councilFile = council;
            cap2.councilFile = council;
            cap1.peaceActive = false;
            cap2.peaceActive = false;
            cap1.ringStage = 1;
            cap2.ringStage = 1;
            cap2.enclosed = true;

            E.PlayStateReturnData hud2 = default(E.PlayStateReturnData);
            hud2.game_time = 61000;
            hud2.total_food = 80;
            hud2.gold = 400;
            hud2.resources[GoodStone] = 15; // >= 8st Ring 2 floor, < 40st old floor!
            hud2.lord_alive[0] = 1; hud2.lord_alive[1] = 1; hud2.lord_alive[2] = 1;
            hud2.teams[0] = 1; hud2.teams[1] = 1; hud2.teams[2] = 2;

            // Verify CanSurveyOuterRingGrowth enables allied Ring 1 seats at 15 stone (< 40 stone)!
            RequireE2(cap2.CanSurveyOuterRingGrowth(&hud2),
                "1C: CanSurveyOuterRingGrowth must allow sealed allied Ring 1 seat to survey Shared Allied Union Ring 2 at 15st/400g");

            var own2 = uBuildings.Where(b => b.Owner == 2).ToList();
            cap2.nextGrowthSurvey = 0;
            cap2.GrowFrontier(61000, &hud2, own2, uBuildings);

            RequireE2(cap2.ringStage == 2 && cap2.shared != null && cap2.shared.IsAlliedUnion && cap2.shared.Keeps.Count == 2,
                "1C: Follower S2 sealing Ring 1 first must plan & publish Shared Allied Union Ring 2");
            RequireE2(!String.IsNullOrEmpty(cap2.wallPlanPath) && File.Exists(cap2.wallPlanPath) &&
                cap2.seat != cap2.shared.Keeps.Min(k => k.Owner),
                "1C: Follower S2 must publish council wall file and satisfy IsFollowerSharedWallState (sharedWallAdopted=true)");

            // Architect S1 runs SyncFrontierWalls on tick % 60 == 0 -> adopts S2's published Shared Allied Union Ring 2!
            cap1.SyncFrontierWalls(61020, uBuildings);
            RequireE2(cap1.ringStage == 2 && cap1.shared != null && cap1.shared.IsAlliedUnion &&
                cap1.wallPlanPath == cap2.wallPlanPath && cap1.wallRevision == cap2.wallRevision,
                "1C: Architect S1 must adopt follower S2's published Shared Allied Union Ring 2 via SyncFrontierWalls");

            // Also verify peace-time grace window when architect HAS standing Ring 1 towers:
            string councilPeace = Path.Combine(tmpDir, "council-peace.txt");
            var peaceBuildings = new List<Building>(uBuildings);
            peaceBuildings.Add(new Building { Id = 999, Owner = 1, Type = 74, X = s1Keep.X - 10, Y = s1Keep.Y - 10 });
            RegE2OrderSink sinkPeace;
            var capPeace = CreateCaptainE2("The Bellfounder", s2Keep, foeKeep, unionRead, uR1S2, out sinkPeace, new[] { 3 }, new[] { 1 });
            capPeace.councilFile = councilPeace;
            capPeace.peaceActive = true;
            capPeace.peaceEndClock = 90000;
            capPeace.ringStage = 1;
            capPeace.enclosed = true;
            capPeace.nextGrowthSurvey = 0;
            hud2.game_time = 82000; // P1_PreBellFortify (rem = 8000 <= fortify lead)
            capPeace.GrowFrontier(82000, &hud2, own2, peaceBuildings);
            RequireE2(capPeace.ringStage == 1 && !File.Exists(capPeace.FrontierWallPath(alliedKeeps)),
                "1C: During peace P1 when architect has Ring 1 towers, follower waits through grace window on first survey");
            capPeace.nextGrowthSurvey = 0;
            hud2.game_time = 82700; // +700t >= 600t FollowerUnionGraceTicks
            capPeace.GrowFrontier(82700, &hud2, own2, peaceBuildings);
            RequireE2(capPeace.ringStage == 2 && capPeace.shared != null && capPeace.shared.IsAlliedUnion,
                "1C: After FollowerUnionGraceTicks expire with no architect publication, follower publishes Shared Allied Union Ring 2");
        } finally {
            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
        }
    }

    // -------------------------------------------------------------------------
    // 2. P1: Bow Ridge StoneBarracks (mapper 87) true 10x10 [-2..+7] & 436,388 BypassCurtain
    // -------------------------------------------------------------------------
    private static void CheckBowRidgeStoneBarracksTrue10x10AndBypassCurtainAt4Fails()
    {
        // 2A: Pure DE 2.8.2 10x10 [-2..+7] footprint validation (Quadrants Q1/Q2/Q3 [+3..+7] drop-offs/rocks/structures!)
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(CellE2(x, y), out t) ? t : OpenE2(140);
        };
        int cx = 410, cy = 360;
        RequireE2(CastleServicePolicy.StoneBarracksMinOffset == -2 && CastleServicePolicy.StoneBarracksMaxOffset == 7,
            "2A: StoneBarracks native offset bounds must be exact DE 2.8.2 10x10 [-2..+7]");
        RequireE2(CastleServicePolicy.StoneBarracksFootprintValid(cx, cy, read),
            "2A: Uniform flat 10x10 [-2..+7] pad must be valid");

        // Terraced height drop-off in Q1 (+5, 0), Q2 (0, +6), Q3 (+7, +7) — old 5x5/6x6 checks missed ALL three!
        int[][] qDropOffsets = { new[] { 5, 0 }, new[] { 0, 6 }, new[] { 7, 7 }, new[] { 3, 3 } };
        foreach (var off in qDropOffsets) {
            tiles[CellE2(cx + off[0], cy + off[1])] = OpenE2(120); // 20-unit terrace drop-off!
            RequireE2(!CastleServicePolicy.StoneBarracksFootprintValid(cx, cy, read),
                "2A: Terrace drop-off at (" + off[0] + "," + off[1] + ") inside 10x10 must reject StoneBarracks");
            tiles.Remove(CellE2(cx + off[0], cy + off[1]));
        }

        // Standing structure in Q3 (+6, +6) -> REJECT
        tiles[CellE2(cx + 6, cy + 6)] = new E.LogicDebugInfo {
            structure_layer = 55, path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = 140, default_height_layer = 140, logic_layer = 0x8000
        };
        RequireE2(!CastleServicePolicy.StoneBarracksFootprintValid(cx, cy, read),
            "2A: Occupied tile in Q3 (+6,+6) must reject StoneBarracks");
        tiles.Remove(CellE2(cx + 6, cy + 6));

        // Mineral deposit in Q1 (+5, +1) -> REJECT
        var ironTile = OpenE2(140);
        ironTile.town_iron = 10;
        tiles[CellE2(cx + 5, cy + 1)] = ironTile;
        RequireE2(!CastleServicePolicy.StoneBarracksFootprintValid(cx, cy, read),
            "2A: Iron tile in Q1 (+5,+1) must reject StoneBarracks");
        tiles.Remove(CellE2(cx + 5, cy + 1));

        // Obstacles strictly outside [-2..+7] (dx=-3, dy=-3, dx=+8, dy=+8) -> MUST STILL ACCEPT!
        tiles[CellE2(cx - 3, cy)] = CliffE2(140);
        tiles[CellE2(cx, cy - 3)] = CliffE2(140);
        tiles[CellE2(cx + 8, cy)] = CliffE2(140);
        tiles[CellE2(cx, cy + 8)] = CliffE2(140);
        RequireE2(CastleServicePolicy.StoneBarracksFootprintValid(cx, cy, read),
            "2A: Obstacles strictly outside [-2..+7] (-3 and +8) must not reject a valid flat 10x10 StoneBarracks pad");

        // 2B: Bow Ridge terraced placement: closer 6x6 shelf (where Mills/Bakeries fit, but +3..+7 drops off!)
        //     vs farther genuine 10x10 [-2..+7] flat pad -> BOTH LayerPlacement & FindInitialRecruitSite reject
        //     the deceptive 6x6 shelf and select the true 10x10 flat pad!
        var brTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> brRead = (x, y) => {
            E.LogicDebugInfo t;
            return brTiles.TryGetValue(CellE2(x, y), out t) ? t : CliffE2(180);
        };
        // Sloped interior plateau [288..314, 288..314] (height varies -> no inner StoneBarracks)
        for (int x = 288; x <= 314; x++)
            for (int y = 288; y <= 314; y++)
                brTiles[CellE2(x, y)] = OpenE2(180 - ((x + y) % 3) * 2);
        // Walkable smooth ramp south from gate (303, 315) descending 180 -> 148 over y=315..324, then walkable 148 corridor y=325..345
        for (int x = 301; x <= 306; x++) {
            for (int y = 315; y <= 324; y++)
                brTiles[CellE2(x, y)] = OpenE2(180 - (y - 314) * 3);
            for (int y = 325; y <= 345; y++)
                brTiles[CellE2(x, y)] = OpenE2(148);
        }
        // Deceptive closer 6x6 flat shelf [307..312, 325..330] at height 150 (drops to height 120 at x>=313 / y>=331!).
        // Old 6x6 [-3..+2] accepted cursor (310, 328) and burned native refusals on Bow Ridge!
        for (int x = 307; x <= 315; x++)
            for (int y = 325; y <= 335; y++)
                brTiles[CellE2(x, y)] = OpenE2((x <= 312 && y <= 330) ? 150 : (y <= 333 ? 120 : 148));
        // Genuine exact 10x10 flat terrace [307..316, 336..345] at height 150 (cursor (309, 338) -> [-2..+7] = [307..316, 336..345]!)
        for (int x = 307; x <= 316; x++)
            for (int y = 336; y <= 345; y++)
                brTiles[CellE2(x, y)] = OpenE2(150);

        var brKeep = new Building { Id = 10, Owner = 1, Type = 41, X = 300, Y = 300 };
        var brEnemy = new Building { Id = 20, Owner = 2, Type = 41, X = 120, Y = 120 };
        var brBuildings = new List<Building>();
        PaintKeepAndDoorsE2(brTiles, brBuildings, brKeep, 100, 180);
        brBuildings.Add(brEnemy);
        var brR1 = BuildBoxPlanE2(brKeep, 287, 315, 287, 315, 303, 315, GateNorthSouthMapper);
        RegE2OrderSink brSink;
        var brCap = CreateCaptainE2("The Copper Rider", brKeep, brEnemy, brRead, brR1, out brSink);
        brCap.peaceActive = true;
        brCap.layerPlacementTick = 2000;

        // Precondition: old 6x6 check would have passed on deceptive shelf (310, 328), while true 10x10 rejects it!
        RequireE2(CastleServicePolicy.FlatServiceFootprint(310, 328, brRead, -3, 2) &&
            !CastleServicePolicy.StoneBarracksFootprintValid(310, 328, brRead),
            "2B precondition: deceptive shelf (310,328) passes old 6x6 [-3..+2] but fails true DE 2.8.2 10x10 [-2..+7]");

        var barracksPlan = new Plan("barracks", 1, 40);
        int bx = brKeep.X, by = brKeep.Y;
        RequireE2(brCap.LayerPlacement(barracksPlan, brBuildings, ref bx, ref by) && bx == 309 && by == 338,
            "2B: LayerPlacement must reject deceptive 6x6 shelf (310,328) and pick true 10x10 flat pad (309,338), got (" + bx + "," + by + ")");

        var ownBr = brBuildings.Where(b => b.Owner == 1).ToList();
        var initSite = brCap.FindInitialRecruitSite(barracksPlan, 2000, 22, ownBr, brBuildings);
        RequireE2(initSite != null && initSite.X == 309 && initSite.Y == 338,
            "2B: FindInitialRecruitSite must also reject deceptive 6x6 shelf and pick true 10x10 pad (309,338), got " +
            (initSite == null ? "null" : initSite.X + "," + initSite.Y));

        // 2C: Bow Ridge Ring 1 wall (436,388) failing 4 attempts -> wakes at +120t (not +1800t), invokes BypassCurtain
        //     even when an enemy skirmisher sits in the 16..31t ProblemBand / R_clear band, and seals cleanly!
        var byTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> byRead = (x, y) => {
            E.LogicDebugInfo t;
            return byTiles.TryGetValue(CellE2(x, y), out t) ? t : OpenE2();
        };
        var byKeep = new Building { Id = 10, Owner = 1, Type = 41, X = 420, Y = 385 };
        var byEnemy = new Building { Id = 20, Owner = 2, Type = 41, X = 120, Y = 385 };
        var byBuildings = new List<Building>();
        PaintKeepAndDoorsE2(byTiles, byBuildings, byKeep, 100);
        byBuildings.Add(byEnemy);

        var byPlan = BuildBoxPlanE2(byKeep, 408, 436, 372, 404, 408, 388, GateEastWestMapper, new HashSet<int> { CellE2(436, 387) });
        int byNextId = 700;
        MaterializePlanE2(byPlan, 1, byTiles, byBuildings, ref byNextId, new HashSet<int> { CellE2(436, 388), CellE2(436, 387) });
        byTiles[CellE2(436, 387)] = CliffE2();

        RegE2OrderSink bySink;
        var byCap = CreateCaptainE2("The Copper Rider", byKeep, byEnemy, byRead, byPlan, out bySink);
        byCap.ringStage = 1;
        byCap.enclosed = false;
        byCap.peaceActive = false;
        byCap.nextBypass = 0;

        var stuck436 = byCap.curtain.First(s => s.Mapper == WallMapper && s.X == 436 && s.Y == 388);
        stuck436.Tries = 3; // Next attempt is Attempt #4!
        stuck436.Next = 0;

        E.PlayStateReturnData byHud = default(E.PlayStateReturnData);
        byHud.game_time = 66000;
        byHud.total_food = 100;
        byHud.gold = 600;
        byHud.resources[GoodStone] = 60;
        var byOwn = byBuildings.Where(b => b.Owner == 1).ToList();

        // Attempt #4 at tick 66000 -> Tries becomes 4 and Next MUST be 66120 (+120t, NOT +1800t)!
        byCap.observedAllEnemyUnits = new List<Soldier>();
        byCap.BuildCurtain(66000, &byHud, byOwn, byBuildings, false);
        RequireE2(stuck436.Tries == 4 && stuck436.Next == 66120,
            "2C: Attempt #4 on Ring 1 wall (436,388) must schedule quick +120t retry for BypassCurtain (got Tries=" +
            stuck436.Tries + ", Next=" + stuck436.Next + ")");
        byCap.drawing = null; // native refused attempt #4

        // Negative control: enemy camper at distance 10 (<= 15t native block) MUST pause via Clearance (NO false bypass!)
        var closeCamper = new List<Soldier> {
            new Soldier { Serial = 5001, Owner = 2, Type = Archer, X = 446, Y = 388 } // dist = 10 <= 15
        };
        byCap.observedAllEnemyUnits = closeCamper;
        byHud.game_time = 66120;
        byCap.BuildCurtain(66120, &byHud, byOwn, byBuildings, false);
        RequireE2(byCap.curtain.Any(s => s.Mapper == WallMapper && s.X == 436 && s.Y == 388),
            "2C negative control: enemy inside native 15-tile block radius (dist=10) must NOT falsely trigger BypassCurtain");

        // Now move the enemy to distance 22 (> 15t native block, inside 16..31t ProblemBand & Clearance R_clear/VerifyClear!):
        // BuildCurtain MUST invoke BypassCurtain around (436,388) instead of stalling at Tries==4!
        var midBandSkirmisher = new List<Soldier> {
            new Soldier { Serial = 5002, Owner = 2, Type = Archer, X = 458, Y = 388 } // dist = 22 (in 16..31t band!)
        };
        byCap.observedAllEnemyUnits = midBandSkirmisher;
        byHud.game_time = 66140;
        byCap.BuildCurtain(66140, &byHud, byOwn, byBuildings, false);
        RequireE2(!byCap.curtain.Any(s => s.Mapper == WallMapper && s.X == 436 && s.Y == 388),
            "2C: 4x-failed Ring 1 wall (436,388) with enemy only in 16..31t band (dist=22) MUST invoke BypassCurtain and replace (436,388)");

        // Materialize bypassed replacement walls -> Ring 1 seals cleanly!
        foreach (var s in byPlan.Sites.Where(s => s.Mapper == WallMapper))
            byTiles[CellE2(s.X, s.Y)] = WallE2(1);
        RequireE2(byPlan.LayerSealed(byBuildings, byRead),
            "2C: Ring 1 must seal cleanly (LayerSealed=true) after bypassing (436,388)");
    }

    // -------------------------------------------------------------------------
    // 3. P1: Tier B Fortified Outpost >=2 tower threshold (Crater Lake / River Crossing vs Wide Open)
    // -------------------------------------------------------------------------
    private static void CheckTierBOutpostTwoTowerThresholdAndWideOpenPreference()
    {
        // 3A: Direct truth table on MeetsOutpostTowerMinimum
        RequireE2(!TeamEnclosure.MeetsOutpostTowerMinimum(0, 0), "3A: 0Lk+0Sq must fail");
        RequireE2(!TeamEnclosure.MeetsOutpostTowerMinimum(1, 0), "3A: 1Lk+0Sq must fail (<2 total)");
        RequireE2(!TeamEnclosure.MeetsOutpostTowerMinimum(0, 1), "3A: 0Lk+1Sq must fail (<2 total)");
        RequireE2(TeamEnclosure.MeetsOutpostTowerMinimum(1, 1), "3A: 1Lk+1Sq must qualify (>=2 total)");
        RequireE2(TeamEnclosure.MeetsOutpostTowerMinimum(2, 0), "3A: 2Lk+0Sq must qualify (>=2 Lookouts)");
        RequireE2(TeamEnclosure.MeetsOutpostTowerMinimum(4, 1), "3A: 4Lk+1Sq must qualify");

        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 200 };

        // 3B: Constrained Crater Lake-style mineral shelf fitting EXACTLY 1 Square + 1 Lookout (2 towers)
        var clTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> clRead = (x, y) => {
            E.LogicDebugInfo t;
            return clTiles.TryGetValue(CellE2(x, y), out t) ? t : OpenE2();
        };
        var clBuildings = new List<Building>();
        PaintKeepAndDoorsE2(clTiles, clBuildings, keep, 100);
        clBuildings.Add(enemyKeep);
        var clMine1 = new Building { Id = 33, Owner = 1, Type = IronMine, X = 290, Y = 198 };
        var clMine2 = new Building { Id = 34, Owner = 1, Type = Quarry, X = 295, Y = 200 };
        clBuildings.Add(clMine1); clBuildings.Add(clMine2);
        PaintStructureE2(clTiles, clMine1.Id, clMine1.X, clMine1.Y, 4, 4);
        PaintStructureE2(clTiles, clMine2.Id, clMine2.X, clMine2.Y, 6, 6);
        // Cliffs on N (y<=189), S (y>=209), and E (x>=303): ONLY the 19-tile west built wall carries gate + 1Sq + 1Lk!
        for (int x = 250; x <= 345; x++) {
            for (int y = 150; y <= 189; y++) clTiles[CellE2(x, y)] = CliffE2();
            for (int y = 209; y <= 250; y++) clTiles[CellE2(x, y)] = CliffE2();
        }
        for (int x = 303; x <= 345; x++)
            for (int y = 189; y <= 209; y++) clTiles[CellE2(x, y)] = CliffE2();

        var clR1 = BuildBoxPlanE2(keep, 178, 224, 178, 224, 224, 200, GateEastWestMapper);
        int clNextId = 500;
        MaterializePlanE2(clR1, 1, clTiles, clBuildings, ref clNextId);

        TeamEnclosure.OutpostBlueprintInfo clInfo;
        HashSet<int> clRoads;
        var clPlan = TeamEnclosure.PlanResourceOutpost(keep, new List<Building> { clMine1, clMine2 }, enemyKeep,
            clBuildings, clRead, new[] { clR1 }, out clInfo, out clRoads);
        RequireE2(clPlan != null && clInfo != null && clInfo.Status == OutpostRecipeStatus.FullRecipe,
            "3B: Constrained Crater Lake shelf fitting 1Sq+1Lk must succeed as FullRecipe (reason=" +
            (clInfo == null ? "null" : clInfo.Reason) + ")");
        RequireE2(clInfo.SquareCount == 1 && clInfo.LookoutCount == 1 && clInfo.VerifiedStairs == 2,
            "3B: Constrained Crater Lake outpost must have 1 Square + 1 Lookout + 2 verified stairs (got sq=" +
            clInfo.SquareCount + ", lk=" + clInfo.LookoutCount + ", st=" + clInfo.VerifiedStairs + ")");

        // SurveyResourcePerimeter adopts the 1Sq+1Lk Tier B outpost and graduates/releases Tier A when built & manned!
        RegE2OrderSink clSink;
        var clCap = CreateCaptainE2("The Copper Rider", keep, enemyKeep, clRead, clR1, out clSink);
        clCap.ringStage = 1;
        clCap.peaceActive = true;
        E.PlayStateReturnData richHud = default(E.PlayStateReturnData);
        richHud.gold = 3000; richHud.total_food = 90; richHud.resources[GoodStone] = 350;
        var clOwn = clBuildings.Where(b => b.Owner == 1).ToList();
        clCap.SurveyResourcePerimeter(20000, &richHud, clOwn, clBuildings, new List<Soldier>());
        RequireE2(clCap.resourcePerimeter != null && clCap.ResourceOutpostStatus == OutpostRecipeStatus.FullRecipe && !clCap.resourceOutpostFallback,
            "3B: SurveyResourcePerimeter must commit constrained 1Sq+1Lk Tier B outpost instead of ConstrainedFallback");

        // Materialize the 1Sq+1Lk outpost + Ballista + tower shooters -> IsTierBOutpostStandingAndManned MUST return true!
        MaterializePlanE2(clCap.resourcePerimeter, 1, clTiles, clBuildings, ref clNextId);
        var clTroops = new List<Soldier>();
        uint unitSerial = 9000;
        var sqBld = clBuildings.First(b => b.Owner == 1 && b.Type == SquareTower);
        var lkBld = clBuildings.First(b => b.Owner == 1 && b.Type == LookoutTower);
        uint balSerial = unitSerial++;
        clTroops.Add(new Soldier { Serial = balSerial, Owner = 1, Type = MountedBallista, X = sqBld.X + 2, Y = sqBld.Y + 2, Elevation = 90 });
        clCap.mannedMounts.Add(balSerial);
        for (int i = 0; i < 4; i++)
            clTroops.Add(new Soldier { Serial = unitSerial++, Owner = 1, Type = Crossbowman, X = sqBld.X + 1, Y = sqBld.Y + 1, Elevation = 90 });
        for (int i = 0; i < 2; i++)
            clTroops.Add(new Soldier { Serial = unitSerial++, Owner = 1, Type = Archer, X = lkBld.X + 1, Y = lkBld.Y + 1, Elevation = 90 });
        RequireE2(clCap.IsTierBOutpostStandingAndManned(clBuildings, clTroops, clRead),
            "3B: Built & manned 1Sq+1Lk Tier B outpost must graduate (IsTierBOutpostStandingAndManned=true)");

        // 3C: Constrained River Crossing-style cliff-pocketed shelf where every tower pocket along the west
        //     approach is 4 tiles tall between cliff fins (fitting 3x3 Lookouts, blocking 6x6 Square Towers!),
        //     so the planner qualifies with >= 2 Lookouts (0 Square) AND graduates cleanly without a Ballista!
        var rcTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> rcRead = (x, y) => {
            E.LogicDebugInfo t;
            return rcTiles.TryGetValue(CellE2(x, y), out t) ? t : OpenE2();
        };
        var rcBuildings = new List<Building>();
        PaintKeepAndDoorsE2(rcTiles, rcBuildings, keep, 120);
        rcBuildings.Add(enemyKeep);
        var rcMine1 = new Building { Id = 43, Owner = 1, Type = IronMine, X = 290, Y = 196 };
        var rcMine2 = new Building { Id = 44, Owner = 1, Type = Quarry, X = 295, Y = 197 };
        rcBuildings.Add(rcMine1); rcBuildings.Add(rcMine2);
        PaintStructureE2(rcTiles, rcMine1.Id, rcMine1.X, rcMine1.Y, 4, 4);
        PaintStructureE2(rcTiles, rcMine2.Id, rcMine2.X, rcMine2.Y, 6, 6);
        // Cliffs on N (y<=186), S (y>=206), E (x>=303), plus narrow 1-tile west cliff fins at y=194 and y=200
        // (stopping at x=282 so the interior courtyard x=283..302 stays fully connected!).
        // Pockets: north [187..193] (7t -> haul gate only), middle [195..199] (5t -> 3x3 Lookout, NO 6x6 Square!),
        // south [201..205] (5t -> 3x3 Lookout, NO 6x6 Square!). Total built wall = 17 >= 16!
        for (int x = 250; x <= 345; x++) {
            for (int y = 150; y <= 186; y++) rcTiles[CellE2(x, y)] = CliffE2();
            for (int y = 206; y <= 250; y++) rcTiles[CellE2(x, y)] = CliffE2();
        }
        for (int x = 303; x <= 345; x++)
            for (int y = 186; y <= 206; y++) rcTiles[CellE2(x, y)] = CliffE2();
        for (int x = 250; x <= 282; x++) {
            rcTiles[CellE2(x, 194)] = CliffE2();
            rcTiles[CellE2(x, 200)] = CliffE2();
        }

        var rcR1 = BuildBoxPlanE2(keep, 178, 224, 178, 224, 224, 200, GateEastWestMapper);
        int rcNextId = 700;
        MaterializePlanE2(rcR1, 1, rcTiles, rcBuildings, ref rcNextId);

        TeamEnclosure.OutpostBlueprintInfo rcInfo;
        HashSet<int> rcRoads;
        var rcPlan = TeamEnclosure.PlanResourceOutpost(keep, new List<Building> { rcMine1, rcMine2 }, enemyKeep,
            rcBuildings, rcRead, new[] { rcR1 }, out rcInfo, out rcRoads);
        RequireE2(rcPlan != null && rcInfo != null && rcInfo.Status == OutpostRecipeStatus.FullRecipe &&
            rcInfo.SquareCount == 0 && rcInfo.LookoutCount >= 2 && rcInfo.VerifiedStairs == rcInfo.LookoutCount,
            "3C: River Crossing narrow ledge blocking 7x7 Square Tower must still qualify with >=2 Lookouts (got sq=" +
            (rcInfo == null ? -1 : rcInfo.SquareCount) + ", lk=" + (rcInfo == null ? -1 : rcInfo.LookoutCount) +
            ", reason=" + (rcInfo == null ? "null" : rcInfo.Reason) + ")");

        // Materialize the Lookouts-only Tier B outpost -> IsTierBOutpostStandingAndManned graduates cleanly with 0 Square / 0 Ballista!
        RegE2OrderSink rcSink;
        var rcCap = CreateCaptainE2("The Copper Rider", keep, enemyKeep, rcRead, rcR1, out rcSink);
        rcCap.resourcePerimeter = rcPlan;
        MaterializePlanE2(rcPlan, 1, rcTiles, rcBuildings, ref rcNextId);
        var rcTroops = new List<Soldier>();
        foreach (var tw in rcBuildings.Where(b => b.Owner == 1 && b.Type == LookoutTower)) {
            for (int i = 0; i < 2; i++)
                rcTroops.Add(new Soldier { Serial = unitSerial++, Owner = 1, Type = Archer, X = tw.X + 1, Y = tw.Y + 1, Elevation = 90 });
        }
        RequireE2(rcCap.IsTierBOutpostStandingAndManned(rcBuildings, rcTroops, rcRead),
            "3C: Lookouts-only (>=2 Lookouts, 0 Square) Tier B outpost must graduate cleanly without requiring a Ballista");

        // 3D: Wide open mineral patch STILL prefers 4-5 Lookouts + 1 Square (never stops early at 2 towers!)
        var openTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> openRead = (x, y) => {
            E.LogicDebugInfo t;
            return openTiles.TryGetValue(CellE2(x, y), out t) ? t : OpenE2();
        };
        var openBuildings = new List<Building>();
        PaintKeepAndDoorsE2(openTiles, openBuildings, keep, 140);
        openBuildings.Add(enemyKeep);
        var oMine1 = new Building { Id = 53, Owner = 1, Type = IronMine, X = 290, Y = 198 };
        var oMine2 = new Building { Id = 54, Owner = 1, Type = Quarry, X = 295, Y = 203 };
        openBuildings.Add(oMine1); openBuildings.Add(oMine2);
        PaintStructureE2(openTiles, oMine1.Id, oMine1.X, oMine1.Y, 4, 4);
        PaintStructureE2(openTiles, oMine2.Id, oMine2.X, oMine2.Y, 6, 6);
        var openR1 = BuildBoxPlanE2(keep, 178, 224, 178, 224, 224, 200, GateEastWestMapper);
        int openNextId = 900;
        MaterializePlanE2(openR1, 1, openTiles, openBuildings, ref openNextId);

        TeamEnclosure.OutpostBlueprintInfo openInfo;
        HashSet<int> openRoads;
        var openPlan = TeamEnclosure.PlanResourceOutpost(keep, new List<Building> { oMine1, oMine2 }, enemyKeep,
            openBuildings, openRead, new[] { openR1 }, out openInfo, out openRoads);
        RequireE2(openPlan != null && openInfo != null && openInfo.Status == OutpostRecipeStatus.FullRecipe &&
            openInfo.SquareCount == 1 && openInfo.LookoutCount >= 4 && openInfo.LookoutCount <= 5,
            "3D: Wide open mineral patch must still prefer 4-5 Lookouts + 1 Square (got sq=" +
            (openInfo == null ? -1 : openInfo.SquareCount) + ", lk=" + (openInfo == null ? -1 : openInfo.LookoutCount) + ")");
    }
}
