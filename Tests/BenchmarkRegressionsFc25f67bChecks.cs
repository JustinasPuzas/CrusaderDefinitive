using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class BenchmarkRegressionsFc25f67bChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: Wave 2.6 regressions (fc25f67b: allied standing wall exists & Ring 1 seal without BypassCurtain loop, quarry/iron ox-lane clearance for 10x10 fallback + Ring 2/3 haul gates, and BypassCurtain cooldown/per-tick cap + wartime Ring 3 army throttle + PlanRing3 wall cap).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckBenchmarkRegressionsFc25f67b();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class Wave26OrderSink : INativeOrderSink
    {
        public readonly List<Enums.Goods> Bought = new List<Enums.Goods>();
        public readonly List<Enums.Goods> Sold = new List<Enums.Goods>();
        public readonly List<Enums.eChimps> Recruited = new List<Enums.eChimps>();
        public readonly List<int[]> Built = new List<int[]>();
        public readonly List<int> StartedMappers = new List<int>();
        public readonly List<int[]> AppModes = new List<int[]>();

        public int GameAction(int action, int structureId, int value, int value2)
        {
            var cmd = (Enums.GameActionCommand)action;
            if (cmd == Enums.GameActionCommand.BuyGoods) Bought.Add((Enums.Goods)value);
            else if (cmd == Enums.GameActionCommand.SellGoods) Sold.Add((Enums.Goods)value);
            else if (cmd == Enums.GameActionCommand.MakeTroop) Recruited.Add((Enums.eChimps)value);
            return 1;
        }

        public int StartMapAction(int mapper)
        {
            StartedMappers.Add(mapper);
            return 1;
        }

        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState)
        {
            Built.Add(new[] { mapper, x, y, constructingOnly ? 1 : 0, mouseState });
            return 1;
        }

        public void SetAppMode(int appMode, int appSubMode)
        {
            AppModes.Add(new[] { appMode, appSubMode });
        }

        public void Clear()
        {
            Bought.Clear();
            Sold.Clear();
            Recruited.Clear();
            Built.Clear();
            StartedMappers.Clear();
            AppModes.Clear();
        }
    }

    internal static void CheckBenchmarkRegressionsFc25f67b()
    {
        CheckAlliedStandingWallExistsAndSealsWithoutBypass();
        CheckQuarryOxLaneClearanceAndOuterRingHaulGates();
        CheckBypassCurtainCooldownPerTickCapAndRing3WartimeThrottle();
    }

    private static void RequireW26(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Wave 2.6 check failed: " + reason);
    }

    private static int W26Key(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo W26Open(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000
        };
    }

    private static E.LogicDebugInfo W26Water(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x0010
        };
    }

    private static E.LogicDebugInfo W26Rock(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x0002
        };
    }

    private static E.LogicDebugInfo W26Wall(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    private static void PaintW26Rect(Dictionary<int, E.LogicDebugInfo> tiles, int structId,
        int x0, int y0, int w, int h, int height = 8, int pathConn = 1, byte linkage = 255)
    {
        for (int dx = 0; dx < w; dx++)
            for (int dy = 0; dy < h; dy++)
                tiles[W26Key(x0 + dx, y0 + dy)] = new E.LogicDebugInfo {
                    structure_layer = structId,
                    path_connection_layer = pathConn, path_linkage_layer = linkage,
                    height_layer = height, default_height_layer = height,
                    logic_layer = 0x8000
                };
    }

    private static void PaintW26Gate(Dictionary<int, E.LogicDebugInfo> tiles, Building gate,
        bool ew, bool large, bool openLinks = true, int height = 8)
    {
        int half = large ? 3 : 2;
        int cx = gate.X + half, cy = gate.Y + half;
        int axisBits = ew ? (0x04 | 0x40) : (0x01 | 0x10);
        for (int dx = -half; dx <= half; dx++)
            for (int dy = -half; dy <= half; dy++)
            {
                bool passage = ew ? dy == 0 : dx == 0;
                tiles[W26Key(cx + dx, cy + dy)] = new E.LogicDebugInfo {
                    structure_layer = gate.Id,
                    path_connection_layer = 1,
                    path_linkage_layer = (byte)(openLinks && passage ? axisBits : 0),
                    height_layer = height + 90,
                    default_height_layer = height,
                    wall_gfx_layer = 1,
                    logic_layer = 0x8000
                };
            }
    }

    private static List<string> EventMessagesW26(Captain cap)
    {
        var list = new List<string>();
        if (cap == null || cap.events == null) return list;
        foreach (var ev in cap.events)
            list.Add(ev == null ? "" : ev.ToString());
        return list;
    }

    private static Captain CreateCaptainW26(int seatId, string lordName, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, TeamEnclosure ring, out Wave26OrderSink sink)
    {
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        var flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        Action<string, object> set = (name, value) => {
            var field = typeof(Captain).GetField(name, flags);
            if (field != null) field.SetValue(cap, value);
        };
        sink = new Wave26OrderSink();
        set("seat", seatId);
        set("frontierName", lordName);
        set("home", keep);
        set("enemy", enemyKeep);
        set("shared", ring);
        set("curtain", ring != null ? ring.Sites.Select(LocalSite).ToList() : new List<Site>());
        set("previousPerimeters", new List<TeamEnclosure>());
        set("layerTerrain", read);
        set("castleTerrain", read);
        set("alliedLords", new HashSet<int>());
        set("opponents", new HashSet<int> { enemyKeep != null ? enemyKeep.Owner : 2 });
        set("frontierBuilders", new[] { seatId });
        set("specialty", FrontierLords.Role(lordName));
        set("gateTerrain", read);
        set("siegeTerrain", read);
        set("riderTerrain", read);
        set("formationTerrain", read);
        set("mineralTerrain", read);
        set("moatTerrain", read);
        set("resourceTerrain", read);
        set("shieldTerrain", read);
        set("closedWorkerGates", new Dictionary<int, ClosedWorkerGate>());
        set("raisedDrawbridges", new Dictionary<int, ClosedWorkerGate>());
        set("allyDefenses", new Dictionary<int, AllyDefenses>());
        set("counts", new Dictionary<int, int> { { Market, 1 }, { Granary, 1 }, { Stockpile, 1 }, { StoneBarracks, 1 } });
        set("trials", new Dictionary<int, int>());
        set("lastTrial", new Dictionary<int, int>());
        set("marketRequests", new int[(int)Enums.Goods.Count]);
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
        set("recruitSiteRetryAfter", new Dictionary<int, int>());
        set("stockpileSiteRetryAfter", new Dictionary<int, int>());
        set("frontierMoat", new List<MoatCell>());
        set("moatRejectedUntil", new Dictionary<int, int>());
        set("wallRequests", new Dictionary<int, string>());
        set("clearanceSectors", new Dictionary<int, ClearanceSector>());
        set("resourceRoads", new HashSet<int>());
        set("resourceBuildingIds", new HashSet<int>());
        set("frontierRoster", new Dictionary<int, int>());
        set("squadUnits", new Dictionary<int, int>());
        set("observedWorkplaceSlots", new Dictionary<int, int>());
        set("playerOrders", new PlayerOrders(seatId, sink));
        set("events", new List<object>());
        set("frames", new List<object>());
        set("reviews", new List<object>());
        set("settlementRequests", new Dictionary<int, SettlementRequest>());
        set("workforce", new WorkforceBudget());
        set("timberOutput", new WorkforceOutput());
        set("foodOutput", new WorkforceOutput());
        set("pendingTrades", new List<ReplayTrade>());
        set("stoneSiteTries", new Dictionary<int, int>());
        set("mineralRetryAfter", new Dictionary<int, int>());
        set("deposits", new Dictionary<int, List<int>>());
        set("estateRetries", new Dictionary<int, EstateRetry>());
        set("placement", new Random(2601));
        set("mapperAvailable", new Func<int, bool>(m => true));
        set("readScore", new Func<E.multiplayer_stats_export>(() => default(E.multiplayer_stats_export)));
        cap.mapMin = 0;
        cap.mapMax = 800;
        cap.ringStage = ring != null ? Math.Max(1, ring.PlanStage) : 1;
        return cap;
    }

    private static TeamEnclosure BuildBoxRingW26(Building keep, int x0, int y0, int x1, int y1,
        int gateX, int gateY, int gateMapper, int stage = 1)
    {
        var ctor = typeof(TeamEnclosure).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(List<Building>) }, null);
        var ring = (TeamEnclosure)ctor.Invoke(new object[] { new List<Building> { keep } });
        ring.PlanStage = stage;
        var sites = ring.Sites;
        int half = IsLargeStoneGateMapper(gateMapper) ? 3 : 2;
        bool ew = IsEastWestGateMapper(gateMapper);
        sites.Add(new TeamEnclosure.Site { X = gateX, Y = gateY, Mapper = gateMapper });
        for (int x = x0; x <= x1; x++) {
            for (int y = y0; y <= y1; y++) {
                if (x != x0 && x != x1 && y != y0 && y != y1) continue;
                bool inGate = ew
                    ? (x == gateX && Math.Abs(y - gateY) <= half)
                    : (y == gateY && Math.Abs(x - gateX) <= half);
                if (inGate) continue;
                sites.Add(new TeamEnclosure.Site { X = x, Y = y, Mapper = WallMapper });
            }
        }
        ring.DeduplicateSites();
        var boundsType = typeof(TeamEnclosure).GetNestedType("Bounds", BindingFlags.NonPublic);
        object bounds = Activator.CreateInstance(boundsType);
        boundsType.GetField("L", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(bounds, x0);
        boundsType.GetField("R", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(bounds, x1);
        boundsType.GetField("T", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(bounds, y0);
        boundsType.GetField("B", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(bounds, y1);
        typeof(TeamEnclosure).GetField("boundary", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(ring, bounds);
        return ring;
    }

    private static void PaintSealedRingW26(Dictionary<int, E.LogicDebugInfo> tiles, List<Building> buildings,
        TeamEnclosure ring, int ownerSeat, ref int nextId, Func<int, int, int> wallOwnerOverride = null)
    {
        foreach (var s in ring.Sites) {
            if (s.Mapper == WallMapper && !s.TowerAccess) {
                int owner = wallOwnerOverride != null ? wallOwnerOverride(s.X, s.Y) : ownerSeat;
                tiles[W26Key(s.X, s.Y)] = W26Wall(owner);
            } else if (IsStoneGateMapper(s.Mapper)) {
                bool ew = IsEastWestGateMapper(s.Mapper);
                bool large = IsLargeStoneGateMapper(s.Mapper);
                int half = large ? 3 : 2;
                int gType = large
                    ? (int)(ew ? Enums.eStructs.STRUCT_GATE_STONE2B : Enums.eStructs.STRUCT_GATE_STONE2A)
                    : InnerGate;
                var g = new Building { Id = nextId++, Owner = ownerSeat, Type = gType, X = s.X - half, Y = s.Y - half };
                buildings.Add(g);
                PaintW26Gate(tiles, g, ew, large, true);
            }
        }
    }

    // =========================================================================
    // 1. P0 — Allied Standing Wall Counts as exists Before BypassCurtain
    //         (Kills MP-Two Falls 263x loop at 310,375 & seals solo Ring 1)
    // =========================================================================
    private static void CheckAlliedStandingWallExistsAndSealsWithoutBypass()
    {
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(W26Key(x, y), out t) ? t : W26Open();
        };
        var keep1 = new Building { Id = 1, Owner = 1, Type = 41, X = 290, Y = 371 };
        var keep2 = new Building { Id = 2, Owner = 2, Type = 41, X = 326, Y = 371 };
        var enemy3 = new Building { Id = 3, Owner = 3, Type = 41, X = 560, Y = 371 };
        PaintW26Rect(tiles, keep1.Id, keep1.X, keep1.Y, 8, 8);
        PaintW26Rect(tiles, keep2.Id, keep2.X, keep2.Y, 8, 8);
        PaintW26Rect(tiles, enemy3.Id, enemy3.X, enemy3.Y, 8, 8);

        // Seat 1's solo Ring 1 box [278..310, 359..391] contains exact MP-Two Falls wall tile (310, 375)!
        // shared.Keeps has ONLY Seat 1 (Seat 2 is NOT in shared.Keeps).
        var ring1 = BuildBoxRingW26(keep1, 278, 359, 310, 391, 278, 375, GateEastWestMapper, 1);
        var buildings = new List<Building> { keep1, keep2, enemy3 };
        int nextId = 200;
        // Paint all walls as Seat 1 EXCEPT (310, 375) built by Ally Seat 2!
        PaintSealedRingW26(tiles, buildings, ring1, 1, ref nextId, (x, y) => (x == 310 && y == 375) ? 2 : 1);

        Wave26OrderSink sink;
        var cap = CreateCaptainW26(1, "The Copper Rider", keep1, enemy3, read, ring1, out sink);
        cap.opponents.Clear();
        cap.opponents.Add(3);
        cap.opponents.Add(4);
        // Leave cap.alliedLords EMPTY to verify hud->teams[owner-1] == hud->teams[seat-1] alone works!
        cap.alliedLords.Clear();
        cap.peaceActive = false;

        // Reproduce exact Wave 2.5 263x loop condition: (310,375) already in layerObservedSites with Tries=0!
        var allyTileSite = cap.curtain.First(s => s.Mapper == WallMapper && s.X == 310 && s.Y == 375);
        cap.layerObservedSites.Add(LayerSiteKey(allyTileSite));
        allyTileSite.Confirmed = false;
        allyTileSite.Tries = 0;

        E.PlayStateReturnData hud = default(E.PlayStateReturnData);
        hud.game_time = 29130;
        hud.resources[GoodStone] = 80;
        hud.teams[0] = 1; // Seat 1 -> Team 1
        hud.teams[1] = 1; // Seat 2 -> Team 1 (ALLY!)
        hud.teams[2] = 2; // Seat 3 -> Team 2 (ENEMY)
        hud.teams[3] = 2; // Seat 4 -> Team 2 (ENEMY)

        var own = buildings.Where(b => b.Owner == 1).ToList();
        for (int tick = 29130; tick <= 34530; tick += 180) {
            cap.nextCurtainBuild = 0;
            cap.BuildCurtain(tick, &hud, own, buildings, false);
        }

        int bypassUnavailableLogs = EventMessagesW26(cap).Count(m => m.IndexOf("Wall bypass unavailable", StringComparison.Ordinal) >= 0);
        RequireW26(bypassUnavailableLogs == 0,
            "1A: Allied Seat 2 standing wall at (310,375) must trigger 0 'Wall bypass unavailable' logs (got " + bypassUnavailableLogs + ")");
        RequireW26(cap.bypassCallsThisTick == 0 && cap.bypassTileCooldownUntil == null && cap.nextBypass == 0,
            "1A: Allied standing wall at (310,375) must trigger 0 BypassCurtain calls (calls=" + cap.bypassCallsThisTick + ", nextBypass=" + cap.nextBypass + ")");
        RequireW26(allyTileSite.Confirmed,
            "1A: Allied Seat 2 standing wall at (310,375) must count as exists and confirm the site");
        RequireW26(cap.enclosed && ring1.IsClosed(buildings, read),
            "1A: Solo Ring 1 with Ally Seat 2 wall at (310,375) must seal cleanly (enclosed=" + cap.enclosed + ")");

        // Also verify ReconcileLayerSites observes allied walls but NEVER enemy walls
        cap.layerObservedSites.Clear();
        tiles[W26Key(310, 376)] = W26Wall(3); // Enemy Seat 3 wall
        cap.ReconcileLayerSites(35000, buildings);
        var enemyTileSite = cap.curtain.First(s => s.Mapper == WallMapper && s.X == 310 && s.Y == 376);
        RequireW26(cap.layerObservedSites.Contains(LayerSiteKey(allyTileSite)),
            "1B: ReconcileLayerSites must observe Ally Seat 2 standing wall at (310,375)");
        RequireW26(!cap.layerObservedSites.Contains(LayerSiteKey(enemyTileSite)),
            "1B: ReconcileLayerSites must NOT observe Enemy Seat 3 standing wall at (310,376)");

        // Negative control: opposing Enemy Seat 3 standing wall at (310, 375) MUST NOT count as exists and MUST trigger BypassCurtain!
        tiles[W26Key(310, 375)] = W26Wall(3);
        tiles[W26Key(310, 376)] = W26Wall(1);
        Wave26OrderSink enemySink;
        var enemyRing = BuildBoxRingW26(keep1, 278, 359, 310, 391, 278, 375, GateEastWestMapper, 1);
        var enemyCap = CreateCaptainW26(1, "The Copper Rider", keep1, enemy3, read, enemyRing, out enemySink);
        enemyCap.opponents.Clear();
        enemyCap.opponents.Add(3);
        enemyCap.peaceActive = false;
        var blockedEnemySite = enemyCap.curtain.First(s => s.Mapper == WallMapper && s.X == 310 && s.Y == 375);
        blockedEnemySite.Confirmed = false;
        blockedEnemySite.Tries = 0;
        enemyCap.nextCurtainBuild = 0;
        enemyCap.nextBypass = 0;
        enemyCap.BuildCurtain(30000, &hud, own, buildings, false);
        bool bypassedEnemy = EventMessagesW26(enemyCap).Any(m => m.IndexOf("Linking the wall around blocked tile 310,375", StringComparison.Ordinal) >= 0) ||
            !enemyRing.Sites.Any(s => s.Mapper == WallMapper && s.X == 310 && s.Y == 375);
        RequireW26(!enemyCap.IsFriendlyWallOwner(3, &hud) && bypassedEnemy,
            "1C negative control: Opposing Enemy Seat 3 standing wall at (310,375) MUST still trigger BypassCurtain and reroute");
    }

    // =========================================================================
    // 2. P0 — Quarry-to-Stockpile Ox-Haul Lane Clearance
    //         (a) 10x10 Exterior Fallback Rejects Ox-Lane Choking Pads
    //         (b) Ring 2 & Ring 3 Open Wide Passable Haul Gates on Ox Lanes
    // =========================================================================
    private static void CheckQuarryOxLaneClearanceAndOuterRingHaulGates()
    {
        // 2A: Border Patrol coordinates — Keep (280,370), Stockpile (272,370),
        //     Quarries (235,373)/(240,367)/(234,367), OxTether (242,372).
        //     Flank 10x10 pad (257,372) [255..264, 370..379] sits directly on the ox corridor!
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(W26Key(x, y), out t) ? t : W26Open();
        };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 280, Y = 369 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 369 };
        var stockpile = new Building { Id = 10, Owner = 1, Type = Stockpile, X = 272, Y = 370 };
        var q1 = new Building { Id = 11, Owner = 1, Type = Quarry, X = 235, Y = 373 };
        var q2 = new Building { Id = 12, Owner = 1, Type = Quarry, X = 240, Y = 367 };
        var q3 = new Building { Id = 13, Owner = 1, Type = Quarry, X = 234, Y = 367 };
        var ox = new Building { Id = 14, Owner = 1, Type = OxTether, X = 242, Y = 372 };
        var iron = new Building { Id = 15, Owner = 1, Type = IronMine, X = 282, Y = 335 };
        PaintW26Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        PaintW26Rect(tiles, stockpile.Id, stockpile.X, stockpile.Y, 4, 4);
        PaintW26Rect(tiles, q1.Id, q1.X, q1.Y, 6, 6);
        PaintW26Rect(tiles, q2.Id, q2.X, q2.Y, 6, 6);
        PaintW26Rect(tiles, q3.Id, q3.X, q3.Y, 6, 6);
        PaintW26Rect(tiles, ox.Id, ox.X, ox.Y, 2, 2);
        PaintW26Rect(tiles, iron.Id, iron.X, iron.Y, 4, 4);
        // Add a rock outcrop at x=255..257, y=365..369 to force a curved BFS detour alongside straight-line corridor
        for (int x = 255; x <= 257; x++)
            for (int y = 365; y <= 369; y++)
                tiles[W26Key(x, y)] = W26Rock();

        var buildings = new List<Building> { keep, enemy, stockpile, q1, q2, q3, ox, iron };
        var own = buildings.Where(b => b.Owner == 1).ToList();

        var ring1 = BuildBoxRingW26(keep, 267, 356, 300, 389, 267, 372, GateEastWestMapper, 1);
        int gId = 200;
        PaintSealedRingW26(tiles, buildings, ring1, 1, ref gId);
        // Make Ring 1 interior non-buildable (sloped) except keep/stockpile/gate approach so LayerPlacement uses TryLayerServiceExteriorFallback!
        Func<int, int, E.LogicDebugInfo> extRead = (x, y) => {
            E.LogicDebugInfo t;
            if (tiles.TryGetValue(W26Key(x, y), out t)) return t;
            if (x > 267 && x < 300 && y > 356 && y < 389) {
                if (y >= 370 && y <= 374) return W26Open(); // interior road to gate & stockpile
                return new E.LogicDebugInfo {
                    path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = 8, default_height_layer = 8, logic_layer = 0x8008
                };
            }
            return W26Open();
        };
        own = buildings.Where(b => b.Owner == 1).ToList();
        Wave26OrderSink sink;
        var cap = CreateCaptainW26(1, "The Copper Rider", keep, enemy, extRead, ring1, out sink);
        cap.counts[StoneBarracks] = 0;
        cap.layerPlacementTick = 2000;

        var haulCorridors = cap.CollectMineralHaulCorridorTiles(own, buildings, extRead);
        RequireW26(haulCorridors.Contains(W26Key(257, 372)) && haulCorridors.Contains(W26Key(255, 372)),
            "2A: CollectMineralHaulCorridorTiles must cover Border Patrol quarry->stockpile ox lane at (257,372)");
        RequireW26(haulCorridors.Contains(W26Key(280, 350)),
            "2A: CollectMineralHaulCorridorTiles must also cover active iron-mine->stockpile corridor");

        // Verify 10x10 exterior fallback rejects (257,372) for ALL THREE 10x10 recruitment structures!
        foreach (string svc in new[] { "stockade", "barracks", "post" }) {
            var plan = new Plan(svc, 1, 22);
            int bx = keep.X, by = keep.Y;
            bool ok = cap.LayerPlacement(plan, buildings, ref bx, ref by, null, null, false);
            RequireW26(ok, "2A: LayerPlacement exterior fallback must find a safe off-lane pad for " + svc);
            int minOff, maxOff;
            BuildingFootprintBounds(plan.Type, out minOff, out maxOff);
            for (int dx = minOff; dx <= maxOff; dx++) {
                for (int dy = minOff; dy <= maxOff; dy++) {
                    RequireW26(!haulCorridors.Contains(W26Key(bx + dx, by + dy)),
                        "2A: 10x10 exterior pad (" + bx + "," + by + ") for " + svc +
                        " must NEVER overlap quarry/iron ox corridor tile (" + (bx + dx) + "," + (by + dy) + ")");
                }
            }
            RequireW26(Math.Abs(bx - 257) > 4 || Math.Abs(by - 372) > 4,
                "2A: Exterior fallback for " + svc + " must reject Border Patrol choke site (257,372), got (" + bx + "," + by + ")");
        }

        // Negative control: when ONLY tiles overlapping the quarry ox corridor are buildable (rest water),
        // LayerPlacement exterior fallback MUST refuse placement instead of choking the ox lane!
        Func<int, int, E.LogicDebugInfo> chokeRead = (x, y) => {
            E.LogicDebugInfo t;
            if (tiles.TryGetValue(W26Key(x, y), out t)) return t;
            // Walkable corridor from quarries through (257,372) to gate & stockpile, with ONLY a 14x14 strip
            // directly across the quarry->stockpile corridor flat/buildable and all other exterior tiles water!
            if (x >= 232 && x <= 278 && y >= 365 && y <= 379) {
                if (x >= 252 && x <= 265 && y >= 367 && y <= 380) return W26Open();
                return new E.LogicDebugInfo {
                    path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = 8, default_height_layer = 8, logic_layer = 0x8008
                };
            }
            return W26Water();
        };
        Wave26OrderSink chokeSink;
        var chokeCap = CreateCaptainW26(1, "The Copper Rider", keep, enemy, chokeRead, ring1, out chokeSink);
        chokeCap.counts[StoneBarracks] = 0;
        chokeCap.layerPlacementTick = 2000;
        int cbx = keep.X, cby = keep.Y;
        bool chokedPlaced = chokeCap.LayerPlacement(new Plan("stockade", 1, 22), buildings, ref cbx, ref cby, null, null, false);
        RequireW26(!chokedPlaced,
            "2A negative control: Exterior fallback MUST refuse placement when the only open 10x10 spot chokes a quarry ox lane (got " + cbx + "," + cby + ")");

        // 2B: Ring 2 & Ring 3 contours preserve wide passable haul gates across active quarry->stockpile ox lanes!
        var pTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> pRead = (x, y) => {
            E.LogicDebugInfo t;
            return pTiles.TryGetValue(W26Key(x, y), out t) ? t : W26Open();
        };
        var pKeep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var pEnemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 260 };
        var pSp = new Building { Id = 10, Owner = 1, Type = Stockpile, X = 268, Y = 262 };
        // Place Quarry + OxTether due NORTH of keep (perpendicular to East enemy axis!) outside Ring 2 (~44 tiles north),
        // AND an outer Quarry due SOUTH outside Ring 3 (~66 tiles south)!
        var pQuarryN = new Building { Id = 11, Owner = 1, Type = Quarry, X = 258, Y = 212 };
        var pOxN = new Building { Id = 12, Owner = 1, Type = OxTether, X = 262, Y = 219 };
        var pQuarryS = new Building { Id = 13, Owner = 1, Type = Quarry, X = 258, Y = 330 };
        var pOxS = new Building { Id = 14, Owner = 1, Type = OxTether, X = 262, Y = 327 };
        PaintW26Rect(pTiles, pKeep.Id, pKeep.X, pKeep.Y, 8, 8);
        PaintW26Rect(pTiles, pSp.Id, pSp.X, pSp.Y, 4, 4);
        PaintW26Rect(pTiles, pQuarryN.Id, pQuarryN.X, pQuarryN.Y, 6, 6);
        PaintW26Rect(pTiles, pOxN.Id, pOxN.X, pOxN.Y, 2, 2);
        PaintW26Rect(pTiles, pQuarryS.Id, pQuarryS.X, pQuarryS.Y, 6, 6);
        PaintW26Rect(pTiles, pOxS.Id, pOxS.X, pOxS.Y, 2, 2);
        var pBuildings = new List<Building> { pKeep, pEnemy, pSp, pQuarryN, pOxN, pQuarryS, pOxS };

        var scratch = new CastlePlanScratch();
        var r1 = TeamEnclosure.PlanRing1(new List<Building> { pKeep }, pEnemy, pBuildings, pRead, 800);
        RequireW26(r1 != null, "2B: PlanRing1 failed");
        var r2 = TeamEnclosure.PlanRing2(new List<Building> { pKeep }, pEnemy, pBuildings, pRead, r1, scratch, 800);
        RequireW26(r2 != null && r2.Ring2Info != null && r2.BeltInfo != null, "2B: PlanRing2 failed");

        var r2Gates = r2.Sites.Where(s => IsStoneGateMapper(s.Mapper)).ToList();
        var northHaulGateR2 = r2Gates.FirstOrDefault(g => g.Y < pKeep.Y - 15 && Math.Abs(g.X - (pQuarryN.X + 3)) <= 16);
        RequireW26(northHaulGateR2 != null,
            "2B: PlanRing2 must open a haul gate on the northern quarry->stockpile corridor (gates: " +
            String.Join(", ", r2Gates.Select(g => g.Mapper + "@" + g.X + "," + g.Y)) + ")");
        RequireW26(IsLargeStoneGateMapper(northHaulGateR2.Mapper),
            "2B: Open-terrain Ring 2 quarry haul gate should prefer wide 7x7 stone gate (146/147), got mapper " + northHaulGateR2.Mapper);
        RequireW26(r2.Ring2Info.FailedDryRoutes == 0,
            "2B: Ring 2 haul gate dry corridors must pass cleanly (failed=" + r2.Ring2Info.FailedDryRoutes + ")");
        // Verify no Ring 2 flush moat sits directly inside the quarry haul gate approach
        for (int step = 1; step <= 6; step++) {
            int gx = northHaulGateR2.X + northHaulGateR2.OutX * step;
            int gy = northHaulGateR2.Y + northHaulGateR2.OutY * step;
            RequireW26(!r2.IsFlushMoatBelt(gx, gy),
                "2B: Ring 2 flush moat must not block quarry haul gate approach at " + gx + "," + gy);
        }

        // Now plan Ring 3 and verify the southern quarry (outside Ring 3) also gets a passable haul gate!
        var r3 = TeamEnclosure.PlanRing3(new List<Building> { pKeep }, pEnemy, pBuildings, pRead, r1, r2, scratch, 800);
        RequireW26(r3 != null && r3.Ring3Info != null && r3.BeltInfo != null, "2B: PlanRing3 failed");
        var r3Gates = r3.Sites.Where(s => IsStoneGateMapper(s.Mapper)).ToList();
        var southHaulGateR3 = r3Gates.FirstOrDefault(g => g.Y > pKeep.Y + 20 && Math.Abs(g.X - (pQuarryS.X + 3)) <= 18);
        RequireW26(southHaulGateR3 != null,
            "2B: PlanRing3 must open a haul gate on the southern quarry->stockpile corridor (gates: " +
            String.Join(", ", r3Gates.Select(g => g.Mapper + "@" + g.X + "," + g.Y)) + ")");
        RequireW26(r3.Ring3Info.FailedDryRoutes == 0,
            "2B: Ring 3 haul gate dry corridors must pass cleanly (failed=" + r3.Ring3Info.FailedDryRoutes + ")");
    }

    // =========================================================================
    // 3. P1 — Per-Tile BypassCurtain Cooldown (<= 2/tick), Wartime Ring 3
    //         Army-Readiness Throttle, and PlanRing3 Outer-Overflow Wall Cap
    // =========================================================================
    private static void CheckBypassCurtainCooldownPerTickCapAndRing3WartimeThrottle()
    {
        // 3A: Deterministic per-tile BypassCurtain cooldown (>= 180 ticks) + per-tick cap (<= 2/tick)
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(W26Key(x, y), out t) ? t : W26Open();
        };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 260 };
        PaintW26Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        var buildings = new List<Building> { keep, enemy };
        var ring = BuildBoxRingW26(keep, 248, 248, 280, 280, 248, 264, GateEastWestMapper, 1);
        int nextId = 200;
        PaintSealedRingW26(tiles, buildings, ring, 1, ref nextId);

        // Surround 3 wall sites with walkable-but-unbuildable slope (NOT a natural barrier!) so TryBypass MUST fail cleanly on each!
        int[][] unbypassable = { new[] { 280, 255 }, new[] { 280, 265 }, new[] { 280, 275 } };
        for (int wx = 268; wx <= 296; wx++) {
            for (int wy = 248; wy <= 280; wy++) {
                if (!ring.Sites.Any(s => s.X == wx && s.Y == wy)) {
                    tiles[W26Key(wx, wy)] = new E.LogicDebugInfo {
                        path_connection_layer = 1, path_linkage_layer = 255,
                        height_layer = 8, default_height_layer = 8, logic_layer = 0x8008
                    };
                }
            }
        }
        foreach (var pt in unbypassable) {
            // Mark the target tile itself as blocked by foreign rubble so it needs bypass
            tiles[W26Key(pt[0], pt[1])] = new E.LogicDebugInfo {
                structure_layer = 999, path_connection_layer = 0, path_linkage_layer = 0,
                height_layer = 8, default_height_layer = 8, logic_layer = 0x8000
            };
        }

        Wave26OrderSink sink;
        var cap = CreateCaptainW26(1, "The Copper Rider", keep, enemy, read, ring, out sink);
        cap.peaceActive = false;

        RequireW26(BypassTileCooldownTicks >= 180, "3A: BypassTileCooldownTicks must be >= 180");
        RequireW26(MaxBypassCallsPerTick == 2, "3A: MaxBypassCallsPerTick must be 2");

        // Call #1 on tile 0 at tick 10000 -> fails, consumes slot 1/2, puts tile 0 on cooldown
        RequireW26(!cap.BypassCurtain(10000, unbypassable[0][0], unbypassable[0][1], buildings),
            "3A: Tile 0 surrounded by water must return false");
        RequireW26(cap.bypassCallsThisTick == 1, "3A: First call must count as 1/2");
        RequireW26(cap.IsBypassTileCooling(10000, unbypassable[0][0], unbypassable[0][1]) &&
            cap.IsBypassTileCooling(10000 + 179, unbypassable[0][0], unbypassable[0][1]),
            "3A: Failed tile 0 must remain on cooldown for at least 180 ticks");

        // Same-tile retry on same tick -> skipped by per-tile cooldown WITHOUT consuming slot 2/2!
        RequireW26(!cap.BypassCurtain(10000, unbypassable[0][0], unbypassable[0][1], buildings),
            "3A: Cooling tile 0 must immediately return false");
        RequireW26(cap.bypassCallsThisTick == 1,
            "3A: Cooling tile retry must NOT invoke TryBypass or increment per-tick counter (got " + cap.bypassCallsThisTick + ")");

        // Call #2 on distinct tile 1 at tick 10000 -> fails, consumes slot 2/2
        RequireW26(!cap.BypassCurtain(10000, unbypassable[1][0], unbypassable[1][1], buildings),
            "3A: Tile 1 must return false");
        RequireW26(cap.bypassCallsThisTick == 2, "3A: Second distinct tile must reach cap 2/2");

        // Call #3 on distinct tile 2 at SAME tick 10000 -> capped at <= 2/tick without putting tile 2 on cooldown!
        RequireW26(!cap.BypassCurtain(10000, unbypassable[2][0], unbypassable[2][1], buildings),
            "3A: Third call on same tick must be capped");
        RequireW26(cap.bypassCallsThisTick == 2 && !cap.IsBypassTileCooling(10000, unbypassable[2][0], unbypassable[2][1]),
            "3A: Per-tick cap must block 3rd invocation without cooling tile 2");

        // Next tick (10001): tile 2 is allowed (counter resets to 1), while tile 0 is STILL cooling!
        RequireW26(!cap.BypassCurtain(10001, unbypassable[2][0], unbypassable[2][1], buildings),
            "3A: Tile 2 at tick 10001 must execute and fail");
        RequireW26(cap.bypassCallsThisTick == 1 && cap.IsBypassTileCooling(10001, unbypassable[2][0], unbypassable[2][1]),
            "3A: Counter must reset on new tick and cool tile 2 after failing");
        RequireW26(!cap.BypassCurtain(10001, unbypassable[0][0], unbypassable[0][1], buildings) && cap.bypassCallsThisTick == 1,
            "3A: Tile 0 must still be skipped by per-tile cooldown at tick 10001");

        // After BypassTileCooldownTicks elapses, tile 0 becomes eligible again
        RequireW26(!cap.IsBypassTileCooling(10000 + BypassTileCooldownTicks, unbypassable[0][0], unbypassable[0][1]),
            "3A: Tile 0 cooldown must expire after BypassTileCooldownTicks");

        // Verify BuildCurtain does NOT spin/spam 'Wall bypass unavailable' on an observed-repair rubble tile during cooldown
        Wave26OrderSink spinSink;
        var spinCap = CreateCaptainW26(1, "The Copper Rider", keep, enemy, read, ring, out spinSink);
        spinCap.peaceActive = false;
        var spinSite = spinCap.curtain.First(s => s.Mapper == WallMapper && s.X == unbypassable[0][0] && s.Y == unbypassable[0][1]);
        spinCap.layerObservedSites.Add(LayerSiteKey(spinSite));
        spinSite.Confirmed = false;
        spinSite.Tries = 0;
        E.PlayStateReturnData spinHud = default(E.PlayStateReturnData);
        spinHud.game_time = 20000;
        spinHud.resources[GoodStone] = 80;
        var ownSpin = buildings.Where(b => b.Owner == 1).ToList();
        for (int tk = 20000; tk < 20000 + BypassTileCooldownTicks; tk += 20) {
            spinCap.nextCurtainBuild = 0;
            spinCap.nextBypass = 0;
            spinCap.BuildCurtain(tk, &spinHud, ownSpin, buildings, false);
        }
        int spinLogCount = EventMessagesW26(spinCap).Count(m => m.IndexOf("Wall bypass unavailable around blocked tile " + unbypassable[0][0] + "," + unbypassable[0][1], StringComparison.Ordinal) >= 0);
        RequireW26(spinLogCount <= 1,
            "3A: BuildCurtain must NOT spin/spam 'Wall bypass unavailable' within BypassTileCooldownTicks (got " + spinLogCount + " logs)");

        // 3B: Wartime Ring 3 army-readiness throttle (ownArmy >= 45 && threat < 4 && stone >= 40)
        RequireW26(Ring3WallThrottledForArmyReadiness(true, false, 3, false, 44, 0, 80),
            "3B: Ring 3 wartime must throttle when ownArmy < 45 (44)");
        RequireW26(Ring3WallThrottledForArmyReadiness(true, false, 3, false, 50, 4, 80),
            "3B: Ring 3 wartime must throttle when activeThreat >= 4 (4)");
        RequireW26(Ring3WallThrottledForArmyReadiness(true, false, 3, false, 50, 3, 39),
            "3B: Ring 3 wartime must throttle when stone < 40 (39)");
        RequireW26(!Ring3WallThrottledForArmyReadiness(true, false, 3, false, 45, 3, 40),
            "3B: Ring 3 wartime must proceed at ownArmy==45, threat==3, stone==40");
        RequireW26(!Ring3WallThrottledForArmyReadiness(true, false, 2, false, 10, 8, 10),
            "3B: Ring 1/2 sealing must NEVER be blocked by Ring 3 army throttle");
        RequireW26(!Ring3WallThrottledForArmyReadiness(true, false, 3, true, 10, 8, 10),
            "3B: Observed breach repairs must NEVER be blocked by Ring 3 army throttle");
        RequireW26(!Ring3WallThrottledForArmyReadiness(true, true, 3, false, 0, 0, 10),
            "3B: Peacetime Ring 3 must NOT be blocked by wartime army throttle");

        // End-to-end BuildCurtain + TradeFrontierStone verification for wartime Ring 3 throttle!
        var r3Tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> r3Read = (x, y) => {
            E.LogicDebugInfo t;
            return r3Tiles.TryGetValue(W26Key(x, y), out t) ? t : W26Open();
        };
        var r3Keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var r3Enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 260 };
        PaintW26Rect(r3Tiles, r3Keep.Id, r3Keep.X, r3Keep.Y, 8, 8);
        var r3Buildings = new List<Building> { r3Keep, r3Enemy };
        var innerRing2 = BuildBoxRingW26(r3Keep, 240, 240, 286, 286, 240, 263, GateEastWestMapper, 2);
        var outerRing3 = BuildBoxRingW26(r3Keep, 224, 224, 302, 302, 224, 263, GateEastWestMapper, 3);
        int idR3 = 300;
        PaintSealedRingW26(r3Tiles, r3Buildings, innerRing2, 1, ref idR3);
        // Place outer Ring 3 gate standing so walls would otherwise be immediately buildable
        var r3GateSite = outerRing3.Sites.First(s => IsStoneGateMapper(s.Mapper));
        var r3GateB = new Building { Id = idR3++, Owner = 1, Type = InnerGate, X = r3GateSite.X - 2, Y = r3GateSite.Y - 2 };
        r3Buildings.Add(r3GateB);
        PaintW26Gate(r3Tiles, r3GateB, true, false, true);

        Wave26OrderSink r3Sink;
        var r3Cap = CreateCaptainW26(1, "The Copper Rider", r3Keep, r3Enemy, r3Read, outerRing3, out r3Sink);
        r3Cap.previousPerimeters.Add(innerRing2);
        r3Cap.ringStage = 3;
        r3Cap.peaceActive = false;
        r3Cap.threatCount = 0;
        r3Cap.frontierThreat = 0;
        // Mark inner Ring 2 walls observed
        foreach (var s in innerRing2.Sites)
            if (s.Mapper == WallMapper) r3Cap.layerObservedSites.Add(LayerSiteKey(LocalSite(s)));
        // Give 30 own combat troops (< 45!)
        r3Cap.frontierRoster[Crossbowman] = 20;
        r3Cap.frontierRoster[Pikeman] = 10;

        E.PlayStateReturnData r3Hud = default(E.PlayStateReturnData);
        r3Hud.game_time = 65000;
        r3Hud.gold = 2500;
        r3Hud.total_food = 120;
        r3Hud.popularity = 80;
        r3Hud.population = 40;
        r3Hud.resources[GoodStone] = 80;
        var r3Own = r3Buildings.Where(b => b.Owner == 1).ToList();

        r3Cap.nextCurtainBuild = 0;
        bool placedUnderArmy = r3Cap.BuildCurtain(65000, &r3Hud, r3Own, r3Buildings, false);
        RequireW26(!placedUnderArmy && r3Sink.Built.Count == 0 && r3Sink.StartedMappers.Count == 0,
            "3B: Wartime Ring 3 MUST hold expansion walls while ownArmy == 30 (< 45)");

        // TradeFrontierStone must also hold wartime stone buying for Ring 3 when ownArmy < 45!
        r3Hud.resources[GoodStone] = 10;
        r3Cap.frontierStoneTarget = 80;
        r3Cap.nextStoneTrade = 0;
        r3Cap.layerBreachObserved = false;
        bool boughtStoneThrottled = r3Cap.TradeFrontierStone(65000, &r3Hud);
        RequireW26(!boughtStoneThrottled && r3Sink.Bought.Count == 0,
            "3B: TradeFrontierStone must NOT buy stone for wartime Ring 3 while ownArmy < 45");
        r3Hud.resources[GoodStone] = 80;

        // Now breach an observed Ring 2 wall -> Ring 2 breach repair MUST proceed immediately even with ownArmy == 30!
        var breachTarget = innerRing2.Sites.First(s => s.Mapper == WallMapper && s.X == 286 && s.Y == 260);
        r3Tiles[W26Key(breachTarget.X, breachTarget.Y)] = W26Open();
        r3Sink.Clear();
        r3Cap.nextCurtainBuild = 0;
        bool repairedInner = r3Cap.BuildCurtain(65020, &r3Hud, r3Own, r3Buildings, false);
        RequireW26(repairedInner && r3Cap.drawing != null && r3Cap.drawing.X == breachTarget.X && r3Cap.drawing.Y == breachTarget.Y,
            "3B: Ring 2 breach repair MUST proceed immediately even when wartime Ring 3 is throttled (ownArmy=30)");
        // Restore breach & clear drawing
        r3Tiles[W26Key(breachTarget.X, breachTarget.Y)] = W26Wall(1);
        r3Cap.drawing = null;

        // Ring 2 sealing (ringStage == 2) MUST ALSO proceed when ownArmy == 40 (>= 35 Ring 2 gate, < 45 Ring 3 gate)!
        var sealR2Tiles = new Dictionary<int, E.LogicDebugInfo>(r3Tiles);
        var sealWallSite = innerRing2.Sites.First(s => s.Mapper == WallMapper && s.X == 286 && s.Y == 258);
        sealR2Tiles[W26Key(sealWallSite.X, sealWallSite.Y)] = W26Open();
        Func<int, int, E.LogicDebugInfo> sealR2Read = (x, y) => {
            E.LogicDebugInfo t;
            return sealR2Tiles.TryGetValue(W26Key(x, y), out t) ? t : W26Open();
        };
        Wave26OrderSink sealR2Sink;
        var sealR2Cap = CreateCaptainW26(1, "The Copper Rider", r3Keep, r3Enemy, sealR2Read, innerRing2, out sealR2Sink);
        sealR2Cap.ringStage = 2;
        sealR2Cap.peaceActive = false;
        sealR2Cap.frontierRoster[Crossbowman] = 25;
        sealR2Cap.frontierRoster[Pikeman] = 15;
        sealR2Cap.nextCurtainBuild = 0;
        bool sealedR2UnderArmy = sealR2Cap.BuildCurtain(65040, &r3Hud, r3Own, r3Buildings, false);
        RequireW26(sealedR2UnderArmy && sealR2Cap.drawing != null && sealR2Cap.drawing.X == sealWallSite.X && sealR2Cap.drawing.Y == sealWallSite.Y,
            "3B: Ring 2 sealing MUST proceed when ownArmy == 40 (>= 35 Ring 2 gate, < 45 Ring 3 gate)");

        // Raise army to 50 (>= 45), threat < 4, stone >= 40 -> Ring 3 expansion MUST resume!
        r3Cap.frontierRoster[Crossbowman] = 30;
        r3Cap.frontierRoster[Pikeman] = 20;
        r3Sink.Clear();
        r3Cap.nextCurtainBuild = 0;
        bool placedReady = r3Cap.BuildCurtain(65100, &r3Hud, r3Own, r3Buildings, false);
        RequireW26(placedReady && r3Cap.drawing != null && r3Cap.drawing.Mapper == WallMapper,
            "3B: Wartime Ring 3 MUST resume building once ownArmy >= 45, threat < 4, and stone >= 40");

        // Verify Ring 3 per-tick rotating scan cap advances cursor by Ring3MaxSitesScannedPerTick (<= 48)
        // instead of scanning all 300+ unbuilt Ring 3 walls when stone is reserved for barracks!
        r3Cap.drawing = null;
        r3Cap.ring3ScanCursor = 0;
        r3Hud.resources[GoodStone] = 40; // >= Ring3WartimeMinStone (40), unthrottled,
        // wait: with StoneBarracks already standing reserve == 0, so temporarily drop stone check via threat/stone?
        // Instead place an unbuilt barracks reserve (counts[StoneBarracks] == 0 -> reserve == 40, cost == 1 -> stone 40 < 41)
        // so all 300+ unbuilt Ring 3 walls are evaluated without placing -> cursor must advance by exact Ring3MaxSitesScannedPerTick!
        r3Cap.counts[StoneBarracks] = 0;
        var r3OwnNoBarracks = r3Own.Where(b => b.Type != StoneBarracks).ToList();
        r3Cap.nextCurtainBuild = 0;
        r3Cap.BuildCurtain(65200, &r3Hud, r3OwnNoBarracks, r3Buildings, false);
        RequireW26(r3Cap.ring3ScanCursor == Ring3MaxSitesScannedPerTick,
            "3B: Ring 3 per-tick scan cap must evaluate exactly Ring3MaxSitesScannedPerTick (" +
            Ring3MaxSitesScannedPerTick + ") unbuilt expansion walls and advance cursor (got " + r3Cap.ring3ScanCursor + ")");
        r3Cap.counts[StoneBarracks] = 1;

        // 3C: PlanRing3 outer-overflow wall cap tightens open rings (<= MaxRing3BuiltWallSites) AND
        //     rejects unsustainable River-Crossing-sized 396+ outer overflow rings!
        var openTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> openRead = (x, y) => {
            E.LogicDebugInfo t;
            return openTiles.TryGetValue(W26Key(x, y), out t) ? t : W26Open();
        };
        var oKeep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var oEnemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 260 };
        PaintW26Rect(openTiles, oKeep.Id, oKeep.X, oKeep.Y, 8, 8);
        var oBuildings = new List<Building> { oKeep, oEnemy };
        var scratch = new CastlePlanScratch();
        var oR1 = TeamEnclosure.PlanRing1(new List<Building> { oKeep }, oEnemy, oBuildings, openRead, 800);
        var oR2 = TeamEnclosure.PlanRing2(new List<Building> { oKeep }, oEnemy, oBuildings, openRead, oR1, scratch, 800);
        var oR3 = TeamEnclosure.PlanRing3(new List<Building> { oKeep }, oEnemy, oBuildings, openRead, oR1, oR2, scratch, 800);
        RequireW26(oR3 != null && oR3.Ring3Info != null, "3C: Compact open-map PlanRing3 must succeed");
        RequireW26(oR3.Ring3Info.BuiltWallTiles <= TeamEnclosure.MaxRing3BuiltWallSites,
            "3C: PlanRing3 must cap built walls <= " + TeamEnclosure.MaxRing3BuiltWallSites +
            " (got " + oR3.Ring3Info.BuiltWallTiles + ")");
        RequireW26(oR3.Ring3Info.OverflowPads.Count >= 10,
            "3C: Compact PlanRing3 must retain >= 10 connected overflow pads (got " + oR3.Ring3Info.OverflowPads.Count + ")");

        // River Crossing oversized Ring 2 (344-tile Ring 2 on open ground -> any enclosing Ring 3 exceeds cap!):
        var hugeR2 = BuildBoxRingW26(oKeep, 217, 217, 305, 305, 305, 260, GateEastWestMapper, 2);
        var hugeR3 = TeamEnclosure.PlanRing3(new List<Building> { oKeep }, oEnemy, oBuildings, openRead, oR1, hugeR2, scratch, 800);
        RequireW26(hugeR3 == null,
            "3C: Oversized River-Crossing Ring 2 (344+ walls on open ground) must NOT spawn an unsustainable 396+ wall Ring 3 (got " +
            (hugeR3 != null && hugeR3.Ring3Info != null ? hugeR3.Ring3Info.BuiltWallTiles.ToString() : "null") + ")");

        // Also verify PlanRingForStage(..., stage: 3) does NOT silently fall back to legacy TeamEnclosure.Layered!
        Wave26OrderSink stageSink;
        var stageCap = CreateCaptainW26(1, "The Copper Rider", oKeep, oEnemy, openRead, hugeR2, out stageSink);
        stageCap.previousPerimeters.Add(oR1);
        var stage3Result = stageCap.PlanRingForStage(new List<Building> { oKeep }, oEnemy, oBuildings, hugeR2, 3);
        RequireW26(stage3Result == null,
            "3C: PlanRingForStage(stage=3) must return null when PlanRing3 rejects an unsustainable outer ring instead of falling back to Layered");
    }
}
