using System;
using System.Collections.Generic;
using System.Linq;
using E = EngineInterface;

namespace Crusader.Game
{
    // Survey only. The native mapper still decides placement and charges its normal cost.
    internal sealed class StoneHaulSurvey
    {
        private const int RouteMargin = 16;
        private const int WetOrPlannedMoat = 0x40000000 | 0x4000;
        private static readonly int[] StepX = { 1, -1, 0, 0 };
        private static readonly int[] StepY = { 0, 0, 1, -1 };
        private static readonly int[] Link = { 4, 64, 16, 1 };

        private readonly Func<int, int, E.LogicDebugInfo> read;
        private readonly Func<int, int, bool> reserved;
        private readonly IList<Building> stockpiles;
        private readonly HashSet<int> openGates;
        private readonly Dictionary<int, E.LogicDebugInfo> tiles = new Dictionary<int, E.LogicDebugInfo>();

        internal StoneHaulSurvey(Func<int, int, E.LogicDebugInfo> read, Func<int, int, bool> reserved,
            IList<Building> stockpiles, HashSet<int> openGates)
        {
            this.read = read;
            this.reserved = reserved;
            this.stockpiles = stockpiles;
            this.openGates = openGates;
        }

        internal bool Quarry(int x, int y)
        {
            return stockpiles.Count > 0 && Footprint(x - 3, y - 3, 6) && Tile(x, y).town_stone_value > 0 &&
                Route(x - 3, y - 3, 6, null);
        }

        internal bool Tether(int x, int y, Building quarry)
        {
            return stockpiles.Count > 0 && Footprint(x - 1, y - 1, 2) && Route(x - 1, y - 1, 2, quarry);
        }

        private static int Key(int x, int y) { return x * GameWorld.NativeWidth + y; }

        private E.LogicDebugInfo Tile(int x, int y)
        {
            int key = Key(x, y);
            E.LogicDebugInfo tile;
            if (!tiles.TryGetValue(key, out tile)) {
                tile = read(x, y);
                tiles.Add(key, tile);
            }
            return tile;
        }

        private static bool Ground(E.LogicDebugInfo tile)
        {
            return tile.structure_layer == 0 && tile.height_layer == tile.default_height_layer &&
                !TeamEnclosure.Wall(tile) && ((tile.logic_layer & 0x1000) == 0 || tile.organism_layer <= 0);
        }

        private static bool DryLinked(E.LogicDebugInfo tile)
        {
            return tile.path_connection_layer > 0 && tile.path_linkage_layer > 0 &&
                (tile.logic_layer & WetOrPlannedMoat) == 0;
        }

        private bool Footprint(int left, int top, int size)
        {
            if (!GameWorld.ContainsCoordinate(left, top) ||
                !GameWorld.ContainsCoordinate(left + size - 1, top + size - 1)) return false;
            int height = Tile(left, top).default_height_layer;
            for (int x = left; x < left + size; x++)
                for (int y = top; y < top + size; y++) {
                    var tile = Tile(x, y);
                    if (reserved(x, y) || !DryLinked(tile) || !Ground(tile) ||
                        tile.default_height_layer != height || tile.occupancy_layer != 0) return false;
                }
            return true;
        }

        private bool Route(int left, int top, int size, Building quarry)
        {
            int right = left + size - 1, bottom = top + size - 1;
            // Scan a belt around the estate, including room to reach a real gate.
            var targets = quarry == null ? stockpiles : stockpiles.Concat(new[] { quarry }).ToArray();
            int minX = Math.Max(0, Math.Min(left, targets.Min(b => b.X)) - RouteMargin);
            int minY = Math.Max(0, Math.Min(top, targets.Min(b => b.Y)) - RouteMargin);
            int maxX = Math.Min(GameWorld.NativeWidth - 1, Math.Max(right, targets.Max(b => b.X)) + RouteMargin + 6);
            int maxY = Math.Min(GameWorld.NativeWidth - 1, Math.Max(bottom, targets.Max(b => b.Y)) + RouteMargin + 6);
            var stockIds = new HashSet<int>(stockpiles.Select(b => b.Id));
            var visited = new HashSet<int>();
            var queue = new Queue<int>();

            for (int x = left - 1; x <= right + 1; x++)
                for (int y = top - 1; y <= bottom + 1; y++) {
                    if ((x < left || x > right) == (y < top || y > bottom) ||
                        !GameWorld.ContainsCoordinate(x, y) || !Walkable(Tile(x, y)) ||
                        !visited.Add(Key(x, y))) continue;
                    // The quarry and receiver need access from the same side
                    // of the proposed footprint, not from disconnected edges.
                    bool reachesStock = false, reachesQuarry = quarry == null;
                    queue.Enqueue(Key(x, y));
                    while (queue.Count > 0) {
                        int cell = queue.Dequeue();
                        int cx = cell / GameWorld.NativeWidth, cy = cell % GameWorld.NativeWidth;
                        int links = Tile(cx, cy).path_linkage_layer;
                        for (int step = 0; step < Link.Length; step++) {
                            int nx = cx + StepX[step], ny = cy + StepY[step];
                            if (nx < minX || nx > maxX || ny < minY || ny > maxY ||
                                nx >= left && nx <= right && ny >= top && ny <= bottom) continue;
                            var next = Tile(nx, ny);
                            // Arrival is on ground beside the observed footprint.
                            // The occupied store or quarry tile need not be walkable.
                            reachesStock |= stockIds.Contains(next.structure_layer);
                            reachesQuarry |= quarry != null && next.structure_layer == quarry.Id;
                            if (reachesStock && reachesQuarry) return true;
                            if ((links & Link[step]) != 0 && (next.path_linkage_layer & Link[step ^ 1]) != 0 &&
                                Walkable(next) && visited.Add(Key(nx, ny))) queue.Enqueue(Key(nx, ny));
                        }
                    }
                }
            return false;
        }

        private bool Walkable(E.LogicDebugInfo tile)
        {
            return DryLinked(tile) && (Ground(tile) || openGates.Contains(tile.structure_layer));
        }
    }
}
