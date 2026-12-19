using System;

namespace Crusader.Game
{
    // Pure C# 5 / .NET 4.x zero-allocation deterministic scratchpad for 3-Tier Castle Planning.
    // Allocated ONCE per Frontier lord (~4.7 MB flat arrays; zero heap allocations per solve or per tick;
    // zero recursion in Dinic max-flow, BFS, 3x3 clearance routing, and 28-cycle overflow connectivity).
    public sealed class CastlePlanScratch
    {
        public const int MaxW = 280;
        public const int MaxTiles = MaxW * MaxW;                  // 78,400 tiles
        public const int MaxDivGrid = (MaxW + 1) / 2;             // 140 for block=2
        public const int MaxNodes = MaxDivGrid * MaxDivGrid + 2;  // 19,602 nodes (safe for 2x2 Dinic!)
        public const int MaxEdges = MaxNodes * 10;                // 196,020 directed half-edges
        public const int MaxSectors = 18 * 18;                    // 324 16x16 clearance sectors on 280x280
        public const int MaxContour = 8192;
        public const int MaxPath = 4096;
        public const int MaxOverflowPads = 512;
        public const int MaxRejectedChokes = 512;

        // Packed per-tile terrain/state flags (ushort[MaxTiles] = 156.8 KB)
        public const ushort FlagBarrier = 1 << 0;        // NaturalBarrierEx (0x100431 or Cliff & dh>0; excludes Ford/Trees)
        public const ushort FlagConn = 1 << 1;           // path_connection_layer > 0
        public const ushort FlagBuildable = 1 << 2;      // dry non-oasis buildable
        public const ushort FlagBuildableWall = 1 << 3;  // engine-valid wall/tower/stair/gate buildable (incl. oasis grass)
        public const ushort FlagUnbuildWalk = 1 << 4;    // walkable unbuildable (Ford 0x200000, Marsh 0x20000000, Slope 0x8)
        public const ushort FlagResource = 1 << 5;       // stone or iron deposit
        public const ushort FlagOasis = 1 << 6;          // oasis / lush grass
        public const ushort FlagFord = 1 << 7;           // ford (0x200000) — never a wall or barrier
        public const ushort FlagDiggableDry = 1 << 8;    // dry single-tile moatable (dh < 130)
        public const ushort FlagDiggableAny = 1 << 9;    // lush-allowed single-tile moatable (dh < 130)
        public const ushort FlagSolidObs = 1 << 10;      // solid standing obstacle
        public const ushort FlagMineralNear = 1 << 11;   // within mineral footprint guard

        // Single-owner wall-belt roles (strict priority: Tower > C1 > C2 > C3 > Crenel > FlushMoat)
        public const byte RoleNone = 0;
        public const byte RoleTower = 1;
        public const byte RoleCourse1 = 2;
        public const byte RoleCourse2 = 3;
        public const byte RoleCourse3 = 4;
        public const byte RoleCrenel = 5;
        public const byte RoleFlushMoat = 6;
        public const byte RoleGateAperture = 7;
        public const byte RoleGateCorridor = 8;
        public const byte RoleStair = 9;
        public const byte RolePad = 10;
        public const byte RoleDividerWall = 11;
        public const byte RoleDividerGate = 12;

        // 28-tile 4-connected perimeter cycle around a 6x6 overflow pad (dx, dy offsets from top-left)
        private static readonly sbyte[] Ring28Dx = {
            -1, 0, 1, 2, 3, 4, 5, 6,
             6, 6, 6, 6, 6, 6, 6,
             5, 4, 3, 2, 1, 0,-1,
            -1,-1,-1,-1,-1,-1
        };
        private static readonly sbyte[] Ring28Dy = {
            -1,-1,-1,-1,-1,-1,-1,-1,
             0, 1, 2, 3, 4, 5, 6,
             6, 6, 6, 6, 6, 6, 6,
             5, 4, 3, 2, 1, 0
        };
        private static readonly bool[] Ring28IsCorner = {
             true, false, false, false, false, false, false,  true,
            false, false, false, false, false, false,  true,
            false, false, false, false, false, false,  true,
            false, false, false, false, false, false
        };

        // Flat tile grids (~1.8 MB total)
        public readonly ushort[] TerrainFlags = new ushort[MaxTiles];
        public readonly byte[] SourceMask = new byte[MaxTiles];
        public readonly byte[] DomainMask = new byte[MaxTiles];
        public readonly byte[] ProtectedMask = new byte[MaxTiles];
        public readonly byte[] R1Mask = new byte[MaxTiles];
        public readonly byte[] R2Mask = new byte[MaxTiles];
        public readonly byte[] R3Mask = new byte[MaxTiles];
        public readonly byte[] OutDist = new byte[MaxTiles];
        public readonly byte[] BeltRole = new byte[MaxTiles];
        public readonly byte[] GlobalForbidMoat = new byte[MaxTiles];
        public readonly byte[] FreeGrid = new byte[MaxTiles];
        public readonly byte[] ClearMask = new byte[MaxTiles];
        public readonly byte[] WorkMask = new byte[MaxTiles];
        public readonly byte[] DividerSideAMask = new byte[MaxTiles];

        // Epoch-stamped BFS/path buffers (zero-alloc across unlimited calls)
        public readonly int[] BfsQueue = new int[MaxTiles];
        public readonly int[] BfsMark = new int[MaxTiles];
        public readonly int[] BfsAux = new int[MaxTiles];
        private int bfsEpoch;

        // Dinic CSR/adjacency pool (~2.79 MiB — zero heap allocs per solve, zero recursion)
        public readonly int[] Head = new int[MaxNodes];
        public readonly int[] Cur = new int[MaxNodes];
        public readonly int[] Level = new int[MaxNodes];
        public readonly int[] DinicQ = new int[MaxNodes];
        public readonly byte[] Reach = new byte[MaxNodes];
        public readonly int[] EdgeTo = new int[MaxEdges];
        public readonly int[] EdgeCap = new int[MaxEdges];
        public readonly int[] EdgeNext = new int[MaxEdges];
        public readonly int[] StackNode = new int[MaxNodes];
        public readonly int[] StackFlow = new int[MaxNodes];
        public readonly int[] StackEdge = new int[MaxNodes];
        public int EdgeCount;

        // Steady-state 16x16 clearance sector arrays (324 sectors)
        public readonly byte[] SectorState = new byte[MaxSectors];
        public readonly int[] SectorClearUntil = new int[MaxSectors];
        public readonly int[] SectorActionTrigger = new int[MaxSectors];

        // Reusable output buffers (zero-alloc contour, path, and overflow pad extraction)
        public readonly int[] ContourBuf = new int[MaxContour];
        public readonly int[] PathBuf = new int[MaxPath];
        public readonly int[] OvflPadX = new int[MaxOverflowPads];
        public readonly int[] OvflPadY = new int[MaxOverflowPads];
        public readonly int[] RejectedChokeX = new int[MaxRejectedChokes];
        public readonly int[] RejectedChokeY = new int[MaxRejectedChokes];

        // Tiny scratch buffers for 28-cycle topology guard
        private readonly bool[] ringFree = new bool[28];
        private readonly int[] ringIdx = new int[28];
        private readonly int[] arcHeads = new int[28];
        private readonly int[] seedScratch = new int[16];

        public static long EstimatedMemoryBytes
        {
            get
            {
                long tileBytes = (long)MaxTiles * (2L + 13L + 3L * 4L);
                long dinicBytes = (long)MaxNodes * (7L * 4L + 1L) + (long)MaxEdges * (3L * 4L);
                long sectorBytes = (long)MaxSectors * (1L + 4L + 4L);
                long outBytes = ((long)MaxContour + MaxPath + 2L * MaxOverflowPads + 2L * MaxRejectedChokes) * 4L;
                return tileBytes + dinicBytes + sectorBytes + outBytes;
            }
        }

        // Deterministic tie-breaking across all scoring and candidate selection: (Score, X, Y, Id/Serial)
        public static int DeterministicCompare(int scoreA, int xA, int yA, int idA, int scoreB, int xB, int yB, int idB)
        {
            int c = scoreA.CompareTo(scoreB);
            if (c != 0) return c;
            c = xA.CompareTo(xB);
            if (c != 0) return c;
            c = yA.CompareTo(yB);
            return c != 0 ? c : idA.CompareTo(idB);
        }

        public static int DeterministicCompare(int scoreA, int xA, int yA, uint serialA, int scoreB, int xB, int yB, uint serialB)
        {
            int c = scoreA.CompareTo(scoreB);
            if (c != 0) return c;
            c = xA.CompareTo(xB);
            if (c != 0) return c;
            c = yA.CompareTo(yB);
            return c != 0 ? c : serialA.CompareTo(serialB);
        }

        public int NextEpoch()
        {
            if (bfsEpoch == int.MaxValue - 2)
            {
                Array.Clear(BfsMark, 0, MaxTiles);
                bfsEpoch = 0;
            }
            return ++bfsEpoch;
        }

        public void ClearWindow(int w, int h)
        {
            int tiles = w * h;
            if (tiles > MaxTiles) throw new InvalidOperationException("Window exceeds CastlePlanScratch.MaxTiles.");
            Array.Clear(TerrainFlags, 0, tiles);
            Array.Clear(SourceMask, 0, tiles);
            Array.Clear(DomainMask, 0, tiles);
            Array.Clear(ProtectedMask, 0, tiles);
            Array.Clear(R1Mask, 0, tiles);
            Array.Clear(R2Mask, 0, tiles);
            Array.Clear(R3Mask, 0, tiles);
            Array.Clear(BeltRole, 0, tiles);
            Array.Clear(GlobalForbidMoat, 0, tiles);
            Array.Clear(FreeGrid, 0, tiles);
            Array.Clear(ClearMask, 0, tiles);
            Array.Clear(WorkMask, 0, tiles);
            Array.Clear(DividerSideAMask, 0, tiles);
        }

        public void ResetGraph(int nodeCount)
        {
            if (nodeCount > MaxNodes) throw new InvalidOperationException("nodeCount exceeds CastlePlanScratch.MaxNodes.");
            for (int i = 0; i < nodeCount; i++) Head[i] = -1;
            EdgeCount = 0;
        }

        public void AddEdge(int u, int v, int cap, int revCap)
        {
            if (EdgeCount + 2 > MaxEdges) throw new InvalidOperationException("EdgeCount exceeds CastlePlanScratch.MaxEdges.");
            int e0 = EdgeCount++;
            EdgeTo[e0] = v; EdgeCap[e0] = cap; EdgeNext[e0] = Head[u]; Head[u] = e0;
            int e1 = EdgeCount++;
            EdgeTo[e1] = u; EdgeCap[e1] = revCap; EdgeNext[e1] = Head[v]; Head[v] = e1;
        }

        // Iterative Dinic max-flow solver (ZERO recursion, ZERO heap allocations, deterministic edge order).
        public int RunDinic(int nodeCount, int s, int t)
        {
            const int INF = 10000000;
            int flow = 0;
            while (true)
            {
                for (int i = 0; i < nodeCount; i++) Level[i] = -1;
                Level[s] = 0;
                int qh = 0, qt = 0;
                DinicQ[qt++] = s;
                while (qh < qt)
                {
                    int u = DinicQ[qh++];
                    int lu1 = Level[u] + 1;
                    for (int e = Head[u]; e != -1; e = EdgeNext[e])
                    {
                        if (EdgeCap[e] > 0)
                        {
                            int v = EdgeTo[e];
                            if (Level[v] == -1)
                            {
                                Level[v] = lu1;
                                if (v == t) { qh = qt; break; }
                                DinicQ[qt++] = v;
                            }
                        }
                    }
                }
                if (Level[t] == -1) break;
                Array.Copy(Head, Cur, nodeCount);

                while (true)
                {
                    int sp = 0;
                    StackNode[0] = s;
                    StackFlow[0] = INF;
                    StackEdge[0] = -1;
                    int pushed = 0;
                    while (sp >= 0)
                    {
                        int u = StackNode[sp];
                        if (u == t) { pushed = StackFlow[sp]; break; }
                        int e = Cur[u];
                        bool advanced = false;
                        while (e != -1)
                        {
                            int v = EdgeTo[e];
                            if (EdgeCap[e] > 0 && Level[v] == Level[u] + 1)
                            {
                                Cur[u] = e;
                                int f = StackFlow[sp], c = EdgeCap[e];
                                sp++;
                                StackNode[sp] = v;
                                StackFlow[sp] = f < c ? f : c;
                                StackEdge[sp] = e;
                                advanced = true;
                                break;
                            }
                            e = EdgeNext[e];
                        }
                        if (!advanced) { Cur[u] = -1; Level[u] = -1; sp--; }
                    }
                    if (pushed == 0) break;
                    for (int k = 1; k <= sp; k++)
                    {
                        int e = StackEdge[k];
                        EdgeCap[e] -= pushed;
                        EdgeCap[e ^ 1] += pushed;
                    }
                    flow += pushed;
                }
            }
            return flow;
        }

        public void ExtractReach(int nodeCount, int s)
        {
            Array.Clear(Reach, 0, nodeCount);
            Reach[s] = 1;
            int qh = 0, qt = 0;
            DinicQ[qt++] = s;
            while (qh < qt)
            {
                int u = DinicQ[qh++];
                for (int e = Head[u]; e != -1; e = EdgeNext[e])
                {
                    if (EdgeCap[e] > 0)
                    {
                        int v = EdgeTo[e];
                        if (Reach[v] == 0)
                        {
                            Reach[v] = 1;
                            DinicQ[qt++] = v;
                        }
                    }
                }
            }
        }

        // Weighted s-t min-cut on blockSize x blockSize grid (2x2 for Ring 2 alpha=0; 4x4 for Ring 3 alphaBuild=12, alphaRes=26).
        // Seam cost: 0 on NaturalBarrierEx, else 25*open + 35*unbuild + 20*res across the 1-tile seam.
        public int SolveMinCut(int w, int h, int blockSize, int alphaBuild, int alphaRes, bool lushMap,
            byte[] srcMask, byte[] domMask, byte[] outMask)
        {
            int bw = (w + blockSize - 1) / blockSize;
            int bh = (h + blockSize - 1) / blockSize;
            int n = bw * bh;
            int s = n, t = n + 1;
            const int INF = 10000000;
            ResetGraph(n + 2);
            int blockArea = blockSize * blockSize;

            for (int by = 0; by < bh; by++)
            {
                int y0 = by * blockSize;
                int y1 = y0 + blockSize < h ? y0 + blockSize : h;
                for (int bx = 0; bx < bw; bx++)
                {
                    int x0 = bx * blockSize;
                    int x1 = x0 + blockSize < w ? x0 + blockSize : w;
                    int cid = by * bw + bx;
                    bool hasSrc = false, hasDom = false;
                    int bCnt = 0, rCnt = 0;
                    for (int ly = y0; ly < y1; ly++)
                    {
                        int ro = ly * w;
                        for (int lx = x0; lx < x1; lx++)
                        {
                            int idx = ro + lx;
                            if (srcMask[idx] != 0) hasSrc = true;
                            if (domMask[idx] != 0)
                            {
                                hasDom = true;
                                ushort tf = TerrainFlags[idx];
                                if ((tf & FlagBuildableWall) != 0) bCnt++;
                                if ((tf & FlagResource) != 0 || (!lushMap && (tf & FlagOasis) != 0)) rCnt++;
                            }
                        }
                    }
                    if (hasSrc) AddEdge(s, cid, INF, 0);
                    else if (!hasDom || bx == 0 || by == 0 || bx == bw - 1 || by == bh - 1) AddEdge(cid, t, INF, 0);
                    else if (alphaBuild > 0 || alphaRes > 0)
                    {
                        int val = (bCnt * alphaBuild + rCnt * alphaRes) / blockArea;
                        if (val > 0) AddEdge(s, cid, val, 0);
                    }
                }
            }

            for (int by = 0; by < bh; by++)
            {
                int y0 = by * blockSize;
                int y1 = y0 + blockSize < h ? y0 + blockSize : h;
                for (int bx = 0; bx < bw; bx++)
                {
                    int x0 = bx * blockSize;
                    int x1 = x0 + blockSize < w ? x0 + blockSize : w;
                    int u = by * bw + bx;
                    if (bx + 1 < bw && x1 < w)
                    {
                        int open = 0, unb = 0, res = 0;
                        for (int ly = y0; ly < y1; ly++)
                        {
                            int il = ly * w + (x1 - 1), ir = ly * w + x1;
                            ushort fl = TerrainFlags[il], fr = TerrainFlags[ir];
                            if ((fl & FlagBarrier) == 0 && (fr & FlagBarrier) == 0)
                            {
                                open++;
                                if (((fl | fr) & FlagUnbuildWalk) != 0) unb++;
                                if (((fl | fr) & FlagResource) != 0 || (!lushMap && ((fl | fr) & FlagOasis) != 0)) res++;
                            }
                        }
                        if (open > 0)
                        {
                            int cap = open * 25 + unb * 35 + res * 20;
                            AddEdge(u, u + 1, cap, cap);
                        }
                    }
                    if (by + 1 < bh && y1 < h)
                    {
                        int open = 0, unb = 0, res = 0;
                        for (int lx = x0; lx < x1; lx++)
                        {
                            int it = (y1 - 1) * w + lx, ib = y1 * w + lx;
                            ushort ft = TerrainFlags[it], fb = TerrainFlags[ib];
                            if ((ft & FlagBarrier) == 0 && (fb & FlagBarrier) == 0)
                            {
                                open++;
                                if (((ft | fb) & FlagUnbuildWalk) != 0) unb++;
                                if (((ft | fb) & FlagResource) != 0 || (!lushMap && ((ft | fb) & FlagOasis) != 0)) res++;
                            }
                        }
                        if (open > 0)
                        {
                            int cap = open * 25 + unb * 35 + res * 20;
                            AddEdge(u, u + bw, cap, cap);
                        }
                    }
                }
            }

            int flow = RunDinic(n + 2, s, t);
            ExtractReach(n + 2, s);
            int tiles = w * h;
            Array.Clear(outMask, 0, tiles);
            for (int by = 0; by < bh; by++)
            {
                int y0 = by * blockSize;
                int y1 = y0 + blockSize < h ? y0 + blockSize : h;
                for (int bx = 0; bx < bw; bx++)
                {
                    if (Reach[by * bw + bx] == 0) continue;
                    int x0 = bx * blockSize;
                    int x1 = x0 + blockSize < w ? x0 + blockSize : w;
                    for (int ly = y0; ly < y1; ly++)
                    {
                        int ro = ly * w;
                        for (int lx = x0; lx < x1; lx++)
                        {
                            int idx = ro + lx;
                            if (srcMask[idx] != 0 || (domMask[idx] != 0 && (TerrainFlags[idx] & FlagBarrier) == 0))
                                outMask[idx] = 1;
                        }
                    }
                }
            }
            for (int i = 0; i < tiles; i++)
                if (srcMask[i] != 0) outMask[i] = 1;
            return flow;
        }

        // Zero-allocation 2x2 internal divider s-t min-cut strictly inside unionInterior:
        //   S = coreA (R1_A U R1_A_belt), T = coreB (R1_B U R1_B_belt), outside unionInterior = capacity 0.
        //   Grid: bw = (w + 1)/2 <= 140, bh = (h + 1)/2 <= 140 -> n + 2 <= 19,602 == MaxNodes.
        //   Seam cost inside unionInterior: oc * 20 + unb * 35 + |dA - dB| / 4 (0 on barriers/outside).
        //   Extracts exact 4-connected separator boundary tiles into ContourBuf[0..dividerCount-1].
        public int SolveInternalDivider(int w, int h, int x0, int y0,
            byte[] unionInterior, byte[] coreA, byte[] coreB,
            int kaX, int kaY, int kbX, int kbY,
            byte[] outSideA, out int dividerCount)
        {
            const int blockSize = 2;
            int bw = (w + blockSize - 1) / blockSize;
            int bh = (h + blockSize - 1) / blockSize;
            int n = bw * bh;
            int s = n, t = n + 1;
            const int INF = 10000000;
            ResetGraph(n + 2);

            int keepDist = Math.Max(Math.Abs(kaX - kbX), Math.Abs(kaY - kbY));
            int freeHalfBand = Math.Max(4, Math.Min(20, keepDist / 2));

            for (int by = 0; by < bh; by++)
            {
                int ly0 = by * blockSize;
                int ly1 = ly0 + blockSize < h ? ly0 + blockSize : h;
                for (int bx = 0; bx < bw; bx++)
                {
                    int lx0 = bx * blockSize;
                    int lx1 = lx0 + blockSize < w ? lx0 + blockSize : w;
                    int cid = by * bw + bx;
                    bool inA = false, inB = false, onUnionEdge = false;
                    for (int ly = ly0; ly < ly1; ly++)
                    {
                        int ro = ly * w;
                        for (int lx = lx0; lx < lx1; lx++)
                        {
                            int idx = ro + lx;
                            if (coreA[idx] != 0) inA = true;
                            if (coreB[idx] != 0) inB = true;
                            if (!onUnionEdge && unionInterior[idx] != 0 &&
                                (lx == 0 || lx == w - 1 || ly == 0 || ly == h - 1 ||
                                 unionInterior[idx - 1] == 0 || unionInterior[idx + 1] == 0 ||
                                 unionInterior[idx - w] == 0 || unionInterior[idx + w] == 0))
                                onUnionEdge = true;
                        }
                    }
                    if (inA && inB)
                    {
                        int cx = x0 + ((lx0 + lx1) >> 1);
                        int cy = y0 + ((ly0 + ly1) >> 1);
                        int dA = Math.Max(Math.Abs(cx - kaX), Math.Abs(cy - kaY));
                        int dB = Math.Max(Math.Abs(cx - kbX), Math.Abs(cy - kbY));
                        if (dA <= dB) AddEdge(s, cid, INF, 0);
                        else AddEdge(cid, t, INF, 0);
                    }
                    else if (inA) AddEdge(s, cid, INF, 0);
                    else if (inB) AddEdge(cid, t, INF, 0);
                    else if (onUnionEdge)
                    {
                        // Anchor far-A / far-B outer edges of Union_Interior so the 2x2 min-cut
                        // always forms a true bisecting chord (never a degenerate loop around coreA/B)
                        // while keeping the central |dA - dB| <= freeHalfBand band free to snap to terrain!
                        int cx = x0 + ((lx0 + lx1) >> 1);
                        int cy = y0 + ((ly0 + ly1) >> 1);
                        int dA = Math.Max(Math.Abs(cx - kaX), Math.Abs(cy - kaY));
                        int dB = Math.Max(Math.Abs(cx - kbX), Math.Abs(cy - kbY));
                        if (dA + freeHalfBand < dB) AddEdge(s, cid, INF, 0);
                        else if (dB + freeHalfBand < dA) AddEdge(cid, t, INF, 0);
                    }
                }
            }

            for (int by = 0; by < bh; by++)
            {
                int ly0 = by * blockSize;
                int ly1 = ly0 + blockSize < h ? ly0 + blockSize : h;
                for (int bx = 0; bx < bw; bx++)
                {
                    int lx0 = bx * blockSize;
                    int lx1 = lx0 + blockSize < w ? lx0 + blockSize : w;
                    int u = by * bw + bx;
                    int cx = x0 + ((lx0 + lx1) >> 1);
                    int cy = y0 + ((ly0 + ly1) >> 1);
                    int dA = Math.Max(Math.Abs(cx - kaX), Math.Abs(cy - kaY));
                    int dB = Math.Max(Math.Abs(cx - kbX), Math.Abs(cy - kbY));
                    int bias = Math.Abs(dA - dB) >> 2;

                    if (bx + 1 < bw && lx1 < w)
                    {
                        int oc = 0, unb = 0;
                        for (int ly = ly0; ly < ly1; ly++)
                        {
                            int il = ly * w + (lx1 - 1), ir = ly * w + lx1;
                            if (unionInterior[il] != 0 && unionInterior[ir] != 0 &&
                                (TerrainFlags[il] & FlagBarrier) == 0 && (TerrainFlags[ir] & FlagBarrier) == 0)
                            {
                                oc++;
                                if (((TerrainFlags[il] | TerrainFlags[ir]) & FlagUnbuildWalk) != 0) unb++;
                            }
                        }
                        if (oc > 0)
                        {
                            int cap = oc * 20 + unb * 35 + bias;
                            AddEdge(u, u + 1, cap, cap);
                        }
                    }
                    if (by + 1 < bh && ly1 < h)
                    {
                        int oc = 0, unb = 0;
                        for (int lx = lx0; lx < lx1; lx++)
                        {
                            int it = (ly1 - 1) * w + lx, ib = ly1 * w + lx;
                            if (unionInterior[it] != 0 && unionInterior[ib] != 0 &&
                                (TerrainFlags[it] & FlagBarrier) == 0 && (TerrainFlags[ib] & FlagBarrier) == 0)
                            {
                                oc++;
                                if (((TerrainFlags[it] | TerrainFlags[ib]) & FlagUnbuildWalk) != 0) unb++;
                            }
                        }
                        if (oc > 0)
                        {
                            int cap = oc * 20 + unb * 35 + bias;
                            AddEdge(u, u + bw, cap, cap);
                        }
                    }
                }
            }

            int flow = RunDinic(n + 2, s, t);
            ExtractReach(n + 2, s);
            int tiles = w * h;
            Array.Clear(outSideA, 0, tiles);
            for (int by = 0; by < bh; by++)
            {
                int ly0 = by * blockSize;
                int ly1 = ly0 + blockSize < h ? ly0 + blockSize : h;
                for (int bx = 0; bx < bw; bx++)
                {
                    if (Reach[by * bw + bx] == 0) continue;
                    int lx0 = bx * blockSize;
                    int lx1 = lx0 + blockSize < w ? lx0 + blockSize : w;
                    for (int ly = ly0; ly < ly1; ly++)
                    {
                        int ro = ly * w;
                        for (int lx = lx0; lx < lx1; lx++)
                        {
                            int idx = ro + lx;
                            if (unionInterior[idx] != 0) outSideA[idx] = 1;
                        }
                    }
                }
            }

            dividerCount = 0;
            for (int ly = 1; ly < h - 1; ly++)
            {
                int ro = ly * w;
                for (int lx = 1; lx < w - 1; lx++)
                {
                    int i = ro + lx;
                    if (outSideA[i] == 0) continue;
                    if ((unionInterior[i - 1] != 0 && outSideA[i - 1] == 0 && (TerrainFlags[i - 1] & FlagBarrier) == 0) ||
                        (unionInterior[i + 1] != 0 && outSideA[i + 1] == 0 && (TerrainFlags[i + 1] & FlagBarrier) == 0) ||
                        (unionInterior[i - w] != 0 && outSideA[i - w] == 0 && (TerrainFlags[i - w] & FlagBarrier) == 0) ||
                        (unionInterior[i + w] != 0 && outSideA[i + w] == 0 && (TerrainFlags[i + w] & FlagBarrier) == 0))
                    {
                        if (dividerCount < MaxContour) ContourBuf[dividerCount++] = i;
                    }
                }
            }
            return flow;
        }

        // Strict 1-tile 4-connected BFS checking whether seedA can reach seedB without crossing closedSolids or barriers.
        // Returns true iff isolated (0 leaks from A to B). Zero heap allocations.
        public bool VerifyClosedDividerIsolated(int w, int h, int seedA, int seedB, byte[] closedSolids)
        {
            int tiles = w * h;
            if (seedA < 0 || seedA >= tiles || seedB < 0 || seedB >= tiles) return true;
            if (seedA == seedB) return false;
            int ep = NextEpoch();
            int qh = 0, qt = 0;
            BfsMark[seedA] = ep;
            BfsQueue[qt++] = seedA;
            while (qh < qt)
            {
                int u = BfsQueue[qh++];
                if (u == seedB) return false;
                int lx = u % w, ly = u / w;
                for (int dir = 0; dir < 4; dir++)
                {
                    int ni = dir == 0 ? (lx > 0 ? u - 1 : -1) :
                        dir == 1 ? (lx < w - 1 ? u + 1 : -1) :
                        dir == 2 ? (ly > 0 ? u - w : -1) :
                        (ly < h - 1 ? u + w : -1);
                    if (ni < 0 || BfsMark[ni] == ep) continue;
                    if ((TerrainFlags[ni] & FlagBarrier) != 0) continue;
                    if (closedSolids != null && closedSolids[ni] != 0) continue;
                    BfsMark[ni] = ep;
                    if (ni == seedB) return false;
                    BfsQueue[qt++] = ni;
                }
            }
            return true;
        }

        // Keep single 4-connected component containing keep seeds, then iteratively trim 1-neighbor spurs
        // and unbuildable open-edge tiles (fords/marsh/slopes) while guarding protectedMask (e.g. R2+2).
        // Guarantees 0 walls placed on fords! Zero heap allocations.
        public void CleanInterior(int w, int h, byte[] interiorMask, byte[] protectedMask, int[] seedIndices, int seedCount)
        {
            int tiles = w * h;
            int ep = NextEpoch();
            int qh = 0, qt = 0;
            for (int s = 0; s < seedCount; s++)
            {
                int si = seedIndices[s];
                if (si >= 0 && si < tiles && interiorMask[si] != 0 && BfsMark[si] != ep)
                {
                    BfsMark[si] = ep;
                    BfsQueue[qt++] = si;
                }
            }
            while (qh < qt)
            {
                int u = BfsQueue[qh++];
                int lx = u % w, ly = u / w;
                if (lx > 1 && interiorMask[u - 1] != 0 && BfsMark[u - 1] != ep) { BfsMark[u - 1] = ep; BfsQueue[qt++] = u - 1; }
                if (lx < w - 2 && interiorMask[u + 1] != 0 && BfsMark[u + 1] != ep) { BfsMark[u + 1] = ep; BfsQueue[qt++] = u + 1; }
                if (ly > 1 && interiorMask[u - w] != 0 && BfsMark[u - w] != ep) { BfsMark[u - w] = ep; BfsQueue[qt++] = u - w; }
                if (ly < h - 2 && interiorMask[u + w] != 0 && BfsMark[u + w] != ep) { BfsMark[u + w] = ep; BfsQueue[qt++] = u + w; }
            }
            for (int i = 0; i < tiles; i++)
                interiorMask[i] = (byte)(BfsMark[i] == ep ? 1 : 0);

            // Clear 1-tile window border so contour tiles always have valid 4-neighbors
            for (int lx = 0; lx < w; lx++) { interiorMask[lx] = 0; interiorMask[(h - 1) * w + lx] = 0; }
            for (int ly = 0; ly < h; ly++) { interiorMask[ly * w] = 0; interiorMask[ly * w + (w - 1)] = 0; }

            // Iterative peeling: trim spurs (deg<=1) and open-edge unbuildable/ford tiles until convergence.
            for (int pass = 0; pass < 32; pass++)
            {
                int remCount = 0;
                for (int ly = 1; ly < h - 1; ly++)
                {
                    int ro = ly * w;
                    for (int lx = 1; lx < w - 1; lx++)
                    {
                        int i = ro + lx;
                        if (interiorMask[i] == 0) continue;
                        ushort tf = TerrainFlags[i];
                        bool isFord = (tf & FlagFord) != 0;
                        bool isSeed = false;
                        for (int s = 0; s < seedCount; s++) if (seedIndices[s] == i) { isSeed = true; break; }
                        if (isSeed) continue;
                        bool isProt = protectedMask != null && protectedMask[i] != 0;
                        bool adjOpen =
                            (interiorMask[i - 1] == 0 && (TerrainFlags[i - 1] & FlagBarrier) == 0) ||
                            (interiorMask[i + 1] == 0 && (TerrainFlags[i + 1] & FlagBarrier) == 0) ||
                            (interiorMask[i - w] == 0 && (TerrainFlags[i - w] & FlagBarrier) == 0) ||
                            (interiorMask[i + w] == 0 && (TerrainFlags[i + w] & FlagBarrier) == 0);
                        // Always peel an open-edge ford so 0 walls are ever placed on fords!
                        if (isFord && adjOpen)
                        {
                            BfsQueue[remCount++] = i;
                            continue;
                        }
                        if (isProt) continue;
                        int deg = interiorMask[i - 1] + interiorMask[i + 1] + interiorMask[i - w] + interiorMask[i + w];
                        if (deg <= 1)
                        {
                            BfsQueue[remCount++] = i;
                            continue;
                        }
                        if (adjOpen && (tf & FlagBuildableWall) == 0 && (tf & FlagBarrier) == 0)
                            BfsQueue[remCount++] = i;
                    }
                }
                if (remCount == 0) break;
                for (int r = 0; r < remCount; r++) interiorMask[BfsQueue[r]] = 0;
            }

            // Closure repair for open-edge unbuildable protected tiles (e.g. trees/slopes/standing buildings
            // straddling the ProtectedMask rim): first try wrapping 1..3 tiles outward onto buildable DomainMask
            // ground (zero allocations; stays off fords/barriers & within WallRadiusCap), then peel any remaining
            // unbuildable open-edge non-seed tiles so ExtractContour NEVER silently drops a contour hole!
            for (int wrap = 0; wrap < 3; wrap++)
            {
                int addCount = 0;
                for (int ly = 2; ly < h - 2; ly++)
                {
                    int ro = ly * w;
                    for (int lx = 2; lx < w - 2; lx++)
                    {
                        int i = ro + lx;
                        if (interiorMask[i] == 0) continue;
                        ushort tf = TerrainFlags[i];
                        if ((tf & FlagBuildableWall) != 0 || (tf & FlagBarrier) != 0) continue;
                        int ni = i - 1;
                        if (interiorMask[ni] == 0 && DomainMask[ni] != 0 && (TerrainFlags[ni] & (FlagBarrier | FlagFord)) == 0 && (TerrainFlags[ni] & FlagBuildableWall) != 0 && addCount < MaxTiles) BfsQueue[addCount++] = ni;
                        ni = i + 1;
                        if (interiorMask[ni] == 0 && DomainMask[ni] != 0 && (TerrainFlags[ni] & (FlagBarrier | FlagFord)) == 0 && (TerrainFlags[ni] & FlagBuildableWall) != 0 && addCount < MaxTiles) BfsQueue[addCount++] = ni;
                        ni = i - w;
                        if (interiorMask[ni] == 0 && DomainMask[ni] != 0 && (TerrainFlags[ni] & (FlagBarrier | FlagFord)) == 0 && (TerrainFlags[ni] & FlagBuildableWall) != 0 && addCount < MaxTiles) BfsQueue[addCount++] = ni;
                        ni = i + w;
                        if (interiorMask[ni] == 0 && DomainMask[ni] != 0 && (TerrainFlags[ni] & (FlagBarrier | FlagFord)) == 0 && (TerrainFlags[ni] & FlagBuildableWall) != 0 && addCount < MaxTiles) BfsQueue[addCount++] = ni;
                    }
                }
                if (addCount == 0) break;
                for (int a = 0; a < addCount; a++) interiorMask[BfsQueue[a]] = 1;
            }
            for (int pass = 0; pass < 32; pass++)
            {
                int remCount = 0;
                for (int ly = 1; ly < h - 1; ly++)
                {
                    int ro = ly * w;
                    for (int lx = 1; lx < w - 1; lx++)
                    {
                        int i = ro + lx;
                        if (interiorMask[i] == 0) continue;
                        bool isSeed = false;
                        for (int s = 0; s < seedCount; s++) if (seedIndices[s] == i) { isSeed = true; break; }
                        if (isSeed) continue;
                        ushort tf = TerrainFlags[i];
                        bool adjOpen =
                            (interiorMask[i - 1] == 0 && (TerrainFlags[i - 1] & FlagBarrier) == 0) ||
                            (interiorMask[i + 1] == 0 && (TerrainFlags[i + 1] & FlagBarrier) == 0) ||
                            (interiorMask[i - w] == 0 && (TerrainFlags[i - w] & FlagBarrier) == 0) ||
                            (interiorMask[i + w] == 0 && (TerrainFlags[i + w] & FlagBarrier) == 0);
                        if (adjOpen && ((tf & FlagFord) != 0 || ((tf & FlagBuildableWall) == 0 && (tf & FlagBarrier) == 0)))
                            BfsQueue[remCount++] = i;
                    }
                }
                if (remCount == 0) break;
                for (int r = 0; r < remCount; r++) interiorMask[BfsQueue[r]] = 0;
            }

            // Final keep-component connectivity pass after peeling
            int ep2 = NextEpoch();
            qh = 0; qt = 0;
            for (int s = 0; s < seedCount; s++)
            {
                int si = seedIndices[s];
                if (si >= 0 && si < tiles && interiorMask[si] != 0 && BfsMark[si] != ep2)
                {
                    BfsMark[si] = ep2;
                    BfsQueue[qt++] = si;
                }
            }
            while (qh < qt)
            {
                int u = BfsQueue[qh++];
                int lx = u % w, ly = u / w;
                if (lx > 1 && interiorMask[u - 1] != 0 && BfsMark[u - 1] != ep2) { BfsMark[u - 1] = ep2; BfsQueue[qt++] = u - 1; }
                if (lx < w - 2 && interiorMask[u + 1] != 0 && BfsMark[u + 1] != ep2) { BfsMark[u + 1] = ep2; BfsQueue[qt++] = u + 1; }
                if (ly > 1 && interiorMask[u - w] != 0 && BfsMark[u - w] != ep2) { BfsMark[u - w] = ep2; BfsQueue[qt++] = u - w; }
                if (ly < h - 2 && interiorMask[u + w] != 0 && BfsMark[u + w] != ep2) { BfsMark[u + w] = ep2; BfsQueue[qt++] = u + w; }
            }
            for (int i = 0; i < tiles; i++)
                interiorMask[i] = (byte)(BfsMark[i] == ep2 ? 1 : 0);
        }

        // Extract deterministic contour of interiorMask into ContourBuf[0..builtCount-1] (0 ford walls!).
        public void ExtractContour(int w, int h, byte[] interiorMask, out int builtCount, out int naturalCount)
        {
            builtCount = 0;
            naturalCount = 0;
            for (int ly = 1; ly < h - 1; ly++)
            {
                int ro = ly * w;
                for (int lx = 1; lx < w - 1; lx++)
                {
                    int i = ro + lx;
                    if (interiorMask[i] == 0) continue;
                    bool adjOpen = false, adjNat = false;
                    if (interiorMask[i - 1] == 0) { if ((TerrainFlags[i - 1] & FlagBarrier) != 0) adjNat = true; else adjOpen = true; }
                    if (interiorMask[i + 1] == 0) { if ((TerrainFlags[i + 1] & FlagBarrier) != 0) adjNat = true; else adjOpen = true; }
                    if (interiorMask[i - w] == 0) { if ((TerrainFlags[i - w] & FlagBarrier) != 0) adjNat = true; else adjOpen = true; }
                    if (interiorMask[i + w] == 0) { if ((TerrainFlags[i + w] & FlagBarrier) != 0) adjNat = true; else adjOpen = true; }
                    if (adjOpen)
                    {
                        ushort tf = TerrainFlags[i];
                        if ((tf & FlagFord) == 0 && (tf & FlagBuildableWall) != 0 && builtCount < MaxContour)
                            ContourBuf[builtCount++] = i;
                    }
                    else if (adjNat)
                    {
                        naturalCount++;
                    }
                }
            }
        }

        public void OutwardNormal(int w, int h, int localIdx, byte[] interiorMask, out int nx, out int ny)
        {
            int lx = localIdx % w, ly = localIdx / w;
            nx = 0; ny = 0;
            if (lx > 0 && interiorMask[localIdx - 1] == 0) nx--;
            if (lx < w - 1 && interiorMask[localIdx + 1] == 0) nx++;
            if (ly > 0 && interiorMask[localIdx - w] == 0) ny--;
            if (ly < h - 1 && interiorMask[localIdx + w] == 0) ny++;
            if (nx == 0 && ny == 0) { nx = 1; ny = 0; return; }
            if (Math.Abs(nx) >= Math.Abs(ny)) { nx = nx > 0 ? 1 : -1; ny = 0; }
            else { nx = 0; ny = ny > 0 ? 1 : -1; }
        }

        // O(w*h) separable Chebyshev dilation (zero allocations; uses BfsAux as horizontal temp buffer).
        public void DilateMask(int w, int h, byte[] srcMask, int radius, byte[] dstMask)
        {
            int tiles = w * h;
            if (radius <= 0)
            {
                Buffer.BlockCopy(srcMask, 0, dstMask, 0, tiles);
                return;
            }
            for (int ly = 0; ly < h; ly++)
            {
                int ro = ly * w;
                int lastHit = -radius - 1;
                for (int lx = 0; lx < w; lx++)
                {
                    if (srcMask[ro + lx] != 0) lastHit = lx;
                    BfsAux[ro + lx] = (lx - lastHit <= radius) ? 1 : 0;
                }
                lastHit = w + radius;
                for (int lx = w - 1; lx >= 0; lx--)
                {
                    if (srcMask[ro + lx] != 0) lastHit = lx;
                    if (lastHit - lx <= radius) BfsAux[ro + lx] = 1;
                }
            }
            for (int lx = 0; lx < w; lx++)
            {
                int lastHit = -radius - 1;
                for (int ly = 0; ly < h; ly++)
                {
                    int idx = ly * w + lx;
                    if (BfsAux[idx] != 0) lastHit = ly;
                    dstMask[idx] = (byte)(ly - lastHit <= radius ? 1 : 0);
                }
                lastHit = h + radius;
                for (int ly = h - 1; ly >= 0; ly--)
                {
                    int idx = ly * w + lx;
                    if (BfsAux[idx] != 0) lastHit = ly;
                    if (lastHit - ly <= radius) dstMask[idx] = 1;
                }
            }
        }

        // O(w*h) exact (2*radius+1)x(2*radius+1) walkable clearance mask (radius=1 -> 3x3 dry lane!).
        public void BuildClearanceMask(int w, int h, byte[] obstacleMask, int radius, byte[] outOkMask)
        {
            int tiles = w * h;
            if (radius <= 0)
            {
                for (int i = 0; i < tiles; i++)
                    outOkMask[i] = (byte)((TerrainFlags[i] & FlagConn) != 0 && (obstacleMask == null || obstacleMask[i] == 0) ? 1 : 0);
                return;
            }
            for (int ly = 0; ly < h; ly++)
            {
                int ro = ly * w;
                int lastBad = -radius - 1;
                for (int lx = 0; lx < w; lx++)
                {
                    int idx = ro + lx;
                    if ((TerrainFlags[idx] & FlagConn) == 0 || (obstacleMask != null && obstacleMask[idx] != 0))
                        lastBad = lx;
                    BfsAux[idx] = (lx - lastBad <= radius) ? 1 : 0;
                }
                lastBad = w + radius;
                for (int lx = w - 1; lx >= 0; lx--)
                {
                    int idx = ro + lx;
                    if ((TerrainFlags[idx] & FlagConn) == 0 || (obstacleMask != null && obstacleMask[idx] != 0))
                        lastBad = lx;
                    if (lastBad - lx <= radius) BfsAux[idx] = 1;
                }
            }
            for (int lx = 0; lx < w; lx++)
            {
                int lastBad = -radius - 1;
                for (int ly = 0; ly < h; ly++)
                {
                    int idx = ly * w + lx;
                    if (BfsAux[idx] != 0) lastBad = ly;
                    bool bad = (lx < radius || lx >= w - radius || ly < radius || ly >= h - radius || ly - lastBad <= radius);
                    outOkMask[idx] = (byte)(bad ? 0 : 1);
                }
                lastBad = h + radius;
                for (int ly = h - 1; ly >= 0; ly--)
                {
                    int idx = ly * w + lx;
                    if (BfsAux[idx] != 0) lastBad = ly;
                    if (lastBad - ly <= radius) outOkMask[idx] = 0;
                }
            }
        }

        // Exact 4-connected BFS on okMask (e.g., 3x3 clearance mask built from exact all_masonry).
        // Writes path indices (start -> goal) into PathBuf[0..pathLen-1]. Zero heap allocations.
        public bool BfsShortestPathClear(int w, int h, int startLx, int startLy,
            int[] goalLx, int[] goalLy, int goalCount, byte[] okMask, out int pathLen)
        {
            pathLen = 0;
            int startIdx = -1;
            for (int r = 0; r <= 1 && startIdx < 0; r++)
            {
                for (int dy = -r; dy <= r && startIdx < 0; dy++)
                {
                    for (int dx = -r; dx <= r; dx++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r) continue;
                        int sx = startLx + dx, sy = startLy + dy;
                        if (sx >= 0 && sx < w && sy >= 0 && sy < h)
                        {
                            int si = sy * w + sx;
                            if (okMask[si] != 0) { startIdx = si; break; }
                        }
                    }
                }
            }
            if (startIdx < 0) return false;

            int goalEpoch = NextEpoch();
            int validGoals = 0;
            for (int g = 0; g < goalCount; g++)
            {
                int gx = goalLx[g], gy = goalLy[g];
                for (int dy = -1; dy <= 1; dy++)
                {
                    int ny = gy + dy;
                    if (ny < 0 || ny >= h) continue;
                    int ro = ny * w;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = gx + dx;
                        if (nx >= 0 && nx < w)
                        {
                            int gi = ro + nx;
                            if (okMask[gi] != 0) { BfsMark[gi] = goalEpoch; validGoals++; }
                        }
                    }
                }
            }
            if (validGoals == 0) return false;
            if (BfsMark[startIdx] == goalEpoch)
            {
                PathBuf[0] = startIdx;
                pathLen = 1;
                return true;
            }

            int visitEpoch = NextEpoch();
            int qh = 0, qt = 0;
            BfsMark[startIdx] = visitEpoch;
            BfsAux[startIdx] = -1;
            BfsQueue[qt++] = startIdx;
            int found = -1;

            while (qh < qt && found < 0)
            {
                int u = BfsQueue[qh++];
                int lx = u % w, ly = u / w;
                for (int dir = 0; dir < 4; dir++)
                {
                    int ni;
                    if (dir == 0) ni = lx > 0 ? u - 1 : -1;
                    else if (dir == 1) ni = lx < w - 1 ? u + 1 : -1;
                    else if (dir == 2) ni = ly > 0 ? u - w : -1;
                    else ni = ly < h - 1 ? u + w : -1;
                    if (ni < 0 || okMask[ni] == 0) continue;
                    int m = BfsMark[ni];
                    if (m == visitEpoch) continue;
                    bool isGoal = (m == goalEpoch);
                    BfsMark[ni] = visitEpoch;
                    BfsAux[ni] = u;
                    if (isGoal) { found = ni; break; }
                    BfsQueue[qt++] = ni;
                }
            }
            if (found < 0) return false;

            int len = 0;
            for (int cur = found; cur != -1 && len < MaxPath; cur = BfsAux[cur])
                PathBuf[len++] = cur;
            // Reverse in place so PathBuf[0] == startIdx and PathBuf[len-1] == found
            for (int l = 0, r = len - 1; l < r; l++, r--)
            {
                int tmp = PathBuf[l]; PathBuf[l] = PathBuf[r]; PathBuf[r] = tmp;
            }
            pathLen = len;
            return true;
        }

        // Compute outward single-owner wall belt around builtWall:
        //   d=0 Course1 (WALL=25), d=1 Course2 (WALL=25), d=2 Course3 (WALL=25, flush with +2 projecting towers),
        //   d=3 Crenel (CRENAL=26, excluding Lookout 110 adjacency per DE 2.8.2 b1cba4cf),
        //   d=4..6 FlushMoat (3x3 brush centered at d=5, 0-tile flush gap directly against d=3 crenel — ZERO d=4 dry bank!).
        // Enforces strict single-owner priority: Tower > Course1 > Course2 > Course3 > Crenel > FlushMoat.
        public void ComputeSingleOwnerWallBelt(int w, int h, byte[] interiorMask, int[] builtWall, int builtCount,
            byte[] gateCutC1, byte[] gateCutBelt, byte[] gateLocal,
            byte[] towerCells, byte[] towerWrapWall, byte[] towerWrapCrenel, byte[] lookoutAdj,
            byte[] forbidMasonry, bool lushMap,
            out int c1Count, out int c2Count, out int c3Count, out int crenelCount, out int flushMoatCenters)
        {
            int tiles = w * h;
            for (int i = 0; i < tiles; i++)
            {
                OutDist[i] = 255;
                BeltRole[i] = RoleNone;
            }

            int qh = 0, qt = 0;
            for (int k = 0; k < builtCount; k++)
            {
                int idx = builtWall[k];
                if (idx >= 0 && idx < tiles && OutDist[idx] == 255)
                {
                    OutDist[idx] = 0;
                    BfsQueue[qt++] = idx;
                }
            }
            while (qh < qt)
            {
                int u = BfsQueue[qh++];
                byte d = OutDist[u];
                if (d >= 3) continue;
                byte nd = (byte)(d + 1);
                int lx = u % w, ly = u / w;
                if (lx > 0 && OutDist[u - 1] == 255 && interiorMask[u - 1] == 0 && (TerrainFlags[u - 1] & FlagBarrier) == 0) { OutDist[u - 1] = nd; BfsQueue[qt++] = u - 1; }
                if (lx < w - 1 && OutDist[u + 1] == 255 && interiorMask[u + 1] == 0 && (TerrainFlags[u + 1] & FlagBarrier) == 0) { OutDist[u + 1] = nd; BfsQueue[qt++] = u + 1; }
                if (ly > 0 && OutDist[u - w] == 255 && interiorMask[u - w] == 0 && (TerrainFlags[u - w] & FlagBarrier) == 0) { OutDist[u - w] = nd; BfsQueue[qt++] = u - w; }
                if (ly < h - 1 && OutDist[u + w] == 255 && interiorMask[u + w] == 0 && (TerrainFlags[u + w] & FlagBarrier) == 0) { OutDist[u + w] = nd; BfsQueue[qt++] = u + w; }
            }

            c1Count = c2Count = c3Count = crenelCount = flushMoatCenters = 0;
            // Pass 1: Tower > Course1 > Course2 > Course3 > Crenel (strict single-owner)
            for (int i = 0; i < tiles; i++)
            {
                if (towerCells != null && towerCells[i] != 0)
                {
                    BeltRole[i] = RoleTower;
                    GlobalForbidMoat[i] = 1;
                    continue;
                }
                byte d = OutDist[i];
                ushort tf = TerrainFlags[i];
                bool buildable = (tf & FlagBuildableWall) != 0 && (tf & FlagFord) == 0;
                if (d == 0)
                {
                    if (gateCutC1 != null && gateCutC1[i] != 0)
                    {
                        BeltRole[i] = RoleGateAperture;
                    }
                    else if (buildable)
                    {
                        // Never silently drop a primary d=0 C1 contour wall via forbidMasonry
                        // (which would bake a physical breach into a closed Ring 2/3 plan).
                        BeltRole[i] = RoleCourse1;
                        GlobalForbidMoat[i] = 1;
                        c1Count++;
                    }
                    continue;
                }
                if (forbidMasonry != null && forbidMasonry[i] != 0) continue;
                if (gateCutBelt != null && gateCutBelt[i] != 0) continue;
                if (!buildable) continue;
                if (d == 1)
                {
                    BeltRole[i] = RoleCourse2;
                    GlobalForbidMoat[i] = 1;
                    c2Count++;
                }
                else if (d == 2 || (towerWrapWall != null && towerWrapWall[i] != 0))
                {
                    BeltRole[i] = RoleCourse3;
                    GlobalForbidMoat[i] = 1;
                    c3Count++;
                }
                else if (d == 3 || (towerWrapCrenel != null && towerWrapCrenel[i] != 0))
                {
                    // DE 2.8.2 calibration (b1cba4cf): CRENAL=26 is refused directly adjacent to Lookout Tower (110).
                    if (lookoutAdj != null && lookoutAdj[i] != 0) continue;
                    BeltRole[i] = RoleCrenel;
                    GlobalForbidMoat[i] = 1;
                    crenelCount++;
                }
            }

            // Pass 2: 2-step outward Chebyshev BFS from finalized outermost belt masonry
            // (Tower | C1 | C2 | C3 | Crenel) so zero-gap flush moat centers (OutDist == 2,
            // 3x3 brush touching finalized masonry at d=1) remain continuous around regular
            // curtains, clipped 400w wall caps, AND projecting tower wraps!
            qh = 0; qt = 0;
            for (int i = 0; i < tiles; i++)
            {
                byte role = BeltRole[i];
                if (role == RoleTower || role == RoleCourse1 || role == RoleCourse2 ||
                    role == RoleCourse3 || role == RoleCrenel)
                {
                    OutDist[i] = 0;
                    BfsQueue[qt++] = i;
                }
                else
                {
                    OutDist[i] = 255;
                }
            }
            while (qh < qt)
            {
                int u = BfsQueue[qh++];
                byte d = OutDist[u];
                if (d >= 2) continue;
                byte nd = (byte)(d + 1);
                int lx = u % w, ly = u / w;
                for (int dy = -1; dy <= 1; dy++)
                {
                    int ny = ly + dy;
                    if (ny < 0 || ny >= h) continue;
                    int ro = ny * w;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        int nx = lx + dx;
                        if (nx < 0 || nx >= w) continue;
                        int ni = ro + nx;
                        if (OutDist[ni] == 255 && interiorMask[ni] == 0 &&
                            (TerrainFlags[ni] & FlagBarrier) == 0 && BeltRole[ni] == RoleNone)
                        {
                            OutDist[ni] = nd;
                            BfsQueue[qt++] = ni;
                        }
                    }
                }
            }

            // Pass 3: Atomic whole-3x3 zero-gap flush moat centers at masonryDist == 2 (0-tile flush gap!).
            ushort digFlag = lushMap ? FlagDiggableAny : FlagDiggableDry;
            for (int ly = 1; ly < h - 1; ly++)
            {
                int ro = ly * w;
                for (int lx = 1; lx < w - 1; lx++)
                {
                    int i = ro + lx;
                    if (OutDist[i] != 2) continue;
                    if (GlobalForbidMoat[i] != 0 || (gateLocal != null && gateLocal[i] != 0)) continue;
                    bool ok = true;
                    for (int dy = -1; dy <= 1 && ok; dy++)
                    {
                        int r2 = (ly + dy) * w + lx;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int ti = r2 + dx;
                            byte role = BeltRole[ti];
                            if ((TerrainFlags[ti] & digFlag) == 0 || GlobalForbidMoat[ti] != 0 ||
                                (gateLocal != null && gateLocal[ti] != 0) ||
                                (role != RoleNone && role != RoleFlushMoat))
                            {
                                ok = false;
                                break;
                            }
                        }
                    }
                    if (!ok) continue;
                    flushMoatCenters++;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int r2 = (ly + dy) * w + lx;
                        BeltRole[r2 - 1] = RoleFlushMoat;
                        BeltRole[r2] = RoleFlushMoat;
                        BeltRole[r2 + 1] = RoleFlushMoat;
                    }
                }
            }
        }

        // Flood-fill connected dry walkable interior strictly inside r3Interior from courtyard seeds into FreeGrid.
        public int FloodInteriorFreeGrid(int w, int h, byte[] r3Interior, byte[] solidObs, int[] seedIndices, int seedCount)
        {
            int tiles = w * h;
            Array.Clear(FreeGrid, 0, tiles);
            int qh = 0, qt = 0;
            for (int s = 0; s < seedCount; s++)
            {
                int baseIdx = seedIndices[s];
                if (baseIdx < 0 || baseIdx >= tiles) continue;
                int bx = baseIdx % w, by = baseIdx / w;
                for (int dy = -1; dy <= 1; dy++)
                {
                    int ny = by + dy;
                    if (ny < 0 || ny >= h) continue;
                    int ro = ny * w;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = bx + dx;
                        if (nx < 0 || nx >= w) continue;
                        int si = ro + nx;
                        if (r3Interior[si] != 0 && (TerrainFlags[si] & FlagConn) != 0 &&
                            (solidObs == null || solidObs[si] == 0) && FreeGrid[si] == 0)
                        {
                            FreeGrid[si] = 1;
                            BfsQueue[qt++] = si;
                        }
                    }
                }
            }
            while (qh < qt)
            {
                int u = BfsQueue[qh++];
                int lx = u % w, ly = u / w;
                if (lx > 0 && r3Interior[u - 1] != 0 && (TerrainFlags[u - 1] & FlagConn) != 0 &&
                    (solidObs == null || solidObs[u - 1] == 0) && FreeGrid[u - 1] == 0)
                { FreeGrid[u - 1] = 1; BfsQueue[qt++] = u - 1; }
                if (lx < w - 1 && r3Interior[u + 1] != 0 && (TerrainFlags[u + 1] & FlagConn) != 0 &&
                    (solidObs == null || solidObs[u + 1] == 0) && FreeGrid[u + 1] == 0)
                { FreeGrid[u + 1] = 1; BfsQueue[qt++] = u + 1; }
                if (ly > 0 && r3Interior[u - w] != 0 && (TerrainFlags[u - w] & FlagConn) != 0 &&
                    (solidObs == null || solidObs[u - w] == 0) && FreeGrid[u - w] == 0)
                { FreeGrid[u - w] = 1; BfsQueue[qt++] = u - w; }
                if (ly < h - 1 && r3Interior[u + w] != 0 && (TerrainFlags[u + w] & FlagConn) != 0 &&
                    (solidObs == null || solidObs[u + w] == 0) && FreeGrid[u + w] == 0)
                { FreeGrid[u + w] = 1; BfsQueue[qt++] = u + w; }
            }
            return qt;
        }

        // Connected 6x6 Ring 3 overflow pad allocation using exact O(1) 28-cycle boundary-arc topology guard
        // + early-exit epoch-stamped interior-only (r3_int) BFS on pinch-point candidates (arcs >= 2).
        // Guarantees G_k = G_0 \ (P_1 U ... U P_k) stays ONE single 4-connected dry interior component!
        // Reproduces Back2Back (83, 321) articulation-choke rejection with ZERO heap allocations.
        public void AllocateConnectedOverflowPads(int w, int h, int x0, int y0,
            byte[] r3Interior, byte[] ovflExcl, int maxPads,
            out int acceptedCount, out int rejectedChokeCount, out int pinchBfsCalls)
        {
            acceptedCount = 0;
            rejectedChokeCount = 0;
            pinchBfsCalls = 0;
            int capPads = maxPads > MaxOverflowPads ? MaxOverflowPads : maxPads;

            for (int ly = 3; ly <= h - 10 && acceptedCount < capPads; ly += 2)
            {
                for (int lx = 3; lx <= w - 10 && acceptedCount < capPads; lx += 2)
                {
                    bool ok = true;
                    for (int dy = 0; dy < 6 && ok; dy++)
                    {
                        int ro = (ly + dy) * w + lx;
                        for (int dx = 0; dx < 6; dx++)
                        {
                            int i = ro + dx;
                            if (r3Interior[i] == 0 || (TerrainFlags[i] & FlagBuildableWall) == 0 ||
                                ovflExcl[i] != 0 || FreeGrid[i] == 0)
                            {
                                ok = false;
                                break;
                            }
                        }
                    }
                    if (!ok) continue;

                    // Classify the 28-tile 4-connected perimeter cycle around candidate 6x6 pad P
                    bool hasOrthoApproach = false;
                    for (int ri = 0; ri < 28; ri++)
                    {
                        int nx = lx + Ring28Dx[ri], ny = ly + Ring28Dy[ri];
                        if (nx >= 0 && nx < w && ny >= 0 && ny < h)
                        {
                            int ni = ny * w + nx;
                            ringIdx[ri] = ni;
                            bool free = FreeGrid[ni] != 0;
                            ringFree[ri] = free;
                            if (free && !Ring28IsCorner[ri]) hasOrthoApproach = true;
                        }
                        else
                        {
                            ringIdx[ri] = -1;
                            ringFree[ri] = false;
                        }
                    }

                    if (!hasOrthoApproach)
                    {
                        if (rejectedChokeCount < MaxRejectedChokes)
                        {
                            RejectedChokeX[rejectedChokeCount] = x0 + lx;
                            RejectedChokeY[rejectedChokeCount] = y0 + ly;
                        }
                        rejectedChokeCount++;
                        continue;
                    }

                    // Extract maximal 4-connected free arcs along the 28-cycle
                    int arcCount = 0;
                    for (int ri = 0; ri < 28; ri++)
                    {
                        int prev = ri == 0 ? 27 : ri - 1;
                        if (ringFree[ri] && !ringFree[prev])
                            arcHeads[arcCount++] = ringIdx[ri];
                    }
                    if (arcCount == 0 && ringFree[0])
                        arcHeads[arcCount++] = ringIdx[0];

                    if (arcCount >= 2)
                    {
                        // Pinch-point candidate: temporarily occupy P and verify all arcs stay connected in G \ P!
                        pinchBfsCalls++;
                        for (int dy = 0; dy < 6; dy++)
                        {
                            int ro = (ly + dy) * w + lx;
                            for (int dx = 0; dx < 6; dx++) FreeGrid[ro + dx] = 0;
                        }

                        int targetEpoch = NextEpoch();
                        int needTargets = 0;
                        for (int a = 1; a < arcCount; a++)
                        {
                            int ti = arcHeads[a];
                            if (BfsMark[ti] != targetEpoch)
                            {
                                BfsMark[ti] = targetEpoch;
                                needTargets++;
                            }
                        }

                        int visitEpoch = NextEpoch();
                        int qh = 0, qt = 0;
                        int start = arcHeads[0];
                        BfsMark[start] = visitEpoch;
                        BfsQueue[qt++] = start;
                        int foundTargets = 0;

                        while (qh < qt && foundTargets < needTargets)
                        {
                            int u = BfsQueue[qh++];
                            int ulx = u % w, uly = u / w;
                            for (int dir = 0; dir < 4; dir++)
                            {
                                int ni;
                                if (dir == 0) ni = ulx > 0 ? u - 1 : -1;
                                else if (dir == 1) ni = ulx < w - 1 ? u + 1 : -1;
                                else if (dir == 2) ni = uly > 0 ? u - w : -1;
                                else ni = uly < h - 1 ? u + w : -1;
                                if (ni < 0 || FreeGrid[ni] == 0) continue;
                                int m = BfsMark[ni];
                                if (m == visitEpoch) continue;
                                if (m == targetEpoch)
                                {
                                    foundTargets++;
                                    BfsMark[ni] = visitEpoch;
                                    if (foundTargets == needTargets) break;
                                    BfsQueue[qt++] = ni;
                                }
                                else
                                {
                                    BfsMark[ni] = visitEpoch;
                                    BfsQueue[qt++] = ni;
                                }
                            }
                        }

                        if (foundTargets < needTargets)
                        {
                            // True articulation choke: restore FreeGrid and reject P!
                            for (int dy = 0; dy < 6; dy++)
                            {
                                int ro = (ly + dy) * w + lx;
                                for (int dx = 0; dx < 6; dx++) FreeGrid[ro + dx] = 1;
                            }
                            if (rejectedChokeCount < MaxRejectedChokes)
                            {
                                RejectedChokeX[rejectedChokeCount] = x0 + lx;
                                RejectedChokeY[rejectedChokeCount] = y0 + ly;
                            }
                            rejectedChokeCount++;
                            continue;
                        }
                    }
                    else
                    {
                        for (int dy = 0; dy < 6; dy++)
                        {
                            int ro = (ly + dy) * w + lx;
                            for (int dx = 0; dx < 6; dx++) FreeGrid[ro + dx] = 0;
                        }
                    }

                    // Accept connected 6x6 overflow pad & reserve 1-tile perimeter buffer in ovflExcl
                    OvflPadX[acceptedCount] = x0 + lx;
                    OvflPadY[acceptedCount] = y0 + ly;
                    acceptedCount++;
                    for (int dy = -1; dy <= 6; dy++)
                    {
                        int ny = ly + dy;
                        if (ny < 0 || ny >= h) continue;
                        int ro = ny * w;
                        for (int dx = -1; dx <= 6; dx++)
                        {
                            int nx = lx + dx;
                            if (nx >= 0 && nx < w) ovflExcl[ro + nx] = 1;
                        }
                    }
                }
            }
        }

        // Verify zero lost interior free tiles after all overflow pads are occupied simultaneously.
        public int CountLostInteriorFreeTiles(int w, int h, byte[] r3Interior, byte[] preFreeMask,
            int[] seedIndices, int seedCount)
        {
            int tiles = w * h;
            int ep = NextEpoch();
            int qh = 0, qt = 0;
            for (int s = 0; s < seedCount; s++)
            {
                int baseIdx = seedIndices[s];
                if (baseIdx < 0 || baseIdx >= tiles) continue;
                int bx = baseIdx % w, by = baseIdx / w;
                for (int dy = -1; dy <= 1; dy++)
                {
                    int ny = by + dy;
                    if (ny < 0 || ny >= h) continue;
                    int ro = ny * w;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = bx + dx;
                        if (nx < 0 || nx >= w) continue;
                        int si = ro + nx;
                        if (r3Interior[si] != 0 && FreeGrid[si] != 0 && BfsMark[si] != ep)
                        {
                            BfsMark[si] = ep;
                            BfsQueue[qt++] = si;
                        }
                    }
                }
            }
            while (qh < qt)
            {
                int u = BfsQueue[qh++];
                int lx = u % w, ly = u / w;
                if (lx > 0 && r3Interior[u - 1] != 0 && FreeGrid[u - 1] != 0 && BfsMark[u - 1] != ep) { BfsMark[u - 1] = ep; BfsQueue[qt++] = u - 1; }
                if (lx < w - 1 && r3Interior[u + 1] != 0 && FreeGrid[u + 1] != 0 && BfsMark[u + 1] != ep) { BfsMark[u + 1] = ep; BfsQueue[qt++] = u + 1; }
                if (ly > 0 && r3Interior[u - w] != 0 && FreeGrid[u - w] != 0 && BfsMark[u - w] != ep) { BfsMark[u - w] = ep; BfsQueue[qt++] = u - w; }
                if (ly < h - 1 && r3Interior[u + w] != 0 && FreeGrid[u + w] != 0 && BfsMark[u + w] != ep) { BfsMark[u + w] = ep; BfsQueue[qt++] = u + w; }
            }
            int lost = 0;
            for (int i = 0; i < tiles; i++)
                if (preFreeMask[i] != 0 && FreeGrid[i] != 0 && BfsMark[i] != ep) lost++;
            return lost;
        }

        // Compute Chebyshev-like interior depth from outside into outDist (0 = outside, 1 = contour, 2 = margin 1, ...).
        public void ComputeInteriorMarginDist(int w, int h, byte[] interiorMask, byte[] outDist)
        {
            int tiles = w * h;
            int qh = 0, qt = 0;
            for (int i = 0; i < tiles; i++)
            {
                if (interiorMask[i] == 0)
                {
                    outDist[i] = 0;
                    BfsQueue[qt++] = i;
                }
                else
                {
                    outDist[i] = 255;
                }
            }
            while (qh < qt)
            {
                int u = BfsQueue[qh++];
                byte d = outDist[u];
                if (d >= 64) continue;
                byte nd = (byte)(d + 1);
                int lx = u % w, ly = u / w;
                for (int dy = -1; dy <= 1; dy++)
                {
                    int ny = ly + dy;
                    if (ny < 0 || ny >= h) continue;
                    int ro = ny * w;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        int nx = lx + dx;
                        if (nx < 0 || nx >= w) continue;
                        int ni = ro + nx;
                        if (outDist[ni] == 255)
                        {
                            outDist[ni] = nd;
                            BfsQueue[qt++] = ni;
                        }
                    }
                }
            }
        }

        // Zero-alloc full benchmarkable core solver pass (R2 2x2 Dinic + R3 4x4 Dinic + CleanInterior
        // + single-owner belt w/ flush moat + 28-cycle connected overflow pads).
        public void RunCoreSolveBenchmark(int w, int h, int x0, int y0, int keepLx, int keepLy,
            bool lushMap, out int r2Wall, out int r3Wall, out int r3Nat, out int crenelTiles,
            out int flushMoats, out int ovflPads, out int rejectedChokes)
        {
            int tiles = w * h;
            Array.Clear(GlobalForbidMoat, 0, tiles);
            Array.Clear(R2Mask, 0, tiles);
            Array.Clear(R3Mask, 0, tiles);
            Array.Clear(ProtectedMask, 0, tiles);

            // R2 2x2 Dinic (alpha=0)
            Array.Clear(WorkMask, 0, tiles);
            for (int dy = -38; dy <= 38; dy++)
            {
                int ny = keepLy + dy;
                if (ny <= 1 || ny >= h - 1) continue;
                int ro = ny * w;
                for (int dx = -38; dx <= 38; dx++)
                {
                    int nx = keepLx + dx;
                    if (nx > 1 && nx < w - 1 && (TerrainFlags[ro + nx] & FlagBarrier) == 0)
                        WorkMask[ro + nx] = 1;
                }
            }
            SolveMinCut(w, h, 2, 0, 0, lushMap, R1Mask, WorkMask, R2Mask);
            seedScratch[0] = keepLy * w + keepLx;
            CleanInterior(w, h, R2Mask, R1Mask, seedScratch, 1);
            int r2Nat;
            ExtractContour(w, h, R2Mask, out r2Wall, out r2Nat);

            // R3 4x4 weighted Dinic (alpha_b=12, alpha_r=26) guarding R2+2
            DilateMask(w, h, R2Mask, 2, ProtectedMask);
            for (int i = 0; i < tiles; i++)
                if (ProtectedMask[i] != 0 && (TerrainFlags[i] & FlagBarrier) == 0) SourceMask[i] = 1;
            SolveMinCut(w, h, 4, 12, 26, lushMap, SourceMask, DomainMask, R3Mask);
            CleanInterior(w, h, R3Mask, ProtectedMask, seedScratch, 1);
            ExtractContour(w, h, R3Mask, out r3Wall, out r3Nat);

            int c1, c2, c3;
            ComputeSingleOwnerWallBelt(w, h, R3Mask, ContourBuf, r3Wall, null, null, null,
                null, null, null, null, null, lushMap,
                out c1, out c2, out c3, out crenelTiles, out flushMoats);

            // Connected 6x6 overflow pads in R3 interior using O(1) 28-cycle guard + pinch BFS
            for (int i = 0; i < tiles; i++)
            {
                byte solid = (byte)((BeltRole[i] != RoleNone || (TerrainFlags[i] & FlagSolidObs) != 0) ? 1 : 0);
                WorkMask[i] = solid;
                ClearMask[i] = (byte)((solid != 0 || R2Mask[i] != 0 || ProtectedMask[i] != 0 ||
                    GlobalForbidMoat[i] != 0 || (TerrainFlags[i] & FlagResource) != 0) ? 1 : 0);
            }
            FloodInteriorFreeGrid(w, h, R3Mask, WorkMask, seedScratch, 1);
            int bfsCalls;
            AllocateConnectedOverflowPads(w, h, x0, y0, R3Mask, ClearMask, MaxOverflowPads,
                out ovflPads, out rejectedChokes, out bfsCalls);
        }

        // Zero-alloc steady-state per-tick 16x16 clearance sector evaluator (0 B/tick GC!).
        public int RunClearanceAndReservationTick(int tick, int w, int h,
            int[] foeX, int[] foeY, byte[] foeSiege, int foeCount)
        {
            int blockedSectors = 0;
            int sw = (w + 15) / 16, sh = (h + 15) / 16;
            int totalSectors = sw * sh;
            if (totalSectors > MaxSectors) totalSectors = MaxSectors;
            for (int s = 0; s < totalSectors; s++)
            {
                int sx = (s % sw) * 16 + 8, sy = (s / sw) * 16 + 8;
                int trig = SectorActionTrigger[s];
                if (trig == 0) trig = ClearancePolicy.NativeBlockTileRadius;
                bool threatTrig = false, threatClr = false;
                for (int f = 0; f < foeCount; f++)
                {
                    int dx = foeX[f] - sx, dy = foeY[f] - sy;
                    int dSq = dx * dx + dy * dy;
                    int effTrig = (trig >= ClearancePolicy.MoatActionTriggerRadius && foeSiege[f] != 0)
                        ? ClearancePolicy.MoatActionSiegeTriggerRadius
                        : trig;
                    int effClr = effTrig + ClearancePolicy.ClearanceHysteresisExtra;
                    if (dSq < effTrig * effTrig) { threatTrig = true; threatClr = true; break; }
                    if (dSq < effClr * effClr) threatClr = true;
                }
                byte st = SectorState[s];
                if (threatTrig)
                {
                    SectorState[s] = (byte)ClearanceState.Contested;
                    SectorClearUntil[s] = tick + ClearancePolicy.VerifyClearTicks;
                    blockedSectors++;
                }
                else if (st != (byte)ClearanceState.Clear)
                {
                    if (threatClr)
                    {
                        SectorClearUntil[s] = tick + ClearancePolicy.VerifyClearTicks;
                        blockedSectors++;
                    }
                    else if (tick >= SectorClearUntil[s])
                    {
                        SectorState[s] = (byte)ClearanceState.Clear;
                    }
                    else
                    {
                        SectorState[s] = (byte)ClearanceState.VerifyClear;
                        blockedSectors++;
                    }
                }
            }
            return blockedSectors;
        }
    }
}
