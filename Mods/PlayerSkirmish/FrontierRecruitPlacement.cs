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
    private bool copperRecruitSiteEstablished;

    private sealed class InitialRecruitSite
    {
        internal int X, Y, RimObstructions;
        internal string Reason;
    }

    private static bool InitialRecruitStructure(int type)
    {
        return type == (int)Structure.STRUCT_BARRACKS_WOOD || type == (int)Structure.STRUCT_BARRACKS_STONE;
    }

    private bool CopperNeedsInitialRecruitSite(List<Building> own)
    {
        if (frontierName != "The Copper Rider" || copperRecruitSiteEstablished) return false;
        copperRecruitSiteEstablished = own.Any(b => InitialRecruitStructure(b.Type));
        return !copperRecruitSiteEstablished;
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
        return SelectInitialRecruitSite(home,radius,Terrain,
            (x,y) => Reserved(x,y) || reservedOuter != null && reservedOuter.Reserved(x,y),
            (x,y,tile) => {
                if (InitialRecruitSiteCoolingDown(recruitSiteRetryAfter,plan.Type,x,y,clock) ||
                    FrontierMineralReserved(plan.Type,x,y))
                    return null;
                string why;
                return EstatePlacement(plan,own,buildings,x,y,tile,out why) ? why : null;
            });
    }

    private static InitialRecruitSite SelectInitialRecruitSite(Building keep, int radius,
        Func<int,int,E.LogicDebugInfo> read, Func<int,int,bool> reserved,
        Func<int,int,E.LogicDebugInfo,string> estateAllowed)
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
        for (int dx = -radius / 4 * 4; dx <= radius; dx += 4) {
            for (int dy = -radius / 4 * 4; dy <= radius; dy += 4) {
                if (Math.Max(Math.Abs(dx),Math.Abs(dy)) < 8) continue;
                int x = keepX + dx, y = keepY + dy;
                int rim = InitialRecruitRim(x,y,tile,reserved);
                if (rim < 0) continue;
                string reason = estateAllowed(x,y,tile(x,y));
                if (reason != null) candidates.Add(new InitialRecruitSite {
                    X = x, Y = y, RimObstructions = rim, Reason = reason
                });
            }
        }
        // Room around the pad is a siting preference, not a native clearance rule.
        return candidates.OrderBy(site => site.RimObstructions)
            .ThenBy(site => SupportDistance(site.X,site.Y,keepX,keepY))
            .ThenBy(site => site.X).ThenBy(site => site.Y)
            .FirstOrDefault(site => InitialRecruitReachesKeep(site,keep,radius + 7,tile));
    }

    private static bool RecruitDryGround(E.LogicDebugInfo tile)
    {
        return tile.path_connection_layer > 0 && tile.structure_layer == 0 && !TeamEnclosure.Wall(tile) &&
            (tile.logic_layer & (MoatFlag | PlannedMoatFlag)) == 0 && !EstateTree(tile);
    }

    private static int InitialRecruitRim(int x, int y, Func<int,int,E.LogicDebugInfo> read, Func<int,int,bool> reserved)
    {
        int rim = 0, edge = RecruitFootprintRadius + 1;
        for (int dx = -edge; dx <= edge; dx++) {
            for (int dy = -edge; dy <= edge; dy++) {
                bool inFootprint = Math.Max(Math.Abs(dx),Math.Abs(dy)) <= RecruitFootprintRadius;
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
        Func<int,int,E.LogicDebugInfo> read)
    {
        const int edge = RecruitFootprintRadius + 1;
        var visited = new HashSet<int>();
        var open = new Queue<int>();
        Action<int,int> tryVisit = (x,y) => {
            if (!GameWorld.ContainsCoordinate(x,y) ||
                SupportDistance(x,y,keep.X+3,keep.Y+3) > radius ||
                SupportDistance(x,y,site.X,site.Y) <= RecruitFootprintRadius) return;
            int key = RecruitSiteKey(x,y);
            if (visited.Add(key) && RecruitDryGround(read(x,y))) open.Enqueue(key);
        };
        for (int offset = -RecruitFootprintRadius; offset <= RecruitFootprintRadius; offset++) {
            tryVisit(site.X+offset,site.Y-edge);
            tryVisit(site.X+offset,site.Y+edge);
            tryVisit(site.X-edge,site.Y+offset);
            tryVisit(site.X+edge,site.Y+offset);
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
