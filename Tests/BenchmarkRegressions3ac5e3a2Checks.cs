using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class BenchmarkRegressions3ac5e3a2Checks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: BenchmarkRegressions3ac5e3a2Checks (verified breach ground path + 2100t stall watchdog/3600t blacklist/siege resume, 0-gold C2/C3/CRENAL=26 + PlanRing3 + Ring1/2 BypassCurtain, sector-only Clearance + terraced 6x6 StoneBarracks + MP-Two Falls S1 allied estate fallback, wartime CombatSurge 200g Dancing Bear + wood-surplus Fletcher scaling).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckBenchmarkRegressions3ac5e3a2();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class Reg3aOrderSink : INativeOrderSink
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

    internal static void CheckBenchmarkRegressions3ac5e3a2()
    {
        CheckBreachGroundPathAndAssaultStallWatchdog();
        CheckZeroGoldWallWideningPlanRing3AndBypassCurtain();
        CheckSectorOnlyClearanceTerracedBarracksAndMpTwoFallsS1Estate();
        CheckWartimeCombatSurgeGoldFloorAndWoodSurplusFletcherScaling();
    }

    private static void Require3a(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("3ac5e3a2 check failed: " + reason);
    }

    private static int Cell3a(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo Open3a(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = 0x00
        };
    }

    private static E.LogicDebugInfo Wall3a(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    private static E.LogicDebugInfo Cliff3a(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x0080
        };
    }

    private static E.LogicDebugInfo Oasis3a(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            town_oasis = 20, logic_layer = 0x8000, logic2_layer = 0x10
        };
    }

    private static E.LogicDebugInfo Stone3a(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            town_stone_value = 25, logic_layer = StoneHaulSurvey.StoneFlag | 0x8000
        };
    }

    private static void PaintStructure3a(Dictionary<int, E.LogicDebugInfo> tiles, int id, int x0, int y0, int w, int h, int height = 8)
    {
        for (int dx = 0; dx < w; dx++)
            for (int dy = 0; dy < h; dy++) {
                tiles[Cell3a(x0 + dx, y0 + dy)] = new E.LogicDebugInfo {
                    structure_layer = id, path_connection_layer = 0, path_linkage_layer = 0,
                    height_layer = height, default_height_layer = height, logic_layer = 0x8000
                };
            }
    }

    private static void PaintKeepAndDoors3a(Dictionary<int, E.LogicDebugInfo> tiles, List<Building> buildings, Building keep, int doorBaseId, int height = 8)
    {
        buildings.Add(keep);
        for (int dx = 0; dx <= 6; dx++)
            for (int dy = 0; dy <= 6; dy++) {
                int links = 255;
                if (dx == 0) links &= ~64;
                if (dx == 6) links &= ~4;
                if (dy == 0) links &= ~1;
                if (dy == 6) links &= ~16;
                tiles[Cell3a(keep.X + dx, keep.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = keep.Id, path_connection_layer = 1, path_linkage_layer = links,
                    height_layer = height + 90, default_height_layer = height, logic_layer = 0x8000
                };
            }
        for (int d = 0; d < 3; d++) {
            var door = new Building { Id = doorBaseId + d, Owner = keep.Owner, Type = d == 0 ? 71 : d == 1 ? 73 : 72, X = keep.X + 2 + d, Y = keep.Y + 7 };
            buildings.Add(door);
            tiles[Cell3a(door.X, door.Y)] = new E.LogicDebugInfo {
                structure_layer = door.Id, path_connection_layer = 1, path_linkage_layer = 255,
                height_layer = height, default_height_layer = height, logic_layer = 0x8000
            };
        }
    }

    private static TeamEnclosure BuildBox3a(Building keep, int left, int right, int top, int bottom, int gateX, int gateY, int gateMapper = GateEastWestMapper)
    {
        var sites = new List<TeamEnclosure.Site>();
        for (int x = left; x <= right; x++) {
            if (Math.Abs(x - gateX) > 2 || Math.Abs(top - gateY) > 2)
                sites.Add(new TeamEnclosure.Site { X = x, Y = top, Mapper = WallMapper });
            if (Math.Abs(x - gateX) > 2 || Math.Abs(bottom - gateY) > 2)
                sites.Add(new TeamEnclosure.Site { X = x, Y = bottom, Mapper = WallMapper });
        }
        for (int y = top + 1; y < bottom; y++) {
            if (Math.Abs(left - gateX) > 2 || Math.Abs(y - gateY) > 2)
                sites.Add(new TeamEnclosure.Site { X = left, Y = y, Mapper = WallMapper });
            if (Math.Abs(right - gateX) > 2 || Math.Abs(y - gateY) > 2)
                sites.Add(new TeamEnclosure.Site { X = right, Y = y, Mapper = WallMapper });
        }
        sites.Add(new TeamEnclosure.Site { X = gateX, Y = gateY, Mapper = gateMapper });
        using (var ms = new MemoryStream()) {
            using (var bw = new BinaryWriter(ms)) {
                bw.Write(1);
                bw.Write(left); bw.Write(right); bw.Write(top); bw.Write(bottom);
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

    private static Captain CreateCaptain3a(string lord, Building keep, Building foeKeep,
        Func<int, int, E.LogicDebugInfo> read, TeamEnclosure enclosure, out Reg3aOrderSink sink,
        int[] opponentSeats = null, int[] allySeats = null)
    {
        sink = new Reg3aOrderSink();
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
        set("frontierBuilders", allySeats == null || allySeats.Length == 0 ? new[] { keep.Owner } : new[] { keep.Owner }.Concat(allySeats).ToArray());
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
        set("ringStage", enclosure == null ? 0 : 1);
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
        set("resourceRoads", new HashSet<int>());
        set("placement", new Random(314));
        set("foodProdSampleClock", -1);
        set("observedRationing", 2);
        set("nextTax", int.MaxValue);
        set("nextVarietyBuy", int.MaxValue);
        set("mapMin", 0);
        set("mapMax", GameWorld.NativeWidth);
        return cap;
    }

    private static List<Soldier> MakeUnits3a(ref uint serial, int owner, int type, int count, int x0, int y0, int spread = 4)
    {
        var list = new List<Soldier>();
        for (int i = 0; i < count; i++) {
            list.Add(new Soldier {
                Id = (int)serial, Serial = serial++, Owner = owner, Type = type,
                X = x0 + (i % spread), Y = y0 + (i / spread) % spread,
                Health = 1000, MaxHealth = 1000
            });
        }
        return list;
    }

    // =========================================================================
    // 1. P0: Verified breach ground path (rejects compact intact castle & intact
    //    enemy gatehouse) + 2100t assault stall watchdog & 3600t blacklist
    //    resuming active siege engine bombardment.
    // =========================================================================
    private static void CheckBreachGroundPathAndAssaultStallWatchdog()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 200, Health = 2000, MaxHealth = 2000 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 520, Y = 396, Health = 2000, MaxHealth = 2000 };
        var enemyGate = new Building { Id = 12, Owner = 2, Type = InnerGate, X = 500, Y = 397, Health = 1800, MaxHealth = 1800 };
        var enemyOuterTower = new Building { Id = 13, Owner = 2, Type = SquareTower, X = 486, Y = 397, Health = 1500, MaxHealth = 1500 };
        var enemyWallTower = new Building { Id = 14, Owner = 2, Type = SquareTower, X = 500, Y = 410, Health = 1500, MaxHealth = 1500 };
        var sites = new List<Building> { keep, enemyKeep, enemyGate, enemyOuterTower, enemyWallTower };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var ownPlan = BuildBox3a(keep, 156, 204, 176, 224, 204, 200);
        foreach (var s in ownPlan.Sites.Where(p => p.Mapper == WallMapper)) tiles[Cell3a(s.X, s.Y)] = Wall3a(1);
        var ownGate = new Building { Id = 200, Owner = 1, Type = InnerGate, X = 202, Y = 198 };
        sites.Add(ownGate);
        for (int dx = -2; dx <= 2; dx++) for (int dy = -2; dy <= 2; dy++) {
            tiles[Cell3a(204 + dx, 200 + dy)] = new E.LogicDebugInfo {
                structure_layer = ownGate.Id, path_connection_layer = 1,
                path_linkage_layer = dy == 0 ? (4 | 64) : 0, height_layer = 98, default_height_layer = 8, wall_gfx_layer = 1, logic_layer = 0x8000
            };
        }

        // Compact intact enemy castle [502..540] x [380..418] (radius 19 < FindBreach offset=27!).
        // Old FindBreach swept offset=+-27 outside the castle and falsely returned breachPassable=true on tick 1!
        Action paintEnemyBox = () => {
            for (int x = 502; x <= 540; x++) { tiles[Cell3a(x, 380)] = Wall3a(2); tiles[Cell3a(x, 418)] = Wall3a(2); }
            for (int y = 380; y <= 418; y++) {
                if (y >= 397 && y <= 401) {
                    // Intact enemy gatehouse with open path_connection_layer=1 for owner's peasants,
                    // MUST STILL be treated as blocked for attacking ground troops!
                    tiles[Cell3a(502, y)] = new E.LogicDebugInfo {
                        structure_layer = enemyGate.Id, path_connection_layer = 1, path_linkage_layer = 255,
                        height_layer = 8, default_height_layer = 8, logic_layer = 0x8000
                    };
                } else {
                    tiles[Cell3a(502, y)] = Wall3a(2);
                }
                tiles[Cell3a(540, y)] = Wall3a(2);
            }
        };
        paintEnemyBox();

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(Cell3a(x, y), out t) ? t : Open3a();
        };

        Reg3aOrderSink sink;
        var cap = CreateCaptain3a("The Copper Rider", keep, enemyKeep, read, ownPlan, out sink);
        cap.peaceActive = false;
        cap.peaceMinutes = 30;
        cap.peaceEndTick = 72000;
        cap.enclosed = true;
        cap.posture = "counterpush";
        cap.focus = "army";
        cap.enemyLord = new Soldier { Id = 50, Serial = 50, Owner = 2, Type = LordChimp, X = 523, Y = 399, Health = 120000, MaxHealth = 120000 };
        cap.frontierLord = new Soldier { Id = 51, Serial = 51, Owner = 1, Type = LordChimp, X = 183, Y = 203, Health = 120000, MaxHealth = 120000 };
        cap.batteryOwner = 2;
        cap.objectiveSeat = 2;
        cap.batteryX = 458;
        cap.batteryY = 399;
        cap.batteryChosen = 150000;
        cap.frontierMarching = true;
        cap.columnDepartureSize = 80;
        cap.lastSurveyBuildings = sites;

        uint serial = 1000;
        var homeGuard = MakeUnits3a(ref serial, 1, Crossbowman, 14, 183, 200);
        var stagedMelee = MakeUnits3a(ref serial, 1, Sword, 44, 456, 396, 6);
        var stagedRanged = MakeUnits3a(ref serial, 1, Crossbowman, 24, 454, 400, 6);
        var treb = new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = FieldTrebuchet, X = 455, Y = 399, Health = 1000, MaxHealth = 1000 };
        var engCrew = MakeUnits3a(ref serial, 1, Engineer, 3, 455, 399, 2);
        var enemyDefenders = MakeUnits3a(ref serial, 2, Bow, 12, 520, 399, 4);
        var troops = homeGuard.Concat(stagedMelee).Concat(stagedRanged).Concat(new[] { treb }).Concat(engCrew).Concat(enemyDefenders).ToList();
        foreach (var u in stagedMelee.Concat(stagedRanged)) cap.frontierColumn.Add(u.Serial);
        foreach (var e in engCrew) cap.assignedSiegeCrew[e.Serial] = treb.Serial;
        cap.staffedSiegePieces.Add(treb.Serial);
        var ours = troops.Where(u => u.Owner == 1).ToList();
        var foes = troops.Where(u => u.Owner == 2).ToList();

        // 1A: Compact intact castle + intact enemy gatehouse MUST return breachPassable == false!
        Require3a(!cap.BreachPathClear(458, 399, sites),
            "BreachPathClear must reject intact compact enemy castle & intact enemy gatehouse");
        cap.breachTick = 0;
        cap.FindBreach(73200, foes, sites);
        Require3a(!cap.breachPassable,
            "FindBreach must NOT fire false-positive breachPassable on compact intact castle (Crater Lake t=73,200 regression)");

        // 1B: Losing 1 outer fort outside an intact curtain MUST NOT falsely set enemyFortDestroyed = true (Border Patrol regression)!
        cap.SurveyFrontierArmy(73200, troops, sites);
        var sitesAfterOuterTower = sites.Where(b => b.Id != enemyOuterTower.Id).ToList();
        cap.SurveyFrontierArmy(73400, troops, sitesAfterOuterTower);
        Require3a(!cap.enemyFortDestroyed,
            "Losing an outer tower while the main curtain remains sealed must NOT set enemyFortDestroyed=true");

        // 1C: Physically opening a 5-tile breach (destroying enemy gatehouse & clearing tiles) MUST verify passable!
        var sitesBreached = sitesAfterOuterTower.Where(b => b.Id != enemyGate.Id).ToList();
        for (int y = 397; y <= 401; y++) tiles.Remove(Cell3a(502, y));
        Require3a(cap.BreachPathClear(458, 399, sitesBreached),
            "BreachPathClear must accept a genuine open 5-tile walkable breach to enemy lord");
        cap.breachTick = 0;
        Require3a(cap.FindBreach(73500, foes, sitesBreached) && cap.breachPassable,
            "FindBreach must verify breachPassable=true once the enemy gatehouse is genuinely destroyed");

        // 1D: Assault-progress watchdog inside openPassage/decisiveBreach branch:
        // Re-seal the intact curtain behind a falsely-latched enemyFortDestroyed=true, verify column stalls at X=458,
        // watchdog clears enemyFortDestroyed + breachPassable at +2100t, blacklists for 3600t, and resumes siege bombardment!
        paintEnemyBox();
        cap.breachPassable = false;
        cap.breachTick = 0;
        cap.enemyFortDestroyed = true;
        cap.destroyedFortX = 502;
        cap.destroyedFortY = 399;
        cap.nextStorm = 0;
        cap.nextMarch = 0;
        cap.nextBombard = 150000; // hold bombardment until watchdog clears it
        cap.nextBatteryScreen = 150000;
        cap.nextBatteryFormation = 150000;
        var hud = default(E.PlayStateReturnData);
        hud.game_time = 96250;
        hud.gold = 500;
        hud.total_food = 80;
        hud.resources[GoodStone] = 40;

        bool initialCharge = cap.RunFrontierSiege(96250, ours, foes, sitesAfterOuterTower, &hud);
        Require3a(initialCharge && (cap.orderName == "Strike enemy lord" || cap.orderName == "Exploit verified breach"),
            "Initial breach probe at t=96250 should issue assault order (got " + cap.orderName + ")");
        // Advance 2100 ticks while field troops remain stuck at X=458 outside the intact wall -> watchdog MUST fire!
        cap.activeOrder = null;
        cap.nextMarch = 98350;
        bool stalledTick = cap.RunFrontierSiege(98350, ours, foes, sitesAfterOuterTower, &hud);
        Require3a(!stalledTick && !cap.enemyFortDestroyed && !cap.breachPassable && cap.nextBombard == 0,
            "Assault stall watchdog at +2100t must clear enemyFortDestroyed/breachPassable and reset nextBombard=0 (fort=" +
            cap.enemyFortDestroyed + ", passable=" + cap.breachPassable + ", nextBombard=" + cap.nextBombard + ")");
        Require3a(cap.IsBreachBlacklisted(98350 + 3500, 502, 399) && !cap.IsBreachBlacklisted(98350 + 3601, 502, 399),
            "Stalled false breach must be blacklisted for exact 3600 ticks");

        // On the very next tick, OperateBattery MUST resume active siege bombardment against the enemy fortification!
        cap.activeOrder = null;
        sink.Clear();
        bool resumedBombard = false;
        try {
            resumedBombard = cap.RunFrontierSiege(98360, ours, foes, sitesAfterOuterTower, &hud);
        } catch (DllNotFoundException) {
            // AdvanceSiegePlacement invokes native DLL_TroopSelection after OperateBattery commits siegeBuild/siegeX/siegeY.
            resumedBombard = true;
        }
        Require3a(resumedBombard && cap.siegeBuild == Enums.GameActionCommand.Troops_AttackHere &&
            cap.lastBatteryTarget == enemyGate.Id &&
            cap.siegeX >= 498 && cap.siegeX <= 510,
            "After watchdog clears stalled breach, siege battery must immediately resume Troops_AttackHere bombardment (resumed=" +
            resumedBombard + ", build=" + cap.siegeBuild + ", target=" + cap.siegeX + "," + cap.siegeY + ", id=" + cap.lastBatteryTarget + ")");
    }

    // =========================================================================
    // 2. P0: 0-gold C2/C3/CRENAL=26 at ~180g wartime gold + 60t cadence +
    //    independent ring widening; PlanRing3 / GrowFrontier at wartime gold
    //    with resourcePerimeter + relaxed Ring 3 gates; BypassCurtain on Ring 1
    //    slopes and non-rectangular Ring 2 contours (Tries >= 4).
    // =========================================================================
    private static void CheckZeroGoldWallWideningPlanRing3AndBypassCurtain()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 300, Y = 300 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 680, Y = 300 };
        PaintKeepAndDoors3a(tiles, buildings, keep, 100);
        buildings.Add(enemy);
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(Cell3a(x, y), out t) ? t : Open3a();
        };

        var scratch = new CastlePlanScratch();
        var r1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemy, buildings, read, 800);
        Require3a(r1 != null, "PlanRing1 fixture failed");
        int nextId = 300;
        Action<TeamEnclosure> materialize = ring => {
            foreach (var s in ring.Sites) {
                if (s.Mapper == WallMapper) {
                    tiles[Cell3a(s.X, s.Y)] = Wall3a(1);
                } else if (IsStoneGateMapper(s.Mapper)) {
                    var g = new Building { Id = nextId++, Owner = 1, Type = InnerGate, X = s.X - 2, Y = s.Y - 2 };
                    buildings.Add(g);
                    bool ew = IsEastWestGateMapper(s.Mapper);
                    for (int dx = -2; dx <= 2; dx++) for (int dy = -2; dy <= 2; dy++) {
                        bool passage = ew ? dy == 0 : dx == 0;
                        tiles[Cell3a(s.X + dx, s.Y + dy)] = new E.LogicDebugInfo {
                            structure_layer = g.Id, path_connection_layer = 1,
                            path_linkage_layer = passage ? (ew ? (4 | 64) : (1 | 16)) : 0,
                            height_layer = 98, default_height_layer = 8, wall_gfx_layer = 1, logic_layer = 0x8000
                        };
                    }
                } else if (CastleTowerMapper(s.Mapper)) {
                    int lo = s.Mapper == LookoutTowerMapper ? -1 : -3;
                    int hi = s.Mapper == LookoutTowerMapper ? 1 : 2;
                    var tw = new Building { Id = nextId++, Owner = 1, Type = TowerStructureForMapper(s.Mapper), X = s.X + lo, Y = s.Y + lo };
                    buildings.Add(tw);
                    PaintStructure3a(tiles, tw.Id, tw.X, tw.Y, hi - lo + 1, hi - lo + 1);
                } else if (s.Mapper == StairMapper) {
                    tiles[Cell3a(s.X, s.Y)] = new E.LogicDebugInfo {
                        path_connection_layer = 1, path_linkage_layer = 255,
                        height_layer = 40, default_height_layer = 8, wall_gfx_layer = 1, logic_layer = 0x8000
                    };
                }
            }
        };
        materialize(r1);
        var r2 = TeamEnclosure.PlanRing2(new List<Building> { keep }, enemy, buildings, read, r1, scratch, 800);
        Require3a(r2 != null && r2.HasPlannedWallBelt && r2.BeltInfo != null, "PlanRing2 fixture failed");
        materialize(r2);

        // 2A: WidenFrontierWall MUST place C2 -> C3 -> CRENAL=26 at wartime parity gold (260g < 650g),
        // food=15 (>= 10), stone=65 (>= 65 surplus) with 60t cadence on sealed Ring 2 even while an unsealed
        // outer Ring 3 exists, while throttling cash-short/low-stone wartime widening (stone=40, gold=180)!
        Reg3aOrderSink sink;
        var cap = CreateCaptain3a("The Copper Rider", keep, enemy, read, r2, out sink);
        cap.peaceActive = false;
        cap.peaceMinutes = 30;
        cap.previousPerimeters.Add(r1);
        cap.ringStage = 2;
        cap.enclosed = true;
        cap.counts[Granary] = 1; cap.counts[Market] = 1; cap.counts[Stockpile] = 4;
        // Put a dummy unsealed Ring 3 in shared (with sealed Ring 2 in previousPerimeters) to prove
        // widening on sealed Ring 2 is NOT abandoned because a newer outer ring exists!
        var dummyOuter = BuildBox3a(keep, 220, 380, 220, 380, 380, 300);
        cap.previousPerimeters.Add(r2);
        cap.shared = dummyOuter;
        cap.curtain = dummyOuter.Sites.Select(LocalSite).ToList();
        cap.enclosed = false;

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 85000;
        hud.gold = 180;
        hud.total_food = 15; // >= 10 starvation guard, < 35 old gate!
        hud.resources[GoodStone] = 40;

        // Wartime stone-burn throttle: stone=40 (< 65) & gold=180 (< 260) blocks wartime widening.
        cap.nextWidthSurvey = 0;
        Require3a(!cap.WidenFrontierWall(85000, &hud, buildings),
            "WidenFrontierWall must throttle wartime stone=40/gold=180 widening to avoid starving recruitment");

        // Wartime parity budget: stone=65, gold=260 (< 650 old gate!), food=15.
        hud.gold = 260;
        hud.resources[GoodStone] = 65;

        // Starvation negative control: food = 9 (< 10) blocks widening.
        hud.total_food = 9;
        cap.nextWidthSurvey = 0;
        Require3a(!cap.WidenFrontierWall(85000, &hud, buildings),
            "WidenFrontierWall must still respect starvation protection (food < 10)");
        hud.total_food = 15;

        // Place C2 at gold=260g, stone=65, food=15 (and verify 60-tick responsive cadence!).
        cap.nextWidthSurvey = 0;
        Require3a(cap.WidenFrontierWall(85000, &hud, buildings) &&
            cap.drawing != null && cap.drawing.Mapper == WallMapper && cap.pendingWallDepth == 2 &&
            cap.nextWidthSurvey == 85060,
            "WidenFrontierWall must place belt C2 at 260g wartime parity gold, 65 stone, 15 food with 60t cadence (got depth=" +
            cap.pendingWallDepth + ", next=" + cap.nextWidthSurvey + ")");
        // Materialize all C2 tiles on Ring 2 -> Stage B (C3) MUST unlock immediately at stone=65, gold=260g!
        foreach (var s in r2.BeltInfo.Course2Sites) tiles[Cell3a(s.X, s.Y)] = Wall3a(1);
        cap.drawing = null;
        cap.nextWidthSurvey = 0;
        Require3a(cap.WidenFrontierWall(85060, &hud, buildings) &&
            cap.drawing != null && cap.drawing.Mapper == WallMapper && cap.pendingWallDepth == 3 &&
            cap.nextWidthSurvey == 85120,
            "WidenFrontierWall must place belt C3 at 260g wartime parity gold & 65 stone so CRENAL=26 never deadlocks");
        // Materialize all C3 tiles on Ring 2 -> Stage C (CRENAL=26) MUST execute immediately at stone=95 overflow (even at 180g)!
        foreach (var s in r2.BeltInfo.Course3Sites) tiles[Cell3a(s.X, s.Y)] = Wall3a(1);
        hud.gold = 180;
        hud.resources[GoodStone] = 95;
        cap.drawing = null;
        cap.nextWidthSurvey = 0;
        Require3a(cap.WidenFrontierWall(85120, &hud, buildings) &&
            cap.drawing != null && cap.drawing.Mapper == CrenelMapper && cap.pendingWallDepth == 4 &&
            cap.nextWidthSurvey == 85180,
            "WidenFrontierWall must place CRENAL=26 at stone=95 overflow (even at 180g) while outer ring is unsealed");
        cap.drawing = null;

        // 2B: GrowFrontier + PlanRing3 at wartime gold (~200g < FrontierGrowthReady), stone=45,
        // WITH resourcePerimeter != null AND gently varied terrain + trees in Ring 3 band!
        // Restore cap.shared = r2 (closed functional Ring 2) and add mild height variation & trees in outer Ring 3 ring.
        cap.previousPerimeters.Remove(r2);
        cap.shared = r2;
        cap.ringStage = 2;
        cap.enclosed = true;
        cap.curtain = r2.Sites.Select(LocalSite).ToList();
        cap.resourcePerimeter = BuildBox3a(keep, 360, 395, 290, 325, 360, 305);
        cap.resourceRoads.Clear();
        for (int rx = 345; rx <= 395; rx++) cap.resourceRoads.Add(Cell3a(rx, 305));
        // Paint gentle terrain ripples (dh = 8..10) + trees in outer Ring 3 band [d = 68..105] so strict Pass 0 gate
        // search (0 height delta, 0 trees) finds 0 gates and Pass 1 relaxed gate fallback MUST succeed!
        for (int px = 180; px <= 420; px++) {
            for (int py = 180; py <= 420; py++) {
                int dist = Math.Max(Math.Abs(px - 300), Math.Abs(py - 300));
                if (dist < 62 || dist > 110) continue;
                int key = Cell3a(px, py);
                if (tiles.ContainsKey(key)) continue;
                int h = 8 + ((px + py) % 3); // delta up to 2 across any 5x5 gate!
                tiles[key] = new E.LogicDebugInfo {
                    path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = h, default_height_layer = h,
                    logic_layer = ((px * 7 + py * 13) % 5 == 0) ? 0x9000 : 0x8000 // scattered trees
                };
            }
        }
        var own14 = new List<Building> { keep };
        for (int i = 0; i < 14; i++) own14.Add(new Building { Id = 800 + i, Owner = 1, Type = Hovel, X = 290 + (i % 5) * 3, Y = 290 + (i / 5) * 3 });
        hud.gold = 200; // wartime gold, far below FrontierGrowthReady (~1,200g+)!
        hud.total_food = 30;
        hud.resources[GoodStone] = 45;
        cap.nextGrowthSurvey = 0;
        cap.growthStage = 0;
        Require3a(!cap.FrontierGrowthReady(&hud) && cap.CanSurveyOuterRingGrowth(&hud),
            "CanSurveyOuterRingGrowth must unlock Ring 3 survey at 200g wartime gold & 45 stone when FrontierGrowthReady is false");
        cap.GrowFrontier(90000, &hud, own14, buildings);
        Require3a(cap.ringStage == 3 && cap.shared != null && cap.shared.PlanStage == 3 && cap.shared.Ring3Info != null &&
            cap.shared.Ring3Info.GateCount > 0 && cap.growthStage == 0,
            "GrowFrontier must advance closed Ring 2 -> Ring 3 at wartime gold (200g, 45 stone) with resourcePerimeter & rippled outer terrain without bumping growthStage (stage=" +
            cap.ringStage + ", growthStage=" + cap.growthStage + ")");

        // 2C: Automatic BypassCurtain on BOTH non-rectangular Ring 2 contour (Border Patrol 230..238,388)
        // AND sloped Ring 1 wall segment (Bow Ridge 147/157) at Tries >= 4!
        var bpTiles = new Dictionary<int, E.LogicDebugInfo>();
        var bpBuildings = new List<Building>();
        var bpKeep = new Building { Id = 1, Owner = 1, Type = 41, X = 300, Y = 300 };
        var bpEnemy = new Building { Id = 2, Owner = 2, Type = 41, X = 650, Y = 300 };
        PaintKeepAndDoors3a(bpTiles, bpBuildings, bpKeep, 100);
        bpBuildings.Add(bpEnemy);
        // Carve a natural cliff outcrop at (332, 332) so Ring 2 min-cut contour bends non-rectangularly.
        for (int px = 328; px <= 336; px++) for (int py = 328; py <= 336; py++) bpTiles[Cell3a(px, py)] = Cliff3a();
        Func<int, int, E.LogicDebugInfo> bpRead = (x, y) => {
            E.LogicDebugInfo t;
            return bpTiles.TryGetValue(Cell3a(x, y), out t) ? t : Open3a();
        };
        var bpR1 = TeamEnclosure.PlanRing1(new List<Building> { bpKeep }, bpEnemy, bpBuildings, bpRead, 800);
        Require3a(bpR1 != null, "Bypass fixture Ring 1 failed");
        int bpId = 400;
        foreach (var s in bpR1.Sites) {
            if (s.Mapper == WallMapper) bpTiles[Cell3a(s.X, s.Y)] = Wall3a(1);
            else if (IsStoneGateMapper(s.Mapper)) {
                var g = new Building { Id = bpId++, Owner = 1, Type = InnerGate, X = s.X - 2, Y = s.Y - 2 };
                bpBuildings.Add(g);
                bool ew = IsEastWestGateMapper(s.Mapper);
                for (int dx = -2; dx <= 2; dx++) for (int dy = -2; dy <= 2; dy++) {
                    bool passage = ew ? dy == 0 : dx == 0;
                    bpTiles[Cell3a(s.X + dx, s.Y + dy)] = new E.LogicDebugInfo {
                        structure_layer = g.Id, path_connection_layer = 1,
                        path_linkage_layer = passage ? (ew ? (4 | 64) : (1 | 16)) : 0,
                        height_layer = 98, default_height_layer = 8, wall_gfx_layer = 1, logic_layer = 0x8000
                    };
                }
            }
        }
        var bpR2 = TeamEnclosure.PlanRing2(new List<Building> { bpKeep }, bpEnemy, bpBuildings, bpRead, bpR1, scratch, 800);
        Require3a(bpR2 != null && bpR2.BeltInfo != null, "Bypass fixture Ring 2 failed");
        Reg3aOrderSink bpSink;
        var bpCap = CreateCaptain3a("The Copper Rider", bpKeep, bpEnemy, bpRead, bpR2, out bpSink);
        bpCap.previousPerimeters.Add(bpR1);
        bpCap.ringStage = 2;
        // Find a Ring 2 wall site far from gates & NOT on the outer bounding rectangle (non-rectangular min-cut contour!).
        var r2Walls = bpCap.curtain.Where(s => s.Mapper == WallMapper && !s.TowerAccess &&
            bpR2.Sites.Where(g => IsStoneGateMapper(g.Mapper)).All(g => SupportDistance(s.X, s.Y, g.X, g.Y) > 10)).ToList();
        var interiorContourWall = r2Walls.FirstOrDefault(s => !bpR2.IsOnBoundaryOutline(s.X, s.Y)) ?? r2Walls[0];
        // Mark a 3-tile run around interiorContourWall as Tries=4 + SlopeFlag (reproducing Border Patrol Ring 2 stall).
        var failedRun = r2Walls.Where(w => SupportDistance(w.X, w.Y, interiorContourWall.X, interiorContourWall.Y) <= 1).ToList();
        foreach (var fw in failedRun) {
            fw.Tries = 4;
            var st = Open3a();
            st.logic_layer |= TeamEnclosure.SlopeFlag;
            bpTiles[Cell3a(fw.X, fw.Y)] = st;
        }
        bool bypassedR2 = bpCap.BypassCurtain(interiorContourWall.X, interiorContourWall.Y, bpBuildings);
        Require3a(bypassedR2 &&
            !bpR2.Sites.Any(s => s.Mapper == WallMapper && s.X == interiorContourWall.X && s.Y == interiorContourWall.Y) &&
            !bpR2.BeltInfo.Course1Tiles.Contains(Cell3a(interiorContourWall.X, interiorContourWall.Y)),
            "BypassCurtain must reroute failed non-rectangular Ring 2 wall tiles (Tries>=4) and sync BeltInfo");

        // Also verify sloped Ring 1 wall bypass (Bow Ridge reproduction).
        var r1SlopeWalls = bpR1.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess &&
            bpR1.Sites.Where(g => IsStoneGateMapper(g.Mapper)).All(g => SupportDistance(s.X, s.Y, g.X, g.Y) > 10)).ToList();
        var r1Target = r1SlopeWalls[r1SlopeWalls.Count / 2];
        var r1Run = r1SlopeWalls.Where(w => SupportDistance(w.X, w.Y, r1Target.X, r1Target.Y) <= 1).ToList();
        var r1FailedKeys = new HashSet<int>();
        foreach (var rw in r1Run) {
            r1FailedKeys.Add(Cell3a(rw.X, rw.Y));
            var st = Open3a();
            st.logic_layer |= TeamEnclosure.SlopeFlag;
            bpTiles[Cell3a(rw.X, rw.Y)] = st;
        }
        bool bypassedR1 = bpR1.TryBypass(r1Target.X, r1Target.Y, bpBuildings, bpRead, null, r1FailedKeys);
        Require3a(bypassedR1 && !bpR1.Sites.Any(s => s.Mapper == WallMapper && s.X == r1Target.X && s.Y == r1Target.Y),
            "TryBypass must automatically reroute sloped Ring 1 wall tiles (Bow Ridge regression)");
    }

    // =========================================================================
    // 3. P0: Sector-only Clearance pause (Open Desert), terraced exact-6x6
    //    StoneBarracks fallback (Bow Ridge), and MP-Two Falls S1 close-ally
    //    estate fallback for Hovels, Orchards, and Quarries (+ enemy negative control).
    // =========================================================================
    private static void CheckSectorOnlyClearanceTerracedBarracksAndMpTwoFallsS1Estate()
    {
        // --- 3A: Sector-only Clearance pause (Open Desert: contested east gate 412,411 vs uncontested west wall 369,412) ---
        var odTiles = new Dictionary<int, E.LogicDebugInfo>();
        var odBuildings = new List<Building>();
        var odKeep = new Building { Id = 1, Owner = 1, Type = 41, X = 388, Y = 408 };
        var odEnemy = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 408 };
        PaintKeepAndDoors3a(odTiles, odBuildings, odKeep, 100);
        odBuildings.Add(odEnemy);
        var odMarket = new Building { Id = 15, Owner = 1, Type = Market, X = 382, Y = 400 };
        odBuildings.Add(odMarket);
        PaintStructure3a(odTiles, odMarket.Id, odMarket.X, odMarket.Y, 4, 4);

        var odPlan = BuildBox3a(odKeep, 369, 412, 390, 430, 412, 411, GateEastWestMapper);
        // Add a second standing west-north gate at (390, 390) so west walls aren't final-trap blocked.
        odPlan.Sites.RemoveAll(s => s.Mapper == WallMapper && s.Y == 390 && Math.Abs(s.X - 390) <= 2);
        odPlan.Sites.Add(new TeamEnclosure.Site { X = 390, Y = 390, Mapper = GateNorthSouthMapper });
        var odNorthGate = new Building { Id = 201, Owner = 1, Type = InnerGate, X = 388, Y = 388 };
        odBuildings.Add(odNorthGate);
        for (int dx = -2; dx <= 2; dx++) for (int dy = -2; dy <= 2; dy++) {
            odTiles[Cell3a(390 + dx, 390 + dy)] = new E.LogicDebugInfo {
                structure_layer = odNorthGate.Id, path_connection_layer = 1,
                path_linkage_layer = dx == 0 ? (1 | 16) : 0, height_layer = 98, default_height_layer = 8, wall_gfx_layer = 1, logic_layer = 0x8000
            };
        }
        // Build all walls except west face 369,412..413 and east gate 412,411 (contested!).
        foreach (var s in odPlan.Sites.Where(p => p.Mapper == WallMapper)) {
            if (s.X == 369 && (s.Y == 412 || s.Y == 413)) continue;
            if (Math.Abs(s.X - 412) <= 3 && Math.Abs(s.Y - 411) <= 3) continue;
            odTiles[Cell3a(s.X, s.Y)] = Wall3a(1);
        }
        Func<int, int, E.LogicDebugInfo> odRead = (x, y) => {
            E.LogicDebugInfo t;
            return odTiles.TryGetValue(Cell3a(x, y), out t) ? t : Open3a();
        };

        Reg3aOrderSink odSink;
        var odCap = CreateCaptain3a("The Copper Rider", odKeep, odEnemy, odRead, odPlan, out odSink);
        odCap.peaceActive = false;
        odCap.counts[Market] = 1;
        odCap.counts[StoneBarracks] = 1;
        // Enemy squad contesting ONLY the east gate at (412, 411)!
        var eastRaiders = new List<Soldier> {
            new Soldier { Id = 901, Serial = 901, Owner = 2, Type = Sword, X = 418, Y = 411, Health = 1000, MaxHealth = 1000 },
            new Soldier { Id = 902, Serial = 902, Owner = 2, Type = Bow, X = 420, Y = 411, Health = 1000, MaxHealth = 1000 }
        };
        odCap.observedEnemyTroops = eastRaiders;
        odCap.observedAllEnemyUnits = eastRaiders;
        var odHud = default(E.PlayStateReturnData);
        odHud.game_time = 30070;
        odHud.gold = 400;
        odHud.total_food = 50;
        odHud.resources[GoodStone] = 70;
        var odOwn = odBuildings.Where(b => b.Owner == 1).ToList();

        // East gate (412, 411) MUST be paused by Clearance, while uncontested west wall (369, 412) MUST build immediately!
        Require3a(odCap.IsBuildSiteContestedByClearance(30070, 412, 411, GateEastWestMapper, 0, eastRaiders, false),
            "East gate (412,411) with enemy at (418,411) must be paused by Clearance FSM");
        Require3a(!odCap.IsBuildSiteContestedByClearance(30070, 369, 412, WallMapper, 0, eastRaiders, false),
            "Uncontested west wall (369,412) must NOT be paused by east gate Clearance sector");
        odCap.nextCurtainBuild = 0;
        bool builtWest = odCap.BuildCurtain(30070, &odHud, odOwn, odBuildings, false);
        Require3a(builtWest && odCap.drawing != null && odCap.drawing.Mapper == WallMapper &&
            odCap.drawing.X == 369 && (odCap.drawing.Y == 412 || odCap.drawing.Y == 413),
            "Sector-only Clearance pause on east gate (412,411) must let uncontested west wall (369,412..413) build immediately (built=" +
            builtWest + ", drawing=" + (odCap.drawing == null ? "null" : odCap.drawing.X + "," + odCap.drawing.Y) + ")");
        // Gate aperture protection negative control: wall tile inside east gate's aperture (412,410) MUST remain blocked.
        Require3a(odCap.CurtainWallBlockedByUnbuiltGate(new Site { X = 412, Y = 410, Mapper = WallMapper }, odBuildings, false, eastRaiders),
            "Contested unbuilt gate must still protect its own aperture footprint (412,410)");

        // --- 3B: Terraced exact-10x10 StoneBarracks fallback (Bow Ridge narrow shelf [-2..+7]) ---
        const int RidgeH = 120, TerraceH = 90;
        var brTiles = new Dictionary<int, E.LogicDebugInfo>();
        var brBuildings = new List<Building>();
        var brKeep = new Building { Id = 1, Owner = 1, Type = 41, X = 300, Y = 300 };
        var brEnemy = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 300 };
        PaintKeepAndDoors3a(brTiles, brBuildings, brKeep, 100, RidgeH);
        brBuildings.Add(brEnemy);
        var brHovel = new Building { Id = 35, Owner = 1, Type = Hovel, X = 301, Y = 330 };
        brBuildings.Add(brHovel);
        PaintStructure3a(brTiles, brHovel.Id, brHovel.X, brHovel.Y, 3, 3, TerraceH);

        Func<int, int, E.LogicDebugInfo> brRead = (px, py) => {
            E.LogicDebugInfo v;
            if (brTiles.TryGetValue(Cell3a(px, py), out v)) return v;
            // Inside Ring 1 [288..314, 288..314]: sloped ridge (height varies every 2 tiles -> StoneBarracksFootprintValid fails!).
            if (px >= 288 && px <= 314 && py >= 288 && py <= 314) {
                int sh = RidgeH - ((px + py) % 3) * 2;
                return Open3a(sh);
            }
            // Walkable ramp south from keep door (x=301..305, y=315..324 descending smoothly to TerraceH=90).
            if (px >= 301 && px <= 305 && py >= 315 && py <= 324) {
                return Open3a(RidgeH - (py - 314) * 3);
            }
            // Narrow exact-10x10 flat terrace at [309..318, 327..336] (cursor (311, 329) has [-2..+7] = [309..318, 327..336]!).
            // Note: x=308 and y=326 are CLIFF so 7x7 ClearCursor(..., 3, 3) rejects (311, 329), ONLY exact DE 2.8.2 [-2..+7] succeeds!
            if (px >= 301 && px <= 308 && py >= 325 && py <= 333) {
                if (px <= 307 || py == 329) return Open3a(TerraceH);
            }
            if (px >= 309 && px <= 318 && py >= 327 && py <= 336) {
                return Open3a(TerraceH);
            }
            return Cliff3a(RidgeH);
        };
        var brInner = BuildBox3a(brKeep, 287, 315, 287, 315, 303, 315, GateNorthSouthMapper);
        Reg3aOrderSink brSink;
        var brCap = CreateCaptain3a("The Copper Rider", brKeep, brEnemy, brRead, brInner, out brSink);
        brCap.layerPlacementTick = 2000;
        var barracksPlan = new Plan("barracks", 1, 22);
        int bx = brKeep.X, by = brKeep.Y;
        Require3a(brCap.LayerPlacement(barracksPlan, brBuildings, ref bx, ref by) && bx == 311 && by == 329,
            "Terraced StoneBarracks fallback must skip sloped inner pads and land on narrow exact-10x10 terrace (311,329), got (" + bx + "," + by + ")");

        // --- 3C: MP-Two Falls S1 close-ally keep-estate fallback (Hovel, Orchard, Quarry) + enemy negative control ---
        var tfTiles = new Dictionary<int, E.LogicDebugInfo>();
        var tfBuildings = new List<Building>();
        var s1Keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var s2AllyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 230, Y = 200 }; // close allied teammate keep!
        var s3EnemyKeep = new Building { Id = 3, Owner = 3, Type = 41, X = 560, Y = 200 };
        PaintKeepAndDoors3a(tfTiles, tfBuildings, s1Keep, 100);
        PaintKeepAndDoors3a(tfTiles, tfBuildings, s2AllyKeep, 110);
        tfBuildings.Add(s3EnemyKeep);
        var s1Gran = new Building { Id = 19, Owner = 1, Type = Granary, X = 209, Y = 206 };
        var s1Stock = new Building { Id = 10, Owner = 1, Type = Stockpile, X = 209, Y = 198 };
        tfBuildings.Add(s1Gran);
        tfBuildings.Add(s1Stock);
        PaintStructure3a(tfTiles, s1Gran.Id, s1Gran.X, s1Gran.Y, 4, 4);
        PaintStructure3a(tfTiles, s1Stock.Id, s1Stock.X, s1Stock.Y, 5, 5);

        // Paint oasis patch at [246..266, 214..234] (closer to allied S2 at 230,200 than S1 at 200,200, outside S2's 12-tile core!).
        for (int px = 246; px <= 266; px++)
            for (int py = 214; py <= 234; py++)
                tfTiles[Cell3a(px, py)] = Oasis3a();
        // Paint stone outcrop at [248..258, 174..184] (closer to allied S2 than S1, outside S2's 12-tile core!).
        for (int px = 248; px <= 258; px++)
            for (int py = 174; py <= 184; py++)
                tfTiles[Cell3a(px, py)] = Stone3a();

        Func<int, int, E.LogicDebugInfo> tfRead = (px, py) => {
            E.LogicDebugInfo v;
            if (tfTiles.TryGetValue(Cell3a(px, py), out v)) return v;
            // Box off S1's west/north/south (x <= 214, except keep yard [197..214, 195..212]) with cliffs!
            if (px <= 214 && !(px >= 197 && px <= 214 && py >= 195 && py <= 212)) return Cliff3a();
            return Open3a();
        };

        var tfRing1 = BuildBox3a(s1Keep, 192, 218, 192, 216, 218, 206);
        Reg3aOrderSink tfSink;
        var tfCap = CreateCaptain3a("The Copper Rider", s1Keep, s3EnemyKeep, tfRead, tfRing1, out tfSink,
            opponentSeats: new[] { 3 }, allySeats: new[] { 2 });
        var tfOwn = tfBuildings.Where(b => b.Owner == 1).ToList();

        // 1) Hovel: pass a Ring 1 reserved wall tile (218, 200) -> LayerPlacement MUST invoke FindLayerHousingSite
        //    and return a legal unreserved Hovel site on shared allied ground outside S2's core halo!
        var hovelPlan = new Plan("hovel", 30, 50);
        int hx = 218, hy = 200; // Ring 1 reserved wall!
        Require3a(tfCap.LayerPlacement(hovelPlan, tfBuildings, ref hx, ref hy) &&
            !tfCap.Reserved(hx, hy) && SupportDistance(s2AllyKeep.X, s2AllyKeep.Y, hx, hy) >= AlliedKeepCoreHalo,
            "MP-Two Falls S1 Hovel fallback must redirect away from Ring 1 reserved wall onto shared allied ground (got " + hx + "," + hy + ")");
        string hWhy;
        Require3a(tfCap.EstatePlacement(hovelPlan, tfOwn, tfBuildings, hx, hy, tfRead(hx, hy), out hWhy),
            "MP-Two Falls S1 chosen Hovel site (" + hx + "," + hy + ") must pass EstatePlacement: " + hWhy);

        // 2) Orchard: MUST succeed on the shared allied oasis [246..266, 214..234]!
        var orchardPlan = new Plan("orchard", 8, 85);
        int ox, oy; string oWhy;
        Require3a(tfCap.FindCopperOrchardSite(orchardPlan, 1000, tfOwn, tfBuildings, out ox, out oy, out oWhy, 400) &&
            ox >= 246 && ox <= 266 && oy >= 214 && oy <= 234,
            "MP-Two Falls S1 Orchard must place on shared allied oasis instead of stalling at food=18 (got " + ox + "," + oy + ")");

        // 3) Quarry: MUST succeed on the shared allied stone outcrop [248..258, 174..184]!
        var quarryPlan = new Plan("quarry", 3, 95);
        var stoneCells = new List<int>();
        for (int px = 248; px <= 258; px++) for (int py = 174; py <= 184; py++) stoneCells.Add(Cell3a(px, py));
        int qx = 0, qy = 0; string qWhy;
        Require3a(tfCap.FrontierMineralSite(quarryPlan, stoneCells, tfBuildings, ref qx, ref qy) &&
            tfCap.StoneHaulPreSubmitValid(quarryPlan, tfOwn, tfBuildings, qx, qy, tfRead(qx, qy), out qWhy),
            "MP-Two Falls S1 Quarry must place on shared allied stone outcrop instead of stalling at stone=0");

        // 4) Negative controls: S2's 12-tile personal core halo AND enemy S3's estate MUST STILL be rejected!
        Require3a(!tfCap.WithinKeepEstate(s1Keep, tfBuildings, s2AllyKeep.X + 4, s2AllyKeep.Y + 4),
            "Allied teammate's 12-tile keep core halo must remain protected");
        Require3a(!tfCap.WithinKeepEstate(s1Keep, tfBuildings, 420, 200),
            "Enemy keep S3 estate (420,200) must remain strictly rejected");
    }

    // =========================================================================
    // 4. P1: Wartime CombatSurge (+5) lean gold reserve (~200g Dancing Bear
    //    without churn) + wood-surplus Fletcher scaling (wood >= 80, bows/xbows == 0).
    // =========================================================================
    private static void CheckWartimeCombatSurgeGoldFloorAndWoodSurplusFletcherScaling()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 250, Y = 250 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 250 };
        PaintKeepAndDoors3a(tiles, buildings, keep, 100);
        buildings.Add(enemy);
        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(Cell3a(px, py), out v) ? v : Open3a();
        };

        Reg3aOrderSink sink;
        var cap = CreateCaptain3a("The Copper Rider", keep, enemy, read, null, out sink);
        cap.SetPeaceMinutes(30);
        cap.peaceActive = false;
        cap.counts[Granary] = 1; cap.counts[Market] = 1; cap.counts[Stockpile] = 4;
        cap.counts[Woodcutter] = 4; cap.counts[WheatFarm] = 2; cap.counts[Mill] = 1;
        cap.counts[Bakery] = 6; cap.counts[Armoury] = 1; cap.counts[StoneBarracks] = 1;
        cap.counts[Fletcher] = 2;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Bakery, 0, 1, 1);
        cap.timberOutput.Observe(75000, 100, true);
        cap.timberOutput.Observe(79800, 220, true);
        cap.foodOutput.Observe(75000, 100, true);
        cap.foodOutput.Observe(79800, 220, true);
        cap.firstRegularHireObserved = true;
        cap.frontierThreat = 6; // active battle -> CombatSurgeBonusGold > 0
        cap.frontierRoster[Crossbowman] = 18;
        cap.frontierRoster[Sword] = 12; // 30 combat troops >= 20!

        var own = buildings.Where(b => b.Owner == 1).ToList();
        var hud = default(E.PlayStateReturnData);
        hud.game_time = 80000;
        hud.population = 100; // needed = 7, total capCombat = 140g
        hud.housing_cap = 112;
        hud.popularity = 100;
        hud.gold = 200; // Wartime gold ~200g (previously blocked by 200g OperatingCashReserve!)
        hud.total_food = 25; // >= 20 wartime threshold
        hud.rationing = 2;
        hud.tax_rate = 5;
        hud.tax_popularity = -100;
        hud.upcoming_total_popularity = 0;
        hud.resources[GoodWood] = 185;
        hud.resources[GoodBread] = 25;

        // 4A: Wartime CombatSurge (+5) MUST place Dancing Bear at gold=200g (army=30 >= 20, food=25 >= 20)!
        bool builtBear = cap.ManageFrontierFearPosture(80000, &hud, own, buildings, null);
        Require3a(builtBear && cap.frontierActiveFearTarget == FearPosture.CombatSurge &&
            sink.MapCalls.Any(c => c.Mapper == (int)Enums.eMappers.MAPPER_DANCING_BEAR && c.MouseState == 1),
            "Wartime CombatSurge (+5) must build Dancing Bear at gold=200g when army>=20 && food>=20 (acted=" +
            builtBear + ", target=" + cap.frontierActiveFearTarget + ")");

        // Anti-churn dwell: add the built Dancing Bear and drop threat to 0 for 1000 ticks (< 4800t dwell) -> MUST NOT demolish!
        var bearCall = sink.MapCalls.First(c => c.Mapper == (int)Enums.eMappers.MAPPER_DANCING_BEAR && c.MouseState == 1);
        var bearBld = new Building { Id = 250, Serial = 2500, Owner = 1, Type = DancingBear, X = bearCall.X, Y = bearCall.Y };
        own.Add(bearBld); buildings.Add(bearBld);
        cap.settlementRequests.Remove(DancingBear);
        hud.good_things = 1; hud.fear_factor = 1; hud.fearFactor_popularity = 25;
        cap.frontierThreat = 0;
        sink.Clear();
        hud.game_time = 81000;
        cap.ManageFrontierFearPosture(81000, &hud, own, buildings, null);
        Require3a(cap.frontierActiveFearTarget == FearPosture.CombatSurge &&
            !sink.MapCalls.Any(c => c.Mapper == (int)Enums.eMappers.MAPPER_DELETE),
            "Wartime CombatSurge must preserve 4800t anti-churn dwell after building Dancing Bear");

        // Negative controls for lean gold reserve:
        // (1) gold=115g -> 115 - 20 = 95 < 100 (OperatingCashReserve / 2) MUST block!
        cap.frontierThreat = 6;
        cap.nextFearActionTick = 0;
        hud.gold = 115;
        hud.game_time = 81200;
        sink.Clear();
        Require3a(!cap.ManageFrontierFearPosture(81200, &hud, own, buildings, null) && sink.MapCalls.Count == 0,
            "Wartime Dancing Bear must still respect OperatingCashReserve/2 (100g) floor at gold=115");
        // (2) army < 20 -> reserve reverts to 200g, so gold=200g blocks!
        hud.gold = 200;
        cap.frontierRoster[Crossbowman] = 10;
        cap.frontierRoster[Sword] = 5; // 15 < 20
        Require3a(cap.GoodFearCashReserve(&hud) == WorkforceBudget.OperatingCashReserve &&
            !cap.ManageFrontierFearPosture(81300, &hud, own, buildings, null),
            "When army < 20, GoodFearCashReserve must remain full OperatingCashReserve (200g)");

        // 4B: Wood-surplus Fletcher scaling when wood >= 80 and bows/xbows == 0 (in P0/P1 peace & P2 war)!
        var fletcherPlan = new Plan("fletcher", 2, 30);
        hud.resources[GoodWood] = 185;
        hud.resources[GoodBows] = 0;
        hud.resources[GoodCrossbows] = 0;
        hud.population = 70;
        hud.total_food = 28;
        hud.gold = 210; // wartime gold < 600g!
        cap.peaceActive = false;
        int scaledGoalWar = cap.FrontierSupplyGoal(fletcherPlan, 2, &hud);
        Require3a(scaledGoalWar >= 6 && scaledGoalWar <= 8 && cap.FrontierBuildAllowed(fletcherPlan, &hud),
            "Wood-surplus wartime Fletcher must scale goal >= 6 and pass FrontierBuildAllowed at wood=185, bows/xbows=0, gold=210 (goal=" + scaledGoalWar + ")");

        // Also during Peace Boom (P0/P1) at wood=130, gold=260, bows=0, xbows=0!
        cap.peaceActive = true;
        cap.peaceEndClock = 72000;
        hud.game_time = 20000;
        hud.resources[GoodWood] = 130;
        hud.gold = 260;
        int scaledGoalPeace = cap.FrontierSupplyGoal(fletcherPlan, 2, &hud);
        Require3a(scaledGoalPeace >= 6 && cap.FrontierBuildAllowed(fletcherPlan, &hud),
            "Wood-surplus peace Fletcher must scale goal >= 6 and pass FrontierBuildAllowed at wood=130, gold=260 (goal=" + scaledGoalPeace + ")");

        // Negative control: when ranged weapons are stocked (bows=12, xbows=12) OR wood < 80, no extra scaling & 600g floor stays.
        hud.resources[GoodBows] = 12;
        hud.resources[GoodCrossbows] = 12;
        Require3a(cap.FrontierSupplyGoal(fletcherPlan, 2, &hud) == 2 && !cap.FrontierBuildAllowed(fletcherPlan, &hud),
            "Stocked ranged weapons (bows=12, xbows=12) must hold base Fletcher goal=2 and keep 600g peacetime gate");
        hud.resources[GoodBows] = 0;
        hud.resources[GoodCrossbows] = 0;
        hud.resources[GoodWood] = 50;
        Require3a(cap.FrontierSupplyGoal(fletcherPlan, 2, &hud) == 2 && !cap.FrontierBuildAllowed(fletcherPlan, &hud),
            "Low wood (50 < 80) must hold base Fletcher goal=2 and keep 600g peacetime gate");
    }
}
