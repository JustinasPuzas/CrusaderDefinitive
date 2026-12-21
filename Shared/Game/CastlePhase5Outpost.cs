using System;
using System.Collections.Generic;
using System.Linq;
using E = EngineInterface;

namespace Crusader.Game
{
    public enum PatrolPairState
    {
        Assemble = 0,
        PacedTransit = 1,
        AnchorSkirmish = 2,
        MeleeBreakout = 3
    }

    public enum OutpostRecipeStatus
    {
        None = 0,
        FullRecipe = 1,
        ConstrainedFallback = 2
    }

    // Owner-Approved All-A (Decision 4A) Tier A 1:1 ARAB_HORSEMAN + PORTABLE_SHIELD Paced Patrol Policy.
    // Pure C# 5 / .NET 4.x deterministic policy & geometry helpers.
    public static class TierAPatrolPolicy
    {
        public const int BasePairs = 4;               // Owner Decision 4A: start 4 pairs (460g, 0 stone)
        public const int MaxPairs = 6;                // Owner Decision 4A: cap 6 pairs
        public const int HorseArcherGoldCost = 80;    // ARAB_HORSEMAN
        public const int PortableShieldGoldCost = 35; // 30g Engineer + 5g Portable Shield
        public const int BasePatrolGoldCost = BasePairs * (HorseArcherGoldCost + PortableShieldGoldCost); // 460g
        public const int GoldFloor = 500;
        public const int FoodFloor = 35;

        public const int AssembleMinEnemyDist = 24;
        public const int AssembleJoinDist = 3;

        public const int TransitShieldHopDist = 10;
        public const int TransitRiderPauseDist = 4;
        public const int RiderPaceCadenceTicks = 240;

        public const int SkirmishRangedEnterDist = 34;
        public const int SkirmishRangedExitDist = 38; // Hysteresis prevents boundary flicker at 34
        public const int SkirmishShieldAdvanceTiles = 2;
        public const int SkirmishShieldMinSpacing = 3;
        public const int SkirmishRiderMinLag = 1;
        public const int SkirmishRiderMaxLag = 2;

        public const int MeleeBreakoutEnterDist = 14;  // Trigger breakout when melee < 14
        public const int MeleeBreakoutRebindDist = 20; // Re-bind once melee > 20
        public const int BreakoutShieldPullMin = 12;
        public const int BreakoutShieldPullMax = 16;

        public static int Chebyshev(int ax, int ay, int bx, int by)
        {
            int dx = Math.Abs(ax - bx), dy = Math.Abs(ay - by);
            return dx > dy ? dx : dy;
        }

        public static bool CanFundTierAPatrol(bool hasMercenaryPost, bool hasEngineersGuild, int gold, int food)
        {
            return hasMercenaryPost && hasEngineersGuild && gold >= GoldFloor && food >= FoodFloor;
        }

        public static int TargetPairCount(int remoteBuildingCount, int remoteThreatCount, bool constrainedFallback, int gold)
        {
            if (remoteBuildingCount <= 0) return 0;
            int target = BasePairs;
            if (remoteBuildingCount >= 5 || remoteThreatCount >= 3 || (constrainedFallback && gold >= 900))
                target++;
            if (remoteBuildingCount >= 8 || remoteThreatCount >= 5 || (constrainedFallback && gold >= 1200))
                target++;
            if (target < BasePairs) target = BasePairs;
            if (target > MaxPairs) target = MaxPairs;
            return target;
        }

        public static PatrolPairState NextState(PatrolPairState current, int pairDist,
            int nearestMeleeDist, int nearestRangedDist, int nearestAnyEnemyDist)
        {
            // Shared highest-priority exit: melee closing inside < 14 immediately triggers breakout.
            if (nearestMeleeDist < MeleeBreakoutEnterDist)
                return PatrolPairState.MeleeBreakout;

            switch (current)
            {
                case PatrolPairState.MeleeBreakout:
                    if (nearestMeleeDist <= MeleeBreakoutRebindDist)
                        return PatrolPairState.MeleeBreakout;
                    if (nearestRangedDist <= SkirmishRangedEnterDist)
                        return PatrolPairState.AnchorSkirmish;
                    if (pairDist > TransitRiderPauseDist && nearestAnyEnemyDist >= AssembleMinEnemyDist)
                        return PatrolPairState.Assemble;
                    return PatrolPairState.PacedTransit;

                case PatrolPairState.Assemble:
                    if (pairDist <= AssembleJoinDist)
                    {
                        if (nearestRangedDist <= SkirmishRangedEnterDist)
                            return PatrolPairState.AnchorSkirmish;
                        if (nearestAnyEnemyDist >= AssembleMinEnemyDist)
                            return PatrolPairState.PacedTransit;
                    }
                    return PatrolPairState.Assemble;

                case PatrolPairState.PacedTransit:
                    if (nearestRangedDist <= SkirmishRangedEnterDist)
                        return PatrolPairState.AnchorSkirmish;
                    return PatrolPairState.PacedTransit;

                case PatrolPairState.AnchorSkirmish:
                    if (nearestRangedDist > SkirmishRangedExitDist)
                        return PatrolPairState.PacedTransit;
                    return PatrolPairState.AnchorSkirmish;

                default:
                    return PatrolPairState.Assemble;
            }
        }

        public static bool ShouldPauseRiderInTransit(int pairDist)
        {
            return pairDist > TransitRiderPauseDist;
        }

        public static void ComputeShieldTransitHop(int sx, int sy, int destX, int destY,
            out int hopX, out int hopY, int maxStep = TransitShieldHopDist)
        {
            int dx = destX - sx, dy = destY - sy;
            int span = Math.Max(Math.Abs(dx), Math.Abs(dy));
            if (span <= maxStep || span == 0)
            {
                hopX = destX;
                hopY = destY;
                return;
            }
            hopX = sx + (dx * maxStep) / span;
            hopY = sy + (dy * maxStep) / span;
        }

        // Compute a walkable leeward tile 1-2 tiles behind the portable shield (inside missile shield aura),
        // away from the threat/destination direction.
        public static bool ComputeLeewardRiderSlot(int sx, int sy, int threatOrDestX, int threatOrDestY,
            int homeX, int homeY, Func<int, int, bool> walkable, out int rx, out int ry)
        {
            rx = sx;
            ry = sy;
            int vx = sx - threatOrDestX, vy = sy - threatOrDestY;
            if (vx == 0 && vy == 0)
            {
                vx = homeX - sx;
                vy = homeY - sy;
            }
            if (vx == 0 && vy == 0) { vx = -1; vy = 0; }
            int vSpan = Math.Max(Math.Abs(vx), Math.Abs(vy));
            int lx = (int)Math.Round((double)vx / vSpan);
            int ly = (int)Math.Round((double)vy / vSpan);
            if (lx == 0 && ly == 0) { lx = Math.Sign(vx); ly = Math.Sign(vy); }

            int bestScore = int.MaxValue;
            bool found = false;
            for (int dist = SkirmishRiderMinLag; dist <= SkirmishRiderMaxLag; dist++)
            {
                for (int dx = -dist; dx <= dist; dx++)
                {
                    for (int dy = -dist; dy <= dist; dy++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != dist) continue;
                        int cx = sx + dx, cy = sy + dy;
                        if (!GameWorld.ContainsCoordinate(cx, cy)) continue;
                        if (walkable != null && !walkable(cx, cy)) continue;
                        int dot = dx * lx + dy * ly;
                        if (dot <= 0) continue; // strictly on the leeward/behind side
                        // Prefer direct leeward alignment at 1-2 tiles behind shield.
                        int idealX = sx + lx * dist, idealY = sy + ly * dist;
                        int alignErr = Math.Abs(cx - idealX) + Math.Abs(cy - idealY);
                        int score = alignErr * 10 + (dist == 1 ? 0 : 2) - dot * 3;
                        if (!found || CastlePlanScratch.DeterministicCompare(score, cx, cy, 0, bestScore, rx, ry, 0) < 0)
                        {
                            found = true;
                            bestScore = score;
                            rx = cx;
                            ry = cy;
                        }
                    }
                }
            }
            if (found) return true;

            // Fallback: any walkable tile at 1-2 tiles from shield if exact leeward is walled/cliffed.
            for (int dist = SkirmishRiderMinLag; dist <= SkirmishRiderMaxLag; dist++)
            {
                for (int dx = -dist; dx <= dist; dx++)
                {
                    for (int dy = -dist; dy <= dist; dy++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != dist) continue;
                        int cx = sx + dx, cy = sy + dy;
                        if (!GameWorld.ContainsCoordinate(cx, cy)) continue;
                        if (walkable != null && !walkable(cx, cy)) continue;
                        int score = dist * 10 - (dx * lx + dy * ly) * 4;
                        if (!found || CastlePlanScratch.DeterministicCompare(score, cx, cy, 0, bestScore, rx, ry, 0) < 0)
                        {
                            found = true;
                            bestScore = score;
                            rx = cx;
                            ry = cy;
                        }
                    }
                }
            }
            return found;
        }

        // AnchorSkirmish: position shield 2 tiles toward ranged foe while maintaining >= 3 spacing
        // from all sibling patrol shields and staying outside melee danger.
        public static bool ComputeSkirmishShieldSlot(int sx, int sy, int foeX, int foeY,
            IList<int[]> otherShields, Func<int, int, bool> walkable, Func<int, int, bool> safeFromMelee,
            out int tx, out int ty)
        {
            tx = sx;
            ty = sy;
            int dx = foeX - sx, dy = foeY - sy;
            int span = Math.Max(1, Math.Max(Math.Abs(dx), Math.Abs(dy)));
            int adv = Math.Min(SkirmishShieldAdvanceTiles, Math.Max(0, span - 4));
            int idealX = sx + (dx * adv) / span;
            int idealY = sy + (dy * adv) / span;

            int bestScore = int.MaxValue;
            bool found = false;
            for (int rad = 0; rad <= 5; rad++)
            {
                for (int ox = -rad; ox <= rad; ox++)
                {
                    for (int oy = -rad; oy <= rad; oy++)
                    {
                        if (Math.Max(Math.Abs(ox), Math.Abs(oy)) != rad) continue;
                        int cx = idealX + ox, cy = idealY + oy;
                        if (!GameWorld.ContainsCoordinate(cx, cy)) continue;
                        if (walkable != null && !walkable(cx, cy)) continue;
                        if (safeFromMelee != null && !safeFromMelee(cx, cy)) continue;

                        bool spaced = true;
                        if (otherShields != null)
                        {
                            for (int i = 0; i < otherShields.Count; i++)
                            {
                                var o = otherShields[i];
                                if (Chebyshev(cx, cy, o[0], o[1]) < SkirmishShieldMinSpacing)
                                {
                                    spaced = false;
                                    break;
                                }
                            }
                        }
                        if (!spaced) continue;

                        int distIdeal = Chebyshev(cx, cy, idealX, idealY);
                        int distFoe = Chebyshev(cx, cy, foeX, foeY);
                        int distCur = Chebyshev(cx, cy, sx, sy);
                        int score = distIdeal * 20 + Math.Abs(distCur - adv) * 6 + distFoe;
                        if (!found || CastlePlanScratch.DeterministicCompare(score, cx, cy, 0, bestScore, tx, ty, 0) < 0)
                        {
                            found = true;
                            bestScore = score;
                            tx = cx;
                            ty = cy;
                        }
                    }
                }
                if (found) break;
            }
            return found;
        }

        // MeleeBreakout: pull portable shield 12-16 tiles away from melee threat (toward home/rear).
        public static bool ComputeBreakoutShieldPull(int sx, int sy, int meleeX, int meleeY,
            int homeX, int homeY, Func<int, int, bool> walkable, out int px, out int py)
        {
            px = sx;
            py = sy;
            int awayX = sx - meleeX, awayY = sy - meleeY;
            if (awayX == 0 && awayY == 0) { awayX = homeX - sx; awayY = homeY - sy; }
            if (awayX == 0 && awayY == 0) { awayX = -1; awayY = 0; }
            int curMeleeDist = Chebyshev(sx, sy, meleeX, meleeY);

            double awayLen = Math.Sqrt((double)awayX * awayX + (double)awayY * awayY);
            double ux = awayLen > 0.001 ? awayX / awayLen : -1.0;
            double uy = awayLen > 0.001 ? awayY / awayLen : 0.0;

            int toHomeX = homeX - sx, toHomeY = homeY - sy;
            double homeLen = Math.Sqrt((double)toHomeX * toHomeX + (double)toHomeY * toHomeY);
            double hx = homeLen > 0.001 ? toHomeX / homeLen : ux;
            double hy = homeLen > 0.001 ? toHomeY / homeLen : uy;

            // Blend away vector with home direction when home isn't directly behind the melee attacker.
            double dotHome = ux * hx + uy * hy;
            double dirX = dotHome >= 0.0 ? (ux * 0.7 + hx * 0.3) : ux;
            double dirY = dotHome >= 0.0 ? (uy * 0.7 + hy * 0.3) : uy;
            double dLen = Math.Sqrt(dirX * dirX + dirY * dirY);
            if (dLen > 0.001) { dirX /= dLen; dirY /= dLen; }
            double perpX = -dirY, perpY = dirX;

            int[] pullDistances = { 14, 15, 16, 13, 12 };
            int[] latOffsets = { 0, 2, -2, 4, -4, 6, -6 };
            int bestScore = int.MaxValue;
            bool found = false;

            for (int di = 0; di < pullDistances.Length; di++)
            {
                int dist = pullDistances[di];
                for (int li = 0; li < latOffsets.Length; li++)
                {
                    int lat = latOffsets[li];
                    int cx = sx + (int)Math.Round(dirX * dist + perpX * lat);
                    int cy = sy + (int)Math.Round(dirY * dist + perpY * lat);
                    if (!GameWorld.ContainsCoordinate(cx, cy)) continue;
                    int moveDist = Chebyshev(sx, sy, cx, cy);
                    if (moveDist < BreakoutShieldPullMin || moveDist > BreakoutShieldPullMax) continue;
                    int newMeleeDist = Chebyshev(cx, cy, meleeX, meleeY);
                    if (newMeleeDist <= curMeleeDist + 4) continue;
                    if (walkable != null && !walkable(cx, cy)) continue;

                    int homeDist = Chebyshev(cx, cy, homeX, homeY);
                    int score = -newMeleeDist * 12 + Math.Abs(moveDist - 14) * 5 + Math.Abs(lat) * 4 + homeDist / 4;
                    if (!found || CastlePlanScratch.DeterministicCompare(score, cx, cy, 0, bestScore, px, py, 0) < 0)
                    {
                        found = true;
                        bestScore = score;
                        px = cx;
                        py = cy;
                    }
                }
            }
            return found;
        }

        public static bool ComputeRearAssemblyPoint(int sx, int sy, int homeX, int homeY,
            int nearestFoeX, int nearestFoeY, bool hasFoe, Func<int, int, bool> walkable, out int ax, out int ay)
        {
            ax = sx;
            ay = sy;
            if ((!hasFoe || Chebyshev(sx, sy, nearestFoeX, nearestFoeY) >= AssembleMinEnemyDist) &&
                (walkable == null || walkable(sx, sy)))
                return true;

            int dx = homeX - sx, dy = homeY - sy;
            int span = Math.Max(1, Math.Max(Math.Abs(dx), Math.Abs(dy)));
            for (int step = 2; step <= Math.Max(span, 32); step += 2)
            {
                int cx = sx + (dx * Math.Min(step, span)) / span;
                int cy = sy + (dy * Math.Min(step, span)) / span;
                if (!GameWorld.ContainsCoordinate(cx, cy)) continue;
                if (hasFoe && Chebyshev(cx, cy, nearestFoeX, nearestFoeY) < AssembleMinEnemyDist) continue;
                if (walkable != null && !walkable(cx, cy)) continue;
                ax = cx;
                ay = cy;
                return true;
            }
            // Fallback near home.
            for (int r = 4; r <= 14; r += 2)
            {
                for (int ox = -r; ox <= r; ox += 2)
                {
                    for (int oy = -r; oy <= r; oy += 2)
                    {
                        if (Math.Max(Math.Abs(ox), Math.Abs(oy)) != r) continue;
                        int cx = homeX + ox, cy = homeY + oy;
                        if (!GameWorld.ContainsCoordinate(cx, cy)) continue;
                        if (hasFoe && Chebyshev(cx, cy, nearestFoeX, nearestFoeY) < AssembleMinEnemyDist) continue;
                        if (walkable != null && !walkable(cx, cy)) continue;
                        ax = cx;
                        ay = cy;
                        return true;
                    }
                }
            }
            return false;
        }
    }

    public sealed partial class TeamEnclosure
    {
        public const int OutpostMinTotalTowers = 2;
        public const int OutpostMinLookouts = 1;
        public const int OutpostPreferredLookouts = 4;
        public const int OutpostMaxLookouts = 5;
        public const int OutpostTargetSquares = 1;
        public const int OutpostMinTowerSpacing = 7;
        public const int OutpostGoldFloor = 900;
        public const int OutpostFoodFloor = 40;
        public const int OutpostStoneReserveMargin = 25;
        public const int OutpostPostRing2GoldFloor = 500;
        public const int OutpostPostRing2FoodFloor = 35;
        public const int OutpostPostRing2StoneReserveMargin = 15;
        public const int OutpostPostRing2MaxThreatCount = 4;
        public const int OutpostMinClusterDist = 28;
        public const int OutpostMaxClusterDist = 115;

        public static bool MeetsOutpostTowerMinimum(int lookouts, int squares)
        {
            return (lookouts + squares >= OutpostMinTotalTowers) &&
                ((squares >= 1 && lookouts >= 1) || lookouts >= OutpostMinTotalTowers);
        }

        public sealed class OutpostBlueprintInfo
        {
            public OutpostRecipeStatus Status;
            public int CenterX, CenterY;
            public int Radius;
            public int WallTiles;
            public int NaturalBarrierTiles;
            public int GateCount;
            public int LookoutCount;
            public int SquareCount;
            public int VerifiedStairs;
            public int StoneBill;
            public int EarlyGoldEstimate;
            public string Reason;
        }

        public OutpostBlueprintInfo OutpostInfo { get; private set; }

        public static int ComputeOutpostStoneBill(IEnumerable<Site> sites)
        {
            if (sites == null) return 0;
            int wallCount = 0;
            int fixedStone = 0;
            foreach (var s in sites)
            {
                if (s.Mapper == 25) wallCount++;
                else if (s.Mapper == CrenelMapper) wallCount++;
                else if (s.Mapper == 27) fixedStone += 6;
                else if (s.Mapper == 110) fixedStone += 10;
                else if (s.Mapper == 113) fixedStone += 35;
                else if (s.Mapper == RoundTowerMapper) fixedStone += 40;
                else if (s.Mapper == LargeGateNSMapper || s.Mapper == LargeGateEWMapper) fixedStone += 20;
                else if (GateMapper(s.Mapper)) fixedStone += 10;
            }
            return HalfStoneCost(wallCount) + fixedStone;
        }

        public static bool CanAffordTierBOutpost(bool ring1Sealed, int gold, int food, int stone, int stoneBill,
            bool clusterCleared, bool ring2Sealed = false, int threatCount = 0)
        {
            if (!ring1Sealed || !clusterCleared) return false;
            bool postRing2Relaxed = ring2Sealed && threatCount < OutpostPostRing2MaxThreatCount;
            int goldFloor = postRing2Relaxed ? OutpostPostRing2GoldFloor : OutpostGoldFloor;
            int foodFloor = postRing2Relaxed ? OutpostPostRing2FoodFloor : OutpostFoodFloor;
            int stoneMargin = postRing2Relaxed ? OutpostPostRing2StoneReserveMargin : OutpostStoneReserveMargin;
            return gold >= goldFloor &&
                food >= foodFloor &&
                stone >= stoneBill + stoneMargin;
        }

        // Phase 5 Tier B Fortified Resource Outpost Blueprint:
        //   - Haul gates (1-2) with verified interior cluster->gate & exterior gate->home haul roads.
        //   - Prefers 1 +2 projecting Square Tower (113, artillery=true, for Tower Ballista + Engineer)
        //     + 4-5 +2 projecting Lookout Towers (110, min spacing 7) on wide open patches.
        //   - Qualifies on constrained mineral patches (e.g. Crater Lake, River Crossing) with >= 2 total towers
        //     (>= 1 Square + >= 1 Lookout, or >= 2 Lookouts when Square crowds out Lookouts).
        //   - Every tower has a verified TeamEnclosure:502-520 stair (25 landing + 6t 27 stair + 3x3 ground landing)
        //     reachable from the outpost courtyard BFS.
        //   - Returns null with info.Status == ConstrainedFallback if < 2 qualifying towers fit!
        public static TeamEnclosure PlanResourceOutpost(Building home, List<Building> cluster, Building enemy,
            IList<Building> buildings, Func<int, int, E.LogicDebugInfo> read, IEnumerable<TeamEnclosure> existingRings,
            out OutpostBlueprintInfo info, out HashSet<int> roads, HashSet<int> extraForbid = null,
            CastlePlanScratch scratch = null, int mapSize = 800)
        {
            info = new OutpostBlueprintInfo { Status = OutpostRecipeStatus.None, Reason = "no eligible cluster" };
            roads = new HashSet<int>();
            if (home == null || cluster == null || cluster.Count == 0 || read == null) return null;

            var ringList = existingRings == null ? new List<TeamEnclosure>() : existingRings.Where(r => r != null).ToList();
            var allBuildings = buildings ?? (IList<Building>)cluster;
            var tileCache = new Dictionary<int, E.LogicDebugInfo>();
            Func<int, int, E.LogicDebugInfo> cachedRead = (x, y) =>
            {
                if (!GameWorld.ContainsCoordinate(x, y)) return new E.LogicDebugInfo();
                int k = Key(x, y);
                E.LogicDebugInfo t;
                if (!tileCache.TryGetValue(k, out t)) { t = read(x, y); tileCache[k] = t; }
                return t;
            };

            int baseCx = (cluster.Min(b => b.X) + cluster.Max(b => b.X)) / 2;
            int baseCy = (cluster.Min(b => b.Y) + cluster.Max(b => b.Y)) / 2;
            int enemyX = enemy != null ? enemy.X : (baseCx + (baseCx - home.X));
            int enemyY = enemy != null ? enemy.Y : (baseCy + (baseCy - home.Y));

            TeamEnclosure bestPlan = null;
            OutpostBlueprintInfo bestInfo = null;
            HashSet<int> bestRoads = null;
            OutpostBlueprintInfo bestFallback = null;

            int[] margins = { 10, 12, 14, 8 };
            int[][] shifts = { new[] { 0, 0 }, new[] { -4, 0 }, new[] { 4, 0 }, new[] { 0, -4 }, new[] { 0, 4 } };

            for (int mi = 0; mi < margins.Length; mi++)
            {
                int margin = margins[mi];
                for (int si = 0; si < shifts.Length; si++)
                {
                    if (si > 0 && bestPlan != null &&
                        bestInfo.SquareCount >= OutpostTargetSquares && bestInfo.LookoutCount >= OutpostPreferredLookouts)
                        break;
                    int cx = baseCx + shifts[si][0];
                    int cy = baseCy + shifts[si][1];
                    int maxClusterR = 0;
                    for (int ci = 0; ci < cluster.Count; ci++)
                    {
                        int d = Distance(cx, cy, cluster[ci].X + 2, cluster[ci].Y + 2);
                        if (d > maxClusterR) maxClusterR = d;
                    }
                    int rad = Math.Max(14, maxClusterR + margin);
                    if (rad > 30) continue;
                    if (Distance(cx, cy, home.X, home.Y) < rad + 12) continue;

                    OutpostBlueprintInfo candInfo;
                    HashSet<int> candRoads;
                    var cand = TryPlanOutpostAt(home, cluster, enemyX, enemyY, allBuildings, cachedRead,
                        ringList, extraForbid, cx, cy, rad, mapSize, out candInfo, out candRoads);

                    if (cand != null && candInfo.Status == OutpostRecipeStatus.FullRecipe)
                    {
                        int candTowers = candInfo.LookoutCount + candInfo.SquareCount;
                        int bestTowers = bestInfo == null ? 0 : (bestInfo.LookoutCount + bestInfo.SquareCount);
                        bool better = bestPlan == null ||
                            candTowers > bestTowers ||
                            (candTowers == bestTowers && candInfo.SquareCount > bestInfo.SquareCount) ||
                            (candTowers == bestTowers && candInfo.SquareCount == bestInfo.SquareCount && candInfo.StoneBill < bestInfo.StoneBill) ||
                            (candTowers == bestTowers && candInfo.SquareCount == bestInfo.SquareCount && candInfo.StoneBill == bestInfo.StoneBill &&
                             CastlePlanScratch.DeterministicCompare(candInfo.WallTiles, candInfo.CenterX, candInfo.CenterY, 0,
                                 bestInfo.WallTiles, bestInfo.CenterX, bestInfo.CenterY, 0) < 0);
                        if (better)
                        {
                            bestPlan = cand;
                            bestInfo = candInfo;
                            bestRoads = candRoads;
                        }
                        if (bestInfo.SquareCount >= OutpostTargetSquares && bestInfo.LookoutCount >= OutpostMaxLookouts) break;
                    }
                    else if (candInfo != null && candInfo.Status == OutpostRecipeStatus.ConstrainedFallback)
                    {
                        bool betterFb = bestFallback == null ||
                            (candInfo.LookoutCount + candInfo.SquareCount * 2) > (bestFallback.LookoutCount + bestFallback.SquareCount * 2) ||
                            ((candInfo.LookoutCount + candInfo.SquareCount * 2) == (bestFallback.LookoutCount + bestFallback.SquareCount * 2) &&
                             candInfo.GateCount > bestFallback.GateCount);
                        if (betterFb) bestFallback = candInfo;
                    }
                }
                if (bestPlan != null &&
                    bestInfo.SquareCount >= OutpostTargetSquares && bestInfo.LookoutCount >= OutpostPreferredLookouts)
                    break;
            }

            if (bestPlan != null)
            {
                info = bestInfo;
                roads = bestRoads;
                bestPlan.OutpostInfo = bestInfo;
                return bestPlan;
            }

            if (bestFallback != null)
            {
                info = bestFallback;
            }
            else
            {
                info = new OutpostBlueprintInfo
                {
                    Status = OutpostRecipeStatus.ConstrainedFallback,
                    CenterX = baseCx,
                    CenterY = baseCy,
                    Reason = "no feasible outpost contour around remote cluster; ConstrainedFallback to Tier A patrol"
                };
            }
            roads = new HashSet<int>();
            return null;
        }

        private static bool OutpostTileConflictsExisting(int wx, int wy, List<TeamEnclosure> existingRings,
            HashSet<int> extraForbid, IList<Building> buildings, int ownerSeat)
        {
            if (extraForbid != null && extraForbid.Contains(Key(wx, wy))) return true;
            for (int ri = 0; ri < existingRings.Count; ri++)
            {
                var r = existingRings[ri];
                if (r.ContainsInterior(wx, wy, -1) || r.Reserved(wx, wy) ||
                    r.IsWallBeltMasonry(wx, wy) || r.IsFlushMoatBelt(wx, wy) || r.IsDividerExclusion(wx, wy))
                    return true;
            }
            if (buildings != null)
            {
                for (int bi = 0; bi < buildings.Count; bi++)
                {
                    var b = buildings[bi];
                    if (b == null || b.Owner == ownerSeat) continue;
                    if (Distance(wx, wy, b.X, b.Y) <= 7) return true;
                }
            }
            return false;
        }

        private static bool OutpostTileBuildableForMasonry(int wx, int wy, Func<int, int, E.LogicDebugInfo> read,
            IList<Building> buildings, List<TeamEnclosure> existingRings, HashSet<int> extraForbid, int ownerSeat)
        {
            if (!GameWorld.ContainsCoordinate(wx, wy)) return false;
            if (OutpostTileConflictsExisting(wx, wy, existingRings, extraForbid, buildings, ownerSeat)) return false;
            var t = read(wx, wy);
            if (!IsBuildableTile(t)) return false;
            if (OnStandingFarmFootprint(buildings, wx, wy)) return false;
            return true;
        }

        private static bool OutpostContourTileAcceptable(int wx, int wy, Func<int, int, E.LogicDebugInfo> read,
            IList<Building> buildings, List<TeamEnclosure> existingRings, HashSet<int> extraForbid, int ownerSeat,
            out bool isNatural)
        {
            isNatural = false;
            if (!GameWorld.ContainsCoordinate(wx, wy)) return false;
            var t = read(wx, wy);
            if (NaturalBarrierEx(t)) { isNatural = true; return true; }
            if ((t.logic_layer & Ford) != 0) return false;
            return OutpostTileBuildableForMasonry(wx, wy, read, buildings, existingRings, extraForbid, ownerSeat);
        }

        private static bool OutpostVerifyHaulPath(int startX, int startY, List<Building> targets,
            IList<Building> buildings, Func<int, int, E.LogicDebugInfo> read, HashSet<int> blocked,
            int minX, int maxX, int minY, int maxY, int ownerSeat, HashSet<int> roadsOut)
        {
            var friendlyGatesAndKeep = new HashSet<int>();
            for (int i = 0; i < buildings.Count; i++)
            {
                var b = buildings[i];
                if (b != null && b.Owner == ownerSeat && (Gate(b.Type) || (b.Type >= 40 && b.Type <= 44)))
                    friendlyGatesAndKeep.Add(b.Id);
            }
            Func<int, int, bool> pass = (x, y) =>
            {
                if (x < minX || x > maxX || y < minY || y > maxY || !GameWorld.ContainsCoordinate(x, y)) return false;
                if (blocked.Contains(Key(x, y))) return false;
                var t = read(x, y);
                bool onFriendlyFort = t.structure_layer != 0 && friendlyGatesAndKeep.Contains(t.structure_layer);
                if (t.path_connection_layer <= 0 || (!onFriendlyFort && Wall(t)) || NaturalBarrierEx(t) ||
                    (t.logic_layer & (WetMoatFlag | PlannedMoatFlag | DrawbridgeRaisedLogicFlag)) != 0)
                    return false;
                return t.structure_layer == 0 || onFriendlyFort;
            };
            if (!pass(startX, startY)) return false;

            int start = Key(startX, startY);
            var prev = new Dictionary<int, int> { { start, -1 } };
            var queue = new Queue<int>();
            queue.Enqueue(start);
            var remaining = new List<Building>(targets);
            while (queue.Count > 0 && prev.Count <= 45000)
            {
                int cell = queue.Dequeue(), x = cell / Width, y = cell % Width;
                for (int ri = remaining.Count - 1; ri >= 0; ri--)
                {
                    var dest = remaining[ri];
                    int fw = FarmPlotWidth(dest.Type);
                    int half = fw > 0 ? fw / 2 : 3;
                    if (Distance(x, y, dest.X + half, dest.Y + half) <= half + 4)
                    {
                        remaining.RemoveAt(ri);
                        for (int pt = cell; pt != -1; pt = prev[pt])
                        {
                            int rx = pt / Width, ry = pt % Width;
                            for (int dx = -2; dx <= 2; dx++)
                                for (int dy = -2; dy <= 2; dy++)
                                    if (GameWorld.ContainsCoordinate(rx + dx, ry + dy))
                                        roadsOut.Add(Key(rx + dx, ry + dy));
                        }
                    }
                }
                if (remaining.Count == 0) return true;
                var cur = read(x, y);
                for (int dir = 0; dir < 4; dir++)
                {
                    int nx = x + (dir == 0 ? -1 : dir == 1 ? 1 : 0);
                    int ny = y + (dir == 2 ? -1 : dir == 3 ? 1 : 0);
                    int next = Key(nx, ny);
                    if (prev.ContainsKey(next) || !pass(nx, ny)) continue;
                    if (!StepLinked(x, y, nx, ny, cur, read(nx, ny))) continue;
                    prev[next] = cell;
                    queue.Enqueue(next);
                }
            }
            return false;
        }

        private static TeamEnclosure TryPlanOutpostAt(Building home, List<Building> cluster,
            int enemyX, int enemyY, IList<Building> buildings, Func<int, int, E.LogicDebugInfo> read,
            List<TeamEnclosure> existingRings, HashSet<int> extraForbid, int cx, int cy, int rad, int mapSize,
            out OutpostBlueprintInfo info, out HashSet<int> roads)
        {
            roads = new HashSet<int>();
            info = new OutpostBlueprintInfo
            {
                Status = OutpostRecipeStatus.ConstrainedFallback,
                CenterX = cx,
                CenterY = cy,
                Radius = rad
            };
            int ownerSeat = home.Owner;

            int left = cx - rad, right = cx + rad, top = cy - rad, bottom = cy + rad;
            if (left < 6 || top < 6 || right >= Width - 6 || bottom >= Width - 6) return null;

            // Keep worker crop/mining footprints safely inside the outpost box.
            for (int ci = 0; ci < cluster.Count; ci++)
            {
                var b = cluster[ci];
                if (b.X - 5 <= left || b.X + 7 >= right || b.Y - 5 <= top || b.Y + 7 >= bottom)
                    return null;
            }
            // Never enclose an enemy building or keep.
            for (int bi = 0; bi < buildings.Count; bi++)
            {
                var b = buildings[bi];
                if (b != null && b.Owner != ownerSeat &&
                    b.X >= left - 7 && b.X <= right + 7 && b.Y >= top - 7 && b.Y <= bottom + 7)
                    return null;
            }

            // Build local window [x0..x1, y0..y1] covering box + 10-tile projection margin.
            int x0 = Math.Max(0, left - 10), x1 = Math.Min(Width - 1, right + 10);
            int y0 = Math.Max(0, top - 10), y1 = Math.Min(Width - 1, bottom + 10);
            int w = x1 - x0 + 1, h = y1 - y0 + 1;
            var outInt = new byte[w * h];
            for (int wy = top + 1; wy < bottom; wy++)
            {
                int ro = (wy - y0) * w;
                for (int wx = left + 1; wx < right; wx++)
                {
                    if (NaturalBarrierEx(read(wx, wy))) continue;
                    if (OutpostTileConflictsExisting(wx, wy, existingRings, extraForbid, buildings, ownerSeat)) continue;
                    outInt[ro + (wx - x0)] = 1;
                }
            }

            // Keep single connected interior component seeded from cluster buildings.
            var keepComp = new byte[w * h];
            var bfsQ = new Queue<int>();
            for (int ci = 0; ci < cluster.Count; ci++)
            {
                var b = cluster[ci];
                for (int dx = -2; dx <= 6; dx++)
                {
                    for (int dy = -2; dy <= 6; dy++)
                    {
                        int wx = b.X + dx, wy = b.Y + dy;
                        int lx = wx - x0, ly = wy - y0;
                        if (lx < 0 || lx >= w || ly < 0 || ly >= h) continue;
                        int li = ly * w + lx;
                        if (outInt[li] != 0 && keepComp[li] == 0)
                        {
                            keepComp[li] = 1;
                            bfsQ.Enqueue(li);
                        }
                    }
                }
            }
            while (bfsQ.Count > 0)
            {
                int cur = bfsQ.Dequeue();
                int lx = cur % w, ly = cur / w;
                for (int dir = 0; dir < 4; dir++)
                {
                    int nx = lx + (dir == 0 ? -1 : dir == 1 ? 1 : 0);
                    int ny = ly + (dir == 2 ? -1 : dir == 3 ? 1 : 0);
                    if (nx < 0 || nx >= w || ny < 0 || ny >= h) continue;
                    int ni = ny * w + nx;
                    if (outInt[ni] != 0 && keepComp[ni] == 0)
                    {
                        keepComp[ni] = 1;
                        bfsQ.Enqueue(ni);
                    }
                }
            }
            outInt = keepComp;

            // Verify every cluster building sits in the kept interior component.
            for (int ci = 0; ci < cluster.Count; ci++)
            {
                var b = cluster[ci];
                int lx = (b.X + 1) - x0, ly = (b.Y + 1) - y0;
                if (lx < 0 || lx >= w || ly < 0 || ly >= h || outInt[ly * w + lx] == 0) return null;
            }

            // Extract contour: 4-way boundary outside outInt. Every contour tile must be either
            // a NaturalBarrierEx or buildable for masonry (0 ford / unbuildable walls).
            var builtWall = new List<int[]>(); // [wx, wy, nx, ny]
            var builtSet = new HashSet<int>();
            int naturalTiles = 0;
            for (int ly = 1; ly < h - 1; ly++)
            {
                int ro = ly * w;
                for (int lx = 1; lx < w - 1; lx++)
                {
                    int li = ro + lx;
                    if (outInt[li] != 0) continue;
                    bool adjW = outInt[li - 1] != 0;
                    bool adjE = outInt[li + 1] != 0;
                    bool adjN = outInt[li - w] != 0;
                    bool adjS = outInt[li + w] != 0;
                    if (!adjW && !adjE && !adjN && !adjS) continue;

                    int wx = x0 + lx, wy = y0 + ly;
                    bool isNat;
                    if (!OutpostContourTileAcceptable(wx, wy, read, buildings, existingRings, extraForbid, ownerSeat, out isNat))
                        return null;
                    if (isNat) { naturalTiles++; continue; }

                    int nx = (adjW ? 1 : 0) - (adjE ? 1 : 0);
                    int ny = (adjN ? 1 : 0) - (adjS ? 1 : 0);
                    if (nx != 0 && ny != 0) { if (Math.Abs(wx - cx) >= Math.Abs(wy - cy)) ny = 0; else nx = 0; }
                    if (nx == 0 && ny == 0) { if (Math.Abs(wx - cx) >= Math.Abs(wy - cy)) nx = wx >= cx ? 1 : -1; else ny = wy >= cy ? 1 : -1; }
                    builtWall.Add(new[] { wx, wy, nx, ny });
                    builtSet.Add(Key(wx, wy));
                }
            }
            int minWallTiles = naturalTiles >= 12 ? 16 : 24;
            if (builtWall.Count < minWallTiles) return null;

            // Collect cluster building obstacle tiles so stairs/aprons never collide with mines/farms.
            var clusterObstacles = new HashSet<int>();
            for (int ci = 0; ci < cluster.Count; ci++)
            {
                var b = cluster[ci];
                int fw = FarmPlotWidth(b.Type);
                int span = fw > 0 ? fw : 6;
                for (int dx = -1; dx <= span; dx++)
                    for (int dy = -1; dy <= span; dy++)
                        if (GameWorld.ContainsCoordinate(b.X + dx, b.Y + dy))
                            clusterObstacles.Add(Key(b.X + dx, b.Y + dy));
            }

            // 1. Place 1-2 haul gates (facing home first, plus optional alternate gate).
            var gates = new List<Site>();
            var gateCutC1 = new HashSet<int>();
            var gateAprons = new HashSet<int>();
            var gateCandidates = builtWall
                .OrderBy(p => Distance(p[0], p[1], home.X, home.Y))
                .ThenBy(p => p[0]).ThenBy(p => p[1]).ToList();

            for (int pass = 0; pass < 2 && gates.Count < 2; pass++)
            {
                int bfsTries = 0;
                for (int gi = 0; gi < gateCandidates.Count && gates.Count < (pass == 0 ? 1 : 2) && bfsTries < 6; gi++)
                {
                    int gx = gateCandidates[gi][0], gy = gateCandidates[gi][1];
                    int nx = gateCandidates[gi][2], ny = gateCandidates[gi][3];
                    if (Math.Abs(nx) + Math.Abs(ny) != 1) continue;
                    if (pass == 1 && gates.Any(g => Distance(g.X, g.Y, gx, gy) < 16 || (g.OutX == nx && g.OutY == ny)))
                        continue;
                    if (pass == 0 && gates.Any(g => Distance(g.X, g.Y, gx, gy) < 12)) continue;

                    int px = -ny, py = nx;
                    int gateHeight = read(gx, gy).default_height_layer;
                    bool gOk = true;
                    // Check 5x5 flat buildable gate footprint + straight haul apron (-4..+6).
                    for (int fwd = -2; fwd <= 2 && gOk; fwd++)
                    {
                        for (int lat = -2; lat <= 2; lat++)
                        {
                            int tx = gx + nx * fwd + px * lat, ty = gy + ny * fwd + py * lat;
                            if (!OutpostTileBuildableForMasonry(tx, ty, read, buildings, existingRings, extraForbid, ownerSeat))
                            { gOk = false; break; }
                            if (clusterObstacles.Contains(Key(tx, ty))) { gOk = false; break; }
                            if (read(tx, ty).default_height_layer != gateHeight) { gOk = false; break; }
                        }
                    }
                    for (int fwd = -5; fwd <= 7 && gOk; fwd++)
                    {
                        for (int lat = -1; lat <= 1; lat++)
                        {
                            int tx = gx + nx * fwd + px * lat, ty = gy + ny * fwd + py * lat;
                            if (!GameWorld.ContainsCoordinate(tx, ty)) { gOk = false; break; }
                            var t = read(tx, ty);
                            if (t.path_connection_layer <= 0 || t.structure_layer != 0 || Wall(t) || NaturalBarrierEx(t) ||
                                (t.logic_layer & (WetMoatFlag | PlannedMoatFlag)) != 0)
                            { gOk = false; break; }
                            if ((fwd < -2 || fwd > 2) && builtSet.Contains(Key(tx, ty))) { gOk = false; break; }
                        }
                    }
                    if (!gOk) continue;

                    // Verify interior cluster->gate AND exterior gate->home haul paths!
                    bfsTries++;
                    var inBlock = new HashSet<int>(builtSet);
                    var trialRoads = new HashSet<int>();
                    bool inOk = OutpostVerifyHaulPath(gx - nx * 4, gy - ny * 4, cluster, buildings, read, inBlock,
                        left, right, top, bottom, ownerSeat, trialRoads);
                    if (!inOk) continue;

                    var outBlock = new HashSet<int>(builtSet);
                    for (int dx = -2; dx <= 2; dx++)
                        for (int dy = -2; dy <= 2; dy++)
                            outBlock.Add(Key(gx + dx, gy + dy));
                    bool outOk = OutpostVerifyHaulPath(gx + nx * 6, gy + ny * 6, new List<Building> { home }, buildings, read, outBlock,
                        Math.Max(1, Math.Min(left, home.X) - 18), Math.Min(Width - 2, Math.Max(right, home.X) + 18),
                        Math.Max(1, Math.Min(top, home.Y) - 18), Math.Min(Width - 2, Math.Max(bottom, home.Y) + 18),
                        ownerSeat, trialRoads);
                    if (!outOk) continue;

                    gates.Add(new Site { X = gx, Y = gy, Mapper = nx != 0 ? 145 : 144, OutX = nx, OutY = ny });
                    roads.UnionWith(trialRoads);
                    for (int fwd = -2; fwd <= 2; fwd++)
                        for (int lat = -2; lat <= 2; lat++)
                            gateCutC1.Add(Key(gx + nx * fwd + px * lat, gy + ny * fwd + py * lat));
                    for (int fwd = -5; fwd <= 8; fwd++)
                        for (int lat = -2; lat <= 2; lat++)
                            gateAprons.Add(Key(gx + nx * fwd + px * lat, gy + ny * fwd + py * lat));
                }
            }
            if (gates.Count == 0)
            {
                info.Reason = "no haul gate with verified cluster-to-home route";
                return null;
            }

            // 2. Courtyard reachability BFS inside outpost interior for O(1) stair ground-landing verification.
            var courtyard = new HashSet<int>();
            var cQueue = new Queue<int>();
            for (int gi = 0; gi < gates.Count; gi++)
            {
                var g = gates[gi];
                int sx = g.X - g.OutX * 4, sy = g.Y - g.OutY * 4;
                int sk = Key(sx, sy);
                if (courtyard.Add(sk)) cQueue.Enqueue(sk);
            }
            while (cQueue.Count > 0 && courtyard.Count < 16000)
            {
                int cell = cQueue.Dequeue(), px = cell / Width, py = cell % Width;
                var cur = read(px, py);
                for (int dir = 0; dir < 4; dir++)
                {
                    int nx = px + (dir == 0 ? -1 : dir == 1 ? 1 : 0);
                    int ny = py + (dir == 2 ? -1 : dir == 3 ? 1 : 0);
                    int lx = nx - x0, ly = ny - y0;
                    if (lx < 0 || lx >= w || ly < 0 || ly >= h || outInt[ly * w + lx] == 0) continue;
                    int nk = Key(nx, ny);
                    if (courtyard.Contains(nk) || builtSet.Contains(nk)) continue;
                    var t = read(nx, ny);
                    if (t.path_connection_layer <= 0 || t.structure_layer != 0 || Wall(t) || NaturalBarrierEx(t) ||
                        (t.logic_layer & (WetMoatFlag | PlannedMoatFlag)) != 0)
                        continue;
                    if (!StepLinked(px, py, nx, ny, cur, t)) continue;
                    courtyard.Add(nk);
                    cQueue.Enqueue(nk);
                }
            }

            // 3. Place 1 +2 projecting Square Tower (113, artillery=true) + 4-5 +2 projecting Lookouts (110)
            //    with verified TeamEnclosure:502-520 stairs reachable from the outpost courtyard!
            var towers = new List<Site>();
            var accessWalls = new List<Site>();
            var stairs = new List<Site>();
            var towerCells = new HashSet<int>();
            var stairForbid = new HashSet<int>(gateAprons);
            stairForbid.UnionWith(gateCutC1);
            stairForbid.UnionWith(clusterObstacles);

            var sortedContour = builtWall
                .OrderBy(p => Distance(p[0], p[1], enemyX, enemyY))
                .ThenBy(p => p[0]).ThenBy(p => p[1]).ToList();

            Func<int, bool> tryAddTower = mapper =>
            {
                int lo, hi;
                ProjectingTowerFootprintBounds(mapper, out lo, out hi);
                for (int i = 0; i < sortedContour.Count; i++)
                {
                    int wx = sortedContour[i][0], wy = sortedContour[i][1];
                    int nx = sortedContour[i][2], ny = sortedContour[i][3];
                    if (Math.Abs(nx) + Math.Abs(ny) != 1) continue;
                    if (gates.Any(g => Distance(wx, wy, g.X, g.Y) < 7)) continue;

                    int tx, ty;
                    ComputeProjectingTowerCursor(wx, wy, nx, ny, mapper, out tx, out ty);
                    if (towers.Any(t => Distance(tx, ty, t.X, t.Y) < OutpostMinTowerSpacing)) continue;

                    // Check footprint clear & buildable (never on minerals, gates, other towers, or existing rings).
                    bool fpOk = true;
                    var ownFootprint = new HashSet<int>();
                    for (int dx = lo; dx <= hi && fpOk; dx++)
                    {
                        for (int dy = lo; dy <= hi; dy++)
                        {
                            int fx = tx + dx, fy = ty + dy;
                            int fk = Key(fx, fy);
                            if (!OutpostTileBuildableForMasonry(fx, fy, read, buildings, existingRings, extraForbid, ownerSeat) ||
                                stairForbid.Contains(fk) || towerCells.Contains(fk))
                            { fpOk = false; break; }
                            ownFootprint.Add(fk);
                        }
                    }
                    if (!fpOk) continue;

                    // Verify TeamEnclosure:502-520 stair (25 landing wall at edge + 6t 27 stair + 3x3 clear ground landing)
                    // with straight / tangential L-turn fallback!
                    int inDx = -nx, inDy = -ny;
                    int edge = mapper == 113 ? ((inDx < 0 || inDy < 0) ? 4 : 3) : 2;
                    int wlX = tx + inDx * edge, wlY = ty + inDy * edge;
                    int wlx = wlX - x0, wly = wlY - y0;
                    if (wlx < 0 || wlx >= w || wly < 0 || wly >= h || outInt[wly * w + wlx] == 0) continue;
                    int wlk = Key(wlX, wlY);
                    if (stairForbid.Contains(wlk) || towerCells.Contains(wlk) ||
                        !OutpostTileBuildableForMasonry(wlX, wlY, read, buildings, existingRings, extraForbid, ownerSeat))
                        continue;

                    int[][] dirs = { new[] { inDx, inDy }, new[] { -inDy, inDx }, new[] { inDy, -inDx } };
                    Site placedAccess = null, placedStair = null;
                    HashSet<int> placedReserve = null;
                    var post = new Site { X = tx, Y = ty, Mapper = mapper, OutX = nx, OutY = ny, BeltRole = CastlePlanScratch.RoleTower };

                    for (int d = 0; d < 3; d++)
                    {
                        int sdx = dirs[d][0], sdy = dirs[d][1];
                        var reserve = new HashSet<int> { wlk };
                        bool sOk = true;
                        for (int step = 1; step <= 7 && sOk; step++)
                        {
                            int sx = wlX + sdx * step, sy = wlY + sdy * step;
                            int slx = sx - x0, sly = sy - y0;
                            if (slx < 0 || slx >= w || sly < 0 || sly >= h || outInt[sly * w + slx] == 0)
                            { sOk = false; break; }
                            int sk = Key(sx, sy);
                            if (stairForbid.Contains(sk) || towerCells.Contains(sk) || ownFootprint.Contains(sk) ||
                                !OutpostTileBuildableForMasonry(sx, sy, read, buildings, existingRings, extraForbid, ownerSeat))
                            { sOk = false; break; }
                            for (int rx = -1; rx <= 1 && sOk; rx++)
                            {
                                for (int ry = -1; ry <= 1; ry++)
                                {
                                    int ax = sx + rx, ay = sy + ry;
                                    if (!GameWorld.ContainsCoordinate(ax, ay)) { sOk = false; break; }
                                    int ak = Key(ax, ay);
                                    if (step == 7)
                                    {
                                        int alx = ax - x0, aly = ay - y0;
                                        if (alx < 0 || alx >= w || aly < 0 || aly >= h || outInt[aly * w + alx] == 0 ||
                                            stairForbid.Contains(ak) || towerCells.Contains(ak))
                                        { sOk = false; break; }
                                        var at = read(ax, ay);
                                        if (at.path_connection_layer <= 0 || at.structure_layer != 0 || Wall(at) || NaturalBarrierEx(at) ||
                                            (at.logic_layer & (WetMoatFlag | PlannedMoatFlag)) != 0)
                                        { sOk = false; break; }
                                    }
                                    else if (step >= 2 && (stairForbid.Contains(ak) || towerCells.Contains(ak)) && !ownFootprint.Contains(ak))
                                    { sOk = false; break; }
                                    if (!ownFootprint.Contains(ak)) reserve.Add(ak);
                                }
                            }
                        }
                        if (!sOk) continue;
                        int footX = wlX + sdx * 7, footY = wlY + sdy * 7;
                        if (!courtyard.Contains(Key(footX, footY))) continue;

                        placedAccess = new Site { X = wlX, Y = wlY, Mapper = 25, TowerAccess = true, ForTower = post };
                        placedStair = new Site
                        {
                            X = wlX + sdx,
                            Y = wlY + sdy,
                            EndX = wlX + 6 * sdx,
                            EndY = wlY + 6 * sdy,
                            Mapper = 27,
                            ForTower = post
                        };
                        placedReserve = reserve;
                        break;
                    }
                    if (placedStair == null) continue;

                    towers.Add(post);
                    accessWalls.Add(placedAccess);
                    stairs.Add(placedStair);
                    towerCells.UnionWith(ownFootprint);
                    stairForbid.UnionWith(ownFootprint);
                    stairForbid.UnionWith(placedReserve);
                    return true;
                }
                return false;
            };

            // Prefer 1 Square Tower (113, artillery=true) + up to 5 Lookout Towers (110).
            // On constrained shelves where a Square Tower crowds out Lookouts (leaving 1 Sq + 0 Lk),
            // retry Lookouts-only so >= 2 Lookouts still qualify for a live Tier B outpost!
            for (int i = 0; i < OutpostTargetSquares; i++) tryAddTower(113);
            for (int i = 0; i < OutpostMaxLookouts; i++) tryAddTower(110);

            int lkCount = towers.Count(t => t.Mapper == 110);
            int sqCount = towers.Count(t => t.Mapper == 113);
            if (!MeetsOutpostTowerMinimum(lkCount, sqCount) && sqCount > 0)
            {
                towers.Clear();
                accessWalls.Clear();
                stairs.Clear();
                towerCells.Clear();
                stairForbid.Clear();
                stairForbid.UnionWith(gateAprons);
                stairForbid.UnionWith(gateCutC1);
                stairForbid.UnionWith(clusterObstacles);
                for (int i = 0; i < OutpostMaxLookouts; i++) tryAddTower(110);
                lkCount = towers.Count(t => t.Mapper == 110);
                sqCount = towers.Count(t => t.Mapper == 113);
            }

            info.GateCount = gates.Count;
            info.LookoutCount = lkCount;
            info.SquareCount = sqCount;
            info.VerifiedStairs = stairs.Count;
            info.NaturalBarrierTiles = naturalTiles;

            if (!MeetsOutpostTowerMinimum(lkCount, sqCount))
            {
                info.Status = OutpostRecipeStatus.ConstrainedFallback;
                info.Reason = "ConstrainedFallback: only " + lkCount + " lookouts and " + sqCount +
                    " square fit (require >=" + OutpostMinTotalTowers + " towers: >=1 square + >=1 lookout or >=2 lookouts)";
                return null;
            }

            // Assemble TeamEnclosure sites: haul gates, +2 towers, verified stairs, and curtain walls (outside gate/tower cuts).
            var anchor = new Building { Id = -1, Owner = ownerSeat, Type = home.Type, X = cx, Y = cy };
            var plan = new TeamEnclosure(new List<Building> { anchor });
            plan.boundary = new Bounds { L = left, R = right, T = top, B = bottom };
            plan.PlanStage = 0;
            plan.NaturalTiles = naturalTiles;

            for (int i = 0; i < gates.Count; i++) plan.Sites.Add(gates[i]);
            for (int i = 0; i < towers.Count; i++) plan.Sites.Add(towers[i]);
            for (int i = 0; i < accessWalls.Count; i++) plan.Sites.Add(accessWalls[i]);
            for (int i = 0; i < stairs.Count; i++) plan.Sites.Add(stairs[i]);

            for (int i = 0; i < builtWall.Count; i++)
            {
                int wx = builtWall[i][0], wy = builtWall[i][1];
                int wk = Key(wx, wy);
                if (gateCutC1.Contains(wk) || towerCells.Contains(wk)) continue;
                plan.Sites.Add(new Site { X = wx, Y = wy, Mapper = 25, OutX = builtWall[i][2], OutY = builtWall[i][3] });
            }
            plan.DeduplicateSites();
            int wallCount = plan.Sites.Count(s => s.Mapper == 25 && !s.TowerAccess);

            // Populate interiorDist for exact ContainsInterior() checks on the outpost.
            plan.interiorX0 = x0;
            plan.interiorY0 = y0;
            plan.interiorW = w;
            plan.interiorH = h;
            plan.interiorDist = new byte[w * h];
            for (int i = 0; i < w * h; i++) plan.interiorDist[i] = outInt[i] != 0 ? (byte)2 : (byte)0;

            foreach (var s in plan.Sites) plan.Reserve(s.X, s.Y, s.Mapper == 25 ? 2 : 3);
            foreach (int rk in roads) plan.reserved.Add(rk);

            info.Status = OutpostRecipeStatus.FullRecipe;
            info.WallTiles = wallCount;
            info.StoneBill = ComputeOutpostStoneBill(plan.Sites);
            info.EarlyGoldEstimate = sqCount * 190 + (lkCount * 2 + sqCount * 4) * 12;
            info.Reason = "FullRecipe: " + lkCount + " Lookouts + " + sqCount + " Square/Ballista + " +
                gates.Count + " haul gates + " + stairs.Count + " verified stairs (" + info.StoneBill + "st + " + info.EarlyGoldEstimate + "g)";
            plan.OutpostInfo = info;
            return plan;
        }
    }
}
