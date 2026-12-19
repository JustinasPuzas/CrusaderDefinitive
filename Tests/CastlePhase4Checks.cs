using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class CastlePhase4Checks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: Castle Planning Phase 4 (Adaptive Lush >=35% 240-tile farm reserve, atomic 9/9 3x3 zero-gap flush moats, dh>=130 skip, segmented projecting-tower frontage, R3->flanks->R2->R1 priority, dry R1 crossings, DRAWBRIDGE=105 pre-dig + SetDrawbridgeRaised(1008), 0 self-trapping, digger reserves, and Clearance FSM).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckCastlePhase4();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class Phase4OrderSink : INativeOrderSink
    {
        public readonly List<int[]> GameActions = new List<int[]>(); // [action, structureId, value, value2]
        public readonly List<int> StartedMappers = new List<int>();
        public readonly List<int[]> MapActions = new List<int[]>(); // [mapper, x, y, constructingOnly, mouseState]

        public int GameAction(int action, int structureId, int value, int value2)
        {
            GameActions.Add(new[] { action, structureId, value, value2 });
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
            GameActions.Clear();
            StartedMappers.Clear();
            MapActions.Clear();
        }
    }

    internal static void CheckCastlePhase4()
    {
        CheckDrawbridgeOffsetsOrdersAndRuntimeControl();
        CheckAdaptiveLushMapProtectionAnd240FarmReserve();
        CheckAtomic3x3FlushMoatPlateauSkipAndProjectingTowerFrontage();
        CheckThreeRingPriorityDryRing1AndPreDigDrawbridgeSequencing();
        CheckDiggerSourcingGuardrailsAndClearanceFsm();
    }

    private static void RequireP4(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("CastlePhase4 check failed: " + reason);
    }

    private static int P4Key(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo P4Open(int height = 8, bool oasis = false)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = (byte)(oasis ? 0x10 : 0x00),
            town_oasis = (byte)(oasis ? 1 : 0)
        };
    }

    private static E.LogicDebugInfo P4Wall(int ownerSeat, int height = 8, bool crenel = false)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = crenel ? 0x8300 : 0x8100
        };
    }

    private static E.LogicDebugInfo P4TowerCell(int structureId, int height = 8)
    {
        return new E.LogicDebugInfo {
            structure_layer = structureId, path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = height + 90, default_height_layer = height,
            logic_layer = 0x8000
        };
    }

    private static void PaintP4Building(Dictionary<int, E.LogicDebugInfo> tiles, Building b, int span, int height = 8)
    {
        for (int dx = 0; dx < span; dx++)
            for (int dy = 0; dy < span; dy++)
                tiles[P4Key(b.X + dx, b.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = b.Id, path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = height, default_height_layer = height, logic_layer = 0x8000
                };
    }

    private static void PaintP4Tower(Dictionary<int, E.LogicDebugInfo> tiles, Building tower, int height = 8)
    {
        int span = tower.Type == LookoutTower ? 3 : 6;
        for (int dx = 0; dx < span; dx++)
            for (int dy = 0; dy < span; dy++)
                tiles[P4Key(tower.X + dx, tower.Y + dy)] = P4TowerCell(tower.Id, height);
    }

    private static void PaintP4Gate(Dictionary<int, E.LogicDebugInfo> tiles, Building gate, bool ew, bool open, int height = 8)
    {
        int half = GateStructureHalf(gate.Type);
        int cx = gate.X + half, cy = gate.Y + half;
        int laneHalf = half >= 3 ? 1 : 0;
        for (int dx = -half; dx <= half; dx++)
            for (int dy = -half; dy <= half; dy++)
            {
                bool lane = ew ? Math.Abs(dy) <= laneHalf : Math.Abs(dx) <= laneHalf;
                byte links = 0;
                if (open && lane) links = (byte)(ew ? (0x04 | 0x40) : (0x01 | 0x10));
                tiles[P4Key(cx + dx, cy + dy)] = new E.LogicDebugInfo {
                    structure_layer = gate.Id,
                    path_connection_layer = lane ? 1 : 0,
                    path_linkage_layer = links,
                    height_layer = height + 90, default_height_layer = height,
                    wall_gfx_layer = 1, wall_owner_layer = gate.Owner - 1,
                    logic_layer = 0x8000
                };
            }
    }

    private static void PaintP4Drawbridge(Dictionary<int, E.LogicDebugInfo> tiles, Building bridge, bool raised, bool connZero = false, int height = 8)
    {
        for (int dx = 0; dx < 5; dx++)
            for (int dy = 0; dy < 5; dy++)
                tiles[P4Key(bridge.X + dx, bridge.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = bridge.Id,
                    path_connection_layer = (raised && connZero) ? 0 : 1,
                    path_linkage_layer = (byte)(raised ? 0 : 255),
                    height_layer = height, default_height_layer = height,
                    logic_layer = raised ? (0x8000 | TeamEnclosure.DrawbridgeRaisedLogicFlag) : 0x8000
                };
    }

    private static Captain CreatePhase4Captain(string lord, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, out Phase4OrderSink sink)
    {
        sink = new Phase4OrderSink();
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
        set("assignedTowerCrew", new Dictionary<uint, uint>());
        set("mannedMounts", new HashSet<uint>());
        set("observedMounts", new HashSet<uint>());
        set("towerCrewDispatchTick", new Dictionary<uint, int>());
        set("towerCrewStartDist", new Dictionary<uint, Dictionary<uint, int>>());
        set("towerCrewFailures", new Dictionary<uint, int>());
        set("clearanceSectors", new Dictionary<int, ClearanceSector>());
        set("clearanceParty", new HashSet<uint>());
        set("wallRequests", new Dictionary<int, string>());
        set("marketRequests", new int[(int)Enums.Goods.Count]);
        set("settlementRequests", new Dictionary<int, SettlementRequest>());
        set("workforce", new WorkforceBudget());
        set("timberOutput", new WorkforceOutput());
        set("foodOutput", new WorkforceOutput());
        set("pendingTrades", new List<ReplayTrade>());
        set("readScore", new Func<E.multiplayer_stats_export>(() => default(E.multiplayer_stats_export)));
        set("peaceActive", false);
        set("mapMin", 0);
        set("mapMax", 800);
        return cap;
    }

    private static TeamEnclosure CreateP4Ring(int stage, Building keep, int l, int r, int t, int b, params TeamEnclosure.Site[] sites)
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
        if (sites != null) ring.Sites.AddRange(sites);
        return ring;
    }

    private static E.PlayStateReturnData MakePhase4Hud(int wood = 100, int stone = 100, int gold = 1500, int food = 100, int peasants = 12, int spears = 5)
    {
        E.PlayStateReturnData hud = default(E.PlayStateReturnData);
        hud.gold = gold;
        hud.total_food = food;
        hud.peasants_available_for_troops = (short)peasants;
        hud.resources[GoodWood] = wood;
        hud.resources[GoodStone] = stone;
        hud.resources[GoodSpears] = spears;
        return hud;
    }

    // =========================================================================
    // 1. DRAWBRIDGE=105 Calibrated Offsets, SetDrawbridgeRaised(1008), & Control
    // =========================================================================
    private static void CheckDrawbridgeOffsetsOrdersAndRuntimeControl()
    {
        RequireP4(TeamEnclosure.DrawbridgeStructureType == 49, "DrawbridgeStructureType must be 49 (STRUCT_DRAWBRIDGE)");
        RequireP4(TeamEnclosure.DrawbridgeWoodCost == 10, "DrawbridgeWoodCost must be 10 wood");
        RequireP4(TeamEnclosure.DrawbridgeFootprintHalf == 2, "DrawbridgeFootprintHalf must be 2 (5x5)");
        RequireP4(TeamEnclosure.DrawbridgeRaisedLogicFlag == 0x40000000, "DrawbridgeRaisedLogicFlag must be 0x40000000");
        RequireP4(DrawbridgeMapper == 105, "DrawbridgeMapper must be 105 (MAPPER_DRAWBRIDGE)");
        RequireP4(Drawbridge == 49, "Drawbridge struct type must be 49");

        // Calibrated DE 2.8.2 (b1cba4cf) exact cursor offsets: cur = gateCenter +/- (halfGate + 3)
        int bx, by;
        RequireP4(TeamEnclosure.TryComputeDrawbridgeCursor(200, 200, 144, 0, -1, out bx, out by) && bx == 200 && by == 195,
            "Small 5x5 N/S gate 144 North offset must be (0,-5)");
        RequireP4(TeamEnclosure.TryComputeDrawbridgeCursor(200, 200, 144, 0, 1, out bx, out by) && bx == 200 && by == 205,
            "Small 5x5 N/S gate 144 South offset must be (0,+5)");
        RequireP4(TeamEnclosure.TryComputeDrawbridgeCursor(200, 200, 145, -1, 0, out bx, out by) && bx == 195 && by == 200,
            "Small 5x5 E/W gate 145 West offset must be (-5,0)");
        RequireP4(TeamEnclosure.TryComputeDrawbridgeCursor(200, 200, 145, 1, 0, out bx, out by) && bx == 205 && by == 200,
            "Small 5x5 E/W gate 145 East offset must be (+5,0)");
        RequireP4(TeamEnclosure.TryComputeDrawbridgeCursor(200, 200, 146, 0, -1, out bx, out by) && bx == 200 && by == 194,
            "Large 7x7 N/S gate 146 North offset must be (0,-6)");
        RequireP4(TeamEnclosure.TryComputeDrawbridgeCursor(200, 200, 146, 0, 1, out bx, out by) && bx == 200 && by == 206,
            "Large 7x7 N/S gate 146 South offset must be (0,+6)");
        RequireP4(TeamEnclosure.TryComputeDrawbridgeCursor(200, 200, 147, -1, 0, out bx, out by) && bx == 194 && by == 200,
            "Large 7x7 E/W gate 147 West offset must be (-6,0)");
        RequireP4(TeamEnclosure.TryComputeDrawbridgeCursor(200, 200, 147, 1, 0, out bx, out by) && bx == 206 && by == 200,
            "Large 7x7 E/W gate 147 East offset must be (+6,0)");
        RequireP4(!TeamEnclosure.TryComputeDrawbridgeCursor(200, 200, 144, 1, 0, out bx, out by),
            "Mismatched axis (144 with E/W outward) must be rejected");
        RequireP4(!TeamEnclosure.TryComputeDrawbridgeCursor(200, 200, 145, 0, 1, out bx, out by),
            "Mismatched axis (145 with N/S outward) must be rejected");

        // Build Ring 2 with East and West gates + standing drawbridges and verify runtime raise/lower & passability
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(P4Key(x, y), out v) ? v : P4Open();
        };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 240, Y = 240 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 240 };
        PaintP4Building(tiles, keep, 7);

        // Ring 2 box: [200..286, 200..286]
        for (int x = 200; x <= 286; x++) { tiles[P4Key(x, 200)] = P4Wall(1); tiles[P4Key(x, 286)] = P4Wall(1); }
        for (int y = 200; y <= 286; y++) { tiles[P4Key(200, y)] = P4Wall(1); tiles[P4Key(286, y)] = P4Wall(1); }

        // East gate (145) centered at (286, 243) -> bridge cursor (291, 243) -> bridge TL (289, 241)
        var eastGate = new Building { Id = 20, Owner = 1, Type = 46, X = 284, Y = 241 };
        var eastBridge = new Building { Id = 21, Owner = 1, Type = 49, X = 289, Y = 241 };
        // West gate (145) centered at (200, 243) -> bridge cursor (195, 243) -> bridge TL (193, 241)
        var westGate = new Building { Id = 22, Owner = 1, Type = 46, X = 198, Y = 241 };
        var westBridge = new Building { Id = 23, Owner = 1, Type = 49, X = 193, Y = 241 };
        PaintP4Gate(tiles, eastGate, true, true);
        PaintP4Drawbridge(tiles, eastBridge, raised: false);
        PaintP4Gate(tiles, westGate, true, true);
        PaintP4Drawbridge(tiles, westBridge, raised: false);

        var ring2 = CreateP4Ring(2, keep, 200, 286, 200, 286,
            new TeamEnclosure.Site { Mapper = 145, X = 286, Y = 243 },
            new TeamEnclosure.Site { Mapper = 145, X = 200, Y = 243 });

        var buildings = new List<Building> { keep, enemyKeep, eastGate, eastBridge, westGate, westBridge };
        Phase4OrderSink sink;
        var cap = CreatePhase4Captain("The Copper Rider", keep, enemyKeep, read, out sink);
        cap.shared = ring2;
        cap.ringStage = 2;

        // Lowered drawbridge is passable in WorkerGatePassable, GatePassageOpen, and SurveyGroundRoutes
        var eastExit = new WorkerExit { Site = ring2.Sites[0], Gate = eastGate, UnderAttack = false, ClearOfEnemies = true };
        RequireP4(cap.WorkerGatePassable(eastExit, buildings), "Lowered Ring 2 drawbridge must be passable in WorkerGatePassable");
        RequireP4(cap.GatePassageOpen(286, 243, 145, eastGate.Id, buildings), "Lowered Ring 2 drawbridge must be passable in GatePassageOpen");
        var loweredSurvey = ring2.SurveyGroundRoutes(buildings, read);
        RequireP4(loweredSurvey.Cells.Contains(P4Key(296, 243)), "SurveyGroundRoutes must traverse lowered Ring 2 drawbridge to exterior");

        // Enemy attacks East approach while friendly troop occupies East drawbridge -> raise MUST be skipped!
        var friendlyOnBridge = new Soldier { Id = 10, Serial = 100, Owner = 1, Type = Spearman, X = 291, Y = 243 };
        var foe1 = new Soldier { Id = 11, Serial = 201, Owner = 2, Type = Swordsman, X = 300, Y = 243 };
        var foe2 = new Soldier { Id = 12, Serial = 202, Owner = 2, Type = Swordsman, X = 301, Y = 244 };
        cap.ManageFrontierGates(1000, new List<Soldier> { friendlyOnBridge, foe1, foe2 }, buildings, null);
        RequireP4(!sink.GameActions.Any(a => a[0] == 1008 && a[1] == eastBridge.Id && a[2] == 10),
            "Occupied drawbridge must NOT be raised while friendly unit stands on bridge");

        // Friendly troop moves off bridge -> East drawbridge raises via GameAction(1008, 21, 10, 0) (West spare is clear)
        friendlyOnBridge.X = 270;
        sink.Clear();
        cap.ManageFrontierGates(1100, new List<Soldier> { friendlyOnBridge, foe1, foe2 }, buildings, null);
        RequireP4(sink.GameActions.Any(a => a[0] == 1008 && a[1] == eastBridge.Id && a[2] == 10 && a[3] == 0),
            "Besieged Ring 2 drawbridge with clear spare exit must emit GameAction(1008, bridgeId, RAISE=10, 0)");

        // Even at tick +1 (conn=1, logic |= 0x40000000, linkage=0), raised drawbridge is immediately impassable!
        PaintP4Drawbridge(tiles, eastBridge, raised: true, connZero: false);
        RequireP4(!cap.WorkerGatePassable(eastExit, buildings), "Raised drawbridge (0x40000000) must be impassable in WorkerGatePassable");
        RequireP4(!cap.GatePassageOpen(286, 243, 145, eastGate.Id, buildings), "Raised drawbridge (0x40000000) must be impassable in GatePassageOpen");
        // Verify SurveyGroundRoutes blocks passage through raised East bridge when West gate is closed
        var raisedSurvey = ring2.SurveyGroundRoutes(buildings, read, new[] { westGate.Id });
        RequireP4(!raisedSurvey.Cells.Contains(P4Key(296, 243)), "SurveyGroundRoutes must NOT cross raised drawbridge (0x40000000)");

        // Enemies clear -> stays raised before 600t, lowers via GameAction(1008, 21, 11, 0) at +600t
        sink.Clear();
        cap.ManageFrontierGates(1600, new List<Soldier> { friendlyOnBridge }, buildings, null);
        RequireP4(!sink.GameActions.Any(a => a[0] == 1008 && a[2] == 11), "Drawbridge must wait 600t clear before lowering");
        cap.ManageFrontierGates(1700, new List<Soldier> { friendlyOnBridge }, buildings, null);
        RequireP4(sink.GameActions.Any(a => a[0] == 1008 && a[1] == eastBridge.Id && a[2] == 11 && a[3] == 0),
            "Cleared Ring 2 drawbridge must emit GameAction(1008, bridgeId, LOWER=11, 0) after 600t");

        // Ring 1 must NEVER attempt to manage or place drawbridges
        var ring1 = CreateP4Ring(1, keep, 200, 286, 200, 286,
            new TeamEnclosure.Site { Mapper = 145, X = 286, Y = 243 });
        cap.shared = ring1;
        cap.ringStage = 1;
        sink.Clear();
        cap.ManageFrontierDrawbridges(1800, ring1, buildings, new List<Soldier> { foe1, foe2 }, new List<Soldier> { foe1, foe2 }, null);
        RequireP4(sink.GameActions.Count == 0, "Ring 1 must never emit drawbridge raise/lower actions");
        RequireP4(cap.CollectRingDrawbridgeTargets(buildings).Count == 0, "Ring 1 must produce 0 drawbridge targets");
    }

    // =========================================================================
    // 2. Adaptive Lush-Map Protection (>= 35% Oasis) & 240-Tile Farm Reserve
    // =========================================================================
    private static void CheckAdaptiveLushMapProtectionAnd240FarmReserve()
    {
        RequireP4(TeamEnclosure.LushOasisThresholdPercent == 35, "LushOasisThresholdPercent must be 35");
        RequireP4(TeamEnclosure.LushInnerFarmReserveTarget == 240, "LushInnerFarmReserveTarget must be 240");
        RequireP4(!TeamEnclosure.IsLushOasisFraction(34, 100), "34% oasis must be dry (<35%)");
        RequireP4(TeamEnclosure.IsLushOasisFraction(35, 100), "35% oasis must be lush (>=35%)");
        RequireP4(!TeamEnclosure.IsLushOasisFraction(0, 0), "0 walkable must be dry");

        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 260 };
        var buildings = new List<Building> { keep, enemyKeep };

        // --- Case A: Dry map (< 35% oasis) ---
        var dryTiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintP4Building(dryTiles, keep, 7);
        for (int x = 315; x <= 325; x++)
            for (int y = 250; y <= 265; y++)
                dryTiles[P4Key(x, y)] = P4Open(8, oasis: true); // tiny ~0.5% oasis patch
        Func<int, int, E.LogicDebugInfo> dryRead = (x, y) => {
            E.LogicDebugInfo v;
            return dryTiles.TryGetValue(P4Key(x, y), out v) ? v : P4Open(8, oasis: false);
        };
        var dryR1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemyKeep, buildings, dryRead, 800);
        RequireP4(dryR1 != null && !dryR1.IsLushMap && dryR1.InnerFarmReserve.Count == 0,
            "Dry map (<35% oasis) must set IsLushMap=false and InnerFarmReserve=0");
        var dryR2 = TeamEnclosure.PlanRing2(new List<Building> { keep }, enemyKeep, buildings, dryRead, dryR1, null, 800);
        RequireP4(dryR2 != null && !dryR2.IsLushMap && dryR2.InnerFarmReserve.Count == 0,
            "Dry map Ring 2 must keep IsLushMap=false and InnerFarmReserve=0");

        Phase4OrderSink drySink;
        var dryCap = CreatePhase4Captain("The Copper Rider", keep, enemyKeep, dryRead, out drySink);
        dryCap.previousPerimeters.Add(dryR1);
        dryCap.shared = dryR2;
        dryCap.ringStage = 2;
        RequireP4(!dryCap.IsFrontierLushMap(dryRead, buildings), "Dry captain must report IsFrontierLushMap=false");
        RequireP4(!dryCap.IsOasisTileAllowedForDefense(320, 255, dryRead(320, 255), dryRead, buildings),
            "Dry map must forbid oasis tile for defense/moat");
        RequireP4(!dryCap.SafeMoatCell(320, 255, buildings, new List<Site>()),
            "Dry map SafeMoatCell must reject rare oasis grass tile");

        // --- Case B: Lush map (>= 35% oasis + iron/stone minerals) ---
        var lushTiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintP4Building(lushTiles, keep, 7);
        var mineralKeys = new HashSet<int>();
        for (int dx = 0; dx < 4; dx++)
            for (int dy = 0; dy < 4; dy++)
            {
                int ix = 295 + dx, iy = 230 + dy;
                var ironTile = P4Open(8, oasis: true);
                ironTile.town_iron = 1;
                lushTiles[P4Key(ix, iy)] = ironTile;
                mineralKeys.Add(P4Key(ix, iy));

                int sx = 225 + dx, sy = 290 + dy;
                var stoneTile = P4Open(8, oasis: true);
                stoneTile.town_stone_value = 1;
                lushTiles[P4Key(sx, sy)] = stoneTile;
                mineralKeys.Add(P4Key(sx, sy));
            }
        Func<int, int, E.LogicDebugInfo> lushRead = (x, y) => {
            E.LogicDebugInfo v;
            if (lushTiles.TryGetValue(P4Key(x, y), out v)) return v;
            // ~65% oasis coverage across map (>= 35% threshold)
            bool oasis = ((x + y) % 3 != 0);
            return P4Open(8, oasis: oasis);
        };

        var lushR1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemyKeep, buildings, lushRead, 800);
        RequireP4(lushR1 != null && lushR1.IsLushMap, "Lush map (>=35% oasis) Ring 1 must set IsLushMap=true");
        RequireP4(lushR1.InnerFarmReserve.Count == 240, "Lush map Ring 1 must reserve 240 fertile farm tiles, got " + lushR1.InnerFarmReserve.Count);

        var lushR2 = TeamEnclosure.PlanRing2(new List<Building> { keep }, enemyKeep, buildings, lushRead, lushR1, null, 800);
        RequireP4(lushR2 != null && lushR2.IsLushMap, "Lush map Ring 2 must set IsLushMap=true");
        RequireP4(lushR2.InnerFarmReserve.Count == 240, "Lush map Ring 2 must reserve 240 fertile farm tiles, got " + lushR2.InnerFarmReserve.Count);

        var lushR3 = TeamEnclosure.PlanRing3(new List<Building> { keep }, enemyKeep, buildings, lushRead, lushR1, lushR2, null, 800);
        RequireP4(lushR3 != null && lushR3.IsLushMap, "Lush map Ring 3 must set IsLushMap=true");
        RequireP4(lushR3.InnerFarmReserve.Count == 240, "Lush map Ring 3 must reserve 240 fertile farm tiles, got " + lushR3.InnerFarmReserve.Count);

        // Verify strict disjointness of each stage's 240 reserved farm tiles from all rings known at that stage
        // (so R1 is disjoint from R1; R2 is disjoint from R1+R2; R3 is disjoint from R1+R2+R3)!
        var allRings = new[] { lushR1, lushR2, lushR3 };
        for (int ri = 0; ri < allRings.Length; ri++)
        {
            var ring = allRings[ri];
            foreach (int fk in ring.InnerFarmReserve)
            {
                int fx = fk / GameWorld.NativeWidth, fy = fk % GameWorld.NativeWidth;
                var ft = lushRead(fx, fy);
                RequireP4(ft.town_oasis > 0, "Every reserved farm tile must be oasis grass");
                RequireP4(!mineralKeys.Contains(fk) && ft.town_iron == 0 && ft.town_stone_value == 0,
                    "Reserved farm tile must NOT overlap minerals");
                for (int ci = 0; ci <= ri; ci++)
                {
                    var checkRing = allRings[ci];
                    if (checkRing.Ring1Info != null)
                        RequireP4(!checkRing.Ring1Info.CorePadTiles.Contains(fk) && !checkRing.Ring1Info.Stockpile2Tiles.Contains(fk) &&
                            !checkRing.Ring1Info.GateApronTiles.Contains(fk) && !checkRing.Ring1Info.StairAisleTiles.Contains(fk),
                            "Reserved farm tile (stage " + (ri + 1) + ") overlaps Ring 1 pad/apron/stair");
                    if (checkRing.Ring2Info != null)
                        RequireP4(!checkRing.Ring2Info.ManufacturingPadTiles.Contains(fk) && !checkRing.Ring2Info.DryCorridorTiles.Contains(fk) &&
                            !checkRing.Ring2Info.GateApronTiles.Contains(fk) && !checkRing.Ring2Info.StairAisleTiles.Contains(fk),
                            "Reserved farm tile (stage " + (ri + 1) + ") overlaps Ring 2 pad/lane/apron/stair");
                    if (checkRing.Ring3Info != null)
                        RequireP4(!checkRing.Ring3Info.OverflowPadTiles.Contains(fk) && !checkRing.Ring3Info.DryCorridorTiles.Contains(fk) &&
                            !checkRing.Ring3Info.GateApronTiles.Contains(fk) && !checkRing.Ring3Info.StairAisleTiles.Contains(fk),
                            "Reserved farm tile (stage " + (ri + 1) + ") overlaps Ring 3 pad/lane/apron/stair");
                    if (checkRing.BeltInfo != null)
                        RequireP4(!checkRing.BeltInfo.MasonryTiles.Contains(fk) && !checkRing.BeltInfo.FlushMoatTiles.Contains(fk) &&
                            !checkRing.BeltInfo.FlushMoatCenters.Contains(fk),
                            "Reserved farm tile (stage " + (ri + 1) + ") overlaps belt masonry or flush moat");
                }
            }
        }

        // Verify Lush Captain allows grass masonry & moats outside the 240 farm reserve,
        // while rejecting every reserved farm tile, standing farm, and mineral!
        Phase4OrderSink lushSink;
        var lushCap = CreatePhase4Captain("The Copper Rider", keep, enemyKeep, lushRead, out lushSink);
        lushCap.previousPerimeters.Add(lushR1);
        lushCap.previousPerimeters.Add(lushR2);
        lushCap.shared = lushR3;
        lushCap.ringStage = 3;
        RequireP4(lushCap.IsFrontierLushMap(lushRead, buildings), "Lush captain must report IsFrontierLushMap=true");

        int reservedSample = lushR3.InnerFarmReserve.First();
        int rfx = reservedSample / GameWorld.NativeWidth, rfy = reservedSample % GameWorld.NativeWidth;
        RequireP4(!lushCap.IsOasisTileAllowedForDefense(rfx, rfy, lushRead(rfx, rfy), lushRead, buildings),
            "Lush map must protect every tile in the 240 InnerFarmReserve");
        RequireP4(!lushCap.SafeMoatCell(rfx, rfy, buildings, new List<Site>()),
            "SafeMoatCell must reject every tile in the 240 InnerFarmReserve");
        RequireP4(!lushCap.IsValidHovelTile(rfx, rfy, buildings, new TeamEnclosure.CapacitySite[0], new HashSet<int>()),
            "IsValidHovelTile must reject reserved fertile farm tiles");

        // Find an unreserved lush oasis tile outside Ring 3 flush/exterior and verify moats/defense ARE allowed on it!
        int freeOasisX = -1, freeOasisY = -1;
        for (int x = 345; x <= 380 && freeOasisX < 0; x++)
            for (int y = 240; y <= 280 && freeOasisX < 0; y++)
            {
                var t = lushRead(x, y);
                if (t.town_oasis > 0 && !lushR3.IsInnerFarmReserved(x, y) &&
                    !lushR3.ContainsInterior(x, y, 0) && !lushR3.Reserved(x, y) &&
                    lushCap.SafeMoatCell(x, y, buildings, new List<Site>()))
                { freeOasisX = x; freeOasisY = y; }
            }
        RequireP4(freeOasisX >= 0, "Lush map must allow grass moat/defense tiles outside the 240 reserved farm tiles");

        // Standing wheat farm footprint must always be blocked even outside reserve
        var standingFarm = new Building { Id = 55, Owner = 1, Type = WheatFarm, X = freeOasisX - 1, Y = freeOasisY - 1 };
        var buildingsWithFarm = new List<Building>(buildings) { standingFarm };
        RequireP4(!lushCap.IsOasisTileAllowedForDefense(freeOasisX, freeOasisY, lushRead(freeOasisX, freeOasisY), lushRead, buildingsWithFarm),
            "Standing farm footprint must be rejected even on lush maps");

        // Minerals must always be rejected even on lush maps
        RequireP4(!lushCap.SafeMoatCell(296, 231, buildings, new List<Site>()), "Iron deposit must be rejected on lush map");
        RequireP4(!lushCap.SafeMoatCell(226, 291, buildings, new List<Site>()), "Stone deposit must be rejected on lush map");

        // Verify Export() / Import() v4 round-trips IsLushMap and all 240 InnerFarmReserve tiles bit-for-bit
        string exportedLush = lushR3.Export();
        var importedLush = TeamEnclosure.Import(exportedLush, new List<Building> { keep });
        RequireP4(importedLush != null && importedLush.IsLushMap, "Export/Import must preserve IsLushMap=true");
        RequireP4(importedLush.InnerFarmReserve.Count == 240 && importedLush.InnerFarmReserve.SetEquals(lushR3.InnerFarmReserve),
            "Export/Import must preserve exact 240 InnerFarmReserve tiles");

        string exportedDry = dryR2.Export();
        var importedDry = TeamEnclosure.Import(exportedDry, new List<Building> { keep });
        RequireP4(importedDry != null && !importedDry.IsLushMap && importedDry.InnerFarmReserve.Count == 0,
            "Dry plan Export/Import must preserve IsLushMap=false and 0 farm reserve");

        // Verify Allied Union R2 + R3 also detect Lush >=35% and reserve 240 fertile farm tiles disjoint from divider/corridor/moats
        var keepB = new Building { Id = 3, Owner = 3, Type = 41, X = 260, Y = 310 }; // dist 50 <= 72
        PaintP4Building(lushTiles, keepB, 7);
        var unionBuildings = new List<Building> { keep, keepB, enemyKeep };
        var lushR1B = TeamEnclosure.PlanRing1(new List<Building> { keepB }, enemyKeep, unionBuildings, lushRead, 800);
        var unionR2 = TeamEnclosure.PlanAlliedUnionRing2(new List<Building> { keep, keepB }, enemyKeep, unionBuildings,
            lushRead, new[] { lushR1, lushR1B }, null, 800);
        RequireP4(unionR2 != null && unionR2.IsLushMap && unionR2.InnerFarmReserve.Count == 240,
            "Allied Union Ring 2 on lush map must set IsLushMap=true and reserve 240 fertile farm tiles");
        var unionR3 = TeamEnclosure.PlanAlliedUnionRing3(new List<Building> { keep, keepB }, enemyKeep, unionBuildings,
            lushRead, new[] { lushR1, lushR1B }, unionR2, null, 800);
        RequireP4(unionR3 != null && unionR3.IsLushMap && unionR3.InnerFarmReserve.Count == 240,
            "Allied Union Ring 3 on lush map must set IsLushMap=true and reserve 240 fertile farm tiles");
        foreach (int fk in unionR3.InnerFarmReserve)
        {
            RequireP4(unionR3.UnionInfo == null || (!unionR3.UnionInfo.DividerWallTiles.Contains(fk) &&
                !unionR3.UnionInfo.DividerExclusionTiles.Contains(fk) && !unionR3.UnionInfo.InterKeepCorridorTiles.Contains(fk)),
                "Allied Union lush farm reserve must NOT overlap divider or inter-keep corridor");
            RequireP4(unionR3.BeltInfo == null || (!unionR3.BeltInfo.MasonryTiles.Contains(fk) && !unionR3.BeltInfo.FlushMoatTiles.Contains(fk)),
                "Allied Union lush farm reserve must NOT overlap belt masonry or flush moat");
        }
    }

    // =========================================================================
    // 3. Atomic 9/9 3x3 Moat, dh>=130 Plateau Skip, Zero-Gap Flush, &
    //    Segmented Projecting-Tower Frontage (a88e69d8 Regression)
    // =========================================================================
    private static void CheckAtomic3x3FlushMoatPlateauSkipAndProjectingTowerFrontage()
    {
        // --- Part A: BeltInfo.ExcludeFlushMoatTiles whole-3x3 atomicity ---
        var dummyKeep = new Building { Id = 1, Owner = 1, Type = 41, X = 236, Y = 236 };
        var atomicRing = CreateP4Ring(2, dummyKeep, 220, 290, 220, 290);
        var belt = new TeamEnclosure.WallBeltInfo();
        typeof(TeamEnclosure).GetProperty("BeltInfo").SetValue(atomicRing, belt, null);
        int c1 = P4Key(300, 300), c2 = P4Key(303, 300);
        belt.FlushMoatCenters.Add(c1);
        belt.FlushMoatCenters.Add(c2);
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            {
                belt.FlushMoatTiles.Add(P4Key(300 + dx, 300 + dy));
                belt.FlushMoatTiles.Add(P4Key(303 + dx, 300 + dy));
            }
        // Excluding just ONE corner tile of c1 must atomically drop ALL 9 tiles of c1 while keeping c2 intact!
        atomicRing.ExcludeFlushMoatTiles(new HashSet<int> { P4Key(299, 299) });
        RequireP4(!belt.FlushMoatCenters.Contains(c1) && belt.FlushMoatCenters.Contains(c2),
            "ExcludeFlushMoatTiles must drop whole 3x3 center c1 atomically and preserve c2");
        RequireP4(belt.FlushMoatTiles.Count == 9 && !belt.FlushMoatTiles.Contains(P4Key(300, 300)),
            "ExcludeFlushMoatTiles must remove all 9 tiles of dropped patch c1, leaving only c2's 9 tiles");

        // --- Part B: Atomic 9/9 SafeMoatPatch, dh>=130 skip, and per-site refusal isolation ---
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(P4Key(x, y), out v) ? v : P4Open(8);
        };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 236, Y = 236 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 236, Y = 80 }; // Enemy to North
        PaintP4Building(tiles, keep, 7);

        // Tight Ring 1 fortress [220..260, 220..260] with +2 projecting Lookout (110) and Square (113) towers
        // breaking the North wall into short segments + exterior Woodcutter nearby (reproducing a88e69d8!)
        for (int x = 220; x <= 260; x++) { tiles[P4Key(x, 220)] = P4Wall(1); tiles[P4Key(x, 260)] = P4Wall(1); }
        for (int y = 220; y <= 260; y++) { tiles[P4Key(220, y)] = P4Wall(1); tiles[P4Key(260, y)] = P4Wall(1); }
        // South gate so dry access from keep to exterior is open
        var southGate = new Building { Id = 10, Owner = 1, Type = 46, X = 238, Y = 258 };
        PaintP4Gate(tiles, southGate, ew: false, open: true);
        // Projecting Lookout Tower (3x3, +2 northward to y=218..220) at x=230..232
        var lookout = new Building { Id = 11, Owner = 1, Type = LookoutTower, X = 230, Y = 218 };
        PaintP4Tower(tiles, lookout);
        // Projecting Square Tower (6x6, +2 northward to y=218..223) at x=244..249
        var squareTower = new Building { Id = 12, Owner = 1, Type = SquareTower, X = 244, Y = 218 };
        PaintP4Tower(tiles, squareTower);
        // Interior granary and exterior woodcutter nearby (which previously tripped old MoatLane / non-continuous rejection)
        var granary = new Building { Id = 13, Owner = 1, Type = Granary, X = 226, Y = 228 };
        var woodcutter = new Building { Id = 14, Owner = 1, Type = Woodcutter, X = 212, Y = 212 };
        PaintP4Building(tiles, granary, 4);
        PaintP4Building(tiles, woodcutter, 3);

        var ring1 = CreateP4Ring(1, keep, 220, 260, 220, 260,
            new TeamEnclosure.Site { Mapper = 144, X = 240, Y = 260 },
            new TeamEnclosure.Site { Mapper = 110, X = 231, Y = 219 },
            new TeamEnclosure.Site { Mapper = 113, X = 247, Y = 221 });

        var buildings = new List<Building> { keep, enemyKeep, southGate, lookout, squareTower, granary, woodcutter };
        Phase4OrderSink sink;
        var cap = CreatePhase4Captain("The Copper Rider", keep, enemyKeep, read, out sink);
        cap.shared = ring1;
        cap.ringStage = 1;

        // Verify 0-tile flush patch at (238, 218) directly abuts North wall y=220 (brush y=217..219, 0 gap!)
        RequireP4(cap.SafeMoatPatch(238, 218, buildings, new List<Site>()),
            "Clean 0-tile flush 3x3 patch (238,218) abutting North wall y=220 must be valid");
        // Verify dh = 80 (< 130) is accepted
        tiles[P4Key(239, 217)] = P4Open(80);
        RequireP4(cap.SafeMoatPatch(238, 218, buildings, new List<Site>()),
            "Elevation dh=80 (<130) must be accepted by SafeMoatPatch");
        // Verify single corner tile at dh = 130 rejects entire 3x3 atomically (9/9 or nothing!)
        tiles[P4Key(239, 217)] = P4Open(130);
        RequireP4(!cap.SafeMoatPatch(238, 218, buildings, new List<Site>()),
            "Single corner tile with plateau dh>=130 must reject entire 3x3 patch atomically");
        // Verify single corner tile with iron rejects entire 3x3 atomically
        var ironTile = P4Open(8); ironTile.town_iron = 1;
        tiles[P4Key(239, 217)] = ironTile;
        RequireP4(!cap.SafeMoatPatch(238, 218, buildings, new List<Site>()),
            "Single corner tile with iron must reject entire 3x3 patch atomically");
        // Restore open ground
        tiles.Remove(P4Key(239, 217));

        // Verify a88e69d8 regression fix: SurveyFrontierMoat finds >= 3 flush 3x3 patches on segmented
        // projecting-tower frontage instead of rejecting with "no useful continuous frontage"!
        cap.SurveyFrontierMoat(2000, buildings, extend: true);
        RequireP4(cap.frontierMoat.Count >= 3,
            "Segmented frontage with +2 projecting Lookout & Square towers must survey >=3 flush 3x3 patches, got " + cap.frontierMoat.Count);
        foreach (var patch in cap.frontierMoat)
        {
            RequireP4(patch.OutY == -1, "Enemy-facing North frontage must be chosen first (OutY=-1), got Out=(" + patch.OutX + "," + patch.OutY + ")");
            // Verify 0-tile gap flush right against wall y=220 (patch.Y=218) or projecting tower face y=218 (patch.Y=216)!
            RequireP4(patch.Y == 218 || patch.Y == 216,
                "Flush patch must sit at 0-tile gap against wall (y=218) or +2 projecting tower (y=216), got y=" + patch.Y);
            // Verify 0 overlap with walls, towers, or buildings
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                {
                    var t = read(patch.X + dx, patch.Y + dy);
                    RequireP4(t.structure_layer == 0 && !TeamEnclosure.Wall(t),
                        "Flush moat 3x3 brush must have 0 overlap with masonry/towers");
                }
        }
        // Verify +2 projecting tower wrap join helper works for exact |dx|=3, |dy|=2 step
        RequireP4(MoatPatchesJoin(235, 218, 232, 216), "MoatPatchesJoin must connect wall flush (y=218) to +2 projecting tower flush (y=216)");

        // Verify per-site native refusal isolation: failing one patch cools down ONLY that patch, not its neighbor!
        var orderedPatches = cap.frontierMoat.OrderByDescending(cap.MoatCellPriority).ThenBy(p => p.X).ThenBy(p => p.Y).ToList();
        var firstPatch = orderedPatches[0];
        var secondPatch = orderedPatches[1];
        firstPatch.MarkAttempts = 1; // simulate previous mark that engine refused (PlannedMoatFlag == 0, wet == 0)
        var hud = MakePhase4Hud();
        var spearman = new Soldier { Id = 30, Serial = 300, Owner = 1, Type = Spearman, X = 238, Y = 250 };
        var troops = new List<Soldier> { spearman };
        for (uint g = 1; g <= 12; g++) cap.frontierHomeGuard.Add(1000 + g);
        bool refusedStep = cap.RunFrontierMoat(2500, &hud, troops, buildings);
        RequireP4(!refusedStep && firstPatch.MarkAttempts >= 4, "Refused patch must be retired and cooled down");
        RequireP4(cap.moatRejectedUntil.ContainsKey(P4Key(firstPatch.X, firstPatch.Y)), "Refused patch center must be in moatRejectedUntil");
        RequireP4(!cap.moatRejectedUntil.ContainsKey(P4Key(secondPatch.X, secondPatch.Y)), "Neighbor patch must NOT be poisoned by sibling refusal");
        // Next tick picks the valid neighbor patch and begins MAPPER_MOAT!
        sink.Clear();
        bool nextMarked = cap.RunFrontierMoat(2600, &hud, troops, buildings);
        RequireP4(nextMarked && cap.markingMoat != null && cap.markingMoat != firstPatch,
            "Valid neighbor patch must still be marked cleanly after sibling native refusal");
        RequireP4(sink.StartedMappers.Contains((int)Enums.eMappers.MAPPER_MOAT),
            "Marking neighbor patch must start MAPPER_MOAT");
    }

    // =========================================================================
    // 4. 3-Ring Priority (R3 Front -> Flanks -> R2 -> R1), Dry R1 Crossings,
    //    DRAWBRIDGE=105 Pre-Dig Sequencing, & 0 Self-Trapping Across 3 Rings
    // =========================================================================
    private static void CheckThreeRingPriorityDryRing1AndPreDigDrawbridgeSequencing()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(P4Key(x, y), out v) ? v : P4Open(8);
        };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 580, Y = 260 }; // Enemy due East (+X)
        PaintP4Building(tiles, keep, 7);

        // Ring 1 [240..286, 240..286] (dry East gate 145 at (286,263))
        for (int x = 240; x <= 286; x++) { tiles[P4Key(x, 240)] = P4Wall(1); tiles[P4Key(x, 286)] = P4Wall(1); }
        for (int y = 240; y <= 286; y++) { tiles[P4Key(240, y)] = P4Wall(1); tiles[P4Key(286, y)] = P4Wall(1); }
        var r1GateE = new Building { Id = 101, Owner = 1, Type = 46, X = 284, Y = 261 };
        PaintP4Gate(tiles, r1GateE, ew: true, open: true);

        // Ring 2 [220..306, 220..306] (East gate 145 at (306,263), North gate 144 at (263,220))
        for (int x = 220; x <= 306; x++) { tiles[P4Key(x, 220)] = P4Wall(1); tiles[P4Key(x, 306)] = P4Wall(1); }
        for (int y = 220; y <= 306; y++) { tiles[P4Key(220, y)] = P4Wall(1); tiles[P4Key(306, y)] = P4Wall(1); }
        var r2GateE = new Building { Id = 201, Owner = 1, Type = 46, X = 304, Y = 261 };
        PaintP4Gate(tiles, r2GateE, ew: true, open: true);

        // Ring 3 [196..330, 196..330] (East gate 145 at (330,263), North flank gate 144 at (263,196))
        for (int x = 196; x <= 330; x++) { tiles[P4Key(x, 196)] = P4Wall(1); tiles[P4Key(x, 330)] = P4Wall(1); }
        for (int y = 196; y <= 330; y++) { tiles[P4Key(196, y)] = P4Wall(1); tiles[P4Key(330, y)] = P4Wall(1); }
        var r3GateE = new Building { Id = 301, Owner = 1, Type = 46, X = 328, Y = 261 };
        var r3GateN = new Building { Id = 302, Owner = 1, Type = 46, X = 261, Y = 194 };
        PaintP4Gate(tiles, r3GateE, ew: true, open: true);
        PaintP4Gate(tiles, r3GateN, ew: false, open: true);

        // Exterior workplace outside Ring 3 (connected via open gates & drawbridges)
        var extQuarry = new Building { Id = 401, Owner = 1, Type = Quarry, X = 355, Y = 260 };
        PaintP4Building(tiles, extQuarry, 6);

        var ring1 = CreateP4Ring(1, keep, 240, 286, 240, 286,
            new TeamEnclosure.Site { Mapper = 145, X = 286, Y = 263 });

        var ring2 = CreateP4Ring(2, keep, 220, 306, 220, 306,
            new TeamEnclosure.Site { Mapper = 145, X = 306, Y = 263 });

        var ring3 = CreateP4Ring(3, keep, 196, 330, 196, 330,
            new TeamEnclosure.Site { Mapper = 145, X = 330, Y = 263 },
            new TeamEnclosure.Site { Mapper = 144, X = 263, Y = 196 });

        var buildings = new List<Building> { keep, enemyKeep, r1GateE, r2GateE, r3GateE, r3GateN, extQuarry };
        Phase4OrderSink sink;
        var cap = CreatePhase4Captain("The Copper Rider", keep, enemyKeep, read, out sink);
        cap.previousPerimeters.Add(ring1);
        cap.previousPerimeters.Add(ring2);
        cap.shared = ring3;
        cap.ringStage = 3;
        for (uint g = 1; g <= 12; g++) cap.frontierHomeGuard.Add(2000 + g);
        var digger = new Soldier { Id = 40, Serial = 400, Owner = 1, Type = Spearman, X = 270, Y = 263 };
        var troops = new List<Soldier> { digger };

        // 1. CollectRingDrawbridgeTargets: 0 targets on Ring 1 (dry crossings!), exact calibrated cursors on R2 & R3!
        var targets = cap.CollectRingDrawbridgeTargets(buildings);
        RequireP4(targets.All(t => t.RingTier >= 2), "Ring 1 must NEVER receive drawbridge targets (dry crossings only)");
        RequireP4(targets.Count == 3, "Expected 3 drawbridge targets (2 on R3, 1 on R2), got " + targets.Count);
        RequireP4(targets[0].RingTier == 3 && targets[0].BridgeX == 335 && targets[0].BridgeY == 263,
            "First drawbridge target must be enemy-facing Ring 3 East gate at calibrated (335,263), got (" + targets[0].BridgeX + "," + targets[0].BridgeY + ")");
        RequireP4(targets.Any(t => t.RingTier == 3 && t.BridgeX == 263 && t.BridgeY == 191),
            "Ring 3 North gate drawbridge target must be at calibrated (263,191)");
        RequireP4(targets.Any(t => t.RingTier == 2 && t.BridgeX == 311 && t.BridgeY == 263),
            "Ring 2 East gate drawbridge target must be at calibrated (311,263)");

        // 2. Ring 1 gate crossing stays strictly dry
        RequireP4(!cap.SafeMoatPatch(288, 263, buildings, new List<Site>()),
            "Ring 1 gate crossing must remain dry (SafeMoatPatch=false)");

        // 3. Pre-dig DRAWBRIDGE=105 sequencing: RunFrontierMoat with 10 wood (0 stone, 0 gold ok for bridge) places DRAWBRIDGE=105 FIRST!
        var bridgeHud = MakePhase4Hud(wood: 10, stone: 0, gold: 400);
        bool placedBridge = cap.RunFrontierMoat(1000, &bridgeHud, troops, buildings);
        RequireP4(placedBridge, "RunFrontierMoat must place pending Ring 3 DRAWBRIDGE=105 before digging moats");
        RequireP4(sink.MapActions.Any(a => a[0] == DrawbridgeMapper && a[1] == 335 && a[2] == 263),
            "Pre-dig placement must place MAPPER_DRAWBRIDGE (105) at exact calibrated (335,263)");
        RequireP4(!sink.StartedMappers.Contains((int)Enums.eMappers.MAPPER_MOAT),
            "Must NOT start MAPPER_MOAT while pre-dig drawbridge placement runs");
        // Verify adjacent moat near pending drawbridge (332, 267) is held back until bridge stands
        RequireP4(MoatBlockedByPendingDrawbridge(332, 267, targets),
            "Adjacent moat near pending Ring 3 East drawbridge must be held until drawbridge stands");

        // 4. Now place all 3 standing Ring 2/3 drawbridges at calibrated offsets (TL = cursor - 2)
        var r3BridgeE = new Building { Id = 311, Owner = 1, Type = 49, X = 333, Y = 261 };
        var r3BridgeN = new Building { Id = 312, Owner = 1, Type = 49, X = 261, Y = 189 };
        var r2BridgeE = new Building { Id = 211, Owner = 1, Type = 49, X = 309, Y = 261 };
        PaintP4Drawbridge(tiles, r3BridgeE, raised: false);
        PaintP4Drawbridge(tiles, r3BridgeN, raised: false);
        PaintP4Drawbridge(tiles, r2BridgeE, raised: false);
        buildings.Add(r3BridgeE);
        buildings.Add(r3BridgeN);
        buildings.Add(r2BridgeE);

        // Verify 0/25 overlap on standing drawbridge footprint AND dry landing ahead of bridge,
        // while flush moat directly flanking the bridge (332, 267 -> brush x=331..333, y=266..268, lat=3..5, 0 gap to bridge y=265!) IS allowed!
        RequireP4(!cap.SafeMoatCell(335, 263, buildings, new List<Site>()), "Standing 5x5 drawbridge footprint must forbid moat (0/25)");
        RequireP4(!cap.SafeMoatCell(339, 263, buildings, new List<Site>()), "Outer dry landing directly past lowered drawbridge must forbid moat");
        RequireP4(cap.SafeMoatPatch(332, 267, buildings, new List<Site>()),
            "Flush 3x3 moat at (332,267) flanking standing Ring 3 East drawbridge (0 gap to bridge edge y=265, 0/25 overlap) must be valid");

        // 5. Verify strict dig priority: Ring 3 Enemy-Facing > Ring 3 Flank > Ring 3 Rear > Ring 2 Enemy-Facing > Ring 1 Enemy-Facing
        int prioR3Front = cap.MoatCellPriority(new MoatCell { X = 332, Y = 250, RingTier = 3, OutX = 1, OutY = 0 });
        int prioR3Flank = cap.MoatCellPriority(new MoatCell { X = 280, Y = 194, RingTier = 3, OutX = 0, OutY = -1 });
        int prioR3Rear  = cap.MoatCellPriority(new MoatCell { X = 194, Y = 260, RingTier = 3, OutX = -1, OutY = 0 });
        int prioR2Front = cap.MoatCellPriority(new MoatCell { X = 308, Y = 250, RingTier = 2, OutX = 1, OutY = 0 });
        int prioR1Front = cap.MoatCellPriority(new MoatCell { X = 288, Y = 250, RingTier = 1, OutX = 1, OutY = 0 });
        RequireP4(prioR3Front > prioR3Flank && prioR3Flank > prioR3Rear && prioR3Rear > prioR2Front && prioR2Front > prioR1Front,
            "Priority must satisfy R3 Front > R3 Flank > R3 Rear > R2 Front > R1 Front");

        // Even if an inner Ring 1 patch was already queued earlier, surveying with Ring 3 available MUST preempt with Ring 3!
        cap.frontierMoat.Add(new MoatCell { X = 288, Y = 248, RingTier = 1, OutX = 1, OutY = 0 });
        cap.nextMoatSurvey = 0;
        cap.SurveyFrontierMoat(2000, buildings, extend: true);
        RequireP4(cap.frontierMoat.Any(m => m.RingTier == 3 && m.OutX == 1),
            "SurveyFrontierMoat must add outer enemy-facing Ring 3 frontage even when Ring 1 has a pending patch");

        // RunFrontierMoat must target the Ring 3 East patch (NOT the Ring 1 patch)!
        sink.Clear();
        bool markedR3 = cap.RunFrontierMoat(2100, &bridgeHud, troops, buildings);
        RequireP4(markedR3 && cap.markingMoat != null && cap.markingMoat.RingTier == 3 && cap.markingMoat.OutX == 1,
            "RunFrontierMoat must dig enemy-facing Ring 3 frontage before Ring 2/Ring 1");

        // 6. Verify 0 self-trapping across all 3 rings: MoatDryAccess succeeds for valid outer moat
        //    and REJECTS a proposed moat that would block the sole remaining exit from keep/workplace!
        var beforeDry = cap.MoatDryGround(buildings, Enumerable.Empty<MoatFrontage>());
        RequireP4(MoatReaches(beforeDry, extQuarry), "Baseline 3-ring dry ground must reach exterior quarry via R1/R2/R3 gates + lowered drawbridges");
        var validChain = new List<MoatFrontage> {
            new MoatFrontage { X = 332, Y = 248, AlongX = 0, AlongY = 1, OutX = 1, OutY = 0, RingTier = 3 }
        };
        RequireP4(cap.MoatDryAccess(validChain, buildings, beforeDry),
            "Valid Ring 3 flush moat must pass MoatDryAccess across all 3 rings");

        // Block off Ring 3 North gate and propose a moat directly sealing the sole remaining Ring 3 East landing (339,263):
        // MoatDryAccess MUST reject this self-trapping moat!
        PaintP4Gate(tiles, r3GateN, ew: false, open: false);
        // Connect walls along y=260..261 and y=265..266 from Ring 3 wall (x=331) out past the drawbridge (x=342),
        // leaving ONLY the 3-tile corridor y=262..264 so a 3x3 moat at (339,263) completely severs access to extQuarry!
        for (int x = 331; x <= 342; x++)
        {
            tiles[P4Key(x, 260)] = P4Wall(1);
            tiles[P4Key(x, 266)] = P4Wall(1);
            if (x >= 338) { tiles[P4Key(x, 261)] = P4Wall(1); tiles[P4Key(x, 265)] = P4Wall(1); }
        }
        var beforeSingleExit = cap.MoatDryGround(buildings, Enumerable.Empty<MoatFrontage>());
        RequireP4(MoatReaches(beforeSingleExit, extQuarry), "Narrow dry corridor must still reach exterior quarry before moat");
        var trappingChain = new List<MoatFrontage> {
            new MoatFrontage { X = 339, Y = 263, AlongX = 0, AlongY = 1, OutX = 1, OutY = 0, RingTier = 3 }
        };
        RequireP4(!cap.MoatDryAccess(trappingChain, buildings, beforeSingleExit),
            "MoatDryAccess MUST reject any moat that severs access to an exterior workplace (0 self-trapping)");
    }

    // =========================================================================
    // 5. Digger Sourcing Guardrails (FrontierMoat:299-318,350-356) &
    //    Phase 1 Contested-Zone Clearance FSM (Moat 36->44, 52->60 Siege)
    // =========================================================================
    private static void CheckDiggerSourcingGuardrailsAndClearanceFsm()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(P4Key(x, y), out v) ? v : P4Open(8);
        };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 250, Y = 250 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 250 };
        PaintP4Building(tiles, keep, 7);
        for (int y = 230; y <= 270; y++) tiles[P4Key(274, y)] = P4Wall(1);
        // Mark (276, 250) as already planned moat so RunFrontierMoat issues digger Order directly
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            {
                var pt = P4Open(8);
                pt.logic_layer |= PlannedMoatFlag;
                tiles[P4Key(276 + dx, 250 + dy)] = pt;
            }

        var buildings = new List<Building> { keep, enemyKeep };
        Phase4OrderSink sink;
        var cap = CreatePhase4Captain("The Copper Rider", keep, enemyKeep, read, out sink);
        cap.nextMoatSurvey = 20000;
        cap.frontierMoat.Add(new MoatCell { X = 276, Y = 250, RingTier = 1, OutX = 1, OutY = 0 });
        for (uint g = 1; g <= 12; g++) cap.frontierHomeGuard.Add(9000 + g);
        var hud = MakePhase4Hud(wood: 50, stone: 50, gold: 1000, food: 80, peasants: 6, spears: 4);

        // --- Part A: RecruitFrontierMoat guardrails (FrontierMoat:299-318) ---
        cap.counts[EngineersGuild] = 1;
        cap.counts[StoneBarracks] = 1;
        cap.counts[Armoury] = 1;
        cap.frontierRoster[MountedBallista] = 1;
        cap.frontierRoster[Mangonel] = 1; // crewReserve = 4 engineers
        cap.frontierRoster[Engineer] = 4; // 0 spare engineers!
        cap.frontierRoster[Spearman] = 0;

        // 0 recruits during peaceActive
        cap.peaceActive = true;
        RequireP4(!cap.RecruitFrontierMoat(1000, &hud), "RecruitFrontierMoat must never recruit during peaceActive");
        cap.peaceActive = false;

        // With 4 engineers == crewReserve (0 spare) and EngineersGuild standing -> recruits Engineer!
        sink.Clear();
        RequireP4(cap.RecruitFrontierMoat(1000, &hud), "RecruitFrontierMoat should recruit spare engineer when all engineers are reserved for mounts");
        RequireP4(sink.GameActions.Any(a => a[0] == (int)Enums.GameActionCommand.MakeTroop && a[2] == (int)Enums.eChimps.CHIMP_TYPE_ENGINEER),
            "Expected CHIMP_TYPE_ENGINEER recruitment");

        // With 2 spare engineers + 1 spearman (>= 3 total diggers) -> stops recruiting!
        cap.frontierRoster[Engineer] = 6;
        cap.frontierRoster[Spearman] = 1;
        sink.Clear();
        RequireP4(!cap.RecruitFrontierMoat(1100, &hud), "RecruitFrontierMoat must stop once Spearman + spare Engineers >= 3");

        // Without EngineersGuild, recruits Spearman using Armory spears
        cap.counts[EngineersGuild] = 0;
        cap.frontierRoster[Engineer] = 4;
        cap.frontierRoster[Spearman] = 0;
        sink.Clear();
        RequireP4(cap.RecruitFrontierMoat(1200, &hud), "RecruitFrontierMoat should recruit Spearman when EngineersGuild is absent");
        RequireP4(sink.GameActions.Any(a => a[0] == (int)Enums.GameActionCommand.MakeTroop && a[2] == (int)Enums.eChimps.CHIMP_TYPE_SPEARMAN),
            "Expected CHIMP_TYPE_SPEARMAN recruitment");

        // --- Part B: Digger sourcing guardrails (FrontierMoat:350-356) ---
        var ballista = new Soldier { Id = 1, Serial = 101, Owner = 1, Type = MountedBallista, X = 260, Y = 250 };
        var mangonel = new Soldier { Id = 2, Serial = 102, Owner = 1, Type = Mangonel, X = 260, Y = 260 };
        var engNearB1 = new Soldier { Id = 3, Serial = 201, Owner = 1, Type = Engineer, X = 261, Y = 250 }; // reserved for ballista
        var engNearB2 = new Soldier { Id = 4, Serial = 202, Owner = 1, Type = Engineer, X = 262, Y = 250 }; // reserved for ballista
        var engNearM1 = new Soldier { Id = 5, Serial = 203, Owner = 1, Type = Engineer, X = 261, Y = 260 }; // reserved for mangonel
        var engNearM2 = new Soldier { Id = 6, Serial = 204, Owner = 1, Type = Engineer, X = 262, Y = 260 }; // reserved for mangonel
        var engTowerCrew = new Soldier { Id = 7, Serial = 205, Owner = 1, Type = Engineer, X = 270, Y = 250 }; // in assignedTowerCrew
        var engSpare = new Soldier { Id = 8, Serial = 206, Owner = 1, Type = Engineer, X = 272, Y = 250 };     // genuinely spare!
        var spearKeepGuard = new Soldier { Id = 9, Serial = 301, Owner = 1, Type = Spearman, X = 272, Y = 251 };
        var spearColumn = new Soldier { Id = 10, Serial = 302, Owner = 1, Type = Spearman, X = 272, Y = 252 };
        var spearRelief = new Soldier { Id = 11, Serial = 303, Owner = 1, Type = Spearman, X = 272, Y = 253 };
        var spearRaid = new Soldier { Id = 12, Serial = 304, Owner = 1, Type = Spearman, X = 272, Y = 254 };
        var spearFlank = new Soldier { Id = 13, Serial = 305, Owner = 1, Type = Spearman, X = 272, Y = 255 };
        var spearClearance = new Soldier { Id = 14, Serial = 306, Owner = 1, Type = Spearman, X = 272, Y = 256 };
        var spearFree1 = new Soldier { Id = 15, Serial = 307, Owner = 1, Type = Spearman, X = 273, Y = 250 }; // free!
        var spearFree2 = new Soldier { Id = 16, Serial = 308, Owner = 1, Type = Spearman, X = 273, Y = 251 }; // free!

        cap.assignedTowerCrew[engTowerCrew.Serial] = ballista.Serial;
        cap.frontierHomeGuard.Add(spearKeepGuard.Serial);
        cap.frontierColumn.Add(spearColumn.Serial);
        cap.reliefParty.Add(spearRelief.Serial);
        cap.raidTroops.Add(spearRaid.Serial);
        cap.castleFlank.Add(spearFlank.Serial);
        cap.clearanceParty.Add(spearClearance.Serial);

        var roster = new List<Soldier> {
            ballista, mangonel, engNearB1, engNearB2, engNearM1, engNearM2, engTowerCrew, engSpare,
            spearKeepGuard, spearColumn, spearRelief, spearRaid, spearFlank, spearClearance, spearFree1, spearFree2
        };

        bool ordered = cap.RunFrontierMoat(2000, &hud, roster, buildings);
        RequireP4(ordered && cap.activeOrder != null, "RunFrontierMoat must issue dig order with free Spearmen + spare Engineer");
        RequireP4(cap.frontierDiggers.Count == 3, "Expected exactly 3 eligible diggers (2 free Spearmen + 1 spare Engineer), got " + cap.frontierDiggers.Count);
        RequireP4(cap.frontierDiggers.Contains(spearFree1.Serial) && cap.frontierDiggers.Contains(spearFree2.Serial) && cap.frontierDiggers.Contains(engSpare.Serial),
            "Must select the 2 free Spearmen and 1 spare Engineer");
        foreach (uint forbidden in new[] { engNearB1.Serial, engNearB2.Serial, engNearM1.Serial, engNearM2.Serial,
            engTowerCrew.Serial, spearKeepGuard.Serial, spearColumn.Serial, spearRelief.Serial,
            spearRaid.Serial, spearFlank.Serial, spearClearance.Serial })
        {
            RequireP4(!cap.frontierDiggers.Contains(forbidden),
                "Digger sourcing MUST NEVER pull reserved unit serial " + forbidden);
        }

        // --- Part C: Phase 1 Contested-Zone Clearance FSM (Moat 36->44 non-siege, 52->60 siege) ---
        cap.activeOrder = null;
        cap.nextMoatOrder = 0;
        cap.frontierMoat[0].Next = 0;
        cap.frontierMoat[0].Attempts = 0;

        // Place non-siege enemy at x=311 (dist 35 from moat (276,250) < 36, and dist 61 from keep >= 65? Move moat/foe so foe->keep >= 65!)
        // Keep is at (250,250). Put foe at (311, 250) -> dist to keep = 61 (<65 triggers danger recall), so put foe at (311, 260) -> dist to keep = 61,
        // wait: put moat at (290, 250) and wall at x=288 so foe at (325, 250) has dist 35 to moat AND dist 75 (>= 65) to keep!
        for (int y = 230; y <= 270; y++) tiles[P4Key(288, y)] = P4Wall(1);
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            {
                var pt = P4Open(8);
                pt.logic_layer |= PlannedMoatFlag;
                tiles[P4Key(290 + dx, 250 + dy)] = pt;
            }
        cap.frontierMoat.Clear();
        cap.frontierMoat.Add(new MoatCell { X = 290, Y = 250, RingTier = 2, OutX = 1, OutY = 0 });
        cap.clearanceSectors.Clear();

        // 1. Non-siege enemy at dist 35 (< 36 trigger) -> PAUSED
        var foeFoot = new Soldier { Id = 50, Serial = 500, Owner = 2, Type = Swordsman, X = 325, Y = 250 }; // dist 35 to (290,250), dist 75 to keep
        var withFoot = new List<Soldier>(roster) { foeFoot };
        RequireP4(!cap.RunFrontierMoat(4000, &hud, withFoot, buildings),
            "Non-siege foe at dist 35 (<36) must pause moat digging via Clearance FSM");

        // 2. Non-siege enemy retreats to dist 42 (36 <= 42 < 44 clear radius) -> STILL PAUSED (hysteresis!)
        foeFoot.X = 332; // dist 42
        RequireP4(!cap.RunFrontierMoat(4100, &hud, withFoot, buildings),
            "Non-siege foe at dist 42 (<44 hysteresis clear radius) must keep moat paused");

        // 3. Non-siege enemy retreats to dist 46 (>= 44) -> VerifyClear (300t), then resumes!
        foeFoot.X = 336; // dist 46
        RequireP4(!cap.RunFrontierMoat(4200, &hud, withFoot, buildings),
            "Entering VerifyClear at 4200 must still hold until 300t cooldown completes");
        RequireP4(cap.RunFrontierMoat(4500, &hud, withFoot, buildings),
            "Moat digging must resume cleanly once enemy stays >=44 for 300t");

        // 4. Siege engine (Catapult) at dist 50 (< 52 siege trigger) -> PAUSED
        cap.activeOrder = null;
        cap.nextMoatOrder = 0;
        cap.frontierMoat[0].Next = 0;
        cap.frontierMoat[0].Attempts = 0;
        var foeSiege = new Soldier { Id = 51, Serial = 501, Owner = 2, Type = FieldCatapult, X = 340, Y = 250 }; // dist 50 to (290,250)
        var withSiege = new List<Soldier>(roster) { foeSiege };
        RequireP4(!cap.RunFrontierMoat(5000, &hud, withSiege, buildings),
            "Siege engine at dist 50 (<52) must pause moat digging via Clearance FSM");

        // 5. Siege engine retreats to dist 56 (< 60 siege clear radius) -> STILL PAUSED
        foeSiege.X = 346; // dist 56
        RequireP4(!cap.RunFrontierMoat(5100, &hud, withSiege, buildings),
            "Siege engine at dist 56 (<60 hysteresis clear radius) must keep moat paused");

        // 6. Siege engine retreats to dist 64 (>= 60) -> VerifyClear (300t), then resumes!
        foeSiege.X = 354; // dist 64
        RequireP4(!cap.RunFrontierMoat(5200, &hud, withSiege, buildings),
            "Siege VerifyClear must hold until 300t completes");
        RequireP4(cap.RunFrontierMoat(5500, &hud, withSiege, buildings),
            "Moat digging must resume cleanly once siege stays >=60 for 300t");
    }
}
