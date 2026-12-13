using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;

public sealed unsafe partial class Captain
{
    private readonly Dictionary<int, EstateRetry> estateRetries = new Dictionary<int, EstateRetry>();
    private int previousFoodBuy = -1, lastFoodBuy = -1, previousWoodBuy = -1, lastWoodBuy = -1;
    private int closeWorkforceThreat, lastWorkforceAssault, emergencyWorkforceHires;
    private bool loggedEstateOwner;
    private List<int> estateTimberTrees;
    private int nextEstateTimberSurvey;
    private readonly TimberImport timberImport = new TimberImport();
    private const int OrchardOriginOffset = 5, OrchardWidth = 3, OrchardPlotWidth = 10, OrchardMinOasisTiles = 50;
    private const int OrchardLogicOpen = 0x8000, OrchardLogicAllowed = 0xB000;
    private const int OrchardGrassEdge = 0x01, OrchardLushGrass = 0x10, OrchardOasisGrass = 0x80;
    private const int InnFootprintRadius = 2, InnLogicAllowed = 0xA000;
    private readonly Dictionary<int,int> orchardTimeouts = new Dictionary<int,int>();
    private readonly Dictionary<int,int> innTimeouts = new Dictionary<int,int>();
    private readonly Dictionary<int,int> stockpileSiteRetryAfter = new Dictionary<int,int>();
    private static readonly int[][] OrchardSteps = {
        new[]{0,-1,1,16}, new[]{1,0,4,64}, new[]{0,1,16,1}, new[]{-1,0,64,4}
    };
    // Exact native mapper 72 planted apple-tree offsets within the 10x10 plot [ox..ox+9, oy..oy+9]
    // (verified 8/8 on Crater Lake & Border Patrol: each becomes impassable with path_linkage_layer == 0).
    private static readonly int[][] OrchardAppleTreeOffsets = {
        new[]{1,5}, new[]{1,9}, new[]{5,1}, new[]{5,5}, new[]{5,9}, new[]{9,1}, new[]{9,5}, new[]{9,9}
    };

    private bool CopperOrchardPlacement(int type) { return frontierName == "The Copper Rider" && type == Orchard; }
    private bool CopperInnPlacement(int type) { return frontierName == "The Copper Rider" && type == Inn; }

    private static int EstateCell(int x,int y) { return x * GameWorld.NativeWidth + y; }

    private static int EstateLastTimeout(Dictionary<int,int> timeouts,int cell)
    {
        int when;
        return timeouts.TryGetValue(cell,out when) ? when : -1;
    }

    private static bool ReciprocalStep(E.LogicDebugInfo from,int nx,int ny,int[] step,
        Func<int,int,E.LogicDebugInfo> read,out E.LogicDebugInfo to)
    {
        to=default(E.LogicDebugInfo);
        if((from.path_linkage_layer & step[2])==0)return false;
        to=read(nx,ny);
        return (to.path_linkage_layer & step[3])!=0;
    }

    private bool FindCopperOrchardSite(Plan plan,List<Building> own,List<Building> world,
        out int x,out int y,out string reason)
    {
        x=y=0;
        reason=null;
        var stockpileReserve=StockpileExpansionReserve(world,InnerLayer);
        Func<int,int,bool> reserved=(px,py)=>Reserved(px,py) || reservedOuter!=null && reservedOuter.Reserved(px,py) ||
            stockpileReserve.Contains(EstateCell(px,py));
        Func<int,int,bool> allowed=(px,py)=>{
            int lx=px, ly=py, ox=px-OrchardOriginOffset, oy=py-OrchardOriginOffset;
            return !FrontierMineralReserved(plan.Type,px,py) && !FrontierMineralReserved(plan.Type,ox+1,oy+1) &&
                LayerPlacement(plan,world,ref lx,ref ly) && LayerPlacement(plan,world,ref ox,ref oy);
        };
        int distance;
        if(!SelectCopperOrchardSite(home,plan.Radius,own,world,closedWorkerGates.Keys,orchardTimeouts,
            Terrain,reserved,allowed,out x,out y,out distance))return false;
        int site=EstateCell(x,y);
        reason="fertile clear orchard footprint with a worker-linked granary approach of "+distance+" ground steps";
        if(orchardTimeouts.ContainsKey(site))reason+=", oldest timeout among eligible cursors";
        return true;
    }

    private struct OrchardCandidate
    {
        public int Cell, Timeout, PreDistance, Oasis;
    }

    private static bool OrchardShedContains(int siteX,int siteY,int px,int py)
    {
        int ox=siteX-OrchardOriginOffset, oy=siteY-OrchardOriginOffset;
        return px>=ox && px<ox+OrchardWidth && py>=oy && py<oy+OrchardWidth;
    }

    private static bool OrchardAppleTreeContains(int siteX,int siteY,int px,int py)
    {
        int rx=px-(siteX-OrchardOriginOffset), ry=py-(siteY-OrchardOriginOffset);
        for(int i=0;i<OrchardAppleTreeOffsets.Length;i++)
            if(OrchardAppleTreeOffsets[i][0]==rx && OrchardAppleTreeOffsets[i][1]==ry)return true;
        return false;
    }

    private static bool OrchardPlacementBlocks(int siteX,int siteY,int px,int py)
    {
        return OrchardShedContains(siteX,siteY,px,py) || OrchardAppleTreeContains(siteX,siteY,px,py);
    }

    private static bool OrchardShedIntersects(int siteX,int siteY,HashSet<int> cells)
    {
        if(cells==null || cells.Count==0)return false;
        int ox=siteX-OrchardOriginOffset, oy=siteY-OrchardOriginOffset;
        for(int px=ox;px<ox+OrchardWidth;px++)for(int py=oy;py<oy+OrchardWidth;py++)
            if(GameWorld.ContainsCoordinate(px,py) && cells.Contains(EstateCell(px,py)))return true;
        return false;
    }

    private static bool OrchardPlacementIntersects(int siteX,int siteY,HashSet<int> cells)
    {
        if(OrchardShedIntersects(siteX,siteY,cells))return true;
        if(cells==null || cells.Count==0)return false;
        int ox=siteX-OrchardOriginOffset, oy=siteY-OrchardOriginOffset;
        foreach(var offset in OrchardAppleTreeOffsets) {
            int tx=ox+offset[0], ty=oy+offset[1];
            if(GameWorld.ContainsCoordinate(tx,ty) && cells.Contains(EstateCell(tx,ty)))return true;
        }
        return false;
    }

    private static bool SelectCopperOrchardSite(Building keep,int radius,List<Building> own,List<Building> world,
        IEnumerable<int> closedGates,Dictionary<int,int> timeouts,Func<int,int,E.LogicDebugInfo> terrain,
        Func<int,int,bool> reserved,Func<int,int,bool> allowed,out int x,out int y,out int distance)
    {
        x=y=distance=0;
        if(keep==null)return false;
        var granaries=own.Where(b=>b.Type==Granary).ToList();
        if(granaries.Count==0)return false;
        var tiles=new Dictionary<int,E.LogicDebugInfo>();
        Func<int,int,E.LogicDebugInfo> read=(px,py)=>{
            int cell=EstateCell(px,py);
            E.LogicDebugInfo tile;
            if(!tiles.TryGetValue(cell,out tile))tiles[cell]=tile=terrain(px,py);
            return tile;
        };
        var reservedCache=new Dictionary<int,bool>();
        Func<int,int,bool> isReserved=(px,py)=>{
            if(reserved==null)return false;
            int cell=EstateCell(px,py);
            bool hit;
            if(!reservedCache.TryGetValue(cell,out hit))reservedCache[cell]=hit=reserved(px,py);
            return hit;
        };
        int routeRadius=radius+90;
        HashSet<int> openGates, camps, keepSeeds;
        WorkerRoutePassages(keep,world,closedGates,out openGates,out camps);
        var workerGround=WorkerGroundComponent(keep,routeRadius,world,openGates,camps,read,out keepSeeds);
        if(workerGround.Count==0)return false;
        var granarySeeds=CollectGranaryApproaches(keep,routeRadius,granaries,workerGround,read);
        if(granarySeeds.Count==0)return false;
        var preGranaryDist=GranaryDistances(granarySeeds,workerGround,read);
        if(preGranaryDist.Count==0)return false;
        var candidates=new List<OrchardCandidate>();
        for(int px=Math.Max(0,keep.X-radius);px<=Math.Min(GameWorld.NativeWidth-1,keep.X+radius);px++) {
            for(int py=Math.Max(0,keep.Y-radius);py<=Math.Min(GameWorld.NativeWidth-1,keep.Y+radius);py++) {
                var tile=read(px,py);
                if(tile.town_oasis<=0 || !OrchardPlotTile(tile))continue;
                int preDist=MinPreGranaryExitDistance(px,py,preGranaryDist);
                if(preDist==int.MaxValue)continue;
                int cell=EstateCell(px,py);
                candidates.Add(new OrchardCandidate {
                    Cell=cell,
                    Timeout=EstateLastTimeout(timeouts,cell),
                    PreDistance=preDist,
                    Oasis=tile.town_oasis
                });
            }
        }
        // Validate expensive footprint, reservation, estate and post-placement checks lazily in
        // priority order so search stops as soon as pre-placement distance exceeds the best route.
        Func<int,int,bool> eligible=(px,py)=>
            OrchardFootprintClear(px,py,read,isReserved) && WithinKeepEstate(keep,world,px,py) &&
            (allowed==null || allowed(px,py));
        int site=SelectPostPlacementOrchard(candidates,keepSeeds,granarySeeds,workerGround,preGranaryDist,read,eligible,out distance);
        if(site<0)return false;
        x=site/GameWorld.NativeWidth;
        y=site%GameWorld.NativeWidth;
        return true;
    }

    private static bool OrchardGround(E.LogicDebugInfo tile)
    {
        return OrchardLevelGround(tile) && !EstateTree(tile);
    }

    private static bool OrchardLevelGround(E.LogicDebugInfo tile)
    {
        return tile.structure_layer==0 && tile.path_connection_layer>0 && tile.path_linkage_layer>0 &&
            tile.height_layer==tile.default_height_layer && !TeamEnclosure.Wall(tile) &&
            (tile.logic_layer&(PlannedMoatFlag|MoatFlag))==0;
    }

    private static void WorkerRoutePassages(Building keep,IList<Building> world,IEnumerable<int> closedGates,
        out HashSet<int> openGates,out HashSet<int> camps)
    {
        var closed=new HashSet<int>(closedGates ?? Enumerable.Empty<int>());
        openGates=new HashSet<int>(world.Where(b=>b.Owner==keep.Owner && TeamEnclosure.Gate(b.Type) &&
            !closed.Contains(b.Id)).Select(b=>b.Id));
        camps=new HashSet<int>(world.Where(b=>b.Owner==keep.Owner && b.Type==Campground &&
            SupportDistance(b.X,b.Y,keep.X+3,keep.Y+3)<=12).Select(b=>b.Id));
    }

    private static bool OrchardWalkable(E.LogicDebugInfo tile,HashSet<int> openGates,HashSet<int> camps)
    {
        // Wild forest trees with open path_linkage_layer are natively walkable (matching
        // CastleLayers.cs ground traversal) and off-shed plot trees are cleared by mapper 72;
        // impassable trunks (such as planted apple trees) carry path_linkage_layer == 0.
        if(tile.path_connection_layer<=0 || tile.path_linkage_layer<=0 ||
            (tile.logic_layer&(PlannedMoatFlag|MoatFlag))!=0)return false;
        if(openGates.Contains(tile.structure_layer))return true;
        return (tile.structure_layer==0 || camps.Contains(tile.structure_layer)) &&
            tile.height_layer==tile.default_height_layer && !TeamEnclosure.Wall(tile);
    }

    private static bool OrchardOasisTile(int ground)
    {
        return ground==OrchardLushGrass || ground==OrchardOasisGrass;
    }

    private static bool OrchardPlotTile(E.LogicDebugInfo tile)
    {
        int ground = tile.logic2_layer & 0xFF;
        return OrchardLevelGround(tile) && tile.occupancy_layer == 0 &&
            (tile.logic_layer & OrchardLogicOpen) != 0 && (tile.logic_layer & ~OrchardLogicAllowed) == 0 &&
            (ground == OrchardGrassEdge || OrchardOasisTile(ground));
    }

    private static bool OrchardFootprintClear(int x,int y,Func<int,int,E.LogicDebugInfo> read,Func<int,int,bool> reserved)
    {
        // Mapper 72 validates the full 10x10 plot anchored five tiles northwest of the cursor
        // (the 3x3 shed plus its eight orchard trees) without mutating native preview layers.
        // Native placement requires cursor town_oasis > 0, clears trees/shrubs (0x1000/0x2000),
        // rejects existing farm plots (0x0004), water/obstacles and height changes, requires
        // every cell's low byte to be exact grass/oasis (0x01, 0x10, 0x80) and >= 50 oasis cells
        // (0x10 or 0x80). Individual edge cells with town_oasis == 0 are natively accepted.
        if(!GameWorld.ContainsCoordinate(x,y) || read(x,y).town_oasis<=0)return false;
        int ox = x - OrchardOriginOffset, oy = y - OrchardOriginOffset;
        int baseHeight = -1, oasis = 0, remaining = OrchardPlotWidth * OrchardPlotWidth;
        for(int px=ox;px<ox+OrchardPlotWidth;px++)for(int py=oy;py<oy+OrchardPlotWidth;py++) {
            remaining--;
            if(!GameWorld.ContainsCoordinate(px,py) || reserved(px,py))return false;
            var tile=read(px,py);
            if(!OrchardPlotTile(tile))return false;
            if(baseHeight<0)baseHeight=tile.height_layer;
            else if(tile.height_layer!=baseHeight)return false;
            if(OrchardOasisTile(tile.logic2_layer & 0xFF))oasis++;
            if(oasis+remaining<OrchardMinOasisTiles)return false;
        }
        return oasis>=OrchardMinOasisTiles;
    }

    private static bool InnFootprintClear(int x,int y,Func<int,int,E.LogicDebugInfo> read,Func<int,int,bool> reserved)
    {
        int baseHeight = -1;
        for(int dx=-InnFootprintRadius;dx<=InnFootprintRadius;dx++)for(int dy=-InnFootprintRadius;dy<=InnFootprintRadius;dy++) {
            int px=x+dx, py=y+dy;
            if(!GameWorld.ContainsCoordinate(px,py) || reserved(px,py))return false;
            var tile=read(px,py);
            if(!OrchardGround(tile) || tile.occupancy_layer!=0 ||
                (tile.logic_layer & OrchardLogicOpen)==0 || (tile.logic_layer & ~InnLogicAllowed)!=0)return false;
            if(baseHeight<0)baseHeight=tile.height_layer;
            else if(tile.height_layer!=baseHeight)return false;
        }
        return true;
    }

    private bool FindCopperInnSite(Plan plan,List<Building> own,List<Building> world,out int x,out int y,out string reason)
    {
        x=y=0;
        reason=null;
        var stockpileReserve=StockpileExpansionReserve(world,InnerLayer);
        Func<int,int,bool> reserved=(px,py)=>Reserved(px,py) || reservedOuter!=null && reservedOuter.Reserved(px,py) ||
            stockpileReserve.Contains(EstateCell(px,py));
        var tiles=new Dictionary<int,E.LogicDebugInfo>();
        Func<int,int,E.LogicDebugInfo> read=(px,py)=>{
            int cell=EstateCell(px,py);
            E.LogicDebugInfo tile;
            if(!tiles.TryGetValue(cell,out tile))tiles[cell]=tile=Terrain(px,py);
            return tile;
        };
        int bestCell=-1, bestTimeout=int.MaxValue, bestDistance=int.MaxValue;
        string bestReason=null;
        int radius=plan.Radius;
        for(int px=Math.Max(InnFootprintRadius,home.X-radius);px<=Math.Min(GameWorld.NativeWidth-1-InnFootprintRadius,home.X+radius);px++) {
            for(int py=Math.Max(InnFootprintRadius,home.Y-radius);py<=Math.Min(GameWorld.NativeWidth-1-InnFootprintRadius,home.Y+radius);py++) {
                int distance=SupportDistance(home.X,home.Y,px,py);
                if(distance<6)continue;
                int cell=EstateCell(px,py);
                int timeout=EstateLastTimeout(innTimeouts,cell);
                if(timeout>bestTimeout || timeout==bestTimeout && distance>=bestDistance)continue;
                var tile=read(px,py);
                int lx=px, ly=py;
                string estateReason;
                if(!OrchardGround(tile) || FrontierMineralReserved(plan.Type,px,py) ||
                    !InnFootprintClear(px,py,read,reserved) || !LayerPlacement(plan,world,ref lx,ref ly) ||
                    !EstatePlacement(plan,own,world,px,py,tile,out estateReason))continue;
                bestCell=cell;
                bestTimeout=timeout;
                bestDistance=distance;
                bestReason=estateReason+", clear 5x5 inn footprint";
            }
        }
        if(bestCell<0)return false;
        x=bestCell/GameWorld.NativeWidth;
        y=bestCell%GameWorld.NativeWidth;
        reason=bestReason;
        return true;
    }

    private static HashSet<int> WorkerGroundComponent(Building keep,int radius,IList<Building> world,
        HashSet<int> openGates,HashSet<int> camps,Func<int,int,E.LogicDebugInfo> read,out HashSet<int> seeds)
    {
        seeds=new HashSet<int>();
        var component=new HashSet<int>();
        if(keep==null)return component;
        var body=new HashSet<int>();
        for(int px=Math.Max(0,keep.X-2);px<=Math.Min(GameWorld.NativeWidth-1,keep.X+12);px++)
            for(int py=Math.Max(0,keep.Y-2);py<=Math.Min(GameWorld.NativeWidth-1,keep.Y+12);py++)
                if(read(px,py).structure_layer==keep.Id)body.Add(EstateCell(px,py));
        if(body.Count==0)return component;
        var entries=new HashSet<int>(world.Where(b=>b.Owner==keep.Owner && IsKeepDoor(b.Type) &&
            SupportDistance(b.X,b.Y,keep.X+3,keep.Y+3)<=10).Select(b=>b.Id));
        var attachedEntries=new HashSet<int>();
        foreach(int cell in body) {
            int cx=cell/GameWorld.NativeWidth, cy=cell%GameWorld.NativeWidth;
            foreach(var step in OrchardSteps) {
                int nx=cx+step[0], ny=cy+step[1];
                if(GameWorld.ContainsCoordinate(nx,ny) && entries.Contains(read(nx,ny).structure_layer))
                    attachedEntries.Add(read(nx,ny).structure_layer);
            }
        }
        var queue=new Queue<int>();
        for(int px=Math.Max(0,keep.X-3);px<=Math.Min(GameWorld.NativeWidth-1,keep.X+13);px++) {
            for(int py=Math.Max(0,keep.Y-3);py<=Math.Min(GameWorld.NativeWidth-1,keep.Y+13);py++) {
                var via=read(px,py);
                bool floor=body.Contains(EstateCell(px,py)) && via.height_layer==via.default_height_layer;
                bool door=attachedEntries.Contains(via.structure_layer);
                if((!floor && !door) || via.path_connection_layer<=0 ||
                    (via.logic_layer&(PlannedMoatFlag|MoatFlag))!=0)continue;
                foreach(var step in OrchardSteps) {
                    int nx=px+step[0], ny=py+step[1];
                    if(!GameWorld.ContainsCoordinate(nx,ny) || SupportDistance(keep.X,keep.Y,nx,ny)>radius)continue;
                    E.LogicDebugInfo ground;
                    if(!ReciprocalStep(via,nx,ny,step,read,out ground))continue;
                    if(!OrchardWalkable(ground,openGates,camps) || openGates.Contains(ground.structure_layer))continue;
                    int next=EstateCell(nx,ny);
                    seeds.Add(next);
                    if(component.Add(next))queue.Enqueue(next);
                }
            }
        }
        while(queue.Count>0) {
            int current=queue.Dequeue();
            int px=current/GameWorld.NativeWidth, py=current%GameWorld.NativeWidth;
            var tile=read(px,py);
            foreach(var step in OrchardSteps) {
                int nx=px+step[0], ny=py+step[1];
                if(!GameWorld.ContainsCoordinate(nx,ny) || SupportDistance(keep.X,keep.Y,nx,ny)>radius)continue;
                int next=EstateCell(nx,ny);
                if(component.Contains(next))continue;
                E.LogicDebugInfo neighbor;
                if(!ReciprocalStep(tile,nx,ny,step,read,out neighbor) || !OrchardWalkable(neighbor,openGates,camps))continue;
                component.Add(next);
                queue.Enqueue(next);
            }
        }
        return component;
    }

    private static HashSet<int> CollectGranaryApproaches(Building keep,int radius,List<Building> granaries,
        HashSet<int> workerGround,Func<int,int,E.LogicDebugInfo> read)
    {
        var approaches=new HashSet<int>();
        foreach(var granary in granaries) {
            for(int px=Math.Max(0,granary.X-1);px<=Math.Min(GameWorld.NativeWidth-1,granary.X+8);px++) {
                for(int py=Math.Max(0,granary.Y-1);py<=Math.Min(GameWorld.NativeWidth-1,granary.Y+8);py++) {
                    var granaryTile=read(px,py);
                    if(granaryTile.structure_layer!=granary.Id)continue;
                    foreach(var step in OrchardSteps) {
                        int nx=px+step[0], ny=py+step[1];
                        if(!GameWorld.ContainsCoordinate(nx,ny) || SupportDistance(keep.X,keep.Y,nx,ny)>radius)continue;
                        E.LogicDebugInfo approach;
                        if(granaryTile.path_linkage_layer!=0 && !ReciprocalStep(granaryTile,nx,ny,step,read,out approach))
                            continue;
                        int cell=EstateCell(nx,ny);
                        if(workerGround.Contains(cell))approaches.Add(cell);
                    }
                }
            }
        }
        return approaches;
    }

    private static Dictionary<int,int> GranaryDistances(HashSet<int> granarySeeds,HashSet<int> workerGround,
        Func<int,int,E.LogicDebugInfo> read)
    {
        var reached=new Dictionary<int,int>();
        var queue=new Queue<int>();
        foreach(int seed in granarySeeds) {
            if(workerGround.Contains(seed) && !reached.ContainsKey(seed)) {
                reached.Add(seed,0);
                queue.Enqueue(seed);
            }
        }
        while(queue.Count>0) {
            int current=queue.Dequeue();
            int steps=reached[current];
            int px=current/GameWorld.NativeWidth, py=current%GameWorld.NativeWidth;
            var tile=read(px,py);
            foreach(var step in OrchardSteps) {
                int nx=px+step[0], ny=py+step[1];
                if(!GameWorld.ContainsCoordinate(nx,ny))continue;
                int next=EstateCell(nx,ny);
                if(!workerGround.Contains(next) || reached.ContainsKey(next))continue;
                E.LogicDebugInfo neighbor;
                if(!ReciprocalStep(tile,nx,ny,step,read,out neighbor))continue;
                reached.Add(next,steps+1);
                queue.Enqueue(next);
            }
        }
        return reached;
    }

    private static int MinPreGranaryExitDistance(int siteX,int siteY,Dictionary<int,int> preGranaryDist)
    {
        int ox=siteX-OrchardOriginOffset, oy=siteY-OrchardOriginOffset, best=int.MaxValue;
        for(int px=ox-1;px<=ox+OrchardWidth;px++)for(int py=oy-1;py<=oy+OrchardWidth;py++) {
            bool outX=px<ox || px>=ox+OrchardWidth, outY=py<oy || py>=oy+OrchardWidth;
            int d;
            if(outX!=outY && GameWorld.ContainsCoordinate(px,py) &&
                preGranaryDist.TryGetValue(EstateCell(px,py),out d) && d<best)best=d;
        }
        return best;
    }

    private static bool BoxRingLocallyConnected(int minX,int maxX,int minY,int maxY,HashSet<int> workerGround,
        Func<int,int,E.LogicDebugInfo> read)
    {
        var ring=new HashSet<int>();
        var perimeter=new List<int>(12);
        for(int px=minX-1;px<=maxX+1;px++)for(int py=minY-1;py<=maxY+1;py++) {
            bool outX=px<minX || px>maxX, outY=py<minY || py>maxY;
            if(!outX && !outY || !GameWorld.ContainsCoordinate(px,py))continue;
            int cell=EstateCell(px,py);
            if(!workerGround.Contains(cell))continue;
            ring.Add(cell);
            if(outX!=outY)perimeter.Add(cell);
        }
        if(perimeter.Count==0)return false;
        var seen=new HashSet<int>();
        var queue=new Queue<int>();
        seen.Add(perimeter[0]);
        queue.Enqueue(perimeter[0]);
        while(queue.Count>0) {
            int current=queue.Dequeue();
            int px=current/GameWorld.NativeWidth, py=current%GameWorld.NativeWidth;
            var tile=read(px,py);
            foreach(var step in OrchardSteps) {
                int nx=px+step[0], ny=py+step[1];
                if(!GameWorld.ContainsCoordinate(nx,ny))continue;
                int next=EstateCell(nx,ny);
                if(!ring.Contains(next) || seen.Contains(next))continue;
                E.LogicDebugInfo neighbor;
                if(!ReciprocalStep(tile,nx,ny,step,read,out neighbor))continue;
                seen.Add(next);
                queue.Enqueue(next);
            }
        }
        for(int i=0;i<perimeter.Count;i++)if(!seen.Contains(perimeter[i]))return false;
        return true;
    }

    private static bool OrchardBlockedRingsConnected(int ox,int oy,HashSet<int> workerGround,
        Func<int,int,E.LogicDebugInfo> read)
    {
        // The 3x3 shed [0..2, 0..2] and the 8 planted apple trees at {1,5,9}x{1,5,9}\{(1,1)} have
        // pairwise disjoint 1-rings, so verifying each intersecting box's 1-ring guarantees that
        // workerGround \ B remains connected without a full keep-ingress re-flood.
        if(OrchardShedIntersects(ox+OrchardOriginOffset,oy+OrchardOriginOffset,workerGround) &&
            !BoxRingLocallyConnected(ox,ox+OrchardWidth-1,oy,oy+OrchardWidth-1,workerGround,read))
            return false;
        foreach(var offset in OrchardAppleTreeOffsets) {
            int tx=ox+offset[0], ty=oy+offset[1];
            if(GameWorld.ContainsCoordinate(tx,ty) && workerGround.Contains(EstateCell(tx,ty)) &&
                !BoxRingLocallyConnected(tx,tx,ty,ty,workerGround,read))
                return false;
        }
        return true;
    }

    private static bool GranaryToOrchardDistance(HashSet<int> granarySeeds,HashSet<int> allowedGround,
        int siteX,int siteY,bool excludeBlocked,Func<int,int,E.LogicDebugInfo> read,out int distance)
    {
        distance=0;
        int ox=siteX-OrchardOriginOffset, oy=siteY-OrchardOriginOffset;
        var postExits=new HashSet<int>();
        for(int px=ox-1;px<=ox+OrchardWidth;px++)for(int py=oy-1;py<=oy+OrchardWidth;py++) {
            bool outX=px<ox || px>=ox+OrchardWidth, outY=py<oy || py>=oy+OrchardWidth;
            if(outX!=outY && GameWorld.ContainsCoordinate(px,py)) {
                int cell=EstateCell(px,py);
                if(allowedGround.Contains(cell) && (!excludeBlocked || !OrchardPlacementBlocks(siteX,siteY,px,py)))
                    postExits.Add(cell);
            }
        }
        if(postExits.Count==0)return false;
        var dist=new Dictionary<int,int>();
        var queue=new Queue<int>();
        foreach(int seed in granarySeeds) {
            int sx=seed/GameWorld.NativeWidth, sy=seed%GameWorld.NativeWidth;
            if(allowedGround.Contains(seed) && (!excludeBlocked || !OrchardPlacementBlocks(siteX,siteY,sx,sy)) &&
                !dist.ContainsKey(seed)) {
                dist.Add(seed,0);
                queue.Enqueue(seed);
            }
        }
        if(queue.Count==0)return false;
        while(queue.Count>0) {
            int current=queue.Dequeue();
            int steps=dist[current];
            if(postExits.Contains(current)) { distance=steps; return true; }
            int px=current/GameWorld.NativeWidth, py=current%GameWorld.NativeWidth;
            var tile=read(px,py);
            foreach(var step in OrchardSteps) {
                int nx=px+step[0], ny=py+step[1];
                if(!GameWorld.ContainsCoordinate(nx,ny))continue;
                if(excludeBlocked && OrchardPlacementBlocks(siteX,siteY,nx,ny))continue;
                int next=EstateCell(nx,ny);
                if(!allowedGround.Contains(next) || dist.ContainsKey(next))continue;
                E.LogicDebugInfo neighbor;
                if(!ReciprocalStep(tile,nx,ny,step,read,out neighbor))continue;
                dist.Add(next,steps+1);
                queue.Enqueue(next);
            }
        }
        return false;
    }

    private static bool TryPostPlacementOrchardDistance(HashSet<int> keepSeeds,HashSet<int> granarySeeds,
        HashSet<int> workerGround,Dictionary<int,int> preGranaryDist,Func<int,int,E.LogicDebugInfo> read,
        int siteX,int siteY,out int distance)
    {
        distance=0;
        int ox=siteX-OrchardOriginOffset, oy=siteY-OrchardOriginOffset;
        if(!OrchardPlacementIntersects(siteX,siteY,workerGround)) {
            int preBest=MinPreGranaryExitDistance(siteX,siteY,preGranaryDist);
            if(preBest==int.MaxValue)return false;
            distance=preBest;
            return true;
        }
        bool touchesSeeds=OrchardPlacementIntersects(siteX,siteY,keepSeeds) ||
            OrchardPlacementIntersects(siteX,siteY,granarySeeds);
        if(!touchesSeeds && OrchardBlockedRingsConnected(ox,oy,workerGround,read)) {
            int preBest=MinPreGranaryExitDistance(siteX,siteY,preGranaryDist);
            if(preBest==int.MaxValue)return false;
            bool appleCloser=false;
            foreach(var offset in OrchardAppleTreeOffsets) {
                int tx=ox+offset[0], ty=oy+offset[1], td;
                if(GameWorld.ContainsCoordinate(tx,ty) &&
                    preGranaryDist.TryGetValue(EstateCell(tx,ty),out td) && td<preBest) {
                    appleCloser=true;
                    break;
                }
            }
            if(!appleCloser) { distance=preBest; return true; }
            return GranaryToOrchardDistance(granarySeeds,workerGround,siteX,siteY,true,read,out distance);
        }
        // Exact post-placement reachability with the 3x3 shed and 8 planted apple trees blocked:
        // keep ingress must still reach a valid granary approach and an orchard exit in G \ B.
        var postGround=new HashSet<int>();
        var queue=new Queue<int>();
        foreach(int seed in keepSeeds) {
            int sx=seed/GameWorld.NativeWidth, sy=seed%GameWorld.NativeWidth;
            if(!OrchardPlacementBlocks(siteX,siteY,sx,sy) && postGround.Add(seed))queue.Enqueue(seed);
        }
        if(queue.Count==0)return false;
        while(queue.Count>0) {
            int current=queue.Dequeue();
            int px=current/GameWorld.NativeWidth, py=current%GameWorld.NativeWidth;
            var tile=read(px,py);
            foreach(var step in OrchardSteps) {
                int nx=px+step[0], ny=py+step[1];
                if(!GameWorld.ContainsCoordinate(nx,ny) || OrchardPlacementBlocks(siteX,siteY,nx,ny))continue;
                int next=EstateCell(nx,ny);
                if(!workerGround.Contains(next) || postGround.Contains(next))continue;
                E.LogicDebugInfo neighbor;
                if(!ReciprocalStep(tile,nx,ny,step,read,out neighbor))continue;
                postGround.Add(next);
                queue.Enqueue(next);
            }
        }
        return GranaryToOrchardDistance(granarySeeds,postGround,siteX,siteY,false,read,out distance);
    }

    private static int SelectPostPlacementOrchard(List<OrchardCandidate> candidates,HashSet<int> keepSeeds,
        HashSet<int> granarySeeds,HashSet<int> workerGround,Dictionary<int,int> preGranaryDist,
        Func<int,int,E.LogicDebugInfo> read,Func<int,int,bool> eligible,out int distance)
    {
        distance=0;
        if(candidates.Count==0)return -1;
        // Keep untried cursors strictly ahead of timed-out cursors, and among timed-out cursors
        // rotate by oldest timeout first. Within each tier, pre-placement distance lower-bounds
        // post-placement distance so search can stop once preDist exceeds the best verified route.
        candidates.Sort((a,b)=>{
            int aTried=a.Timeout<0 ? 0 : 1, bTried=b.Timeout<0 ? 0 : 1;
            if(aTried!=bTried)return aTried.CompareTo(bTried);
            if(a.Timeout!=b.Timeout)return a.Timeout.CompareTo(b.Timeout);
            if(a.PreDistance!=b.PreDistance)return a.PreDistance.CompareTo(b.PreDistance);
            if(a.Oasis!=b.Oasis)return b.Oasis.CompareTo(a.Oasis);
            return a.Cell.CompareTo(b.Cell);
        });
        int bestSite=-1, bestTimeout=int.MaxValue, bestDistance=int.MaxValue, bestOasis=-1;
        for(int i=0;i<candidates.Count;i++) {
            var c=candidates[i];
            if(bestSite>=0) {
                if(bestTimeout<0 && c.Timeout>=0)break;
                if(c.Timeout>bestTimeout)break;
                if(c.Timeout==bestTimeout && c.PreDistance>bestDistance)break;
            }
            int cx=c.Cell/GameWorld.NativeWidth, cy=c.Cell%GameWorld.NativeWidth, postDist;
            if(eligible!=null && !eligible(cx,cy))continue;
            if(!TryPostPlacementOrchardDistance(keepSeeds,granarySeeds,workerGround,preGranaryDist,read,cx,cy,out postDist))
                continue;
            if(bestSite<0 || postDist<bestDistance ||
                postDist==bestDistance && (c.Oasis>bestOasis || c.Oasis==bestOasis && c.Cell<bestSite)) {
                bestSite=c.Cell;
                bestTimeout=c.Timeout;
                bestDistance=postDist;
                bestOasis=c.Oasis;
            }
        }
        if(bestSite<0)return -1;
        distance=bestDistance;
        return bestSite;
    }

    private bool TryTimberImport(int tick, E.PlayStateReturnData* hud)
    {
        if (frontierName==null || hud->game_time<2400 || Count(counts,Woodcutter)>0 || estateTimberTrees==null ||
            estateTimberTrees.Count>0 || Count(counts,Market)==0 || Count(counts,Granary)==0 ||
            hud->total_food<Math.Max(25,hud->population) || FrontierTimberServed(hud)) return false;

        var good=Enums.Goods.STORED_WOOD_PLANKS;
        int stock=hud->resources[(int)good], pads=Count(counts,Stockpile);
        int price=hud->trade_buy_costs[(int)good], amount=hud->trade_buy_amounts[(int)good];
        int availableGold = frontierName == "The Copper Rider" ? hud->gold - PendingGoldDebits(hud->game_time) : hud->gold;
        if (!timberImport.MayRequest(hud->game_time,lastWoodBuy,stock,pads,availableGold,
            price,amount,FrontierWoodReserve)) return false;
        if (!CopperCanSpend(hud, price, WorkforceBudget.OperatingCashReserve)) return false;

        timberImport.Requested(hud->game_time,stock,pads);
        playerOrders.Buy(good);
        Log(tick,"Estate seat "+seat+" requested paid timber at native "+hud->game_time+
            ", quoted "+amount+" for "+price+" gold, stock "+stock+", stockpile pads "+pads+".");
        return true;
    }

    private void ObserveProvisionPurchase(int good, int clock)
    {
        if (good == GoodWood) {
            previousWoodBuy = lastWoodBuy;
            lastWoodBuy = clock;
        } else if (Food(good)) {
            previousFoodBuy = lastFoodBuy;
            lastFoodBuy = clock;
        }
    }

    private static bool LocalTimberServed(bool timberStaffed,bool delivered,bool stalled,int wood)
    {
        return timberStaffed && delivered && (!stalled || wood >= CopperTimberFloor);
    }

    private static bool LocalFoodServed(bool foodStaffed,bool delivered,bool stalled,int totalFood,int population)
    {
        return foodStaffed && delivered && (!stalled || totalFood >= Math.Max(25,population));
    }

    private static bool CopperReliesOnPaidSupply(string lord,bool timberStaffed,bool timberDelivered,bool timberStalled,
        bool foodStaffed,bool foodDelivered,bool foodStalled)
    {
        if (lord != "The Copper Rider") return false;
        // Keep the paid-supply operating cash reserve active whenever local food or timber
        // is not actively flowing (unstaffed, zero deliveries, or stalled in a haul gap),
        // even if temporary stock replenishment lifts stock to or above population.
        bool freshLocalFood = foodStaffed && foodDelivered && !foodStalled;
        bool freshLocalTimber = timberStaffed && timberDelivered && !timberStalled;
        return !freshLocalFood || !freshLocalTimber;
    }

    private bool CopperPaidSupplyActive(E.PlayStateReturnData* hud)
    {
        if (frontierName != "The Copper Rider") return false;
        return CopperReliesOnPaidSupply(frontierName,
            workforce.TimberStaffed,timberOutput.Delivered,timberOutput.Stalled(hud->game_time),
            workforce.FoodStaffed,foodOutput.Delivered,foodOutput.Stalled(hud->game_time));
    }

    private bool FrontierTimberServed(E.PlayStateReturnData* hud)
    {
        return TimberSupplyServed(workforce.TimberStaffed,timberOutput.Delivered,timberOutput.Stalled(hud->game_time),
            Count(counts,Market)>0,hud->game_time,previousWoodBuy,lastWoodBuy,hud->gold,hud->resources[GoodWood]);
    }

    private static bool TimberSupplyServed(bool timberStaffed,bool delivered,bool stalled,bool hasMarket,
        int clock,int previousBuy,int lastBuy,int gold,int wood)
    {
        if (timberStaffed)
            return LocalTimberServed(true,delivered,stalled,wood);
        return hasMarket && WorkforceBudget.PaidSupply(clock,previousBuy,lastBuy,gold,wood,16);
    }

    private bool FrontierFoodServed(E.PlayStateReturnData* hud)
    {
        return FoodSupplyServed(frontierName,workforce.FoodStaffed,foodOutput.Delivered,foodOutput.Stalled(hud->game_time),
            Count(counts,Market)>0 && Count(counts,Granary)>0,hud->game_time,previousFoodBuy,lastFoodBuy,
            hud->gold,hud->total_food,hud->population);
    }

    private static bool FoodSupplyServed(string lord,bool foodStaffed,bool delivered,bool stalled,
        bool hasMarketAndGranary,int clock,int previousBuy,int lastBuy,int gold,int totalFood,int population)
    {
        int desired=Math.Max(25,population);
        if(foodStaffed) {
            if(LocalFoodServed(true,delivered,stalled,totalFood,population))return true;
            if(lord!="The Copper Rider")return false;
        }
        return hasMarketAndGranary &&
            WorkforceBudget.PaidSupply(clock,previousBuy,lastBuy,gold,totalFood,desired);
    }

    private bool FrontierCoreReady(E.PlayStateReturnData* hud)
    {
        return workforce.CoreReady(FrontierTimberServed(hud),FrontierFoodServed(hud));
    }

    private static bool IsOpeningInfrastructureDuringTimberStartup(int type, int existingCount, int quarries)
    {
        switch (type) {
            case Stockpile: return existingCount < 8;
            case Quarry: return existingCount < 2;
            case OxTether: return existingCount < Math.Max(3, quarries * 2);
            case EngineersGuild: return existingCount == 0;
            case Orchard: return existingCount < 4;
            case StoneBarracks:
            case MercenaryPost:
            case Armoury:
            case IronMine:
                return existingCount == 0;
            default:
                return false;
        }
    }

    private static bool BuildLoopWoodAffordable(bool isFrontier, int type, int woodCost, int wood)
    {
        if (type == Granary || isFrontier && type == Stockpile) return true;
        int floor = isFrontier && type == Woodcutter ? Math.Max(3, woodCost) : 5;
        return wood >= floor;
    }

    private static bool OpeningTimberStartupBuildAllowed(int type, int existingCount, int stockpiles, int quarries,
        int woodCost, int workplaceSlots, bool localTimberFlowing, bool foodServed,
        int wood, int totalFood, int idlePeasants)
    {
        if (localTimberFlowing || stockpiles <= 0) return false;
        if (type == Woodcutter) {
            // Never let an undelivered or asleep Woodcutter #1 block Woodcutter #2/#3 recovery while
            // on-hand wood can pay for another hut and an idle peasant is available.
            return existingCount < 3 && wood >= Math.Max(3, woodCost) && idlePeasants >= 1;
        }
        if (!IsOpeningInfrastructureDuringTimberStartup(type, existingCount, quarries)) return false;
        // Align Quarry #1 with the 20-wood opening priority threshold; retain the +5 margin for other builds.
        int minWood = type == Quarry && existingCount == 0
            ? Math.Max(20, woodCost)
            : Math.Max(20, woodCost + 5);
        if (wood < minWood) return false;
        bool foodSafe = foodServed || totalFood >= 20 || type == Orchard;
        if (!foodSafe) return false;
        int minPeasants = Math.Max(type == Stockpile ? 0 : WorkforceBudget.BaseReserve, workplaceSlots);
        return idlePeasants >= minPeasants;
    }

    private bool EstateBuildReady(Plan plan, E.PlayStateReturnData* hud)
    {
        if (frontierName == null) return true;
        EstateRetry retry;
        if (settlementRequests.ContainsKey(plan.Type) ||
            estateRetries.TryGetValue(plan.Type,out retry) && !retry.Ready(hud->game_time)) return false;
        if (plan.Type == Hovel || plan.Type == Granary || plan.Type == Market) return true;
        if (plan.Type == Woodcutter && Count(counts,Stockpile)==0) return false;
        if (workforce.FirstFoodOrTimber(plan.Type) && Count(counts,plan.Type)==0)
            return plan.Type == Woodcutter ? Count(counts,Stockpile)>0 : Count(counts,Granary)>0;
        if (closeWorkforceThreat >= 7 && (plan.Type == MercenaryPost || plan.Type == StoneBarracks || plan.Type == BedouinStockade) &&
            Count(counts,plan.Type) == 0) return true;
        if (plan.Type == Stockpile && Count(counts,Stockpile)==0) return true;
        if (FrontierCoreReady(hud)) return true;
        bool localTimberFlowing = workforce.TimberStaffed && timberOutput.Delivered;
        return OpeningTimberStartupBuildAllowed(plan.Type, Count(counts,plan.Type), Count(counts,Stockpile),
            Count(counts,Quarry), MapperWoodCost(plan.Building.Mapper), WorkplaceSlots(plan.Type),
            localTimberFlowing, FrontierFoodServed(hud), hud->resources[GoodWood],
            hud->total_food, hud->peasants_available_for_troops);
    }

    private void EstateBuildMiss(Plan plan, int tick, E.PlayStateReturnData* hud, string why)
    {
        EstateBuildMiss(plan.Type,plan.Name,tick,hud,why);
    }

    private void EstateBuildMiss(int type, string name, int tick, E.PlayStateReturnData* hud, string why)
    {
        EstateRetry retry;
        if (!estateRetries.TryGetValue(type,out retry)) {
            retry = new EstateRetry();
            estateRetries[type] = retry;
        }
        retry.Fail(hud->game_time);
        Log(tick,"Estate seat "+seat+" deferred "+name+" at native "+hud->game_time+
            ", "+why+", next native review "+retry.Next+".");
    }

    private static bool WithinKeepEstate(Building keep,IList<Building> buildings,int x,int y)
    {
        int distance=SupportDistance(keep.X,keep.Y,x,y);
        return !buildings.Any(b=>b.Owner!=keep.Owner && IsKeep(b.Type) &&
            SupportDistance(b.X,b.Y,x,y)<distance);
    }

    private bool EstatePlacement(Plan plan, List<Building> own, List<Building> buildings,
        int x, int y, E.LogicDebugInfo ground, out string why)
    {
        why = "outside the keep's estate";
        int distance = SupportDistance(home.X,home.Y,x,y);
        if (!WithinKeepEstate(home,buildings,x,y)) return false;

        why = "no matching local resource";
        if ((plan.Type == Orchard || plan.Type == DairyFarm || plan.Type == WheatFarm) && ground.town_oasis<=0) return false;
        if (plan.Type==IronMine && ground.town_iron<=0 || plan.Type==Quarry && ground.town_stone_value<=0) return false;
        if (plan.Type==Woodcutter && !EstateTimberNearby(x,y)) return false;

        if (plan.Type == Stockpile && own.Any(b => b.Type == Stockpile)) {
            why = "no walkable perimeter access beside stockpile expansion";
            if (TeamEnclosure.Wall(ground) || (ground.logic_layer & MoatFlag) != 0 ||
                !CastleServicePolicy.HasStockpilePerimeterAccess(x, y, layerTerrain)) return false;
            why = "keep distance " + distance + ", adjacent stockpile expansion with walkable perimeter";
            return true;
        }
        int serviceType = WorkforceBudget.Food(plan.Type) ? Granary :
            plan.Type==Woodcutter || plan.Type==OxTether || plan.Type==IronMine || plan.Type==Quarry ? Stockpile : 0;
        var store = own.Where(b=>b.Type==serviceType).OrderBy(b=>SupportDistance(x,y,b.X,b.Y)).FirstOrDefault();
        Building destination = store ?? home;
        why = "no dry approach toward the "+(store==null ? "keep" : serviceType==Granary ? "granary" : "stockpile");
        if (TeamEnclosure.Wall(ground) || (ground.logic_layer&MoatFlag)!=0 ||
            !EstateApproach(x,y,destination.X,destination.Y)) return false;

        why = "keep distance "+distance+", "+(store==null ? "keep approach" :
            (serviceType==Granary ? "granary" : "stockpile")+" "+store.Id+" at distance "+
            SupportDistance(x,y,store.X,store.Y))+
            (plan.Type==Woodcutter ? ", standing timber nearby" : plan.Type==Hunter ? ", local deer "+localDeer :
             plan.Type==IronMine || plan.Type==Quarry ? ", mineral deposit" :
             plan.Type==Orchard || plan.Type==DairyFarm || plan.Type==WheatFarm ? ", fertile ground" : "");
        return true;
    }

    private bool EstateTimberSite(Plan plan, int tick, int attempt, ref int x, ref int y)
    {
        if (estateTimberTrees==null || tick>=nextEstateTimberSurvey) {
            nextEstateTimberSurvey=tick+1200;
            int radius=Math.Min(70,plan.Radius+10);
            estateTimberTrees=new List<int>();
            for(int dx=-radius;dx<=radius;dx+=2)for(int dy=-radius+(dx/2&1);dy<=radius;dy+=2) {
                int tx=home.X+dx,ty=home.Y+dy;
                if(GameWorld.ContainsCoordinate(tx,ty) && EstateTree(Terrain(tx,ty)))
                    estateTimberTrees.Add(tx*GameWorld.NativeWidth+ty);
            }
            estateTimberTrees=estateTimberTrees.OrderBy(cell=>SupportDistance(home.X,home.Y,
                cell/GameWorld.NativeWidth,cell%GameWorld.NativeWidth)).ToList();
        }
        if(estateTimberTrees.Count==0)return false;
        int tree=estateTimberTrees[placement.Next(Math.Min(estateTimberTrees.Count,12+attempt*2))];
        int treeX=tree/GameWorld.NativeWidth,treeY=tree%GameWorld.NativeWidth;
        x=treeX+Math.Sign(home.X-treeX)*7+placement.Next(-4,5);
        y=treeY+Math.Sign(home.Y-treeY)*7+placement.Next(-4,5);
        return true;
    }

    private static bool EstateTree(E.LogicDebugInfo tile)
    {
        return (tile.logic_layer&0x1000)!=0 && tile.organism_layer>0;
    }

    private bool EstateTimberNearby(int x, int y)
    {
        // Native resource brush fixtures identify tree tiles with this flag and a live organism index.
        for (int dx=-20;dx<=20;dx++) for (int dy=-20;dy<=20;dy++) {
            var tile=Terrain(x+dx,y+dy);
            if (EstateTree(tile)) return true;
        }
        return false;
    }

    private bool EstateApproach(int x, int y, int destinationX, int destinationY)
    {
        int dx = Math.Sign(destinationX-x), dy = Math.Sign(destinationY-y);
        if (dx==0 && dy==0) return false;
        if (dx!=0 && EstateApproachLane(x,y,dx,0)) return true;
        if (dy!=0 && EstateApproachLane(x,y,0,dy)) return true;
        return dx!=0 && dy!=0 && EstateApproachLane(x,y,dx,dy);
    }

    private bool EstateApproachLane(int x, int y, int dx, int dy)
    {
        // Check an exit past the footprint toward the estate. Live worker arrivals
        // and delivery readbacks verify whether it joins a longer native route.
        for (int n=4;n<=6;n++) {
            int px = x+dx*n, py = y+dy*n;
            if (!GameWorld.ContainsCoordinate(px, py)) return false;
            var tile=layerTerrain(px,py);
            if (tile.path_connection_layer<=0 || tile.structure_layer!=0 || TeamEnclosure.Wall(tile) ||
                (tile.logic_layer&MoatFlag)!=0) return false;
        }
        return true;
    }

    private int stockpilePlacementClock;

    private bool StockpileExpansionSiteEligible(List<Building> buildings, int px, int py, Func<int,int,E.LogicDebugInfo> terrain = null)
    {
        var read = terrain ?? layerTerrain;
        if (read == null || !GameWorld.ContainsCoordinate(px, py)) return false;
        if (frontierName != null && home != null && !WithinKeepEstate(home, buildings, px, py)) return false;
        var ground = read(px, py);
        if (ground.structure_layer != 0 || TeamEnclosure.Wall(ground) || (ground.logic_layer & MoatFlag) != 0) return false;
        return !FrontierMineralReserved(Stockpile, px, py);
    }

    private List<CastleServicePolicy.StockpilePad> RankedStockpileExpansionSites(List<Building> own, List<Building> buildings, int clock)
    {
        stockpilePlacementClock = clock;
        var piles = own.Where(z => z.Type == Stockpile).ToList();
        if (piles.Count == 0) return new List<CastleServicePolicy.StockpilePad>();
        Func<int,int,bool> wallReserved = (px,py) => Reserved(px,py) || reservedOuter != null && reservedOuter.Reserved(px,py) ||
            FrontierMineralReserved(Stockpile, px, py);
        Func<int,int,bool> eligible = (px,py) => StockpileExpansionSiteEligible(buildings, px, py);
        var region = frontierName != null ? InnerLayer : null;
        var candidates = region != null
            ? CastleServicePolicy.StockpileExpansionCandidates(piles, layerTerrain, wallReserved,
                (px,py) => region.ContainsInterior(px,py,3) && eligible(px,py))
            : CastleServicePolicy.StockpileExpansionCandidates(piles, layerTerrain, wallReserved, eligible);
        if (candidates.Count == 0 && region != null)
            candidates = CastleServicePolicy.StockpileExpansionCandidates(piles, layerTerrain, wallReserved, eligible);
        if (candidates.Count == 0) return candidates;
        // Prefer candidates clear of unbuilt required core pads and not cooling down after an unconfirmed click,
        // falling back cleanly across all eligible unobstructed adjacent faces before retrying an older cursor.
        return candidates.Select((c, idx) => {
            int until;
            bool cooling = stockpileSiteRetryAfter.TryGetValue(EstateCell(c.X, c.Y), out until) && clock < until;
            bool overlapsUnbuilt = region != null && UnbuiltCorePadOverlaps(region, buildings, c.X, c.Y);
            int tier = (cooling ? 2 : 0) + (overlapsUnbuilt ? 1 : 0);
            int cooldownKey = cooling ? until : 0;
            return Tuple.Create(c, tier, cooldownKey, idx);
        }).OrderBy(t => t.Item2).ThenBy(t => t.Item3).ThenBy(t => t.Item4).Select(t => t.Item1).ToList();
    }

    private bool SelectStockpileExpansionSite(List<Building> own, List<Building> buildings, int clock, out int x, out int y)
    {
        x = y = 0;
        var ranked = RankedStockpileExpansionSites(own, buildings, clock);
        if (ranked.Count == 0) return false;
        x = ranked[0].X;
        y = ranked[0].Y;
        return true;
    }

    private void LogEstateOrder(int tick, E.PlayStateReturnData* hud, string purpose, int mapper,
        int x, int y, string why)
    {
        if (frontierName==null) return;
        Log(tick,"Estate seat "+seat+", keep owner "+home.Owner+", native "+hud->game_time+
            ", "+purpose+" mapper "+mapper+" at "+x+","+y+", "+why+".");
    }
}
