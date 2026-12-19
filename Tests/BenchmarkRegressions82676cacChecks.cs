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

internal static class BenchmarkRegressions82676cacChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: BenchmarkRegressions82676cacChecks (1: wartime C2/C3/CRENAL=26 throttle + hard unsealed-ring invariant, 2: Ring 2 straddling CoreAccessReady + Border Patrol 292/292 LayerSealed -> PlanRing3, 3: MP-Two Falls close allied cluster Ring 1 collision avoidance + Shared Allied Union Ring 2 adoption, 4: Bow Ridge StoneBarracks DE 2.8.2 footprint + BypassCurtain at Tries>=4 + CombatSurge PosFear +1 threshold).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckBenchmarkRegressions82676cac();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class Reg82OrderSink : INativeOrderSink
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

    internal static void CheckBenchmarkRegressions82676cac()
    {
        CheckWartimeWideningThrottleAndUnsealedRingInvariant();
        CheckRing2StraddlingCoreAccessAndBorderPatrolRing3Unlock();
        CheckMpTwoFallsAlliedRing1AndSharedUnionAdoption();
        CheckBowRidgeStoneBarracksBypassCurtainAndPositiveFearPlusOne();
    }

    private static void Require82(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("82676cac check failed: " + reason);
    }

    private static int Cell82(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo Open82(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = 0x00
        };
    }

    private static E.LogicDebugInfo Wall82(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    private static E.LogicDebugInfo Cliff82(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x0080
        };
    }

    private static void PaintStructure82(Dictionary<int, E.LogicDebugInfo> tiles, int id, int x0, int y0, int w, int h, int height = 8)
    {
        for (int dx = 0; dx < w; dx++)
            for (int dy = 0; dy < h; dy++) {
                tiles[Cell82(x0 + dx, y0 + dy)] = new E.LogicDebugInfo {
                    structure_layer = id, path_connection_layer = 0, path_linkage_layer = 0,
                    height_layer = height, default_height_layer = height, logic_layer = 0x8000
                };
            }
    }

    private static void PaintKeepAndDoors82(Dictionary<int, E.LogicDebugInfo> tiles, List<Building> buildings, Building keep, int doorBaseId, int height = 8)
    {
        buildings.Add(keep);
        for (int dx = 0; dx <= 6; dx++)
            for (int dy = 0; dy <= 6; dy++) {
                int links = 255;
                if (dx == 0) links &= ~64;
                if (dx == 6) links &= ~4;
                if (dy == 0) links &= ~1;
                if (dy == 6) links &= ~16;
                tiles[Cell82(keep.X + dx, keep.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = keep.Id, path_connection_layer = 1, path_linkage_layer = links,
                    height_layer = height + 90, default_height_layer = height, logic_layer = 0x8000
                };
            }
        for (int d = 0; d < 3; d++) {
            var door = new Building { Id = doorBaseId + d, Owner = keep.Owner, Type = d == 0 ? 71 : d == 1 ? 73 : 72, X = keep.X + 2 + d, Y = keep.Y + 7 };
            buildings.Add(door);
            tiles[Cell82(door.X, door.Y)] = new E.LogicDebugInfo {
                structure_layer = door.Id, path_connection_layer = 1, path_linkage_layer = 255,
                height_layer = height, default_height_layer = height, logic_layer = 0x8000
            };
        }
    }

    private static void MaterializePlanSites82(TeamEnclosure plan, int ownerSeat, Dictionary<int, E.LogicDebugInfo> tiles,
        List<Building> buildings, ref int nextId, HashSet<int> skipWalls = null, Func<TeamEnclosure.Site, bool> skipSite = null)
    {
        foreach (var s in plan.Sites) {
            if (skipSite != null && skipSite(s)) continue;
            if (s.Mapper == WallMapper) {
                if (skipWalls != null && skipWalls.Contains(Cell82(s.X, s.Y))) continue;
                tiles[Cell82(s.X, s.Y)] = Wall82(ownerSeat);
            } else if (IsStoneGateMapper(s.Mapper)) {
                int id = nextId++;
                int type = s.Mapper == LargeGateNorthSouthMapper ? 47
                    : s.Mapper == LargeGateEastWestMapper ? 48
                    : s.Mapper == GateEastWestMapper ? 46 : 45;
                int half = (type == 47 || type == 48) ? 3 : 2;
                buildings.Add(new Building { Id = id, Owner = ownerSeat, Type = type, X = s.X - half, Y = s.Y - half });
                for (int dx = -half; dx <= half; dx++)
                    for (int dy = -half; dy <= half; dy++) {
                        tiles[Cell82(s.X + dx, s.Y + dy)] = new E.LogicDebugInfo {
                            structure_layer = id, path_connection_layer = 1, path_linkage_layer = 255,
                            height_layer = 8, default_height_layer = 8, logic_layer = 0x8000
                        };
                    }
            } else if (CastleTowerMapper(s.Mapper)) {
                int id = nextId++;
                int type = TowerStructureForMapper(s.Mapper);
                int minOff = (s.Mapper == SquareTowerMapper || s.Mapper == RoundTowerMapper) ? -3 : -1;
                int maxOff = (s.Mapper == SquareTowerMapper || s.Mapper == RoundTowerMapper) ? 2 : 1;
                buildings.Add(new Building { Id = id, Owner = ownerSeat, Type = type, X = s.X, Y = s.Y });
                for (int dx = minOff; dx <= maxOff; dx++)
                    for (int dy = minOff; dy <= maxOff; dy++) {
                        tiles[Cell82(s.X + dx, s.Y + dy)] = new E.LogicDebugInfo {
                            structure_layer = id, path_connection_layer = 1, path_linkage_layer = 255,
                            height_layer = 98, default_height_layer = 8, logic_layer = 0x8000
                        };
                    }
            }
        }
    }

    private static Captain CreateCaptain82(string lord, Building keep, Building foeKeep,
        Func<int, int, E.LogicDebugInfo> read, TeamEnclosure enclosure, out Reg82OrderSink sink,
        int[] opponentSeats = null, int[] allySeats = null)
    {
        sink = new Reg82OrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) => {
            var field = typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (field == null) throw new MissingFieldException(typeof(Captain).Name, name);
            field.SetValue(cap, val);
        };
        set("seat", keep.Owner);
        set("opponents", new HashSet<int>(opponentSeats ?? new[] { foeKeep.Owner }));
        set("alliedLords", new HashSet<int>(allySeats ?? new int[0]));
        set("frontierName", lord);
        set("specialty", FrontierLords.Role(lord));
        set("frontierBuilders", allySeats == null || allySeats.Length == 0
            ? new[] { keep.Owner }
            : new[] { keep.Owner }.Concat(allySeats).Distinct().OrderBy(s => s).ToArray());
        set("home", keep);
        set("enemy", foeKeep);
        set("playerOrders", new PlayerOrders(keep.Owner, sink));
        set("readScore", (Func<E.multiplayer_stats_export>)(() => default(E.multiplayer_stats_export)));
        set("mapperAvailable", (Func<int, bool>)(m => true));
        set("gateTerrain", read);
        set("siegeTerrain", read);
        set("castleTerrain", read);
        set("layerTerrain", read);
        set("mineralTerrain", read);
        set("riderTerrain", read);
        set("shared", enclosure);
        set("ringStage", enclosure == null ? 0 : Math.Max(1, enclosure.PlanStage));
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
        set("curtain", enclosure == null ? new List<Site>() : enclosure.Sites.Select(LocalSite).ToList());
        set("previousPerimeters", new List<TeamEnclosure>());
        set("frontierRoster", new Dictionary<int, int>());
        set("frontierHireFloor", new Dictionary<int, int>());
        set("frontierHireTick", new Dictionary<int, int>());
        set("frontierHomeGuard", new HashSet<uint>());
        set("frontierColumn", new HashSet<uint>());
        set("frontierMoat", new List<MoatCell>());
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
        set("castleApproach", new Dictionary<uint, int>());
        set("castleRejectedPosts", new Dictionary<int, int>());
        set("formationPosts", new Dictionary<uint, FormationPost>());
        set("supportCounts", new Dictionary<int, int>());
        set("ownMix", new int[5]);
        set("startDistances", new Dictionary<uint, int>());
        set("orderSerials", new Dictionary<int, uint>());
        set("expeditionMembers", new HashSet<uint>());
        set("formationOrders", new List<object>());
        set("guardMusters", new List<object>());
        set("lastGift", new Dictionary<int, int>());
        set("observedEnemyTroops", new List<Soldier>());
        set("observedOwnTroops", new List<Soldier>());
        set("ownFletchers", new HashSet<int>());
        set("ownPoleturners", new HashSet<int>());
        set("layerCapacity", new Dictionary<TeamEnclosure, List<TeamEnclosure.CapacitySite>>());
        set("layerRejectedSites", new Dictionary<string, int>());
        set("layerServiceDiagnostics", new Dictionary<string, int>());
        set("layerPlacementRetryAfter", new Dictionary<string, int>());
        set("layerServiceAttempts", new List<LayerServiceAttempt>());
        set("castleServiceChanges", new List<object>());
        set("castleLayerChanges", new List<object>());
        set("layerObservedSites", new HashSet<string>());
        set("layerRepairSites", new Dictionary<TeamEnclosure, List<Site>>());
        set("orchardTimeouts", new Dictionary<int, int>());
        set("innTimeouts", new Dictionary<int, int>());
        set("stockpileSiteRetryAfter", new Dictionary<int, int>());
        set("nextWidthTrial", new Dictionary<int, int>());
        set("observedWallCourses", new HashSet<int>());
        set("observedCrenelCourses", new HashSet<int>());
        set("resourceRoads", new HashSet<int>());
        set("wallRequests", new Dictionary<int, string>());
        set("pendingFearDeletes", new Dictionary<uint, int>());
        set("placement", new Random(826));
        set("foodProdSampleClock", -1);
        set("observedRationing", 2);
        set("nextTax", int.MaxValue);
        set("nextVarietyBuy", int.MaxValue);
        set("sharedDistance", TeamEnclosure.AlliedUnionMaxKeepDistance);
        set("outerMargin", 12);
        set("mapMin", 0);
        set("mapMax", GameWorld.NativeWidth);
        return cap;
    }

    private static List<Soldier> MakeEnemySquad82(int ownerSeat, int count, int x, int y)
    {
        var list = new List<Soldier>(count);
        for (int i = 0; i < count; i++)
            list.Add(new Soldier { Id = 8000 + i, Owner = ownerSeat, Type = (int)Enums.eChimps.CHIMP_TYPE_ARCHER, X = x, Y = y, Health = 100 });
        return list;
    }

    // -------------------------------------------------------------------------
    // 1. P0: Wartime C2/C3/CRENAL=26 throttle & hard unsealed-ring invariant
    // -------------------------------------------------------------------------
    private static void CheckWartimeWideningThrottleAndUnsealedRingInvariant()
    {
        // Pure unit boundary checks for WartimeWallWideningAllowed
        Require82(WartimeWallWideningAllowed(true, 35, 0, 0, 100),
            "Peace must allow widening at stone>=35 even at 0g");
        Require82(!WartimeWallWideningAllowed(true, 34, 5000, 100, 0),
            "Peace must block widening below stone=35");
        Require82(!WartimeWallWideningAllowed(false, 64, 800, 80, 40),
            "Wartime must block widening when stone<65");
        Require82(!WartimeWallWideningAllowed(false, 80, 500, 30, 60),
            "Wartime must block widening when outgunned (30 vs 60 = 0.50x < 0.85x) and stone<95");
        Require82(!WartimeWallWideningAllowed(false, 80, 259, 60, 60),
            "Wartime must block widening when gold<260 and stone<95");
        Require82(WartimeWallWideningAllowed(false, 65, 260, 51, 60),
            "Wartime must allow widening at exact army/gold parity (51/60=0.85x, gold=260, stone=65)");
        Require82(WartimeWallWideningAllowed(false, 65, 260, 75, 120),
            "Wartime must allow widening when ownArmy>=75 and gold>=260 and stone>=65");
        Require82(WartimeWallWideningAllowed(false, 95, 120, 20, 80),
            "Wartime must allow widening on stone stockpile overflow (>=95) even when outgunned & low gold");

        // End-to-end WidenFrontierWall checks on planned Ring 1 + Ring 2 belts
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(Cell82(x, y), out t) ? t : Open82();
        };
        var keep = new Building { Id = 10, Owner = 1, Type = 41, X = 180, Y = 180 };
        var enemy = new Building { Id = 20, Owner = 2, Type = 41, X = 360, Y = 180 };
        var buildings = new List<Building>();
        PaintKeepAndDoors82(tiles, buildings, keep, 100);
        buildings.Add(enemy);
        buildings.Add(new Building { Id = 30, Owner = 1, Type = StoneBarracks, X = 180, Y = 192 });
        buildings.Add(new Building { Id = 31, Owner = 1, Type = Armoury, X = 190, Y = 192 });
        PaintStructure82(tiles, 30, 178, 190, 5, 5);
        PaintStructure82(tiles, 31, 188, 190, 4, 4);

        var r1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemy, buildings, read, 400);
        Require82(r1 != null, "PlanRing1 must succeed");
        var r2 = TeamEnclosure.PlanRing2(new List<Building> { keep }, enemy, buildings, read, r1, new CastlePlanScratch(), 400);
        Require82(r2 != null && r2.HasPlannedWallBelt, "PlanRing2 must produce planned wall belt (C2/C3/CRENAL=26)");

        int nextId = 400;
        var gapWall = r2.Sites.First(s => s.Mapper == WallMapper && !s.TowerAccess);
        MaterializePlanSites82(r2, 1, tiles, buildings, ref nextId, new HashSet<int> { Cell82(gapWall.X, gapWall.Y) });
        Require82(!r2.LayerSealed(buildings, read), "Ring 2 with missing wall tile must report LayerSealed=false");

        Reg82OrderSink sink;
        var cap = CreateCaptain82("The Copper Rider", keep, enemy, read, r2, out sink);
        cap.peaceActive = true;
        cap.peaceEndClock = 90000;
        cap.ringStage = 2;
        cap.enclosed = false;

        E.PlayStateReturnData hud = default(E.PlayStateReturnData);
        hud.game_time = 82000;
        hud.total_food = 120;
        hud.gold = 5000;
        hud.resources[GoodStone] = 200;
        hud.troop_counts[1] = 80;

        // 1A: Hard invariant — NEVER widen C2/C3 or place CRENAL=26 on an unsealed ring (even in peace with 200 stone & 5000g!)
        cap.nextWidthSurvey = 0;
        bool firedUnsealed = cap.WidenFrontierWall(82000, &hud, buildings);
        Require82(!firedUnsealed && sink.StartedMappers.Count == 0,
            "WidenFrontierWall MUST NEVER widen C2/C3/CRENAL=26 on an unsealed ring (repro Bow Ridge 82-order waste)");

        // Also check unsealed Ring 1 (inward widening path) refuses widening!
        Reg82OrderSink sinkR1;
        var capR1 = CreateCaptain82("The Copper Rider", keep, enemy, read, r1, out sinkR1);
        capR1.peaceActive = true;
        capR1.peaceEndClock = 90000;
        capR1.ringStage = 1;
        capR1.enclosed = false;
        capR1.nextWidthSurvey = 0;
        Require82(!capR1.WidenFrontierWall(82000, &hud, buildings) && sinkR1.StartedMappers.Count == 0,
            "WidenFrontierWall MUST NEVER widen an unsealed Ring 1 via inward widening");

        // Seal Ring 2 -> now peace P1_PreBellFortify widens cleanly at stone=40, gold=180
        tiles[Cell82(gapWall.X, gapWall.Y)] = Wall82(1);
        Require82(r2.LayerSealed(buildings, read), "Ring 2 must report LayerSealed=true after sealing gap");
        cap.enclosed = true;

        hud.resources[GoodStone] = 40;
        hud.gold = 180;
        cap.nextWidthSurvey = 0;
        cap.drawing = null;
        sink.Clear();
        bool firedPeace = cap.WidenFrontierWall(82300, &hud, buildings);
        Require82(firedPeace && cap.drawing != null && (cap.drawing.Mapper == WallMapper || cap.drawing.Mapper == CrenelMapper),
            "Peace P1_PreBellFortify after Ring 1 seals must widen at stone=40, gold=180");

        // 1B: Wartime throttle on sealed ring
        cap.peaceActive = false;
        cap.drawing = null;
        cap.pendingWallCourse = null;
        cap.nextWidthTrial.Clear();
        sink.Clear();

        // Wartime stone < 65 (64 stone, rich gold, dominant army) -> BLOCKED
        hud.resources[GoodStone] = 64;
        hud.gold = 800;
        hud.troop_counts[1] = 80;
        cap.observedEnemyTroops = MakeEnemySquad82(2, 40, 340, 180);
        cap.nextWidthSurvey = 0;
        Require82(!cap.WidenFrontierWall(90000, &hud, buildings) && sink.StartedMappers.Count == 0,
            "Wartime WidenFrontierWall must refuse stone=64 (<65)");

        // Wartime outgunned (30 vs 60 = 0.50x < 0.85x), stone=80, gold=500 -> BLOCKED
        hud.resources[GoodStone] = 80;
        hud.gold = 500;
        hud.troop_counts[1] = 30;
        cap.observedEnemyTroops = MakeEnemySquad82(2, 60, 340, 180);
        cap.nextWidthSurvey = 0;
        Require82(!cap.WidenFrontierWall(90300, &hud, buildings) && sink.StartedMappers.Count == 0,
            "Wartime WidenFrontierWall must refuse when outgunned 0.50x and stone=80 (<95)");

        // Wartime cash-short (gold=259 < 260) even at parity -> BLOCKED
        hud.resources[GoodStone] = 80;
        hud.gold = 259;
        hud.troop_counts[1] = 60;
        cap.nextWidthSurvey = 0;
        Require82(!cap.WidenFrontierWall(90600, &hud, buildings) && sink.StartedMappers.Count == 0,
            "Wartime WidenFrontierWall must refuse when gold=259 (<260) and stone=80 (<95)");

        // Wartime army/gold parity (51 vs 60 = 0.85x, gold=260, stone=65) -> ALLOWED
        hud.resources[GoodStone] = 65;
        hud.gold = 260;
        hud.troop_counts[1] = 51;
        cap.nextWidthSurvey = 0;
        bool firedParity = cap.WidenFrontierWall(90900, &hud, buildings);
        Require82(firedParity && cap.drawing != null,
            "Wartime WidenFrontierWall must allow widening at army/gold parity (51/60, gold=260, stone=65)");

        // Wartime stockpile overflow (stone=95, outgunned 20 vs 80, gold=120) -> ALLOWED
        cap.drawing = null;
        cap.pendingWallCourse = null;
        cap.nextWidthTrial.Clear();
        sink.Clear();
        hud.resources[GoodStone] = 95;
        hud.gold = 120;
        hud.troop_counts[1] = 20;
        cap.observedEnemyTroops = MakeEnemySquad82(2, 80, 340, 180);
        cap.nextWidthSurvey = 0;
        bool firedOverflow = cap.WidenFrontierWall(91200, &hud, buildings);
        Require82(firedOverflow && cap.drawing != null,
            "Wartime WidenFrontierWall must allow widening at stone=95 overflow even when outgunned & cash-short");
    }

    // -------------------------------------------------------------------------
    // 2. P0: Unlock Live Ring 3 (Crater Lake straddling CoreAccessReady + Border Patrol 292/292 closure)
    // -------------------------------------------------------------------------
    private static void CheckRing2StraddlingCoreAccessAndBorderPatrolRing3Unlock()
    {
        // 2A: Crater Lake — pre-Ring-2 STRUCT_ENGINEERS_GUILD (type 24) straddling Ring 2's margin=1 border
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(Cell82(x, y), out t) ? t : Open82();
        };
        var keep = new Building { Id = 10, Owner = 1, Type = 41, X = 180, Y = 180 };
        var enemy = new Building { Id = 20, Owner = 2, Type = 41, X = 350, Y = 180 };
        var buildings = new List<Building>();
        PaintKeepAndDoors82(tiles, buildings, keep, 100);
        buildings.Add(enemy);

        var scratch = new CastlePlanScratch();
        var r1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemy, buildings, read, 400);
        Require82(r1 != null, "2A: PlanRing1 must succeed");
        var r2 = TeamEnclosure.PlanRing2(new List<Building> { keep }, enemy, buildings, read, r1, scratch, 400);
        Require82(r2 != null && r2.PlanStage == 2, "2A: PlanRing2 must succeed");

        int nextId = 500;
        MaterializePlanSites82(r2, 1, tiles, buildings, ref nextId);
        Require82(r2.LayerSealed(buildings, read), "2A: Materialized Ring 2 must report LayerSealed=true");

        // Find a tile near Ring 2's inner rim where a 5x5 Engineers Guild (type 24) origin (gx,gy) satisfies
        // ContainsInterior(gx, gy, 2) while at least one tile of its footprint fails strict ContainsInterior(tx, ty, 1),
        // AND has at least one walkable interior tile adjacent to it.
        int r2MinX = r2.Sites.Min(s => s.X), r2MaxX = r2.Sites.Max(s => s.X);
        int r2MinY = r2.Sites.Min(s => s.Y), r2MaxY = r2.Sites.Max(s => s.Y);
        int guildX = -1, guildY = -1;
        for (int x = r2MinX; x <= r2MaxX && guildX < 0; x++) {
            for (int y = r2MinY; y <= r2MaxY && guildX < 0; y++) {
                if (!r2.ContainsInterior(x, y, 2)) continue;
                bool straddlesStrict = false;
                bool clearFootprint = true;
                for (int dx = 0; dx < 5 && clearFootprint; dx++) {
                    for (int dy = 0; dy < 5; dy++) {
                        int tx = x + dx, ty = y + dy;
                        var t = read(tx, ty);
                        if (t.structure_layer != 0 || TeamEnclosure.Wall(t) || TeamEnclosure.NaturalBarrier(t)) {
                            clearFootprint = false; break;
                        }
                        if (!r2.ContainsInterior(tx, ty, 1)) straddlesStrict = true;
                    }
                }
                if (!clearFootprint || !straddlesStrict) continue;
                // Ensure a walkable tile touches the guild and is inside the keep's route component
                var probeRoutes = r2.GroundRoutes(buildings, read);
                bool hasRoute = false;
                for (int dx = 0; dx < 5 && !hasRoute; dx++)
                    for (int dy = 0; dy < 5 && !hasRoute; dy++) {
                        int tx = x + dx, ty = y + dy;
                        if (probeRoutes.Contains(Cell82(tx - 1, ty)) || probeRoutes.Contains(Cell82(tx + 1, ty)) ||
                            probeRoutes.Contains(Cell82(tx, ty - 1)) || probeRoutes.Contains(Cell82(tx, ty + 1)))
                            hasRoute = true;
                    }
                if (hasRoute) { guildX = x; guildY = y; }
            }
        }
        Require82(guildX >= 0, "2A: Failed to locate straddling Engineers Guild test spot on Ring 2 rim");

        var guild = new Building { Id = 888, Owner = 1, Type = 24, X = guildX, Y = guildY };
        buildings.Add(guild);
        PaintStructure82(tiles, guild.Id, guildX, guildY, 5, 5);

        string reason;
        bool functional = r2.LayerFunctional(buildings, read, null, out reason);
        Require82(functional,
            "2A: Sealed Ring 2 with straddling reachable Engineers Guild (type 24) must report LayerFunctional=true (got: " + reason + ")");

        // Verify GrowFrontier actually unlocks PlanRing3 (ringStage 2 -> 3)!
        Reg82OrderSink sink;
        var cap = CreateCaptain82("The Copper Rider", keep, enemy, read, r2, out sink);
        cap.previousPerimeters.Add(r1);
        cap.ringStage = 2;
        cap.enclosed = true;
        cap.peaceActive = false;
        cap.mapMax = 400;
        var own = buildings.Where(b => b.Owner == 1).ToList();
        for (int i = 0; i < 14; i++) own.Add(new Building { Id = 900 + i, Owner = 1, Type = Hovel, X = 175 + i, Y = 175 });
        E.PlayStateReturnData hud = default(E.PlayStateReturnData);
        hud.game_time = 95000;
        hud.total_food = 120;
        hud.gold = 900;
        hud.resources[GoodStone] = 60;
        cap.nextGrowthSurvey = 0;
        cap.GrowFrontier(95000, &hud, own, buildings);
        Require82(cap.ringStage == 3 && cap.shared != null && cap.shared.PlanStage == 3,
            "2A: GrowFrontier must advance ringStage 2 -> 3 (PlanRing3) once straddling Engineers Guild passes LayerFunctional");

        // Negative control: completely wall off the straddling Engineers Guild so NO route reaches it -> MUST return false!
        var savedAround = new Dictionary<int, E.LogicDebugInfo>();
        for (int dx = -1; dx <= 5; dx++) {
            for (int dy = -1; dy <= 5; dy++) {
                if (dx >= 0 && dx < 5 && dy >= 0 && dy < 5) continue;
                int wx = guildX + dx, wy = guildY + dy;
                int ck = Cell82(wx, wy);
                savedAround[ck] = read(wx, wy);
                tiles[ck] = Wall82(1);
            }
        }
        string blockedReason;
        bool blockedFunctional = r2.LayerFunctional(buildings, read, null, out blockedReason);
        Require82(!blockedFunctional && blockedReason != null && blockedReason.IndexOf("24", StringComparison.Ordinal) >= 0,
            "2A negative control: walled-off Engineers Guild (type 24) with no route MUST fail LayerFunctional (got: " + blockedReason + ")");
        foreach (var kv in savedAround) tiles[kv.Key] = kv.Value;

        // 2B: Border Patrol — rim obstruction (unbuildable slope/tree + standing building straddling ProtectedMask rim)
        //     + demoting an unbuildable Ring 2 projecting tower restores full contour -> LayerSealed=true -> PlanRing3!
        var bpTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> bpRead = (x, y) => {
            E.LogicDebugInfo t;
            return bpTiles.TryGetValue(Cell82(x, y), out t) ? t : Open82();
        };
        var bpKeep = new Building { Id = 10, Owner = 1, Type = 41, X = 180, Y = 180 };
        var bpEnemy = new Building { Id = 20, Owner = 2, Type = 41, X = 360, Y = 180 };
        var bpBuildings = new List<Building>();
        PaintKeepAndDoors82(bpTiles, bpBuildings, bpKeep, 100);
        bpBuildings.Add(bpEnemy);

        // Place a tree/slope patch + standing pre-Ring-2 building right near the Ring 2 perimeter radius (~26-34 tiles from keep)
        var bpBuilding = new Building { Id = 45, Owner = 1, Type = Quarry, X = 206, Y = 180 };
        bpBuildings.Add(bpBuilding);
        PaintStructure82(bpTiles, bpBuilding.Id, 206, 180, 6, 6);
        for (int ty = 172; ty <= 188; ty++)
            bpTiles[Cell82(150, ty)] = new E.LogicDebugInfo {
                path_connection_layer = 1, path_linkage_layer = 255,
                height_layer = 8, default_height_layer = 8,
                logic_layer = 0x8000 | 0x1000 | 0x0008 // tree + slope (unbuildable masonry, walkable -> prime leak risk!)
            };

        var bpScratch = new CastlePlanScratch();
        var bpR1 = TeamEnclosure.PlanRing1(new List<Building> { bpKeep }, bpEnemy, bpBuildings, bpRead, 400);
        Require82(bpR1 != null, "2B: Border Patrol PlanRing1 must succeed");
        var bpR2 = TeamEnclosure.PlanRing2(new List<Building> { bpKeep }, bpEnemy, bpBuildings, bpRead, bpR1, bpScratch, 400);
        Require82(bpR2 != null && bpR2.PlanStage == 2, "2B: Border Patrol PlanRing2 must succeed around rim obstructions");

        int bpNextId = 600;
        var demoteTower = bpR2.Sites.FirstOrDefault(s => CastleTowerMapper(s.Mapper) && bpR2.TowerCoversContourGap(s.X, s.Y, s.Mapper, bpBuildings, bpRead));
        if (demoteTower == null)
            demoteTower = bpR2.Sites.FirstOrDefault(s => CastleTowerMapper(s.Mapper));
        Require82(demoteTower != null, "2B: PlanRing2 must have at least one planned tower");

        // Materialize all Ring 2 sites EXCEPT demoteTower -> verify unbuilt contour-straddling tower leaves gap!
        MaterializePlanSites82(bpR2, 1, bpTiles, bpBuildings, ref bpNextId, null, s => s == demoteTower);
        bool sealedWithoutTower = bpR2.LayerSealed(bpBuildings, bpRead);
        if (bpR2.TowerCoversContourGap(demoteTower.X, demoteTower.Y, demoteTower.Mapper, bpBuildings, bpRead)) {
            Require82(!sealedWithoutTower, "2B: Unbuilt contour-straddling Ring 2 tower must keep LayerSealed=false before demotion");
        }

        // Demote the unbuildable Ring 2 tower -> RestoreContourWallsForRemovedTower restores EVERY contour wall tile across its footprint!
        Reg82OrderSink bpSink;
        var bpCap = CreateCaptain82("The Copper Rider", bpKeep, bpEnemy, bpRead, bpR2, out bpSink);
        bpCap.previousPerimeters.Add(bpR1);
        bpCap.ringStage = 2;
        bpCap.mapMax = 400;
        var localTowerSite = bpCap.curtain.First(s => CastleTowerMapper(s.Mapper) && s.X == demoteTower.X && s.Y == demoteTower.Y);
        bool demoted = bpCap.DemoteUnbuildableTowerToCurtainWall(70000, localTowerSite, bpBuildings, bpRead);
        Require82(demoted, "2B: DemoteUnbuildableTowerToCurtainWall must succeed on unbuilt Ring 2 tower");

        // Materialize any restored contour wall tiles
        foreach (var s in bpR2.Sites.Where(s => s.Mapper == WallMapper))
            bpTiles[Cell82(s.X, s.Y)] = Wall82(1);

        Require82(bpR2.IsClosed(bpBuildings, bpRead), "2B: Ring 2 must report IsClosed=true after building all walls + restored contour tiles");
        Require82(bpR2.LayerSealed(bpBuildings, bpRead), "2B: Ring 2 must report LayerSealed=true (gap=false) after rim cleanup & tower demotion!");
        var bpR3 = TeamEnclosure.PlanRing3(new List<Building> { bpKeep }, bpEnemy, bpBuildings, bpRead, bpR1, bpR2, bpScratch, 400);
        Require82(bpR3 != null && bpR3.PlanStage == 3, "2B: Sealed Ring 2 must cleanly unlock PlanRing3!");
    }

    // -------------------------------------------------------------------------
    // 3. P1: MP-Two Falls close allied cluster (dist=44.6) Ring 1 collision avoidance & Shared Union adoption
    // -------------------------------------------------------------------------
    private static void CheckMpTwoFallsAlliedRing1AndSharedUnionAdoption()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(Cell82(x, y), out t) ? t : Open82();
        };

        // Exact MP-Two Falls keep coordinates: S1=(292,390), S2=(324,359), Euclidean=44.6 <= 72!
        var s1Keep = new Building { Id = 10, Owner = 1, Type = 41, X = 292, Y = 390 };
        var s2Keep = new Building { Id = 11, Owner = 2, Type = 41, X = 324, Y = 359 };
        var foeKeep = new Building { Id = 20, Owner = 3, Type = 41, X = 120, Y = 120 };
        var buildings = new List<Building>();
        PaintKeepAndDoors82(tiles, buildings, s1Keep, 100);
        PaintKeepAndDoors82(tiles, buildings, s2Keep, 110);
        buildings.Add(foeKeep);

        var alliedKeeps = new List<Building> { s1Keep, s2Keep };

        // 3A: Solo Ring 1 for both S1 & S2 passing alliedKeeps avoids colliding with teammate's keep/estate halo!
        var r1S1 = TeamEnclosure.PlanRing1(new List<Building> { s1Keep }, foeKeep, buildings, read, 800, alliedKeeps);
        var r1S2 = TeamEnclosure.PlanRing1(new List<Building> { s2Keep }, foeKeep, buildings, read, 800, alliedKeeps);
        Require82(r1S1 != null && r1S2 != null, "3A: Solo PlanRing1 must succeed for both MP-Two Falls allies");

        // Neither solo Ring 1 may place any site inside teammate's keep core halo [ak.X-2..ak.X+8, ak.Y-2..ak.Y+8]
        bool s1HitsS2Halo = r1S1.Sites.Any(s => s.X >= s2Keep.X - 2 && s.X <= s2Keep.X + 8 && s.Y >= s2Keep.Y - 2 && s.Y <= s2Keep.Y + 8);
        bool s2HitsS1Halo = r1S2.Sites.Any(s => s.X >= s1Keep.X - 2 && s.X <= s1Keep.X + 8 && s.Y >= s1Keep.Y - 2 && s.Y <= s1Keep.Y + 8);
        Require82(!s1HitsS2Halo, "3A: S1 solo Ring 1 must NOT collide with S2 keep core halo");
        Require82(!s2HitsS1Halo, "3A: S2 solo Ring 1 must NOT collide with S1 keep core halo");
        bool s2StallCoords = r1S2.Sites.Any(s => s.X >= 316 && s.X <= 318 && s.Y == 382);
        Require82(!s2StallCoords, "3A: S2 solo Ring 1 must NOT place blocked walls at (316..318, 382) abutting S1's keep/estate");

        // 3B: Architect S1 plans & publishes Shared Allied Union Ring 2 and follower S2 adopts it (sharedWallAdopted == true)
        //     EVEN while follower S2's (and S1's) solo Ring 1 is unsealed, once both have Ring 1 towers standing!
        string tmpDir = Path.Combine(Path.GetTempPath(), "mp-two-falls-82676cac-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try {
            string council = Path.Combine(tmpDir, "council.txt");

            // Add standing Ring 1 towers for both S1 and S2 (neither solo Ring 1 is sealed!)
            buildings.Add(new Building { Id = 201, Owner = 1, Type = 74, X = s1Keep.X - 10, Y = s1Keep.Y - 10 });
            buildings.Add(new Building { Id = 202, Owner = 2, Type = 74, X = s2Keep.X + 10, Y = s2Keep.Y - 10 });
            PaintStructure82(tiles, 201, s1Keep.X - 11, s1Keep.Y - 11, 3, 3);
            PaintStructure82(tiles, 202, s2Keep.X + 9, s2Keep.Y - 11, 3, 3);
            Require82(!r1S1.IsClosed(buildings, read) && !r1S2.IsClosed(buildings, read),
                "3B setup: Both solo Ring 1s intentionally start unsealed");

            Reg82OrderSink sink1, sink2;
            var cap1 = CreateCaptain82("The Copper Rider", s1Keep, foeKeep, read, r1S1, out sink1, new[] { 3 }, new[] { 2 });
            var cap2 = CreateCaptain82("The Orchard Keeper", s2Keep, foeKeep, read, r1S2, out sink2, new[] { 3 }, new[] { 1 });
            cap1.councilFile = council;
            cap2.councilFile = council;
            cap1.peaceActive = true;
            cap1.peaceEndClock = 90000;
            cap2.peaceActive = true;
            cap2.peaceEndClock = 90000;
            cap1.ringStage = 1;
            cap2.ringStage = 1;

            E.PlayStateReturnData hud1 = default(E.PlayStateReturnData);
            hud1.game_time = 82000; // P1_PreBellFortify (rem = 8000 <= fortify lead)
            hud1.total_food = 100;
            hud1.gold = 600;
            hud1.resources[GoodStone] = 40;
            hud1.lord_alive[0] = 1;
            hud1.lord_alive[1] = 1;
            hud1.lord_alive[2] = 1;
            hud1.teams[0] = 1;
            hud1.teams[1] = 1;
            hud1.teams[2] = 2;
            var own1 = buildings.Where(b => b.Owner == 1).ToList();

            cap1.nextGrowthSurvey = 0;
            cap1.GrowFrontier(82000, &hud1, own1, buildings);
            Require82(cap1.ringStage == 2 && cap1.shared != null && cap1.shared.IsAlliedUnion && cap1.shared.HasDivider,
                "3B: Architect S1 must plan & publish Shared Allied Union Ring 2 (with divider) once both close allies have Ring 1 towers standing");
            Require82(!String.IsNullOrEmpty(cap1.wallPlanPath) && File.Exists(cap1.wallPlanPath),
                "3B: Architect S1 must publish Shared Allied Union Ring 2 file to council path");

            // Follower S2 runs SyncFrontierWalls at tick % 60 == 0 -> adopts Shared Allied Union Ring 2!
            cap2.SyncFrontierWalls(82020, buildings);
            Require82(cap2.ringStage == 2 && cap2.shared != null && cap2.shared.IsAlliedUnion && cap2.shared.Keeps.Count == 2,
                "3B: Follower S2 must adopt Shared Allied Union Ring 2 from architect S1");
            Require82(!String.IsNullOrEmpty(cap2.wallPlanPath) && cap2.seat != cap2.shared.Keeps.Min(k => k.Owner),
                "3B: Follower S2 state must satisfy sharedWallAdopted == true (wallPlanPath set, follower seat in 2-keep union)");

            // Also verify wartime (!peaceActive) close-union readiness even without Ring 1 towers
            var buildingsNoTowers = buildings.Where(b => b.Id != 201 && b.Id != 202).ToList();
            Reg82OrderSink sinkWar;
            var capWar = CreateCaptain82("The Copper Rider", s1Keep, foeKeep, read, r1S1, out sinkWar, new[] { 3 }, new[] { 2 });
            capWar.peaceActive = false;
            capWar.ringStage = 1;
            Require82(capWar.CloseAlliedUnionStage2Ready(alliedKeeps, buildingsNoTowers, read),
                "3B: CloseAlliedUnionStage2Ready must return true after peace ends (!peaceActive) for dist=44.6 cluster");
        } finally {
            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
        }

        // 3C: QA Blocker 1 regression — PlanRing1 ally-halo loop MUST terminate cleanly without oscillating
        //     when >=2 unbuildable tiles sit at safeR / safeR-1 on a close allied keep pair (200,200) & (232,200)!
        var loopTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> loopRead = (x, y) => {
            E.LogicDebugInfo t;
            return loopTiles.TryGetValue(Cell82(x, y), out t) ? t : Open82();
        };
        var lk1 = new Building { Id = 10, Owner = 1, Type = 41, X = 200, Y = 200 };
        var lk2 = new Building { Id = 11, Owner = 2, Type = 41, X = 232, Y = 200 };
        var lFoe = new Building { Id = 20, Owner = 3, Type = 41, X = 100, Y = 200 };
        var lBuildings = new List<Building>();
        PaintKeepAndDoors82(loopTiles, lBuildings, lk1, 100);
        PaintKeepAndDoors82(loopTiles, lBuildings, lk2, 110);
        lBuildings.Add(lFoe);
        // Exact QA repro: 2 slope tiles (0x0008) at (safeR,203) and (safeR-1,203) where safeR = lk2.X - Ring1AllyKeepHalo - 1!
        int safeR = lk2.X - TeamEnclosure.Ring1AllyKeepHalo - 1;
        var slopeTile = new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = 8, default_height_layer = 8, logic_layer = 0x8000 | 0x0008
        };
        loopTiles[Cell82(safeR, 203)] = slopeTile;
        loopTiles[Cell82(safeR - 1, 203)] = slopeTile;
        TeamEnclosure loopPlan = null;
        Exception loopErr = null;
        var loopThread = new Thread(() => {
            try {
                loopPlan = TeamEnclosure.PlanRing1(
                    new List<Building> { lk1 }, lFoe, lBuildings, loopRead, 800, new List<Building> { lk1, lk2 });
            } catch (Exception ex) { loopErr = ex; }
        });
        loopThread.IsBackground = true;
        loopThread.Start();
        bool joined = loopThread.Join(1500);
        Require82(joined && loopErr == null,
            "3C: PlanRing1 with 2-tile obstacle at safeR/safeR-1 MUST terminate quickly without infinite oscillation (joined=" + joined + ")");
        Require82(loopPlan != null && !loopPlan.Sites.Any(s => (s.X == safeR || s.X == safeR - 1) && s.Y == 203),
            "3C: PlanRing1 must trim inward past 2-tile obstacle at safeR/safeR-1 cleanly");
        int loopMaxX = loopPlan.Sites.Where(s => s.Mapper == WallMapper).Max(s => s.X);
        Require82(loopMaxX < safeR - 1 && loopMaxX >= lk1.X + 11,
            "3C: Trimmed East wall must clear (safeR-1,203)/(safeR,203) while respecting keep-core clearance (got maxX=" + loopMaxX + ")");

        // Also verify solid slope band from safeR all the way to keep.X+10 terminates cleanly (returns null, never cuts keep!)
        for (int sx = lk1.X + 10; sx <= safeR; sx++) loopTiles[Cell82(sx, 203)] = slopeTile;
        TeamEnclosure solidPlan = null;
        var solidThread = new Thread(() => {
            solidPlan = TeamEnclosure.PlanRing1(
                new List<Building> { lk1 }, lFoe, lBuildings, loopRead, 800, new List<Building> { lk1, lk2 });
        });
        solidThread.IsBackground = true;
        solidThread.Start();
        Require82(solidThread.Join(1500) && solidPlan == null,
            "3C: Solid unbuildable band from safeR into keep core must terminate cleanly and return null");
    }

    // -------------------------------------------------------------------------
    // 4. P1: Bow Ridge StoneBarracks (mapper 87), BypassCurtain on 436,388, and PosFear +1 threshold
    // -------------------------------------------------------------------------
    private static void CheckBowRidgeStoneBarracksBypassCurtainAndPositiveFearPlusOne()
    {
        // 4A: Bow Ridge StoneBarracks (mapper 87) DE 2.8.2 true 10x10 [-2..+7] footprint validation + exact terrace selection
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(Cell82(x, y), out t) ? t : Open82(180);
        };

        // Pure DE 2.8.2 rejection checks on StoneBarracksFootprintValid (default [-2..+7])
        int cx = 310, cy = 310;
        Require82(CastleServicePolicy.StoneBarracksFootprintValid(cx, cy, read),
            "4A: Flat 10x10 [-2..+7] tile at elevation=180 must be valid for StoneBarracks");

        // Rock 0x0400 inside Q1/Q3 (+7, +7) -> REJECT
        tiles[Cell82(cx + 7, cy + 7)] = new E.LogicDebugInfo { path_connection_layer = 1, path_linkage_layer = 255, height_layer = 180, default_height_layer = 180, logic_layer = 0x8000 | 0x0400 };
        Require82(!CastleServicePolicy.StoneBarracksFootprintValid(cx, cy, read), "4A: Rock (0x0400) inside 10x10 Q3 (+7,+7) must reject StoneBarracks");
        tiles.Remove(Cell82(cx + 7, cy + 7));

        // Ridge border 0x10000000 inside 10x10 -> REJECT
        tiles[Cell82(cx - 2, cy + 1)] = new E.LogicDebugInfo { path_connection_layer = 1, path_linkage_layer = 255, height_layer = 180, default_height_layer = 180, logic_layer = 0x8000 | 0x10000000 };
        Require82(!CastleServicePolicy.StoneBarracksFootprintValid(cx, cy, read), "4A: Ridge border (0x10000000) inside 10x10 must reject StoneBarracks");
        tiles.Remove(Cell82(cx - 2, cy + 1));

        // Shrub 0x2000 inside Q2 (0, +5) -> REJECT
        tiles[Cell82(cx, cy + 5)] = new E.LogicDebugInfo { path_connection_layer = 1, path_linkage_layer = 255, height_layer = 180, default_height_layer = 180, logic_layer = 0x8000 | 0x2000 };
        Require82(!CastleServicePolicy.StoneBarracksFootprintValid(cx, cy, read), "4A: Shrub (0x2000) inside 10x10 Q2 (0,+5) must reject StoneBarracks");
        tiles.Remove(Cell82(cx, cy + 5));

        // Organism layer != 0 inside 10x10 -> REJECT
        tiles[Cell82(cx + 4, cy)] = new E.LogicDebugInfo { path_connection_layer = 1, path_linkage_layer = 255, height_layer = 180, default_height_layer = 180, organism_layer = 7, logic_layer = 0x8000 };
        Require82(!CastleServicePolicy.StoneBarracksFootprintValid(cx, cy, read), "4A: organism_layer!=0 inside 10x10 must reject StoneBarracks");
        tiles.Remove(Cell82(cx + 4, cy));

        // Elevation > 200 (201) -> REJECT
        tiles[Cell82(cx, cy)] = Open82(201);
        Require82(!CastleServicePolicy.StoneBarracksFootprintValid(cx, cy, read), "4A: Elevation > 200 must reject StoneBarracks");
        tiles.Remove(Cell82(cx, cy));

        // Rock outside at dx=-3 -> accepted by exact DE 2.8.2 [-2..+7]!
        tiles[Cell82(cx - 3, cy)] = new E.LogicDebugInfo { path_connection_layer = 1, path_linkage_layer = 255, height_layer = 180, default_height_layer = 180, logic_layer = 0x8000 | 0x0400 };
        Require82(CastleServicePolicy.StoneBarracksFootprintValid(cx, cy, read),
            "4A: Exact DE 2.8.2 10x10 [-2..+7] must accept when rock is outside at dx=-3");

        // End-to-end Bow Ridge terraced LayerPlacement: high ridge (>200) + rocky/ridge-border closer sites
        // everywhere except one exact DE 2.8.2 10x10 terrace at [314..323, 328..337] (cursor (316, 330), with rock at x=313!).
        var brTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> brRead = (x, y) => {
            E.LogicDebugInfo t;
            if (brTiles.TryGetValue(Cell82(x, y), out t)) return t;
            return Cliff82(208);
        };
        // Walkable high ridge interior [288..314, 288..314] at elevation 208 (> 200 -> native refuses StoneBarracks!)
        for (int x = 288; x <= 314; x++)
            for (int y = 288; y <= 314; y++)
                brTiles[Cell82(x, y)] = Open82(208);
        // Walkable ramp south from gate (303,315) down to terrace shelf
        for (int x = 301; x <= 306; x++)
            for (int y = 315; y <= 333; y++)
                brTiles[Cell82(x, y)] = Open82(208);
        // Closer shelf [307..313, 326..333] at elevation 160, marked with ridge border (0x10000000) / rock (0x0400)
        // so native DE 2.8.2 refuses it (and rock at x=313 proves exact [-2..+7] clears dx=-3!)
        for (int x = 307; x <= 313; x++)
            for (int y = 326; y <= 333; y++)
                brTiles[Cell82(x, y)] = new E.LogicDebugInfo {
                    path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = 160, default_height_layer = 160,
                    logic_layer = 0x8000 | (x == 313 ? 0x0400 : 0x10000000)
                };
        // Exact 10x10 flat terrace [314..323, 328..337] at height 160 (cursor (316, 330))
        for (int x = 314; x <= 323; x++)
            for (int y = 328; y <= 337; y++)
                brTiles[Cell82(x, y)] = Open82(160);

        var brKeep = new Building { Id = 10, Owner = 1, Type = 41, X = 300, Y = 300 };
        var brEnemy = new Building { Id = 20, Owner = 2, Type = 41, X = 120, Y = 120 };
        var brBuildings = new List<Building>();
        PaintKeepAndDoors82(brTiles, brBuildings, brKeep, 100, 208);
        brBuildings.Add(brEnemy);
        var brSites = new List<TeamEnclosure.Site>();
        for (int x = 287; x <= 315; x++) {
            brSites.Add(new TeamEnclosure.Site { X = x, Y = 287, Mapper = WallMapper });
            if (Math.Abs(x - 303) > 2) brSites.Add(new TeamEnclosure.Site { X = x, Y = 315, Mapper = WallMapper });
        }
        for (int y = 288; y < 315; y++) {
            brSites.Add(new TeamEnclosure.Site { X = 287, Y = y, Mapper = WallMapper });
            brSites.Add(new TeamEnclosure.Site { X = 315, Y = y, Mapper = WallMapper });
        }
        brSites.Add(new TeamEnclosure.Site { X = 303, Y = 315, Mapper = GateNorthSouthMapper });
        TeamEnclosure brR1;
        using (var ms = new MemoryStream()) {
            using (var bw = new BinaryWriter(ms)) {
                bw.Write(1);
                bw.Write(287); bw.Write(315); bw.Write(287); bw.Write(315);
                bw.Write(0); bw.Write(0);
                bw.Write(1);
                bw.Write(brKeep.Owner); bw.Write(brKeep.X); bw.Write(brKeep.Y);
                bw.Write(brSites.Count);
                foreach (var s in brSites) {
                    bw.Write(s.X); bw.Write(s.Y); bw.Write(s.Mapper);
                    bw.Write(s.EndX); bw.Write(s.EndY);
                    bw.Write(s.KeepPost); bw.Write(s.TowerAccess);
                    bw.Write(-1);
                }
                bw.Write(0);
                bw.Flush();
            }
            brR1 = TeamEnclosure.Import(Convert.ToBase64String(ms.ToArray()), new List<Building> { brKeep });
        }
        Require82(brR1 != null, "4A: Bow Ridge Ring 1 enclosure must be non-null");
        Reg82OrderSink brSink;
        var brCap = CreateCaptain82("The Copper Rider", brKeep, brEnemy, brRead, brR1, out brSink);
        brCap.peaceActive = true;
        brCap.layerPlacementTick = 2000;
        int bx = brKeep.X, by = brKeep.Y;
        bool placed = brCap.LayerPlacement(new Plan("barracks", 1, 40), brBuildings, ref bx, ref by);
        Require82(placed && bx == 316 && by == 330,
            "4A: Bow Ridge LayerPlacement must skip elevation>200/ridge-border/rocky tiles and pick exact 10x10 terrace (316,330), got placed=" + placed + " at (" + bx + "," + by + ")");

        // 4B: Bow Ridge BypassCurtain at Tries>=4 on blocked Ring 1 wall site (436,388) — never skip when nextBypass active!
        var byTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> byRead = (x, y) => {
            E.LogicDebugInfo t;
            return byTiles.TryGetValue(Cell82(x, y), out t) ? t : Open82();
        };
        var byKeep = new Building { Id = 10, Owner = 1, Type = 41, X = 420, Y = 385 };
        var byEnemy = new Building { Id = 20, Owner = 2, Type = 41, X = 120, Y = 385 };
        var byBuildings = new List<Building>();
        PaintKeepAndDoors82(byTiles, byBuildings, byKeep, 100);
        byBuildings.Add(byEnemy);

        // Build Ring 1 box with right wall at x=436 spanning y=372..404 so (436,388) is a Ring 1 wall site!
        var bySites = new List<TeamEnclosure.Site>();
        int bL = 408, bR = 436, bT = 372, bB = 404, bGateX = 408, bGateY = 388;
        for (int x = bL; x <= bR; x++) {
            bySites.Add(new TeamEnclosure.Site { X = x, Y = bT, Mapper = WallMapper });
            bySites.Add(new TeamEnclosure.Site { X = x, Y = bB, Mapper = WallMapper });
        }
        for (int y = bT + 1; y < bB; y++) {
            if (Math.Abs(y - bGateY) > 2)
                bySites.Add(new TeamEnclosure.Site { X = bL, Y = y, Mapper = WallMapper });
            if (y != 387)
                bySites.Add(new TeamEnclosure.Site { X = bR, Y = y, Mapper = WallMapper });
        }
        bySites.Add(new TeamEnclosure.Site { X = bGateX, Y = bGateY, Mapper = GateEastWestMapper });
        TeamEnclosure byPlan;
        using (var ms = new MemoryStream()) {
            using (var bw = new BinaryWriter(ms)) {
                bw.Write(1);
                bw.Write(bL); bw.Write(bR); bw.Write(bT); bw.Write(bB);
                bw.Write(0); bw.Write(0);
                bw.Write(1);
                bw.Write(byKeep.Owner); bw.Write(byKeep.X); bw.Write(byKeep.Y);
                bw.Write(bySites.Count);
                foreach (var s in bySites) {
                    bw.Write(s.X); bw.Write(s.Y); bw.Write(s.Mapper);
                    bw.Write(s.EndX); bw.Write(s.EndY);
                    bw.Write(s.KeepPost); bw.Write(s.TowerAccess);
                    bw.Write(-1);
                }
                bw.Write(0);
                bw.Flush();
            }
            byPlan = TeamEnclosure.Import(Convert.ToBase64String(ms.ToArray()), new List<Building> { byKeep });
        }

        // Materialize all Ring 1 walls & gate EXCEPT (436,388), and place a NaturalBarrier cliff adjacent at (436,387)
        int byNextId = 700;
        MaterializePlanSites82(byPlan, 1, byTiles, byBuildings, ref byNextId, new HashSet<int> { Cell82(436, 388), Cell82(436, 387) });
        byTiles[Cell82(436, 387)] = Cliff82();

        Reg82OrderSink bySink;
        var byCap = CreateCaptain82("The Copper Rider", byKeep, byEnemy, byRead, byPlan, out bySink);
        byCap.ringStage = 1;
        byCap.enclosed = false;
        byCap.peaceActive = false;
        byCap.nextBypass = 50500; // active bypass cooldown!
        var stuck436 = byCap.curtain.First(s => s.Mapper == WallMapper && s.X == 436 && s.Y == 388);
        stuck436.Tries = 4; // even Tries >= 4!
        stuck436.Next = 0;

        E.PlayStateReturnData byHud = default(E.PlayStateReturnData);
        byHud.game_time = 50200;
        byHud.total_food = 100;
        byHud.gold = 500;
        byHud.resources[GoodStone] = 60;
        var byOwn = byBuildings.Where(b => b.Owner == 1).ToList();
        var emptyFoes = new List<Soldier>();

        // Before nextBypass (tick=50200 < 50500): MUST defer (keep Tries=4, set Next=50500) instead of burning draw to odd Tries=5!
        byCap.BuildCurtain(50200, &byHud, byOwn, byBuildings, false);
        Require82(stuck436.Tries == 4 && stuck436.Next == 50500 && byCap.drawing == null,
            "4B: Tries==4 wall (436,388) during nextBypass cooldown must defer (Tries=4, Next=50500) instead of skipping BypassCurtain");

        // At tick=50500 (>= nextBypass): BuildCurtain MUST invoke BypassCurtain and reroute around (436,388)!
        byHud.game_time = 50500;
        byCap.BuildCurtain(50500, &byHud, byOwn, byBuildings, false);
        Require82(!byCap.curtain.Any(s => s.Mapper == WallMapper && s.X == 436 && s.Y == 388),
            "4B: BuildCurtain at Tries==4 & tick>=nextBypass must invoke BypassCurtain and replace blocked tile (436,388)");
        // Build the bypassed replacement walls -> Ring 1 seals cleanly with PhysicalContour == true!
        foreach (var s in byPlan.Sites.Where(s => s.Mapper == WallMapper))
            byTiles[Cell82(s.X, s.Y)] = Wall82(1);
        Require82(byPlan.LayerSealed(byBuildings, byRead),
            "4B: Bypassed Ring 1 around (436,388) + adjacent cliff must seal cleanly (LayerSealed=true)");

        // 4B-2: QA Blocker 2 regression — outward West-wall TryBypass on rectangular Ring 1 MUST NOT mutate boundary,
        //       MUST preserve West GateDirection == (-1, 0), IsOnBoundaryOutline == true, and clean TryShiftBlockedGate!
        var wbTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> wbRead = (x, y) => {
            E.LogicDebugInfo t;
            return wbTiles.TryGetValue(Cell82(x, y), out t) ? t : Open82();
        };
        var wbKeep = new Building { Id = 10, Owner = 1, Type = 41, X = 200, Y = 200 };
        var wbEnemy = new Building { Id = 20, Owner = 2, Type = 41, X = 100, Y = 200 };
        var wbBuildings = new List<Building>();
        PaintKeepAndDoors82(wbTiles, wbBuildings, wbKeep, 100);
        wbBuildings.Add(wbEnemy);

        var wbPlan = TeamEnclosure.PlanRing1(new List<Building> { wbKeep }, wbEnemy, wbBuildings, wbRead, 800, new List<Building> { wbKeep });
        Require82(wbPlan != null, "4B-2: PlanRing1 must succeed for West bypass check");
        var westGate = wbPlan.Sites.FirstOrDefault(s => IsStoneGateMapper(s.Mapper) && s.X < wbKeep.X);
        Require82(westGate != null, "4B-2: PlanRing1 facing West enemy must place a West gate");
        int dirBeforeX, dirBeforeY;
        wbPlan.GateDirection(westGate, out dirBeforeX, out dirBeforeY);
        Require82(dirBeforeX == -1 && dirBeforeY == 0 && wbPlan.IsOnBoundaryOutline(westGate.X, westGate.Y),
            "4B-2: West gate must start with GateDirection=(-1,0) and IsOnBoundaryOutline=true");

        // Block a wall tile on the West face (far enough from gate & towers) with a non-barrier slope so TryBypass detours outward (x < westGate.X)!
        var westWallSite = wbPlan.Sites
            .Where(s => s.Mapper == WallMapper && !s.TowerAccess && s.X == westGate.X && Math.Abs(s.Y - westGate.Y) >= 5)
            .OrderByDescending(s => Math.Abs(s.Y - westGate.Y))
            .FirstOrDefault();
        Require82(westWallSite != null, "4B-2: Must find West wall site to bypass");
        int origWestX = westGate.X;
        // Block the inward tile beside westWallSite as well so TryBypass is forced outward (x < origWestX)!
        wbTiles[Cell82(westWallSite.X, westWallSite.Y)] = new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255, height_layer = 8, default_height_layer = 8, logic_layer = 0x8000 | 0x0008
        };
        for (int dy = -2; dy <= 2; dy++)
            wbTiles[Cell82(westWallSite.X + 1, westWallSite.Y + dy)] = new E.LogicDebugInfo {
                path_connection_layer = 1, path_linkage_layer = 255, height_layer = 8, default_height_layer = 8, logic_layer = 0x8000 | 0x0008
            };
        bool wbBypassed = wbPlan.TryBypass(westWallSite.X, westWallSite.Y, wbBuildings, wbRead);
        Require82(wbBypassed && wbPlan.Sites.Any(s => s.Mapper == WallMapper && s.X < origWestX),
            "4B-2: West-wall TryBypass must detour strictly outward (x < origWestX)");
        int dirAfterX, dirAfterY;
        wbPlan.GateDirection(westGate, out dirAfterX, out dirAfterY);
        Require82(dirAfterX == -1 && dirAfterY == 0,
            "4B-2: Outward West bypass MUST preserve West GateDirection=(-1,0), got (" + dirAfterX + "," + dirAfterY + ")");
        Require82(wbPlan.IsOnBoundaryOutline(westGate.X, westGate.Y),
            "4B-2: Outward West bypass MUST preserve IsOnBoundaryOutline=true on West gate");

        // Also test v1-imported rectangular Ring 1 (OutX==0, OutY==0!) so we verify the ReplaceWalls boundary guard directly!
        var v1Sites = new List<TeamEnclosure.Site>();
        int vL = 184, vR = 224, vT = 184, vB = 224, vGateY = 196;
        for (int x = vL; x <= vR; x++) {
            v1Sites.Add(new TeamEnclosure.Site { X = x, Y = vT, Mapper = WallMapper });
            v1Sites.Add(new TeamEnclosure.Site { X = x, Y = vB, Mapper = WallMapper });
        }
        for (int y = vT + 1; y < vB; y++) {
            if (Math.Abs(y - vGateY) > 2) v1Sites.Add(new TeamEnclosure.Site { X = vL, Y = y, Mapper = WallMapper });
            v1Sites.Add(new TeamEnclosure.Site { X = vR, Y = y, Mapper = WallMapper });
        }
        v1Sites.Add(new TeamEnclosure.Site { X = vL, Y = vGateY, Mapper = GateEastWestMapper });
        TeamEnclosure v1Plan;
        using (var ms = new MemoryStream()) {
            using (var bw = new BinaryWriter(ms)) {
                bw.Write(1);
                bw.Write(vL); bw.Write(vR); bw.Write(vT); bw.Write(vB);
                bw.Write(0); bw.Write(0);
                bw.Write(1);
                bw.Write(wbKeep.Owner); bw.Write(wbKeep.X); bw.Write(wbKeep.Y);
                bw.Write(v1Sites.Count);
                foreach (var s in v1Sites) {
                    bw.Write(s.X); bw.Write(s.Y); bw.Write(s.Mapper);
                    bw.Write(s.EndX); bw.Write(s.EndY);
                    bw.Write(s.KeepPost); bw.Write(s.TowerAccess);
                    bw.Write(-1);
                }
                bw.Write(0);
                bw.Flush();
            }
            v1Plan = TeamEnclosure.Import(Convert.ToBase64String(ms.ToArray()), new List<Building> { wbKeep });
        }
        var v1Tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> v1Read = (x, y) => {
            E.LogicDebugInfo t;
            return v1Tiles.TryGetValue(Cell82(x, y), out t) ? t : Open82();
        };
        var v1Buildings = new List<Building>();
        PaintKeepAndDoors82(v1Tiles, v1Buildings, wbKeep, 100);
        v1Buildings.Add(wbEnemy);
        v1Tiles[Cell82(vL, 212)] = new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255, height_layer = 8, default_height_layer = 8, logic_layer = 0x8000 | 0x0008
        };
        for (int dy = -2; dy <= 2; dy++)
            v1Tiles[Cell82(vL + 1, 212 + dy)] = new E.LogicDebugInfo {
                path_connection_layer = 1, path_linkage_layer = 255, height_layer = 8, default_height_layer = 8, logic_layer = 0x8000 | 0x0008
            };
        var v1Gate = v1Plan.Sites.First(s => IsStoneGateMapper(s.Mapper));
        Require82(v1Gate.OutX == 0 && v1Gate.OutY == 0, "4B-2 v1 setup: OutX/OutY must be 0");
        Require82(v1Plan.TryBypass(vL, 212, v1Buildings, v1Read) && v1Plan.Sites.Any(s => s.Mapper == WallMapper && s.X < vL),
            "4B-2 v1: Outward West bypass must succeed and step to x < vL");
        int v1Dx, v1Dy;
        v1Plan.GateDirection(v1Gate, out v1Dx, out v1Dy);
        Require82(v1Dx == -1 && v1Dy == 0 && v1Plan.IsOnBoundaryOutline(v1Gate.X, v1Gate.Y),
            "4B-2 v1: Even with OutX/OutY==0, outward West bypass MUST preserve GateDirection=(-1,0) and IsOnBoundaryOutline=true");
        int shiftedX, shiftedY;
        bool shifted = v1Plan.TryShiftBlockedGate(v1Gate.X, v1Gate.Y, v1Gate.Mapper, v1Buildings, v1Read,
            (tx, ty) => tx == vL && Math.Abs(ty - vGateY) <= 2, out shiftedX, out shiftedY);
        Require82(shifted && shiftedX == vL && v1Plan.IsOnBoundaryOutline(shiftedX, shiftedY),
            "4B-2 v1: TryShiftBlockedGate after outward West bypass must stay on West boundary (got " + shiftedX + "," + shiftedY + ")");
        // Verify vacated West gate aperture walls were restored so building everything seals cleanly!
        int v1NextId = 800;
        MaterializePlanSites82(v1Plan, 1, v1Tiles, v1Buildings, ref v1NextId);
        Require82(v1Plan.LayerSealed(v1Buildings, v1Read),
            "4B-2 v1: Shifted West gate + restored aperture walls + outward West bypass must seal cleanly (LayerSealed=true)");

        // 4C: Positive Fear +1 threshold (FrontierEconomy.cs)
        Require82(CombatSurgeGoodTarget(80, 0) >= 7,
            "4C: CombatSurgeGoodTarget(pop=80, fear=0) must target >=7 Good structures (not stall at 1-2 Dancing Bears)");
        Require82(CombatSurgeGoodTarget(80, 2) == EconomyPolicy.FearBuildingCount(80),
            "4C: Once hud->fear_factor >= +1, CombatSurgeGoodTarget returns standard EconomyPolicy.FearBuildingCount");

        var fearTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> fearRead = (x, y) => {
            E.LogicDebugInfo t;
            return fearTiles.TryGetValue(Cell82(x, y), out t) ? t : Open82();
        };
        var fKeep = new Building { Id = 10, Owner = 1, Type = 41, X = 180, Y = 180 };
        var fEnemy = new Building { Id = 20, Owner = 2, Type = 41, X = 360, Y = 180 };
        var fBuildings = new List<Building>();
        PaintKeepAndDoors82(fearTiles, fBuildings, fKeep, 100);
        fBuildings.Add(fEnemy);
        // Existing 2 Dancing Bears (which left fear_factor == 0 in live checkpoint 82676cac!)
        fBuildings.Add(new Building { Id = 301, Owner = 1, Type = DancingBear, X = 165, Y = 180 });
        fBuildings.Add(new Building { Id = 302, Owner = 1, Type = DancingBear, X = 165, Y = 190 });
        PaintStructure82(fearTiles, 301, 163, 178, 5, 5);
        PaintStructure82(fearTiles, 302, 163, 188, 5, 5);
        var fOwn = fBuildings.Where(b => b.Owner == 1).ToList();

        Reg82OrderSink fSink;
        var fCap = CreateCaptain82("The Copper Rider", fKeep, fEnemy, fearRead, null, out fSink);
        fCap.peaceActive = false;
        fCap.peaceMinutes = 10;
        fCap.frontierActiveFearTarget = FearPosture.CombatSurge;
        fCap.lastFearPostureSwitchClock = 60000;
        fCap.hasFearSwitchClock = true; // within 4800t dwell even if combat briefly lulls!
        fCap.frontierThreat = 0; // combat lull -> dec.Posture evaluates Neutral, while dwell holds CombatSurge and fear_factor == 0!
        fCap.frontierFearSpendGold = 40;

        E.PlayStateReturnData fHud = default(E.PlayStateReturnData);
        fHud.game_time = 61000; // 1000t into 4800t dwell
        fHud.population = 80;
        fHud.popularity = 85;
        fHud.total_food = 100;
        fHud.gold = 350;
        fHud.good_things = 2;
        fHud.fear_factor = 0; // still 0 despite 2 Dancing Bears!

        // Must keep building Good structures toward fear_factor >= +1 even during brief combat lull inside 4800t dwell!
        fCap.nextFearActionTick = 0;
        bool queuedMoreGood = fCap.ManageFrontierFearPosture(61000, &fHud, fOwn, fBuildings, null);
        Require82(queuedMoreGood && fCap.frontierFearSpendGold > 40,
            "4C: CombatSurge with fear_factor==0 after 2 Dancing Bears must keep building Good structures during 4800t dwell");

        // Verify compact fallback (Maypole 3x3 / Garden 2x2) when DancingBear (5x5) is unavailable/blocked
        fCap.settlementRequests.Clear();
        fCap.mapperAvailable = m => m != (int)Enums.eMappers.MAPPER_DANCING_BEAR;
        fCap.nextFearActionTick = 0;
        fHud.game_time = 61500;
        bool queuedCompact = fCap.ManageFrontierFearPosture(61500, &fHud, fOwn, fBuildings, null);
        Require82(queuedCompact && (fCap.settlementRequests.ContainsKey(Maypole) || fCap.settlementRequests.ContainsKey(Garden)),
            "4C: CombatSurge must fall back to compact Maypole (3x3) / Garden (2x2) when DancingBear is unavailable");

        // Verify budget cap (MaxFearMatchSpendGold) is strictly respected
        fCap.settlementRequests.Clear();
        fCap.frontierFearSpendGold = MaxFearMatchSpendGold; // at match cap -> cannot spend another 20-30g
        fCap.nextFearActionTick = 0;
        fHud.game_time = 62000;
        bool overBudget = fCap.ManageFrontierFearPosture(62000, &fHud, fOwn, fBuildings, null);
        Require82(!overBudget, "4C: CombatSurge must strictly respect MaxFearMatchSpendGold budget cap");
    }
}
