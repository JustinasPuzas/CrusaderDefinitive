using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class BenchmarkRegressionsCb01a65aChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: Wave 2.7 regressions (cb01a65a: wartime Ring 2 rush throttle, quarry+OxTether same-side Ring 2 co-enclosure & stockpile-side placement, and sealed Ring 2 CRENAL=26 priority window ahead of Ring 3).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckBenchmarkRegressionsCb01a65a();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class Wave27OrderSink : INativeOrderSink
    {
        public readonly List<Enums.Goods> Bought = new List<Enums.Goods>();
        public readonly List<Enums.Goods> Sold = new List<Enums.Goods>();
        public readonly List<int[]> Built = new List<int[]>();
        public readonly List<int> StartedMappers = new List<int>();

        public int GameAction(int action, int structureId, int value, int value2)
        {
            var cmd = (Enums.GameActionCommand)action;
            if (cmd == Enums.GameActionCommand.BuyGoods) Bought.Add((Enums.Goods)value);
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
            Built.Add(new[] { mapper, x, y, constructingOnly ? 1 : 0, mouseState });
            return 1;
        }

        public void SetAppMode(int appMode, int appSubMode) { }

        public void Clear()
        {
            Bought.Clear();
            Sold.Clear();
            Built.Clear();
            StartedMappers.Clear();
        }
    }

    internal static void CheckBenchmarkRegressionsCb01a65a()
    {
        CheckWartimeRing2RushThrottle();
        CheckQuarryOxTetherSameSideAndPlacement();
        CheckSealedRing2CrenelPriorityWindow();
    }

    private static void RequireW27(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Wave 2.7 check failed: " + reason);
    }

    private static int W27Key(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo W27Open(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000
        };
    }

    private static E.LogicDebugInfo W27Wall(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8100
        };
    }

    private static E.LogicDebugInfo W27Crenel(int ownerSeat, int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = ownerSeat - 1,
            logic_layer = 0x8300
        };
    }

    private static void PaintW27Rect(Dictionary<int, E.LogicDebugInfo> tiles, int structId,
        int x0, int y0, int w, int h, int height = 8, int pathConn = 1, byte linkage = 255)
    {
        for (int dx = 0; dx < w; dx++)
            for (int dy = 0; dy < h; dy++)
                tiles[W27Key(x0 + dx, y0 + dy)] = new E.LogicDebugInfo {
                    structure_layer = structId,
                    path_connection_layer = pathConn, path_linkage_layer = linkage,
                    height_layer = height, default_height_layer = height,
                    logic_layer = 0x8000
                };
    }

    private static void PaintW27Gate(Dictionary<int, E.LogicDebugInfo> tiles, Building gate,
        bool ew, bool large, bool openLinks = true, int height = 8)
    {
        int half = large ? 3 : 2;
        int cx = gate.X + half, cy = gate.Y + half;
        int axisBits = ew ? (0x04 | 0x40) : (0x01 | 0x10);
        for (int dx = -half; dx <= half; dx++)
            for (int dy = -half; dy <= half; dy++)
            {
                bool passage = ew ? dy == 0 : dx == 0;
                tiles[W27Key(cx + dx, cy + dy)] = new E.LogicDebugInfo {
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

    private static void StandCompleteRingW27(TeamEnclosure ring, List<Building> buildings,
        Dictionary<int, E.LogicDebugInfo> tiles, ref int nextId, int ownerSeat)
    {
        foreach (var gs in ring.Sites.Where(s => IsStoneGateMapper(s.Mapper)))
        {
            bool large = gs.Mapper == LargeGateNorthSouthMapper || gs.Mapper == LargeGateEastWestMapper;
            int half = large ? 3 : 2;
            var g = new Building {
                Id = nextId++, Owner = ownerSeat,
                Type = large ? 45 : InnerGate,
                X = gs.X - half, Y = gs.Y - half
            };
            buildings.Add(g);
            PaintW27Gate(tiles, g, IsEastWestGateMapper(gs.Mapper), large, true);
        }
        foreach (var ts in ring.Sites.Where(s => CastleTowerMapper(s.Mapper)))
        {
            int span = ts.Mapper == LookoutTowerMapper ? 3 : 6;
            int off = ts.Mapper == LookoutTowerMapper ? 1 : 3;
            var tw = new Building {
                Id = nextId++, Owner = ownerSeat,
                Type = TowerStructureForMapper(ts.Mapper),
                X = ts.X - off, Y = ts.Y - off
            };
            buildings.Add(tw);
            PaintW27Rect(tiles, tw.Id, tw.X, tw.Y, span, span, height: 98, pathConn: 0, linkage: 0);
        }
        foreach (var ws in ring.Sites.Where(s => s.Mapper == WallMapper))
        {
            E.LogicDebugInfo existing;
            if (tiles.TryGetValue(W27Key(ws.X, ws.Y), out existing) && existing.structure_layer != 0)
                continue;
            tiles[W27Key(ws.X, ws.Y)] = W27Wall(ownerSeat);
        }
        foreach (var st in ring.Sites.Where(s => s.Mapper == StairMapper))
        {
            int sdx = Math.Sign(st.EndX - st.X), sdy = Math.Sign(st.EndY - st.Y);
            int len = Math.Max(Math.Abs(st.EndX - st.X), Math.Abs(st.EndY - st.Y));
            for (int step = 0; step <= len; step++)
                tiles[W27Key(st.X + step * sdx, st.Y + step * sdy)] = new E.LogicDebugInfo {
                    path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = 40, default_height_layer = 8, wall_gfx_layer = 2,
                    logic_layer = 0x8000
                };
        }
    }

    private static Captain CreateCaptainW27(int seatId, string lordName, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, TeamEnclosure ring, out Wave27OrderSink sink)
    {
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        var flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        Action<string, object> set = (name, value) => {
            var field = typeof(Captain).GetField(name, flags);
            if (field != null) field.SetValue(cap, value);
        };
        sink = new Wave27OrderSink();
        set("seat", seatId);
        set("frontierName", lordName);
        set("specialty", FrontierLords.Role(lordName));
        set("home", keep);
        set("enemy", enemyKeep);
        set("opponents", new HashSet<int> { enemyKeep.Owner });
        set("alliedLords", new HashSet<int>());
        set("frontierBuilders", new[] { seatId });
        set("playerOrders", new PlayerOrders(seatId, sink));
        set("layerTerrain", read);
        set("castleTerrain", read);
        set("gateTerrain", read);
        set("siegeTerrain", read);
        set("riderTerrain", read);
        set("formationTerrain", read);
        set("mineralTerrain", read);
        set("moatTerrain", read);
        set("resourceTerrain", read);
        set("counts", new Dictionary<int, int>());
        set("frontierRoster", new Dictionary<int, int>());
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
        set("wallRequests", new Dictionary<int, string>());
        set("clearanceSectors", new Dictionary<int, ClearanceSector>());
        set("clearanceParty", new HashSet<uint>());
        set("resourceRoads", new HashSet<int>());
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
        set("frontierMoat", new List<MoatCell>());
        set("observedWorkplaceSlots", new Dictionary<int, int>());
        set("nextWidthTrial", new Dictionary<int, int>());
        set("observedWallCourses", new HashSet<int>());
        set("observedCrenelCourses", new HashSet<int>());
        set("placement", new Random(2701));
        set("mapperAvailable", new Func<int, bool>(m => true));
        set("readScore", new Func<E.multiplayer_stats_export>(() => default(E.multiplayer_stats_export)));
        cap.mapMin = 0;
        cap.mapMax = 800;
        cap.shared = ring;
        cap.ringStage = ring != null ? Math.Max(1, ring.PlanStage) : 0;
        if (ring != null) cap.RefreshCurtain();
        return cap;
    }

    // =========================================================================
    // 1. P0: Wartime Ring 2 Rush Throttle (Open Desert & Border Patrol stone drain)
    // =========================================================================
    private static void CheckWartimeRing2RushThrottle()
    {
        // --- 1A: Pure truth table of Ring2WallThrottledForArmyReadiness ---
        RequireW27(Ring2WallThrottledForArmyReadiness(true, false, 2, false, false, 30, 0, 60, true),
            "1A: Wartime unsealed Ring 2 with ownArmy=30 (<35, Open Desert) must throttle");
        RequireW27(Ring2WallThrottledForArmyReadiness(true, false, 2, false, false, 34, 0, 60, true),
            "1A: Wartime unsealed Ring 2 with ownArmy=34 (<35) must throttle");
        RequireW27(Ring2WallThrottledForArmyReadiness(true, false, 2, false, false, 40, 4, 60, true),
            "1A: Wartime unsealed Ring 2 with activeThreat=4 (>=4) must throttle");
        RequireW27(Ring2WallThrottledForArmyReadiness(true, false, 2, false, false, 50, 0, 29, true),
            "1A: Wartime unsealed Ring 2 with stone=29 (<30) and checkStone=true must throttle");
        RequireW27(!Ring2WallThrottledForArmyReadiness(true, false, 2, false, false, 50, 0, 29, false),
            "1A: Wartime unsealed Ring 2 with army=50, threat=0, checkStone=false (market buy) must allow stone buy");
        RequireW27(!Ring2WallThrottledForArmyReadiness(true, false, 2, false, false, 35, 3, 30, true),
            "1A: Wartime unsealed Ring 2 at exact boundary (ownArmy=35, threat=3, stone=30) must unthrottle");

        // Mandatory exemptions: peacetime Ring 2, sealed Ring 2, observed breach repair, Ring 1, non-Frontier
        RequireW27(!Ring2WallThrottledForArmyReadiness(true, true, 2, false, false, 0, 8, 5, true),
            "1A: Peacetime Ring 2 must NEVER be throttled");
        RequireW27(!Ring2WallThrottledForArmyReadiness(true, false, 2, true, false, 10, 8, 5, true),
            "1A: Already-sealed Ring 2 must NEVER be throttled");
        RequireW27(!Ring2WallThrottledForArmyReadiness(true, false, 2, false, true, 10, 8, 5, true),
            "1A: Observed breach repair must NEVER be throttled");
        RequireW27(!Ring2WallThrottledForArmyReadiness(true, false, 1, false, false, 0, 8, 5, true),
            "1A: Ring 1 sealing must NEVER be throttled");
        RequireW27(!Ring2WallThrottledForArmyReadiness(false, false, 2, false, false, 0, 8, 5, true),
            "1A: Non-Frontier lord must NEVER be throttled");

        // --- 1B: End-to-end CanSurveyOuterRingGrowth & GrowFrontier (Open Desert 0-peace early Ring 1 seal) ---
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W27Key(x, y), out t) ? t : W27Open(); };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 260 };
        var market = new Building { Id = 3, Owner = 1, Type = Market, X = 269, Y = 262 };
        var barracks = new Building { Id = 4, Owner = 1, Type = StoneBarracks, X = 252, Y = 262 };
        var armoury = new Building { Id = 5, Owner = 1, Type = Armoury, X = 252, Y = 270 };
        var stockpile = new Building { Id = 6, Owner = 1, Type = Stockpile, X = 269, Y = 256 };
        var granary = new Building { Id = 7, Owner = 1, Type = Granary, X = 262, Y = 270 };
        var engineers = new Building { Id = 8, Owner = 1, Type = EngineersGuild, X = 252, Y = 254 };
        PaintW27Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        PaintW27Rect(tiles, stockpile.Id, stockpile.X, stockpile.Y, 4, 4);
        PaintW27Rect(tiles, market.Id, market.X, market.Y, 4, 4);
        PaintW27Rect(tiles, barracks.Id, barracks.X, barracks.Y, 5, 5);
        PaintW27Rect(tiles, armoury.Id, armoury.X, armoury.Y, 4, 4);
        PaintW27Rect(tiles, granary.Id, granary.X, granary.Y, 4, 4);
        PaintW27Rect(tiles, engineers.Id, engineers.X, engineers.Y, 4, 4);
        var buildings = new List<Building> { keep, enemy, market, barracks, armoury, stockpile, granary, engineers };
        // Add enough standing settlement buildings (>= 14 total) so GrowFrontier's own.Count >= 14 guard passes.
        for (int bi = 0; bi < 8; bi++)
            buildings.Add(new Building { Id = 50 + bi, Owner = 1, Type = Hovel, X = 295 + (bi % 4) * 5, Y = 240 + (bi / 4) * 5 });

        var r1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemy, buildings, read, 800);
        RequireW27(r1 != null && r1.Ring1Info != null, "1B setup: PlanRing1 must succeed");
        int nextId = 200;
        StandCompleteRingW27(r1, buildings, tiles, ref nextId, 1);
        var own = buildings.Where(b => b.Owner == 1).ToList();

        Wave27OrderSink sink;
        var cap = CreateCaptainW27(1, "The Copper Rider", keep, enemy, read, r1, out sink);
        cap.SetPeaceMinutes(0);
        cap.peaceActive = false;
        cap.enclosed = true;
        cap.ringStage = 1;
        cap.counts[Market] = 1; cap.counts[StoneBarracks] = 1; cap.counts[Armoury] = 1;
        cap.counts[Granary] = 1; cap.counts[Stockpile] = 1; cap.counts[EngineersGuild] = 1;
        cap.counts[Woodcutter] = 4; cap.counts[Orchard] = 3;
        cap.counts[Fletcher] = 2; cap.counts[Tanner] = 1;

        E.PlayStateReturnData hud = default(E.PlayStateReturnData);
        hud.game_time = 27000;
        hud.gold = 900; hud.total_food = 60; hud.resources[GoodStone] = 60;
        hud.trade_buy_costs[GoodStone] = 70;

        // Open Desert rush at tick 27,000: ownArmy = 30 (< 35) -> must HOLD Ring 2 adoption!
        cap.frontierRoster[Crossbowman] = 20;
        cap.frontierRoster[Spearman] = 10;
        cap.threatCount = 0; cap.frontierThreat = 0;
        RequireW27(!cap.CanSurveyOuterRingGrowth(&hud),
            "1B: CanSurveyOuterRingGrowth must hold wartime Ring 2 when ownArmy=30 (<35)");
        cap.nextGrowthSurvey = 0;
        cap.GrowFrontier(27000, &hud, own, buildings);
        RequireW27(cap.ringStage == 1 && cap.shared == r1,
            "1B: GrowFrontier must NOT adopt Ring 2 at ownArmy=30 (<35); got stage=" + cap.ringStage);

        // Active threat >= 4 with ownArmy = 40 -> must HOLD Ring 2 adoption!
        cap.frontierRoster[Crossbowman] = 30;
        cap.threatCount = 4;
        RequireW27(!cap.CanSurveyOuterRingGrowth(&hud),
            "1B: CanSurveyOuterRingGrowth must hold wartime Ring 2 when threatCount=4 (>=4)");
        cap.nextGrowthSurvey = 0;
        cap.GrowFrontier(27600, &hud, own, buildings);
        RequireW27(cap.ringStage == 1 && cap.shared == r1,
            "1B: GrowFrontier must NOT adopt Ring 2 when threatCount=4");

        // Low stone < 30 with ownArmy = 40, threat = 0 -> must HOLD Ring 2 adoption!
        cap.threatCount = 0;
        hud.resources[GoodStone] = 29;
        RequireW27(!cap.CanSurveyOuterRingGrowth(&hud),
            "1B: CanSurveyOuterRingGrowth must hold wartime Ring 2 when stone=29 (<30)");
        cap.nextGrowthSurvey = 0;
        cap.GrowFrontier(28200, &hud, own, buildings);
        RequireW27(cap.ringStage == 1 && cap.shared == r1,
            "1B: GrowFrontier must NOT adopt Ring 2 in wartime when stone=29 (<30)");

        // Peacetime override: even with ownArmy = 0 -> peacetime Ring 2 MUST NOT be throttled!
        cap.peaceActive = true;
        cap.peaceEndClock = 30000; // P1 fortify (not P0 peace boom)
        cap.frontierRoster.Clear();
        hud.resources[GoodStone] = 40;
        RequireW27(cap.CanSurveyOuterRingGrowth(&hud),
            "1B: Peacetime Ring 2 adoption must NEVER be throttled by wartime army/stone gate");

        // Wartime recovery at exact boundary (ownArmy = 35, threat = 3, stone = 30 -> GrowFrontier; stone = 40 -> CanSurveyOuterRingGrowth)!
        cap.peaceActive = false;
        cap.frontierRoster[Crossbowman] = 25;
        cap.frontierRoster[Spearman] = 10; // 35 total
        cap.threatCount = 3;
        cap.frontierThreat = 2;
        hud.resources[GoodStone] = 40;
        RequireW27(cap.CanSurveyOuterRingGrowth(&hud),
            "1B: Wartime Ring 2 survey must pass at ownArmy=35, threat=3, stone=40");
        hud.resources[GoodStone] = 30;
        cap.nextGrowthSurvey = 0;
        cap.GrowFrontier(30000, &hud, own, buildings);
        RequireW27(cap.ringStage == 2 && cap.shared != r1 && cap.shared.PlanStage == 2,
            "1B: GrowFrontier must adopt Ring 2 once ownArmy=35, threat=3, stone=30; got stage=" + cap.ringStage);

        // --- 1C: End-to-end BuildCurtain & TradeFrontierStone on wartime unsealed Ring 2 ---
        var r2 = cap.shared;
        cap.RefreshCurtain();
        cap.enclosed = false;
        cap.threatCount = 0; cap.frontierThreat = 0;

        // Under-garrisoned (ownArmy = 30 < 35, stone = 60): BuildCurtain & TradeFrontierStone MUST throttle!
        cap.frontierRoster[Crossbowman] = 20;
        cap.frontierRoster[Spearman] = 10;
        hud.resources[GoodStone] = 60;
        sink.Clear();
        cap.nextCurtainBuild = 0;
        bool builtLowArmy = cap.BuildCurtain(32000, &hud, own, buildings, false);
        RequireW27(!builtLowArmy && sink.Built.Count == 0 && sink.StartedMappers.Count == 0,
            "1C: Wartime unsealed Ring 2 BuildCurtain must hold wall burn at ownArmy=30 (<35)");
        cap.firstRegularHireObserved = true;
        hud.resources[GoodStone] = 15;
        hud.gold = 900;
        cap.nextStoneTrade = 0;
        sink.Clear();
        bool boughtLowArmy = cap.TradeFrontierStone(32000, &hud);
        RequireW27(!boughtLowArmy && sink.Bought.Count == 0,
            "1C: TradeFrontierStone must NOT buy stone for throttled wartime unsealed Ring 2 at ownArmy=30");

        // Threat >= 4 with ownArmy = 40, stone = 60: BuildCurtain & TradeFrontierStone MUST throttle!
        cap.frontierRoster[Crossbowman] = 30;
        cap.frontierThreat = 4;
        hud.resources[GoodStone] = 60;
        sink.Clear();
        cap.nextCurtainBuild = 0;
        bool builtHighThreat = cap.BuildCurtain(32400, &hud, own, buildings, false);
        RequireW27(!builtHighThreat && sink.Built.Count == 0 && sink.StartedMappers.Count == 0,
            "1C: Wartime unsealed Ring 2 BuildCurtain must hold wall burn at frontierThreat=4 (>=4)");
        hud.resources[GoodStone] = 15;
        cap.nextStoneTrade = 0;
        sink.Clear();
        bool boughtHighThreat = cap.TradeFrontierStone(32400, &hud);
        RequireW27(!boughtHighThreat && sink.Bought.Count == 0,
            "1C: TradeFrontierStone must NOT buy stone for throttled wartime unsealed Ring 2 at threat=4");

        // Stone < 30 with ownArmy = 40, threat = 0: BuildCurtain MUST preserve 30-stone reserve!
        cap.frontierThreat = 0;
        hud.resources[GoodStone] = 25;
        sink.Clear();
        cap.nextCurtainBuild = 0;
        bool builtLowStone = cap.BuildCurtain(32800, &hud, own, buildings, false);
        RequireW27(!builtLowStone && sink.Built.Count == 0 && sink.StartedMappers.Count == 0,
            "1C: Wartime unsealed Ring 2 BuildCurtain must hold stone burn at stone=25 (<30)");

        // Stable wartime Ring 2 (ownArmy = 40, threat = 0, stone = 60): BuildCurtain MUST proceed!
        hud.resources[GoodStone] = 60;
        sink.Clear();
        cap.nextCurtainBuild = 0;
        bool builtReady = cap.BuildCurtain(33200, &hud, own, buildings, false);
        RequireW27(builtReady && (sink.Built.Count > 0 || sink.StartedMappers.Count > 0),
            "1C: Wartime unsealed Ring 2 BuildCurtain must proceed when ownArmy=40, threat=0, stone=60");
        cap.drawing = null;

        // Observed Ring 1 breach repair while Ring 2 is unsealed AND throttled (ownArmy = 15, stone = 10): MUST repair immediately!
        cap.frontierRoster[Crossbowman] = 15;
        cap.frontierRoster[Spearman] = 0;
        hud.resources[GoodStone] = 10;
        var breachR1Wall = r1.Sites.First(s => s.Mapper == WallMapper && !s.TowerAccess &&
            tiles.ContainsKey(W27Key(s.X, s.Y)) && StandingWall(tiles[W27Key(s.X, s.Y)]));
        cap.layerObservedSites.Add(WallMapper + ":" + breachR1Wall.X + ":" + breachR1Wall.Y);
        tiles[W27Key(breachR1Wall.X, breachR1Wall.Y)] = W27Open();
        cap.nextCurtainBuild = 0;
        sink.Clear();
        bool repairedR1 = cap.BuildCurtain(33600, &hud, own, buildings, false);
        RequireW27(repairedR1 && cap.drawing != null && cap.drawing.X == breachR1Wall.X && cap.drawing.Y == breachR1Wall.Y,
            "1C: Observed Ring 1 breach repair must NEVER be throttled by wartime Ring 2 throttle");
        cap.drawing = null;
        tiles[W27Key(breachR1Wall.X, breachR1Wall.Y)] = W27Wall(1);

        // Already-sealed Ring 2 breach repair (ownArmy = 15, stone = 10): MUST repair immediately!
        StandCompleteRingW27(r2, buildings, tiles, ref nextId, 1);
        own = buildings.Where(b => b.Owner == 1).ToList();
        cap.FinalizePerimeterEnclosure(34000, buildings, &hud);
        RequireW27(cap.enclosed, "1C setup: Ring 2 must finalize as enclosed once completely standing");
        var breachR2Wall = r2.Sites.First(s => s.Mapper == WallMapper && !s.TowerAccess &&
            tiles.ContainsKey(W27Key(s.X, s.Y)) && StandingWall(tiles[W27Key(s.X, s.Y)]));
        cap.layerObservedSites.Add(WallMapper + ":" + breachR2Wall.X + ":" + breachR2Wall.Y);
        tiles[W27Key(breachR2Wall.X, breachR2Wall.Y)] = W27Open();
        cap.nextCurtainBuild = 0;
        sink.Clear();
        bool repairedR2 = cap.BuildCurtain(34400, &hud, own, buildings, false);
        RequireW27(repairedR2 && cap.drawing != null && cap.drawing.X == breachR2Wall.X && cap.drawing.Y == breachR2Wall.Y,
            "1C: Already-sealed Ring 2 breach repair must NEVER be throttled even when ownArmy=15, stone=10");
        cap.drawing = null;

        // Ring 1 sealing in wartime with ownArmy = 0: NEVER throttled!
        var r1FreshTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> r1FreshRead = (x, y) => { E.LogicDebugInfo t; return r1FreshTiles.TryGetValue(W27Key(x, y), out t) ? t : W27Open(); };
        PaintW27Rect(r1FreshTiles, keep.Id, keep.X, keep.Y, 8, 8);
        var r1FreshBld = new List<Building> { keep, enemy, market, barracks, armoury, stockpile };
        var r1Fresh = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemy, r1FreshBld, r1FreshRead, 800);
        Wave27OrderSink r1Sink;
        var r1Cap = CreateCaptainW27(1, "The Copper Rider", keep, enemy, r1FreshRead, r1Fresh, out r1Sink);
        r1Cap.peaceActive = false;
        r1Cap.ringStage = 1;
        r1Cap.counts[Market] = 1; r1Cap.counts[StoneBarracks] = 1;
        hud.resources[GoodStone] = 60;
        r1Cap.nextCurtainBuild = 0;
        bool builtR1 = r1Cap.BuildCurtain(1200, &hud, r1FreshBld.Where(b => b.Owner == 1).ToList(), r1FreshBld, false);
        RequireW27(builtR1 && (r1Sink.Built.Count > 0 || r1Sink.StartedMappers.Count > 0),
            "1C: Ring 1 sealing must NEVER be throttled in wartime even with ownArmy=0");
    }

    // =========================================================================
    // 2. P0: Quarry + OxTether Same-Side Ring 2 Co-Enclosure & Inner-Side Placement
    // =========================================================================
    private static void CheckQuarryOxTetherSameSideAndPlacement()
    {
        // --- 2A: Border Patrol geometry (3 quarries x=237..243 + 5 outer ox tethers x=223..226) ---
        {
            var tiles = new Dictionary<int, E.LogicDebugInfo>();
            Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W27Key(x, y), out t) ? t : W27Open(); };
            var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 265, Y = 360 };
            var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 60, Y = 360 };
            var stockpile = new Building { Id = 10, Owner = 1, Type = Stockpile, X = 258, Y = 362 };
            PaintW27Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8);
            PaintW27Rect(tiles, stockpile.Id, stockpile.X, stockpile.Y, 4, 4);

            var buildings = new List<Building> { keep, enemy, stockpile };
            var r1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemy, buildings, read, 800);
            RequireW27(r1 != null && r1.Ring1Info != null, "2A setup: PlanRing1 must succeed");

            // Add Border Patrol quarry cluster (x=237..243) and 5 outer ox tethers (x=223..226) on the west flank.
            var quarries = new[] {
                new Building { Id = 30, Owner = 1, Type = Quarry, X = 237, Y = 352 },
                new Building { Id = 31, Owner = 1, Type = Quarry, X = 240, Y = 360 },
                new Building { Id = 32, Owner = 1, Type = Quarry, X = 243, Y = 368 }
            };
            var tethers = new[] {
                new Building { Id = 40, Owner = 1, Type = OxTether, X = 223, Y = 353 },
                new Building { Id = 41, Owner = 1, Type = OxTether, X = 224, Y = 357 },
                new Building { Id = 42, Owner = 1, Type = OxTether, X = 225, Y = 361 },
                new Building { Id = 43, Owner = 1, Type = OxTether, X = 226, Y = 365 },
                new Building { Id = 44, Owner = 1, Type = OxTether, X = 224, Y = 369 }
            };
            foreach (var q in quarries)
            {
                buildings.Add(q);
                PaintW27Rect(tiles, q.Id, q.X, q.Y, StoneHaulSurvey.QuarrySize, StoneHaulSurvey.QuarrySize, pathConn: 0, linkage: 0);
            }
            foreach (var t in tethers)
            {
                buildings.Add(t);
                PaintW27Rect(tiles, t.Id, t.X, t.Y, StoneHaulSurvey.TetherSize, StoneHaulSurvey.TetherSize, pathConn: 0, linkage: 0);
            }

            var r2 = TeamEnclosure.PlanRing2(new List<Building> { keep }, enemy, buildings, read, r1, new CastlePlanScratch(), 800);
            RequireW27(r2 != null && r2.Ring2Info != null, "2A: PlanRing2 must succeed on Border Patrol quarry+tether layout");

            bool firstSide = r2.ContainsInterior(quarries[0].X + 3, quarries[0].Y + 3, 0);
            foreach (var q in quarries)
            {
                bool side = r2.ContainsInterior(q.X + 3, q.Y + 3, 0);
                RequireW27(side == firstSide,
                    "2A: Quarry at (" + q.X + "," + q.Y + ") split from sibling quarries across Ring 2 (side=" + side + " vs " + firstSide + ")");
            }
            foreach (var t in tethers)
            {
                bool side = r2.ContainsInterior(t.X + 1, t.Y + 1, 0);
                RequireW27(side == firstSide,
                    "2A: OxTether at (" + t.X + "," + t.Y + ") MUST be on the SAME side of Ring 2 as its quarries (tether=" + side + ", quarry=" + firstSide + ")");
            }
            RequireW27(firstSide,
                "2A: Border Patrol quarries (x=237..243) and outer tethers (x=223..226) should be co-enclosed inside Ring 2");
            var slicingWalls = r2.Sites.Where(s => s.Mapper == WallMapper && !s.TowerAccess &&
                s.X >= 228 && s.X <= 236 && s.Y >= 354 && s.Y <= 369).ToList();
            RequireW27(slicingWalls.Count == 0,
                "2A: Ring 2 MUST NOT slice a wall between quarries (x=237..243) and ox tethers (x=223..226); found " +
                slicingWalls.Count + ": " + String.Join(", ", slicingWalls.Select(w => w.X + "," + w.Y)));
            // Topological BFS check: every ox tether must reach every quarry directly WITHOUT crossing ANY Ring 2 wall/gate!
            var r2WallKeys = new HashSet<int>(r2.Sites.Where(s => s.Mapper == WallMapper || IsStoneGateMapper(s.Mapper)).Select(s => W27Key(s.X, s.Y)));
            var bfsVisited = new HashSet<int>();
            var bfsQueue = new Queue<int>();
            int seedX = quarries[0].X - 1, seedY = quarries[0].Y + 2;
            bfsVisited.Add(W27Key(seedX, seedY));
            bfsQueue.Enqueue(W27Key(seedX, seedY));
            while (bfsQueue.Count > 0)
            {
                int cur = bfsQueue.Dequeue();
                int cx = cur / GameWorld.NativeWidth, cy = cur % GameWorld.NativeWidth;
                int[] bdxs = { -1, 1, 0, 0 }, bdys = { 0, 0, -1, 1 };
                for (int d = 0; d < 4; d++)
                {
                    int nx = cx + bdxs[d], ny = cy + bdys[d];
                    if (nx < 215 || nx > 280 || ny < 340 || ny > 385) continue;
                    int nk = W27Key(nx, ny);
                    if (r2WallKeys.Contains(nk) || bfsVisited.Contains(nk)) continue;
                    E.LogicDebugInfo nt;
                    if (tiles.TryGetValue(nk, out nt) && nt.path_connection_layer <= 0) continue;
                    bfsVisited.Add(nk);
                    bfsQueue.Enqueue(nk);
                }
            }
            foreach (var t in tethers)
            {
                bool adjacentReachable = false;
                for (int dx = -1; dx <= 2; dx++)
                    for (int dy = -1; dy <= 2; dy++)
                        if (bfsVisited.Contains(W27Key(t.X + dx, t.Y + dy))) adjacentReachable = true;
                RequireW27(adjacentReachable,
                    "2A: OxTether (" + t.X + "," + t.Y + ") must have a direct wall-free haul path to quarries without crossing Ring 2");
            }
            Console.WriteLine("2A Border Patrol PlanRing2 co-enclosure: all 3 quarries + 5 tethers inside=" + firstSide + ", slicingWalls=" + slicingWalls.Count + ", wallFreeBfs=OK, r2Walls=" + r2.Ring2Info.BuiltWallTiles);
        }

        // --- 2B: Unfeasible distant/Voronoi-border cluster co-excluded cleanly (NOT split!) ---
        {
            var tiles = new Dictionary<int, E.LogicDebugInfo>();
            Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W27Key(x, y), out t) ? t : W27Open(); };
            var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 265, Y = 360 };
            // Closer enemy keep to the west pushes Voronoi midpoint to ~x=218 so x=212 tethers cannot be enclosed.
            var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 171, Y = 360 };
            var stockpile = new Building { Id = 10, Owner = 1, Type = Stockpile, X = 274, Y = 362 };
            PaintW27Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8);
            PaintW27Rect(tiles, stockpile.Id, stockpile.X, stockpile.Y, 4, 4);

            var buildings = new List<Building> { keep, enemy, stockpile };
            var r1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemy, buildings, read, 800);
            RequireW27(r1 != null && r1.Ring1Info != null, "2B setup: PlanRing1 must succeed");

            var borderQuarry = new Building { Id = 30, Owner = 1, Type = Quarry, X = 224, Y = 358 };
            var farTether1 = new Building { Id = 40, Owner = 1, Type = OxTether, X = 211, Y = 358 };
            var farTether2 = new Building { Id = 41, Owner = 1, Type = OxTether, X = 212, Y = 362 };
            buildings.AddRange(new[] { borderQuarry, farTether1, farTether2 });
            PaintW27Rect(tiles, borderQuarry.Id, borderQuarry.X, borderQuarry.Y, 6, 6, pathConn: 0, linkage: 0);
            PaintW27Rect(tiles, farTether1.Id, farTether1.X, farTether1.Y, 2, 2, pathConn: 0, linkage: 0);
            PaintW27Rect(tiles, farTether2.Id, farTether2.X, farTether2.Y, 2, 2, pathConn: 0, linkage: 0);

            var r2 = TeamEnclosure.PlanRing2(new List<Building> { keep }, enemy, buildings, read, r1, new CastlePlanScratch(), 800);
            RequireW27(r2 != null && r2.Ring2Info != null, "2B: PlanRing2 must succeed even when borderline quarry cluster must be co-excluded");
            bool qIn = r2.ContainsInterior(borderQuarry.X + 3, borderQuarry.Y + 3, 0);
            bool t1In = r2.ContainsInterior(farTether1.X + 1, farTether1.Y + 1, 0);
            bool t2In = r2.ContainsInterior(farTether2.X + 1, farTether2.Y + 1, 0);
            RequireW27(qIn == t1In && qIn == t2In && !qIn,
                "2B: Unenclosable Voronoi-border quarry+tether cluster must stay cleanly co-excluded outside Ring 2 (q=" + qIn + ", t1=" + t1In + ", t2=" + t2In + ")");
        }

        // --- 2C: SelectOxTetherSite prefers stockpile / inner-keep side & same side of Ring 2 ---
        {
            var tiles = new Dictionary<int, E.LogicDebugInfo>();
            var plain = W27Open(height: 16);
            var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 265, Y = 360 };
            var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 60, Y = 360 };
            var stockpile = new Building { Id = 10, Owner = 1, Type = Stockpile, X = 258, Y = 362 };
            var quarry = new Building { Id = 30, Owner = 1, Type = Quarry, X = 237, Y = 360 };
            PaintW27Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8, height: 16);
            PaintW27Rect(tiles, stockpile.Id, stockpile.X, stockpile.Y, 4, 4, height: 16);
            PaintW27Rect(tiles, quarry.Id, quarry.X, quarry.Y, 6, 6, height: 16, pathConn: 0, linkage: 0);

            Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W27Key(x, y), out t) ? t : plain; };
            Wave27OrderSink sink;
            var cap = CreateCaptainW27(1, "The Copper Rider", keep, enemy, read, null, out sink);
            var own = new List<Building> { keep, stockpile, quarry };
            var reserved = new HashSet<int>();
            Func<StoneHaulSurvey> makeSurvey = () => new StoneHaulSurvey(read,
                (px, py) => reserved.Contains(W27Key(px, py)),
                new[] { stockpile }, new List<Building>());

            // Open ground on BOTH east (stockpile/keep side, x > 242) and west (outer side, x < 237):
            // Must choose the EAST / stockpile side (never the old west-first outer far side!).
            int tx, ty;
            RequireW27(cap.SelectOxTetherSite(own, makeSurvey(),
                (px, py) => cap.FrontierMineralReserved(OxTether, px, py),
                (px, py) => reserved.Contains(W27Key(px, py)),
                null, q => 3, out tx, out ty),
                "2C-i: SelectOxTetherSite must find a clear site around quarry");
            int qcx = quarry.X + StoneHaulSurvey.QuarrySize / 2;
            RequireW27(tx > qcx,
                "2C-i: SelectOxTetherSite must prefer stockpile/inner-keep EAST side (x>" + qcx + "), got (" + tx + "," + ty + ")");

            // Now attach an active Ring 2 that encloses x>=245 (quarry at x=237..242 is OUTSIDE Ring 2),
            // and reserve the 2-tile strip x=243..245 along the wall so east candidates lie INSIDE Ring 2
            // while west/north/south candidates remain OUTSIDE Ring 2 on the same side as the quarry!
            var r2KeepOnly = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemy, new List<Building> { keep, enemy, stockpile }, read, 800);
            RequireW27(r2KeepOnly != null, "2C-ii setup: Ring around keep must succeed");
            // Shift a fresh Ring 2 around keep (keep at 265,360 -> west edge around ~245-248, quarry at 228..233 outside!)
            var outerQuarry = new Building { Id = 31, Owner = 1, Type = Quarry, X = 228, Y = 360 };
            var tiles2 = new Dictionary<int, E.LogicDebugInfo>(tiles);
            PaintW27Rect(tiles2, outerQuarry.Id, outerQuarry.X, outerQuarry.Y, 6, 6, height: 16, pathConn: 0, linkage: 0);
            Func<int, int, E.LogicDebugInfo> read2 = (x, y) => { E.LogicDebugInfo t; return tiles2.TryGetValue(W27Key(x, y), out t) ? t : plain; };
            var r2Box = TeamEnclosure.PlanRing2(new List<Building> { keep }, enemy, new List<Building> { keep, enemy, stockpile }, read2, r2KeepOnly, new CastlePlanScratch(), 800);
            RequireW27(r2Box != null, "2C-ii setup: PlanRing2 without outerQuarry must succeed");
            bool outerQIn = r2Box.ContainsInterior(outerQuarry.X + 3, outerQuarry.Y + 3, 0);
            if (!outerQIn)
            {
                cap.mineralTerrain = read2;
                cap.shared = r2Box;
                cap.ringStage = 2;
                var own2 = new List<Building> { keep, stockpile, outerQuarry };
                // Block any outside tiles directly east of outerQuarry so the ONLY east tiles are inside r2Box,
                // verifying RingSideTier beats HubSideTier and keeps the tether on the SAME (outside) side!
                var res2 = new HashSet<int>();
                for (int rx = outerQuarry.X + 6; rx <= outerQuarry.X + 18; rx++)
                    for (int ry = outerQuarry.Y - 12; ry <= outerQuarry.Y + 18; ry++)
                        if (!r2Box.ContainsInterior(rx, ry, 0))
                            res2.Add(W27Key(rx, ry));
                var survey2 = new StoneHaulSurvey(read2, (px, py) => res2.Contains(W27Key(px, py)),
                    new[] { stockpile }, new List<Building>());
                int tx2, ty2;
                RequireW27(cap.SelectOxTetherSite(own2, survey2,
                    (px, py) => cap.FrontierMineralReserved(OxTether, px, py),
                    (px, py) => res2.Contains(W27Key(px, py)),
                    null, q => 3, out tx2, out ty2),
                    "2C-ii: SelectOxTetherSite must find a same-side tether site");
                RequireW27(r2Box.ContainsInterior(tx2, ty2, 0) == outerQIn,
                    "2C-ii: SelectOxTetherSite must keep new tether on SAME side of Ring 2 as quarry (tetherIn=" +
                    r2Box.ContainsInterior(tx2, ty2, 0) + ", quarryIn=" + outerQIn + ", site=" + tx2 + "," + ty2 + ")");
            }

            // Fallback negative control: when east/stockpile side is completely blocked, SelectOxTetherSite falls back cleanly.
            cap.shared = null;
            cap.ringStage = 0;
            cap.mineralTerrain = read;
            reserved.Clear();
            for (int rx = qcx; rx <= quarry.X + 20; rx++)
                for (int ry = quarry.Y - 18; ry <= quarry.Y + 20; ry++)
                    reserved.Add(W27Key(rx, ry));
            int fbx, fby;
            RequireW27(cap.SelectOxTetherSite(own, makeSurvey(),
                (px, py) => cap.FrontierMineralReserved(OxTether, px, py),
                (px, py) => reserved.Contains(W27Key(px, py)),
                null, q => 3, out fbx, out fby) && fbx < qcx,
                "2C-iii: SelectOxTetherSite must cleanly fall back to outer side when stockpile side is obstructed");
        }
    }

    // =========================================================================
    // 3. P1: Sealed Ring 2 CRENAL=26 Priority Window Ahead of Ring 3 Stone Spend
    // =========================================================================
    private static void CheckSealedRing2CrenelPriorityWindow()
    {
        // --- 3A: Pure truth table of SealedRing2CrenelWindowActive ---
        RequireW27(SealedRing2CrenelWindowActive(true, false, true, true, 0, 25, 3, 10),
            "3A: Sealed Ring 2 with standing=0, stone=25, threat=3, food=10 must activate CRENAL=26 window");
        RequireW27(SealedRing2CrenelWindowActive(true, false, true, true, 11, 25, 0, 50),
            "3A: Sealed Ring 2 with standing=11 (<12) must remain active");
        RequireW27(!SealedRing2CrenelWindowActive(true, false, true, true, 12, 60, 0, 50),
            "3A: Sealed Ring 2 with standing=12 (>=12) must finish window and yield to Ring 3");
        RequireW27(!SealedRing2CrenelWindowActive(true, false, true, true, 0, 24, 0, 50),
            "3A: stone=24 (<25) must NOT trigger CRENAL=26 window");
        RequireW27(!SealedRing2CrenelWindowActive(true, false, true, true, 0, 60, 4, 50),
            "3A: threat=4 (>=4) must NOT trigger CRENAL=26 window");
        RequireW27(!SealedRing2CrenelWindowActive(true, true, true, true, 0, 60, 0, 50),
            "3A: peaceBoom=true must NOT trigger CRENAL=26 window");
        RequireW27(!SealedRing2CrenelWindowActive(true, false, false, true, 0, 60, 0, 50),
            "3A: unsealed Ring 2 must NOT trigger CRENAL=26 window");
        RequireW27(!SealedRing2CrenelWindowActive(true, false, true, false, 0, 60, 0, 50),
            "3A: Ring 2 without planned belt must NOT trigger CRENAL=26 window");
        RequireW27(!SealedRing2CrenelWindowActive(true, false, true, true, 0, 60, 0, 9),
            "3A: food=9 (<10) must NOT trigger CRENAL=26 window");

        // --- 3B: End-to-end Crater Lake transition: sealed Ring 2 -> Ring 3 adopted immediately ---
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read = (x, y) => { E.LogicDebugInfo t; return tiles.TryGetValue(W27Key(x, y), out t) ? t : W27Open(); };
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 260, Y = 260 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 260 };
        var market = new Building { Id = 3, Owner = 1, Type = Market, X = 268, Y = 262 };
        var barracks = new Building { Id = 4, Owner = 1, Type = StoneBarracks, X = 250, Y = 262 };
        var armoury = new Building { Id = 5, Owner = 1, Type = Armoury, X = 250, Y = 274 };
        var stockpile = new Building { Id = 6, Owner = 1, Type = Stockpile, X = 268, Y = 256 };
        PaintW27Rect(tiles, keep.Id, keep.X, keep.Y, 8, 8);
        PaintW27Rect(tiles, stockpile.Id, stockpile.X, stockpile.Y, 4, 4);
        var buildings = new List<Building> { keep, enemy, market, barracks, armoury, stockpile };

        var scratch = new CastlePlanScratch();
        var r1 = TeamEnclosure.PlanRing1(new List<Building> { keep }, enemy, buildings, read, 800);
        RequireW27(r1 != null && r1.Ring1Info != null, "3B setup: PlanRing1 must succeed");
        var r2 = TeamEnclosure.PlanRing2(new List<Building> { keep }, enemy, buildings, read, r1, scratch, 800);
        RequireW27(r2 != null && r2.HasPlannedWallBelt && r2.BeltInfo != null && r2.BeltInfo.CrenelSites.Count >= 12,
            "3B setup: PlanRing2 must produce a planned wall belt with >= 12 crenel sites");
        var r3 = TeamEnclosure.PlanRing3(new List<Building> { keep }, enemy, buildings, read, r1, r2, scratch, 800);
        RequireW27(r3 != null && r3.PlanStage == 3, "3B setup: PlanRing3 must succeed");

        int nextId = 300;
        StandCompleteRingW27(r1, buildings, tiles, ref nextId, 1);
        StandCompleteRingW27(r2, buildings, tiles, ref nextId, 1);
        var own = buildings.Where(b => b.Owner == 1).ToList();

        // Collect Ring 2 belt tile keys and Ring 3 site keys to distinguish Ring 2 crenel work from Ring 3 masonry!
        var r2BeltKeys = new HashSet<int>(r2.BeltInfo.MasonryTiles);
        var r3SiteKeys = new HashSet<int>(r3.Sites.Select(s => W27Key(s.X, s.Y)));

        Wave27OrderSink sink;
        var cap = CreateCaptainW27(1, "The Copper Rider", keep, enemy, read, r3, out sink);
        cap.previousPerimeters.Add(r1);
        cap.previousPerimeters.Add(r2);
        cap.shared = r3;
        cap.ringStage = 3;
        cap.peaceActive = false;
        cap.counts[Market] = 1; cap.counts[StoneBarracks] = 1; cap.counts[Armoury] = 1;
        cap.frontierRoster[Crossbowman] = 50; // Ring 3 is UNTHROTTLED (>= 45)!
        cap.RefreshCurtain();

        E.PlayStateReturnData hud = default(E.PlayStateReturnData);
        hud.gold = 900; hud.total_food = 60; hud.resources[GoodStone] = 60; // >= 40 Ring 3 AND >= 25 Ring 2 crenel window!

        int crenelsPlaced = 0;
        int ring3OrdersBefore12Crenels = 0;
        int ring3OrdersAfter12Crenels = 0;
        for (int step = 0; step < 120; step++)
        {
            int tick = 78200 + step * 10;
            hud.game_time = tick;
            sink.Clear();
            cap.nextCurtainBuild = 0;
            bool acted = cap.BuildCurtain(tick, &hud, own, buildings, false);
            if (!acted) break;

            if (cap.drawing != null)
            {
                int m = cap.drawing.Mapper;
                int x = cap.drawing.X, y = cap.drawing.Y;
                int k = W27Key(x, y);
                bool onR2Belt = r2BeltKeys.Contains(k);
                bool onR3 = r3SiteKeys.Contains(k) && !onR2Belt;
                if (crenelsPlaced < 12 && onR3) ring3OrdersBefore12Crenels++;
                if (crenelsPlaced >= 12 && onR3) ring3OrdersAfter12Crenels++;

                if (m == CrenelMapper)
                {
                    RequireW27(r2.WallBeltRoleAt(x, y) == CastlePlanScratch.RoleCrenel,
                        "3B: Placed CRENAL=26 at (" + x + "," + y + ") must be on Ring 2 RoleCrenel");
                    tiles[k] = W27Crenel(1);
                    crenelsPlaced++;
                }
                else if (m == WallMapper)
                {
                    tiles[k] = W27Wall(1);
                }
                cap.drawing = null;
            }
            else if (sink.Built.Count > 0)
            {
                // PlaceMapTool (e.g. Ring 3 gate or tower)
                int m = sink.Built[0][0], x = sink.Built[0][1], y = sink.Built[0][2];
                bool onR3 = r3SiteKeys.Contains(W27Key(x, y));
                if (crenelsPlaced < 12 && onR3) ring3OrdersBefore12Crenels++;
                if (crenelsPlaced >= 12 && onR3) ring3OrdersAfter12Crenels++;
                if (crenelsPlaced >= 12 && onR3) break;
            }
            if (ring3OrdersAfter12Crenels > 0) break;
        }
        Console.WriteLine("3B Sealed Ring 2 CRENAL=26 window before Ring 3: crenelsPlaced=" + crenelsPlaced +
            ", r3Before12=" + ring3OrdersBefore12Crenels + ", r3After12=" + ring3OrdersAfter12Crenels);
        RequireW27(crenelsPlaced >= 12,
            "3B: Sealed Ring 2 must place 12 enemy-facing CRENAL=26 battlements before Ring 3 consumes stone (got " + crenelsPlaced + ")");
        RequireW27(ring3OrdersBefore12Crenels == 0,
            "3B: ZERO Ring 3 masonry/gate/tower orders may fire before 12 Ring 2 CRENAL=26 tiles stand (got " + ring3OrdersBefore12Crenels + ")");
        RequireW27(ring3OrdersAfter12Crenels >= 1,
            "3B: Once 12 Ring 2 CRENAL=26 tiles stand, BuildCurtain must immediately proceed to Ring 3");

        // --- 3C: Sealed tier == 2 (before Ring 3 adoption) also mounts CRENAL=26 ---
        var tiles2 = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> read2 = (x, y) => { E.LogicDebugInfo t; return tiles2.TryGetValue(W27Key(x, y), out t) ? t : W27Open(); };
        PaintW27Rect(tiles2, keep.Id, keep.X, keep.Y, 8, 8);
        PaintW27Rect(tiles2, stockpile.Id, stockpile.X, stockpile.Y, 4, 4);
        var bld2 = new List<Building> { keep, enemy, market, barracks, armoury, stockpile };
        int nid2 = 600;
        StandCompleteRingW27(r1, bld2, tiles2, ref nid2, 1);
        StandCompleteRingW27(r2, bld2, tiles2, ref nid2, 1);
        var own2 = bld2.Where(b => b.Owner == 1).ToList();
        Wave27OrderSink sink2;
        var cap2 = CreateCaptainW27(1, "The Copper Rider", keep, enemy, read2, r2, out sink2);
        cap2.previousPerimeters.Add(r1);
        cap2.shared = r2;
        cap2.ringStage = 2;
        cap2.peaceActive = false;
        cap2.counts[Market] = 1; cap2.counts[StoneBarracks] = 1; cap2.counts[Armoury] = 1;
        cap2.RefreshCurtain();
        cap2.FinalizePerimeterEnclosure(75600, bld2, &hud);
        RequireW27(cap2.enclosed, "3C setup: Ring 2 must finalize as enclosed");

        hud.resources[GoodStone] = 30; // >= 25
        int tier2Crenels = 0;
        for (int step = 0; step < 20 && tier2Crenels < 2; step++)
        {
            int tick = 75700 + step * 10;
            hud.game_time = tick;
            cap2.nextCurtainBuild = 0;
            if (!cap2.BuildCurtain(tick, &hud, own2, bld2, false) || cap2.drawing == null) break;
            if (cap2.drawing.Mapper == CrenelMapper)
            {
                tiles2[W27Key(cap2.drawing.X, cap2.drawing.Y)] = W27Crenel(1);
                tier2Crenels++;
            }
            else if (cap2.drawing.Mapper == WallMapper)
            {
                tiles2[W27Key(cap2.drawing.X, cap2.drawing.Y)] = W27Wall(1);
            }
            cap2.drawing = null;
        }
        RequireW27(tier2Crenels >= 2,
            "3C: Sealed tier==2 Ring 2 must actively place CRENAL=26 battlements at stone=30 (got " + tier2Crenels + ")");

        // --- 3D: Priority & negative controls (breach repair beats CRENAL window; stone<25 or threat>=4 yields) ---
        // Negative control 1: stone = 24 (< 25) yields cleanly (does not start Ring 2 C2/C3/CRENAL)
        cap2.shared = r3;
        cap2.previousPerimeters.Add(r2);
        cap2.ringStage = 3;
        cap2.RefreshCurtain();
        hud.resources[GoodStone] = 24;
        cap2.threatCount = 0; cap2.frontierThreat = 0;
        RequireW27(!cap2.TryPlaceSealedRing2PriorityCrenel(76500, &hud, own2, bld2, new List<Soldier>(), read2),
            "3D: stone=24 (<25) must NOT fire sealed Ring 2 CRENAL=26 window");

        // Negative control 2: threat = 4 (>= 4) yields cleanly
        hud.resources[GoodStone] = 60;
        cap2.threatCount = 4;
        RequireW27(!cap2.TryPlaceSealedRing2PriorityCrenel(76600, &hud, own2, bld2, new List<Soldier>(), read2),
            "3D: threat=4 (>=4) must NOT fire sealed Ring 2 CRENAL=26 window");

        // Priority control: observed Ring 1 breach repair takes strict priority over Ring 2 CRENAL=26 window!
        cap2.threatCount = 0;
        hud.resources[GoodStone] = 60;
        var breachR1 = r1.Sites.First(s => s.Mapper == WallMapper && !s.TowerAccess &&
            tiles2.ContainsKey(W27Key(s.X, s.Y)) && StandingWall(tiles2[W27Key(s.X, s.Y)]));
        cap2.layerObservedSites.Add(WallMapper + ":" + breachR1.X + ":" + breachR1.Y);
        tiles2[W27Key(breachR1.X, breachR1.Y)] = W27Open();
        cap2.nextCurtainBuild = 0;
        bool repairedFirst = cap2.BuildCurtain(76700, &hud, own2, bld2, false);
        RequireW27(repairedFirst && cap2.drawing != null && cap2.drawing.Mapper == WallMapper &&
            cap2.drawing.X == breachR1.X && cap2.drawing.Y == breachR1.Y,
            "3D: Observed Ring 1 breach repair MUST take strict priority ahead of Ring 2 CRENAL=26 window");
        cap2.drawing = null;
    }
}
