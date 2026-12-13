using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class IronMinePlacementChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: Crater Lake iron vein selection, 0x80000/height ranking, open-gate detours, wall/Stockpile #2/quarry-ox corridor avoidance, estate boundaries, 20w affordability, timber reserves, and exact (-2,-2) readback.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run() { Captain.CheckIronMinePlacement(); }
}

public sealed unsafe partial class Captain
{
    internal static void CheckIronMinePlacement()
    {
        CheckCraterLakeIronSelection();
        CheckAligned5x5BoundaryZeroHintDiscovery();
        CheckProductionDetourReservationsAndCorridors();
        CheckStockpile2ConflictAvoidance();
        CheckIronMineAffordabilityAndTimberFloor();
        CheckIronMineSettlementReadback();
    }

    private static void RequireIron(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static E.LogicDebugInfo IronPlain()
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = 130, default_height_layer = 130, logic_layer = 0x8000
        };
    }

    private static E.LogicDebugInfo IronCliff()
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = 130, default_height_layer = 130, logic_layer = 0x80
        };
    }

    private static void BuildCraterLakeIronFixture(out Dictionary<int, E.LogicDebugInfo> tiles,
        out Building keep, out Building stockpile, out Building eastGate, out Building northGate, out List<int> cells)
    {
        var plain = IronPlain();
        var cliff = IronCliff();
        tiles = new Dictionary<int, E.LogicDebugInfo>();
        keep = new Building { Id = 3, Owner = 1, Type = 41, X = 654, Y = 448 };
        stockpile = new Building { Id = 9, Owner = 1, Type = 10, X = 664, Y = 450 };
        eastGate = new Building { Id = 200, Owner = 1, Type = 46, X = 690, Y = 448 };
        northGate = new Building { Id = 201, Owner = 1, Type = 46, X = 650, Y = 412 };

        var stockTile = plain;
        stockTile.structure_layer = stockpile.Id;
        for (int dx = 0; dx < 5; dx++)
            for (int dy = 0; dy < 5; dy++)
                tiles[(stockpile.X + dx) * GameWorld.NativeWidth + (stockpile.Y + dy)] = stockTile;

        // Crater Lake iron-deposit geometry southeast of keep (654,448):
        // - Coarse 5x5 town_iron hints span x=710..724, y=475..494.
        // - Closest Manhattan cells (710..713,475..479) are coarse fringe sand (0..3 ore tiles), unlinked ridge, or live shrubs.
        // - Steep rim edge at y=480 (height 145, delta 15 > 12 native limit) blocks cursors overlapping y=480.
        // - Gently sloped ore shelf at y=482..485, x=712..715 (height 136, delta 6 <= 12) is valid but sloped.
        // - Solid flat 16/16 iron ore core spans x=714..721, y=486..491 (height 130).
        Func<int, int, bool> isIronOre = (px, py) => {
            if (py == 481 && px >= 713 && px <= 716) return true;
            if (py >= 482 && py <= 485 && px >= 712 && px <= 717) return true;
            if (py >= 486 && py <= 491 && px >= 714 && px <= 721) return true;
            if (py == 492 && px >= 715 && px <= 719) return true;
            return false;
        };
        for (int px = 708; px <= 725; px++) {
            for (int py = 474; py <= 495; py++) {
                int key = px * GameWorld.NativeWidth + py;
                var cell = plain;
                if (px >= 710 && px <= 724 && py >= 475 && py <= 494) {
                    cell.town_iron = py < 480 ? 3 : py < 485 ? 10 : 20;
                }
                if (isIronOre(px, py)) {
                    cell.logic_layer = StoneHaulSurvey.IronFlag;
                    if (cell.town_iron == 0) cell.town_iron = 4;
                }
                // Unlinked north ridge at y=475..477, x=710..717.
                if (py >= 475 && py <= 477 && px >= 710 && px <= 717) {
                    cell = cliff;
                    cell.town_iron = 3;
                }
                // Live shrubs on fringe at (711,482) and (712,482).
                if (py == 482 && (px == 711 || px == 712)) {
                    cell = plain;
                    cell.logic_layer = px == 711 ? 0xb000 : 0xa000;
                    cell.organism_layer = 512;
                    cell.town_iron = 10;
                }
                // Steep 15-unit elevation step at y=480 (exceeds Iron Mine native max delta 12).
                if (py == 480 && px >= 710 && px <= 718) {
                    cell.height_layer = 145;
                    cell.default_height_layer = 145;
                }
                // Gentle 6-unit rise at (713..715,483..484) (valid <= 12, but ranked behind flat core).
                if ((py == 483 || py == 484) && px >= 713 && px <= 715) {
                    cell.height_layer = 136;
                    cell.default_height_layer = 136;
                }
                tiles[key] = cell;
            }
        }

        cells = new List<int>();
        for (int px = 708; px <= 725; px++)
            for (int py = 474; py <= 495; py++) {
                E.LogicDebugInfo c;
                if (tiles.TryGetValue(px * GameWorld.NativeWidth + py, out c) && c.town_iron > 0)
                    cells.Add(px * GameWorld.NativeWidth + py);
            }
        int kx = keep.X, ky = keep.Y;
        cells = cells.OrderBy(c => Math.Abs(c / GameWorld.NativeWidth - kx) + Math.Abs(c % GameWorld.NativeWidth - ky)).ToList();
    }

    private static void CheckCraterLakeIronSelection()
    {
        Dictionary<int, E.LogicDebugInfo> tiles;
        Building keep, stockpile, eastGate, northGate;
        List<int> cells;
        BuildCraterLakeIronFixture(out tiles, out keep, out stockpile, out eastGate, out northGate, out cells);

        var plain = IronPlain();
        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo value;
            return tiles.TryGetValue(px * GameWorld.NativeWidth + py, out value) ? value : plain;
        };
        var reserved = new HashSet<int>();
        var openGates = new List<Building> { eastGate, northGate };
        Func<StoneHaulSurvey> makeSurvey = () => new StoneHaulSurvey(read,
            (px, py) => reserved.Contains(px * GameWorld.NativeWidth + py),
            new[] { stockpile }, openGates);

        // Coarse fringe, unlinked ridge, shrub-overlapping, and steep (>12 height delta) cursors must all fail.
        int ironTiles, spread;
        bool onIron;
        foreach (var bad in new[] { new[] { 710, 475 }, new[] { 710, 478 }, new[] { 711, 479 },
            new[] { 713, 482 }, new[] { 714, 482 } }) {
            RequireIron(!makeSurvey().IronMineFootprint(bad[0], bad[1], out ironTiles, out spread, out onIron),
                "bad iron cursor (" + bad[0] + "," + bad[1] + ") should be rejected (ironTiles=" + ironTiles + ", spread=" + spread + ")");
        }

        // SelectIronMineSite skips closer fringe/sloped cursors and picks the closest flat 16/16 core (716,487).
        int ix, iy;
        RequireIron(SelectIronMineSite(keep, cells, makeSurvey(), null, out ix, out iy),
            "Crater Lake iron vein should produce an eligible cursor");
        RequireIron(makeSurvey().IronMineFootprint(ix, iy, out ironTiles, out spread, out onIron) &&
            ironTiles == 16 && spread == 0 && onIron,
            "expected flat 16/16 iron core cursor, got (" + ix + "," + iy + ") iron=" + ironTiles + " spread=" + spread);
        RequireIron(ix == 716 && iy == 487,
            "expected closest flat 16/16 core (716,487), got (" + ix + "," + iy + ")");

        // Retiring (716,487) advances cleanly to another flat 16/16 core cursor.
        RequireIron(SelectIronMineSite(keep, cells, makeSurvey(), (px, py) => !(px == 716 && py == 487), out ix, out iy) &&
            !(ix == 716 && iy == 487),
            "fallback iron mine cursor should advance past retired cursor");
        RequireIron(makeSurvey().IronMineFootprint(ix, iy, out ironTiles, out spread, out onIron) &&
            ironTiles == 16 && spread == 0,
            "fallback iron cursor (" + ix + "," + iy + ") dropped coverage/flatness");

        // When only gently sloped ore (delta 6 <= 12) remains (excluding y >= 486), SelectIronMineSite still succeeds,
        // while still rejecting the steep rim (delta 15 > 12).
        RequireIron(SelectIronMineSite(keep, cells, makeSurvey(), (px, py) => py <= 485, out ix, out iy),
            "gently sloped iron shelf (height delta <= 12) should remain eligible when flat core is retired");
        RequireIron(makeSurvey().IronMineFootprint(ix, iy, out ironTiles, out spread, out onIron) &&
            ironTiles >= StoneHaulSurvey.MinIronMineTiles && spread <= StoneHaulSurvey.IronMineMaxHeightDelta,
            "sloped iron cursor (" + ix + "," + iy + ") violated ore/height constraints");

        // Narrow cliff-edge vein: 2x3 ore strip beside a cliff where ONLY a shifted cursor (cursorOnIron == false) fits.
        var narrowTiles = new Dictionary<int, E.LogicDebugInfo>();
        var stockTile = plain; stockTile.structure_layer = stockpile.Id;
        for (int dx = 0; dx < 5; dx++)
            for (int dy = 0; dy < 5; dy++)
                narrowTiles[(stockpile.X + dx) * GameWorld.NativeWidth + (stockpile.Y + dy)] = stockTile;
        var cliff = IronCliff();
        var narrowIron = plain; narrowIron.town_iron = 6; narrowIron.logic_layer = StoneHaulSurvey.IronFlag;
        var narrowHint = plain; narrowHint.town_iron = 6;
        for (int py = 478; py <= 486; py++) narrowTiles[709 * GameWorld.NativeWidth + py] = cliff;
        for (int px = 710; px <= 713; px++)
            for (int py = 480; py <= 484; py++)
                narrowTiles[px * GameWorld.NativeWidth + py] = px <= 711 && py <= 482 ? narrowIron : narrowHint;
        Func<int, int, E.LogicDebugInfo> narrowRead = (px, py) => {
            E.LogicDebugInfo v;
            return narrowTiles.TryGetValue(px * GameWorld.NativeWidth + py, out v) ? v : plain;
        };
        var narrowSurvey = new StoneHaulSurvey(narrowRead, (px, py) => false, new[] { stockpile }, new Building[0]);
        var narrowCells = new List<int>();
        for (int px = 710; px <= 713; px++)
            for (int py = 480; py <= 484; py++)
                narrowCells.Add(px * GameWorld.NativeWidth + py);
        RequireIron(SelectIronMineSite(keep, narrowCells, narrowSurvey, null, out ix, out iy) && ix == 712 && iy == 481 &&
            narrowSurvey.IronMineFootprint(ix, iy, out ironTiles, out spread, out onIron) && ironTiles == 6 && !onIron,
            "narrow cliff-edge iron strip should select closest shifted 6/16 cursor (712,481), got (" + ix + "," + iy + ")");

        // Wall-off castle perimeter around stockpile 9 with east gate closed and north gate (650,412) controllable.
        var wall = plain;
        wall.height_layer = 170;
        wall.wall_gfx_layer = 1;
        for (int py = 412; py <= 484; py++) {
            tiles[640 * GameWorld.NativeWidth + py] = wall;
            tiles[690 * GameWorld.NativeWidth + py] = wall;
        }
        for (int px = 640; px <= 690; px++) {
            tiles[px * GameWorld.NativeWidth + 412] = wall;
            tiles[px * GameWorld.NativeWidth + 484] = wall;
        }
        var northGateTile = wall;
        northGateTile.structure_layer = northGate.Id;
        northGateTile.path_linkage_layer = 1 | 16;
        tiles[northGate.X * GameWorld.NativeWidth + northGate.Y] = northGateTile;

        openGates.Clear();
        RequireIron(!SelectIronMineSite(keep, cells, makeSurvey(), null, out ix, out iy),
            "iron mine should be rejected when all gates are closed");
        openGates.Add(northGate);
        RequireIron(SelectIronMineSite(keep, cells, makeSurvey(), null, out ix, out iy) && ix == 716 && iy == 487,
            "iron mine should route via open north gate (650,412) when east gate is closed");
    }

    private static void CheckAligned5x5BoundaryZeroHintDiscovery()
    {
        var plain = IronPlain();
        var cliff = IronCliff();
        var keep = new Building { Id = 3, Owner = 1, Type = 41, X = 654, Y = 448 };
        var stockpile = new Building { Id = 9, Owner = 1, Type = 10, X = 664, Y = 450 };
        var buildings = new List<Building> { keep, stockpile };
        var own = new List<Building>(buildings);
        var ironPlan = new Plan("iron", 8, 100);

        // Helper computing genuine native aligned 5x5 coarse town_iron counts from exact 0x80000 ore cells.
        Func<HashSet<int>, Dictionary<int, E.LogicDebugInfo>, Func<int, int, E.LogicDebugInfo>> makeReader = (oreCells, baseTiles) => {
            var blockCounts = new Dictionary<int, int>();
            foreach (int cell in oreCells) {
                int bx = (cell / GameWorld.NativeWidth) / 5;
                int by = (cell % GameWorld.NativeWidth) / 5;
                int bk = bx * GameWorld.NativeWidth + by;
                int cur;
                blockCounts[bk] = blockCounts.TryGetValue(bk, out cur) ? cur + 1 : 1;
            }
            return (px, py) => {
                int k = px * GameWorld.NativeWidth + py;
                E.LogicDebugInfo v;
                if (!baseTiles.TryGetValue(k, out v)) v = plain;
                if (oreCells.Contains(k)) v.logic_layer |= StoneHaulSurvey.IronFlag;
                int cnt;
                v.town_iron = blockCounts.TryGetValue((px / 5) * GameWorld.NativeWidth + (py / 5), out cnt) ? cnt : 0;
                return v;
            };
        };

        // Case 1 (exact QA repro): only buildable pad is x=713..716, y=483..486, with four 0x80000 tiles at
        // x=713..714, y=483..484 (aligned block 710..714, 480..484) and a walkable ford along the route to stockpile.
        // Cursor (715,485) lies in the neighboring empty 5x5 block (715..719, 485..489) where town_iron == 0.
        var tiles1 = new Dictionary<int, E.LogicDebugInfo>();
        var stockTile = plain; stockTile.structure_layer = stockpile.Id;
        for (int dx = 0; dx < 5; dx++)
            for (int dy = 0; dy < 5; dy++)
                tiles1[(stockpile.X + dx) * GameWorld.NativeWidth + (stockpile.Y + dy)] = stockTile;
        // Cliffs block every tile around [713..716, 483..486] except the west/south approach corridor.
        for (int px = 710; px <= 718; px++) {
            tiles1[px * GameWorld.NativeWidth + 482] = cliff;
            tiles1[px * GameWorld.NativeWidth + 487] = cliff;
        }
        for (int py = 482; py <= 487; py++) {
            tiles1[712 * GameWorld.NativeWidth + py] = py == 486 ? plain : cliff; // exit at (712,486)
            tiles1[717 * GameWorld.NativeWidth + py] = cliff;
        }
        // Walkable ford strip across x=695 between pad and stockpile.
        var ford = plain; ford.logic_layer = 0x200000;
        for (int py = 430; py <= 505; py++) tiles1[695 * GameWorld.NativeWidth + py] = ford;

        var ore1 = new HashSet<int> {
            713 * GameWorld.NativeWidth + 483, 714 * GameWorld.NativeWidth + 483,
            713 * GameWorld.NativeWidth + 484, 714 * GameWorld.NativeWidth + 484
        };
        var read1 = makeReader(ore1, tiles1);
        RequireIron(read1(715, 485).town_iron == 0 && (read1(715, 485).logic_layer & StoneHaulSurvey.IronFlag) == 0,
            "fixture mismatch: cursor (715,485) must lie in a genuine zero-hint aligned 5x5 block");
        RequireIron(read1(713, 483).town_iron == 4 && read1(714, 484).town_iron == 4,
            "fixture mismatch: ore tiles in block (710..714,480..484) must report coarse count 4");

        var cap1 = CreateIronTestCaptain("The Copper Rider");
        cap1.home = keep;
        cap1.mineralTerrain = read1;
        cap1.layerTerrain = read1;
        int rx = 0, ry = 0;
        RequireIron(cap1.ResourceSite(ironPlan, 0, buildings, ref rx, ref ry) && rx == 715 && ry == 485,
            "production ResourceSite skipped valid 5x5 boundary pad with zero-hint cursor (715,485), got (" + rx + "," + ry + ")");
        int ironTiles, spread;
        bool onIron;
        var survey1 = cap1.SurveyStoneHaul(buildings);
        RequireIron(survey1.IronMineFootprint(715, 485, out ironTiles, out spread, out onIron) &&
            ironTiles == 4 && spread == 0 && !onIron && survey1.IronMineRoute(715, 485),
            "survey failed to validate 4-ore boundary pad (715,485) with ford route");
        string why;
        RequireIron(cap1.StoneHaulPreSubmitValid(ironPlan, own, buildings, 715, 485, read1(715, 485), out why) &&
            why.Contains("stockpile 9"),
            "StoneHaulPreSubmitValid rejected valid zero-hint 5x5 boundary cursor (715,485): " + why);

        // Case 2 (opposite -1 aligned 5x5 boundary): four vertical ore tiles at x=715, y=482..485, cliffs at x>=716,
        // y<=481, y>=486 so only buildable pad is [712..715, 482..485] with cursor (714,484) in empty block (710..714,480..484).
        var tiles2 = new Dictionary<int, E.LogicDebugInfo>();
        for (int dx = 0; dx < 5; dx++)
            for (int dy = 0; dy < 5; dy++)
                tiles2[(stockpile.X + dx) * GameWorld.NativeWidth + (stockpile.Y + dy)] = stockTile;
        for (int px = 711; px <= 717; px++) {
            tiles2[px * GameWorld.NativeWidth + 481] = cliff;
            tiles2[px * GameWorld.NativeWidth + 486] = cliff;
        }
        for (int py = 481; py <= 486; py++)
            tiles2[716 * GameWorld.NativeWidth + py] = cliff;
        var ore2 = new HashSet<int> {
            715 * GameWorld.NativeWidth + 482, 715 * GameWorld.NativeWidth + 483,
            715 * GameWorld.NativeWidth + 484, 715 * GameWorld.NativeWidth + 485
        };
        var read2 = makeReader(ore2, tiles2);
        RequireIron(read2(714, 484).town_iron == 0 && (read2(714, 484).logic_layer & StoneHaulSurvey.IronFlag) == 0,
            "fixture mismatch: cursor (714,484) must lie in an empty aligned 5x5 block");
        var cap2 = CreateIronTestCaptain("The Copper Rider");
        cap2.home = keep;
        cap2.mineralTerrain = read2;
        cap2.layerTerrain = read2;
        rx = ry = 0;
        RequireIron(cap2.ResourceSite(ironPlan, 0, buildings, ref rx, ref ry) && rx == 714 && ry == 484,
            "production ResourceSite skipped valid -1 5x5 boundary pad with zero-hint cursor (714,484), got (" + rx + "," + ry + ")");
        RequireIron(cap2.StoneHaulPreSubmitValid(ironPlan, own, buildings, 714, 484, read2(714, 484), out why) &&
            why.Contains("stockpile 9"),
            "StoneHaulPreSubmitValid rejected valid -1 zero-hint 5x5 boundary cursor (714,484): " + why);
    }

    private static void CheckProductionDetourReservationsAndCorridors()
    {
        Dictionary<int, E.LogicDebugInfo> tiles;
        Building keep, stockpile, eastGate, northGate;
        List<int> cells;
        BuildCraterLakeIronFixture(out tiles, out keep, out stockpile, out eastGate, out northGate, out cells);

        var plain = IronPlain();
        var wall = plain;
        wall.height_layer = 170;
        wall.wall_gfx_layer = 1;
        for (int py = 412; py <= 484; py++) {
            tiles[640 * GameWorld.NativeWidth + py] = wall;
            tiles[690 * GameWorld.NativeWidth + py] = wall;
        }
        for (int px = 640; px <= 690; px++) {
            tiles[px * GameWorld.NativeWidth + 412] = wall;
            tiles[px * GameWorld.NativeWidth + 484] = wall;
        }
        var northGateTile = wall;
        northGateTile.structure_layer = northGate.Id;
        northGateTile.path_linkage_layer = 1 | 16;
        tiles[northGate.X * GameWorld.NativeWidth + northGate.Y] = northGateTile;

        // Obstruct all three straight EstateApproach lanes (n=4 west/north/NW) outside (716,488)'s
        // 4x4 footprint [714..717, 486..489] while keeping the reciprocal north-gate detour open.
        var obstacle = plain;
        obstacle.structure_layer = 999;
        obstacle.path_connection_layer = 0;
        obstacle.path_linkage_layer = 0;
        tiles[712 * GameWorld.NativeWidth + 488] = obstacle;
        tiles[716 * GameWorld.NativeWidth + 484] = obstacle;
        tiles[712 * GameWorld.NativeWidth + 484] = obstacle;

        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo value;
            return tiles.TryGetValue(px * GameWorld.NativeWidth + py, out value) ? value : plain;
        };

        var cap = CreateIronTestCaptain("The Copper Rider");
        cap.home = keep;
        cap.mineralTerrain = read;
        cap.layerTerrain = read;
        cap.closedWorkerGates[eastGate.Id] = new ClosedWorkerGate { X = eastGate.X, Y = eastGate.Y, LastDanger = 100 };
        var buildings = new List<Building> { keep, stockpile, eastGate, northGate };
        var own = buildings.Where(b => b.Owner == 1).ToList();
        var ironPlan = new Plan("iron", 8, 100);

        int ix = 0, iy = 0;
        RequireIron(cap.FrontierMineralSite(ironPlan, new List<int> { 716 * GameWorld.NativeWidth + 488 }, buildings, ref ix, ref iy) &&
            ix == 716 && iy == 488,
            "production FrontierMineralSite rejected valid north-gate iron detour when straight EstateApproach lanes were blocked");
        // Survey must NOT burn stoneSiteTries before submission.
        RequireIron(Count(cap.stoneSiteTries, StoneSiteKey(5, 716, 488)) == 0,
            "FrontierMineralSite prematurely incremented stoneSiteTries for IronMine before submission");
        string why;
        RequireIron(cap.StoneHaulPreSubmitValid(ironPlan, own, buildings, ix, iy, read(ix, iy), out why) &&
            why.Contains("stockpile 9") && why.Contains("iron mine"),
            "production pre-submit iron check rejected valid north-gate detour: " + why);

        // Curtain wall reservation touching the top-left corner (714,486) of (716,488) must reject.
        cap.curtain.Add(new Site { X = 711, Y = 486, Mapper = 25 }); // reserves +/-3 -> hits (714,486)
        int rx = 0, ry = 0;
        RequireIron(!cap.FrontierMineralSite(ironPlan, new List<int> { 716 * GameWorld.NativeWidth + 488 }, buildings, ref rx, ref ry),
            "production FrontierMineralSite ignored curtain reservation touching 4x4 iron footprint");
        RequireIron(!cap.StoneHaulPreSubmitValid(ironPlan, own, buildings, ix, iy, read(ix, iy), out why),
            "pre-submit check allowed iron mine whose 4x4 corner touched a curtain reservation");
        cap.curtain.Clear();
        cap.mineralRetryAfter.Clear();

        // Pre-submit guard rejects off-iron, occupied, coarse fringe without 4 ore tiles, missing stockpile, and enemy estate.
        RequireIron(!cap.StoneHaulPreSubmitValid(ironPlan, own, buildings, 700, 488, read(700, 488), out why),
            "pre-submit check allowed off-iron site (700,488)");
        var occupiedGround = read(ix, iy);
        occupiedGround.structure_layer = 999;
        RequireIron(!cap.StoneHaulPreSubmitValid(ironPlan, own, buildings, ix, iy, occupiedGround, out why),
            "pre-submit check allowed occupied iron cursor");
        RequireIron(!cap.StoneHaulPreSubmitValid(ironPlan, own, buildings, 710, 478, read(710, 478), out why),
            "pre-submit check allowed coarse town_iron fringe with < 4 ore tiles");
        RequireIron(!cap.StoneHaulPreSubmitValid(ironPlan, new List<Building> { keep }, buildings, ix, iy, read(ix, iy), out why),
            "pre-submit check allowed iron mine without an owned stockpile");
        var enemyKeep = new Building { Id = 4, Owner = 2, Type = 41, X = 730, Y = 488 };
        var contested = new List<Building>(buildings) { enemyKeep };
        RequireIron(!cap.FrontierMineralSite(ironPlan, new List<int> { 716 * GameWorld.NativeWidth + 488 }, contested, ref rx, ref ry),
            "production FrontierMineralSite accepted iron mine inside enemy keep's estate");
        RequireIron(!cap.StoneHaulPreSubmitValid(ironPlan, own, contested, ix, iy, read(ix, iy), out why),
            "pre-submit check allowed iron mine inside enemy keep's estate");

        // Quarry/ox corridor conflict: build a quarry and ox tether east of a 4-tile pass containing an iron vein.
        var passTiles = new Dictionary<int, E.LogicDebugInfo>();
        var cliff = IronCliff();
        var stockTile = plain;
        stockTile.structure_layer = stockpile.Id;
        for (int dx = 0; dx < 5; dx++)
            for (int dy = 0; dy < 5; dy++)
                passTiles[(stockpile.X + dx) * GameWorld.NativeWidth + (stockpile.Y + dy)] = stockTile;

        var quarry = new Building { Id = 310, Owner = 1, Type = 20, X = 710, Y = 450 };
        var tether = new Building { Id = 311, Owner = 1, Type = 4, X = 702, Y = 451 };
        var qTile = plain; qTile.structure_layer = quarry.Id; qTile.path_connection_layer = 0; qTile.path_linkage_layer = 0;
        for (int px = quarry.X; px < quarry.X + 6; px++)
            for (int py = quarry.Y; py < quarry.Y + 6; py++)
                passTiles[px * GameWorld.NativeWidth + py] = qTile;
        var tTile = plain; tTile.structure_layer = tether.Id; tTile.path_connection_layer = 0; tTile.path_linkage_layer = 0;
        for (int px = tether.X; px < tether.X + 2; px++)
            for (int py = tether.Y; py < tether.Y + 2; py++)
                passTiles[px * GameWorld.NativeWidth + py] = tTile;

        // Canyon [y=450..453] runs between stockpile (664,450) and quarry/tether (702..715,450..455); iron vein #1 plugs [690..693, 450..453],
        // while iron vein #2 at [680..683, 464..467] sits south of the canyon with clear open access to the stockpile.
        for (int px = 688; px <= 716; px++) {
            passTiles[px * GameWorld.NativeWidth + 449] = cliff;
            passTiles[px * GameWorld.NativeWidth + 456] = cliff;
        }
        for (int px = 688; px <= 696; px++) {
            passTiles[px * GameWorld.NativeWidth + 454] = cliff;
            passTiles[px * GameWorld.NativeWidth + 455] = cliff;
        }
        for (int py = 449; py <= 456; py++)
            passTiles[716 * GameWorld.NativeWidth + py] = cliff;

        var iron = plain; iron.town_iron = 16; iron.logic_layer = StoneHaulSurvey.IronFlag;
        for (int px = 690; px <= 693; px++)
            for (int py = 450; py <= 453; py++)
                passTiles[px * GameWorld.NativeWidth + py] = iron;
        for (int px = 680; px <= 683; px++)
            for (int py = 464; py <= 467; py++)
                passTiles[px * GameWorld.NativeWidth + py] = iron;

        Func<int, int, E.LogicDebugInfo> passRead = (px, py) => {
            E.LogicDebugInfo v;
            return passTiles.TryGetValue(px * GameWorld.NativeWidth + py, out v) ? v : plain;
        };
        var corridorCap = CreateIronTestCaptain("The Copper Rider");
        corridorCap.home = keep;
        corridorCap.mineralTerrain = passRead;
        corridorCap.layerTerrain = passRead;
        var corridorBuildings = new List<Building> { keep, stockpile, quarry, tether };
        int blockedCell = 692 * GameWorld.NativeWidth + 452; // [690..693, 450..453] plugs quarry/ox canyon
        int safeCell = 682 * GameWorld.NativeWidth + 466;    // [680..683, 464..467] clear of canyon

        // With ONLY the corridor-plugging cursor, FrontierMineralSite must reject and set backoff.
        corridorCap.lastTrial[5] = 1000;
        RequireIron(!corridorCap.FrontierMineralSite(ironPlan, new List<int> { blockedCell }, corridorBuildings, ref ix, ref iy),
            "FrontierMineralSite accepted an iron mine that severed the quarry/ox haul canyon");
        RequireIron(Count(corridorCap.mineralRetryAfter, 5) == 2200,
            "failed iron survey should back off by 1200 ticks");

        // With both cursors available (blocked closer than safe), FrontierMineralSite skips the canyon plug and selects the safe vein.
        corridorCap.mineralRetryAfter.Clear();
        RequireIron(corridorCap.FrontierMineralSite(ironPlan, new List<int> { blockedCell, safeCell }, corridorBuildings, ref ix, ref iy) &&
            ix == 682 && iy == 466,
            "FrontierMineralSite should skip canyon-plugging cursor (692,452) and pick safe vein (682,466), got (" + ix + "," + iy + ")");

        // Tether-to-quarry corridor: open a southern bypass from quarry (710,450) directly to stockpile so the quarry
        // stays connected, while enclosing tether (702,451) so its ONLY exit to quarry/stockpile passes through [704..707, 450..453].
        for (int px = 710; px <= 715; px++) passTiles.Remove(px * GameWorld.NativeWidth + 456);
        for (int py = 449; py <= 456; py++) passTiles[701 * GameWorld.NativeWidth + py] = cliff;
        for (int px = 701; px <= 709; px++) {
            passTiles[px * GameWorld.NativeWidth + 454] = cliff;
            passTiles[px * GameWorld.NativeWidth + 455] = cliff;
        }
        for (int px = 704; px <= 707; px++)
            for (int py = 450; py <= 453; py++)
                passTiles[px * GameWorld.NativeWidth + py] = iron;
        int tetherPlugCell = 706 * GameWorld.NativeWidth + 452; // [704..707, 450..453] severs tether from quarry + stockpile
        corridorCap.mineralRetryAfter.Clear();
        RequireIron(!corridorCap.FrontierMineralSite(ironPlan, new List<int> { tetherPlugCell }, corridorBuildings, ref ix, ref iy),
            "FrontierMineralSite accepted an iron mine that severed an ox tether's sole haul corridor to its served quarry");
    }

    private static void CheckStockpile2ConflictAvoidance()
    {
        var plain = IronPlain();
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var keep = new Building { Id = 3, Owner = 1, Type = 41, X = 654, Y = 448 };
        var stockpile = new Building { Id = 9, Owner = 1, Type = 10, X = 664, Y = 450 };
        var stockTile = plain;
        stockTile.structure_layer = stockpile.Id;
        for (int dx = 0; dx < 5; dx++)
            for (int dy = 0; dy < 5; dy++)
                tiles[(stockpile.X + dx) * GameWorld.NativeWidth + (stockpile.Y + dy)] = stockTile;

        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(px * GameWorld.NativeWidth + py, out v) ? v : plain;
        };
        var cap = CreateIronTestCaptain("The Copper Rider");
        cap.home = keep;
        cap.mineralTerrain = read;
        cap.layerTerrain = read;
        var buildings = new List<Building> { keep, stockpile };

        // Compute Stockpile #2 expansion reservation with an iron vein nearby; Stockpile #2 and Iron Mine must not overlap.
        var iron = plain; iron.town_iron = 16; iron.logic_layer = StoneHaulSurvey.IronFlag;
        for (int px = 675; px <= 684; px++)
            for (int py = 450; py <= 455; py++)
                tiles[px * GameWorld.NativeWidth + py] = iron;

        var activeReserve = cap.StockpileExpansionReserve(buildings, null, read);
        RequireIron(activeReserve.Count > 0, "Stockpile #2 expansion reservation should select a clear face away from the iron vein");

        var ironCells = new List<int>();
        for (int px = 675; px <= 684; px++)
            for (int py = 450; py <= 455; py++)
                ironCells.Add(px * GameWorld.NativeWidth + py);
        var ironPlan = new Plan("iron", 8, 100);
        int ix = 0, iy = 0;
        RequireIron(cap.FrontierMineralSite(ironPlan, ironCells, buildings, ref ix, ref iy),
            "FrontierMineralSite should find a valid iron site alongside Stockpile #2 reservation");
        RequireIron(!cap.StockpileExpansionBlocked(5, ix, iy, buildings, activeReserve),
            "selected iron mine (" + ix + "," + iy + ") overlapped Stockpile #2 expansion reserve");
        for (int px = ix - StoneHaulSurvey.IronMineOriginOffset; px < ix - StoneHaulSurvey.IronMineOriginOffset + StoneHaulSurvey.IronMineSize; px++)
            for (int py = iy - StoneHaulSurvey.IronMineOriginOffset; py < iy - StoneHaulSurvey.IronMineOriginOffset + StoneHaulSurvey.IronMineSize; py++)
                RequireIron(!activeReserve.Contains(px * GameWorld.NativeWidth + py),
                    "iron mine 4x4 tile (" + px + "," + py + ") overlapped Stockpile #2 expansion reserve");

        // Direct Stockpile #2 pad overlap: when an active Stockpile #2 reserve tile touches the closest iron cursor's
        // 4x4 footprint or r=2 clearance envelope, SurveyStoneHaul + StoneHaulCandidate skip it and pick a clear iron cursor.
        var overlappingReserve = new HashSet<int>(activeReserve);
        overlappingReserve.Add((ix - 2) * GameWorld.NativeWidth + (iy - 2)); // touches chosen cursor's (-2,-2) corner
        var surveyWithReserve = cap.SurveyStoneHaul(buildings, overlappingReserve);
        int nx = 0, ny = 0;
        RequireIron(SelectIronMineSite(keep, ironCells, surveyWithReserve,
            (px, py) => cap.StoneHaulCandidate(ironPlan, buildings, px, py, overlappingReserve), out nx, out ny) &&
            !(nx == ix && ny == iy) && !cap.StockpileExpansionBlocked(5, nx, ny, buildings, overlappingReserve),
            "iron selector failed to skip cursor overlapping Stockpile #2 reserve (" + ix + "," + iy + ")");

        // Also cover the +2 right/bottom StockpileExpansionBlocked rim (outside [-2..+1], inside [-2..+2]):
        // StoneHaulCandidate must reject it during survey so Captain.Build never drops it at pre-submit.
        var rimReserve = new HashSet<int> { (ix + 2) * GameWorld.NativeWidth + iy };
        RequireIron(!cap.StoneHaulCandidate(ironPlan, buildings, ix, iy, rimReserve),
            "StoneHaulCandidate allowed iron cursor whose +2 StockpileExpansionBlocked rim hit Stockpile #2 reserve");
        // Verify InnerLayer caching: ranking many iron candidates must NOT recompute Stockpile #2 reserve per candidate.
        var layerCap = CreateIronTestCaptain("The Copper Rider");
        layerCap.home = keep;
        int layerStockReads = 0;
        Func<int, int, E.LogicDebugInfo> countingLayerRead = (px, py) => {
            if (px >= stockpile.X - 6 && px <= stockpile.X + 10 && py >= stockpile.Y - 6 && py <= stockpile.Y + 10)
                layerStockReads++;
            return read(px, py);
        };
        layerCap.mineralTerrain = read;
        layerCap.layerTerrain = countingLayerRead;
        var inner = (TeamEnclosure)FormatterServices.GetUninitializedObject(typeof(TeamEnclosure));
        var teFlags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        typeof(TeamEnclosure).GetField("Keeps", teFlags).SetValue(inner, new List<Building> { keep });
        typeof(TeamEnclosure).GetField("Sites", teFlags).SetValue(inner, new List<TeamEnclosure.Site>());
        typeof(TeamEnclosure).GetField("reserved", teFlags).SetValue(inner, new HashSet<int>());
        var boundsField = typeof(TeamEnclosure).GetField("boundary", teFlags);
        object boundsBox = Activator.CreateInstance(boundsField.FieldType);
        boundsField.FieldType.GetField("L", teFlags).SetValue(boundsBox, 640);
        boundsField.FieldType.GetField("R", teFlags).SetValue(boundsBox, 690);
        boundsField.FieldType.GetField("T", teFlags).SetValue(boundsBox, 435);
        boundsField.FieldType.GetField("B", teFlags).SetValue(boundsBox, 475);
        boundsField.SetValue(inner, boundsBox);
        layerCap.shared = inner;
        int lix = 0, liy = 0;
        RequireIron(layerCap.FrontierMineralSite(ironPlan, ironCells, buildings, ref lix, ref liy),
            "FrontierMineralSite should succeed with active InnerLayer");
        RequireIron(layerStockReads == 0,
            "LayerPlacement recomputed StockpileExpansionReserve via layerTerrain (" + layerStockReads + " stockpile reads) instead of reusing cached reserve");
    }

    private static void CheckIronMineAffordabilityAndTimberFloor()
    {
        RequireIron(MapperWoodCost(Enums.eMappers.MAPPER_IRON_MINE) == 20 &&
            MapperGoldCost(Enums.eMappers.MAPPER_IRON_MINE) == 0,
            "native iron mine mapper cost must remain 20w/0g");

        var cap = CreateIronTestCaptain("The Copper Rider");
        var ironPlan = new Plan("iron", 8, 100);
        var hud = new E.PlayStateReturnData {
            gold = 0, total_food = 50, peasants_available_for_troops = 4, game_time = 2000
        };

        // First iron mine blocked below 20 wood, allowed at 20 wood even with 0 gold.
        hud.resources[2] = 19;
        RequireIron(!cap.StoneIndustryAffordable(ironPlan, &hud), "iron mine allowed below 20 wood");
        hud.resources[2] = 20;
        RequireIron(cap.StoneIndustryAffordable(ironPlan, &hud), "first iron mine blocked at 20 wood");

        // 3rd+ expansion iron mines still enforce 20 wood + food/peasant floors.
        cap.counts[5] = 2;
        hud.resources[2] = 19;
        RequireIron(!cap.StoneIndustryAffordable(ironPlan, &hud), "expansion iron mine allowed below 20 wood");
        hud.resources[2] = 20;
        hud.total_food = 19;
        RequireIron(!cap.StoneIndustryAffordable(ironPlan, &hud), "expansion iron mine allowed under food shortage");
        hud.total_food = 20;
        hud.peasants_available_for_troops = 1;
        RequireIron(!cap.StoneIndustryAffordable(ironPlan, &hud), "expansion iron mine allowed with < 2 peasants");
        hud.peasants_available_for_troops = 2;
        RequireIron(cap.StoneIndustryAffordable(ironPlan, &hud), "expansion iron mine blocked with 20w, 20 food, 2 peasants");

        // Threat cap blocks iron mine construction.
        cap.frontierThreat = 6;
        RequireIron(!cap.StoneIndustryAffordable(ironPlan, &hud), "iron mine allowed under high frontier threat");

        // Copper opening timber protection preserves 40w floor (and +10w missing-post margin) for 20w Iron Mine.
        RequireIron(!CopperTimberBuildAllowed("The Copper Rider", 5, 20, 0, true, false, true, 59, false) &&
            CopperTimberBuildAllowed("The Copper Rider", 5, 20, 0, true, false, true, 60, false) &&
            !CopperTimberBuildAllowed("The Copper Rider", 5, 20, 0, true, false, true, 69, true) &&
            CopperTimberBuildAllowed("The Copper Rider", 5, 20, 0, true, false, true, 70, true),
            "Copper timber protection must preserve 40w floor (and 10w missing-post margin) across 20w iron mine builds");
    }

    private static void CheckIronMineSettlementReadback()
    {
        var ironReq = new SettlementRequest {
            StoneHaul = true, RawStatus = -1, X = 716, Y = 488, Expires = 982, GoldCost = 0,
            Name = "iron", Existing = new HashSet<uint> { 300 }
        };
        RequireIron(ironReq.AcceptsRawFailure, "iron mine settlement request must await readback after raw -1");
        RequireIron(ironReq.Matches(new Building { Type = 5, X = 714, Y = 486, Serial = 8001 }, 5),
            "match exact native iron mine origin (714,486) for cursor (716,488)");
        RequireIron(!ironReq.Matches(new Building { Type = 5, X = 714, Y = 486, Serial = 300 }, 5),
            "ignore previously existing iron mine serial");
        RequireIron(!ironReq.Matches(new Building { Type = 5, X = 715, Y = 487, Serial = 8002 }, 5),
            "reject (-1,-1) wrong-offset iron mine origin");
        RequireIron(!ironReq.Matches(new Building { Type = 5, X = 713, Y = 485, Serial = 8003 }, 5),
            "reject (-3,-3) wrong-offset iron mine origin");
        RequireIron(!ironReq.Matches(new Building { Type = 5, X = 716, Y = 488, Serial = 8004 }, 5),
            "reject cursor-coordinate unshifted iron mine origin");

        // Behavioral lifecycle: FrontierMineralSite -> pending raw -1 request -> SurveyFrontierSettlement timeout ->
        // EstateBuildMiss backoff -> 2nd timeout -> retry-cap rotation -> exact (-2,-2) readback confirmation.
        Dictionary<int, E.LogicDebugInfo> tiles;
        Building keep, stockpile, eastGate, northGate;
        List<int> cells;
        BuildCraterLakeIronFixture(out tiles, out keep, out stockpile, out eastGate, out northGate, out cells);
        var plain = IronPlain();
        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo v;
            return tiles.TryGetValue(px * GameWorld.NativeWidth + py, out v) ? v : plain;
        };
        var cap = CreateIronTestCaptain("The Copper Rider");
        cap.home = keep;
        cap.mineralTerrain = read;
        cap.layerTerrain = read;
        cap.nextWildlifeSurvey = int.MaxValue;
        cap.nextSettlementLog = int.MaxValue;
        cap.workforce = new WorkforceBudget();
        cap.workforce.Observe(3, 0, 1, 1);  // staffed woodcutter
        cap.workforce.Observe(32, 0, 1, 1); // staffed orchard (edible food output)
        cap.timberOutput.Observe(100, 0, true);
        cap.timberOutput.Observe(900, 40, true);
        cap.foodOutput.Observe(100, 0, true);
        cap.foodOutput.Observe(900, 40, true);

        var buildings = new List<Building> { keep, stockpile, eastGate, northGate };
        var own = new List<Building>(buildings);
        var ironPlan = new Plan("iron", 8, 100);
        var hud = new E.PlayStateReturnData {
            gold = 400, total_food = 60, population = 20, housing_cap = 32,
            peasants_available_for_troops = 8, game_time = 1000
        };
        hud.resources[2] = 60;

        // First selection picks best flat 16/16 cursor (716,487); simulate raw -1 submission accounting.
        int c1x = 0, c1y = 0;
        RequireIron(cap.EstateBuildReady(ironPlan, &hud), "iron plan should be build-ready before submission");
        RequireIron(cap.FrontierMineralSite(ironPlan, cells, buildings, ref c1x, ref c1y) && c1x == 716 && c1y == 487,
            "initial lifecycle selection expected (716,487), got (" + c1x + "," + c1y + ")");
        int key1 = StoneSiteKey(5, c1x, c1y);
        cap.stoneSiteTries[key1] = Count(cap.stoneSiteTries, key1) + 1;
        cap.settlementRequests[5] = new SettlementRequest {
            StoneHaul = true, RawStatus = -1, X = c1x, Y = c1y, Expires = hud.game_time + SettlementOrderWindow,
            GoldCost = 0, Name = ironPlan.Name, Existing = new HashSet<uint>()
        };
        RequireIron(cap.PendingGoldDebits(1040) == 0, "zero-gold iron mine request should not add pending gold debits");
        RequireIron(!cap.EstateBuildReady(ironPlan, &hud), "pending raw -1 iron request must hold EstateBuildReady false");

        // Before expiry, SurveyFrontierSettlement keeps the request pending without triggering backoff.
        hud.game_time = 1040;
        cap.SurveyFrontierSettlement(1040, &hud, null, own);
        RequireIron(cap.settlementRequests.ContainsKey(5) && !cap.estateRetries.ContainsKey(5),
            "raw -1 iron request should stay pending before expiry");

        // At expiry with no matching building, SurveyFrontierSettlement records EstateBuildMiss backoff.
        hud.game_time = 1080;
        cap.SurveyFrontierSettlement(1080, &hud, null, own);
        RequireIron(!cap.settlementRequests.ContainsKey(5) && cap.estateRetries.ContainsKey(5),
            "expired unconfirmed iron request must clear pending state and schedule retry backoff");
        RequireIron(!cap.EstateBuildReady(ironPlan, &hud), "iron plan must respect EstateRetry backoff right after timeout");
        hud.game_time = cap.estateRetries[5].Next;
        RequireIron(cap.EstateBuildReady(ironPlan, &hud), "iron plan should become ready once EstateRetry window elapses");

        // After a 2nd unconfirmed attempt at (716,487), FrontierMineralSite rotates past the retired cursor.
        cap.stoneSiteTries[key1] = Count(cap.stoneSiteTries, key1) + 1;
        cap.settlementRequests[5] = new SettlementRequest {
            StoneHaul = true, RawStatus = -1, X = c1x, Y = c1y, Expires = hud.game_time + SettlementOrderWindow,
            GoldCost = 0, Name = ironPlan.Name, Existing = new HashSet<uint>()
        };
        hud.game_time += SettlementOrderWindow;
        cap.SurveyFrontierSettlement(hud.game_time, &hud, null, own);
        hud.game_time = cap.estateRetries[5].Next;
        int c2x = 0, c2y = 0;
        RequireIron(cap.FrontierMineralSite(ironPlan, cells, buildings, ref c2x, ref c2y) && !(c2x == c1x && c2y == c1y),
            "FrontierMineralSite failed to rotate past twice-timed-out cursor (" + c1x + "," + c1y + "), got (" + c2x + "," + c2y + ")");

        // Submit rotated cursor c2 with raw -1; wrong-offset building is ignored while exact (-2,-2) origin confirms and clears backoff.
        cap.settlementRequests[5] = new SettlementRequest {
            StoneHaul = true, RawStatus = -1, X = c2x, Y = c2y, Expires = hud.game_time + SettlementOrderWindow,
            GoldCost = 0, Name = ironPlan.Name, Existing = new HashSet<uint>()
        };
        hud.game_time += 20;
        var wrongOriginOwn = new List<Building>(own) {
            new Building { Id = 401, Owner = 1, Type = 5, Serial = 8101, X = c2x - 1, Y = c2y - 1 }
        };
        cap.SurveyFrontierSettlement(hud.game_time, &hud, null, wrongOriginOwn);
        RequireIron(cap.settlementRequests.ContainsKey(5),
            "SurveyFrontierSettlement falsely confirmed wrong-offset (-1,-1) iron mine");

        hud.game_time += 10;
        var exactOriginOwn = new List<Building>(own) {
            new Building { Id = 402, Owner = 1, Type = 5, Serial = 8102, X = c2x - 2, Y = c2y - 2 }
        };
        cap.SurveyFrontierSettlement(hud.game_time, &hud, null, exactOriginOwn);
        RequireIron(!cap.settlementRequests.ContainsKey(5) && !cap.estateRetries.ContainsKey(5) &&
            cap.EstateBuildReady(ironPlan, &hud),
            "exact (-2,-2) native readback should confirm iron mine, clear retry backoff, and restore EstateBuildReady");
    }

    private static Captain CreateIronTestCaptain(string lord)
    {
        var cap = (Captain)FormatterServices.GetUninitializedObject(typeof(Captain));
        Action<string, object> set = (name, val) =>
            typeof(Captain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(cap, val);
        set("seat", 1);
        set("frontierName", lord);
        set("counts", new Dictionary<int, int>());
        set("stoneSiteTries", new Dictionary<int, int>());
        set("mineralRetryAfter", new Dictionary<int, int>());
        set("settlementRequests", new Dictionary<int, SettlementRequest>());
        set("pendingTrades", new List<ReplayTrade>());
        set("closedWorkerGates", new Dictionary<int, ClosedWorkerGate>());
        set("alliedLords", new HashSet<int>());
        set("lastTrial", new Dictionary<int, int>());
        set("curtain", new List<Site>());
        set("previousPerimeters", new List<TeamEnclosure>());
        set("frontierMoat", new List<MoatCell>());
        set("resourceRoads", new HashSet<int>());
        set("layerCapacity", new Dictionary<TeamEnclosure, List<TeamEnclosure.CapacitySite>>());
        set("layerServiceAttempts", new List<LayerServiceAttempt>());
        set("layerPlacementRetryAfter", new Dictionary<string, int>());
        set("deposits", new Dictionary<int, List<int>>());
        set("estateRetries", new Dictionary<int, EstateRetry>());
        set("events", new List<object>());
        set("timberOutput", new WorkforceOutput());
        set("foodOutput", new WorkforceOutput());
        return cap;
    }
}
