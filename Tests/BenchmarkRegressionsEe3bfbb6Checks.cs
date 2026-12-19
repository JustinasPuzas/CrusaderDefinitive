using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class BenchmarkRegressionsEe3bfbb6Checks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: ee3bfbb6 regressions — wood=21 TimberSupplyServed + enclosed finalization, choppable wild trees, close-before-far orchards + >220 rejection, desert woodcutter/farm cash cap, sloped 6x6 Quarry + flattest-first ranking, and 12+ cursor StoneBarracks fallback.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckBenchmarkRegressionsEe3bfbb6();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class RegOrderSink : INativeOrderSink
    {
        internal readonly List<Tuple<Enums.eMappers, int, int>> PlacedMapTools = new List<Tuple<Enums.eMappers, int, int>>();
        internal readonly List<Enums.Goods> Bought = new List<Enums.Goods>();
        public int GameAction(int action, int structureId, int value, int value2)
        {
            if (action == (int)Enums.GameActionCommand.BuyGoods) Bought.Add((Enums.Goods)value);
            return 1;
        }
        public int StartMapAction(int mapper) { return 1; }
        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState)
        {
            PlacedMapTools.Add(Tuple.Create((Enums.eMappers)mapper, x, y));
            return 1;
        }
        public void SetAppMode(int appMode, int appSubMode) { }
    }

    internal static void CheckBenchmarkRegressionsEe3bfbb6()
    {
        CheckTimberSupplyWood21AndEnclosedFinalization();
        CheckWoodcutterAvoidsUnchoppableOrchardAndBlockedTrees();
        CheckDistantOrchardRankingAndMaxWalkRejection();
        CheckDesertWoodcutterAndFarmCashStarvationCap();
        CheckBowRidgeSlopedQuarryFootprintAndRanking();
        CheckBowRidgeWidenedStoneBarracksFallback();
    }

    private static void RequireReg(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static int RegKey(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo RegGround(int height = 8)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = 0x00
        };
    }

    private static E.LogicDebugInfo RegOasis(int height = 8, int oasis = 85)
    {
        return new E.LogicDebugInfo {
            town_oasis = oasis,
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x8000, logic2_layer = 0x80
        };
    }

    private static E.LogicDebugInfo RegCliff(int height = 130)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = height, default_height_layer = height,
            logic_layer = 0x0080
        };
    }

    private static E.LogicDebugInfo RegWall(int height = 8, int owner = 1)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 0,
            height_layer = height + 90, default_height_layer = height,
            wall_gfx_layer = 1, wall_owner_layer = owner - 1, logic_layer = 0x0100
        };
    }

    private static void PaintRegKeepAndDoors(Dictionary<int, E.LogicDebugInfo> tiles, List<Building> buildings, Building keep, int height = 8)
    {
        buildings.Add(keep);
        for (int dx = 0; dx <= 6; dx++) {
            for (int dy = 0; dy <= 6; dy++) {
                int links = 255;
                if (dx == 0) links &= ~64;
                if (dx == 6) links &= ~4;
                if (dy == 0) links &= ~1;
                if (dy == 6) links &= ~16;
                tiles[RegKey(keep.X + dx, keep.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = keep.Id, path_connection_layer = 1, path_linkage_layer = links,
                    height_layer = height + 90, default_height_layer = height, logic_layer = 0x8000
                };
            }
        }
        for (int d = 0; d < 3; d++) {
            var door = new Building { Id = keep.Id + 100 + d, Owner = keep.Owner, Type = d == 0 ? 71 : d == 1 ? 73 : 72, X = keep.X + 2 + d, Y = keep.Y + 7 };
            buildings.Add(door);
            tiles[RegKey(door.X, door.Y)] = new E.LogicDebugInfo {
                structure_layer = door.Id, path_connection_layer = 1, path_linkage_layer = 255,
                height_layer = height, default_height_layer = height, logic_layer = 0x8000
            };
        }
    }

    private static void PaintRegStructure(Dictionary<int, E.LogicDebugInfo> tiles, Building b, int width, int height = 8)
    {
        for (int px = b.X; px < b.X + width; px++)
            for (int py = b.Y; py < b.Y + width; py++)
                tiles[RegKey(px, py)] = new E.LogicDebugInfo {
                    structure_layer = b.Id, height_layer = height, default_height_layer = height,
                    path_connection_layer = 1, path_linkage_layer = 0, logic_layer = 0x8000
                };
    }

    private static void PaintRegOasisPatch(Dictionary<int, E.LogicDebugInfo> tiles, int ox, int oy, int width, int height = 8, int oasis = 85)
    {
        var tile = RegOasis(height, oasis);
        for (int px = ox; px < ox + width; px++)
            for (int py = oy; py < oy + width; py++)
                tiles[RegKey(px, py)] = tile;
    }

    private static Captain CreateRegCaptain(string lord, Building keep, Building enemyKeep,
        Func<int, int, E.LogicDebugInfo> read, TeamEnclosure tier1, out RegOrderSink sink)
    {
        sink = new RegOrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) =>
            typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(cap, val);
        set("seat", 1);
        set("opponents", new HashSet<int> { 2 });
        set("frontierName", lord);
        set("specialty", FrontierLords.Role(lord));
        set("frontierBuilders", new[] { 1 });
        set("home", keep);
        set("enemy", enemyKeep);
        set("playerOrders", new PlayerOrders(1, sink));
        set("readScore", (Func<E.multiplayer_stats_export>)(() => default(E.multiplayer_stats_export)));
        set("mapperAvailable", (Func<int, bool>)(_ => true));
        set("layerTerrain", read);
        set("mineralTerrain", read);
        set("castleTerrain", read);
        set("shared", tier1);
        set("ringStage", tier1 == null ? 0 : 1);
        set("counts", new Dictionary<int, int>());
        set("trials", new Dictionary<int, int>());
        set("lastTrial", new Dictionary<int, int>());
        set("events", new List<object>());
        set("stoneSiteTries", new Dictionary<int, int>());
        set("mineralRetryAfter", new Dictionary<int, int>());
        set("settlementRequests", new Dictionary<int, SettlementRequest>());
        set("estateRetries", new Dictionary<int, EstateRetry>());
        set("orchardTimeouts", new Dictionary<int, int>());
        set("innTimeouts", new Dictionary<int, int>());
        set("pendingTrades", new List<ReplayTrade>());
        set("closedWorkerGates", new Dictionary<int, ClosedWorkerGate>());
        set("alliedLords", new HashSet<int>());
        set("allyDefenses", new Dictionary<int, AllyDefenses>());
        set("curtain", new List<Site>());
        set("previousPerimeters", new List<TeamEnclosure>());
        set("frontierMoat", new List<MoatCell>());
        set("resourceRoads", new HashSet<int>());
        set("deposits", new Dictionary<int, List<int>>());
        set("marketRequests", new int[(int)Enums.Goods.Count]);
        set("workforce", new WorkforceBudget());
        set("timberOutput", new WorkforceOutput());
        set("foodOutput", new WorkforceOutput());
        set("observedWorkplaceSlots", new Dictionary<int, int>());
        set("layerObservedSites", new HashSet<string>());
        set("layerRepairSites", new Dictionary<TeamEnclosure, List<Site>>());
        set("layerCapacity", new Dictionary<TeamEnclosure, List<TeamEnclosure.CapacitySite>>());
        set("castleLayerChanges", new List<object>());
        set("castleServiceChanges", new List<object>());
        set("layerServiceDiagnostics", new Dictionary<string, int>());
        set("layerServiceAttempts", new List<LayerServiceAttempt>());
        set("layerPlacementRetryAfter", new Dictionary<string, int>());
        set("layerRejectedSites", new Dictionary<string, int>());
        set("recruitSiteRetryAfter", new Dictionary<int, int>());
        set("stockpileSiteRetryAfter", new Dictionary<int, int>());
        set("placement", new Random(438));
        set("previousFoodBuy", -1);
        set("lastFoodBuy", -1);
        set("previousWoodBuy", -1);
        set("lastWoodBuy", -1);
        set("nextWildlifeSurvey", int.MaxValue);
        set("nextSettlementLog", int.MaxValue);
        set("nextLayerSurvey", int.MaxValue);
        set("nextStoneReview", int.MaxValue);
        set("nextOuterReserve", int.MaxValue);
        set("nextEarlyPostSurvey", int.MaxValue);
        set("nextLayerService", int.MaxValue);
        return cap;
    }

    private static TeamEnclosure BuildRegEnclosure(Building keep, int radius, int northGateX, int westGateY)
    {
        int l = keep.X - radius, r = keep.X + radius, t = keep.Y - radius, b = keep.Y + radius;
        var sites = new List<TeamEnclosure.Site>();
        sites.Add(new TeamEnclosure.Site { X = northGateX, Y = t, Mapper = 144 });
        sites.Add(new TeamEnclosure.Site { X = l, Y = westGateY, Mapper = 145 });
        for (int x = l; x <= r; x++) {
            if (Math.Abs(x - northGateX) > 2) sites.Add(new TeamEnclosure.Site { X = x, Y = t, Mapper = 25 });
            sites.Add(new TeamEnclosure.Site { X = x, Y = b, Mapper = 25 });
        }
        for (int y = t + 1; y < b; y++) {
            if (Math.Abs(y - westGateY) > 2) sites.Add(new TeamEnclosure.Site { X = l, Y = y, Mapper = 25 });
            sites.Add(new TeamEnclosure.Site { X = r, Y = y, Mapper = 25 });
        }
        var reserved = new HashSet<int>();
        Action<int, int, int> res = (cx, cy, rad) => {
            for (int dx = -rad; dx <= rad; dx++)
                for (int dy = -rad; dy <= rad; dy++)
                    if (GameWorld.ContainsCoordinate(cx + dx, cy + dy))
                        reserved.Add(RegKey(cx + dx, cy + dy));
        };
        foreach (var s in sites) res(s.X, s.Y, 3);
        for (int n = -12; n <= 12; n++) {
            res(northGateX, t - n, Math.Abs(n) > 7 ? 1 : 3);
            res(l - n, westGateY, Math.Abs(n) > 7 ? 1 : 3);
        }
        using (var ms = new MemoryStream()) {
            using (var bw = new BinaryWriter(ms)) {
                bw.Write(1);
                bw.Write(l); bw.Write(r); bw.Write(t); bw.Write(b);
                bw.Write(0); bw.Write(0);
                bw.Write(1);
                bw.Write(keep.Owner); bw.Write(keep.X); bw.Write(keep.Y);
                bw.Write(sites.Count);
                foreach (var s in sites) {
                    bw.Write(s.X); bw.Write(s.Y); bw.Write(s.Mapper);
                    bw.Write(0); bw.Write(0);
                    bw.Write(false); bw.Write(false);
                    bw.Write(-1);
                }
                bw.Write(reserved.Count);
                foreach (int cell in reserved.OrderBy(c => c)) bw.Write(cell);
                bw.Flush();
            }
            return TeamEnclosure.Import(Convert.ToBase64String(ms.ToArray()), new List<Building> { keep });
        }
    }

    private static void MaterializeRegEnclosure(TeamEnclosure plan, Dictionary<int, E.LogicDebugInfo> tiles,
        List<Building> buildings, int height, ref int nextId)
    {
        foreach (var s in plan.Sites.Where(p => p.Mapper == 25 && !p.TowerAccess))
            tiles[RegKey(s.X, s.Y)] = RegWall(height, 1);
        foreach (var s in plan.Sites.Where(p => p.Mapper == 144 || p.Mapper == 145)) {
            var gate = new Building { Id = nextId++, Owner = 1, Type = 46, X = s.X - 2, Y = s.Y - 2 };
            buildings.Add(gate);
            bool ew = s.Mapper == 145;
            for (int dx = -2; dx <= 2; dx++) {
                for (int dy = -2; dy <= 2; dy++) {
                    bool passage = ew ? dy == 0 : dx == 0;
                    tiles[RegKey(s.X + dx, s.Y + dy)] = new E.LogicDebugInfo {
                        structure_layer = gate.Id, path_connection_layer = 1,
                        path_linkage_layer = passage ? (ew ? (4 | 64) : (1 | 16)) : 0,
                        height_layer = height + 90, default_height_layer = height,
                        wall_gfx_layer = 1, logic_layer = 0x8000
                    };
                }
            }
        }
    }

    private static void CheckTimberSupplyWood21AndEnclosedFinalization()
    {
        // 1A. TimberSupplyServed wood=21 deadlock checks:
        // Case 1: Staffed undelivered woodcutter with active market PaidSupply at wood=21 MUST be served.
        RequireReg(TimberSupplyServed(true, false, false, true, 4000, 1800, 2000, 900, 21),
            "TimberSupplyServed must fall back to PaidSupply at wood=21 when woodcutter is staffed but undelivered");
        // Case 2: Staffed undelivered woodcutter stalled >= 2,400 ticks (River Crossing state-10 / Crater Lake long walk)
        // with active market, gold >= 200, and wood == 21 MUST be served even without two recent buys.
        RequireReg(TimberSupplyServed(true, false, true, true, 9000, -1, -1, 900, 21),
            "TimberSupplyServed must unblock stalled undelivered woodcutter at wood=21 with market and operating cash");
        // Case 3: Staffed delivered-then-stalled woodcutter at wood=21 (Crater Lake freeze where buy stops at >=20)
        // with active market and cash MUST be served instead of deadlocking estateReady for 40k ticks.
        RequireReg(TimberSupplyServed(true, true, true, true, 9000, -1, -1, 900, 21),
            "TimberSupplyServed must unblock stalled delivered woodcutter at wood=21 with market and operating cash");
        // Negative controls: wood=19 without PaidSupply, missing market, broke (<200g), or fresh unstalled 0-delivery without PaidSupply.
        RequireReg(!TimberSupplyServed(true, true, true, true, 72001, -1, -1, 985, 19),
            "wood=19 without PaidSupply must stay unserved (preserves Copper stall contract)");
        RequireReg(!TimberSupplyServed(true, false, true, false, 9000, -1, -1, 900, 21),
            "missing market must not unlock stalled wood=21 fallback");
        RequireReg(!TimberSupplyServed(true, false, true, true, 9000, -1, -1, 150, 21),
            "gold below 200 OperatingCashReserve must not unlock stalled wood=21 fallback");
        RequireReg(!TimberSupplyServed(true, false, false, true, 1961, -1, -1, 1500, 21),
            "fresh unstalled undelivered woodcutter without PaidSupply must stay false");

        // 1B. False-unsealed curtain lock: walls physically close while estateReady == false -> NeedsLayerRepair flips false.
        // Captain.Build MUST still finalize enclosed == true instead of skipping BuildCurtain/enclosed forever!
        const int H = 130;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 320 };
        PaintRegKeepAndDoors(tiles, buildings, keep, H);
        buildings.Add(enemy);
        var granary = new Building { Id = 10, Owner = 1, Type = Granary, X = 644, Y = 448 };
        var market = new Building { Id = 11, Owner = 1, Type = Market, X = 664, Y = 448 };
        var stockpile = new Building { Id = 12, Owner = 1, Type = Stockpile, X = 664, Y = 456 };
        var woodcutter = new Building { Id = 13, Owner = 1, Type = Woodcutter, X = 640, Y = 460 };
        buildings.AddRange(new[] { granary, market, stockpile, woodcutter });
        PaintRegStructure(tiles, granary, 4, H);
        PaintRegStructure(tiles, market, 4, H);
        PaintRegStructure(tiles, stockpile, 5, H);
        PaintRegStructure(tiles, woodcutter, 3, H);

        var tier1 = BuildRegEnclosure(keep, 18, keep.X + 3, keep.Y + 3);
        int nextId = 200;
        MaterializeRegEnclosure(tier1, tiles, buildings, H, ref nextId);

        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(RegKey(px, py), out v) ? v : RegGround(H);
        };
        RegOrderSink sink;
        var cap = CreateRegCaptain("The Copper Rider", keep, enemy, read, tier1, out sink);
        cap.SetPeaceMinutes(30);
        cap.curtain = cap.CurtainWork().Select(LocalSite).ToList();
        cap.enclosed = false;
        cap.counts[Granary] = 1;
        cap.counts[Market] = 1;
        cap.counts[Stockpile] = 4;
        cap.counts[Woodcutter] = 1;
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.timberOutput.Observe(20000, 0, true); // undelivered & unstalled at 20,400 -> estateReady == false!
        cap.foodOutput.Observe(18000, 50, true);
        cap.foodOutput.Observe(20000, 60, true);

        var hud = new E.PlayStateReturnData {
            game_time = 20400, gold = 1500, total_food = 80, population = 32, housing_cap = 40,
            peasants_available_for_troops = 12, popularity = 100
        };
        hud.resources[GoodWood] = 10; // estateReady is genuinely false!
        hud.resources[GoodStone] = 40;
        var own = buildings.Where(b => b.Owner == 1).ToList();

        RequireReg(!cap.FrontierCoreReady(&hud), "precondition: estateReady must be false");
        RequireReg(tier1.LayerSealed(buildings, read), "precondition: Tier 1 perimeter must be physically sealed");
        RequireReg(!cap.NeedsLayerRepair(buildings), "precondition: NeedsLayerRepair must be false once physically sealed");

        cap.Build(20400, &hud, own, buildings, null);
        RequireReg(cap.enclosed,
            "physically sealed perimeter must mark enclosed=true even while estateReady==false and !NeedsLayerRepair");

        // Breaching one wall tile must flip enclosed back to false on the next Build tick.
        var oneWall = tier1.Sites.First(s => s.Mapper == 25 && !s.TowerAccess);
        tiles.Remove(RegKey(oneWall.X, oneWall.Y));
        cap.Build(20500, &hud, own, buildings, null);
        RequireReg(!cap.enclosed, "breaching a sealed wall tile must clear enclosed back to false");
    }

    private static void CheckWoodcutterAvoidsUnchoppableOrchardAndBlockedTrees()
    {
        // River Crossing state-10 stall: standing Orchard apple trees (0x1000|0x0004) and river-blocked trees
        // sit right next to Stockpile/Keep (dist 14..18), while choppable wild forest sits at dist 36.
        // SelectFrontierWoodcutterSite MUST ignore orchard & river/cliff-blocked trees and site beside wild timber!
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 250, Y = 380 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 650, Y = 120 };
        var stockpile = new Building { Id = 10, Owner = 1, Type = Stockpile, X = 240, Y = 394 };
        var orchard = new Building { Id = 11, Owner = 1, Type = Orchard, X = 256, Y = 392 }; // [256..265, 392..401]
        var buildings = new List<Building>();
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintRegKeepAndDoors(tiles, buildings, keep, 8);
        buildings.AddRange(new[] { enemy, stockpile, orchard });
        PaintRegStructure(tiles, stockpile, 5, 8);

        // Paint standing Orchard: 3x3 shed + 8 unchoppable apple trees (0x1000 | 0x0004, organism_layer > 0, linkage 0).
        for (int dx = 0; dx < 10; dx++) {
            for (int dy = 0; dy < 10; dy++) {
                bool shed = dx < 3 && dy < 3;
                bool apple = !shed && (dx == 1 || dx == 5 || dx == 9) && (dy == 1 || dy == 5 || dy == 9);
                tiles[RegKey(orchard.X + dx, orchard.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = shed ? orchard.Id : 0,
                    path_connection_layer = 1,
                    path_linkage_layer = (shed || apple) ? 0 : 255,
                    height_layer = 8, default_height_layer = 8,
                    logic_layer = apple ? (0x9000 | 0x0004) : (0x8000 | 0x0004),
                    organism_layer = apple ? 50 : 0
                };
            }
        }
        // Also paint a close river-bank blocked tree at (236, 404) (logic_layer |= 0x100000 river) and a cliff tree at (236, 408).
        tiles[RegKey(236, 404)] = new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 0, height_layer = 8, default_height_layer = 8,
            logic_layer = 0x9000 | 0x100000, organism_layer = 60
        };
        tiles[RegKey(236, 408)] = new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 0, height_layer = 8, default_height_layer = 8,
            logic_layer = 0x9000 | 0x0080, organism_layer = 61
        };

        // Paint choppable wild forest at (210, 416) (dist ~36 from Stockpile, open path_linkage_layer = 255, 0x9000).
        for (int tx = 208; tx <= 212; tx++) {
            tiles[RegKey(tx, 416)] = new E.LogicDebugInfo {
                path_connection_layer = 1, path_linkage_layer = 255,
                height_layer = 8, default_height_layer = 8,
                logic_layer = 0x9000, organism_layer = 77
            };
        }

        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(RegKey(px, py), out v) ? v : RegGround(8);
        };
        RegOrderSink sink;
        var cap = CreateRegCaptain("The Salt Widow", keep, enemy, read, null, out sink);
        var own = buildings.Where(b => b.Owner == 1).ToList();
        var woodPlan = new Plan("woodcutter", 8, 60);

        int wx, wy;
        string why;
        RequireReg(cap.FindFrontierWoodcutterSite(woodPlan, 2000, 2000, own, buildings, out wx, out wy, out why),
            "FindFrontierWoodcutterSite should locate a site beside the choppable wild forest");
        RequireReg(SupportDistance(wx, wy, 210, 416) <= 10,
            "Woodcutter must target choppable wild trees around (210,416), NOT unchoppable orchard/river/cliff trees, got (" + wx + "," + wy + ")");

        // Negative: when ONLY unchoppable orchard/river/cliff trees exist, FindFrontierWoodcutterSite MUST return false!
        for (int tx = 208; tx <= 212; tx++) tiles.Remove(RegKey(tx, 416));
        RequireReg(!cap.FindFrontierWoodcutterSite(woodPlan, 3000, 3000, own, buildings, out wx, out wy, out why) &&
            cap.estateTimberTrees != null && cap.estateTimberTrees.Count == 0,
            "must reject orchard/river/cliff-only trees and clear estateTimberTrees for paid timber import fallback");
    }

    private static void CheckDistantOrchardRankingAndMaxWalkRejection()
    {
        // Reproduce Crater Lake distant orchard regression (332-386 steps):
        // Keep (400, 400), Granary (410, 404), Stockpile (390, 404).
        // A long north-south cliff at x=370 (y=260..540) forces any route to Oasis Patch A at (345, 400)
        // (Chebyshev 55 <= 85 from Keep!) to detour all the way around y=542 -> walk distance ~345 steps!
        // Meanwhile, Oasis Patch B sits east at (495, 400) (Chebyshev 95 > 85, inside ring 135) with direct walk ~90 steps!
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 400, Y = 400 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 120, Y = 120 };
        var granary = new Building { Id = 10, Owner = 1, Type = Granary, X = 410, Y = 404 };
        var stockpile = new Building { Id = 11, Owner = 1, Type = Stockpile, X = 390, Y = 404 };
        var buildings = new List<Building>();
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintRegKeepAndDoors(tiles, buildings, keep, 8);
        buildings.AddRange(new[] { enemy, granary, stockpile });
        PaintRegStructure(tiles, granary, 4, 8);
        PaintRegStructure(tiles, stockpile, 5, 8);

        // Cliff wall at x=370 from y=250 to y=540 so walking to (345, 400) requires going around y=541 (~345 steps!).
        for (int cy = 250; cy <= 540; cy++) {
            tiles[RegKey(370, cy)] = RegCliff(60);
            tiles[RegKey(371, cy)] = RegCliff(60);
        }
        // Oasis Patch A (west behind cliff): cursor (345, 400) -> plot [340..349, 395..404], Chebyshev 55 from Keep, walk ~345!
        PaintRegOasisPatch(tiles, 340, 395, 10, 8, 90);
        // Oasis Patch B (east direct): cursor (495, 400) -> plot [490..499, 395..404], Chebyshev 95 from Keep, walk ~85!
        PaintRegOasisPatch(tiles, 490, 395, 10, 8, 85);

        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(RegKey(px, py), out v) ? v : RegGround(8);
        };
        RegOrderSink saltSink, copperSink;
        var saltCap = CreateRegCaptain("The Salt Widow", keep, enemy, read, null, out saltSink);
        var copperCap = CreateRegCaptain("The Copper Rider", keep, enemy, read, null, out copperSink);
        var own = buildings.Where(b => b.Owner == 1).ToList();
        var orchardPlan = new Plan("orchard", 9, 85);

        int sx, sy, cx, cy2;
        string sWhy, cWhy;
        RequireReg(saltCap.FindFrontierFarmSite(orchardPlan, 2000, own, buildings, out sx, out sy, out sWhy) &&
            sx == 495 && sy == 400,
            "FindFrontierFarmSite must prefer 85-step ring-135 oasis (495,400) over 345-step ring-85 cliff-detour oasis (345,400), got (" + sx + "," + sy + ") " + sWhy);
        RequireReg(copperCap.FindCopperOrchardSite(orchardPlan, 2000, own, buildings, out cx, out cy2, out cWhy) &&
            cx == 495 && cy2 == 400,
            "FindCopperOrchardSite must prefer 85-step oasis (495,400) over 345-step cliff-detour oasis (345,400), got (" + cx + "," + cy2 + ") " + cWhy);

        // Now remove close Oasis Patch B and add Orchard #1 so ONLY the absurd ~345-step (>220) patch remains.
        for (int px = 490; px < 500; px++)
            for (int py = 395; py < 405; py++)
                tiles.Remove(RegKey(px, py));
        var standingOrchard = new Building { Id = 20, Owner = 1, Type = Orchard, X = 420, Y = 400 };
        own.Add(standingOrchard);
        buildings.Add(standingOrchard);
        RequireReg(!saltCap.FindFrontierFarmSite(orchardPlan, 2000, own, buildings, out sx, out sy, out sWhy),
            "FindFrontierFarmSite must reject >220-step distant orchard (345,400) once Orchard #1 stands (got " + sx + "," + sy + " " + sWhy + ")");
        RequireReg(!copperCap.FindCopperOrchardSite(orchardPlan, 2000, own, buildings, out cx, out cy2, out cWhy),
            "FindCopperOrchardSite must reject >220-step distant orchard (345,400) once Orchard #1 stands (got " + cx + "," + cy2 + " " + cWhy + ")");
    }

    private static void CheckDesertWoodcutterAndFarmCashStarvationCap()
    {
        // Reproduce Wide_Open_Plain cash starvation: 16 woodcutters + 13 orchards + 10 wheat farms draining gold to 10..27g!
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 200, Y = 200 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 600 };
        RegOrderSink sink;
        var cap = CreateRegCaptain("The Copper Rider", keep, enemy, (x, y) => RegGround(8), null, out sink);

        var woodPlan = new Plan("woodcutter", 16, 60);
        var orchardPlan = new Plan("orchard", 13, 85);
        var wheatPlan = new Plan("wheat", 10, 85);

        // Test BOTH 0m peace (Wide_Open_Plain!) AND 30m peace!
        foreach (int peaceMin in new[] { 0, 30 }) {
            cap.SetPeaceMinutes(peaceMin);
            cap.counts[Granary] = 1;
            cap.counts[Market] = 1;
            cap.counts[Stockpile] = 4;
            cap.counts[Woodcutter] = 8;
            cap.counts[Orchard] = 5;
            cap.counts[WheatFarm] = 4;
            cap.counts[StoneBarracks] = 0;
            cap.counts[MercenaryPost] = 0;
            cap.workforce = new WorkforceBudget();
            cap.workforce.Observe(Woodcutter, 0, 8, 8);
            cap.workforce.Observe(Orchard, 0, 5, 5);
            cap.timberOutput.Observe(4000, 100, true);
            cap.timberOutput.Observe(5500, 140, true);
            cap.foodOutput.Observe(4000, 100, true);
            cap.foodOutput.Observe(5500, 140, true);

            // Low cash (gold = 250, food = 60, pop = 32): MUST cap woodcutters <= 8 and block discretionary orchard/wheat expansion!
            var lowCashHud = new E.PlayStateReturnData {
                game_time = 6000, gold = 250, total_food = 60, population = 32, housing_cap = 40,
                peasants_available_for_troops = 14
            };
            lowCashHud.resources[GoodWood] = 25;
            RequireReg(cap.FrontierSupplyGoal(woodPlan, 16) <= 8,
                "peace=" + peaceMin + ": Woodcutter supply goal must cap <= 8 without rich treasury (got " + cap.FrontierSupplyGoal(woodPlan, 16) + ")");
            RequireReg(!cap.FrontierBuildAllowed(woodPlan, &lowCashHud),
                "peace=" + peaceMin + ": Woodcutter #9 must be blocked at gold=250");
            RequireReg(!cap.FrontierBuildAllowed(orchardPlan, &lowCashHud),
                "peace=" + peaceMin + ": discretionary Orchard #6 must be blocked at gold=250 to stop cash starvation");
            RequireReg(!cap.FrontierBuildAllowed(wheatPlan, &lowCashHud),
                "peace=" + peaceMin + ": discretionary WheatFarm #5 must be blocked at gold=250 to stop cash starvation");

            // Core food survival at low cash (total_food = 15 < 30, Orchard #2): MUST still be allowed!
            cap.counts[Orchard] = 1;
            lowCashHud.total_food = 15;
            RequireReg(cap.FrontierBuildAllowed(orchardPlan, &lowCashHud),
                "peace=" + peaceMin + ": core food Orchard #2 must remain allowed during low food even at gold=250");

            // Healthy timber + strong cash reserve (gold=1200) + defense standing + low wood (25) allows up to 10 woodcutters, never 11..16.
            cap.counts[StoneBarracks] = 1;
            cap.counts[Woodcutter] = 8;
            cap.frontierBuyingWood = false;
            var richHud = new E.PlayStateReturnData {
                game_time = 6000, gold = 1200, total_food = 80, population = 48, housing_cap = 56,
                peasants_available_for_troops = 16
            };
            richHud.resources[GoodWood] = 25;
            RequireReg(cap.FrontierBuildAllowed(woodPlan, &richHud),
                "peace=" + peaceMin + ": healthy timber + rich gold (1200g) + defense + low wood may build Woodcutter #9");
            cap.counts[Woodcutter] = 10;
            RequireReg(!cap.FrontierBuildAllowed(woodPlan, &richHud),
                "peace=" + peaceMin + ": Woodcutters must hard-cap at 10 (never 16)");
        }
    }

    private static void CheckBowRidgeSlopedQuarryFootprintAndRanking()
    {
        // Reproduce Bow Ridge (410, 336) sloped 6x6 Quarry with height spread 29 (Sapper legally mined 660 stone!).
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 390, Y = 336 };
        var stockpile = new Building { Id = 9, Owner = 1, Type = 10, X = 398, Y = 336 };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        PaintRegStructure(tiles, stockpile, 5, 80);

        // Paint sloped stone outcrop centered at cursor (410, 336) -> [407..412, 333..338] with smooth height spread 29 (80..109).
        for (int px = 407; px <= 412; px++) {
            for (int py = 333; py <= 338; py++) {
                int h = 80 + (px - 407) * 5 + (py - 333 >= 4 ? 4 : py - 333); // min=80, max=80+25+4=109 -> spread=29!
                tiles[RegKey(px, py)] = new E.LogicDebugInfo {
                    path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = h, default_height_layer = h,
                    town_stone_value = 25, logic_layer = StoneHaulSurvey.StoneFlag
                };
            }
        }
        // Paint a steeper outcrop at (430, 336) with spread 33 (> 32 limit) -> MUST reject!
        for (int px = 427; px <= 432; px++) {
            for (int py = 333; py <= 338; py++) {
                int h = 80 + (px - 427) * 6 + (py - 333 >= 3 ? 3 : py - 333); // min=80, max=80+30+3=113 -> spread=33!
                tiles[RegKey(px, py)] = new E.LogicDebugInfo {
                    path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = h, default_height_layer = h,
                    town_stone_value = 25, logic_layer = StoneHaulSurvey.StoneFlag
                };
            }
        }
        // Paint a flat outcrop farther away at (410, 360) (dist 44 vs 20 for sloped 410,336) -> flattest must win!
        for (int px = 407; px <= 412; px++) {
            for (int py = 357; py <= 362; py++) {
                tiles[RegKey(px, py)] = new E.LogicDebugInfo {
                    path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = 80, default_height_layer = 80,
                    town_stone_value = 25, logic_layer = StoneHaulSurvey.StoneFlag
                };
            }
        }

        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(RegKey(px, py), out v) ? v : RegGround(80);
        };
        var survey = new StoneHaulSurvey(read, (px, py) => false, new[] { stockpile }, new Building[0]);

        int stoneTiles;
        RequireReg(survey.QuarryFootprint(410, 336, out stoneTiles) && stoneTiles == 36 && survey.Quarry(410, 336),
            "Bow Ridge sloped 6x6 Quarry at (410,336) with height spread 29 must be accepted");
        RequireReg(!survey.QuarryFootprint(430, 336, out stoneTiles),
            "steep 6x6 Quarry with height spread 33 (> 32) must be rejected");

        // Farm/water/ford/marsh/wall/occupancy and non-rock 0x0080 cliffs must still reject on the sloped outcrop,
        // while slope bit 0x0008 and sloped rock 0x0080 within QuarryMaxHeightDelta = 32 are accepted.
        var origCorner = tiles[RegKey(412, 338)];
        var slopedCorner = origCorner; slopedCorner.logic_layer |= StoneHaulSurvey.SlopeFlag;
        tiles[RegKey(412, 338)] = slopedCorner;
        RequireReg(new StoneHaulSurvey(read, (px, py) => false, new[] { stockpile }, new Building[0]).Quarry(410, 336),
            "sloped quarry must accept slope bit 0x0008 within QuarryMaxHeightDelta = 32");
        var slopedRockCliff = origCorner; slopedRockCliff.logic_layer |= StoneHaulSurvey.CliffFlag;
        tiles[RegKey(412, 338)] = slopedRockCliff;
        RequireReg(new StoneHaulSurvey(read, (px, py) => false, new[] { stockpile }, new Building[0]).Quarry(410, 336),
            "sloped quarry must accept sloped rock 0x0080 within QuarryMaxHeightDelta = 32");
        var nonRockCliff = origCorner; nonRockCliff.logic_layer = (nonRockCliff.logic_layer & ~StoneHaulSurvey.StoneFlag) | StoneHaulSurvey.CliffFlag;
        tiles[RegKey(412, 338)] = nonRockCliff;
        RequireReg(!new StoneHaulSurvey(read, (px, py) => false, new[] { stockpile }, new Building[0]).Quarry(410, 336),
            "sloped quarry must still reject non-rock 0x0080 cliff tile");
        foreach (int flag in new[] { 0x0004, 0x100000, 0x200000, 0x20000000 }) {
            var bad = origCorner; bad.logic_layer |= flag;
            tiles[RegKey(412, 338)] = bad;
            RequireReg(!new StoneHaulSurvey(read, (px, py) => false, new[] { stockpile }, new Building[0]).Quarry(410, 336),
                "sloped quarry must still reject unbuildable flag 0x" + flag.ToString("X"));
        }
        var occ = origCorner; occ.occupancy_layer = 1;
        tiles[RegKey(412, 338)] = occ;
        RequireReg(!new StoneHaulSurvey(read, (px, py) => false, new[] { stockpile }, new Building[0]).Quarry(410, 336),
            "sloped quarry must still reject occupied tile");
        tiles[RegKey(412, 338)] = origCorner;

        // Flattest-first ranking: with both sloped (410,336 dist=20 spread=29) and flat (410,360 dist=44 spread=0),
        // SelectQuarrySite MUST prefer flat (410,360) first, and fall back to sloped (410,336) when flat is excluded!
        var cells = new List<int> { RegKey(410, 336), RegKey(410, 360), RegKey(430, 336) };
        int qx, qy;
        RequireReg(SelectQuarrySite(keep, cells, survey, null, out qx, out qy) && qx == 410 && qy == 360,
            "SelectQuarrySite must prefer flattest valid footprint (410,360) over closer sloped (410,336), got (" + qx + "," + qy + ")");
        RequireReg(SelectQuarrySite(keep, new[] { RegKey(410, 336), RegKey(430, 336) }, survey, null, out qx, out qy) &&
            qx == 410 && qy == 336,
            "SelectQuarrySite must accept Bow Ridge sloped Quarry (410,336) when no flatter quarry exists, got (" + qx + "," + qy + ")");
    }

    private static void CheckBowRidgeWidenedStoneBarracksFallback()
    {
        // Reproduce Bow Ridge StoneBarracks 3-cursor exhaustion:
        // Keep (300,300) sits on a ridge (h=120) with a compact radius-13 InnerLayer (0 inner pads).
        // Only a tiny ridge shelf (h=120) sits west of the keep (enough for ~3 cursors), while a walkable ramp
        // descends to a wide flat valley (h=90, |90-120|=30 > 16!) where Mill/Bakery/Granary already stand.
        // Refusing & blacklisting 12+ consecutive StoneBarracks cursors MUST yield at least 12 distinct valid cursors!
        const int RidgeH = 120, ValleyH = 90;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var keep = new Building { Id = 1, Owner = 1, Type = 41, X = 300, Y = 300 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 600, Y = 300 };
        PaintRegKeepAndDoors(tiles, buildings, keep, RidgeH);
        buildings.Add(enemy);

        // Stockpile + campground pack the compact radius-13 InnerLayer so 0 inner pads fit.
        var camp = new Building { Id = 55, Owner = 1, Type = Campground, X = 300, Y = 308 };
        buildings.Add(camp);
        PaintRegStructure(tiles, camp, 5, RidgeH);
        int[][] quads = { new[] { 307, 301 }, new[] { 310, 301 }, new[] { 307, 304 }, new[] { 310, 304 } };
        for (int q = 0; q < quads.Length; q++) {
            var sp = new Building { Id = 100 + q, Owner = 1, Type = Stockpile, X = quads[q][0], Y = quads[q][1] };
            buildings.Add(sp);
            PaintRegStructure(tiles, sp, 2, RidgeH);
        }
        // Block NW corner of InnerLayer with a tree so 0 inner ClearCursor 9x9 pads exist.
        tiles[RegKey(295, 295)] = new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = RidgeH, default_height_layer = RidgeH,
            logic_layer = 0x9000, organism_layer = 1
        };

        // Owned Mill, Bakery, Granary succeeded on the lower terrace (h=90) at y = 335..345!
        var granary = new Building { Id = 19, Owner = 1, Type = Granary, X = 296, Y = 336 };
        var mill = new Building { Id = 30, Owner = 1, Type = Mill, X = 306, Y = 336 };
        var bakery = new Building { Id = 31, Owner = 1, Type = Bakery, X = 314, Y = 336 };
        buildings.AddRange(new[] { granary, mill, bakery });
        PaintRegStructure(tiles, granary, 4, ValleyH);
        PaintRegStructure(tiles, mill, 4, ValleyH);
        PaintRegStructure(tiles, bakery, 4, ValleyH);

        bool rampOpen = true;
        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            if (tiles.TryGetValue(RegKey(px, py), out v)) return v;
            // Ridge covers y <= 318 (h=120); cliff band at y=319..322 except walkable ramp at x=298..304;
            // flat valley at y >= 323 (h=90, |90-120|=30 > 16!).
            if (py >= 319 && py <= 322) {
                if (rampOpen && px >= 298 && px <= 304)
                    return RegGround(RidgeH - (py - 318) * 6);
                return RegCliff(RidgeH);
            }
            if (py <= 318) {
                // Keep ridge narrow on east/north/west so only a tiny h=120 shelf exists outside InnerLayer.
                if (px < 276 || px > 320 || py < 284) return RegCliff(RidgeH);
                return RegGround(RidgeH);
            }
            return RegGround(ValleyH);
        };

        var compactInner = BuildRegEnclosure(keep, 13, keep.X + 3, keep.Y + 3);
        RegOrderSink sink;
        var cap = CreateRegCaptain("The Copper Rider", keep, enemy, read, compactInner, out sink);
        var barracksPlan = new Plan("barracks", 1, 22);
        var own = buildings.Where(b => b.Owner == 1).ToList();

        var distinctCursors = new HashSet<int>();
        for (int attempt = 0; attempt < 15; attempt++) {
            cap.layerPlacementTick = 1000 + attempt * 100;
            int bx = keep.X, by = keep.Y;
            if (!cap.LayerPlacement(barracksPlan, buildings, ref bx, ref by)) break;
            RequireReg(distinctCursors.Add(RegKey(bx, by)),
                "StoneBarracks fallback returned duplicate cursor (" + bx + "," + by + ") after blacklisting");
            RequireReg(!compactInner.BlocksGateOutlet(bx, by, true),
                "StoneBarracks fallback (" + bx + "," + by + ") blocked gate outlet");
            RequireReg(!cap.StockpileExpansionBlocked(StoneBarracks, bx, by, buildings),
                "StoneBarracks fallback (" + bx + "," + by + ") encroached on Stockpile #2 reserve");
            string why;
            RequireReg(cap.EstatePlacement(barracksPlan, own, buildings, bx, by, read(bx, by), out why),
                "StoneBarracks fallback (" + bx + "," + by + ") failed EstatePlacement: " + why);
            // Permanently blacklist this cursor (2 refusals) to verify fallback keeps scanning 12+ distinct cursors!
            cap.RecordLayerServiceRefusal("barracks", bx, by, cap.layerPlacementTick);
            cap.RecordLayerServiceRefusal("barracks", bx, by, cap.layerPlacementTick + 10);
        }
        RequireReg(distinctCursors.Count >= 12,
            "StoneBarracks exterior fallback must yield at least 12 distinct candidate cursors on terraced Bow Ridge before exhaustion, got only " + distinctCursors.Count);

        // Negative control: severing the ramp cuts off the valley (h=90) -> must NEVER place StoneBarracks on disconnected valley!
        rampOpen = false;
        RegOrderSink discSink;
        var discCap = CreateRegCaptain("The Copper Rider", keep, enemy, read, compactInner, out discSink);
        // Blacklist every possible ridge cursor (y <= 318) so only the disconnected valley (y >= 323) remains.
        for (int px = 276; px <= 320; px++)
            for (int py = 284; py <= 318; py++) {
                discCap.RecordLayerServiceRefusal("barracks", px, py, 100);
                discCap.RecordLayerServiceRefusal("barracks", px, py, 110);
            }
        discCap.layerPlacementTick = 2000;
        int dx2 = keep.X, dy2 = keep.Y;
        RequireReg(!discCap.LayerPlacement(barracksPlan, buildings, ref dx2, ref dy2),
            "StoneBarracks fallback must reject disconnected lower terrace when ramp is severed, got (" + dx2 + "," + dy2 + ")");
    }
}
