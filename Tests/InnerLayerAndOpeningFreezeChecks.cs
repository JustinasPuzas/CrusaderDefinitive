using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class InnerLayerAndOpeningFreezeChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: InnerLayer refusal blacklist & Tier-2/exterior fallback (StoneBarracks/granary/market/armoury/fletcher), decoupled lookout funding, Woodcutter #1 opening-freeze unblock, early Quarry priority, pre-wall stone exports, and towers-first initial stone.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckInnerLayerAndOpeningFreeze();
    }
}

public sealed unsafe partial class Captain
{
    private sealed class OpeningOrderSink : INativeOrderSink
    {
        internal readonly List<Enums.Goods> Bought = new List<Enums.Goods>();
        internal readonly List<Enums.Goods> Sold = new List<Enums.Goods>();
        internal readonly List<Tuple<Enums.eMappers, int, int>> PlacedMapTools = new List<Tuple<Enums.eMappers, int, int>>();
        internal readonly List<Enums.eMappers> BegunMapTools = new List<Enums.eMappers>();

        public int GameAction(int action, int structureId, int value, int value2)
        {
            if (action == (int)Enums.GameActionCommand.BuyGoods) Bought.Add((Enums.Goods)value);
            else if (action == (int)Enums.GameActionCommand.SellGoods) Sold.Add((Enums.Goods)value);
            return 1;
        }
        public int StartMapAction(int mapper)
        {
            BegunMapTools.Add((Enums.eMappers)mapper);
            return 1;
        }
        public int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState)
        {
            PlacedMapTools.Add(Tuple.Create((Enums.eMappers)mapper, x, y));
            return 1;
        }
        public void SetAppMode(int appMode, int appSubMode) { }
    }

    internal static void CheckInnerLayerAndOpeningFreeze()
    {
        CheckSoleInnerBarracksRefusalBlacklistAndTier2ExteriorFallback();
        CheckCompactRadius13InnerLayerGranaryMarketAndCoreFallback();
        CheckWoodcutter1StallDoesNotFreezeOpeningEconomy();
        CheckEarlyQuarryPriorityPreWallStoneSellAndTowersFirstOpening();
    }

    private static void RequireIL(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static int ILKey(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo ILGround(int height)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1,
            path_linkage_layer = 255,
            height_layer = height,
            default_height_layer = height,
            logic_layer = 0x8000
        };
    }

    private static E.LogicDebugInfo ILWall(int height, int owner = 1)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1,
            path_linkage_layer = 0,
            height_layer = height + 90,
            default_height_layer = height,
            wall_gfx_layer = 1,
            wall_owner_layer = owner - 1,
            logic_layer = 0x0100
        };
    }

    private static void PaintILBlock(Dictionary<int, E.LogicDebugInfo> tiles, int id, int minX, int maxX, int minY, int maxY, int height)
    {
        for (int px = minX; px <= maxX; px++)
            for (int py = minY; py <= maxY; py++)
                tiles[ILKey(px, py)] = new E.LogicDebugInfo {
                    structure_layer = id, path_connection_layer = 1, path_linkage_layer = 0,
                    height_layer = height, default_height_layer = height, logic_layer = 0x8000
                };
    }

    private static void PaintILKeepAndDoors(Dictionary<int, E.LogicDebugInfo> tiles, List<Building> buildings, Building keep, int height)
    {
        buildings.Add(keep);
        for (int dx = 0; dx <= 6; dx++) {
            for (int dy = 0; dy <= 6; dy++) {
                int links = 255;
                if (dx == 0) links &= ~64;
                if (dx == 6) links &= ~4;
                if (dy == 0) links &= ~1;
                if (dy == 6) links &= ~16;
                tiles[ILKey(keep.X + dx, keep.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = keep.Id,
                    path_connection_layer = 1,
                    path_linkage_layer = links,
                    height_layer = height + 90,
                    default_height_layer = height,
                    logic_layer = 0x8000
                };
            }
        }
        for (int d = 0; d < 3; d++) {
            var door = new Building { Id = keep.Id + 100 + d, Owner = keep.Owner, Type = d == 0 ? 71 : d == 1 ? 73 : 72, X = keep.X + 2 + d, Y = keep.Y + 7 };
            buildings.Add(door);
            tiles[ILKey(door.X, door.Y)] = new E.LogicDebugInfo {
                structure_layer = door.Id,
                path_connection_layer = 1,
                path_linkage_layer = 255,
                height_layer = height,
                default_height_layer = height,
                logic_layer = 0x8000
            };
        }
    }

    private static void MaterializeILEnclosure(TeamEnclosure plan, Dictionary<int, E.LogicDebugInfo> tiles,
        List<Building> buildings, Func<int, int, E.LogicDebugInfo> baseRead, ref int nextId)
    {
        foreach (var s in plan.Sites.Where(p => p.Mapper == 25 && !p.TowerAccess)) {
            var cur = baseRead(s.X, s.Y);
            if (cur.structure_layer != 0 || TeamEnclosure.NaturalBarrier(cur)) continue;
            tiles[ILKey(s.X, s.Y)] = ILWall(cur.default_height_layer);
        }
        foreach (var s in plan.Sites.Where(p => p.Mapper == 144 || p.Mapper == 145)) {
            if (buildings.Any(b => TeamEnclosure.Gate(b.Type) && Math.Max(Math.Abs(b.X + 2 - s.X), Math.Abs(b.Y + 2 - s.Y)) <= 3))
                continue;
            var gate = new Building { Id = nextId++, Owner = 1, Type = 46, X = s.X - 2, Y = s.Y - 2 };
            buildings.Add(gate);
            int h = baseRead(s.X, s.Y).default_height_layer;
            bool ew = s.Mapper == 145;
            for (int dx = -2; dx <= 2; dx++) {
                for (int dy = -2; dy <= 2; dy++) {
                    bool passage = ew ? dy == 0 : dx == 0;
                    tiles[ILKey(s.X + dx, s.Y + dy)] = new E.LogicDebugInfo {
                        structure_layer = gate.Id,
                        path_connection_layer = 1,
                        path_linkage_layer = passage ? (ew ? (4 | 64) : (1 | 16)) : 0,
                        height_layer = h + 90,
                        default_height_layer = h,
                        wall_gfx_layer = 1,
                        logic_layer = 0x8000
                    };
                }
            }
        }
    }

    private static Captain CreateILCaptain(Building keep, Building enemyKeep, Func<int, int, E.LogicDebugInfo> read,
        TeamEnclosure tier1, out OpeningOrderSink sink)
    {
        sink = new OpeningOrderSink();
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) =>
            typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(cap, val);
        set("seat", 1);
        set("opponents", new HashSet<int> { 2 });
        set("frontierName", "The Copper Rider");
        set("specialty", FrontierLords.Specialty.Cavalry);
        set("home", keep);
        set("enemy", enemyKeep);
        set("playerOrders", new PlayerOrders(1, sink));
        set("readScore", (Func<E.multiplayer_stats_export>)(() => default(E.multiplayer_stats_export)));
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
        return cap;
    }

    private static TeamEnclosure BuildCompactRadius13Enclosure(Building keep, Building enemyKeep,
        IList<Building> buildings, Func<int, int, E.LogicDebugInfo> read)
    {
        // Construct an explicit radius-13 InnerLayer matching Bow Ridge / Border Patrol compact rings:
        // [keep.X - 13 .. keep.X + 13, keep.Y - 13 .. keep.Y + 13] with 2 open gates and wall reservations.
        int l = keep.X - 13, r = keep.X + 13, t = keep.Y - 13, b = keep.Y + 13;
        var sites = new List<TeamEnclosure.Site>();
        int northGateX = keep.X + 3, westGateY = keep.Y + 3;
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
                        reserved.Add(ILKey(cx + dx, cy + dy));
        };
        foreach (var s in sites) res(s.X, s.Y, 3);
        for (int n = -12; n <= 12; n++) {
            res(northGateX, t + n * (-1), Math.Abs(n) > 7 ? 1 : 3);
            res(l + n * (-1), westGateY, Math.Abs(n) > 7 ? 1 : 3);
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

    private static void CheckSoleInnerBarracksRefusalBlacklistAndTier2ExteriorFallback()
    {
        // Reproduce benchmark 718700cc on Crater Lake:
        // Radius-24 InnerLayer around Keep (654,448) + Stockpile #1 [661..665, 450..454] + Stockpile #2
        // East reserve [666..670, 450..454], leaving ONLY (645,439) clear inside InnerLayer for StoneBarracks.
        // Native engine refuses (645,439) repeatedly -> must permanently blacklist (645,439) and fall back
        // to a validated Tier 2 / exterior StoneBarracks site (keeping Stockpile #2 clear!), unblocking
        // OptionalDefenseFunded once standing, while basic lookouts stay decoupled even before barracks stand.
        const int H = 130;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 320 };
        PaintILKeepAndDoors(tiles, buildings, home, H);
        buildings.Add(enemy);

        var campground = new Building { Id = 55, Owner = 1, Type = 55, X = 654, Y = 456 };
        buildings.Add(campground);
        for (int px = 654; px <= 660; px++)
            for (int py = 456; py <= 461; py++)
                tiles[ILKey(px, py)] = new E.LogicDebugInfo {
                    structure_layer = campground.Id, path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = H, default_height_layer = H, logic_layer = 0x8000
                };

        int[][] quads = { new[] { 661, 450 }, new[] { 664, 450 }, new[] { 661, 453 }, new[] { 664, 453 } };
        for (int q = 0; q < quads.Length; q++) {
            var sp = new Building { Id = 100 + q, Owner = 1, Type = Stockpile, X = quads[q][0], Y = quads[q][1] };
            buildings.Add(sp);
            PaintILBlock(tiles, sp.Id, sp.X, sp.X + 1, sp.Y, sp.Y + 1, H);
        }
        // Block North and South of Stockpile #1 so East [666..670, 450..454] is the sole Stockpile #2 pad.
        var gran = new Building { Id = 19, Owner = 1, Type = Granary, X = 661, Y = 446 };
        var mkt = new Building { Id = 26, Owner = 1, Type = Market, X = 661, Y = 455 };
        var arm = new Building { Id = 11, Owner = 1, Type = Armoury, X = 640, Y = 456 };
        buildings.Add(gran); buildings.Add(mkt); buildings.Add(arm);
        PaintILBlock(tiles, gran.Id, 661, 664, 446, 449, H);
        PaintILBlock(tiles, mkt.Id, 661, 664, 455, 458, H);
        PaintILBlock(tiles, arm.Id, 640, 644, 456, 460, H);

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(ILKey(x, y), out t) ? t : ILGround(H);
        };

        var tier1 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, null, 1);
        RequireIL(tier1 != null, "Tier 1 plan failed in sole-barracks refusal fixture");
        int nextId = 300;
        MaterializeILEnclosure(tier1, tiles, buildings, read, ref nextId);

        // Fill all OTHER interior tiles of Tier 1 with structures EXCEPT the StoneBarracks envelope [-4..+7] around (645, 439),
        // the keep/doors/campground, Stockpile #1, and Stockpile #2's East reserve [665..671, 449..455],
        // so (645, 439) is literally the SOLE clear inner StoneBarracks cursor!
        for (int px = 630; px <= 682; px++) {
            for (int py = 424; py <= 476; py++) {
                if (!tier1.ContainsInterior(px, py, 3)) continue;
                if (tiles.ContainsKey(ILKey(px, py))) continue;
                if (px >= 645 - 4 && px <= 645 + 7 && py >= 439 - 4 && py <= 439 + 7) continue; // sole clear inner pad (645,439) for DE 2.8.2 10x10 [-2..+7]
                if (px >= 665 && px <= 671 && py >= 449 && py <= 455) continue; // Stockpile #2 East pad
                if (px >= 653 && px <= 661 && py >= 454 && py <= 462) continue; // keep door ingress
                if (tier1.BlocksGateOutlet(px, py, true)) continue; // keep gate passages open
                if ((px - 630) % 4 == 0 && (py - 424) % 4 == 0) {
                    tiles[ILKey(px, py)] = new E.LogicDebugInfo {
                        structure_layer = 777, path_connection_layer = 1, path_linkage_layer = 0,
                        height_layer = H, default_height_layer = H, logic_layer = 0x8000
                    };
                }
            }
        }

        // Also ensure (645,439) is recorded as the sole promised barracks pad inside InnerLayer.
        OpeningOrderSink sink;
        var cap = CreateILCaptain(home, enemy, read, tier1, out sink);
        cap.layerCapacity[tier1] = new List<TeamEnclosure.CapacitySite> {
            new TeamEnclosure.CapacitySite { Purpose = "stockpile", X = 661, Y = 450, Size = 6 },
            new TeamEnclosure.CapacitySite { Purpose = "barracks", X = 645, Y = 439, Size = 6 }
        };
        var barracksPlan = new Plan("barracks", 1, 22);
        var hud = new E.PlayStateReturnData { gold = 1600, total_food = 80, population = 48 };
        hud.resources[GoodWood] = 60;
        hud.resources[GoodStone] = 45;

        // Before barracks stands: full OptionalDefenseFunded is false, basic lookout funding is true!
        RequireIL(!cap.LayerOptionalDefenseFunded(&hud, buildings),
            "full OptionalDefenseFunded should remain false while StoneBarracks == 0");
        RequireIL(cap.LayerDefenseSiteFunded(new Site { Mapper = LookoutTowerMapper, X = 654, Y = 424 }, &hud, buildings),
            "basic lookout tower must be decoupled from StoneBarracks in OptionalDefenseFunded");
        RequireIL(!cap.LayerDefenseSiteFunded(new Site { Mapper = SquareTowerMapper, X = 636, Y = 430 }, &hud, buildings),
            "heavy artillery SquareTower must stay gated until StoneBarracks stands");

        // Attempt #1 at tick 1000 picks the sole inner candidate (645,439).
        cap.layerPlacementTick = 1000;
        int bx = home.X, by = home.Y;
        RequireIL(cap.LayerPlacement(barracksPlan, buildings, ref bx, ref by) && bx == 645 && by == 439,
            "Attempt #1 should pick sole inner candidate (645,439), got (" + bx + "," + by + ")");
        cap.TrackLayerServiceRequest(1000, barracksPlan, buildings, &hud, bx, by);
        // Native refuses (645,439) -> observed at tick 1020.
        cap.ObserveLayerServiceAttempts(1020, buildings, &hud);
        RequireIL(!cap.IsLayerSiteBlacklisted("barracks", 645, 439),
            "single transient refusal should cool down before permanent blacklist");

        // During 600-tick cooldown (tick 1200): does not prematurely bypass or retry (645,439).
        cap.layerPlacementTick = 1200;
        bx = home.X; by = home.Y;
        RequireIL(!cap.LayerPlacement(barracksPlan, buildings, ref bx, ref by),
            "sole inner candidate should wait through its transient cooldown before retry #2");

        // Attempt #2 at tick 1620 retries (645,439) once more.
        cap.layerPlacementTick = 1620;
        bx = home.X; by = home.Y;
        RequireIL(cap.LayerPlacement(barracksPlan, buildings, ref bx, ref by) && bx == 645 && by == 439,
            "Attempt #2 after cooldown should retry (645,439), got (" + bx + "," + by + ")");
        cap.TrackLayerServiceRequest(1620, barracksPlan, buildings, &hud, bx, by);
        // Native refuses (645,439) a SECOND time at tick 1640 -> PERMANENTLY BLACKLISTED!
        cap.ObserveLayerServiceAttempts(1640, buildings, &hud);
        RequireIL(cap.IsLayerSiteBlacklisted("barracks", 645, 439),
            "(645,439) must be permanently blacklisted after 2 consecutive native refusals");

        // Next placement at tick 1840 (and even 20,000 ticks later!) MUST NEVER retry (645,439) and MUST
        // fall back cleanly to a validated exterior site outside InnerLayer while keeping Stockpile #2 clear!
        cap.layerPlacementTick = 1840;
        bx = home.X; by = home.Y;
        RequireIL(cap.LayerPlacement(barracksPlan, buildings, ref bx, ref by),
            "StoneBarracks must fall back to exterior site once sole inner candidate (645,439) is blacklisted");
        RequireIL(!(bx == 645 && by == 439) && !tier1.ContainsInterior(bx, by, 4),
            "expected exterior StoneBarracks fallback outside InnerLayer, got (" + bx + "," + by + ")");
        RequireIL(!cap.StockpileExpansionBlocked(StoneBarracks, bx, by, buildings),
            "exterior StoneBarracks fallback (" + bx + "," + by + ") encroached on Stockpile #2 expansion pad");
        RequireIL(!tier1.BlocksGateOutlet(bx, by, true),
            "exterior StoneBarracks fallback (" + bx + "," + by + ") blocked an InnerLayer gate outlet");
        string why;
        var own = buildings.Where(b => b.Owner == 1).ToList();
        RequireIL(cap.EstatePlacement(barracksPlan, own, buildings, bx, by, read(bx, by), out why),
            "exterior StoneBarracks fallback (" + bx + "," + by + ") failed EstatePlacement: " + why);

        // Verify (645,439) stays permanently blacklisted even 20,000 ticks later!
        cap.layerPlacementTick = 25000;
        RequireIL(cap.IsLayerSiteRejected("barracks", 645, 439),
            "blacklisted (645,439) must never expire back into a 3,600-tick retry loop");

        // Place the fallback StoneBarracks onto the map and verify:
        // (1) Stockpile #2 still expands onto East pad (668,452),
        // (2) LayerGoal returns 1 (no duplicate barracks spam),
        // (3) OptionalDefenseFunded unblocks for heavy defenses too!
        var builtBarracks = new Building { Id = nextId++, Owner = 1, Type = StoneBarracks, X = bx - 3, Y = by - 3 };
        buildings.Add(builtBarracks);
        own.Add(builtBarracks);
        PaintILBlock(tiles, builtBarracks.Id, bx - 3, bx + 2, by - 3, by + 2, H);
        int spx, spy;
        RequireIL(cap.SelectStockpileExpansionSite(own, buildings, 2000, out spx, out spy) && spx == 668 && spy == 452,
            "Stockpile #2 East pad (668,452) must remain clear after exterior StoneBarracks placement");
        RequireIL(cap.LayerGoal(barracksPlan, 1, own) == 1,
            "LayerGoal must not spawn duplicate StoneBarracks once exterior fallback stands");
        RequireIL(cap.LayerOptionalDefenseFunded(&hud, buildings),
            "OptionalDefenseFunded must unblock once fallback StoneBarracks is standing");
        RequireIL(cap.LayerDefenseSiteFunded(new Site { Mapper = SquareTowerMapper, X = 636, Y = 430 }, &hud, buildings),
            "SquareTower artillery defense must unblock once fallback StoneBarracks stands");

        // Verify FindInitialRecruitSite + SurveyFrontierSettlement ACTUAL retry sequence:
        // attempt #1 picks (645,439) -> refusal #1 cools down (tick 2160 returns null, NO premature
        // 1-refusal exterior fallback!) -> after cooldown expires at tick 3300, attempt #2 retries
        // (645,439) -> refusal #2 blacklists (645,439) -> tick 3400 cleanly falls back outside InnerLayer!
        OpeningOrderSink initSink;
        var initCap = CreateILCaptain(home, enemy, read, tier1, out initSink);
        initCap.layerCapacity[tier1] = new List<TeamEnclosure.CapacitySite> {
            new TeamEnclosure.CapacitySite { Purpose = "stockpile", X = 661, Y = 450, Size = 6 },
            new TeamEnclosure.CapacitySite { Purpose = "barracks", X = 645, Y = 439, Size = 6 }
        };
        initCap.nextWildlifeSurvey = int.MaxValue;
        initCap.nextSettlementLog = int.MaxValue;
        initCap.layerPlacementTick = 2000;
        var initSite1 = initCap.FindInitialRecruitSite(barracksPlan, 2000, 22, own, buildings);
        RequireIL(initSite1 != null && initSite1.X == 645 && initSite1.Y == 439,
            "initial FindInitialRecruitSite should try sole inner pad (645,439) first");
        // Refusal #1 at native 2080 via SurveyFrontierSettlement.
        initCap.settlementRequests[StoneBarracks] = new SettlementRequest {
            X = 645, Y = 439, Expires = 2080, InitialRecruit = true, Name = barracksPlan.Name,
            ServiceName = barracksPlan.Building.Name, Existing = new HashSet<uint>()
        };
        var initHud = new E.PlayStateReturnData { game_time = 2080, gold = 1600, total_food = 80, population = 48 };
        initCap.SurveyFrontierSettlement(2080, &initHud, null, own);
        RequireIL(!initCap.IsLayerSiteBlacklisted("barracks", 645, 439),
            "single InitialRecruit refusal must not blacklist (645,439) prematurely");
        // Tick 2160 (still cooling down after 1st refusal): must wait instead of early exterior fallback!
        initCap.layerPlacementTick = 2160;
        var initCooling = initCap.FindInitialRecruitSite(barracksPlan, 2160, 22, own, buildings);
        RequireIL(initCooling == null,
            "FindInitialRecruitSite must wait through 1st-refusal cooldown instead of falling back early (got " +
            (initCooling == null ? "null" : initCooling.X + "," + initCooling.Y) + ")");
        // Tick 3300 (cooldown expired): actual retry #2 MUST re-select (645,439)!
        initCap.layerPlacementTick = 3300;
        var initSite2 = initCap.FindInitialRecruitSite(barracksPlan, 3300, 22, own, buildings);
        RequireIL(initSite2 != null && initSite2.X == 645 && initSite2.Y == 439,
            "FindInitialRecruitSite retry #2 after cooldown must retry (645,439), got " +
            (initSite2 == null ? "null" : initSite2.X + "," + initSite2.Y));
        // Refusal #2 at native 3380 -> permanently blacklists (645,439).
        initCap.settlementRequests[StoneBarracks] = new SettlementRequest {
            X = initSite2.X, Y = initSite2.Y, Expires = 3380, InitialRecruit = true, Name = barracksPlan.Name,
            ServiceName = barracksPlan.Building.Name, Existing = new HashSet<uint>()
        };
        initHud.game_time = 3380;
        initCap.SurveyFrontierSettlement(3380, &initHud, null, own);
        RequireIL(initCap.IsLayerSiteBlacklisted("barracks", 645, 439),
            "SurveyFrontierSettlement InitialRecruit timeouts must permanently blacklist (645,439)");
        initCap.layerPlacementTick = 3400;
        var initFallback = initCap.FindInitialRecruitSite(barracksPlan, 3400, 22, own, buildings);
        RequireIL(initFallback != null && !(initFallback.X == 645 && initFallback.Y == 439) &&
            !tier1.ContainsInterior(initFallback.X, initFallback.Y, 4),
            "FindInitialRecruitSite must fall back outside InnerLayer once (645,439) is blacklisted");

        // Verify QA Finding #1: if sole inner pad (645,439) clears the 4-tile ClearCursor envelope but
        // fails EstatePlacement at offsets 5-6 (blocking (650,439), (645,444), (650,444)), LayerPlacement
        // must screen EstatePlacement during enumeration and advance immediately to a valid exterior pad
        // instead of looping on (645,439) forever without submitting an order!
        var approachTiles = new Dictionary<int, E.LogicDebugInfo>(tiles);
        foreach (var blocker in new[] { new[] { 650, 439 }, new[] { 645, 444 }, new[] { 650, 444 } }) {
            approachTiles[ILKey(blocker[0], blocker[1])] = new E.LogicDebugInfo {
                structure_layer = 778, path_connection_layer = 1, path_linkage_layer = 0,
                height_layer = H, default_height_layer = H, logic_layer = 0x8000
            };
        }
        Func<int, int, E.LogicDebugInfo> approachRead = (x, y) => {
            E.LogicDebugInfo t;
            return approachTiles.TryGetValue(ILKey(x, y), out t) ? t : ILGround(H);
        };
        OpeningOrderSink approachSink;
        var approachCap = CreateILCaptain(home, enemy, approachRead, tier1, out approachSink);
        approachCap.layerCapacity[tier1] = new List<TeamEnclosure.CapacitySite> {
            new TeamEnclosure.CapacitySite { Purpose = "stockpile", X = 661, Y = 450, Size = 6 },
            new TeamEnclosure.CapacitySite { Purpose = "barracks", X = 645, Y = 439, Size = 6 }
        };
        approachCap.layerPlacementTick = 1000;
        int ax = home.X, ay = home.Y;
        RequireIL(approachCap.LayerPlacement(barracksPlan, buildings, ref ax, ref ay),
            "LayerPlacement must not stall when sole inner pad fails EstatePlacement approach checks");
        RequireIL(!(ax == 645 && ay == 439) && !tier1.ContainsInterior(ax, ay, 4),
            "when sole inner pad (645,439) fails EstateApproach at offsets 5-6, must advance to exterior fallback, got (" + ax + "," + ay + ")");
        string approachWhy;
        RequireIL(approachCap.EstatePlacement(barracksPlan, own, buildings, ax, ay, approachRead(ax, ay), out approachWhy),
            "selected fallback (" + ax + "," + ay + ") must satisfy EstatePlacement: " + approachWhy);

        // Verify Standards readback alignment: ObserveLayerServiceAttempts waits while settlementRequests
        // is still awaiting its 80-native-tick serial window, recognizes a reused slot Id with a new Serial,
        // and clears the per-cursor refusal tally on successful readback so a later rebuild does not
        // blacklist on one fresh refusal.
        OpeningOrderSink rbSink;
        var rbCap = CreateILCaptain(home, enemy, read, tier1, out rbSink);
        var rbBuildings = new List<Building>(buildings);
        rbCap.RecordLayerServiceRefusal("barracks", 645, 439, 900); // 1 prior transient refusal at (645,439)
        rbCap.TrackLayerServiceRequest(1000, barracksPlan, rbBuildings, &hud, 645, 439);
        rbCap.settlementRequests[StoneBarracks] = new SettlementRequest {
            X = 645, Y = 439, Expires = 1080, Name = barracksPlan.Name,
            ServiceName = barracksPlan.Building.Name, Existing = new HashSet<uint>()
        };
        rbCap.ObserveLayerServiceAttempts(1025, rbBuildings, &hud);
        RequireIL(rbCap.LayerServiceRefusalCount("barracks") == 1 && rbCap.layerServiceAttempts.Count == 1,
            "ObserveLayerServiceAttempts must wait while settlementRequests is still awaiting native confirmation");
        // New building arrives reusing an existing slot Id (home.Id = 1) with a fresh Serial -> must count as seen
        // and reset the per-cursor refusal tally at (645,439)!
        rbCap.settlementRequests.Remove(StoneBarracks);
        rbBuildings.Add(new Building { Id = 1, Serial = 99999u, Owner = 1, Type = StoneBarracks, X = 645, Y = 439 });
        rbCap.ObserveLayerServiceAttempts(1050, rbBuildings, &hud);
        RequireIL(rbCap.LayerServiceRefusalCount("barracks") == 0 && rbCap.layerServiceAttempts.Count == 0,
            "ObserveLayerServiceAttempts must recognize a newly built structure with a reused slot Id and fresh Serial");
        // If that building later falls and (645,439) sees ONE fresh refusal, it must NOT immediately blacklist!
        rbCap.RecordLayerServiceRefusal("barracks", 645, 439, 5000);
        RequireIL(!rbCap.IsLayerSiteBlacklisted("barracks", 645, 439),
            "successful placement at (645,439) must clear its prior per-cursor refusal tally");

        // Also verify Tier 2 preference: when Tier 2 (ringStage == 2) exists and (645,439) is blacklisted,
        // StoneBarracks falls back INSIDE Tier 2 (shared) first!
        buildings.Remove(builtBarracks);
        own.Remove(builtBarracks);
        for (int px = bx - 3; px <= bx + 2; px++)
            for (int py = by - 3; py <= by + 2; py++)
                tiles.Remove(ILKey(px, py));
        var tier2 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, tier1, 2);
        RequireIL(tier2 != null, "Tier 2 plan should succeed for Tier-2 barracks fallback check");
        cap.previousPerimeters.Add(tier1);
        cap.shared = tier2;
        cap.ringStage = 2;
        cap.layerPlacementTick = 3000;
        int t2x = home.X, t2y = home.Y;
        RequireIL(cap.LayerPlacement(barracksPlan, buildings, ref t2x, ref t2y),
            "StoneBarracks must fall back cleanly into Tier 2 when InnerLayer is blacklisted");
        RequireIL(tier2.ContainsInterior(t2x, t2y, 4) && !tier1.ContainsInterior(t2x, t2y, 0),
            "Tier-2 StoneBarracks fallback (" + t2x + "," + t2y + ") should land inside Tier 2 outside InnerLayer; " +
            "t1Bounds=" + tier1.Sites.Min(s=>s.X) + ".." + tier1.Sites.Max(s=>s.X) + "," + tier1.Sites.Min(s=>s.Y) + ".." + tier1.Sites.Max(s=>s.Y) +
            " t2Bounds=" + tier2.Sites.Min(s=>s.X) + ".." + tier2.Sites.Max(s=>s.X) + "," + tier2.Sites.Min(s=>s.Y) + ".." + tier2.Sites.Max(s=>s.Y) +
            " t2Slots=" + string.Join(" ", cap.LayerSlots(tier2, buildings, 2).Select(p => p.X + "," + p.Y).ToArray()));
        RequireIL(!cap.StockpileExpansionBlocked(StoneBarracks, t2x, t2y, buildings) &&
            !tier1.BlocksGateOutlet(t2x, t2y, true) && !tier2.BlocksGateOutlet(t2x, t2y, true),
            "Tier-2 StoneBarracks fallback must honor Stockpile #2 and all Tier 1/Tier 2 gate outlets");

        // Also verify Tier 2 fallback rejects a disconnected Tier 2 shelf (Finding #2: both fallback tiers
        // must require a verified footprint-to-keep ground route!).
        var t2DiscTiles = new Dictionary<int, E.LogicDebugInfo>(tiles);
        var t2DiscBuildings = new List<Building>(buildings);
        var t2DiscRing = TeamEnclosure.Layered(new List<Building> { home }, enemy, t2DiscBuildings, read, tier1, 2);
        RequireIL(t2DiscRing != null, "Tier 2 plan should succeed for disconnected Tier-2 route check");
        // Seal every InnerLayer gate with an impassable terrain barrier so Tier 2 interior is
        // completely cut off from the keep's ground component!
        var t2Impassable = new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0, height_layer = H, default_height_layer = H, logic_layer = 0x0080
        };
        foreach (var g in tier1.Sites.Where(s => IsStoneGateMapper(s.Mapper))) {
            for (int dx = -4; dx <= 4; dx++)
                for (int dy = -4; dy <= 4; dy++)
                    t2DiscTiles[ILKey(g.X + dx, g.Y + dy)] = t2Impassable;
        }
        Func<int, int, E.LogicDebugInfo> t2DiscRead = (x, y) => {
            E.LogicDebugInfo t;
            return t2DiscTiles.TryGetValue(ILKey(x, y), out t) ? t : ILGround(H);
        };
        OpeningOrderSink t2DiscSink;
        var t2DiscCap = CreateILCaptain(home, enemy, t2DiscRead, tier2, out t2DiscSink);
        t2DiscCap.previousPerimeters.Add(tier1);
        t2DiscCap.ringStage = 2;
        t2DiscCap.layerCapacity[tier1] = new List<TeamEnclosure.CapacitySite> {
            new TeamEnclosure.CapacitySite { Purpose = "stockpile", X = 661, Y = 450, Size = 6 },
            new TeamEnclosure.CapacitySite { Purpose = "barracks", X = 645, Y = 439, Size = 6 }
        };
        t2DiscCap.RecordLayerServiceRefusal("barracks", 645, 439, 1000);
        t2DiscCap.RecordLayerServiceRefusal("barracks", 645, 439, 1620);
        t2DiscCap.layerPlacementTick = 3000;
        int td2x = home.X, td2y = home.Y;
        RequireIL(!t2DiscCap.LayerPlacement(barracksPlan, t2DiscBuildings, ref td2x, ref td2y),
            "Tier-2 fallback must REJECT disconnected Tier-2 pads when gates to Tier 2 are impassable (got " + td2x + "," + td2y + ")");
    }

    private static void CheckCompactRadius13InnerLayerGranaryMarketAndCoreFallback()
    {
        // Reproduce f1ac6a08 (Bow Ridge / Border Patrol): compact radius-13 InnerLayer leaves ZERO 9x9
        // ClearCursor pads inside ContainsInterior(sx, sy, 4), and LayerSlots holds only stockpile.
        // Verify granary, market, armoury, barracks, and fletcher ALL cleanly fall back to validated
        // exterior/keep-approach pads instead of failing 51x-55x and bricking the economy!
        const int H = 8;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 300, Y = 300 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 300 };
        PaintILKeepAndDoors(tiles, buildings, home, H);
        buildings.Add(enemy);

        // Place initial campground + stockpile inside the compact radius-13 InnerLayer beside the keep,
        // and reserve the NW corner (matching a real corner tower/terrain obstruction on Bow Ridge / Border Patrol)
        // so literally 0 inner 9x9 ClearCursor pads fit inside ContainsInterior(sx, sy, 4).
        var campground = new Building { Id = 55, Owner = 1, Type = 55, X = 300, Y = 308 };
        buildings.Add(campground);
        PaintILBlock(tiles, campground.Id, 300, 306, 308, 312, H);
        tiles[ILKey(295, 295)] = new E.LogicDebugInfo {
            structure_layer = 0, path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = H, default_height_layer = H, logic_layer = 0x1000, organism_layer = 1
        };
        int[][] quads = { new[] { 307, 301 }, new[] { 310, 301 }, new[] { 307, 304 }, new[] { 310, 304 } };
        for (int q = 0; q < quads.Length; q++) {
            var sp = new Building { Id = 100 + q, Owner = 1, Type = Stockpile, X = quads[q][0], Y = quads[q][1] };
            buildings.Add(sp);
            PaintILBlock(tiles, sp.Id, sp.X, sp.X + 1, sp.Y, sp.Y + 1, H);
        }

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(ILKey(x, y), out t) ? t : ILGround(H);
        };

        var compactInner = BuildCompactRadius13Enclosure(home, enemy, buildings, read);
        OpeningOrderSink sink;
        var cap = CreateILCaptain(home, enemy, read, compactInner, out sink);
        var slots = cap.LayerSlots(compactInner, buildings, 1);
        RequireIL(slots.Count == 1 && slots[0].Purpose == "stockpile",
            "compact radius-13 fixture must mirror Bow Ridge / Border Patrol with only stockpile in LayerSlots (got " + slots.Count + ")");

        // Confirm literally ZERO 9x9 ClearCursor pads exist inside compactInner.ContainsInterior(sx, sy, 4)!
        int innerClearCount = 0;
        for (int sx = 287; sx <= 313; sx++) {
            for (int sy = 287; sy <= 313; sy++) {
                string r;
                if (compactInner.ContainsInterior(sx, sy, 4) &&
                    CastleServicePolicy.ClearCursor(sx, sy, read, (px, py) => compactInner.Reserved(px, py), out r))
                    innerClearCount++;
            }
        }
        RequireIL(innerClearCount == 0,
            "compact radius-13 fixture must have 0 inner 9x9 ClearCursor pads (got " + innerClearCount + ")");

        // Sequentially place granary, market, armoury, barracks, and fletcher -> ALL must succeed via
        // exterior/keep-approach fallback, pass EstatePlacement, stay clear of walls/gates/Stockpile #2,
        // and not trigger duplicate spam from LayerGoal!
        var own = buildings.Where(b => b.Owner == 1).ToList();
        int nextId = 500;
        var placedCoords = new List<Tuple<string, int, int>>();
        foreach (string name in new[] { "granary", "market", "armoury", "barracks", "fletcher" }) {
            var plan = new Plan(name, 1, 24);
            cap.layerPlacementTick = 300 + nextId;
            int sx = home.X, sy = home.Y;
            RequireIL(cap.LayerPlacement(plan, buildings, ref sx, ref sy),
                "compact radius-13 InnerLayer bricked core service '" + name + "' instead of falling back to exterior");
            RequireIL(!compactInner.ContainsInterior(sx, sy, 4),
                "service '" + name + "' should place on exterior/keep-approach pad, got (" + sx + "," + sy + ")");
            RequireIL(!compactInner.BlocksGateOutlet(sx, sy, true),
                "exterior fallback for '" + name + "' at (" + sx + "," + sy + ") blocked a gate outlet");
            RequireIL(!cap.StockpileExpansionBlocked(plan.Type, sx, sy, buildings),
                "exterior fallback for '" + name + "' at (" + sx + "," + sy + ") encroached on Stockpile #2 reserve");
            string why;
            RequireIL(cap.EstatePlacement(plan, own, buildings, sx, sy, read(sx, sy), out why),
                "exterior fallback for '" + name + "' at (" + sx + "," + sy + ") failed EstatePlacement: " + why);

            var built = new Building { Id = nextId++, Owner = 1, Type = plan.Type, X = sx - 2, Y = sy - 2 };
            buildings.Add(built);
            own.Add(built);
            PaintILBlock(tiles, built.Id, sx - 2, sx + 2, sy - 2, sy + 2, H);
            placedCoords.Add(Tuple.Create(name, sx, sy));
            if (name != "fletcher") {
                RequireIL(cap.LayerGoal(plan, 1, own) == 1,
                    "LayerGoal must stay at ordinary=1 after exterior fallback '" + name + "' is built");
            }
        }
        RequireIL(placedCoords.Select(c => ILKey(c.Item2, c.Item3)).Distinct().Count() == 5,
            "all five core/service fallback placements must occupy distinct clear exterior pads");

        // Verify QA Finding #2 (Disconnected shelf rejection + wide keep-connected exterior route):
        // Separate an exterior shelf at (324, 284)/(324, 288) from the compact ring's keep component
        // with an impassable terrain barrier (path_connection_layer == 0).
        var discTiles = new Dictionary<int, E.LogicDebugInfo>();
        var discBuildings = new List<Building>();
        PaintILKeepAndDoors(discTiles, discBuildings, home, H);
        discBuildings.Add(enemy);
        discBuildings.Add(campground);
        PaintILBlock(discTiles, campground.Id, 300, 306, 308, 312, H);
        discTiles[ILKey(295, 295)] = new E.LogicDebugInfo {
            structure_layer = 0, path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = H, default_height_layer = H, logic_layer = 0x1000, organism_layer = 1
        };
        for (int q = 0; q < quads.Length; q++) {
            var sp = new Building { Id = 100 + q, Owner = 1, Type = Stockpile, X = quads[q][0], Y = quads[q][1] };
            discBuildings.Add(sp);
            PaintILBlock(discTiles, sp.Id, sp.X, sp.X + 1, sp.Y, sp.Y + 1, H);
        }
        // Paint impassable ring surrounding compactInner [286..314, 286..314] so ONLY the inner
        // component is reachable from the keep, while the exterior shelf around (324,284)-(324,288) is dry
        // and flat but completely disconnected from the keep!
        var impassable = new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0, height_layer = H, default_height_layer = H, logic_layer = 0x0080
        };
        for (int px = 284; px <= 316; px++) {
            for (int py = 284; py <= 316; py++) {
                if (px >= 287 && px <= 313 && py >= 287 && py <= 313) continue;
                discTiles[ILKey(px, py)] = impassable;
            }
        }
        Func<int, int, E.LogicDebugInfo> discRead = (x, y) => {
            E.LogicDebugInfo t;
            return discTiles.TryGetValue(ILKey(x, y), out t) ? t : ILGround(H);
        };
        var discInner = BuildCompactRadius13Enclosure(home, enemy, discBuildings, discRead);
        OpeningOrderSink discSink;
        var discCap = CreateILCaptain(home, enemy, discRead, discInner, out discSink);
        discCap.layerPlacementTick = 400;
        var granPlan = new Plan("granary", 1, 24);
        int dx0 = home.X, dy0 = home.Y;
        RequireIL(!discCap.LayerPlacement(granPlan, discBuildings, ref dx0, ref dy0),
            "exterior fallback must REJECT disconnected exterior shelf (got " + dx0 + "," + dy0 + ")");

        // Now carve a narrow connected dry land bridge heading north past boundary+12 (y <= 274)
        // to a connected exterior meadow around (303, 254), while keeping the closer East shelf
        // around (324, 284) disconnected behind impassable terrain!
        for (int py = 262; py <= 286; py++) {
            for (int px = 301; px <= 305; px++) discTiles.Remove(ILKey(px, py));
        }
        // Keep the rest of the perimeter disconnected between y=262..286 except the northern bridge,
        // and isolate the east shelf (x >= 314) completely past the entire wide-route BFS window (y=180..420)!
        for (int py = 180; py <= 420; py++)
            for (int px = 314; px <= 316; px++)
                discTiles[ILKey(px, py)] = impassable;
        // Also seal the west/south exterior outside the bridge (y >= 262, x <= 300 or x >= 306) so the
        // ONLY connected exterior pad lies beyond compactInner.boundary + 12 (y < 274, requiring wide route search)!
        for (int px = 180; px <= 313; px++) {
            for (int py = 262; py <= 286; py++) {
                if (px >= 301 && px <= 305) continue;
                discTiles[ILKey(px, py)] = impassable;
            }
        }
        for (int px = 180; px <= 313; px++)
            for (int py = 287; py <= 420; py++)
                if (!(px >= 287 && px <= 313 && py >= 287 && py <= 313))
                    discTiles[ILKey(px, py)] = impassable;

        OpeningOrderSink wideSink;
        var wideCap = CreateILCaptain(home, enemy, discRead, discInner, out wideSink);
        wideCap.layerPlacementTick = 500;
        int wx = home.X, wy = home.Y;
        RequireIL(wideCap.LayerPlacement(granPlan, discBuildings, ref wx, ref wy),
            "wider keep-route search must reach a connected exterior pad beyond boundary+12");
        RequireIL(wx < 314 && wy <= 261,
            "connected wide exterior fallback must land on the connected northern meadow (x<314, y<=261), not disconnected east shelf (" + wx + "," + wy + ")");
        var wideRoutes = discInner.SurveyGroundRoutes(discBuildings, discRead, null, 68).Cells;
        RequireIL(ServiceFootprintTouchesRoute(wx, wy, wideRoutes),
            "selected wide exterior pad (" + wx + "," + wy + ") must touch the verified keep route component");

        // Verify Round 2 QA Finding (Bram & Gideon): shared two-keep Tier 2 enclosure where a wall line
        // + closed worker gate splits the 12-tile survey so the larger allied component wins unfiltered
        // SurveyGroundRoutes. Both normal service fallback (granary/market) and Copper FindInitialRecruitSite
        // (StoneBarracks) must route from the acting keep (reconnecting detour AND separate components)
        // while never crossing into an unreachable ally-only component!
        CheckSharedEnclosureActingKeepFallbackAndRecruiting();
    }

    private static void CheckSharedEnclosureActingKeepFallbackAndRecruiting()
    {
        const int H = 8;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 300, Y = 300 };
        var ally = new Building { Id = 3, Owner = 3, Type = 41, X = 355, Y = 300 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 560, Y = 300 };
        PaintILKeepAndDoors(tiles, buildings, home, H);
        PaintILKeepAndDoors(tiles, buildings, ally, H);
        buildings.Add(enemy);

        var campground = new Building { Id = 55, Owner = 1, Type = 55, X = 300, Y = 308 };
        buildings.Add(campground);
        PaintILBlock(tiles, campground.Id, 300, 306, 308, 312, H);
        tiles[ILKey(295, 295)] = new E.LogicDebugInfo {
            structure_layer = 0, path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = H, default_height_layer = H, logic_layer = 0x1000, organism_layer = 1
        };
        int[][] quads = { new[] { 307, 301 }, new[] { 310, 301 }, new[] { 307, 304 }, new[] { 310, 304 } };
        for (int q = 0; q < quads.Length; q++) {
            var sp = new Building { Id = 100 + q, Owner = 1, Type = Stockpile, X = quads[q][0], Y = quads[q][1] };
            buildings.Add(sp);
            PaintILBlock(tiles, sp.Id, sp.X, sp.X + 1, sp.Y, sp.Y + 1, H);
        }

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(ILKey(x, y), out t) ? t : ILGround(H);
        };
        var compactInner = BuildCompactRadius13Enclosure(home, enemy, buildings, read);
        var sharedTier2 = TeamEnclosure.Layered(new List<Building> { home, ally }, enemy, buildings, read, null, 2);
        RequireIL(sharedTier2 != null, "shared two-keep Tier 2 plan failed in acting-keep fallback fixture");

        // Model an observed wall line at x = 322, y = 238..362 with an allied worker gate at (322, 298).
        var dividerGate = new Building { Id = 600, Owner = 3, Type = 46, X = 320, Y = 296 };
        buildings.Add(dividerGate);
        for (int py = 238; py <= 362; py++) {
            if (Math.Abs(py - 298) <= 2) continue;
            tiles[ILKey(322, py)] = ILWall(H, 3);
        }
        for (int dx = -2; dx <= 2; dx++) {
            for (int dy = -2; dy <= 2; dy++) {
                bool passage = dy == 0;
                tiles[ILKey(322 + dx, 298 + dy)] = new E.LogicDebugInfo {
                    structure_layer = dividerGate.Id,
                    path_connection_layer = 1,
                    path_linkage_layer = passage ? (4 | 64) : 0,
                    height_layer = H + 90,
                    default_height_layer = H,
                    wall_gfx_layer = 1,
                    logic_layer = 0x8000
                };
            }
        }

        // Precondition: open gate connects both keeps in 12-tile survey; closing the gate makes the
        // larger ally component win unfiltered SurveyGroundRoutes(..., 12), excluding home (Id = 1)!
        var openSurvey = sharedTier2.SurveyGroundRoutes(buildings, read, null, 12);
        RequireIL(openSurvey.AllKeepsConnected,
            "precondition: open divider gate must connect both allied keeps in narrow survey");
        var closedSurvey = sharedTier2.SurveyGroundRoutes(buildings, read, new[] { dividerGate.Id }, 12);
        RequireIL(!closedSurvey.AllKeepsConnected && !closedSurvey.Seeds.Any(s => s.KeepId == home.Id && s.Reached),
            "precondition: closed divider gate must cause larger ally component to win unfiltered 12-tile survey");
        var wideReconnectSurvey = sharedTier2.SurveyGroundRoutes(buildings, read, new[] { dividerGate.Id }, 68);
        RequireIL(wideReconnectSurvey.AllKeepsConnected,
            "precondition: 68-tile wide survey must reconnect both keeps around the y=238..362 wall");

        // Case 1 (Reconnecting wide detour + closed worker gate):
        // Granary, market (normal service fallback), and Copper StoneBarracks (FindInitialRecruitSite)
        // must ALL succeed cleanly!
        OpeningOrderSink sink1;
        var cap1 = CreateILCaptain(home, enemy, read, sharedTier2, out sink1);
        cap1.alliedLords.Add(3);
        cap1.previousPerimeters.Add(compactInner);
        cap1.ringStage = 2;
        cap1.closedWorkerGates[dividerGate.Id] = new ClosedWorkerGate();
        cap1.layerPlacementTick = 12000;
        var own1 = buildings.Where(b => b.Owner == 1).ToList();

        var granPlan = new Plan("granary", 1, 24);
        var mktPlan = new Plan("market", 1, 24);
        var barracksPlan = new Plan("barracks", 1, 22);
        int gx = home.X, gy = home.Y;
        RequireIL(cap1.LayerPlacement(granPlan, buildings, ref gx, ref gy),
            "shared Tier 2 with closed worker gate must still place granary via acting-keep routes");
        int mx = home.X, my = home.Y;
        RequireIL(cap1.LayerPlacement(mktPlan, buildings, ref mx, ref my),
            "shared Tier 2 with closed worker gate must still place market via acting-keep routes");
        var recSite1 = cap1.FindInitialRecruitSite(barracksPlan, 12000, 22, own1, buildings);
        RequireIL(recSite1 != null,
            "shared Tier 2 with closed worker gate must still find initial Copper StoneBarracks site");

        // Case 1b (Wide-detour-only interior pad): block all buildable pads on home's west side (x <= 321)
        // across the full barrier & valley-search span (170..430) while keeping (325, 272) clear inside home's
        // estate (dist to home=28 < dist to ally=30) so the ONLY valid Tier-2/recruiting pad requires the wide
        // 68-tile detour around y=238..362!
        var detourTiles = new Dictionary<int, E.LogicDebugInfo>(tiles);
        for (int px = 170; px <= 321; px++) {
            for (int py = 170; py <= 430; py++) {
                if (detourTiles.ContainsKey(ILKey(px, py))) continue;
                if (px >= 299 && px <= 307 && py >= 306 && py <= 314) continue; // keep door ingress
                if ((px - 170) % 4 == 0 && (py - 170) % 4 == 0) {
                    detourTiles[ILKey(px, py)] = new E.LogicDebugInfo {
                        structure_layer = 0, path_connection_layer = 1, path_linkage_layer = 255,
                        height_layer = H, default_height_layer = H, logic_layer = 0x1000, organism_layer = 1
                    };
                }
            }
        }
        Func<int, int, E.LogicDebugInfo> detourRead = (x, y) => {
            E.LogicDebugInfo t;
            return detourTiles.TryGetValue(ILKey(x, y), out t) ? t : ILGround(H);
        };
        OpeningOrderSink detourSink;
        var detourCap = CreateILCaptain(home, enemy, detourRead, sharedTier2, out detourSink);
        detourCap.alliedLords.Add(3);
        detourCap.previousPerimeters.Add(compactInner);
        detourCap.ringStage = 2;
        detourCap.closedWorkerGates[dividerGate.Id] = new ClosedWorkerGate();
        detourCap.layerPlacementTick = 13000;
        int dgx = home.X, dgy = home.Y;
        RequireIL(detourCap.LayerPlacement(granPlan, buildings, ref dgx, ref dgy) && dgx > 322,
            "shared Tier 2 must use wide 68-tile detour when only buildable pad is across closed gate (got " + dgx + "," + dgy + ")");
        var detourRec = detourCap.FindInitialRecruitSite(barracksPlan, 13000, 22, own1, buildings);
        RequireIL(detourRec != null && detourRec.X > 322,
            "FindInitialRecruitSite must also verify interior/Tier-2 cursors via wide 68-tile detour");

        // Case 2 (Permanently separate keep components even at margin=68):
        // Extend the x=322 barrier to y=170..430 so no detour exists, leaving home and ally in separate
        // components while unfiltered 68-tile SurveyGroundRoutes STILL picks the larger ally component!
        var splitTiles = new Dictionary<int, E.LogicDebugInfo>(tiles);
        for (int py = 170; py <= 430; py++) {
            if (Math.Abs(py - 298) <= 2) continue;
            splitTiles[ILKey(322, py)] = ILWall(H, 3);
        }
        Func<int, int, E.LogicDebugInfo> splitRead = (x, y) => {
            E.LogicDebugInfo t;
            return splitTiles.TryGetValue(ILKey(x, y), out t) ? t : ILGround(H);
        };
        var splitUnfiltered = sharedTier2.SurveyGroundRoutes(buildings, splitRead, new[] { dividerGate.Id }, 68);
        RequireIL(!splitUnfiltered.AllKeepsConnected && !splitUnfiltered.Seeds.Any(s => s.KeepId == home.Id && s.Reached),
            "precondition: extended barrier must leave home excluded from unfiltered 68-tile survey");

        OpeningOrderSink splitSink;
        var splitCap = CreateILCaptain(home, enemy, splitRead, sharedTier2, out splitSink);
        splitCap.alliedLords.Add(3);
        splitCap.previousPerimeters.Add(compactInner);
        splitCap.ringStage = 2;
        splitCap.closedWorkerGates[dividerGate.Id] = new ClosedWorkerGate();
        splitCap.layerPlacementTick = 15600;
        int sgx = home.X, sgy = home.Y;
        RequireIL(splitCap.LayerPlacement(granPlan, buildings, ref sgx, ref sgy) && sgx < 322,
            "separate keep component must place granary on acting keep's reachable side (x<322), got (" + sgx + "," + sgy + ")");
        var splitRec = splitCap.FindInitialRecruitSite(barracksPlan, 15600, 22, own1, buildings);
        RequireIL(splitRec != null && splitRec.X < 322,
            "separate keep component must place StoneBarracks on acting keep's reachable side (x<322)");

        // Negative control on Case 2: if home's west side (x <= 321) has NO clear buildable pad while
        // the closed wall blocks x >= 322 permanently, BOTH LayerPlacement and FindInitialRecruitSite
        // must reject the unreachable ally side (never accepting disconnected x > 322 pads)!
        var splitBlockedTiles = new Dictionary<int, E.LogicDebugInfo>(detourTiles);
        for (int py = 170; py <= 430; py++) {
            if (Math.Abs(py - 298) <= 2) continue;
            splitBlockedTiles[ILKey(322, py)] = ILWall(H, 3);
        }
        Func<int, int, E.LogicDebugInfo> splitBlockedRead = (x, y) => {
            E.LogicDebugInfo t;
            return splitBlockedTiles.TryGetValue(ILKey(x, y), out t) ? t : ILGround(H);
        };
        OpeningOrderSink sbSink;
        var sbCap = CreateILCaptain(home, enemy, splitBlockedRead, sharedTier2, out sbSink);
        sbCap.alliedLords.Add(3);
        sbCap.previousPerimeters.Add(compactInner);
        sbCap.ringStage = 2;
        sbCap.closedWorkerGates[dividerGate.Id] = new ClosedWorkerGate();
        sbCap.layerPlacementTick = 16000;
        int sbx = home.X, sby = home.Y;
        RequireIL(!sbCap.LayerPlacement(granPlan, buildings, ref sbx, ref sby),
            "permanently cut-off ally side must be rejected when acting keep's side has no pad (got " + sbx + "," + sby + ")");
        RequireIL(sbCap.FindInitialRecruitSite(barracksPlan, 16000, 22, own1, buildings) == null,
            "FindInitialRecruitSite must reject permanently cut-off ally-side pads");
    }

    private static void CheckWoodcutter1StallDoesNotFreezeOpeningEconomy()
    {
        // Reproduce benchmark 718700cc opening freeze:
        // Woodcutter #1 exists and stalls (!timberOutput.Delivered), including losing its worker
        // (CoreVacancies == 1, EssentialVacancies == 1), while Copper holds 63 wood, 1,600g, 50 food,
        // and 24 idle peasants. Woodcutter #2/#3, Stockpile #2, Quarry #1, Ox Tether, EngineersGuild,
        // Orchard, and StoneBarracks MUST NOT freeze; genuinely wood-starved (0 wood) or empty-stockpile
        // states MUST remain gated cleanly!
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 320 };
        OpeningOrderSink sink;
        var cap = CreateILCaptain(home, enemy, (x, y) => ILGround(130), null, out sink);
        cap.SetPeaceMinutes(30);
        cap.counts[Stockpile] = 4;
        cap.counts[Granary] = 1;
        cap.counts[Market] = 1;
        cap.counts[Woodcutter] = 1;
        cap.counts[Orchard] = 1;

        // Case A: Woodcutter #1 lost its worker (assigned=0/1 -> CoreVacancies=1, TimberStaffed=false, !Delivered).
        cap.workforce = new WorkforceBudget();
        cap.workforce.Observe(Woodcutter, 0, 0, 1);
        cap.workforce.Observe(Orchard, 0, 1, 1);
        cap.timberOutput.Observe(4800, 0, false); // !Delivered
        cap.foodOutput.Observe(4800, 20, true);
        cap.foodOutput.Observe(5400, 30, true);

        var hud = new E.PlayStateReturnData {
            game_time = 6000, gold = 1600, total_food = 50, population = 32, housing_cap = 40,
            peasants_available_for_troops = 24
        };
        hud.resources[GoodWood] = 63;
        hud.resources[GoodStone] = 30;

        var woodPlan = new Plan("woodcutter", 11, 60);
        var stockPlan = new Plan("stockpile", 12, 24);
        var quarryPlan = new Plan("quarry", 4, 95);
        var oxPlan = new Plan("ox", 8, 40);
        var engPlan = new Plan("engineers", 1, 24);
        var orchardPlan = new Plan("orchard", 9, 85);
        var barracksPlan = new Plan("barracks", 1, 22);

        RequireIL(!cap.FrontierCoreReady(&hud),
            "precondition: FrontierCoreReady should be false while Woodcutter #1 is unstaffed/undelivered");
        foreach (var p in new[] { woodPlan, stockPlan, quarryPlan, oxPlan, engPlan, orchardPlan, barracksPlan }) {
            RequireIL(cap.EstateBuildReady(p, &hud),
                "Woodcutter #1 stall with 63 wood, 1600g, 24 idle peasants froze EstateBuildReady for " + p.Name);
            RequireIL(cap.WorkforceMayBuild(p, &hud),
                "Woodcutter #1 stall with 24 idle peasants froze WorkforceMayBuild for " + p.Name);
        }

        // Case B: Woodcutter #1 IS staffed (assigned=1/1) but still has 0 native deliveries (!Delivered).
        cap.workforce = new WorkforceBudget();
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Orchard, 0, 1, 1);
        cap.timberOutput.Observe(6600, 0, true); // staffed, still !Delivered
        RequireIL(!cap.FrontierCoreReady(&hud),
            "precondition: FrontierCoreReady should be false while timberOutput.Delivered == false");
        foreach (var p in new[] { woodPlan, stockPlan, quarryPlan, oxPlan, engPlan, orchardPlan, barracksPlan }) {
            RequireIL(cap.EstateBuildReady(p, &hud) && cap.WorkforceMayBuild(p, &hud),
                "staffed-but-undelivered Woodcutter #1 with 63 wood froze " + p.Name);
        }

        // Case C (QA Finding #3): Woodcutter #1 exists and is ASLEEP (WorkforceBudget omits sleeping huts ->
        // FirstFoodOrTimber(Woodcutter) == true while Count(Woodcutter) == 1!). Recovery MUST pass Estate,
        // Workforce, and BuildLoopWoodAffordable!
        cap.workforce = new WorkforceBudget();
        cap.workforce.Observe(Woodcutter, 1, 0, 1); // sleep == 1 -> omitted by WorkforceBudget
        cap.workforce.Observe(Orchard, 0, 1, 1);
        cap.timberOutput.Observe(7000, 0, false);
        RequireIL(cap.workforce.FirstFoodOrTimber(Woodcutter),
            "precondition: asleep Woodcutter #1 leaves FirstFoodOrTimber(Woodcutter) == true");
        RequireIL(cap.EstateBuildReady(woodPlan, &hud) && cap.WorkforceMayBuild(woodPlan, &hud) &&
            BuildLoopWoodAffordable(true, Woodcutter, MapperWoodCost(woodPlan.Building.Mapper), hud.resources[GoodWood]),
            "asleep Woodcutter #1 with 63 wood and 24 idle peasants must not block Woodcutter #2 recovery");

        // Case D (QA Finding #3): Awake undelivered Woodcutter #1 with exact native cost (3 wood) MUST pass
        // EstateBuildReady, WorkforceMayBuild, AND BuildLoopWoodAffordable; < 3 wood (2 or 0) MUST stay gated!
        cap.workforce = new WorkforceBudget();
        cap.workforce.Observe(Woodcutter, 0, 1, 1);
        cap.workforce.Observe(Orchard, 0, 1, 1);
        cap.timberOutput.Observe(7200, 0, true);
        hud.resources[GoodWood] = 3;
        RequireIL(cap.EstateBuildReady(woodPlan, &hud) && cap.WorkforceMayBuild(woodPlan, &hud) &&
            BuildLoopWoodAffordable(true, Woodcutter, MapperWoodCost(woodPlan.Building.Mapper), hud.resources[GoodWood]),
            "awake undelivered Woodcutter #1 must allow Woodcutter #2 recovery at its native 3-wood cost across all gates");
        hud.resources[GoodWood] = 2;
        RequireIL(!cap.EstateBuildReady(woodPlan, &hud) &&
            !BuildLoopWoodAffordable(true, Woodcutter, MapperWoodCost(woodPlan.Building.Mapper), hud.resources[GoodWood]),
            "2 wood (< 3 native cost) must keep Woodcutter #2 gated");

        // Case E (QA Finding #4): Quarry #1 combined opening gates at exact 20 wood while timber delivery is stalled!
        cap.frontierStone = true;
        hud.resources[GoodWood] = 20;
        RequireIL(cap.EstateBuildReady(quarryPlan, &hud) &&
            cap.WorkforceMayBuild(quarryPlan, &hud) &&
            cap.FrontierBuildAllowed(quarryPlan, &hud) &&
            cap.StoneIndustryAffordable(quarryPlan, &hud) &&
            BuildLoopWoodAffordable(true, Quarry, MapperWoodCost(quarryPlan.Building.Mapper), hud.resources[GoodWood]) &&
            EarlyQuarryBuildPriority(true, true, Quarry, 1, 1, 4, 1, 1, 0, 0, hud.resources[GoodWood], hud.peasants_available_for_troops, 6000, 0) == 0,
            "Quarry #1 must pass ALL combined opening gates (estate/workforce/frontier/industry/build-loop/priority) at exact 20 wood during stalled timber startup");
        hud.resources[GoodWood] = 19;
        RequireIL(!cap.EstateBuildReady(quarryPlan, &hud) && !cap.StoneIndustryAffordable(quarryPlan, &hud),
            "19 wood (< 20 native quarry cost) must keep Quarry #1 gated");

        // Negative 1: Genuinely wood-starved (0 wood, !Delivered) MUST remain gated cleanly!
        hud.resources[GoodWood] = 0;
        foreach (var p in new[] { woodPlan, stockPlan, quarryPlan, oxPlan, engPlan, orchardPlan, barracksPlan }) {
            RequireIL(!cap.EstateBuildReady(p, &hud),
                "genuinely wood-starved (0 wood) estate must keep " + p.Name + " gated");
        }

        // Negative 2: Low wood (15 wood, < 20 safety margin) allows Woodcutter #2 recovery ONLY, keeping
        // Stockpile #2 / Quarry #1 / EngineersGuild / Barracks gated!
        hud.resources[GoodWood] = 15;
        RequireIL(cap.EstateBuildReady(woodPlan, &hud),
            "15 wood should still allow Woodcutter #2 to recover timber output");
        foreach (var p in new[] { stockPlan, quarryPlan, engPlan, barracksPlan }) {
            RequireIL(!cap.EstateBuildReady(p, &hud),
                "low wood (15 < 20) must keep non-woodcutter opening build " + p.Name + " gated");
        }

        // Negative 3: Empty stockpile (counts[Stockpile] == 0) allows Stockpile #1 ONLY and gates all else
        // (including when Woodcutter #1 is asleep)!
        hud.resources[GoodWood] = 63;
        cap.counts[Stockpile] = 0;
        cap.workforce = new WorkforceBudget();
        cap.workforce.Observe(Woodcutter, 1, 0, 1);
        RequireIL(cap.EstateBuildReady(stockPlan, &hud),
            "empty stockpile must still allow building Stockpile #1");
        foreach (var p in new[] { woodPlan, quarryPlan, engPlan, barracksPlan }) {
            RequireIL(!cap.EstateBuildReady(p, &hud),
                "empty stockpile protection must gate " + p.Name + " even with asleep Woodcutter #1");
        }
        cap.counts[Stockpile] = 4;

        // Negative 4: Zero idle peasants blocks worker-needing builds cleanly!
        hud.peasants_available_for_troops = 0;
        foreach (var p in new[] { woodPlan, quarryPlan, engPlan, barracksPlan }) {
            RequireIL(!cap.EstateBuildReady(p, &hud),
                "zero idle peasants must gate " + p.Name + " during timber startup");
        }
    }

    private static void CheckEarlyQuarryPriorityPreWallStoneSellAndTowersFirstOpening()
    {
        // 1. Early Quarry #1 + Ox Tether (+ Quarry #2) prioritization & immediate OxTether supply goal.
        RequireIL(EarlyQuarryBuildPriority(true, true, Quarry, 0, 1, 4, 1, 1, 0, 0, 20, 5, 500, 0) == 2,
            "Quarry #1 must wait until Granary/Market/Stockpile/Woodcutter/food basics exist");
        RequireIL(EarlyQuarryBuildPriority(true, true, Quarry, 1, 1, 4, 1, 1, 0, 0, 20, 5, 500, 0) == 0,
            "Quarry #1 should receive top early priority once basics, 20 wood, and 5 idle peasants are ready");
        RequireIL(EarlyQuarryBuildPriority(true, true, OxTether, 1, 1, 4, 1, 1, 1, 0, 5, 3, 600, 0) == 0,
            "Ox Tether #1/#2 for standing Quarry #1 should receive top early priority immediately");
        RequireIL(EarlyQuarryBuildPriority(true, true, Quarry, 1, 1, 4, 2, 2, 1, 1, 25, 5, 900, 0) == 1,
            "Quarry #2 should receive elevated early priority once Quarry #1 + Ox Tether + 2 wood/food exist");
        RequireIL(EarlyQuarryBuildPriority(true, false, Quarry, 1, 1, 4, 1, 1, 0, 0, 40, 10, 500, 0) == 2,
            "maps without stone deposits must not boost Quarry priority");

        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 320 };
        OpeningOrderSink sink;
        var cap = CreateILCaptain(home, enemy, (x, y) => ILGround(130), null, out sink);
        cap.frontierStone = true;
        cap.frontierQuarryGoal = 0;
        cap.frontierOxGoal = 0;
        cap.counts[Quarry] = 1;
        RequireIL(cap.FrontierSupplyGoal(new Plan("quarry", 4, 95), 4) >= 1,
            "FrontierSupplyGoal should enable Quarry #1 immediately on stone maps");
        RequireIL(cap.FrontierSupplyGoal(new Plan("ox", 8, 40), 8) >= 3,
            "FrontierSupplyGoal should immediately supply Ox Tethers once Quarry #1 stands without 1,200-tick lag");

        // 2. Pre-seal stone protection while Tier 1 perimeter is unsealed, and 60s pre-ring export floor:
        cap.SetPeaceMinutes(30); // peaceEndClock = 72001
        cap.shared = (TeamEnclosure)FormatterServices.GetUninitializedObject(typeof(TeamEnclosure));
        cap.ringStage = 1;
        cap.enclosed = false;
        cap.counts[Market] = 1;
        cap.counts[Granary] = 1;
        cap.counts[StoneBarracks] = 1;
        cap.frontierStoneTarget = 100;
        cap.ObserveQuarryStoneOutput(8000, 24, 1);
        var tradeHud = new E.PlayStateReturnData {
            game_time = 10000, gold = 600, total_food = 60, population = 32, popularity = 80
        };
        tradeHud.resources[GoodStone] = 45;
        tradeHud.trade_sell_amounts[GoodStone] = 5;
        tradeHud.trade_buy_costs[GoodStone] = 70;
        tradeHud.trade_buy_amounts[GoodStone] = 5;
        RequireIL(!cap.TradeFrontierStone(10000, &tradeHud) && sink.Sold.Count == 0,
            "unsealed Tier 1 perimeter must protect early quarry stone (45s) instead of draining below the 60s curtain-start reserve");

        // Pre-ring (shared == null, ringStage == 0) still protects >= 60s (with barracks) / >= 75s (without barracks)
        // so early quarries can reach CurtainWallStartDeferred's 60-stone threshold before selling excess.
        cap.shared = null;
        cap.ringStage = 0;
        cap.nextStoneTrade = 0;
        tradeHud.resources[GoodStone] = 65;
        RequireIL(cap.TradeFrontierStone(10000, &tradeHud) && sink.Sold.Contains(Enums.Goods.STORED_STONE_BLOCKS),
            "pre-ring early peace with active quarry stone (65s) and 600g may export surplus stone above 60s");

        // Keep barracks + 60-stone curtain-start reserve intact: 60s (with barracks) or 75s (without barracks) must NOT sell.
        sink.Sold.Clear();
        cap.nextStoneTrade = 0;
        tradeHud.resources[GoodStone] = 60;
        RequireIL(!cap.TradeFrontierStone(10400, &tradeHud) && sink.Sold.Count == 0,
            "must retain 60-stone curtain-start reserve before exporting pre-wall stone");
        cap.counts[StoneBarracks] = 0;
        tradeHud.resources[GoodStone] = 75;
        RequireIL(!cap.TradeFrontierStone(10800, &tradeHud) && sink.Sold.Count == 0,
            "must retain extra 15-stone barracks reserve (75s total) before exporting pre-wall stone");
        cap.counts[StoneBarracks] = 1;

        // Once gold >= 1000g (or late peace <= 24000 ticks remaining, or curtain wall started), stop pre-wall
        // export so stone banks smoothly to seal the curtain!
        tradeHud.resources[GoodStone] = 75;
        tradeHud.gold = 1050;
        RequireIL(!cap.TradeFrontierStone(11200, &tradeHud) && sink.Sold.Count == 0,
            "must stop pre-wall stone exports once gold >= 1000 so stone banks to seal the curtain");
        tradeHud.gold = 600;
        tradeHud.game_time = 50000; // 72001 - 50000 = 22001 <= 24000
        RequireIL(!cap.TradeFrontierStone(50000, &tradeHud) && sink.Sold.Count == 0,
            "must stop pre-wall stone exports in the last 24,000 ticks of peace");
        tradeHud.game_time = 10000;
        cap.curtain.Add(new Site { Mapper = WallMapper, X = 630, Y = 448, Confirmed = true });
        RequireIL(!cap.TradeFrontierStone(11600, &tradeHud) && sink.Sold.Count == 0,
            "must stop pre-wall stone exports once curtain wall sealing has started");
        cap.curtain.Clear();

        // QA Finding #5 + Standards: (a) Pre-ring peace with standing Inn, Orchard, Quarry, Barracks must NOT
        // sell at 65s/600g and then rebuy at 60s/635g on successive 300-tick trade windows; (b) stale quarry
        // output (>= QuarryHaulStallTicks = 6000 ticks since last delivery) must NOT export; (c) standing wall
        // observed via layerTerrain (even with Confirmed == false) must stop pre-wall stone export!
        OpeningOrderSink pingSink;
        var pingTiles = new Dictionary<int, E.LogicDebugInfo>();
        Func<int, int, E.LogicDebugInfo> pingRead = (x, y) => {
            E.LogicDebugInfo t;
            return pingTiles.TryGetValue(ILKey(x, y), out t) ? t : ILGround(130);
        };
        var pingCap = CreateILCaptain(home, enemy, pingRead, null, out pingSink); // pre-ring: shared == null, ringStage == 0
        pingCap.SetPeaceMinutes(30); // peaceEndClock = 72001
        pingCap.frontierStone = true;
        pingCap.counts[Market] = 1;
        pingCap.counts[Granary] = 1;
        pingCap.counts[Inn] = 1;
        pingCap.counts[Orchard] = 5;
        pingCap.counts[Quarry] = 1;
        pingCap.counts[StoneBarracks] = 1;
        pingCap.frontierStoneTarget = 100;
        pingCap.workforce.Observe(Woodcutter, 0, 1, 1);
        pingCap.workforce.Observe(Orchard, 0, 1, 1);
        pingCap.timberOutput.Observe(8000, 100, true);
        pingCap.timberOutput.Observe(9000, 110, true);
        pingCap.foodOutput.Observe(8000, 80, true);
        pingCap.foodOutput.Observe(9000, 96, true);
        pingCap.ObserveQuarryStoneOutput(9000, 24, 1);
        var pingHud = new E.PlayStateReturnData {
            game_time = 10000, gold = 600, total_food = 60, population = 32, popularity = 80
        };
        pingHud.resources[GoodStone] = 65;
        pingHud.trade_sell_amounts[GoodStone] = 5;
        pingHud.trade_buy_costs[GoodStone] = 70;
        pingHud.trade_buy_amounts[GoodStone] = 5;
        RequireIL(pingCap.TradeFrontierStone(10000, &pingHud) && pingSink.Sold.Count == 1 && pingSink.Bought.Count == 0,
            "pre-ring active quarry with 65s/600g should export 5 surplus stone");
        pingSink.Sold.Clear(); pingSink.Bought.Clear();
        pingHud.game_time = 10300;
        pingHud.resources[GoodStone] = 60;
        pingHud.gold = 635;
        RequireIL(!pingCap.TradeFrontierStone(10300, &pingHud) && pingSink.Bought.Count == 0 && pingSink.Sold.Count == 0,
            "must NOT rebuy stone at 60s/635g on the next 300-tick window (sell-buy-sell ping-pong)");
        // 10,000 ticks after last quarry delivery (19,000 - 9,000 >= 6,000): stale quarry must NOT export!
        pingSink.Sold.Clear(); pingSink.Bought.Clear();
        pingHud.game_time = 19000;
        pingHud.resources[GoodStone] = 75;
        pingHud.gold = 600;
        pingCap.TradeFrontierStone(19000, &pingHud);
        RequireIL(pingSink.Sold.Count == 0,
            "must NOT export pre-wall stone 10,000 ticks after last quarry delivery");
        // Fresh delivery again, but an unconfirmed curtain wall tile is standing on layerTerrain -> must NOT export!
        pingSink.Sold.Clear(); pingSink.Bought.Clear();
        pingCap.ObserveQuarryStoneOutput(19200, 48, 1);
        pingCap.curtain.Add(new Site { Mapper = WallMapper, X = 630, Y = 448, Confirmed = false });
        pingTiles[ILKey(630, 448)] = ILWall(130);
        pingHud.game_time = 19600;
        pingHud.resources[GoodStone] = 75;
        pingHud.gold = 600;
        pingCap.TradeFrontierStone(19600, &pingHud);
        RequireIL(pingSink.Sold.Count == 0,
            "must observe standing curtain wall via layerTerrain and stop pre-wall stone export");

        // 3. Initial stone -> priority defensive tower (with climbable access) FIRST instead of half-built
        //    unsealed curtain wall fragment!
        const int H = 130;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        PaintILKeepAndDoors(tiles, buildings, home, H);
        buildings.Add(enemy);
        var mktB = new Building { Id = 26, Owner = 1, Type = Market, X = 661, Y = 455 };
        buildings.Add(mktB);
        PaintILBlock(tiles, mktB.Id, 661, 664, 455, 458, H);
        int[][] spQuads = { new[] { 661, 450 }, new[] { 664, 450 }, new[] { 661, 453 }, new[] { 664, 453 } };
        for (int q = 0; q < spQuads.Length; q++) {
            var sp = new Building { Id = 100 + q, Owner = 1, Type = Stockpile, X = spQuads[q][0], Y = spQuads[q][1] };
            buildings.Add(sp);
            PaintILBlock(tiles, sp.Id, sp.X, sp.X + 1, sp.Y, sp.Y + 1, H);
        }
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(ILKey(x, y), out t) ? t : ILGround(H);
        };
        var tier1 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, null, 1);
        RequireIL(tier1 != null, "Tier 1 plan failed in initial-stone towers-first fixture");
        OpeningOrderSink fortSink;
        var fortCap = CreateILCaptain(home, enemy, read, tier1, out fortSink);
        // Owner Opening Rule: initial stone -> priority towers first on 0-peace / short-peace / P1 fortify starts.
        fortCap.SetPeaceMinutes(0);
        fortCap.counts[Market] = 1;
        fortCap.curtain = tier1.Sites.Select(LocalSite).ToList();
        var own = buildings.Where(b => b.Owner == 1).ToList();

        var fortHud = new E.PlayStateReturnData {
            game_time = 2400, gold = 500, total_food = 40, population = 24
        };
        // Initial 35 stone with 0 StoneBarracks (15 stone reserved -> 20 available), 0 Armoury:
        // Step 1 MUST place a LookoutTower (NOT curtain wall or gate!), decoupled from StoneBarracks!
        fortHud.resources[GoodStone] = 35;
        RequireIL(fortCap.BuildCurtain(2400, &fortHud, own, buildings, false),
            "BuildCurtain should build a priority LookoutTower from initial 35 stone even without StoneBarracks");
        RequireIL(fortSink.PlacedMapTools.Count == 1 &&
            fortSink.PlacedMapTools[0].Item1 == Enums.eMappers.MAPPER_TOWER1 &&
            fortSink.BegunMapTools.All(m => m == Enums.eMappers.MAPPER_TOWER1),
            "initial stone must place priority LookoutTower first, not curtain wall/gate");

        // Materialize that 3x3 LookoutTower -> Step 2 MUST place its TowerAccess wall (1 stone)!
        int tx = fortSink.PlacedMapTools[0].Item2, ty = fortSink.PlacedMapTools[0].Item3;
        var builtTower = new Building { Id = 800, Owner = 1, Type = LookoutTower, X = tx - 1, Y = ty - 1 };
        buildings.Add(builtTower); own.Add(builtTower);
        PaintILBlock(tiles, builtTower.Id, tx - 1, tx + 1, ty - 1, ty + 1, H);
        fortSink.PlacedMapTools.Clear(); fortSink.BegunMapTools.Clear();
        fortHud.resources[GoodStone] = 25;
        fortHud.game_time = 2460;
        RequireIL(fortCap.BuildCurtain(2460, &fortHud, own, buildings, false),
            "BuildCurtain should immediately follow priority LookoutTower with its TowerAccess wall");
        RequireIL(fortCap.drawing != null && fortCap.drawing.Mapper == WallMapper && fortCap.drawing.TowerAccess,
            "expected TowerAccess wall for standing LookoutTower, got " + (fortCap.drawing == null ? "null" : fortCap.drawing.Mapper.ToString()));
        var accessWallSite = fortCap.drawing;
        tiles[ILKey(accessWallSite.X, accessWallSite.Y)] = ILWall(H);
        fortCap.drawing = null;

        // Step 3 MUST place its StairMapper (6 stone) to make the tower climbable!
        fortHud.resources[GoodStone] = 24;
        fortHud.game_time = 2520;
        RequireIL(fortCap.BuildCurtain(2520, &fortHud, own, buildings, false),
            "BuildCurtain should complete climbable StairMapper for the priority LookoutTower");
        RequireIL(fortCap.drawing != null && fortCap.drawing.Mapper == StairMapper,
            "expected StairMapper for standing LookoutTower, got " + (fortCap.drawing == null ? "null" : fortCap.drawing.Mapper.ToString()));
        var stairSite = fortCap.drawing;
        tiles[ILKey(stairSite.X, stairSite.Y)] = new E.LogicDebugInfo {
            path_connection_layer = 1, height_layer = H + 74, default_height_layer = H, wall_gfx_layer = 1
        };
        stairSite.Confirmed = true;
        fortCap.drawing = null;

        // Step 4: Now 1 climbable LookoutTower stands. With only 25 stone (even with barracks standing ->
        // availableStone = 25 < sealThreshold = 36), BuildCurtain MUST hold back rather than laying a
        // useless half-built curtain wall fragment or draining stone on extra towers!
        var builtBarracks = new Building { Id = 801, Owner = 1, Type = StoneBarracks, X = 645, Y = 439 };
        buildings.Add(builtBarracks); own.Add(builtBarracks);
        fortSink.PlacedMapTools.Clear(); fortSink.BegunMapTools.Clear();
        fortHud.resources[GoodStone] = 25;
        fortHud.game_time = 2580;
        RequireIL(!fortCap.BuildCurtain(2580, &fortHud, own, buildings, false) &&
            fortSink.PlacedMapTools.Count == 0 && fortSink.BegunMapTools.Count == 0,
            "with 25 stone (< seal threshold) after Tower #1 is climbable, must not lay half-built curtain fragment");

        // Step 5: Once quarry stone lifts stock to 45 (>= 36 single-stockpile seal threshold), BuildCurtain
        // immediately begins sealing the curtain starting with its Gatehouses!
        fortHud.resources[GoodStone] = 45;
        fortHud.game_time = 2640;
        RequireIL(fortCap.BuildCurtain(2640, &fortHud, own, buildings, false) &&
            fortSink.PlacedMapTools.Count == 1 &&
            (fortSink.PlacedMapTools[0].Item1 == Enums.eMappers.MAPPER_GATE_STONE1A ||
             fortSink.PlacedMapTools[0].Item1 == Enums.eMappers.MAPPER_GATE_STONE1B),
            "once stone reaches seal threshold (45 >= 36), BuildCurtain must start sealing with Gatehouses");

        // Step 6: Observed breach repair bypasses the pre-seal deferral immediately even with 10 stone!
        var breachWall = fortCap.curtain.First(s => s.Mapper == WallMapper && !s.TowerAccess &&
            fortCap.curtain.Where(g => IsStoneGateMapper(g.Mapper)).All(g => SupportDistance(s.X, s.Y, g.X, g.Y) > 5));
        fortCap.ObserveLayerSite(breachWall);
        fortHud.resources[GoodStone] = 10;
        fortHud.game_time = 2700;
        RequireIL(fortCap.BuildCurtain(2700, &fortHud, own, buildings, false) &&
            fortCap.drawing != null && fortCap.drawing.X == breachWall.X && fortCap.drawing.Y == breachWall.Y,
            "observed breach repair must never be deferred by pre-seal stone threshold");
    }
}
