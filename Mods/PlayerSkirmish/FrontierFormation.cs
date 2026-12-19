using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;

public sealed unsafe partial class Captain
{
    private Func<int,int,E.LogicDebugInfo> formationTerrain=Terrain;
    private readonly Dictionary<uint,FormationPost> formationPosts=new Dictionary<uint,FormationPost>();
    private readonly Dictionary<int,int> formationRejected=new Dictionary<int,int>();
    private readonly HashSet<uint> formationRoster=new HashSet<uint>();
    private int formationX,formationY,formationDx,formationDy,formationNextOrder;
    private bool formationFallback,formationReplan;
    private uint formationAnchor;
    private sealed class FormationPost
    {
        internal int X,Y,Issued,LastProgress,BestDistance;
        internal bool Observed;
    }
    private sealed class FormationShooter
    {
        internal Soldier Unit;
        internal int Reach;
        internal bool Tower;
    }

    private static bool FormationHeavy(Soldier unit)
    {return unit.Type==Pikeman || unit.Type==Swordsman || unit.Type==Sword || unit.Type==BedouinEunuch;}

    private bool FormationDuty(Soldier unit,bool shooter=false)
    {
        return frontierColumn.Contains(unit.Serial) || castleFlank.Contains(unit.Serial) ||
            !shooter && (castlePosting.Contains(unit.Serial) || towerWatch.Contains(unit.Serial)) ||
            reliefParty.Contains(unit.Serial) || reliefHomeGuard.Contains(unit.Serial) ||
            FrontierSupportReserved(unit) || GateApproachReserved(unit) || FrontierMoatReserved(unit) ||
            batteryScreen.Contains(unit.Serial) || resourcePatrol.Contains(unit.Serial) || breachParty.Contains(unit.Serial) ||
            assignedTowerCrew.ContainsKey(unit.Serial) || assignedSiegeCrew.ContainsKey(unit.Serial) || IsShieldCrew(unit) ||
            RiderManeuverReserved(unit);
    }

    private List<FormationShooter> FormationShooters(List<Soldier> ours,List<Building> sites)
    {
        var result=new List<FormationShooter>();
        foreach(var unit in ours.Where(u=>u.Owner==seat && (u.Type==Archer || u.Type==Crossbowman || u.Type==Bow) &&
            !FormationDuty(u,true) && u.Distance(home.X,home.Y)<=75)) {
            var tile=formationTerrain(unit.X,unit.Y);
            bool roof=(unit.Type==Archer || unit.Type==Crossbowman) && sites.Any(b=>b.Owner==seat &&
                TeamEnclosure.Tower(b.Type) && b.Id==tile.structure_layer);
            if(castlePosting.Contains(unit.Serial) && !roof)continue;
            // The native fixtures verify these conservative distances. A planned
            // or empty roof never increases the ground shooter's firing envelope.
            result.Add(new FormationShooter{Unit=unit,Tower=roof,Reach=roof ? 40 : 18});
        }
        return result;
    }

    private static bool FormationCovered(int x,int y,List<FormationShooter> shooters)
    {
        return shooters.Count(s=>{
            int dx=s.Unit.X-x,dy=s.Unit.Y-y;
            return dx*dx+dy*dy<=s.Reach*s.Reach;
        })>=3;
    }

    private E.LogicDebugInfo FormationTile(int x,int y,Dictionary<int,E.LogicDebugInfo> cache)
    {
        if(!GameWorld.ContainsCoordinate(x,y))return new E.LogicDebugInfo();
        int key=x*800+y;E.LogicDebugInfo tile;
        if(!cache.TryGetValue(key,out tile)){tile=formationTerrain(x,y);cache[key]=tile;}
        return tile;
    }

    private bool FormationWalk(int x,int y,List<Building> sites,Dictionary<int,E.LogicDebugInfo> cache)
    {
        var tile=FormationTile(x,y,cache);
        bool passage=sites.Any(b=>b.Id==tile.structure_layer && (b.Owner==seat || alliedLords.Contains(b.Owner)) &&
            (TeamEnclosure.Gate(b.Type) || IsKeep(b.Type)));
        return tile.path_connection_layer>0 && (tile.logic_layer&MoatFlag)==0 &&
            (passage || tile.structure_layer==0 && !TeamEnclosure.Wall(tile));
    }

    private bool FormationDirectRoute(Soldier unit,int x,int y,List<Building> sites,Dictionary<int,E.LogicDebugInfo> cache)
    {
        int steps=unit.Distance(x,y),px=unit.X,py=unit.Y;
        for(int step=1;step<=steps;step++) {
            int nx=unit.X+(x-unit.X)*step/steps,ny=unit.Y+(y-unit.Y)*step/steps;
            if(!FormationWalk(nx,ny,sites,cache))return false;
            int dx=Math.Sign(nx-px),dy=Math.Sign(ny-py);
            int link=dx>0 ? dy<0?2:dy>0?8:4 : dx<0 ? dy<0?128:dy>0?32:64 : dy<0?1:16;
            int reverse=((link<<4)|(link>>4))&255;
            if((FormationTile(px,py,cache).path_linkage_layer&link)==0 ||
                (FormationTile(nx,ny,cache).path_linkage_layer&reverse)==0)return false;
            if(nx!=px && ny!=py && (!FormationWalk(nx,py,sites,cache) || !FormationWalk(px,ny,sites,cache)))return false;
            px=nx;py=ny;
        }
        return true;
    }

    private bool FormationRoute(Soldier unit,int x,int y,List<Building> sites,Dictionary<int,E.LogicDebugInfo> cache)
    {
        if(FormationDirectRoute(unit,x,y,sites,cache))return true;
        // Prove a short detour through an actual friendly gate when a straight
        // line meets the curtain. Native movement still chooses the footsteps.
        int start=unit.X*800+unit.Y,goal=x*800+y;
        var costs=new Dictionary<int,int>{{start,0}};var closed=new HashSet<int>();
        var queue=new SortedSet<Tuple<int,int>>();queue.Add(Tuple.Create(0,start));
        int left=Math.Max(0,Math.Min(unit.X,x)-24),right=Math.Min(799,Math.Max(unit.X,x)+24);
        int top=Math.Max(0,Math.Min(unit.Y,y)-24),bottom=Math.Min(799,Math.Max(unit.Y,y)+24);
        int expanded=0;
        while(queue.Count>0 && expanded++<2000) {
            var item=queue.Min;queue.Remove(item);int current=item.Item2;
            if(!closed.Add(current))continue;
            if(current==goal)return true;
            int px=current/800,py=current%800;
            foreach(var step in new[]{new[]{0,-1,1},new[]{1,0,4},new[]{0,1,16},new[]{-1,0,64}}) {
                int nx=px+step[0],ny=py+step[1],next=nx*800+ny;
                if(nx<left || nx>right || ny<top || ny>bottom || closed.Contains(next) || !FormationWalk(nx,ny,sites,cache))continue;
                int reverse=((step[2]<<4)|(step[2]>>4))&255;
                if((FormationTile(px,py,cache).path_linkage_layer&step[2])==0 ||
                    (FormationTile(nx,ny,cache).path_linkage_layer&reverse)==0)continue;
                int cost=costs[current]+1,old;
                if(costs.TryGetValue(next,out old) && old<=cost)continue;
                costs[next]=cost;queue.Add(Tuple.Create(cost+Math.Abs(nx-x)+Math.Abs(ny-y),next));
            }
        }
        return false;
    }

    private bool FormationPostOpen(int x,int y,List<Building> sites,Dictionary<int,E.LogicDebugInfo> cache)
    {
        if(!FormationWalk(x,y,sites,cache) || FormationTile(x,y,cache).structure_layer!=0)return false;
        // Keep the doorway and its approaches physically free for workers,
        // relief and siege crews; crossing a gate is different from camping it.
        if(sites.Any(b=>(b.Owner==seat || alliedLords.Contains(b.Owner)) && TeamEnclosure.Gate(b.Type) &&
            SupportDistance(x,y,b.X+3,b.Y+3)<=10))return false;
        foreach(var site in MoatMasonry()) {
            if(IsStoneGateMapper(site.Mapper) && NearGateRoad(x,y,site.X,site.Y,IsEastWestGateMapper(site.Mapper)))return false;
            if(site.Mapper==StairMapper && MoatLane(x,y,site.X,site.Y,site.EndX,site.EndY,2))return false;
        }
        return true;
    }

    private void ObserveFormation(int tick,List<Soldier> men)
    {
        foreach(var unit in men) {
            FormationPost post;
            if(!formationPosts.TryGetValue(unit.Serial,out post) || post.Issued==0)continue;
            int distance=unit.Distance(post.X,post.Y);
            if(distance<post.BestDistance) {post.BestDistance=distance;post.LastProgress=tick;}
            if(distance<=1 && !post.Observed) {
                post.Observed=true;
                Log(tick,"Castle formation: heavy infantry "+unit.Id+" observed at its line post "+unit.X+","+unit.Y+".");
            }
            if(distance>2 && tick-post.LastProgress>=600) {
                formationRejected[post.X*800+post.Y]=tick+1800;
                formationPosts.Remove(unit.Serial);
                formationReplan=true;
            }
        }
        foreach(int key in formationRejected.Keys.Where(k=>formationRejected[k]<=tick).ToList())formationRejected.Remove(key);
    }

    private bool RunFrontierFormation(int tick,List<Soldier> ours,List<Soldier> foes,List<Building> sites,HashSet<uint> innerGuard)
    {
        if(frontierName==null || home==null || peaceActive || orderPhase!=0 || drawing!=null)return false;
        var available=ours.Where(u=>u.Owner==seat && FormationHeavy(u) && !FormationDuty(u) &&
            !innerGuard.Contains(u.Serial) && !frontierHomeGuard.Contains(u.Serial) && u.Distance(home.X,home.Y)<=75)
            .OrderByDescending(u=>formationPosts.ContainsKey(u.Serial)).ThenBy(u=>u.Serial).Take(12).ToList();
        var living=new HashSet<uint>(available.Select(u=>u.Serial));
        foreach(uint id in formationPosts.Keys.Where(id=>!living.Contains(id)).ToList())formationPosts.Remove(id);
        ObserveFormation(tick,available);
        if(available.Count<3) {formationPosts.Clear();return false;}
        var shooters=FormationShooters(ours,sites);
        var threats=foes.Where(u=>Opposes(u.Owner) && (FieldSoldier(u) || Siege(u.Type)) && u.Distance(home.X,home.Y)<=90).ToList();
        if(threats.Count==0) {formationPosts.Clear();return false;}
        var support=shooters.Where(s=>shooters.Count(other=>other.Unit.Distance(s.Unit.X,s.Unit.Y)<=10)>=3)
            .OrderBy(s=>threats.Min(f=>f.Distance(s.Unit.X,s.Unit.Y)))
            .ThenByDescending(s=>s.Tower).ThenBy(s=>s.Unit.Serial).FirstOrDefault();
        var incumbent=shooters.FirstOrDefault(s=>s.Unit.Serial==formationAnchor &&
            shooters.Count(other=>other.Unit.Distance(s.Unit.X,s.Unit.Y)<=10)>=3);
        if(support!=null && incumbent!=null && threats.Min(f=>f.Distance(incumbent.Unit.X,incumbent.Unit.Y))<=
            threats.Min(f=>f.Distance(support.Unit.X,support.Unit.Y))+8)support=incumbent;
        if(support==null && formationPosts.Count==0)return false;
        int ax=support==null ? home.X+3 : support.Unit.X,ay=support==null ? home.Y+3 : support.Unit.Y;
        var cluster=shooters.Where(s=>s.Unit.Distance(ax,ay)<=10).ToList();
        var target=threats.OrderBy(u=>u.Distance(ax,ay)).ThenBy(u=>u.Serial).First();
        int vx=target.X-ax,vy=target.Y-ay;
        int dx=Math.Abs(vx)>Math.Abs(vy)*2 ? Math.Sign(vx) : Math.Abs(vy)>Math.Abs(vx)*2 ? 0 : Math.Sign(vx);
        int dy=Math.Abs(vy)>Math.Abs(vx)*2 ? Math.Sign(vy) : Math.Abs(vx)>Math.Abs(vy)*2 ? 0 : Math.Sign(vy);
        if(dx==0 && dy==0) {
            int hx=ax-home.X-3,hy=ay-home.Y-3;
            if(Math.Abs(hx)>=Math.Abs(hy))dx=hx==0?1:Math.Sign(hx);else dy=Math.Sign(hy);
        }
        double strength=CastleStrength(available)+CastleStrength(cluster.Select(s=>s.Unit))*0.5;
        double pressure=CastleStrength(threats.Where(u=>u.Distance(ax,ay)<=45));
        double second=CastleStrength(threats.Where(u=>u.Distance(ax,ay)<=30 &&
            (u.X-ax)*dx+(u.Y-ay)*dy<=0));
        int targetGap=target.Distance(ax,ay);
        bool falling=support==null || targetGap<=3 || pressure>strength*1.25 || second>CastleStrength(available)*0.5 ||
            available.Average(u=>RiderHealth(u))<0.5;
        int depth=falling ? 4 : cluster.Count(s=>s.Tower)>=3 ? Math.Min(28,Math.Max(8,target.Distance(ax,ay)-6)) :
            Math.Min(9,Math.Max(4,target.Distance(ax,ay)-4));
        depth=targetGap<=2 ? -4 : Math.Min(depth,targetGap-2);
        int cx=ax+dx*depth,cy=ay+dy*depth;
        uint anchor=support==null ? 0 : support.Unit.Serial;
        bool reform=formationAnchor!=anchor || formationDx!=dx || formationDy!=dy ||
            SupportDistance(cx,cy,formationX,formationY)>3 || formationFallback!=falling ||
            !formationRoster.SetEquals(living) || formationReplan;
        if(reform) {
            var cache=new Dictionary<int,E.LogicDebugInfo>();
            var plan=new Dictionary<uint,FormationPost>();var unused=available.ToList();
            for(int index=0;index<available.Count;index++) {
                int lateral=2*index-(available.Count-1);
                int px=cx-dy*lateral,py=cy+dx*lateral;
                bool assigned=false;
                foreach(int shift in new[]{0,-1,1,-2,2}) {
                    int x=px-dy*shift,y=py+dx*shift;
                    int forward=(x-ax)*vx+(y-ay)*vy;
                    if(plan.Values.Any(p=>SupportDistance(x,y,p.X,p.Y)<2) ||
                        formationRejected.ContainsKey(x*800+y) || !FormationPostOpen(x,y,sites,cache) ||
                        support!=null && (!FormationCovered(x,y,cluster) ||
                            (targetGap<=2 ? forward>0 : forward<0 || forward>=vx*vx+vy*vy)))continue;
                    var man=unused.Where(u=>FormationRoute(u,x,y,sites,cache)).OrderBy(u=>u.Distance(x,y)).ThenBy(u=>u.Serial).FirstOrDefault();
                    if(man==null)continue;
                    plan[man.Serial]=new FormationPost{X=x,Y=y};unused.Remove(man);assigned=true;break;
                }
                if(!assigned && plan.Count==0)continue;
            }
            if(plan.Count<3)return false;
            formationPosts.Clear();foreach(var post in plan)formationPosts.Add(post.Key,post.Value);
            formationRoster.Clear();formationRoster.UnionWith(living);formationReplan=false;
            formationX=cx;formationY=cy;formationDx=dx;formationDy=dy;formationAnchor=anchor;formationFallback=falling;
            formationNextOrder=tick;
            Log(tick,"Castle formation: "+(falling?"falling back":"forming a covered line")+" with "+plan.Count+
                " heavy infantry in front of "+cluster.Count+" physically present shooters.");
        }
        if(tick<formationNextOrder)return false;
        foreach(var man in available.OrderBy(u=>formationPosts.ContainsKey(u.Serial) ? formationPosts[u.Serial].Issued : int.MaxValue).ThenBy(u=>u.Serial)) {
            FormationPost post;
            if(!formationPosts.TryGetValue(man.Serial,out post))continue;
            if(man.Distance(post.X,post.Y)<=1 && post.Issued>0)continue;
            if(post.Issued>0 && tick-post.Issued<900)continue;
            // A ground right-click and stand stance keep the heavy line from
            // pursuing targets outside the measured shooter envelope.
            Order(tick,falling ? "Castle fall back under archers" : "Castle form melee line",new[]{man},post.X,post.Y,new int[0]);
            post.Issued=post.LastProgress=tick;post.BestDistance=man.Distance(post.X,post.Y);
            formationNextOrder=tick+12;return true;
        }
        return false;
    }
}
