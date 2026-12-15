using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Crusader.Game;
using E = EngineInterface;

internal static class StoneHaulPlacementChecks
{
    internal static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            string path = Path.Combine(args[0], new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run();
        Console.WriteLine("PASS: Crater Lake quarry/tether selection, two-quarry built-origin service agreement, stone-rock ranking, production north-gate detours, estate/reservation pre-submit checks, 20w/5w affordability, timber/stone reserves, and exact native readback.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run() { Captain.CheckStoneHaulPlacement(); }
}

public sealed unsafe partial class Captain
{
    internal static void CheckStoneHaulPlacement()
    {
        CheckCraterLakeQuarrySelection();
        CheckCraterLakeTetherSelection();
        CheckTwoQuarryTetherOriginServiceAgreement();
        CheckProductionDetourAndEstateBoundaries();
        CheckStoneHaulAffordabilityAndReserves();
        CheckStoneHaulSettlementReadback();
    }

    private static void RequireStone(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static E.LogicDebugInfo PlateauPlain()
    {
        return new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = 130, default_height_layer = 130, logic_layer = 0x8000
        };
    }

    private static void BuildCraterLakeStoneFixture(out Dictionary<int, E.LogicDebugInfo> tiles,
        out Building keep, out Building stockpile, out Building eastGate, out Building northGate, out List<int> cells)
    {
        var plain = PlateauPlain();
        var unlinked = new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = 130, default_height_layer = 130, logic_layer = 0x80
        };
        tiles = new Dictionary<int, E.LogicDebugInfo>();
        keep = new Building { Id = 3, Owner = 1, Type = 41, X = 654, Y = 448 };
        stockpile = new Building { Id = 9, Owner = 1, Type = 10, X = 664, Y = 450 };
        eastGate = new Building { Id = 200, Owner = 1, Type = 46, X = 690, Y = 448 };
        northGate = new Building { Id = 201, Owner = 1, Type = 46, X = 650, Y = 412 };

        var stockTile = plain;
        stockTile.structure_layer = stockpile.Id;
        for (int dx = 0; dx < 3; dx++)
            for (int dy = 0; dy < 3; dy++)
                tiles[(stockpile.X + dx) * GameWorld.NativeWidth + (stockpile.Y + dy)] = stockTile;

        // Paint the observed Crater Lake stone outcrop and surrounding unlinked cliffs/shrubs:
        // - Coarse 5x5 town_stone_value hints cover x=720..729, y=455..472.
        // - Actual 0x20000 stone rock starts around y=459..472, x=719..729, with (726,462) sand.
        // - Unlinked tiles at (723..729,455..457) and west cliff at (717..718,464..472).
        // - Live shrubs (0xb000, organism_layer > 0) at (719,464) and (720,464).
        Func<int, int, bool> isStoneRock = (px, py) => {
            if (py == 458 && px == 724) return true;
            if (py == 459 && px >= 723 && px <= 726) return true;
            if ((py == 460 || py == 461) && px >= 722 && px <= 726) return true;
            if (py == 462 && px >= 721 && px <= 725) return true; // (726,462) is sand -> (724,465) is 35/36
            if (py == 463 && px >= 721 && px <= 727) return true;
            if (py == 464 && px >= 721 && px <= 729) return true;
            if ((py == 465 || py == 466) && px >= 720 && px <= 729) return true;
            if (py >= 467 && py <= 472 && px >= 719 && px <= 728) return true;
            return false;
        };
        for (int px = 714; px <= 731; px++) {
            for (int py = 452; py <= 473; py++) {
                int key = px * GameWorld.NativeWidth + py;
                var cell = plain;
                if (px >= 720 && px <= 729 && py >= 455 && py <= 472) {
                    cell.town_stone_value = py < 460 ? 3 : py < 465 ? 18 : 25;
                }
                if (isStoneRock(px, py)) {
                    cell.logic_layer = StoneHaulSurvey.StoneFlag;
                    if (cell.town_stone_value == 0) cell.town_stone_value = 5;
                }
                // Unlinked north/east ridge matching (720,455) and (720,456) readback.
                if (py <= 454 && px >= 718 && px <= 724) cell = unlinked;
                if (py >= 455 && py <= 457 && px >= 723 && px <= 729) {
                    cell = unlinked;
                    cell.town_stone_value = 3;
                }
                // West cliff edge south of y=463.
                if (py >= 464 && px >= 717 && px <= 718) {
                    cell = unlinked;
                    cell.town_stone_value = py >= 465 ? 5 : 0;
                }
                // Two live shrubs at (719,464) and (720,464).
                if (py == 464 && (px == 719 || px == 720)) {
                    cell = plain;
                    cell.logic_layer = 0xb000;
                    cell.organism_layer = 412;
                    cell.town_stone_value = px == 720 ? 18 : 0;
                }
                tiles[key] = cell;
            }
        }

        // Collect cells in the exact same Manhattan order as Captain.ResourceSite.
        cells = new List<int>();
        for (int px = 714; px <= 731; px++)
            for (int py = 452; py <= 473; py++) {
                E.LogicDebugInfo c;
                if (tiles.TryGetValue(px * GameWorld.NativeWidth + py, out c) && c.town_stone_value > 0)
                    cells.Add(px * GameWorld.NativeWidth + py);
            }
        int kx = keep.X, ky = keep.Y;
        cells = cells.OrderBy(c => Math.Abs(c / GameWorld.NativeWidth - kx) + Math.Abs(c % GameWorld.NativeWidth - ky)).ToList();
    }

    private static void CheckCraterLakeQuarrySelection()
    {
        Dictionary<int, E.LogicDebugInfo> tiles;
        Building keep, stockpile, eastGate, northGate;
        List<int> cells;
        BuildCraterLakeStoneFixture(out tiles, out keep, out stockpile, out eastGate, out northGate, out cells);

        var plain = PlateauPlain();
        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo value;
            return tiles.TryGetValue(px * GameWorld.NativeWidth + py, out value) ? value : plain;
        };
        var reserved = new HashSet<int>();
        var openGates = new List<Building> { eastGate, northGate };
        Func<StoneHaulSurvey> makeSurvey = () => new StoneHaulSurvey(read,
            (px, py) => reserved.Contains(px * GameWorld.NativeWidth + py),
            new[] { stockpile }, openGates);

        // Historical rejected cursors and coarse 5x5 fringe cursors must fail QuarryFootprint.
        int stoneTiles;
        foreach (var bad in new[] { new[] { 720, 455 }, new[] { 720, 456 }, new[] { 721, 455 },
            new[] { 720, 459 }, new[] { 720, 460 }, new[] { 720, 461 }, new[] { 721, 461 }, new[] { 722, 461 } }) {
            RequireStone(!makeSurvey().QuarryFootprint(bad[0], bad[1], out stoneTiles),
                "fringe or unlinked cursor (" + bad[0] + "," + bad[1] + ") should be rejected (stoneTiles=" + stoneTiles + ")");
        }
        // Paid positive (724,465) passes with 35/36 stone rock tiles.
        RequireStone(makeSurvey().QuarryFootprint(724, 465, out stoneTiles) && stoneTiles == 35,
            "paid Crater Lake positive (724,465) should pass with 35/36 stone tiles");

        // SelectQuarrySite picks the full 36/36 core stone cursor (724,466) ahead of 35/36 (724,465) and fringe tiles.
        int qx, qy;
        RequireStone(SelectQuarrySite(keep, cells, makeSurvey(), null, out qx, out qy),
            "Crater Lake stone outcrop should produce an eligible quarry cursor");
        RequireStone(qx == 724 && qy == 466,
            "expected full-coverage quarry cursor (724,466), got (" + qx + "," + qy + ")");

        // Retiring (724,466) advances cleanly to Garran's paid positive (724,465) or full-coverage (723,468) — never fringe sand.
        RequireStone(SelectQuarrySite(keep, cells, makeSurvey(), (px, py) => !(px == 724 && py == 466), out qx, out qy),
            "fallback quarry cursor should remain available");
        RequireStone(makeSurvey().QuarryFootprint(qx, qy, out stoneTiles) && stoneTiles >= 35,
            "fallback cursor (" + qx + "," + qy + ") dropped to low stone coverage " + stoneTiles);

        // Gate approach reservation intersecting the 6x6 footprint blocks that cursor.
        reserved.Add(721 * GameWorld.NativeWidth + 463); // top-left corner of (724,466)
        RequireStone(SelectQuarrySite(keep, cells, makeSurvey(), null, out qx, out qy) && !(qx == 724 && qy == 466),
            "reserved approach tile at (721,463) failed to exclude (724,466)");
        reserved.Clear();

        // Seal a closed castle perimeter around stockpile 9 (north wall y=412, south wall y=484,
        // west wall x=640, east wall x=690) with east gate closed and north gate (650,412) controlled.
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
        northGateTile.path_linkage_layer = 1 | 16; // N-S reciprocal passage through north gate
        tiles[northGate.X * GameWorld.NativeWidth + northGate.Y] = northGateTile;

        openGates.Clear();
        RequireStone(!SelectQuarrySite(keep, cells, makeSurvey(), null, out qx, out qy),
            "quarry should be rejected when both east and north gates are closed");
        openGates.Add(northGate);
        RequireStone(SelectQuarrySite(keep, cells, makeSurvey(), null, out qx, out qy),
            "quarry should route via open north gate (650,412) when east gate is closed");
    }

    private static void CheckCraterLakeTetherSelection()
    {
        Dictionary<int, E.LogicDebugInfo> tiles;
        Building keep, stockpile, eastGate, northGate;
        List<int> cells;
        BuildCraterLakeStoneFixture(out tiles, out keep, out stockpile, out eastGate, out northGate, out cells);

        var plain = PlateauPlain();
        var quarry = new Building { Id = 206, Owner = 1, Type = 20, X = 721, Y = 462 };
        var quarryTile = plain;
        quarryTile.structure_layer = quarry.Id;
        quarryTile.path_connection_layer = 0;
        quarryTile.path_linkage_layer = 0;
        for (int px = 721; px <= 726; px++)
            for (int py = 462; py <= 467; py++)
                tiles[px * GameWorld.NativeWidth + py] = quarryTile;

        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo value;
            return tiles.TryGetValue(px * GameWorld.NativeWidth + py, out value) ? value : plain;
        };
        var cap = CreateStoneTestCaptain("The Copper Rider");
        cap.home = keep;
        cap.mineralTerrain = read;

        var own = new List<Building> { keep, stockpile, quarry };
        var reserved = new HashSet<int>();
        var openGates = new List<Building> { eastGate, northGate };
        Func<StoneHaulSurvey> makeSurvey = () => new StoneHaulSurvey(read,
            (px, py) => reserved.Contains(px * GameWorld.NativeWidth + py),
            new[] { stockpile }, openGates);

        // Paid tether (716,461) connects to both quarry 206 and stockpile 9, and is clear of mineral reservations.
        RequireStone(!cap.FrontierMineralReserved(4, 716, 461), "paid tether (716,461) should not trip mineral reservation");
        RequireStone(cap.FrontierMineralReserved(4, 716, 462), "mineral reservation should guard unbuilt stone near (716,462)");
        RequireStone(makeSurvey().Tether(716, 461, quarry), "paid Crater Lake tether (716,461) should pass survey");

        // SelectOxTetherSite picks an accessible, non-mineral-reserved tether site and skips retired cursors.
        int tx, ty;
        RequireStone(cap.SelectOxTetherSite(own, makeSurvey(),
            (px, py) => cap.FrontierMineralReserved(4, px, py),
            (px, py) => reserved.Contains(px * GameWorld.NativeWidth + py),
            null, q => 3, out tx, out ty),
            "should find an accessible ox tether site for Crater Lake quarry 206");
        RequireStone(!cap.FrontierMineralReserved(4, tx, ty) && makeSurvey().Tether(tx, ty, quarry),
            "selected ox tether (" + tx + "," + ty + ") must pass mineral reservation and tether survey");

        // Retiring the first chosen tether advances cleanly to another clear linked site.
        int firstX = tx, firstY = ty;
        RequireStone(cap.SelectOxTetherSite(own, makeSurvey(),
            (px, py) => cap.FrontierMineralReserved(4, px, py),
            (px, py) => reserved.Contains(px * GameWorld.NativeWidth + py),
            (px, py) => !(px == firstX && py == firstY), q => 3, out tx, out ty) &&
            !(tx == firstX && ty == firstY),
            "ox tether selector should advance past a cursor that reached its retry cap");

        // Blocking all ground routes between quarry and stockpile rejects all tether placements.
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
        openGates.Clear();
        RequireStone(!cap.SelectOxTetherSite(own, makeSurvey(),
            (px, py) => cap.FrontierMineralReserved(4, px, py),
            (px, py) => reserved.Contains(px * GameWorld.NativeWidth + py),
            null, q => 3, out tx, out ty),
            "ox tether selector should reject all sites when no open route reaches the stockpile");
    }

    private static void CheckTwoQuarryTetherOriginServiceAgreement()
    {
        var plain = PlateauPlain();
        var wall = plain;
        wall.height_layer = 170;
        wall.wall_gfx_layer = 1;

        var keep = new Building { Id = 3, Owner = 1, Type = 41, X = 30, Y = 12 };
        var stockpile = new Building { Id = 9, Owner = 1, Type = 10, X = 36, Y = 12 };
        var quarry201 = new Building { Id = 201, Owner = 1, Type = 20, X = 38, Y = 20 };
        var quarry202 = new Building { Id = 202, Owner = 1, Type = 20, X = 20, Y = 20 };

        Func<bool, bool, Dictionary<int, E.LogicDebugInfo>> buildGrid = (block201, block202) => {
            var map = new Dictionary<int, E.LogicDebugInfo>();
            var stockTile = plain;
            stockTile.structure_layer = stockpile.Id;
            for (int dx = 0; dx < 3; dx++)
                for (int dy = 0; dy < 3; dy++)
                    map[(stockpile.X + dx) * GameWorld.NativeWidth + (stockpile.Y + dy)] = stockTile;

            foreach (var q in new[] { quarry201, quarry202 }) {
                var qTile = plain;
                qTile.structure_layer = q.Id;
                qTile.path_connection_layer = 0;
                qTile.path_linkage_layer = 0;
                for (int px = q.X; px < q.X + 6; px++)
                    for (int py = q.Y; py < q.Y + 6; py++)
                        map[px * GameWorld.NativeWidth + py] = qTile;
            }

            Action<Building> enclose = q => {
                for (int px = q.X - 1; px <= q.X + 6; px++) {
                    map[px * GameWorld.NativeWidth + (q.Y - 1)] = wall;
                    map[px * GameWorld.NativeWidth + (q.Y + 6)] = wall;
                }
                for (int py = q.Y - 1; py <= q.Y + 6; py++) {
                    map[(q.X - 1) * GameWorld.NativeWidth + py] = wall;
                    map[(q.X + 6) * GameWorld.NativeWidth + py] = wall;
                }
            };
            if (block201) enclose(quarry201);
            if (block202) enclose(quarry202);
            return map;
        };

        // Scenario A: quarry 201 at (38,20) has an open haul route; quarry 202 at (20,20) is walled off.
        // Cursor (29,27) ties at Chebyshev distance 9 to both quarries (favoring ID 201 on cursor),
        // but its built origin (28,26) is distance 8 to blocked quarry 202 vs 10 to quarry 201.
        var tilesA = buildGrid(false, true);
        Func<int, int, E.LogicDebugInfo> readA = (px, py) => {
            E.LogicDebugInfo v;
            return tilesA.TryGetValue(px * GameWorld.NativeWidth + py, out v) ? v : plain;
        };
        var cap = CreateStoneTestCaptain("The Copper Rider");
        cap.home = keep;
        cap.mineralTerrain = readA;
        var own = new List<Building> { keep, stockpile, quarry201, quarry202 };
        var surveyA = new StoneHaulSurvey(readA, (px, py) => false, new[] { stockpile }, new Building[0]);

        RequireStone(surveyA.Tether(29, 27, quarry201) && !surveyA.Tether(29, 27, quarry202),
            "fixture mismatch: cursor (29,27) must route to open quarry 201 and fail blocked quarry 202");

        int tx, ty;
        RequireStone(!cap.SelectOxTetherSite(own, surveyA, (px, py) => false, (px, py) => false,
            (px, py) => px == 29 && py == 27, q => 3, out tx, out ty),
            "selector accepted cursor (29,27) whose built origin (28,26) credits blocked quarry 202");

        // Built-origin tie-break: cursor (30,27) builds at origin (29,26), equidistant (9) to 201 and 202;
        // lowest ID tie-break credits open quarry 201 and must pass selection, readback, and service accounting.
        RequireStone(cap.SelectOxTetherSite(own, surveyA, (px, py) => false, (px, py) => false,
            (px, py) => px == 30 && py == 27, q => 3, out tx, out ty) && tx == 30 && ty == 27,
            "selector rejected tie-broken cursor (30,27) whose built origin (29,26) credits open quarry 201");
        var reqA = new SettlementRequest {
            StoneHaul = true, RawStatus = -1, X = tx, Y = ty, Expires = 900, GoldCost = 0,
            Name = "ox", Existing = new HashSet<uint>()
        };
        var builtA = new Building {
            Id = 301, Owner = 1, Type = 4, Serial = 9001,
            X = tx - StoneHaulSurvey.TetherOriginOffset, Y = ty - StoneHaulSurvey.TetherOriginOffset
        };
        RequireStone(reqA.Matches(builtA, 4), "exact-origin readback must confirm built tether at (29,26)");
        var serviceA = cap.QuarryOxService(new List<Building>(own) { builtA });
        RequireStone(Count(serviceA, quarry201.Id) == 1 && Count(serviceA, quarry202.Id) == 0,
            "service accounting must credit open quarry 201 (got 201=" + Count(serviceA, quarry201.Id) +
            ", 202=" + Count(serviceA, quarry202.Id) + ")");

        // Unrestricted production FrontierOxSite must pick a cursor whose confirmed built origin credits open quarry 201.
        int fx = 0, fy = 0;
        var oxPlan = new Plan("ox", 6, 40);
        RequireStone(cap.FrontierOxSite(oxPlan, own, own, ref fx, ref fy),
            "production FrontierOxSite should find a valid tether site for open quarry 201");
        var builtProd = new Building {
            Id = 302, Owner = 1, Type = 4, Serial = 9002,
            X = fx - StoneHaulSurvey.TetherOriginOffset, Y = fy - StoneHaulSurvey.TetherOriginOffset
        };
        var serviceProd = cap.QuarryOxService(new List<Building>(own) { builtProd });
        RequireStone(Count(serviceProd, quarry201.Id) == 1 && Count(serviceProd, quarry202.Id) == 0 &&
            surveyA.Tether(fx, fy, quarry201),
            "production FrontierOxSite selection (" + fx + "," + fy + ") disagreed with QuarryOxService credit");

        // Scenario B: reverse — quarry 201 is walled off, quarry 202 is open.
        // Cursor (30,27) -> origin (29,26) ties and credits blocked quarry 201 -> MUST be rejected.
        // Cursor (29,27) -> origin (28,26) is closer to open quarry 202 (8 vs 10) -> MUST be accepted and credited to 202.
        var tilesB = buildGrid(true, false);
        Func<int, int, E.LogicDebugInfo> readB = (px, py) => {
            E.LogicDebugInfo v;
            return tilesB.TryGetValue(px * GameWorld.NativeWidth + py, out v) ? v : plain;
        };
        cap.mineralTerrain = readB;
        var surveyB = new StoneHaulSurvey(readB, (px, py) => false, new[] { stockpile }, new Building[0]);
        RequireStone(!surveyB.Tether(29, 27, quarry201) && surveyB.Tether(29, 27, quarry202),
            "reverse fixture mismatch: cursor (29,27) must route to open quarry 202 and fail blocked quarry 201");
        RequireStone(!cap.SelectOxTetherSite(own, surveyB, (px, py) => false, (px, py) => false,
            (px, py) => px == 30 && py == 27, q => 3, out tx, out ty),
            "selector accepted cursor (30,27) whose tie-broken built origin (29,26) credits blocked quarry 201");
        RequireStone(cap.SelectOxTetherSite(own, surveyB, (px, py) => false, (px, py) => false,
            (px, py) => px == 29 && py == 27, q => 3, out tx, out ty) && tx == 29 && ty == 27,
            "selector rejected cursor (29,27) whose built origin (28,26) credits open quarry 202");
        var builtB = new Building {
            Id = 303, Owner = 1, Type = 4, Serial = 9003,
            X = tx - StoneHaulSurvey.TetherOriginOffset, Y = ty - StoneHaulSurvey.TetherOriginOffset
        };
        var serviceB = cap.QuarryOxService(new List<Building>(own) { builtB });
        RequireStone(Count(serviceB, quarry202.Id) == 1 && Count(serviceB, quarry201.Id) == 0,
            "reverse service accounting must credit open quarry 202 (got 201=" + Count(serviceB, quarry201.Id) +
            ", 202=" + Count(serviceB, quarry202.Id) + ")");
    }

    private static void CheckProductionDetourAndEstateBoundaries()
    {
        Dictionary<int, E.LogicDebugInfo> tiles;
        Building keep, stockpile, eastGate, northGate;
        List<int> cells;
        BuildCraterLakeStoneFixture(out tiles, out keep, out stockpile, out eastGate, out northGate, out cells);

        var plain = PlateauPlain();
        var wall = plain;
        wall.height_layer = 170;
        wall.wall_gfx_layer = 1;
        // Closed castle perimeter [640..690, 412..484] with east gate closed and north gate (650,412) open.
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

        // Obstruct the three straight-line EstateApproach samples (n=4 west/north/NW) outside (724,466)'s
        // 6x6 footprint [721..726, 463..468] while keeping the reciprocal detour to north gate (650,412) open.
        var obstacle = plain;
        obstacle.structure_layer = 999;
        obstacle.path_connection_layer = 0;
        obstacle.path_linkage_layer = 0;
        tiles[720 * GameWorld.NativeWidth + 466] = obstacle;
        tiles[724 * GameWorld.NativeWidth + 462] = obstacle;
        tiles[720 * GameWorld.NativeWidth + 462] = obstacle;

        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo value;
            return tiles.TryGetValue(px * GameWorld.NativeWidth + py, out value) ? value : plain;
        };

        var cap = CreateStoneTestCaptain("The Copper Rider");
        cap.home = keep;
        cap.mineralTerrain = read;
        cap.closedWorkerGates[eastGate.Id] = new ClosedWorkerGate { X = eastGate.X, Y = eastGate.Y, LastDanger = 100 };
        var buildings = new List<Building> { keep, stockpile, eastGate, northGate };
        var quarryPlan = new Plan("quarry", 3, 95);

        int qx = 0, qy = 0;
        RequireStone(cap.FrontierMineralSite(quarryPlan, new List<int> { 724 * GameWorld.NativeWidth + 466 }, buildings, ref qx, ref qy) &&
            qx == 724 && qy == 466,
            "production FrontierMineralSite rejected valid north-gate quarry detour when straight EstateApproach lanes were blocked");
        string why;
        var own = buildings.Where(b => b.Owner == 1).ToList();
        RequireStone(cap.StoneHaulPreSubmitValid(quarryPlan, own, buildings, qx, qy, read(qx, qy), out why) &&
            why.Contains("stockpile 9"),
            "production pre-submit quarry check rejected valid north-gate detour: " + why);

        // Reservations on the 6x6 footprint (e.g., curtain / gate approach reservation) must still reject (724,466).
        cap.curtain.Add(new Site { X = 718, Y = 463, Mapper = 25 }); // reserves +/-3 -> touches (721,463) inside 6x6
        int rx = 0, ry = 0;
        RequireStone(!cap.FrontierMineralSite(quarryPlan, new List<int> { 724 * GameWorld.NativeWidth + 466 }, buildings, ref rx, ref ry),
            "production FrontierMineralSite ignored curtain reservation touching 6x6 quarry footprint");
        cap.curtain.Clear();
        cap.mineralRetryAfter.Clear();

        // Pre-submit guard must still reject reserved, occupied, off-stone, out-of-estate, and missing-stockpile sites.
        cap.curtain.Add(new Site { X = 724, Y = 466, Mapper = 25 });
        RequireStone(!cap.StoneHaulPreSubmitValid(quarryPlan, own, buildings, qx, qy, read(qx, qy), out why),
            "pre-submit check allowed reserved quarry site");
        cap.curtain.Clear();
        RequireStone(!cap.StoneHaulPreSubmitValid(quarryPlan, own, buildings, 680, 466, plain, out why),
            "pre-submit check allowed off-stone quarry site");
        RequireStone(!cap.StoneHaulPreSubmitValid(quarryPlan, new List<Building> { keep }, buildings, qx, qy, read(qx, qy), out why),
            "pre-submit check allowed quarry without an owned stockpile");

        // Now place quarry 206 at (721,462) and verify production FrontierOxSite + StoneHaulPreSubmitValid accept
        // tether (716,461) via the open north gate even when all three straight EstateApproach lanes
        // ((712,461), (716,457), (712,457)) toward stockpile 9 are obstructed.
        var quarry = new Building { Id = 206, Owner = 1, Type = 20, X = 721, Y = 462 };
        var quarryTile = plain;
        quarryTile.structure_layer = quarry.Id;
        quarryTile.path_connection_layer = 0;
        quarryTile.path_linkage_layer = 0;
        for (int px = 721; px <= 726; px++)
            for (int py = 462; py <= 467; py++)
                tiles[px * GameWorld.NativeWidth + py] = quarryTile;
        tiles[712 * GameWorld.NativeWidth + 461] = obstacle;
        tiles[716 * GameWorld.NativeWidth + 457] = obstacle;
        tiles[712 * GameWorld.NativeWidth + 457] = obstacle;
        // Retire earlier radius=5 cells north of (716,461) so production FrontierOxSite specifically tests (716,461).
        for (int py = 457; py <= 460; py++)
            cap.stoneSiteTries[StoneSiteKey(4, 716, py)] = 2;
        buildings.Add(quarry);
        own = buildings.Where(b => b.Owner == 1).ToList();
        var oxPlan = new Plan("ox", 6, 40);
        int tx = 0, ty = 0;
        RequireStone(cap.FrontierOxSite(oxPlan, own, buildings, ref tx, ref ty) && tx == 716 && ty == 461,
            "production FrontierOxSite rejected valid north-gate tether detour at (716,461), got (" + tx + "," + ty + ")");
        RequireStone(cap.StoneHaulPreSubmitValid(oxPlan, own, buildings, tx, ty, read(tx, ty), out why) &&
            why.Contains("stockpile 9"),
            "production pre-submit tether check rejected valid north-gate detour: " + why);

        // Estate boundary: quarry and tether sites closer to an enemy keep must still be rejected by both
        // production selectors and pre-submit validation.
        var enemyKeep = new Building { Id = 4, Owner = 2, Type = 41, X = 735, Y = 466 };
        var contestedBuildings = new List<Building>(buildings) { enemyKeep };
        RequireStone(!cap.StoneHaulPreSubmitValid(oxPlan, own, contestedBuildings, tx, ty, read(tx, ty), out why),
            "pre-submit check allowed ox tether outside the keep's estate");
        RequireStone(!cap.FrontierOxSite(oxPlan, own, contestedBuildings, ref rx, ref ry),
            "production FrontierOxSite accepted an ox tether outside the keep's estate");
        contestedBuildings.Remove(quarry);
        int ex = 0, ey = 0;
        RequireStone(!cap.FrontierMineralSite(quarryPlan, new List<int> { 724 * GameWorld.NativeWidth + 466 }, contestedBuildings, ref ex, ref ey),
            "production FrontierMineralSite accepted a quarry outside the keep's estate");
        RequireStone(!cap.StoneHaulPreSubmitValid(quarryPlan, own, contestedBuildings, qx, qy, read(qx, qy), out why),
            "pre-submit check allowed a quarry outside the keep's estate");
    }

    private static void CheckStoneHaulAffordabilityAndReserves()
    {
        RequireStone(MapperWoodCost(Enums.eMappers.MAPPER_QUARRY) == 20 &&
            MapperGoldCost(Enums.eMappers.MAPPER_QUARRY) == 0 &&
            MapperWoodCost(Enums.eMappers.MAPPER_OXENBASE) == 5 &&
            MapperGoldCost(Enums.eMappers.MAPPER_OXENBASE) == 0,
            "native quarry and ox tether mapper costs must remain 20w/0g and 5w/0g");

        var cap = CreateStoneTestCaptain("The Copper Rider");
        var quarryPlan = new Plan("quarry", 3, 95);
        var oxPlan = new Plan("ox", 6, 40);
        var hud = new E.PlayStateReturnData {
            gold = 400, total_food = 60, peasants_available_for_troops = 10, game_time = 2000
        };

        // Quarry requires full 20 wood even for the first quarry.
        hud.resources[2] = 19;
        RequireStone(!cap.StoneIndustryAffordable(quarryPlan, &hud), "quarry allowed below 20 wood");
        hud.resources[2] = 20;
        RequireStone(cap.StoneIndustryAffordable(quarryPlan, &hud), "first quarry blocked at 20 wood");

        // Ox tether requires 5 wood for BOTH initial tethers and 3rd/4th expansion tethers.
        cap.counts[20] = 1;
        cap.counts[4] = 0;
        hud.resources[2] = 4;
        RequireStone(!cap.StoneIndustryAffordable(oxPlan, &hud), "initial ox tether allowed below 5 wood");
        cap.counts[4] = 2; // >= 2 * quarries -> expansion branch
        RequireStone(!cap.StoneIndustryAffordable(oxPlan, &hud), "expansion ox tether allowed below 5 wood");
        hud.resources[2] = 5;
        RequireStone(cap.StoneIndustryAffordable(oxPlan, &hud), "expansion ox tether blocked at 5 wood");

        // Threat cap still blocks stone industry.
        cap.frontierThreat = 6;
        RequireStone(!cap.StoneIndustryAffordable(quarryPlan, &hud) && !cap.StoneIndustryAffordable(oxPlan, &hud),
            "stone industry allowed under high frontier threat");

        // Oren's Copper timber protection window stays enforced for quarry (20w) and ox tether (5w).
        RequireStone(!CopperTimberBuildAllowed("The Copper Rider", 20, 20, 0, true, false, true, 59, false) &&
            CopperTimberBuildAllowed("The Copper Rider", 20, 20, 0, true, false, true, 60, false) &&
            !CopperTimberBuildAllowed("The Copper Rider", 4, 5, 0, true, false, true, 44, false) &&
            CopperTimberBuildAllowed("The Copper Rider", 4, 5, 0, true, false, true, 45, false) &&
            !CopperTimberBuildAllowed("The Copper Rider", 20, 20, 0, true, false, true, 69, true) &&
            CopperTimberBuildAllowed("The Copper Rider", 20, 20, 0, true, false, true, 70, true),
            "Copper opening timber protection must preserve 40w floor (and 10w missing-post margin) across quarry and tether builds");

        // First-barracks 15-stone reserve stays untouched.
        RequireStone(CastleServicePolicy.StoneReserve(false) == 15 && CastleServicePolicy.StoneReserve(true) == 0,
            "15-stone first-barracks reserve changed");
    }

    private static void CheckStoneHaulSettlementReadback()
    {
        var quarryReq = new SettlementRequest {
            StoneHaul = true, RawStatus = -1, X = 724, Y = 465, Expires = 982, GoldCost = 0,
            Name = "quarry", Existing = new HashSet<uint> { 100 }
        };
        RequireStone(quarryReq.AcceptsRawFailure, "quarry settlement request must await readback after raw -1");
        RequireStone(quarryReq.Matches(new Building { Type = 20, X = 721, Y = 462, Serial = 7332547 }, 20),
            "match paid Crater Lake quarry origin (721,462) for cursor (724,465)");
        RequireStone(!quarryReq.Matches(new Building { Type = 20, X = 721, Y = 462, Serial = 100 }, 20),
            "ignore previously existing quarry serial");
        RequireStone(!quarryReq.Matches(new Building { Type = 20, X = 722, Y = 463, Serial = 7332548 }, 20),
            "reject wrong-offset quarry origin");

        var oxReq = new SettlementRequest {
            StoneHaul = true, RawStatus = -1, X = 716, Y = 461, Expires = 1082, GoldCost = 0,
            Name = "ox", Existing = new HashSet<uint> { 200 }
        };
        RequireStone(oxReq.AcceptsRawFailure, "ox tether settlement request must await readback after raw -1");
        RequireStone(oxReq.Matches(new Building { Type = 4, X = 715, Y = 460, Serial = 7332616 }, 4),
            "match paid Crater Lake ox tether origin (715,460) for cursor (716,461)");
        RequireStone(!oxReq.Matches(new Building { Type = 4, X = 715, Y = 460, Serial = 200 }, 4),
            "ignore previously existing ox tether serial");
        RequireStone(!oxReq.Matches(new Building { Type = 4, X = 716, Y = 461, Serial = 7332617 }, 4),
            "reject wrong-offset ox tether origin");

        // Zero-gold quarry/tether requests must not inflate PendingGoldDebits.
        var cap = CreateStoneTestCaptain("The Copper Rider");
        cap.settlementRequests[20] = quarryReq;
        cap.settlementRequests[4] = oxReq;
        RequireStone(cap.PendingGoldDebits(950) == 0, "stone-haul requests should not add pending gold debits");
    }

    private static Captain CreateStoneTestCaptain(string lord)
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
        return cap;
    }
}
