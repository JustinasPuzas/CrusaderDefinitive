using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class OffensiveSiegeConversionChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: offensive siege conversion checks - FindGateRoute gate/ford exit, breach-to-lord kill commitment, unsealed-keep march guard, stuck tower ballista crew backoff, and dynamic keep-guard cap.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckOffensiveSiegeConversion();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class SiegeTestOrderSink : INativeOrderSink
    {
        public int GameAction(int action, int structureId, int value, int value2) { return 1; }
        public int StartMapAction(int mapper) { return 1; }
        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState) { return 1; }
        public void SetAppMode(int appMode, int appSubMode) { }
    }

    internal static void CheckOffensiveSiegeConversion()
    {
        CheckFindGateRouteSealedPerimeterAndFourTileFord();
        CheckBreachExploitationAndLordKillCommitment();
        CheckUnsealedKeepPrematureMarchGuard();
        CheckStuckTowerBallistaCrewBreakAndSiegePriority();
        CheckKeepGuardCapAndDynamicThreatScaling();
    }

    private static void RequireSiege(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("OffensiveSiegeConversion check failed: " + reason);
    }

    private static int SiegeKey(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo OpenGround(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = 0x00
        };
    }

    private static E.LogicDebugInfo WallTile(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    private static E.LogicDebugInfo RiverTile(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x100000
        };
    }

    private static E.LogicDebugInfo FordTile(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x200000
        };
    }

    private static Captain CreateSiegeCaptain(string lord, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, TeamEnclosure enclosure, int[] opponentSeats = null, int[] allySeats = null)
    {
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) =>
            typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(cap, val);
        set("seat", keep.Owner);
        set("opponents", new HashSet<int>(opponentSeats ?? new[] { enemyKeep.Owner }));
        set("alliedLords", new HashSet<int>(allySeats ?? new int[0]));
        set("frontierName", lord);
        set("specialty", FrontierLords.Role(lord));
        set("frontierBuilders", allySeats == null || allySeats.Length == 0 ? new[] { keep.Owner } : new[] { keep.Owner }.Concat(allySeats).ToArray());
        set("home", keep);
        set("enemy", enemyKeep);
        set("playerOrders", new PlayerOrders(keep.Owner, new SiegeTestOrderSink()));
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
        set("placement", new Random(438));
        cap.peaceActive = false;
        cap.peaceMinutes = 15;
        cap.peaceEndTick = 1000;
        return cap;
    }

    private static TeamEnclosure BuildBoxEnclosure(Building keep, int left, int right, int top, int bottom, int gateX, int gateY, int gateMapper)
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

    private static void PaintKeepAndDoor(Building keep, List<Building> buildings, Dictionary<int, E.LogicDebugInfo> tiles, int doorBaseId)
    {
        for (int dx = 0; dx <= 6; dx++) for (int dy = 0; dy <= 6; dy++) {
            int links = 255;
            if (dx == 0) links &= ~64;
            if (dx == 6) links &= ~4;
            if (dy == 0) links &= ~1;
            if (dy == 6) links &= ~16;
            tiles[SiegeKey(keep.X + dx, keep.Y + dy)] = new E.LogicDebugInfo {
                structure_layer = keep.Id, path_connection_layer = 1, path_linkage_layer = links,
                height_layer = 98, default_height_layer = 8, logic_layer = 0x8000
            };
        }
        for (int d = 0; d < 3; d++) {
            var door = new Building { Id = doorBaseId + d, Owner = keep.Owner, Type = d == 0 ? 71 : d == 1 ? 73 : 72, X = keep.X + 2 + d, Y = keep.Y + 7 };
            buildings.Add(door);
            tiles[SiegeKey(door.X, door.Y)] = new E.LogicDebugInfo {
                structure_layer = door.Id, path_connection_layer = 1, path_linkage_layer = 255,
                height_layer = 8, default_height_layer = 8, logic_layer = 0x8000
            };
        }
    }

    private static Building MaterializeEnclosure(TeamEnclosure plan, List<Building> buildings, Dictionary<int, E.LogicDebugInfo> tiles, int owner, int gateId, bool completeWalls = true)
    {
        int painted = 0;
        foreach (var s in plan.Sites.Where(p => p.Mapper == WallMapper && !p.TowerAccess)) {
            if (!completeWalls && painted >= 14) continue;
            tiles[SiegeKey(s.X, s.Y)] = WallTile(owner);
            painted++;
        }
        Building gate = null;
        foreach (var s in plan.Sites.Where(p => IsStoneGateMapper(p.Mapper))) {
            gate = new Building { Id = gateId, Owner = owner, Type = InnerGate, X = s.X - 2, Y = s.Y - 2 };
            buildings.Add(gate);
            bool ew = s.Mapper == GateEastWestMapper;
            for (int dx = -2; dx <= 2; dx++) for (int dy = -2; dy <= 2; dy++) {
                bool passage = ew ? dy == 0 : dx == 0;
                // Native stone gatehouse tiles have height_layer > default_height_layer and wall_gfx_layer != 0.
                tiles[SiegeKey(s.X + dx, s.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = gate.Id, path_connection_layer = 1,
                    path_linkage_layer = passage ? (ew ? (4 | 64) : (1 | 16)) : 0,
                    height_layer = 98, default_height_layer = 8,
                    wall_gfx_layer = 1, logic_layer = 0x8000
                };
            }
        }
        return gate;
    }

    // =========================================================================
    // 1. FindGateRoute: Sealed own perimeter (5-tile gate offset from 8k+4) + 4-tile river ford
    // =========================================================================
    private static void CheckFindGateRouteSealedPerimeterAndFourTileFord()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 197, Y = 197 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 420, Y = 200 };
        var enemyTower = new Building { Id = 3, Owner = 2, Type = SquareTower, X = 395, Y = 197 };
        var sites = new List<Building> { keep, enemyKeep, enemyTower };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintKeepAndDoor(keep, sites, tiles, 100);

        // Sealed wall box [176..224] x [176..224] with 5-tile east gate centered at (224, 200).
        // 200 is offset from coarse 8k+4 lines (196 and 204), and native gate tiles set Wall(tile)==true.
        var plan = BuildBoxEnclosure(keep, 176, 224, 176, 224, 224, 200, GateEastWestMapper);
        var gate = MaterializeEnclosure(plan, sites, tiles, 1, 200, true);

        // Impassable vertical river at x = 300..308 across the entire map with a single 4-tile ford at y = 199..202.
        // Coarse stride=8 centers (y = 196, 204) completely miss y = 199..202!
        for (int x = 300; x <= 308; x++)
            for (int y = 0; y < GameWorld.NativeWidth; y++)
                tiles[SiegeKey(x, y)] = (y >= 199 && y <= 202) ? FordTile() : RiverTile();

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(SiegeKey(x, y), out t) ? t : OpenGround();
        };

        var cap = CreateSiegeCaptain("The Orchard Keeper", keep, enemyKeep, read, plan);
        cap.enclosed = true;
        RequireSiege(plan.LayerSealed(sites, read), "precondition: own perimeter must be physically sealed");

        var forts = new List<Building> { enemyTower };
        var foes = new List<Soldier>();
        // Start inside the sealed castle courtyard at (208, 205), target battery site across the 4-tile ford at (352, 200).
        var route = cap.FindGateRoute(208, 205, 352, 200, forts, foes, sites);
        RequireSiege(route != null && route.Count >= 2,
            "FindGateRoute must exit a sealed perimeter through a 5-tile gate offset from 8k+4 and cross a 4-tile river ford");
        RequireSiege(route[route.Count - 1][0] == 352 && route[route.Count - 1][1] == 200,
            "FindGateRoute must terminate at the requested destination (352,200)");
        RequireSiege(route.Any(p => p[0] >= 225 && p[0] <= 236 && Math.Abs(p[1] - 200) <= 6),
            "FindGateRoute must step cleanly through/outside the open own gate at (224,200)");
        Func<List<int[]>, int, int> crossingYAt = (path, targetX) => {
            for (int i = 0; i + 1 < path.Count; i++) {
                int x0 = path[i][0], y0 = path[i][1], x1 = path[i + 1][0], y1 = path[i + 1][1];
                if ((x0 <= targetX && x1 >= targetX) || (x1 <= targetX && x0 >= targetX)) {
                    int steps = Math.Max(1, Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0)));
                    for (int s = 0; s <= steps; s++) {
                        int px = x0 + (x1 - x0) * s / steps, py = y0 + (y1 - y0) * s / steps;
                        if (px == targetX) return py;
                    }
                }
            }
            return -1;
        };
        var siteById = sites.ToDictionary(b => b.Id);
        for (int i = 0; i + 1 < route.Count; i++)
            RequireSiege(cap.GateRouteLineClear(route[i][0], route[i][1], route[i + 1][0], route[i + 1][1], siteById, read),
                "FindGateRoute segment " + i + " clipped a wall or river: " +
                route[i][0] + "," + route[i][1] + " -> " + route[i + 1][0] + "," + route[i + 1][1]);
        int fordY = crossingYAt(route, 304);
        RequireSiege(fordY >= 199 && fordY <= 202,
            "FindGateRoute must cross the river inside the 4-tile ford y=199..202 (crossed at y=" + fordY + ")");

        // Verify OperateBattery routes escorts without blacklisting valid battery sites.
        var ours = new List<Soldier>();
        uint serial = 1000;
        for (int i = 0; i < 12; i++)
            ours.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Crossbowman, X = 208, Y = 205, Health = 1000, MaxHealth = 1000 });
        for (int i = 0; i < 8; i++)
            ours.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Pikeman, X = 209, Y = 205, Health = 1000, MaxHealth = 1000 });
        for (int i = 0; i < 3; i++)
            ours.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Engineer, X = 210, Y = 205, Health = 1000, MaxHealth = 1000 });
        var hud = default(E.PlayStateReturnData);
        hud.gold = 200; // below 260 so OperateBattery dispatches the escort screen first instead of building a catapult at home
        cap.SurveyFrontierArmy(60000, ours, sites);
        bool dispatched = cap.OperateBattery(60000, ours, foes, sites, &hud);
        RequireSiege(dispatched && cap.screenRoute != null && cap.unreachableBatterySites.Count == 0,
            "OperateBattery must dispatch battery screen through sealed gate + 4-tile ford without blacklisting sites (dispatched=" +
            dispatched + ", blacklisted=" + cap.unreachableBatterySites.Count + ")");

        // Part B: BatteryApproachRisk preservation across two 4-tile fords (north ford guarded by ballista tower, south ford open).
        for (int x = 300; x <= 308; x++)
            for (int y = 247; y <= 250; y++)
                tiles[SiegeKey(x, y)] = FordTile();
        var guardTower = new Building { Id = 4, Owner = 2, Type = SquareTower, X = 309, Y = 197 };
        var guardBallista = new Soldier { Id = 900, Serial = 900, Owner = 2, Type = MountedBallista, X = 312, Y = 200, Health = 1000, MaxHealth = 1000 };
        var riskRoute = cap.FindGateRoute(208, 205, 352, 224, new List<Building> { enemyTower, guardTower },
            new List<Soldier> { guardBallista }, sites.Concat(new[] { guardTower }).ToList());
        int riskFordY = riskRoute == null ? -1 : crossingYAt(riskRoute, 304);
        RequireSiege(riskRoute != null && riskFordY >= 247 && riskFordY <= 250,
            "FindGateRoute fine-stride fallback must preserve BatteryApproachRisk and route via the unguarded south ford (crossed at y=" + riskFordY + ")");

        // Part B2: 3-tile narrow curved/diagonal ford exercises stride=2 (8-way no-corner-cutting) fallback.
        for (int x = 300; x <= 308; x++)
            for (int y = 0; y < GameWorld.NativeWidth; y++)
                tiles[SiegeKey(x, y)] = RiverTile();
        for (int x = 300; x <= 308; x++) {
            int centerY = 200 + (x - 300); // diagonal 3-tile ford shifting 1 tile south per tile east
            for (int dy = -1; dy <= 1; dy++)
                tiles[SiegeKey(x, centerY + dy)] = FordTile();
        }
        var diagRoute = cap.FindGateRoute(208, 205, 352, 208, forts, foes, sites);
        RequireSiege(diagRoute != null && diagRoute.Count >= 2,
            "FindGateRoute stride=2 fallback must cross a 3-tile diagonal ford cleanly");
        for (int i = 0; i + 1 < diagRoute.Count; i++)
            RequireSiege(cap.GateRouteLineClear(diagRoute[i][0], diagRoute[i][1], diagRoute[i + 1][0], diagRoute[i + 1][1], siteById, read),
                "Diagonal ford route segment " + i + " must stay strictly on passable tiles without corner cutting");
        // Restore 4-tile ford for Part C closed-gate test.
        for (int x = 300; x <= 308; x++)
            for (int y = 0; y < GameWorld.NativeWidth; y++)
                tiles[SiegeKey(x, y)] = (y >= 199 && y <= 202) ? FordTile() : RiverTile();

        // Part C: Closed own gate must not be traversed AND must not permanently blacklist enemy battery sites.
        cap.closedWorkerGates[gate.Id] = new ClosedWorkerGate { X = gate.X, Y = gate.Y, LastDanger = 61000 };
        var closedRoute = cap.FindGateRoute(208, 205, 352, 200, forts, foes, sites);
        RequireSiege(closedRoute == null, "FindGateRoute must not pass through a closed own worker gate");
        cap.screenRoute = null; cap.batteryChosen = 0; cap.screenRouteRetry = 0; cap.nextSiteReview = 0; cap.nextBatteryScreen = 0;
        cap.OperateBattery(61000, ours, foes, sites, &hud);
        RequireSiege(cap.unreachableBatterySites.Count == 0,
            "OperateBattery must not blacklist valid enemy battery sites solely because own worker gate is temporarily closed");
        cap.closedWorkerGates.Clear();

        // Part D: Truly disconnected island (no fords anywhere) MUST return null and blacklist the unreachable battery site.
        for (int x = 300; x <= 308; x++)
            for (int y = 0; y < GameWorld.NativeWidth; y++)
                tiles[SiegeKey(x, y)] = RiverTile();
        var islandRoute = cap.FindGateRoute(208, 205, 352, 200, forts, foes, sites);
        RequireSiege(islandRoute == null, "FindGateRoute must return null when target is on a truly disconnected island");
        cap.screenRoute = null; cap.batteryChosen = 0; cap.screenRouteRetry = 0; cap.nextSiteReview = 0; cap.nextBatteryScreen = 0;
        cap.OperateBattery(62000, ours, foes, sites, &hud);
        RequireSiege(cap.unreachableBatterySites.Count == 1,
            "OperateBattery must blacklist truly disconnected island battery sites (got " + cap.unreachableBatterySites.Count + ")");
    }

    // =========================================================================
    // 2. Breach Exploitation & Lord-Kill Finishing Commitment + Home-Defense Recall Guard
    // =========================================================================
    private static void CheckBreachExploitationAndLordKillCommitment()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 200 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 420, Y = 200 };
        // Enemy fortress with outer gate + square tower; west wall breached (open lane on west side of enemyKeep).
        var enemyGate = new Building { Id = 20, Owner = 2, Type = InnerGate, X = 398, Y = 220 };
        var enemyTower = new Building { Id = 21, Owner = 2, Type = SquareTower, X = 440, Y = 185 };
        var sites = new List<Building> { keep, enemyKeep, enemyGate, enemyTower };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintKeepAndDoor(keep, sites, tiles, 100);
        var ownPlan = BuildBoxEnclosure(keep, 156, 204, 176, 224, 204, 200, GateEastWestMapper);
        MaterializeEnclosure(ownPlan, sites, tiles, 1, 200, true);

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(SiegeKey(x, y), out t) ? t : OpenGround();
        };

        // Orchard Keeper (Specialty.Food) previously locked desired=MajorSiegeTarget=300!
        var cap = CreateSiegeCaptain("The Orchard Keeper", keep, enemyKeep, read, ownPlan);
        cap.enclosed = true;
        var enemyLord = new Soldier { Id = 50, Serial = 50, Owner = 2, Type = LordChimp, X = 423, Y = 203, Health = 120000, MaxHealth = 120000 };
        var ownLord = new Soldier { Id = 51, Serial = 51, Owner = 1, Type = LordChimp, X = 183, Y = 203, Health = 120000, MaxHealth = 120000 };
        cap.enemyLord = enemyLord;
        cap.frontierLord = ownLord;

        var troops = new List<Soldier>();
        uint serial = 2000;
        // 16 home guards + 56 offensive combat troops (36 melee/assault + 20 ranged) + 1 active catapult near enemy castle.
        for (int i = 0; i < 16; i++)
            troops.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Crossbowman, X = 183, Y = 203, Health = 1000, MaxHealth = 1000 });
        for (int i = 0; i < 36; i++)
            troops.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = (i % 2 == 0 ? Pikeman : Sword), X = 355, Y = 203, Health = 1000, MaxHealth = 1000 });
        for (int i = 0; i < 20; i++)
            troops.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Crossbowman, X = 352, Y = 203, Health = 1000, MaxHealth = 1000 });
        var catapult = new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = FieldCatapult, X = 352, Y = 206, Health = 1000, MaxHealth = 1000 };
        troops.Add(catapult);
        cap.staffedSiegePieces.Add(catapult.Serial);
        cap.batteryX = 352; cap.batteryY = 203; cap.batteryChosen = 90000; cap.batteryOwner = 2;

        // 16 enemy defenders near enemy keep.
        for (int i = 0; i < 16; i++)
            troops.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 2, Type = Swordsman, X = 415, Y = 203, Health = 1000, MaxHealth = 1000 });

        var hud = default(E.PlayStateReturnData);
        hud.gold = 1000; hud.total_food = 80;
        cap.SurveyFrontierArmy(70000, troops, sites);
        var ours = troops.Where(u => u.Owner == 1).ToList();
        var foes = troops.Where(u => u.Owner == 2).ToList();
        cap.batteryScreen.Clear(); // focus test on RunFrontierSiege column exploitation
        cap.nextBattery = 90000; cap.nextBombard = 90000; cap.nextBatteryScreen = 90000; cap.nextBatteryFormation = 90000;

        bool acted = cap.RunFrontierSiege(70000, ours, foes, sites, &hud);
        RequireSiege(cap.frontierMarching,
            "Orchard Keeper with 56+ field troops, active catapult and open breach must muster for siege instead of waiting for 300 troops");
        RequireSiege(acted && (cap.orderName == "Exploit verified breach" || cap.orderName == "Strike enemy lord" || cap.orderName == "Clear breach defenders"),
            "Decisive breach column with active siege superiority must press through the breach instead of idling/standing (order=" + cap.orderName + ")");
        RequireSiege(cap.orderSerials.Count >= 20,
            "Breach exploitation must commit a decisive assault column (got " + cap.orderSerials.Count + " troops)");

        // Advance the assault column inside the breach near the defenders/keep and verify sustained lord-kill pressure
        // (must NOT stall/freeze after breachAssault=true or regroup home at high strength).
        foreach (var u in ours.Where(u => u.X >= 350 && FieldSoldier(u))) { u.X = 411; u.Y = 203; }
        // Remove outer enemy gate to simulate gate destruction while enemyTower still stands (fortress==true).
        sites.Remove(enemyGate);
        cap.activeOrder = null;
        cap.SurveyFrontierArmy(73000, troops, sites);
        ours = troops.Where(u => u.Owner == 1).ToList();
        foes = troops.Where(u => u.Owner == 2).ToList();
        // Thin inner breach defenders so path to enemy lord is open.
        foes.RemoveRange(0, 13);
        troops.RemoveAll(u => u.Owner == 2 && !foes.Contains(u));
        cap.SurveyFrontierArmy(73000, troops, sites);
        acted = cap.RunFrontierSiege(73000, ours, foes, sites, &hud);
        RequireSiege(acted && (cap.orderName == "Strike enemy lord" || cap.orderName == "Exploit verified breach") &&
            cap.orderX == enemyLord.X && cap.orderY == enemyLord.Y,
            "Once inside the breach with thinned defenders, assault column must press Strike enemy lord (acted=" + acted + ", order=" + cap.orderName + ")");

        // Even if columnDepartureSize was artificially high (100), keeping >= 40 troops with clear superiority
        // over 16 remaining defenders during an open breach must NOT trigger Regroup siege column back home.
        cap.columnDepartureSize = 100;
        cap.activeOrder = null;
        for (int i = 0; i < 14; i++)
            troops.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 2, Type = Swordsman, X = 428, Y = 203, Health = 1000, MaxHealth = 1000 });
        foreach (var u in ours.Where(u => u.X >= 350 && FieldSoldier(u))) { u.X = 395; u.Y = 203; } // outside 18 tiles of enemyLord
        cap.SurveyFrontierArmy(76000, troops, sites);
        ours = troops.Where(u => u.Owner == 1).ToList();
        foes = troops.Where(u => u.Owner == 2).ToList();
        cap.RunFrontierSiege(76000, ours, foes, sites, &hud);
        RequireSiege(cap.frontierMarching && cap.orderName != "Regroup siege column",
            "Superior breach column (>=40 troops, >3:1 over garrison) must NOT regroup back home mid-breach (order=" + cap.orderName + ")");

        // Home-defense safety guard: if own keep comes under genuine siege (14 attackers near home),
        // offensive assault must halt and home defense/intercept must take priority.
        for (int i = 0; i < 14; i++)
            troops.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 2, Type = Swordsman, X = 195, Y = 203, Health = 1000, MaxHealth = 1000 });
        cap.activeOrder = null;
        cap.nextMarch = 0;
        cap.SurveyFrontierArmy(79000, troops, sites);
        ours = troops.Where(u => u.Owner == 1).ToList();
        foes = troops.Where(u => u.Owner == 2).ToList();
        cap.RunFrontierSiege(79000, ours, foes, sites, &hud);
        RequireSiege(cap.orderName != "Strike enemy lord" && cap.orderName != "Exploit verified breach",
            "Genuine siege at own keep must still block offensive lord strike and preserve home defense (order=" + cap.orderName + ")");
    }

    // =========================================================================
    // 3. Unsealed-Keep Premature March Guard (MP-Two Falls 2v2 reproduction + exceptions)
    // =========================================================================
    private static void CheckUnsealedKeepPrematureMarchGuard()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 160, Y = 160 };
        var allyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 160, Y = 210 };
        var kestrelKeep = new Building { Id = 3, Owner = 4, Type = 41, X = 420, Y = 380 }; // far-field (~260 tiles)
        var kestrelPost = new Building { Id = 4, Owner = 4, Type = MercenaryPost, X = 410, Y = 380 };
        var sites = new List<Building> { keep, allyKeep, kestrelKeep, kestrelPost };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintKeepAndDoor(keep, sites, tiles, 100);

        // Only 14 wall tiles built -> UNSEALED keep!
        var plan = BuildBoxEnclosure(keep, 136, 184, 136, 184, 184, 160, GateEastWestMapper);
        MaterializeEnclosure(plan, sites, tiles, 1, 200, completeWalls: false);

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(SiegeKey(x, y), out t) ? t : OpenGround();
        };

        var cap = CreateSiegeCaptain("The Copper Rider", keep, kestrelKeep, read, plan, new[] { 3, 4 }, new[] { 2 });
        cap.enclosed = false;
        cap.enemyLord = new Soldier { Id = 50, Serial = 50, Owner = 4, Type = LordChimp, X = 423, Y = 383, Health = 120000, MaxHealth = 120000 };
        RequireSiege(!plan.LayerSealed(sites, read), "precondition: keep with 14 walls must be unsealed");

        // 52 total combat troops (~40 field + ~12 home guard), healthy Kestrel with 12 defenders.
        var troops = new List<Soldier>();
        uint serial = 3000;
        for (int i = 0; i < 32; i++)
            troops.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Crossbowman, X = 165, Y = 165, Health = 1000, MaxHealth = 1000 });
        for (int i = 0; i < 20; i++)
            troops.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Sword, X = 166, Y = 165, Health = 1000, MaxHealth = 1000 });
        for (int i = 0; i < 12; i++)
            troops.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 4, Type = Bow, X = 420, Y = 382, Health = 1000, MaxHealth = 1000 });

        var hud = default(E.PlayStateReturnData);
        hud.gold = 400; hud.total_food = 60;
        cap.SurveyFrontierArmy(38450, troops, sites);
        var ours = troops.Where(u => u.Owner == 1).ToList();
        var foes = troops.Where(u => u.Owner != 1).ToList();
        bool marched = cap.RunFrontierSiege(38450, ours, foes, sites, &hud);
        RequireSiege(!marched && !cap.frontierMarching,
            "Unsealed lightly-garrisoned keep (14 walls, 52 troops) must withhold premature far-field march on healthy Kestrel");

        // Exception 1: Rival crippled/exposed (<=3 defenders and no recruiting sites) -> allowed even while unsealed.
        var crippledSites = sites.Where(b => b.Id != kestrelPost.Id).ToList();
        var crippledTroops = troops.Where(u => u.Owner == 1).Concat(troops.Where(u => u.Owner == 4).Take(2)).ToList();
        cap.SurveyFrontierArmy(39000, crippledTroops, crippledSites);
        bool crippledMarch = cap.RunFrontierSiege(39000, crippledTroops.Where(u => u.Owner == 1).ToList(),
            crippledTroops.Where(u => u.Owner != 1).ToList(), crippledSites, &hud);
        RequireSiege(crippledMarch && cap.frontierMarching,
            "Unsealed keep must still allow marching to finish a crippled/exposed rival");

        // Exception 2: Ally actively being sieged and needing relief -> allowed even while unsealed.
        cap.frontierMarching = false; cap.frontierColumn.Clear(); cap.activeOrder = null; cap.nextMarch = 0;
        cap.allyDefenses[2] = new AllyDefenses { Helping = true };
        cap.SurveyFrontierArmy(40000, troops, sites);
        bool reliefMarch = cap.RunFrontierSiege(40000, ours, foes, sites, &hud);
        RequireSiege(reliefMarch && cap.frontierMarching,
            "Unsealed keep must allow offensive relief/counter-march when an ally is actively under siege");

        // Exception 4: Unsealed keep with outpost-inflated troop count (90 total) MUST STILL hold off premature far-field march
        // at midgame (t=40500), and only unlock past late-match anti-deadlock emergency (t=96000) with a viable defensive garrison!
        var bigUnsealedTroops = new List<Soldier>(troops);
        for (int i = 0; i < 38; i++)
            bigUnsealedTroops.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = (i % 2 == 0 ? Crossbowman : Sword), X = 165, Y = 166, Health = 1000, MaxHealth = 1000 });
        cap.allyDefenses.Clear();
        cap.frontierMarching = false; cap.frontierColumn.Clear(); cap.activeOrder = null; cap.nextMarch = 0;
        cap.SurveyFrontierArmy(40500, bigUnsealedTroops, sites);
        RequireSiege(cap.frontierHomeGuard.Count >= 28,
            "Large unsealed 2v2 army must hold viable >=28 keep garrison (got " + cap.frontierHomeGuard.Count + ")");
        bool prematureLargeUnsealedMarch = cap.RunFrontierSiege(40500, bigUnsealedTroops.Where(u => u.Owner == 1).ToList(),
            bigUnsealedTroops.Where(u => u.Owner != 1).ToList(), sites, &hud);
        RequireSiege(!prematureLargeUnsealedMarch && !cap.frontierMarching,
            "Unsealed keep at t=40500 with 90 troops must NOT bypass keep enclosure over outpost-inflated headcount");
        cap.SurveyFrontierArmy(96000, bigUnsealedTroops, sites);
        bool lateEmergencyUnsealedMarch = cap.RunFrontierSiege(96000, bigUnsealedTroops.Where(u => u.Owner == 1).ToList(),
            bigUnsealedTroops.Where(u => u.Owner != 1).ToList(), sites, &hud);
        RequireSiege(lateEmergencyUnsealedMarch && cap.frontierMarching,
            "Past late-match emergency (t=96000), unsealed keep with viable defensive garrison (>=28 guards, 90 total) may march instead of deadlocking");

        // Exception 3: Once own keep walls are physically sealed -> allowed immediately!
        cap.allyDefenses.Clear();
        cap.frontierMarching = false; cap.frontierColumn.Clear(); cap.activeOrder = null; cap.nextMarch = 0;
        foreach (var s in plan.Sites.Where(p => p.Mapper == WallMapper && !p.TowerAccess))
            tiles[SiegeKey(s.X, s.Y)] = WallTile(1);
        cap.enclosed = true;
        RequireSiege(plan.LayerSealed(sites, read), "precondition: keep must now be sealed");
        cap.SurveyFrontierArmy(41000, troops, sites);
        bool sealedMarch = cap.RunFrontierSiege(41000, ours, foes, sites, &hud);
        RequireSiege(sealedMarch && cap.frontierMarching,
            "Sealed keep with 52 troops must launch the offensive march cleanly");
    }

    // =========================================================================
    // 4. Stuck Crew tower ballista (0 advanced) Loop & Offensive Siege Priority (Crater Lake)
    // =========================================================================
    private static void CheckStuckTowerBallistaCrewBreakAndSiegePriority()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 200 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 420, Y = 200 };
        var tower = new Building { Id = 10, Owner = 1, Type = SquareTower, X = 215, Y = 200 };
        var sites = new List<Building> { keep, enemyKeep, tower };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintKeepAndDoor(keep, sites, tiles, 100);
        var plan = BuildBoxEnclosure(keep, 156, 204, 176, 224, 204, 200, GateEastWestMapper);
        MaterializeEnclosure(plan, sites, tiles, 1, 200, true);

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(SiegeKey(x, y), out t) ? t : OpenGround();
        };

        var cap = CreateSiegeCaptain("The Copper Rider", keep, enemyKeep, read, plan);
        cap.enclosed = true;
        cap.enemyLord = new Soldier { Id = 50, Serial = 50, Owner = 2, Type = LordChimp, X = 423, Y = 203, Health = 120000, MaxHealth = 120000 };

        // Part A: Unreachable tower ballista gets 0 advanced -> releases stuck engineers and applies escalating backoff.
        var ballista = new Soldier { Id = 400, Serial = 400, Owner = 1, Type = MountedBallista, X = 218, Y = 203, Health = 1000, MaxHealth = 1000 };
        var eng1 = new Soldier { Id = 401, Serial = 401, Owner = 1, Type = Engineer, X = 190, Y = 203, Health = 1000, MaxHealth = 1000 };
        var eng2 = new Soldier { Id = 402, Serial = 402, Owner = 1, Type = Engineer, X = 191, Y = 203, Health = 1000, MaxHealth = 1000 };
        var smallOurs = new List<Soldier> { ballista, eng1, eng2 };
        var foes = new List<Soldier>();
        var hud = default(E.PlayStateReturnData);
        hud.gold = 50; hud.total_food = 60;

        bool ordered1 = cap.RunTowerBattery(50000, smallOurs, foes, sites, &hud);
        RequireSiege(ordered1 && cap.orderName == "Crew tower ballista",
            "initial ballista crew dispatch should occur when engineers are available");
        cap.activeOrder = null;

        // 600 ticks later: neither engineer moved (0 advanced!).
        bool orderedAt50600 = cap.RunTowerBattery(50600, smallOurs, foes, sites, &hud);
        RequireSiege(!orderedAt50600, "stuck ballista must not immediately re-order after 0 advanced");
        RequireSiege(!cap.assignedTowerCrew.ContainsKey(eng1.Serial) && !cap.assignedTowerCrew.ContainsKey(eng2.Serial),
            "stuck 0-advanced ballista engineers must be released from assignedTowerCrew for field siege use");
        RequireSiege(cap.EngineerAvailable(eng1, 50600) && cap.EngineerAvailable(eng2, 50600),
            "released stuck engineers must have crewBusyUntil cleared immediately");
        int retryAfter1;
        RequireSiege(cap.batteryCrewReview.TryGetValue(ballista.Serial, out retryAfter1) && retryAfter1 >= 50600 + 9000,
            "first 0-advanced failure must back off >= 9000 ticks (got " + (retryAfter1 - 50600) + ")");

        // Even at old 4500-tick interval (54600), must still be in backoff!
        RequireSiege(!cap.RunTowerBattery(54600, smallOurs, foes, sites, &hud),
            "ballista must stay backed off at +4600 ticks instead of looping every 4500 ticks");

        // Second 0-advanced failure after backoff expires -> must escalate backoff >= 24000 ticks.
        bool ordered2 = cap.RunTowerBattery(retryAfter1, smallOurs, foes, sites, &hud);
        RequireSiege(ordered2 && cap.orderName == "Crew tower ballista", "retry allowed after first backoff expires");
        cap.activeOrder = null;
        cap.RunTowerBattery(retryAfter1 + 600, smallOurs, foes, sites, &hud);
        int retryAfter2;
        RequireSiege(cap.batteryCrewReview.TryGetValue(ballista.Serial, out retryAfter2) && retryAfter2 >= retryAfter1 + 600 + 24000,
            "second 0-advanced failure must escalate backoff >= 24000 ticks (got " + (retryAfter2 - (retryAfter1 + 600)) + ")");

        // Part B: Overwhelming army superiority must NEVER be starved of siege muster/strike by Crew tower ballista.
        var capSup = CreateSiegeCaptain("The Copper Rider", keep, enemyKeep, read, plan);
        capSup.enclosed = true;
        capSup.enemyLord = new Soldier { Id = 50, Serial = 50, Owner = 2, Type = LordChimp, X = 423, Y = 203, Health = 120000, MaxHealth = 120000 };
        var bigTroops = new List<Soldier> { ballista, eng1, eng2 };
        uint serial = 5000;
        for (int i = 0; i < 60; i++)
            bigTroops.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Crossbowman, X = 183, Y = 203, Health = 1000, MaxHealth = 1000 });
        for (int i = 0; i < 40; i++)
            bigTroops.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Sword, X = 184, Y = 203, Health = 1000, MaxHealth = 1000 });
        for (int i = 0; i < 12; i++)
            bigTroops.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 2, Type = Bow, X = 420, Y = 203, Health = 1000, MaxHealth = 1000 });

        capSup.SurveyFrontierArmy(80000, bigTroops, sites);
        capSup.Maneuver(80000, bigTroops.Where(u => u.Owner == 1).ToList(), bigTroops.Where(u => u.Owner == 2).ToList(), sites, &hud);
        RequireSiege(capSup.orderName != "Crew tower ballista" && capSup.frontierMarching,
            "Overwhelming Frontier army (100 vs 12) at quiet keep must fire offensive siege muster/strike instead of being preempted by Crew tower ballista (order=" +
            capSup.orderName + ", marching=" + capSup.frontierMarching + ")");
    }

    // =========================================================================
    // 5. Cap Excess Keep-Guard Pinning (Border Patrol 63/160 -> quiet cap & dynamic threat scaling)
    // =========================================================================
    private static void CheckKeepGuardCapAndDynamicThreatScaling()
    {
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 180, Y = 200 };
        var enemyKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 420, Y = 200 };
        var sites = new List<Building> { keep, enemyKeep };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintKeepAndDoor(keep, sites, tiles, 100);
        var plan = BuildBoxEnclosure(keep, 156, 204, 176, 224, 204, 200, GateEastWestMapper);
        MaterializeEnclosure(plan, sites, tiles, 1, 200, true);

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(SiegeKey(x, y), out t) ? t : OpenGround();
        };

        var cap = CreateSiegeCaptain("The Orchard Keeper", keep, enemyKeep, read, plan);
        cap.enclosed = true;

        var troops = new List<Soldier>();
        uint serial = 6000;
        for (int i = 0; i < 90; i++)
            troops.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Crossbowman, X = 183, Y = 203, Health = 1000, MaxHealth = 1000 });
        for (int i = 0; i < 70; i++)
            troops.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 1, Type = Pikeman, X = 184, Y = 203, Health = 1000, MaxHealth = 1000 });

        // Quiet lull (0 enemy threats near keep): must NOT pin 43..63 of 160 troops at home!
        cap.SurveyFrontierArmy(90000, troops, sites);
        RequireSiege(cap.frontierHomeGuard.Count >= 10 && cap.frontierHomeGuard.Count <= 20,
            "Quiet sealed keep with 160 combat troops must cap static keep guard at a safe core (10..20), not pin 40% (got " +
            cap.frontierHomeGuard.Count + "/160)");

        // Active enemy siege approaching home (28 enemies < 45 tiles): keep guard must scale up dynamically!
        var attackers = new List<Soldier>();
        for (int i = 0; i < 28; i++)
            attackers.Add(new Soldier { Id = (int)serial, Serial = serial++, Owner = 2, Type = Swordsman, X = 210, Y = 203, Health = 1000, MaxHealth = 1000 });
        cap.SurveyFrontierArmy(90500, troops.Concat(attackers).ToList(), sites);
        RequireSiege(cap.frontierHomeGuard.Count >= 36,
            "Active threat (28 enemies near keep) must scale keep guard up dynamically (got " + cap.frontierHomeGuard.Count + ")");

        // Threat clears again -> keep guard drops back down so the full army can march out!
        cap.SurveyFrontierArmy(91000, troops, sites);
        RequireSiege(cap.frontierHomeGuard.Count <= 20,
            "Once home threat clears, keep guard must release back to quiet core (got " + cap.frontierHomeGuard.Count + ")");
    }
}
