using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class SiegeCounterplayAndBreachRepairChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: siege counter-sniping sorties, defensive tower siege mounts, and automatic wall/gate breach repair checks.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckSiegeCounterplayAndBreachRepair();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class CounterplayOrderSink : INativeOrderSink
    {
        public readonly List<Enums.eChimps> Recruited = new List<Enums.eChimps>();
        public readonly List<Enums.Goods> Bought = new List<Enums.Goods>();
        public readonly List<int> StartedMappers = new List<int>();
        public readonly List<int[]> PlacedMappers = new List<int[]>();

        public int GameAction(int action, int structureId, int value, int value2)
        {
            var cmd = (Enums.GameActionCommand)action;
            if (cmd == Enums.GameActionCommand.MakeTroop) Recruited.Add((Enums.eChimps)value);
            else if (cmd == Enums.GameActionCommand.BuyGoods) Bought.Add((Enums.Goods)value);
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
            StartedMappers.Clear();
            PlacedMappers.Clear();
        }
    }

    internal static void CheckSiegeCounterplayAndBreachRepair()
    {
        CheckSiegeEngineDetectionAndTargetSelection();
        CheckSortieSafetyPreservationAndAbort();
        CheckDefensiveTowerSiegeMountEligibilityAndStaffing();
        CheckAutomaticWallAndGateBreachRepairAndProximityGating();
    }

    private static void RequireSC(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("SiegeCounterplayAndBreachRepair check failed: " + reason);
    }

    private static int SCKey(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo SCOpenGround(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = 0x00
        };
    }

    private static E.LogicDebugInfo SCWallTile(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    private static E.LogicDebugInfo SCStairTile(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 24, default_height_layer = height,
            wall_gfx_layer = 2,
            logic_layer = 0x8000
        };
    }

    private static Captain CreateCounterplayCaptain(string lord, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, TeamEnclosure enclosure, out CounterplayOrderSink sink)
    {
        sink = new CounterplayOrderSink();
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
        set("shared", enclosure);
        set("ringStage", enclosure == null ? 0 : 1);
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
        set("placement", new Random(438));
        cap.peaceActive = false;
        cap.peaceMinutes = 15;
        cap.peaceEndTick = 1000;
        return cap;
    }

    private static TeamEnclosure BuildSCBoxEnclosure(Building keep, int left, int right, int top, int bottom, int gateX, int gateY, int gateMapper)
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

    private static void PaintTowerFootprint(Building tower, Dictionary<int, E.LogicDebugInfo> tiles, int size = 6)
    {
        for (int dx = 0; dx < size; dx++) for (int dy = 0; dy < size; dy++) {
            tiles[SCKey(tower.X + dx, tower.Y + dy)] = new E.LogicDebugInfo {
                structure_layer = tower.Id, path_connection_layer = 1, path_linkage_layer = 255,
                height_layer = 98, default_height_layer = 8, logic_layer = 0x8000
            };
        }
    }

    private static Building PaintGateAndWalls(TeamEnclosure plan, List<Building> buildings, Dictionary<int, E.LogicDebugInfo> tiles, int owner, int gateId)
    {
        Building gate = null;
        foreach (var s in plan.Sites) {
            if (s.Mapper == WallMapper) {
                tiles[SCKey(s.X, s.Y)] = SCWallTile(owner);
            } else if (IsStoneGateMapper(s.Mapper)) {
                gate = new Building { Id = gateId, Owner = owner, Type = InnerGate, X = s.X - 2, Y = s.Y - 2, Health = 2000, MaxHealth = 2000 };
                buildings.Add(gate);
                bool ew = s.Mapper == GateEastWestMapper;
                for (int dx = -2; dx <= 2; dx++) for (int dy = -2; dy <= 2; dy++) {
                    bool lane = ew ? dy == 0 : dx == 0;
                    int links = lane ? (ew ? (0x04 | 0x40) : (0x01 | 0x10)) : 0;
                    tiles[SCKey(s.X + dx, s.Y + dy)] = new E.LogicDebugInfo {
                        structure_layer = gate.Id, path_connection_layer = lane ? 1 : 0,
                        path_linkage_layer = links, height_layer = 8, default_height_layer = 8, logic_layer = 0x8000
                    };
                }
            }
        }
        return gate;
    }

    // =========================================================================
    // 1. Siege-Engine Detection & Target Selection (Catapult/Trebuchet/Ram/SiegeTower/Ballista)
    // =========================================================================
    private static void CheckSiegeEngineDetectionAndTargetSelection()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 200 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 460, Y = 200 };
        var tower = new Building { Id = 10, Owner = 1, Type = SquareTower, X = 212, Y = 197 };
        var sites = new List<Building> { keep, enemyKeep, tower };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintTowerFootprint(tower, tiles, 6);
        var plan = BuildSCBoxEnclosure(keep, 156, 204, 176, 224, 204, 200, GateEastWestMapper);
        var gate = PaintGateAndWalls(plan, sites, tiles, 1, 200);

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(SCKey(x, y), out t) ? t : SCOpenGround();
        };

        CounterplayOrderSink sink;
        var cap = CreateCounterplayCaptain("The Copper Rider", keep, enemyKeep, read, plan, out sink);
        cap.enclosed = true;
        cap.curtain = plan.Sites.Select(LocalSite).ToList();
        foreach (var s in cap.curtain) s.Confirmed = true;
        cap.frontierLord = new Soldier { Id = 9, Serial = 9, Owner = 1, Type = LordChimp, X = 183, Y = 203, Health = 120000, MaxHealth = 120000 };
        cap.enemyLord = new Soldier { Id = 11, Serial = 11, Owner = 2, Type = LordChimp, X = 463, Y = 203, Health = 120000, MaxHealth = 120000 };

        // 1A. Detect all siege engine types threatening towers/walls (including trebuchet at 78 tiles from tower)
        //     and ignore distant siege engines at the enemy keep.
        var treb = new Soldier { Id = 101, Serial = 101, Owner = 2, Type = FieldTrebuchet, X = 290, Y = 200, Health = 1000, MaxHealth = 1000 };
        var cata = new Soldier { Id = 102, Serial = 102, Owner = 2, Type = FieldCatapult, X = 260, Y = 200, Health = 1000, MaxHealth = 1000 };
        var ram = new Soldier { Id = 103, Serial = 103, Owner = 2, Type = BatteringRam, X = 220, Y = 200, Health = 1000, MaxHealth = 1000 };
        var siegeTower = new Soldier { Id = 104, Serial = 104, Owner = 2, Type = SiegeTowerUnit, X = 232, Y = 205, Health = 1000, MaxHealth = 1000 };
        var fireBal = new Soldier { Id = 105, Serial = 105, Owner = 2, Type = FireBallista, X = 266, Y = 210, Health = 1000, MaxHealth = 1000 };
        var groundBal = new Soldier { Id = 106, Serial = 106, Owner = 2, Type = MountedBallista, X = 268, Y = 195, Elevation = 0, Health = 1000, MaxHealth = 1000 };
        var farCata = new Soldier { Id = 107, Serial = 107, Owner = 2, Type = FieldCatapult, X = 440, Y = 200, Health = 1000, MaxHealth = 1000 };
        var infantry = new Soldier { Id = 108, Serial = 108, Owner = 2, Type = Swordsman, X = 240, Y = 200, Health = 1000, MaxHealth = 1000 };

        var detected = cap.DetectThreateningSiegeEngines(
            new List<Soldier> { treb, cata, ram, siegeTower, fireBal, groundBal, farCata, infantry }, sites);
        RequireSC(detected.Count == 6 &&
            detected.Any(u => u.Serial == treb.Serial) &&
            detected.Any(u => u.Serial == cata.Serial) &&
            detected.Any(u => u.Serial == ram.Serial) &&
            detected.Any(u => u.Serial == siegeTower.Serial) &&
            detected.Any(u => u.Serial == fireBal.Serial) &&
            detected.Any(u => u.Serial == groundBal.Serial) &&
            !detected.Any(u => u.Serial == farCata.Serial) &&
            !detected.Any(u => u.Serial == infantry.Serial),
            "must detect all 6 threatening enemy siege engine types (including 78-tile trebuchet) and ignore faraway engines/infantry (got " + detected.Count + ")");

        // 1B. OffensiveSiegePriorityActive must yield when an enemy trebuchet threatens our towers at 78 tiles.
        var bigOurs = new List<Soldier>();
        uint serial = 1000;
        for (int i = 0; i < 60; i++)
            bigOurs.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Crossbowman, X = 183, Y = 203, Health = 1000, MaxHealth = 1000 });
        RequireSC(!cap.OffensiveSiegePriorityActive(50000, bigOurs, new List<Soldier> { treb }, sites),
            "OffensiveSiegePriorityActive must return false while an enemy trebuchet threatens our towers");

        // 1C. Target selection: heavily screened catapult rejected in favor of exposed trebuchet.
        var horseParty = new List<Soldier>();
        for (int i = 0; i < 6; i++)
            horseParty.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Horse, X = 190, Y = 200, Health = 1000, MaxHealth = 1000 });
        var screenedFoes = new List<Soldier> { cata, treb };
        for (int i = 0; i < 8; i++)
            screenedFoes.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 2, Type = Pikeman, X = cata.X - 4, Y = cata.Y + (i - 4), Health = 1000, MaxHealth = 1000 });
        var forts = sites.Where(cap.CastleOwnFort).ToList();
        var picked1 = cap.SelectSiegeSortieTarget(horseParty, screenedFoes, forts);
        RequireSC(picked1 != null && picked1.Serial == treb.Serial,
            "must skip heavily pikeman-screened catapult and pick exposed trebuchet (got " + (picked1 == null ? "null" : picked1.Serial.ToString()) + ")");

        // 1D. Imminent unscreened battering ram (15 tiles from gate) outranks distant exposed fire ballista.
        var pickedRam = cap.SelectSiegeSortieTarget(horseParty, new List<Soldier> { fireBal, ram }, forts);
        RequireSC(pickedRam != null && pickedRam.Serial == ram.Serial,
            "imminent exposed battering ram near gate must outrank distant fire ballista");

        // 1E. Elevated enemy tower ballista (Elevation > 0): melee sortie rejects it, horse archers can engage it.
        var roofBal = new Soldier { Id = 109, Serial = 109, Owner = 2, Type = MountedBallista, X = 265, Y = 200, Elevation = 90, Health = 1000, MaxHealth = 1000 };
        var meleeParty = new List<Soldier>();
        for (int i = 0; i < 5; i++)
            meleeParty.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Maceman, X = 190, Y = 200, Health = 1000, MaxHealth = 1000 });
        RequireSC(cap.SelectSiegeSortieTarget(meleeParty, new List<Soldier> { roofBal }, forts) == null,
            "fast melee sortie must NOT target an elevated roof-mounted enemy ballista");
        var pickedRoof = cap.SelectSiegeSortieTarget(horseParty, new List<Soldier> { roofBal }, forts);
        RequireSC(pickedRoof != null && pickedRoof.Serial == roofBal.Serial,
            "pure horse archer sortie may target an unscreened threatening elevated ballista");

        // 1F. End-to-end DefendFrontierCastle dispatch against stationary shelling catapult at 60 tiles (before melee engagement!).
        var garrison = new List<Soldier>();
        for (int i = 0; i < 12; i++) {
            var guard = new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Crossbowman, X = 183, Y = 203, Health = 1000, MaxHealth = 1000 };
            garrison.Add(guard);
            cap.frontierHomeGuard.Add(guard.Serial);
        }
        var sortieHorses = new List<Soldier>();
        for (int i = 0; i < 6; i++) {
            var h = new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Horse, X = 196, Y = 200, Health = 1000, MaxHealth = 1000 };
            garrison.Add(h);
            sortieHorses.Add(h);
        }
        var shellingCata = new Soldier { Id = 120, Serial = 120, Owner = 2, Type = FieldCatapult, X = 258, Y = 200, Health = 1000, MaxHealth = 1000 };
        bool defended = cap.DefendFrontierCastle(50000, garrison, new List<Soldier> { shellingCata }, sites);
        RequireSC(defended && cap.castleFlank.Count >= 3 && cap.castleFlank.Count <= 6 && cap.castleFlankTarget == shellingCata.Serial,
            "DefendFrontierCastle must immediately dispatch a bounded counter-sniping sortie against shelling catapult at 60 tiles (defended=" + defended + ", flank=" + cap.castleFlank.Count + ")");
        RequireSC(cap.castleFlank.All(id => !cap.frontierHomeGuard.Contains(id)),
            "counter-sniping sortie must never draft troops from frontierHomeGuard");

        // 1G. FrontierCavalry Riders focus-fires an exposed enemy catapult within 32 tiles when safe,
        //     and retreats immediately if heavy melee closes in.
        CounterplayOrderSink cavSink;
        var cavCap = CreateCounterplayCaptain("The Copper Rider", keep, enemyKeep, read, plan, out cavSink);
        cavCap.frontierLord = new Soldier { Id = 9, Serial = 9, Owner = 1, Type = LordChimp, X = 183, Y = 203, Health = 120000, MaxHealth = 120000 };
        var cavSquad = new List<Soldier>();
        for (int i = 0; i < 6; i++)
            cavSquad.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Horse, X = 235, Y = 200, Health = 1000, MaxHealth = 1000 });
        bool sniped = cavCap.Riders(51000, cavSquad, new List<Soldier> { shellingCata }, cavSquad, false);
        RequireSC(sniped && cavCap.orderName == "Castle mounted siege snipe",
            "safe horse archer squad in range of exposed catapult must issue mounted siege snipe (got " + cavCap.orderName + ")");
        cavCap.activeOrder = null;
        cavCap.riderReady.Clear();
        var meleeChasers = new List<Soldier> { shellingCata };
        for (int i = 0; i < 6; i++)
            meleeChasers.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 2, Type = Knight, X = 240, Y = 200, Health = 1000, MaxHealth = 1000 });
        bool retreated = cavCap.Riders(51200, cavSquad, meleeChasers, cavSquad, true);
        RequireSC(retreated && cavCap.orderName == "Mounted retreat",
            "horse archers contacted by enemy knights must immediately execute Mounted retreat (got " + cavCap.orderName + ")");
    }

    // =========================================================================
    // 2. Sortie Safety Preservation (Keep Guard, ProtectFrontierLord) & Safety Abort
    // =========================================================================
    private static void CheckSortieSafetyPreservationAndAbort()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 200 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 460, Y = 200 };
        var tower = new Building { Id = 10, Owner = 1, Type = SquareTower, X = 212, Y = 197 };
        var sites = new List<Building> { keep, enemyKeep, tower };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintTowerFootprint(tower, tiles, 6);
        var plan = BuildSCBoxEnclosure(keep, 156, 204, 176, 224, 204, 200, GateEastWestMapper);
        var gate = PaintGateAndWalls(plan, sites, tiles, 1, 200);

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(SCKey(x, y), out t) ? t : SCOpenGround();
        };

        CounterplayOrderSink sink;
        var cap = CreateCounterplayCaptain("The Salt Widow", keep, enemyKeep, read, plan, out sink);
        cap.enclosed = true;
        cap.curtain = plan.Sites.Select(LocalSite).ToList();
        foreach (var s in cap.curtain) s.Confirmed = true;
        var lord = new Soldier { Id = 9, Serial = 9, Owner = 1, Type = LordChimp, X = 183, Y = 203, Health = 120000, MaxHealth = 120000 };
        cap.frontierLord = lord;

        uint serial = 2000;
        var forts = sites.Where(cap.CastleOwnFort).ToList();
        var cata = new Soldier { Id = 201, Serial = 201, Owner = 2, Type = FieldCatapult, X = 250, Y = 200, Health = 1000, MaxHealth = 1000 };

        // 2A. Minimum keep guard preserved: 10 defenders total (8 homeGuard + 2 free Knights) -> must NOT sortie.
        var thinOurs = new List<Soldier>();
        for (int i = 0; i < 8; i++) {
            var g = new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Crossbowman, X = 183, Y = 203, Health = 1000, MaxHealth = 1000 };
            thinOurs.Add(g);
            cap.frontierHomeGuard.Add(g.Serial);
        }
        for (int i = 0; i < 2; i++)
            thinOurs.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Knight, X = 195, Y = 200, Health = 1000, MaxHealth = 1000 });
        RequireSC(cap.SelectSiegeSortieForce(thinOurs, new List<Soldier> { cata }, new List<Soldier> { cata }, forts).Count == 0,
            "thin keep garrison (only 2 surplus over minimum keep guard) must not dispatch a sortie");

        // 2B. Fast melee (Macemen) can sortie when mounted units aren't available and keep guard is safe.
        var meleeOurs = new List<Soldier>(thinOurs);
        var macemen = new List<Soldier>();
        for (int i = 0; i < 6; i++) {
            var m = new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Maceman, X = 195, Y = 200, Health = 1000, MaxHealth = 1000 };
            meleeOurs.Add(m);
            macemen.Add(m);
        }
        var fastForce = cap.SelectSiegeSortieForce(meleeOurs, new List<Soldier> { cata }, new List<Soldier> { cata }, forts);
        RequireSC(fastForce.Count >= 4 && fastForce.Count <= 6 && fastForce.All(u => !cap.frontierHomeGuard.Contains(u.Serial)),
            "healthy garrison with knights + fast melee macemen must form a bounded sortie while preserving keep guard (got " + fastForce.Count + ")");

        // 2C. Lord endangered (enemy melee <= 14 tiles from frontierLord) blocks sortie dispatch completely.
        var assassinNearLord = new Soldier { Id = 209, Serial = 209, Owner = 2, Type = Swordsman, X = 190, Y = 203, Health = 1000, MaxHealth = 1000 };
        RequireSC(cap.FrontierLordEndangered(new List<Soldier> { cata, assassinNearLord }),
            "precondition: enemy melee within 14 tiles of lord must flag FrontierLordEndangered");
        RequireSC(cap.SelectSiegeSortieForce(meleeOurs, new List<Soldier> { cata, assassinNearLord }, new List<Soldier> { cata, assassinNearLord }, forts).Count == 0,
            "must block sortie dispatch while frontierLord is endangered");

        // 2D. Closed own gate blocks ground sortie from inside sealed enclosure.
        cap.closedWorkerGates[gate.Id] = new ClosedWorkerGate { X = gate.X, Y = gate.Y, LastDanger = 50000 };
        bool closedDispatch = cap.DefendFrontierCastle(50000, meleeOurs, new List<Soldier> { cata }, sites);
        RequireSC(cap.castleFlank.Count == 0,
            "must not dispatch a ground sortie trapped behind our own closed gate (closedDispatch=" + closedDispatch + ", flank=" + cap.castleFlank.Count + ")");
        cap.closedWorkerGates.Clear();

        // 2E. Launch sortie cleanly, then verify immediate abort & recall on:
        //     (i) Overwhelming enemy screen appearing around the target
        cap.castleDefenseStarted = 0; cap.castleNextOrder = 0; cap.activeOrder = null;
        bool launched = cap.DefendFrontierCastle(50100, meleeOurs, new List<Soldier> { cata }, sites);
        RequireSC(launched && cap.castleFlank.Count >= 4 && cap.castleFlankTarget == cata.Serial,
            "open gate with safe keep guard must launch sortie against exposed catapult");
        var activeSortieMen = meleeOurs.Where(u => cap.castleFlank.Contains(u.Serial)).ToList();
        foreach (var u in activeSortieMen) { u.X = 235; u.Y = 200; } // sortie mid-field
        var overwhelmFoes = new List<Soldier> { cata };
        for (int i = 0; i < 8; i++)
            overwhelmFoes.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 2, Type = Swordsman, X = 246, Y = 200, Health = 1000, MaxHealth = 1000 });
        cap.activeOrder = null;
        string reason;
        RequireSC(cap.ShouldAbortSiegeSortie(50200, activeSortieMen, cata, overwhelmFoes, overwhelmFoes, forts, out reason) &&
            reason.Contains("overwhelmed"),
            "sortie facing 8 enemy swordsmen screen must trigger overwhelm abort (got " + reason + ")");
        bool recalled = cap.DefendFrontierCastle(50200, meleeOurs, overwhelmFoes, sites);
        RequireSC(recalled && cap.castleFlankPhase == 4 && cap.orderName == "Recall castle flank",
            "overwhelmed sortie must immediately enter recall phase and order Recall castle flank (phase=" + cap.castleFlankPhase + ", order=" + cap.orderName + ")");

        //     (ii) Lord endangered while sortie is active -> immediate abort & recall
        cap.castleFlankPhase = 3; cap.castleFlankNext = 52000; cap.activeOrder = null;
        bool lordRecall = cap.DefendFrontierCastle(50300, meleeOurs, new List<Soldier> { cata, assassinNearLord }, sites);
        RequireSC(lordRecall && cap.castleFlankPhase == 4 && cap.orderName == "Recall castle flank",
            "active sortie must immediately recall when frontierLord comes under melee threat (order=" + cap.orderName + ")");

        //     (iii) Casualties (>33% lost) -> abort & recall
        cap.castleFlankPhase = 3; cap.castleFlankNext = 52000; cap.activeOrder = null;
        cap.castleFlankInitial = 6;
        var battered = activeSortieMen.Take(3).ToList();
        RequireSC(cap.ShouldAbortSiegeSortie(50400, battered, cata, new List<Soldier> { cata }, new List<Soldier> { cata }, forts, out reason) &&
            reason.Contains("casualties"),
            "sortie below 2/3 initial strength must abort cleanly");

        //     (iv) Target destroyed with a second exposed catapult nearby -> seamless retarget;
        //          then once second catapult dies -> clean recall home!
        var cata2 = new Soldier { Id = 202, Serial = 202, Owner = 2, Type = FieldCatapult, X = 252, Y = 212, Health = 1000, MaxHealth = 1000 };
        cap.castleFlankPhase = 3; cap.castleFlankNext = 50400; cap.castleFlankInitial = activeSortieMen.Count; cap.activeOrder = null;
        bool retargeted = cap.DefendFrontierCastle(50500, meleeOurs, new List<Soldier> { cata2 }, sites);
        RequireSC(retargeted && cap.castleFlankTarget == cata2.Serial && cap.castleFlankPhase == 3 && cap.orderName == "Castle flank siege engine",
            "healthy sortie whose target died must seamlessly retarget nearby exposed catapult (target=" + cap.castleFlankTarget + ", phase=" + cap.castleFlankPhase + ")");

        // Now second catapult dies -> recall home cleanly, then release once back at keep!
        cap.activeOrder = null;
        bool cleanRecall = cap.DefendFrontierCastle(50600, meleeOurs, new List<Soldier>(), sites);
        RequireSC(cleanRecall && cap.castleFlankPhase == 4 && cap.orderName == "Recall castle flank",
            "sortie with all siege targets destroyed must recall cleanly home (order=" + cap.orderName + ")");
        foreach (var u in activeSortieMen) { u.X = 184; u.Y = 203; }
        cap.activeOrder = null;
        cap.castleFlankNext = 50700;
        cap.DefendFrontierCastle(50700, meleeOurs, new List<Soldier>(), sites);
        // 2F. End-to-end Strategy.Maneuver priority: ProtectFrontierLord always preempts sortie dispatch
        //     when enemy melee threatens frontierLord simultaneously with an enemy catapult.
        var maneuverOurs = new List<Soldier>(meleeOurs);
        for (int i = 0; i < 4; i++)
            maneuverOurs.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Pikeman, X = 185, Y = 203, Health = 1000, MaxHealth = 1000 });
        var maneuverHud = default(E.PlayStateReturnData);
        maneuverHud.gold = 100; maneuverHud.total_food = 50;
        cap.castleDefenseStarted = 0; cap.castleFlank.Clear(); cap.castleFlankPhase = 0;
        cap.castleFlankCooldownUntil = 0; cap.nextCloseScreen = 0; cap.activeOrder = null;
        cap.Maneuver(52000, maneuverOurs, new List<Soldier> { cata, assassinNearLord }, sites, &maneuverHud);
        RequireSC(cap.orderName == "Castle screen lord" && cap.castleFlank.Count == 0,
            "Maneuver must prioritize ProtectFrontierLord ahead of siege sorties when lord is threatened (order=" + cap.orderName + ", flank=" + cap.castleFlank.Count + ")");

        // 2G. Lateral flank staging: enemy melee column standing directly between keep and exposed catapult
        //     makes direct approach unsafe -> dispatches via Flank staging (phase 1) around the column!
        var lateralFoes = new List<Soldier> { new Soldier { Id = 220, Serial = 220, Owner = 2, Type = FieldCatapult, X = 264, Y = 200, Health = 1000, MaxHealth = 1000 } };
        for (int i = 0; i < 4; i++)
            lateralFoes.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 2, Type = Swordsman, X = 226, Y = 200, Health = 1000, MaxHealth = 1000 });
        cap.castleDefenseStarted = 0; cap.castleFlank.Clear(); cap.castleFlankPhase = 0;
        cap.castleFlankCooldownUntil = 0; cap.castlePinReleaseUntil = 0; cap.activeOrder = null;
        bool stagedFlank = cap.DefendFrontierCastle(53000, meleeOurs, lateralFoes, sites);
        RequireSC(stagedFlank && cap.castleFlank.Count >= 4 && cap.castleFlankPhase == 1 && cap.orderName == "Flank staging",
            "enemy infantry blocking direct lane to catapult must route sortie via lateral Flank staging (phase=" + cap.castleFlankPhase + ", order=" + cap.orderName + ")");

        // 2H. QA Finding 1: Screened distant siege engines and stationary elevated enemy tower ballistae
        //     must NOT permanently pin DefendFrontierCastle or shadow Riders / RunFrontierSiege / OffensiveSiegePriorityActive.
        cap.castleDefenseStarted = 0; cap.castleLastContact = 0; cap.castleLastPressure = 0;
        cap.castlePinReleaseUntil = 0; cap.castleFlank.Clear(); cap.castleFlankPhase = 0;
        cap.castleFlankCooldownUntil = 0; cap.activeOrder = null;
        var screenedStandoff = new List<Soldier> {
            new Soldier { Id = 230, Serial = 230, Owner = 2, Type = FieldCatapult, X = 256, Y = 200, Health = 1000, MaxHealth = 1000 }
        };
        for (int i = 0; i < 8; i++)
            screenedStandoff.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 2, Type = Pikeman, X = 252, Y = 196 + i, Health = 1000, MaxHealth = 1000 });
        bool pinnedSingle = cap.DefendFrontierCastle(60000, meleeOurs, screenedStandoff, sites);
        RequireSC(!pinnedSingle && cap.castleDefenseStarted == 0,
            "heavily screened catapult at 56-76 tiles with no close threat must not pin DefendFrontierCastle (pinned=" + pinnedSingle + ", started=" + cap.castleDefenseStarted + ")");

        // Two heavily screened catapults activate initial readiness, then release cleanly after 6500 ticks (!close)
        // and stay released during cooldown so Riders / RunFrontierSiege can operate unblocked.
        var screenedPair = new List<Soldier>(screenedStandoff) {
            new Soldier { Id = 231, Serial = 231, Owner = 2, Type = FieldTrebuchet, X = 266, Y = 200, Health = 1000, MaxHealth = 1000 }
        };
        cap.DefendFrontierCastle(60000, meleeOurs, screenedPair, sites);
        RequireSC(cap.castleDefenseStarted == 60000, "precondition: two active siege engines start castle defense readiness");
        cap.activeOrder = null;
        cap.castleNextOrder = 0;
        bool stillPinnedAfter6500 = cap.DefendFrontierCastle(66600, meleeOurs, screenedPair, sites);
        RequireSC(!stillPinnedAfter6500 && cap.castleDefenseStarted == 0,
            "6500-tick anti-pinning release must release screened non-contact siege standoff (pinned=" + stillPinnedAfter6500 + ", started=" + cap.castleDefenseStarted + ")");
        bool rePinnedImmediately = cap.DefendFrontierCastle(66650, meleeOurs, screenedPair, sites);
        RequireSC(!rePinnedImmediately && cap.castleDefenseStarted == 0,
            "released standoff must not immediately re-latch castleDefenseStarted on the next tick");

        // Elevated enemy tower MountedBallista: constrained to <=65 firing range (not 85 from keep),
        // and even within 60 tiles of an outer fort does NOT lock OffensiveSiegePriorityActive or pin DefendFrontierCastle.
        var farRoofBal = new Soldier { Id = 232, Serial = 232, Owner = 2, Type = MountedBallista, X = 282, Y = 200, Elevation = 90, Health = 1000, MaxHealth = 1000 }; // 99 from keep, 68 from tower
        RequireSC(!cap.IsSiegeEngineThreateningCastle(farRoofBal, forts),
            "elevated enemy tower ballista beyond 65-tile range must not be detected as threatening");
        var compactRoofBal = new Soldier { Id = 233, Serial = 233, Owner = 2, Type = MountedBallista, X = 266, Y = 200, Elevation = 90, Health = 1000, MaxHealth = 1000 }; // 83 from keep, 52 from tower
        cap.castleDefenseStarted = 0; cap.castlePinReleaseUntil = 0; cap.activeOrder = null;
        cap.enemyLord = new Soldier { Id = 11, Serial = 11, Owner = 2, Type = LordChimp, X = 463, Y = 203, Health = 120000, MaxHealth = 120000 };
        var bigArmy = new List<Soldier>();
        for (int i = 0; i < 60; i++)
            bigArmy.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Crossbowman, X = 183, Y = 203, Health = 1000, MaxHealth = 1000 });
        RequireSC(cap.OffensiveSiegePriorityActive(67000, bigArmy, new List<Soldier> { compactRoofBal }, sites),
            "stationary elevated enemy tower ballista must not permanently lock OffensiveSiegePriorityActive");
        bool roofBalPinned = cap.DefendFrontierCastle(67000, meleeOurs, new List<Soldier> { compactRoofBal }, sites);
        RequireSC(!roofBalPinned && cap.castleDefenseStarted == 0,
            "stationary elevated enemy tower ballista must not pin DefendFrontierCastle");
    }

    // =========================================================================
    // 3. Defensive Tower Siege Mounts (Eligibility, Opening Safety, Ballista/Mangonel, Staffing)
    // =========================================================================
    private static void CheckDefensiveTowerSiegeMountEligibilityAndStaffing()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 200 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 420, Y = 200 };
        var lookout = new Building { Id = 11, Owner = 1, Type = LookoutTower, X = 206, Y = 188 };
        var sqTower = new Building { Id = 12, Owner = 1, Type = SquareTower, X = 212, Y = 197 };
        var rdTower = new Building { Id = 13, Owner = 1, Type = RoundTower, X = 212, Y = 214 };
        var granary = new Building { Id = 14, Owner = 1, Type = Granary, X = 172, Y = 196 };
        var market = new Building { Id = 15, Owner = 1, Type = Market, X = 172, Y = 206 };
        var barracks = new Building { Id = 16, Owner = 1, Type = StoneBarracks, X = 168, Y = 200 };
        var armoury = new Building { Id = 17, Owner = 1, Type = Armoury, X = 168, Y = 210 };
        var guild = new Building { Id = 18, Owner = 1, Type = EngineersGuild, X = 165, Y = 192 };

        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintTowerFootprint(lookout, tiles, 3);
        PaintTowerFootprint(sqTower, tiles, 6);
        PaintTowerFootprint(rdTower, tiles, 6);

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(SCKey(x, y), out t) ? t : SCOpenGround();
        };

        CounterplayOrderSink sink;
        var cap = CreateCounterplayCaptain("The Bellfounder", keep, enemyKeep, read, null, out sink);
        var hud = default(E.PlayStateReturnData);
        hud.game_time = 20000;
        hud.gold = 400;
        hud.total_food = 50;
        hud.resources[GoodStone] = 30;
        hud.peasants_available_for_troops = 12;

        var ours = new List<Soldier>();
        var foes = new List<Soldier>();
        int mx, my;
        Enums.eMappers mapper;
        string reason;

        // 3A. LookoutTower never supports artillery mounts.
        var fullSites = new List<Building> { keep, enemyKeep, lookout, sqTower, rdTower, granary, market, barracks, armoury, guild };
        RequireSC(!cap.CanMountTowerArtillery(20000, lookout, ours, foes, fullSites, &hud, out mx, out my, out mapper, out reason),
            "LookoutTower must not be eligible for artillery mounts");

        // 3B. SquareTower without stairs must be blocked (prevents uncrewable roof ballistae).
        RequireSC(!cap.CanMountTowerArtillery(20000, sqTower, ours, foes, fullSites, &hud, out mx, out my, out mapper, out reason) &&
            reason.Contains("stair"),
            "stairless SquareTower must be blocked from mounting artillery (reason=" + reason + ")");

        // Add stairs adjacent to both sqTower and rdTower.
        tiles[SCKey(sqTower.X - 1, sqTower.Y + 2)] = SCStairTile();
        tiles[SCKey(rdTower.X - 1, rdTower.Y + 2)] = SCStairTile();

        // 3C. Missing EngineersGuild blocks mounting.
        var noGuildSites = fullSites.Where(b => b.Type != EngineersGuild).ToList();
        RequireSC(!cap.CanMountTowerArtillery(20000, sqTower, ours, foes, noGuildSites, &hud, out mx, out my, out mapper, out reason) &&
            reason.Contains("EngineersGuild"),
            "missing EngineersGuild must block tower artillery mount (reason=" + reason + ")");

        // 3D. Opening economy safety: missing Barracks/Armoury or low food (<30) blocks mounting.
        var openingSites = new List<Building> { keep, enemyKeep, sqTower, granary, market, guild };
        RequireSC(!cap.CanMountTowerArtillery(20000, sqTower, ours, foes, openingSites, &hud, out mx, out my, out mapper, out reason) &&
            reason.Contains("opening economy"),
            "incomplete opening economy (no Barracks/Armoury) must block tower mount (reason=" + reason + ")");
        hud.total_food = 18;
        RequireSC(!cap.CanMountTowerArtillery(20000, sqTower, ours, foes, fullSites, &hud, out mx, out my, out mapper, out reason) &&
            reason.Contains("opening economy"),
            "low food (<30) must block tower mount to protect opening economy");
        hud.total_food = 50;

        // 3E. Low gold or low stone reserve blocks mounting.
        hud.gold = 180;
        RequireSC(!cap.CanMountTowerArtillery(20000, sqTower, ours, foes, fullSites, &hud, out mx, out my, out mapper, out reason) &&
            reason.Contains("gold"),
            "low gold (180g < 280g) must block tower mount");
        hud.gold = 320;
        hud.resources[GoodStone] = 5;
        RequireSC(!cap.CanMountTowerArtillery(20000, sqTower, ours, foes, fullSites, &hud, out mx, out my, out mapper, out reason) &&
            reason.Contains("stone"),
            "low stone (5 < 10) without high cash override must block tower mount");
        hud.resources[GoodStone] = 30;

        // 3F. Enemy within build-block proximity blocks mounting.
        var closeFoe = new Soldier { Id = 300, Serial = 300, Owner = 2, Type = Swordsman, X = sqTower.X + 10, Y = sqTower.Y + 3, Health = 1000, MaxHealth = 1000 };
        RequireSC(!cap.CanMountTowerArtillery(20000, sqTower, ours, new List<Soldier> { closeFoe }, fullSites, &hud, out mx, out my, out mapper, out reason) &&
            reason.Contains("proximity"),
            "enemy inside build-block proximity must block tower mount");

        // 3G. Eligible first SquareTower mounts MAPPER_BALLISTA via RunTowerBattery!
        hud.gold = 350;
        bool mounted1 = cap.RunTowerBattery(20000, ours, foes, fullSites, &hud, true);
        RequireSC(mounted1 && sink.PlacedMappers.Count == 1 && sink.PlacedMappers[0][0] == (int)Enums.eMappers.MAPPER_BALLISTA,
            "eligible standing SquareTower must mount MAPPER_BALLISTA first");

        // 3H. Off-center existing ballista on sqTower is detected (no duplicate mount),
        //     and second RoundTower mounts MAPPER_MANGONEL when reserves (>=450g, >=25 stone) allow
        //     and heavy siege doesn't demand a second ballista first!
        var bal1 = new Soldier { Id = 310, Serial = 310, Owner = 1, Type = MountedBallista, X = sqTower.X + 2, Y = sqTower.Y + 2, Health = 1000, MaxHealth = 1000 };
        ours.Add(bal1);
        RequireSC(cap.TowerHasSiegeMount(sqTower, ours, read),
            "TowerHasSiegeMount must recognize off-center ballista on tower footprint");
        hud.gold = 500;
        hud.resources[GoodStone] = 35;
        sink.Clear();
        bool mounted2 = cap.RunTowerBattery(20100, ours, foes, fullSites, &hud, true);
        RequireSC(mounted2 && sink.PlacedMappers.Count == 1 && sink.PlacedMappers[0][0] == (int)Enums.eMappers.MAPPER_MANGONEL,
            "second RoundTower with 1 ballista and strong reserves must mount MAPPER_MANGONEL (got " +
            (sink.PlacedMappers.Count > 0 ? sink.PlacedMappers[0][0].ToString() : "none") + ")");

        // 3I. When >=2 enemy heavy siege engines are active and we have only 1 ballista,
        //     prefer a 2nd MAPPER_BALLISTA on RoundTower for counter-battery fire!
        cap.mountRetry.Clear();
        var heavySiegeFoes = new List<Soldier> {
            new Soldier { Id = 311, Serial = 311, Owner = 2, Type = FieldCatapult, X = 265, Y = 200, Health = 1000, MaxHealth = 1000 },
            new Soldier { Id = 312, Serial = 312, Owner = 2, Type = FieldTrebuchet, X = 275, Y = 210, Health = 1000, MaxHealth = 1000 }
        };
        RequireSC(cap.CanMountTowerArtillery(20200, rdTower, ours, heavySiegeFoes, fullSites, &hud, out mx, out my, out mapper, out reason) &&
            mapper == Enums.eMappers.MAPPER_BALLISTA,
            "against >=2 enemy heavy siege engines, second tower must prefer MAPPER_BALLISTA for counter-battery");

        // 3J. Engineer recruitment scales to 2 * towerMounts (ballista + mangonel -> hires 3rd/4th engineer),
        //     and RunTowerBattery crews & safely targets Mangonel (respecting friendly-fire min range >= 14).
        var mango1 = new Soldier { Id = 320, Serial = 320, Owner = 1, Type = Mangonel, X = rdTower.X + 3, Y = rdTower.Y + 3, Health = 1000, MaxHealth = 1000 };
        ours.Add(mango1);
        cap.counts[EngineersGuild] = 1;
        cap.counts[Granary] = 1;
        cap.counts[Market] = 1;
        cap.counts[Stockpile] = 1;
        cap.counts[StoneBarracks] = 1;
        cap.counts[Armoury] = 1;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Orchard, 0, 1, 1);
        cap.timberOutput.Observe(18000, 40, true);
        cap.timberOutput.Observe(19000, 50, true);
        cap.foodOutput.Observe(18000, 40, true);
        cap.foodOutput.Observe(19000, 50, true);
        cap.frontierRoster[Crossbowman] = 12;
        cap.frontierRoster[Pikeman] = 4;
        cap.frontierRoster[MountedBallista] = 1;
        cap.frontierRoster[Mangonel] = 1;
        cap.frontierRoster[Engineer] = 2; // already 2 engineers -> need 4 for 2 mounts!
        for (uint g = 1; g <= 6; g++) cap.frontierHomeGuard.Add(9000 + g);
        sink.Clear();
        cap.nextFrontierHire = 0;
        hud.gold = 500;
        hud.total_food = 60;
        hud.population = 30;
        cap.RecruitFrontier(20300, &hud);
        RequireSC(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ENGINEER,
            "RecruitFrontier must hire engineers beyond 2 when both a ballista and mangonel are mounted");

        // Crew mangonel and check friendly-fire safe target selection.
        var e1 = new Soldier { Id = 330, Serial = 330, Owner = 1, Type = Engineer, X = bal1.X, Y = bal1.Y, Health = 1000, MaxHealth = 1000 };
        var e2 = new Soldier { Id = 331, Serial = 331, Owner = 1, Type = Engineer, X = bal1.X, Y = bal1.Y, Health = 1000, MaxHealth = 1000 };
        var e3 = new Soldier { Id = 332, Serial = 332, Owner = 1, Type = Engineer, X = 195, Y = 214, Health = 1000, MaxHealth = 1000 };
        var e4 = new Soldier { Id = 333, Serial = 333, Owner = 1, Type = Engineer, X = 196, Y = 214, Health = 1000, MaxHealth = 1000 };
        ours.AddRange(new[] { e1, e2, e3, e4 });
        cap.activeOrder = null;
        bool crewedMango = cap.RunTowerBattery(20400, ours, foes, fullSites, &hud, true);
        RequireSC(crewedMango && cap.orderName == "Crew tower mangonel",
            "RunTowerBattery must dispatch 2 free engineers to crew an uncrewed tower mangonel (order=" + cap.orderName + ")");

        var tooCloseEnemy = new Soldier { Id = 340, Serial = 340, Owner = 2, Type = Swordsman, X = mango1.X + 8, Y = mango1.Y, Health = 1000, MaxHealth = 1000 };
        var safeClusterEnemy = new Soldier { Id = 341, Serial = 341, Owner = 2, Type = Swordsman, X = mango1.X + 32, Y = mango1.Y, Health = 1000, MaxHealth = 1000 };
        var mTarget = TowerBatteryTarget(mango1, new[] { tooCloseEnemy, safeClusterEnemy }, ours);
        RequireSC(mTarget != null && mTarget.Serial == safeClusterEnemy.Serial,
            "Mangonel must skip too-close enemy (<14 tiles) and target enemy at safe range");
        RequireSC(TowerBatteryTarget(mango1, new[] { tooCloseEnemy }, ours) == null,
            "Mangonel must not fire at enemies within 14 tiles of its own tower");

        // 3J-2. QA Finding 3: Mangonel incumbent target retention MUST enforce <=4 friendly-proximity splash guard!
        //       When a friendly sortie unit closes within 4 tiles of the mangonel's current target, drop the incumbent.
        e3.X = mango1.X; e3.Y = mango1.Y;
        e4.X = mango1.X; e4.Y = mango1.Y;
        var safeBackupEnemy = new Soldier { Id = 342, Serial = 342, Owner = 2, Type = Swordsman, X = mango1.X + 38, Y = mango1.Y + 6, Health = 1000, MaxHealth = 1000 };
        var friendlyCloseToIncumbent = new Soldier { Id = 343, Serial = 343, Owner = 1, Type = Knight, X = safeClusterEnemy.X - 3, Y = safeClusterEnemy.Y, Health = 1000, MaxHealth = 1000 };
        var mangoOurs = new List<Soldier> { mango1, e3, e4, friendlyCloseToIncumbent };
        cap.batteryTargets[mango1.Serial] = safeClusterEnemy.Serial;
        cap.batteryFireReview.Clear();
        cap.activeOrder = null;
        bool retargetedSafe = cap.RunTowerBattery(20500, mangoOurs, new List<Soldier> { safeClusterEnemy, safeBackupEnemy }, fullSites, &hud, true);
        RequireSC(retargetedSafe && cap.batteryTargets.ContainsKey(mango1.Serial) && cap.batteryTargets[mango1.Serial] == safeBackupEnemy.Serial,
            "Mangonel must drop incumbent target once a friendly unit closes within 4 tiles and switch to safe target (got " +
            (cap.batteryTargets.ContainsKey(mango1.Serial) ? cap.batteryTargets[mango1.Serial].ToString() : "none") + ")");
        // If no other safe target exists, mangonel must hold fire and clear its incumbent target rather than shelling friendlies.
        cap.batteryTargets[mango1.Serial] = safeClusterEnemy.Serial;
        cap.batteryFireReview.Clear();
        cap.activeOrder = null;
        cap.RunTowerBattery(20600, mangoOurs, new List<Soldier> { safeClusterEnemy }, fullSites, &hud, true);
        RequireSC(!cap.batteryTargets.ContainsKey(mango1.Serial) && cap.activeOrder == null,
            "Mangonel must clear unsafe incumbent target and hold fire when friendly unit is within 4 tiles");

        // 3J-3. QA Finding 2: RunFrontierSiege / OperateBattery must NOT steal engineers assigned to a standing tower Mangonel
        //       after crewBusyUntil expires!
        cap.assignedTowerCrew[e3.Serial] = mango1.Serial;
        cap.assignedTowerCrew[e4.Serial] = mango1.Serial;
        cap.crewBusyUntil.Clear(); // simulate busy window expiry while still manning the roof mangonel
        var enemyTower = new Building { Id = 99, Owner = 2, Type = SquareTower, X = 390, Y = 200 };
        var siegeSites = new List<Building>(fullSites) { enemyTower };
        var mangoOnlyOurs = new List<Soldier> { mango1, e3, e4 };
        for (int i = 0; i < 6; i++)
            mangoOnlyOurs.Add(new Soldier { Id = 360 + i, Serial = (uint)(360 + i), Owner = 1, Type = Crossbowman, X = 185, Y = 203, Health = 1000, MaxHealth = 1000 });
        cap.activeOrder = null;
        cap.nextBattery = 0;
        cap.nextSiteReview = 0;
        cap.pendingSiegeBuilders = null;
        cap.siegeCrew = null;
        hud.gold = 600;
        bool stoleMangonelCrew = cap.OperateBattery(25000, mangoOnlyOurs, new List<Soldier>(), siegeSites, &hud);
        RequireSC(!stoleMangonelCrew && cap.pendingSiegeBuilders == null && cap.assignedSiegeCrew.Count == 0 &&
            cap.assignedTowerCrew.ContainsKey(e3.Serial) && cap.assignedTowerCrew.ContainsKey(e4.Serial),
            "OperateBattery / RunFrontierSiege must NOT steal engineers assigned to a standing tower Mangonel");

        // Also verify FrontierShields reserves engineers for standing Mangonel mounts identically to MountedBallista.
        cap.assignedTowerCrew.Clear();
        var shieldReserveOurs = new List<Soldier> { mango1, e3, e4 };
        for (int i = 0; i < 16; i++)
            shieldReserveOurs.Add(new Soldier { Id = 380 + i, Serial = (uint)(380 + i), Owner = 1, Type = Crossbowman, X = 230, Y = 200, Health = 1000, MaxHealth = 1000 });
        cap.frontierHomeGuard.Clear();
        cap.frontierMarching = true;
        cap.nextShieldBuild = 0;
        cap.activeOrder = null;
        cap.RunFrontierShields(25500, shieldReserveOurs, new List<Soldier>(), siegeSites, &hud);
        RequireSC(cap.FrontierShieldCrewNeeded >= 1 && cap.pendingShieldBuilder == 0,
            "RunFrontierShields must reserve 2 engineers per standing tower Mangonel (needed=" + cap.FrontierShieldCrewNeeded + ", pending=" + cap.pendingShieldBuilder + ")");
        cap.frontierMarching = false;

        // Also verify RecruitFrontierMoat and RunFrontierMoat reserve 2 engineers per standing Mangonel.
        cap.frontierRoster.Clear();
        cap.frontierRoster[Mangonel] = 1;
        cap.frontierRoster[Engineer] = 2;
        cap.frontierMoat.Clear();
        cap.frontierMoat.Add(new MoatCell { X = 225, Y = 200 });
        for (uint g = 1; g <= 12; g++) cap.frontierHomeGuard.Add(9100 + g);
        sink.Clear();
        cap.nextFrontierHire = 0;
        hud.gold = 500;
        hud.total_food = 50;
        hud.peasants_available_for_troops = 6;
        bool hiredMoatEng = cap.RecruitFrontierMoat(25600, &hud);
        RequireSC(hiredMoatEng && sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ENGINEER,
            "RecruitFrontierMoat must reserve 2 engineers for standing Mangonel rather than counting them as spare diggers");
        cap.nextMoatSurvey = 999999;
        cap.nextMoatOrder = 0;
        cap.activeOrder = null;
        cap.markingMoat = null;
        cap.frontierDiggers.Clear();
        bool dugWithReservedOnly = cap.RunFrontierMoat(25700, &hud, new List<Soldier> { mango1, e3, e4 }, fullSites);
        RequireSC(!dugWithReservedOnly && cap.frontierDiggers.Count == 0,
            "RunFrontierMoat must not pull the 2 engineers reserved for a standing tower Mangonel onto moat digging");
        var e5 = new Soldier { Id = 334, Serial = 334, Owner = 1, Type = Engineer, X = 188, Y = 200, Health = 1000, MaxHealth = 1000 };
        cap.RunFrontierMoat(25800, &hud, new List<Soldier> { mango1, e3, e4, e5 }, fullSites);
        RequireSC(cap.frontierDiggers.Contains(e5.Serial) && !cap.frontierDiggers.Contains(e3.Serial) && !cap.frontierDiggers.Contains(e4.Serial),
            "RunFrontierMoat may assign a 3rd spare engineer while keeping the 2 Mangonel engineers reserved");
        cap.frontierMoat.Clear();
        cap.frontierDiggers.Clear();
        cap.markingMoat = null;

        // 3K. Captain.CanBuildEngineersGuild respects opening economy safety and unlocks with standing artillery tower.
        var guildHud = default(E.PlayStateReturnData);
        guildHud.gold = 400; guildHud.total_food = 40;
        RequireSC(cap.CanBuildEngineersGuild(5000, &guildHud, fullSites),
            "CanBuildEngineersGuild must allow building EngineersGuild once SquareTower + opening core + 400g/40 food stand");
        guildHud.total_food = 20;
        RequireSC(!cap.CanBuildEngineersGuild(5000, &guildHud, fullSites),
            "CanBuildEngineersGuild must block when food < 30 to protect opening economy");
        guildHud.total_food = 40;
        RequireSC(!cap.CanBuildEngineersGuild(5000, &guildHud, new List<Building> { keep, granary, market, barracks, armoury }),
            "without a standing Square/Round tower, EngineersGuild must stay gated before tick 8000");
    }

    // =========================================================================
    // 4. Automatic Wall & Gate Breach Repair, Enemy-Proximity Gating & No Unit Trapping
    // =========================================================================
    private static void CheckAutomaticWallAndGateBreachRepairAndProximityGating()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 200 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 420, Y = 200 };
        var market = new Building { Id = 15, Owner = 1, Type = Market, X = 172, Y = 206 };
        var barracks = new Building { Id = 16, Owner = 1, Type = StoneBarracks, X = 168, Y = 200 };
        var sites = new List<Building> { keep, enemyKeep, market, barracks };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var plan = BuildSCBoxEnclosure(keep, 156, 204, 176, 224, 204, 200, GateEastWestMapper);
        var gate = PaintGateAndWalls(plan, sites, tiles, 1, 200);

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(SCKey(x, y), out t) ? t : SCOpenGround();
        };

        CounterplayOrderSink sink;
        var cap = CreateCounterplayCaptain("The Orchard Keeper", keep, enemyKeep, read, plan, out sink);
        cap.counts[Market] = 1;
        cap.counts[StoneBarracks] = 1;
        cap.counts[Stockpile] = 4;
        cap.curtain = plan.Sites.Select(LocalSite).ToList();
        cap.enclosed = true;

        // 4A. ReconcileLayerSites must record standing walls and gatehouses even while frontierThreat > 0.
        cap.frontierThreat = 5;
        cap.ReconcileLayerSites(30000, sites);
        RequireSC(!cap.HasObservedLayerBreach(sites), "intact observed perimeter must not report a breach");

        // Breach both a previously-standing wall segment (204, 212) AND the standing gatehouse (204, 200)!
        var wallSite = cap.curtain.First(s => s.Mapper == WallMapper && s.X == 204 && s.Y == 212);
        var gateSite = cap.curtain.First(s => IsStoneGateMapper(s.Mapper) && s.X == 204 && s.Y == 200);
        tiles.Remove(SCKey(wallSite.X, wallSite.Y));
        sites.Remove(gate);
        for (int dx = -2; dx <= 2; dx++) for (int dy = -2; dy <= 2; dy++)
            tiles.Remove(SCKey(gateSite.X + dx, gateSite.Y + dy));

        RequireSC(cap.HasObservedLayerBreach(sites),
            "destroying previously-standing wall & gate must trigger HasObservedLayerBreach");
        var breached = cap.ObservedBreachedSites(sites);
        RequireSC(breached.Count == 2 && breached.Any(s => IsStoneGateMapper(s.Mapper)) && breached.Any(s => s.X == 204 && s.Y == 212),
            "ObservedBreachedSites must list both the fallen gatehouse and breached wall segment (got " + breached.Count + ")");

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 30100;
        hud.gold = 400;
        hud.total_food = 50;
        hud.popularity = 70;
        hud.resources[GoodStone] = 30;
        hud.trade_buy_costs[GoodStone] = 40;
        var own = sites.Where(b => b.Owner == 1).ToList();

        // 4B. Enemy inside engine build-block proximity pauses repair cleanly WITHOUT burning Tries or locking out!
        var closeEnemyAtGate = new Soldier { Id = 401, Serial = 401, Owner = 2, Type = Swordsman, X = 214, Y = 200, Health = 1000, MaxHealth = 1000 }; // dist 10 <= 16
        var closeEngineerAtWall = new Soldier { Id = 402, Serial = 402, Owner = 2, Type = Engineer, X = 214, Y = 212, Health = 1000, MaxHealth = 1000 }; // dist 10 <= 14
        cap.observedAllEnemyUnits = new List<Soldier> { closeEnemyAtGate, closeEngineerAtWall };
        cap.observedEnemyTroops = new List<Soldier> { closeEnemyAtGate };

        RequireSC(cap.BreachRepairBlockedByEnemies(gateSite) && cap.BreachRepairBlockedByEnemies(wallSite),
            "enemies (including enemy engineers) inside build-block radius must block breach repair");
        sink.Clear();
        bool builtWhileBlocked = cap.BuildCurtain(30100, &hud, own, sites, false);
        RequireSC(!builtWhileBlocked && sink.StartedMappers.Count == 0 && sink.PlacedMappers.Count == 0,
            "BuildCurtain must pause wall & gate breach repair while enemies are inside build-block proximity");
        RequireSC(gateSite.Tries == 0 && wallSite.Tries == 0 && gateSite.Next == 0 && wallSite.Next == 0,
            "enemy-proximity pause must NOT burn site.Tries or set a long site.Next cooldown");

        // 4C. Once enemies clear outside build-block radius -> IMMEDIATELY replace destroyed gatehouse FIRST,
        //     then IMMEDIATELY re-seal the breached wall segment on the next build tick!
        cap.observedAllEnemyUnits = new List<Soldier> {
            new Soldier { Id = 401, Serial = 401, Owner = 2, Type = Swordsman, X = 225, Y = 200, Health = 1000, MaxHealth = 1000 }, // dist 21 > 16
            new Soldier { Id = 402, Serial = 402, Owner = 2, Type = Engineer, X = 225, Y = 212, Health = 1000, MaxHealth = 1000 }   // dist 21 > 14
        };
        cap.observedEnemyTroops = cap.observedAllEnemyUnits.Where(u => u.Type != Engineer).ToList();
        sink.Clear();
        bool replacedGate = cap.BuildCurtain(30110, &hud, own, sites, false);
        RequireSC(replacedGate && sink.PlacedMappers.Count == 1 &&
            sink.PlacedMappers[0][0] == GateEastWestMapper &&
            sink.PlacedMappers[0][1] == gateSite.X && sink.PlacedMappers[0][2] == gateSite.Y,
            "once enemies clear, BuildCurtain must immediately prioritize replacing the destroyed gatehouse first");

        // Restore standing gatehouse in world; verify wall re-seals immediately at +20 ticks!
        var newGate = new Building { Id = 201, Owner = 1, Type = InnerGate, X = gateSite.X - 2, Y = gateSite.Y - 2, Health = 2000, MaxHealth = 2000 };
        sites.Add(newGate);
        own.Add(newGate);
        for (int dx = -2; dx <= 2; dx++) for (int dy = -2; dy <= 2; dy++) {
            bool lane = dy == 0;
            tiles[SCKey(gateSite.X + dx, gateSite.Y + dy)] = new E.LogicDebugInfo {
                structure_layer = newGate.Id, path_connection_layer = lane ? 1 : 0,
                path_linkage_layer = lane ? (0x04 | 0x40) : 0, height_layer = 8, default_height_layer = 8, logic_layer = 0x8000
            };
        }

        // 4D. Friendly ground unit standing directly on breached wall tile pauses without trapping or burning Tries.
        cap.observedOwnTroops = new List<Soldier> {
            new Soldier { Id = 450, Serial = 450, Owner = 1, Type = Crossbowman, X = wallSite.X, Y = wallSite.Y, Elevation = 0, Health = 1000, MaxHealth = 1000 }
        };
        sink.Clear();
        bool pausedForFriend = cap.BuildCurtain(30130, &hud, own, sites, false);
        RequireSC(!pausedForFriend && wallSite.Tries == 0 && sink.StartedMappers.Count == 0,
            "ground friendly unit on breached wall tile must pause placement without burning Tries");

        // Friendly unit steps off -> wall immediately re-seals!
        cap.observedOwnTroops[0].X = 195;
        sink.Clear();
        bool resealedWall = cap.BuildCurtain(30140, &hud, own, sites, false);
        RequireSC(resealedWall && cap.drawing == wallSite && sink.StartedMappers.Count == 1 && sink.StartedMappers[0] == WallMapper,
            "once friendly unit clears breached wall tile, BuildCurtain must immediately re-seal the wall");
        cap.drawing = null;
        tiles[SCKey(wallSite.X, wallSite.Y)] = SCWallTile(1);
        RequireSC(!cap.HasObservedLayerBreach(sites), "once gate and wall are restored, HasObservedLayerBreach must clear");

        // 4E. No interior unit trapping: zero standing gates + obstructed gate opening + only 1 remaining wall gap
        //     must refuse to seal interior units into a gateless box!
        sites.Remove(newGate);
        own.Remove(newGate);
        for (int dx = -2; dx <= 2; dx++) for (int dy = -2; dy <= 2; dy++) {
            tiles[SCKey(gateSite.X + dx, gateSite.Y + dy)] = new E.LogicDebugInfo {
                structure_layer = 999, path_connection_layer = 0, path_linkage_layer = 0,
                height_layer = 8, default_height_layer = 8, logic_layer = 0x8000
            };
        }
        tiles.Remove(SCKey(wallSite.X, wallSite.Y));
        wallSite.Confirmed = false; wallSite.Tries = 0; wallSite.Next = 0;
        RequireSC(cap.RepairWallWouldTrapInterior(wallSite, sites),
            "closing the sole remaining wall gap when zero gates stand and gate gap is obstructed must be blocked to prevent trapping interior units");
        sink.Clear();
        bool trapped = cap.BuildCurtain(30200, &hud, own, sites, false);
        RequireSC(!trapped && sink.StartedMappers.Count == 0,
            "BuildCurtain must not seal the final exit of a gateless enclosure");

        // 4F. Tier 1 inner-ring breach via LayerRepairWork() when shared has advanced to Tier 2,
        //     and missing Tier 1 gate's 5x5 footprint (<=3) remains protected against wall overbuild!
        var outerPlan = BuildSCBoxEnclosure(keep, 144, 216, 164, 236, 216, 200, GateEastWestMapper);
        var outerGate = PaintGateAndWalls(outerPlan, sites, tiles, 1, 202);
        own.Add(outerGate);
        cap.previousPerimeters.Add(plan);
        cap.shared = outerPlan;
        cap.ringStage = 2;
        cap.curtain = outerPlan.Sites.Select(LocalSite).ToList();
        // Restore inner gate tile clear (destroyed gate) and keep wallSite breached on inner ring.
        for (int dx = -2; dx <= 2; dx++) for (int dy = -2; dy <= 2; dy++)
            tiles.Remove(SCKey(gateSite.X + dx, gateSite.Y + dy));
        cap.layerRepairSites.Clear();
        RequireSC(cap.HasObservedLayerBreach(sites),
            "inner Tier 1 gate/wall breach via previousPerimeters must be detected while shared is Tier 2");
        var nearInnerGateWall = plan.Sites.Select(LocalSite).First(s => s.Mapper == WallMapper &&
            SupportDistance(s.X, s.Y, gateSite.X, gateSite.Y) == 3);
        RequireSC(cap.RepairWallWouldTrapInterior(nearInnerGateWall, sites),
            "wall tile within <=3 of a missing Tier 1 inner-ring gatehouse must be blocked from walling over gate footprint");
        cap.observedAllEnemyUnits = new List<Soldier>();
        cap.observedEnemyTroops = new List<Soldier>();
        sink.Clear();
        bool repairedInnerGate = cap.BuildCurtain(30300, &hud, own, sites, false);
        RequireSC(repairedInnerGate && sink.PlacedMappers.Count == 1 &&
            sink.PlacedMappers[0][0] == GateEastWestMapper &&
            sink.PlacedMappers[0][1] == gateSite.X && sink.PlacedMappers[0][2] == gateSite.Y,
            "BuildCurtain must repair fallen Tier 1 inner-ring gatehouse via LayerRepairWork() while Tier 2 is active");

        // 4G. Emergency breach stone purchase in TradeFrontierStone when stone=0 and gold=400.
        hud.resources[GoodStone] = 0;
        hud.gold = 400;
        hud.total_food = 40;
        hud.popularity = 65;
        cap.nextStoneTrade = 0;
        sink.Clear();
        bool boughtStone = cap.TradeFrontierStone(30400, &hud);
        RequireSC(boughtStone && sink.Bought.Contains(Enums.Goods.STORED_STONE_BLOCKS),
            "TradeFrontierStone must buy emergency stone when an observed breach exists and stone is 0");
    }
}
