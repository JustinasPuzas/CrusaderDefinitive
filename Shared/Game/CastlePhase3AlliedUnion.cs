using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using E = EngineInterface;

namespace Crusader.Game
{
    // Castle Planning Phase 3 (Owner Decision 2A):
    //   - Shared Allied Union Ring 2 + Ring 3 outer min-cut when allied keeps <= 72 tiles
    //     and friendly territories are within <= 16 tiles gap, splitting construction via WorkFor.
    //   - Pre-pad minimal 2x2 internal divider strictly inside Union_Interior (S=R1_A, T=R1_B,
    //     outside 0, <= 19,602 nodes) clipped to r3_int \ ring_m, installing 2 wide friendly
    //     gates (GATE_STONE2A=146 / GATE_STONE2B=147, 20 stone each, closable on ally breach).
    public sealed partial class TeamEnclosure
    {
        public static int PlanBoundaryGap(TeamEnclosure a, TeamEnclosure b)
        {
            if (a == null || b == null) return int.MaxValue;
            int dxBox = 0;
            if (a.boundary.R < b.boundary.L) dxBox = b.boundary.L - a.boundary.R;
            else if (b.boundary.R < a.boundary.L) dxBox = a.boundary.L - b.boundary.R;
            int dyBox = 0;
            if (a.boundary.B < b.boundary.T) dyBox = b.boundary.T - a.boundary.B;
            else if (b.boundary.B < a.boundary.T) dyBox = a.boundary.T - b.boundary.B;
            int boxGap = Math.Max(dxBox, dyBox);
            if (a.interiorDist == null && b.interiorDist == null)
                return boxGap;

            // Fast overlap check if bounding boxes intersect
            if (boxGap == 0)
            {
                int ix0 = Math.Max(a.boundary.L, b.boundary.L);
                int ix1 = Math.Min(a.boundary.R, b.boundary.R);
                int iy0 = Math.Max(a.boundary.T, b.boundary.T);
                int iy1 = Math.Min(a.boundary.B, b.boundary.B);
                for (int x = ix0; x <= ix1; x++)
                    for (int y = iy0; y <= iy1; y++)
                        if (a.ContainsInterior(x, y, 0) && b.ContainsInterior(x, y, 0))
                            return 0;
            }

            // Exact minimum Chebyshev distance between contour tiles of a and b
            var ptsA = CollectBoundaryPoints(a);
            var ptsB = CollectBoundaryPoints(b);
            if (ptsA.Count == 0 || ptsB.Count == 0) return boxGap;
            int best = int.MaxValue;
            for (int i = 0; i < ptsA.Count; i++)
            {
                int ax = ptsA[i] / Width, ay = ptsA[i] % Width;
                for (int j = 0; j < ptsB.Count; j++)
                {
                    int bx = ptsB[j] / Width, by = ptsB[j] % Width;
                    int d = Distance(ax, ay, bx, by);
                    if (d < best)
                    {
                        best = d;
                        if (best == 0) return 0;
                    }
                }
            }
            return best;
        }

        private static List<int> CollectBoundaryPoints(TeamEnclosure plan)
        {
            var pts = new List<int>();
            if (plan.interiorDist != null)
            {
                for (int ly = 0; ly < plan.interiorH; ly++)
                {
                    int ro = ly * plan.interiorW;
                    int wy = plan.interiorY0 + ly;
                    for (int lx = 0; lx < plan.interiorW; lx++)
                    {
                        if (plan.interiorDist[ro + lx] == 1)
                            pts.Add(Key(plan.interiorX0 + lx, wy));
                    }
                }
                if (pts.Count > 0) return pts;
            }
            foreach (int cell in plan.boundary.Outline())
                pts.Add(cell);
            return pts;
        }

        public static bool ShouldFuseAlliedUnion(Building keepA, Building keepB, TeamEnclosure planA, TeamEnclosure planB,
            int maxKeepDist = AlliedUnionMaxKeepDistance, int maxTerritoryGap = AlliedUnionMaxTerritoryGap)
        {
            int kd, gap;
            return ShouldFuseAlliedUnion(keepA, keepB, planA, planB, out kd, out gap, maxKeepDist, maxTerritoryGap);
        }

        public static bool ShouldFuseAlliedUnion(Building keepA, Building keepB, TeamEnclosure planA, TeamEnclosure planB,
            out int keepDist, out int territoryGap,
            int maxKeepDist = AlliedUnionMaxKeepDistance, int maxTerritoryGap = AlliedUnionMaxTerritoryGap)
        {
            keepDist = int.MaxValue;
            territoryGap = int.MaxValue;
            if (keepA == null || keepB == null || keepA.Owner == keepB.Owner) return false;
            keepDist = Distance(keepA.X, keepA.Y, keepB.X, keepB.Y);
            if (keepDist > maxKeepDist) return false;
            if (planA != null && planB != null)
            {
                territoryGap = PlanBoundaryGap(planA, planB);
                return territoryGap <= maxTerritoryGap;
            }
            territoryGap = 0;
            return true;
        }

        public static bool CanFormAlliedUnion(IList<Building> keeps, IList<TeamEnclosure> memberPlans,
            out int maxKeepDist, out int maxTerritoryGap,
            int keepLimit = AlliedUnionMaxKeepDistance, int gapLimit = AlliedUnionMaxTerritoryGap)
        {
            maxKeepDist = 0;
            maxTerritoryGap = 0;
            if (keeps == null || keeps.Count < 2) return false;
            var ordered = keeps.OrderBy(k => k.Owner).ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                for (int j = i + 1; j < ordered.Count; j++)
                {
                    if (ordered[i].Owner == ordered[j].Owner) return false;
                    int d = Distance(ordered[i].X, ordered[i].Y, ordered[j].X, ordered[j].Y);
                    if (d > maxKeepDist) maxKeepDist = d;
                    if (d > keepLimit) return false;
                }
            }
            if (memberPlans != null && memberPlans.Count >= 2)
            {
                var planByOwner = new Dictionary<int, TeamEnclosure>();
                for (int i = 0; i < memberPlans.Count; i++)
                {
                    var p = memberPlans[i];
                    if (p == null || p.Keeps == null || p.Keeps.Count == 0) continue;
                    foreach (var pk in p.Keeps)
                        if (!planByOwner.ContainsKey(pk.Owner)) planByOwner[pk.Owner] = p;
                }
                if (ordered.All(k => planByOwner.ContainsKey(k.Owner)))
                {
                    // Check nearest-neighbor chain connectivity within gapLimit (<= 16 tiles)
                    var connected = new HashSet<int> { 0 };
                    while (connected.Count < ordered.Count)
                    {
                        int bestNext = -1, bestGap = int.MaxValue;
                        for (int i = 0; i < ordered.Count; i++)
                        {
                            if (connected.Contains(i)) continue;
                            foreach (int c in connected)
                            {
                                int g = PlanBoundaryGap(planByOwner[ordered[c].Owner], planByOwner[ordered[i].Owner]);
                                if (g < bestGap) { bestGap = g; bestNext = i; }
                            }
                        }
                        if (bestNext < 0 || bestGap > gapLimit)
                        {
                            maxTerritoryGap = bestGap;
                            return false;
                        }
                        if (bestGap > maxTerritoryGap) maxTerritoryGap = bestGap;
                        connected.Add(bestNext);
                    }
                }
            }
            return true;
        }

        private sealed class PreDividerResult
        {
            public byte[] SideAMask;
            public int[] AllDividerTiles;
            public List<int> WallTiles = new List<int>();
            public List<int> GateApertureTiles = new List<int>();
            public byte[] WallMask;
            public byte[] GateApertureMask;
            public byte[] GateApronMask;
            public byte[] HighwayMask;
            public List<Site> WideGates = new List<Site>();
            public int KeepADrySeed = -1, KeepBDrySeed = -1;
        }

        private static TeamEnclosure[] ResolveAlliedRing1Plans(List<Building> orderedKeeps, Building enemy,
            IList<Building> buildings, Func<int, int, E.LogicDebugInfo> read,
            IList<TeamEnclosure> suppliedRing1Plans, int mapSize)
        {
            var result = new TeamEnclosure[orderedKeeps.Count];
            for (int i = 0; i < orderedKeeps.Count; i++)
            {
                var k = orderedKeeps[i];
                TeamEnclosure found = null;
                if (suppliedRing1Plans != null)
                {
                    for (int j = 0; j < suppliedRing1Plans.Count; j++)
                    {
                        var p = suppliedRing1Plans[j];
                        if (p != null && p.Keeps != null && p.Keeps.Count == 1 && p.Keeps[0].Owner == k.Owner)
                        {
                            found = p;
                            break;
                        }
                    }
                }
                if (found == null)
                    found = PlanRing1(new List<Building> { k }, enemy, buildings, read, mapSize, orderedKeeps);
                result[i] = found;
            }
            return result;
        }

        private static int FindDryCourtyardSeedLocal(CastlePlanScratch scratch, MinCutWindow win,
            Building keep, TeamEnclosure r1Plan, byte[] obsMask)
        {
            if (r1Plan != null && r1Plan.Ring1Info != null && r1Plan.Ring1Info.CourtyardSeedX >= 0)
            {
                int si = LocalIndex(r1Plan.Ring1Info.CourtyardSeedX, r1Plan.Ring1Info.CourtyardSeedY, win);
                if (si >= 0 && (scratch.TerrainFlags[si] & CastlePlanScratch.FlagConn) != 0 &&
                    (obsMask == null || obsMask[si] == 0))
                    return si;
            }
            // Prefer an open walkable tile just outside the 8x8 keep footprint
            for (int r = 1; r <= 12; r++)
            {
                for (int dy = -r; dy <= 7 + r; dy++)
                {
                    for (int dx = -r; dx <= 7 + r; dx++)
                    {
                        if (dx >= 0 && dx <= 7 && dy >= 0 && dy <= 7) continue;
                        int li = LocalIndex(keep.X + dx, keep.Y + dy, win);
                        if (li >= 0 && (scratch.TerrainFlags[li] & CastlePlanScratch.FlagConn) != 0 &&
                            (obsMask == null || obsMask[li] == 0))
                            return li;
                    }
                }
            }
            return LocalIndex(keep.X + 3, keep.Y + 3, win);
        }

        private static bool IsFriendlyStandingDividerWall(E.LogicDebugInfo tile, HashSet<int> owners)
        {
            return owners != null && tile.structure_layer == 0 && SolidWall(tile) &&
                owners.Contains(tile.wall_owner_layer + 1);
        }

        private static bool DomainConnectsSeeds(CastlePlanScratch scratch, MinCutWindow win,
            byte[] domMask, int seedA, int seedB, HashSet<int> owners, HashSet<int> friendlyGateIds,
            Func<int, int, E.LogicDebugInfo> read)
        {
            int tiles = win.W * win.H;
            if (seedA < 0 || seedA >= tiles || seedB < 0 || seedB >= tiles) return false;
            if (seedA == seedB) return true;
            int ep = scratch.NextEpoch();
            int qh = 0, qt = 0;
            scratch.BfsMark[seedA] = ep;
            scratch.BfsQueue[qt++] = seedA;
            while (qh < qt)
            {
                int u = scratch.BfsQueue[qh++];
                int lx = u % win.W, ly = u / win.W;
                for (int dir = 0; dir < 4; dir++)
                {
                    int ni = dir == 0 ? (lx > 0 ? u - 1 : -1) :
                        dir == 1 ? (lx < win.W - 1 ? u + 1 : -1) :
                        dir == 2 ? (ly > 0 ? u - win.W : -1) :
                        (ly < win.H - 1 ? u + win.W : -1);
                    if (ni < 0 || scratch.BfsMark[ni] == ep) continue;
                    if (domMask[ni] == 0 || (scratch.TerrainFlags[ni] & CastlePlanScratch.FlagBarrier) != 0) continue;
                    if ((scratch.TerrainFlags[ni] & CastlePlanScratch.FlagConn) == 0)
                    {
                        if (read == null) continue;
                        var nt = read(win.X0 + (ni % win.W), win.Y0 + (ni / win.W));
                        bool friendlyFort = (friendlyGateIds != null && nt.structure_layer != 0 && friendlyGateIds.Contains(nt.structure_layer)) ||
                            IsFriendlyStandingDividerWall(nt, owners);
                        if (!friendlyFort) continue;
                    }
                    if (ni == seedB) return true;
                    scratch.BfsMark[ni] = ep;
                    scratch.BfsQueue[qt++] = ni;
                }
            }
            return false;
        }

        private static bool ValidateWideDividerGateCandidate(CastlePlanScratch scratch, MinCutWindow win,
            int wx, int wy, int nx, int ny, byte[] r3Dom, byte[] sideAMask,
            byte[] r1Blocked, List<Building> keeps, int mapSize, Func<int, int, E.LogicDebugInfo> read,
            List<Site> existingGates, int minSpacing, bool allowStandingGate, HashSet<int> friendlyGateIds)
        {
            for (int g = 0; g < existingGates.Count; g++)
                if (Distance(wx, wy, existingGates[g].X, existingGates[g].Y) < minSpacing) return false;
            int ci = LocalIndex(wx, wy, win);
            if (ci < 0 || r3Dom[ci] == 0) return false;
            if (!allowStandingGate && ((scratch.TerrainFlags[ci] & CastlePlanScratch.FlagBuildableWall) == 0 ||
                (scratch.TerrainFlags[ci] & CastlePlanScratch.FlagFord) != 0))
                return false;

            int gateHeight = read(wx, wy).default_height_layer;
            // Full 7x7 footprint for wide stone gatehouse (GATE_STONE2A=146 / GATE_STONE2B=147, 20 stone)
            for (int dy = -3; dy <= 3; dy++)
            {
                for (int dx = -3; dx <= 3; dx++)
                {
                    int gx = wx + dx, gy = wy + dy;
                    int gi = LocalIndex(gx, gy, win);
                    if (gi < 0 || r1Blocked[gi] != 0 || !WithinWallRadiusCap(gx, gy, keeps, mapSize))
                        return false;
                    ushort tf = scratch.TerrainFlags[gi];
                    if (!allowStandingGate)
                    {
                        if ((tf & CastlePlanScratch.FlagBuildableWall) == 0 || (tf & CastlePlanScratch.FlagFord) != 0)
                            return false;
                    }
                    else
                    {
                        if ((tf & CastlePlanScratch.FlagBarrier) != 0 || (tf & CastlePlanScratch.FlagFord) != 0)
                            return false;
                    }
                    if (Math.Abs(read(gx, gy).default_height_layer - gateHeight) > 4)
                        return false;
                }
            }

            // Straight 3-tile-wide approach (-5..+5 along passage normal) connecting sideA == 1 to sideB == 0
            int px = -ny, py = nx;
            for (int fwd = -5; fwd <= 5; fwd++)
            {
                for (int lat = -1; lat <= 1; lat++)
                {
                    int gx = wx + nx * fwd + px * lat, gy = wy + ny * fwd + py * lat;
                    int gi = LocalIndex(gx, gy, win);
                    if (gi < 0 || r1Blocked[gi] != 0) return false;
                    if ((scratch.TerrainFlags[gi] & CastlePlanScratch.FlagConn) == 0)
                    {
                        if (!allowStandingGate || Math.Abs(fwd) > 3 || friendlyGateIds == null)
                            return false;
                        var gt = read(gx, gy);
                        if (gt.structure_layer == 0 || !friendlyGateIds.Contains(gt.structure_layer))
                            return false;
                    }
                }
            }
            int sideAProbe = LocalIndex(wx - nx * 4, wy - ny * 4, win);
            int sideBProbe = LocalIndex(wx + nx * 4, wy + ny * 4, win);
            if (sideAProbe < 0 || sideBProbe < 0) return false;
            if (sideAMask[sideAProbe] == 0 || sideAMask[sideBProbe] != 0 || r3Dom[sideBProbe] == 0)
                return false;
            return true;
        }

        private static PreDividerResult PreSolveAlliedDivider(CastlePlanScratch scratch, MinCutWindow win,
            byte[] r3Dom, byte[] r3OpenMargin9, List<Building> orderedKeeps, HashSet<int> owners,
            IList<Building> buildings, TeamEnclosure[] r1Plans,
            byte[] allR1Masonry, byte[] allR1StairM, byte[] allR1Pads, byte[] allR1GateApr,
            Func<int, int, E.LogicDebugInfo> read, int mapSize, IList<Site> preferredGates)
        {
            int tiles = win.W * win.H;
            var keepA = orderedKeeps[0];
            var keepB = orderedKeeps[1];
            var friendlyGateIds = new HashSet<int>();
            if (buildings != null && owners != null)
            {
                for (int i = 0; i < buildings.Count; i++)
                {
                    var b = buildings[i];
                    if (b != null && owners.Contains(b.Owner) && Gate(b.Type))
                        friendlyGateIds.Add(b.Id);
                }
            }

            var coreA = new byte[tiles];
            var coreB = new byte[tiles];
            for (int k = 0; k < orderedKeeps.Count; k++)
            {
                byte[] target = (k == 0) ? coreA : coreB;
                if (r1Plans[k] != null)
                {
                    // Anchor only R1 interior + R1 masonry (NOT R1 flush moat belt!) so the divider
                    // bisects cleanly between R1 walls without hugging or colliding with R1 moats.
                    MarkEnclosureIntoMasks(r1Plans[k], win, target, target, null, null, null, null, null);
                }
                else
                {
                    MarkLocalBox(target, orderedKeeps[k].X, orderedKeeps[k].Y, 8, 8, 8, win);
                }
            }

            // Ensure both core areas are included in union domain so s-t min-cut separates them cleanly
            var unionDom = new byte[tiles];
            for (int i = 0; i < tiles; i++)
            {
                if (r3Dom[i] != 0 || ((coreA[i] != 0 || coreB[i] != 0) &&
                    (scratch.TerrainFlags[i] & CastlePlanScratch.FlagBarrier) == 0))
                    unionDom[i] = 1;
            }

            var preObsBase = new byte[tiles];
            for (int i = 0; i < tiles; i++)
                if (allR1Masonry[i] != 0 || allR1StairM[i] != 0 || allR1Pads[i] != 0) preObsBase[i] = 1;

            int seedA = FindDryCourtyardSeedLocal(scratch, win, keepA, r1Plans[0], preObsBase);
            int seedB = FindDryCourtyardSeedLocal(scratch, win, keepB, r1Plans[1], preObsBase);
            if (!DomainConnectsSeeds(scratch, win, unionDom, seedA, seedB, owners, friendlyGateIds, read))
                return null;

            int divCount;
            scratch.SolveInternalDivider(win.W, win.H, win.X0, win.Y0, unionDom, coreA, coreB,
                keepA.X, keepA.Y, keepB.X, keepB.Y, scratch.DividerSideAMask, out divCount);
            if (divCount == 0) return null;

            var sideACopy = new byte[tiles];
            Buffer.BlockCopy(scratch.DividerSideAMask, 0, sideACopy, 0, tiles);
            var allDiv = new int[divCount];
            Array.Copy(scratch.ContourBuf, allDiv, divCount);

            var r1Blocked = new byte[tiles];
            for (int i = 0; i < tiles; i++)
                if (allR1Masonry[i] != 0 || allR1StairM[i] != 0 || allR1Pads[i] != 0 || allR1GateApr[i] != 0)
                    r1Blocked[i] = 1;

            var res = new PreDividerResult
            {
                SideAMask = sideACopy,
                AllDividerTiles = allDiv,
                WallMask = new byte[tiles],
                GateApertureMask = new byte[tiles],
                GateApronMask = new byte[tiles],
                HighwayMask = new byte[tiles],
                KeepADrySeed = seedA,
                KeepBDrySeed = seedB
            };

            // 1. Reuse preferred Stage 2 wide divider gates if still valid on the divider line
            if (preferredGates != null)
            {
                for (int g = 0; g < preferredGates.Count && res.WideGates.Count < 2; g++)
                {
                    var pg = preferredGates[g];
                    if (pg == null || !GateMapper(pg.Mapper)) continue;
                    int nx = pg.OutX, ny = pg.OutY;
                    if (nx == 0 && ny == 0)
                    {
                        int li = LocalIndex(pg.X, pg.Y, win);
                        if (li >= 0) scratch.OutwardNormal(win.W, win.H, li, sideACopy, out nx, out ny);
                    }
                    if (nx == 0 && ny == 0) continue;
                    bool onDivider = false;
                    for (int k = 0; k < divCount; k++)
                    {
                        int wx = win.X0 + (allDiv[k] % win.W), wy = win.Y0 + (allDiv[k] / win.W);
                        if (Distance(wx, wy, pg.X, pg.Y) <= 2) { onDivider = true; break; }
                    }
                    if (!onDivider) continue;
                    if (ValidateWideDividerGateCandidate(scratch, win, pg.X, pg.Y, nx, ny, unionDom, sideACopy,
                        r1Blocked, orderedKeeps, mapSize, read, res.WideGates, 10, true, friendlyGateIds))
                    {
                        int mapper = (nx != 0) ? LargeGateEWMapper : LargeGateNSMapper;
                        int assignedOwner = (res.WideGates.Count == 0) ? keepA.Owner : keepB.Owner;
                        res.WideGates.Add(new Site
                        {
                            X = pg.X,
                            Y = pg.Y,
                            Mapper = mapper,
                            OutX = nx,
                            OutY = ny,
                            BeltRole = CastlePlanScratch.RoleDividerGate,
                            DividerSite = true,
                            AssignedOwner = assignedOwner
                        });
                    }
                }
            }

            // 2. Select up to 2 wide friendly gates (GATE_STONE2A=146 / GATE_STONE2B=147, 20 stone)
            //    deterministically closest to the keep midpoint line with >= 12 (fallback >= 10) spacing.
            if (res.WideGates.Count < 2)
            {
                int midX = (keepA.X + keepB.X) / 2, midY = (keepA.Y + keepB.Y) / 2;
                var sorted = new int[divCount];
                Array.Copy(allDiv, sorted, divCount);
                Array.Sort(sorted, (a, b) =>
                {
                    int ax = win.X0 + (a % win.W), ay = win.Y0 + (a / win.W);
                    int bx = win.X0 + (b % win.W), by = win.Y0 + (b / win.W);
                    int da = Distance(ax, ay, midX, midY);
                    int db = Distance(bx, by, midX, midY);
                    return CastlePlanScratch.DeterministicCompare(da, ax, ay, 0, db, bx, by, 0);
                });

                int[] spacings = { 12, 10 };
                for (int marginPass = 0; marginPass < 2 && res.WideGates.Count < 2; marginPass++)
                {
                    bool requireInteriorMargin = (marginPass == 0 && r3OpenMargin9 != null);
                    for (int spIdx = 0; spIdx < spacings.Length && res.WideGates.Count < 2; spIdx++)
                    {
                        int minSpacing = spacings[spIdx];
                        for (int k = 0; k < sorted.Length && res.WideGates.Count < 2; k++)
                        {
                            int wi = sorted[k];
                            if (requireInteriorMargin && r3OpenMargin9[wi] != 0) continue;
                            int wx = win.X0 + (wi % win.W), wy = win.Y0 + (wi / win.W);
                            int nx, ny;
                            scratch.OutwardNormal(win.W, win.H, wi, sideACopy, out nx, out ny);
                            if (nx == 0 && ny == 0) continue;
                            if (!ValidateWideDividerGateCandidate(scratch, win, wx, wy, nx, ny, unionDom, sideACopy,
                                r1Blocked, orderedKeeps, mapSize, read, res.WideGates, minSpacing, false, friendlyGateIds))
                                continue;
                            int mapper = (nx != 0) ? LargeGateEWMapper : LargeGateNSMapper;
                            int assignedOwner = (res.WideGates.Count == 0) ? keepA.Owner : keepB.Owner;
                            res.WideGates.Add(new Site
                            {
                                X = wx,
                                Y = wy,
                                Mapper = mapper,
                                OutX = nx,
                                OutY = ny,
                                BeltRole = CastlePlanScratch.RoleDividerGate,
                                DividerSite = true,
                                AssignedOwner = assignedOwner
                            });
                        }
                    }
                }
            }

            if (res.WideGates.Count == 0) return null;

            // 3. Split allDiv into divider wall tiles (> 3 Chebyshev from wide gates, 0 ford walls) vs gate apertures (<= 3).
            //    Accept BOTH open buildable tiles AND already-standing friendly Stage 2 divider walls so Stage 2->3
            //    transitions in live matches preserve the full inner divider cleanly!
            for (int k = 0; k < divCount; k++)
            {
                int wi = allDiv[k];
                int wx = win.X0 + (wi % win.W), wy = win.Y0 + (wi / win.W);
                bool inGate = false;
                for (int g = 0; g < res.WideGates.Count; g++)
                {
                    if (Distance(wx, wy, res.WideGates[g].X, res.WideGates[g].Y) <= 3)
                    {
                        inGate = true;
                        break;
                    }
                }
                if (inGate)
                {
                    res.GateApertureTiles.Add(wi);
                    res.GateApertureMask[wi] = 1;
                }
                else
                {
                    ushort tf = scratch.TerrainFlags[wi];
                    if ((tf & (CastlePlanScratch.FlagFord | CastlePlanScratch.FlagBarrier)) != 0) continue;
                    bool accept = (tf & CastlePlanScratch.FlagBuildableWall) != 0;
                    if (!accept && read != null)
                        accept = IsFriendlyStandingDividerWall(read(wx, wy), owners);
                    if (accept)
                    {
                        res.WallTiles.Add(wi);
                        res.WallMask[wi] = 1;
                    }
                }
            }

            // Lock wide gate footprints & aprons (+/- 5 around center, +/- 6 along normal)
            for (int g = 0; g < res.WideGates.Count; g++)
            {
                var dg = res.WideGates[g];
                int px = -dg.OutY, py = dg.OutX;
                for (int dy = -5; dy <= 5; dy++)
                    for (int dx = -5; dx <= 5; dx++)
                        SetLocalBit(res.GateApronMask, dg.X + dx, dg.Y + dy, win);
                for (int fwd = -6; fwd <= 6; fwd++)
                    for (int lat = -3; lat <= 3; lat++)
                        SetLocalBit(res.GateApronMask, dg.X + dg.OutX * fwd + px * lat, dg.Y + dg.OutY * fwd + py * lat, win);
            }

            // 4. Pre-trace 5-tile-wide inter-keep dry highway (Keep A <-> wide divider gates <-> Keep B)
            //    using exact solids (R1 masonry + divider walls + R1 stairs + R1 pads, ZERO gate subtraction!).
            var preObs = new byte[tiles];
            for (int i = 0; i < tiles; i++)
                if (preObsBase[i] != 0 || res.WallMask[i] != 0) preObs[i] = 1;
            scratch.BuildClearanceMask(win.W, win.H, preObs, 1, scratch.ClearMask);

            int seedAx = seedA % win.W, seedAy = seedA / win.W;
            int seedBx = seedB % win.W, seedBy = seedB / win.W;
            var goalX = new int[1];
            var goalY = new int[1];

            Action<int> lockHighway = pathLen =>
            {
                for (int p = 0; p < pathLen; p++)
                {
                    int pi = scratch.PathBuf[p];
                    int lx = pi % win.W, ly = pi / win.W;
                    for (int dy = -2; dy <= 2; dy++)
                    {
                        int ny = ly + dy; if (ny < 0 || ny >= win.H) continue;
                        int ro = ny * win.W;
                        for (int dx = -2; dx <= 2; dx++)
                        {
                            int nx = lx + dx;
                            if (nx >= 0 && nx < win.W) res.HighwayMask[ro + nx] = 1;
                        }
                    }
                }
            };

            // Direct Keep A <-> Keep B path
            goalX[0] = seedBx; goalY[0] = seedBy;
            int pLen;
            if (scratch.BfsShortestPathClear(win.W, win.H, seedAx, seedAy, goalX, goalY, 1, scratch.ClearMask, out pLen))
                lockHighway(pLen);

            // Also ensure BOTH wide divider gates have clear 3x3 approaches on both sides!
            for (int g = 0; g < res.WideGates.Count; g++)
            {
                var dg = res.WideGates[g];
                int gx = dg.X - win.X0, gy = dg.Y - win.Y0;
                goalX[0] = gx; goalY[0] = gy;
                if (scratch.BfsShortestPathClear(win.W, win.H, seedAx, seedAy, goalX, goalY, 1, scratch.ClearMask, out pLen))
                    lockHighway(pLen);
                if (scratch.BfsShortestPathClear(win.W, win.H, seedBx, seedBy, goalX, goalY, 1, scratch.ClearMask, out pLen))
                    lockHighway(pLen);
            }

            return res;
        }

        private static bool CheckTerritoriesWithinGap(CastlePlanScratch scratch, MinCutWindow win,
            byte[] r3Dom, List<Building> orderedKeeps, HashSet<int> owners, Func<int, int, E.LogicDebugInfo> read,
            int reachRadius, int maxGap)
        {
            if (orderedKeeps == null || orderedKeeps.Count < 2) return false;
            int tiles = win.W * win.H;
            int count = orderedKeeps.Count;
            var ownerIdx = new sbyte[tiles];
            for (int i = 0; i < tiles; i++) ownerIdx[i] = -1;
            for (int ly = 0; ly < win.H; ly++)
            {
                int wy = win.Y0 + ly, ro = ly * win.W;
                for (int lx = 0; lx < win.W; lx++)
                {
                    int i = ro + lx;
                    if (r3Dom[i] == 0) continue;
                    bool usable = (scratch.TerrainFlags[i] & CastlePlanScratch.FlagBuildableWall) != 0;
                    if (!usable && read != null && (scratch.TerrainFlags[i] & (CastlePlanScratch.FlagBarrier | CastlePlanScratch.FlagFord)) == 0)
                        usable = IsFriendlyStandingDividerWall(read(win.X0 + lx, wy), owners);
                    if (!usable) continue;
                    int wx = win.X0 + lx;
                    int bestK = -1, bestD = int.MaxValue;
                    for (int k = 0; k < count; k++)
                    {
                        int d = Distance(wx, wy, orderedKeeps[k].X, orderedKeeps[k].Y);
                        if (d < bestD) { bestD = d; bestK = k; }
                    }
                    if (bestK >= 0 && bestD <= reachRadius) ownerIdx[i] = (sbyte)bestK;
                }
            }
            // Verify spanning-tree connectivity where every keep's buildable Voronoi territory lies within <= maxGap
            var connected = new bool[count];
            connected[0] = true;
            int connectedCount = 1;
            var maskA = new byte[tiles];
            while (connectedCount < count)
            {
                Array.Clear(maskA, 0, tiles);
                for (int i = 0; i < tiles; i++)
                    if (ownerIdx[i] >= 0 && connected[ownerIdx[i]]) maskA[i] = 1;
                scratch.DilateMask(win.W, win.H, maskA, maxGap, scratch.WorkMask);
                bool added = false;
                for (int i = 0; i < tiles; i++)
                {
                    int k = ownerIdx[i];
                    if (k >= 0 && !connected[k] && scratch.WorkMask[i] != 0)
                    {
                        connected[k] = true;
                        connectedCount++;
                        added = true;
                    }
                }
                if (!added) return false;
            }
            return true;
        }

        // Phase 3 (Owner Decision 2A): Shared Allied Union Ring 2 Manufacturing Enclosure
        // with pre-pad 2x2 internal divider + 2 wide friendly gates (GATE_STONE2A/B, 20 stone).
        public static TeamEnclosure PlanAlliedUnionRing2(List<Building> keeps, Building enemy, IList<Building> buildings,
            Func<int, int, E.LogicDebugInfo> read, IList<TeamEnclosure> ring1Plans,
            CastlePlanScratch scratch = null, int mapSize = 800,
            IList<TeamEnclosure> soloRing2PlansForGapCheck = null)
        {
            if (keeps == null || keeps.Count < 2 || enemy == null || buildings == null || read == null)
                return null;
            var orderedKeeps = keeps.OrderBy(k => k.Owner).ToList();
            int keepDist, territoryGap;
            if (!CanFormAlliedUnion(orderedKeeps, soloRing2PlansForGapCheck, out keepDist, out territoryGap))
                return null;

            var sw = Stopwatch.StartNew();
            if (scratch == null) scratch = new CastlePlanScratch();

            var r1Plans = ResolveAlliedRing1Plans(orderedKeeps, enemy, buildings, read, ring1Plans, mapSize);
            List<Building> enemies; HashSet<int> owners; int r3Max;
            var win = LoadScratchTerrain(scratch, orderedKeeps, enemy, buildings, read, mapSize, out enemies, out owners, out r3Max);
            int tiles = win.W * win.H;

            // Save group Voronoi r3Dom & open-edge margins (9t for R2 pads, 6t for r2Dom)
            var r3Dom = new byte[tiles];
            Buffer.BlockCopy(scratch.DomainMask, 0, r3Dom, 0, tiles);
            if (soloRing2PlansForGapCheck == null &&
                !CheckTerritoriesWithinGap(scratch, win, r3Dom, orderedKeeps, owners, read, 36, AlliedUnionMaxTerritoryGap))
                return null;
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

            // Combine ALL keeps' Ring 1 masks
            var allR1Int = new byte[tiles];
            var allR1Masonry = new byte[tiles];
            var allR1Belt = new byte[tiles];
            var allR1StairM = new byte[tiles];
            var allR1StairF = new byte[tiles];
            var allR1Pads = new byte[tiles];
            var allR1GateApr = new byte[tiles];
            var allR1Gates = new List<Tuple<TeamEnclosure, Site>>();
            int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
            for (int k = 0; k < orderedKeeps.Count; k++)
            {
                var r1 = r1Plans[k];
                if (r1 != null)
                {
                    MarkEnclosureIntoMasks(r1, win, allR1Int, allR1Masonry, allR1Belt, allR1StairM, allR1StairF, allR1Pads, allR1GateApr);
                    foreach (var g in r1.Sites.Where(s => GateMapper(s.Mapper)))
                        allR1Gates.Add(Tuple.Create(r1, g));
                    minX = Math.Min(minX, r1.boundary.L - 12);
                    maxX = Math.Max(maxX, r1.boundary.R + 12);
                    minY = Math.Min(minY, r1.boundary.T - 12);
                    maxY = Math.Max(maxY, r1.boundary.B + 12);
                }
                else
                {
                    var keep = orderedKeeps[k];
                    MarkLocalBox(allR1Int, keep.X, keep.Y, 8, 8, 8, win);
                    MarkLocalBox(allR1Pads, keep.X, keep.Y, 8, 8, 0, win);
                    minX = Math.Min(minX, keep.X - 20);
                    maxX = Math.Max(maxX, keep.X + 28);
                    minY = Math.Min(minY, keep.Y - 20);
                    maxY = Math.Max(maxY, keep.Y + 28);
                }
            }

            // Step B: Pre-solve minimal 2x2 internal divider + 2 wide friendly gates + Keep A<->Keep B dry highway
            // STRICTLY BEFORE placing ANY Ring 2 manufacturing pads!
            var preDiv = PreSolveAlliedDivider(scratch, win, r3Dom, r3OpenMargin9, orderedKeeps, owners, buildings, r1Plans,
                allR1Masonry, allR1StairM, allR1Pads, allR1GateApr, read, mapSize, null);
            if (preDiv == null) return null;

            var r1BeltPlus2 = new byte[tiles];
            var preDivWallDil2 = new byte[tiles];
            scratch.DilateMask(win.W, win.H, allR1Belt, 2, r1BeltPlus2);
            scratch.DilateMask(win.W, win.H, preDiv.WallMask, 2, preDivWallDil2);

            // Step C: Group-wide Ring 2 pad exclusion mask (NEVER touches divider, wide gates, inter-keep highway, or quarry/iron ox lanes!)
            List<int[]> preUnionHaulUnused;
            var preUnionMineralCorridor = ComputeMineralHaulCorridors(scratch, win, orderedKeeps, buildings, owners,
                null, null, 0, out preUnionHaulUnused);
            var r2PadForbid = new byte[tiles];
            for (int i = 0; i < tiles; i++)
            {
                if (r3Dom[i] == 0 || r3OpenMargin9[i] != 0 || allR1Int[i] != 0 ||
                    r1BeltPlus2[i] != 0 || allR1StairF[i] != 0 || allR1GateApr[i] != 0 ||
                    preDivWallDil2[i] != 0 || preDiv.GateApronMask[i] != 0 || preDiv.HighwayMask[i] != 0 ||
                    preUnionMineralCorridor[i] != 0)
                    r2PadForbid[i] = 1;
            }
            for (int gi = 0; gi < allR1Gates.Count; gi++)
            {
                var r1 = allR1Gates[gi].Item1;
                var g = allR1Gates[gi].Item2;
                int nx, ny; r1.GateDirection(g, out nx, out ny);
                if (nx == 0 && ny == 0) continue;
                int px = -ny, py = nx;
                for (int fwd = -2; fwd <= 27; fwd++)
                    for (int lat = -3; lat <= 3; lat++)
                        SetLocalBit(r2PadForbid, g.X + nx * fwd + px * lat, g.Y + ny * fwd + py * lat, win);
            }

            // Step D: Place up to 12 5x5 manufacturing pads per keep (24 total for 2 allied keeps)
            var info = new Ring2BlueprintInfo();
            var r2PadMask = new byte[tiles];
            for (int k = 0; k < orderedKeeps.Count; k++)
            {
                var keep = orderedKeeps[k];
                for (int p = 0; p < 12; p++)
                {
                    int px, py;
                    bool found = FindSpiralLocalPad(scratch, win, keep.X + 3, keep.Y + 3, 5, r2PadForbid,
                        16, 48, false, orderedKeeps, mapSize, out px, out py);
                    if (!found && win.LushMap)
                        found = FindSpiralLocalPad(scratch, win, keep.X + 3, keep.Y + 3, 5, r2PadForbid,
                            16, 48, true, orderedKeeps, mapSize, out px, out py);
                    if (!found) break;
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

            // Step E: Build fused Ring 2 source & domain masks (enclosing both R1s, mfg pads, wide divider gates & highway)
            var r1BeltPlus5 = new byte[tiles];
            scratch.DilateMask(win.W, win.H, allR1Belt, 5, r1BeltPlus5);
            Array.Clear(scratch.SourceMask, 0, tiles);
            Array.Clear(scratch.DomainMask, 0, tiles);
            Array.Clear(scratch.ProtectedMask, 0, tiles);
            for (int i = 0; i < tiles; i++)
            {
                bool nonBlocked = (scratch.TerrainFlags[i] & CastlePlanScratch.FlagBarrier) == 0 &&
                    (scratch.TerrainFlags[i] & CastlePlanScratch.FlagFord) == 0;
                if (allR1Int[i] != 0 || ((r1BeltPlus5[i] != 0 || preDiv.HighwayMask[i] != 0 || preDiv.GateApronMask[i] != 0) && nonBlocked))
                {
                    int wx = win.X0 + (i % win.W), wy = win.Y0 + (i / win.W);
                    if (WithinWallRadiusCap(wx, wy, orderedKeeps, mapSize))
                        scratch.SourceMask[i] = 1;
                }
            }
            foreach (var pad in info.ManufacturingPads)
            {
                for (int dy = -5; dy < 10; dy++)
                    for (int dx = -5; dx < 10; dx++)
                    {
                        int gx = pad.TopLeftX + dx, gy = pad.TopLeftY + dy;
                        int li = LocalIndex(gx, gy, win);
                        if (li >= 0 && (scratch.TerrainFlags[li] & CastlePlanScratch.FlagBarrier) == 0 &&
                            (scratch.TerrainFlags[li] & CastlePlanScratch.FlagFord) == 0 &&
                            WithinWallRadiusCap(gx, gy, orderedKeeps, mapSize))
                            scratch.SourceMask[li] = 1;
                    }
            }
            for (int gi = 0; gi < allR1Gates.Count; gi++)
            {
                var r1 = allR1Gates[gi].Item1;
                var g = allR1Gates[gi].Item2;
                int nx, ny; r1.GateDirection(g, out nx, out ny);
                if (nx == 0 && ny == 0) continue;
                int px = -ny, py = nx;
                for (int fwd = -2; fwd <= 14; fwd++)
                    for (int lat = -6; lat <= 6; lat++)
                    {
                        int gx = g.X + nx * fwd + px * lat, gy = g.Y + ny * fwd + py * lat;
                        int li = LocalIndex(gx, gy, win);
                        if (li >= 0 && (scratch.TerrainFlags[li] & CastlePlanScratch.FlagBarrier) == 0 &&
                            (scratch.TerrainFlags[li] & CastlePlanScratch.FlagFord) == 0 &&
                            WithinWallRadiusCap(gx, gy, orderedKeeps, mapSize))
                        {
                            scratch.SourceMask[li] = 1;
                            if (gx - 4 < minX) minX = gx - 4;
                            if (gx + 4 > maxX) maxX = gx + 4;
                            if (gy - 4 < minY) minY = gy - 4;
                            if (gy + 4 > maxY) maxY = gy + 4;
                        }
                    }
            }
            for (int g = 0; g < preDiv.WideGates.Count; g++)
            {
                var dg = preDiv.WideGates[g];
                if (dg.X - 10 < minX) minX = dg.X - 10;
                if (dg.X + 10 > maxX) maxX = dg.X + 10;
                if (dg.Y - 10 < minY) minY = dg.Y - 10;
                if (dg.Y + 10 > maxY) maxY = dg.Y + 10;
            }

            var coreSourceMask = new byte[tiles];
            Buffer.BlockCopy(scratch.SourceMask, 0, coreSourceMask, 0, tiles);
            var srcNear12 = new byte[tiles];
            scratch.DilateMask(win.W, win.H, coreSourceMask, Ring2QuarrySourceProximity, srcNear12);
            var quarryClusters = BuildQuarryTetherClusters(buildings, owners);
            ApplyPreSolveQuarryTetherCoEnclosure(quarryClusters, scratch, win, coreSourceMask, srcNear12,
                r3Dom, orderedKeeps, mapSize, ref minX, ref maxX, ref minY, ref maxY);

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
                if (allR1Masonry[i] != 0 || allR1Pads[i] != 0 || r2PadMask[i] != 0) protSeed[i] = 1;
            scratch.DilateMask(win.W, win.H, protSeed, 2, scratch.ProtectedMask);
            for (int i = 0; i < tiles; i++)
                if (allR1Int[i] != 0 || scratch.SourceMask[i] != 0) scratch.ProtectedMask[i] = 1;

            // Solve ONE fused union 2x2 Dinic (alpha=0) -> CleanInterior -> quarry+tether same-side enforcement -> ExtractContour (0 ford walls!)
            scratch.SolveMinCut(win.W, win.H, 2, 0, 0, win.LushMap, scratch.SourceMask, scratch.DomainMask, scratch.R2Mask);
            var keepSeeds = new int[orderedKeeps.Count];
            int seedCount = 0;
            for (int k = 0; k < orderedKeeps.Count; k++)
            {
                int si = FindDryCourtyardSeedLocal(scratch, win, orderedKeeps[k], r1Plans[k], null);
                if (si >= 0) keepSeeds[seedCount++] = si;
            }
            scratch.CleanInterior(win.W, win.H, scratch.R2Mask, scratch.ProtectedMask, keepSeeds, seedCount);
            EnforcePostSolveQuarryTetherSameSide(quarryClusters, scratch, win, coreSourceMask, srcNear12,
                r3Dom, r3OpenMargin6, orderedKeeps, mapSize, keepSeeds, seedCount, ref minX, ref maxX, ref minY, ref maxY);

            int builtCount, naturalCount;
            scratch.ExtractContour(win.W, win.H, scratch.R2Mask, out builtCount, out naturalCount);
            if (builtCount < 8) return null;

            var builtWall = new int[builtCount];
            Array.Copy(scratch.ContourBuf, builtWall, builtCount);

            // Detect active quarry/ox-tether/iron-mine -> stockpile ox corridors crossing Union Ring 2 contour
            List<int[]> r2HaulCrossings;
            var r2MineralCorridor = ComputeMineralHaulCorridors(scratch, win, orderedKeeps, buildings, owners,
                scratch.R2Mask, builtWall, builtCount, out r2HaulCrossings);

            // Place outer R2 gates aligned to ALL keeps' R1 gates + quarry/iron haul gates + +2 projecting towers (avoiding divider!)
            var gateTargets = new List<int[]>();
            for (int gi = 0; gi < allR1Gates.Count; gi++)
            {
                var r1 = allR1Gates[gi].Item1;
                var g = allR1Gates[gi].Item2;
                int nx, ny; r1.GateDirection(g, out nx, out ny);
                if (nx != 0 || ny != 0) gateTargets.Add(new[] { g.X + nx * 24, g.Y + ny * 24 });
            }
            if (gateTargets.Count < 2)
            {
                int gxAvg = (int)orderedKeeps.Average(k => k.X), gyAvg = (int)orderedKeeps.Average(k => k.Y);
                gateTargets.Add(new[] { enemy.X, enemy.Y });
                gateTargets.Add(new[] { gxAvg - (enemy.X - gxAvg), gyAvg - (enemy.Y - gyAvg) });
            }

            var walkBlock = new byte[tiles];
            var buildForbid = new byte[tiles];
            var r2PadDil1 = new byte[tiles];
            var r1BeltDil1 = new byte[tiles];
            var preDivWallDil1 = new byte[tiles];
            scratch.DilateMask(win.W, win.H, r2PadMask, 1, r2PadDil1);
            scratch.DilateMask(win.W, win.H, allR1Belt, 1, r1BeltDil1);
            scratch.DilateMask(win.W, win.H, preDiv.WallMask, 1, preDivWallDil1);
            for (int i = 0; i < tiles; i++)
            {
                if (allR1Masonry[i] != 0 || allR1StairM[i] != 0 || allR1Pads[i] != 0 || r2PadMask[i] != 0 || preDiv.WallMask[i] != 0)
                    walkBlock[i] = 1;
                if (walkBlock[i] != 0 || allR1StairF[i] != 0 || allR1GateApr[i] != 0 || allR1Int[i] != 0 ||
                    r1BeltDil1[i] != 0 || r2PadDil1[i] != 0 || preDivWallDil1[i] != 0 || preDiv.GateApronMask[i] != 0)
                    buildForbid[i] = 1;
            }

            var cSeeds = new List<int>();
            for (int gi = 0; gi < allR1Gates.Count; gi++)
            {
                var r1 = allR1Gates[gi].Item1;
                var g = allR1Gates[gi].Item2;
                int nx, ny; r1.GateDirection(g, out nx, out ny);
                int si = LocalIndex(g.X + nx * 5, g.Y + ny * 5, win);
                if (si >= 0) cSeeds.Add(si);
            }
            if (cSeeds.Count == 0 && seedCount > 0) cSeeds.Add(keepSeeds[0]);

            var innerRingList = r1Plans.Where(r => r != null).ToList();
            var placed = PlaceMinCutGatesAndTowers(scratch, win, scratch.R2Mask, builtWall, builtCount,
                gateTargets, 2, 4, enemy, orderedKeeps, mapSize, buildForbid, walkBlock, cSeeds, read,
                innerRingList, 14, r2HaulCrossings);
            if (placed.Gates.Count == 0) return null;

            // Compute single-owner outer R2 wall belt (excluding pre-solved divider & wide gates so 0 conflicts!)
            var forbidMasonry = new byte[tiles];
            for (int i = 0; i < tiles; i++)
            {
                int wx = win.X0 + (i % win.W), wy = win.Y0 + (i / win.W);
                bool baseForbid = allR1Masonry[i] != 0 || allR1Pads[i] != 0 || r2PadMask[i] != 0 ||
                    allR1StairM[i] != 0 || placed.StairMasonry[i] != 0 ||
                    preDiv.WallMask[i] != 0 || preDiv.GateApertureMask[i] != 0;
                if (baseForbid || !WithinWallRadiusCap(wx, wy, orderedKeeps, mapSize))
                    forbidMasonry[i] = 1;
                if (baseForbid || allR1StairF[i] != 0 || placed.StairReserve[i] != 0 ||
                    allR1GateApr[i] != 0 || placed.GateAprons[i] != 0 ||
                    preDivWallDil1[i] != 0 || preDiv.GateApronMask[i] != 0 || preDiv.HighwayMask[i] != 0 ||
                    r2MineralCorridor[i] != 0 ||
                    (scratch.TerrainFlags[i] & CastlePlanScratch.FlagResource) != 0)
                    scratch.GlobalForbidMoat[i] = 1;
            }
            // Allow R2 C1 contour tiles to stand even where preDiv intersects the outer contour (divider clips against R2 C1!)
            for (int k = 0; k < builtCount; k++)
            {
                int bi = builtWall[k];
                if (allR1Masonry[bi] == 0 && allR1Pads[bi] == 0 && r2PadMask[bi] == 0 &&
                    allR1StairM[bi] == 0 && placed.StairMasonry[bi] == 0)
                    forbidMasonry[bi] = 0;
            }

            int c1Cnt, c2Cnt, c3Cnt, crenelCnt, flushMoatCenters;
            scratch.ComputeSingleOwnerWallBelt(win.W, win.H, scratch.R2Mask, builtWall, builtCount,
                placed.GateCutC1, placed.GateCutBelt, placed.GateLocal,
                placed.TowerCells, placed.TowerWrapWall, placed.TowerWrapCrenel, placed.LookoutAdj,
                forbidMasonry, win.LushMap,
                out c1Cnt, out c2Cnt, out c3Cnt, out crenelCnt, out flushMoatCenters);

            // Clip pre-solved 2x2 divider strictly to r2_int \ (R1_masonry | R2_belt_masonry | pads | stairs)
            var clippedDivWallMask = new byte[tiles];
            var clippedDivWallSites = new List<Site>();
            var clippedDivGates = new List<Site>();
            var clippedDivGateAperture = new byte[tiles];
            for (int g = 0; g < preDiv.WideGates.Count; g++)
            {
                var dg = preDiv.WideGates[g];
                int gi = LocalIndex(dg.X, dg.Y, win);
                if (gi >= 0 && scratch.R2Mask[gi] != 0)
                    clippedDivGates.Add(dg);
            }
            for (int k = 0; k < preDiv.WallTiles.Count; k++)
            {
                int di = preDiv.WallTiles[k];
                if (scratch.R2Mask[di] == 0) continue;
                byte br = scratch.BeltRole[di];
                bool isRingMasonry = allR1Masonry[di] != 0 ||
                    br == CastlePlanScratch.RoleTower || br == CastlePlanScratch.RoleCourse1 ||
                    br == CastlePlanScratch.RoleCourse2 || br == CastlePlanScratch.RoleCourse3 || br == CastlePlanScratch.RoleCrenel;
                if (isRingMasonry || allR1Pads[di] != 0 || r2PadMask[di] != 0 || allR1StairM[di] != 0 || placed.StairMasonry[di] != 0)
                    continue;
                int wx = win.X0 + (di % win.W), wy = win.Y0 + (di / win.W);
                clippedDivWallMask[di] = 1;
                clippedDivWallSites.Add(new Site
                {
                    X = wx,
                    Y = wy,
                    Mapper = 25,
                    BeltRole = CastlePlanScratch.RoleDividerWall,
                    DividerSite = true
                });
            }
            for (int k = 0; k < preDiv.GateApertureTiles.Count; k++)
            {
                int ai = preDiv.GateApertureTiles[k];
                if (scratch.R2Mask[ai] != 0 && clippedDivWallMask[ai] == 0)
                    clippedDivGateAperture[ai] = 1;
            }

            // Trace & verify exact 3x3 dry access lanes on exact all_masonry (including clipped divider walls, ZERO gate subtraction!)
            var obsExact = new byte[tiles];
            for (int i = 0; i < tiles; i++)
            {
                byte br = scratch.BeltRole[i];
                bool isR2Masonry = br == CastlePlanScratch.RoleTower || br == CastlePlanScratch.RoleCourse1 ||
                    br == CastlePlanScratch.RoleCourse2 || br == CastlePlanScratch.RoleCourse3 || br == CastlePlanScratch.RoleCrenel;
                if (allR1Masonry[i] != 0 || isR2Masonry || clippedDivWallMask[i] != 0 ||
                    allR1StairM[i] != 0 || placed.StairMasonry[i] != 0 || allR1Pads[i] != 0 || r2PadMask[i] != 0)
                    obsExact[i] = 1;
            }
            scratch.BuildClearanceMask(win.W, win.H, obsExact, 1, scratch.ClearMask);

            var dryCorridor = new byte[tiles];
            for (int i = 0; i < tiles; i++)
                if ((placed.GateLocal[i] != 0 || preDiv.GateApronMask[i] != 0 || r2MineralCorridor[i] != 0) && obsExact[i] == 0)
                    dryCorridor[i] = 1;

            int failedRoutes = 0;
            var interKeepCorridorKeys = new HashSet<int>();
            Action<int, bool> lockPath = (pathLen, isInterKeep) =>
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
                            if (nx >= 0 && nx < win.W && obsExact[ro + nx] == 0)
                            {
                                dryCorridor[ro + nx] = 1;
                                if (isInterKeep) interKeepCorridorKeys.Add(Key(win.X0 + nx, win.Y0 + ny));
                            }
                        }
                    }
                }
            };

            var r2GoalX = new int[placed.Gates.Count];
            var r2GoalY = new int[placed.Gates.Count];
            for (int g = 0; g < placed.Gates.Count; g++) { r2GoalX[g] = placed.Gates[g].X - win.X0; r2GoalY[g] = placed.Gates[g].Y - win.Y0; }
            var oneGoalX = new int[1]; var oneGoalY = new int[1];

            for (int gi = 0; gi < allR1Gates.Count; gi++)
            {
                var r1 = allR1Gates[gi].Item1;
                var g = allR1Gates[gi].Item2;
                int nx, ny; r1.GateDirection(g, out nx, out ny);
                int pathLen;
                bool ok = scratch.BfsShortestPathClear(win.W, win.H, g.X - win.X0, g.Y - win.Y0,
                    r2GoalX, r2GoalY, placed.Gates.Count, scratch.ClearMask, out pathLen);
                if (!ok && (nx != 0 || ny != 0))
                    ok = scratch.BfsShortestPathClear(win.W, win.H, g.X + nx * 3 - win.X0, g.Y + ny * 3 - win.Y0,
                        r2GoalX, r2GoalY, placed.Gates.Count, scratch.ClearMask, out pathLen);
                if (ok) lockPath(pathLen, false);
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
                if (ok) lockPath(pathLen, false);
                else failedRoutes++;
            }

            // Verify A <-> B 3x3 dry pathing through the open wide friendly divider gates!
            bool abReachable = false;
            int abSteps = 0;
            if (preDiv.KeepADrySeed >= 0 && preDiv.KeepBDrySeed >= 0)
            {
                int sAx = preDiv.KeepADrySeed % win.W, sAy = preDiv.KeepADrySeed / win.W;
                oneGoalX[0] = preDiv.KeepBDrySeed % win.W;
                oneGoalY[0] = preDiv.KeepBDrySeed / win.W;
                int pathLen;
                abReachable = scratch.BfsShortestPathClear(win.W, win.H, sAx, sAy, oneGoalX, oneGoalY, 1, scratch.ClearMask, out pathLen);
                if (abReachable)
                {
                    abSteps = Math.Max(0, pathLen - 1);
                    lockPath(pathLen, true);
                }
                else
                {
                    failedRoutes++;
                }
            }

            // Verify closed-divider breach isolation (closing divider gates + R2 outer gates isolates A from B even with R1 gates OPEN!)
            var closedDivSolids = new byte[tiles];
            for (int i = 0; i < tiles; i++)
            {
                byte br = scratch.BeltRole[i];
                bool isR2Masonry = br == CastlePlanScratch.RoleTower || br == CastlePlanScratch.RoleCourse1 ||
                    br == CastlePlanScratch.RoleCourse2 || br == CastlePlanScratch.RoleCourse3 || br == CastlePlanScratch.RoleCrenel;
                bool isR2GateAp = br == CastlePlanScratch.RoleGateAperture;
                if (isR2Masonry || isR2GateAp || clippedDivWallMask[i] != 0 || clippedDivGateAperture[i] != 0)
                    closedDivSolids[i] = 1;
            }
            bool dividerIsolated = scratch.VerifyClosedDividerIsolated(win.W, win.H, preDiv.KeepADrySeed, preDiv.KeepBDrySeed, closedDivSolids);

            // Build final Allied Union Ring 2 TeamEnclosure
            string unionGroup = FormatUnionGroup(orderedKeeps);
            string dividerTag = FormatDividerTag(orderedKeeps, 2, clippedDivWallSites.Count > 0 || clippedDivGates.Count > 0);
            var plan = new TeamEnclosure(orderedKeeps);
            plan.NaturalTiles = naturalCount;
            plan.PlanStage = 2;
            plan.UnionGroup = unionGroup;
            plan.DividerTag = dividerTag;
            plan.IsLushMap = win.LushMap;
            LockInteriorMetadata(plan, scratch, win, scratch.R2Mask);

            // Step H (Owner Decision 5A): Reserve up to 240 fertile farm tiles on lush maps BEFORE finalizing moats!
            if (win.LushMap)
            {
                var r2WallMasonry = new byte[tiles];
                for (int i = 0; i < tiles; i++)
                {
                    byte br = scratch.BeltRole[i];
                    if (allR1Masonry[i] != 0 || clippedDivWallMask[i] != 0 ||
                        br == CastlePlanScratch.RoleTower || br == CastlePlanScratch.RoleCourse1 ||
                        br == CastlePlanScratch.RoleCourse2 || br == CastlePlanScratch.RoleCourse3 || br == CastlePlanScratch.RoleCrenel)
                        r2WallMasonry[i] = 1;
                }
                var r2WorkBank = new byte[tiles];
                scratch.DilateMask(win.W, win.H, r2WallMasonry, 1, r2WorkBank);
                var farmForbid = new byte[tiles];
                for (int i = 0; i < tiles; i++)
                {
                    if (obsExact[i] != 0 || r2WorkBank[i] != 0 || dryCorridor[i] != 0 ||
                        allR1GateApr[i] != 0 || placed.GateAprons[i] != 0 || placed.GateLocal[i] != 0 ||
                        allR1StairF[i] != 0 || placed.StairReserve[i] != 0 ||
                        preDivWallDil1[i] != 0 || preDiv.GateApronMask[i] != 0 || preDiv.HighwayMask[i] != 0)
                        farmForbid[i] = 1;
                }
                ReserveLushInnerFarmTiles(scratch, win, orderedKeeps, scratch.R2Mask, allR1Int, farmForbid, null, plan.InnerFarmReserve);
                if (plan.InnerFarmReserve.Count > 0)
                {
                    for (int k = 0; k < r1Plans.Length; k++)
                        if (r1Plans[k] != null) r1Plans[k].ExcludeFlushMoatTiles(plan.InnerFarmReserve);
                }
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

            // Commit clipped 2x2 internal divider walls & 2 wide friendly gates (GATE_STONE2A/B, 20 stone)
            var unionInfo = new AlliedUnionInfo
            {
                UnionGroup = unionGroup,
                DividerTag = dividerTag,
                Stage = 2,
                KeepDistance = keepDist,
                TerritoryGap = territoryGap,
                FusedRing2 = true,
                FusedRing3 = false,
                UnionOuterWallTiles = plan.BeltInfo.Course1Sites.Count,
                KeepToKeepDryReachable = abReachable,
                KeepToKeepDrySteps = abSteps,
                DividerClosedIsolated = dividerIsolated
            };
            foreach (int k in interKeepCorridorKeys) unionInfo.InterKeepCorridorTiles.Add(k);

            foreach (var dg in clippedDivGates)
            {
                plan.Sites.Add(dg);
                unionInfo.DividerGateSites.Add(dg);
                int dk = Key(dg.X, dg.Y);
                if (!plan.BeltInfo.RoleByKey.ContainsKey(dk))
                    plan.BeltInfo.RoleByKey[dk] = CastlePlanScratch.RoleDividerGate;
                for (int dy = -4; dy <= 4; dy++)
                    for (int dx = -4; dx <= 4; dx++)
                        if (GameWorld.ContainsCoordinate(dg.X + dx, dg.Y + dy))
                        {
                            int ak = Key(dg.X + dx, dg.Y + dy);
                            unionInfo.DividerExclusionTiles.Add(ak);
                            plan.reserved.Add(ak);
                        }
            }
            int divFordWalls = 0;
            foreach (var dw in clippedDivWallSites)
            {
                plan.Sites.Add(dw);
                unionInfo.DividerWallSites.Add(dw);
                int dk = Key(dw.X, dw.Y);
                unionInfo.DividerWallTiles.Add(dk);
                if (!plan.BeltInfo.RoleByKey.ContainsKey(dk))
                    plan.BeltInfo.RoleByKey[dk] = CastlePlanScratch.RoleDividerWall;
                int li = LocalIndex(dw.X, dw.Y, win);
                if (li >= 0 && (scratch.TerrainFlags[li] & CastlePlanScratch.FlagFord) != 0) divFordWalls++;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        if (GameWorld.ContainsCoordinate(dw.X + dx, dw.Y + dy))
                        {
                            int ak = Key(dw.X + dx, dw.Y + dy);
                            unionInfo.DividerExclusionTiles.Add(ak);
                            plan.reserved.Add(ak);
                        }
            }
            for (int k = 0; k < preDiv.GateApertureTiles.Count; k++)
            {
                int ai = preDiv.GateApertureTiles[k];
                if (clippedDivGateAperture[ai] != 0)
                    unionInfo.DividerGateApertureTiles.Add(Key(win.X0 + (ai % win.W), win.Y0 + (ai / win.W)));
            }
            unionInfo.DividerWallTilesCount = clippedDivWallSites.Count;
            unionInfo.DividerGateCount = clippedDivGates.Count;
            unionInfo.DividerFordWallCount = divFordWalls;
            plan.DeduplicateSites();

            // Keep R2 manufacturing pads buildable in plan.reserved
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
            plan.UnionInfo = unionInfo;
            plan.PopulateDividerExclusion();
            for (int k = 0; k < r1Plans.Length; k++)
            {
                if (r1Plans[k] != null)
                {
                    r1Plans[k].ExcludeFlushMoatTiles(unionInfo.DividerExclusionTiles);
                    r1Plans[k].ExcludeFlushMoatTiles(unionInfo.InterKeepCorridorTiles);
                }
            }
            return plan;
        }

        // Phase 3 (Owner Decision 2A): Shared Allied Union Ring 3 Max-Area Weighted Min-Cut
        // with pre-pad 2x2 internal divider clipped strictly to r3_int \ ring_m + 2 wide friendly
        // gates (GATE_STONE2A/B, 20 stone) + connected 6x6 Ring 3 overflow pads.
        public static TeamEnclosure PlanAlliedUnionRing3(List<Building> keeps, Building enemy, IList<Building> buildings,
            Func<int, int, E.LogicDebugInfo> read, IList<TeamEnclosure> ring1Plans, TeamEnclosure ring2Union,
            CastlePlanScratch scratch = null, int mapSize = 800,
            IList<TeamEnclosure> soloRing3PlansForGapCheck = null,
            bool computeSoloComparison = false)
        {
            if (keeps == null || keeps.Count < 2 || enemy == null || buildings == null || read == null)
                return null;
            var orderedKeeps = keeps.OrderBy(k => k.Owner).ToList();
            int keepDist, territoryGap;
            if (!CanFormAlliedUnion(orderedKeeps, soloRing3PlansForGapCheck, out keepDist, out territoryGap))
                return null;

            var sw = Stopwatch.StartNew();
            if (scratch == null) scratch = new CastlePlanScratch();

            var r1Plans = ResolveAlliedRing1Plans(orderedKeeps, enemy, buildings, read, ring1Plans, mapSize);
            List<Building> enemies; HashSet<int> owners; int r3Max;
            var win = LoadScratchTerrain(scratch, orderedKeeps, enemy, buildings, read, mapSize, out enemies, out owners, out r3Max);
            int tiles = win.W * win.H;

            var r3Dom = new byte[tiles];
            Buffer.BlockCopy(scratch.DomainMask, 0, r3Dom, 0, tiles);
            if (soloRing3PlansForGapCheck == null &&
                !CheckTerritoriesWithinGap(scratch, win, r3Dom, orderedKeeps, owners, read, r3Max, AlliedUnionMaxTerritoryGap))
                return null;

            // Combine ALL keeps' Ring 1 masks
            var allR1Int = new byte[tiles]; var allR1Masonry = new byte[tiles]; var allR1Belt = new byte[tiles];
            var allR1StairM = new byte[tiles]; var allR1StairF = new byte[tiles]; var allR1Pads = new byte[tiles]; var allR1GateApr = new byte[tiles];
            for (int k = 0; k < orderedKeeps.Count; k++)
            {
                if (r1Plans[k] != null)
                    MarkEnclosureIntoMasks(r1Plans[k], win, allR1Int, allR1Masonry, allR1Belt, allR1StairM, allR1StairF, allR1Pads, allR1GateApr);
                else
                    MarkLocalBox(allR1Pads, orderedKeeps[k].X, orderedKeeps[k].Y, 8, 8, 0, win);
            }

            // Mark Ring 2 union masks (EXCLUDING Ring 2 divider sites from r2Masonry so the full divider solves cleanly!)
            var r2Int = new byte[tiles]; var r2Masonry = new byte[tiles]; var r2Belt = new byte[tiles];
            var r2StairM = new byte[tiles]; var r2StairF = new byte[tiles]; var r2Pads = new byte[tiles]; var r2GateApr = new byte[tiles];
            if (ring2Union != null)
            {
                MarkEnclosureIntoMasks(ring2Union, win, r2Int, r2Masonry, r2Belt, r2StairM, r2StairF, r2Pads, r2GateApr);
                // Remove divider sites from r2Masonry/r2Belt so Ring 3 clips the divider strictly against outer ring masonry!
                foreach (var ds in ring2Union.Sites.Where(s => s.DividerSite))
                {
                    int li = LocalIndex(ds.X, ds.Y, win);
                    if (li >= 0) { r2Masonry[li] = 0; r2Belt[li] = 0; }
                }
            }

            // Pre-solve 2x2 internal divider strictly inside Union_Interior (r3Dom), reusing Ring 2's wide friendly gates!
            var preferredDivGates = ring2Union != null
                ? ring2Union.Sites.Where(s => s.DividerSite && GateMapper(s.Mapper)).ToList()
                : null;
            var preDiv = PreSolveAlliedDivider(scratch, win, r3Dom, null, orderedKeeps, owners, buildings, r1Plans,
                allR1Masonry, allR1StairM, allR1Pads, allR1GateApr, read, mapSize, preferredDivGates);
            if (preDiv == null) return null;

            // Build R3 source mask covering R2_int | dilate(R2_masonry, 4) | dilate(R2_belt, 2) | R1 | divider gate aprons
            var innerInt = ring2Union != null ? r2Int : allR1Int;
            var innerMasonry = ring2Union != null ? r2Masonry : allR1Masonry;
            var innerBelt = ring2Union != null ? r2Belt : allR1Belt;

            var innerMasonryDil4 = new byte[tiles];
            var innerBeltDil2 = new byte[tiles];
            var innerMasonryDil2 = new byte[tiles];
            scratch.DilateMask(win.W, win.H, innerMasonry, 4, innerMasonryDil4);
            scratch.DilateMask(win.W, win.H, innerBelt, 2, innerBeltDil2);
            scratch.DilateMask(win.W, win.H, innerMasonry, 2, innerMasonryDil2);

            Array.Clear(scratch.SourceMask, 0, tiles);
            Array.Clear(scratch.ProtectedMask, 0, tiles);
            Buffer.BlockCopy(r3Dom, 0, scratch.DomainMask, 0, tiles);
            for (int i = 0; i < tiles; i++)
            {
                bool nonBlocked = (scratch.TerrainFlags[i] & CastlePlanScratch.FlagBarrier) == 0 &&
                    (scratch.TerrainFlags[i] & CastlePlanScratch.FlagFord) == 0;
                bool inSrc = innerInt[i] != 0 || allR1Int[i] != 0 ||
                    ((innerMasonryDil4[i] != 0 || innerBeltDil2[i] != 0 || preDiv.GateApronMask[i] != 0) && nonBlocked);
                if (inSrc)
                {
                    int wx = win.X0 + (i % win.W), wy = win.Y0 + (i / win.W);
                    if (WithinWallRadiusCap(wx, wy, orderedKeeps, mapSize))
                    {
                        scratch.SourceMask[i] = 1;
                        scratch.DomainMask[i] = 1;
                    }
                }
                if ((innerInt[i] != 0 || allR1Int[i] != 0 || innerMasonryDil2[i] != 0) &&
                    (scratch.TerrainFlags[i] & CastlePlanScratch.FlagFord) == 0)
                    scratch.ProtectedMask[i] = 1;
            }

            var r2OuterGates = ring2Union != null
                ? ring2Union.Sites.Where(s => GateMapper(s.Mapper) && !s.DividerSite).ToList()
                : new List<Site>();
            foreach (var g in r2OuterGates)
            {
                int nx, ny; ring2Union.GateDirection(g, out nx, out ny);
                if (nx == 0 && ny == 0) continue;
                int px = -ny, py = nx;
                for (int fwd = -2; fwd <= 16; fwd++)
                    for (int lat = -8; lat <= 8; lat++)
                    {
                        int gx = g.X + nx * fwd + px * lat, gy = g.Y + ny * fwd + py * lat;
                        int li = LocalIndex(gx, gy, win);
                        if (li >= 0 && (scratch.TerrainFlags[li] & CastlePlanScratch.FlagBarrier) == 0 &&
                            (scratch.TerrainFlags[li] & CastlePlanScratch.FlagFord) == 0 &&
                            WithinWallRadiusCap(gx, gy, orderedKeeps, mapSize))
                        {
                            scratch.SourceMask[li] = 1;
                            scratch.DomainMask[li] = 1;
                            scratch.ProtectedMask[li] = 1;
                        }
                    }
            }

            // Solve ONE fused union 4x4 weighted min-cut (alphaBuild=12, alphaRes=26) -> CleanInterior -> ExtractContour (0 ford walls!)
            scratch.SolveMinCut(win.W, win.H, 4, 12, 26, win.LushMap, scratch.SourceMask, scratch.DomainMask, scratch.R3Mask);
            var keepSeeds = new int[orderedKeeps.Count];
            int seedCount = 0;
            for (int k = 0; k < orderedKeeps.Count; k++)
            {
                int si = FindDryCourtyardSeedLocal(scratch, win, orderedKeeps[k], r1Plans[k], null);
                if (si >= 0) keepSeeds[seedCount++] = si;
            }
            scratch.CleanInterior(win.W, win.H, scratch.R3Mask, scratch.ProtectedMask, keepSeeds, seedCount);

            int builtCount, naturalCount;
            scratch.ExtractContour(win.W, win.H, scratch.R3Mask, out builtCount, out naturalCount);
            if (builtCount < 8) return null;

            var builtWall = new int[builtCount];
            Array.Copy(scratch.ContourBuf, builtWall, builtCount);

            // Detect active quarry/ox-tether/iron-mine -> stockpile ox corridors crossing Union Ring 3 contour
            List<int[]> r3HaulCrossings;
            var r3MineralCorridor = ComputeMineralHaulCorridors(scratch, win, orderedKeeps, buildings, owners,
                scratch.R3Mask, builtWall, builtCount, out r3HaulCrossings);

            // Place R3 outer gates (enemy-facing + aligned to west/east R2 gates + quarry/iron haul gates!) + +2 projecting towers with verified stairs
            var gateTargets = new List<int[]> { new[] { enemy.X, enemy.Y } };
            if (r2OuterGates.Count >= 2)
            {
                var gWest = r2OuterGates.OrderBy(g => g.X).ThenBy(g => g.Y).First();
                var gEast = r2OuterGates.OrderByDescending(g => g.X).ThenByDescending(g => g.Y).First();
                int wxN, wyN; ring2Union.GateDirection(gWest, out wxN, out wyN);
                if (wxN != 0 || wyN != 0) gateTargets.Add(new[] { gWest.X + wxN * 36, gWest.Y + wyN * 36 });
                int exN, eyN; ring2Union.GateDirection(gEast, out exN, out eyN);
                if (exN != 0 || eyN != 0) gateTargets.Add(new[] { gEast.X + exN * 36, gEast.Y + eyN * 36 });
            }
            else
            {
                for (int g = 0; g < r2OuterGates.Count && gateTargets.Count < 3; g++)
                {
                    int nx, ny; ring2Union.GateDirection(r2OuterGates[g], out nx, out ny);
                    if (nx != 0 || ny != 0) gateTargets.Add(new[] { r2OuterGates[g].X + nx * 36, r2OuterGates[g].Y + ny * 36 });
                }
            }
            if (gateTargets.Count < 2)
            {
                int gxAvg = (int)orderedKeeps.Average(k => k.X), gyAvg = (int)orderedKeeps.Average(k => k.Y);
                gateTargets.Add(new[] { gxAvg - (enemy.X - gxAvg), gyAvg - (enemy.Y - gyAvg) });
            }

            var walkBlock = new byte[tiles];
            var buildForbid = new byte[tiles];
            var r2PadDil1 = new byte[tiles];
            var innerBeltDil1 = new byte[tiles];
            var preDivWallDil1 = new byte[tiles];
            scratch.DilateMask(win.W, win.H, r2Pads, 1, r2PadDil1);
            scratch.DilateMask(win.W, win.H, innerBelt, 1, innerBeltDil1);
            scratch.DilateMask(win.W, win.H, preDiv.WallMask, 1, preDivWallDil1);
            for (int i = 0; i < tiles; i++)
            {
                if (allR1Masonry[i] != 0 || r2Masonry[i] != 0 || allR1StairM[i] != 0 || r2StairM[i] != 0 ||
                    allR1Pads[i] != 0 || r2Pads[i] != 0 || preDiv.WallMask[i] != 0)
                    walkBlock[i] = 1;
                if (walkBlock[i] != 0 || allR1StairF[i] != 0 || r2StairF[i] != 0 || allR1GateApr[i] != 0 ||
                    r2GateApr[i] != 0 || allR1Int[i] != 0 || r2Int[i] != 0 || innerBeltDil1[i] != 0 ||
                    r2PadDil1[i] != 0 || preDivWallDil1[i] != 0 || preDiv.GateApronMask[i] != 0)
                    buildForbid[i] = 1;
            }

            var cSeeds = new List<int>();
            foreach (var g in r2OuterGates)
            {
                int nx, ny; ring2Union.GateDirection(g, out nx, out ny);
                int si = LocalIndex(g.X + nx * 8, g.Y + ny * 8, win);
                if (si >= 0) cSeeds.Add(si);
            }
            if (cSeeds.Count == 0 && seedCount > 0) cSeeds.Add(keepSeeds[0]);

            int nSq3 = Math.Max(2, Math.Min(6, builtCount / 75 + 1));
            int nLk3 = Math.Max(3, Math.Min(10, builtCount / 45 + 1));
            var innerRings = new List<TeamEnclosure>();
            for (int k = 0; k < r1Plans.Length; k++) if (r1Plans[k] != null) innerRings.Add(r1Plans[k]);
            if (ring2Union != null) innerRings.Add(ring2Union);

            var placed = PlaceMinCutGatesAndTowers(scratch, win, scratch.R3Mask, builtWall, builtCount,
                gateTargets, nSq3, nLk3, enemy, orderedKeeps, mapSize, buildForbid, walkBlock, cSeeds, read,
                innerRings, 18, r3HaulCrossings);
            if (placed.Gates.Count == 0) return null;

            // Compute single-owner R3 outer wall belt (excluding pre-solved divider from C2/C3/Crenel/FlushMoat!)
            var forbidMasonry = new byte[tiles];
            for (int i = 0; i < tiles; i++)
            {
                int wx = win.X0 + (i % win.W), wy = win.Y0 + (i / win.W);
                bool baseForbid = allR1Masonry[i] != 0 || r2Masonry[i] != 0 || allR1Pads[i] != 0 || r2Pads[i] != 0 ||
                    allR1StairM[i] != 0 || r2StairM[i] != 0 || placed.StairMasonry[i] != 0 ||
                    preDiv.WallMask[i] != 0 || preDiv.GateApertureMask[i] != 0;
                if (baseForbid || !WithinWallRadiusCap(wx, wy, orderedKeeps, mapSize))
                    forbidMasonry[i] = 1;
                if (baseForbid || allR1StairF[i] != 0 || r2StairF[i] != 0 || placed.StairReserve[i] != 0 ||
                    allR1GateApr[i] != 0 || r2GateApr[i] != 0 || placed.GateAprons[i] != 0 ||
                    preDivWallDil1[i] != 0 || preDiv.GateApronMask[i] != 0 || preDiv.HighwayMask[i] != 0 ||
                    r3MineralCorridor[i] != 0 ||
                    (scratch.TerrainFlags[i] & CastlePlanScratch.FlagResource) != 0)
                    scratch.GlobalForbidMoat[i] = 1;
            }
            for (int k = 0; k < builtCount; k++)
            {
                int bi = builtWall[k];
                if (allR1Masonry[bi] == 0 && r2Masonry[bi] == 0 && allR1Pads[bi] == 0 && r2Pads[bi] == 0 &&
                    allR1StairM[bi] == 0 && r2StairM[bi] == 0 && placed.StairMasonry[bi] == 0)
                    forbidMasonry[bi] = 0;
            }

            int c1Cnt, c2Cnt, c3Cnt, crenelCnt, flushMoatCenters;
            scratch.ComputeSingleOwnerWallBelt(win.W, win.H, scratch.R3Mask, builtWall, builtCount,
                placed.GateCutC1, placed.GateCutBelt, placed.GateLocal,
                placed.TowerCells, placed.TowerWrapWall, placed.TowerWrapCrenel, placed.LookoutAdj,
                forbidMasonry, win.LushMap,
                out c1Cnt, out c2Cnt, out c3Cnt, out crenelCnt, out flushMoatCenters);

            // Clip pre-solved 2x2 internal divider strictly to r3_int \ all_ring_masonry!
            var allRingMasonry = new byte[tiles];
            for (int i = 0; i < tiles; i++)
            {
                byte br = scratch.BeltRole[i];
                bool isR3Masonry = br == CastlePlanScratch.RoleTower || br == CastlePlanScratch.RoleCourse1 ||
                    br == CastlePlanScratch.RoleCourse2 || br == CastlePlanScratch.RoleCourse3 || br == CastlePlanScratch.RoleCrenel;
                if (allR1Masonry[i] != 0 || r2Masonry[i] != 0 || isR3Masonry)
                    allRingMasonry[i] = 1;
            }

            var clippedDivWallMask = new byte[tiles];
            var clippedDivWallSites = new List<Site>();
            var clippedDivGates = new List<Site>();
            var clippedDivGateAperture = new byte[tiles];
            for (int g = 0; g < preDiv.WideGates.Count; g++)
            {
                var dg = preDiv.WideGates[g];
                int gi = LocalIndex(dg.X, dg.Y, win);
                if (gi >= 0 && scratch.R3Mask[gi] != 0)
                    clippedDivGates.Add(dg);
            }
            for (int k = 0; k < preDiv.WallTiles.Count; k++)
            {
                int di = preDiv.WallTiles[k];
                if (scratch.R3Mask[di] == 0 || allRingMasonry[di] != 0) continue;
                if (allR1Pads[di] != 0 || r2Pads[di] != 0 || allR1StairM[di] != 0 || r2StairM[di] != 0 || placed.StairMasonry[di] != 0)
                    continue;
                int wx = win.X0 + (di % win.W), wy = win.Y0 + (di / win.W);
                clippedDivWallMask[di] = 1;
                clippedDivWallSites.Add(new Site
                {
                    X = wx,
                    Y = wy,
                    Mapper = 25,
                    BeltRole = CastlePlanScratch.RoleDividerWall,
                    DividerSite = true
                });
            }
            for (int k = 0; k < preDiv.GateApertureTiles.Count; k++)
            {
                int ai = preDiv.GateApertureTiles[k];
                if (scratch.R3Mask[ai] != 0 && allRingMasonry[ai] == 0 && clippedDivWallMask[ai] == 0)
                    clippedDivGateAperture[ai] = 1;
            }

            // Trace & lock exact 3x3 dry access lanes on exact all_masonry (ZERO global gate subtraction!)
            var allMasonry = new byte[tiles];
            var obsExact = new byte[tiles];
            for (int i = 0; i < tiles; i++)
            {
                if (allRingMasonry[i] != 0 || clippedDivWallMask[i] != 0) allMasonry[i] = 1;
                if (allMasonry[i] != 0 || allR1StairM[i] != 0 || r2StairM[i] != 0 || placed.StairMasonry[i] != 0 ||
                    allR1Pads[i] != 0 || r2Pads[i] != 0)
                    obsExact[i] = 1;
            }
            scratch.BuildClearanceMask(win.W, win.H, obsExact, 1, scratch.ClearMask);

            var dryCorridor = new byte[tiles];
            for (int i = 0; i < tiles; i++)
                if ((placed.GateLocal[i] != 0 || preDiv.GateApronMask[i] != 0 || r3MineralCorridor[i] != 0) && obsExact[i] == 0)
                    dryCorridor[i] = 1;

            int failedRoutes = 0;
            var interKeepCorridorKeys = new HashSet<int>();
            Action<int, bool> lockPath = (pathLen, isInterKeep) =>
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
                            if (nx >= 0 && nx < win.W && obsExact[ro + nx] == 0)
                            {
                                dryCorridor[ro + nx] = 1;
                                if (isInterKeep) interKeepCorridorKeys.Add(Key(win.X0 + nx, win.Y0 + ny));
                            }
                        }
                    }
                }
            };

            var r3GoalX = new int[placed.Gates.Count];
            var r3GoalY = new int[placed.Gates.Count];
            for (int g = 0; g < placed.Gates.Count; g++) { r3GoalX[g] = placed.Gates[g].X - win.X0; r3GoalY[g] = placed.Gates[g].Y - win.Y0; }
            var oneGoalX = new int[1]; var oneGoalY = new int[1];

            foreach (var g in r2OuterGates)
            {
                int nx, ny; ring2Union.GateDirection(g, out nx, out ny);
                int pathLen;
                bool ok = scratch.BfsShortestPathClear(win.W, win.H, g.X - win.X0, g.Y - win.Y0,
                    r3GoalX, r3GoalY, placed.Gates.Count, scratch.ClearMask, out pathLen);
                if (!ok && (nx != 0 || ny != 0))
                    ok = scratch.BfsShortestPathClear(win.W, win.H, g.X + nx * 3 - win.X0, g.Y + ny * 3 - win.Y0,
                        r3GoalX, r3GoalY, placed.Gates.Count, scratch.ClearMask, out pathLen);
                if (ok) lockPath(pathLen, false);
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
                if (ok) lockPath(pathLen, false);
                else failedRoutes++;
            }

            // Verify A <-> B 3x3 dry pathing through the 2 wide friendly divider gates!
            bool abReachable = false;
            int abSteps = 0;
            if (preDiv.KeepADrySeed >= 0 && preDiv.KeepBDrySeed >= 0)
            {
                int sAx = preDiv.KeepADrySeed % win.W, sAy = preDiv.KeepADrySeed / win.W;
                oneGoalX[0] = preDiv.KeepBDrySeed % win.W;
                oneGoalY[0] = preDiv.KeepBDrySeed / win.W;
                int pathLen;
                abReachable = scratch.BfsShortestPathClear(win.W, win.H, sAx, sAy, oneGoalX, oneGoalY, 1, scratch.ClearMask, out pathLen);
                if (abReachable)
                {
                    abSteps = Math.Max(0, pathLen - 1);
                    lockPath(pathLen, true);
                }
                else
                {
                    failedRoutes++;
                }
            }

            // Verify closed-divider breach isolation (closing ONLY divider gates + R3 outer gates isolates A from B even with R1 & R2 gates OPEN!)
            var closedDivSolids = new byte[tiles];
            for (int i = 0; i < tiles; i++)
            {
                byte br = scratch.BeltRole[i];
                bool isR3GateAp = br == CastlePlanScratch.RoleGateAperture;
                if (allMasonry[i] != 0 || isR3GateAp || clippedDivGateAperture[i] != 0)
                    closedDivSolids[i] = 1;
            }
            bool dividerIsolated = scratch.VerifyClosedDividerIsolated(win.W, win.H, preDiv.KeepADrySeed, preDiv.KeepBDrySeed, closedDivSolids);

            // Build TeamEnclosure & single-owner belt info
            string unionGroup = FormatUnionGroup(orderedKeeps);
            string dividerTag = FormatDividerTag(orderedKeeps, 3, clippedDivWallSites.Count > 0 || clippedDivGates.Count > 0);
            var info = new Ring3BlueprintInfo { MaxRadiusUsed = r3Max };
            var plan = new TeamEnclosure(orderedKeeps);
            plan.NaturalTiles = naturalCount;
            plan.PlanStage = 3;
            plan.UnionGroup = unionGroup;
            plan.DividerTag = dividerTag;
            plan.IsLushMap = win.LushMap;
            LockInteriorMetadata(plan, scratch, win, scratch.R3Mask);

            // Step H (Owner Decision 5A): Reserve up to 240 fertile inner farm tiles on lush maps
            // STRICTLY OUTSIDE pads, lanes, divider/highway, stairs, masonry/work banks, and minerals,
            // BEFORE finalizing atomic 3x3 moats & connected Ring 3 overflow pads!
            var masonryWorkBank = new byte[tiles];
            scratch.DilateMask(win.W, win.H, allMasonry, 1, masonryWorkBank);
            var innerFarmMask = new byte[tiles];
            if (win.LushMap)
            {
                var farmForbid = new byte[tiles];
                for (int i = 0; i < tiles; i++)
                {
                    if (obsExact[i] != 0 || masonryWorkBank[i] != 0 || dryCorridor[i] != 0 ||
                        allR1StairF[i] != 0 || r2StairF[i] != 0 || placed.StairReserve[i] != 0 ||
                        allR1GateApr[i] != 0 || r2GateApr[i] != 0 || placed.GateAprons[i] != 0 || placed.GateLocal[i] != 0 ||
                        preDivWallDil1[i] != 0 || preDiv.GateApronMask[i] != 0 || preDiv.HighwayMask[i] != 0)
                        farmForbid[i] = 1;
                }
                if (ring2Union != null && ring2Union.Ring2Info != null)
                    foreach (int dk in ring2Union.Ring2Info.DryCorridorTiles) SetLocalBit(farmForbid, dk / Width, dk % Width, win);
                ReserveLushInnerFarmTiles(scratch, win, orderedKeeps, scratch.R3Mask, allR1Int, farmForbid, innerFarmMask, plan.InnerFarmReserve);
                if (plan.InnerFarmReserve.Count > 0)
                {
                    for (int k = 0; k < r1Plans.Length; k++)
                        if (r1Plans[k] != null) r1Plans[k].ExcludeFlushMoatTiles(plan.InnerFarmReserve);
                    if (ring2Union != null) ring2Union.ExcludeFlushMoatTiles(plan.InnerFarmReserve);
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
            foreach (var wSite in plan.BeltInfo.Course1Sites)
                plan.Sites.Add(wSite);
            plan.DeduplicateSites();

            // Commit clipped 2x2 internal divider walls & 2 wide friendly gates (GATE_STONE2A/B, 20 stone)
            var unionInfo = new AlliedUnionInfo
            {
                UnionGroup = unionGroup,
                DividerTag = dividerTag,
                Stage = 3,
                KeepDistance = keepDist,
                TerritoryGap = territoryGap,
                FusedRing2 = ring2Union != null && ring2Union.IsAlliedUnion,
                FusedRing3 = true,
                UnionOuterWallTiles = plan.BeltInfo.Course1Sites.Count,
                KeepToKeepDryReachable = abReachable,
                KeepToKeepDrySteps = abSteps,
                DividerClosedIsolated = dividerIsolated
            };
            foreach (int k in interKeepCorridorKeys) unionInfo.InterKeepCorridorTiles.Add(k);

            foreach (var dg in clippedDivGates)
            {
                plan.Sites.Add(dg);
                unionInfo.DividerGateSites.Add(dg);
                int dk = Key(dg.X, dg.Y);
                if (!plan.BeltInfo.RoleByKey.ContainsKey(dk))
                    plan.BeltInfo.RoleByKey[dk] = CastlePlanScratch.RoleDividerGate;
                for (int dy = -4; dy <= 4; dy++)
                    for (int dx = -4; dx <= 4; dx++)
                        if (GameWorld.ContainsCoordinate(dg.X + dx, dg.Y + dy))
                        {
                            int ak = Key(dg.X + dx, dg.Y + dy);
                            unionInfo.DividerExclusionTiles.Add(ak);
                            plan.reserved.Add(ak);
                        }
            }
            int divFordWalls = 0;
            foreach (var dw in clippedDivWallSites)
            {
                plan.Sites.Add(dw);
                unionInfo.DividerWallSites.Add(dw);
                int dk = Key(dw.X, dw.Y);
                unionInfo.DividerWallTiles.Add(dk);
                if (!plan.BeltInfo.RoleByKey.ContainsKey(dk))
                    plan.BeltInfo.RoleByKey[dk] = CastlePlanScratch.RoleDividerWall;
                int li = LocalIndex(dw.X, dw.Y, win);
                if (li >= 0 && (scratch.TerrainFlags[li] & CastlePlanScratch.FlagFord) != 0) divFordWalls++;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        if (GameWorld.ContainsCoordinate(dw.X + dx, dw.Y + dy))
                        {
                            int ak = Key(dw.X + dx, dw.Y + dy);
                            unionInfo.DividerExclusionTiles.Add(ak);
                            plan.reserved.Add(ak);
                        }
            }
            for (int k = 0; k < preDiv.GateApertureTiles.Count; k++)
            {
                int ai = preDiv.GateApertureTiles[k];
                if (clippedDivGateAperture[ai] != 0)
                    unionInfo.DividerGateApertureTiles.Add(Key(win.X0 + (ai % win.W), win.Y0 + (ai / win.W)));
            }
            unionInfo.DividerWallTilesCount = clippedDivWallSites.Count;
            unionInfo.DividerGateCount = clippedDivGates.Count;
            unionInfo.DividerFordWallCount = divFordWalls;
            plan.DeduplicateSites();

            // Connected 6x6 Ring 3 overflow pads strictly disjoint from divider, wide gates, corridors, farms, moats & R2!
            var preOvflObs = new byte[tiles];
            var ovflExcl = new byte[tiles];
            for (int i = 0; i < tiles; i++)
            {
                int wx = win.X0 + (i % win.W), wy = win.Y0 + (i / win.W);
                bool isMoat = plan.flushMoatBelt.Contains(Key(wx, wy)) ||
                    (ring2Union != null && ring2Union.IsFlushMoatBelt(wx, wy));
                if (!isMoat)
                {
                    for (int k = 0; k < r1Plans.Length; k++)
                        if (r1Plans[k] != null && r1Plans[k].IsFlushMoatBelt(wx, wy)) { isMoat = true; break; }
                }
                if (obsExact[i] != 0 || isMoat || innerFarmMask[i] != 0 || (scratch.TerrainFlags[i] & CastlePlanScratch.FlagSolidObs) != 0)
                    preOvflObs[i] = 1;
                if (preOvflObs[i] != 0 || masonryWorkBank[i] != 0 || dryCorridor[i] != 0 || r3MineralCorridor[i] != 0 ||
                    allR1Int[i] != 0 || allR1Belt[i] != 0 || r2Int[i] != 0 || r2Belt[i] != 0 ||
                    allR1StairF[i] != 0 || r2StairF[i] != 0 || placed.StairReserve[i] != 0 ||
                    allR1GateApr[i] != 0 || r2GateApr[i] != 0 || placed.GateAprons[i] != 0 ||
                    preDivWallDil1[i] != 0 || preDiv.GateApronMask[i] != 0 || preDiv.HighwayMask[i] != 0 ||
                    (scratch.TerrainFlags[i] & (CastlePlanScratch.FlagResource | CastlePlanScratch.FlagMineralNear)) != 0)
                    ovflExcl[i] = 1;
            }
            if (ring2Union != null && ring2Union.Ring2Info != null)
                foreach (int dk in ring2Union.Ring2Info.DryCorridorTiles) SetLocalBit(ovflExcl, dk / Width, dk % Width, win);

            var floodSeeds = new List<int>();
            for (int s = 0; s < seedCount; s++)
                if (preOvflObs[keepSeeds[s]] == 0) floodSeeds.Add(keepSeeds[s]);
            foreach (var g in r2OuterGates)
            {
                int nx, ny; ring2Union.GateDirection(g, out nx, out ny);
                int gi = LocalIndex(g.X + nx * 6, g.Y + ny * 6, win);
                if (gi >= 0 && scratch.R3Mask[gi] != 0 && preOvflObs[gi] == 0) floodSeeds.Add(gi);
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

            plan.reserved.ExceptWith(info.OverflowPadTiles);
            plan.roadReserved = new HashSet<int>(plan.reserved);

            int fordWalls = 0;
            foreach (var wSite in plan.BeltInfo.Course1Sites)
            {
                int li = LocalIndex(wSite.X, wSite.Y, win);
                if (li >= 0 && (scratch.TerrainFlags[li] & CastlePlanScratch.FlagFord) != 0) fordWalls++;
            }

            if (computeSoloComparison)
            {
                int soloSum = EstimateSoloRing3WallSum(orderedKeeps, enemies, r1Plans, scratch, win, mapSize, r3Max);
                unionInfo.SoloWallSumEstimate = soloSum;
                int unionTotal = unionInfo.UnionOuterWallTiles + unionInfo.DividerWallTilesCount;
                unionInfo.WallTilesSaved = soloSum - unionTotal;
                unionInfo.StoneSaved = HalfStoneCost(soloSum) - HalfStoneCost(unionTotal);
                unionInfo.WallSavedPct = soloSum > 0 ? Math.Round(100.0 * unionInfo.WallTilesSaved / soloSum, 1) : 0.0;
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
            plan.UnionInfo = unionInfo;
            plan.PopulateDividerExclusion();
            for (int k = 0; k < r1Plans.Length; k++)
            {
                if (r1Plans[k] != null)
                {
                    r1Plans[k].ExcludeFlushMoatTiles(unionInfo.DividerExclusionTiles);
                    r1Plans[k].ExcludeFlushMoatTiles(unionInfo.InterKeepCorridorTiles);
                }
            }
            return plan;
        }

        private static int EstimateSoloRing3WallSum(List<Building> orderedKeeps, List<Building> enemies,
            TeamEnclosure[] r1Plans, CastlePlanScratch scratch, MinCutWindow win, int mapSize, int r3Max)
        {
            int tiles = win.W * win.H;
            int domCap = (mapSize > 0 && mapSize <= 400) ? Math.Max(40, r3Max - 3) : r3Max;
            int soloSum = 0;
            var seedArr = new int[1];
            for (int k = 0; k < orderedKeeps.Count; k++)
            {
                var keep = orderedKeeps[k];
                Array.Clear(scratch.SourceMask, 0, tiles);
                Array.Clear(scratch.DomainMask, 0, tiles);
                Array.Clear(scratch.ProtectedMask, 0, tiles);
                if (r1Plans[k] != null)
                    MarkEnclosureIntoMasks(r1Plans[k], win, scratch.SourceMask, null, scratch.SourceMask, null, null, null, null);
                else
                    MarkLocalBox(scratch.SourceMask, keep.X, keep.Y, 8, 8, 12, win);
                // Expand solo source to typical solo R2 manufacturing radius
                scratch.DilateMask(win.W, win.H, scratch.SourceMask, 8, scratch.WorkMask);
                for (int i = 0; i < tiles; i++)
                {
                    if (scratch.WorkMask[i] != 0 && (scratch.TerrainFlags[i] & CastlePlanScratch.FlagBarrier) == 0 &&
                        (scratch.TerrainFlags[i] & CastlePlanScratch.FlagFord) == 0)
                    {
                        scratch.SourceMask[i] = 1;
                        scratch.ProtectedMask[i] = 1;
                    }
                }
                for (int ly = 2; ly < win.H - 2; ly++)
                {
                    int wy = win.Y0 + ly, ro = ly * win.W;
                    for (int lx = 2; lx < win.W - 2; lx++)
                    {
                        int wx = win.X0 + lx, i = ro + lx;
                        if ((scratch.TerrainFlags[i] & CastlePlanScratch.FlagBarrier) != 0) continue;
                        int dk = Distance(wx, wy, keep.X, keep.Y);
                        if (dk > domCap) continue;
                        int dOther = 999;
                        for (int o = 0; o < orderedKeeps.Count; o++)
                        {
                            if (o == k) continue;
                            int d = Distance(wx, wy, orderedKeeps[o].X, orderedKeeps[o].Y);
                            if (d < dOther) dOther = d;
                        }
                        for (int e = 0; e < enemies.Count; e++)
                        {
                            int d = Distance(wx, wy, enemies[e].X, enemies[e].Y);
                            if (d < dOther) dOther = d;
                        }
                        if (dk <= dOther - 4 || scratch.SourceMask[i] != 0)
                            scratch.DomainMask[i] = 1;
                    }
                }
                scratch.SolveMinCut(win.W, win.H, 4, 12, 26, win.LushMap, scratch.SourceMask, scratch.DomainMask, scratch.R3Mask);
                seedArr[0] = FindDryCourtyardSeedLocal(scratch, win, keep, r1Plans[k], null);
                scratch.CleanInterior(win.W, win.H, scratch.R3Mask, scratch.ProtectedMask, seedArr, 1);
                int builtSolo, natSolo;
                scratch.ExtractContour(win.W, win.H, scratch.R3Mask, out builtSolo, out natSolo);
                soloSum += builtSolo;
            }
            return soloSum;
        }
    }
}
