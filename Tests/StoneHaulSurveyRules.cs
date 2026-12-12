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

        // Unbuildable ground flags (existing farm plot, slope, ford, marsh) must fail in Footprint.
        int corner = key(x + 2, y + 2);
        foreach (int badFlag in new[] { 0x0004, 0x0008, 0x200000, 0x20000000 }) {
            var badTile = stone;
            badTile.logic_layer |= badFlag;
            tiles[corner] = badTile;
            Require(!survey().Quarry(x, y), "unbuildable terrain flag 0x" + badFlag.ToString("X") + " passed footprint survey");
        }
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
        Require(!survey().Quarry(x, y), "quarry accepted a cursor off stone");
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
        for (int py = y - 24; py <= y + 27; py++) tiles[key(x - 7, py)] = ford;
        Require(survey().Quarry(x, y), "walkable river ford along haul route was rejected");
        for (int py = y - 24; py <= y + 27; py++) tiles.Remove(key(x - 7, py));

        // Isolate a route across one raised gate and close all bypasses.
        var wall = plain;
        wall.height_layer = 170;
        wall.wall_gfx_layer = 1;
        for (int py = y - 24; py <= y + 27; py++) tiles[key(x - 7, py)] = wall;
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
        for (int py = y - 50; py <= y + 27; py++) tiles[key(x - 7, py)] = wall;
        tiles[key(x - 7, y)] = gate; // east gate still blocked (one-way)
        var northGate = new Building { Id = 201, Type = 46, Owner = 1, X = x - 7, Y = y - 38 };
        var northTile = wall;
        northTile.structure_layer = northGate.Id;
        northTile.path_linkage_layer = 4 | 64;
        tiles[key(northGate.X, northGate.Y)] = northTile;
        openGates.Clear();
        Require(!survey().Quarry(x, y), "closed distant north gate was accepted");
        openGates.Add(northGate);
        Require(survey().Quarry(x, y), "open alternate gate 38 tiles north of stockpile was clipped by route margin");
        for (int py = y - 50; py < y - 24; py++) tiles.Remove(key(x - 7, py));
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

        Console.WriteLine("PASS: quarry and tether footprints, stone rock coverage, reservations, cliff/terrain checks, actual endpoints and open gate detours");
    }
}
