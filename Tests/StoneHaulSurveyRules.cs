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
        var gateIds = new HashSet<int>();
        Func<int, int, int> key = (px, py) => px * GameWorld.NativeWidth + py;
        Func<int, int, E.LogicDebugInfo> read = (px, py) => {
            E.LogicDebugInfo value;
            return tiles.TryGetValue(key(px, py), out value) ? value : plain;
        };
        var store = new Building { Id = 9, Type = 10, Owner = 1, X = x - 14, Y = y };
        var stores = new[] { store };
        Func<StoneHaulSurvey> survey = () => new StoneHaulSurvey(read,
            (px, py) => reserved.Contains(key(px, py)), stores, gateIds);
        var stock = plain;
        stock.structure_layer = store.Id;
        tiles[key(store.X, store.Y)] = stock;

        var stone = plain;
        stone.town_stone_value = 25;
        tiles[key(x, y)] = stone;
        Require(survey().Quarry(x, y), "linked 6x6 quarry with an owned receiver was rejected");

        int corner = key(x + 2, y + 2);
        var blocked = plain;
        blocked.path_linkage_layer = 0;
        tiles[corner] = blocked;
        Require(!survey().Quarry(x, y), "stone center hid an unlinked footprint corner");
        blocked = plain;
        blocked.height_layer = blocked.default_height_layer = 8;
        tiles[corner] = blocked;
        Require(!survey().Quarry(x, y), "mixed ground heights passed a footprint survey");
        tiles.Remove(corner);
        reserved.Add(corner);
        Require(!survey().Quarry(x, y), "the quarry encroached on a reserved approach off center");
        reserved.Clear();
        tiles[key(x, y)] = plain;
        Require(!survey().Quarry(x, y), "quarry accepted a cursor off stone");
        tiles[key(x, y)] = stone;

        // Isolate a route across one raised gate and close all bypasses.
        var wall = plain;
        wall.height_layer = 170;
        wall.wall_gfx_layer = 1;
        for (int py = y - 24; py <= y + 27; py++) tiles[key(x - 7, py)] = wall;
        var gate = wall;
        gate.structure_layer = 200;
        gate.path_linkage_layer = 4 | 64;
        tiles[key(x - 7, y)] = gate;
        Require(!survey().Quarry(x, y), "closed gate was accepted as a haul route");
        gateIds.Add(200);
        Require(survey().Quarry(x, y), "raised open gate with reciprocal links rejected");
        gate.path_linkage_layer = 4;
        tiles[key(x - 7, y)] = gate;
        Require(!survey().Quarry(x, y), "one-way gate linkage was accepted");

        gate.path_linkage_layer = 4 | 64;
        tiles[key(x - 7, y)] = gate;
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
        gateIds.Clear();
        Require(!survey().Tether(x - 5, y + 3, quarry), "tether accepted a quarry but no receiver route");
        Require(!survey().Tether(x - 9, y + 3, quarry), "tether accepted a receiver but no quarry route");

        Console.WriteLine("PASS: quarry and tether footprints, reservations, actual endpoints and reciprocal gate links");
    }
}
