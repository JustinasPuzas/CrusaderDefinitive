using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;

public sealed unsafe partial class Captain
{
    private readonly Dictionary<uint,uint> shieldOperators=new Dictionary<uint,uint>();
    private readonly HashSet<uint> observedShields=new HashSet<uint>(),movingShields=new HashSet<uint>();
    private readonly Dictionary<uint,int> shieldNextOrder=new Dictionary<uint,int>();
    private readonly Dictionary<uint,int[]> shieldMoveStart=new Dictionary<uint,int[]>();
    private uint pendingShieldBuilder;
    private int pendingShieldTick,nextShieldBuild,lastShieldCrewSurvey;
    private int FrontierShieldCrewNeeded {get;set;}

    private bool IsShieldCrew(Soldier unit)
    {return unit.Serial==pendingShieldBuilder || shieldOperators.Values.Contains(unit.Serial);}

    private List<Soldier> FreeShieldEngineers(int tick,List<Soldier> ours)
    {
        return ours.Where(u=>u.Type==Engineer && EngineerAvailable(u,tick) && !IsShieldCrew(u) &&
            !assignedTowerCrew.ContainsKey(u.Serial) && !FrontierMoatReserved(u) &&
            !reliefParty.Contains(u.Serial) && !FrontierSupportReserved(u))
            .OrderBy(u=>u.Distance(home.X,home.Y)).ThenBy(u=>u.Serial).ToList();
    }

    private bool RunFrontierShields(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> sites,E.PlayStateReturnData* hud)
    {
        FrontierShieldCrewNeeded=0;
        lastShieldCrewSurvey=tick;
        if(frontierName==null || peaceActive || home==null || enemy==null)return false;
        var shields=ours.Where(u=>u.Owner==seat && u.Type==PortableShield).OrderBy(u=>u.Serial).ToList();
        foreach(uint serial in shieldOperators.Keys.Where(id=>shields.All(u=>u.Serial!=id)).ToArray())shieldOperators.Remove(serial);
        foreach(var shield in shields) {
            if(observedShields.Add(shield.Serial)) {
                Log(tick,"Portable shield constructed at "+shield.X+","+shield.Y+".");
                if(pendingShieldBuilder!=0) {shieldOperators[shield.Serial]=pendingShieldBuilder;pendingShieldBuilder=0;}
            }
            int[] start;
            if(shieldMoveStart.TryGetValue(shield.Serial,out start) && shield.Distance(start[0],start[1])>=3 && movingShields.Add(shield.Serial))
                Log(tick,"Portable shield confirmed advancing with the siege at "+shield.X+","+shield.Y+".");
            uint driver;
            if(shieldOperators.TryGetValue(shield.Serial,out driver))crewBusyUntil[driver]=tick+3000;
        }
        if(pendingShieldBuilder!=0 && tick-pendingShieldTick>1800)pendingShieldBuilder=0;
        var field=ours.Where(u=>FieldSoldier(u) && !frontierHomeGuard.Contains(u.Serial) &&
            !reliefParty.Contains(u.Serial) && !reliefHomeGuard.Contains(u.Serial) && !FrontierMoatReserved(u)).ToList();
        var pieces=ours.Where(u=>u.Type==FieldCatapult || u.Type==FieldTrebuchet).ToList();
        bool activeSiege=pieces.Any(u=>u.Distance(home.X,home.Y)>25) || frontierMarching;
        bool arrowThreat=foes.Any(u=>(Ranged(u.Type)||u.Type==BedouinSkirmisher) && u.Distance(enemy.X,enemy.Y)<90) ||
            sites.Any(b=>Opposes(b.Owner) && TeamEnclosure.Tower(b.Type));
        if(frontierThreat>=5 || !activeSiege || !arrowThreat || field.Count<12)return false;
        int desired=Math.Max(1,(field.Count+23)/24);
        var free=FreeShieldEngineers(tick,ours);
        int reserve=pieces.Sum(p=>p.Type==FieldTrebuchet?3:2)+Math.Max(0,ours.Count(u=>IsDefensiveTowerMount(u.Type))*2-assignedTowerCrew.Count);
        int uncrewed=shields.Count(s=>!shieldOperators.ContainsKey(s.Serial));
        int missing=Math.Max(0,desired-shields.Count-(pendingShieldBuilder==0?0:1))+uncrewed;
        FrontierShieldCrewNeeded=missing==0?0:Math.Max(0,reserve+missing-free.Count);
        if(orderPhase!=0 || drawing!=null || siegeCrew!=null)return false;
        foreach(var shield in shields) {
            uint driver;
            if(!shieldOperators.TryGetValue(shield.Serial,out driver)) {
                if(free.Count<=reserve)continue;
                var engineer=free.OrderBy(u=>u.Distance(shield.X,shield.Y)).First();
                shieldOperators[shield.Serial]=engineer.Serial;crewBusyUntil[engineer.Serial]=tick+3000;
                Order(tick,"Crew portable shield",new[]{engineer},shield.X,shield.Y,new[]{shield.Id});return true;
            }
            int next;
            if(shieldNextOrder.TryGetValue(shield.Serial,out next) && tick<next)continue;
            var anchor=pieces.Where(u=>u.Distance(home.X,home.Y)>25).OrderBy(u=>u.Distance(enemy.X,enemy.Y)).FirstOrDefault() ??
                field.OrderBy(u=>u.Distance(enemy.X,enemy.Y)).ElementAt(Math.Min(field.Count-1,field.Count/5));
            int dx=enemy.X-anchor.X,dy=enemy.Y-anchor.Y,span=Math.Max(1,Math.Max(Math.Abs(dx),Math.Abs(dy)));
            int x=anchor.X+dx*4/span,y=anchor.Y+dy*4/span;
            var ground=Terrain(x,y);
            if(!GameWorld.ContainsCoordinate(x,y) || ground.path_connection_layer<=0 || ground.structure_layer!=0 ||
                StandingWall(ground) || (ground.logic_layer&MoatFlag)!=0 || foes.Any(u=>FieldSoldier(u) && !Ranged(u.Type) && u.Distance(x,y)<14))continue;
            if(shield.Distance(x,y)<=4)continue;
            if(shield.Distance(x,y)>14) {
                var forts=sites.Where(b=>Opposes(b.Owner) && (TeamEnclosure.Tower(b.Type)||TeamEnclosure.Gate(b.Type))).ToList();
                var route=FindGateRoute(shield.X,shield.Y,x,y,forts,foes,sites);
                if(route==null) {shieldNextOrder[shield.Serial]=tick+2400;continue;}
                x=route[0][0];y=route[0][1];
            }
            if(!shieldMoveStart.ContainsKey(shield.Serial))shieldMoveStart[shield.Serial]=new[]{shield.X,shield.Y};
            Order(tick,"Advance portable shield screen",new[]{shield},x,y,new int[0]);
            shieldNextOrder[shield.Serial]=tick+900;return true;
        }
        if(pendingShieldBuilder!=0 || shields.Count>=desired || free.Count<=reserve || tick<nextShieldBuild ||
            hud->gold<450 || hud->total_food<40)return false;
        var builder=free.OrderBy(u=>u.Distance(batteryX,batteryY)).First();
        int buildX=builder.X+2,buildY=builder.Y+2;
        var tile=Terrain(buildX,buildY);
        if(tile.path_connection_layer<=0 || tile.structure_layer!=0 || StandingWall(tile) ||
            (tile.logic_layer&MoatFlag)!=0 || foes.Any(u=>FieldSoldier(u) && u.Distance(buildX,buildY)<24))return false;
        pendingShieldBuilder=builder.Serial;pendingShieldTick=tick;crewBusyUntil[builder.Serial]=tick+3000;
        siegeCrew=new[]{builder.Id};siegeX=buildX;siegeY=buildY;placementTick=tick;
        siegeBuild=Enums.GameActionCommand.EngBuild_Shield;AdvanceSiegePlacement(tick,hud);nextShieldBuild=tick+1800;
        return true;
    }
}
