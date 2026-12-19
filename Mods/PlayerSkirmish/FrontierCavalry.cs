using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;

public sealed unsafe partial class Captain
{
    private Func<int,int,E.LogicDebugInfo> riderTerrain=Terrain;
    private readonly List<RiderMove> riderMoves=new List<RiderMove>();
    private readonly Dictionary<uint,int> riderReady=new Dictionary<uint,int>();
    private readonly Dictionary<int,int> riderRejected=new Dictionary<int,int>();
    private sealed class RiderMove
    {
        internal int X,Y,Started,LastProgress;
        internal bool Retreat,Measured;
        internal Dictionary<uint,int> Starts,Bests;
    }

    // These are conservative tactical buffers in Chebyshev tiles, not measured
    // native firing ranges. Elevated shooters receive an additional margin.
    private static int RiderReach(Soldier unit)
    {
        int reach=unit.Type==MountedBallista ? 65 : unit.Type==FieldCatapult || unit.Type==FieldTrebuchet || unit.Type==FireBallista ? 50 :
            unit.Type==SupportFire ? 12 : unit.Type==BedouinAmbusher || unit.Type==BedouinSkirmisher || Ranged(unit.Type) ? 32 : 0;
        return reach==0 ? 0 : reach+(unit.Elevation>0 ? 12 : 0);
    }
    private static bool RiderMelee(Soldier unit)
    {return RiderReach(unit)==0 && (SupportFighter(unit) && unit.Type!=BedouinHealer || unit.Type==LordChimp);}
    private static double RiderHealth(Soldier unit)
    {return unit.MaxHealth==0 ? 1 : Math.Min(1,(double)unit.Health/unit.MaxHealth);}

    private bool RiderAvailable(Soldier unit)
    {
        return unit.Owner==seat && unit.Type==Horse && !frontierHomeGuard.Contains(unit.Serial) &&
            !frontierColumn.Contains(unit.Serial) && !castleFlank.Contains(unit.Serial) && !castlePosting.Contains(unit.Serial) &&
            !towerWatch.Contains(unit.Serial) && !reliefParty.Contains(unit.Serial) && !reliefHomeGuard.Contains(unit.Serial) &&
            !GateApproachReserved(unit) && !FrontierSupportReserved(unit) && !ClearancePartyReserved(unit) && !batteryScreen.Contains(unit.Serial) &&
            (!resourcePatrol.Contains(unit.Serial) || IsPatrolRiderInMeleeBreakout(unit.Serial));
    }

    private bool RiderManeuverReserved(Soldier unit)
    {return riderMoves.Any(move=>move.Starts.ContainsKey(unit.Serial));}

    // Observe the same serials even while another duty owns the order gesture.
    // Issuing a click is never evidence that the squad moved.
    private void ObserveRiders(int tick,List<Soldier> ours)
    {
        var live=ours.Where(u=>u.Owner==seat && u.Type==Horse).ToDictionary(u=>u.Serial);
        foreach(uint id in riderReady.Keys.Where(id=>!live.ContainsKey(id)).ToList())riderReady.Remove(id);
        foreach(int key in riderRejected.Keys.Where(key=>riderRejected[key]<=tick).ToList())riderRejected.Remove(key);
        foreach(var move in riderMoves.ToList()) {
            var men=live.Values.Where(u=>move.Starts.ContainsKey(u.Serial)).ToList();
            if(men.Count==0) {riderMoves.Remove(move);continue;}
            int distance=men.Sum(u=>u.Distance(move.X,move.Y));
            // A death cannot count as progress: compare only surviving identities.
            int initial=men.Sum(u=>move.Starts[u.Serial]);
            int moved=men.Count(u=>move.Starts[u.Serial]-u.Distance(move.X,move.Y)>=3);
            if(distance<=men.Sum(u=>move.Bests[u.Serial])-men.Count) {
                foreach(var man in men)move.Bests[man.Serial]=man.Distance(move.X,move.Y);
                move.LastProgress=tick;
            }
            if(!move.Measured && moved*2>=move.Starts.Count) {
                move.Measured=true;
                Log(tick,"Mounted "+(move.Retreat ? "retreat" : "skirmish")+": observed "+moved+"/"+move.Starts.Count+
                    " riders advance at least 3 tiles toward "+move.X+","+move.Y+" (survivor distance "+initial+" to "+distance+").");
            }
            if(men.All(u=>u.Distance(move.X,move.Y)<=3) || tick-move.Started>=1600) {
                riderMoves.Remove(move);continue;
            }
            if(tick-move.LastProgress<300)continue;
            // Try a different corridor after native movement fails, rather than
            // replaying the same click forever. Keep this memory short lived.
            riderRejected[move.X*800+move.Y]=tick+1800;
            foreach(var man in men)riderReady[man.Serial]=tick;
            riderMoves.Remove(move);
            Log(tick,"Mounted movement stalled at "+move.X+","+move.Y+"; surveying another retreat corridor.");
        }
    }

    private static int RiderGap(int x,int y,List<Soldier> threats)
    {return threats.Where(RiderMelee).Select(u=>u.Distance(x,y)).DefaultIfEmpty(80).Min();}

    private static int RiderPressure(int x,int y,List<Soldier> threats)
    {
        int risk=0;
        foreach(var foe in threats) {
            int d=foe.Distance(x,y),reach=RiderReach(foe);
            if(RiderMelee(foe)) {
                int buffer=foe.Type==Knight || foe.Type==CamelLancer || foe.Type==BedouinHeavyCamel ? 18 : 14;
                int close=Math.Max(0,buffer-d);
                risk+=close*close*12;
            } else if(reach>0) {
                int weight=foe.Type==MountedBallista || foe.Type==FireBallista ? 12 : foe.Type==FieldCatapult || foe.Type==FieldTrebuchet ? 2 : 6;
                risk+=Math.Max(0,reach-d)*weight;
            }
        }
        return risk;
    }

    private static double RiderCover(int x,int y,List<Soldier> friends,HashSet<uint> squad)
    {
        // Reserves contribute cover at their actual positions; they receive no
        // cavalry order. Engineers, siege pieces and shields are not a reserve.
        return Math.Min(12,friends.Where(u=>!squad.Contains(u.Serial) && FieldSoldier(u) &&
            u.Type!=BedouinHealer && u.Distance(x,y)<=16).Sum(u=>RiderHealth(u)*(u.Type==Pikeman || u.Type==Crossbowman ? 2 : 1)));
    }

    private E.LogicDebugInfo RiderTile(int x,int y,Dictionary<int,E.LogicDebugInfo> cache)
    {
        if(!GameWorld.ContainsCoordinate(x,y))return new E.LogicDebugInfo();
        int key=x*800+y;E.LogicDebugInfo tile;
        if(!cache.TryGetValue(key,out tile)) {tile=riderTerrain(x,y);cache[key]=tile;}
        return tile;
    }

    private bool RiderGround(int x,int y,Dictionary<int,E.LogicDebugInfo> cache)
    {
        var tile=RiderTile(x,y,cache);
        return tile.path_connection_layer>0 && tile.structure_layer==0 && !TeamEnclosure.Wall(tile) &&
            (tile.logic_layer&MoatFlag)==0;
    }

    private bool RiderLink(int x,int y,int nx,int ny,Dictionary<int,E.LogicDebugInfo> cache)
    {
        int dx=Math.Sign(nx-x),dy=Math.Sign(ny-y);
        // Native directions run clockwise from north (1), east (4), south
        // (16), west (64); see the native route fixture in WidePathProbe.
        int link=dx>0 ? dy<0?2:dy>0?8:4 : dx<0 ? dy<0?128:dy>0?32:64 : dy<0?1:16;
        int reverse=((link<<4)|(link>>4))&255;
        return (RiderTile(x,y,cache).path_linkage_layer&link)!=0 &&
            (RiderTile(nx,ny,cache).path_linkage_layer&reverse)!=0;
    }

    private bool RiderRoute(Soldier man,int x,int y,List<Soldier> threats,Dictionary<int,E.LogicDebugInfo> cache)
    {
        int steps=man.Distance(x,y),px=man.X,py=man.Y;
        int clearance=Math.Min(4,RiderGap(px,py,threats));
        for(int step=1;step<=steps;step++) {
            int nx=man.X+(x-man.X)*step/steps,ny=man.Y+(y-man.Y)*step/steps;
            if(!RiderGround(nx,ny,cache) || !RiderLink(px,py,nx,ny,cache) || RiderGap(nx,ny,threats)<clearance)return false;
            // Reject diagonal corner cutting between a wall/moat and a rock.
            if(nx!=px && ny!=py && (!RiderGround(nx,py,cache) || !RiderGround(px,ny,cache)))return false;
            px=nx;py=ny;
        }
        return true;
    }

    private int RiderPositionScore(int x,int y,Soldier target,List<Soldier> threats,List<Soldier> friends,HashSet<uint> squad,bool retreat)
    {
        int gap=RiderGap(x,y,threats);
        int score=-RiderPressure(x,y,threats)+(int)(RiderCover(x,y,friends,squad)*8);
        if(retreat)score+=Math.Min(24,gap)*18;
        else if(target!=null)score-=Math.Abs(target.Distance(x,y)-20)*12;
        if(home!=null)score-=Math.Max(0,SupportDistance(x,y,home.X,home.Y)-110)*4;
        // Do not pull pursuing melee through the protected train and its crews.
        if(gap<18 && friends.Any(u=>(IsNonCombatSupportUnit(u.Type) || Siege(u.Type)) &&
            u.Distance(x,y)<=8))score-=400;
        return score;
    }

    private bool Riders(int tick,List<Soldier> ours,List<Soldier> foes,List<Soldier> friends=null,bool emergencyOnly=false)
    {
        if(peaceActive || orderPhase!=0 || drawing!=null || foes.Count==0)return false;
        friends=friends ?? ours;
        var riders=ours.Where(RiderAvailable).ToList();
        if(riders.Count==0)return false;
        var threats=foes.Where(u=>Opposes(u.Owner) && (RiderMelee(u) || RiderReach(u)>0 || Siege(u.Type)))
            .Where(u=>riders.Any(r=>r.Distance(u.X,u.Y)<=90)).ToList();
        if(threats.Count==0)return false;
        var leads=riders.OrderBy(u=>RiderGap(u.X,u.Y,threats)).ThenBy(u=>RiderHealth(u)).ThenBy(u=>u.Serial);
        var surveyed=new HashSet<uint>();
        foreach(var lead in leads) {
            if(surveyed.Contains(lead.Serial))continue;
            int ready;
            if(riderReady.TryGetValue(lead.Serial,out ready) && tick<ready)continue;
            var local=threats.Where(u=>u.Distance(lead.X,lead.Y)<=90).ToList();
            var squad=riders.Where(u=>u.Distance(lead.X,lead.Y)<=10 &&
                (!riderReady.TryGetValue(u.Serial,out ready) || tick>=ready))
                .OrderBy(u=>u.Distance(lead.X,lead.Y)).ThenBy(u=>u.Serial).Take(24).ToList();
            var serials=new HashSet<uint>(squad.Select(u=>u.Serial));
            surveyed.UnionWith(serials);
            int gap=squad.Min(u=>RiderGap(u.X,u.Y,local));
            bool hasBreakout=squad.Any(u=>IsPatrolRiderInMeleeBreakout(u.Serial));
            bool contact=local.Any(f=>squad.Any(u=>f.Distance(u.X,u.Y)<=
                (RiderMelee(f) ? (hasBreakout ? TierAPatrolPolicy.MeleeBreakoutEnterDist-1 :
                    f.Type==Knight || f.Type==CamelLancer || f.Type==BedouinHeavyCamel ? 14 : 10) : SupportFighter(f) ? 5 : 0)));
            double fire=local.Where(u=>RiderReach(u)>0 && u.Distance(lead.X,lead.Y)<RiderReach(u))
                .Sum(u=>RiderHealth(u)*(u.Type==MountedBallista || u.Type==FireBallista ? 3 : 1));
            double strength=squad.Sum(u=>RiderHealth(u))+RiderCover(lead.X,lead.Y,friends,serials);
            bool retreat=contact || fire>strength*1.2 || fire>0 && squad.Average(u=>RiderHealth(u))<0.55;
            if(emergencyOnly && !retreat)continue;
            if(!retreat && FrontierLordEndangered(foes))continue;
            var pending=riderMoves.FirstOrDefault(m=>m.Starts.ContainsKey(lead.Serial));
            // A successful march gets time to finish. Replan if its destination
            // itself comes under melee pressure or heavier ranged fire.
            if(pending!=null && RiderGap(pending.X,pending.Y,local)>=10 &&
                RiderPressure(pending.X,pending.Y,local)<=RiderPressure(lead.X,lead.Y,local)+80)continue;
            var target=local.Where(u=>Siege(u.Type) ? u.Distance(lead.X,lead.Y)<=70 : u.Distance(lead.X,lead.Y)<=46)
                .OrderByDescending(u=>(Siege(u.Type) ? (u.Type==FieldTrebuchet || u.Type==FieldCatapult ? 90 : 75) : RiderReach(u)>0 ? 12 : 0)
                    - u.Distance(lead.X,lead.Y)
                    - local.Count(v=>v.Serial!=u.Serial && RiderMelee(v) && v.Distance(u.X,u.Y)<=12)*10)
                .ThenBy(u=>u.Serial).FirstOrDefault();
            if(!retreat && target==null)continue;
            if(!retreat && target!=null && Siege(target.Type) && lead.Distance(target.X,target.Y)<=32 &&
                gap>=14 && fire<=strength*0.9 &&
                local.Count(v=>v.Serial!=target.Serial && RiderMelee(v) && v.Distance(target.X,target.Y)<=12)<=Math.Max(1,squad.Count/3)) {
                Order(tick,"Castle mounted siege snipe",squad,target.X,target.Y,new[]{target.Id});
                foreach(var man in squad)riderReady[man.Serial]=tick+180;
                return true;
            }
            int bestX=lead.X,bestY=lead.Y;
            int startRisk=RiderPressure(lead.X,lead.Y,local);
            int best=RiderPositionScore(bestX,bestY,target,local,friends,serials,retreat)+12;
            var cache=new Dictionary<int,E.LogicDebugInfo>();
            foreach(int radius in new[]{6,12,18})for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++) {
                if(dx==0 && dy==0)continue;
                int x=lead.X+dx*radius,y=lead.Y+dy*radius;
                if(riderRejected.Any(p=>SupportDistance(x,y,p.Key/800,p.Key%800)<=4 && p.Value>tick))continue;
                if(!RiderGround(x,y,cache) || retreat && contact && RiderGap(x,y,local)<gap+4)continue;
                // Leave a small open footprint for the native squad formation.
                if(!RiderGround(x-1,y,cache) || !RiderGround(x+1,y,cache) ||
                    !RiderGround(x,y-1,cache) || !RiderGround(x,y+1,cache))continue;
                if(!squad.All(u=>RiderRoute(u,x,y,local,cache)))continue;
                int routeRisk=0;
                for(int step=1;step<=radius;step++)
                    routeRisk=Math.Max(routeRisk,RiderPressure(lead.X+dx*step,lead.Y+dy*step,local));
                int score=RiderPositionScore(x,y,target,local,friends,serials,retreat)-Math.Max(0,routeRisk-startRisk)*2-radius/3;
                if(score<=best)continue;
                best=score;bestX=x;bestY=y;
            }
            // An unsafe corridor is not a reason to attack the melee pursuer.
            if(bestX==lead.X && bestY==lead.Y)continue;
            Order(tick,retreat ? "Mounted retreat" : "Mounted skirmish",squad,bestX,bestY,new int[0]);
            var move=new RiderMove{X=bestX,Y=bestY,Started=tick,LastProgress=tick,Retreat=retreat,
                Starts=squad.ToDictionary(u=>u.Serial,u=>u.Distance(bestX,bestY))};
            move.Bests=new Dictionary<uint,int>(move.Starts);
            riderMoves.RemoveAll(m=>m.Starts.Keys.Any(serials.Contains));riderMoves.Add(move);
            foreach(var man in squad)riderReady[man.Serial]=tick+(retreat ? 100 : 240);
            return true;
        }
        return false;
    }
}
