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
