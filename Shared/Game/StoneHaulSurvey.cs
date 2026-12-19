using System;
using System.Collections.Generic;
using System.Linq;
using E = EngineInterface;

namespace Crusader.Game
{
    // Survey only. The native mapper still decides placement and charges its normal cost.
    internal sealed class StoneHaulSurvey
    {
        internal const int QuarrySize = 6;
        internal const int QuarryArea = QuarrySize * QuarrySize;
        internal const int QuarryOriginOffset = 3;
        internal const int TetherSize = 2;
        internal const int TetherOriginOffset = 1;
        internal const int IronMineSize = 4;
        internal const int IronMineArea = IronMineSize * IronMineSize;
        internal const int IronMineOriginOffset = 2;
        internal const int StoneFlag = 0x20000;
        internal const int IronFlag = 0x80000;
        internal const int MinQuarryStoneTiles = 18;
        internal const int QuarryMaxHeightDelta = 32;
        internal const int MinIronMineTiles = 4;
        internal const int IronMineMaxHeight = 200;
        internal const int IronMineMaxHeightDelta = 12;

        private const int StockpileSize = 5;
        internal const int RouteMargin = 16;
        internal const int WideRouteMargin = 64;
        private const int WideRouteMaxVisited = 80000;
        private const int GateRouteRadius = 64;
        private const int GateRouteMargin = 8;
        private const int ArrivalMaxHeightDelta = 16;
        internal const int SlopeFlag = 0x0008;
        internal const int CliffFlag = 0x0080;
        private const int WetOrPlannedMoat = 0x40000000 | 0x4000;
        // Sea, farm plot, slope, cliff, planned moat, river, ford, marsh/shallow water, wet moat.
        // Fords stay walkable for haul routes via DryLinked, but cannot host quarry/tether/iron footprints.
        private const int UnbuildableLogic =
            0x0001 | 0x0004 | SlopeFlag | CliffFlag | 0x4000 | 0x100000 | 0x200000 | 0x20000000 | 0x40000000;
        // Quarries always reject sea, farm plot, planned/wet moat, river, ford, and marsh;
        // SlopeFlag (0x0008) is allowed within QuarryMaxHeightDelta = 32, and CliffFlag (0x0080)
        // is allowed ONLY on sloped stone rock tiles within QuarryMaxHeightDelta = 32 (never on non-rock or sheer cliffs).
        private const int QuarryHardUnbuildableLogic = UnbuildableLogic & ~(SlopeFlag | CliffFlag);
        // Additional native map-edge/occupied/blocked flags checked by Iron Mine footprint validation.
        private const int IronMineUnbuildableLogic =
            UnbuildableLogic | 0x0010 | 0x0020 | 0x0400 | 0x0F000000 | 0x10000000;
        private static readonly int[] StepX = { 1, -1, 0, 0 };
        private static readonly int[] StepY = { 0, 0, 1, -1 };
        private static readonly int[] Link = { 4, 64, 16, 1 };

        private readonly Func<int, int, E.LogicDebugInfo> read;
        private readonly Func<int, int, bool> reserved;
        private readonly IList<Building> stockpiles;
        private readonly IList<Building> openGates;
        private readonly IList<Building> quarries;
        private readonly IList<Building> tethers;
        private readonly HashSet<int> openGateIds;
        private readonly Dictionary<int, E.LogicDebugInfo> tiles = new Dictionary<int, E.LogicDebugInfo>();

        internal StoneHaulSurvey(Func<int, int, E.LogicDebugInfo> read, Func<int, int, bool> reserved,
            IList<Building> stockpiles, IList<Building> openGates,
            IList<Building> quarries = null, IList<Building> tethers = null)
        {
            this.read = read;
            this.reserved = reserved;
            this.stockpiles = stockpiles ?? new Building[0];
            this.openGates = openGates ?? new Building[0];
            this.quarries = quarries ?? new Building[0];
            this.tethers = tethers ?? new Building[0];
            openGateIds = new HashSet<int>(this.openGates.Select(b => b.Id));
        }

        internal bool QuarryFootprint(int x, int y, out int stoneTiles)
        {
            int heightSpread;
            bool cursorOnStone;
            return QuarryFootprint(x, y, out stoneTiles, out heightSpread, out cursorOnStone);
        }

        internal bool QuarryFootprint(int x, int y, out int stoneTiles, out int heightSpread)
        {
            bool cursorOnStone;
            return QuarryFootprint(x, y, out stoneTiles, out heightSpread, out cursorOnStone);
        }

        internal bool QuarryFootprint(int x, int y, out int stoneTiles, out int heightSpread, out bool cursorOnStone)
        {
            stoneTiles = 0;
            heightSpread = 0;
            cursorOnStone = false;
            if (stockpiles.Count == 0 || !GameWorld.ContainsCoordinate(x, y)) return false;
            int left = x - QuarryOriginOffset, top = y - QuarryOriginOffset;
            if (!GameWorld.ContainsCoordinate(left, top) ||
                !GameWorld.ContainsCoordinate(left + QuarrySize - 1, top + QuarrySize - 1)) return false;
            int count = 0;
            for (int px = left; px < left + QuarrySize; px++)
                for (int py = top; py < top + QuarrySize; py++)
                    if ((Tile(px, py).logic_layer & StoneFlag) != 0) count++;
            stoneTiles = count;
            cursorOnStone = (Tile(x, y).logic_layer & StoneFlag) != 0;
            if (count < MinQuarryStoneTiles) return false;
            return QuarryAreaFootprint(left, top, out heightSpread);
        }

        internal bool QuarryRoute(int x, int y)
        {
            return stockpiles.Count > 0 && Route(x - QuarryOriginOffset, y - QuarryOriginOffset, QuarrySize, null);
        }

        internal bool Quarry(int x, int y)
        {
            int stoneTiles;
            return QuarryFootprint(x, y, out stoneTiles) && QuarryRoute(x, y);
        }

        internal bool Tether(int x, int y, Building quarry)
        {
            return stockpiles.Count > 0 && quarry != null &&
                Footprint(x - TetherOriginOffset, y - TetherOriginOffset, TetherSize) &&
                Route(x - TetherOriginOffset, y - TetherOriginOffset, TetherSize, quarry);
        }

        internal bool IronMineFootprint(int x, int y, out int ironTiles)
        {
            int heightSpread;
            bool cursorOnIron;
            return IronMineFootprint(x, y, out ironTiles, out heightSpread, out cursorOnIron);
        }

        internal bool IronMineFootprint(int x, int y, out int ironTiles, out int heightSpread, out bool cursorOnIron)
        {
            ironTiles = 0;
            heightSpread = 0;
            cursorOnIron = false;
            if (stockpiles.Count == 0 || !GameWorld.ContainsCoordinate(x, y)) return false;
            int left = x - IronMineOriginOffset, top = y - IronMineOriginOffset;
            if (!IronFootprint(left, top, out heightSpread))
                return false;
            int count = 0;
            for (int px = left; px < left + IronMineSize; px++)
                for (int py = top; py < top + IronMineSize; py++)
                    if ((Tile(px, py).logic_layer & IronFlag) != 0) count++;
            ironTiles = count;
            cursorOnIron = (Tile(x, y).logic_layer & IronFlag) != 0;
            return count >= MinIronMineTiles;
        }

        internal bool IronMineRoute(int x, int y)
        {
            if (stockpiles.Count == 0 || !GameWorld.ContainsCoordinate(x, y)) return false;
            int left = x - IronMineOriginOffset, top = y - IronMineOriginOffset;
            return Route(left, top, IronMineSize, null) && PreservesQuarryOxCorridors(left, top, IronMineSize);
        }

        internal bool IronMine(int x, int y)
        {
            int ironTiles;
            return IronMineFootprint(x, y, out ironTiles) && IronMineRoute(x, y);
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

        private bool HasPerimeterWalkableExit(int x, int y, int left, int right, int top, int bottom, E.LogicDebugInfo edge)
        {
            for (int step = 0; step < Link.Length; step++) {
                int nx = x + StepX[step], ny = y + StepY[step];
                if (nx >= left && nx <= right && ny >= top && ny <= bottom) continue;
                if (!GameWorld.ContainsCoordinate(nx, ny)) continue;
                if ((edge.path_linkage_layer & Link[step]) == 0) continue;
                var outside = Tile(nx, ny);
                if ((outside.path_linkage_layer & Link[step ^ 1]) != 0 && Walkable(outside))
                    return true;
            }
            return false;
        }

        private bool QuarryAreaFootprint(int left, int top, out int heightSpread)
        {
            heightSpread = 0;
            if (!GameWorld.ContainsCoordinate(left, top) ||
                !GameWorld.ContainsCoordinate(left + QuarrySize - 1, top + QuarrySize - 1)) return false;
            int right = left + QuarrySize - 1, bottom = top + QuarrySize - 1;
            int minHeight = int.MaxValue, maxH = int.MinValue;
            bool hasCliffRock = false, hasUnlinkedRock = false, hasPerimeterWalkableExit = false;
            for (int x = left; x <= right; x++)
                for (int y = top; y <= bottom; y++) {
                    var tile = Tile(x, y);
                    if (reserved(x, y) || !Ground(tile) ||
                        (tile.logic_layer & QuarryHardUnbuildableLogic) != 0 || tile.occupancy_layer != 0) return false;
                    bool isRock = (tile.logic_layer & StoneFlag) != 0;
                    bool hasCliff = (tile.logic_layer & CliffFlag) != 0;
                    bool dryLinked = DryLinked(tile);
                    if (!isRock) {
                        if (hasCliff || !dryLinked) return false;
                    } else {
                        if (hasCliff) hasCliffRock = true;
                        if (!dryLinked) hasUnlinkedRock = true;
                    }
                    int h = tile.default_height_layer;
                    if (h < minHeight) minHeight = h;
                    if (h > maxH) maxH = h;
                    if (maxH - minHeight > QuarryMaxHeightDelta) return false;
                    if (!hasPerimeterWalkableExit && dryLinked &&
                        (x == left || x == right || y == top || y == bottom) &&
                        HasPerimeterWalkableExit(x, y, left, right, top, bottom, tile)) {
                        hasPerimeterWalkableExit = true;
                    }
                }
            heightSpread = maxH - minHeight;
            if (!hasPerimeterWalkableExit) return false;
            // Allow 0x0080 and !DryLinked rock tiles ONLY on genuinely sloped stone outcrops
            // within QuarryMaxHeightDelta = 32 (not flat cliff markers or unlinked flat corners).
            if ((hasCliffRock || hasUnlinkedRock) && heightSpread == 0) return false;
            return true;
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
                        (tile.logic_layer & UnbuildableLogic) != 0 ||
                        tile.default_height_layer != height || tile.occupancy_layer != 0) return false;
                }
            return true;
        }

        private bool IronFootprint(int left, int top, out int heightSpread)
        {
            heightSpread = 0;
            if (!GameWorld.ContainsCoordinate(left, top) ||
                !GameWorld.ContainsCoordinate(left + IronMineSize - 1, top + IronMineSize - 1)) return false;
            int minHeight = int.MaxValue, maxH = int.MinValue;
            for (int x = left; x < left + IronMineSize; x++)
                for (int y = top; y < top + IronMineSize; y++) {
                    var tile = Tile(x, y);
                    if (reserved(x, y) || !DryLinked(tile) || !Ground(tile) ||
                        ((tile.logic_layer & 0x2000) != 0 && tile.organism_layer > 0) ||
                        (tile.logic_layer & IronMineUnbuildableLogic) != 0 ||
                        tile.height_layer > IronMineMaxHeight || tile.occupancy_layer != 0) return false;
                    int h = tile.default_height_layer;
                    if (h < minHeight) minHeight = h;
                    if (h > maxH) maxH = h;
                    if (maxH - minHeight > IronMineMaxHeightDelta) return false;
                }
            heightSpread = maxH - minHeight;
            return true;
        }

        private bool Route(int left, int top, int size, Building quarry)
        {
            return Route(left, top, size, quarry, false, 0, 0, 0);
        }

        private bool Route(int left, int top, int size, Building quarry, bool existingStructure,
            int blockLeft, int blockTop, int blockSize)
        {
            bool clipped;
            if (RouteWithMargin(left, top, size, quarry, existingStructure, blockLeft, blockTop, blockSize,
                RouteMargin, 0, out clipped))
                return true;
            if (!clipped)
                return false;
            bool wideClipped;
            return RouteWithMargin(left, top, size, quarry, existingStructure, blockLeft, blockTop, blockSize,
                WideRouteMargin, WideRouteMaxVisited, out wideClipped);
        }

        private bool RouteWithMargin(int left, int top, int size, Building quarry, bool existingStructure,
            int blockLeft, int blockTop, int blockSize, int margin, int maxVisited, out bool clipped)
        {
            clipped = false;
            int right = left + size - 1, bottom = top + size - 1;
            if (!GameWorld.ContainsCoordinate(left, top) || !GameWorld.ContainsCoordinate(right, bottom))
                return false;
            int blockRight = blockLeft + blockSize - 1, blockBottom = blockTop + blockSize - 1;
            // Scan a belt around the estate, including room to detour through nearby open gates.
            var targets = quarry == null ? stockpiles : stockpiles.Concat(new[] { quarry }).ToArray();
            int minX = Math.Min(left, targets.Min(b => b.X)) - margin;
            int minY = Math.Min(top, targets.Min(b => b.Y)) - margin;
            int maxX = Math.Max(right, targets.Max(b => b.X)) + margin + 6;
            int maxY = Math.Max(bottom, targets.Max(b => b.Y)) + margin + 6;
            if (blockSize > 0) {
                minX = Math.Min(minX, blockLeft - margin);
                minY = Math.Min(minY, blockTop - margin);
                maxX = Math.Max(maxX, blockRight + margin);
                maxY = Math.Max(maxY, blockBottom + margin);
            }
            foreach (var gate in openGates) {
                if (!stockpiles.Any(s => Math.Max(Math.Abs(gate.X - s.X), Math.Abs(gate.Y - s.Y)) <= GateRouteRadius) &&
                    Math.Max(Math.Abs(gate.X - left), Math.Abs(gate.Y - top)) > GateRouteRadius)
                    continue;
                minX = Math.Min(minX, gate.X - GateRouteMargin);
                minY = Math.Min(minY, gate.Y - GateRouteMargin);
                maxX = Math.Max(maxX, gate.X + GateRouteMargin + 4);
                maxY = Math.Max(maxY, gate.Y + GateRouteMargin + 4);
            }
            minX = Math.Max(0, minX);
            minY = Math.Max(0, minY);
            maxX = Math.Min(GameWorld.NativeWidth - 1, maxX);
            maxY = Math.Min(GameWorld.NativeWidth - 1, maxY);
            var stockIds = new HashSet<int>(stockpiles.Select(b => b.Id));
            var visited = new HashSet<int>();
            var queue = new Queue<int>();

            for (int x = left - 1; x <= right + 1; x++)
                for (int y = top - 1; y <= bottom + 1; y++) {
                    if (maxVisited > 0 && visited.Count >= maxVisited) return false;
                    if ((x < left || x > right) == (y < top || y > bottom) ||
                        !GameWorld.ContainsCoordinate(x, y)) continue;
                    if (blockSize > 0 && x >= blockLeft && x <= blockRight && y >= blockTop && y <= blockBottom)
                        continue;
                    int fx = x < left ? left : x > right ? right : x;
                    int fy = y < top ? top : y > bottom ? bottom : y;
                    int exitStep = x > right ? 0 : x < left ? 1 : y > bottom ? 2 : 3;
                    var edge = Tile(fx, fy);
                    var start = Tile(x, y);
                    if (existingStructure) {
                        if (Math.Abs(edge.default_height_layer - start.default_height_layer) > ArrivalMaxHeightDelta)
                            continue;
                    } else if ((edge.path_linkage_layer & Link[exitStep]) == 0 ||
                        (start.path_linkage_layer & Link[exitStep ^ 1]) == 0) {
                        continue;
                    }
                    if (!Walkable(start) || !visited.Add(Key(x, y))) continue;
                    // The quarry and receiver need access from the same side
                    // of the proposed footprint, not from disconnected edges.
                    bool reachesStock = false, reachesQuarry = quarry == null;
                    queue.Enqueue(Key(x, y));
                    while (queue.Count > 0) {
                        int cell = queue.Dequeue();
                        int cx = cell / GameWorld.NativeWidth, cy = cell % GameWorld.NativeWidth;
                        var current = Tile(cx, cy);
                        int links = current.path_linkage_layer;
                        for (int step = 0; step < Link.Length; step++) {
                            int nx = cx + StepX[step], ny = cy + StepY[step];
                            if (nx < minX || nx > maxX || ny < minY || ny > maxY) {
                                if (GameWorld.ContainsCoordinate(nx, ny) && (links & Link[step]) != 0)
                                    clipped = true;
                                continue;
                            }
                            if (nx >= left && nx <= right && ny >= top && ny <= bottom ||
                                blockSize > 0 && nx >= blockLeft && nx <= blockRight && ny >= blockTop && ny <= blockBottom)
                                continue;
                            var next = Tile(nx, ny);
                            // Arrival is on ground beside the observed footprint at a compatible elevation.
                            // The occupied store or quarry tile clears its own links once built.
                            if (Math.Abs(current.default_height_layer - next.default_height_layer) <= ArrivalMaxHeightDelta) {
                                reachesStock |= stockIds.Contains(next.structure_layer);
                                reachesQuarry |= quarry != null && next.structure_layer == quarry.Id;
                                if (reachesStock && reachesQuarry) return true;
                            }
                            if ((maxVisited <= 0 || visited.Count < maxVisited) &&
                                (links & Link[step]) != 0 && (next.path_linkage_layer & Link[step ^ 1]) != 0 &&
                                Walkable(next) && visited.Add(Key(nx, ny))) queue.Enqueue(Key(nx, ny));
                        }
                    }
                }
            return false;
        }

        private static bool BoxTouches(int aLeft, int aTop, int aSize, int bLeft, int bTop, int bSize)
        {
            return aLeft <= bLeft + bSize && aLeft + aSize >= bLeft &&
                aTop <= bTop + bSize && aTop + aSize >= bTop;
        }

        private bool RimLocallyConnected(int left, int top, int size)
        {
            int right = left + size - 1, bottom = top + size - 1;
            var rim = new List<int>();
            for (int x = left - 1; x <= right + 1; x++)
                for (int y = top - 1; y <= bottom + 1; y++) {
                    if ((x < left || x > right) == (y < top || y > bottom) ||
                        !GameWorld.ContainsCoordinate(x, y)) continue;
                    if (Walkable(Tile(x, y))) rim.Add(Key(x, y));
                }
            if (rim.Count <= 1) return true;
            int minX = Math.Max(0, left - 2), maxX = Math.Min(GameWorld.NativeWidth - 1, right + 2);
            int minY = Math.Max(0, top - 2), maxY = Math.Min(GameWorld.NativeWidth - 1, bottom + 2);
            var visited = new HashSet<int>();
            var queue = new Queue<int>();
            visited.Add(rim[0]);
            queue.Enqueue(rim[0]);
            while (queue.Count > 0) {
                int cell = queue.Dequeue();
                int cx = cell / GameWorld.NativeWidth, cy = cell % GameWorld.NativeWidth;
                var current = Tile(cx, cy);
                int links = current.path_linkage_layer;
                for (int step = 0; step < Link.Length; step++) {
                    int nx = cx + StepX[step], ny = cy + StepY[step];
                    if (nx < minX || nx > maxX || ny < minY || ny > maxY ||
                        nx >= left && nx <= right && ny >= top && ny <= bottom) continue;
                    int nextKey = Key(nx, ny);
                    if (visited.Contains(nextKey)) continue;
                    var next = Tile(nx, ny);
                    if ((links & Link[step]) != 0 && (next.path_linkage_layer & Link[step ^ 1]) != 0 &&
                        Walkable(next)) {
                        visited.Add(nextKey);
                        queue.Enqueue(nextKey);
                    }
                }
            }
            for (int i = 1; i < rim.Count; i++)
                if (!visited.Contains(rim[i])) return false;
            return true;
        }

        private Building NearestQuarry(int originX, int originY)
        {
            Building best = null;
            int bestDist = int.MaxValue;
            for (int i = 0; i < quarries.Count; i++) {
                var q = quarries[i];
                int d = Math.Max(Math.Abs(originX - q.X), Math.Abs(originY - q.Y));
                if (d > 16) continue;
                if (best == null || d < bestDist || d == bestDist && q.Id < best.Id) {
                    best = q;
                    bestDist = d;
                }
            }
            return best;
        }

        private bool PreservesQuarryOxCorridors(int left, int top, int size)
        {
            if (quarries.Count == 0 && tethers.Count == 0) return true;
            bool touches = false;
            for (int i = 0; i < quarries.Count && !touches; i++)
                touches = BoxTouches(left, top, size, quarries[i].X, quarries[i].Y, QuarrySize);
            for (int i = 0; i < tethers.Count && !touches; i++)
                touches = BoxTouches(left, top, size, tethers[i].X, tethers[i].Y, TetherSize);
            for (int i = 0; i < stockpiles.Count && !touches; i++)
                touches = BoxTouches(left, top, size, stockpiles[i].X, stockpiles[i].Y, StockpileSize);
            if (!touches && RimLocallyConnected(left, top, size)) return true;

            for (int i = 0; i < quarries.Count; i++) {
                var q = quarries[i];
                if (Route(q.X, q.Y, QuarrySize, null, true, 0, 0, 0) &&
                    !Route(q.X, q.Y, QuarrySize, null, true, left, top, size))
                    return false;
            }
            for (int i = 0; i < tethers.Count; i++) {
                var t = tethers[i];
                var served = NearestQuarry(t.X, t.Y);
                if (served == null) continue;
                if (Route(t.X, t.Y, TetherSize, served, true, 0, 0, 0) &&
                    !Route(t.X, t.Y, TetherSize, served, true, left, top, size))
                    return false;
            }
            return true;
        }

        private bool Walkable(E.LogicDebugInfo tile)
        {
            return DryLinked(tile) && (Ground(tile) || openGateIds.Contains(tile.structure_layer));
        }
    }
}
