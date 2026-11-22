using System;
using System.Collections.Generic;
using System.Linq;
using E=EngineInterface;
namespace Crusader.Game {
public sealed partial class TeamEnclosure {
    public sealed class CapacitySite { public string Purpose; public int X,Y,Size; }
    public bool ContainsInterior(int x,int y,int margin=1) {return x>=boundary.L+margin && x<=boundary.R-margin && y>=boundary.T+margin && y<=boundary.B-margin;}
    public static TeamEnclosure Layered(List<Building> keeps,Building enemy,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,TeamEnclosure previous,int tier) {
        // Two protected tiers. Further capacity belongs to sections of tier two.
        if(tier<1 || tier>2)return null;
        string priorReason;
        if(previous!=null && !previous.LayerFunctional(buildings,read,null,out priorReason))return null;
        TeamEnclosure fallback=null;
        foreach(int radius in tier==1?new[]{24,28,32,36}:new[]{42,48,54,60}) {
            var plan=Outer(keeps,enemy,FutureResourceSites(keeps,buildings,read),read,previous,radius,true,true);
            if(plan==null || plan.Sites.Any(p=>ResourceFootprintNear(read,p.X,p.Y)))continue;
            plan.LayerTowers(buildings,read);
            int room=plan.Capacity(buildings,read,tier).Count+(tier==1?buildings.Where(b=>new[]{19,11,9,26,10,24}.Contains(b.Type) && plan.ContainsInterior(b.X,b.Y,6)).Select(b=>b.Type).Distinct().Count():0);
            if(room<1)continue;
            fallback=plan;
            if(room>=6 && plan.Sites.Count(p=>p.Mapper==113)>=4 && plan.Sites.Count(p=>p.Mapper==110)>=6)return plan;
        }
        return fallback;
    }
    private static bool ResourceFootprintNear(Func<int,int,E.LogicDebugInfo> read,int x,int y,int radius=6) {
        for(int dx=-radius;dx<=radius;dx++)for(int dy=-radius;dy<=radius;dy++)if(GameWorld.ContainsCoordinate(x+dx,y+dy)) {var t=read(x+dx,y+dy);if(t.town_iron>0 || t.town_stone_value>0)return true;}
        return false;
    }
    private static IList<Building> FutureResourceSites(List<Building> keeps,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read) {
        var result=new List<Building>(buildings);var deposits=new List<Building>();
        foreach(var keep in keeps)for(int x=Math.Max(6,keep.X-95);x<Math.Min(Width-6,keep.X+95) && deposits.Count<16;x+=3)for(int y=Math.Max(6,keep.Y-95);y<Math.Min(Width-6,keep.Y+95) && deposits.Count<16;y+=3) {
            var t=read(x,y);if(t.town_iron<=0 && t.town_stone_value<=0 || deposits.Any(b=>Distance(x,y,b.X,b.Y)<14))continue;
            // Survey-only quarry/mine footprints and ox/worker road destinations.
            // Negative identities cannot be mistaken for a native standing site.
            deposits.Add(new Building{Id=-2000-deposits.Count,Owner=keep.Owner,Type=t.town_iron>0?5:20,X=x-3,Y=y-3});
            if(deposits.Count>=16)break;
        }
        result.AddRange(deposits);return result;
    }
    public TeamEnclosure ManufacturingSection(Building enemy,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read) {
        string reason;if(!LayerFunctional(buildings,read,null,out reason))return null;
        var surveyBuildings=FutureResourceSites(Keeps,buildings,read);
        for(int distance=12;distance<=36;distance+=6)for(int side=0;side<4;side++) {
            var box=boundary;if(side==0)box.L-=distance;else if(side==1)box.R+=distance;else if(side==2)box.T-=distance;else box.B+=distance;
            var next=Around(Keeps,enemy,surveyBuildings,read,box,true,true,true);
            if(next==null || next.Sites.Any(p=>ResourceFootprintNear(read,p.X,p.Y)))continue;
            next.Sites.RemoveAll(p=>p.Mapper==110 || p.Mapper==113 || p.Mapper==27 || p.TowerAccess);
            next.Sites.AddRange(Sites.Where(p=>p.Mapper==110 || p.Mapper==113 || p.Mapper==27 || p.TowerAccess));
            var newSlots=next.Capacity(buildings,read,2).Where(p=>!ContainsInterior(p.X,p.Y)).ToList();
            if(newSlots.Count>=2)return next;
        }
        return null;
    }
    private void LayerTowers(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read) {
        Sites.RemoveAll(p=>p.Mapper==110 || p.Mapper==113 || p.Mapper==27 || p.TowerAccess);
        var survey=new Survey(read,buildings,Keeps);var b=boundary;
        var walls=Sites.Where(p=>p.Mapper==25).ToList();Sites.RemoveAll(p=>p.Mapper==25);
        foreach(var gate in Sites.Where(p=>GateMapper(p.Mapper)).ToArray()) {
            int oldX=gate.X,oldY=gate.Y;
            int x=gate.Mapper==145?gate.X:(b.L+b.R)/2,y=gate.Mapper==145?(b.T+b.B)/2:gate.Y;
            if(!survey.Footprint(x,y,3))continue;
            int nx=x==b.L?-1:x==b.R?1:0,ny=y==b.T?-1:y==b.B?1:0;bool clear=true;
            for(int n=4;n<=10;n++)if(!survey.Open(x+n*nx,y+n*ny))clear=false;
            if(!clear)continue;
            gate.X=x;gate.Y=y;
            if(oldX!=x || oldY!=y)walls.Add(new Site{X=oldX,Y=oldY,Mapper=25});
            for(int n=-12;n<=12;n++)Reserve(x+n*nx,y+n*ny,3);
        }
        // Gate exits remain independent roads; small sites may retain one useful exit.
        foreach(var gate in Sites.Where(p=>GateMapper(p.Mapper)).ToArray()) {
            bool vertical=gate.Mapper==145;
            foreach(int side in new[]{-1,1})foreach(int distance in new[]{10,13,16}) {
                int x=gate.X+(vertical?0:side*distance),y=gate.Y+(vertical?side*distance:0);
                if(AddLayerTower(x,y,110,survey))break;
            }
        }
        for(int side=0;side<4;side++) {
            if(Sites.Any(p=>GateMapper(p.Mapper) && GateSide(b,p.X,p.Y)==side))continue;
            int x=side==0?b.L:side==1?b.R:(b.L+b.R)/2;
            int y=side==2?b.T:side==3?b.B:(b.T+b.B)/2;
            foreach(int offset in new[]{0,-4,4,-8,8})if(AddLayerTower(x+(side<2?0:offset),y+(side<2?offset:0),110,survey))break;
        }
        foreach(int sx in new[]{-1,1})foreach(int sy in new[]{-1,1})foreach(int inset in new[]{6,10,14}) {
            int x=sx<0?b.L+inset:b.R-inset,y=sy<0?b.T+inset:b.B-inset;
            if(AddLayerTower(x,y,113,survey))break;
        }
        Sites.AddRange(walls.Where(w=>!Sites.Any(p=>p.X==w.X && p.Y==w.Y && p.Mapper==25)));
        foreach(var site in Sites)Reserve(site.X,site.Y,3);
    }
    public bool AddSurplusLookout(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,IEnumerable<CapacitySite> reservedCapacity=null) {
        var survey=new Survey(read,buildings,Keeps);var routes=GroundRoutes(buildings,read);
        var walls=Sites.Where(p=>p.Mapper==25 && !p.TowerAccess).ToList();
        foreach(var wall in walls.OrderByDescending(w=>Sites.Where(p=>p.Mapper==110 || p.Mapper==113).Select(p=>Distance(p.X,p.Y,w.X,w.Y)).DefaultIfEmpty(999).Min())) {
            int dx=wall.X==boundary.L?1:wall.X==boundary.R?-1:0,dy=wall.Y==boundary.T?1:wall.Y==boundary.B?-1:0;
            if(Math.Abs(dx)+Math.Abs(dy)!=1)continue;
            int x=wall.X+6*dx,y=wall.Y+6*dy;
            if((reservedCapacity ?? Enumerable.Empty<CapacitySite>()).Any(p=>Distance(p.X+2,p.Y+2,x,y)<9) || Sites.Any(p=>(p.Mapper==110 || p.Mapper==113) && Distance(p.X,p.Y,x,y)<18) || !routes.Contains(Key(x,y)))continue;
            Sites.RemoveAll(p=>walls.Contains(p));bool added=AddLayerTower(x,y,110,survey);Sites.AddRange(walls);
            if(added)return true;
        }
        return false;
    }
    private static bool GateMapper(int mapper) {return mapper==144 || mapper==145;}
    private bool AddLayerTower(int x,int y,int mapper,Survey survey) {
        if(mapper==110) {x+=x==boundary.L?-3:x==boundary.R?3:0;y+=y==boundary.T?-3:y==boundary.B?3:0;}
        int radius=mapper==113?3:2;
        if(ResourceFootprintNear(survey.Tile,x,y) || !survey.Footprint(x,y,radius) || Sites.Any(p=>Distance(p.X,p.Y,x,y)<(GateMapper(p.Mapper)?9:8)))return false;
        var post=new Site{X=x,Y=y,Mapper=mapper};Sites.Add(post);
        foreach(int direction in Neighbours) {
            int dx=Math.Abs(direction)==Width?Math.Sign(direction):0,dy=dx==0?direction:0;
            int edge=mapper==113?(dx<0 || dy<0?4:3):2;
            bool clear=true;
            for(int i=edge;i<=edge+7;i++) {
                int px=x+i*dx,py=y+i*dy;
                if(!ContainsInterior(px,py,-1) || !survey.Open(px,py) || Sites.Any(p=>p!=post && Distance(p.X,p.Y,px,py)<4)) {clear=false;break;}
            }
            if(!clear)continue;
            Sites.Add(new Site{X=x+edge*dx,Y=y+edge*dy,Mapper=25,TowerAccess=true,ForTower=post});
            Sites.Add(new Site{X=x+(edge+1)*dx,Y=y+(edge+1)*dy,EndX=x+(edge+6)*dx,EndY=y+(edge+6)*dy,Mapper=27,ForTower=post});
            for(int i=edge;i<=edge+7;i++)Reserve(x+i*dx,y+i*dy,1);
            return true;
        }
        Sites.Remove(post);return false;
    }
    public List<CapacitySite> Capacity(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,int tier) {
        var result=new List<CapacitySite>();
        // Six-tile footprints, a full traversable tile between footprints, and
        // an extra aisle between each pair of columns / three rows.
        string[] core={"granary","armoury","barracks","market","stockpile","engineers"};
        for(int x=boundary.L+7;x+6<boundary.R-5;x+=8)for(int y=boundary.T+7;y+6<boundary.B-5;y+=8) {
            if(tier==2 && Keeps.Any(k=>Distance(x,y,k.X,k.Y)<25))continue;
            if(ResourceFootprintNear(read,x,y,9))continue;
            bool clear=true;
            for(int dx=-3;dx<=3 && clear;dx++)for(int dy=-3;dy<=3;dy++) {
                var t=read(x+dx,y+dy);
                if(Reserved(x+dx,y+dy) || t.path_connection_layer<=0 || t.structure_layer!=0 || Wall(t) || t.town_iron>0 || t.town_stone_value>0 || t.town_oasis>0 || (t.logic_layer&0x1000)!=0) {clear=false;break;}
            }
            if(clear && Keeps.All(k=>Distance(x,y,k.X+3,k.Y+3)>9))result.Add(new CapacitySite{X=x,Y=y,Size=6,Purpose=tier==1?(result.Count<core.Length?core[result.Count]:"core reserve"):"manufacturing"});
        }
        return result;
    }
    public sealed class GroundSeed {
        public int KeepId,Owner,X,Y,ViaId,ViaType,ViaX,ViaY;
        public bool Reached;
    }
    public sealed class GroundRouteSurvey {
        public HashSet<int> Cells=new HashSet<int>();
        public List<GroundSeed> Seeds=new List<GroundSeed>();
        public int SeedX=-1,SeedY=-1,Components;
        public bool AllKeepsConnected;
        public string Reason;
    }
    private static bool GroundLink(int x,int y,int nx,int ny,E.LogicDebugInfo from,E.LogicDebugInfo to,bool requireObserved=false) {
        int outward=nx>x?4:nx<x?64:ny>y?16:1,inward=nx>x?64:nx<x?4:ny>y?1:16;
        return (from.path_linkage_layer==0 && !requireObserved || (from.path_linkage_layer&outward)!=0) &&
            (to.path_linkage_layer==0 && !requireObserved || (to.path_linkage_layer&inward)!=0);
    }
    public GroundRouteSurvey SurveyGroundRoutes(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,IEnumerable<int> closedGates=null) {
        var result=new GroundRouteSurvey();
        var closed=new HashSet<int>(closedGates ?? Enumerable.Empty<int>());
        // Gate passages bridge native components. A keep roof is a separate
        // surface, so neither its identity nor a positive connection is a seed.
        var gates=new HashSet<int>(buildings.Where(b=>Keeps.Any(k=>k.Owner==b.Owner) && Gate(b.Type) && !closed.Contains(b.Id)).Select(b=>b.Id));
        // The native peasant campground (55) can occupy the ground doorstep.
        // Its observed ground/path fields are required, not a generic building whitelist.
        var camps=new HashSet<int>(buildings.Where(b=>b.Type==55 && Keeps.Any(k=>k.Owner==b.Owner && Distance(b.X,b.Y,k.X+3,k.Y+3)<=12)).Select(b=>b.Id));
        Func<int,int,bool> walk=(x,y)=>{
            if(x<boundary.L-12 || x>boundary.R+12 || y<boundary.T-12 || y>boundary.B+12 || !GameWorld.ContainsCoordinate(x,y))return false;
            var t=read(x,y);return t.path_connection_layer>0 && (!Wall(t) || gates.Contains(t.structure_layer)) && (t.logic_layer&(0x4000|0x40000000))==0 && (t.structure_layer==0 || gates.Contains(t.structure_layer) || camps.Contains(t.structure_layer) && t.height_layer==t.default_height_layer);
        };
        foreach(var keep in Keeps) {
            var actual=buildings.FirstOrDefault(b=>b.Id==keep.Id && b.Owner==keep.Owner && b.Type>=40 && b.Type<=44);
            if(actual==null)continue;
            var body=new HashSet<int>();
            for(int x=actual.X-2;x<=actual.X+12;x++)for(int y=actual.Y-2;y<=actual.Y+12;y++)
                if(GameWorld.ContainsCoordinate(x,y) && read(x,y).structure_layer==actual.Id)body.Add(Key(x,y));
            // Installed SDK: 71 KEEPDOOR_LEFT, 72 KEEPDOOR_RIGHT, 73 KEEPDOOR.
            // Require an observed footprint attached to this keep, and an actual
            // linked ground doorstep; the type/name alone proves no passability.
            var entries=buildings.Where(b=>b.Owner==keep.Owner && b.Type>=71 && b.Type<=73 && Distance(b.X,b.Y,actual.X+3,actual.Y+3)<=10).ToDictionary(b=>b.Id);
            var attachedEntries=new HashSet<int>();
            foreach(int cell in body)foreach(int step in Neighbours) {
                int next=cell+step,nx=next/Width,ny=next%Width;
                if(Math.Abs(nx-cell/Width)+Math.Abs(ny-cell%Width)==1 && GameWorld.ContainsCoordinate(nx,ny)) {
                    int id=read(nx,ny).structure_layer;if(entries.ContainsKey(id))attachedEntries.Add(id);
                }
            }
            var seen=new HashSet<int>();
            for(int x=actual.X-3;x<=actual.X+13;x++)for(int y=actual.Y-3;y<=actual.Y+13;y++) {
                if(!GameWorld.ContainsCoordinate(x,y))continue;
                var via=read(x,y);Building entry;
                bool floor=body.Contains(Key(x,y)) && via.height_layer==via.default_height_layer;
                bool door=entries.TryGetValue(via.structure_layer,out entry) && attachedEntries.Contains(via.structure_layer);
                if((!floor && !door) || via.path_connection_layer<=0 || (via.logic_layer&(0x4000|0x40000000))!=0)continue;
                foreach(int step in Neighbours) {
                    int next=Key(x,y)+step,nx=next/Width,ny=next%Width;
                    if(Math.Abs(nx-x)+Math.Abs(ny-y)!=1 || !ContainsInterior(nx,ny) || !walk(nx,ny))continue;
                    var ground=read(nx,ny);
                    if(ground.structure_layer!=0 && !camps.Contains(ground.structure_layer) || ground.height_layer!=ground.default_height_layer || !GroundLink(x,y,nx,ny,via,ground,true) || !seen.Add(next))continue;
                    result.Seeds.Add(new GroundSeed{KeepId=keep.Id,Owner=keep.Owner,X=nx,Y=ny,ViaId=via.structure_layer,ViaType=floor?actual.Type:entry.Type,ViaX=x,ViaY=y});
                }
            }
        }
        // Never union disconnected courtyards. Select a single component rooted
        // at physical keep ingress; all participating keeps must share it.
        var examined=new HashSet<int>();int bestKeeps=-1,bestInterior=-1;
        foreach(var seed in result.Seeds) {
            int start=Key(seed.X,seed.Y);if(examined.Contains(start))continue;
            var reached=new HashSet<int>{start};var queue=new Queue<int>();queue.Enqueue(start);
            while(queue.Count>0 && reached.Count<180000) {
                int cell=queue.Dequeue(),x=cell/Width,y=cell%Width;
                foreach(int step in Neighbours) {int next=cell+step,nx=next/Width,ny=next%Width;
                    if(Math.Abs(nx-x)+Math.Abs(ny-y)!=1 || reached.Contains(next) || !walk(nx,ny))continue;
                    if(!GroundLink(x,y,nx,ny,read(x,y),read(nx,ny)))continue;
                    reached.Add(next);queue.Enqueue(next);
                }
            }
            examined.UnionWith(reached);result.Components++;
            int keepCount=result.Seeds.Where(s=>reached.Contains(Key(s.X,s.Y))).Select(s=>s.KeepId).Distinct().Count();
            int interior=reached.Count(c=>ContainsInterior(c/Width,c%Width));
            if(keepCount>bestKeeps || keepCount==bestKeeps && interior>bestInterior) {result.Cells=reached;result.SeedX=seed.X;result.SeedY=seed.Y;bestKeeps=keepCount;bestInterior=interior;}
        }
        foreach(var seed in result.Seeds)seed.Reached=result.Cells.Contains(Key(seed.X,seed.Y));
        result.AllKeepsConnected=Keeps.Count>0 && Keeps.All(k=>result.Seeds.Any(s=>s.KeepId==k.Id && s.Reached));
        result.Reason=result.Seeds.Count==0?"no observed linked ground ingress at keep/KeepDoor footprints":!result.AllKeepsConnected?"participating keeps lack a shared observed ground ingress component":"observed keep ground ingress in one connected service component";
        return result;
    }
    public HashSet<int> GroundRoutes(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,IEnumerable<int> closedGates=null) {
        return SurveyGroundRoutes(buildings,read,closedGates).Cells;
    }
    public bool CoreAccessReady(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,IEnumerable<int> types,out string reason,int owner=0) {
        var survey=SurveyGroundRoutes(buildings,read);
        if(!survey.AllKeepsConnected) {reason=survey.Reason;return false;}
        return CoreAccessReady(buildings,read,survey.Cells,types,out reason,owner);
    }
    private bool CoreAccessReady(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,HashSet<int> routes,IEnumerable<int> types,out string reason,int owner=0) {
        foreach(int type in types) {
            bool found=false;
            foreach(var b in buildings.Where(b=>(owner==0?Keeps.Any(k=>k.Owner==b.Owner):b.Owner==owner) && b.Type==type && ContainsInterior(b.X,b.Y,2))) {
                bool inside=true,door=false,observed=false;
                for(int x=b.X-2;x<=b.X+12;x++)for(int y=b.Y-2;y<=b.Y+12;y++)if(read(x,y).structure_layer==b.Id) {
                    observed=true;if(!ContainsInterior(x,y))inside=false;
                    foreach(int step in Neighbours)if(routes.Contains(Key(x,y)+step))door=true;
                }
                if(inside && observed && door) {found=true;break;}
            }
            if(!found) {reason="protected facility type "+type+" footprint or observed route missing";return false;}
        }
        reason="protected facilities have observed adjacent walking routes";return true;
    }
    private bool PhysicalContour(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read) {
        var survey=new Survey(read,buildings,Keeps);var visited=new HashSet<int>();var q=new Queue<int>();
        int start=Key(Keeps[0].X+3,Keeps[0].Y+3);visited.Add(start);q.Enqueue(start);
        while(q.Count>0 && visited.Count<180000) {
            int cell=q.Dequeue(),x=cell/Width,y=cell%Width;
            if(x<boundary.L-36 || x>boundary.R+36 || y<boundary.T-36 || y>boundary.B+36)return false;
            foreach(int step in Neighbours) {
                int next=cell+step,nx=next/Width,ny=next%Width;
                if(Math.Abs(nx-x)+Math.Abs(ny-y)!=1 || !GameWorld.ContainsCoordinate(nx,ny) || visited.Contains(next))continue;
                var t=read(nx,ny);if(NaturalBarrier(t) || survey.Friendly(t))continue;
                visited.Add(next);q.Enqueue(next);
            }
        }
        return q.Count==0;
    }
    public bool LayerSealed(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read) {return IsClosed(buildings,read) && PhysicalContour(buildings,read);}
    public bool LayerFunctional(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,IEnumerable<int> closedGates,out string reason) {
        if(!LayerSealed(buildings,read)) {reason="continuous first course has a physical breach";return false;}
        var survey=SurveyGroundRoutes(buildings,read,closedGates);var routes=survey.Cells;
        if(!survey.AllKeepsConnected) {reason=survey.Reason;return false;}
        bool exit=false;
        foreach(var gate in Sites.Where(p=>GateMapper(p.Mapper))) {int dx,dy;GateDirection(gate,out dx,out dy);if(routes.Contains(Key(gate.X+7*dx,gate.Y+7*dy)))exit=true;}
        if(!exit) {reason="no usable gate/service route outside";return false;}
        foreach(var type in new[]{19,11,9,26,10,24})if(buildings.Any(b=>Keeps.Any(k=>k.Owner==b.Owner) && b.Type==type && ContainsInterior(b.X,b.Y,2))) {
            string detail;if(!CoreAccessReady(buildings,read,routes,new[]{type},out detail)) {reason=detail;return false;}
        }
        reason="first course sealed and service routes usable; optional defenses may remain partial";return true;
    }
    public bool LayerAccessReady(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,IEnumerable<int> closedGates,out string reason) {
        if(!LayerSealed(buildings,read)) {reason="continuous enclosure has a physical gap";return false;}
        var survey=SurveyGroundRoutes(buildings,read,closedGates);var routes=survey.Cells;
        if(!survey.AllKeepsConnected) {reason=survey.Reason;return false;}
        foreach(var gate in Sites.Where(p=>GateMapper(p.Mapper))) {
            int dx,dy;GateDirection(gate,out dx,out dy);
            if(!routes.Contains(Key(gate.X+dx*7,gate.Y+dy*7))) {reason="gate has no observed dry route outside";return false;}
        }
        foreach(var stair in Sites.Where(p=>p.Mapper==27)) {
            var post=stair.ForTower;
            if(post==null)continue;
            var tower=buildings.FirstOrDefault(b=>Keeps.Any(k=>k.Owner==b.Owner) && b.Type==74+post.Mapper-110 && Distance(b.X,b.Y,post.X,post.Y)<=3);
            if(tower==null || !Stair(read(stair.X,stair.Y)) || !routes.Contains(Key(stair.EndX,stair.EndY))) {reason="tower or physical stair/landing missing";return false;}
        }
        reason="sealed with observed ground access";return true;
    }
}
}
