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
    private const int OrchardGrassMask = 0x91, OrchardOasisMask = 0x90;
    private const int InnFootprintRadius = 2, InnLogicAllowed = 0xA000;
    private readonly Dictionary<int,int> orchardTimeouts = new Dictionary<int,int>();
    private readonly Dictionary<int,int> innTimeouts = new Dictionary<int,int>();
    private static readonly int[][] OrchardSteps = {
        new[]{0,-1,1,16}, new[]{1,0,4,64}, new[]{0,1,16,1}, new[]{-1,0,64,4}
    };

    private bool CopperOrchardPlacement(int type) { return frontierName == "The Copper Rider" && type == 32; }
    private bool CopperInnPlacement(int type) { return frontierName == "The Copper Rider" && type == 22; }

    private static int OrchardCell(int x,int y) { return x * GameWorld.NativeWidth + y; }

    private static int OrchardLastTimeout(Dictionary<int,int> timeouts,int cell)
    {
        int when;
        return timeouts.TryGetValue(cell,out when) ? when : -1;
    }

    private static void AddOrchardExit(Dictionary<int,int> exits,int exit,int cell,
        Dictionary<int,int> timeouts,Func<int,int,E.LogicDebugInfo> read)
    {
        int previous;
        if(exits.TryGetValue(exit,out previous)) {
            int currentTimeout=OrchardLastTimeout(timeouts,cell), previousTimeout=OrchardLastTimeout(timeouts,previous);
            if(currentTimeout>previousTimeout || currentTimeout==previousTimeout &&
                read(cell/GameWorld.NativeWidth,cell%GameWorld.NativeWidth).town_oasis<=
                read(previous/GameWorld.NativeWidth,previous%GameWorld.NativeWidth).town_oasis)return;
        }
        exits[exit]=cell;
    }

    private bool FindCopperOrchardSite(Plan plan,List<Building> own,List<Building> world,
        out int x,out int y,out string reason)
    {
        x=y=0;
        reason=null;
        var granaries=own.Where(b=>b.Type==19).ToList();
        if(granaries.Count==0)return false;
        Func<int,int,bool> reserved=(px,py)=>Reserved(px,py) || reservedOuter!=null && reservedOuter.Reserved(px,py);
        var tiles=new Dictionary<int,E.LogicDebugInfo>();
        Func<int,int,E.LogicDebugInfo> read=(px,py)=>{
            int cell=OrchardCell(px,py);
            E.LogicDebugInfo tile;
            if(!tiles.TryGetValue(cell,out tile))tiles[cell]=tile=Terrain(px,py);
            return tile;
        };
        var exits=new Dictionary<int,int>();
        for(int px=Math.Max(0,home.X-plan.Radius);px<=Math.Min(GameWorld.NativeWidth-1,home.X+plan.Radius);px++) {
            for(int py=Math.Max(0,home.Y-plan.Radius);py<=Math.Min(GameWorld.NativeWidth-1,home.Y+plan.Radius);py++) {
                int cell=OrchardCell(px,py), lx=px, ly=py;
                var tile=read(px,py);
                if(!OrchardPlotTile(tile) ||
                    !OrchardFootprintClear(px,py,read,reserved) || !LayerPlacement(plan,world,ref lx,ref ly))continue;
                int ox=px-OrchardOriginOffset, oy=py-OrchardOriginOffset;
                string estateReason;
                if(FrontierMineralReserved(plan.Type,px,py) || FrontierMineralReserved(plan.Type,ox+1,oy+1) ||
                    !LayerPlacement(plan,world,ref ox,ref oy) || !EstatePlacement(plan,own,world,px,py,tile,out estateReason))continue;
                foreach(int exit in OrchardExits(px,py,read))AddOrchardExit(exits,exit,cell,orchardTimeouts,read);
            }
        }
        int distance;
        // Search the native ground links once, from the granary. The verified
        // Crater Lake delivery crosses a ridge via a detour outside the build estate.
        int site=FindLinkedOrchard(home.X,home.Y,plan.Radius+90,granaries,exits,orchardTimeouts,read,out distance);
        if(site<0)return false;
        x=site/GameWorld.NativeWidth;
        y=site%GameWorld.NativeWidth;
        reason="fertile clear orchard footprint with a linked granary approach of "+distance+" ground steps";
        if(orchardTimeouts.ContainsKey(site))reason+=", oldest timeout among eligible cursors";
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

    private static bool OrchardPlotTile(E.LogicDebugInfo tile)
    {
        int ground = tile.logic2_layer & 0xFF;
        return OrchardLevelGround(tile) && tile.town_oasis > 0 && tile.occupancy_layer == 0 &&
            (tile.logic_layer & OrchardLogicOpen) != 0 && (tile.logic_layer & ~OrchardLogicAllowed) == 0 &&
            ground != 0 && (ground & ~OrchardGrassMask) == 0;
    }

    private static bool OrchardFootprintClear(int x,int y,Func<int,int,E.LogicDebugInfo> read,Func<int,int,bool> reserved)
    {
        // Mapper 72 validates the full 10x10 plot anchored five tiles northwest of the cursor
        // (the 3x3 shed plus its eight orchard trees) without mutating native preview layers.
        // Native placement clears trees/shrubs (0x1000/0x2000), rejects existing farm plots (0x0004),
        // water/obstacles and height changes, requires every cell to be grass or oasis
        // (logic2 in {0x01,0x10,0x80}) and at least 50 cells of fertile oasis (0x10/0x80).
        int ox = x - OrchardOriginOffset, oy = y - OrchardOriginOffset;
        int baseHeight = -1, oasis = 0, remaining = OrchardPlotWidth * OrchardPlotWidth;
        for(int px=ox;px<ox+OrchardPlotWidth;px++)for(int py=oy;py<oy+OrchardPlotWidth;py++) {
            remaining--;
            if(!GameWorld.ContainsCoordinate(px,py) || reserved(px,py))return false;
            var tile=read(px,py);
            if(!OrchardPlotTile(tile))return false;
            if(baseHeight<0)baseHeight=tile.height_layer;
            else if(tile.height_layer!=baseHeight)return false;
            if((tile.logic2_layer & OrchardOasisMask)!=0)oasis++;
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
        Func<int,int,bool> reserved=(px,py)=>Reserved(px,py) || reservedOuter!=null && reservedOuter.Reserved(px,py);
        var tiles=new Dictionary<int,E.LogicDebugInfo>();
        Func<int,int,E.LogicDebugInfo> read=(px,py)=>{
            int cell=OrchardCell(px,py);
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
                int cell=OrchardCell(px,py);
                int timeout=OrchardLastTimeout(innTimeouts,cell);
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

    private static IEnumerable<int> OrchardExits(int x,int y,Func<int,int,E.LogicDebugInfo> read)
    {
        int ox=x-OrchardOriginOffset, oy=y-OrchardOriginOffset;
        for(int px=ox-1;px<=ox+OrchardWidth;px++)for(int py=oy-1;py<=oy+OrchardWidth;py++) {
            bool outsideX=px<ox || px>=ox+OrchardWidth, outsideY=py<oy || py>=oy+OrchardWidth;
            if(outsideX!=outsideY && GameWorld.ContainsCoordinate(px,py) && OrchardGround(read(px,py)))
                yield return OrchardCell(px,py);
        }
    }

    private static int FindLinkedOrchard(int x,int y,int radius,List<Building> granaries,Dictionary<int,int> exits,
        Dictionary<int,int> timeouts,Func<int,int,E.LogicDebugInfo> read,out int distance)
    {
        distance=0;
        if(exits.Count==0)return -1;
        var reached=new Dictionary<int,int>();
        var queue=new Queue<int>();
        Action<int,int,int> add=(px,py,steps)=>{
            if(!GameWorld.ContainsCoordinate(px,py) || SupportDistance(x,y,px,py)>radius)return;
            int cell=OrchardCell(px,py);
            if(reached.ContainsKey(cell) || !OrchardGround(read(px,py)))return;
            reached.Add(cell,steps);
            queue.Enqueue(cell);
        };
        foreach(var granary in granaries) {
            for(int px=Math.Max(0,granary.X-1);px<=Math.Min(GameWorld.NativeWidth-1,granary.X+8);px++) {
                for(int py=Math.Max(0,granary.Y-1);py<=Math.Min(GameWorld.NativeWidth-1,granary.Y+8);py++) {
                    if(read(px,py).structure_layer!=granary.Id)continue;
                    foreach(var step in OrchardSteps)add(px+step[0],py+step[1],0);
                }
            }
        }
        // Keep timeouts in this estate's finite search area. A timer shared with
        // the estate retry can make the nearest refused cursor win indefinitely.
        int fallback=-1, fallbackDistance=0, oldest=int.MaxValue;
        while(queue.Count>0) {
            int current=queue.Dequeue(), site;
            int steps=reached[current];
            if(exits.TryGetValue(current,out site)) {
                int last=OrchardLastTimeout(timeouts,site);
                if(last<0) { distance=steps; return site; }
                if(last<oldest) { fallback=site; fallbackDistance=steps; oldest=last; }
            }
            int px=current/GameWorld.NativeWidth, py=current%GameWorld.NativeWidth;
            var tile=read(px,py);
            foreach(var step in OrchardSteps) {
                int nx=px+step[0], ny=py+step[1];
                if((tile.path_linkage_layer&step[2])!=0 && GameWorld.ContainsCoordinate(nx,ny) &&
                    (read(nx,ny).path_linkage_layer&step[3])!=0)add(nx,ny,steps+1);
            }
        }
        distance=fallbackDistance;
        return fallback;
    }

    private bool TryTimberImport(int tick, E.PlayStateReturnData* hud)
    {
        if (frontierName==null || hud->game_time<2400 || Count(counts,3)>0 || estateTimberTrees==null ||
            estateTimberTrees.Count>0 || Count(counts,26)==0 || Count(counts,19)==0 ||
            hud->total_food<Math.Max(25,hud->population) || FrontierTimberServed(hud)) return false;

        var good=Enums.Goods.STORED_WOOD_PLANKS;
        int stock=hud->resources[(int)good], pads=Count(counts,10);
        int price=hud->trade_buy_costs[(int)good], amount=hud->trade_buy_amounts[(int)good];
        if (!timberImport.MayRequest(hud->game_time,lastWoodBuy,stock,pads,hud->gold,
            price,amount,FrontierWoodReserve)) return false;

        timberImport.Requested(hud->game_time,stock,pads);
        playerOrders.Buy(good);
        Log(tick,"Estate seat "+seat+" requested paid timber at native "+hud->game_time+
            ", quoted "+amount+" for "+price+" gold, stock "+stock+", stockpile pads "+pads+".");
        return true;
    }

    private void ObserveProvisionPurchase(int good, int clock)
    {
        if (good == (int)Enums.Goods.STORED_WOOD_PLANKS) {
            previousWoodBuy = lastWoodBuy;
            lastWoodBuy = clock;
        } else if (good >= 10 && good <= 13) {
            previousFoodBuy = lastFoodBuy;
            lastFoodBuy = clock;
        }
    }

    private bool FrontierTimberServed(E.PlayStateReturnData* hud)
    {
        if (workforce.TimberStaffed)
            return timberOutput.Delivered && (!timberOutput.Stalled(hud->game_time) || hud->resources[2] >= 40);
        return Count(counts,26)>0 && WorkforceBudget.PaidSupply(hud->game_time,previousWoodBuy,lastWoodBuy,
            hud->gold,hud->resources[2],16);
    }

    private bool FrontierFoodServed(E.PlayStateReturnData* hud)
    {
        if (workforce.FoodStaffed)
            return foodOutput.Delivered && (!foodOutput.Stalled(hud->game_time) || hud->total_food >= Math.Max(25,hud->population));
        return Count(counts,26)>0 && Count(counts,19)>0 &&
            WorkforceBudget.PaidSupply(hud->game_time,previousFoodBuy,lastFoodBuy,hud->gold,
                hud->total_food,Math.Max(25,hud->population));
    }

    private bool FrontierCoreReady(E.PlayStateReturnData* hud)
    {
        return workforce.CoreReady(FrontierTimberServed(hud),FrontierFoodServed(hud));
    }

    private bool EstateBuildReady(Plan plan, E.PlayStateReturnData* hud)
    {
        if (frontierName == null) return true;
        EstateRetry retry;
        if (settlementRequests.ContainsKey(plan.Type) ||
            estateRetries.TryGetValue(plan.Type,out retry) && !retry.Ready(hud->game_time)) return false;
        if (plan.Type == Hovel || plan.Type == 19 || plan.Type == 26) return true;
        if (plan.Type == 10) return Count(counts,10)==0 || FrontierCoreReady(hud);
        if (workforce.FirstFoodOrTimber(plan.Type))
            return Count(counts,plan.Type)==0 && (plan.Type == 3 ? Count(counts,10)>0 : Count(counts,19)>0);
        if (closeWorkforceThreat >= 7 && (plan.Type == 8 || plan.Type == 9 || plan.Type == 108) &&
            Count(counts,plan.Type) == 0) return true;
        return FrontierCoreReady(hud);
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

    private bool EstatePlacement(Plan plan, List<Building> own, List<Building> buildings,
        int x, int y, E.LogicDebugInfo ground, out string why)
    {
        why = "outside the keep's estate";
        int distance = SupportDistance(home.X,home.Y,x,y);
        if (buildings.Any(b=>b.Owner!=seat && b.Type>=40 && b.Type<=44 &&
            SupportDistance(b.X,b.Y,x,y)<distance)) return false;

        why = "no matching local resource";
        if ((plan.Type == 32 || plan.Type == 33 || plan.Type == 30) && ground.town_oasis<=0) return false;
        if (plan.Type==5 && ground.town_iron<=0 || plan.Type==20 && ground.town_stone_value<=0) return false;
        if (plan.Type==3 && !EstateTimberNearby(x,y)) return false;

        int serviceType = WorkforceBudget.Food(plan.Type) ? 19 :
            plan.Type==3 || plan.Type==4 || plan.Type==5 || plan.Type==20 ? 10 : 0;
        var store = own.Where(b=>b.Type==serviceType).OrderBy(b=>SupportDistance(x,y,b.X,b.Y)).FirstOrDefault();
        Building destination = store ?? home;
        why = "no dry approach toward the "+(store==null ? "keep" : serviceType==19 ? "granary" : "stockpile");
        if (TeamEnclosure.Wall(ground) || (ground.logic_layer&MoatFlag)!=0 ||
            !EstateApproach(x,y,destination.X,destination.Y)) return false;

        why = "keep distance "+distance+", "+(store==null ? "keep approach" :
            (serviceType==19 ? "granary" : "stockpile")+" "+store.Id+" at distance "+
            SupportDistance(x,y,store.X,store.Y))+
            (plan.Type==3 ? ", standing timber nearby" : plan.Type==7 ? ", local deer "+localDeer :
             plan.Type==5 || plan.Type==20 ? ", mineral deposit" :
             plan.Type==32 || plan.Type==33 || plan.Type==30 ? ", fertile ground" : "");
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
            var tile=Terrain(x+dx*n,y+dy*n);
            if (tile.path_connection_layer<=0 || tile.structure_layer!=0 || TeamEnclosure.Wall(tile) ||
                (tile.logic_layer&MoatFlag)!=0) return false;
        }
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
