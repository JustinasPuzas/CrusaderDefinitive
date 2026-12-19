using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class CastlePhase5Checks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: Castle Planning Phase 5 (Tier A 1:1 Horse+Shield bijective pairing 4-start/6-cap, all 4 speed-paced FSM states & aura/breakout invariants, Tier A -> Tier B economic & Clearance FSM graduation, 4-5 Lookouts + 1 Square/Ballista outpost blueprint + ConstrainedFallback, TowerBattery 120 crew cap, ARCHER->XBOWMAN manning, and Tier A release on graduation).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckCastlePhase5();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class Phase5OrderSink : INativeOrderSink
    {
        public readonly List<Enums.eChimps> Recruited = new List<Enums.eChimps>();
        public readonly List<int[]> MapActions = new List<int[]>();
        public readonly List<int[]> GameActions = new List<int[]>();

        public int GameAction(int action, int structureId, int value, int value2)
        {
            GameActions.Add(new[] { action, structureId, value, value2 });
            if (action == (int)Enums.GameActionCommand.MakeTroop)
                Recruited.Add((Enums.eChimps)value);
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
            Recruited.Clear();
            MapActions.Clear();
            GameActions.Clear();
        }
    }

    internal static void CheckCastlePhase5()
    {
        CheckTierABijectivePairingAndRecruitmentThresholds();
        CheckTierAFourStateFsmAndAuraBreakoutInvariants();
        CheckTierBOutpostBlueprintFullRecipeAndConstrainedFallback();
        CheckTierAToTierBGraduationClearanceGatingAndRelease();
        CheckTowerBatteryCrewCap120AndOutpostArchersToXbowsManning();
        CheckLiveManeuverBreakoutAndTierBGraduationRelease();
    }

    private static void RequireP5(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("CastlePhase5 check failed: " + reason);
    }

    private static int P5Key(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo P5Open(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000
        };
    }

    private static E.LogicDebugInfo P5Cliff(int height = 64)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8080
        };
    }

    private static E.LogicDebugInfo P5Wall(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    private static E.LogicDebugInfo P5Stair(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 40, default_height_layer = height,
            wall_gfx_layer = 2, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8000
        };
    }

    private static void PaintP5Building(Dictionary<int, E.LogicDebugInfo> tiles, Building b, int span, int height = 8, bool elevated = false)
    {
        for (int dx = 0; dx < span; dx++)
            for (int dy = 0; dy < span; dy++)
                tiles[P5Key(b.X + dx, b.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = b.Id,
                    path_connection_layer = elevated ? 0 : 1,
                    path_linkage_layer = (byte)(elevated ? 0 : 255),
                    height_layer = elevated ? height + 90 : height,
                    default_height_layer = height,
                    logic_layer = 0x8000
                };
    }

    private static void PaintP5Gate(Dictionary<int, E.LogicDebugInfo> tiles, Building gate, bool ew, int height = 8)
    {
        int half = GateStructureHalf(gate.Type);
        int cx = gate.X + half, cy = gate.Y + half;
        for (int dx = -half; dx <= half; dx++)
            for (int dy = -half; dy <= half; dy++)
            {
                bool lane = ew ? dy == 0 : dx == 0;
                tiles[P5Key(cx + dx, cy + dy)] = new E.LogicDebugInfo {
                    structure_layer = gate.Id,
                    path_connection_layer = lane ? 1 : 0,
                    path_linkage_layer = (byte)(lane ? (ew ? (0x04 | 0x40) : (0x01 | 0x10)) : 0),
                    height_layer = height + 90, default_height_layer = height,
                    wall_gfx_layer = 1, wall_owner_layer = gate.Owner - 1,
                    logic_layer = 0x8000
                };
            }
    }

    private static TeamEnclosure CreateP5BoxRing(int stage, Building keep, int l, int r, int t, int b, int gateX, int gateY, int gateMapper, Dictionary<int, E.LogicDebugInfo> tiles, List<Building> buildings, bool sealedRing)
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

        ring.Sites.Add(new TeamEnclosure.Site { X = gateX, Y = gateY, Mapper = gateMapper });
        for (int x = l; x <= r; x++)
        {
            if (Math.Abs(x - gateX) > 2 || Math.Abs(t - gateY) > 2)
                ring.Sites.Add(new TeamEnclosure.Site { X = x, Y = t, Mapper = WallMapper });
            if (Math.Abs(x - gateX) > 2 || Math.Abs(b - gateY) > 2)
                ring.Sites.Add(new TeamEnclosure.Site { X = x, Y = b, Mapper = WallMapper });
        }
        for (int y = t + 1; y < b; y++)
        {
            if (Math.Abs(l - gateX) > 2 || Math.Abs(y - gateY) > 2)
                ring.Sites.Add(new TeamEnclosure.Site { X = l, Y = y, Mapper = WallMapper });
            if (Math.Abs(r - gateX) > 2 || Math.Abs(y - gateY) > 2)
                ring.Sites.Add(new TeamEnclosure.Site { X = r, Y = y, Mapper = WallMapper });
        }
        if (sealedRing)
        {
            foreach (var s in ring.Sites)
            {
                if (s.Mapper == WallMapper) tiles[P5Key(s.X, s.Y)] = P5Wall(keep.Owner);
            }
            var gate = new Building { Id = 90 + stage, Owner = keep.Owner, Type = InnerGate, X = gateX - 2, Y = gateY - 2 };
            buildings.Add(gate);
            PaintP5Gate(tiles, gate, gateMapper == GateEastWestMapper);
        }
        return ring;
    }

    private static Captain CreatePhase5Captain(string lord, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, out Phase5OrderSink sink)
    {
        sink = new Phase5OrderSink();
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
        set("castleApproach", new Dictionary<uint, int>());
        set("castleRejectedPosts", new Dictionary<int, int>());
        set("supportCounts", new Dictionary<int, int>());
        set("eliminated", new Dictionary<int, int>());
        set("charging", new HashSet<uint>());
        set("expeditionMembers", new HashSet<uint>());
        set("orderSerials", new Dictionary<int, uint>());
        set("startDistances", new Dictionary<uint, int>());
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
        set("trackedEnemyForts", new Dictionary<int, int[]>());
        set("assignedTowerCrew", new Dictionary<uint, uint>());
        set("mannedMounts", new HashSet<uint>());
        set("observedMounts", new HashSet<uint>());
        set("mountRetry", new Dictionary<int, int>());
        set("batteryCrewReview", new Dictionary<uint, int>());
        set("batteryTargets", new Dictionary<uint, uint>());
        set("batteryFireReview", new Dictionary<uint, int>());
        set("batteryNoProgressSince", new Dictionary<uint, int>());
        set("batteryTargetDistance", new Dictionary<uint, int>());
        set("batteryRetryTarget", new Dictionary<Tuple<uint, uint>, int>());
        set("batteryTargetHealth", new Dictionary<uint, uint>());
        set("towerCrewDispatchTick", new Dictionary<uint, int>());
        set("towerCrewStartDist", new Dictionary<uint, Dictionary<uint, int>>());
        set("towerCrewFailures", new Dictionary<uint, int>());
        set("clearanceSectors", new Dictionary<int, ClearanceSector>());
        set("clearanceParty", new HashSet<uint>());
        set("resourceRoads", new HashSet<int>());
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
        set("ownMix", new int[5]);
        return cap;
    }

    private static E.PlayStateReturnData MakePhase5Hud(int gold = 800, int food = 50, int stone = 30, int wood = 100, int peasants = 12, int pop = 36)
    {
        E.PlayStateReturnData hud = default(E.PlayStateReturnData);
        hud.gold = gold;
        hud.total_food = food;
        hud.peasants_available_for_troops = (short)peasants;
        hud.population = pop;
        hud.housing_cap = pop + 12;
        hud.resources[GoodWood] = wood;
        hud.resources[GoodStone] = stone;
        return hud;
    }

    // =========================================================================
    // 1. Tier A 1:1 Bijective Pairing (4 start / 6 cap) & Recruitment Gating
    // =========================================================================
    private static void CheckTierABijectivePairingAndRecruitmentThresholds()
    {
        RequireP5(TierAPatrolPolicy.BasePairs == 4, "Owner Decision 4A base pairs must be 4");
        RequireP5(TierAPatrolPolicy.MaxPairs == 6, "Owner Decision 4A max pairs cap must be 6");
        RequireP5(TierAPatrolPolicy.BasePatrolGoldCost == 460, "Base 4-pair cost must be 460g (4 * (80+35))");
        RequireP5(TierAPatrolPolicy.GoldFloor == 500, "Tier A gold floor must be 500");
        RequireP5(TierAPatrolPolicy.FoodFloor == 35, "Tier A food floor must be 35");
        RequireP5(!TierAPatrolPolicy.CanFundTierAPatrol(false, true, 600, 40), "Missing MercenaryPost must block Tier A funding");
        RequireP5(!TierAPatrolPolicy.CanFundTierAPatrol(true, false, 600, 40), "Missing EngineersGuild must block Tier A funding");
        RequireP5(!TierAPatrolPolicy.CanFundTierAPatrol(true, true, 499, 40), "Gold < 500 must block Tier A funding");
        RequireP5(!TierAPatrolPolicy.CanFundTierAPatrol(true, true, 500, 34), "Food < 35 must block Tier A funding");
        RequireP5(TierAPatrolPolicy.CanFundTierAPatrol(true, true, 500, 35), "Merc+EngGuild, gold>=500, food>=35 must allow Tier A funding");

        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo v; return tiles.TryGetValue(P5Key(x, y), out v) ? v : P5Open(); };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 200 };
        PaintP5Building(tiles, keep, 7);

        var buildings = new List<Building> { keep, enemyKeep };
        var ring1 = CreateP5BoxRing(1, keep, 175, 225, 175, 225, 225, 200, GateEastWestMapper, tiles, buildings, sealedRing: true);

        Phase5OrderSink sink;
        var cap = CreatePhase5Captain("The Copper Rider", keep, enemyKeep, read, out sink);
        cap.shared = ring1;
        cap.ringStage = 1;
        cap.counts[Granary] = 1; cap.counts[Market] = 1; cap.counts[Stockpile] = 1;
        cap.counts[StoneBarracks] = 1; cap.counts[Armoury] = 1;
        cap.counts[MercenaryPost] = 1; cap.counts[EngineersGuild] = 1;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Orchard, 0, 1, 1);
        cap.timberOutput.Observe(1000, 40, true); cap.timberOutput.Observe(2000, 50, true);
        cap.foodOutput.Observe(1000, 40, true); cap.foodOutput.Observe(2000, 50, true);

        // Resources INSIDE Ring 1 must NOT trigger Tier A patrol.
        var innerMine = new Building { Id = 10, Owner = 1, Type = IronMine, X = 212, Y = 212 };
        var innerSites = new List<Building>(buildings) { innerMine };
        var hud = MakePhase5Hud(gold: 700, food: 45, stone: 20);
        cap.RunFrontierShields(3000, new List<Soldier>(), new List<Soldier>(), innerSites, &hud);
        RequireP5(!cap.tierAPatrolActive && cap.TierAPatrolRidersNeeded == 0 && cap.TierAPatrolEngineersNeeded == 0,
            "Resources inside Ring 1 must NOT trigger Tier A patrol");

        // Remote mines OUTSIDE Ring 1 (dist=70) while Tier B is unaffordable (gold=700 < 2200, stone=20) MUST trigger Tier A!
        var mine1 = new Building { Id = 11, Owner = 1, Type = IronMine, X = 270, Y = 200 };
        var mine2 = new Building { Id = 12, Owner = 1, Type = Quarry, X = 276, Y = 205 };
        var merc = new Building { Id = 13, Owner = 1, Type = MercenaryPost, X = 190, Y = 200 };
        var engGuild = new Building { Id = 14, Owner = 1, Type = EngineersGuild, X = 190, Y = 210 };
        var remoteSites = new List<Building>(buildings) { mine1, mine2, merc, engGuild };

        // Under-funded (gold=450 < 500) -> patrol active, 0 recruitment demand.
        var lowHud = MakePhase5Hud(gold: 450, food: 45, stone: 20);
        cap.RunFrontierShields(3100, new List<Soldier>(), new List<Soldier>(), remoteSites, &lowHud);
        RequireP5(cap.tierAPatrolActive && cap.tierAPatrolTargetPairs == 4,
            "Remote cluster outside Rings 1-3 must activate Tier A with 4 base pairs");
        RequireP5(cap.TierAPatrolRidersNeeded == 0 && cap.TierAPatrolEngineersNeeded == 0,
            "Gold < 500 must NOT emit Tier A recruitment demand");

        // Funded (gold=700 >= 500, food=45 >= 35, Merc + EngGuild) -> 4 riders + 4 engineers needed, 1:1 balanced recruiting!
        cap.RunFrontierShields(3200, new List<Soldier>(), new List<Soldier>(), remoteSites, &hud);
        RequireP5(cap.TierAPatrolRidersNeeded == 4 && cap.TierAPatrolEngineersNeeded == 4,
            "Funded Tier A with 0 existing units must demand 4 riders and 4 engineers, got R=" +
            cap.TierAPatrolRidersNeeded + " E=" + cap.TierAPatrolEngineersNeeded);

        // Verify RecruitFrontier hires Horse + Engineer in 1:1 alternating balance!
        cap.frontierRoster[Crossbowman] = 16;
        cap.frontierRoster[Pikeman] = 6;
        sink.Clear();
        cap.nextFrontierHire = 0;
        cap.RecruitFrontier(3210, &hud);
        RequireP5(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN,
            "First 1:1 Tier A recruit must be ARAB_HORSEMAN (got " + (sink.Recruited.Count > 0 ? sink.Recruited[0].ToString() : "none") + ")");
        sink.Clear();
        cap.nextFrontierHire = 0;
        cap.RecruitFrontier(3220, &hud);
        RequireP5(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ENGINEER,
            "Second 1:1 Tier A recruit must be ENGINEER to maintain 1:1 balance");

        // Build 8 Horse Archers + 8 crewed Portable Shields -> verify strict 1:1 bijection, 4-pair start, and 6-pair cap!
        var bigOurs = new List<Soldier>();
        for (int i = 0; i < 8; i++)
        {
            bigOurs.Add(new Soldier { Id = 100 + i, Serial = (uint)(1000 + i), Owner = 1, Type = Horse, X = 215, Y = 195 + i, Health = 1000, MaxHealth = 1000 });
            bigOurs.Add(new Soldier { Id = 200 + i, Serial = (uint)(2000 + i), Owner = 1, Type = PortableShield, X = 217, Y = 195 + i, Health = 1000, MaxHealth = 1000 });
            bigOurs.Add(new Soldier { Id = 300 + i, Serial = (uint)(3000 + i), Owner = 1, Type = Engineer, X = 217, Y = 195 + i, Health = 1000, MaxHealth = 1000 });
        }
        cap.activeOrder = null;
        cap.RunFrontierShields(3300, bigOurs, new List<Soldier>(), remoteSites, &hud);
        RequireP5(cap.PatrolShieldByRider.Count == 4 && cap.PatrolRiderByShield.Count == 4,
            "Base Tier A cluster must bind exactly 4 bijective pairs (got " + cap.PatrolShieldByRider.Count + ")");
        // Verify exact bijection (every rider maps to unique shield and inverse matches)
        foreach (var kv in cap.PatrolShieldByRider)
        {
            RequireP5(cap.PatrolRiderByShield.ContainsKey(kv.Value) && cap.PatrolRiderByShield[kv.Value] == kv.Key,
                "patrolShieldByRider and patrolRiderByShield must be exact bijective inverses");
            RequireP5(cap.resourcePatrol.Contains(kv.Key), "Every Tier A paired rider must be reserved in resourcePatrol");
        }
        RequireP5(new HashSet<uint>(cap.PatrolShieldByRider.Values).Count == 4, "Every paired rider must map to a distinct shield");

        // Scale up to max cap (6 pairs) on large/fallback cluster -> MUST cap strictly at 6 even with 8 available!
        cap.resourceOutpostFallback = true;
        var richHud = MakePhase5Hud(gold: 1500, food: 60, stone: 20);
        cap.activeOrder = null;
        cap.RunFrontierShields(3400, bigOurs, new List<Soldier>(), remoteSites, &richHud);
        RequireP5(cap.tierAPatrolTargetPairs == 6 && cap.PatrolShieldByRider.Count == 6 && cap.PatrolRiderByShield.Count == 6,
            "Tier A cap must bind at most 6 bijective pairs (got target=" + cap.tierAPatrolTargetPairs + " bound=" + cap.PatrolShieldByRider.Count + ")");

        // Casualty re-pairing: kill rider 1000 -> dead rider pruned & closest free (rider, shield) fills 6/6 exact bijection;
        // then kill operator of shield 2001 (with extra shields removed) -> uncrewed shield unbound, surviving rider freed!
        uint oldShield = cap.PatrolShieldByRider[1000];
        bigOurs.RemoveAll(u => u.Serial == 1000 || u.Serial == 2006 || u.Serial == 2007);
        cap.activeOrder = null;
        cap.RunFrontierShields(3500, bigOurs, new List<Soldier>(), remoteSites, &richHud);
        RequireP5(!cap.PatrolShieldByRider.ContainsKey(1000), "Dead rider must be pruned from patrolShieldByRider");
        RequireP5(cap.PatrolShieldByRider.Count == 6 && cap.PatrolRiderByShield.ContainsKey(oldShield) &&
            cap.PatrolShieldByRider[cap.PatrolRiderByShield[oldShield]] == oldShield,
            "Surviving shield must re-pair 1:1 with a free horse archer maintaining strict bijection");
        // Kill operator engineer 3001 of shield 2001 -> shield loses crew, pair cleanly unbound, bijection preserved!
        uint riderOf2001 = cap.PatrolRiderByShield[2001];
        bigOurs.RemoveAll(u => u.Serial == 3001);
        cap.activeOrder = null;
        cap.RunFrontierShields(3550, bigOurs, new List<Soldier>(), remoteSites, &richHud);
        RequireP5(!cap.PatrolRiderByShield.ContainsKey(2001) && !cap.PatrolShieldByRider.ContainsKey(riderOf2001) &&
            !cap.resourcePatrol.Contains(riderOf2001) && cap.PatrolShieldByRider.Count == 5 &&
            cap.PatrolShieldByRider.Count == cap.PatrolRiderByShield.Count,
            "Uncrewed shield must be cleanly unbound and its rider released from resourcePatrol");

        // Verify Tier A shield construction respects tower-mount engineerReserve AND >= 24 rear safety check!
        var buildEng1 = new Soldier { Id = 410, Serial = 4100, Owner = 1, Type = Engineer, X = 215, Y = 200, Health = 1000, MaxHealth = 1000 };
        var buildEng2 = new Soldier { Id = 411, Serial = 4101, Owner = 1, Type = Engineer, X = 215, Y = 201, Health = 1000, MaxHealth = 1000 };
        var homeBal = new Soldier { Id = 415, Serial = 4150, Owner = 1, Type = MountedBallista, X = 205, Y = 200, Health = 1000, MaxHealth = 1000 };
        var savedRiders = new Dictionary<uint, uint>(cap.PatrolShieldByRider);
        var savedShields = new Dictionary<uint, uint>(cap.PatrolRiderByShield);
        cap.ReleaseTierAPatrol(3610, "reset for shield build test");
        cap.nextShieldBuild = 0;
        cap.pendingShieldBuilder = 0;
        cap.siegeCrew = null;
        cap.activeOrder = null;
        // 2 free engineers + 1 uncrewed tower Ballista (reserve = 2) -> MUST NOT spend reserved tower engineers on Tier A shield!
        bool builtWithOnlyReserve = cap.RunFrontierShields(3620, new List<Soldier> { homeBal, buildEng1, buildEng2 }, new List<Soldier>(), remoteSites, &hud);
        RequireP5(!builtWithOnlyReserve && cap.pendingShieldBuilder == 0 && cap.TierAPatrolEngineersNeeded >= 4,
            "Tier A shield construction must respect 2-engineer-per-tower-mount engineerReserve");
        // Verify rear safe shield build tile selection rejects foes < 24 and accepts >= 24!
        var tooCloseFoe = new Soldier { Id = 419, Serial = 4199, Owner = 2, Type = Archer, X = 225, Y = 200, Health = 1000, MaxHealth = 1000 };
        int bldX, bldY;
        RequireP5(!cap.FindRearShieldBuildTile(buildEng1, new List<Soldier> { tooCloseFoe }, out bldX, out bldY),
            "FindRearShieldBuildTile must reject shield construction when foes are within < 24 tiles");
        var distantFoe = new Soldier { Id = 420, Serial = 4200, Owner = 2, Type = Archer, X = 260, Y = 200, Health = 1000, MaxHealth = 1000 };
        RequireP5(cap.FindRearShieldBuildTile(buildEng1, new List<Soldier> { distantFoe }, out bldX, out bldY) &&
            TierAPatrolPolicy.Chebyshev(bldX, bldY, distantFoe.X, distantFoe.Y) >= TierAPatrolPolicy.AssembleMinEnemyDist,
            "FindRearShieldBuildTile must pick a walkable rear tile >= 24 from enemies");
        // Restore pairs for ProtectEconomicSites check
        foreach (var kv in savedRiders) { cap.PatrolShieldByRider[kv.Key] = kv.Value; cap.resourcePatrol.Add(kv.Key); }
        foreach (var kv in savedShields) cap.PatrolRiderByShield[kv.Key] = kv.Value;

        // Verify ProtectEconomicSites does NOT wipe Tier A reservations from resourcePatrol when no threat is present!
        cap.resourceUndefended = 0;
        cap.nextOutpostSurvey = 999999;
        cap.ProtectEconomicSites(3600, bigOurs, new List<Soldier>(), remoteSites);
        RequireP5(cap.PatrolShieldByRider.Keys.All(r => cap.resourcePatrol.Contains(r)),
            "ProtectEconomicSites must never wipe Tier A patrol riders from resourcePatrol");
    }

    // =========================================================================
    // 2. Tier A 4-State Speed-Paced FSM & Shield Aura / Melee Breakout Invariants
    // =========================================================================
    private static void CheckTierAFourStateFsmAndAuraBreakoutInvariants()
    {
        // Pure FSM state transition table + hysteresis verification
        RequireP5(TierAPatrolPolicy.NextState(PatrolPairState.Assemble, pairDist: 6, nearestMeleeDist: 50, nearestRangedDist: 60, nearestAnyEnemyDist: 50) == PatrolPairState.Assemble,
            "Separated pair (dist 6) must stay in Assemble");
        RequireP5(TierAPatrolPolicy.NextState(PatrolPairState.Assemble, pairDist: 2, nearestMeleeDist: 50, nearestRangedDist: 60, nearestAnyEnemyDist: 20) == PatrolPairState.Assemble,
            "Pair with non-ranged foe < 24 must stay in Assemble (rear >= 24)");
        RequireP5(TierAPatrolPolicy.NextState(PatrolPairState.Assemble, pairDist: 2, nearestMeleeDist: 50, nearestRangedDist: 60, nearestAnyEnemyDist: 24) == PatrolPairState.PacedTransit,
            "Joined pair at >= 24 rear must transition Assemble -> PacedTransit");
        RequireP5(TierAPatrolPolicy.NextState(PatrolPairState.PacedTransit, pairDist: 2, nearestMeleeDist: 40, nearestRangedDist: 34, nearestAnyEnemyDist: 34) == PatrolPairState.AnchorSkirmish,
            "Ranged <= 34 must transition PacedTransit -> AnchorSkirmish");
        RequireP5(TierAPatrolPolicy.NextState(PatrolPairState.AnchorSkirmish, pairDist: 2, nearestMeleeDist: 40, nearestRangedDist: 36, nearestAnyEnemyDist: 36) == PatrolPairState.AnchorSkirmish,
            "Ranged at 36 (<= 38 hysteresis) must remain in AnchorSkirmish");
        RequireP5(TierAPatrolPolicy.NextState(PatrolPairState.AnchorSkirmish, pairDist: 2, nearestMeleeDist: 40, nearestRangedDist: 39, nearestAnyEnemyDist: 39) == PatrolPairState.PacedTransit,
            "Ranged > 38 must exit AnchorSkirmish -> PacedTransit");
        RequireP5(TierAPatrolPolicy.NextState(PatrolPairState.AnchorSkirmish, pairDist: 2, nearestMeleeDist: 13, nearestRangedDist: 25, nearestAnyEnemyDist: 13) == PatrolPairState.MeleeBreakout,
            "Melee < 14 must transition AnchorSkirmish -> MeleeBreakout");
        RequireP5(TierAPatrolPolicy.NextState(PatrolPairState.MeleeBreakout, pairDist: 8, nearestMeleeDist: 20, nearestRangedDist: 30, nearestAnyEnemyDist: 20) == PatrolPairState.MeleeBreakout,
            "Melee at 20 (<= 20 re-bind threshold) must stay in MeleeBreakout");
        RequireP5(TierAPatrolPolicy.NextState(PatrolPairState.MeleeBreakout, pairDist: 8, nearestMeleeDist: 21, nearestRangedDist: 30, nearestAnyEnemyDist: 21) == PatrolPairState.AnchorSkirmish,
            "Melee > 20 with ranged <= 34 must re-bind into AnchorSkirmish");
        RequireP5(TierAPatrolPolicy.NextState(PatrolPairState.MeleeBreakout, pairDist: 2, nearestMeleeDist: 21, nearestRangedDist: 50, nearestAnyEnemyDist: 21) == PatrolPairState.PacedTransit,
            "Melee > 20 with no ranged threat must re-bind into PacedTransit");

        // End-to-end Captain FSM execution across all 4 states!
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo v; return tiles.TryGetValue(P5Key(x, y), out v) ? v : P5Open(); };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 200 };
        var mine1 = new Building { Id = 11, Owner = 1, Type = IronMine, X = 290, Y = 200 };
        var mine2 = new Building { Id = 12, Owner = 1, Type = Quarry, X = 294, Y = 204 };
        var merc = new Building { Id = 13, Owner = 1, Type = MercenaryPost, X = 190, Y = 200 };
        var engGuild = new Building { Id = 14, Owner = 1, Type = EngineersGuild, X = 190, Y = 210 };
        PaintP5Building(tiles, keep, 7);
        var sites = new List<Building> { keep, enemyKeep, mine1, mine2, merc, engGuild };

        Phase5OrderSink sink;
        var cap = CreatePhase5Captain("The Copper Rider", keep, enemyKeep, read, out sink);
        var hud = MakePhase5Hud(gold: 700, food: 45, stone: 20);

        var rider1 = new Soldier { Id = 101, Serial = 1001, Owner = 1, Type = Horse, X = 220, Y = 200, Health = 1000, MaxHealth = 1000 };
        var shield1 = new Soldier { Id = 201, Serial = 2001, Owner = 1, Type = PortableShield, X = 230, Y = 200, Health = 1000, MaxHealth = 1000 };
        var eng1 = new Soldier { Id = 301, Serial = 3001, Owner = 1, Type = Engineer, X = 230, Y = 200, Health = 1000, MaxHealth = 1000 };
        var rider2 = new Soldier { Id = 102, Serial = 1002, Owner = 1, Type = Horse, X = 230, Y = 201, Health = 1000, MaxHealth = 1000 };
        var shield2 = new Soldier { Id = 202, Serial = 2002, Owner = 1, Type = PortableShield, X = 230, Y = 201, Health = 1000, MaxHealth = 1000 };
        var eng2 = new Soldier { Id = 302, Serial = 3002, Owner = 1, Type = Engineer, X = 230, Y = 201, Health = 1000, MaxHealth = 1000 };
        var ours = new List<Soldier> { rider1, shield1, eng1, rider2, shield2, eng2 };

        // --- Stage A: Assemble (pair 1 separated dist=10; test < 24 rear pull first, then >= 24 join) ---
        var closeNonMelee = new Soldier { Id = 500, Serial = 5000, Owner = 2, Type = Swordsman, X = 248, Y = 200, Health = 1000, MaxHealth = 1000 };
        cap.RunFrontierShields(3950, ours, new List<Soldier> { closeNonMelee }, sites, &hud);
        RequireP5(cap.PatrolPairs[1001].State == PatrolPairState.Assemble, "Pair < 24 from foe must stay in Assemble");
        RequireP5(cap.orderName == "Patrol shield assemble" &&
            TierAPatrolPolicy.Chebyshev(cap.orderX, cap.orderY, closeNonMelee.X, closeNonMelee.Y) >= TierAPatrolPolicy.AssembleMinEnemyDist,
            "Assemble shield facing foe < 24 must pull to rear point >= 24 from foe (got " + cap.orderName + " at " + cap.orderX + "," + cap.orderY + ")");

        cap.activeOrder = null;
        cap.PatrolPairs[1001].NextShieldOrderTick = 0;
        cap.PatrolPairs[1001].NextRiderOrderTick = 0;
        cap.RunFrontierShields(4000, ours, new List<Soldier>(), sites, &hud);
        RequireP5(cap.PatrolPairs[1001].State == PatrolPairState.Assemble, "Separated pair 1 must enter Assemble");
        RequireP5(cap.orderName == "Patrol rider assemble" && TierAPatrolPolicy.Chebyshev(cap.orderX, cap.orderY, shield1.X, shield1.Y) <= 2,
            "Assemble must order rider to join within 1-2 tiles leeward of shield (order=" + cap.orderName + " to " + cap.orderX + "," + cap.orderY + ")");
        RequireP5(!cap.RiderAvailable(rider1), "RiderAvailable must stay false during Assemble");

        // --- Stage B: PacedTransit (shield 10t hops; rider pauses 1-2 leeward if dist > 4 every 240t) ---
        rider1.X = 229; rider1.Y = 200; // pairDist = 1 <= 3 -> Assemble transitions to PacedTransit!
        cap.activeOrder = null;
        cap.RunFrontierShields(4300, ours, new List<Soldier>(), sites, &hud);
        RequireP5(cap.PatrolPairs[1001].State == PatrolPairState.PacedTransit, "Joined pair at rear must transition to PacedTransit");
        RequireP5(cap.orderName == "Patrol shield transit", "PacedTransit must advance shield (got " + cap.orderName + ")");
        int hopDist = TierAPatrolPolicy.Chebyshev(shield1.X, shield1.Y, cap.orderX, cap.orderY);
        RequireP5(hopDist > 0 && hopDist <= TierAPatrolPolicy.TransitShieldHopDist,
            "Shield transit hop must be <= 10 tiles, got " + hopDist);

        // Now fast horse archer races ahead to dist 7 (> 4) from shield -> MUST pause/pull 1-2 tiles leeward every 240t!
        rider1.X = shield1.X + 7; rider1.Y = shield1.Y; // ahead of shield toward anchor (292, 202)!
        cap.PatrolPairs[1001].NextRiderOrderTick = 4500;
        cap.PatrolPairs[1002].NextShieldOrderTick = 9999;
        cap.PatrolPairs[1002].NextRiderOrderTick = 9999;
        cap.PatrolPairs[1001].NextShieldOrderTick = 9999;
        cap.activeOrder = null;
        // Before 240t cadence -> no rider order spam
        bool tooEarly = cap.RunFrontierShields(4499, ours, new List<Soldier>(), sites, &hud);
        RequireP5(!tooEarly, "PacedTransit rider pace hold must respect 240t cadence");
        // At 240t cadence -> pulls rider strictly 1-2 tiles leeward (behind shield!)
        bool paused = cap.RunFrontierShields(4500, ours, new List<Soldier>(), sites, &hud);
        RequireP5(paused && cap.orderName == "Patrol rider pace hold",
            "Rider with dist > 4 must receive Patrol rider pace hold (got " + cap.orderName + ")");
        int lagDist = TierAPatrolPolicy.Chebyshev(cap.orderX, cap.orderY, shield1.X, shield1.Y);
        RequireP5(lagDist >= 1 && lagDist <= 2 && cap.orderX < shield1.X,
            "Rider pace hold must sit 1-2 tiles leeward behind shield inside aura (got " + cap.orderX + "," + cap.orderY + " vs shield " + shield1.X + "," + shield1.Y + ")");
        RequireP5(cap.PatrolPairs[1001].NextRiderOrderTick == 4740, "NextRiderOrderTick must advance by 240t");
        RequireP5(!cap.RiderAvailable(rider1), "RiderAvailable must stay false during PacedTransit");

        // --- Stage C: AnchorSkirmish (ranged <= 34: shield +2 toward foe, >= 3 spacing, rider 1-2 behind in aura) ---
        shield1.X = 270; shield1.Y = 200; eng1.X = 270; eng1.Y = 200;
        rider1.X = 273; rider1.Y = 200; // exposed in front of shield!
        shield2.X = 270; shield2.Y = 201; eng2.X = 270; eng2.Y = 201; // too close (< 3 spacing) to shield1!
        rider2.X = 269; rider2.Y = 201;
        var enemyArcher = new Soldier { Id = 501, Serial = 5001, Owner = 2, Type = Archer, X = 300, Y = 200, Health = 1000, MaxHealth = 1000 };
        var rangedFoes = new List<Soldier> { enemyArcher };
        cap.PatrolPairs[1001].NextShieldOrderTick = 0;
        cap.PatrolPairs[1001].NextRiderOrderTick = 0;
        cap.PatrolPairs[1002].NextShieldOrderTick = 0;
        cap.PatrolPairs[1002].NextRiderOrderTick = 0;
        cap.activeOrder = null;

        bool skShield1 = cap.RunFrontierShields(5000, ours, rangedFoes, sites, &hud);
        RequireP5(cap.PatrolPairs[1001].State == PatrolPairState.AnchorSkirmish && cap.PatrolPairs[1002].State == PatrolPairState.AnchorSkirmish,
            "Ranged <= 34 must transition pairs to AnchorSkirmish");
        RequireP5(skShield1 && cap.orderName == "Patrol shield anchor", "AnchorSkirmish must advance shield toward ranged foe");
        int s1TargetX = cap.orderX, s1TargetY = cap.orderY;
        RequireP5(s1TargetX > shield1.X && TierAPatrolPolicy.Chebyshev(shield1.X, shield1.Y, s1TargetX, s1TargetY) <= 3,
            "Shield 1 must plant ~2 tiles toward enemy archer (got " + s1TargetX + "," + s1TargetY + ")");
        // Move shield1 to its planted anchor
        shield1.X = s1TargetX; shield1.Y = s1TargetY; eng1.X = s1TargetX; eng1.Y = s1TargetY;

        // Next tick: rider1 (exposed in front of shield1) must be ordered 1-2 tiles BEHIND shield1 inside missile shield aura!
        cap.activeOrder = null;
        bool skRider1 = cap.RunFrontierShields(5020, ours, rangedFoes, sites, &hud);
        RequireP5(skRider1 && cap.orderName == "Patrol rider shield cover",
            "AnchorSkirmish must tuck exposed rider behind shield (got " + cap.orderName + ")");
        int coverDist = TierAPatrolPolicy.Chebyshev(cap.orderX, cap.orderY, shield1.X, shield1.Y);
        RequireP5(coverDist >= 1 && coverDist <= 2 && cap.orderX < shield1.X,
            "Rider cover must lie 1-2 tiles behind shield away from archer (got " + cap.orderX + "," + cap.orderY + " vs shield " + shield1.X + "," + shield1.Y + ")");
        rider1.X = cap.orderX; rider1.Y = cap.orderY;

        // Next tick: shield2 (which was at dist 2 from shield1) must re-position with >= 3 Chebyshev spacing from shield1!
        cap.activeOrder = null;
        bool skShield2 = cap.RunFrontierShields(5040, ours, rangedFoes, sites, &hud);
        RequireP5(skShield2 && cap.orderName == "Patrol shield anchor", "Sibling shield2 must anchor in AnchorSkirmish");
        int siblingSpacing = TierAPatrolPolicy.Chebyshev(cap.orderX, cap.orderY, shield1.X, shield1.Y);
        RequireP5(siblingSpacing >= TierAPatrolPolicy.SkirmishShieldMinSpacing,
            "AnchorSkirmish shields must maintain >= 3 tile spacing (got " + siblingSpacing + ")");
        RequireP5(!cap.RiderAvailable(rider1), "RiderAvailable must stay false during AnchorSkirmish");

        // --- Stage D: MeleeBreakout (melee < 14: shield pulls 12-16, rider kites via Riders(), re-binds > 20) ---
        var enemySword = new Soldier { Id = 502, Serial = 5002, Owner = 2, Type = Swordsman, X = shield1.X + 11, Y = shield1.Y, Health = 1000, MaxHealth = 1000 };
        var meleeFoes = new List<Soldier> { enemyArcher, enemySword };
        cap.PatrolPairs[1001].NextShieldOrderTick = 0;
        cap.PatrolPairs[1002].NextShieldOrderTick = 9999;
        cap.activeOrder = null;

        bool brkShield = cap.RunFrontierShields(5300, ours, meleeFoes, sites, &hud);
        RequireP5(cap.PatrolPairs[1001].State == PatrolPairState.MeleeBreakout, "Melee < 14 must transition pair 1 to MeleeBreakout");
        RequireP5(cap.IsPatrolRiderInMeleeBreakout(rider1.Serial) && cap.RiderAvailable(rider1),
            "MeleeBreakout must unlock RiderAvailable(rider) so Riders() can kite");
        RequireP5(brkShield && cap.orderName == "Patrol shield breakout pull",
            "MeleeBreakout must pull shield away from melee (got " + cap.orderName + ")");
        int pullDist = TierAPatrolPolicy.Chebyshev(shield1.X, shield1.Y, cap.orderX, cap.orderY);
        RequireP5(pullDist >= TierAPatrolPolicy.BreakoutShieldPullMin && pullDist <= TierAPatrolPolicy.BreakoutShieldPullMax,
            "MeleeBreakout shield pull must be 12-16 tiles (got " + pullDist + ")");
        RequireP5(TierAPatrolPolicy.Chebyshev(cap.orderX, cap.orderY, enemySword.X, enemySword.Y) >
            TierAPatrolPolicy.Chebyshev(shield1.X, shield1.Y, enemySword.X, enemySword.Y),
            "MeleeBreakout shield pull must increase distance from melee attacker");

        // Next tick: rider1 kites cleanly via Riders() ("Mounted retreat")!
        cap.activeOrder = null;
        bool brkRider = cap.RunFrontierShields(5320, ours, meleeFoes, sites, &hud);
        RequireP5(brkRider && cap.orderName == "Mounted retreat",
            "MeleeBreakout rider must kite via Riders() Mounted retreat (got " + cap.orderName + ")");
        RequireP5(TierAPatrolPolicy.Chebyshev(cap.orderX, cap.orderY, enemySword.X, enemySword.Y) >
            rider1.Distance(enemySword.X, enemySword.Y),
            "Kiting rider retreat destination must increase distance from melee attacker");

        // Re-bind hysteresis: melee moves to dist 19 (<= 20) -> stays MeleeBreakout; moves to dist 25 (> 20) -> re-binds!
        enemySword.X = shield1.X + 19;
        cap.activeOrder = null;
        cap.RunFrontierShields(5600, ours, meleeFoes, sites, &hud);
        RequireP5(cap.PatrolPairs[1001].State == PatrolPairState.MeleeBreakout,
            "Melee at dist 19 (<= 20) must keep pair in MeleeBreakout");
        enemySword.X = shield1.X + 26;
        cap.activeOrder = null;
        cap.RunFrontierShields(5700, ours, meleeFoes, sites, &hud);
        RequireP5(cap.PatrolPairs[1001].State == PatrolPairState.AnchorSkirmish && !cap.IsPatrolRiderInMeleeBreakout(rider1.Serial),
            "Melee > 20 with ranged <= 34 must re-bind into AnchorSkirmish and clear breakout flag");
    }

    // =========================================================================
    // 3. Tier B Fortified Resource Outpost Blueprint (4-5 Lk + 1 Sq) & ConstrainedFallback
    // =========================================================================
    private static void CheckTierBOutpostBlueprintFullRecipeAndConstrainedFallback()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo v; return tiles.TryGetValue(P5Key(x, y), out v) ? v : P5Open(); };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 540, Y = 200 };
        var mine1 = new Building { Id = 21, Owner = 1, Type = IronMine, X = 290, Y = 198 };
        var mine2 = new Building { Id = 22, Owner = 1, Type = Quarry, X = 295, Y = 203 };
        var farm1 = new Building { Id = 23, Owner = 1, Type = WheatFarm, X = 288, Y = 204 };
        PaintP5Building(tiles, keep, 7);
        PaintP5Building(tiles, mine1, 4);
        PaintP5Building(tiles, mine2, 6);
        PaintP5Building(tiles, farm1, 9);

        var buildings = new List<Building> { keep, enemyKeep, mine1, mine2, farm1 };
        var ring1 = CreateP5BoxRing(1, keep, 178, 224, 178, 224, 224, 200, GateEastWestMapper, tiles, buildings, sealedRing: true);

        TeamEnclosure.OutpostBlueprintInfo info;
        HashSet<int> roads;
        var plan = TeamEnclosure.PlanResourceOutpost(keep, new List<Building> { mine1, mine2, farm1 }, enemyKeep,
            buildings, read, new[] { ring1 }, out info, out roads);

        RequireP5(plan != null && info != null && info.Status == OutpostRecipeStatus.FullRecipe,
            "Open remote mine/quarry cluster must yield FullRecipe Tier B outpost (got " + (info == null ? "null" : info.Status + ": " + info.Reason) + ")");
        RequireP5(info.LookoutCount >= 4 && info.LookoutCount <= 5,
            "Tier B outpost must place 4-5 +2 Lookout Towers (110), got " + info.LookoutCount);
        RequireP5(info.SquareCount == 1,
            "Tier B outpost must place 1 +2 Square Tower (113, artillery=true), got " + info.SquareCount);
        RequireP5(info.GateCount >= 1 && roads.Count > 0,
            "Tier B outpost must include >= 1 haul gate with verified haul roads");
        RequireP5(info.VerifiedStairs == info.LookoutCount + info.SquareCount,
            "Every Tier B outpost tower must have a verified stair (" + info.VerifiedStairs + "/" + (info.LookoutCount + info.SquareCount) + ")");
        RequireP5(info.StoneBill == TeamEnclosure.ComputeOutpostStoneBill(plan.Sites) && info.StoneBill > 80,
            "Outpost stone bill must match exact site cost calculation (bill=" + info.StoneBill + ")");

        // Independently verify EVERY tower stair ground landing is reachable via 4-way BFS on final occupied layout!
        var occupied = new HashSet<int>();
        foreach (var s in plan.Sites)
        {
            if (s.Mapper == WallMapper) occupied.Add(P5Key(s.X, s.Y));
            else if (s.Mapper == LookoutTowerMapper)
                for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) occupied.Add(P5Key(s.X + dx, s.Y + dy));
            else if (s.Mapper == SquareTowerMapper)
                for (int dx = -3; dx <= 2; dx++) for (int dy = -3; dy <= 2; dy++) occupied.Add(P5Key(s.X + dx, s.Y + dy));
            else if (s.Mapper == StairMapper)
            {
                int sdx = Math.Sign(s.EndX - s.X), sdy = Math.Sign(s.EndY - s.Y);
                for (int step = 0; step <= 5; step++) occupied.Add(P5Key(s.X + step * sdx, s.Y + step * sdy));
            }
        }
        var gateSite = plan.Sites.First(s => IsStoneGateMapper(s.Mapper));
        int gnx, gny; plan.GateDirection(gateSite, out gnx, out gny);
        int bfsStart = P5Key(gateSite.X - gnx * 4, gateSite.Y - gny * 4);
        var visited = new HashSet<int> { bfsStart };
        var q = new Queue<int>(); q.Enqueue(bfsStart);
        while (q.Count > 0 && visited.Count < 16000)
        {
            int cur = q.Dequeue(), cx = cur / 800, cy = cur % 800;
            foreach (int[] d in new[] { new[] { -1, 0 }, new[] { 1, 0 }, new[] { 0, -1 }, new[] { 0, 1 } })
            {
                int nx = cx + d[0], ny = cy + d[1], nk = P5Key(nx, ny);
                if (visited.Contains(nk) || occupied.Contains(nk) || !plan.ContainsInterior(nx, ny, 0)) continue;
                if (read(nx, ny).structure_layer != 0) continue;
                visited.Add(nk); q.Enqueue(nk);
            }
        }
        foreach (var st in plan.Sites.Where(s => s.Mapper == StairMapper))
        {
            int sdx = Math.Sign(st.EndX - st.X), sdy = Math.Sign(st.EndY - st.Y);
            int footX = st.EndX + sdx, footY = st.EndY + sdy;
            RequireP5(visited.Contains(P5Key(footX, footY)),
                "Every Tier B outpost stair ground landing (" + footX + "," + footY + ") must be reachable on the final occupied layout");
        }

        // --- ConstrainedFallback: narrow canyon cliffs around remote cluster (< 4 Lookout sites fit) ---
        var canyonTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> canyonRead = (x, y) => { E.LogicDebugInfo v; return canyonTiles.TryGetValue(P5Key(x, y), out v) ? v : P5Open(); };
        PaintP5Building(canyonTiles, keep, 7);
        var cMine1 = new Building { Id = 31, Owner = 1, Type = IronMine, X = 290, Y = 200 };
        var cMine2 = new Building { Id = 32, Owner = 1, Type = Quarry, X = 295, Y = 200 };
        PaintP5Building(canyonTiles, cMine1, 4);
        PaintP5Building(canyonTiles, cMine2, 6);
        // Narrow box canyon cliffs on N, S, and E extending 45 tiles out, leaving only a 14-tile west throat
        // around the mines so < 4 Lookout towers can possibly fit (true ConstrainedFallback geometry!).
        for (int x = 250; x <= 350; x++)
        {
            for (int y = 150; y <= 193; y++) canyonTiles[P5Key(x, y)] = P5Cliff();
            for (int y = 208; y <= 250; y++) canyonTiles[P5Key(x, y)] = P5Cliff();
        }
        for (int x = 304; x <= 350; x++)
            for (int y = 192; y <= 209; y++) canyonTiles[P5Key(x, y)] = P5Cliff();

        var canyonBuildings = new List<Building> { keep, enemyKeep, cMine1, cMine2 };
        var canyonR1 = CreateP5BoxRing(1, keep, 178, 224, 178, 224, 224, 200, GateEastWestMapper, canyonTiles, canyonBuildings, sealedRing: true);

        Phase5OrderSink fbSink;
        var fbCap = CreatePhase5Captain("The Copper Rider", keep, enemyKeep, canyonRead, out fbSink);
        fbCap.shared = canyonR1;
        fbCap.ringStage = 1;
        var richHud = MakePhase5Hud(gold: 3000, food: 90, stone: 350);
        fbCap.SurveyResourcePerimeter(20000, &richHud, new List<Building> { keep, cMine1, cMine2 }, canyonBuildings, new List<Soldier>());
        RequireP5(fbCap.resourcePerimeter == null && fbCap.resourceOutpostFallback && fbCap.ResourceOutpostStatus == OutpostRecipeStatus.ConstrainedFallback,
            "Canyon cluster fitting <4 Lookouts must trigger ConstrainedFallback instead of committing partial Tier B outpost");

        // --- ConstrainedFallback Case B: shelf with valid contour + haul gate where < 2 towers fit ---
        // Surround the cluster on N, E, S with cliffs right outside rad=14 (so ONLY a tight west built wall
        // exists — enough for a haul gate and at most 1 tower, failing the >= 2 total tower threshold!).
        var shelfTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> shelfRead = (x, y) => { E.LogicDebugInfo v; return shelfTiles.TryGetValue(P5Key(x, y), out v) ? v : P5Open(); };
        PaintP5Building(shelfTiles, keep, 7);
        var sMine1 = new Building { Id = 33, Owner = 1, Type = IronMine, X = 290, Y = 198 };
        var sMine2 = new Building { Id = 34, Owner = 1, Type = Quarry, X = 295, Y = 200 };
        PaintP5Building(shelfTiles, sMine1, 4);
        PaintP5Building(shelfTiles, sMine2, 6);
        for (int x = 250; x <= 345; x++)
        {
            for (int y = 150; y <= 191; y++) shelfTiles[P5Key(x, y)] = P5Cliff();
            for (int y = 208; y <= 250; y++) shelfTiles[P5Key(x, y)] = P5Cliff();
        }
        for (int x = 303; x <= 345; x++)
            for (int y = 191; y <= 208; y++) shelfTiles[P5Key(x, y)] = P5Cliff();
        var shelfBuildings = new List<Building> { keep, enemyKeep, sMine1, sMine2 };
        var shelfR1 = CreateP5BoxRing(1, keep, 178, 224, 178, 224, 224, 200, GateEastWestMapper, shelfTiles, shelfBuildings, sealedRing: true);
        TeamEnclosure.OutpostBlueprintInfo shelfInfo;
        HashSet<int> shelfRoads;
        var shelfPlan = TeamEnclosure.PlanResourceOutpost(keep, new List<Building> { sMine1, sMine2 }, enemyKeep,
            shelfBuildings, shelfRead, new[] { shelfR1 }, out shelfInfo, out shelfRoads);
        RequireP5(shelfPlan == null && shelfInfo != null && shelfInfo.Status == OutpostRecipeStatus.ConstrainedFallback &&
            shelfInfo.GateCount >= 1 && !TeamEnclosure.MeetsOutpostTowerMinimum(shelfInfo.LookoutCount, shelfInfo.SquareCount),
            "Shelf with haul gate fitting < 2 towers must return null with ConstrainedFallback (g=" +
            (shelfInfo == null ? -1 : shelfInfo.GateCount) + ", lk=" + (shelfInfo == null ? -1 : shelfInfo.LookoutCount) +
            ", sq=" + (shelfInfo == null ? -1 : shelfInfo.SquareCount) +
            ", reason=" + (shelfInfo == null ? "null" : shelfInfo.Reason) + ")");

        // Verify Tier A activates immediately under ConstrainedFallback!
        fbCap.counts[MercenaryPost] = 1; fbCap.counts[EngineersGuild] = 1;
        fbCap.RunFrontierShields(20100, new List<Soldier>(), new List<Soldier>(), canyonBuildings, &richHud);
        RequireP5(fbCap.tierAPatrolActive && fbCap.tierAPatrolTargetPairs >= 4 && fbCap.tierAPatrolTargetPairs <= 6,
            "ConstrainedFallback must hand remote cluster defense back to Tier A 1:1 Horse+Shield patrol");
    }

    // =========================================================================
    // 4. Tier A -> Tier B Economic Thresholds, Clearance FSM Gating & Release
    // =========================================================================
    private static void CheckTierAToTierBGraduationClearanceGatingAndRelease()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo v; return tiles.TryGetValue(P5Key(x, y), out v) ? v : P5Open(); };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 540, Y = 200 };
        var mine1 = new Building { Id = 41, Owner = 1, Type = IronMine, X = 290, Y = 198 };
        var mine2 = new Building { Id = 42, Owner = 1, Type = Quarry, X = 295, Y = 203 };
        var merc = new Building { Id = 43, Owner = 1, Type = MercenaryPost, X = 190, Y = 200 };
        var engGuild = new Building { Id = 44, Owner = 1, Type = EngineersGuild, X = 190, Y = 210 };
        PaintP5Building(tiles, keep, 7);
        PaintP5Building(tiles, mine1, 4);
        PaintP5Building(tiles, mine2, 6);

        var buildings = new List<Building> { keep, enemyKeep, mine1, mine2, merc, engGuild };
        var unsealedR1 = CreateP5BoxRing(1, keep, 178, 224, 178, 224, 224, 200, GateEastWestMapper, tiles, buildings, sealedRing: false);

        Phase5OrderSink sink;
        var cap = CreatePhase5Captain("The Copper Rider", keep, enemyKeep, read, out sink);
        cap.shared = unsealedR1;
        cap.ringStage = 1;
        var own = new List<Building> { keep, mine1, mine2, merc, engGuild };

        // 4A. Unsealed Ring 1 -> Tier B MUST wait regardless of wealth!
        var richHud = MakePhase5Hud(gold: 3000, food: 90, stone: 350);
        cap.SurveyResourcePerimeter(20000, &richHud, own, buildings, new List<Soldier>());
        RequireP5(cap.resourcePerimeter == null, "Unsealed Ring 1 must block Tier B outpost");

        // Seal Ring 1
        var sealedR1 = CreateP5BoxRing(1, keep, 178, 224, 178, 224, 224, 200, GateEastWestMapper, tiles, buildings, sealedRing: true);
        cap.shared = sealedR1;

        // 4B. Gold < 2200 -> Tier B blocked!
        var lowGold = MakePhase5Hud(gold: 2199, food: 80, stone: 350);
        cap.nextResourceSurvey = 0;
        cap.SurveyResourcePerimeter(20100, &lowGold, own, buildings, new List<Soldier>());
        RequireP5(cap.resourcePerimeter == null, "Gold < 2200 must block Tier B outpost");
        int bill = cap.resourceOutpostLastBill;
        RequireP5(bill > 80, "Survey must record computed stone bill (" + bill + ")");

        // 4C. Food < 65 -> Tier B blocked!
        var lowFood = MakePhase5Hud(gold: 2500, food: 64, stone: bill + 60);
        cap.nextResourceSurvey = 0;
        cap.SurveyResourcePerimeter(20200, &lowFood, own, buildings, new List<Soldier>());
        RequireP5(cap.resourcePerimeter == null, "Food < 65 must block Tier B outpost");

        // 4D. Stone < bill + 40 -> Tier B blocked!
        var lowStone = MakePhase5Hud(gold: 2500, food: 70, stone: bill + 39);
        cap.nextResourceSurvey = 0;
        cap.SurveyResourcePerimeter(20300, &lowStone, own, buildings, new List<Soldier>());
        RequireP5(cap.resourcePerimeter == null, "Stone < bill + 40 must block Tier B outpost");

        // 4E. Enemy camping cluster -> Phase 1 Clearance FSM blocks Tier B through Contested + 300t VerifyClear!
        var exactHud = MakePhase5Hud(gold: 2200, food: 65, stone: bill + 40);
        var camper = new Soldier { Id = 601, Serial = 6001, Owner = 2, Type = Swordsman, X = 292, Y = 200, Health = 1000, MaxHealth = 1000 };
        cap.nextResourceSurvey = 0;
        cap.SurveyResourcePerimeter(20400, &exactHud, own, buildings, new List<Soldier> { camper });
        RequireP5(cap.resourcePerimeter == null, "Contested remote cluster must be blocked by Phase 1 Clearance FSM");

        // Enemy departs -> enters VerifyClear (300t) -> STILL blocked at +150t!
        cap.nextResourceSurvey = 0;
        cap.SurveyResourcePerimeter(20500, &exactHud, own, buildings, new List<Soldier>());
        RequireP5(cap.resourcePerimeter == null, "Remote cluster in 300t VerifyClear must still wait before Tier B commits");
        cap.nextResourceSurvey = 0;
        cap.SurveyResourcePerimeter(20650, &exactHud, own, buildings, new List<Soldier>());
        RequireP5(cap.resourcePerimeter == null, "Remote cluster at +150t VerifyClear (< 300t) must still wait");

        // At +300t after VerifyClear started -> Clearance FSM transitions to Clear -> Tier B commits FullRecipe!
        cap.nextResourceSurvey = 0;
        cap.SurveyResourcePerimeter(20850, &exactHud, own, buildings, new List<Soldier>());
        RequireP5(cap.resourcePerimeter != null && cap.ResourceOutpostStatus == OutpostRecipeStatus.FullRecipe,
            "Cleared remote cluster with Ring 1 sealed, gold>=2200, food>=65, stone>=bill+40 must commit FullRecipe Tier B outpost");

        // 4F. Build order: haul gates first, and Tier A patrol stays active while outpost builds, then RELEASES once standing & manned!
        var patrolOurs = new List<Soldier>();
        for (int i = 0; i < 4; i++)
        {
            patrolOurs.Add(new Soldier { Id = 700 + i, Serial = (uint)(7000 + i), Owner = 1, Type = Horse, X = 260, Y = 195 + i * 3, Health = 1000, MaxHealth = 1000 });
            patrolOurs.Add(new Soldier { Id = 800 + i, Serial = (uint)(8000 + i), Owner = 1, Type = PortableShield, X = 261, Y = 195 + i * 3, Health = 1000, MaxHealth = 1000 });
            patrolOurs.Add(new Soldier { Id = 900 + i, Serial = (uint)(9000 + i), Owner = 1, Type = Engineer, X = 261, Y = 195 + i * 3, Health = 1000, MaxHealth = 1000 });
        }
        cap.activeOrder = null;
        cap.RunFrontierShields(20900, patrolOurs, new List<Soldier>(), buildings, &exactHud);
        RequireP5(cap.PatrolShieldByRider.Count == 4 && cap.tierAPatrolActive,
            "Tier A patrol must stay active covering cluster while Tier B outpost is still under construction");

        // First BuildFrontierResourcePerimeter build order must be a haul gate!
        cap.nextResourceBuild = 0;
        sink.Clear();
        bool builtGate = cap.BuildFrontierResourcePerimeter(20940, &exactHud, own, buildings, new List<Soldier>());
        RequireP5(builtGate && sink.MapActions.Count > 0 && IsStoneGateMapper(sink.MapActions[0][0]),
            "BuildFrontierResourcePerimeter must construct haul gates first");

        // Now complete the entire Tier B outpost physically: haul gates, walls, 4-5 Lookouts + 1 Square + stairs,
        // mount & crew the Square Tower Ballista, and man every tower with ARCHER/XBOWMAN!
        int nextBldId = 500;
        var outpostTowers = new List<Building>();
        Building outpostSquare = null;
        foreach (var s in cap.resourcePerimeter.Sites)
        {
            if (s.Mapper == WallMapper)
                tiles[P5Key(s.X, s.Y)] = P5Wall(1);
            else if (s.Mapper == StairMapper)
            {
                int sdx = Math.Sign(s.EndX - s.X), sdy = Math.Sign(s.EndY - s.Y);
                for (int step = 0; step <= 5; step++)
                    tiles[P5Key(s.X + step * sdx, s.Y + step * sdy)] = P5Stair(1);
            }
            else if (IsStoneGateMapper(s.Mapper))
            {
                var g = new Building { Id = nextBldId++, Owner = 1, Type = InnerGate, X = s.X - 2, Y = s.Y - 2 };
                buildings.Add(g);
                PaintP5Gate(tiles, g, s.Mapper == GateEastWestMapper);
            }
            else if (s.Mapper == LookoutTowerMapper)
            {
                var lk = new Building { Id = nextBldId++, Owner = 1, Type = LookoutTower, X = s.X - 1, Y = s.Y - 1 };
                buildings.Add(lk);
                PaintP5Building(tiles, lk, 3, elevated: true);
                outpostTowers.Add(lk);
            }
            else if (s.Mapper == SquareTowerMapper)
            {
                var sq = new Building { Id = nextBldId++, Owner = 1, Type = SquareTower, X = s.X - 3, Y = s.Y - 3 };
                buildings.Add(sq);
                PaintP5Building(tiles, sq, 6, elevated: true);
                outpostTowers.Add(sq);
                outpostSquare = sq;
            }
        }
        RequireP5(outpostSquare != null && outpostTowers.Count >= 5, "Completed Tier B outpost must have >=4 Lookouts + 1 Square");

        // Still unmanned -> Tier A must NOT release prematurely!
        cap.activeOrder = null;
        cap.RunFrontierShields(21000, patrolOurs, new List<Soldier>(), buildings, &exactHud);
        RequireP5(cap.PatrolShieldByRider.Count == 4, "Standing but unmanned Tier B outpost must NOT release Tier A yet");

        // Add manned Ballista on Square Tower + ranged garrison on all outpost towers -> Tier A MUST release back to main army!
        var ballista = new Soldier { Id = 1200, Serial = 12000, Owner = 1, Type = MountedBallista, X = outpostSquare.X + 3, Y = outpostSquare.Y + 3, Health = 1000, MaxHealth = 1000, Elevation = 90 };
        patrolOurs.Add(ballista);
        patrolOurs.Add(new Soldier { Id = 1201, Serial = 12001, Owner = 1, Type = Engineer, X = outpostSquare.X + 3, Y = outpostSquare.Y + 3, Health = 1000, MaxHealth = 1000, Elevation = 90 });
        patrolOurs.Add(new Soldier { Id = 1202, Serial = 12002, Owner = 1, Type = Engineer, X = outpostSquare.X + 3, Y = outpostSquare.Y + 3, Health = 1000, MaxHealth = 1000, Elevation = 90 });
        int garrId = 1300;
        foreach (var tw in outpostTowers)
        {
            int count = tw.Type == SquareTower ? 4 : 2;
            for (int k = 0; k < count; k++)
                patrolOurs.Add(new Soldier { Id = garrId, Serial = (uint)(13000 + garrId++), Owner = 1, Type = Archer, X = tw.X + 1, Y = tw.Y + 1, Health = 1000, MaxHealth = 1000, Elevation = 90 });
        }

        cap.activeOrder = null;
        cap.RunFrontierShields(21100, patrolOurs, new List<Soldier>(), buildings, &exactHud);
        RequireP5(cap.resourceOutpostManned && !cap.tierAPatrolActive &&
            cap.PatrolShieldByRider.Count == 0 && cap.PatrolRiderByShield.Count == 0 && cap.resourcePatrol.Count == 0,
            "Once Tier B fortified outpost is standing & manned, Tier A patrol must be released back to main army");
        RequireP5(cap.RiderAvailable(patrolOurs[0]), "Released Tier A horse archer must immediately return to RiderAvailable/main army");
    }

    // =========================================================================
    // 5. TowerBattery Crew Cap 70 -> 120, Outpost Ballista Mount, & ARCHER->XBOWMAN
    // =========================================================================
    private static void CheckTowerBatteryCrewCap120AndOutpostArchersToXbowsManning()
    {
        RequireP5(TowerBatteryCrewLookupRange == 120, "TowerBattery crew lookup cap must be raised to 120 (got " + TowerBatteryCrewLookupRange + ")");

        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo v; return tiles.TryGetValue(P5Key(x, y), out v) ? v : P5Open(); };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 540, Y = 200 };
        var granary = new Building { Id = 3, Owner = 1, Type = Granary, X = 195, Y = 200 };
        var market = new Building { Id = 4, Owner = 1, Type = Market, X = 195, Y = 206 };
        var barracks = new Building { Id = 5, Owner = 1, Type = StoneBarracks, X = 190, Y = 200 };
        var armoury = new Building { Id = 6, Owner = 1, Type = Armoury, X = 190, Y = 208 };
        var engGuild = new Building { Id = 7, Owner = 1, Type = EngineersGuild, X = 190, Y = 214 };

        // Remote Tier B outpost Square Tower at distance 105 from home (> old 70 cap, <= new 120 cap!)
        var outpostSq = new Building { Id = 50, Owner = 1, Type = SquareTower, X = 302, Y = 197 };
        var outpostLk = new Building { Id = 51, Owner = 1, Type = LookoutTower, X = 295, Y = 190 };
        PaintP5Building(tiles, keep, 7);
        PaintP5Building(tiles, outpostSq, 6, elevated: true);
        PaintP5Building(tiles, outpostLk, 3, elevated: true);
        tiles[P5Key(outpostSq.X - 1, outpostSq.Y + 2)] = P5Stair(1);
        tiles[P5Key(outpostLk.X - 1, outpostLk.Y + 1)] = P5Stair(1);

        var buildings = new List<Building> { keep, enemyKeep, granary, market, barracks, armoury, engGuild, outpostSq, outpostLk };
        var outpostPlan = CreateP5BoxRing(0, keep, 280, 320, 180, 220, 280, 200, GateEastWestMapper, tiles, buildings, sealedRing: false);
        outpostPlan.Sites.Add(new TeamEnclosure.Site { X = outpostSq.X + 3, Y = outpostSq.Y + 3, Mapper = SquareTowerMapper });
        outpostPlan.Sites.Add(new TeamEnclosure.Site { X = outpostLk.X + 1, Y = outpostLk.Y + 1, Mapper = LookoutTowerMapper });

        Phase5OrderSink sink;
        var cap = CreatePhase5Captain("The Copper Rider", keep, enemyKeep, read, out sink);
        cap.resourcePerimeter = outpostPlan;
        cap.counts[Granary] = 1; cap.counts[Market] = 1; cap.counts[StoneBarracks] = 1;
        cap.counts[Armoury] = 1; cap.counts[EngineersGuild] = 1;
        cap.counts[LookoutTower] = 6; cap.counts[SquareTower] = 2; // home + outpost towers -> slots > 18!
        RequireP5(cap.StandingTowerGarrisonSlots() > 18,
            "StandingTowerGarrisonSlots must expand past 18 when Tier B outpost stands (got " + cap.StandingTowerGarrisonSlots() + ")");

        // 5A. Even with 2 existing home Ballistas, outpost Square Tower MUST mount MAPPER_BALLISTA (never Mangonel)!
        var existingBal1 = new Soldier { Id = 10, Serial = 100, Owner = 1, Type = MountedBallista, X = 210, Y = 200, Health = 1000, MaxHealth = 1000 };
        var existingBal2 = new Soldier { Id = 11, Serial = 101, Owner = 1, Type = MountedBallista, X = 210, Y = 210, Health = 1000, MaxHealth = 1000 };
        var mountOurs = new List<Soldier> { existingBal1, existingBal2 };
        var hud = MakePhase5Hud(gold: 800, food: 60, stone: 40);
        int mx, my; Enums.eMappers mapper; string reason;
        bool canMount = cap.CanMountTowerArtillery(30000, outpostSq, mountOurs, new List<Soldier>(), buildings, &hud, out mx, out my, out mapper, out reason);
        RequireP5(canMount && mapper == Enums.eMappers.MAPPER_BALLISTA,
            "Tier B outpost Square Tower must mount MAPPER_BALLISTA (canMount=" + canMount + ", mapper=" + mapper + ", reason=" + reason + ")");

        // 5B. Crew lookup cap 70 -> 120:
        //   - Engineers at distance 125 (> 120) must NOT be dispatched.
        //   - Engineers at distance 105 (between 70 and 120) MUST be dispatched to crew outpost Ballista!
        var remoteBal = new Soldier { Id = 20, Serial = 200, Owner = 1, Type = MountedBallista, X = outpostSq.X + 3, Y = outpostSq.Y + 3, Health = 1000, MaxHealth = 1000 };
        var tooFarEng1 = new Soldier { Id = 21, Serial = 201, Owner = 1, Type = Engineer, X = remoteBal.X - 125, Y = remoteBal.Y, Health = 1000, MaxHealth = 1000 };
        var tooFarEng2 = new Soldier { Id = 22, Serial = 202, Owner = 1, Type = Engineer, X = remoteBal.X - 125, Y = remoteBal.Y + 1, Health = 1000, MaxHealth = 1000 };
        cap.activeOrder = null;
        bool crewedTooFar = cap.RunTowerBattery(30100, new List<Soldier> { remoteBal, tooFarEng1, tooFarEng2 }, new List<Soldier>(), buildings, &hud, true);
        RequireP5(!crewedTooFar, "Engineers beyond 120 tiles (dist 125) must NOT be dispatched");

        var engAt105a = new Soldier { Id = 23, Serial = 203, Owner = 1, Type = Engineer, X = remoteBal.X - 105, Y = remoteBal.Y, Health = 1000, MaxHealth = 1000 };
        var engAt105b = new Soldier { Id = 24, Serial = 204, Owner = 1, Type = Engineer, X = remoteBal.X - 105, Y = remoteBal.Y + 1, Health = 1000, MaxHealth = 1000 };
        cap.activeOrder = null;
        bool crewedAt105 = cap.RunTowerBattery(30200, new List<Soldier> { remoteBal, engAt105a, engAt105b }, new List<Soldier>(), buildings, &hud, true);
        RequireP5(crewedAt105 && cap.orderName == "Crew tower ballista",
            "Engineers at distance 105 (<= 120 cap) must be dispatched to crew remote outpost Ballista (got " + cap.orderName + ")");

        // 5C. Outpost tower manning: ARCHER mans empty outpost Lookout first, then rotates ARCHER -> XBOWMAN!
        var archers = new List<Soldier>();
        for (int i = 0; i < 4; i++)
            archers.Add(new Soldier { Id = 300 + i, Serial = (uint)(3000 + i), Owner = 1, Type = Archer, X = 210, Y = 200 + i, Health = 1000, MaxHealth = 1000 });
        cap.activeOrder = null;
        cap.nextLayerStaff = 0;
        bool staffedArchers = cap.LayerStaff(30300, archers, new List<Soldier>(), new List<Building> { keep, outpostLk });
        RequireP5(staffedArchers && cap.orderName == "Castle layer garrison" && cap.orderX == outpostLk.X + 1 && cap.orderY == outpostLk.Y + 1,
            "LayerStaff must man remote Tier B outpost towers with early ARCHERs (got " + cap.orderName + ")");

        // Put 3 ARCHERs on the Lookout roof + 1 free XBOWMAN -> LayerStaff rotates ARCHER -> XBOWMAN!
        var rotationTroops = new List<Soldier> {
            new Soldier { Id = 310, Serial = 3100, Owner = 1, Type = Archer, X = outpostLk.X + 1, Y = outpostLk.Y + 1, Health = 1000, MaxHealth = 1000, Elevation = 90 },
            new Soldier { Id = 311, Serial = 3101, Owner = 1, Type = Archer, X = outpostLk.X + 1, Y = outpostLk.Y + 1, Health = 1000, MaxHealth = 1000, Elevation = 90 },
            new Soldier { Id = 312, Serial = 3102, Owner = 1, Type = Archer, X = outpostLk.X + 1, Y = outpostLk.Y + 1, Health = 1000, MaxHealth = 1000, Elevation = 90 },
            new Soldier { Id = 313, Serial = 3103, Owner = 1, Type = Crossbowman, X = 210, Y = 200, Health = 1000, MaxHealth = 1000 }
        };
        cap.activeOrder = null;
        cap.nextLayerStaff = 0;
        bool upgradedXbow = cap.LayerStaff(30400, rotationTroops, new List<Soldier>(), new List<Building> { keep, outpostLk });
        RequireP5(upgradedXbow && cap.orderName == "Castle layer upgrade" && cap.orderX == outpostLk.X + 1 && cap.orderY == outpostLk.Y + 1,
            "LayerStaff must rotate outpost tower garrison ARCHER -> XBOWMAN (got " + cap.orderName + ")");
    }

    // =========================================================================
    // 6. End-to-End Live Maneuver() Regression Checks:
    //    (6A) MeleeBreakout: Riders() kites on tick 0, pair preserved while
    //         RiderManeuverReserved strips rider on tick 1, shield pulls 12-16,
    //         retreating non-patrol cavalry NOT hijacked, and > 20 re-binds cleanly.
    //    (6B) Tier B Graduation Release through live Maneuver() when Strategy.cs:136
    //         strips all outpost roof shooters from ours.
    //    (6C) Build order TowerAccess landing wall strictly before StairMapper on
    //         east/south outpost towers (stair.X < landing.X), and TeamRelief
    //         never hijacking resourcePatrol Tier A riders.
    // =========================================================================
    private static void CheckLiveManeuverBreakoutAndTierBGraduationRelease()
    {
        // --- 6A: Live Maneuver() MeleeBreakout preservation, shield pull & re-bind ---
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo v; return tiles.TryGetValue(P5Key(x, y), out v) ? v : P5Open(); };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 540, Y = 200 };
        var mine1 = new Building { Id = 61, Owner = 1, Type = IronMine, X = 290, Y = 198 };
        var mine2 = new Building { Id = 62, Owner = 1, Type = Quarry, X = 295, Y = 203 };
        var merc = new Building { Id = 63, Owner = 1, Type = MercenaryPost, X = 190, Y = 200 };
        var engGuild = new Building { Id = 64, Owner = 1, Type = EngineersGuild, X = 190, Y = 210 };
        PaintP5Building(tiles, keep, 7);
        PaintP5Building(tiles, mine1, 4);
        PaintP5Building(tiles, mine2, 6);

        var buildings = new List<Building> { keep, enemyKeep, mine1, mine2, merc, engGuild };
        var sealedR1 = CreateP5BoxRing(1, keep, 178, 224, 178, 224, 224, 200, GateEastWestMapper, tiles, buildings, sealedRing: true);

        Phase5OrderSink sink;
        var cap = CreatePhase5Captain("The Copper Rider", keep, enemyKeep, read, out sink);
        cap.shared = sealedR1;
        cap.ringStage = 1;
        cap.enemyLord = new Soldier { Id = 990, Serial = 9900, Owner = 2, Type = LordChimp, X = 543, Y = 203, Health = 4000, MaxHealth = 4000 };
        cap.counts[MercenaryPost] = 1;
        cap.counts[EngineersGuild] = 1;
        var hud = MakePhase5Hud(gold: 900, food: 50, stone: 30);

        // Pair 1 at remote cluster approach + an unpaired retreating non-patrol rider & spare crewed shield.
        var rider1 = new Soldier { Id = 101, Serial = 11001, Owner = 1, Type = Horse, X = 269, Y = 200, Health = 1000, MaxHealth = 1000 };
        var shield1 = new Soldier { Id = 201, Serial = 12001, Owner = 1, Type = PortableShield, X = 270, Y = 200, Health = 1000, MaxHealth = 1000 };
        var eng1 = new Soldier { Id = 301, Serial = 13001, Owner = 1, Type = Engineer, X = 270, Y = 200, Health = 1000, MaxHealth = 1000 };
        var nonPatrolRider = new Soldier { Id = 102, Serial = 11002, Owner = 1, Type = Horse, X = 240, Y = 215, Health = 1000, MaxHealth = 1000 };
        var spareShield = new Soldier { Id = 202, Serial = 12002, Owner = 1, Type = PortableShield, X = 241, Y = 215, Health = 1000, MaxHealth = 1000 };
        var spareEng = new Soldier { Id = 302, Serial = 13002, Owner = 1, Type = Engineer, X = 241, Y = 215, Health = 1000, MaxHealth = 1000 };

        // Reserve nonPatrolRider with an active retreat RiderMove BEFORE pairing so Reconcile must not hijack it!
        cap.riderMoves.Add(new RiderMove {
            X = 225, Y = 215, Started = 5200, LastProgress = 5200, Retreat = true,
            Starts = new Dictionary<uint, int> { { nonPatrolRider.Serial, 15 } },
            Bests = new Dictionary<uint, int> { { nonPatrolRider.Serial, 15 } }
        });
        cap.riderReady[nonPatrolRider.Serial] = 5600;

        // First Establish Pair 1 via live Maneuver() with ranged foe <= 34 (no melee yet).
        var enemyArcher = new Soldier { Id = 501, Serial = 15001, Owner = 2, Type = Archer, X = 300, Y = 200, Health = 1000, MaxHealth = 1000 };
        var troops = new List<Soldier> { rider1, shield1, eng1, nonPatrolRider, spareShield, spareEng };
        cap.activeOrder = null;
        cap.Maneuver(5250, troops, new List<Soldier> { enemyArcher }, buildings, &hud);
        RequireP5(cap.PatrolShieldByRider.Count == 1 && cap.PatrolShieldByRider[rider1.Serial] == shield1.Serial &&
            cap.PatrolRiderByShield[shield1.Serial] == rider1.Serial,
            "Live Maneuver() must pair rider1 <-> shield1 1:1");
        RequireP5(!cap.PatrolShieldByRider.ContainsKey(nonPatrolRider.Serial),
            "Live Maneuver() must NOT hijack a retreating RiderManeuverReserved non-patrol rider into a new Tier A pair");

        // Now enemy swordsman closes to dist 11 (< 14) -> MeleeBreakout!
        var enemySword = new Soldier { Id = 502, Serial = 15002, Owner = 2, Type = Swordsman, X = shield1.X + 11, Y = shield1.Y, Health = 1000, MaxHealth = 1000 };
        var meleeFoes = new List<Soldier> { enemyArcher, enemySword };
        cap.PatrolPairs[rider1.Serial].NextShieldOrderTick = 0;
        cap.activeOrder = null;

        // Tick 0: RefreshTierAPatrolBreakouts enters MeleeBreakout, Strategy.cs:128 emergency Riders() fires Mounted retreat & returns early.
        cap.Maneuver(5300, troops, meleeFoes, buildings, &hud);
        RequireP5(cap.orderName == "Mounted retreat" && cap.orderSerials.ContainsValue(rider1.Serial),
            "Live Maneuver() tick 0 on melee < 14 must dispatch Mounted retreat via emergency Riders() (got " + cap.orderName + ")");
        RequireP5(cap.RiderManeuverReserved(rider1) && cap.IsPatrolRiderInMeleeBreakout(rider1.Serial) &&
            cap.PatrolPairs[rider1.Serial].State == PatrolPairState.MeleeBreakout,
            "Rider1 must be RiderManeuverReserved and in MeleeBreakout after tick 0");

        // Tick 1 (next orderPhase == 0 tick while RiderManeuverReserved(rider1) == true and Strategy.cs:130 strips rider1 from ours!):
        // Pair MUST remain intact, rider1 stays in resourcePatrol, and shield1 MUST receive its 12-16 tile breakout pull!
        cap.activeOrder = null;
        cap.Maneuver(5320, troops, meleeFoes, buildings, &hud);
        RequireP5(cap.PatrolShieldByRider.ContainsKey(rider1.Serial) && cap.PatrolShieldByRider[rider1.Serial] == shield1.Serial &&
            cap.PatrolRiderByShield[shield1.Serial] == rider1.Serial && cap.resourcePatrol.Contains(rider1.Serial),
            "Live Maneuver() tick 1 while RiderManeuverReserved(rider1)==true must preserve 1:1 pair and resourcePatrol membership");
        RequireP5(!cap.PatrolShieldByRider.ContainsKey(nonPatrolRider.Serial),
            "Retreating non-patrol cavalry must still never be hijacked into a new Tier A pair");
        RequireP5(cap.orderName == "Patrol shield breakout pull" && cap.orderSerials.ContainsValue(shield1.Serial),
            "Live Maneuver() tick 1 must issue 12-16 tile breakout pull for paired shield (got " + cap.orderName + ")");
        int livePullDist = TierAPatrolPolicy.Chebyshev(shield1.X, shield1.Y, cap.orderX, cap.orderY);
        RequireP5(livePullDist >= TierAPatrolPolicy.BreakoutShieldPullMin && livePullDist <= TierAPatrolPolicy.BreakoutShieldPullMax &&
            TierAPatrolPolicy.Chebyshev(cap.orderX, cap.orderY, enemySword.X, enemySword.Y) >
            TierAPatrolPolicy.Chebyshev(shield1.X, shield1.Y, enemySword.X, enemySword.Y),
            "Live Maneuver() shield breakout pull must retreat 12-16 tiles away from melee (got dist=" + livePullDist + ")");

        // Move shield1 to its pulled spot and rider1 partway along its retreat (still > 3 tiles from retreat target
        // so RiderManeuverReserved stays active until MeleeBreakout exits!); enemySword backs to dist 26 (> 20)
        // while enemyArcher stays within ranged <= 34 -> clean re-bind into AnchorSkirmish!
        shield1.X = cap.orderX; shield1.Y = cap.orderY; eng1.X = cap.orderX; eng1.Y = cap.orderY;
        rider1.X = shield1.X + 2; rider1.Y = shield1.Y;
        enemyArcher.X = shield1.X + 28;
        enemySword.X = shield1.X + 26;
        cap.PatrolPairs[rider1.Serial].NextShieldOrderTick = 0;
        cap.PatrolPairs[rider1.Serial].NextRiderOrderTick = 0;
        cap.activeOrder = null;
        cap.Maneuver(5450, troops, meleeFoes, buildings, &hud);
        RequireP5(cap.PatrolShieldByRider[rider1.Serial] == shield1.Serial &&
            cap.PatrolPairs[rider1.Serial].State == PatrolPairState.AnchorSkirmish &&
            !cap.IsPatrolRiderInMeleeBreakout(rider1.Serial) && !cap.RiderManeuverReserved(rider1),
            "Live Maneuver() when melee > 20 must cleanly re-bind pair into AnchorSkirmish and clear stale RiderMove");

        // --- 6C (Part 1): TeamRelief must NOT hijack resourcePatrol Tier A riders when ally genuinely needs relief ---
        var allyKeep = new Building { Id = 77, Owner = 3, Type = 41, X = 120, Y = 200 };
        var reliefBuildings = new List<Building>(buildings) { allyKeep };
        cap.alliedLords.Add(3);
        cap.allyDefenses[3] = new AllyDefenses { Helping = true };
        var reliefHud = hud;
        reliefHud.lord_alive[0] = 1;
        reliefHud.lord_alive[2] = 1;
        reliefHud.teams[0] = 1;
        reliefHud.teams[2] = 1;
        var reliefFoes = new List<Soldier>();
        for (int i = 0; i < 8; i++)
            reliefFoes.Add(new Soldier { Id = 700 + i, Serial = (uint)(17000 + i), Owner = 2, Type = Swordsman, X = 130 + i, Y = 200, Health = 1000, MaxHealth = 1000 });
        var reliefTroops = new List<Soldier>(troops);
        for (int i = 0; i < 14; i++)
            reliefTroops.Add(new Soldier { Id = 750 + i, Serial = (uint)(17500 + i), Owner = 1, Type = Swordsman, X = 205, Y = 195 + (i % 6), Health = 1000, MaxHealth = 1000 });
        cap.activeOrder = null;
        cap.Maneuver(5800, reliefTroops, reliefFoes, reliefBuildings, &reliefHud);
        RequireP5(cap.reliefHomeGuard.Count > 0 && cap.reliefParty.Count > 0,
            "Test setup sanity: TeamRelief must genuinely activate and populate reliefHomeGuard + reliefParty");
        RequireP5(!cap.reliefParty.Contains(rider1.Serial) && !cap.reliefHomeGuard.Contains(rider1.Serial) &&
            cap.PatrolShieldByRider.ContainsKey(rider1.Serial),
            "Live Maneuver() TeamRelief must never hijack resourcePatrol Tier A riders into reliefParty/reliefHomeGuard");
        cap.alliedLords.Clear();
        cap.allyDefenses.Clear();
        cap.reliefParty.Clear();
        cap.reliefHomeGuard.Clear();

        // --- 6B: Live Maneuver() Tier B Graduation -> Tier A Release (with Strategy.cs:136 stripping roof shooters!) ---
        var gTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> gRead = (x, y) => { E.LogicDebugInfo v; return gTiles.TryGetValue(P5Key(x, y), out v) ? v : P5Open(); };
        var gKeep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var gEnemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 540, Y = 200 };
        var gMine1 = new Building { Id = 81, Owner = 1, Type = IronMine, X = 290, Y = 198 };
        var gMine2 = new Building { Id = 82, Owner = 1, Type = Quarry, X = 295, Y = 203 };
        var gMerc = new Building { Id = 83, Owner = 1, Type = MercenaryPost, X = 190, Y = 200 };
        var gEngGuild = new Building { Id = 84, Owner = 1, Type = EngineersGuild, X = 190, Y = 210 };
        PaintP5Building(gTiles, gKeep, 7);
        PaintP5Building(gTiles, gMine1, 4);
        PaintP5Building(gTiles, gMine2, 6);
        var gBuildings = new List<Building> { gKeep, gEnemyKeep, gMine1, gMine2, gMerc, gEngGuild };
        var gSealedR1 = CreateP5BoxRing(1, gKeep, 178, 224, 178, 224, 224, 200, GateEastWestMapper, gTiles, gBuildings, sealedRing: true);

        Phase5OrderSink gSink;
        var gCap = CreatePhase5Captain("The Copper Rider", gKeep, gEnemyKeep, gRead, out gSink);
        gCap.shared = gSealedR1;
        gCap.ringStage = 1;
        gCap.enemyLord = new Soldier { Id = 991, Serial = 9901, Owner = 2, Type = LordChimp, X = 543, Y = 203, Health = 4000, MaxHealth = 4000 };
        gCap.counts[MercenaryPost] = 1;
        gCap.counts[EngineersGuild] = 1;
        var gOwn = new List<Building> { gKeep, gMine1, gMine2, gMerc, gEngGuild };
        var richHud = MakePhase5Hud(gold: 2600, food: 80, stone: 350);

        gCap.SurveyResourcePerimeter(20000, &richHud, gOwn, gBuildings, new List<Soldier>());
        RequireP5(gCap.resourcePerimeter != null && gCap.ResourceOutpostStatus == OutpostRecipeStatus.FullRecipe,
            "Tier B live-Maneuver graduation test must survey FullRecipe outpost");

        // Establish 4 active Tier A pairs via live Maneuver() while outpost is still unbuilt.
        var gTroops = new List<Soldier>();
        for (int i = 0; i < 4; i++)
        {
            gTroops.Add(new Soldier { Id = 2100 + i, Serial = (uint)(21000 + i), Owner = 1, Type = Horse, X = 260, Y = 195 + i * 3, Health = 1000, MaxHealth = 1000 });
            gTroops.Add(new Soldier { Id = 2200 + i, Serial = (uint)(22000 + i), Owner = 1, Type = PortableShield, X = 261, Y = 195 + i * 3, Health = 1000, MaxHealth = 1000 });
            gTroops.Add(new Soldier { Id = 2300 + i, Serial = (uint)(23000 + i), Owner = 1, Type = Engineer, X = 261, Y = 195 + i * 3, Health = 1000, MaxHealth = 1000 });
        }
        gCap.activeOrder = null;
        gCap.Maneuver(20100, gTroops, new List<Soldier>(), gBuildings, &richHud);
        RequireP5(gCap.PatrolShieldByRider.Count == 4 && gCap.tierAPatrolActive,
            "Live Maneuver() must establish 4 active Tier A pairs while Tier B outpost builds");

        // --- 6C (Part 2): Build order must rank TowerAccess landing wall BEFORE StairMapper even when stair.X < landing.X ---
        // Temporarily mark haul gates standing and verify east-facing tower (stair.X < landing.X) builds TowerAccess first.
        var ordTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> ordRead = (x, y) => { E.LogicDebugInfo v; return ordTiles.TryGetValue(P5Key(x, y), out v) ? v : P5Open(); };
        var ordKeep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var ordGate = new Building { Id = 91, Owner = 1, Type = InnerGate, X = 278, Y = 198 };
        var ordTower = new Building { Id = 92, Owner = 1, Type = LookoutTower, X = 311, Y = 199 };
        PaintP5Building(ordTiles, ordKeep, 7);
        PaintP5Gate(ordTiles, ordGate, true);
        PaintP5Building(ordTiles, ordTower, 3, elevated: true);
        Phase5OrderSink ordSink;
        var ordCap = CreatePhase5Captain("The Copper Rider", ordKeep, gEnemyKeep, ordRead, out ordSink);
        ordCap.resourcePerimeter = gCap.resourcePerimeter;
        ordCap.resourceCurtain = new List<Site> {
            new Site { X = 280, Y = 200, Mapper = GateEastWestMapper, Confirmed = true },
            new Site { X = 312, Y = 200, Mapper = LookoutTowerMapper, Confirmed = true },
            new Site { X = 304, Y = 200, EndX = 309, EndY = 200, Mapper = StairMapper }, // stair.X (304) < landing.X (310)!
            new Site { X = 310, Y = 200, Mapper = WallMapper, TowerAccess = true }
        };
        var ordOwn = new List<Building> { ordKeep, ordGate, ordTower };
        ordCap.nextResourceBuild = 0;
        bool builtAccess = ordCap.BuildFrontierResourcePerimeter(20160, &richHud, ordOwn, new List<Building>(ordOwn) { gEnemyKeep }, new List<Soldier>());
        RequireP5(builtAccess && ordCap.drawing != null && ordCap.drawing.Mapper == WallMapper && ordCap.drawing.TowerAccess,
            "Outpost build order must place TowerAccess landing wall strictly before StairMapper even when stair.X < landing.X");

        // Now complete Tier B outpost physically + mount & crew Ballista + man all roofs with Archers.
        int gNextBldId = 600;
        var gOutpostTowers = new List<Building>();
        Building gOutpostSquare = null;
        foreach (var s in gCap.resourcePerimeter.Sites)
        {
            if (s.Mapper == WallMapper)
                gTiles[P5Key(s.X, s.Y)] = P5Wall(1);
            else if (s.Mapper == StairMapper)
            {
                int sdx = Math.Sign(s.EndX - s.X), sdy = Math.Sign(s.EndY - s.Y);
                for (int step = 0; step <= 5; step++)
                    gTiles[P5Key(s.X + step * sdx, s.Y + step * sdy)] = P5Stair(1);
            }
            else if (IsStoneGateMapper(s.Mapper))
            {
                var g = new Building { Id = gNextBldId++, Owner = 1, Type = InnerGate, X = s.X - 2, Y = s.Y - 2 };
                gBuildings.Add(g);
                PaintP5Gate(gTiles, g, s.Mapper == GateEastWestMapper);
            }
            else if (s.Mapper == LookoutTowerMapper)
            {
                var lk = new Building { Id = gNextBldId++, Owner = 1, Type = LookoutTower, X = s.X - 1, Y = s.Y - 1 };
                gBuildings.Add(lk);
                PaintP5Building(gTiles, lk, 3, elevated: true);
                gOutpostTowers.Add(lk);
            }
            else if (s.Mapper == SquareTowerMapper)
            {
                var sq = new Building { Id = gNextBldId++, Owner = 1, Type = SquareTower, X = s.X - 3, Y = s.Y - 3 };
                gBuildings.Add(sq);
                PaintP5Building(gTiles, sq, 6, elevated: true);
                gOutpostTowers.Add(sq);
                gOutpostSquare = sq;
            }
        }
        var gBal = new Soldier { Id = 2400, Serial = 24000, Owner = 1, Type = MountedBallista, X = gOutpostSquare.X + 3, Y = gOutpostSquare.Y + 3, Health = 1000, MaxHealth = 1000, Elevation = 90 };
        gTroops.Add(gBal);
        gTroops.Add(new Soldier { Id = 2401, Serial = 24001, Owner = 1, Type = Engineer, X = gOutpostSquare.X + 3, Y = gOutpostSquare.Y + 3, Health = 1000, MaxHealth = 1000, Elevation = 90 });
        gTroops.Add(new Soldier { Id = 2402, Serial = 24002, Owner = 1, Type = Engineer, X = gOutpostSquare.X + 3, Y = gOutpostSquare.Y + 3, Health = 1000, MaxHealth = 1000, Elevation = 90 });
        var roofShooters = new List<Soldier>();
        int gGarrId = 2500;
        foreach (var tw in gOutpostTowers)
        {
            int count = tw.Type == SquareTower ? 4 : 2;
            for (int k = 0; k < count; k++)
            {
                var shooter = new Soldier { Id = gGarrId, Serial = (uint)(25000 + gGarrId++), Owner = 1, Type = Archer, X = tw.X + 1, Y = tw.Y + 1, Health = 1000, MaxHealth = 1000, Elevation = 90 };
                gTroops.Add(shooter);
                roofShooters.Add(shooter);
            }
        }
        // Confirm Strategy.cs:136 genuinely strips every single outpost roof shooter from ours in live Maneuver()!
        var firingTowers = gBuildings.Where(b => b.Owner == gCap.seat && TeamEnclosure.Tower(b.Type)).ToList();
        RequireP5(roofShooters.All(u => CastleShooter(u) && gCap.CastleOnTower(u, firingTowers)),
            "Test setup sanity: every outpost roof shooter must match Strategy.cs:136 roof-strip predicate");

        // Call live Maneuver() — Tier A patrol MUST graduate and release all 4 pairs back to main army!
        gCap.activeOrder = null;
        gCap.Maneuver(21500, gTroops, new List<Soldier>(), gBuildings, &richHud);
        RequireP5(gCap.resourceOutpostManned && !gCap.tierAPatrolActive &&
            gCap.PatrolShieldByRider.Count == 0 && gCap.PatrolRiderByShield.Count == 0 && gCap.resourcePatrol.Count == 0,
            "Live Maneuver() must release Tier A patrol back to main army once Tier B outpost is standing & manned (even after Strategy.cs:136 strips roof shooters)");
        for (int i = 0; i < 4; i++)
            RequireP5(gCap.RiderAvailable(gTroops[i * 3]),
                "Released Tier A horse archer #" + i + " must immediately return to RiderAvailable/main army");
    }
}
