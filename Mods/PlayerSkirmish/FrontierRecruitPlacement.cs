using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;
using Structure = Enums.eStructs;

public sealed unsafe partial class Captain
{
    private const int RecruitFootprintRadius = 2;
    private const int RecruitSiteBackoff = 1200;
    private readonly Dictionary<int,int> recruitSiteRetryAfter = new Dictionary<int,int>();
    private bool copperRecruitSiteEstablished, copperMercenaryPostEstablished;

    private sealed class InitialRecruitSite
    {
        internal int X, Y, RimObstructions;
        internal string Reason;
    }

    private static bool InitialRecruitStructure(int type)
    {
        return type == (int)Structure.STRUCT_BARRACKS_WOOD || type == (int)Structure.STRUCT_BARRACKS_STONE;
    }

    private void ObserveCopperRecruitSites(List<Building> own)
    {
        if (frontierName != "The Copper Rider" || copperMercenaryPostEstablished) return;
        copperMercenaryPostEstablished = own.Any(b => b.Type == (int)Structure.STRUCT_BARRACKS_WOOD);
        copperRecruitSiteEstablished |= copperMercenaryPostEstablished ||
            own.Any(b => b.Type == (int)Structure.STRUCT_BARRACKS_STONE);
    }

    private bool CopperNeedsInitialRecruitSite(int type)
    {
        return frontierName == "The Copper Rider" && InitialRecruitStructure(type) &&
            (type == (int)Structure.STRUCT_BARRACKS_WOOD ? !copperMercenaryPostEstablished : !copperRecruitSiteEstablished);
    }

    private static int RecruitSiteKey(int x, int y) { return x * GameWorld.NativeWidth + y; }

    private static int RecruitSiteRetryKey(int type, int x, int y)
    {
        return (type * GameWorld.NativeWidth + x) * GameWorld.NativeWidth + y;
    }

    private void DeferInitialRecruitSite(int type, int x, int y, int clock)
    {
        recruitSiteRetryAfter[RecruitSiteRetryKey(type,x,y)] = clock + RecruitSiteBackoff;
    }

    private static bool InitialRecruitSiteCoolingDown(Dictionary<int,int> retryAfter, int type, int x, int y, int clock)
    {
        int after;
        return retryAfter.TryGetValue(RecruitSiteRetryKey(type,x,y),out after) && clock < after;
    }

    private InitialRecruitSite FindInitialRecruitSite(Plan plan, int clock, int ordinaryRadius,
        List<Building> own, List<Building> buildings)
    {
        int radius = Math.Min(24,ordinaryRadius + 8);
        var region = LayerServiceRegion(plan.Building.Name);
        var stockpileReserve = StockpileExpansionReserve(buildings, InnerLayer);
        Func<int,int,bool> reserved = (x,y) => Reserved(x,y) || reservedOuter != null && reservedOuter.Reserved(x,y) ||
            stockpileReserve.Contains(RecruitSiteKey(x,y)) || TileBlockedByInFlightSettlement(x,y);
        bool isFourQuadBarracks = IsFourQuadBarracks(plan.Type);
        int rtMin = -RecruitFootprintRadius, rtMax = RecruitFootprintRadius;
        if (isFourQuadBarracks) FourQuadBarracksBounds(plan.Type, out rtMin, out rtMax);
        Func<int,int,E.LogicDebugInfo,string> geometricAllowed = (x,y,tile) => {
            if (FrontierMineralReserved(plan.Type,x,y) ||
                StockpileExpansionBlocked(plan.Type,x,y,buildings,stockpileReserve) ||
                FootprintHitsPlannedStairPad(plan.Type,x,y) ||
                FootprintOverlapsInFlightSettlement(plan.Type,x,y) ||
                AlliedRing1ServiceBlocked(plan.Type,x,y,buildings,layerTerrain))
                return null;
            if (isFourQuadBarracks) {
                bool valid = plan.Type == (int)Structure.STRUCT_BARRACKS_WOOD
                    ? CastleServicePolicy.MercenaryPostFootprintValid(x,y,layerTerrain,rtMin,rtMax)
                    : plan.Type == (int)Structure.STRUCT_BEDOUIN_STOCKADE
                        ? CastleServicePolicy.BedouinStockadeFootprintValid(x,y,layerTerrain,rtMin,rtMax)
                        : CastleServicePolicy.StoneBarracksFootprintValid(x,y,layerTerrain,rtMin,rtMax);
                if (!valid) return null;
                for (int dx = rtMin; dx <= rtMax; dx++)
                    for (int dy = rtMin; dy <= rtMax; dy++)
                        if (reserved(x+dx,y+dy) || FrontierMineralReserved(plan.Type,x+dx,y+dy))
                            return null;
            }
            string why;
            return EstatePlacement(plan,own,buildings,x,y,tile,out why,isFourQuadBarracks) ? why : null;
        };
        Func<int,int,E.LogicDebugInfo,string> allowed = (x,y,tile) => {
            if (InitialRecruitSiteCoolingDown(recruitSiteRetryAfter,plan.Type,x,y,clock) ||
                IsLayerSiteRejected(plan.Building.Name,x,y) ||
                IsSettlementSiteRejected(plan.Type,x,y,clock))
                return null;
            return geometricAllowed(x,y,tile);
        };

        if (region == null) return SelectInitialRecruitSite(home,radius,layerTerrain,reserved,allowed,
            checkUnlayeredRoute: true, minOff: rtMin, maxOff: rtMax);

        var routePlan = shared != null && ringStage >= 2 ? shared : region;
        var localRoutes = ActingKeepRoutes(routePlan,buildings,layerTerrain,12);
        HashSet<int> wideRoutes = null;
        bool wideRouteChecked = false;
        Func<HashSet<int>> getWideRoutes = () => {
            if (!wideRouteChecked) {
                wideRouteChecked = true;
                wideRoutes = ActingKeepRoutes(routePlan,buildings,layerTerrain,68);
            }
            return wideRoutes;
        };
        var routes = localRoutes ?? getWideRoutes();
        if (routes == null || routes.Count == 0) return null;
        Func<int,int,int> recruitCooldown = (x,y) => {
            int after, cool = 0;
            if (recruitSiteRetryAfter.TryGetValue(RecruitSiteRetryKey(plan.Type,x,y), out after) && clock < after)
                cool = layerPlacementTick + (after - clock);
            int settleCool = SettlementSiteCooldownUntil(plan.Type,x,y,clock);
            return settleCool > cool ? settleCool : cool;
        };
        InitialRecruitSite candidateSite = null;
        int targetX = home.X, targetY = home.Y;
        bool placed = LayerPlacement(plan,buildings,ref targetX,ref targetY,(x,y) => {
            // Keep transient cooldown screening out of candidateAllowed so LayerPlacement counts
            // geometrically valid inner pads accurately and waits through 1st-refusal cooldown
            // instead of falling back prematurely before the 2nd refusal blacklists the site.
            string why = geometricAllowed(x,y,layerTerrain(x,y));
            if (why == null) return false;
            bool reaches = InitialRecruitTouchesRoute(x,y,routes,rtMin,rtMax);
            if (!reaches) {
                var wider = getWideRoutes();
                reaches = wider != null && InitialRecruitTouchesRoute(x,y,wider,rtMin,rtMax);
            }
            if (!reaches) return false;
            int rim = InitialRecruitRim(x,y,layerTerrain,reserved,rtMin,rtMax);
            if (rim < 0) return false;
            candidateSite = new InitialRecruitSite {
                X = x, Y = y, RimObstructions = rim,
                Reason = why + (region.ContainsInterior(x,y,4) ? ", protected recruiting site" : ", exterior/Tier-2 recruiting fallback")
            };
            return true;
        }, stockpileReserve, respectRetryAfter: false, externalCooldownUntil: recruitCooldown, settlementClock: clock);
        InitialRecruitSite protectedSite = placed && candidateSite != null &&
            candidateSite.X == targetX && candidateSite.Y == targetY ? candidateSite : null;

        return ResolveProtectedRecruitSite(plan.Type,protectedSite,() => {
            var mineralHaulCorridors = isFourQuadBarracks ? CollectMineralHaulCorridorTiles(own,buildings,layerTerrain) : null;
            return SelectInitialRecruitSite(home,44,layerTerrain,
                (x,y) => reserved(x,y) || region.ContainsInterior(x,y,0) ||
                    (mineralHaulCorridors != null && mineralHaulCorridors.Contains(RecruitSiteKey(x,y))) ||
                    layerCapacity.Values.SelectMany(slots => slots).Any(p => Math.Abs(p.X-x)<7 && Math.Abs(p.Y-y)<7),
                (x,y,tile) => {
                    bool touches = InitialRecruitTouchesRoute(x,y,routes,rtMin,rtMax);
                    if (!touches) {
                        var wider = getWideRoutes();
                        touches = wider != null && InitialRecruitTouchesRoute(x,y,wider,rtMin,rtMax);
                    }
                    if (!touches) return null;
                    string why = allowed(x,y,tile);
                    return why == null ? null : why + ", reachable outside fallback";
                }, checkUnlayeredRoute: false, minOff: rtMin, maxOff: rtMax);
        });
    }

    private static InitialRecruitSite ResolveProtectedRecruitSite(int type, InitialRecruitSite protectedSite,
        Func<InitialRecruitSite> findOutsideSite)
    {
        if (protectedSite != null || (type != (int)Structure.STRUCT_BARRACKS_WOOD && type != (int)Structure.STRUCT_BEDOUIN_STOCKADE)) return protectedSite;
        return findOutsideSite();
    }

    private static bool InitialRecruitTouchesRoute(int x, int y, HashSet<int> routes,
        int minOff = -RecruitFootprintRadius, int maxOff = RecruitFootprintRadius)
    {
        int negEdge = minOff - 1, posEdge = maxOff + 1;
        Func<int,int,bool> reached = (px,py) => GameWorld.ContainsCoordinate(px,py) && routes.Contains(RecruitSiteKey(px,py));
        for (int offset = minOff; offset <= maxOff; offset++) {
            if (reached(x+offset,y+negEdge) || reached(x+offset,y+posEdge) ||
                reached(x+negEdge,y+offset) || reached(x+posEdge,y+offset)) return true;
        }
        return false;
    }

    private static InitialRecruitSite SelectInitialRecruitSite(Building keep, int radius,
        Func<int,int,E.LogicDebugInfo> read, Func<int,int,bool> reserved,
        Func<int,int,E.LogicDebugInfo,string> estateAllowed, bool checkUnlayeredRoute = true,
        int minOff = -RecruitFootprintRadius, int maxOff = RecruitFootprintRadius)
    {
        int keepX = keep.X + 3, keepY = keep.Y + 3;
        var cache = new Dictionary<int,E.LogicDebugInfo>();
        Func<int,int,E.LogicDebugInfo> tile = (x,y) => {
            if (!GameWorld.ContainsCoordinate(x,y)) return new E.LogicDebugInfo();
            int key = RecruitSiteKey(x,y);
            E.LogicDebugInfo ground;
            if (!cache.TryGetValue(key,out ground)) cache[key] = ground = read(x,y);
            return ground;
        };
        var candidates = new List<InitialRecruitSite>();
        Action<int> scan = stride => {
            int start = -radius / stride * stride;
            for (int dx = start; dx <= radius; dx += stride) {
                for (int dy = start; dy <= radius; dy += stride) {
                    if (Math.Max(Math.Abs(dx),Math.Abs(dy)) < 8) continue;
                    int x = keepX + dx, y = keepY + dy;
                    int rim = InitialRecruitRim(x,y,tile,reserved,minOff,maxOff);
                    if (rim < 0) continue;
                    string reason = estateAllowed(x,y,tile(x,y));
                    if (reason != null) candidates.Add(new InitialRecruitSite {
                        X = x, Y = y, RimObstructions = rim, Reason = reason
                    });
                }
            }
        };
        scan(4);
        if (candidates.Count == 0 && maxOff > RecruitFootprintRadius) scan(2);
        // Room around the pad is a siting preference, not a native clearance rule.
        return candidates.OrderBy(site => site.RimObstructions)
            .ThenBy(site => SupportDistance(site.X,site.Y,keepX,keepY))
            .ThenBy(site => site.X).ThenBy(site => site.Y)
            .FirstOrDefault(site => !checkUnlayeredRoute || InitialRecruitReachesKeep(site,keep,radius + 7,tile,minOff,maxOff));
    }

    private static bool RecruitDryGround(E.LogicDebugInfo tile)
    {
        return tile.path_connection_layer > 0 && tile.structure_layer == 0 && !TeamEnclosure.Wall(tile) &&
            (tile.logic_layer & (MoatFlag | PlannedMoatFlag)) == 0 && !EstateTree(tile);
    }

    private static int InitialRecruitRim(int x, int y, Func<int,int,E.LogicDebugInfo> read, Func<int,int,bool> reserved,
        int minOff = -RecruitFootprintRadius, int maxOff = RecruitFootprintRadius)
    {
        int rim = 0, negEdge = minOff - 1, posEdge = maxOff + 1;
        for (int dx = negEdge; dx <= posEdge; dx++) {
            for (int dy = negEdge; dy <= posEdge; dy++) {
                bool inFootprint = dx >= minOff && dx <= maxOff && dy >= minOff && dy <= maxOff;
                var tile = read(x+dx,y+dy);
                if (inFootprint) {
                    if (!RecruitDryGround(tile) || reserved(x+dx,y+dy)) return -1;
                } else if (!RecruitDryGround(tile)) {
                    rim++;
                }
            }
        }
        return rim;
    }

    private static bool InitialRecruitReachesKeep(InitialRecruitSite site, Building keep, int radius,
        Func<int,int,E.LogicDebugInfo> read, int minOff = -RecruitFootprintRadius, int maxOff = RecruitFootprintRadius)
    {
        int negEdge = minOff - 1, posEdge = maxOff + 1;
        var visited = new HashSet<int>();
        var open = new Queue<int>();
        Action<int,int> tryVisit = (x,y) => {
            int dx = x - site.X, dy = y - site.Y;
            if (!GameWorld.ContainsCoordinate(x,y) ||
                SupportDistance(x,y,keep.X+3,keep.Y+3) > radius ||
                (dx >= minOff && dx <= maxOff && dy >= minOff && dy <= maxOff)) return;
            int key = RecruitSiteKey(x,y);
            if (visited.Add(key) && RecruitDryGround(read(x,y))) open.Enqueue(key);
        };
        for (int offset = minOff; offset <= maxOff; offset++) {
            tryVisit(site.X+offset,site.Y+negEdge);
            tryVisit(site.X+offset,site.Y+posEdge);
            tryVisit(site.X+negEdge,site.Y+offset);
            tryVisit(site.X+posEdge,site.Y+offset);
        }
        while (open.Count > 0) {
            int key = open.Dequeue(), x = key / GameWorld.NativeWidth, y = key % GameWorld.NativeWidth;
            foreach (var step in MoatDirections) {
                int nx = x+step[0], ny = y+step[1];
                if (read(nx,ny).structure_layer == keep.Id) return true;
                tryVisit(nx,ny);
            }
        }
        return false;
    }
}
