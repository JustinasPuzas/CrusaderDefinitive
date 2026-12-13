using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;

public sealed unsafe partial class Captain
{
    private Func<int,int,E.LogicDebugInfo> gateTerrain=Terrain;
    private readonly HashSet<uint> gateCompany=new HashSet<uint>();
    private List<int[]> gateRoute;
    private int gateTargetId,gateOwner,gateStage,gateWaypoint,gateStarted,gateLastProgress,gateDistance,gateNextOrder,gateRetryAfter;
    private int gateInitialSize;

    private bool GateApproachReserved(Soldier soldier) {return gateCompany.Contains(soldier.Serial);}

    private int BatteryApproachRisk(int x,int y,List<Building> forts,List<Soldier> foes)
    {
        // The native range of a roof-mounted ballista exceeds an infantry bow.
        // Give occupied roofs and several overlapping towers independent costs.
        int risk=0;
        foreach(var fort in forts.Where(b=>TeamEnclosure.Tower(b.Type))) {
            int distance=SupportDistance(x,y,fort.X+3,fort.Y+3);
            if(distance<48)risk+=(48-distance)*2;
            if(distance<65 && foes.Any(u=>u.Type==MountedBallista && u.Distance(fort.X+3,fort.Y+3)<=5))risk+=(65-distance)*5;
        }
        foreach(var unit in foes) {
            int reach=unit.Type==MountedBallista ? 65 : Siege(unit.Type) ? 50 : Ranged(unit.Type) || unit.Type==BedouinSkirmisher ? 32 : 0;
            if(reach>0)risk+=Math.Max(0,reach-unit.Distance(x,y))*2;
        }
        return risk;
    }

    private bool RunGateApproach(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> sites)
    {
        if(frontierName==null || peaceActive || home==null || enemy==null)return false;
        var men=ours.Where(u=>gateCompany.Contains(u.Serial)).ToList();
        bool emergency=foes.Count(u=>FieldSoldier(u) && u.Distance(home.X,home.Y)<=40)>=7;
        var gate=sites.FirstOrDefault(b=>b.Id==gateTargetId && TeamEnclosure.Gate(b.Type));
        if(gateCompany.Count>0) {
            bool damaged=men.Count*3<gateInitialSize*2 || men.Count>0 &&
                men.Average(u=>u.MaxHealth==0 ? 1 : (double)u.Health/u.MaxHealth)<0.6;
            if((emergency || damaged || !assassinOpening || tick-gateStarted>42000 && tick-gateLastProgress>4200) && gateStage!=4) {
                gateStage=4;gateNextOrder=0;
                Log(tick,"Gate approach: recalling the detachment to preserve the home army.");
            }
            if(men.Count==0) {FinishGateApproach(tick);return false;}
            if(gateStage==4)return RecallGateCompany(tick,men);
            if(tick<gateNextOrder)return false;
            if(gateStage==1)return AdvanceGateRoute(tick,men,foes,sites);
            if(gate!=null && (gate.Owner==seat || frontierBuilders.Contains(gate.Owner))) {
                gateStage=3;
                if(enemyLord!=null) {
                    Order(tick,"Gate assault enemy lord",men,enemyLord.X,enemyLord.Y,new[]{enemyLord.Id});
                    gateNextOrder=tick+1600;
                    return true;
                }
            }
            if(gateStage==3) {
                if(enemyLord==null || enemyLord.Owner!=gateOwner) {FinishGateApproach(tick);return false;}
                Order(tick,"Gate assault enemy lord",men,enemyLord.X,enemyLord.Y,new[]{enemyLord.Id});
                gateNextOrder=tick+1600;return true;
            }
            if(gate==null) {gateStage=4;return RecallGateCompany(tick,men);}
            if(!GateBridgeWalkable(gate,sites)) {
                if(tick-gateLastProgress>4200) {gateStage=4;return RecallGateCompany(tick,men);}
                return false;
            }
            if(tick-gateLastProgress>6000) {gateStage=4;return RecallGateCompany(tick,men);}
            Order(tick,"Gate capture",men,gate.X+3,gate.Y+3,new int[0]);
            gateStage=2;gateNextOrder=tick+1300;
            return true;
        }
        if(!assassinOpening || emergency || tick<gateRetryAfter || ours.Count(FieldSoldier)<30)return false;
        int allowance=Math.Min(36,ours.Count(FieldSoldier)/3);
        var available=ours.Where(u=>u.Type==Assassin && !frontierHomeGuard.Contains(u.Serial) && !towerWatch.Contains(u.Serial) &&
                !reliefParty.Contains(u.Serial) && !reliefHomeGuard.Contains(u.Serial) && !FrontierSupportReserved(u) &&
                !batteryScreen.Contains(u.Serial) && !resourcePatrol.Contains(u.Serial) &&
                (u.MaxHealth==0 || (double)u.Health/u.MaxHealth>=0.75))
            .OrderBy(u=>u.Distance(home.X,home.Y)).ThenBy(u=>u.Serial).Take(allowance).ToList();
        if(available.Count<12)return false;
        var forts=sites.Where(b=>b.Owner==enemy.Owner && (TeamEnclosure.Gate(b.Type)||TeamEnclosure.Tower(b.Type))).ToList();
        var choices=forts.Where(b=>TeamEnclosure.Gate(b.Type))
            .Select(b=>new {gate=b,score=GateExposure(b,forts,foes)})
            .OrderBy(g=>g.score).ThenBy(g=>g.gate.Id);
        foreach(var choice in choices) {
            int outwardX,outwardY,outsideX,outsideY;
            GateOutside(choice.gate,out outwardX,out outwardY,out outsideX,out outsideY);
            var route=FindGateRoute(available[0].X,available[0].Y,outsideX,outsideY,forts,foes,sites);
            if(route==null)continue;
            gateTargetId=choice.gate.Id;gateOwner=choice.gate.Owner;gateStage=1;
            gateStarted=gateLastProgress=tick;gateInitialSize=available.Count;gateWaypoint=0;gateRoute=route;
            gateCompany.UnionWith(available.Select(u=>u.Serial));
            gateDistance=available.Sum(u=>u.Distance(route[0][0],route[0][1]));
            Order(tick,"Gate approach",available,route[0][0],route[0][1],new int[0]);
            gateNextOrder=tick+150;
            Log(tick,"Gate approach: "+available.Count+" assassins taking a surveyed route to enemy gate "+gateTargetId+".");
            return true;
        }
        gateRetryAfter=tick+2400;
        return false;
    }

    private int GateExposure(Building gate,List<Building> forts,List<Soldier> foes)
    {
        int dx,dy,x,y;GateOutside(gate,out dx,out dy,out x,out y);
        return BatteryApproachRisk(x,y,forts,foes)+SupportDistance(x,y,home.X,home.Y)/8;
    }

    private void GateOutside(Building gate,out int dx,out int dy,out int x,out int y)
    {
        dx=gate.X-enemy.X;dy=gate.Y-enemy.Y;
        if(Math.Abs(dx)>Math.Abs(dy)) {dx=Math.Sign(dx);dy=0;}
        else {dy=Math.Sign(dy);dx=0;}
        if(dx==0 && dy==0)dy=-1;
        x=gate.X+3+dx*14;y=gate.Y+3+dy*14;
    }

    private bool GateBridgeWalkable(Building gate,List<Building> sites)
    {
        int dx,dy,x,y;GateOutside(gate,out dx,out dy,out x,out y);
        var bridges=new HashSet<int>(sites.Where(b=>b.Type==Drawbridge && b.Owner==gate.Owner &&
            SupportDistance(b.X,b.Y,gate.X,gate.Y)<=18).Select(b=>b.Id));
        for(int step=4;step<=14;step++) {
            var tile=gateTerrain(gate.X+3+dx*step,gate.Y+3+dy*step);
            bool bridge=bridges.Contains(tile.structure_layer);
            if(tile.path_connection_layer<=0 || TeamEnclosure.Wall(tile) ||
                !bridge && ((tile.logic_layer&MoatFlag)!=0 || tile.structure_layer!=0 && tile.structure_layer!=gate.Id))return false;
        }
        return true;
    }

    private bool AdvanceGateRoute(int tick,List<Soldier> men,List<Soldier> foes,List<Building> sites)
    {
        var point=gateRoute[gateWaypoint];
        int distance=men.Sum(u=>u.Distance(point[0],point[1]));
        if(distance<gateDistance-3*men.Count) {gateDistance=distance;gateLastProgress=tick;}
        if(tick-gateLastProgress>4000) {gateStage=4;return RecallGateCompany(tick,men);}
        if(men.Count(u=>u.Distance(point[0],point[1])<=9)<Math.Max(6,men.Count*2/3))return false;
        gateLastProgress=tick;
        gateWaypoint++;
        if(gateWaypoint>=gateRoute.Count) {
            gateStage=2;
            Log(tick,"Gate approach: detachment reached the verified outer staging point.");
            return false;
        }
        point=gateRoute[gateWaypoint];
        double screen=CastleStrength(foes.Where(u=>FieldSoldier(u) && u.Distance(point[0],point[1])<=18));
        if(screen>CastleStrength(men)*0.8) {gateStage=4;return RecallGateCompany(tick,men);}
        gateDistance=men.Sum(u=>u.Distance(point[0],point[1]));
        Order(tick,"Gate approach",men,point[0],point[1],new int[0]);gateNextOrder=tick+150;return true;
    }

    private bool RecallGateCompany(int tick,List<Soldier> men)
    {
        if(men.All(u=>u.Distance(home.X+3,home.Y+3)<=14) || tick-gateStarted>24000) {FinishGateApproach(tick);return false;}
        if(tick<gateNextOrder)return false;
        Order(tick,"Gate retreat",men,home.X+3,home.Y+3,new int[0]);gateNextOrder=tick+1800;return true;
    }

    private void FinishGateApproach(int tick)
    {
        gateCompany.Clear();gateRoute=null;gateStage=0;gateRetryAfter=tick+5000;
    }

    private List<int[]> FindGateRoute(int startX,int startY,int endX,int endY,List<Building> forts,List<Soldier> foes,List<Building> sites)
    {
        const int stride=8,width=100;
        Func<int,int,int> key=(x,y)=>(x/stride)*width+y/stride;
        int start=key(startX,startY),goal=key(endX,endY);
        int left=Math.Max(0,Math.Min(startX,endX)-80),right=Math.Min(799,Math.Max(startX,endX)+80);
        int top=Math.Max(0,Math.Min(startY,endY)-80),bottom=Math.Min(799,Math.Max(startY,endY)+80);
        var byId=sites.ToDictionary(b=>b.Id);
        var riskCache=new Dictionary<int,int>();
        var costs=new Dictionary<int,int>{{start,0}};var previous=new Dictionary<int,int>{{start,-1}};
        var queue=new SortedSet<Tuple<int,int>>();var closed=new HashSet<int>();
        queue.Add(Tuple.Create(0,start));
        int expanded=0;
        while(queue.Count>0 && expanded++<6500) {
            var next=queue.Min;queue.Remove(next);int current=next.Item2;
            if(!closed.Add(current))continue;
            if(current==goal) {
                var path=new List<int[]>();int cursor=goal;
                while(cursor!=start) {path.Add(new[]{cursor/width*stride+4,cursor%width*stride+4});cursor=previous[cursor];}
                path.Reverse();
                if(path.Count==0)path.Add(new[]{endX,endY});
                var turns=new List<int[]>();
                for(int i=0;i<path.Count;i++)if(i==0 || i==path.Count-1 || i>0 &&
                    (path[i][0]-path[i-1][0]!=(i+1<path.Count?path[i+1][0]-path[i][0]:0) ||
                     path[i][1]-path[i-1][1]!=(i+1<path.Count?path[i+1][1]-path[i][1]:0)))turns.Add(path[i]);
                turns.Add(new[]{endX,endY});return turns;
            }
            int x=current/width*stride+4,y=current%width*stride+4;
            foreach(var offset in new[]{new[]{-stride,0},new[]{stride,0},new[]{0,-stride},new[]{0,stride}}) {
                int nx=x+offset[0],ny=y+offset[1];
                if(nx<left || nx>right || ny<top || ny>bottom || !GameWorld.ContainsCoordinate(nx,ny))continue;
                int id=key(nx,ny);if(closed.Contains(id))continue;
                if(!GateRouteSegment(x,y,nx,ny,byId))continue;
                int exposure;
                if(!riskCache.TryGetValue(id,out exposure)) {
                    exposure=BatteryApproachRisk(nx,ny,forts,foes);riskCache[id]=exposure;
                }
                int cost=costs[current]+stride+exposure/2,old;
                if(costs.TryGetValue(id,out old) && old<=cost)continue;
                costs[id]=cost;previous[id]=current;
                int heuristic=Math.Abs(nx-endX)+Math.Abs(ny-endY);
                queue.Add(Tuple.Create(cost+heuristic,id));
            }
        }
        return null;
    }

    private bool GateRouteSegment(int x,int y,int endX,int endY,Dictionary<int,Building> sites)
    {
        for(int step=1;step<=4;step++) {
            int px=x+(endX-x)*step/4,py=y+(endY-y)*step/4;
            var tile=gateTerrain(px,py);Building site;
            bool friendly=sites.TryGetValue(tile.structure_layer,out site) && (site.Owner==seat || frontierBuilders.Contains(site.Owner)) &&
                (TeamEnclosure.Gate(site.Type) || IsKeep(site.Type));
            if(tile.path_connection_layer<=0 || TeamEnclosure.Wall(tile) || (tile.logic_layer&MoatFlag)!=0 || tile.structure_layer!=0 && !friendly)return false;
        }
        return true;
    }
}
