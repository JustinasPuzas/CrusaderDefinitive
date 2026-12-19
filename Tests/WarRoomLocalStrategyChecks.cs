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

internal static class WarRoomLocalStrategyChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: WarRoomLocalStrategyChecks (boom/defend/raid/counterpush transitions, hysteresis/dwell stability, transition-only advicePlans, FrontierSiege/FrontierSupport wiring, PostureAggression, safety guardrails).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckWarRoomLocalStrategyAll();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class WarRoomTestOrderSink : INativeOrderSink
    {
        public readonly List<Enums.eChimps> Recruited = new List<Enums.eChimps>();

        public int GameAction(int action, int structureId, int value, int value2)
        {
            if ((Enums.GameActionCommand)action == Enums.GameActionCommand.MakeTroop)
                Recruited.Add((Enums.eChimps)value);
            return 1;
        }

        public int StartMapAction(int mapper) { return 1; }
        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState) { return 1; }
        public void SetAppMode(int appMode, int appSubMode) { }
        public void Clear() { Recruited.Clear(); }
    }

    internal static void CheckWarRoomLocalStrategyAll()
    {
        CheckPostureAggressionFeature();
        CheckLocalDirectorTransitionsAndReplayPlans();
        CheckHysteresisAndNoOscillation();
        CheckTeamShareAndRemoteCompatibility();
        CheckFrontierSiegePostureAndFocusWiring();
        CheckFrontierSupportRaidVsTurtleCadence();
        CheckRecruitmentBiasAndSafetyGuardrails();
    }

    private static void RequireWR(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("WarRoomLocalStrategy check failed: " + reason);
    }

    private static int WRKey(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo WROpenGround(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = 0x00
        };
    }

    private static E.LogicDebugInfo WRWallTile(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    private static TeamEnclosure BuildWRBox(Building keep, int left, int right, int top, int bottom, int gateX, int gateY)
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
        sites.Add(new TeamEnclosure.Site { X = gateX, Y = gateY, Mapper = GateEastWestMapper });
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

    private static void MaterializeWRBox(TeamEnclosure plan, List<Building> buildings, Dictionary<int, E.LogicDebugInfo> tiles, int owner, int gateId, bool completeWalls)
    {
        int wallCount = 0;
        foreach (var s in plan.Sites) {
            if (IsStoneGateMapper(s.Mapper)) {
                var gate = new Building { Id = gateId, Owner = owner, Type = InnerGate, X = s.X - 2, Y = s.Y - 2, Health = 2000, MaxHealth = 2000 };
                buildings.Add(gate);
                for (int dx = 0; dx <= 4; dx++) for (int dy = 0; dy <= 4; dy++) {
                    var t = WROpenGround();
                    t.structure_layer = gate.Id;
                    tiles[WRKey(gate.X + dx, gate.Y + dy)] = t;
                }
            } else if (s.Mapper == WallMapper && !s.TowerAccess) {
                wallCount++;
                if (completeWalls || wallCount <= 12)
                    tiles[WRKey(s.X, s.Y)] = WRWallTile(owner);
            }
        }
    }

    private static Captain CreateWRCaptain(string lord, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, TeamEnclosure enclosure, out WarRoomTestOrderSink sink,
        int[] opponentSeats = null, int[] allySeats = null)
    {
        sink = new WarRoomTestOrderSink();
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
        set("gateTerrain", read);
        set("siegeTerrain", read);
        set("castleTerrain", read);
        set("layerTerrain", read);
        set("riderTerrain", read);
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
        set("workforce", new WorkforceBudget());
        set("timberOutput", new WorkforceOutput());
        set("foodOutput", new WorkforceOutput());
        set("pendingTrades", new List<ReplayTrade>());
        set("placement", new Random(438));
        cap.peaceActive = false;
        cap.peaceMinutes = 10;
        cap.peaceEndTick = 1000;
        return cap;
    }

    private static List<Soldier> MakeSoldiers(ref uint serial, int owner, int type, int count, int x, int y)
    {
        var list = new List<Soldier>();
        for (int i = 0; i < count; i++)
            list.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = owner, Type = type, X = x + (i % 4), Y = y + (i / 4) % 4, Health = 1000, MaxHealth = 1000 });
        return list;
    }

    // =========================================================================
    // 1. PostureAggression feature contract (FrontierRecruitPolicy compatibility)
    // =========================================================================
    private static void CheckPostureAggressionFeature()
    {
        RequireWR(PostureAggressionFor("defend") == 0.0, "defend aggression must be 0.0");
        RequireWR(PostureAggressionFor("fortify") == 0.0, "fortify aggression must be 0.0");
        RequireWR(PostureAggressionFor("boom") == 0.25, "boom aggression must be 0.25");
        RequireWR(PostureAggressionFor("balanced") == 0.5, "balanced aggression must be 0.5");
        RequireWR(PostureAggressionFor(null) == 0.5, "null posture aggression must default to 0.5");
        RequireWR(PostureAggressionFor("raid") == 0.75, "raid aggression must be 0.75");
        RequireWR(PostureAggressionFor("counterpush") == 1.0, "counterpush aggression must be 1.0");
        RequireWR(PostureAggressionFor("assault") == 1.0, "assault aggression must be 1.0");
        RequireWR(PostureAggressionFor("defend") < PostureAggressionFor("boom") &&
            PostureAggressionFor("boom") < PostureAggressionFor("balanced") &&
            PostureAggressionFor("balanced") < PostureAggressionFor("raid") &&
            PostureAggressionFor("raid") < PostureAggressionFor("counterpush"),
            "PostureAggressionFor must be strictly monotonic from defend -> boom -> balanced -> raid -> counterpush");
    }

    // =========================================================================
    // 2. Local director transitions: boom -> fortify -> raid -> defend -> counterpush + transition-only advicePlans
    // =========================================================================
    private static void CheckLocalDirectorTransitionsAndReplayPlans()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 200, Health = 2000, MaxHealth = 2000 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 420, Y = 200, Health = 2000, MaxHealth = 2000 };
        var granary = new Building { Id = 3, Owner = 1, Type = Granary, X = 188, Y = 200, Health = 1000, MaxHealth = 1000 };
        var market = new Building { Id = 4, Owner = 1, Type = Market, X = 188, Y = 208, Health = 1000, MaxHealth = 1000 };
        var enemyFarm = new Building { Id = 5, Owner = 2, Type = WheatFarm, X = 340, Y = 200, Health = 500, MaxHealth = 500 };
        var enemyTower = new Building { Id = 6, Owner = 2, Type = SquareTower, X = 408, Y = 200, Health = 1500, MaxHealth = 1500 };
        var sites = new List<Building> { keep, enemyKeep, granary, market, enemyFarm, enemyTower };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var plan = BuildWRBox(keep, 156, 204, 176, 224, 204, 200);
        MaterializeWRBox(plan, sites, tiles, 1, 200, completeWalls: false);

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(WRKey(x, y), out t) ? t : WROpenGround();
        };

        WarRoomTestOrderSink sink;
        var cap = CreateWRCaptain("The Copper Rider", keep, enemyKeep, read, plan, out sink);
        cap.peaceActive = true;
        cap.peaceEndClock = 30000;
        cap.enclosed = false;

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 1000;
        hud.gold = 220;
        hud.total_food = 25;
        var troops = new List<Soldier>();
        uint serial = 1000;

        // Phase A: Early peacetime -> boom / economy, zero disk I/O.
        cap.WarRoom(1000, &hud, sites, troops);
        RequireWR(cap.posture == "boom" && cap.focus == "economy" && cap.frontierMilestone == "economy",
            "Early peace should enter boom/economy/economy (got " + cap.posture + "/" + cap.focus + "/" + cap.frontierMilestone + ")");
        RequireWR(cap.adviceSource == "local" && cap.advicePlans.Count == 1,
            "Initial local transition must emit exactly 1 local advicePlans entry (got " + cap.advicePlans.Count + ")");
        RequireWR(!Directory.Exists(cap.AdviceFolder),
            "default=local WarRoom must never create remote AdviceFolder on disk");

        // Steady peacetime ticks across 18,000 ticks must NOT spam advicePlans.
        for (int t = 1050; t <= 12000; t += 50) {
            hud.game_time = t;
            cap.WarRoom(t, &hud, sites, troops);
        }
        RequireWR(cap.advicePlans.Count == 1,
            "Unchanged boom/economy over 11,000 ticks must keep advicePlans at 1 entry (got " + cap.advicePlans.Count + ")");

        // Phase B: Late peace with healthy economy and unsealed keep -> boom / fortify / outer_wall.
        hud.game_time = 25000; // 5000 ticks remaining in peace
        hud.gold = 750;
        hud.total_food = 75;
        cap.WarRoom(25000, &hud, sites, troops);
        RequireWR(cap.posture == "boom" && cap.focus == "fortify" && cap.frontierMilestone == "outer_wall",
            "Late peace with healthy economy and unsealed keep should shift to boom/fortify/outer_wall (got " +
            cap.posture + "/" + cap.focus + "/" + cap.frontierMilestone + ")");
        RequireWR(cap.advicePlans.Count == 2,
            "Focus transition to fortify should append exactly 1 advicePlans entry (got " + cap.advicePlans.Count + ")");

        // Seal own castle walls and end peace with exposed enemy farm and parity army -> raid / army.
        foreach (var s in plan.Sites.Where(p => p.Mapper == WallMapper && !p.TowerAccess))
            tiles[WRKey(s.X, s.Y)] = WRWallTile(1);
        cap.enclosed = true;
        cap.peaceActive = false;
        cap.peaceEndTick = 30000;
        hud.game_time = 30000;
        hud.gold = 450;
        hud.total_food = 50;
        troops.AddRange(MakeSoldiers(ref serial, 1, Crossbowman, 14, 182, 200));
        troops.AddRange(MakeSoldiers(ref serial, 1, Horse, 6, 185, 202));
        troops.AddRange(MakeSoldiers(ref serial, 2, Bow, 20, 418, 200));
        cap.SurveyFrontierArmy(30000, troops, sites);
        cap.WarRoom(30000, &hud, sites, troops);
        RequireWR(cap.posture == "raid" && cap.focus == "army",
            "Peace end with exposed enemy farm and parity army should transition to raid/army (got " +
            cap.posture + "/" + cap.focus + ")");
        RequireWR(cap.advicePlans.Count == 3,
            "Transition to raid/army should emit 3rd advicePlans entry (got " + cap.advicePlans.Count + ")");

        // Phase C: Sudden enemy attack hits keep only 150 ticks later -> emergency preemption into defend / fortify!
        var attackers = MakeSoldiers(ref serial, 2, Swordsman, 9, 198, 200);
        var siegeTroops = troops.Concat(attackers).ToList();
        hud.game_time = 30150;
        cap.SurveyFrontierArmy(30150, siegeTroops, sites);
        cap.WarRoom(30150, &hud, sites, siegeTroops);
        RequireWR(cap.posture == "defend" && cap.focus == "fortify",
            "Sudden keep assault must preempt cadence/dwell into defend/fortify (got " +
            cap.posture + "/" + cap.focus + ")");
        RequireWR(cap.advicePlans.Count == 4,
            "Emergency defend transition should emit 4th advicePlans entry (got " + cap.advicePlans.Count + ")");

        // Phase D: Attackers defeated; after dwell passes with advantage against fortified enemy -> counterpush / siege!
        troops.AddRange(MakeSoldiers(ref serial, 1, Crossbowman, 18, 184, 200));
        troops.RemoveAll(u => u.Owner == 2);
        troops.AddRange(MakeSoldiers(ref serial, 2, Bow, 10, 418, 200));
        hud.game_time = 31500;
        cap.SurveyFrontierArmy(31500, troops, sites);
        cap.WarRoom(31500, &hud, sites, troops);
        RequireWR(cap.posture == "counterpush" && cap.focus == "siege",
            "Post-defense advantage vs intact enemy fortress should enter counterpush/siege (got " +
            cap.posture + "/" + cap.focus + ")");
        RequireWR(cap.advicePlans.Count == 5,
            "Counterpush/siege transition should emit 5th advicePlans entry (got " + cap.advicePlans.Count + ")");

        // Phase E: Enemy fortification breached (enemyFortDestroyed=true) -> counterpush / army after focus dwell!
        cap.enemyFortDestroyed = true;
        hud.game_time = 32800;
        cap.SurveyFrontierArmy(32800, troops, sites);
        cap.WarRoom(32800, &hud, sites, troops);
        RequireWR(cap.posture == "counterpush" && cap.focus == "army",
            "Open enemy breach during counterpush should shift focus to army (got " +
            cap.posture + "/" + cap.focus + ")");
        RequireWR(cap.advicePlans.Count == 6,
            "Focus transition to army should emit 6th advicePlans entry (got " + cap.advicePlans.Count + ")");

        // Phase F: Observed castle breach with active hostiles preempts counterpush immediately into defend / fortify!
        cap.layerBreachObserved = true;
        var breachAttackers = MakeSoldiers(ref serial, 2, Swordsman, 3, 198, 200);
        var breachTroops = troops.Concat(breachAttackers).ToList();
        hud.game_time = 32950; // only 150 ticks after focus switch!
        cap.SurveyFrontierArmy(32950, breachTroops, sites);
        cap.WarRoom(32950, &hud, sites, breachTroops);
        RequireWR(cap.posture == "defend" && cap.focus == "fortify",
            "Active castle breach under attack must immediately preempt counterpush into defend/fortify (got " +
            cap.posture + "/" + cap.focus + ")");
        RequireWR(cap.advicePlans.Count == 7,
            "Breach emergency defend transition should emit 7th advicePlans entry (got " + cap.advicePlans.Count + ")");

        // Verify Replay Theater JSON schema serialization for advicePlans (with invariant decimal formatting).
        string serialized = new JavaScriptSerializer().Serialize(cap.advicePlans);
        RequireWR(serialized.Contains("\"source\":\"local\"") &&
            serialized.Contains("\"posture\":\"boom\"") &&
            serialized.Contains("\"posture\":\"raid\"") &&
            serialized.Contains("\"posture\":\"defend\"") &&
            serialized.Contains("\"posture\":\"counterpush\"") &&
            serialized.Contains("\"focus\":\"siege\"") &&
            serialized.Contains("6.50x"),
            "Serialized advicePlans must carry clean invariant local Replay Theater entries: " + serialized);
    }

    // =========================================================================
    // 3. Hysteresis, Schmitt-trigger deadbands, and dwell stability (no oscillation)
    // =========================================================================
    private static void CheckHysteresisAndNoOscillation()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 200, Health = 2000, MaxHealth = 2000 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 420, Y = 200, Health = 2000, MaxHealth = 2000 };
        var granary = new Building { Id = 3, Owner = 1, Type = Granary, X = 188, Y = 200 };
        var market = new Building { Id = 4, Owner = 1, Type = Market, X = 188, Y = 208 };
        var sites = new List<Building> { keep, enemyKeep, granary, market };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var plan = BuildWRBox(keep, 156, 204, 176, 224, 204, 200);
        MaterializeWRBox(plan, sites, tiles, 1, 200, completeWalls: true);

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(WRKey(x, y), out t) ? t : WROpenGround();
        };

        // Part A: Threat flickering 5 <-> 6 every 50 ticks after entering defend must NEVER oscillate!
        WarRoomTestOrderSink sink;
        var cap = CreateWRCaptain("The Salt Widow", keep, enemyKeep, read, plan, out sink);
        cap.enclosed = true;
        var hud = default(E.PlayStateReturnData);
        hud.gold = 400; hud.total_food = 50;
        uint serial = 2000;
        var baseOurs = MakeSoldiers(ref serial, 1, Crossbowman, 24, 182, 200);
        var farEnemy = MakeSoldiers(ref serial, 2, Bow, 20, 418, 200);

        // Start in balanced at tick 10000.
        hud.game_time = 10000;
        var initialTroops = baseOurs.Concat(farEnemy).ToList();
        cap.SurveyFrontierArmy(10000, initialTroops, sites);
        cap.WarRoom(10000, &hud, sites, initialTroops);
        RequireWR(cap.posture == "balanced", "Expected initial balanced posture, got " + cap.posture);
        int plansBeforeFlicker = cap.advicePlans.Count;

        // Flicker near-keep threat between 6 and 4 every 100 ticks for 4000 ticks.
        int transitions = 0;
        string prev = cap.posture;
        for (int step = 0; step < 40; step++) {
            int tick = 10200 + step * 100;
            hud.game_time = tick;
            int threatCount = (step % 2 == 0) ? 6 : 4;
            uint s2 = 50000;
            var flicker = initialTroops.Concat(MakeSoldiers(ref s2, 2, Swordsman, threatCount, 198, 200)).ToList();
            cap.SurveyFrontierArmy(tick, flicker, sites);
            cap.WarRoom(tick, &hud, sites, flicker);
            if (cap.posture != prev) { transitions++; prev = cap.posture; }
        }
        RequireWR(cap.posture == "defend" && transitions == 1,
            "Threat flickering 6 <-> 4 must enter defend once and stay stably in defend (transitions=" + transitions + ", posture=" + cap.posture + ")");
        RequireWR(cap.advicePlans.Count == plansBeforeFlicker + 1,
            "Flickering threat must produce only 1 advicePlans transition (got " + (cap.advicePlans.Count - plansBeforeFlicker) + ")");

        // Part B: Dwell lock holds defend for 1200 ticks even if threat briefly drops to 0 at +600 ticks.
        hud.game_time = 10800; // Wait: we are already at 14100 from the loop above; test fresh captain for crisp dwell check!
        WarRoomTestOrderSink sink2;
        var capDwell = CreateWRCaptain("The Salt Widow", keep, enemyKeep, read, plan, out sink2);
        capDwell.enclosed = true;
        hud.game_time = 20000;
        uint s3 = 60000;
        var bigThreat = initialTroops.Concat(MakeSoldiers(ref s3, 2, Swordsman, 7, 198, 200)).ToList();
        capDwell.SurveyFrontierArmy(20000, bigThreat, sites);
        capDwell.WarRoom(20000, &hud, sites, bigThreat);
        RequireWR(capDwell.posture == "defend", "Should enter defend at tick 20000");

        // 600 ticks later: threat dips to 0, but dwell (1200) holds defend!
        hud.game_time = 20600;
        capDwell.SurveyFrontierArmy(20600, initialTroops, sites);
        capDwell.WarRoom(20600, &hud, sites, initialTroops);
        RequireWR(capDwell.posture == "defend", "Dwell window (600 < 1200) must hold defend on brief threat dip");

        // 1200 ticks after entering defend: threat still 0 -> allowed to exit defend!
        hud.game_time = 21200;
        capDwell.SurveyFrontierArmy(21200, initialTroops, sites);
        capDwell.WarRoom(21200, &hud, sites, initialTroops);
        RequireWR(capDwell.posture != "defend", "Once 1200-tick dwell passes with 0 threat, defend should exit cleanly (got " + capDwell.posture + ")");

        // Part C: Schmitt-trigger deadband on counterpush (enter 1.35x, stay down to 1.12x) & wartime boom (food 21 <-> 26).
        var tPush = new LocalStrategyTelemetry {
            Tick = 30000, PeaceActive = false, OwnKeepSealed = true, HasEconomy = true,
            Gold = 500, Food = 50, OwnArmyCount = 36, OwnArmyPower = 120.0,
            EnemyArmyCount = 26, EnemyArmyPower = 85.0 // 1.41x -> enters counterpush
        };
        var d1 = EvaluateLocalStrategy(tPush, "balanced", "army", true, 25000, 25000, false);
        RequireWR(d1.Posture == "counterpush", "1.41x advantage with 36 troops must enter counterpush (got " + d1.Posture + ")");

        // Dip power ratio to 1.20x (below enter 1.35x, above stay 1.12x) after dwell -> must STAY counterpush!
        tPush.Tick = 32000;
        tPush.OwnArmyPower = 102.0; // 102 / 85 = 1.20x
        var d2 = EvaluateLocalStrategy(tPush, "counterpush", "army", true, 30000, 30000, false);
        RequireWR(d2.Posture == "counterpush", "1.20x ratio inside deadband must hold counterpush without flickering (got " + d2.Posture + ")");

        // Drop power ratio to 1.00x -> exits counterpush cleanly!
        tPush.Tick = 34000;
        tPush.OwnArmyPower = 85.0;
        var d3 = EvaluateLocalStrategy(tPush, "counterpush", "army", true, 30000, 30000, false);
        RequireWR(d3.Posture == "balanced", "1.00x ratio below exit threshold must step down to balanced (got " + d3.Posture + ")");

        // Wartime boom deadband: enters at food 20, stays at food 28, exits at food 40 & healthy army/gold.
        var tBoom = new LocalStrategyTelemetry {
            Tick = 40000, PeaceActive = false, OwnKeepSealed = true, HasEconomy = true,
            Gold = 350, Food = 20, OwnArmyCount = 24, OwnArmyPower = 70.0,
            EnemyArmyCount = 22, EnemyArmyPower = 65.0
        };
        var b1 = EvaluateLocalStrategy(tBoom, "balanced", "army", true, 35000, 35000, false);
        RequireWR(b1.Posture == "boom" && b1.Focus == "economy", "Low food (20) in quiet war should enter boom/economy (got " + b1.Posture + "/" + b1.Focus + ")");
        tBoom.Tick = 42000; tBoom.Food = 28;
        var b2 = EvaluateLocalStrategy(tBoom, "boom", "economy", true, 40000, 40000, false);
        RequireWR(b2.Posture == "boom", "Food 28 inside deadband (<35) must stay in boom (got " + b2.Posture + ")");
        tBoom.Tick = 44000; tBoom.Food = 40; tBoom.OwnArmyCount = 30;
        var b3 = EvaluateLocalStrategy(tBoom, "boom", "economy", true, 40000, 40000, false);
        RequireWR(b3.Posture == "balanced", "Food 40 + gold 350 + 30 troops must exit wartime boom to balanced (got " + b3.Posture + ")");
    }

    // =========================================================================
    // 4. Team ShareFrontierPlan replay + Remote Adviser isolation
    // =========================================================================
    private static void CheckTeamShareAndRemoteCompatibility()
    {
        var keep1 = new Building { Id = 1, Owner = 3, Type = 41, X = 160, Y = 160 };
        var keep2 = new Building { Id = 2, Owner = 4, Type = 41, X = 160, Y = 210 };
        var enemyKeep = new Building { Id = 3, Owner = 1, Type = 41, X = 420, Y = 200 };
        Func<int, int, E.LogicDebugInfo> read = (x, y) => WROpenGround();

        WarRoomTestOrderSink sink1, sink2;
        var leader = CreateWRCaptain("The Salt Widow", keep1, enemyKeep, read, null, out sink1, new[] { 1 }, new[] { 4 });
        var follower = CreateWRCaptain("The Copper Rider", keep2, enemyKeep, read, null, out sink2, new[] { 1 }, new[] { 3 });
        follower.frontierLeader = false;

        string council = Path.Combine(Environment.CurrentDirectory, "wr-council-" + Guid.NewGuid().ToString("N") + ".txt");
        try {
            leader.councilFile = council;
            follower.councilFile = council;
            RequireWR(leader.ApplyFrontierAdvice("counterpush", "siege", "automatic"),
                "ApplyFrontierAdvice must accept local counterpush/siege directive");
            RequireWR(!leader.ApplyFrontierAdvice("counterpush", "bogus", "automatic") && leader.focus == "siege",
                "ApplyFrontierAdvice must reject invalid focus without mutating state");

            leader.ShareFrontierPlan(250);
            follower.ShareFrontierPlan(250);
            RequireWR(follower.posture == "counterpush" && follower.focus == "siege" && follower.frontierTarget == 1,
                "Follower must replay leader's local counterpush/siege directive via ShareFrontierPlan (got " +
                follower.posture + "/" + follower.focus + "/" + follower.frontierTarget + ")");

            // Remote adviser mode (both/luna/terra) must NOT run local director.
            leader.frontierAdviser = "both";
            leader.posture = "fortify";
            leader.focus = "ranged";
            leader.frontierMilestone = "outer_wall";
            RequireWR(!leader.LocalDirectorEnabled, "frontierAdviser=both must disable LocalDirectorEnabled");
        } finally {
            if (File.Exists(council)) File.Delete(council);
        }
    }

    // =========================================================================
    // 5. FrontierSiege.cs posture & focus wiring (muster thresholds, turtle hold, cadence, battery prep)
    // =========================================================================
    private static void CheckFrontierSiegePostureAndFocusWiring()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 200 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 420, Y = 200 };
        var enemyTower = new Building { Id = 10, Owner = 2, Type = SquareTower, X = 408, Y = 200, Health = 1500, MaxHealth = 1500 };
        var sites = new List<Building> { keep, enemyKeep, enemyTower };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var plan = BuildWRBox(keep, 156, 204, 176, 224, 204, 200);
        MaterializeWRBox(plan, sites, tiles, 1, 200, completeWalls: true);

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(WRKey(x, y), out t) ? t : WROpenGround();
        };

        WarRoomTestOrderSink sink;
        var cap = CreateWRCaptain("The Copper Rider", keep, enemyKeep, read, plan, out sink);
        cap.enclosed = true;
        cap.enemyLord = new Soldier { Id = 50, Serial = 50, Owner = 2, Type = LordChimp, X = 423, Y = 203, Health = 120000, MaxHealth = 120000 };

        // Compare muster thresholds across postures against an intact enemy fortress (defenders=25).
        cap.posture = "counterpush"; cap.focus = "siege";
        int pushSiegeMuster = cap.FrontierSiegeMusterTarget(25, true, false);
        cap.posture = "counterpush"; cap.focus = "army";
        int pushArmyMuster = cap.FrontierSiegeMusterTarget(25, true, false);
        cap.posture = "balanced"; cap.focus = "army";
        int balancedMuster = cap.FrontierSiegeMusterTarget(25, true, false);
        cap.posture = "raid"; cap.focus = "army";
        int raidFortMuster = cap.FrontierSiegeMusterTarget(25, true, false);
        cap.posture = "boom"; cap.focus = "economy";
        int boomMuster = cap.FrontierSiegeMusterTarget(25, true, false);
        cap.posture = "defend"; cap.focus = "fortify";
        int defendMuster = cap.FrontierSiegeMusterTarget(25, true, false);

        RequireWR(pushSiegeMuster < pushArmyMuster && pushArmyMuster < balancedMuster &&
            balancedMuster < raidFortMuster && raidFortMuster < boomMuster && boomMuster <= defendMuster,
            String.Format("Fortress muster thresholds must order counterpush/siege ({0}) < counterpush/army ({1}) < balanced ({2}) < raid ({3}) < boom ({4}) <= defend ({5})",
                pushSiegeMuster, pushArmyMuster, balancedMuster, raidFortMuster, boomMuster, defendMuster));

        // Live RunFrontierSiege: 54 field troops vs 25 fortress defenders:
        // - Under defend: turtles and withholds offensive march.
        // - Under counterpush/siege: musters and marches with faster 1800-tick cadence!
        uint serial = 3000;
        var troops = new List<Soldier>();
        troops.AddRange(MakeSoldiers(ref serial, 1, Crossbowman, 40, 183, 200));
        troops.AddRange(MakeSoldiers(ref serial, 1, Sword, 26, 184, 200));
        troops.AddRange(MakeSoldiers(ref serial, 2, Bow, 25, 418, 200));
        var hud = default(E.PlayStateReturnData);
        hud.gold = 600; hud.total_food = 60;

        cap.posture = "defend"; cap.focus = "fortify";
        cap.SurveyFrontierArmy(45000, troops, sites);
        var ours = troops.Where(u => u.Owner == 1).ToList();
        var foes = troops.Where(u => u.Owner == 2).ToList();
        bool marchedDefend = cap.RunFrontierSiege(45000, ours, foes, sites, &hud);
        RequireWR(!marchedDefend && !cap.frontierMarching,
            "Defend posture must turtle and withhold offensive fortress march when enemy is healthy");

        // OperateBattery must also hold off starting a new forward siege battery under defend or boom.
        var engOurs = ours.Concat(MakeSoldiers(ref serial, 1, Engineer, 3, 183, 200)).ToList();
        RequireWR(!cap.OperateBattery(45000, engOurs, foes, sites, &hud),
            "Defend posture must not start a brand-new forward siege battery deployment");

        // Switch to counterpush / siege: same 54+ field troops now muster & march cleanly!
        cap.posture = "counterpush"; cap.focus = "siege";
        cap.activeOrder = null; cap.nextMarch = 0;
        cap.SurveyFrontierArmy(46500, troops, sites);
        bool marchedPush = cap.RunFrontierSiege(46500, ours, foes, sites, &hud);
        RequireWR(marchedPush && cap.frontierMarching,
            "Counterpush/siege posture with 54+ field troops should muster and advance against enemy fortress");
        RequireWR(cap.nextMarch == 46500 + 1800,
            "Counterpush march cadence must tighten to 1800 ticks (got " + (cap.nextMarch - 46500) + ")");

        // Check home guard modulation: defend increases quiet home guard above balanced without pinning 40%.
        cap.frontierMarching = false; cap.frontierColumn.Clear();
        cap.posture = "balanced"; cap.focus = "balanced";
        cap.SurveyFrontierArmy(47000, troops, sites);
        int balancedGuard = cap.frontierHomeGuard.Count;
        cap.posture = "defend"; cap.focus = "fortify";
        cap.SurveyFrontierArmy(47100, troops, sites);
        int defendGuard = cap.frontierHomeGuard.Count;
        RequireWR(defendGuard > balancedGuard && defendGuard <= 26,
            "Defend posture should modestly reinforce quiet home guard (" + defendGuard + " vs balanced " + balancedGuard + ")");
    }

    // =========================================================================
    // 6. FrontierSupport.cs raid vs turtle cadence
    // =========================================================================
    private static void CheckFrontierSupportRaidVsTurtleCadence()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 200 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 420, Y = 200 };
        var exposedFarm = new Building { Id = 12, Owner = 2, Type = WheatFarm, X = 320, Y = 200, Health = 400, MaxHealth = 400 };
        var sites = new List<Building> { keep, enemyKeep, exposedFarm };
        Func<int, int, E.LogicDebugInfo> read = (x, y) => WROpenGround();

        WarRoomTestOrderSink sink;
        var cap = CreateWRCaptain("The Copper Rider", keep, enemyKeep, read, null, out sink);
        cap.counts[MercenaryPost] = 1;
        var hud = default(E.PlayStateReturnData);
        hud.gold = 500; hud.total_food = 50;

        uint serial = 4000;
        var troops = new List<Soldier>();
        troops.AddRange(MakeSoldiers(ref serial, 1, Crossbowman, 18, 182, 200));
        troops.AddRange(MakeSoldiers(ref serial, 1, SupportSlave, 6, 185, 202));
        troops.AddRange(MakeSoldiers(ref serial, 1, Horse, 4, 186, 202));
        var ours = troops.Where(u => u.Owner == 1).ToList();
        var foes = new List<Soldier>();

        // Under defend and boom: raids must be suppressed.
        foreach (string suppressPosture in new[] { "defend", "fortify", "boom" }) {
            cap.posture = suppressPosture;
            cap.nextSupportSurvey = 0; cap.nextRaidOpportunity = 0; cap.raidDemand = 0; cap.raidTargetId = 0;
            cap.SurveyFrontierSupport(50000, troops, sites);
            RequireWR(cap.raidDemand == 0,
                "Posture " + suppressPosture + " must suppress raidDemand (got " + cap.raidDemand + ")");
            cap.raidDemand = SupportSlave; // even if stale demand existed
            RequireWR(!cap.RunFrontierSupport(50000, ours, foes, sites, &hud, false),
                "Posture " + suppressPosture + " must block launching a new raid");
        }

        // Under raid posture: launches raid and uses faster 2800-tick EndRaid cooldown (vs 5000 balanced).
        cap.posture = "raid"; cap.focus = "army";
        cap.nextSupportSurvey = 0; cap.nextRaidOpportunity = 0; cap.raidDemand = 0; cap.raidTargetId = 0;
        cap.SurveyFrontierSupport(51000, troops, sites);
        RequireWR(cap.raidDemand == SupportSlave, "Raid posture must detect exposed farm raidDemand");
        bool launched = cap.RunFrontierSupport(51000, ours, foes, sites, &hud, false);
        RequireWR(launched && cap.raidTargetId == exposedFarm.Id, "Raid posture must launch raid against exposed farm");
        cap.EndRaid(52000, "Test end");
        RequireWR(cap.nextRaidOpportunity == 52000 + 2800,
            "Raid posture cooldown must be 2800 ticks (got " + (cap.nextRaidOpportunity - 52000) + ")");

        cap.posture = "balanced";
        cap.raidTargetId = exposedFarm.Id;
        cap.EndRaid(55000, "Test balanced end");
        RequireWR(cap.nextRaidOpportunity == 55000 + 5000,
            "Balanced posture raid cooldown must remain 5000 ticks (got " + (cap.nextRaidOpportunity - 55000) + ")");

        cap.posture = "defend";
        cap.raidTargetId = exposedFarm.Id;
        cap.EndRaid(60000, "Test defend end");
        RequireWR(cap.nextRaidOpportunity == 60000 + 7000,
            "Defend posture raid cooldown must back off to 7000 ticks (got " + (cap.nextRaidOpportunity - 60000) + ")");
    }

    // =========================================================================
    // 7. Discretionary recruitment bias & hard safety guardrails
    // =========================================================================
    private static void CheckRecruitmentBiasAndSafetyGuardrails()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 200 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 420, Y = 200 };
        var enemyPost = new Building { Id = 20, Owner = 2, Type = MercenaryPost, X = 412, Y = 200 };
        var sites = new List<Building> { keep, enemyKeep, enemyPost };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var plan = BuildWRBox(keep, 156, 204, 176, 224, 204, 200);
        MaterializeWRBox(plan, sites, tiles, 1, 200, completeWalls: false); // UNSEALED keep!

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(WRKey(x, y), out t) ? t : WROpenGround();
        };

        WarRoomTestOrderSink sink;
        var cap = CreateWRCaptain("The Salt Widow", keep, enemyKeep, read, plan, out sink);
        cap.enclosed = false;
        cap.counts[MercenaryPost] = 1;
        cap.counts[BedouinStockade] = 1;
        cap.counts[EngineersGuild] = 1;
        cap.counts[Granary] = 1;
        cap.counts[Market] = 1;
        cap.frontierRoster[Crossbowman] = 18;
        cap.frontierRoster[Pikeman] = 8;
        cap.frontierHomeGuard.UnionWith(Enumerable.Range(1, 14).Select(i => (uint)i));
        cap.freeFieldEngineers = 2;

        var hud = default(E.PlayStateReturnData);
        hud.game_time = 20000;
        hud.gold = 500;
        hud.total_food = 60;
        hud.resources[GoodWood] = 40;
        hud.peasants_available_for_troops = 8;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Orchard, 0, 1, 1);
        cap.timberOutput.Observe(18000, 10, true);
        cap.timberOutput.Observe(19500, 40, true);
        cap.foodOutput.Observe(18000, 10, true);
        cap.foodOutput.Observe(19500, 60, true);

        // Without pending catapult crew: boom/economy reserve > balanced > counterpush/army.
        cap.freeFieldEngineers = 0;
        cap.posture = "boom"; cap.focus = "economy";
        int boomReserve = cap.FrontierRecruitReserve(&hud, 26, 14, 8);
        cap.posture = "balanced"; cap.focus = "balanced";
        int balancedReserve = cap.FrontierRecruitReserve(&hud, 26, 14, 8);
        cap.posture = "counterpush"; cap.focus = "army";
        int pushReserve = cap.FrontierRecruitReserve(&hud, 26, 14, 8);
        RequireWR(boomReserve > balancedReserve && balancedReserve > pushReserve,
            "Treasury reserve must order boom/economy (" + boomReserve + ") > balanced (" + balancedReserve + ") > counterpush/army (" + pushReserve + ")");

        // With 2 free field engineers + EngineersGuild: counterpush/siege adds +240g siege reserve while defend/fortify adds 0g.
        cap.freeFieldEngineers = 0;
        cap.posture = "defend"; cap.focus = "fortify";
        int defendNoEng = cap.FrontierRecruitReserve(&hud, 26, 14, 8);
        cap.freeFieldEngineers = 2;
        int defendWithEng = cap.FrontierRecruitReserve(&hud, 26, 14, 8);
        cap.posture = "counterpush"; cap.focus = "siege";
        int pushSiegeWithEng = cap.FrontierRecruitReserve(&hud, 26, 14, 8);
        RequireWR(defendWithEng == defendNoEng && pushSiegeWithEng == pushReserve + 240,
            "Counterpush/siege with free engineers must add +240g siege-piece reserve while defend skips it (push=" +
            pushSiegeWithEng + " vs base " + pushReserve + ", defend=" + defendWithEng + " vs " + defendNoEng + ")");

        // Siege focus hires field engineers when below siege crew target.
        sink.Clear();
        cap.posture = "counterpush"; cap.focus = "siege";
        cap.nextFrontierHire = 0; cap.nextEngineerHire = 0;
        cap.RecruitFrontier(20000, &hud);
        RequireWR(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ENGINEER,
            "Counterpush/siege with EngineersGuild and 2 free engineers should hire Engineer (got " +
            (sink.Recruited.Count > 0 ? sink.Recruited[0].ToString() : "none") + ")");

        // Defend/fortify must NOT hire offensive Sappers or field siege Engineers when home is quiet.
        sink.Clear();
        cap.posture = "defend"; cap.focus = "fortify";
        cap.nextFrontierHire = 0; cap.nextEngineerHire = 0;
        cap.RecruitFrontier(20030, &hud);
        RequireWR(sink.Recruited.Count == 1 &&
            sink.Recruited[0] != Enums.eChimps.CHIMP_TYPE_BEDOUIN_SAPPER &&
            sink.Recruited[0] != Enums.eChimps.CHIMP_TYPE_ENGINEER,
            "Defend/fortify must recruit defensive combat units, not offensive Sappers/field Engineers (got " +
            (sink.Recruited.Count > 0 ? sink.Recruited[0].ToString() : "none") + ")");

        // Raid posture biases Horse archers (tick%30==0) and Camel Lancers (tick%30==10).
        sink.Clear();
        cap.posture = "raid"; cap.focus = "army";
        cap.freeFieldEngineers = 4; // field engineer target already met
        cap.nextFrontierHire = 0;
        cap.RecruitFrontier(20010, &hud); // 20010 % 30 == 0, 20010 % 40 != 0 -> Horse!
        RequireWR(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_ARAB_HORSEMAN,
            "Raid posture should bias mobile Horse archer recruitment (got " +
            (sink.Recruited.Count > 0 ? sink.Recruited[0].ToString() : "none") + ")");

        sink.Clear();
        cap.nextFrontierHire = 0;
        cap.RecruitFrontier(20020, &hud); // 20020 % 30 == 10 -> CamelLancer!
        RequireWR(sink.Recruited.Count == 1 && sink.Recruited[0] == Enums.eChimps.CHIMP_TYPE_BEDOUIN_CAMEL_LANCER,
            "Raid posture should also bias mobile Camel Lancer recruitment (got " +
            (sink.Recruited.Count > 0 ? sink.Recruited[0].ToString() : "none") + ")");

        // Boom/economy with modest gold above guard preserves treasury instead of draining on mercs!
        sink.Clear();
        cap.posture = "boom"; cap.focus = "economy";
        hud.gold = 450; // reserve = 160+160 = 320 -> funds = 130 (< 220 boom discretionary gate)
        cap.nextFrontierHire = 0;
        cap.RecruitFrontier(20020, &hud);
        RequireWR(sink.Recruited.Count == 0,
            "Boom/economy with modest surplus above guard floor must preserve treasury instead of draining on expensive mercs (got " +
            (sink.Recruited.Count > 0 ? sink.Recruited[0].ToString() : "none") + ")");

        // Hard safety guardrail #1: Unsealed lightly-garrisoned keep STILL blocks premature far-field march EVEN under counterpush!
        cap.posture = "counterpush"; cap.focus = "army";
        cap.enemyLord = new Soldier { Id = 50, Serial = 50, Owner = 2, Type = LordChimp, X = 423, Y = 203, Health = 120000, MaxHealth = 120000 };
        uint serial = 7000;
        var smallUnsealed = new List<Soldier>();
        smallUnsealed.AddRange(MakeSoldiers(ref serial, 1, Crossbowman, 28, 183, 200));
        smallUnsealed.AddRange(MakeSoldiers(ref serial, 1, Sword, 20, 184, 200));
        smallUnsealed.AddRange(MakeSoldiers(ref serial, 2, Bow, 12, 418, 200));
        cap.SurveyFrontierArmy(25000, smallUnsealed, sites);
        bool prematureMarch = cap.RunFrontierSiege(25000,
            smallUnsealed.Where(u => u.Owner == 1).ToList(),
            smallUnsealed.Where(u => u.Owner == 2).ToList(), sites, &hud);
        RequireWR(!prematureMarch && !cap.frontierMarching,
            "Hard guardrail: counterpush posture must NEVER bypass OwnKeepReadyForOffensiveSiege on unsealed lightly-garrisoned keep");

        // Hard safety guardrail #2: Endangered lord STILL triggers ProtectFrontierLord even under counterpush!
        cap.frontierLord = new Soldier { Id = 51, Serial = 51, Owner = 1, Type = LordChimp, X = 183, Y = 203, Health = 80000, MaxHealth = 120000 };
        var lordDangerTroops = new List<Soldier>();
        lordDangerTroops.AddRange(MakeSoldiers(ref serial, 1, Pikeman, 6, 184, 203));
        var closeEnemy = MakeSoldiers(ref serial, 2, Swordsman, 3, 188, 203);
        cap.activeOrder = null;
        bool protectedLord = cap.ProtectFrontierLord(26000, lordDangerTroops, closeEnemy, sites);
        RequireWR(protectedLord && cap.orderName == "Castle screen lord",
            "Hard guardrail: lord protection must remain active regardless of counterpush posture");

        // Hard safety guardrail #3: Workforce peasant reserve STILL blocks recruitment even under counterpush!
        sink.Clear();
        cap.posture = "counterpush"; cap.focus = "army";
        hud.gold = 900;
        hud.peasants_available_for_troops = 2; // <= workforce.Reserve
        cap.nextFrontierHire = 0;
        cap.RecruitFrontier(26050, &hud);
        RequireWR(sink.Recruited.Count == 0,
            "Hard guardrail: workforce peasant reserve must block recruitment even under counterpush");
    }
}
