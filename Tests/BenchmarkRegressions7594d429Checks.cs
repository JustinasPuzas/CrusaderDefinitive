using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Web.Script.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class BenchmarkRegressions7594d429Checks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: BenchmarkRegressions7594d429Checks (WarRoom 250v102 defend/1-catapult/Outnumbered/raid-vs-boom, replacements separate cooldown + open-breach Strike enemy lord, unsealed keep 80-troop guard + wartime CombatSurge dwell).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckBenchmarkRegressions7594d429All();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class Reg7594OrderSink : INativeOrderSink
    {
        public struct MapCall { public int Mapper, X, Y, MouseState; }
        public readonly List<MapCall> Placed = new List<MapCall>();
        public readonly List<MapCall> Deleted = new List<MapCall>();

        public int GameAction(int action, int structureId, int value, int value2) { return 1; }
        public int StartMapAction(int mapper) { return 1; }
        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState)
        {
            if (mouseState == 1)
            {
                var call = new MapCall { Mapper = mapper, X = x, Y = y, MouseState = mouseState };
                if (mapper == (int)Enums.eMappers.MAPPER_DELETE) Deleted.Add(call);
                else Placed.Add(call);
            }
            return 1;
        }
        public void SetAppMode(int appMode, int appSubMode) { }
        public void Clear() { Placed.Clear(); Deleted.Clear(); }
    }

    internal static void CheckBenchmarkRegressions7594d429All()
    {
        CheckWarRoom250Vs102NoStickyDefendNoOutnumberedAndNoSingleCatapultAbort();
        CheckWartimeBoomDoesNotSuppressEconomyRaidsWithDefensiveSurplus();
        CheckReplacementsSeparateCooldownAndOpenBreachStrikeEnemyLord();
        CheckUnsealedKeep80OutpostTroopsGuardAndWartimeCombatSurgeDwell();
    }

    private static void Require75(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("BenchmarkRegressions7594d429 check failed: " + reason);
    }

    private static int Cell75(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo Open75(byte height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = 0x00
        };
    }

    private static E.LogicDebugInfo Wall75(int ownerSeat, byte height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    private static TeamEnclosure BuildBox75(Building keep, int left, int right, int top, int bottom, int gateX, int gateY)
    {
        var sites = new List<TeamEnclosure.Site>();
        for (int x = left; x <= right; x++)
        {
            if (Math.Abs(x - gateX) > 2 || Math.Abs(top - gateY) > 2)
                sites.Add(new TeamEnclosure.Site { X = x, Y = top, Mapper = WallMapper });
            if (Math.Abs(x - gateX) > 2 || Math.Abs(bottom - gateY) > 2)
                sites.Add(new TeamEnclosure.Site { X = x, Y = bottom, Mapper = WallMapper });
        }
        for (int y = top + 1; y < bottom; y++)
        {
            if (Math.Abs(left - gateX) > 2 || Math.Abs(y - gateY) > 2)
                sites.Add(new TeamEnclosure.Site { X = left, Y = y, Mapper = WallMapper });
            if (Math.Abs(right - gateX) > 2 || Math.Abs(y - gateY) > 2)
                sites.Add(new TeamEnclosure.Site { X = right, Y = y, Mapper = WallMapper });
        }
        sites.Add(new TeamEnclosure.Site { X = gateX, Y = gateY, Mapper = GateEastWestMapper });
        using (var ms = new MemoryStream())
        {
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(1);
                bw.Write(left); bw.Write(right); bw.Write(top); bw.Write(bottom);
                bw.Write(0); bw.Write(0);
                bw.Write(1);
                bw.Write(keep.Owner); bw.Write(keep.X); bw.Write(keep.Y);
                bw.Write(sites.Count);
                foreach (var s in sites)
                {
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

    private static void MaterializeBox75(TeamEnclosure plan, List<Building> buildings, Dictionary<int, E.LogicDebugInfo> tiles, int owner, int gateId, bool completeWalls)
    {
        int wallCount = 0;
        foreach (var s in plan.Sites)
        {
            if (IsStoneGateMapper(s.Mapper))
            {
                var gate = new Building { Id = gateId, Owner = owner, Type = InnerGate, X = s.X - 2, Y = s.Y - 2, Health = 2000, MaxHealth = 2000 };
                buildings.Add(gate);
                for (int dx = 0; dx <= 4; dx++) for (int dy = 0; dy <= 4; dy++)
                {
                    var t = Open75();
                    t.structure_layer = gate.Id;
                    tiles[Cell75(gate.X + dx, gate.Y + dy)] = t;
                }
            }
            else if (s.Mapper == WallMapper && !s.TowerAccess)
            {
                wallCount++;
                if (completeWalls || wallCount <= 12)
                    tiles[Cell75(s.X, s.Y)] = Wall75(owner);
            }
        }
    }

    private static void PaintStructure75(Dictionary<int, E.LogicDebugInfo> tiles, Building b, int width)
    {
        for (int dx = 0; dx < width; dx++)
            for (int dy = 0; dy < width; dy++)
            {
                var t = Open75();
                t.structure_layer = (ushort)b.Id;
                t.path_connection_layer = 0;
                t.path_linkage_layer = 0;
                tiles[Cell75(b.X + dx, b.Y + dy)] = t;
            }
    }

    private static Captain CreateCaptain75(string lord, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, TeamEnclosure enclosure, out Reg7594OrderSink sink,
        int[] opponentSeats = null, int[] allySeats = null)
    {
        sink = new Reg7594OrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) =>
            typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(cap, val);
        set("matchId", Guid.NewGuid().ToString("N"));
        set("wireJson", new JavaScriptSerializer());
        set("seat", keep.Owner);
        set("opponents", new HashSet<int>(opponentSeats ?? new[] { enemyKeep.Owner }));
        set("alliedLords", new HashSet<int>(allySeats ?? new int[0]));
        set("frontierName", lord);
        set("specialty", FrontierLords.Role(lord));
        set("frontierLeader", true);
        set("frontierAdviser", "local");
        set("frontierTeam", 1);
        set("frontierMilestone", "automatic");
        set("posture", "balanced");
        set("focus", "balanced");
        set("adviceTick", -1);
        set("lastSnapshot", -1000);
        set("advicePlans", new List<object>());
        set("frontierBuilders", allySeats == null || allySeats.Length == 0 ? new[] { keep.Owner } : new[] { keep.Owner }.Concat(allySeats).ToArray());
        set("home", keep);
        set("enemy", enemyKeep);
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
        set("deposits", new Dictionary<int, List<int>>());
        set("stoneSiteTries", new Dictionary<int, int>());
        set("mineralRetryAfter", new Dictionary<int, int>());
        set("events", new List<object>());
        set("closedWorkerGates", new Dictionary<int, ClosedWorkerGate>());
        set("allyDefenses", new Dictionary<int, AllyDefenses>());
        set("curtain", new List<Site>());
        set("previousPerimeters", new List<TeamEnclosure>());
        set("layerObservedSites", new HashSet<string>());
        set("layerCapacity", new Dictionary<TeamEnclosure, List<TeamEnclosure.CapacitySite>>());
        set("layerRejectedSites", new Dictionary<string, int>());
        set("layerServiceDiagnostics", new Dictionary<string, int>());
        set("layerPlacementRetryAfter", new Dictionary<string, int>());
        set("layerServiceAttempts", new List<LayerServiceAttempt>());
        set("castleServiceChanges", new List<object>());
        set("castleLayerChanges", new List<object>());
        set("layerRepairSites", new Dictionary<TeamEnclosure, List<Site>>());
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
        set("marketRequests", new int[(int)Enums.Goods.Count]);
        set("settlementRequests", new Dictionary<int, SettlementRequest>());
        set("estateRetries", new Dictionary<int, EstateRetry>());
        set("observedWorkplaceSlots", new Dictionary<int, int>());
        set("orchardTimeouts", new Dictionary<int, int>());
        set("innTimeouts", new Dictionary<int, int>());
        set("stockpileSiteRetryAfter", new Dictionary<int, int>());
        set("ownFletchers", new HashSet<int>());
        set("ownPoleturners", new HashSet<int>());
        set("observedEnemyTroops", new List<Soldier>());
        set("workforce", new WorkforceBudget());
        set("timberOutput", new WorkforceOutput());
        set("foodOutput", new WorkforceOutput());
        set("pendingTrades", new List<ReplayTrade>());
        set("placement", new Random(7594));
        cap.peaceActive = false;
        cap.peaceMinutes = 10;
        cap.peaceEndTick = 1000;
        return cap;
    }

    private static List<Soldier> MakeUnits75(ref uint serial, int owner, int type, int count, int x, int y, int spread = 4)
    {
        var list = new List<Soldier>();
        for (int i = 0; i < count; i++)
            list.Add(new Soldier {
                Id = (int)serial, Serial = serial++, Owner = owner, Type = type,
                X = x + (i % spread), Y = y + (i / spread) % spread,
                Health = 1000, MaxHealth = 1000
            });
        return list;
    }

    // =========================================================================
    // 1. P0: WarRoom 250 vs 102 (2.54x) with HomeThreatCount == 2 & 1 catapult
    //    stays offensive (counterpush), never defend, never "Outnumbered",
    //    and DefendFrontierCastle does NOT abort active 148-troop push over 1 catapult.
    // =========================================================================
    private static void CheckWarRoom250Vs102NoStickyDefendNoOutnumberedAndNoSingleCatapultAbort()
    {
        var tSup = new LocalStrategyTelemetry {
            Tick = 90000,
            PeaceActive = false,
            OwnKeepSealed = true,
            HasEconomy = true,
            Gold = 800,
            Food = 90,
            OwnArmyCount = 250,
            OwnArmyPower = 750.0,
            EnemyArmyCount = 102,
            EnemyArmyPower = 295.0, // 2.54x superiority!
            HomeThreatCount = 2,
            HomeThreatPower = 6.0,
            EnemySiegeThreatCount = 1, // 1 single enemy catapult!
            HasHomeBreach = false,
            CastleDefenseActive = false,
            EnemyFortified = true,
            EnemyBreachOpen = false
        };

        Require75(!IsAcuteDefenseCondition(tSup),
            "250 vs 102 (2.54x) with HomeThreatCount==2 and 1 enemy catapult must NOT trigger IsAcuteDefenseCondition");

        // Starting from balanced -> enters counterpush, never defend, never logs "Outnumbered".
        var dFromBal = EvaluateLocalStrategy(tSup, "balanced", "army", true, 85000, 85000, false);
        Require75(dFromBal.Posture == "counterpush" && !dFromBal.Reason.Contains("Outnumbered"),
            "250 vs 102 with 2 stray raiders + 1 catapult must stay offensive (counterpush), got " +
            dFromBal.Posture + " (" + dFromBal.Reason + ")");

        // Already in defend (dwell expired) -> MUST EXIT defend to counterpush instead of sticky stayDefend!
        var dFromDef = EvaluateLocalStrategy(tSup, "defend", "fortify", true, 85000, 85000, false);
        Require75(dFromDef.Posture == "counterpush" && !dFromDef.Reason.Contains("Outnumbered"),
            "250 vs 102 already in defend after dwell with HomeThreatCount==2 + 1 catapult must EXIT defend to counterpush, got " +
            dFromDef.Posture + " (" + dFromDef.Reason + ")");

        // Even during dwell hold inside defend when ratio >= 1.0, reason must NEVER say "Outnumbered"!
        var dDwellHold = EvaluateLocalStrategy(tSup, "defend", "fortify", true, 89600, 89600, false);
        Require75(!dDwellHold.Reason.Contains("Outnumbered"),
            "Reason string must NEVER claim 'Outnumbered' when ratio >= 1.0 (got: " + dDwellHold.Reason + ")");

        // Genuine home danger MUST still preempt into defend even at 250 vs 102!
        var tLord = tSup; tLord.LordEndangered = true;
        Require75(IsAcuteDefenseCondition(tLord) && EvaluateLocalStrategy(tLord, "counterpush", "army", true, 89900, 89900, false).Posture == "defend",
            "LordEndangered must always preempt into defend");

        var tHeavy = tSup; tHeavy.HomeThreatCount = 12; tHeavy.HomeThreatPower = 48.0;
        Require75(IsAcuteDefenseCondition(tHeavy) && EvaluateLocalStrategy(tHeavy, "counterpush", "army", true, 89900, 89900, false).Posture == "defend",
            "Serious home assault (>=10 enemies) must still preempt into defend");

        var tGuardOvermatched = tSup; tGuardOvermatched.HomeGuardCount = 6; tGuardOvermatched.HomeGuardPower = 20.0;
        tGuardOvermatched.HomeThreatCount = 4; tGuardOvermatched.HomeThreatPower = 16.0; // >= 20 * 0.75 = 15
        Require75(IsAcuteDefenseCondition(tGuardOvermatched) && EvaluateLocalStrategy(tGuardOvermatched, "counterpush", "army", true, 89900, 89900, false).Posture == "defend",
            "HomeThreatPower >= HomeGuardPower * 0.75 must still preempt into defend");

        var tBreachInvasion = tSup; tBreachInvasion.HasHomeBreach = true; tBreachInvasion.HomeThreatCount = 4; tBreachInvasion.HomeThreatPower = 16.0;
        Require75(IsAcuteDefenseCondition(tBreachInvasion) && EvaluateLocalStrategy(tBreachInvasion, "counterpush", "army", true, 89900, 89900, false).Posture == "defend",
            "Active castle breach with enemy troops pouring inside must still preempt into defend");

        // End-to-end live WarRoom + DefendFrontierCastle: 148-troop marching push + 20 home guards
        // facing 1 enemy catapult + 2 stray raiders must NOT abort frontierMarching or lock WarRoom in defend!
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 200, Health = 2000, MaxHealth = 2000 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 520, Y = 200, Health = 2000, MaxHealth = 2000 };
        var granary = new Building { Id = 3, Owner = 1, Type = Granary, X = 188, Y = 200 };
        var market = new Building { Id = 4, Owner = 1, Type = Market, X = 188, Y = 208 };
        var enemyTower = new Building { Id = 10, Owner = 2, Type = SquareTower, X = 496, Y = 200, Health = 1500, MaxHealth = 1500 };
        var sites = new List<Building> { keep, enemyKeep, granary, market, enemyTower };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var plan = BuildBox75(keep, 156, 204, 176, 224, 204, 200);
        MaterializeBox75(plan, sites, tiles, 1, 200, completeWalls: true);
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t; return tiles.TryGetValue(Cell75(x, y), out t) ? t : Open75();
        };

        Reg7594OrderSink sink;
        var cap = CreateCaptain75("The Copper Rider", keep, enemyKeep, read, plan, out sink);
        cap.enclosed = true;
        cap.posture = "counterpush";
        cap.focus = "army";
        cap.localStrategyInitialized = true;
        cap.localPostureChangedTick = 90000;
        cap.localFocusChangedTick = 90000;
        cap.localStrategyEvaluatedTick = 99000;
        cap.objectiveSeat = enemyKeep.Owner;
        cap.frontierMarching = true;

        uint serial = 1000;
        var homeGuards = MakeUnits75(ref serial, 1, Crossbowman, 20, 184, 200);
        var marchers = MakeUnits75(ref serial, 1, Crossbowman, 80, 420, 200, 10)
            .Concat(MakeUnits75(ref serial, 1, Sword, 68, 424, 200, 10)).ToList();
        foreach (var u in marchers) cap.frontierColumn.Add(u.Serial);

        var farEnemies = MakeUnits75(ref serial, 2, Bow, 70, 515, 200, 10);
        var singleCata = new Soldier { Id = (int)serial, Serial = serial++, Owner = 2, Type = FieldCatapult, X = 236, Y = 200, Health = 1000, MaxHealth = 1000 };
        var twoRaiders = MakeUnits75(ref serial, 2, Bow, 2, 226, 200);
        var allTroops = homeGuards.Concat(marchers).Concat(farEnemies).Concat(new[] { singleCata }).Concat(twoRaiders).ToList();
        var ours = allTroops.Where(u => u.Owner == 1).ToList();
        var foes = allTroops.Where(u => u.Owner == 2).ToList();

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 99150;
        hud.gold = 900;
        hud.total_food = 90;

        cap.SurveyFrontierArmy(99150, allTroops, sites);
        cap.WarRoom(99150, &hud, sites, allTroops);
        Require75(cap.posture == "counterpush",
            "Live WarRoom must NOT preempt 148-troop marching push into defend over 1 catapult + 2 stray raiders (got " + cap.posture + ")");

        cap.DefendFrontierCastle(99150, ours, foes, sites);
        Require75(cap.frontierMarching && cap.frontierColumn.Count >= 140 && cap.castleDefenseStarted == 0,
            "DefendFrontierCastle must NOT abort 148-troop push or latch castleDefenseStarted over 1 catapult + 2 raiders (marching=" +
            cap.frontierMarching + ", col=" + cap.frontierColumn.Count + ", castleDefenseStarted=" + cap.castleDefenseStarted + ")");

        // Contrast: genuine 14-Swordsman assault on our keep while column is away MUST trigger castle defense & recall!
        var seriousAttack = MakeUnits75(ref serial, 2, Swordsman, 14, 206, 200);
        var heavyFoes = foes.Concat(seriousAttack).ToList();
        cap.DefendFrontierCastle(99250, ours, heavyFoes, sites);
        Require75(cap.castleDefenseStarted == 99250 && !cap.frontierMarching,
            "Genuine 14-Swordsman assault at keep must latch castleDefenseStarted and recall marching column");
    }

    // =========================================================================
    // 2. P0: Wartime boom/economy (gold < 180) must NOT suppress profitable economy
    //    raids once army holds safe defensive surplus (Crater Lake 17 -> 0 regression).
    // =========================================================================
    private static void CheckWartimeBoomDoesNotSuppressEconomyRaidsWithDefensiveSurplus()
    {
        var tRaidSurplus = new LocalStrategyTelemetry {
            Tick = 50000,
            PeaceActive = false,
            OwnKeepSealed = true,
            HasEconomy = true,
            Gold = 120, // < 180 because army just spent gold recruiting!
            Food = 45,
            OwnArmyCount = 26,
            OwnArmyPower = 78.0,
            EnemyArmyCount = 34,
            EnemyArmyPower = 102.0, // 0.76x (safe defensive surplus at home, below 0.80x non-cav raid posture enter)
            HomeThreatCount = 0,
            HasRaidOpportunity = true,
            Specialty = FrontierLords.Specialty.Siege
        };
        var d = EvaluateLocalStrategy(tRaidSurplus, "balanced", "army", true, 45000, 45000, false);
        Require75(d.Posture != "boom",
            "Wartime gold < 180 with safe defensive army surplus & exposed enemy industry must NOT enter boom (got " +
            d.Posture + "/" + d.Focus + ")");

        // Real food crisis (Food == 16) in quiet wartime STILL enters boom/economy.
        var tFamine = tRaidSurplus;
        tFamine.Food = 16;
        var dFamine = EvaluateLocalStrategy(tFamine, "balanced", "army", true, 45000, 45000, false);
        Require75(dFamine.Posture == "boom" && dFamine.Focus == "economy",
            "Genuine wartime food crisis (food=16) must still enter boom/economy (got " + dFamine.Posture + "/" + dFamine.Focus + ")");
    }

    // =========================================================================
    // 3. P0: replacements must NOT burn main column nextMarch cooldown, AND
    //    Enemy breach open advances staged column straight to Strike enemy lord!
    // =========================================================================
    private static void CheckReplacementsSeparateCooldownAndOpenBreachStrikeEnemyLord()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 200, Health = 2000, MaxHealth = 2000 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 526, Y = 399, Health = 2000, MaxHealth = 2000 };
        var enemyTower = new Building { Id = 10, Owner = 2, Type = SquareTower, X = 500, Y = 399, Health = 1500, MaxHealth = 1500 };
        var sites = new List<Building> { keep, enemyKeep, enemyTower };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var plan = BuildBox75(keep, 156, 204, 176, 224, 204, 200);
        MaterializeBox75(plan, sites, tiles, 1, 200, completeWalls: true);
        // Paint an intact enemy curtain around enemyKeep (526, 399) covering all FindBreach offset=-27..27 rays so breachPassable == false until breach opens!
        for (int x = 490; x <= 568; x++) { tiles[Cell75(x, 363)] = Wall75(2); tiles[Cell75(x, 441)] = Wall75(2); }
        for (int y = 363; y <= 441; y++) { tiles[Cell75(490, y)] = Wall75(2); tiles[Cell75(568, y)] = Wall75(2); }
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t; return tiles.TryGetValue(Cell75(x, y), out t) ? t : Open75();
        };

        Reg7594OrderSink sink;
        var cap = CreateCaptain75("The Copper Rider", keep, enemyKeep, read, plan, out sink);
        cap.enclosed = true;
        cap.posture = "counterpush";
        cap.focus = "army";
        cap.enemyLord = new Soldier { Id = 50, Serial = 50, Owner = 2, Type = LordChimp, X = 529, Y = 402, Health = 120000, MaxHealth = 120000 };
        cap.frontierLord = new Soldier { Id = 51, Serial = 51, Owner = 1, Type = LordChimp, X = 183, Y = 203, Health = 120000, MaxHealth = 120000 };

        // Staging point (428, 399) is 98 tiles west of enemyKeep (526, 399) — realistic trebuchet standoff (> old 90-tile bug!).
        cap.batteryOwner = 2;
        cap.objectiveSeat = enemyKeep.Owner;
        cap.batteryX = 428;
        cap.batteryY = 399;
        cap.batteryChosen = 150000;
        cap.frontierMarching = true;
        cap.columnDepartureSize = 176;
        cap.nextBattery = 150000; cap.nextBombard = 150000; cap.nextBatteryScreen = 150000; cap.nextBatteryFormation = 150000;

        uint serial = 3000;
        var homeGuards = MakeUnits75(ref serial, 1, Crossbowman, 16, 183, 200);
        // 176 staged troops right around (428, 399) in frontierColumn (spread over 14x14 blob)
        var stagedMelee = MakeUnits75(ref serial, 1, Sword, 96, 420, 392, 14);
        var stagedRanged = MakeUnits75(ref serial, 1, Crossbowman, 80, 418, 395, 14);
        var staged = stagedMelee.Concat(stagedRanged).ToList();
        foreach (var u in staged) cap.frontierColumn.Add(u.Serial);

        // 23 freshly recruited replacements at home (NOT in frontierColumn!)
        var freshReplacements = MakeUnits75(ref serial, 1, Crossbowman, 23, 186, 204);
        var enemyDefenders = MakeUnits75(ref serial, 2, Bow, 40, 522, 399, 8);
        var troops = homeGuards.Concat(staged).Concat(freshReplacements).Concat(enemyDefenders).ToList();
        var ours = troops.Where(u => u.Owner == 1).ToList();
        var foes = troops.Where(u => u.Owner == 2).ToList();

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 126500;
        hud.gold = 1000;
        hud.total_food = 100;

        // Part A: Before breach opens, main column nextMarch is 127100. At 126500, dispatching waiting replacements
        // must use its OWN cooldown, rally only the reinforcements to staging, and MUST NOT burn main column's nextMarch (127100)!
        cap.enemyFortDestroyed = false;
        cap.breachPassable = false;
        cap.breachTick = 0;
        cap.nextMarch = 127100;
        cap.SurveyFrontierArmy(126500, troops, sites);
        bool sentRepl = cap.RunFrontierSiege(126500, ours, foes, sites, &hud);
        Require75(sentRepl && cap.orderName == "Castle rally outside fire" &&
            cap.orderSerials.Count >= 23 && cap.orderSerials.Count < 40,
            "Waiting replacements should rally independently while main column waits on cooldown (sent=" +
            sentRepl + ", order=" + cap.orderName + ", count=" + cap.orderSerials.Count + ")");
        Require75(cap.nextMarch == 127100,
            "Dispatching replacements must NEVER burn main column's nextMarch cooldown (expected 127100, got " + cap.nextMarch + ")");

        // Part B: Now Enemy breach open fires (enemyFortDestroyed = true) AND another 23 replacements arrive at home!
        // At t=127100 (main column nextMarch ready), staged 176-troop column MUST charge straight to "Strike enemy lord"
        // instead of ordering 23 replacements or re-ordering 192 troops back to staging (428, 399)!
        var secondReplacements = MakeUnits75(ref serial, 1, Sword, 23, 186, 205);
        troops.AddRange(secondReplacements);
        ours = troops.Where(u => u.Owner == 1).ToList();
        cap.enemyFortDestroyed = true;
        cap.destroyedFortX = 500;
        cap.destroyedFortY = 399;
        cap.breachTick = 0;
        cap.nextStorm = 0;
        cap.activeOrder = null;
        cap.SurveyFrontierArmy(127100, troops, sites);
        bool struck = cap.RunFrontierSiege(127100, ours, foes, sites, &hud);
        Require75(struck && cap.orderName == "Strike enemy lord" &&
            cap.orderX == cap.enemyLord.X && cap.orderY == cap.enemyLord.Y &&
            cap.orderSerials.Count >= 150,
            "With Enemy breach open and 176+ troops staged near (428,399), RunFrontierSiege must immediately advance to Strike enemy lord " +
            "(acted=" + struck + ", order=" + cap.orderName + ", target=" + cap.orderX + "," + cap.orderY + ", count=" + cap.orderSerials.Count + ")");

        // Part C: On the very next breach cooldown (127100 + 1200 = 128300), nextStorm must NOT desync & skip a tick!
        cap.activeOrder = null;
        bool secondWave = cap.RunFrontierSiege(cap.nextMarch, ours, foes, sites, &hud);
        Require75(secondWave && cap.orderName == "Strike enemy lord",
            "Next breach cooldown tick must keep pressing Strike enemy lord without nextStorm desync (acted=" +
            secondWave + ", order=" + cap.orderName + ")");
    }

    // =========================================================================
    // 4. P1: Unsealed keep with 80 outpost troops must NOT fire premature far
    //    Strike enemy lord (MP-Two Falls S1), AND wartime Neutral <-> CombatSurge
    //    Dancing Bear flips obey dwell hysteresis (Border Patrol 24 built / 20 demolished).
    // =========================================================================
    private static void CheckUnsealedKeep80OutpostTroopsGuardAndWartimeCombatSurgeDwell()
    {
        // Part A: Unsealed keep with 80 troops (MP-Two Falls S1 reproduction)
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 160, Y = 160, Health = 2000, MaxHealth = 2000 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 420, Y = 380, Health = 2000, MaxHealth = 2000 };
        var enemyPost = new Building { Id = 3, Owner = 2, Type = MercenaryPost, X = 410, Y = 380 };
        var sites = new List<Building> { keep, enemyKeep, enemyPost };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var plan = BuildBox75(keep, 136, 184, 136, 184, 184, 160);
        MaterializeBox75(plan, sites, tiles, 1, 200, completeWalls: false); // UNSEALED!
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t; return tiles.TryGetValue(Cell75(x, y), out t) ? t : Open75();
        };

        Reg7594OrderSink sink;
        var cap = CreateCaptain75("The Copper Rider", keep, enemyKeep, read, plan, out sink, new[] { 2, 3 });
        cap.enclosed = false;
        cap.posture = "counterpush";
        cap.focus = "army";
        cap.enemyLord = new Soldier { Id = 50, Serial = 50, Owner = 2, Type = LordChimp, X = 423, Y = 383, Health = 120000, MaxHealth = 120000 };

        uint serial = 5000;
        var troops = MakeUnits75(ref serial, 1, Crossbowman, 45, 164, 164, 8)
            .Concat(MakeUnits75(ref serial, 1, Sword, 35, 168, 164, 8)) // 80 outpost-inflated combat troops!
            .Concat(MakeUnits75(ref serial, 2, Bow, 12, 418, 380, 4)).ToList();
        var ours = troops.Where(u => u.Owner == 1).ToList();
        var foes = troops.Where(u => u.Owner == 2).ToList();
        var hud = default(E.PlayStateReturnData);
        hud.game_time = 43150;
        hud.gold = 600;
        hud.total_food = 70;

        cap.SurveyFrontierArmy(43150, troops, sites);
        bool marchedAt43k = cap.RunFrontierSiege(43150, ours, foes, sites, &hud);
        Require75(!marchedAt43k && !cap.frontierMarching,
            "Unsealed keep with 80 outpost-inflated troops at t=43150 must NOT fire premature far Strike enemy lord (order=" + cap.orderName + ")");

        cap.SurveyFrontierArmy(51650, troops, sites);
        bool marchedAt51k = cap.RunFrontierSiege(51650, ours, foes, sites, &hud);
        Require75(!marchedAt51k && !cap.frontierMarching,
            "Unsealed keep with 80 outpost-inflated troops at t=51650 must NOT fire premature far Strike enemy lord (order=" + cap.orderName + ")");

        // Once keep walls are actually sealed, the same 80-troop army fires cleanly!
        foreach (var s in plan.Sites.Where(p => p.Mapper == WallMapper && !p.TowerAccess))
            tiles[Cell75(s.X, s.Y)] = Wall75(1);
        cap.enclosed = true;
        cap.SurveyFrontierArmy(52000, troops, sites);
        bool marchedSealed = cap.RunFrontierSiege(52000, ours, foes, sites, &hud);
        Require75(marchedSealed && cap.frontierMarching && cap.orderName == "Strike enemy lord",
            "Once keep is physically sealed, 80-troop army must launch Strike enemy lord cleanly (order=" + cap.orderName + ")");

        // Part B: Wartime Neutral <-> CombatSurge Dancing Bear dwell hysteresis (no rapid build/demolish cycling!)
        var fKeep = new Building { Id = 1, Owner = 1, Type = 41, X = 250, Y = 250 };
        var fFoeKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 600 };
        var fTiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintStructure75(fTiles, fKeep, 7);
        Func<int, int, E.LogicDebugInfo> fRead = (px, py) => {
            E.LogicDebugInfo v; return fTiles.TryGetValue(Cell75(px, py), out v) ? v : Open75();
        };
        Reg7594OrderSink fSink;
        var fCap = CreateCaptain75("The Bellfounder", fKeep, fFoeKeep, fRead, null, out fSink);
        fCap.counts[Granary] = 1; fCap.counts[Market] = 1; fCap.counts[Stockpile] = 4;
        fCap.counts[Woodcutter] = 4; fCap.counts[Bakery] = 6; fCap.counts[IronMine] = 3; fCap.counts[Fletcher] = 3;
        fCap.workforce.Observe(Woodcutter, 0, 1, 1);
        fCap.workforce.Observe(Bakery, 0, 1, 1);
        fCap.timberOutput.Observe(59400, 10, true); fCap.timberOutput.Observe(59900, 40, true);
        fCap.foodOutput.Observe(59400, 10, true); fCap.foodOutput.Observe(59900, 40, true);
        fCap.peaceActive = false;
        fCap.frontierRoster[Crossbowman] = 40;
        fCap.frontierRoster[Sword] = 20;

        var fOwn = new List<Building> { fKeep };
        var fWorld = new List<Building> { fKeep, fFoeKeep };
        var fHud = default(E.PlayStateReturnData);
        fHud.game_time = 60000;
        fHud.population = 100;
        fHud.housing_cap = 112;
        fHud.popularity = 100;
        fHud.gold = 2000;
        fHud.total_food = 100;
        fHud.tax_popularity = -200;
        fHud.upcoming_total_popularity = 0; // BaseNonTaxPop25 = +200 (Neutral strongly beats CombatSurge when no battle bonus!)

        // Battle starts -> enters CombatSurge and builds Dancing Bear!
        fCap.frontierMarching = true;
        bool builtBear = fCap.ManageFrontierFearPosture(60000, &fHud, fOwn, fWorld, null);
        Require75(builtBear && fCap.frontierActiveFearTarget == FearPosture.CombatSurge && fSink.Placed.Count == 1,
            "Active wartime march with 60 troops should enter CombatSurge and place Dancing Bear");
        var bear = new Building { Id = 90, Serial = 900, Owner = 1, Type = DancingBear, X = fSink.Placed[0].X, Y = fSink.Placed[0].Y };
        fOwn.Add(bear); fWorld.Add(bear);
        PaintStructure75(fTiles, bear, 2);
        fCap.settlementRequests.Remove(DancingBear);
        fHud.good_things = 1;
        fHud.fear_factor = 1;
        fHud.fearFactor_popularity = 25;
        fHud.upcoming_total_popularity = 25;

        // Battle pauses for 2,400 ticks (previously > 1600 dwell immediately demolished Dancing Bears!):
        // Wartime CombatSurge dwell (>= 4800 ticks) must HOLD CombatSurge with 0 demolitions!
        fSink.Clear();
        fCap.frontierMarching = false;
        fCap.frontierThreat = 0;
        fHud.game_time = 62400;
        fCap.ManageFrontierFearPosture(62400, &fHud, fOwn, fWorld, null);
        Require75(fCap.frontierActiveFearTarget == FearPosture.CombatSurge && fSink.Deleted.Count == 0 && fSink.Placed.Count == 0,
            "Brief 2400-tick wartime lull must HOLD CombatSurge with 0 demolishes and 0 new builds (target=" +
            fCap.frontierActiveFearTarget + ", deleted=" + fSink.Deleted.Count + ", placed=" + fSink.Placed.Count + ")");

        // Extended 4800-tick wartime lull -> cleanly exits to Neutral and demolishes Dancing Bear!
        fHud.game_time = 64800;
        fCap.ManageFrontierFearPosture(64800, &fHud, fOwn, fWorld, null);
        Require75(fCap.frontierActiveFearTarget == FearPosture.Neutral && fSink.Deleted.Count == 1,
            "Sustained 4800-tick quiet wartime lull should cleanly transition CombatSurge -> Neutral");
        fOwn.Remove(bear); fWorld.Remove(bear);
        fHud.good_things = 0; fHud.fear_factor = 0; fHud.fearFactor_popularity = 0; fHud.upcoming_total_popularity = 0;

        // 500 ticks after teardown, another march/skirmish starts: Emergency 2 must NOT immediately bypass
        // wartime teardown cooldown and thrash Dancing Bears back up!
        fSink.Clear();
        fCap.frontierMarching = true;
        fHud.game_time = 65300;
        fCap.ManageFrontierFearPosture(65300, &fHud, fOwn, fWorld, null);
        Require75(fCap.frontierActiveFearTarget == FearPosture.Neutral && fSink.Placed.Count == 0,
            "Post-teardown wartime skirmish within cooldown must NOT immediately rebuild Dancing Bears (target=" +
            fCap.frontierActiveFearTarget + ", placed=" + fSink.Placed.Count + ")");
    }
}
