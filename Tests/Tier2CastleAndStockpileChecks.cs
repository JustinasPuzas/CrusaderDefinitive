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
        CheckBarracksAndCapacityPreserveStockpile2Pad();
        CheckMilitaryPlacementLeavesStockpile2Unblocked();
        CheckStockpile2MultiFaceFallbackAndBarracksAt670_444();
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
        if (tier2 != null) {
            MaterializeEnclosure(tier2, tiles, buildings, read, ref nextId, includeTowers: false);
            int afterSteps = ShortestGroundSteps(granary.X - 1, granary.Y + 1,
                (px, py) => Math.Abs(px - (orchard.X + 1)) <= 3 && Math.Abs(py - (orchard.Y + 1)) <= 3,
                buildings, read, 540, 740, 320, 560);
            RequireT2(afterSteps > 0 && afterSteps <= beforeSteps + 48,
                "Tier 2 isolated or inflated orchard-to-granary walk from " + beforeSteps + " to " + afterSteps + " steps");
        }
    }

    private static void CheckTier2BypassProtectsInnerGateOutlets()
    {
        // If an obstruction appears on a Tier 2 outer wall near an inner gate's east outlet,
        // TryBypass must NOT loop a bypass wall across the inner gate's outlet corridor (along 1..11, across <= 4).
        const int H = 130;
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var buildings = new List<Building>();
        var home = new Building { Id = 1, Owner = 1, Type = 41, X = 654, Y = 448 };
        var enemy = new Building { Id = 2, Owner = 2, Type = 41, X = 320, Y = 448 };
        var quarry = new Building { Id = 20, Owner = 1, Type = 20, X = 735, Y = 448 };
        PaintKeepAndDoors(tiles, buildings, home, H);
        buildings.Add(enemy);
        buildings.Add(quarry);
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
        // Block a wall tile on Tier 2's east curtain near the inner gate's Y, and call TryBypass with tier1 as inner ring.
        var wallNearGate = tier2.Sites
            .Where(s => s.Mapper == 25 && !s.TowerAccess && s.X > eastGate.X && Math.Abs(s.Y - eastGate.Y) <= 4)
            .OrderBy(s => Math.Abs(s.Y - eastGate.Y)).FirstOrDefault();
        if (wallNearGate != null) {
            tiles[T2Key(wallNearGate.X, wallNearGate.Y)] = new E.LogicDebugInfo {
                structure_layer = 999, path_connection_layer = 0, path_linkage_layer = 0,
                height_layer = H, default_height_layer = H, logic_layer = 0x8000
            };
            tier2.TryBypass(wallNearGate.X, wallNearGate.Y, buildings, read, new[] { tier1 });
            foreach (var s in tier2.Sites.Where(p => p.Mapper == 25 && !p.TowerAccess)) {
                RequireT2(!tier1.BlocksGateOutlet(s.X, s.Y, false),
                    "TryBypass routed a Tier 2 wall at (" + s.X + "," + s.Y + ") across Inner East Gate (" +
                    eastGate.X + "," + eastGate.Y + ") outlet corridor");
            }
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
}
