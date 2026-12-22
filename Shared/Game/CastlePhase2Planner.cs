using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using E = EngineInterface;

namespace Crusader.Game
{
    public sealed partial class TeamEnclosure
    {
        private struct MinCutWindow
        {
            public int X0, Y0, W, H;
            public bool LushMap;
        }

        private static int LocalIndex(int wx, int wy, MinCutWindow win)
        {
            int lx = wx - win.X0, ly = wy - win.Y0;
            if (lx < 0 || lx >= win.W || ly < 0 || ly >= win.H) return -1;
            return ly * win.W + lx;
        }

        private static bool SetLocalBit(byte[] mask, int wx, int wy, MinCutWindow win)
        {
            int i = LocalIndex(wx, wy, win);
            if (i < 0) return false;
            mask[i] = 1;
            return true;
        }

        private static void MarkLocalBox(byte[] mask, int ox, int oy, int sizeX, int sizeY, int margin, MinCutWindow win)
        {
            int x0 = Math.Max(0, ox - margin - win.X0);
            int x1 = Math.Min(win.W - 1, ox + sizeX - 1 + margin - win.X0);
            int y0 = Math.Max(0, oy - margin - win.Y0);
            int y1 = Math.Min(win.H - 1, oy + sizeY - 1 + margin - win.Y0);
            for (int ly = y0; ly <= y1; ly++)
            {
                int ro = ly * win.W;
                for (int lx = x0; lx <= x1; lx++) mask[ro + lx] = 1;
            }
        }

        private static MinCutWindow LoadScratchTerrain(CastlePlanScratch scratch, List<Building> keeps,
            Building enemy, IList<Building> buildings, Func<int, int, E.LogicDebugInfo> read, int mapSize,
            out List<Building> enemies, out HashSet<int> owners, out int r3Max)
        {
            r3Max = MaxWallRadiusForMap(mapSize);
            int pad = r3Max + 22;
            int minKx = keeps.Min(k => k.X), maxKx = keeps.Max(k => k.X);
            int minKy = keeps.Min(k => k.Y), maxKy = keeps.Max(k => k.Y);
            int x0 = Math.Max(0, minKx - pad), x1 = Math.Min(Width - 1, maxKx + pad);
            int y0 = Math.Max(0, minKy - pad), y1 = Math.Min(Width - 1, maxKy + pad);
            if (x1 - x0 + 1 > CastlePlanScratch.MaxW)
            {
                int cx = (minKx + maxKx) / 2;
                x0 = Math.Max(0, Math.Min(Width - CastlePlanScratch.MaxW, cx - CastlePlanScratch.MaxW / 2));
                x1 = Math.Min(Width - 1, x0 + CastlePlanScratch.MaxW - 1);
            }
            if (y1 - y0 + 1 > CastlePlanScratch.MaxW)
            {
                int cy = (minKy + maxKy) / 2;
                y0 = Math.Max(0, Math.Min(Width - CastlePlanScratch.MaxW, cy - CastlePlanScratch.MaxW / 2));
                y1 = Math.Min(Width - 1, y0 + CastlePlanScratch.MaxW - 1);
            }
            var win = new MinCutWindow { X0 = x0, Y0 = y0, W = x1 - x0 + 1, H = y1 - y0 + 1 };
            scratch.ClearWindow(win.W, win.H);

            owners = new HashSet<int>(keeps.Select(k => k.Owner));
            enemies = new List<Building>();
            var friendlyGateIds = new HashSet<int>();
            var farmBoxes = new List<Bounds>();
            if (buildings != null)
            {
                for (int bi = 0; bi < buildings.Count; bi++)
                {
                    var b = buildings[bi];
                    if (b == null) continue;
                    if (b.Type >= 40 && b.Type <= 44 && !owners.Contains(b.Owner)) enemies.Add(b);
                    if (owners.Contains(b.Owner) && Gate(b.Type)) friendlyGateIds.Add(b.Id);
                    if (b.Id > 0)
                    {
                        int fw = FarmPlotWidth(b.Type);
                        if (fw > 0)
                            farmBoxes.Add(new Bounds { L = b.X, R = b.X + fw - 1, T = b.Y, B = b.Y + fw - 1 });
                    }
                }
            }
            if (enemy != null && !enemies.Any(e => e.Id == enemy.Id && e.X == enemy.X && e.Y == enemy.Y))
                enemies.Add(enemy);

            int walkTot = 0, oasisTot = 0;
            for (int ly = 0; ly < win.H; ly++)
            {
                int wy = win.Y0 + ly;
                int ro = ly * win.W;
                for (int lx = 0; lx < win.W; lx++)
                {
                    int wx = win.X0 + lx;
                    int idx = ro + lx;
                    if (!GameWorld.ContainsCoordinate(wx, wy))
                    {
                        scratch.TerrainFlags[idx] = CastlePlanScratch.FlagBarrier;
                        continue;
                    }
                    var t = read(wx, wy);
                    ushort flags = 0;
                    bool isBarrier = NaturalBarrierEx(t);
                    bool isFord = (t.logic_layer & Ford) != 0;
                    bool isWall = Wall(t);
                    if (isBarrier) flags |= CastlePlanScratch.FlagBarrier;
                    if (isFord) flags |= CastlePlanScratch.FlagFord;
                    if (t.path_connection_layer > 0) flags |= CastlePlanScratch.FlagConn;
                    if (t.town_stone_value > 0 || t.town_iron > 0) flags |= CastlePlanScratch.FlagResource;
                    if (t.town_oasis > 0) flags |= CastlePlanScratch.FlagOasis;

                    bool onFarm = (t.logic_layer & FarmPlotFlag) != 0;
                    if (!onFarm && farmBoxes.Count > 0)
                    {
                        for (int fi = 0; fi < farmBoxes.Count; fi++)
                        {
                            var fb = farmBoxes[fi];
                            if (wx >= fb.L && wx <= fb.R && wy >= fb.T && wy <= fb.B) { onFarm = true; break; }
                        }
                    }

                    bool isFriendlyGate = t.structure_layer != 0 && friendlyGateIds.Contains(t.structure_layer);
                    if ((t.structure_layer != 0 && !isFriendlyGate) || (isWall && !isFriendlyGate))
                        flags |= CastlePlanScratch.FlagSolidObs;

                    if (t.path_connection_layer > 0 && t.structure_layer == 0 && !isWall && !onFarm &&
                        (t.logic_layer & UnbuildableTerrainMask) == 0 &&
                        t.town_stone_value == 0 && t.town_iron == 0)
                    {
                        flags |= CastlePlanScratch.FlagBuildableWall;
                        walkTot++;
                        if (t.town_oasis > 0) oasisTot++;
                        if (t.default_height_layer < 130) flags |= CastlePlanScratch.FlagDiggableAny;
                        if (t.town_oasis == 0)
                        {
                            flags |= CastlePlanScratch.FlagBuildable;
                            if (t.default_height_layer < 130) flags |= CastlePlanScratch.FlagDiggableDry;
                        }
                    }
                    else if (t.path_connection_layer > 0 && t.structure_layer == 0 &&
                        (t.logic_layer & (Ford | MarshFlag | SlopeFlag)) != 0)
                    {
                        flags |= CastlePlanScratch.FlagUnbuildWalk;
                    }
                    scratch.TerrainFlags[idx] = flags;
                }
            }

            // Mark mineral footprint exclusion (radius 3 for towers/pads) in TerrainFlags
            for (int ly = 0; ly < win.H; ly++)
            {
                int ro = ly * win.W;
                for (int lx = 0; lx < win.W; lx++)
                {
                    if ((scratch.TerrainFlags[ro + lx] & CastlePlanScratch.FlagResource) == 0) continue;
                    int yLo = Math.Max(0, ly - 3), yHi = Math.Min(win.H - 1, ly + 3);
                    int xLo = Math.Max(0, lx - 3), xHi = Math.Min(win.W - 1, lx + 3);
                    for (int ny = yLo; ny <= yHi; ny++)
                    {
                        int nro = ny * win.W;
                        for (int nx = xLo; nx <= xHi; nx++)
                            scratch.TerrainFlags[nro + nx] |= CastlePlanScratch.FlagMineralNear;
                    }
                }
            }

            win.LushMap = IsLushOasisFraction(oasisTot, walkTot);

            // Populate Voronoi Ring 3 buildable domain in scratch.DomainMask: dg <= domCap && dg <= de - 12.
            // On 400x400 maps (DE 2.8.2 WallRadiusCap400 = 73), reserve 3 tiles of outward belt headroom
            // (C1<=70 -> C2<=71 -> C3/+2 towers/5x5 gates<=72 -> CRENAL=26<=73) so ZERO masonry exceeds dx=73!
            int domCap = (mapSize > 0 && mapSize <= 400) ? Math.Max(40, r3Max - 3) : r3Max;
            for (int ly = 2; ly < win.H - 2; ly++)
            {
                int wy = win.Y0 + ly;
                int ro = ly * win.W;
                for (int lx = 2; lx < win.W - 2; lx++)
                {
                    int wx = win.X0 + lx;
                    int i = ro + lx;
                    if ((scratch.TerrainFlags[i] & CastlePlanScratch.FlagBarrier) != 0) continue;
                    int dg = int.MaxValue;
                    for (int k = 0; k < keeps.Count; k++)
                    {
                        int d = Distance(wx, wy, keeps[k].X, keeps[k].Y);
                        if (d < dg) dg = d;
                    }
                    if (dg > domCap) continue;
                    if (mapSize > 0 && mapSize <= 400 && !WithinWallRadiusCap(wx, wy, keeps, mapSize)) continue;
                    int de = 999;
                    for (int e = 0; e < enemies.Count; e++)
                    {
                        int d = Distance(wx, wy, enemies[e].X, enemies[e].Y);
                        if (d < de) de = d;
                    }
                    if (dg <= de - 12) scratch.DomainMask[i] = 1;
                }
            }
            return win;
        }

        private static void MarkEnclosureIntoMasks(TeamEnclosure ring, MinCutWindow win,
            byte[] interiorOut, byte[] masonryOut, byte[] beltOut, byte[] stairMasonryOut,
            byte[] stairFootOut, byte[] padTilesOut, byte[] gateApronOut)
        {
            if (ring == null) return;
            if (interiorOut != null)
            {
                int xLo = Math.Max(0, ring.boundary.L - win.X0);
                int xHi = Math.Min(win.W - 1, ring.boundary.R - win.X0);
                int yLo = Math.Max(0, ring.boundary.T - win.Y0);
                int yHi = Math.Min(win.H - 1, ring.boundary.B - win.Y0);
                for (int ly = yLo; ly <= yHi; ly++)
                {
                    int wy = win.Y0 + ly, ro = ly * win.W;
                    for (int lx = xLo; lx <= xHi; lx++)
                        if (ring.ContainsInterior(win.X0 + lx, wy, 0)) interiorOut[ro + lx] = 1;
                }
            }
            foreach (var s in ring.Sites)
            {
                if (s.Mapper == 25)
                {
                    if (s.TowerAccess)
                    {
                        if (stairMasonryOut != null) SetLocalBit(stairMasonryOut, s.X, s.Y, win);
                        if (stairFootOut != null) MarkLocalBox(stairFootOut, s.X, s.Y, 1, 1, 1, win);
                    }
                    else
                    {
                        if (masonryOut != null) SetLocalBit(masonryOut, s.X, s.Y, win);
                        if (beltOut != null) SetLocalBit(beltOut, s.X, s.Y, win);
                    }
                }
                else if (s.Mapper == CrenelMapper)
                {
                    if (masonryOut != null) SetLocalBit(masonryOut, s.X, s.Y, win);
                    if (beltOut != null) SetLocalBit(beltOut, s.X, s.Y, win);
                }
                else if (s.Mapper == 110 || s.Mapper == 113 || s.Mapper == RoundTowerMapper)
                {
                    int lo, hi; ProjectingTowerFootprintBounds(s.Mapper, out lo, out hi);
                    for (int dx = lo; dx <= hi; dx++)
                        for (int dy = lo; dy <= hi; dy++)
                        {
                            if (masonryOut != null) SetLocalBit(masonryOut, s.X + dx, s.Y + dy, win);
                            if (beltOut != null) SetLocalBit(beltOut, s.X + dx, s.Y + dy, win);
                        }
                }
                else if (s.Mapper == 27)
                {
                    int sdx = Math.Sign(s.EndX - s.X), sdy = Math.Sign(s.EndY - s.Y);
                    int len = Math.Max(Math.Abs(s.EndX - s.X), Math.Abs(s.EndY - s.Y));
                    for (int step = 0; step <= len; step++)
                    {
                        int px = s.X + step * sdx, py = s.Y + step * sdy;
                        if (stairMasonryOut != null) SetLocalBit(stairMasonryOut, px, py, win);
                        if (stairFootOut != null) MarkLocalBox(stairFootOut, px, py, 1, 1, 1, win);
                    }
                }
                else if (GateMapper(s.Mapper) && gateApronOut != null)
                {
                    int nx, ny; ring.GateDirection(s, out nx, out ny);
                    if (nx != 0 || ny != 0)
                    {
                        int px = -ny, py = nx;
                        for (int fwd = -5; fwd <= 10; fwd++)
                            for (int lat = -2; lat <= 2; lat++)
                                SetLocalBit(gateApronOut, s.X + nx * fwd + px * lat, s.Y + ny * fwd + py * lat, win);
                    }
                }
            }
            if (ring.BeltInfo != null)
            {
                if (masonryOut != null)
                    foreach (int k in ring.BeltInfo.MasonryTiles) SetLocalBit(masonryOut, k / Width, k % Width, win);
                if (beltOut != null)
                {
                    foreach (int k in ring.BeltInfo.MasonryTiles) SetLocalBit(beltOut, k / Width, k % Width, win);
                    foreach (int k in ring.BeltInfo.FlushMoatTiles) SetLocalBit(beltOut, k / Width, k % Width, win);
                }
            }
            if (ring.flushMoatBelt != null && beltOut != null)
                foreach (int k in ring.flushMoatBelt) SetLocalBit(beltOut, k / Width, k % Width, win);
            if (ring.Ring1Info != null)
            {
                if (padTilesOut != null)
                    foreach (int k in ring.Ring1Info.CorePadTiles) SetLocalBit(padTilesOut, k / Width, k % Width, win);
                if (beltOut != null)
                    foreach (int k in ring.Ring1Info.OutwardBeltReserve) SetLocalBit(beltOut, k / Width, k % Width, win);
                if (stairFootOut != null)
                    foreach (int k in ring.Ring1Info.StairAisleTiles) SetLocalBit(stairFootOut, k / Width, k % Width, win);
                if (gateApronOut != null)
                    foreach (int k in ring.Ring1Info.GateApronTiles) SetLocalBit(gateApronOut, k / Width, k % Width, win);
            }
            if (ring.Ring2Info != null)
            {
                if (padTilesOut != null)
                    foreach (int k in ring.Ring2Info.ManufacturingPadTiles) SetLocalBit(padTilesOut, k / Width, k % Width, win);
                if (stairFootOut != null)
                    foreach (int k in ring.Ring2Info.StairAisleTiles) SetLocalBit(stairFootOut, k / Width, k % Width, win);
                if (gateApronOut != null)
                    foreach (int k in ring.Ring2Info.GateApronTiles) SetLocalBit(gateApronOut, k / Width, k % Width, win);
            }
        }

        private static bool FindSpiralLocalPad(CastlePlanScratch scratch, MinCutWindow win,
            int cx, int cy, int size, byte[] forbid, int minR, int maxR, bool allowOasis,
            List<Building> keeps, int mapSize, out int foundX, out int foundY)
        {
            foundX = foundY = 0;
            ushort reqFlag = allowOasis ? CastlePlanScratch.FlagBuildableWall : CastlePlanScratch.FlagBuildable;
            int half = size / 2;
            for (int r = minR; r <= maxR; r++)
            {
                bool ringFound = false;
                int bestDistSq = int.MaxValue, bestX = 0, bestY = 0;
                for (int dx = -r; dx <= r; dx++)
                {
                    int stepY = Math.Abs(dx) < r ? 2 * r : 1;
                    for (int dy = -r; dy <= r; dy += stepY)
                    {
                        int px = cx + dx - half, py = cy + dy - half;
                        bool ok = true;
                        for (int iy = 0; iy < size && ok; iy++)
                        {
                            for (int ix = 0; ix < size; ix++)
                            {
                                int wx = px + ix, wy = py + iy;
                                int li = LocalIndex(wx, wy, win);
                                if (li < 0 || forbid[li] != 0 ||
                                    (scratch.TerrainFlags[li] & reqFlag) == 0 ||
                                    (scratch.TerrainFlags[li] & CastlePlanScratch.FlagMineralNear) != 0 ||
                                    !WithinWallRadiusCap(wx, wy, keeps, mapSize))
                                { ok = false; break; }
                            }
                        }
                        if (ok)
                        {
                            int distSq = dx * dx + dy * dy;
                            if (!ringFound || CastlePlanScratch.DeterministicCompare(distSq, px, py, 0, bestDistSq, bestX, bestY, 0) < 0)
                            {
                                ringFound = true;
                                bestDistSq = distSq;
                                bestX = px;
                                bestY = py;
                            }
                        }
                        if (stepY == 0) break;
                    }
                }
                if (ringFound)
                {
                    foundX = bestX;
                    foundY = bestY;
                    return true;
                }
            }
            return false;
        }

        private static bool TryPlaceMinCutVerifiedStair(CastlePlanScratch scratch, MinCutWindow win,
            Site post, byte[] interiorMask, int nx, int ny, byte[] buildForbid, int[] courtyardDist,
            out Site accessWall, out Site stair, out int footX, out int footY,
            out List<int> stairMasonryLocal, out List<int> stairReserveLocal)
        {
            accessWall = null; stair = null; footX = footY = 0;
            stairMasonryLocal = null; stairReserveLocal = null;
            int inDx = -nx, inDy = -ny;
            int edge = (post.Mapper == 113 || post.Mapper == RoundTowerMapper)
                ? ((inDx < 0 || inDy < 0) ? 4 : 3)
                : 2;
            int wlX = post.X + inDx * edge, wlY = post.Y + inDy * edge;
            int wli = LocalIndex(wlX, wlY, win);
            if (wli < 0 || interiorMask[wli] == 0 ||
                (scratch.TerrainFlags[wli] & CastlePlanScratch.FlagBuildableWall) == 0 ||
                buildForbid[wli] != 0)
                return false;

            int[][] dirs = { new[] { inDx, inDy }, new[] { -inDy, inDx }, new[] { inDy, -inDx } };
            for (int d = 0; d < 3; d++)
            {
                int sdx = dirs[d][0], sdy = dirs[d][1];
                var masonry = new List<int>(8) { wli };
                var reserve = new List<int>(64) { wli };
                bool ok = true;
                for (int step = 1; step <= 7 && ok; step++)
                {
                    int sx = wlX + sdx * step, sy = wlY + sdy * step;
                    int si = LocalIndex(sx, sy, win);
                    if (si < 0 || interiorMask[si] == 0 ||
                        (scratch.TerrainFlags[si] & CastlePlanScratch.FlagBuildableWall) == 0 ||
                        buildForbid[si] != 0)
                    { ok = false; break; }
                    if (step <= 6) masonry.Add(si);
                    for (int ry = -1; ry <= 1 && ok; ry++)
                    {
                        for (int rx = -1; rx <= 1; rx++)
                        {
                            int ri = LocalIndex(sx + rx, sy + ry, win);
                            if (ri < 0) { ok = false; break; }
                            if (step == 7 && (interiorMask[ri] == 0 ||
                                (scratch.TerrainFlags[ri] & CastlePlanScratch.FlagConn) == 0 ||
                                buildForbid[ri] != 0))
                            { ok = false; break; }
                            if (step >= 2 && buildForbid[ri] != 0) { ok = false; break; }
                            reserve.Add(ri);
                        }
                    }
                }
                if (!ok) continue;
                int fx = wlX + sdx * 7, fy = wlY + sdy * 7;
                int fi = LocalIndex(fx, fy, win);
                if (fi < 0 || courtyardDist[fi] < 0) continue;
                accessWall = new Site { X = wlX, Y = wlY, Mapper = 25, TowerAccess = true, ForTower = post };
                stair = new Site { X = wlX + sdx, Y = wlY + sdy, EndX = wlX + 6 * sdx, EndY = wlY + 6 * sdy, Mapper = 27, ForTower = post };
                footX = fx; footY = fy;
                stairMasonryLocal = masonry;
                stairReserveLocal = reserve;
                return true;
            }
            return false;
        }

        private sealed class MinCutPlacementResult
        {
            public readonly List<Site> Gates = new List<Site>();
            public readonly List<Site> Towers = new List<Site>();
            public readonly List<Site> AccessWalls = new List<Site>();
            public readonly List<Site> Stairs = new List<Site>();
            public byte[] GateCutC1;
            public byte[] GateCutBelt;
            public byte[] GateLocal;
            public byte[] GateAprons;
            public byte[] TowerCells;
            public byte[] TowerWrapWall;
            public byte[] TowerWrapCrenel;
            public byte[] LookoutAdj;
            public byte[] StairMasonry;
            public byte[] StairReserve;
        }

        public const int MaxRing3TargetBuiltWalls = 280;
        public const int MaxRing3HardBuiltWalls = 392;
        public const int MaxRing3BuiltWallSites = 360;
        private const int Ring2QuarrySourceProximity = 12;
        private const int Ring2QuarryTetherClusterRange = 18;
        private const int Ring2QuarryTetherApron = 3;

        private sealed class QuarryTetherCluster
        {
            public readonly List<Building> Quarries = new List<Building>();
            public readonly List<Building> Tethers = new List<Building>();
        }

        private static bool QuarryTetherAssociated(Building quarry, Building tether)
        {
            int qcx = quarry.X + StoneHaulSurvey.QuarrySize / 2;
            int qcy = quarry.Y + StoneHaulSurvey.QuarrySize / 2;
            int tcx = tether.X + StoneHaulSurvey.TetherSize / 2;
            int tcy = tether.Y + StoneHaulSurvey.TetherSize / 2;
            return Distance(qcx, qcy, tcx, tcy) <= Ring2QuarryTetherClusterRange ||
                Distance(quarry.X, quarry.Y, tether.X, tether.Y) <= Ring2QuarryTetherClusterRange;
        }

        private static List<QuarryTetherCluster> BuildQuarryTetherClusters(IList<Building> buildings, HashSet<int> owners)
        {
            var clusters = new List<QuarryTetherCluster>();
            if (buildings == null || owners == null || owners.Count == 0) return clusters;
            var ownQuarries = new List<Building>();
            var ownTethers = new List<Building>();
            for (int i = 0; i < buildings.Count; i++)
            {
                var b = buildings[i];
                if (b == null || b.Id <= 0 || !owners.Contains(b.Owner)) continue;
                if (b.Type == 20) ownQuarries.Add(b);
                else if (b.Type == 4) ownTethers.Add(b);
            }
            if (ownQuarries.Count == 0 || ownTethers.Count == 0) return clusters;
            ownQuarries.Sort((a, b) => a.Id.CompareTo(b.Id));
            ownTethers.Sort((a, b) => a.Id.CompareTo(b.Id));

            var visitedQ = new bool[ownQuarries.Count];
            for (int qi = 0; qi < ownQuarries.Count; qi++)
            {
                if (visitedQ[qi]) continue;
                var cluster = new QuarryTetherCluster();
                var qQueue = new Queue<int>();
                visitedQ[qi] = true;
                qQueue.Enqueue(qi);
                var tetherSet = new HashSet<int>();
                while (qQueue.Count > 0)
                {
                    int curIdx = qQueue.Dequeue();
                    var curQ = ownQuarries[curIdx];
                    cluster.Quarries.Add(curQ);
                    for (int ti = 0; ti < ownTethers.Count; ti++)
                    {
                        var t = ownTethers[ti];
                        if (QuarryTetherAssociated(curQ, t))
                            tetherSet.Add(ti);
                    }
                    for (int nqi = 0; nqi < ownQuarries.Count; nqi++)
                    {
                        if (visitedQ[nqi]) continue;
                        var nq = ownQuarries[nqi];
                        bool linked = Distance(curQ.X + 3, curQ.Y + 3, nq.X + 3, nq.Y + 3) <= Ring2QuarrySourceProximity;
                        if (!linked)
                        {
                            foreach (int ti in tetherSet)
                            {
                                if (QuarryTetherAssociated(nq, ownTethers[ti])) { linked = true; break; }
                            }
                        }
                        if (linked)
                        {
                            visitedQ[nqi] = true;
                            qQueue.Enqueue(nqi);
                        }
                    }
                }
                if (tetherSet.Count == 0) continue;
                foreach (int ti in tetherSet.OrderBy(idx => idx))
                    cluster.Tethers.Add(ownTethers[ti]);
                clusters.Add(cluster);
            }
            return clusters;
        }

        private static void CheckBuildingFootprintInMask(Building b, int size, int pad, byte[] mask,
            CastlePlanScratch scratch, MinCutWindow win, out bool anyIn, out bool allIn)
        {
            anyIn = false;
            allIn = true;
            for (int dy = -pad; dy < size + pad; dy++)
            {
                for (int dx = -pad; dx < size + pad; dx++)
                {
                    int wx = b.X + dx, wy = b.Y + dy;
                    int li = LocalIndex(wx, wy, win);
                    if (li < 0)
                    {
                        if (dx >= 0 && dx < size && dy >= 0 && dy < size) allIn = false;
                        continue;
                    }
                    bool inFootprint = dx >= 0 && dx < size && dy >= 0 && dy < size;
                    if (!inFootprint && (scratch.TerrainFlags[li] & (CastlePlanScratch.FlagBarrier | CastlePlanScratch.FlagFord)) != 0)
                        continue;
                    if (mask[li] != 0) anyIn = true;
                    else allIn = false;
                }
            }
        }

        private static bool CanCoEncloseQuarryCluster(QuarryTetherCluster cluster, CastlePlanScratch scratch,
            MinCutWindow win, byte[] r3Dom, List<Building> keeps, int mapSize)
        {
            for (int qi = 0; qi < cluster.Quarries.Count; qi++)
            {
                var q = cluster.Quarries[qi];
                int cx = q.X + StoneHaulSurvey.QuarrySize / 2, cy = q.Y + StoneHaulSurvey.QuarrySize / 2;
                int li = LocalIndex(cx, cy, win);
                if (li < 0 || r3Dom[li] == 0 || !WithinWallRadiusCap(cx, cy, keeps, mapSize))
                    return false;
            }
            for (int ti = 0; ti < cluster.Tethers.Count; ti++)
            {
                var t = cluster.Tethers[ti];
                int cx = t.X + StoneHaulSurvey.TetherSize / 2, cy = t.Y + StoneHaulSurvey.TetherSize / 2;
                int li = LocalIndex(cx, cy, win);
                if (li < 0 || r3Dom[li] == 0 || !WithinWallRadiusCap(cx, cy, keeps, mapSize))
                    return false;
                // Require tether + apron edge to stay within buildable Voronoi territory & wall radius cap.
                for (int dy = -Ring2QuarryTetherApron; dy < StoneHaulSurvey.TetherSize + Ring2QuarryTetherApron; dy += Ring2QuarryTetherApron)
                {
                    for (int dx = -Ring2QuarryTetherApron; dx < StoneHaulSurvey.TetherSize + Ring2QuarryTetherApron; dx += Ring2QuarryTetherApron)
                    {
                        int wx = t.X + dx, wy = t.Y + dy;
                        int ai = LocalIndex(wx, wy, win);
                        if (ai < 0) return false;
                        if ((scratch.TerrainFlags[ai] & CastlePlanScratch.FlagBarrier) != 0) continue;
                        if (r3Dom[ai] == 0 || !WithinWallRadiusCap(wx, wy, keeps, mapSize)) return false;
                    }
                }
            }
            return true;
        }

        private static void MarkQuarryClusterInSourceMask(QuarryTetherCluster cluster, CastlePlanScratch scratch,
            MinCutWindow win, byte[] r3Dom, List<Building> keeps, int mapSize,
            ref int minX, ref int maxX, ref int minY, ref int maxY)
        {
            int loX = minX, hiX = maxX, loY = minY, hiY = maxY;
            Action<int, int> markTile = (wx, wy) =>
            {
                int li = LocalIndex(wx, wy, win);
                if (li < 0) return;
                if ((scratch.TerrainFlags[li] & (CastlePlanScratch.FlagBarrier | CastlePlanScratch.FlagFord)) != 0)
                    return;
                if (r3Dom[li] == 0 || !WithinWallRadiusCap(wx, wy, keeps, mapSize))
                    return;
                scratch.SourceMask[li] = 1;
                if (wx - 4 < loX) loX = wx - 4;
                if (wx + 4 > hiX) hiX = wx + 4;
                if (wy - 4 < loY) loY = wy - 4;
                if (wy + 4 > hiY) hiY = wy + 4;
            };
            Action<Building, int> markBuilding = (b, size) =>
            {
                for (int dy = -Ring2QuarryTetherApron; dy < size + Ring2QuarryTetherApron; dy++)
                    for (int dx = -Ring2QuarryTetherApron; dx < size + Ring2QuarryTetherApron; dx++)
                        markTile(b.X + dx, b.Y + dy);
            };
            for (int qi = 0; qi < cluster.Quarries.Count; qi++)
                markBuilding(cluster.Quarries[qi], StoneHaulSurvey.QuarrySize);
            for (int ti = 0; ti < cluster.Tethers.Count; ti++)
            {
                var t = cluster.Tethers[ti];
                markBuilding(t, StoneHaulSurvey.TetherSize);
                int tcx = t.X + StoneHaulSurvey.TetherSize / 2, tcy = t.Y + StoneHaulSurvey.TetherSize / 2;
                Building nearestQ = cluster.Quarries[0];
                int bestDist = int.MaxValue;
                for (int qi = 0; qi < cluster.Quarries.Count; qi++)
                {
                    var q = cluster.Quarries[qi];
                    int d = Distance(tcx, tcy, q.X + 3, q.Y + 3);
                    if (d < bestDist) { bestDist = d; nearestQ = q; }
                }
                int qcx = nearestQ.X + StoneHaulSurvey.QuarrySize / 2, qcy = nearestQ.Y + StoneHaulSurvey.QuarrySize / 2;
                int sdx = qcx - tcx, sdy = qcy - tcy;
                int steps = Math.Max(Math.Abs(sdx), Math.Abs(sdy));
                for (int s = 0; s <= steps; s++)
                {
                    int mx = steps == 0 ? tcx : tcx + (sdx * s) / steps;
                    int my = steps == 0 ? tcy : tcy + (sdy * s) / steps;
                    for (int ox = -2; ox <= 2; ox++)
                        for (int oy = -2; oy <= 2; oy++)
                            markTile(mx + ox, my + oy);
                }
            }
            minX = loX; maxX = hiX; minY = loY; maxY = hiY;
        }

        private static void ApplyPreSolveQuarryTetherCoEnclosure(List<QuarryTetherCluster> clusters,
            CastlePlanScratch scratch, MinCutWindow win, byte[] coreSourceMask, byte[] srcNear12,
            byte[] r3Dom, List<Building> keeps, int mapSize,
            ref int minX, ref int maxX, ref int minY, ref int maxY)
        {
            if (clusters == null || clusters.Count == 0) return;
            for (int ci = 0; ci < clusters.Count; ci++)
            {
                var cluster = clusters[ci];
                bool qInCore = false, qNear12 = false, tInCore = false;
                for (int qi = 0; qi < cluster.Quarries.Count; qi++)
                {
                    bool anyCore, allCore, anyNear, allNear;
                    CheckBuildingFootprintInMask(cluster.Quarries[qi], StoneHaulSurvey.QuarrySize, 0, coreSourceMask, scratch, win, out anyCore, out allCore);
                    CheckBuildingFootprintInMask(cluster.Quarries[qi], StoneHaulSurvey.QuarrySize, 0, srcNear12, scratch, win, out anyNear, out allNear);
                    if (anyCore) qInCore = true;
                    if (anyNear) qNear12 = true;
                }
                for (int ti = 0; ti < cluster.Tethers.Count; ti++)
                {
                    bool anyCore, allCore;
                    CheckBuildingFootprintInMask(cluster.Tethers[ti], StoneHaulSurvey.TetherSize, 0, coreSourceMask, scratch, win, out anyCore, out allCore);
                    if (anyCore) tInCore = true;
                }
                if ((qInCore || (qNear12 && tInCore)) &&
                    CanCoEncloseQuarryCluster(cluster, scratch, win, r3Dom, keeps, mapSize))
                {
                    MarkQuarryClusterInSourceMask(cluster, scratch, win, r3Dom, keeps, mapSize,
                        ref minX, ref maxX, ref minY, ref maxY);
                }
            }
        }

        private static void EnforcePostSolveQuarryTetherSameSide(List<QuarryTetherCluster> clusters,
            CastlePlanScratch scratch, MinCutWindow win, byte[] coreSourceMask, byte[] srcNear12,
            byte[] r3Dom, byte[] r3OpenMargin6, List<Building> keeps, int mapSize,
            int[] keepSeeds, int seedCount, ref int minX, ref int maxX, ref int minY, ref int maxY)
        {
            if (clusters == null || clusters.Count == 0) return;
            int tiles = win.W * win.H;
            byte[] excludedMask = null;
            for (int iter = 0; iter < 2; iter++)
            {
                bool changed = false;
                for (int ci = 0; ci < clusters.Count; ci++)
                {
                    var cluster = clusters[ci];
                    bool anyQIn = false, allQInWithMargin = true;
                    bool anyTIn = false, allTInWithMargin = true;
                    bool qInCore = false, qNear12 = false, tInCore = false;
                    for (int qi = 0; qi < cluster.Quarries.Count; qi++)
                    {
                        var q = cluster.Quarries[qi];
                        bool a0, f0, a1, f1, ac, fc, an, fn;
                        CheckBuildingFootprintInMask(q, StoneHaulSurvey.QuarrySize, 0, scratch.R2Mask, scratch, win, out a0, out f0);
                        CheckBuildingFootprintInMask(q, StoneHaulSurvey.QuarrySize, 1, scratch.R2Mask, scratch, win, out a1, out f1);
                        CheckBuildingFootprintInMask(q, StoneHaulSurvey.QuarrySize, 0, coreSourceMask, scratch, win, out ac, out fc);
                        CheckBuildingFootprintInMask(q, StoneHaulSurvey.QuarrySize, 0, srcNear12, scratch, win, out an, out fn);
                        if (a0) anyQIn = true;
                        if (!f1) allQInWithMargin = false;
                        if (ac) qInCore = true;
                        if (an) qNear12 = true;
                    }
                    for (int ti = 0; ti < cluster.Tethers.Count; ti++)
                    {
                        var t = cluster.Tethers[ti];
                        bool a0, f0, a1, f1, ac, fc;
                        CheckBuildingFootprintInMask(t, StoneHaulSurvey.TetherSize, 0, scratch.R2Mask, scratch, win, out a0, out f0);
                        CheckBuildingFootprintInMask(t, StoneHaulSurvey.TetherSize, 1, scratch.R2Mask, scratch, win, out a1, out f1);
                        CheckBuildingFootprintInMask(t, StoneHaulSurvey.TetherSize, 0, coreSourceMask, scratch, win, out ac, out fc);
                        if (a0) anyTIn = true;
                        if (!f1) allTInWithMargin = false;
                        if (ac) tInCore = true;
                    }

                    // Already cleanly all-outside OR cleanly all-inside (with interior margin) -> no split!
                    if ((!anyQIn && !anyTIn) || (allQInWithMargin && allTInWithMargin))
                        continue;

                    bool shouldCoEnclose = (qInCore || qNear12 || anyQIn || tInCore) &&
                        CanCoEncloseQuarryCluster(cluster, scratch, win, r3Dom, keeps, mapSize);
                    if (shouldCoEnclose)
                    {
                        MarkQuarryClusterInSourceMask(cluster, scratch, win, r3Dom, keeps, mapSize,
                            ref minX, ref maxX, ref minY, ref maxY);
                        changed = true;
                    }
                    else
                    {
                        // Co-exclude both quarry and tether footprints (+ 2-tile outer buffer) from DomainMask
                        // without touching core Ring 1 / manufacturing pad tiles.
                        if (excludedMask == null) excludedMask = new byte[tiles];
                        Action<Building, int> excludeBuilding = (b, size) =>
                        {
                            for (int dy = -2; dy < size + 2; dy++)
                                for (int dx = -2; dx < size + 2; dx++)
                                {
                                    int li = LocalIndex(b.X + dx, b.Y + dy, win);
                                    if (li >= 0 && coreSourceMask[li] == 0)
                                    {
                                        excludedMask[li] = 1;
                                        scratch.DomainMask[li] = 0;
                                        scratch.SourceMask[li] = 0;
                                        scratch.ProtectedMask[li] = 0;
                                    }
                                }
                        };
                        for (int qi = 0; qi < cluster.Quarries.Count; qi++)
                            excludeBuilding(cluster.Quarries[qi], StoneHaulSurvey.QuarrySize);
                        for (int ti = 0; ti < cluster.Tethers.Count; ti++)
                            excludeBuilding(cluster.Tethers[ti], StoneHaulSurvey.TetherSize);
                        changed = true;
                    }
                }
                if (!changed) break;

                int dLx0 = Math.Max(2, minX - 6 - win.X0), dLx1 = Math.Min(win.W - 3, maxX + 6 - win.X0);
                int dLy0 = Math.Max(2, minY - 6 - win.Y0), dLy1 = Math.Min(win.H - 3, maxY + 6 - win.Y0);
                for (int ly = dLy0; ly <= dLy1; ly++)
                {
                    int ro = ly * win.W;
                    for (int lx = dLx0; lx <= dLx1; lx++)
                    {
                        int i = ro + lx;
                        if (excludedMask != null && excludedMask[i] != 0) continue;
                        if ((scratch.TerrainFlags[i] & CastlePlanScratch.FlagBarrier) == 0 &&
                            (scratch.SourceMask[i] != 0 || (r3Dom[i] != 0 && r3OpenMargin6[i] == 0)))
                            scratch.DomainMask[i] = 1;
                    }
                }
                for (int i = 0; i < tiles; i++)
                {
                    if (scratch.SourceMask[i] != 0)
                    {
                        scratch.DomainMask[i] = 1;
                        scratch.ProtectedMask[i] = 1;
                    }
                }
                scratch.SolveMinCut(win.W, win.H, 2, 0, 0, win.LushMap, scratch.SourceMask, scratch.DomainMask, scratch.R2Mask);
                scratch.CleanInterior(win.W, win.H, scratch.R2Mask, scratch.ProtectedMask, keepSeeds, seedCount);
            }
        }

        private static byte[] ComputeMineralHaulCorridors(CastlePlanScratch scratch, MinCutWindow win,
            List<Building> keeps, IList<Building> buildings, HashSet<int> owners,
            byte[] interiorMask, int[] builtWall, int builtCount, out List<int[]> haulCrossings)
        {
            int tiles = win.W * win.H;
            var corridor = new byte[tiles];
            haulCrossings = new List<int[]>();
            if (buildings == null || owners == null || owners.Count == 0) return corridor;

            var producers = new List<Building>();
            for (int i = 0; i < buildings.Count; i++)
            {
                var b = buildings[i];
                if (b != null && b.Id > 0 && owners.Contains(b.Owner) && (b.Type == 20 || b.Type == 4 || b.Type == 5))
                    producers.Add(b);
            }
            if (producers.Count == 0) return corridor;
            producers.Sort((a, b) =>
            {
                int ra = a.Type == 20 ? 0 : (a.Type == 4 ? 1 : 2);
                int rb = b.Type == 20 ? 0 : (b.Type == 4 ? 1 : 2);
                int cmp = ra.CompareTo(rb);
                if (cmp != 0) return cmp;
                return a.Id.CompareTo(b.Id);
            });

            byte[] builtMask = null;
            if (builtWall != null && builtCount > 0)
            {
                builtMask = new byte[tiles];
                for (int k = 0; k < builtCount; k++) builtMask[builtWall[k]] = 1;
            }

            Action<int, int, int> markBand = (wx, wy, hw) =>
            {
                for (int dy = -hw; dy <= hw; dy++)
                    for (int dx = -hw; dx <= hw; dx++)
                    {
                        int li = LocalIndex(wx + dx, wy + dy, win);
                        if (li >= 0 && (scratch.TerrainFlags[li] & CastlePlanScratch.FlagBarrier) == 0)
                            corridor[li] = 1;
                    }
            };
            Action<int, int, int, int> markSegment = (x0, y0, x1, y1) =>
            {
                int dx = x1 - x0, dy = y1 - y0;
                int steps = Math.Max(Math.Abs(dx), Math.Abs(dy));
                if (steps == 0) { markBand(x0, y0, 1); return; }
                for (int s = 0; s <= steps; s++)
                    markBand(x0 + (dx * s) / steps, y0 + (dy * s) / steps, 1);
            };

            var prev = new int[tiles];
            var bfsDist = new int[tiles];
            foreach (int owner in owners.OrderBy(o => o))
            {
                var ownerProds = producers.Where(p => p.Owner == owner).ToList();
                if (ownerProds.Count == 0) continue;
                var hubs = buildings.Where(b => b != null && b.Owner == owner && b.Type == 10).ToList();
                if (hubs.Count == 0 && keeps != null)
                    hubs = keeps.Where(k => k != null && k.Owner == owner).ToList();
                if (hubs.Count == 0) continue;

                for (int i = 0; i < tiles; i++) { prev[i] = -2; bfsDist[i] = -1; }
                int qh = 0, qt = 0;
                for (int hi = 0; hi < hubs.Count; hi++)
                {
                    var hub = hubs[hi];
                    int span = hub.Type == 10 ? 5 : 8;
                    for (int hx = hub.X - 1; hx <= hub.X + span; hx++)
                    {
                        for (int hy = hub.Y - 1; hy <= hub.Y + span; hy++)
                        {
                            if (hx >= hub.X && hx < hub.X + span && hy >= hub.Y && hy < hub.Y + span) continue;
                            int li = LocalIndex(hx, hy, win);
                            if (li < 0 || prev[li] != -2) continue;
                            ushort tf = scratch.TerrainFlags[li];
                            if ((tf & CastlePlanScratch.FlagBarrier) != 0 || (tf & CastlePlanScratch.FlagConn) == 0 ||
                                (tf & CastlePlanScratch.FlagSolidObs) != 0)
                                continue;
                            prev[li] = -1;
                            bfsDist[li] = 0;
                            scratch.BfsQueue[qt++] = li;
                        }
                    }
                }
                while (qh < qt)
                {
                    int u = scratch.BfsQueue[qh++];
                    int nd = bfsDist[u] + 1;
                    int lx = u % win.W, ly = u / win.W;
                    for (int dir = 0; dir < 4; dir++)
                    {
                        int ni = dir == 0 ? (lx > 0 ? u - 1 : -1) :
                            dir == 1 ? (lx < win.W - 1 ? u + 1 : -1) :
                            dir == 2 ? (ly > 0 ? u - win.W : -1) :
                            (ly < win.H - 1 ? u + win.W : -1);
                        if (ni < 0 || prev[ni] != -2) continue;
                        ushort tf = scratch.TerrainFlags[ni];
                        if ((tf & CastlePlanScratch.FlagBarrier) != 0 || (tf & CastlePlanScratch.FlagConn) == 0 ||
                            (tf & CastlePlanScratch.FlagSolidObs) != 0)
                            continue;
                        prev[ni] = u;
                        bfsDist[ni] = nd;
                        scratch.BfsQueue[qt++] = ni;
                    }
                }

                for (int pi = 0; pi < ownerProds.Count; pi++)
                {
                    var p = ownerProds[pi];
                    int span = p.Type == 20 ? 6 : (p.Type == 5 ? 4 : 2);
                    int px = p.X + span / 2, py = p.Y + span / 2;
                    Building nearestHub = null;
                    int bestHubDist = int.MaxValue;
                    for (int hi = 0; hi < hubs.Count; hi++)
                    {
                        var h = hubs[hi];
                        int hSpan = h.Type == 10 ? 5 : 8;
                        int d = Distance(px, py, h.X + hSpan / 2, h.Y + hSpan / 2);
                        if (d < bestHubDist || (d == bestHubDist && (nearestHub == null || h.Id < nearestHub.Id)))
                        {
                            bestHubDist = d; nearestHub = h;
                        }
                    }
                    int sx = nearestHub.X + (nearestHub.Type == 10 ? 2 : 3);
                    int sy = nearestHub.Y + (nearestHub.Type == 10 ? 2 : 3);
                    markSegment(px, py, sx, sy);

                    int bestCell = -1, bestSteps = int.MaxValue;
                    for (int rx = p.X - 1; rx <= p.X + span; rx++)
                    {
                        for (int ry = p.Y - 1; ry <= p.Y + span; ry++)
                        {
                            if (rx >= p.X && rx < p.X + span && ry >= p.Y && ry < p.Y + span) continue;
                            int li = LocalIndex(rx, ry, win);
                            if (li < 0 || bfsDist[li] < 0) continue;
                            if (bfsDist[li] < bestSteps || (bfsDist[li] == bestSteps && li < bestCell))
                            {
                                bestSteps = bfsDist[li]; bestCell = li;
                            }
                        }
                    }

                    int crossX = -1, crossY = -1;
                    if (bestCell >= 0)
                    {
                        int prevCell = -1;
                        for (int cur = bestCell; cur >= 0; prevCell = cur, cur = prev[cur])
                        {
                            int wx = win.X0 + (cur % win.W), wy = win.Y0 + (cur / win.W);
                            markBand(wx, wy, 1);
                            if (crossX < 0 && builtMask != null && interiorMask != null)
                            {
                                if (builtMask[cur] != 0)
                                {
                                    crossX = wx; crossY = wy;
                                }
                                else if (prevCell >= 0 && interiorMask[prevCell] != interiorMask[cur])
                                {
                                    int insideCell = interiorMask[cur] != 0 ? cur : prevCell;
                                    crossX = win.X0 + (insideCell % win.W);
                                    crossY = win.Y0 + (insideCell / win.W);
                                }
                            }
                        }
                    }

                    if (crossX < 0 && builtWall != null && builtCount > 0 && interiorMask != null)
                    {
                        int pLi = LocalIndex(px, py, win);
                        int sLi = LocalIndex(sx, sy, win);
                        bool pIn = pLi >= 0 && interiorMask[pLi] != 0;
                        bool sIn = sLi >= 0 && interiorMask[sLi] != 0;
                        if (pIn != sIn)
                        {
                            int segDx = sx - px, segDy = sy - py;
                            long segLenSq = (long)segDx * segDx + (long)segDy * segDy;
                            int bestScore = int.MaxValue;
                            for (int k = 0; k < builtCount; k++)
                            {
                                int wi = builtWall[k];
                                int wx = win.X0 + (wi % win.W), wy = win.Y0 + (wi / win.W);
                                int perpPenalty = 0;
                                if (segLenSq > 0)
                                {
                                    double tProj = ((double)(wx - px) * segDx + (double)(wy - py) * segDy) / segLenSq;
                                    if (tProj < 0.0) tProj = 0.0;
                                    else if (tProj > 1.0) tProj = 1.0;
                                    double projX = px + tProj * segDx, projY = py + tProj * segDy;
                                    perpPenalty = (int)Math.Round(Math.Sqrt((wx - projX) * (wx - projX) + (wy - projY) * (wy - projY))) * 3;
                                }
                                int score = perpPenalty + Distance(wx, wy, px, py);
                                if (crossX < 0 || CastlePlanScratch.DeterministicCompare(score, wx, wy, 0, bestScore, crossX, crossY, 0) < 0)
                                {
                                    bestScore = score; crossX = wx; crossY = wy;
                                }
                            }
                        }
                    }

                    if (crossX >= 0)
                    {
                        bool dup = false;
                        for (int ci = 0; ci < haulCrossings.Count; ci++)
                            if (Distance(haulCrossings[ci][0], haulCrossings[ci][1], crossX, crossY) <= 14) { dup = true; break; }
                        if (!dup) haulCrossings.Add(new[] { crossX, crossY, px, py });
                    }
                }
            }
            haulCrossings.Sort((a, b) =>
            {
                int cmp = a[0].CompareTo(b[0]);
                return cmp != 0 ? cmp : a[1].CompareTo(b[1]);
            });
            return corridor;
        }

        private static MinCutPlacementResult PlaceMinCutGatesAndTowers(CastlePlanScratch scratch, MinCutWindow win,
            byte[] interiorMask, int[] builtWall, int builtCount, List<int[]> targetGates,
            int nSquares, int nLookouts, Building enemy, List<Building> keeps, int mapSize,
            byte[] buildForbidBase, byte[] walkBlock, List<int> courtyardSeeds,
            Func<int, int, E.LogicDebugInfo> read, IList<TeamEnclosure> innerRings, int minTowerSpacing,
            List<int[]> haulGateTargets = null)
        {
            int tiles = win.W * win.H;
            var res = new MinCutPlacementResult
            {
                GateCutC1 = new byte[tiles],
                GateCutBelt = new byte[tiles],
                GateLocal = new byte[tiles],
                GateAprons = new byte[tiles],
                TowerCells = new byte[tiles],
                TowerWrapWall = new byte[tiles],
                TowerWrapCrenel = new byte[tiles],
                LookoutAdj = new byte[tiles],
                StairMasonry = new byte[tiles],
                StairReserve = new byte[tiles]
            };
            if (builtCount <= 0) return res;

            var builtMask = new byte[tiles];
            for (int k = 0; k < builtCount; k++) builtMask[builtWall[k]] = 1;

            // 1. Place aligned gates on contour tiles (deterministic Score, X, Y tie-break, 0 inner gate-outlet obstruction).
            //    Haul-corridor crossings (active Quarry/OxTether/IronMine -> Stockpile) are placed first, preferring wide
            //    7x7 gates (146/147) with 5x5 (144/145) + Pass 1 relaxation fallback so outer rings never wall off ox lanes.
            int relaxedBlockMask = NaturalBarrierMask | Cliff | MarshFlag | Ford | FarmPlotFlag | PlannedMoatFlag | WetMoatFlag;
            Action<int, int, int, int, int> commitGate = (gx, gy, nx, ny, mapper) =>
            {
                res.Gates.Add(new Site { X = gx, Y = gy, Mapper = mapper, OutX = nx, OutY = ny });
                int half = GateHalfExtent(mapper);
                int px = -ny, py = nx;
                for (int fwd = -half; fwd <= half; fwd++)
                    for (int lat = -half; lat <= half; lat++)
                        SetLocalBit(res.GateCutC1, gx + nx * fwd + px * lat, gy + ny * fwd + py * lat, win);
                for (int fwd = -half; fwd <= half + 5; fwd++)
                    for (int lat = -half; lat <= half; lat++)
                        SetLocalBit(res.GateCutBelt, gx + nx * fwd + px * lat, gy + ny * fwd + py * lat, win);
                for (int fwd = -(half + 1); fwd <= half + 8; fwd++)
                    for (int lat = -(half + 1); lat <= half + 1; lat++)
                        SetLocalBit(res.GateLocal, gx + nx * fwd + px * lat, gy + ny * fwd + py * lat, win);
                for (int fwd = -(half + 3); fwd <= half + 8; fwd++)
                    for (int lat = -half; lat <= half; lat++)
                        SetLocalBit(res.GateAprons, gx + nx * fwd + px * lat, gy + ny * fwd + py * lat, win);
            };

            Func<int, int, int, int, bool, bool, int, int, bool> tryPlaceGateTarget =
                (tx, ty, prodX, prodY, useLarge, relaxedPass, maxSearchDist, minSpacing) =>
            {
                int half = useLarge ? 3 : 2;
                int maxHeightDelta = relaxedPass ? 4 : 0;
                int fwdLo = relaxedPass ? -(half + 1) : -(half + 3);
                int fwdHi = relaxedPass ? (half + 4) : (half + 8);
                int probeIn = relaxedPass ? (half + 1) : (half + 2);
                int probeOut = relaxedPass ? (half + 2) : (half + 3);
                bool prodOutside = false;
                if (prodX >= 0)
                {
                    int pLi = LocalIndex(prodX, prodY, win);
                    prodOutside = pLi < 0 || interiorMask[pLi] == 0;
                }
                int bestWx = -1, bestWy = -1, bestNx = 0, bestNy = 0, bestScore = int.MaxValue;
                for (int k = 0; k < builtCount; k++)
                {
                    int wi = builtWall[k];
                    int wx = win.X0 + (wi % win.W), wy = win.Y0 + (wi / win.W);
                    if (maxSearchDist > 0 && Distance(wx, wy, tx, ty) > maxSearchDist) continue;
                    bool tooClose = false;
                    for (int g = 0; g < res.Gates.Count; g++)
                    {
                        int reqSpace = Math.Max(minSpacing, half + GateHalfExtent(res.Gates[g].Mapper) + 3);
                        if (Distance(wx, wy, res.Gates[g].X, res.Gates[g].Y) < reqSpace) { tooClose = true; break; }
                    }
                    if (tooClose) continue;
                    int nx, ny; scratch.OutwardNormal(win.W, win.H, wi, interiorMask, out nx, out ny);
                    if (nx == 0 && ny == 0) continue;
                    if (prodX >= 0 && prodOutside && nx * (prodX - wx) + ny * (prodY - wy) <= 0) continue;
                    int inIdx = LocalIndex(wx - nx * probeIn, wy - ny * probeIn, win);
                    int outIdx = LocalIndex(wx + nx * probeOut, wy + ny * probeOut, win);
                    if (inIdx < 0 || outIdx < 0 ||
                        (scratch.TerrainFlags[inIdx] & CastlePlanScratch.FlagConn) == 0 ||
                        (scratch.TerrainFlags[outIdx] & CastlePlanScratch.FlagConn) == 0 ||
                        interiorMask[inIdx] == 0 || interiorMask[outIdx] != 0)
                        continue;

                    int px = -ny, py = nx;
                    int gateHeight = read(wx, wy).default_height_layer;
                    bool gOk = true;
                    for (int fwd = -half; fwd <= half && gOk; fwd++)
                    {
                        for (int lat = -half; lat <= half; lat++)
                        {
                            int gx = wx + nx * fwd + px * lat, gy = wy + ny * fwd + py * lat;
                            int gi = LocalIndex(gx, gy, win);
                            if (gi < 0 || walkBlock[gi] != 0 || res.GateCutC1[gi] != 0 || !WithinWallRadiusCap(gx, gy, keeps, mapSize))
                            { gOk = false; break; }
                            var gTile = read(gx, gy);
                            if (!relaxedPass)
                            {
                                if ((scratch.TerrainFlags[gi] & CastlePlanScratch.FlagBuildableWall) == 0)
                                { gOk = false; break; }
                            }
                            else
                            {
                                if ((scratch.TerrainFlags[gi] & CastlePlanScratch.FlagConn) == 0 ||
                                    (scratch.TerrainFlags[gi] & (CastlePlanScratch.FlagBarrier | CastlePlanScratch.FlagResource)) != 0 ||
                                    gTile.structure_layer != 0 || Wall(gTile) ||
                                    (gTile.logic_layer & relaxedBlockMask) != 0)
                                { gOk = false; break; }
                            }
                            if (Math.Abs(gTile.default_height_layer - gateHeight) > maxHeightDelta) { gOk = false; break; }
                            if (innerRings != null)
                            {
                                for (int r = 0; r < innerRings.Count; r++)
                                    if (innerRings[r] != null && innerRings[r].BlocksGateOutlet(gx, gy, true)) { gOk = false; break; }
                            }
                        }
                    }
                    if (!gOk) continue;

                    int effFwdHi = fwdHi;
                    if (prodX >= 0)
                    {
                        int distToProd = Math.Max(1, Distance(wx, wy, prodX, prodY));
                        effFwdHi = Math.Min(fwdHi, Math.Max(half + 2, distToProd - 3));
                    }
                    for (int fwd = fwdLo; fwd <= effFwdHi && gOk; fwd++)
                    {
                        for (int lat = -1; lat <= 1; lat++)
                        {
                            int gx = wx + nx * fwd + px * lat, gy = wy + ny * fwd + py * lat;
                            int gi = LocalIndex(gx, gy, win);
                            if (gi < 0 || (scratch.TerrainFlags[gi] & CastlePlanScratch.FlagConn) == 0 || walkBlock[gi] != 0)
                            { gOk = false; break; }
                            if ((fwd < -half || fwd > half) && builtMask[gi] != 0) { gOk = false; break; }
                        }
                    }
                    if (!gOk) continue;

                    int score = Distance(wx, wy, tx, ty);
                    if (bestWx < 0 || CastlePlanScratch.DeterministicCompare(score, wx, wy, 0, bestScore, bestWx, bestWy, 0) < 0)
                    {
                        bestScore = score; bestWx = wx; bestWy = wy; bestNx = nx; bestNy = ny;
                    }
                }
                if (bestWx < 0) return false;
                int mapper = bestNx != 0
                    ? (useLarge ? LargeGateEWMapper : 145)
                    : (useLarge ? LargeGateNSMapper : 144);
                commitGate(bestWx, bestWy, bestNx, bestNy, mapper);
                return true;
            };

            if (haulGateTargets != null && haulGateTargets.Count > 0)
            {
                for (int hi = 0; hi < haulGateTargets.Count; hi++)
                {
                    int tx = haulGateTargets[hi][0], ty = haulGateTargets[hi][1];
                    int prodX = haulGateTargets[hi].Length >= 4 ? haulGateTargets[hi][2] : tx;
                    int prodY = haulGateTargets[hi].Length >= 4 ? haulGateTargets[hi][3] : ty;
                    int pLi = LocalIndex(prodX, prodY, win);
                    bool prodOutside = pLi < 0 || interiorMask[pLi] == 0;
                    bool alreadyCovered = false;
                    for (int g = 0; g < res.Gates.Count; g++)
                    {
                        var eg = res.Gates[g];
                        if (Distance(eg.X, eg.Y, tx, ty) <= 12 &&
                            (!prodOutside || eg.OutX * (prodX - eg.X) + eg.OutY * (prodY - eg.Y) > 0))
                        { alreadyCovered = true; break; }
                    }
                    if (alreadyCovered) continue;
                    if (!tryPlaceGateTarget(tx, ty, prodX, prodY, true, false, 18, 10) &&
                        !tryPlaceGateTarget(tx, ty, prodX, prodY, true, true, 18, 10) &&
                        !tryPlaceGateTarget(tx, ty, prodX, prodY, false, false, 22, 10))
                        tryPlaceGateTarget(tx, ty, prodX, prodY, false, true, 22, 10);
                }
            }

            int preStdGateCount = res.Gates.Count;
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1 && res.Gates.Count > preStdGateCount) break;
                for (int tg = 0; tg < targetGates.Count; tg++)
                    tryPlaceGateTarget(targetGates[tg][0], targetGates[tg][1], -1, -1, false, pass == 1, 0, 12);
            }

            // 2. Single courtyard reachability BFS for O(1) stair ground-landing verification.
            var courtyardDist = new int[tiles];
            for (int i = 0; i < tiles; i++) courtyardDist[i] = -1;
            int qh = 0, qt = 0;
            for (int s = 0; s < courtyardSeeds.Count; s++)
            {
                int seedIdx = courtyardSeeds[s];
                if (seedIdx < 0 || seedIdx >= tiles) continue;
                int sx = seedIdx % win.W, sy = seedIdx / win.W;
                for (int dy = -1; dy <= 1; dy++)
                {
                    int ny = sy + dy; if (ny < 0 || ny >= win.H) continue;
                    int ro = ny * win.W;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = sx + dx; if (nx < 0 || nx >= win.W) continue;
                        int si = ro + nx;
                        if (courtyardDist[si] == -1 && (scratch.TerrainFlags[si] & CastlePlanScratch.FlagConn) != 0 &&
                            walkBlock[si] == 0 && (builtMask[si] == 0 || res.GateCutC1[si] != 0))
                        {
                            courtyardDist[si] = 0;
                            scratch.BfsQueue[qt++] = si;
                        }
                    }
                }
            }
            while (qh < qt)
            {
                int u = scratch.BfsQueue[qh++];
                int nd = courtyardDist[u] + 1;
                int lx = u % win.W, ly = u / win.W;
                for (int dir = 0; dir < 4; dir++)
                {
                    int ni = dir == 0 ? (lx > 0 ? u - 1 : -1) : dir == 1 ? (lx < win.W - 1 ? u + 1 : -1) :
                        dir == 2 ? (ly > 0 ? u - win.W : -1) : (ly < win.H - 1 ? u + win.W : -1);
                    if (ni < 0 || courtyardDist[ni] != -1) continue;
                    if ((scratch.TerrainFlags[ni] & CastlePlanScratch.FlagConn) == 0) continue;
                    if (walkBlock[ni] != 0 || (builtMask[ni] != 0 && res.GateCutC1[ni] == 0)) continue;
                    courtyardDist[ni] = nd;
                    scratch.BfsQueue[qt++] = ni;
                }
            }

            // 3. Place +2 projecting towers (Square 113 + Lookout 110) with verified TeamEnclosure:502-520 stairs.
            var localForbid = new byte[tiles];
            for (int i = 0; i < tiles; i++)
                if (buildForbidBase[i] != 0 || res.GateCutC1[i] != 0 || res.GateAprons[i] != 0) localForbid[i] = 1;

            // Sort contour tiles deterministically by (Distance to enemy, X, Y).
            var wallSorted = new int[builtCount];
            Array.Copy(builtWall, wallSorted, builtCount);
            Array.Sort(wallSorted, (a, b) =>
            {
                int ax = win.X0 + (a % win.W), ay = win.Y0 + (a / win.W);
                int bx = win.X0 + (b % win.W), by = win.Y0 + (b / win.W);
                int da = enemy != null ? Distance(ax, ay, enemy.X, enemy.Y) : 0;
                int db = enemy != null ? Distance(bx, by, enemy.X, enemy.Y) : 0;
                return CastlePlanScratch.DeterministicCompare(da, ax, ay, 0, db, bx, by, 0);
            });

            Action<int, int> tryPlaceTower = (mapper, spacing) =>
            {
                int lo, hi; ProjectingTowerFootprintBounds(mapper, out lo, out hi);
                for (int k = 0; k < wallSorted.Length; k++)
                {
                    int wi = wallSorted[k];
                    int wx = win.X0 + (wi % win.W), wy = win.Y0 + (wi / win.W);
                    bool nearGate = false;
                    for (int g = 0; g < res.Gates.Count; g++)
                        if (Distance(wx, wy, res.Gates[g].X, res.Gates[g].Y) < 8) { nearGate = true; break; }
                    if (nearGate) continue;

                    int nx, ny; scratch.OutwardNormal(win.W, win.H, wi, interiorMask, out nx, out ny);
                    int cx, cy; ComputeProjectingTowerCursor(wx, wy, nx, ny, mapper, out cx, out cy);
                    bool nearTower = false;
                    for (int t = 0; t < res.Towers.Count; t++)
                        if (Distance(cx, cy, res.Towers[t].X, res.Towers[t].Y) < spacing) { nearTower = true; break; }
                    if (nearTower) continue;

                    bool fpOk = true;
                    for (int dy = lo; dy <= hi && fpOk; dy++)
                    {
                        for (int dx = lo; dx <= hi; dx++)
                        {
                            int tx = cx + dx, ty = cy + dy;
                            int ti = LocalIndex(tx, ty, win);
                            if (ti < 0 || localForbid[ti] != 0 ||
                                (scratch.TerrainFlags[ti] & CastlePlanScratch.FlagBuildableWall) == 0 ||
                                (scratch.TerrainFlags[ti] & CastlePlanScratch.FlagMineralNear) != 0 ||
                                !WithinWallRadiusCap(tx, ty, keeps, mapSize))
                            { fpOk = false; break; }
                            if (innerRings != null)
                            {
                                for (int r = 0; r < innerRings.Count; r++)
                                    if (innerRings[r] != null && innerRings[r].BlocksGateOutlet(tx, ty, true)) { fpOk = false; break; }
                            }
                        }
                    }
                    if (!fpOk) continue;

                    var post = new Site { X = cx, Y = cy, Mapper = mapper, OutX = nx, OutY = ny, BeltRole = CastlePlanScratch.RoleTower };
                    // Temporarily mark footprint in localForbid for stair collision check
                    for (int dy = lo; dy <= hi; dy++)
                        for (int dx = lo; dx <= hi; dx++)
                            localForbid[LocalIndex(cx + dx, cy + dy, win)] = 1;

                    Site accessWall, stair; int footX, footY;
                    List<int> stairM, stairR;
                    bool stairOk = TryPlaceMinCutVerifiedStair(scratch, win, post, interiorMask, nx, ny,
                        localForbid, courtyardDist, out accessWall, out stair, out footX, out footY, out stairM, out stairR);
                    if (!stairOk)
                    {
                        for (int dy = lo; dy <= hi; dy++)
                            for (int dx = lo; dx <= hi; dx++)
                                localForbid[LocalIndex(cx + dx, cy + dy, win)] = 0;
                        continue;
                    }

                    res.Towers.Add(post);
                    res.AccessWalls.Add(accessWall);
                    res.Stairs.Add(stair);
                    for (int dy = lo; dy <= hi; dy++)
                        for (int dx = lo; dx <= hi; dx++)
                            res.TowerCells[LocalIndex(cx + dx, cy + dy, win)] = 1;
                    for (int i = 0; i < stairM.Count; i++) res.StairMasonry[stairM[i]] = 1;
                    for (int i = 0; i < stairR.Count; i++) { res.StairReserve[stairR[i]] = 1; localForbid[stairR[i]] = 1; }

                    // Mark tower exterior wraps using exact [lo..hi] footprint bounds
                    // (symmetric around 3x3 Lookout [-1..1] AND asymmetric 6x6 Square/Round Tower [-3..2]),
                    // gated by WithinWallRadiusCap so 400x400 maps never emit belt masonry past dx=73!
                    for (int dy = lo - 3; dy <= hi + 3; dy++)
                    {
                        int gy = dy < lo ? lo - dy : (dy > hi ? dy - hi : 0);
                        for (int dx = lo - 3; dx <= hi + 3; dx++)
                        {
                            int gx = dx < lo ? lo - dx : (dx > hi ? dx - hi : 0);
                            int dist = gx > gy ? gx : gy;
                            if (dist < 1 || dist > 3) continue;
                            int tx = cx + dx, ty = cy + dy;
                            int ti = LocalIndex(tx, ty, win);
                            if (ti < 0 || interiorMask[ti] != 0 ||
                                (scratch.TerrainFlags[ti] & CastlePlanScratch.FlagBarrier) != 0 ||
                                (scratch.TerrainFlags[ti] & CastlePlanScratch.FlagBuildableWall) == 0 ||
                                res.GateCutBelt[ti] != 0 ||
                                !WithinWallRadiusCap(tx, ty, keeps, mapSize))
                                continue;
                            if (dist <= 2)
                                res.TowerWrapWall[ti] = 1;
                            else if (mapper != 110)
                                res.TowerWrapCrenel[ti] = 1;
                        }
                    }
                    if (mapper == 110)
                    {
                        // DE 2.8.2 calibration (b1cba4cf): CRENAL=26 refused directly adjacent to Lookout Tower (110).
                        for (int dy = lo - 1; dy <= hi + 1; dy++)
                            for (int dx = lo - 1; dx <= hi + 1; dx++)
                                SetLocalBit(res.LookoutAdj, cx + dx, cy + dy, win);
                    }
                    return;
                }
            };

            for (int i = 0; i < nSquares; i++) tryPlaceTower(113, minTowerSpacing);
            for (int i = 0; i < nLookouts; i++) tryPlaceTower(110, minTowerSpacing);
            if (res.Towers.Count < 3 && minTowerSpacing > 10)
            {
                for (int i = res.Towers.Count; i < 3; i++) tryPlaceTower(110, 10);
            }
            return res;
        }

        // Phase 4 (Owner Decision 5A): Reserve up to 240 fertile oasis tiles on lush maps (>= 35% oasis)
        // strictly disjoint from pads, lanes, stairs, walls/work banks, divider exclusions, minerals, and moats.
        // Marks selected tiles in scratch.GlobalForbidMoat BEFORE atomic 3x3 flush moat finalization!
        private static void ReserveLushInnerFarmTiles(CastlePlanScratch scratch, MinCutWindow win,
            List<Building> keeps, byte[] ringInterior, byte[] r1IntExclude, byte[] farmForbid,
            byte[] innerFarmMaskOut, HashSet<int> innerFarmKeysOut)
        {
            if (!win.LushMap || keeps == null || keeps.Count == 0) return;
            var cands = new List<long>();
            for (int ly = 2; ly < win.H - 2; ly++)
            {
                int wy = win.Y0 + ly, ro = ly * win.W;
                for (int lx = 2; lx < win.W - 2; lx++)
                {
                    int i = ro + lx;
                    ushort tf = scratch.TerrainFlags[i];
                    if ((tf & CastlePlanScratch.FlagOasis) == 0 || (tf & CastlePlanScratch.FlagBuildableWall) == 0)
                        continue;
                    if ((tf & (CastlePlanScratch.FlagResource | CastlePlanScratch.FlagMineralNear)) != 0)
                        continue;
                    if (r1IntExclude != null && r1IntExclude[i] != 0) continue;
                    if (farmForbid != null && farmForbid[i] != 0) continue;
                    bool inRing = ringInterior != null && ringInterior[i] != 0;
                    int wx = win.X0 + lx;
                    int minDist = int.MaxValue;
                    for (int k = 0; k < keeps.Count; k++)
                    {
                        int d = Distance(wx, wy, keeps[k].X, keeps[k].Y);
                        if (d < minDist) minDist = d;
                    }
                    if (minDist < 12 || (!inRing && minDist > 85)) continue;
                    long tier = inRing ? 0L : 1L;
                    long packed = (tier << 44) | ((long)(uint)(minDist & 0x3FFF) << 28) | ((long)(uint)(wx & 0x3FFF) << 14) | (long)(uint)(wy & 0x3FFF);
                    cands.Add(packed);
                }
            }
            cands.Sort();
            int take = Math.Min(LushInnerFarmReserveTarget, cands.Count);
            for (int c = 0; c < take; c++)
            {
                long p = cands[c];
                int wx = (int)((p >> 14) & 0x3FFF), wy = (int)(p & 0x3FFF);
                int li = LocalIndex(wx, wy, win);
                if (li < 0) continue;
                if (innerFarmMaskOut != null) innerFarmMaskOut[li] = 1;
                scratch.GlobalForbidMoat[li] = 1;
                if (innerFarmKeysOut != null) innerFarmKeysOut.Add(Key(wx, wy));
            }
        }

        private static void PopulateBeltInfoFromScratch(TeamEnclosure plan, CastlePlanScratch scratch, MinCutWindow win,
            byte[] interiorMask, MinCutPlacementResult placed, byte[] dryCorridorMask, byte[] gateApronMask,
            HashSet<int> dryCorridorKeys, HashSet<int> gateApronKeys, HashSet<int> stairAisleKeys)
        {
            var belt = new WallBeltInfo();
            var flushMoat = new HashSet<int>();
            int tiles = win.W * win.H;

            // Drop any 3x3 flush moat center atomically if ANY of its 9 tiles overlaps dryCorridorMask!
            for (int ly = 1; ly < win.H - 1; ly++)
            {
                int ro = ly * win.W;
                for (int lx = 1; lx < win.W - 1; lx++)
                {
                    int ci = ro + lx;
                    if (scratch.OutDist[ci] != 2 || scratch.BeltRole[ci] != CastlePlanScratch.RoleFlushMoat) continue;
                    bool conflict = false;
                    for (int dy = -1; dy <= 1 && !conflict; dy++)
                    {
                        int r2 = (ly + dy) * win.W + lx;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int ti = r2 + dx;
                            if (dryCorridorMask[ti] != 0 || scratch.GlobalForbidMoat[ti] != 0 ||
                                placed.GateLocal[ti] != 0 || placed.GateAprons[ti] != 0)
                            { conflict = true; break; }
                        }
                    }
                    if (!conflict)
                    {
                        int wx = win.X0 + lx, wy = win.Y0 + ly;
                        belt.FlushMoatCenters.Add(Key(wx, wy));
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dx = -1; dx <= 1; dx++)
                                flushMoat.Add(Key(wx + dx, wy + dy));
                    }
                }
            }

            // Commit strict single-owner BeltRole entries (Tower > C1 > C2 > C3 > Crenel > FlushMoat).
            for (int ly = 0; ly < win.H; ly++)
            {
                int wy = win.Y0 + ly, ro = ly * win.W;
                for (int lx = 0; lx < win.W; lx++)
                {
                    int i = ro + lx;
                    int wx = win.X0 + lx;
                    int k = Key(wx, wy);
                    if (placed.LookoutAdj[i] != 0) belt.LookoutAdjacentTiles.Add(k);
                    if (dryCorridorMask[i] != 0) { dryCorridorKeys.Add(k); plan.reserved.Add(k); }
                    if (gateApronMask[i] != 0) { gateApronKeys.Add(k); plan.reserved.Add(k); }
                    if (placed.StairReserve[i] != 0) { stairAisleKeys.Add(k); plan.reserved.Add(k); }

                    byte role = scratch.BeltRole[i];
                    if (role == CastlePlanScratch.RoleTower)
                    {
                        belt.RoleByKey[k] = role;
                        belt.TowerTiles.Add(k);
                        belt.MasonryTiles.Add(k);
                        plan.reserved.Add(k);
                    }
                    else if (role == CastlePlanScratch.RoleCourse1)
                    {
                        int nx, ny; scratch.OutwardNormal(win.W, win.H, i, interiorMask, out nx, out ny);
                        belt.RoleByKey[k] = role;
                        belt.Course1Tiles.Add(k);
                        belt.MasonryTiles.Add(k);
                        belt.Course1Sites.Add(new Site { X = wx, Y = wy, Mapper = 25, OutX = nx, OutY = ny, BeltRole = role });
                        plan.reserved.Add(k);
                    }
                    else if (role == CastlePlanScratch.RoleCourse2)
                    {
                        belt.RoleByKey[k] = role;
                        belt.Course2Tiles.Add(k);
                        belt.MasonryTiles.Add(k);
                        belt.Course2Sites.Add(new Site { X = wx, Y = wy, Mapper = 25, BeltRole = role });
                        plan.reserved.Add(k);
                    }
                    else if (role == CastlePlanScratch.RoleCourse3)
                    {
                        belt.RoleByKey[k] = role;
                        belt.Course3Tiles.Add(k);
                        belt.MasonryTiles.Add(k);
                        belt.Course3Sites.Add(new Site { X = wx, Y = wy, Mapper = 25, BeltRole = role });
                        plan.reserved.Add(k);
                    }
                    else if (role == CastlePlanScratch.RoleCrenel)
                    {
                        belt.RoleByKey[k] = role;
                        belt.CrenelTiles.Add(k);
                        belt.MasonryTiles.Add(k);
                        belt.CrenelSites.Add(new Site { X = wx, Y = wy, Mapper = CrenelMapper, BeltRole = role });
                        plan.reserved.Add(k);
                    }
                }
            }

            foreach (int mk in flushMoat)
            {
                if (!belt.RoleByKey.ContainsKey(mk))
                {
                    belt.RoleByKey[mk] = CastlePlanScratch.RoleFlushMoat;
                    belt.FlushMoatTiles.Add(mk);
                    plan.reserved.Add(mk);
                }
            }
            plan.BeltInfo = belt;
            plan.flushMoatBelt = new HashSet<int>(belt.FlushMoatTiles);
        }

        private static void LockInteriorMetadata(TeamEnclosure plan, CastlePlanScratch scratch, MinCutWindow win, byte[] interiorMask)
        {
            int minLx = win.W, maxLx = -1, minLy = win.H, maxLy = -1;
            for (int ly = 0; ly < win.H; ly++)
            {
                int ro = ly * win.W;
                for (int lx = 0; lx < win.W; lx++)
                {
                    if (interiorMask[ro + lx] != 0)
                    {
                        if (lx < minLx) minLx = lx;
                        if (lx > maxLx) maxLx = lx;
                        if (ly < minLy) minLy = ly;
                        if (ly > maxLy) maxLy = ly;
                    }
                }
            }
            if (maxLx < minLx || maxLy < minLy) return;
            plan.boundary = new Bounds { L = win.X0 + minLx, R = win.X0 + maxLx, T = win.Y0 + minLy, B = win.Y0 + maxLy };

            scratch.ComputeInteriorMarginDist(win.W, win.H, interiorMask, scratch.WorkMask);
            int bw = maxLx - minLx + 1, bh = maxLy - minLy + 1;
            var dist = new byte[bw * bh];
            for (int dy = 0; dy < bh; dy++)
            {
                int srcOff = (minLy + dy) * win.W + minLx;
                Buffer.BlockCopy(scratch.WorkMask, srcOff, dist, dy * bw, bw);
            }
            plan.interiorX0 = win.X0 + minLx;
            plan.interiorY0 = win.Y0 + minLy;
            plan.interiorW = bw;
            plan.interiorH = bh;
            plan.interiorDist = dist;
        }

        // Phase 2 Minimal Ring 2 Manufacturing Enclosure + 3x3 Inter-Ring Lanes:
        //   - Reserves 12 5x5 manufacturing pads/lord off R1 U R1_Belt + 2 inside open Voronoi r3_dom.
        //   - Solves 2x2 Dinic (alpha=0) using zero-alloc CastlePlanScratch.
        //   - Places aligned gates + 3-5 +2 projecting towers with verified TeamEnclosure:502-520 stairs.
        //   - Verifies & locks 3x3 dry access lanes on exact all_masonry (zero gate-outlet obstruction).
        //   - Locks single-owner wall belt (d=0 C1, d=1 C2, d=2 C3 flush w/ +2 tower wraps, d=3 CRENAL=26, d=4..6 flush moat).
        public static TeamEnclosure PlanRing2(List<Building> keeps, Building enemy, IList<Building> buildings,
            Func<int, int, E.LogicDebugInfo> read, TeamEnclosure ring1, CastlePlanScratch scratch = null, int mapSize = 800)
        {
            if (keeps == null || keeps.Count == 0 || enemy == null || buildings == null || read == null || ring1 == null)
                return null;
            if (keeps.Count >= 2)
            {
                var unionR2 = PlanAlliedUnionRing2(keeps, enemy, buildings, read, new[] { ring1 }, scratch, mapSize);
                if (unionR2 != null) return unionR2;
            }
            var sw = Stopwatch.StartNew();
            if (scratch == null) scratch = new CastlePlanScratch();

            List<Building> enemies; HashSet<int> owners; int r3Max;
            var win = LoadScratchTerrain(scratch, keeps, enemy, buildings, read, mapSize, out enemies, out owners, out r3Max);
            int tiles = win.W * win.H;

            // Identify open (non-barrier) edges of Voronoi r3_dom (margin 9 for R2 pads, margin 6 for r2_dom)
            var r3Dom = new byte[tiles];
            Buffer.BlockCopy(scratch.DomainMask, 0, r3Dom, 0, tiles);
            var r3OpenEdge = new byte[tiles];
            for (int ly = 1; ly < win.H - 1; ly++)
            {
                int ro = ly * win.W;
                for (int lx = 1; lx < win.W - 1; lx++)
                {
                    int i = ro + lx;
                    if (r3Dom[i] == 0) continue;
                    if ((r3Dom[i - 1] == 0 && (scratch.TerrainFlags[i - 1] & CastlePlanScratch.FlagBarrier) == 0) ||
                        (r3Dom[i + 1] == 0 && (scratch.TerrainFlags[i + 1] & CastlePlanScratch.FlagBarrier) == 0) ||
                        (r3Dom[i - win.W] == 0 && (scratch.TerrainFlags[i - win.W] & CastlePlanScratch.FlagBarrier) == 0) ||
                        (r3Dom[i + win.W] == 0 && (scratch.TerrainFlags[i + win.W] & CastlePlanScratch.FlagBarrier) == 0))
                        r3OpenEdge[i] = 1;
                }
            }
            var r3OpenMargin9 = new byte[tiles];
            var r3OpenMargin6 = new byte[tiles];
            scratch.DilateMask(win.W, win.H, r3OpenEdge, 9, r3OpenMargin9);
            scratch.DilateMask(win.W, win.H, r3OpenEdge, 6, r3OpenMargin6);

            // Mark R1 interior, R1 masonry, R1 outward belt, R1 stairs, R1 pads, R1 gate aprons
            var r1Int = new byte[tiles];
            var r1Masonry = new byte[tiles];
            var r1Belt = new byte[tiles];
            var r1StairM = new byte[tiles];
            var r1StairF = new byte[tiles];
            var r1Pads = new byte[tiles];
            var r1GateApr = new byte[tiles];
            MarkEnclosureIntoMasks(ring1, win, r1Int, r1Masonry, r1Belt, r1StairM, r1StairF, r1Pads, r1GateApr);
            var r1BeltPlus2 = new byte[tiles];
            scratch.DilateMask(win.W, win.H, r1Belt, 2, r1BeltPlus2);

            // Build R2 pad exclusion mask: outside r3_dom, within 9t of open r3_dom edge, R1 U R1_Belt + 2,
            // R1 stairs, straight 7t-wide R1 gate exit lanes (fwd -2..27, lat -3..3), and active quarry/iron ox corridors.
            List<int[]> unusedPreCrossings;
            var preMineralCorridor = ComputeMineralHaulCorridors(scratch, win, keeps, buildings, owners,
                null, null, 0, out unusedPreCrossings);
            var r2PadForbid = new byte[tiles];
            for (int i = 0; i < tiles; i++)
            {
                if (r3Dom[i] == 0 || r3OpenMargin9[i] != 0 || r1Int[i] != 0 ||
                    r1BeltPlus2[i] != 0 || r1StairF[i] != 0 || r1GateApr[i] != 0 ||
                    preMineralCorridor[i] != 0)
                    r2PadForbid[i] = 1;
            }
            var r1Gates = ring1.Sites.Where(s => GateMapper(s.Mapper)).ToList();
            foreach (var g in r1Gates)
            {
                int nx, ny; ring1.GateDirection(g, out nx, out ny);
                if (nx == 0 && ny == 0) continue;
                int px = -ny, py = nx;
                for (int fwd = -2; fwd <= 27; fwd++)
                    for (int lat = -3; lat <= 3; lat++)
                        SetLocalBit(r2PadForbid, g.X + nx * fwd + px * lat, g.Y + ny * fwd + py * lat, win);
            }

            // Reserve up to 12 5x5 manufacturing pads per keep strictly outside r2PadForbid.
            // Keep Ring 2 compact: fill up to 12 pads inside the compact ring around Ring 1
            // (trying oasis on lush maps inside compactMaxR before expanding outward), and only
            // expand past compactMaxR (up to extendedMaxR) while fewer than 6 pads have been placed
            // so exterior 10x10 barracks/buildings or peninsula terrain never inflate Ring 2 to 396 walls.
            const int CompactRing2MinPads = 4;
            var info = new Ring2BlueprintInfo();
            var r2PadMask = new byte[tiles];
            int minX = ring1.boundary.L - 12, maxX = ring1.boundary.R + 12;
            int minY = ring1.boundary.T - 12, maxY = ring1.boundary.B + 12;
            foreach (var keep in keeps)
            {
                int kcx = keep.X + 3, kcy = keep.Y + 3;
                int r1Half = Math.Max(
                    Math.Max(Math.Abs(ring1.boundary.L - kcx), Math.Abs(ring1.boundary.R - kcx)),
                    Math.Max(Math.Abs(ring1.boundary.T - kcy), Math.Abs(ring1.boundary.B - kcy)));
                int compactMaxR = Math.Min(36, Math.Max(30, r1Half + 14));
                int extendedMaxR = Math.Min(42, compactMaxR + 6);
                int placedForKeep = 0;
                for (int p = 0; p < 12; p++)
                {
                    int px, py;
                    bool found = FindSpiralLocalPad(scratch, win, kcx, kcy, 5, r2PadForbid,
                        16, compactMaxR, false, keeps, mapSize, out px, out py);
                    if (!found && win.LushMap)
                        found = FindSpiralLocalPad(scratch, win, kcx, kcy, 5, r2PadForbid,
                            16, compactMaxR, true, keeps, mapSize, out px, out py);
                    if (!found && placedForKeep < CompactRing2MinPads)
                    {
                        found = FindSpiralLocalPad(scratch, win, kcx, kcy, 5, r2PadForbid,
                            compactMaxR + 1, extendedMaxR, false, keeps, mapSize, out px, out py);
                        if (!found && win.LushMap)
                            found = FindSpiralLocalPad(scratch, win, kcx, kcy, 5, r2PadForbid,
                                compactMaxR + 1, extendedMaxR, true, keeps, mapSize, out px, out py);
                    }
                    if (!found) break;
                    placedForKeep++;
                    info.ManufacturingPads.Add(new CapacitySite { Purpose = "manufacturing", X = px + 2, Y = py + 2, Size = 5, TopLeftX = px, TopLeftY = py });
                    MarkLocalBox(r2PadForbid, px, py, 5, 5, 2, win);
                    MarkLocalBox(r2PadMask, px, py, 5, 5, 0, win);
                    for (int dy = 0; dy < 5; dy++)
                        for (int dx = 0; dx < 5; dx++)
                            info.ManufacturingPadTiles.Add(Key(px + dx, py + dy));
                    if (px - 8 < minX) minX = px - 8;
                    if (px + 13 > maxX) maxX = px + 13;
                    if (py - 8 < minY) minY = py - 8;
                    if (py + 13 > maxY) maxY = py + 13;
                }
            }
            if (info.ManufacturingPads.Count == 0) return null;

            // Build R2 source mask, domain mask, and protected mask (R1 U R1_masonry+2 U pads+2)
            // Keep >= 5 tiles clear inside R2 contour past R1 belt and R2 pads so 3x3 lanes & 6t tangential stairs fit!
            var r1BeltPlus5 = new byte[tiles];
            scratch.DilateMask(win.W, win.H, r1Belt, 5, r1BeltPlus5);
            Array.Clear(scratch.SourceMask, 0, tiles);
            Array.Clear(scratch.DomainMask, 0, tiles);
            Array.Clear(scratch.ProtectedMask, 0, tiles);
            for (int i = 0; i < tiles; i++)
            {
                if (r1Int[i] != 0 || (r1BeltPlus5[i] != 0 && (scratch.TerrainFlags[i] & CastlePlanScratch.FlagBarrier) == 0 &&
                    (scratch.TerrainFlags[i] & CastlePlanScratch.FlagFord) == 0))
                {
                    int wx = win.X0 + (i % win.W), wy = win.Y0 + (i / win.W);
                    if (r1Int[i] != 0 || WithinWallRadiusCap(wx, wy, keeps, mapSize))
                        scratch.SourceMask[i] = 1;
                }
            }
            foreach (var pad in info.ManufacturingPads)
            {
                for (int dy = -5; dy < 10; dy++)
                {
                    for (int dx = -5; dx < 10; dx++)
                    {
                        int gx = pad.TopLeftX + dx, gy = pad.TopLeftY + dy;
                        int li = LocalIndex(gx, gy, win);
                        if (li >= 0 && (scratch.TerrainFlags[li] & CastlePlanScratch.FlagBarrier) == 0 &&
                            (scratch.TerrainFlags[li] & CastlePlanScratch.FlagFord) == 0 &&
                            WithinWallRadiusCap(gx, gy, keeps, mapSize))
                            scratch.SourceMask[li] = 1;
                    }
                }
            }
            // Include R1 gate outlets (fwd -2..14, lat -6..6) in R2 source & protected masks so 2x2 min-cut
            // quantization and ExtractContour place R2 C1 outside BlocksGateOutlet (along -11..11, across <=4).
            foreach (var g in r1Gates)
            {
                int nx, ny; ring1.GateDirection(g, out nx, out ny);
                if (nx == 0 && ny == 0) continue;
                int px = -ny, py = nx;
                for (int fwd = -2; fwd <= 14; fwd++)
                    for (int lat = -6; lat <= 6; lat++)
                    {
                        int gx = g.X + nx * fwd + px * lat, gy = g.Y + ny * fwd + py * lat;
                        int li = LocalIndex(gx, gy, win);
                        if (li >= 0 && (scratch.TerrainFlags[li] & CastlePlanScratch.FlagBarrier) == 0 &&
                            (scratch.TerrainFlags[li] & CastlePlanScratch.FlagFord) == 0 &&
                            WithinWallRadiusCap(gx, gy, keeps, mapSize))
                        {
                            scratch.SourceMask[li] = 1;
                            if (gx - 4 < minX) minX = gx - 4;
                            if (gx + 4 > maxX) maxX = gx + 4;
                            if (gy - 4 < minY) minY = gy - 4;
                            if (gy + 4 > maxY) maxY = gy + 4;
                        }
                    }
            }
            var coreSourceMask = new byte[tiles];
            Buffer.BlockCopy(scratch.SourceMask, 0, coreSourceMask, 0, tiles);
            var srcNear12 = new byte[tiles];
            scratch.DilateMask(win.W, win.H, coreSourceMask, Ring2QuarrySourceProximity, srcNear12);
            var quarryClusters = BuildQuarryTetherClusters(buildings, owners);
            ApplyPreSolveQuarryTetherCoEnclosure(quarryClusters, scratch, win, coreSourceMask, srcNear12,
                r3Dom, keeps, mapSize, ref minX, ref maxX, ref minY, ref maxY);

            int dLx0 = Math.Max(2, minX - 6 - win.X0), dLx1 = Math.Min(win.W - 3, maxX + 6 - win.X0);
            int dLy0 = Math.Max(2, minY - 6 - win.Y0), dLy1 = Math.Min(win.H - 3, maxY + 6 - win.Y0);
            for (int ly = dLy0; ly <= dLy1; ly++)
            {
                int ro = ly * win.W;
                for (int lx = dLx0; lx <= dLx1; lx++)
                {
                    int i = ro + lx;
                    if ((scratch.TerrainFlags[i] & CastlePlanScratch.FlagBarrier) == 0 &&
                        (scratch.SourceMask[i] != 0 || (r3Dom[i] != 0 && r3OpenMargin6[i] == 0)))
                        scratch.DomainMask[i] = 1;
                }
            }

            var protSeed = new byte[tiles];
            for (int i = 0; i < tiles; i++)
                if (r1Masonry[i] != 0 || r1Pads[i] != 0 || r2PadMask[i] != 0) protSeed[i] = 1;
            scratch.DilateMask(win.W, win.H, protSeed, 2, scratch.ProtectedMask);
            for (int i = 0; i < tiles; i++)
                if (r1Int[i] != 0 || scratch.SourceMask[i] != 0) scratch.ProtectedMask[i] = 1;

            // Solve 2x2 Dinic (alpha=0) -> CleanInterior -> quarry+tether same-side enforcement -> ExtractContour (0 ford walls!)
            scratch.SolveMinCut(win.W, win.H, 2, 0, 0, win.LushMap, scratch.SourceMask, scratch.DomainMask, scratch.R2Mask);
            var keepSeeds = new int[keeps.Count];
            int seedCount = 0;
            for (int k = 0; k < keeps.Count; k++)
            {
                int sx = (ring1.Ring1Info != null && ring1.Ring1Info.CourtyardSeedX >= 0 && k == 0) ? ring1.Ring1Info.CourtyardSeedX : keeps[k].X + 3;
                int sy = (ring1.Ring1Info != null && ring1.Ring1Info.CourtyardSeedY >= 0 && k == 0) ? ring1.Ring1Info.CourtyardSeedY : keeps[k].Y + 3;
                int si = LocalIndex(sx, sy, win);
                if (si >= 0) keepSeeds[seedCount++] = si;
            }
            scratch.CleanInterior(win.W, win.H, scratch.R2Mask, scratch.ProtectedMask, keepSeeds, seedCount);
            EnforcePostSolveQuarryTetherSameSide(quarryClusters, scratch, win, coreSourceMask, srcNear12,
                r3Dom, r3OpenMargin6, keeps, mapSize, keepSeeds, seedCount, ref minX, ref maxX, ref minY, ref maxY);

            int builtCount, naturalCount;
            scratch.ExtractContour(win.W, win.H, scratch.R2Mask, out builtCount, out naturalCount);
            if (builtCount < 8) return null;

            var builtWall = new int[builtCount];
            Array.Copy(scratch.ContourBuf, builtWall, builtCount);

            // Detect active quarry/ox-tether/iron-mine -> stockpile ox corridors crossing Ring 2 contour
            List<int[]> r2HaulCrossings;
            var r2MineralCorridor = ComputeMineralHaulCorridors(scratch, win, keeps, buildings, owners,
                scratch.R2Mask, builtWall, builtCount, out r2HaulCrossings);

            // Place R2 gates aligned to R1 gates + wide haul gates on active quarry/iron corridors + 3-5 +2 projecting towers with verified stairs
            var gateTargets = new List<int[]>();
            foreach (var g in r1Gates)
            {
                int nx, ny; ring1.GateDirection(g, out nx, out ny);
                if (nx != 0 || ny != 0) gateTargets.Add(new[] { g.X + nx * 24, g.Y + ny * 24 });
            }
            if (gateTargets.Count < 2)
            {
                gateTargets.Add(new[] { enemy.X, enemy.Y });
                gateTargets.Add(new[] { keeps[0].X - (enemy.X - keeps[0].X), keeps[0].Y - (enemy.Y - keeps[0].Y) });
            }

            var walkBlock = new byte[tiles];
            var buildForbid = new byte[tiles];
            var r2PadDil1 = new byte[tiles];
            var r1BeltDil1 = new byte[tiles];
            scratch.DilateMask(win.W, win.H, r2PadMask, 1, r2PadDil1);
            scratch.DilateMask(win.W, win.H, r1Belt, 1, r1BeltDil1);
            for (int i = 0; i < tiles; i++)
            {
                if (r1Masonry[i] != 0 || r1StairM[i] != 0 || r1Pads[i] != 0 || r2PadMask[i] != 0) walkBlock[i] = 1;
                if (walkBlock[i] != 0 || r1StairF[i] != 0 || r1GateApr[i] != 0 || r1Int[i] != 0 ||
                    r1BeltDil1[i] != 0 || r2PadDil1[i] != 0) buildForbid[i] = 1;
            }

            var cSeeds = new List<int>();
            foreach (var g in r1Gates)
            {
                int nx, ny; ring1.GateDirection(g, out nx, out ny);
                int si = LocalIndex(g.X + nx * 5, g.Y + ny * 5, win);
                if (si >= 0) cSeeds.Add(si);
            }
            if (cSeeds.Count == 0 && seedCount > 0) cSeeds.Add(keepSeeds[0]);

            var placed = PlaceMinCutGatesAndTowers(scratch, win, scratch.R2Mask, builtWall, builtCount,
                gateTargets, 2, 3, enemy, keeps, mapSize, buildForbid, walkBlock, cSeeds, read,
                new[] { ring1 }, 14, r2HaulCrossings);
            if (placed.Gates.Count == 0) return null;

            // Compute single-owner wall belt (d=0 C1, d=1 C2, d=2 C3 flush w/ +2 wraps, d=3 CRENAL=26, 0-gap flush moat)
            var forbidMasonry = new byte[tiles];
            for (int i = 0; i < tiles; i++)
            {
                int wx = win.X0 + (i % win.W), wy = win.Y0 + (i / win.W);
                bool baseForbid = r1Masonry[i] != 0 || r1Pads[i] != 0 || r2PadMask[i] != 0 ||
                    r1StairM[i] != 0 || placed.StairMasonry[i] != 0;
                if (baseForbid || !WithinWallRadiusCap(wx, wy, keeps, mapSize))
                    forbidMasonry[i] = 1;
                if (baseForbid || r1StairF[i] != 0 || placed.StairReserve[i] != 0 ||
                    r1GateApr[i] != 0 || placed.GateAprons[i] != 0 || r2MineralCorridor[i] != 0 ||
                    (scratch.TerrainFlags[i] & CastlePlanScratch.FlagResource) != 0)
                    scratch.GlobalForbidMoat[i] = 1;
            }

            int c1Cnt, c2Cnt, c3Cnt, crenelCnt, flushMoatCenters;
            scratch.ComputeSingleOwnerWallBelt(win.W, win.H, scratch.R2Mask, builtWall, builtCount,
                placed.GateCutC1, placed.GateCutBelt, placed.GateLocal,
                placed.TowerCells, placed.TowerWrapWall, placed.TowerWrapCrenel, placed.LookoutAdj,
                forbidMasonry, win.LushMap,
                out c1Cnt, out c2Cnt, out c3Cnt, out crenelCnt, out flushMoatCenters);

            // Trace & verify exact 3x3 dry access lanes on exact all_masonry (ZERO gate subtraction!)
            var obsExact = new byte[tiles];
            for (int i = 0; i < tiles; i++)
            {
                byte br = scratch.BeltRole[i];
                bool isR2Masonry = br == CastlePlanScratch.RoleTower || br == CastlePlanScratch.RoleCourse1 ||
                    br == CastlePlanScratch.RoleCourse2 || br == CastlePlanScratch.RoleCourse3 || br == CastlePlanScratch.RoleCrenel;
                if (r1Masonry[i] != 0 || isR2Masonry || r1StairM[i] != 0 || placed.StairMasonry[i] != 0 ||
                    r1Pads[i] != 0 || r2PadMask[i] != 0)
                    obsExact[i] = 1;
            }
            scratch.BuildClearanceMask(win.W, win.H, obsExact, 1, scratch.ClearMask);

            var dryCorridor = new byte[tiles];
            for (int i = 0; i < tiles; i++)
                if ((placed.GateLocal[i] != 0 || r2MineralCorridor[i] != 0) && obsExact[i] == 0) dryCorridor[i] = 1;

            int failedRoutes = 0;
            Action<int> lockPath = pathLen =>
            {
                for (int p = 0; p < pathLen; p++)
                {
                    int pi = scratch.PathBuf[p];
                    int plx = pi % win.W, ply = pi / win.W;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int ny = ply + dy; if (ny < 0 || ny >= win.H) continue;
                        int ro = ny * win.W;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = plx + dx;
                            if (nx >= 0 && nx < win.W && obsExact[ro + nx] == 0) dryCorridor[ro + nx] = 1;
                        }
                    }
                }
            };

            var r2GoalX = new int[placed.Gates.Count];
            var r2GoalY = new int[placed.Gates.Count];
            for (int g = 0; g < placed.Gates.Count; g++) { r2GoalX[g] = placed.Gates[g].X - win.X0; r2GoalY[g] = placed.Gates[g].Y - win.Y0; }
            var oneGoalX = new int[1]; var oneGoalY = new int[1];

            foreach (var g in r1Gates)
            {
                int nx, ny; ring1.GateDirection(g, out nx, out ny);
                int pathLen;
                bool ok = scratch.BfsShortestPathClear(win.W, win.H, g.X - win.X0, g.Y - win.Y0,
                    r2GoalX, r2GoalY, placed.Gates.Count, scratch.ClearMask, out pathLen);
                if (!ok && (nx != 0 || ny != 0))
                    ok = scratch.BfsShortestPathClear(win.W, win.H, g.X + nx * 3 - win.X0, g.Y + ny * 3 - win.Y0,
                        r2GoalX, r2GoalY, placed.Gates.Count, scratch.ClearMask, out pathLen);
                if (ok) lockPath(pathLen);
                else failedRoutes++;
            }
            foreach (var g in placed.Gates)
            {
                oneGoalX[0] = g.X + g.OutX * 9 - win.X0;
                oneGoalY[0] = g.Y + g.OutY * 9 - win.Y0;
                int pathLen;
                bool ok = scratch.BfsShortestPathClear(win.W, win.H, g.X - win.X0, g.Y - win.Y0,
                    oneGoalX, oneGoalY, 1, scratch.ClearMask, out pathLen);
                if (!ok && (g.OutX != 0 || g.OutY != 0))
                    ok = scratch.BfsShortestPathClear(win.W, win.H, g.X + g.OutX * 3 - win.X0, g.Y + g.OutY * 3 - win.Y0,
                        oneGoalX, oneGoalY, 1, scratch.ClearMask, out pathLen);
                if (!ok && (g.OutX != 0 || g.OutY != 0))
                {
                    oneGoalX[0] = g.X + g.OutX * 6 - win.X0;
                    oneGoalY[0] = g.Y + g.OutY * 6 - win.Y0;
                    ok = scratch.BfsShortestPathClear(win.W, win.H, g.X - win.X0, g.Y - win.Y0,
                        oneGoalX, oneGoalY, 1, scratch.ClearMask, out pathLen);
                }
                if (ok) lockPath(pathLen);
                else failedRoutes++;
            }

            // Build final TeamEnclosure
            var plan = new TeamEnclosure(keeps);
            plan.NaturalTiles = naturalCount;
            plan.IsLushMap = win.LushMap;
            LockInteriorMetadata(plan, scratch, win, scratch.R2Mask);

            // Step H (Owner Decision 5A): Reserve up to 240 fertile farm tiles on lush maps BEFORE finalizing moats!
            if (win.LushMap)
            {
                var r2WallMasonry = new byte[tiles];
                for (int i = 0; i < tiles; i++)
                {
                    byte br = scratch.BeltRole[i];
                    if (r1Masonry[i] != 0 || br == CastlePlanScratch.RoleTower || br == CastlePlanScratch.RoleCourse1 ||
                        br == CastlePlanScratch.RoleCourse2 || br == CastlePlanScratch.RoleCourse3 || br == CastlePlanScratch.RoleCrenel)
                        r2WallMasonry[i] = 1;
                }
                var r2WorkBank = new byte[tiles];
                scratch.DilateMask(win.W, win.H, r2WallMasonry, 1, r2WorkBank);
                var farmForbid = new byte[tiles];
                for (int i = 0; i < tiles; i++)
                {
                    if (obsExact[i] != 0 || r2WorkBank[i] != 0 || dryCorridor[i] != 0 ||
                        r1GateApr[i] != 0 || placed.GateAprons[i] != 0 || placed.GateLocal[i] != 0 ||
                        r1StairF[i] != 0 || placed.StairReserve[i] != 0)
                        farmForbid[i] = 1;
                }
                ReserveLushInnerFarmTiles(scratch, win, keeps, scratch.R2Mask, r1Int, farmForbid, null, plan.InnerFarmReserve);
                if (plan.InnerFarmReserve.Count > 0 && ring1 != null)
                    ring1.ExcludeFlushMoatTiles(plan.InnerFarmReserve);
            }

            foreach (var g in placed.Gates) plan.Sites.Add(g);
            for (int i = 0; i < placed.Towers.Count; i++)
            {
                plan.Sites.Add(placed.Towers[i]);
                plan.Sites.Add(placed.AccessWalls[i]);
                plan.Sites.Add(placed.Stairs[i]);
            }

            PopulateBeltInfoFromScratch(plan, scratch, win, scratch.R2Mask, placed, dryCorridor,
                placed.GateAprons, info.DryCorridorTiles, info.GateApronTiles, info.StairAisleTiles);
            foreach (var wSite in plan.BeltInfo.Course1Sites)
                plan.Sites.Add(wSite);
            plan.DeduplicateSites();

            // Keep R2 manufacturing pads open in plan.reserved so workshops can build on their reserved pads
            plan.reserved.ExceptWith(info.ManufacturingPadTiles);
            plan.roadReserved = new HashSet<int>(plan.reserved);

            int fordWalls = 0;
            foreach (var wSite in plan.BeltInfo.Course1Sites)
            {
                int li = LocalIndex(wSite.X, wSite.Y, win);
                if (li >= 0 && (scratch.TerrainFlags[li] & CastlePlanScratch.FlagFord) != 0) fordWalls++;
            }

            sw.Stop();
            info.BuiltWallTiles = plan.BeltInfo.Course1Sites.Count;
            info.NaturalBarrierTiles = naturalCount;
            info.GateCount = placed.Gates.Count;
            info.TowerCount = placed.Towers.Count;
            info.LookoutCount = placed.Towers.Count(t => t.Mapper == 110);
            info.SquareCount = placed.Towers.Count(t => t.Mapper == 113);
            info.VerifiedStairs = placed.Stairs.Count;
            info.FordWallCount = fordWalls;
            info.FailedDryRoutes = failedRoutes;
            info.PlanElapsedMs = sw.Elapsed.TotalMilliseconds;
            plan.Ring2Info = info;
            plan.PlanStage = 2;
            return plan;
        }

        // Phase 2 Max-Area Ring 3 Weighted Min-Cut + Connected Late-Game Manufacturing Overflow:
        //   - Voronoi buildable limit (de-12, calibrated R3_max <= 73 on 400-wide / 105 on 800-wide).
        //   - 4x4 1-tile seam weighted Dinic (0 on NaturalBarrierEx, 25*open + 35*unbuild + 20*res, alpha_b=12, alpha_r=26).
        //   - Upsample -> keep component -> trim guarding R2+2 (0 walls on fords).
        //   - Connected 6x6 overflow manufacturing pads in Ring 3 interior via O(1) 28-cycle boundary-arc guard +
        //     early-exit r3_int pinch-point BFS (reproducing Back2Back (83,321) rejection so interior stays connected!).
        //   - Single-owner wall belt (d=0 C1, d=1 C2, d=2 C3, d=3 CRENAL=26, d=4..6 zero-gap flush moat).
        public static TeamEnclosure PlanRing3(List<Building> keeps, Building enemy, IList<Building> buildings,
            Func<int, int, E.LogicDebugInfo> read, TeamEnclosure ring1, TeamEnclosure ring2,
            CastlePlanScratch scratch = null, int mapSize = 800)
        {
            if (keeps == null || keeps.Count == 0 || enemy == null || buildings == null || read == null)
                return null;
            if (keeps.Count >= 2)
            {
                var r1List = ring1 != null ? (IList<TeamEnclosure>)new[] { ring1 } : null;
                var unionR3 = PlanAlliedUnionRing3(keeps, enemy, buildings, read, r1List, ring2, scratch, mapSize);
                if (unionR3 != null) return unionR3;
            }
            var sw = Stopwatch.StartNew();
            if (scratch == null) scratch = new CastlePlanScratch();

            List<Building> enemies; HashSet<int> owners; int r3Max;
            var win = LoadScratchTerrain(scratch, keeps, enemy, buildings, read, mapSize, out enemies, out owners, out r3Max);
            int tiles = win.W * win.H;

            var r1Int = new byte[tiles]; var r1Masonry = new byte[tiles]; var r1Belt = new byte[tiles];
            var r1StairM = new byte[tiles]; var r1StairF = new byte[tiles]; var r1Pads = new byte[tiles]; var r1GateApr = new byte[tiles];
            MarkEnclosureIntoMasks(ring1, win, r1Int, r1Masonry, r1Belt, r1StairM, r1StairF, r1Pads, r1GateApr);

            var r2Int = new byte[tiles]; var r2Masonry = new byte[tiles]; var r2Belt = new byte[tiles];
            var r2StairM = new byte[tiles]; var r2StairF = new byte[tiles]; var r2Pads = new byte[tiles]; var r2GateApr = new byte[tiles];
            MarkEnclosureIntoMasks(ring2, win, r2Int, r2Masonry, r2Belt, r2StairM, r2StairF, r2Pads, r2GateApr);

            // Build R3 source mask covering R2_int | dilate(R2_masonry, 4) | dilate(R2_belt, 2) (and R1 if ring2 is null)
            var innerInt = ring2 != null ? r2Int : r1Int;
            var innerMasonry = ring2 != null ? r2Masonry : r1Masonry;
            var innerBelt = ring2 != null ? r2Belt : r1Belt;

            var innerMasonryDil4 = new byte[tiles];
            var innerBeltDil2 = new byte[tiles];
            var innerMasonryDil2 = new byte[tiles];
            scratch.DilateMask(win.W, win.H, innerMasonry, 4, innerMasonryDil4);
            scratch.DilateMask(win.W, win.H, innerBelt, 2, innerBeltDil2);
            scratch.DilateMask(win.W, win.H, innerMasonry, 2, innerMasonryDil2);

            Array.Clear(scratch.SourceMask, 0, tiles);
            Array.Clear(scratch.ProtectedMask, 0, tiles);
            for (int i = 0; i < tiles; i++)
            {
                bool inSrc = innerInt[i] != 0 || r1Int[i] != 0 ||
                    ((innerMasonryDil4[i] != 0 || innerBeltDil2[i] != 0) &&
                     (scratch.TerrainFlags[i] & CastlePlanScratch.FlagBarrier) == 0 &&
                     (scratch.TerrainFlags[i] & CastlePlanScratch.FlagFord) == 0);
                if (inSrc)
                {
                    int wx = win.X0 + (i % win.W), wy = win.Y0 + (i / win.W);
                    if (WithinWallRadiusCap(wx, wy, keeps, mapSize))
                    {
                        scratch.SourceMask[i] = 1;
                        scratch.DomainMask[i] = 1;
                    }
                }
                if ((innerInt[i] != 0 || r1Int[i] != 0 || innerMasonryDil2[i] != 0) &&
                    (scratch.TerrainFlags[i] & CastlePlanScratch.FlagFord) == 0)
                    scratch.ProtectedMask[i] = 1;
            }

            var r2GatesPre = ring2 != null ? ring2.Sites.Where(s => GateMapper(s.Mapper)).ToList() : new List<Site>();
            foreach (var g in r2GatesPre)
            {
                int nx, ny; ring2.GateDirection(g, out nx, out ny);
                if (nx == 0 && ny == 0) continue;
                int px = -ny, py = nx;
                for (int fwd = -2; fwd <= 16; fwd++)
                    for (int lat = -8; lat <= 8; lat++)
                    {
                        int gx = g.X + nx * fwd + px * lat, gy = g.Y + ny * fwd + py * lat;
                        int li = LocalIndex(gx, gy, win);
                        if (li >= 0 && (scratch.TerrainFlags[li] & CastlePlanScratch.FlagBarrier) == 0 &&
                            (scratch.TerrainFlags[li] & CastlePlanScratch.FlagFord) == 0 &&
                            WithinWallRadiusCap(gx, gy, keeps, mapSize))
                        {
                            scratch.SourceMask[li] = 1;
                            scratch.DomainMask[li] = 1;
                            scratch.ProtectedMask[li] = 1;
                        }
                    }
            }

            // Solve 4x4 weighted min-cut (alphaBuild=12, alphaRes=26) -> CleanInterior guarding R2+2 -> ExtractContour (0 ford walls!)
            var fullDomMask = new byte[tiles];
            Buffer.BlockCopy(scratch.DomainMask, 0, fullDomMask, 0, tiles);
            scratch.SolveMinCut(win.W, win.H, 4, 12, 26, win.LushMap, scratch.SourceMask, scratch.DomainMask, scratch.R3Mask);
            var keepSeeds = new int[keeps.Count];
            int seedCount = 0;
            for (int k = 0; k < keeps.Count; k++)
            {
                int sx = (ring1 != null && ring1.Ring1Info != null && ring1.Ring1Info.CourtyardSeedX >= 0 && k == 0) ? ring1.Ring1Info.CourtyardSeedX : keeps[k].X + 3;
                int sy = (ring1 != null && ring1.Ring1Info != null && ring1.Ring1Info.CourtyardSeedY >= 0 && k == 0) ? ring1.Ring1Info.CourtyardSeedY : keeps[k].Y + 3;
                int si = LocalIndex(sx, sy, win);
                if (si >= 0) keepSeeds[seedCount++] = si;
            }
            scratch.CleanInterior(win.W, win.H, scratch.R3Mask, scratch.ProtectedMask, keepSeeds, seedCount);

            int builtCount, naturalCount;
            scratch.ExtractContour(win.W, win.H, scratch.R3Mask, out builtCount, out naturalCount);
            if (builtCount < 8) return null;

            // Cap PlanRing3 outer-overflow wall count on wide open maps (e.g. River Crossing 396-site bloat):
            // natural-barrier basins (e.g. Crater Lake 115 sites) stay <= MaxRing3TargetBuiltWalls untouched;
            // open-ground contours tighten DomainMask by distance band around a compact Ring 2 source
            // (and alphaBuild=0 fallback) so Ring 3 stays compact and sustainable without starving midgame troops.
            if (builtCount > MaxRing3TargetBuiltWalls)
            {
                var tightSrc = new byte[tiles];
                var tightProt = new byte[tiles];
                for (int i = 0; i < tiles; i++)
                {
                    bool inSrc = innerInt[i] != 0 || r1Int[i] != 0 ||
                        ((innerMasonryDil4[i] != 0 || innerBeltDil2[i] != 0) &&
                         (scratch.TerrainFlags[i] & CastlePlanScratch.FlagBarrier) == 0 &&
                         (scratch.TerrainFlags[i] & CastlePlanScratch.FlagFord) == 0);
                    if (inSrc)
                    {
                        int wx = win.X0 + (i % win.W), wy = win.Y0 + (i / win.W);
                        if (WithinWallRadiusCap(wx, wy, keeps, mapSize))
                            tightSrc[i] = 1;
                    }
                    if ((innerInt[i] != 0 || r1Int[i] != 0 || innerMasonryDil2[i] != 0) &&
                        (scratch.TerrainFlags[i] & CastlePlanScratch.FlagFord) == 0)
                        tightProt[i] = 1;
                }
                foreach (var g in r2GatesPre)
                {
                    int nx, ny; ring2.GateDirection(g, out nx, out ny);
                    if (nx == 0 && ny == 0) continue;
                    int px = -ny, py = nx;
                    for (int fwd = -2; fwd <= 10; fwd++)
                        for (int lat = -5; lat <= 5; lat++)
                        {
                            int gx = g.X + nx * fwd + px * lat, gy = g.Y + ny * fwd + py * lat;
                            int li = LocalIndex(gx, gy, win);
                            if (li >= 0 && (scratch.TerrainFlags[li] & CastlePlanScratch.FlagBarrier) == 0 &&
                                (scratch.TerrainFlags[li] & CastlePlanScratch.FlagFord) == 0 &&
                                WithinWallRadiusCap(gx, gy, keeps, mapSize))
                            {
                                tightSrc[li] = 1;
                                tightProt[li] = 1;
                            }
                        }
                }

                var bestR3Mask = new byte[tiles];
                Buffer.BlockCopy(scratch.R3Mask, 0, bestR3Mask, 0, tiles);
                int bestBuilt = builtCount;
                var bandMask = new byte[tiles];
                int[] bands = { 24, 16, 12, 8 };
                for (int bi = 0; bi < bands.Length && bestBuilt > MaxRing3TargetBuiltWalls; bi++)
                {
                    scratch.DilateMask(win.W, win.H, tightSrc, bands[bi], bandMask);
                    for (int i = 0; i < tiles; i++)
                    {
                        if (tightSrc[i] != 0) scratch.DomainMask[i] = 1;
                        else scratch.DomainMask[i] = (byte)((fullDomMask[i] != 0 && bandMask[i] != 0) ? 1 : 0);
                    }
                    scratch.SolveMinCut(win.W, win.H, 4, 12, 26, win.LushMap, tightSrc, scratch.DomainMask, scratch.R3Mask);
                    scratch.CleanInterior(win.W, win.H, scratch.R3Mask, tightProt, keepSeeds, seedCount);
                    int candBuilt, candNat;
                    scratch.ExtractContour(win.W, win.H, scratch.R3Mask, out candBuilt, out candNat);
                    if (candBuilt >= 8 && candBuilt < bestBuilt)
                    {
                        bestBuilt = candBuilt;
                        Buffer.BlockCopy(scratch.R3Mask, 0, bestR3Mask, 0, tiles);
                    }
                }
                Buffer.BlockCopy(bestR3Mask, 0, scratch.R3Mask, 0, tiles);
                scratch.ExtractContour(win.W, win.H, scratch.R3Mask, out builtCount, out naturalCount);
                if (builtCount < 8 || builtCount > MaxRing3HardBuiltWalls) return null;
            }

            var builtWall = new int[builtCount];
            Array.Copy(scratch.ContourBuf, builtWall, builtCount);

            // Detect active quarry/ox-tether/iron-mine -> stockpile ox corridors crossing Ring 3 contour
            List<int[]> r3HaulCrossings;
            var r3MineralCorridor = ComputeMineralHaulCorridors(scratch, win, keeps, buildings, owners,
                scratch.R3Mask, builtWall, builtCount, out r3HaulCrossings);

            // Place R3 gates (enemy + aligned to R2 gates + wide quarry/iron haul gates) + +2 projecting towers with verified stairs
            var r2Gates = ring2 != null ? ring2.Sites.Where(s => GateMapper(s.Mapper)).ToList() : new List<Site>();
            var gateTargets = new List<int[]> { new[] { enemy.X, enemy.Y } };
            for (int g = 0; g < r2Gates.Count && gateTargets.Count < 3; g++)
            {
                int nx, ny; ring2.GateDirection(r2Gates[g], out nx, out ny);
                if (nx != 0 || ny != 0) gateTargets.Add(new[] { r2Gates[g].X + nx * 36, r2Gates[g].Y + ny * 36 });
            }
            if (gateTargets.Count < 2)
                gateTargets.Add(new[] { keeps[0].X - (enemy.X - keeps[0].X), keeps[0].Y - (enemy.Y - keeps[0].Y) });

            var walkBlock = new byte[tiles];
            var buildForbid = new byte[tiles];
            var r2PadDil1 = new byte[tiles];
            var r2BeltDil1 = new byte[tiles];
            scratch.DilateMask(win.W, win.H, r2Pads, 1, r2PadDil1);
            scratch.DilateMask(win.W, win.H, innerBelt, 1, r2BeltDil1);
            for (int i = 0; i < tiles; i++)
            {
                if (r1Masonry[i] != 0 || r2Masonry[i] != 0 || r1StairM[i] != 0 || r2StairM[i] != 0 ||
                    r1Pads[i] != 0 || r2Pads[i] != 0) walkBlock[i] = 1;
                if (walkBlock[i] != 0 || r1StairF[i] != 0 || r2StairF[i] != 0 || r1GateApr[i] != 0 ||
                    r2GateApr[i] != 0 || r1Int[i] != 0 || r2Int[i] != 0 || r2BeltDil1[i] != 0 || r2PadDil1[i] != 0)
                    buildForbid[i] = 1;
            }

            var cSeeds = new List<int>();
            foreach (var g in r2Gates)
            {
                int nx, ny; ring2.GateDirection(g, out nx, out ny);
                int si = LocalIndex(g.X + nx * 8, g.Y + ny * 8, win);
                if (si >= 0) cSeeds.Add(si);
            }
            if (cSeeds.Count == 0 && seedCount > 0) cSeeds.Add(keepSeeds[0]);

            int nSq3 = Math.Max(2, Math.Min(4, builtCount / 85 + 1));
            int nLk3 = Math.Max(3, Math.Min(7, builtCount / 55 + 1));
            var innerRings = new List<TeamEnclosure>();
            if (ring1 != null) innerRings.Add(ring1);
            if (ring2 != null) innerRings.Add(ring2);

            var placed = PlaceMinCutGatesAndTowers(scratch, win, scratch.R3Mask, builtWall, builtCount,
                gateTargets, nSq3, nLk3, enemy, keeps, mapSize, buildForbid, walkBlock, cSeeds, read,
                innerRings, 18, r3HaulCrossings);
            if (placed.Gates.Count == 0) return null;

            // Compute single-owner wall belt (d=0 C1, d=1 C2, d=2 C3, d=3 CRENAL=26, 0-gap flush moat)
            var forbidMasonry = new byte[tiles];
            for (int i = 0; i < tiles; i++)
            {
                int wx = win.X0 + (i % win.W), wy = win.Y0 + (i / win.W);
                bool baseForbid = r1Masonry[i] != 0 || r2Masonry[i] != 0 || r1Pads[i] != 0 || r2Pads[i] != 0 ||
                    r1StairM[i] != 0 || r2StairM[i] != 0 || placed.StairMasonry[i] != 0;
                if (baseForbid || !WithinWallRadiusCap(wx, wy, keeps, mapSize))
                    forbidMasonry[i] = 1;
                if (baseForbid || r1StairF[i] != 0 || r2StairF[i] != 0 || placed.StairReserve[i] != 0 ||
                    r1GateApr[i] != 0 || r2GateApr[i] != 0 || placed.GateAprons[i] != 0 || r3MineralCorridor[i] != 0 ||
                    (scratch.TerrainFlags[i] & CastlePlanScratch.FlagResource) != 0)
                    scratch.GlobalForbidMoat[i] = 1;
            }

            int c1Cnt, c2Cnt, c3Cnt, crenelCnt, flushMoatCenters;
            scratch.ComputeSingleOwnerWallBelt(win.W, win.H, scratch.R3Mask, builtWall, builtCount,
                placed.GateCutC1, placed.GateCutBelt, placed.GateLocal,
                placed.TowerCells, placed.TowerWrapWall, placed.TowerWrapCrenel, placed.LookoutAdj,
                forbidMasonry, win.LushMap,
                out c1Cnt, out c2Cnt, out c3Cnt, out crenelCnt, out flushMoatCenters);

            // Trace & lock exact 3x3 dry access lanes on exact all_masonry (ZERO gate subtraction!)
            var allMasonry = new byte[tiles];
            var obsExact = new byte[tiles];
            for (int i = 0; i < tiles; i++)
            {
                byte br = scratch.BeltRole[i];
                bool isR3Masonry = br == CastlePlanScratch.RoleTower || br == CastlePlanScratch.RoleCourse1 ||
                    br == CastlePlanScratch.RoleCourse2 || br == CastlePlanScratch.RoleCourse3 || br == CastlePlanScratch.RoleCrenel;
                if (r1Masonry[i] != 0 || r2Masonry[i] != 0 || isR3Masonry) allMasonry[i] = 1;
                if (allMasonry[i] != 0 || r1StairM[i] != 0 || r2StairM[i] != 0 || placed.StairMasonry[i] != 0 ||
                    r1Pads[i] != 0 || r2Pads[i] != 0)
                    obsExact[i] = 1;
            }
            scratch.BuildClearanceMask(win.W, win.H, obsExact, 1, scratch.ClearMask);

            var dryCorridor = new byte[tiles];
            for (int i = 0; i < tiles; i++)
                if ((placed.GateLocal[i] != 0 || r3MineralCorridor[i] != 0) && obsExact[i] == 0) dryCorridor[i] = 1;

            int failedRoutes = 0;
            Action<int> lockPath = pathLen =>
            {
                for (int p = 0; p < pathLen; p++)
                {
                    int pi = scratch.PathBuf[p];
                    int plx = pi % win.W, ply = pi / win.W;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int ny = ply + dy; if (ny < 0 || ny >= win.H) continue;
                        int ro = ny * win.W;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = plx + dx;
                            if (nx >= 0 && nx < win.W && obsExact[ro + nx] == 0) dryCorridor[ro + nx] = 1;
                        }
                    }
                }
            };

            var r3GoalX = new int[placed.Gates.Count];
            var r3GoalY = new int[placed.Gates.Count];
            for (int g = 0; g < placed.Gates.Count; g++) { r3GoalX[g] = placed.Gates[g].X - win.X0; r3GoalY[g] = placed.Gates[g].Y - win.Y0; }
            var oneGoalX = new int[1]; var oneGoalY = new int[1];

            foreach (var g in r2Gates)
            {
                int nx, ny; ring2.GateDirection(g, out nx, out ny);
                int pathLen;
                bool ok = scratch.BfsShortestPathClear(win.W, win.H, g.X - win.X0, g.Y - win.Y0,
                    r3GoalX, r3GoalY, placed.Gates.Count, scratch.ClearMask, out pathLen);
                if (!ok && (nx != 0 || ny != 0))
                    ok = scratch.BfsShortestPathClear(win.W, win.H, g.X + nx * 3 - win.X0, g.Y + ny * 3 - win.Y0,
                        r3GoalX, r3GoalY, placed.Gates.Count, scratch.ClearMask, out pathLen);
                if (ok) lockPath(pathLen);
                else failedRoutes++;
            }
            foreach (var g in placed.Gates)
            {
                oneGoalX[0] = g.X + g.OutX * 9 - win.X0;
                oneGoalY[0] = g.Y + g.OutY * 9 - win.Y0;
                int pathLen;
                bool ok = scratch.BfsShortestPathClear(win.W, win.H, g.X - win.X0, g.Y - win.Y0,
                    oneGoalX, oneGoalY, 1, scratch.ClearMask, out pathLen);
                if (!ok && (g.OutX != 0 || g.OutY != 0))
                    ok = scratch.BfsShortestPathClear(win.W, win.H, g.X + g.OutX * 3 - win.X0, g.Y + g.OutY * 3 - win.Y0,
                        oneGoalX, oneGoalY, 1, scratch.ClearMask, out pathLen);
                if (!ok && (g.OutX != 0 || g.OutY != 0))
                {
                    oneGoalX[0] = g.X + g.OutX * 6 - win.X0;
                    oneGoalY[0] = g.Y + g.OutY * 6 - win.Y0;
                    ok = scratch.BfsShortestPathClear(win.W, win.H, g.X - win.X0, g.Y - win.Y0,
                        oneGoalX, oneGoalY, 1, scratch.ClearMask, out pathLen);
                }
                if (ok) lockPath(pathLen);
                else failedRoutes++;
            }

            // Build TeamEnclosure & single-owner belt info
            var info = new Ring3BlueprintInfo { MaxRadiusUsed = r3Max };
            var plan = new TeamEnclosure(keeps);
            plan.NaturalTiles = naturalCount;
            plan.IsLushMap = win.LushMap;
            LockInteriorMetadata(plan, scratch, win, scratch.R3Mask);

            // Step H (Owner Decision 5A): Reserve up to 240 fertile inner farm tiles on lush maps
            // STRICTLY OUTSIDE pads, lanes, stairs, masonry/work banks, and minerals, BEFORE atomic moats & R3 overflow!
            var masonryWorkBank = new byte[tiles];
            scratch.DilateMask(win.W, win.H, allMasonry, 1, masonryWorkBank);
            var innerFarmMask = new byte[tiles];
            if (win.LushMap)
            {
                var farmForbid = new byte[tiles];
                for (int i = 0; i < tiles; i++)
                {
                    if (obsExact[i] != 0 || masonryWorkBank[i] != 0 || dryCorridor[i] != 0 ||
                        r1StairF[i] != 0 || r2StairF[i] != 0 || placed.StairReserve[i] != 0 ||
                        r1GateApr[i] != 0 || r2GateApr[i] != 0 || placed.GateAprons[i] != 0 || placed.GateLocal[i] != 0)
                        farmForbid[i] = 1;
                }
                if (ring2 != null && ring2.Ring2Info != null)
                    foreach (int dk in ring2.Ring2Info.DryCorridorTiles) SetLocalBit(farmForbid, dk / Width, dk % Width, win);
                ReserveLushInnerFarmTiles(scratch, win, keeps, scratch.R3Mask, r1Int, farmForbid, innerFarmMask, plan.InnerFarmReserve);
                if (plan.InnerFarmReserve.Count > 0)
                {
                    if (ring1 != null) ring1.ExcludeFlushMoatTiles(plan.InnerFarmReserve);
                    if (ring2 != null) ring2.ExcludeFlushMoatTiles(plan.InnerFarmReserve);
                }
            }

            foreach (var g in placed.Gates) plan.Sites.Add(g);
            for (int i = 0; i < placed.Towers.Count; i++)
            {
                plan.Sites.Add(placed.Towers[i]);
                plan.Sites.Add(placed.AccessWalls[i]);
                plan.Sites.Add(placed.Stairs[i]);
            }

            PopulateBeltInfoFromScratch(plan, scratch, win, scratch.R3Mask, placed, dryCorridor,
                placed.GateAprons, info.DryCorridorTiles, info.GateApronTiles, info.StairAisleTiles);
            if (plan.BeltInfo.Course1Sites.Count > MaxRing3BuiltWallSites) return null;
            foreach (var wSite in plan.BeltInfo.Course1Sites)
                plan.Sites.Add(wSite);
            plan.DeduplicateSites();

            // Connected 6x6 Overflow Manufacturing Pads in Ring 3 interior (O(1) 28-cycle guard + pinch-point BFS!)
            var preOvflObs = new byte[tiles];
            var ovflExcl = new byte[tiles];
            for (int i = 0; i < tiles; i++)
            {
                int wx = win.X0 + (i % win.W), wy = win.Y0 + (i / win.W);
                bool isMoat = plan.flushMoatBelt.Contains(Key(wx, wy)) ||
                    (ring1 != null && ring1.IsFlushMoatBelt(wx, wy)) ||
                    (ring2 != null && ring2.IsFlushMoatBelt(wx, wy));
                if (obsExact[i] != 0 || isMoat || innerFarmMask[i] != 0 || (scratch.TerrainFlags[i] & CastlePlanScratch.FlagSolidObs) != 0)
                    preOvflObs[i] = 1;
                if (preOvflObs[i] != 0 || masonryWorkBank[i] != 0 || dryCorridor[i] != 0 || r3MineralCorridor[i] != 0 ||
                    r1Int[i] != 0 || r1Belt[i] != 0 || r2Int[i] != 0 || r2Belt[i] != 0 ||
                    r1StairF[i] != 0 || r2StairF[i] != 0 || placed.StairReserve[i] != 0 ||
                    r1GateApr[i] != 0 || r2GateApr[i] != 0 || placed.GateAprons[i] != 0 ||
                    (scratch.TerrainFlags[i] & (CastlePlanScratch.FlagResource | CastlePlanScratch.FlagMineralNear)) != 0)
                    ovflExcl[i] = 1;
            }
            if (ring2 != null && ring2.Ring2Info != null)
                foreach (int dk in ring2.Ring2Info.DryCorridorTiles) SetLocalBit(ovflExcl, dk / Width, dk % Width, win);

            // Flood-fill interior dry space strictly inside r3_int from keep courtyard seeds (plus R2 gate exits & open keep perimeter)
            var floodSeeds = new List<int>();
            for (int s = 0; s < seedCount; s++)
                if (preOvflObs[keepSeeds[s]] == 0) floodSeeds.Add(keepSeeds[s]);
            foreach (var g in r2Gates)
            {
                int nx, ny; ring2.GateDirection(g, out nx, out ny);
                int gi = LocalIndex(g.X + nx * 6, g.Y + ny * 6, win);
                if (gi >= 0 && scratch.R3Mask[gi] != 0 && preOvflObs[gi] == 0) floodSeeds.Add(gi);
            }
            if (floodSeeds.Count == 0)
            {
                foreach (var keep in keeps)
                {
                    for (int dy = -2; dy <= 10; dy++)
                        for (int dx = -2; dx <= 10; dx++)
                        {
                            int ki = LocalIndex(keep.X + dx, keep.Y + dy, win);
                            if (ki >= 0 && scratch.R3Mask[ki] != 0 && preOvflObs[ki] == 0 &&
                                (scratch.TerrainFlags[ki] & CastlePlanScratch.FlagConn) != 0)
                            { floodSeeds.Add(ki); break; }
                        }
                }
            }
            var floodSeedArr = floodSeeds.ToArray();
            scratch.FloodInteriorFreeGrid(win.W, win.H, scratch.R3Mask, preOvflObs, floodSeedArr, floodSeedArr.Length);
            var preFree = new byte[tiles];
            Buffer.BlockCopy(scratch.FreeGrid, 0, preFree, 0, tiles);

            int ovflAccepted, ovflRejected, pinchBfsCalls;
            scratch.AllocateConnectedOverflowPads(win.W, win.H, win.X0, win.Y0, scratch.R3Mask, ovflExcl,
                CastlePlanScratch.MaxOverflowPads, out ovflAccepted, out ovflRejected, out pinchBfsCalls);
            int lostFree = scratch.CountLostInteriorFreeTiles(win.W, win.H, scratch.R3Mask, preFree, floodSeedArr, floodSeedArr.Length);

            for (int p = 0; p < ovflAccepted; p++)
            {
                int wx = scratch.OvflPadX[p], wy = scratch.OvflPadY[p];
                info.OverflowPads.Add(new CapacitySite { Purpose = "manufacturing", X = wx + 3, Y = wy + 3, Size = 6, TopLeftX = wx, TopLeftY = wy });
                for (int dy = 0; dy < 6; dy++)
                    for (int dx = 0; dx < 6; dx++)
                        info.OverflowPadTiles.Add(Key(wx + dx, wy + dy));
            }
            int chokesRecorded = Math.Min(ovflRejected, CastlePlanScratch.MaxRejectedChokes);
            for (int c = 0; c < chokesRecorded; c++)
                info.RejectedChokes.Add(new[] { scratch.RejectedChokeX[c], scratch.RejectedChokeY[c] });

            // Keep overflow pads buildable in plan.reserved
            plan.reserved.ExceptWith(info.OverflowPadTiles);
            plan.roadReserved = new HashSet<int>(plan.reserved);

            int fordWalls = 0;
            foreach (var wSite in plan.BeltInfo.Course1Sites)
            {
                int li = LocalIndex(wSite.X, wSite.Y, win);
                if (li >= 0 && (scratch.TerrainFlags[li] & CastlePlanScratch.FlagFord) != 0) fordWalls++;
            }

            sw.Stop();
            info.BuiltWallTiles = plan.BeltInfo.Course1Sites.Count;
            info.NaturalBarrierTiles = naturalCount;
            info.GateCount = placed.Gates.Count;
            info.TowerCount = placed.Towers.Count;
            info.LookoutCount = placed.Towers.Count(t => t.Mapper == 110);
            info.SquareCount = placed.Towers.Count(t => t.Mapper == 113);
            info.VerifiedStairs = placed.Stairs.Count;
            info.FordWallCount = fordWalls;
            info.FailedDryRoutes = failedRoutes;
            info.PinchBfsCalls = pinchBfsCalls;
            info.LostInteriorFreeTiles = lostFree;
            info.PlanElapsedMs = sw.Elapsed.TotalMilliseconds;
            plan.Ring3Info = info;
            plan.PlanStage = 3;
            return plan;
        }
    }
}
