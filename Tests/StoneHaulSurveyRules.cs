using System;
using System.Collections.Generic;
using Crusader.Game;
using E = EngineInterface;

internal static class StoneHaulSurveyRules
{
    private static void Require(bool result, string reason)
    {
        if (!result) throw new Exception(reason);
    }

    internal static void Run(int x, int y)
    {
        var plain = new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = 130, default_height_layer = 130
        };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var reserved = new HashSet<int>();
        var openGates = new List<Building>();
        Func<int, int, int> key = (px, py) => px * GameWorld.NativeWidth + py;
        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo value;
            return tiles.TryGetValue(key(px, py), out value) ? value : plain;
        };
        var store = new Building { Id = 9, Type = 10, Owner = 1, X = x - 14, Y = y };
        var stores = new[] { store };
        Func<StoneHaulSurvey> survey = () => new StoneHaulSurvey(read,
            (px, py) => reserved.Contains(key(px, py)), stores, openGates);
        var stock = plain;
        stock.structure_layer = store.Id;
        tiles[key(store.X, store.Y)] = stock;

        var stone = plain;
        stone.town_stone_value = 25;
        stone.logic_layer = 0x20000;
        var sandWithHint = plain;
        sandWithHint.town_stone_value = 18;
        sandWithHint.logic_layer = 0x8000;
        // Coarse 5x5 town_stone_value fringe without stone rock at cursor or footprint (Crater Lake (720,460)/(720,461)).
        tiles[key(x, y)] = sandWithHint;
        Require(!survey().Quarry(x, y), "coarse town_stone_value fringe without stone rock passed quarry survey");

        // Paint a 35/36 stone outcrop (Crater Lake paid (724,465) had 35/36 stone rock and 1 open corner).
        for (int px = x - 3; px <= x + 2; px++)
            for (int py = y - 3; py <= y + 2; py++)
                tiles[key(px, py)] = stone;
        tiles[key(x + 2, y - 3)] = sandWithHint;
        Require(survey().Quarry(x, y), "linked 35/36 stone quarry with an owned receiver was rejected");

        // Exactly 17/36 stone tiles (< half) must fail even when cursor sits on stone rock (Crater Lake (722,461)).
        int kept = 0;
        for (int px = x - 3; px <= x + 2; px++)
            for (int py = y - 3; py <= y + 2; py++) {
                if (px == x && py == y) { tiles[key(px, py)] = stone; kept++; continue; }
                tiles[key(px, py)] = sandWithHint;
            }
        for (int px = x - 3; px <= x + 2 && kept < 17; px++)
            for (int py = y - 3; py <= y + 2 && kept < 17; py++) {
                if (px == x && py == y) continue;
                tiles[key(px, py)] = stone;
                kept++;
            }
        Require(!survey().Quarry(x, y), "17/36 sparse stone footprint passed quarry survey");
        // Adding the 18th stone tile reaches the 50% threshold.
        tiles[key(x + 2, y + 1)] = stone;
        Require(survey().Quarry(x, y), "18/36 stone footprint was rejected");

        // Restore full 36/36 stone footprint for remaining checks.
        for (int px = x - 3; px <= x + 2; px++)
            for (int py = y - 3; py <= y + 2; py++)
                tiles[key(px, py)] = stone;

        // Unbuildable ground flags (sea, farm plot, cliff, moat, river, ford, marsh) must fail in QuarryAreaFootprint,
        // while slope bit 0x0008 is accepted on quarry rock within QuarryMaxHeightDelta = 32.
        int corner = key(x + 2, y + 2);
        foreach (int badFlag in new[] { 0x0001, 0x0004, 0x0080, 0x4000, 0x100000, 0x200000, 0x20000000, 0x40000000 }) {
            var badTile = stone;
            badTile.logic_layer |= badFlag;
            tiles[corner] = badTile;
            Require(!survey().Quarry(x, y), "unbuildable terrain flag 0x" + badFlag.ToString("X") + " passed footprint survey");
        }
        var slopedStone = stone;
        slopedStone.logic_layer |= StoneHaulSurvey.SlopeFlag;
        tiles[corner] = slopedStone;
        Require(survey().Quarry(x, y), "sloped stone flag 0x0008 within QuarryMaxHeightDelta was rejected in quarry footprint");
        tiles[corner] = stone;

        var blocked = stone;
        blocked.path_linkage_layer = 0;
        tiles[corner] = blocked;
        Require(!survey().Quarry(x, y), "stone center hid an unlinked footprint corner");
        blocked = stone;
        blocked.height_layer = blocked.default_height_layer = 8;
        tiles[corner] = blocked;
        Require(!survey().Quarry(x, y), "mixed ground heights passed a footprint survey");
        tiles[corner] = stone;
        reserved.Add(corner);
        Require(!survey().Quarry(x, y), "the quarry encroached on a reserved approach off center");
        reserved.Clear();
        tiles[key(x, y)] = plain;
        int offStoneTiles, offSpread;
        bool offCursorOnStone;
        Require(survey().QuarryFootprint(x, y, out offStoneTiles, out offSpread, out offCursorOnStone) &&
            offStoneTiles == 35 && !offCursorOnStone && survey().Quarry(x, y),
            "quarry rejected valid 35/36 stone box when cursor tile had town_stone_value == 0");
        tiles[key(x, y)] = stone;

        // Cliff-edge false exit: footprint links severed to all perimeter tiles must reject even when perimeter is walkable.
        for (int px = x - 3; px <= x + 2; px++) {
            var topEdge = tiles[key(px, y - 3)]; topEdge.path_linkage_layer = 255 & ~1; tiles[key(px, y - 3)] = topEdge;
            var botEdge = tiles[key(px, y + 2)]; botEdge.path_linkage_layer = 255 & ~16; tiles[key(px, y + 2)] = botEdge;
        }
        for (int py = y - 3; py <= y + 2; py++) {
            var leftEdge = tiles[key(x - 3, py)]; leftEdge.path_linkage_layer &= ~64; tiles[key(x - 3, py)] = leftEdge;
            var rightEdge = tiles[key(x + 2, py)]; rightEdge.path_linkage_layer &= ~4; tiles[key(x + 2, py)] = rightEdge;
        }
        Require(!survey().Quarry(x, y), "isolated plateau quarry with no reciprocal perimeter exit links was accepted");
        for (int px = x - 3; px <= x + 2; px++)
            for (int py = y - 3; py <= y + 2; py++)
                tiles[key(px, py)] = stone;

        // Cliff-height false arrival: stockpile 122 height units below walkable ground must not count as reachable.
        var cliffStock = stock;
        cliffStock.height_layer = cliffStock.default_height_layer = 8;
        tiles[key(store.X, store.Y)] = cliffStock;
        Require(!survey().Quarry(x, y), "stockpile separated by sheer cliff height drop was accepted");
        tiles[key(store.X, store.Y)] = stock;

        // Ford tiles remain walkable along a route even though they cannot host a building footprint.
        var ford = plain;
        ford.logic_layer = 0x200000;
        for (int py = y - 80; py <= y + 80; py++) tiles[key(x - 7, py)] = ford;
        Require(survey().Quarry(x, y), "walkable river ford along haul route was rejected");
        for (int py = y - 80; py <= y + 80; py++) tiles.Remove(key(x - 7, py));

        // Isolate a route across one raised gate and close all bypasses beyond WideRouteMargin.
        var wall = plain;
        wall.height_layer = 170;
        wall.wall_gfx_layer = 1;
        for (int py = y - 80; py <= y + 80; py++) tiles[key(x - 7, py)] = wall;
        var eastGate = new Building { Id = 200, Type = 46, Owner = 1, X = x - 7, Y = y };
        var gate = wall;
        gate.structure_layer = eastGate.Id;
        gate.path_linkage_layer = 4 | 64;
        tiles[key(x - 7, y)] = gate;
        Require(!survey().Quarry(x, y), "closed gate was accepted as a haul route");
        openGates.Add(eastGate);
        Require(survey().Quarry(x, y), "raised open gate with reciprocal links rejected");
        gate.path_linkage_layer = 4;
        tiles[key(x - 7, y)] = gate;
        Require(!survey().Quarry(x, y), "one-way gate linkage was accepted");

        // Alternate open gate beyond RouteMargin (Crater Lake north gate 38 tiles north of stockpile).
        var northGate = new Building { Id = 201, Type = 46, Owner = 1, X = x - 7, Y = y - 38 };
        var northTile = wall;
        northTile.structure_layer = northGate.Id;
        northTile.path_linkage_layer = 4 | 64;
        tiles[key(northGate.X, northGate.Y)] = northTile;
        openGates.Clear();
        Require(!survey().Quarry(x, y), "closed distant north gate was accepted");
        openGates.Add(northGate);
        Require(survey().Quarry(x, y), "open alternate gate 38 tiles north of stockpile was clipped by route margin");
        tiles[key(northGate.X, northGate.Y)] = wall;
        openGates.Clear();

        gate.path_linkage_layer = 4 | 64;
        tiles[key(x - 7, y)] = gate;
        openGates.Add(eastGate);
        var quarry = new Building { Id = 206, Type = 20, Owner = 1, X = x - 3, Y = y - 3 };
        var yard = plain;
        yard.structure_layer = quarry.Id;
        for (int px = x - 3; px <= x + 2; px++)
            for (int py = y - 3; py <= y + 2; py++)
                tiles[key(px, py)] = yard;
        Require(survey().Tether(x - 5, y + 3, quarry), "tether could not connect its quarry and stockpile");
        reserved.Add(key(x - 6, y + 2));
        Require(!survey().Tether(x - 5, y + 3, quarry), "tether ignored a reservation in its native 2x2");
        reserved.Clear();
        openGates.Clear();
        Require(!survey().Tether(x - 5, y + 3, quarry), "tether accepted a quarry but no receiver route");
        Require(!survey().Tether(x - 9, y + 3, quarry), "tether accepted a receiver but no quarry route");

        // Quarry/Tether flat footprint stays unaffected by Iron Mine's height-200 cap (height 201 remains allowed if flat).
        var highPlain = plain; highPlain.height_layer = highPlain.default_height_layer = 201;
        var highStone = stone; highStone.height_layer = highStone.default_height_layer = 201;
        var highStock = stock; highStock.height_layer = highStock.default_height_layer = 201;
        var highTiles = new Dictionary<int, E.LogicDebugInfo>();
        highTiles[key(store.X, store.Y)] = highStock;
        for (int px = x - 3; px <= x + 2; px++)
            for (int py = y - 3; py <= y + 2; py++)
                highTiles[key(px, py)] = highStone;
        var highSurvey = new StoneHaulSurvey((px, py) => {
            E.LogicDebugInfo v;
            return highTiles.TryGetValue(key(px, py), out v) ? v : highPlain;
        }, (px, py) => false, stores, new Building[0]);
        Require(highSurvey.Quarry(x, y), "quarry flat footprint should remain unaffected by Iron Mine elevation cap");

        RunIronMineRules(x, y);

        Console.WriteLine("PASS: quarry, tether and iron mine footprints, mineral coverage, reservations, cliff/terrain/height checks, quarry/ox corridors, actual endpoints and open gate detours");
    }

    private static void RunIronMineRules(int x, int y)
    {
        var plain = new E.LogicDebugInfo {
            path_connection_layer = 1, path_linkage_layer = 255,
            height_layer = 130, default_height_layer = 130, logic_layer = 0x8000
        };
        var tiles = new Dictionary<int, E.LogicDebugInfo>();
        var reserved = new HashSet<int>();
        var openGates = new List<Building>();
        var quarries = new List<Building>();
        var tethers = new List<Building>();
        Func<int, int, int> key = (px, py) => px * GameWorld.NativeWidth + py;
        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo value;
            return tiles.TryGetValue(key(px, py), out value) ? value : plain;
        };
        var store = new Building { Id = 9, Type = 10, Owner = 1, X = x - 16, Y = y };
        var stores = new[] { store };
        Func<StoneHaulSurvey> survey = () => new StoneHaulSurvey(read,
            (px, py) => reserved.Contains(key(px, py)), stores, openGates, quarries, tethers);
        var stock = plain;
        stock.structure_layer = store.Id;
        tiles[key(store.X, store.Y)] = stock;

        var iron = plain;
        iron.town_iron = 16;
        iron.logic_layer = StoneHaulSurvey.IronFlag;
        var sandWithHint = plain;
        sandWithHint.town_iron = 6;
        sandWithHint.logic_layer = 0x8000;

        // Coarse 5x5 town_iron fringe with zero 0x80000 tiles must fail.
        tiles[key(x, y)] = sandWithHint;
        Require(!survey().IronMine(x, y), "coarse town_iron fringe without 0x80000 iron ore passed iron mine survey");

        // 3/16 iron ore tiles (< native minimum 4) must fail even with cursor on ore.
        for (int px = x - 2; px <= x + 1; px++)
            for (int py = y - 2; py <= y + 1; py++)
                tiles[key(px, py)] = sandWithHint;
        tiles[key(x - 2, y - 2)] = iron;
        tiles[key(x - 2, y - 1)] = iron;
        tiles[key(x, y)] = iron;
        Require(!survey().IronMine(x, y), "3/16 sparse iron footprint passed iron mine survey");

        // Adding a 4th iron tile meets native threshold EVEN when cursor lies across an aligned 5x5 block boundary
        // with town_iron == 0 on the cursor and surrounding clear sand (exact native CrusaderDE.dll rule).
        for (int px = x - 2; px <= x + 1; px++)
            for (int py = y - 2; py <= y + 1; py++)
                tiles[key(px, py)] = plain; // town_iron == 0 on empty neighbor block
        tiles[key(x - 2, y - 2)] = iron;
        tiles[key(x - 2, y - 1)] = iron;
        tiles[key(x - 1, y - 2)] = iron;
        Require(!survey().IronMine(x, y), "zero-hint boundary cursor with only 3/16 ore tiles passed iron mine survey");
        tiles[key(x - 1, y - 1)] = iron;
        int ironTiles, spread;
        bool cursorOnIron;
        Require(survey().IronMineFootprint(x, y, out ironTiles, out spread, out cursorOnIron) &&
            ironTiles == 4 && spread == 0 && !cursorOnIron && survey().IronMine(x, y),
            "4/16 aligned 5x5 boundary iron footprint with zero-hint cursor was rejected");

        // Paint full 16/16 iron vein [x-2..x+1, y-2..y+1].
        for (int px = x - 2; px <= x + 1; px++)
            for (int py = y - 2; py <= y + 1; py++)
                tiles[key(px, py)] = iron;
        Require(survey().IronMineFootprint(x, y, out ironTiles, out spread, out cursorOnIron) &&
            ironTiles == 16 && spread == 0 && cursorOnIron && survey().IronMine(x, y),
            "full 16/16 iron vein was rejected");

        // Unbuildable logic flags must fail inside the 4x4 footprint.
        int corner = key(x + 1, y + 1);
        foreach (int badFlag in new[] { 0x0004, 0x0008, 0x0010, 0x0020, 0x0080, 0x0400, 0x200000, 0x10000000, 0x20000000 }) {
            var badTile = iron;
            badTile.logic_layer |= badFlag;
            tiles[corner] = badTile;
            Require(!survey().IronMine(x, y), "unbuildable terrain flag 0x" + badFlag.ToString("X") + " passed iron mine survey");
        }
        // Live tree (0x1000) and live shrub (0x2000) with organism_layer > 0 fail; clear 0xA000 with organism_layer == 0 passes.
        var liveTree = iron; liveTree.logic_layer |= 0x1000; liveTree.organism_layer = 55;
        tiles[corner] = liveTree;
        Require(!survey().IronMine(x, y), "live tree passed iron mine survey");
        var liveShrub = iron; liveShrub.logic_layer |= 0x2000; liveShrub.organism_layer = 56;
        tiles[corner] = liveShrub;
        Require(!survey().IronMine(x, y), "live shrub (0x2000) passed iron mine survey");
        var clearDeco = iron; clearDeco.logic_layer |= 0x2000; clearDeco.organism_layer = 0;
        tiles[corner] = clearDeco;
        Require(survey().IronMine(x, y), "clear tile with 0x2000 and organism_layer == 0 was rejected");
        tiles[corner] = iron;

        // Native height rules: delta <= 12 allowed (spread reported), delta > 12 rejected, height > 200 rejected.
        var gentleSlope = iron; gentleSlope.height_layer = gentleSlope.default_height_layer = 142;
        tiles[corner] = gentleSlope;
        Require(survey().IronMineFootprint(x, y, out ironTiles, out spread, out cursorOnIron) && spread == 12 && survey().IronMine(x, y),
            "iron mine rejected gentle height delta 12 within native Table 0x2E5360[5] limit");
        var steepSlope = iron; steepSlope.height_layer = steepSlope.default_height_layer = 143;
        tiles[corner] = steepSlope;
        Require(!survey().IronMine(x, y), "iron mine accepted height delta 13 above native limit 12");
        var tooHigh = iron; tooHigh.height_layer = tooHigh.default_height_layer = 201;
        for (int px = x - 2; px <= x + 1; px++)
            for (int py = y - 2; py <= y + 1; py++)
                tiles[key(px, py)] = tooHigh;
        Require(!survey().IronMine(x, y), "iron mine accepted elevation 201 above native max 200");
        for (int px = x - 2; px <= x + 1; px++)
            for (int py = y - 2; py <= y + 1; py++)
                tiles[key(px, py)] = iron;

        // Occupancy, unlinked tile, and off-center reservations inside [x-2..x+1, y-2..y+1] must reject.
        var occupied = iron; occupied.occupancy_layer = 1;
        tiles[corner] = occupied;
        Require(!survey().IronMine(x, y), "occupied tile passed iron mine survey");
        var unlinked = iron; unlinked.path_linkage_layer = 0;
        tiles[corner] = unlinked;
        Require(!survey().IronMine(x, y), "unlinked tile passed iron mine survey");
        tiles[corner] = iron;
        reserved.Add(key(x - 2, y - 2));
        Require(!survey().IronMine(x, y), "iron mine encroached on reserved corner (-2,-2)");
        reserved.Clear();
        reserved.Add(key(x + 2, y));
        Require(survey().IronMine(x, y), "reservation outside 4x4 footprint blocked iron mine");
        reserved.Clear();

        // Severed reciprocal exit links around the 4x4 footprint must reject.
        for (int px = x - 2; px <= x + 1; px++) {
            var topEdge = tiles[key(px, y - 2)]; topEdge.path_linkage_layer = 255 & ~1; tiles[key(px, y - 2)] = topEdge;
            var botEdge = tiles[key(px, y + 1)]; botEdge.path_linkage_layer = 255 & ~16; tiles[key(px, y + 1)] = botEdge;
        }
        for (int py = y - 2; py <= y + 1; py++) {
            var leftEdge = tiles[key(x - 2, py)]; leftEdge.path_linkage_layer &= ~64; tiles[key(x - 2, py)] = leftEdge;
            var rightEdge = tiles[key(x + 1, py)]; rightEdge.path_linkage_layer &= ~4; tiles[key(x + 1, py)] = rightEdge;
        }
        Require(!survey().IronMine(x, y), "isolated plateau iron mine with no reciprocal exit links was accepted");
        for (int px = x - 2; px <= x + 1; px++)
            for (int py = y - 2; py <= y + 1; py++)
                tiles[key(px, py)] = iron;

        // Open vs closed gate detour (including distant north gate 38 tiles north of stockpile).
        var wall = plain;
        wall.height_layer = 170;
        wall.wall_gfx_layer = 1;
        for (int py = y - 80; py <= y + 80; py++) tiles[key(x - 8, py)] = wall;
        var northGate = new Building { Id = 211, Type = 46, Owner = 1, X = x - 8, Y = y - 38 };
        var northTile = wall;
        northTile.structure_layer = northGate.Id;
        northTile.path_linkage_layer = 4 | 64;
        tiles[key(northGate.X, northGate.Y)] = northTile;
        Require(!survey().IronMine(x, y), "iron mine accepted closed gate route");
        openGates.Add(northGate);
        Require(survey().IronMine(x, y), "iron mine rejected open distant north gate detour");
        for (int py = y - 80; py <= y + 80; py++) tiles.Remove(key(x - 8, py));
        openGates.Clear();

        // Cliff-ramp detour beyond RouteMargin=16 (gap at y - 40, within WideRouteMargin=64).
        var barrier = new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = 130, default_height_layer = 130, logic_layer = 0x80
        };
        for (int py = y - 80; py <= y + 80; py++) {
            if (py >= y - 42 && py <= y - 39) continue;
            tiles[key(x - 8, py)] = barrier;
        }
        Require(survey().IronMine(x, y), "iron mine rejected cliff-ramp detour requiring margin=40 within wide fallback");
        for (int py = y - 80; py <= y + 80; py++) tiles.Remove(key(x - 8, py));

        // Quarry/ox corridor preservation: a 4-tile-wide canyon between a built quarry (east) and stockpile (west).
        var cliff = new E.LogicDebugInfo {
            path_connection_layer = 0, path_linkage_layer = 0,
            height_layer = 130, default_height_layer = 130, logic_layer = 0x80
        };
        var quarry = new Building { Id = 220, Type = 20, Owner = 1, X = x + 6, Y = y - 2 };
        quarries.Add(quarry);
        var qTile = plain;
        qTile.structure_layer = quarry.Id;
        qTile.path_connection_layer = 0;
        qTile.path_linkage_layer = 0;
        for (int px = quarry.X; px < quarry.X + 6; px++)
            for (int py = quarry.Y; py < quarry.Y + 6; py++)
                tiles[key(px, py)] = qTile;
        // Build vertical cliff barriers north (y-3) and south (y+2) forming a 4-tile pass [y-2..y+1] across the iron vein,
        // sealing around the quarry's east side so the ONLY quarry-to-stockpile corridor passes through [x-2..x+1, y-2..y+1].
        for (int px = x - 4; px <= quarry.X + 6; px++) {
            tiles[key(px, y - 3)] = cliff;
            tiles[key(px, y + 2)] = cliff;
        }
        for (int py = y - 3; py <= y + 6; py++) {
            tiles[key(quarry.X + 6, py)] = cliff;
            tiles[key(quarry.X - 1, py)] = py >= y - 2 && py <= y + 1 ? plain : cliff;
        }
        for (int px = quarry.X - 1; px <= quarry.X + 6; px++)
            tiles[key(px, quarry.Y + 6)] = cliff;
        Require(!survey().IronMine(x, y), "iron mine plugged the sole quarry-to-stockpile haul corridor");

        // Opening a 1-tile bypass at y+2 restores the quarry corridor while keeping the iron mine valid.
        for (int px = x - 4; px <= quarry.X + 5; px++) tiles[key(px, y + 2)] = plain;
        Require(survey().IronMine(x, y), "iron mine rejected valid site once quarry corridor bypass was open");
    }
}
