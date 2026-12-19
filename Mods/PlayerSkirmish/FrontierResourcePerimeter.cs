using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;

public sealed unsafe partial class Captain
{
    private Func<int,int,E.LogicDebugInfo> resourceTerrain=Terrain;
    private TeamEnclosure resourcePerimeter;
    private List<Site> resourceCurtain;
    private readonly HashSet<int> resourceRoads=new HashSet<int>();
    private int nextResourceSurvey,nextResourceBuild,resourceHomeStable,resourceLastProgress;
    private int resourceVerifiedCount;
    private bool resourceClosed;
    private string resourceSurveyStatus;

    private static bool FrontierResourceBuilding(Building b)
    {return b.Type==IronMine || b.Type==Quarry || b.Type==WheatFarm || b.Type==Orchard;}

    private bool FrontierResourceReserved(int x,int y)
    {return resourcePerimeter!=null && (resourcePerimeter.Reserved(x,y) || resourceRoads.Contains(x*800+y));}

    private int FrontierResourceStoneDemand
    {get {return resourceCurtain==null ? 0 : resourceCurtain.Where(s=>!s.Confirmed && s.Tries<5).Sum(s=>s.Mapper==WallMapper?1:s.Mapper==StairMapper?6:10);}}

    private int ResourceArmyCashReserve(E.PlayStateReturnData* hud)
    {
        int reserve=Math.Max(1500,StoneCashReserve(peaceActive,hud->population,hud->total_food,frontierThreat));
        if(peaceActive && peaceEndClock>hud->game_time && peaceEndClock-hud->game_time<=9000)
            reserve=Math.Max(reserve,1500+hud->population*8);
        return reserve;
    }

    private bool ResourceDistrictAffordable(TeamEnclosure plan,E.PlayStateReturnData* hud,List<Building> own,bool supplied)
    {
        if(hud->gold<2200 || hud->total_food<65 || hud->resources[GoodWood]<20 || hud->resources[GoodStone]<40)return false;
        if(supplied || hud->resources[GoodStone]>=100)return true;
        if(!own.Any(b=>b.Type==Market) || hud->trade_buy_costs[GoodStone]<=0)return false;
        var gates=plan.Sites.Where(s=>IsStoneGateMapper(s.Mapper)).ToList();
        int bill=35+plan.Sites.Sum(s=>s.Mapper==WallMapper ?
            !s.TowerAccess && gates.Any(g=>SupportDistance(s.X,s.Y,g.X,g.Y)<=3) ? 0 : 1 : s.Mapper==StairMapper?6:10);
        int purchases=(Math.Max(0,bill-hud->resources[GoodStone])+4)/5;
        return (long)hud->gold-ResourceArmyCashReserve(hud)>=(long)purchases*hud->trade_buy_costs[GoodStone];
    }

    private void ResourceSurveyResult(int tick,string status)
    {
        if(resourceSurveyStatus==status)return;
        resourceSurveyStatus=status;
        Log(tick,"Resource perimeter survey: "+status+".");
    }

    // The full team curtain may be waiting on distant terrain. A paid firing post,
    // usable stairs, gate and anchored cover are also a defensible home position.
    private bool ResourceHomeReady(int tick,List<Building> buildings)
    {
        string layerReason;
        if(frontierName!=null && !InnerLayerReady(buildings,out layerReason))return false;
        bool ready=shared!=null && shared.IsClosed(buildings,resourceTerrain);
        if(!ready) {
            var forts=buildings.Where(b=>b.Owner==seat && SupportDistance(b.X,b.Y,home.X,home.Y)<=40).ToList();
            var access=frontierEarlyPost==null ? curtain : curtain==null ? frontierEarlyPost : frontierEarlyPost.Concat(curtain);
            bool tower=forts.Any(b=>TeamEnclosure.Tower(b.Type) && access!=null && access.Any(s=>s.Mapper==StairMapper &&
                SupportDistance(s.X,s.Y,b.X,b.Y)<=12 && TeamEnclosure.Stair(resourceTerrain(s.X,s.Y))));
            bool gate=forts.Any(b=>TeamEnclosure.Gate(b.Type) && resourceTerrain(b.X+3,b.Y+3).path_connection_layer>0);
            int cover=0;
            if(tower && gate)for(int dx=-28;dx<=28;dx+=2)for(int dy=-28;dy<=28;dy+=2) {
                var tile=resourceTerrain(home.X+dx,home.Y+dy);
                if(TeamEnclosure.NaturalBarrier(tile) || TeamEnclosure.Wall(tile) && tile.wall_owner_layer+1==seat)cover++;
            }
            ready=tower && gate && cover>=12;
        }
        if(!ready) {resourceHomeStable=0;return false;}
        if(resourceHomeStable==0)resourceHomeStable=tick;
        return tick-resourceHomeStable>=2400;
    }

    private bool ResourceProtected(int x,int y)
    {
        return FrontierMoatGroundReserved(x,y) || previousPerimeters.Any(p=>p.Reserved(x,y)) || shared!=null && shared.Reserved(x,y) ||
            reservedOuter!=null && reservedOuter.Reserved(x,y) ||
            curtain!=null && curtain.Any(s=>SupportDistance(x,y,s.X,s.Y)<=3) ||
            frontierEarlyPost!=null && frontierEarlyPost.Any(s=>SupportDistance(x,y,s.X,s.Y)<=3);
    }

    // A private resource district never changes shared wall ownership or stage.
    // Its survey anchor is geometry only; it is not a new keep or a team member.
    private TeamEnclosure PlanResourceDistrict(List<Building> cluster,List<Building> buildings,out HashSet<int> roads)
    {
        var read=resourceTerrain;var tiles=new Dictionary<int,E.LogicDebugInfo>();
        resourceTerrain=(x,y)=>{
            int key=x*800+y;E.LogicDebugInfo tile;
            if(!GameWorld.ContainsCoordinate(x,y))return new E.LogicDebugInfo();
            if(!tiles.TryGetValue(key,out tile)) {tile=read(x,y);tiles.Add(key,tile);}
            return tile;
        };
        try {
            foreach(bool workerGates in new[]{true,false})
            foreach(int margin in new[]{10,14,18})foreach(int dx in new[]{0,-8,8})foreach(int dy in new[]{0,-8,8}) {
                var plan=PlanResourceDistrictAt(cluster,buildings,dx,dy,margin,workerGates,out roads);
                if(plan!=null)return plan;
            }
            roads=new HashSet<int>();return null;
        } finally {resourceTerrain=read;}
    }

    private TeamEnclosure PlanResourceDistrictAt(List<Building> cluster,List<Building> buildings,int shiftX,int shiftY,int margin,bool workerGates,out HashSet<int> roads)
    {
        roads=new HashSet<int>();
        int x=(cluster.Min(b=>b.X)+cluster.Max(b=>b.X))/2+shiftX,y=(cluster.Min(b=>b.Y)+cluster.Max(b=>b.Y))/2+shiftY;
        int radius=cluster.Max(b=>SupportDistance(x,y,b.X,b.Y))+margin;
        if(radius>32 || SupportDistance(x,y,home.X,home.Y)<radius+16)return null;
        var anchor=new Building{Id=-1,Owner=seat,Type=home.Type,X=x,Y=y};
        var plan=TeamEnclosure.Outer(new List<Building>{anchor},home,buildings,resourceTerrain,null,radius,false,workerGates);
        if(plan==null || plan.Sites.Count>360)return null;
        // Keep workers' crop/mining footprint well inside the paid contour. Using
        // paid-site bounds is conservative when an entire side is natural terrain.
        int left=plan.Sites.Min(s=>s.X),right=plan.Sites.Max(s=>s.X),top=plan.Sites.Min(s=>s.Y),bottom=plan.Sites.Max(s=>s.Y);
        if(cluster.Any(b=>b.X-7<=left || b.X+7>=right || b.Y-7<=top || b.Y+7>=bottom))return null;
        if(buildings.Any(b=>b.Owner!=seat && b.X>=left-7 && b.X<=right+7 && b.Y>=top-7 && b.Y<=bottom+7))return null;
        foreach(var site in plan.Sites) {
            int footprint=site.Mapper==WallMapper?1:3;
            for(int dx=-footprint;dx<=footprint;dx++)for(int dy=-footprint;dy<=footprint;dy++)
                if(ResourceProtected(site.X+dx,site.Y+dy))return null;
        }
        var gates=plan.Sites.Where(s=>IsStoneGateMapper(s.Mapper)).ToList();
        if(workerGates && gates.Count<2)return null;
        foreach(var gate in gates) {
            int nx,ny;plan.GateDirection(gate,out nx,out ny);
            if(!ResourcePaths(plan,cluster,buildings,gate.X-nx*5,gate.Y-ny*5,left,right,top,bottom,true,roads))return null;
            if(!ResourcePaths(plan,new List<Building>{home},buildings,gate.X+nx*8,gate.Y+ny*8,
                Math.Max(1,Math.Min(left,home.X)-18),Math.Min(798,Math.Max(right,home.X)+18),
                Math.Max(1,Math.Min(top,home.Y)-18),Math.Min(798,Math.Max(bottom,home.Y)+18),false,roads))return null;
        }
        return plan;
    }

    private bool ResourcePaths(TeamEnclosure plan,List<Building> destinations,List<Building> buildings,
        int startX,int startY,int left,int right,int top,int bottom,bool inside,HashSet<int> roads)
    {
        // An outside route must reach home independently, without slipping back
        // through another district gate that could close under siege.
        var blocked=new HashSet<int>(plan.Sites.Where(s=>s.Mapper==WallMapper && !s.TowerAccess)
            .Select(s=>s.X*800+s.Y));
        if(!inside)foreach(var gate in plan.Sites.Where(s=>IsStoneGateMapper(s.Mapper)))
            for(int dx=-3;dx<=3;dx++)for(int dy=-3;dy<=3;dy++)blocked.Add((gate.X+dx)*800+gate.Y+dy);
        foreach(var site in plan.Sites.Where(s=>CastleTowerMapper(s.Mapper)))
            for(int dx=-2;dx<=2;dx++)for(int dy=-2;dy<=2;dy++)blocked.Add((site.X+dx)*800+site.Y+dy);
        var forts=new HashSet<int>(buildings.Where(b=>b.Owner==seat || frontierBuilders!=null && frontierBuilders.Contains(b.Owner))
            .Where(b=>TeamEnclosure.Gate(b.Type) || IsKeep(b.Type)).Select(b=>b.Id));
        Func<int,int,bool> pass=(x,y)=>{
            if(x<=left || x>=right || y<=top || y>=bottom || !GameWorld.ContainsCoordinate(x,y) || blocked.Contains(x*800+y))return false;
            var tile=resourceTerrain(x,y);
            return tile.path_connection_layer>0 && !TeamEnclosure.Wall(tile) && (tile.logic_layer&MoatFlag)==0 &&
                (tile.structure_layer==0 || forts.Contains(tile.structure_layer));
        };
        if(!pass(startX,startY))return false;
        int start=startX*800+startY;
        var previous=new Dictionary<int,int>{{start,-1}};var queue=new Queue<int>();queue.Enqueue(start);
        var remaining=new List<Building>(destinations);
        while(queue.Count>0 && previous.Count<=45000) {
            int cell=queue.Dequeue(),x=cell/800,y=cell%800;
            foreach(var destination in remaining.Where(b=>SupportDistance(x,y,b.X,b.Y)<=7).ToArray()) {
                remaining.Remove(destination);
                for(int point=cell;point!=-1;point=previous[point])
                    for(int dx=-2;dx<=2;dx++)for(int dy=-2;dy<=2;dy++)
                        roads.Add((point/800+dx)*800+point%800+dy);
            }
            if(remaining.Count==0)return true;
            foreach(int offset in new[]{-800,800,-1,1}) {
                int next=cell+offset;
                if(!previous.ContainsKey(next) && pass(next/800,next%800)) {previous[next]=cell;queue.Enqueue(next);}
            }
        }
        return false;
    }

    private void SurveyResourcePerimeter(int tick,E.PlayStateReturnData* hud,List<Building> own,List<Building> buildings)
    {
        if(tick<nextResourceSurvey)return;
        nextResourceSurvey=tick+1800;
        bool supply=own.Count(b=>b.Type==Quarry)>=3 && own.Count(b=>b.Type==OxTether)>=6;
        if(resourcePerimeter!=null || !ResourceHomeReady(tick,buildings) || tick<18000)return;
        bool market=own.Any(b=>b.Type==Market) && hud->trade_buy_costs[GoodStone]>0;
        if(hud->gold<2200 || hud->total_food<65 || hud->resources[GoodStone]<40 || hud->resources[GoodWood]<20 ||
            !supply && hud->resources[GoodStone]<100 && !market) {
            ResourceSurveyResult(tick,"waiting for operating reserves or a funded stone supply");return;
        }
        var resources=own.Where(FrontierResourceBuilding).Where(b=>SupportDistance(b.X,b.Y,home.X,home.Y)<=85 &&
            SupportDistance(b.X,b.Y,home.X,home.Y)>=30).OrderBy(b=>b.Id).ToList();
        var surveyed=new HashSet<string>();int attempts=0;bool eligible=false,feasible=false;
        foreach(var seed in resources.OrderByDescending(b=>resources.Count(r=>SupportDistance(b.X,b.Y,r.X,r.Y)<=22)).ThenBy(b=>b.Id)) {
            var cluster=resources.Where(b=>SupportDistance(b.X,b.Y,seed.X,seed.Y)<=22).ToList();
            if(cluster.Count<3 && !(cluster.Count>=2 && cluster.All(b=>b.Type==IronMine || b.Type==Quarry)))continue;
            if(!surveyed.Add(String.Join(",",cluster.Select(b=>b.Id))))continue;
            if(attempts++>=4)break;
            // Already protected resources do not justify another ring. A gate can
            // connect the district to a standing inner wall, but cannot replace it.
            if(shared!=null && shared.IsClosed(buildings,resourceTerrain) && cluster.All(b=>
                b.X>shared.Sites.Min(s=>s.X) && b.X<shared.Sites.Max(s=>s.X) &&
                b.Y>shared.Sites.Min(s=>s.Y) && b.Y<shared.Sites.Max(s=>s.Y)))continue;
            eligible=true;
            HashSet<int> roads;
            var plan=PlanResourceDistrict(cluster,buildings,out roads);
            if(plan==null)continue;
            feasible=true;
            if(!ResourceDistrictAffordable(plan,hud,own,supply))continue;
            resourcePerimeter=plan;resourceCurtain=plan.WorkFor(seat,new[]{seat}).Select(LocalSite).ToList();
            resourceRoads.UnionWith(roads);resourceLastProgress=tick;
            Log(tick,"Resource perimeter: surveyed gated district for "+cluster.Count+" farms/mines with verified worker access.");
            return;
        }
        ResourceSurveyResult(tick,!eligible ? "no exposed eligible resource cluster" : !feasible ?
            "no safe contour and worker route for the exposed clusters" : "waiting to fund the full district while preserving the army reserve");
    }

    private bool BuildFrontierResourcePerimeter(int tick,E.PlayStateReturnData* hud,List<Building> own,List<Building> buildings)
    {
        if(frontierName==null || home==null || drawing!=null || IsPeaceEcoBoom(hud))return false;
        if(threatCount>=6 || frontierThreat>=4 || castleDefenseStarted!=0) {resourceHomeStable=0;return false;}
        SurveyResourcePerimeter(tick,hud,own,buildings);
        if(resourcePerimeter==null || tick<nextResourceBuild || tick%60!=0 || hud->gold<1000 || hud->total_food<40)return false;
        nextResourceBuild=tick+180;
        bool closed=resourcePerimeter.IsClosed(buildings,resourceTerrain);
        if(closed && !resourceClosed)Log(tick,"Resource perimeter: physical gated district complete; worker roads retained.");
        resourceClosed=closed;
        int verified=0;
        foreach(var site in resourceCurtain.OrderBy(s=>IsStoneGateMapper(s.Mapper)?0:s.Mapper==WallMapper && !s.TowerAccess?1:2)) {
            var tile=resourceTerrain(site.X,site.Y);
            bool wall=site.Mapper==WallMapper;
            bool exists=wall ? TeamEnclosure.NaturalBarrier(tile) || TeamEnclosure.Wall(tile) && tile.wall_owner_layer+1==seat ||
                buildings.Any(b=>b.Id==tile.structure_layer && b.Owner==seat && (TeamEnclosure.Gate(b.Type)||TeamEnclosure.Tower(b.Type))) :
                site.Mapper==StairMapper ? TeamEnclosure.Stair(tile) : own.Any(b=>(CastleTowerMapper(site.Mapper)?b.Type==TowerStructureForMapper(site.Mapper):TeamEnclosure.Gate(b.Type)) &&
                    SupportDistance(b.X,b.Y,site.X,site.Y)<=3);
            site.Confirmed=exists;
            if(exists) {verified++;continue;}
            if(site.Next>tick || site.Tries>=5 || tile.path_connection_layer<=0 || tile.structure_layer!=0 || TeamEnclosure.Wall(tile))continue;
            // All planned exits must actually stand before walls can narrow traffic.
            if(!IsStoneGateMapper(site.Mapper) && resourceCurtain.Any(s=>IsStoneGateMapper(s.Mapper) && !s.Confirmed))continue;
            if(site.Mapper==StairMapper || site.TowerAccess) {
                if(!own.Any(b=>TeamEnclosure.Tower(b.Type) && SupportDistance(b.X,b.Y,site.X,site.Y)<=10))continue;
            }
            int cost=wall?1:site.Mapper==StairMapper?6:10;
            if(hud->resources[GoodStone]<cost+35)continue;
            LogEstateOrder(tick,hud,"resource perimeter",site.Mapper,site.X,site.Y,"assigned work district site");
            if(wall || site.Mapper==StairMapper) {
                playerOrders.BeginMapTool((Enums.eMappers)site.Mapper);
                drawing=site;drawPhase=0;MouseX=site.X;MouseY=site.Y;
            } else playerOrders.PlaceMapTool((Enums.eMappers)site.Mapper,site.X,site.Y);
            site.Tries++;site.Next=tick+1200;
            return true;
        }
        if(verified>resourceVerifiedCount) {resourceLastProgress=tick;resourceVerifiedCount=verified;}
        // An obstructed district retains its gate and reservations. Do not report
        // closure, erase friendly work or continually spend on impossible terrain.
        if(!closed && tick-resourceLastProgress>18000)nextResourceBuild=tick+6000;
        return false;
    }
}
