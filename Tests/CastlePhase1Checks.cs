using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class CastlePhase1Checks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: Castle Planning Phase 1 (T0 Ring 1 lock, +2 projecting towers/stairs, Archers->Xbows staffing, Peace P0/P1/P2 & quarry/iron exports, flush moat + inward thickening, and 16x16 Contested-Zone Clearance FSM).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckCastlePhase1();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class Phase1OrderSink : INativeOrderSink
    {
        public readonly List<Enums.eChimps> Recruited = new List<Enums.eChimps>();
        public readonly List<Enums.Goods> Bought = new List<Enums.Goods>();
        public readonly List<Enums.Goods> Sold = new List<Enums.Goods>();
        public readonly List<int> StartedMappers = new List<int>();
        public readonly List<int[]> PlacedMappers = new List<int[]>();

        public int GameAction(int action, int structureId, int value, int value2)
        {
            var cmd = (Enums.GameActionCommand)action;
            if (cmd == Enums.GameActionCommand.MakeTroop) Recruited.Add((Enums.eChimps)value);
            else if (cmd == Enums.GameActionCommand.BuyGoods) Bought.Add((Enums.Goods)value);
            else if (cmd == Enums.GameActionCommand.SellGoods) Sold.Add((Enums.Goods)value);
            return 1;
        }

        public int StartMapAction(int mapper)
        {
            StartedMappers.Add(mapper);
            return 1;
        }

        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState)
        {
            if (mouseState == 1) PlacedMappers.Add(new[] { mapper, x, y });
            return 1;
        }

        public void SetAppMode(int appMode, int appSubMode) { }

        public void Clear()
        {
            Recruited.Clear();
            Bought.Clear();
            Sold.Clear();
            StartedMappers.Clear();
            PlacedMappers.Clear();
        }
    }

    internal static void CheckCastlePhase1()
    {
        CheckT0Ring1BlueprintLockAndPriorityTowerOrder();
        CheckPreviousPerimetersStairsAndArcherToXbowStaffing();
        CheckPeaceP0P1P2TransitionsQuarryIronExportsAnd0Peace();
        CheckFlushMoatZeroGapAndInwardWallThickening();
        CheckContestedZoneClearanceFsmAndCalibration();
    }

    private static void RequireP1(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("CastlePhase1 check failed: " + reason);
    }

    private static int P1Key(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo P1OpenGround(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = 0x00
        };
    }

    private static E.LogicDebugInfo P1WallTile(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    private static E.LogicDebugInfo P1StairTile(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 32, default_height_layer = height,
            wall_gfx_layer = 2,
            logic_layer = 0x8000
        };
    }

    private static Captain CreatePhase1Captain(string lord, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, out Phase1OrderSink sink)
    {
        sink = new Phase1OrderSink();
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
        set("shieldOperators", new Dictionary<uint, uint>());
        set("observedShields", new HashSet<uint>());
        set("movingShields", new HashSet<uint>());
        set("shieldNextOrder", new Dictionary<uint, int>());
        set("shieldMoveStart", new Dictionary<uint, int[]>());
        set("riderMoves", new List<RiderMove>());
        set("riderReady", new Dictionary<uint, int>());
        set("riderRejected", new Dictionary<int, int>());
        set("unreachableBatterySites", new Dictionary<int, int>());
        set("closeVolleyUntil", new Dictionary<uint, int>());
        set("closeVolleyTargets", new Dictionary<uint, int>());
        set("crewedAt", new Dictionary<uint, int>());
        set("crewBusyUntil", new Dictionary<uint, int>());
        set("assignedSiegeCrew", new Dictionary<uint, uint>());
        set("mobileBatteryLeg", new Dictionary<uint, int>());
        set("mobileBatteryProgress", new Dictionary<uint, int[]>());
        set("mobileBatteryRoute", new Dictionary<uint, List<int[]>>());
        set("stalledBatteryTargets", new Dictionary<int, int>());
        set("siegeFireReview", new Dictionary<uint, int>());
        set("staffedSiegePieces", new HashSet<uint>());
        set("mountRetry", new Dictionary<int, int>());
        set("batteryCrewReview", new Dictionary<uint, int>());
        set("batteryTargets", new Dictionary<uint, uint>());
        set("batteryFireReview", new Dictionary<uint, int>());
        set("batteryNoProgressSince", new Dictionary<uint, int>());
        set("batteryTargetDistance", new Dictionary<uint, int>());
        set("batteryRetryTarget", new Dictionary<Tuple<uint, uint>, int>());
        set("batteryTargetHealth", new Dictionary<uint, uint>());
        set("assignedTowerCrew", new Dictionary<uint, uint>());
        set("mannedMounts", new HashSet<uint>());
        set("observedMounts", new HashSet<uint>());
        set("towerCrewDispatchTick", new Dictionary<uint, int>());
        set("towerCrewStartDist", new Dictionary<uint, Dictionary<uint, int>>());
        set("towerCrewFailures", new Dictionary<uint, int>());
        set("castleApproach", new Dictionary<uint, int>());
        set("castleRejectedPosts", new Dictionary<int, int>());
        set("formationPosts", new Dictionary<uint, FormationPost>());
        set("formationRejected", new Dictionary<int, int>());
        set("formationRoster", new HashSet<uint>());
        set("supportCounts", new Dictionary<int, int>());
        set("ownMix", new int[5]);
        set("startDistances", new Dictionary<uint, int>());
        set("orderSerials", new Dictionary<int, uint>());
        set("expeditionMembers", new HashSet<uint>());
        set("formationOrders", new List<object>());
        set("guardMusters", new List<object>());
        set("lastGift", new Dictionary<int, int>());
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
        set("placement", new Random(501));
        set("mapperAvailable", new Func<int, bool>(m => true));
        set("readScore", new Func<E.multiplayer_stats_export>(() => default(E.multiplayer_stats_export)));
        cap.mapMin = 0;
        cap.mapMax = 800;
        return cap;
    }

    private static void PaintBlock(Dictionary<int, E.LogicDebugInfo> tiles, int structureId, int x0, int y0, int w, int h, int height = 8)
    {
        for (int dx = 0; dx < w; dx++)
            for (int dy = 0; dy < h; dy++)
                tiles[P1Key(x0 + dx, y0 + dy)] = new E.LogicDebugInfo {
                    structure_layer = structureId, path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = height, default_height_layer = height, logic_layer = 0x8000
                };
    }

    // =========================================================================
    // 1. T0 Blueprint Lock, Minimal Ring 1 (<=85/95 st) & Initial Stone -> Priority +2 Towers First
    // =========================================================================
    private static void CheckT0Ring1BlueprintLockAndPriorityTowerOrder()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 540, Y = 260 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintBlock(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        var sp1 = new Building { Id = 10, Owner = 1, Type = Stockpile, X = keep.X + 8, Y = keep.Y + 2 };
        PaintBlock(tiles, sp1.Id, sp1.X, sp1.Y, 4, 4);
        var buildings = new List<Building> { keep, enemyKeep, sp1 };
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(P1Key(x, y), out t) ? t : P1OpenGround();
        };

        Phase1OrderSink sink;
        var cap = CreatePhase1Captain("The Copper Rider", keep, enemyKeep, read, out sink);
        cap.SetPeaceMinutes(0); // 0-peace start: skips P0/P1 deferral immediately

        // Lock T0 Ring 1 blueprint before any eco buildings exist!
        cap.EnsureCastleLayers(50, buildings);
        RequireP1(cap.T0BlueprintLocked && cap.shared != null && cap.shared.Ring1Info != null,
            "EnsureCastleLayers must lock T0 Ring 1 blueprint before eco builds");
        var r1 = cap.shared.Ring1Info;
        RequireP1(r1.BaseWallStone <= 85 && r1.PriorityTowerStone <= 95,
            "Ring 1 stone budget must stay <=85 base / <=95 priority (got base=" + r1.BaseWallStone + ", pri=" + r1.PriorityTowerStone + ")");
        RequireP1(r1.ReservedStockpile2 != null && r1.Stockpile2Tiles.Count == 36,
            "T0 lock must reserve contiguous 6x6 Stockpile #2 pad");
        RequireP1(r1.CorePads.Count == 5,
            "T0 lock must reserve 5 core pads with 3-tile aisles (got " + r1.CorePads.Count + ")");
        RequireP1(r1.PriorityLookouts == 2 && r1.PrioritySquares == 1 && r1.VerifiedRoofsP1 == 3,
            "T0 lock must include 2 Lookouts + 1 Square with all 3 P1-verified stairs");

        // StockpileExpansionReserve must include all 36 locked SP2 tiles!
        var spReserve = cap.StockpileExpansionReserve(buildings, cap.InnerLayer);
        foreach (int k in r1.Stockpile2Tiles)
            RequireP1(spReserve.Contains(k), "StockpileExpansionReserve must enforce T0-locked SP2 6x6 tile " + k);

        // Initial stone -> Priority +2 Lookout Tower + TowerAccess + Stair FIRST (never incomplete wall stub!).
        cap.counts[Market] = 1;
        var own = buildings.Where(b => b.Owner == 1).ToList();
        var hud = default(E.PlayStateReturnData);
        hud.game_time = 1000;
        hud.gold = 500;
        hud.total_food = 40;
        hud.population = 24;
        hud.resources[GoodStone] = 35; // 15 barracks reserve -> 20 available (enough for Lookout 10 + wall 1 + stair 6)

        sink.Clear();
        RequireP1(cap.BuildCurtain(1000, &hud, own, buildings, false),
            "0-peace BuildCurtain with 35 initial stone must place priority +2 Lookout tower first");
        RequireP1(sink.PlacedMappers.Count == 1 && sink.PlacedMappers[0][0] == LookoutTowerMapper,
            "initial stone must place priority +2 LookoutTower (110) first, not curtain wall or gate");

        // Materialize Tower #1 -> next BuildCurtain must place its TowerAccess wall (25) and then Stair (27)!
        int tx = sink.PlacedMappers[0][1], ty = sink.PlacedMappers[0][2];
        var t1 = new Building { Id = 200, Owner = 1, Type = LookoutTower, X = tx - 1, Y = ty - 1 };
        buildings.Add(t1); own.Add(t1);
        PaintBlock(tiles, t1.Id, t1.X, t1.Y, 3, 3);
        sink.Clear();
        hud.resources[GoodStone] = 25;
        hud.game_time = 1070;
        RequireP1(cap.BuildCurtain(1070, &hud, own, buildings, false) && cap.drawing != null && cap.drawing.Mapper == WallMapper && cap.drawing.TowerAccess,
            "BuildCurtain must place TowerAccess wall immediately after priority LookoutTower");
        tiles[P1Key(cap.drawing.X, cap.drawing.Y)] = P1WallTile(1);
        cap.drawing.Confirmed = true;
        cap.drawing = null;

        hud.resources[GoodStone] = 24;
        hud.game_time = 1140;
        RequireP1(cap.BuildCurtain(1140, &hud, own, buildings, false) && cap.drawing != null && cap.drawing.Mapper == StairMapper,
            "BuildCurtain must place verified StairMapper immediately after TowerAccess wall");
        tiles[P1Key(cap.drawing.X, cap.drawing.Y)] = P1StairTile();
        cap.drawing.Confirmed = true;
        cap.drawing = null;

        // Now Tower #1 is climbable. With only 22 stone (below 36 single-stockpile seal threshold),
        // BuildCurtain MUST hold off instead of laying an incomplete curtain wall fragment!
        var barracks = new Building { Id = 201, Owner = 1, Type = StoneBarracks, X = keep.X - 6, Y = keep.Y };
        buildings.Add(barracks); own.Add(barracks);
        cap.counts[StoneBarracks] = 1;
        sink.Clear();
        hud.resources[GoodStone] = 22;
        hud.game_time = 1210;
        RequireP1(!cap.BuildCurtain(1210, &hud, own, buildings, false) && sink.PlacedMappers.Count == 0 && cap.drawing == null,
            "with insufficient stone to seal cleanly after Tower #1 is climbable, must not lay incomplete wall stubs");

        // Once stone reaches seal threshold (60 >= 36), Ring 1 build order starts with Gates -> Priority Towers -> C1 seal!
        hud.resources[GoodStone] = 60;
        hud.game_time = 1280;
        RequireP1(cap.BuildCurtain(1280, &hud, own, buildings, false) && sink.PlacedMappers.Count == 1 &&
            IsStoneGateMapper(sink.PlacedMappers[0][0]),
            "once Ring 1 has enough stone to seal cleanly, build order must start with Gates");

        // QA Blocker #1 Regression: PlanRing1 must not duplicate WallMapper at a tower cursor,
        // and BuildCurtain must NEVER draw C1 walls across an unbuilt SquareTower (113) footprint
        // when !LayerOptionalDefenseFunded or stone < 35, while still sealing cleanly if abandoned after 6 tries!
        var sqSite = cap.shared.Sites.First(s => s.Mapper == SquareTowerMapper);
        RequireP1(!cap.shared.Sites.Any(s => s.Mapper == WallMapper && !s.TowerAccess && s.X == sqSite.X && s.Y == sqSite.Y),
            "PlanRing1 must not duplicate a plain WallMapper site at the exact SquareTower (113) cursor");
        RequireP1(cap.shared.Sites.Any(s => s.Mapper == StairMapper && s.ForTower == sqSite) &&
            cap.shared.Sites.Any(s => s.TowerAccess && s.ForTower == sqSite),
            "PlanRing1 must bind ForTower on each tower's access wall and stair for clean abandonment");

        // Materialize all Gates and both Lookouts + stairs, leaving SquareTower (113) unbuilt.
        int buildId = 250;
        foreach (var g in cap.shared.Sites.Where(s => IsStoneGateMapper(s.Mapper))) {
            var gb = new Building { Id = buildId++, Owner = 1, Type = InnerGate, X = g.X - 2, Y = g.Y - 2 };
            buildings.Add(gb); own.Add(gb);
            bool ew = g.Mapper == GateEastWestMapper;
            for (int dx = -2; dx <= 2; dx++) for (int dy = -2; dy <= 2; dy++) {
                bool lane = ew ? dy == 0 : dx == 0;
                tiles[P1Key(g.X + dx, g.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = gb.Id, path_connection_layer = 1,
                    path_linkage_layer = lane ? (ew ? (0x04 | 0x40) : (0x01 | 0x10)) : 0,
                    height_layer = 98, default_height_layer = 8, wall_gfx_layer = 1, logic_layer = 0x8000
                };
            }
        }
        foreach (var lk in cap.shared.Sites.Where(s => s.Mapper == LookoutTowerMapper)) {
            if (!own.Any(b => b.Type == LookoutTower && Math.Abs(b.X - lk.X) <= 3 && Math.Abs(b.Y - lk.Y) <= 3)) {
                var lb = new Building { Id = buildId++, Owner = 1, Type = LookoutTower, X = lk.X - 1, Y = lk.Y - 1 };
                buildings.Add(lb); own.Add(lb);
                PaintBlock(tiles, lb.Id, lb.X, lb.Y, 3, 3);
            }
            foreach (var acc in cap.shared.Sites.Where(s => s.ForTower == lk)) {
                tiles[P1Key(acc.X, acc.Y)] = acc.Mapper == StairMapper ? P1StairTile() : P1WallTile(1);
            }
        }

        // Mode A: !LayerOptionalDefenseFunded (no Armoury, gold = 400 < 650) with 80 stone -> must NOT wall over SquareTower 6x6 footprint!
        hud.gold = 400;
        hud.total_food = 40;
        hud.resources[GoodStone] = 80;
        int simTick = 1400;
        for (int step = 0; step < 30; step++) {
            simTick += 70;
            hud.game_time = simTick;
            cap.drawing = null;
            cap.nextCurtainBuild = 0;
            sink.Clear();
            if (!cap.BuildCurtain(simTick, &hud, own, buildings, false)) break;
            if (cap.drawing != null && cap.drawing.Mapper == WallMapper && !cap.drawing.TowerAccess) {
                RequireP1(!InTowerFootprint(cap.drawing.X, cap.drawing.Y, sqSite.X, sqSite.Y, SquareTowerMapper),
                    "BuildCurtain drew C1 wall at " + cap.drawing.X + "," + cap.drawing.Y +
                    " inside unbuilt SquareTower (113) 6x6 footprint while !LayerOptionalDefenseFunded");
                tiles[P1Key(cap.drawing.X, cap.drawing.Y)] = P1WallTile(1);
                cap.drawing.Confirmed = true;
                cap.drawing = null;
            }
        }

        // Mode B: LayerOptionalDefenseFunded == true (Armoury standing, gold = 900, food = 80) but stone = 25 (< 35) -> STILL must NOT wall over SquareTower footprint!
        var armoury = new Building { Id = buildId++, Owner = 1, Type = Armoury, X = keep.X - 6, Y = keep.Y + 6 };
        buildings.Add(armoury); own.Add(armoury);
        cap.counts[Armoury] = 1;
        hud.gold = 900;
        hud.total_food = 80;
        hud.resources[GoodStone] = 25;
        for (int step = 0; step < 180; step++) {
            simTick += 70;
            hud.game_time = simTick;
            cap.drawing = null;
            cap.nextCurtainBuild = 0;
            sink.Clear();
            if (!cap.BuildCurtain(simTick, &hud, own, buildings, false)) break;
            if (cap.drawing != null && cap.drawing.Mapper == WallMapper && !cap.drawing.TowerAccess) {
                RequireP1(!InTowerFootprint(cap.drawing.X, cap.drawing.Y, sqSite.X, sqSite.Y, SquareTowerMapper),
                    "BuildCurtain drew C1 wall at " + cap.drawing.X + "," + cap.drawing.Y +
                    " inside unbuilt SquareTower (113) 6x6 footprint while stone=25 < 35");
                tiles[P1Key(cap.drawing.X, cap.drawing.Y)] = P1WallTile(1);
                cap.drawing.Confirmed = true;
                cap.drawing = null;
            }
        }
        // Verify SquareTower's 6x6 footprint has ZERO standing walls, and once stone reaches 40, BuildCurtain places SquareTower (113)!
        for (int dx = -3; dx <= 2; dx++) for (int dy = -3; dy <= 2; dy++)
            RequireP1(!StandingWall(read(sqSite.X + dx, sqSite.Y + dy)),
                "SquareTower (113) footprint tile " + (sqSite.X + dx) + "," + (sqSite.Y + dy) + " was bricked by a C1 wall");
        hud.resources[GoodStone] = 40;
        simTick += 70;
        hud.game_time = simTick;
        cap.nextCurtainBuild = 0;
        sink.Clear();
        RequireP1(cap.BuildCurtain(simTick, &hud, own, buildings, false) &&
            sink.PlacedMappers.Count == 1 && sink.PlacedMappers[0][0] == SquareTowerMapper &&
            sink.PlacedMappers[0][1] == sqSite.X && sink.PlacedMappers[0][2] == sqSite.Y,
            "once stone reaches 40 and Armoury stands, SquareTower (113) must place cleanly onto its unbricked 6x6 footprint");

        // Verify abandonment fallback: if SquareTower fails 6 attempts, ReconcileLayerSites removes it and restores outline wall so C1 seals!
        var sqCurtain = cap.curtain.First(s => s.Mapper == SquareTowerMapper && s.X == sqSite.X && s.Y == sqSite.Y);
        sqCurtain.Tries = 6;
        cap.drawing = null;
        cap.ReconcileLayerSites(simTick + 50, buildings);
        RequireP1(!cap.shared.Sites.Any(s => s.Mapper == SquareTowerMapper && s.X == sqSite.X && s.Y == sqSite.Y) &&
            !cap.shared.Sites.Any(s => s.ForTower == sqSite),
            "ReconcileLayerSites must remove abandoned SquareTower and its ForTower access/stair");
        if (cap.shared.IsOnBoundaryOutline(sqSite.X, sqSite.Y))
            RequireP1(cap.shared.Sites.Any(s => s.Mapper == WallMapper && !s.TowerAccess && s.X == sqSite.X && s.Y == sqSite.Y),
                "ReconcileLayerSites must restore plain WallMapper site at abandoned SquareTower's outline cursor");
        cap.nextCurtainBuild = 0;
        hud.resources[GoodStone] = 40;
        RequireP1(cap.BuildCurtain(simTick + 100, &hud, own, buildings, false) &&
            cap.drawing != null && cap.drawing.Mapper == WallMapper && !cap.drawing.TowerAccess &&
            InTowerFootprint(cap.drawing.X, cap.drawing.Y, sqSite.X, sqSite.Y, SquareTowerMapper),
            "after SquareTower abandonment, BuildCurtain must seal the vacated footprint with C1 walls");
        cap.drawing = null;
    }

    // =========================================================================
    // 2. CastleHasStairs (previousPerimeters) & Early Archers -> Late Crossbowmen Garrison
    // =========================================================================
    private static void CheckPreviousPerimetersStairsAndArcherToXbowStaffing()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 540, Y = 260 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintBlock(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        var buildings = new List<Building> { keep, enemyKeep };
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(P1Key(x, y), out t) ? t : P1OpenGround();
        };

        Phase1OrderSink sink;
        var cap = CreatePhase1Captain("The Copper Rider", keep, enemyKeep, read, out sink);
        cap.SetPeaceMinutes(0);
        cap.EnsureCastleLayers(50, buildings);
        var r1Plan = cap.shared;
        var towerSite = r1Plan.Sites.First(s => s.Mapper == LookoutTowerMapper);
        var stairSite = r1Plan.Sites.First(s => s.Mapper == StairMapper && SupportDistance(s.X, s.Y, towerSite.X, towerSite.Y) <= 8);

        var standingTower = new Building { Id = 300, Owner = 1, Type = LookoutTower, X = towerSite.X - 1, Y = towerSite.Y - 1 };
        buildings.Add(standingTower);
        PaintBlock(tiles, standingTower.Id, standingTower.X, standingTower.Y, 3, 3);
        tiles[P1Key(stairSite.X, stairSite.Y)] = P1StairTile();

        // Move r1Plan into previousPerimeters and clear curtain -> CastleHasStairs MUST still detect the inner-ring stair!
        cap.previousPerimeters.Add(r1Plan);
        cap.shared = null;
        cap.curtain = null;
        RequireP1(cap.CastleHasStairs(standingTower),
            "CastleHasStairs must detect verified stairs stored in previousPerimeters even when curtain is null/moved to outer ring");

        // Restore shared = r1Plan; verify RecruitFrontier immediately recruits ARCHER (12g) when bows exist & tower roof is empty!
        cap.shared = r1Plan;
        cap.curtain = r1Plan.Sites.Select(LocalSite).ToList();
        cap.counts[StoneBarracks] = 1;
        cap.counts[Armoury] = 1;
        cap.counts[MercenaryPost] = 1;
        cap.counts[Granary] = 1;
        cap.counts[Market] = 1;
        cap.counts[Woodcutter] = 1;
        cap.counts[Orchard] = 2;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Orchard, 0, 2, 2);
        cap.timberOutput.Observe(3000, 40, true);
        cap.timberOutput.Observe(3600, 50, true);
        cap.foodOutput.Observe(3000, 40, true);
        cap.foodOutput.Observe(3600, 50, true);
        cap.lastSurveyBuildings = buildings;

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 4000;
        hud.gold = 600;
        hud.total_food = 50;
        hud.population = 30;
        hud.peasants_available_for_troops = 8;
        hud.resources[GoodBows] = 5;
        hud.resources[GoodCrossbows] = 0; // early game: crossbows not yet produced!
        hud.resources[GoodLeatherArmour] = 0;
        hud.resources[GoodWood] = 20;
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(4000, &hud);
        RequireP1(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARCHER,
            "RecruitFrontier must immediately recruit ARCHER (12g) to man empty tower roof before Crossbowmen mature");

        // Fallback without bows: recruits ARAB_BOW to man empty tower roof!
        hud.resources[GoodBows] = 0;
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(4050, &hud);
        RequireP1(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_BOW,
            "RecruitFrontier must fall back to ARAB_BOW when no bows/crossbows exist to man empty tower roof");

        // LayerStaff immediately stations early ARCHERs onto empty tower roof while preserving >= 2 shooters at keep!
        var archers = new List<Soldier>();
        for (int i = 0; i < 6; i++)
            archers.Add(new Soldier { Id = 400 + i, Serial = (uint)(400 + i), Owner = 1, Type = Archer, X = keep.X + 3, Y = keep.Y + 3, Health = 1000, MaxHealth = 1000 });
        cap.nextLayerStaff = 0;
        cap.activeOrder = null;
        RequireP1(cap.LayerStaff(4100, archers, new List<Soldier>(), buildings),
            "LayerStaff must immediately station early Archers onto empty climbable priority tower roof");
        RequireP1(cap.activeOrder != null && cap.orderName == "Castle layer garrison",
            "LayerStaff should issue 'Castle layer garrison' order for early Archers, got '" + cap.orderName + "'");

        // Progressive Archer -> Crossbowman rotation: place 3 early Archers on tower roof, bring 3 new Crossbowmen online ->
        // LayerStaff must rotate Crossbowmen onto the tower roof!
        for (int i = 0; i < 3; i++) {
            archers[i].X = standingTower.X + 1;
            archers[i].Y = standingTower.Y + 1;
        }
        var mixedOurs = new List<Soldier>(archers);
        for (int i = 0; i < 3; i++)
            mixedOurs.Add(new Soldier { Id = 420 + i, Serial = (uint)(420 + i), Owner = 1, Type = Crossbowman, X = keep.X + 3, Y = keep.Y + 3, Health = 1000, MaxHealth = 1000 });
        cap.nextLayerStaff = 0;
        cap.activeOrder = null;
        RequireP1(cap.LayerStaff(4600, mixedOurs, new List<Soldier>(), buildings),
            "LayerStaff must progressively rotate mature Crossbowmen onto tower roofs currently held by early Archers");
        RequireP1(cap.activeOrder != null && cap.orderName == "Castle layer upgrade",
            "expected 'Castle layer upgrade' rotation order, got '" + cap.orderName + "'");

        // Non-Blocking Note #1 Regression: 1 free Archer must NOT mask guardSurplus Crossbowmen in LayerStaff,
        // and dispatched guardSurplus units must be removed from frontierHomeGuard so StationFrontierGuard does not recall them!
        var freeArcher = new Soldier { Id = 430, Serial = 430, Owner = 1, Type = Archer, X = keep.X + 3, Y = keep.Y + 3, Health = 1000, MaxHealth = 1000 };
        var guardPool = new List<Soldier> { archers[0], archers[1], archers[2], freeArcher };
        cap.frontierHomeGuard.Clear();
        for (int i = 0; i < 5; i++) {
            var gx = new Soldier { Id = 440 + i, Serial = (uint)(440 + i), Owner = 1, Type = Crossbowman, X = keep.X + 3, Y = keep.Y + 3, Health = 1000, MaxHealth = 1000 };
            guardPool.Add(gx);
            cap.frontierHomeGuard.Add(gx.Serial);
        }
        cap.nextLayerStaff = 0;
        cap.activeOrder = null;
        RequireP1(cap.LayerStaff(5200, guardPool, new List<Soldier>(), buildings) && cap.orderName == "Castle layer upgrade",
            "LayerStaff must combine free + guardSurplus so 1 free Archer does not mask guardSurplus Crossbowmen");
        RequireP1(cap.frontierHomeGuard.Count == 4,
            "LayerStaff must remove dispatched guardSurplus shooter from frontierHomeGuard (remaining=" + cap.frontierHomeGuard.Count + ")");
        cap.frontierHomeGuard.Clear();
    }

    // =========================================================================
    // 3. Peace P0 Eco-Boom -> P1 Pre-Bell Fortify -> P2 War-Bell Unlock + Quarry Stone & Iron Sales
    // =========================================================================
    private static void CheckPeaceP0P1P2TransitionsQuarryIronExportsAnd0Peace()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 540, Y = 260 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintBlock(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        var buildings = new List<Building> { keep, enemyKeep };
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(P1Key(x, y), out t) ? t : P1OpenGround();
        };

        Phase1OrderSink sink;
        var cap = CreatePhase1Captain("The Copper Rider", keep, enemyKeep, read, out sink);
        cap.SetPeaceMinutes(30); // peaceEndClock = 72001, FortifyLead = min(30*600, 7200) = 7200 -> P1 starts at 64801!
        cap.EnsureCastleLayers(50, buildings);
        cap.counts[Market] = 1;
        cap.counts[Granary] = 1;
        cap.counts[Stockpile] = 8;
        cap.counts[Quarry] = 1;
        cap.counts[StoneBarracks] = 1;
        cap.counts[Armoury] = 1;
        cap.counts[EngineersGuild] = 1;
        cap.counts[IronMine] = 1;
        cap.frontierStone = true;
        cap.frontierIron = true;
        cap.stoneSupplySurveyed = true;
        cap.ObserveQuarryStoneOutput(8000, 30, 1);

        var own = buildings.Where(b => b.Owner == 1).ToList();
        var hud = default(E.PlayStateReturnData);
        hud.game_time = 12000; // P0_EcoBoom: rem = 60001 > 7200
        hud.gold = 1200;
        hud.total_food = 80;
        hud.population = 48;
        hud.housing_cap = 56;
        hud.popularity = 80;
        hud.peasants_available_for_troops = 10;
        hud.resources[GoodStone] = 80;
        hud.resources[GoodWood] = 40;
        hud.resources[GoodIron] = 20;
        hud.trade_buy_costs[GoodStone] = 70;
        hud.trade_buy_amounts[GoodStone] = 5;
        hud.trade_sell_amounts[GoodStone] = 5;
        hud.trade_sell_amounts[GoodIron] = 5;

        // --- P0_EcoBoom checks ---
        RequireP1(cap.CurrentPeacePhase(&hud) == PeaceMacroPhase.P0_EcoBoom, "t=12000 on 30m peace must be P0_EcoBoom");
        sink.Clear();
        RequireP1(!cap.BuildCurtain(12000, &hud, own, buildings, false) && sink.PlacedMappers.Count == 0 && cap.drawing == null,
            "P0_EcoBoom must freeze BuildCurtain (0 stone spent on walls/towers/gates)");
        RequireP1(!cap.FundLayerServices(12000, &hud), "P0_EcoBoom must freeze FundLayerServices");
        var sqSite = cap.shared.Sites.First(s => s.Mapper == SquareTowerMapper);
        var sqTower = new Building { Id = 410, Owner = 1, Type = SquareTower, X = sqSite.X - 3, Y = sqSite.Y - 3 };
        buildings.Add(sqTower); own.Add(sqTower);
        PaintBlock(tiles, sqTower.Id, sqTower.X, sqTower.Y, 6, 6);
        int mx, my; Enums.eMappers bMapper; string bWhy;
        RequireP1(!cap.CanMountTowerArtillery(12000, sqTower, new List<Soldier>(), new List<Soldier>(), buildings, &hud, out mx, out my, out bMapper, out bWhy) &&
            bWhy == "peace P0 eco boom active", "P0_EcoBoom must freeze tower ballista mounts");
        RequireP1(!cap.BuildFrontierResourcePerimeter(12000, &hud, own, buildings), "P0_EcoBoom must freeze resource outposts");
        RequireP1(!cap.WidenFrontierWall(12000, &hud, buildings), "P0_EcoBoom must freeze wall widening");
        RequireP1(!cap.RunFrontierMoat(12000, &hud, new List<Soldier>(), buildings), "P0_EcoBoom must freeze moats");

        // P0_EcoBoom stone trade: freezes stone buys AND protects ~95 stone reserve while exporting excess quarry stone (+35g/5)!
        cap.nextStoneTrade = 0;
        hud.resources[GoodStone] = 90; // below ~95 reserve -> must NOT sell, and must NOT buy!
        sink.Clear();
        RequireP1(!cap.TradeFrontierStone(12000, &hud) && sink.Bought.Count == 0 && sink.Sold.Count == 0,
            "P0_EcoBoom at 90 stone must neither buy stone nor sell below ~95 pre-bell reserve");
        cap.nextStoneTrade = 0;
        hud.resources[GoodStone] = 115; // 20 above 95 reserve -> MUST export surplus quarry stone!
        sink.Clear();
        RequireP1(cap.TradeFrontierStone(12000, &hud) && sink.Sold.Contains(Enums.Goods.STORED_STONE_BLOCKS) && sink.Bought.Count == 0,
            "P0_EcoBoom with 115 quarry stone (> 95 reserve) must export excess stone for gold");

        // P0_EcoBoom Iron-for-Gold: surplus raw iron exports cleanly (+115g / 5) when no weapon workshops consume it!
        cap.counts[Armourer] = 0;
        cap.counts[Blacksmith] = 0;
        hud.resources[GoodIron] = 20;
        hud.rationing = 3; // avoid Battlefield lookup in SetRationing
        cap.nextTax = int.MaxValue;
        sink.Clear();
        cap.RunFrontierEconomy(12100, &hud);
        RequireP1(sink.Sold.Contains(Enums.Goods.STORED_IRON_INGOTS),
            "P0_EcoBoom must export surplus raw iron (+115g / 5) for gold");

        // --- P1_PreBellFortify checks (t = 66000, rem = 6001 <= 7200) ---
        hud.game_time = 66000;
        hud.resources[GoodStone] = 95;
        RequireP1(cap.CurrentPeacePhase(&hud) == PeaceMacroPhase.P1_PreBellFortify, "t=66000 on 30m peace must be P1_PreBellFortify");
        RequireP1(!PeacePhasePolicy.IsRecruitUnlocked(cap.CurrentPeacePhase(&hud)), "P1_PreBellFortify must keep 0 peace recruits");
        sink.Clear();
        cap.nextCurtainBuild = 0;
        RequireP1(cap.BuildCurtain(66000, &hud, own, buildings, false),
            "P1_PreBellFortify must unlock BuildCurtain to build Ring 1 priority towers + gates + C1 seal");
        RequireP1(cap.CanBuildEngineersGuild(66000, &hud, own),
            "P1_PreBellFortify must unlock EngineersGuild readiness");

        // P1 peasant-readiness tax cap: with only 6 free peasants (< 12) and popularity 72 (< 85), SetFrontierTax caps tax <= 3.
        hud.peasants_available_for_troops = 6;
        hud.popularity = 72;
        cap.nextTax = 0;
        cap.closeKeep = 0;
        cap.proposedTax = 0;
        cap.SetFrontierTax(66000, &hud);
        RequireP1(cap.proposedTax <= 3, "P1_PreBellFortify must cap tax <= 3 when free peasants < 12 for war-bell recruitment readiness (got " + cap.proposedTax + ")");

        // --- P2_WarUnlock checks (peaceActive = false on first tick after war bell) ---
        cap.peaceActive = false;
        cap.counts[Woodcutter] = 1;
        cap.counts[Orchard] = 2;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Orchard, 0, 2, 2);
        cap.timberOutput.Observe(70000, 100, true);
        cap.timberOutput.Observe(71500, 120, true);
        cap.foodOutput.Observe(70000, 80, true);
        cap.foodOutput.Observe(71500, 96, true);
        hud.game_time = 72001;
        hud.peasants_available_for_troops = 14;
        hud.resources[GoodCrossbows] = 5;
        hud.resources[GoodLeatherArmour] = 5;
        RequireP1(cap.CurrentPeacePhase(&hud) == PeaceMacroPhase.P2_WarUnlock, "post-bell must evaluate to P2_WarUnlock");
        RequireP1(PeacePhasePolicy.IsRecruitUnlocked(cap.CurrentPeacePhase(&hud)), "P2_WarUnlock must immediately unlock recruitment");
        cap.nextFrontierHire = 0;
        sink.Clear();
        cap.RecruitFrontier(72001, &hud);
        RequireP1(sink.Recruited.Count == 1, "P2_WarUnlock must immediately recruit on the first legal war tick");
    }

    // =========================================================================
    // 4. Owner Moat-Alignment Rule (Zero-Gap Flush Moat) & Inward Wall Thickening
    // =========================================================================
    private static void CheckFlushMoatZeroGapAndInwardWallThickening()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 540, Y = 260 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintBlock(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        var buildings = new List<Building> { keep, enemyKeep };
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(P1Key(x, y), out t) ? t : P1OpenGround();
        };

        Phase1OrderSink sink;
        var cap = CreatePhase1Captain("The Copper Rider", keep, enemyKeep, read, out sink);
        cap.SetPeaceMinutes(0);
        cap.EnsureCastleLayers(50, buildings);

        // Verify LayerMoatDistance == 2 (3x3 brush [x-1..x+1] centered at wallX + 2 -> flush at wallX + 1, 0-tile gap!).
        RequireP1(cap.LayerMoatDistance == 2, "Owner Moat-Alignment Rule requires LayerMoatDistance == 2 for 0-tile flush 3x3 moat brush (got " + cap.LayerMoatDistance + ")");

        // Build a straight east wall segment at x = wx, y = wy-6..wy+6 cleanly away from gates/towers.
        var eastWalls = cap.shared.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess).ToList();
        int maxX = eastWalls.Max(s => s.X);
        int midY = (eastWalls.Min(s => s.Y) + eastWalls.Max(s => s.Y)) / 2;
        int testY = midY;
        // Pick a y along maxX well clear of any gatehouse or tower footprint.
        for (int cy = eastWalls.Min(s => s.Y) + 4; cy <= eastWalls.Max(s => s.Y) - 4; cy++) {
            bool clearRun = true;
            for (int dy = -2; dy <= 2 && clearRun; dy++) {
                if (!eastWalls.Any(w => w.X == maxX && w.Y == cy + dy)) clearRun = false;
                if (cap.shared.Sites.Any(s => IsStoneGateMapper(s.Mapper) && SupportDistance(maxX + 2, cy + dy, s.X, s.Y) <= 7)) clearRun = false;
                if (cap.shared.Sites.Any(s => CastleTowerMapper(s.Mapper) && SupportDistance(maxX + 2, cy + dy, s.X, s.Y) <= 4)) clearRun = false;
            }
            if (clearRun) { testY = cy; break; }
        }
        for (int dy = -3; dy <= 3; dy++) tiles[P1Key(maxX, testY + dy)] = P1WallTile(1);

        // MoatWallFrontage at (maxX + 2, testY) MUST match the wall at maxX (0-tile gap for 3x3 brush [maxX+1..maxX+3])!
        var frontage = cap.MoatWallFrontage(maxX + 2, testY);
        RequireP1(frontage != null && frontage.OutX == 1 && frontage.OutY == 0,
            "MoatWallFrontage must anchor 3x3 moat patch at d=2 (0-tile flush gap at d=1) directly against outer wall face");
        RequireP1(cap.SafeMoatPatch(maxX + 2, testY, buildings, cap.MoatMasonry().ToList()),
            "SafeMoatPatch must approve zero-gap flush moat patch directly outside outer wall face");
        // Verify interior tile (maxX - 2, testY) is rejected by SafeMoatCell!
        RequireP1(!cap.SafeMoatCell(maxX - 2, testY, buildings, cap.MoatMasonry().ToList()),
            "SafeMoatCell must never dig inside the castle interior");

        // Verify WidenFrontierWall thickens strictly INWARD (inside the Ring 1 box, NOT outward into the flush moat)!
        int nextId = 700;
        foreach (var s in cap.shared.Sites) {
            if (s.Mapper == WallMapper) {
                tiles[P1Key(s.X, s.Y)] = P1WallTile(1);
            } else if (IsStoneGateMapper(s.Mapper)) {
                var g = new Building { Id = nextId++, Owner = 1, Type = InnerGate, X = s.X - 2, Y = s.Y - 2 };
                buildings.Add(g);
                PaintBlock(tiles, g.Id, g.X, g.Y, 5, 5);
            } else if (CastleTowerMapper(s.Mapper)) {
                int span = s.Mapper == LookoutTowerMapper ? 3 : 6;
                int off = s.Mapper == LookoutTowerMapper ? 1 : 3;
                var tw = new Building { Id = nextId++, Owner = 1, Type = TowerStructureForMapper(s.Mapper), X = s.X - off, Y = s.Y - off };
                buildings.Add(tw);
                PaintBlock(tiles, tw.Id, tw.X, tw.Y, span, span);
            } else if (s.Mapper == StairMapper) {
                tiles[P1Key(s.X, s.Y)] = P1StairTile();
            }
        }
        int minX = eastWalls.Min(s => s.X), minY = eastWalls.Min(s => s.Y), maxY = eastWalls.Max(s => s.Y);
        cap.enclosed = true;
        cap.curtain = cap.shared.Sites.Select(LocalSite).ToList();
        foreach (var s in cap.curtain) s.Confirmed = true;
        cap.counts[Market] = 1;
        cap.counts[StoneBarracks] = 1;
        cap.counts[Armoury] = 1;
        var hud = default(E.PlayStateReturnData);
        hud.game_time = 20000;
        hud.gold = 900;
        hud.total_food = 80;
        hud.resources[GoodStone] = 140;
        cap.nextWidthSurvey = 0;
        cap.drawing = null;
        sink.Clear();
        bool widened = cap.WidenFrontierWall(20000, &hud, buildings);
        RequireP1(widened && cap.drawing != null && cap.drawing.Mapper == WallMapper,
            "WidenFrontierWall should thicken sealed wall when surplus stone is available");
        RequireP1(cap.drawing.X > minX && cap.drawing.X < maxX && cap.drawing.Y > minY && cap.drawing.Y < maxY,
            "WidenFrontierWall must thicken strictly INWARD inside [" + minX + ".." + maxX + "," + minY + ".." + maxY + "] (got " + cap.drawing.X + "," + cap.drawing.Y + ") so flush moat never separates from outer wall");
        cap.drawing = null;

        // QA Blocker #2A Regression: West & North Ring 1 flush moats at d = 2 MUST pass SafeMoatPatch even when
        // standing interior core buildings sit on core pads 7 tiles inside the West/North curtain walls!
        int padBId = 850;
        foreach (var pad in cap.shared.Ring1Info.CorePads) {
            int bType = pad.Purpose == "granary" ? Granary : pad.Purpose == "market" ? Market :
                pad.Purpose == "barracks" ? StoneBarracks : pad.Purpose == "armoury" ? Armoury : MercenaryPost;
            var cb = new Building { Id = padBId++, Owner = 1, Type = bType, X = pad.X, Y = pad.Y };
            buildings.Add(cb);
            PaintBlock(tiles, cb.Id, cb.X, cb.Y, 4, 4);
        }
        var ring1Masonry = cap.MoatMasonry().ToList();
        bool westFlushOk = false, northFlushOk = false;
        for (int cy = minY + 4; cy <= maxY - 4 && !westFlushOk; cy++) {
            if (cap.MoatWallFrontage(minX - 2, cy) != null && cap.SafeMoatPatch(minX - 2, cy, buildings, ring1Masonry))
                westFlushOk = true;
        }
        for (int cx = minX + 4; cx <= maxX - 4 && !northFlushOk; cx++) {
            if (cap.MoatWallFrontage(cx, minY - 2) != null && cap.SafeMoatPatch(cx, minY - 2, buildings, ring1Masonry))
                northFlushOk = true;
        }
        RequireP1(westFlushOk && northFlushOk,
            "West and North Ring 1 flush moats at d=2 must pass SafeMoatPatch beside standing interior core pads (west=" + westFlushOk + ", north=" + northFlushOk + ")");

        // Exterior building <= 8 tiles outside wall MUST still be protected by SafeMoatPatch!
        var extHut = new Building { Id = padBId++, Owner = 1, Type = Woodcutter, X = maxX + 5, Y = testY };
        buildings.Add(extHut);
        RequireP1(!cap.SafeMoatPatch(maxX + 2, testY, buildings, ring1Masonry),
            "SafeMoatPatch must still protect exterior buildings within <= 8 tiles of an exterior moat patch");
        buildings.Remove(extHut);

        // QA Blocker #2B Regression: Non-PlanRing1 enclosures (Tier 1/2 Layered & Import) MUST populate flushMoatBelt
        // so SafeMoatPatch passes at LayerMoatDistance == 2 (0-tile flush gap) on Tier 2 / Allied / fallback castles!
        var t2Tiles = new Dictionary<int, E.LogicDebugInfo>();
        var t2Keep = new Building { Id = 1, Owner = 1, Type = 41, X = 300, Y = 300 };
        var t2Enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 300 };
        PaintBlock(t2Tiles, t2Keep.Id, t2Keep.X, t2Keep.Y, 7, 7);
        var t2Buildings = new List<Building> { t2Keep, t2Enemy };
        Func<int, int, E.LogicDebugInfo> t2Read = (x, y) => {
            E.LogicDebugInfo t;
            return t2Tiles.TryGetValue(P1Key(x, y), out t) ? t : P1OpenGround();
        };
        var t1Layered = TeamEnclosure.Layered(new List<Building> { t2Keep }, t2Enemy, t2Buildings, t2Read, null, 1);
        RequireP1(t1Layered != null, "Layered Tier 1 fixture failed");
        int t2Id = 900;
        foreach (var s in t1Layered.Sites) {
            if (s.Mapper == WallMapper) t2Tiles[P1Key(s.X, s.Y)] = P1WallTile(1);
            else if (IsStoneGateMapper(s.Mapper)) {
                var gb = new Building { Id = t2Id++, Owner = 1, Type = InnerGate, X = s.X - 2, Y = s.Y - 2 };
                t2Buildings.Add(gb);
                bool ew = s.Mapper == GateEastWestMapper;
                for (int dx = -2; dx <= 2; dx++) for (int dy = -2; dy <= 2; dy++) {
                    bool lane = ew ? dy == 0 : dx == 0;
                    t2Tiles[P1Key(s.X + dx, s.Y + dy)] = new E.LogicDebugInfo {
                        structure_layer = gb.Id, path_connection_layer = 1,
                        path_linkage_layer = lane ? (ew ? (0x04 | 0x40) : (0x01 | 0x10)) : 0,
                        height_layer = 98, default_height_layer = 8, wall_gfx_layer = 1, logic_layer = 0x8000
                    };
                }
            }
        }
        var t2Layered = TeamEnclosure.Layered(new List<Building> { t2Keep }, t2Enemy, t2Buildings, t2Read, t1Layered, 2);
        RequireP1(t2Layered != null, "Layered Tier 2 fixture failed");
        // Verify Import() also preserves flushMoatBelt on adopted shared plans!
        var t2Imported = TeamEnclosure.Import(t2Layered.Export(), new List<Building> { t2Keep });
        var t2Walls = t2Imported.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess).ToList();
        int t2MaxX = t2Walls.Max(w => w.X), t2MinY = t2Walls.Min(w => w.Y), t2MaxY = t2Walls.Max(w => w.Y);
        foreach (var w in t2Walls) t2Tiles[P1Key(w.X, w.Y)] = P1WallTile(1);
        Phase1OrderSink t2Sink;
        var t2Cap = CreatePhase1Captain("The Copper Rider", t2Keep, t2Enemy, t2Read, out t2Sink);
        t2Cap.previousPerimeters.Add(t1Layered);
        t2Cap.shared = t2Imported;
        t2Cap.ringStage = 2;
        var t2Masonry = t2Cap.MoatMasonry().ToList();
        bool t2FlushOk = false;
        for (int cy = t2MinY + 4; cy <= t2MaxY - 4 && !t2FlushOk; cy++) {
            if (t2Cap.MoatWallFrontage(t2MaxX + 2, cy) != null && t2Cap.SafeMoatPatch(t2MaxX + 2, cy, t2Buildings, t2Masonry))
                t2FlushOk = true;
        }
        RequireP1(t2FlushOk, "SafeMoatPatch at LayerMoatDistance=2 must pass on Tier 2 Layered / Import enclosures");
    }

    // =========================================================================
    // 5. 16x16 Contested-Zone Enemy-Clearance FSM (b1cba4cf Calibrated + Headless Live Distance)
    // =========================================================================
    private static void CheckContestedZoneClearanceFsmAndCalibration()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 540, Y = 260 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintBlock(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        var buildings = new List<Building> { keep, enemyKeep };
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(P1Key(x, y), out t) ? t : P1OpenGround();
        };

        Phase1OrderSink sink;
        var cap = CreatePhase1Captain("The Copper Rider", keep, enemyKeep, read, out sink);
        cap.SetPeaceMinutes(0);
        cap.counts[Market] = 1;
        cap.counts[StoneBarracks] = 1;
        cap.counts[Stockpile] = 4;

        // 5A. Headless live Euclidean distance check (problem_build == 0):
        //     Wall at (300, 260) with enemy at (314, 260) (dist 14 < 15.0) -> Clear -> Contested!
        var raider = new Soldier { Id = 500, Serial = 500, Owner = 2, Type = Swordsman, X = 314, Y = 260, Health = 1000, MaxHealth = 1000 };
        var foes = new List<Soldier> { raider };
        RequireP1(cap.IsBuildSiteContestedByClearance(5000, 300, 260, WallMapper, 0, foes),
            "headless enemy at Euclidean 14 (< 15.0) from wall must contest the 16x16 sector even with problem_build == 0");
        int sectorKey = ClearancePolicy.SectorKey(300, 260);
        RequireP1(cap.ClearanceSectors[sectorKey].State == ClearanceState.Contested,
            "sector must transition Clear -> Contested");

        // Woodcutter (51) exempt at 2.0 tiles: enemy at distance 5 from woodcutter (330, 260) must NOT block!
        var nearWoodFoe = new List<Soldier> { new Soldier { Id = 501, Serial = 501, Owner = 2, Type = Swordsman, X = 335, Y = 260, Health = 1000, MaxHealth = 1000 } };
        RequireP1(!cap.IsBuildSiteContestedByClearance(5000, 330, 260, ClearancePolicy.MapperWoodcutter, Woodcutter, nearWoodFoe),
            "Woodcutter (51) must remain exempt at 2.0 tiles (enemy 5 tiles away must NOT block)");

        // StoneBarracks (87) conservative 25 tiles: enemy at distance 20 from (360, 260) MUST block!
        var nearBarracksFoe = new List<Soldier> { new Soldier { Id = 502, Serial = 502, Owner = 2, Type = Swordsman, X = 380, Y = 260, Health = 1000, MaxHealth = 1000 } };
        RequireP1(cap.IsBuildSiteContestedByClearance(5000, 360, 260, ClearancePolicy.MapperStoneBarracks, StoneBarracks, nearBarracksFoe),
            "StoneBarracks (87) must enforce conservative 25-tile clearance");
        cap.ClearanceSectors.Remove(ClearancePolicy.SectorKey(360, 260));

        // Moat action clearance: 36-tile normal radius, 52-tile siege-threat radius!
        var moatFoeFar = new List<Soldier> { new Soldier { Id = 505, Serial = 505, Owner = 2, Type = Swordsman, X = 440, Y = 260, Health = 1000, MaxHealth = 1000 } }; // dist 40 > 36
        var moatSiegeFar = new List<Soldier> { new Soldier { Id = 506, Serial = 506, Owner = 2, Type = FieldCatapult, X = 440, Y = 260, Health = 1000, MaxHealth = 1000 } }; // dist 40 < 52
        RequireP1(!cap.IsMoatSiteContestedByClearance(5000, 400, 260, moatFoeFar),
            "moat action must stay Clear against non-siege foe at distance 40 (> 36)");
        RequireP1(cap.IsMoatSiteContestedByClearance(5000, 400, 260, moatSiegeFar),
            "moat action must contest sector against siege engine at distance 40 (< 52)");
        cap.ClearanceSectors.Remove(ClearancePolicy.SectorKey(400, 260));

        // 5B. RunContestedBuildClearance enforces homeReserve >= 16, <= 40% surplus, >= 1.35x threat, and ProtectFrontierLord!
        //     Case 1: homeReserve < 16 (homeGuard = 10, eligible = 6 -> total 16, surplus = 0) -> refuses dispatch!
        cap.frontierHomeGuard.Clear();
        for (uint g = 1; g <= 10; g++) cap.frontierHomeGuard.Add(9000 + g);
        var smallOurs = new List<Soldier>();
        for (int i = 0; i < 6; i++)
            smallOurs.Add(new Soldier { Id = 600 + i, Serial = (uint)(600 + i), Owner = 1, Type = Swordsman, X = 270, Y = 260, Health = 1000, MaxHealth = 1000 });
        cap.activeOrder = null;
        RequireP1(!cap.RunContestedBuildClearance(5050, smallOurs, foes, buildings) && cap.ClearanceParty.Count == 0,
            "RunContestedBuildClearance must preserve homeReserve >= 16 and refuse dispatch when surplus <= 0");

        //     Case 2: homeGuard = 16, eligible = 20 (maxDispatch = floor(20*0.40) = 8), but threat is 8 Knights (strength 32 -> 1.35x = 43.2 > 8*4=32) -> refuses suicide dispatch!
        cap.frontierHomeGuard.Clear();
        for (uint g = 1; g <= 16; g++) cap.frontierHomeGuard.Add(9000 + g);
        var bigOurs = new List<Soldier>();
        for (int i = 0; i < 20; i++)
            bigOurs.Add(new Soldier { Id = 610 + i, Serial = (uint)(610 + i), Owner = 1, Type = Swordsman, X = 270, Y = 260, Health = 1000, MaxHealth = 1000 });
        var hugeThreat = new List<Soldier>();
        for (int i = 0; i < 8; i++)
            hugeThreat.Add(new Soldier { Id = 700 + i, Serial = (uint)(700 + i), Owner = 2, Type = Knight, X = 314, Y = 260, Health = 1000, MaxHealth = 1000 });
        cap.activeOrder = null;
        RequireP1(!cap.RunContestedBuildClearance(5100, bigOurs, hugeThreat, buildings) && cap.ClearanceParty.Count == 0,
            "RunContestedBuildClearance must enforce >= 1.35x force ratio within <= 40% surplus budget");

        //     Case 3: Manageable threat (1 Swordsman, strength 4.0 -> 1.35x = 5.4 -> 2 Swordsmen strength 8.0 <= maxDispatch 8) -> dispatches cleanly and transitions Contested -> Clearing!
        cap.activeOrder = null;
        RequireP1(cap.RunContestedBuildClearance(5150, bigOurs, foes, buildings),
            "RunContestedBuildClearance must dispatch surplus party >= 1.35x local threat");
        RequireP1(cap.ClearanceParty.Count >= 2 && cap.ClearanceParty.Count <= 8,
            "clearance party must stay <= 40% surplus (got " + cap.ClearanceParty.Count + ")");
        RequireP1(cap.ClearanceSectors[sectorKey].State == ClearanceState.Clearing,
            "sector must transition Contested -> Clearing on dispatch");
        RequireP1(cap.ClearancePartyReserved(bigOurs.First(u => cap.ClearanceParty.Contains(u.Serial))),
            "dispatched clearance troops must be marked ClearancePartyReserved");

        // QA Blocker #3 Regression: Pre-clearance Maneuver consumers (RiderAvailable, SelectSiegeSortieForce,
        // ProtectEconomicSites, PostTowerWatch) MUST NOT steal units from an active clearanceParty!
        var cHorse = new Soldier { Id = 881, Serial = 881, Owner = 1, Type = Horse, X = 290, Y = 260, Health = 1000, MaxHealth = 1000 };
        var cArcher = new Soldier { Id = 882, Serial = 882, Owner = 1, Type = Archer, X = 290, Y = 261, Health = 1000, MaxHealth = 1000 };
        var cXbow = new Soldier { Id = 883, Serial = 883, Owner = 1, Type = Crossbowman, X = 290, Y = 262, Health = 1000, MaxHealth = 1000 };
        cap.ClearanceParty.Add(cHorse.Serial);
        cap.ClearanceParty.Add(cArcher.Serial);
        cap.ClearanceParty.Add(cXbow.Serial);
        RequireP1(!cap.RiderAvailable(cHorse), "RiderAvailable must exclude active ClearancePartyReserved horse archers");
        var sortiePool = new List<Soldier> { cHorse, cArcher, cXbow };
        for (int i = 0; i < 16; i++)
            sortiePool.Add(new Soldier { Id = 890 + i, Serial = (uint)(890 + i), Owner = 1, Type = Horse, X = 263, Y = 263, Health = 1000, MaxHealth = 1000 });
        var sortiePicked = cap.SelectSiegeSortieForce(sortiePool, new List<Soldier>(), new List<Soldier>(), new List<Building>());
        RequireP1(!sortiePicked.Any(u => cap.ClearancePartyReserved(u)),
            "SelectSiegeSortieForce must exclude active ClearancePartyReserved troops");
        // Verify PostTowerWatch with Strategy.Maneuver's !ClearancePartyReserved filter never steals clearance shooters!
        var watchTower = new Building { Id = 885, Owner = 1, Type = LookoutTower, X = 280, Y = 260 };
        cap.shared = (TeamEnclosure)FormatterServices.GetUninitializedObject(typeof(TeamEnclosure));
        cap.curtain = new List<Site> { new Site { X = 281, Y = 261, Mapper = LookoutTowerMapper } };
        cap.nextTowerWatch = 0;
        var watchInput = new List<Soldier> { cArcher, cXbow };
        for (int i = 0; i < 6; i++)
            watchInput.Add(new Soldier { Id = 910 + i, Serial = (uint)(910 + i), Owner = 1, Type = Archer, X = 263, Y = 263, Health = 1000, MaxHealth = 1000 });
        // Verify PostTowerWatch itself excludes active ClearancePartyReserved shooters (even without external pre-filtering)!
        cap.PostTowerWatch(5160, watchInput, new List<Soldier>(), new List<Building> { keep, watchTower });
        RequireP1(!cap.towerWatch.Contains(cArcher.Serial) && !cap.towerWatch.Contains(cXbow.Serial),
            "PostTowerWatch must not steal active ClearancePartyReserved shooters");
        cap.towerWatch.Clear();
        cap.ClearanceParty.Remove(cHorse.Serial);
        cap.ClearanceParty.Remove(cArcher.Serial);
        cap.ClearanceParty.Remove(cXbow.Serial);
        cap.shared = null;
        cap.curtain = new List<Site>();

        //     Case 4: ProtectFrontierLord priority -> endangered lord aborts active clearance sortie immediately (Clearing -> Contested)!
        cap.frontierLord = new Soldier { Id = 999, Serial = 999, Owner = 1, Type = LordChimp, X = 263, Y = 263, Health = 500, MaxHealth = 1000 };
        var lordAttacker = new Soldier { Id = 750, Serial = 750, Owner = 2, Type = Swordsman, X = 268, Y = 263, Health = 1000, MaxHealth = 1000 };
        cap.activeOrder = null;
        cap.RunContestedBuildClearance(5200, bigOurs, new List<Soldier> { raider, lordAttacker }, buildings);
        RequireP1(cap.ClearanceParty.Count == 0 && cap.ClearanceSectors[sectorKey].State == ClearanceState.Contested,
            "endangered Frontier Lord must immediately abort active clearance sortie and revert Clearing -> Contested");
        cap.frontierLord = null;

        //     Case 5: Re-dispatch -> enemies clear outside R_clear (dist 25 > 15+8=23) -> Clearing -> VerifyClear(300t) -> Clear!
        cap.activeOrder = null;
        RequireP1(cap.RunContestedBuildClearance(5250, bigOurs, foes, buildings) && cap.ClearanceSectors[sectorKey].State == ClearanceState.Clearing,
            "sector must re-enter Clearing once lord danger passes");
        var retreatedFoe = new List<Soldier> { new Soldier { Id = 500, Serial = 500, Owner = 2, Type = Swordsman, X = 330, Y = 260, Health = 1000, MaxHealth = 1000 } };
        cap.activeOrder = null;
        cap.RunContestedBuildClearance(5400, bigOurs, retreatedFoe, buildings);
        RequireP1(cap.ClearanceSectors[sectorKey].State == ClearanceState.VerifyClear && cap.ClearanceSectors[sectorKey].VerifyUntilTick == 5700,
            "clearing enemies outside R_clear must transition Clearing -> VerifyClear(300t)");
        RequireP1(cap.ClearanceParty.Count == 0, "VerifyClear must release clearance party");
        // Non-breach build stays paused during VerifyClear (5400..5699) and resumes at 5700!
        RequireP1(cap.IsBuildSiteContestedByClearance(5600, 300, 260, WallMapper, 0, retreatedFoe),
            "normal build must remain paused during VerifyClear(300t) window");
        RequireP1(!cap.IsBuildSiteContestedByClearance(5700, 300, 260, WallMapper, 0, retreatedFoe) &&
            cap.ClearanceSectors[sectorKey].State == ClearanceState.Clear,
            "VerifyClear must transition to Clear at +300t and allow construction to resume");

        //     Case 6: Dynamic widening on problem_build (live tile.problem_build != 0 or ReportBuildSiteProblemBuild):
        int beforeTrigger = cap.ClearanceSectors[sectorKey].TriggerRadius;
        tiles[P1Key(300, 260)] = new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255, height_layer = 8, default_height_layer = 8,
            logic_layer = 0x8000, problem_build = 1
        };
        var bandFoe = new List<Soldier> { new Soldier { Id = 503, Serial = 503, Owner = 2, Type = Swordsman, X = 320, Y = 260, Health = 1000, MaxHealth = 1000 } };
        RequireP1(cap.IsBuildSiteContestedByClearance(5800, 300, 260, WallMapper, 0, bandFoe),
            "observed problem_build with enemy in problem band must mark sector Contested");
        RequireP1(cap.ClearanceSectors[sectorKey].DynamicExtra == 4 &&
            cap.ClearanceSectors[sectorKey].TriggerRadius == beforeTrigger + 4 &&
            cap.ClearanceSectors[sectorKey].ClearRadius == beforeTrigger + 4 + ClearancePolicy.ClearanceHysteresisExtra,
            "problem_build must dynamically widen TriggerRadius and ClearRadius by +4");
    }
}
