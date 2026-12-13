using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class Tier2CastleAndStockpileChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: Tier 2 inner-gate outlet clearance, valley-gate rejection, orchard route preservation, barracks/stockpile reservation, and multi-face Stockpile #2 fallback.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Captain.CheckTier2CastleAndStockpile();
    }
}

public sealed unsafe partial class Captain
{
    internal static void CheckTier2CastleAndStockpile()
    {
        CheckTier2PreservesInnerGateOutlets();
        CheckTier2BypassProtectsInnerGateOutlets();
        CheckTier2RejectsValleyCliffTrapOuterGates();
        CheckTier2PreservesOrchardGranaryRoutes();
        CheckTier2RefusesIsolatingNarrowOrchardPass();
        CheckAlliedGranaryDoesNotMaskSeveredOrchardAndGateFlankBlocksLateralTravel();
        CheckGranaryObservedDoorwayLinkageProtectsSoleEntrance();
        CheckCurtainGateFirstHoldbackAndResourceRoadGate();
        CheckMultiOwnerCapacityReservationAndSurplusLookoutClearance();
        CheckSurplusLookoutPreservesOrchardAndGranaryRoutes();
        CheckBarracksAndCapacityPreserveStockpile2Pad();
        CheckMilitaryPlacementLeavesStockpile2Unblocked();
        CheckStockpile2MultiFaceFallbackAndBarracksAt670_444();
        CheckStockpile2EstateEligibilityAndFallback();
    }

    private static void RequireT2(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static int T2Key(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static E.LogicDebugInfo T2Ground(int height)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1,
            path_linkage_layer = 255,
            height_layer = height,
            default_height_layer = height,
            logic_layer = 0x8000
        };
    }

    private static E.LogicDebugInfo T2Wall(int height, int owner = 1)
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

    private static E.LogicDebugInfo T2Cliff(int height)
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0,
            path_linkage_layer = 0,
            height_layer = height,
            default_height_layer = height,
            logic_layer = 0x80
        };
    }

    private static void PaintKeepAndDoors(Dictionary<int, E.LogicDebugInfo> tiles, List<Building> buildings, Building keep, int height)
    {
        buildings.Add(keep);
        for (int dx = 0; dx <= 6; dx++) {
            for (int dy = 0; dy <= 6; dy++) {
                int links = 255;
                if (dx == 0) links &= ~64;
                if (dx == 6) links &= ~4;
                if (dy == 0) links &= ~1;
                if (dy == 6) links &= ~16;
                tiles[T2Key(keep.X + dx, keep.Y + dy)] = new E.LogicDebugInfo {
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
            tiles[T2Key(door.X, door.Y)] = new E.LogicDebugInfo {
                structure_layer = door.Id,
                path_connection_layer = 1,
                path_linkage_layer = 255,
                height_layer = height,
                default_height_layer = height,
                logic_layer = 0x8000
            };
        }
    }

    private static void MaterializeEnclosure(TeamEnclosure plan, Dictionary<int, E.LogicDebugInfo> tiles,
        List<Building> buildings, Func<int, int, E.LogicDebugInfo> baseRead, ref int nextId, bool includeTowers = true)
    {
        foreach (var s in plan.Sites.Where(p => p.Mapper == 25 && !p.TowerAccess)) {
            var cur = baseRead(s.X, s.Y);
            if (cur.structure_layer != 0 || TeamEnclosure.NaturalBarrier(cur)) continue;
            tiles[T2Key(s.X, s.Y)] = T2Wall(cur.default_height_layer);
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
                    tiles[T2Key(s.X + dx, s.Y + dy)] = new E.LogicDebugInfo {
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
        if (includeTowers) {
            foreach (var s in plan.Sites.Where(p => p.Mapper == 110 || p.Mapper == 113)) {
                var tower = new Building { Id = nextId++, Owner = 1, Type = s.Mapper == 110 ? 74 : 77, X = s.X - 2, Y = s.Y - 2 };
                buildings.Add(tower);
                int r = s.Mapper == 113 ? 3 : 2;
                int h = baseRead(s.X, s.Y).default_height_layer;
                for (int dx = -r; dx <= r; dx++)
                    for (int dy = -r; dy <= r; dy++)
                        tiles[T2Key(s.X + dx, s.Y + dy)] = new E.LogicDebugInfo {
                            structure_layer = tower.Id,
                            path_connection_layer = 1,
                            path_linkage_layer = 0,
                            height_layer = h + 90,
                            default_height_layer = h,
                            logic_layer = 0x8000
                        };
            }
        }
    }

    private static int ShortestGroundSteps(int startX, int startY, Func<int, int, bool> goal,
        IList<Building> buildings, Func<int, int, E.LogicDebugInfo> read, int minX, int maxX, int minY, int maxY)
    {
        var openGates = new HashSet<int>(buildings.Where(b => b.Owner == 1 && TeamEnclosure.Gate(b.Type)).Select(b => b.Id));
        var camps = new HashSet<int>(buildings.Where(b => b.Owner == 1 && b.Type == 55).Select(b => b.Id));
        int[][] steps = { new[] { 1, 0, 4, 64 }, new[] { -1, 0, 64, 4 }, new[] { 0, 1, 16, 1 }, new[] { 0, -1, 1, 16 } };
        var dist = new Dictionary<int, int>();
        var queue = new Queue<int>();
        int start = T2Key(startX, startY);
        dist[start] = 0;
        queue.Enqueue(start);
        while (queue.Count > 0) {
            int cell = queue.Dequeue();
            int d = dist[cell];
            int cx = cell / GameWorld.NativeWidth, cy = cell % GameWorld.NativeWidth;
            if (goal(cx, cy)) return d;
            var cur = read(cx, cy);
            foreach (var st in steps) {
                int nx = cx + st[0], ny = cy + st[1];
                if (nx < minX || nx > maxX || ny < minY || ny > maxY) continue;
                int nk = T2Key(nx, ny);
                if (dist.ContainsKey(nk)) continue;
                var nxt = read(nx, ny);
                if (nxt.path_connection_layer <= 0 || (nxt.logic_layer & (0x4000 | 0x40000000 | 0x80 | 0x100000)) != 0) continue;
                if (Math.Abs(cur.default_height_layer - nxt.default_height_layer) > 16) continue;
                if ((cur.path_linkage_layer & st[2]) == 0 || (nxt.path_linkage_layer & st[3]) == 0) continue;
                bool gate = openGates.Contains(nxt.structure_layer);
                if (!gate && (TeamEnclosure.Wall(nxt) || (nxt.structure_layer != 0 && !camps.Contains(nxt.structure_layer)) || nxt.height_layer != nxt.default_height_layer))
                    continue;
                dist[nk] = d + 1;
                queue.Enqueue(nk);
            }
        }
        return -1;
    }

    private static void CheckTier2PreservesInnerGateOutlets()
    {
        // Reproduce Crater Lake Run #1 geometry: Keep at (654,448) on plateau height 130,
        // Tier 1 ring with an Inner East Gate serving an eastern quarry + projecting east lookouts,
        // and a stone outcrop east of x=712 + southern cliff below y=496 that forces Tier 2 district fallback.
        const int H = 130;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 320 };
        // Place an eastern stone outcrop at x=712..724 and a wide eastern cliff/crater rim beyond x=725
        // (and southern cliff below y=492) so Tier 2 full-square east expansion cannot clear the east rim
        // and enters the district fallback — matching Crater Lake Run #1.
        var quarry = new Building { Id = 20, Owner = 1, Type = 20, X = 714, Y = 448 };
        PaintKeepAndDoors(tiles, buildings, home, H);
        buildings.Add(enemy);
        buildings.Add(quarry);
        for (int dx = 0; dx < 6; dx++)
            for (int dy = 0; dy < 6; dy++)
                tiles[T2Key(quarry.X + dx, quarry.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = quarry.Id, path_connection_layer = 0, path_linkage_layer = 0,
                    height_layer = H, default_height_layer = H, town_stone_value = 20, logic_layer = StoneHaulSurvey.StoneFlag
                };

        for (int px = 712; px <= 724; px++) {
            for (int py = 435; py <= 475; py++) {
                if (tiles.ContainsKey(T2Key(px, py))) continue;
                var t = T2Ground(H);
                t.town_stone_value = 20;
                t.logic_layer |= StoneHaulSurvey.StoneFlag;
                tiles[T2Key(px, py)] = t;
            }
        }
        // Eastern impassable ford/marsh/build blocker at x=695..735 (y=400..430) forces full-square Around
        // to fail east (exceeding +36 shift) while leaving the quarry haul corridor y=431..480 open!
        for (int px = 695; px <= 735; px++)
            for (int py = 400; py <= 430; py++) {
                var ford = T2Ground(H);
                ford.logic_layer = 0x200000; // Ford: walkable, not wallable (Edge=false!)
                tiles[T2Key(px, py)] = ford;
            }
        // Southern ford band below y=488 also constrains south expansion.
        for (int px = 540; px <= 740; px++)
            for (int py = 488; py <= 530; py++) {
                var ford = T2Ground(H);
                ford.logic_layer = 0x200000;
                tiles[T2Key(px, py)] = ford;
            }

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(T2Key(x, y), out t) ? t : T2Ground(H);
        };

        var tier1 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, null, 1);
        RequireT2(tier1 != null, "Tier 1 plan failed on plateau fixture");
        int nextId = 300;
        MaterializeEnclosure(tier1, tiles, buildings, read, ref nextId, includeTowers: true);
        string reason;
        RequireT2(tier1.LayerFunctional(buildings, read, null, out reason), "Tier 1 should be functional: " + reason);

        var innerGates = tier1.Sites.Where(s => s.Mapper == 144 || s.Mapper == 145).ToList();
        RequireT2(innerGates.Any(g => { int gx, gy; tier1.GateDirection(g, out gx, out gy); return gx == 1; }),
            "fixture Tier 1 must include an Inner East Gate");
        var preRoutes = tier1.SurveyGroundRoutes(buildings, read).Cells;
        foreach (var ig in innerGates) {
            int dx, dy;
            tier1.GateDirection(ig, out dx, out dy);
            RequireT2(preRoutes.Contains(T2Key(ig.X + 7 * dx, ig.Y + 7 * dy)),
                "fixture inner gate (" + ig.X + "," + ig.Y + ") must have reachable outward outlet before Tier 2");
        }

        // Now plan Tier 2 around the functional Tier 1 ring.
        var tier2 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, tier1, 2);
        RequireT2(tier2 != null, "Tier 2 plan should succeed via unobstructed expansion");

        // No Tier 2 solid wall or tower may cut across any Tier 1 inner gate's outlet clearance zone (1..11 outward, across <= 4).
        foreach (var ig in innerGates) {
            int dx, dy;
            tier1.GateDirection(ig, out dx, out dy);
            foreach (var site in tier2.Sites.Where(s => s.Mapper == 25 || s.Mapper == 110 || s.Mapper == 113 || s.Mapper == 27)) {
                int along = (site.X - ig.X) * dx + (site.Y - ig.Y) * dy;
                int across = Math.Abs((site.X - ig.X) * dy - (site.Y - ig.Y) * dx);
                RequireT2(!(along >= 1 && along <= 11 && across <= 4),
                    "Tier 2 site mapper=" + site.Mapper + " at (" + site.X + "," + site.Y +
                    ") severed inner gate (" + ig.X + "," + ig.Y + ") outlet corridor (along=" + along + ", across=" + across + ")");
            }
        }

        // Materialize Tier 2 walls and verify EVERY inner gate's outward outlet (+7) AND every Tier 2 outer gate's
        // interior (-7) & exterior (+7) outlets remain reachable from the keep's observed ground routes.
        MaterializeEnclosure(tier2, tiles, buildings, read, ref nextId, includeTowers: false);
        var postInnerRoutes = tier1.SurveyGroundRoutes(buildings, read).Cells;
        foreach (var ig in innerGates) {
            int dx, dy;
            tier1.GateDirection(ig, out dx, out dy);
            RequireT2(postInnerRoutes.Contains(T2Key(ig.X + 7 * dx, ig.Y + 7 * dy)),
                "Tier 2 severed inner gate (" + ig.X + "," + ig.Y + ") positive/outward outlet after construction");
        }
        var postOuterRoutes = tier2.SurveyGroundRoutes(buildings, read).Cells;
        foreach (var og in tier2.Sites.Where(s => s.Mapper == 144 || s.Mapper == 145)) {
            int dx, dy;
            tier2.GateDirection(og, out dx, out dy);
            RequireT2(postOuterRoutes.Contains(T2Key(og.X - 7 * dx, og.Y - 7 * dy)) &&
                postOuterRoutes.Contains(T2Key(og.X + 7 * dx, og.Y + 7 * dy)),
                "Tier 2 outer gate (" + og.X + "," + og.Y + ") lost interior or exterior outlet reachability");
        }
    }

    private static void CheckTier2RejectsValleyCliffTrapOuterGates()
    {
        // Reproduce Crater Lake's valley cliff trap: Keep (654,448) sits on plateau height 130.
        // North of y=406 (including midpoint x=626, y=387), terrain drops to valley height=8 across a sheer cliff
        // (y=404..406 unlinked cliff), EXCEPT a connected plateau bridge at x=664..686 (height=130, full links).
        // Previously LayerTowers blindly recentered the north gate to (b.L+b.R)/2 onto the unreachable valley ground=8!
        const int Plateau = 130, Valley = 8;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 620, Y = 220 }; // enemy due north so north wall is primary front!
        PaintKeepAndDoors(tiles, buildings, home, Plateau);
        buildings.Add(enemy);

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            if (tiles.TryGetValue(T2Key(x, y), out t)) return t;
            // North/northwest valley below y <= 403, x <= 660 at height=8 (walkable valley, disconnected from plateau).
            if (y <= 403 && x <= 660) return T2Ground(Valley);
            // Sheer cliff separating plateau from valley along y=404..406 (x <= 663) and x=661..663 (y <= 406).
            if ((y >= 404 && y <= 406 && x <= 663) || (x >= 661 && x <= 663 && y <= 406))
                return T2Cliff(Plateau);
            return T2Ground(Plateau);
        };

        var tier1 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, null, 1);
        RequireT2(tier1 != null, "Tier 1 plan failed on plateau-and-valley fixture");
        int nextId = 400;
        MaterializeEnclosure(tier1, tiles, buildings, read, ref nextId, includeTowers: true);
        string reason;
        RequireT2(tier1.LayerFunctional(buildings, read, null, out reason), "Tier 1 should be functional: " + reason);

        var tier2 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, tier1, 2);
        RequireT2(tier2 != null, "Tier 2 should find a reachable outer plan using plateau approaches");

        // Every outer gate in Tier 2 must NOT sit on the disconnected valley floor (height=8),
        // and must have BOTH outlets reachable from the keep after Tier 2 walls are built.
        foreach (var og in tier2.Sites.Where(s => s.Mapper == 144 || s.Mapper == 145)) {
            var center = read(og.X, og.Y);
            RequireT2(center.default_height_layer == Plateau,
                "Tier 2 placed outer gate (" + og.X + "," + og.Y + ") on unreachable valley height=" + center.default_height_layer);
        }
        MaterializeEnclosure(tier2, tiles, buildings, read, ref nextId, includeTowers: false);
        var routes = tier2.SurveyGroundRoutes(buildings, read).Cells;
        foreach (var og in tier2.Sites.Where(s => s.Mapper == 144 || s.Mapper == 145)) {
            int dx, dy;
            tier2.GateDirection(og, out dx, out dy);
            RequireT2(routes.Contains(T2Key(og.X - 7 * dx, og.Y - 7 * dy)) &&
                routes.Contains(T2Key(og.X + 7 * dx, og.Y + 7 * dy)),
                "Tier 2 outer gate (" + og.X + "," + og.Y + ") has unreachable interior or exterior outlet");
        }
    }

    private static void CheckTier2PreservesOrchardGranaryRoutes()
    {
        // Active orchard west-northwest of the keep (578, 422) with an off-center ramp corridor
        // at y=417..427 (matching Crater Lake's off-center valley ramp to the western oasis).
        // Long north/south cliff ridges at x=602..608 block direct crossing except through y=417..427;
        // if Tier 2 walls across x=612 (or yanks the west gate to midpoint y=448 behind the cliff!),
        // the orchard-to-granary walk spikes into a 300+ step detour around y=340 or becomes unreachable!
        const int H = 130;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 654, Y = 200 };
        var granary = new Building { Id = 19, Owner = 1, Type = 19, X = 644, Y = 448 };
        var orchard = new Building { Id = 32, Owner = 1, Type = 32, X = 578, Y = 420 };
        PaintKeepAndDoors(tiles, buildings, home, H);
        buildings.Add(enemy);
        buildings.Add(granary);
        buildings.Add(orchard);

        for (int dx = 0; dx < 4; dx++)
            for (int dy = 0; dy < 4; dy++)
                tiles[T2Key(granary.X + dx, granary.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = granary.Id, path_connection_layer = 1, path_linkage_layer = 0,
                    height_layer = H, default_height_layer = H, logic_layer = 0x8000
                };
        for (int dx = 0; dx < 3; dx++)
            for (int dy = 0; dy < 3; dy++)
                tiles[T2Key(orchard.X + dx, orchard.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = orchard.Id, path_connection_layer = 1, path_linkage_layer = 0,
                    height_layer = H, default_height_layer = H, logic_layer = 0x8000
                };

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            if (tiles.TryGetValue(T2Key(x, y), out t)) return t;
            // Cliff wall separating western orchard from plateau except a ramp at y=417..427 (and long detour north of y=335).
            if (x >= 602 && x <= 608 && (y >= 335 && y <= 416 || y >= 428 && y <= 555))
                return T2Cliff(H);
            return T2Ground(H);
        };

        var tier1 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, null, 1);
        RequireT2(tier1 != null, "Tier 1 plan failed on orchard corridor fixture");
        int nextId = 500;
        MaterializeEnclosure(tier1, tiles, buildings, read, ref nextId, includeTowers: true);
        string reason;
        RequireT2(tier1.LayerFunctional(buildings, read, null, out reason), "Tier 1 should be functional: " + reason);

        int beforeSteps = ShortestGroundSteps(granary.X - 1, granary.Y + 1,
            (px, py) => Math.Abs(px - (orchard.X + 1)) <= 3 && Math.Abs(py - (orchard.Y + 1)) <= 3,
            buildings, read, 540, 740, 320, 560);
        RequireT2(beforeSteps > 0 && beforeSteps < 150,
            "fixture orchard must have a short granary route before Tier 2 (got " + beforeSteps + ")");

        var tier2 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, tier1, 2);
        RequireT2(tier2 != null,
            "Tier 2 should accept a gated plan across an 11-tile-wide orchard corridor rather than declining");
        var westGates = tier2.Sites.Where(s => s.Mapper == 145 && s.X < home.X).ToList();
        RequireT2(westGates.Count > 0, "Tier 2 orchard corridor plan must include a buildable west outer gate");
        MaterializeEnclosure(tier2, tiles, buildings, read, ref nextId, includeTowers: false);
        int afterSteps = ShortestGroundSteps(granary.X - 1, granary.Y + 1,
            (px, py) => Math.Abs(px - (orchard.X + 1)) <= 3 && Math.Abs(py - (orchard.Y + 1)) <= 3,
            buildings, read, 540, 740, 320, 560);
        RequireT2(afterSteps > 0 && afterSteps <= beforeSteps + 48,
            "Tier 2 isolated or inflated orchard-to-granary walk from " + beforeSteps + " to " + afterSteps + " steps");
    }

    private static void CheckTier2BypassProtectsInnerGateOutlets()
    {
        // 1. Live TryBypass around a real wall obstruction MUST actually modify the plan,
        //    keep all inner gate outlets clear, and keep active orchard-to-granary routes intact.
        const int H = 130;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 448 };
        var granary = new Building { Id = 19, Owner = 1, Type = 19, X = 644, Y = 448 };
        var orchard = new Building { Id = 32, Owner = 1, Type = 32, X = 730, Y = 468 };
        var quarry = new Building { Id = 20, Owner = 1, Type = 20, X = 735, Y = 448 };
        PaintKeepAndDoors(tiles, buildings, home, H);
        buildings.Add(enemy);
        buildings.Add(granary);
        buildings.Add(orchard);
        buildings.Add(quarry);
        PaintBlock(tiles, granary.Id, granary.X, granary.X + 3, granary.Y, granary.Y + 3, H);
        PaintBlock(tiles, orchard.Id, orchard.X, orchard.X + 2, orchard.Y, orchard.Y + 2, H);
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(T2Key(x, y), out t) ? t : T2Ground(H);
        };
        var tier1 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, null, 1);
        RequireT2(tier1 != null, "Tier 1 plan failed in bypass fixture");
        int nextId = 600;
        MaterializeEnclosure(tier1, tiles, buildings, read, ref nextId, includeTowers: false);
        var eastGate = tier1.Sites.FirstOrDefault(s => { int gx, gy; tier1.GateDirection(s, out gx, out gy); return gx == 1; });
        RequireT2(eastGate != null, "bypass fixture requires an Inner East Gate");
        var tier2 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, tier1, 2);
        RequireT2(tier2 != null, "Tier 2 plan failed in bypass fixture");

        var gates2 = tier2.Sites.Where(s => s.Mapper == 144 || s.Mapper == 145).ToList();
        var wallToBypass = tier2.Sites
            .Where(s => s.Mapper == 25 && !s.TowerAccess && s.X > eastGate.X + 8 &&
                gates2.All(g => Math.Max(Math.Abs(g.X - s.X), Math.Abs(g.Y - s.Y)) >= 14))
            .OrderBy(s => Math.Abs(s.Y - eastGate.Y)).FirstOrDefault();
        RequireT2(wallToBypass != null, "bypass fixture requires a clear Tier 2 east wall segment away from gates");
        int bx = wallToBypass.X, by = wallToBypass.Y;
        tiles[T2Key(bx, by)] = new E.LogicDebugInfo {
            structure_layer = 999, path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = H, default_height_layer = H, logic_layer = 0x8000
        };
        string beforeExport = tier2.Export();
        bool changed = tier2.TryBypass(bx, by, buildings, read, new[] { tier1 });
        RequireT2(changed, "TryBypass failed to bypass an ordinary obstructed Tier 2 east wall tile (" + bx + "," + by + ")");
        RequireT2(tier2.Export() != beforeExport && !tier2.Sites.Any(p => p.Mapper == 25 && p.X == bx && p.Y == by),
            "TryBypass reported success without actually modifying the Tier 2 plan around (" + bx + "," + by + ")");
        foreach (var s in tier2.Sites.Where(p => p.Mapper == 25 && !p.TowerAccess)) {
            RequireT2(!tier1.BlocksGateOutlet(s.X, s.Y, false),
                "TryBypass routed a Tier 2 wall at (" + s.X + "," + s.Y + ") across Inner East Gate (" +
                eastGate.X + "," + eastGate.Y + ") outlet corridor");
        }

        // 2. A bypass that would wall across the sole corridor to an orchard MUST be rejected (not approved).
        var tiles2 = new Dictionary<int, E.LogicDebugInfo>();
        var buildings2 = new List<Building>();
        PaintKeepAndDoors(tiles2, buildings2, home, H);
        buildings2.Add(enemy);
        buildings2.Add(granary);
        PaintBlock(tiles2, granary.Id, granary.X, granary.X + 3, granary.Y, granary.Y + 3, H);
        Func<int, int, E.LogicDebugInfo> read2 = (x, y) => {
            E.LogicDebugInfo t;
            return tiles2.TryGetValue(T2Key(x, y), out t) ? t : T2Ground(H);
        };
        var t1b = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings2, read2, null, 1);
        RequireT2(t1b != null, "Tier 1 plan failed in route-blocking bypass fixture");
        int nid2 = 650;
        MaterializeEnclosure(t1b, tiles2, buildings2, read2, ref nid2, includeTowers: false);
        var t2b = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings2, read2, t1b, 2);
        RequireT2(t2b != null, "Tier 2 plan failed in route-blocking bypass fixture");
        // Place a late orchard right outside the Tier 2 west gate with cliff walls pinching its only exit into
        // the gate passage, then obstruct a wall tile near that corridor and ensure TryBypass never severs it.
        var westWall = t2b.Sites.Where(s => s.Mapper == 25 && !s.TowerAccess && s.X < home.X)
            .OrderBy(s => Math.Abs(s.Y - home.Y)).FirstOrDefault();
        RequireT2(westWall != null, "route-blocking bypass fixture needs a Tier 2 west wall");
        var lateOrchard = new Building { Id = 33, Owner = 1, Type = 32, X = westWall.X - 6, Y = westWall.Y - 1 };
        buildings2.Add(lateOrchard);
        PaintBlock(tiles2, lateOrchard.Id, lateOrchard.X, lateOrchard.X + 2, lateOrchard.Y, lateOrchard.Y + 2, H);
        // Box the late orchard with cliffs except a 1-tile door facing east at (lateOrchard.X + 3, westWall.Y)
        // going through a 1-tile corridor to the keep; walling around (westWall.X, westWall.Y) into that corridor would sever it.
        for (int py = lateOrchard.Y - 2; py <= lateOrchard.Y + 4; py++) {
            tiles2[T2Key(lateOrchard.X - 1, py)] = T2Cliff(H);
            if (py != westWall.Y) tiles2[T2Key(lateOrchard.X + 3, py)] = T2Cliff(H);
        }
        for (int px = lateOrchard.X - 1; px <= lateOrchard.X + 3; px++) {
            tiles2[T2Key(px, lateOrchard.Y - 2)] = T2Cliff(H);
            tiles2[T2Key(px, lateOrchard.Y + 4)] = T2Cliff(H);
        }
        // Obstruct the wall tile and check that any accepted TryBypass preserves orchard-to-granary reachability!
        tiles2[T2Key(westWall.X, westWall.Y)] = new E.LogicDebugInfo {
            structure_layer = 998, path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = H, default_height_layer = H, logic_layer = 0x8000
        };
        if (t2b.TryBypass(westWall.X, westWall.Y, buildings2, read2, new[] { t1b })) {
            var mat2 = new Dictionary<int, E.LogicDebugInfo>(tiles2);
            var bld2 = new List<Building>(buildings2);
            MaterializeEnclosure(t2b, mat2, bld2, read2, ref nid2, includeTowers: false);
            Func<int, int, E.LogicDebugInfo> postRead2 = (x, y) => {
                E.LogicDebugInfo t;
                return mat2.TryGetValue(T2Key(x, y), out t) ? t : T2Ground(H);
            };
            int stepsAfterBypass = ShortestGroundSteps(granary.X - 1, granary.Y + 1,
                (px, py) => px == lateOrchard.X + 3 && py == westWall.Y,
                bld2, postRead2, 540, 740, 320, 560);
            RequireT2(stepsAfterBypass > 0 && stepsAfterBypass < 240,
                "TryBypass severed the boxed late orchard route (stepsAfterBypass=" + stepsAfterBypass + ")");
        }
    }

    private static void CheckTier2RefusesIsolatingNarrowOrchardPass()
    {
        // A narrow 3-tile wide pass (y=421..423) connects active orchard (582,420) to granary (644,448)
        // across a cliff ridge at x=608..616 (extending y=260..580, so detouring around it is 360+ steps).
        // Because a 7x7 gate cannot fit in a 3-tile pass, any Tier 2 west wall crossing x=605..618
        // without leaving the pass open would force a 360+ step detour or sever the orchard!
        const int H = 130;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 654, Y = 180 };
        var granary = new Building { Id = 19, Owner = 1, Type = 19, X = 644, Y = 448 };
        var orchard = new Building { Id = 32, Owner = 1, Type = 32, X = 574, Y = 420 };
        PaintKeepAndDoors(tiles, buildings, home, H);
        buildings.Add(enemy);
        buildings.Add(granary);
        buildings.Add(orchard);
        for (int dx = 0; dx < 4; dx++)
            for (int dy = 0; dy < 4; dy++)
                tiles[T2Key(granary.X + dx, granary.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = granary.Id, path_connection_layer = 1, path_linkage_layer = 0,
                    height_layer = H, default_height_layer = H, logic_layer = 0x8000
                };
        for (int dx = 0; dx < 3; dx++)
            for (int dy = 0; dy < 3; dy++)
                tiles[T2Key(orchard.X + dx, orchard.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = orchard.Id, path_connection_layer = 1, path_linkage_layer = 0,
                    height_layer = H, default_height_layer = H, logic_layer = 0x8000
                };

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            if (tiles.TryGetValue(T2Key(x, y), out t)) return t;
            if (x >= 594 && x <= 602 && (y >= 260 && y <= 420 || y >= 424 && y <= 580))
                return T2Cliff(H);
            return T2Ground(H);
        };

        var tier1 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, null, 1);
        RequireT2(tier1 != null, "Tier 1 plan failed on narrow orchard pass fixture");
        int nextId = 700;
        MaterializeEnclosure(tier1, tiles, buildings, read, ref nextId, includeTowers: true);
        string reason;
        RequireT2(tier1.LayerFunctional(buildings, read, null, out reason), "Tier 1 should be functional: " + reason);

        int beforeSteps = ShortestGroundSteps(granary.X - 1, granary.Y + 1,
            (px, py) => Math.Abs(px - (orchard.X + 1)) <= 3 && Math.Abs(py - (orchard.Y + 1)) <= 3,
            buildings, read, 540, 740, 240, 600);
        RequireT2(beforeSteps > 0 && beforeSteps < 150,
            "narrow-pass orchard must be reachable before Tier 2 (got " + beforeSteps + ")");

        var tier2 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, tier1, 2);
        if (tier2 != null) {
            MaterializeEnclosure(tier2, tiles, buildings, read, ref nextId, includeTowers: false);
            int afterSteps = ShortestGroundSteps(granary.X - 1, granary.Y + 1,
                (px, py) => Math.Abs(px - (orchard.X + 1)) <= 3 && Math.Abs(py - (orchard.Y + 1)) <= 3,
                buildings, read, 540, 740, 240, 600);
            RequireT2(afterSteps > 0 && afterSteps <= beforeSteps + 48,
                "Tier 2 turned narrow-pass orchard walk from " + beforeSteps + " into " + afterSteps + " steps");
        }
    }

    private static void CheckBarracksAndCapacityPreserveStockpile2Pad()
    {
        // Reproduce Run #2 exact Crater Lake initial stockpile layout:
        // Keep at (654,448) [654..660, 448..454], Campground [654..660, 456..461],
        // Initial 4-tile stockpile at (661..664, 450..453) / 4 native 2x2 quadrants [661..665, 450..454].
        // Block North (y <= 449) and South (y >= 455) beside the stockpile so East [666..670, 450..454]
        // is the ONLY viable Stockpile #2 expansion pad; verify CastleLayers.Capacity does NOT allocate
        // a non-stockpile core service pad (e.g. barracks/armoury) overlapping Stockpile #2's East pad!
        const int H = 130;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 320 };
        PaintKeepAndDoors(tiles, buildings, home, H);
        buildings.Add(enemy);

        var campground = new Building { Id = 55, Owner = 1, Type = 55, X = 654, Y = 456 };
        buildings.Add(campground);
        for (int px = 654; px <= 660; px++)
            for (int py = 456; py <= 461; py++)
                tiles[T2Key(px, py)] = new E.LogicDebugInfo {
                    structure_layer = campground.Id, path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = H, default_height_layer = H, logic_layer = 0x8000
                };

        // 4 native 2x2 stockpile quadrants at (661,450), (664,450), (661,453), (664,453) -> [661..665, 450..454].
        int[][] quads = { new[] { 661, 450 }, new[] { 664, 450 }, new[] { 661, 453 }, new[] { 664, 453 } };
        for (int q = 0; q < quads.Length; q++) {
            var sp = new Building { Id = 100 + q, Owner = 1, Type = Stockpile, X = quads[q][0], Y = quads[q][1] };
            buildings.Add(sp);
            for (int dx = 0; dx < 2; dx++)
                for (int dy = 0; dy < 2; dy++)
                    tiles[T2Key(sp.X + dx, sp.Y + dy)] = new E.LogicDebugInfo {
                        structure_layer = sp.Id, path_connection_layer = 1, path_linkage_layer = 0,
                        height_layer = H, default_height_layer = H, logic_layer = 0x8000
                    };
        }

        // Prebuilt structures block North and South of Stockpile #1 so East [666..670, 450..454] is the sole open face.
        var northBlocker = new Building { Id = 19, Owner = 1, Type = Granary, X = 661, Y = 446 };
        var southBlocker = new Building { Id = 26, Owner = 1, Type = Market, X = 661, Y = 455 };
        buildings.Add(northBlocker);
        buildings.Add(southBlocker);
        for (int dx = 0; dx < 4; dx++)
            for (int dy = 0; dy < 4; dy++) {
                tiles[T2Key(northBlocker.X + dx, northBlocker.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = northBlocker.Id, path_connection_layer = 1, path_linkage_layer = 0,
                    height_layer = H, default_height_layer = H, logic_layer = 0x8000
                };
                tiles[T2Key(southBlocker.X + dx, southBlocker.Y + dy)] = new E.LogicDebugInfo {
                    structure_layer = southBlocker.Id, path_connection_layer = 1, path_linkage_layer = 0,
                    height_layer = H, default_height_layer = H, logic_layer = 0x8000
                };
            }

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(T2Key(x, y), out t) ? t : T2Ground(H);
        };

        var tier1 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, null, 1);
        RequireT2(tier1 != null, "Tier 1 plan failed in stockpile reservation fixture");
        var pads = tier1.Capacity(buildings, read, 1);
        // No non-stockpile promised pad (6x6 -> [X-3..X+3, Y-3..Y+3]) may overlap the sole Stockpile #2
        // East expansion footprint [666..670, 450..454].
        foreach (var pad in pads) {
            bool overlapsEastStockpile2 = pad.X + 3 >= 666 && pad.X - 3 <= 670 && pad.Y + 3 >= 450 && pad.Y - 3 <= 454;
            RequireT2(!overlapsEastStockpile2,
                "Capacity allocated pad '" + pad.Purpose + "' at (" + pad.X + "," + pad.Y +
                ") overlapping sole Stockpile #2 East expansion pad [666..670, 450..454]");
        }
    }

    private static Captain CreateLayoutTestCaptain(Building keep, Func<int, int, E.LogicDebugInfo> read, TeamEnclosure tier1 = null)
    {
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) =>
            typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(cap, val);
        set("seat", 1);
        set("frontierName", "The Copper Rider");
        set("home", keep);
        set("layerTerrain", read);
        set("mineralTerrain", read);
        set("shared", tier1);
        set("counts", new Dictionary<int, int>());
        set("trials", new Dictionary<int, int>());
        set("lastTrial", new Dictionary<int, int>());
        set("stoneSiteTries", new Dictionary<int, int>());
        set("mineralRetryAfter", new Dictionary<int, int>());
        set("settlementRequests", new Dictionary<int, SettlementRequest>());
        set("pendingTrades", new List<ReplayTrade>());
        set("closedWorkerGates", new Dictionary<int, ClosedWorkerGate>());
        set("alliedLords", new HashSet<int>());
        set("curtain", new List<Site>());
        set("previousPerimeters", new List<TeamEnclosure>());
        set("frontierMoat", new List<MoatCell>());
        set("resourceRoads", new HashSet<int>());
        set("layerCapacity", new Dictionary<TeamEnclosure, List<TeamEnclosure.CapacitySite>>());
        set("layerServiceAttempts", new List<LayerServiceAttempt>());
        set("layerPlacementRetryAfter", new Dictionary<string, int>());
        set("layerRejectedSites", new Dictionary<string, int>());
        set("recruitSiteRetryAfter", new Dictionary<int, int>());
        set("stockpileSiteRetryAfter", new Dictionary<int, int>());
        return cap;
    }

    private static void PaintBlock(Dictionary<int, E.LogicDebugInfo> tiles, int id, int minX, int maxX, int minY, int maxY, int height)
    {
        for (int px = minX; px <= maxX; px++)
            for (int py = minY; py <= maxY; py++)
                tiles[T2Key(px, py)] = new E.LogicDebugInfo {
                    structure_layer = id, path_connection_layer = 1, path_linkage_layer = 0,
                    height_layer = height, default_height_layer = height, logic_layer = 0x8000
                };
    }

    private static void CheckMilitaryPlacementLeavesStockpile2Unblocked()
    {
        // Crater Lake layout with North & South of Stockpile #1 blocked so East [666..670, 450..454]
        // is the SOLE valid Stockpile #2 expansion pad. Verify Stone Barracks, Mercenary Post, and Armoury
        // (via LayerPlacement AND FindInitialRecruitSite, both layered and unlayered) never encroach on
        // the reserved pad, and Stockpile #2 succeeds cleanly afterward!
        const int H = 130;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 320 };
        PaintKeepAndDoors(tiles, buildings, home, H);
        buildings.Add(enemy);

        var campground = new Building { Id = 55, Owner = 1, Type = 55, X = 654, Y = 456 };
        buildings.Add(campground);
        for (int px = 654; px <= 660; px++)
            for (int py = 456; py <= 461; py++)
                tiles[T2Key(px, py)] = new E.LogicDebugInfo {
                    structure_layer = campground.Id, path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = H, default_height_layer = H, logic_layer = 0x8000
                };

        int[][] quads = { new[] { 661, 450 }, new[] { 664, 450 }, new[] { 661, 453 }, new[] { 664, 453 } };
        for (int q = 0; q < quads.Length; q++) {
            var sp = new Building { Id = 100 + q, Owner = 1, Type = Stockpile, X = quads[q][0], Y = quads[q][1] };
            buildings.Add(sp);
            PaintBlock(tiles, sp.Id, sp.X, sp.X + 1, sp.Y, sp.Y + 1, H);
        }

        // Block North and South of Stockpile #1 so East [666..670, 450..454] is the sole open face.
        var northBlocker = new Building { Id = 19, Owner = 1, Type = Granary, X = 661, Y = 446 };
        var southBlocker = new Building { Id = 26, Owner = 1, Type = Market, X = 661, Y = 455 };
        buildings.Add(northBlocker);
        buildings.Add(southBlocker);
        PaintBlock(tiles, northBlocker.Id, 661, 664, 446, 449, H);
        PaintBlock(tiles, southBlocker.Id, 661, 664, 455, 458, H);

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(T2Key(x, y), out t) ? t : T2Ground(H);
        };

        var tier1 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, null, 1);
        RequireT2(tier1 != null, "Tier 1 plan failed in military placement fixture");
        int nextId = 300;
        MaterializeEnclosure(tier1, tiles, buildings, read, ref nextId, includeTowers: false);

        var cap = CreateLayoutTestCaptain(home, read, tier1);
        var own = buildings.Where(b => b.Owner == 1).ToList();
        var reservedPads = CastleServicePolicy.ReservedStockpileExpansionPads(
            own.Where(b => b.Type == Stockpile).ToList(), read,
            (px, py) => tier1.Reserved(px, py), (px, py) => tier1.ContainsInterior(px, py, 3));
        RequireT2(reservedPads.Count == 1 && reservedPads[0].X == 668 && reservedPads[0].Y == 452,
            "expected reserved flush East Stockpile #2 pad at (668,452), got " +
            (reservedPads.Count == 0 ? "none" : "(" + reservedPads[0].X + "," + reservedPads[0].Y + ")"));
        var resPad = reservedPads[0];

        // Direct encroachment check: a Stone Barracks cursor directly overlapping or abutting
        // the reserved East Stockpile #2 pad must be rejected by StockpileExpansionBlocked.
        RequireT2(cap.StockpileExpansionBlocked(StoneBarracks, resPad.X + 2, resPad.Y - 2, buildings),
            "Stone Barracks cursor overlapping reserved East Stockpile #2 pad was not blocked");
        RequireT2(cap.StockpileExpansionBlocked(StoneBarracks, resPad.X + 4, resPad.Y, buildings),
            "Stone Barracks cursor encroaching on reserved East Stockpile #2 pad was not blocked");
        RequireT2(!cap.StockpileExpansionBlocked(Stockpile, resPad.X, resPad.Y, buildings),
            "Stockpile itself must never be blocked by Stockpile #2 reservation");

        // Unlayered FindInitialRecruitSite (before Tier 1 exists) must also stay off the reserved pad.
        var unlayeredCap = CreateLayoutTestCaptain(home, read, null);
        var barracksPlan = new Plan("barracks", 1, 22);
        var postPlan = new Plan("post", 1, 22);
        var armouryPlan = new Plan("armoury", 1, 26);
        var unlayeredPads = CastleServicePolicy.ReservedStockpileExpansionPads(
            own.Where(b => b.Type == Stockpile).ToList(), read, null, null);
        RequireT2(unlayeredPads.Count == 1 && unlayeredPads[0].X == 668 && unlayeredPads[0].Y == 452,
            "unlayered Stockpile #2 reservation should pick flush East pad (668,452)");
        var unlayeredBarracks = unlayeredCap.FindInitialRecruitSite(barracksPlan, 1000, 22, own, buildings);
        RequireT2(unlayeredBarracks != null, "unlayered FindInitialRecruitSite should find a clear site off Stockpile #2");
        RequireT2(!(unlayeredBarracks.X + 3 >= 666 && unlayeredBarracks.X - 3 <= 670 &&
            unlayeredBarracks.Y + 3 >= 450 && unlayeredBarracks.Y - 3 <= 454),
            "unlayered barracks (" + unlayeredBarracks.X + "," + unlayeredBarracks.Y + ") encroached on Stockpile #2 pad");

        // Layered placement for Stone Barracks, Mercenary Post, and Armoury must all keep Stockpile #2 East pad clear.
        var layeredBarracks = cap.FindInitialRecruitSite(barracksPlan, 2000, 22, own, buildings);
        RequireT2(layeredBarracks != null, "layered FindInitialRecruitSite should place Stone Barracks off Stockpile #2");
        RequireT2(!(layeredBarracks.X + 3 >= resPad.X - 2 && layeredBarracks.X - 3 <= resPad.X + 2 &&
            layeredBarracks.Y + 3 >= resPad.Y - 2 && layeredBarracks.Y - 3 <= resPad.Y + 2),
            "layered Stone Barracks (" + layeredBarracks.X + "," + layeredBarracks.Y + ") encroached on Stockpile #2 pad");
        var builtBarracks = new Building { Id = nextId++, Owner = 1, Type = StoneBarracks, X = layeredBarracks.X - 3, Y = layeredBarracks.Y - 3 };
        buildings.Add(builtBarracks);
        own.Add(builtBarracks);
        PaintBlock(tiles, builtBarracks.Id, layeredBarracks.X - 3, layeredBarracks.X + 2, layeredBarracks.Y - 3, layeredBarracks.Y + 2, H);

        int postX = home.X, postY = home.Y;
        RequireT2(cap.LayerPlacement(postPlan, buildings, ref postX, ref postY),
            "LayerPlacement should place Mercenary Post off Stockpile #2");
        RequireT2(!(postX + 3 >= resPad.X - 2 && postX - 3 <= resPad.X + 2 && postY + 3 >= resPad.Y - 2 && postY - 3 <= resPad.Y + 2),
            "Mercenary Post (" + postX + "," + postY + ") encroached on Stockpile #2 pad");
        var builtPost = new Building { Id = nextId++, Owner = 1, Type = MercenaryPost, X = postX - 2, Y = postY - 2 };
        buildings.Add(builtPost);
        own.Add(builtPost);
        PaintBlock(tiles, builtPost.Id, postX - 2, postX + 2, postY - 2, postY + 2, H);

        int ax = home.X, ay = home.Y;
        RequireT2(cap.LayerPlacement(armouryPlan, buildings, ref ax, ref ay),
            "LayerPlacement should place Armoury off Stockpile #2");
        RequireT2(!(ax + 3 >= resPad.X - 2 && ax - 3 <= resPad.X + 2 && ay + 3 >= resPad.Y - 2 && ay - 3 <= resPad.Y + 2),
            "Armoury (" + ax + "," + ay + ") encroached on Stockpile #2 pad");
        var builtArmoury = new Building { Id = nextId++, Owner = 1, Type = Armoury, X = ax - 2, Y = ay - 2 };
        buildings.Add(builtArmoury);
        own.Add(builtArmoury);
        PaintBlock(tiles, builtArmoury.Id, ax - 2, ax + 2, ay - 2, ay + 2, H);

        // After Barracks, Post, and Armoury are built, Stockpile #2 must still expand cleanly onto the reserved East pad!
        var stockPlan = new Plan("stockpile", 12, 24);
        int sx, sy;
        RequireT2(cap.SelectStockpileExpansionSite(own, buildings, 3000, out sx, out sy),
            "Stockpile #2 expansion failed after placing Barracks, Post, and Armoury");
        RequireT2(sx == resPad.X && sy == resPad.Y,
            "expected reserved East Stockpile #2 at (" + resPad.X + "," + resPad.Y + "), got (" + sx + "," + sy + ")");
        for (int dx = -2; dx <= 2; dx++)
            for (int dy = -2; dy <= 2; dy++)
                RequireT2(read(sx + dx, sy + dy).structure_layer == 0 && !tier1.Reserved(sx + dx, sy + dy),
                    "selected Stockpile #2 tile (" + (sx + dx) + "," + (sy + dy) + ") was occupied or reserved");
        RequireT2(cap.LayerPlacement(stockPlan, buildings, ref sx, ref sy),
            "LayerPlacement rejected valid East Stockpile #2 (" + sx + "," + sy + ")");
        string why;
        RequireT2(cap.EstatePlacement(stockPlan, own, buildings, sx, sy, read(sx, sy), out why),
            "EstatePlacement rejected valid East Stockpile #2 (" + sx + "," + sy + "): " + why);

        // Once Stockpile #2's 4 quadrants are built (8 total), reservation releases automatically.
        int[][] quads2 = { new[] { sx - 2, sy - 2 }, new[] { sx + 1, sy - 2 }, new[] { sx - 2, sy + 1 }, new[] { sx + 1, sy + 1 } };
        for (int q = 0; q < quads2.Length; q++) {
            var sp2 = new Building { Id = 200 + q, Owner = 1, Type = Stockpile, X = quads2[q][0], Y = quads2[q][1] };
            buildings.Add(sp2);
            own.Add(sp2);
            PaintBlock(tiles, sp2.Id, sp2.X, sp2.X + 1, sp2.Y, sp2.Y + 1, H);
        }
        RequireT2(!CastleServicePolicy.NeedsStockpileExpansionReservation(own.Where(b => b.Type == Stockpile).ToList(), read),
            "Stockpile #2 reservation should release once 2 stockpiles (8 quadrants) exist");
    }

    private static void CheckStockpile2MultiFaceFallbackAndBarracksAt670_444()
    {
        // Reproduce Run #2 exact Crater Lake state: initial Stockpile #1 [661..665, 450..454] east of Keep (654,448)
        // and Campground [654..660, 456..461], with prebuilt Stone Barracks at (670,444) directly east/NE.
        const int H = 130;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 320 };
        PaintKeepAndDoors(tiles, buildings, home, H);
        buildings.Add(enemy);

        var campground = new Building { Id = 55, Owner = 1, Type = 55, X = 654, Y = 456 };
        buildings.Add(campground);
        for (int px = 654; px <= 660; px++)
            for (int py = 456; py <= 461; py++)
                tiles[T2Key(px, py)] = new E.LogicDebugInfo {
                    structure_layer = campground.Id, path_connection_layer = 1, path_linkage_layer = 255,
                    height_layer = H, default_height_layer = H, logic_layer = 0x8000
                };

        int[][] quads = { new[] { 661, 450 }, new[] { 664, 450 }, new[] { 661, 453 }, new[] { 664, 453 } };
        for (int q = 0; q < quads.Length; q++) {
            var sp = new Building { Id = 100 + q, Owner = 1, Type = Stockpile, X = quads[q][0], Y = quads[q][1] };
            buildings.Add(sp);
            PaintBlock(tiles, sp.Id, sp.X, sp.X + 1, sp.Y, sp.Y + 1, H);
        }

        // Prebuilt Stone Barracks at (670,444) blocking the East face (8x8 [670..677, 444..451] + 6x6 [670..675, 444..449]).
        var barracks = new Building { Id = 90, Owner = 1, Type = StoneBarracks, X = 670, Y = 444 };
        buildings.Add(barracks);
        PaintBlock(tiles, barracks.Id, 666, 677, 444, 455, H); // full East blockage

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(T2Key(x, y), out t) ? t : T2Ground(H);
        };
        var tier1 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, null, 1);
        RequireT2(tier1 != null, "Tier 1 plan failed in Run #2 fallback fixture");
        var cap = CreateLayoutTestCaptain(home, read, tier1);
        var own = buildings.Where(b => b.Owner == 1).ToList();
        var stockPlan = new Plan("stockpile", 12, 24);
        string why;

        // 1. East completely blocked by prebuilt barracks -> must pick unobstructed South (663,457) or North (663,447),
        //    and BOTH LayerPlacement AND EstatePlacement must accept it (even beside Keep + Campground)!
        int sx, sy;
        RequireT2(cap.SelectStockpileExpansionSite(own, buildings, 5000, out sx, out sy),
            "Stockpile #2 failed when East was blocked by Stone Barracks at (670,444)");
        RequireT2((sx == 663 && sy == 457) || (sx == 663 && sy == 447),
            "expected South (663,457) or North (663,447) Stockpile #2 fallback, got (" + sx + "," + sy + ")");
        RequireT2(cap.LayerPlacement(stockPlan, buildings, ref sx, ref sy),
            "LayerPlacement rejected South/North Stockpile #2 fallback (" + sx + "," + sy + ")");
        RequireT2(cap.EstatePlacement(stockPlan, own, buildings, sx, sy, read(sx, sy), out why),
            "EstatePlacement rejected South/North Stockpile #2 fallback (" + sx + "," + sy + "): " + why);

        // 2. Cooldown rotation: putting the chosen cursor on cooldown rotates to the other unobstructed face!
        int firstX = sx, firstY = sy;
        cap.stockpileSiteRetryAfter[EstateCell(firstX, firstY)] = 6200;
        bool rotated = cap.SelectStockpileExpansionSite(own, buildings, 5100, out sx, out sy) && (sx != firstX || sy != firstY);
        if (!rotated) {
            var resNorth = new List<string>();
            for (int px = 661; px <= 665; px++)
                for (int py = 445; py <= 449; py++)
                    if (tier1.Reserved(px, py)) resNorth.Add(px + "," + py);
            var nearSites = tier1.Sites.Where(s => Math.Abs(s.X - 663) <= 15 && Math.Abs(s.Y - 447) <= 15)
                .Select(s => s.Mapper + "@" + s.X + "," + s.Y + (s.TowerAccess ? "(ta)" : "")).ToArray();
            var gates = tier1.Sites.Where(s => s.Mapper == 144 || s.Mapper == 145)
                .Select(s => s.Mapper + "@" + s.X + "," + s.Y).ToArray();
            RequireT2(false, "Stockpile #2 did not rotate away from (" + firstX + "," + firstY + "); got (" + sx + "," + sy +
                "); northReserved=[" + string.Join(" ", resNorth.ToArray()) + "]; gates=[" + string.Join(" ", gates) +
                "]; nearSites=[" + string.Join(" ", nearSites) + "]");
        }
        cap.stockpileSiteRetryAfter.Clear();

        // 3. Block South too -> MUST pick North (663,447) with exact minY-3 adjacency!
        PaintBlock(tiles, 701, 661, 665, 455, 459, H);
        RequireT2(cap.SelectStockpileExpansionSite(own, buildings, 5200, out sx, out sy) && sx == 663 && sy == 447,
            "expected North Stockpile #2 fallback (663,447) when East & South blocked, got (" + sx + "," + sy + ")");
        RequireT2(cap.LayerPlacement(stockPlan, buildings, ref sx, ref sy) &&
            cap.EstatePlacement(stockPlan, own, buildings, sx, sy, read(sx, sy), out why),
            "North Stockpile #2 fallback (663,447) failed LayerPlacement or EstatePlacement");

        // 4. Unblock South and block North -> MUST pick South (663,457) with exact maxY+3 adjacency and pass EstatePlacement!
        for (int px = 661; px <= 665; px++)
            for (int py = 455; py <= 459; py++)
                tiles.Remove(T2Key(px, py));
        PaintBlock(tiles, 702, 661, 665, 445, 449, H);
        RequireT2(cap.SelectStockpileExpansionSite(own, buildings, 5300, out sx, out sy) && sx == 663 && sy == 457,
            "expected South Stockpile #2 fallback (663,457) when East & North blocked, got (" + sx + "," + sy + ")");
        RequireT2(cap.LayerPlacement(stockPlan, buildings, ref sx, ref sy) &&
            cap.EstatePlacement(stockPlan, own, buildings, sx, sy, read(sx, sy), out why),
            "South Stockpile #2 fallback (663,457) failed LayerPlacement or EstatePlacement");

        // 5. Verify 4x4 initial stockpile (661..664, 450..453) AND West fallback when E/N/S are blocked!
        var westTiles = new Dictionary<int, E.LogicDebugInfo>();
        var westStock = new Building { Id = 800, Owner = 1, Type = Stockpile, X = 661, Y = 450 };
        PaintBlock(westTiles, westStock.Id, 661, 664, 450, 453, H);
        PaintBlock(westTiles, 801, 665, 670, 445, 459, H); // East blocked
        PaintBlock(westTiles, 802, 661, 665, 445, 449, H); // North blocked
        PaintBlock(westTiles, 803, 661, 665, 454, 459, H); // South blocked
        Func<int, int, E.LogicDebugInfo> westRead = (x, y) => {
            E.LogicDebugInfo t;
            return westTiles.TryGetValue(T2Key(x, y), out t) ? t : T2Ground(H);
        };
        var westCands = CastleServicePolicy.StockpileExpansionCandidates(new[] { westStock }, westRead, null, null);
        RequireT2(westCands.Count > 0 && westCands[0].X == 658 && westCands[0].Face == 3,
            "expected West Stockpile #2 fallback at x=658 (minX-3) for 4-tile stockpile (661..664,450..453)");
    }

    private static void CheckStockpile2EstateEligibilityAndFallback()
    {
        // QA Finding #1 (Bram & Gideon): own keep at (654,448), another keep at (680,448),
        // initial four stockpile quadrants at (661,450), (664,450), (661,453), (664,453).
        // East (668,452) is closer to the other keep (12 < 14) -> MUST be excluded from BOTH
        // StockpileExpansionReserve AND SelectStockpileExpansionSite / RankedStockpileExpansionSites;
        // South (663,457) (9 < 17) MUST be reserved and selected across clocks 5000, 5600, 6200!
        const int H = 130;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var otherKeep = new Building { Id = 2, Owner = 2, Type = 41, X = 680, Y = 448 };
        PaintKeepAndDoors(tiles, buildings, home, H);
        PaintKeepAndDoors(tiles, buildings, otherKeep, H);

        int[][] quads = { new[] { 661, 450 }, new[] { 664, 450 }, new[] { 661, 453 }, new[] { 664, 453 } };
        for (int q = 0; q < quads.Length; q++) {
            var sp = new Building { Id = 100 + q, Owner = 1, Type = Stockpile, X = quads[q][0], Y = quads[q][1] };
            buildings.Add(sp);
            PaintBlock(tiles, sp.Id, sp.X, sp.X + 1, sp.Y, sp.Y + 1, H);
        }
        // Block North so South (663,457) is the clean eligible face (while East (668,452) is closer to otherKeep).
        PaintBlock(tiles, 710, 661, 665, 445, 449, H);

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(T2Key(x, y), out t) ? t : T2Ground(H);
        };
        var cap = CreateLayoutTestCaptain(home, read, null);
        var own = buildings.Where(b => b.Owner == 1).ToList();
        var stockPlan = new Plan("stockpile", 12, 24);

        var reservedTiles = cap.StockpileExpansionReserve(buildings, null);
        RequireT2(!reservedTiles.Contains(T2Key(668, 452)),
            "StockpileExpansionReserve wrongly reserved out-of-estate East pad (668,452)");
        RequireT2(reservedTiles.Contains(T2Key(663, 457)),
            "StockpileExpansionReserve failed to reserve eligible South pad (663,457)");

        foreach (int clock in new[] { 5000, 5600, 6200 }) {
            int sx, sy;
            RequireT2(cap.SelectStockpileExpansionSite(own, buildings, clock, out sx, out sy),
                "SelectStockpileExpansionSite failed at clock " + clock);
            RequireT2(sx == 663 && sy == 457,
                "expected eligible South pad (663,457) at clock " + clock + ", got (" + sx + "," + sy + ")");
            string why;
            RequireT2(cap.EstatePlacement(stockPlan, own, buildings, sx, sy, read(sx, sy), out why),
                "selected South pad (663,457) failed EstatePlacement: " + why);
        }

        // Standards check: SettlementRequest for StockpileExpansion accepts raw negative status through readback.
        var req = new SettlementRequest { StockpileExpansion = true };
        RequireT2(req.AcceptsRawFailure, "StockpileExpansion SettlementRequest must stay pending through readback on raw status < 0");

        // Ordinary Captain path (frontierName == null): verify rotation away from a silently rejected first choice.
        var ordinaryCap = CreateLayoutTestCaptain(home, read, null);
        ordinaryCap.frontierName = null;
        // Unblock North so both East (668,452), South (663,457), and North (663,447) exist in ordinary mode.
        for (int px = 661; px <= 665; px++)
            for (int py = 445; py <= 449; py++)
                tiles.Remove(T2Key(px, py));
        int ox1, oy1, ox2, oy2;
        RequireT2(ordinaryCap.SelectStockpileExpansionSite(own, buildings, 5000, out ox1, out oy1),
            "ordinary Captain should select an initial stockpile expansion pad");
        ordinaryCap.stockpileSiteRetryAfter[EstateCell(ox1, oy1)] = 5000 + 600;
        RequireT2(ordinaryCap.SelectStockpileExpansionSite(own, buildings, 5100, out ox2, out oy2) &&
            (ox2 != ox1 || oy2 != oy1),
            "ordinary Captain did not rotate away from a rejected first stockpile cursor (" + ox1 + "," + oy1 + ")");
    }

    private static void CheckAlliedGranaryDoesNotMaskSeveredOrchardAndGateFlankBlocksLateralTravel()
    {
        // QA Finding #2 (Bram & Gideon):
        // (a) Allied 2-keep enclosure: Owner 1's orchard is 38 steps from Owner 1's granary,
        //     while Ally (Owner 2)'s granary is only 6 tiles away from Owner 1's orchard.
        //     Cutting Owner 1's orchard off from Owner 1's granary MUST be rejected by ValidateOuterTierPlan!
        // (b) Virtual gate overlay MUST model solid gate flanks (!passage) as impassable masonry
        //     (path_connection_layer == 0, structure_layer == 0) so lateral travel cannot leak through flanks!
        const int H = 130;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var keep1 = new Building { Id = 1, Owner = 1, Type = 41, X = 400, Y = 400 };
        var keep2 = new Building { Id = 2, Owner = 2, Type = 41, X = 445, Y = 400 };
        var enemy = new Building { Id = 3, Owner = 3, Type = 41, X = 180, Y = 400 };
        var gran1 = new Building { Id = 19, Owner = 1, Type = 19, X = 392, Y = 400 };
        var gran2 = new Building { Id = 29, Owner = 2, Type = 19, X = 426, Y = 400 };
        var orchard1 = new Building { Id = 30, Owner = 1, Type = 30, X = 434, Y = 400 };
        PaintKeepAndDoors(tiles, buildings, keep1, H);
        PaintKeepAndDoors(tiles, buildings, keep2, H);
        buildings.Add(enemy);
        buildings.Add(gran1);
        buildings.Add(gran2);
        buildings.Add(orchard1);
        PaintBlock(tiles, gran1.Id, gran1.X, gran1.X + 3, gran1.Y, gran1.Y + 3, H);
        PaintBlock(tiles, gran2.Id, gran2.X, gran2.X + 3, gran2.Y, gran2.Y + 3, H);
        PaintBlock(tiles, orchard1.Id, orchard1.X, orchard1.X + 2, orchard1.Y, orchard1.Y + 2, H);
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(T2Key(x, y), out t) ? t : T2Ground(H);
        };

        var keeps = new List<Building> { keep1, keep2 };
        var tier1 = TeamEnclosure.Layered(keeps, enemy, buildings, read, null, 1);
        RequireT2(tier1 != null, "allied 2-keep Tier 1 failed");
        int nextId = 900;
        MaterializeEnclosure(tier1, tiles, buildings, read, ref nextId, includeTowers: false);

        // Build a synthetic candidate outer plan with a vertical wall at x=420 (between gran1 at 392 and
        // orchard1 at 434, with cliffs above/below so NO route reaches orchard1 from gran1), while Ally gran2
        // at x=426 sits right beside orchard1 on the SAME side of the wall!
        for (int py = 320; py <= 480; py++) {
            if (py < 395 || py > 406) tiles[T2Key(420, py)] = T2Cliff(H);
        }
        var captureMethod = typeof(TeamEnclosure).GetMethod("CaptureOuterBaseline", BindingFlags.NonPublic | BindingFlags.Static);
        var validateMethod = typeof(TeamEnclosure).GetMethod("ValidateOuterTierPlan", BindingFlags.NonPublic | BindingFlags.Static);
        var overlayMethod = typeof(TeamEnclosure).GetMethod("BuildVirtualPlanOverlay", BindingFlags.NonPublic | BindingFlags.Static);
        RequireT2(captureMethod != null && validateMethod != null && overlayMethod != null,
            "missing internal Tier 2 validation methods for QA regression probe");

        object baseline = captureMethod.Invoke(null, new object[] { tier1, buildings, read });
        var fakeOuter = TeamEnclosure.Import(tier1.Export(), keeps);
        // Add vertical wall sites across y=395..406 at x=420 severing gran1 from orchard1 (while gran2 stays 6 tiles away).
        for (int py = 395; py <= 406; py++)
            fakeOuter.Sites.Add(new TeamEnclosure.Site { X = 420, Y = py, Mapper = 25 });
        bool accepted = (bool)validateMethod.Invoke(null, new object[] { fakeOuter, tier1, buildings, read, baseline });
        RequireT2(!accepted,
            "ValidateOuterTierPlan accepted a wall severing Owner 1's orchard from Owner 1's granary because Ally Owner 2's granary was nearby");

        // Verify fuzzy workplace endpoint guard: wall off orchard1's exact 3x3 observed perimeter at [433..437, 399..403]
        // (leaving 438 open inside old wp.X+4 span) and verify ValidateOuterTierPlan rejects it!
        var fakeBox = TeamEnclosure.Import(tier1.Export(), keeps);
        for (int px = 433; px <= 437; px++) {
            fakeBox.Sites.Add(new TeamEnclosure.Site { X = px, Y = 399, Mapper = 25 });
            fakeBox.Sites.Add(new TeamEnclosure.Site { X = px, Y = 403, Mapper = 25 });
        }
        for (int py = 400; py <= 402; py++) {
            fakeBox.Sites.Add(new TeamEnclosure.Site { X = 433, Y = py, Mapper = 25 });
            fakeBox.Sites.Add(new TeamEnclosure.Site { X = 437, Y = py, Mapper = 25 });
        }
        bool acceptedBoxed = (bool)validateMethod.Invoke(null, new object[] { fakeBox, tier1, buildings, read, baseline });
        RequireT2(!acceptedBoxed,
            "ValidateOuterTierPlan accepted a wall boxing off orchard1's actual footprint because an unrelated cell within wp.X+4 remained reachable");

        // Verify virtual gate overlay blocks lateral travel through solid gate flanks (!passage).
        var gatePlan = TeamEnclosure.Import(tier1.Export(), keeps);
        gatePlan.Sites.Clear();
        gatePlan.Sites.Add(new TeamEnclosure.Site { X = 420, Y = 400, Mapper = 145 }); // E/W gate: passage is dy==0 (y=400), flanks are y=398,399,401,402
        object[] overlayArgs = new object[] { gatePlan, buildings, read, null, null };
        overlayMethod.Invoke(null, overlayArgs);
        var vRead = (Func<int, int, E.LogicDebugInfo>)overlayArgs[4];
        var centerTile = vRead(420, 400);
        var flankTile = vRead(420, 399);
        RequireT2(centerTile.structure_layer < 0 && centerTile.path_connection_layer > 0 && (centerTile.path_linkage_layer & (1 | 16)) == 0,
            "virtual E/W gate centerline should carry virtual gate structure ID and pass-through E/W linkage only");
        RequireT2(flankTile.structure_layer == 0 && flankTile.path_connection_layer == 0 && flankTile.path_linkage_layer == 0,
            "virtual E/W gate solid flank must be impassable masonry (path_connection_layer=0, structure_layer=0)");
    }

    private static void CheckCurtainGateFirstHoldbackAndResourceRoadGate()
    {
        // QA Finding #3 (Bram & Gideon):
        // 1. Planned stone gate overlapping a resource road MUST NOT be vetoed by CurtainSiteBlockedByResourceRoad.
        // 2. While any planned Tier 2 gate is unbuilt (or closed), CurtainWallBlockedByUnbuiltGate MUST hold back:
        //    - wall sites inside the unbuilt gate's 5x5 footprint (even for repairs), and
        //    - non-repair curtain wall sites (including surveyed worker crossings) until all planned gates are observed usable.
        // 3. Once all planned gates are physically observed standing and open, wall construction proceeds cleanly.
        const int H = 130;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 448 };
        PaintKeepAndDoors(tiles, buildings, home, H);
        buildings.Add(enemy);
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(T2Key(x, y), out t) ? t : T2Ground(H);
        };
        var tier1 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, null, 1);
        RequireT2(tier1 != null, "Tier 1 failed in curtain gate-first fixture");
        int nextId = 950;
        MaterializeEnclosure(tier1, tiles, buildings, read, ref nextId, includeTowers: false);
        var tier2 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, tier1, 2);
        RequireT2(tier2 != null, "Tier 2 failed in curtain gate-first fixture");

        var cap = CreateLayoutTestCaptain(home, read, tier2);
        cap.previousPerimeters.Add(tier1);
        cap.ringStage = 2;
        cap.curtain = tier2.Sites.Select(s => new Site { X = s.X, Y = s.Y, Mapper = s.Mapper, TowerAccess = s.TowerAccess }).ToList();

        var gateSite = cap.curtain.First(s => s.Mapper == GateEastWestMapper || s.Mapper == GateNorthSouthMapper);
        var footprintWall = cap.curtain.FirstOrDefault(s => s.Mapper == WallMapper && !s.TowerAccess &&
            SupportDistance(s.X, s.Y, gateSite.X, gateSite.Y) <= 3);
        var crossingWall = cap.curtain.First(s => s.Mapper == WallMapper && !s.TowerAccess &&
            SupportDistance(s.X, s.Y, gateSite.X, gateSite.Y) > 10);

        // Resource road overlapping the planned stone gate must NOT veto the gate, while a non-gate tower is vetoed.
        cap.resourcePerimeter = tier1;
        cap.resourceRoads.Add(gateSite.X * 800 + gateSite.Y);
        RequireT2(!cap.CurtainSiteBlockedByResourceRoad(gateSite),
            "planned stone gate on a reserved resource road was wrongly vetoed");
        var towerOnRoad = new Site { X = gateSite.X, Y = gateSite.Y, Mapper = LookoutTowerMapper };
        RequireT2(cap.CurtainSiteBlockedByResourceRoad(towerOnRoad),
            "non-gate lookout tower on a reserved resource road should still be blocked");

        // Before Tier 2 gates are standing: BOTH gate footprint walls AND worker-crossing walls are held back.
        if (footprintWall != null) {
            RequireT2(cap.CurtainWallBlockedByUnbuiltGate(footprintWall, buildings, false),
                "wall inside unbuilt gate footprint was not held back");
            RequireT2(cap.CurtainWallBlockedByUnbuiltGate(footprintWall, buildings, true),
                "wall inside unbuilt gate footprint was not held back even during repair");
        }
        RequireT2(cap.CurtainWallBlockedByUnbuiltGate(crossingWall, buildings, false),
            "Tier 2 worker-crossing wall was not held back while replacement gate was still unbuilt");
        RequireT2(!cap.CurtainWallBlockedByUnbuiltGate(crossingWall, buildings, true),
            "observed breach repair outside unbuilt gate footprint should remain permitted");

        // Build all planned Tier 2 gates (both buildings AND native 5x5 tile footprints with open passage links).
        var builtGates = new List<Tuple<TeamEnclosure.Site, Building>>();
        var gateSites = tier2.Sites.Where(s => s.Mapper == 144 || s.Mapper == 145).ToList();
        Action<TeamEnclosure.Site, Building, bool, bool> paintGate = (gs, gb, openLinks, wrongOrientation) => {
            bool ew = gs.Mapper == 145;
            if (wrongOrientation) ew = !ew;
            int axisBits = ew ? (0x04 | 0x40) : (0x01 | 0x10);
            for (int dx = -2; dx <= 2; dx++) {
                for (int dy = -2; dy <= 2; dy++) {
                    bool passage = ew ? (dy == 0) : (dx == 0);
                    tiles[T2Key(gs.X + dx, gs.Y + dy)] = new E.LogicDebugInfo {
                        structure_layer = gb.Id,
                        path_connection_layer = 1,
                        path_linkage_layer = (passage && openLinks) ? axisBits : 0,
                        height_layer = H + 90,
                        default_height_layer = H,
                        wall_gfx_layer = 1,
                        logic_layer = 0x8000
                    };
                }
            }
            // Threshold ground tiles at step = -3 and +3 along planned orientation.
            int gdx = gs.Mapper == 145 ? 1 : 0, gdy = 1 - gdx;
            int fwd = gdx == 1 ? 0x04 : 0x10, bck = gdx == 1 ? 0x40 : 0x01;
            var negT = T2Ground(H);
            var posT = T2Ground(H);
            if (!openLinks) {
                negT.path_linkage_layer &= ~fwd;
                posT.path_linkage_layer &= ~bck;
            }
            tiles[T2Key(gs.X - 3 * gdx, gs.Y - 3 * gdy)] = negT;
            tiles[T2Key(gs.X + 3 * gdx, gs.Y + 3 * gdy)] = posT;
        };

        // Mark gate #0 as owned by an ALLY (seat 4, in alliedLords, NOT in local closedWorkerGates).
        cap.alliedLords.Add(4);
        for (int i = 0; i < gateSites.Count; i++) {
            var g = gateSites[i];
            int owner = i == 0 ? 4 : 1;
            var gb = new Building { Id = nextId++, Owner = owner, Type = 46, X = g.X - 2, Y = g.Y - 2 };
            buildings.Add(gb);
            builtGates.Add(Tuple.Create(g, gb));
            paintGate(g, gb, true, false);
        }

        // 1. Standing gates physically open -> walls unblocked!
        RequireT2(!cap.CurtainWallBlockedByUnbuiltGate(crossingWall, buildings, false),
            "Tier 2 curtain wall remained blocked after all planned replacement gates were observed standing and open");

        // 2. Local Captain closes its own gate in closedWorkerGates -> held back!
        if (builtGates.Count > 1) {
            var ownGate = builtGates[1].Item2;
            cap.closedWorkerGates[ownGate.Id] = new ClosedWorkerGate { X = ownGate.X, Y = ownGate.Y, LastDanger = 99999 };
            RequireT2(cap.CurtainWallBlockedByUnbuiltGate(crossingWall, buildings, false),
                "Tier 2 crossing wall should remain held back while a locally closed gate is recorded");
            cap.closedWorkerGates.Clear();
        }

        // 3. Round 2 QA Blocker #2: ALLIED standing gate physically LOCKED natively (positive path_connection_layer,
        //    both doorway links removed, NOT in local closedWorkerGates) -> MUST stay held back!
        var alliedSite = builtGates[0].Item1;
        var alliedGate = builtGates[0].Item2;
        paintGate(alliedSite, alliedGate, false, false);
        RequireT2(cap.CurtainWallBlockedByUnbuiltGate(crossingWall, buildings, false),
            "Tier 2 crossing wall resumed while standing allied replacement gate was physically locked natively");

        // 4. Standing gate with WRONG orientation at planned center -> MUST stay held back!
        paintGate(alliedSite, alliedGate, true, true);
        RequireT2(cap.CurtainWallBlockedByUnbuiltGate(crossingWall, buildings, false),
            "Tier 2 crossing wall resumed when standing replacement gate had the wrong passage orientation");

        // 5. Restore native open doorway links at planned center & orientation -> walls unblocked cleanly!
        paintGate(alliedSite, alliedGate, true, false);
        RequireT2(!cap.CurtainWallBlockedByUnbuiltGate(crossingWall, buildings, false),
            "Tier 2 curtain wall remained blocked after allied replacement gate reopened natively");
    }

    private static void CheckGranaryObservedDoorwayLinkageProtectsSoleEntrance()
    {
        // Round 2 QA Blocker #1 (Bram & Gideon) + Dairy(33)/OxTether(4) follow-up:
        // 1. Granary with directional doorway linkage observed on its sole entrance tile must NOT allow
        //    ValidateOuterTierPlan, public TeamEnclosure.Layered, or TryBypass to place a wall across that
        //    sole linked doorway even when walkable ground remains open beside the rest of the granary facade.
        // 2. Dairy Farm (33) -> Granary (19) and Ox Tether (4) -> Stockpile (10) routes are protected too.
        const int H = 130;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 400, Y = 400 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 180, Y = 400 };
        PaintKeepAndDoors(tiles, buildings, home, H);
        buildings.Add(enemy);

        // Build Tier 1 around keep (400,400) first.
        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(T2Key(x, y), out t) ? t : T2Ground(H);
        };
        var tier1 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, null, 1);
        RequireT2(tier1 != null, "granary doorway fixture Tier 1 failed");
        int nextId = 1300;
        MaterializeEnclosure(tier1, tiles, buildings, read, ref nextId, includeTowers: false);

        // Place owned Granary at (357,380) (matching Gideon's probe) with ONLY ONE linked doorway:
        // tile (357,381) has West link 0x40 to (356,381); all other 15 granary tiles have linkage=0,
        // while surrounding ground on all 4 sides of the granary facade stays completely walkable!
        var granary = new Building { Id = 19, Owner = 1, Type = 19, X = 357, Y = 380 };
        var orchard = new Building { Id = 32, Owner = 1, Type = 32, X = 325, Y = 380 };
        var dairy = new Building { Id = 33, Owner = 1, Type = 33, X = 325, Y = 392 };
        var stockpile = new Building { Id = 10, Owner = 1, Type = 10, X = 390, Y = 400 };
        var oxTether = new Building { Id = 4, Owner = 1, Type = 4, X = 330, Y = 410 };
        buildings.Add(granary);
        buildings.Add(orchard);
        buildings.Add(dairy);
        buildings.Add(stockpile);
        buildings.Add(oxTether);
        PaintBlock(tiles, granary.Id, granary.X, granary.X + 3, granary.Y, granary.Y + 3, H);
        // Set observed directional doorway linkage ONLY at (357,381) pointing West (0x40) to (356,381).
        var doorTile = tiles[T2Key(357, 381)];
        doorTile.path_linkage_layer = 0x40;
        tiles[T2Key(357, 381)] = doorTile;
        PaintBlock(tiles, orchard.Id, orchard.X, orchard.X + 2, orchard.Y, orchard.Y + 2, H);
        PaintBlock(tiles, dairy.Id, dairy.X, dairy.X + 2, dairy.Y, dairy.Y + 2, H);
        PaintBlock(tiles, stockpile.Id, stockpile.X, stockpile.X + 3, stockpile.Y, stockpile.Y + 3, H);
        PaintBlock(tiles, oxTether.Id, oxTether.X, oxTether.X + 2, oxTether.Y, oxTether.Y + 2, H);

        var captureMethod = typeof(TeamEnclosure).GetMethod("CaptureOuterBaseline", BindingFlags.NonPublic | BindingFlags.Static);
        var validateMethod = typeof(TeamEnclosure).GetMethod("ValidateOuterTierPlan", BindingFlags.NonPublic | BindingFlags.Static);
        RequireT2(captureMethod != null && validateMethod != null, "missing outer validation methods");

        // (a) ValidateOuterTierPlan MUST reject a wall at (356,381) blocking the granary's sole linked approach
        //     even though walkable ground remains open on all other sides of the granary facade!
        object baseline = captureMethod.Invoke(null, new object[] { tier1, buildings, read });
        var wallOnDoorway = TeamEnclosure.Import(tier1.Export(), new List<Building> { home });
        wallOnDoorway.Sites.Add(new TeamEnclosure.Site { X = 356, Y = 381, Mapper = 25 });
        bool acceptedDoorWall = (bool)validateMethod.Invoke(null, new object[] { wallOnDoorway, tier1, buildings, read, baseline });
        RequireT2(!acceptedDoorWall,
            "ValidateOuterTierPlan approved a wall at (356,381) blocking the granary's sole linked entrance");

        // (b) Public TeamEnclosure.Layered MUST NOT emit a wall blocking (356,381), and TryBypass must never route onto it!
        var tier2 = TeamEnclosure.Layered(new List<Building> { home }, enemy, buildings, read, tier1, 2);
        RequireT2(tier2 != null, "Tier 2 should find a valid outer radius preserving the granary doorway at (356,381)");
        RequireT2(!tier2.Sites.Any(s => s.Mapper == 25 && !s.TowerAccess && s.X == 356 && s.Y == 381),
            "public TeamEnclosure.Layered emitted a wall at (356,381) blocking the granary's sole linked doorway");
        var westNearDoor = tier2.Sites.FirstOrDefault(s => s.Mapper == 25 && !s.TowerAccess && s.X < 357 && s.Y == 381);
        if (westNearDoor != null) {
            tiles[T2Key(westNearDoor.X, westNearDoor.Y)] = new E.LogicDebugInfo {
                structure_layer = 997, path_connection_layer = 0, path_linkage_layer = 0,
                height_layer = H, default_height_layer = H, logic_layer = 0x8000
            };
            tier2.TryBypass(westNearDoor.X, westNearDoor.Y, buildings, read, new[] { tier1 });
            RequireT2(!tier2.Sites.Any(s => s.Mapper == 25 && !s.TowerAccess && s.X == 356 && s.Y == 381),
                "TryBypass routed a wall onto the granary's sole linked doorway at (356,381)");
            tiles.Remove(T2Key(westNearDoor.X, westNearDoor.Y));
        }

        // (c) Dairy Farm (33) and Ox Tether (4): boxing off either workplace MUST be rejected by ValidateOuterTierPlan!
        var wallBoxDairy = TeamEnclosure.Import(tier1.Export(), new List<Building> { home });
        for (int px = dairy.X - 1; px <= dairy.X + 3; px++) {
            wallBoxDairy.Sites.Add(new TeamEnclosure.Site { X = px, Y = dairy.Y - 1, Mapper = 25 });
            wallBoxDairy.Sites.Add(new TeamEnclosure.Site { X = px, Y = dairy.Y + 3, Mapper = 25 });
        }
        for (int py = dairy.Y; py <= dairy.Y + 2; py++) {
            wallBoxDairy.Sites.Add(new TeamEnclosure.Site { X = dairy.X - 1, Y = py, Mapper = 25 });
            wallBoxDairy.Sites.Add(new TeamEnclosure.Site { X = dairy.X + 3, Y = py, Mapper = 25 });
        }
        RequireT2(!(bool)validateMethod.Invoke(null, new object[] { wallBoxDairy, tier1, buildings, read, baseline }),
            "ValidateOuterTierPlan accepted a wall isolating Dairy Farm (type 33) from its granary");

        var wallBoxTether = TeamEnclosure.Import(tier1.Export(), new List<Building> { home });
        for (int px = oxTether.X - 1; px <= oxTether.X + 3; px++) {
            wallBoxTether.Sites.Add(new TeamEnclosure.Site { X = px, Y = oxTether.Y - 1, Mapper = 25 });
            wallBoxTether.Sites.Add(new TeamEnclosure.Site { X = px, Y = oxTether.Y + 3, Mapper = 25 });
        }
        for (int py = oxTether.Y; py <= oxTether.Y + 2; py++) {
            wallBoxTether.Sites.Add(new TeamEnclosure.Site { X = oxTether.X - 1, Y = py, Mapper = 25 });
            wallBoxTether.Sites.Add(new TeamEnclosure.Site { X = oxTether.X + 3, Y = py, Mapper = 25 });
        }
        RequireT2(!(bool)validateMethod.Invoke(null, new object[] { wallBoxTether, tier1, buildings, read, baseline }),
            "ValidateOuterTierPlan accepted a wall isolating Ox Tether (type 4) from its stockpile");
    }

    private static void CheckMultiOwnerCapacityReservationAndSurplusLookoutClearance()
    {
        // QA Additional Notes (Bram & Gideon):
        // 1. Two allied seats with 4 starting stockpile quadrants each (8 total) MUST still reserve
        //    each owner's Stockpile #2 expansion pad inside shared Tier 1 Capacity!
        // 2. Late Tier 2 AddSurplusLookout MUST respect inner-ring gate outlets on both tower footprint and stairs!
        const int H = 130;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var keep1 = new Building { Id = 1, Owner = 1, Type = 41, X = 400, Y = 400 };
        var keep2 = new Building { Id = 2, Owner = 2, Type = 41, X = 444, Y = 400 };
        var enemy = new Building { Id = 3, Owner = 3, Type = 41, X = 180, Y = 400 };
        PaintKeepAndDoors(tiles, buildings, keep1, H);
        PaintKeepAndDoors(tiles, buildings, keep2, H);
        buildings.Add(enemy);

        // 4 starting stockpile quadrants for Owner 1 AND 4 starting stockpile quadrants for Owner 2 (8 total).
        int[][] q1 = { new[] { 407, 402 }, new[] { 410, 402 }, new[] { 407, 405 }, new[] { 410, 405 } };
        int[][] q2 = { new[] { 451, 402 }, new[] { 454, 402 }, new[] { 451, 405 }, new[] { 454, 405 } };
        for (int i = 0; i < 4; i++) {
            var s1 = new Building { Id = 110 + i, Owner = 1, Type = Stockpile, X = q1[i][0], Y = q1[i][1] };
            var s2 = new Building { Id = 120 + i, Owner = 2, Type = Stockpile, X = q2[i][0], Y = q2[i][1] };
            buildings.Add(s1); buildings.Add(s2);
            PaintBlock(tiles, s1.Id, s1.X, s1.X + 1, s1.Y, s1.Y + 1, H);
            PaintBlock(tiles, s2.Id, s2.X, s2.X + 1, s2.Y, s2.Y + 1, H);
        }
        // Block North & South of Owner 1's stockpile so East (414,404) [412..416, 402..406] is Owner 1's sole pad.
        PaintBlock(tiles, 720, 407, 411, 397, 401, H);
        PaintBlock(tiles, 721, 407, 411, 407, 411, H);
        // Block North & South of Owner 2's stockpile so East (458,404) [456..460, 402..406] is Owner 2's sole pad.
        PaintBlock(tiles, 722, 451, 455, 397, 401, H);
        PaintBlock(tiles, 723, 451, 455, 407, 411, H);

        Func<int, int, E.LogicDebugInfo> read = (x, y) => {
            E.LogicDebugInfo t;
            return tiles.TryGetValue(T2Key(x, y), out t) ? t : T2Ground(H);
        };
        var alliedTier1 = TeamEnclosure.Layered(new List<Building> { keep1, keep2 }, enemy, buildings, read, null, 1);
        RequireT2(alliedTier1 != null, "multi-owner Tier 1 plan failed");
        var pads = alliedTier1.Capacity(buildings, read, 1);
        foreach (var pad in pads) {
            bool hitsOwner1 = pad.X + 3 >= 412 && pad.X - 3 <= 416 && pad.Y + 3 >= 402 && pad.Y - 3 <= 406;
            bool hitsOwner2 = pad.X + 3 >= 456 && pad.X - 3 <= 460 && pad.Y + 3 >= 402 && pad.Y - 3 <= 406;
            RequireT2(!hitsOwner1 && !hitsOwner2,
                "multi-owner Tier 1 Capacity pad (" + pad.X + "," + pad.Y + ") overlapped a seat's Stockpile #2 pad when allies pooled >= 8 quadrants");
        }

        // Late Tier 2 AddSurplusLookout must respect inner-ring gate outlets on tower footprint & stair landing.
        var soloTiles = new Dictionary<int, E.LogicDebugInfo>();
        var soloBuildings = new List<Building>();
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var foe = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 448 };
        PaintKeepAndDoors(soloTiles, soloBuildings, home, H);
        soloBuildings.Add(foe);
        Func<int, int, E.LogicDebugInfo> soloRead = (x, y) => {
            E.LogicDebugInfo t;
            return soloTiles.TryGetValue(T2Key(x, y), out t) ? t : T2Ground(H);
        };
        var t1 = TeamEnclosure.Layered(new List<Building> { home }, foe, soloBuildings, soloRead, null, 1);
        RequireT2(t1 != null, "surplus lookout fixture Tier 1 failed");
        int nid = 1200;
        MaterializeEnclosure(t1, soloTiles, soloBuildings, soloRead, ref nid, includeTowers: false);
        var t2 = TeamEnclosure.Layered(new List<Building> { home }, foe, soloBuildings, soloRead, t1, 2);
        RequireT2(t2 != null, "surplus lookout fixture Tier 2 failed");
        MaterializeEnclosure(t2, soloTiles, soloBuildings, soloRead, ref nid, includeTowers: false);
        var priorSites = new HashSet<TeamEnclosure.Site>(t2.Sites);
        // Repeatedly add surplus lookouts, assert at least one lookout+access+stair was added,
        // and inspect the actual newly added sites by identity snapshot (not Sites.Skip).
        int addedLookouts = 0;
        for (int k = 0; k < 4; k++) {
            if (!t2.AddSurplusLookout(soloBuildings, soloRead, null, new[] { t1 })) break;
            addedLookouts++;
        }
        RequireT2(addedLookouts > 0, "surplus lookout fixture should admit at least one surplus lookout");
        var newlyAdded = t2.Sites.Where(s => !priorSites.Contains(s)).ToList();
        RequireT2(newlyAdded.Any(s => s.Mapper == 110) &&
            newlyAdded.Any(s => s.Mapper == 25 && s.TowerAccess) &&
            newlyAdded.Any(s => s.Mapper == 27),
            "AddSurplusLookout must add a lookout (110), tower-access wall (25), and stair (27)");
        foreach (var s in newlyAdded) {
            if (s.Mapper == 110 || s.Mapper == 113) {
                int r = s.Mapper == 113 ? 3 : 2;
                for (int dx = -r; dx <= r; dx++)
                    for (int dy = -r; dy <= r; dy++)
                        RequireT2(!t1.BlocksGateOutlet(s.X + dx, s.Y + dy, true),
                            "AddSurplusLookout placed tower overlapping inner gate outlet at (" + (s.X + dx) + "," + (s.Y + dy) + ")");
            } else if (s.Mapper == 27) {
                int stepX = Math.Sign(s.EndX - s.X), stepY = Math.Sign(s.EndY - s.Y);
                int len = Math.Max(Math.Abs(s.EndX - s.X), Math.Abs(s.EndY - s.Y));
                for (int i = 0; i <= len; i++)
                    RequireT2(!t1.BlocksGateOutlet(s.X + i * stepX, s.Y + i * stepY, true),
                        "AddSurplusLookout placed stair overlapping inner gate outlet at (" + (s.X + i * stepX) + "," + (s.Y + i * stepY) + ")");
            } else {
                RequireT2(!t1.BlocksGateOutlet(s.X, s.Y, true),
                    "AddSurplusLookout placed access wall overlapping inner gate outlet at (" + s.X + "," + s.Y + ")");
            }
        }
    }

    private static void CheckSurplusLookoutPreservesOrchardAndGranaryRoutes()
    {
        // Round 3 QA Blocker (Cora & Gideon):
        // On a functional Tier 1 + sealed/accessible Tier 2 with production Capacity reservations,
        // AddSurplusLookout MUST validate its proposed tower, access wall, AND full stair run against
        // existing owned food/haul routes before committing!
        const int H = 130;
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var foe = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 448 };

        // Step 0: Probe clean sealed Tier 2 to discover the exact first surplus lookout + access wall + stair run.
        var probeTiles = new Dictionary<int, E.LogicDebugInfo>();
        var probeBuildings = new List<Building>();
        PaintKeepAndDoors(probeTiles, probeBuildings, home, H);
        probeBuildings.Add(foe);
        Func<int, int, E.LogicDebugInfo> probeRead = (x, y) => {
            E.LogicDebugInfo t;
            return probeTiles.TryGetValue(T2Key(x, y), out t) ? t : T2Ground(H);
        };
        var t1Probe = TeamEnclosure.Layered(new List<Building> { home }, foe, probeBuildings, probeRead, null, 1);
        RequireT2(t1Probe != null, "surplus route probe Tier 1 failed");
        int probeId = 1400;
        MaterializeEnclosure(t1Probe, probeTiles, probeBuildings, probeRead, ref probeId, includeTowers: false);
        var t2Probe = TeamEnclosure.Layered(new List<Building> { home }, foe, probeBuildings, probeRead, t1Probe, 2);
        RequireT2(t2Probe != null, "surplus route probe Tier 2 failed");
        MaterializeEnclosure(t2Probe, probeTiles, probeBuildings, probeRead, ref probeId, includeTowers: false);
        var reservedCap = t1Probe.Capacity(probeBuildings, probeRead, 1)
            .Concat(t2Probe.Capacity(probeBuildings, probeRead, 2)).ToList();
        var probeBefore = new HashSet<TeamEnclosure.Site>(t2Probe.Sites);
        RequireT2(t2Probe.AddSurplusLookout(probeBuildings, probeRead, reservedCap, new[] { t1Probe }),
            "surplus route probe expected a baseline surplus lookout addition");
        var probeAdded = t2Probe.Sites.Where(s => !probeBefore.Contains(s)).ToList();
        var probeTower = probeAdded.FirstOrDefault(s => s.Mapper == 110);
        var probeAccess = probeAdded.FirstOrDefault(s => s.Mapper == 25 && s.TowerAccess);
        var probeStair = probeAdded.FirstOrDefault(s => s.Mapper == 27);
        RequireT2(probeTower != null && probeAccess != null && probeStair != null,
            "surplus route probe did not emit lookout + access wall + stair");

        int stDx = Math.Sign(probeStair.EndX - probeStair.X);
        int stDy = Math.Sign(probeStair.EndY - probeStair.Y);
        int midX = probeStair.X + 2 * stDx, midY = probeStair.Y + 2 * stDy;

        // Subtest A (Cora #1): Sole linked route from an owned orchard to an owned granary passes through the
        // proposed surplus lookout / access wall corridor (leaving probeTower's 5x5 footprint and stair tiles
        // completely open to survey.Footprint/survey.Open so route validation itself must reject the cut!).
        {
            var tiles = new Dictionary<int, E.LogicDebugInfo>(probeTiles);
            var buildings = new List<Building>(probeBuildings);
            int perpX = stDy != 0 ? 1 : 0, perpY = stDx != 0 ? 1 : 0;
            // Place a granary strictly OUTSIDE probeTower's 5x5 footprint [tx-2..tx+2, ty-2..ty+2],
            // directly adjacent to probeStair start (probeStair.X, probeStair.Y) = edge+1 from tower center,
            // with sole linked doorway opening onto (probeStair.X, probeStair.Y) (Cora's stair-start case)
            // AND verify the route cannot be severed by tower, access wall, or stair!
            int sx0 = probeStair.X, sy0 = probeStair.Y;
            int gx = stDx < 0 ? sx0 - 3 : stDx > 0 ? sx0 : sx0 + perpX;
            int gy = stDy < 0 ? sy0 - 3 : stDy > 0 ? sy0 : sy0 + perpY;
            var gran = new Building { Id = 19, Owner = 1, Type = 19, X = gx, Y = gy };
            var orchard = new Building { Id = 32, Owner = 1, Type = 32, X = 581, Y = 463 };
            buildings.Add(gran);
            buildings.Add(orchard);
            PaintBlock(tiles, gran.Id, gran.X, gran.X + 3, gran.Y, gran.Y + 3, H);
            int doorX = sx0 + perpX, doorY = sy0 + perpY;
            RequireT2(tiles[T2Key(doorX, doorY)].structure_layer == gran.Id,
                "stair-start granary doorway tile (" + doorX + "," + doorY + ") not inside granary footprint");
            int doorLink = sx0 > doorX ? 0x04 : sx0 < doorX ? 0x40 : sy0 > doorY ? 0x10 : 0x01;
            var dt = tiles[T2Key(doorX, doorY)];
            dt.path_linkage_layer = doorLink;
            tiles[T2Key(doorX, doorY)] = dt;
            PaintBlock(tiles, orchard.Id, orchard.X, orchard.X + 2, orchard.Y, orchard.Y + 2, H);

            // Confirm probeTower's entire 5x5 footprint AND probeAccess AND probeStair remain completely unobstructed!
            for (int dx = -2; dx <= 2; dx++)
                for (int dy = -2; dy <= 2; dy++)
                    RequireT2(!tiles.ContainsKey(T2Key(probeTower.X + dx, probeTower.Y + dy)) ||
                        tiles[T2Key(probeTower.X + dx, probeTower.Y + dy)].structure_layer == 0,
                        "granary overlapped probeTower footprint in Subtest A");

            Func<int, int, E.LogicDebugInfo> read = (x, y) => {
                E.LogicDebugInfo t;
                return tiles.TryGetValue(T2Key(x, y), out t) ? t : T2Ground(H);
            };
            int beforeSteps = ShortestGroundSteps(sx0, sy0,
                (px, py) => Math.Abs(px - (orchard.X + 1)) <= 2 && Math.Abs(py - (orchard.Y + 1)) <= 2,
                buildings, read, 540, 740, 340, 560);
            RequireT2(beforeSteps > 0 && beforeSteps < 200,
                "stair-start surplus fixture needs a valid baseline orchard route (got " + beforeSteps + ")");

            var t2Copy = TeamEnclosure.Import(t2Probe.Export(), new List<Building> { home });
            t2Copy.Sites.RemoveAll(s =>
                (s.Mapper == 110 && s.X == probeTower.X && s.Y == probeTower.Y) ||
                (s.Mapper == 25 && s.TowerAccess && s.X == probeAccess.X && s.Y == probeAccess.Y) ||
                (s.Mapper == 27 && s.X == probeStair.X && s.Y == probeStair.Y));
            var before = new HashSet<TeamEnclosure.Site>(t2Copy.Sites);
            bool addedAny = t2Copy.AddSurplusLookout(buildings, read, reservedCap, new[] { t1Probe });
            RequireT2(addedAny, "AddSurplusLookout should pick a safe alternate stair direction or lookout site");
            var added = t2Copy.Sites.Where(s => !before.Contains(s)).ToList();
            RequireT2(added.Any(s => s.Mapper == 110) && added.Any(s => s.Mapper == 25 && s.TowerAccess) && added.Any(s => s.Mapper == 27),
                "safe surplus lookout fallback did not emit tower + access wall + stair");
            foreach (var s in added) {
                if (s.Mapper == 110 || s.Mapper == 113) {
                    int r = s.Mapper == 113 ? 3 : 2;
                    PaintBlock(tiles, 1800, s.X - r, s.X + r, s.Y - r, s.Y + r, H);
                } else if (s.Mapper == 27) {
                    int sx = Math.Sign(s.EndX - s.X), sy = Math.Sign(s.EndY - s.Y);
                    int len = Math.Max(Math.Abs(s.EndX - s.X), Math.Abs(s.EndY - s.Y));
                    for (int i = 0; i <= len; i++)
                        tiles[T2Key(s.X + i * sx, s.Y + i * sy)] = new E.LogicDebugInfo {
                            path_connection_layer = 1, path_linkage_layer = 0,
                            height_layer = H + 74, default_height_layer = H, wall_gfx_layer = 1, logic_layer = 0x8000
                        };
                } else if (s.Mapper == 25) {
                    tiles[T2Key(s.X, s.Y)] = new E.LogicDebugInfo {
                        path_connection_layer = 0, path_linkage_layer = 0,
                        height_layer = H + 90, default_height_layer = H, wall_gfx_layer = 1, logic_layer = 0x8000
                    };
                }
            }
            RequireT2(read(sx0, sy0).height_layer == H && read(sx0, sy0).structure_layer == 0,
                "AddSurplusLookout raised stair/wall onto granary sole linked doorstep (" + sx0 + "," + sy0 + ")");
            int afterSteps = ShortestGroundSteps(sx0, sy0,
                (px, py) => Math.Abs(px - (orchard.X + 1)) <= 2 && Math.Abs(py - (orchard.Y + 1)) <= 2,
                buildings, read, 540, 740, 340, 560);
            RequireT2(afterSteps > 0 && afterSteps <= beforeSteps + 48,
                "AddSurplusLookout severed or inflated orchard route (before=" + beforeSteps + ", after=" + afterSteps + ")");
        }

        // Subtest B (Gideon exact stair-midpoint probe): Owned granary strictly outside probeTower's 5x5
        // footprint with sole linked doorstep at stair midpoint (midX, midY) of probeStair.
        // AddSurplusLookout MUST NOT commit a stair across (midX, midY) and must preserve the orchard route!
        {
            var tiles = new Dictionary<int, E.LogicDebugInfo>(probeTiles);
            var buildings = new List<Building>(probeBuildings);
            int perpX = stDy != 0 ? 1 : 0, perpY = stDx != 0 ? 1 : 0;
            int gx = stDx < 0 ? midX - 1 : stDx > 0 ? midX - 2 : midX + perpX;
            int gy = stDy < 0 ? midY - 1 : stDy > 0 ? midY - 2 : midY + perpY;
            var gran = new Building { Id = 19, Owner = 1, Type = 19, X = gx, Y = gy };
            var orchard = new Building { Id = 32, Owner = 1, Type = 32, X = 581, Y = 463 };
            buildings.Add(gran);
            buildings.Add(orchard);
            PaintBlock(tiles, gran.Id, gran.X, gran.X + 3, gran.Y, gran.Y + 3, H);
            int doorX = midX + perpX, doorY = midY + perpY;
            RequireT2(tiles[T2Key(doorX, doorY)].structure_layer == gran.Id,
                "stair-midpoint granary doorway tile (" + doorX + "," + doorY + ") not inside granary footprint");
            int doorLink = midX > doorX ? 0x04 : midX < doorX ? 0x40 : midY > doorY ? 0x10 : 0x01;
            var dt = tiles[T2Key(doorX, doorY)];
            dt.path_linkage_layer = doorLink;
            tiles[T2Key(doorX, doorY)] = dt;
            PaintBlock(tiles, orchard.Id, orchard.X, orchard.X + 2, orchard.Y, orchard.Y + 2, H);

            // Confirm probeTower's entire 5x5 footprint AND stair run remain open before AddSurplusLookout!
            for (int dx = -2; dx <= 2; dx++)
                for (int dy = -2; dy <= 2; dy++)
                    RequireT2(!tiles.ContainsKey(T2Key(probeTower.X + dx, probeTower.Y + dy)) ||
                        tiles[T2Key(probeTower.X + dx, probeTower.Y + dy)].structure_layer == 0,
                        "granary overlapped probeTower footprint in Subtest B");

            Func<int, int, E.LogicDebugInfo> read = (x, y) => {
                E.LogicDebugInfo t;
                return tiles.TryGetValue(T2Key(x, y), out t) ? t : T2Ground(H);
            };
            int beforeSteps = ShortestGroundSteps(midX, midY,
                (px, py) => Math.Abs(px - (orchard.X + 1)) <= 2 && Math.Abs(py - (orchard.Y + 1)) <= 2,
                buildings, read, 540, 740, 340, 560);
            RequireT2(beforeSteps > 0 && beforeSteps < 200,
                "stair-doorstep surplus fixture needs a valid baseline orchard route (got " + beforeSteps + ")");

            var t2Copy = TeamEnclosure.Import(t2Probe.Export(), new List<Building> { home });
            t2Copy.Sites.RemoveAll(s =>
                (s.Mapper == 110 && s.X == probeTower.X && s.Y == probeTower.Y) ||
                (s.Mapper == 25 && s.TowerAccess && s.X == probeAccess.X && s.Y == probeAccess.Y) ||
                (s.Mapper == 27 && s.X == probeStair.X && s.Y == probeStair.Y));
            var before = new HashSet<TeamEnclosure.Site>(t2Copy.Sites);
            bool addedAny = t2Copy.AddSurplusLookout(buildings, read, reservedCap, new[] { t1Probe });
            RequireT2(addedAny, "AddSurplusLookout should pick a safe alternate stair direction or lookout site in Subtest B");
            var added = t2Copy.Sites.Where(s => !before.Contains(s)).ToList();
            foreach (var s in added) {
                if (s.Mapper == 110 || s.Mapper == 113) {
                    int r = s.Mapper == 113 ? 3 : 2;
                    PaintBlock(tiles, 1801, s.X - r, s.X + r, s.Y - r, s.Y + r, H);
                } else if (s.Mapper == 27) {
                    int sx = Math.Sign(s.EndX - s.X), sy = Math.Sign(s.EndY - s.Y);
                    int len = Math.Max(Math.Abs(s.EndX - s.X), Math.Abs(s.EndY - s.Y));
                    for (int i = 0; i <= len; i++)
                        tiles[T2Key(s.X + i * sx, s.Y + i * sy)] = new E.LogicDebugInfo {
                            path_connection_layer = 1, path_linkage_layer = 0,
                            height_layer = H + 74, default_height_layer = H, wall_gfx_layer = 1, logic_layer = 0x8000
                        };
                } else if (s.Mapper == 25) {
                    tiles[T2Key(s.X, s.Y)] = new E.LogicDebugInfo {
                        path_connection_layer = 0, path_linkage_layer = 0,
                        height_layer = H + 90, default_height_layer = H, wall_gfx_layer = 1, logic_layer = 0x8000
                    };
                }
            }
            RequireT2(read(midX, midY).height_layer == H && read(midX, midY).structure_layer == 0,
                "AddSurplusLookout raised masonry or stair onto granary's sole linked doorstep (" + midX + "," + midY + ")");
            int afterSteps = ShortestGroundSteps(midX, midY,
                (px, py) => Math.Abs(px - (orchard.X + 1)) <= 2 && Math.Abs(py - (orchard.Y + 1)) <= 2,
                buildings, read, 540, 740, 340, 560);
            RequireT2(afterSteps > 0 && afterSteps <= beforeSteps + 48,
                "AddSurplusLookout severed or inflated orchard route via stair (before=" + beforeSteps + ", after=" + afterSteps + ")");
        }

        // Subtest C: Direct BuildVirtualPlanOverlay check confirming BOTH TowerAccess walls AND full
        // Mapper=27 stair runs are modeled as impassable masonry in virtual route validation!
        {
            var overlayMethod = typeof(TeamEnclosure).GetMethod("BuildVirtualPlanOverlay", BindingFlags.NonPublic | BindingFlags.Static);
            RequireT2(overlayMethod != null, "missing BuildVirtualPlanOverlay for surplus access/stair overlay check");
            var args = new object[] { t2Probe, probeBuildings, probeRead, null, null };
            overlayMethod.Invoke(null, args);
            var vRead = (Func<int, int, E.LogicDebugInfo>)args[4];
            var vAccess = vRead(probeAccess.X, probeAccess.Y);
            var vMidStair = vRead(midX, midY);
            RequireT2(vAccess.path_connection_layer == 0 && vAccess.height_layer > H,
                "BuildVirtualPlanOverlay did not model TowerAccess wall (" + probeAccess.X + "," + probeAccess.Y + ") as impassable masonry");
            RequireT2(vMidStair.path_connection_layer == 0 && vMidStair.height_layer > H,
                "BuildVirtualPlanOverlay did not model full stair tile (" + midX + "," + midY + ") as raised impassable terrain");
        }
    }
}
